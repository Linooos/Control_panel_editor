using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace WinControlBar.App.Services;

/// <summary>
/// Product version of the App, published from the single repository source
/// version.json into the assembly InformationalVersion at build time.
/// This is the SemVer product version only; internal Hub runtime API and
/// v4 schema versions are independent.
/// </summary>
public static class AppVersion
{
    private static readonly Regex StableSemVer = new(
        @"^(?<major>[0-9]+)\.(?<minor>[0-9]+)\.(?<patch>[0-9]+)$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Raw assembly informational version, kept only for diagnostics.</summary>
    public static string Raw { get; }

    /// <summary>Normalized stable SemVer, for example "0.0.1" (never contains build metadata).</summary>
    public static string Current { get; }

    /// <summary>User-facing version with a leading "v", for example "v0.0.1".</summary>
    public static string Display => "v" + Current;

    static AppVersion()
    {
        Assembly assembly = typeof(AppVersion).Assembly;
        string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Raw = informational ?? assembly.GetName().Version?.ToString() ?? string.Empty;
        Current = TryNormalize(informational, out string normalized)
            ? normalized
            : TryNormalizeAssemblyVersion(assembly.GetName().Version, out normalized)
                ? normalized
                : "0.0.0";
    }

    /// <summary>
    /// Normalizes a stable x.y.z product version. SemVer build metadata after
    /// '+' (for example "0.0.1+abc123") is ignored. Pre-release suffixes are
    /// not product versions and are rejected.
    /// </summary>
    public static bool TryNormalize(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;

        string text = value.Trim();
        int plus = text.IndexOf('+');
        if (plus >= 0) text = text[..plus].TrimEnd();

        Match match = StableSemVer.Match(text);
        if (!match.Success) return false;
        if (!int.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int major)
            || !int.TryParse(match.Groups["minor"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int minor)
            || !int.TryParse(match.Groups["patch"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int patch))
        {
            return false;
        }

        normalized = string.Create(CultureInfo.InvariantCulture, $"{major}.{minor}.{patch}");
        return true;
    }

    private static bool TryNormalizeAssemblyVersion(Version? version, out string normalized)
    {
        normalized = string.Empty;
        if (version is null || version.Major < 0 || version.Minor < 0 || version.Build < 0) return false;
        normalized = string.Create(CultureInfo.InvariantCulture, $"{version.Major}.{version.Minor}.{version.Build}");
        return true;
    }
}
