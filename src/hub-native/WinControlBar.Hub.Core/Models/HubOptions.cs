using System.Globalization;

namespace WinControlBar.Hub.Core.Models;

public enum HubCommandLineKind
{
    Run,
    Help,
    Version,
    Error,
}

public sealed record HubCommandLineResult(
    HubCommandLineKind Kind,
    HubOptions? Options = null,
    string? Error = null);

/// <summary>
/// Process-start options for the native Hub. Runtime configuration is fixed for
/// one process lifetime; there is no HTTP endpoint that changes these values.
/// </summary>
public sealed record HubOptions
{
    public required string StateDir { get; init; }
    public string? CatalogFile { get; init; }
    public string? V4CatalogFile { get; init; }
    public int Port { get; init; }
    public double LeaseTtlSec { get; init; } = HubCommandLine.DefaultLeaseTtlSec;
    public bool NoBridge { get; init; }
    public bool LegacyProviderPublish { get; init; }
    public bool NoLogFile { get; init; }
    public string? LogFile { get; init; }
    public bool NoHook { get; init; }
    public string? HookDll { get; init; }
    public bool Background { get; init; }

    public string? EffectiveLogFile => NoLogFile ? null : LogFile ?? Path.Combine(StateDir, "hub.log");

    public string HubFile => Path.Combine(StateDir, "hub.json");
    public string BridgeFile => Path.Combine(StateDir, "bridge.json");
    public string LockFile => Path.Combine(StateDir, "hub.lock");
}

public static class HubCommandLine
{
    public const string ProductName = "WinControlBar.Hub";
    public const string RuntimeName = "wincontrolbar-hub-native";
    public const string Version = "0.1.0-foundation";
    public const double DefaultLeaseTtlSec = 6.0;
    public const double MinLeaseTtlSec = 0.5;
    public const double MaxLeaseTtlSec = 300.0;
    public const int MinPort = 0;
    public const int MaxPort = 65535;

    public static string VersionLine => ProductName + " " + Version;

    public static string DefaultStateDir()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, "WinControlBarDeck", "v2");
    }

    public static string HelpText =>
        """
        WinControlBar.Hub - pure runtime Hub for WinControlBar

        Usage:
          WinControlBar.Hub.exe [options]

        Options:
          --state-dir DIR              State directory (default: %LOCALAPPDATA%\WinControlBarDeck\v2)
          --catalog-file FILE          Legacy v2 catalog file (read-only compatibility)
          --v4-catalog-file FILE       Optional narrowing v4 catalog (default: compiled v4 catalog)
          --port N                     Loopback HTTP port, 0..65535 (default: 0, OS-assigned)
          --lease-ttl SEC              Provider lease TTL, 0.5..300 (default: 6.0)
          --no-bridge                  Disable the proto2 TCP bridge and bridge.json
          --legacy-provider-publish    Enable frozen legacy /v2/providers/* mutations (default: off)
          --log-file FILE              Log path (default: <state-dir>/hub.log)
          --no-log-file                Disable file logging
          --no-hook                    Disable future Hook injection/watchdog
          --hook-dll FILE              Hook DLL path for future injection
          --background                 Reserved for per-user login autostart
          --version                    Print version and exit
          --help, -h                   Print this help and exit

        The native Hub is loopback-only. Provider credentials, read credentials and
        management credentials are separate roles and are never printed to logs.
        """;

    public static HubCommandLineResult Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Any(a => a is "--help" or "-h"))
            return new HubCommandLineResult(HubCommandLineKind.Help);
        if (args.Any(a => a == "--version"))
            return new HubCommandLineResult(HubCommandLineKind.Version);
        try
        {
            var options = ParseCore(args);
            return new HubCommandLineResult(HubCommandLineKind.Run, options);
        }
        catch (HubOptionException ex)
        {
            return new HubCommandLineResult(HubCommandLineKind.Error, Error: ex.Message);
        }
    }

    private static HubOptions ParseCore(IReadOnlyList<string> args)
    {
        string stateDir = DefaultStateDir();
        string? catalogFile = null;
        string? v4CatalogFile = null;
        string? logFile = null;
        string? hookDll = null;
        int port = 0;
        double leaseTtl = DefaultLeaseTtlSec;
        bool noBridge = false;
        bool legacyProviderPublish = false;
        bool noLogFile = false;
        bool noHook = false;
        bool background = false;

        for (int i = 0; i < args.Count; i++)
        {
            string rawArg = args[i] ?? throw new HubOptionException("argument must not be null");
            if (!rawArg.StartsWith("--", StringComparison.Ordinal))
                throw new HubOptionException("unexpected argument: " + rawArg);

            string name = rawArg;
            string? inlineValue = null;
            int eq = rawArg.IndexOf('=');
            if (eq >= 0)
            {
                name = rawArg[..eq];
                inlineValue = rawArg[(eq + 1)..];
            }

            string? Value()
            {
                if (inlineValue is not null)
                {
                    if (inlineValue.Length == 0)
                        throw new HubOptionException($"option {name} requires a value");
                    return inlineValue;
                }
                if (i + 1 >= args.Count)
                    throw new HubOptionException($"option {name} requires a value");
                string candidate = args[++i] ?? "";
                if (candidate.Length == 0 || candidate.StartsWith("--", StringComparison.Ordinal))
                    throw new HubOptionException($"option {name} requires a value");
                return candidate;
            }

            void FlagOnly()
            {
                if (inlineValue is not null)
                    throw new HubOptionException($"option {name} does not take a value");
            }

            switch (name)
            {
                case "--state-dir":
                    stateDir = RequirePath(Value(), name);
                    break;
                case "--catalog-file":
                    catalogFile = RequirePath(Value(), name);
                    break;
                case "--v4-catalog-file":
                    v4CatalogFile = RequirePath(Value(), name);
                    break;
                case "--log-file":
                    logFile = RequirePath(Value(), name);
                    break;
                case "--hook-dll":
                    hookDll = RequirePath(Value(), name);
                    break;
                case "--port":
                {
                    string value = Value()!;
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out port) ||
                        port < MinPort || port > MaxPort)
                    {
                        throw new HubOptionException($"--port must be an integer in {MinPort}..{MaxPort}");
                    }
                    break;
                }
                case "--lease-ttl":
                {
                    string value = Value()!;
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out leaseTtl) ||
                        !double.IsFinite(leaseTtl) ||
                        leaseTtl < MinLeaseTtlSec || leaseTtl > MaxLeaseTtlSec)
                    {
                        throw new HubOptionException($"--lease-ttl must be a finite number in {MinLeaseTtlSec:0.0}..{MaxLeaseTtlSec:0.0}");
                    }
                    break;
                }
                case "--no-bridge":
                    FlagOnly();
                    noBridge = true;
                    break;
                case "--legacy-provider-publish":
                    FlagOnly();
                    legacyProviderPublish = true;
                    break;
                case "--no-log-file":
                    FlagOnly();
                    noLogFile = true;
                    break;
                case "--no-hook":
                    FlagOnly();
                    noHook = true;
                    break;
                case "--background":
                    FlagOnly();
                    background = true;
                    break;
                default:
                    throw new HubOptionException("unknown option: " + name);
            }
        }

        if (noLogFile && logFile is not null)
            throw new HubOptionException("--no-log-file and --log-file cannot be combined");

        return new HubOptions
        {
            StateDir = stateDir,
            CatalogFile = catalogFile,
            V4CatalogFile = v4CatalogFile,
            Port = port,
            LeaseTtlSec = leaseTtl,
            NoBridge = noBridge,
            LegacyProviderPublish = legacyProviderPublish,
            NoLogFile = noLogFile,
            LogFile = logFile,
            NoHook = noHook,
            HookDll = hookDll,
            Background = background,
        };
    }

    private static string RequirePath(string? value, string option)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new HubOptionException($"option {option} requires a non-empty path");
        try
        {
            return Path.GetFullPath(value);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new HubOptionException($"option {option} has an invalid path");
        }
    }

    private sealed class HubOptionException : Exception
    {
        public HubOptionException(string message) : base(message)
        {
        }
    }
}
