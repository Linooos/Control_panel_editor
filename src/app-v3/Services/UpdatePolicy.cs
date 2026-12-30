using System.Globalization;
using System.Text.RegularExpressions;

namespace WinControlBar.App.Services;

/// <summary>Comparable stable SemVer (no pre-release or build metadata).</summary>
public readonly record struct StableVersion(int Major, int Minor, int Patch)
{
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");

    public static bool operator >(StableVersion left, StableVersion right) => left.CompareTo(right) > 0;
    public static bool operator <(StableVersion left, StableVersion right) => left.CompareTo(right) < 0;
    public static bool operator >=(StableVersion left, StableVersion right) => left.CompareTo(right) >= 0;
    public static bool operator <=(StableVersion left, StableVersion right) => left.CompareTo(right) <= 0;

    public int CompareTo(StableVersion other)
    {
        int result = Major.CompareTo(other.Major);
        if (result != 0) return result;
        result = Minor.CompareTo(other.Minor);
        if (result != 0) return result;
        return Patch.CompareTo(other.Patch);
    }
}

/// <summary>Asset chosen from a release after name, URL, size and checksum checks.</summary>
public sealed record SelectedUpdateAsset(
    GitHubAssetDto Asset,
    GitHubAssetDto? ChecksumAsset,
    string? ExpectedSha256);

/// <summary>
/// Pure, dependency-free update rules (no HTTP, no UI) so they can be unit
/// tested and reused by <see cref="UpdateService"/>.
/// </summary>
public static class UpdatePolicy
{
    public const string OfficialRepository = "Linooos/Control_panel_editor";
    public const string OfficialApiLatestReleaseUrl =
        "https://api.github.com/repos/Linooos/Control_panel_editor/releases/latest";
    public const string OfficialDownloadPrefix =
        "https://github.com/Linooos/Control_panel_editor/releases/download/";
    public const string FixedMsiAssetName = "WinControlBar-Setup-x64.msi";
    public const int MaxReleaseNotesChars = 2000;
    public const long MaxInstallerBytes = 250L * 1024 * 1024;
    public const int MaxChecksumAssetBytes = 16 * 1024;
    public const int MaxReleaseResponseBytes = 1024 * 1024;

    private static readonly Regex TagPattern = new(
        @"^v?(?<major>[0-9]+)\.(?<minor>[0-9]+)\.(?<patch>[0-9]+)$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex VersionPattern = new(
        @"^(?<major>[0-9]+)\.(?<minor>[0-9]+)\.(?<patch>[0-9]+)$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DigestPattern = new(
        @"^sha256:(?<hash>[0-9a-fA-F]{64})$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ChecksumFilePattern = new(
        @"^(?<hash>[0-9a-fA-F]{64})(?=[\s*]|$)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Parses a stable release tag such as "v0.0.2" or "0.0.2".</summary>
    public static bool TryParseStableTag(string? tag, out StableVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(tag)) return false;
        return TryParseWithPattern(TagPattern, tag.Trim(), out version);
    }

    /// <summary>Parses an already-normalized product version "x.y.z".</summary>
    public static bool TryParseStableVersion(string? value, out StableVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        return TryParseWithPattern(VersionPattern, value.Trim(), out version);
    }

    public static bool IsLegacyBaseline(StableVersion version) =>
        version.Major == 0 && version.Minor == 0 && version.Patch == 0;

    /// <summary>True when candidate is a newer stable release than current.</summary>
    public static bool IsNewer(StableVersion candidate, StableVersion current) => candidate > current;

    /// <summary>
    /// Only HTTPS GitHub download URLs for this exact repository are accepted;
    /// arbitrary hosts, userinfo, queries, fragments and other repos are rejected.
    /// </summary>
    public static bool IsOfficialReleaseDownloadUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        // Reject raw path tricks before System.Uri normalizes dot segments or
        // backslashes into an apparently official-looking path.
        if (url.Contains('\\') || url.Contains("%2e", StringComparison.OrdinalIgnoreCase)
            || url.Contains("%2f", StringComparison.OrdinalIgnoreCase)
            || url.Contains("%5c", StringComparison.OrdinalIgnoreCase))
            return false;
        if (url.Contains("/./", StringComparison.Ordinal) || url.Contains("/../", StringComparison.Ordinal)
            || url.EndsWith("/..", StringComparison.Ordinal) || url.EndsWith("/.", StringComparison.Ordinal))
            return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return false;
        if (!uri.IsDefaultPort || uri.Port != 443) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)) return false;
        if (!uri.AbsolutePath.StartsWith("/Linooos/Control_panel_editor/releases/download/", StringComparison.OrdinalIgnoreCase))
            return false;
        string tail = uri.AbsolutePath["/Linooos/Control_panel_editor/releases/download/".Length..];
        if (tail.Length == 0 || tail.EndsWith('/') || tail.Contains("//", StringComparison.Ordinal)) return false;
        if (tail.Contains('\\') || tail.Contains("..", StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>Validates and selects the fixed-name MSI, its checksum source and expected hash.</summary>
    public static bool TrySelectMsiAsset(
        GitHubReleaseDto? release,
        StableVersion version,
        out SelectedUpdateAsset? selection,
        out UpdateFailureCode failure)
    {
        selection = null;
        failure = UpdateFailureCode.None;
        if (release?.Assets is null) { failure = UpdateFailureCode.AssetMissing; return false; }

        string versionedName = string.Create(
            CultureInfo.InvariantCulture, $"WinControlBar-Setup-x64-{version}.msi");
        GitHubAssetDto? msi = FindExact(release.Assets, FixedMsiAssetName)
            ?? FindExact(release.Assets, versionedName);
        if (msi is null) { failure = UpdateFailureCode.AssetMissing; return false; }

        if (!IsOfficialReleaseDownloadUrl(msi.BrowserDownloadUrl))
        {
            failure = UpdateFailureCode.InvalidAssetUrl;
            return false;
        }
        if (msi.Size <= 0) { failure = UpdateFailureCode.InvalidAssetSize; return false; }
        if (msi.Size > MaxInstallerBytes) { failure = UpdateFailureCode.AssetTooLarge; return false; }

        // Prefer a published .sha256 sidecar asset; its URL must be official too.
        GitHubAssetDto? sidecar = FindExact(release.Assets, msi.Name + ".sha256");
        if (sidecar is null && !string.Equals(msi.Name, FixedMsiAssetName, StringComparison.Ordinal))
            sidecar = FindExact(release.Assets, FixedMsiAssetName + ".sha256");

        string? digestHash = null;
        bool digestPresent = !string.IsNullOrWhiteSpace(msi.Digest);
        if (digestPresent)
        {
            if (!TryParseSha256Digest(msi.Digest, out digestHash))
            {
                failure = UpdateFailureCode.ChecksumInvalid;
                return false;
            }
        }

        if (sidecar is not null)
        {
            if (!IsOfficialReleaseDownloadUrl(sidecar.BrowserDownloadUrl))
            {
                failure = UpdateFailureCode.InvalidAssetUrl;
                return false;
            }
            if (sidecar.Size <= 0 || sidecar.Size > MaxChecksumAssetBytes)
            {
                failure = UpdateFailureCode.ChecksumInvalid;
                return false;
            }
            selection = new SelectedUpdateAsset(msi, sidecar, digestHash);
            return true;
        }

        if (!digestPresent || digestHash is null)
        {
            // No checksum at all: fail closed, never install an unverified MSI.
            failure = UpdateFailureCode.ChecksumMissing;
            return false;
        }
        selection = new SelectedUpdateAsset(msi, null, digestHash);
        return true;
    }

    /// <summary>Parses the GitHub asset "digest" field: exactly "sha256:&lt;64 hex&gt;".</summary>
    public static bool TryParseSha256Digest(string? digest, out string? hash)
    {
        hash = null;
        if (string.IsNullOrWhiteSpace(digest)) return false;
        Match match = DigestPattern.Match(digest.Trim());
        if (!match.Success) return false;
        hash = match.Groups["hash"].Value.ToLowerInvariant();
        return true;
    }

    /// <summary>Parses the leading 64-hex checksum token of a .sha256 file.</summary>
    public static bool TryParseSha256File(string? content, out string? hash)
    {
        hash = null;
        if (string.IsNullOrWhiteSpace(content)) return false;
        string text = content.TrimStart('\uFEFF').TrimStart();
        Match match = ChecksumFilePattern.Match(text);
        if (!match.Success) return false;
        hash = match.Groups["hash"].Value.ToLowerInvariant();
        return true;
    }

    /// <summary>Trims release notes to a bounded plain-text length for the settings card.</summary>
    public static string BoundReleaseNotes(string? body, int maxChars = MaxReleaseNotesChars)
    {
        if (maxChars <= 0) return string.Empty;
        if (string.IsNullOrWhiteSpace(body)) return string.Empty;
        string text = body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
        if (text.Length <= maxChars) return text;
        if (maxChars == 1) return "…";
        return text[..(maxChars - 1)].TrimEnd() + "…";
    }

    /// <summary>Accepts only HTTPS release pages for this exact repository (used for display metadata).</summary>
    public static bool IsOfficialReleasePageUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return false;
        if (!uri.IsDefaultPort || uri.Port != 443) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            return false;
        return uri.AbsolutePath.StartsWith("/Linooos/Control_panel_editor/releases/", StringComparison.OrdinalIgnoreCase);
    }

    private static GitHubAssetDto? FindExact(System.Collections.Generic.IEnumerable<GitHubAssetDto> assets, string name)
    {
        foreach (GitHubAssetDto asset in assets)
        {
            if (asset is not null && string.Equals(asset.Name, name, StringComparison.Ordinal)) return asset;
        }
        return null;
    }

    private static bool TryParseWithPattern(Regex pattern, string text, out StableVersion version)
    {
        version = default;
        Match match = pattern.Match(text);
        if (!match.Success) return false;
        if (!int.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int major) ||
            !int.TryParse(match.Groups["minor"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int minor) ||
            !int.TryParse(match.Groups["patch"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int patch))
        {
            return false;
        }
        version = new StableVersion(major, minor, patch);
        return true;
    }
}
