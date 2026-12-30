using System.Globalization;
using System.Text.Json;

namespace WinControlBar.App.Drafting;

/// <summary>
/// Controlled failure for a provider backend proposal or its per-user store.
/// Codes are safe to surface through the MCP error boundary; file paths are
/// carried separately as JSON-path-like values, never raw OS paths.
/// </summary>
public sealed class ProviderBackendProposalException : Exception
{
    public ProviderBackendProposalException(string code, string? path = null, string detail = "")
        : base(code + (path is null ? "" : " at " + path) + (detail.Length == 0 ? "" : ": " + detail))
    {
        Code = code;
        Path = path;
    }

    public string Code { get; }
    public string? Path { get; }
}

/// <summary>
/// A pending Provider backend launch proposal attached to one draft. This is
/// data only: nothing in the App starts, registers or approves the executable
/// from this record. A later explicit user approval flow hashes the path.
/// </summary>
public sealed class ProviderBackendProposal
{
    public string DraftId { get; init; } = "";
    public string ProviderId { get; init; } = "";
    public string ExecutablePath { get; init; } = "";
    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();
    public string? WorkingDirectory { get; init; }
    public string? Version { get; init; }
    public DateTimeOffset ProposedAt { get; init; }
}

/// <summary>
/// Small per-user JSON store for pending Provider backend proposals. The file
/// lives beside the v4 draft store under LOCALAPPDATA and is written with a
/// same-directory temporary file plus atomic replace. Reads are fail-closed:
/// a corrupt file yields no entries; an upsert over a corrupt file throws a
/// controlled store_corrupt error instead of overwriting user data.
/// </summary>
public sealed class ProviderBackendProposalStore
{
    public const int SchemaVersion = 1;
    public const int MaxArguments = 64;
    public const int MaxArgumentLength = 256;
    public const int MaxPathLength = 1024;
    public const int MaxFileBytes = 512 * 1024;
    public const int MaxProposals = 512;

    private static readonly string[] RootFields = { "schemaVersion", "proposals" };
    private static readonly string[] EntryFields =
    {
        "draftId", "providerId", "executablePath", "arguments",
        "workingDirectory", "version", "proposedAt"
    };
    private static readonly string[] EntryRequired =
    {
        "draftId", "providerId", "executablePath", "arguments", "proposedAt"
    };

    private readonly object _gate = new();
    private readonly string _path;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WinControlBarDeck",
        "provider-backend-proposals.json");

    public string FilePath => _path;

    public ProviderBackendProposalStore(string? path = null)
    {
        string effective = string.IsNullOrWhiteSpace(path) ? DefaultPath : path;
        if (!TryNormalizeLocalAbsolutePath(effective, out string normalized))
            throw new ProviderBackendProposalException("invalid_store_path");
        _path = normalized;
    }

    /// <summary>
    /// Recommended root for newly written providers:
    /// %APPDATA%\WinControlBar\providers (optionally with one provider id segment).
    /// </summary>
    public static string RecommendedRoot(string? providerId = null)
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrEmpty(appData))
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            appData = Path.Combine(profile, "AppData", "Roaming");
        }
        string root = Path.Combine(appData, "WinControlBar", "providers");
        if (string.IsNullOrEmpty(providerId))
            return root;
        if (!IsValidProviderId(providerId))
            throw new ArgumentException("invalid provider id", nameof(providerId));
        return Path.Combine(root, providerId);
    }

    public static bool IsUnderRecommendedRoot(string? path, string? providerId = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        string full;
        string root;
        try
        {
            if (!TryNormalizeLocalAbsolutePath(path, out full))
                return false;
            root = Path.GetFullPath(RecommendedRoot(providerId));
        }
        catch
        {
            return false;
        }
        string normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string normalizedFull = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(normalizedFull, normalizedRoot, StringComparison.OrdinalIgnoreCase))
            return true;
        return normalizedFull.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
               normalizedFull.StartsWith(normalizedRoot + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsValidProviderId(string? value)
    {
        if (!IsValidLowerId(value))
            return false;
        return !value!.EndsWith('.');
    }

    public static bool IsValidVersion(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 32)
            return false;
        if (value == "." || value == "..")
            return false;
        foreach (char c in value)
        {
            bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') ||
                      c == '.' || c == '_' || c == '+' || c == '-';
            if (!ok)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Normalizes a drive-letter absolute Windows path with Path.GetFullPath.
    /// Relative paths, UNC/device paths, control characters and overlong paths
    /// are rejected.
    /// </summary>
    public static bool TryNormalizeLocalAbsolutePath(string? value, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrEmpty(value) || value.Length < 3 || value.Length > MaxPathLength)
            return false;
        char drive = value[0];
        if (!((drive >= 'A' && drive <= 'Z') || (drive >= 'a' && drive <= 'z')))
            return false;
        if (value[1] != ':')
            return false;
        if (value[2] != '\\' && value[2] != '/')
            return false;
        foreach (char c in value)
        {
            if (char.IsControl(c))
                return false;
        }
        try
        {
            if (!Path.IsPathFullyQualified(value))
                return false;
            string full = Path.GetFullPath(value);
            if (full.Length > MaxPathLength)
                return false;
            if (full.StartsWith(@"\\", StringComparison.Ordinal) ||
                full.StartsWith("//", StringComparison.Ordinal))
                return false;
            normalized = full;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Save(ProviderBackendProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ProviderBackendProposal normalized = NormalizeProposal(proposal);
        lock (_gate)
        {
            var entries = LoadAllLocked();
            if (entries == null)
                throw new ProviderBackendProposalException("store_corrupt");
            entries.RemoveAll(existing => string.Equals(existing.DraftId, normalized.DraftId, StringComparison.Ordinal));
            entries.Add(normalized);
            entries.Sort((a, b) => string.CompareOrdinal(a.DraftId, b.DraftId));
            WriteAllLocked(entries);
        }
    }

    public bool TryGet(string draftId, out ProviderBackendProposal? proposal)
    {
        proposal = null;
        if (!IsValidLowerId(draftId))
            return false;
        lock (_gate)
        {
            var entries = LoadAllLocked();
            if (entries == null)
                return false;
            foreach (var entry in entries)
            {
                if (string.Equals(entry.DraftId, draftId, StringComparison.Ordinal))
                {
                    proposal = Clone(entry);
                    return true;
                }
            }
            return false;
        }
    }

    public ProviderBackendProposal? TryGet(string draftId)
        => TryGet(draftId, out var proposal) ? proposal : null;

    public ProviderBackendProposal? Get(string draftId)
    {
        return TryGet(draftId, out var proposal) ? proposal : null;
    }

    public IReadOnlyList<ProviderBackendProposal> List()
    {
        lock (_gate)
        {
            var entries = LoadAllLocked();
            if (entries == null)
                return Array.Empty<ProviderBackendProposal>();
            return entries.Select(Clone).ToList().AsReadOnly();
        }
    }

    public bool Remove(string draftId)
    {
        if (!IsValidLowerId(draftId))
            return false;
        lock (_gate)
        {
            var entries = LoadAllLocked();
            if (entries == null)
                return false;
            int removed = entries.RemoveAll(entry => string.Equals(entry.DraftId, draftId, StringComparison.Ordinal));
            if (removed == 0)
                return false;
            WriteAllLocked(entries);
            return true;
        }
    }

    private static ProviderBackendProposal NormalizeProposal(ProviderBackendProposal proposal)
    {
        if (!IsValidLowerId(proposal.DraftId) || proposal.DraftId.EndsWith('.'))
            throw new ProviderBackendProposalException("invalid_argument", "$.draftId");
        if (!IsValidProviderId(proposal.ProviderId))
            throw new ProviderBackendProposalException("invalid_argument", "$.providerId");
        if (!TryNormalizeLocalAbsolutePath(proposal.ExecutablePath, out string executablePath))
            throw new ProviderBackendProposalException("invalid_argument", "$.executablePath");

        IReadOnlyList<string> sourceArgs = proposal.Arguments ?? Array.Empty<string>();
        if (sourceArgs.Count > MaxArguments)
            throw new ProviderBackendProposalException("invalid_argument", "$.arguments");
        var arguments = new string[sourceArgs.Count];
        for (int i = 0; i < sourceArgs.Count; i++)
        {
            string? arg = sourceArgs[i];
            if (arg == null || arg.Length < 1 || arg.Length > MaxArgumentLength ||
                arg.IndexOf('\0') >= 0 || arg.IndexOf('\r') >= 0 || arg.IndexOf('\n') >= 0)
            {
                throw new ProviderBackendProposalException("invalid_argument", "$.arguments");
            }
            arguments[i] = arg;
        }

        string? workingDirectory = null;
        if (proposal.WorkingDirectory != null)
        {
            if (!TryNormalizeLocalAbsolutePath(proposal.WorkingDirectory, out string normalizedWorkingDirectory))
                throw new ProviderBackendProposalException("invalid_argument", "$.workingDirectory");
            workingDirectory = normalizedWorkingDirectory;
        }

        string? version = proposal.Version;
        if (version != null && !IsValidVersion(version))
            throw new ProviderBackendProposalException("invalid_argument", "$.version");

        DateTimeOffset proposedAt = proposal.ProposedAt == default
            ? DateTimeOffset.UtcNow
            : proposal.ProposedAt.ToUniversalTime();

        return new ProviderBackendProposal
        {
            DraftId = proposal.DraftId,
            ProviderId = proposal.ProviderId,
            ExecutablePath = executablePath,
            Arguments = arguments.AsReadOnly(),
            WorkingDirectory = workingDirectory,
            Version = version,
            ProposedAt = proposedAt,
        };
    }

    private static ProviderBackendProposal Clone(ProviderBackendProposal source)
        => new()
        {
            DraftId = source.DraftId,
            ProviderId = source.ProviderId,
            ExecutablePath = source.ExecutablePath,
            Arguments = source.Arguments.ToArray().AsReadOnly(),
            WorkingDirectory = source.WorkingDirectory,
            Version = source.Version,
            ProposedAt = source.ProposedAt,
        };

    private static bool IsValidLowerId(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 48)
            return false;
        if (value[0] < 'a' || value[0] > 'z')
            return false;
        for (int i = 1; i < value.Length; i++)
        {
            char c = value[i];
            bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') ||
                      c == '_' || c == '.' || c == '-';
            if (!ok)
                return false;
        }
        return true;
    }

    private List<ProviderBackendProposal>? LoadAllLocked()
    {
        if (!File.Exists(_path))
            return new List<ProviderBackendProposal>();
        try
        {
            byte[] bytes;
            using (var stream = new FileStream(
                _path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                4096,
                FileOptions.SequentialScan))
            {
                if (stream.Length > MaxFileBytes)
                    return null;
                int length = checked((int)stream.Length);
                bytes = new byte[length];
                int offset = 0;
                while (offset < length)
                {
                    int read = stream.Read(bytes, offset, length - offset);
                    if (read <= 0)
                        return null;
                    offset += read;
                }
            }
            return ParseDocument(bytes);
        }
        catch
        {
            return null;
        }
    }

    private static List<ProviderBackendProposal>? ParseDocument(byte[] bytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            if (!HasOnlyFields(root, RootFields, RootFields))
                return null;
            if (!root.TryGetProperty("schemaVersion", out var sv) ||
                sv.ValueKind != JsonValueKind.Number || !sv.TryGetInt32(out int schema) ||
                schema != SchemaVersion)
            {
                return null;
            }
            if (!root.TryGetProperty("proposals", out var proposals) ||
                proposals.ValueKind != JsonValueKind.Array || proposals.GetArrayLength() > MaxProposals)
            {
                return null;
            }
            var result = new List<ProviderBackendProposal>(proposals.GetArrayLength());
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in proposals.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                    return null;
                if (!HasOnlyFields(element, EntryFields, EntryRequired))
                    return null;
                string? draftId = OptionalString(element, "draftId");
                string? providerId = OptionalString(element, "providerId");
                string? executablePath = OptionalString(element, "executablePath");
                string? proposedAtText = OptionalString(element, "proposedAt");
                if (draftId == null || providerId == null || executablePath == null || proposedAtText == null)
                    return null;
                if (!DateTimeOffset.TryParseExact(
                        proposedAtText,
                        "O",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out DateTimeOffset proposedAt))
                {
                    return null;
                }
                if (!element.TryGetProperty("arguments", out var argsEl) ||
                    argsEl.ValueKind != JsonValueKind.Array || argsEl.GetArrayLength() > MaxArguments)
                {
                    return null;
                }
                var args = new List<string>(argsEl.GetArrayLength());
                foreach (var argEl in argsEl.EnumerateArray())
                {
                    if (argEl.ValueKind != JsonValueKind.String)
                        return null;
                    string? arg = argEl.GetString();
                    if (arg == null || arg.Length < 1 || arg.Length > MaxArgumentLength ||
                        arg.IndexOf('\0') >= 0 || arg.IndexOf('\r') >= 0 || arg.IndexOf('\n') >= 0)
                    {
                        return null;
                    }
                    args.Add(arg);
                }
                string? workingDirectory = null;
                if (element.TryGetProperty("workingDirectory", out var wdEl) && wdEl.ValueKind != JsonValueKind.Null)
                {
                    if (wdEl.ValueKind != JsonValueKind.String)
                        return null;
                    workingDirectory = wdEl.GetString();
                    if (workingDirectory == null)
                        return null;
                }
                string? version = null;
                if (element.TryGetProperty("version", out var verEl) && verEl.ValueKind != JsonValueKind.Null)
                {
                    if (verEl.ValueKind != JsonValueKind.String)
                        return null;
                    version = verEl.GetString();
                    if (version == null)
                        return null;
                }
                ProviderBackendProposal normalized;
                try
                {
                    normalized = NormalizeProposal(new ProviderBackendProposal
                    {
                        DraftId = draftId,
                        ProviderId = providerId,
                        ExecutablePath = executablePath,
                        Arguments = args.AsReadOnly(),
                        WorkingDirectory = workingDirectory,
                        Version = version,
                        ProposedAt = proposedAt,
                    });
                }
                catch (ProviderBackendProposalException)
                {
                    return null;
                }
                if (!seen.Add(normalized.DraftId))
                    return null;
                result.Add(normalized);
            }
            return result;
        }
        catch
        {
            return null;
        }
    }

    private static bool HasOnlyFields(JsonElement element, string[] allowed, string[] required)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (Array.IndexOf(allowed, property.Name) < 0)
                return false;
            if (!seen.Add(property.Name))
                return false;
        }
        foreach (string name in required)
        {
            if (!seen.Contains(name))
                return false;
        }
        return true;
    }

    private static string? OptionalString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        return value.GetString();
    }

    private void WriteAllLocked(IReadOnlyList<ProviderBackendProposal> proposals)
    {
        byte[] bytes = SerializeDocument(proposals);
        string? directory = Path.GetDirectoryName(_path);
        if (string.IsNullOrEmpty(directory))
            throw new ProviderBackendProposalException("invalid_store_path");
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch
        {
            throw new ProviderBackendProposalException("store_io_error");
        }
        string temp = Path.Combine(
            directory,
            "." + Path.GetFileName(_path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(
                temp,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, _path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch
            {
            }
            throw new ProviderBackendProposalException("store_io_error");
        }
    }

    private static byte[] SerializeDocument(IReadOnlyList<ProviderBackendProposal> proposals)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WriteStartArray("proposals");
            foreach (var proposal in proposals)
            {
                writer.WriteStartObject();
                writer.WriteString("draftId", proposal.DraftId);
                writer.WriteString("providerId", proposal.ProviderId);
                writer.WriteString("executablePath", proposal.ExecutablePath);
                writer.WriteStartArray("arguments");
                foreach (string arg in proposal.Arguments)
                    writer.WriteStringValue(arg);
                writer.WriteEndArray();
                if (proposal.WorkingDirectory == null)
                    writer.WriteNull("workingDirectory");
                else
                    writer.WriteString("workingDirectory", proposal.WorkingDirectory);
                if (proposal.Version == null)
                    writer.WriteNull("version");
                else
                    writer.WriteString("version", proposal.Version);
                writer.WriteString(
                    "proposedAt",
                    proposal.ProposedAt.ToUniversalTime().UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }
}
