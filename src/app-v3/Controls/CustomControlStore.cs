using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WinControlBar.App.Controls;

public sealed class ControlStoreException : Exception
{
    public string Code { get; }
    public ControlStoreException(string code) : base(code) { Code = code; }
}

public sealed record ControlFileInfo(string Slot, string Name, long Size, string Sha256);
public sealed record ControlDraftInfo(string Id, int Revision, string State, string BaseSha256, IReadOnlyList<ControlFileInfo> Files,
    string? ValidationCode, bool? ValidationOk, string? SyntaxCheck);
public sealed record ControlFileSnapshot(string Slot, string Name, byte[] Bytes, string Sha256);
public sealed record ControlApprovalCandidate(string Id, int Revision, string BaseSha256, IReadOnlyList<ControlFileSnapshot> Files);

/// <summary>
/// Staging-only custom control store. It never executes generated code and
/// never writes the renderer catalog or installed/runtime locations.
/// </summary>
public sealed class CustomControlStore
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(IntPtr hFile, out ByHandleFileInformation info);
    private const long MaxManifest = 16 * 1024;
    private const long MaxProvider = 128 * 1024;
    private const long MaxReadme = 32 * 1024;
    private static readonly string[] SlotNames = { "manifest", "provider", "readme" };
    private static readonly Dictionary<string, string> FileNames = new()
    {
        ["manifest"] = "custom-control.json",
        ["provider"] = "provider.py",
        ["readme"] = "README.md"
    };
    private static readonly Regex IdRe = new("^[a-z0-9][a-z0-9._-]{1,47}\\z", RegexOptions.CultureInvariant);
    private static readonly Regex RefRe = new("^[a-z0-9][a-z0-9._-]{0,47}\\z", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    { "CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9","LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9" };

    private sealed class Record
    {
        public int NextRevision { get; set; } = 1;
        public int? DraftRevision { get; set; }
        public int? InstalledRevision { get; set; }
        public string? InstalledBaseSha { get; set; }
        public string State { get; set; } = "";
        public string BaseSha { get; set; } = "";
        public string? ValidationCode { get; set; }
        public bool? ValidationOk { get; set; }
        public string? SyntaxCheck { get; set; }
        public string UpdatedAt { get; set; } = "";
    }

    private readonly string _authoringRoot;
    private readonly string _stateFile;
    private readonly object _gate = new();

    public CustomControlStore(string authoringRoot, string stateDir)
    {
        _authoringRoot = Path.GetFullPath(authoringRoot);
        _stateFile = Path.Combine(Path.GetFullPath(stateDir), "control-state.json");
        EnsurePlainDirectory(Path.GetDirectoryName(_stateFile)!);
        EnsurePlainDirectory(_authoringRoot);
    }

    private static bool IsReparse(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void EnsurePlainDirectory(string path)
    {
        if (File.Exists(path) || IsReparse(path)) throw new ControlStoreException("path_unsafe");
        Directory.CreateDirectory(path);
        if (IsReparse(path)) throw new ControlStoreException("path_unsafe");
    }

    private static void CheckId(string id)
    {
        if (string.IsNullOrEmpty(id) || !IdRe.IsMatch(id) || id is "." or ".." ||
            id.EndsWith('.') || id.EndsWith(' ') || id.Contains(':') || Reserved.Contains(id.Split('.')[0]))
            throw new ControlStoreException("invalid_id");
    }

    private static string SlotFromName(string name) => name switch
    {
        "manifest" => "custom-control.json",
        "provider" => "provider.py",
        "readme" => "README.md",
        _ => throw new ControlStoreException("invalid_slot")
    };
    private static long SlotLimit(string slot) => slot switch
    {
        "manifest" => MaxManifest,
        "provider" => MaxProvider,
        "readme" => MaxReadme,
        _ => throw new ControlStoreException("invalid_slot")
    };

    private static void CheckText(string content, string slot)
    {
        if (Encoding.UTF8.GetByteCount(content) > SlotLimit(slot)) throw new ControlStoreException("file_too_large");
        foreach (var r in content.EnumerateRunes())
        {
            int v = r.Value;
            if (v is >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069) throw new ControlStoreException("unsafe_text");
            if (v < 0x20 && v is not '\n' and not '\r' and not '\t') throw new ControlStoreException("unsafe_text");
            if (v is >= 0x7F and <= 0x9F) throw new ControlStoreException("unsafe_text");
        }
    }

    private string DraftDir(string id, int revision) => Path.Combine(_authoringRoot, id, revision.ToString());
    private string SlotPath(string id, int revision, string slot) => Path.Combine(DraftDir(id, revision), SlotFromName(slot));

    private static Dictionary<string, Record> LoadState(string path)
    {
        if (!File.Exists(path)) return new(StringComparer.Ordinal);
        try
        {
            var d = JsonSerializer.Deserialize<Dictionary<string, Record>>(File.ReadAllBytes(path));
            return d == null ? new(StringComparer.Ordinal) : new(d, StringComparer.Ordinal);
        }
        catch { throw new ControlStoreException("state_corrupt"); }
    }

    private void SaveState(Dictionary<string, Record> state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_stateFile)!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(state, new JsonSerializerOptions { WriteIndented = true });
        var tmp = _stateFile + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { fs.Write(bytes); fs.Flush(true); }
            File.Move(tmp, _stateFile, overwrite: true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    private static void EnsureRegularFile(string path)
    {
        if (!File.Exists(path)) throw new ControlStoreException("file_missing");
        if (IsReparse(path)) throw new ControlStoreException("path_unsafe");
        // Reject hard links via link count > 1.
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length > 512 * 1024) throw new ControlStoreException("file_too_large");
        if (!GetFileInformationByHandle(fs.SafeFileHandle.DangerousGetHandle(), out var info) || info.NumberOfLinks > 1)
            throw new ControlStoreException("path_unsafe");
    }

    private static string ReadSlot(string path)
    {
        EnsureRegularFile(path);
        byte[] bytes = File.ReadAllBytes(path);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { throw new ControlStoreException("invalid_utf8"); }
    }

    private List<(string Slot, byte[] Bytes)> Snapshot(string id, int revision)
    {
        var list = new List<(string, byte[])>();
        foreach (var slot in SlotNames)
        {
            var p = SlotPath(id, revision, slot);
            if (slot != "readme" && !File.Exists(p)) throw new ControlStoreException("file_missing");
            if (!File.Exists(p)) continue;
            if (IsReparse(p)) throw new ControlStoreException("path_unsafe");
            EnsureRegularFile(p);
            var b = File.ReadAllBytes(p);
            if (b.Length > SlotLimit(slot)) throw new ControlStoreException("file_too_large");
            // Validate UTF-8 and forbidden characters for every present slot.
            string text;
            try { text = new UTF8Encoding(false, true).GetString(b); }
            catch (DecoderFallbackException) { throw new ControlStoreException("invalid_utf8"); }
            CheckText(text, slot);
            list.Add((slot, b));
        }
        return list;
    }

    public static string ComputeBaseSha(IEnumerable<(string Slot, byte[] Bytes)> slots)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData(Encoding.ASCII.GetBytes("WCB.v3.draft.base.v1\0"));
        foreach (var (slot, bytes) in slots.OrderBy(x => Array.IndexOf(SlotNames, x.Slot)))
        {
            byte[] name = Encoding.ASCII.GetBytes(slot);
            if (name.Length > ushort.MaxValue) throw new ControlStoreException("invalid_slot");
            byte[] len = new byte[2];
            len[0] = (byte)name.Length; len[1] = (byte)(name.Length >> 8);
            h.AppendData(len);
            h.AppendData(name);
            byte[] size = BitConverter.GetBytes((ulong)bytes.Length);
            if (!BitConverter.IsLittleEndian) Array.Reverse(size);
            h.AppendData(size);
            h.AppendData(bytes);
        }
        return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
    }

    public static string TestVectorBaseSha()
    {
        return ComputeBaseSha(new[]
        {
            ("manifest", Encoding.UTF8.GetBytes("{}")),
            ("provider", Encoding.UTF8.GetBytes("print(1)\n"))
        });
    }

    private string BaseShaFor(string id, int revision) => ComputeBaseSha(Snapshot(id, revision));

    private static ControlDraftInfo DraftInfo(string id, int revision, Record rec, List<(string Slot, byte[] Bytes)> slots)
    {
        var files = slots.Select(s => new ControlFileInfo(s.Slot, SlotFromName(s.Slot), s.Bytes.LongLength,
            Convert.ToHexString(SHA256.HashData(s.Bytes)).ToLowerInvariant())).ToList();
        return new ControlDraftInfo(id, revision, rec.State, ComputeBaseSha(slots), files,
            rec.ValidationCode, rec.ValidationOk, rec.SyntaxCheck);
    }

    public IReadOnlyList<ControlDraftInfo> ListDrafts()
    {
        lock (_gate)
        {
            var state = LoadState(_stateFile);
            var result = new List<ControlDraftInfo>();
            foreach (var kv in state.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (kv.Value.DraftRevision is not int rev) continue;
                try { result.Add(DraftInfo(kv.Key, rev, kv.Value, Snapshot(kv.Key, rev))); }
                catch (ControlStoreException) { /* report damaged draft as absent, never expose host path */ }
            }
            return result;
        }
    }

    public ControlDraftInfo Create(string id, string name, string? description, string? iconGlyph)
    {
        CheckId(id);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || name.Any(char.IsControl)) throw new ControlStoreException("invalid_name");
        if (description != null && (description.Length > 256 || description.Any(char.IsControl))) throw new ControlStoreException("invalid_description");
        if (iconGlyph != null && (iconGlyph.Length < 1 || iconGlyph.Length > 8 || iconGlyph.Any(char.IsControl))) throw new ControlStoreException("invalid_icon");
        lock (_gate)
        {
            var state = LoadState(_stateFile);
            state.TryGetValue(id, out var old);
            if (old != null && old.DraftRevision != null) throw new ControlStoreException("draft_already_exists");
            int revision = old?.NextRevision ?? 1;
            string dir = DraftDir(id, revision);
            if (Directory.Exists(dir) || File.Exists(dir)) throw new ControlStoreException("draft_dir_exists");
            EnsurePlainDirectory(Path.Combine(_authoringRoot, id));
            Directory.CreateDirectory(dir);
            var manifest = new JsonObject
            {
                ["schemaVersion"] = 1, ["id"] = id, ["name"] = name.Trim(),
                ["entrypoint"] = "provider.py", ["sdkApi"] = 2
            };
            if (description != null) manifest["description"] = description;
            if (iconGlyph != null) manifest["icon"] = new JsonObject { ["glyph"] = iconGlyph };
            manifest["required"] = new JsonObject { ["templates"] = new JsonArray("flex-left"), ["primitives"] = new JsonArray("icon.lead", "slider.main", "button.icon") };
            string m = manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
            string p = "from wcb.v2 import Hub, Row, Icon, Slider, Button, Tile\n\n# Draft skeleton. This code is not executed by staging tools.\ndef main():\n    raise NotImplementedError(\"draft provider not implemented\")\n";
            WriteNew(SlotPath(id, revision, "manifest"), m);
            WriteNew(SlotPath(id, revision, "provider"), p);
            var slots = Snapshot(id, revision);
            var rec = new Record
            {
                NextRevision = revision + 1, DraftRevision = revision, State = "draft",
                BaseSha = ComputeBaseSha(slots), UpdatedAt = DateTimeOffset.UtcNow.ToString("O"), ValidationOk = null
            };
            state[id] = rec;
            SaveState(state);
            return DraftInfo(id, revision, rec, slots);
        }
    }

    private static void WriteNew(string path, string content)
    {
        if (File.Exists(path) || Directory.Exists(path)) throw new ControlStoreException("file_exists");
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        using var w = new StreamWriter(fs, new UTF8Encoding(false));
        w.Write(content);
        w.Flush(); fs.Flush(true);
    }

    private Record GetActive(string id, string baseSha, Dictionary<string, Record> state)
    {
        CheckId(id);
        if (!state.TryGetValue(id, out var rec) || rec.DraftRevision is not int rev) throw new ControlStoreException("draft_not_found");
        if (!string.Equals(baseSha, rec.BaseSha, StringComparison.Ordinal)) throw new ControlStoreException("base_sha_mismatch");
        if (rec.State is "approved" or "installed" or "running") throw new ControlStoreException("draft_not_editable");
        return rec;
    }

    public ControlDraftInfo UpdateFile(string id, string slot, string content, string baseSha)
    {
        if (Array.IndexOf(SlotNames, slot) < 0) throw new ControlStoreException("invalid_slot");
        CheckText(content, slot);
        lock (_gate)
        {
            var state = LoadState(_stateFile);
            var rec = GetActive(id, baseSha, state);
            int rev = rec.DraftRevision!.Value;
            string path = SlotPath(id, rev, slot);
            if (File.Exists(path) && IsReparse(path)) throw new ControlStoreException("path_unsafe");
            var tmp = Path.Combine(DraftDir(id, rev), ".tmp-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
                { w.Write(content); w.Flush(); fs.Flush(true); }
                File.Move(tmp, path, overwrite: true);
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
            var slots = Snapshot(id, rev);
            rec.State = "draft";
            rec.BaseSha = ComputeBaseSha(slots);
            rec.ValidationOk = null; rec.ValidationCode = null; rec.SyntaxCheck = null;
            rec.UpdatedAt = DateTimeOffset.UtcNow.ToString("O");
            SaveState(state);
            return DraftInfo(id, rev, rec, slots);
        }
    }

    public (ControlDraftInfo Info, string? Text) Read(string id, string? slot)
    {
        lock (_gate)
        {
            var state = LoadState(_stateFile);
            var rec = GetActiveAny(id, state);
            int rev = rec.DraftRevision!.Value;
            var slots = Snapshot(id, rev);
            if (slot == null) return (DraftInfo(id, rev, rec, slots), null);
            if (Array.IndexOf(SlotNames, slot) < 0) throw new ControlStoreException("invalid_slot");
            string p = SlotPath(id, rev, slot);
            if (!File.Exists(p)) return (DraftInfo(id, rev, rec, slots), null);
            string text = ReadSlot(p);
            if (text.Length > 32 * 1024) throw new ControlStoreException("read_too_large");
            return (DraftInfo(id, rev, rec, slots), text);
        }
    }

    private static Record GetActiveAny(string id, Dictionary<string, Record> state)
    {
        CheckId(id);
        if (!state.TryGetValue(id, out var rec) || rec.DraftRevision is not int) throw new ControlStoreException("draft_not_found");
        return rec;
    }

    public ControlDraftInfo Validate(string id, string baseSha)
    {
        lock (_gate)
        {
            var state = LoadState(_stateFile);
            var rec = GetActive(id, baseSha, state);
            int rev = rec.DraftRevision!.Value;
            var slots = Snapshot(id, rev);
            bool ok = true; string code = "ok";
            try
            {
                var manifest = slots.First(s => s.Slot == "manifest").Bytes;
                ValidateManifest(id, manifest, slots);
            }
            catch (ControlStoreException ex) { ok = false; code = ex.Code; }
            catch (JsonException) { ok = false; code = "manifest_invalid_json"; }
            rec.ValidationOk = ok; rec.ValidationCode = code;
            rec.SyntaxCheck = "not_run_no_runtime";
            rec.State = ok ? "draft" : "changes_requested";
            rec.BaseSha = ComputeBaseSha(slots);
            rec.UpdatedAt = DateTimeOffset.UtcNow.ToString("O");
            SaveState(state);
            return DraftInfo(id, rev, rec, slots);
        }
    }

    private static void ValidateManifest(string id, byte[] raw, List<(string Slot, byte[] Bytes)> slots)
    {
        if (raw.Length > MaxManifest) throw new ControlStoreException("file_too_large");
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new ControlStoreException("manifest_not_object");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in root.EnumerateObject()) if (!seen.Add(p.Name)) throw new ControlStoreException("manifest_duplicate_key");
        var allowed = new HashSet<string> { "schemaVersion", "id", "name", "description", "icon", "entrypoint", "sdkApi", "required" };
        if (seen.Any(k => !allowed.Contains(k))) throw new ControlStoreException("manifest_unknown_field");
        if (!root.TryGetProperty("schemaVersion", out var sv) || sv.ValueKind != JsonValueKind.Number || !sv.TryGetInt32(out var svi) || svi != 1) throw new ControlStoreException("manifest_schema");
        if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String || idEl.GetString() != id) throw new ControlStoreException("manifest_id_mismatch");
        if (!root.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(n.GetString()) || n.GetString()!.Length > 64) throw new ControlStoreException("manifest_name");
        if (root.TryGetProperty("description", out var d) && (d.ValueKind != JsonValueKind.String || d.GetString()!.Length > 256)) throw new ControlStoreException("manifest_description");
        if (!root.TryGetProperty("entrypoint", out var ep) || ep.ValueKind != JsonValueKind.String || ep.GetString() != "provider.py") throw new ControlStoreException("manifest_entrypoint");
        if (!root.TryGetProperty("sdkApi", out var api) || api.ValueKind != JsonValueKind.Number || !api.TryGetInt32(out var apiv) || apiv != 2) throw new ControlStoreException("manifest_sdk_api");
        if (!root.TryGetProperty("icon", out var icon) || icon.ValueKind != JsonValueKind.Object || icon.EnumerateObject().Count() != 1 ||
            !icon.TryGetProperty("glyph", out var glyph) || glyph.ValueKind != JsonValueKind.String || glyph.GetString()!.Length is < 1 or > 8) throw new ControlStoreException("manifest_icon");
        if (root.TryGetProperty("required", out var req))
        {
            if (req.ValueKind != JsonValueKind.Object) throw new ControlStoreException("manifest_required");
            if (!req.TryGetProperty("templates", out var ts) || !req.TryGetProperty("primitives", out var ps) ||
                ts.ValueKind != JsonValueKind.Array || ps.ValueKind != JsonValueKind.Array ||
                ts.GetArrayLength() is < 1 or > 16 || ps.GetArrayLength() is < 1 or > 32) throw new ControlStoreException("manifest_required");
            foreach (var x in ts.EnumerateArray().Concat(ps.EnumerateArray()))
                if (x.ValueKind != JsonValueKind.String || !RefRe.IsMatch(x.GetString() ?? "")) throw new ControlStoreException("manifest_required");
        }
        if (!slots.Any(s => s.Slot == "provider")) throw new ControlStoreException("provider_missing");
    }

    public ControlDraftInfo RequestReview(string id, string baseSha)
    {
        lock (_gate)
        {
            var state = LoadState(_stateFile);
            var rec = GetActive(id, baseSha, state);
            if (rec.ValidationOk != true) throw new ControlStoreException("validation_required");
            rec.State = "ready_for_review";
            rec.UpdatedAt = DateTimeOffset.UtcNow.ToString("O");
            SaveState(state);
            int rev = rec.DraftRevision!.Value;
            return DraftInfo(id, rev, rec, Snapshot(id, rev));
        }
    }

    /// <summary>
    /// Reads one verified ready-for-review snapshot into memory. The installer
    /// copies only these bytes, never reopening Agent-writable staging as the
    /// installation source.
    /// </summary>
    public ControlApprovalCandidate CreateApprovalCandidate(string id, string baseSha)
    {
        lock (_gate)
        {
            var state = LoadState(_stateFile);
            var rec = GetActive(id, baseSha, state);
            if (rec.State != "ready_for_review" || rec.ValidationOk != true) throw new ControlStoreException("review_not_ready");
            int rev = rec.DraftRevision!.Value;
            var slots = Snapshot(id, rev);
            string actual = ComputeBaseSha(slots);
            if (!string.Equals(actual, baseSha, StringComparison.Ordinal)) throw new ControlStoreException("base_sha_mismatch");
            var files = slots.Select(s => new ControlFileSnapshot(s.Slot, SlotFromName(s.Slot), s.Bytes.ToArray(),
                Convert.ToHexString(SHA256.HashData(s.Bytes)).ToLowerInvariant())).ToArray();
            return new ControlApprovalCandidate(id, rev, actual, files);
        }
    }

    public void MarkInstalled(string id, int revision, string baseSha)
    {
        lock (_gate)
        {
            var state = LoadState(_stateFile);
            if (!state.TryGetValue(id, out var rec) || rec.DraftRevision != revision ||
                rec.State != "ready_for_review" || rec.ValidationOk != true ||
                !string.Equals(rec.BaseSha, baseSha, StringComparison.Ordinal))
                throw new ControlStoreException("install_state_conflict");
            rec.State = "installed";
            rec.DraftRevision = null;
            rec.InstalledRevision = revision;
            rec.InstalledBaseSha = baseSha;
            rec.UpdatedAt = DateTimeOffset.UtcNow.ToString("O");
            SaveState(state);
        }
    }

    public void ForgetInstalled(string id)
    {
        lock (_gate)
        {
            var state = LoadState(_stateFile);
            if (state.TryGetValue(id, out var rec) && rec.DraftRevision == null)
            {
                state.Remove(id);
                SaveState(state);
            }
        }
    }
}
