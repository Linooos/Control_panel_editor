using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinControlBar.App.Services;

/// <summary>
/// Manual, fail-closed updater for official GitHub Releases. It reads only
/// public release metadata from the fixed API URL (no credentials, cookies or
/// proxy auth), accepts only official download URLs for this repository,
/// requires a SHA-256 checksum, downloads to a per-user updates folder with a
/// .part file and only launches msiexec after explicit user confirmation.
/// HTTP and storage are injectable for tests; production defaults are fixed.
/// </summary>
public sealed class UpdateService : IDisposable
{
    private const int CopyBufferSize = 81920;
    private const string SidecarSuffix = ".sha256";
    private const string PartSuffix = ".part";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        MaxDepth = 32,
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly StableVersion _currentVersion;
    private readonly TimeSpan _metadataTimeout;
    private readonly string _updatesRoot;
    private bool _disposed;

    /// <summary>Production service: fixed official API, anonymous requests, 15s metadata timeout.</summary>
    public UpdateService()
        : this(CreateDefaultHttpClient(), AppVersion.Current, TimeSpan.FromSeconds(15), null, ownsHttpClient: true)
    {
    }

    /// <summary>Test/injection constructor. Updates are still fetched only from the fixed official URLs.</summary>
    public UpdateService(
        HttpClient httpClient,
        string? currentVersion = null,
        TimeSpan? metadataTimeout = null,
        string? updatesRoot = null)
        : this(
            httpClient ?? throw new ArgumentNullException(nameof(httpClient)),
            currentVersion ?? AppVersion.Current,
            metadataTimeout ?? TimeSpan.FromSeconds(15),
            updatesRoot,
            ownsHttpClient: false)
    {
    }

    private UpdateService(
        HttpClient httpClient,
        string currentVersion,
        TimeSpan metadataTimeout,
        string? updatesRoot,
        bool ownsHttpClient)
    {
        if (!UpdatePolicy.TryParseStableVersion(currentVersion, out StableVersion parsed))
            throw new ArgumentException("Current version must be a stable x.y.z SemVer.", nameof(currentVersion));
        if (metadataTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(metadataTimeout));
        _http = httpClient;
        _ownsHttpClient = ownsHttpClient;
        _currentVersion = parsed;
        _metadataTimeout = metadataTimeout;
        _updatesRoot = Path.GetFullPath(updatesRoot ?? GetDefaultUpdatesRoot());
    }

    /// <summary>%LOCALAPPDATA%\WinControlBar\updates on Windows.</summary>
    public static string GetDefaultUpdatesRoot()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            throw new InvalidOperationException("Local application data folder is unavailable.");
        return Path.Combine(localAppData, "WinControlBar", "updates");
    }

    public string UpdatesRoot => _updatesRoot;

    /// <summary>Current normalized product version used for comparison and User-Agent.</summary>
    public string CurrentVersion => _currentVersion.ToString();

    private static HttpClient CreateDefaultHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        // Per-call linked timeouts bound metadata; the MSI download is bounded
        // by its size and the caller's cancellation token instead.
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>
    /// Manual update check against the fixed official GitHub latest-release API.
    /// Cancellation by the caller throws OperationCanceledException.
    /// </summary>
    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_metadataTimeout);
        try
        {
            using var request = CreateRequest(UpdatePolicy.OfficialApiLatestReleaseUrl, acceptGitHubJson: true);
            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return FailedResult(UpdateFailureCodeForStatus(response.StatusCode));

            byte[]? body = await ReadBoundedBytesAsync(
                response, UpdatePolicy.MaxReleaseResponseBytes, timeoutCts.Token).ConfigureAwait(false);
            if (body is null) return FailedResult(UpdateFailureCode.ResponseTooLarge);

            GitHubReleaseDto? release;
            try
            {
                release = JsonSerializer.Deserialize<GitHubReleaseDto>(body, JsonOptions);
            }
            catch (JsonException)
            {
                return FailedResult(UpdateFailureCode.InvalidJson);
            }
            catch (NotSupportedException)
            {
                return FailedResult(UpdateFailureCode.InvalidJson);
            }
            UpdateCheckResult result = EvaluateRelease(release, _currentVersion);
            if (result.State == UpdateCheckState.UpdateAvailable
                && !string.IsNullOrWhiteSpace(result.ChecksumAssetUrl))
            {
                // Prefer the published .sha256 sidecar; fetch and parse it during
                // the check so expectedSHA256 is available to callers before any
                // MSI bytes are downloaded. If both digest and sidecar exist they
                // must agree.
                (string? sidecarHash, UpdateFailureCode sidecarFailure) = await FetchSidecarHashAsync(
                    result.ChecksumAssetUrl!, result.ExpectedSha256, timeoutCts.Token).ConfigureAwait(false);
                if (sidecarHash is null)
                {
                    return result with
                    {
                        State = UpdateCheckState.Failed,
                        FailureCode = sidecarFailure == UpdateFailureCode.None
                            ? UpdateFailureCode.ChecksumInvalid
                            : sidecarFailure,
                    };
                }
                result = result with { ExpectedSha256 = sidecarHash };
            }
            return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return FailedResult(UpdateFailureCode.Timeout);
        }
        catch (HttpRequestException)
        {
            return FailedResult(UpdateFailureCode.Network);
        }
        catch (IOException)
        {
            return FailedResult(UpdateFailureCode.Network);
        }
    }

    /// <summary>
    /// Pure release evaluation: reject draft/pre-release and non x.y.z tags,
    /// ignore the v0 baseline, compare numerically, then enforce official fixed
    /// (or version-qualified) MSI name, official URL, bounded size and checksum.
    /// </summary>
    public static UpdateCheckResult EvaluateRelease(GitHubReleaseDto? release, StableVersion currentVersion)
    {
        if (release is null || string.IsNullOrWhiteSpace(release.TagName))
            return FailedResult(UpdateFailureCode.InvalidRelease);
        if (release.Draft || release.Prerelease)
            return new UpdateCheckResult { State = UpdateCheckState.Unsupported, FailureCode = UpdateFailureCode.ReleaseNotStable };
        if (!UpdatePolicy.TryParseStableTag(release.TagName, out StableVersion candidate))
            return new UpdateCheckResult { State = UpdateCheckState.Unsupported, FailureCode = UpdateFailureCode.UnsupportedTag };

        string version = candidate.ToString();
        if (UpdatePolicy.IsLegacyBaseline(candidate))
        {
            return new UpdateCheckResult
            {
                State = UpdateCheckState.Unsupported,
                Version = version,
                FailureCode = UpdateFailureCode.LegacyBaseline,
            };
        }

        if (!UpdatePolicy.IsNewer(candidate, currentVersion))
        {
            return new UpdateCheckResult
            {
                State = UpdateCheckState.NoUpdate,
                Version = version,
            };
        }

        if (!UpdatePolicy.TrySelectMsiAsset(release, candidate, out SelectedUpdateAsset? selection, out UpdateFailureCode failure)
            || selection is null)
        {
            UpdateCheckResult failed = FailedResult(failure == UpdateFailureCode.None
                ? UpdateFailureCode.AssetMissing
                : failure);
            return failed with { Version = version };
        }

        return new UpdateCheckResult
        {
            State = UpdateCheckState.UpdateAvailable,
            Version = version,
            Notes = UpdatePolicy.BoundReleaseNotes(release.Body),
            ReleaseUrl = UpdatePolicy.IsOfficialReleasePageUrl(release.HtmlUrl) ? release.HtmlUrl : null,
            PublishedAt = release.PublishedAt,
            AssetName = selection.Asset.Name,
            AssetUrl = selection.Asset.BrowserDownloadUrl,
            AssetSize = selection.Asset.Size,
            ExpectedSha256 = selection.ExpectedSha256,
            ChecksumAssetName = selection.ChecksumAsset?.Name,
            ChecksumAssetUrl = selection.ChecksumAsset?.BrowserDownloadUrl,
        };
    }

    /// <summary>
    /// Downloads the MSI into %LOCALAPPDATA%\WinControlBar\updates\&lt;version&gt;\
    /// WinControlBar-Setup-x64.msi through a .part file, checks bounded size and
    /// SHA-256 (sidecar asset preferred; GitHub digest accepted), then replaces
    /// the destination atomically. An existing file is reused only when its hash
    /// matches; a mismatching existing file is replaced. Cancellation by the
    /// caller throws OperationCanceledException.
    /// </summary>
    public async Task<UpdateDownloadResult> DownloadAsync(
        UpdateCheckResult update,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        Report(progress, 0);

        if (update is null || update.State != UpdateCheckState.UpdateAvailable)
            return DownloadFailed(UpdateFailureCode.InvalidRelease);
        if (!UpdatePolicy.TryParseStableVersion(update.Version, out StableVersion version))
            return DownloadFailed(UpdateFailureCode.InvalidRelease);
        if (!UpdatePolicy.IsOfficialReleaseDownloadUrl(update.AssetUrl))
            return DownloadFailed(UpdateFailureCode.InvalidAssetUrl);
        if (update.AssetSize <= 0)
            return DownloadFailed(UpdateFailureCode.InvalidAssetSize);
        if (update.AssetSize > UpdatePolicy.MaxInstallerBytes)
            return DownloadFailed(UpdateFailureCode.AssetTooLarge);
        if (!IsExpectedAssetName(update.AssetName, version))
            return DownloadFailed(UpdateFailureCode.InvalidRelease);
        if (!string.IsNullOrWhiteSpace(update.ChecksumAssetUrl) && !UpdatePolicy.IsOfficialReleaseDownloadUrl(update.ChecksumAssetUrl))
            return DownloadFailed(UpdateFailureCode.InvalidAssetUrl);

        string? expectedHash;
        try
        {
            (expectedHash, UpdateFailureCode hashFailure) = await ResolveExpectedSha256Async(update, cancellationToken)
                .ConfigureAwait(false);
            if (expectedHash is null)
                return DownloadFailed(hashFailure == UpdateFailureCode.None ? UpdateFailureCode.ChecksumMissing : hashFailure);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return DownloadFailed(UpdateFailureCode.ChecksumUnavailable);
        }

        string directory;
        string filePath = string.Empty;
        string sidecarPath = string.Empty;
        string partPath = string.Empty;
        try
        {
            directory = Path.GetFullPath(Path.Combine(_updatesRoot, version.ToString()));
            string rootPrefix = _updatesRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (!directory.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                return DownloadFailed(UpdateFailureCode.InvalidRelease);
            Directory.CreateDirectory(directory);
            // The destination name is fixed for every release; a version-qualified
            // release asset is stored under this canonical local name.
            filePath = Path.Combine(directory, UpdatePolicy.FixedMsiAssetName);
            sidecarPath = filePath + SidecarSuffix;
            partPath = filePath + PartSuffix;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return DownloadFailed(UpdateFailureCode.IoError);
        }

        try
        {
            if (File.Exists(filePath))
            {
                string? existingHash = await ComputeFileSha256Async(filePath, cancellationToken).ConfigureAwait(false);
                if (string.Equals(existingHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    long existingBytes = new FileInfo(filePath).Length;
                    if (existingBytes == update.AssetSize)
                    {
                        await WriteSidecarAtomicAsync(sidecarPath, expectedHash, cancellationToken).ConfigureAwait(false);
                        Report(progress, 1);
                        return new UpdateDownloadResult
                        {
                            Success = true,
                            FilePath = filePath,
                            Sha256 = expectedHash,
                            Bytes = existingBytes,
                            ReusedExisting = true,
                        };
                    }
                }
                // Existing file is stale/corrupt: reject it and replace on success.
                File.Delete(filePath);
                if (File.Exists(sidecarPath)) File.Delete(sidecarPath);
            }

            if (File.Exists(partPath)) File.Delete(partPath);

            using var request = CreateRequest(update.AssetUrl!, acceptGitHubJson: false);
            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return DownloadFailed(UpdateFailureCode.DownloadHttpError);

            long? contentLength = response.Content.Headers.ContentLength;
            if (contentLength is > UpdatePolicy.MaxInstallerBytes)
                return DownloadFailed(UpdateFailureCode.AssetTooLarge);
            if (contentLength.HasValue && contentLength.Value != update.AssetSize)
                return DownloadFailed(UpdateFailureCode.SizeMismatch);

            string actualHash;
            long total = 0;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
            try
            {
                using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var part = new FileStream(
                    partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    using Stream network = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    int read;
                    while ((read = await network.ReadAsync(buffer.AsMemory(0, CopyBufferSize), cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        total += read;
                        if (total > UpdatePolicy.MaxInstallerBytes)
                            return DownloadFailed(UpdateFailureCode.AssetTooLarge);
                        if (total > update.AssetSize)
                            return DownloadFailed(UpdateFailureCode.SizeMismatch);
                        await part.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        hash.AppendData(buffer, 0, read);
                        Report(progress, update.AssetSize > 0 ? total / (double)update.AssetSize : 0);
                    }
                    await part.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                actualHash = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            if (total != update.AssetSize)
                return DownloadFailed(UpdateFailureCode.SizeMismatch);
            if (!HashesEqual(actualHash, expectedHash))
                return DownloadFailed(UpdateFailureCode.ChecksumMismatch);

            // Verified: promote the complete .part file into place in one move.
            File.Move(partPath, filePath, overwrite: true);
            await WriteSidecarAtomicAsync(sidecarPath, expectedHash, cancellationToken).ConfigureAwait(false);
            Report(progress, 1);
            return new UpdateDownloadResult
            {
                Success = true,
                FilePath = filePath,
                Sha256 = expectedHash,
                Bytes = total,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Cleanup(partPath);
            throw;
        }
        catch (OperationCanceledException)
        {
            Cleanup(partPath);
            return DownloadFailed(UpdateFailureCode.Timeout);
        }
        catch (HttpRequestException)
        {
            Cleanup(partPath);
            return DownloadFailed(UpdateFailureCode.Network);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Cleanup(partPath);
            return DownloadFailed(UpdateFailureCode.IoError);
        }
        finally
        {
            Cleanup(partPath);
        }
    }

    /// <summary>
    /// Launches msiexec for an already verified absolute .msi path. Never called
    /// automatically: the Settings page calls this only after explicit confirmation.
    /// </summary>
    public static bool LaunchInstaller(string msiPath)
    {
        try
        {
            ProcessStartInfo info = BuildInstallerStartInfo(msiPath);
            Process? process = Process.Start(info);
            return process is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Pure helper for tests: absolute existing .msi, passive, no restart, shell launch.</summary>
    public static ProcessStartInfo BuildInstallerStartInfo(string msiPath)
    {
        if (string.IsNullOrWhiteSpace(msiPath) || !Path.IsPathFullyQualified(msiPath))
            throw new ArgumentException("Installer path must be absolute.", nameof(msiPath));
        string fullPath = Path.GetFullPath(msiPath);
        if (!string.Equals(Path.GetExtension(fullPath), ".msi", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Installer must be an .msi file.", nameof(msiPath));
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Installer file not found.", fullPath);

        var info = new ProcessStartInfo
        {
            FileName = "msiexec.exe",
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(fullPath) ?? string.Empty,
        };
        info.ArgumentList.Add("/i");
        info.ArgumentList.Add(fullPath);
        info.ArgumentList.Add("/passive");
        info.ArgumentList.Add("/norestart");
        return info;
    }

    private async Task<(string? Hash, UpdateFailureCode Failure)> ResolveExpectedSha256Async(
        UpdateCheckResult update, CancellationToken cancellationToken)
    {
        string? fromDigest = null;
        if (!string.IsNullOrWhiteSpace(update.ExpectedSha256))
        {
            if (!UpdatePolicy.TryParseSha256Digest("sha256:" + update.ExpectedSha256.Trim(), out fromDigest))
                return (null, UpdateFailureCode.ChecksumInvalid);
        }

        if (string.IsNullOrWhiteSpace(update.ChecksumAssetUrl))
        {
            if (fromDigest is null) return (null, UpdateFailureCode.ChecksumMissing);
            return (fromDigest, UpdateFailureCode.None);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_metadataTimeout);
        try
        {
            return await FetchSidecarHashAsync(update.ChecksumAssetUrl!, fromDigest, timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return (null, UpdateFailureCode.ChecksumUnavailable);
        }
    }

    private async Task<(string? Hash, UpdateFailureCode Failure)> FetchSidecarHashAsync(
        string sidecarUrl, string? crossCheckHash, CancellationToken cancellationToken)
    {
        if (!UpdatePolicy.IsOfficialReleaseDownloadUrl(sidecarUrl))
            return (null, UpdateFailureCode.InvalidAssetUrl);
        try
        {
            using var request = CreateRequest(sidecarUrl, acceptGitHubJson: false);
            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return (null, UpdateFailureCode.ChecksumUnavailable);
            byte[]? bytes = await ReadBoundedBytesAsync(
                response, UpdatePolicy.MaxChecksumAssetBytes, cancellationToken).ConfigureAwait(false);
            if (bytes is null) return (null, UpdateFailureCode.ChecksumInvalid);

            string? sidecarHash;
            if (!UpdatePolicy.TryParseSha256File(Encoding.UTF8.GetString(bytes), out sidecarHash)
                || sidecarHash is null)
            {
                return (null, UpdateFailureCode.ChecksumInvalid);
            }
            if (crossCheckHash is not null && !HashesEqual(crossCheckHash, sidecarHash))
                return (null, UpdateFailureCode.ChecksumMismatch);
            return (sidecarHash, UpdateFailureCode.None);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return (null, UpdateFailureCode.ChecksumUnavailable);
        }
        catch (HttpRequestException)
        {
            return (null, UpdateFailureCode.ChecksumUnavailable);
        }
        catch (IOException)
        {
            return (null, UpdateFailureCode.ChecksumUnavailable);
        }
    }

    private HttpRequestMessage CreateRequest(string url, bool acceptGitHubJson)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        // No Authorization, Cookie, token or proxy credential is ever attached.
        request.Headers.TryAddWithoutValidation("User-Agent", "WinControlBar-Updater/" + _currentVersion);
        if (acceptGitHubJson)
        {
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        }
        else
        {
            // Asset bytes and checksum text must be transferred uncompressed
            // so declared asset size and SHA-256 describe the stored file.
            request.Headers.AcceptEncoding.ParseAdd("identity");
        }
        return request;
    }

    private static async Task<byte[]?> ReadBoundedBytesAsync(
        HttpResponseMessage response, int maxBytes, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is long declared && declared > maxBytes) return null;
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, CopyBufferSize), cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (memory.Length + read > maxBytes) return null;
                memory.Write(buffer, 0, read);
            }
            return memory.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task<string> ComputeFileSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using SHA256 sha = SHA256.Create();
        byte[] hash = await sha.ComputeHashAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task WriteSidecarAtomicAsync(string sidecarPath, string hash, CancellationToken cancellationToken)
    {
        string partPath = sidecarPath + PartSuffix;
        string content = hash + "  " + UpdatePolicy.FixedMsiAssetName + "\n";
        try
        {
            await File.WriteAllTextAsync(partPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(partPath, sidecarPath, overwrite: true);
        }
        finally
        {
            Cleanup(partPath);
        }
    }

    private static bool IsExpectedAssetName(string? assetName, StableVersion version)
    {
        if (string.Equals(assetName, UpdatePolicy.FixedMsiAssetName, StringComparison.Ordinal)) return true;
        string versioned = string.Create(
            System.Globalization.CultureInfo.InvariantCulture, $"WinControlBar-Setup-x64-{version}.msi");
        return string.Equals(assetName, versioned, StringComparison.Ordinal);
    }

    private static bool HashesEqual(string left, string right)
    {
        if (left.Length != right.Length) return false;
        return CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(left.ToLowerInvariant()),
            System.Text.Encoding.ASCII.GetBytes(right.ToLowerInvariant()));
    }

    private static void Report(IProgress<double>? progress, double value)
    {
        if (progress is null) return;
        try
        {
            progress.Report(Math.Clamp(value, 0d, 1d));
        }
        catch
        {
            // A consumer's progress callback must never break verification.
        }
    }

    private static void Cleanup(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup of a .part file; the destination is never touched.
        }
    }

    private static UpdateFailureCode UpdateFailureCodeForStatus(HttpStatusCode status) => status switch
    {
        HttpStatusCode.NotFound => UpdateFailureCode.NotFound,
        HttpStatusCode.TooManyRequests => UpdateFailureCode.RateLimited,
        _ => UpdateFailureCode.HttpError,
    };

    private static UpdateCheckResult FailedResult(UpdateFailureCode code) => new()
    {
        State = UpdateCheckState.Failed,
        FailureCode = code,
    };

    private static UpdateDownloadResult DownloadFailed(UpdateFailureCode code) => new()
    {
        Success = false,
        FailureCode = code,
    };

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UpdateService));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttpClient) _http.Dispose();
    }
}
