#pragma once
// Control Model v4 closed-set validator (docs/spec/control-model-v4.md).
//
// Pure C++17/20 and the standard library only: no WinRT, no Win32, no
// third-party JSON library. Each entry point accepts raw UTF-8 JSON bytes,
// parses them with a strict RFC 8259 parser (strict UTF-8, bounded size/depth,
// no duplicate object keys, no NaN/Infinity, no trailing data), and validates
// the complete document fail-closed before returning.
//
// API contract:
//   * returns true on acceptance and clears *code and *path;
//   * returns false on rejection and writes a stable error code and JSON path
//     (when the corresponding pointer is non-null); no exceptions cross it;
//   * validate_group_json / validate_groups_json / validate_event_json use the
//     256 KiB frame limit; validate_catalog_json uses the 128 KiB catalog
//     limit. validate_groups_json expects a JSON array of group objects (0..64).
//
// A rejected group/model is never partially accepted: there is no result model
// and no side effect. Validation is schema-only and performs no I/O, code
// loading, template expansion, rendering, or network access.

#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>

inline constexpr std::size_t kControlV4MaxFrameBytes = 256u * 1024u;
inline constexpr std::size_t kControlV4MaxCatalogBytes = 128u * 1024u;
inline constexpr int kControlV4MaxDepth = 16;
inline constexpr int kControlV4MaxGroupsPerProvider = 16;
inline constexpr int kControlV4MaxGroupsTotal = 64;
inline constexpr int kControlV4MaxItemsPerGroup = 5;
inline constexpr int kControlV4MaxPrimitives = 128;
inline constexpr int kControlV4MaxTemplates = 64;
inline constexpr int kControlV4MaxSlotsPerTemplate = 5;
inline constexpr double kControlV4MaxAbsNumber = 1000000000.0;
inline constexpr uint32_t kControlV4SchemaVersion = 4;

// Validate one ControlGroup v4 document (JSON object).
// `raw` is the complete frame body, without a transport delimiter.
bool validate_group_json(std::string_view raw,
                         std::string* code = nullptr,
                         std::string* path = nullptr);

// Validate a model frame containing a JSON array of 0..64 ControlGroup objects.
// Group ids must be unique across the array. As in the reference validator, a
// non-array root or more than 64 groups is reported as `too_many_groups`.
bool validate_groups_json(std::string_view raw,
                          std::string* code = nullptr,
                          std::string* path = nullptr);

// Validate a Catalog v4 document (JSON object, at most 128 KiB). The catalog
// may reference only compiled primitives/templates/slots and may only narrow
// the compiled capability table.
bool validate_catalog_json(std::string_view raw,
                           std::string* code = nullptr,
                           std::string* path = nullptr);

// Validate one standard event document (JSON object).
bool validate_event_json(std::string_view raw,
                         std::string* code = nullptr,
                         std::string* path = nullptr);
