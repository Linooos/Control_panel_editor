// Native tests for deck_snapshot_v2 (strict renderer proto2 snapshot parser).
//
// Build from the repository root with the portable Zig toolchain:
//   .runtime\pytools\ziglang\zig.exe c++ -std=c++20 -O2 -Wall -Wextra ^
//       tests\native\v2_snapshot_tests.cpp src\renderer-v2\deck_snapshot_v2.cpp ^
//       -o .runtime\v2_snapshot.exe
// Run: .runtime\v2_snapshot.exe
//
// The full real fixture below is the exact compact UTF-8 JSON produced by the
// current src/deckhub2 reference implementation:
//   catalog = tests/v2_fixtures.py BASE_CATALOG (raw SHA-256 528c4cd9...52f7)
//   HubState(hub_instance_id="0123456789abcdef0123456789abcdef")
//   publish local.fan / local.pump with demo_rows()/demo_tiles()
//   POST /v2/state at layoutRev 1 / stateRev 1 (fan slider 60 disabled,
//   detail text "2400 RPM 转", pump 57.565 -> 58, mode.active true)
//   snapshot_locked() -> json.dumps(ensure_ascii=False,separators=(",",":"))
// The empty/offline/no-catalog fixtures and the debug HTTP envelope were also
// generated from the same code; see the checks below.
#include <climits>
#include <cstdint>
#include <cstdio>
#include <string>
#include <vector>

#include "../../src/renderer-v2/deck_snapshot_v2.h"

static int fails = 0;
static long long checks = 0;
#define CHECK(x) do { ++checks; if (!(x)) { std::printf("FAIL %s:%d %s\n", __FILE__, __LINE__, #x); ++fails; } } while (0)
#define CHECK_STR(got, want) do { ++checks; if (std::string(got) != std::string(want)) { std::printf("FAIL %s:%d got=[%s] want=[%s]\n", __FILE__, __LINE__, std::string(got).c_str(), std::string(want).c_str()); ++fails; } } while (0)

// ---------------------------------------------------------------------------
// Real fixtures
// ---------------------------------------------------------------------------
static const char* kRealFull = R"V2SNAP({"proto":2,"schemaVersion":2,"catalogVersion":"2026.12.26.2","catalogHash":"528c4cd9d2f562b62b155b57805dfe36f02204987001c0b39ffb0ca7dcad52f7","hubInstanceId":"0123456789abcdef0123456789abcdef","seq":3,"connected":true,"rows":[{"provider":"local.pump","title":"Pump 泵","order":5,"online":true,"id":"pump","template":"inline-slider","items":[{"slot":"main","primitive":"slider.main","kernel":"slider","length":"fill","props":{"label":"Pump","min":0,"max":1000,"step":1,"value":58,"unit":"kPa"},"state":{"value":58,"enabled":true}}],"layoutRev":1,"leaseEpoch":1},{"provider":"local.fan","title":"Fan Control 风扇","order":20,"online":true,"id":"fan","template":"inline-slider","items":[{"slot":"lead","primitive":"icon.lead","kernel":"icon","props":{"glyph":""}},{"slot":"main","primitive":"slider.main","kernel":"slider","length":"fill","props":{"label":"Fan","min":20,"max":100,"step":5,"value":40,"unit":"%"},"state":{"value":60,"enabled":false}},{"slot":"detail","primitive":"text.detail","kernel":"text.detail","props":{"text":"40%"},"state":{"text":"2400 RPM 转"}}],"layoutRev":1,"leaseEpoch":1},{"provider":"local.fan","title":"Fan Control 风扇","order":20,"online":true,"id":"pump","template":"inline-slider","items":[{"slot":"lead","primitive":"icon.lead","kernel":"icon","props":{"glyph":""}},{"slot":"main","primitive":"slider.main","kernel":"slider","length":"fill","props":{"label":"Pump","min":0,"max":10,"step":1,"value":5,"unit":"x"},"state":{"value":5,"enabled":true}}],"layoutRev":1,"leaseEpoch":1},{"provider":"local.fan","title":"Fan Control 风扇","order":20,"online":true,"id":"ctl","template":"flex-left","items":[{"slot":"kind","primitive":"icon.lead","kernel":"icon","props":{"glyph":""}},{"slot":"level","primitive":"slider.main","kernel":"slider","length":140,"props":{"label":"Level","min":0,"max":10,"step":1,"value":5,"unit":""},"state":{"value":5,"enabled":true}},{"slot":"boost","primitive":"button.icon","kernel":"button.icon","props":{"glyph":"","label":"Boost"},"state":{"enabled":true}},{"slot":"reset","primitive":"button.icon","kernel":"button.icon","props":{"glyph":"","label":"Reset"},"state":{"enabled":true}}],"layoutRev":1,"leaseEpoch":1},{"provider":"local.fan","title":"Fan Control 风扇","order":20,"online":true,"id":"readout","template":"flex-left","items":[{"slot":"lead","primitive":"icon.lead","kernel":"icon","props":{"glyph":""}},{"slot":"status","primitive":"text.detail","kernel":"text.detail","props":{"text":"idle"},"state":{"text":"idle"}},{"slot":"ack","primitive":"button.icon","kernel":"button.icon","props":{"glyph":"","label":"Ack"},"state":{"enabled":true}}],"layoutRev":1,"leaseEpoch":1}],"tiles":[{"provider":"local.fan","providerTitle":"Fan Control 风扇","title":"Mode","order":20,"online":true,"id":"mode","kind":"toggle-split","glyph":"","active":true,"layoutRev":1,"leaseEpoch":1},{"provider":"local.fan","providerTitle":"Fan Control 风扇","title":"Power","order":20,"online":true,"id":"power","kind":"toggle","glyph":"","active":false,"layoutRev":1,"leaseEpoch":1},{"provider":"local.fan","providerTitle":"Fan Control 风扇","title":"Sync","order":20,"online":true,"id":"sync","kind":"action","glyph":"","layoutRev":1,"leaseEpoch":1}]})V2SNAP";

// Real empty snapshot: hub state before any provider publish.
static const char* kRealEmpty =
    R"J({"proto":2,"schemaVersion":2,"catalogVersion":"2026.12.26.2","catalogHash":"528c4cd9d2f562b62b155b57805dfe36f02204987001c0b39ffb0ca7dcad52f7","hubInstanceId":"fedcba9876543210fedcba9876543210","seq":0,"connected":true,"rows":[],"tiles":[]})J";

// Real no-catalog snapshot: catalogVersion/catalogHash are JSON null in
// state.py: snapshot_locked(). It is not renderable and must be rejected.
static const char* kRealNoCatalog =
    R"J({"proto":2,"schemaVersion":2,"catalogVersion":null,"catalogHash":null,"hubInstanceId":"fedcba9876543210fedcba9876543210","seq":0,"connected":true,"rows":[],"tiles":[]})J";

// Real HTTP GET /v2/snapshot debug envelope (debug_snapshot() + hookConnected
// + catalogAvailable). It is NOT the bridge frame and must not parse as one.
static const char* kRealDebugEnvelope =
    R"J({"snapshot":{"proto":2,"schemaVersion":2,"catalogVersion":"2026.12.26.2","catalogHash":"528c4cd9d2f562b62b155b57805dfe36f02204987001c0b39ffb0ca7dcad52f7","hubInstanceId":"0123456789abcdef0123456789abcdef","seq":0,"connected":true,"rows":[],"tiles":[]},"providers":[],"snapshotSeq":0,"eventSeq":0,"totalRejectedEvents":0,"ttl":30.0,"hookConnected":true,"catalogAvailable":true})J";

// ---------------------------------------------------------------------------
// Small synthetic ASCII fixture for byte-precise mutations.
// ---------------------------------------------------------------------------
static const char* kHashA = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
static const char* kHashB = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";
static const char* kHubA = "0123456789abcdef0123456789abcdef";

static const char* kIconItem = R"J({"slot":"lead","primitive":"icon.lead","kernel":"icon","props":{"glyph":"\ue9ca"}})J";
static const char* kSliderItem =
    R"J({"slot":"main","primitive":"slider.main","kernel":"slider","length":"fill","props":{"label":"Fan","min":20,"max":100,"step":5,"value":40,"unit":"%"},"state":{"value":40,"enabled":true}})J";
static const char* kTextItem =
    R"J({"slot":"detail","primitive":"text.detail","kernel":"text.detail","props":{"text":"40%"},"state":{"text":"40%"}})J";

static std::string BaseRow() {
    return std::string(R"J({"provider":"local.fan","title":"Fan","order":20,"online":true,"id":"fan","template":"inline-slider","items":[)J") +
           kIconItem + "," + kSliderItem + "," + kTextItem + R"J(],"layoutRev":1,"leaseEpoch":1})J";
}

static std::string BaseTile() {
    return R"J({"provider":"local.fan","providerTitle":"Fan","title":"Power","order":20,"online":true,"id":"power","kind":"toggle","glyph":"\ue7e8","active":false,"layoutRev":1,"leaseEpoch":1})J";
}

static std::string RootPrefix() {
    return std::string(R"J({"proto":2,"schemaVersion":2,"catalogVersion":"2026.12.26.2","catalogHash":")J") + kHashA +
           R"J(","hubInstanceId":")J" + kHubA + R"J(","seq":7,"connected":true,"rows":[)J";
}

static std::string Compose(const std::string& rows, const std::string& tiles) {
    return RootPrefix() + rows + R"J(],"tiles":[)J" + tiles + "]}";
}

static std::string BaseSnapshot() { return Compose(BaseRow(), BaseTile()); }
static std::string BaseWithRow(const std::string& row) { return Compose(row, BaseTile()); }
static std::string BaseWithTile(const std::string& tile) { return Compose(BaseRow(), tile); }

// Generic row/tile/item builders for quota and multi-provider checks.
static std::string IconItemJson(const std::string& slot, const char* glyph = "A") {
    return "{\"slot\":\"" + slot +
           "\",\"primitive\":\"icon.lead\",\"kernel\":\"icon\",\"props\":{\"glyph\":\"" + std::string(glyph) + "\"}}";
}

static std::string SliderItemJson(const std::string& slot) {
    return "{\"slot\":\"" + slot +
           "\",\"primitive\":\"slider.main\",\"kernel\":\"slider\",\"length\":\"fill\",\"props\":{\"label\":\"L\","
           "\"min\":0,\"max\":10,\"step\":1,\"value\":1,\"unit\":\"\"},\"state\":{\"value\":1,\"enabled\":true}}";
}

static std::string ButtonItemJson(const std::string& slot) {
    return "{\"slot\":\"" + slot +
           "\",\"primitive\":\"button.icon\",\"kernel\":\"button.icon\",\"props\":{\"glyph\":\"B\",\"label\":\"B\"},"
           "\"state\":{\"enabled\":true}}";
}

static std::string TextItemJson(const std::string& slot, const std::string& text = "x") {
    return "{\"slot\":\"" + slot +
           "\",\"primitive\":\"text.detail\",\"kernel\":\"text.detail\",\"props\":{\"text\":\"" + text +
           "\"},\"state\":{\"text\":\"" + text + "\"}}";
}

static std::string RowJson(const std::string& provider, const std::string& id, const std::string& itemsJson,
                           const std::string& title = "Provider", int order = 10, bool online = true,
                           const std::string& templateId = "flex-left", int layoutRev = 1, int leaseEpoch = 1) {
    std::string s;
    s += "{\"provider\":\"" + provider + "\"";
    s += ",\"title\":\"" + title + "\"";
    s += ",\"order\":" + std::to_string(order);
    s += ",\"online\":" + std::string(online ? "true" : "false");
    s += ",\"id\":\"" + id + "\"";
    s += ",\"template\":\"" + templateId + "\"";
    s += ",\"items\":[" + itemsJson + "]";
    s += ",\"layoutRev\":" + std::to_string(layoutRev);
    s += ",\"leaseEpoch\":" + std::to_string(leaseEpoch) + "}";
    return s;
}

static std::string TileJson(const std::string& provider, const std::string& id, const std::string& kind,
                            bool active, const std::string& providerTitle = "Provider", int order = 10,
                            bool online = true, int layoutRev = 1, int leaseEpoch = 1) {
    std::string s;
    s += "{\"provider\":\"" + provider + "\"";
    s += ",\"providerTitle\":\"" + providerTitle + "\"";
    s += ",\"title\":\"Tile\"";
    s += ",\"order\":" + std::to_string(order);
    s += ",\"online\":" + std::string(online ? "true" : "false");
    s += ",\"id\":\"" + id + "\"";
    s += ",\"kind\":\"" + kind + "\"";
    s += ",\"glyph\":\"T\"";
    if (kind != "action") s += std::string(",\"active\":") + (active ? "true" : "false");
    s += ",\"layoutRev\":" + std::to_string(layoutRev);
    s += ",\"leaseEpoch\":" + std::to_string(leaseEpoch) + "}";
    return s;
}

static std::string Join(const std::vector<std::string>& parts) {
    std::string out;
    for (size_t i = 0; i < parts.size(); ++i) {
        if (i) out.push_back(',');
        out += parts[i];
    }
    return out;
}

// ---------------------------------------------------------------------------
// Harness helpers
// ---------------------------------------------------------------------------
static V2Snapshot MakeSentinel() {
    V2Snapshot s;
    s.proto = 99;
    s.schemaVersion = 98;
    s.catalogVersion = "sentinel-version";
    s.catalogHash = std::string(64, 'f');
    s.hubInstanceId = std::string(32, 'e');
    s.seq = 123456789u;
    s.connected = false;
    V2SnapshotRow r;
    r.provider = "sentinel.provider";
    r.title = "Sentinel";
    r.order = -321;
    r.online = true;
    r.id = "sentinel-row";
    r.templateId = "sentinel-template";
    r.layoutRev = 55;
    r.leaseEpoch = 66;
    V2SnapshotItem it;
    it.slot = "sentinel-slot";
    it.primitive = "sentinel.prim";
    it.kernel = V2SnapshotKernel::ButtonIcon;
    it.button.glyph = "S";
    it.button.label = "sentinel";
    it.button.enabled = true;
    r.items.push_back(it);
    s.rows.push_back(r);
    V2SnapshotTile t;
    t.provider = "sentinel.provider";
    t.providerTitle = "Sentinel";
    t.title = "Sentinel Tile";
    t.order = 77;
    t.online = true;
    t.id = "sentinel-tile";
    t.kind = V2TileKind::ToggleSplit;
    t.glyph = "S";
    t.active = true;
    t.hasActive = true;
    t.layoutRev = 8;
    t.leaseEpoch = 9;
    s.tiles.push_back(t);
    return s;
}

static bool IsSentinel(const V2Snapshot& s) {
    if (s.proto != 99 || s.schemaVersion != 98 || s.catalogVersion != "sentinel-version" ||
        s.catalogHash != std::string(64, 'f') || s.hubInstanceId != std::string(32, 'e') || s.seq != 123456789u ||
        s.connected != false || s.rows.size() != 1 || s.tiles.size() != 1)
        return false;
    const V2SnapshotRow& r = s.rows[0];
    if (r.provider != "sentinel.provider" || r.title != "Sentinel" || r.order != -321 || !r.online ||
        r.id != "sentinel-row" || r.templateId != "sentinel-template" || r.layoutRev != 55 || r.leaseEpoch != 66 ||
        r.items.size() != 1)
        return false;
    const V2SnapshotItem& it = r.items[0];
    if (it.slot != "sentinel-slot" || it.primitive != "sentinel.prim" || it.kernel != V2SnapshotKernel::ButtonIcon ||
        it.button.glyph != "S" || it.button.label != "sentinel" || !it.button.enabled)
        return false;
    const V2SnapshotTile& t = s.tiles[0];
    return t.provider == "sentinel.provider" && t.providerTitle == "Sentinel" && t.title == "Sentinel Tile" &&
           t.order == 77 && t.online && t.id == "sentinel-tile" && t.kind == V2TileKind::ToggleSplit && t.glyph == "S" &&
           t.active && t.hasActive && t.layoutRev == 8 && t.leaseEpoch == 9;
}

static void Reject(const char* name, const std::string& bytes, const char* code, const std::string& path = std::string(),
                   int wantLine = 0, int wantCol = 0) {
    ++checks;
    V2Snapshot out = MakeSentinel();
    V2SnapshotError err;
    err.code = "prefill";
    err.path = "prefill";
    err.detail = "prefill";
    err.line = -1;
    err.column = -1;
    const bool ok = ParseV2SnapshotUtf8(bytes, out, &err);
    bool pass = !ok && err.code == code && !err.detail.empty() && err.line >= 0 && err.column >= 0 && IsSentinel(out);
    if (!path.empty() && err.path != path) pass = false;
    if (wantLine > 0 && err.line != wantLine) pass = false;
    if (wantCol > 0 && err.column != wantCol) pass = false;
    if (!pass) {
        std::printf("FAIL reject %s: want code=%s path=%s line=%d col=%d | got ok=%d code=%s path=%s line=%d col=%d detail=%s sentinel=%d\n",
                    name, code, path.empty() ? "*" : path.c_str(), wantLine, wantCol, ok ? 1 : 0, err.code.c_str(), err.path.c_str(),
                    err.line, err.column, err.detail.c_str(), IsSentinel(out) ? 1 : 0);
        ++fails;
    }
}

static bool Accept(const char* name, const std::string& bytes, V2Snapshot& out) {
    ++checks;
    V2SnapshotError err;
    err.code = "prefill";
    err.path = "prefill";
    err.detail = "prefill";
    err.line = 9;
    err.column = 9;
    const bool ok = ParseV2SnapshotUtf8(bytes, out, &err);
    const bool pass = ok && err.Ok() && err.path.empty() && err.detail.empty() && err.line == 0 && err.column == 0;
    if (!pass) {
        std::printf("FAIL accept %s: ok=%d error=%s\n", name, ok ? 1 : 0, err.Summary().c_str());
        ++fails;
    }
    return ok;
}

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

static std::string RepLast(std::string src, const std::string& from, const std::string& to) {
    const size_t pos = src.rfind(from);
    if (pos == std::string::npos) {
        std::printf("FAIL test-fixture pattern not found (last): %s\n", from.c_str());
        ++fails;
        return src;
    }
    src.replace(pos, from.size(), to);
    return src;
}

static std::string RepAll(std::string src, const std::string& from, const std::string& to) {
    size_t pos = 0;
    bool found = false;
    while ((pos = src.find(from, pos)) != std::string::npos) {
        src.replace(pos, from.size(), to);
        pos += to.size();
        found = true;
    }
    if (!found) {
        std::printf("FAIL test-fixture pattern not found (all): %s\n", from.c_str());
        ++fails;
    }
    return src;
}

// JSON string encoder for test values. Bytes >= 0x20 pass through unchanged so
// raw UTF-8 and raw control-byte tests can be built explicitly.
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

// ===========================================================================
// 1. Real deckhub2 fixtures
// ===========================================================================
static void TestRealFixtures() {
    const std::string real = kRealFull;
    CHECK(real.size() > 3000 && real.size() < kV2SnapshotMaxFrameBytes);
    V2Snapshot s;
    if (!Accept("real full snapshot", real, s)) return;
    CHECK(s.proto == 2 && s.schemaVersion == 2);
    CHECK_STR(s.catalogVersion, "2026.12.26.2");
    CHECK_STR(s.catalogHash, "528c4cd9d2f562b62b155b57805dfe36f02204987001c0b39ffb0ca7dcad52f7");
    CHECK_STR(s.hubInstanceId, "0123456789abcdef0123456789abcdef");
    CHECK(s.seq == 3 && s.connected);
    CHECK(s.rows.size() == 5 && s.tiles.size() == 3);

    // Row 0: local.pump, published with 57.565 which the Hub quantizes to 58.
    const V2SnapshotRow& pump = s.rows[0];
    CHECK_STR(pump.provider, "local.pump");
    CHECK_STR(pump.title, "Pump \xE6\xB3\xB5");
    CHECK(pump.order == 5 && pump.online);
    CHECK_STR(pump.id, "pump");
    CHECK_STR(pump.templateId, "inline-slider");
    CHECK(pump.layoutRev == 1 && pump.leaseEpoch == 1);
    CHECK(pump.items.size() == 1);
    CHECK_STR(pump.items[0].slot, "main");
    CHECK_STR(pump.items[0].primitive, "slider.main");
    CHECK(pump.items[0].kernel == V2SnapshotKernel::Slider);
    CHECK(pump.items[0].slider.length.fill && pump.items[0].slider.length.dip == 0);
    CHECK_STR(pump.items[0].slider.props.label, "Pump");
    CHECK_STR(pump.items[0].slider.props.unit, "kPa");
    CHECK(pump.items[0].slider.props.minMilli == 0);
    CHECK(pump.items[0].slider.props.maxMilli == 1000000);
    CHECK(pump.items[0].slider.props.stepMilli == 1000);
    CHECK(pump.items[0].slider.props.valueMilli == 58000);
    CHECK(pump.items[0].slider.state.valueMilli == 58000 && pump.items[0].slider.state.enabled);

    // Row 1: local.fan fixed row with state patches applied.
    const V2SnapshotRow& fan = s.rows[1];
    CHECK_STR(fan.provider, "local.fan");
    CHECK_STR(fan.title, "Fan Control \xE9\xA3\x8E\xE6\x89\x87");
    CHECK(fan.order == 20 && fan.online);
    CHECK_STR(fan.id, "fan");
    CHECK_STR(fan.templateId, "inline-slider");
    CHECK(fan.items.size() == 3);
    CHECK(fan.items[0].kernel == V2SnapshotKernel::Icon);
    CHECK_STR(fan.items[0].slot, "lead");
    CHECK_STR(fan.items[0].primitive, "icon.lead");
    CHECK_STR(fan.items[0].icon.glyph, "\xEE\xA7\x8A");
    CHECK(fan.items[1].kernel == V2SnapshotKernel::Slider);
    CHECK_STR(fan.items[1].slider.props.label, "Fan");
    CHECK_STR(fan.items[1].slider.props.unit, "%");
    CHECK(fan.items[1].slider.props.minMilli == 20000);
    CHECK(fan.items[1].slider.props.maxMilli == 100000);
    CHECK(fan.items[1].slider.props.stepMilli == 5000);
    CHECK(fan.items[1].slider.props.valueMilli == 40000);
    CHECK(fan.items[1].slider.state.valueMilli == 60000);
    CHECK(!fan.items[1].slider.state.enabled);
    CHECK(fan.items[2].kernel == V2SnapshotKernel::TextDetail);
    CHECK_STR(fan.items[2].primitive, "text.detail");
    CHECK_STR(fan.items[2].text.propsText, "40%");
    CHECK_STR(fan.items[2].text.stateText, "2400 RPM \xE8\xBD\xAC");

    // Row 2: local.fan/pump.
    const V2SnapshotRow& fanPump = s.rows[2];
    CHECK_STR(fanPump.provider, "local.fan");
    CHECK_STR(fanPump.id, "pump");
    CHECK(fanPump.items.size() == 2);
    CHECK_STR(fanPump.items[0].icon.glyph, "\xEE\xA5\x85");
    CHECK(fanPump.items[1].slider.props.valueMilli == 5000);
    CHECK_STR(fanPump.items[1].slider.props.unit, "x");

    // Row 3: local.fan/ctl flex-left with a fixed 140 DIP slider and 2 buttons.
    const V2SnapshotRow& ctl = s.rows[3];
    CHECK_STR(ctl.id, "ctl");
    CHECK_STR(ctl.templateId, "flex-left");
    CHECK(ctl.items.size() == 4);
    CHECK_STR(ctl.items[0].slot, "kind");
    CHECK(ctl.items[0].kernel == V2SnapshotKernel::Icon);
    CHECK_STR(ctl.items[1].slot, "level");
    CHECK(ctl.items[1].kernel == V2SnapshotKernel::Slider);
    CHECK(!ctl.items[1].slider.length.fill && ctl.items[1].slider.length.dip == 140);
    CHECK_STR(ctl.items[1].slider.props.label, "Level");
    CHECK_STR(ctl.items[1].slider.props.unit, "");
    CHECK(ctl.items[2].kernel == V2SnapshotKernel::ButtonIcon);
    CHECK_STR(ctl.items[2].slot, "boost");
    CHECK_STR(ctl.items[2].primitive, "button.icon");
    CHECK_STR(ctl.items[2].button.glyph, "\xEE\x9D\xA8");
    CHECK_STR(ctl.items[2].button.label, "Boost");
    CHECK(ctl.items[2].button.enabled);
    CHECK(ctl.items[3].kernel == V2SnapshotKernel::ButtonIcon);
    CHECK_STR(ctl.items[3].slot, "reset");
    CHECK_STR(ctl.items[3].button.glyph, "\xEE\x9D\xB7");
    CHECK_STR(ctl.items[3].button.label, "Reset");
    CHECK(ctl.items[3].button.enabled);

    // Row 4: local.fan/readout text + button.
    const V2SnapshotRow& readout = s.rows[4];
    CHECK_STR(readout.id, "readout");
    CHECK(readout.items.size() == 3);
    CHECK(readout.items[1].kernel == V2SnapshotKernel::TextDetail);
    CHECK_STR(readout.items[1].text.propsText, "idle");
    CHECK_STR(readout.items[1].text.stateText, "idle");
    CHECK(readout.items[2].kernel == V2SnapshotKernel::ButtonIcon);
    CHECK_STR(readout.items[2].button.label, "Ack");

    // Tiles sorted by id within the provider: mode, power, sync.
    const V2SnapshotTile& mode = s.tiles[0];
    CHECK_STR(mode.provider, "local.fan");
    CHECK_STR(mode.providerTitle, "Fan Control \xE9\xA3\x8E\xE6\x89\x87");
    CHECK_STR(mode.id, "mode");
    CHECK(mode.kind == V2TileKind::ToggleSplit && mode.hasActive && mode.active);
    CHECK_STR(mode.title, "Mode");
    CHECK_STR(mode.glyph, "\xEE\x9F\xB4");
    CHECK(mode.order == 20 && mode.online && mode.layoutRev == 1 && mode.leaseEpoch == 1);
    const V2SnapshotTile& power = s.tiles[1];
    CHECK_STR(power.id, "power");
    CHECK(power.kind == V2TileKind::Toggle && power.hasActive && !power.active);
    CHECK_STR(power.title, "Power");
    CHECK_STR(power.glyph, "\xEE\x9F\xA8");
    const V2SnapshotTile& sync = s.tiles[2];
    CHECK_STR(sync.id, "sync");
    CHECK(sync.kind == V2TileKind::Action);
    CHECK(!sync.hasActive && !sync.active);
    CHECK_STR(sync.title, "Sync");
    CHECK_STR(sync.glyph, "\xEE\x9C\xAC");

    // Find helpers.
    const V2SnapshotRow* found = s.FindRow("local.fan", "ctl");
    CHECK(found != nullptr && found == &s.rows[3]);
    CHECK(s.FindRow("local.fan", "nope") == nullptr);
    CHECK(s.FindRow("local.pump", "ctl") == nullptr);
    const V2SnapshotTile* foundTile = s.FindTile("local.fan", "mode");
    CHECK(foundTile != nullptr && foundTile == &s.tiles[0]);
    CHECK(s.FindTile("local.fan", "nope") == nullptr);

    // Frame delimiter: '\n' after the body is JSON whitespace inside the budget.
    V2Snapshot withNewline;
    CHECK(Accept("real snapshot + newline delimiter", real + "\n", withNewline));
    CHECK(withNewline.rows.size() == 5 && withNewline.tiles.size() == 3 && withNewline.seq == 3);
    V2Snapshot paddedSpaces;
    CHECK(Accept("real snapshot + surrounding JSON whitespace", std::string(" \t\r\n") + real + " \n", paddedSpaces));
    CHECK(paddedSpaces.rows.size() == 5);

    // Real offline snapshot: Hub keeps rows/tiles with online:false.
    std::string offline = RepAll(real, R"("online":true)", R"("online":false)");
    CHECK(offline.find(R"("online":true)") == std::string::npos);
    V2Snapshot off;
    if (Accept("real offline snapshot", offline, off)) {
        CHECK(off.rows.size() == 5 && off.tiles.size() == 3 && off.connected);
        bool allOffline = true;
        for (const auto& r : off.rows) allOffline = allOffline && !r.online;
        for (const auto& t : off.tiles) allOffline = allOffline && !t.online;
        CHECK(allOffline);
        CHECK(off.tiles[0].hasActive && off.tiles[0].active);
    }

    // Conflicting online within one provider (real wire never does this):
    // only the first local.fan row is flipped to offline.
    std::string partial = Rep(real, R"("order":20,"online":true,"id":"fan")", R"("order":20,"online":false,"id":"fan")");
    Reject("real snapshot provider online conflict", partial, "snapshot_provider_mismatch", "$.rows[2].online");

    // Real empty snapshot.
    V2Snapshot empty;
    if (Accept("real empty snapshot", kRealEmpty, empty)) {
        CHECK_STR(empty.hubInstanceId, "fedcba9876543210fedcba9876543210");
        CHECK(empty.seq == 0 && empty.connected && empty.rows.empty() && empty.tiles.empty());
        CHECK_STR(empty.catalogVersion, "2026.12.26.2");
    }

    // Real no-catalog snapshot: catalog identity is JSON null -> fail closed.
    Reject("real no-catalog snapshot", kRealNoCatalog, "snapshot_catalog_unavailable", "$.catalogVersion");

    // HTTP /v2/snapshot debug envelope is not the bridge frame.
    Reject("HTTP debug envelope is not a wire frame", kRealDebugEnvelope, "snapshot_unknown_field", "$.snapshot");
}

// ===========================================================================
// 2. JSON layer / frame size / UTF-8
// ===========================================================================
static void TestDocumentErrors() {
    const std::string base = BaseSnapshot();
    V2Snapshot ok;
    if (!Accept("ASCII base fixture", base, ok)) return;
    CHECK(ok.rows.size() == 1 && ok.tiles.size() == 1);

    Reject("empty document", "", "snapshot_invalid_json", "$", 1, 1);
    Reject("whitespace only", "  \n\t\r ", "snapshot_invalid_json");
    Reject("truncated object", base.substr(0, base.size() - 1), "snapshot_invalid_json");
    Reject("truncated mid string", base.substr(0, 40), "snapshot_invalid_json");
    Reject("trailing garbage", base + "x", "snapshot_invalid_json");
    Reject("trailing second document", base + base, "snapshot_invalid_json");
    Reject("trailing comma root", Rep(base, "}", ",}"), "snapshot_invalid_json");
    Reject("missing colon", Rep(base, R"("proto":2)", R"("proto" 2)"), "snapshot_invalid_json");
    Reject("missing comma", Rep(base, R"("proto":2,"schemaVersion")", R"("proto":2 "schemaVersion")"), "snapshot_invalid_json");
    Reject("single quotes", Rep(base, R"("proto":2)", R"('proto':2)"), "snapshot_invalid_json");
    Reject("comment not allowed", "/*x*/" + base, "snapshot_invalid_json");
    Reject("bad literal", Rep(base, R"("connected":true)", R"("connected":tru)"), "snapshot_invalid_json");
    Reject("True is not JSON", Rep(base, R"("connected":true)", R"("connected":True)"), "snapshot_invalid_json");
    Reject("NaN is not JSON", Rep(base, R"("min":20)", R"("min":NaN)"), "snapshot_invalid_json");
    Reject("Infinity is not JSON", Rep(base, R"("min":20)", R"("min":Infinity)"), "snapshot_invalid_json");
    Reject("leading zero", Rep(base, R"("order":20)", R"("order":020)"), "snapshot_invalid_json");
    Reject("bare minus", Rep(base, R"("order":20)", R"("order":-)"), "snapshot_invalid_json");
    Reject("missing fraction digits", Rep(base, R"("order":20)", R"("order":2.)"), "snapshot_invalid_json");
    Reject("missing exponent digits", Rep(base, R"("order":20)", R"("order":2e)"), "snapshot_invalid_json");
    Reject("plus sign not JSON", Rep(base, R"("order":20)", R"("order":+20)"), "snapshot_invalid_json");
    Reject("raw newline in string", Rep(base, R"J("title":"Fan")J", std::string("\"title\":\"Fa\nn\"")), "snapshot_invalid_json");
    Reject("raw tab in string", Rep(base, R"J("title":"Fan")J", std::string("\"title\":\"Fa\tn\"")), "snapshot_invalid_json");
    Reject("raw US control in string", Rep(base, R"J("title":"Fan")J", std::string("\"title\":\"Fa\x1Fn\"")), "snapshot_invalid_json");
    Reject("raw DEL is legal JSON but invalid text", Rep(base, R"J("title":"Fan")J", std::string("\"title\":\"Fa\x7Fn\"")), "snapshot_invalid_title", "$.rows[0].title");
    Reject("bad escape", Rep(base, R"J("text":"40%")J", R"J("text":"40\x%")J"), "snapshot_invalid_json");
    Reject("bad unicode escape", Rep(base, R"J("glyph":"\ue9ca")J", R"J("glyph":"\u12G4")J"), "snapshot_invalid_json");
    Reject("truncated unicode escape", Rep(base, R"J("glyph":"\ue9ca")J", R"J("glyph":"\u12)J"), "snapshot_invalid_json");
    Reject("unterminated string escape", std::string("{\"proto\":2,\"x\":\"abc\\"), "snapshot_invalid_json");
    Reject("missing comma between members", Rep(base, R"J("online":true,"id")J", R"J("online":true "id")J"), "snapshot_invalid_json");
    Reject("not an object root", "[]", "snapshot_invalid_type", "$");
    Reject("number root", "2", "snapshot_invalid_type", "$");
    Reject("null root", "null", "snapshot_invalid_type", "$");
    Reject("string root", "\"hello\"", "snapshot_invalid_type", "$");
    Reject("true root", "true", "snapshot_invalid_type", "$");

    // UTF-8 BOM, malformed UTF-8 forms and raw control bytes.
    Reject("UTF-8 BOM", std::string("\xEF\xBB\xBF") + base, "snapshot_bom", "$");
    Reject("raw 0xFF byte in string", Rep(base, R"J("title":"Fan")J", std::string("\"title\":\"F\xFFn\"")), "snapshot_invalid_utf8", "$");
    Reject("overlong UTF-8", Rep(base, R"J("title":"Fan")J", std::string("\"title\":\"F\xC0\xAFn\"")), "snapshot_invalid_utf8", "$");
    Reject("UTF-8 encoded surrogate", Rep(base, R"J("title":"Fan")J", std::string("\"title\":\"F\xED\xA0\x80n\"")), "snapshot_invalid_utf8", "$");
    Reject("truncated UTF-8 sequence", Rep(base, R"J("title":"Fan")J", std::string("\"title\":\"F\xE4\xB8\"")), "snapshot_invalid_utf8", "$");
    Reject("stray continuation", base + std::string("\x80"), "snapshot_invalid_utf8", "$");
    Reject("escaped lone surrogate is valid JSON then rejected as text",
           Rep(base, R"J("title":"Fan")J", R"J("title":"Fan\ud800")J"), "snapshot_invalid_title", "$.rows[0].title");

    // Duplicate keys at any depth (decoded key names count, too).
    Reject("duplicate root key", Rep(base, R"("proto":2)", R"("proto":2,"proto":2)"), "snapshot_duplicate_key", "$");
    Reject("duplicate root key via escape", Rep(base, R"("proto":2)", R"("proto":2,"\u0070roto":2)"), "snapshot_duplicate_key", "$");
    Reject("duplicate row key", Rep(base, R"("id":"fan")", R"("id":"fan","id":"other")"), "snapshot_duplicate_key", "$");
    Reject("duplicate props key", Rep(base, R"("label":"Fan")", R"("label":"Fan","label":"Other")"), "snapshot_duplicate_key", "$");
    Reject("duplicate state key", Rep(base, R"("enabled":true)", R"("enabled":true,"enabled":false)"), "snapshot_duplicate_key", "$");
    Reject("duplicate tile key", Rep(base, R"("active":false)", R"("active":false,"active":false)"), "snapshot_duplicate_key", "$");

    // Nesting depth: >16 rejected before semantic validation.
    Reject("depth 17", std::string(17, '[') + "1" + std::string(17, ']'), "snapshot_depth_exceeded", "$");
    Reject("deep unknown payload", R"({"proto":2,"x":)" + std::string(20, '[') + std::string(20, ']') + "}", "snapshot_depth_exceeded", "$");

    // Frame budget: exactly 262144 bytes is accepted, one more is rejected.
    std::string atLimit = base;
    atLimit.append(kV2SnapshotMaxFrameBytes - atLimit.size(), ' ');
    CHECK(atLimit.size() == kV2SnapshotMaxFrameBytes);
    V2Snapshot maxOk;
    CHECK(Accept("frame exactly 262144 bytes", atLimit, maxOk));
    CHECK(maxOk.rows.size() == 1 && maxOk.tiles.size() == 1);
    std::string overLimit = atLimit + " ";
    CHECK(overLimit.size() == kV2SnapshotMaxFrameBytes + 1);
    Reject("frame 262145 bytes", overLimit, "snapshot_too_large", "$");
    Reject("huge garbage rejected by size first", std::string(kV2SnapshotMaxFrameBytes + 100, '\xFF'), "snapshot_too_large", "$");
    Reject("oversized even with valid prefix", base + std::string(kV2SnapshotMaxFrameBytes, ' '), "snapshot_too_large", "$");

    // A NUL byte inside the raw stream is not JSON whitespace.
    Reject("raw NUL after document", base + std::string("\0", 1), "snapshot_invalid_json");
    Reject("UTF-16 BOM bytes", std::string("\xFF\xFE", 2) + base, "snapshot_invalid_utf8", "$");
}

// ===========================================================================
// 3. Root scalar fields (protocol / schema / identity / seq / connected)
// ===========================================================================
static void TestRootScalars() {
    const std::string base = BaseSnapshot();
    const std::string empty = Compose("", "");
    {
        V2Snapshot e;
        if (Accept("empty minimal fixture", empty, e)) {
            CHECK(e.rows.empty() && e.tiles.empty() && e.seq == 7 && e.connected);
        }
    }
    auto replVal = [&](const std::string& token, const std::string& rawValue) {
        const size_t pos = base.find(token);
        if (pos == std::string::npos) { ++fails; std::printf("FAIL missing token %s\n", token.c_str()); return base; }
        std::string out = base;
        out.replace(pos, token.size(), rawValue);
        return out;
    };
    Reject("proto 1", replVal(R"("proto":2)", R"("proto":1)"), "snapshot_unsupported_proto", "$.proto");
    Reject("proto 3", replVal(R"("proto":2)", R"("proto":3)"), "snapshot_unsupported_proto", "$.proto");
    Reject("proto 0", replVal(R"("proto":2)", R"("proto":0)"), "snapshot_unsupported_proto", "$.proto");
    Reject("proto -1", replVal(R"("proto":2)", R"("proto":-1)"), "snapshot_unsupported_proto", "$.proto");
    Reject("proto int64 overflow", replVal(R"("proto":2)", R"("proto":99999999999999999999999999)"), "snapshot_unsupported_proto", "$.proto");
    Reject("proto string", replVal(R"("proto":2)", R"("proto":"2")"), "snapshot_invalid_type", "$.proto");
    Reject("proto null", replVal(R"("proto":2)", R"("proto":null)"), "snapshot_invalid_type", "$.proto");
    Reject("proto bool", replVal(R"("proto":2)", R"("proto":true)"), "snapshot_invalid_type", "$.proto");
    Reject("proto array", replVal(R"("proto":2)", R"("proto":[2])"), "snapshot_invalid_type", "$.proto");
    Reject("proto fraction", replVal(R"("proto":2)", R"("proto":2.0)"), "snapshot_invalid_type", "$.proto");
    Reject("proto exponent", replVal(R"("proto":2)", R"("proto":2e0)"), "snapshot_invalid_type", "$.proto");

    Reject("schema 1", replVal(R"("schemaVersion":2)", R"("schemaVersion":1)"), "snapshot_unsupported_schema", "$.schemaVersion");
    Reject("schema 3", replVal(R"("schemaVersion":2)", R"("schemaVersion":3)"), "snapshot_unsupported_schema", "$.schemaVersion");
    Reject("schema -1", replVal(R"("schemaVersion":2)", R"("schemaVersion":-1)"), "snapshot_unsupported_schema", "$.schemaVersion");
    Reject("schema overflow", replVal(R"("schemaVersion":2)", R"("schemaVersion":99999999999999999999999999)"), "snapshot_unsupported_schema", "$.schemaVersion");
    Reject("schema string", replVal(R"("schemaVersion":2)", R"("schemaVersion":"2")"), "snapshot_invalid_type", "$.schemaVersion");
    Reject("schema null", replVal(R"("schemaVersion":2)", R"("schemaVersion":null)"), "snapshot_invalid_type", "$.schemaVersion");
    Reject("schema fraction", replVal(R"("schemaVersion":2)", R"("schemaVersion":2.0)"), "snapshot_invalid_type", "$.schemaVersion");
    Reject("schema exponent", replVal(R"("schemaVersion":2)", R"("schemaVersion":2E0)"), "snapshot_invalid_type", "$.schemaVersion");

    const std::string verTok = R"("catalogVersion":"2026.12.26.2")";
    auto ver = [&](const std::string& rawJsonValue) { return replVal(verTok, R"("catalogVersion":)" + rawJsonValue); };
    Reject("catalogVersion null", ver("null"), "snapshot_catalog_unavailable", "$.catalogVersion");
    Reject("catalogVersion number", ver("5"), "snapshot_invalid_type", "$.catalogVersion");
    Reject("catalogVersion bool", ver("true"), "snapshot_invalid_type", "$.catalogVersion");
    Reject("catalogVersion object", ver("{}"), "snapshot_invalid_type", "$.catalogVersion");
    for (const char* bad : { "", ".ver", "-ver", "_ver", "a b", "a/b", "a:b", "ver!", "ver@1", "v\xC3\xA9", "a\nb" }) {
        Reject("catalogVersion bad pattern", ver(JsonQuote(bad)), "snapshot_invalid_catalog_version", "$.catalogVersion");
    }
    Reject("catalogVersion 33 chars", ver(JsonQuote(std::string(33, 'a'))), "snapshot_invalid_catalog_version", "$.catalogVersion");
    {
        const std::string v32 = "A" + std::string(31, 'z');
        V2Snapshot s;
        if (Accept("catalogVersion 32 chars boundary", ver(JsonQuote(v32)), s)) CHECK_STR(s.catalogVersion, v32);
        const std::string longOk = "V1._-abc";
        CHECK(Accept("catalogVersion punctuation set", ver(JsonQuote(longOk)), s));
        CHECK_STR(s.catalogVersion, longOk);
    }

    const std::string hashTok = std::string(R"("catalogHash":")") + kHashA + "\"";
    auto hash = [&](const std::string& rawJsonValue) { return replVal(hashTok, R"("catalogHash":)" + rawJsonValue); };
    Reject("catalogHash null", hash("null"), "snapshot_catalog_unavailable", "$.catalogHash");
    Reject("catalogHash number", hash("5"), "snapshot_invalid_type", "$.catalogHash");
    Reject("catalogHash array", hash("[]"), "snapshot_invalid_type", "$.catalogHash");
    Reject("catalogHash empty", hash("\"\""), "snapshot_invalid_catalog_hash", "$.catalogHash");
    Reject("catalogHash 63 chars", hash(JsonQuote(std::string(63, 'a'))), "snapshot_invalid_catalog_hash", "$.catalogHash");
    Reject("catalogHash 65 chars", hash(JsonQuote(std::string(65, 'a'))), "snapshot_invalid_catalog_hash", "$.catalogHash");
    Reject("catalogHash uppercase A", hash(JsonQuote("A" + std::string(63, 'a'))), "snapshot_invalid_catalog_hash", "$.catalogHash");
    Reject("catalogHash uppercase F", hash(JsonQuote(std::string(63, 'a') + "F")), "snapshot_invalid_catalog_hash", "$.catalogHash");
    Reject("catalogHash non-hex g", hash(JsonQuote(std::string(63, 'a') + "g")), "snapshot_invalid_catalog_hash", "$.catalogHash");
    Reject("catalogHash prefix 0x", hash(JsonQuote("0x" + std::string(62, 'a'))), "snapshot_invalid_catalog_hash", "$.catalogHash");
    Reject("catalogHash whitespace", hash(JsonQuote(" " + std::string(63, 'a'))), "snapshot_invalid_catalog_hash", "$.catalogHash");
    {
        V2Snapshot s;
        const std::string allDigits(64, '0');
        CHECK(Accept("catalogHash all-zero hex accepted structurally", hash(JsonQuote(allDigits)), s));
        CHECK_STR(s.catalogHash, allDigits);
        const std::string mixed = "0123456789abcdef" + std::string(48, 'f');
        CHECK(Accept("catalogHash mixed hex", hash(JsonQuote(mixed)), s));
        CHECK_STR(s.catalogHash, mixed);
    }

    const std::string hubTok = std::string(R"("hubInstanceId":")") + kHubA + "\"";
    auto hub = [&](const std::string& rawJsonValue) { return replVal(hubTok, R"("hubInstanceId":)" + rawJsonValue); };
    Reject("hubInstanceId null", hub("null"), "snapshot_invalid_type", "$.hubInstanceId");
    Reject("hubInstanceId number", hub("123"), "snapshot_invalid_type", "$.hubInstanceId");
    Reject("hubInstanceId empty", hub("\"\""), "snapshot_invalid_hub_instance", "$.hubInstanceId");
    Reject("hubInstanceId 31 chars", hub(JsonQuote(std::string(31, 'a'))), "snapshot_invalid_hub_instance", "$.hubInstanceId");
    Reject("hubInstanceId 33 chars", hub(JsonQuote(std::string(33, 'a'))), "snapshot_invalid_hub_instance", "$.hubInstanceId");
    Reject("hubInstanceId uppercase", hub(JsonQuote(std::string(32, 'A'))), "snapshot_invalid_hub_instance", "$.hubInstanceId");
    Reject("hubInstanceId nonhex", hub(JsonQuote(std::string(31, 'a') + "g")), "snapshot_invalid_hub_instance", "$.hubInstanceId");
    Reject("hubInstanceId dashed uuid", hub(JsonQuote("01234567-89ab-cdef-0123-456789abcdef")), "snapshot_invalid_hub_instance", "$.hubInstanceId");
    {
        V2Snapshot s;
        const std::string upperDigits = "0123456789abcdef" + std::string(16, '0');
        CHECK(Accept("hubInstanceId 32 lowercase hex", hub(JsonQuote(upperDigits)), s));
        CHECK_STR(s.hubInstanceId, upperDigits);
    }

    const std::string seqTok = R"("seq":7)";
    auto seq = [&](const std::string& rawJsonValue) { return replVal(seqTok, R"("seq":)" + rawJsonValue); };
    Reject("seq negative", seq("-1"), "snapshot_invalid_seq", "$.seq");
    Reject("seq negative huge", seq("-18446744073709551615"), "snapshot_invalid_seq", "$.seq");
    Reject("seq overflow", seq("18446744073709551616"), "snapshot_invalid_seq", "$.seq");
    Reject("seq huge overflow", seq("9999999999999999999999999999999999999999"), "snapshot_invalid_seq", "$.seq");
    Reject("seq fraction", seq("1.5"), "snapshot_invalid_type", "$.seq");
    Reject("seq integer-valued fraction", seq("1.0"), "snapshot_invalid_type", "$.seq");
    Reject("seq exponent", seq("1e3"), "snapshot_invalid_type", "$.seq");
    Reject("seq string", seq("\"7\""), "snapshot_invalid_type", "$.seq");
    Reject("seq bool", seq("true"), "snapshot_invalid_type", "$.seq");
    Reject("seq null", seq("null"), "snapshot_invalid_type", "$.seq");
    {
        V2Snapshot s;
        CHECK(Accept("seq zero", seq("0"), s));
        CHECK(s.seq == 0);
        CHECK(Accept("seq negative zero", seq("-0"), s));
        CHECK(s.seq == 0);
        CHECK(Accept("seq uint64 max", seq("18446744073709551615"), s));
        CHECK(s.seq == UINT64_MAX);
        CHECK(Accept("seq 9007199254740993", seq("9007199254740993"), s));
        CHECK(s.seq == 9007199254740993ull);
    }

    auto connected = [&](const std::string& rawJsonValue) { return replVal(R"("connected":true)", R"("connected":)" + rawJsonValue); };
    Reject("connected false", connected("false"), "snapshot_not_connected", "$.connected");
    Reject("connected false with empty arrays", Rep(empty, R"("connected":true)", R"("connected":false)"), "snapshot_not_connected", "$.connected");
    Reject("connected number", connected("1"), "snapshot_invalid_type", "$.connected");
    Reject("connected string", connected("\"true\""), "snapshot_invalid_type", "$.connected");
    Reject("connected null", connected("null"), "snapshot_invalid_type", "$.connected");

    // Missing required root members (empty arrays keep the rest valid).
    Reject("missing proto", Rep(empty, R"("proto":2,)", ""), "snapshot_missing_field", "$.proto");
    Reject("missing schemaVersion", Rep(empty, R"("schemaVersion":2,)", ""), "snapshot_missing_field", "$.schemaVersion");
    Reject("missing catalogVersion", Rep(empty, R"("catalogVersion":"2026.12.26.2",)", ""), "snapshot_missing_field", "$.catalogVersion");
    Reject("missing catalogHash", Rep(empty, "\"catalogHash\":\"" + std::string(kHashA) + "\",", ""), "snapshot_missing_field", "$.catalogHash");
    Reject("missing hubInstanceId", Rep(empty, "\"hubInstanceId\":\"" + std::string(kHubA) + "\",", ""), "snapshot_missing_field", "$.hubInstanceId");
    Reject("missing seq", Rep(empty, R"("seq":7,)", ""), "snapshot_missing_field", "$.seq");
    Reject("missing connected", Rep(empty, R"("connected":true,)", ""), "snapshot_missing_field", "$.connected");
    Reject("missing rows", Rep(empty, R"("rows":[],)", ""), "snapshot_missing_field", "$.rows");
    Reject("missing tiles", Rep(empty, R"J(,"tiles":[])J", ""), "snapshot_missing_field", "$.tiles");

    // rows / tiles must be arrays.
    for (const char* bad : { "{}", "null", "\"rows\"", "1", "true" }) {
        Reject("rows wrong JSON kind", Rep(empty, R"("rows":[])", R"("rows":)" + std::string(bad)), "snapshot_invalid_type", "$.rows");
        Reject("tiles wrong JSON kind", Rep(empty, R"("tiles":[])", R"("tiles":)" + std::string(bad)), "snapshot_invalid_type", "$.tiles");
    }
}

// ===========================================================================
// 4. Rows: ids, title, order, online, revisions, duplicates, consistency
// ===========================================================================
static void TestRows() {
    const std::string row = BaseRow();
    const std::string tile = BaseTile();
    auto rowWith = [&](const std::string& from, const std::string& to) { return BaseWithRow(Rep(row, from, to)); };
    auto both = [&](const std::string& from, const std::string& to) { return Compose(RepAll(row, from, to), RepAll(tile, from, to)); };

    // ---- provider id -------------------------------------------------------
    const std::string provTok = R"("provider":"local.fan")";
    for (const char* bad : { "", "a", "A.fan", "-abc", ".abc", "_abc", "abc def", "abc/fan", "abc@fan", "abc:fan", "abc+fan", "abc,f an" }) {
        Reject("row provider invalid", rowWith(provTok, std::string("\"provider\":") + JsonQuote(bad)), "snapshot_invalid_provider_id", "$.rows[0].provider");
    }
    Reject("row provider unicode", rowWith(provTok, "\"provider\":" + JsonQuote(std::string("a\xC3\xA9") + "b")), "snapshot_invalid_provider_id", "$.rows[0].provider");
    for (const char* bad : { "5", "null", "true", "[]", "{}" }) {
        Reject("row provider wrong kind", rowWith(provTok, std::string("\"provider\":") + bad), "snapshot_invalid_type", "$.rows[0].provider");
    }
    {
        V2Snapshot s;
        const std::string p2 = "ab";
        CHECK(Accept("row provider min length", Compose(RepAll(row, provTok, "\"provider\":" + JsonQuote(p2)), RepAll(tile, provTok, "\"provider\":" + JsonQuote(p2))), s));
        CHECK(s.rows[0].provider == p2 && s.tiles[0].provider == p2);
        const std::string p48 = std::string("a") + std::string(47, 'b');
        CHECK(p48.size() == 48);
        CHECK(Accept("row provider max length", Compose(RepAll(row, provTok, "\"provider\":" + JsonQuote(p48)), RepAll(tile, provTok, "\"provider\":" + JsonQuote(p48))), s));
        CHECK(s.rows[0].provider == p48);
        const std::string p49 = std::string("a") + std::string(48, 'b');
        Reject("row provider 49 chars", rowWith(provTok, "\"provider\":" + JsonQuote(p49)), "snapshot_invalid_provider_id", "$.rows[0].provider");
        const std::string allowedPunct = "a0._-z";
        CHECK(Accept("row provider punctuation", Compose(RepAll(row, provTok, "\"provider\":" + JsonQuote(allowedPunct)), RepAll(tile, provTok, "\"provider\":" + JsonQuote(allowedPunct))), s));
        CHECK(s.rows[0].provider == allowedPunct);
    }

    // ---- row id ------------------------------------------------------------
    const std::string idTok = R"("id":"fan")";
    for (const char* bad : { "", "Fan", "-fan", ".fan", "_fan", "fan id", "fan/id", "fan@id", "fan:id", "fan+id" }) {
        Reject("row id invalid", rowWith(idTok, std::string("\"id\":") + JsonQuote(bad)), "snapshot_invalid_row_id", "$.rows[0].id");
    }
    Reject("row id 49 chars", rowWith(idTok, "\"id\":" + JsonQuote(std::string(49, 'a'))), "snapshot_invalid_row_id", "$.rows[0].id");
    Reject("row id unicode", rowWith(idTok, "\"id\":" + JsonQuote(std::string("\xC3\xA9"))), "snapshot_invalid_row_id", "$.rows[0].id");
    for (const char* bad : { "7", "null", "true", "[]" }) {
        Reject("row id wrong kind", rowWith(idTok, std::string("\"id\":") + bad), "snapshot_invalid_type", "$.rows[0].id");
    }
    {
        V2Snapshot s;
        CHECK(Accept("row id single char", rowWith(idTok, R"("id":"a")"), s));
        CHECK_STR(s.rows[0].id, "a");
        const std::string id48 = "0" + std::string(47, 'z');
        CHECK(Accept("row id 48 chars starting digit", rowWith(idTok, "\"id\":" + JsonQuote(id48)), s));
        CHECK_STR(s.rows[0].id, id48);
        const std::string idPunct = "a.b_c-d9";
        CHECK(Accept("row id punctuation", rowWith(idTok, "\"id\":" + JsonQuote(idPunct)), s));
        CHECK_STR(s.rows[0].id, idPunct);
    }

    // ---- row title (provider title) ---------------------------------------
    const std::string titleTok = R"("title":"Fan")";
    Reject("row title empty", rowWith(titleTok, R"J("title":"")J"), "snapshot_invalid_title", "$.rows[0].title");
    Reject("row title 33 ascii", rowWith(titleTok, "\"title\":" + JsonQuote(std::string(33, 'a'))), "snapshot_invalid_title", "$.rows[0].title");
    Reject("row title BEL escape", rowWith(titleTok, R"("title":"Fan\u0007")"), "snapshot_invalid_title", "$.rows[0].title");
    Reject("row title NUL escape", rowWith(titleTok, R"("title":"Fan\u0000")"), "snapshot_invalid_title", "$.rows[0].title");
    Reject("row title tab escape", rowWith(titleTok, R"("title":"Fan\tX")"), "snapshot_invalid_title", "$.rows[0].title");
    Reject("row title newline escape", rowWith(titleTok, R"("title":"Fan\nX")"), "snapshot_invalid_title", "$.rows[0].title");
    Reject("row title DEL escape", rowWith(titleTok, R"("title":"Fan\u007f")"), "snapshot_invalid_title", "$.rows[0].title");
    Reject("row title C1 escape", rowWith(titleTok, R"("title":"Fan\u0085")"), "snapshot_invalid_title", "$.rows[0].title");
    Reject("row title bidi RLO escape", rowWith(titleTok, R"("title":"Fan\u202e")"), "snapshot_invalid_title", "$.rows[0].title");
    Reject("row title bidi isolate escape", rowWith(titleTok, R"("title":"Fan\u2066")"), "snapshot_invalid_title", "$.rows[0].title");
    Reject("row title LRM escape", rowWith(titleTok, R"("title":"Fan\u200e")"), "snapshot_invalid_title", "$.rows[0].title");
    Reject("row title lone high surrogate", rowWith(titleTok, R"("title":"Fan\ud800")"), "snapshot_invalid_title", "$.rows[0].title");
    Reject("row title lone low surrogate", rowWith(titleTok, R"("title":"Fan\udc00")"), "snapshot_invalid_title", "$.rows[0].title");
    for (const char* bad : { "7", "null", "true", "[]", "{}" }) {
        Reject("row title wrong kind", rowWith(titleTok, std::string("\"title\":") + bad), "snapshot_invalid_type", "$.rows[0].title");
    }
    {
        V2Snapshot s;
        const std::string title32(32, 'T');
        CHECK(Accept("row title 32 ascii boundary", Compose(Rep(row, titleTok, "\"title\":" + JsonQuote(title32)), Rep(tile, R"("providerTitle":"Fan")", "\"providerTitle\":" + JsonQuote(title32))), s));
        CHECK_STR(s.rows[0].title, title32);
        CHECK_STR(s.tiles[0].providerTitle, title32);
        std::string zh;
        for (int i = 0; i < 32; ++i) zh += "\xE6\xB3\xB5";
        CHECK(zh.size() == 96);
        CHECK(Accept("row title 32 CJK code points", Compose(Rep(row, titleTok, "\"title\":" + JsonQuote(zh)), Rep(tile, R"("providerTitle":"Fan")", "\"providerTitle\":" + JsonQuote(zh))), s));
        CHECK(s.rows[0].title == zh);
        std::string zh33 = zh + "\xE6\xB3\xB5";
        Reject("row title 33 CJK code points", rowWith(titleTok, "\"title\":" + JsonQuote(zh33)), "snapshot_invalid_title", "$.rows[0].title");
        std::string emoji;
        for (int i = 0; i < 32; ++i) emoji += "\xF0\x9F\x98\x80";
        CHECK(emoji.size() == 128);
        CHECK(Accept("row title 32 astral code points = 128 bytes", Compose(Rep(row, titleTok, "\"title\":" + JsonQuote(emoji)), Rep(tile, R"("providerTitle":"Fan")", "\"providerTitle\":" + JsonQuote(emoji))), s));
        CHECK(s.rows[0].title == emoji);
        const std::string emoji33 = emoji + "\xF0\x9F\x98\x80";
        Reject("row title 33 astral code points", rowWith(titleTok, "\"title\":" + JsonQuote(emoji33)), "snapshot_invalid_title", "$.rows[0].title");
        const std::string escapedPair = Rep(row, titleTok, R"("title":"\uD83D\uDE00")");
        CHECK(Accept("row title escaped surrogate pair decodes to one code point", Compose(escapedPair, Rep(tile, R"("providerTitle":"Fan")", "\"providerTitle\":" + JsonQuote("\xF0\x9F\x98\x80"))), s));
        CHECK_STR(s.rows[0].title, "\xF0\x9F\x98\x80");
        CHECK(s.rows[0].title == s.tiles[0].providerTitle);
        CHECK(Accept("row title single space is legal", Compose(Rep(row, titleTok, R"("title":" ")"), Rep(tile, R"("providerTitle":"Fan")", R"("providerTitle":" ")")), s));
        CHECK_STR(s.rows[0].title, " ");
    }

    // ---- template id -------------------------------------------------------
    const std::string tplTok = R"("template":"inline-slider")";
    for (const char* bad : { "", "Inline-slider", "1abc", "-abc", "_abc", "abc_def", "abc def", "abc.def", "inline-slider!", "模板" }) {
        Reject("template invalid", rowWith(tplTok, std::string("\"template\":") + JsonQuote(bad)), "snapshot_invalid_template", "$.rows[0].template");
    }
    Reject("template 33 chars", rowWith(tplTok, "\"template\":" + JsonQuote(std::string(33, 'a'))), "snapshot_invalid_template", "$.rows[0].template");
    for (const char* bad : { "7", "null", "true", "[]", "{}" }) {
        Reject("template wrong kind", rowWith(tplTok, std::string("\"template\":") + bad), "snapshot_invalid_type", "$.rows[0].template");
    }
    {
        V2Snapshot s;
        const std::string tpl32 = "a" + std::string(31, 'b');
        CHECK(Accept("template 32 chars boundary", rowWith(tplTok, "\"template\":" + JsonQuote(tpl32)), s));
        CHECK_STR(s.rows[0].templateId, tpl32);
        CHECK(Accept("template flex-left", rowWith(tplTok, R"("template":"flex-left")"), s));
        CHECK_STR(s.rows[0].templateId, "flex-left");
    }

    // ---- order -------------------------------------------------------------
    const std::string orderTok = R"("order":20)";
    Reject("row order -1001", rowWith(orderTok, R"("order":-1001)"), "snapshot_invalid_order", "$.rows[0].order");
    Reject("row order 1001", rowWith(orderTok, R"("order":1001)"), "snapshot_invalid_order", "$.rows[0].order");
    Reject("row order int64 overflow", rowWith(orderTok, R"("order":99999999999999999999999)"), "snapshot_invalid_order", "$.rows[0].order");
    for (const char* bad : { "20.0", "2e1", "\"20\"", "true", "null", "[]", "{}" }) {
        Reject("row order wrong kind", rowWith(orderTok, std::string("\"order\":") + bad), "snapshot_invalid_type", "$.rows[0].order");
    }
    {
        V2Snapshot s;
        CHECK(Accept("order -1000 boundary", both(orderTok, R"("order":-1000)"), s));
        CHECK(s.rows[0].order == -1000 && s.tiles[0].order == -1000);
        CHECK(Accept("order 1000 boundary", both(orderTok, R"("order":1000)"), s));
        CHECK(s.rows[0].order == 1000 && s.tiles[0].order == 1000);
        CHECK(Accept("order 0", both(orderTok, R"("order":0)"), s));
        CHECK(s.rows[0].order == 0 && s.tiles[0].order == 0);
    }

    // ---- online ------------------------------------------------------------
    Reject("row online number", rowWith(R"("online":true)", R"("online":1)"), "snapshot_invalid_type", "$.rows[0].online");
    Reject("row online string", rowWith(R"("online":true)", R"("online":"true")"), "snapshot_invalid_type", "$.rows[0].online");
    Reject("row online null", rowWith(R"("online":true)", R"("online":null)"), "snapshot_invalid_type", "$.rows[0].online");
    {
        V2Snapshot s;
        CHECK(Accept("provider offline on row and tile", both(R"("online":true)", R"("online":false)"), s));
        CHECK(!s.rows[0].online && !s.tiles[0].online);
    }

    // ---- layoutRev / leaseEpoch -------------------------------------------
    for (const char* bad : { "0", "-1" }) {
        Reject("row layoutRev non-positive", rowWith(R"("layoutRev":1)", std::string("\"layoutRev\":") + bad), "snapshot_invalid_revision", "$.rows[0].layoutRev");
        Reject("row leaseEpoch non-positive", rowWith(R"("leaseEpoch":1)", std::string("\"leaseEpoch\":") + bad), "snapshot_invalid_revision", "$.rows[0].leaseEpoch");
    }
    Reject("row layoutRev overflow", rowWith(R"("layoutRev":1)", R"("layoutRev":99999999999999999999999)"), "snapshot_invalid_revision", "$.rows[0].layoutRev");
    Reject("row leaseEpoch overflow", rowWith(R"("leaseEpoch":1)", R"("leaseEpoch":9223372036854775808)"), "snapshot_invalid_revision", "$.rows[0].leaseEpoch");
    for (const char* bad : { "1.0", "1e0", "\"1\"", "true", "null", "[]" }) {
        Reject("row layoutRev wrong kind", rowWith(R"("layoutRev":1)", std::string("\"layoutRev\":") + bad), "snapshot_invalid_type", "$.rows[0].layoutRev");
        Reject("row leaseEpoch wrong kind", rowWith(R"("leaseEpoch":1)", std::string("\"leaseEpoch\":") + bad), "snapshot_invalid_type", "$.rows[0].leaseEpoch");
    }
    {
        V2Snapshot s;
        CHECK(Accept("revisions int64 max", Compose(Rep(row, R"("layoutRev":1,"leaseEpoch":1)", R"("layoutRev":9223372036854775807,"leaseEpoch":9223372036854775807)"),
                                                     Rep(tile, R"("layoutRev":1,"leaseEpoch":1)", R"("layoutRev":9223372036854775807,"leaseEpoch":9223372036854775807)")), s));
        CHECK(s.rows[0].layoutRev == INT64_MAX && s.rows[0].leaseEpoch == INT64_MAX && s.tiles[0].layoutRev == INT64_MAX && s.tiles[0].leaseEpoch == INT64_MAX);
        CHECK(Accept("revisions 2/3", Compose(Rep(row, R"("layoutRev":1,"leaseEpoch":1)", R"("layoutRev":2,"leaseEpoch":3)"),
                                              Rep(tile, R"("layoutRev":1,"leaseEpoch":1)", R"("layoutRev":2,"leaseEpoch":3)")), s));
        CHECK(s.rows[0].layoutRev == 2 && s.rows[0].leaseEpoch == 3 && s.tiles[0].layoutRev == 2 && s.tiles[0].leaseEpoch == 3);
    }

    // ---- provider metadata must agree across rows and tiles ----------------
    Reject("row title differs from tile providerTitle", rowWith(R"("title":"Fan")", R"("title":"Other")"), "snapshot_provider_mismatch", "$.tiles[0].providerTitle");
    Reject("tile providerTitle differs from row title", BaseWithTile(Rep(tile, R"("providerTitle":"Fan")", R"("providerTitle":"Other")")), "snapshot_provider_mismatch", "$.tiles[0].providerTitle");
    Reject("row order differs from tile order", rowWith(R"("order":20)", R"("order":21)"), "snapshot_provider_mismatch", "$.tiles[0].order");
    Reject("tile order differs from row order", BaseWithTile(Rep(tile, R"("order":20)", R"("order":21)")), "snapshot_provider_mismatch", "$.tiles[0].order");
    Reject("row online differs from tile online", rowWith(R"("online":true)", R"("online":false)"), "snapshot_provider_mismatch", "$.tiles[0].online");
    Reject("tile online differs from row online", BaseWithTile(Rep(tile, R"("online":true)", R"("online":false)")), "snapshot_provider_mismatch", "$.tiles[0].online");
    Reject("row layoutRev differs from tile", rowWith(R"("layoutRev":1)", R"("layoutRev":2)"), "snapshot_provider_mismatch", "$.tiles[0].layoutRev");
    Reject("tile layoutRev differs from row", BaseWithTile(Rep(tile, R"("layoutRev":1)", R"("layoutRev":2)")), "snapshot_provider_mismatch", "$.tiles[0].layoutRev");
    Reject("row leaseEpoch differs from tile", rowWith(R"("leaseEpoch":1)", R"("leaseEpoch":2)"), "snapshot_provider_mismatch", "$.tiles[0].leaseEpoch");
    Reject("tile leaseEpoch differs from row", BaseWithTile(Rep(tile, R"("leaseEpoch":1)", R"("leaseEpoch":2)")), "snapshot_provider_mismatch", "$.tiles[0].leaseEpoch");
    {
        V2Snapshot s;
        // Changed consistently everywhere is fine.
        CHECK(Accept("provider metadata changed consistently", Compose(Rep(row, R"("title":"Fan","order":20,"online":true)", R"("title":"New","order":-5,"online":false)"),
                                                                       Rep(Rep(Rep(tile, R"("providerTitle":"Fan")", R"("providerTitle":"New")"), R"("order":20)", R"("order":-5)"), R"("online":true)", R"("online":false)")), s));
        CHECK_STR(s.rows[0].title, "New");
        CHECK_STR(s.tiles[0].providerTitle, "New");
        CHECK(s.rows[0].order == -5 && s.tiles[0].order == -5 && !s.rows[0].online && !s.tiles[0].online);
        // The tile's own title is not provider metadata.
        CHECK(Accept("tile title independent of provider title", BaseWithTile(Rep(tile, R"("title":"Power")", R"("title":"Quiet Mode")")), s));
        CHECK_STR(s.tiles[0].title, "Quiet Mode");
        CHECK_STR(s.tiles[0].providerTitle, "Fan");
    }

    // ---- duplicate composite keys and provider scoping ----------------------
    Reject("duplicate (provider,row id)", Compose(Join({ row, row }), tile), "snapshot_duplicate_row", "$.rows[1].id");
    {
        std::string row2 = row;
        row2 = Rep(row2, R"("title":"Fan")", R"("title":"Beta")");
        row2 = Rep(row2, provTok, R"("provider":"beta.two")");
        row2 = Rep(row2, R"("id":"fan")", R"("id":"fan")");
        std::string tileB = Rep(tile, R"("provider":"local.fan")", R"("provider":"beta.two")");
        tileB = Rep(tileB, R"("providerTitle":"Fan")", R"("providerTitle":"Beta")");
        V2Snapshot s;
        CHECK(Accept("same row id under two providers", Compose(row + "," + row2, tile + "," + tileB), s));
        CHECK(s.rows.size() == 2 && s.tiles.size() == 2);
        CHECK(s.rows[0].id == "fan" && s.rows[1].id == "fan");
        CHECK(s.rows[0].provider == "local.fan" && s.rows[1].provider == "beta.two");
        CHECK(s.FindRow("beta.two", "fan") == &s.rows[1]);
        CHECK(s.FindRow("local.fan", "fan") == &s.rows[0]);
        CHECK(s.FindTile("beta.two", "power") == &s.tiles[1]);
    }
    {
        std::string other = row;
        other = Rep(other, R"("title":"Fan")", R"("title":"Beta")");
        other = Rep(other, provTok, R"("provider":"beta.two")");
        other = Rep(other, R"("id":"fan")", R"("id":"other")");
        std::string tileB = Rep(tile, R"("provider":"local.fan")", R"("provider":"beta.two")");
        tileB = Rep(tileB, R"("providerTitle":"Fan")", R"("providerTitle":"Beta")");
        Reject("duplicate row id same provider non-adjacent", Compose(row + "," + other + "," + row, tile + "," + tileB),
               "snapshot_duplicate_row", "$.rows[2].id");
    }

    // ---- row shape / missing fields ----------------------------------------
    for (const char* badRow : { "[]", "null", "5", "\"row\"", "true" }) {
        Reject("row not an object", Compose(badRow, tile), "snapshot_invalid_type", "$.rows[0]");
    }
    Reject("row unknown field", rowWith(R"J("provider":"local.fan",)J", R"J("provider":"local.fan","extra":1,)J"), "snapshot_unknown_field", "$.rows[0].extra");
    Reject("row manifest-only leak field", rowWith(R"J("id":"fan",)J", R"J("id":"fan","kernel":"slider",)J"), "snapshot_unknown_field", "$.rows[0].kernel");
    Reject("row missing provider", rowWith(R"("provider":"local.fan",)", ""), "snapshot_missing_field", "$.rows[0].provider");
    Reject("row missing title", rowWith(R"("title":"Fan",)", ""), "snapshot_missing_field", "$.rows[0].title");
    Reject("row missing order", rowWith(R"("order":20,)", ""), "snapshot_missing_field", "$.rows[0].order");
    Reject("row missing online", rowWith(R"("online":true,)", ""), "snapshot_missing_field", "$.rows[0].online");
    Reject("row missing id", rowWith(R"("id":"fan",)", ""), "snapshot_missing_field", "$.rows[0].id");
    Reject("row missing template", rowWith(R"("template":"inline-slider",)", ""), "snapshot_missing_field", "$.rows[0].template");
    Reject("row missing layoutRev", rowWith(R"J(,"layoutRev":1)J", ""), "snapshot_missing_field", "$.rows[0].layoutRev");
    Reject("row missing leaseEpoch", rowWith(R"J(,"leaseEpoch":1)J", ""), "snapshot_missing_field", "$.rows[0].leaseEpoch");
    const std::string itemsKeyTok = std::string(R"J("items":[)J") + kIconItem + "," + kSliderItem + "," + kTextItem + "]";
    Reject("row missing items", rowWith(itemsKeyTok + ",", ""), "snapshot_missing_field", "$.rows[0].items");
    for (const char* bad : { "{}", "null", "\"items\"", "1", "true" }) {
        Reject("row items not an array", rowWith(itemsKeyTok, std::string("\"items\":") + bad), "snapshot_invalid_type", "$.rows[0].items");
    }
    Reject("row items empty", rowWith(itemsKeyTok, R"("items":[])"), "snapshot_item_limit", "$.rows[0].items");
    {
        std::string five = Join({ IconItemJson("s0"), IconItemJson("s1"), IconItemJson("s2"), IconItemJson("s3"), IconItemJson("s4") });
        std::string r5 = RowJson("local.fan", "fan", five, "Fan", 20, true, "flex-left");
        Reject("row five items", Compose(r5, tile), "snapshot_item_limit", "$.rows[0].items");
        std::string four = Join({ IconItemJson("s0"), IconItemJson("s1"), IconItemJson("s2"), IconItemJson("s3") });
        std::string r4 = RowJson("local.fan", "fan", four, "Fan", 20, true, "flex-left");
        V2Snapshot s;
        CHECK(Accept("row four items accepted structurally", Compose(r4, tile), s));
        CHECK(s.rows[0].items.size() == 4);
    }
}

// ===========================================================================
// 5. Items: envelope, icon, slider, text, button
// ===========================================================================
static void TestItems() {
    const std::string row = BaseRow();
    const std::string iconProps = R"J("props":{"glyph":"\ue9ca"})J";
    const std::string sliderProps = R"J("props":{"label":"Fan","min":20,"max":100,"step":5,"value":40,"unit":"%"})J";
    const std::string sliderState = R"J("state":{"value":40,"enabled":true})J";
    const std::string textProps = R"J("props":{"text":"40%"})J";
    const std::string textState = R"J("state":{"text":"40%"})J";
    const std::string buttonBase =
        R"J({"slot":"boost","primitive":"button.icon","kernel":"button.icon","props":{"glyph":"\ue945","label":"Boost"},"state":{"enabled":true}})J";

    auto iconRow = [&](const std::string& from, const std::string& to) { return BaseWithRow(Rep(row, kIconItem, Rep(kIconItem, from, to))); };
    auto iconPropsRaw = [&](const std::string& rawProps) { return BaseWithRow(Rep(row, kIconItem, Rep(kIconItem, iconProps, std::string("\"props\":") + rawProps))); };
    auto iconGlyphRaw = [&](const std::string& rawValue) { return iconPropsRaw("{\"glyph\":" + rawValue + "}"); };
    auto sliderItem = [&](const std::string& from, const std::string& to) { return Rep(kSliderItem, from, to); };
    auto sliderRowFromItem = [&](const std::string& item) { return BaseWithRow(Rep(row, kSliderItem, item)); };
    auto sliderRow = [&](const std::string& from, const std::string& to) { return sliderRowFromItem(Rep(kSliderItem, from, to)); };
    auto sliderPropsRaw = [&](const std::string& rawProps) { return sliderRowFromItem(Rep(kSliderItem, sliderProps, std::string("\"props\":") + rawProps)); };
    auto sliderStateRaw = [&](const std::string& rawState) { return sliderRowFromItem(Rep(kSliderItem, sliderState, std::string("\"state\":") + rawState)); };
    auto textRow = [&](const std::string& from, const std::string& to) { return BaseWithRow(Rep(row, kTextItem, Rep(kTextItem, from, to))); };
    auto textPropsRaw = [&](const std::string& rawProps) { return BaseWithRow(Rep(row, kTextItem, Rep(kTextItem, textProps, std::string("\"props\":") + rawProps))); };
    auto textStateRaw = [&](const std::string& rawState) { return BaseWithRow(Rep(row, kTextItem, Rep(kTextItem, textState, std::string("\"state\":") + rawState))); };
    auto buttonRow = [&](const std::string& from, const std::string& to) { return BaseWithRow(Rep(row, kTextItem, Rep(buttonBase, from, to))); };
    auto buttonPropsRaw = [&](const std::string& rawProps) {
        return BaseWithRow(Rep(row, kTextItem, Rep(buttonBase, R"J("props":{"glyph":"\ue945","label":"Boost"})J", std::string("\"props\":") + rawProps)));
    };
    auto buttonStateRaw = [&](const std::string& rawState) {
        return BaseWithRow(Rep(row, kTextItem, Rep(buttonBase, R"J("state":{"enabled":true})J", std::string("\"state\":") + rawState)));
    };
    const std::string iconP = "$.rows[0].items[0]";
    const std::string sliderP = "$.rows[0].items[1]";
    const std::string textP = "$.rows[0].items[2]";
    const std::string buttonP = "$.rows[0].items[2]";

    // ---- item envelope -----------------------------------------------------
    for (const char* bad : { "[]", "null", "5", "\"item\"", "true" }) {
        Reject("item not an object", BaseWithRow(Rep(row, kIconItem, bad)), "snapshot_invalid_type", "$.rows[0].items[0]");
    }
    Reject("item missing kernel", iconRow(R"("kernel":"icon",)", ""), "snapshot_missing_field", iconP + ".kernel");
    for (const char* bad : { "bad", "Icon", "slider.main", "toggle", "", "button", "slider " }) {
        Reject("unknown kernel", iconRow(R"("kernel":"icon")", std::string("\"kernel\":") + JsonQuote(bad)), "snapshot_unknown_kernel", iconP + ".kernel");
    }
    for (const char* bad : { "7", "null", "true", "[]", "{}" }) {
        Reject("kernel wrong kind", iconRow(R"("kernel":"icon")", std::string("\"kernel\":") + bad), "snapshot_invalid_type", iconP + ".kernel");
    }
    Reject("item unknown field on icon", iconRow(R"J("kernel":"icon",)J", R"J("kernel":"icon","extra":1,)J"), "snapshot_unknown_field", iconP + ".extra");
    Reject("item unknown field on slider", sliderRow(R"J("kernel":"slider",)J", R"J("kernel":"slider","type":"slider",)J"), "snapshot_unknown_field", sliderP + ".type");
    Reject("item manifest-only leak", sliderRow(R"J("kernel":"slider",)J", R"J("kernel":"slider","styleProfile":"x",)J"), "snapshot_unknown_field", sliderP + ".styleProfile");
    Reject("icon state forbidden", iconRow(R"J("props":{"glyph":"\ue9ca"}})J", R"J("props":{"glyph":"\ue9ca"},"state":{"enabled":true}})J"), "snapshot_unknown_field", iconP + ".state");
    Reject("icon length forbidden", iconRow(R"J("kernel":"icon",)J", R"J("kernel":"icon","length":"fill",)J"), "snapshot_length_not_supported", iconP + ".length");
    Reject("text length forbidden", textRow(R"J("kernel":"text.detail",)J", R"J("kernel":"text.detail","length":"fill",)J"), "snapshot_length_not_supported", textP + ".length");
    Reject("text state length forbidden", textRow(R"J("state":{"text":"40%"})J", R"J("state":{"text":"40%","length":"fill"})J"), "snapshot_unknown_field", textP + ".state.length");
    Reject("button length forbidden", buttonRow(R"J("kernel":"button.icon",)J", R"J("kernel":"button.icon","length":140,)J"), "snapshot_length_not_supported", buttonP + ".length");

    // ---- slot --------------------------------------------------------------
    for (const char* bad : { "", "Lead", "1lead", "-lead", "_lead", "lead space", "lead_slot", "lead.slot", "lead/slot", "lead@", "abcdefghijklmnopq" }) {
        Reject("icon slot invalid", iconRow(R"("slot":"lead")", std::string("\"slot\":") + JsonQuote(bad)), "snapshot_invalid_slot", iconP + ".slot");
    }
    Reject("slot unicode", iconRow(R"("slot":"lead")", "\"slot\":" + JsonQuote(std::string("\xE4\xB8\xAD"))), "snapshot_invalid_slot", iconP + ".slot");
    for (const char* bad : { "7", "null", "true", "[]" }) {
        Reject("slot wrong kind", iconRow(R"("slot":"lead")", std::string("\"slot\":") + bad), "snapshot_invalid_type", iconP + ".slot");
    }
    {
        V2Snapshot s;
        const std::string s16 = "a" + std::string(15, 'b');
        CHECK(s16.size() == 16);
        if (Accept("slot min one char", iconRow(R"("slot":"lead")", R"("slot":"a")"), s)) CHECK_STR(s.rows[0].items[0].slot, "a");
        if (Accept("slot 16 chars boundary", iconRow(R"("slot":"lead")", "\"slot\":" + JsonQuote(s16)), s)) CHECK_STR(s.rows[0].items[0].slot, s16);
        if (Accept("slot hyphen/digits", iconRow(R"("slot":"lead")", R"("slot":"a0-b9")"), s)) CHECK_STR(s.rows[0].items[0].slot, "a0-b9");
        Reject("slot 17 chars", iconRow(R"("slot":"lead")", "\"slot\":" + JsonQuote(s16 + "c")), "snapshot_invalid_slot", iconP + ".slot");
    }
    Reject("duplicate slot adjacent", sliderRow(R"("slot":"main")", R"("slot":"lead")"), "snapshot_duplicate_slot", sliderP + ".slot");
    Reject("duplicate slot non-adjacent", textRow(R"("slot":"detail")", R"("slot":"lead")"), "snapshot_duplicate_slot", textP + ".slot");
    Reject("missing slot", iconRow(R"("slot":"lead",)", ""), "snapshot_missing_field", iconP + ".slot");
    Reject("missing primitive", iconRow(R"("primitive":"icon.lead",)", ""), "snapshot_missing_field", iconP + ".primitive");

    // ---- primitive ---------------------------------------------------------
    for (const char* bad : { "", "icon", "icon.", ".icon", "Icon.lead", "icon.Lead", "icon.lead.extra", "icon..lead", "1a.b", "_a.b", "a.1b", "a.b c",
                             "a.b_c", "a.b-c.d", "a.b/c", "a.b@c" }) {
        Reject("primitive invalid", iconRow(R"("primitive":"icon.lead")", std::string("\"primitive\":") + JsonQuote(bad)), "snapshot_invalid_primitive", iconP + ".primitive");
    }
    Reject("primitive first segment 17 chars", iconRow(R"("primitive":"icon.lead")", "\"primitive\":" + JsonQuote(std::string(17, 'a') + ".b")), "snapshot_invalid_primitive", iconP + ".primitive");
    Reject("primitive second segment 17 chars", iconRow(R"("primitive":"icon.lead")", "\"primitive\":" + JsonQuote("a." + std::string(17, 'b'))), "snapshot_invalid_primitive", iconP + ".primitive");
    Reject("primitive unicode", iconRow(R"("primitive":"icon.lead")", "\"primitive\":" + JsonQuote(std::string("\xC3\xA9.x"))), "snapshot_invalid_primitive", iconP + ".primitive");
    for (const char* bad : { "7", "null", "true", "[]", "{}" }) {
        Reject("primitive wrong kind", iconRow(R"("primitive":"icon.lead")", std::string("\"primitive\":") + bad), "snapshot_invalid_type", iconP + ".primitive");
    }
    {
        V2Snapshot s;
        if (Accept("primitive minimal a.b", iconRow(R"("primitive":"icon.lead")", R"("primitive":"a.b")"), s)) CHECK_STR(s.rows[0].items[0].primitive, "a.b");
        const std::string p33 = std::string(16, 'a') + "." + std::string(16, 'b');
        if (Accept("primitive max segments 16+16", iconRow(R"("primitive":"icon.lead")", "\"primitive\":" + JsonQuote(p33)), s)) CHECK_STR(s.rows[0].items[0].primitive, p33);
        const std::string pp = "a0-b9.c8-d7";
        if (Accept("primitive hyphens/digits", iconRow(R"("primitive":"icon.lead")", "\"primitive\":" + JsonQuote(pp)), s)) CHECK_STR(s.rows[0].items[0].primitive, pp);
    }

    // ---- icon props / glyph ------------------------------------------------
    for (const char* bad : { "[]", "null", "\"props\"", "5", "true" }) {
        Reject("icon props not an object", iconPropsRaw(bad), "snapshot_invalid_type", iconP + ".props");
    }
    Reject("icon props missing glyph", iconPropsRaw("{}"), "snapshot_missing_field", iconP + ".props.glyph");
    Reject("icon props unknown style", iconPropsRaw(R"J({"glyph":"A","style":"x"})J"), "snapshot_unknown_field", iconP + ".props.style");
    Reject("icon props unknown color", iconPropsRaw(R"J({"glyph":"A","color":"red"})J"), "snapshot_unknown_field", iconP + ".props.color");
    for (const char* bad : { "7", "null", "true", "[]", "{}" }) {
        Reject("icon glyph wrong kind", iconGlyphRaw(bad), "snapshot_invalid_type", iconP + ".props.glyph");
    }
    for (const char* rawBad : { R"J("")J", R"J("AB")J", R"J("\u0000")J", R"J("\u001f")J", R"J("\u007f")J", R"J("\u0085")J", R"J("\u202e")J",
                                R"J("\u2066")J", R"J("\u200f")J", R"J("\n")J", R"J("\ud800")J", R"J("\udc00")J", R"J("\ud800\ud800")J" }) {
        Reject("icon glyph invalid", iconGlyphRaw(rawBad), "snapshot_invalid_glyph", iconP + ".props.glyph");
    }
    Reject("icon glyph two astral", iconGlyphRaw(JsonQuote(std::string("\xF0\x9F\x98\x80\xF0\x9F\x98\x80"))), "snapshot_invalid_glyph", iconP + ".props.glyph");
    {
        V2Snapshot s;
        if (Accept("icon glyph ASCII A", iconGlyphRaw(R"J("A")J"), s)) CHECK_STR(s.rows[0].items[0].icon.glyph, "A");
        if (Accept("icon glyph space U+0020", iconGlyphRaw(R"J(" ")J"), s)) CHECK_STR(s.rows[0].items[0].icon.glyph, " ");
        if (Accept("icon glyph raw PUA UTF-8", iconGlyphRaw(JsonQuote("\xEE\xA7\x8A")), s)) CHECK_STR(s.rows[0].items[0].icon.glyph, "\xEE\xA7\x8A");
        if (Accept("icon glyph CJK one code point", iconGlyphRaw(JsonQuote("\xE4\xB8\xAD")), s)) CHECK_STR(s.rows[0].items[0].icon.glyph, "\xE4\xB8\xAD");
        if (Accept("icon glyph raw astral UTF-8", iconGlyphRaw(JsonQuote("\xF0\x9F\x98\x80")), s)) CHECK_STR(s.rows[0].items[0].icon.glyph, "\xF0\x9F\x98\x80");
        if (Accept("icon glyph escaped surrogate pair", iconGlyphRaw(R"J("\uD83D\uDE00")J"), s)) CHECK_STR(s.rows[0].items[0].icon.glyph, "\xF0\x9F\x98\x80");
        if (Accept("icon glyph U+FFFF noncharacter allowed by model", iconGlyphRaw(R"J("\uffff")J"), s)) CHECK_STR(s.rows[0].items[0].icon.glyph, "\xEF\xBF\xBF");
    }

    // ---- slider length -----------------------------------------------------
    Reject("slider missing length", BaseWithRow(Rep(row, kSliderItem, Rep(kSliderItem, R"("length":"fill",)", ""))), "snapshot_missing_field", sliderP + ".length");
    for (const char* bad : { R"("FILL")", R"("auto")", R"("")", R"("140")", "95", "481", "0", "-96", "140.0", "1.4e2", "96.5", "true", "null", "[]", "{}",
                             "999999999999999999999999" }) {
        Reject("slider length invalid", sliderRow(R"("length":"fill")", std::string("\"length\":") + bad), "snapshot_invalid_length", sliderP + ".length");
    }
    {
        V2Snapshot s;
        if (Accept("slider length 96 boundary", sliderRow(R"("length":"fill")", R"("length":96)"), s)) {
            CHECK(!s.rows[0].items[1].slider.length.fill && s.rows[0].items[1].slider.length.dip == 96);
        }
        if (Accept("slider length 480 boundary", sliderRow(R"("length":"fill")", R"("length":480)"), s)) {
            CHECK(!s.rows[0].items[1].slider.length.fill && s.rows[0].items[1].slider.length.dip == 480);
        }
        if (Accept("slider length 140", sliderRow(R"("length":"fill")", R"("length":140)"), s)) {
            CHECK(!s.rows[0].items[1].slider.length.fill && s.rows[0].items[1].slider.length.dip == 140);
        }
        if (Accept("slider length fill", BaseSnapshot(), s)) CHECK(s.rows[0].items[1].slider.length.fill && s.rows[0].items[1].slider.length.dip == 0);
    }

    // ---- slider props object shape ----------------------------------------
    for (const char* bad : { "[]", "null", "\"props\"", "5", "true" }) {
        Reject("slider props not an object", sliderPropsRaw(bad), "snapshot_invalid_type", sliderP + ".props");
    }
    for (const char* key : { "style", "styleProfile", "color", "fontSize", "width", "enabled", "kernel", "children", "xaml", "maxItems" }) {
        Reject("slider props unknown field", sliderRow(R"("label":"Fan",)", std::string("\"label\":\"Fan\",\"") + key + "\":1,"), "snapshot_unknown_field", sliderP + ".props." + key);
    }
    Reject("slider props missing label", sliderRow(R"("label":"Fan",)", ""), "snapshot_missing_field", sliderP + ".props.label");
    Reject("slider props missing min", sliderRow(R"("min":20,)", ""), "snapshot_missing_field", sliderP + ".props.min");
    Reject("slider props missing max", sliderRow(R"("max":100,)", ""), "snapshot_missing_field", sliderP + ".props.max");
    Reject("slider props missing step", sliderRow(R"("step":5,)", ""), "snapshot_missing_field", sliderP + ".props.step");
    Reject("slider props missing value", sliderRow(R"("value":40,)", "") /* first occurrence is props.value */, "snapshot_missing_field", sliderP + ".props.value");
    Reject("slider props missing unit", sliderRow(R"J(,"unit":"%")J", ""), "snapshot_missing_field", sliderP + ".props.unit");
    Reject("slider missing props", sliderRow(sliderProps + ",", ""), "snapshot_missing_field", sliderP + ".props");

    // label text rules
    for (const char* rawBad : { R"J("")J", R"J("\u0000")J", R"J("Fan\u0007")J", R"J("Fan\n")J", R"J("Fan\u007f")J", R"J("Fan\u0085")J",
                                R"J("Fan\u202e")J", R"J("Fan\u2067")J", R"J("Fan\u200e")J", R"J("Fan\ud800")J" }) {
        Reject("slider label invalid", sliderRow(R"J("label":"Fan")J", std::string("\"label\":") + rawBad), "snapshot_invalid_label", sliderP + ".props.label");
    }
    Reject("slider label 33 ascii", sliderRow(R"J("label":"Fan")J", "\"label\":" + JsonQuote(std::string(33, 'a'))), "snapshot_invalid_label", sliderP + ".props.label");
    {
        std::string zh32;
        for (int i = 0; i < 32; ++i) zh32 += "\xE6\xB3\xB5";
        Reject("slider label 33 CJK", sliderRow(R"J("label":"Fan")J", "\"label\":" + JsonQuote(zh32 + "\xE6\xB3\xB5")), "snapshot_invalid_label", sliderP + ".props.label");
        V2Snapshot s;
        if (Accept("slider label 32 CJK boundary", sliderRow(R"J("label":"Fan")J", "\"label\":" + JsonQuote(zh32)), s)) CHECK(s.rows[0].items[1].slider.props.label == zh32);
        std::string emoji32;
        for (int i = 0; i < 32; ++i) emoji32 += "\xF0\x9F\x98\x80";
        if (Accept("slider label 32 astral = 128 bytes", sliderRow(R"J("label":"Fan")J", "\"label\":" + JsonQuote(emoji32)), s)) CHECK(s.rows[0].items[1].slider.props.label == emoji32);
    }
    for (const char* bad : { "7", "null", "true", "[]", "{}" }) {
        Reject("slider label wrong kind", sliderRow(R"J("label":"Fan")J", std::string("\"label\":") + bad), "snapshot_invalid_type", sliderP + ".props.label");
    }

    // unit text rules (0..8 code points, <=24 UTF-8 bytes)
    for (const char* rawBad : { R"J("123456789")J", R"J("unit\u0000")J", R"J("u\n")J", R"J("\u007f")J", R"J("\u009f")J", R"J("\u202d")J",
                                R"J("\u2069")J", R"J("\u200f")J", R"J("\ud800")J" }) {
        Reject("unit invalid", sliderRow(R"J("unit":"%")J", std::string("\"unit\":") + rawBad), "snapshot_invalid_unit", sliderP + ".props.unit");
    }
    {
        V2Snapshot s;
        if (Accept("unit empty", sliderRow(R"J("unit":"%")J", R"J("unit":"")J"), s)) CHECK_STR(s.rows[0].items[1].slider.props.unit, "");
        if (Accept("unit 8 ascii", sliderRow(R"J("unit":"%")J", R"J("unit":"12345678")J"), s)) CHECK_STR(s.rows[0].items[1].slider.props.unit, "12345678");
        std::string zh8;
        for (int i = 0; i < 8; ++i) zh8 += "\xE6\xB3\xB5";
        CHECK(zh8.size() == 24);
        if (Accept("unit 8 CJK = 24 bytes boundary", sliderRow(R"J("unit":"%")J", "\"unit\":" + JsonQuote(zh8)), s)) CHECK(s.rows[0].items[1].slider.props.unit == zh8);
        std::string zh9 = zh8 + "\xE6\xB3\xB5";
        Reject("unit 9 CJK", sliderRow(R"J("unit":"%")J", "\"unit\":" + JsonQuote(zh9)), "snapshot_invalid_unit", sliderP + ".props.unit");
        std::string emoji6, emoji7;
        for (int i = 0; i < 6; ++i) emoji6 += "\xF0\x9F\x98\x80";
        emoji7 = emoji6 + "\xF0\x9F\x98\x80";
        CHECK(emoji6.size() == 24 && emoji7.size() == 28);
        if (Accept("unit 6 astral = 24 bytes boundary", sliderRow(R"J("unit":"%")J", "\"unit\":" + JsonQuote(emoji6)), s)) CHECK(s.rows[0].items[1].slider.props.unit == emoji6);
        Reject("unit 7 astral = 28 bytes exceeds byte cap despite 7 code points", sliderRow(R"J("unit":"%")J", "\"unit\":" + JsonQuote(emoji7)), "snapshot_invalid_unit", sliderP + ".props.unit");
        for (const char* bad : { "7", "null", "true", "[]", "{}" }) {
            Reject("unit wrong kind", sliderRow(R"J("unit":"%")J", std::string("\"unit\":") + bad), "snapshot_invalid_type", sliderP + ".props.unit");
        }
    }

    // numeric props: types, exact milli, range
    for (const char* field : { "min", "max", "step" }) {
        const std::string oldTok = std::string("\"") + field + "\":" + (std::string(field) == "min" ? "20" : std::string(field) == "max" ? "100" : "5");
        for (const char* bad : { "\"5\"", "true", "null", "[]", "{}" }) {
            Reject("slider number wrong kind", sliderRow(oldTok, std::string("\"") + field + "\":" + bad), "snapshot_invalid_type", sliderP + ".props." + field);
        }
    }
    for (const char* bad : { "\"40\"", "true", "null", "[]", "{}" }) {
        Reject("slider props.value wrong kind", sliderRow(R"J("value":40,"unit")J", std::string("\"value\":") + bad + ",\"unit\""), "snapshot_invalid_type", sliderP + ".props.value");
    }
    for (const char* bad : { "0.0005", "1.2345", "1e-4", "0.0001", "-0.0005", "20.0001" }) {
        Reject("min not exact milli", sliderRow(R"("min":20)", std::string("\"min\":") + bad), "snapshot_invalid_number", sliderP + ".props.min");
    }
    for (const char* bad : { "100.0001", "1.0000001e2", "1e-4" }) {
        Reject("max not exact milli", sliderRow(R"("max":100)", std::string("\"max\":") + bad), "snapshot_invalid_number", sliderP + ".props.max");
    }
    for (const char* bad : { "5.0001", "0.0005" }) {
        Reject("step not exact milli", sliderRow(R"("step":5)", std::string("\"step\":") + bad), "snapshot_invalid_number", sliderP + ".props.step");
    }
    for (const char* bad : { "40.0001", "1e-4" }) {
        Reject("props.value not exact milli", sliderRow(R"J("value":40,"unit")J", std::string("\"value\":") + bad + ",\"unit\""), "snapshot_invalid_number", sliderP + ".props.value");
    }
    for (const char* bad : { "1000000.001", "-1000000.001", "1e400", "999999999999999999999999", "1000001" }) {
        Reject("min milli out of range", sliderRow(R"("min":20)", std::string("\"min\":") + bad), "snapshot_number_out_of_range", sliderP + ".props.min");
    }
    Reject("max milli out of range", sliderRow(R"("max":100)", R"("max":1000000.001)"), "snapshot_number_out_of_range", sliderP + ".props.max");
    Reject("step milli out of range", sliderRow(R"("step":5)", R"("step":-1000000.001)"), "snapshot_number_out_of_range", sliderP + ".props.step");
    Reject("props.value out of range", sliderRow(R"J("value":40,"unit")J", R"J("value":1e400,"unit")J"), "snapshot_number_out_of_range", sliderP + ".props.value");
    for (const char* bad : { "1000000.001", "1e400" }) {
        Reject("state.value out of range", sliderStateRaw(std::string("{\"value\":") + bad + ",\"enabled\":true}"), "snapshot_number_out_of_range", sliderP + ".state.value");
    }

    // valid numeric spellings (milli-exact int, decimal, exponent forms)
    {
        V2Snapshot s;
        if (Accept("props min 20.0", sliderRow(R"("min":20)", R"("min":20.0)"), s)) CHECK(s.rows[0].items[1].slider.props.minMilli == 20000);
        if (Accept("props min 2e1", sliderRow(R"("min":20)", R"("min":2e1)"), s)) CHECK(s.rows[0].items[1].slider.props.minMilli == 20000);
        if (Accept("props min 20.0000", sliderRow(R"("min":20)", R"("min":20.0000)"), s)) CHECK(s.rows[0].items[1].slider.props.minMilli == 20000);
        if (Accept("props value 4e1", sliderRow(R"J("value":40,"unit")J", R"J("value":4e1,"unit")J"), s)) CHECK(s.rows[0].items[1].slider.props.valueMilli == 40000);
        if (Accept("props min 0.020e3", sliderRow(R"("min":20)", R"("min":0.020e3)"), s)) CHECK(s.rows[0].items[1].slider.props.minMilli == 20000);
        if (Accept("props negative zero value", sliderRow(R"("min":20)", R"("min":-0.0)"), s)) CHECK(s.rows[0].items[1].slider.props.minMilli == 0);
    }
    {
        // Full fractional slider: min 0.001, max 1.5, step 0.5, props/state value 0.001.
        std::string item = kSliderItem;
        item = Rep(item, R"J("min":20,"max":100,"step":5,"value":40)J", R"J("min":0.001,"max":1.501,"step":0.5,"value":1.501)J");
        item = Rep(item, sliderState, R"J("state":{"value":0.001,"enabled":false})J");
        V2Snapshot s;
        if (Accept("fractional milli slider", sliderRowFromItem(item), s)) {
            const V2SliderItem& sl = s.rows[0].items[1].slider;
            CHECK(sl.props.minMilli == 1 && sl.props.maxMilli == 1501 && sl.props.stepMilli == 500 && sl.props.valueMilli == 1501);
            CHECK(sl.state.valueMilli == 1 && !sl.state.enabled);
        }
    }
    {
        // Extreme absolute milli boundaries (+-1000000000).
        std::string item = kSliderItem;
        item = Rep(item, R"J("min":20,"max":100,"step":5,"value":40)J", R"J("min":-1000000,"max":1000000,"step":500000,"value":-500000)J");
        item = Rep(item, sliderState, R"J("state":{"value":1000000,"enabled":true})J");
        V2Snapshot s;
        if (Accept("extreme milli bounds", sliderRowFromItem(item), s)) {
            const V2SliderItem& sl = s.rows[0].items[1].slider;
            CHECK(sl.props.minMilli == -1000000000 && sl.props.maxMilli == 1000000000 && sl.props.stepMilli == 500000000 && sl.props.valueMilli == -500000000);
            CHECK(sl.state.valueMilli == 1000000000);
        }
    }

    // range / step / grid semantics
    Reject("slider max equals min", sliderRow(R"("max":100)", R"("max":20)"), "snapshot_invalid_range", sliderP + ".props.max");
    Reject("slider max below min", sliderRow(R"("max":100)", R"("max":10)"), "snapshot_invalid_range", sliderP + ".props.max");
    Reject("slider max below min fractional", sliderRowFromItem(Rep(Rep(kSliderItem, R"("min":20)", R"("min":10.5)"), R"("max":100)", R"("max":10.499)")), "snapshot_invalid_range", sliderP + ".props.max");
    Reject("slider step zero", sliderRow(R"("step":5)", R"("step":0)"), "snapshot_invalid_step", sliderP + ".props.step");
    Reject("slider step negative", sliderRow(R"("step":5)", R"("step":-5)"), "snapshot_invalid_step", sliderP + ".props.step");
    Reject("slider step bigger than span", sliderRow(R"("step":5)", R"("step":101)"), "snapshot_invalid_step", sliderP + ".props.step");
    Reject("slider step does not divide span", sliderRow(R"("step":5)", R"("step":3)"), "snapshot_range_not_step_aligned", sliderP + ".props.step");
    Reject("slider step fractional not aligned", sliderRowFromItem(Rep(Rep(Rep(Rep(kSliderItem, R"("min":20)", R"("min":0)"), R"("max":100)", R"("max":0.1)"), R"("step":5)", R"("step":0.03)"), R"J("value":40,"unit")J", R"J("value":0.03,"unit")J")),
           "snapshot_range_not_step_aligned", sliderP + ".props.step");
    Reject("props.value off grid", sliderRow(R"J("value":40,"unit")J", R"J("value":41,"unit")J"), "snapshot_value_not_quantized", sliderP + ".props.value");
    Reject("props.value above max", sliderRow(R"J("value":40,"unit")J", R"J("value":105,"unit")J"), "snapshot_value_not_quantized", sliderP + ".props.value");
    Reject("props.value below min", sliderRow(R"J("value":40,"unit")J", R"J("value":19,"unit")J"), "snapshot_value_not_quantized", sliderP + ".props.value");
    Reject("props.value fractional half step", sliderRowFromItem(Rep(Rep(Rep(Rep(kSliderItem, R"("min":20)", R"("min":0)"), R"("max":100)", R"("max":1)"), R"("step":5)", R"("step":0.1)"), R"J("value":40,"unit")J", R"J("value":0.35,"unit")J")),
           "snapshot_value_not_quantized", sliderP + ".props.value");
    for (const char* bad : { "1e-4", "40.0001" }) {
        Reject("state.value not exact milli", sliderStateRaw(std::string("{\"value\":") + bad + ",\"enabled\":true}"), "snapshot_invalid_number", sliderP + ".state.value");
    }
    for (const char* bad : { "\"40\"", "true", "null", "[]", "{}" }) {
        Reject("state.value wrong kind", sliderStateRaw(std::string("{\"value\":") + bad + ",\"enabled\":true}"), "snapshot_invalid_type", sliderP + ".state.value");
    }
    {
        // state.value is checked on the same grid independently of props.value.
        V2Snapshot s;
        std::string item = Rep(kSliderItem, sliderState, R"J("state":{"value":60,"enabled":false})J");
        if (Accept("state.value differs from props.value on grid", sliderRowFromItem(item), s)) {
            CHECK(s.rows[0].items[1].slider.props.valueMilli == 40000);
            CHECK(s.rows[0].items[1].slider.state.valueMilli == 60000);
            CHECK(!s.rows[0].items[1].slider.state.enabled);
        }
        item = Rep(kSliderItem, sliderState, R"J("state":{"value":20,"enabled":true})J");
        CHECK(Accept("state.value at min boundary", sliderRowFromItem(item), s) && s.rows[0].items[1].slider.state.valueMilli == 20000);
        item = Rep(kSliderItem, sliderState, R"J("state":{"value":100,"enabled":true})J");
        CHECK(Accept("state.value at max boundary", sliderRowFromItem(item), s) && s.rows[0].items[1].slider.state.valueMilli == 100000);
    }
    Reject("state.value off grid 41", sliderStateRaw(R"J({"value":41,"enabled":true})J"), "snapshot_value_not_quantized", sliderP + ".state.value");
    Reject("state.value above max 105", sliderStateRaw(R"J({"value":105,"enabled":true})J"), "snapshot_value_not_quantized", sliderP + ".state.value");
    Reject("state.value below min 19", sliderStateRaw(R"J({"value":19,"enabled":true})J"), "snapshot_value_not_quantized", sliderP + ".state.value");
    Reject("state.value at grid point between 40 and 45", sliderStateRaw(R"J({"value":42.5,"enabled":true})J"), "snapshot_value_not_quantized", sliderP + ".state.value");

    // slider state object shape
    Reject("slider missing state", BaseWithRow(Rep(row, kSliderItem, Rep(kSliderItem, std::string(",") + sliderState, ""))), "snapshot_missing_field", sliderP + ".state");
    for (const char* bad : { "[]", "null", "\"state\"", "5", "true", "{}" }) {
        if (std::string(bad) == "{}") continue; // handled below as missing value
        Reject("slider state not an object", sliderStateRaw(bad), "snapshot_invalid_type", sliderP + ".state");
    }
    Reject("slider state empty object", sliderStateRaw("{}"), "snapshot_missing_field", sliderP + ".state.value");
    Reject("slider state missing value", sliderStateRaw(R"J({"enabled":true})J"), "snapshot_missing_field", sliderP + ".state.value");
    Reject("slider state missing enabled", sliderStateRaw(R"J({"value":40})J"), "snapshot_missing_field", sliderP + ".state.enabled");
    Reject("slider state unknown field", sliderStateRaw(R"J({"value":40,"enabled":true,"extra":1})J"), "snapshot_unknown_field", sliderP + ".state.extra");
    Reject("slider state forbidden min patch", sliderStateRaw(R"J({"value":40,"enabled":true,"min":0})J"), "snapshot_unknown_field", sliderP + ".state.min");
    for (const char* bad : { "\"true\"", "0", "1", "null", "[]", "{}" }) {
        Reject("slider state.enabled wrong kind", sliderStateRaw(std::string("{\"value\":40,\"enabled\":") + bad + "}"), "snapshot_invalid_type", sliderP + ".state.enabled");
    }

    // ---- text.detail -------------------------------------------------------
    Reject("text missing props", BaseWithRow(Rep(row, kTextItem, Rep(kTextItem, textProps + ",", ""))), "snapshot_missing_field", textP + ".props");
    Reject("text missing state", BaseWithRow(Rep(row, kTextItem, Rep(kTextItem, std::string(",") + textState, ""))), "snapshot_missing_field", textP + ".state");
    for (const char* bad : { "[]", "null", "\"props\"", "5", "true" }) {
        Reject("text props not an object", textPropsRaw(bad), "snapshot_invalid_type", textP + ".props");
        Reject("text state not an object", textStateRaw(bad), "snapshot_invalid_type", textP + ".state");
    }
    Reject("text props missing text", textPropsRaw("{}"), "snapshot_missing_field", textP + ".props.text");
    Reject("text props unknown field", textPropsRaw(R"J({"text":"40%","attached":"x"})J"), "snapshot_unknown_field", textP + ".props.attached");
    Reject("text state missing text", textStateRaw("{}"), "snapshot_missing_field", textP + ".state.text");
    Reject("text state unknown field", textStateRaw(R"J({"text":"40%","value":"x"})J"), "snapshot_unknown_field", textP + ".state.value");
    for (const char* bad : { "7", "null", "true", "[]", "{}" }) {
        Reject("text props.text wrong kind", textPropsRaw(std::string("{\"text\":") + bad + "}"), "snapshot_invalid_type", textP + ".props.text");
        Reject("text state.text wrong kind", textStateRaw(std::string("{\"text\":") + bad + "}"), "snapshot_invalid_type", textP + ".state.text");
    }
    for (const char* rawBad : { R"J("a\u0000b")J", R"J("a\u0007b")J", R"J("a\nb")J", R"J("a\tb")J", R"J("a\u007fb")J", R"J("a\u0085b")J",
                                R"J("a\u202eb")J", R"J("a\u2066b")J", R"J("a\u200fb")J", R"J("a\ud800b")J", R"J("a\udfffb")J" }) {
        Reject("text props.text invalid characters", textPropsRaw(std::string("{\"text\":") + rawBad + "}"), "snapshot_invalid_text", textP + ".props.text");
        Reject("text state.text invalid characters", textStateRaw(std::string("{\"text\":") + rawBad + "}"), "snapshot_invalid_text", textP + ".state.text");
    }
    Reject("text props.text 65 ascii", textPropsRaw("{\"text\":" + JsonQuote(std::string(65, 'a')) + "}"), "snapshot_invalid_text", textP + ".props.text");
    Reject("text state.text 65 ascii", textStateRaw("{\"text\":" + JsonQuote(std::string(65, 'a')) + "}"), "snapshot_invalid_text", textP + ".state.text");
    {
        V2Snapshot s;
        if (Accept("text empty allowed", textPropsRaw(R"J({"text":""})J"), s)) CHECK_STR(s.rows[0].items[2].text.propsText, "");
        if (Accept("text props empty allowed", textPropsRaw(R"J({"text":""})J"), s)) CHECK(s.rows[0].items[2].text.propsText.empty());
        const std::string a64(64, 'a');
        if (Accept("text 64 ascii boundary", textPropsRaw("{\"text\":" + JsonQuote(a64) + "}"), s)) CHECK(s.rows[0].items[2].text.propsText == a64);
        if (Accept("text state 64 ascii boundary", textStateRaw("{\"text\":" + JsonQuote(a64) + "}"), s)) CHECK(s.rows[0].items[2].text.stateText == a64);
        std::string zh64, emoji64;
        for (int i = 0; i < 64; ++i) {
            zh64 += "\xE6\xB3\xB5";
            emoji64 += "\xF0\x9F\x98\x80";
        }
        CHECK(zh64.size() == 192 && emoji64.size() == 256);
        if (Accept("text 64 CJK = 192 bytes", textPropsRaw("{\"text\":" + JsonQuote(zh64) + "}"), s)) CHECK(s.rows[0].items[2].text.propsText == zh64);
        if (Accept("text 64 astral = 256 bytes boundary", textStateRaw("{\"text\":" + JsonQuote(emoji64) + "}"), s)) CHECK(s.rows[0].items[2].text.stateText == emoji64);
        Reject("text 65 CJK", textPropsRaw("{\"text\":" + JsonQuote(zh64 + "\xE6\xB3\xB5") + "}"), "snapshot_invalid_text", textP + ".props.text");
        Reject("text state 65 astral", textStateRaw("{\"text\":" + JsonQuote(emoji64 + "\xF0\x9F\x98\x80") + "}"), "snapshot_invalid_text", textP + ".state.text");
        // Patchable state may differ from manifest props; empty state is allowed.
        if (Accept("text state differs from props", textStateRaw(R"J({"text":"idle"})J"), s)) {
            CHECK_STR(s.rows[0].items[2].text.propsText, "40%");
            CHECK_STR(s.rows[0].items[2].text.stateText, "idle");
        }
        if (Accept("text state empty allowed", textStateRaw(R"J({"text":""})J"), s)) CHECK(s.rows[0].items[2].text.stateText.empty());
        if (Accept("text astral and escaped pair", textPropsRaw("{\"text\":" + JsonQuote("\xF0\x9F\x98\x80\xE4\xB8\xAD") + "}"), s)) CHECK_STR(s.rows[0].items[2].text.propsText, "\xF0\x9F\x98\x80\xE4\xB8\xAD");
        if (Accept("text escaped surrogate pair", textStateRaw(R"J({"text":"\uD83D\uDE00 ok"})J"), s)) CHECK_STR(s.rows[0].items[2].text.stateText, "\xF0\x9F\x98\x80 ok");
        if (Accept("text U+2028 allowed by model", textStateRaw(R"J({"text":"a\u2028b"})J"), s)) CHECK_STR(s.rows[0].items[2].text.stateText, "a\xE2\x80\xA8" "b");
    }

    // ---- button.icon -------------------------------------------------------
    Reject("button missing props", buttonRow(R"J("props":{"glyph":"\ue945","label":"Boost"},)J", ""), "snapshot_missing_field", buttonP + ".props");
    Reject("button missing state", BaseWithRow(Rep(row, kTextItem, Rep(buttonBase, R"J(,"state":{"enabled":true})J", ""))), "snapshot_missing_field", buttonP + ".state");
    for (const char* bad : { "[]", "null", "\"props\"", "5", "true" }) {
        Reject("button props not an object", buttonPropsRaw(bad), "snapshot_invalid_type", buttonP + ".props");
        Reject("button state not an object", buttonStateRaw(bad), "snapshot_invalid_type", buttonP + ".state");
    }
    Reject("button props missing glyph", buttonPropsRaw(R"J({"label":"Boost"})J"), "snapshot_missing_field", buttonP + ".props.glyph");
    Reject("button props missing label", buttonPropsRaw(R"J({"glyph":"\ue945"})J"), "snapshot_missing_field", buttonP + ".props.label");
    Reject("button props unknown field", buttonPropsRaw(R"J({"glyph":"\ue945","label":"Boost","style":"x"})J"), "snapshot_unknown_field", buttonP + ".props.style");
    Reject("button state missing enabled", buttonStateRaw("{}"), "snapshot_missing_field", buttonP + ".state.enabled");
    Reject("button state unknown field", buttonStateRaw(R"J({"enabled":true,"active":true})J"), "snapshot_unknown_field", buttonP + ".state.active");
    for (const char* bad : { "\"true\"", "0", "1", "null", "[]", "{}" }) {
        Reject("button state.enabled wrong kind", buttonStateRaw(std::string("{\"enabled\":") + bad + "}"), "snapshot_invalid_type", buttonP + ".state.enabled");
    }
    Reject("button glyph empty", buttonRow(R"J("glyph":"\ue945")J", R"J("glyph":"")J"), "snapshot_invalid_glyph", buttonP + ".props.glyph");
    Reject("button glyph two chars", buttonRow(R"J("glyph":"\ue945")J", R"J("glyph":"AB")J"), "snapshot_invalid_glyph", buttonP + ".props.glyph");
    Reject("button glyph escaped control", buttonRow(R"J("glyph":"\ue945")J", R"J("glyph":"\u0007")J"), "snapshot_invalid_glyph", buttonP + ".props.glyph");
    Reject("button glyph lone surrogate", buttonRow(R"J("glyph":"\ue945")J", R"J("glyph":"\ud800")J"), "snapshot_invalid_glyph", buttonP + ".props.glyph");
    for (const char* bad : { "7", "null", "true", "[]", "{}" }) {
        Reject("button glyph wrong kind", buttonRow(R"J("glyph":"\ue945")J", std::string("\"glyph\":") + bad), "snapshot_invalid_type", buttonP + ".props.glyph");
        Reject("button label wrong kind", buttonRow(R"J("label":"Boost")J", std::string("\"label\":") + bad), "snapshot_invalid_type", buttonP + ".props.label");
    }
    for (const char* rawBad : { R"J("\u0000")J", R"J("Boost\u0007")J", R"J("Boost\n")J", R"J("Boost\u007f")J", R"J("Boost\u0085")J", R"J("Boost\u202e")J",
                                R"J("Boost\u2066")J", R"J("Boost\u200e")J", R"J("Boost\ud800")J" }) {
        Reject("button label invalid characters", buttonRow(R"J("label":"Boost")J", std::string("\"label\":") + rawBad), "snapshot_invalid_label", buttonP + ".props.label");
    }
    Reject("button label 33 ascii", buttonRow(R"J("label":"Boost")J", "\"label\":" + JsonQuote(std::string(33, 'b'))), "snapshot_invalid_label", buttonP + ".props.label");
    {
        V2Snapshot s;
        if (Accept("button label empty allowed (SDK default)", buttonRow(R"J("label":"Boost")J", R"J("label":"")J"), s)) CHECK(s.rows[0].items[2].button.label.empty());
        const std::string b32(32, 'b');
        if (Accept("button label 32 ascii boundary", buttonRow(R"J("label":"Boost")J", "\"label\":" + JsonQuote(b32)), s)) CHECK_STR(s.rows[0].items[2].button.label, b32);
        std::string emoji32;
        for (int i = 0; i < 32; ++i) emoji32 += "\xF0\x9F\x98\x80";
        if (Accept("button label 32 astral = 128 bytes", buttonRow(R"J("label":"Boost")J", "\"label\":" + JsonQuote(emoji32)), s)) CHECK(s.rows[0].items[2].button.label == emoji32);
        if (Accept("button state enabled false", buttonStateRaw(R"J({"enabled":false})J"), s)) CHECK(!s.rows[0].items[2].button.enabled);
        if (Accept("button state enabled true", buttonStateRaw(R"J({"enabled":true})J"), s)) CHECK(s.rows[0].items[2].button.enabled);
        if (Accept("button glyph astral raw", buttonRow(R"J("glyph":"\ue945")J", "\"glyph\":" + JsonQuote("\xF0\x9F\x94\x8B")), s)) CHECK_STR(s.rows[0].items[2].button.glyph, "\xF0\x9F\x94\x8B");
        // All four kernels in one row (parser level; template conformance is a
        // separate catalog/layout policy).
        std::string four = kIconItem;
        four += "," + std::string(kSliderItem);
        four += "," + std::string(kTextItem);
        four += "," + buttonBase;
        if (Accept("four kernels in one row", BaseWithRow(Rep(row, std::string(kIconItem) + "," + kSliderItem + "," + kTextItem, four)), s)) {
            CHECK(s.rows[0].items.size() == 4);
            CHECK(s.rows[0].items[0].kernel == V2SnapshotKernel::Icon);
            CHECK(s.rows[0].items[1].kernel == V2SnapshotKernel::Slider);
            CHECK(s.rows[0].items[2].kernel == V2SnapshotKernel::TextDetail);
            CHECK(s.rows[0].items[3].kernel == V2SnapshotKernel::ButtonIcon);
        }
    }
}

// ===========================================================================
// main
// ===========================================================================
int main() {
    std::setvbuf(stdout, nullptr, _IONBF, 0);
    TestRealFixtures();
    TestDocumentErrors();
    TestRootScalars();
    TestRows();
    TestItems();
    if (fails == 0) {
        std::printf("v2_snapshot_tests: PASS (%lld checks)\n", checks);
        return 0;
    }
    std::printf("v2_snapshot_tests: FAIL (%d failures, %lld checks)\n", fails, checks);
    return 1;
}
