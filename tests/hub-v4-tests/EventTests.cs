using System.Globalization;
using System.Text;
using System.Text.Json;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Runtime;
using WinControlBar.Hub.Core.Validation;

namespace HubV4Tests;

internal static class EventTests
{
    public static void Run()
    {
        EphemeralClickAndMore();
        ToggleAndSliderLane();
        EventSchemaAndAuthorityValidation();
        QueueFullReplayAndLru();
        PendingTimeoutAndTick();
        LifecycleClearsRuntimeWork();
        PollCursorAndAfterValidation();
    }

    private static object[] EventBlueprint() => new object[]
    {
        Vectors.Group("tile", "v4.action_tile",
            Vectors.Item("action", "action", "v4.button", 1, Vectors.ButtonProps())),
        Vectors.Group("split", "v4.split_tile",
            Vectors.Item("boost", "action", "v4.split_state_button", 1, Vectors.SplitProps())),
        Vectors.SliderWithState("sws"),
        Vectors.Group("trow", "v4.slider_row",
            Vectors.Item("duty", "main", "v4.slider", 1, Vectors.SliderProps(40)),
            Vectors.Item("trail", "trail", "v4.slider_trailing_button", 1, Vectors.TrailingProps(true))),
        Vectors.Group("crow", "v4.slider_row",
            Vectors.Item("duty", "main", "v4.slider", 1, Vectors.SliderProps(40)),
            Vectors.Item("trail", "trail", "v4.slider_trailing_button", 1, Vectors.TrailingProps(false))),
        Vectors.Group("misc", "v4.slider_row",
            Vectors.Item("duty", "main", "v4.slider", 1, Vectors.SliderProps(40)),
            Vectors.Item("lead", "lead", "v4.icon", 1, Vectors.IconProps()),
            Vectors.Item("value", "value", "v4.text", 1, Vectors.TextProps()),
            Vectors.Item("gap", "spacer", "v4.spacer", 1, Vectors.SpacerProps())),
    };

    private static Fixture EventFixture(double leaseTtl = 1000.0)
    {
        var fx = new Fixture(leaseTtl: leaseTtl, start: 100.0);
        fx.Deploy("ev", "fan.provider", 1, 0, EventBlueprint());
        T.Equal(fx.Register("fan.provider").StatusCode, 201, "event fixture register");
        fx.SetNow(100.0);
        return fx;
    }

    private static JsonElement[] EventList(HubHttpResponse poll) => J.A(T.Json(poll), "events");

    private static string Summary(JsonElement[] events) =>
        string.Join(",", events.Select(envelope =>
        {
            JsonElement ev = J.O(envelope, "event");
            string op = ev.TryGetProperty("opId", out JsonElement opValue) ? opValue.GetString() ?? "" : "-";
            string gesture = ev.TryGetProperty("gestureId", out JsonElement gestureValue)
                ? gestureValue.GetString() ?? ""
                : "-";
            string value = "-";
            if (ev.TryGetProperty("value", out JsonElement valueElement))
            {
                value = valueElement.ValueKind switch
                {
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Number => valueElement.GetDouble().ToString(CultureInfo.InvariantCulture),
                    _ => "?",
                };
            }
            return J.S(ev, "type") + ":" + op + ":" + gesture + ":" + value;
        }));

    private static void EphemeralClickAndMore()
    {
        using var fx = EventFixture();
        long seq0 = fx.Runtime.SnapshotSeq;
        byte[] snap0 = fx.Runtime.GetSnapshot(null).Body;

        HubHttpResponse click1 = fx.Ingress("fan.provider", Vectors.Click("tile", "action", "1:1"));
        T.Equal(click1.StatusCode, 200, "click accepted status");
        JsonElement c1 = T.Json(click1);
        T.Equal(J.KeyList(c1), "accepted,event,groupId,itemId,ok,opId,provider,seq,type",
            "click response closed set");
        T.Equal(J.B(c1, "ok"), true, "click ok");
        T.Equal(J.B(c1, "accepted"), true, "click accepted true");
        T.Equal(J.S(c1, "provider"), "fan.provider", "click provider");
        T.Equal(J.S(c1, "groupId"), "tile", "click groupId");
        T.Equal(J.S(c1, "itemId"), "action", "click itemId");
        T.Equal(J.S(c1, "type"), "click", "click type");
        T.Equal(J.S(c1, "opId"), "1:1", "click opId");
        T.Equal(J.I(c1, "seq"), 1L, "click event seq");
        JsonElement c1Event = J.O(c1, "event");
        T.Equal(J.KeyList(c1Event), "groupId,itemId,opId,schemaVersion,type", "click event closed set");
        T.Equal(J.I(c1Event, "schemaVersion"), 4L, "click event schemaVersion");
        T.Equal(J.S(c1Event, "type"), "click", "click event type");
        T.Equal(J.S(c1Event, "opId"), "1:1", "click event opId");
        T.Equal(J.S(c1Event, "groupId"), "tile", "click event groupId");
        T.Equal(J.S(c1Event, "itemId"), "action", "click event itemId");
        T.Equal(fx.Runtime.SnapshotSeq, seq0, "click does not bump snapshot seq");
        T.Check(fx.Runtime.GetSnapshot(null).Body.SequenceEqual(snap0), "click leaves snapshot unchanged");

        fx.SetNow(100.1);
        HubHttpResponse click2 = fx.Ingress("fan.provider", Vectors.Click("tile", "action", "1:2"));
        T.Equal(J.I(T.Json(click2), "seq"), 2L, "second click accepted repeatably");
        T.Equal(J.S(T.Json(click2), "opId"), "1:2", "second click opId");

        fx.SetNow(100.2);
        HubHttpResponse toggle = fx.Ingress("fan.provider", Vectors.Toggle("split", "boost", "1:3", true));
        T.Equal(toggle.StatusCode, 200, "split toggle accepted");
        JsonElement tDoc = T.Json(toggle);
        T.Equal(J.S(tDoc, "type"), "toggle", "split toggle type");
        T.Equal(J.I(tDoc, "seq"), 3L, "split toggle seq");
        JsonElement tEvent = J.O(tDoc, "event");
        T.Equal(J.KeyList(tEvent), "groupId,itemId,opId,schemaVersion,type,value", "toggle event closed set");
        T.Equal(J.B(tEvent, "value"), true, "toggle event value");
        JsonElement boostPending = J.O(Fixture.ItemIn(fx.Snap(), "split", "boost"), "pending");
        T.Equal(J.S(boostPending, "opId"), "1:3", "split pending opId");
        T.Equal(J.S(boostPending, "type"), "toggle", "split pending type");
        T.Equal(J.B(boostPending, "desired"), true, "split pending desired");
        T.Check(Math.Abs(J.D(boostPending, "deadline") - 110.2) < 1e-9, "split pending deadline");
        T.Equal(fx.Runtime.SnapshotSeq, seq0 + 1, "toggle bumps snapshot seq once");
        long seqAfterToggle = fx.Runtime.SnapshotSeq;

        fx.SetNow(100.3);
        HubHttpResponse more1 = fx.Ingress("fan.provider", Vectors.More("split", "boost", "1:4"));
        T.Equal(more1.StatusCode, 200, "more accepted while main pending");
        JsonElement m1 = T.Json(more1);
        T.Equal(J.KeyList(m1), "accepted,event,groupId,itemId,ok,opId,provider,seq,type", "more response keys");
        T.Equal(J.KeyList(J.O(m1, "event")), "groupId,itemId,opId,schemaVersion,type", "more event keys");
        T.Equal(J.S(J.O(m1, "event"), "type"), "more", "more event type");
        T.Equal(J.I(m1, "seq"), 4L, "more seq");
        T.Equal(fx.Runtime.SnapshotSeq, seqAfterToggle, "more does not bump snapshot seq");
        fx.SetNow(100.4);
        HubHttpResponse more2 = fx.Ingress("fan.provider", Vectors.More("split", "boost", "1:5"));
        T.Equal(J.I(T.Json(more2), "seq"), 5L, "second more seq");
        T.Equal(J.S(J.O(Fixture.ItemIn(fx.Snap(), "split", "boost"), "pending"), "opId"), "1:3",
            "more never creates or replaces pending");

        T.ExpectError(fx.Ingress("fan.provider", Vectors.Click("split", "boost", "1:6")), 409,
            "unsupported_event", "click on split rejected");
        T.ExpectError(fx.Ingress("fan.provider", Vectors.More("tile", "action", "1:7")), 409,
            "unsupported_event", "more on plain button rejected");
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Click("sws", "wifi", "1:8")), 409,
            "unsupported_event", "click on state_button rejected");
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Click("trow", "trail", "1:9")), 409,
            "unsupported_event", "click on trailing toggle rejected");
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("tile", "action", "1:10", true)), 409,
            "unsupported_event", "toggle on button rejected");
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("sws", "duty", "1:11", true)), 409,
            "unsupported_event", "toggle on slider rejected");
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Change("trow", "trail", "g1", 40)), 409,
            "unsupported_event", "change on trailing button rejected");
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Commit("tile", "action", "g1", 40, "1:12")), 409,
            "unsupported_event", "commit on button rejected");

        HubHttpResponse trailClick = fx.Ingress("fan.provider", Vectors.Click("crow", "trail", "1:13"));
        T.Equal(trailClick.StatusCode, 200, "click on click-mode trailing button accepted");
        T.Equal(J.I(T.Json(trailClick), "seq"), 6L, "trailing click seq");

        // Ack main; moreEnabled is App-owned static, so only the main toggle stays available.
        HubHttpResponse ack = fx.Patch("fan.provider", "split", Vectors.SplitItem(2, true, ack: "1:3"));
        T.Equal(J.S(T.Json(ack), "result"), "acked", "split toggle acked");
        T.Equal(J.B(T.Json(ack), "acked"), true, "split ack response flag");
        T.Check(T.Json(ack).GetProperty("pending").ValueKind == JsonValueKind.Null, "split ack pending null");
        HubHttpResponse mainAgain = fx.Ingress("fan.provider", Vectors.Toggle("split", "boost", "1:15", false));
        T.Equal(mainAgain.StatusCode, 200, "main toggle accepted after ack");
        T.Equal(J.B(J.O(T.Json(mainAgain), "event"), "value"), false, "main toggle value false");

        HubHttpResponse disableButton = fx.Patch("fan.provider", "tile",
            Vectors.Item("action", "action", "v4.button", 2,
                Vectors.With(Vectors.ButtonProps(), ("enabled", false))));
        T.Equal(J.S(T.Json(disableButton), "result"), "accepted", "button disabled via patch");
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "1:16")), 409,
            "disabled", "click on disabled button rejected");

        JsonElement[] events = EventList(fx.Poll("fan.provider"));
        T.Equal(Summary(events),
            "click:1:1:-:-,click:1:2:-:-,toggle:1:3:-:true,more:1:4:-:-,more:1:5:-:-,click:1:13:-:-,toggle:1:15:-:false",
            "ephemeral and split event queue order");
        T.Equal(string.Join(",", events.Select(e => J.I(e, "seq"))), "1,2,3,4,5,6,7", "queue seqs contiguous");
        T.Equal(J.KeyList(events[0]), "event,provider,seq,ts", "event envelope closed set");
        JsonElement click2Envelope = events.First(e => J.S(J.O(e, "event"), "opId") == "1:2");
        T.Check(Math.Abs(J.D(click2Envelope, "ts") - 100.1) < 1e-9, "envelope ts is acceptance clock time");
        T.Equal(J.S(click2Envelope, "provider"), "fan.provider", "envelope provider id");
        JsonElement emptyPoll = T.Json(fx.Poll("fan.provider"));
        T.Equal(J.A(emptyPoll, "events").Length, 0, "poll drains queue");
        T.Check(emptyPoll.GetProperty("cursor").ValueKind == JsonValueKind.Null, "empty poll cursor null");

        // Rejected click never consumed opId 1:16.
        fx.Patch("fan.provider", "split", Vectors.SplitItem(4, true));
        fx.Patch("fan.provider", "tile", Vectors.Item("action", "action", "v4.button", 3, Vectors.ButtonProps()));
        T.Equal(fx.Ingress("fan.provider", Vectors.More("split", "boost", "1:14")).StatusCode, 200,
            "more accepted after ack");
        T.Equal(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "1:16")).StatusCode, 200,
            "rejected click opId reusable");
        T.Equal(Summary(EventList(fx.Poll("fan.provider"))), "more:1:14:-:-,click:1:16:-:-",
            "more and reused click queued after restoring state");

        // moreEnabled=false comes from the App-owned blueprint, not from a Provider patch.
        using var noMore = new Fixture(leaseTtl: 1000.0, start: 100.0);
        noMore.Deploy("no-more", "fan.provider", 1, 0, new object[]
        {
            Vectors.Group("split", "v4.split_tile",
                Vectors.Item("boost", "action", "v4.split_state_button", 1,
                    Vectors.With(Vectors.SplitProps(), ("moreEnabled", false)))),
        });
        noMore.Register("fan.provider");
        T.ExpectError(noMore.Ingress("fan.provider", Vectors.More("split", "boost", "nm:1")), 409,
            "disabled", "more with blueprint moreEnabled=false rejected");
        HubHttpResponse noMoreToggle = noMore.Ingress("fan.provider", Vectors.Toggle("split", "boost", "nm:2", true));
        T.Equal(noMoreToggle.StatusCode, 200, "main toggle allowed when only moreEnabled=false");
        T.Equal(Summary(EventList(noMore.Poll("fan.provider"))), "toggle:nm:2:-:true",
            "only main toggle queued when moreEnabled=false");
    }

    private static void ToggleAndSliderLane()
    {
        using (var fx = EventFixture())
        {
            long seqStart = fx.Runtime.SnapshotSeq;
            fx.SetNow(100.0);
            HubHttpResponse noChange = fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "same:1", false));
            T.ExpectError(noChange, 409, "no_change", "toggle desired equals current checked");
            T.Equal(fx.Runtime.SnapshotSeq, seqStart, "no_change does not bump snapshot seq");
            T.Equal(EventList(fx.Poll("fan.provider")).Length, 0, "no_change enqueues nothing");

            fx.SetNow(100.0);
            HubHttpResponse accepted = fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "same:1", true));
            T.Equal(accepted.StatusCode, 200, "toggle accepted with opId reused after no_change");
            T.Equal(J.I(T.Json(accepted), "seq"), 1L, "first accepted toggle seq");
            T.Equal(fx.Runtime.SnapshotSeq, seqStart + 1, "toggle bumps snapshot seq");
            JsonElement pending = J.O(Fixture.ItemIn(fx.Snap(), "sws", "wifi"), "pending");
            T.Equal(J.KeyList(pending), "deadline,desired,opId,type", "pending closed set");
            T.Equal(J.S(pending, "opId"), "same:1", "pending opId same:1");
            T.Equal(J.B(pending, "desired"), true, "pending desired true");
            T.Check(Math.Abs(J.D(pending, "deadline") - 110.0) < 1e-9, "pending deadline now+10");

            T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "other:1", false)), 409,
                "pending", "second toggle while pending rejected");
            HubHttpResponse ack = fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(2, true, ack: "same:1"));
            T.Equal(J.S(T.Json(ack), "result"), "acked", "toggle acked via patch");

            HubHttpResponse trailing = fx.Ingress("fan.provider", Vectors.Toggle("trow", "trail", "tt:1", true));
            T.Equal(trailing.StatusCode, 200, "toggle on trailing toggle accepted");
            T.Equal(J.S(J.O(T.Json(trailing), "event"), "type"), "toggle", "trailing toggle event type");
            T.Equal(J.B(J.O(T.Json(trailing), "event"), "value"), true, "trailing toggle value");
            HubHttpResponse trailingAck = fx.Patch("fan.provider", "trow",
                Vectors.Item("trail", "trail", "v4.slider_trailing_button", 2,
                    Vectors.TrailingProps(true, true), ack: "tt:1"));
            T.Equal(J.S(T.Json(trailingAck), "result"), "acked", "trailing toggle acked");

            T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("trow", "trail", "tt:2", true)), 409,
                "no_change", "trailing toggle no_change when already checked");
            HubHttpResponse trailingOff = fx.Ingress("fan.provider", Vectors.Toggle("trow", "trail", "tt:2", false));
            T.Equal(trailingOff.StatusCode, 200, "trailing toggle opId reusable after no_change");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("crow", "trail", "tc:1", true)), 409,
                "unsupported_event", "toggle on trailing click mode rejected");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("sws", "duty", "ts:1", true)), 409,
                "unsupported_event", "toggle on slider rejected");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("tile", "action", "tb:1", true)), 409,
                "unsupported_event", "toggle on button rejected");

            JsonElement[] toggles = EventList(fx.Poll("fan.provider"));
            T.Equal(Summary(toggles), "toggle:same:1:-:true,toggle:tt:1:-:true,toggle:tt:2:-:false",
                "toggle event stream order and payloads");
        }

        using (var fx = EventFixture())
        {
            fx.SetNow(100.0);
            long seqStart = fx.Runtime.SnapshotSeq;
            HubHttpResponse c1 = fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "g1", 10));
            T.Equal(c1.StatusCode, 200, "slider change accepted");
            JsonElement c1Doc = T.Json(c1);
            T.Equal(J.KeyList(c1Doc), "accepted,event,groupId,itemId,ok,provider,seq,type",
                "change response closed set without opId");
            JsonElement c1Event = J.O(c1Doc, "event");
            T.Equal(J.KeyList(c1Event), "gestureId,groupId,itemId,schemaVersion,type,value",
                "change event closed set");
            T.Equal(J.D(c1Event, "value"), 10.0, "change event value");
            T.Equal(J.S(c1Event, "gestureId"), "g1", "change gestureId");
            T.Check(!c1Event.TryGetProperty("opId", out _), "change has no opId");
            T.Equal(fx.Runtime.SnapshotSeq, seqStart, "change does not bump snapshot seq");
            T.Check(!Fixture.ItemIn(fx.Snap(), "sws", "duty").TryGetProperty("pending", out _),
                "change does not create pending");
            T.Equal(J.D(J.O(Fixture.ItemIn(fx.Snap(), "sws", "duty"), "props"), "value"), 40.0,
                "change does not alter authoritative value");

            fx.SetNow(100.1);
            T.Equal(J.I(T.Json(fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "g1", 20))), "seq"), 2L,
                "second change seq");
            fx.SetNow(100.2);
            T.Equal(J.I(T.Json(fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "g1", 25))), "seq"), 3L,
                "third change seq");
            fx.SetNow(100.3);
            T.Equal(J.I(T.Json(fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "g2", 30))), "seq"), 4L,
                "second gesture change seq");

            fx.SetNow(100.3);
            HubHttpResponse commit = fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "g1", 25, "c:1"));
            T.Equal(commit.StatusCode, 200, "commit accepted");
            JsonElement commitDoc = T.Json(commit);
            T.Equal(J.KeyList(commitDoc), "accepted,event,groupId,itemId,ok,opId,provider,seq,type",
                "commit response closed set");
            JsonElement commitEvent = J.O(commitDoc, "event");
            T.Equal(J.KeyList(commitEvent), "gestureId,groupId,itemId,opId,schemaVersion,type,value",
                "commit event closed set");
            T.Equal(J.S(commitEvent, "type"), "commit", "commit event type");
            T.Equal(J.I(commitDoc, "seq"), 5L, "commit seq");
            T.Equal(J.D(commitEvent, "value"), 25.0, "commit event value");
            JsonElement dutyPending = J.O(Fixture.ItemIn(fx.Snap(), "sws", "duty"), "pending");
            T.Equal(J.S(dutyPending, "opId"), "c:1", "commit pending opId");
            T.Equal(J.S(dutyPending, "type"), "commit", "commit pending type");
            T.Equal(J.D(dutyPending, "desired"), 25.0, "commit pending desired");
            T.Check(Math.Abs(J.D(dutyPending, "deadline") - 110.3) < 1e-9, "commit pending deadline");
            T.Equal(fx.Runtime.SnapshotSeq, seqStart + 1, "commit bumps snapshot seq once");
            T.Equal(J.D(J.O(Fixture.ItemIn(fx.Snap(), "sws", "duty"), "props"), "value"), 40.0,
                "commit awaits provider ack before authoritative value changes");

            T.ExpectError(fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "g2", 30, "c:2")), 409,
                "pending", "second commit while pending rejected");
            fx.SetNow(100.4);
            T.Equal(J.I(T.Json(fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "g3", 35))), "seq"), 6L,
                "post-commit preview seq");
            fx.SetNow(100.45);
            T.Equal(J.I(T.Json(fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "g3", 40))), "seq"), 7L,
                "coalesced post-commit preview seq");

            HubHttpResponse poll = fx.Poll("fan.provider");
            JsonElement[] laneEvents = EventList(poll);
            T.Equal(Summary(laneEvents), "change:-:g2:30,commit:c:1:g1:25,change:-:g3:40",
                "lane order: earlier gesture preview, pinned commit, later gesture preview");
            T.Equal(string.Join(",", laneEvents.Select(e => J.I(e, "seq"))), "4,5,7", "lane envelopes keep latest seq");
            T.Equal(J.I(T.Json(poll), "cursor"), 7L, "poll cursor is last envelope seq");
            T.Equal(J.KeyList(T.Json(poll)),
                "cursor,events,leaseEpoch,leaseExpiresAt,leaseTtlSec", "poll response closed set");
            JsonElement pollAgain = T.Json(fx.Poll("fan.provider"));
            T.Equal(J.A(pollAgain, "events").Length, 0, "lane drained by poll");
            T.Check(pollAgain.GetProperty("cursor").ValueKind == JsonValueKind.Null, "drained cursor null");

            HubHttpResponse ackCommit = fx.Patch("fan.provider", "sws",
                Vectors.Item("duty", "main", "v4.slider", 2, Vectors.SliderProps(25), ack: "c:1"));
            T.Equal(J.S(T.Json(ackCommit), "result"), "acked", "commit acked by authoritative patch");
            JsonElement dutySnap = Fixture.ItemIn(fx.Snap(), "sws", "duty");
            T.Equal(J.I(dutySnap, "stateRev"), 2L, "slider stateRev after ack");
            T.Equal(J.S(dutySnap, "ackOpId"), "c:1", "slider ackOpId");
            T.Equal(J.D(J.O(dutySnap, "props"), "value"), 25.0, "slider authoritative value after ack");
            T.Check(!dutySnap.TryGetProperty("pending", out _), "slider pending cleared after ack");

            fx.SetNow(101.0);
            HubHttpResponse reusedCommit = fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "g2", 30, "c:2"));
            T.Equal(reusedCommit.StatusCode, 200, "rejected commit opId reusable after ack");
            T.Equal(J.I(T.Json(reusedCommit), "seq"), 8L, "reused commit seq");
            fx.SetNow(101.1);
            HubHttpResponse lateChange = fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "g4", 95));
            T.Equal(J.I(T.Json(lateChange), "seq"), 9L, "late change seq");
            JsonElement[] secondLane = EventList(fx.Poll("fan.provider"));
            T.Equal(Summary(secondLane), "commit:c:2:g2:30,change:-:g4:95", "commit stays ahead of later change");

            HubHttpResponse ackSecond = fx.Patch("fan.provider", "sws",
                Vectors.Item("duty", "main", "v4.slider", 3, Vectors.SliderProps(30), ack: "c:2"));
            T.Equal(J.S(T.Json(ackSecond), "result"), "acked", "second commit acked");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "g5", 37, "c:3")), 422,
                "not_quantized", "commit not quantized rejected");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "g5", 105, "c:3")), 422,
                "value_out_of_range", "commit out of range rejected");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "g5", 42)), 422,
                "not_quantized", "change not quantized rejected");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "g6", 120)), 422,
                "value_out_of_range", "change out of range rejected");
            HubHttpResponse commitReused = fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "g5", 35, "c:3"));
            T.Equal(commitReused.StatusCode, 200, "value-rejected commit opId reusable");
            T.Equal(J.S(J.O(Fixture.ItemIn(fx.Snap(), "sws", "duty"), "pending"), "opId"), "c:3",
                "reused commit creates pending");

            T.ExpectError(fx.Ingress("fan.provider", Vectors.Change("sws", "wifi", "g", 40)), 409,
                "unsupported_event", "change on state_button unsupported");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Commit("sws", "wifi", "g", 40, "c:9")), 409,
                "unsupported_event", "commit on state_button unsupported");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Change("tile", "action", "g", 40)), 409,
                "unsupported_event", "change on button unsupported");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Commit("tile", "action", "g", 40, "c:9")), 409,
                "unsupported_event", "commit on button unsupported");
        }
    }

    private static void EventSchemaAndAuthorityValidation()
    {
        using var fx = EventFixture();
        fx.SetNow(100.0);

        void Raw(string name, string provider, byte[] raw, int status, string code, string? path = null)
        {
            HubHttpResponse response = fx.IngressRaw(provider, raw);
            T.ExpectError(response, status, code, name);
            if (path is not null)
                T.Equal(J.S(T.Error(response), "path"), path, name + " path");
        }

        static byte[] U(string text) => Encoding.UTF8.GetBytes(text);
        Raw("unknown top field", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"tile\",\"itemId\":\"action\",\"opId\":\"v:1\",\"extra\":true}"),
            422, "unknown_field", "$.extra");
        Raw("click missing opId", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"tile\",\"itemId\":\"action\"}"),
            422, "missing_field", "$.opId");
        Raw("click with value", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"tile\",\"itemId\":\"action\",\"opId\":\"v:1\",\"value\":true}"),
            422, "unknown_field", "$.value");
        Raw("toggle missing value", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"toggle\",\"groupId\":\"sws\",\"itemId\":\"wifi\",\"opId\":\"v:2\"}"),
            422, "missing_field", "$.value");
        Raw("toggle wrong value type", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"toggle\",\"groupId\":\"sws\",\"itemId\":\"wifi\",\"opId\":\"v:2\",\"value\":1}"),
            422, "invalid_type", "$.value");
        Raw("change with opId", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"change\",\"groupId\":\"sws\",\"itemId\":\"duty\",\"gestureId\":\"g\",\"value\":40,\"opId\":\"v:3\"}"),
            422, "unknown_field", "$.opId");
        Raw("commit missing gestureId", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"commit\",\"groupId\":\"sws\",\"itemId\":\"duty\",\"opId\":\"v:4\",\"value\":40}"),
            422, "missing_field", "$.gestureId");
        Raw("unknown event type", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"hold\",\"groupId\":\"sws\",\"itemId\":\"wifi\",\"opId\":\"v:5\",\"value\":true}"),
            422, "invalid_enum", "$.type");
        Raw("schemaVersion 3", "fan.provider",
            U("{\"schemaVersion\":3,\"type\":\"click\",\"groupId\":\"tile\",\"itemId\":\"action\",\"opId\":\"v:6\"}"),
            422, "invalid_version", "$.schemaVersion");
        Raw("schemaVersion string", "fan.provider",
            U("{\"schemaVersion\":\"4\",\"type\":\"click\",\"groupId\":\"tile\",\"itemId\":\"action\",\"opId\":\"v:6\"}"),
            422, "invalid_version", "$.schemaVersion");
        Raw("bad groupId", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"Bad\",\"itemId\":\"action\",\"opId\":\"v:7\"}"),
            422, "invalid_id", "$.groupId");
        Raw("empty itemId", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"tile\",\"itemId\":\"\",\"opId\":\"v:7\"}"),
            422, "invalid_id", "$.itemId");
        Raw("opId with space", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"tile\",\"itemId\":\"action\",\"opId\":\"bad id\"}"),
            422, "invalid_text", "$.opId");
        Raw("opId too long", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"tile\",\"itemId\":\"action\",\"opId\":\"" +
              new string('x', 65) + "\"}"),
            422, "invalid_text", "$.opId");
        Raw("gestureId bad char", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"change\",\"groupId\":\"sws\",\"itemId\":\"duty\",\"gestureId\":\"g/1\",\"value\":40}"),
            422, "invalid_text", "$.gestureId");
        Raw("change string value", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"change\",\"groupId\":\"sws\",\"itemId\":\"duty\",\"gestureId\":\"g1\",\"value\":\"5\"}"),
            422, "invalid_number", "$.value");
        Raw("change huge value", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"change\",\"groupId\":\"sws\",\"itemId\":\"duty\",\"gestureId\":\"g1\",\"value\":1000000001}"),
            422, "invalid_number", "$.value");
        Raw("duplicate key", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"tile\",\"itemId\":\"action\",\"opId\":\"v:8\",\"opId\":\"v:9\"}"),
            422, "duplicate_key", "$.opId");
        Raw("NaN value", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"toggle\",\"groupId\":\"sws\",\"itemId\":\"wifi\",\"opId\":\"v:10\",\"value\":NaN}"),
            422, "non_finite_number", "$");
        Raw("malformed json", "fan.provider", U("{"), 422, "invalid_json", "$");
        Raw("empty body", "fan.provider", Array.Empty<byte>(), 422, "invalid_json", "$");
        Raw("trailing data", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"tile\",\"itemId\":\"action\",\"opId\":\"v:11\"} {}"),
            422, "invalid_json", "$");
        Raw("BOM prefix", "fan.provider",
            U("\uFEFF" + "{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"tile\",\"itemId\":\"action\",\"opId\":\"v:12\"}"),
            422, "invalid_json", "$");
        Raw("invalid utf8", "fan.provider", new byte[] { 0xff, 0xfe }, 422, "invalid_json", "$");
        Raw("oversize body", "fan.provider", new byte[ControlV4Validator.MaxFrameBytes + 1],
            413, "frame_too_large", "$");

        byte[] validClick = Vectors.Bytes(Vectors.Click("tile", "action", "p:1"));
        Raw("invalid provider id", "Bad Id", validClick, 422, "invalid_provider_id");
        Raw("invalid provider id precedes body", "Bad Id", U("{"), 422, "invalid_provider_id");
        Raw("body parse precedes provider lookup", "ghost.provider", U("{"), 422, "invalid_json", "$");
        Raw("unknown provider", "ghost.provider", validClick, 404, "unknown_provider");

        fx.Deploy("cold-dep", "cold.provider", 1, 0,
            new object[] { Vectors.ActionTile("coldtile") }, "Cold", 200);
        T.Equal(fx.Register("lonely.provider").StatusCode, 201, "register lonely provider");
        Raw("deployed unregistered provider", "cold.provider",
            Vectors.Bytes(Vectors.Click("coldtile", "action", "p:2")), 404, "unknown_provider");
        Raw("registered undeployed provider", "lonely.provider", validClick, 404, "group_not_deployed");
        Raw("unknown group", "fan.provider", Vectors.Bytes(Vectors.Click("nope", "action", "p:3")),
            404, "group_not_deployed");
        Raw("group of another provider", "fan.provider",
            Vectors.Bytes(Vectors.Click("coldtile", "action", "p:4")), 404, "group_not_deployed");
        Raw("unknown item", "fan.provider", Vectors.Bytes(Vectors.Click("tile", "ghost", "p:5")),
            404, "unknown_item");
        Raw("schema precedes unknown item", "fan.provider",
            U("{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"tile\",\"itemId\":\"ghost\"}"),
            422, "missing_field", "$.opId");

        fx.SetNow(100.0);
        byte[] frozen = fx.Runtime.GetSnapshot(null).Body;
        long frozenSeq = fx.Runtime.SnapshotSeq;

        HubHttpResponse[] unsupported =
        {
            fx.Ingress("fan.provider", Vectors.Toggle("sws", "duty", "u:1", true)),
            fx.Ingress("fan.provider", Vectors.Toggle("tile", "action", "u:2", true)),
            fx.Ingress("fan.provider", Vectors.More("tile", "action", "u:3")),
            fx.Ingress("fan.provider", Vectors.Click("split", "boost", "u:4")),
            fx.Ingress("fan.provider", Vectors.Change("tile", "action", "ug", 40)),
            fx.Ingress("fan.provider", Vectors.Commit("tile", "action", "ug", 40, "u:5")),
            fx.Ingress("fan.provider", Vectors.Change("sws", "wifi", "ug", 40)),
            fx.Ingress("fan.provider", Vectors.Toggle("misc", "gap", "u:6", true)),
            fx.Ingress("fan.provider", Vectors.Click("misc", "value", "u:7")),
            fx.Ingress("fan.provider", Vectors.Commit("sws", "wifi", "ug", 40, "u:8")),
        };
        foreach (HubHttpResponse response in unsupported)
            T.ExpectError(response, 409, "unsupported_event", "unsupported kind/type combination");
        T.Check(fx.Runtime.GetSnapshot(null).Body.SequenceEqual(frozen), "unsupported events leave snapshot");
        T.Equal(fx.Runtime.SnapshotSeq, frozenSeq, "unsupported events leave seq");

        T.ExpectError(fx.Ingress("fan.provider", Vectors.More("tile", "action", "u:reuse")), 409,
            "unsupported_event", "rejected more on button does not consume opId");
        HubHttpResponse reused = fx.Ingress("fan.provider", Vectors.Click("tile", "action", "u:reuse"));
        T.Equal(reused.StatusCode, 200, "rejected opId reused for valid click");
        T.Equal(J.I(T.Json(reused), "seq"), 1L, "only accepted event consumed event seq");
        T.Equal(fx.Runtime.SnapshotSeq, frozenSeq, "accepted ephemeral click leaves snapshot seq");
        JsonElement[] acceptedEvents = EventList(fx.Poll("fan.provider"));
        T.Equal(Summary(acceptedEvents), "click:u:reuse:-:-", "single accepted event queued");
        T.Check(fx.Runtime.GetSnapshot(null).Body.SequenceEqual(frozen), "poll drain leaves snapshot unchanged");

        // Item-level authority rejections: disabled, busy, offline.
        fx.Patch("fan.provider", "sws", Vectors.Item("wifi", "state", "v4.state_button", 2,
            Vectors.With(Vectors.StateButtonProps(), ("enabled", false))));
        long seqDisabled = fx.Runtime.SnapshotSeq;
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "st:1", true)), 409,
            "disabled", "toggle on disabled state button rejected");
        T.Equal(fx.Runtime.SnapshotSeq, seqDisabled, "disabled rejection leaves seq");
        T.Check(!Fixture.ItemIn(fx.Snap(), "sws", "wifi").TryGetProperty("pending", out _),
            "disabled rejection leaves no pending");
        fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(3, false));
        T.Equal(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "st:1", true)).StatusCode, 200,
            "disabled rejection does not consume opId");
        fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(4, true, ack: "st:1"));
        fx.Patch("fan.provider", "sws", Vectors.Item("wifi", "state", "v4.state_button", 5,
            Vectors.With(Vectors.StateButtonProps(true), ("busy", true))));
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "st:2", false)), 409,
            "busy", "toggle on busy item rejected");
        fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(6, true));
        fx.Patch("fan.provider", "sws", Vectors.Item("wifi", "state", "v4.state_button", 7,
            Vectors.With(Vectors.StateButtonProps(true), ("status", "offline"))));
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "st:2", false)), 409,
            "offline", "toggle on offline status item rejected");
        fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(8, true));
        T.Equal(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "st:2", false)).StatusCode, 200,
            "busy/offline rejection does not consume opId");
        fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(9, false, ack: "st:2"));

        fx.Patch("fan.provider", "tile", Vectors.Item("action", "action", "v4.button", 2,
            Vectors.With(Vectors.ButtonProps(), ("enabled", false))));
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "bt:1")), 409,
            "disabled", "click disabled button rejected");
        fx.Patch("fan.provider", "tile", Vectors.ButtonItem(3));
        T.Equal(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "bt:1")).StatusCode, 200,
            "disabled click opId reusable");

        fx.Patch("fan.provider", "sws", Vectors.Item("duty", "main", "v4.slider", 2, Vectors.SliderProps(40, true)));
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "sg", 40)), 409,
            "busy", "change on busy slider rejected");
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "sg", 40, "sl:1")), 409,
            "busy", "commit on busy slider rejected");
        fx.Patch("fan.provider", "sws", Vectors.Item("duty", "main", "v4.slider", 3, Vectors.SliderProps(40)));
        fx.Patch("fan.provider", "sws", Vectors.Item("duty", "main", "v4.slider", 4,
            Vectors.With(Vectors.SliderProps(40), ("enabled", false))));
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "sg", 40)), 409,
            "disabled", "change on disabled slider rejected");
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "sg", 40, "sl:1")), 409,
            "disabled", "commit on disabled slider rejected");
        fx.Patch("fan.provider", "sws", Vectors.Item("duty", "main", "v4.slider", 5, Vectors.SliderProps(40)));
        fx.Patch("fan.provider", "sws", Vectors.Item("duty", "main", "v4.slider", 6,
            Vectors.With(Vectors.SliderProps(40), ("status", "offline"))));
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "sg", 40)), 409,
            "offline", "change on offline slider rejected");
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "sg", 40, "sl:1")), 409,
            "offline", "commit on offline slider rejected");
        fx.Patch("fan.provider", "sws", Vectors.Item("duty", "main", "v4.slider", 7, Vectors.SliderProps(40)));
        T.Equal(fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "sg", 40, "sl:1")).StatusCode, 200,
            "slider rejection does not consume opId");

        // Provider offline rejection does not consume opId.
        fx.Poll("fan.provider");
        fx.Online("fan.provider", "{\"online\":false}");
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "off:1")), 409,
            "provider_offline", "ingress while provider offline rejected");
        fx.Online("fan.provider", "{\"online\":true}");
        T.Equal(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "off:1")).StatusCode, 200,
            "offline rejection does not consume opId");

        // Invisible items reject all interaction with not_visible.
        using var hidden = new Fixture(leaseTtl: 1000.0, start: 100.0);
        hidden.Deploy("hidden", "fan.provider", 1, 0, new object[]
        {
            Vectors.Group("sws", "v4.slider_with_state",
                Vectors.Item("duty", "main", "v4.slider", 1,
                    Vectors.With(Vectors.SliderProps(), ("visible", false))),
                Vectors.Item("wifi", "state", "v4.state_button", 1,
                    Vectors.With(Vectors.StateButtonProps(), ("visible", false)))),
            Vectors.Group("tile", "v4.action_tile",
                Vectors.Item("action", "action", "v4.button", 1,
                    Vectors.With(Vectors.ButtonProps(), ("visible", false)))),
        });
        hidden.Register("fan.provider");
        long hiddenSeq = hidden.Runtime.SnapshotSeq;
        T.ExpectError(hidden.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "h:1", true)), 409,
            "not_visible", "toggle hidden state button rejected");
        T.ExpectError(hidden.Ingress("fan.provider", Vectors.Click("tile", "action", "h:2")), 409,
            "not_visible", "click hidden button rejected");
        T.ExpectError(hidden.Ingress("fan.provider", Vectors.Change("sws", "duty", "hg", 45)), 409,
            "not_visible", "change hidden slider rejected");
        T.ExpectError(hidden.Ingress("fan.provider", Vectors.Commit("sws", "duty", "hg", 45, "h:3")), 409,
            "not_visible", "commit hidden slider rejected");
        T.Equal(hidden.Runtime.SnapshotSeq, hiddenSeq, "hidden rejections leave seq unchanged");
    }

    private static void QueueFullReplayAndLru()
    {
        using (var fx = EventFixture())
        {
            fx.SetNow(100.0);
            T.Equal(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "r:1")).StatusCode, 200,
                "replay setup click accepted");
            HubHttpResponse replayClick = fx.Ingress("fan.provider", Vectors.Click("tile", "action", "r:1"));
            T.ExpectError(replayClick, 409, "replay", "duplicate click opId replay");
            T.Equal(J.S(T.Error(replayClick), "opId"), "r:1", "replay error carries opId");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.More("tile", "action", "r:1")), 409, "replay",
                "replay wins over unsupported_event authority check");

            T.Equal(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "r:2", true)).StatusCode, 200,
                "toggle r:2 accepted");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "r:2", true)), 409, "replay",
                "pending toggle replay rejected");
            T.Equal(J.S(J.O(Fixture.ItemIn(fx.Snap(), "sws", "wifi"), "pending"), "opId"), "r:2",
                "replay leaves pending untouched");
            fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(2, true, ack: "r:2"));
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "r:2", true)), 409, "replay",
                "replay after ack rejected");
            fx.SetNow(101.0);
            fx.Online("fan.provider", "{\"online\":false}");
            fx.SetNow(102.0);
            fx.Online("fan.provider", "{\"online\":true}");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "r:2", true)), 409, "replay",
                "replay after reconnect rejected");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "r:1")), 409, "replay",
                "click replay after reconnect rejected");
            T.Equal(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "r:3")).StatusCode, 200,
                "fresh opId accepted after reconnect");
            T.Equal(string.Join(",", EventList(fx.Poll("fan.provider")).Select(e => J.S(J.O(e, "event"), "opId"))),
                "r:3", "offline cleared earlier queue; only post-reconnect event remains");
        }

        using (var fx = EventFixture())
        {
            fx.SetNow(100.0);
            int failures = 0;
            for (int i = 0; i < 1024; i++)
            {
                if (fx.Ingress("fan.provider", Vectors.Click("tile", "action", "q:" + i)).StatusCode != 200)
                    failures++;
            }
            T.Equal(failures, 0, "1024 clicks accepted into empty queue");
            byte[] snapBefore = fx.Runtime.GetSnapshot(null).Body;
            long seqBefore = fx.Runtime.SnapshotSeq;
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "q:0")), 409, "replay",
                "replay check precedes queue-full check");
            T.Check(fx.Runtime.GetSnapshot(null).Body.SequenceEqual(snapBefore), "replay at full queue leaves snapshot");
            T.Equal(fx.Runtime.SnapshotSeq, seqBefore, "replay at full queue leaves seq");

            HubHttpResponse fullClick = fx.Ingress("fan.provider", Vectors.Click("tile", "action", "full:1"));
            T.ExpectError(fullClick, 429, "event_queue_full", "click when queue full");
            T.Equal(J.I(T.Error(fullClick), "limit"), 1024L, "event_queue_full error limit");
            T.Check(fullClick.Headers is not null &&
                    fullClick.Headers.TryGetValue("Retry-After", out string? retryAfter) && retryAfter == "1",
                "event_queue_full carries Retry-After 1");
            T.Check(J.S(T.Error(fullClick), "message").Length > 0, "event_queue_full has message");
            T.Check(T.Error(fullClick).TryGetProperty("path", out _) == false, "event_queue_full has no path");

            T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "full:2", true)), 429,
                "event_queue_full", "toggle when queue full");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.More("split", "boost", "full:3")), 429,
                "event_queue_full", "more when queue full");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "gfull", 45)), 429,
                "event_queue_full", "change when queue full");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "gfull", 45, "full:4")), 429,
                "event_queue_full", "commit when queue full");
            T.Check(fx.Runtime.GetSnapshot(null).Body.SequenceEqual(snapBefore), "queue-full rejections leave snapshot");
            T.Equal(fx.Runtime.SnapshotSeq, seqBefore, "queue-full rejections leave seq");
            T.Check(!Fixture.ItemIn(fx.Snap(), "sws", "wifi").TryGetProperty("pending", out _),
                "queue-full toggle creates no pending");
            T.Check(!Fixture.ItemIn(fx.Snap(), "sws", "duty").TryGetProperty("pending", out _),
                "queue-full commit creates no pending");

            JsonElement[] drained = EventList(fx.Poll("fan.provider"));
            T.Equal(drained.Length, 1024, "full queue drains 1024 envelopes");
            T.Equal(string.Join(",", drained.Select(e => J.I(e, "seq"))),
                string.Join(",", Enumerable.Range(1, 1024)), "queue envelopes seq 1..1024");
            T.Equal(J.S(J.O(drained[0], "event"), "opId"), "q:0", "first queued opId");
            T.Equal(J.S(J.O(drained[^1], "event"), "opId"), "q:1023", "last queued opId");
            T.Equal(EventList(fx.Poll("fan.provider")).Length, 0, "queue empty after drain");

            T.Equal(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "full:2", true)).StatusCode, 200,
                "rejected toggle opId reusable after drain");
            T.Equal(fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "g1", 45, "full:4")).StatusCode, 200,
                "rejected commit opId reusable after drain");
            T.Equal(fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "gnew", 45)).StatusCode, 200,
                "rejected change accepted after drain");
            T.Equal(fx.Ingress("fan.provider", Vectors.More("split", "boost", "full:3")).StatusCode, 200,
                "rejected more opId reusable after drain");
            T.Equal(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "full:1")).StatusCode, 200,
                "rejected click opId reusable after drain");
            T.Equal(Summary(EventList(fx.Poll("fan.provider"))),
                "toggle:full:2:-:true,commit:full:4:g1:45,change:-:gnew:45,more:full:3:-:-,click:full:1:-:-",
                "reused opIds produce expected events in seq order");
        }

        using (var fx = EventFixture())
        {
            fx.SetNow(100.0);
            fx.Deploy("other-dep", "other.provider", 1, 0,
                new object[] { Vectors.ActionTile("otile") }, "Other", 200);
            fx.Register("other.provider");
            int failures = 0;
            for (int i = 0; i < 1000; i++)
            {
                if (fx.Ingress("fan.provider", Vectors.Click("tile", "action", "e:" + i)).StatusCode != 200)
                    failures++;
            }
            for (int i = 0; i < 24; i++)
            {
                if (fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "lane" + i, 40)).StatusCode != 200)
                    failures++;
            }
            T.Equal(failures, 0, "1000 events plus 24 lane previews accepted");
            byte[] snapBefore = fx.Runtime.GetSnapshot(null).Body;
            long seqBefore = fx.Runtime.SnapshotSeq;
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "g-new", 45)), 429,
                "event_queue_full", "lane-counted queue full rejects change");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "g-new", 45, "lane:1")), 429,
                "event_queue_full", "lane-counted queue full rejects commit");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "lane:t")), 429,
                "event_queue_full", "lane-counted queue full rejects click");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "lane:t2", true)), 429,
                "event_queue_full", "lane-counted queue full rejects toggle");
            T.Check(fx.Runtime.GetSnapshot(null).Body.SequenceEqual(snapBefore), "lane-full rejections leave snapshot");
            T.Equal(fx.Runtime.SnapshotSeq, seqBefore, "lane-full rejections leave seq");
            T.Check(!Fixture.ItemIn(fx.Snap(), "sws", "duty").TryGetProperty("pending", out _),
                "lane-full commit creates no pending");

            T.Equal(fx.Ingress("other.provider", Vectors.Click("otile", "action", "o:1")).StatusCode, 200,
                "other provider unaffected by fan queue full");
            JsonElement[] otherEvents = EventList(fx.Poll("other.provider"));
            T.Equal(otherEvents.Length, 1, "other provider poll returns own event");
            T.Equal(J.S(J.O(otherEvents[0], "event"), "opId"), "o:1", "other provider event opId");

            JsonElement[] fanEvents = EventList(fx.Poll("fan.provider"));
            T.Equal(fanEvents.Length, 1024, "mixed queue drains 1024 envelopes");
            T.Equal(fanEvents.Count(e => J.S(J.O(e, "event"), "type") == "click"), 1000, "1000 click envelopes");
            T.Equal(fanEvents.Count(e => J.S(J.O(e, "event"), "type") == "change"), 24, "24 change lane envelopes");
            T.Equal(fanEvents.Count(e => J.S(J.O(e, "event"), "type") == "commit"), 0, "no rejected commit queued");
            T.Equal(J.S(J.O(fanEvents[^1], "event"), "gestureId"), "lane23", "last lane gesture");
            T.Equal(fanEvents.Where(e => J.S(J.O(e, "event"), "type") == "change")
                .Select(e => J.S(J.O(e, "event"), "gestureId")).Distinct().Count(), 24, "distinct change gestures");

            T.Equal(fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "g-new", 45)).StatusCode, 200,
                "change accepted after lane drain");
            T.Equal(fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "g-new", 45, "lane:1")).StatusCode, 200,
                "rejected commit opId accepted after lane drain");
            T.Equal(J.S(J.O(Fixture.ItemIn(fx.Snap(), "sws", "duty"), "pending"), "opId"), "lane:1",
                "commit pending created after drain");
            T.Equal(Summary(EventList(fx.Poll("fan.provider"))), "commit:lane:1:g-new:45",
                "commit folds same-gesture queued change");
        }

        using (var fx = EventFixture())
        {
            fx.SetNow(100.0);
            int failures = 0;
            for (int i = 0; i < 4100; i++)
            {
                if (fx.Ingress("fan.provider", Vectors.Click("tile", "action", "lru:" + i)).StatusCode != 200)
                    failures++;
                if ((i + 1) % 1000 == 0)
                    T.Equal(EventList(fx.Poll("fan.provider")).Length, 1000, "LRU batch drain 1000");
            }
            T.Equal(failures, 0, "4100 events accepted across batch drains");
            T.Equal(EventList(fx.Poll("fan.provider")).Length, 100, "remaining 100 events drained");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "lru:4099")), 409, "replay",
                "most recent opId still replay-rejected");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "lru:4")), 409, "replay",
                "oldest retained opId still replay-rejected");
            T.Equal(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "lru:3")).StatusCode, 200,
                "evicted opId outside 4096 LRU window accepted again");
        }
    }

    private static void PendingTimeoutAndTick()
    {
        using (var fx = EventFixture())
        {
            fx.SetNow(100.0);
            T.Equal(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "p:1", true)).StatusCode, 200,
                "pending timeout setup toggle");
            long seqAfterToggle = fx.Runtime.SnapshotSeq;
            T.Equal(fx.TickCollect(109.999).Count, 0, "pending alive before deadline");
            T.Equal(J.S(J.O(Fixture.ItemIn(fx.Snap(), "sws", "wifi"), "pending"), "opId"), "p:1",
                "pending still present before deadline");
            T.Equal(fx.Runtime.SnapshotSeq, seqAfterToggle, "no-op tick leaves seq");
            IReadOnlyList<ExpiredPending> expired = fx.TickCollect(110.0);
            T.Equal(expired.Count, 1, "pending expires at deadline");
            T.Equal(expired[0].Provider, "fan.provider", "expired descriptor provider");
            T.Equal(expired[0].GroupId, "sws", "expired descriptor group");
            T.Equal(expired[0].ItemId, "wifi", "expired descriptor item");
            T.Equal(fx.Runtime.SnapshotSeq, seqAfterToggle + 1, "pending timeout bumps seq once");
            JsonElement wifi = Fixture.ItemIn(fx.Snap(), "sws", "wifi");
            T.Check(!wifi.TryGetProperty("pending", out _), "timed out pending cleared");
            T.Equal(J.B(J.O(wifi, "props"), "checked"), false, "timeout does not change authoritative checked");
            T.Equal(J.I(wifi, "stateRev"), 1L, "timeout does not change stateRev");
            T.Equal(Summary(EventList(fx.Poll("fan.provider"))), "toggle:p:1:-:true",
                "timeout never generates a retry event");
            T.Equal(EventList(fx.Poll("fan.provider")).Length, 0, "only original toggle queued once");
            T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "p:1", true)), 409, "replay",
                "timed out opId still replay-protected");

            fx.SetNow(111.0);
            T.Equal(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "p:2", true)).StatusCode, 200,
                "new opId accepted after timeout");
            T.Equal(fx.TickCollect(120.999).Count, 0, "second pending alive before deadline");
            T.Equal(fx.TickCollect(121.0).Count, 1, "second pending expires");
            T.Equal(Summary(EventList(fx.Poll("fan.provider"))), "toggle:p:2:-:true",
                "second timeout queues no retry");

            fx.SetNow(130.0);
            T.Equal(fx.Ingress("fan.provider", Vectors.Commit("sws", "duty", "g1", 45, "pc:1")).StatusCode, 200,
                "commit pending accepted");
            T.Equal(fx.TickCollect(139.999).Count, 0, "commit pending alive before deadline");
            IReadOnlyList<ExpiredPending> commitExpired = fx.TickCollect(140.0);
            T.Equal(commitExpired.Count, 1, "commit pending expires at deadline");
            T.Equal(commitExpired[0].ItemId, "duty", "commit expired item id");
            T.Check(!Fixture.ItemIn(fx.Snap(), "sws", "duty").TryGetProperty("pending", out _),
                "commit timeout clears pending");
            JsonElement duty = Fixture.ItemIn(fx.Snap(), "sws", "duty");
            T.Equal(J.I(duty, "stateRev"), 1L, "commit timeout leaves authoritative revision");
            T.Equal(J.D(J.O(duty, "props"), "value"), 40.0, "commit timeout leaves authoritative value");
            T.Equal(Summary(EventList(fx.Poll("fan.provider"))), "commit:pc:1:g1:45",
                "commit timeout never retries event");
            long seqQuiet = fx.Runtime.SnapshotSeq;
            T.Equal(fx.TickCollect(200.0).Count, 0, "idle tick expires nothing");
            T.Equal(fx.Runtime.SnapshotSeq, seqQuiet, "idle tick leaves seq");
        }

        using (var fx = EventFixture(leaseTtl: 10.0))
        {
            fx.SetNow(105.0);
            T.Equal(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "o1", true)).StatusCode, 200,
                "lease-expiry pending setup");
            long seqBefore = fx.Runtime.SnapshotSeq;
            IReadOnlyList<ExpiredPending> expired = fx.TickCollect(110.001);
            T.Equal(expired.Count, 0, "lease expiry clears pending via offline rather than pending list");
            T.Equal(fx.Runtime.SnapshotSeq, seqBefore + 1, "lease expiry tick bumps seq once");
            JsonElement snap = fx.Snap();
            T.Equal(J.B(Fixture.ProviderIn(snap, "fan.provider"), "online"), false, "lease expired offline");
            T.Check(!Fixture.ItemIn(snap, "sws", "wifi").TryGetProperty("pending", out _),
                "lease expiry clears pending");
            HubHttpResponse poll = fx.Poll("fan.provider");
            T.ExpectError(poll, 409, "provider_offline", "poll after tick expiry requires re-online");
            fx.SetNow(112.0);
            JsonElement on = T.Json(fx.Online("fan.provider", "{\"online\":true}"));
            T.Equal(J.I(on, "leaseEpoch"), 2L, "re-online after tick expiry bumps epoch");
            T.Equal(EventList(fx.Poll("fan.provider")).Length, 0, "expired queue not delivered after recovery");
        }

        using (var fx = EventFixture())
        {
            fx.SetNow(100.0);
            T.Equal(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "m1", true)).StatusCode, 200, "m1");
            fx.SetNow(100.5);
            T.Equal(fx.Ingress("fan.provider", Vectors.Toggle("split", "boost", "m2", true)).StatusCode, 200, "m2");
            fx.SetNow(101.0);
            T.Equal(fx.Ingress("fan.provider", Vectors.Toggle("trow", "trail", "m3", true)).StatusCode, 200, "m3");
            IReadOnlyList<ExpiredPending> two = fx.TickCollect(110.5);
            T.Equal(two.Count, 2, "two pending items expire together");
            T.Equal(two[0].GroupId + "/" + two[0].ItemId, "split/boost", "expired ordering follows provider blueprint");
            T.Equal(two[1].GroupId + "/" + two[1].ItemId, "sws/wifi", "expired ordering second item");
            JsonElement snap = fx.Snap();
            T.Check(!Fixture.ItemIn(snap, "split", "boost").TryGetProperty("pending", out _), "m2 pending gone");
            T.Check(!Fixture.ItemIn(snap, "sws", "wifi").TryGetProperty("pending", out _), "m1 pending gone");
            T.Equal(J.S(J.O(Fixture.ItemIn(snap, "trow", "trail"), "pending"), "opId"), "m3", "m3 still pending");
            IReadOnlyList<ExpiredPending> last = fx.TickCollect(111.0);
            T.Equal(last.Count, 1, "third pending expires later");
            T.Equal(last[0].GroupId + "/" + last[0].ItemId, "trow/trail", "third expired item");
        }
    }

    private static void LifecycleClearsRuntimeWork()
    {
        using var fx = EventFixture();
        fx.SetNow(100.0);
        T.Equal(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "keep:1", true)).StatusCode, 200,
            "setup pending toggle");
        T.Equal(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "keep:click")).StatusCode, 200,
            "setup queued click");

        fx.SetNow(101.0);
        long seqBeforeRefresh = fx.Runtime.SnapshotSeq;
        HubHttpResponse refresh = fx.Register("fan.provider");
        JsonElement refreshDoc = T.Json(refresh);
        T.Equal(refresh.StatusCode, 200, "online re-register refresh 200");
        T.Equal(J.B(refreshDoc, "created"), false, "refresh created false");
        T.Equal(J.I(refreshDoc, "leaseEpoch"), 1L, "refresh keeps epoch");
        T.Equal(J.D(refreshDoc, "leaseExpiresAt"), 1101.0, "refresh extends lease");
        T.Equal(J.I(refreshDoc, "snapshotSeq"), seqBeforeRefresh, "refresh does not bump seq");
        T.Equal(J.S(J.O(Fixture.ItemIn(fx.Snap(), "sws", "wifi"), "pending"), "opId"), "keep:1",
            "online re-register does not clear pending");

        HubHttpResponse onlineAgain = fx.Online("fan.provider", "{\"online\":true}");
        T.Equal(J.B(T.Json(onlineAgain), "changed"), false, "online true while online not changed");
        T.Equal(J.I(T.Json(onlineAgain), "leaseEpoch"), 1L, "online true while online keeps epoch");
        T.Equal(J.S(J.O(Fixture.ItemIn(fx.Snap(), "sws", "wifi"), "pending"), "opId"), "keep:1",
            "online true while online does not clear pending");

        fx.SetNow(102.0);
        long seqBeforeOffline = fx.Runtime.SnapshotSeq;
        HubHttpResponse off = fx.Online("fan.provider", "{\"online\":false}");
        T.Equal(J.B(T.Json(off), "changed"), true, "offline changed true");
        T.Equal(fx.Runtime.SnapshotSeq, seqBeforeOffline + 1, "offline bumps seq");
        T.Check(!Fixture.ItemIn(fx.Snap(), "sws", "wifi").TryGetProperty("pending", out _),
            "offline clears pending");
        fx.SetNow(103.0);
        T.Equal(J.I(T.Json(fx.Online("fan.provider", "{\"online\":true}")), "leaseEpoch"), 2L,
            "re-online after offline grants epoch 2");
        T.Equal(EventList(fx.Poll("fan.provider")).Length, 0, "offline clears queued events");
        T.Equal(EventList(fx.Poll("fan.provider")).Length, 0, "queue remains empty");

        fx.SetNow(104.0);
        T.Equal(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "after:1", true)).StatusCode, 200,
            "new pending after reconnect");
        T.Equal(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "after:click")).StatusCode, 200,
            "new click after reconnect");
        fx.SetNow(105.0);
        fx.Online("fan.provider", "{\"online\":false}");
        fx.SetNow(106.0);
        long seqBeforeRegister = fx.Runtime.SnapshotSeq;
        HubHttpResponse registerOffline = fx.Register("fan.provider");
        JsonElement regOffDoc = T.Json(registerOffline);
        T.Equal(registerOffline.StatusCode, 200, "register offline provider 200");
        T.Equal(J.B(regOffDoc, "created"), false, "register offline created false");
        T.Equal(J.B(regOffDoc, "online"), true, "register offline online true");
        T.Equal(J.I(regOffDoc, "leaseEpoch"), 3L, "register offline bumps epoch to 3");
        T.Equal(J.I(regOffDoc, "snapshotSeq"), seqBeforeRegister + 1, "register offline bumps seq once");
        T.Equal(J.D(regOffDoc, "leaseExpiresAt"), 1106.0, "register offline expiry now+ttl");
        T.Check(!Fixture.ItemIn(fx.Snap(), "sws", "wifi").TryGetProperty("pending", out _),
            "register offline leaves pending cleared");
        T.Equal(EventList(fx.Poll("fan.provider")).Length, 0, "register offline queue empty");

        fx.SetNow(107.0);
        long seqBeforeSecondRefresh = fx.Runtime.SnapshotSeq;
        HubHttpResponse secondRefresh = fx.Register("fan.provider");
        T.Equal(J.I(T.Json(secondRefresh), "leaseEpoch"), 3L, "online refresh after re-register keeps epoch 3");
        T.Equal(J.D(T.Json(secondRefresh), "leaseExpiresAt"), 1107.0, "online refresh after re-register extends lease");
        T.Equal(fx.Runtime.SnapshotSeq, seqBeforeSecondRefresh, "online refresh after re-register keeps seq");
    }

    private static void PollCursorAndAfterValidation()
    {
        using var fx = EventFixture();
        fx.SetNow(100.0);
        for (int i = 1; i <= 3; i++)
        {
            T.Equal(fx.Ingress("fan.provider", Vectors.Click("tile", "action", "pc:" + i)).StatusCode, 200,
                "poll cursor setup click " + i);
        }
        T.ExpectError(fx.Poll("fan.provider", "-1"), 422, "invalid_after", "after negative rejected");
        T.ExpectError(fx.Poll("fan.provider", "abc"), 422, "invalid_after", "after non-numeric rejected");
        T.ExpectError(fx.Poll("fan.provider", "1.5"), 422, "invalid_after", "after decimal rejected");
        T.ExpectError(fx.Poll("fan.provider", ""), 422, "invalid_after", "after empty rejected");
        T.ExpectError(fx.Poll("fan.provider", "99999999999999999999999999"), 422, "invalid_after",
            "after overflow rejected");
        T.ExpectError(fx.Poll("ghost.provider", "0"), 404, "unknown_provider", "poll unknown provider");
        HubHttpResponse staleEpoch = fx.Poll("fan.provider", "0", 0);
        T.ExpectError(staleEpoch, 409, "superseded", "poll stale epoch rejected");
        T.Equal(J.I(T.Error(staleEpoch), "leaseEpoch"), 1L, "poll superseded carries epoch");

        HubHttpResponse first = fx.Poll("fan.provider", "1");
        JsonElement firstDoc = T.Json(first);
        T.Equal(first.StatusCode, 200, "poll after filter status");
        T.Equal(J.KeyList(firstDoc), "cursor,events,leaseEpoch,leaseExpiresAt,leaseTtlSec",
            "poll response closed set");
        T.Equal(Summary(J.A(firstDoc, "events")), "click:pc:2:-:-,click:pc:3:-:-", "after keeps only seq > after");
        T.Equal(J.I(firstDoc, "cursor"), 3L, "cursor is last returned seq");

        JsonElement emptyAfterZero = T.Json(fx.Poll("fan.provider", "0"));
        T.Equal(J.A(emptyAfterZero, "events").Length, 0, "poll drains filtered-out earlier envelopes too");
        T.Equal(J.I(emptyAfterZero, "cursor"), 0L, "empty poll echoes after as cursor");
        JsonElement emptyAfterNull = T.Json(fx.Poll("fan.provider"));
        T.Equal(J.A(emptyAfterNull, "events").Length, 0, "empty poll without after has no events");
        T.Check(emptyAfterNull.GetProperty("cursor").ValueKind == JsonValueKind.Null, "empty poll cursor null");
    }
}
