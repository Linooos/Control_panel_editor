using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinControlBar.App.Controls;

public sealed record ControlRuntimeInfo(string AbsolutePath, string Version, string Sha256);
public sealed record ControlSdkInfo(int Api, string PayloadVersion, string PayloadDir, string PayloadSha256,
    string LauncherPath, string LauncherSha256);

public sealed class ControlApprovalRecord
{
    public string Id { get; set; } = "";
    public int Revision { get; set; }
    public string ApprovedAt { get; set; } = "";
    public string InstalledDir { get; set; } = "";
    public string BaseSha256 { get; set; } = "";
    public ControlRuntimeInfo Runtime { get; set; } = new("", "", "");
    public ControlSdkInfo Sdk { get; set; } = new(0, "", "", "", "", "");
    public string HubFile { get; set; } = "";
    public List<string> Argv { get; set; } = new();
    public string Cwd { get; set; } = "";
    public string LauncherSha256 { get; set; } = "";
    public string SdkPayloadSha256 { get; set; } = "";
    public List<ControlFileInfo> Files { get; set; } = new();
    public string ManifestSha256 { get; set; } = "";
}

/// <summary>
/// Creates an App-private approval record from an in-memory validated staging
/// snapshot and copies it to a content-addressed installed directory. It
/// probes/launches nothing. Installed execution is added separately.
/// </summary>
public sealed class ControlInstaller
{
    private readonly CustomControlStore _store;
    private readonly string _installedRoot;
    private readonly string _stateFile;
    private readonly string _hubFile;
    private readonly Func<bool> _elevatedCheck;
    private readonly object _gate = new();

    public ControlInstaller(CustomControlStore store, string installedRoot, string stateDir, string hubFile,
        Func<bool>? elevatedCheck = null)
    {
        _store = store;
        _installedRoot = Path.GetFullPath(installedRoot);
        _stateFile = Path.Combine(Path.GetFullPath(stateDir), "approval-store.json");
        _hubFile = Path.GetFullPath(hubFile);
        _elevatedCheck = elevatedCheck ?? Mcp.McpRuntimeService.IsProcessElevated;
    }

    public static string ComputeDirectorySha(string root)
    {
        root = Path.GetFullPath(root);
        if (!Directory.Exists(root)) throw new ControlStoreException("sdk_missing");
        EnsurePlainDirChain(root);
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/'))
            .OrderBy(p => p, StringComparer.Ordinal).ToArray();
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData(Encoding.ASCII.GetBytes("WCB.v3.sdk.payload.v1\0"));
        foreach (var rel in files)
        {
            string full = Path.Combine(root, rel.Replace('/', '\\'));
            if (IsReparse(full)) throw new ControlStoreException("sdk_unsafe");
            byte[] name = Encoding.UTF8.GetBytes(rel);
            byte[] bytes = File.ReadAllBytes(full);
            h.AppendData(BitConverter.GetBytes(name.Length));
            h.AppendData(name);
            h.AppendData(BitConverter.GetBytes((long)bytes.Length));
            h.AppendData(bytes);
        }
        return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
    }

    public static List<string> BuildLaunchPlan(string runtimePath, string launcherPath, string payloadDir,
        string id, string revisionDir, string entry, string hubFile)
    {
        return new List<string>
        {
            runtimePath, "-I", "-B", "-X", "utf8", "-u", launcherPath,
            "--sdk", payloadDir, "--control", id, "--revision-dir", revisionDir,
            "--entry", entry, "--hub-file", hubFile
        };
    }

    public ControlApprovalRecord ApproveAndInstall(string id, string baseSha, ControlRuntimeInfo runtime,
        ControlSdkInfo sdk, DateTimeOffset? now = null)
    {
        if (_elevatedCheck()) throw new ControlStoreException("elevated_refused");
        VerifyRuntimeAndSdk(runtime, sdk);
        var candidate = _store.CreateApprovalCandidate(id, baseSha);
        string safeBase = candidate.BaseSha256;
        string installedDir = Path.Combine(_installedRoot, id, candidate.Revision + "-" + safeBase);
        var record = new ControlApprovalRecord
        {
            Id = id, Revision = candidate.Revision, ApprovedAt = (now ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("O"),
            InstalledDir = installedDir, BaseSha256 = safeBase, Runtime = runtime, Sdk = sdk, HubFile = _hubFile,
            LauncherSha256 = sdk.LauncherSha256, SdkPayloadSha256 = sdk.PayloadSha256
        };
        record.Argv = BuildLaunchPlan(runtime.AbsolutePath, sdk.LauncherPath, sdk.PayloadDir, id, installedDir, "provider.py", _hubFile);
        record.Cwd = installedDir;
        record.Files = candidate.Files.Select(f => new ControlFileInfo(f.Slot, f.Name, f.Bytes.LongLength, f.Sha256)).ToList();
        record.ManifestSha256 = candidate.Files.First(f => f.Slot == "manifest").Sha256;
        string? tmp = null;
        bool committed = false;
        lock (_gate)
        {
            try
            {
                EnsurePlainDirChain(_installedRoot);
                string idDir = Path.Combine(_installedRoot, id);
                EnsurePlainDirChain(idDir);
                if (Directory.Exists(installedDir) || File.Exists(installedDir)) throw new ControlStoreException("install_exists");
                tmp = Path.Combine(idDir, ".tmp-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(tmp);
                foreach (var f in candidate.Files)
                {
                    string dest = Path.Combine(tmp, f.Name);
                    using (var fs = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                    using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
                    { w.Write(new UTF8Encoding(false, true).GetString(f.Bytes)); w.Flush(); fs.Flush(true); }
                    byte[] reread = File.ReadAllBytes(dest);
                    if (reread.LongLength != f.Bytes.LongLength ||
                        Convert.ToHexString(SHA256.HashData(reread)).ToLowerInvariant() != f.Sha256)
                        throw new ControlStoreException("install_write_mismatch");
                }
                Directory.Move(tmp, installedDir);
                tmp = null;
                var all = LoadRecords();
                all[id] = record;
                SaveRecords(all);
                _store.MarkInstalled(id, candidate.Revision, safeBase);
                committed = true;
                return record;
            }
            finally
            {
                if (tmp != null) { try { Directory.Delete(tmp, true); } catch { } }
                if (!committed && Directory.Exists(installedDir)) { try { Directory.Delete(installedDir, true); } catch { } }
            }
        }
    }

    public bool TryGetRecord(string id, out ControlApprovalRecord? record)
    {
        lock (_gate)
        {
            var all = LoadRecords();
            return all.TryGetValue(id, out record);
        }
    }

    public IReadOnlyList<ControlApprovalRecord> ListRecords()
    {
        lock (_gate) return LoadRecords().Values.OrderBy(r => r.Id, StringComparer.Ordinal).ToArray();
    }

    public bool VerifyInstalled(ControlApprovalRecord r, out string code)
    {
        try
        {
            VerifyRuntimeAndSdk(r.Runtime, r.Sdk);
            if (!string.Equals(r.Cwd, r.InstalledDir, StringComparison.Ordinal) ||
                string.Equals(Path.GetFullPath(r.InstalledDir), Path.GetFullPath(r.Cwd), StringComparison.OrdinalIgnoreCase) == false)
                throw new ControlStoreException("record_cwd_mismatch");
            if (!r.Argv.SequenceEqual(BuildLaunchPlan(r.Runtime.AbsolutePath, r.Sdk.LauncherPath, r.Sdk.PayloadDir,
                    r.Id, r.InstalledDir, "provider.py", r.HubFile)))
                throw new ControlStoreException("record_argv_mismatch");
            EnsurePlainDirChain(r.InstalledDir);
            var installed = Directory.EnumerateFiles(r.InstalledDir, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(r.InstalledDir, p).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            var expected = r.Files.OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
            if (!installed.SequenceEqual(expected.Select(f => f.Name), StringComparer.Ordinal)) throw new ControlStoreException("installed_file_set_changed");
            foreach (var f in expected)
            {
                byte[] b = File.ReadAllBytes(Path.Combine(r.InstalledDir, f.Name));
                if (b.LongLength != f.Size || Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant() != f.Sha256)
                    throw new ControlStoreException("installed_tampered");
            }
            if (r.ManifestSha256 != expected.First(f => f.Slot == "manifest").Sha256) throw new ControlStoreException("manifest_sha_changed");
            code = "ok";
            return true;
        }
        catch (ControlStoreException ex) { code = ex.Code; return false; }
        catch { code = "verify_failed"; return false; }
    }

    public void Uninstall(string id)
    {
        lock (_gate)
        {
            var all = LoadRecords();
            all.Remove(id);
            string target = Path.Combine(_installedRoot, id);
            if (Directory.Exists(target))
            {
                if (IsReparse(target)) throw new ControlStoreException("uninstall_path_unsafe");
                Directory.Delete(target, recursive: true);
            }
            SaveRecords(all);
            _store.ForgetInstalled(id);
        }
    }

    private static void VerifyRuntimeAndSdk(ControlRuntimeInfo runtime, ControlSdkInfo sdk)
    {
        if (!Path.IsPathFullyQualified(runtime.AbsolutePath) || !File.Exists(runtime.AbsolutePath) || IsReparse(runtime.AbsolutePath))
            throw new ControlStoreException("runtime_invalid");
        if (!string.Equals(Sha256File(runtime.AbsolutePath), runtime.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new ControlStoreException("runtime_sha_mismatch");
        if (!Path.IsPathFullyQualified(sdk.LauncherPath) || !File.Exists(sdk.LauncherPath) || IsReparse(sdk.LauncherPath) ||
            !string.Equals(Sha256File(sdk.LauncherPath), sdk.LauncherSha256, StringComparison.OrdinalIgnoreCase))
            throw new ControlStoreException("launcher_sha_mismatch");
        if (!Path.IsPathFullyQualified(sdk.PayloadDir) || !Directory.Exists(sdk.PayloadDir) || IsReparse(sdk.PayloadDir) ||
            !string.Equals(ComputeDirectorySha(sdk.PayloadDir), sdk.PayloadSha256, StringComparison.OrdinalIgnoreCase))
            throw new ControlStoreException("sdk_payload_sha_mismatch");
        if (sdk.Api != 2 || string.IsNullOrWhiteSpace(sdk.PayloadVersion)) throw new ControlStoreException("sdk_incompatible");
    }

    private static string Sha256File(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static bool IsReparse(string p)
    {
        try { return (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch { return true; }
    }

    private static void EnsurePlainDirChain(string path)
    {
        if (IsReparse(path)) throw new ControlStoreException("path_unsafe");
        if (!Directory.Exists(path)) Directory.CreateDirectory(path);
        if (IsReparse(path)) throw new ControlStoreException("path_unsafe");
    }

    private Dictionary<string, ControlApprovalRecord> LoadRecords()
    {
        if (!File.Exists(_stateFile)) return new(StringComparer.Ordinal);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, ControlApprovalRecord>>(File.ReadAllBytes(_stateFile))
                   ?? new(StringComparer.Ordinal);
        }
        catch { throw new ControlStoreException("approval_state_corrupt"); }
    }

    private void SaveRecords(Dictionary<string, ControlApprovalRecord> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_stateFile)!);
        var tmp = _stateFile + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(all, new JsonSerializerOptions { WriteIndented = true });
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { fs.Write(bytes); fs.Flush(true); }
            File.Move(tmp, _stateFile, overwrite: true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }
}
