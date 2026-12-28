using System.Text;
using System.Text.Json;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Runtime;

namespace HubV4Tests;

internal static class RuntimeLifecycleTests
{
    public static void Run()
    {
        RegisterMetadataAndLeases();
        RegisterLimitAndReenlist();
        OnlineSemantics();
        LeaseExpiryAndStatuses();
    }

    private static byte[] U(string text) => Encoding.UTF8.GetBytes(text);

    private static void RegisterMetadataAndLeases()
    {
        using var fx = new Fixture(leaseTtl: 10.0);
        fx.Deploy("dep", "fan.provider", 1, 0, new object[] { Vectors.SliderWithState("power") });
        T.Equal(fx.Runtime.SnapshotSeq, 1L, "deploy bumps snapshot seq");

        JsonElement snap0 = fx.Snap();
        JsonElement prov0 = Fixture.ProviderIn(snap0, "fan.provider");
        T.Equal(J.B(prov0, "online"), false, "unregistered deployed provider is offline");
        T.Equal(J.KeyList(prov0), "groups,id,online,order,title", "snapshot provider closed set");
        T.Equal(J.S(prov0, "title"), "Fan Controls", "snapshot title from deployment");

        var forbidden = new[]
        {
            ("{\"title\":\"Evil\"}", "$.title"),
            ("{\"order\":3}", "$.order"),
            ("{\"title\":\"X\",\"order\":2}", "$.title"),
            ("{\"extra\":true}", "$.extra"),
        };
        foreach ((string json, string path) in forbidden)
        {
            HubHttpResponse response = fx.Register("fan.provider", json);
            T.ExpectError(response, 422, "provider_metadata_forbidden", "register metadata forbidden " + path);
            T.Equal(J.S(T.Error(response), "path"), path, "metadata forbidden path " + path);
        }
        T.Equal(fx.Runtime.GetProviderStatuses()[0].Registered, false, "forbidden metadata registers nothing");
        T.Equal(fx.Snap().GetProperty("providers").GetArrayLength(), 1, "forbidden metadata leaves snapshot");
        T.Equal(J.S(Fixture.ProviderIn(fx.Snap(), "fan.provider"), "title"), "Fan Controls",
            "forbidden metadata cannot change title");
        T.Equal(J.I(Fixture.ProviderIn(fx.Snap(), "fan.provider"), "order"), 100L,
            "forbidden metadata cannot change order");

        T.ExpectError(fx.Register("fan.provider", "[]"), 422, "invalid_type", "register array body");
        T.ExpectError(fx.Register("fan.provider", "null"), 422, "invalid_type", "register null body");
        T.ExpectError(fx.Register("fan.provider", "{"), 422, "invalid_json", "register malformed json");
        T.ExpectError(fx.Register("fan.provider", "{\"a\":1,\"a\":2}"), 422, "duplicate_key",
            "register duplicate key");
        T.ExpectError(fx.Register("fan.provider", "{\"x\":NaN}"), 422, "non_finite_number",
            "register non-finite number");
        T.ExpectError(fx.Register("Bad Id", null), 422, "invalid_provider_id", "register invalid provider id");
        T.ExpectError(fx.Register("fan.provider", null, -1), 422, "invalid_epoch", "register negative epoch");
        T.ExpectError(fx.Register("fan.provider", null, 1), 409, "superseded",
            "register stale epoch fences brand-new provider");
        T.Equal(J.I(T.Error(fx.Register("fan.provider", null, 1)), "leaseEpoch"), 0L,
            "brand-new superseded epoch 0");
        T.Equal(fx.Runtime.GetProviderStatuses()[0].Registered, false, "rejected register creates nothing");

        fx.SetNow(100.0);
        HubHttpResponse reg1 = fx.Register("fan.provider");
        T.Equal(reg1.StatusCode, 201, "new register status 201");
        JsonElement r1 = T.Json(reg1);
        T.Equal(J.KeyList(r1),
            "created,leaseEpoch,leaseExpiresAt,leaseTtlSec,ok,online,provider,snapshotSeq",
            "register response closed set");
        T.Equal(J.B(r1, "ok"), true, "register ok");
        T.Equal(J.S(r1, "provider"), "fan.provider", "register provider id");
        T.Equal(J.B(r1, "online"), true, "register online true");
        T.Equal(J.B(r1, "created"), true, "register created true");
        T.Equal(J.I(r1, "snapshotSeq"), 2L, "register new bumps seq");
        T.Equal(J.I(r1, "leaseEpoch"), 1L, "new provider epoch 1");
        T.Equal(J.D(r1, "leaseTtlSec"), 10.0, "register lease ttl");
        T.Equal(J.D(r1, "leaseExpiresAt"), 110.0, "register lease expiry");
        T.Check(!T.Body(reg1).Contains("title", StringComparison.Ordinal) &&
                !T.Body(reg1).Contains("order", StringComparison.Ordinal),
            "register response carries no title/order");

        JsonElement prov1 = Fixture.ProviderIn(fx.Snap(), "fan.provider");
        T.Equal(J.B(prov1, "online"), true, "registered provider online in snapshot");
        T.Equal(J.S(prov1, "title"), "Fan Controls", "registered title still from deployment");
        T.Equal(J.I(prov1, "order"), 100L, "registered order still from deployment");

        fx.SetNow(105.0);
        HubHttpResponse reg2 = fx.Register("fan.provider", "{}");
        T.Equal(reg2.StatusCode, 200, "re-register online status 200");
        JsonElement r2 = T.Json(reg2);
        T.Equal(J.B(r2, "created"), false, "re-register created false");
        T.Equal(J.I(r2, "leaseEpoch"), 1L, "online re-register keeps epoch");
        T.Equal(J.D(r2, "leaseExpiresAt"), 115.0, "online re-register refreshes lastSeen");
        T.Equal(J.I(r2, "snapshotSeq"), 2L, "online re-register does not bump seq");
        T.Equal(fx.Runtime.SnapshotSeq, 2L, "runtime seq unchanged on refresh");
        T.Equal(fx.Register("fan.provider", " { } ").StatusCode, 200, "whitespace empty object accepted");

        T.ExpectError(fx.Register("fan.provider", null, 0), 409, "superseded", "register stale epoch");
        T.Equal(J.I(T.Error(fx.Register("fan.provider", null, 0)), "leaseEpoch"), 1L,
            "superseded carries current epoch");
        T.Equal(fx.Register("fan.provider", null, 1).StatusCode, 200, "register current epoch accepted");

        fx.SetNow(107.0);
        T.Equal(fx.Register("new.prov", null, 0).StatusCode, 201, "new provider epoch 0 accepted");
        JsonElement fresh = T.Json(fx.Register("new.prov"));
        T.Equal(J.B(fresh, "created"), false, "new provider second register not created");
        T.Equal(J.I(fresh, "leaseEpoch"), 1L, "new provider epoch stays 1 while online");
    }

    private static void RegisterLimitAndReenlist()
    {
        using var fx = new Fixture(leaseTtl: 10.0);
        fx.SetNow(100.0);
        for (int i = 0; i < 32; i++)
        {
            HubHttpResponse response = fx.Register("p" + i.ToString("00"));
            T.Equal(response.StatusCode, 201, "bulk register provider " + i);
        }
        HubHttpResponse limit = fx.Register("p32");
        T.ExpectError(limit, 422, "provider_limit", "33rd provider rejected");
        T.Equal(J.I(T.Error(limit), "limit"), 32L, "provider_limit extra limit");
        T.Equal(fx.Register("p00").StatusCode, 200, "existing provider re-register allowed at limit");
        T.Equal(fx.Runtime.GetProviderStatuses().Count, 32, "provider statuses has 32 registered");

        // Offline then re-register grants a new epoch.
        fx.SetNow(101.0);
        HubHttpResponse off = fx.Online("p00", "{\"online\":false}");
        T.Equal(off.StatusCode, 200, "p00 offline ok");
        T.Equal(J.I(T.Json(off), "leaseEpoch"), 1L, "offline keeps epoch");
        fx.SetNow(102.0);
        HubHttpResponse reg = fx.Register("p00");
        JsonElement regDoc = T.Json(reg);
        T.Equal(reg.StatusCode, 200, "re-register offline provider 200");
        T.Equal(J.B(regDoc, "created"), false, "re-register offline created false");
        T.Equal(J.B(regDoc, "online"), true, "re-register offline online true");
        T.Equal(J.I(regDoc, "leaseEpoch"), 2L, "re-register offline bumps epoch");

        // Lease expiry discovered lazily by register also bumps the epoch.
        fx.SetNow(200.0);
        HubHttpResponse expired = fx.Register("p01");
        T.Equal(J.I(T.Json(expired), "leaseEpoch"), 2L, "re-register expired bumps epoch");
        T.Equal(J.D(T.Json(expired), "leaseExpiresAt"), 210.0, "expired re-register refreshes expiry");
    }

    private static void OnlineSemantics()
    {
        using var fx = new Fixture(leaseTtl: 10.0);
        fx.SetNow(100.0);
        T.ExpectError(fx.Online("ghost", "{\"online\":true}"), 404, "unknown_provider", "online unknown provider");
        T.ExpectError(fx.Online("Bad Id", "{\"online\":true}"), 422, "invalid_provider_id", "online invalid id");
        T.ExpectError(fx.Online("ghost", "{\"online\":true}", -1), 422, "invalid_epoch", "online negative epoch");

        fx.Deploy("dep", "fan.provider", 1, 0, new object[] { Vectors.SliderRow("fan") });
        fx.Register("fan.provider");
        T.Equal(J.I(fx.Snap(), "seq"), 2L, "setup seq");

        T.ExpectError(fx.Online("fan.provider", "{}"), 422, "missing_field", "online missing field");
        T.Equal(J.S(T.Error(fx.Online("fan.provider", "{}")), "path"), "$.online", "missing online path");
        T.ExpectError(fx.Online("fan.provider", "{\"online\":true,\"x\":1}"), 422, "unknown_field",
            "online unknown field");
        T.ExpectError(fx.Online("fan.provider", "{\"online\":1}"), 422, "invalid_type", "online wrong type");
        T.Equal(J.S(T.Error(fx.Online("fan.provider", "{\"online\":1}")), "path"), "$.online",
            "online wrong type path");
        T.ExpectError(fx.Online("fan.provider", "{\"online\":\"true\"}"), 422, "invalid_type",
            "online string type");
        T.ExpectError(fx.Online("fan.provider", "{"), 422, "invalid_json", "online malformed json");
        T.ExpectError(fx.Online("fan.provider", "[]"), 422, "invalid_type", "online array body");

        fx.SetNow(105.0);
        HubHttpResponse stillOnline = fx.Online("fan.provider", "{\"online\":true}");
        T.Equal(stillOnline.StatusCode, 200, "online true while online 200");
        JsonElement so = T.Json(stillOnline);
        T.Equal(J.B(so, "ok"), true, "online ok");
        T.Equal(J.S(so, "provider"), "fan.provider", "online provider id");
        T.Equal(J.B(so, "online"), true, "online stays true");
        T.Equal(J.B(so, "changed"), false, "online true while online not changed");
        T.Equal(J.I(so, "leaseEpoch"), 1L, "online refresh keeps epoch");
        T.Equal(J.D(so, "leaseExpiresAt"), 115.0, "online refresh extends expiry");
        T.Equal(J.I(so, "snapshotSeq"), 2L, "online refresh does not bump seq");
        T.Equal(J.KeyList(so),
            "changed,leaseEpoch,leaseExpiresAt,leaseTtlSec,ok,online,provider,snapshotSeq",
            "online response closed set");

        fx.SetNow(106.0);
        HubHttpResponse off = fx.Online("fan.provider", "{\"online\":false}");
        JsonElement offDoc = T.Json(off);
        T.Equal(J.B(offDoc, "online"), false, "offline sets online false");
        T.Equal(J.B(offDoc, "changed"), true, "offline changed true");
        T.Equal(J.I(offDoc, "leaseEpoch"), 1L, "offline keeps epoch");
        T.Check(offDoc.GetProperty("leaseExpiresAt").ValueKind == JsonValueKind.Null, "offline expiry null");
        T.Equal(J.I(offDoc, "snapshotSeq"), 3L, "offline bumps seq");
        T.Equal(J.B(Fixture.ProviderIn(fx.Snap(), "fan.provider"), "online"), false, "snapshot offline");

        HubHttpResponse offAgain = fx.Online("fan.provider", "{\"online\":false}");
        T.Equal(J.B(T.Json(offAgain), "changed"), false, "offline while offline not changed");
        T.Equal(fx.Runtime.SnapshotSeq, 3L, "offline no-op no seq bump");

        fx.SetNow(107.0);
        HubHttpResponse on = fx.Online("fan.provider", "{\"online\":true}");
        JsonElement onDoc = T.Json(on);
        T.Equal(J.B(onDoc, "online"), true, "online from offline true");
        T.Equal(J.B(onDoc, "changed"), true, "online from offline changed");
        T.Equal(J.I(onDoc, "leaseEpoch"), 2L, "online from offline bumps epoch");
        T.Equal(J.D(onDoc, "leaseExpiresAt"), 117.0, "online from offline new expiry");
        T.Equal(J.I(onDoc, "snapshotSeq"), 4L, "online from offline bumps seq");

        T.ExpectError(fx.Online("fan.provider", "{\"online\":true}", 1), 409, "superseded",
            "online stale epoch");
        T.Equal(J.I(T.Error(fx.Online("fan.provider", "{\"online\":true}", 1)), "leaseEpoch"), 2L,
            "online superseded carries current epoch");
        T.Equal(fx.Online("fan.provider", "{\"online\":true}", 2).StatusCode, 200,
            "online current epoch accepted");
        T.ExpectError(fx.Online("ghost", "{\"online\":false}"), 404, "unknown_provider",
            "offline unknown provider");
    }

    private static void LeaseExpiryAndStatuses()
    {
        using var fx = new Fixture(leaseTtl: 10.0, start: 100.0);
        fx.Deploy("dep-fan", "fan.provider", 1, 0, new object[] { Vectors.SliderRow("fan") }, "Fan", 10);
        fx.Deploy("dep-both", "both.provider", 1, 0, new object[] { Vectors.SliderRow("both") }, "Both", 20);
        fx.Register("both.provider");
        fx.Register("extra.provider");

        IReadOnlyList<V4ProviderStatus> statuses = fx.Runtime.GetProviderStatuses();
        T.Equal(string.Join(",", statuses.Select(s => s.Id)), "both.provider,extra.provider,fan.provider",
            "statuses include registered and deployed providers sorted by id");
        V4ProviderStatus fan = statuses.Single(s => s.Id == "fan.provider");
        T.Equal(fan.Online, false, "status unregistered deployed offline");
        T.Equal(fan.Registered, false, "status unregistered deployed not registered");
        T.Equal(fan.LeaseEpoch, null, "status unregistered epoch null");
        T.Equal(fan.LeaseExpiresAt, null, "status unregistered expiry null");
        V4ProviderStatus both = statuses.Single(s => s.Id == "both.provider");
        T.Equal(both.Online, true, "status registered deployed online");
        T.Equal(both.Registered, true, "status registered deployed registered");
        T.Equal(both.LeaseEpoch, 1L, "status registered epoch");
        T.Equal(both.LeaseExpiresAt, 110.0, "status registered expiry");
        V4ProviderStatus extra = statuses.Single(s => s.Id == "extra.provider");
        T.Equal(extra.Registered, true, "status registered-only registered");
        T.Equal(extra.Online, true, "status registered-only online");

        // Offline registered provider still listed with epoch but null expiry.
        fx.SetNow(101.0);
        fx.Online("both.provider", "{\"online\":false}");
        V4ProviderStatus bothOffline = fx.Runtime.GetProviderStatuses().Single(s => s.Id == "both.provider");
        T.Equal(bothOffline.Online, false, "status offline online false");
        T.Equal(bothOffline.Registered, true, "status offline still registered");
        T.Equal(bothOffline.LeaseEpoch, 1L, "status offline epoch retained");
        T.Equal(bothOffline.LeaseExpiresAt, null, "status offline expiry null");

        // Lazy expiry is applied by the status query itself and bumps seq.
        long seqBefore = fx.Runtime.SnapshotSeq;
        fx.SetNow(111.0);
        V4ProviderStatus extraExpired = fx.Runtime.GetProviderStatuses().Single(s => s.Id == "extra.provider");
        T.Equal(extraExpired.Online, false, "status query expires lapsed lease");
        T.Equal(extraExpired.LeaseEpoch, 1L, "expired status keeps epoch");
        T.Equal(extraExpired.LeaseExpiresAt, null, "expired status expiry null");
        T.Equal(fx.Runtime.SnapshotSeq, seqBefore + 1, "status lazy expiry bumps seq");

        // Retiring a deployment removes an unregistered deployed provider from statuses,
        // but a registered provider remains listed.
        fx.Manager.Retire("dep-fan", new RetireRequest { BaseRevision = 1 });
        fx.Manager.Retire("dep-both", new RetireRequest { BaseRevision = 1 });
        IReadOnlyList<V4ProviderStatus> afterRetire = fx.Runtime.GetProviderStatuses();
        T.Equal(string.Join(",", afterRetire.Select(s => s.Id)), "both.provider,extra.provider",
            "retired unregistered provider leaves status projection");
        T.Equal(afterRetire.Single(s => s.Id == "both.provider").Registered, true,
            "retired provider registration remains");

        // Tick boundary: exactly at expiry the lease is still alive; just after it lapses.
        using var fx2 = new Fixture(leaseTtl: 10.0, start: 100.0);
        fx2.Deploy("dep", "fan.provider", 1, 0, new object[] { Vectors.SliderRow("fan") });
        fx2.Register("fan.provider");
        fx2.Tick(110.0);
        T.Equal(J.B(Fixture.ProviderIn(fx2.Snap(), "fan.provider"), "online"), true,
            "lease alive at exact expiry boundary");
        long seq = fx2.Runtime.SnapshotSeq;
        fx2.Tick(110.001);
        T.Equal(J.B(Fixture.ProviderIn(fx2.Snap(), "fan.provider"), "online"), false,
            "lease expired past boundary by tick");
        T.Equal(fx2.Runtime.SnapshotSeq, seq + 1, "tick expiry bumps seq once");
        fx2.Tick(120.0);
        T.Equal(fx2.Runtime.SnapshotSeq, seq + 1, "subsequent tick with nothing to expire keeps seq");
    }
}
