using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Json;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Validation;

namespace WinControlBar.Hub.Core.Runtime;

/// <summary>
/// Durable deployment store at <c>&lt;state-dir&gt;/deployments.json</c>.
/// Only immutable approved revisions and the current slot status are
/// persisted; runtime trackers, pending ops, queues and sequence numbers are
/// never stored. Writes are atomic (same-directory temp file + replace) and
/// both the state directory and every file created are ACL-restricted to the
/// current user. Corrupt or out-of-bound data fails closed with
/// <c>500 deployment_store_failed</c> and never modifies the existing file.
/// </summary>
public sealed class DeploymentStore : IDeploymentStore
{
    public const string FileName = "deployments.json";
    public const int StoreVersion = 1;
    public const int MaxFileBytes = 64 * 1024 * 1024;
    public const int MaxSlots = 64;
    public const int MaxRevisionsPerSlot = 32;

    private const int MaxDepth = 16;
    private const int MaxActiveProviders = 32;
    private const int MaxActiveGroups = 64;

    private static readonly Regex DeploymentIdRegex =
        new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant);

    private static readonly string[] RootRequired = { "storeVersion", "slots" };
    private static readonly string[] SlotRequired = { "deploymentId", "status", "currentRevision", "revisions" };
    private static readonly string[] RevisionRequired =
        { "revision", "approvedAt", "digest", "activatedAt", "blueprint" };
    private static readonly string[] RevisionAllowed =
        { "revision", "approvedAt", "approvedBy", "digest", "activatedAt", "rollbackOf", "blueprint" };

    private readonly object _ioGate = new();

    public DeploymentStore(string stateDir)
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

    public DeploymentStoreState Load()
    {
        lock (_ioGate)
        {
            try
            {
                EnsureStateDir();
                if (Directory.Exists(FilePath))
                    throw StoreFailed();
                if (!File.Exists(FilePath))
                    return new DeploymentStoreState();
                FileAttributes attributes = File.GetAttributes(FilePath);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    throw StoreFailed();
                ApplyFileAcl(FilePath);
                byte[] raw;
                using (var stream = new FileStream(
                           FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.Length > MaxFileBytes)
                        throw StoreFailed();
                    using var buffer = new MemoryStream((int)Math.Min(stream.Length, MaxFileBytes));
                    stream.CopyTo(buffer);
                    raw = buffer.ToArray();
                }
                if (raw.Length == 0 || raw.Length > MaxFileBytes)
                    throw StoreFailed();
                return ParseStore(raw);
            }
            catch (HubApiException ex) when (ex.Status == 500 && ex.Code == "deployment_store_failed")
            {
                throw;
            }
            catch (Exception)
            {
                throw StoreFailed();
            }
        }
    }

    public void Save(DeploymentStoreState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_ioGate)
        {
            try
            {
                SaveCore(state);
            }
            catch (HubApiException ex) when (ex.Status == 500 && ex.Code == "deployment_store_failed")
            {
                throw;
            }
            catch (Exception)
            {
                throw StoreFailed();
            }
        }
    }

    private void SaveCore(DeploymentStoreState state)
    {
        IReadOnlyList<DeploymentSlotState>? slots = state.Slots;
        if (slots is null || slots.Count > MaxSlots)
            throw StoreFailed();

        var ordered = slots.OrderBy(slot => slot.DeploymentId, StringComparer.Ordinal).ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var slotTrees = new List<object?>(ordered.Count);
        int activeGroups = 0;
        int activeCount = 0;
        var activeProviders = new HashSet<string>(StringComparer.Ordinal);
        foreach (DeploymentSlotState slot in ordered)
        {
            if (slot is null || string.IsNullOrEmpty(slot.DeploymentId) ||
                !DeploymentIdRegex.IsMatch(slot.DeploymentId) || !seen.Add(slot.DeploymentId))
            {
                throw StoreFailed();
            }
            if (slot.Revisions is null || slot.Revisions.Count < 1 || slot.Revisions.Count > MaxRevisionsPerSlot)
                throw StoreFailed();
            if (slot.Status is not (DeploymentStatus.Active or DeploymentStatus.Retired))
                throw StoreFailed();
            var revisionTrees = new List<object?>(slot.Revisions.Count);
            long previous = 0;
            foreach (DeploymentRecord record in slot.Revisions)
            {
                if (record is null || record.Revision <= previous || record.Revision < 1 ||
                    record.DeploymentId != slot.DeploymentId || record.Blueprint is null)
                {
                    throw StoreFailed();
                }
                if (record.Blueprint.Provider is null || record.Blueprint.Groups is null ||
                    record.Blueprint.Groups.Count is < 1 or > 16)
                {
                    throw StoreFailed();
                }
                previous = record.Revision;
                revisionTrees.Add(RevisionTree(record));
            }
            if (previous != slot.CurrentRevision)
                throw StoreFailed();
            DeploymentRecord current = slot.Revisions[^1];
            if (slot.Status == DeploymentStatus.Active)
            {
                activeCount++;
                if (activeCount > MaxActiveProviders || !activeProviders.Add(current.Blueprint.Provider.Id))
                    throw StoreFailed();
                activeGroups += current.Blueprint.Groups.Count;
                if (activeGroups > MaxActiveGroups)
                    throw StoreFailed();
            }
            slotTrees.Add(new OrderedMap(
                ("deploymentId", slot.DeploymentId),
                ("status", slot.Status == DeploymentStatus.Active ? "active" : "retired"),
                ("currentRevision", slot.CurrentRevision),
                ("revisions", revisionTrees)));
        }

        byte[] bytes = ModelJson.Serialize(new OrderedMap(
            ("storeVersion", StoreVersion),
            ("slots", slotTrees)));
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
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
            catch
            {
                // Best effort cleanup; original error wins.
            }
            throw;
        }
    }

    private static OrderedMap RevisionTree(DeploymentRecord record)
    {
        var tree = new OrderedMap(
            ("revision", record.Revision),
            ("approvedAt", record.ApprovedAt));
        if (record.ApprovedBy is not null)
            tree.Add(new("approvedBy", record.ApprovedBy));
        tree.Add(new("digest", record.Digest));
        tree.Add(new("activatedAt", record.ActivatedAt));
        if (record.RollbackOf.HasValue)
            tree.Add(new("rollbackOf", record.RollbackOf.Value));
        tree.Add(new("blueprint", DeploymentJson.BlueprintTree(record.Blueprint)));
        return tree;
    }

    private static DeploymentStoreState ParseStore(byte[] raw)
    {
        try
        {
            using JsonDocument document = StrictJson.Parse(
                raw, MaxFileBytes, MaxDepth, "deployment_store_failed", 500);
            JsonElement root = ExpectObject(document.RootElement, RootRequired, RootRequired);
            if (ExpectLong(root.GetProperty("storeVersion")) != StoreVersion)
                throw new FormatException("unsupported store version");
            JsonElement slotsElement = root.GetProperty("slots");
            if (slotsElement.ValueKind != JsonValueKind.Array)
                throw new FormatException("slots must be an array");
            if (slotsElement.GetArrayLength() > MaxSlots)
                throw new FormatException("too many slots");

            var slots = new List<DeploymentSlotState>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var activeProviders = new Dictionary<string, string>(StringComparer.Ordinal);
            int activeCount = 0;
            int activeGroups = 0;
            foreach (JsonElement slotElement in slotsElement.EnumerateArray())
            {
                JsonElement slot = ExpectObject(slotElement, SlotRequired, SlotRequired);
                string deploymentId = ExpectString(slot.GetProperty("deploymentId"));
                if (deploymentId.Length == 0 || !DeploymentIdRegex.IsMatch(deploymentId) ||
                    !seenIds.Add(deploymentId))
                {
                    throw new FormatException("invalid or duplicate deploymentId");
                }
                DeploymentStatus status = ExpectString(slot.GetProperty("status")) switch
                {
                    "active" => DeploymentStatus.Active,
                    "retired" => DeploymentStatus.Retired,
                    _ => throw new FormatException("invalid slot status"),
                };
                long currentRevision = ExpectLong(slot.GetProperty("currentRevision"));
                if (currentRevision < 1)
                    throw new FormatException("invalid currentRevision");
                JsonElement revisionsElement = slot.GetProperty("revisions");
                if (revisionsElement.ValueKind != JsonValueKind.Array)
                    throw new FormatException("revisions must be an array");
                int revisionCount = revisionsElement.GetArrayLength();
                if (revisionCount < 1 || revisionCount > MaxRevisionsPerSlot)
                    throw new FormatException("invalid revision count");

                var revisions = new List<DeploymentRecord>(revisionCount);
                long previous = 0;
                foreach (JsonElement revisionElement in revisionsElement.EnumerateArray())
                {
                    DeploymentRecord record = ParseRevision(deploymentId, status, revisionElement);
                    if (record.Revision <= previous)
                        throw new FormatException("revisions must be strictly increasing");
                    previous = record.Revision;
                    revisions.Add(record);
                }
                if (revisions[^1].Revision != currentRevision)
                    throw new FormatException("currentRevision is not the newest revision");
                if (status == DeploymentStatus.Active)
                {
                    activeCount++;
                    if (activeCount > MaxActiveProviders)
                        throw new FormatException("too many active deployments");
                    string providerId = revisions[^1].Blueprint.Provider.Id;
                    if (!activeProviders.TryAdd(providerId, deploymentId))
                        throw new FormatException("duplicate active provider binding");
                    activeGroups += revisions[^1].Blueprint.Groups.Count;
                    if (activeGroups > MaxActiveGroups)
                        throw new FormatException("too many active groups");
                }
                slots.Add(new DeploymentSlotState
                {
                    DeploymentId = deploymentId,
                    Status = status,
                    CurrentRevision = currentRevision,
                    Revisions = revisions.AsReadOnly(),
                });
            }
            return new DeploymentStoreState { Slots = slots.AsReadOnly() };
        }
        catch (HubApiException)
        {
            throw StoreFailed();
        }
        catch (Exception)
        {
            throw StoreFailed();
        }
    }

    private static DeploymentRecord ParseRevision(
        string deploymentId, DeploymentStatus status, JsonElement element)
    {
        JsonElement revision = ExpectObject(element, RevisionRequired, RevisionAllowed);
        long number = ExpectLong(revision.GetProperty("revision"));
        if (number < 1)
            throw new FormatException("invalid revision");
        string approvedAt = ExpectString(revision.GetProperty("approvedAt"));
        string? approvedBy = null;
        if (revision.TryGetProperty("approvedBy", out JsonElement approvedByElement))
        {
            approvedBy = ExpectString(approvedByElement);
        }
        string digest = ExpectString(revision.GetProperty("digest"));
        if (digest.Length != 64 || !IsLowerHex(digest))
            throw new FormatException("invalid digest");
        JsonElement activatedElement = revision.GetProperty("activatedAt");
        if (activatedElement.ValueKind != JsonValueKind.Number ||
            !activatedElement.TryGetDouble(out double activatedAt) ||
            !double.IsFinite(activatedAt) || activatedAt < 0)
        {
            throw new FormatException("invalid activatedAt");
        }
        long? rollbackOf = null;
        if (revision.TryGetProperty("rollbackOf", out JsonElement rollbackElement))
        {
            long target = ExpectLong(rollbackElement);
            if (target < 1 || target >= number)
                throw new FormatException("invalid rollbackOf");
            rollbackOf = target;
        }
        JsonElement blueprintElement = revision.GetProperty("blueprint");

        // Round-trip through the shared request validator so persisted records
        // are held to the exact same closed-set/model/catalog/plain-text rules.
        var putTree = new OrderedMap(
            ("deploymentId", deploymentId),
            ("revision", number),
            ("baseRevision", number - 1),
            ("approvedAt", approvedAt));
        if (approvedBy is not null)
            putTree.Add(new("approvedBy", approvedBy));
        putTree.Add(new("blueprint", CanonicalJson.ToTree(blueprintElement)));
        byte[] body = ModelJson.Serialize(putTree);
        DeploymentPutRequest validated;
        try
        {
            validated = DeploymentValidator.ValidatePut(
                deploymentId, body, CatalogCapabilities.CompiledDefault);
        }
        catch (HubApiException)
        {
            throw new FormatException("invalid persisted deployment record");
        }
        string expectedDigest = DeploymentJson.ComputeDigest(
            deploymentId, number, validated.ApprovedAt, validated.ApprovedBy, validated.Blueprint);
        if (!string.Equals(expectedDigest, digest, StringComparison.Ordinal))
            throw new FormatException("digest mismatch");

        return new DeploymentRecord
        {
            DeploymentId = deploymentId,
            Revision = number,
            ApprovedAt = validated.ApprovedAt,
            ApprovedBy = validated.ApprovedBy,
            Digest = digest,
            ActivatedAt = activatedAt,
            Status = status,
            RollbackOf = rollbackOf,
            Blueprint = validated.Blueprint,
        };
    }

    private static JsonElement ExpectObject(JsonElement value, string[] required, string[] allowed)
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

    private static long ExpectLong(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long number))
            throw new FormatException("expected integer");
        return number;
    }

    private static string ExpectString(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new FormatException("expected string");
        return value.GetString() ?? "";
    }

    private static bool IsLowerHex(string text)
    {
        foreach (char c in text)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                return false;
        }
        return true;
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
        new(500, "deployment_store_failed", "deployment store operation failed");
}
