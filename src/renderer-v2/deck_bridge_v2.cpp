#include "deck_bridge_v2.h"

#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>

#include <algorithm>
#include <chrono>
#include <cstdint>
#include <cstring>
#include <limits>
#include <map>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {

// ---------------------------------------------------------------------------
// Minimal strict JSON reader. Only top-level scalar fields are materialized;
// arrays/objects (e.g. rows/tiles of a snapshot) are syntax-checked and skipped.
// Everything else is untrusted input: malformed documents are rejected whole.
// ---------------------------------------------------------------------------
struct JsonField {
    enum class Kind { String, Integer, Other, Container };
    Kind kind = Kind::Other;
    std::string str;
    int64_t integer = 0;
};

class JsonReader {
public:
    explicit JsonReader(std::string_view text) : m_s(text) {}

    bool ParseObject(std::map<std::string, JsonField>& out) {
        SkipWs();
        if (m_i >= m_s.size() || m_s[m_i] != '{') return false;
        ++m_i;
        SkipWs();
        if (m_i < m_s.size() && m_s[m_i] == '}') {
            ++m_i;
            SkipWs();
            return m_i == m_s.size();
        }
        for (;;) {
            SkipWs();
            std::string key;
            if (!ParseString(key)) return false;
            SkipWs();
            if (m_i >= m_s.size() || m_s[m_i] != ':') return false;
            ++m_i;
            JsonField val;
            if (!ParseValue(1, val)) return false;
            if (out.find(key) != out.end()) {
                m_duplicate = true;
                return false;
            }
            out.emplace(std::move(key), std::move(val));
            SkipWs();
            if (m_i >= m_s.size()) return false;
            char c = m_s[m_i++];
            if (c == ',') continue;
            if (c == '}') break;
            return false;
        }
        SkipWs();
        return m_i == m_s.size();
    }

    bool DuplicateKey() const { return m_duplicate; }

private:
    static int HexVal(char c) {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    }

    void SkipWs() {
        while (m_i < m_s.size()) {
            char c = m_s[m_i];
            if (c == ' ' || c == '\t' || c == '\n' || c == '\r') ++m_i;
            else break;
        }
    }

    static void AppendUtf8(std::string& out, uint32_t cp) {
        if (cp < 0x80) {
            out.push_back(static_cast<char>(cp));
        } else if (cp < 0x800) {
            out.push_back(static_cast<char>(0xC0 | (cp >> 6)));
            out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
        } else if (cp < 0x10000) {
            out.push_back(static_cast<char>(0xE0 | (cp >> 12)));
            out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
            out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
        } else {
            out.push_back(static_cast<char>(0xF0 | (cp >> 18)));
            out.push_back(static_cast<char>(0x80 | ((cp >> 12) & 0x3F)));
            out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
            out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
        }
    }

    bool ParseHex4(uint32_t& cp) {
        if (m_i + 4 > m_s.size()) return false;
        cp = 0;
        for (int k = 0; k < 4; ++k) {
            int h = HexVal(m_s[m_i + static_cast<size_t>(k)]);
            if (h < 0) return false;
            cp = (cp << 4) | static_cast<uint32_t>(h);
        }
        m_i += 4;
        return true;
    }

    bool ParseString(std::string& out) {
        if (m_i >= m_s.size() || m_s[m_i] != '"') return false;
        ++m_i;
        out.clear();
        while (m_i < m_s.size()) {
            unsigned char c = static_cast<unsigned char>(m_s[m_i++]);
            if (c == '"') return true;
            if (c < 0x20) return false;
            if (c != '\\') {
                out.push_back(static_cast<char>(c));
                continue;
            }
            if (m_i >= m_s.size()) return false;
            char e = m_s[m_i++];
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
                    uint32_t cp = 0;
                    if (!ParseHex4(cp)) return false;
                    if (cp >= 0xD800 && cp <= 0xDBFF) {
                        if (m_i + 2 <= m_s.size() && m_s[m_i] == '\\' && m_s[m_i + 1] == 'u') {
                            size_t save = m_i;
                            m_i += 2;
                            uint32_t lo = 0;
                            if (!ParseHex4(lo)) return false;
                            if (lo >= 0xDC00 && lo <= 0xDFFF) {
                                cp = 0x10000 + ((cp - 0xD800) << 10) + (lo - 0xDC00);
                            } else {
                                m_i = save;
                            }
                        }
                    }
                    AppendUtf8(out, cp);
                    break;
                }
                default: return false;
            }
        }
        return false;
    }

    bool ParseNumber(JsonField& out) {
        const size_t start = m_i;
        bool neg = false;
        if (m_i < m_s.size() && m_s[m_i] == '-') {
            neg = true;
            ++m_i;
        }
        if (m_i >= m_s.size()) return false;
        size_t intStart = m_i;
        if (m_s[m_i] == '0') {
            ++m_i;
        } else if (m_s[m_i] >= '1' && m_s[m_i] <= '9') {
            while (m_i < m_s.size() && m_s[m_i] >= '0' && m_s[m_i] <= '9') ++m_i;
        } else {
            return false;
        }
        size_t intEnd = m_i;
        bool integral = true;
        if (m_i < m_s.size() && m_s[m_i] == '.') {
            integral = false;
            ++m_i;
            if (m_i >= m_s.size() || m_s[m_i] < '0' || m_s[m_i] > '9') return false;
            while (m_i < m_s.size() && m_s[m_i] >= '0' && m_s[m_i] <= '9') ++m_i;
        }
        if (m_i < m_s.size() && (m_s[m_i] == 'e' || m_s[m_i] == 'E')) {
            integral = false;
            ++m_i;
            if (m_i < m_s.size() && (m_s[m_i] == '+' || m_s[m_i] == '-')) ++m_i;
            if (m_i >= m_s.size() || m_s[m_i] < '0' || m_s[m_i] > '9') return false;
            while (m_i < m_s.size() && m_s[m_i] >= '0' && m_s[m_i] <= '9') ++m_i;
        }
        (void)start;
        out.kind = JsonField::Kind::Other;
        out.integer = 0;
        if (!integral) return true;
        const uint64_t limit = neg ? (uint64_t(1) << 63) : (uint64_t(0x7FFFFFFFFFFFFFFFULL));
        uint64_t acc = 0;
        bool overflow = false;
        for (size_t k = intStart; k < intEnd; ++k) {
            uint64_t d = static_cast<uint64_t>(m_s[k] - '0');
            if (acc > (limit - d) / 10) {
                overflow = true;
                break;
            }
            acc = acc * 10 + d;
        }
        if (overflow) return true;
        out.kind = JsonField::Kind::Integer;
        if (neg) {
            if (acc == (uint64_t(1) << 63)) out.integer = (std::numeric_limits<int64_t>::min)();
            else out.integer = -static_cast<int64_t>(acc);
        } else {
            out.integer = static_cast<int64_t>(acc);
        }
        return true;
    }

    bool ParseValue(int depth, JsonField& out) {
        if (depth > 64) return false;
        SkipWs();
        if (m_i >= m_s.size()) return false;
        char c = m_s[m_i];
        if (c == '"') {
            out.kind = JsonField::Kind::String;
            return ParseString(out.str);
        }
        if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber(out);
        if (c == 't') {
            if (m_s.substr(m_i, 4) == "true") { m_i += 4; out.kind = JsonField::Kind::Other; return true; }
            return false;
        }
        if (c == 'f') {
            if (m_s.substr(m_i, 5) == "false") { m_i += 5; out.kind = JsonField::Kind::Other; return true; }
            return false;
        }
        if (c == 'n') {
            if (m_s.substr(m_i, 4) == "null") { m_i += 4; out.kind = JsonField::Kind::Other; return true; }
            return false;
        }
        if (c == '{' || c == '[') {
            if (!SkipContainer(depth)) return false;
            out.kind = JsonField::Kind::Container;
            return true;
        }
        return false;
    }

    bool SkipContainer(int depth) {
        if (depth > 64) return false;
        const char open = m_s[m_i++];
        const char close = (open == '{') ? '}' : ']';
        const bool isObj = (open == '{');
        SkipWs();
        if (m_i < m_s.size() && m_s[m_i] == close) {
            ++m_i;
            return true;
        }
        for (;;) {
            SkipWs();
            if (isObj) {
                std::string key;
                if (!ParseString(key)) return false;
                SkipWs();
                if (m_i >= m_s.size() || m_s[m_i] != ':') return false;
                ++m_i;
            }
            JsonField dummy;
            if (!ParseValue(depth + 1, dummy)) return false;
            SkipWs();
            if (m_i >= m_s.size()) return false;
            char c = m_s[m_i++];
            if (c == ',') continue;
            if (c == close) return true;
            return false;
        }
    }

    std::string_view m_s;
    size_t m_i = 0;
    bool m_duplicate = false;
};

// ---------------------------------------------------------------------------
// Encoders
// ---------------------------------------------------------------------------
void AppendJsonString(std::string& out, const std::string& s) {
    static const char kHex[] = "0123456789abcdef";
    out.push_back('"');
    for (unsigned char c : s) {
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
                    out.push_back(kHex[(c >> 4) & 0xF]);
                    out.push_back(kHex[c & 0xF]);
                } else {
                    out.push_back(static_cast<char>(c));
                }
                break;
        }
    }
    out.push_back('"');
}

// valueMilli -> exact JSON number of milli/1000 (int when exact, shortest
// 3-decimal form otherwise), matching the Hub's to_milli() round trip.
void AppendMilliNumber(std::string& out, int64_t milli) {
    if (milli == 0) {
        out.push_back('0');
        return;
    }
    bool neg = milli < 0;
    uint64_t a = neg ? (uint64_t(0) - static_cast<uint64_t>(milli)) : static_cast<uint64_t>(milli);
    uint64_t ip = a / 1000;
    uint32_t frac = static_cast<uint32_t>(a % 1000);
    if (neg) out.push_back('-');
    out += std::to_string(ip);
    if (frac != 0) {
        char buf[4];
        buf[0] = '.';
        buf[1] = static_cast<char>('0' + (frac / 100) % 10);
        buf[2] = static_cast<char>('0' + (frac / 10) % 10);
        buf[3] = static_cast<char>('0' + frac % 10);
        int len = 4;
        while (len > 2 && buf[len - 1] == '0') --len;
        out.append(buf, static_cast<size_t>(len));
    }
}

bool IsLowerHex64(const std::string& s) {
    if (s.size() != 64) return false;
    for (unsigned char c : s) {
        if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
    }
    return true;
}

bool IsCatalogVersion(const std::string& s) {
    if (s.empty() || s.size() > 32) return false;
    auto alnum = [](unsigned char c) { return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'); };
    if (!alnum(static_cast<unsigned char>(s[0]))) return false;
    for (unsigned char c : s) {
        if (!(alnum(c) || c == '.' || c == '_' || c == '-')) return false;
    }
    return true;
}

bool IsHubInstanceId(const std::string& s) {
    if (s.empty() || s.size() > 64) return false;
    for (unsigned char c : s) {
        if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-')) return false;
    }
    return true;
}

bool IsToken(const std::string& s) {
    if (s.empty() || s.size() > 256) return false;
    for (unsigned char c : s) {
        if (c < 0x21 || c > 0x7E || c == '"' || c == '\\') return false;
    }
    return true;
}

bool IsTileId(const std::string& s) {
    // Mirrors TILE_ID_RE = ^[a-z0-9][a-z0-9._-]{0,47}$
    if (s.empty() || s.size() > 48) return false;
    for (size_t k = 0; k < s.size(); ++k) {
        unsigned char c = static_cast<unsigned char>(s[k]);
        bool alnum = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
        if (k == 0) {
            if (!alnum) return false;
        } else if (!(alnum || c == '.' || c == '_' || c == '-')) {
            return false;
        }
    }
    return true;
}

// ---------------------------------------------------------------------------
// Incoming frame evaluation
// ---------------------------------------------------------------------------
V2BridgeReject MakeReject(V2BridgeRejectCode code, std::string detail) {
    V2BridgeReject r;
    r.code = code;
    r.detail = std::move(detail);
    r.retryable = false;
    return r;
}

V2BridgeRejectCode MapHubRejectCode(const std::string& raw) {
    if (raw == "catalog_mismatch") return V2BridgeRejectCode::CatalogMismatch;
    if (raw == "unsupported_proto") return V2BridgeRejectCode::UnsupportedProto;
    if (raw == "catalog_unavailable") return V2BridgeRejectCode::CatalogUnavailable;
    return V2BridgeRejectCode::Other;
}

struct FrameVerdict {
    bool snapshot = false;
    uint64_t seq = 0;
    V2BridgeReject reject;
};

FrameVerdict EvaluateFrame(const std::string& line, const V2BridgeConfig& cfg, const V2BridgeIdentity& id) {
    FrameVerdict v;
    std::map<std::string, JsonField> f;
    JsonReader rd(line);
    if (!rd.ParseObject(f)) {
        v.reject = MakeReject(V2BridgeRejectCode::Other, "invalid_json");
        return v;
    }
    auto itOp = f.find("op");
    if (itOp != f.end()) {
        if (itOp->second.kind == JsonField::Kind::String && itOp->second.str == "reject") {
            V2BridgeReject r;
            r.detail = "hub_reject";
            r.retryable = false;
            auto ic = f.find("code");
            if (ic != f.end() && ic->second.kind == JsonField::Kind::String) {
                const std::string& raw = ic->second.str;
                r.rawCode = raw.substr(0, 128);
                r.code = MapHubRejectCode(raw);
            } else {
                r.code = V2BridgeRejectCode::Other;
            }
            auto ih = f.find("hubCatalogHash");
            if (ih != f.end() && ih->second.kind == JsonField::Kind::String) {
                r.hasHubCatalogHash = true;
                r.hubCatalogHash = ih->second.str.substr(0, 256);
            }
            v.reject = std::move(r);
            return v;
        }
        v.reject = MakeReject(V2BridgeRejectCode::Other, "unexpected_op");
        return v;
    }
    auto ip = f.find("proto");
    if (ip == f.end()) {
        v.reject = MakeReject(V2BridgeRejectCode::Other, "missing_field:proto");
        return v;
    }
    if (ip->second.kind != JsonField::Kind::Integer || ip->second.integer != static_cast<int64_t>(kV2BridgeProto)) {
        v.reject = MakeReject(V2BridgeRejectCode::UnsupportedProto, "proto_mismatch");
        return v;
    }
    auto isv = f.find("schemaVersion");
    if (isv == f.end()) {
        v.reject = MakeReject(V2BridgeRejectCode::Other, "missing_field:schemaVersion");
        return v;
    }
    if (isv->second.kind != JsonField::Kind::Integer || isv->second.integer != static_cast<int64_t>(id.schemaVersion)) {
        v.reject = MakeReject(V2BridgeRejectCode::CatalogMismatch, "schema_version_mismatch");
        return v;
    }
    auto icv = f.find("catalogVersion");
    if (icv == f.end() || icv->second.kind != JsonField::Kind::String || icv->second.str != id.catalogVersion) {
        v.reject = MakeReject(V2BridgeRejectCode::CatalogMismatch, "catalog_version_mismatch");
        return v;
    }
    auto ich = f.find("catalogHash");
    if (ich == f.end() || ich->second.kind != JsonField::Kind::String || ich->second.str != id.catalogHash) {
        v.reject = MakeReject(V2BridgeRejectCode::CatalogMismatch, "catalog_hash_mismatch");
        return v;
    }
    auto ihid = f.find("hubInstanceId");
    if (ihid == f.end() || ihid->second.kind != JsonField::Kind::String || ihid->second.str != cfg.hubInstanceId) {
        v.reject = MakeReject(V2BridgeRejectCode::Other, "hub_instance_mismatch");
        return v;
    }
    auto iseq = f.find("seq");
    if (iseq == f.end()) {
        v.reject = MakeReject(V2BridgeRejectCode::Other, "missing_field:seq");
        return v;
    }
    if (iseq->second.kind != JsonField::Kind::Integer || iseq->second.integer < 0) {
        v.reject = MakeReject(V2BridgeRejectCode::Other, "invalid_seq");
        return v;
    }
    v.snapshot = true;
    v.seq = static_cast<uint64_t>(iseq->second.integer);
    return v;
}

} // namespace

// ===========================================================================
// Config / identity / pure encoders
// ===========================================================================
bool ParseV2BridgeConfig(const std::string& bytes, V2BridgeConfig& out, std::string* error) {
    auto fail = [&](const std::string& code) {
        if (error) *error = code;
        return false;
    };
    if (bytes.size() > kV2BridgeMaxConfigBytes) return fail("config_too_large");
    if (bytes.size() >= 3 && static_cast<unsigned char>(bytes[0]) == 0xEF &&
        static_cast<unsigned char>(bytes[1]) == 0xBB && static_cast<unsigned char>(bytes[2]) == 0xBF) {
        return fail("config_bom");
    }
    std::map<std::string, JsonField> fields;
    JsonReader rd(bytes);
    if (!rd.ParseObject(fields)) {
        if (rd.DuplicateKey()) return fail("config_duplicate_key");
        return fail("config_invalid_json");
    }
    auto missing = [&](const char* name) { return fail(std::string("config_missing_field:") + name); };
    auto badType = [&](const char* name) { return fail(std::string("config_bad_type:") + name); };

    auto ih = fields.find("host");
    if (ih == fields.end()) return missing("host");
    if (ih->second.kind != JsonField::Kind::String) return badType("host");
    if (ih->second.str != "127.0.0.1") return fail("config_non_loopback_host");

    auto ip = fields.find("port");
    if (ip == fields.end()) return missing("port");
    int64_t port = 0;
    if (ip->second.kind == JsonField::Kind::Integer) {
        port = ip->second.integer;
        if (port < 1 || port > 65535) return fail("config_invalid_port");
    } else if (ip->second.kind == JsonField::Kind::Other) {
        return fail("config_invalid_port");
    } else {
        return badType("port");
    }

    auto iid = fields.find("hubInstanceId");
    if (iid == fields.end()) return missing("hubInstanceId");
    if (iid->second.kind != JsonField::Kind::String) return badType("hubInstanceId");
    if (!IsHubInstanceId(iid->second.str)) return fail("config_invalid_hub_id");

    auto itok = fields.find("bridgeToken");
    if (itok == fields.end()) return missing("bridgeToken");
    if (itok->second.kind != JsonField::Kind::String) return badType("bridgeToken");
    if (!IsToken(itok->second.str)) return fail("config_invalid_token");

    V2BridgeConfig cfg;
    cfg.host = "127.0.0.1";
    cfg.port = static_cast<uint16_t>(port);
    cfg.hubInstanceId = iid->second.str;
    cfg.bridgeToken = itok->second.str;
    out = std::move(cfg);
    if (error) error->clear();
    return true;
}

bool LoadV2BridgeConfig(const std::wstring& path, V2BridgeConfig& out, std::string* error) {
    auto fail = [&](const char* code) {
        if (error) *error = code;
        return false;
    };
    if (path.empty()) return fail("config_open_failed");
    HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                           nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return fail("config_open_failed");
    std::string bytes;
    char chunk[1025];
    bool ioFail = false;
    for (;;) {
        DWORD got = 0;
        if (!ReadFile(h, chunk, static_cast<DWORD>(sizeof(chunk)), &got, nullptr)) {
            ioFail = true;
            break;
        }
        if (got == 0) break;
        bytes.append(chunk, static_cast<size_t>(got));
        if (bytes.size() > kV2BridgeMaxConfigBytes) {
            CloseHandle(h);
            return fail("config_too_large");
        }
    }
    CloseHandle(h);
    if (ioFail) return fail("config_open_failed");
    return ParseV2BridgeConfig(bytes, out, error);
}

bool V2BridgeIdentityValid(const V2BridgeIdentity& identity) {
    return identity.schemaVersion == kV2BridgeSchemaVersion &&
           identity.contract == kV2BridgeContract &&
           IsCatalogVersion(identity.catalogVersion) &&
           IsLowerHex64(identity.catalogHash);
}

std::string V2BridgeHelloFrame(const V2BridgeConfig& cfg, const V2BridgeIdentity& identity) {
    std::string out;
    out.reserve(320);
    out += "{\"proto\":";
    out += std::to_string(kV2BridgeProto);
    out += ",\"op\":\"hello\",\"hubInstanceId\":";
    AppendJsonString(out, cfg.hubInstanceId);
    out += ",\"token\":";
    AppendJsonString(out, cfg.bridgeToken);
    out += ",\"contract\":";
    out += std::to_string(identity.contract);
    out += ",\"schemaVersion\":";
    out += std::to_string(identity.schemaVersion);
    out += ",\"catalogVersion\":";
    AppendJsonString(out, identity.catalogVersion);
    out += ",\"catalogHash\":";
    AppendJsonString(out, identity.catalogHash);
    out += "}\n";
    return out;
}

V2Event MakeV2TileEvent(const std::string& hubInstanceId, const std::string& provider,
                        const std::string& tileId, const std::string& type,
                        int64_t layoutRev, int64_t leaseEpoch) {
    V2Event ev;
    ev.hubInstanceId = hubInstanceId;
    ev.provider = provider;
    ev.row = std::string(kV2BridgeTileRowPrefix) + tileId;
    ev.item = type;
    ev.type = type;
    ev.valueMilli = 0;
    ev.layoutRev = layoutRev;
    ev.leaseEpoch = leaseEpoch;
    ev.hasValue = false;
    return ev;
}

bool V2BridgeEncodeEventFrame(const V2Event& ev, std::string& outFrame, std::string* error) {
    auto fail = [&](const char* code) {
        if (error) *error = code;
        return false;
    };
    if (error) error->clear();
    const V2EventShape shape = ClassifyV2Event(ev);
    if (shape == V2EventShape::Invalid) return fail("invalid_event_shape");

    const std::string prefix(kV2BridgeTileRowPrefix);
    bool isTile = ev.row.compare(0, prefix.size(), prefix) == 0;
    std::string tileId;
    std::string wireSlot;
    if (isTile) {
        tileId = ev.row.substr(prefix.size());
        if (!IsTileId(tileId)) return fail("invalid_tile_id");
        if (ev.type == "click") {
            if (ev.item != "click" && ev.item != "main") return fail("invalid_tile_slot");
            wireSlot = "click";
        } else if (ev.type == "more") {
            if (ev.item != "more") return fail("invalid_tile_slot");
            wireSlot = "more";
        } else {
            return fail("invalid_tile_event_type");
        }
    } else {
        if (!ev.row.empty() && ev.row[0] == '@') return fail("invalid_row_namespace");
        if (ev.type == "more") return fail("invalid_row_event_type");
        wireSlot = ev.item;
    }
    if (shape == V2EventShape::Slider) {
        if (ev.valueMilli > kV2BridgeMaxAbsValueMilli || ev.valueMilli < -kV2BridgeMaxAbsValueMilli) {
            return fail("value_out_of_range");
        }
    }

    std::string body;
    body.reserve(256);
    body += "{\"proto\":";
    body += std::to_string(kV2BridgeProto);
    body += ",\"op\":\"event\",\"hubInstanceId\":";
    AppendJsonString(body, ev.hubInstanceId);
    body += ",\"provider\":";
    AppendJsonString(body, ev.provider);
    if (isTile) {
        body += ",\"tile\":";
        AppendJsonString(body, tileId);
    } else {
        body += ",\"row\":";
        AppendJsonString(body, ev.row);
    }
    body += ",\"slot\":";
    AppendJsonString(body, wireSlot);
    body += ",\"type\":";
    AppendJsonString(body, ev.type);
    if (shape == V2EventShape::Slider) {
        body += ",\"value\":";
        AppendMilliNumber(body, ev.valueMilli);
    }
    body += ",\"layoutRev\":";
    body += std::to_string(ev.layoutRev);
    body += ",\"leaseEpoch\":";
    body += std::to_string(ev.leaseEpoch);
    body += "}\n";
    if (body.size() - 1 > kV2BridgeMaxFrameBytes) return fail("frame_too_large");
    outFrame = std::move(body);
    return true;
}

const char* V2BridgeRejectCodeName(V2BridgeRejectCode code) {
    switch (code) {
        case V2BridgeRejectCode::None: return "none";
        case V2BridgeRejectCode::CatalogMismatch: return "catalog_mismatch";
        case V2BridgeRejectCode::UnsupportedProto: return "unsupported_proto";
        case V2BridgeRejectCode::CatalogUnavailable: return "catalog_unavailable";
        case V2BridgeRejectCode::Other: return "other";
    }
    return "other";
}

// ===========================================================================
// V2BridgeClient
// ===========================================================================
V2BridgeClient::V2BridgeClient(std::shared_ptr<V2BridgeMailbox> box,
                               const std::atomic<uint64_t>& globalEpoch,
                               uint64_t myEpoch,
                               V2BridgeIdentity identity,
                               std::wstring bridgeConfigPath,
                               V2BridgeCallbacks callbacks)
    : m_box(std::move(box)),
      m_cb(std::move(callbacks)),
      m_identity(std::move(identity)),
      m_configPath(std::move(bridgeConfigPath)),
      m_globalEpoch(globalEpoch),
      m_myEpoch(myEpoch) {}

V2BridgeClient::~V2BridgeClient() { Stop(); }

bool V2BridgeClient::ShouldStop() const {
    return m_stopRequested.load(std::memory_order_acquire) ||
           m_globalEpoch.load(std::memory_order_acquire) != m_myEpoch;
}

V2BridgeStatus V2BridgeClient::Status() const {
    std::lock_guard<std::mutex> lk(m_statusMu);
    return m_status;
}

V2BridgeState V2BridgeClient::State() const {
    std::lock_guard<std::mutex> lk(m_statusMu);
    return m_status.state;
}

V2BridgeReject V2BridgeClient::LastReject() const {
    std::lock_guard<std::mutex> lk(m_statusMu);
    return m_status.reject;
}

bool V2BridgeClient::IsAuthenticated() const {
    std::lock_guard<std::mutex> lk(m_statusMu);
    return m_status.state == V2BridgeState::Authenticated;
}

void V2BridgeClient::PublishSnapshot(const std::string& json, uint64_t seq, const std::string& hubId) {
    if (!m_box) return;
    std::lock_guard<std::mutex> lk(m_box->mu);
    m_box->latestJson = json;
    m_box->seq = seq;
    m_box->hasSnapshot = true;
    m_box->hubInstanceId = hubId;
    m_box->dirty = true;
    ++m_box->generation;
    m_box->linkUp.store(true, std::memory_order_release);
}

void V2BridgeClient::DropAuthenticatedLink() {
    {
        std::lock_guard<std::mutex> g(m_gateMu);
        m_acceptEvents = false;
        m_activeHubId.clear();
        // OutboxV2::Disconnect drops every queued event and bumps generation.
        m_outbox.Disconnect();
    }
    if (m_box) {
        std::lock_guard<std::mutex> b(m_box->mu);
        m_box->linkUp.store(false, std::memory_order_release);
        if (m_box->hasSnapshot || !m_box->hubInstanceId.empty()) {
            m_box->latestJson.clear();
            m_box->seq = 0;
            m_box->hasSnapshot = false;
            m_box->hubInstanceId.clear();
            m_box->dirty = true;
            ++m_box->generation;
        }
    }
    {
        std::lock_guard<std::mutex> s(m_statusMu);
        m_status.linkUp = false;
        m_status.hubInstanceId.clear();
    }
}

bool V2BridgeClient::EnqueueImpl(V2Event&& ev) {
    std::string frame;
    std::string err;
    if (!V2BridgeEncodeEventFrame(ev, frame, &err)) return false;
    std::lock_guard<std::mutex> g(m_gateMu);
    if (!m_acceptEvents) return false;
    if (ShouldStop()) return false;
    if (ev.hubInstanceId != m_activeHubId) return false;
    return m_outbox.Enqueue(std::move(ev));
}

bool V2BridgeClient::EnqueueEvent(const V2Event& ev) { return EnqueueImpl(V2Event(ev)); }
bool V2BridgeClient::EnqueueEvent(V2Event&& ev) { return EnqueueImpl(std::move(ev)); }

void V2BridgeClient::Start() {
    std::lock_guard<std::mutex> life(m_lifeMu);
    if (m_thread.joinable()) {
        if (m_running.load(std::memory_order_acquire)) return;
        m_thread.join();
    }
    if (m_globalEpoch.load(std::memory_order_acquire) != m_myEpoch) {
        std::lock_guard<std::mutex> s(m_statusMu);
        m_status = V2BridgeStatus{};
        m_status.state = V2BridgeState::Stopped;
        m_status.stopReason = V2BridgeStopReason::EpochChanged;
        m_status.lastError = "epoch_changed";
        return;
    }
    m_stopRequested.store(false, std::memory_order_release);
    {
        std::lock_guard<std::mutex> g(m_gateMu);
        m_acceptEvents = false;
        m_activeHubId.clear();
    }
    {
        std::lock_guard<std::mutex> s(m_statusMu);
        m_status = V2BridgeStatus{};
        m_status.state = V2BridgeState::Connecting;
    }
    m_running.store(true, std::memory_order_release);
    try {
        m_thread = std::thread([this]() { IoThreadMain(); });
    } catch (...) {
        m_running.store(false, std::memory_order_release);
        std::lock_guard<std::mutex> s(m_statusMu);
        m_status.state = V2BridgeState::Stopped;
        m_status.lastError = "thread_create_failed";
    }
}

void V2BridgeClient::Stop() {
    m_stopRequested.store(true, std::memory_order_release);
    std::unique_lock<std::mutex> life(m_lifeMu);
    if (m_thread.joinable()) {
        if (m_thread.get_id() == std::this_thread::get_id()) {
            // Called from inside an I/O-thread callback: only request the stop.
            return;
        }
        m_thread.join();
    }
    m_running.store(false, std::memory_order_release);
    if (m_box) m_box->linkUp.store(false, std::memory_order_release);
}

void V2BridgeClient::IoThreadMain() {
    using Clock = std::chrono::steady_clock;
    constexpr int kSliceMs = 25;
    constexpr int kInitialBackoffMs = 200;
    constexpr int kMaxBackoffMs = 2000;

    WSADATA wsa{};
    const int wr = WSAStartup(MAKEWORD(2, 2), &wsa);
    if (wr != 0) {
        {
            std::lock_guard<std::mutex> s(m_statusMu);
            m_status.state = V2BridgeState::Stopped;
            m_status.lastError = "wsa_startup_failed";
        }
        m_running.store(false, std::memory_order_release);
        return;
    }

    auto sleepInterruptible = [this](int ms) {
        const auto deadline = Clock::now() + std::chrono::milliseconds(ms);
        for (;;) {
            if (ShouldStop()) return;
            const auto now = Clock::now();
            if (now >= deadline) return;
            const auto rem = std::chrono::duration_cast<std::chrono::milliseconds>(deadline - now).count();
            std::this_thread::sleep_for(std::chrono::milliseconds((std::min)(rem, static_cast<long long>(10))));
        }
    };

    auto connectLoopback = [this](uint16_t port) -> SOCKET {
        SOCKET s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
        if (s == INVALID_SOCKET) return INVALID_SOCKET;
        u_long nb = 1;
        ioctlsocket(s, FIONBIO, &nb);
        sockaddr_in addr{};
        addr.sin_family = AF_INET;
        addr.sin_port = htons(port);
        addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK); // literal 127.0.0.1, never a name lookup
        int r = connect(s, reinterpret_cast<sockaddr*>(&addr), static_cast<int>(sizeof(addr)));
        if (r == SOCKET_ERROR) {
            const int e = WSAGetLastError();
            if (e != WSAEWOULDBLOCK && e != WSAEINPROGRESS) {
                closesocket(s);
                return INVALID_SOCKET;
            }
            bool connected = false;
            const auto deadline = Clock::now() + std::chrono::milliseconds(750);
            while (Clock::now() < deadline) {
                if (ShouldStop()) {
                    closesocket(s);
                    return INVALID_SOCKET;
                }
                fd_set wf;
                fd_set ef;
                FD_ZERO(&wf);
                FD_ZERO(&ef);
                FD_SET(s, &wf);
                FD_SET(s, &ef);
                timeval tv{};
                tv.tv_sec = 0;
                tv.tv_usec = kSliceMs * 1000;
                const int sr = select(0, nullptr, &wf, &ef, &tv);
                if (sr == SOCKET_ERROR) {
                    closesocket(s);
                    return INVALID_SOCKET;
                }
                if (sr == 0) continue;
                if (FD_ISSET(s, &ef)) {
                    closesocket(s);
                    return INVALID_SOCKET;
                }
                if (FD_ISSET(s, &wf)) {
                    int err = 0;
                    int len = static_cast<int>(sizeof(err));
                    getsockopt(s, SOL_SOCKET, SO_ERROR, reinterpret_cast<char*>(&err), &len);
                    if (err != 0) {
                        closesocket(s);
                        return INVALID_SOCKET;
                    }
                    connected = true;
                    break;
                }
            }
            if (!connected) {
                closesocket(s);
                return INVALID_SOCKET;
            }
        }
        int one = 1;
        setsockopt(s, IPPROTO_TCP, TCP_NODELAY, reinterpret_cast<const char*>(&one), static_cast<int>(sizeof(one)));
        u_long nb2 = 1;
        ioctlsocket(s, FIONBIO, &nb2);
        return s;
    };

    auto invokeRejected = [this](const V2BridgeReject& rej) {
        if (m_cb.onRejected) {
            try {
                m_cb.onRejected(rej);
            } catch (...) {
            }
        }
    };

    if (!V2BridgeIdentityValid(m_identity)) {
        V2BridgeReject rej = MakeReject(V2BridgeRejectCode::Other, "invalid_local_identity");
        {
            std::lock_guard<std::mutex> s(m_statusMu);
            m_status.state = V2BridgeState::Rejected;
            m_status.stopReason = V2BridgeStopReason::Rejected;
            m_status.reject = rej;
            m_status.lastError = rej.detail;
            m_status.linkUp = false;
            m_status.hubInstanceId.clear();
        }
        invokeRejected(rej);
        WSACleanup();
        m_running.store(false, std::memory_order_release);
        return;
    }

    int backoffMs = kInitialBackoffMs;

    while (!ShouldStop()) {
        V2BridgeConfig cfg;
        std::string cfgErr;
        if (!LoadV2BridgeConfig(m_configPath, cfg, &cfgErr)) {
            {
                std::lock_guard<std::mutex> s(m_statusMu);
                m_status.state = V2BridgeState::Connecting;
                m_status.linkUp = false;
                m_status.hubInstanceId.clear();
                m_status.lastError = "config:" + cfgErr;
            }
            sleepInterruptible(backoffMs);
            backoffMs = (std::min)(backoffMs * 2, kMaxBackoffMs);
            continue;
        }
        {
            std::lock_guard<std::mutex> s(m_statusMu);
            m_status.state = V2BridgeState::Connecting;
            m_status.lastError.clear();
            ++m_status.connectAttempts;
        }
        SOCKET sock = connectLoopback(cfg.port);
        if (sock == INVALID_SOCKET) {
            if (ShouldStop()) break;
            {
                std::lock_guard<std::mutex> s(m_statusMu);
                m_status.lastError = "connect_failed";
            }
            sleepInterruptible(backoffMs);
            backoffMs = (std::min)(backoffMs * 2, kMaxBackoffMs);
            continue;
        }

        std::string rx;
        std::string tx = V2BridgeHelloFrame(cfg, m_identity);
        size_t txOff = 0;
        bool discarding = false;
        bool authed = false;
        bool didAuth = false;
        bool lost = false;
        bool hasReject = false;
        V2BridgeReject rejectInfo;
        {
            std::lock_guard<std::mutex> s(m_statusMu);
            m_status.state = V2BridgeState::Handshaking;
            m_status.lastError.clear();
        }

        while (!lost && !hasReject) {
            if (ShouldStop()) {
                lost = true;
                break;
            }
            // Flush pending bytes (hello, then event frames).
            while (txOff < tx.size()) {
                const int chunk = static_cast<int>((std::min)(tx.size() - txOff, static_cast<size_t>(65536)));
                const int n = send(sock, tx.data() + txOff, chunk, 0);
                if (n > 0) {
                    txOff += static_cast<size_t>(n);
                    continue;
                }
                if (n == SOCKET_ERROR) {
                    const int e = WSAGetLastError();
                    if (e == WSAEWOULDBLOCK) break;
                    lost = true;
                    break;
                }
                lost = true;
                break;
            }
            if (lost) break;
            if (txOff >= tx.size()) {
                tx.clear();
                txOff = 0;
            }
            // Drain the outbox only on an authenticated link with an empty write buffer.
            if (authed && tx.empty()) {
                std::vector<V2Event> batch;
                {
                    std::lock_guard<std::mutex> g(m_gateMu);
                    if (m_acceptEvents) m_outbox.PopBatch(batch, kV2BridgeMaxOutgoingBatch);
                }
                for (const V2Event& ev : batch) {
                    std::string frame;
                    if (V2BridgeEncodeEventFrame(ev, frame, nullptr)) tx += frame;
                }
                if (!tx.empty()) continue; // flush immediately before waiting
            }

            fd_set rf;
            fd_set wf;
            FD_ZERO(&rf);
            FD_ZERO(&wf);
            FD_SET(sock, &rf);
            fd_set* pwf = nullptr;
            if (txOff < tx.size()) {
                FD_SET(sock, &wf);
                pwf = &wf;
            }
            timeval tv{};
            tv.tv_sec = 0;
            tv.tv_usec = kSliceMs * 1000;
            const int sr = select(0, &rf, pwf, nullptr, &tv);
            if (sr == SOCKET_ERROR) {
                lost = true;
                break;
            }
            if (sr == 0) continue;
            if (!FD_ISSET(sock, &rf)) continue;

            char buf[16384];
            for (int iter = 0; iter < 8 && !lost && !hasReject; ++iter) {
                const int n = recv(sock, buf, static_cast<int>(sizeof(buf)), 0);
                if (n > 0) {
                    rx.append(buf, static_cast<size_t>(n));
                    size_t pos = 0;
                    while (!lost && !hasReject) {
                        if (discarding) {
                            const size_t nl = rx.find('\n', pos);
                            if (nl == std::string::npos) {
                                pos = rx.size();
                                break;
                            }
                            pos = nl + 1;
                            discarding = false;
                            continue;
                        }
                        const size_t nl = rx.find('\n', pos);
                        if (nl == std::string::npos) {
                            if (rx.size() - pos > kV2BridgeMaxFrameBytes) {
                                discarding = true;
                                pos = rx.size();
                                std::lock_guard<std::mutex> s(m_statusMu);
                                ++m_status.framesDroppedOversize;
                            }
                            break;
                        }
                        const size_t len = nl - pos;
                        std::string line = rx.substr(pos, len);
                        pos = nl + 1;
                        if (len > kV2BridgeMaxFrameBytes) {
                            std::lock_guard<std::mutex> s(m_statusMu);
                            ++m_status.framesDroppedOversize;
                            continue;
                        }
                        if (len == 0) continue;
                        if (!line.empty() && line.back() == '\r') line.pop_back();
                        if (line.empty()) continue;

                        FrameVerdict vd = EvaluateFrame(line, cfg, m_identity);
                        if (!vd.snapshot) {
                            hasReject = true;
                            rejectInfo = std::move(vd.reject);
                            break;
                        }
                        if (!authed) {
                            {
                                std::lock_guard<std::mutex> s(m_statusMu);
                                m_status.state = V2BridgeState::Authenticated;
                                m_status.hubInstanceId = cfg.hubInstanceId;
                                ++m_status.authenticatedCount;
                                ++m_status.snapshotsReceived;
                                m_status.lastError.clear();
                            }
                            {
                                std::lock_guard<std::mutex> g(m_gateMu);
                                m_acceptEvents = true;
                                m_activeHubId = cfg.hubInstanceId;
                            }
                            authed = true;
                            didAuth = true;
                            PublishSnapshot(line, vd.seq, cfg.hubInstanceId);
                            {
                                std::lock_guard<std::mutex> s(m_statusMu);
                                m_status.linkUp = true;
                            }
                            if (m_cb.onAuthenticated) {
                                try {
                                    m_cb.onAuthenticated();
                                } catch (...) {
                                }
                            }
                            if (ShouldStop()) {
                                lost = true;
                                break;
                            }
                            if (m_cb.onSnapshot) {
                                try {
                                    m_cb.onSnapshot(line, vd.seq);
                                } catch (...) {
                                }
                            }
                            if (ShouldStop()) {
                                lost = true;
                                break;
                            }
                        } else {
                            PublishSnapshot(line, vd.seq, cfg.hubInstanceId);
                            {
                                std::lock_guard<std::mutex> s(m_statusMu);
                                ++m_status.snapshotsReceived;
                            }
                            if (m_cb.onSnapshot) {
                                try {
                                    m_cb.onSnapshot(line, vd.seq);
                                } catch (...) {
                                }
                            }
                            if (ShouldStop()) {
                                lost = true;
                                break;
                            }
                        }
                    }
                    if (pos > 0) rx.erase(0, pos);
                    continue;
                }
                if (n == 0) {
                    lost = true;
                    break;
                }
                const int e = WSAGetLastError();
                if (e == WSAEWOULDBLOCK) break;
                if (e == WSAEINTR) continue;
                lost = true;
                break;
            }
        } // connection loop

        closesocket(sock);
        if (authed) {
            DropAuthenticatedLink();
            authed = false;
        }
        if (hasReject) {
            {
                std::lock_guard<std::mutex> s(m_statusMu);
                m_status.state = V2BridgeState::Rejected;
                m_status.stopReason = V2BridgeStopReason::Rejected;
                m_status.reject = rejectInfo;
                m_status.lastError = rejectInfo.detail;
                m_status.linkUp = false;
                m_status.hubInstanceId.clear();
            }
            invokeRejected(rejectInfo);
            break;
        }
        if (ShouldStop()) break;
        {
            std::lock_guard<std::mutex> s(m_statusMu);
            m_status.state = V2BridgeState::Connecting;
            m_status.linkUp = false;
            m_status.hubInstanceId.clear();
            m_status.lastError = didAuth ? "disconnected" : "handshake_failed";
        }
        const int waitMs = backoffMs;
        backoffMs = didAuth ? kInitialBackoffMs : (std::min)(backoffMs * 2, kMaxBackoffMs);
        sleepInterruptible(waitMs);
    } // reconnect loop

    const bool epochChanged = m_globalEpoch.load(std::memory_order_acquire) != m_myEpoch;
    const bool stopRequested = m_stopRequested.load(std::memory_order_acquire);
    {
        std::lock_guard<std::mutex> s(m_statusMu);
        if (m_status.state != V2BridgeState::Rejected) {
            m_status.state = V2BridgeState::Stopped;
            m_status.stopReason = epochChanged ? V2BridgeStopReason::EpochChanged
                                               : (stopRequested ? V2BridgeStopReason::Requested : V2BridgeStopReason::None);
            if (epochChanged) m_status.lastError = "epoch_changed";
            else if (stopRequested && m_status.lastError.empty()) m_status.lastError = "stopped";
        }
        m_status.linkUp = false;
        m_status.hubInstanceId.clear();
    }
    if (m_box) m_box->linkUp.store(false, std::memory_order_release);
    WSACleanup();
    m_running.store(false, std::memory_order_release);
}
