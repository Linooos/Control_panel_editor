#pragma once
#include <cstdint>
#include <string>
#include <vector>

struct DeckWidget {
    std::wstring key, provider, title, id, type, label, glyph, unit, detail;
    int order = 100;
    bool online = false;
    bool enabled = true;
    double min = 0.0, max = 100.0, step = 1.0, value = 0.0;
    int layoutRev = 0;
    int leaseEpoch = 0;
};

struct DeckSnapshot {
    uint64_t seq = 0;
    bool connected = false;
    std::wstring hubInstanceId;
    std::vector<DeckWidget> widgets;
};

// Strict RFC8259-subset snapshot parser. Returns false (leaving out untouched) on any
// syntax/schema error. No exceptions cross this API.
bool ParseDeckSnapshotUtf8(const std::string& json, DeckSnapshot& out, std::wstring* error = nullptr);
// Format integer milli-units as locale-independent JSON number, e.g. 57500 -> 57.5
std::string DeckFormatMilliJson(int64_t milli);
