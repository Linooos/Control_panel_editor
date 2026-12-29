// Native tests for deck_catalog_v2 (strict catalog parser / validator / SHA-256).
//
// Build from the repository root with an MSVC x64 developer prompt:
//   cl /std:c++20 /EHsc /W4 /utf-8 /Fe:v2_catalog_tests.exe ^
//      tests\native\v2_catalog_tests.cpp src\renderer-v2\deck_catalog_v2.cpp
// Run from the repository root (the on-disk default catalog is located relative
// to this source file and the current directory):
//   v2_catalog_tests.exe
// Output is PASS/FAIL per check plus a final summary; exit code 0 only on PASS.
//
// The expected codes, paths and hash values below were cross-checked against
// the Python reference loader (src/deckhub2/catalog.py) on the same fixtures.
// No compiler was available when this file was authored; it is statically
// reviewed, not claimed to have been executed.
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <string>
#include <system_error>
#include <utility>
#include <vector>

#include "../../src/renderer-v2/deck_catalog_v2.h"

static int fails = 0;
static long long checks = 0;
#define CHECK(x) do { ++checks; if (!(x)) { std::printf("FAIL %s:%d %s\n", __FILE__, __LINE__, #x); ++fails; } } while (0)

// ---------------------------------------------------------------------------
// Fixture text
// ---------------------------------------------------------------------------
// Exact compact serialization of the DRAFT-2 base catalog, byte-identical to
// Python's json.dumps(BASE_CATALOG, ensure_ascii=True, separators=(",",":")).
static const char* kIconPrimitive = R"({"kernel":"icon"})";
static const char* kSliderLength = R"({"default":"fill","min":96,"max":480,"allowFixed":true})";
static const char* kSliderPrimitive =
    R"({"kernel":"slider","length":{"default":"fill","min":96,"max":480,"allowFixed":true}})";
static const char* kTextPrimitive = R"({"kernel":"text.detail"})";
static const char* kButtonPrimitive = R"({"kernel":"button.icon"})";

static const char* kSlotLead = R"({"slot":"lead","primitive":"icon.lead","required":false})";
static const char* kSlotMain = R"({"slot":"main","primitive":"slider.main","required":true,"length":"fill"})";
static const char* kSlotDetail = R"({"slot":"detail","primitive":"text.detail","required":false})";

static const char* kFixedValue =
    R"({"kind":"fixed","frame":{"mode":"row","heightDip":42},"row":[{"slot":"lead","primitive":"icon.lead","required":false},)"
    R"({"slot":"main","primitive":"slider.main","required":true,"length":"fill"},)"
    R"({"slot":"detail","primitive":"text.detail","required":false}]})";

static const char* kAllowedList = R"(["icon.lead","slider.main","button.icon","text.detail"])";
static const char* kLimitsValue = R"({"minItems":1,"maxItems":4,"maxSlider":1,"maxButtons":2})";
static const char* kFlexValue =
    R"({"kind":"flex","allowed":["icon.lead","slider.main","button.icon","text.detail"],)"
    R"("limits":{"minItems":1,"maxItems":4,"maxSlider":1,"maxButtons":2},)"
    R"("justify":"start","frame":{"mode":"row","heightDip":42}})";
static const char* kFlexFillValue =
    R"({"kind":"flex","allowed":["icon.lead","slider.main","button.icon","text.detail"],)"
    R"("limits":{"minItems":1,"maxItems":4,"maxSlider":1,"maxButtons":2},)"
    R"("justify":"space-between","frame":{"mode":"row","heightDip":42}})";

static const char* kPrimitivesValue =
    R"({"icon.lead":{"kernel":"icon"},)"
    R"("slider.main":{"kernel":"slider","length":{"default":"fill","min":96,"max":480,"allowFixed":true}},)"
    R"("text.detail":{"kernel":"text.detail"},)"
    R"("button.icon":{"kernel":"button.icon"}})";

static const char* kTemplatesValue =
    R"({"inline-slider":{"kind":"fixed","frame":{"mode":"row","heightDip":42},"row":[)"
    R"({"slot":"lead","primitive":"icon.lead","required":false},)"
    R"({"slot":"main","primitive":"slider.main","required":true,"length":"fill"},)"
    R"({"slot":"detail","primitive":"text.detail","required":false}]},)"
    R"("flex-left":{"kind":"flex","allowed":["icon.lead","slider.main","button.icon","text.detail"],)"
    R"("limits":{"minItems":1,"maxItems":4,"maxSlider":1,"maxButtons":2},)"
    R"("justify":"start","frame":{"mode":"row","heightDip":42}},)"
    R"("flex-fill":{"kind":"flex","allowed":["icon.lead","slider.main","button.icon","text.detail"],)"
    R"("limits":{"minItems":1,"maxItems":4,"maxSlider":1,"maxButtons":2},)"
    R"("justify":"space-between","frame":{"mode":"row","heightDip":42}}})";

// Tokens used with Rep() against Base().
static const std::string kSchemaToken = "\"schemaVersion\":2";
static const std::string kVersionToken = "\"catalogVersion\":\"2026.12.29.1\"";
static const std::string kIconEntryToken = std::string("\"icon.lead\":") + kIconPrimitive;
static const std::string kSliderEntryToken = std::string("\"slider.main\":") + kSliderPrimitive;
static const std::string kSliderLengthToken = std::string("\"length\":") + kSliderLength;
static const std::string kTextEntryToken = std::string("\"text.detail\":") + kTextPrimitive;
static const std::string kButtonEntryToken = std::string("\"button.icon\":") + kButtonPrimitive;
static const std::string kAllowedToken = std::string("\"allowed\":") + kAllowedList;
static const std::string kLimitsToken = std::string("\"limits\":") + kLimitsValue;
static const std::string kFixedEntryToken = std::string("\"inline-slider\":") + kFixedValue;
static const std::string kFlexEntryToken = std::string("\"flex-left\":") + kFlexValue;
static const std::string kFlexFillEntryToken = std::string("\"flex-fill\":") + kFlexFillValue;

static std::string RootDoc(const std::string& primitivesJson, const std::string& templatesJson) {
    return std::string("{\"schemaVersion\":2,\"catalogVersion\":\"2026.12.29.1\",\"primitives\":") + primitivesJson +
           ",\"templates\":" + templatesJson + "}";
}

static std::string Base() { return RootDoc(kPrimitivesValue, kTemplatesValue); }

// Replace the first occurrence of `from`; a missing pattern is itself a test bug.
static std::string Rep(std::string src, const std::string& from, const std::string& to) {
    const size_t pos = src.find(from);
    if (pos == std::string::npos) {
        std::printf("FAIL test-fixture pattern not found: %s\n", from.c_str());
        ++fails;
        return src;
    }
    src.replace(pos, from.size(), to);
    return src;
}

// Minimal JSON string encoder for test values (handles quotes, backslashes and
// control characters; bytes >= 0x20 pass through, so UTF-8 can be embedded).
static std::string JsonQuote(const std::string& value) {
    static const char kHex[] = "0123456789abcdef";
    std::string out;
    out.push_back('"');
    for (const unsigned char c : value) {
        switch (c) {
            case '"': out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\b': out += "\\b"; break;
            case '\f': out += "\\f"; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            default:
                if (c < 0x20) {
                    out += "\\u00";
                    out.push_back(kHex[(c >> 4) & 0x0f]);
                    out.push_back(kHex[c & 0x0f]);
                } else {
                    out.push_back(static_cast<char>(c));
                }
        }
    }
    out.push_back('"');
    return out;
}

// ---- targeted document builders -------------------------------------------
static std::string WithSchemaToken(const std::string& token) {
    return Rep(Base(), kSchemaToken, "\"schemaVersion\":" + token);
}
static std::string WithVersionLiteral(const std::string& jsonToken) {
    return Rep(Base(), kVersionToken, "\"catalogVersion\":" + jsonToken);
}
static std::string WithVersion(const std::string& value) { return WithVersionLiteral(JsonQuote(value)); }
static std::string WithIcon(const std::string& token) {
    return Rep(Base(), kIconEntryToken, "\"icon.lead\":" + token);
}
static std::string WithSliderMain(const std::string& token) {
    return Rep(Base(), kSliderEntryToken, "\"slider.main\":" + token);
}
static std::string WithSliderLengthToken(const std::string& token) {
    return Rep(Base(), kSliderLengthToken, "\"length\":" + token);
}
static std::string WithTextDetail(const std::string& token) {
    return Rep(Base(), kTextEntryToken, "\"text.detail\":" + token);
}
static std::string WithButtonIcon(const std::string& token) {
    return Rep(Base(), kButtonEntryToken, "\"button.icon\":" + token);
}
static std::string WithFixedValue(const std::string& token) {
    return Rep(Base(), kFixedEntryToken, "\"inline-slider\":" + token);
}
static std::string WithFlexValue(const std::string& token) {
    return Rep(Base(), kFlexEntryToken, "\"flex-left\":" + token);
}
static std::string WithFlexFillValue(const std::string& token) {
    return Rep(Base(), kFlexFillEntryToken, "\"flex-fill\":" + token);
}
static std::string Fixed(const std::string& rowJson) {
    return WithFixedValue("{\"kind\":\"fixed\",\"frame\":{\"mode\":\"row\",\"heightDip\":42},\"row\":" + rowJson + "}");
}
static std::string Row(const std::string& slot0, const std::string& slot1, const std::string& slot2) {
    return "[" + slot0 + "," + slot1 + "," + slot2 + "]";
}
static std::string AllowedIn(const std::string& src, const std::string& token) {
    return Rep(src, kAllowedToken, "\"allowed\":" + token);
}
static std::string LimitsIn(const std::string& src, const std::string& token) {
    return Rep(src, kLimitsToken, "\"limits\":" + token);
}
static std::string LimitsJson(const std::string& minItems, const std::string& maxItems,
                              const std::string& maxSlider, const std::string& maxButtons) {
    return "{\"minItems\":" + minItems + ",\"maxItems\":" + maxItems + ",\"maxSlider\":" + maxSlider +
           ",\"maxButtons\":" + maxButtons + "}";
}
static std::string Limits4(int minItems, int maxItems, int maxSlider, int maxButtons) {
    return LimitsJson(std::to_string(minItems), std::to_string(maxItems), std::to_string(maxSlider),
                      std::to_string(maxButtons));
}
static std::string RepeatChar(char c, size_t count) { return std::string(count, c); }

// ---------------------------------------------------------------------------
// Snapshot helpers / assertions
// ---------------------------------------------------------------------------
static bool ModelEqual(const CatalogSnapshot& a, const CatalogSnapshot& b) {
    if (a.schemaVersion != b.schemaVersion || a.catalogVersion != b.catalogVersion) return false;
    if (a.primitives.size() != b.primitives.size() || a.templates.size() != b.templates.size()) return false;
    for (size_t i = 0; i < a.primitives.size(); ++i) {
        const CatalogPrimitive& x = a.primitives[i];
        const CatalogPrimitive& y = b.primitives[i];
        if (x.id != y.id || x.kernel != y.kernel || x.HasLength() != y.HasLength()) return false;
        if (x.length.defaultValueFill != y.length.defaultValueFill || x.length.defaultDip != y.length.defaultDip ||
            x.length.minDip != y.length.minDip || x.length.maxDip != y.length.maxDip ||
            x.length.allowFixed != y.length.allowFixed) {
            return false;
        }
    }
    for (size_t i = 0; i < a.templates.size(); ++i) {
        const CatalogTemplate& x = a.templates[i];
        const CatalogTemplate& y = b.templates[i];
        if (x.id != y.id || x.kind != y.kind || x.allowed != y.allowed) return false;
        if (x.frame.mode != y.frame.mode || x.frame.heightDip != y.frame.heightDip) return false;
        if (x.justify != y.justify) return false;
        if (x.limits.minItems != y.limits.minItems || x.limits.maxItems != y.limits.maxItems ||
            x.limits.maxSlider != y.limits.maxSlider || x.limits.maxButtons != y.limits.maxButtons) {
            return false;
        }
        if (x.slots.size() != y.slots.size()) return false;
        for (size_t k = 0; k < x.slots.size(); ++k) {
            const CatalogSlot& s = x.slots[k];
            const CatalogSlot& t = y.slots[k];
            if (s.slot != t.slot || s.primitive != t.primitive || s.kernel != t.kernel ||
                s.required != t.required || s.lengthFill != t.lengthFill || s.lengthDip != t.lengthDip) {
                return false;
            }
        }
    }
    return true;
}

static bool SnapshotEqual(const CatalogSnapshot& a, const CatalogSnapshot& b) {
    return a.hash == b.hash && ModelEqual(a, b);
}

static CatalogSnapshot MakeSentinel() {
    CatalogSnapshot s;
    s.schemaVersion = 424242u;
    s.catalogVersion = "sentinel-version";
    s.hash = "sentinel-hash";
    CatalogPrimitive p;
    p.id = "sentinel.prim";
    p.kernel = CatalogKernel::ButtonIcon;
    p.length.defaultValueFill = false;
    p.length.defaultDip = 123;
    p.length.minDip = 1;
    p.length.maxDip = 2;
    p.length.allowFixed = true;
    s.primitives.push_back(p);
    CatalogTemplate t;
    t.id = "sentinel-template";
    t.kind = CatalogTemplateKind::Flex;
    t.allowed.push_back("sentinel.prim");
    t.limits.minItems = 1;
    t.limits.maxItems = 2;
    t.limits.maxSlider = 3;
    t.limits.maxButtons = 4;
    s.templates.push_back(t);
    return s;
}

// Expect a successful parse: snapshot replaced, error cleared, hash matches the
// exact raw bytes and schemaVersion is normalized to 2.
static CatalogSnapshot ExpectOk(const std::string& raw, const char* label) {
    ++checks;
    CatalogSnapshot snap = MakeSentinel();
    CatalogError err;
    err.code = "stale";
    err.path = "stale";
    err.detail = "stale";
    err.line = 7;
    err.column = 7;
    err.rawSha256 = "stale";
    const bool ok = ParseCatalogUtf8(raw, snap, &err);
    if (!ok) {
        std::printf("FAIL [%s] expected accept, got %s\n", label, err.Summary().c_str());
        ++fails;
        return snap;
    }
    if (!err.Ok() || !err.code.empty() || !err.path.empty() || !err.detail.empty() || err.line != 0 ||
        err.column != 0 || !err.rawSha256.empty()) {
        std::printf("FAIL [%s] error was not cleared on success\n", label);
        ++fails;
    }
    if (snap.schemaVersion != kCatalogV2SchemaVersion || snap.hash != CatalogSha256Hex(raw)) {
        std::printf("FAIL [%s] schemaVersion/hash not normalized correctly\n", label);
        ++fails;
    }
    return snap;
}

// Expect a rejection: stable code/path, rawSha256 of the rejected bytes, and
// `out` left byte-for-byte equal to its sentinel value.
static CatalogError ExpectBad(const std::string& raw, const char* label, const char* code, const char* path,
                              bool expectPosition = true) {
    ++checks;
    CatalogSnapshot snap = MakeSentinel();
    const CatalogSnapshot sentinel = MakeSentinel();
    CatalogError err;
    err.code = "stale";
    err.path = "stale";
    err.detail = "stale";
    err.line = 99;
    err.column = 99;
    err.rawSha256 = "stale";
    const bool ok = ParseCatalogUtf8(raw, snap, &err);
    if (ok) {
        std::printf("FAIL [%s] accepted, expected %s at %s\n", label, code, path ? path : "*");
        ++fails;
        return err;
    }
    bool bad = false;
    if (err.code != code) {
        std::printf("FAIL [%s] code: got %s want %s (path=%s detail=%s)\n", label, err.code.c_str(), code,
                    err.path.c_str(), err.detail.c_str());
        bad = true;
    }
    if (path != nullptr && err.path != path) {
        std::printf("FAIL [%s] path: got %s want %s (code=%s)\n", label, err.path.c_str(), path, err.code.c_str());
        bad = true;
    }
    if (err.rawSha256 != CatalogSha256Hex(raw)) {
        std::printf("FAIL [%s] rawSha256 missing or not the hash of the rejected bytes\n", label);
        bad = true;
    }
    if (expectPosition && (err.line < 1 || err.column < 1)) {
        std::printf("FAIL [%s] expected 1-based line/column, got %d:%d\n", label, err.line, err.column);
        bad = true;
    }
    if (err.Summary().compare(0, err.code.size(), err.code) != 0) {
        std::printf("FAIL [%s] Summary() does not start with code\n", label);
        bad = true;
    }
    if (!SnapshotEqual(snap, sentinel)) {
        std::printf("FAIL [%s] failed parse modified `out`\n", label);
        bad = true;
    }
    if (bad) ++fails;
    return err;
}

// ---------------------------------------------------------------------------
// SHA-256 fixed vectors
// ---------------------------------------------------------------------------
static void TestSha256Vectors() {
    struct Vec {
        size_t len;
        const char* hex;
    };
    // NIST/FIPS padding boundaries (55/56/63/64/65/119/120/127/128/129 bytes).
    const Vec vecs[] = {
        { 0, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855" },
        { 1, "ca978112ca1bbdcafac231b39a23dc4da786eff8147c4e72b9807785afee48bb" },
        { 3, "9834876dcfb05cb167a5c24953eba58c4ac89b1adf57f28f2f9d09af107ee8f0" },
        { 55, "9f4390f8d30c2dd92ec9f095b65e2b9ae9b0a925a5258e241c9f1e910f734318" },
        { 56, "b35439a4ac6f0948b6d6f9e3c6af0f5f590ce20f1bde7090ef7970686ec6738a" },
        { 57, "f13b2d724659eb3bf47f2dd6af1accc87b81f09f59f2b75e5c0bed6589dfe8c6" },
        { 63, "7d3e74a05d7db15bce4ad9ec0658ea98e3f06eeecf16b4c6fff2da457ddc2f34" },
        { 64, "ffe054fe7ae0cb6dc65c3af9b61d5209f439851db43d0ba5997337df154668eb" },
        { 65, "635361c48bb9eab14198e76ea8ab7f1a41685d6ad62aa9146d301d4f17eb0ae0" },
        { 119, "31eba51c313a5c08226adf18d4a359cfdfd8d2e816b13f4af952f7ea6584dcfb" },
        { 120, "2f3d335432c70b580af0e8e1b3674a7c020d683aa5f73aaaedfdc55af904c21c" },
        { 127, "c57e9278af78fa3cab38667bef4ce29d783787a2f731d4e12200270f0c32320a" },
        { 128, "6836cf13bac400e9105071cd6af47084dfacad4e5e302c94bfed24e013afb73e" },
        { 129, "c12cb024a2e5551cca0e08fce8f1c5e314555cc3fef6329ee994a3db752166ae" },
        { 1000, "41edece42d63e8d9bf515a9ba6932e1c20cbc9f5a5d134645adb5db1b9737ea3" },
    };
    for (const Vec& v : vecs) {
        const std::string s(v.len, 'a');
        CHECK(CatalogSha256Hex(s) == v.hex);
        CHECK(CatalogSha256Hex(s.data(), s.size()) == v.hex);
        CHECK(CatalogSha256Hex(s).size() == 64u);
    }
    CHECK(CatalogSha256Hex(std::string()) == "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
    CHECK(CatalogSha256Hex(nullptr, 0) == "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
    CHECK(CatalogSha256Hex("abc", 3) == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    CHECK(CatalogSha256Hex("The quick brown fox jumps over the lazy dog") ==
          "d7a8fbb307d7809469ca9abcb0082e4f8d5651e46d3cdb762d02d0bf37c9e592");
    // Embedded NUL and 0xFF bytes must be hashed as data, not treated as C strings.
    const std::string z("\x00\x00\xff", 3);
    CHECK(CatalogSha256Hex(z) == "ae974d4a74c2371d8cfe842b7aa4f6698de8570526eeb3db1941b0b72311d470");
    CHECK(CatalogSha256Hex(z.data(), z.size()) == CatalogSha256Hex(z));
    // One million 'a' (FIPS 180-4 long vector).
    const std::string million(1000000, 'a');
    CHECK(CatalogSha256Hex(million) == "cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0");
    // Output is lowercase hex only.
    const std::string emptyHex = CatalogSha256Hex(std::string());
    bool lowerHex = emptyHex.size() == 64u;
    for (const char c : emptyHex) {
        if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) lowerHex = false;
    }
    CHECK(lowerHex);
}

// ---------------------------------------------------------------------------
// On-disk default catalog
// ---------------------------------------------------------------------------
static std::filesystem::path FindDefaultCatalog() {
    std::error_code ec;
    std::vector<std::filesystem::path> candidates;
    const std::filesystem::path src(__FILE__);
    candidates.push_back(src.parent_path().parent_path().parent_path() / "renderer" / "catalog" / "catalog.json");
    std::filesystem::path cwd = std::filesystem::current_path(ec);
    for (int i = 0; i < 6 && !cwd.empty(); ++i) {
        candidates.push_back(cwd / "renderer" / "catalog" / "catalog.json");
        const std::filesystem::path parent = cwd.parent_path();
        if (parent == cwd) break;
        cwd = parent;
    }
    for (const auto& c : candidates) {
        if (std::filesystem::is_regular_file(c, ec)) return c;
    }
    return candidates.front();
}

static bool ReadAllBytes(const std::filesystem::path& path, std::string& out) {
    std::ifstream in(path, std::ios::binary);
    if (!in) return false;
    out.assign(std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>());
    return in.good() || in.eof();
}

static void TestDefaultCatalogFile() {
    const std::filesystem::path catalogPath = FindDefaultCatalog();
    std::string raw;
    const bool haveRaw = ReadAllBytes(catalogPath, raw);
    CHECK(haveRaw);
    if (!haveRaw) {
        std::printf("FAIL default catalog not found near %s\n", catalogPath.string().c_str());
        return;
    }
    CHECK(raw.size() == 1386u);
    CHECK(CatalogSha256Hex(raw) == "10e5e97057042ca6706afbf45f61e79136ee1f859a2738bae24dd68a57cfc08a");

    CatalogSnapshot snap;
    CatalogError err;
    err.code = "stale";
    const bool loaded = LoadCatalogFile(catalogPath.wstring(), snap, &err);
    CHECK(loaded);
    if (!loaded) {
        std::printf("FAIL LoadCatalogFile(default) -> %s\n", err.Summary().c_str());
        return;
    }
    CHECK(err.Ok() && err.code.empty() && err.path.empty() && err.detail.empty() && err.rawSha256.empty());
    CHECK(err.line == 0 && err.column == 0);
    CHECK(snap.schemaVersion == 2u);
    CHECK(snap.catalogVersion == "2026.12.29.1");
    CHECK(snap.hash == "10e5e97057042ca6706afbf45f61e79136ee1f859a2738bae24dd68a57cfc08a");
    CHECK(snap.hash == CatalogSha256Hex(raw));
    CHECK(snap.hash.size() == 64u);

    // Primitives are normalized in byte-wise id order, independent of JSON key order.
    CHECK(snap.primitives.size() == 4u);
    if (snap.primitives.size() == 4u) {
        const CatalogKernel kernels[] = { CatalogKernel::ButtonIcon, CatalogKernel::Icon, CatalogKernel::Slider,
                                          CatalogKernel::TextDetail };
        const char* ids[] = { "button.icon", "icon.lead", "slider.main", "text.detail" };
        for (size_t i = 0; i < 4u; ++i) {
            CHECK(snap.primitives[i].id == ids[i]);
            CHECK(snap.primitives[i].kernel == kernels[i]);
            CHECK(snap.primitives[i].HasLength() == (kernels[i] == CatalogKernel::Slider));
        }
        const CatalogPrimitive& button = snap.primitives[0];
        CHECK(button.length.defaultValueFill && button.length.defaultDip == 0 && button.length.minDip == 0 &&
              button.length.maxDip == 0 && !button.length.allowFixed);
        const CatalogPrimitive& icon = snap.primitives[1];
        CHECK(icon.length.defaultValueFill && icon.length.defaultDip == 0 && icon.length.minDip == 0 &&
              icon.length.maxDip == 0 && !icon.length.allowFixed);
        const CatalogPrimitive& slider = snap.primitives[2];
        CHECK(slider.HasLength());
        CHECK(slider.length.defaultValueFill);
        CHECK(slider.length.defaultDip == 0);
        CHECK(slider.length.minDip == kCatalogV2SliderAbsMinDip);
        CHECK(slider.length.maxDip == kCatalogV2SliderAbsMaxDip);
        CHECK(slider.length.minDip == 96 && slider.length.maxDip == 480);
        CHECK(slider.length.allowFixed);
        const CatalogPrimitive& text = snap.primitives[3];
        CHECK(text.length.defaultValueFill && text.length.defaultDip == 0 && text.length.minDip == 0 &&
              text.length.maxDip == 0 && !text.length.allowFixed);
    }

    // Templates are normalized in byte-wise id order: flex-fill, flex-left, inline-slider.
    CHECK(snap.templates.size() == 3u);
    if (snap.templates.size() == 3u) {
        const CatalogTemplate& flexFill = snap.templates[0];
        CHECK(flexFill.id == "flex-fill");
        CHECK(flexFill.kind == CatalogTemplateKind::Flex);
        CHECK(flexFill.justify == CatalogFlexJustify::SpaceBetween);
        CHECK(flexFill.frame.mode == CatalogFrameMode::Row && flexFill.frame.heightDip == 42);
        CHECK(flexFill.slots.empty());
        const std::vector<std::string> allowed = { "icon.lead", "slider.main", "button.icon", "text.detail" };
        CHECK(flexFill.allowed == allowed);
        CHECK(flexFill.limits.minItems == 1 && flexFill.limits.maxItems == 4);
        CHECK(flexFill.limits.maxSlider == 1 && flexFill.limits.maxButtons == 2);

        const CatalogTemplate& flex = snap.templates[1];
        CHECK(flex.id == "flex-left");
        CHECK(flex.kind == CatalogTemplateKind::Flex);
        CHECK(flex.justify == CatalogFlexJustify::Start);
        CHECK(flex.frame.mode == CatalogFrameMode::Row && flex.frame.heightDip == 42);
        CHECK(flex.slots.empty());
        CHECK(flex.allowed == allowed);
        CHECK(flex.limits.minItems == 1 && flex.limits.maxItems == 4);
        CHECK(flex.limits.maxSlider == 1 && flex.limits.maxButtons == 2);

        const CatalogTemplate& fixed = snap.templates[2];
        CHECK(fixed.id == "inline-slider");
        CHECK(fixed.kind == CatalogTemplateKind::Fixed);
        CHECK(fixed.frame.mode == CatalogFrameMode::Row && fixed.frame.heightDip == 42);
        CHECK(fixed.allowed.empty());
        CHECK(fixed.limits.minItems == 0 && fixed.limits.maxItems == 0 && fixed.limits.maxSlider == 0 &&
              fixed.limits.maxButtons == 0);
        CHECK(fixed.slots.size() == 3u);
        if (fixed.slots.size() == 3u) {
            CHECK(fixed.slots[0].slot == "lead" && fixed.slots[0].primitive == "icon.lead");
            CHECK(fixed.slots[0].kernel == CatalogKernel::Icon && !fixed.slots[0].required);
            CHECK(fixed.slots[0].lengthFill && fixed.slots[0].lengthDip == 0);
            CHECK(fixed.slots[1].slot == "main" && fixed.slots[1].primitive == "slider.main");
            CHECK(fixed.slots[1].kernel == CatalogKernel::Slider && fixed.slots[1].required);
            CHECK(fixed.slots[1].lengthFill && fixed.slots[1].lengthDip == 0);
            CHECK(fixed.slots[2].slot == "detail" && fixed.slots[2].primitive == "text.detail");
            CHECK(fixed.slots[2].kernel == CatalogKernel::TextDetail && !fixed.slots[2].required);
            CHECK(fixed.slots[2].lengthFill && fixed.slots[2].lengthDip == 0);
        }
    }

    // Lookup helpers.
    CHECK(snap.FindPrimitive("slider.main") != nullptr);
    if (const CatalogPrimitive* p = snap.FindPrimitive("slider.main")) CHECK(p == &snap.primitives[2]);
    CHECK(snap.FindPrimitive("flex-left") == nullptr); // a template id is never a primitive
    CHECK(snap.FindPrimitive("nope.preset") == nullptr);
    CHECK(snap.FindTemplate("inline-slider") != nullptr);
    if (const CatalogTemplate* t = snap.FindTemplate("inline-slider")) CHECK(t == &snap.templates[2]);
    CHECK(snap.FindTemplate("slider.main") == nullptr);
    CHECK(snap.FindTemplate("nope") == nullptr);

    // The in-memory parser and the file loader normalize the same bytes identically.
    CatalogSnapshot viaBytes = ExpectOk(raw, "default via ParseCatalogUtf8");
    CHECK(SnapshotEqual(snap, viaBytes));

    // The on-disk default is semantically the DRAFT-2 compact fixture even though
    // its formatting differs, so its raw-byte hash differs.
    CatalogSnapshot compact = ExpectOk(Base(), "compact base fixture");
    CHECK(ModelEqual(compact, snap));
    CHECK(compact.hash != snap.hash);
    CHECK(compact.hash == "db7502272501ac394b7876484b945f697e5a3088a3b8722f182935a363825337");
}

// ---------------------------------------------------------------------------
// Compiled kernel capability table
// ---------------------------------------------------------------------------
static void TestCapabilityTable() {
    struct Row {
        CatalogKernel kernel;
        const char* name;
        bool supportsLength;
        bool defaultLengthFill;
        int minDip;
        int maxDip;
        bool allowFixed;
        bool patchValue;
        bool patchText;
        bool patchEnabled;
        bool emitsChange;
        bool emitsCommit;
        bool emitsClick;
    };
    const Row rows[] = {
        { CatalogKernel::Icon, "icon", false, false, 0, 0, false, false, false, false, false, false, false },
        { CatalogKernel::Slider, "slider", true, true, 96, 480, true, true, false, true, true, true, false },
        { CatalogKernel::TextDetail, "text.detail", false, false, 0, 0, false, false, true, false, false, false, false },
        { CatalogKernel::ButtonIcon, "button.icon", false, false, 0, 0, false, false, false, true, false, false, true },
    };
    for (const Row& r : rows) {
        const CatalogKernelCapability* byName = FindCatalogKernel(std::string(r.name));
        const CatalogKernelCapability* byEnum = FindCatalogKernel(r.kernel);
        CHECK(byName != nullptr);
        CHECK(byEnum != nullptr);
        if (!byName || !byEnum) continue;
        CHECK(byName == byEnum);
        CHECK(byName->kernel == r.kernel);
        CHECK(std::string(byName->name) == r.name);
        CHECK(std::string(CatalogKernelName(r.kernel)) == r.name);
        CHECK(byName->supportsLength == r.supportsLength);
        CHECK(byName->defaultLengthFill == r.defaultLengthFill);
        CHECK(byName->minLengthDip == r.minDip);
        CHECK(byName->maxLengthDip == r.maxDip);
        CHECK(byName->allowFixedLength == r.allowFixed);
        CHECK(byName->patchValue == r.patchValue);
        CHECK(byName->patchText == r.patchText);
        CHECK(byName->patchEnabled == r.patchEnabled);
        CHECK(byName->emitsChange == r.emitsChange);
        CHECK(byName->emitsCommit == r.emitsCommit);
        CHECK(byName->emitsClick == r.emitsClick);
    }
    const char* unknown[] = { "toggle", "Icon", "SLIDER", "button", "text", "icon ", "", "slider.split" };
    for (const char* name : unknown) CHECK(FindCatalogKernel(std::string(name)) == nullptr);
    CHECK(FindCatalogKernel(static_cast<CatalogKernel>(99)) == nullptr);
    CHECK(std::string(CatalogKernelName(static_cast<CatalogKernel>(99))).empty());
    CHECK(std::string(CatalogKernelName(CatalogKernel::Slider)) == "slider");
    // The four enum values are distinct and stable.
    CHECK(static_cast<int>(CatalogKernel::Icon) == 0 && static_cast<int>(CatalogKernel::Slider) == 1);
    CHECK(static_cast<int>(CatalogKernel::TextDetail) == 2 && static_cast<int>(CatalogKernel::ButtonIcon) == 3);
    // Frozen compiled bounds (catalog may only narrow them).
    CHECK(kCatalogV2MaxBytes == 131072u);
    CHECK(kCatalogV2SchemaVersion == 2u);
    CHECK(kCatalogV2MaxPrimitives == 128 && kCatalogV2MaxTemplates == 64);
    CHECK(kCatalogV2MaxItemsPerRow == 4 && kCatalogV2MaxFlexAllowed == 128);
    CHECK(kCatalogV2SliderAbsMinDip == 96 && kCatalogV2SliderAbsMaxDip == 480);
    CHECK(kCatalogV2MaxFlexSlider == 1 && kCatalogV2MaxFlexButtons == 2);
    CHECK(kCatalogV2MaxJsonDepth == 16);
}

// ---------------------------------------------------------------------------
// In-memory catalog: identity, normalization and valid variations
// ---------------------------------------------------------------------------
static void TestInlineCatalogAndIdentity() {
    const std::string baseRaw = Base();
    CHECK(baseRaw.size() == 998u);
    CatalogSnapshot base = ExpectOk(baseRaw, "base compact");
    CHECK(base.hash == "db7502272501ac394b7876484b945f697e5a3088a3b8722f182935a363825337");
    CHECK(base.schemaVersion == 2u);
    CHECK(base.catalogVersion == "2026.12.29.1");
    CHECK(base.primitives.size() == 4u && base.templates.size() == 3u);
    CHECK(base.primitives.size() == 4u && base.primitives[0].id == "button.icon" &&
          base.primitives[1].id == "icon.lead" && base.primitives[2].id == "slider.main" &&
          base.primitives[3].id == "text.detail");
    CHECK(base.templates.size() == 3u && base.templates[0].id == "flex-fill" &&
          base.templates[1].id == "flex-left" && base.templates[2].id == "inline-slider");
    if (base.templates.size() == 3u) {
        CHECK(base.templates[0].justify == CatalogFlexJustify::SpaceBetween);
        CHECK(base.templates[1].justify == CatalogFlexJustify::Start);
        CHECK(base.templates[0].frame.mode == CatalogFrameMode::Row && base.templates[0].frame.heightDip == 42);
        CHECK(base.templates[1].frame.mode == CatalogFrameMode::Row && base.templates[1].frame.heightDip == 42);
        CHECK(base.templates[2].frame.mode == CatalogFrameMode::Row && base.templates[2].frame.heightDip == 42);
    }

    // Same model written with object members in a different order: identical
    // normalized snapshot, different raw-byte identity.
    const std::string reordered =
        std::string("{\"templates\":{\"flex-left\":") + kFlexValue + ",\"inline-slider\":" + kFixedValue +
        ",\"flex-fill\":" + kFlexFillValue +
        "},\"primitives\":{\"text.detail\":{\"kernel\":\"text.detail\"},\"button.icon\":{\"kernel\":\"button.icon\"},"
        "\"slider.main\":{\"length\":{\"allowFixed\":true,\"max\":480,\"min\":96,\"default\":\"fill\"},"
        "\"kernel\":\"slider\"},\"icon.lead\":{\"kernel\":\"icon\"}},"
        "\"catalogVersion\":\"2026.12.29.1\",\"schemaVersion\":2}";
    CatalogSnapshot re = ExpectOk(reordered, "reordered members");
    CHECK(ModelEqual(re, base));
    CHECK(re.hash != base.hash);
    CHECK(re.hash == CatalogSha256Hex(reordered));
    // Declared order inside templates is preserved even though primitives are sorted.
    if (re.templates.size() == 3u) {
        const std::vector<std::string> allowed = { "icon.lead", "slider.main", "button.icon", "text.detail" };
        CHECK(re.templates[1].allowed == allowed);
        CHECK(re.templates[1].justify == CatalogFlexJustify::Start);
        CHECK(re.templates[0].justify == CatalogFlexJustify::SpaceBetween);
        CHECK(re.templates[2].slots.size() == 3u);
        if (re.templates[2].slots.size() == 3u) {
            CHECK(re.templates[2].slots[0].slot == "lead" && re.templates[2].slots[1].slot == "main" &&
                  re.templates[2].slots[2].slot == "detail");
        }
    }

    // Hash covers exact raw bytes: trailing whitespace is accepted, changes the
    // hash and pins the documented vectors.
    const std::string padSpace = baseRaw + " ";
    const std::string padMixed = baseRaw + " \n\t\r\n";
    const std::string padNewline = baseRaw + "\n";
    CatalogSnapshot sSpace = ExpectOk(padSpace, "trailing space");
    CatalogSnapshot sMixed = ExpectOk(padMixed, "trailing mixed whitespace");
    CatalogSnapshot sNewline = ExpectOk(padNewline, "trailing newline");
    CHECK(sSpace.hash == "7d3da5798a4bf41040caa5f1574038057751b8822d785131400fe1be395badac");
    CHECK(sMixed.hash == "65e4c828aa0df4fe152e4614e55065973f1ab263148156e0d9e863287e14b086");
    CHECK(sNewline.hash == "7b28ec8a44240796f9d90c64d053cc32d824942280a4be4a13ef74e907a51c26");
    CHECK(ModelEqual(sSpace, base) && ModelEqual(sMixed, base) && ModelEqual(sNewline, base));
    CHECK(sSpace.hash != base.hash && sMixed.hash != base.hash && sNewline.hash != base.hash);
    ExpectBad(baseRaw + "x", "trailing garbage x", "catalog_invalid_json", "$");
    ExpectBad(baseRaw + "{}", "trailing second document", "catalog_invalid_json", "$");
    ExpectBad(baseRaw + ",", "trailing comma outside value", "catalog_invalid_json", "$");
    ExpectBad(baseRaw + "]", "trailing bracket", "catalog_invalid_json", "$");

    // catalogVersion is a display label but still part of raw-byte identity.
    const std::string v3 = Rep(Base(), kVersionToken, "\"catalogVersion\":\"2026.12.26.3\"");
    CatalogSnapshot s3 = ExpectOk(v3, "version .3");
    CHECK(s3.catalogVersion == "2026.12.26.3");
    CHECK(s3.hash == "d72bc49b2f196159e198f48b40fe8e80a590a9bfcd4d7d50439a163bced1e0d7");
    CHECK(s3.hash != base.hash);
    CHECK(s3.FindPrimitive("slider.main") != nullptr && s3.FindTemplate("flex-left") != nullptr);

    // \u escapes decode before validation (Python json semantics).
    const std::string escVersion =
        Rep(Base(), kVersionToken, R"("catalogVersion":"\u0032026.12.29.1")");
    CatalogSnapshot sEsc = ExpectOk(escVersion, "escaped version");
    CHECK(sEsc.catalogVersion == "2026.12.29.1");
    CHECK(ModelEqual(sEsc, base));
    CHECK(sEsc.hash != base.hash);
    CHECK(sEsc.hash == CatalogSha256Hex(escVersion));
    const std::string escPrimId =
        Rep(Base(), kIconEntryToken, R"("icon\u002elead":{"kernel":"icon"})");
    CatalogSnapshot sEscId = ExpectOk(escPrimId, "escaped primitive id");
    CHECK(sEscId.primitives.size() == 4u && sEscId.FindPrimitive("icon.lead") != nullptr);
    CHECK(ModelEqual(sEscId, base));
    CHECK(sEscId.hash != base.hash);

    // Valid catalogVersion boundaries.
    const std::string validVersions[] = { "a", "0", "A.b-c_0", RepeatChar('x', 32), "2026.12.29.1", "Z9-._" };
    for (const std::string& v : validVersions) {
        CatalogSnapshot s = ExpectOk(WithVersion(v), "valid catalogVersion");
        CHECK(s.catalogVersion == v);
    }

    // The empty catalog is valid (but is NOT a fallback for a missing/broken file).
    const std::string emptyDoc =
        R"({"schemaVersion":2,"catalogVersion":"v","primitives":{},"templates":{}})";
    CatalogSnapshot empty = ExpectOk(emptyDoc, "empty catalog");
    CHECK(empty.schemaVersion == 2u && empty.catalogVersion == "v");
    CHECK(empty.primitives.empty() && empty.templates.empty());
    CHECK(empty.hash == "1d1a4746668e03de48a3b037af8a9f901c8110f2549bd936eaa9946081f97eb9");
    CHECK(empty.hash == CatalogSha256Hex(emptyDoc));
    CHECK(empty.FindPrimitive("icon.lead") == nullptr && empty.FindTemplate("flex-left") == nullptr);

    // A slider primitive that omits `length` gets the compiled kernel defaults.
    const std::string omitLength = Rep(Base(), "," + kSliderLengthToken, "");
    CatalogSnapshot sDef = ExpectOk(omitLength, "slider without length");
    const CatalogPrimitive* pDef = sDef.FindPrimitive("slider.main");
    CHECK(pDef != nullptr);
    if (pDef) {
        CHECK(pDef->HasLength());
        CHECK(pDef->length.defaultValueFill && pDef->length.defaultDip == 0);
        CHECK(pDef->length.minDip == 96 && pDef->length.maxDip == 480);
        CHECK(pDef->length.allowFixed);
    }

    // The catalog may narrow the slider preset (range, default, fixed lengths).
    struct LenCfg {
        const char* token;
        bool fill;
        int dip;
        int mn;
        int mx;
        bool allowFixed;
    };
    const LenCfg cfgs[] = {
        { R"({"default":120,"min":100,"max":200,"allowFixed":true})", false, 120, 100, 200, true },
        { R"({"default":"fill","min":96,"max":480,"allowFixed":false})", true, 0, 96, 480, false },
        { R"({"default":96,"min":96,"max":96,"allowFixed":true})", false, 96, 96, 96, true },
        { R"({"default":480,"min":96,"max":480,"allowFixed":true})", false, 480, 96, 480, true },
        { R"({"default":100,"min":100,"max":200,"allowFixed":true})", false, 100, 100, 200, true },
        { R"({"default":200,"min":100,"max":200,"allowFixed":true})", false, 200, 100, 200, true },
        { R"({"default":"fill","min":100,"max":200,"allowFixed":true})", true, 0, 100, 200, true },
        { R"({"default":"fill","min":100,"max":200,"allowFixed":false})", true, 0, 100, 200, false },
        { R"({"allowFixed":true,"max":480,"min":96,"default":"fill"})", true, 0, 96, 480, true },
    };
    for (const LenCfg& cfg : cfgs) {
        CatalogSnapshot s = ExpectOk(WithSliderLengthToken(cfg.token), "narrowed slider preset");
        const CatalogPrimitive* p = s.FindPrimitive("slider.main");
        CHECK(p != nullptr);
        if (!p) continue;
        CHECK(p->HasLength());
        CHECK(p->length.defaultValueFill == cfg.fill);
        CHECK(p->length.defaultDip == cfg.dip);
        CHECK(p->length.minDip == cfg.mn);
        CHECK(p->length.maxDip == cfg.mx);
        CHECK(p->length.allowFixed == cfg.allowFixed);
    }
}

// ---------------------------------------------------------------------------
// LoadCatalogFile: Win32 one-shot read path
// ---------------------------------------------------------------------------
static bool WriteAllBytes(const std::filesystem::path& path, const std::string& bytes) {
    std::ofstream out(path, std::ios::binary | std::ios::trunc);
    if (!out) return false;
    if (!bytes.empty()) out.write(bytes.data(), static_cast<std::streamsize>(bytes.size()));
    out.close();
    return !out.fail();
}

static CatalogError ExpectFileBad(const std::filesystem::path& path, const char* label, const char* code,
                                  bool expectPosition) {
    ++checks;
    CatalogSnapshot snap = MakeSentinel();
    const CatalogSnapshot sentinel = MakeSentinel();
    CatalogError err;
    err.code = "stale";
    err.path = "stale";
    err.detail = "stale";
    err.line = 99;
    err.column = 99;
    err.rawSha256 = "stale";
    const bool ok = LoadCatalogFile(path.wstring(), snap, &err);
    if (ok) {
        std::printf("FAIL [%s] accepted file, expected %s\n", label, code);
        ++fails;
        return err;
    }
    bool bad = false;
    if (err.code != code || (!expectPosition && err.path != "$")) {
        std::printf("FAIL [%s] got code=%s path=%s want code=%s\n", label, err.code.c_str(), err.path.c_str(), code);
        bad = true;
    }
    if (expectPosition && (err.line < 1 || err.column < 1)) {
        std::printf("FAIL [%s] expected 1-based line/column, got %d:%d\n", label, err.line, err.column);
        bad = true;
    }
    if (!expectPosition && (err.line != 0 || err.column != 0)) {
        std::printf("FAIL [%s] expected line/column 0 for I/O or size failure, got %d:%d\n", label, err.line, err.column);
        bad = true;
    }
    if (!SnapshotEqual(snap, sentinel)) {
        std::printf("FAIL [%s] failed load modified `out`\n", label);
        bad = true;
    }
    if (bad) ++fails;
    return err;
}

static void TestFileLoader() {
    std::error_code ec;
    const std::filesystem::path tempRoot = std::filesystem::temp_directory_path(ec);
    CHECK(!ec);
    const std::filesystem::path dir =
        tempRoot / ("wcb2_catalog_v2_tests_" + std::to_string(static_cast<unsigned long>(GetCurrentProcessId())));
    std::filesystem::remove_all(dir, ec);
    ec.clear();
    const bool made = std::filesystem::create_directories(dir, ec);
    CHECK(made && !ec);
    if (!made) return;

    // Missing file -> catalog_missing, no raw hash (no bytes were available).
    {
        CatalogError e = ExpectFileBad(dir / "nope.json", "missing file", "catalog_missing", false);
        CHECK(e.line == 0 && e.column == 0);
        CHECK(e.rawSha256.empty());
        CHECK(e.detail.rfind("win32=", 0) == 0);
        CHECK(e.Summary().rfind("catalog_missing", 0) == 0);
    }
    // A directory cannot be opened as a catalog file -> catalog_unreadable.
    {
        CatalogError e = ExpectFileBad(dir, "directory as file", "catalog_unreadable", false);
        CHECK(e.rawSha256.empty());
        CHECK(e.detail.rfind("win32=", 0) == 0);
    }
    // Empty path -> catalog_unreadable without touching Win32.
    {
        CatalogError e = ExpectFileBad(std::filesystem::path(), "empty path", "catalog_unreadable", false);
        CHECK(e.rawSha256.empty());
        CHECK(e.detail == "empty path");
    }

    // Valid file: identical snapshot to in-memory parsing, error cleared.
    {
        const std::filesystem::path goodPath = dir / "good.json";
        const std::string raw = Base();
        CHECK(WriteAllBytes(goodPath, raw));
        CatalogSnapshot snap = MakeSentinel();
        CatalogError err;
        err.code = "stale";
        err.line = 5;
        const bool ok = LoadCatalogFile(goodPath.wstring(), snap, &err);
        CHECK(ok);
        CHECK(err.Ok() && err.code.empty() && err.path.empty() && err.detail.empty() && err.line == 0 &&
              err.column == 0 && err.rawSha256.empty());
        if (ok) {
            CHECK(err.Ok());
            CHECK(snap.hash == "db7502272501ac394b7876484b945f697e5a3088a3b8722f182935a363825337");
            CatalogSnapshot expected = ExpectOk(raw, "in-memory base for file compare");
            CHECK(SnapshotEqual(snap, expected));
            CHECK(snap.catalogVersion == "2026.12.29.1");
        }
        // error == nullptr is accepted.
        CatalogSnapshot snap2;
        CHECK(LoadCatalogFile(goodPath.wstring(), snap2, nullptr));
        CHECK(SnapshotEqual(snap, snap2));

        // A non-ASCII file name still resolves through the wide Win32 API.
        const std::filesystem::path widePath = dir / std::wstring(L"\u76ee\u5f55-\u76ee\u5f55.json");
        CHECK(WriteAllBytes(widePath, raw));
        CatalogSnapshot snapWide;
        CatalogError errWide;
        CHECK(LoadCatalogFile(widePath.wstring(), snapWide, &errWide));
        if (errWide.Ok()) CHECK(SnapshotEqual(snap, snapWide));
    }

    // Invalid content read from a file reports the same code/path as in-memory
    // parsing and carries the hash of the exact bytes read.
    {
        const std::string raw = WithSchemaToken("3");
        const std::filesystem::path badPath = dir / "bad-schema.json";
        CHECK(WriteAllBytes(badPath, raw));
        CatalogError e = ExpectFileBad(badPath, "file schema 3", "catalog_invalid_schema_version", true);
        CHECK(e.path == "$.schemaVersion");
        CHECK(e.rawSha256 == CatalogSha256Hex(raw));
        CHECK(e.detail == "unsupported schemaVersion");
        // Loader and in-memory parser agree.
        CatalogError mem = ExpectBad(raw, "memory schema 3", "catalog_invalid_schema_version", "$.schemaVersion");
        CHECK(mem.code == e.code && mem.path == e.path && mem.rawSha256 == e.rawSha256);
    }

    // Oversize file: catalog_too_large with hash over the whole file, out untouched.
    {
        const std::string big = Base() + RepeatChar(' ', kCatalogV2MaxBytes);
        CHECK(big.size() > kCatalogV2MaxBytes);
        const std::filesystem::path bigPath = dir / "big.json";
        CHECK(WriteAllBytes(bigPath, big));
        CatalogError e = ExpectFileBad(bigPath, "oversize file", "catalog_too_large", false);
        CHECK(e.line == 0 && e.column == 0);
        CHECK(e.rawSha256 == CatalogSha256Hex(big));
        CHECK(e.detail == "raw size exceeds 131072 bytes");
        // error == nullptr must not crash.
        CatalogSnapshot snap = MakeSentinel();
        CHECK(!LoadCatalogFile(bigPath.wstring(), snap, nullptr));
        CHECK(SnapshotEqual(snap, MakeSentinel()));
    }

    // Exactly 131072 bytes is not too large: a valid document padded with spaces.
    {
        const std::string baseRaw = Base();
        const std::string padded = baseRaw + RepeatChar(' ', kCatalogV2MaxBytes - baseRaw.size());
        CHECK(padded.size() == kCatalogV2MaxBytes);
        const std::filesystem::path maxPath = dir / "max.json";
        CHECK(WriteAllBytes(maxPath, padded));
        CatalogSnapshot snap = MakeSentinel();
        CatalogError err;
        err.code = "stale";
        const bool ok = LoadCatalogFile(maxPath.wstring(), snap, &err);
        CHECK(ok);
        if (ok) {
            CHECK(err.Ok());
            CHECK(err.Ok() && err.code.empty() && err.rawSha256.empty());
            CHECK(snap.hash == CatalogSha256Hex(padded));
            CHECK(snap.hash != "db7502272501ac394b7876484b945f697e5a3088a3b8722f182935a363825337");
            CatalogSnapshot mem = ExpectOk(padded, "max in-memory");
            CHECK(SnapshotEqual(snap, mem));
        }
    }

    std::filesystem::remove_all(dir, ec);
    CHECK(!ec);
}

// ---------------------------------------------------------------------------
// Raw byte size limits (131072 accepted, 131073 rejected before parsing)
// ---------------------------------------------------------------------------
static void TestSizeLimits() {
    const std::string baseRaw = Base();
    const std::string padded = baseRaw + RepeatChar(' ', kCatalogV2MaxBytes - baseRaw.size());
    CHECK(padded.size() == kCatalogV2MaxBytes);
    CatalogSnapshot atLimit = ExpectOk(padded, "exactly 131072 bytes");
    CHECK(atLimit.hash == CatalogSha256Hex(padded));
    CHECK(atLimit.catalogVersion == "2026.12.29.1");
    CHECK(atLimit.primitives.size() == 4u && atLimit.templates.size() == 3u);

    const std::string over = padded + " ";
    CHECK(over.size() == kCatalogV2MaxBytes + 1);
    CatalogError e = ExpectBad(over, "131073 bytes", "catalog_too_large", "$", false);
    CHECK(e.line == 0 && e.column == 0);
    CHECK(e.rawSha256 == CatalogSha256Hex(over));
    CHECK(e.detail == "raw size exceeds 131072 bytes");

    // Size is checked before BOM / UTF-8 / JSON: an oversize invalid document is too_large.
    const std::string overSpaces(kCatalogV2MaxBytes + 1, ' ');
    CatalogError e2 = ExpectBad(overSpaces, "oversize whitespace", "catalog_too_large", "$", false);
    CHECK(e2.rawSha256 == CatalogSha256Hex(overSpaces));
    const std::string overBom = std::string("\xEF\xBB\xBF") + RepeatChar(' ', kCatalogV2MaxBytes);
    CHECK(overBom.size() == kCatalogV2MaxBytes + 3);
    ExpectBad(overBom, "oversize BOM", "catalog_too_large", "$", false);
    // Good bytes followed by text that would otherwise be a trailing-garbage error.
    const std::string overGarbage = baseRaw + RepeatChar(' ', kCatalogV2MaxBytes - baseRaw.size()) + "x";
    CHECK(overGarbage.size() == kCatalogV2MaxBytes + 1);
    ExpectBad(overGarbage, "oversize trailing garbage", "catalog_too_large", "$", false);
}

// ---------------------------------------------------------------------------
// Encoding, JSON syntax and string escapes
// ---------------------------------------------------------------------------
static void TestRawEncodingAndJsonSyntax() {
    const std::string baseRaw = Base();

    // BOM is rejected before UTF-8/JSON handling.
    {
        CatalogError e = ExpectBad(std::string("\xEF\xBB\xBF") + baseRaw, "BOM + base", "catalog_bom", "$");
        CHECK(e.line == 1 && e.column == 1);
        CHECK(e.detail == "UTF-8 BOM is not allowed");
        CHECK(e.rawSha256 == CatalogSha256Hex(std::string("\xEF\xBB\xBF") + baseRaw));
        ExpectBad("\xEF\xBB\xBF", "BOM only", "catalog_bom", "$");
        ExpectBad("\xEF\xBB", "truncated BOM", "catalog_invalid_utf8", "$");
    }

    // Invalid UTF-8 sequences anywhere are rejected.
    const char* badUtf8[] = {
        "\xFF",                     // invalid lead byte
        "\xFE",                     // invalid lead byte
        "\x80",                     // stray continuation
        "\xBF",                     // stray continuation
        "\xC0\xAF",                 // overlong '/'
        "\xC1\xBF",                 // overlong
        "\xE0\x80\xAF",             // overlong 3-byte
        "\xE0\x9F\xBF",             // overlong 3-byte boundary
        "\xED\xA0\x80",             // UTF-8 encoded surrogate U+D800
        "\xED\xBF\xBF",             // UTF-8 encoded surrogate U+DFFF
        "\xF0\x80\x80\xAF",         // overlong 4-byte
        "\xF0\x8F\xBF\xBF",         // overlong 4-byte boundary
        "\xF4\x90\x80\x80",         // above U+10FFFF
        "\xF5\x80\x80\x80",         // invalid lead
        "\xC2",                     // truncated 2-byte
        "\xE2\x82",                 // truncated 3-byte
        "\xF0\x9F\x98",             // truncated 4-byte
        "\xC2\x41",                 // bad continuation
    };
    for (const char* seq : badUtf8) {
        const std::string raw = std::string("{\"a\":\"") + seq + "\"}";
        CatalogError e = ExpectBad(raw, "invalid UTF-8", "catalog_invalid_utf8", "$");
        CHECK(e.rawSha256 == CatalogSha256Hex(raw));
    }
    // Invalid byte after an otherwise valid multi-byte character.
    {
        const std::string raw = std::string("{\"a\":\"\xE7\x89\x88\xFF\"}");
        ExpectBad(raw, "valid then invalid UTF-8", "catalog_invalid_utf8", "$");
    }
    // Well-formed multi-byte UTF-8 decodes fine and then fails the semantic rule
    // (not the UTF-8 rule).
    const std::string utf8Version = WithVersionLiteral("\"\xE7\x89\x88\xE6\x9C\xAC\""); // "版本"
    ExpectBad(utf8Version, "UTF-8 version", "catalog_invalid_version", "$.catalogVersion");
    ExpectBad(WithVersionLiteral("\"\xF0\x9F\x98\x80\""), "emoji version", "catalog_invalid_version",
              "$.catalogVersion");
    // Escaped non-ASCII code points: surrogate pair (emoji), lone high/low surrogate.
    ExpectBad(WithVersionLiteral(R"("\ud83d\ude00")"), "surrogate pair version", "catalog_invalid_version",
              "$.catalogVersion");
    ExpectBad(WithVersionLiteral(R"("\ud800")"), "lone high surrogate version", "catalog_invalid_version",
              "$.catalogVersion");
    ExpectBad(WithVersionLiteral(R"("\udc00")"), "lone low surrogate version", "catalog_invalid_version",
              "$.catalogVersion");
    ExpectBad(WithVersionLiteral(R"("\ud83d")"), "unpaired high surrogate version", "catalog_invalid_version",
              "$.catalogVersion");
    ExpectBad(WithVersionLiteral(R"("2026.12.29.1\u0000")"), "decoded NUL in version", "catalog_invalid_version",
              "$.catalogVersion");
    ExpectBad(WithVersionLiteral(R"("abc\n")"), "decoded newline in version", "catalog_invalid_version",
              "$.catalogVersion");

    // Empty / whitespace-only documents.
    ExpectBad("", "empty document", "catalog_invalid_json", "$");
    ExpectBad("   \n\t\r", "whitespace only", "catalog_invalid_json", "$");
    ExpectBad("\xEF\xBB\xBF", "BOM only already covered", "catalog_bom", "$");

    // Truncated documents and trailing garbage.
    ExpectBad(baseRaw.substr(0, 25), "truncated base", "catalog_invalid_json", "$");
    ExpectBad(baseRaw.substr(0, baseRaw.size() - 1), "missing final brace", "catalog_invalid_json", "$");
    ExpectBad(baseRaw + " garbage", "trailing garbage", "catalog_invalid_json", "$");
    ExpectBad(baseRaw + " 1", "trailing number", "catalog_invalid_json", "$");
    ExpectBad(baseRaw + std::string(1, '\0'), "trailing NUL", "catalog_invalid_json", "$");
    ExpectBad(baseRaw + "\xEF\xBB\xBF", "trailing BOM bytes", "catalog_invalid_json", "$");
    ExpectBad("{", "open brace only", "catalog_invalid_json", "$");
    ExpectBad("{\"a\":", "missing value", "catalog_invalid_json", "$");
    ExpectBad("{\"a\":1", "unterminated object", "catalog_invalid_json", "$");
    ExpectBad("[1,2", "unterminated array", "catalog_invalid_json", "$");
    ExpectBad("\"abc", "unterminated string", "catalog_invalid_json", "$");
    ExpectBad("{'schemaVersion':2}", "single-quoted key", "catalog_invalid_json", "$");
    ExpectBad("{\"a\":1,}", "trailing comma object", "catalog_invalid_json", "$");
    ExpectBad("{\"a\":[1,]}", "trailing comma array", "catalog_invalid_json", "$");
    ExpectBad("{\"a\" 1}", "missing colon", "catalog_invalid_json", "$");
    ExpectBad("{\"a\":1 \"b\":2}", "missing comma", "catalog_invalid_json", "$");
    ExpectBad("// comment\n{}", "comment not allowed", "catalog_invalid_json", "$");
    ExpectBad("{\"a\":1} // trailing comment", "trailing comment", "catalog_invalid_json", "$");
    ExpectBad("{,}", "leading comma object", "catalog_invalid_json", "$");
    ExpectBad("[,]", "leading comma array", "catalog_invalid_json", "$");

    // Bad literals and malformed number tokens are JSON syntax errors.
    const char* badSyntaxTokens[] = {
        "NaN", "Infinity", "-Infinity", "nan", "inf", "+2", ".5", "-.5", "01", "00", "-01", "1.", "-1.",
        "1e", "1e+", "1e-", "e1", "-", "--1", "+", "0x10", "tru", "fals", "nul", "True", "False", "Null",
        "undefined", "'2'",
    };
    for (const char* token : badSyntaxTokens) {
        ExpectBad(WithSchemaToken(token), "malformed schemaVersion token", "catalog_invalid_json", "$");
    }
    // Valid JSON numbers with fraction/exponent are a TYPE error for integer fields.
    const char* nonIntegerTokens[] = { "2.0", "2.5", "2e0", "2E0", "2e+0", "20e-1", "2e10", "0.2e1", "1e999" };
    for (const char* token : nonIntegerTokens) {
        ExpectBad(WithSchemaToken(token), "non-integer schemaVersion number", "catalog_invalid_type",
                  "$.schemaVersion");
    }

    // Unescaped control characters inside strings are not valid JSON.
    {
        std::string ctrl = "2026.12.29.1";
        ctrl.push_back('\0');
        CatalogError e = ExpectBad(Rep(Base(), "2026.12.29.1", ctrl), "raw NUL in string", "catalog_invalid_json", "$");
        CHECK(e.detail == "unescaped control character in string");
        std::string nl = "2026.12.29.1";
        nl.push_back('\n');
        ExpectBad(Rep(Base(), "2026.12.29.1", nl), "raw newline in string", "catalog_invalid_json", "$");
        std::string tab = "2026.12.29.1";
        tab.push_back('\t');
        ExpectBad(Rep(Base(), "2026.12.29.1", tab), "raw tab in string", "catalog_invalid_json", "$");
        std::string cr = "2026.12.29.1";
        cr.push_back('\r');
        ExpectBad(Rep(Base(), "2026.12.29.1", cr), "raw CR in string", "catalog_invalid_json", "$");
        std::string del = "2026.12.29.1";
        del.push_back('\x7f'); // DEL is allowed raw by RFC 8259 and decodes, then fails the version regex
        ExpectBad(Rep(Base(), "2026.12.29.1", del), "raw DEL in version", "catalog_invalid_version",
                  "$.catalogVersion");
    }

    // Bad string escapes.
    ExpectBad(WithVersionLiteral(R"("abc\x")"), "invalid escape x", "catalog_invalid_json", "$");
    ExpectBad(WithVersionLiteral(R"("abc\u12")"), "truncated unicode escape", "catalog_invalid_json", "$");
    ExpectBad(WithVersionLiteral(R"("abc\uZZZZ")"), "non-hex unicode escape", "catalog_invalid_json", "$");
    ExpectBad(WithVersionLiteral(R"("abc\u123")"), "short unicode escape", "catalog_invalid_json", "$");
    ExpectBad(WithVersionLiteral(R"("abc\U00000032")"), "capital U escape invalid", "catalog_invalid_json", "$");
    ExpectBad(WithVersionLiteral(R"("abc\'")"), "invalid escaped quote", "catalog_invalid_json", "$");
    ExpectBad(std::string("{\"a\":\"abc\\"), "escape at EOF1", "catalog_invalid_json", "$");
    ExpectBad(std::string("{\"a\":\"abc\\\""), "escaped quote never closes string", "catalog_invalid_json", "$");
    ExpectBad(std::string("{\"a\":\"abc\\u12"), "unicode escape at EOF1", "catalog_invalid_json", "$");

    // Valid escape forms decode as Python's json module does.
    CatalogSnapshot esc = ExpectOk(Rep(Base(), kVersionToken, R"("catalogVersion":"\u0032026.12.29.1")"),
                                   "valid escaped version");
    CHECK(esc.catalogVersion == "2026.12.29.1");
    // Escaped solidus / backslash escapes inside a field NAME are decoded before duplicate detection.
    const std::string dupEsc = Rep(Base(), kIconEntryToken,
                                   R"("icon.lead":{"kernel":"icon","\u006bernel":"icon"})");
    ExpectBad(dupEsc, "escaped duplicate kernel key", "catalog_duplicate_key", "$");
}

// ---------------------------------------------------------------------------
// Duplicate object keys and JSON nesting depth
// ---------------------------------------------------------------------------
static void TestDuplicateKeysAndDepth() {
    ExpectBad(R"({"schemaVersion":2,"schemaVersion":2})", "duplicate root schemaVersion", "catalog_duplicate_key",
              "$");
    ExpectBad(R"({"a":1,"a":2})", "duplicate root unknown key", "catalog_duplicate_key", "$");
    ExpectBad(R"({"a":1,"\u0061":2})", "duplicate root key via escape", "catalog_duplicate_key", "$");
    // Duplicate keys are rejected at every depth, even inside otherwise valid objects.
    ExpectBad(Rep(Base(), "\"kernel\":\"icon\"", "\"kernel\":\"icon\",\"kernel\":\"icon\""),
              "duplicate kernel in primitive", "catalog_duplicate_key", "$");
    ExpectBad(Rep(Base(), "\"default\":\"fill\",\"min\":96", "\"default\":\"fill\",\"default\":\"fill\",\"min\":96"),
              "duplicate default in length", "catalog_duplicate_key", "$");
    ExpectBad(Rep(Base(), "\"maxItems\":4", "\"maxItems\":4,\"maxItems\":4"), "duplicate maxItems in limits",
              "catalog_duplicate_key", "$");
    ExpectBad(Rep(Base(), std::string(kSlotLead), R"({"slot":"lead","required":false,"required":false,"primitive":"icon.lead"})"),
              "duplicate required in slot", "catalog_duplicate_key", "$");
    ExpectBad(Rep(Base(), "\"kind\":\"fixed\",", "\"kind\":\"fixed\",\"kind\":\"fixed\","),
              "duplicate kind in template", "catalog_duplicate_key", "$");
    ExpectBad(Rep(Base(), "\"catalogVersion\":\"2026.12.29.1\"",
                   "\"catalogVersion\":\"2026.12.29.1\",\"catalogV\\u0065rsion\":\"x\""),
              "duplicate version key via escape", "catalog_duplicate_key", "$");
    // A key may repeat inside different objects.
    {
        const std::string sameNameDifferentObjects =
            std::string("{\"schemaVersion\":2,\"catalogVersion\":\"x\",\"primitives\":{\"a.b\":")
            + kIconPrimitive + ",\"c.c\":" + kIconPrimitive + "},\"templates\":{}}";
        CatalogSnapshot s = ExpectOk(sameNameDifferentObjects, "same key in different objects");
        CHECK(s.primitives.size() == 2u);
    }

    // The root container counts as depth 1; 15 nested arrays reach depth 16 and
    // parse (then fail validation), the 16th nested array exceeds the limit.
    const std::string depth15 = std::string("{\"a\":") + RepeatChar('[', 15) + RepeatChar(']', 15) + "}";
    ExpectBad(depth15, "depth 16 allowed", "catalog_unknown_field", "$.a");
    const std::string depth16 = std::string("{\"a\":") + RepeatChar('[', 16) + RepeatChar(']', 16) + "}";
    CatalogError e16 = ExpectBad(depth16, "depth 17 rejected", "catalog_depth_exceeded", "$");
    CHECK(e16.detail == "JSON nesting depth exceeds 16");
    ExpectBad(std::string("{\"a\":") + RepeatChar('[', 17) + RepeatChar(']', 17) + "}",
              "depth 18 rejected", "catalog_depth_exceeded", "$");
    // Arrays as the root value: depth 16 parses and is then rejected by type.
    ExpectBad(RepeatChar('[', 16) + RepeatChar(']', 16), "root arrays depth 16", "catalog_invalid_type", "$");
    ExpectBad(RepeatChar('[', 17) + RepeatChar(']', 17), "root arrays depth 17", "catalog_depth_exceeded", "$");
    // A valid catalog structure sits at depth <= 5; nested objects behave like arrays.
    {
        std::string nested = "{\"a\":";
        for (int i = 0; i < 15; ++i) nested += "{\"a\":";
        nested += "1";
        for (int i = 0; i < 16; ++i) nested += "}";
        // root object depth 1 + 15 nested objects => deepest object at depth 16.
        ExpectBad(nested, "object depth 16 allowed", "catalog_unknown_field", "$.a");
        std::string deeper = "{\"a\":";
        for (int i = 0; i < 16; ++i) deeper += "{\"a\":";
        deeper += "1";
        for (int i = 0; i < 17; ++i) deeper += "}";
        ExpectBad(deeper, "object depth 17 rejected", "catalog_depth_exceeded", "$");
        // Pathological nesting stops at the depth limit instead of recursing without bound.
        ExpectBad(RepeatChar('[', 5000), "5000 open arrays", "catalog_depth_exceeded", "$");
        std::string deepObjects;
        for (int i = 0; i < 5000; ++i) deepObjects += "{\"a\":";
        deepObjects += "1";
        deepObjects += RepeatChar('}', 5000);
        ExpectBad(deepObjects, "5000 nested objects", "catalog_depth_exceeded", "$");
    }
}

// ---------------------------------------------------------------------------
// Root schema and catalogVersion
// ---------------------------------------------------------------------------
static void TestRootSchemaAndVersion() {
    // Root must be a JSON object (non-object, non-JSON values are type errors).
    const char* nonObjectRoots[] = { "[]", "\"x\"", "\"\"", "null", "true", "false", "2", "2.0", "-1", "[{}]" };
    for (const char* root : nonObjectRoots) {
        ExpectBad(root, "non-object root", "catalog_invalid_type", "$");
    }
    // Missing fields are reported in schema order.
    ExpectBad("{}", "empty root", "catalog_missing_field", "$.schemaVersion");
    ExpectBad(R"({"catalogVersion":"v","primitives":{},"templates":{}})", "missing schemaVersion",
              "catalog_missing_field", "$.schemaVersion");
    ExpectBad(R"({"schemaVersion":2})", "only schemaVersion", "catalog_missing_field", "$.catalogVersion");
    ExpectBad(R"({"schemaVersion":2,"catalogVersion":"v"})", "missing primitives", "catalog_missing_field",
              "$.primitives");
    ExpectBad(R"({"schemaVersion":2,"catalogVersion":"v","primitives":{}})", "missing templates",
              "catalog_missing_field", "$.templates");
    ExpectBad(Rep(Base(), "\"catalogVersion\":\"2026.12.29.1\",", ""), "remove catalogVersion",
              "catalog_missing_field", "$.catalogVersion");

    // Closed root: every field outside the frozen schema is rejected, including
    // style/layout/events/tiles and any attempt to supply the hash via the file.
    const char* forbiddenRootFields[] = {
        "styleProfile", "tiles", "style", "events", "layout", "children", "xaml", "color", "fontSize", "axis",
        "wrap", "catalogHash", "providers", "rows", "themes", "padding", "gap", "width", "enabled", "value",
    };
    for (const char* key : forbiddenRootFields) {
        const std::string raw = Rep(Base(), "\"schemaVersion\":2,", std::string("\"schemaVersion\":2,\"") + key + "\":{},");
        const std::string wantPath = std::string("$.") + key;
        ExpectBad(raw, "forbidden root field", "catalog_unknown_field", wantPath.c_str());
    }
    // Unknown field with a value that is not an object is still unknown_field.
    ExpectBad(Rep(Base(), "\"schemaVersion\":2,", "\"schemaVersion\":2,\"styleProfile\":\"evil\","),
              "unknown root field string value", "catalog_unknown_field", "$.styleProfile");
    // Unknown fields are checked before missing fields and before value validation.
    ExpectBad(R"({"zzz":1})", "unknown before missing", "catalog_unknown_field", "$.zzz");
    ExpectBad(R"({"schemaVersion":3,"zzz":1})", "unknown before schema version", "catalog_unknown_field", "$.zzz");
    // Unknown field path formatting mirrors Python's _jp / ascii() for ASCII keys.
    struct PathCase {
        const char* jsonKey; // raw JSON member text including quotes
        const char* wantPath;
    };
    const PathCase pathCases[] = {
        { "\"style-profile\"", "$['style-profile']" },
        { "\"1field\"", "$['1field']" },
        { "\"a'b\"", "$[\"a'b\"]" },
        { "\"a\\\"b\"", "$['a\"b']" },
        { "\"a'b\\\"c\"", "$['a\\'b\"c']" },
        { "\"a\\\\b\"", "$['a\\\\b']" },
        { "\"a b\"", "$['a b']" },
        { "\"a:b\"", "$['a:b']" },
        { "\"a\\tb\"", "$['a\\tb']" },
        { "\"abc\\n\"", "$.abc\n" }, // Python re `$` quirk: still a "simple" key, raw newline in path
        { "\"\\n\"", "$['\\n']" },
        { "\"a\\n\\n\"", "$['a\\n\\n']" },
        { "\"_ok_1\"", "$._ok_1" },
    };
    for (const PathCase& pc : pathCases) {
        const std::string raw = Rep(Base(), "\"schemaVersion\":2,", std::string("\"schemaVersion\":2,") + pc.jsonKey + ":1,");
        ExpectBad(raw, "unknown field path shape", "catalog_unknown_field", pc.wantPath);
    }
    // Non-ASCII unknown keys are ASCII-escaped byte-wise in the C++ path.
    {
        const std::string raw = std::string("{\"schemaVersion\":2,\"catalogVersion\":\"v\",\"primitives\":{},\"templates\":{},\"")
            + "\xE6\xA0\xB7\xE5\xBC\x8F" + "\":1}";
        CatalogError e = ExpectBad(raw, "non-ASCII unknown key", "catalog_unknown_field",
                                   "$['\\xe6\\xa0\\xb7\\xe5\\xbc\\x8f']");
        for (const char c : e.path) CHECK(static_cast<unsigned char>(c) < 0x80u);
    }

    // schemaVersion must be the integer 2.
    const char* wrongSchemas[] = { "3", "0", "1", "4", "63", "-1", "-2", "-0", "9223372036854775807",
                                   "9223372036854775808", "-9223372036854775808", "-9223372036854775809",
                                   "1000000000000000000000000000000", "-99999999999999999999999999999" };
    for (const char* token : wrongSchemas) {
        ExpectBad(WithSchemaToken(token), "wrong schemaVersion integer", "catalog_invalid_schema_version",
                  "$.schemaVersion");
    }
    const char* wrongSchemaTypes[] = { "true", "false", "\"2\"", "\"3\"", "null", "[2]", "{\"v\":2}", "2.0" };
    for (const char* token : wrongSchemaTypes) {
        ExpectBad(WithSchemaToken(token), "wrong schemaVersion type", "catalog_invalid_type", "$.schemaVersion");
    }
    {
        CatalogError e = ExpectBad(WithSchemaToken("3"), "schema detail", "catalog_invalid_schema_version",
                                   "$.schemaVersion");
        CHECK(e.detail == "unsupported schemaVersion");
    }

    // catalogVersion: ^[A-Za-z0-9][A-Za-z0-9._-]{0,31}$ (ASCII only, 1..32 chars).
    const std::string badVersions[] = {
        "", "-abc", "_abc", "a b", "abc\tdef", RepeatChar('x', 33), "a.b-c_0 ", " abc", "abc.def.ghi ",
        ".abc", "a/b", "a:b", "a+b", "a=b", "a@b", "abc\r", "abc\v", "abc\f", "a\\b", "a\"b", "caf\xC3\xA9",
    };
    for (const std::string& v : badVersions) {
        ExpectBad(WithVersion(v), "invalid catalogVersion", "catalog_invalid_version", "$.catalogVersion");
    }
    // Multi-byte UTF-8, NUL and newline values (JSON-escaped) still fail the rule.
    ExpectBad(WithVersion("\xE7\x89\x88\xE6\x9C\xAC"), "UTF-8 version value", "catalog_invalid_version",
              "$.catalogVersion");
    ExpectBad(WithVersion(std::string("a\0b", 3)), "NUL version value", "catalog_invalid_version",
              "$.catalogVersion");
    ExpectBad(WithVersion("abc\n"), "newline version value", "catalog_invalid_version", "$.catalogVersion");
    // Non-string catalogVersion values are type errors.
    const char* nonStringVersions[] = { "5", "-5", "2.5", "true", "false", "null", "[]", "{}", "[\"a\"]" };
    for (const char* token : nonStringVersions) {
        ExpectBad(WithVersionLiteral(token), "non-string catalogVersion", "catalog_invalid_type",
                  "$.catalogVersion");
    }
    const std::string maxLen = RepeatChar('a', 32);
    CHECK(ExpectOk(WithVersion(maxLen), "32-char catalogVersion").catalogVersion == maxLen);
    CHECK(ExpectOk(WithVersion("A"), "1-char catalogVersion").catalogVersion == "A");
    // Only the version label changed; identity (hash) follows the exact bytes.
    CatalogSnapshot vEsc = ExpectOk(WithVersionLiteral(R"("\u0041bc")"), "escaped A version");
    CHECK(vEsc.catalogVersion == "Abc");
}

// ---------------------------------------------------------------------------
// Primitive ids and collection-size limits
// ---------------------------------------------------------------------------
static std::string WithExtraPrimitives(const std::string& entries) {
    return Rep(Base(), "\"primitives\":{", "\"primitives\":{" + entries);
}
static std::string WithExtraTemplates(const std::string& entries) {
    return Rep(Base(), "\"templates\":{", "\"templates\":{" + entries);
}

static void TestPrimitiveIdsAndCounts() {
    const std::string badIds[] = {
        "Icon.lead", "icon", "icon.", ".icon", "icon.lead.extra", "icon..lead", "icon.LEAD", "_a.b", "1a.b",
        "a.b c", "a_b.c", "a.b_c", "-a.b", "a.-b", "a.b\n", "a.b\t", "a/b.c", "a.b/c",
        "a" + RepeatChar('b', 16) + ".c", // first segment 17 chars (> 16)
        "a." + RepeatChar('b', 17),       // second segment 17 chars (> 16)
        "\xE5\x9B\xBE\xE6\xA0\x87.a",     // non-ASCII first segment
        "a.\xE6\xA0\x87\xE5\xBC\x8F",
    };
    for (const std::string& id : badIds) {
        const std::string raw = WithExtraPrimitives(JsonQuote(id) + ":{\"kernel\":\"icon\"},");
        ExpectBad(raw, "invalid primitive id", "catalog_invalid_id", "$.primitives");
    }
    // Lone surrogate escape as a key decodes to bytes that cannot match the id rule.
    ExpectBad(R"({"schemaVersion":2,"catalogVersion":"v","primitives":{"\ud800":{"kernel":"icon"}},"templates":{}})",
              "surrogate primitive id", "catalog_invalid_id", "$.primitives");

    // Valid boundary ids: each segment is [a-z][a-z0-9-]{0,15}.
    {
        const std::string id16a = "a" + RepeatChar('b', 15);
        const std::string id16b = "c" + RepeatChar('d', 15);
        CHECK(id16a.size() == 16u && id16b.size() == 16u);
        const std::string entries = "\"a.b\":{\"kernel\":\"icon\"}," + JsonQuote(id16a + "." + id16b) +
            ":{\"kernel\":\"icon\"},\"my-icon.my-slider\":{\"kernel\":\"slider\"},";
        CatalogSnapshot s = ExpectOk(WithExtraPrimitives(entries), "valid boundary primitive ids");
        CHECK(s.primitives.size() == 7u);
        CHECK(s.FindPrimitive("a.b") != nullptr);
        CHECK(s.FindPrimitive(id16a + "." + id16b) != nullptr);
        const CatalogPrimitive* mine = s.FindPrimitive("my-icon.my-slider");
        CHECK(mine != nullptr);
        if (mine) {
            CHECK(mine->kernel == CatalogKernel::Slider);
            CHECK(mine->HasLength());
            CHECK(mine->length.defaultValueFill && mine->length.minDip == 96 && mine->length.maxDip == 480 &&
                  mine->length.allowFixed);
        }
    }

    // primitives must be an object.
    const char* nonObjectPrims[] = { "[]", "\"x\"", "5", "null", "true", "false", "[{}]" };
    for (const char* token : nonObjectPrims) {
        ExpectBad(RootDoc(token, kTemplatesValue), "non-object primitives", "catalog_invalid_type", "$.primitives");
    }

    // Count limits: 128 accepted, 129 rejected (before any template resolution).
    {
        std::string extras;
        for (int i = 0; i < 124; ++i) extras += "\"p" + std::to_string(i) + ".k" + std::to_string(i) + "\":{\"kernel\":\"icon\"},";
        const std::string raw128 = WithExtraPrimitives(extras);
        CatalogSnapshot s = ExpectOk(raw128, "128 primitives accepted");
        CHECK(s.primitives.size() == 128u);
        CHECK(s.FindPrimitive("p0.k0") != nullptr && s.FindPrimitive("p123.k123") != nullptr);
        CHECK(s.FindPrimitive("icon.lead") != nullptr && s.FindPrimitive("slider.main") != nullptr);
        // Normalized output is sorted byte-wise regardless of declaration order.
        bool sorted = true;
        for (size_t i = 1; i < s.primitives.size(); ++i) {
            if (!(s.primitives[i - 1].id < s.primitives[i].id)) sorted = false;
        }
        CHECK(sorted);
        CHECK(s.primitives.front().id == "button.icon");
        CHECK(s.primitives.back().id == "text.detail");

        const std::string raw129 = WithExtraPrimitives(extras + "\"p124.k124\":{\"kernel\":\"icon\"},");
        ExpectBad(raw129, "129 primitives rejected", "catalog_limit_exceeded", "$.primitives");
    }
    // 128 primitives + a flex allowed list naming all 128 is accepted.
    {
        std::string extras;
        std::vector<std::string> ids = { "icon.lead", "slider.main", "text.detail", "button.icon" };
        for (int i = 0; i < 124; ++i) {
            const std::string id = "p" + std::to_string(i) + ".k" + std::to_string(i);
            ids.push_back(id);
            extras += "\"" + id + "\":{\"kernel\":\"icon\"},";
        }
        std::string allowed = "[";
        for (size_t i = 0; i < ids.size(); ++i) {
            if (i != 0u) allowed += ",";
            allowed += "\"" + ids[i] + "\"";
        }
        allowed += "]";
        const std::string raw = AllowedIn(WithExtraPrimitives(extras), allowed);
        CatalogSnapshot s = ExpectOk(raw, "128 allowed entries accepted");
        CHECK(s.primitives.size() == 128u);
        const CatalogTemplate* flexLeft = s.FindTemplate("flex-left");
        CHECK(flexLeft != nullptr);
        if (flexLeft != nullptr) {
            CHECK(flexLeft->allowed.size() == 128u);
            CHECK(flexLeft->allowed == ids);
        }
    }
}

// ---------------------------------------------------------------------------
// Primitive kernels and slider length presets
// ---------------------------------------------------------------------------
static void TestPrimitiveKernelsAndLengths() {
    // ---- kernel field -------------------------------------------------------
    ExpectBad(WithIcon(R"({"kernel":"toggle"})"), "unknown kernel toggle", "catalog_unknown_kernel",
              "$.primitives['icon.lead'].kernel");
    const char* unknownKernels[] = { "Icon", "ICON", "slider.split", "button", "text", "slider ", " icon", "icon\n" };
    for (const char* k : unknownKernels) {
        ExpectBad(WithIcon(std::string("{\"kernel\":") + JsonQuote(k) + "}"), "unknown kernel name",
                  "catalog_unknown_kernel", "$.primitives['icon.lead'].kernel");
    }
    {
        CatalogError e = ExpectBad(WithIcon(R"({"kernel":"evil-kernel-xyz"})"), "kernel detail is fixed text",
                                   "catalog_unknown_kernel", "$.primitives['icon.lead'].kernel");
        CHECK(e.detail.find("evil-kernel-xyz") == std::string::npos);
        CHECK(e.detail == "kernel is not in the compiled capability table");
    }
    ExpectBad(WithTextDetail(R"({"kernel":"button"})"), "unknown kernel on text", "catalog_unknown_kernel",
              "$.primitives['text.detail'].kernel");
    ExpectBad(WithButtonIcon(R"({"kernel":"slider.split"})"), "unknown kernel on button", "catalog_unknown_kernel",
              "$.primitives['button.icon'].kernel");
    ExpectBad(WithIcon(R"({"kernel":7})"), "kernel number", "catalog_invalid_type",
              "$.primitives['icon.lead'].kernel");
    const char* nonStringKernels[] = { "true", "false", "null", "[]", "[\"icon\"]", "{}", "{\"name\":\"icon\"}" };
    for (const char* token : nonStringKernels) {
        ExpectBad(WithIcon(std::string("{\"kernel\":") + token + "}"), "non-string kernel", "catalog_invalid_type",
                  "$.primitives['icon.lead'].kernel");
    }
    ExpectBad(WithIcon("{}"), "missing kernel", "catalog_missing_field", "$.primitives['icon.lead'].kernel");
    ExpectBad(WithIcon(std::string("{\"length\":") + kSliderLength + "}"), "missing kernel with length",
              "catalog_missing_field", "$.primitives['icon.lead'].kernel");

    // ---- closed primitive descriptor ---------------------------------------
    ExpectBad(WithIcon(R"({"kernel":"icon","props":{"glyph":"x"}})"), "primitive props unknown",
              "catalog_unknown_field", "$.primitives['icon.lead'].props");
    ExpectBad(WithIcon(R"({"kernel":"icon","style":{}})"), "primitive style unknown", "catalog_unknown_field",
              "$.primitives['icon.lead'].style");
    ExpectBad(WithIcon(R"({"kernel":"icon","events":["click"]})"), "primitive events unknown",
              "catalog_unknown_field", "$.primitives['icon.lead'].events");
    ExpectBad(WithIcon(R"({"kernel":"icon","xaml":"<a/>"})"), "primitive xaml unknown", "catalog_unknown_field",
              "$.primitives['icon.lead'].xaml");
    ExpectBad(WithSliderMain(R"({"kernel":"slider","range":{}})"), "slider primitive unknown field",
              "catalog_unknown_field", "$.primitives['slider.main'].range");
    ExpectBad(WithSliderMain(std::string(R"({"kernel":"slider","style":{},"length":)") + kSliderLength + "}"),
              "slider primitive style unknown", "catalog_unknown_field", "$.primitives['slider.main'].style");

    // Primitive descriptors must be objects.
    const char* nonObjectDescs[] = { "\"text.detail\"", "\"icon\"", "[]", "[{}]", "5", "null", "true", "false" };
    for (const char* token : nonObjectDescs) {
        ExpectBad(WithIcon(token), "primitive descriptor not object", "catalog_invalid_type",
                  "$.primitives['icon.lead']");
    }
    ExpectBad(WithTextDetail("\"text.detail\""), "text descriptor string", "catalog_invalid_type",
              "$.primitives['text.detail']");
    ExpectBad(WithButtonIcon("[]"), "button descriptor array", "catalog_invalid_type",
              "$.primitives['button.icon']");

    // ---- length is only allowed on slider-kernel primitives -----------------
    ExpectBad(WithIcon(std::string(R"({"kernel":"icon","length":)") + kSliderLength + "}"),
              "icon with length block", "catalog_invalid_length", "$.primitives['icon.lead'].length");
    ExpectBad(WithIcon(R"({"kernel":"icon","length":"fill"})"), "icon with length string", "catalog_invalid_length",
              "$.primitives['icon.lead'].length");
    ExpectBad(WithIcon(R"({"kernel":"icon","length":96})"), "icon with length int", "catalog_invalid_length",
              "$.primitives['icon.lead'].length");
    ExpectBad(WithIcon(R"({"kernel":"icon","length":null})"), "icon with length null", "catalog_invalid_length",
              "$.primitives['icon.lead'].length");
    ExpectBad(WithTextDetail(std::string(R"({"kernel":"text.detail","length":)") + kSliderLength + "}"),
              "text with length block", "catalog_invalid_length", "$.primitives['text.detail'].length");
    ExpectBad(WithTextDetail(R"({"kernel":"text.detail","length":"fill"})"), "text with length string",
              "catalog_invalid_length", "$.primitives['text.detail'].length");
    ExpectBad(WithButtonIcon(std::string(R"({"kernel":"button.icon","length":)") + kSliderLength + "}"),
              "button with length block", "catalog_invalid_length", "$.primitives['button.icon'].length");
    ExpectBad(WithButtonIcon(R"({"kernel":"button.icon","length":"fill"})"), "button with length string",
              "catalog_invalid_length", "$.primitives['button.icon'].length");

    // ---- slider length object: shape and types ------------------------------
    const std::string lengthPath = "$.primitives['slider.main'].length";
    const char* nonObjectLengths[] = { "[]", "\"fill\"", "120", "null", "true", "false" };
    for (const char* token : nonObjectLengths) {
        ExpectBad(WithSliderLengthToken(token), "slider length not object", "catalog_invalid_type",
                  lengthPath.c_str());
    }
    ExpectBad(WithSliderLengthToken(R"({"default":"fill","min":96,"max":480,"allowFixed":true,"extra":1})"),
              "length extra field", "catalog_unknown_field", (lengthPath + ".extra").c_str());
    ExpectBad(WithSliderLengthToken(R"({"default":"fill","min":96,"max":480,"allowFixed":true,"style":{}})"),
              "length style field", "catalog_unknown_field", (lengthPath + ".style").c_str());
    const char* missingLengthFields[] = {
        R"({"min":96,"max":480,"allowFixed":true})",        // default
        R"({"default":"fill","max":480,"allowFixed":true})", // min
        R"({"default":"fill","min":96,"allowFixed":true})",  // max
        R"({"default":"fill","min":96,"max":480})",          // allowFixed
        R"({})",                                              // default first
    };
    const char* missingLengthNames[] = { "default", "min", "max", "allowFixed", "default" };
    for (size_t i = 0; i < 5u; ++i) {
        ExpectBad(WithSliderLengthToken(missingLengthFields[i]), "length missing field", "catalog_missing_field",
                  (lengthPath + "." + missingLengthNames[i]).c_str());
    }
    // default: "fill" or integer DIP.
    const char* badDefaultStrings[] = { "\"auto\"", "\"FILL\"", "\"Fill\"", "\"\"", "\"120\"" };
    for (const char* token : badDefaultStrings) {
        const std::string raw = WithSliderLengthToken(
            std::string(R"({"default":)") + token + R"(,"min":96,"max":480,"allowFixed":true})");
        ExpectBad(raw, "length default bad string", "catalog_invalid_length",
                  (lengthPath + ".default").c_str());
    }
    const char* badDefaultTypes[] = { "true", "false", "120.0", "120.5", "1.2e2", "[]", "{}", "null" };
    for (const char* token : badDefaultTypes) {
        const std::string raw = WithSliderLengthToken(
            std::string(R"({"default":)") + token + R"(,"min":96,"max":480,"allowFixed":true})");
        ExpectBad(raw, "length default wrong type", "catalog_invalid_type",
                  (lengthPath + ".default").c_str());
    }
    const char* outOfRangeDefaults[] = { "500", "481", "50", "95", "-10", "1000000000000000000000000" };
    for (const char* token : outOfRangeDefaults) {
        const std::string raw = WithSliderLengthToken(
            std::string(R"({"default":)") + token + R"(,"min":96,"max":480,"allowFixed":true})");
        ExpectBad(raw, "length default outside range", "catalog_invalid_length",
                  (lengthPath + ".default").c_str());
    }
    // Integer default with allowFixed false / non-boolean allowFixed.
    ExpectBad(WithSliderLengthToken(R"({"default":120,"min":96,"max":480,"allowFixed":false})"),
              "integer default without allowFixed", "catalog_invalid_length", (lengthPath + ".default").c_str());
    ExpectBad(WithSliderLengthToken(R"({"default":120,"min":96,"max":480,"allowFixed":1})"),
              "non-boolean allowFixed", "catalog_invalid_type", (lengthPath + ".allowFixed").c_str());
    ExpectBad(WithSliderLengthToken(R"({"default":1000000000000000000000000,"min":96,"max":480,"allowFixed":false})"),
              "huge integer default without allowFixed", "catalog_invalid_length", (lengthPath + ".default").c_str());
    ExpectBad(WithSliderLengthToken(R"({"default":1000000000000000000000000,"min":96,"max":480,"allowFixed":true})"),
              "huge integer default with allowFixed", "catalog_invalid_length", (lengthPath + ".default").c_str());
    // min / max types.
    const char* badMinTokens[] = { "\"96\"", "true", "null", "96.0", "9.6e1", "[]", "{}" };
    for (const char* token : badMinTokens) {
        const std::string raw = WithSliderLengthToken(
            std::string(R"({"default":"fill","min":)") + token + R"(,"max":480,"allowFixed":true})");
        ExpectBad(raw, "length min wrong type", "catalog_invalid_type", (lengthPath + ".min").c_str());
    }
    const char* badMaxTokens[] = { "\"480\"", "true", "null", "480.0", "4.8e2", "[]", "{}" };
    for (const char* token : badMaxTokens) {
        const std::string raw = WithSliderLengthToken(
            std::string(R"({"default":"fill","min":96,"max":)") + token + R"(,"allowFixed":true})");
        ExpectBad(raw, "length max wrong type", "catalog_invalid_type", (lengthPath + ".max").c_str());
    }
    const char* badAllowFixedTokens[] = { "1", "0", "\"true\"", "null", "[]", "{}" };
    for (const char* token : badAllowFixedTokens) {
        const std::string raw = WithSliderLengthToken(
            std::string(R"({"default":"fill","min":96,"max":480,"allowFixed":)") + token + "}");
        ExpectBad(raw, "length allowFixed wrong type", "catalog_invalid_type", (lengthPath + ".allowFixed").c_str());
    }
    // Range semantics: 96 <= min <= max <= 480 (failures are at the length object).
    const char* badRanges[] = {
        R"({"default":"fill","min":95,"max":480,"allowFixed":true})",
        R"({"default":"fill","min":96,"max":481,"allowFixed":true})",
        R"({"default":"fill","min":200,"max":100,"allowFixed":true})",
        R"({"default":"fill","min":480,"max":96,"allowFixed":true})",
        R"({"default":"fill","min":96,"max":95,"allowFixed":true})",
        R"({"default":"fill","min":481,"max":481,"allowFixed":true})",
        R"({"default":"fill","min":95,"max":95,"allowFixed":true})",
        R"({"default":"fill","min":-10,"max":480,"allowFixed":true})",
        R"({"default":"fill","min":96,"max":-1,"allowFixed":true})",
        R"({"default":"fill","min":1000000000000000000000000,"max":480,"allowFixed":true})",
        R"({"default":"fill","min":96,"max":1000000000000000000000000,"allowFixed":true})",
        R"({"default":"fill","min":-1000000000000000000000000,"max":480,"allowFixed":true})",
        R"({"default":"fill","min":9223372036854775808,"max":9223372036854775808,"allowFixed":true})",
    };
    for (const char* token : badRanges) {
        ExpectBad(WithSliderLengthToken(token), "bad slider length range", "catalog_invalid_length",
                  lengthPath.c_str());
    }
    // Valid boundaries of the range/default combination.
    struct GoodLen {
        const char* token;
        bool fill;
        int dip;
        int mn;
        int mx;
        bool allowFixed;
    };
    const GoodLen goodLens[] = {
        { R"({"default":96,"min":96,"max":480,"allowFixed":true})", false, 96, 96, 480, true },
        { R"({"default":480,"min":96,"max":480,"allowFixed":true})", false, 480, 96, 480, true },
        { R"({"default":"fill","min":96,"max":480,"allowFixed":true})", true, 0, 96, 480, true },
        { R"({"default":"fill","min":96,"max":480,"allowFixed":false})", true, 0, 96, 480, false },
        { R"({"default":"fill","min":96,"max":96,"allowFixed":true})", true, 0, 96, 96, true },
        { R"({"default":"fill","min":480,"max":480,"allowFixed":true})", true, 0, 480, 480, true },
        { R"({"default":"fill","min":97,"max":479,"allowFixed":false})", true, 0, 97, 479, false },
        { R"({"default":150,"min":100,"max":200,"allowFixed":true})", false, 150, 100, 200, true },
    };
    for (const GoodLen& g : goodLens) {
        CatalogSnapshot s = ExpectOk(WithSliderLengthToken(g.token), "valid slider length");
        const CatalogPrimitive* p = s.FindPrimitive("slider.main");
        CHECK(p != nullptr);
        if (!p) continue;
        CHECK(p->length.defaultValueFill == g.fill && p->length.defaultDip == g.dip);
        CHECK(p->length.minDip == g.mn && p->length.maxDip == g.mx && p->length.allowFixed == g.allowFixed);
        // The template slot in Base pins "fill" and is unaffected by the primitive's integer default.
        const CatalogTemplate* t = s.FindTemplate("inline-slider");
        CHECK(t != nullptr && t->slots.size() == 3u);
        if (t && t->slots.size() == 3u) CHECK(t->slots[1].lengthFill && t->slots[1].lengthDip == 0);
    }
}

// ---------------------------------------------------------------------------
// Template ids, kinds and collection-size limits
// ---------------------------------------------------------------------------
static void TestTemplateIdsKindsAndCounts() {
    // templates must be an object.
    const char* nonObjectTemplates[] = { "[]", "\"x\"", "5", "null", "true", "false", "[{}]" };
    for (const char* token : nonObjectTemplates) {
        ExpectBad(RootDoc(kPrimitivesValue, token), "non-object templates", "catalog_invalid_type", "$.templates");
    }

    // Template id: ^[a-z][a-z0-9-]{0,31}$.
    const std::string badTemplateIds[] = {
        "Flex-left", "flex_left", "flex.left", "1flex", "-flex", "_flex", "a b", "xy_",
        RepeatChar('f', 33), "", "flex\t", "flex\n", "FLEX", "\xE6\xA8\xA1\xE6\x9D\xBF",
    };
    for (const std::string& id : badTemplateIds) {
        const std::string raw = RootDoc(kPrimitivesValue, "{" + JsonQuote(id) + ":" + kFlexValue + "}");
        ExpectBad(raw, "invalid template id", "catalog_invalid_id", "$.templates");
    }

    // Valid id boundaries: 1 char and 32 chars, digits/hyphens allowed after first.
    {
        const std::string id32 = "a" + RepeatChar('b', 31);
        CHECK(id32.size() == 32u);
        const std::string tpls = "{\"a\":" + std::string(kFlexValue) + "," + JsonQuote(id32) + ":" + kFlexValue + "}";
        CatalogSnapshot s = ExpectOk(RootDoc(kPrimitivesValue, tpls), "valid boundary template ids");
        CHECK(s.templates.size() == 2u);
        CHECK(s.FindTemplate("a") != nullptr);
        CHECK(s.FindTemplate(id32) != nullptr);
        if (s.templates.size() == 2u) {
            CHECK(s.templates[0].id == "a" && s.templates[0].kind == CatalogTemplateKind::Flex);
            CHECK(s.templates[1].id == id32 && s.templates[1].kind == CatalogTemplateKind::Flex);
        }
        // A simple template id appears as a dotted path segment.
        ExpectBad(RootDoc(kPrimitivesValue, R"({"x":{"kind":"grid"}})"), "simple template id path",
                  "catalog_invalid_kind", "$.templates.x.kind");
        ExpectBad(RootDoc(kPrimitivesValue, R"({"x":{"row":[]}})"), "simple template id missing kind",
                  "catalog_missing_field", "$.templates.x.kind");
        // A template with a simple id is otherwise parsed normally.
        CatalogSnapshot sx = ExpectOk(RootDoc(kPrimitivesValue, std::string("{\"x\":") + kFixedValue + "}"),
                                      "simple id fixed template");
        CHECK(sx.FindTemplate("x") != nullptr);
        if (const CatalogTemplate* tx = sx.FindTemplate("x")) {
            CHECK(tx->kind == CatalogTemplateKind::Fixed && tx->slots.size() == 3u);
        }
    }

    // Template descriptors must be objects.
    ExpectBad(Rep(Base(), "\"templates\":{", "\"templates\":{\"x\":[],"), "template x array", "catalog_invalid_type",
              "$.templates.x");
    ExpectBad(Rep(Base(), "\"templates\":{", "\"templates\":{\"x\":null,"), "template x null",
              "catalog_invalid_type", "$.templates.x");
    ExpectBad(Rep(Base(), "\"templates\":{", "\"templates\":{\"extra-0\":5,"), "template with hyphen number",
              "catalog_invalid_type", "$.templates['extra-0']");
    ExpectBad(WithFlexValue("[]"), "flex template array", "catalog_invalid_type", "$.templates['flex-left']");
    ExpectBad(WithFlexValue("\"flex\""), "flex template string", "catalog_invalid_type",
              "$.templates['flex-left']");
    ExpectBad(Rep(Base(), kFlexEntryToken, "\"flex-left\":[]"), "flex template non-object", "catalog_invalid_type",
              "$.templates['flex-left']");

    // kind is required and must be exactly "fixed" or "flex".
    ExpectBad(WithFlexValue(R"({"allowed":[],"limits":{}})"), "flex missing kind", "catalog_missing_field",
              "$.templates['flex-left'].kind");
    ExpectBad(WithFixedValue(R"({"row":[]})"), "fixed missing kind", "catalog_missing_field",
              "$.templates['inline-slider'].kind");
    const char* nonStringKinds[] = { "5", "true", "false", "null", "[]", "{}" };
    for (const char* token : nonStringKinds) {
        ExpectBad(WithFlexValue(std::string("{\"kind\":") + token + "}"), "flex non-string kind",
                  "catalog_invalid_type", "$.templates['flex-left'].kind");
        ExpectBad(WithFixedValue(std::string("{\"kind\":") + token + "}"), "fixed non-string kind",
                  "catalog_invalid_type", "$.templates['inline-slider'].kind");
    }
    const char* badKinds[] = { "grid", "Fixed", "FLEX", "flex-left", "fixed ", " flex", "flex\n", "template", "row" };
    for (const char* k : badKinds) {
        ExpectBad(WithFlexValue(std::string("{\"kind\":") + JsonQuote(k) + "}"), "flex invalid kind",
                  "catalog_invalid_kind", "$.templates['flex-left'].kind");
        ExpectBad(WithFixedValue(std::string("{\"kind\":") + JsonQuote(k) + "}"), "fixed invalid kind",
                  "catalog_invalid_kind", "$.templates['inline-slider'].kind");
    }

    // Templates are closed objects: style/behaviour/nesting fields are rejected.
    ExpectBad(Rep(Base(), "\"kind\":\"flex\",\"allowed\"", "\"kind\":\"flex\",\"style\":{},\"allowed\""),
              "flex style unknown", "catalog_unknown_field", "$.templates['flex-left'].style");
    ExpectBad(Rep(Base(), "\"kind\":\"flex\",\"allowed\"", "\"kind\":\"flex\",\"row\":[],\"allowed\""),
              "flex row unknown", "catalog_unknown_field", "$.templates['flex-left'].row");
    ExpectBad(Rep(Base(), "\"kind\":\"flex\",\"allowed\"", "\"kind\":\"flex\",\"title\":\"x\",\"allowed\""),
              "flex title unknown", "catalog_unknown_field", "$.templates['flex-left'].title");
    ExpectBad(Rep(Base(), "\"kind\":\"flex\",\"allowed\"", "\"kind\":\"flex\",\"children\":[],\"allowed\""),
              "flex children unknown", "catalog_unknown_field", "$.templates['flex-left'].children");
    ExpectBad(WithFixedValue(std::string(R"({"kind":"fixed","style":{},"row":[)") + kSlotLead + "," + kSlotMain + "," +
                            kSlotDetail + "]}"),
              "fixed style unknown", "catalog_unknown_field", "$.templates['inline-slider'].style");
    ExpectBad(WithFixedValue(std::string(R"({"kind":"fixed","allowed":[],"row":[)") + kSlotLead + "," + kSlotMain + "," +
                            kSlotDetail + "]}"),
              "fixed allowed unknown", "catalog_unknown_field", "$.templates['inline-slider'].allowed");
    ExpectBad(WithFixedValue(std::string(R"({"kind":"fixed","wrap":true,"row":[)") + kSlotLead + "," + kSlotMain + "," +
                            kSlotDetail + "]}"),
              "fixed wrap unknown", "catalog_unknown_field", "$.templates['inline-slider'].wrap");

    // Count limit: 64 templates accepted (3 base + 61 copies), 65 rejected.
    {
        std::string extras;
        for (int i = 0; i < 61; ++i) extras += "\"extra-" + std::to_string(i) + "\":" + kFlexValue + ",";
        CatalogSnapshot s = ExpectOk(WithExtraTemplates(extras), "64 templates accepted");
        CHECK(s.templates.size() == 64u);
        CHECK(s.FindTemplate("extra-0") != nullptr && s.FindTemplate("extra-60") != nullptr);
        CHECK(s.FindTemplate("extra-61") == nullptr);
        bool sorted = true;
        for (size_t i = 1; i < s.templates.size(); ++i) {
            if (!(s.templates[i - 1].id < s.templates[i].id)) sorted = false;
        }
        CHECK(sorted);
        ExpectBad(WithExtraTemplates(extras + "\"extra-61\":" + kFlexValue + ","), "65 templates rejected",
                  "catalog_limit_exceeded", "$.templates");
    }
}

// ---------------------------------------------------------------------------
// Fixed templates
// ---------------------------------------------------------------------------
static void TestFixedTemplateValidation() {
    const std::string rowPath = "$.templates['inline-slider'].row";
    auto slotPath = [](const char* suffix) { return std::string("$.templates['inline-slider'].row") + suffix; };
    auto fixedRow = [](const std::string& rowJson) { return Fixed(rowJson); };
    auto fixedSlots = [](const std::string& s0, const std::string& s1, const std::string& s2) {
        return Fixed("[" + s0 + "," + s1 + "," + s2 + "]");
    };

    // ---- valid shapes -------------------------------------------------------
    {
        CatalogSnapshot s = ExpectOk(fixedSlots(kSlotLead, kSlotMain, kSlotDetail), "base fixed template rebuilt");
        CHECK(s.FindTemplate("inline-slider") != nullptr);
    }
    {
        // A single-slot row is the minimum.
        CatalogSnapshot s = ExpectOk(fixedRow(R"([{"slot":"only","primitive":"icon.lead","required":true}])"),
                                     "single-slot fixed row");
        const CatalogTemplate* t = s.FindTemplate("inline-slider");
        CHECK(t != nullptr);
        if (t) {
            CHECK(t->kind == CatalogTemplateKind::Fixed && t->slots.size() == 1u);
            if (t->slots.size() == 1u) {
                CHECK(t->slots[0].slot == "only" && t->slots[0].primitive == "icon.lead");
                CHECK(t->slots[0].kernel == CatalogKernel::Icon && t->slots[0].required);
                CHECK(t->slots[0].lengthFill && t->slots[0].lengthDip == 0);
            }
        }
    }
    {
        // Four slots is the maximum; all four kernels fit in one flat row.
        const std::string buttonSlot = R"({"slot":"boost","primitive":"button.icon","required":false})";
        const std::string mainNoLength = R"({"slot":"main","primitive":"slider.main","required":true})";
        CatalogSnapshot s = ExpectOk(fixedRow("[" + std::string(kSlotLead) + "," + mainNoLength + "," + kSlotDetail +
                                              "," + buttonSlot + "]"),
                                     "four-slot fixed row");
        const CatalogTemplate* t = s.FindTemplate("inline-slider");
        CHECK(t != nullptr);
        if (t) {
            CHECK(t->slots.size() == 4u);
            if (t->slots.size() == 4u) {
                CHECK(t->slots[0].slot == "lead" && t->slots[0].kernel == CatalogKernel::Icon);
                CHECK(t->slots[1].slot == "main" && t->slots[1].kernel == CatalogKernel::Slider);
                CHECK(t->slots[1].lengthFill && t->slots[1].lengthDip == 0); // primitive default "fill"
                CHECK(t->slots[2].slot == "detail" && t->slots[2].kernel == CatalogKernel::TextDetail);
                CHECK(t->slots[3].slot == "boost" && t->slots[3].primitive == "button.icon");
                CHECK(t->slots[3].kernel == CatalogKernel::ButtonIcon && !t->slots[3].required);
                CHECK(t->slots[3].lengthFill && t->slots[3].lengthDip == 0);
            }
        }
    }
    {
        // Slot names: up to 16 chars, lowercase alnum/hyphen; declared order preserved.
        const std::string name16 = "a" + RepeatChar('b', 15);
        CHECK(name16.size() == 16u);
        const std::string second = R"({"slot":"a1-b","primitive":"button.icon","required":true})";
        CatalogSnapshot s = ExpectOk(
            fixedRow("[{\"slot\":\"" + name16 + "\",\"primitive\":\"icon.lead\",\"required\":false}," + second + "]"),
            "valid slot names");
        const CatalogTemplate* t = s.FindTemplate("inline-slider");
        CHECK(t != nullptr);
        if (t && t->slots.size() == 2u) {
            CHECK(t->slots[0].slot == name16 && t->slots[0].kernel == CatalogKernel::Icon);
            CHECK(!t->slots[0].required && t->slots[0].lengthFill && t->slots[0].lengthDip == 0);
            CHECK(t->slots[1].slot == "a1-b" && t->slots[1].kernel == CatalogKernel::ButtonIcon);
            CHECK(t->slots[1].required && t->slots[1].lengthFill && t->slots[1].lengthDip == 0);
        } else {
            CHECK(false);
        }
    }
    {
        // Slot names are preserved exactly as declared (not sorted) even if template ids are.
        CatalogSnapshot s = ExpectOk(fixedRow("[" + std::string(kSlotDetail) + "," + kSlotLead + "]"),
                                     "slot order preserved");
        const CatalogTemplate* t = s.FindTemplate("inline-slider");
        CHECK(t != nullptr);
        if (t && t->slots.size() == 2u) {
            CHECK(t->slots[0].slot == "detail" && t->slots[1].slot == "lead");
        } else {
            CHECK(false);
        }
    }

    // ---- row shape and limits ----------------------------------------------
    ExpectBad(WithFixedValue(R"({"kind":"fixed"})"), "fixed missing row", "catalog_missing_field", rowPath.c_str());
    const char* badRows[] = { "\"nope\"", R"("nope")", "{}", "5", "null", "true", "false" };
    for (const char* token : badRows) {
        ExpectBad(WithFixedValue(std::string("{\"kind\":\"fixed\",\"frame\":{\"mode\":\"row\",\"heightDip\":42},\"row\":") + token + "}"),
                  "row not array",
                  "catalog_invalid_type", rowPath.c_str());
    }
    ExpectBad(fixedRow("[]"), "empty fixed row", "catalog_invalid_limits", rowPath.c_str());
    {
        std::string five;
        for (int i = 0; i < 5; ++i) {
            if (i) five += ",";
            five += "{\"slot\":\"s" + std::to_string(i) + "\",\"primitive\":\"icon.lead\",\"required\":false}";
        }
        ExpectBad(fixedRow("[" + five + "]"), "five-slot row", "catalog_limit_exceeded", rowPath.c_str());
    }
    // Slots must be objects.
    ExpectBad(fixedRow("[\"x\"]"), "slot string", "catalog_invalid_type", slotPath("[0]").c_str());
    ExpectBad(fixedRow("[" + std::string(kSlotLead) + "," + kSlotMain + "," + kSlotDetail + ",\"x\"]"),
              "fourth slot string", "catalog_invalid_type", slotPath("[3]").c_str());
    ExpectBad(fixedRow("[[]]"), "slot array", "catalog_invalid_type", slotPath("[0]").c_str());
    ExpectBad(fixedRow("[null]"), "slot null", "catalog_invalid_type", slotPath("[0]").c_str());
    ExpectBad(fixedRow("[5]"), "slot number", "catalog_invalid_type", slotPath("[0]").c_str());

    // ---- slot is a closed object -------------------------------------------
    ExpectBad(fixedSlots(R"({"slot":"lead","primitive":"icon.lead","required":false,"width":100})", kSlotMain,
                         kSlotDetail),
              "slot width unknown", "catalog_unknown_field", slotPath("[0].width").c_str());
    ExpectBad(fixedSlots(R"({"slot":"lead","primitive":"icon.lead","required":false,"style":{}})", kSlotMain,
                         kSlotDetail),
              "slot style unknown", "catalog_unknown_field", slotPath("[0].style").c_str());
    ExpectBad(fixedSlots(R"({"slot":"lead","primitive":"icon.lead","required":false,"template":"flex-left"})",
                         kSlotMain, kSlotDetail),
              "slot template ref unknown", "catalog_unknown_field", slotPath("[0].template").c_str());
    ExpectBad(fixedSlots(R"({"slot":"lead","primitive":"icon.lead","required":false,"events":[]})", kSlotMain,
                         kSlotDetail),
              "slot events unknown", "catalog_unknown_field", slotPath("[0].events").c_str());
    ExpectBad(fixedSlots(R"({"slot":"lead","primitive":"icon.lead","required":false,"xaml":"<a/>"})", kSlotMain,
                         kSlotDetail),
              "slot xaml unknown", "catalog_unknown_field", slotPath("[0].xaml").c_str());

    // Required slot members, checked in order slot -> primitive -> required.
    ExpectBad(fixedSlots(R"({"primitive":"icon.lead","required":false})", kSlotMain, kSlotDetail),
              "slot missing slot name", "catalog_missing_field", slotPath("[0].slot").c_str());
    ExpectBad(fixedSlots(R"({"slot":"lead","required":false})", kSlotMain, kSlotDetail),
              "slot missing primitive", "catalog_missing_field", slotPath("[0].primitive").c_str());
    ExpectBad(fixedSlots(R"({"slot":"lead","primitive":"icon.lead"})", kSlotMain, kSlotDetail),
              "slot missing required", "catalog_missing_field", slotPath("[0].required").c_str());
    ExpectBad(fixedSlots("{}", kSlotMain, kSlotDetail), "empty slot object", "catalog_missing_field",
              slotPath("[0].slot").c_str());
    ExpectBad(fixedRow("[" + std::string(kSlotLead) + ",{\"slot\":\"main\",\"primitive\":\"slider.main\",\"length\":\"fill\"}]"),
              "second slot missing required", "catalog_missing_field", slotPath("[1].required").c_str());

    // Member types.
    const char* nonStringSlotNames[] = { "7", "true", "null", "[]", "{}" };
    for (const char* token : nonStringSlotNames) {
        ExpectBad(fixedSlots(std::string("{\"slot\":") + token + ",\"primitive\":\"icon.lead\",\"required\":false}",
                             kSlotMain, kSlotDetail),
                  "slot name wrong type", "catalog_invalid_type", slotPath("[0].slot").c_str());
    }
    const char* nonStringPrimRefs[] = { "7", "true", "null", "[]", "{}", "false" };
    for (const char* token : nonStringPrimRefs) {
        ExpectBad(fixedSlots(std::string(R"({"slot":"lead","primitive":)") + token + ",\"required\":false}",
                             kSlotMain, kSlotDetail),
                  "slot primitive wrong type", "catalog_invalid_type", slotPath("[0].primitive").c_str());
    }
    const char* nonBoolRequired[] = { "\"yes\"", "\"true\"", "\"false\"", "1", "0", "null", "[]", "{}" };
    for (const char* token : nonBoolRequired) {
        ExpectBad(fixedSlots(std::string(R"({"slot":"lead","primitive":"icon.lead","required":)") + token + "}",
                             kSlotMain, kSlotDetail),
                  "slot required wrong type", "catalog_invalid_type", slotPath("[0].required").c_str());
    }

    // Slot name rule: ^[a-z][a-z0-9-]{0,15}$.
    const std::string badSlotNames[] = {
        "Lead", "LEAD", "a_b", "a b", "", "-a", "1a", "a.", "a/b", "a.b", RepeatChar('a', 17), "a\n", "a\t",
        "\xE5\x90\x8D\xE5\x89\x8D", "main ", " main", "a:b", "a+b",
    };
    for (const std::string& name : badSlotNames) {
        const std::string slot = std::string("{\"slot\":") + JsonQuote(name) + R"(,"primitive":"icon.lead","required":false})";
        ExpectBad(fixedSlots(slot, kSlotMain, kSlotDetail), "invalid slot name", "catalog_invalid_id",
                  slotPath("[0].slot").c_str());
    }

    // Unique slot names within one row.
    ExpectBad(fixedSlots(kSlotLead, Rep(kSlotMain, "\"slot\":\"main\"", "\"slot\":\"lead\""), kSlotDetail),
              "duplicate slot lead", "catalog_duplicate_entry", slotPath("[1].slot").c_str());
    ExpectBad(fixedSlots(kSlotLead, kSlotMain, Rep(kSlotDetail, "\"slot\":\"detail\"", "\"slot\":\"lead\"")),
              "duplicate slot via third", "catalog_duplicate_entry", slotPath("[2].slot").c_str());
    ExpectBad(fixedSlots(kSlotLead, kSlotMain, Rep(kSlotDetail, "\"slot\":\"detail\"", "\"slot\":\"main\"")),
              "duplicate slot main", "catalog_duplicate_entry", slotPath("[2].slot").c_str());

    // Primitive references must name declared primitives, never templates or ghosts.
    ExpectBad(fixedSlots(Rep(kSlotLead, "\"primitive\":\"icon.lead\"", "\"primitive\":\"ghost.preset\""),
                         kSlotMain, kSlotDetail),
              "unknown primitive ghost", "catalog_unknown_primitive", slotPath("[0].primitive").c_str());
    ExpectBad(fixedSlots(Rep(kSlotLead, "\"primitive\":\"icon.lead\"", "\"primitive\":\"Bad\""),
                         kSlotMain, kSlotDetail),
              "unknown primitive invalid id", "catalog_unknown_primitive", slotPath("[0].primitive").c_str());
    ExpectBad(fixedSlots(Rep(kSlotLead, "\"primitive\":\"icon.lead\"", "\"primitive\":\"icon.lead \""),
                         kSlotMain, kSlotDetail),
              "unknown primitive trailing space", "catalog_unknown_primitive", slotPath("[0].primitive").c_str());
    // A template id is never a valid primitive reference, even when that template exists.
    ExpectBad(Rep(Base(), "\"primitive\":\"icon.lead\"", "\"primitive\":\"flex-left\""),
              "template id used as primitive ref", "catalog_unknown_primitive", slotPath("[0].primitive").c_str());
    ExpectBad(Rep(Base(), "\"primitive\":\"slider.main\"", "\"primitive\":\"inline-slider\""),
              "template id used as slider primitive ref", "catalog_unknown_primitive",
              slotPath("[1].primitive").c_str());
    // Declared primitives are resolved regardless of JSON member order.
    {
        const std::string tpls = "{\"inline-slider\":" + std::string(kFixedValue) + "}";
        CatalogSnapshot s = ExpectOk(RootDoc(kPrimitivesValue, tpls), "fixed resolves primitives declared earlier");
        const CatalogTemplate* t = s.FindTemplate("inline-slider");
        CHECK(t != nullptr && t->slots.size() == 3u);
    }
    // Empty primitives object: the first reference fails, not an internal error.
    ExpectBad(RootDoc("{}", kTemplatesValue), "no primitives declared", "catalog_unknown_primitive",
              slotPath("[0].primitive").c_str());

    // ---- slot length: only slider-kernel slots may declare it --------------
    ExpectBad(fixedSlots(Rep(kSlotLead, "\"required\":false", "\"required\":false,\"length\":\"fill\""), kSlotMain,
                         kSlotDetail),
              "icon slot length fill", "catalog_invalid_length", slotPath("[0].length").c_str());
    ExpectBad(fixedSlots(Rep(kSlotLead, "\"required\":false", "\"required\":false,\"length\":120"), kSlotMain,
                         kSlotDetail),
              "icon slot length int", "catalog_invalid_length", slotPath("[0].length").c_str());
    ExpectBad(fixedSlots(kSlotLead, kSlotMain,
                         Rep(kSlotDetail, "\"required\":false", "\"required\":false,\"length\":\"fill\"")),
              "text slot length", "catalog_invalid_length", slotPath("[2].length").c_str());
    {
        const std::string buttonSlot = R"({"slot":"boost","primitive":"button.icon","required":false,"length":120})";
        ExpectBad(fixedRow("[" + std::string(kSlotLead) + "," + kSlotMain + "," + kSlotDetail + "," + buttonSlot + "]"),
                  "button slot length", "catalog_invalid_length", slotPath("[3].length").c_str());
    }
    // Direct "length" replacement for the slider slot.
    auto withMainLength = [&](const std::string& rawLengthToken) {
        return fixedSlots(kSlotLead, Rep(kSlotMain, "\"length\":\"fill\"", "\"length\":" + rawLengthToken), kSlotDetail);
    };
    const std::string mainLenPath = slotPath("[1].length");
    // Accepted pins within the default preset [96, 480] with allowFixed true.
    struct PinCase {
        const char* token;
        bool fill;
        int dip;
    };
    const PinCase pins[] = {
        { "\"fill\"", true, 0 },
        { "120", false, 120 },
        { "96", false, 96 },
        { "480", false, 480 },
    };
    for (const PinCase& pc : pins) {
        CatalogSnapshot s = ExpectOk(withMainLength(pc.token), "valid slider slot pin");
        const CatalogTemplate* t = s.FindTemplate("inline-slider");
        CHECK(t != nullptr && t->slots.size() == 3u);
        if (t && t->slots.size() == 3u) {
            CHECK(t->slots[1].kernel == CatalogKernel::Slider);
            CHECK(t->slots[1].lengthFill == pc.fill);
            CHECK(t->slots[1].lengthDip == pc.dip);
            // Non-slider slots keep neutral length values.
            CHECK(t->slots[0].lengthFill && t->slots[0].lengthDip == 0);
            CHECK(t->slots[2].lengthFill && t->slots[2].lengthDip == 0);
        }
    }
    const char* badPinValues[] = {
        "50", "95", "481", "500", "-1", "0", "1000000000000000000000000", "\"auto\"", "\"FILL\"", "\"\"",
        "\"120\"", "120.0", "1.2e2", "120.5", "true", "false", "null", "[]", "{}",
    };
    for (const char* token : badPinValues) {
        ExpectBad(withMainLength(token), "bad slider slot pin", "catalog_invalid_length", mainLenPath.c_str());
    }
    // inherit primitive default: omitted slot length.
    {
        const std::string mainNoLength = R"({"slot":"main","primitive":"slider.main","required":true})";
        const std::string withDefaultInt = WithSliderLengthToken(R"({"default":140,"min":100,"max":200,"allowFixed":true})");
        CatalogSnapshot s = ExpectOk(
            Rep(withDefaultInt, kSlotMain, mainNoLength), "slot inherits integer primitive default");
        const CatalogTemplate* t = s.FindTemplate("inline-slider");
        CHECK(t != nullptr && t->slots.size() == 3u);
        if (t && t->slots.size() == 3u) {
            CHECK(t->slots[1].kernel == CatalogKernel::Slider);
            CHECK(!t->slots[1].lengthFill && t->slots[1].lengthDip == 140);
        }
        // Explicit "fill" on the slot overrides an integer primitive default.
        CatalogSnapshot s2 = ExpectOk(withDefaultInt, "slot fill overrides integer primitive default");
        const CatalogTemplate* t2 = s2.FindTemplate("inline-slider");
        CHECK(t2 != nullptr && t2->slots.size() == 3u);
        if (t2 && t2->slots.size() == 3u) CHECK(t2->slots[1].lengthFill && t2->slots[1].lengthDip == 0);
        // The primitive without a slot pin uses its fill default.
        const std::string fillDefault = Rep(Base(), "," + kSliderLengthToken, ""); // slider.main without `length`
        CatalogSnapshot s3 = ExpectOk(Rep(fillDefault, kSlotMain, mainNoLength), "slot inherits fill default");
        const CatalogTemplate* t3 = s3.FindTemplate("inline-slider");
        CHECK(t3 != nullptr && t3->slots.size() == 3u);
        if (t3 && t3->slots.size() == 3u) CHECK(t3->slots[1].lengthFill && t3->slots[1].lengthDip == 0);
    }
    // allowFixed false forbids integer pins but still accepts "fill".
    {
        const std::string noFixed = WithSliderLengthToken(R"({"default":"fill","min":96,"max":480,"allowFixed":false})");
        ExpectBad(Rep(noFixed, "\"length\":\"fill\"", "\"length\":120"), "pin with allowFixed false",
                  "catalog_invalid_length", mainLenPath.c_str());
        CatalogSnapshot s = ExpectOk(Rep(noFixed, kSlotMain,
                                         R"({"slot":"main","primitive":"slider.main","required":true,"length":"fill"})"),
                                     "fill pin with allowFixed false");
        const CatalogTemplate* t = s.FindTemplate("inline-slider");
        CHECK(t != nullptr && t->slots.size() == 3u);
        if (t && t->slots.size() == 3u) CHECK(t->slots[1].kernel == CatalogKernel::Slider && t->slots[1].lengthFill);
    }
    // Slot pins must respect the primitive's narrowed range, not only [96, 480].
    {
        const std::string narrowed = WithSliderLengthToken(R"({"default":"fill","min":100,"max":200,"allowFixed":true})");
        auto pinIn = [&](const std::string& token) {
            return Rep(narrowed, "\"length\":\"fill\"", "\"length\":" + token);
        };
        const PinCase okPins[] = { { "100", false, 100 }, { "120", false, 120 }, { "200", false, 200 }, { "\"fill\"", true, 0 } };
        for (const PinCase& pc : okPins) {
            CatalogSnapshot s = ExpectOk(pinIn(pc.token), "pin inside narrowed range");
            const CatalogTemplate* t = s.FindTemplate("inline-slider");
            CHECK(t != nullptr && t->slots.size() == 3u);
            if (t && t->slots.size() == 3u) {
                CHECK(t->slots[1].lengthFill == pc.fill && t->slots[1].lengthDip == pc.dip);
            }
        }
        const char* outsidePins[] = { "99", "96", "201", "480", "95", "500" };
        for (const char* token : outsidePins) {
            ExpectBad(pinIn(token), "pin outside narrowed range", "catalog_invalid_length", mainLenPath.c_str());
        }
        // A slot without a pin inherits the narrowed primitive's integer default.
        const std::string narrowedDefault150 = WithSliderLengthToken(R"({"default":150,"min":100,"max":200,"allowFixed":true})");
        CatalogSnapshot inherited = ExpectOk(Rep(narrowedDefault150, kSlotMain,
                                                R"({"slot":"main","primitive":"slider.main","required":true})"),
                                             "inherits narrowed integer default");
        const CatalogTemplate* ti = inherited.FindTemplate("inline-slider");
        CHECK(ti != nullptr && ti->slots.size() == 3u);
        if (ti && ti->slots.size() == 3u) CHECK(!ti->slots[1].lengthFill && ti->slots[1].lengthDip == 150);
    }
}

static void TestFrameAndJustifyValidation() {
    const std::string fixedPath = "$.templates['inline-slider']";
    const std::string flexPath = "$.templates['flex-left']";
    const std::string fixedRow = Row(kSlotLead, kSlotMain, kSlotDetail);

    auto fixedObj = [&](const std::string& frameJson) {
        return std::string("{\"kind\":\"fixed\",\"frame\":") + frameJson + ",\"row\":" + fixedRow + "}";
    };
    auto flexObj = [&](const std::string& justifyJson, const std::string& frameJson) {
        return std::string("{\"kind\":\"flex\",\"justify\":") + justifyJson + ",\"frame\":" + frameJson +
               ",\"allowed\":" + kAllowedList + ",\"limits\":" + kLimitsValue + "}";
    };

    // ---- fixed template frame: required, closed, mode-discriminated ----
    ExpectBad(WithFixedValue(std::string("{\"kind\":\"fixed\",\"row\":") + fixedRow + "}"),
              "fixed missing frame", "catalog_missing_field", (fixedPath + ".frame").c_str());
    ExpectBad(WithFixedValue("{\"kind\":\"fixed\",\"justify\":\"start\",\"frame\":{\"mode\":\"row\","
                             "\"heightDip\":42},\"row\":" + fixedRow + "}"),
              "fixed template justify unknown", "catalog_unknown_field",
              (fixedPath + ".justify").c_str());

    const char* nonObjectFrames[] = { "5", "\"row\"", "null", "true", "false", "[]" };
    for (const char* token : nonObjectFrames) {
        ExpectBad(WithFixedValue(fixedObj(token)), "fixed frame not object", "catalog_invalid_type",
                  (fixedPath + ".frame").c_str());
    }
    ExpectBad(WithFixedValue(fixedObj(R"({"heightDip":42})")), "frame missing mode",
              "catalog_missing_field", (fixedPath + ".frame.mode").c_str());
    const char* nonStringModes[] = { "5", "null", "true", "false", "[]", "{}" };
    for (const char* token : nonStringModes) {
        ExpectBad(WithFixedValue(fixedObj(std::string("{\"mode\":") + token + ",\"heightDip\":42}")),
                  "frame mode not string", "catalog_invalid_type", (fixedPath + ".frame.mode").c_str());
    }
    const char* badModes[] = { "canvas", "Row", "column", "row ", "ROW", "grid", "" };
    for (const char* bad : badModes) {
        ExpectBad(WithFixedValue(fixedObj("{\"mode\":" + JsonQuote(bad) + ",\"heightDip\":42}")),
                  "frame mode unknown fail-closed", "catalog_invalid_frame",
                  (fixedPath + ".frame.mode").c_str());
    }
    // A future canvas frame with extra fields is still rejected at the mode
    // discriminator (fail-closed, never interpreted as a row).
    ExpectBad(WithFixedValue(fixedObj(R"({"mode":"canvas","widthDip":120,"heightDip":42})")),
              "canvas frame rejected before fields", "catalog_invalid_frame",
              (fixedPath + ".frame.mode").c_str());
    ExpectBad(WithFixedValue(fixedObj(R"({"mode":"row","heightDip":42,"widthDip":100})")),
              "row frame extra widthDip unknown", "catalog_unknown_field",
              (fixedPath + ".frame.widthDip").c_str());
    ExpectBad(WithFixedValue(fixedObj(R"({"mode":"row"})")), "frame missing heightDip",
              "catalog_missing_field", (fixedPath + ".frame.heightDip").c_str());
    const char* badHeightTypes[] = { "\"42\"", "true", "false", "null", "[]", "{}",
                                     "42.0", "4e1", "4.2e1", "42.5", "-0.0" };
    for (const char* token : badHeightTypes) {
        ExpectBad(WithFixedValue(fixedObj(std::string("{\"mode\":\"row\",\"heightDip\":") + token + "}")),
                  "frame heightDip bad type", "catalog_invalid_type",
                  (fixedPath + ".frame.heightDip").c_str());
    }
    const char* badHeights[] = { "0", "-0", "-1", "513", "2147483648",
                                 "1000000000000000000000000000000",
                                 "-1000000000000000000000000000000" };
    for (const char* token : badHeights) {
        ExpectBad(WithFixedValue(fixedObj(std::string("{\"mode\":\"row\",\"heightDip\":") + token + "}")),
                  "frame heightDip out of range", "catalog_invalid_frame",
                  (fixedPath + ".frame.heightDip").c_str());
    }
    const int goodHeights[] = { 1, 42, 512 };
    for (int height : goodHeights) {
        const std::string frame = "{\"mode\":\"row\",\"heightDip\":" + std::to_string(height) + "}";
        CatalogSnapshot s = ExpectOk(WithFixedValue(fixedObj(frame)), "frame height boundary accepted");
        const CatalogTemplate* t = s.FindTemplate("inline-slider");
        CHECK(t != nullptr);
        if (t != nullptr) {
            CHECK(t->kind == CatalogTemplateKind::Fixed);
            CHECK(t->justify == CatalogFlexJustify::Start);
            CHECK(t->frame.mode == CatalogFrameMode::Row);
            CHECK(t->frame.heightDip == height);
            CHECK(t->slots.size() == 3u);
            if (t->slots.size() == 3u) {
                CHECK(t->slots[1].slot == "main" && t->slots[1].lengthFill);
            }
        }
    }

    // ---- flex template justify: required and closed ----
    const std::string startFrame = R"({"mode":"row","heightDip":42})";
    ExpectBad(WithFlexValue(std::string("{\"kind\":\"flex\",\"frame\":") + startFrame +
                            ",\"allowed\":" + kAllowedList + ",\"limits\":" + kLimitsValue + "}"),
              "flex missing justify", "catalog_missing_field", (flexPath + ".justify").c_str());
    for (const char* token : nonStringModes) {
        ExpectBad(WithFlexValue(flexObj(token, startFrame)), "flex justify not string",
                  "catalog_invalid_type", (flexPath + ".justify").c_str());
    }
    const char* badJustifies[] = { "end", "center", "Space-Between", " start", "space-between ",
                                   "space_between", "", "START", "SpaceBetween" };
    for (const char* bad : badJustifies) {
        ExpectBad(WithFlexValue(flexObj(JsonQuote(bad), startFrame)), "flex justify unknown",
                  "catalog_invalid_justify", (flexPath + ".justify").c_str());
    }

    // ---- flex template frame: required, closed, fail-closed modes ----
    ExpectBad(WithFlexValue(std::string("{\"kind\":\"flex\",\"justify\":\"start\",\"allowed\":") +
                            kAllowedList + ",\"limits\":" + kLimitsValue + "}"),
              "flex missing frame", "catalog_missing_field", (flexPath + ".frame").c_str());
    ExpectBad(WithFlexValue(flexObj("\"start\"", "5")), "flex frame not object",
              "catalog_invalid_type", (flexPath + ".frame").c_str());
    ExpectBad(WithFlexValue(flexObj("\"start\"", R"({"mode":"canvas","heightDip":42})")),
              "flex canvas frame rejected", "catalog_invalid_frame",
              (flexPath + ".frame.mode").c_str());
    ExpectBad(WithFlexValue(flexObj("\"start\"", R"({"mode":"row","heightDip":42,"widthDip":100})")),
              "flex row frame extra widthDip unknown", "catalog_unknown_field",
              (flexPath + ".frame.widthDip").c_str());
    ExpectBad(WithFlexValue(flexObj("\"start\"", R"({"mode":"row","heightDip":0})")),
              "flex frame height below range", "catalog_invalid_frame",
              (flexPath + ".frame.heightDip").c_str());
    ExpectBad(WithFlexValue(flexObj("\"start\"", R"({"mode":"row","heightDip":513})")),
              "flex frame height above range", "catalog_invalid_frame",
              (flexPath + ".frame.heightDip").c_str());
    ExpectBad(WithFlexValue(flexObj("\"start\"", R"({"mode":"row","heightDip":"42"})")),
              "flex frame height bad type", "catalog_invalid_type",
              (flexPath + ".frame.heightDip").c_str());

    // ---- accepted justify values and flex-fill template ----
    for (const char* justify : { "start", "space-between" }) {
        const std::string token = std::string("\"") + justify + "\"";
        CatalogSnapshot s = ExpectOk(WithFlexValue(flexObj(token, startFrame)), "flex justify accepted");
        const CatalogTemplate* t = s.FindTemplate("flex-left");
        CHECK(t != nullptr);
        if (t != nullptr) {
            CHECK(t->kind == CatalogTemplateKind::Flex);
            CHECK(t->frame.mode == CatalogFrameMode::Row && t->frame.heightDip == 42);
            CHECK(t->justify == (std::string(justify) == "start" ? CatalogFlexJustify::Start
                                                                 : CatalogFlexJustify::SpaceBetween));
            CHECK(t->allowed.size() == 4u);
            CHECK(t->limits.minItems == 1 && t->limits.maxItems == 4);
            CHECK(t->limits.maxSlider == 1 && t->limits.maxButtons == 2);
        }
    }
    {
        CatalogSnapshot s = ExpectOk(Base(), "default base fixture");
        const CatalogTemplate* left = s.FindTemplate("flex-left");
        const CatalogTemplate* fill = s.FindTemplate("flex-fill");
        CHECK(left != nullptr && fill != nullptr);
        if (left != nullptr && fill != nullptr) {
            CHECK(left->justify == CatalogFlexJustify::Start);
            CHECK(fill->justify == CatalogFlexJustify::SpaceBetween);
            CHECK(left->frame.mode == CatalogFrameMode::Row && left->frame.heightDip == 42);
            CHECK(fill->frame.mode == CatalogFrameMode::Row && fill->frame.heightDip == 42);
            CHECK(left->allowed == fill->allowed);
            CHECK(left->limits.minItems == fill->limits.minItems &&
                  left->limits.maxItems == fill->limits.maxItems &&
                  left->limits.maxSlider == fill->limits.maxSlider &&
                  left->limits.maxButtons == fill->limits.maxButtons);
        }
    }
    {
        const std::string customFrame = R"({"mode":"row","heightDip":50})";
        CatalogSnapshot s = ExpectOk(WithFlexFillValue(flexObj("\"space-between\"", customFrame)),
                                     "flex-fill custom frame accepted");
        const CatalogTemplate* t = s.FindTemplate("flex-fill");
        CHECK(t != nullptr);
        if (t != nullptr) {
            CHECK(t->justify == CatalogFlexJustify::SpaceBetween);
            CHECK(t->frame.mode == CatalogFrameMode::Row && t->frame.heightDip == 50);
            CHECK(t->allowed.size() == 4u && t->limits.maxSlider == 1 && t->limits.maxButtons == 2);
        }
        const CatalogTemplate* left = s.FindTemplate("flex-left");
        CHECK(left != nullptr && left->frame.heightDip == 42);
    }
}

int main() {
    TestSha256Vectors();
    TestDefaultCatalogFile();
    TestCapabilityTable();
    TestInlineCatalogAndIdentity();
    TestFileLoader();
    TestSizeLimits();
    TestRawEncodingAndJsonSyntax();
    TestDuplicateKeysAndDepth();
    TestRootSchemaAndVersion();
    TestPrimitiveIdsAndCounts();
    TestPrimitiveKernelsAndLengths();
    TestTemplateIdsKindsAndCounts();
    TestFixedTemplateValidation();
    TestFrameAndJustifyValidation();
    if (fails == 0) std::printf("v2_catalog_tests: PASS (%lld checks)\n", checks);
    else std::printf("v2_catalog_tests: FAIL count=%d (%lld checks)\n", fails, checks);
    return fails ? 1 : 0;
}
