#include "deck_snapshot_v2.h"

#include <charconv>
#include <cstdint>
#include <cstring>
#include <initializer_list>
#include <string>
#include <string_view>
#include <unordered_map>
#include <unordered_set>
#include <utility>
#include <vector>

namespace {

constexpr int kMaxJsonDepth = kV2SnapshotMaxJsonDepth;

// ===========================================================================
// Strict UTF-8 helpers (raw input validation + decoded text validation).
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

// Mirrors src/deckhub2/model.py text_ok(..., allow_newline=False).
// The input is the decoded JSON string as stored by the parser. Escaped lone
// surrogates arrive as 3-byte surrogate code points and are rejected here.
bool TextAllowed(const std::string& s, size_t minCp, size_t maxCp, size_t maxBytes) {
    if (s.size() > maxBytes) return false;
    const unsigned char* p = reinterpret_cast<const unsigned char*>(s.data());
    const size_t n = s.size();
    size_t i = 0;
    size_t count = 0;
    while (i < n) {
        const unsigned char c = p[i];
        unsigned int cp = 0;
        size_t len = 1;
        if (c < 0x80) {
            cp = c;
        } else if (c >= 0xC2 && c <= 0xDF) {
            if (i + 1 >= n) return false;
            cp = (static_cast<unsigned int>(c & 0x1Fu) << 6) | static_cast<unsigned int>(p[i + 1] & 0x3Fu);
            len = 2;
        } else if (c >= 0xE0 && c <= 0xEF) {
            if (i + 2 >= n) return false;
            cp = (static_cast<unsigned int>(c & 0x0Fu) << 12) |
                 (static_cast<unsigned int>(p[i + 1] & 0x3Fu) << 6) | static_cast<unsigned int>(p[i + 2] & 0x3Fu);
            len = 3;
            if (c == 0xE0 && (p[i + 1] & 0xC0u) == 0x80u && (p[i + 1] & 0x3Fu) < 0x20u) return false;
        } else if (c >= 0xF0 && c <= 0xF4) {
            if (i + 3 >= n) return false;
            cp = (static_cast<unsigned int>(c & 0x07u) << 18) |
                 (static_cast<unsigned int>(p[i + 1] & 0x3Fu) << 12) |
                 (static_cast<unsigned int>(p[i + 2] & 0x3Fu) << 6) | static_cast<unsigned int>(p[i + 3] & 0x3Fu);
            len = 4;
        } else {
            return false;
        }
        if (cp > 0x10FFFFu) return false;
        if (cp >= 0xD800u && cp <= 0xDFFFu) return false;
        if (cp == 0u) return false;
        if (cp < 0x20u) return false;
        if (cp >= 0x7Fu && cp <= 0x9Fu) return false;
        if ((cp >= 0x202Au && cp <= 0x202Eu) || (cp >= 0x2066u && cp <= 0x2069u) || cp == 0x200Eu || cp == 0x200Fu)
            return false;
        ++count;
        i += len;
    }
    return count >= minCp && count <= maxCp;
}

bool GlyphAllowed(const std::string& s) {
    // validate_glyph: one code point, ord >= 0x20, text_ok(glyph,1,1,8).
    return TextAllowed(s, 1, 1, 8);
}

// ===========================================================================
// Error state (byte offset is converted to line/column at the boundary).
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
// Strict JSON value tree + parser (self-contained; mirrors the strictness of
// deck_catalog_v2's parser but reports snapshot_* codes and never depends on
// its symbols).
// ===========================================================================
struct JValue {
    enum Kind { Null, Bool, Number, String, Array, Object } kind = Null;
    bool b = false;
    std::string text; // number token or decoded string
    std::vector<JValue> arr;
    std::vector<std::pair<std::string, JValue>> obj;
    size_t offset = 0; // byte offset of the value's first character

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
        err_.Set("snapshot_invalid_json", "$", i_, detail);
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
                            // Lone surrogate: keep a 3-byte CESU-8 style sequence so
                            // TextAllowed rejects it (never a valid snapshot string).
                            AppendUtf8(out, cp);
                            break;
                        }
                    }
                    // cp == 0 and lone low surrogates are decoded like Python's json;
                    // TextAllowed rejects both for every wire string.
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
            err_.Set("snapshot_depth_exceeded", "$", i_, "JSON nesting depth exceeds 16");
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
            err_.Set("snapshot_depth_exceeded", "$", i_, "JSON nesting depth exceeds 16");
            return false;
        }
        ++i_; // '['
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
            err_.Set("snapshot_depth_exceeded", "$", i_, "JSON nesting depth exceeds 16");
            return false;
        }
        ++i_; // '{'
        out.kind = JValue::Object;
        SkipWs();
        std::unordered_set<std::string> seen;
        if (i_ < s_.size() && s_[i_] == '}') { ++i_; return true; }
        while (true) {
            SkipWs();
            std::string key;
            if (!ParseString(key)) return false;
            if (!seen.insert(key).second) {
                err_.Set("snapshot_duplicate_key", "$", i_, "duplicate object key");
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
// Identifier / version rules (src/deckhub2/constants.py).
// ===========================================================================
bool IsAsciiLower(char c) { return c >= 'a' && c <= 'z'; }
bool IsAsciiUpper(char c) { return c >= 'A' && c <= 'Z'; }
bool IsDigit(char c) { return c >= '0' && c <= '9'; }
bool IsLowerAlnum(char c) { return IsAsciiLower(c) || IsDigit(c); }
bool IsHexLower(char c) { return IsDigit(c) || (c >= 'a' && c <= 'f'); }

bool IsProviderId(const std::string& s) {
    // ^[a-z0-9][a-z0-9._-]{1,47}$
    if (s.size() < 2 || s.size() > 48) return false;
    if (!IsLowerAlnum(s[0])) return false;
    for (size_t i = 1; i < s.size(); ++i) {
        const char c = s[i];
        if (!(IsLowerAlnum(c) || c == '.' || c == '_' || c == '-')) return false;
    }
    return true;
}

bool IsRowOrTileId(const std::string& s) {
    // ^[a-z0-9][a-z0-9._-]{0,47}$
    if (s.empty() || s.size() > 48) return false;
    if (!IsLowerAlnum(s[0])) return false;
    for (size_t i = 1; i < s.size(); ++i) {
        const char c = s[i];
        if (!(IsLowerAlnum(c) || c == '.' || c == '_' || c == '-')) return false;
    }
    return true;
}

bool IsHyphenSegment(const std::string& s, size_t maxTail) {
    // [a-z][a-z0-9-]{0,maxTail}
    if (s.empty() || s.size() > maxTail + 1) return false;
    if (!IsAsciiLower(s[0])) return false;
    for (size_t i = 1; i < s.size(); ++i) {
        const char c = s[i];
        if (!(IsLowerAlnum(c) || c == '-')) return false;
    }
    return true;
}

bool IsTemplateId(const std::string& s) { return IsHyphenSegment(s, 31); }
bool IsSlotName(const std::string& s) { return IsHyphenSegment(s, 15); }

bool IsPrimitiveId(const std::string& s) {
    // ^[a-z][a-z0-9-]{0,15}\.[a-z][a-z0-9-]{0,15}$
    const size_t dot = s.find('.');
    if (dot == std::string::npos) return false;
    if (s.find('.', dot + 1) != std::string::npos) return false;
    return IsHyphenSegment(s.substr(0, dot), 15) && IsHyphenSegment(s.substr(dot + 1), 15);
}

bool IsCatalogVersion(const std::string& s) {
    // ^[A-Za-z0-9][A-Za-z0-9._-]{0,31}$
    if (s.empty() || s.size() > 32) return false;
    const char f = s[0];
    if (!(IsAsciiUpper(f) || IsAsciiLower(f) || IsDigit(f))) return false;
    for (size_t i = 1; i < s.size(); ++i) {
        const char c = s[i];
        if (!(IsAsciiUpper(c) || IsAsciiLower(c) || IsDigit(c) || c == '.' || c == '_' || c == '-')) return false;
    }
    return true;
}

bool IsLowerHexN(const std::string& s, size_t n) {
    if (s.size() != n) return false;
    for (const char c : s) {
        if (!IsHexLower(c)) return false;
    }
    return true;
}

// ===========================================================================
// Path formatting identical to the catalog module.
// ===========================================================================
bool IsSimpleKey(const std::string& k) {
    size_t n = k.size();
    if (n > 0 && k[n - 1] == '\n') --n;
    if (n == 0) return false;
    const char f = k[0];
    if (!(IsAsciiUpper(f) || IsAsciiLower(f) || f == '_')) return false;
    for (size_t i = 1; i < n; ++i) {
        const char c = k[i];
        if (!(IsAsciiUpper(c) || IsAsciiLower(c) || IsDigit(c) || c == '_')) return false;
    }
    return true;
}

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

std::string JoinPath(const std::string& parent, const std::string& key) {
    if (IsSimpleKey(key)) return parent + "." + key;
    return parent + "[" + AsciiKey(key) + "]";
}

std::string FieldPath(const std::string& parent, const char* key) { return JoinPath(parent, std::string(key)); }

std::string IndexPath(const std::string& parent, size_t index) { return parent + "[" + std::to_string(index) + "]"; }

// ===========================================================================
// Integer token parsing.
// ===========================================================================
enum class IntToken { Ok, NotInteger, OutOfRange };

// Accepts only JSON integer tokens (optional '-', digits, no fraction/exponent).
IntToken ParseInt64Token(const std::string& t, int64_t& out) {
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

// Non-negative unsigned 64-bit integer token. "-0" is numerically zero.
IntToken ParseUInt64Token(const std::string& t, uint64_t& out) {
    if (t.find_first_of(".eE") != std::string::npos) return IntToken::NotInteger;
    size_t pos = 0;
    bool negative = false;
    if (!t.empty() && t[0] == '-') {
        negative = true;
        pos = 1;
    }
    if (pos >= t.size()) return IntToken::NotInteger;
    uint64_t value = 0;
    bool nonzero = false;
    for (size_t i = pos; i < t.size(); ++i) {
        const char c = t[i];
        if (!IsDigit(c)) return IntToken::NotInteger;
        const unsigned digit = static_cast<unsigned>(c - '0');
        if (digit != 0) nonzero = true;
        if (value > (UINT64_MAX - digit) / 10u) return IntToken::OutOfRange;
        value = value * 10u + digit;
    }
    if (negative && nonzero) return IntToken::OutOfRange;
    out = value;
    return IntToken::Ok;
}

// ===========================================================================
// Exact milli parsing and step-grid quantization (model.to_milli/milli_out/
// quantize_value semantics, without floating point).
// ===========================================================================
enum class MilliResult { Ok, NotNumber, NotMilli, OutOfRange };

MilliResult ParseMilliToken(const std::string& t, int64_t& out) {
    size_t pos = 0;
    bool negative = false;
    if (pos < t.size() && t[pos] == '-') {
        negative = true;
        ++pos;
    }
    const size_t epos = t.find_first_of("eE", pos);
    const size_t mantEnd = (epos == std::string::npos) ? t.size() : epos;
    int64_t exponent = 0;
    if (epos != std::string::npos) {
        size_t ep = epos + 1;
        bool expNeg = false;
        if (ep < t.size() && (t[ep] == '+' || t[ep] == '-')) {
            expNeg = (t[ep] == '-');
            ++ep;
        }
        int64_t mag = 0;
        constexpr int64_t kExpCap = 1000000;
        for (; ep < t.size(); ++ep) {
            const char c = t[ep];
            if (!IsDigit(c)) return MilliResult::NotNumber;
            if (mag < kExpCap) mag = mag * 10 + (c - '0');
            if (mag > kExpCap) mag = kExpCap;
        }
        exponent = expNeg ? -mag : mag;
    }
    std::string digits;
    digits.reserve(mantEnd - pos);
    int64_t fracLen = 0;
    bool seenDot = false;
    for (size_t i = pos; i < mantEnd; ++i) {
        const char c = t[i];
        if (c == '.') {
            if (seenDot) return MilliResult::NotNumber;
            seenDot = true;
            continue;
        }
        if (!IsDigit(c)) return MilliResult::NotNumber;
        digits.push_back(c);
        if (seenDot) ++fracLen;
    }
    // value * 1000 = digits * 10^(exponent - fracLen + 3)
    int64_t k = exponent - fracLen + 3;
    size_t first = digits.find_first_not_of('0');
    if (first == std::string::npos) {
        out = 0;
        return MilliResult::Ok;
    }
    size_t last = digits.size();
    while (last > first + 1 && digits[last - 1] == '0') {
        --last;
        ++k;
    }
    if (k < 0) return MilliResult::NotMilli;
    const size_t sigLen = last - first;
    if (sigLen > 10) return MilliResult::OutOfRange;
    if (static_cast<uint64_t>(k) > 10u - sigLen) return MilliResult::OutOfRange;
    uint64_t mag = 0;
    for (size_t i = first; i < last; ++i) mag = mag * 10u + static_cast<uint64_t>(digits[i] - '0');
    for (int64_t i = 0; i < k; ++i) mag *= 10u;
    if (mag > 1000000000ull) return MilliResult::OutOfRange;
    out = negative ? -static_cast<int64_t>(mag) : static_cast<int64_t>(mag);
    return MilliResult::Ok;
}

int64_t QuantizeValue(int64_t m, int64_t minM, int64_t maxM, int64_t stepM) {
    // model.quantize_value: clamp, then half-up onto the integer step grid.
    if (m < minM) m = minM;
    if (m > maxM) m = maxM;
    const int64_t diff = m - minM;
    int64_t steps = diff / stepM; // diff >= 0, stepM > 0
    const int64_t rem = diff - steps * stepM;
    if (rem * 2 >= stepM) ++steps;
    int64_t q = minM + steps * stepM;
    if (q < minM) q = minM;
    if (q > maxM) q = maxM;
    return q;
}

bool KernelFromWire(const std::string& name, V2SnapshotKernel& out) {
    if (name == "icon") { out = V2SnapshotKernel::Icon; return true; }
    if (name == "slider") { out = V2SnapshotKernel::Slider; return true; }
    if (name == "text.detail") { out = V2SnapshotKernel::TextDetail; return true; }
    if (name == "button.icon") { out = V2SnapshotKernel::ButtonIcon; return true; }
    return false;
}

bool TileKindFromWire(const std::string& name, V2TileKind& out) {
    if (name == "action") { out = V2TileKind::Action; return true; }
    if (name == "toggle") { out = V2TileKind::Toggle; return true; }
    if (name == "toggle-split") { out = V2TileKind::ToggleSplit; return true; }
    return false;
}

// ===========================================================================
// Semantic validation against the closed proto2 snapshot grammar.
// ===========================================================================
class Validator {
public:
    explicit Validator(RawError& err) : err_(err) {}

    bool ValidateRoot(const JValue& root, V2Snapshot& snapOut) {
        if (root.kind != JValue::Object) return Fail("snapshot_invalid_type", "$", root.offset, "root must be an object");
        if (!Closed(root, "$", { "proto", "schemaVersion", "catalogVersion", "catalogHash", "hubInstanceId", "seq",
                                 "connected", "rows", "tiles" }))
            return false;

        const JValue* pv = Need(root, "$", "proto");
        if (!pv) return false;
        const JValue* sv = Need(root, "$", "schemaVersion");
        if (!sv) return false;
        const JValue* cv = Need(root, "$", "catalogVersion");
        if (!cv) return false;
        const JValue* chv = Need(root, "$", "catalogHash");
        if (!chv) return false;
        const JValue* hv = Need(root, "$", "hubInstanceId");
        if (!hv) return false;
        const JValue* seqv = Need(root, "$", "seq");
        if (!seqv) return false;
        const JValue* conv = Need(root, "$", "connected");
        if (!conv) return false;
        const JValue* rowsv = Need(root, "$", "rows");
        if (!rowsv) return false;
        const JValue* tilesv = Need(root, "$", "tiles");
        if (!tilesv) return false;

        const std::string pp = "$.proto";
        if (pv->kind != JValue::Number || pv->text.find_first_of(".eE") != std::string::npos)
            return Fail("snapshot_invalid_type", pp, pv->offset, "proto must be integer 2");
        int64_t proto = 0;
        const IntToken pr = ParseInt64Token(pv->text, proto);
        if (pr == IntToken::NotInteger) return Fail("snapshot_invalid_type", pp, pv->offset, "proto must be integer 2");
        if (pr == IntToken::OutOfRange || proto != static_cast<int64_t>(kV2SnapshotProto))
            return Fail("snapshot_unsupported_proto", pp, pv->offset, "unsupported proto version");

        const std::string sp = "$.schemaVersion";
        if (sv->kind != JValue::Number || sv->text.find_first_of(".eE") != std::string::npos)
            return Fail("snapshot_invalid_type", sp, sv->offset, "schemaVersion must be integer 2");
        int64_t schema = 0;
        const IntToken sr = ParseInt64Token(sv->text, schema);
        if (sr == IntToken::NotInteger) return Fail("snapshot_invalid_type", sp, sv->offset, "schemaVersion must be integer 2");
        if (sr == IntToken::OutOfRange || schema != static_cast<int64_t>(kV2SnapshotSchemaVersion))
            return Fail("snapshot_unsupported_schema", sp, sv->offset, "unsupported schemaVersion");

        const std::string cvp = "$.catalogVersion";
        if (cv->kind == JValue::Null)
            return Fail("snapshot_catalog_unavailable", cvp, cv->offset, "snapshot carries no catalog identity");
        if (cv->kind != JValue::String) return Fail("snapshot_invalid_type", cvp, cv->offset, "catalogVersion must be a string");
        if (!IsCatalogVersion(cv->text))
            return Fail("snapshot_invalid_catalog_version", cvp, cv->offset, "catalogVersion does not match the required pattern");

        const std::string chp = "$.catalogHash";
        if (chv->kind == JValue::Null)
            return Fail("snapshot_catalog_unavailable", chp, chv->offset, "snapshot carries no catalog identity");
        if (chv->kind != JValue::String) return Fail("snapshot_invalid_type", chp, chv->offset, "catalogHash must be a string");
        if (!IsLowerHexN(chv->text, 64))
            return Fail("snapshot_invalid_catalog_hash", chp, chv->offset, "catalogHash must be 64 lowercase hex characters");

        const std::string hp = "$.hubInstanceId";
        if (hv->kind != JValue::String) return Fail("snapshot_invalid_type", hp, hv->offset, "hubInstanceId must be a string");
        if (!IsLowerHexN(hv->text, 32))
            return Fail("snapshot_invalid_hub_instance", hp, hv->offset, "hubInstanceId must be 32 lowercase hex characters");

        const std::string seqp = "$.seq";
        if (seqv->kind != JValue::Number) return Fail("snapshot_invalid_type", seqp, seqv->offset, "seq must be an unsigned integer");
        uint64_t seq = 0;
        const IntToken qr = ParseUInt64Token(seqv->text, seq);
        if (qr == IntToken::NotInteger)
            return Fail("snapshot_invalid_type", seqp, seqv->offset, "seq must be an unsigned integer (no fraction or exponent)");
        if (qr == IntToken::OutOfRange) return Fail("snapshot_invalid_seq", seqp, seqv->offset, "seq is outside the uint64 range");

        const std::string conp = "$.connected";
        if (conv->kind != JValue::Bool) return Fail("snapshot_invalid_type", conp, conv->offset, "connected must be boolean");
        if (!conv->b)
            return Fail("snapshot_not_connected", conp, conv->offset, "connected must be true; proto2 never emits disconnected snapshots");

        const std::string rp = "$.rows";
        if (rowsv->kind != JValue::Array) return Fail("snapshot_invalid_type", rp, rowsv->offset, "rows must be an array");
        if (rowsv->arr.size() > static_cast<size_t>(kV2SnapshotMaxRowsTotal))
            return Fail("snapshot_row_limit", rp, rowsv->offset, "at most 64 rows in total");
        const std::string tp = "$.tiles";
        if (tilesv->kind != JValue::Array) return Fail("snapshot_invalid_type", tp, tilesv->offset, "tiles must be an array");
        if (tilesv->arr.size() > static_cast<size_t>(kV2SnapshotMaxTilesTotal))
            return Fail("snapshot_tile_limit", tp, tilesv->offset, "at most 16 tiles in total");

        V2Snapshot snap;
        snap.proto = kV2SnapshotProto;
        snap.schemaVersion = kV2SnapshotSchemaVersion;
        snap.catalogVersion = cv->text;
        snap.catalogHash = chv->text;
        snap.hubInstanceId = hv->text;
        snap.seq = seq;
        snap.connected = true;
        snap.rows.reserve(rowsv->arr.size());
        for (size_t i = 0; i < rowsv->arr.size(); ++i) {
            V2SnapshotRow row;
            if (!ValidateRow(rowsv->arr[i], IndexPath(rp, i), row)) return false;
            snap.rows.push_back(std::move(row));
        }
        snap.tiles.reserve(tilesv->arr.size());
        for (size_t i = 0; i < tilesv->arr.size(); ++i) {
            V2SnapshotTile tile;
            if (!ValidateTile(tilesv->arr[i], IndexPath(tp, i), tile)) return false;
            snap.tiles.push_back(std::move(tile));
        }
        snapOut = std::move(snap);
        return true;
    }

private:
    struct ProviderInfo {
        std::string title;
        int order = 0;
        bool online = false;
        int64_t layoutRev = 0;
        int64_t leaseEpoch = 0;
        int rowCount = 0;
        int tileCount = 0;
    };

    RawError& err_;
    std::unordered_map<std::string, ProviderInfo> providers_;
    int primitiveTotal_ = 0;
    int sliderSlots_ = 0;
    int discreteSlots_ = 0;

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
            if (!known) return Fail("snapshot_unknown_field", JoinPath(path, kv.first), kv.second.offset, "unknown field is not allowed");
        }
        return true;
    }

    const JValue* Need(const JValue& obj, const std::string& parentPath, const char* key) {
        const JValue* v = obj.Find(key);
        if (!v) {
            Fail("snapshot_missing_field", FieldPath(parentPath, key), obj.offset, "required field is missing");
            return nullptr;
        }
        return v;
    }

    bool CheckText(const JValue& v, const std::string& path, const char* code, size_t minCp, size_t maxCp,
                   size_t maxBytes, const char* detail) {
        if (v.kind != JValue::String) return Fail("snapshot_invalid_type", path, v.offset, "string required");
        if (!TextAllowed(v.text, minCp, maxCp, maxBytes)) return Fail(code, path, v.offset, detail);
        return true;
    }

    bool TitleField(const JValue& v, const std::string& path, std::string& out) {
        if (!CheckText(v, path, "snapshot_invalid_title", 1, 32, 128,
                       "title must be 1..32 characters, at most 128 UTF-8 bytes, without control or bidi characters"))
            return false;
        out = v.text;
        return true;
    }

    bool GlyphField(const JValue& v, const std::string& path, std::string& out) {
        if (v.kind != JValue::String) return Fail("snapshot_invalid_type", path, v.offset, "glyph must be a string");
        if (!GlyphAllowed(v.text))
            return Fail("snapshot_invalid_glyph", path, v.offset,
                        "glyph must be exactly one code point, no control or bidi characters, at most 8 bytes");
        out = v.text;
        return true;
    }

    bool ProviderField(const JValue& v, const std::string& path, std::string& out) {
        if (v.kind != JValue::String) return Fail("snapshot_invalid_type", path, v.offset, "provider must be a string");
        if (!IsProviderId(v.text))
            return Fail("snapshot_invalid_provider_id", path, v.offset, "provider id must match ^[a-z0-9][a-z0-9._-]{1,47}$");
        out = v.text;
        return true;
    }

    bool IntInRange(const JValue& v, const std::string& path, int64_t lo, int64_t hi, const char* rangeCode,
                    const char* rangeDetail, int64_t& out) {
        if (v.kind != JValue::Number) return Fail("snapshot_invalid_type", path, v.offset, "integer required");
        const IntToken r = ParseInt64Token(v.text, out);
        if (r == IntToken::NotInteger)
            return Fail("snapshot_invalid_type", path, v.offset, "integer required (no fraction or exponent)");
        if (r == IntToken::OutOfRange || out < lo || out > hi) return Fail(rangeCode, path, v.offset, rangeDetail);
        return true;
    }

    bool RevisionField(const JValue& v, const std::string& path, int64_t& out) {
        if (v.kind != JValue::Number) return Fail("snapshot_invalid_type", path, v.offset, "integer required");
        const IntToken r = ParseInt64Token(v.text, out);
        if (r == IntToken::NotInteger)
            return Fail("snapshot_invalid_type", path, v.offset, "integer required (no fraction or exponent)");
        if (r == IntToken::OutOfRange || out < 1)
            return Fail("snapshot_invalid_revision", path, v.offset, "revision must be a positive integer");
        return true;
    }

    bool RequireMilli(const JValue& v, const std::string& path, int64_t& out) {
        if (v.kind != JValue::Number) return Fail("snapshot_invalid_type", path, v.offset, "number required");
        const MilliResult r = ParseMilliToken(v.text, out);
        if (r == MilliResult::NotNumber) return Fail("snapshot_invalid_type", path, v.offset, "number required");
        if (r == MilliResult::NotMilli)
            return Fail("snapshot_invalid_number", path, v.offset, "number must be an exact multiple of 0.001");
        if (r == MilliResult::OutOfRange)
            return Fail("snapshot_number_out_of_range", path, v.offset, "absolute value exceeds 1000000");
        return true;
    }

    // ---- provider consistency ------------------------------------------------
    ProviderInfo* TouchProvider(const std::string& providerId, const std::string& title, int order, bool online,
                                int64_t layoutRev, int64_t leaseEpoch, const std::string& providerPath, size_t providerOff,
                                const std::string& titlePath, size_t titleOff, const std::string& orderPath, size_t orderOff,
                                const std::string& onlinePath, size_t onlineOff, const std::string& lrPath, size_t lrOff,
                                const std::string& lePath, size_t leOff) {
        auto it = providers_.find(providerId);
        if (it == providers_.end()) {
            if (providers_.size() >= static_cast<size_t>(kV2SnapshotMaxProviders)) {
                Fail("snapshot_provider_limit", providerPath, providerOff, "at most 32 providers");
                return nullptr;
            }
            ProviderInfo fresh;
            fresh.title = title;
            fresh.order = order;
            fresh.online = online;
            fresh.layoutRev = layoutRev;
            fresh.leaseEpoch = leaseEpoch;
            it = providers_.emplace(providerId, std::move(fresh)).first;
            return &it->second;
        }
        ProviderInfo& info = it->second;
        if (info.title != title) {
            Fail("snapshot_provider_mismatch", titlePath, titleOff, "provider title differs between rows or tiles of the same provider");
            return nullptr;
        }
        if (info.order != order) {
            Fail("snapshot_provider_mismatch", orderPath, orderOff, "provider order differs between rows or tiles of the same provider");
            return nullptr;
        }
        if (info.online != online) {
            Fail("snapshot_provider_mismatch", onlinePath, onlineOff, "provider online differs between rows or tiles of the same provider");
            return nullptr;
        }
        if (info.layoutRev != layoutRev) {
            Fail("snapshot_provider_mismatch", lrPath, lrOff, "layoutRev differs between rows or tiles of the same provider");
            return nullptr;
        }
        if (info.leaseEpoch != leaseEpoch) {
            Fail("snapshot_provider_mismatch", lePath, leOff, "leaseEpoch differs between rows or tiles of the same provider");
            return nullptr;
        }
        return &info;
    }

    // ---- rows ----------------------------------------------------------------
    bool ValidateRow(const JValue& obj, const std::string& p, V2SnapshotRow& out) {
        if (obj.kind != JValue::Object) return Fail("snapshot_invalid_type", p, obj.offset, "row must be an object");
        if (!Closed(obj, p, { "provider", "title", "order", "online", "id", "template", "items", "layoutRev", "leaseEpoch" }))
            return false;
        const JValue* pv = Need(obj, p, "provider");
        if (!pv) return false;
        const JValue* tv = Need(obj, p, "title");
        if (!tv) return false;
        const JValue* ov = Need(obj, p, "order");
        if (!ov) return false;
        const JValue* onv = Need(obj, p, "online");
        if (!onv) return false;
        const JValue* iv = Need(obj, p, "id");
        if (!iv) return false;
        const JValue* tplv = Need(obj, p, "template");
        if (!tplv) return false;
        const JValue* itemsv = Need(obj, p, "items");
        if (!itemsv) return false;
        const JValue* lrv = Need(obj, p, "layoutRev");
        if (!lrv) return false;
        const JValue* lev = Need(obj, p, "leaseEpoch");
        if (!lev) return false;

        V2SnapshotRow row;
        if (!ProviderField(*pv, FieldPath(p, "provider"), row.provider)) return false;
        if (!TitleField(*tv, FieldPath(p, "title"), row.title)) return false;
        int64_t orderValue = 0;
        if (!IntInRange(*ov, FieldPath(p, "order"), -1000, 1000, "snapshot_invalid_order",
                        "order must be an integer in -1000..1000", orderValue))
            return false;
        row.order = static_cast<int>(orderValue);
        if (onv->kind != JValue::Bool) return Fail("snapshot_invalid_type", FieldPath(p, "online"), onv->offset, "online must be boolean");
        row.online = onv->b;
        const std::string idp = FieldPath(p, "id");
        if (iv->kind != JValue::String) return Fail("snapshot_invalid_type", idp, iv->offset, "row id must be a string");
        if (!IsRowOrTileId(iv->text))
            return Fail("snapshot_invalid_row_id", idp, iv->offset, "row id must match ^[a-z0-9][a-z0-9._-]{0,47}$");
        row.id = iv->text;
        const std::string tplp = FieldPath(p, "template");
        if (tplv->kind != JValue::String) return Fail("snapshot_invalid_type", tplp, tplv->offset, "template must be a string");
        if (!IsTemplateId(tplv->text))
            return Fail("snapshot_invalid_template", tplp, tplv->offset, "template id must match ^[a-z][a-z0-9-]{0,31}$");
        row.templateId = tplv->text;
        if (!RevisionField(*lrv, FieldPath(p, "layoutRev"), row.layoutRev)) return false;
        if (!RevisionField(*lev, FieldPath(p, "leaseEpoch"), row.leaseEpoch)) return false;

        ProviderInfo* info = TouchProvider(
            row.provider, row.title, row.order, row.online, row.layoutRev, row.leaseEpoch, FieldPath(p, "provider"), pv->offset,
            FieldPath(p, "title"), tv->offset, FieldPath(p, "order"), ov->offset, FieldPath(p, "online"), onv->offset,
            FieldPath(p, "layoutRev"), lrv->offset, FieldPath(p, "leaseEpoch"), lev->offset);
        if (!info) return false;
        // Duplicate composite key (provider, row id).
        const std::string rowKey = row.provider + "\x1f" + row.id;
        if (!seenRowKeys_.insert(rowKey).second)
            return Fail("snapshot_duplicate_row", idp, iv->offset, "duplicate row id for this provider");
        if (info->rowCount >= kV2SnapshotMaxRowsPerProvider)
            return Fail("snapshot_row_limit", FieldPath(p, "provider"), pv->offset, "at most 16 rows per provider");
        ++info->rowCount;

        const std::string ip = FieldPath(p, "items");
        if (itemsv->kind != JValue::Array) return Fail("snapshot_invalid_type", ip, itemsv->offset, "items must be an array");
        if (itemsv->arr.empty() || itemsv->arr.size() > static_cast<size_t>(kV2SnapshotMaxItemsPerRow))
            return Fail("snapshot_item_limit", ip, itemsv->offset, "a row must contain 1..4 items");
        std::unordered_set<std::string> slots;
        slots.reserve(itemsv->arr.size());
        row.items.reserve(itemsv->arr.size());
        for (size_t j = 0; j < itemsv->arr.size(); ++j) {
            V2SnapshotItem item;
            if (!ValidateItem(itemsv->arr[j], IndexPath(ip, j), slots, item)) return false;
            row.items.push_back(std::move(item));
        }
        out = std::move(row);
        return true;
    }

    // ---- items ---------------------------------------------------------------
    bool ValidateItem(const JValue& obj, const std::string& p, std::unordered_set<std::string>& slots, V2SnapshotItem& out) {
        if (obj.kind != JValue::Object) return Fail("snapshot_invalid_type", p, obj.offset, "item must be an object");
        const JValue* kv = Need(obj, p, "kernel");
        if (!kv) return false;
        const std::string kp = FieldPath(p, "kernel");
        if (kv->kind != JValue::String) return Fail("snapshot_invalid_type", kp, kv->offset, "kernel must be a string");
        V2SnapshotKernel kernel = V2SnapshotKernel::Icon;
        if (!KernelFromWire(kv->text, kernel))
            return Fail("snapshot_unknown_kernel", kp, kv->offset, "kernel must be icon, slider, text.detail or button.icon");

        for (const auto& member : obj.obj) {
            const std::string& key = member.first;
            for (const char* common : { "slot", "primitive", "kernel", "props" }) {
                if (key == common) goto allowed_member;
            }
            if (key == "length") {
                if (kernel != V2SnapshotKernel::Slider)
                    return Fail("snapshot_length_not_supported", JoinPath(p, key), member.second.offset,
                                "length is only allowed on slider-kernel items");
                goto allowed_member;
            }
            if (key == "state") {
                if (kernel == V2SnapshotKernel::Icon)
                    return Fail("snapshot_unknown_field", JoinPath(p, key), member.second.offset, "state is not allowed on icon items");
                goto allowed_member;
            }
            return Fail("snapshot_unknown_field", JoinPath(p, key), member.second.offset, "unknown field is not allowed");
        allowed_member:;
        }

        const JValue* slotv = Need(obj, p, "slot");
        if (!slotv) return false;
        const JValue* primv = Need(obj, p, "primitive");
        if (!primv) return false;
        const std::string sp = FieldPath(p, "slot");
        if (slotv->kind != JValue::String) return Fail("snapshot_invalid_type", sp, slotv->offset, "slot must be a string");
        if (!IsSlotName(slotv->text))
            return Fail("snapshot_invalid_slot", sp, slotv->offset, "slot must match ^[a-z][a-z0-9-]{0,15}$");
        if (!slots.insert(slotv->text).second)
            return Fail("snapshot_duplicate_slot", sp, slotv->offset, "slot appears more than once in this row");
        const std::string prp = FieldPath(p, "primitive");
        if (primv->kind != JValue::String) return Fail("snapshot_invalid_type", prp, primv->offset, "primitive must be a string");
        if (!IsPrimitiveId(primv->text))
            return Fail("snapshot_invalid_primitive", prp, primv->offset,
                        "primitive id must match ^[a-z][a-z0-9-]{0,15}\\.[a-z][a-z0-9-]{0,15}$");

        V2SnapshotItem item;
        item.slot = slotv->text;
        item.primitive = primv->text;
        item.kernel = kernel;
        const std::string propsPath = FieldPath(p, "props");
        if (kernel == V2SnapshotKernel::Slider) {
            const JValue* lenv = Need(obj, p, "length");
            if (!lenv) return false;
            if (!ValidateSliderLength(*lenv, FieldPath(p, "length"), item.slider.length)) return false;
            const JValue* propsv = Need(obj, p, "props");
            if (!propsv) return false;
            if (!ValidateSliderProps(*propsv, propsPath, item.slider.props)) return false;
            const JValue* statev = Need(obj, p, "state");
            if (!statev) return false;
            if (!ValidateSliderState(*statev, FieldPath(p, "state"), item.slider.props, item.slider.state)) return false;
        } else if (kernel == V2SnapshotKernel::TextDetail) {
            const JValue* propsv = Need(obj, p, "props");
            if (!propsv) return false;
            if (!ValidateTextProps(*propsv, propsPath, item.text.propsText)) return false;
            const JValue* statev = Need(obj, p, "state");
            if (!statev) return false;
            if (!ValidateTextState(*statev, FieldPath(p, "state"), item.text.stateText)) return false;
        } else if (kernel == V2SnapshotKernel::ButtonIcon) {
            const JValue* propsv = Need(obj, p, "props");
            if (!propsv) return false;
            if (!ValidateButtonProps(*propsv, propsPath, item.button)) return false;
            const JValue* statev = Need(obj, p, "state");
            if (!statev) return false;
            if (!ValidateButtonState(*statev, FieldPath(p, "state"), item.button.enabled)) return false;
        } else {
            const JValue* propsv = Need(obj, p, "props");
            if (!propsv) return false;
            if (!ValidateIconProps(*propsv, propsPath, item.icon)) return false;
        }

        // Quotas. Specific lane limits are classified before the generic total.
        ++primitiveTotal_;
        if (kernel == V2SnapshotKernel::Slider) ++sliderSlots_;
        if (kernel == V2SnapshotKernel::ButtonIcon) ++discreteSlots_;
        if (sliderSlots_ > kV2SnapshotMaxSliderSlotsTotal)
            return Fail("snapshot_slider_slot_limit", kp, kv->offset, "at most 128 slider slots in total");
        if (discreteSlots_ > kV2SnapshotMaxDiscreteSlotsTotal)
            return Fail("snapshot_discrete_slot_limit", kp, kv->offset, "at most 128 discrete slots in total");
        if (primitiveTotal_ > kV2SnapshotMaxPrimitivesTotal)
            return Fail("snapshot_primitive_limit", kp, kv->offset, "at most 128 primitives in total");
        out = std::move(item);
        return true;
    }

    bool ValidateSliderLength(const JValue& v, const std::string& path, V2SliderLength& out) {
        if (v.kind == JValue::String) {
            if (v.text == "fill") {
                out.fill = true;
                out.dip = 0;
                return true;
            }
            return Fail("snapshot_invalid_length", path, v.offset, "length must be \"fill\" or an integer DIP in 96..480");
        }
        if (v.kind == JValue::Number) {
            int64_t dip = 0;
            const IntToken r = ParseInt64Token(v.text, dip);
            if (r == IntToken::Ok && dip >= kV2SnapshotSliderMinDip && dip <= kV2SnapshotSliderMaxDip) {
                out.fill = false;
                out.dip = static_cast<int>(dip);
                return true;
            }
        }
        return Fail("snapshot_invalid_length", path, v.offset, "length must be \"fill\" or an integer DIP in 96..480");
    }

    bool RequireObject(const JValue& v, const std::string& path, const char* detail) {
        if (v.kind != JValue::Object) return Fail("snapshot_invalid_type", path, v.offset, detail);
        return true;
    }

    bool ValidateIconProps(const JValue& props, const std::string& pp, V2IconItem& out) {
        if (!RequireObject(props, pp, "props must be an object")) return false;
        if (!Closed(props, pp, { "glyph" })) return false;
        const JValue* gv = Need(props, pp, "glyph");
        if (!gv) return false;
        return GlyphField(*gv, FieldPath(pp, "glyph"), out.glyph);
    }

    bool ValidateSliderProps(const JValue& props, const std::string& pp, V2SliderProps& out) {
        if (!RequireObject(props, pp, "props must be an object")) return false;
        if (!Closed(props, pp, { "label", "min", "max", "step", "value", "unit" })) return false;
        const JValue* labelv = Need(props, pp, "label");
        if (!labelv) return false;
        const JValue* minv = Need(props, pp, "min");
        if (!minv) return false;
        const JValue* maxv = Need(props, pp, "max");
        if (!maxv) return false;
        const JValue* stepv = Need(props, pp, "step");
        if (!stepv) return false;
        const JValue* valuev = Need(props, pp, "value");
        if (!valuev) return false;
        const JValue* unitv = Need(props, pp, "unit");
        if (!unitv) return false;

        const std::string lp = FieldPath(pp, "label");
        const std::string up = FieldPath(pp, "unit");
        if (!CheckText(*labelv, lp, "snapshot_invalid_label", 1, 32, 128,
                       "slider label must be 1..32 characters, at most 128 UTF-8 bytes, without control or bidi characters"))
            return false;
        if (!CheckText(*unitv, up, "snapshot_invalid_unit", 0, 8, 24,
                       "unit must be 0..8 characters, at most 24 UTF-8 bytes, without control or bidi characters"))
            return false;
        V2SliderProps p;
        p.label = labelv->text;
        p.unit = unitv->text;
        const std::string minp = FieldPath(pp, "min");
        const std::string maxp = FieldPath(pp, "max");
        const std::string stepp = FieldPath(pp, "step");
        const std::string valp = FieldPath(pp, "value");
        if (!RequireMilli(*minv, minp, p.minMilli)) return false;
        if (!RequireMilli(*maxv, maxp, p.maxMilli)) return false;
        if (!RequireMilli(*stepv, stepp, p.stepMilli)) return false;
        if (!RequireMilli(*valuev, valp, p.valueMilli)) return false;
        if (p.maxMilli <= p.minMilli) return Fail("snapshot_invalid_range", maxp, maxv->offset, "max must exceed min");
        const int64_t span = p.maxMilli - p.minMilli;
        if (p.stepMilli <= 0 || p.stepMilli > span) return Fail("snapshot_invalid_step", stepp, stepv->offset, "step must be positive and at most max-min");
        if (span % p.stepMilli != 0)
            return Fail("snapshot_range_not_step_aligned", stepp, stepv->offset, "max-min must be a multiple of step");
        if (QuantizeValue(p.valueMilli, p.minMilli, p.maxMilli, p.stepMilli) != p.valueMilli)
            return Fail("snapshot_value_not_quantized", valp, valuev->offset, "slider value must lie on the step grid within [min, max]");
        out = std::move(p);
        return true;
    }

    bool ValidateSliderState(const JValue& state, const std::string& sp, const V2SliderProps& props, V2SliderState& out) {
        if (!RequireObject(state, sp, "state must be an object")) return false;
        if (!Closed(state, sp, { "value", "enabled" })) return false;
        const JValue* valuev = Need(state, sp, "value");
        if (!valuev) return false;
        const JValue* enabledv = Need(state, sp, "enabled");
        if (!enabledv) return false;
        V2SliderState s;
        const std::string valp = FieldPath(sp, "value");
        if (!RequireMilli(*valuev, valp, s.valueMilli)) return false;
        if (enabledv->kind != JValue::Bool) return Fail("snapshot_invalid_type", FieldPath(sp, "enabled"), enabledv->offset, "enabled must be boolean");
        s.enabled = enabledv->b;
        if (QuantizeValue(s.valueMilli, props.minMilli, props.maxMilli, props.stepMilli) != s.valueMilli)
            return Fail("snapshot_value_not_quantized", valp, valuev->offset, "slider state value must lie on the step grid within [min, max]");
        out = s;
        return true;
    }

    bool ValidateTextProps(const JValue& props, const std::string& pp, std::string& out) {
        if (!RequireObject(props, pp, "props must be an object")) return false;
        if (!Closed(props, pp, { "text" })) return false;
        const JValue* tv = Need(props, pp, "text");
        if (!tv) return false;
        if (!CheckText(*tv, FieldPath(pp, "text"), "snapshot_invalid_text", 0, 64, 256,
                       "text must be at most 64 characters and 256 UTF-8 bytes, without control or bidi characters"))
            return false;
        out = tv->text;
        return true;
    }

    bool ValidateTextState(const JValue& state, const std::string& sp, std::string& out) {
        if (!RequireObject(state, sp, "state must be an object")) return false;
        if (!Closed(state, sp, { "text" })) return false;
        const JValue* tv = Need(state, sp, "text");
        if (!tv) return false;
        if (!CheckText(*tv, FieldPath(sp, "text"), "snapshot_invalid_text", 0, 64, 256,
                       "text must be at most 64 characters and 256 UTF-8 bytes, without control or bidi characters"))
            return false;
        out = tv->text;
        return true;
    }

    bool ValidateButtonProps(const JValue& props, const std::string& pp, V2ButtonItem& out) {
        if (!RequireObject(props, pp, "props must be an object")) return false;
        if (!Closed(props, pp, { "glyph", "label" })) return false;
        const JValue* gv = Need(props, pp, "glyph");
        if (!gv) return false;
        const JValue* lv = Need(props, pp, "label");
        if (!lv) return false;
        V2ButtonItem b;
        if (!GlyphField(*gv, FieldPath(pp, "glyph"), b.glyph)) return false;
        if (!CheckText(*lv, FieldPath(pp, "label"), "snapshot_invalid_label", 0, 32, 128,
                       "button label must be at most 32 characters and 128 UTF-8 bytes, without control or bidi characters"))
            return false;
        b.label = lv->text;
        out.glyph = std::move(b.glyph);
        out.label = std::move(b.label);
        return true;
    }

    bool ValidateButtonState(const JValue& state, const std::string& sp, bool& out) {
        if (!RequireObject(state, sp, "state must be an object")) return false;
        if (!Closed(state, sp, { "enabled" })) return false;
        const JValue* ev = Need(state, sp, "enabled");
        if (!ev) return false;
        if (ev->kind != JValue::Bool) return Fail("snapshot_invalid_type", FieldPath(sp, "enabled"), ev->offset, "enabled must be boolean");
        out = ev->b;
        return true;
    }

    // ---- tiles ---------------------------------------------------------------
    bool ValidateTile(const JValue& obj, const std::string& p, V2SnapshotTile& out) {
        if (obj.kind != JValue::Object) return Fail("snapshot_invalid_type", p, obj.offset, "tile must be an object");
        if (!Closed(obj, p, { "provider", "providerTitle", "title", "order", "online", "id", "kind", "glyph", "active",
                              "layoutRev", "leaseEpoch" }))
            return false;
        const JValue* pv = Need(obj, p, "provider");
        if (!pv) return false;
        const JValue* ptv = Need(obj, p, "providerTitle");
        if (!ptv) return false;
        const JValue* tv = Need(obj, p, "title");
        if (!tv) return false;
        const JValue* ov = Need(obj, p, "order");
        if (!ov) return false;
        const JValue* onv = Need(obj, p, "online");
        if (!onv) return false;
        const JValue* iv = Need(obj, p, "id");
        if (!iv) return false;
        const JValue* kv = Need(obj, p, "kind");
        if (!kv) return false;
        const JValue* gv = Need(obj, p, "glyph");
        if (!gv) return false;
        const JValue* lrv = Need(obj, p, "layoutRev");
        if (!lrv) return false;
        const JValue* lev = Need(obj, p, "leaseEpoch");
        if (!lev) return false;

        V2SnapshotTile tile;
        if (!ProviderField(*pv, FieldPath(p, "provider"), tile.provider)) return false;
        if (!TitleField(*ptv, FieldPath(p, "providerTitle"), tile.providerTitle)) return false;
        if (!TitleField(*tv, FieldPath(p, "title"), tile.title)) return false;
        int64_t orderValue = 0;
        if (!IntInRange(*ov, FieldPath(p, "order"), -1000, 1000, "snapshot_invalid_order",
                        "order must be an integer in -1000..1000", orderValue))
            return false;
        tile.order = static_cast<int>(orderValue);
        if (onv->kind != JValue::Bool) return Fail("snapshot_invalid_type", FieldPath(p, "online"), onv->offset, "online must be boolean");
        tile.online = onv->b;
        const std::string idp = FieldPath(p, "id");
        if (iv->kind != JValue::String) return Fail("snapshot_invalid_type", idp, iv->offset, "tile id must be a string");
        if (!IsRowOrTileId(iv->text))
            return Fail("snapshot_invalid_tile_id", idp, iv->offset, "tile id must match ^[a-z0-9][a-z0-9._-]{0,47}$");
        tile.id = iv->text;
        const std::string kp = FieldPath(p, "kind");
        if (kv->kind != JValue::String) return Fail("snapshot_invalid_type", kp, kv->offset, "kind must be a string");
        if (!TileKindFromWire(kv->text, tile.kind))
            return Fail("snapshot_unsupported_tile_kind", kp, kv->offset, "tile kind must be action, toggle or toggle-split");
        if (!GlyphField(*gv, FieldPath(p, "glyph"), tile.glyph)) return false;

        const JValue* activev = obj.Find("active");
        if (tile.kind == V2TileKind::Action) {
            if (activev != nullptr)
                return Fail("snapshot_invalid_active", FieldPath(p, "active"), activev->offset, "action tiles must not carry active");
            tile.hasActive = false;
        } else {
            if (activev == nullptr)
                return Fail("snapshot_missing_field", FieldPath(p, "active"), obj.offset, "toggle tiles require active");
            if (activev->kind != JValue::Bool)
                return Fail("snapshot_invalid_type", FieldPath(p, "active"), activev->offset, "active must be boolean");
            tile.active = activev->b;
            tile.hasActive = true;
        }
        if (!RevisionField(*lrv, FieldPath(p, "layoutRev"), tile.layoutRev)) return false;
        if (!RevisionField(*lev, FieldPath(p, "leaseEpoch"), tile.leaseEpoch)) return false;

        ProviderInfo* info = TouchProvider(
            tile.provider, tile.providerTitle, tile.order, tile.online, tile.layoutRev, tile.leaseEpoch,
            FieldPath(p, "provider"), pv->offset, FieldPath(p, "providerTitle"), ptv->offset, FieldPath(p, "order"), ov->offset,
            FieldPath(p, "online"), onv->offset, FieldPath(p, "layoutRev"), lrv->offset, FieldPath(p, "leaseEpoch"), lev->offset);
        if (!info) return false;
        const std::string tileKey = tile.provider + "\x1f" + tile.id;
        if (!seenTileKeys_.insert(tileKey).second)
            return Fail("snapshot_duplicate_tile", idp, iv->offset, "duplicate tile id for this provider");
        if (info->tileCount >= kV2SnapshotMaxTilesPerProvider)
            return Fail("snapshot_tile_limit", FieldPath(p, "provider"), pv->offset, "at most 4 tiles per provider");
        ++info->tileCount;

        const int slots = (tile.kind == V2TileKind::ToggleSplit) ? 2 : 1;
        discreteSlots_ += slots;
        if (discreteSlots_ > kV2SnapshotMaxDiscreteSlotsTotal)
            return Fail("snapshot_discrete_slot_limit", kp, kv->offset, "at most 128 discrete slots in total");
        out = std::move(tile);
        return true;
    }

    std::unordered_set<std::string> seenRowKeys_;
    std::unordered_set<std::string> seenTileKeys_;
};

void AssignError(const RawError& re, const std::string& bytes, V2SnapshotError& err) {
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

bool ParseCore(const std::string& bytes, V2Snapshot& out, V2SnapshotError& err) {
    RawError re;
    const auto fail = [&]() {
        AssignError(re, bytes, err);
        return false;
    };
    if (bytes.empty()) {
        re.Set("snapshot_invalid_json", "$", 0, "empty document");
        return fail();
    }
    if (bytes.size() >= 3 && static_cast<unsigned char>(bytes[0]) == 0xEF &&
        static_cast<unsigned char>(bytes[1]) == 0xBB && static_cast<unsigned char>(bytes[2]) == 0xBF) {
        re.Set("snapshot_bom", "$", 0, "UTF-8 BOM is not allowed");
        return fail();
    }
    const size_t badUtf8 = FirstInvalidUtf8(bytes);
    if (badUtf8 != std::string::npos) {
        re.Set("snapshot_invalid_utf8", "$", badUtf8, "invalid UTF-8 byte sequence");
        return fail();
    }
    JValue root;
    JsonParser parser(bytes, re);
    if (!parser.Parse(root)) return fail();
    V2Snapshot snap;
    Validator validator(re);
    if (!validator.ValidateRoot(root, snap)) return fail();
    out = std::move(snap);
    return true;
}

bool FailModel(V2SnapshotError& e, const char* code, std::string path, const char* detail) {
    e = V2SnapshotError{};
    e.code = code;
    e.path = std::move(path);
    e.detail = detail;
    return false;
}

bool ValidateIdentityCore(const V2Snapshot& snapshot, const V2SnapshotIdentity& expected, V2SnapshotError& e) {
    if (snapshot.proto != expected.proto)
        return FailModel(e, "snapshot_identity_proto_mismatch", "$.proto", "snapshot proto does not match the expected local proto");
    if (snapshot.schemaVersion != expected.schemaVersion)
        return FailModel(e, "snapshot_identity_schema_mismatch", "$.schemaVersion",
                         "snapshot schemaVersion does not match the expected local schemaVersion");
    if (snapshot.catalogVersion != expected.catalogVersion)
        return FailModel(e, "snapshot_identity_catalog_version_mismatch", "$.catalogVersion",
                         "snapshot catalogVersion does not match the expected local catalogVersion");
    if (snapshot.catalogHash != expected.catalogHash)
        return FailModel(e, "snapshot_identity_catalog_hash_mismatch", "$.catalogHash",
                         "snapshot catalogHash does not match the expected local catalogHash");
    if (!expected.hubInstanceId.empty() && snapshot.hubInstanceId != expected.hubInstanceId)
        return FailModel(e, "snapshot_identity_hub_instance_mismatch", "$.hubInstanceId",
                         "snapshot hubInstanceId does not match the expected hub instance");
    e = V2SnapshotError{};
    return true;
}

bool MapCatalogKernel(CatalogKernel k, V2SnapshotKernel& out) {
    switch (k) {
        case CatalogKernel::Icon: out = V2SnapshotKernel::Icon; return true;
        case CatalogKernel::Slider: out = V2SnapshotKernel::Slider; return true;
        case CatalogKernel::TextDetail: out = V2SnapshotKernel::TextDetail; return true;
        case CatalogKernel::ButtonIcon: out = V2SnapshotKernel::ButtonIcon; return true;
    }
    return false;
}

bool ValidateCatalogCore(const V2Snapshot& snapshot, const CatalogSnapshot& catalog, V2SnapshotError& e) {
    e = V2SnapshotError{};
    for (size_t i = 0; i < snapshot.rows.size(); ++i) {
        const V2SnapshotRow& row = snapshot.rows[i];
        const std::string rowPath = IndexPath("$.rows", i);
        if (catalog.FindTemplate(row.templateId) == nullptr) {
            e.code = "snapshot_unknown_template";
            e.path = FieldPath(rowPath, "template");
            e.detail = "template is not declared by the local catalog";
            return false;
        }
        const std::string itemsPath = FieldPath(rowPath, "items");
        for (size_t j = 0; j < row.items.size(); ++j) {
            const V2SnapshotItem& item = row.items[j];
            const std::string itemPath = IndexPath(itemsPath, j);
            const CatalogPrimitive* prim = catalog.FindPrimitive(item.primitive);
            if (prim == nullptr) {
                e.code = "snapshot_unknown_primitive";
                e.path = FieldPath(itemPath, "primitive");
                e.detail = "primitive is not declared by the local catalog";
                return false;
            }
            V2SnapshotKernel mapped = V2SnapshotKernel::Icon;
            if (!MapCatalogKernel(prim->kernel, mapped) || mapped != item.kernel) {
                e.code = "snapshot_kernel_mismatch";
                e.path = FieldPath(itemPath, "kernel");
                e.detail = "kernel does not match the local catalog's kernel for this primitive";
                return false;
            }
            if (item.kernel == V2SnapshotKernel::Slider && !item.slider.length.fill) {
                const CatalogSliderLength& cfg = prim->length;
                if (!cfg.allowFixed) {
                    e.code = "snapshot_invalid_length";
                    e.path = FieldPath(itemPath, "length");
                    e.detail = "fixed length is not allowed by the local catalog preset";
                    return false;
                }
                if (item.slider.length.dip < cfg.minDip || item.slider.length.dip > cfg.maxDip) {
                    e.code = "snapshot_invalid_length";
                    e.path = FieldPath(itemPath, "length");
                    e.detail = "fixed length is outside the local catalog preset bounds";
                    return false;
                }
            }
        }
    }
    return true;
}

} // namespace

// ===========================================================================
// Public API
// ===========================================================================
const char* V2SnapshotKernelName(V2SnapshotKernel kernel) {
    switch (kernel) {
        case V2SnapshotKernel::Icon: return "icon";
        case V2SnapshotKernel::Slider: return "slider";
        case V2SnapshotKernel::TextDetail: return "text.detail";
        case V2SnapshotKernel::ButtonIcon: return "button.icon";
    }
    return "";
}

const char* V2TileKindName(V2TileKind kind) {
    switch (kind) {
        case V2TileKind::Action: return "action";
        case V2TileKind::Toggle: return "toggle";
        case V2TileKind::ToggleSplit: return "toggle-split";
    }
    return "";
}

bool V2SnapshotKernelFromName(const std::string& name, V2SnapshotKernel& out) {
    V2SnapshotKernel k = V2SnapshotKernel::Icon;
    if (!KernelFromWire(name, k)) return false;
    out = k;
    return true;
}

bool V2TileKindFromName(const std::string& name, V2TileKind& out) {
    V2TileKind k = V2TileKind::Action;
    if (!TileKindFromWire(name, k)) return false;
    out = k;
    return true;
}

std::string V2SnapshotError::Summary() const {
    std::string s = code;
    if (!path.empty()) s += " path=" + path;
    if (line > 0) s += " line=" + std::to_string(line) + ":" + std::to_string(column);
    if (!detail.empty()) s += " (" + detail + ")";
    return s;
}

bool ParseV2SnapshotUtf8(const std::string& bytes, V2Snapshot& out, V2SnapshotError* error) {
    V2SnapshotError local;
    bool ok = false;
    try {
        if (bytes.size() > kV2SnapshotMaxFrameBytes) {
            local.code = "snapshot_too_large";
            local.path = "$";
            local.detail = "raw frame exceeds 262144 bytes";
            local.line = 0;
            local.column = 0;
            ok = false;
        } else {
            ok = ParseCore(bytes, out, local);
        }
    } catch (...) {
        local = V2SnapshotError{};
        local.code = "snapshot_internal_error";
        local.path = "$";
        local.detail = "unexpected internal failure";
        ok = false;
    }
    if (ok) local = V2SnapshotError{};
    if (error != nullptr) *error = local;
    return ok;
}

bool ValidateV2SnapshotIdentity(const V2Snapshot& snapshot, const V2SnapshotIdentity& expected, V2SnapshotError* error) {
    V2SnapshotError local;
    bool ok = false;
    try {
        ok = ValidateIdentityCore(snapshot, expected, local);
    } catch (...) {
        local = V2SnapshotError{};
        local.code = "snapshot_internal_error";
        local.path = "$";
        local.detail = "unexpected internal failure";
        ok = false;
    }
    if (ok) local = V2SnapshotError{};
    if (error != nullptr) *error = local;
    return ok;
}

bool ValidateV2SnapshotIdentity(const V2Snapshot& snapshot, const std::string& expectedCatalogVersion,
                                const std::string& expectedCatalogHash, uint32_t expectedSchemaVersion,
                                uint32_t expectedProto, V2SnapshotError* error) {
    V2SnapshotIdentity expected;
    expected.proto = expectedProto;
    expected.schemaVersion = expectedSchemaVersion;
    expected.catalogVersion = expectedCatalogVersion;
    expected.catalogHash = expectedCatalogHash;
    return ValidateV2SnapshotIdentity(snapshot, expected, error);
}

bool ValidateV2SnapshotAgainstCatalog(const V2Snapshot& snapshot, const CatalogSnapshot& catalog, V2SnapshotError* error) {
    V2SnapshotError local;
    bool ok = false;
    try {
        ok = ValidateCatalogCore(snapshot, catalog, local);
    } catch (...) {
        local = V2SnapshotError{};
        local.code = "snapshot_internal_error";
        local.path = "$";
        local.detail = "unexpected internal failure";
        ok = false;
    }
    if (ok) local = V2SnapshotError{};
    if (error != nullptr) *error = local;
    return ok;
}

bool ParseV2SnapshotForCatalogUtf8(const std::string& bytes, const CatalogSnapshot& catalog, V2Snapshot& out,
                                   V2SnapshotError* error) {
    V2SnapshotError local;
    bool ok = false;
    try {
        if (bytes.size() > kV2SnapshotMaxFrameBytes) {
            local.code = "snapshot_too_large";
            local.path = "$";
            local.detail = "raw frame exceeds 262144 bytes";
            ok = false;
        } else {
            V2Snapshot snap;
            ok = ParseCore(bytes, snap, local);
            if (ok) ok = ValidateCatalogCore(snap, catalog, local);
            if (ok) {
                out = std::move(snap);
                local = V2SnapshotError{};
            }
        }
    } catch (...) {
        local = V2SnapshotError{};
        local.code = "snapshot_internal_error";
        local.path = "$";
        local.detail = "unexpected internal failure";
        ok = false;
    }
    if (error != nullptr) *error = local;
    return ok;
}
