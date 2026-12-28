using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinControlBar.App.Validation;

namespace WinControlBar.App.Drafting;

public sealed class ControlDraftStoreException : Exception
{
    public ControlDraftStoreException(
        string code,
        string? path = null,
        string detail = "",
        string? validationCode = null,
        string? validationPath = null)
        : base(code + (path is null ? "" : " at " + path) + (detail.Length == 0 ? "" : ": " + detail))
    {
        Code = code;
        Path = path;
        ValidationCode = validationCode;
        ValidationPath = validationPath;
    }

    public string Code { get; }
    public string? Path { get; }
    public string? ValidationCode { get; }
    public string? ValidationPath { get; }
}

public static class ControlDraftStatus
{
    public const string Draft = "draft";
    public const string ReadyForReview = "ready_for_review";
}

public sealed class ControlDraftValidation
{
    public bool Ok { get; init; }
    public string? Code { get; init; }
    public string? Path { get; init; }
}

public sealed class ControlDraftItem
{
    public string Id { get; init; } = "";
    public string Slot { get; init; } = "";
    public string Kind { get; init; } = "";
    public ControlPropsV4 Props { get; init; } = new();
}

public sealed class ControlDraftEnvelope
{
    public int DraftSchemaVersion { get; init; } = ControlGroupDraftStore.DraftSchemaVersion;
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Template { get; init; } = "";
    public IReadOnlyList<ControlDraftItem> Items { get; init; } = Array.Empty<ControlDraftItem>();
}

public sealed class ControlDraftRecord
{
    public ControlDraftEnvelope Envelope { get; init; } = new();
    public string BaseSha256 { get; init; } = "";
    public string Status { get; init; } = ControlDraftStatus.Draft;
    public ControlDraftValidation? Validation { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed class ControlGroupDraftStore
{
    public const int DraftSchemaVersion = 1;
    public const int MaxEnvelopeBytes = 64 * 1024;
    public const int MaxDraftsTotal = 64;
    public const int MaxMetaBytes = 16 * 1024;
    public const int DefaultLockTimeoutMs = 5000;
    public const int MaxLockTimeoutMs = 30000;

    private const string EnvelopeFileName = "envelope.json";
    private const string MetaFileName = "meta.json";
    private const string LockFileName = "store.lock";
    private const string DraftsDirectoryName = "drafts";
    private const string TempDirectoryName = "tmp";
    private const int ParserNestingGuard = 256;
    private const int LockRetryMinDelayMs = 1;
    private const int LockRetryMaxDelayMs = 20;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly HashSet<string> ReservedDeviceStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly string[] EnvelopeFields =
        { "draftSchemaVersion", "id", "title", "template", "items" };
    private static readonly string[] DraftItemFields = { "id", "slot", "kind", "props" };
    private static readonly string[] MetaFields =
        { "draftSchemaVersion", "id", "state", "baseSha256", "validation", "updatedAt" };

    private readonly object _gate = new();
    private readonly string _root;
    private readonly string _draftsDir;
    private readonly string _tmpDir;
    private readonly int _lockTimeoutMs;

    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WinControlBarDeck",
        "control-group-drafts-v4");

    public string RootPath => _root;

    public ControlGroupDraftStore(string? root = null, TimeSpan? lockTimeout = null)
    {
        _root = NormalizeRoot(root ?? DefaultRoot);
        _draftsDir = Path.Combine(_root, DraftsDirectoryName);
        _tmpDir = Path.Combine(_root, TempDirectoryName);
        double requestedMs = (lockTimeout ?? TimeSpan.FromMilliseconds(DefaultLockTimeoutMs)).TotalMilliseconds;
        _lockTimeoutMs = double.IsNaN(requestedMs) || requestedMs <= 0
            ? 0
            : (int)Math.Min(MaxLockTimeoutMs, Math.Ceiling(requestedMs));
        lock (_gate)
        {
            EnsureLayout();
        }
    }

    public IReadOnlyList<ControlDraftRecord> ListDrafts()
    {
        lock (_gate)
        {
            using var storeLock = AcquireStoreFileLock();
            var entries = EnumerateDraftEntries();
            var records = new List<ControlDraftRecord>(entries.Count);
            foreach (var (name, _) in entries.OrderBy(entry => entry.Name, StringComparer.Ordinal))
            {
                var parts = LoadStoredParts(name, requireValidEnvelope: true);
                records.Add(BuildRecord(parts.Envelope!, parts.Meta));
            }
            return records.AsReadOnly();
        }
    }

    public ControlDraftRecord ReadDraft(string id)
    {
        lock (_gate)
        {
            using var storeLock = AcquireStoreFileLock();
            var parts = LoadStoredParts(id, requireValidEnvelope: true);
            return BuildRecord(parts.Envelope!, parts.Meta);
        }
    }

    public ControlDraftRecord CreateDraft(byte[] envelopeUtf8, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(envelopeUtf8);
        lock (_gate)
        {
            using var storeLock = AcquireStoreFileLock();
            var parsed = ValidateEnvelopeBytesForWrite(envelopeUtf8);
            EnsureValidStoredId(parsed.Envelope.Id);
            EnsureLayout();

            var entries = EnumerateDraftEntries();
            foreach (var entry in entries)
            {
                if (!string.Equals(entry.Name, parsed.Envelope.Id, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.Equals(entry.Name, parsed.Envelope.Id, StringComparison.Ordinal))
                    throw Error("draft_id_collision");
                throw Error("draft_exists");
            }
            if (entries.Count >= MaxDraftsTotal)
                throw Error("quota_exceeded");

            string finalDir = Path.Combine(_draftsDir, parsed.Envelope.Id);
            string stagingDir = Path.Combine(_tmpDir, "stage-" + Guid.NewGuid().ToString("N"));
            DateTimeOffset stamp = NormalizeNow(now);
            var meta = new Meta
            {
                Id = parsed.Envelope.Id,
                State = ControlDraftStatus.Draft,
                BaseSha256 = parsed.BaseSha256,
                Validation = null,
                UpdatedAt = stamp,
            };
            byte[] metaBytes = EncodeMeta(meta);

            try
            {
                Directory.CreateDirectory(stagingDir);
                EnsureNoReparseChain(stagingDir);
                WriteNewFileFlushed(Path.Combine(stagingDir, EnvelopeFileName), parsed.CanonicalBytes);
                WriteNewFileFlushed(Path.Combine(stagingDir, MetaFileName), metaBytes);
                EnsureNoReparseChain(stagingDir);
                EnsureNoReparseChain(_draftsDir);
                Directory.Move(stagingDir, finalDir);
            }
            catch (ControlDraftStoreException)
            {
                CleanupOwnedDirectory(stagingDir);
                throw;
            }
            catch (IOException)
            {
                CleanupOwnedDirectory(stagingDir);
                if (Directory.Exists(finalDir))
                    throw Error("draft_exists");
                throw Error("store_io_error");
            }
            catch (UnauthorizedAccessException)
            {
                CleanupOwnedDirectory(stagingDir);
                throw Error("store_io_error");
            }

            var stored = LoadStoredParts(parsed.Envelope.Id, requireValidEnvelope: true);
            return BuildRecord(stored.Envelope!, stored.Meta);
        }
    }

    public ControlDraftRecord CreateDraft(string envelopeJson, DateTimeOffset? now = null)
        => CreateDraft(EncodeEnvelopeText(envelopeJson), now);

    public ControlDraftRecord UpdateDraft(
        string id,
        byte[] envelopeUtf8,
        string baseSha256,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(envelopeUtf8);
        lock (_gate)
        {
            using var storeLock = AcquireStoreFileLock();
            EnsureValidStoredId(id);
            var current = LoadStoredParts(id, requireValidEnvelope: true);
            if (!string.Equals(baseSha256, current.Meta.BaseSha256, StringComparison.Ordinal))
                throw Error("base_sha_mismatch");

            var parsed = ValidateEnvelopeBytesForWrite(envelopeUtf8);
            if (!string.Equals(parsed.Envelope.Id, id, StringComparison.Ordinal))
                throw Error("draft_id_mismatch");

            var newMeta = new Meta
            {
                Id = id,
                State = ControlDraftStatus.Draft,
                BaseSha256 = parsed.BaseSha256,
                Validation = null,
                UpdatedAt = NormalizeNow(now),
            };
            byte[] metaBytes = EncodeMeta(newMeta);

            EnsureNoReparseChain(current.DirectoryPath);
            WriteFileAtomic(Path.Combine(current.DirectoryPath, EnvelopeFileName), parsed.CanonicalBytes);
            WriteFileAtomic(Path.Combine(current.DirectoryPath, MetaFileName), metaBytes);

            var stored = LoadStoredParts(id, requireValidEnvelope: true);
            return BuildRecord(stored.Envelope!, stored.Meta);
        }
    }

    public ControlDraftRecord UpdateDraft(
        string id,
        string envelopeJson,
        string baseSha256,
        DateTimeOffset? now = null)
        => UpdateDraft(id, EncodeEnvelopeText(envelopeJson), baseSha256, now);

    public ControlDraftValidation ValidateDraft(
        string id,
        string? baseSha256 = null,
        DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            using var storeLock = AcquireStoreFileLock();
            var parts = LoadStoredParts(id, requireValidEnvelope: false);
            if (baseSha256 is not null &&
                !string.Equals(baseSha256, parts.Meta.BaseSha256, StringComparison.Ordinal))
            {
                throw Error("base_sha_mismatch");
            }

            ControlDraftValidation validation = parts.ValidationFailure ??
                new ControlDraftValidation { Ok = true };
            var newMeta = new Meta
            {
                Id = parts.Meta.Id,
                State = validation.Ok ? parts.Meta.State : ControlDraftStatus.Draft,
                BaseSha256 = parts.Meta.BaseSha256,
                Validation = validation,
                UpdatedAt = NormalizeNow(now),
            };
            EnsureNoReparseChain(parts.DirectoryPath);
            WriteFileAtomic(
                Path.Combine(parts.DirectoryPath, MetaFileName),
                EncodeMeta(newMeta));
            return CloneValidation(validation);
        }
    }

    public ControlDraftRecord RequestReview(
        string id,
        string baseSha256,
        DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            using var storeLock = AcquireStoreFileLock();
            var parts = LoadStoredParts(id, requireValidEnvelope: true);
            if (!string.Equals(baseSha256, parts.Meta.BaseSha256, StringComparison.Ordinal))
                throw Error("base_sha_mismatch");
            if (parts.Meta.Validation is null)
                throw Error("validation_required");
            if (!parts.Meta.Validation.Ok)
                throw Error("validation_failed");

            var newMeta = new Meta
            {
                Id = parts.Meta.Id,
                State = ControlDraftStatus.ReadyForReview,
                BaseSha256 = parts.Meta.BaseSha256,
                Validation = CloneValidation(parts.Meta.Validation),
                UpdatedAt = NormalizeNow(now),
            };
            EnsureNoReparseChain(parts.DirectoryPath);
            WriteFileAtomic(
                Path.Combine(parts.DirectoryPath, MetaFileName),
                EncodeMeta(newMeta));
            return BuildRecord(parts.Envelope!, newMeta);
        }
    }

    private static ControlDraftStoreException Error(
        string code,
        string? path = null,
        string detail = "",
        string? validationCode = null,
        string? validationPath = null)
        => new(code, path, detail, validationCode, validationPath);

    private enum LockPathProbe
    {
        PlainOrMissing,
        Unsafe,
        Unreadable,
    }

    /// <summary>
    /// Classifies the fixed lock-token path without trusting file content. A
    /// directory or reparse point at the token path is Unsafe. A transient
    /// attribute error (including the delete-pending handoff window) is
    /// Unreadable and must be retried like contention instead of surfacing as
    /// store_io_error.
    /// </summary>
    private static LockPathProbe ProbeLockPath(string path)
    {
        try
        {
            FileAttributes attrs = File.GetAttributes(path);
            if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                return LockPathProbe.Unsafe;
            return LockPathProbe.PlainOrMissing;
        }
        catch (FileNotFoundException)
        {
            return LockPathProbe.PlainOrMissing;
        }
        catch (DirectoryNotFoundException)
        {
            return LockPathProbe.PlainOrMissing;
        }
        catch (IOException)
        {
            return LockPathProbe.Unreadable;
        }
        catch (UnauthorizedAccessException)
        {
            return LockPathProbe.Unreadable;
        }
    }

    /// <summary>
    /// Exclusive cross-instance / cross-process lease for one store root. The
    /// rendezvous token is an exclusively opened handle (FileShare.None) on
    /// tmp/store.lock with DeleteOnClose: the file is never read, written or
    /// trusted as state, the OS drops the handle when the holder dies, and a
    /// zero-byte residue left by a crash is opened (and then removed) like any
    /// other acquisition. Path shape is fixed (plain file name under the
    /// already-validated tmp directory) and re-checked on every attempt so a
    /// reparse point, directory or ADS alias cannot be substituted.
    ///
    /// Under contention Windows can surface ERROR_ACCESS_DENIED (5) as well
    /// as ERROR_SHARING_VIOLATION (32) while a holder's DeleteOnClose token is
    /// being unlinked and is delete-pending; both are contention, not storage
    /// failure, and share the same bounded jittered backoff. Only a proven
    /// directory/reparse token object fails as path_unsafe; exhausting the
    /// deadline fails closed as store_busy.
    /// </summary>
    private StoreFileLock AcquireStoreFileLock()
    {
        string lockPath = Path.Combine(_tmpDir, LockFileName);
        long deadline = Environment.TickCount64 + _lockTimeoutMs;
        int delayMs = LockRetryMinDelayMs;
        while (true)
        {
            EnsureLayout();
            EnsureNoReparseChain(lockPath, includeSelf: false);
            if (ProbeLockPath(lockPath) == LockPathProbe.Unsafe)
                throw Error("path_unsafe");

            try
            {
                var stream = new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    1,
                    FileOptions.DeleteOnClose);
                LockPathProbe opened = ProbeLockPath(lockPath);
                if (opened == LockPathProbe.PlainOrMissing)
                    return new StoreFileLock(lockPath, stream);
                stream.Dispose();
                if (opened == LockPathProbe.Unsafe)
                    throw Error("path_unsafe");
                // Unreadable after open: drop the token and retry under the
                // same bounded deadline rather than reporting store_io_error.
            }
            catch (ControlDraftStoreException)
            {
                throw;
            }
            catch (IOException)
            {
                // Sharing violation, or the token is between delete-on-close
                // transitions. Retry until the bounded deadline.
            }
            catch (UnauthorizedAccessException)
            {
                // ERROR_ACCESS_DENIED is returned for a delete-pending
                // DeleteOnClose token during handoff (and for ACL denial).
                // Fail closed on the deadline below; a substituted directory
                // or reparse object is still reported as path_unsafe.
                if (ProbeLockPath(lockPath) == LockPathProbe.Unsafe)
                    throw Error("path_unsafe");
            }

            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
                throw Error("store_busy");
            int sleep = Math.Min(delayMs, (int)Math.Min(remaining, int.MaxValue)) + Random.Shared.Next(0, 3);
            Thread.Sleep(sleep);
            delayMs = Math.Min(LockRetryMaxDelayMs, delayMs * 2);
        }
    }

    private static DateTimeOffset NormalizeNow(DateTimeOffset? now)
        => (now ?? DateTimeOffset.UtcNow).ToUniversalTime();

    private static byte[] EncodeEnvelopeText(string text)
    {
        if (text is null)
            throw Error("invalid_draft", "$", validationCode: "invalid_json", validationPath: "$");
        try
        {
            return StrictUtf8.GetBytes(text);
        }
        catch (EncoderFallbackException)
        {
            throw Error("invalid_draft", "$", validationCode: "invalid_json", validationPath: "$");
        }
    }

    private static string NormalizeRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw Error("invalid_root");
        string full;
        try
        {
            if (!Path.IsPathFullyQualified(root))
                throw Error("invalid_root");
            full = Path.GetFullPath(root);
        }
        catch (ControlDraftStoreException)
        {
            throw;
        }
        catch (Exception)
        {
            throw Error("invalid_root");
        }

        if (full.StartsWith(@"\\", StringComparison.Ordinal) ||
            full.StartsWith("//", StringComparison.Ordinal))
        {
            throw Error("invalid_root");
        }

        string? volumeRoot = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(volumeRoot))
            throw Error("invalid_root");
        full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string volumeTrimmed = volumeRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(full, volumeTrimmed, StringComparison.OrdinalIgnoreCase))
            throw Error("invalid_root");

        string remainder = full.Substring(volumeRoot.Length);
        string[] segments = remainder.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            throw Error("invalid_root");

        for (int i = 0; i < segments.Length; i++)
        {
            string segment = segments[i];
            if (!IsPlainSegment(segment))
                throw Error("invalid_root");
            if (i > 0 &&
                string.Equals(segments[i - 1], "WinControlBarDeck", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(segment, "authoring", StringComparison.OrdinalIgnoreCase))
            {
                throw Error("invalid_root");
            }
        }

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local))
        {
            string legacy = Path.Combine(local, "WinControlBarDeck", "authoring");
            if (IsSamePathOrBelow(full, legacy))
                throw Error("invalid_root");
        }
        if (segments[^1].Equals("authoring", StringComparison.OrdinalIgnoreCase))
            throw Error("invalid_root");
        return full;
    }

    private static bool IsSamePathOrBelow(string path, string directory)
    {
        string normalizedPath = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string normalizedDirectory = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(normalizedPath, normalizedDirectory, StringComparison.OrdinalIgnoreCase))
            return true;
        return normalizedPath.StartsWith(
            normalizedDirectory + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPlainSegment(string segment)
    {
        if (segment.Length == 0 || segment is "." or "..")
            return false;
        if (segment.IndexOf(':') >= 0)
            return false;
        if (segment.EndsWith('.') || segment.EndsWith(' '))
            return false;
        string stem = segment.Split('.')[0];
        return !ReservedDeviceStems.Contains(stem);
    }

    private void EnsureLayout()
    {
        EnsureDirectoryPlain(_root);
        EnsureDirectoryPlain(_draftsDir);
        EnsureDirectoryPlain(_tmpDir);
        EnsureNoReparseChain(_draftsDir);
        EnsureNoReparseChain(_tmpDir);
    }

    private static void EnsureDirectoryPlain(string path)
    {
        EnsureNoReparseChain(path, includeSelf: false);
        if (PathEntryExists(path))
        {
            FileAttributes attrs = ReadAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) != 0 || (attrs & FileAttributes.Directory) == 0)
                throw Error("path_unsafe");
        }
        else
        {
            try
            {
                Directory.CreateDirectory(path);
            }
            catch (IOException)
            {
                throw Error("store_io_error");
            }
            catch (UnauthorizedAccessException)
            {
                throw Error("store_io_error");
            }
        }
        EnsureNoReparseChain(path, includeSelf: true);
    }

    private static void EnsureNoReparseChain(string path, bool includeSelf = true)
    {
        string full = Path.GetFullPath(path);
        string target = full;
        if (!includeSelf)
        {
            string? parent = Path.GetDirectoryName(full.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrEmpty(parent))
                target = parent;
        }

        string anchor = GetTrustedAnchor(target);
        if (string.Equals(target, anchor, StringComparison.OrdinalIgnoreCase))
            return;
        if (!IsSamePathOrBelow(target, anchor))
            throw Error("path_unsafe");

        string remainder = target.Substring(anchor.Length);
        string[] segments = remainder.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);
        string current = anchor;
        foreach (string segment in segments)
        {
            current = Path.Combine(current, segment);
            FileAttributes? attrs = TryReadAttributes(current);
            if (attrs is null)
                return;
            if ((attrs.Value & FileAttributes.ReparsePoint) != 0 ||
                (attrs.Value & FileAttributes.Directory) == 0)
            {
                throw Error("path_unsafe");
            }
        }
    }

    private static string GetTrustedAnchor(string fullPath)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local))
        {
            string localFull = Path.GetFullPath(local);
            if (IsSamePathOrBelow(fullPath, localFull))
                return localFull;
        }
        string? volumeRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(volumeRoot))
            throw Error("path_unsafe");
        return volumeRoot;
    }

    private static bool PathEntryExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            throw Error("store_io_error");
        }
        catch (UnauthorizedAccessException)
        {
            throw Error("store_io_error");
        }
    }

    private static FileAttributes ReadAttributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (FileNotFoundException)
        {
            throw Error("draft_corrupt");
        }
        catch (DirectoryNotFoundException)
        {
            throw Error("draft_corrupt");
        }
        catch (IOException)
        {
            throw Error("store_io_error");
        }
        catch (UnauthorizedAccessException)
        {
            throw Error("store_io_error");
        }
    }

    private static FileAttributes? TryReadAttributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (IOException)
        {
            throw Error("store_io_error");
        }
        catch (UnauthorizedAccessException)
        {
            throw Error("store_io_error");
        }
    }

    private static bool IsValidIdSyntax(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 48)
            return false;
        if (id[0] < 'a' || id[0] > 'z')
            return false;
        for (int i = 1; i < id.Length; i++)
        {
            char c = id[i];
            bool valid = (c >= 'a' && c <= 'z') ||
                         (c >= '0' && c <= '9') ||
                         c == '_' || c == '.' || c == '-';
            if (!valid)
                return false;
        }
        return true;
    }

    private static void EnsureValidStoredId(string id)
    {
        if (!IsValidIdSyntax(id))
            throw Error("invalid_id", "$.id");
        if (id.EndsWith('.') || id.Contains(':'))
            throw Error("invalid_id", "$.id");
        string stem = id.Split('.')[0];
        if (ReservedDeviceStems.Contains(stem))
            throw Error("invalid_id", "$.id");
    }

    private List<(string Name, string Path)> EnumerateDraftEntries()
    {
        EnsureLayout();
        var raw = new List<(string Name, string Path)>();
        try
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(_draftsDir))
                raw.Add((System.IO.Path.GetFileName(entry), entry));
        }
        catch (IOException)
        {
            throw Error("store_io_error");
        }
        catch (UnauthorizedAccessException)
        {
            throw Error("store_io_error");
        }

        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in raw)
        {
            if (seen.TryGetValue(entry.Name, out string? prior))
            {
                if (!string.Equals(prior, entry.Name, StringComparison.Ordinal))
                    throw Error("draft_id_collision");
                throw Error("store_corrupt");
            }
            seen.Add(entry.Name, entry.Name);
            FileAttributes attrs = ReadAttributes(entry.Path);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw Error("path_unsafe");
            if ((attrs & FileAttributes.Directory) == 0)
                throw Error("store_corrupt");
            if (!IsValidIdSyntax(entry.Name))
            {
                string lowered = entry.Name.ToLowerInvariant();
                if (IsValidIdSyntax(lowered))
                    throw Error("draft_id_collision");
                throw Error("store_corrupt");
            }
            try
            {
                EnsureValidStoredId(entry.Name);
            }
            catch (ControlDraftStoreException)
            {
                throw Error("store_corrupt");
            }
        }
        if (raw.Count > MaxDraftsTotal)
            throw Error("quota_exceeded");
        return raw;
    }

    private string? LocateDraftDirectory(string id)
    {
        EnsureValidStoredId(id);
        EnsureLayout();
        List<(string Name, string Path)> entries;
        try
        {
            entries = new List<(string Name, string Path)>();
            foreach (string entry in Directory.EnumerateFileSystemEntries(_draftsDir))
                entries.Add((System.IO.Path.GetFileName(entry), entry));
        }
        catch (IOException)
        {
            throw Error("store_io_error");
        }
        catch (UnauthorizedAccessException)
        {
            throw Error("store_io_error");
        }

        foreach (var entry in entries)
        {
            if (!string.Equals(entry.Name, id, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(entry.Name, id, StringComparison.Ordinal))
                throw Error("draft_id_collision");
            return entry.Path;
        }
        return null;
    }

    private StoredParts LoadStoredParts(string id, bool requireValidEnvelope)
    {
        string? draftDir = LocateDraftDirectory(id);
        if (draftDir is null)
            throw Error("draft_not_found");
        EnsureNoReparseChain(draftDir);
        EnsurePlainDraftDirectoryEntries(draftDir);

        string envelopePath = Path.Combine(draftDir, EnvelopeFileName);
        string metaPath = Path.Combine(draftDir, MetaFileName);
        byte[] metaBytes = ReadPlainFile(metaPath, MaxMetaBytes, "draft_corrupt");
        Meta meta;
        try
        {
            meta = ParseMeta(metaBytes, id);
        }
        catch (DraftValidationException)
        {
            throw Error("draft_corrupt");
        }

        byte[] envelopeBytes = ReadPlainFile(envelopePath, MaxEnvelopeBytes, "draft_corrupt");
        string actualHash = Convert.ToHexString(SHA256.HashData(envelopeBytes)).ToLowerInvariant();
        if (!string.Equals(actualHash, meta.BaseSha256, StringComparison.Ordinal))
            throw Error("draft_corrupt");

        bool valid;
        ParsedDraft parsed;
        ControlDraftValidation? failure;
        try
        {
            valid = TryValidateEnvelope(envelopeBytes, out parsed, out failure);
        }
        catch (DraftValidationException)
        {
            if (requireValidEnvelope)
                throw Error("draft_corrupt");
            return new StoredParts
            {
                DirectoryPath = draftDir,
                Meta = meta,
                Envelope = null,
                ValidationFailure = new ControlDraftValidation
                {
                    Ok = false,
                    Code = "invalid_json",
                    Path = "$",
                },
            };
        }

        if (!valid)
        {
            if (requireValidEnvelope)
                throw Error("draft_corrupt");
            return new StoredParts
            {
                DirectoryPath = draftDir,
                Meta = meta,
                Envelope = null,
                ValidationFailure = failure,
            };
        }

        if (!envelopeBytes.AsSpan().SequenceEqual(parsed.CanonicalBytes))
            throw Error("draft_corrupt");
        if (meta.State == ControlDraftStatus.ReadyForReview &&
            (meta.Validation is null || !meta.Validation.Ok))
        {
            throw Error("draft_corrupt");
        }
        return new StoredParts
        {
            DirectoryPath = draftDir,
            Meta = meta,
            Envelope = parsed.Envelope,
            CanonicalBytes = parsed.CanonicalBytes,
            ValidationFailure = null,
        };
    }

    private static void EnsurePlainDraftDirectoryEntries(string draftDir)
    {
        List<string> names = new();
        try
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(draftDir))
                names.Add(Path.GetFileName(entry));
        }
        catch (FileNotFoundException)
        {
            throw Error("draft_corrupt");
        }
        catch (DirectoryNotFoundException)
        {
            throw Error("draft_corrupt");
        }
        catch (IOException)
        {
            throw Error("store_io_error");
        }
        catch (UnauthorizedAccessException)
        {
            throw Error("store_io_error");
        }

        foreach (string name in names)
        {
            if (!string.Equals(name, EnvelopeFileName, StringComparison.Ordinal) &&
                !string.Equals(name, MetaFileName, StringComparison.Ordinal))
            {
                throw Error("draft_corrupt");
            }
        }
        if (!names.Contains(EnvelopeFileName, StringComparer.Ordinal) ||
            !names.Contains(MetaFileName, StringComparer.Ordinal))
        {
            throw Error("draft_corrupt");
        }
    }

    private static byte[] ReadPlainFile(string path, int maxBytes, string oversizeCode)
    {
        FileAttributes attrs;
        try
        {
            attrs = File.GetAttributes(path);
        }
        catch (FileNotFoundException)
        {
            throw Error("draft_corrupt");
        }
        catch (DirectoryNotFoundException)
        {
            throw Error("draft_corrupt");
        }
        catch (IOException)
        {
            throw Error("store_io_error");
        }
        catch (UnauthorizedAccessException)
        {
            throw Error("store_io_error");
        }
        if ((attrs & FileAttributes.ReparsePoint) != 0)
            throw Error("path_unsafe");
        if ((attrs & FileAttributes.Directory) != 0)
            throw Error("draft_corrupt");

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.SequentialScan);
            if (stream.Length > maxBytes)
                throw Error(oversizeCode);
            int length = checked((int)stream.Length);
            var buffer = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int read = stream.Read(buffer, offset, length - offset);
                if (read <= 0)
                    break;
                offset += read;
            }
            if (offset != length || stream.ReadByte() != -1)
                throw Error("draft_corrupt");
            return buffer;
        }
        catch (ControlDraftStoreException)
        {
            throw;
        }
        catch (IOException)
        {
            throw Error("draft_corrupt");
        }
        catch (UnauthorizedAccessException)
        {
            throw Error("draft_corrupt");
        }
    }

    private void WriteFileAtomic(string destination, byte[] bytes)
    {
        string temp = Path.Combine(_tmpDir, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            WriteNewFileFlushed(temp, bytes);
            File.Move(temp, destination, overwrite: true);
        }
        catch (ControlDraftStoreException)
        {
            TryDeleteOwnedFile(temp);
            throw;
        }
        catch (IOException)
        {
            TryDeleteOwnedFile(temp);
            throw Error("store_io_error");
        }
        catch (UnauthorizedAccessException)
        {
            TryDeleteOwnedFile(temp);
            throw Error("store_io_error");
        }
    }

    private void WriteNewFileFlushed(string path, byte[] bytes)
    {
        EnsureNoReparseChain(path, includeSelf: false);
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.WriteThrough);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }
        catch (IOException)
        {
            throw Error("store_io_error");
        }
        catch (UnauthorizedAccessException)
        {
            throw Error("store_io_error");
        }
    }

    private static void TryDeleteOwnedFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception)
        {
        }
    }

    private static void CleanupOwnedDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                FileAttributes attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.ReparsePoint) == 0)
                    Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception)
        {
        }
    }

    private static ControlDraftValidation CloneValidation(ControlDraftValidation value)
        => new() { Ok = value.Ok, Code = value.Code, Path = value.Path };

    private static ControlDraftRecord BuildRecord(ControlDraftEnvelope envelope, Meta meta)
        => new()
        {
            Envelope = CloneEnvelope(envelope),
            BaseSha256 = meta.BaseSha256,
            Status = meta.State,
            Validation = meta.Validation is null ? null : CloneValidation(meta.Validation),
            UpdatedAt = meta.UpdatedAt,
        };

    private static ControlDraftEnvelope CloneEnvelope(ControlDraftEnvelope envelope)
        => new()
        {
            DraftSchemaVersion = envelope.DraftSchemaVersion,
            Id = envelope.Id,
            Title = envelope.Title,
            Template = envelope.Template,
            Items = envelope.Items.Select(item => new ControlDraftItem
            {
                Id = item.Id,
                Slot = item.Slot,
                Kind = item.Kind,
                Props = CloneProps(item.Props),
            }).ToList().AsReadOnly(),
        };

    private static ControlPropsV4 CloneProps(ControlPropsV4 props)
        => new()
        {
            Visible = props.Visible,
            Enabled = props.Enabled,
            Busy = props.Busy,
            AutomationName = props.AutomationName,
            Status = props.Status,
            StatusText = props.StatusText,
            ErrorCode = props.ErrorCode,
            Variant = props.Variant,
            Glyph = props.Glyph,
            Label = props.Label,
            Checked = props.Checked,
            MoreGlyph = props.MoreGlyph,
            MoreEnabled = props.MoreEnabled,
            Size = props.Size,
            Tone = props.Tone,
            Text = props.Text,
            Typography = props.Typography,
            MaxLines = props.MaxLines,
            Min = props.Min,
            Max = props.Max,
            Step = props.Step,
            Value = props.Value,
            Unit = props.Unit,
            ShowValue = props.ShowValue,
            Mode = props.Mode,
            Width = props.Width,
            Grow = props.Grow,
        };

    private static ParsedDraft ValidateEnvelopeBytesForWrite(byte[] envelopeUtf8)
    {
        try
        {
            if (!TryValidateEnvelope(envelopeUtf8, out ParsedDraft parsed, out var failure) || failure is not null)
            {
                var invalid = failure ?? new ControlDraftValidation
                {
                    Ok = false,
                    Code = "invalid_draft",
                    Path = "$",
                };
                throw new DraftValidationException(invalid.Code ?? "invalid_draft", invalid.Path ?? "$");
            }
            if (parsed.CanonicalBytes.Length > MaxEnvelopeBytes)
                throw new DraftValidationException("draft_too_large", "$");
            return parsed;
        }
        catch (DraftValidationException ex)
        {
            throw Error("invalid_draft", ex.Path, validationCode: ex.Code, validationPath: ex.Path);
        }
    }

    private static bool TryValidateEnvelope(
        byte[] raw,
        out ParsedDraft parsed,
        out ControlDraftValidation? failure)
    {
        parsed = default;
        failure = null;
        try
        {
            parsed = ValidateEnvelopeCore(raw);
            return true;
        }
        catch (DraftValidationException ex)
        {
            failure = new ControlDraftValidation { Ok = false, Code = ex.Code, Path = ex.Path };
            return false;
        }
    }

    private static ParsedDraft ValidateEnvelopeCore(byte[] raw)
    {
        if (raw.Length > MaxEnvelopeBytes)
            throw new DraftValidationException("draft_too_large", "$");
        string text;
        try
        {
            text = StrictUtf8.GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            throw new DraftValidationException("invalid_json", "$");
        }

        JValue root = new DraftJsonParser(text).Parse();
        EnsureDraftDepth(root);
        if (root is not JObject rootObj)
            throw new DraftValidationException("invalid_type", "$");
        CheckClosedObject(rootObj, "$", EnvelopeFields, EnvelopeFields);

        if (rootObj.Get("draftSchemaVersion") is not JNumber { IsInteger: true } version ||
            version.Integer != DraftSchemaVersion)
        {
            throw new DraftValidationException("invalid_version", "$.draftSchemaVersion");
        }

        JValue itemsValue = rootObj.Get("items");
        JValue groupItems = itemsValue;
        if (itemsValue is JArray draftItems)
        {
            var mappedItems = new JArray();
            for (int index = 0; index < draftItems.Items.Count; index++)
            {
                JValue element = draftItems.Items[index];
                string itemPath = "$.items[" + index.ToString(CultureInfo.InvariantCulture) + "]";
                if (element is not JObject itemObj)
                {
                    mappedItems.Items.Add(element);
                    continue;
                }
                CheckClosedObject(itemObj, itemPath, DraftItemFields, DraftItemFields);
                var groupItem = new JObject();
                groupItem.Add("id", itemObj.Get("id"));
                groupItem.Add("slot", itemObj.Get("slot"));
                groupItem.Add("kind", itemObj.Get("kind"));
                groupItem.Add("stateRev", new JNumber(0));
                groupItem.Add("props", itemObj.Get("props"));
                mappedItems.Items.Add(groupItem);
            }
            groupItems = mappedItems;
        }

        var group = new JObject();
        group.Add("id", rootObj.Get("id"));
        group.Add("title", rootObj.Get("title"));
        group.Add("template", rootObj.Get("template"));
        group.Add("items", groupItems);
        byte[] groupBytes = DraftJsonWriter.Write(group);

        ControlGroupV4 validated;
        try
        {
            validated = ControlV4Validator.ParseGroup(groupBytes);
        }
        catch (ControlV4Exception ex)
        {
            throw new DraftValidationException(ex.Code, ex.Path);
        }

        var envelope = new ControlDraftEnvelope
        {
            DraftSchemaVersion = DraftSchemaVersion,
            Id = validated.Id,
            Title = validated.Title,
            Template = validated.Template,
            Items = validated.Items.Select(item => new ControlDraftItem
            {
                Id = item.Id,
                Slot = item.Slot,
                Kind = item.Kind,
                Props = CloneProps(item.Props),
            }).ToList().AsReadOnly(),
        };
        byte[] canonical = SerializeEnvelope(envelope);
        if (canonical.Length > MaxEnvelopeBytes)
            throw new DraftValidationException("draft_too_large", "$");
        return new ParsedDraft
        {
            Envelope = envelope,
            CanonicalBytes = canonical,
            BaseSha256 = Convert.ToHexString(SHA256.HashData(canonical)).ToLowerInvariant(),
        };
    }

    private static void CheckClosedObject(
        JObject obj,
        string path,
        string[] required,
        string[] allowed)
    {
        foreach (string key in required)
        {
            if (!obj.ContainsKey(key))
                throw new DraftValidationException("missing_field", path + "." + key);
        }
        foreach (string key in obj.Keys)
        {
            if (Array.IndexOf(allowed, key) < 0)
                throw new DraftValidationException("unknown_field", path + "." + key);
        }
    }

    private static byte[] SerializeEnvelope(ControlDraftEnvelope envelope)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("draftSchemaVersion", envelope.DraftSchemaVersion);
            writer.WriteString("id", envelope.Id);
            writer.WriteString("title", envelope.Title);
            writer.WriteString("template", envelope.Template);
            writer.WriteStartArray("items");
            foreach (var item in envelope.Items)
            {
                writer.WriteStartObject();
                writer.WriteString("id", item.Id);
                writer.WriteString("slot", item.Slot);
                writer.WriteString("kind", item.Kind);
                writer.WritePropertyName("props");
                WriteProps(writer, item.Props);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static void WriteProps(Utf8JsonWriter writer, ControlPropsV4 props)
    {
        writer.WriteStartObject();
        WriteBool(writer, "visible", props.Visible);
        WriteBool(writer, "enabled", props.Enabled);
        WriteBool(writer, "busy", props.Busy);
        WriteString(writer, "automationName", props.AutomationName);
        WriteString(writer, "status", props.Status);
        WriteString(writer, "statusText", props.StatusText);
        WriteString(writer, "errorCode", props.ErrorCode);
        WriteString(writer, "variant", props.Variant);
        WriteString(writer, "glyph", props.Glyph);
        WriteString(writer, "label", props.Label);
        WriteBool(writer, "checked", props.Checked);
        WriteString(writer, "moreGlyph", props.MoreGlyph);
        WriteBool(writer, "moreEnabled", props.MoreEnabled);
        WriteString(writer, "size", props.Size);
        WriteString(writer, "tone", props.Tone);
        WriteString(writer, "text", props.Text);
        WriteString(writer, "typography", props.Typography);
        if (props.MaxLines.HasValue)
            writer.WriteNumber("maxLines", props.MaxLines.Value);
        if (props.Min.HasValue)
            writer.WriteNumber("min", props.Min.Value);
        if (props.Max.HasValue)
            writer.WriteNumber("max", props.Max.Value);
        if (props.Step.HasValue)
            writer.WriteNumber("step", props.Step.Value);
        if (props.Value.HasValue)
            writer.WriteNumber("value", props.Value.Value);
        WriteString(writer, "unit", props.Unit);
        WriteBool(writer, "showValue", props.ShowValue);
        WriteString(writer, "mode", props.Mode);
        if (props.Width.HasValue)
            writer.WriteNumber("width", props.Width.Value);
        WriteBool(writer, "grow", props.Grow);
        writer.WriteEndObject();
    }

    private static void WriteBool(Utf8JsonWriter writer, string name, bool? value)
    {
        if (value.HasValue)
            writer.WriteBoolean(name, value.Value);
    }

    private static void WriteString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
            writer.WriteString(name, value);
    }

    private static byte[] EncodeMeta(Meta meta)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("draftSchemaVersion", DraftSchemaVersion);
            writer.WriteString("id", meta.Id);
            writer.WriteString("state", meta.State);
            writer.WriteString("baseSha256", meta.BaseSha256);
            if (meta.Validation is null)
            {
                writer.WriteNull("validation");
            }
            else
            {
                writer.WriteStartObject("validation");
                writer.WriteBoolean("ok", meta.Validation.Ok);
                if (!meta.Validation.Ok)
                {
                    writer.WriteString("code", meta.Validation.Code);
                    writer.WriteString("path", meta.Validation.Path);
                }
                writer.WriteEndObject();
            }
            writer.WriteString("updatedAt", meta.UpdatedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteEndObject();
        }
        byte[] bytes = stream.ToArray();
        if (bytes.Length > MaxMetaBytes)
            throw Error("store_corrupt");
        return bytes;
    }

    private static Meta ParseMeta(byte[] raw, string expectedId)
    {
        if (raw.Length > MaxMetaBytes)
            throw new DraftValidationException("invalid_json", "$");
        string text;
        try
        {
            text = StrictUtf8.GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            throw new DraftValidationException("invalid_json", "$");
        }
        JValue root = new DraftJsonParser(text).Parse();
        if (root is not JObject obj)
            throw new DraftValidationException("invalid_type", "$");
        CheckClosedObject(obj, "$", MetaFields, MetaFields);
        if (obj.Get("draftSchemaVersion") is not JNumber { IsInteger: true } version ||
            version.Integer != DraftSchemaVersion)
        {
            throw new DraftValidationException("invalid_version", "$.draftSchemaVersion");
        }
        if (obj.Get("id") is not JString idValue ||
            !string.Equals(idValue.Value, expectedId, StringComparison.Ordinal))
        {
            throw new DraftValidationException("invalid_id", "$.id");
        }
        if (obj.Get("state") is not JString stateValue ||
            stateValue.Value is not (ControlDraftStatus.Draft or ControlDraftStatus.ReadyForReview))
        {
            throw new DraftValidationException("invalid_enum", "$.state");
        }
        if (obj.Get("baseSha256") is not JString shaValue || !IsSha256(shaValue.Value))
            throw new DraftValidationException("invalid_text", "$.baseSha256");

        ControlDraftValidation? validation = ParseStoredValidation(obj.Get("validation"));
        if (stateValue.Value == ControlDraftStatus.ReadyForReview &&
            (validation is null || !validation.Ok))
        {
            throw new DraftValidationException("invalid_type", "$.validation");
        }
        if (obj.Get("updatedAt") is not JString timeValue || !IsStoredTime(timeValue.Value))
            throw new DraftValidationException("invalid_text", "$.updatedAt");
        DateTimeOffset updatedAt = DateTimeOffset.ParseExact(
            timeValue.Value,
            "O",
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind);
        return new Meta
        {
            Id = idValue.Value,
            State = stateValue.Value,
            BaseSha256 = shaValue.Value,
            Validation = validation,
            UpdatedAt = updatedAt,
        };
    }

    private static ControlDraftValidation? ParseStoredValidation(JValue value)
    {
        if (value is JNull)
            return null;
        if (value is not JObject obj)
            throw new DraftValidationException("invalid_type", "$.validation");
        if (!obj.ContainsKey("ok") || obj.Get("ok") is not JBool okValue)
            throw new DraftValidationException("invalid_type", "$.validation.ok");
        if (okValue.Value)
        {
            if (obj.Count != 1)
                throw new DraftValidationException("unknown_field", "$.validation.code");
            return new ControlDraftValidation { Ok = true };
        }
        CheckClosedObject(obj, "$.validation", new[] { "ok", "code", "path" },
            new[] { "ok", "code", "path" });
        if (obj.Get("code") is not JString codeValue || !IsStoredCode(codeValue.Value))
            throw new DraftValidationException("invalid_text", "$.validation.code");
        if (obj.Get("path") is not JString pathValue || !IsStoredPath(pathValue.Value))
            throw new DraftValidationException("invalid_text", "$.validation.path");
        return new ControlDraftValidation
        {
            Ok = false,
            Code = codeValue.Value,
            Path = pathValue.Value,
        };
    }

    private static bool IsSha256(string value)
    {
        if (value.Length != 64)
            return false;
        foreach (char c in value)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                return false;
        }
        return true;
    }

    private static bool IsStoredCode(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 64 || value[0] < 'a' || value[0] > 'z')
            return false;
        foreach (char c in value)
        {
            if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-'))
                return false;
        }
        return true;
    }

    private static bool IsStoredPath(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxMetaBytes)
            return false;
        return value[0] == '$';
    }

    private static bool IsStoredTime(string value)
    {
        if (value.Length < 20 || value.Length > 40)
            return false;
        foreach (char c in value)
        {
            if (char.IsControl(c))
                return false;
        }
        return DateTimeOffset.TryParseExact(
            value,
            "O",
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out _);
    }

    private static void EnsureDraftDepth(JValue root)
    {
        var stack = new Stack<(JValue Value, int Depth)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            var (value, depth) = stack.Pop();
            if (depth > 16)
                throw new DraftValidationException("too_deep", "$");
            if (value is JObject obj)
            {
                foreach (string key in obj.Keys)
                    stack.Push((obj.Get(key), depth + 1));
            }
            else if (value is JArray array)
            {
                foreach (var child in array.Items)
                    stack.Push((child, depth + 1));
            }
        }
    }

    private sealed class DraftValidationException : Exception
    {
        public DraftValidationException(string code, string path)
        {
            Code = code;
            Path = path;
        }

        public string Code { get; }
        public string Path { get; }
    }

    private sealed class StoreFileLock : IDisposable
    {
        private readonly string _path;
        private FileStream? _stream;

        public StoreFileLock(string path, FileStream stream)
        {
            _path = path;
            _stream = stream;
        }

        public void Dispose()
        {
            FileStream? stream = Interlocked.Exchange(ref _stream, null);
            if (stream == null)
                return;
            try
            {
                stream.Dispose();
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            // DeleteOnClose removes the file as the lease handle closes. Remove
            // any residue too; when a successor already holds the lease the
            // delete is denied by sharing and is left to that holder's close.
            try
            {
                if (File.Exists(_path))
                    File.Delete(_path);
            }
            catch (Exception)
            {
            }
        }
    }

    private sealed class Meta
    {
        public string Id { get; init; } = "";
        public string State { get; init; } = ControlDraftStatus.Draft;
        public string BaseSha256 { get; init; } = "";
        public ControlDraftValidation? Validation { get; init; }
        public DateTimeOffset UpdatedAt { get; init; }
    }

    private sealed class StoredParts
    {
        public string DirectoryPath { get; init; } = "";
        public Meta Meta { get; init; } = new();
        public ControlDraftEnvelope? Envelope { get; init; }
        public byte[] CanonicalBytes { get; init; } = Array.Empty<byte>();
        public ControlDraftValidation? ValidationFailure { get; init; }
    }

    private struct ParsedDraft
    {
        public ControlDraftEnvelope Envelope { get; init; }
        public byte[] CanonicalBytes { get; init; }
        public string BaseSha256 { get; init; }
    }

    private abstract class JValue
    {
    }

    private sealed class JObject : JValue
    {
        private readonly Dictionary<string, JValue> _map = new(StringComparer.Ordinal);
        public List<string> Keys { get; } = new();
        public int Count => Keys.Count;

        public void Add(string key, JValue value)
        {
            if (_map.ContainsKey(key))
                throw new DraftValidationException("duplicate_key", "$." + key);
            _map.Add(key, value);
            Keys.Add(key);
        }

        public bool ContainsKey(string key) => _map.ContainsKey(key);
        public JValue Get(string key) => _map[key];
    }

    private sealed class JArray : JValue
    {
        public List<JValue> Items { get; } = new();
    }

    private sealed class JString : JValue
    {
        public JString(string value) => Value = value;
        public string Value { get; }
    }

    private sealed class JNumber : JValue
    {
        public JNumber(BigInteger integer)
        {
            IsInteger = true;
            Integer = integer;
            Raw = integer.ToString(CultureInfo.InvariantCulture);
        }

        public JNumber(string raw, bool isInteger, BigInteger integer)
        {
            Raw = raw;
            IsInteger = isInteger;
            Integer = integer;
        }

        public string Raw { get; }
        public bool IsInteger { get; }
        public BigInteger Integer { get; }
    }

    private sealed class JBool : JValue
    {
        public JBool(bool value) => Value = value;
        public bool Value { get; }
    }

    private sealed class JNull : JValue
    {
        public static readonly JNull Instance = new();
        private JNull()
        {
        }
    }

    private sealed class DraftJsonParser
    {
        private const int NestingGuard = ParserNestingGuard;
        private readonly string _text;
        private int _index;
        private int _nesting;

        public DraftJsonParser(string text) => _text = text;

        public JValue Parse()
        {
            SkipWhitespace();
            if (_index >= _text.Length)
                throw BadJson();
            JValue value = ParseValue();
            SkipWhitespace();
            if (_index != _text.Length)
                throw BadJson();
            return value;
        }

        private JValue ParseValue()
        {
            SkipWhitespace();
            if (_index >= _text.Length)
                throw BadJson();
            if (HasPrefix("NaN"))
                throw new DraftValidationException("non_finite_number", "$");
            if (HasPrefix("Infinity") || HasPrefix("-Infinity"))
                throw new DraftValidationException("non_finite_number", "$");

            char c = _text[_index];
            if (c == '{' || c == '[')
            {
                if (_nesting >= NestingGuard)
                    throw new DraftValidationException("too_deep", "$");
                _nesting++;
                try
                {
                    return c == '{' ? ParseObject() : ParseArray();
                }
                finally
                {
                    _nesting--;
                }
            }
            switch (c)
            {
                case '"':
                    return new JString(ParseString());
                case 't':
                    MatchLiteral("true");
                    return new JBool(true);
                case 'f':
                    MatchLiteral("false");
                    return new JBool(false);
                case 'n':
                    MatchLiteral("null");
                    return JNull.Instance;
                default:
                    if (c == '-' || (c >= '0' && c <= '9'))
                        return ParseNumber();
                    throw BadJson();
            }
        }

        private JValue ParseObject()
        {
            _index++;
            SkipWhitespace();
            var result = new JObject();
            if (TryConsume('}'))
                return result;
            while (true)
            {
                SkipWhitespace();
                if (_index >= _text.Length || _text[_index] != '"')
                    throw BadJson();
                string key = ParseString();
                SkipWhitespace();
                if (!TryConsume(':'))
                    throw BadJson();
                JValue value = ParseValue();
                result.Add(key, value);
                SkipWhitespace();
                if (TryConsume(','))
                    continue;
                if (TryConsume('}'))
                    return result;
                throw BadJson();
            }
        }

        private JValue ParseArray()
        {
            _index++;
            SkipWhitespace();
            var result = new JArray();
            if (TryConsume(']'))
                return result;
            while (true)
            {
                result.Items.Add(ParseValue());
                SkipWhitespace();
                if (TryConsume(','))
                    continue;
                if (TryConsume(']'))
                    return result;
                throw BadJson();
            }
        }

        private string ParseString()
        {
            _index++;
            var builder = new StringBuilder();
            while (_index < _text.Length)
            {
                char c = _text[_index++];
                if (c == '"')
                    return builder.ToString();
                if (c == '\\')
                {
                    if (_index >= _text.Length)
                        throw BadJson();
                    char escape = _text[_index++];
                    switch (escape)
                    {
                        case '"':
                            builder.Append('"');
                            break;
                        case '\\':
                            builder.Append('\\');
                            break;
                        case '/':
                            builder.Append('/');
                            break;
                        case 'b':
                            builder.Append('\b');
                            break;
                        case 'f':
                            builder.Append('\f');
                            break;
                        case 'n':
                            builder.Append('\n');
                            break;
                        case 'r':
                            builder.Append('\r');
                            break;
                        case 't':
                            builder.Append('\t');
                            break;
                        case 'u':
                        {
                            if (_index + 4 > _text.Length)
                                throw BadJson();
                            int code = 0;
                            for (int i = 0; i < 4; i++)
                            {
                                int digit = HexValue(_text[_index++]);
                                if (digit < 0)
                                    throw BadJson();
                                code = (code << 4) | digit;
                            }
                            builder.Append((char)code);
                            break;
                        }
                        default:
                            throw BadJson();
                    }
                }
                else if (c < 0x20)
                {
                    throw BadJson();
                }
                else
                {
                    builder.Append(c);
                }
            }
            throw BadJson();
        }

        private JNumber ParseNumber()
        {
            int start = _index;
            if (_text[_index] == '-')
                _index++;
            if (_index >= _text.Length)
                throw BadJson();
            if (_text[_index] == '0')
            {
                _index++;
                if (_index < _text.Length && _text[_index] >= '0' && _text[_index] <= '9')
                    throw BadJson();
            }
            else if (_text[_index] >= '1' && _text[_index] <= '9')
            {
                _index++;
                while (_index < _text.Length && _text[_index] >= '0' && _text[_index] <= '9')
                    _index++;
            }
            else
            {
                throw BadJson();
            }

            bool isFloat = false;
            if (_index < _text.Length && _text[_index] == '.')
            {
                isFloat = true;
                _index++;
                int digits = _index;
                while (_index < _text.Length && _text[_index] >= '0' && _text[_index] <= '9')
                    _index++;
                if (_index == digits)
                    throw BadJson();
            }
            if (_index < _text.Length && (_text[_index] == 'e' || _text[_index] == 'E'))
            {
                isFloat = true;
                _index++;
                if (_index < _text.Length && (_text[_index] == '+' || _text[_index] == '-'))
                    _index++;
                int digits = _index;
                while (_index < _text.Length && _text[_index] >= '0' && _text[_index] <= '9')
                    _index++;
                if (_index == digits)
                    throw BadJson();
            }
            string raw = _text.Substring(start, _index - start);
            BigInteger integer = BigInteger.Zero;
            if (!isFloat)
            {
                try
                {
                    integer = BigInteger.Parse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                }
                catch (FormatException)
                {
                    throw BadJson();
                }
            }
            return new JNumber(raw, !isFloat, integer);
        }

        private void MatchLiteral(string literal)
        {
            if (_index + literal.Length > _text.Length ||
                string.CompareOrdinal(_text, _index, literal, 0, literal.Length) != 0)
            {
                throw BadJson();
            }
            _index += literal.Length;
        }

        private bool HasPrefix(string value)
            => _index + value.Length <= _text.Length &&
               string.CompareOrdinal(_text, _index, value, 0, value.Length) == 0;

        private bool TryConsume(char expected)
        {
            if (_index < _text.Length && _text[_index] == expected)
            {
                _index++;
                return true;
            }
            return false;
        }

        private void SkipWhitespace()
        {
            while (_index < _text.Length)
            {
                char c = _text[_index];
                if (c != ' ' && c != '\t' && c != '\n' && c != '\r')
                    break;
                _index++;
            }
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9')
                return c - '0';
            if (c >= 'a' && c <= 'f')
                return c - 'a' + 10;
            if (c >= 'A' && c <= 'F')
                return c - 'A' + 10;
            return -1;
        }

        private static DraftValidationException BadJson() => new("invalid_json", "$");
    }

    private sealed class DraftJsonWriter
    {
        public static byte[] Write(JValue value)
        {
            var builder = new StringBuilder();
            WriteValue(builder, value);
            return Encoding.UTF8.GetBytes(builder.ToString());
        }

        private static void WriteValue(StringBuilder builder, JValue value)
        {
            switch (value)
            {
                case JObject obj:
                    builder.Append('{');
                    for (int i = 0; i < obj.Keys.Count; i++)
                    {
                        if (i > 0)
                            builder.Append(',');
                        string key = obj.Keys[i];
                        AppendString(builder, key);
                        builder.Append(':');
                        WriteValue(builder, obj.Get(key));
                    }
                    builder.Append('}');
                    break;
                case JArray array:
                    builder.Append('[');
                    for (int i = 0; i < array.Items.Count; i++)
                    {
                        if (i > 0)
                            builder.Append(',');
                        WriteValue(builder, array.Items[i]);
                    }
                    builder.Append(']');
                    break;
                case JString str:
                    AppendString(builder, str.Value);
                    break;
                case JNumber number:
                    builder.Append(number.Raw);
                    break;
                case JBool boolean:
                    builder.Append(boolean.Value ? "true" : "false");
                    break;
                case JNull:
                    builder.Append("null");
                    break;
                default:
                    throw new DraftValidationException("invalid_json", "$");
            }
        }

        private static void AppendString(StringBuilder builder, string value)
        {
            builder.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"':
                        builder.Append("\\\"");
                        break;
                    case '\\':
                        builder.Append("\\\\");
                        break;
                    case '\b':
                        builder.Append("\\b");
                        break;
                    case '\f':
                        builder.Append("\\f");
                        break;
                    case '\n':
                        builder.Append("\\n");
                        break;
                    case '\r':
                        builder.Append("\\r");
                        break;
                    case '\t':
                        builder.Append("\\t");
                        break;
                    default:
                        if (c < 0x20)
                        {
                            builder.Append("\\u");
                            builder.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else if (char.IsHighSurrogate(c) &&
                                 i + 1 < value.Length &&
                                 char.IsLowSurrogate(value[i + 1]))
                        {
                            builder.Append(c);
                            builder.Append(value[++i]);
                        }
                        else if (char.IsSurrogate(c))
                        {
                            builder.Append("\\u");
                            builder.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            builder.Append(c);
                        }
                        break;
                }
            }
            builder.Append('"');
        }
    }
}
