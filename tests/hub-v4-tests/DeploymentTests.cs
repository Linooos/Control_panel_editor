using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Runtime;
using WinControlBar.Hub.Core.Validation;

namespace HubV4Tests;

internal static class DeploymentTests
{
    public static void Run()
    {
        StoreBasicsAndAcl();
        StoreCorruptionFailClosed();
        DeployCasUpgradeAndQuery();
        DigestRules();
        ProviderBindingAndLimits();
        RollbackAndRetire();
        RevisionHistoryCap();
        PersistenceRestartAndFailures();
        NarrowedCatalogAndValidation();
    }

    private static string TempDir(string prefix = "wcb-hub-v4-deploy-") =>
        Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));

    private static void Cleanup(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    private static void StoreBasicsAndAcl()
    {
        string dir = TempDir();
        try
        {
            var store = new DeploymentStore(dir);
            T.Equal(store.FilePath, Path.Combine(Path.GetFullPath(dir), "deployments.json"), "store default path");
            DeploymentStoreState initial = store.Load();
            T.Equal(initial.Slots.Count, 0, "missing store loads empty");
            T.Check(!File.Exists(store.FilePath), "load of missing store creates no file");
            T.Check(Directory.Exists(dir), "load creates state directory");

            var manager = new DeploymentManager(store, V4Catalog.Default, () => 42.0);
            DeploymentRecord rec = manager.Deploy(
                Vectors.Put("dep-a", 1, 0, "prov-a", new object[] { Vectors.SliderRow() }));
            T.Check(File.Exists(store.FilePath), "save creates deployments.json");

            DeploymentStoreState state = store.Load();
            T.Equal(state.Slots.Count, 1, "loaded slot count");
            T.Equal(state.Slots[0].DeploymentId, "dep-a", "loaded slot id");
            T.Equal(state.Slots[0].Status, DeploymentStatus.Active, "loaded slot status");
            T.Equal(state.Slots[0].CurrentRevision, 1L, "loaded current revision");
            T.Equal(state.Slots[0].Revisions.Count, 1, "loaded revision count");
            T.Equal(state.Slots[0].Revisions[0].Digest, rec.Digest, "loaded digest matches");
            T.Equal(state.Slots[0].Revisions[0].ActivatedAt, 42.0, "loaded activatedAt");
            T.Equal(state.Slots[0].Revisions[0].Blueprint.Provider.Id, "prov-a", "loaded provider id");
            T.Equal(state.Slots[0].Revisions[0].Blueprint.Groups.Count, 1, "loaded group count");

            string[] files = Directory.GetFiles(dir);
            T.Check(!files.Any(f => Path.GetFileName(f).Contains(".tmp.", StringComparison.Ordinal)),
                "no temp files after save");
            T.Equal(files.Count(f => Path.GetFileName(f) == "deployments.json"), 1, "single deployments.json");

            string text = File.ReadAllText(store.FilePath);
            T.Check(!text.Contains("pending", StringComparison.Ordinal), "store has no runtime pending");
            T.Check(!text.Contains("snapshotSeq", StringComparison.Ordinal), "store has no runtime seq");
            T.Check(!text.Contains("leases", StringComparison.Ordinal), "store has no leases");
            T.Check(text.Contains("\"storeVersion\":1", StringComparison.Ordinal), "store has version envelope");

            // Concurrent readers never observe a partial file while saves replace it.
            bool readerFailed = false;
            var cts = new CancellationTokenSource();
            Task reader = Task.Run(() =>
            {
                while (!cts.IsCancellationRequested)
                {
                    try
                    {
                        DeploymentStoreState loaded = store.Load();
                        if (loaded.Slots.Count == 0)
                            readerFailed = true;
                    }
                    catch
                    {
                        readerFailed = true;
                    }
                }
            });
            for (int rev = 2; rev <= 12; rev++)
            {
                manager.Deploy(Vectors.Put(
                    "dep-a", rev, rev - 1, "prov-a", new object[] { Vectors.SliderRow() }));
            }
            cts.Cancel();
            reader.Wait(TimeSpan.FromSeconds(10));
            T.Check(!readerFailed, "concurrent readers always see a complete store");
            T.Equal(store.Load().Slots[0].CurrentRevision, 12L, "final revision persisted after concurrent reads");

            if (OperatingSystem.IsWindows())
                AssertWindowsAcl(dir, store.FilePath);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void AssertWindowsAcl(string dir, string file)
    {
        SecurityIdentifier sid = WindowsIdentity.GetCurrent().User!;

        DirectorySecurity directorySecurity = new DirectoryInfo(dir).GetAccessControl();
        T.Check(directorySecurity.AreAccessRulesProtected, "state dir ACL inheritance disabled");
        List<FileSystemAccessRule> dirRules = directorySecurity
            .GetAccessRules(includeExplicit: true, includeInherited: true, targetType: typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(rule => rule.AccessControlType == AccessControlType.Allow)
            .ToList();
        T.Equal(dirRules.Count, 1, "state dir has single allow rule");
        if (dirRules.Count == 1)
        {
            T.Check(dirRules[0].IdentityReference!.Equals(sid), "state dir allow rule is current user");
            T.Equal(dirRules[0].FileSystemRights, FileSystemRights.FullControl, "state dir full control");
        }

        FileSecurity fileSecurity = new FileInfo(file).GetAccessControl();
        T.Check(fileSecurity.AreAccessRulesProtected, "deployments.json ACL inheritance disabled");
        List<FileSystemAccessRule> fileRules = fileSecurity
            .GetAccessRules(includeExplicit: true, includeInherited: true, targetType: typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(rule => rule.AccessControlType == AccessControlType.Allow)
            .ToList();
        T.Equal(fileRules.Count, 1, "deployments.json has single allow rule");
        if (fileRules.Count == 1)
        {
            T.Check(fileRules[0].IdentityReference!.Equals(sid), "deployments.json rule is current user");
            T.Equal(fileRules[0].FileSystemRights, FileSystemRights.FullControl, "deployments.json full control");
        }
    }

    private static void StoreCorruptionFailClosed()
    {
        string dir = TempDir();
        try
        {
            var store = new DeploymentStore(dir);
            var manager = new DeploymentManager(store, V4Catalog.Default, () => 42.0);
            manager.Deploy(Vectors.Put("dep-a", 1, 0, "prov-a", new object[] { Vectors.SliderRow() }));
            byte[] validBytes = File.ReadAllBytes(store.FilePath);
            string validText = Encoding.UTF8.GetString(validBytes);

            string digest = Regex.Match(validText, "\"digest\":\"([0-9a-f]{64})\"").Groups[1].Value;
            T.Equal(digest.Length, 64, "fixture digest extracted");

            var cases = new List<(string Name, byte[] Bytes)>
            {
                ("malformed json", Encoding.UTF8.GetBytes("{")),
                ("empty file", Array.Empty<byte>()),
                ("duplicate key", Encoding.UTF8.GetBytes("{\"storeVersion\":1,\"storeVersion\":1,\"slots\":[]}")),
                ("non finite number", Encoding.UTF8.GetBytes("{\"storeVersion\":NaN,\"slots\":[]}")),
                ("unknown root field", Encoding.UTF8.GetBytes("{\"storeVersion\":1,\"slots\":[],\"extra\":1}")),
                ("missing slots", Encoding.UTF8.GetBytes("{\"storeVersion\":1}")),
                ("wrong store version", Encoding.UTF8.GetBytes("{\"storeVersion\":2,\"slots\":[]}")),
                ("wrong root type", Encoding.UTF8.GetBytes("[]")),
                ("bad utf8", new byte[] { 0xff, 0xfe }),
                ("digest mismatch", Encoding.UTF8.GetBytes(validText.Replace(
                    digest, (digest[0] == '0' ? "1" : "0") + digest[1..], StringComparison.Ordinal))),
                ("current revision mismatch", Encoding.UTF8.GetBytes(validText.Replace(
                    "\"currentRevision\":1", "\"currentRevision\":2", StringComparison.Ordinal))),
                ("unknown slot field", Encoding.UTF8.GetBytes(validText.Replace(
                    "\"status\":\"active\"", "\"status\":\"active\",\"extra\":true", StringComparison.Ordinal))),
                ("invalid slot status", Encoding.UTF8.GetBytes(validText.Replace(
                    "\"status\":\"active\"", "\"status\":\"paused\"", StringComparison.Ordinal))),
                ("invalid deployment id", Encoding.UTF8.GetBytes(validText.Replace(
                    "\"deploymentId\":\"dep-a\"", "\"deploymentId\":\"../bad\"", StringComparison.Ordinal))),
                ("bad activatedAt type", Encoding.UTF8.GetBytes(validText.Replace(
                    "\"activatedAt\":42", "\"activatedAt\":\"42\"", StringComparison.Ordinal))),
                ("bad digest format", Encoding.UTF8.GetBytes(validText.Replace(
                    digest, new string('Z', 64), StringComparison.Ordinal))),
            };
            foreach ((string name, byte[] bytes) in cases)
            {
                File.WriteAllBytes(store.FilePath, bytes);
                HubApiException ex = T.ExpectHub(
                    () => store.Load(), 500, "deployment_store_failed", "corrupt store: " + name);
                T.Check(!(ex.Message.Contains("..\\", StringComparison.Ordinal) ||
                          ex.Message.Contains("D:\\", StringComparison.Ordinal)),
                    "corrupt store error does not leak path: " + name);
                T.Check(File.ReadAllBytes(store.FilePath).SequenceEqual(bytes),
                    "corrupt store leaves file untouched: " + name);
            }

            // A start-up manager over a corrupt store also fails closed without deleting the file.
            File.WriteAllBytes(store.FilePath, Encoding.UTF8.GetBytes("{"));
            T.ExpectHub(() => new DeploymentManager(store), 500, "deployment_store_failed",
                "manager startup corrupt store");
            T.Equal(File.ReadAllText(store.FilePath), "{", "manager startup leaves corrupt file");

            // Oversized file fails before parsing.
            File.Delete(store.FilePath);
            using (var stream = new FileStream(store.FilePath, FileMode.CreateNew, FileAccess.Write))
                stream.SetLength(DeploymentStore.MaxFileBytes + 1L);
            T.ExpectHub(() => store.Load(), 500, "deployment_store_failed", "oversized store file");

            // A directory at the store path is rejected.
            File.Delete(store.FilePath);
            Directory.CreateDirectory(store.FilePath);
            T.ExpectHub(() => store.Load(), 500, "deployment_store_failed", "store path is a directory");
            Directory.Delete(store.FilePath);

            // Valid bytes still load after all corruption experiments.
            File.WriteAllBytes(store.FilePath, validBytes);
            T.Equal(store.Load().Slots.Count, 1, "valid store loads after corrupt file replaced");

            // Save rejects out-of-bound states without touching the valid file.
            var tooManySlots = new List<DeploymentSlotState>();
            for (int i = 0; i < DeploymentStore.MaxSlots + 1; i++)
                tooManySlots.Add(new DeploymentSlotState { DeploymentId = "d" + i, CurrentRevision = 1 });
            T.ExpectHub(() => store.Save(new DeploymentStoreState { Slots = tooManySlots }),
                500, "deployment_store_failed", "save rejects too many slots");
            T.Check(File.ReadAllBytes(store.FilePath).SequenceEqual(validBytes), "failed save leaves store intact");
        }
        finally
        {
            Cleanup(dir);
        }
    }

    private static void DeployCasUpgradeAndQuery()
    {
        using var fx = new Fixture();
        T.Equal(fx.Manager.ListActive().Count, 0, "no active deployments initially");
        T.Equal(fx.Manager.Get("fan-controls"), null, "unknown deployment get null");
        T.Equal(fx.Runtime.SnapshotSeq, 0L, "runtime seq starts at zero");

        DeploymentRecord rec1 = fx.Deploy(
            "fan-controls", "fan.provider", 1, 0,
            new object[] { Vectors.Group("power", "v4.action_tile", Vectors.ButtonItem()) },
            "Fan Controls", 100);
        T.Equal(rec1.DeploymentId, "fan-controls", "rev1 deploymentId");
        T.Equal(rec1.Revision, 1L, "rev1 revision");
        T.Equal(rec1.Status, DeploymentStatus.Active, "rev1 active");
        T.Equal(rec1.ApprovedAt, "2026-12-28T12:00:00Z", "rev1 approvedAt");
        T.Equal(rec1.ApprovedBy, "local-operator", "rev1 approvedBy");
        T.Check(rec1.Digest.Length == 64 && rec1.Digest.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'),
            "rev1 digest is 64 lowercase hex");
        T.Equal(rec1.ActivatedAt, 5000.0, "rev1 activatedAt from manager clock");
        T.Equal(rec1.RollbackOf, null, "rev1 no rollbackOf");
        T.Equal(rec1.Blueprint.Provider.Id, "fan.provider", "rev1 provider id");
        T.Equal(rec1.Blueprint.Provider.Title, "Fan Controls", "rev1 provider title");
        T.Equal(rec1.Blueprint.Provider.Order, 100, "rev1 provider order");
        T.Equal(rec1.Blueprint.Groups.Count, 1, "rev1 group count");
        T.Equal(rec1.Blueprint.Groups[0].Id, "power", "rev1 group id");
        T.Equal(rec1.Blueprint.Groups[0].Items[0].Id, "action", "rev1 item id");
        T.Equal(rec1.Blueprint.Groups[0].Items[0].Kind, "v4.button", "rev1 item kind");
        T.Equal(rec1.Blueprint.Groups[0].Items[0].Props.Label, "Reset", "rev1 item static label");
        T.Equal(fx.Manager.Get("fan-controls")!.Revision, 1L, "get current rev1");
        T.Equal(fx.Manager.ListActive().Count, 1, "one active after first deploy");
        T.Equal(fx.Manager.ActiveDeploymentCount, 1, "active count property");
        T.Equal(fx.Manager.RetainedRevisionCount, 1, "retained revisions property");
        T.Equal(fx.Runtime.SnapshotSeq, 1L, "first deploy bumps runtime snapshotSeq once");

        fx.ManagerNow = 6000.0;
        DeploymentRecord rec2 = fx.Deploy(
            "fan-controls", "fan.provider", 2, 1,
            new object[] { Vectors.SliderWithState("power2") },
            "Fan Controls 2", 50);
        T.Equal(rec2.Revision, 2L, "rev2 revision");
        T.Equal(rec2.ActivatedAt, 6000.0, "rev2 activatedAt");
        T.Equal(rec2.RollbackOf, null, "rev2 no rollbackOf");
        T.Equal(rec2.Blueprint.Provider.Title, "Fan Controls 2", "rev2 title");
        T.Equal(rec2.Blueprint.Provider.Order, 50, "rev2 order");
        T.NotEqual(rec2.Digest, rec1.Digest, "rev2 digest differs");
        T.Equal(fx.Manager.Get("fan-controls", 1)!.Revision, 1L, "history rev1 retained");
        T.Equal(fx.Manager.Get("fan-controls", 1)!.Blueprint.Groups[0].Id, "power", "history rev1 immutable");
        T.Equal(fx.Manager.Get("fan-controls", 1)!.ApprovedBy, "local-operator", "history rev1 approvedBy");
        T.Equal(fx.Manager.Get("fan-controls")!.Revision, 2L, "current rev2");
        T.Equal(fx.Manager.Get("fan-controls", 9), null, "unknown history revision null");
        T.Equal(fx.Manager.Get("fan-controls", 0), null, "zero history revision null");
        T.Equal(fx.Manager.Get("missing", 1), null, "unknown deployment history null");
        T.Equal(fx.Manager.RetainedRevisionCount, 2, "retained revision count is 2");
        T.Equal(fx.Runtime.SnapshotSeq, 2L, "upgrade bumps runtime seq once");

        JsonElement snap = fx.Snap();
        T.Equal(J.I(snap, "seq"), 2L, "snapshot seq after upgrade");
        JsonElement provider = Fixture.ProviderIn(snap, "fan.provider");
        T.Equal(J.S(provider, "title"), "Fan Controls 2", "snapshot provider title from rev2");
        T.Equal(J.I(provider, "order"), 50L, "snapshot provider order from rev2");
        T.Equal(J.B(provider, "online"), false, "unregistered provider offline");
        JsonElement[] groups = J.A(provider, "groups");
        T.Equal(groups.Length, 1, "snapshot only rev2 group");
        T.Equal(J.S(groups[0], "id"), "power2", "snapshot group id from rev2");
        T.Equal(J.S(groups[0], "template"), "v4.slider_with_state", "snapshot template from rev2");
        T.Equal(J.A(groups[0], "items").Length, 2, "snapshot rev2 item count");

        long seqBefore = fx.Runtime.SnapshotSeq;
        HubApiException conflictActive = T.ExpectHub(
            () => fx.Manager.Deploy(Vectors.Put("fan-controls", 2, 1, "fan.provider",
                new object[] { Vectors.SliderRow() })),
            409, "revision_conflict", "stale CAS on active slot");
        T.Equal(conflictActive.Extra["currentRevision"], 2L, "active CAS conflict currentRevision");
        HubApiException conflictReplay = T.ExpectHub(
            () => fx.Manager.Deploy(Vectors.Put("fan-controls", 1, 0, "fan.provider",
                new object[] { Vectors.SliderRow() })),
            409, "revision_conflict", "replayed base0 on active slot");
        T.Equal(conflictReplay.Extra["currentRevision"], 2L, "replayed base conflict currentRevision");
        T.ExpectHub(
            () => fx.Manager.Deploy(Vectors.Put("fan-controls", 4, 2, "fan.provider",
                new object[] { Vectors.SliderRow() })),
            422, "invalid_revision", "skipped revision sequence");
        HubApiException conflictNew = T.ExpectHub(
            () => fx.Manager.Deploy(Vectors.Put("fresh-slot", 2, 1, "other.provider",
                new object[] { Vectors.SliderRow() })),
            409, "revision_conflict", "new slot must start at rev1/base0");
        T.Equal(conflictNew.Extra["currentRevision"], 0L, "new slot conflict currentRevision 0");
        HubApiException conflictNewRev = T.ExpectHub(
            () => fx.Manager.Deploy(Vectors.Put("fresh-slot", 1, 1, "other.provider",
                new object[] { Vectors.SliderRow() })),
            422, "invalid_revision", "new slot revision must equal base+1");
        T.Equal(fx.Manager.Get("fresh-slot"), null, "failed deploy leaves no slot");
        T.Equal(fx.Manager.Get("fan-controls")!.Revision, 2L, "failed deploy leaves current revision");
        T.Equal(fx.Runtime.SnapshotSeq, seqBefore, "failed deploy leaves runtime seq");
        T.Equal(fx.Manager.ListActive().Count, 1, "failed deploy leaves active list");

        // Optional approvedBy is omitted from the record only when absent.
        DeploymentRecord noApprover = fx.Manager.Deploy(Vectors.Put(
            "no-approver", 1, 0, "second.provider",
            new object[] { Vectors.SliderRow("g2") }, "Second", 200, approvedBy: null));
        T.Equal(noApprover.ApprovedBy, null, "approvedBy omitted");
        byte[] wire = DeploymentJson.SerializeRecord(noApprover);
        string wireText = Encoding.UTF8.GetString(wire);
        T.Check(!wireText.Contains("approvedBy", StringComparison.Ordinal), "absent approvedBy omitted on wire");
        T.Check(!wireText.Contains("rollbackOf", StringComparison.Ordinal), "absent rollbackOf omitted on wire");
        T.Check(wireText.Contains("\"status\":\"active\"", StringComparison.Ordinal), "wire record has status");
        JsonElement wireDoc = JsonDocument.Parse(wire).RootElement.Clone();
        T.Equal(J.KeyList(wireDoc), "activatedAt,approvedAt,blueprint,deploymentId,digest,revision,status",
            "wire record closed set without optionals");
        T.Equal(J.I(wireDoc, "revision"), 1L, "wire record revision");
        JsonElement wireProvider = J.O(J.O(wireDoc, "blueprint"), "provider");
        T.Equal(J.S(wireProvider, "id"), "second.provider", "wire record blueprint provider id");
    }

    private static void DigestRules()
    {
        DeploymentPutRequest request = Vectors.Put(
            "digest-slot", 1, 0, "digest.provider",
            new object[] { Vectors.ActionTile("tile") }, "Digest Provider", 7);
        using var fx1 = new Fixture(start: 100.0);
        fx1.ManagerNow = 111.0;
        DeploymentRecord a = fx1.Manager.Deploy(request);
        using var fx2 = new Fixture(start: 200.0);
        fx2.ManagerNow = 999.0;
        DeploymentRecord b = fx2.Manager.Deploy(request);
        T.Equal(a.Digest, b.Digest, "digest ignores activatedAt and wall clock");
        T.Equal(a.ActivatedAt, 111.0, "fixture a activatedAt");
        T.Equal(b.ActivatedAt, 999.0, "fixture b activatedAt");
        T.NotEqual(a.ActivatedAt, b.ActivatedAt, "activatedAt differs between fixtures");

        using var fx3 = new Fixture();
        DeploymentPutRequest differentOrder = Vectors.Put(
            "digest-slot", 1, 0, "digest.provider",
            new object[] { Vectors.ActionTile("tile") }, "Digest Provider", 8);
        T.NotEqual(fx3.Manager.Deploy(differentOrder).Digest, a.Digest, "digest changes with provider order");

        using var fx4 = new Fixture();
        DeploymentPutRequest differentTitle = Vectors.Put(
            "digest-slot", 1, 0, "digest.provider",
            new object[] { Vectors.ActionTile("tile") }, "Digest Provider X", 7);
        T.NotEqual(fx4.Manager.Deploy(differentTitle).Digest, a.Digest, "digest changes with provider title");

        using var fx5 = new Fixture();
        DeploymentPutRequest noBy = Vectors.Put(
            "digest-slot", 1, 0, "digest.provider",
            new object[] { Vectors.ActionTile("tile") }, "Digest Provider", 7, approvedBy: null);
        T.NotEqual(fx5.Manager.Deploy(noBy).Digest, a.Digest, "digest changes when approvedBy omitted");

        using var fx6 = new Fixture();
        DeploymentPutRequest otherTime = Vectors.Put(
            "digest-slot", 1, 0, "digest.provider",
            new object[] { Vectors.ActionTile("tile") }, "Digest Provider", 7,
            approvedAt: "2026-12-28T12:00:00.123Z");
        T.NotEqual(fx6.Manager.Deploy(otherTime).Digest, a.Digest, "digest changes with approvedAt");

        using var fx7 = new Fixture();
        DeploymentPutRequest otherId = Vectors.Put(
            "digest-slot-2", 1, 0, "digest.provider",
            new object[] { Vectors.ActionTile("tile") }, "Digest Provider", 7);
        T.NotEqual(fx7.Manager.Deploy(otherId).Digest, a.Digest, "digest covers deploymentId");

        using var fx8 = new Fixture();
        DeploymentRecord rev2 = fx8.Deploy("dep-ro", "prov-ro", 1, 0, new object[] { Vectors.ActionTile("tile") });
        DeploymentRecord rev3 = fx8.Deploy("dep-ro", "prov-ro", 2, 1, new object[] { Vectors.ActionTile("tile", 2) });
        T.NotEqual(rev2.Digest, rev3.Digest, "digest changes with revision");
        T.Equal(DeploymentJson.SerializeRecord(rev2).SequenceEqual(DeploymentJson.SerializeRecord(rev2)), true,
            "record serialization deterministic");

        // Insertion order of the submitted JSON does not affect the digest.
        string reordered = """
        {"blueprint":{"groups":[{"template":"v4.action_tile","items":[{"props":{"glyph":"\ue713","label":"Reset","visible":true,"variant":"standard","automationName":"Reset auto","status":"ok","statusText":"Idle","errorCode":"none","enabled":true},"kind":"v4.button","stateRev":1,"slot":"action","id":"action"}],"title":"tile title","id":"tile"}],"provider":{"order":7,"title":"Digest Provider","id":"digest.provider"}},"approvedBy":"local-operator","approvedAt":"2026-12-28T12:00:00Z","baseRevision":0,"revision":1,"deploymentId":"digest-slot"}
        """;
        DeploymentPutRequest reorderedRequest = DeploymentValidator.ValidatePut(
            "digest-slot", Encoding.UTF8.GetBytes(reordered), V4Catalog.Default.Capabilities);
        using var fx9 = new Fixture();
        T.Equal(fx9.Manager.Deploy(reorderedRequest).Digest, a.Digest, "digest independent of wire key order");
    }

    private static void ProviderBindingAndLimits()
    {
        using var fx = new Fixture();
        fx.Deploy("slot-a", "shared.provider", 1, 0, new object[] { Vectors.SliderRow("g") });
        HubApiException conflict = T.ExpectHub(
            () => fx.Deploy("slot-b", "shared.provider", 1, 0, new object[] { Vectors.SliderRow("g") }),
            409, "provider_deployment_conflict", "provider binding unique among active slots");
        T.Equal(conflict.Extra["providerId"], "shared.provider", "provider conflict extra providerId");
        T.Equal(conflict.Extra["deploymentId"], "slot-a", "provider conflict extra deploymentId");
        T.Equal(fx.Manager.Get("slot-b"), null, "conflicting deploy not created");
        T.Equal(fx.Runtime.SnapshotSeq, 1L, "conflicting deploy no runtime seq change");

        // Same slot updating itself with the same provider is allowed.
        DeploymentRecord rev2 = fx.Deploy("slot-a", "shared.provider", 2, 1, new object[] { Vectors.SliderRow("g2") });
        T.Equal(rev2.Revision, 2L, "self upgrade keeps provider binding");

        using var fx32 = new Fixture();
        for (int i = 0; i < 32; i++)
        {
            DeploymentRecord record = fx32.Deploy(
                "dep" + i.ToString("00"), "p" + i.ToString("00"), 1, 0,
                new object[] { Vectors.SliderRow("g") });
            T.Equal(record.Revision, 1L, "bulk deploy rev1 " + i);
        }
        T.Equal(fx32.Manager.ActiveDeploymentCount, 32, "32 active deployments allowed");
        T.Equal(fx32.Runtime.SnapshotSeq, 32L, "32 deploys bump seq 32 times");
        HubApiException limit = T.ExpectHub(
            () => fx32.Deploy("dep32", "p32", 1, 0, new object[] { Vectors.SliderRow("g") }),
            422, "provider_limit", "33rd active provider rejected");
        T.Equal(limit.Extra["limit"], 32, "provider_limit extra limit");
        T.Equal(fx32.Manager.ActiveDeploymentCount, 32, "limit failure does not partially activate");
        T.Equal(fx32.Manager.Get("dep32"), null, "limit failure leaves slot absent");
        T.Equal(fx32.Manager.ListActive().Count, 32, "active list stays 32");

        using var fxg = new Fixture();
        for (int d = 0; d < 4; d++)
        {
            var groups = new object[16];
            for (int g = 0; g < 16; g++)
                groups[g] = Vectors.Group("g" + g.ToString("00"), "v4.action_tile", Vectors.ButtonItem());
            fxg.Deploy("grp" + d, "gp" + d, 1, 0, groups);
        }
        int totalGroups = fxg.Manager.ListActive().Sum(record => record.Blueprint.Groups.Count);
        T.Equal(totalGroups, 64, "64 active groups allowed");
        HubApiException groupLimit = T.ExpectHub(
            () => fxg.Deploy("grp4", "gp4", 1, 0, new object[] { Vectors.ActionTile("extra") }),
            422, "too_many_groups", "65th active group rejected");
        T.Equal(groupLimit.Extra["limit"], 64, "too_many_groups extra limit 64");
        T.Equal(fxg.Manager.ListActive().Count, 4, "group limit failure not partially active");
        T.Equal(fxg.Manager.Get("grp4"), null, "group limit failure slot absent");

        // Slot cap (64 incl. retired) and provider release on retire.
        using var fxs = new Fixture();
        for (int i = 0; i < 32; i++)
            fxs.Deploy("old" + i.ToString("00"), "rp" + i.ToString("00"), 1, 0,
                new object[] { Vectors.SliderRow("g") });
        for (int i = 0; i < 32; i++)
        {
            fxs.Manager.Retire("old" + i.ToString("00"),
                DeploymentValidator.ValidateRetire("old" + i.ToString("00"), Vectors.RetireRaw(1)));
        }
        T.Equal(fxs.Manager.ActiveDeploymentCount, 0, "all retired active count zero");
        T.Equal(fxs.Manager.RetiredDeploymentCount, 32, "retired slot count 32");
        for (int i = 0; i < 32; i++)
        {
            // Reuses provider ids released by retirement.
            fxs.Deploy("new" + i.ToString("00"), "rp" + i.ToString("00"), 1, 0,
                new object[] { Vectors.SliderRow("g") });
        }
        T.Equal(fxs.Manager.ActiveDeploymentCount, 32, "32 new active slots after retire");
        T.Equal(fxs.Manager.RetainedRevisionCount, 64, "64 retained revisions (one per slot)");
        HubApiException slotLimit = T.ExpectHub(
            () => fxs.Deploy("overflow", "brandnew", 1, 0, new object[] { Vectors.SliderRow("g") }),
            422, "deployment_limit", "65th slot rejected");
        T.Equal(slotLimit.Extra["limit"], 64, "deployment_limit extra limit");
        T.Equal(fxs.Manager.Get("overflow"), null, "slot limit failure creates nothing");
    }

    private static void RollbackAndRetire()
    {
        using var fx = new Fixture();
        DeploymentRecord rev1 = fx.Deploy(
            "dep-ac", "prov.a", 1, 0,
            new object[] { Vectors.SliderWithState("power") }, "Provider A", 10);
        fx.ManagerNow = 6000.0;
        DeploymentRecord rev2 = fx.Deploy(
            "dep-ac", "prov.b", 2, 1,
            new object[] { Vectors.ActionTile("tile") }, "Provider B", 20);
        fx.ManagerNow = 7000.0;
        long seqBeforeRollback = fx.Runtime.SnapshotSeq;
        DeploymentRecord rev3 = fx.Manager.Rollback("dep-ac",
            DeploymentValidator.ValidateRollback("dep-ac", Vectors.RollbackRaw(2, 1)));
        T.Equal(rev3.Revision, 3L, "rollback creates next revision");
        T.Equal(rev3.RollbackOf, 1L, "rollbackOf target revision");
        T.Equal(rev3.Status, DeploymentStatus.Active, "rollback record active");
        T.Equal(rev3.ApprovedAt, rev1.ApprovedAt, "rollback copies approvedAt");
        T.Equal(rev3.ApprovedBy, rev1.ApprovedBy, "rollback copies approvedBy");
        T.Equal(rev3.ActivatedAt, 7000.0, "rollback activatedAt is current time");
        T.Equal(rev3.Blueprint.Provider.Id, "prov.a", "rollback copies provider binding");
        T.Equal(rev3.Blueprint.Provider.Title, "Provider A", "rollback copies provider title");
        T.Equal(rev3.Blueprint.Groups[0].Id, "power", "rollback copies blueprint groups");
        T.NotEqual(rev3.Digest, rev1.Digest, "rollback digest recomputed for new revision");
        T.Equal(fx.Manager.Get("dep-ac", 1)!.Blueprint.Provider.Id, "prov.a", "history rev1 provider");
        T.Equal(fx.Manager.Get("dep-ac", 2)!.Blueprint.Provider.Id, "prov.b", "history rev2 provider");
        T.Equal(fx.Manager.Get("dep-ac")!.Revision, 3L, "current is rollback rev3");
        T.Equal(fx.Runtime.SnapshotSeq, seqBeforeRollback + 1, "rollback bumps runtime seq once");
        JsonElement snap = fx.Snap();
        T.Equal(J.S(Fixture.ProviderIn(snap, "prov.a"), "title"), "Provider A", "snapshot back to A");
        T.Check(J.KeyList(Fixture.ProviderIn(snap, "prov.a")).Contains("online", StringComparison.Ordinal),
            "snapshot shows rolled-back provider");
        T.Check(!snap.GetProperty("providers").EnumerateArray()
            .Any(p => p.GetProperty("id").GetString() == "prov.b"), "old provider removed from snapshot");

        // rollback CAS/validation failures
        HubApiException baseConflict = T.ExpectHub(
            () => fx.Manager.Rollback("dep-ac", DeploymentValidator.ValidateRollback("dep-ac", Vectors.RollbackRaw(2, 1))),
            409, "revision_conflict", "rollback base mismatch");
        T.Equal(baseConflict.Extra["currentRevision"], 3L, "rollback conflict currentRevision");
        T.ExpectHub(
            () => fx.Manager.Rollback("dep-ac", DeploymentValidator.ValidateRollback("dep-ac", Vectors.RollbackRaw(3, 99))),
            404, "unknown_revision", "rollback to unknown revision");
        T.ExpectHub(
            () => fx.Manager.Rollback("dep-ac", DeploymentValidator.ValidateRollback("dep-ac", Vectors.RollbackRaw(3, 3))),
            422, "invalid_revision", "rollback to same revision rejected");
        T.ExpectHub(
            () => fx.Manager.Rollback("missing", DeploymentValidator.ValidateRollback("missing", Vectors.RollbackRaw(1, 1))),
            422, "invalid_revision", "rollback same revision validates before slot lookup");
        T.ExpectHub(
            () => fx.Manager.Rollback("missing", DeploymentValidator.ValidateRollback("missing", Vectors.RollbackRaw(1, 2))),
            404, "unknown_deployment", "rollback unknown deployment");

        // Provider conflict on rollback: rev2 provider B is currently free, but bind B elsewhere first.
        fx.Deploy("other-slot", "prov.b", 1, 0, new object[] { Vectors.SliderRow("g") });
        HubApiException providerConflict = T.ExpectHub(
            () => fx.Manager.Rollback("dep-ac", DeploymentValidator.ValidateRollback("dep-ac", Vectors.RollbackRaw(3, 2))),
            409, "provider_deployment_conflict", "rollback provider conflict");
        T.Equal(providerConflict.Extra["deploymentId"], "other-slot", "rollback conflict existing slot");
        T.Equal(providerConflict.Extra["providerId"], "prov.b", "rollback conflict provider");
        fx.Manager.Retire("other-slot", DeploymentValidator.ValidateRetire("other-slot", Vectors.RetireRaw(1)));

        // Retire
        T.ExpectHub(
            () => fx.Manager.Retire("dep-ac", DeploymentValidator.ValidateRetire("dep-ac", Vectors.RetireRaw(2))),
            409, "revision_conflict", "retire base mismatch");
        T.ExpectHub(
            () => fx.Manager.Retire("missing", DeploymentValidator.ValidateRetire("missing", Vectors.RetireRaw(1))),
            404, "unknown_deployment", "retire unknown deployment");
        long seqBeforeRetire = fx.Runtime.SnapshotSeq;
        DeploymentRecord retired = fx.Manager.Retire("dep-ac",
            DeploymentValidator.ValidateRetire("dep-ac", Vectors.RetireRaw(3)));
        T.Equal(retired.Status, DeploymentStatus.Retired, "retire record status");
        T.Equal(retired.Revision, 3L, "retire keeps current revision");
        T.Equal(retired.Digest, rev3.Digest, "retire does not change digest");
        T.Equal(fx.Manager.Get("dep-ac")!.Status, DeploymentStatus.Retired, "get current after retire");
        T.Equal(fx.Manager.Get("dep-ac", 1)!.Status, DeploymentStatus.Retired, "history status reflects slot");
        T.Equal(fx.Manager.Get("dep-ac", 3)!.Status, DeploymentStatus.Retired, "current status retired");
        T.Equal(fx.Manager.ListActive().Count, 0, "retired not in active list");
        T.Equal(fx.Manager.ActiveDeploymentCount, 0, "active count zero after retire");
        T.Equal(fx.Manager.RetiredDeploymentCount, 2, "retired count includes earlier retired conflict slot");
        T.Equal(fx.Runtime.SnapshotSeq, seqBeforeRetire + 1, "retire bumps runtime seq once");
        T.Equal(fx.Snap().GetProperty("providers").GetArrayLength(), 0, "retired provider removed from snapshot");
        T.ExpectHub(
            () => fx.Manager.Retire("dep-ac", DeploymentValidator.ValidateRetire("dep-ac", Vectors.RetireRaw(3))),
            409, "deployment_retired", "retire already retired");
        T.ExpectHub(
            () => fx.Manager.Rollback("dep-ac", DeploymentValidator.ValidateRollback("dep-ac", Vectors.RollbackRaw(3, 1))),
            409, "deployment_retired", "rollback retired slot");
        T.ExpectHub(
            () => fx.Manager.Deploy(Vectors.Put("dep-ac", 4, 3, "prov.a", new object[] { Vectors.SliderRow("g") })),
            409, "deployment_retired", "put retired slot");
        T.ExpectHub(
            () => fx.Manager.Deploy(Vectors.Put("dep-ac", 1, 0, "prov.a", new object[] { Vectors.SliderRow("g") })),
            409, "deployment_retired", "put retired slot takes precedence over CAS");
        T.Equal(fx.Manager.Get("dep-ac")!.Status, DeploymentStatus.Retired, "retired slot remains readable");

        // provider released after retire
        DeploymentRecord rebind = fx.Deploy("rebind", "prov.a", 1, 0, new object[] { Vectors.SliderRow("g") });
        T.Equal(rebind.Blueprint.Provider.Id, "prov.a", "retired provider id can be rebound");
        T.Equal(fx.Snap().GetProperty("providers").GetArrayLength(), 1, "rebound provider visible");
    }

    private sealed class FailingStore : IDeploymentStore
    {
        private readonly IDeploymentStore _inner;
        public FailingStore(IDeploymentStore inner) => _inner = inner;
        public bool FailNext { get; set; }
        public DeploymentStoreState Load() => _inner.Load();
        public void Save(DeploymentStoreState state)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new IOException("disk full (simulated)");
            }
            _inner.Save(state);
        }
    }

    private static void RevisionHistoryCap()
    {
        using var fx = new Fixture();
        for (int rev = 1; rev <= 33; rev++)
        {
            DeploymentRecord record = fx.Deploy(
                "hist", "hist.provider", rev, rev - 1,
                new object[] { Vectors.ActionTile("tile") }, "Hist " + rev, 10);
            T.Equal(record.Revision, (long)rev, "history deploy revision " + rev);
        }
        T.Equal(fx.Manager.Get("hist")!.Revision, 33L, "history current revision 33");
        T.Equal(fx.Manager.Get("hist", 1), null, "oldest revision 1 evicted");
        T.Equal(fx.Manager.Get("hist", 2)!.Revision, 2L, "revision 2 retained");
        T.Equal(fx.Manager.Get("hist", 33)!.Revision, 33L, "revision 33 retained");
        T.Equal(fx.Manager.RetainedRevisionCount, 32, "retains at most 32 revisions per slot");
        DeploymentStoreState state = fx.Store.Load();
        T.Equal(state.Slots.Single().Revisions.Count, 32, "persisted store holds 32 revisions");
        T.Equal(state.Slots.Single().Revisions[0].Revision, 2L, "persisted oldest revision is 2");
        T.Equal(state.Slots.Single().Revisions[^1].Revision, 33L, "persisted newest revision is 33");

        T.ExpectHub(
            () => fx.Manager.Rollback("hist", DeploymentValidator.ValidateRollback("hist", Vectors.RollbackRaw(33, 1))),
            404, "unknown_revision", "rollback to evicted revision rejected");
        T.Equal(fx.Manager.Get("hist")!.Revision, 33L, "evicted rollback leaves current revision");
        fx.ManagerNow = 6000.0;
        DeploymentRecord rolled = fx.Manager.Rollback("hist",
            DeploymentValidator.ValidateRollback("hist", Vectors.RollbackRaw(33, 2)));
        T.Equal(rolled.Revision, 34L, "rollback to retained revision 2 creates rev34");
        T.Equal(rolled.RollbackOf, 2L, "history rollback target 2");
        T.Equal(fx.Manager.Get("hist", 2), null, "adding rev34 evicts revision 2");
        T.Equal(fx.Manager.Get("hist", 3)!.Revision, 3L, "revision 3 retained as new oldest");
        T.Equal(fx.Manager.Get("hist", 4)!.Revision, 4L, "revision 4 retained");
        T.Equal(fx.Manager.Get("hist", 34)!.RollbackOf, 2L, "rev34 current with rollbackOf 2");
        T.Equal(fx.Manager.RetainedRevisionCount, 32, "still 32 revisions after rollback");
        DeploymentStoreState reloaded = new DeploymentStore(fx.StateDir).Load();
        T.Equal(reloaded.Slots.Single().Revisions.Count, 32, "rolled history persists 32 revisions");
        T.Equal(reloaded.Slots.Single().Revisions[0].Revision, 3L, "persisted oldest revision is 3 after rollback");
        T.Equal(reloaded.Slots.Single().Revisions[^1].RollbackOf, 2L, "persisted rev34 rollbackOf survives");
    }

    private static void PersistenceRestartAndFailures()
    {
        string dir = TempDir();
        try
        {
            using (var fx = new Fixture(stateDir: dir, deleteOnDispose: false))
            {
                fx.Deploy("persist-dep", "persist.prov", 1, 0,
                    new object[] { Vectors.SliderWithState("power") }, "Persisted", 33);
                T.Equal(fx.Register("persist.prov").StatusCode, 201, "register persisted fixture");
                fx.ManagerNow = 6000.0;
                fx.Deploy("persist-dep", "persist.prov", 2, 1,
                    new object[] { Vectors.SliderWithState("power", 1, 45, true) }, "Persisted 2", 44);
                T.Equal(fx.Ingress("persist.prov", Vectors.Toggle("power", "wifi", "p:1", false)).StatusCode,
                    200, "toggle accepted before restart");
                T.Check(fx.Snap().GetProperty("seq").GetInt64() > 0, "seq positive before restart");
            }

            var store = new DeploymentStore(dir);
            var manager = new DeploymentManager(store, V4Catalog.Default, () => 7000.0);
            T.Equal(manager.Get("persist-dep")!.Revision, 2L, "restart restores current revision");
            T.Equal(manager.Get("persist-dep")!.ApprovedBy, "local-operator", "restart restores approvedBy");
            T.Equal(manager.Get("persist-dep", 1)!.Blueprint.Provider.Title, "Persisted", "restart restores history");
            T.Equal(manager.ListActive().Count, 1, "restart restores active list");
            using var runtime = new V4Runtime(manager, V4Catalog.Default, 10.0, () => 7000.0);
            T.Equal(runtime.SnapshotSeq, 0L, "restart resets snapshotSeq");
            JsonElement snap = T.Json(runtime.GetSnapshot(null));
            T.Equal(J.I(snap, "seq"), 0L, "restart snapshot seq zero");
            JsonElement provider = Fixture.ProviderIn(snap, "persist.prov");
            T.Equal(J.B(provider, "online"), false, "restart provider unregistered/offline");
            JsonElement wifi = Fixture.ItemIn(snap, "power", "wifi");
            T.Equal(J.B(J.O(wifi, "props"), "checked"), true, "restart item back to rev2 blueprint initial state");
            T.Equal(J.D(J.O(Fixture.ItemIn(snap, "power", "duty"), "props"), "value"), 45.0,
                "restart slider back to rev2 blueprint initial value");
            T.Equal(J.I(wifi, "stateRev"), 1L, "restart item back to blueprint stateRev");
            T.Check(!wifi.TryGetProperty("pending", out _), "restart clears pending");
            T.Equal(runtime.GetProviderStatuses().Count, 1, "restart provider status union has deployed provider");
            T.Equal(runtime.GetProviderStatuses()[0].Registered, false, "restart provider not registered");
            T.Equal(runtime.GetProviderStatuses()[0].Online, false, "restart provider offline");
            T.Equal(runtime.GetProviderStatuses()[0].LeaseEpoch, null, "restart provider epoch null");

            T.ExpectError(runtime.PollProviderEvents("persist.prov", null, null), 404, "unknown_provider",
                "restart queue empty (provider not registered)");
            T.Equal(runtime.RegisterProvider("persist.prov", null, null).StatusCode, 201, "register after restart");
            JsonElement poll = T.Json(runtime.PollProviderEvents("persist.prov", null, null));
            T.Equal(J.A(poll, "events").Length, 0, "restart queue empty after register");
            T.Equal(T.Json(runtime.RegisterProvider("persist.prov", null, null)).GetProperty("created").GetBoolean(), false,
                "reregister existing after restart");

            // Save failure never activates memory state or bumps seq.
            var inner = new DeploymentStore(dir);
            var failing = new FailingStore(inner);
            var failManager = new DeploymentManager(failing, V4Catalog.Default, () => 8000.0);
            using var failRuntime = new V4Runtime(failManager, V4Catalog.Default, 10.0, () => 8000.0);
            long failSeq = failRuntime.SnapshotSeq;
            failing.FailNext = true;
            HubApiException storeFail = T.ExpectHub(
                () => failManager.Deploy(Vectors.Put("persist-dep", 3, 2, "persist.prov",
                    new object[] { Vectors.SliderRow("newgroup") })),
                500, "deployment_store_failed", "store save failure surfaced");
            T.Check(!storeFail.Message.Contains("disk", StringComparison.OrdinalIgnoreCase),
                "store failure message does not leak internal IO detail");
            T.Equal(failManager.Get("persist-dep")!.Revision, 2L, "failed save does not change current revision");
            T.Equal(failManager.Get("persist-dep", 3), null, "failed save leaves no new revision");
            T.Equal(failRuntime.SnapshotSeq, failSeq, "failed save does not bump runtime seq");
            T.Equal(inner.Load().Slots.Single(s => s.DeploymentId == "persist-dep").CurrentRevision, 2L,
                "failed save leaves persisted store unchanged");
            T.Equal(T.Json(failRuntime.GetSnapshot(null)).GetProperty("providers").GetArrayLength(), 1,
                "failed save leaves snapshot unchanged");

            failing.FailNext = true;
            T.ExpectHub(
                () => failManager.Retire("persist-dep", DeploymentValidator.ValidateRetire("persist-dep", Vectors.RetireRaw(2))),
                500, "deployment_store_failed", "retire save failure surfaced");
            T.Equal(failManager.Get("persist-dep")!.Status, DeploymentStatus.Active, "failed retire leaves active");
            T.Equal(failManager.ActiveDeploymentCount, 1, "failed retire leaves active count");

            failing.FailNext = true;
            T.ExpectHub(
                () => failManager.Rollback("persist-dep", DeploymentValidator.ValidateRollback("persist-dep", Vectors.RollbackRaw(2, 1))),
                500, "deployment_store_failed", "rollback save failure surfaced");
            T.Equal(failManager.Get("persist-dep")!.Revision, 2L, "failed rollback leaves current revision");
        }
        finally
        {
            Cleanup(dir);
        }
    }

    private static void NarrowedCatalogAndValidation()
    {
        const string narrowJson = """
        {"schemaVersion":4,"catalogVersion":"2030.1.1","primitives":{"v4.button":{"kernel":"button"}},"templates":{"v4.action_tile":{"slots":[{"slot":"action","primitive":["v4.button"],"required":true}]}}}
        """;
        V4Catalog narrow = V4Catalog.FromBytes(Encoding.UTF8.GetBytes(narrowJson));
        T.Equal(narrow.Version, "2030.1.1", "narrowed catalog version");
        T.Check(narrow.Hash.Length == 64, "narrowed catalog hash length");
        T.Check(narrow.Capabilities.AllowsTemplate("v4.action_tile"), "narrow allows action_tile");
        T.Check(!narrow.Capabilities.AllowsTemplate("v4.slider_row"), "narrow rejects slider_row");
        T.Check(narrow.Capabilities.AllowsPrimitive("v4.button"), "narrow allows button");
        T.Check(!narrow.Capabilities.AllowsPrimitive("v4.state_button"), "narrow rejects state_button");
        T.ExpectHub(() => V4Catalog.FromBytes(Encoding.UTF8.GetBytes("{\"schemaVersion\":4}")),
            422, "missing_field", "narrow catalog missing fields");
        T.ExpectHub(() => V4Catalog.FromBytes(Encoding.UTF8.GetBytes("{")),
            422, "invalid_json", "narrow catalog invalid json");
        T.ExpectHub(() => V4Catalog.FromBytes(Encoding.UTF8.GetBytes(new string(' ', ControlV4Validator.MaxCatalogBytes + 1))),
            413, "frame_too_large", "narrow catalog oversized");
        T.ExpectHub(() => V4Catalog.FromFile(Path.Combine(Path.GetTempPath(), "wcb-missing-" + Guid.NewGuid().ToString("N") + ".json")),
            500, "catalog_unreadable", "narrow catalog unreadable file");

        string temp = TempDir("wcb-hub-v4-cat-");
        Directory.CreateDirectory(temp);
        try
        {
            string path = Path.Combine(temp, "narrow.json");
            File.WriteAllText(path, narrowJson, new UTF8Encoding(false));
            V4Catalog fromFile = V4Catalog.FromFile(path);
            T.Equal(fromFile.Hash, narrow.Hash, "catalog file hash matches bytes");
            T.Equal(fromFile.Version, narrow.Version, "catalog file version");
            string bigPath = Path.Combine(temp, "big.json");
            File.WriteAllBytes(bigPath, new byte[ControlV4Validator.MaxCatalogBytes + 1]);
            T.ExpectHub(() => V4Catalog.FromFile(bigPath), 413, "frame_too_large", "catalog oversized file");
        }
        finally
        {
            Cleanup(temp);
        }

        using var fx = new Fixture(catalog: narrow);
        DeploymentPutRequest defaultSlider = Vectors.Put(
            "narrow-dep", 1, 0, "narrow.prov", new object[] { Vectors.SliderRow("g") });
        T.ExpectHub(() => fx.Manager.Deploy(defaultSlider), 422, "unknown_template",
            "manager rejects template outside narrowed catalog");
        T.Equal(fx.Manager.Get("narrow-dep"), null, "narrowed rejection creates nothing");

        DeploymentPutRequest stateButton = Vectors.Put(
            "narrow-dep", 1, 0, "narrow.prov",
            new object[]
            {
                Vectors.Group("tile", "v4.action_tile",
                    Vectors.Item("action", "action", "v4.state_button", 1, Vectors.StateButtonProps())),
            });
        T.ExpectHub(() => fx.Manager.Deploy(stateButton), 422, "unknown_primitive",
            "manager rejects primitive outside narrowed catalog");

        DeploymentPutRequest actionButton = Vectors.Put(
            "narrow-dep", 1, 0, "narrow.prov",
            new object[] { Vectors.ActionTile("tile") });
        T.Equal(fx.Manager.Deploy(actionButton).Revision, 1L, "narrowed catalog accepts action_tile/button");
        T.Equal(fx.Runtime.CatalogVersion, "2030.1.1", "runtime reports narrowed version");
        T.Equal(fx.Runtime.CatalogHash, narrow.Hash, "runtime reports narrowed hash");
        HubHttpResponse catalogResponse = fx.Runtime.GetCatalog();
        using (JsonDocument doc = JsonDocument.Parse(catalogResponse.Body))
        {
            T.Equal(doc.RootElement.GetProperty("catalogVersion").GetString(), "2030.1.1", "catalog document narrowed");
            T.Equal(doc.RootElement.GetProperty("primitives").EnumerateObject().Count(), 1, "catalog has one primitive");
            T.Equal(doc.RootElement.GetProperty("templates").EnumerateObject().Count(), 1, "catalog has one template");
        }

        // Rollback target revalidated under current (narrowed) catalog.
        string dir = TempDir();
        try
        {
            using (var full = new Fixture(stateDir: dir, deleteOnDispose: false))
            {
                full.Deploy("rb", "rb.prov", 1, 0, new object[] { Vectors.ActionTile("tile") }, "P", 10);
                full.Deploy("rb", "rb.prov", 2, 1, new object[] { Vectors.SliderRow("slider") }, "P", 10);
            }
            var narrowStore = new DeploymentStore(dir);
            var narrowManager = new DeploymentManager(narrowStore, narrow, () => 9000.0);
            T.Equal(narrowManager.Get("rb")!.Revision, 2L, "narrow manager loads persisted store");
            // rev1 (action_tile) is valid under the narrowed catalog; rev2 (slider_row) is not.
            T.ExpectHub(
                () => narrowManager.Rollback("rb", DeploymentValidator.ValidateRollback("rb", Vectors.RollbackRaw(2, 2))),
                422, "invalid_revision", "rollback to current revision rejected");
            DeploymentRecord rolled = narrowManager.Rollback("rb",
                DeploymentValidator.ValidateRollback("rb", Vectors.RollbackRaw(2, 1)));
            T.Equal(rolled.Revision, 3L, "narrow rollback to valid rev1 succeeds");
            T.Equal(rolled.Blueprint.Groups[0].Template, "v4.action_tile", "narrow rollback target blueprint");
            T.ExpectHub(
                () => narrowManager.Rollback("rb", DeploymentValidator.ValidateRollback("rb", Vectors.RollbackRaw(3, 2))),
                422, "unknown_template", "rollback to template outside narrowed catalog rejected");
            T.Equal(narrowManager.Get("rb")!.Revision, 3L, "rejected narrow rollback leaves revision");
        }
        finally
        {
            Cleanup(dir);
        }

        // Typed manager re-validation catches invalid models built directly.
        using var fxTyped = new Fixture();
        var badId = new DeploymentPutRequest
        {
            DeploymentId = "bad id!",
            Revision = 1,
            BaseRevision = 0,
            ApprovedAt = "2026-12-28T12:00:00Z",
            Blueprint = Vectors.Put("ok", 1, 0, "p", new object[] { Vectors.SliderRow("g") }).Blueprint,
        };
        T.ExpectHub(() => fxTyped.Manager.Deploy(badId), 422, "invalid_id", "typed invalid deployment id");
        var badTime = new DeploymentPutRequest
        {
            DeploymentId = "typed-bad",
            Revision = 1,
            BaseRevision = 0,
            ApprovedAt = "2026-12-28 12:00:00",
            Blueprint = Vectors.Put("ok", 1, 0, "p", new object[] { Vectors.SliderRow("g") }).Blueprint,
        };
        T.ExpectHub(() => fxTyped.Manager.Deploy(badTime), 422, "invalid_timestamp", "typed invalid timestamp");
        var badSequence = new DeploymentPutRequest
        {
            DeploymentId = "typed-bad",
            Revision = 3,
            BaseRevision = 1,
            ApprovedAt = "2026-12-28T12:00:00Z",
            Blueprint = Vectors.Put("ok", 1, 0, "p", new object[] { Vectors.SliderRow("g") }).Blueprint,
        };
        T.ExpectHub(() => fxTyped.Manager.Deploy(badSequence), 422, "invalid_revision", "typed invalid sequence");
        T.Equal(fxTyped.Manager.Get("typed-bad"), null, "typed validation failure creates nothing");
    }
}
