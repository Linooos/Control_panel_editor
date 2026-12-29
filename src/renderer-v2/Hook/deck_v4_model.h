#pragma once
// Control Model v4 renderer-side pure logic (no WinRT, no Win32).
//
// This module turns validated v4 snapshot DTOs (deck_snapshot_v4) into typed
// primitive props and implements the local interaction state machine described
// by docs/spec/control-model-v4.md section 5 and PLAN-v4 13.2:
//   * local pending / slider preview never overwrite authoritative `checked`;
//   * toggle/commit pending clears only on a matching ackOpId at a newer
//     stateRev, on explicit invalidation, or at the 10s local timeout;
//   * rejected outgoing events clear pending/preview and are never retried;
//   * slider `change` belongs to the current gesture; a second drag while a
//     `commit` is in flight is accepted locally and only the newest desired
//     value is kept queued; it is sent as a fresh commit once the in-flight
//     operation clears (latest-wins; older commits are not retried);
//   * split main and `more` carry independent in-flight state.
//
// All timestamps are milliseconds. Tests use a synthetic clock; the Hook uses
// Unix epoch milliseconds for its own local pending deadlines. The Hub's
// `pending.deadline` is expressed on the Hub's monotonic clock, so it is kept
// as opaque wire data and is never compared with the renderer's local clock.

#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

#include "deck_snapshot_v4.h"

namespace wcbv4 {

inline constexpr std::uint64_t kPendingTimeoutMs = 10000;
inline constexpr std::uint64_t kChangeThrottleMs = 40;
inline constexpr std::uint64_t kKeyboardCommitIdleMs = 250;
inline constexpr std::uint64_t kEphemeralTimeoutMs = 5000;
inline constexpr const char* kDefaultMoreGlyphUtf8 = "\xEE\x9C\x8D"; // U+E70D template-fixed chevron

struct SliderPropsV4 {
    double min = 0.0;
    double max = 100.0;
    double step = 1.0;
    double value = 0.0;
    std::string unit;
    bool show_value = true;
};

enum class TrailingModeV4 { Click, Toggle };

// Typed closed-set props for all seven primitives. Fields that do not apply to
// `kind` stay at their defaults. `checked` is always the authoritative value
// as received in `props`; pending desired values live in ItemStateV4 only.
struct ItemPropsV4 {
    std::string kind;
    bool visible = true;
    bool enabled = true;
    bool busy = false;
    std::string automation_name;
    std::string status;
    std::string status_text;
    std::string error_code;

    // v4.button / v4.state_button / v4.split_state_button
    std::string variant = "standard";
    std::string label;
    std::string glyph;
    bool has_label = false;
    bool has_glyph = false;
    bool checked = false;
    std::string more_glyph; // empty => template-fixed default
    bool has_more_glyph = false;
    bool more_enabled = true;

    // v4.icon
    std::string icon_size = "medium";
    std::string tone = "default";

    // v4.text
    std::string text;
    std::string typography = "body";
    int max_lines = 1;

    // v4.slider
    SliderPropsV4 slider;

    // v4.slider_trailing_button
    TrailingModeV4 trailing_mode = TrailingModeV4::Click;
    std::string trailing_glyph;

    // v4.spacer: blank transparent layout primitive (DIP width and/or star grow)
    double spacer_width = 0.0;
    bool spacer_grow = false;
};

struct ItemModelV4 {
    ItemV4 raw; // original validated DTO item (props_json + envelope)
    std::string id;
    std::string slot;
    std::string kind;
    std::int64_t state_rev = 0;
    bool has_ack = false;
    std::string ack_op_id;
    ItemPropsV4 props;
    bool has_pending = false;
    PendingV4 pending;
};

struct GroupModelV4 {
    std::string id;
    std::string title;
    std::string template_id;
    std::vector<ItemModelV4> items;
};

struct ProviderModelV4 {
    std::string id;
    std::string title;
    std::int64_t order = 0;
    bool online = false;
    std::vector<GroupModelV4> groups;
};

struct UiModelV4 {
    std::int64_t seq = 0;
    bool truncated = false;
    std::vector<ProviderModelV4> providers;
};

// ---------------------------------------------------------------------------
// Template frame contract (shared by the Hook renderer, native tests and the
// App read-only preview). Row heights are fixed design metadata: template
// roots take exactly this DIP height and center every child vertically; child
// controls keep their intrinsic heights and never grow the row. Unknown
// template ids are not rows and return known == false.
// ---------------------------------------------------------------------------

inline constexpr double kTemplateSliderRowHeightV4 = 42.0;
inline constexpr double kTemplateSliderWithStateHeightV4 = 42.0;
inline constexpr double kTemplateInfoRowHeightV4 = 60.0;
inline constexpr double kTemplateActionTileHeightV4 = 48.0;
inline constexpr double kTemplateSplitTileHeightV4 = 48.0;

struct TemplateFrameV4 {
    bool known = false;
    double height = 0.0; // fixed template-root height in DIP (0 for unknown)
};

constexpr TemplateFrameV4 TemplateFrameForV4(std::string_view template_id) {
    if (template_id == "v4.slider_row") {
        return TemplateFrameV4{ true, kTemplateSliderRowHeightV4 };
    }
    if (template_id == "v4.slider_with_state") {
        return TemplateFrameV4{ true, kTemplateSliderWithStateHeightV4 };
    }
    if (template_id == "v4.info_row") {
        return TemplateFrameV4{ true, kTemplateInfoRowHeightV4 };
    }
    if (template_id == "v4.action_tile") {
        return TemplateFrameV4{ true, kTemplateActionTileHeightV4 };
    }
    if (template_id == "v4.split_tile") {
        return TemplateFrameV4{ true, kTemplateSplitTileHeightV4 };
    }
    return TemplateFrameV4{};
}

// ---------------------------------------------------------------------------
// Provider section plan (pure, shared by the Hook renderer and tests)
//
// Control Center groups all groups of one provider into a single top-level
// section. Only providers that actually have groups produce a section, in
// provider/snapshot order; groups keep their deployment order inside it.
// Sections after the first get a plugin-owned divider; inner groups use a
// smaller gap and no divider.
// ---------------------------------------------------------------------------

inline constexpr double kProviderSectionInnerGroupGapV4 = 4.0;
inline constexpr double kProviderSectionDividerThicknessV4 = 1.0;
inline constexpr double kProviderSectionDividerGapV4 = 8.0;

struct ProviderSectionPlanV4 {
    std::size_t provider_index = 0;
    std::vector<std::size_t> group_indices;
};

std::vector<ProviderSectionPlanV4> PlanProviderSectionsV4(
    const std::vector<ProviderModelV4>& providers);

// The divider belongs above every section except the first. A single section
// therefore never shows a divider, and an empty plan shows nothing.
inline bool ProviderSectionHasDividerBeforeV4(const std::vector<ProviderSectionPlanV4>& plan,
                                              std::size_t section_index) {
    return section_index > 0 && section_index < plan.size();
}

// ---------------------------------------------------------------------------
// Props / model materialisation
// ---------------------------------------------------------------------------

// Parse the validated flat `props` object of one item into typed fields.
// Fails closed on malformed JSON / wrong types / unknown keys and writes a
// short diagnostic (never contains untrusted token values) to *err.
bool ParseItemPropsV4(const ItemV4& item, ItemPropsV4* out, std::string* err = nullptr);

// Build the typed UI model from a parsed snapshot. Fails closed: on any error
// *out is cleared and no partial model is returned.
bool BuildUiModelV4(const SnapshotV4& snapshot, UiModelV4* out, std::string* err = nullptr);

// ---------------------------------------------------------------------------
// Wire events
// ---------------------------------------------------------------------------

struct EventV4 {
    std::string type;      // click | toggle | more | change | commit
    std::string group_id;
    std::string item_id;
    std::string op_id;     // omitted for change
    std::string gesture_id; // change / commit only
    bool has_value = false;
    bool bool_value = false;
    double number_value = 0.0;
};

// Serialise one standard v4 event. Field order is deterministic:
// schemaVersion,type,groupId,itemId,opId?,value?,gestureId?.
std::string BuildEventJsonV4(const EventV4& event);

// Slider helpers.
double QuantizeSliderV4(double min, double max, double step, double raw);
std::string FormatSliderV4(double value, double step, const std::string& unit);

// Identifier helpers. `session` must already use [A-Za-z0-9:_.-] only.
std::string MakeOpIdV4(const std::string& session, std::uint64_t counter);
std::string MakeGestureIdV4(const std::string& session, std::uint64_t counter);

// ---------------------------------------------------------------------------
// Spacer layout planning (pure, shared by renderer and tests)
// ---------------------------------------------------------------------------

enum class TrackKindV4 { Auto, Star, Zero };

struct SpacerLayoutPlanV4 {
    TrackKindV4 spacer_track = TrackKindV4::Auto;
    // Only meaningful when has_main_slider is true (slider rows).
    TrackKindV4 main_track = TrackKindV4::Auto;
    double main_width = 0.0; // 0 => automatic width (NaN in XAML), 120 => compact fixed column
};

// Dynamic layout plan for an optional spacer slot. A hidden spacer never
// keeps a Star/Pixel column; when it is the Star spacer of a slider row, the
// slider switches from compact 120 DIP to the row's Star column and back.
SpacerLayoutPlanV4 PlanSpacerLayoutV4(bool has_spacer_slot, bool visible, bool grow,
                                      bool has_main_slider);

// ---------------------------------------------------------------------------
// Local interaction state machine (one per item)
// ---------------------------------------------------------------------------

enum class PendingKindV4 { None, Toggle, Commit, Click, More };

struct ItemStateV4 {
    ItemModelV4 item;          // latest authoritative snapshot item
    bool online = false;       // provider.online from snapshot
    bool has_link = false;
    std::uint64_t link_generation = 0;

    // Main pending slot (toggle / commit / click).
    bool local_pending = false;
    PendingKindV4 local_kind = PendingKindV4::None;
    std::string local_op_id;
    std::int64_t pending_base_rev = 0;
    bool pending_desired_bool = false;
    double pending_desired_number = 0.0;
    std::uint64_t pending_since_ms = 0;
    std::uint64_t pending_deadline_ms = 0;
    // Latest-wins successor for a slider commit. While a commit is in flight
    // (or a snapshot pending occupies the item), a newer drag release is kept
    // here instead of being sent immediately (Hub has one pending slot per
    // item and would reject it with "pending"). Only the newest value is kept;
    // PromoteQueuedCommit turns it into the next local pending once the slot
    // is free. Never used by toggle/click/more.
    bool has_queued_commit = false;
    double queued_commit_value = 0.0;
    std::string queued_commit_op_id;
    std::string queued_commit_gesture_id;
    // Set when our own pending times out/rejects while the last snapshot still
    // echoed the same Hub pending; that echo is ignored until it changes.
    std::string stale_pending_op;

    // Split secondary slot; independent of the main pending slot.
    bool more_inflight = false;
    std::string more_op_id;
    std::uint64_t more_since_ms = 0;

    // Slider gesture/preview.
    bool dragging = false;
    bool pointer_down = false;
    std::string gesture_id;
    bool has_preview = false;
    double preview_value = 0.0;
    bool commit_dirty = false;
    std::uint64_t last_change_sent_ms = 0;
    std::uint64_t last_value_input_ms = 0;

    ItemStateV4() = default;
    explicit ItemStateV4(const ItemModelV4& m) : item(m) {}

    void ResetLocal();

    bool IsInteractive() const;
    bool HasMainPending() const;    // local pending or live snapshot pending
    bool HasQueuedCommit() const { return has_queued_commit; }
    bool PendingForDisplay() const; // main pending, queued commit, or split more in flight
    bool LocalMainPending() const { return local_pending; }
    bool MorePending() const { return more_inflight; }

    // Authoritative values only for checked; slider preview is explicit below.
    bool DisplayChecked() const { return item.props.checked; }
    double DisplaySliderValue() const;

    // Apply one authoritative snapshot item. `link_generation` increments on
    // reconnect/Hub identity change and clears all local pending/preview.
    void ApplySnapshot(const ItemModelV4& incoming, bool provider_online,
                       std::uint64_t now_ms, std::uint64_t link_generation);

    // Expire local pending/preview. Returns true if any state changed.
    bool Tick(std::uint64_t now_ms);
    bool KeyboardCommitReady(std::uint64_t now_ms) const;
    bool MoreTimedOut(std::uint64_t now_ms) const;

    // Button-like actions. Each returns true and fills *out on acceptance.
    bool BeginClick(std::uint64_t now_ms, const std::string& op_id,
                    EventV4* out, std::string* err = nullptr);
    bool BeginToggle(std::uint64_t now_ms, const std::string& op_id,
                     EventV4* out, std::string* err = nullptr);
    // Primitive-layer adapters: the visual layer already chose and validated
    // the requested target/gesture. These still enforce effective state and
    // pending gating before any event may leave the renderer.
    bool AdoptToggle(std::uint64_t now_ms, const std::string& op_id, bool desired,
                     EventV4* out, std::string* err = nullptr);
    bool BeginMore(std::uint64_t now_ms, const std::string& op_id,
                   EventV4* out, std::string* err = nullptr);
    bool AdoptCommit(std::uint64_t now_ms, const std::string& op_id,
                     const std::string& gesture_id, double value,
                     EventV4* out_commit, std::string* err = nullptr);
    // Latest-wins commit adapter used by the renderer: when the item already
    // has a main pending operation or a queued value, the newest value simply
    // replaces the queue and the preview follows it (*out_queued = true, no
    // event is ready to send yet). Otherwise behaves like AdoptCommit and
    // fills *out_commit for immediate sending.
    bool AdoptCommitLatest(std::uint64_t now_ms, const std::string& op_id,
                           const std::string& gesture_id, double value,
                           EventV4* out_commit, bool* out_queued,
                           std::string* err = nullptr);
    // Promote the queued newest commit into the local pending slot once no
    // main pending operation and no active gesture remain. Fills *out_commit
    // (with the queued opId/gestureId) when true. Does not send anything.
    bool PromoteQueuedCommit(std::uint64_t now_ms, EventV4* out_commit);
    bool CanSendChange() const { return IsInteractive() && !HasMainPending() && !has_queued_commit; }

    // Slider gesture lifecycle.
    bool BeginSliderGesture(std::uint64_t now_ms, const std::string& gesture_id,
                            bool pointer, std::string* err = nullptr);
    bool OnSliderPointerPressed(std::uint64_t now_ms, const std::string& gesture_id,
                                std::string* err = nullptr);
    bool UpdateSliderValue(double raw_value, std::uint64_t now_ms,
                           EventV4* out_change, bool* emit_change,
                           std::string* err = nullptr);
    bool CommitSlider(std::uint64_t now_ms, const std::string& op_id,
                      EventV4* out_commit, std::string* err = nullptr);
    // Pointer release / capture-lost: commits iff a value actually changed;
    // otherwise discards the gesture ("no confirmation action, no commit").
    // Returns true when a gesture was active (state consumed), false otherwise.
    bool OnSliderPointerReleased(std::uint64_t now_ms, const std::string& op_id,
                                 EventV4* out_commit, bool* committed,
                                 std::string* err = nullptr);
    // PointerCanceled: discard preview, never fabricate a commit.
    bool OnSliderPointerCanceled();

    // Drop an in-progress gesture/preview without emitting any event.
    void DiscardSliderGesture();

    // Result of the HTTP POST for an event we queued.
    // Toggle/commit accepted => keep local pending until ack/timeout.
    // Click/more accepted or rejected => clear in-flight slot.
    // Any rejection => clear pending/preview; never retry.
    bool OnEventResult(const std::string& op_id, bool accepted,
                       std::uint64_t now_ms);
};

} // namespace wcbv4
