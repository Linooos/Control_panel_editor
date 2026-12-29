using WinControlBar.Hub.Core.Legacy;

namespace HubLegacyTests;

internal static class StateTests
{
    private static Resp Patch(Env env, long rev, LObject? rows = null, LObject? tiles = null, long layout = 1, string instance = "procA", long? epoch = 1, string pid = "local.demo") =>
        env.State(pid, env.StateBody(rev, layout, rows, tiles), instance, epoch);

    public static void Run()
    {
        StatePatchAndIdempotence();
        StateRejectionsAndAtomicity();
        StateClampAndRepublish();
        LeaseFencingTakeoverAndRetire();
        SweepPendingAndLongPoll();
        RateLimit();
        Quotas();
    }

    private static void StatePatchAndIdempotence()
    {
        Check.Section("state: patch fields/idempotence/fencing");
        using var env = new Env();
        Resp pub = env.Publish("local.demo", Fx.DemoManifest(), "procA", null);
        Check.RespOk(pub, 201, "publish demo");
        Check.Eq(J.L(pub.Body["leaseEpoch"]!), 1L, "demo epoch");
        Check.Eq(J.L(pub.Body["layoutRevision"]!), 1L, "demo layout");
        Check.Eq(J.L(pub.Body["stateRev"]!), 0L, "demo stateRev");
        Check.Eq(env.Runtime.SnapshotSeq, 1L, "demo snapshotSeq");

        Resp r1 = Patch(
            env,
            1,
            J.O(
                ("fan", J.O(("main", J.O(("value", 57.56))))),
                ("ctl", J.O(("boost", J.O(("enabled", false))))),
                ("readout", J.O(("status", J.O(("text", "running")))))));
        Check.RespOk(r1, 200, "patch rev1");
        Check.JsonStrEq(
            r1.Body,
            "{\"ok\":true,\"stateRev\":1,\"layoutRev\":1,\"changed\":[\"rows.fan.main.value\",\"rows.ctl.boost.enabled\",\"rows.readout.status.text\"],\"snapshotSeq\":2}",
            "patch rev1 exact response");
        LObject snap = env.DebugSnapshot();
        Check.Eq(J.L(snap["seq"]!), 2L, "snapshot seq after patch1");
        LObject fanMain = Fx.SnapItem(snap, "fan", "main");
        Check.JsonEq(J.AsObj(fanMain["state"], "state"), new LObject().Add("value", 60).Add("enabled", true), "fan main state quantized");
        Check.Eq(J.L(J.AsObj(fanMain["props"], "props")["value"]!), 40L, "manifest prop value immutable");
        Check.Eq(J.S(J.AsObj(Fx.SnapItem(snap, "fan", "detail")["state"], "detail")["text"]!), "40%", "detail not auto derived");
        Check.Eq(J.B(J.AsObj(Fx.SnapItem(snap, "ctl", "boost")["state"], "boost")["enabled"]!), false, "boost state disabled");
        Check.Eq(J.B(J.AsObj(Fx.SnapItem(snap, "ctl", "reset")["state"], "reset")["enabled"]!), true, "reset stays enabled");
        Check.Eq(J.S(J.AsObj(Fx.SnapItem(snap, "readout", "status")["state"], "status")["text"]!), "running", "detail state running");
        Check.Eq(J.S(J.AsObj(Fx.SnapItem(snap, "readout", "status")["props"], "props")["text"]!), "idle", "detail props stays idle");
        Check.Eq(J.L(Fx.SnapItem(snap, "ctl", "level")["length"]!), 140L, "flex length retained");

        LObject rows2 = J.O(("ctl", J.O(("level", J.O(("value", 3))))));
        LObject tiles2 = J.O(("power", J.O(("active", true))), ("mode", J.O(("active", true))));
        Resp r2 = Patch(env, 2, rows2, tiles2);
        Check.RespOk(r2, 200, "patch rev2");
        Check.JsonStrEq(
            r2.Body,
            "{\"ok\":true,\"stateRev\":2,\"layoutRev\":1,\"changed\":[\"rows.ctl.level.value\",\"tiles.power.active\",\"tiles.mode.active\"],\"snapshotSeq\":3}",
            "patch rev2 exact response");
        snap = env.DebugSnapshot();
        Check.Eq(J.L(J.AsObj(Fx.SnapItem(snap, "ctl", "level")["state"], "s")["value"]!), 3L, "level state 3");
        Check.Eq(J.B(Fx.SnapTile(snap, "power")["active"]!), true, "power active true");
        Check.Eq(J.B(Fx.SnapTile(snap, "mode")["active"]!), true, "mode active true");
        Check.False(Fx.SnapTile(snap, "sync").ContainsKey("active"), "sync no active");

        Resp replay = Patch(env, 2, rows2, tiles2);
        Check.RespOk(replay, 200, "replay exact stateRev");
        Check.JsonEq(replay.Body, r2.Body, "replay cached response");
        Check.Eq(env.Runtime.SnapshotSeq, 3L, "replay does not bump seq");

        Check.RespErr(Patch(env, 2, J.O(("ctl", J.O(("level", J.O(("value", 4))))))), 409, "revision_conflict", "same rev different content");
        Resp conflict = Patch(env, 2, J.O(("ctl", J.O(("level", J.O(("value", 4)))))));
        Check.Eq(J.L(conflict.Error["currentStateRev"]!), 2L, "conflict currentStateRev");
        Check.Eq(J.L(conflict.Error["currentLayoutRevision"]!), 1L, "conflict currentLayoutRevision");
        Resp stale = Patch(env, 1, J.O(("ctl", J.O(("level", J.O(("value", 4)))))));
        Check.RespErr(stale, 409, "stale_revision", "older revision stale");
        Check.Eq(J.L(stale.Error["currentStateRev"]!), 2L, "stale currentStateRev");
        Resp staleLayout = Patch(env, 3, J.O(("ctl", J.O(("level", J.O(("value", 4)))))), layout: 99);
        Check.RespErr(staleLayout, 409, "stale_layout", "wrong layout");
        Check.Eq(J.L(staleLayout.Error["currentLayoutRevision"]!), 1L, "stale_layout currentLayoutRevision");
        Check.Eq(env.Runtime.SnapshotSeq, 3L, "errors do not bump seq");
        Check.Eq(J.L(J.AsObj(Fx.SnapItem(env.DebugSnapshot(), "ctl", "level")["state"], "s")["value"]!), 3L, "errors do not change state");

        Resp rSame = Patch(env, 3, J.O(("ctl", J.O(("level", J.O(("value", 3)))))), J.O(("power", J.O(("active", true)))));
        Check.RespOk(rSame, 200, "new rev no changes");
        Check.Eq(J.L(rSame.Body["stateRev"]!), 3L, "same rev advanced");
        Check.Eq(J.AsArr(rSame.Body["changed"], "changed").Count, 0, "same rev changed empty");
        Check.Eq(J.L(rSame.Body["snapshotSeq"]!), 4L, "same rev bumps seq");
        Check.JsonEq(Patch(env, 3, J.O(("ctl", J.O(("level", J.O(("value", 3)))))), J.O(("power", J.O(("active", true))))).Body, rSame.Body, "same rev replay cached");
        Check.RespErr(Patch(env, 3, tiles: J.O(("power", J.O(("active", false))))), 409, "revision_conflict", "same rev different tile");
        Check.RespErr(Patch(env, 2, tiles: J.O(("power", J.O(("active", false))))), 409, "stale_revision", "older rev after 3");

        Resp rSkip = Patch(env, 10, tiles: J.O(("mode", J.O(("active", false)))));
        Check.RespOk(rSkip, 200, "skip stateRev allowed");
        Check.Eq(J.L(rSkip.Body["stateRev"]!), 10L, "skip rev value");
        Check.ArrStr(J.AsArr(rSkip.Body["changed"], "changed"), ["tiles.mode.active"], "skip rev changed");
        Check.RespErr(Patch(env, 9, tiles: J.O(("mode", J.O(("active", true))))), 409, "stale_revision", "rev between 3 and 10 stale");
    }

    private static void StateRejectionsAndAtomicity()
    {
        Check.Section("state: invalid patches/body schema atomicity");
        using var env = new Env();
        Check.RespOk(env.Publish("local.demo", Fx.DemoManifest(), "procA", null), 201, "demo publish");
        Check.RespOk(Patch(env, 1, J.O(("fan", J.O(("main", J.O(("value", 60))))), ("ctl", J.O(("boost", J.O(("enabled", false))))))), 200, "rev1");
        Check.RespOk(Patch(env, 2, J.O(("readout", J.O(("status", J.O(("text", "running")))))), J.O(("power", J.O(("active", true))))), 200, "rev2");
        Check.RespOk(Patch(env, 3, tiles: J.O(("mode", J.O(("active", true))))), 200, "rev3");
        LObject before = env.DebugSnapshot();
        long beforeSeq = env.Runtime.SnapshotSeq;
        long rev = 20;

        void Bad(long status, string code, string name, LObject? rows = null, LObject? tiles = null)
        {
            Resp r = Patch(env, rev++, rows, tiles);
            Check.RespErr(r, (int)status, code, name);
            Check.JsonEq(env.DebugSnapshot(), before, name + " snapshot unchanged");
            Check.Eq(env.Runtime.SnapshotSeq, beforeSeq, name + " seq unchanged");
        }

        foreach (string field in new[] { "glyph", "label", "min", "max", "step", "unit", "length", "template", "visible", "detail", "type", "kind", "text", "active", "order", "primitive" })
            Bad(422, "unknown_patch_field", "slider unknown patch field " + field, rows: J.O(("fan", J.O(("main", J.O((field, 1)))))));
        foreach (LJson val in new LJson[] { "fast", true, false, LNull.Instance, J.A(), J.O(), J.A(1L) })
        {
            Bad(422, "invalid_number", "slider bad value", rows: J.O(("fan", J.O(("main", J.O(("value", val)))))));
        }
        foreach (LJson val in new LJson[] { "no", 1L, 0L, LNull.Instance, J.A(), J.O() })
            Bad(422, "invalid_bool", "slider bad enabled", rows: J.O(("fan", J.O(("main", J.O(("enabled", val)))))));
        foreach (string field in new[] { "value", "enabled", "glyph", "label", "visible", "length", "kind", "active" })
            Bad(422, "unknown_patch_field", "detail unknown field " + field, rows: J.O(("readout", J.O(("status", J.O((field, 1)))))));
        foreach (LJson val in new LJson[] { new string('x', 65), "bad\u0000text", "\u202eabc", 5L, true, LNull.Instance })
            Bad(422, "invalid_text", "detail bad text", rows: J.O(("readout", J.O(("status", J.O(("text", val)))))));
        foreach (LJson val in new LJson[] { 1L, 0L, "false", LNull.Instance, J.A() })
            Bad(422, "invalid_bool", "button bad enabled", rows: J.O(("ctl", J.O(("boost", J.O(("enabled", val)))))));
        foreach (string field in new[] { "glyph", "label", "value", "active", "text", "visible", "length", "kind" })
            Bad(422, "unknown_patch_field", "button unknown field " + field, rows: J.O(("ctl", J.O(("boost", J.O((field, 1)))))));
        foreach (string field in new[] { "glyph", "value", "enabled", "text", "label", "visible" })
            Bad(422, "unknown_patch_field", "icon no patchable field " + field, rows: J.O(("fan", J.O(("lead", J.O((field, 1)))))));
        foreach (LJson val in new LJson[] { "yes", 1L, 0L, LNull.Instance, J.A(), J.O() })
        {
            Bad(422, "invalid_bool", "toggle bad active", tiles: J.O(("power", J.O(("active", val)))));
            Bad(422, "invalid_bool", "split bad active", tiles: J.O(("mode", J.O(("active", val)))));
        }
        foreach (LJson val in new LJson[] { true, false, LNull.Instance, 1L })
            Bad(422, "unknown_patch_field", "action tile active forbidden", tiles: J.O(("sync", J.O(("active", val)))));
        foreach (string field in new[] { "enabled", "title", "glyph", "kind", "visible", "value" })
        {
            Bad(422, "unknown_patch_field", "toggle unknown tile field " + field, tiles: J.O(("power", J.O((field, 1)))));
            Bad(422, "unknown_patch_field", "split unknown tile field " + field, tiles: J.O(("mode", J.O((field, 1)))));
        }
        Bad(404, "row_not_found", "unknown row", rows: J.O(("ghost", J.O(("main", J.O(("value", 1)))))));
        Bad(404, "slot_not_found", "unknown slot", rows: J.O(("fan", J.O(("boost", J.O(("enabled", false)))))));
        Bad(404, "slot_not_found", "phantom slot", rows: J.O(("fan", J.O(("phantom", J.O(("text", "x")))))));
        Bad(404, "tile_not_found", "unknown tile", tiles: J.O(("ghost", J.O(("active", true)))));
        Bad(404, "tile_not_found", "row id as tile", tiles: J.O(("fan", J.O(("active", true)))));
        foreach (LJson patch in new LJson[] { J.O(), J.A(), "x" })
        {
            Bad(422, "invalid_patch", "bad row slotmap", rows: J.O(("fan", patch)));
            Bad(422, "invalid_patch", "bad slot fields", rows: J.O(("fan", J.O(("main", patch)))));
        }
        foreach (LJson patch in new LJson[] { J.O(), J.A(), "x" })
            Bad(422, "invalid_patch", "bad tile fields", tiles: J.O(("power", patch)));
        Bad(422, "invalid_patch", "empty row patch", rows: J.O(("fan", J.O())));
        Bad(422, "unknown_patch_field", "atomic valid then invalid", rows: J.O(("fan", J.O(("main", J.O(("value", 70))))), ("readout", J.O(("status", J.O(("visible", false)))))));
        Bad(422, "invalid_text", "atomic valid then bad text", rows: J.O(("fan", J.O(("main", J.O(("value", 70), ("enabled", false))), ("detail", J.O(("text", new string('x', 99))))))));
        Bad(422, "unknown_patch_field", "atomic valid then action tile", rows: J.O(("fan", J.O(("main", J.O(("value", 70)))))), tiles: J.O(("sync", J.O(("active", true)))));
        Bad(422, "unknown_patch_field", "atomic valid then tile title", rows: J.O(("fan", J.O(("main", J.O(("value", 70)))))), tiles: J.O(("power", J.O(("title", "Nope")))));
        Bad(404, "row_not_found", "atomic valid then ghost row", rows: J.O(("fan", J.O(("main", J.O(("value", 70))))), ("ghost", J.O(("main", J.O(("value", 1)))))));
        Bad(404, "tile_not_found", "atomic valid then ghost tile", rows: J.O(("fan", J.O(("main", J.O(("value", 70)))))), tiles: J.O(("ghost", J.O(("active", true)))));

        // Body-level closed schema.
        LObject goodRows = J.O(("fan", J.O(("main", J.O(("value", 70))))));
        (LJson body, int status, string code)[] bodies =
        {
            (J.O(), 422, "missing_field"),
            (J.O(("layoutRev", 1)), 422, "missing_field"),
            (J.O(("stateRev", 11)), 422, "missing_field"),
            (J.O(("layout_revision", 1), ("revision", 11L), ("updates", goodRows)), 422, "unknown_field"),
            (J.O(("layoutRev", 1), ("revision", 11L), ("rows", goodRows)), 422, "unknown_field"),
            (J.O(("layoutRev", 1), ("stateRev", 11), ("updates", goodRows)), 422, "unknown_field"),
            (J.O(("layoutRev", 1), ("stateRev", 11), ("tile_updates", J.O(("power", J.O(("active", false)))))), 422, "unknown_field"),
            (J.O(("layoutRev", 1), ("stateRev", 11), ("rows", goodRows), ("style", J.O())), 422, "unknown_field"),
            (J.O(("layoutRev", 0), ("stateRev", 11), ("tiles", J.O(("power", J.O(("active", false)))))), 422, "invalid_layout_rev"),
            (J.O(("layoutRev", -1), ("stateRev", 11), ("tiles", J.O(("power", J.O(("active", false)))))), 422, "invalid_layout_rev"),
            (J.O(("layoutRev", true), ("stateRev", 11), ("tiles", J.O(("power", J.O(("active", false)))))), 422, "invalid_layout_rev"),
            (J.O(("layoutRev", "1"), ("stateRev", 11), ("tiles", J.O(("power", J.O(("active", false)))))), 422, "invalid_layout_rev"),
            (J.O(("layoutRev", LNumber.FromRaw("1.0", false)), ("stateRev", 11), ("tiles", J.O(("power", J.O(("active", false)))))), 422, "invalid_layout_rev"),
            (J.O(("layoutRev", 1), ("stateRev", 0), ("tiles", J.O(("power", J.O(("active", false)))))), 422, "invalid_state_rev"),
            (J.O(("layoutRev", 1), ("stateRev", -3), ("tiles", J.O(("power", J.O(("active", false)))))), 422, "invalid_state_rev"),
            (J.O(("layoutRev", 1), ("stateRev", true), ("tiles", J.O(("power", J.O(("active", false)))))), 422, "invalid_state_rev"),
            (J.O(("layoutRev", 1), ("stateRev", "11"), ("tiles", J.O(("power", J.O(("active", false)))))), 422, "invalid_state_rev"),
            (J.O(("layoutRev", 1), ("stateRev", LNumber.FromRaw("11.0", false)), ("tiles", J.O(("power", J.O(("active", false)))))), 422, "invalid_state_rev"),
            (J.O(("layoutRev", 1), ("stateRev", 11)), 422, "invalid_patch"),
            (J.O(("layoutRev", 1), ("stateRev", 11), ("rows", J.O()), ("tiles", J.O())), 422, "invalid_patch"),
            (J.O(("layoutRev", 1), ("stateRev", 11), ("rows", J.A())), 422, "invalid_patch"),
            (J.O(("layoutRev", 1), ("stateRev", 11), ("tiles", "x")), 422, "invalid_patch"),
            (J.O(("layoutRev", 1), ("stateRev", 11), ("rows", LNull.Instance)), 422, "invalid_patch"),
            (J.A(), 422, "invalid_state"),
            ("x", 422, "invalid_state"),
            (LNull.Instance, 422, "invalid_state"),
            (LNumber.FromLong(5), 422, "invalid_state"),
        };
        int bi = 0;
        foreach ((LJson body, int status, string code) in bodies)
        {
            Resp r = env.State("local.demo", body, "procA", 1);
            Check.RespErr(r, status, code, $"state body case {bi}");
            Check.JsonEq(env.DebugSnapshot(), before, $"state body case {bi} unchanged");
            Check.Eq(env.Runtime.SnapshotSeq, beforeSeq, $"state body case {bi} seq unchanged");
            bi++;
        }
    }

    private static void StateClampAndRepublish()
    {
        Check.Section("state: clamping/quantization/republish reset");
        using var env = new Env();
        Check.RespOk(env.Publish("local.demo", Fx.DemoManifest(), "procA", null), 201, "publish demo");
        Resp r = Patch(
            env,
            1,
            J.O(("fan", J.O(("main", J.O(("value", 999), ("enabled", false))))), ("ctl", J.O(("level", J.O(("value", 8.9)))))),
            J.O(("power", J.O(("active", true))), ("mode", J.O(("active", true)))));
        Check.RespOk(r, 200, "clamp patch rev1");
        Check.ArrStr(J.AsArr(r.Body["changed"], "changed"), ["rows.fan.main.value", "rows.fan.main.enabled", "rows.ctl.level.value", "tiles.power.active", "tiles.mode.active"], "changed follows request order");

        Resp r2 = Patch(env, 2, J.O(("fan", J.O(("main", J.O(("value", -100), ("enabled", true))))), ("ctl", J.O(("level", J.O(("value", 8.9)))))));
        Check.RespOk(r2, 200, "clamp patch rev2");
        Check.JsonEq(J.AsObj(Fx.SnapItem(env.DebugSnapshot(), "fan", "main")["state"], "s"), new LObject().Add("value", 20).Add("enabled", true), "fan clamped to 20");
        Check.Eq(J.L(J.AsObj(Fx.SnapItem(env.DebugSnapshot(), "ctl", "level")["state"], "s")["value"]!), 9L, "level 8.9 -> 9");
        Resp r3 = Patch(env, 3, J.O(("fan", J.O(("main", J.O(("value", 57.5)))))));
        Check.RespOk(r3, 200, "half-up patch rev3");
        Check.Eq(J.L(J.AsObj(Fx.SnapItem(env.DebugSnapshot(), "fan", "main")["state"], "s")["value"]!), 60L, "57.5 -> 60");
        Resp r4 = Patch(env, 4, tiles: J.O(("power", J.O(("active", false))), ("mode", J.O(("active", false)))));
        Check.RespOk(r4, 200, "toggle back rev4");
        Check.ArrStr(J.AsArr(r4.Body["changed"], "changed"), ["tiles.power.active", "tiles.mode.active"], "tile changed list");

        // Republish semantics in a clean environment to control snapshotSeq.
        using var renv = new Env();
        LObject body = Fx.DemoManifest();
        Resp p1 = renv.Publish("local.demo", body, "procA", null);
        Check.RespOk(p1, 201, "republish baseline");
        Check.Eq(renv.Runtime.SnapshotSeq, 1L, "republish baseline seq");
        Resp p2 = renv.Publish("local.demo", body, "procA", 1);
        Check.RespOk(p2, 200, "identical republish noop");
        Check.Eq(J.B(p2.Body["noop"]!), true, "noop flag true");
        Check.Eq(J.L(p2.Body["layoutRevision"]!), 1L, "noop layout unchanged");
        Check.Eq(J.L(p2.Body["stateRev"]!), 0L, "noop stateRev 0");
        Check.Eq(renv.Runtime.SnapshotSeq, 1L, "noop does not bump seq");
        Check.RespOk(Patch(renv, 1, J.O(("fan", J.O(("main", J.O(("value", 65)))))), J.O(("power", J.O(("active", true)))), pid: "local.demo"), 200, "republish pre-patch");
        Check.Eq(renv.Runtime.SnapshotSeq, 2L, "pre-patch seq 2");
        Check.True(renv.Runtime.OnHookEvent(Fx.Event(renv.HubId, "local.demo", row: "ctl", slot: "boost", type: "click")), "pre-republish click accepted");
        Check.True(renv.Runtime.OnHookEvent(Fx.Event(renv.HubId, "local.demo", row: "fan", slot: "main", type: "change", value: 70)), "pre-republish change accepted");
        Check.Eq(J.L(renv.DebugProvider("local.demo")["pendingEvents"]!), 2L, "two pending events before republish");
        Resp p3 = renv.Publish("local.demo", body, "procA", 1);
        Check.RespOk(p3, 200, "changed republish resets");
        Check.Eq(J.L(p3.Body["layoutRevision"]!), 2L, "layout bumped to 2");
        Check.Eq(J.L(p3.Body["stateRev"]!), 0L, "stateRev reset 0");
        Check.False(p3.Body.ContainsKey("noop"), "reset publish not noop");
        Check.Eq(renv.Runtime.SnapshotSeq, 3L, "reset publish seq 3");
        LObject s3 = renv.DebugSnapshot();
        Check.JsonEq(J.AsObj(Fx.SnapItem(s3, "fan", "main")["state"], "s"), new LObject().Add("value", 40).Add("enabled", true), "state reset to manifest");
        Check.Eq(J.B(Fx.SnapTile(s3, "power")["active"]!), false, "tile reset to manifest");
        LObject dp = renv.DebugProvider("local.demo");
        Check.Eq(J.L(dp["pendingEvents"]!), 0L, "pending cleared by republish");
        Check.Eq(J.L(dp["layoutRevision"]!), 2L, "debug layout 2");
        Check.Eq(J.L(dp["eventEpoch"]!), 2L, "debug eventEpoch 2");
        Check.False(renv.Runtime.OnHookEvent(Fx.Event(renv.HubId, "local.demo", row: "fan", slot: "main", type: "change", value: 55)), "old layout event rejected");
        Check.True(renv.Runtime.OnHookEvent(Fx.Event(renv.HubId, "local.demo", layoutRev: 2, row: "fan", slot: "main", type: "commit", value: 70)), "new layout event accepted");
        Resp ev = renv.Events("local.demo", "wait=0", "procA", 1);
        Check.RespOk(ev, 200, "poll after reset");
        LArray evArr = J.AsArr(ev.Body["events"], "events");
        Check.Eq(evArr.Count, 1, "one event after reset");
        Check.Eq(J.S(J.AsObj(evArr[0], "e")["type"]!), "commit", "event type commit");
        Check.Eq(J.L(J.AsObj(evArr[0], "e")["value"]!), 70L, "event value 70");
        Check.RespErr(renv.State("local.demo", renv.StateBody(2, 1, J.O(("fan", J.O(("main", J.O(("value", 50))))))), "procA", 1), 409, "stale_layout", "old layout state patch stale");
        Resp ok = Patch(renv, 1, J.O(("fan", J.O(("main", J.O(("value", 50)))))), layout: 2);
        Check.RespOk(ok, 200, "new layout state patch");
        Check.Eq(J.L(ok.Body["stateRev"]!), 1L, "new layout stateRev 1");
        Check.Eq(J.L(ok.Body["layoutRev"]!), 2L, "new layout layoutRev 2");
        Check.Eq(J.L(ok.Body["snapshotSeq"]!), 4L, "new layout patch seq 4");

        Check.True(renv.Runtime.OnHookEvent(Fx.Event(renv.HubId, "local.demo", layoutRev: 2, row: "ctl", slot: "boost", type: "click")), "pending before metadata change");
        LObject meta = Fx.DemoManifest();
        meta.Add("order", 11);
        Resp p4 = renv.Publish("local.demo", meta, "procA", 1);
        Check.RespOk(p4, 200, "metadata-only republish");
        Check.Eq(J.L(p4.Body["layoutRevision"]!), 3L, "metadata change bumps layout");
        Check.Eq(J.L(p4.Body["stateRev"]!), 0L, "metadata change resets state");
        Check.False(p4.Body.ContainsKey("noop"), "metadata change not noop");
        LObject s4 = renv.DebugSnapshot();
        Check.JsonEq(J.AsObj(Fx.SnapItem(s4, "fan", "main")["state"], "s"), new LObject().Add("value", 40).Add("enabled", true), "metadata change resets values");
        Check.Eq(J.L(renv.DebugProvider("local.demo")["pendingEvents"]!), 0L, "metadata change clears pending");
        Check.Eq(J.L(Fx.SnapRow(s4, "fan")["order"]!), 11L, "snapshot order updated");
    }

    private static void LeaseFencingTakeoverAndRetire()
    {
        Check.Section("lease: fencing/takeover/retire");
        using var env = new Env(ttl: 30.0);
        const string pid = "local.fan";
        LObject body = Fx.Manifest(
            new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Icon()).Add(Fx.Slider(20, 100, 5, 40, "Fan", "%")).Add(Fx.Detail("40%")))),
            new LArray().Add(Fx.Tile("power", "toggle", Fx.GlyphPower, "Power", LBool.False)),
            "Fan",
            2);
        Resp p = env.Publish(pid, body, "procA", null);
        Check.RespOk(p, 201, "lease baseline publish");
        Check.Eq(J.L(p.Body["leaseEpoch"]!), 1L, "lease epoch 1");
        Check.Eq(J.L(env.DebugProvider(pid)["eventEpoch"]!), 1L, "eventEpoch 1");

        foreach (long? epoch in new long?[] { null, 0 })
        {
            Resp claimed = env.Publish(pid, body, "procB", epoch);
            Check.RespErr(claimed, 409, "already_claimed", "other instance fresh lease");
            Check.True(J.L(claimed.Error["retryAfterMs"]!) > 0 && J.L(claimed.Error["retryAfterMs"]!) <= 30000, "already_claimed retryAfterMs range");
        }
        Resp wrongEpoch = env.Publish(pid, body, "procB", 1);
        Check.RespErr(wrongEpoch, 409, "superseded", "other instance nonzero epoch");
        Check.Eq(J.L(wrongEpoch.Error["leaseEpoch"]!), 1L, "wrongEpoch leaseEpoch extra");
        Check.Eq(env.Runtime.SnapshotSeq, 1L, "failed publishes no seq bump");
        foreach (long? badEpoch in new long?[] { null, 0, 2 })
        {
            Resp r = env.Publish(pid, body, "procA", badEpoch);
            Check.RespErr(r, 409, "superseded", "same instance bad epoch " + (badEpoch?.ToString() ?? "null"));
        }
        Resp noop = env.Publish(pid, body, "procA", 1);
        Check.RespOk(noop, 200, "same instance noop");
        Check.Eq(J.B(noop.Body["noop"]!), true, "noop true");
        Check.Eq(env.Runtime.SnapshotSeq, 1L, "noop seq stays 1");

        Check.RespOk(Patch(env, 1, J.O(("fan", J.O(("main", J.O(("value", 65)))))), pid: pid), 200, "lease patch");
        Check.True(env.Runtime.OnHookEvent(Fx.Event(env.HubId, pid, row: "fan", slot: "main", type: "change", value: 50)), "lease pending event");
        Check.Eq(J.L(env.DebugProvider(pid)["pendingEvents"]!), 1L, "one pending before layout bump");
        LObject changed = Fx.Manifest(
            new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Icon()).Add(Fx.Slider(20, 100, 5, 45, "Fan", "%")).Add(Fx.Detail("45%")))),
            new LArray().Add(Fx.Tile("power", "toggle", Fx.GlyphPower, "Power", LBool.False)),
            "Fan",
            2);
        Resp p3 = env.Publish(pid, changed, "procA", 1);
        Check.RespOk(p3, 200, "changed manifest same instance");
        Check.False(p3.Body.ContainsKey("noop"), "changed publish no noop");
        Check.Eq(J.L(p3.Body["layoutRevision"]!), 2L, "layout bumped 2");
        Check.Eq(J.L(p3.Body["stateRev"]!), 0L, "state reset 0");
        Check.Eq(J.L(p3.Body["leaseEpoch"]!), 1L, "same lease epoch");
        Check.Eq(env.Runtime.SnapshotSeq, 3L, "changed manifest seq 3");
        LObject dp = env.DebugProvider(pid);
        Check.Eq(J.L(dp["eventEpoch"]!), 2L, "eventEpoch bumped 2");
        Check.Eq(J.L(dp["pendingEvents"]!), 0L, "pending cleared on layout bump");
        LObject snap = env.DebugSnapshot();
        Check.JsonEq(J.AsObj(Fx.SnapItem(snap, "fan", "main")["state"], "s"), new LObject().Add("value", 45).Add("enabled", true), "manifest state reset 45");
        Check.False(env.Runtime.OnHookEvent(Fx.Event(env.HubId, pid, layoutRev: 1, leaseEpoch: 1, row: "fan", slot: "main", type: "commit", value: 60)), "old layout event rejected");
        Check.True(env.Runtime.OnHookEvent(Fx.Event(env.HubId, pid, layoutRev: 2, leaseEpoch: 1, row: "fan", slot: "main", type: "commit", value: 60)), "new layout event accepted");
        Resp ev = env.Events(pid, "wait=0", "procA", 1);
        Check.Eq(J.L(J.AsObj(J.AsArr(ev.Body["events"], "events")[0], "e")["value"]!), 60L, "event from new layout 60");
        Check.RespErr(env.Publish(pid, changed, "procB", null), 409, "already_claimed", "still cannot claim fresh lease");

        // Expire the lease without sweep: old instance still appears online and can queue events; takeover is atomic.
        env.Clock.Advance(TimeSpan.FromSeconds(env.Ttl + 1.0));
        Check.True(env.Runtime.OnHookEvent(Fx.Event(env.HubId, pid, layoutRev: 2, leaseEpoch: 1, row: "fan", slot: "main", type: "change", value: 70)), "expired-but-unswept owner queues event");
        Check.Eq(J.L(env.DebugProvider(pid)["pendingSlider"]!), 1L, "pendingSlider 1 before takeover");
        LObject takeover = Fx.Manifest(
            new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Icon()).Add(Fx.Slider(20, 100, 5, 80, "Fan", "%")).Add(Fx.Detail("80%")))),
            new LArray().Add(Fx.Tile("power", "toggle", Fx.GlyphPower, "Power", LBool.True)),
            "Fan B",
            3);
        Resp p4 = env.Publish(pid, takeover, "procB", null);
        Check.RespOk(p4, 201, "takeover 201");
        Check.Eq(J.L(p4.Body["leaseEpoch"]!), 2L, "takeover epoch 2");
        Check.Eq(J.L(p4.Body["layoutRevision"]!), 3L, "takeover layout 3");
        Check.Eq(J.L(p4.Body["stateRev"]!), 0L, "takeover state 0");
        LObject tp = env.DebugProvider(pid);
        Check.Eq(J.S(tp["instance"]!), "procB", "takeover instance");
        Check.Eq(J.S(tp["title"]!), "Fan B", "takeover title");
        Check.Eq(J.L(tp["order"]!), 3L, "takeover order");
        Check.Eq(J.B(tp["online"]!), true, "takeover online");
        Check.Eq(J.L(tp["eventEpoch"]!), 3L, "takeover eventEpoch 3");
        Check.Eq(J.L(tp["pendingEvents"]!), 0L, "takeover clears pending");
        LObject ts = env.DebugSnapshot();
        Check.JsonEq(J.AsObj(Fx.SnapItem(ts, "fan", "main")["state"], "s"), new LObject().Add("value", 80).Add("enabled", true), "takeover state 80");
        Check.Eq(J.L(Fx.SnapRow(ts, "fan")["leaseEpoch"]!), 2L, "snapshot row epoch 2");
        Check.Eq(J.L(Fx.SnapTile(ts, "power")["leaseEpoch"]!), 2L, "snapshot tile epoch 2");
        Check.Eq(J.B(Fx.SnapTile(ts, "power")["active"]!), true, "takeover tile active");
        Check.Eq(J.S(Fx.SnapTile(ts, "power")["providerTitle"]!), "Fan B", "takeover providerTitle");
        long seqAfterTakeover = env.Runtime.SnapshotSeq;

        // Old instance/epoch is fenced everywhere and never mutates or retires the new provider.
        Resp[] fenced =
        {
            env.Heartbeat(pid, "procA", 1),
            env.Heartbeat(pid, "procB", 1),
            env.State(pid, env.StateBody(1, 2, J.O(("fan", J.O(("main", J.O(("value", 50))))))), "procA", 1),
            env.State(pid, env.StateBody(1, 3, J.O(("fan", J.O(("main", J.O(("value", 50))))))), "procB", 1),
            env.Retire(pid, "procA", 1),
            env.Retire(pid, "procA", 2),
            env.Publish(pid, body, "procA", 1),
            env.Events(pid, "wait=0", "procA", 1),
            env.Events(pid, "wait=0", "procB", 1),
        };
        int fi = 0;
        foreach (Resp r in fenced)
        {
            Check.RespErr(r, 409, "superseded", $"fenced call {fi}");
            Check.Eq(J.L(r.Error["leaseEpoch"]!), 2L, $"fenced call {fi} leaseEpoch 2");
            fi++;
        }
        Check.Eq(env.Runtime.SnapshotSeq, seqAfterTakeover, "fenced calls do not bump seq");
        Check.JsonEq(J.AsObj(Fx.SnapItem(env.DebugSnapshot(), "fan", "main")["state"], "s"), new LObject().Add("value", 80).Add("enabled", true), "fenced calls do not mutate");
        Check.False(env.Runtime.OnHookEvent(Fx.Event(env.HubId, pid, layoutRev: 2, leaseEpoch: 1, row: "fan", slot: "main", type: "commit", value: 55)), "old epoch event rejected");
        Check.False(env.Runtime.OnHookEvent(Fx.Event(env.HubId, pid, layoutRev: 2, leaseEpoch: 2, row: "fan", slot: "main", type: "commit", value: 55)), "old layout event rejected for new epoch");
        Check.True(env.Runtime.OnHookEvent(Fx.Event(env.HubId, pid, layoutRev: 3, leaseEpoch: 2, row: "fan", slot: "main", type: "commit", value: 85)), "new owner event accepted");
        Resp ev2 = env.Events(pid, "wait=0", "procB", 2);
        Check.RespOk(ev2, 200, "poll new owner");
        Check.Eq(J.L(J.AsObj(J.AsArr(ev2.Body["events"], "events")[0], "e")["value"]!), 85L, "new owner event 85");
        Check.RespOk(env.Heartbeat(pid, "procB", 2), 200, "heartbeat new owner");
        Resp noop2 = env.Publish(pid, takeover, "procB", 2);
        Check.RespOk(noop2, 200, "new owner noop republish");
        Check.Eq(J.B(noop2.Body["noop"]!), true, "new owner noop flag");
        Check.Eq(J.L(noop2.Body["layoutRevision"]!), 3L, "new owner layout stays 3");
        Check.Eq(J.L(noop2.Body["leaseEpoch"]!), 2L, "new owner epoch stays 2");

        Resp ret = env.Retire(pid, "procB", 2);
        Check.RespOk(ret, 200, "retire");
        Check.JsonStrEq(ret.Body, "{\"ok\":true,\"provider\":\"local.fan\",\"retired\":true}", "retire exact response");
        LObject rs = env.DebugSnapshot();
        Check.Eq(J.AsArr(rs["rows"], "rows").Count, 0, "retire clears rows");
        Check.Eq(J.AsArr(rs["tiles"], "tiles").Count, 0, "retire clears tiles");
        Resp ret2 = env.Retire(pid, "procB", 2);
        Check.RespOk(ret2, 200, "retire idempotent");
        Check.JsonStrEq(ret2.Body, "{\"ok\":true,\"provider\":\"local.fan\",\"retired\":true,\"alreadyRetired\":true}", "retire alreadyRetired exact");
        foreach (Resp r in new[]
                 {
                     env.Retire(pid, "procB", 1),
                     env.Heartbeat(pid, "procB", 2),
                     env.State(pid, env.StateBody(1, 3, J.O(("fan", J.O(("main", J.O(("value", 50))))))), "procB", 2),
                 })
        {
            Check.RespErr(r, 404, "provider_not_found", "after retire provider missing");
        }
        Resp fresh = env.Publish(pid, body, "procC", null);
        Check.RespOk(fresh, 201, "new lineage after retire");
        Check.Eq(J.L(fresh.Body["leaseEpoch"]!), 1L, "new lineage epoch 1");
        Check.Eq(J.L(fresh.Body["layoutRevision"]!), 1L, "new lineage layout 1");
        Check.Eq(J.L(fresh.Body["stateRev"]!), 0L, "new lineage state 0");
        Resp oldRetire = env.Retire(pid, "procB", 2);
        Check.RespErr(oldRetire, 409, "superseded", "old retire fenced by new lineage");
        Check.Eq(J.L(oldRetire.Error["leaseEpoch"]!), 1L, "old retire leaseEpoch 1");
    }

    private static void SweepPendingAndLongPoll()
    {
        Check.Section("lease: offline sweep/pending cancel & long-poll takeover");
        using (var env = new Env(ttl: 2.0))
        {
            const string pid = "local.demo";
            Check.RespOk(env.Publish(pid, Fx.DemoManifest(), "procA", null), 201, "sweep demo publish");
            Check.True(env.Runtime.OnHookEvent(Fx.Event(env.HubId, pid, tile: "power", slot: "click", type: "click")), "offline prep click1");
            Check.True(env.Runtime.OnHookEvent(Fx.Event(env.HubId, pid, tile: "power", slot: "click", type: "click")), "offline prep click2");
            Check.True(env.Runtime.OnHookEvent(Fx.Event(env.HubId, pid, tile: "mode", slot: "more", type: "more")), "offline prep more");
            Check.True(env.Runtime.OnHookEvent(Fx.Event(env.HubId, pid, row: "fan", slot: "main", type: "change", value: 55)), "offline prep change");
            Check.Eq(J.L(env.DebugProvider(pid)["pendingEvents"]!), 4L, "4 pending before sweep");
            long baseEventSeq = env.Runtime.EventSeq;
            env.Clock.Advance(TimeSpan.FromSeconds(env.Ttl + 1.0));
            env.Runtime.Tick(env.Clock.UtcNow);
            LObject snap = env.DebugSnapshot();
            Check.Eq(J.B(Fx.SnapRow(snap, "fan")["online"]!), false, "row online false after sweep");
            Check.Eq(J.B(Fx.SnapTile(snap, "power")["online"]!), false, "tile online false after sweep");
            Check.Eq(J.L(env.DebugProvider(pid)["pendingEvents"]!), 0L, "pending cleared on sweep");
            Check.Eq(J.L(env.DebugProvider(pid)["eventEpoch"]!), 2L, "eventEpoch bumped on offline");
            Check.Eq(env.Runtime.EventSeq, baseEventSeq, "offline clears pending without consuming seq");
            Resp ev = env.Events(pid, "wait=0", "procA", 1);
            Check.RespOk(ev, 200, "poll after offline");
            Check.Eq(J.AsArr(ev.Body["events"], "events").Count, 0, "offline no pending events");
            Check.Eq(J.L(ev.Body["eventEpoch"]!), 2L, "poll eventEpoch 2");
            Check.Eq(J.B(Fx.SnapTile(env.DebugSnapshot(), "power")["active"]!), false, "authoritative state survives offline");
            long seqAfterSweep = env.Runtime.SnapshotSeq;
            env.Runtime.Tick(env.Clock.UtcNow);
            Check.Eq(env.Runtime.SnapshotSeq, seqAfterSweep, "second tick no change");
            long rejectedBefore = J.L(env.DebugProvider(pid)["rejectedEvents"]!);
            Check.False(env.Runtime.OnHookEvent(Fx.Event(env.HubId, pid, tile: "power", slot: "click", type: "click")), "offline rejects event");
            Check.False(env.Runtime.OnHookEvent(Fx.Event(env.HubId, pid, row: "fan", slot: "main", type: "change", value: 55)), "offline rejects change");
            Check.Eq(J.L(env.DebugProvider(pid)["rejectedEvents"]!), rejectedBefore + 2, "offline rejectedEvents incremented");
            Resp hb = env.Heartbeat(pid, "procA", 1);
            Check.RespOk(hb, 200, "heartbeat brings online same epoch");
            Check.Eq(J.L(hb.Body["leaseEpoch"]!), 1L, "heartbeat epoch stays 1");
            LObject snap2 = env.DebugSnapshot();
            Check.Eq(J.B(Fx.SnapRow(snap2, "fan")["online"]!), true, "row online true after heartbeat");
            Check.Eq(J.B(Fx.SnapTile(snap2, "power")["online"]!), true, "tile online true after heartbeat");
            Check.Eq(J.AsArr(env.Events(pid, "wait=0", "procA", 1).Body["events"], "events").Count, 0, "offline pending not replayed");
            Check.True(env.Runtime.OnHookEvent(Fx.Event(env.HubId, pid, tile: "mode", slot: "more", type: "more")), "post-heartbeat event accepted");
            Resp ev2 = env.Events(pid, "wait=0", "procA", 1);
            Check.Eq(J.S(J.AsObj(J.AsArr(ev2.Body["events"], "events")[0], "e")["type"]!), "more", "post-heartbeat polled more");
        }

        // Waiting poll is superseded by takeover.
        using (var env = new Env(ttl: 1.0))
        {
            const string pid = "local.fan";
            LObject body = Fx.Manifest(new LArray().Add(Fx.FixedRow("fan")), new LArray(), "Fan", 2);
            Check.RespOk(env.Publish(pid, body, "procA", null), 201, "poll takeover publish");
            Task<Resp> waiting = Task.Run(() => env.Events(pid, "wait=2.0", "procA", 1));
            Thread.Sleep(150);
            env.Clock.Advance(TimeSpan.FromSeconds(env.Ttl + 1.0));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Resp takeover = env.Publish(pid, body, "procB", null);
            Check.RespOk(takeover, 201, "poll takeover procB");
            Check.Eq(J.L(takeover.Body["leaseEpoch"]!), 2L, "poll takeover epoch 2");
            bool completed = waiting.Wait(3000);
            Check.True(completed, "waiting poll completed after takeover");
            sw.Stop();
            Check.True(sw.ElapsedMilliseconds < 1500, "waiting poll superseded promptly");
            Resp oldPoll = waiting.GetAwaiter().GetResult();
            Check.RespErr(oldPoll, 409, "superseded", "old poll superseded");
            Check.Eq(J.L(oldPoll.Error["leaseEpoch"]!), 2L, "old poll leaseEpoch 2");
            Check.Eq(J.L(Fx.SnapRow(env.DebugSnapshot(), "fan")["leaseEpoch"]!), 2L, "snapshot epoch 2 after takeover");
            Check.Eq(J.AsArr(env.Events(pid, "wait=0", "procB", 2).Body["events"], "events").Count, 0, "new owner poll empty");
        }
    }

    private static void RateLimit()
    {
        Check.Section("state: rate limit 429");
        using var env = new Env(ttl: 30.0);
        env.Clock.UseRealTime = false;
        Check.RespOk(env.Publish("local.rl", Fx.Manifest(new LArray().Add(Fx.FixedRow("fan"))), "procA", null), 201, "rate publish baseline");
        long applied = 0;
        Resp? rejected = null;
        for (int i = 1; i < 2000; i++)
        {
            Resp r = Patch(env, i, J.O(("fan", J.O(("main", J.O(("value", 40 + (i % 5) * 5)))))), pid: "local.rl");
            if (r.Status == 200)
            {
                applied = i;
                continue;
            }
            rejected = r;
            Check.RespErr(r, 429, "rate_limited", "burst hits rate limit");
            Check.True(J.L(r.Error["retryAfterMs"]!) >= 1, "rate retryAfterMs >= 1");
            Check.Eq(r.Header("Retry-After"), "1", "rate Retry-After header");
            break;
        }
        Check.True(rejected is not null, "rate limiter rejected before 2000");
        Check.True(applied >= 240, "burst capacity >= RATE_CAP");
        Check.Eq(J.L(env.DebugProvider("local.rl")["stateRev"]!), applied, "stateRev equals applied count");
        LObject snapBefore = env.DebugSnapshot();

        Resp blocked = Patch(env, applied + 7, J.O(("fan", J.O(("main", J.O(("value", 90)))))), pid: "local.rl");
        Check.RespErr(blocked, 429, "rate_limited", "rejected request not applied");
        Check.JsonEq(env.DebugSnapshot(), snapBefore, "rate limited does not mutate snapshot");
        Check.NotEq(J.L(J.AsObj(Fx.SnapItem(env.DebugSnapshot(), "fan", "main")["state"], "s")["value"]!), 90L, "value not 90 after 429");

        Resp pubBlocked = env.Publish("local.rl", Fx.Manifest(new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Slider(value: 55))))), "procA", 1);
        Check.RespErr(pubBlocked, 429, "rate_limited", "same-instance republish rate limited");
        LObject p = env.DebugProvider("local.rl");
        Check.Eq(J.L(p["layoutRevision"]!), 1L, "rate-limited republish keeps layout");
        Check.Eq(J.L(p["stateRev"]!), applied, "rate-limited republish keeps stateRev");

        Resp hb = env.Heartbeat("local.rl", "procA", 1);
        Check.RespOk(hb, 200, "heartbeat not rate limited");
        Check.Eq(J.B(hb.Body["ok"]!), true, "heartbeat ok");

        env.Clock.Advance(TimeSpan.FromSeconds(10.0));
        Resp after = Patch(env, applied + 7, J.O(("fan", J.O(("main", J.O(("value", 90)))))), pid: "local.rl");
        Check.RespOk(after, 200, "state applies after token refill");
        Check.Eq(J.L(after.Body["stateRev"]!), applied + 7, "stateRev after refill");
        Check.Eq(J.L(J.AsObj(Fx.SnapItem(env.DebugSnapshot(), "fan", "main")["state"], "s")["value"]!), 90L, "value 90 applied after refill");
        Check.RespOk(env.Retire("local.rl", "procA", 1), 200, "retire not rate limited");
    }

    private static void Quotas()
    {
        Check.Section("quota: rows/tiles/primitives/providers/slider/discrete");
        using (var env = new Env(ttl: 60.0))
        {
            var seventeen = new LArray();
            for (int i = 0; i < 17; i++)
                seventeen.Add(Fx.FixedRow($"r{i}", new LArray().Add(Fx.Slider())));
            Check.RespErr(env.Publish("p0", Fx.Manifest(seventeen), "procA", null), 422, "row_limit", "17 rows provider");
            Check.Eq(J.AsArr(env.Debug().Body["providers"], "providers").Count, 0, "row_limit creates no provider");
            for (int pi = 0; pi < 4; pi++)
            {
                var rows = new LArray();
                for (int ri = 0; ri < 16; ri++)
                    rows.Add(Fx.FixedRow($"r{ri}", new LArray().Add(Fx.Slider())));
                Check.RespOk(env.Publish($"p{pi}", Fx.Manifest(rows), "procA", null), 201, $"rows provider p{pi}");
            }
            Check.Eq(J.AsArr(env.DebugSnapshot()["rows"], "rows").Count, 64, "total rows 64");
            LObject before = env.DebugSnapshot();
            Check.RespErr(env.Publish("p4", Fx.Manifest(new LArray().Add(Fx.FixedRow("r0", new LArray().Add(Fx.Slider())))), "procA", null), 422, "row_limit", "total rows 65");
            Check.JsonEq(env.DebugSnapshot(), before, "total rows limit atomic");
        }

        using (var env = new Env(ttl: 60.0))
        {
            Check.RespErr(env.Publish("p0", Fx.Manifest(new LArray().Add(Fx.FlexRow("r0", new LArray().Add(Fx.Icon(slot: "s0")).Add(Fx.Icon(slot: "s1")).Add(Fx.Icon(slot: "s2")).Add(Fx.Icon(slot: "s3")).Add(Fx.Icon(slot: "s4")))))), 422, "item_limit", "row >4 primitives");
            LObject QuadRow(int i) => Fx.FlexRow($"r{i}", new LArray().Add(Fx.Icon(slot: "i")).Add(Fx.Slider(slot: "s")).Add(Fx.Button("b")).Add(Fx.Detail("ok", "d")));
            for (int pi = 0; pi < 2; pi++)
            {
                var rows = new LArray();
                for (int ri = 0; ri < 16; ri++)
                    rows.Add(QuadRow(ri));
                Check.RespOk(env.Publish($"p{pi}", Fx.Manifest(rows), "procA", null), 201, $"primitive provider p{pi}");
            }
            Check.Eq(J.AsArr(env.DebugSnapshot()["rows"], "rows").Count, 32, "32 quad rows");
            LObject dbg1 = env.DebugProvider("p0");
            Check.Eq(J.L(dbg1["sliderSlots"]!), 16L, "p0 slider slots 16");
            Check.Eq(J.L(dbg1["discreteSlots"]!), 16L, "p0 discrete slots 16");
            LObject before = env.DebugSnapshot();
            long seqBefore = env.Runtime.SnapshotSeq;
            Check.RespErr(env.Publish("p2", Fx.Manifest(new LArray().Add(Fx.FixedRow("r0", new LArray().Add(Fx.Slider())))), "procA", null), 422, "primitive_limit", "129th primitive");
            Check.JsonEq(env.DebugSnapshot(), before, "primitive limit unchanged");
            Check.Eq(env.Runtime.SnapshotSeq, seqBefore, "primitive limit seq unchanged");
        }

        using (var env = new Env(ttl: 60.0))
        {
            var five = new LArray();
            for (int i = 0; i < 5; i++)
                five.Add(Fx.Tile($"t{i}", "action"));
            Check.RespErr(env.Publish("p0", Fx.Manifest(new LArray(), five), "procA", null), 422, "tile_limit", "5 tiles provider");
            for (int pi = 0; pi < 4; pi++)
            {
                var tiles = new LArray();
                for (int i = 0; i < 4; i++)
                    tiles.Add(Fx.Tile($"t{i}", "action"));
                Check.RespOk(env.Publish($"p{pi}", Fx.Manifest(new LArray(), tiles), "procA", null), 201, $"tile provider p{pi}");
            }
            Check.Eq(J.AsArr(env.DebugSnapshot()["tiles"], "tiles").Count, 16, "16 total tiles");
            LObject before = env.DebugSnapshot();
            Check.RespErr(env.Publish("p4", Fx.Manifest(new LArray(), new LArray().Add(Fx.Tile("t0", "action"))), "procA", null), 422, "tile_limit", "17th tile");
            Check.JsonEq(env.DebugSnapshot(), before, "tile total limit atomic");
        }

        using (var env = new Env(ttl: 60.0))
        {
            for (int pi = 0; pi < 32; pi++)
                Check.RespOk(env.Publish($"p{pi}", Fx.Manifest(new LArray()), "procA", null), 201, $"provider {pi} accepted");
            Check.Eq(J.AsArr(env.Debug().Body["providers"], "providers").Count, 32, "32 providers");
            long seqBefore = env.Runtime.SnapshotSeq;
            Check.RespErr(env.Publish("p32", Fx.Manifest(new LArray()), "procA", null), 422, "provider_limit", "33rd provider rejected");
            Check.Eq(J.AsArr(env.Debug().Body["providers"], "providers").Count, 32, "still 32 providers");
            Check.Eq(env.Runtime.SnapshotSeq, seqBefore, "provider limit seq unchanged");
        }

        using (var env = new Env(ttl: 60.0, catalogDoc: QuadSliderCatalog()))
        {
            LObject QuadRow(int i)
            {
                var items = new LArray();
                for (int s = 1; s <= 4; s++)
                    items.Add(Fx.Slider(0, 10, 1, 5, $"L{s}", "", $"s{s}", includeLabel: true, includeUnit: true));
                return Fx.FixedRow($"r{i}", items, "quad-slider");
            }
            for (int pi = 0; pi < 2; pi++)
            {
                var rows = new LArray();
                for (int ri = 0; ri < 16; ri++)
                    rows.Add(QuadRow(ri));
                Check.RespOk(env.Publish($"p{pi}", Fx.Manifest(rows), "procA", null), 201, $"quad slider p{pi}");
            }
            Check.Eq(J.L(env.DebugProvider("p0")["sliderSlots"]!), 64L, "quad p0 slider slots 64");
            Check.Eq(J.L(env.DebugProvider("p1")["sliderSlots"]!), 64L, "quad p1 slider slots 64");
            LObject before = env.DebugSnapshot();
            Check.RespErr(env.Publish("p2", Fx.Manifest(new LArray().Add(QuadRow(0))), "procA", null), 422, "slider_slot_limit", "129th slider slot");
            Check.JsonEq(env.DebugSnapshot(), before, "slider slot limit atomic");
        }

        using (var env = new Env(ttl: 60.0))
        {
            LArray TwoButtons(int count = 16)
            {
                var rows = new LArray();
                for (int i = 1; i <= count; i++)
                    rows.Add(Fx.FlexRow($"r{i}", new LArray().Add(Fx.Button("a")).Add(Fx.Button("b"))));
                return rows;
            }
            for (int pi = 0; pi < 4; pi++)
                Check.RespOk(env.Publish($"p{pi}", Fx.Manifest(TwoButtons()), "procA", null), 201, $"discrete provider p{pi}");
            Check.Eq(J.L(env.DebugProvider("p0")["discreteSlots"]!), 32L, "discrete p0 32 slots");
            Check.Eq(J.L(env.DebugProvider("p0")["sliderSlots"]!), 0L, "discrete p0 slider 0");
            LObject before = env.DebugSnapshot();
            long seqBefore = env.Runtime.SnapshotSeq;
            Check.RespErr(env.Publish("p0", Fx.Manifest(TwoButtons(), new LArray().Add(Fx.Tile("sync", "action"))), "procA", 1), 422, "discrete_slot_limit", "129th discrete slot rejected atomically");
            LObject p0 = env.DebugProvider("p0");
            Check.Eq(J.L(p0["layoutRevision"]!), 1L, "failed republish layout stays 1");
            Check.Eq(J.L(p0["stateRev"]!), 0L, "failed republish state stays 0");
            Check.Eq(J.AsArr(p0["tiles"], "tiles").Count, 0, "failed republish tiles stays empty");
            Check.JsonEq(env.DebugSnapshot(), before, "failed republish snapshot unchanged");
            Check.Eq(env.Runtime.SnapshotSeq, seqBefore, "failed republish seq unchanged");

            var swapped = new LArray();
            for (int i = 1; i <= 16; i++)
                swapped.Add(Fx.FlexRow($"r{i}", new LArray().Add(Fx.Button("a"))));
            var splitTiles = new LArray();
            for (int i = 0; i < 4; i++)
                splitTiles.Add(Fx.Tile($"split{i}", "toggle-split"));
            Resp ok = env.Publish("p0", Fx.Manifest(swapped, splitTiles), "procA", 1);
            Check.RespOk(ok, 200, "discrete swap accepted");
            Check.Eq(J.L(ok.Body["layoutRevision"]!), 2L, "discrete swap layout 2");
            Check.Eq(J.L(env.DebugProvider("p0")["discreteSlots"]!), 24L, "discrete swap slots 24");
        }
    }

    private static LObject QuadSliderCatalog()
    {
        LObject doc = Fx.BaseCatalog();
        var slots = new LArray();
        for (int i = 1; i <= 4; i++)
            slots.Add(new LObject().Add("slot", $"s{i}").Add("primitive", "slider.main").Add("required", true));
        J.AsObj(doc["templates"]!, "templates").Add(
            "quad-slider",
            new LObject()
                .Add("kind", "fixed")
                .Add("frame", new LObject().Add("mode", "row").Add("heightDip", 42))
                .Add("row", slots));
        return doc;
    }
}
