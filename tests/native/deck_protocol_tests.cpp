#include <windows.h>
#include <cstdio>
#include <cmath>
#include <string>
#include <vector>
#include "../../src/WinControlBar/src/WinControlBar.Hook/deck_protocol.h"

static int fails = 0;
#define CHECK(x) do { if (!(x)) { std::printf("FAIL %s:%d %s\n", __FILE__, __LINE__, #x); ++fails; } } while (0)

static std::string Hex32() { return std::string(32, 'a'); }
static std::string One(const std::string& extra = "", const std::string& val = "60", const std::string& detail = "60 RPM") {
    return "{\"proto\":1,\"hubInstanceId\":\"" + Hex32() + "\",\"seq\":7,\"connected\":true,\"widgets\":[{"
        "\"key\":\"local.fan/duty\",\"provider\":\"local.fan\",\"title\":\"\\u98ce\\u6247\",\"order\":20,"
        "\"online\":true,\"id\":\"duty\",\"type\":\"slider\",\"label\":\"\\u98ce\\u6247\",\"glyph\":\"\\ue9ca\","
        "\"min\":20,\"max\":100,\"step\":5,\"value\":" + val + ",\"unit\":\"%\",\"detail\":\"" + detail +
        "\",\"detailAuto\":false,\"enabled\":true,\"layoutRev\":1,\"leaseEpoch\":1" + extra + "}]}";
}

int main() {
    DeckSnapshot s; std::wstring err;
    CHECK(ParseDeckSnapshotUtf8(One(), s, &err));
    CHECK(s.seq == 7 && s.connected && s.widgets.size() == 1);
    if (!s.widgets.empty()) {
        const auto& w = s.widgets[0];
        CHECK(w.provider == L"local.fan" && w.id == L"duty" && w.label == L"\u98ce\u6247");
        CHECK(w.glyph.size() == 1 && w.glyph[0] == 0xE9CA);
        CHECK(std::fabs(w.value - 60.0) < 1e-9 && std::fabs(w.min - 20.0) < 1e-9);
    }
    CHECK(DeckFormatMilliJson(0) == "0");
    CHECK(DeckFormatMilliJson(57500) == "57.5");
    CHECK(DeckFormatMilliJson(-57500) == "-57.5");
    CHECK(DeckFormatMilliJson(20000) == "20");
    CHECK(DeckFormatMilliJson(1) == "0.001");
    // connected:false allows missing widgets
    DeckSnapshot off;
    CHECK(ParseDeckSnapshotUtf8("{\"proto\":1,\"seq\":2,\"connected\":false,\"hubInstanceId\":\"" + Hex32() + "\"}", off) && off.widgets.empty());

    std::vector<std::string> bad = {
        "", "null", "[]", "{}", "{", One().substr(0, 50),
        One(",\"x\":NaN"), One(",\"x\":1e9999"), One("", "true"), One("", "101"), One("", "58"),
        One(",\"x\":1,\"x\":2"), "{\"proto\":1,\"proto\":1}",
        One().substr(0, One().size() - 1),
    };
    // Duplicate top-level keys are rejected by generic parser.
    bad.push_back("{\"proto\":1,\"seq\":1,\"connected\":false,\"hubInstanceId\":\"" + Hex32() + "\",\"seq\":2}");
    // Invalid UTF-8 byte in a string.
    std::string inv = One(); auto pos = inv.find("60 RPM"); inv[pos] = (char)0xC0; bad.push_back(inv);
    // Raw control character inside string.
    bad.push_back(One("", "57.5", std::string("bad\nline")));
    // Non-object root and malformed number.
    bad.push_back("\"hello\""); bad.push_back(One("", "01"));
    // Deep nesting beyond 32 (inside an ignored root field).
    std::string deep = "{\"x\":"; for (int i = 0; i < 40; ++i) deep += "["; for (int i = 0; i < 40; ++i) deep += "]"; deep += "}"; bad.push_back(deep);
    for (size_t i = 0; i < bad.size(); ++i) {
        DeckSnapshot t;
        bool ok = ParseDeckSnapshotUtf8(bad[i], t);
        if (ok) std::printf("bad case %zu unexpectedly accepted\n", i);
        CHECK(!ok);
    }
    // Truncation/fuzz: every prefix of a valid frame must fail (no crashes/leaks).
    std::string good = One();
    for (size_t n = 0; n < good.size(); n += 7) {
        DeckSnapshot t; CHECK(!ParseDeckSnapshotUtf8(good.substr(0, n), t));
    }
    // Deterministic byte mutation fuzz: must never crash.
    std::string mut = good;
    unsigned seed = 12345;
    for (int i = 0; i < 500; ++i) {
        seed = seed * 1664525u + 1013904223u;
        size_t at = seed % mut.size();
        mut[at] = (char)(seed >> 24);
        DeckSnapshot t; ParseDeckSnapshotUtf8(mut, t);
        mut = good;
    }
    if (fails == 0) std::printf("deck_protocol_tests: PASS (%zu negative cases, truncation + mutation fuzz)\n", bad.size());
    else std::printf("deck_protocol_tests: FAIL count=%d\n", fails);
    return fails ? 1 : 0;
}
