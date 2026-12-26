#include <windows.h>
#include "deck_protocol.h"
#include <algorithm>
#include <charconv>
#include <cmath>
#include <cstdint>
#include <cstdlib>
#include <limits>
#include <memory>
#include <string_view>
#include <unordered_set>
#include <utility>

namespace {
constexpr size_t kMaxFrame = 262144;
constexpr int kMaxDepth = 32;

struct JValue {
    enum Kind { Null, Bool, Number, String, Array, Object } kind = Null;
    bool b = false;
    std::string num;
    std::string str;
    std::vector<JValue> arr;
    std::vector<std::pair<std::string, JValue>> obj;
    const JValue* Find(std::string_view k) const {
        for (const auto& kv : obj) if (kv.first == k) return &kv.second;
        return nullptr;
    }
};

bool ValidUtf8(const std::string& s) {
    size_t i = 0, n = s.size();
    while (i < n) {
        unsigned char c = (unsigned char)s[i];
        if (c < 0x80) { ++i; continue; }
        int need = 0; unsigned int cp = 0;
        if ((c & 0xE0) == 0xC0) { need = 1; cp = c & 0x1F; if (cp < 2) return false; }
        else if ((c & 0xF0) == 0xE0) { need = 2; cp = c & 0x0F; }
        else if ((c & 0xF8) == 0xF0) { need = 3; cp = c & 0x07; if (cp > 4) return false; }
        else return false;
        if (i + (size_t)need >= n) return false;
        for (int k = 1; k <= need; ++k) {
            unsigned char d = (unsigned char)s[i + k];
            if ((d & 0xC0) != 0x80) return false;
            cp = (cp << 6) | (d & 0x3F);
        }
        if (need == 1 && cp < 0x80) return false;
        if (need == 2 && cp < 0x800) return false;
        if (need == 3 && cp < 0x10000) return false;
        if (cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF)) return false;
        i += need + 1;
    }
    return true;
}

void AppendUtf8(std::string& out, unsigned int cp) {
    if (cp <= 0x7F) out.push_back((char)cp);
    else if (cp <= 0x7FF) {
        out.push_back((char)(0xC0 | (cp >> 6)));
        out.push_back((char)(0x80 | (cp & 0x3F)));
    } else if (cp <= 0xFFFF) {
        out.push_back((char)(0xE0 | (cp >> 12)));
        out.push_back((char)(0x80 | ((cp >> 6) & 0x3F)));
        out.push_back((char)(0x80 | (cp & 0x3F)));
    } else {
        out.push_back((char)(0xF0 | (cp >> 18)));
        out.push_back((char)(0x80 | ((cp >> 12) & 0x3F)));
        out.push_back((char)(0x80 | ((cp >> 6) & 0x3F)));
        out.push_back((char)(0x80 | (cp & 0x3F)));
    }
}

std::wstring Utf8ToWideStrict(const std::string& s) {
    if (s.empty()) return L"";
    int n = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, s.data(), (int)s.size(), nullptr, 0);
    if (n <= 0) return L"";
    std::wstring w(n, L'\0');
    MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, s.data(), (int)s.size(), w.data(), n);
    return w;
}

class Parser {
public:
    explicit Parser(const std::string& src) : s(src) {}
    bool Parse(JValue& out) {
        SkipWs();
        if (!ParseValue(out, 0)) return false;
        SkipWs();
        return i == s.size();
    }
private:
    const std::string& s;
    size_t i = 0;

    void SkipWs() {
        while (i < s.size() && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) ++i;
    }
    bool Literal(std::string_view lit) {
        if (s.compare(i, lit.size(), lit) != 0) return false;
        i += lit.size();
        return true;
    }
    static int Hex(char c) {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    }
    bool ParseHex4(unsigned int& out) {
        if (i + 4 > s.size()) return false;
        out = 0;
        for (int k = 0; k < 4; ++k) {
            int h = Hex(s[i++]);
            if (h < 0) return false;
            out = (out << 4) | (unsigned)h;
        }
        return true;
    }
    bool ParseString(std::string& out) {
        if (i >= s.size() || s[i] != '"') return false;
        ++i;
        out.clear();
        while (i < s.size()) {
            unsigned char c = (unsigned char)s[i++];
            if (c == '"') return ValidUtf8(out);
            if (c < 0x20) return false;
            if (c != '\\') { out.push_back((char)c); continue; }
            if (i >= s.size()) return false;
            char e = s[i++];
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
                    unsigned int cp = 0;
                    if (!ParseHex4(cp)) return false;
                    if (cp >= 0xD800 && cp <= 0xDBFF) {
                        if (i + 2 > s.size() || s[i] != '\\' || s[i + 1] != 'u') return false;
                        i += 2;
                        unsigned int lo = 0;
                        if (!ParseHex4(lo) || lo < 0xDC00 || lo > 0xDFFF) return false;
                        cp = 0x10000 + ((cp - 0xD800) << 10) + (lo - 0xDC00);
                    } else if (cp >= 0xDC00 && cp <= 0xDFFF) {
                        return false;
                    }
                    if (cp == 0) return false;
                    AppendUtf8(out, cp);
                    break;
                }
                default: return false;
            }
        }
        return false;
    }
    bool ParseNumber(JValue& out) {
        size_t start = i;
        if (i < s.size() && s[i] == '-') ++i;
        if (i >= s.size()) return false;
        if (s[i] == '0') { ++i; if (i < s.size() && s[i] >= '0' && s[i] <= '9') return false; }
        else if (s[i] >= '1' && s[i] <= '9') { while (i < s.size() && s[i] >= '0' && s[i] <= '9') ++i; }
        else return false;
        if (i < s.size() && s[i] == '.') {
            ++i;
            if (i >= s.size() || s[i] < '0' || s[i] > '9') return false;
            while (i < s.size() && s[i] >= '0' && s[i] <= '9') ++i;
        }
        if (i < s.size() && (s[i] == 'e' || s[i] == 'E')) {
            ++i;
            if (i < s.size() && (s[i] == '+' || s[i] == '-')) ++i;
            if (i >= s.size() || s[i] < '0' || s[i] > '9') return false;
            while (i < s.size() && s[i] >= '0' && s[i] <= '9') ++i;
        }
        out.kind = JValue::Number;
        out.num = s.substr(start, i - start);
        double finiteCheck = 0.0;
        const char* nf = out.num.data();
        const char* nl = nf + out.num.size();
        auto nr = std::from_chars(nf, nl, finiteCheck);
        if (nr.ec != std::errc() || nr.ptr != nl || !std::isfinite(finiteCheck)) return false;
        return true;
    }
    bool ParseValue(JValue& out, int depth) {
        if (depth > kMaxDepth) return false;
        SkipWs();
        if (i >= s.size()) return false;
        char c = s[i];
        if (c == '"') {
            out.kind = JValue::String;
            return ParseString(out.str);
        }
        if (c == '{') return ParseObject(out, depth + 1);
        if (c == '[') return ParseArray(out, depth + 1);
        if (c == 't') { out.kind = JValue::Bool; out.b = true; return Literal("true"); }
        if (c == 'f') { out.kind = JValue::Bool; out.b = false; return Literal("false"); }
        if (c == 'n') { out.kind = JValue::Null; return Literal("null"); }
        if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber(out);
        return false;
    }
    bool ParseArray(JValue& out, int depth) {
        if (depth > kMaxDepth || s[i] != '[') return false;
        ++i; out.kind = JValue::Array;
        SkipWs();
        if (i < s.size() && s[i] == ']') { ++i; return true; }
        while (true) {
            JValue v;
            if (!ParseValue(v, depth)) return false;
            out.arr.push_back(std::move(v));
            SkipWs();
            if (i >= s.size()) return false;
            if (s[i] == ',') { ++i; continue; }
            if (s[i] == ']') { ++i; return true; }
            return false;
        }
    }
    bool ParseObject(JValue& out, int depth) {
        if (depth > kMaxDepth || s[i] != '{') return false;
        ++i; out.kind = JValue::Object;
        SkipWs();
        std::unordered_set<std::string> seen;
        if (i < s.size() && s[i] == '}') { ++i; return true; }
        while (true) {
            SkipWs();
            std::string key;
            if (!ParseString(key)) return false;
            if (!seen.insert(key).second) return false;
            SkipWs();
            if (i >= s.size() || s[i] != ':') return false;
            ++i;
            JValue v;
            if (!ParseValue(v, depth)) return false;
            out.obj.emplace_back(std::move(key), std::move(v));
            SkipWs();
            if (i >= s.size()) return false;
            if (s[i] == ',') { ++i; continue; }
            if (s[i] == '}') { ++i; return true; }
            return false;
        }
    }
};

bool GetString(const JValue& o, const char* k, std::string& out) {
    const JValue* v = o.Find(k);
    if (!v || v->kind != JValue::String) return false;
    out = v->str;
    return true;
}
bool GetBool(const JValue& o, const char* k, bool& out) {
    const JValue* v = o.Find(k);
    if (!v || v->kind != JValue::Bool) return false;
    out = v->b; return true;
}
bool GetNumberToken(const JValue& o, const char* k, std::string& out) {
    const JValue* v = o.Find(k);
    if (!v || v->kind != JValue::Number) return false;
    out = v->num; return true;
}
template <typename T>
bool ParseIntExact(const std::string& t, T& out) {
    if (t.find_first_of(".eE") != std::string::npos) return false;
    T v{};
    const char* first = t.data();
    const char* last = t.data() + t.size();
    auto r = std::from_chars(first, last, v, 10);
    if (r.ec != std::errc() || r.ptr != last) return false;
    out = v; return true;
}
bool ParseDouble(const std::string& t, double& out) {
    double v = 0;
    const char* first = t.data();
    const char* last = t.data() + t.size();
    auto r = std::from_chars(first, last, v);
    if (r.ec != std::errc() || r.ptr != last) return false;
    if (!std::isfinite(v)) return false;
    out = v; return true;
}
bool GetIntField(const JValue& o, const char* k, int64_t& out) {
    std::string t;
    if (!GetNumberToken(o, k, t)) return false;
    return ParseIntExact<int64_t>(t, out);
}
bool GetDoubleField(const JValue& o, const char* k, double& out) {
    std::string t;
    if (!GetNumberToken(o, k, t)) return false;
    return ParseDouble(t, out);
}
bool ValidAsciiId(const std::string& s, size_t minLen, size_t maxLen) {
    if (s.size() < minLen || s.size() > maxLen) return false;
    char first = s[0];
    if (!((first >= 'a' && first <= 'z') || (first >= '0' && first <= '9'))) return false;
    for (char ch : s) {
        if (!((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '.' || ch == '_' || ch == '-')) return false;
    }
    return true;
}
bool IsHex32(const std::string& s) {
    if (s.size() != 32) return false;
    for (char c : s) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
    return true;
}
bool HasControl(unsigned int cp) {
    return cp == 0 || cp < 0x20 || (cp >= 0x7F && cp <= 0x9F) || (cp >= 0x202A && cp <= 0x202E) ||
           (cp >= 0x2066 && cp <= 0x2069) || cp == 0x200E || cp == 0x200F || (cp >= 0xD800 && cp <= 0xDFFF);
}
bool TextOk(const std::wstring& w, size_t minCh, size_t maxCh, size_t maxUtf8) {
    if (w.size() < minCh || w.size() > maxCh) return false;
    if (w.size() * 3 + 4 > maxUtf8 + 8) { /* rough prefilter only */ }
    int n = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, w.data(), (int)w.size(), nullptr, 0, nullptr, nullptr);
    if (n < 0 || (size_t)n > maxUtf8) return false;
    for (wchar_t wc : w) {
        unsigned int cp = (unsigned int)wc;
        if (HasControl(cp)) return false;
    }
    return true;
}
bool ToMilliExact(double v, int64_t& m) {
    if (!std::isfinite(v) || std::fabs(v) > 1000000.0) return false;
    double scaled = v * 1000.0;
    if (std::fabs(scaled) > 1000000000.0) return false;
    long long q = std::llround(scaled);
    if (std::fabs(scaled - (double)q) > 0.02) return false;
    m = (int64_t)q;
    return true;
}
} // namespace

std::string DeckFormatMilliJson(int64_t milli) {
    if (milli == 0) return "0";
    bool neg = milli < 0;
    uint64_t a = neg ? (uint64_t)(-(milli + 1)) + 1 : (uint64_t)milli;
    uint64_t whole = a / 1000;
    unsigned frac = (unsigned)(a % 1000);
    std::string out = neg ? "-" : "";
    out += std::to_string(whole);
    if (frac) {
        char buf[4];
        for (int k = 2; k >= 0; --k) { buf[k] = (char)('0' + frac % 10); frac /= 10; }
        int len = 3;
        while (len > 1 && buf[len - 1] == '0') --len;
        out.push_back('.');
        out.append(buf, len);
    }
    return out;
}

bool ParseDeckSnapshotUtf8(const std::string& json, DeckSnapshot& out, std::wstring* error) {
    auto fail = [&](const wchar_t* msg) { if (error) *error = msg; return false; };
    if (json.size() > kMaxFrame) return fail(L"frame too large");
    JValue root;
    Parser p(json);
    if (!p.Parse(root)) return fail(L"invalid json");
    if (root.kind != JValue::Object) return fail(L"root must be object");
    int64_t proto = 0;
    if (!GetIntField(root, "proto", proto) || proto != 1) return fail(L"bad proto");
    int64_t seq = 0;
    if (!GetIntField(root, "seq", seq) || seq < 0) return fail(L"bad seq");
    bool connected = false;
    if (!GetBool(root, "connected", connected)) return fail(L"bad connected");
    std::string hubId;
    if (!GetString(root, "hubInstanceId", hubId) || !IsHex32(hubId)) return fail(L"bad hubInstanceId");
    DeckSnapshot snap;
    snap.seq = (uint64_t)seq;
    snap.connected = connected;
    snap.hubInstanceId = Utf8ToWideStrict(hubId);
    if (connected) {
        const JValue* arr = root.Find("widgets");
        if (!arr || arr->kind != JValue::Array) return fail(L"widgets must be array");
        if (arr->arr.size() > 64) return fail(L"too many widgets");
        std::unordered_set<std::string> keys;
        for (const JValue& w : arr->arr) {
            if (w.kind != JValue::Object) return fail(L"widget must be object");
            DeckWidget d;
            std::string key, provider, title, id, type, label, glyph, unit, detail;
            bool online = false, enabled = false;
            int64_t order = 0, layoutRev = 0, leaseEpoch = 0;
            double minv = 0, maxv = 0, stepv = 0, val = 0;
            if (!GetString(w, "key", key) || !GetString(w, "provider", provider) ||
                !GetString(w, "title", title) || !GetString(w, "id", id) ||
                !GetString(w, "type", type) || !GetString(w, "label", label) ||
                !GetString(w, "glyph", glyph) || !GetString(w, "unit", unit) ||
                !GetString(w, "detail", detail)) return fail(L"missing/invalid string field");
            if (!GetIntField(w, "order", order) || !GetBool(w, "online", online) ||
                !GetBool(w, "enabled", enabled) || !GetIntField(w, "layoutRev", layoutRev) ||
                !GetIntField(w, "leaseEpoch", leaseEpoch)) return fail(L"missing/invalid int/bool field");
            if (!GetDoubleField(w, "min", minv) || !GetDoubleField(w, "max", maxv) ||
                !GetDoubleField(w, "step", stepv) || !GetDoubleField(w, "value", val)) return fail(L"missing/invalid number field");
            if (!ValidAsciiId(provider, 2, 48) || !ValidAsciiId(id, 1, 48) || type != "slider") return fail(L"bad id/type");
            if (key != provider + "/" + id) return fail(L"bad key");
            if (!keys.insert(key).second) return fail(L"duplicate key");
            if (order < -1000 || order > 1000 || layoutRev <= 0 || leaseEpoch <= 0) return fail(L"bad order/revisions");
            int64_t min_m = 0, max_m = 0, step_m = 0, val_m = 0;
            if (!ToMilliExact(minv, min_m) || !ToMilliExact(maxv, max_m) ||
                !ToMilliExact(stepv, step_m) || !ToMilliExact(val, val_m)) return fail(L"number not milli aligned");
            if (max_m <= min_m || step_m <= 0 || step_m > max_m - min_m) return fail(L"bad range");
            if ((max_m - min_m) % step_m != 0) return fail(L"range not step aligned");
            if (val_m < min_m || val_m > max_m || (val_m - min_m) % step_m != 0) return fail(L"value out of range/grid");
            std::wstring wtitle = Utf8ToWideStrict(title), wlabel = Utf8ToWideStrict(label),
                        wglyph = Utf8ToWideStrict(glyph), wunit = Utf8ToWideStrict(unit),
                        wdetail = Utf8ToWideStrict(detail);
            if (!TextOk(wtitle, 1, 32, 128) || !TextOk(wlabel, 1, 32, 128) ||
                !TextOk(wglyph, 1, 2, 8) || !TextOk(wunit, 0, 8, 24) ||
                !TextOk(wdetail, 0, 64, 256)) return fail(L"bad text field");
            if (wglyph.size() != 1) return fail(L"glyph must one code point");
            d.key = Utf8ToWideStrict(key);
            d.provider = Utf8ToWideStrict(provider);
            d.title = std::move(wtitle);
            d.id = Utf8ToWideStrict(id);
            d.type = Utf8ToWideStrict(type);
            d.label = std::move(wlabel);
            d.glyph = std::move(wglyph);
            d.unit = std::move(wunit);
            d.detail = std::move(wdetail);
            d.order = (int)order;
            d.online = online;
            d.enabled = enabled;
            d.layoutRev = (int)layoutRev;
            d.leaseEpoch = (int)leaseEpoch;
            d.min = (double)min_m / 1000.0;
            d.max = (double)max_m / 1000.0;
            d.step = (double)step_m / 1000.0;
            d.value = (double)val_m / 1000.0;
            snap.widgets.push_back(std::move(d));
        }
    }
    out = std::move(snap);
    return true;
}
