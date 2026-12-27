// Native tests for deck_snapshot_v4 (Hub v4 snapshot wire DTO parser).
//
// Build from the repository root with the portable Zig toolchain:
//   .runtime\pytools\ziglang\zig.exe c++ -std=c++17 -O2 -Wall -Wextra -Wpedantic ^
//       -I src\renderer-v2\Hook ^
//       tests\native\v4_snapshot_tests.cpp ^
//       src\renderer-v2\Hook\deck_snapshot_v4.cpp ^
//       src\renderer-v2\Hook\deck_control_v4.cpp ^
//       -o %TEMP%\v4_snapshot_tests.exe
// Run from the repository root:
//   %TEMP%\v4_snapshot_tests.exe
//
// Pure C++17, standard library only. Tests cover valid/minimal/multi/order
// vectors, all primitive kinds, pending toggle/commit, strict JSON, closed
// objects, limits, text/control/bidi rules, duplicates and fail-closed DTO
// clearing. The parser is stateless, so stale-revision ordering is explicitly
// out of scope (lower seq/stateRev snapshots are accepted on their own).
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include "../../src/renderer-v2/Hook/deck_snapshot_v4.h"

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
// Result helpers
// ---------------------------------------------------------------------------
static void ExpectOk(std::string_view raw, const char* label, SnapshotV4* out = nullptr) {
    ++checks;
    SnapshotV4 s;
    std::string code = "<unset>";
    std::string path = "<unset>";
    const bool ok = parse_snapshot_v4_detailed(raw, &s, &code, &path);
    if (!ok || !code.empty() || !path.empty()) {
        std::printf("FAIL [%s] expected accept, got ok=%d code=[%s] path=[%s]\n", label, ok ? 1 : 0,
                    code.c_str(), path.c_str());
        ++fails;
        return;
    }
    if (out) *out = std::move(s);
}

static void ExpectBad(std::string_view raw, const char* wantCode, const char* wantPath, const char* label) {
    ++checks;
    SnapshotV4 s;
    s.seq = 12345;  // pre-populated to prove fail-closed clearing
    s.truncated = true;
    s.providers.resize(1);
    std::string code = "<unset>";
    std::string path = "<unset>";
    const bool ok = parse_snapshot_v4_detailed(raw, &s, &code, &path);
    bool bad = false;
    if (ok) {
        std::printf("FAIL [%s] accepted, expected %s at %s\n", label, wantCode, wantPath ? wantPath : "*");
        bad = true;
    } else {
        if (code != wantCode) {
            std::printf("FAIL [%s] code got=[%s] want=[%s] path=[%s]\n", label, code.c_str(), wantCode,
                        path.c_str());
            bad = true;
        }
        if (wantPath != nullptr && path != wantPath) {
            std::printf("FAIL [%s] path got=[%s] want=[%s] code=[%s]\n", label, path.c_str(), wantPath,
                        code.c_str());
            bad = true;
        }
        if (path.empty()) {
            std::printf("FAIL [%s] rejection carried empty path (code=%s)\n", label, code.c_str());
            bad = true;
        }
        if (!s.providers.empty() || s.seq != 0 || s.truncated) {
            std::printf("FAIL [%s] failed parse left partial DTO behind\n", label);
            bad = true;
        }
    }
    if (bad) ++fails;
}

static std::string Replace(std::string src, const std::string& from, const std::string& to) {
    const size_t pos = src.find(from);
    if (pos == std::string::npos) {
        std::printf("FAIL test token not found: %s\n", from.c_str());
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
static const char* kSliderProps =
    R"J({"visible":true,"enabled":true,"busy":false,"min":0,"max":100,"step":5,"value":40,"unit":"%","showValue":true,"automationName":"Fan duty"})J";
static const char* kSliderPropsMin = R"J({"min":0,"max":10,"step":1,"value":5})J";
static const char* kIconProps = R"J({"glyph":"\ue9ca","size":"medium","tone":"default"})J";
static const char* kTextProps = R"J({"text":"Line1\nLine2","typography":"value","maxLines":2})J";
static const char* kTrailProps = R"J({"mode":"toggle","checked":true,"glyph":"\ue777"})J";
static const char* kButtonProps = R"J({"glyph":"\ue777","label":"Reset","variant":"subtle","status":"ok"})J";

static std::string RawItem(const std::string& id, const std::string& slot, const std::string& kind,
                           const std::string& props, const std::string& stateRev = "1",
                           const std::string& tail = "") {
    return "{\"id\":\"" + id + "\",\"slot\":\"" + slot + "\",\"kind\":\"" + kind +
           "\",\"stateRev\":" + stateRev + ",\"props\":" + props + tail + "}";
}

static std::string SliderItem(const std::string& id = "duty", const std::string& slot = "main",
                              const std::string& tail = "") {
    return RawItem(id, slot, "v4.slider", kSliderProps, "1", tail);
}

static std::string IconItem(const std::string& id = "lead", const std::string& slot = "lead") {
    return RawItem(id, slot, "v4.icon", kIconProps);
}

static std::string TextItem(const std::string& id = "value", const std::string& slot = "value") {
    return RawItem(id, slot, "v4.text", kTextProps);
}

static std::string TrailingItem(const std::string& id = "trail", const std::string& slot = "trail",
                                const std::string& props = kTrailProps, const std::string& tail = "") {
    return RawItem(id, slot, "v4.slider_trailing_button", props, "1", tail);
}

static std::string ButtonItem(const std::string& id = "reset", const std::string& slot = "action",
                              const std::string& kind = "v4.button",
                              const std::string& props = kButtonProps, const std::string& tail = "") {
    return RawItem(id, slot, kind, props, "1", tail);
}

static std::string GroupJson(const std::string& id, const std::string& title, const std::string& tpl,
                             const std::string& itemsJson) {
    return "{\"id\":\"" + id + "\",\"title\":\"" + title + "\",\"template\":\"" + tpl + "\",\"items\":[" +
           itemsJson + "]}";
}

static std::string ProviderJson(const std::string& id, const std::string& title, const std::string& order,
                                const std::string& online, const std::string& groupsJson) {
    return "{\"id\":\"" + id + "\",\"title\":\"" + title + "\",\"order\":" + order + ",\"online\":" + online +
           ",\"groups\":[" + groupsJson + "]}";
}

static std::string SnapshotJson(const std::string& providersJson, const std::string& seq = "7",
                                const std::string& truncated = "false", const std::string& version = "4") {
    return "{\"schemaVersion\":" + version + ",\"seq\":" + seq + ",\"providers\":[" + providersJson +
           "],\"truncated\":" + truncated + "}";
}

static std::string BaseGroup() {
    return GroupJson("fan", "Fan control", "v4.slider_row", SliderItem());
}

static std::string BaseProvider() {
    return ProviderJson("fan", "Fan provider", "100", "true", BaseGroup());
}

static std::string BaseSnapshot() {
    return SnapshotJson(BaseProvider());
}

static std::string BaseWithGroup(const std::string& groupJson) {
    return SnapshotJson(ProviderJson("fan", "Fan provider", "100", "true", groupJson));
}

static std::string TogglePendingGroup(const std::string& pendingJson) {
    return GroupJson("fan", "Fan control", "v4.slider_with_state",
                     SliderItem() + "," +
                         ButtonItem("auto", "state", "v4.state_button", R"J({"label":"Auto","checked":false})J",
                                    ",\"pending\":" + pendingJson));
}

static std::string CommitPendingGroup(const std::string& pendingJson) {
    return GroupJson("fan", "Fan control", "v4.slider_row",
                     RawItem("duty", "main", "v4.slider", kSliderProps, "1",
                             ",\"pending\":" + pendingJson));
}

// ---------------------------------------------------------------------------
// 1. Constants and minimal valid snapshot
// ---------------------------------------------------------------------------
static void TestConstantsAndMinimal() {
    static_assert(kSnapshotV4MaxFrameBytes == 262144u, "snapshot frame limit must stay 256 KiB");
    static_assert(kSnapshotV4MaxDepth == 16, "snapshot depth limit must stay 16");
    static_assert(kSnapshotV4MaxProviders == 32, "provider limit must stay 32");
    static_assert(kSnapshotV4MaxGroupsPerProvider == 16, "groups/provider limit must stay 16");
    static_assert(kSnapshotV4MaxGroupsTotal == 64, "total groups limit must stay 64");
    static_assert(kSnapshotV4MaxItemsPerGroup == 5, "items/group limit must stay 5");
    static_assert(kSnapshotV4SchemaVersion == 4u, "snapshot schemaVersion must stay 4");
    static_assert(kSnapshotV4MinProviderOrder == -1000 && kSnapshotV4MaxProviderOrder == 1000,
                  "provider order range must stay -1000..1000");

    // Empty providers list is valid (trimming may drop every provider).
    SnapshotV4 empty;
    ExpectOk(SnapshotJson("", "0", "true"), "empty providers, truncated true", &empty);
    CHECK(empty.schema_version == 4u);
    CHECK(empty.seq == 0);
    CHECK(empty.truncated);
    CHECK(empty.providers.empty());
    CHECK(empty.empty());

    // Single provider / group / item; verify every DTO field.
    SnapshotV4 s;
    ExpectOk(BaseSnapshot(), "base snapshot", &s);
    CHECK(s.schema_version == 4u);
    CHECK(s.seq == 7);
    CHECK(!s.truncated);
    if (s.providers.size() == 1) {
        const ProviderV4& p = s.providers[0];
        CHECK(p.id == "fan");
        CHECK(p.title == "Fan provider");
        CHECK(p.order == 100);
        CHECK(p.online);
        if (p.groups.size() == 1) {
            const GroupV4& g = p.groups[0];
            CHECK(g.id == "fan");
            CHECK(g.title == "Fan control");
            CHECK(g.template_id == "v4.slider_row");
            if (g.items.size() == 1) {
                const ItemV4& it = g.items[0];
                CHECK(it.id == "duty");
                CHECK(it.slot == "main");
                CHECK(it.kind == "v4.slider");
                CHECK(it.state_rev == 1);
                CHECK(!it.ack_op_id.has_value());
                CHECK(it.props_json == kSliderProps);
                CHECK(!it.pending.has_value());
            } else {
                CHECK(false);
            }
        } else {
            CHECK(false);
        }
    } else {
        CHECK(false);
    }

    // Null output / null diagnostics are accepted.
    CHECK(parse_snapshot_v4(BaseSnapshot(), nullptr, nullptr));
    CHECK(parse_snapshot_v4_detailed(BaseSnapshot(), nullptr, nullptr, nullptr));
    std::string err = "stale";
    CHECK(parse_snapshot_v4(BaseSnapshot(), nullptr, &err));
    CHECK(err.empty());
    std::string code = "stale";
    std::string path = "stale";
    CHECK(parse_snapshot_v4_detailed(BaseSnapshot(), nullptr, &code, &path));
    CHECK(code.empty() && path.empty());

    // Provider id may start with a digit (runtime PROVIDER_ID_RE).
    ExpectOk(SnapshotJson(ProviderJson("1prov", "P", "-1000", "false", "")), "numeric-leading provider id");
    ExpectOk(SnapshotJson(ProviderJson("a" + Repeat("b", 47), "P", "1000", "true", "")), "48-char provider id");
    ExpectOk(SnapshotJson(ProviderJson("p", "Provider title", "0", "false", "")), "empty groups provider");
}

// ---------------------------------------------------------------------------
// 2. Multi-provider / multi-group / all kinds / order / pending
// ---------------------------------------------------------------------------
static void TestValidRichSnapshot() {
    const std::string sliderRow =
        GroupJson("slider_row", "Slider row", "v4.slider_row",
                  SliderItem() + "," + IconItem() + "," + TrailingItem() + "," + TextItem());
    const std::string togglePending = R"J({"opId":"3:9","type":"toggle","desired":true,"deadline":1234.5})J";
    const std::string commitPending = R"J({"opId":"4:10","type":"commit","desired":35.5,"deadline":99})J";
    const std::string sliderWithState =
        GroupJson("slider_state", "Slider state", "v4.slider_with_state",
                  RawItem("duty", "main", "v4.slider", kSliderProps, "2",
                          ",\"ackOpId\":\"3:8\",\"pending\":" + commitPending) +
                      "," +
                      ButtonItem("auto", "state", "v4.state_button",
                                 R"J({"label":"Auto","checked":false,"busy":false,"variant":"accent"})J",
                                 ",\"pending\":" + togglePending));
    const std::string actionTile =
        GroupJson("action", "Action tile", "v4.action_tile",
                  ButtonItem("go", "action") + "," + IconItem("badge", "badge") +
                      "," + TextItem("label", "label"));
    const std::string splitTile =
        GroupJson("split", "Split tile", "v4.split_tile",
                  ButtonItem("boost", "action", "v4.split_state_button",
                             R"J({"glyph":"\ue945","label":"Boost","checked":false,"moreGlyph":"\ue70f","moreEnabled":true,"enabled":true,"busy":false})J",
                             ",\"pending\":" + togglePending) +
                      "," + IconItem("badge", "badge") + "," + TextItem("label", "label"));
    const std::string infoRow =
        GroupJson("info", "Info row", "v4.info_row",
                  IconItem() + "," + TextItem("txt", "text") + "," + ButtonItem("act", "action"));

    const std::string pB = ProviderJson("prov-b", "Provider B", "-1000", "false",
                                        infoRow + "," + actionTile);
    const std::string pA = ProviderJson("0prov", "Provider A", "500", "true",
                                        sliderRow + "," + sliderWithState + "," + splitTile);
    const std::string raw = SnapshotJson(pA + "," + pB, "9223372036854775807", "true");

    SnapshotV4 s;
    ExpectOk(raw, "rich multi-provider snapshot", &s);
    CHECK(s.seq == 9223372036854775807LL);
    CHECK(s.truncated);
    CHECK(s.providers.size() == 2);
    if (s.providers.size() == 2) {
        // Output order is snapshot order, never sorted by provider.order.
        CHECK(s.providers[0].id == "0prov");
        CHECK(s.providers[0].order == 500);
        CHECK(s.providers[0].online);
        CHECK(s.providers[1].id == "prov-b");
        CHECK(s.providers[1].order == -1000);
        CHECK(!s.providers[1].online);
        CHECK(s.providers[0].groups.size() == 3);
        CHECK(s.providers[1].groups.size() == 2);
        if (s.providers[0].groups.size() == 3) {
            const GroupV4& row = s.providers[0].groups[0];
            CHECK(row.items.size() == 4);
            if (row.items.size() == 4) {
                CHECK(row.items[0].kind == "v4.slider");
                CHECK(row.items[1].kind == "v4.icon");
                CHECK(row.items[1].slot == "lead");
                CHECK(row.items[2].kind == "v4.slider_trailing_button");
                CHECK(row.items[3].kind == "v4.text");
                CHECK(row.items[3].props_json == kTextProps);
                CHECK(!row.items[2].pending.has_value());
            }
            const GroupV4& st = s.providers[0].groups[1];
            CHECK(st.items.size() == 2);
            if (st.items.size() == 2) {
                const ItemV4& slider = st.items[0];
                CHECK(slider.state_rev == 2);
                CHECK(slider.ack_op_id.has_value());
                CHECK(slider.ack_op_id && *slider.ack_op_id == "3:8");
                CHECK(slider.pending.has_value());
                CHECK(slider.props_json == kSliderProps);
                CHECK(slider.props_json.find("pending") == std::string::npos);
                CHECK(slider.props_json.find("opId") == std::string::npos);
                if (slider.pending) {
                    const PendingV4& p = *slider.pending;
                    CHECK(p.op_id == "4:10");
                    CHECK(p.type == "commit");
                    CHECK(p.is_commit() && !p.is_toggle());
                    CHECK(p.desired_number == 35.5);
                    CHECK(p.deadline == 99.0);
                }
                const ItemV4& button = st.items[1];
                CHECK(button.kind == "v4.state_button");
                CHECK(!button.ack_op_id.has_value());
                CHECK(button.pending.has_value());
                CHECK(button.props_json.find("pending") == std::string::npos);
                if (button.pending) {
                    const PendingV4& p = *button.pending;
                    CHECK(p.op_id == "3:9");
                    CHECK(p.type == "toggle");
                    CHECK(p.is_toggle() && !p.is_commit());
                    CHECK(p.desired_bool);
                    CHECK(p.deadline == 1234.5);
                }
            }
            const GroupV4& split = s.providers[0].groups[2];
            CHECK(split.items.size() == 3);
            if (split.items.size() == 3) {
                CHECK(split.items[0].kind == "v4.split_state_button");
                CHECK(split.items[0].pending.has_value());
                if (split.items[0].pending) CHECK(split.items[0].pending->desired_bool);
            }
        }
        if (s.providers[1].groups.size() == 2) {
            CHECK(s.providers[1].groups[0].id == "info");
            CHECK(s.providers[1].groups[1].id == "action");
            CHECK(s.providers[1].groups[1].items[0].kind == "v4.button");
        }
    }

    // Pending toggle desired=false and commit desired=0 / negative / integer.
    ExpectOk(BaseWithGroup(TogglePendingGroup(
                 R"J({"deadline":-5,"desired":false,"type":"toggle","opId":"a"})J")),
             "pending toggle false, reordered keys, negative deadline");
    ExpectOk(BaseWithGroup(CommitPendingGroup(
                 R"J({"opId":"c","type":"commit","desired":-35.25,"deadline":0})J")),
             "pending commit negative desired");
    ExpectOk(BaseWithGroup(CommitPendingGroup(
                 R"J({"opId":"c","type":"commit","desired":1000000000,"deadline":1e300})J")),
             "pending commit desired boundary, huge finite deadline");
    ExpectOk(BaseWithGroup(GroupJson("fan", "Fan control", "v4.slider_row",
                                     SliderItem() + "," +
                                         TrailingItem("trail", "trail", kTrailProps,
                                                      ",\"pending\":{\"opId\":\"t\",\"type\":\"toggle\",\"desired\":false,\"deadline\":1.5}"))),
             "pending on trailing toggle item");

    // Valid JSON whitespace/newlines around tokens and compact/reordered fields.
    ExpectOk(" \n\t\r" + BaseSnapshot() + " \n", "surrounding JSON whitespace");
}

// ---------------------------------------------------------------------------
// 3. Strict JSON, UTF-8, size and depth
// ---------------------------------------------------------------------------
static void TestStrictJson() {
    ExpectBad(Replace(BaseSnapshot(), "\"seq\":7,", "\"seq\":7,\"seq\":8,"), "duplicate_key", "$.seq",
              "duplicate top-level key");
    ExpectBad(Replace(BaseSnapshot(), "\"seq\":7,", "\"s\\u0065q\":7,\"seq\":8,"), "duplicate_key", "$.seq",
              "duplicate key via unicode escape");
    ExpectBad(Replace(BaseSnapshot(), "\"online\":true,", "\"online\":true,\"online\":false,"),
              "duplicate_key", "$.online", "duplicate provider key");
    ExpectBad(Replace(BaseSnapshot(), "\"min\":0,", "\"min\":0,\"min\":1,"), "duplicate_key", "$.min",
              "duplicate nested props key");
    ExpectBad(Replace(BaseSnapshot(), "\"min\":0,", "\"min\":NaN,"), "non_finite_number", "$", "NaN literal");
    ExpectBad(Replace(BaseSnapshot(), "\"min\":0,", "\"min\":Infinity,"), "non_finite_number", "$",
              "Infinity literal");
    ExpectBad(Replace(BaseSnapshot(), "\"min\":0,", "\"min\":-Infinity,"), "non_finite_number", "$",
              "-Infinity literal");
    ExpectBad(Replace(BaseSnapshot(), "\"seq\":7", "\"seq\":+7"), "invalid_json", "$", "leading plus");
    ExpectBad(Replace(BaseSnapshot(), "\"seq\":7", "\"seq\":07"), "invalid_json", "$", "leading zero");
    ExpectBad("{\"schemaVersion\":4,\"seq\":1.}", "invalid_json", "$", "trailing dot");
    ExpectBad(BaseSnapshot() + "x", "invalid_json", "$", "trailing garbage");
    ExpectBad(BaseSnapshot() + "{}", "invalid_json", "$", "trailing second document");
    ExpectBad("", "invalid_json", "$", "empty document");
    ExpectBad("   \n\t\r", "invalid_json", "$", "whitespace only");
    ExpectBad(std::string("\xEF\xBB\xBF") + BaseSnapshot(), "invalid_json", "$", "UTF-8 BOM");
    ExpectBad("[" + BaseSnapshot() + "]", "invalid_type", "$", "root array wrapping an object");
    ExpectBad(Replace(BaseSnapshot(), "\"Fan provider\"", "\"Fan\nprovider\""), "invalid_json", "$",
              "raw newline in string");
    ExpectBad(Replace(BaseSnapshot(), "\"Fan provider\"", "\"Fan\\xprovider\""), "invalid_json", "$",
              "bad string escape");
    ExpectBad(Replace(BaseSnapshot(), "\"Fan provider\"", "\"Fan\\u12\""), "invalid_json", "$",
              "short unicode escape");

    const char* badUtf8[] = {"\xFF", "\x80", "\xC0\xAF", "\xE0\x80\xAF", "\xED\xA0\x80", "\xF4\x90\x80\x80",
                             "\xE2\x82"};
    for (const char* seq : badUtf8) {
        const std::string raw = Replace(BaseSnapshot(), "\"Fan provider\"", std::string("\"") + seq + "\"");
        ExpectBad(raw, "invalid_json", "$", "invalid raw UTF-8");
    }

    // Size: exact 256 KiB boundary accepted, one byte over rejected.
    const std::string maxOk = PadTo(BaseSnapshot(), kSnapshotV4MaxFrameBytes);
    CHECK(maxOk.size() == kSnapshotV4MaxFrameBytes);
    ExpectOk(maxOk, "snapshot exactly 256 KiB accepted");
    ExpectBad(PadTo(BaseSnapshot(), kSnapshotV4MaxFrameBytes + 1), "frame_too_large", "$",
              "snapshot 256 KiB + 1 rejected");
    ExpectBad(std::string(kSnapshotV4MaxFrameBytes + 1, '\xFF'), "frame_too_large", "$",
              "size check precedes UTF-8 validation");

    // Depth: root container is depth 0; 16 nested containers allowed, 17 fail.
    ExpectBad(Repeat("[", 16) + "0" + Repeat("]", 16), "invalid_type", "$", "16 nested arrays parse then root type");
    ExpectBad(Repeat("[", 17) + "0" + Repeat("]", 17), "too_deep", "$", "17 nested arrays + scalar too deep");
    ExpectBad(Repeat("[", 17) + Repeat("]", 17), "invalid_type", "$", "17 empty arrays still fit depth");
    ExpectBad(Repeat("[", 18) + Repeat("]", 18), "too_deep", "$", "18 empty arrays too deep");
    ExpectBad(Repeat("[", 5000), "too_deep", "$", "unclosed deep arrays stop at limit");
    ExpectBad(Replace(BaseSnapshot(), "\"providers\":[", "\"x\":" + Repeat("[", 16) + "0" + Repeat("]", 16) + ",\"providers\":["),
              "too_deep", "$", "top-level object + 16 arrays + scalar too deep");
}

// ---------------------------------------------------------------------------
// 4. Top-level closed set / version / seq / truncated / providers type
// ---------------------------------------------------------------------------
static void TestTopLevel() {
    ExpectBad("[]", "invalid_type", "$", "root array");
    ExpectBad("null", "invalid_type", "$", "root null");
    ExpectBad("\"x\"", "invalid_type", "$", "root string");

    ExpectBad(Replace(BaseSnapshot(), "\"schemaVersion\":4,", ""), "missing_field", "$.schemaVersion",
              "missing schemaVersion");
    ExpectBad(Replace(BaseSnapshot(), "\"seq\":7,", ""), "missing_field", "$.seq", "missing seq");
    ExpectBad(Replace(BaseSnapshot(), ",\"providers\":", ",\"providerz\":"), "missing_field", "$.providers",
              "missing providers alongside unknown");
    ExpectBad(Replace(BaseSnapshot(), ",\"truncated\":false", ""), "missing_field", "$.truncated",
              "missing truncated");

    const char* danger[] = {"xaml", "script", "command", "url", "dll", "style", "events", "provider"};
    for (const char* key : danger) {
        ExpectBad(Replace(BaseSnapshot(), "\"truncated\":false", std::string("\"") + key + "\":\"x\",\"truncated\":false"),
                  "unknown_field", (std::string("$.") + key).c_str(), "unknown top-level field");
    }

    ExpectBad(Replace(BaseSnapshot(), "\"schemaVersion\":4", "\"schemaVersion\":3"), "invalid_version",
              "$.schemaVersion", "schemaVersion 3");
    ExpectBad(Replace(BaseSnapshot(), "\"schemaVersion\":4", "\"schemaVersion\":5"), "invalid_version",
              "$.schemaVersion", "schemaVersion 5");
    ExpectBad(Replace(BaseSnapshot(), "\"schemaVersion\":4", "\"schemaVersion\":4.0"), "invalid_version",
              "$.schemaVersion", "schemaVersion float");
    ExpectBad(Replace(BaseSnapshot(), "\"schemaVersion\":4", "\"schemaVersion\":true"), "invalid_version",
              "$.schemaVersion", "schemaVersion bool");
    ExpectBad(Replace(BaseSnapshot(), "\"schemaVersion\":4", "\"schemaVersion\":\"4\""), "invalid_version",
              "$.schemaVersion", "schemaVersion string");

    ExpectBad(SnapshotJson(BaseProvider(), "-1"), "invalid_number", "$.seq", "negative seq");
    ExpectBad(SnapshotJson(BaseProvider(), "1.0"), "invalid_number", "$.seq", "float-token seq");
    ExpectBad(SnapshotJson(BaseProvider(), "\"7\""), "invalid_number", "$.seq", "string seq");
    ExpectBad(SnapshotJson(BaseProvider(), "true"), "invalid_number", "$.seq", "bool seq");
    ExpectBad(SnapshotJson(BaseProvider(), "9223372036854775808"), "invalid_number", "$.seq",
              "seq 2^63 overflow");
    ExpectOk(SnapshotJson(BaseProvider(), "9223372036854775807"), "seq 2^63-1 accepted");

    ExpectBad(SnapshotJson(BaseProvider(), "7", "0"), "invalid_type", "$.truncated", "truncated 0");
    ExpectBad(SnapshotJson(BaseProvider(), "7", "\"false\""), "invalid_type", "$.truncated",
              "truncated string");
    ExpectBad(Replace(BaseSnapshot(), "\"providers\":[" + BaseProvider() + "]", "\"providers\":{}"),
              "invalid_type", "$.providers", "providers object");
    ExpectBad(Replace(BaseSnapshot(), "\"providers\":[" + BaseProvider() + "]", "\"providers\":\"x\""),
              "invalid_type", "$.providers", "providers string");
}

// ---------------------------------------------------------------------------
// 5. Provider rules and provider/group limits
// ---------------------------------------------------------------------------
static void TestProviderRules() {
    auto snapP = [](const std::string& provider) { return SnapshotJson(provider); };
    ExpectBad(snapP(Replace(BaseProvider(), "\"id\":\"fan\",", "")), "missing_field", "$.providers[0].id",
              "provider missing id");
    ExpectBad(snapP(Replace(BaseProvider(), "\"title\":\"Fan provider\",", "")), "missing_field",
              "$.providers[0].title", "provider missing title");
    ExpectBad(snapP(Replace(BaseProvider(), "\"order\":100,", "")), "missing_field", "$.providers[0].order",
              "provider missing order");
    ExpectBad(snapP(Replace(BaseProvider(), "\"online\":true,", "")), "missing_field", "$.providers[0].online",
              "provider missing online");
    ExpectBad(snapP(Replace(BaseProvider(), ",\"groups\":[" + BaseGroup() + "]", "")), "missing_field",
              "$.providers[0].groups", "provider missing groups");
    const char* pDanger[] = {"instance", "token", "leaseEpoch", "heartbeat", "pending"};
    for (const char* key : pDanger) {
        ExpectBad(snapP(Replace(BaseProvider(), "\"title\":\"Fan provider\"",
                                std::string("\"title\":\"Fan provider\",\"") + key + "\":1")),
                  "unknown_field", (std::string("$.providers[0].") + key).c_str(), "provider unknown field");
    }
    ExpectBad(snapP(Replace(BaseProvider(), "\"id\":\"fan\"", "\"id\":\"Fan\"")), "invalid_id",
              "$.providers[0].id", "uppercase provider id");
    ExpectBad(snapP(Replace(BaseProvider(), "\"id\":\"fan\"", "\"id\":\"\"")), "invalid_id", "$.providers[0].id",
              "empty provider id");
    ExpectBad(snapP(Replace(BaseProvider(), "\"id\":\"fan\"", "\"id\":\"-fan\"")), "invalid_id",
              "$.providers[0].id", "leading dash provider id");
    ExpectBad(snapP(Replace(BaseProvider(), "\"id\":\"fan\"", "\"id\":\"f" + Repeat("x", 48) + "\"")),
              "invalid_id", "$.providers[0].id", "provider id 49 chars");
    ExpectBad(snapP(Replace(BaseProvider(), "\"id\":\"fan\"", "\"id\":5")), "invalid_id", "$.providers[0].id",
              "non-string provider id");
    ExpectBad(Replace(BaseSnapshot(), BaseProvider(), BaseProvider() + "," + BaseProvider()),
              "duplicate_id", "$.providers[1].id", "duplicate provider id");

    ExpectBad(snapP(Replace(BaseProvider(), "\"title\":\"Fan provider\"", "\"title\":5")), "invalid_type",
              "$.providers[0].title", "non-string provider title");
    ExpectBad(snapP(Replace(BaseProvider(), "\"title\":\"Fan provider\"", "\"title\":\"\"")), "invalid_text",
              "$.providers[0].title", "empty provider title");
    ExpectBad(snapP(Replace(BaseProvider(), "\"title\":\"Fan provider\"", "\"title\":\"a\\nb\"")), "invalid_text",
              "$.providers[0].title", "provider title LF");
    ExpectBad(snapP(Replace(BaseProvider(), "\"title\":\"Fan provider\"", "\"title\":\"a\\tb\"")), "invalid_text",
              "$.providers[0].title", "provider title TAB");
    ExpectBad(snapP(Replace(BaseProvider(), "\"title\":\"Fan provider\"", "\"title\":\"a\\u202eb\"")),
              "invalid_text", "$.providers[0].title", "provider title bidi");
    ExpectBad(snapP(Replace(BaseProvider(), "\"title\":\"Fan provider\"", "\"title\":\"a\\u0000b\"")),
              "invalid_text", "$.providers[0].title", "provider title NUL");
    ExpectBad(snapP(Replace(BaseProvider(), "\"title\":\"Fan provider\"", "\"title\":\"" + Repeat("t", 65) + "\"")),
              "text_too_long", "$.providers[0].title", "provider title 65 chars");
    ExpectOk(SnapshotJson(ProviderJson("fan", Repeat("t", 64), "0", "true", "")), "provider title 64 chars");
    ExpectOk(SnapshotJson(ProviderJson("fan", Repeat("\\ud83d\\ude00", 64), "0", "true", "")),
             "provider title 64 astral scalars");
    ExpectBad(SnapshotJson(ProviderJson("fan", Repeat("\\ud83d\\ude00", 65), "0", "true", "")),
              "text_too_long", "$.providers[0].title", "provider title 65 astral scalars");

    ExpectBad(snapP(Replace(BaseProvider(), "\"order\":100", "\"order\":1001")), "invalid_number",
              "$.providers[0].order", "order 1001");
    ExpectBad(snapP(Replace(BaseProvider(), "\"order\":100", "\"order\":-1001")), "invalid_number",
              "$.providers[0].order", "order -1001");
    ExpectBad(snapP(Replace(BaseProvider(), "\"order\":100", "\"order\":100.0")), "invalid_number",
              "$.providers[0].order", "order float token");
    ExpectBad(snapP(Replace(BaseProvider(), "\"order\":100", "\"order\":\"100\"")), "invalid_number",
              "$.providers[0].order", "order string");
    ExpectBad(snapP(Replace(BaseProvider(), "\"order\":100", "\"order\":true")), "invalid_number",
              "$.providers[0].order", "order bool");

    ExpectBad(snapP(Replace(BaseProvider(), "\"online\":true", "\"online\":1")), "invalid_type",
              "$.providers[0].online", "online int");
    ExpectBad(snapP(Replace(BaseProvider(), "\"online\":true", "\"online\":\"true\"")), "invalid_type",
              "$.providers[0].online", "online string");
    ExpectBad(snapP(Replace(BaseProvider(), "\"groups\":[" + BaseGroup() + "]", "\"groups\":{}")), "invalid_type",
              "$.providers[0].groups", "groups object");
    ExpectBad(snapP(Replace(BaseProvider(), "\"groups\":[" + BaseGroup() + "]", "\"groups\":\"x\"")),
              "invalid_type", "$.providers[0].groups", "groups string");

    // Provider / group count limits.
    auto providersN = [](int n, int groupsPerProvider) {
        std::string out;
        int gid = 0;
        for (int i = 0; i < n; ++i) {
            if (i) out += ",";
            std::string groups;
            for (int g = 0; g < groupsPerProvider; ++g) {
                if (g) groups += ",";
                groups += GroupJson("g" + std::to_string(gid++), "Fan control", "v4.slider_row", SliderItem());
            }
            out += ProviderJson("p" + std::to_string(i), "P", std::to_string(i), "true", groups);
        }
        return out;
    };
    ExpectOk(SnapshotJson(providersN(32, 0)), "32 providers accepted");
    ExpectBad(SnapshotJson(providersN(33, 0)), "too_many_providers", "$.providers", "33 providers rejected");
    ExpectOk(SnapshotJson(providersN(1, 16)), "16 groups in one provider accepted");
    ExpectBad(SnapshotJson(providersN(1, 17)), "too_many_groups", "$.providers[0].groups",
              "17 groups in one provider rejected");
    ExpectOk(SnapshotJson(providersN(4, 16)), "64 total groups accepted");
    ExpectBad(SnapshotJson(providersN(5, 13)), "too_many_groups", "$.providers[4].groups",
              "65 total groups rejected");
}

// ---------------------------------------------------------------------------
// 6. Group/item validation delegated to deck_control_v4, paths mapped
// ---------------------------------------------------------------------------
static void TestGroupAndItemDelegation() {
    ExpectBad(BaseWithGroup(Replace(BaseGroup(), "\"title\":\"Fan control\",", "")), "missing_field",
              "$.providers[0].groups[0].title", "group missing title");
    ExpectBad(BaseWithGroup(Replace(BaseGroup(), "\"items\":[" + SliderItem() + "]", "\"items\":[" + SliderItem() + "],\"xaml\":\"x\"")),
              "unknown_field", "$.providers[0].groups[0].xaml", "group unknown field");
    ExpectBad(BaseWithGroup(Replace(BaseGroup(), "\"v4.slider_row\"", "\"v4.evil\"")), "unknown_template",
              "$.providers[0].groups[0].template", "group unknown template");
    ExpectBad(BaseWithGroup(Replace(BaseGroup(), "\"Fan control\"", "\"a\\nb\"")), "invalid_text",
              "$.providers[0].groups[0].title", "group title LF mapped path");
    ExpectBad(BaseWithGroup(Replace(BaseGroup(), "\"fan\"", "\"1fan\"")), "invalid_id", "$.providers[0].groups[0].id",
              "group id digit first");
    ExpectBad(BaseWithGroup(BaseGroup() + "," + BaseGroup()),
              "duplicate_id", "$.providers[0].groups[1].id", "duplicate group id in one provider");
    SnapshotV4 crossProvider;
    ExpectOk(SnapshotJson(ProviderJson("a", "A", "0", "true", BaseGroup()) + "," +
                          ProviderJson("b", "B", "1", "true", BaseGroup())),
             "same group id under two providers accepted (Hub scope is per provider)", &crossProvider);
    CHECK(crossProvider.providers.size() == 2);
    if (crossProvider.providers.size() == 2) {
        CHECK(crossProvider.providers[0].groups[0].id == "fan");
        CHECK(crossProvider.providers[1].groups[0].id == "fan");
    }

    ExpectBad(BaseWithGroup(Replace(BaseGroup(), "\"items\":[" + SliderItem() + "]", "\"items\":{}")), "too_many_items",
              "$.providers[0].groups[0].items", "items object");
    ExpectBad(BaseWithGroup(GroupJson("fan", "Fan control", "v4.slider_row", "")), "too_many_items",
              "$.providers[0].groups[0].items", "empty items");
    ExpectBad(BaseWithGroup(GroupJson("fan", "Fan control", "v4.slider_row",
                                      SliderItem() + "," + IconItem("l1") + "," + IconItem("l2") + "," +
                                          IconItem("l3") + "," + IconItem("l4") + "," + IconItem("l5"))),
              "too_many_items", "$.providers[0].groups[0].items", "six items");
    // Snapshot parser accepts the v4.spacer primitive and its optional spacer slot;
    // props/limit validation is delegated to deck_control_v4.
    const std::string spacerItem = RawItem("gap", "spacer", "v4.spacer", R"J({"width":24})J");
    SnapshotV4 spacerSnap;
    ExpectOk(BaseWithGroup(GroupJson("fan", "Fan control", "v4.slider_row",
                                     SliderItem() + "," + spacerItem)),
             "spacer item in snapshot", &spacerSnap);
    if (spacerSnap.providers.size() == 1 && spacerSnap.providers[0].groups.size() == 1 &&
        spacerSnap.providers[0].groups[0].items.size() == 2) {
        const ItemV4& gap = spacerSnap.providers[0].groups[0].items[1];
        CHECK(gap.kind == "v4.spacer" && gap.slot == "spacer");
        CHECK(gap.props_json == R"J({"width":24})J");
        CHECK(!gap.pending.has_value());
    } else {
        CHECK(false);
    }
    ExpectBad(BaseWithGroup(GroupJson("fan", "Fan control", "v4.slider_row",
                                      SliderItem() + "," +
                                          RawItem("gap", "spacer", "v4.spacer", R"J({"width":0,"grow":false})J"))),
              "invalid_spacer", "$.providers[0].groups[0].items[1].props", "invalid spacer mapped path");
    ExpectBad(BaseWithGroup(GroupJson("fan", "Fan control", "v4.slider_row",
                                      SliderItem() + "," +
                                          RawItem("gap", "main", "v4.spacer", R"J({"grow":true})J"))),
              "invalid_kind", "$.providers[0].groups[0].items[1].kind", "spacer wrong slot mapped path");
    ExpectOk(BaseWithGroup(GroupJson("fan", "Fan control", "v4.slider_row",
                                     SliderItem() + "," + IconItem() + "," + TrailingItem() + "," +
                                         TextItem() + "," +
                                         RawItem("gap", "spacer", "v4.spacer", R"J({"grow":true})J"))),
             "snapshot slider_row all five slots");
    ExpectBad(BaseWithGroup(Replace(BaseGroup(), ",\"items\":[" + SliderItem() + "]", "")), "missing_field",
              "$.providers[0].groups[0].items", "group missing items");
    ExpectBad(BaseWithGroup(GroupJson("fan", "Fan control", "v4.slider_row", SliderItem() + ",5")),
              "invalid_type", "$.providers[0].groups[0].items[1]", "non-object item");

    const char* itemDanger[] = {"url", "xaml", "script", "command", "props2", "pendingx", "ackOpID"};
    for (const char* key : itemDanger) {
        ExpectBad(Replace(BaseSnapshot(), "\"stateRev\":1,", std::string("\"stateRev\":1,\"") + key + "\":1,"),
                  "unknown_field", (std::string("$.providers[0].groups[0].items[0].") + key).c_str(),
                  "item unknown field");
    }
    ExpectBad(Replace(BaseSnapshot(), "\"id\":\"duty\"", "\"id\":\"Duty\""), "invalid_id",
              "$.providers[0].groups[0].items[0].id", "item id uppercase");
    ExpectBad(Replace(BaseSnapshot(), "\"id\":\"duty\"", "\"id\":\"" + std::string(1, 'a') + Repeat("b", 48) + "\""),
              "invalid_id", "$.providers[0].groups[0].items[0].id", "item id 49 chars");
    ExpectBad(Replace(BaseSnapshot(), "\"slot\":\"main\"", "\"slot\":\"Main\""), "invalid_slot",
              "$.providers[0].groups[0].items[0].slot", "item slot uppercase");
    ExpectBad(Replace(BaseSnapshot(), "\"kind\":\"v4.slider\"", "\"kind\":\"v4.evil\""), "invalid_kind",
              "$.providers[0].groups[0].items[0].kind", "item unknown kind");
    ExpectBad(Replace(BaseSnapshot(), std::string(kSliderProps), std::string(kSliderProps) + ",\"props2\":{}"),
              "unknown_field", "$.providers[0].groups[0].items[0].props2", "item extra field after props");
    ExpectBad(BaseWithGroup(GroupJson("fan", "Fan control", "v4.slider_row",
                                      SliderItem("duty", "main") + "," + SliderItem("duty2", "main"))),
              "duplicate_slot", "$.providers[0].groups[0].items[1].slot", "duplicate slot");
    ExpectBad(BaseWithGroup(GroupJson("fan", "Fan control", "v4.slider_row",
                                      SliderItem("x", "main") + "," + IconItem("x", "lead"))),
              "duplicate_id", "$.providers[0].groups[0].items[1].id", "duplicate item id");
    ExpectBad(BaseWithGroup(GroupJson("fan", "Fan control", "v4.slider_with_state", SliderItem())),
              "missing_slot", "$.providers[0].groups[0].items.state", "missing required state slot");
    ExpectBad(BaseWithGroup(GroupJson("fan", "Fan control", "v4.slider_row", IconItem("lead", "main"))),
              "invalid_kind", "$.providers[0].groups[0].items[0].kind", "wrong kind for slot");
    ExpectBad(Replace(BaseSnapshot(), "\"stateRev\":1", "\"stateRev\":-1"), "invalid_number",
              "$.providers[0].groups[0].items[0].stateRev", "stateRev negative");
    ExpectBad(Replace(BaseSnapshot(), "\"stateRev\":1", "\"stateRev\":1.0"), "invalid_number",
              "$.providers[0].groups[0].items[0].stateRev", "stateRev float token");
    ExpectBad(Replace(BaseSnapshot(), "\"stateRev\":1", "\"stateRev\":9223372036854775808"), "invalid_number",
              "$.providers[0].groups[0].items[0].stateRev", "stateRev 2^63");
    ExpectBad(Replace(BaseSnapshot(), "\"stateRev\":1", "\"stateRev\":1,\"ackOpId\":\"bad id\""),
              "invalid_text", "$.providers[0].groups[0].items[0].ackOpId", "ackOpId space");
    ExpectBad(Replace(BaseSnapshot(), "\"stateRev\":1", "\"stateRev\":1,\"ackOpId\":\"\""),
              "invalid_text", "$.providers[0].groups[0].items[0].ackOpId", "ackOpId empty");
    ExpectBad(Replace(BaseSnapshot(), "\"stateRev\":1", "\"stateRev\":1,\"ackOpId\":5"), "invalid_text",
              "$.providers[0].groups[0].items[0].ackOpId", "ackOpId non-string");
    ExpectOk(Replace(BaseSnapshot(), "\"stateRev\":1", "\"stateRev\":1,\"ackOpId\":\"" + Repeat("A", 64) + "\""),
             "ackOpId 64 chars accepted");
    ExpectBad(Replace(BaseSnapshot(), "\"stateRev\":1", "\"stateRev\":1,\"ackOpId\":\"" + Repeat("A", 65) + "\""),
              "invalid_text", "$.providers[0].groups[0].items[0].ackOpId", "ackOpId 65 chars");

    // Model props remain closed; item-envelope fields never leak into props.
    const char* propDanger[] = {"pending", "opId", "deadline", "type", "desired", "script", "xaml", "style",
                                "url", "command", "onClick"};
    for (const char* key : propDanger) {
        const std::string raw = Replace(BaseSnapshot(), "\"unit\":\"%\"",
                                        std::string("\"unit\":\"%\",\"") + key + "\":\"x\"");
        ExpectBad(raw, "unknown_field", (std::string("$.providers[0].groups[0].items[0].props.") + key).c_str(),
                  "forbidden item prop key");
    }
    ExpectBad(Replace(BaseSnapshot(), "\"unit\":\"%\"", "\"unit\":\"%\",\"pending\":{\"opId\":\"a\",\"type\":\"toggle\",\"desired\":true,\"deadline\":1}"),
              "unknown_field", "$.providers[0].groups[0].items[0].props.pending",
              "pending object hidden inside props is rejected");
    ExpectBad(Replace(BaseSnapshot(), std::string(kSliderProps), R"J({"min":0,"max":100,"step":5,"value":42})J"),
              "not_quantized", "$.providers[0].groups[0].items[0].props.value", "slider quantization mapped path");
    ExpectBad(Replace(BaseSnapshot(), std::string(kSliderProps), R"J({"min":0,"max":100,"step":5,"value":40,"enabled":1})J"),
              "invalid_type", "$.providers[0].groups[0].items[0].props.enabled", "strict bool mapped path");
    ExpectBad(Replace(BaseSnapshot(), std::string(kSliderProps), R"J({"min":0,"max":100,"step":5,"value":40,"automationName":"a\nb"})J"),
              "invalid_text", "$.providers[0].groups[0].items[0].props.automationName",
              "props text control mapped path");
}

// ---------------------------------------------------------------------------
// 7. Snapshot-only `pending` object
// ---------------------------------------------------------------------------
static void TestPending() {
    const std::string toggleBase = R"J({"opId":"3:9","type":"toggle","desired":true,"deadline":10})J";
    ExpectOk(BaseWithGroup(TogglePendingGroup(toggleBase)), "valid toggle pending");

    // Non-object pending.
    ExpectBad(BaseWithGroup(TogglePendingGroup("true")), "invalid_type",
              "$.providers[0].groups[0].items[1].pending", "pending bool");
    ExpectBad(BaseWithGroup(TogglePendingGroup("null")), "invalid_type",
              "$.providers[0].groups[0].items[1].pending", "pending null");
    ExpectBad(BaseWithGroup(TogglePendingGroup("[]")), "invalid_type",
              "$.providers[0].groups[0].items[1].pending", "pending array");

    // Closed set: missing and extra fields.
    ExpectBad(BaseWithGroup(TogglePendingGroup(R"J({"type":"toggle","desired":true,"deadline":10})J")),
              "missing_field", "$.providers[0].groups[0].items[1].pending.opId", "pending missing opId");
    ExpectBad(BaseWithGroup(TogglePendingGroup(R"J({"opId":"3:9","desired":true,"deadline":10})J")),
              "missing_field", "$.providers[0].groups[0].items[1].pending.type", "pending missing type");
    ExpectBad(BaseWithGroup(TogglePendingGroup(R"J({"opId":"3:9","type":"toggle","deadline":10})J")),
              "missing_field", "$.providers[0].groups[0].items[1].pending.desired", "pending missing desired");
    ExpectBad(BaseWithGroup(TogglePendingGroup(R"J({"opId":"3:9","type":"toggle","desired":true})J")),
              "missing_field", "$.providers[0].groups[0].items[1].pending.deadline", "pending missing deadline");
    ExpectBad(BaseWithGroup(TogglePendingGroup(
                 R"J({"opId":"3:9","type":"toggle","desired":true,"deadline":10,"optimistic":true})J")),
              "unknown_field", "$.providers[0].groups[0].items[1].pending.optimistic", "pending extra field");
    ExpectBad(BaseWithGroup(CommitPendingGroup(
                 R"J({"opId":"3:9","type":"commit","desired":5,"deadline":10,"gestureId":"g"})J")),
              "unknown_field", "$.providers[0].groups[0].items[0].pending.gestureId", "pending commit extra field");

    // opId uses the shared 1..64 [A-Za-z0-9:_.-] rule.
    ExpectBad(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"3:9\"", "\"bad id\""))), "invalid_text",
              "$.providers[0].groups[0].items[1].pending.opId", "pending opId space");
    ExpectBad(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"3:9\"", "\"\""))), "invalid_text",
              "$.providers[0].groups[0].items[1].pending.opId", "pending opId empty");
    ExpectBad(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"3:9\"", "\"" + Repeat("o", 65) + "\""))),
              "invalid_text", "$.providers[0].groups[0].items[1].pending.opId", "pending opId 65 chars");
    ExpectBad(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"3:9\"", "39"))), "invalid_text",
              "$.providers[0].groups[0].items[1].pending.opId", "pending opId non-string");
    ExpectOk(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"3:9\"", "\"" + Repeat("o", 64) + "\""))),
             "pending opId 64 chars accepted");

    // type enum and type-dependent desired.
    ExpectBad(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"toggle\"", "\"click\""))), "invalid_enum",
              "$.providers[0].groups[0].items[1].pending.type", "pending type click");
    ExpectBad(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"toggle\"", "\"change\""))), "invalid_enum",
              "$.providers[0].groups[0].items[1].pending.type", "pending type change");
    ExpectBad(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"toggle\"", "5"))), "invalid_type",
              "$.providers[0].groups[0].items[1].pending.type", "pending type non-string");
    ExpectBad(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"desired\":true", "\"desired\":1"))),
              "invalid_type", "$.providers[0].groups[0].items[1].pending.desired", "toggle desired int");
    ExpectBad(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"desired\":true", "\"desired\":\"true\""))),
              "invalid_type", "$.providers[0].groups[0].items[1].pending.desired", "toggle desired string");

    const std::string commitBase = R"J({"opId":"4:1","type":"commit","desired":35,"deadline":10})J";
    ExpectBad(BaseWithGroup(CommitPendingGroup(Replace(commitBase, "\"desired\":35", "\"desired\":true"))),
              "invalid_number", "$.providers[0].groups[0].items[0].pending.desired", "commit desired bool");
    ExpectBad(BaseWithGroup(CommitPendingGroup(Replace(commitBase, "\"desired\":35", "\"desired\":\"35\""))),
              "invalid_number", "$.providers[0].groups[0].items[0].pending.desired", "commit desired string");
    ExpectBad(BaseWithGroup(CommitPendingGroup(Replace(commitBase, "\"desired\":35", "\"desired\":1000000001"))),
              "invalid_number", "$.providers[0].groups[0].items[0].pending.desired", "commit desired > 1e9");
    ExpectBad(BaseWithGroup(CommitPendingGroup(Replace(commitBase, "\"desired\":35", "\"desired\":-1000000001"))),
              "invalid_number", "$.providers[0].groups[0].items[0].pending.desired", "commit desired < -1e9");
    ExpectBad(BaseWithGroup(CommitPendingGroup(Replace(commitBase, "\"desired\":35", "\"desired\":1e999"))),
              "invalid_number", "$.providers[0].groups[0].items[0].pending.desired", "commit desired overflow");
    ExpectOk(BaseWithGroup(CommitPendingGroup(Replace(commitBase, "\"desired\":35", "\"desired\":1.0"))),
             "pending commit float-token desired accepted");

    // deadline is any finite number; wrong types fail.
    ExpectBad(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"deadline\":10", "\"deadline\":\"10\""))),
              "invalid_number", "$.providers[0].groups[0].items[1].pending.deadline", "deadline string");
    ExpectBad(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"deadline\":10", "\"deadline\":true"))),
              "invalid_number", "$.providers[0].groups[0].items[1].pending.deadline", "deadline bool");
    ExpectBad(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"deadline\":10", "\"deadline\":null"))),
              "invalid_number", "$.providers[0].groups[0].items[1].pending.deadline", "deadline null");
    ExpectBad(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"deadline\":10", "\"deadline\":1e999"))),
              "invalid_number", "$.providers[0].groups[0].items[1].pending.deadline", "deadline overflow");
    ExpectBad(BaseWithGroup(TogglePendingGroup(Replace(toggleBase, "\"deadline\":10", "\"deadline\":NaN"))),
              "non_finite_number", "$", "deadline NaN literal");
}

// ---------------------------------------------------------------------------
// 8. Statelessness ("stale" is caller-owned) and diagnostics
// ---------------------------------------------------------------------------
static void TestStatelessAndDiagnostics() {
    // No state: a lower seq / lower stateRev document is valid on its own.
    SnapshotV4 first;
    ExpectOk(Replace(BaseSnapshot(), "\"seq\":7", "\"seq\":9"), "newer seq accepted", &first);
    ExpectBad(Replace(BaseSnapshot(), "\"seq\":7", "\"seq\":-1"), "invalid_number", "$.seq",
              "stateless parser only validates own ranges");
    SnapshotV4 second;
    ExpectOk(Replace(Replace(BaseSnapshot(), "\"seq\":7", "\"seq\":4"), "\"stateRev\":1", "\"stateRev\":0"),
             "lower seq/stateRev accepted (no state)", &second);
    CHECK(second.seq == 4);
    CHECK(second.providers.size() == 1 && second.providers[0].groups[0].items[0].state_rev == 0);

    ExpectOk(Replace(BaseSnapshot(), "\"stateRev\":1", "\"stateRev\":9223372036854775807"),
             "stateRev 2^63-1 accepted");
    ExpectOk(Replace(BaseSnapshot(), std::string(kSliderProps), kSliderPropsMin), "minimal slider props accepted");
    ExpectOk(Replace(Replace(BaseSnapshot(), "\"seq\":7", "\"seq\":0"), "\"stateRev\":1", "\"stateRev\":0"),
             "seq 0 and stateRev 0 accepted");
    ExpectOk(Replace(BaseSnapshot(), "\"Fan provider\"", "\"\\ud83d\\ude00 风扇\""),
             "unicode provider title accepted");
    ExpectOk(Replace(BaseSnapshot(), "\"Fan provider\"", "\"a\\u00e9b\""), "escaped non-ASCII title accepted");

    // Title length check happens before forbidden-character scan (parity).
    ExpectBad(Replace(BaseSnapshot(), "\"Fan provider\"", "\"" + Repeat("x", 64) + "\\n\""), "text_too_long",
              "$.providers[0].title", "65-scalar title with newline reports length first");
    ExpectBad(Replace(BaseSnapshot(), "\"Fan provider\"", "\"a\\ud800b\""), "invalid_text", "$.providers[0].title",
              "lone surrogate title rejected");
    const unsigned bidi[] = {0x061C, 0x200E, 0x200F, 0x202A, 0x202E, 0x2066, 0x2069};
    for (unsigned cp : bidi) {
        ExpectBad(Replace(BaseSnapshot(), "\"Fan provider\"", "\"a" + UnicodeEscape(cp) + "b\""), "invalid_text",
                  "$.providers[0].title", "provider title bidi");
    }

    // Simple API: err = "<code> at <path>", success clears it; failure clears out.
    SnapshotV4 out;
    std::string err = "stale";
    CHECK(!parse_snapshot_v4(Replace(BaseSnapshot(), "\"truncated\":false", "\"secret\":1,\"truncated\":false"),
                             &out, &err));
    CHECK(err == "unknown_field at $.secret");
    CHECK(out.providers.empty());
    CHECK(!parse_snapshot_v4("{}", nullptr, &err));
    CHECK(err == "missing_field at $.schemaVersion");
    CHECK(parse_snapshot_v4(BaseSnapshot(), &out, &err));
    CHECK(err.empty());
    CHECK(out.providers.size() == 1);
    CHECK(parse_snapshot_v4_detailed("{}", nullptr, nullptr, nullptr) == false);
}

int main() {
    TestConstantsAndMinimal();
    TestValidRichSnapshot();
    TestStrictJson();
    TestTopLevel();
    TestProviderRules();
    TestGroupAndItemDelegation();
    TestPending();
    TestStatelessAndDiagnostics();
    if (fails == 0) {
        std::printf("v4_snapshot_tests: PASS (%lld checks)\n", checks);
    } else {
        std::printf("v4_snapshot_tests: FAIL count=%d (%lld checks)\n", fails, checks);
    }
    return fails ? 1 : 0;
}
