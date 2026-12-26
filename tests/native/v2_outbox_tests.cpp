// Native tests for deck_outbox_v2 (pure C++/STL, links the production .cpp).
// Build (MSVC, developer prompt):
//   cl /std:c++20 /EHsc /W4 /utf-8 /Fe:v2_outbox_tests.exe tests\native\v2_outbox_tests.cpp src\renderer-v2\deck_outbox_v2.cpp
// Output is PASS/FAIL per check plus a final summary; exit code 0 only on PASS.
#include <atomic>
#include <cstdint>
#include <cstdio>
#include <mutex>
#include <string>
#include <thread>
#include <utility>
#include <vector>
#include "../../src/renderer-v2/deck_outbox_v2.h"

static int fails = 0;
static long long checks = 0;
#define CHECK(x) do { ++checks; if (!(x)) { std::printf("FAIL %s:%d %s\n", __FILE__, __LINE__, #x); ++fails; } } while (0)

static const char* kHub = "0123456789abcdef0123456789abcdef";

static V2Event MakeSlider(const std::string& provider, const std::string& row, const std::string& item,
                          const std::string& type, int64_t valueMilli) {
    V2Event e;
    e.hubInstanceId = kHub;
    e.provider = provider;
    e.row = row;
    e.item = item;
    e.type = type;
    e.valueMilli = valueMilli;
    e.layoutRev = 1;
    e.leaseEpoch = 1;
    e.hasValue = true;
    return e;
}

// `tag` is stored in layoutRev purely as a test marker to observe FIFO order.
static V2Event MakeDiscrete(const std::string& provider, const std::string& row, const std::string& item,
                            const std::string& type, int64_t tag) {
    V2Event e;
    e.hubInstanceId = kHub;
    e.provider = provider;
    e.row = row;
    e.item = item;
    e.type = type;
    e.valueMilli = 0;
    e.layoutRev = tag;
    e.leaseEpoch = 1;
    e.hasValue = false;
    return e;
}

static std::string RowName(int s) {
    char buf[24];
    std::snprintf(buf, sizeof(buf), "row%03d", s);
    return std::string(buf);
}

static void TestSliderLatestWins() {
    OutboxV2 ob;
    CHECK(ob.Generation() == 0);
    CHECK(ob.PendingCount() == 0);
    CHECK(ob.PollBatch(8).empty());

    CHECK(ob.Enqueue(MakeSlider("local.fan", "duty", "main", "change", 57500)));
    CHECK(ob.PendingCount() == 1);
    // Newer change replaces unconsumed change.
    CHECK(ob.Enqueue(MakeSlider("local.fan", "duty", "main", "change", 58000)));
    CHECK(ob.PendingCount() == 1);
    // Commit overwrites the unconsumed change.
    CHECK(ob.Enqueue(MakeSlider("local.fan", "duty", "main", "commit", 60000)));
    CHECK(ob.PendingCount() == 1);
    OutboxV2Stats st = ob.Stats();
    CHECK(st.superseded == 2);
    CHECK(st.droppedOldest == 0);
    CHECK(st.sliderPending == 1);
    CHECK(st.discretePending == 0);
    CHECK(st.discreteSlots == 0);
    CHECK(st.rejectedInvalid == 0);

    std::vector<V2Event> b = ob.PollBatch(8);
    CHECK(b.size() == 1);
    if (b.size() == 1) {
        CHECK(b[0].type == "commit");
        CHECK(b[0].valueMilli == 60000);
        CHECK(b[0].hasValue);
        CHECK(b[0].hubInstanceId == kHub);
        CHECK(b[0].provider == "local.fan");
        CHECK(b[0].row == "duty");
        CHECK(b[0].item == "main");
        CHECK(b[0].layoutRev == 1);
        CHECK(b[0].leaseEpoch == 1);
    }
    CHECK(ob.PendingCount() == 0);
    CHECK(ob.Stats().sliderPending == 0);
    CHECK(ob.PollBatch(8).empty());

    // Strict newest-wins: an unconsumed commit is superseded by a new drag's change.
    CHECK(ob.Enqueue(MakeSlider("local.fan", "duty", "main", "commit", 70000)));
    CHECK(ob.Enqueue(MakeSlider("local.fan", "duty", "main", "change", 71000)));
    b = ob.PollBatch(8);
    CHECK(b.size() == 1);
    if (b.size() == 1) {
        CHECK(b[0].type == "change");
        CHECK(b[0].valueMilli == 71000);
        CHECK(b[0].hasValue);
    }

    // commit then another commit: only the newest survives. Also copy fields verbatim.
    V2Event c = MakeSlider("local.fan", "duty", "main", "commit", 90000);
    c.layoutRev = 77;
    c.leaseEpoch = 5;
    CHECK(ob.Enqueue(c));
    c.valueMilli = 91000;
    CHECK(ob.Enqueue(c));
    b = ob.PollBatch(8);
    CHECK(b.size() == 1);
    if (b.size() == 1) {
        CHECK(b[0].type == "commit");
        CHECK(b[0].valueMilli == 91000);
        CHECK(b[0].layoutRev == 77);
        CHECK(b[0].leaseEpoch == 5);
    }
    st = ob.Stats();
    // 2 (change/change/commit) + 1 (change after commit) + 1 (commit replaced by commit).
    // The first commit of the chain opened a fresh slot (the prior slot was polled),
    // so it superseded nothing.
    CHECK(st.superseded == 4);
    CHECK(st.droppedOldest == 0);

    // Rvalue overload.
    CHECK(ob.Enqueue(MakeSlider("local.fan", "duty", "main", "change", 123)));
    b = ob.PollBatch(8);
    CHECK(b.size() == 1 && b[0].valueMilli == 123 && b[0].type == "change");
}

static void TestSliderSlotsIndependent() {
    OutboxV2 ob;
    bool ok = true;
    for (int i = 0; i < 1000; ++i) ok = ob.Enqueue(MakeSlider("local.fan", "duty", "main", "change", i)) && ok;
    ok = ob.Enqueue(MakeSlider("local.fan", "duty", "main", "commit", 1000)) && ok;
    ok = ob.Enqueue(MakeSlider("local.fan", "rpm", "main", "commit", 2400000)) && ok;
    ok = ob.Enqueue(MakeSlider("other.app", "duty", "main", "change", 77)) && ok;
    CHECK(ok);
    CHECK(ob.PendingCount() == 3);
    OutboxV2Stats st = ob.Stats();
    CHECK(st.sliderPending == 3);
    CHECK(st.superseded == 1000);
    CHECK(st.droppedOldest == 0);
    CHECK(st.rejectedGlobalFull == 0);
    CHECK(st.rejectedCapacity == 0);

    // Deterministic round-robin order: (lane, provider, row, item) byte order.
    std::vector<V2Event> b = ob.PollBatch(16);
    CHECK(b.size() == 3);
    if (b.size() == 3) {
        CHECK(b[0].provider == "local.fan" && b[0].row == "duty" && b[0].item == "main");
        CHECK(b[0].type == "commit" && b[0].valueMilli == 1000 && b[0].hasValue);
        CHECK(b[1].provider == "local.fan" && b[1].row == "rpm" && b[1].item == "main");
        CHECK(b[1].type == "commit" && b[1].valueMilli == 2400000 && b[1].hasValue);
        CHECK(b[2].provider == "other.app" && b[2].row == "duty" && b[2].item == "main");
        CHECK(b[2].type == "change" && b[2].valueMilli == 77 && b[2].hasValue);
    }
    CHECK(ob.PendingCount() == 0);
    CHECK(ob.Stats().sliderPending == 0);

    // Same row, different item => different slider slot.
    CHECK(ob.Enqueue(MakeSlider("local.fan", "duty", "main", "change", 11)));
    CHECK(ob.Enqueue(MakeSlider("local.fan", "duty", "fine", "change", 22)));
    CHECK(ob.Enqueue(MakeSlider("local.fan", "duty", "main", "commit", 33)));
    b = ob.PollBatch(16);
    CHECK(b.size() == 2);
    if (b.size() == 2) {
        // Round-robin order inside the slider lane is byte-wise (provider,row,item):
        // "fine" sorts before "main".
        CHECK(b[0].item == "fine" && b[0].type == "change" && b[0].valueMilli == 22);
        CHECK(b[1].item == "main" && b[1].type == "commit" && b[1].valueMilli == 33);
    }
}

static void TestDiscreteFifoDepth() {
    OutboxV2 ob;
    bool ok = true;
    for (int i = 1; i <= 16; ++i) ok = ob.Enqueue(MakeDiscrete("local.fan", "mode", "btn", "click", i)) && ok;
    CHECK(ok);
    OutboxV2Stats st = ob.Stats();
    CHECK(st.discretePending == 16);
    CHECK(st.discreteSlots == 1);
    CHECK(st.droppedOldest == 0);
    CHECK(st.rejectedGlobalFull == 0);
    CHECK(st.rejectedCapacity == 0);
    CHECK(st.superseded == 0);

    // 17th click: drops this slot's oldest (tag 1), keeps the new one (tag 17).
    CHECK(ob.Enqueue(MakeDiscrete("local.fan", "mode", "btn", "click", 17)));
    st = ob.Stats();
    CHECK(st.discretePending == 16);
    CHECK(st.discreteSlots == 1);
    CHECK(st.droppedOldest == 1);
    CHECK(st.rejectedGlobalFull == 0);
    CHECK(ob.PendingCount() == 16);

    std::vector<V2Event> b = ob.PollBatch(100);
    CHECK(b.size() == 16);
    for (size_t i = 0; i < b.size(); ++i) {
        CHECK(b[i].layoutRev == static_cast<int64_t>(i + 2)); // 2..17 in arrival order
        CHECK(b[i].type == "click");
        CHECK(!b[i].hasValue);
        CHECK(b[i].valueMilli == 0);
        CHECK(b[i].hubInstanceId == kHub);
        CHECK(b[i].provider == "local.fan" && b[i].row == "mode" && b[i].item == "btn");
        CHECK(b[i].leaseEpoch == 1);
    }
    CHECK(ob.PendingCount() == 0);
    CHECK(ob.Stats().discreteSlots == 0);
    CHECK(ob.PollBatch(1).empty());

    // Rapid identical clicks are never coalesced (5 clicks -> 5 events).
    OutboxV2 ob2;
    for (int i = 0; i < 5; ++i) CHECK(ob2.Enqueue(MakeDiscrete("p", "r", "mode", "more", 0)));
    std::vector<V2Event> b2 = ob2.PollBatch(10);
    CHECK(b2.size() == 5);
    for (size_t i = 0; i < b2.size(); ++i) {
        CHECK(b2[i].type == "more");
        CHECK(!b2[i].hasValue);
        CHECK(b2[i].valueMilli == 0);
    }
    CHECK(ob2.Stats().droppedOldest == 0);
    CHECK(ob2.Stats().superseded == 0);
}

static void TestDiscreteSlotsIsolatedAndRoundRobin() {
    OutboxV2 ob;
    bool ok = true;
    for (int i = 1; i <= 16; ++i) ok = ob.Enqueue(MakeDiscrete("p", "r", "a", "click", 100 + i)) && ok;
    for (int i = 1; i <= 16; ++i) ok = ob.Enqueue(MakeDiscrete("p", "r", "b", "click", 200 + i)) && ok;
    CHECK(ok);
    CHECK(ob.Stats().discretePending == 32);
    CHECK(ob.Stats().discreteSlots == 2);

    // Overflow slot "a" only: its oldest (101) goes, "b" keeps 201..216, "a" keeps 102..117.
    CHECK(ob.Enqueue(MakeDiscrete("p", "r", "a", "click", 117)));
    OutboxV2Stats st = ob.Stats();
    CHECK(st.discretePending == 32);
    CHECK(st.discreteSlots == 2);
    CHECK(st.droppedOldest == 1);
    CHECK(st.rejectedGlobalFull == 0);
    CHECK(st.rejectedCapacity == 0);

    std::vector<V2Event> all = ob.PollBatch(5);
    CHECK(all.size() == 5);
    if (all.size() == 5) {
        CHECK(all[0].item == "a" && all[0].layoutRev == 102);
        CHECK(all[1].item == "b" && all[1].layoutRev == 201);
        CHECK(all[2].item == "a" && all[2].layoutRev == 103);
        CHECK(all[3].item == "b" && all[3].layoutRev == 202);
        CHECK(all[4].item == "a" && all[4].layoutRev == 104);
    }
    std::vector<V2Event> rest = ob.PollBatch(100);
    CHECK(rest.size() == 27);
    for (auto& e : rest) all.push_back(e);
    CHECK(all.size() == 32);
    if (all.size() == 32) {
        for (int k = 0; k < 16; ++k) {
            const V2Event& a = all[static_cast<size_t>(2 * k)];
            const V2Event& b = all[static_cast<size_t>(2 * k + 1)];
            CHECK(a.item == "a" && a.layoutRev == 102 + k);
            CHECK(b.item == "b" && b.layoutRev == 201 + k);
            CHECK(a.type == "click" && b.type == "click");
        }
    }
    CHECK(ob.PendingCount() == 0);
    CHECK(ob.Stats().droppedOldest == 1);

    // click and more addressed to the same (provider,row,item) share that slot's FIFO in arrival order.
    OutboxV2 ob3;
    CHECK(ob3.Enqueue(MakeDiscrete("p", "r", "x", "click", 1)));
    CHECK(ob3.Enqueue(MakeDiscrete("p", "r", "x", "more", 2)));
    CHECK(ob3.Enqueue(MakeDiscrete("p", "r", "x", "click", 3)));
    std::vector<V2Event> b = ob3.PollBatch(10);
    CHECK(b.size() == 3);
    if (b.size() == 3) {
        CHECK(b[0].type == "click" && b[0].layoutRev == 1);
        CHECK(b[1].type == "more" && b[1].layoutRev == 2);
        CHECK(b[2].type == "click" && b[2].layoutRev == 3);
        CHECK(!b[0].hasValue && !b[1].hasValue && !b[2].hasValue);
    }
}

static void TestGlobalPending256() {
    OutboxV2 ob;
    bool ok = true;
    for (int s = 0; s < 16; ++s) {
        for (int i = 1; i <= 16; ++i) {
            ok = ob.Enqueue(MakeDiscrete("p", RowName(s), "btn", "click", s * 100 + i)) && ok;
        }
    }
    CHECK(ok);
    OutboxV2Stats st = ob.Stats();
    CHECK(st.discretePending == 256);
    CHECK(st.discreteSlots == 16);
    CHECK(st.droppedOldest == 0);
    CHECK(st.rejectedGlobalFull == 0);
    CHECK(st.rejectedCapacity == 0);
    CHECK(ob.PendingCount() == 256);

    // Global pending budget exhausted: an event for a NEW empty slot is refused.
    CHECK(!ob.Enqueue(MakeDiscrete("p", RowName(999), "btn", "click", 99901)));
    CHECK(!ob.Enqueue(MakeDiscrete("p", RowName(998), "btn", "click", 99801)));
    st = ob.Stats();
    CHECK(st.rejectedGlobalFull == 2);
    CHECK(st.droppedOldest == 0);
    CHECK(st.discretePending == 256);
    CHECK(st.discreteSlots == 16);

    // An event for an already-tracked slot is accepted: the oldest of THAT slot is evicted.
    CHECK(ob.Enqueue(MakeDiscrete("p", RowName(5), "btn", "click", 517)));
    st = ob.Stats();
    CHECK(st.rejectedGlobalFull == 2);
    CHECK(st.droppedOldest == 1);
    CHECK(st.discretePending == 256);
    CHECK(st.discreteSlots == 16);

    std::vector<V2Event> b = ob.PollBatch(1000);
    CHECK(b.size() == 256);
    if (b.size() == 256) {
        // 16 full rounds, one event per slot per round, rows row000..row015 in order.
        bool orderOk = true;
        bool contentOk = true;
        for (int r = 0; r < 16; ++r) {
            for (int s = 0; s < 16; ++s) {
                const V2Event& e = b[static_cast<size_t>(r * 16 + s)];
                if (e.row != RowName(s) || e.provider != "p" || e.item != "btn" || e.type != "click" || !(!e.hasValue) || e.valueMilli != 0) orderOk = false;
                const int64_t expected = s * 100 + (r + 1) + (s == 5 ? 1 : 0);
                if (e.layoutRev != expected) contentOk = false;
            }
        }
        CHECK(orderOk);
        CHECK(contentOk);
        bool sawNewSlot = false;
        for (const auto& e : b) if (e.row == RowName(999) || e.row == RowName(998)) sawNewSlot = true;
        CHECK(!sawNewSlot);
    }
    CHECK(ob.PendingCount() == 0);
    st = ob.Stats();
    CHECK(st.discretePending == 0);
    CHECK(st.discreteSlots == 0);
    CHECK(st.droppedOldest == 1);
    // Space is available again.
    CHECK(ob.Enqueue(MakeDiscrete("p", RowName(999), "btn", "click", 42)));
    b = ob.PollBatch(1000);
    CHECK(b.size() == 1 && b[0].row == RowName(999) && b[0].layoutRev == 42);
}

static void TestSlotCaps() {
    // Discrete slot channels: at most 128, independent of the 256 pending budget.
    {
        OutboxV2 ob;
        bool ok = true;
        for (int s = 0; s < 128; ++s) ok = ob.Enqueue(MakeDiscrete("p", RowName(s), "btn", "click", s + 1)) && ok;
        CHECK(ok);
        OutboxV2Stats st = ob.Stats();
        CHECK(st.discreteSlots == 128);
        CHECK(st.discretePending == 128);
        CHECK(st.rejectedCapacity == 0);
        CHECK(st.droppedOldest == 0);

        CHECK(!ob.Enqueue(MakeDiscrete("p", RowName(128), "btn", "click", 129)));
        st = ob.Stats();
        CHECK(st.rejectedCapacity == 1);
        CHECK(st.rejectedGlobalFull == 0);
        CHECK(st.droppedOldest == 0);
        CHECK(st.discreteSlots == 128);
        CHECK(st.discretePending == 128);

        // Existing channels still accept (and stay FIFO).
        CHECK(ob.Enqueue(MakeDiscrete("p", RowName(0), "btn", "click", 5000)));
        st = ob.Stats();
        CHECK(st.discretePending == 129);
        CHECK(st.droppedOldest == 0);
        CHECK(st.rejectedCapacity == 1);

        std::vector<V2Event> b = ob.PollBatch(1000);
        CHECK(b.size() == 129);
        if (b.size() == 129) {
            CHECK(b[0].row == RowName(0) && b[0].layoutRev == 1);
            CHECK(b[127].row == RowName(127) && b[127].layoutRev == 128);
            CHECK(b[128].row == RowName(0) && b[128].layoutRev == 5000);
        }
        CHECK(ob.PendingCount() == 0);
        CHECK(ob.Enqueue(MakeDiscrete("p", RowName(128), "btn", "click", 7)));
        CHECK(ob.PollBatch(10).size() == 1);
    }
    // Slider slots: at most 128 channels, each latest-wins.
    {
        OutboxV2 ob;
        bool ok = true;
        for (int s = 0; s < 128; ++s) ok = ob.Enqueue(MakeSlider("p", RowName(s), "main", "change", 1000 + s)) && ok;
        CHECK(ok);
        CHECK(ob.Stats().sliderPending == 128);
        CHECK(!ob.Enqueue(MakeSlider("p", RowName(128), "main", "change", 1)));
        OutboxV2Stats st = ob.Stats();
        CHECK(st.rejectedCapacity == 1);
        CHECK(st.sliderPending == 128);
        CHECK(st.superseded == 0);
        CHECK(ob.Enqueue(MakeSlider("p", RowName(0), "main", "commit", 4242)));
        st = ob.Stats();
        CHECK(st.superseded == 1);
        CHECK(st.sliderPending == 128);
        CHECK(st.rejectedCapacity == 1);
        std::vector<V2Event> b = ob.PollBatch(1000);
        CHECK(b.size() == 128);
        if (b.size() == 128) {
            CHECK(b[0].row == RowName(0) && b[0].type == "commit" && b[0].valueMilli == 4242);
            CHECK(b[1].row == RowName(1) && b[1].type == "change" && b[1].valueMilli == 1001);
            CHECK(b[127].row == RowName(127) && b[127].type == "change" && b[127].valueMilli == 1127);
        }
        CHECK(ob.PendingCount() == 0);
        CHECK(ob.Enqueue(MakeSlider("p", RowName(128), "main", "change", 5)));
        CHECK(ob.PollBatch(10).size() == 1);
    }
    // Lanes do not share slot caps.
    {
        OutboxV2 ob;
        bool ok = true;
        for (int s = 0; s < 128; ++s) ok = ob.Enqueue(MakeSlider("p", RowName(s), "main", "change", s)) && ok;
        for (int s = 0; s < 128; ++s) ok = ob.Enqueue(MakeDiscrete("p", RowName(s), "main", "click", s)) && ok;
        CHECK(ok);
        OutboxV2Stats st = ob.Stats();
        CHECK(st.sliderPending == 128);
        CHECK(st.discreteSlots == 128);
        CHECK(st.rejectedCapacity == 0);
        CHECK(ob.PendingCount() == 256);
        std::vector<V2Event> b = ob.PollBatch(1000);
        CHECK(b.size() == 256);
        size_t sliders = 0, discrete = 0;
        for (const auto& e : b) {
            if (e.type == "change") ++sliders; else if (e.type == "click") ++discrete;
        }
        CHECK(sliders == 128);
        CHECK(discrete == 128);
    }
}

static void TestEventShapeValidation() {
    OutboxV2 ob;
    int badCount = 0;
    auto bad = [&](const V2Event& e) { ++badCount; CHECK(!ob.Enqueue(e)); };

    V2Event e = MakeSlider("p", "r", "i", "change", 5);
    e.hasValue = false; bad(e);
    e = MakeSlider("p", "r", "i", "commit", 5);
    e.hasValue = false; bad(e);

    V2Event c = MakeDiscrete("p", "r", "i", "click", 0);
    c.hasValue = true; c.valueMilli = 10; bad(c);
    c.hasValue = true; c.valueMilli = 0; bad(c);
    c = MakeDiscrete("p", "r", "i", "more", 0);
    c.hasValue = true; c.valueMilli = 0; bad(c);
    c = MakeDiscrete("p", "r", "i", "click", 0);
    c.hasValue = false; c.valueMilli = 1; bad(c); // no-value event must not smuggle a value
    c = MakeDiscrete("p", "r", "i", "more", 0);
    c.valueMilli = -1; bad(c);

    const char* badTypes[] = { "", "press", "Change", "COMMIT", "Click", "drag", "click ", "unknown" };
    for (const char* t : badTypes) {
        bad(MakeDiscrete("p", "r", "i", t, 0));
        bad(MakeSlider("p", "r", "i", t, 100));
    }
    // Empty addressing fields.
    bad(MakeDiscrete("", "r", "i", "click", 0));
    bad(MakeDiscrete("p", "", "i", "click", 0));
    bad(MakeDiscrete("p", "r", "", "click", 0));
    bad(MakeSlider("", "r", "i", "change", 1));
    bad(MakeSlider("p", "", "i", "change", 1));
    bad(MakeSlider("p", "r", "", "change", 1));
    c = MakeDiscrete("p", "r", "i", "click", 0); c.hubInstanceId.clear(); bad(c);
    e = MakeSlider("p", "r", "i", "commit", 1); e.hubInstanceId.clear(); bad(e);

    OutboxV2Stats st = ob.Stats();
    CHECK(st.rejectedInvalid == static_cast<uint64_t>(badCount));
    CHECK(st.droppedOldest == 0);
    CHECK(st.rejectedGlobalFull == 0);
    CHECK(st.rejectedCapacity == 0);
    CHECK(st.superseded == 0);
    CHECK(st.sliderPending == 0 && st.discretePending == 0 && st.discreteSlots == 0);
    CHECK(ob.PendingCount() == 0);
    CHECK(ob.PollBatch(10).empty());

    // Valid shapes are stored verbatim.
    CHECK(ob.Enqueue(MakeSlider("p", "r", "i", "change", 0)));
    CHECK(ob.Enqueue(MakeSlider("p", "r", "i", "commit", -57500)));
    CHECK(ob.Enqueue(MakeDiscrete("p", "r", "i", "click", 0)));
    CHECK(ob.Enqueue(MakeDiscrete("p", "r", "i", "more", 0)));
    CHECK(ob.PendingCount() == 3); // 1 slider slot (commit supersedes change) + 2 discrete events in one FIFO
    std::vector<V2Event> b = ob.PollBatch(10);
    CHECK(b.size() == 3);
    if (b.size() == 3) {
        CHECK(b[0].type == "commit" && b[0].hasValue && b[0].valueMilli == -57500);
        CHECK(b[1].type == "click" && !b[1].hasValue && b[1].valueMilli == 0);
        CHECK(b[2].type == "more" && !b[2].hasValue && b[2].valueMilli == 0);
    }
    CHECK(ob.Stats().rejectedInvalid == static_cast<uint64_t>(badCount));
}

static void TestClearAndGeneration() {
    OutboxV2 ob;
    bool ok = true;
    for (int i = 1; i <= 17; ++i) ok = ob.Enqueue(MakeDiscrete("p", "r", "btn", "click", i)) && ok; // one oldest eviction
    ok = ob.Enqueue(MakeSlider("p", "r", "main", "change", 10)) && ok;
    ok = ob.Enqueue(MakeSlider("p", "r", "main", "commit", 20)) && ok; // one supersede
    CHECK(ok);
    OutboxV2Stats before = ob.Stats();
    CHECK(before.droppedOldest == 1);
    CHECK(before.superseded == 1);
    CHECK(before.discretePending == 16);
    CHECK(before.sliderPending == 1);
    CHECK(before.generation == 0);
    CHECK(ob.Generation() == 0);
    CHECK(ob.PendingCount() == 17);

    ob.ClearAll();
    OutboxV2Stats after = ob.Stats();
    CHECK(after.generation == 1);
    CHECK(after.sliderPending == 0);
    CHECK(after.discreteSlots == 0);
    CHECK(after.discretePending == 0);
    CHECK(after.droppedOldest == 1); // cumulative diagnostics survive a clear
    CHECK(after.superseded == 1);
    CHECK(after.rejectedInvalid == before.rejectedInvalid);
    CHECK(after.rejectedGlobalFull == before.rejectedGlobalFull);
    CHECK(after.rejectedCapacity == before.rejectedCapacity);
    CHECK(ob.Generation() == 1);
    CHECK(ob.PendingCount() == 0);
    CHECK(ob.PollBatch(100).empty());
    V2Event sentinel;
    sentinel.type = "keep";
    CHECK(!ob.PopNext(sentinel));
    CHECK(sentinel.type == "keep");

    ob.Disconnect();
    CHECK(ob.Generation() == 2);
    ob.Disconnect();
    CHECK(ob.Generation() == 3);
    CHECK(ob.PendingCount() == 0);
    CHECK(ob.Stats().droppedOldest == 1);

    // After a clear, fresh events work and old ones never resurface.
    CHECK(ob.Enqueue(MakeDiscrete("p", "r", "btn", "click", 42)));
    std::vector<V2Event> b = ob.PollBatch(10);
    CHECK(b.size() == 1);
    if (b.size() == 1) CHECK(b[0].layoutRev == 42 && b[0].type == "click");
    CHECK(ob.Generation() == 3);
    // Disconnect with pending content drops it all and bumps generation again.
    CHECK(ob.Enqueue(MakeSlider("p", "r", "main", "commit", 5)));
    CHECK(ob.Enqueue(MakeDiscrete("p", "r", "btn", "more", 0)));
    CHECK(ob.PendingCount() == 2);
    ob.Disconnect();
    CHECK(ob.Generation() == 4);
    CHECK(ob.PendingCount() == 0);
    CHECK(ob.PollBatch(10).empty());
}

static void TestRoundRobinMixedAndPopHelpers() {
    OutboxV2 ob;
    CHECK(ob.Enqueue(MakeSlider("p", "r", "main", "change", 100)));
    for (int i = 1; i <= 6; ++i) CHECK(ob.Enqueue(MakeDiscrete("p", "r", "btn", "click", i)));

    std::vector<V2Event> b = ob.PollBatch(2);
    CHECK(b.size() == 2);
    if (b.size() == 2) {
        CHECK(b[0].type == "change" && b[0].valueMilli == 100 && b[0].hasValue);
        CHECK(b[1].type == "click" && b[1].layoutRev == 1 && !b[1].hasValue);
    }
    // Continuous slider activity never starves the discrete FIFO.
    CHECK(ob.Enqueue(MakeSlider("p", "r", "main", "commit", 200)));
    b = ob.PollBatch(2);
    CHECK(b.size() == 2);
    if (b.size() == 2) {
        CHECK(b[0].type == "commit" && b[0].valueMilli == 200);
        CHECK(b[1].type == "click" && b[1].layoutRev == 2);
    }
    CHECK(ob.Enqueue(MakeSlider("p", "r", "main", "change", 300)));
    b = ob.PollBatch(1);
    CHECK(b.size() == 1 && b[0].type == "change" && b[0].valueMilli == 300);
    // Every earlier slider event was already polled (which closes its slot), so
    // each enqueue above opened a fresh slot and nothing was superseded.
    CHECK(ob.Stats().superseded == 0);
    CHECK(ob.Stats().droppedOldest == 0);

    V2Event one;
    CHECK(ob.PopNext(one));
    CHECK(one.type == "click" && one.layoutRev == 3 && !one.hasValue);
    std::vector<V2Event> tail;
    tail.push_back(one);
    size_t got = ob.PopBatch(tail, 10);
    CHECK(got == 3);
    CHECK(tail.size() == 4);
    for (size_t i = 0; i < tail.size(); ++i) {
        CHECK(tail[i].type == "click");
        CHECK(tail[i].layoutRev == static_cast<int64_t>(i + 3)); // 3,4,5,6
    }
    CHECK(ob.PendingCount() == 0);
    V2Event keep;
    keep.type = "keep";
    CHECK(!ob.PopNext(keep));
    CHECK(keep.type == "keep");

    // maxCount == 0 consumes nothing; oversized maxCount returns only what exists.
    CHECK(ob.Enqueue(MakeSlider("p", "r", "main", "change", 7)));
    CHECK(ob.PollBatch(0).empty());
    CHECK(ob.PendingCount() == 1);
    std::vector<V2Event> out;
    CHECK(ob.PopBatch(out, 0) == 0);
    CHECK(out.empty());
    CHECK(ob.PopBatch(out, static_cast<size_t>(-1)) == 1);
    CHECK(out.size() == 1 && out[0].valueMilli == 7 && out[0].type == "change");
    CHECK(out.capacity() >= 1);
}

static void TestConcurrency() {
    const int kProducers = 4;
    const int kPerProducer = 1500;
    OutboxV2 ob;
    std::atomic<bool> done{ false };
    std::atomic<long long> accepted{ 0 };
    std::atomic<long long> popped{ 0 };
    std::atomic<int64_t> lastSlider[kProducers];
    for (int p = 0; p < kProducers; ++p) lastSlider[p].store(0);

    std::mutex obsMu;
    std::vector<V2Event> consumed;
    auto consumer = [&]() {
        while (!done.load()) {
            bool gotAny = false;
            {
                // Poll and record under one lock so `consumed` is in exact global
                // pop order. Without this, a later batch from the other consumer
                // could be appended first and make per-slot order checks flaky.
                std::lock_guard<std::mutex> lg(obsMu);
                std::vector<V2Event> batch = ob.PollBatch(7);
                if (!batch.empty()) {
                    gotAny = true;
                    popped.fetch_add(static_cast<long long>(batch.size()));
                    for (auto& ev : batch) consumed.push_back(std::move(ev));
                }
            }
            if (!gotAny) std::this_thread::yield();
        }
    };
    std::thread c1(consumer);
    std::thread c2(consumer);
    std::vector<std::thread> producers;
    for (int p = 0; p < kProducers; ++p) {
        producers.emplace_back([&, p]() {
            const std::string prov = "prov" + std::to_string(p);
            const std::string row = "row" + std::to_string(p);
            for (int i = 1; i <= kPerProducer; ++i) {
                const int kind = i % 4;
                V2Event ev;
                if (kind == 0 || kind == 2) {
                    ev = MakeSlider(prov, row, "main", kind == 2 ? "commit" : "change", static_cast<int64_t>(i) * 100);
                    ev.leaseEpoch = i;
                    if (ob.Enqueue(ev)) {
                        accepted.fetch_add(1);
                        lastSlider[p].store(i, std::memory_order_release);
                    }
                } else {
                    ev = MakeDiscrete(prov, row, "btn", kind == 1 ? "click" : "more", 0);
                    ev.layoutRev = 1;
                    ev.leaseEpoch = i;
                    if (ob.Enqueue(ev)) accepted.fetch_add(1);
                }
            }
        });
    }
    for (auto& t : producers) t.join();
    done.store(true);
    c1.join();
    c2.join();
    {
        std::lock_guard<std::mutex> lg(obsMu);
        std::vector<V2Event> batch = ob.PollBatch(4096);
        popped.fetch_add(static_cast<long long>(batch.size()));
        for (auto& ev : batch) consumed.push_back(std::move(ev));
    }
    OutboxV2Stats st = ob.Stats();
    CHECK(st.generation == 0);
    CHECK(st.sliderPending == 0);
    CHECK(st.discretePending == 0);
    CHECK(st.discreteSlots == 0);
    CHECK(st.rejectedInvalid == 0);
    CHECK(st.rejectedCapacity == 0);
    CHECK(st.rejectedGlobalFull == 0);
    // 4 independent discrete slots (depth <= 16 each) and 4 slider slots stay far
    // below every cap, so every single Enqueue in this test must have succeeded.
    CHECK(accepted.load() == static_cast<long long>(kProducers) * kPerProducer);
    CHECK(ob.PendingCount() == 0);
    // Conservation: every accepted event was popped, still pending (none), evicted as
    // oldest from its own FIFO, or superseded in its slider slot.
    CHECK(accepted.load() == popped.load() + static_cast<long long>(st.droppedOldest) + static_cast<long long>(st.superseded));
    CHECK(static_cast<long long>(consumed.size()) == popped.load());
    CHECK(st.superseded > 0);
    CHECK(popped.load() > 0);

    std::vector<std::vector<int64_t>> clicks(kProducers), sliderSeq(kProducers);
    for (const auto& ev : consumed) {
        int owner = -1;
        for (int p = 0; p < kProducers; ++p) {
            if (ev.provider == "prov" + std::to_string(p)) owner = p;
        }
        CHECK(owner >= 0);
        if (owner < 0) continue;
        if (ev.type == "change" || ev.type == "commit") {
            CHECK(ev.hasValue);
            sliderSeq[static_cast<size_t>(owner)].push_back(ev.leaseEpoch);
        } else {
            CHECK(!ev.hasValue && ev.valueMilli == 0);
            CHECK(ev.type == "click" || ev.type == "more");
            clicks[static_cast<size_t>(owner)].push_back(ev.leaseEpoch);
        }
    }
    for (int p = 0; p < kProducers; ++p) {
        const std::vector<int64_t>& c = clicks[static_cast<size_t>(p)];
        const std::vector<int64_t>& s = sliderSeq[static_cast<size_t>(p)];
        CHECK(!c.empty());
        CHECK(!s.empty());
        // Same-slot FIFO: surviving tags are strictly increasing even after oldest drops.
        for (size_t k = 1; k < c.size(); ++k) CHECK(c[k] > c[k - 1]);
        for (size_t k = 1; k < s.size(); ++k) CHECK(s[k] > s[k - 1]);
        // Latest-wins tail: the very last slider event enqueued for the slot is delivered last.
        CHECK(!s.empty() && s.back() == lastSlider[p].load());
        CHECK(!c.empty() && c.back() == 1499); // last discrete tag for this producer is the final odd i
    }
}

int main() {
    TestSliderLatestWins();
    TestSliderSlotsIndependent();
    TestDiscreteFifoDepth();
    TestDiscreteSlotsIsolatedAndRoundRobin();
    TestGlobalPending256();
    TestSlotCaps();
    TestEventShapeValidation();
    TestClearAndGeneration();
    TestRoundRobinMixedAndPopHelpers();
    TestConcurrency();
    if (fails == 0) std::printf("v2_outbox_tests: PASS (%lld checks)\n", checks);
    else std::printf("v2_outbox_tests: FAIL count=%d (%lld checks)\n", fails, checks);
    return fails ? 1 : 0;
}
