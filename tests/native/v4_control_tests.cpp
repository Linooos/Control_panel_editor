// Native tests for deck_control_v4 (Control Model v4 pure schema validator).
//
// Build from the repository root with the portable Zig toolchain:
//   .runtime\pytools\ziglang\zig.exe c++ -std=c++17 -O2 -Wall -Wextra -Wpedantic ^
//       -I src\renderer-v2\Hook ^
//       tests\native\v4_control_tests.cpp src\renderer-v2\Hook\deck_control_v4.cpp ^
//       -o %TEMP%\v4_control_tests.exe
// Run from the repository root:
//   %TEMP%\v4_control_tests.exe
// Or with an MSVC x64 developer prompt:
//   cl /nologo /std:c++20 /utf-8 /EHsc /W4 /Fe:v4_control_tests.exe ^
//       tests\native\v4_control_tests.cpp src\renderer-v2\Hook\deck_control_v4.cpp
//
// The module is pure C++17/20 and links only the standard library (no WinRT,
// Win32, Hook, Hub, or third-party JSON dependency). Tests include targeted
// vectors plus every entry of tests/fixtures/control_v4_shared.json.
#include <cmath>
#include <cstdarg>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <string>
#include <string_view>
#include <system_error>
#include <utility>
#include <vector>

#include "../../src/renderer-v2/Hook/deck_control_v4.h"

static int fails = 0;
static long long checks = 0;
#define CHECK(x)                                                                                 \
    do {                                                                                         \
        ++checks;                                                                                \
        if (!(x)) {                                                                              \
            std::printf("FAIL %s:%d %s\n", __FILE__, __LINE__, #x);                              \
            ++fails;                                                                             \
        }                                                                                        \
    } while (0)

// ---------------------------------------------------------------------------
// Outcome helpers
// ---------------------------------------------------------------------------
enum class Api { Group, Groups, Catalog, Event };

struct Outcome {
    bool ok = false;
    std::string code = "<unset>";
    std::string path = "<unset>";
};

static Outcome Run(Api api, std::string_view raw) {
    Outcome o;
    switch (api) {
        case Api::Group: o.ok = validate_group_json(raw, &o.code, &o.path); break;
        case Api::Groups: o.ok = validate_groups_json(raw, &o.code, &o.path); break;
        case Api::Catalog: o.ok = validate_catalog_json(raw, &o.code, &o.path); break;
        case Api::Event: o.ok = validate_event_json(raw, &o.code, &o.path); break;
    }
    return o;
}

static const char* ApiName(Api api) {
    switch (api) {
        case Api::Group: return "group";
        case Api::Groups: return "groups";
        case Api::Catalog: return "catalog";
        case Api::Event: return "event";
    }
    return "?";
}

static void ExpectOk(Api api, std::string_view raw, const char* label) {
    ++checks;
    const Outcome o = Run(api, raw);
    if (!o.ok || !o.code.empty() || !o.path.empty()) {
        std::printf("FAIL [%s] %s expected accept, got ok=%d code=[%s] path=[%s]\n", label, ApiName(api),
                    o.ok ? 1 : 0, o.code.c_str(), o.path.c_str());
        ++fails;
    }
}

static void ExpectBad(Api api, std::string_view raw, const char* wantCode, const char* wantPath,
                      const char* label) {
    ++checks;
    const Outcome o = Run(api, raw);
    bool bad = false;
    if (o.ok) {
        std::printf("FAIL [%s] %s accepted, expected %s at %s\n", label, ApiName(api), wantCode,
                    wantPath ? wantPath : "*");
        bad = true;
    } else {
        if (o.code != wantCode) {
            std::printf("FAIL [%s] %s code got=[%s] want=[%s] path=[%s]\n", label, ApiName(api),
                        o.code.c_str(), wantCode, o.path.c_str());
            bad = true;
        }
        if (wantPath != nullptr && o.path != wantPath) {
            std::printf("FAIL [%s] %s path got=[%s] want=[%s] code=[%s]\n", label, ApiName(api),
                        o.path.c_str(), wantPath, o.code.c_str());
            bad = true;
        }
        if (o.path.empty()) {
            std::printf("FAIL [%s] %s rejection carried empty path (code=%s)\n", label, ApiName(api),
                        o.code.c_str());
            bad = true;
        }
    }
    if (bad) ++fails;
}

static std::string Replace(std::string src, const std::string& from, const std::string& to) {
    const size_t pos = src.find(from);
    if (pos == std::string::npos) {
        std::printf("FAIL test-fixture token not found: %s\n", from.c_str());
        ++fails;
        return src;
    }
    src.replace(pos, from.size(), to);
    return src;
}

static std::string PadTo(std::string s, size_t target) {
    if (s.size() < target) s.append(target - s.size(), ' ');
    return s;
}

static std::string Repeat(const std::string& unit, int count) {
    std::string out;
    out.reserve(unit.size() * static_cast<size_t>(count));
    for (int i = 0; i < count; ++i) out += unit;
    return out;
}

static std::string UnicodeEscape(unsigned cp) {
    char buf[16];
    std::snprintf(buf, sizeof(buf), "\\u%04x", cp);
    return std::string(buf);
}

// ---------------------------------------------------------------------------
// JSON fixture builders
// ---------------------------------------------------------------------------
static std::string SliderProps() {
    return R"J({"visible":true,"enabled":true,"busy":false,"min":0,"max":100,"step":5,"value":40,"unit":"%","showValue":true,"automationName":"Fan duty"})J";
}

static std::string SliderItem(const std::string& id = "duty", const std::string& slot = "main",
                              const std::string& props = SliderProps()) {
    return "{\"id\":\"" + id + "\",\"slot\":\"" + slot +
           "\",\"kind\":\"v4.slider\",\"stateRev\":1,\"props\":" + props + "}";
}

static std::string IconItem(const std::string& id = "lead", const std::string& slot = "lead",
                            const std::string& props = R"J({"glyph":"\ue9ca","size":"medium","tone":"default"})J") {
    return "{\"id\":\"" + id + "\",\"slot\":\"" + slot +
           "\",\"kind\":\"v4.icon\",\"stateRev\":1,\"props\":" + props + "}";
}

static std::string TextItem(const std::string& id = "value", const std::string& slot = "value",
                            const std::string& props = R"J({"text":"Line1\nLine2","typography":"value","maxLines":2})J") {
    return "{\"id\":\"" + id + "\",\"slot\":\"" + slot +
           "\",\"kind\":\"v4.text\",\"stateRev\":1,\"props\":" + props + "}";
}

static std::string TrailingItem(const std::string& id = "trail", const std::string& slot = "trail",
                                const std::string& props = R"J({"mode":"toggle","checked":true,"glyph":"\ue777"})J") {
    return "{\"id\":\"" + id + "\",\"slot\":\"" + slot +
           "\",\"kind\":\"v4.slider_trailing_button\",\"stateRev\":1,\"props\":" + props + "}";
}

static std::string SpacerItem(const std::string& id = "gap", const std::string& slot = "spacer",
                              const std::string& props = R"J({"width":16})J") {
    return "{\"id\":\"" + id + "\",\"slot\":\"" + slot +
           "\",\"kind\":\"v4.spacer\",\"stateRev\":1,\"props\":" + props + "}";
}

static std::string ButtonItem(const std::string& id = "reset", const std::string& slot = "action",
                              const std::string& kind = "v4.button",
                              const std::string& props = R"J({"glyph":"\ue777","label":"Reset","variant":"subtle","status":"ok"})J") {
    return "{\"id\":\"" + id + "\",\"slot\":\"" + slot + "\",\"kind\":\"" + kind +
           "\",\"stateRev\":1,\"props\":" + props + "}";
}

static std::string GroupJson(const std::string& id, const std::string& title, const std::string& tpl,
                             const std::string& itemsJson) {
    return "{\"id\":\"" + id + "\",\"title\":\"" + title + "\",\"template\":\"" + tpl + "\",\"items\":[" +
           itemsJson + "]}";
}

static std::string BaseGroup() {
    return GroupJson("fan", "Fan control", "v4.slider_row", SliderItem());
}

static std::string BaseGroupWith(const std::string& tpl, const std::string& itemsJson) {
    return GroupJson("fan", "Fan control", tpl, itemsJson);
}

static std::string SliderWithStateGroup() {
    return BaseGroupWith("v4.slider_with_state",
                         SliderItem() + "," +
                             ButtonItem("auto", "state", "v4.state_button",
                                        R"J({"label":"Auto","checked":true,"enabled":true,"busy":false,"variant":"standard"})J"));
}

static std::string BaseCatalog() {
    return R"J({"schemaVersion":4,"catalogVersion":"2026.12.27.1","primitives":{"v4.slider":{"kernel":"slider"},"v4.icon":{"kernel":"icon"}},"templates":{"v4.slider_row":{"slots":[{"slot":"main","primitive":["v4.slider"],"required":true},{"slot":"lead","primitive":["v4.icon"],"required":false}]}}})J";
}

static std::string ClickEvent() {
    return R"J({"schemaVersion":4,"type":"click","groupId":"fan","itemId":"reset","opId":"1:2"})J";
}

static std::string MoreEvent() {
    return R"J({"schemaVersion":4,"type":"more","groupId":"fan","itemId":"boost","opId":"1:2"})J";
}

static std::string ToggleEvent() {
    return R"J({"schemaVersion":4,"type":"toggle","groupId":"fan","itemId":"wifi","opId":"1:2","value":true})J";
}

static std::string ChangeEvent() {
    return R"J({"schemaVersion":4,"type":"change","groupId":"fan","itemId":"duty","gestureId":"g1","value":35.5})J";
}

static std::string CommitEvent() {
    return R"J({"schemaVersion":4,"type":"commit","groupId":"fan","itemId":"duty","gestureId":"g1","opId":"1:3","value":40})J";
}

static std::string TitleReplaced(const std::string& escapedTitle) {
    return Replace(BaseGroup(), "\"Fan control\"", "\"" + escapedTitle + "\"");
}

static std::string PropsWith(const std::string& replacementProps) {
    return Replace(BaseGroup(), SliderProps(), replacementProps);
}

static std::string SliderPropsWith(const std::string& from, const std::string& to) {
    return Replace(SliderProps(), from, to);
}

// ---------------------------------------------------------------------------
// 1. Constants and valid core shapes
// ---------------------------------------------------------------------------
static void TestConstants() {
    static_assert(kControlV4MaxFrameBytes == 262144u, "frame limit must stay 256 KiB");
    static_assert(kControlV4MaxCatalogBytes == 131072u, "catalog limit must stay 128 KiB");
    static_assert(kControlV4MaxDepth == 16, "JSON depth limit must stay 16");
    static_assert(kControlV4MaxItemsPerGroup == 5, "items/group limit must stay 5");
    static_assert(kControlV4MaxGroupsTotal == 64, "groups total limit must stay 64");
    static_assert(kControlV4MaxPrimitives == 128, "primitive count limit must stay 128");
    static_assert(kControlV4MaxTemplates == 64, "template count limit must stay 64");
    static_assert(kControlV4MaxSlotsPerTemplate == 5, "slots/template limit must stay 5");
    static_assert(kControlV4SchemaVersion == 4u, "schema version must stay 4");
}

static void TestValidCore() {
    ExpectOk(Api::Group, BaseGroup(), "base slider_row");
    ExpectOk(Api::Group,
             BaseGroupWith("v4.slider_row",
                           SliderItem() + "," + IconItem() + "," + TrailingItem() + "," + TextItem()),
             "full slider_row all four slots");
    ExpectOk(Api::Group, SliderWithStateGroup(), "slider_with_state");
    ExpectOk(Api::Group,
             BaseGroupWith("v4.action_tile", ButtonItem()),
             "action_tile v4.button");
    ExpectOk(Api::Group,
             BaseGroupWith("v4.action_tile",
                           ButtonItem("auto", "action", "v4.state_button",
                                      R"J({"label":"Auto","checked":false,"busy":true,"variant":"accent"})J") +
                               "," + IconItem("badge", "badge") + "," +
                               TextItem("label", "label", R"J({"text":"Mode","typography":"caption","tone":"accent"})J")),
             "action_tile state_button with optional slots");
    ExpectOk(Api::Group,
             Replace(BaseGroupWith("v4.split_tile",
                                   ButtonItem("boost", "action", "v4.split_state_button",
                                              R"J({"glyph":"\ue945","label":"Boost","checked":false,"moreGlyph":"\ue70f","moreEnabled":true,"enabled":true,"busy":false})J") +
                                       "," + IconItem("badge", "badge") + "," +
                                       TextItem("label", "label", R"J({"text":"Boost mode","tone":"warning"})J")),
                     "\"stateRev\":1", "\"stateRev\":9,\"ackOpId\":\"3:18\""),
             "split_tile with ackOpId and optionals");
    ExpectOk(Api::Group,
             BaseGroupWith("v4.info_row",
                           IconItem() + "," +
                               TextItem("txt", "text", R"J({"text":"Connected","typography":"body"})J") + "," +
                               ButtonItem("act", "action")),
             "info_row full");

    // Every compiled glyph in the initial allowlist is accepted.
    const char* glyphs[] = {"\\ue713", "\\ue777", "\\ue768", "\\ue7e8", "\\ue945", "\\ue9ca",
                            "\\ue8d8", "\\ueb50", "\\uece4", "\\ue70f", "\\ue721", "\\ue735"};
    for (const char* g : glyphs) {
        const std::string raw = BaseGroupWith(
            "v4.info_row",
            IconItem("lead", "lead", std::string("{\"glyph\":\"") + g + "\"}") + "," +
                TextItem("t", "text", R"J({"text":"x"})J"));
        ExpectOk(Api::Group, raw, ("glyph allowlist " + std::string(g)).c_str());
    }

    // Text accepts LF only; 512 scalars allowed.
    ExpectOk(Api::Group,
             BaseGroupWith("v4.info_row", IconItem() + "," + TextItem("t", "text", R"J({"text":""})J")),
             "empty v4.text");
    ExpectOk(Api::Group,
             BaseGroupWith("v4.info_row", IconItem() + "," +
                                              TextItem("t", "text",
                                                       std::string("{\"text\":\"") + Repeat("x", 512) + "\"}")),
             "v4.text 512 ascii scalars");
    ExpectOk(Api::Group,
             BaseGroupWith("v4.info_row", IconItem() + "," +
                                              TextItem("t", "text",
                                                       R"J({"text":"line1\nline2\nline3","typography":"title","tone":"success","maxLines":3})J")),
             "v4.text multiple LF");
    ExpectOk(Api::Group,
             BaseGroupWith("v4.info_row", IconItem() + "," +
                                              TextItem("t", "text", R"J({"text":"\ud83d\ude00\n\ud83d\ude01"})J")),
             "v4.text surrogate pair + LF");

    // Button label/glyph cardinality and trailing modes.
    ExpectOk(Api::Group, BaseGroupWith("v4.action_tile", ButtonItem("a", "action", "v4.button", R"J({"label":"Only label"})J")),
             "button label only");
    ExpectOk(Api::Group, BaseGroupWith("v4.action_tile", ButtonItem("a", "action", "v4.button", R"J({"glyph":"\ue721"})J")),
             "button glyph only");
    ExpectOk(Api::Group,
             BaseGroupWith("v4.slider_row",
                           SliderItem() + "," +
                               TrailingItem("trail", "trail", R"J({"mode":"click","glyph":"\ue777"})J")),
             "trailing click without checked");
    ExpectOk(Api::Group,
             BaseGroupWith("v4.slider_row",
                           SliderItem() + "," +
                               TrailingItem("trail", "trail", R"J({"mode":"toggle","checked":false,"glyph":"\ue777"})J")),
             "trailing toggle checked false");

    // Slider numeric valid cases.
    ExpectOk(Api::Group, PropsWith(SliderPropsWith("\"min\":0,\"max\":100,\"step\":5,\"value\":40",
                                                   "\"min\":0.1,\"max\":0.3,\"step\":0.1,\"value\":0.3")),
             "slider decimal quantization 0.1/0.3/0.1");
    ExpectOk(Api::Group, PropsWith(SliderPropsWith("\"min\":0,\"max\":100,\"step\":5,\"value\":40",
                                                   "\"min\":-100,\"max\":100,\"step\":25,\"value\":-25")),
             "slider negative range");
    ExpectOk(Api::Group, PropsWith(SliderPropsWith("\"min\":0,\"max\":100,\"step\":5,\"value\":40",
                                                   "\"min\":-1000000000,\"max\":1000000000,\"step\":1000000000,\"value\":1000000000")),
             "slider max abs boundary");
    ExpectOk(Api::Group, PropsWith(SliderPropsWith("\"min\":0,\"max\":100,\"step\":5,\"value\":40",
                                                   "\"min\":0,\"max\":100,\"step\":5,\"value\":0")),
             "slider value == min");
    ExpectOk(Api::Group, PropsWith(SliderPropsWith("\"min\":0,\"max\":100,\"step\":5,\"value\":40",
                                                   "\"min\":0,\"max\":100,\"step\":5,\"value\":100")),
             "slider value == max");
    ExpectOk(Api::Group, PropsWith(SliderPropsWith("\"min\":0,\"max\":100,\"step\":5,\"value\":40",
                                                   "\"min\":0,\"max\":100,\"step\":5,\"value\":40.0")),
             "slider float token value 40.0");
    ExpectOk(Api::Group, PropsWith(SliderPropsWith("\"min\":0,\"max\":100,\"step\":5,\"value\":40",
                                                   "\"min\":0,\"max\":100,\"step\":0.1,\"value\":0.30000000001")),
             "slider quantization within 1e-9 tolerance");
    ExpectOk(Api::Group, PropsWith(R"J({"min":0,"max":10,"step":1,"value":5})J"),
             "slider minimal props/defaults");

    // Unicode scalar title limit and astral characters.
    ExpectOk(Api::Group, TitleReplaced(Repeat("\\ud83d\\ude00", 64)), "title 64 astral scalars");
    ExpectOk(Api::Group, TitleReplaced(Repeat("\\u98a8", 64)), "title 64 CJK scalars");
    ExpectOk(Api::Group, TitleReplaced("a\\u00e9b"), "title escaped non-ASCII");

    // StateRev boundaries and ackOpId boundary.
    ExpectOk(Api::Group, Replace(BaseGroup(), "\"stateRev\":1", "\"stateRev\":0"), "stateRev 0");
    ExpectOk(Api::Group, Replace(BaseGroup(), "\"stateRev\":1", "\"stateRev\":9223372036854775807"),
             "stateRev 2^63-1");
    ExpectOk(Api::Group,
             Replace(BaseGroup(), "\"stateRev\":1",
                     "\"stateRev\":1,\"ackOpId\":\"" + Repeat("A", 64) + "\""),
             "ackOpId 64 chars");
    ExpectOk(Api::Group,
             Replace(BaseGroupWith("v4.slider_row", SliderItem("a" + Repeat("b", 47))), "\"id\":\"fan\"",
                     "\"id\":\"a" + Repeat("b", 47) + "\""),
             "group and item id 48 chars");
    ExpectOk(Api::Group,
             Replace(BaseGroup(), "\"automationName\":\"Fan duty\"", "\"automationName\":\"\""),
             "automationName empty");
    ExpectOk(Api::Group, Replace(BaseGroup(), "\"unit\":\"%\"", "\"unit\":\"\""), "unit empty");
    ExpectOk(Api::Group,
             Replace(BaseGroup(), "\"automationName\":\"Fan duty\"",
                     "\"automationName\":\"\",\"statusText\":\"\",\"status\":\"offline\",\"errorCode\":\"ok_code-1.x\""),
             "status/statusText/errorCode valid");
    ExpectOk(Api::Group,
             Replace(BaseGroup(), "\"automationName\":\"Fan duty\"",
                     "\"automationName\":\"" + Repeat("n", 128) + "\""),
             "automationName 128 chars");

    // Events valid forms.
    ExpectOk(Api::Event, ClickEvent(), "event click");
    ExpectOk(Api::Event, MoreEvent(), "event more");
    ExpectOk(Api::Event, ToggleEvent(), "event toggle true");
    ExpectOk(Api::Event, Replace(ToggleEvent(), "\"value\":true", "\"value\":false"), "event toggle false");
    ExpectOk(Api::Event, ChangeEvent(), "event change float");
    ExpectOk(Api::Event, Replace(ChangeEvent(), "\"value\":35.5", "\"value\":-1000000000"), "event change boundary");
    ExpectOk(Api::Event, CommitEvent(), "event commit");
    ExpectOk(Api::Event,
             Replace(CommitEvent(), "\"opId\":\"1:3\"", "\"opId\":\"" + Repeat("z", 64) + "\""),
             "event opId 64 chars");
    ExpectOk(Api::Event,
             Replace(ChangeEvent(), "\"gestureId\":\"g1\"", "\"gestureId\":\"" + Repeat("G", 64) + "\""),
             "event gestureId 64 chars");

    // Catalog base valid.
    ExpectOk(Api::Catalog, BaseCatalog(), "base catalog");

    // Null output pointers are accepted on both paths.
    CHECK(validate_group_json(BaseGroup(), nullptr, nullptr));
    CHECK(validate_groups_json("[]", nullptr, nullptr));
    CHECK(validate_catalog_json(BaseCatalog(), nullptr, nullptr));
    CHECK(validate_event_json(ClickEvent(), nullptr, nullptr));
    std::string onlyCode = "stale";
    CHECK(!validate_event_json("{}", &onlyCode, nullptr));
    CHECK(onlyCode == "invalid_enum");
}

// ---------------------------------------------------------------------------
// 1b. v4.spacer: closed props, semantic rule, slot placement and limits
// ---------------------------------------------------------------------------
static void TestSpacer() {
    auto sliderSpacer = [](const std::string& props) {
        return BaseGroupWith("v4.slider_row", SliderItem() + "," + SpacerItem("gap", "spacer", props));
    };

    // Valid width/grow/visible combinations across every compiled template.
    ExpectOk(Api::Group, sliderSpacer(R"J({"width":480})J"), "spacer width 480 max");
    ExpectOk(Api::Group, sliderSpacer(R"J({"width":16})J"), "spacer fixed width");
    ExpectOk(Api::Group, sliderSpacer(R"J({"width":1.5,"visible":false})J"), "spacer fractional width, hidden");
    ExpectOk(Api::Group, sliderSpacer(R"J({"width":0,"grow":true})J"), "spacer width 0 grow true");
    ExpectOk(Api::Group, sliderSpacer(R"J({"grow":true})J"), "spacer grow only");
    ExpectOk(Api::Group, BaseGroupWith("v4.slider_with_state",
                                       SliderItem() + "," +
                                           ButtonItem("auto", "state", "v4.state_button",
                                                      R"J({"label":"Auto","checked":false})J") +
                                           "," + SpacerItem("gap", "spacer", R"J({"grow":true})J")),
             "slider_with_state spacer");
    ExpectOk(Api::Group, BaseGroupWith("v4.action_tile",
                                       ButtonItem() + "," + SpacerItem("gap", "spacer", R"J({"width":24})J")),
             "action_tile spacer");
    ExpectOk(Api::Group, BaseGroupWith("v4.split_tile",
                                       ButtonItem("boost", "action", "v4.split_state_button",
                                                  R"J({"label":"Boost","checked":false})J") +
                                           "," + SpacerItem("gap", "spacer", R"J({"grow":true})J")),
             "split_tile spacer");
    ExpectOk(Api::Group, BaseGroupWith("v4.info_row",
                                       IconItem() + "," + TextItem("t", "text", R"J({"text":"x"})J") + "," +
                                           SpacerItem("gap", "spacer", R"J({"width":0,"grow":true})J")),
             "info_row spacer");
    ExpectOk(Api::Group, BaseGroupWith("v4.slider_row",
                                       SliderItem() + "," + IconItem() + "," + TrailingItem() + "," +
                                           TextItem() + "," + SpacerItem("gap", "spacer", R"J({"grow":true})J")),
             "slider_row all five slots");
    ExpectBad(Api::Group,
              BaseGroupWith("v4.slider_row",
                            SliderItem() + "," + IconItem("l1") + "," + IconItem("l2") + "," +
                                IconItem("l3") + "," + IconItem("l4") + "," + IconItem("l5")),
              "too_many_items", "$.items", "six items rejected at limit 5");

    // Semantic rule: at least width > 0 or grow == true.
    ExpectBad(Api::Group, sliderSpacer("{}"), "invalid_spacer", "$.items[1].props", "spacer empty props");
    ExpectBad(Api::Group, sliderSpacer(R"J({"width":0})J"), "invalid_spacer", "$.items[1].props",
              "spacer width 0 without grow");
    ExpectBad(Api::Group, sliderSpacer(R"J({"width":0,"grow":false})J"), "invalid_spacer",
              "$.items[1].props", "spacer width 0 grow false");
    for (const char* props : {R"J({"width":-1})J", R"J({"width":-0.001})J", R"J({"width":480.0001})J",
                              R"J({"width":481})J"}) {
        ExpectBad(Api::Group, sliderSpacer(props), "value_out_of_range", "$.items[1].props.width",
                  "spacer width out of range");
    }
    for (const char* props : {R"J({"width":true})J", R"J({"width":"8"})J", R"J({"width":1e400})J",
                              R"J({"width":1000000001})J"}) {
        ExpectBad(Api::Group, sliderSpacer(props), "invalid_number", "$.items[1].props.width",
                  "spacer width not finite number");
    }
    ExpectBad(Api::Group, sliderSpacer(R"J({"width":NaN})J"), "non_finite_number", "$",
              "spacer width NaN literal");
    for (const char* props : {R"J({"width":8,"grow":1})J", R"J({"width":8,"grow":"true"})J",
                              R"J({"width":8,"grow":null})J"}) {
        ExpectBad(Api::Group, sliderSpacer(props), "invalid_type", "$.items[1].props.grow",
                  "spacer grow non-bool");
    }
    for (const char* key : {"glyph", "automationName", "enabled", "busy", "status", "checked", "label"}) {
        const std::string props = std::string("{\"width\":8,\"") + key + "\":true}";
        const std::string path = std::string("$.items[1].props.") + key;
        ExpectBad(Api::Group, sliderSpacer(props), "unknown_field", path.c_str(), "spacer interactive/extra prop");
    }
    ExpectBad(Api::Group,
              BaseGroupWith("v4.slider_row", SliderItem() + "," + SpacerItem("gap", "main", R"J({"grow":true})J")),
              "invalid_kind", "$.items[1].kind", "spacer in main slot");
    ExpectBad(Api::Group,
              BaseGroupWith("v4.action_tile",
                            ButtonItem() + "," + SpacerItem("gap", "badge", R"J({"grow":true})J")),
              "invalid_kind", "$.items[1].kind", "spacer in badge slot");
    ExpectBad(Api::Group,
              BaseGroupWith("v4.info_row",
                            IconItem() + "," + SpacerItem("gap", "text", R"J({"grow":true})J") +
                                "," + TextItem("t", "text", R"J({"text":"x"})J")),
              "invalid_kind", "$.items[1].kind", "spacer in info_row text slot");
    ExpectBad(Api::Group,
              BaseGroupWith("v4.slider_row",
                            SliderItem() + "," + SpacerItem("gap1", "spacer", R"J({"grow":true})J") + "," +
                                SpacerItem("gap2", "spacer", R"J({"width":8})J")),
              "duplicate_slot", "$.items[2].slot", "two spacers in one slot");

    // Catalog capability: spacer kernel, five-slot ceiling and spacer-only slot.
    const std::string cat5 =
        R"J({"schemaVersion":4,"catalogVersion":"v","primitives":{"v4.slider":{"kernel":"slider"},"v4.spacer":{"kernel":"spacer"}},"templates":{"v4.slider_row":{"slots":[{"slot":"main","primitive":["v4.slider"],"required":true},{"slot":"lead","primitive":["v4.icon"],"required":false},{"slot":"trail","primitive":["v4.slider_trailing_button"],"required":false},{"slot":"value","primitive":["v4.text"],"required":false},{"slot":"spacer","primitive":["v4.spacer"],"required":false}]}}})J";
    ExpectOk(Api::Catalog, cat5, "catalog with spacer and five slots");
    ExpectBad(Api::Catalog,
              Replace(cat5, R"J("v4.spacer":{"kernel":"spacer"})J", R"J("v4.spacer":{"kernel":"icon"})J"),
              "invalid_kind", "$.primitives.v4.spacer.kernel", "spacer kernel mismatch");
    ExpectBad(Api::Catalog,
              Replace(cat5, R"J({"slot":"spacer","primitive":["v4.spacer"],"required":false})J",
                      R"J({"slot":"spacer","primitive":["v4.icon"],"required":false})J"),
              "unknown_primitive", "$.templates.v4.slider_row.slots[4].primitive[0]", "spacer slot wrong primitive");
    ExpectBad(Api::Catalog,
              Replace(cat5, R"J({"slot":"spacer","primitive":["v4.spacer"],"required":false})J",
                      R"J({"slot":"spacer","primitive":["v4.spacer"],"required":true})J"),
              "invalid_catalog", "$.templates.v4.slider_row.slots[4].required", "spacer slot required mismatch");
    ExpectBad(Api::Catalog,
              Replace(cat5, R"J({"slot":"spacer","primitive":["v4.spacer"],"required":false})J",
                      R"J({"slot":"spacer","primitive":["v4.spacer"],"required":false},{"slot":"spacer","primitive":["v4.spacer"],"required":false})J"),
              "invalid_catalog", "$.templates.v4.slider_row.slots", "catalog six slots rejected");
}

// ---------------------------------------------------------------------------
// 2. Strict JSON, UTF-8, size and depth
// ---------------------------------------------------------------------------
static void TestJsonStrictness() {
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"id\":\"fan\",", "\"id\":\"fan\",\"id\":\"fan2\","),
              "duplicate_key", "$.id", "duplicate root key");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"id\":\"fan\",", "\"id\":\"fan\",\"i\\u0064\":\"fan2\","),
              "duplicate_key", "$.id", "duplicate key via escape");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":0,\"min\":1,"),
              "duplicate_key", "$.min", "duplicate nested props key path");
    ExpectBad(Api::Group,
              Replace(BaseGroup(), "\"title\":\"Fan control\"", "\"title\":\"Fan\\u0020control\",\"title\":\"x\""),
              "duplicate_key", "$.title", "duplicate title");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":NaN,"),
              "non_finite_number", "$", "NaN literal");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":Infinity,"),
              "non_finite_number", "$", "Infinity literal");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":-Infinity,"),
              "non_finite_number", "$", "-Infinity literal");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":nan,"),
              "invalid_json", "$", "lowercase nan is JSON syntax error");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":inf,"),
              "invalid_json", "$", "lowercase inf is JSON syntax error");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":+1,"),
              "invalid_json", "$", "leading plus");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":.5,"),
              "invalid_json", "$", "leading dot");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":01,"),
              "invalid_json", "$", "leading zero");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":1.,"),
              "invalid_json", "$", "trailing dot");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":1e,"),
              "invalid_json", "$", "missing exponent digits");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":1e+,"),
              "invalid_json", "$", "missing exponent digits after sign");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":-,"),
              "invalid_json", "$", "bare minus");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":0x10,"),
              "invalid_json", "$", "hex number");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":[1,],"),
              "invalid_json", "$", "trailing comma array");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"min\":0,", "\"min\":{\"a\":1,},"),
              "invalid_json", "$", "trailing comma object");
    ExpectBad(Api::Group, BaseGroup() + "x", "invalid_json", "$", "trailing garbage");
    ExpectBad(Api::Group, BaseGroup() + "{}", "invalid_json", "$", "trailing second document");
    ExpectBad(Api::Group, "", "invalid_json", "$", "empty document");
    ExpectBad(Api::Group, "   \n\t\r", "invalid_json", "$", "whitespace only");
    ExpectBad(Api::Group, std::string("\xEF\xBB\xBF") + BaseGroup(), "invalid_json", "$", "UTF-8 BOM");
    ExpectBad(Api::Group, std::string("'x'"), "invalid_json", "$", "single quoted root");
    ExpectBad(Api::Group, std::string("// c\n") + BaseGroup(), "invalid_json", "$", "comment not allowed");
    ExpectBad(Api::Group, R"J({"id":"fan" "title":"x"})J", "invalid_json", "$", "missing comma");
    ExpectBad(Api::Group, R"J({"id":"fan",)J", "invalid_json", "$", "truncated object");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"Fan control\"", "\"a\nb\""),
              "invalid_json", "$", "raw newline in JSON string");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"Fan control\"", "\"a\tb\""),
              "invalid_json", "$", "raw tab in JSON string");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"Fan control\"", "\"a\\xb\""),
              "invalid_json", "$", "bad string escape");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"Fan control\"", "\"a\\u12\""),
              "invalid_json", "$", "truncated unicode escape");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"Fan control\"", "\"a\\uZZZZ\""),
              "invalid_json", "$", "non-hex unicode escape");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"Fan control\"", "\"a\\ud800\""),
              "invalid_text", "$.title", "lone high surrogate escape reaches text rule");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"Fan control\"", "\"a\\udc00\""),
              "invalid_text", "$.title", "lone low surrogate escape reaches text rule");

    // Invalid raw UTF-8 is rejected before JSON parsing.
    const char* badUtf8[] = {"\xFF", "\x80", "\xC0\xAF", "\xE0\x80\xAF", "\xED\xA0\x80", "\xF4\x90\x80\x80",
                             "\xE2\x82"};
    for (const char* seq : badUtf8) {
        const std::string raw = Replace(BaseGroup(), "\"Fan control\"", std::string("\"") + seq + "\"");
        ExpectBad(Api::Group, raw, "invalid_json", "$", "invalid raw UTF-8");
    }

    // Size limits: exact boundary accepted, one byte over rejected.
    const std::string gMax = PadTo(BaseGroup(), kControlV4MaxFrameBytes);
    CHECK(gMax.size() == kControlV4MaxFrameBytes);
    ExpectOk(Api::Group, gMax, "group exactly 256 KiB accepted");
    ExpectBad(Api::Group, PadTo(BaseGroup(), kControlV4MaxFrameBytes + 1), "frame_too_large", "$",
              "group 256 KiB + 1 rejected");
    const std::string cMax = PadTo(BaseCatalog(), kControlV4MaxCatalogBytes);
    CHECK(cMax.size() == kControlV4MaxCatalogBytes);
    ExpectOk(Api::Catalog, cMax, "catalog exactly 128 KiB accepted");
    ExpectBad(Api::Catalog, PadTo(BaseCatalog(), kControlV4MaxCatalogBytes + 1), "frame_too_large", "$",
              "catalog 128 KiB + 1 rejected");
    ExpectBad(Api::Group, std::string(kControlV4MaxFrameBytes + 1, '\xFF'), "frame_too_large", "$",
              "size check precedes UTF-8 validation");
    ExpectOk(Api::Group, PadTo(BaseGroup(), 131073), "group above 128 KiB still accepted");

    // Depth: root is depth 0; 16 nested containers are allowed, 17 fail.
    ExpectBad(Api::Group, Repeat("[", 16) + "0" + Repeat("]", 16), "invalid_type", "$",
              "16 nested arrays parse then fail root type");
    ExpectBad(Api::Group, Repeat("[", 17) + "0" + Repeat("]", 17), "too_deep", "$",
              "17 nested arrays with scalar too deep");
    ExpectBad(Api::Group, Repeat("[", 17) + Repeat("]", 17), "invalid_type", "$",
              "17 empty arrays still fit depth 16");
    ExpectBad(Api::Group, Repeat("[", 18) + Repeat("]", 18), "too_deep", "$",
              "18 empty arrays too deep");
    ExpectBad(Api::Group, Repeat("[", 5000), "too_deep", "$", "5000 unclosed arrays stop at depth limit");
    ExpectBad(Api::Group,
              R"J({"id":"fan","title":"x","template":"v4.slider_row","items":[],"x":)J" + Repeat("[", 15) + "0" +
                  Repeat("]", 15) + "}",
              "unknown_field", "$.x", "object root plus 15 arrays plus scalar is depth 16");
    ExpectBad(Api::Group,
              R"J({"id":"fan","title":"x","template":"v4.slider_row","items":[],"x":)J" + Repeat("[", 16) + "0" +
                  Repeat("]", 16) + "}",
              "too_deep", "$", "object root plus 16 arrays plus scalar is depth 17");
}

// ---------------------------------------------------------------------------
// 3. Group/item closed fields, ids, stateRev/ackOpId
// ---------------------------------------------------------------------------
static void TestGroupFieldsAndIds() {
    const char* rootDanger[] = {"xaml", "style", "url", "command", "dll", "tpl", "expression", "css", "brush",
                                "script", "events"};
    for (const char* key : rootDanger) {
        const std::string raw = Replace(BaseGroup(), "\"items\":", std::string("\"") + key + "\":\"x\",\"items\":");
        ExpectBad(Api::Group, raw, "unknown_field", (std::string("$.") + key).c_str(), "dangerous root field");
    }
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"id\":\"fan\",", ""), "missing_field", "$.id", "missing id");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"title\":\"Fan control\",", ""), "missing_field", "$.title",
              "missing title");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"template\":\"v4.slider_row\",", ""), "missing_field",
              "$.template", "missing template");
    ExpectBad(Api::Group, Replace(BaseGroup(), ",\"items\":[" + SliderItem() + "]", ""), "missing_field",
              "$.items", "missing items");
    ExpectBad(Api::Group, "[]", "invalid_type", "$", "group root array");
    ExpectBad(Api::Group, "null", "invalid_type", "$", "group root null");

    ExpectBad(Api::Group, Replace(BaseGroup(), "\"id\":\"fan\"", "\"id\":\"Bad\""), "invalid_id", "$.id",
              "uppercase group id");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"id\":\"fan\"", "\"id\":\"1fan\""), "invalid_id", "$.id",
              "digit first group id");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"id\":\"fan\"", "\"id\":\"\""), "invalid_id", "$.id",
              "empty group id");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"id\":\"fan\"", "\"id\":\"a" + Repeat("b", 48) + "\""),
              "invalid_id", "$.id", "group id 49 chars");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"id\":\"fan\"", "\"id\":3"), "invalid_id", "$.id",
              "non-string group id");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"title\":\"Fan control\"", "\"title\":\"\""), "invalid_text",
              "$.title", "empty title");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"title\":\"Fan control\"", "\"title\":\"" + Repeat("x", 65) + "\""),
              "text_too_long", "$.title", "title 65 chars");

    const char* itemDanger[] = {"url", "xaml", "style", "script", "command", "props2"};
    for (const char* key : itemDanger) {
        ExpectBad(Api::Group,
                  Replace(BaseGroup(), "\"stateRev\":1,", std::string("\"stateRev\":1,\"") + key + "\":1,"),
                  "unknown_field", (std::string("$.items[0].") + key).c_str(), "dangerous item field");
    }
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"id\":\"duty\"", "\"id\":\"Duty\""), "invalid_id",
              "$.items[0].id", "uppercase item id");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"id\":\"duty\"", "\"id\":\"a" + Repeat("b", 48) + "\""),
              "invalid_id", "$.items[0].id", "item id 49 chars");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"slot\":\"main\"", "\"slot\":\"Main\""), "invalid_slot",
              "$.items[0].slot", "uppercase slot");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"slot\":\"main\"", "\"slot\":\"a" + Repeat("b", 16) + "\""),
              "invalid_slot", "$.items[0].slot", "slot 17 chars");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"kind\":\"v4.slider\"", "\"kind\":\"v4.evil\""),
              "invalid_kind", "$.items[0].kind", "unknown kind");

    const char* propDanger[] = {"style", "script", "xaml", "css", "brush", "url",
                                "command", "dll", "tpl", "expression", "handler", "onClick"};
    for (const char* key : propDanger) {
        const std::string raw = Replace(BaseGroup(), "\"automationName\":\"Fan duty\"",
                                        std::string("\"automationName\":\"Fan duty\",\"") + key + "\":\"x\"");
        ExpectBad(Api::Group, raw, "unknown_field",
                  (std::string("$.items[0].props.") + key).c_str(), "dangerous prop key");
    }

    ExpectBad(Api::Group, Replace(BaseGroup(), "\"stateRev\":1", "\"stateRev\":-1"), "invalid_number",
              "$.items[0].stateRev", "stateRev negative");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"stateRev\":1", "\"stateRev\":true"), "invalid_number",
              "$.items[0].stateRev", "stateRev bool");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"stateRev\":1", "\"stateRev\":1.0"), "invalid_number",
              "$.items[0].stateRev", "stateRev float token");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"stateRev\":1", "\"stateRev\":\"1\""), "invalid_number",
              "$.items[0].stateRev", "stateRev string");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"stateRev\":1", "\"stateRev\":9223372036854775808"),
              "invalid_number", "$.items[0].stateRev", "stateRev 2^63 rejected");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"stateRev\":1", "\"stateRev\":999999999999999999999999999999"),
              "invalid_number", "$.items[0].stateRev", "stateRev huge integer rejected");

    ExpectBad(Api::Group, Replace(BaseGroup(), "\"stateRev\":1", "\"stateRev\":1,\"ackOpId\":\"bad id\""),
              "invalid_text", "$.items[0].ackOpId", "ackOpId space");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"stateRev\":1", "\"stateRev\":1,\"ackOpId\":\"\""),
              "invalid_text", "$.items[0].ackOpId", "ackOpId empty");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"stateRev\":1", "\"stateRev\":1,\"ackOpId\":5"),
              "invalid_text", "$.items[0].ackOpId", "ackOpId non-string");
}

// ---------------------------------------------------------------------------
// 4. Text, control characters, bidi and length limits
// ---------------------------------------------------------------------------
static void TestTextAndBidi() {
    ExpectBad(Api::Group, TitleReplaced("a\\nb"), "invalid_text", "$.title", "title LF escape");
    ExpectBad(Api::Group, TitleReplaced("a\\tb"), "invalid_text", "$.title", "title TAB escape");
    ExpectBad(Api::Group, TitleReplaced("a\\rb"), "invalid_text", "$.title", "title CR escape");
    ExpectBad(Api::Group, TitleReplaced("a\\u0000b"), "invalid_text", "$.title", "title NUL escape");
    ExpectBad(Api::Group, TitleReplaced("a\\u001fb"), "invalid_text", "$.title", "title C0 control");
    ExpectBad(Api::Group, TitleReplaced("a\\u007fb"), "invalid_text", "$.title", "title DEL");
    ExpectBad(Api::Group, TitleReplaced("a\\u0085b"), "invalid_text", "$.title", "title C1 NEL");
    ExpectBad(Api::Group, TitleReplaced("a\\u009fb"), "invalid_text", "$.title", "title C1 end");
    ExpectBad(Api::Group, TitleReplaced("a\\u2028b"), "invalid_text", "$.title", "title U+2028");
    ExpectBad(Api::Group, TitleReplaced("a\\u2029b"), "invalid_text", "$.title", "title U+2029");

    const unsigned bidi[] = {0x061C, 0x200E, 0x200F, 0x202A, 0x202B, 0x202C, 0x202D, 0x202E,
                             0x2066, 0x2067, 0x2068, 0x2069};
    for (unsigned cp : bidi) {
        const std::string label = "bidi U+" + std::to_string(cp);
        ExpectBad(Api::Group, TitleReplaced("a" + UnicodeEscape(cp) + "b"), "invalid_text", "$.title",
                  label.c_str());
    }
    ExpectBad(Api::Group, TitleReplaced(Repeat("x", 65)), "text_too_long", "$.title", "title 65 ascii");
    ExpectBad(Api::Group, TitleReplaced(Repeat("\\ud83d\\ude00", 65)), "text_too_long", "$.title",
              "title 65 astral scalars");

    // Length check happens before forbidden-character scan, as in Python.
    ExpectBad(Api::Group, TitleReplaced(Repeat("x", 64) + "\\n"), "text_too_long", "$.title",
              "title 65 scalars with newline is too long first");

    ExpectBad(Api::Group, Replace(BaseGroup(), "\"automationName\":\"Fan duty\"", "\"automationName\":\"a\\nb\""),
              "invalid_text", "$.items[0].props.automationName", "automationName newline");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"automationName\":\"Fan duty\"", "\"automationName\":\"a\\tb\""),
              "invalid_text", "$.items[0].props.automationName", "automationName tab");
    ExpectBad(Api::Group,
              Replace(BaseGroup(), "\"automationName\":\"Fan duty\"",
                      "\"automationName\":\"" + Repeat("n", 129) + "\""),
              "text_too_long", "$.items[0].props.automationName", "automationName 129 chars");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"unit\":\"%\"", "\"unit\":\"" + Repeat("u", 33) + "\""),
              "text_too_long", "$.items[0].props.unit", "unit 33 chars");
    ExpectBad(Api::Group,
              Replace(BaseGroup(), "\"automationName\":\"Fan duty\"",
                      "\"automationName\":\"Fan duty\",\"statusText\":\"" + Repeat("s", 33) + "\""),
              "text_too_long", "$.items[0].props.statusText", "statusText 33 chars");
    ExpectBad(Api::Group,
              Replace(BaseGroup(), "\"automationName\":\"Fan duty\"",
                      "\"automationName\":\"Fan duty\",\"statusText\":\"a\\u202eb\""),
              "invalid_text", "$.items[0].props.statusText", "statusText bidi");

    const char* badErrorCodes[] = {"", "BAD", "Bad code", "-bad", "1bad", "bad code", "bad/code"};
    for (const char* ec : badErrorCodes) {
        const std::string raw = Replace(BaseGroup(), "\"automationName\":\"Fan duty\"",
                                        std::string("\"automationName\":\"Fan duty\",\"errorCode\":\"") + ec + "\"");
        ExpectBad(Api::Group, raw, "invalid_text", "$.items[0].props.errorCode", "bad errorCode pattern");
    }
    ExpectBad(Api::Group,
              Replace(BaseGroup(), "\"automationName\":\"Fan duty\"",
                      "\"automationName\":\"Fan duty\",\"errorCode\":\"" + Repeat("e", 33) + "\""),
              "invalid_text", "$.items[0].props.errorCode", "errorCode 33 chars");
    ExpectBad(Api::Group,
              Replace(BaseGroup(), "\"automationName\":\"Fan duty\"",
                      "\"automationName\":\"Fan duty\",\"errorCode\":5"),
              "invalid_text", "$.items[0].props.errorCode", "errorCode non-string is invalid_text");

    // v4.text multiline allows LF only; CR, CRLF, TAB, controls and bidi fail.
    auto textGroup = [](const std::string& props) {
        return BaseGroupWith("v4.info_row", IconItem() + "," + TextItem("t", "text", props));
    };
    ExpectBad(Api::Group, textGroup(R"J({"text":"a\rb"})J"), "invalid_text", "$.items[1].props.text",
              "v4.text CR rejected");
    ExpectBad(Api::Group, textGroup(R"J({"text":"a\r\nb"})J"), "invalid_text", "$.items[1].props.text",
              "v4.text CRLF rejected (CR not normalized)");
    ExpectBad(Api::Group, textGroup(R"J({"text":"a\tb"})J"), "invalid_text", "$.items[1].props.text",
              "v4.text TAB rejected");
    ExpectBad(Api::Group, textGroup(R"J({"text":"a\u202eb"})J"), "invalid_text", "$.items[1].props.text",
              "v4.text bidi rejected");
    ExpectBad(Api::Group, textGroup(R"J({"text":"a\ud800b"})J"), "invalid_text", "$.items[1].props.text",
              "v4.text lone surrogate rejected");
    ExpectBad(Api::Group, textGroup("{\"text\":\"" + Repeat("x", 513) + "\"}"), "text_too_long",
              "$.items[1].props.text", "v4.text 513 ascii scalars");
    ExpectBad(Api::Group, textGroup("{\"text\":\"" + Repeat("\\ud83d\\ude00", 513) + "\"}"), "text_too_long",
              "$.items[1].props.text", "v4.text 513 astral scalars");

    // Button label must be non-empty and at most 128 scalars.
    ExpectBad(Api::Group, BaseGroupWith("v4.action_tile", ButtonItem("a", "action", "v4.button", R"J({"label":""})J")),
              "invalid_text", "$.items[0].props.label", "empty label");
    ExpectBad(Api::Group,
              BaseGroupWith("v4.action_tile", ButtonItem("a", "action", "v4.button",
                                                         "{\"label\":\"" + Repeat("L", 129) + "\"}")),
              "text_too_long", "$.items[0].props.label", "label 129 chars");
    ExpectBad(Api::Group,
              BaseGroupWith("v4.action_tile", ButtonItem("a", "action", "v4.button", R"J({"label":"a\nb"})J")),
              "invalid_text", "$.items[0].props.label", "label newline");
}

// ---------------------------------------------------------------------------
// 5. Glyphs, enums, strict bools, required primitive props
// ---------------------------------------------------------------------------
static void TestGlyphEnumAndBool() {
    auto action = [](const std::string& props) { return BaseGroupWith("v4.action_tile", ButtonItem("a", "action", "v4.button", props)); };
    const char* badGlyphs[] = {"\\ue000", "C:\\\\font.ttf", "https://x/y.png", "\\ue9ca\\ue777", "", "A", "\\ue7130"};
    for (const char* g : badGlyphs) {
        ExpectBad(Api::Group, action(std::string("{\"glyph\":\"") + g + "\"}"), "invalid_glyph",
                  "$.items[0].props.glyph", "bad glyph");
    }
    ExpectBad(Api::Group, action(R"J({"glyph":5})J"), "invalid_glyph", "$.items[0].props.glyph",
              "non-string glyph");
    ExpectBad(Api::Group, action(R"J({})J"), "missing_field", "$.items[0].props.label",
              "button missing glyph and label");
    ExpectBad(Api::Group, action(R"J({"glyph":"\ue777","busy":false})J"), "unknown_field",
              "$.items[0].props.busy", "button busy unknown");
    ExpectBad(Api::Group, action(R"J({"glyph":"\ue777","checked":true})J"), "unknown_field",
              "$.items[0].props.checked", "button checked unknown");

    ExpectBad(Api::Group, BaseGroupWith("v4.info_row", IconItem("lead", "lead", R"J({"size":"medium"})J")),
              "missing_field", "$.items[0].props.glyph", "icon missing glyph");
    ExpectBad(Api::Group, BaseGroupWith("v4.info_row", IconItem("lead", "lead", R"J({"glyph":"\ue9ca","size":"huge"})J")),
              "invalid_enum", "$.items[0].props.size", "icon bad size");
    ExpectBad(Api::Group, BaseGroupWith("v4.info_row", IconItem("lead", "lead", R"J({"glyph":"\ue9ca","tone":"loud"})J")),
              "invalid_enum", "$.items[0].props.tone", "icon bad tone");
    ExpectBad(Api::Group, BaseGroupWith("v4.info_row", IconItem("lead", "lead", R"J({"glyph":"\ue9ca","enabled":true})J")),
              "unknown_field", "$.items[0].props.enabled", "icon enabled unknown");

    // Common enum/bool fields.
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"automationName\":\"Fan duty\"",
                                  "\"automationName\":\"Fan duty\",\"status\":\"hacked\""),
              "invalid_enum", "$.items[0].props.status", "bad status enum");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"automationName\":\"Fan duty\"",
                                  "\"automationName\":\"Fan duty\",\"status\":5"),
              "invalid_type", "$.items[0].props.status", "non-string status");
    ExpectBad(Api::Group, BaseGroupWith("v4.action_tile", ButtonItem("a", "action", "v4.button", R"J({"label":"x","variant":"loud"})J")),
              "invalid_enum", "$.items[0].props.variant", "bad variant");
    ExpectBad(Api::Group, BaseGroupWith("v4.info_row", IconItem() + "," + TextItem("t", "text", R"J({"text":"x","typography":"h1"})J")),
              "invalid_enum", "$.items[1].props.typography", "bad typography");
    ExpectBad(Api::Group, BaseGroupWith("v4.info_row", IconItem() + "," + TextItem("t", "text", R"J({"text":"x","tone":"loud"})J")),
              "invalid_enum", "$.items[1].props.tone", "bad text tone");

    ExpectBad(Api::Group, Replace(BaseGroup(), "\"enabled\":true", "\"enabled\":1"), "invalid_type",
              "$.items[0].props.enabled", "bool enabled=1");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"visible\":true", "\"visible\":\"true\""), "invalid_type",
              "$.items[0].props.visible", "bool visible string");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"busy\":false", "\"busy\":0"), "invalid_type",
              "$.items[0].props.busy", "bool busy=0");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"showValue\":true", "\"showValue\":1"), "invalid_type",
              "$.items[0].props.showValue", "bool showValue=1");
    ExpectBad(Api::Group,
              BaseGroupWith("v4.split_tile",
                            ButtonItem("a", "action", "v4.split_state_button",
                                       R"J({"label":"x","moreGlyph":"\ue777","moreEnabled":"yes"})J")),
              "invalid_type", "$.items[0].props.moreEnabled", "non-bool moreEnabled");
    ExpectBad(Api::Group,
              BaseGroupWith("v4.split_tile",
                            ButtonItem("a", "action", "v4.split_state_button",
                                       R"J({"label":"x","moreGlyph":"\ue000"})J")),
              "invalid_glyph", "$.items[0].props.moreGlyph", "bad moreGlyph");

    // v4.text fields.
    auto textGroup = [](const std::string& props) {
        return BaseGroupWith("v4.info_row", IconItem() + "," + TextItem("t", "text", props));
    };
    ExpectBad(Api::Group, textGroup(R"J({})J"), "missing_field", "$.items[1].props.text", "text missing text");
    ExpectBad(Api::Group, textGroup(R"J({"text":5})J"), "invalid_type", "$.items[1].props.text",
              "text non-string");
    const char* badMaxLines[] = {"0", "4", "-1", "1.0", "true", "\"2\""};
    for (const char* ml : badMaxLines) {
        ExpectBad(Api::Group, textGroup(std::string(R"J({"text":"x","maxLines":)J") + ml + "}"), "invalid_number",
                  "$.items[1].props.maxLines", "bad maxLines");
    }
    for (const char* ml : {"1", "2", "3"}) {
        ExpectOk(Api::Group, textGroup(std::string(R"J({"text":"x","maxLines":)J") + ml + "}"), "valid maxLines");
    }
    ExpectBad(Api::Group,
              BaseGroupWith("v4.info_row",
                            IconItem() + "," + TextItem("t", "text", R"J({"text":"x","glyph":"\ue777"})J")),
              "unknown_field", "$.items[1].props.glyph", "text glyph unknown");

    // Trailing mode/required checks.
    auto trailingGroup = [](const std::string& props) {
        return BaseGroupWith("v4.slider_row", SliderItem() + "," + TrailingItem("trail", "trail", props));
    };
    ExpectBad(Api::Group, trailingGroup(R"J({"glyph":"\ue777"})J"), "missing_field",
              "$.items[1].props.mode", "trailing missing mode");
    ExpectBad(Api::Group, trailingGroup(R"J({"mode":"press","glyph":"\ue777"})J"), "invalid_enum",
              "$.items[1].props.mode", "trailing bad mode");
    ExpectBad(Api::Group, trailingGroup(R"J({"mode":5,"glyph":"\ue777"})J"), "invalid_type",
              "$.items[1].props.mode", "trailing non-string mode");
    ExpectBad(Api::Group, trailingGroup(R"J({"mode":"toggle","glyph":"\ue777"})J"), "missing_field",
              "$.items[1].props.checked", "trailing toggle missing checked");
    ExpectBad(Api::Group, trailingGroup(R"J({"mode":"toggle","checked":1,"glyph":"\ue777"})J"), "invalid_type",
              "$.items[1].props.checked", "trailing checked non-bool");
    ExpectBad(Api::Group, trailingGroup(R"J({"mode":"click","checked":false,"glyph":"\ue777"})J"), "unknown_field",
              "$.items[1].props.checked", "trailing click with checked");
    ExpectBad(Api::Group, trailingGroup(R"J({"mode":"toggle","checked":true})J"), "missing_field",
              "$.items[1].props.glyph", "trailing missing glyph");
    ExpectBad(Api::Group, trailingGroup(R"J({"mode":"toggle","checked":true,"glyph":"x"})J"), "invalid_glyph",
              "$.items[1].props.glyph", "trailing bad glyph");
}

// ---------------------------------------------------------------------------
// 6. Slider numeric bounds and quantization
// ---------------------------------------------------------------------------
static void TestSliderNumbers() {
    ExpectBad(Api::Group, PropsWith(R"J({"max":100,"step":5,"value":40})J"), "missing_field",
              "$.items[0].props.min", "slider missing min");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"step":5,"value":40})J"), "missing_field",
              "$.items[0].props.max", "slider missing max");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":100,"value":40})J"), "missing_field",
              "$.items[0].props.step", "slider missing step");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":100,"step":5})J"), "missing_field",
              "$.items[0].props.value", "slider missing value");
    ExpectBad(Api::Group, PropsWith(R"J({"max":100,"step":5,"value":40,"min":"0"})J"), "invalid_number",
              "$.items[0].props.min", "slider min string");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":true,"step":5,"value":40})J"), "invalid_number",
              "$.items[0].props.max", "slider max bool");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":100,"step":null,"value":40})J"), "invalid_number",
              "$.items[0].props.step", "slider step null");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":100,"step":5,"value":false})J"), "invalid_number",
              "$.items[0].props.value", "slider value bool");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":100,"step":5,"value":1e999})J"), "invalid_number",
              "$.items[0].props.value", "slider overflow exponent");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":100,"step":5,"value":1000000000000000000000000000000})J"),
              "invalid_number", "$.items[0].props.value", "slider huge integer");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":100,"step":5,"value":1000000001})J"), "invalid_number",
              "$.items[0].props.value", "slider abs > 1e9");
    ExpectBad(Api::Group, PropsWith(R"J({"min":-1000000001,"max":100,"step":5,"value":0})J"), "invalid_number",
              "$.items[0].props.min", "slider min < -1e9");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":100,"step":5,"value":NaN})J"), "non_finite_number",
              "$", "slider NaN");

    ExpectBad(Api::Group, PropsWith(R"J({"min":100,"max":100,"step":5,"value":40})J"), "value_out_of_range",
              "$.items[0].props", "slider min == max");
    ExpectBad(Api::Group, PropsWith(R"J({"min":100,"max":0,"step":5,"value":40})J"), "value_out_of_range",
              "$.items[0].props", "slider min > max");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":100,"step":0,"value":40})J"), "value_out_of_range",
              "$.items[0].props", "slider step zero");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":100,"step":-5,"value":40})J"), "value_out_of_range",
              "$.items[0].props", "slider step negative");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":100,"step":5,"value":101})J"), "value_out_of_range",
              "$.items[0].props.value", "slider value above max");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":100,"step":5,"value":-1})J"), "value_out_of_range",
              "$.items[0].props.value", "slider value below min");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":100,"step":5,"value":42})J"), "not_quantized",
              "$.items[0].props.value", "slider not quantized");
    ExpectBad(Api::Group, PropsWith(R"J({"min":0,"max":1,"step":0.1,"value":0.30000001})J"), "not_quantized",
              "$.items[0].props.value", "slider outside quantization tolerance");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"showValue\":true", "\"showValue\":1"), "invalid_type",
              "$.items[0].props.showValue", "slider showValue non-bool");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"unit\":\"%\"", "\"unit\":5"), "invalid_type",
              "$.items[0].props.unit", "slider unit non-string");

    // Missing numeric fields are checked before numeric type validation.
    ExpectBad(Api::Group, PropsWith(R"J({"min":"bad"})J"), "missing_field", "$.items[0].props.max",
              "missing max wins over invalid min");
}

// ---------------------------------------------------------------------------
// 7. Templates, slots, kinds, duplicates and cardinality
// ---------------------------------------------------------------------------
static void TestTemplatesSlotsKinds() {
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"v4.slider_row\"", "\"v4.evil\""), "unknown_template",
              "$.template", "unknown template");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"v4.slider_row\"", "5"), "unknown_template", "$.template",
              "non-string template");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"slot\":\"main\"", "\"slot\":\"Bad\""), "invalid_slot",
              "$.items[0].slot", "invalid slot regex");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"slot\":\"main\"", "\"slot\":\"oops\""), "unknown_slot",
              "$.items[0].slot", "unknown slot");
    ExpectBad(Api::Group, BaseGroupWith("v4.slider_row", SliderItem("duty", "main") + "," + SliderItem("duty2", "main")),
              "duplicate_slot", "$.items[1].slot", "duplicate slot distinct ids");
    ExpectBad(Api::Group, BaseGroupWith("v4.slider_row", SliderItem("x", "main") + "," + IconItem("x", "lead")),
              "duplicate_id", "$.items[1].id", "duplicate item id");
    ExpectBad(Api::Group, BaseGroupWith("v4.slider_row", IconItem("lead", "main")), "invalid_kind",
              "$.items[0].kind", "icon kind on main slot");
    ExpectBad(Api::Group, BaseGroupWith("v4.action_tile", SliderItem("a", "action")), "invalid_kind",
              "$.items[0].kind", "slider kind on action slot");
    ExpectBad(Api::Group, BaseGroupWith("v4.slider_row", IconItem("lead", "main", R"J({"size":"medium"})J")),
              "missing_field", "$.items[0].props.glyph", "props validation precedes slot kind check");

    // Remove the state item cleanly to trigger missing required state slot.
    ExpectBad(Api::Group, BaseGroupWith("v4.slider_with_state", SliderItem()), "missing_slot",
              "$.items.state", "missing required state slot");
    ExpectBad(Api::Group, BaseGroupWith("v4.slider_with_state", ButtonItem("auto", "state", "v4.state_button", R"J({"label":"Auto"})J")),
              "missing_slot", "$.items.main", "missing required main slot");
    ExpectBad(Api::Group, BaseGroupWith("v4.action_tile", IconItem("badge", "badge")), "missing_slot",
              "$.items.action", "action_tile missing required action");
    ExpectBad(Api::Group,
              BaseGroupWith("v4.split_tile",
                            ButtonItem("b", "action", "v4.button", R"J({"label":"B"})J")),
              "invalid_kind", "$.items[0].kind", "split_tile rejects plain button");
    ExpectBad(Api::Group, BaseGroupWith("v4.info_row", IconItem()), "missing_slot", "$.items.text",
              "info_row missing required text");
    ExpectBad(Api::Group, BaseGroupWith("v4.info_row", TextItem("t", "text", R"J({"text":"x"})J")),
              "missing_slot", "$.items.lead", "info_row missing required lead");
    ExpectBad(Api::Group, BaseGroupWith("v4.info_row", ButtonItem("a", "action")), "missing_slot",
              "$.items.lead", "info_row missing both required reports lead");
    ExpectBad(Api::Group,
              BaseGroupWith("v4.info_row",
                            IconItem() + "," + TextItem("t", "text", R"J({"text":"x"})J") + "," +
                                TextItem("u", "action", R"J({"text":"y"})J")),
              "invalid_kind", "$.items[2].kind", "info_row action only allows button");

    ExpectBad(Api::Group, BaseGroupWith("v4.slider_row", ""), "too_many_items", "$.items", "empty items");
    ExpectBad(Api::Group,
              BaseGroupWith("v4.slider_row",
                            SliderItem() + "," + IconItem("l1") + "," + IconItem("l2") + "," +
                                IconItem("l3") + "," + IconItem("l4") + "," + IconItem("l5")),
              "too_many_items", "$.items", "six items");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"items\":[" + SliderItem() + "]", "\"items\":{}"),
              "too_many_items", "$.items", "items object instead of array");
    ExpectBad(Api::Group, Replace(BaseGroup(), "\"items\":[" + SliderItem() + "]", "\"items\":\"x\""),
              "too_many_items", "$.items", "items string instead of array");
}

// ---------------------------------------------------------------------------
// 8. Groups model frame
// ---------------------------------------------------------------------------
static void TestGroupsModel() {
    ExpectOk(Api::Groups, "[]", "empty groups array");
    ExpectOk(Api::Groups, "[" + BaseGroup() + "]", "one group array");
    ExpectOk(Api::Groups, "[" + BaseGroup() + "," + Replace(BaseGroup(), "\"fan\"", "\"fan2\"") + "]",
             "two unique groups");
    ExpectBad(Api::Groups, "{}", "too_many_groups", "$.groups", "groups non-array");
    ExpectBad(Api::Groups, "\"x\"", "too_many_groups", "$.groups", "groups string");
    ExpectBad(Api::Groups, "[" + BaseGroup() + "," + BaseGroup() + "]", "duplicate_id", "$.groups[1].id",
              "duplicate group id");
    ExpectBad(Api::Groups,
              "[" + BaseGroup() + "," + TitleReplaced("a\\nb") + "]", "invalid_text", "$.title",
              "group error path is rooted at $ (Python validate_groups parity)");
    ExpectBad(Api::Groups, PadTo("[" + BaseGroup() + "]", kControlV4MaxFrameBytes + 1), "frame_too_large", "$",
              "groups frame too large");

    std::string sixtyFour;
    for (int i = 0; i < 64; ++i) {
        if (i) sixtyFour += ",";
        sixtyFour += GroupJson("g" + std::to_string(i), "Fan control", "v4.slider_row", SliderItem());
    }
    ExpectOk(Api::Groups, "[" + sixtyFour + "]", "64 unique groups");
    ExpectBad(Api::Groups, "[" + sixtyFour + "," + GroupJson("g64", "Fan control", "v4.slider_row", SliderItem()) + "]",
              "too_many_groups", "$.groups", "65 groups");
}

// ---------------------------------------------------------------------------
// 9. Standard events
// ---------------------------------------------------------------------------
static void TestEvents() {
    ExpectBad(Api::Event, "[]", "invalid_type", "$", "event non-object");
    ExpectBad(Api::Event, "{}", "invalid_enum", "$.type", "event missing type");
    ExpectBad(Api::Event, Replace(ClickEvent(), "\"type\":\"click\"", "\"type\":5"), "invalid_enum", "$.type",
              "event non-string type");
    ExpectBad(Api::Event, Replace(ClickEvent(), "\"click\"", "\"script\""), "invalid_enum", "$.type",
              "event unknown type");

    ExpectBad(Api::Event, Replace(ToggleEvent(), "\"value\":true", "\"value\":1"), "invalid_type", "$.value",
              "toggle int value");
    ExpectBad(Api::Event, Replace(ToggleEvent(), ",\"value\":true", ""), "missing_field", "$.value",
              "toggle missing value");
    ExpectBad(Api::Event, Replace(ClickEvent(), "\"opId\":\"1:2\"", "\"opId\":\"1:2\",\"value\":true"),
              "unknown_field", "$.value", "click extra value");
    ExpectBad(Api::Event, Replace(MoreEvent(), "\"opId\":\"1:2\"", "\"opId\":\"1:2\",\"value\":true"),
              "unknown_field", "$.value", "more extra value");
    ExpectBad(Api::Event, Replace(ChangeEvent(), "\"gestureId\":\"g1\"", "\"gestureId\":\"g1\",\"opId\":\"1:2\""),
              "unknown_field", "$.opId", "change opId forbidden");
    ExpectBad(Api::Event, Replace(ChangeEvent(), ",\"gestureId\":\"g1\"", ""), "missing_field", "$.gestureId",
              "change missing gestureId");
    ExpectBad(Api::Event, Replace(CommitEvent(), ",\"opId\":\"1:3\"", ""), "missing_field", "$.opId",
              "commit missing opId");
    ExpectBad(Api::Event, Replace(CommitEvent(), ",\"gestureId\":\"g1\"", ""), "missing_field", "$.gestureId",
              "commit missing gestureId");
    ExpectBad(Api::Event, Replace(ClickEvent(), ",\"opId\":\"1:2\"", ""), "missing_field", "$.opId",
              "click missing opId");
    ExpectBad(Api::Event, Replace(ToggleEvent(), ",\"opId\":\"1:2\"", ""), "missing_field", "$.opId",
              "toggle missing opId");
    ExpectBad(Api::Event, Replace(ClickEvent(), "\"opId\":\"1:2\"", "\"opId\":\"1:2\",\"script\":\"x\""),
              "unknown_field", "$.script", "click extra script");

    ExpectBad(Api::Event, Replace(ClickEvent(), "\"groupId\":\"fan\"", "\"groupId\":\"Bad\""), "invalid_id",
              "$.groupId", "event bad groupId");
    ExpectBad(Api::Event, Replace(ClickEvent(), "\"itemId\":\"reset\"", "\"itemId\":\"Bad\""), "invalid_id",
              "$.itemId", "event bad itemId");
    ExpectBad(Api::Event, Replace(ClickEvent(), "\"opId\":\"1:2\"", "\"opId\":\"bad id\""), "invalid_text",
              "$.opId", "event bad opId");
    ExpectBad(Api::Event, Replace(ClickEvent(), "\"opId\":\"1:2\"", "\"opId\":\"" + Repeat("o", 65) + "\""),
              "invalid_text", "$.opId", "event opId 65 chars");
    ExpectBad(Api::Event, Replace(ChangeEvent(), "\"gestureId\":\"g1\"", "\"gestureId\":\"bad id\""),
              "invalid_text", "$.gestureId", "event bad gestureId");
    ExpectBad(Api::Event, Replace(ChangeEvent(), "\"gestureId\":\"g1\"", "\"gestureId\":\"" + Repeat("g", 65) + "\""),
              "invalid_text", "$.gestureId", "event gestureId 65 chars");

    ExpectBad(Api::Event, Replace(ClickEvent(), "\"schemaVersion\":4", "\"schemaVersion\":3"), "invalid_version",
              "$.schemaVersion", "event schema 3");
    ExpectBad(Api::Event, Replace(ClickEvent(), "\"schemaVersion\":4", "\"schemaVersion\":4.0"), "invalid_version",
              "$.schemaVersion", "event schema float");
    ExpectBad(Api::Event, Replace(ClickEvent(), "\"schemaVersion\":4", "\"schemaVersion\":true"), "invalid_version",
              "$.schemaVersion", "event schema bool");
    ExpectBad(Api::Event, Replace(ClickEvent(), "\"schemaVersion\":4", "\"schemaVersion\":\"4\""), "invalid_version",
              "$.schemaVersion", "event schema string");

    ExpectBad(Api::Event, Replace(ChangeEvent(), "\"value\":35.5", "\"value\":true"), "invalid_number", "$.value",
              "change bool value");
    ExpectBad(Api::Event, Replace(ChangeEvent(), "\"value\":35.5", "\"value\":\"35\""), "invalid_number", "$.value",
              "change string value");
    ExpectBad(Api::Event, Replace(CommitEvent(), "\"value\":40", "\"value\":1000000001"), "invalid_number",
              "$.value", "commit value > 1e9");
    ExpectBad(Api::Event, Replace(ChangeEvent(), "\"value\":35.5", "\"value\":NaN"), "non_finite_number", "$",
              "change NaN");
    ExpectBad(Api::Event, Replace(ClickEvent(), "\"itemId\":\"reset\"", "\"itemId\":\"reset\",\"itemId\":\"x\""),
              "duplicate_key", "$.itemId", "event duplicate key");
    ExpectBad(Api::Event, PadTo(ClickEvent(), kControlV4MaxFrameBytes + 1), "frame_too_large", "$",
              "event frame too large");
}

// ---------------------------------------------------------------------------
// 10. Catalog closed schema
// ---------------------------------------------------------------------------
static void TestCatalog() {
    ExpectBad(Api::Catalog, "[]", "invalid_type", "$", "catalog root array");
    ExpectBad(Api::Catalog, R"J({"schemaVersion":4,"catalogVersion":"v","primitives":{},"templates":{},"xaml":"<x/>"})J",
              "unknown_field", "$.xaml", "catalog unknown root field");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"schemaVersion\":4,", ""), "missing_field",
              "$.schemaVersion", "catalog missing schemaVersion");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), ",\"templates\":", ",\"templatess\":"),
              "missing_field", "$.templates", "catalog missing templates with unknown");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"schemaVersion\":4", "\"schemaVersion\":3"),
              "invalid_version", "$.schemaVersion", "catalog schema 3");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"schemaVersion\":4", "\"schemaVersion\":4.0"),
              "invalid_version", "$.schemaVersion", "catalog schema float");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"schemaVersion\":4", "\"schemaVersion\":true"),
              "invalid_version", "$.schemaVersion", "catalog schema bool");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"2026.12.27.1\"", "\"\""), "invalid_text",
              "$.catalogVersion", "catalogVersion empty");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"2026.12.27.1\"", "\"a\\nb\""), "invalid_text",
              "$.catalogVersion", "catalogVersion newline");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"2026.12.27.1\"", "\"" + Repeat("v", 65) + "\""),
              "text_too_long", "$.catalogVersion", "catalogVersion 65 chars");

    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"primitives\":{\"v4.slider\":{\"kernel\":\"slider\"},\"v4.icon\":{\"kernel\":\"icon\"}}", "\"primitives\":{}"),
              "invalid_catalog", "$.primitives", "empty primitives");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"primitives\":{\"v4.slider\":{\"kernel\":\"slider\"},\"v4.icon\":{\"kernel\":\"icon\"}}", "\"primitives\":[]"),
              "invalid_catalog", "$.primitives", "primitives non-object");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"templates\":{\"v4.slider_row\":{\"slots\":[{\"slot\":\"main\",\"primitive\":[\"v4.slider\"],\"required\":true},{\"slot\":\"lead\",\"primitive\":[\"v4.icon\"],\"required\":false}]}}", "\"templates\":{}"),
              "invalid_catalog", "$.templates", "empty templates");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"templates\":{\"v4.slider_row\":{\"slots\":[{\"slot\":\"main\",\"primitive\":[\"v4.slider\"],\"required\":true},{\"slot\":\"lead\",\"primitive\":[\"v4.icon\"],\"required\":false}]}}", "\"templates\":[]"),
              "invalid_catalog", "$.templates", "templates non-object");

    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"v4.icon\":{\"kernel\":\"icon\"}", "\"v4.icon\":{\"kernel\":\"icon\"},\"v4.evil\":{\"kernel\":\"evil\"}"),
              "unknown_primitive", "$.primitives.v4.evil", "unknown primitive");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"v4.icon\":{\"kernel\":\"icon\"}", "\"v4.icon\":[]"),
              "invalid_type", "$.primitives.v4.icon", "primitive body non-object");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"v4.icon\":{\"kernel\":\"icon\"}", "\"v4.icon\":{}"),
              "missing_field", "$.primitives.v4.icon.kernel", "primitive missing kernel");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"v4.icon\":{\"kernel\":\"icon\"}", "\"v4.icon\":{\"kernel\":\"slider\"}"),
              "invalid_kind", "$.primitives.v4.icon.kernel", "primitive kernel mismatch");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"v4.icon\":{\"kernel\":\"icon\"}", "\"v4.icon\":{\"kernel\":5}"),
              "invalid_kind", "$.primitives.v4.icon.kernel", "primitive kernel non-string");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"v4.icon\":{\"kernel\":\"icon\"}", "\"v4.icon\":{\"kernel\":\"icon\",\"style\":\"x\"}"),
              "unknown_field", "$.primitives.v4.icon.style", "primitive extra field");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"v4.icon\":{\"kernel\":\"icon\"}", "\"v4.icon\":{\"style\":\"x\"}"),
              "missing_field", "$.primitives.v4.icon.kernel", "primitive missing before unknown");

    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"v4.slider_row\":", R"J("v4.evil":{"slots":[]},"v4.slider_row":)J"),
              "unknown_template", "$.templates.v4.evil", "unknown template");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"v4.slider_row\":{\"slots\":", "\"v4.slider_row\":{\"x\":1,\"slots\":"),
              "unknown_field", "$.templates.v4.slider_row.x", "template extra field");
    ExpectBad(Api::Catalog,
              Replace(BaseCatalog(),
                      R"J("v4.slider_row":{"slots":[{"slot":"main","primitive":["v4.slider"],"required":true},{"slot":"lead","primitive":["v4.icon"],"required":false}]})J",
                      R"J("v4.slider_row":{})J"),
              "missing_field", "$.templates.v4.slider_row.slots", "template missing slots");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"v4.slider_row\":{\"slots\":[{\"slot\":\"main\",\"primitive\":[\"v4.slider\"],\"required\":true},{\"slot\":\"lead\",\"primitive\":[\"v4.icon\"],\"required\":false}]}", "\"v4.slider_row\":{\"slots\":{}}"),
              "invalid_catalog", "$.templates.v4.slider_row.slots", "template slots non-array");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"v4.slider_row\":{\"slots\":[{\"slot\":\"main\",\"primitive\":[\"v4.slider\"],\"required\":true},{\"slot\":\"lead\",\"primitive\":[\"v4.icon\"],\"required\":false}]}", "\"v4.slider_row\":{\"slots\":[{\"slot\":\"main\",\"primitive\":[\"v4.slider\"],\"required\":true},{\"slot\":\"main\",\"primitive\":[\"v4.slider\"],\"required\":true},{\"slot\":\"lead\",\"primitive\":[\"v4.icon\"],\"required\":false},{\"slot\":\"lead\",\"primitive\":[\"v4.icon\"],\"required\":false},{\"slot\":\"value\",\"primitive\":[\"v4.text\"],\"required\":false},{\"slot\":\"value\",\"primitive\":[\"v4.text\"],\"required\":false}]}"),
              "invalid_catalog", "$.templates.v4.slider_row.slots", "template >5 slots");

    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"slot\":\"lead\"", "\"slot\":\"oops\""),
              "unknown_slot", "$.templates.v4.slider_row.slots[1].slot", "catalog unknown slot");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"slot\":\"lead\"", "\"slot\":5"),
              "unknown_slot", "$.templates.v4.slider_row.slots[1].slot", "catalog non-string slot");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"slot\":\"lead\",\"primitive\":[\"v4.icon\"],\"required\":false", "\"slot\":\"main\",\"primitive\":[\"v4.slider\"],\"required\":true"),
              "duplicate_slot", "$.templates.v4.slider_row.slots[1].slot", "catalog duplicate slot");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "{\"slot\":\"lead\",\"primitive\":[\"v4.icon\"],\"required\":false}", "\"x\""),
              "invalid_type", "$.templates.v4.slider_row.slots[1]", "catalog slot entry non-object");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"slot\":\"lead\",\"primitive\":[\"v4.icon\"],\"required\":false", "\"slot\":\"lead\",\"primitive\":[\"v4.icon\"],\"extra\":1,\"required\":false"),
              "unknown_field", "$.templates.v4.slider_row.slots[1].extra", "catalog slot extra field");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"required\":false", "\"required\":\"false\""),
              "invalid_type", "$.templates.v4.slider_row.slots[1].required", "catalog required non-bool");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"slot\":\"main\",\"primitive\":[\"v4.slider\"],\"required\":true", "\"slot\":\"main\",\"primitive\":[\"v4.slider\"],\"required\":false"),
              "invalid_catalog", "$.templates.v4.slider_row.slots[0].required", "catalog required mismatch");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"primitive\":[\"v4.icon\"]", "\"primitive\":[]"),
              "invalid_catalog", "$.templates.v4.slider_row.slots[1].primitive", "catalog primitive list empty");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"primitive\":[\"v4.icon\"]", "\"primitive\":{}"),
              "invalid_catalog", "$.templates.v4.slider_row.slots[1].primitive", "catalog primitive list non-array");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"primitive\":[\"v4.icon\"]", "\"primitive\":[\"v4.slider\"]"),
              "unknown_primitive", "$.templates.v4.slider_row.slots[1].primitive[0]", "catalog slot primitive not allowed");
    // Missing required main slot specifically (provide only lead).
    ExpectBad(Api::Catalog,
              R"J({"schemaVersion":4,"catalogVersion":"v","primitives":{"v4.icon":{"kernel":"icon"}},"templates":{"v4.slider_row":{"slots":[{"slot":"lead","primitive":["v4.icon"],"required":false}]}}})J",
              "missing_slot", "$.templates.v4.slider_row.slots.main", "catalog missing compiled required slot");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"slot\":\"lead\",\"primitive\":[\"v4.icon\"]", "\"slot\":\"lead\",\"primitive\":[5]"),
              "unknown_primitive", "$.templates.v4.slider_row.slots[1].primitive[0]", "catalog non-string primitive entry");

    // Full action_tile accepts both button kinds in the compiled allowlist.
    ExpectOk(Api::Catalog,
             R"J({"schemaVersion":4,"catalogVersion":"v","primitives":{"v4.button":{"kernel":"button"},"v4.state_button":{"kernel":"state_button"}},"templates":{"v4.action_tile":{"slots":[{"slot":"action","primitive":["v4.button","v4.state_button"],"required":true}]}}})J",
             "catalog action_tile both primitive kinds");
    ExpectBad(Api::Catalog,
             R"J({"schemaVersion":4,"catalogVersion":"v","primitives":{"v4.button":{"kernel":"button"}},"templates":{"v4.action_tile":{"slots":[{"slot":"action","primitive":["v4.button","v4.icon"],"required":true}]}}})J",
             "unknown_primitive", "$.templates.v4.action_tile.slots[0].primitive[1]", "catalog action disallowed icon");

    // Count limits: 128/64 accepted; 129/65 fail before per-entry lookup.
    std::string prim129 = "\"v4.slider\":{\"kernel\":\"slider\"}";
    for (int i = 1; i < 129; ++i) prim129 += ",\"p" + std::to_string(i) + "\":{\"kernel\":\"icon\"}";
    const std::string catPrim129 = R"J({"schemaVersion":4,"catalogVersion":"v","primitives":{)J" + prim129 + R"J(},"templates":{"v4.slider_row":{"slots":[{"slot":"main","primitive":["v4.slider"],"required":true}]}}})J";
    ExpectBad(Api::Catalog, catPrim129, "invalid_catalog", "$.primitives", "129 primitives");
    std::string prim128 = "\"v4.slider\":{\"kernel\":\"slider\"}";
    for (int i = 1; i < 128; ++i) prim128 += ",\"p" + std::to_string(i) + "\":{\"kernel\":\"icon\"}";
    const std::string catPrim128 = R"J({"schemaVersion":4,"catalogVersion":"v","primitives":{)J" + prim128 + R"J(},"templates":{"v4.slider_row":{"slots":[{"slot":"main","primitive":["v4.slider"],"required":true}]}}})J";
    ExpectBad(Api::Catalog, catPrim128, "unknown_primitive", "$.primitives.p1", "128 primitives pass count then unknown");

    std::string tpl65 = "\"v4.slider_row\":{\"slots\":[{\"slot\":\"main\",\"primitive\":[\"v4.slider\"],\"required\":true}]}";
    for (int i = 1; i < 65; ++i) tpl65 += ",\"t" + std::to_string(i) + "\":{\"slots\":[]}";
    const std::string catTpl65 = R"J({"schemaVersion":4,"catalogVersion":"v","primitives":{"v4.slider":{"kernel":"slider"}},"templates":{)J" + tpl65 + "}}";
    ExpectBad(Api::Catalog, catTpl65, "invalid_catalog", "$.templates", "65 templates");
    std::string tpl64 = "\"v4.slider_row\":{\"slots\":[{\"slot\":\"main\",\"primitive\":[\"v4.slider\"],\"required\":true}]}";
    for (int i = 1; i < 64; ++i) tpl64 += ",\"t" + std::to_string(i) + "\":{\"slots\":[]}";
    const std::string catTpl64 = R"J({"schemaVersion":4,"catalogVersion":"v","primitives":{"v4.slider":{"kernel":"slider"}},"templates":{)J" + tpl64 + "}}";
    ExpectBad(Api::Catalog, catTpl64, "unknown_template", "$.templates.t1", "64 templates pass count then unknown");

    // Strict JSON inside catalog too.
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"catalogVersion\":\"2026.12.27.1\",", "\"catalogVersion\":\"2026.12.27.1\",\"catalogVersion\":\"x\","),
              "duplicate_key", "$.catalogVersion", "catalog duplicate key");
    ExpectBad(Api::Catalog, Replace(BaseCatalog(), "\"schemaVersion\":4", "\"schemaVersion\":NaN"),
              "non_finite_number", "$", "catalog NaN");
}

// ---------------------------------------------------------------------------
// 11. Shared fixture (catalog, 8 validGroups, 42 invalidGroups, 5 validEvents,
//     8 invalidEvents)
// ---------------------------------------------------------------------------
struct FNode {
    enum class Kind { Other, Object, Array, String };
    Kind kind = Kind::Other;
    std::string raw;
    std::string str;
    std::vector<std::string> keys;
    std::vector<FNode> values;

    const FNode* Get(const std::string& key) const {
        if (kind != Kind::Object) return nullptr;
        for (size_t i = 0; i < keys.size(); ++i) {
            if (keys[i] == key) return &values[i];
        }
        return nullptr;
    }
};

class FixtureReader {
public:
    explicit FixtureReader(std::string_view text) : t_(text) {}
    FNode Parse() {
        Skip();
        return Value();
    }

private:
    std::string_view t_;
    size_t p_ = 0;

    void Skip() {
        while (p_ < t_.size() && (t_[p_] == ' ' || t_[p_] == '\t' || t_[p_] == '\n' || t_[p_] == '\r')) ++p_;
    }
    bool Take(char c) {
        if (p_ < t_.size() && t_[p_] == c) {
            ++p_;
            return true;
        }
        return false;
    }
    static int Hex(char c) {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    }
    static void AppendCp(std::string& out, unsigned cp) {
        if (cp <= 0x7F) {
            out.push_back(static_cast<char>(cp));
        } else if (cp <= 0x7FF) {
            out.push_back(static_cast<char>(0xC0u | (cp >> 6)));
            out.push_back(static_cast<char>(0x80u | (cp & 0x3F)));
        } else if (cp <= 0xFFFF) {
            out.push_back(static_cast<char>(0xE0u | (cp >> 12)));
            out.push_back(static_cast<char>(0x80u | ((cp >> 6) & 0x3F)));
            out.push_back(static_cast<char>(0x80u | (cp & 0x3F)));
        } else {
            out.push_back(static_cast<char>(0xF0u | (cp >> 18)));
            out.push_back(static_cast<char>(0x80u | ((cp >> 12) & 0x3F)));
            out.push_back(static_cast<char>(0x80u | ((cp >> 6) & 0x3F)));
            out.push_back(static_cast<char>(0x80u | (cp & 0x3F)));
        }
    }
    std::string ParseString() {
        if (!Take('"')) return std::string();
        std::string out;
        while (p_ < t_.size()) {
            const char c = t_[p_++];
            if (c == '"') break;
            if (c != '\\' || p_ >= t_.size()) {
                out.push_back(c);
                continue;
            }
            const char e = t_[p_++];
            switch (e) {
                case '"': out.push_back('"'); break;
                case '\\': out.push_back('\\'); break;
                case '/': out.push_back('/'); break;
                case 'b': out.push_back('\b'); break;
                case 'f': out.push_back('\f'); break;
                case 'n': out.push_back('\n'); break;
                case 'r': out.push_back('\r'); break;
                case 't': out.push_back('\t'); break;
                case 'u': {
                    unsigned cp = 0;
                    for (int i = 0; i < 4 && p_ < t_.size(); ++i) {
                        const int h = Hex(t_[p_++]);
                        if (h >= 0) cp = (cp << 4) | static_cast<unsigned>(h);
                    }
                    if (cp >= 0xD800 && cp <= 0xDBFF && p_ + 6 <= t_.size() && t_[p_] == '\\' &&
                        t_[p_ + 1] == 'u') {
                        size_t q = p_ + 2;
                        unsigned lo = 0;
                        for (int i = 0; i < 4; ++i) {
                            const int h = Hex(t_[q++]);
                            if (h >= 0) lo = (lo << 4) | static_cast<unsigned>(h);
                        }
                        if (lo >= 0xDC00 && lo <= 0xDFFF) {
                            p_ = q;
                            cp = 0x10000u + ((cp - 0xD800u) << 10) + (lo - 0xDC00u);
                        }
                    }
                    AppendCp(out, cp);
                    break;
                }
                default: out.push_back(e); break;
            }
        }
        return out;
    }
    FNode Value() {
        Skip();
        FNode n;
        const size_t start = p_;
        if (p_ >= t_.size()) return n;
        if (t_[p_] == '{') {
            ++p_;
            n.kind = FNode::Kind::Object;
            Skip();
            if (!Take('}')) {
                for (;;) {
                    Skip();
                    std::string key = ParseString();
                    Skip();
                    Take(':');
                    FNode v = Value();
                    n.keys.push_back(std::move(key));
                    n.values.push_back(std::move(v));
                    Skip();
                    if (Take('}')) break;
                    Take(',');
                }
            }
        } else if (t_[p_] == '[') {
            ++p_;
            n.kind = FNode::Kind::Array;
            Skip();
            if (!Take(']')) {
                for (;;) {
                    n.values.push_back(Value());
                    Skip();
                    if (Take(']')) break;
                    Take(',');
                }
            }
        } else if (t_[p_] == '"') {
            n.kind = FNode::Kind::String;
            n.str = ParseString();
        } else {
            n.kind = FNode::Kind::Other;
            while (p_ < t_.size()) {
                const char c = t_[p_];
                if (c == ',' || c == ']' || c == '}' || c == ' ' || c == '\t' || c == '\n' || c == '\r') break;
                ++p_;
            }
        }
        n.raw.assign(t_.substr(start, p_ - start));
        return n;
    }
};

static bool ReadAll(const std::filesystem::path& path, std::string& out) {
    std::ifstream in(path, std::ios::binary);
    if (!in) return false;
    out.assign(std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>());
    return in.good() || in.eof();
}

static std::filesystem::path FindSharedFixture() {
    std::error_code ec;
    std::vector<std::filesystem::path> starts;
    starts.push_back(std::filesystem::current_path(ec));
    starts.push_back(std::filesystem::path(__FILE__));
    for (const auto& start : starts) {
        if (start.empty()) continue;
        std::filesystem::path dir = start;
        if (std::filesystem::is_regular_file(dir, ec) ||
            (dir.has_filename() && dir.extension() == ".cpp")) {
            dir = dir.parent_path();
        }
        for (int i = 0; i < 10 && !dir.empty(); ++i) {
            const std::filesystem::path candidates[] = {
                dir / "tests" / "fixtures" / "control_v4_shared.json",
                dir / "fixtures" / "control_v4_shared.json",
            };
            for (const auto& c : candidates) {
                if (std::filesystem::is_regular_file(c, ec)) return c;
            }
            const std::filesystem::path parent = dir.parent_path();
            if (parent == dir) break;
            dir = parent;
        }
    }
    return std::filesystem::path("tests/fixtures/control_v4_shared.json");
}

static void TestSharedFixture() {
    const std::filesystem::path path = FindSharedFixture();
    std::string text;
    CHECK(ReadAll(path, text));
    if (text.empty()) {
        std::printf("FAIL shared fixture not readable at %s\n", path.string().c_str());
        return;
    }
    FixtureReader reader(text);
    const FNode root = reader.Parse();
    CHECK(root.kind == FNode::Kind::Object);
    const FNode* catalog = root.Get("catalog");
    const FNode* validGroups = root.Get("validGroups");
    const FNode* invalidGroups = root.Get("invalidGroups");
    const FNode* validEvents = root.Get("validEvents");
    const FNode* invalidEvents = root.Get("invalidEvents");
    CHECK(catalog && validGroups && invalidGroups && validEvents && invalidEvents);
    if (!catalog || !validGroups || !invalidGroups || !validEvents || !invalidEvents) return;

    ExpectOk(Api::Catalog, catalog->raw, "shared fixture catalog");

    for (size_t i = 0; i < validGroups->values.size(); ++i) {
        const std::string label = "shared validGroups[" + std::to_string(i) + "]";
        ExpectOk(Api::Group, validGroups->values[i].raw, label.c_str());
    }
    int fixtureInvalidGroupMismatches = 0;
    for (size_t i = 0; i < invalidGroups->values.size(); ++i) {
        const FNode& entry = invalidGroups->values[i];
        const FNode* group = entry.Get("group");
        const FNode* code = entry.Get("code");
        const FNode* name = entry.Get("name");
        if (!group || !code || !name) {
            CHECK(false);
            continue;
        }
        const long long before = fails;
        const std::string label = "shared invalidGroups[" + std::to_string(i) + "] " + name->str;
        ExpectBad(Api::Group, group->raw, code->str.c_str(), nullptr, label.c_str());
        if (fails != before) ++fixtureInvalidGroupMismatches;
    }
    for (size_t i = 0; i < validEvents->values.size(); ++i) {
        const std::string label = "shared validEvents[" + std::to_string(i) + "]";
        ExpectOk(Api::Event, validEvents->values[i].raw, label.c_str());
    }
    for (size_t i = 0; i < invalidEvents->values.size(); ++i) {
        const FNode& entry = invalidEvents->values[i];
        const FNode* ev = entry.Get("event");
        const FNode* code = entry.Get("code");
        const FNode* name = entry.Get("name");
        if (!ev || !code || !name) {
            CHECK(false);
            continue;
        }
        const std::string label = "shared invalidEvents[" + std::to_string(i) + "] " + name->str;
        ExpectBad(Api::Event, ev->raw, code->str.c_str(), nullptr, label.c_str());
    }
    std::printf("fixture: catalog=1 validGroups=%zu invalidGroups=%zu validEvents=%zu invalidEvents=%zu mismatches=%d\n",
                validGroups->values.size(), invalidGroups->values.size(), validEvents->values.size(),
                invalidEvents->values.size(), fixtureInvalidGroupMismatches);
}

int main() {
    TestConstants();
    TestValidCore();
    TestSpacer();
    TestJsonStrictness();
    TestGroupFieldsAndIds();
    TestTextAndBidi();
    TestGlyphEnumAndBool();
    TestSliderNumbers();
    TestTemplatesSlotsKinds();
    TestGroupsModel();
    TestEvents();
    TestCatalog();
    TestSharedFixture();
    if (fails == 0) {
        std::printf("v4_control_tests: PASS (%lld checks)\n", checks);
    } else {
        std::printf("v4_control_tests: FAIL count=%d (%lld checks)\n", fails, checks);
    }
    return fails ? 1 : 0;
}
