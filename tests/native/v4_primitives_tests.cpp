// Pure-logic tests for deck_primitives_v4's props parser, slider quantizer,
// value formatter, text checks and generated ids.
//
// The primitive implementation is C++/WinRT, so this console test links the
// implementation object compiled with WCBV4_PRIMITIVES_TESTING and windowsapp.lib.
// Only pure helper functions are called; no XAML runtime is started.
//
// Guest/Windows build example (from the repository root, in a VS dev prompt):
//   cl /nologo /std:c++20 /utf-8 /EHsc /O2 /MD /DWCBV4_PRIMITIVES_TESTING ^
//       /I src\renderer-v2\Hook /c src\renderer-v2\Hook\deck_primitives_v4.cpp ^
//       /Fo:%TEMP%\deck_primitives_v4_test.obj
//   cl /nologo /std:c++20 /utf-8 /EHsc /O2 /MD tests\native\v4_primitives_tests.cpp ^
//       %TEMP%\deck_primitives_v4_test.obj /Fe:%TEMP%\v4_primitives_tests.exe ^
//       /link windowsapp.lib
//   %TEMP%\v4_primitives_tests.exe

#include <cmath>
#include <cstddef>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <string>
#include <string_view>
#include <vector>

#include "../../src/renderer-v2/Hook/deck_v4_theme.h"
#include "../../src/renderer-v2/Hook/deck_custom_tile_theme.h"
#include "../../src/renderer-v2/Hook/deck_v4_wait.h"

namespace wcbv4::detail {

struct PropsTestView {
    bool valid = false;
    bool visible = true;
    bool enabled = true;
    bool busy = false;
    bool checked = false;
    bool has_label = false;
    std::string label;
    bool has_glyph = false;
    std::string glyph;
    std::string variant;
    std::string more_glyph;
    bool more_enabled = true;
    std::string icon_size;
    std::string tone;
    std::string text;
    std::string typography;
    int max_lines = 0;
    double min = 0.0;
    double max = 0.0;
    double step = 0.0;
    double value = 0.0;
    std::string unit;
    bool show_value = true;
    std::string mode;
    std::string automation_name;
    std::string status_text;
};

bool ParsePropsForTest(std::string_view kind, std::string_view raw, PropsTestView* out);
double QuantizeForTest(double min, double max, double step, double raw);
std::string FormatSliderForTest(double value, double step, const std::string& unit);
bool IsIdTokenForTest(std::string_view s);
bool ValidPlainTextForTest(std::string_view s, std::size_t max_scalars, bool allow_empty,
                           bool allow_lf);
std::string BuiltinOpIdForTest();
std::string BuiltinGestureIdForTest();
std::string ActivityDotsForTest();
int CaptureLostDecisionForTest(bool dragging, bool pointer_down, bool still_in_contact,
                               bool dirty, bool interactive);
double SliderKeyboardStepForTest(double step);
bool SliderGesturePointerFromButtonForTest(bool left_button_down);

} // namespace wcbv4::detail

using wcbv4::detail::PropsTestView;

static int g_fails = 0;
static long long g_checks = 0;

#define CHECK(expr)                                                                   \
    do {                                                                              \
        ++g_checks;                                                                   \
        if (!(expr)) {                                                                \
            std::printf("FAIL %s:%d %s\n", __FILE__, __LINE__, #expr);                \
            ++g_fails;                                                                \
        }                                                                             \
    } while (0)

static bool Near(double a, double b) { return std::fabs(a - b) <= 1e-9; }

static bool Accept(std::string_view kind, std::string_view raw, PropsTestView* out = nullptr,
                   const char* label = "") {
    PropsTestView v;
    const bool ok = wcbv4::detail::ParsePropsForTest(kind, raw, &v);
    ++g_checks;
    if (!ok) {
        std::printf("FAIL [%s] expected accept: %s\n", label, std::string(raw).c_str());
        ++g_fails;
    } else if (out) {
        *out = std::move(v);
    }
    return ok;
}

static void Reject(std::string_view kind, std::string_view raw, const char* label = "") {
    PropsTestView v;
    const bool ok = wcbv4::detail::ParsePropsForTest(kind, raw, &v);
    ++g_checks;
    if (ok) {
        std::printf("FAIL [%s] expected reject: %s\n", label, std::string(raw).c_str());
        ++g_fails;
    }
    ++g_checks;
    if (v.valid) {
        std::printf("FAIL [%s] rejected parse left valid view: %s\n", label,
                    std::string(raw).c_str());
        ++g_fails;
    }
}

static void TestButtons() {
    PropsTestView v;
    CHECK(Accept("v4.button", R"({"label":"Fan"})", &v, "button label only"));
    CHECK(v.visible && v.enabled && !v.busy && !v.checked);
    CHECK(v.has_label && v.label == "Fan" && !v.has_glyph);
    CHECK(v.variant == "standard");
    CHECK(v.mode.empty() && v.more_enabled);

    const std::string glyphAccentJson =
        R"({"glyph":"\uE706","variant":"accent","visible":false,"enabled":false,"statusText":"Muted"})";
    CHECK(Accept("v4.button", glyphAccentJson, &v, "button glyph + escaped PUA"));
    CHECK(v.has_glyph && !v.has_label);
    CHECK(v.glyph == "\xEE\x9C\x86");
    CHECK(v.variant == "accent" && !v.visible && !v.enabled && v.status_text == "Muted");

    const std::string escapedLabelJson = R"({"label":"A\"B\\C\/D"})";
    CHECK(Accept("v4.button", escapedLabelJson, &v, "escaped label"));
    CHECK(v.label == "A\"B\\C/D");
    const std::string unicodeLabelJson = R"({"label":"\u4E2D\u6587"})";
    CHECK(Accept("v4.button", unicodeLabelJson, &v, "unicode escape"));
    CHECK(v.label == "\xE4\xB8\xAD\xE6\x96\x87");
    const std::string surrogateLabelJson = R"({"label":"\uD83D\uDE00"})";
    CHECK(Accept("v4.button", surrogateLabelJson, &v, "surrogate pair"));
    CHECK(v.label == "\xF0\x9F\x98\x80");
    CHECK(Accept("v4.button", R"({"label":"x","errorCode":"e1.code-x","status":"warning"})",
                 &v, "diagnostic fields"));
    CHECK(v.status_text.empty());
    CHECK(Accept("v4.button", R"({"label":"x","variant":"subtle"})", &v, "subtle"));
    CHECK(v.variant == "subtle");
    CHECK(Accept("v4.button", R"({"label":"x","variant":"danger"})", &v, "danger"));
    CHECK(v.variant == "danger");

    CHECK(Accept("v4.state_button",
                 R"({"label":"On","checked":true,"busy":true,"enabled":false})", &v,
                 "state button"));
    CHECK(v.checked && v.busy && !v.enabled);
    const std::string splitDefaultJson =
        R"({"glyph":"\uE706","checked":true,"moreEnabled":false})";
    CHECK(Accept("v4.split_state_button", splitDefaultJson, &v,
                 "split default more glyph"));
    CHECK(v.checked && !v.more_enabled);
    CHECK(v.more_glyph == "\xEE\x9C\x8D");
    const std::string splitCustomJson =
        R"({"label":"Split","moreGlyph":"\uE70D","moreEnabled":true})";
    CHECK(Accept("v4.split_state_button", splitCustomJson, &v,
                 "split custom more glyph"));
    CHECK(v.more_glyph == "\xEE\x9C\x8D" && v.more_enabled);

    // Closed sets per kind.
    Reject("v4.button", R"({"label":"x","busy":true})", "button busy");
    Reject("v4.button", R"({"label":"x","checked":true})", "button checked");
    Reject("v4.button", R"({"label":"x","moreEnabled":true})", "button moreEnabled");
    Reject("v4.state_button", R"({"label":"x","moreGlyph":"\uE70D"})", "state moreGlyph");
    Reject("v4.split_state_button", R"({"label":"x","showValue":true})", "split showValue");
    Reject("v4.button", R"({"label":"x","command":"calc"})", "dangerous unknown key");
    Reject("v4.button", R"({})", "button no label or glyph");
    Reject("v4.button", R"({"label":""})", "empty label");
    Reject("v4.button", R"({"glyph":""})", "empty glyph");
    Reject("v4.button", R"({"label":"x","variant":"primary"})", "bad variant");
    Reject("v4.button", R"({"label":"x","status":"ready"})", "bad status");
    Reject("v4.button", R"({"label":"x","errorCode":"E1"})", "bad errorCode upper");
    Reject("v4.button", R"({"label":"x","errorCode":"1bad"})", "bad errorCode digit");
    Reject("v4.button", R"({"label":"x","errorCode":"bad space"})", "bad errorCode space");
    Reject("v4.button", R"({"label":"x","errorCode":"a12345678901234567890123456789012"})",
           "errorCode 33 chars");
    Reject("v4.button", "{\"label\":\"a\\nb\"}", "label LF");
    Reject("v4.button", "{\"label\":\"a\\tb\"}", "label TAB");
    Reject("v4.button", "{\"label\":\"a\\rb\"}", "label CR");
    Reject("v4.button", "{\"label\":\"a\\u0000b\"}", "label NUL");
    Reject("v4.button", "{\"label\":\"a\\u202Eb\"}", "label bidi RLO");
    Reject("v4.button", "{\"label\":\"a\\u2066b\"}", "label bidi LRI");
    Reject("v4.button", "{\"label\":\"a\xC2\x85" "b\"}", "label C1 NEL");
    Reject("v4.button", R"({"label":"x","statusText":"123456789012345678901234567890123"})",
           "statusText 33");
    Reject("v4.button", "{\"label\":\"\\uD800\"}", "lone high surrogate");
    Reject("v4.button", "{\"label\":\"\\uDC00\"}", "lone low surrogate");
    Reject("v4.button", "{\"label\":\"\xFF\"}", "invalid UTF-8");
    Reject("v4.button", "{\"label\":\"\xC0\xAF\"}", "overlong UTF-8");
    Reject("v4.button", R"({"label":{"x":1}})", "nested object");
    Reject("v4.button", R"({"label":["x"]})", "array value");
    Reject("v4.button", R"({"label":1})", "label wrong type");
    Reject("v4.button", R"({"label":"x","visible":0})", "bool from number");
    Reject("v4.button", R"({"label":"x","enabled":null})", "bool null");
    Reject("v4.button", R"({"label":"x","label":"y"})", "duplicate key");
    Reject("v4.button", R"({"label":"x",})", "trailing comma");
    Reject("v4.button", R"({"label":"x"} trailing)", "trailing data");
    Reject("v4.button", "{\"label\":\"x\",\"statusText\":\"ok\",\"bad\":1}", "unknown key");
    Reject("v4.button", "", "empty raw");
    Reject("v4.button", "null", "root null");
    Reject("v4.button", "[]", "root array");

    std::string longLabel = R"({"label":")";
    for (int i = 0; i < 129; ++i) longLabel += "a";
    longLabel += "\"}";
    Reject("v4.button", longLabel, "label 129 scalars");
    std::string okLabel = R"({"label":")";
    for (int i = 0; i < 128; ++i) okLabel += "\xE4\xB8\xAD";
    okLabel += "\"}";
    CHECK(Accept("v4.button", okLabel, &v, "label 128 CJK scalars"));
    CHECK(v.label.size() == 128 * 3);
}

static void TestIconText() {
    PropsTestView v;
    CHECK(Accept("v4.icon",
                 R"({"glyph":"\uE706","size":"large","tone":"accent","automationName":"Fan icon"})",
                 &v, "icon"));
    CHECK(v.icon_size == "large" && v.tone == "accent" && v.automation_name == "Fan icon");
    CHECK(v.glyph == "\xEE\x9C\x86");
    CHECK(Accept("v4.icon", R"({"glyph":"\uE706"})", &v, "icon defaults"));
    CHECK(v.icon_size == "medium" && v.tone == "default" && v.visible);
    Reject("v4.icon", R"({})", "icon missing glyph");
    Reject("v4.icon", R"({"glyph":"x","enabled":false})", "icon enabled");
    Reject("v4.icon", R"({"glyph":"x","size":"huge"})", "icon bad size");
    Reject("v4.icon", R"({"glyph":"x","tone":"info"})", "icon bad tone");
    Reject("v4.icon", R"({"glyph":"12345678901234567"})", "glyph too long");

    CHECK(Accept("v4.text",
                 R"({"text":"Line1\nLine2","typography":"title","tone":"secondary","maxLines":2})",
                 &v, "text LF + maxLines"));
    CHECK(v.text == "Line1\nLine2" && v.typography == "title" && v.tone == "secondary");
    CHECK(v.max_lines == 2);
    CHECK(Accept("v4.text", R"({"text":""})", &v, "empty text allowed"));
    CHECK(v.text.empty() && v.typography == "body" && v.max_lines == 1 &&
          v.tone == "default");
    CHECK(Accept("v4.text", R"({"text":"ok","maxLines":3,"typography":"value"})", &v,
                 "text max 3"));
    CHECK(v.max_lines == 3);
    CHECK(Accept("v4.text", R"({"text":"ok","typography":"caption"})", &v, "caption"));
    CHECK(v.typography == "caption");
    Reject("v4.text", R"({})", "text missing");
    Reject("v4.text", R"({"text":"x","enabled":true})", "text enabled");
    Reject("v4.text", "{\"text\":\"a\\rb\"}", "text CR rejected");
    Reject("v4.text", "{\"text\":\"a\\tb\"}", "text TAB rejected");
    Reject("v4.text", "{\"text\":\"a\\u0000b\"}", "text NUL rejected");
    Reject("v4.text", "{\"text\":\"a\\u202Eb\"}", "text bidi rejected");
    Reject("v4.text", R"({"text":"x","typography":"heading"})", "text bad typography");
    Reject("v4.text", R"({"text":"x","tone":"info"})", "text bad tone");
    Reject("v4.text", R"({"text":"x","maxLines":0})", "maxLines 0");
    Reject("v4.text", R"({"text":"x","maxLines":4})", "maxLines 4");
    Reject("v4.text", R"({"text":"x","maxLines":1.5})", "maxLines float");
    Reject("v4.text", R"({"text":"x","maxLines":"2"})", "maxLines string");
    std::string longText = R"({"text":")";
    for (int i = 0; i < 513; ++i) longText += "a";
    longText += "\"}";
    Reject("v4.text", longText, "text 513 scalars");
    std::string okText = R"({"text":")";
    for (int i = 0; i < 511; ++i) okText += "a";
    okText += "\\n\"}";
    CHECK(Accept("v4.text", okText, &v, "text 512 scalars with LF"));
    CHECK(v.text.size() == 512);
}

static void TestSliderProps() {
    PropsTestView v;
    CHECK(Accept("v4.slider",
                 R"({"min":-10,"max":10,"step":0.25,"value":-2.5,"unit":"%","showValue":false,"busy":true})",
                 &v, "slider valid"));
    CHECK(Near(v.min, -10.0) && Near(v.max, 10.0) && Near(v.step, 0.25) &&
          Near(v.value, -2.5));
    CHECK(v.unit == "%" && !v.show_value && v.busy && v.enabled && v.visible);
    CHECK(Accept("v4.slider", R"({"min":0,"max":100,"step":5,"value":40})", &v,
                 "slider defaults"));
    CHECK(v.show_value && v.unit.empty() && !v.busy);
    CHECK(Accept("v4.slider",
                 R"({"min":0.1,"max":1.0,"step":0.1,"value":0.30000000000000004})", &v,
                 "slider float tolerance"));
    CHECK(Near(v.value, 0.30000000000000004));
    CHECK(Accept("v4.slider",
                 R"({"min":-1000000000,"max":1000000000,"step":1,"value":-1000000000,"automationName":"Level","statusText":"Set"})",
                 &v, "slider max bounds"));
    CHECK(Near(v.min, -1e9) && Near(v.value, -1e9) && v.automation_name == "Level");

    Reject("v4.slider", R"({"min":0,"max":100,"step":5})", "slider missing value");
    Reject("v4.slider", R"({"max":100,"step":5,"value":40})", "slider missing min");
    Reject("v4.slider", R"({"min":0,"step":5,"value":40})", "slider missing max");
    Reject("v4.slider", R"({"min":0,"max":100,"value":40})", "slider missing step");
    Reject("v4.slider", R"({"min":10,"max":10,"step":1,"value":10})", "min == max");
    Reject("v4.slider", R"({"min":0,"max":10,"step":0,"value":5})", "step zero");
    Reject("v4.slider", R"({"min":0,"max":10,"step":-1,"value":5})", "step negative");
    Reject("v4.slider", R"({"min":0,"max":10,"step":1,"value":11})", "value high");
    Reject("v4.slider", R"({"min":0,"max":10,"step":1,"value":-1})", "value low");
    Reject("v4.slider", R"({"min":0,"max":10,"step":2,"value":3})", "not quantized");
    Reject("v4.slider", R"({"min":0,"max":10,"step":2,"value":3.0000001})",
           "not quantized tolerance");
    Reject("v4.slider", R"({"min":0,"max":10,"step":1,"value":"5"})", "value string");
    Reject("v4.slider", R"({"min":0,"max":10,"step":1,"value":5,"mode":"click"})",
           "slider mode");
    Reject("v4.slider", R"({"min":0,"max":10,"step":1,"value":5,"checked":true})",
           "slider checked");
    Reject("v4.slider", R"({"min":0,"max":NaN,"step":1,"value":5})", "NaN");
    Reject("v4.slider", R"({"min":0,"max":Infinity,"step":1,"value":5})", "Infinity");
    Reject("v4.slider", R"({"min":0,"max":1e999,"step":1,"value":5})", "overflow exponent");
    Reject("v4.slider", R"({"min":0,"max":1e9,"step":1,"value":5,"unit":"123456789012345678901234567890123"})",
           "unit 33");
    Reject("v4.slider", R"({"min":0,"max":10,"step":1,"value":+5})", "leading plus");
    Reject("v4.slider", R"({"min":0,"max":10,"step":1,"value":.5})", "leading dot");
    Reject("v4.slider", R"({"min":0,"max":10,"step":1,"value":05})", "leading zero");
    Reject("v4.slider", R"({"min":0,"max":10,"step":1,"value":5,"showValue":1})",
           "showValue number");
}

static void TestTrailingProps() {
    PropsTestView v;
    CHECK(Accept("v4.slider_trailing_button",
                 R"({"mode":"click","glyph":"\uE706","enabled":false,"automationName":"Lock"})",
                 &v, "trailing click"));
    CHECK(v.mode == "click" && !v.checked && !v.enabled && v.automation_name == "Lock");
    CHECK(Accept("v4.slider_trailing_button",
                 R"({"mode":"toggle","glyph":"\uE706","checked":true})", &v,
                 "trailing toggle"));
    CHECK(v.mode == "toggle" && v.checked && v.enabled);
    Reject("v4.slider_trailing_button", R"({"glyph":"\uE706"})", "trailing missing mode");
    Reject("v4.slider_trailing_button", R"({"mode":"click"})", "trailing missing glyph");
    Reject("v4.slider_trailing_button", R"({"mode":"toggle","glyph":"\uE706"})",
           "trailing toggle missing checked");
    Reject("v4.slider_trailing_button",
           R"({"mode":"click","glyph":"\uE706","checked":false})",
           "trailing click with checked");
    Reject("v4.slider_trailing_button",
           R"({"mode":"press","glyph":"\uE706","checked":false})", "trailing bad mode");
    Reject("v4.slider_trailing_button",
           R"({"mode":"toggle","glyph":"\uE706","checked":true,"variant":"accent"})",
           "trailing variant rejected");
    Reject("v4.slider_trailing_button",
           R"({"mode":"toggle","glyph":"\uE706","checked":true,"checked":false})",
           "trailing duplicate checked");
}

static void TestQuantizeAndFormat() {
    using wcbv4::detail::FormatSliderForTest;
    using wcbv4::detail::QuantizeForTest;
    CHECK(Near(QuantizeForTest(0, 100, 5, 43), 45.0));
    CHECK(Near(QuantizeForTest(0, 100, 5, -3), 0.0));
    CHECK(Near(QuantizeForTest(0, 100, 5, 130), 100.0));
    CHECK(Near(QuantizeForTest(0, 100, 5, 47.5), 50.0));
    CHECK(Near(QuantizeForTest(-10, 10, 0.25, -2.6), -2.5));
    CHECK(Near(QuantizeForTest(0.1, 0.3, 0.05, 0.26), 0.25));
    CHECK(Near(QuantizeForTest(0, 1, 0.1, 0.30000000000000004), 0.3));
    CHECK(Near(QuantizeForTest(0, 1, 0.1, 0.3499999999), 0.3));
    CHECK(Near(QuantizeForTest(0, 1, 0.1, 0.36), 0.4));
    CHECK(Near(QuantizeForTest(0, 100, 10, std::nan("")), 0.0));
    CHECK(Near(QuantizeForTest(-5, 5, 2.5, 100), 5.0));
    CHECK(Near(QuantizeForTest(0, 100, 5, 100.0000000001), 100.0));

    CHECK(FormatSliderForTest(40, 5, "%") == "40%");
    CHECK(FormatSliderForTest(0.30000000000000004, 0.1, "") == "0.3");
    CHECK(FormatSliderForTest(2.5, 0.5, " s") == "2.5 s");
    CHECK(FormatSliderForTest(-0.0, 1, "x") == "0x");
    CHECK(FormatSliderForTest(1.0, 0.01, "") == "1");
    CHECK(FormatSliderForTest(0.25, 0.25, "") == "0.25");
    CHECK(FormatSliderForTest(0.000001, 0.000001, "") == "0.000001");
    CHECK(FormatSliderForTest(-12.5, 0.5, "%") == "-12.5%");
    CHECK(FormatSliderForTest(1000, 1, "ms") == "1000ms");
    CHECK(FormatSliderForTest(std::nan(""), 1, "%").empty());

    CHECK(wcbv4::detail::ValidPlainTextForTest("abc", 3, false, false));
    CHECK(wcbv4::detail::ValidPlainTextForTest("", 3, true, false));
    CHECK(!wcbv4::detail::ValidPlainTextForTest("", 3, false, false));
    CHECK(wcbv4::detail::ValidPlainTextForTest("a\nb", 3, false, true));
    CHECK(!wcbv4::detail::ValidPlainTextForTest("a\nb", 3, false, false));
    CHECK(!wcbv4::detail::ValidPlainTextForTest("a\tb", 3, false, true));
    CHECK(!wcbv4::detail::ValidPlainTextForTest("a\rb", 3, false, true));
    CHECK(!wcbv4::detail::ValidPlainTextForTest("a\xE2\x80\xAE" "b", 5, false, true));
    CHECK(!wcbv4::detail::ValidPlainTextForTest("a\xC2\x85" "b", 5, false, true));
}

static void TestIds() {
    using wcbv4::detail::BuiltinGestureIdForTest;
    using wcbv4::detail::BuiltinOpIdForTest;
    using wcbv4::detail::IsIdTokenForTest;
    CHECK(IsIdTokenForTest("a"));
    CHECK(IsIdTokenForTest("A0:_.-z"));
    CHECK(IsIdTokenForTest(std::string(64, 'a')));
    CHECK(!IsIdTokenForTest(""));
    CHECK(!IsIdTokenForTest(std::string(65, 'a')));
    CHECK(!IsIdTokenForTest("bad space"));
    CHECK(!IsIdTokenForTest("bad/slash"));
    CHECK(!IsIdTokenForTest("bad#hash"));

    std::vector<std::string> ops;
    ops.reserve(64);
    for (int i = 0; i < 64; ++i) {
        std::string id = BuiltinOpIdForTest();
        CHECK(IsIdTokenForTest(id));
        bool duplicate = false;
        for (const auto& prev : ops) duplicate = duplicate || prev == id;
        CHECK(!duplicate);
        ops.push_back(std::move(id));
    }
    std::string g1 = BuiltinGestureIdForTest();
    std::string g2 = BuiltinGestureIdForTest();
    CHECK(IsIdTokenForTest(g1) && IsIdTokenForTest(g2) && g1 != g2);
    CHECK(g1.rfind("v4gest:", 0) == 0);
    CHECK(ops.front().rfind("v4op:", 0) == 0);
}

static void TestPendingAnimationHelpers() {
    using wcbv4::detail::CaptureLostDecisionForTest;
    using wcbv4::detail::ActivityDotsForTest;

    // Fixed three-dot mark (UTF-8 U+2022 x3) for the quiet footer indicator:
    // no 1/2/3 phase animation, no per-control waiting marker.
    CHECK(wcbv4::kActivityDotsV4 == std::string("\xE2\x80\xA2\xE2\x80\xA2\xE2\x80\xA2"));
    CHECK(ActivityDotsForTest() == "\xE2\x80\xA2\xE2\x80\xA2\xE2\x80\xA2");
    CHECK(ActivityDotsForTest().size() == 9);
    CHECK(wcbv4::ActivityDotsTextV4() == ActivityDotsForTest());

    // Capture-lost decision table (0 = Ignore, 1 = Commit, 2 = Restore).
    // Capture ownership is only taken by a pointer on this Slider; pure
    // keyboard gestures never receive PointerCaptureLost.
    CHECK(CaptureLostDecisionForTest(false, false, false, true, true) == 0); // no gesture
    CHECK(CaptureLostDecisionForTest(true, false, true, true, true) == 0);   // keyboard + pointer still held
    CHECK(CaptureLostDecisionForTest(true, true, true, true, true) == 2);    // pointer gesture interrupted while held
    CHECK(CaptureLostDecisionForTest(true, true, true, false, true) == 2);
    CHECK(CaptureLostDecisionForTest(true, true, false, true, true) == 1);   // release-like capture loss
    CHECK(CaptureLostDecisionForTest(true, true, false, false, true) == 2);  // no movement -> restore
    CHECK(CaptureLostDecisionForTest(true, true, false, true, false) == 2);  // disabled mid-drag
    // Track click: native Slider emits ValueChanged during release, after the
    // physical button is already up (gesture misattributed to keyboard); the
    // capture loss with the pointer out of contact proves it was a pointer
    // gesture and must commit when dirty, restore when clean/disabled.
    CHECK(CaptureLostDecisionForTest(true, false, false, true, true) == 1);
    CHECK(CaptureLostDecisionForTest(true, false, false, false, true) == 2);
    CHECK(CaptureLostDecisionForTest(true, false, false, true, false) == 2);

    // Regression: pointer drags / track clicks. The native Slider consumes
    // PointerPressed/PointerReleased before the primitive's routed handlers,
    // so the gesture is classified by the physical button at the first
    // ValueChanged. A dirty pointer gesture released with the button up must
    // commit (normal release-time capture loss and the tick fallback share
    // this table); a clean click or a disabled slider restores; a keyboard
    // gesture is never finalized here.
    using wcbv4::detail::SliderGesturePointerFromButtonForTest;
    CHECK(SliderGesturePointerFromButtonForTest(true));   // drag / track click
    CHECK(!SliderGesturePointerFromButtonForTest(false)); // keyboard step
    CHECK(CaptureLostDecisionForTest(true, true, false, true, true) == 1);
    CHECK(CaptureLostDecisionForTest(true, true, true, true, true) == 2); // still held: cancel
    CHECK(CaptureLostDecisionForTest(true, true, false, false, true) == 2);
    CHECK(CaptureLostDecisionForTest(true, false, false, true, true) == 1); // track click release
}

static void TestKeyboardStepHelpers() {
    using wcbv4::detail::SliderKeyboardStepForTest;
    CHECK(Near(SliderKeyboardStepForTest(5.0), 5.0));
    CHECK(Near(SliderKeyboardStepForTest(0.25), 0.25));
    CHECK(Near(SliderKeyboardStepForTest(0.0), 1.0));
    CHECK(Near(SliderKeyboardStepForTest(-2.0), 1.0));
    CHECK(Near(SliderKeyboardStepForTest(std::nan("")), 1.0));
    CHECK(Near(SliderKeyboardStepForTest(INFINITY), 1.0));
    // A native arrow step of one declared step from an on-step value must not
    // quantize back to the original value.
    using wcbv4::detail::QuantizeForTest;
    CHECK(Near(QuantizeForTest(0, 100, 5, 60 + SliderKeyboardStepForTest(5.0)), 65.0));
    CHECK(Near(QuantizeForTest(0, 100, 5, 60 - SliderKeyboardStepForTest(5.0)), 55.0));
    CHECK(Near(QuantizeForTest(0, 10, 1, 4 + SliderKeyboardStepForTest(1.0)), 5.0));
}

static void TestCustomTileThemePalette() {
    using namespace wcb::custom_tile;
    const Palette light = PaletteForTheme(true);
    const Palette dark = PaletteForTheme(false);

    // Dark keeps the original palette byte-for-byte (no dark-theme regression).
    CHECK(dark.fg.a == 0xFF && dark.fg.r == 0xFF && dark.fg.g == 0xFF && dark.fg.b == 0xFF);
    CHECK(dark.bg_normal.a == 0x10 && dark.bg_normal.r == 0xFF && dark.bg_normal.g == 0xFF &&
          dark.bg_normal.b == 0xFF);
    CHECK(dark.bg_hover.a == 0x19 && dark.bg_normal.a == 0x10 && dark.bg_press.a == 0x0B);
    CHECK(dark.border_top.a == 0x26 && dark.border_bottom.a == 0x1D);
    CHECK(dark.border_top.r == 0xFF && dark.border_bottom.r == 0xFF);

    // Light: dark 0xE4-alpha foreground, near-white translucent surface, dark hairline borders.
    CHECK(light.fg.a == 0xE4 && light.fg.r == 0 && light.fg.g == 0 && light.fg.b == 0);
    CHECK(light.bg_normal.a > 0 && light.bg_normal.r == 0xFF && light.bg_normal.g == 0xFF &&
          light.bg_normal.b == 0xFF);
    CHECK(light.bg_hover.a > light.bg_normal.a && light.bg_normal.a > light.bg_press.a);
    CHECK(light.border_top.a > 0 && light.border_top.r == 0 && light.border_top.g == 0 &&
          light.border_top.b == 0);
    CHECK(light.border_bottom.a > 0 && light.border_bottom.r == 0 && light.border_bottom.b == 0);

    // Representative light card sampled from the Light Control Center capture (#F1F1F1).
    const Argb lightCard{ 0xFF, 0xF1, 0xF1, 0xF1 };
    const Argb lightTile = CompositeOver(light.bg_normal, lightCard);
    CHECK(RelativeLuminance(lightTile) > RelativeLuminance(lightCard)); // tile lifts off the card
    const Argb lightFg = CompositeOver(light.fg, lightTile);
    CHECK(ContrastRatio(lightFg, lightTile) >= 7.0);
    CHECK(ContrastRatio(lightFg, lightCard) >= 7.0);
    const Argb lightHoverTile = CompositeOver(light.bg_hover, lightCard);
    CHECK(ContrastRatio(CompositeOver(light.fg, lightHoverTile), lightHoverTile) >= 7.0);
    const Argb lightPressTile = CompositeOver(light.bg_press, lightCard);
    CHECK(ContrastRatio(CompositeOver(light.fg, lightPressTile), lightPressTile) >= 7.0);
    CHECK(RelativeLuminance(CompositeOver(light.fg, lightTile)) < RelativeLuminance(lightTile));

    // Regression: the old dark palette's white foreground on a light card was nearly invisible.
    CHECK(ContrastRatio(CompositeOver(dark.fg, lightCard), lightCard) < 2.0);

    // Dark: white foreground keeps strong contrast over a representative dark card (#2B2B2B).
    const Argb darkCard{ 0xFF, 0x2B, 0x2B, 0x2B };
    const Argb darkTile = CompositeOver(dark.bg_normal, darkCard);
    CHECK(ContrastRatio(CompositeOver(dark.fg, darkTile), darkTile) >= 10.0);
    CHECK(RelativeLuminance(CompositeOver(dark.fg, darkTile)) > RelativeLuminance(darkTile));
}

static void TestThemeContrast() {
    using namespace wcbv4;
    const ThemePaletteV4 light = LightPaletteV4();
    const ThemePaletteV4 dark = DarkPaletteV4();
    CHECK(light.light && !dark.light);
    CHECK(light.bg_normal.a == 0xB3 && dark.bg_normal.a == 0x14);
    CHECK(light.fg.a == 0xE4 && light.fg.r == 0 && dark.fg.r == 0xFF);
    CHECK(light.accent.r == 0x00 && light.accent.g == 0x5F && light.accent.b == 0xB8);
    CHECK(dark.accent.r == 0x60 && dark.accent.g == 0xCD && dark.accent.b == 0xFF);
    CHECK(light.accent_button.bg_normal.r == 0x00 && light.accent_button.bg_normal.g == 0x67);
    CHECK(dark.accent_button.fg_normal.r == 0x00 && dark.accent_button.fg_normal.g == 0x00);
    CHECK(light.danger_button.bg_normal.r == 0xC4 && dark.danger_button.fg_normal.b == 0xFF);

    // Representative opaque Control Center backdrops.
    const ThemeColorV4 lightCard = LightCardBackdropV4();
    const ThemeColorV4 darkCard = DarkCardBackdropV4();
    CHECK(ContrastRatioV4({ 0xFF, 0, 0, 0 }, { 0xFF, 0xFF, 0xFF, 0xFF }) > 20.0);
    CHECK(ContrastRatioV4({ 0xFF, 0xFF, 0xFF, 0xFF }, { 0xFF, 0, 0, 0 }) > 20.0);
    CHECK(ContrastRatioV4({ 0xFF, 0x80, 0x80, 0x80 }, { 0xFF, 0x80, 0x80, 0x80 }) == 1.0);
    // Alpha compositing: 50% black over white -> ~#808080.
    const ThemeColorV4 half = CompositeOverV4({ 0x80, 0, 0, 0 }, { 0xFF, 0xFF, 0xFF, 0xFF });
    CHECK(half.a == 0xFF && half.r >= 127 && half.r <= 128);
    CHECK(half.r == half.g && half.g == half.b);
    // 25% black over white is visibly darker than white but lighter than 50%.
    const ThemeColorV4 quarter = CompositeOverV4({ 0x40, 0, 0, 0 }, { 0xFF, 0xFF, 0xFF, 0xFF });
    CHECK(quarter.r > half.r && quarter.r < 255);

    struct Pair { const char* name; ThemeColorV4 fg; };
    for (int pass = 0; pass < 2; ++pass) {
        const ThemePaletteV4& p = pass == 0 ? light : dark;
        const ThemeColorV4 card = pass == 0 ? lightCard : darkCard;
        const ThemeColorV4 bg = EffectiveBackgroundV4(p.bg_normal, card);
        const double cFg = TextContrastV4(p.fg, bg);
        const double cSec = TextContrastV4(p.fg_secondary, bg);
        const double cAccent = TextContrastV4(p.accent, bg);
        const double cSuccess = TextContrastV4(p.success, bg);
        const double cWarning = TextContrastV4(p.warning, bg);
        const double cDanger = TextContrastV4(p.danger, bg);
        // Primary/secondary text and semantic tones on the standard tile fill.
        CHECK(cFg >= 7.0);
        CHECK(cSec >= 4.5);
        CHECK(cAccent >= 4.5);
        CHECK(cSuccess >= 4.5);
        CHECK(cWarning >= 4.5);
        CHECK(cDanger >= 4.5);
        // Accent / danger buttons in normal and checked states.
        CHECK(TextContrastV4(p.accent_button.fg_normal,
                             EffectiveBackgroundV4(p.accent_button.bg_normal, card)) >= 4.5);
        CHECK(TextContrastV4(p.accent_button.fg_checked,
                             EffectiveBackgroundV4(p.accent_button.bg_checked, card)) >= 4.5);
        CHECK(TextContrastV4(p.danger_button.fg_normal,
                             EffectiveBackgroundV4(p.danger_button.bg_normal, card)) >= 4.5);
        CHECK(TextContrastV4(p.danger_button.fg_checked,
                             EffectiveBackgroundV4(p.danger_button.bg_checked, card)) >= 4.5);
        // Standard checked surface: authoritative fg on the checked fill.
        const ThemeColorV4 checkedBg =
            CompositeOverV4(p.bg_checked, bg);
        CHECK(TextContrastV4(p.fg, checkedBg) >= 4.5);
        // Subtle variant: transparent background over the card.
        CHECK(TextContrastV4(p.fg, card) >= 7.0);
        CHECK(TextContrastV4(p.accent, card) >= 4.5);
    }
    // Light and Dark palettes must genuinely differ (no hard-coded Light only).
    CHECK(light.bg_checked.r != dark.bg_checked.r);
    CHECK(light.fg.r != dark.fg.r);
    CHECK(light.accent.r != dark.accent.r);
    CHECK(light.accent_button.bg_normal.b != dark.accent_button.bg_normal.b);
    CHECK(light.border_checked.a != dark.border_checked.a);
}

static std::string ReadRepoSourceNear(const char* relative) {
    namespace fs = std::filesystem;
    std::error_code ec;
    std::vector<fs::path> starts;
    starts.push_back(fs::path(__FILE__).parent_path());
    starts.push_back(fs::current_path(ec));
    for (const auto& start : starts) {
        fs::path dir = start;
        for (int i = 0; i < 8 && !dir.empty(); ++i) {
            const fs::path candidate = dir / relative;
            std::ifstream in(candidate, std::ios::binary);
            if (in) {
                return std::string(std::istreambuf_iterator<char>(in),
                                   std::istreambuf_iterator<char>());
            }
            const fs::path parent = dir.parent_path();
            if (parent == dir) break;
            dir = parent;
        }
    }
    return {};
}

static void TestNoPerControlWaitMarkers() {
    // Source-level lock: interaction controls keep a stable layout while
    // pending. No waiting dots/marker, no dedicated ring column and no
    // per-control wait phase updates may exist in the primitive implementation.
    const std::string src =
        ReadRepoSourceNear("src/renderer-v2/Hook/deck_primitives_v4.cpp");
    if (src.empty()) {
        std::printf("SKIP source assertion: deck_primitives_v4.cpp not found\n");
        return;
    }
    CHECK(src.find("MakeWaitMark") == std::string::npos);
    CHECK(src.find("m_ring") == std::string::npos);
    CHECK(src.find("m_mainRing") == std::string::npos);
    CHECK(src.find("m_moreRing") == std::string::npos);
    CHECK(src.find("m_wait_phase") == std::string::npos);
    CHECK(src.find("set_wait_phase") == std::string::npos);
    CHECK(src.find("ringCol") == std::string::npos);
    CHECK(src.find("waiting ?") == std::string::npos);

    const std::string renderer =
        ReadRepoSourceNear("src/renderer-v2/Hook/deck_v4_renderer.cpp");
    if (!renderer.empty()) {
        CHECK(renderer.find("set_wait_phase") == std::string::npos);
        CHECK(renderer.find("WaitPhaseForTickV4") == std::string::npos);
        CHECK(renderer.find("WaitMarkTextForPhaseV4") == std::string::npos);
        CHECK(renderer.find("WinControlBar_V4ActivityOverlay") == std::string::npos);
        CHECK(renderer.find("WinControlBar_V4GlobalActivity") != std::string::npos);
        CHECK(renderer.find("WinControlBar_FooterHost") != std::string::npos);
        CHECK(renderer.find("ActivityDotsTextV4") != std::string::npos);
        CHECK(renderer.find("v4_activity_mount mode=footer_host") != std::string::npos);
        CHECK(renderer.find("v4_activity_mount mode=footer_left") != std::string::npos);
        // Row transaction height is counted by provider sections (top-level rows).
        CHECK(renderer.find("sections.size()") != std::string::npos);
        CHECK(renderer.find("TemplateFrameForV4") != std::string::npos);
    }
    // Pending must only guard logic: the native controls stay visually
    // enabled (no WinUI disabled gray/lightening while waiting for ack).
    CHECK(src.find("IsEnabled(CanClick())") == std::string::npos);
    CHECK(src.find("IsEnabled(CanMainClick())") == std::string::npos);
    CHECK(src.find("IsEnabled(CanMoreClick())") == std::string::npos);
    CHECK(src.find("m_button.IsEnabled(PendingAllowed())") != std::string::npos);
    CHECK(src.find("m_mainButton.IsEnabled(PendingAllowed())") != std::string::npos);
    CHECK(src.find("m_moreButton.IsEnabled(MorePendingAllowed())") != std::string::npos);
    CHECK(src.find("return PendingAllowed();") != std::string::npos);
}

int main() {
    TestButtons();
    TestIconText();
    TestSliderProps();
    TestTrailingProps();
    TestQuantizeAndFormat();
    TestKeyboardStepHelpers();
    TestCustomTileThemePalette();
    TestIds();
    TestPendingAnimationHelpers();
    TestNoPerControlWaitMarkers();
    TestThemeContrast();
    std::printf("%lld checks, %d failures\n", g_checks, g_fails);
    return g_fails == 0 ? 0 : 1;
}
