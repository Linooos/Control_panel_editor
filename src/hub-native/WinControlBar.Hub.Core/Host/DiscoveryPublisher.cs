using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using WinControlBar.Hub.Core.Models;

namespace WinControlBar.Hub.Core.Host;

/// <summary>Raised when another live process already owns <c>hub.lock</c>.</summary>
public sealed class HubAlreadyRunningException : Exception
{
    public HubAlreadyRunningException() : base("another hub holds the state-dir lock")
    {
    }
}

/// <summary>
/// Owns the single-instance lock, current-user-only state-directory protection,
/// and atomic discovery-file publication/cleanup for one Hub process. The lock
/// is a held <see cref="FileStream"/> opened with <see cref="FileShare.None"/>;
/// mere file existence is never treated as liveness.
/// </summary>
public sealed class DiscoveryPublisher : IDisposable
{
    private readonly HubOptions _options;
    private readonly HubRuntimeIdentity _identity;
    private FileStream? _lockStream;
    private int _disposed;

    private DiscoveryPublisher(HubOptions options, HubRuntimeIdentity identity, FileStream lockStream)
    {
        _options = options;
        _identity = identity;
        _lockStream = lockStream;
    }

    public string StateDir => _options.StateDir;
    public bool HoldsLock => Volatile.Read(ref _lockStream) is not null;

    public static DiscoveryPublisher Acquire(HubOptions options, HubRuntimeIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(identity);

        string stateDir = Path.GetFullPath(options.StateDir);
        bool directoryExisted = Directory.Exists(stateDir);
        if (!directoryExisted)
        {
            Directory.CreateDirectory(stateDir);
            RestrictDirectory(stateDir);
        }

        FileStream stream;
        try
        {
            stream = new FileStream(
                options.LockFile,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.None);
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            throw new HubAlreadyRunningException();
        }

        try
        {
            // Do not touch a live owner's state directory; only apply the ACL
            // after this process has acquired the lock.
            if (directoryExisted) RestrictDirectory(stateDir);
            RestrictFile(options.LockFile);
            stream.SetLength(0);
            byte[] pidBytes = HubWireJson.Utf8NoBom.GetBytes(identity.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n");
            stream.Write(pidBytes, 0, pidBytes.Length);
            stream.Flush(flushToDisk: true);
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        return new DiscoveryPublisher(options, identity, stream);
    }

    /// <summary>
    /// Writes <c>bridge.json</c> first (when enabled), then <c>hub.json</c>, both
    /// atomically with current-user-only ACLs. Must be called only after the
    /// HTTP listener and bridge start decision are final.
    /// </summary>
    public void Publish(int hubPort, int? bridgePort, LegacyCatalogInfo legacyCatalog)
    {
        if (_disposed != 0) throw new ObjectDisposedException(nameof(DiscoveryPublisher));
        if (_lockStream is null) throw new InvalidOperationException("discovery publisher no longer holds the lock");
        if (hubPort < 1 || hubPort > 65535) throw new ArgumentOutOfRangeException(nameof(hubPort));
        if (bridgePort.HasValue && (bridgePort.Value < 1 || bridgePort.Value > 65535))
            throw new ArgumentOutOfRangeException(nameof(bridgePort));

        legacyCatalog ??= LegacyCatalogInfo.Unavailable;

        if (bridgePort.HasValue)
        {
            var bridgeDoc = new BridgeDiscoveryDocument
            {
                Proto = DiscoveryContract.Proto,
                Api = DiscoveryContract.Api,
                HubInstanceId = _identity.HubInstanceId,
                Host = DiscoveryContract.LoopbackHost,
                Port = bridgePort.Value,
                BridgeToken = _identity.BridgeToken,
                SchemaVersion = legacyCatalog.SchemaVersion,
                CatalogVersion = legacyCatalog.CatalogVersion,
                CatalogHash = legacyCatalog.CatalogHash,
            };
            AtomicWriteJson(_options.BridgeFile, bridgeDoc);
        }

        var hubDoc = new HubDiscoveryDocument
        {
            Api = DiscoveryContract.Api,
            Proto = DiscoveryContract.Proto,
            HubInstanceId = _identity.HubInstanceId,
            Url = "http://" + DiscoveryContract.LoopbackHost + ":" + hubPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Port = hubPort,
            Token = _identity.ProviderToken,
            ReadToken = _identity.ReadToken,
            ManageToken = _identity.ManageToken,
            Pid = _identity.Pid,
            StartedAt = _identity.StartedAtSeconds,
            LeaseTtlSec = _options.LeaseTtlSec,
            SchemaVersion = legacyCatalog.SchemaVersion,
            CatalogVersion = legacyCatalog.CatalogVersion,
            CatalogHash = legacyCatalog.CatalogHash,
            CatalogAvailable = legacyCatalog.Available,
            Runtime = HubCommandLine.RuntimeName,
            RuntimeVersion = HubCommandLine.Version,
        };
        AtomicWriteJson(_options.HubFile, hubDoc);
    }

    private void AtomicWriteJson<T>(string finalPath, T document)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document, new JsonSerializerOptions
        {
            WriteIndented = false,
        });
        if (bytes.Length > DiscoveryContract.MaxDiscoveryBytes)
            throw new InvalidOperationException("discovery document exceeds 64 KiB");

        string directory = Path.GetDirectoryName(finalPath) ?? _options.StateDir;
        string tempPath = Path.Combine(
            directory,
            Path.GetFileName(finalPath) + ".tmp." + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "." + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = new FileStream(
                tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }
            RestrictFile(tempPath);
            File.Move(tempPath, finalPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // Best-effort cleanup; the original error is propagated.
            }
            throw;
        }
    }

    /// <summary>
    /// Deletes discovery files only when they still carry this process's
    /// hubInstanceId, then releases the single-instance lock.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        try
        {
            DeleteIfOwned(_options.HubFile);
            DeleteIfOwned(_options.BridgeFile);
        }
        finally
        {
            FileStream? stream = Interlocked.Exchange(ref _lockStream, null);
            if (stream is not null)
            {
                try { stream.Dispose(); }
                catch { /* releasing the OS lock is best-effort */ }
            }
        }
    }

    private void DeleteIfOwned(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path));
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("hubInstanceId", out JsonElement idElement) &&
                idElement.ValueKind == JsonValueKind.String &&
                string.Equals(idElement.GetString(), _identity.HubInstanceId, StringComparison.Ordinal))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Never delete an unparseable or foreign discovery file.
        }
    }

    internal static bool IsSharingViolation(IOException ex)
    {
        int code = ex.HResult & 0xFFFF;
        return code is 32 or 33;
    }

    private static void RestrictDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            RestrictWindowsDirectory(path);
            return;
        }
        try
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("cannot restrict state directory permissions", ex);
        }
    }

    private static void RestrictFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            RestrictWindowsFile(path);
            return;
        }
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("cannot restrict file permissions", ex);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void RestrictWindowsDirectory(string path)
    {
        SecurityIdentifier sid = CurrentUserSid();
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(sid);
        security.AddAccessRule(new FileSystemAccessRule(
            sid,
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        new DirectoryInfo(path).SetAccessControl(security);
    }

    [SupportedOSPlatform("windows")]
    private static void RestrictWindowsFile(string path)
    {
        SecurityIdentifier sid = CurrentUserSid();
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(sid);
        security.AddAccessRule(new FileSystemAccessRule(
            sid,
            FileSystemRights.FullControl,
            InheritanceFlags.None,
            PropagationFlags.None,
            AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(security);
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier CurrentUserSid()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User ?? throw new UnauthorizedAccessException("current Windows user has no SID");
    }
}
