using System.Text.Json.Serialization;

namespace WinControlBar.App.Services;

/// <summary>Result state of one manual update check.</summary>
public enum UpdateCheckState
{
    NoUpdate,
    UpdateAvailable,
    Unsupported,
    Failed,
}

/// <summary>Stable, user-mappable failure identifiers. Raw exceptions are never exposed by the UI.</summary>
public enum UpdateFailureCode
{
    None,
    Network,
    Timeout,
    HttpError,
    NotFound,
    RateLimited,
    ResponseTooLarge,
    InvalidJson,
    InvalidRelease,
    ReleaseNotStable,
    UnsupportedTag,
    LegacyBaseline,
    AssetMissing,
    InvalidAssetUrl,
    InvalidAssetSize,
    AssetTooLarge,
    ChecksumMissing,
    ChecksumUnavailable,
    ChecksumInvalid,
    ChecksumMismatch,
    SizeMismatch,
    DownloadHttpError,
    IoError,
    InstallerLaunchFailed,
    Unexpected,
}

/// <summary>GitHub Releases "latest release" response fields used by the updater.</summary>
public sealed class GitHubReleaseDto
{
    [JsonPropertyName("tag_name")]
    public string? TagName { get; set; }

    [JsonPropertyName("draft")]
    public bool Draft { get; set; }

    [JsonPropertyName("prerelease")]
    public bool Prerelease { get; set; }

    [JsonPropertyName("body")]
    public string? Body { get; set; }

    [JsonPropertyName("published_at")]
    public DateTimeOffset? PublishedAt { get; set; }

    [JsonPropertyName("html_url")]
    public string? HtmlUrl { get; set; }

    [JsonPropertyName("assets")]
    public List<GitHubAssetDto>? Assets { get; set; }
}

/// <summary>One asset in the GitHub release JSON. Only official download URLs are accepted.</summary>
public sealed class GitHubAssetDto
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("browser_download_url")]
    public string? BrowserDownloadUrl { get; set; }

    [JsonPropertyName("digest")]
    public string? Digest { get; set; }
}

/// <summary>
/// Outcome of a check. Version is normalized x.y.z (null when unknown);
/// VersionDisplay is the UI form with a leading "v". ExpectedSha256 is the
/// resolved lowercase SHA-256: CheckForUpdatesAsync prefers the official
/// ".sha256" release asset and otherwise uses the GitHub asset digest.
/// (Pure EvaluateRelease fills it only from the digest.)
/// </summary>
public sealed record UpdateCheckResult
{
    public UpdateCheckState State { get; init; }
    public string? Version { get; init; }
    public string? VersionDisplay => Version is null ? null : "v" + Version;
    public string? Notes { get; init; }
    public string? ReleaseUrl { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
    public string? AssetName { get; init; }
    public string? AssetUrl { get; init; }
    public long AssetSize { get; init; }
    public string? ExpectedSha256 { get; init; }
    public string? ChecksumAssetName { get; init; }
    public string? ChecksumAssetUrl { get; init; }
    public UpdateFailureCode FailureCode { get; init; } = UpdateFailureCode.None;
}

/// <summary>Outcome of downloading and SHA-256 verifying the installer.</summary>
public sealed record UpdateDownloadResult
{
    public bool Success { get; init; }
    public string? FilePath { get; init; }
    public string? Sha256 { get; init; }
    public long Bytes { get; init; }
    public bool ReusedExisting { get; init; }
    public UpdateFailureCode FailureCode { get; init; } = UpdateFailureCode.None;
}
