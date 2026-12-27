#include "deck_snapshot_v4.h"

#include <cerrno>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <initializer_list>
#include <limits>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {

// ---------------------------------------------------------------------------
// Internal error carrier (never escapes the public API).
// ---------------------------------------------------------------------------
struct Failure {
    std::string code;
    std::string path;
};

[[noreturn]] void Fail(const char* code, std::string path) {
    throw Failure{std::string(code), std::move(path)};
}

[[noreturn]] void FailAt(const char* code, std::string_view path) {
    throw Failure{std::string(code), std::string(path)};
}

std::string Dot(std::string_view base, std::string_view key) {
    std::string out;
    out.reserve(base.size() + 1 + key.size());
    out.append(base.data(), base.size());
    out.push_back('.');
    out.append(key.data(), key.size());
    return out;
}

std::string Index(std::string_view base, size_t index) {
    std::string out(base);
    out.push_back('[');
    out += std::to_string(index);
    out.push_back(']');
    return out;
}

// ---------------------------------------------------------------------------
// UTF-8 helpers, matching deck_control_v4's strict RFC 3629 rules. JSON
// \u escapes for lone surrogates are kept internally as WTF-8 so text rules
// reject them as invalid_text instead of as malformed input.
// ---------------------------------------------------------------------------
bool IsContinuation(unsigned char b) { return (b & 0xC0u) == 0x80u; }

bool ValidateUtf8(std::string_view s) {
    const size_t n = s.size();
    size_t i = 0;
    while (i < n) {
        const unsigned char b0 = static_cast<unsigned char>(s[i]);
        if (b0 <= 0x7Fu) {
            ++i;
            continue;
        }
        if (b0 >= 0xC2u && b0 <= 0xDFu) {
            if (i + 1 >= n || !IsContinuation(static_cast<unsigned char>(s[i + 1]))) return false;
            i += 2;
            continue;
        }
        if (b0 == 0xE0u) {
            if (i + 2 >= n) return false;
            const unsigned char b1 = static_cast<unsigned char>(s[i + 1]);
            if (b1 < 0xA0u || b1 > 0xBFu || !IsContinuation(static_cast<unsigned char>(s[i + 2]))) return false;
            i += 3;
            continue;
        }
        if ((b0 >= 0xE1u && b0 <= 0xECu) || (b0 >= 0xEEu && b0 <= 0xEFu)) {
            if (i + 2 >= n || !IsContinuation(static_cast<unsigned char>(s[i + 1])) ||
                !IsContinuation(static_cast<unsigned char>(s[i + 2]))) {
                return false;
            }
            i += 3;
            continue;
        }
        if (b0 == 0xEDu) {
            if (i + 2 >= n) return false;
            const unsigned char b1 = static_cast<unsigned char>(s[i + 1]);
            if (b1 < 0x80u || b1 > 0x9Fu || !IsContinuation(static_cast<unsigned char>(s[i + 2]))) return false;
            i += 3;
            continue;
        }
        if (b0 == 0xF0u) {
            if (i + 3 >= n) return false;
            const unsigned char b1 = static_cast<unsigned char>(s[i + 1]);
            if (b1 < 0x90u || b1 > 0xBFu || !IsContinuation(static_cast<unsigned char>(s[i + 2])) ||
                !IsContinuation(static_cast<unsigned char>(s[i + 3]))) {
                return false;
            }
            i += 4;
            continue;
        }
        if (b0 >= 0xF1u && b0 <= 0xF3u) {
            if (i + 3 >= n || !IsContinuation(static_cast<unsigned char>(s[i + 1])) ||
                !IsContinuation(static_cast<unsigned char>(s[i + 2])) ||
                !IsContinuation(static_cast<unsigned char>(s[i + 3]))) {
                return false;
            }
            i += 4;
            continue;
        }
        if (b0 == 0xF4u) {
            if (i + 3 >= n) return false;
            const unsigned char b1 = static_cast<unsigned char>(s[i + 1]);
            if (b1 < 0x80u || b1 > 0x8Fu || !IsContinuation(static_cast<unsigned char>(s[i + 2])) ||
                !IsContinuation(static_cast<unsigned char>(s[i + 3]))) {
                return false;
            }
            i += 4;
            continue;
        }
        return false;
    }
    return true;
}

void AppendUtf8(std::string& out, uint32_t cp) {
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

bool NextCodePoint(std::string_view s, size_t& i, uint32_t& cp) {
    if (i >= s.size()) return false;
    const unsigned char b0 = static_cast<unsigned char>(s[i]);
    if (b0 < 0x80u) {
        cp = b0;
        ++i;
        return true;
    }
    if ((b0 & 0xE0u) == 0xC0u) {
        if (i + 1 >= s.size()) return false;
        cp = (static_cast<uint32_t>(b0 & 0x1Fu) << 6) |
             static_cast<uint32_t>(static_cast<unsigned char>(s[i + 1]) & 0x3Fu);
        i += 2;
        return true;
    }
    if ((b0 & 0xF0u) == 0xE0u) {
        if (i + 2 >= s.size()) return false;
        cp = (static_cast<uint32_t>(b0 & 0x0Fu) << 12) |
             (static_cast<uint32_t>(static_cast<unsigned char>(s[i + 1]) & 0x3Fu) << 6) |
             static_cast<uint32_t>(static_cast<unsigned char>(s[i + 2]) & 0x3Fu);
        i += 3;
        return true;
    }
    if ((b0 & 0xF8u) == 0xF0u) {
        if (i + 3 >= s.size()) return false;
        cp = (static_cast<uint32_t>(b0 & 0x07u) << 18) |
             (static_cast<uint32_t>(static_cast<unsigned char>(s[i + 1]) & 0x3Fu) << 12) |
             (static_cast<uint32_t>(static_cast<unsigned char>(s[i + 2]) & 0x3Fu) << 6) |
             static_cast<uint32_t>(static_cast<unsigned char>(s[i + 3]) & 0x3Fu);
        i += 4;
        return true;
    }
    return false;
}

// ---------------------------------------------------------------------------
// Minimal immutable JSON tree with insertion-ordered objects and raw source
// spans (used to rebuild a pending-free ControlGroup for validate_group_json).
// ---------------------------------------------------------------------------
enum class JsonKind : uint8_t { Null, Bool, Int, Float, String, Array, Object };

struct JsonValue {
    JsonKind kind = JsonKind::Null;
    bool boolValue = false;
    std::string stringValue;
    bool intFits = false;
    int64_t intValue = 0;
    double floatValue = 0.0;
    std::vector<std::string> keys;
    std::vector<JsonValue> values;
    size_t rawStart = 0;
    size_t rawEnd = 0;
};

const JsonValue* FindMember(const JsonValue& obj, std::string_view key) {
    if (obj.kind != JsonKind::Object) return nullptr;
    for (size_t i = 0; i < obj.keys.size(); ++i) {
        if (obj.keys[i] == key) return &obj.values[i];
    }
    return nullptr;
}

std::string_view RawSlice(const JsonValue& v, const std::string& src) {
    if (v.rawEnd < v.rawStart || v.rawEnd > src.size()) return std::string_view();
    return std::string_view(src).substr(v.rawStart, v.rawEnd - v.rawStart);
}

int HexValue(char c) {
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    return -1;
}

// ---------------------------------------------------------------------------
// Strict RFC 8259 parser, matching deck_control_v4's JSON strictness:
// duplicate keys, NaN/Infinity, depth 16, strict UTF-8, no trailing data.
// ---------------------------------------------------------------------------
class JsonParser {
public:
    explicit JsonParser(std::string_view input) : s_(input) {}

    JsonValue ParseDocument() {
        SkipWs();
        if (pos_ >= s_.size()) FailAt("invalid_json", "$");
        JsonValue value = ParseValue(0);
        SkipWs();
        if (pos_ != s_.size()) FailAt("invalid_json", "$");
        return value;
    }

private:
    std::string_view s_;
    size_t pos_ = 0;

    bool AtEnd() const { return pos_ >= s_.size(); }
    char Peek() const { return pos_ < s_.size() ? s_[pos_] : '\0'; }

    void SkipWs() {
        while (pos_ < s_.size()) {
            const char c = s_[pos_];
            if (c == ' ' || c == '\t' || c == '\n' || c == '\r') {
                ++pos_;
            } else {
                break;
            }
        }
    }

    bool Consume(char c) {
        if (pos_ < s_.size() && s_[pos_] == c) {
            ++pos_;
            return true;
        }
        return false;
    }

    bool StartsWith(std::string_view token) const {
        return s_.size() - pos_ >= token.size() && s_.compare(pos_, token.size(), token) == 0;
    }

    void ExpectLiteral(std::string_view token) {
        if (!StartsWith(token)) FailAt("invalid_json", "$");
        pos_ += token.size();
    }

    JsonValue Finish(JsonValue v, size_t start) const {
        v.rawStart = start;
        v.rawEnd = pos_;
        return v;
    }

    JsonValue ParseValue(int depth) {
        if (depth > kSnapshotV4MaxDepth) FailAt("too_deep", "$");
        if (AtEnd()) FailAt("invalid_json", "$");
        const size_t start = pos_;
        const char c = s_[pos_];
        if (c == '{') return ParseObject(depth);
        if (c == '[') return ParseArray(depth);
        if (c == '"') {
            JsonValue v;
            v.kind = JsonKind::String;
            v.stringValue = ParseString();
            return Finish(std::move(v), start);
        }
        if (c == 't') {
            ExpectLiteral("true");
            JsonValue v;
            v.kind = JsonKind::Bool;
            v.boolValue = true;
            return Finish(std::move(v), start);
        }
        if (c == 'f') {
            ExpectLiteral("false");
            JsonValue v;
            v.kind = JsonKind::Bool;
            v.boolValue = false;
            return Finish(std::move(v), start);
        }
        if (c == 'n') {
            ExpectLiteral("null");
            return Finish(JsonValue{}, start);
        }
        if (c == 'N') {
            if (StartsWith("NaN")) {
                pos_ += 3;
                FailAt("non_finite_number", "$");
            }
            FailAt("invalid_json", "$");
        }
        if (c == 'I') {
            if (StartsWith("Infinity")) {
                pos_ += 8;
                FailAt("non_finite_number", "$");
            }
            FailAt("invalid_json", "$");
        }
        if (c == '-') {
            if (StartsWith("-Infinity")) {
                pos_ += 9;
                FailAt("non_finite_number", "$");
            }
            return ParseNumber();
        }
        if (c >= '0' && c <= '9') return ParseNumber();
        FailAt("invalid_json", "$");
    }

    JsonValue ParseObject(int depth) {
        ++pos_;  // '{'
        JsonValue out;
        out.kind = JsonKind::Object;
        const size_t start = pos_ - 1;
        SkipWs();
        if (Consume('}')) return Finish(std::move(out), start);
        for (;;) {
            SkipWs();
            if (AtEnd() || s_[pos_] != '"') FailAt("invalid_json", "$");
            std::string key = ParseString();
            SkipWs();
            if (!Consume(':')) FailAt("invalid_json", "$");
            SkipWs();
            if (AtEnd()) FailAt("invalid_json", "$");
            JsonValue value = ParseValue(depth + 1);
            out.keys.push_back(std::move(key));
            out.values.push_back(std::move(value));
            SkipWs();
            if (Consume('}')) break;
            if (!Consume(',')) FailAt("invalid_json", "$");
        }
        for (size_t i = 0; i < out.keys.size(); ++i) {
            for (size_t j = 0; j < i; ++j) {
                if (out.keys[j] == out.keys[i]) {
                    Fail("duplicate_key", "$." + out.keys[i]);
                }
            }
        }
        return Finish(std::move(out), start);
    }

    JsonValue ParseArray(int depth) {
        ++pos_;  // '['
        JsonValue out;
        out.kind = JsonKind::Array;
        const size_t start = pos_ - 1;
        SkipWs();
        if (Consume(']')) return Finish(std::move(out), start);
        for (;;) {
            SkipWs();
            if (AtEnd()) FailAt("invalid_json", "$");
            out.values.push_back(ParseValue(depth + 1));
            SkipWs();
            if (Consume(']')) break;
            if (!Consume(',')) FailAt("invalid_json", "$");
        }
        return Finish(std::move(out), start);
    }

    uint32_t ReadHex4() {
        if (s_.size() - pos_ < 4) FailAt("invalid_json", "$");
        uint32_t value = 0;
        for (int i = 0; i < 4; ++i) {
            const int h = HexValue(s_[pos_ + static_cast<size_t>(i)]);
            if (h < 0) FailAt("invalid_json", "$");
            value = (value << 4) | static_cast<uint32_t>(h);
        }
        pos_ += 4;
        return value;
    }

    std::string ParseString() {
        if (!Consume('"')) FailAt("invalid_json", "$");
        std::string out;
        while (pos_ < s_.size()) {
            const unsigned char c = static_cast<unsigned char>(s_[pos_++]);
            if (c == '"') return out;
            if (c == '\\') {
                if (AtEnd()) FailAt("invalid_json", "$");
                const char e = s_[pos_++];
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
                        const uint32_t hi = ReadHex4();
                        if (hi >= 0xD800u && hi <= 0xDBFFu) {
                            if (s_.size() - pos_ >= 6 && s_[pos_] == '\\' && s_[pos_ + 1] == 'u') {
                                const size_t save = pos_;
                                pos_ += 2;
                                const bool have_low = s_.size() - pos_ >= 4;
                                int h0 = -1;
                                if (have_low) {
                                    h0 = HexValue(s_[pos_]);
                                    for (int k = 1; k < 4 && h0 >= 0; ++k) {
                                        if (HexValue(s_[pos_ + static_cast<size_t>(k)]) < 0) h0 = -1;
                                    }
                                }
                                if (have_low && h0 >= 0) {
                                    const uint32_t lo = ReadHex4();
                                    if (lo >= 0xDC00u && lo <= 0xDFFFu) {
                                        const uint32_t cp = 0x10000u + ((hi - 0xD800u) << 10) + (lo - 0xDC00u);
                                        AppendUtf8(out, cp);
                                        break;
                                    }
                                }
                                pos_ = save;
                            }
                            AppendUtf8(out, hi);
                        } else {
                            AppendUtf8(out, hi);
                        }
                        break;
                    }
                    default: FailAt("invalid_json", "$");
                }
                continue;
            }
            if (c < 0x20u) FailAt("invalid_json", "$");
            out.push_back(static_cast<char>(c));
        }
        FailAt("invalid_json", "$");
    }

    JsonValue ParseNumber() {
        const size_t start = pos_;
        if (Peek() == '-') ++pos_;
        if (AtEnd()) FailAt("invalid_json", "$");
        if (s_[pos_] == '0') {
            ++pos_;
            if (!AtEnd() && s_[pos_] >= '0' && s_[pos_] <= '9') FailAt("invalid_json", "$");
        } else if (s_[pos_] >= '1' && s_[pos_] <= '9') {
            ++pos_;
            while (!AtEnd() && s_[pos_] >= '0' && s_[pos_] <= '9') ++pos_;
        } else {
            FailAt("invalid_json", "$");
        }
        bool isInteger = true;
        if (!AtEnd() && s_[pos_] == '.') {
            isInteger = false;
            ++pos_;
            if (AtEnd() || s_[pos_] < '0' || s_[pos_] > '9') FailAt("invalid_json", "$");
            while (!AtEnd() && s_[pos_] >= '0' && s_[pos_] <= '9') ++pos_;
        }
        if (!AtEnd() && (s_[pos_] == 'e' || s_[pos_] == 'E')) {
            isInteger = false;
            ++pos_;
            if (!AtEnd() && (s_[pos_] == '+' || s_[pos_] == '-')) ++pos_;
            if (AtEnd() || s_[pos_] < '0' || s_[pos_] > '9') FailAt("invalid_json", "$");
            while (!AtEnd() && s_[pos_] >= '0' && s_[pos_] <= '9') ++pos_;
        }
        const std::string token(s_.substr(start, pos_ - start));
        JsonValue out;
        if (isInteger) {
            out.kind = JsonKind::Int;
            const bool negative = token[0] == '-';
            uint64_t magnitude = 0;
            bool overflow = false;
            for (size_t i = negative ? 1u : 0u; i < token.size(); ++i) {
                const uint64_t digit = static_cast<uint64_t>(token[i] - '0');
                if (magnitude > (UINT64_MAX - digit) / 10u) {
                    overflow = true;
                    break;
                }
                magnitude = magnitude * 10u + digit;
            }
            const uint64_t limit = negative ? (static_cast<uint64_t>(INT64_MAX) + 1u)
                                            : static_cast<uint64_t>(INT64_MAX);
            if (!overflow && magnitude <= limit) {
                out.intFits = true;
                if (negative) {
                    out.intValue = magnitude == limit ? std::numeric_limits<int64_t>::min()
                                                      : -static_cast<int64_t>(magnitude);
                } else {
                    out.intValue = static_cast<int64_t>(magnitude);
                }
            }
        } else {
            out.kind = JsonKind::Float;
            errno = 0;
            char* end = nullptr;
            const double d = std::strtod(token.c_str(), &end);
            if (end != token.c_str() + token.size()) FailAt("invalid_json", "$");
            out.floatValue = d;
        }
        return Finish(std::move(out), start);
    }
};

// ---------------------------------------------------------------------------
// Shared schema helpers (same codes/rules as deck_control_v4).
// ---------------------------------------------------------------------------
bool OneOf(std::string_view value, std::initializer_list<std::string_view> allowed) {
    for (std::string_view a : allowed) {
        if (value == a) return true;
    }
    return false;
}

// Hub provider id rule (control_v4_runtime.PROVIDER_ID_RE): a leading digit is
// allowed, unlike group/item ids.
bool IsProviderId(std::string_view s) {
    if (s.empty() || s.size() > 48) return false;
    const char c0 = s[0];
    if (!((c0 >= 'a' && c0 <= 'z') || (c0 >= '0' && c0 <= '9'))) return false;
    for (size_t i = 1; i < s.size(); ++i) {
        const char c = s[i];
        if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-') continue;
        return false;
    }
    return true;
}

bool IsOpId(std::string_view s) {
    if (s.empty() || s.size() > 64) return false;
    for (char c : s) {
        if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == ':' ||
            c == '_' || c == '.' || c == '-') {
            continue;
        }
        return false;
    }
    return true;
}

bool IsBidi(uint32_t cp) {
    return cp == 0x061Cu || cp == 0x200Eu || cp == 0x200Fu || (cp >= 0x202Au && cp <= 0x202Eu) ||
           (cp >= 0x2066u && cp <= 0x2069u);
}

void CheckText(const JsonValue& v, const std::string& path, size_t limit, bool allowLf, bool allowEmpty) {
    if (v.kind != JsonKind::String) Fail("invalid_type", path);
    const std::string& s = v.stringValue;
    if (!allowEmpty && s.empty()) Fail("invalid_text", path);
    size_t count = 0;
    size_t i = 0;
    while (i < s.size()) {
        uint32_t cp = 0;
        if (!NextCodePoint(s, i, cp)) Fail("invalid_text", path);
        ++count;
        if (count > limit) Fail("text_too_long", path);
    }
    i = 0;
    while (i < s.size()) {
        uint32_t cp = 0;
        if (!NextCodePoint(s, i, cp)) Fail("invalid_text", path);
        if (cp >= 0xD800u && cp <= 0xDFFFu) Fail("invalid_text", path);
        if (IsBidi(cp)) Fail("invalid_text", path);
        if (cp < 0x20u) {
            if (allowLf && cp == 0x0Au) continue;
            Fail("invalid_text", path);
        }
        if ((cp >= 0x7Fu && cp <= 0x9Fu) || cp == 0x2028u || cp == 0x2029u) Fail("invalid_text", path);
    }
}

void RequireClosedObject(const JsonValue& v, const std::string& path,
                         std::initializer_list<std::string_view> required,
                         std::initializer_list<std::string_view> allowed) {
    if (v.kind != JsonKind::Object) Fail("invalid_type", path);
    for (std::string_view key : required) {
        if (!FindMember(v, key)) Fail("missing_field", Dot(path, key));
    }
    for (const std::string& key : v.keys) {
        if (!OneOf(key, allowed)) Fail("unknown_field", Dot(path, key));
    }
}

bool RequireBool(const JsonValue& v, const std::string& path) {
    if (v.kind != JsonKind::Bool) Fail("invalid_type", path);
    return v.boolValue;
}

int64_t RequireIntRange(const JsonValue& v, const std::string& path, int64_t lo, int64_t hi) {
    if (v.kind != JsonKind::Int || !v.intFits || v.intValue < lo || v.intValue > hi) {
        Fail("invalid_number", path);
    }
    return v.intValue;
}

// Same numeric rule as deck_control_v4 RequireNumber: integer token that fits
// int64 or finite float token; absolute value <= 1e9.
double RequireBoundedNumber(const JsonValue& v, const std::string& path) {
    double d = 0.0;
    if (v.kind == JsonKind::Int) {
        if (!v.intFits) Fail("invalid_number", path);
        if (v.intValue < -1000000000LL || v.intValue > 1000000000LL) Fail("invalid_number", path);
        d = static_cast<double>(v.intValue);
    } else if (v.kind == JsonKind::Float) {
        d = v.floatValue;
        if (!std::isfinite(d) || std::fabs(d) > kControlV4MaxAbsNumber) Fail("invalid_number", path);
    } else {
        Fail("invalid_number", path);
    }
    return d;
}

// Deadline is any finite JSON number (its time base is opaque to the parser).
double RequireFiniteNumber(const JsonValue& v, const std::string& path) {
    if (v.kind == JsonKind::Int) {
        if (!v.intFits) Fail("invalid_number", path);
        return static_cast<double>(v.intValue);
    }
    if (v.kind == JsonKind::Float) {
        if (!std::isfinite(v.floatValue)) Fail("invalid_number", path);
        return v.floatValue;
    }
    Fail("invalid_number", path);
}

// ---------------------------------------------------------------------------
// Snapshot-only `pending` object (closed set, never part of item props).
// ---------------------------------------------------------------------------
PendingV4 ParsePending(const JsonValue& pending, const std::string& path) {
    RequireClosedObject(pending, path, {"opId", "type", "desired", "deadline"},
                        {"opId", "type", "desired", "deadline"});
    PendingV4 out;

    const JsonValue& opId = *FindMember(pending, "opId");
    if (opId.kind != JsonKind::String || !IsOpId(opId.stringValue)) {
        Fail("invalid_text", Dot(path, "opId"));
    }
    out.op_id = opId.stringValue;

    const JsonValue& type = *FindMember(pending, "type");
    if (type.kind != JsonKind::String) Fail("invalid_type", Dot(path, "type"));
    if (type.stringValue != "toggle" && type.stringValue != "commit") {
        Fail("invalid_enum", Dot(path, "type"));
    }
    out.type = type.stringValue;

    const JsonValue& desired = *FindMember(pending, "desired");
    if (out.type == "toggle") {
        if (desired.kind != JsonKind::Bool) Fail("invalid_type", Dot(path, "desired"));
        out.desired_bool = desired.boolValue;
    } else {
        out.desired_number = RequireBoundedNumber(desired, Dot(path, "desired"));
    }

    const JsonValue& deadline = *FindMember(pending, "deadline");
    out.deadline = RequireFiniteNumber(deadline, Dot(path, "deadline"));
    return out;
}

// Rebuild one ControlGroup JSON object from the original source spans,
// omitting each item's snapshot-only `pending` member. Everything else is left
// byte-for-byte as sent so validate_group_json applies the model rules.
std::string BuildGroupJson(const JsonValue& group, const std::string& src) {
    std::string out;
    auto append = [&out](std::string_view s) { out.append(s.data(), s.size()); };

    append("{\"id\":");
    append(RawSlice(*FindMember(group, "id"), src));
    append(",\"title\":");
    append(RawSlice(*FindMember(group, "title"), src));
    append(",\"template\":");
    append(RawSlice(*FindMember(group, "template"), src));
    append(",\"items\":[");
    const JsonValue& items = *FindMember(group, "items");
    for (size_t k = 0; k < items.values.size(); ++k) {
        if (k != 0) append(",");
        const JsonValue& item = items.values[k];
        append("{\"id\":");
        append(RawSlice(*FindMember(item, "id"), src));
        append(",\"slot\":");
        append(RawSlice(*FindMember(item, "slot"), src));
        append(",\"kind\":");
        append(RawSlice(*FindMember(item, "kind"), src));
        append(",\"stateRev\":");
        append(RawSlice(*FindMember(item, "stateRev"), src));
        if (const JsonValue* ack = FindMember(item, "ackOpId")) {
            append(",\"ackOpId\":");
            append(RawSlice(*ack, src));
        }
        append(",\"props\":");
        append(RawSlice(*FindMember(item, "props"), src));
        append("}");
    }
    append("]}");
    return out;
}

// ---------------------------------------------------------------------------
// Snapshot document validation + DTO materialisation.
// ---------------------------------------------------------------------------
SnapshotV4 ParseSnapshotDocument(const JsonValue& doc, const std::string& src) {
    RequireClosedObject(doc, "$", {"schemaVersion", "seq", "providers", "truncated"},
                        {"schemaVersion", "seq", "providers", "truncated"});

    const JsonValue& version = *FindMember(doc, "schemaVersion");
    if (version.kind != JsonKind::Int || !version.intFits ||
        version.intValue != static_cast<int64_t>(kSnapshotV4SchemaVersion)) {
        FailAt("invalid_version", "$.schemaVersion");
    }

    SnapshotV4 snap;
    snap.schema_version = kSnapshotV4SchemaVersion;

    const JsonValue& seq = *FindMember(doc, "seq");
    if (seq.kind != JsonKind::Int || !seq.intFits || seq.intValue < 0) {
        FailAt("invalid_number", "$.seq");
    }
    snap.seq = seq.intValue;

    snap.truncated = RequireBool(*FindMember(doc, "truncated"), "$.truncated");

    const JsonValue& providers = *FindMember(doc, "providers");
    if (providers.kind != JsonKind::Array) FailAt("invalid_type", "$.providers");
    if (providers.values.size() > static_cast<size_t>(kSnapshotV4MaxProviders)) {
        FailAt("too_many_providers", "$.providers");
    }

    std::vector<std::string> seenProviderIds;
    int totalGroups = 0;

    snap.providers.reserve(providers.values.size());
    for (size_t i = 0; i < providers.values.size(); ++i) {
        const JsonValue& p = providers.values[i];
        const std::string pPath = Index("$.providers", i);
        RequireClosedObject(p, pPath, {"id", "title", "order", "online", "groups"},
                            {"id", "title", "order", "online", "groups"});

        const JsonValue& pid = *FindMember(p, "id");
        if (pid.kind != JsonKind::String || !IsProviderId(pid.stringValue)) {
            Fail("invalid_id", Dot(pPath, "id"));
        }
        for (const std::string& seen : seenProviderIds) {
            if (seen == pid.stringValue) Fail("duplicate_id", Dot(pPath, "id"));
        }
        seenProviderIds.push_back(pid.stringValue);

        CheckText(*FindMember(p, "title"), Dot(pPath, "title"), 64, false, false);
        const int64_t order = RequireIntRange(*FindMember(p, "order"), Dot(pPath, "order"),
                                              kSnapshotV4MinProviderOrder, kSnapshotV4MaxProviderOrder);
        const bool online = RequireBool(*FindMember(p, "online"), Dot(pPath, "online"));

        const JsonValue& groups = *FindMember(p, "groups");
        if (groups.kind != JsonKind::Array) Fail("invalid_type", Dot(pPath, "groups"));
        if (groups.values.size() > static_cast<size_t>(kSnapshotV4MaxGroupsPerProvider)) {
            Fail("too_many_groups", Dot(pPath, "groups"));
        }
        if (totalGroups + static_cast<int>(groups.values.size()) > kSnapshotV4MaxGroupsTotal) {
            Fail("too_many_groups", Dot(pPath, "groups"));
        }
        totalGroups += static_cast<int>(groups.values.size());

        ProviderV4 prov;
        prov.id = pid.stringValue;
        prov.title = FindMember(p, "title")->stringValue;
        prov.order = order;
        prov.online = online;
        prov.groups.reserve(groups.values.size());
        // Group ids are unique per provider (runtime groups are keyed by id
        // inside one provider); the same group id under another provider is a
        // distinct group and is allowed.
        std::vector<std::string> seenGroupIds;

        for (size_t j = 0; j < groups.values.size(); ++j) {
            const JsonValue& g = groups.values[j];
            const std::string gPath = Index(Dot(pPath, "groups"), j);
            RequireClosedObject(g, gPath, {"id", "title", "template", "items"},
                                {"id", "title", "template", "items"});

            const JsonValue& items = *FindMember(g, "items");
            if (items.kind != JsonKind::Array || items.values.empty() ||
                items.values.size() > static_cast<size_t>(kControlV4MaxItemsPerGroup)) {
                Fail("too_many_items", Dot(gPath, "items"));
            }

            // Snapshot item closed set = model item closed set + optional
            // `pending`. Check it before delegating so unknown fields that the
            // rebuild strips are still rejected at the right path.
            for (size_t k = 0; k < items.values.size(); ++k) {
                RequireClosedObject(items.values[k], Index(Dot(gPath, "items"), k),
                                    {"id", "slot", "kind", "stateRev", "props"},
                                    {"id", "slot", "kind", "stateRev", "ackOpId", "props", "pending"});
            }

            const std::string groupJson = BuildGroupJson(g, src);
            std::string gcode;
            std::string gpath;
            if (!validate_group_json(groupJson, &gcode, &gpath)) {
                std::string mapped = gPath;
                if (!gpath.empty() && gpath[0] == '$') mapped += gpath.substr(1);
                Fail(gcode.c_str(), std::move(mapped));
            }

            GroupV4 group;
            group.id = FindMember(g, "id")->stringValue;
            group.title = FindMember(g, "title")->stringValue;
            group.template_id = FindMember(g, "template")->stringValue;
            for (const std::string& seen : seenGroupIds) {
                if (seen == group.id) Fail("duplicate_id", Dot(gPath, "id"));
            }
            seenGroupIds.push_back(group.id);
            group.items.reserve(items.values.size());
            for (size_t k = 0; k < items.values.size(); ++k) {
                const JsonValue& iv = items.values[k];
                const std::string itemPath = Index(Dot(gPath, "items"), k);
                ItemV4 item;
                item.id = FindMember(iv, "id")->stringValue;
                item.slot = FindMember(iv, "slot")->stringValue;
                item.kind = FindMember(iv, "kind")->stringValue;
                item.state_rev = FindMember(iv, "stateRev")->intValue;
                if (const JsonValue* ack = FindMember(iv, "ackOpId")) item.ack_op_id = ack->stringValue;
                item.props_json.assign(RawSlice(*FindMember(iv, "props"), src));
                if (const JsonValue* pending = FindMember(iv, "pending")) {
                    item.pending = ParsePending(*pending, Dot(itemPath, "pending"));
                }
                group.items.push_back(std::move(item));
            }
            prov.groups.push_back(std::move(group));
        }
        snap.providers.push_back(std::move(prov));
    }
    return snap;
}

}  // namespace

bool parse_snapshot_v4_detailed(std::string_view raw,
                                SnapshotV4* out,
                                std::string* code,
                                std::string* path) {
    if (out) out->clear();
    try {
        if (raw.size() > kSnapshotV4MaxFrameBytes) FailAt("frame_too_large", "$");
        std::string owned;
        if (!raw.empty()) owned.assign(raw.data(), raw.size());
        if (!ValidateUtf8(owned)) FailAt("invalid_json", "$");
        JsonParser parser(owned);
        const JsonValue doc = parser.ParseDocument();
        SnapshotV4 parsed = ParseSnapshotDocument(doc, owned);
        if (out) *out = std::move(parsed);
        if (code) code->clear();
        if (path) path->clear();
        return true;
    } catch (const Failure& e) {
        if (out) out->clear();
        if (code) *code = e.code;
        if (path) *path = e.path;
        return false;
    }
}

bool parse_snapshot_v4(std::string_view raw, SnapshotV4* out, std::string* err) {
    std::string code;
    std::string path;
    const bool ok = parse_snapshot_v4_detailed(raw, out, &code, &path);
    if (err) {
        if (ok) {
            err->clear();
        } else {
            *err = code + " at " + path;
        }
    }
    return ok;
}
