// Executable specification of the widget interaction state machine.
// Mirrors hook_tap.cpp's FinalizeDeckInteraction / PumpDeckInteractionsOnUI /
// UpdateDeckWidgetUI rules against a fake slider + clock. The real WinRT renderer
// is additionally exercised end-to-end in the isolated VM (see docs/TEST-REPORT.md).
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <string>
#include <vector>

struct Machine {
    enum class I { Idle, PointerActive, Finishing, KeyboardDirty, AwaitingResponse };
    I intr = I::Idle;
    bool alive = true, effective = true, dirty = false, pending = false, lastValid = false;
    uint32_t pointer = 0;
    int64_t pendingM = 0, lastM = 0, awaitM = 0;
    int64_t now = 0, lastSend = 0, lastInput = 0, finishAt = 0, awaitUntil = 0;
    double sliderValue = 40;
    std::vector<std::pair<std::string, int64_t>> out;
    static int64_t M(double v) { return (int64_t)(v * 1000.0 + (v >= 0 ? 0.5 : -0.5)); }
    double q(double v) { double mn = 20, mx = 100, st = 5; if (v < mn) v = mn; if (v > mx) v = mx; double n = (v - mn) / st + 0.5; double r = mn + (int64_t)n * st; return r > mx ? mx : r; }
    void cancel() { intr = I::Idle; pointer = 0; pending = dirty = lastValid = false; awaitUntil = 0; }
    void send(const char* t, int64_t m) { if (!effective) return; out.emplace_back(t, m); }
    void valueChanged(double v) { // e.NewValue from a real slider change
        if (!effective) return;
        now += 10;
        if (intr == I::Idle || intr == I::AwaitingResponse) { intr = I::KeyboardDirty; awaitUntil = 0; }
        dirty = true; lastInput = now;
        int64_t m = M(q(v));
        if (!lastValid || now - lastSend >= 33) { send("change", m); lastM = m; lastValid = true; lastSend = now; pending = false; }
        else { pendingM = m; pending = true; }
    }
    void pointerPress(uint32_t id) {
        if (!alive || !effective || intr == I::PointerActive) return;
        if (intr == I::Finishing || intr == I::KeyboardDirty) finalize();
        intr = I::PointerActive; pointer = id; awaitUntil = 0; dirty = pending = lastValid = false; lastInput = now;
    }
    void pointerRelease(uint32_t id, bool lost = false) {
        if (!alive) return;
        if (intr == I::PointerActive && (lost || pointer == 0 || pointer == id)) { intr = I::Finishing; finishAt = now; pointer = 0; }
        else if (lost && intr == I::Finishing) { finishAt = now; pointer = 0; }
    }
    void lostFocus() { if (intr == I::KeyboardDirty) lastInput = 0; }
    void finalize() {
        if (!alive) return;
        bool d = dirty && effective;
        pointer = 0;
        if (!d) { intr = I::Idle; pending = lastValid = false; awaitUntil = 0; return; }
        int64_t m = M(q(sliderValue));
        intr = I::AwaitingResponse; awaitM = m; awaitUntil = now + 500;
        if (!lastValid || pending || lastM != m) send("change", m);
        bool ok = true; out.emplace_back("commit", m); // send success
        pending = dirty = false; lastM = m; lastValid = true; lastSend = now;
        if (!ok) cancel();
    }
    void pump() {
        now += 10;
        if (!effective) { if (intr != I::Idle) cancel(); return; }
        auto a = intr;
        if ((a == I::PointerActive || a == I::Finishing || a == I::KeyboardDirty) && pending && now - lastSend >= 33) {
            send("change", pendingM); lastM = pendingM; lastValid = true; lastSend = now; pending = false;
        }
        if (a == I::Finishing && now >= finishAt + 1) finalize();
        else if (a == I::KeyboardDirty && (lastInput == 0 || now - lastInput >= 250)) finalize();
        else if (a == I::AwaitingResponse && now >= awaitUntil) { sliderValue = 40; intr = I::Idle; awaitUntil = 0; }
    }
    void remote(double v, bool online, bool enabled = true) {
        double oldEff = effective; effective = online && enabled;
        if (!effective && intr != I::Idle) cancel();
        if (intr == I::Idle) sliderValue = v;
        else if (intr == I::AwaitingResponse && M(q(v)) == awaitM) { intr = I::Idle; awaitUntil = 0; sliderValue = v; }
        (void)oldEff;
    }
};

static int fails = 0;
#define CHECK(x) do { if (!(x)) { std::printf("FAIL line %d: %s\n", __LINE__, #x); ++fails; } } while (0)

int main() {
    {   // press -> no movement -> release: next tick returns Idle, no ghost event, then recovers
        Machine m; m.pointerPress(1); m.remote(65, true); CHECK(m.intr == Machine::I::PointerActive); // must not apply during active
        m.pointerRelease(1); m.pump(); CHECK(m.intr == Machine::I::Idle); CHECK(m.out.empty()); CHECK(m.pointer == 0);
        m.remote(65, true); CHECK(m.sliderValue == 65); m.pointerPress(2); CHECK(m.intr == Machine::I::PointerActive);
    }
    {   // drag changes and release commits latest value exactly once
        Machine m; m.pointerPress(1); m.sliderValue = 55; m.valueChanged(55); m.sliderValue = 75; m.valueChanged(75);
        m.pointerRelease(1); m.pump();
        CHECK(m.intr == Machine::I::AwaitingResponse); CHECK(m.out.back().first == "commit" && m.out.back().second == 75000);
        int commits = 0; for (auto& e : m.out) if (e.first == "commit") ++commits; CHECK(commits == 1); CHECK(m.awaitM == 75000);
    }
    {   // awaiting: unrelated remote value ignored, matching remote confirms, timeout rolls back
        Machine m; m.pointerPress(1); m.sliderValue = 65; m.valueChanged(65); m.pointerRelease(1); m.pump();
        m.remote(50, true); CHECK(m.intr == Machine::I::AwaitingResponse); CHECK(m.sliderValue == 65);
        m.remote(65, true); CHECK(m.intr == Machine::I::Idle); CHECK(m.sliderValue == 65);
        Machine t; t.pointerPress(1); t.sliderValue = 70; t.valueChanged(70); t.pointerRelease(1); t.pump(); t.remote(55, true);
        for (int i = 0; i < 60 && t.intr == Machine::I::AwaitingResponse; ++i) t.pump();
        CHECK(t.intr == Machine::I::Idle); CHECK(t.sliderValue == 40); // rollback uses latest authoritative def (still default)
    }
    {   // keyboard debounce 250ms, LostFocus accelerates, pending change suppressed by commit
        Machine m; m.sliderValue = 55; m.valueChanged(55); CHECK(m.intr == Machine::I::KeyboardDirty); m.pump(); CHECK(m.intr == Machine::I::KeyboardDirty);
        m.sliderValue = 60; m.valueChanged(60); m.sliderValue = 65; m.valueChanged(65); // 10ms apart -> pending coalesces
        m.lostFocus(); m.pump(); CHECK(m.intr == Machine::I::AwaitingResponse); CHECK(m.out.back().first == "commit" && m.out.back().second == 65000);
        Machine k; k.sliderValue = 55; k.valueChanged(55); for (int i = 0; i < 30; ++i) k.pump(); CHECK(k.intr == Machine::I::AwaitingResponse);
    }
    {   // preemption: new press finalizes dirty previous, ignores second active pointer
        Machine m; m.pointerPress(1); m.sliderValue = 55; m.valueChanged(55); m.pointerRelease(1); m.pointerPress(2); // preempts Finishing
        bool oldCommit = false; for (auto& e : m.out) if (e.first == "commit" && e.second == 55000) oldCommit = true;
        CHECK(oldCommit); CHECK(m.intr == Machine::I::PointerActive); CHECK(m.pointer == 2); // new pointer remained active
        m.pointerPress(3); CHECK(m.pointer == 2);
        m.remote(90, true); CHECK(m.sliderValue == 55); // Awaiting old ignored but new press cleared waiting; remote not applied Active
    }
    {   // offline cancels any state and disables sends
        Machine m; m.pointerPress(1); m.sliderValue = 60; m.valueChanged(60); m.remote(60, false);
        CHECK(m.intr == Machine::I::Idle); CHECK(!m.effective); size_t n = m.out.size(); m.valueChanged(90); CHECK(m.out.size() == n);
        m.remote(40, true); CHECK(m.effective && m.sliderValue == 40);
    }
    if (fails == 0) std::printf("deck_state_tests: PASS (press-no-move, drag/commit, awaiting/timeout, keyboard, preemption, offline)\n");
    else std::printf("deck_state_tests: FAIL count=%d\n", fails);
    return fails ? 1 : 0;
}
