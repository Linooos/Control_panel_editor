#pragma once
// Renderer v2 pure layout planner (PLAN-v2 DRAFT-2 sections 0.2, 0.3, 0.7).
//
// Scope and non-goals
// -------------------
// Pure C++20 / standard library only: no WinRT, no Win32, no renderer or
// resource loading. This module computes *numbers and identities*, not XAML.
// It never touches the native ItemsSource, transforms, sizing, hit testing, or
// the native tile grid. The caller remains responsible for constructing the
// controls and for applying the returned widths / overlay rectangles.
//
// Geometry is expressed in DIP as finite IEEE-754 doubles. Integer counts and
// compiled/catalog DIP bounds remain integers. Inputs are never mutated.
//
// All native geometry is CALLER-INJECTED through V2LayoutMetrics. The real
// native row width, icon/button hit areas, slider bounds, text percentages,
// and tile cell metrics have not been measured by this module. A
// value-initialised V2LayoutMetrics{} is deliberately invalid; there is no
// hidden production fallback. The numbers below are an ENGINEERING
// PLACEHOLDER ONLY for illustrating how a caller fills the struct -- they are
// not native measurements and must not be shipped as if they were:
//
//   V2LayoutMetrics example;              // placeholder, not measured truth
//   example.rowAvailableWidthDip = 640.0; // content box, padding already removed
//   example.horizontalGapDip = 8.0;
//   example.iconWidthDip = 24.0;
//   example.buttonWidthDip = 36.0;
//   example.sliderMinDip = 96;
//   example.sliderMaxDip = 480;
//   example.textMaxFraction = 0.35;
//   example.textFallbackDip = 64.0;
//   example.textMinDip = 16.0;            // optional hard floor; 0 is allowed
//   example.tileColumns = 3;
//   example.tileCellWidthDip = 160.0;
//   example.tileCellHeightDip = 92.0;
//   example.tileGapXDip = 8.0;
//   example.tileGapYDip = 12.0;
//   example.tileExistingSlots = 0;
//   example.tileOriginXDip = 0.0;
//   example.tileOriginYDip = 0.0;
//
// Metric contract (V2LayoutMetrics)
// ---------------------------------
//   rowAvailableWidthDip  finite > 0. Horizontal content width after the
//                         caller has removed any row padding; this planner does
//                         not subtract padding a second time.
//   horizontalGapDip      finite >= 0. One gap between each adjacent pair of
//                         primitives in a row: gap count is items.size() - 1.
//   iconWidthDip          finite > 0. Fixed width of every icon primitive.
//   buttonWidthDip        finite > 0. Fixed width of every button.icon
//                         primitive.
//   sliderMinDip          integer >= 96. Lower bound for a fill slider.
//   sliderMaxDip          integer <= 480 and >= sliderMinDip. Upper bound for
//                         a fill slider. Together these must lie in [96, 480].
//   textMaxFraction      finite, strictly between 0 and 1. Fraction of
//                         rowAvailableWidthDip usable by one text.detail.
//   textFallbackDip       finite >= 0. Width used when no measurement exists;
//                         also the preferred lower reservation for text widths
//                         while it fits below the percentage cap.
//   textMinDip            finite >= 0. Hard lower bound for text.detail.
//                         Zero means no extra hard floor.
//   tileColumns           integer >= 1. Fixed number of overlay grid columns.
//   tileCellWidthDip      finite > 0. Overlay cell width.
//   tileCellHeightDip     finite > 0. Overlay cell height.
//   tileGapXDip           finite >= 0. Horizontal gap between overlay columns.
//   tileGapYDip           finite >= 0. Vertical gap between overlay rows.
//   tileExistingSlots     integer >= 0. Number of native/other slots already in
//                         the grid; provider tiles start after these slots.
//   tileOriginXDip/YDip   finite. Origin translation added to computed overlay
//                         x/y. Zero is the natural default; negatives are
//                         accepted because this is a relative overlay frame.
//   Derived tile pitches (cell + gap) must also be finite.
//
// A zero-filled metrics object is invalid by design. Bad metrics fail the
// whole call with error code "invalid_metrics", even if there are no rows or
// tiles to place. This validation also applies to tile columns even for an
// empty tiles array.
//
// Rows
// ----
// Rows are emitted in snapshot.rows order and each row's items in
// snapshot.items order. Every legacy v2 template declares a template-owned
// row frame (catalog frame {mode:"row", heightDip}); the planner copies its
// fixed height to V2RowLayout.frameHeightDip. There is no wrap, vertical
// stack, nesting, stretching, or custom template geometry. catalog.templates
// is consulted for the template kind/justify/frame and to reject an
// undeclared template id; catalog.primitives supplies slider preset bounds.
// Full proto2/template conformance remains the parser/Hub responsibility.
//
// Horizontal geometry by template:
//   fixed inline-slider   legacy rule (unchanged): fixed 8-gap style
//                         horizontalGapDip between items; a fill slider
//                         absorbs residual width; an exact fixed fit is
//                         allowed. Fixed templates are NOT subject to the
//                         stricter flex room rule below.
//   flex justify "start"  left aligned, fixed horizontalGapDip between each
//                         adjacent pair. Strict room rule: fixed widths +
//                         gaps + (when present) fill slider minimum must be
//                         strictly less than available width; equality or
//                         overflow rejects the row with row_no_room. A fill
//                         slider still takes residual width up to its maximum
//                         (so totalWidthDip may equal available width after
//                         the strict minimum check passed).
//   flex justify
//   "space-between"       all sliders must use a fixed integer DIP length. A
//                         fill slider rejects the row with the explicit
//                         diagnostic row_fill_slider_not_allowed (never
//                         treated as zero/minimum). With S = sum of item
//                         widths, S >= available rejects the row with
//                         row_no_room (positive slack required). For n > 1:
//                         first item flush left, last flush right, and each
//                         of the n-1 blanks is (available - S)/(n-1); no
//                         additional 8 DIP gap is added. For n == 1: left and
//                         right insets are each (available - w0)/2 (centered).
//
// Geometry fields: every planned item carries xDip (left edge within the row
// content box) and widthDip. V2RowLayout carries frameHeightDip, justify,
// leadingInsetDip, uniform gapDip between adjacent items (0 when n == 1),
// trailingInsetDip, totalWidthDip (sum of widths and inter-item gaps), and
// remainingWidthDip = available - totalWidthDip. leadingInsetDip +
// totalWidthDip + trailingInsetDip == available on every emitted row.
//
// For each snapshot item (slot, primitive, kernel), the planned primitive is:
//
//   icon          width = iconWidthDip. lengthWasFill = false.
//   button.icon   width = buttonWidthDip. lengthWasFill = false.
//   text.detail   width from the measurement key (provider,row,slot), or
//                 textFallbackDip when that key is absent. With
//                     U = floor(rowAvailableWidthDip * textMaxFraction),
//                 if U < textMinDip the whole row is skipped (row_no_room).
//                 Otherwise let
//                     L = min(max(textFallbackDip, textMinDip), U)
//                     W = clamp(measured-or-fallback, L, U).
//                 Thus a normal measured width is clamped to [fallback, cap],
//                 a missing measurement uses fallback and then the same clamp,
//                 and an oversized fallback is ellipsized to U as long as the
//                 explicit hard floor textMinDip still fits. No rounding is
//                 applied other than floor() for U. lengthWasFill = false.
//   slider        item.slider.length.fill == true:
//                     In a flex "space-between" template this is rejected at
//                     the row level with row_fill_slider_not_allowed.
//                     width = remaining after all other widths and all gaps,
//                     clamped to the intersection of [sliderMinDip,
//                     sliderMaxDip], the catalog preset [minDip,maxDip], and
//                     the compiled kernel bounds [96,480]. If remaining is
//                     below that intersection's minimum, the row is skipped
//                     (never squeezed or allowed to overflow). If remaining is
//                     above the maximum, width becomes the maximum and the
//                     unused space stays trailing whitespace.
//                     lengthWasFill = true.
//                 item.slider.length.fill == false:
//                     width = clamp(item.slider.length.dip, preset bounds
//                                   intersected with [96,480]).
//                     Fixed lengths are static catalog-governed sizes; the
//                     fill-only sliderMinDip/sliderMaxDip do not resize them.
//                     They still consume the row budget as fixed widths.
//                     lengthWasFill = false. A fixed length for a preset with
//                     allowFixed == false is fatal invalid_snapshot.
//                 At most one fill slider is supported per row; more is fatal
//                 invalid_snapshot (the protocol templates allow at most one).
//
// Gaps are reserved between every adjacent pair of primitives, regardless of
// kind or of a zero-width text result. Icons and buttons are never stretched.
// With no fill slider, the row is left aligned: totalWidthDip is the fixed
// sum and remainingWidthDip is simply unused trailing space. With a fill
// slider, its width absorbs the remaining space up to its upper bound.
//
// If any width/gap sum overflows the finite double range, or the final
// non-negative total exceeds rowAvailableWidthDip, the row is not emitted
// (row_no_room). For strict flex templates equality is also rejected as
// documented above.
// Every unplaceable row (insufficient room, empty fill-slider feasible range
// caused by caller metrics vs. catalog preset, or arithmetic overflow) is
// listed once in out.diagnostics as
//     V2LayoutDiagnostic{"row_no_room", provider, row}
// or V2LayoutDiagnostic{"row_fill_slider_not_allowed", provider, row} for a
// fill slider in a flex space-between row.
// and omitted from out.rows. This is a per-row, non-fatal outcome: the call
// returns true with out.ok == true and other rows are still planned.
//
// online / enabled
// ----------------
// An offline row is retained at its original position. RowLayout.online is
// the snapshot flag and effectiveEnabled is the row-level availability gate
// (currently equal to online; proto2 rows have no separate enabled field).
// A primitive carries:
//   stateEnabled = slider.state.enabled or button.enabled, taken from the
//                  snapshot; icon and text.detail have no enabled state and
//                  use true.
//   enabled      = row.online && stateEnabled.
// So a disabled slider alone does not disable its row or sibling primitives.
//
// Tiles
// -----
// snapshot.tiles is already in authoritative Hub order and is not re-sorted.
// Offline tiles (tile.online == false) are removed from the overlay and are
// omitted entirely. Because they are removed before slot assignment, the
// remaining online tiles are packed contiguously: i is the zero-based index
// among emitted online tiles, not the original snapshot index. (Offline tile
// omission is not a diagnostic.)
//
// For each emitted tile i, with start = tileExistingSlots:
//   slotIndex = start + i
//   col = slotIndex % tileColumns
//   row = slotIndex / tileColumns
//   xDip = tileOriginXDip + col * (tileCellWidthDip + tileGapXDip)
//   yDip = tileOriginYDip + row * (tileCellHeightDip + tileGapYDip)
//   widthDip = tileCellWidthDip; heightDip = tileCellHeightDip
// The slot/row/col integers never wrap. If the computed x/y is not finite,
// the call fails atomically with invalid_metrics. Emitted tiles always have
// online == true and effectiveEnabled == true (v2 tiles have no enabled
// state). `active` is copied from the authoritative snapshot for toggle and
// toggle-split; it is always false for action.
//
// Measurements
// ------------
// V2MeasuredWidths is a caller-supplied list keyed by the exact triple
// (provider,row,slot). A missing key means "not measured" and selects the
// text fallback. Every entry must have a finite width >= 0; duplicate keys or
// invalid widths fail the whole call with "invalid_measured_widths". Extra
// entries for non-text slots, skipped rows, or absent rows are harmless.
//
// Errors and atomicity
// --------------------
// PlanV2Layout returns true on success. `out` is replaced with the complete
// new plan, out.ok is true, and *error (when non-null) is cleared. row_no_room
// entries do not make the call fail. On a fatal error the call returns false,
// `out` is left byte-for-byte untouched (including a previously successful
// plan), *error is filled, and no exception escapes.
//
// Fatal error codes (stable ASCII; error.detail is fixed ASCII text):
//   invalid_metrics          malformed V2LayoutMetrics
//   invalid_measured_widths  non-finite/negative measurement or duplicate key
//   invalid_catalog          unusable slider preset bounds in the catalog
//   invalid_snapshot         missing template/primitive, kernel mismatch,
//                            bad item count/duplicate slot/fixed-length mode,
//                            multiple fill sliders, unknown enum value, or a
//                            tile index too large for int64
//   layout_internal_error    unexpected allocation/standard-library failure
//
// The planner assumes the model objects came from the strict parsers (or
// equivalent test fixtures). It checks the invariants needed to lay out
// safely, but does not repeat proto2 wire/identity validation.

#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

#include "deck_catalog_v2.h"
#include "deck_snapshot_v2.h"

struct V2LayoutMetrics {
    // All defaults are invalid/zero on purpose: the caller must inject native
    // geometry. See the header comment for a non-native placeholder example.
    double rowAvailableWidthDip = 0.0;
    double horizontalGapDip = 0.0;
    double iconWidthDip = 0.0;
    double buttonWidthDip = 0.0;
    int sliderMinDip = 0;
    int sliderMaxDip = 0;
    double textMaxFraction = 0.0;
    double textFallbackDip = 0.0;
    double textMinDip = 0.0;

    int tileColumns = 0;
    double tileCellWidthDip = 0.0;
    double tileCellHeightDip = 0.0;
    double tileGapXDip = 0.0;
    double tileGapYDip = 0.0;
    int tileExistingSlots = 0;
    double tileOriginXDip = 0.0;
    double tileOriginYDip = 0.0;
    // Optional bounded viewport: maximum number of overlay tile rows that fit
    // in the visible native grid. 0 keeps the legacy unbounded planner mode
    // (used by pure geometry tests); >0 omits tiles that would be clipped and
    // emits "tile_no_room" diagnostics. Negative is invalid.
    int tileMaxRows = 0;
};

struct V2MeasuredWidth {
    std::string provider;
    std::string row;
    std::string slot;
    double widthDip = 0.0;
};

// Keyed by (provider,row,slot). An empty vector means no slot was measured.
using V2MeasuredWidths = std::vector<V2MeasuredWidth>;

enum class V2RowJustify : uint8_t { Start = 0, SpaceBetween = 1 };

struct V2PlannedPrimitive {
    std::string slot;
    std::string primitive;
    V2SnapshotKernel kind = V2SnapshotKernel::Icon;
    // Snapshot state before the provider-online gate. icon/text.detail have no
    // enabled state in proto2 and therefore report true here.
    bool stateEnabled = true;
    // Effective enabled state: row.online && stateEnabled.
    bool enabled = true;
    // Allocated horizontal size in DIP. Non-negative and finite on success.
    double widthDip = 0.0;
    // Left edge within the row content box (0 is the row's left edge).
    double xDip = 0.0;
    // True only for a slider primitive whose resolved length is "fill".
    bool lengthWasFill = false;
};

struct V2RowLayout {
    std::string provider;
    std::string rowId;
    std::string templateId; // wire field "template" (the word is a C++ keyword)
    int64_t layoutRev = 0;
    int64_t leaseEpoch = 0;
    bool online = false;
    // Template-owned row frame (catalog frame.mode == "row").
    double frameHeightDip = 0.0;
    V2RowJustify justify = V2RowJustify::Start;
    // Row-level availability gate; equals online for proto2. A disabled
    // primitive is represented in its own `enabled` flag.
    bool effectiveEnabled = false;
    // Sum of item widths and all inter-item gaps. Always <= available width.
    double totalWidthDip = 0.0;
    // available - totalWidthDip.
    double remainingWidthDip = 0.0;
    // Whitespace before the first item and after the last item.
    double leadingInsetDip = 0.0;
    double trailingInsetDip = 0.0;
    // Uniform gap between adjacent items; 0 when there is one item.
    double gapDip = 0.0;
    std::vector<V2PlannedPrimitive> items; // snapshot item order preserved
};

struct V2TileLayout {
    std::string provider;
    std::string tileId;
    V2TileKind kind = V2TileKind::Action;
    std::string glyph;
    std::string title;
    // Authoritative snapshot active state for toggle / toggle-split. Always
    // false for action.
    bool active = false;
    // Emitted tiles are online by construction (offline tiles are omitted).
    bool online = true;
    // v2 tiles have no enabled state; an emitted online tile is available.
    bool effectiveEnabled = true;
    int64_t slotIndex = 0;
    int64_t row = 0;
    int64_t col = 0;
    double xDip = 0.0;
    double yDip = 0.0;
    double widthDip = 0.0;
    double heightDip = 0.0;
};

struct V2LayoutDiagnostic {
    // "row_no_room": row omitted from out.rows.
    // "row_fill_slider_not_allowed": flex space-between row containing a fill
    // slider, omitted from out.rows.
    // "tile_no_room": tile omitted
    // from out.tiles (provider=tile.provider, row=tile.id because it is a
    // tile-scoped diagnostic). Both are non-fatal and other items remain.
    std::string code;
    std::string provider;
    std::string row;
};

struct V2LayoutPlan {
    // True for a plan produced by a successful PlanV2Layout call, including
    // calls that contain row_no_room diagnostics.
    bool ok = false;
    std::vector<V2RowLayout> rows;              // snapshot order, skipped rows absent
    std::vector<V2TileLayout> tiles;            // online tiles, snapshot order
    std::vector<V2LayoutDiagnostic> diagnostics; // row_no_room entries in row order
};

struct V2LayoutError {
    std::string code;
    std::string path;
    std::string detail;

    bool Ok() const { return code.empty(); }
    std::string Summary() const;
};

// Plan the bottom horizontal rows and the top appended-tile overlay grid.
// See the contract above for widths, skipping, tile indexing, and atomicity.
// `out` is modified only on a true return. `error` may be null.
bool PlanV2Layout(const CatalogSnapshot& catalog, const V2Snapshot& snapshot,
                  const V2LayoutMetrics& metrics, const V2MeasuredWidths& measured,
                  V2LayoutPlan& out, V2LayoutError* error = nullptr);
