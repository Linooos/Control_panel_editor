using System.Text;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Legacy;

namespace HubLegacyTests;

internal static class HttpTests
{
    public static void Run()
    {
        GateAndProviderErrors();
        HealthAndCatalog();
        AppAndDebugSnapshots();
        AppSnapshotTruncation();
        CatalogUnavailable();
    }

    private static void GateAndProviderErrors()
    {
        Check.Section("http: legacy publish gate & provider request errors");
        using (var env = new Env(enabled: false))
        {
            Check.False(env.Runtime.ProviderPublishEnabled, "runtime provider publish disabled");
            byte[] garbage = Encoding.UTF8.GetBytes("{not json");
            var headers = new Dictionary<string, string> { ["X-WCB-Instance"] = "procA" };
            (string method, string action, string? query, byte[]? body)[] calls =
            {
                ("POST", "publish", null, garbage),
                ("POST", "state", null, garbage),
                ("POST", "heartbeat", null, null),
                ("POST", "retire", null, null),
                ("GET", "events", "wait=0", null),
                ("PUT", "publish", null, null),
            };
            int i = 0;
            foreach ((string method, string action, string? query, byte[]? body) in calls)
            {
                HubHttpResponse raw = env.Runtime.HandleProviderRequest(method, "local.x", action, query, headers, body);
                Resp r = Resp.From(raw);
                Check.RespErr(r, 403, "legacy_provider_publish_forbidden", "gate off " + method + " " + action);
                Check.Eq(r.Header("Content-Type"), "application/json; charset=utf-8", "gate content-type " + i);
                Check.Eq(r.Header("Cache-Control"), "no-store", "gate cache-control " + i);
                Check.Eq(r.Header("X-Content-Type-Options"), "nosniff", "gate nosniff " + i);
                i++;
            }
            LObject debug = env.Debug().Body;
            Check.Eq(J.AsArr(debug["providers"], "providers").Count, 0, "gate off no providers created");
            Check.Eq(J.L(debug["snapshotSeq"]!), 0L, "gate off seq unchanged");
            // No request body parsing happened: even the empty-object malformed content type is gated first.
            Resp stillGate = Resp.From(env.Runtime.HandleProviderRequest("POST", "local.x", "publish", null, new Dictionary<string, string>(), null));
            Check.RespErr(stillGate, 403, "legacy_provider_publish_forbidden", "gate off before headers/body");
        }

        using (var env = new Env(enabled: true))
        {
            Check.True(env.Runtime.ProviderPublishEnabled, "runtime provider publish enabled");
            LObject body = Fx.Manifest(new LArray().Add(Fx.FixedRow("fan")));
            Resp noInst = env.Request("POST", "local.x", "publish", body, instance: null);
            Check.RespErr(noInst, 422, "invalid_instance", "missing instance header");
            Resp badInst = env.Publish("local.x", body, "bad instance!");
            Check.RespErr(badInst, 422, "invalid_instance", "bad instance header");
            Resp badEpoch = env.Request("POST", "local.x", "publish", body, "procA", null, extraHeaders: new Dictionary<string, string> { ["X-WCB-Epoch"] = "abc" });
            Check.RespErr(badEpoch, 422, "invalid_epoch", "non-numeric epoch");
            Resp negEpoch = env.Request("POST", "local.x", "publish", body, "procA", null, extraHeaders: new Dictionary<string, string> { ["X-WCB-Epoch"] = "-1" });
            Check.RespErr(negEpoch, 422, "invalid_epoch", "negative epoch");
            Resp ctype = env.Request("POST", "local.x", "publish", body, "procA", null, contentType: "text/plain");
            Check.RespErr(ctype, 415, "unsupported_media_type", "wrong content type");
            Resp badJson = env.Request("POST", "local.x", "publish", null, "procA", null, rawText: "{not-json", contentType: "application/json");
            Check.RespErr(badJson, 400, "invalid_json", "invalid json body");
            Resp nanJson = env.Request("POST", "local.x", "publish", null, "procA", null, rawText: "{\"rows\":NaN}", contentType: "application/json");
            Check.RespErr(nanJson, 400, "invalid_json", "NaN body rejected as invalid_json");
            Resp emptyBody = env.Request("POST", "local.x", "publish", null, "procA", null, rawBody: Array.Empty<byte>(), contentType: "application/json");
            Check.RespErr(emptyBody, 400, "invalid_json", "empty body invalid_json");
            Resp missingBody = env.Request("POST", "local.x", "publish", null, "procA", null, rawBody: null, contentType: "application/json");
            Check.RespErr(missingBody, 400, "invalid_json", "missing raw body invalid_json");
            Resp nonObject = env.Request("POST", "local.x", "publish", new LArray().Add(1L).Add(2L), "procA", null);
            Check.RespErr(nonObject, 422, "invalid_manifest", "non-object manifest");
            Resp missingRows = env.Publish("local.x", new LObject().Add("title", "X"));
            Check.RespErr(missingRows, 422, "missing_field", "publish missing rows");
            Resp getPublish = env.Request("GET", "local.x", "publish", null, null, null, contentType: null);
            Check.RespErr(getPublish, 405, "method_not_allowed", "GET publish");
            Check.Eq(getPublish.Header("Allow"), "POST", "GET publish Allow");
            Resp getState = env.Request("GET", "local.x", "state", null, null, null, contentType: null);
            Check.RespErr(getState, 405, "method_not_allowed", "GET state");
            Check.Eq(getState.Header("Allow"), "POST", "GET state Allow");
            Resp getHeartbeat = env.Request("GET", "local.x", "heartbeat", null, null, null, contentType: null);
            Check.RespErr(getHeartbeat, 405, "method_not_allowed", "GET heartbeat");
            Resp getRetire = env.Request("GET", "local.x", "retire", null, null, null, contentType: null);
            Check.RespErr(getRetire, 405, "method_not_allowed", "GET retire");
            Resp big = env.Request("POST", "local.x", "publish", null, "procA", null, rawBody: new byte[262145], contentType: "application/json");
            Check.RespErr(big, 413, "payload_too_large", "oversize legacy body");
            Resp unknownAction = Resp.From(env.Runtime.HandleProviderRequest("POST", "local.x", "bogus", "", new Dictionary<string, string>(), null));
            Check.RespErr(unknownAction, 404, "not_found", "unknown action direct");
            Resp badPid = Resp.From(env.Runtime.HandleProviderRequest("POST", "x", "publish", "", new Dictionary<string, string>(), null));
            Check.RespErr(badPid, 404, "not_found", "invalid provider id direct");
            Check.Eq(J.AsArr(env.Debug().Body["providers"], "providers").Count, 0, "provider errors created nothing");
            Check.Eq(env.Runtime.SnapshotSeq, 0L, "provider errors seq 0");
        }
    }

    private static void HealthAndCatalog()
    {
        Check.Section("http: health/catalog/default path");
        using (var env = new Env())
        {
            Resp h = env.Health();
            Check.RespOk(h, 200, "health 200");
            Check.Keys(h.Body, ["ok", "name", "api", "catalogAvailable", "schemaVersion", "catalogVersion", "catalogHash"], "health keys");
            Check.Eq(J.B(h.Body["ok"]!), true, "health ok");
            Check.Eq(J.S(h.Body["name"]!), "wincontrolbar-deck", "health name");
            Check.Eq(J.L(h.Body["api"]!), 2L, "health api");
            Check.Eq(J.B(h.Body["catalogAvailable"]!), true, "health catalogAvailable");
            Check.Eq(J.L(h.Body["schemaVersion"]!), 2L, "health schemaVersion");
            Check.Eq(J.S(h.Body["catalogVersion"]!), "2026.12.26.2", "health catalogVersion");
            Check.Eq(J.S(h.Body["catalogHash"]!), env.CatalogHash, "health catalogHash");
            Check.Eq(h.Header("Content-Type"), "application/json; charset=utf-8", "health content-type");
            Check.Eq(h.Header("Cache-Control"), "no-store", "health cache-control");
            Check.Eq(h.Header("X-Content-Type-Options"), "nosniff", "health nosniff");
            Check.NotContains(h.Full, env.HubId, "health no hubInstanceId");

            Resp cat = env.Catalog();
            Check.RespOk(cat, 200, "catalog 200");
            Check.JsonEq(cat.Body, LegacyCatalogLoader.LoadBytes(env.CatalogBytes).ToDocument(), "catalog document equals normalized snapshot");
            Check.Eq(J.S(cat.Body["catalogHash"]!), env.CatalogHash, "catalog response hash");
            Check.Eq(J.L(cat.Body["schemaVersion"]!), 2L, "catalog response schema");
            Check.Eq(env.Runtime.SchemaVersion, 2, "runtime SchemaVersion");
            Check.Eq(env.Runtime.CatalogVersion, "2026.12.26.2", "runtime CatalogVersion");
            Check.Eq(env.Runtime.CatalogHash, env.CatalogHash, "runtime CatalogHash");
        }

        string? oldProgramFiles = Environment.GetEnvironmentVariable("ProgramFiles");
        try
        {
            Environment.SetEnvironmentVariable("ProgramFiles", @"D:\PF");
            Check.Eq(
                LegacyCatalogLoader.DefaultCatalogPath(),
                Path.Combine(@"D:\PF", "WinControlBar", "renderer", "catalog.json"),
                "default catalog path uses ProgramFiles");
        }
        finally
        {
            Environment.SetEnvironmentVariable("ProgramFiles", oldProgramFiles);
        }

        using (var missingDefault = new Env(writeCatalog: false))
        {
            Check.False(missingDefault.Runtime.CatalogAvailable, "missing file in temp dir unavailable");
            Check.Eq(J.S(J.AsObj(missingDefault.Health().Body["catalogError"], "e")["code"]!), "catalog_missing", "missing file in temp dir code");
        }
        using (var env = new Env(catalogRaw: Encoding.ASCII.GetBytes("{\"schemaVersion\":2,"), ttl: 1.0))
        {
            Check.False(env.Runtime.CatalogAvailable, "invalid catalog unavailable");
            Resp h = env.Health();
            Check.RespOk(h, 200, "invalid catalog health 200");
            Check.Eq(J.B(h.Body["ok"]!), true, "invalid catalog health ok");
            Check.Eq(J.L(h.Body["api"]!), 2L, "invalid catalog health api");
            Check.Eq(J.B(h.Body["catalogAvailable"]!), false, "invalid catalog health available false");
            Check.True(J.IsNull(h.Body["schemaVersion"]), "invalid catalog schemaVersion null");
            Check.True(J.IsNull(h.Body["catalogVersion"]), "invalid catalog catalogVersion null");
            Check.True(J.IsNull(h.Body["catalogHash"]), "invalid catalog catalogHash null");
            LObject ce = J.AsObj(h.Body["catalogError"], "catalogError");
            Check.Eq(J.S(ce["code"]!), "catalog_invalid_json", "catalogError code");
            Check.Eq(J.S(ce["path"]!), "$", "catalogError path");
            Check.Eq(ce.Count, 4, "catalogError fields code/path/message/line");
            Check.True(J.L(ce["line"]!) >= 1, "catalogError line number");
            Check.RespErr(env.Catalog(), 503, "catalog_unavailable", "catalog unavailable 503");
            Resp pub = env.Publish("local.x", Fx.Manifest(new LArray().Add(Fx.FixedRow("fan"))), "procA", null);
            Check.RespErr(pub, 503, "catalog_unavailable", "publish unavailable 503");
            Resp st = env.State("local.x", env.StateBody(1, 1, null, J.O(("power", J.O(("active", true))))), "procA", 1);
            Check.RespErr(st, 503, "catalog_unavailable", "state unavailable 503");
            Resp hb = env.Heartbeat("local.x", "procA", 1);
            Check.RespErr(hb, 404, "provider_not_found", "heartbeat without provider 404 even catalog invalid");
            // File repair at runtime does not reload the catalog.
            File.WriteAllBytes(env.CatalogPath, Fx.CatalogBytes());
            Resp h2 = env.Health();
            Check.Eq(J.B(h2.Body["catalogAvailable"]!), false, "catalog not reloaded after repair");
            Check.Eq(J.S(J.AsObj(h2.Body["catalogError"], "e")["code"]!), "catalog_invalid_json", "catalog error remains after repair");
            Resp pub2 = env.Publish("local.x", Fx.Manifest(new LArray()), "procA", null);
            Check.RespErr(pub2, 503, "catalog_unavailable", "still unavailable after repair");
        }

        using (var absent = new Env(writeCatalog: false, catalogPathOverride: Path.Combine(Path.GetTempPath(), "wcb2-absent-" + Guid.NewGuid().ToString("N") + ".json")))
        {
            Check.False(absent.Runtime.CatalogAvailable, "absent catalog unavailable");
            LObject ce = J.AsObj(absent.Health().Body["catalogError"], "catalogError");
            Check.Eq(J.S(ce["code"]!), "catalog_missing", "absent catalog code");
            Check.True(J.IsNull(absent.Health().Body["catalogHash"]), "absent catalog hash null");
        }
    }

    private static void AppAndDebugSnapshots()
    {
        Check.Section("http: app/debug snapshot shapes & whitelist");
        using var env = new Env();
        Resp app0 = env.App();
        Check.RespOk(app0, 200, "empty app snapshot 200");
        Check.Keys(app0.Body, ["schemaVersion", "seq", "capturedAt", "hookConnected", "catalog", "leaseTtlSec", "providers", "rows", "tiles", "truncated"], "app snapshot keys");
        Check.Eq(J.L(app0.Body["schemaVersion"]!), 1L, "app schemaVersion 1");
        Check.Eq(J.L(app0.Body["seq"]!), 0L, "app seq 0");
        string captured = J.S(app0.Body["capturedAt"]!);
        Check.True(captured.EndsWith('Z'), "capturedAt UTC Z");
        Check.True(DateTimeOffset.TryParse(captured, out _), "capturedAt parseable");
        Check.Eq(J.B(app0.Body["hookConnected"]!), false, "app hookConnected false");
        Check.JsonEq(J.AsObj(app0.Body["catalog"], "catalog"), new LObject().Add("available", true).Add("version", "2026.12.26.2").Add("hash", env.CatalogHash), "app catalog summary");
        Check.Eq(J.D(app0.Body["leaseTtlSec"]!), 30.0, "app leaseTtlSec");
        Check.Eq(J.AsArr(app0.Body["providers"], "providers").Count, 0, "app providers empty");
        Check.Eq(J.AsArr(app0.Body["rows"], "rows").Count, 0, "app rows empty");
        Check.Eq(J.AsArr(app0.Body["tiles"], "tiles").Count, 0, "app tiles empty");
        Check.Eq(J.B(app0.Body["truncated"]!), false, "app truncated false");
        Check.NotContains(app0.Full, "hubInstanceId", "app no hubInstanceId");
        Check.NotContains(app0.Full, env.HubId, "app no hub instance value");
        Check.NotContains(app0.Full, "token", "app no token");

        const string secretInstance = "procSeCrEt-InStAnCe";
        Check.RespOk(env.Publish("local.fan", Fx.DemoManifest(), secretInstance, null), 201, "app demo publish");
        bool hook = true;
        env.Runtime.HookConnectedProvider = () => hook;
        Resp app1 = env.App();
        Check.RespOk(app1, 200, "app populated 200");
        Check.Eq(J.L(app1.Body["seq"]!), 1L, "app seq 1");
        Check.Eq(J.B(app1.Body["hookConnected"]!), true, "app hookConnected true via callback");
        Check.JsonEq(J.AsObj(J.AsArr(app1.Body["providers"], "providers")[0], "provider"), new LObject().Add("provider", "local.fan").Add("title", "Demo").Add("online", true), "app provider summary");
        Check.Eq(J.AsArr(app1.Body["rows"], "rows").Count, 4, "app rows 4");
        Check.Eq(J.AsArr(app1.Body["tiles"], "tiles").Count, 3, "app tiles 3");
        string appText = app1.Full;
        foreach (string forbidden in new[] { secretInstance, "instance", "lastHeartbeat", "eventEpoch", "pendingSlider", "totalRejectedEvents", "hubInstanceId" })
            Check.NotContains(appText, forbidden, "app whitelist forbids " + forbidden);

        // Mark offline via sweep; projection reports online=false everywhere and no reason field.
        env.Clock.Advance(TimeSpan.FromSeconds(env.Ttl + 1.0));
        env.Runtime.Tick(env.Clock.UtcNow);
        Resp app2 = env.App();
        Check.Eq(J.B(J.AsObj(J.AsArr(app2.Body["providers"], "providers")[0], "p")["online"]!), false, "app provider offline");
        Check.True(J.AsArr(app2.Body["rows"], "rows").Items.All(x => J.B(J.AsObj(x, "r")["online"]!) == false), "app rows offline");
        Check.True(J.AsArr(app2.Body["tiles"], "tiles").Items.All(x => J.B(J.AsObj(x, "t")["online"]!) == false), "app tiles offline");
        Check.NotContains(app2.Full, "reason", "app no offline reason field");

        hook = false;
        Resp dbg = env.Debug();
        Check.Keys(dbg.Body, ["snapshot", "providers", "snapshotSeq", "eventSeq", "totalRejectedEvents", "ttl", "hookConnected", "catalogAvailable"], "debug keys");
        Check.Eq(J.B(dbg.Body["hookConnected"]!), false, "debug hookConnected false");
        Check.Eq(J.B(dbg.Body["catalogAvailable"]!), true, "debug catalogAvailable true");
        Check.Eq(J.D(dbg.Body["ttl"]!), 30.0, "debug ttl");
        Check.Eq(J.L(dbg.Body["snapshotSeq"]!), 2L, "debug snapshotSeq after sweep");
        Check.Eq(J.L(dbg.Body["eventSeq"]!), 0L, "debug eventSeq");
        Check.Eq(J.L(dbg.Body["totalRejectedEvents"]!), 0L, "debug totalRejectedEvents");
        LObject dp = J.AsObj(J.AsArr(dbg.Body["providers"], "providers")[0], "p");
        Check.Keys(
            dp,
            ["id", "title", "order", "online", "instance", "leaseEpoch", "layoutRevision", "stateRev", "eventEpoch", "pendingEvents", "pendingSlider", "pendingDiscrete", "dropped", "rejectedEvents", "sliderSlots", "discreteSlots", "rows", "tiles"],
            "debug provider keys");
        Check.Eq(J.S(dp["id"]!), "local.fan", "debug provider id");
        Check.Eq(J.B(dp["online"]!), false, "debug provider offline after sweep");
        Check.Eq(J.S(dp["instance"]!), secretInstance, "debug provider instance");
        Check.Eq(J.L(dp["leaseEpoch"]!), 1L, "debug provider epoch");
        Check.Eq(J.L(dp["layoutRevision"]!), 1L, "debug provider layout");
        Check.Eq(J.L(dp["stateRev"]!), 0L, "debug provider stateRev");
        Check.Eq(J.L(dp["eventEpoch"]!), 2L, "debug provider eventEpoch after sweep");
        Check.Eq(J.L(dp["pendingEvents"]!), 0L, "debug pendingEvents");
        Check.Eq(J.L(dp["pendingSlider"]!), 0L, "debug pendingSlider");
        Check.Eq(J.L(dp["pendingDiscrete"]!), 0L, "debug pendingDiscrete");
        Check.Eq(J.L(dp["dropped"]!), 0L, "debug dropped");
        Check.Eq(J.L(dp["rejectedEvents"]!), 0L, "debug rejectedEvents");
        Check.Eq(J.L(dp["sliderSlots"]!), 3L, "debug sliderSlots 3");
        Check.Eq(J.L(dp["discreteSlots"]!), 7L, "debug discreteSlots 7");
        Check.ArrStr(J.AsArr(dp["rows"], "rows"), ["fan", "pump", "ctl", "readout"], "debug rows ids order");
        Check.ArrStr(J.AsArr(dp["tiles"], "tiles"), ["mode", "power", "sync"], "debug tiles ids sorted");
        LObject snap = J.AsObj(dbg.Body["snapshot"], "snapshot");
        Check.Keys(snap, ["proto", "schemaVersion", "catalogVersion", "catalogHash", "hubInstanceId", "seq", "connected", "rows", "tiles"], "debug snapshot keys");
        Check.Eq(J.S(snap["hubInstanceId"]!), env.HubId, "debug snapshot hubInstanceId");
        Check.Eq(J.L(snap["seq"]!), 2L, "debug snapshot seq after sweep");
    }

    private static void AppSnapshotTruncation()
    {
        Check.Section("http: app snapshot deterministic truncation (internal projection)");
        using var env = new Env();
        Check.RespOk(env.Publish("local.fan", Fx.Manifest(new LArray().Add(Fx.FixedRow("fan")), new LArray().Add(Fx.Tile("sync", "action")), "Fan"), "procA", null), 201, "truncation publish");
        LObject snapshot = (LObject)env.DebugSnapshot().DeepClone();
        LObject templateRow = J.AsObj(J.AsArr(snapshot["rows"], "rows")[0], "row");
        var bigRows = new LArray();
        for (int i = 0; i < 40; i++)
        {
            LObject row = (LObject)templateRow.DeepClone();
            row.Add("id", $"row-{i:D2}");
            LObject firstItem = J.AsObj(J.AsArr(row["items"], "items")[0], "item");
            J.AsObj(firstItem["props"], "props").Add("detail", new string('x', 8000));
            bigRows.Add(row);
        }
        snapshot.Add("rows", bigRows);
        var summaries = new List<(string Id, string Title, bool Online)> { ("local.fan", "Fan", true) };
        (bool ok, LObject obj) = LegacyRuntime.BuildAppSnapshotProjection(
            snapshot,
            7,
            env.Clock.UtcNow,
            false,
            true,
            env.Runtime.CatalogVersion,
            env.Runtime.CatalogHash,
            env.Ttl,
            summaries,
            262144);
        Check.True(ok, "projection under cap after truncation");
        Check.Eq(J.B(obj["truncated"]!), true, "projection truncated true");
        LArray rows = J.AsArr(obj["rows"], "rows");
        Check.True(rows.Count > 0 && rows.Count < 40, "projection dropped some trailing rows");
        string[] ids = rows.Items.Select(x => J.S(J.AsObj(x, "r")["id"]!)).ToArray();
        string[] expectedPrefix = Enumerable.Range(0, rows.Count).Select(i => $"row-{i:D2}").ToArray();
        Check.Eq(string.Join(",", ids), string.Join(",", expectedPrefix), "projection preserves leading row order");
        Check.True(obj.ToUtf8Bytes().Length <= 262144, "projection encoded <= cap");
        Check.JsonEq(J.AsObj(J.AsArr(obj["providers"], "providers")[0], "p"), new LObject().Add("provider", "local.fan").Add("title", "Fan").Add("online", true), "projection provider intact");
        Check.Eq(bigRows.Count, 40, "projection does not mutate input snapshot rows");
        Check.Eq(J.AsArr(snapshot["rows"], "rows").Count, 40, "input snapshot still 40 rows");

        (bool smallOk, _) = LegacyRuntime.BuildAppSnapshotProjection(
            snapshot,
            7,
            env.Clock.UtcNow,
            false,
            true,
            env.Runtime.CatalogVersion,
            env.Runtime.CatalogHash,
            env.Ttl,
            summaries,
            100);
        Check.False(smallOk, "projection impossible under tiny cap fails closed");
    }

    private static void CatalogUnavailable()
    {
        Check.Section("http: catalog unavailable projections");
        using var env = new Env(catalogRaw: Encoding.ASCII.GetBytes("{\"schemaVersion\":2,"), ttl: 30.0, enabled: true);
        Resp app = env.App();
        Check.RespOk(app, 200, "unavailable catalog app 200");
        Check.JsonEq(J.AsObj(app.Body["catalog"], "catalog"), new LObject().Add("available", false).Add("version", LNull.Instance).Add("hash", LNull.Instance), "app catalog unavailable fields");
        Check.Eq(J.AsArr(app.Body["providers"], "providers").Count, 0, "app providers empty unavailable");
        Resp dbg = env.Debug();
        Check.Eq(J.B(dbg.Body["catalogAvailable"]!), false, "debug catalogAvailable false");
        LObject snap = J.AsObj(dbg.Body["snapshot"], "snapshot");
        Check.True(J.IsNull(snap["catalogVersion"]), "debug snapshot catalogVersion null");
        Check.True(J.IsNull(snap["catalogHash"]), "debug snapshot catalogHash null");
        Check.Eq(J.L(snap["proto"]!), 2L, "debug snapshot proto 2");
        Check.Eq(J.L(snap["schemaVersion"]!), 2L, "debug snapshot schemaVersion 2");
        Check.Eq(J.AsArr(snap["rows"], "rows").Count, 0, "debug snapshot rows empty");
        Check.Eq(J.AsArr(snap["tiles"], "tiles").Count, 0, "debug snapshot tiles empty");
        Check.True(env.Runtime.SchemaVersion is null, "runtime SchemaVersion null");
        Check.True(env.Runtime.CatalogVersion is null, "runtime CatalogVersion null");
        Check.True(env.Runtime.CatalogHash is null, "runtime CatalogHash null");
    }
}
