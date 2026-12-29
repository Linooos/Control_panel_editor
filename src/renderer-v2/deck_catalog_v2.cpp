#include "deck_catalog_v2.h"

#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

#include <algorithm>
#include <array>
#include <charconv>
#include <cstdint>
#include <cstring>
#include <initializer_list>
#include <string>
#include <string_view>
#include <system_error>
#include <unordered_set>
#include <utility>
#include <vector>

namespace {

constexpr int kMaxJsonDepth = 16;

// ===========================================================================
// Self-contained SHA-256 (FIPS 180-4). No CNG/BCrypt link dependency.
// ===========================================================================
class Sha256 {
public:
    Sha256() { Reset(); }

    void Reset() {
        h_[0] = 0x6a09e667u; h_[1] = 0xbb67ae85u; h_[2] = 0x3c6ef372u; h_[3] = 0xa54ff53au;
        h_[4] = 0x510e527fu; h_[5] = 0x9b05688cu; h_[6] = 0x1f83d9abu; h_[7] = 0x5be0cd19u;
        bufLen_ = 0;
        total_ = 0;
    }

    void Update(const uint8_t* data, size_t len) {
        if (len == 0) return;
        total_ += static_cast<uint64_t>(len);
        while (len > 0) {
            if (bufLen_ == 0 && len >= 64) {
                Transform(data);
                data += 64;
                len -= 64;
                continue;
            }
            size_t take = 64 - bufLen_;
            if (take > len) take = len;
            std::memcpy(buf_ + bufLen_, data, take);
            bufLen_ += take;
            data += take;
            len -= take;
            if (bufLen_ == 64) {
                Transform(buf_);
                bufLen_ = 0;
            }
        }
    }

    std::string FinalHex() {
        const uint64_t bits = total_ * 8u;
        uint8_t pad[72];
        std::memset(pad, 0, sizeof(pad));
        pad[0] = 0x80;
        const size_t padLen = (bufLen_ < 56) ? (56 - bufLen_) : (120 - bufLen_);
        for (int i = 0; i < 8; ++i) pad[padLen + static_cast<size_t>(i)] = static_cast<uint8_t>(bits >> (56 - 8 * i));
        Update(pad, padLen + 8);
        static const char kHex[] = "0123456789abcdef";
        std::string out(64, '0');
        for (int i = 0; i < 8; ++i) {
            for (int j = 0; j < 4; ++j) {
                const uint8_t byte = static_cast<uint8_t>(h_[i] >> (24 - 8 * j));
                out[static_cast<size_t>(i * 8 + j * 2)] = kHex[byte >> 4];
                out[static_cast<size_t>(i * 8 + j * 2 + 1)] = kHex[byte & 0x0fu];
            }
        }
        return out;
    }

private:
    static uint32_t Rotr(uint32_t x, unsigned n) { return (x >> n) | (x << (32 - n)); }

    void Transform(const uint8_t* block) {
        static const uint32_t K[64] = {
            0x428a2f98u, 0x71374491u, 0xb5c0fbcfu, 0xe9b5dba5u, 0x3956c25bu, 0x59f111f1u, 0x923f82a4u, 0xab1c5ed5u,
            0xd807aa98u, 0x12835b01u, 0x243185beu, 0x550c7dc3u, 0x72be5d74u, 0x80deb1feu, 0x9bdc06a7u, 0xc19bf174u,
            0xe49b69c1u, 0xefbe4786u, 0x0fc19dc6u, 0x240ca1ccu, 0x2de92c6fu, 0x4a7484aau, 0x5cb0a9dcu, 0x76f988dau,
            0x983e5152u, 0xa831c66du, 0xb00327c8u, 0xbf597fc7u, 0xc6e00bf3u, 0xd5a79147u, 0x06ca6351u, 0x14292967u,
            0x27b70a85u, 0x2e1b2138u, 0x4d2c6dfcu, 0x53380d13u, 0x650a7354u, 0x766a0abbu, 0x81c2c92eu, 0x92722c85u,
            0xa2bfe8a1u, 0xa81a664bu, 0xc24b8b70u, 0xc76c51a3u, 0xd192e819u, 0xd6990624u, 0xf40e3585u, 0x106aa070u,
            0x19a4c116u, 0x1e376c08u, 0x2748774cu, 0x34b0bcb5u, 0x391c0cb3u, 0x4ed8aa4au, 0x5b9cca4fu, 0x682e6ff3u,
            0x748f82eeu, 0x78a5636fu, 0x84c87814u, 0x8cc70208u, 0x90befffau, 0xa4506cebu, 0xbef9a3f7u, 0xc67178f2u,
        };
        uint32_t w[64];
        for (int i = 0; i < 16; ++i) {
            w[i] = (static_cast<uint32_t>(block[i * 4]) << 24) | (static_cast<uint32_t>(block[i * 4 + 1]) << 16) |
                   (static_cast<uint32_t>(block[i * 4 + 2]) << 8) | static_cast<uint32_t>(block[i * 4 + 3]);
        }
        for (int i = 16; i < 64; ++i) {
            const uint32_t s0 = Rotr(w[i - 15], 7) ^ Rotr(w[i - 15], 18) ^ (w[i - 15] >> 3);
            const uint32_t s1 = Rotr(w[i - 2], 17) ^ Rotr(w[i - 2], 19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16] + s0 + w[i - 7] + s1;
        }
        uint32_t a = h_[0], b = h_[1], c = h_[2], d = h_[3];
        uint32_t e = h_[4], f = h_[5], g = h_[6], hh = h_[7];
        for (int i = 0; i < 64; ++i) {
            const uint32_t S1 = Rotr(e, 6) ^ Rotr(e, 11) ^ Rotr(e, 25);
            const uint32_t ch = (e & f) ^ ((~e) & g);
            const uint32_t temp1 = hh + S1 + ch + K[i] + w[i];
            const uint32_t S0 = Rotr(a, 2) ^ Rotr(a, 13) ^ Rotr(a, 22);
            const uint32_t maj = (a & b) ^ (a & c) ^ (b & c);
            const uint32_t temp2 = S0 + maj;
            hh = g; g = f; f = e; e = d + temp1;
            d = c; c = b; b = a; a = temp1 + temp2;
        }
        h_[0] += a; h_[1] += b; h_[2] += c; h_[3] += d;
        h_[4] += e; h_[5] += f; h_[6] += g; h_[7] += hh;
    }

    uint32_t h_[8]{};
    uint8_t buf_[64]{};
    size_t bufLen_ = 0;
    uint64_t total_ = 0;
};

// ===========================================================================
// Strict UTF-8 helpers.
// ===========================================================================
// Returns std::string::npos when valid, otherwise the byte offset of the first
// invalid sequence. Rejects overlong forms, UTF-8 encoded surrogates, code
// points above U+10FFFF, stray continuations and truncated sequences.
size_t FirstInvalidUtf8(const std::string& s) {
    const unsigned char* p = reinterpret_cast<const unsigned char*>(s.data());
    const size_t n = s.size();
    size_t i = 0;
    while (i < n) {
        const unsigned char c = p[i];
        if (c < 0x80) { ++i; continue; }
        size_t need = 0;
        unsigned int cp = 0;
        if (c >= 0xC2 && c <= 0xDF) { need = 1; cp = c & 0x1Fu; }
        else if (c >= 0xE0 && c <= 0xEF) { need = 2; cp = c & 0x0Fu; }
        else if (c >= 0xF0 && c <= 0xF4) { need = 3; cp = c & 0x07u; }
        else return i;
        if (i + need >= n) return i;
        for (size_t k = 1; k <= need; ++k) {
            const unsigned char d = p[i + k];
            if ((d & 0xC0) != 0x80) return i;
            cp = (cp << 6) | (d & 0x3Fu);
        }
        if (need == 2 && cp < 0x800u) return i;
        if (need == 3 && (cp < 0x10000u || cp > 0x10FFFFu)) return i;
        if (cp >= 0xD800u && cp <= 0xDFFFu) return i;
        i += need + 1;
    }
    return std::string::npos;
}

void AppendUtf8(std::string& out, unsigned int cp) {
    if (cp <= 0x7Fu) {
        out.push_back(static_cast<char>(cp));
    } else if (cp <= 0x7FFu) {
        out.push_back(static_cast<char>(0xC0u | (cp >> 6)));
        out.push_back(static_cast<char>(0x80u | (cp & 0x3Fu)));
    } else if (cp <= 0xFFFFu) {
        out.push_back(static_cast<char>(0xE0u | (cp >> 12)));
        out.push_back(static_cast<char>(0x80u | ((cp >> 6) & 0x3Fu)));
        out.push_back(static_cast<char>(0x80u | (cp & 0x3Fu)));
    } else {
        out.push_back(static_cast<char>(0xF0u | (cp >> 18)));
        out.push_back(static_cast<char>(0x80u | ((cp >> 12) & 0x3Fu)));
        out.push_back(static_cast<char>(0x80u | ((cp >> 6) & 0x3Fu)));
        out.push_back(static_cast<char>(0x80u | (cp & 0x3Fu)));
    }
}

// ===========================================================================
// Error state (byte offset is converted to line/column once at the boundary).
// ===========================================================================
struct RawError {
    bool failed = false;
    std::string code;
    std::string path;
    std::string detail;
    size_t offset = 0;

    void Set(const char* c, const std::string& p, size_t off, const char* d) {
        if (failed) return;
        failed = true;
        code = c;
        path = p;
        detail = d;
        offset = off;
    }
};

// ===========================================================================
// Strict JSON value tree + parser (independent of deck_protocol's private one).
// ===========================================================================
struct JValue {
    enum Kind { Null, Bool, Number, String, Array, Object } kind = Null;
    bool b = false;
    std::string text; // number token or decoded string
    std::vector<JValue> arr;
    std::vector<std::pair<std::string, JValue>> obj;
    size_t offset = 0; // byte offset of the value's first character in the raw document

    const JValue* Find(std::string_view key) const {
        for (const auto& kv : obj) {
            if (kv.first == key) return &kv.second;
        }
        return nullptr;
    }
};

class JsonParser {
public:
    JsonParser(const std::string& src, RawError& err) : s_(src), err_(err) {}

    bool Parse(JValue& out) {
        SkipWs();
        if (!ParseValue(out, 0)) return false;
        SkipWs();
        if (i_ != s_.size()) return Syntax("trailing data after JSON value");
        return true;
    }

private:
    const std::string& s_;
    RawError& err_;
    size_t i_ = 0;

    bool Syntax(const char* detail) {
        err_.Set("catalog_invalid_json", "$", i_, detail);
        return false;
    }

    void SkipWs() {
        while (i_ < s_.size() && (s_[i_] == ' ' || s_[i_] == '\t' || s_[i_] == '\r' || s_[i_] == '\n')) ++i_;
    }

    bool Literal(std::string_view lit) {
        if (s_.compare(i_, lit.size(), lit) != 0) return Syntax("invalid literal");
        i_ += lit.size();
        return true;
    }

    static int HexVal(char c) {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    }

    bool ParseHex4(unsigned int& out) {
        if (i_ + 4 > s_.size()) return Syntax("truncated unicode escape");
        out = 0;
        for (int k = 0; k < 4; ++k) {
            const int h = HexVal(s_[i_++]);
            if (h < 0) return Syntax("invalid unicode escape");
            out = (out << 4) | static_cast<unsigned int>(h);
        }
        return true;
    }

    bool ParseString(std::string& out) {
        if (i_ >= s_.size() || s_[i_] != '"') return Syntax("expected string");
        ++i_;
        out.clear();
        while (i_ < s_.size()) {
            const unsigned char c = static_cast<unsigned char>(s_[i_++]);
            if (c == '"') return true;
            if (c < 0x20) return Syntax("unescaped control character in string");
            if (c != '\\') {
                out.push_back(static_cast<char>(c));
                continue;
            }
            if (i_ >= s_.size()) return Syntax("truncated escape");
            const char esc = s_[i_++];
            switch (esc) {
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
                    if (cp >= 0xD800u && cp <= 0xDBFFu) {
                        // Python's json decoder combines a high surrogate only when it is
                        // immediately followed by a \uXXXX low surrogate; otherwise the
                        // lone surrogate is kept in the decoded string and later fails the
                        // strict id/version validation (never a valid catalog string).
                        bool combined = false;
                        if (i_ + 6 <= s_.size() && s_[i_] == '\\' && s_[i_ + 1] == 'u') {
                            unsigned int lo = 0;
                            bool hexOk = true;
                            for (int k = 0; k < 4; ++k) {
                                const int h = HexVal(s_[i_ + 2 + static_cast<size_t>(k)]);
                                if (h < 0) { hexOk = false; break; }
                                lo = (lo << 4) | static_cast<unsigned int>(h);
                            }
                            if (hexOk && lo >= 0xDC00u && lo <= 0xDFFFu) {
                                i_ += 6;
                                cp = 0x10000u + ((cp - 0xD800u) << 10) + (lo - 0xDC00u);
                                combined = true;
                            }
                        }
                        if (!combined) {
                            // Encode the lone surrogate as a 3-byte CESU-8 style sequence;
                            // it is not ASCII and therefore can never satisfy any id/regex.
                            AppendUtf8(out, cp);
                            break;
                        }
                    }
                    // cp == 0 and lone low surrogates are decoded as Python does; they
                    // cannot satisfy any catalog identifier, version or enum rule.
                    AppendUtf8(out, cp);
                    break;
                }
                default: return Syntax("invalid escape");
            }
        }
        return Syntax("unterminated string");
    }

    bool ParseNumber(JValue& out) {
        const size_t start = i_;
        if (i_ < s_.size() && s_[i_] == '-') ++i_;
        if (i_ >= s_.size()) return Syntax("invalid number");
        if (s_[i_] == '0') {
            ++i_;
            if (i_ < s_.size() && s_[i_] >= '0' && s_[i_] <= '9') return Syntax("leading zero in number");
        } else if (s_[i_] >= '1' && s_[i_] <= '9') {
            while (i_ < s_.size() && s_[i_] >= '0' && s_[i_] <= '9') ++i_;
        } else {
            return Syntax("invalid number");
        }
        if (i_ < s_.size() && s_[i_] == '.') {
            ++i_;
            if (i_ >= s_.size() || s_[i_] < '0' || s_[i_] > '9') return Syntax("invalid fraction");
            while (i_ < s_.size() && s_[i_] >= '0' && s_[i_] <= '9') ++i_;
        }
        if (i_ < s_.size() && (s_[i_] == 'e' || s_[i_] == 'E')) {
            ++i_;
            if (i_ < s_.size() && (s_[i_] == '+' || s_[i_] == '-')) ++i_;
            if (i_ >= s_.size() || s_[i_] < '0' || s_[i_] > '9') return Syntax("invalid exponent");
            while (i_ < s_.size() && s_[i_] >= '0' && s_[i_] <= '9') ++i_;
        }
        out.kind = JValue::Number;
        out.text = s_.substr(start, i_ - start);
        return true;
    }

    bool ParseValue(JValue& out, int depth) {
        if (depth > kMaxJsonDepth) {
            err_.Set("catalog_depth_exceeded", "$", i_, "JSON nesting depth exceeds 16");
            return false;
        }
        SkipWs();
        if (i_ >= s_.size()) return Syntax("unexpected end of input");
        out.offset = i_;
        const char c = s_[i_];
        if (c == '"') {
            out.kind = JValue::String;
            return ParseString(out.text);
        }
        if (c == '{') return ParseObject(out, depth + 1);
        if (c == '[') return ParseArray(out, depth + 1);
        if (c == 't') { out.kind = JValue::Bool; out.b = true; return Literal("true"); }
        if (c == 'f') { out.kind = JValue::Bool; out.b = false; return Literal("false"); }
        if (c == 'n') { out.kind = JValue::Null; return Literal("null"); }
        if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber(out);
        return Syntax("unexpected character");
    }

    bool ParseArray(JValue& out, int depth) {
        if (depth > kMaxJsonDepth) {
            err_.Set("catalog_depth_exceeded", "$", i_, "JSON nesting depth exceeds 16");
            return false;
        }
        // s_[i_] == '['
        ++i_;
        out.kind = JValue::Array;
        SkipWs();
        if (i_ < s_.size() && s_[i_] == ']') { ++i_; return true; }
        while (true) {
            JValue v;
            if (!ParseValue(v, depth)) return false;
            out.arr.push_back(std::move(v));
            SkipWs();
            if (i_ >= s_.size()) return Syntax("unterminated array");
            if (s_[i_] == ',') { ++i_; continue; }
            if (s_[i_] == ']') { ++i_; return true; }
            return Syntax("expected ',' or ']'");
        }
    }

    bool ParseObject(JValue& out, int depth) {
        if (depth > kMaxJsonDepth) {
            err_.Set("catalog_depth_exceeded", "$", i_, "JSON nesting depth exceeds 16");
            return false;
        }
        // s_[i_] == '{'
        ++i_;
        out.kind = JValue::Object;
        SkipWs();
        std::unordered_set<std::string> seen;
        if (i_ < s_.size() && s_[i_] == '}') { ++i_; return true; }
        while (true) {
            SkipWs();
            std::string key;
            if (!ParseString(key)) return false;
            if (!seen.insert(key).second) {
                err_.Set("catalog_duplicate_key", "$", i_, "duplicate object key");
                return false;
            }
            SkipWs();
            if (i_ >= s_.size() || s_[i_] != ':') return Syntax("expected ':'");
            ++i_;
            JValue v;
            if (!ParseValue(v, depth)) return false;
            out.obj.emplace_back(std::move(key), std::move(v));
            SkipWs();
            if (i_ >= s_.size()) return Syntax("unterminated object");
            if (s_[i_] == ',') { ++i_; continue; }
            if (s_[i_] == '}') { ++i_; return true; }
            return Syntax("expected ',' or '}'");
        }
    }
};

// ===========================================================================
// Identifier / version rules (shared with the Python reference loader).
// ===========================================================================
bool IsLowerAlnumHyphen(char c) {
    return (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-';
}

// One segment: [a-z][a-z0-9-]{0,maxTail}
bool IsSegment(const std::string& s, size_t maxTail) {
    if (s.empty() || s.size() > maxTail + 1) return false;
    if (!(s[0] >= 'a' && s[0] <= 'z')) return false;
    for (size_t i = 1; i < s.size(); ++i) {
        if (!IsLowerAlnumHyphen(s[i])) return false;
    }
    return true;
}

// Primitive preset id: ^[a-z][a-z0-9-]{0,15}\.[a-z][a-z0-9-]{0,15}$
bool IsPrimitiveId(const std::string& s) {
    const size_t dot = s.find('.');
    if (dot == std::string::npos) return false;
    if (s.find('.', dot + 1) != std::string::npos) return false;
    return IsSegment(s.substr(0, dot), 15) && IsSegment(s.substr(dot + 1), 15);
}

// Template id: ^[a-z][a-z0-9-]{0,31}$
bool IsTemplateId(const std::string& s) { return IsSegment(s, 31); }

// Slot name: ^[a-z][a-z0-9-]{0,15}$
bool IsSlotName(const std::string& s) { return IsSegment(s, 15); }

// catalogVersion: ^[A-Za-z0-9][A-Za-z0-9._-]{0,31}$
bool IsCatalogVersion(const std::string& s) {
    if (s.empty() || s.size() > 32) return false;
    const char f = s[0];
    const bool firstOk = (f >= 'A' && f <= 'Z') || (f >= 'a' && f <= 'z') || (f >= '0' && f <= '9');
    if (!firstOk) return false;
    for (size_t i = 1; i < s.size(); ++i) {
        const char c = s[i];
        const bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
        if (!ok) return false;
    }
    return true;
}

// ===========================================================================
// Semantic validation against the closed grammar.
// ===========================================================================
enum class IntToken { Ok, NotInteger, OutOfRange };

// Accepts only JSON integer tokens (optional '-', digits, no fraction/exponent).
IntToken ParseIntToken(const JValue& v, int64_t& out) {
    if (v.kind != JValue::Number) return IntToken::NotInteger;
    const std::string& t = v.text;
    if (t.find_first_of(".eE") != std::string::npos) return IntToken::NotInteger;
    int64_t value = 0;
    const char* first = t.data();
    const char* last = t.data() + t.size();
    const auto r = std::from_chars(first, last, value, 10);
    if (r.ec == std::errc::result_out_of_range) return IntToken::OutOfRange;
    if (r.ec != std::errc() || r.ptr != last) return IntToken::NotInteger;
    out = value;
    return IntToken::Ok;
}

bool IsSimpleKey(const std::string& k) {
    // The Python reference uses re.match(r"^[A-Za-z_][A-Za-z0-9_]*$", key).
    // In Python `$` also matches just before a single trailing newline, so
    // "abc\n" is a "simple" key there and its path is "$.abc\n".  Mirror that
    // quirk byte for byte so both loaders format identical paths.
    size_t n = k.size();
    if (n > 0 && k[n - 1] == '\n') --n;
    if (n == 0) return false;
    const char f = k[0];
    if (!((f >= 'A' && f <= 'Z') || (f >= 'a' && f <= 'z') || f == '_')) return false;
    for (size_t i = 1; i < n; ++i) {
        const char c = k[i];
        if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_')) return false;
    }
    return true;
}

// Approximates Python's ascii(key) for bracket-quoted path segments.
std::string AsciiKey(const std::string& s) {
    static const char kHex[] = "0123456789abcdef";
    const bool hasSingle = s.find('\'') != std::string::npos;
    const bool hasDouble = s.find('"') != std::string::npos;
    const char quote = (hasSingle && !hasDouble) ? '"' : '\'';
    std::string out;
    out.push_back(quote);
    for (const unsigned char c : s) {
        if (c == '\\') {
            out += "\\\\";
        } else if (c == static_cast<unsigned char>(quote)) {
            out.push_back('\\');
            out.push_back(static_cast<char>(c));
        } else if (c == '\n') {
            out += "\\n";
        } else if (c == '\r') {
            out += "\\r";
        } else if (c == '\t') {
            out += "\\t";
        } else if (c >= 0x20 && c <= 0x7E) {
            out.push_back(static_cast<char>(c));
        } else {
            out += "\\x";
            out.push_back(kHex[(c >> 4) & 0x0F]);
            out.push_back(kHex[c & 0x0F]);
        }
    }
    out.push_back(quote);
    return out;
}

// Same shape as the Python reference's `_jp(base, key)`:
//   simple identifier -> base + "." + key
//   anything else     -> base + "[" + ascii(key) + "]"
std::string JoinPath(const std::string& parent, const std::string& key) {
    if (IsSimpleKey(key)) return parent + "." + key;
    return parent + "[" + AsciiKey(key) + "]";
}

std::string FieldPath(const std::string& parent, const char* key) {
    return JoinPath(parent, std::string(key));
}

std::string IndexPath(const std::string& parent, size_t index) {
    return parent + "[" + std::to_string(index) + "]";
}

const CatalogPrimitive* FindInVector(const std::vector<CatalogPrimitive>& prims, const std::string& id) {
    for (const auto& p : prims) {
        if (p.id == id) return &p;
    }
    return nullptr;
}

class Validator {
public:
    explicit Validator(RawError& err) : err_(err) {}

    bool ValidateRoot(const JValue& root, CatalogSnapshot& snapOut) {
        if (root.kind != JValue::Object) return Fail("catalog_invalid_type", "$", root.offset, "root must be an object");
        if (!Closed(root, "$", { "schemaVersion", "catalogVersion", "primitives", "templates" })) return false;

        const JValue* sv = Need(root, "$", "schemaVersion");
        if (!sv) return false;
        const JValue* cv = Need(root, "$", "catalogVersion");
        if (!cv) return false;
        const JValue* pv = Need(root, "$", "primitives");
        if (!pv) return false;
        const JValue* tv = Need(root, "$", "templates");
        if (!tv) return false;

        const std::string sp = "$.schemaVersion";
        if (sv->kind != JValue::Number) return Fail("catalog_invalid_type", sp, sv->offset, "schemaVersion must be integer 2");
        int64_t schema = 0;
        const IntToken st = ParseIntToken(*sv, schema);
        if (st == IntToken::NotInteger) return Fail("catalog_invalid_type", sp, sv->offset, "schemaVersion must be integer 2");
        if (st == IntToken::OutOfRange || schema != static_cast<int64_t>(kCatalogV2SchemaVersion)) {
            return Fail("catalog_invalid_schema_version", sp, sv->offset, "unsupported schemaVersion");
        }

        const std::string cp = "$.catalogVersion";
        if (cv->kind != JValue::String) return Fail("catalog_invalid_type", cp, cv->offset, "catalogVersion must be a string");
        if (!IsCatalogVersion(cv->text)) return Fail("catalog_invalid_version", cp, cv->offset, "catalogVersion does not match the required pattern");

        const std::string pp = "$.primitives";
        if (pv->kind != JValue::Object) return Fail("catalog_invalid_type", pp, pv->offset, "primitives must be an object");
        if (pv->obj.size() > static_cast<size_t>(kCatalogV2MaxPrimitives)) return Fail("catalog_limit_exceeded", pp, pv->offset, "too many primitives");

        std::vector<CatalogPrimitive> prims;
        prims.reserve(pv->obj.size());
        for (const auto& entry : pv->obj) {
            const std::string& id = entry.first;
            const std::string path = "$.primitives";
            if (!IsPrimitiveId(id)) return Fail("catalog_invalid_id", path, entry.second.offset, "invalid primitive id");
            CatalogPrimitive prim;
            if (!ValidatePrimitive(id, entry.second, prim)) return false;
            prims.push_back(std::move(prim));
        }

        const std::string tp = "$.templates";
        if (tv->kind != JValue::Object) return Fail("catalog_invalid_type", tp, tv->offset, "templates must be an object");
        if (tv->obj.size() > static_cast<size_t>(kCatalogV2MaxTemplates)) return Fail("catalog_limit_exceeded", tp, tv->offset, "too many templates");
        std::vector<CatalogTemplate> tmpls;
        tmpls.reserve(tv->obj.size());
        for (const auto& entry : tv->obj) {
            const std::string& id = entry.first;
            const std::string path = "$.templates";
            if (!IsTemplateId(id)) return Fail("catalog_invalid_id", path, entry.second.offset, "invalid template id");
            CatalogTemplate tmpl;
            if (!ValidateTemplate(id, entry.second, prims, tmpl)) return false;
            tmpls.push_back(std::move(tmpl));
        }

        std::sort(prims.begin(), prims.end(), [](const CatalogPrimitive& a, const CatalogPrimitive& b) { return a.id < b.id; });
        std::sort(tmpls.begin(), tmpls.end(), [](const CatalogTemplate& a, const CatalogTemplate& b) { return a.id < b.id; });

        CatalogSnapshot snap;
        snap.schemaVersion = kCatalogV2SchemaVersion;
        snap.catalogVersion = cv->text;
        snap.primitives = std::move(prims);
        snap.templates = std::move(tmpls);
        snapOut = std::move(snap);
        return true;
    }

private:
    RawError& err_;

    bool Fail(const char* code, const std::string& path, size_t offset, const char* detail) {
        err_.Set(code, path, offset, detail);
        return false;
    }

    bool Closed(const JValue& obj, const std::string& path, std::initializer_list<const char*> allowed) {
        for (const auto& kv : obj.obj) {
            bool known = false;
            for (const char* a : allowed) {
                if (kv.first == a) { known = true; break; }
            }
            if (!known) return Fail("catalog_unknown_field", JoinPath(path, kv.first), kv.second.offset, "unknown field is not allowed");
        }
        return true;
    }

    const JValue* Need(const JValue& obj, const std::string& parentPath, const char* key) {
        const JValue* v = obj.Find(key);
        if (!v) {
            Fail("catalog_missing_field", FieldPath(parentPath, key), obj.offset, "required field is missing");
            return nullptr;
        }
        return v;
    }

    // Required integer field; maps non-integer tokens to catalog_invalid_type.
    // Out-of-range integers are reported through `rangeCode` so that arbitrarily
    // large Python ints and int64-overflowing C++ tokens classify identically.
    bool IntField(const JValue& obj, const std::string& parentPath, const char* key, const char* rangeCode,
                  std::string& outPath, int64_t& out) {
        const JValue* v = Need(obj, parentPath, key);
        if (!v) return false;
        outPath = FieldPath(parentPath, key);
        if (v->kind != JValue::Number) return Fail("catalog_invalid_type", outPath, v->offset, "integer required");
        const IntToken r = ParseIntToken(*v, out);
        if (r == IntToken::NotInteger) return Fail("catalog_invalid_type", outPath, v->offset, "integer required (no fraction or exponent)");
        // Int64 overflow is the field's range error.  For flex limits the
        // Python reference reports the enclosing limits object (not the leaf)
        // because the arbitrary-precision int passes its type check and then
        // fails the combined limits constraint.
        if (r == IntToken::OutOfRange) return Fail(rangeCode, parentPath, v->offset, "integer out of allowed range");
        return true;
    }

    bool ValidateLengthObject(const JValue& lv, const std::string& primitivePath, CatalogSliderLength& out) {
        const std::string lp = FieldPath(primitivePath, "length");
        if (lv.kind != JValue::Object) return Fail("catalog_invalid_type", lp, lv.offset, "length must be an object");
        if (!Closed(lv, lp, { "default", "min", "max", "allowFixed" })) return false;

        const JValue* dv = Need(lv, lp, "default");
        if (!dv) return false;
        const JValue* minv = Need(lv, lp, "min");
        if (!minv) return false;
        const JValue* maxv = Need(lv, lp, "max");
        if (!maxv) return false;
        const JValue* afv = Need(lv, lp, "allowFixed");
        if (!afv) return false;

        const std::string dp = FieldPath(lp, "default");
        const std::string minp = FieldPath(lp, "min");
        const std::string maxp = FieldPath(lp, "max");
        const std::string afp = FieldPath(lp, "allowFixed");

        // Same check order as the Python reference: default kind, min/max kinds,
        // allowFixed kind, then all range and default semantics.
        bool defaultIsInt = false;
        int64_t defaultDip = 0;
        IntToken defaultRes = IntToken::Ok;
        if (dv->kind == JValue::String) {
            if (dv->text != "fill") return Fail("catalog_invalid_length", dp, dv->offset, "default must be \"fill\" or integer DIP");
        } else if (dv->kind == JValue::Number) {
            defaultRes = ParseIntToken(*dv, defaultDip);
            if (defaultRes == IntToken::NotInteger) return Fail("catalog_invalid_type", dp, dv->offset, "default must be \"fill\" or integer DIP");
            defaultIsInt = true;
        } else {
            return Fail("catalog_invalid_type", dp, dv->offset, "default must be \"fill\" or integer DIP");
        }

        int64_t mn = 0;
        int64_t mx = 0;
        if (minv->kind != JValue::Number) return Fail("catalog_invalid_type", minp, minv->offset, "integer DIP required");
        const IntToken minRes = ParseIntToken(*minv, mn);
        if (minRes == IntToken::NotInteger) return Fail("catalog_invalid_type", minp, minv->offset, "integer DIP required (no fraction or exponent)");
        if (maxv->kind != JValue::Number) return Fail("catalog_invalid_type", maxp, maxv->offset, "integer DIP required");
        const IntToken maxRes = ParseIntToken(*maxv, mx);
        if (maxRes == IntToken::NotInteger) return Fail("catalog_invalid_type", maxp, maxv->offset, "integer DIP required (no fraction or exponent)");
        if (afv->kind != JValue::Bool) return Fail("catalog_invalid_type", afp, afv->offset, "allowFixed must be boolean");
        const bool allowFixed = afv->b;

        if (minRes == IntToken::OutOfRange || maxRes == IntToken::OutOfRange ||
            mn < kCatalogV2SliderAbsMinDip || mx > kCatalogV2SliderAbsMaxDip || mn > mx) {
            return Fail("catalog_invalid_length", lp, lv.offset, "slider length must satisfy 96 <= min <= max <= 480");
        }
        bool defaultFill = true;
        if (defaultIsInt) {
            if (!allowFixed) return Fail("catalog_invalid_length", dp, dv->offset, "integer default requires allowFixed true");
            if (defaultRes == IntToken::OutOfRange || defaultDip < mn || defaultDip > mx) {
                return Fail("catalog_invalid_length", dp, dv->offset, "default outside [min, max]");
            }
            defaultFill = false;
        }

        out.defaultValueFill = defaultFill;
        out.defaultDip = defaultFill ? 0 : static_cast<int>(defaultDip);
        out.minDip = static_cast<int>(mn);
        out.maxDip = static_cast<int>(mx);
        out.allowFixed = allowFixed;
        return true;
    }

    bool ValidatePrimitive(const std::string& id, const JValue& obj, CatalogPrimitive& out) {
        const std::string p = JoinPath("$.primitives", id);
        if (obj.kind != JValue::Object) return Fail("catalog_invalid_type", p, obj.offset, "primitive must be an object");
        if (!Closed(obj, p, { "kernel", "length" })) return false;

        const JValue* kv = Need(obj, p, "kernel");
        if (!kv) return false;
        const std::string kp = FieldPath(p, "kernel");
        if (kv->kind != JValue::String) return Fail("catalog_invalid_type", kp, kv->offset, "kernel must be a string");
        const CatalogKernelCapability* cap = FindCatalogKernel(kv->text);
        if (!cap) return Fail("catalog_unknown_kernel", kp, kv->offset, "kernel is not in the compiled capability table");

        out.id = id;
        out.kernel = cap->kernel;
        out.length = CatalogSliderLength{};
        const JValue* lv = obj.Find("length");
        if (cap->kernel == CatalogKernel::Slider) {
            if (!lv) {
                out.length.defaultValueFill = cap->defaultLengthFill;
                out.length.defaultDip = 0;
                out.length.minDip = cap->minLengthDip;
                out.length.maxDip = cap->maxLengthDip;
                out.length.allowFixed = cap->allowFixedLength;
            } else if (!ValidateLengthObject(*lv, p, out.length)) {
                return false;
            }
        } else {
            if (lv) return Fail("catalog_invalid_length", FieldPath(p, "length"), lv->offset, "length is only allowed for slider-kernel primitives");
            // Deterministic neutral values; not meaningful for non-slider kernels.
            out.length.defaultValueFill = true;
            out.length.defaultDip = 0;
            out.length.minDip = 0;
            out.length.maxDip = 0;
            out.length.allowFixed = false;
        }
        return true;
    }

    bool ValidateTemplate(const std::string& id, const JValue& obj, const std::vector<CatalogPrimitive>& prims, CatalogTemplate& out) {
        out.id = id;
        const std::string p = JoinPath("$.templates", id);
        if (obj.kind != JValue::Object) return Fail("catalog_invalid_type", p, obj.offset, "template must be an object");
        const JValue* kindv = obj.Find("kind");
        if (!kindv) return Fail("catalog_missing_field", FieldPath(p, "kind"), obj.offset, "required field is missing");
        const std::string kp = FieldPath(p, "kind");
        if (kindv->kind != JValue::String) return Fail("catalog_invalid_type", kp, kindv->offset, "kind must be a string");
        if (kindv->text == "fixed") {
            out.kind = CatalogTemplateKind::Fixed;
            return ValidateFixed(id, obj, p, prims, out);
        }
        if (kindv->text == "flex") {
            out.kind = CatalogTemplateKind::Flex;
            return ValidateFlex(obj, p, prims, out);
        }
        return Fail("catalog_invalid_kind", kp, kindv->offset, "template kind must be \"fixed\" or \"flex\"");
    }

    bool ValidateFrame(const JValue& obj, const std::string& templatePath, CatalogFrame& out) {
        const std::string fp = FieldPath(templatePath, "frame");
        if (obj.kind != JValue::Object) {
            return Fail("catalog_invalid_type", fp, obj.offset, "frame must be an object");
        }
        const JValue* mv = Need(obj, fp, "mode");
        if (!mv) return false;
        const std::string mp = FieldPath(fp, "mode");
        if (mv->kind != JValue::String) {
            return Fail("catalog_invalid_type", mp, mv->offset, "frame mode must be a string");
        }
        if (mv->text != "row") {
            return Fail("catalog_invalid_frame", mp, mv->offset, "unsupported frame mode");
        }
        if (!Closed(obj, fp, { "mode", "heightDip" })) return false;
        const JValue* hv = Need(obj, fp, "heightDip");
        if (!hv) return false;
        const std::string hp = FieldPath(fp, "heightDip");
        if (hv->kind != JValue::Number) {
            return Fail("catalog_invalid_type", hp, hv->offset, "frame heightDip must be integer DIP");
        }
        int64_t height = 0;
        const IntToken r = ParseIntToken(*hv, height);
        if (r == IntToken::NotInteger) {
            return Fail("catalog_invalid_type", hp, hv->offset,
                        "frame heightDip must be integer DIP (no fraction or exponent)");
        }
        if (r == IntToken::OutOfRange || height < kCatalogV2MinFrameHeightDip ||
            height > kCatalogV2MaxFrameHeightDip) {
            return Fail("catalog_invalid_frame", hp, hv->offset, "frame heightDip outside allowed range");
        }
        out.mode = CatalogFrameMode::Row;
        out.heightDip = static_cast<int>(height);
        return true;
    }

    bool ValidateFixed(const std::string& id, const JValue& obj, const std::string& p,
                       const std::vector<CatalogPrimitive>& prims, CatalogTemplate& out) {
        (void)id;
        if (!Closed(obj, p, { "kind", "frame", "row" })) return false;
        const JValue* row = Need(obj, p, "row");
        if (!row) return false;
        const JValue* fv = Need(obj, p, "frame");
        if (!fv) return false;
        if (!ValidateFrame(*fv, p, out.frame)) return false;
        const std::string rp = FieldPath(p, "row");
        if (row->kind != JValue::Array) return Fail("catalog_invalid_type", rp, row->offset, "row must be an array");
        if (row->arr.empty()) return Fail("catalog_invalid_limits", rp, row->offset, "row must not be empty");
        if (row->arr.size() > static_cast<size_t>(kCatalogV2MaxItemsPerRow)) return Fail("catalog_limit_exceeded", rp, row->offset, "row has too many slots");

        std::vector<CatalogSlot> slots;
        slots.reserve(row->arr.size());
        for (size_t i = 0; i < row->arr.size(); ++i) {
            const JValue& sv = row->arr[i];
            const std::string sp = IndexPath(rp, i);
            if (sv.kind != JValue::Object) return Fail("catalog_invalid_type", sp, sv.offset, "slot must be an object");
            if (!Closed(sv, sp, { "slot", "primitive", "required", "length" })) return false;

            const JValue* namev = Need(sv, sp, "slot");
            if (!namev) return false;
            const JValue* primv = Need(sv, sp, "primitive");
            if (!primv) return false;
            const JValue* reqv = Need(sv, sp, "required");
            if (!reqv) return false;

            const std::string np = FieldPath(sp, "slot");
            if (namev->kind != JValue::String) return Fail("catalog_invalid_type", np, namev->offset, "slot name must be a string");
            if (!IsSlotName(namev->text)) return Fail("catalog_invalid_id", np, namev->offset, "invalid slot name");
            for (const auto& existing : slots) {
                if (existing.slot == namev->text) return Fail("catalog_duplicate_entry", np, namev->offset, "duplicate slot name in row");
            }

            const std::string pp = FieldPath(sp, "primitive");
            if (primv->kind != JValue::String) return Fail("catalog_invalid_type", pp, primv->offset, "primitive must be a string");
            const CatalogPrimitive* prim = FindInVector(prims, primv->text);
            if (!prim) return Fail("catalog_unknown_primitive", pp, primv->offset, "slot references an undeclared primitive");

            const std::string reqp = FieldPath(sp, "required");
            if (reqv->kind != JValue::Bool) return Fail("catalog_invalid_type", reqp, reqv->offset, "required must be boolean");

            CatalogSlot slot;
            slot.slot = namev->text;
            slot.primitive = primv->text;
            slot.kernel = prim->kernel;
            slot.required = reqv->b;
            if (prim->kernel == CatalogKernel::Slider) {
                slot.lengthFill = prim->length.defaultValueFill;
                slot.lengthDip = prim->length.defaultValueFill ? 0 : prim->length.defaultDip;
            } else {
                slot.lengthFill = true;
                slot.lengthDip = 0;
            }

            const JValue* lenv = sv.Find("length");
            if (lenv) {
                const std::string lp = FieldPath(sp, "length");
                if (prim->kernel != CatalogKernel::Slider) {
                    return Fail("catalog_invalid_length", lp, lenv->offset, "length is only allowed on slider-kernel slots");
                }
                if (lenv->kind == JValue::String) {
                    if (lenv->text != "fill") return Fail("catalog_invalid_length", lp, lenv->offset, "length must be \"fill\" or integer DIP");
                    slot.lengthFill = true;
                    slot.lengthDip = 0;
                } else if (lenv->kind == JValue::Number) {
                    int64_t dip = 0;
                    const IntToken r = ParseIntToken(*lenv, dip);
                    // Any invalid slot length (including a non-integer number token) is
                    // catalog_invalid_length, matching the Python reference.
                    if (r != IntToken::Ok) return Fail("catalog_invalid_length", lp, lenv->offset, "length must be \"fill\" or integer DIP");
                    if (!prim->length.allowFixed) return Fail("catalog_invalid_length", lp, lenv->offset, "primitive does not allow fixed length");
                    if (dip < prim->length.minDip || dip > prim->length.maxDip) return Fail("catalog_invalid_length", lp, lenv->offset, "slot length outside the primitive's [min, max]");
                    slot.lengthFill = false;
                    slot.lengthDip = static_cast<int>(dip);
                } else {
                    return Fail("catalog_invalid_length", lp, lenv->offset, "length must be \"fill\" or integer DIP");
                }
            }
            slots.push_back(std::move(slot));
        }
        out.slots = std::move(slots);
        return true;
    }

    bool ValidateFlex(const JValue& obj, const std::string& p, const std::vector<CatalogPrimitive>& prims, CatalogTemplate& out) {
        if (!Closed(obj, p, { "kind", "justify", "frame", "allowed", "limits" })) return false;

        const JValue* jv = Need(obj, p, "justify");
        if (!jv) return false;
        const JValue* fv = Need(obj, p, "frame");
        if (!fv) return false;
        const JValue* av = Need(obj, p, "allowed");
        if (!av) return false;
        const JValue* lv = Need(obj, p, "limits");
        if (!lv) return false;
        const std::string jp = FieldPath(p, "justify");
        if (jv->kind != JValue::String) {
            return Fail("catalog_invalid_type", jp, jv->offset, "justify must be a string");
        }
        if (jv->text == "start") {
            out.justify = CatalogFlexJustify::Start;
        } else if (jv->text == "space-between") {
            out.justify = CatalogFlexJustify::SpaceBetween;
        } else {
            return Fail("catalog_invalid_justify", jp, jv->offset,
                        "justify must be \"start\" or \"space-between\"");
        }
        if (!ValidateFrame(*fv, p, out.frame)) return false;
        const std::string ap = FieldPath(p, "allowed");
        if (av->kind != JValue::Array) return Fail("catalog_invalid_type", ap, av->offset, "allowed must be an array");
        if (av->arr.empty()) return Fail("catalog_invalid_limits", ap, av->offset, "allowed must not be empty");
        if (av->arr.size() > 128) return Fail("catalog_limit_exceeded", ap, av->offset, "allowed has too many entries");

        std::vector<std::string> allowed;
        allowed.reserve(av->arr.size());
        bool hasSlider = false;
        bool hasButton = false;
        for (size_t i = 0; i < av->arr.size(); ++i) {
            const JValue& ev = av->arr[i];
            const std::string ep = IndexPath(ap, i);
            if (ev.kind != JValue::String) return Fail("catalog_invalid_type", ep, ev.offset, "allowed entries must be primitive id strings");
            const CatalogPrimitive* prim = FindInVector(prims, ev.text);
            if (!prim) return Fail("catalog_unknown_primitive", ep, ev.offset, "allowed references an undeclared primitive");
            for (const auto& existing : allowed) {
                if (existing == ev.text) return Fail("catalog_duplicate_entry", ep, ev.offset, "duplicate primitive id in allowed");
            }
            allowed.push_back(ev.text);
            if (prim->kernel == CatalogKernel::Slider) hasSlider = true;
            if (prim->kernel == CatalogKernel::ButtonIcon) hasButton = true;
        }

        const std::string lp = FieldPath(p, "limits");
        if (lv->kind != JValue::Object) return Fail("catalog_invalid_type", lp, lv->offset, "limits must be an object");
        if (!Closed(*lv, lp, { "minItems", "maxItems", "maxSlider", "maxButtons" })) return false;
        // Presence of every required limit is checked before any value type,
        // as in the Python reference.
        if (!Need(*lv, lp, "minItems")) return false;
        if (!Need(*lv, lp, "maxItems")) return false;
        if (!Need(*lv, lp, "maxSlider")) return false;
        if (!Need(*lv, lp, "maxButtons")) return false;

        int64_t minItems = 0, maxItems = 0, maxSlider = 0, maxButtons = 0;
        std::string fp;
        if (!IntField(*lv, lp, "minItems", "catalog_invalid_limits", fp, minItems)) return false;
        if (!IntField(*lv, lp, "maxItems", "catalog_invalid_limits", fp, maxItems)) return false;
        if (!IntField(*lv, lp, "maxSlider", "catalog_invalid_limits", fp, maxSlider)) return false;
        if (!IntField(*lv, lp, "maxButtons", "catalog_invalid_limits", fp, maxButtons)) return false;

        const auto limitFail = [&](const char* /*key*/, const char* detail) {
            return Fail("catalog_invalid_limits", lp, lv->offset, detail);
        };
        if (minItems < 1) return limitFail("minItems", "minItems must be at least 1");
        if (maxItems > kCatalogV2MaxItemsPerRow) return limitFail("maxItems", "maxItems exceeds the compiled per-row limit");
        if (minItems > maxItems) return limitFail("minItems", "minItems must not exceed maxItems");
        if (maxSlider < 0 || maxSlider > kCatalogV2MaxFlexSlider) return limitFail("maxSlider", "maxSlider must be 0 or 1");
        if (maxSlider > maxItems) return limitFail("maxSlider", "maxSlider must not exceed maxItems");
        if (maxButtons < 0 || maxButtons > kCatalogV2MaxFlexButtons) return limitFail("maxButtons", "maxButtons must be 0..2");
        if (maxButtons > maxItems) return limitFail("maxButtons", "maxButtons must not exceed maxItems");
        if (maxSlider + maxButtons > maxItems) return limitFail("maxItems", "maxSlider + maxButtons must not exceed maxItems");
        if (maxSlider > 0 && !hasSlider) return limitFail("maxSlider", "maxSlider > 0 requires an allowed slider-kernel primitive");
        if (maxButtons > 0 && !hasButton) return limitFail("maxButtons", "maxButtons > 0 requires an allowed button.icon primitive");

        out.allowed = std::move(allowed);
        out.limits.minItems = static_cast<int>(minItems);
        out.limits.maxItems = static_cast<int>(maxItems);
        out.limits.maxSlider = static_cast<int>(maxSlider);
        out.limits.maxButtons = static_cast<int>(maxButtons);
        return true;
    }
};

void AssignError(const RawError& re, const std::string& bytes, CatalogError& err) {
    err.code = re.code;
    err.path = re.path;
    err.detail = re.detail;
    int line = 1;
    int column = 1;
    size_t limit = re.offset;
    if (limit > bytes.size()) limit = bytes.size();
    for (size_t k = 0; k < limit; ++k) {
        if (bytes[k] == '\n') {
            ++line;
            column = 1;
        } else {
            ++column;
        }
    }
    err.line = line;
    err.column = column;
}

// `err.rawSha256` must already hold the hash of `bytes` (or be left for the
// caller to keep). On failure only code/path/detail/line/column are written.
bool ParseCore(const std::string& bytes, CatalogSnapshot& out, CatalogError& err) {
    RawError re;
    const auto fail = [&]() {
        AssignError(re, bytes, err);
        return false;
    };

    if (bytes.empty()) {
        re.Set("catalog_invalid_json", "$", 0, "empty document");
        return fail();
    }
    if (bytes.size() >= 3 && static_cast<unsigned char>(bytes[0]) == 0xEF &&
        static_cast<unsigned char>(bytes[1]) == 0xBB && static_cast<unsigned char>(bytes[2]) == 0xBF) {
        re.Set("catalog_bom", "$", 0, "UTF-8 BOM is not allowed");
        return fail();
    }
    const size_t badUtf8 = FirstInvalidUtf8(bytes);
    if (badUtf8 != std::string::npos) {
        re.Set("catalog_invalid_utf8", "$", badUtf8, "invalid UTF-8 byte sequence");
        return fail();
    }

    JValue root;
    JsonParser parser(bytes, re);
    if (!parser.Parse(root)) return fail();

    CatalogSnapshot snap;
    Validator validator(re);
    if (!validator.ValidateRoot(root, snap)) return fail();

    snap.hash = err.rawSha256;
    out = std::move(snap);
    return true;
}

const CatalogKernelCapability kKernelCaps[] = {
    // kernel, name, supportsLength, defaultLengthFill, minDip, maxDip, allowFixedLength,
    // patchValue, patchText, patchEnabled, emitsChange, emitsCommit, emitsClick
    { CatalogKernel::Icon, "icon", false, false, 0, 0, false, false, false, false, false, false, false },
    { CatalogKernel::Slider, "slider", true, true, kCatalogV2SliderAbsMinDip, kCatalogV2SliderAbsMaxDip, true, true, false, true, true, true, false },
    { CatalogKernel::TextDetail, "text.detail", false, false, 0, 0, false, false, true, false, false, false, false },
    { CatalogKernel::ButtonIcon, "button.icon", false, false, 0, 0, false, false, false, true, false, false, true },
};

} // namespace

// ===========================================================================
// Public API
// ===========================================================================
std::string CatalogSha256Hex(const void* data, size_t size) {
    Sha256 hasher;
    if (data != nullptr && size > 0) hasher.Update(static_cast<const uint8_t*>(data), size);
    return hasher.FinalHex();
}

std::string CatalogSha256Hex(const std::string& bytes) {
    return CatalogSha256Hex(bytes.data(), bytes.size());
}

const CatalogKernelCapability* FindCatalogKernel(const std::string& name) {
    for (const auto& cap : kKernelCaps) {
        if (name == cap.name) return &cap;
    }
    return nullptr;
}

const CatalogKernelCapability* FindCatalogKernel(CatalogKernel kernel) {
    for (const auto& cap : kKernelCaps) {
        if (cap.kernel == kernel) return &cap;
    }
    return nullptr;
}

const char* CatalogKernelName(CatalogKernel kernel) {
    const CatalogKernelCapability* cap = FindCatalogKernel(kernel);
    return cap ? cap->name : "";
}

std::string CatalogError::Summary() const {
    std::string s = code;
    if (!path.empty()) s += " path=" + path;
    if (line > 0) s += " line=" + std::to_string(line) + ":" + std::to_string(column);
    if (!detail.empty()) s += " (" + detail + ")";
    return s;
}

bool ParseCatalogUtf8(const std::string& bytes, CatalogSnapshot& out, CatalogError* error) {
    CatalogError local;
    local.rawSha256 = CatalogSha256Hex(bytes);
    bool ok = false;
    if (bytes.size() > kCatalogV2MaxBytes) {
        local.code = "catalog_too_large";
        local.path = "$";
        local.detail = "raw size exceeds 131072 bytes";
        local.line = 0;
        local.column = 0;
        ok = false;
    } else {
        ok = ParseCore(bytes, out, local);
    }
    if (ok) local = CatalogError{};
    if (error != nullptr) *error = local;
    return ok;
}

bool LoadCatalogFile(const std::wstring& path, CatalogSnapshot& out, CatalogError* error) {
    CatalogError local;
    if (path.empty()) {
        local.code = "catalog_unreadable";
        local.path = "$";
        local.detail = "empty path";
        if (error != nullptr) *error = local;
        return false;
    }
    HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                           nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL | FILE_FLAG_SEQUENTIAL_SCAN, nullptr);
    if (h == INVALID_HANDLE_VALUE) {
        const DWORD e = GetLastError();
        if (e == ERROR_FILE_NOT_FOUND || e == ERROR_PATH_NOT_FOUND) {
            local.code = "catalog_missing";
            local.detail = "win32=" + std::to_string(static_cast<unsigned long>(e));
        } else {
            local.code = "catalog_unreadable";
            local.detail = "win32=" + std::to_string(static_cast<unsigned long>(e));
        }
        local.path = "$";
        if (error != nullptr) *error = local;
        return false;
    }

    Sha256 hasher;
    std::string bytes;
    bytes.reserve(kCatalogV2MaxBytes);
    bool tooLarge = false;
    bool readFailed = false;
    DWORD readErr = 0;
    uint8_t chunk[16384];
    for (;;) {
        DWORD got = 0;
        const BOOL ok = ReadFile(h, chunk, static_cast<DWORD>(sizeof(chunk)), &got, nullptr);
        if (!ok) {
            readFailed = true;
            readErr = GetLastError();
            break;
        }
        if (got == 0) break;
        hasher.Update(chunk, static_cast<size_t>(got));
        if (!tooLarge) {
            if (static_cast<size_t>(got) > kCatalogV2MaxBytes - bytes.size()) {
                tooLarge = true;
                bytes.clear();
            } else {
                bytes.append(reinterpret_cast<const char*>(chunk), static_cast<size_t>(got));
            }
        }
    }
    CloseHandle(h);
    local.rawSha256 = hasher.FinalHex();

    if (readFailed) {
        local.code = "catalog_unreadable";
        local.path = "$";
        local.detail = "win32=" + std::to_string(static_cast<unsigned long>(readErr));
        if (error != nullptr) *error = local;
        return false;
    }
    if (tooLarge) {
        local.code = "catalog_too_large";
        local.path = "$";
        local.detail = "raw size exceeds 131072 bytes";
        local.line = 0;
        local.column = 0;
        if (error != nullptr) *error = local;
        return false;
    }

    const bool ok = ParseCore(bytes, out, local);
    if (ok) local = CatalogError{};
    if (error != nullptr) *error = local;
    return ok;
}
