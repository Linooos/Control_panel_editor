#pragma once
// Renderer v2 catalog loader (PLAN-v2 DRAFT-2 sections 0.5, 0.7, 1).
//
// One strict, fail-closed parser for the immutable, operator-owned catalog:
//   * raw file bytes are read once, maximum 131072 bytes (128 KiB);
//   * strict UTF-8, no BOM, strict RFC 8259 grammar, no duplicate keys at any
//     object depth, no trailing data, no unescaped control characters in
//     strings. String escapes are decoded like Python's json module; decoded
//     NUL / lone surrogates are kept as bytes and can never satisfy any id,
//     version or enum rule below (so they are still rejected fail-closed);
//   * closed objects everywhere: any unknown field rejects the WHOLE catalog;
//   * catalogHash = lowercase SHA-256 hex of the exact raw bytes. The hash is
//     computed, never read from the file; whitespace or catalogVersion text
//     changes therefore change the identity even if the normalized model is
//     equal.
//   * a failed parse never modifies `out`. There is no partial snapshot and no
//     built-in fallback catalog in this module.
//
// The compiled kernel capability table below is the sole upper bound. The
// catalog only names presets of those kernels and may narrow ranges/limits.
// Style, events and layout are not catalog-editable fields: attrs such as
// "style", "styleProfile", "events", "layout", "axis", "wrap", "color",
// "fontSize", "children", "xaml" are unknown fields and are rejected.
//
// Catalog grammar (closed keys):
//   root        { schemaVersion, catalogVersion, primitives, templates }
//   schemaVersion  integer, exactly 2
//   catalogVersion string ^[A-Za-z0-9][A-Za-z0-9._-]{0,31}$
//   primitives  { <primitiveId>: primitive }   (0..128 entries)
//   primitive   { kernel, length? }
//                 kernel  "icon" | "slider" | "text.detail" | "button.icon"
//                 length  only for kernel "slider"; when absent the compiled
//                         slider defaults apply (fill, 96..480 DIP, allowFixed)
//   length      { default, min, max, allowFixed }   (all required if present)
//                 default   "fill" or integer DIP
//                 min, max   integers, 96 <= min <= max <= 480 (compiled bounds)
//                 allowFixed boolean; an integer default requires allowFixed
//                            and min <= default <= max
//   templates   { <templateId>: template }     (0..64 entries)
//   template    every template declares a template-owned frame object:
//               kind "fixed": { kind, frame, row }
//               kind "flex":  { kind, justify, frame, allowed, limits }
//   frame       mode "row": { mode, heightDip } (closed object)
//                 mode       exactly "row"; unknown modes fail closed with
//                            catalog_invalid_frame. A future "canvas" mode may
//                            add widthDip without forcing height onto non-row
//                            templates or changing the renderer core.
//                 heightDip  integer DIP, 1..512. The row root is fixed to
//                            this height and children are vertically centered.
//                            Height never enters provider blueprints, snapshot
//                            items or primitive props.
//               row 1..4 slot objects, unique slot names
//               slot { slot, primitive, required, length? }
//                 slot       ^[a-z][a-z0-9_-]{0,23}$
//                 primitive  must name an entry of "primitives" (never a template)
//                 required   boolean
//                 length     only when the referenced primitive's kernel is
//                            "slider": "fill" or an integer DIP. An integer is
//                            accepted only if that primitive has allowFixed and
//                            min <= length <= max.
//               justify    only on kind "flex", required: "start" | "space-between"
//                          "start" = left aligned with the runtime gap;
//                          "space-between" = all slack distributed between items
//                          (a single item is centered).
//                 allowed    non-empty array (1..128) of unique primitive ids
//                            (existing primitives only; never template ids)
//                 limits     { minItems, maxItems, maxSlider, maxButtons } all required
//                            1 <= minItems <= maxItems <= 4, 0 <= maxSlider <= 1,
//                            maxSlider <= maxItems, 0 <= maxButtons <= 2,
//                            maxButtons <= maxItems,
//                            maxSlider + maxButtons <= maxItems,
//                            maxSlider > 0 requires an allowed slider-kernel
//                            primitive, maxButtons > 0 requires an allowed
//                            button.icon primitive.
//
// IDs (same rules as the Python reference loader in src/deckhub2):
//   primitiveId  ^[a-z][a-z0-9-]{0,15}\.[a-z][a-z0-9-]{0,15}$
//   templateId   ^[a-z][a-z0-9-]{0,31}$
//   slot name    ^[a-z][a-z0-9-]{0,15}$
//   ("icon.lead", "slider.main", "text.detail", "button.icon",
//    "inline-slider", "flex-left" all match.)
//
// Numbers: every numeric position expects a JSON integer token. Any token with
// a fraction or exponent is rejected as catalog_invalid_type. C++ parses into
// int64 and classifies int64 overflow as the field's range error, matching the
// Python reference (arbitrary-precision ints that fail the same range rule).
// JSON structural nesting depth is bounded to 16. All failure categories are
// stable ASCII codes in CatalogError::code.

#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

inline constexpr size_t kCatalogV2MaxBytes = 131072;
inline constexpr uint32_t kCatalogV2SchemaVersion = 2;
inline constexpr int kCatalogV2MaxPrimitives = 128;
inline constexpr int kCatalogV2MaxTemplates = 64;
inline constexpr int kCatalogV2MaxItemsPerRow = 4;
inline constexpr int kCatalogV2SliderAbsMinDip = 96;
inline constexpr int kCatalogV2SliderAbsMaxDip = 480;
inline constexpr int kCatalogV2MaxFlexSlider = 1;
inline constexpr int kCatalogV2MaxFlexButtons = 2;
inline constexpr int kCatalogV2MaxFlexAllowed = 128;
inline constexpr int kCatalogV2MaxJsonDepth = 16;
inline constexpr int kCatalogV2MinFrameHeightDip = 1;
inline constexpr int kCatalogV2MaxFrameHeightDip = 512;

// ---------------------------------------------------------------------------
// Compiled kernel capability table: the only capability / security ceiling.
// ---------------------------------------------------------------------------
enum class CatalogKernel : uint8_t { Icon = 0, Slider = 1, TextDetail = 2, ButtonIcon = 3 };

struct CatalogKernelCapability {
    CatalogKernel kernel;
    const char* name;          // wire name in primitive.kernel
    bool supportsLength;       // only slider declares a length preset
    bool defaultLengthFill;    // compiled default when catalog omits length
    int minLengthDip;          // compiled absolute bounds in DIP
    int maxLengthDip;
    bool allowFixedLength;     // compiled default when catalog omits length
    bool patchValue;           // runtime state patch surface of this kernel
    bool patchText;
    bool patchEnabled;
    bool emitsChange;          // event types this kernel can emit
    bool emitsCommit;
    bool emitsClick;
};

// The table is immutable; pointers returned remain valid for process lifetime.
const CatalogKernelCapability* FindCatalogKernel(const std::string& name);
const CatalogKernelCapability* FindCatalogKernel(CatalogKernel kernel);
const char* CatalogKernelName(CatalogKernel kernel);

// ---------------------------------------------------------------------------
// Normalized (immutable after a successful parse) catalog model.
// ---------------------------------------------------------------------------
struct CatalogSliderLength {
    bool defaultValueFill = true;
    int defaultDip = 0; // meaningful only when defaultValueFill == false
    int minDip = kCatalogV2SliderAbsMinDip;
    int maxDip = kCatalogV2SliderAbsMaxDip;
    bool allowFixed = false;
};

struct CatalogPrimitive {
    std::string id;
    CatalogKernel kernel = CatalogKernel::Icon;
    // Effective slider length preset. Meaningful only for kernel == Slider;
    // for other kernels these fields stay at their default values.
    CatalogSliderLength length;
    bool HasLength() const { return kernel == CatalogKernel::Slider; }
};

struct CatalogSlot {
    std::string slot;
    std::string primitive; // resolved primitive preset id
    CatalogKernel kernel = CatalogKernel::Icon;
    bool required = false;
    // Effective length for a slider-kernel slot (primitive default unless the
    // slot declares an override). For other kernels lengthFill stays true and
    // lengthDip stays 0 and neither is meaningful.
    bool lengthFill = true;
    int lengthDip = 0; // meaningful only when !lengthFill
};

enum class CatalogTemplateKind : uint8_t { Fixed = 0, Flex = 1 };

enum class CatalogFrameMode : uint8_t { Row = 0 };

struct CatalogFrame {
    CatalogFrameMode mode = CatalogFrameMode::Row;
    int heightDip = 0; // fixed height; positive after a successful parse
};

enum class CatalogFlexJustify : uint8_t { Start = 0, SpaceBetween = 1 };

struct CatalogFlexLimits {
    int minItems = 0;
    int maxItems = 0;
    int maxSlider = 0;
    int maxButtons = 0;
};

struct CatalogTemplate {
    std::string id;
    CatalogTemplateKind kind = CatalogTemplateKind::Fixed;
    // Template-owned frame. Every legacy v2 template declares one; future
    // non-row modes stay discriminated by frame.mode instead of being forced
    // onto non-row templates.
    CatalogFrame frame;
    // kind == Flex: explicit justify. Fixed templates leave this at Start.
    CatalogFlexJustify justify = CatalogFlexJustify::Start;
    // kind == Fixed: slots in declared row order.
    std::vector<CatalogSlot> slots;
    // kind == Flex: allowed primitive ids in declared order (unique); limits.
    std::vector<std::string> allowed;
    CatalogFlexLimits limits;
};

struct CatalogSnapshot {
    uint32_t schemaVersion = 0;
    std::string catalogVersion;
    std::string hash; // lowercase hex SHA-256 of the exact raw bytes
    // Normalized, sorted byte-wise by id so the model is independent of JSON
    // key order; slot / allowed order stays as declared.
    std::vector<CatalogPrimitive> primitives;
    std::vector<CatalogTemplate> templates;

    const CatalogPrimitive* FindPrimitive(const std::string& id) const {
        for (const auto& p : primitives) if (p.id == id) return &p;
        return nullptr;
    }
    const CatalogTemplate* FindTemplate(const std::string& id) const {
        for (const auto& t : templates) if (t.id == id) return &t;
        return nullptr;
    }
};

// Stable diagnostic. `code` is one of the codes shared with src/deckhub2/catalog.py:
//   catalog_missing              file does not exist (LoadCatalogFile)
//   catalog_unreadable           other open/read failure (detail "win32=<n>")
//   catalog_too_large            raw bytes > 131072
//   catalog_bom                  leading UTF-8 BOM
//   catalog_invalid_utf8         invalid UTF-8 byte sequence anywhere
//   catalog_invalid_json         malformed JSON / trailing data / bad token /
//                                empty document / root not an object
//   catalog_depth_exceeded       JSON structural nesting deeper than 16
//   catalog_duplicate_key        duplicate object member at any depth
//   catalog_invalid_type         JSON kind mismatch, incl. fraction/exponent
//                                where an integer token is required
//   catalog_missing_field        required field absent
//   catalog_unknown_field        field outside the closed object
//   catalog_invalid_schema_version  schemaVersion integer != 2
//   catalog_invalid_version      catalogVersion fails the frozen regex
//   catalog_invalid_id           primitive/template/slot name fails its rule
//   catalog_limit_exceeded       primitives > 128, templates > 64, fixed row
//                                slots > 4, or allowed entries > 128
//   catalog_unknown_kernel       kernel not in the compiled capability table
//   catalog_unknown_primitive    reference to an undeclared primitive (a
//                                template id is never a valid primitive ref)
//   catalog_invalid_length       "length"/"default"/min/max semantic error, or
//                                length used on/for a non-slider kernel
//   catalog_invalid_kind         template kind not "fixed" | "flex"
//   catalog_invalid_frame        unsupported frame mode or bad frame heightDip
//   catalog_invalid_justify      flex justify not "start" | "space-between"
//   catalog_invalid_limits       bad fixed-row / allowed emptiness or any flex
//                                limits constraint violation
//   catalog_duplicate_entry      duplicate slot name in a row or duplicate id
//                                in flex "allowed"
// `path` uses the same shape as the Python reference (`$.primitives['x.y']`,
// `$.templates['flex-left'].limits.maxItems`); unknown-field paths append the
// offending member key in ASCII-escaped form. `detail` is fixed ASCII text and
// never echoes untrusted values. `line`/`column` are 1-based byte positions.
// `rawSha256` is filled when raw bytes were available (even for a rejected
// document) so logs can identify the exact file that failed.
struct CatalogError {
    std::string code;
    std::string path;
    int line = 0;   // 1-based; 0 when not applicable (I/O or size error)
    int column = 0; // 1-based byte column within the line
    std::string detail;
    std::string rawSha256;

    bool Ok() const { return code.empty(); }
    std::string Summary() const;
};

// SHA-256 of raw bytes, lowercase 64-char hex. Self-contained implementation
// (no CNG/BCrypt dependency); exported so tests can pin standard vectors.
std::string CatalogSha256Hex(const void* data, size_t size);
std::string CatalogSha256Hex(const std::string& bytes);

// Parse and validate an in-memory catalog document. On success `out` is
// replaced with the fully validated snapshot and true is returned. On any
// failure false is returned, `out` is left untouched, and `error` (if non-null)
// is filled. No exceptions cross this API; `error` is cleared on success.
bool ParseCatalogUtf8(const std::string& bytes, CatalogSnapshot& out, CatalogError* error = nullptr);

// Read `path` once (Win32 CreateFileW/ReadFile, no mmap, no second read),
// enforcing the 131072-byte raw limit, then run the same parser. On failure
// `out` is untouched, false is returned and `error` is filled.
bool LoadCatalogFile(const std::wstring& path, CatalogSnapshot& out, CatalogError* error = nullptr);
