using System.Diagnostics;
using WinControlBar.Hub.Core.Legacy;

namespace HubLegacyTests;

internal static class EventTests
{
    private static LObject Ev(Env env, string provider, long layoutRev = 1, long leaseEpoch = 1, string? row = null, string? tile = null, string slot = "click", string type = "click", double? value = null) =>
        Fx.Event(env.HubId, provider, layoutRev, leaseEpoch, row, tile, slot, type, value);

    private static string KeyOrder(LObject obj) => string.Join(",", obj.Properties.Select(kv => kv.Key));

    public static void Run()
    {
        SliderAndDiscreteQueues();
        LongPollAndValidation();
        FrameRejections();
        ToggleAndGlobalPendingQuota();
    }

    private static void SliderAndDiscreteQueues()
    {
        Check.Section("events: slider latest-wins/FIFO/poll drain");
        using var env = new Env(ttl: 30.0);
        const string pid = "local.demo";
        Check.RespOk(env.Publish(pid, Fx.DemoManifest(), "procA", null), 201, "events publish demo");
        long baseSeq = env.Runtime.EventSeq;
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "fan", slot: "main", type: "change", value: 45)), "change 45 accepted");
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "fan", slot: "main", type: "change", value: 50)), "change 50 accepted");
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "fan", slot: "main", type: "commit", value: 70)), "commit 70 accepted");
        Check.Eq(env.Runtime.EventSeq, baseSeq + 3, "slider events consume seq");
        LObject dbg = env.DebugProvider(pid);
        Check.Eq(J.L(dbg["pendingEvents"]!), 1L, "slider latest-wins pending 1");
        Check.Eq(J.L(dbg["pendingSlider"]!), 1L, "pendingSlider 1");
        Check.Eq(J.L(dbg["pendingDiscrete"]!), 0L, "pendingDiscrete 0");
        Resp poll = env.Events(pid, "wait=0", "procA", 1);
        Check.RespOk(poll, 200, "poll slider");
        LArray evs = J.AsArr(poll.Body["events"], "events");
        Check.Eq(evs.Count, 1, "slider poll one event");
        LObject e = J.AsObj(evs[0], "e");
        Check.Eq(KeyOrder(e), "seq,provider,row,slot,type,value,ts", "slider event key order");
        Check.Eq(J.L(e["seq"]!), baseSeq + 3, "slider event seq latest");
        Check.Eq(J.S(e["provider"]!), pid, "slider event provider");
        Check.Eq(J.S(e["row"]!), "fan", "slider event row");
        Check.Eq(J.S(e["slot"]!), "main", "slider event slot");
        Check.Eq(J.S(e["type"]!), "commit", "slider event type");
        Check.Eq(J.L(e["value"]!), 70L, "slider event value 70");
        Check.True(e["ts"] is LNumber tsNum && tsNum.TryGetDouble(out double ts) && ts > 0, "event ts number");
        Check.Eq(J.L(poll.Body["cursor"]!), baseSeq + 3, "poll cursor");
        Check.Eq(J.L(poll.Body["eventEpoch"]!), 1L, "poll eventEpoch");
        Check.Eq(J.L(poll.Body["dropped"]!), 0L, "poll dropped 0");
        Resp pollEmpty = env.Events(pid, "wait=0", "procA", 1);
        Check.Eq(J.AsArr(pollEmpty.Body["events"], "events").Count, 0, "second poll empty");
        Check.Eq(J.L(pollEmpty.Body["cursor"]!), baseSeq + 3, "empty poll cursor last seq");
        Check.Eq(J.L(env.DebugProvider(pid)["dropped"]!), 0L, "latest-wins not counted dropped");

        // Independent slots, global seq ordering, commit superseded by newer change.
        baseSeq = env.Runtime.EventSeq;
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "fan", slot: "main", type: "change", value: 45)), "slot fan change1");
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "pump", slot: "main", type: "change", value: 7)), "slot pump change");
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "ctl", slot: "level", type: "commit", value: 8.9)), "slot ctl commit 9");
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "fan", slot: "main", type: "change", value: 60)), "slot fan change2");
        Check.Eq(J.L(env.DebugProvider(pid)["pendingSlider"]!), 3L, "three slider slots pending");
        Resp p2 = env.Events(pid, "wait=0", "procA", 1);
        LArray ev2 = J.AsArr(p2.Body["events"], "events");
        Check.Eq(ev2.Count, 3, "three independent slider events");
        (long seq, string row, string type, long value)[] expected =
        {
            (baseSeq + 2, "pump", "change", 7),
            (baseSeq + 3, "ctl", "commit", 9),
            (baseSeq + 4, "fan", "change", 60),
        };
        for (int i = 0; i < 3; i++)
        {
            LObject x = J.AsObj(ev2[i], "e");
            Check.Eq(KeyOrder(x), "seq,provider,row,slot,type,value,ts", "slider event key order " + i);
            Check.Eq(J.L(x["seq"]!), expected[i].seq, "slider event seq " + i);
            Check.Eq(J.S(x["row"]!), expected[i].row, "slider event row " + i);
            Check.Eq(J.S(x["type"]!), expected[i].type, "slider event type " + i);
            Check.Eq(J.L(x["value"]!), expected[i].value, "slider event value " + i);
            Check.False(x.ContainsKey("tile"), "row slider event has no tile");
        }
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "fan", slot: "main", type: "commit", value: 80)), "commit 80 queued");
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "fan", slot: "main", type: "change", value: 75)), "change 75 supersedes commit");
        Resp p3 = env.Events(pid, "wait=0", "procA", 1);
        Check.Eq(J.S(J.AsObj(J.AsArr(p3.Body["events"], "events")[0], "e")["type"]!), "change", "newer change supersedes commit type");
        Check.Eq(J.L(J.AsObj(J.AsArr(p3.Body["events"], "events")[0], "e")["value"]!), 75L, "newer change value 75");
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "fan", slot: "main", type: "commit", value: 999)), "commit 999 accepted");
        Check.Eq(J.L(J.AsObj(J.AsArr(env.Events(pid, "wait=0", "procA", 1).Body["events"], "events")[0], "e")["value"]!), 100L, "commit 999 clamps 100");
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "fan", slot: "main", type: "commit", value: -50)), "commit -50 accepted");
        Check.Eq(J.L(J.AsObj(J.AsArr(env.Events(pid, "wait=0", "procA", 1).Body["events"], "events")[0], "e")["value"]!), 20L, "commit -50 clamps 20");
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "fan", slot: "main", type: "commit", value: 57.5)), "commit 57.5 accepted");
        Check.Eq(J.L(J.AsObj(J.AsArr(env.Events(pid, "wait=0", "procA", 1).Body["events"], "events")[0], "e")["value"]!), 60L, "commit 57.5 quantizes 60");

        // Discrete FIFO per slot across row and tile domains.
        baseSeq = env.Runtime.EventSeq;
        foreach (string slot in new[] { "boost", "reset", "boost", "reset", "boost" })
            Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "ctl", slot: slot, type: "click")), "row click " + slot);
        Resp d1 = env.Events(pid, "wait=0", "procA", 1);
        LArray d1e = J.AsArr(d1.Body["events"], "events");
        Check.Eq(d1e.Count, 5, "five row clicks");
        Check.Eq(string.Join(",", d1e.Items.Select(x => J.S(J.AsObj(x, "e")["slot"]!))), "boost,reset,boost,reset,boost", "row click FIFO");
        for (int i = 0; i < 5; i++)
        {
            LObject x = J.AsObj(d1e[i], "e");
            Check.Eq(J.L(x["seq"]!), baseSeq + i + 1, "row click seq " + i);
            Check.Eq(KeyOrder(x), "seq,provider,row,slot,type,ts", "row click key order " + i);
            Check.Eq(J.S(x["provider"]!), pid, "row click provider");
            Check.Eq(J.S(x["row"]!), "ctl", "row click row");
            Check.Eq(J.S(x["type"]!), "click", "row click type");
            Check.False(x.ContainsKey("value"), "row click has no value");
            Check.False(x.ContainsKey("tile"), "row click has no tile");
        }
        Check.Eq(J.L(d1.Body["cursor"]!), baseSeq + 5, "row click cursor");

        baseSeq = env.Runtime.EventSeq;
        (string tileId, string slot, string typ)[] tileSeq =
        {
            ("sync", "click", "click"), ("mode", "click", "click"), ("mode", "more", "more"),
            ("sync", "click", "click"), ("mode", "more", "more"), ("power", "click", "click"),
            ("mode", "click", "click"),
        };
        foreach ((string tid, string slot, string typ) in tileSeq)
            Check.True(env.Runtime.OnHookEvent(Ev(env, pid, tile: tid, slot: slot, type: typ)), "tile event " + tid + "/" + typ);
        Resp d2 = env.Events(pid, "wait=0", "procA", 1);
        LArray d2e = J.AsArr(d2.Body["events"], "events");
        Check.Eq(d2e.Count, tileSeq.Length, "tile event count");
        for (int i = 0; i < tileSeq.Length; i++)
        {
            LObject x = J.AsObj(d2e[i], "e");
            Check.Eq(J.S(x["tile"]!), tileSeq[i].tileId, "tile event tile " + i);
            Check.Eq(J.S(x["slot"]!), tileSeq[i].slot, "tile event slot " + i);
            Check.Eq(J.S(x["type"]!), tileSeq[i].typ, "tile event type " + i);
            Check.Eq(J.L(x["seq"]!), baseSeq + i + 1, "tile event seq " + i);
            Check.Eq(KeyOrder(x), "seq,provider,tile,slot,type,ts", "tile event key order " + i);
            Check.False(x.ContainsKey("value"), "tile event no value");
            Check.False(x.ContainsKey("row"), "tile event no row");
        }
        long[] modeClicks = d2e.Items.Select(x => J.AsObj(x, "e")).Where(x => J.S(x["tile"]!) == "mode" && J.S(x["slot"]!) == "click").Select(x => J.L(x["seq"]!)).ToArray();
        long[] modeMores = d2e.Items.Select(x => J.AsObj(x, "e")).Where(x => J.S(x["tile"]!) == "mode" && J.S(x["slot"]!) == "more").Select(x => J.L(x["seq"]!)).ToArray();
        Check.Eq(string.Join(",", modeClicks), $"{baseSeq + 2},{baseSeq + 7}", "split click FIFO seqs");
        Check.Eq(string.Join(",", modeMores), $"{baseSeq + 3},{baseSeq + 5}", "split more FIFO seqs");
        Check.Eq(J.L(d2.Body["dropped"]!), 0L, "tile clicks dropped 0");

        // Per-slot overflow drops only that slot's oldest.
        baseSeq = env.Runtime.EventSeq;
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "ctl", slot: "reset", type: "click")), "overflow reset 1");
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "ctl", slot: "reset", type: "click")), "overflow reset 2");
        for (int i = 0; i < 20; i++)
            Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "ctl", slot: "boost", type: "click")), "overflow boost " + i);
        LObject od = env.DebugProvider(pid);
        Check.Eq(J.L(od["pendingDiscrete"]!), 18L, "overflow pending discrete 18");
        Check.Eq(J.L(od["dropped"]!), 4L, "overflow dropped 4");
        Check.Eq(J.L(od["rejectedEvents"]!), 0L, "overflow rejected 0");
        Check.Eq(env.Runtime.EventSeq, baseSeq + 22, "overflow seq advances all");
        Resp d3 = env.Events(pid, "wait=0", "procA", 1);
        LArray d3e = J.AsArr(d3.Body["events"], "events");
        Check.Eq(d3e.Count, 18, "overflow returns 18");
        Check.Eq(J.L(d3.Body["dropped"]!), 4L, "poll dropped 4");
        long[] boosts = d3e.Items.Select(x => J.AsObj(x, "e")).Where(x => J.S(x["slot"]!) == "boost").Select(x => J.L(x["seq"]!)).ToArray();
        long[] resets = d3e.Items.Select(x => J.AsObj(x, "e")).Where(x => J.S(x["slot"]!) == "reset").Select(x => J.L(x["seq"]!)).ToArray();
        Check.Eq(boosts.Length, 16, "boost kept 16");
        Check.Eq(resets.Length, 2, "reset kept 2");
        Check.Eq(string.Join(",", boosts), string.Join(",", Enumerable.Range(7, 16).Select(i => baseSeq + i)), "boost newest seqs kept");
        Check.Eq(string.Join(",", resets), $"{baseSeq + 1},{baseSeq + 2}", "neighbour reset untouched");
        Check.Eq(J.AsArr(env.Events(pid, "wait=0", "procA", 1).Body["events"], "events").Count, 0, "drained after overflow");
    }

    private static void LongPollAndValidation()
    {
        Check.Section("events: long-poll/wait validation/poll ownership");
        using var env = new Env(ttl: 30.0);
        const string pid = "local.demo";
        Check.RespOk(env.Publish(pid, Fx.DemoManifest(), "procA", null), 201, "long-poll publish");

        Task<Resp> waiting = Task.Run(() => env.Events(pid, "wait=1.5", "procA", 1));
        Thread.Sleep(150);
        Stopwatch sw = Stopwatch.StartNew();
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "ctl", slot: "boost", type: "click")), "long poll event accepted");
        Check.True(waiting.Wait(2000), "long poll completed");
        sw.Stop();
        Check.True(sw.ElapsedMilliseconds < 1200, "long poll woke promptly");
        Resp woke = waiting.GetAwaiter().GetResult();
        Check.RespOk(woke, 200, "long poll response");
        LArray wokeEvents = J.AsArr(woke.Body["events"], "events");
        Check.Eq(wokeEvents.Count, 1, "long poll one event");
        Check.Eq(J.S(J.AsObj(wokeEvents[0], "e")["type"]!), "click", "long poll click type");
        Check.False(J.AsObj(wokeEvents[0], "e").ContainsKey("value"), "click no value");

        sw.Restart();
        Resp timedOut = env.Events(pid, "wait=0.08", "procA", 1);
        sw.Stop();
        Check.RespOk(timedOut, 200, "empty long poll timeout");
        Check.True(sw.ElapsedMilliseconds >= 45, "empty wait actually waits");
        Check.Eq(J.AsArr(timedOut.Body["events"], "events").Count, 0, "empty wait events []");

        Task<Resp> holder = Task.Run(() => env.Events(pid, "wait=0.4", "procA", 1));
        Thread.Sleep(100);
        Resp busy = env.Events(pid, "wait=0", "procA", 1);
        Check.RespErr(busy, 409, "poll_in_progress", "single poll per provider");
        Check.True(holder.Wait(2000), "holder poll finished");
        Check.Eq(J.AsArr(holder.GetAwaiter().GetResult().Body["events"], "events").Count, 0, "holder empty");
        Check.RespOk(env.Events(pid, "wait=0", "procA", 1), 200, "poll slot released");

        foreach ((string query, int status, string code) in new[]
                 {
                     ("wait=-0.1", 422, "invalid_wait"),
                     ("wait=25.1", 422, "invalid_wait"),
                     ("wait=nan", 422, "invalid_wait"),
                     ("wait=inf", 422, "invalid_wait"),
                     ("wait=abc", 422, "invalid_wait"),
                     ("wait=-inf", 422, "invalid_wait"),
                     ("wait=", 422, "invalid_wait"),
                     ("foo=1", 400, "bad_request"),
                     ("wait=1&wait=2", 400, "bad_request"),
                 })
        {
            Resp r = env.Events(pid, query, "procA", 1);
            Check.RespErr(r, status, code, "events query " + query);
        }
        Check.RespErr(env.Events(pid, "wait=0", "procZ", 1), 409, "superseded", "poll wrong instance");
        Check.RespErr(env.Events(pid, "wait=0", "procA", 2), 409, "superseded", "poll wrong epoch");
        Check.RespErr(env.Events(pid, "wait=0", "procA", null, "GET"), 409, "superseded", "poll missing epoch header");
        Check.RespErr(env.Request("GET", pid, "events", null, "procA", null, query: "wait=0", contentType: null, extraHeaders: new Dictionary<string, string> { ["X-WCB-Epoch"] = "abc" }), 422, "invalid_epoch", "poll invalid epoch header");
        Check.RespErr(env.Events(pid, "wait=0", "bad instance!", 1), 422, "invalid_instance", "poll invalid instance");
        Check.RespErr(env.Events("local.ghost", "wait=0", "procA", 1), 404, "provider_not_found", "poll unknown provider");
        Resp postEvents = env.Request("POST", pid, "events", new LObject(), "procA", 1, contentType: null);
        Check.RespErr(postEvents, 405, "method_not_allowed", "POST events rejected");
        Check.Eq(postEvents.Header("Allow"), "GET", "POST events Allow GET");
    }

    private static void FrameRejections()
    {
        Check.Section("events: frame rejection matrix");
        using var env = new Env(ttl: 30.0);
        const string pid = "local.demo";
        Check.RespOk(env.Publish(pid, Fx.DemoManifest(), "procA", null), 201, "rejections publish");
        env.Runtime.OnHookEvent(Ev(env, pid, row: "ctl", slot: "boost", type: "click"));
        env.Events(pid, "wait=0", "procA", 1);
        LObject before = env.DebugSnapshot();
        long baseSeq = env.Runtime.EventSeq;
        var cases = new List<LJson>();
        void Add(LJson f) => cases.Add(f);

        Add(LNull.Instance);
        Add(new LArray());
        Add(new LString("x"));
        Add(LNumber.FromLong(5));
        Add(new LObject());
        LObject valid = Ev(env, pid, row: "fan", slot: "main", type: "change", value: 45);
        foreach (string key in new[] { "proto", "op", "hubInstanceId", "provider", "slot", "type", "layoutRev", "leaseEpoch", "row" })
            Add(Fx.MoveEvent(valid, key, remove: true));
        foreach (LJson proto in new LJson[] { 1L, 0L, true, new LString("2"), LNull.Instance })
            Add(Fx.MoveEvent(valid, "proto", proto));
        Add(Fx.MoveEvent(valid, "op", new LString("hello")));
        Add(Fx.MoveEvent(valid, "hubInstanceId", new string('0', 32)));
        Add(Fx.MoveEvent(valid, "hubInstanceId", 123L));
        Add(Fx.MoveEvent(valid, "provider", new LString("local.ghost")));
        Add(Fx.MoveEvent(valid, "provider", 5L));
        LObject both = (LObject)valid.DeepClone();
        both.Add("tile", "power");
        Add(both);
        Add(Ev(env, pid, slot: "click", type: "click"));
        foreach ((string key, LJson value) in new (string, LJson)[] { ("style", "x"), ("item", "main"), ("host", "y") })
            Add(Fx.MoveEvent(valid, key, value));
        Add(Fx.MoveEvent(valid, "slot", 5L));
        Add(Fx.MoveEvent(valid, "type", LNull.Instance));
        Add(Fx.MoveEvent(valid, "row", 5L));
        Add(Fx.MoveEvent(valid, "row", ""));
        foreach (LJson badInt in new LJson[] { true, new LString("1"), LNull.Instance, LNumber.FromRaw("1.0", false) })
        {
            Add(Fx.MoveEvent(valid, "layoutRev", badInt));
            Add(Fx.MoveEvent(valid, "leaseEpoch", badInt));
        }
        Add(Ev(env, pid, layoutRev: 2, row: "fan", slot: "main", type: "change", value: 45));
        Add(Ev(env, pid, layoutRev: 0, row: "fan", slot: "main", type: "change", value: 45));
        Add(Ev(env, pid, leaseEpoch: 2, row: "fan", slot: "main", type: "change", value: 45));
        Add(Ev(env, pid, leaseEpoch: 0, row: "fan", slot: "main", type: "change", value: 45));
        foreach (LJson val in new LJson[] { 0L, LNull.Instance, false, true, 1L, "" })
        {
            Add(Fx.MoveEvent(Ev(env, pid, row: "ctl", slot: "boost", type: "click"), "value", val));
            Add(Fx.MoveEvent(Ev(env, pid, tile: "sync", slot: "click", type: "click"), "value", val));
            Add(Fx.MoveEvent(Ev(env, pid, tile: "mode", slot: "more", type: "more"), "value", val));
        }
        foreach (string typ in new[] { "change", "commit" })
        {
            Add(Ev(env, pid, row: "fan", slot: "main", type: typ));
            foreach (LJson val in new LJson[]
                     {
                         "45", true, LNull.Instance, new LArray(), new LObject(),
                         LNumber.NonFinite("NaN", double.NaN), LNumber.NonFinite("Infinity", double.PositiveInfinity),
                         LNumber.NonFinite("-Infinity", double.NegativeInfinity),
                         LNumber.FromRaw("1000000000000", true), LNumber.FromRaw("-1000000000000", true),
                     })
            {
                Add(Fx.MoveEvent(Ev(env, pid, row: "fan", slot: "main", type: typ), "value", val));
            }
        }
        foreach (string typ in new[] { "click", "more", "tap", "slider" })
            Add(Ev(env, pid, row: "fan", slot: "main", type: typ));
        foreach (string typ in new[] { "change", "commit", "more", "tap" })
            Add(typ is "change" or "commit"
                ? Ev(env, pid, row: "ctl", slot: "boost", type: typ, value: 45)
                : Ev(env, pid, row: "ctl", slot: "boost", type: typ));
        foreach (string typ in new[] { "click", "change", "commit", "more" })
        {
            Add(typ is "change" or "commit" ? Ev(env, pid, row: "fan", slot: "lead", type: typ, value: 1) : Ev(env, pid, row: "fan", slot: "lead", type: typ));
            Add(typ is "change" or "commit" ? Ev(env, pid, row: "readout", slot: "status", type: typ, value: 1) : Ev(env, pid, row: "readout", slot: "status", type: typ));
        }
        Add(Ev(env, pid, row: "ghost", slot: "main", type: "change", value: 45));
        Add(Ev(env, pid, row: "fan", slot: "boost", type: "click"));
        Add(Ev(env, pid, row: "power", slot: "click", type: "click"));
        Add(Ev(env, pid, tile: "ghost", slot: "click", type: "click"));
        Add(Ev(env, pid, tile: "sync", slot: "more", type: "more"));
        Add(Ev(env, pid, tile: "sync", slot: "click", type: "more"));
        Add(Ev(env, pid, tile: "power", slot: "more", type: "more"));
        Add(Ev(env, pid, tile: "power", slot: "click", type: "more"));
        Add(Ev(env, pid, tile: "mode", slot: "click", type: "more"));
        Add(Ev(env, pid, tile: "mode", slot: "more", type: "click"));
        Add(Ev(env, pid, tile: "mode", slot: "other", type: "click"));
        Add(Ev(env, pid, tile: "mode", slot: "click", type: "change", value: 1));
        Add(Ev(env, pid, tile: "mode", slot: "click", type: "tap"));

        int localFacing = 0;
        int caseIndex = 0;
        foreach (LJson frame in cases)
        {
            Check.False(env.Runtime.OnHookEvent(frame), $"rejection case {caseIndex} {frame.ToJsonString()}");
            if (frame is LObject fo && fo["provider"] is LString fps && fps.Value == pid)
                localFacing++;
            caseIndex++;
        }
        LObject dbg = env.DebugProvider(pid);
        Check.Eq(J.L(dbg["rejectedEvents"]!), localFacing, "provider rejectedEvents count");
        Check.Eq(J.L(env.Debug().Body["totalRejectedEvents"]!), cases.Count, "totalRejectedEvents count");
        Check.Eq(env.Runtime.EventSeq, baseSeq, "rejected frames consume no seq");
        Check.Eq(J.L(dbg["pendingEvents"]!), 0L, "rejected frames leave pending empty");
        Check.JsonEq(env.DebugSnapshot(), before, "rejected frames do not mutate snapshot");
        Check.Eq(J.L(dbg["eventEpoch"]!), 1L, "rejected frames keep eventEpoch");
        Check.True(env.Runtime.OnHookEvent(Ev(env, pid, row: "fan", slot: "main", type: "commit", value: 70)), "valid frame after rejections");
        Resp poll = env.Events(pid, "wait=0", "procA", 1);
        LArray evs = J.AsArr(poll.Body["events"], "events");
        Check.Eq(evs.Count, 1, "one event after rejections");
        Check.Eq(J.L(J.AsObj(evs[0], "e")["seq"]!), baseSeq + 1, "next accepted seq");
        Check.Eq(J.L(J.AsObj(evs[0], "e")["value"]!), 70L, "next accepted value 70");
    }

    private static void ToggleAndGlobalPendingQuota()
    {
        Check.Section("events: toggle authority & global 256 pending quota");
        using (var env = new Env(ttl: 30.0))
        {
            const string pid = "local.demo";
            Check.RespOk(env.Publish(pid, Fx.DemoManifest(), "procA", null), 201, "toggle publish");
            LObject snap0 = env.DebugSnapshot();
            Check.Eq(J.B(Fx.SnapTile(snap0, "power")["active"]!), false, "power initially false");
            Check.Eq(J.B(Fx.SnapTile(snap0, "mode")["active"]!), false, "mode initially false");
            Check.True(env.Runtime.OnHookEvent(Ev(env, pid, tile: "power", slot: "click", type: "click")), "power click1");
            Check.True(env.Runtime.OnHookEvent(Ev(env, pid, tile: "power", slot: "click", type: "click")), "power click2");
            Check.True(env.Runtime.OnHookEvent(Ev(env, pid, tile: "mode", slot: "click", type: "click")), "mode click");
            Check.Eq(J.B(Fx.SnapTile(env.DebugSnapshot(), "power")["active"]!), false, "clicks do not optimistically flip");
            Resp st = env.State(pid, env.StateBody(1, 1, null, J.O(("power", J.O(("active", true))))), "procA", 1);
            Check.RespOk(st, 200, "authoritative tile patch");
            Check.ArrStr(J.AsArr(st.Body["changed"], "changed"), ["tiles.power.active"], "tile patch changed");
            Check.Eq(J.B(Fx.SnapTile(env.DebugSnapshot(), "power")["active"]!), true, "power active after patch");
            Check.Eq(J.B(Fx.SnapTile(env.DebugSnapshot(), "mode")["active"]!), false, "mode still false");
            Resp poll = env.Events(pid, "wait=0", "procA", 1);
            Check.Eq(string.Join(",", J.AsArr(poll.Body["events"], "events").Items.Select(x => J.S(J.AsObj(x, "e")["type"]!))), "click,click,click", "toggle clicks queued as intent");
            Check.False(env.Runtime.OnHookEvent(Ev(env, pid, tile: "sync", slot: "click", type: "change", value: 1)), "action tile change rejected");
        }

        using (var env = new Env(ttl: 30.0))
        {
            const string pid = "local.many";
            var rows = new LArray();
            for (int i = 1; i <= 16; i++)
                rows.Add(Fx.FlexRow($"r{i}", new LArray().Add(Fx.Button("a")).Add(Fx.Button("b"))));
            Check.RespOk(env.Publish(pid, Fx.Manifest(rows), "procA", null), 201, "global quota publish");
            bool Send(string row, string slot) => env.Runtime.OnHookEvent(Ev(env, pid, row: row, slot: slot, type: "click"));
            for (int i = 1; i <= 7; i++)
            {
                for (int j = 0; j < 16; j++)
                {
                    Check.True(Send($"r{i}", "a"), "fill a");
                    Check.True(Send($"r{i}", "b"), "fill b");
                }
            }
            for (int j = 0; j < 16; j++)
                Check.True(Send("r8", "a"), "fill r8.a");
            for (int j = 0; j < 8; j++)
                Check.True(Send("r8", "b"), "fill r8.b");
            for (int j = 0; j < 8; j++)
                Check.True(Send("r9", "a"), "fill r9.a");
            LObject dbg = env.DebugProvider(pid);
            Check.Eq(env.Runtime.EventSeq, 256L, "global quota seq 256");
            Check.Eq(J.L(dbg["pendingDiscrete"]!), 256L, "global quota pending 256");
            Check.Eq(J.L(dbg["dropped"]!), 0L, "global quota dropped 0");
            Check.Eq(J.L(dbg["rejectedEvents"]!), 0L, "global quota rejected 0");

            Check.True(Send("r9", "a"), "global full same-slot accepted by evicting oldest");
            Check.Eq(env.Runtime.EventSeq, 257L, "same-slot evict seq 257");
            Check.Eq(J.L(env.DebugProvider(pid)["pendingDiscrete"]!), 256L, "same-slot evict pending 256");
            Check.Eq(J.L(env.DebugProvider(pid)["dropped"]!), 1L, "same-slot evict dropped 1");

            Check.False(Send("r10", "a"), "global full empty-slot drops incoming");
            Check.Eq(env.Runtime.EventSeq, 257L, "empty-slot drop consumes no seq");
            Check.Eq(J.L(env.DebugProvider(pid)["pendingDiscrete"]!), 256L, "empty-slot drop pending 256");
            Check.Eq(J.L(env.DebugProvider(pid)["dropped"]!), 2L, "empty-slot drop dropped 2");

            Check.True(Send("r1", "a"), "global full slot-at-cap evicts oldest");
            Check.Eq(env.Runtime.EventSeq, 258L, "slot-at-cap seq 258");
            Check.Eq(J.L(env.DebugProvider(pid)["pendingDiscrete"]!), 256L, "slot-at-cap pending 256");
            Check.Eq(J.L(env.DebugProvider(pid)["dropped"]!), 3L, "slot-at-cap dropped 3");
            Check.Eq(J.L(env.DebugProvider(pid)["rejectedEvents"]!), 0L, "quota eviction not rejectedEvents");
            Check.Eq(J.L(env.Debug().Body["totalRejectedEvents"]!), 0L, "quota eviction not totalRejected");

            Resp poll = env.Events(pid, "wait=0", "procA", 1);
            Check.RespOk(poll, 200, "global quota poll");
            LArray events = J.AsArr(poll.Body["events"], "events");
            Check.Eq(events.Count, 256, "global quota poll 256");
            long[] seqs = events.Items.Select(x => J.L(J.AsObj(x, "e")["seq"]!)).ToArray();
            Check.True(seqs.SequenceEqual(seqs.OrderBy(x => x)), "global quota events sorted by seq");
            Check.Eq(J.L(poll.Body["dropped"]!), 3L, "global quota poll dropped 3");
            Check.Eq(J.L(poll.Body["cursor"]!), 258L, "global quota poll cursor 258");
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (LJson node in events.Items)
            {
                LObject ev = J.AsObj(node, "e");
                string key = J.S(ev["row"]!) + "." + J.S(ev["slot"]!);
                counts[key] = counts.TryGetValue(key, out int c) ? c + 1 : 1;
            }
            for (int i = 1; i <= 7; i++)
            {
                Check.Eq(counts[$"r{i}.a"], 16, $"global quota r{i}.a count");
                Check.Eq(counts[$"r{i}.b"], 16, $"global quota r{i}.b count");
            }
            Check.Eq(counts["r8.a"], 16, "global quota r8.a count");
            Check.Eq(counts["r8.b"], 8, "global quota r8.b count");
            Check.Eq(counts["r9.a"], 8, "global quota r9.a count");
            Check.False(counts.ContainsKey("r10.a"), "global quota r10.a dropped");
            Check.Eq(J.L(env.DebugProvider(pid)["pendingDiscrete"]!), 0L, "global quota drained pending 0");
            Check.Eq(J.AsArr(env.Events(pid, "wait=0", "procA", 1).Body["events"], "events").Count, 0, "global quota second poll empty");
        }
    }
}
