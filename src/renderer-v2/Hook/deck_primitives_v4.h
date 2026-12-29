#pragma once
// deck_primitives_v4.h - native WinUI 3 primitives for Control Model v4.
//
// This unit is the visual layer only. It creates the eight closed-set v4
// primitives from an ItemV4 (validated `props_json`), paints their local
// visual state, and reports user intent through PrimitiveCallbacks. It never
// parses Hub envelopes, decides business state, sends network traffic, or
// changes `checked` optimistically. Authoritative props and pending/ack
// lifetime stay with the caller.
//
// Threading: every function, including dispose(), must be called on the UI
// thread that owns the XAML objects. No XAML, script, URL, image, or remote
// resource is loaded. Controls are built from native Button, Slider, Grid,
// Border, StackPanel, FontIcon, and TextBlock elements. No control owns a
// waiting ring/dots marker or animates its layout while pending; the host
// renderer owns one global activity badge for the whole Control Center.
//
// Quick start (per item, in a template slot):
//   wcbv4::PrimitiveCallbacks cb;
//   cb.on_event = [this](const wcbv4::PrimitiveEvent& ev) {
//       // translate ev to the renderer's outbox; ev already carries the
//       // generated op_id / gesture_id and target value.
//   };
//   auto visual = wcbv4::create_primitive(item, actualTheme, cb);
//   if (visual) slotHost.Children().Append(visual->Root());
//
//   // On authoritative update:
//   visual->update(newItem);                  // props only, never reads item.pending
//   visual->set_offline(!providerOnline);
//   visual->set_pending(displayPending);      // std::nullopt clears main pending guard
//   visual->set_more_pending(morePending);    // split secondary region, independent
//
//   // On unload / slot replacement (before dropping the last shared_ptr):
//   visual->dispose();
//
// Pending feedback:
//   `set_pending` accepts the wire PendingV4 types "toggle" and "commit".
//   It also accepts locally constructed PendingV4 values with type "click" so
//   the renderer can mirror its own in-flight click slot without inventing
//   another DTO. "click"/"more" never travel in a snapshot.
//   * v4.button: "click" (blocks re-entry; layout/glyph stay unchanged).
//   * v4.state_button: "toggle" or "click" (blocks re-entry; layout/glyph stay
//     unchanged).
//   * v4.split_state_button: `set_pending` controls the main region
//     ("toggle"/"click"); `set_more_pending` controls the secondary region
//     ("more"). The two regions and their re-entrancy guards are independent,
//     so main pending and more in-flight can coexist (model `busy` and main
//     pending never block an enabled more region). Neither region changes
//     glyph visibility, content alignment or layout columns while waiting.
//   * v4.slider: "commit" (keeps the local/preview value; the slider is
//     temporarily non-interactive while the commit is pending, and becomes
//     draggable again on ack, rejection or timeout). No trailing wait column
//     is added or shown.
//   * v4.slider_trailing_button: "click" or "toggle" matching its mode.
//   * v4.spacer: transparent, non-hit-test, non-focusable blank layout element;
//     fixed DIP width or star-grow stretch; no events or pending semantics.
//
// Global activity feedback:
//   Controls only retain disabled/opacity/pending guards. While any displayed
//   interactive item is busy or PendingForDisplay(), the host renderer shows
//   one fixed-size overlay badge cycling •/••/••• every 300 ms (deck_v4_wait.h).
//   Multiple items may be pending concurrently; the badge never blocks input.
//
// Local state:
//   * checked is always the last authoritative value. Clicking a state button
//     emits toggle(desired = !checked); it does not flip the visual before a
//     new ItemV4 arrives.
//   * busy invalidates main-region pending and slider preview. disabled/offline/
//     visible=false invalidate every pending (including split more) and slider
//     preview. Re-enabling only shows the latest authoritative props. Split
//     `more` keeps its own pending even while the main region is busy.
//   * Button hover/pressed/focus/disabled feedback comes from native WinUI
//     Button templates layered over measured v2 surface tokens. Slider uses the
//     native Slider template plus explicit gesture tracking.
//   * Pass ElementTheme::Light or Dark; Default uses the conservative dark
//     fallback (same convention as the measured v2 tile palette).

#include <functional>
#include <memory>
#include <optional>
#include <string>
#include <string_view>

#include <winrt/Windows.UI.Xaml.h>

#include "deck_snapshot_v4.h"

namespace wcbv4 {

namespace wux = winrt::Windows::UI::Xaml;

// ---------------------------------------------------------------------------
// Events emitted by primitives
// ---------------------------------------------------------------------------

enum class PrimitiveEventType {
    Click,   // v4.button, split main in Click mode, trailing click
    Toggle,  // v4.state_button, split main in Toggle mode, trailing toggle
    More,    // v4.split_state_button secondary region
    Change,  // v4.slider preview (no op_id)
    Commit,  // v4.slider final intent (has op_id + gesture_id)
};

// Wire type name: "click", "toggle", "more", "change", or "commit".
const char* primitive_event_type_name(PrimitiveEventType type);

// One user intent. Field presence follows docs/spec/control-model-v4.md §5:
//   Click / More : op_id, no value, no gesture_id
//   Toggle       : op_id + bool_value
//   Change       : gesture_id + number_value, no op_id
//   Commit       : op_id + gesture_id + number_value
// item_id is the ItemV4.id active when the event was emitted. The ids already
// satisfy ^[A-Za-z0-9:_.-]{1,64}$ (custom generators are validated; invalid or
// empty output falls back to the built-in process-unique generator).
struct PrimitiveEvent {
    PrimitiveEventType type = PrimitiveEventType::Click;
    std::string item_id;
    std::optional<std::string> op_id;
    std::optional<std::string> gesture_id;
    std::optional<bool> bool_value;
    std::optional<double> number_value;

    bool is_confirmable() const {
        return type == PrimitiveEventType::Click || type == PrimitiveEventType::Toggle ||
               type == PrimitiveEventType::More || type == PrimitiveEventType::Commit;
    }
};

struct PrimitiveCallbacks {
    // Required to receive user intent. Invoked synchronously on the UI thread.
    // Exceptions thrown by the callback are contained so WinUI event dispatch
    // is not unwound; the event is not retried.
    std::function<void(const PrimitiveEvent&)> on_event;

    // Optional id generators. When unset (or when a generator throws/returns an
    // invalid token), primitives use an opaque process-unique id.
    std::function<std::string()> make_op_id;
    std::function<std::string()> make_gesture_id;
};

// v4.split_state_button main region semantics are template-fixed. Toggle is
// the default; set Click only for a template that declares a click main action.
enum class SplitMainAction {
    Toggle,
    Click,
};

struct PrimitiveCreateOptions {
    SplitMainAction split_main_action = SplitMainAction::Toggle;
};

// ---------------------------------------------------------------------------
// PrimitiveVisual
// ---------------------------------------------------------------------------

class PrimitiveVisual {
public:
    virtual ~PrimitiveVisual() = default;

    // Root XAML element for the template slot. Non-null for every object
    // returned by create_primitive. Never attach the same root to two parents.
    virtual wux::UIElement Root() const = 0;

    virtual const std::string& kind() const = 0;

    // False when props were malformed/invalid or update() was given a different
    // kind. The root then stays Collapsed and inert until a valid same-kind
    // update arrives.
    virtual bool valid() const = 0;

    // Apply authoritative item props. Uses item.id, item.kind, props_json.
    // item.pending is deliberately ignored; call set_pending explicitly.
    // Passing a different kind fails closed (root Collapsed, no interaction).
    virtual void update(const ItemV4& item) = 0;

    // Provider/link online flag. Offline dims the visual, blocks interaction,
    // and clears pending/preview. set_offline(false) does not restore old
    // pending or preview.
    virtual void set_offline(bool offline) = 0;

    // Local pending guard for the main region, see the pending rules at the
    // top of this file. nullopt clears pending. A non-matching type also
    // clears it. Waiting never changes control geometry, glyphs or columns;
    // global waiting feedback is the host's single activity badge. For
    // split_state_button this never changes the more region.
    virtual void set_pending(const std::optional<PendingV4>& pending) = 0;

    // Deprecated no-op kept for source compatibility. Controls never render
    // per-control waiting markers; the host renderer drives its own global
    // activity indicator with deck_v4_wait.h.
    virtual void set_wait_phase(unsigned phase) {}

    // Independent secondary-region waiting feedback for split_state_button
    // (type "more"). No-op for every other primitive. nullopt clears only the
    // more guard; the main pending state is untouched.
    virtual void set_more_pending(const std::optional<PendingV4>&) {}

    // Lightweight per-tick hook driven by the renderer's UI tick (same cadence
    // as set_wait_phase). Sliders use it as a safety net to notice that the
    // physical pointer button was released when no PointerReleased /
    // PointerCaptureLost routed event reached the primitive. No-op for every
    // other primitive.
    virtual void on_tick() {}

    // Drop any in-progress slider gesture and local preview, then resynchronise
    // the thumb/value text to the latest authoritative props (or to a still
    // active pending commit's desired value). No event is emitted. No-op for
    // non-slider primitives. Safe to call after a rejected/timed-out commit or
    // when clearing UI state defensively.
    virtual void reset_preview() {}

    // Detach event handlers and drop callbacks. Idempotent. Call on the UI
    // thread before replacing/unloading the slot. The root may remain alive
    // externally, but is permanently inert after dispose().
    virtual void dispose() = 0;
};

// True for exactly the eight compiled v4 kinds.
bool is_supported_primitive_kind(std::string_view kind);

// Create one native visual. theme should be the host's ActualTheme (Light or
// Dark). Returns nullptr only for an unsupported kind; malformed props for a
// supported kind produce an inert, Collapsed visual with valid() == false.
std::shared_ptr<PrimitiveVisual> create_primitive(
    const ItemV4& item,
    wux::ElementTheme theme,
    PrimitiveCallbacks callbacks = {},
    PrimitiveCreateOptions options = {});

} // namespace wcbv4
