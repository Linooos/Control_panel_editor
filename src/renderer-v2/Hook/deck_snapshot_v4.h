#pragma once
// Control Model v4 snapshot wire DTO (Hub `snapshot_v4` output contract).
//
// Pure C++17/20 and the standard library only: no WinRT, no Win32, no
// third-party JSON library. `parse_snapshot_v4` accepts the raw UTF-8 JSON
// bytes of one Hub v4 snapshot, validates the complete document fail-closed
// (strict RFC 8259 JSON, strict UTF-8, bounded size/depth, closed-field
// objects, Hub runtime limits), and materialises the DTO below.
//
// Wire shape (all objects closed, all listed top-level/provider/group fields
// required):
//   {
//     "schemaVersion": 4,
//     "seq": <int >= 0>,
//     "providers": [{
//       "id": <provider id>, "title": <1..64 scalar single-line text>,
//       "order": <int -1000..1000>, "online": <bool>,
//       "groups": [{ "id": ..., "title": ..., "template": ..., "items": [...] }]
//     }],
//     "truncated": <bool>
//   }
//
// Group and item rules are delegated to deck_control_v4 (validate_group_json):
// the snapshot-only `pending` key on an item is whitelisted here and stripped
// before delegation, so it never becomes an item model prop. `pending` is a
// closed object `{opId,type,desired,deadline}`: `type` is `toggle` (bool
// `desired`) or `commit` (finite number `desired`, |value| <= 1e9); `opId`
// uses the shared `[A-Za-z0-9:_.-]{1,64}` rule; `deadline` is any finite JSON
// number (time base is opaque to this module).
//
// API contract:
//   * On success: returns true, clears *code/*path/*err, fills *out (unless
//     out is null) in snapshot order (providers, groups, items are never
//     re-sorted by `order` or slot).
//   * On failure: returns false and clears *out (fail-closed: no partial
//     DTO), writes a stable error `code` and JSON `path` to the detailed
//     variant, and `"<code> at <path>"` to `err` in the simple variant.
//   * No exceptions cross the API; validation is schema-only and performs no
//     I/O, persistence, rendering, network access, or comparison against
//     prior snapshots (staleness/revision ordering is the caller's job).
//   * Stable codes added by this layer: invalid_version (schemaVersion != 4),
//     invalid_number (seq, order, pending desired/deadline), invalid_id
//     (provider id), duplicate_id (provider id or group id within a provider),
//     too_many_providers, too_many_groups, too_many_items, plus invalid_type /
//     missing_field / unknown_field for this layer's closed objects. Group,
//     item and props failures keep deck_control_v4's codes; their paths are
//     re-rooted under `$.providers[i].groups[j]`. JSON/size/depth failures use
//     the shared invalid_json / non_finite_number / duplicate_key /
//     too_deep / frame_too_large codes.
//
// Limits (Hub runtime + control-model spec): raw frame <= 256 KiB, JSON
// depth <= 16, providers <= 32, groups/provider <= 16, total groups <= 64,
// items/group <= 4. Provider ids (unique per snapshot), group ids (unique per
// provider; the same group id under another provider is allowed) and item
// ids/slots (unique per group) reuse the Hub rules.

#include <cstddef>
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

#include "deck_control_v4.h"

inline constexpr std::size_t kSnapshotV4MaxFrameBytes = kControlV4MaxFrameBytes;
inline constexpr int kSnapshotV4MaxDepth = kControlV4MaxDepth;
inline constexpr int kSnapshotV4MaxProviders = 32;
inline constexpr int kSnapshotV4MaxGroupsPerProvider = kControlV4MaxGroupsPerProvider;
inline constexpr int kSnapshotV4MaxGroupsTotal = kControlV4MaxGroupsTotal;
inline constexpr int kSnapshotV4MaxItemsPerGroup = kControlV4MaxItemsPerGroup;
inline constexpr int kSnapshotV4MinProviderOrder = -1000;
inline constexpr int kSnapshotV4MaxProviderOrder = 1000;
inline constexpr std::uint32_t kSnapshotV4SchemaVersion = kControlV4SchemaVersion;

// Renderer-local in-flight interaction state forwarded by the Hub. It is
// separate from the item's `props` (and from the Provider model's `busy`).
struct PendingV4 {
    std::string op_id;
    std::string type;             // "toggle" or "commit"
    bool desired_bool = false;    // valid when type == "toggle"
    double desired_number = 0.0;  // valid when type == "commit"
    double deadline = 0.0;        // finite JSON number; time base is opaque

    bool is_toggle() const { return type == "toggle"; }
    bool is_commit() const { return type == "commit"; }
};

struct ItemV4 {
    std::string id;
    std::string slot;
    std::string kind;
    std::int64_t state_rev = 0;
    std::optional<std::string> ack_op_id;
    // Exact, validated JSON text of the item's `props` object as sent by the
    // Hub. Never contains `pending` or any item-envelope field.
    std::string props_json;
    std::optional<PendingV4> pending;
};

struct GroupV4 {
    std::string id;
    std::string title;
    std::string template_id;
    std::vector<ItemV4> items;
};

struct ProviderV4 {
    std::string id;
    std::string title;
    std::int64_t order = 0;
    bool online = false;
    std::vector<GroupV4> groups;
};

struct SnapshotV4 {
    std::uint32_t schema_version = kSnapshotV4SchemaVersion;
    std::int64_t seq = 0;
    bool truncated = false;
    std::vector<ProviderV4> providers;

    void clear() { *this = SnapshotV4{}; }
    bool empty() const { return providers.empty(); }
};

// Validate and materialise one Hub v4 snapshot. On failure *out is cleared and
// *code/*path receive the stable error code and JSON path (empty on success).
// `code` and `path` may be null.
bool parse_snapshot_v4_detailed(std::string_view raw,
                                SnapshotV4* out,
                                std::string* code,
                                std::string* path);

// Same parse/validate with a single human-readable diagnostic `err` formatted
// as "<code> at <path>" (cleared on success). `err` may be null.
bool parse_snapshot_v4(std::string_view raw, SnapshotV4* out, std::string* err);
