using System.Globalization;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using WinControlBar.Hub.Core.Json;
using WinControlBar.Hub.Core.Models;

namespace WinControlBar.Hub.Core.Runtime;

/// <summary>Outcome of loading <c>provider-runtime.json</c> without failing Hub startup.</summary>
public sealed record ProviderRuntimeLoadResult(
    IReadOnlyList<ProviderRuntimeConfig> Configs,
    bool Corrupt);

/// <summary>
/// Durable managed-Provider startup configuration at
/// <c>&lt;state-dir&gt;/provider-runtime.json</c>. The schema is a closed set
/// and is versioned independently of <c>deployments.json</c>. Writes are
/// atomic (same-directory temp file + replace) and both the state directory and
/// the file are restricted to the current user. Corrupt/out-of-bound files fail
/// closed to an empty configuration without throwing and never start anything.
/// </summary>
public sealed class ProviderRuntimeStore
{
    public const int SchemaVersion = 1;
    public const int MaxFileBytes = 256 * 1024;
    public const string FileName = ProviderRuntimeRules.RuntimeFileName;

    private const int MaxDepth = 8;
    private static readonly string[] RootRequired = { "schemaVersion", "providers" };
    private static readonly string[] RootAllowed = { "schemaVersion", "providers" };
    private static readonly string[] ProviderRequired =
    {
        "providerId", "program", "arguments", "workingDirectory", "version", "sha256", "enabled", "updatedAt",
    };

    private static readonly string[] ProviderAllowed = ProviderRequired;

    private readonly object _ioGate = new();

    public ProviderRuntimeStore(string stateDir)
    {
        if (string.IsNullOrWhiteSpace(stateDir))
            throw new ArgumentException("stateDir must be a non-empty path", nameof(stateDir));
        try
        {
            StateDir = Path.GetFullPath(stateDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException("stateDir is not a valid path", nameof(stateDir));
        }
        FilePath = Path.Combine(StateDir, FileName);
    }

    public string StateDir { get; }
    public string FilePath { get; }

    /// <summary>
    /// Reads and validates the runtime config file. Missing file means empty
    /// configuration; any I/O, JSON, schema or semantic error returns an empty
    /// list with <see cref="ProviderRuntimeLoadResult.Corrupt"/> set. This method
    /// never throws and never executes anything.
    /// </summary>
    public ProviderRuntimeLoadResult LoadOrEmpty()
    {
        lock (_ioGate)
        {
            try
            {
                return new ProviderRuntimeLoadResult(LoadCore(), Corrupt: false);
            }
            catch (Exception)
            {
                return new ProviderRuntimeLoadResult(Array.Empty<ProviderRuntimeConfig>(), Corrupt: true);
            }
        }
    }

    /// <summary>Atomically persists the complete configuration set.</summary>
    public void Save(IReadOnlyList<ProviderRuntimeConfig> configs)
    {
        ArgumentNullException.ThrowIfNull(configs);
        lock (_ioGate)
        {
            try
            {
                SaveCore(configs);
            }
            catch (HubApiException ex) when (ex.Status == 500 && ex.Code == "provider_runtime_store_failed")
            {
                throw;
            }
            catch (Exception)
            {
                throw StoreFailed();
            }
        }
    }

    private List<ProviderRuntimeConfig> LoadCore()
    {
        EnsureStateDir();
        if (Directory.Exists(FilePath))
            throw new FormatException("runtime config path is a directory");
        if (!File.Exists(FilePath))
            return new List<ProviderRuntimeConfig>();

        FileAttributes attributes = File.GetAttributes(FilePath);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new FormatException("runtime config path is not a regular file");
        ApplyFileAcl(FilePath);

        byte[] raw;
        using (var stream = new FileStream(
                   FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (stream.Length > MaxFileBytes)
                throw new FormatException("runtime config file is too large");
            using var buffer = new MemoryStream((int)Math.Min(stream.Length, MaxFileBytes));
            stream.CopyTo(buffer);
            raw = buffer.ToArray();
        }
        if (raw.Length == 0 || raw.Length > MaxFileBytes)
            throw new FormatException("runtime config file is empty or too large");

        using JsonDocument document = StrictJson.Parse(
            raw, MaxFileBytes, MaxDepth, "provider_runtime_store_failed", 500);
        JsonElement root = ExpectClosedObject(document.RootElement, RootRequired, RootAllowed);
        if (ExpectLong(root.GetProperty("schemaVersion")) != SchemaVersion)
            throw new FormatException("unsupported runtime config schemaVersion");
        JsonElement providersElement = root.GetProperty("providers");
        if (providersElement.ValueKind != JsonValueKind.Array)
            throw new FormatException("providers must be an array");
        if (providersElement.GetArrayLength() > ProviderRuntimeRules.MaxConfigs)
            throw new FormatException("too many runtime configs");

        var result = new List<ProviderRuntimeConfig>(providersElement.GetArrayLength());
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement item in providersElement.EnumerateArray())
        {
            JsonElement provider = ExpectClosedObject(item, ProviderRequired, ProviderAllowed);
            string providerId = ExpectString(provider.GetProperty("providerId"));
            if (!ProviderRuntimeRules.IsValidProviderId(providerId) || !seen.Add(providerId))
                throw new FormatException("invalid or duplicate providerId");

            string rawProgram = ExpectString(provider.GetProperty("program"));
            if (!ProviderRuntimeRules.TryNormalizeProgramPath(rawProgram, out string program))
                throw new FormatException("invalid program");

            JsonElement argumentsElement = provider.GetProperty("arguments");
            if (argumentsElement.ValueKind != JsonValueKind.Array)
                throw new FormatException("arguments must be an array");
            var rawArguments = new List<string>(argumentsElement.GetArrayLength());
            foreach (JsonElement argument in argumentsElement.EnumerateArray())
            {
                if (argument.ValueKind != JsonValueKind.String)
                    throw new FormatException("argument must be a string");
                rawArguments.Add(argument.GetString() ?? "");
            }
            if (!ProviderRuntimeRules.TryValidateArguments(rawArguments, out IReadOnlyList<string> arguments))
                throw new FormatException("invalid arguments");

            string? workingDirectory = ExpectNullableString(provider.GetProperty("workingDirectory"));
            if (!ProviderRuntimeRules.TryNormalizeWorkingDirectory(workingDirectory, out string? normalizedWorkingDirectory))
                throw new FormatException("invalid workingDirectory");

            string? version = ExpectNullableString(provider.GetProperty("version"));
            if (!ProviderRuntimeRules.TryValidateVersion(version, out string? normalizedVersion))
                throw new FormatException("invalid version");

            string sha256 = ExpectString(provider.GetProperty("sha256"));
            if (!ProviderRuntimeRules.IsLowerHexSha256(sha256))
                throw new FormatException("invalid sha256");

            JsonElement enabledElement = provider.GetProperty("enabled");
            if (enabledElement.ValueKind != JsonValueKind.True)
                throw new FormatException("enabled must be true");

            double updatedAt = ExpectFiniteNonNegativeNumber(provider.GetProperty("updatedAt"));

            result.Add(new ProviderRuntimeConfig(
                providerId,
                program,
                arguments,
                normalizedWorkingDirectory,
                normalizedVersion,
                sha256,
                updatedAt));
        }

        result.Sort((left, right) => string.CompareOrdinal(left.ProviderId, right.ProviderId));
        return result;
    }

    private void SaveCore(IReadOnlyList<ProviderRuntimeConfig> configs)
    {
        if (configs.Count > ProviderRuntimeRules.MaxConfigs)
            throw StoreFailed();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = configs.OrderBy(c => c.ProviderId, StringComparer.Ordinal).ToList();
        var providerTrees = new List<object?>(ordered.Count);
        foreach (ProviderRuntimeConfig config in ordered)
        {
            if (config is null || !ProviderRuntimeRules.IsValidProviderId(config.ProviderId) ||
                !seen.Add(config.ProviderId) ||
                !ProviderRuntimeRules.TryNormalizeProgramPath(config.Program, out string program) ||
                !ProviderRuntimeRules.TryValidateArguments(config.Arguments, out IReadOnlyList<string> arguments) ||
                !ProviderRuntimeRules.TryNormalizeWorkingDirectory(config.WorkingDirectory, out string? workingDirectory) ||
                !ProviderRuntimeRules.TryValidateVersion(config.Version, out string? version) ||
                !ProviderRuntimeRules.IsLowerHexSha256(config.Sha256) ||
                !ProviderRuntimeRules.IsFiniteNonNegative(config.UpdatedAt))
            {
                throw StoreFailed();
            }

            var argumentTrees = new List<object?>(arguments.Count);
            foreach (string argument in arguments)
                argumentTrees.Add(argument);

            providerTrees.Add(new OrderedMap(
                ("providerId", config.ProviderId),
                ("program", program),
                ("arguments", argumentTrees),
                ("workingDirectory", workingDirectory),
                ("version", version),
                ("sha256", config.Sha256),
                ("enabled", true),
                ("updatedAt", config.UpdatedAt)));
        }

        byte[] bytes = ModelJson.Serialize(new OrderedMap(
            ("schemaVersion", SchemaVersion),
            ("providers", providerTrees)));
        if (bytes.Length > MaxFileBytes)
            throw StoreFailed();

        EnsureStateDir();
        if (Directory.Exists(FilePath))
            throw StoreFailed();
        if (File.Exists(FilePath) && (File.GetAttributes(FilePath) & FileAttributes.ReparsePoint) != 0)
            throw StoreFailed();

        string tmp = FilePath + ".tmp." + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) +
                     "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ApplyFileAcl(tmp);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(FilePath))
                File.Move(tmp, FilePath, overwrite: true);
            else
                File.Move(tmp, FilePath);
        }
        catch
        {
            try
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
            catch
            {
                // Best-effort cleanup; original error wins.
            }
            throw;
        }
    }

    private static JsonElement ExpectClosedObject(JsonElement value, string[] required, string[] allowed)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new FormatException("expected object");
        foreach (string key in required)
        {
            if (!value.TryGetProperty(key, out _))
                throw new FormatException("missing field");
        }
        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (Array.IndexOf(allowed, property.Name) < 0)
                throw new FormatException("unknown field");
        }
        return value;
    }

    private static string ExpectString(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new FormatException("expected string");
        return value.GetString() ?? "";
    }

    private static string? ExpectNullableString(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String)
            throw new FormatException("expected string or null");
        return value.GetString();
    }

    private static long ExpectLong(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long number))
            throw new FormatException("expected integer");
        return number;
    }

    private static double ExpectFiniteNonNegativeNumber(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double number) ||
            !ProviderRuntimeRules.IsFiniteNonNegative(number))
        {
            throw new FormatException("expected finite non-negative number");
        }
        return number;
    }

    private void EnsureStateDir()
    {
        if (File.Exists(StateDir))
            throw StoreFailed();
        if (Directory.Exists(StateDir))
        {
            if ((File.GetAttributes(StateDir) & FileAttributes.ReparsePoint) != 0)
                throw StoreFailed();
        }
        else
        {
            Directory.CreateDirectory(StateDir);
        }
        ApplyDirectoryAcl(StateDir);
    }

    private static void ApplyDirectoryAcl(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            SecurityIdentifier sid = CurrentUserSid();
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            FileSystemAclExtensions.SetAccessControl(new DirectoryInfo(directory), security);
        }
        else
        {
            File.SetUnixFileMode(
                directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void ApplyFileAcl(string file)
    {
        if (OperatingSystem.IsWindows())
        {
            SecurityIdentifier sid = CurrentUserSid();
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                sid, FileSystemRights.FullControl, AccessControlType.Allow));
            FileSystemAclExtensions.SetAccessControl(new FileInfo(file), security);
        }
        else
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier CurrentUserSid()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User ?? throw new InvalidOperationException("current user SID is unavailable");
    }

    private static HubApiException StoreFailed() =>
        new(500, "provider_runtime_store_failed", "provider runtime store operation failed");
}
