#pragma once
// Renderer v2 strict proto2 snapshot parser (PLAN-v2 DRAFT-2 sections 0.4, 0.7).
//
// Pure C++20 / standard library. No WinRT, no Win32, no exceptions cross the
// public API. The wire grammar below was taken from the live reference
// implementation, not guessed:
//   src/deckhub2/state.py   HubState.snapshot_locked / _public_row / _public_tile
//   src/deckhub2/model.py   normalize_rows / normalize_tiles / _build_item
//   src/deckhub2/bridge.py  compact UTF-8 JSON + '\n', frame <= 262144 bytes
//
// The bridge frame body (the newline delimiter is stripped by the reader) is:
//
//   root (closed, all required):
//     proto            integer 2
//     schemaVersion    integer 2
//     catalogVersion   string ^[A-Za-z0-9][A-Za-z0-9._-]{0,31}$
//     catalogHash      string ^[0-9a-f]{64}$
//     hubInstanceId    string ^[0-9a-f]{32}$
//     seq              unsigned 64-bit integer
//     connected        boolean; the v2 Hub only ever emits true
//     rows             array (0..64)
//     tiles            array (0..16)
//   The Hub emits JSON null for catalogVersion/catalogHash when it has no
//   catalog (state.py: cat.catalog_version if cat is not None else None).
//   Such a frame has no renderable identity and is rejected fail-closed with
//   snapshot_catalog_unavailable. connected:false is never emitted by the v2
//   Hub (unlike v1, link loss is a local bridge event); it is rejected with
//   snapshot_not_connected. rows/tiles are always present arrays, empty or not.
//
//   rows[i]:
//     provider, title, order, online, id, template, items, layoutRev, leaseEpoch
//     provider     ^[a-z0-9][a-z0-9._-]{1,47}$
//     title        1..32 code points, <=128 UTF-8 bytes (the provider title)
//     order        integer -1000..1000 (provider order)
//     online       boolean (provider online; offline providers keep their
//                  rows and tiles in the snapshot with online:false)
//     id           ^[a-z0-9][a-z0-9._-]{0,47}$   (row id, unique per provider)
//     template     ^[a-z][a-z0-9-]{0,31}$        (catalog template id)
//     items        1..4 items, unique slot per row
//     layoutRev    positive integer
//     leaseEpoch   positive integer
//
//   items[j] (closed per kernel; common keys slot, primitive, kernel, props):
//     slot         ^[a-z][a-z0-9-]{0,15}$
//     primitive    ^[a-z][a-z0-9-]{0,15}\.[a-z][a-z0-9-]{0,15}$
//     kernel       "icon" | "slider" | "text.detail" | "button.icon"
//     kernel "icon":        { slot, primitive, kernel, props:{glyph} }
//     kernel "slider":      { slot, primitive, kernel, length, props, state }
//         length  "fill" or integer DIP 96..480 (compiled absolute bounds)
//         props   closed { label, min, max, step, value, unit } all required
//                 label 1..32 cp / <=128 bytes, unit 0..8 cp / <=24 bytes
//                 min,max,step,value: exact milli numbers (see below)
//                 max > min; step > 0; step <= max-min; (max-min) % step == 0
//                 props.value is clamp+half-up quantized on the step grid
//         state   closed { value, enabled } both required
//                 value exact milli on the same grid; enabled boolean
//     kernel "text.detail": { slot, primitive, kernel, props:{text}, state:{text} }
//         text is 0..64 code points, <=256 UTF-8 bytes, in both objects.
//         props.text is the manifest value; state.text is the patchable value
//         and may differ after a state patch.
//     kernel "button.icon": { slot, primitive, kernel, props, state }
//         props closed { glyph, label }: glyph as below; label 0..32 cp / <=128 bytes
//         state closed { enabled }: boolean (initial manifest state is true)
//     length is rejected on non-slider kernels; state is rejected on "icon".
//
//   tiles[i] (closed):
//     provider, providerTitle, title, order, online, id, kind, glyph,
//     [active], layoutRev, leaseEpoch
//     provider      same rule as rows; providerTitle is the provider title
//     title         1..32 code points, <=128 bytes
//     order/online  provider metadata, must agree with every row/tile of the provider
//     id            ^[a-z0-9][a-z0-9._-]{0,47}$  (unique per provider)
//     kind          "action" | "toggle" | "toggle-split"
//     glyph         exactly one code point, no control/bidi, <=8 bytes
//     active        REQUIRED boolean for toggle and toggle-split;
//                   FORBIDDEN (even null/false) for action
//     layoutRev, leaseEpoch positive integers, same per provider
//
// Provider consistency: every row/tile carrying the same provider string must
// carry the same provider title (row.title / tile.providerTitle), order,
// online, layoutRev and leaseEpoch. The wire repeats the provider block in
// each row/tile; conflicting copies are rejected as snapshot_provider_mismatch.
//
// Text rules (model.text_ok): strings are decoded UTF-8; lone surrogates from
// \uD800-style escapes are rejected, as are U+0000, all C0 controls (no
// newline/tab exception in v2), U+007F..U+009F, the bidi controls
// U+200E/U+200F/U+202A..U+202E/U+2066..U+2069. Limits count Unicode code
// points; byte limits count UTF-8 bytes of the decoded string.
//
// Milli numbers (model.to_milli / milli_out): every numeric slider position is
// an integer number of 1/1000 units with absolute value <= 1000000000
// (|value| <= 1000000). The Hub always emits the canonical JSON integer or
// shortest decimal of m/1000.0 (never NaN/Infinity); this parser accepts a
// number token only when its exact decimal value times 1000 is an integer in
// range. 57.565, 57.5650, 5.7565e1, 58 and 0.001 are accepted; 57.5654,
// 0.0005, "5", true, 1000000.001 and 1e400 are rejected. No floating point
// arithmetic is used for money-like values.
//
// Quotas (PLAN-v2 0.7, constants compiled here):
//   providers <= 32, rows <= 16 per provider and <= 64 total,
//   items per row 1..4, primitives total <= 128,
//   tiles <= 4 per provider and <= 16 total,
//   slider slots total <= 128, discrete slots total <= 128
//   (row button.icon = 1 slot; tile action/toggle = 1, toggle-split = 2).
//
// JSON: strict UTF-8, no BOM, strict RFC 8259 grammar, max 262144 raw bytes,
// max nesting depth 16, duplicate object keys rejected at ANY depth (also in
// props/state), closed objects everywhere, no trailing data. A raw '\n' after
// the root value is JSON whitespace and is accepted inside the byte budget;
// callers that own a newline-delimited stream should strip the delimiter as
// deck_bridge_v2 does. The HTTP /v2/snapshot debug response (which wraps the
// model together with providers/hookConnected/catalogAvailable) is NOT a wire
// frame; the bridge sends the inner object parsed here.
//
// Failure is atomic: `out` is replaced only after the complete document
// validated. On any failure (or internal exception) `out` is untouched.
// `error` is cleared on success and filled on failure. `path` uses the catalog
// style ($.rows[0].items[1].props.min); `line`/`column` are 1-based byte
// positions in the raw document (0 for model-level identity/catalog checks).
//
// Error codes (stable ASCII):
//   transport/document: snapshot_too_large, snapshot_bom, snapshot_invalid_utf8,
//     snapshot_invalid_json, snapshot_depth_exceeded, snapshot_duplicate_key,
//     snapshot_internal_error
//   shape: snapshot_invalid_type, snapshot_missing_field, snapshot_unknown_field,
//     snapshot_unknown_kernel, snapshot_unknown_primitive*, snapshot_unknown_template*,
//     snapshot_kernel_mismatch*
//   root: snapshot_unsupported_proto, snapshot_unsupported_schema,
//     snapshot_catalog_unavailable, snapshot_invalid_catalog_version,
//     snapshot_invalid_catalog_hash, snapshot_invalid_hub_instance,
//     snapshot_invalid_seq, snapshot_not_connected
//   provider/row/tile: snapshot_invalid_provider_id, snapshot_provider_limit,
//     snapshot_provider_mismatch, snapshot_invalid_title, snapshot_invalid_order,
//     snapshot_row_limit, snapshot_invalid_row_id, snapshot_invalid_template,
//     snapshot_duplicate_row, snapshot_item_limit, snapshot_primitive_limit,
//     snapshot_slider_slot_limit, snapshot_discrete_slot_limit,
//     snapshot_invalid_revision, snapshot_duplicate_slot, snapshot_invalid_slot,
//     snapshot_invalid_primitive, snapshot_invalid_tile_id, snapshot_tile_limit,
//     snapshot_duplicate_tile, snapshot_unsupported_tile_kind,
//     snapshot_invalid_active, snapshot_invalid_glyph
//   kernel content: snapshot_length_not_supported, snapshot_invalid_length,
//     snapshot_invalid_label, snapshot_invalid_unit, snapshot_invalid_text,
//     snapshot_invalid_number, snapshot_number_out_of_range,
//     snapshot_invalid_range, snapshot_invalid_step,
//     snapshot_range_not_step_aligned, snapshot_value_not_quantized
//   identity helper: snapshot_identity_proto_mismatch,
//     snapshot_identity_schema_mismatch,
//     snapshot_identity_catalog_version_mismatch,
//     snapshot_identity_catalog_hash_mismatch,
//     snapshot_identity_hub_instance_mismatch
//   (*) emitted by ValidateV2SnapshotAgainstCatalog / ParseV2SnapshotForCatalogUtf8.

#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

#include "deck_catalog_v2.h"

inline constexpr size_t kV2SnapshotMaxFrameBytes = 262144;
inline constexpr uint32_t kV2SnapshotProto = 2;
inline constexpr uint32_t kV2SnapshotSchemaVersion = 2;
inline constexpr int kV2SnapshotMaxProviders = 32;
inline constexpr int kV2SnapshotMaxRowsPerProvider = 16;
inline constexpr int kV2SnapshotMaxRowsTotal = 64;
inline constexpr int kV2SnapshotMaxItemsPerRow = 4;
inline constexpr int kV2SnapshotMaxPrimitivesTotal = 128;
inline constexpr int kV2SnapshotMaxTilesPerProvider = 4;
inline constexpr int kV2SnapshotMaxTilesTotal = 16;
inline constexpr int kV2SnapshotMaxSliderSlotsTotal = 128;
inline constexpr int kV2SnapshotMaxDiscreteSlotsTotal = 128;
inline constexpr int kV2SnapshotSliderMinDip = 96;
inline constexpr int kV2SnapshotSliderMaxDip = 480;
inline constexpr int64_t kV2SnapshotMaxAbsMilli = 1000000000;
inline constexpr int kV2SnapshotMaxJsonDepth = 16;

enum class V2SnapshotKernel : uint8_t { Icon = 0, Slider = 1, TextDetail = 2, ButtonIcon = 3 };
enum class V2TileKind : uint8_t { Action = 0, Toggle = 1, ToggleSplit = 2 };

const char* V2SnapshotKernelName(V2SnapshotKernel kernel);
const char* V2TileKindName(V2TileKind kind);
// Exact wire spellings: "icon", "slider", "text.detail", "button.icon";
// "action", "toggle", "toggle-split". Unknown names return false untouched.
bool V2SnapshotKernelFromName(const std::string& name, V2SnapshotKernel& out);
bool V2TileKindFromName(const std::string& name, V2TileKind& out);

// ---------------------------------------------------------------------------
// Pure model. Only the members documented for the item's kernel are filled.
// ---------------------------------------------------------------------------
struct V2IconItem {
    std::string glyph;
};

struct V2SliderLength {
    bool fill = true; // true: wire "fill"; false: wire integer DIP in `dip`
    int dip = 0;
};

struct V2SliderProps {
    std::string label;
    std::string unit;
    int64_t minMilli = 0;
    int64_t maxMilli = 0;
    int64_t stepMilli = 0;
    int64_t valueMilli = 0; // manifest value (clamp+half-up quantized by the Hub)
};

struct V2SliderState {
    int64_t valueMilli = 0; // authoritative state value, on the same grid
    bool enabled = false;
};

struct V2SliderItem {
    V2SliderLength length;
    V2SliderProps props;
    V2SliderState state;
};

struct V2TextItem {
    std::string propsText; // manifest props.text (static)
    std::string stateText; // authoritative state.text (patchable)
};

struct V2ButtonItem {
    std::string glyph; // props.glyph
    std::string label; // props.label (accessibility name, may be empty)
    bool enabled = false; // state.enabled
};

struct V2SnapshotItem {
    std::string slot;
    std::string primitive;
    V2SnapshotKernel kernel = V2SnapshotKernel::Icon;
    V2IconItem icon;       // kernel == Icon
    V2SliderItem slider;   // kernel == Slider
    V2TextItem text;       // kernel == TextDetail
    V2ButtonItem button;   // kernel == ButtonIcon
};

struct V2SnapshotRow {
    std::string provider;
    std::string title;   // provider title repeated on each row
    int order = 0;
    bool online = false;
    std::string id;      // row id
    std::string templateId; // wire key "template"
    std::vector<V2SnapshotItem> items;
    int64_t layoutRev = 0;
    int64_t leaseEpoch = 0;
};

struct V2SnapshotTile {
    std::string provider;
    std::string providerTitle;
    std::string title; // tile title
    int order = 0;
    bool online = false;
    std::string id;
    V2TileKind kind = V2TileKind::Action;
    std::string glyph;
    bool active = false;    // meaningful only when hasActive
    bool hasActive = false; // true for toggle / toggle-split, false for action
    int64_t layoutRev = 0;
    int64_t leaseEpoch = 0;
};

struct V2Snapshot {
    uint32_t proto = 0;
    uint32_t schemaVersion = 0;
    std::string catalogVersion;
    std::string catalogHash;
    std::string hubInstanceId;
    uint64_t seq = 0;
    bool connected = false;
    std::vector<V2SnapshotRow> rows;   // wire order preserved
    std::vector<V2SnapshotTile> tiles; // wire order preserved

    const V2SnapshotRow* FindRow(const std::string& provider, const std::string& rowId) const {
        for (const auto& r : rows) if (r.provider == provider && r.id == rowId) return &r;
        return nullptr;
    }
    const V2SnapshotTile* FindTile(const std::string& provider, const std::string& tileId) const {
        for (const auto& t : tiles) if (t.provider == provider && t.id == tileId) return &t;
        return nullptr;
    }
};

// Diagnostic similar to CatalogError. `column` is the 1-based byte column.
struct V2SnapshotError {
    std::string code;
    std::string path;
    std::string detail;
    int line = 0;
    int column = 0;

    bool Ok() const { return code.empty(); }
    std::string Summary() const;
};

// ---------------------------------------------------------------------------
// Parsing / validation
// ---------------------------------------------------------------------------
// Parse one UTF-8 JSON document (<= 262144 bytes). On success `out` receives
// the complete validated model and true is returned. On failure false is
// returned, `out` is untouched and `error` (if non-null) is filled. `error`
// is always cleared on success. No exception escapes.
bool ParseV2SnapshotUtf8(const std::string& bytes, V2Snapshot& out, V2SnapshotError* error = nullptr);

// After a successful parse: verify that the snapshot belongs to the local
// deployment. `expected.proto`, `expected.schemaVersion`, catalogVersion and
// catalogHash are compared exactly (byte-wise); when expected.hubInstanceId is
// non-empty it is also compared with snapshot.hubInstanceId. The snapshot and
// `error` are not modified except that `error` is cleared on success / filled
// on failure. Intended for the bridge/mailbox layer after the first frame (and
// for every later frame carrying identity). No exception escapes.
struct V2SnapshotIdentity {
    uint32_t proto = kV2SnapshotProto;
    uint32_t schemaVersion = kV2SnapshotSchemaVersion;
    std::string catalogVersion;
    std::string catalogHash;
    std::string hubInstanceId; // optional: checked only when non-empty
};
bool ValidateV2SnapshotIdentity(const V2Snapshot& snapshot, const V2SnapshotIdentity& expected,
                                V2SnapshotError* error = nullptr);
// Positional form: (snapshot, expectedCatalogVersion, expectedCatalogHash,
// expectedSchemaVersion, expectedProto). No optional hub id.
bool ValidateV2SnapshotIdentity(const V2Snapshot& snapshot, const std::string& expectedCatalogVersion,
                                const std::string& expectedCatalogHash, uint32_t expectedSchemaVersion,
                                uint32_t expectedProto, V2SnapshotError* error = nullptr);

// Optional cross-check against the renderer's immutable local catalog, so a
// snapshot cannot name undeclared primitives or lie about a preset's kernel
// or fixed-length permission. Checks:
//   * row.templateId is declared in catalog.templates   -> snapshot_unknown_template
//   * item.primitive is declared in catalog.primitives  -> snapshot_unknown_primitive
//   * item.kernel equals the catalog primitive's kernel -> snapshot_kernel_mismatch
//   * a fixed slider length is allowed by that preset
//     (allowFixed and minDip <= dip <= maxDip)           -> snapshot_invalid_length
// It does not re-run template slot layout (renderer layout policy) or identity
// comparison. Model-level errors carry line == column == 0. `error` is cleared
// on success. The snapshot is never modified.
bool ValidateV2SnapshotAgainstCatalog(const V2Snapshot& snapshot, const CatalogSnapshot& catalog,
                                      V2SnapshotError* error = nullptr);

// Parse + ValidateV2SnapshotAgainstCatalog in one atomic step. `out` is only
// assigned when both pass; `error` is cleared on success. Identity is still
// checked separately with ValidateV2SnapshotIdentity.
bool ParseV2SnapshotForCatalogUtf8(const std::string& bytes, const CatalogSnapshot& catalog,
                                   V2Snapshot& out, V2SnapshotError* error = nullptr);
