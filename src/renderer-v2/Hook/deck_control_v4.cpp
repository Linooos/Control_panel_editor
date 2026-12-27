#include "deck_control_v4.h"

#include <cerrno>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <initializer_list>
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
// UTF-8 helpers. Raw input must be strict RFC 3629 UTF-8. JSON \u escapes for
// lone surrogates are preserved internally as 3-byte WTF-8 so semantic
// validation can reject them as invalid_text/invalid_glyph instead of
// confusing them with malformed input encoding.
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

// Decode one code point from a parser-produced string (valid UTF-8, or WTF-8
// for a lone surrogate escaped in JSON).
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
// Minimal immutable JSON tree with insertion-ordered objects.
// ---------------------------------------------------------------------------
enum class JsonKind : uint8_t { Null, Bool, Int, Float, String, Array, Object };

struct JsonValue {
    JsonKind kind = JsonKind::Null;
    bool boolValue = false;
    std::string stringValue;
    // Int: integer JSON token. `intFits` is true iff it fits int64_t.
    bool intFits = false;
    int64_t intValue = 0;
    // Float: finite or non-finite double parsed from a fraction/exponent token.
    double floatValue = 0.0;
    // Array values, or Object values parallel to `keys`.
    std::vector<std::string> keys;
    std::vector<JsonValue> values;
};

const JsonValue* FindMember(const JsonValue& obj, std::string_view key) {
    if (obj.kind != JsonKind::Object) return nullptr;
    for (size_t i = 0; i < obj.keys.size(); ++i) {
        if (obj.keys[i] == key) return &obj.values[i];
    }
    return nullptr;
}

int HexValue(char c) {
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    return -1;
}

// ---------------------------------------------------------------------------
// Strict RFC 8259 parser with Python-reference parity for NaN/Infinity,
// duplicate keys, depth 16, and UTF-8 handling.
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

    JsonValue ParseValue(int depth) {
        if (depth > kControlV4MaxDepth) FailAt("too_deep", "$");
        if (AtEnd()) FailAt("invalid_json", "$");
        const char c = s_[pos_];
        if (c == '{') return ParseObject(depth);
        if (c == '[') return ParseArray(depth);
        if (c == '"') {
            JsonValue v;
            v.kind = JsonKind::String;
            v.stringValue = ParseString();
            return v;
        }
        if (c == 't') {
            ExpectLiteral("true");
            JsonValue v;
            v.kind = JsonKind::Bool;
            v.boolValue = true;
            return v;
        }
        if (c == 'f') {
            ExpectLiteral("false");
            JsonValue v;
            v.kind = JsonKind::Bool;
            v.boolValue = false;
            return v;
        }
        if (c == 'n') {
            ExpectLiteral("null");
            return JsonValue{};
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
        SkipWs();
        if (Consume('}')) return out;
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
        // Python's object_pairs_hook runs once the object closes, so errors in
        // later values win over a duplicate key. Match that ordering.
        for (size_t i = 0; i < out.keys.size(); ++i) {
            for (size_t j = 0; j < i; ++j) {
                if (out.keys[j] == out.keys[i]) {
                    Fail("duplicate_key", "$." + out.keys[i]);
                }
            }
        }
        return out;
    }

    JsonValue ParseArray(int depth) {
        ++pos_;  // '['
        JsonValue out;
        out.kind = JsonKind::Array;
        SkipWs();
        if (Consume(']')) return out;
        for (;;) {
            SkipWs();
            if (AtEnd()) FailAt("invalid_json", "$");
            out.values.push_back(ParseValue(depth + 1));
            SkipWs();
            if (Consume(']')) break;
            if (!Consume(',')) FailAt("invalid_json", "$");
        }
        return out;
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
                            // A high surrogate combines only with an immediately
                            // following \uXXXX low surrogate (Python json behavior).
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
                    out.intValue = magnitude == limit ? INT64_MIN : -static_cast<int64_t>(magnitude);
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
        return out;
    }
};

// ---------------------------------------------------------------------------
// Closed schema tables (compiled capability ceiling).
// ---------------------------------------------------------------------------
struct KindList {
    const char* kinds[2];
    size_t count;
};

struct SlotSpec {
    const char* slot;
    KindList allowed;
    bool required;
};

struct TemplateSpec {
    const char* id;
    const SlotSpec* slots;
    size_t slotCount;
};

const SlotSpec kSliderRowSlots[] = {
    {"main", {{"v4.slider", nullptr}, 1}, true},
    {"lead", {{"v4.icon", nullptr}, 1}, false},
    {"trail", {{"v4.slider_trailing_button", nullptr}, 1}, false},
    {"value", {{"v4.text", nullptr}, 1}, false},
    {"spacer", {{"v4.spacer", nullptr}, 1}, false},
};
const SlotSpec kSliderWithStateSlots[] = {
    {"main", {{"v4.slider", nullptr}, 1}, true},
    {"state", {{"v4.state_button", nullptr}, 1}, true},
    {"lead", {{"v4.icon", nullptr}, 1}, false},
    {"value", {{"v4.text", nullptr}, 1}, false},
    {"spacer", {{"v4.spacer", nullptr}, 1}, false},
};
const SlotSpec kActionTileSlots[] = {
    {"action", {{"v4.button", "v4.state_button"}, 2}, true},
    {"badge", {{"v4.icon", nullptr}, 1}, false},
    {"label", {{"v4.text", nullptr}, 1}, false},
    {"spacer", {{"v4.spacer", nullptr}, 1}, false},
};
const SlotSpec kSplitTileSlots[] = {
    {"action", {{"v4.split_state_button", nullptr}, 1}, true},
    {"badge", {{"v4.icon", nullptr}, 1}, false},
    {"label", {{"v4.text", nullptr}, 1}, false},
    {"spacer", {{"v4.spacer", nullptr}, 1}, false},
};
const SlotSpec kInfoRowSlots[] = {
    {"lead", {{"v4.icon", nullptr}, 1}, true},
    {"text", {{"v4.text", nullptr}, 1}, true},
    {"action", {{"v4.button", nullptr}, 1}, false},
    {"spacer", {{"v4.spacer", nullptr}, 1}, false},
};

const TemplateSpec kTemplates[] = {
    {"v4.slider_row", kSliderRowSlots, sizeof(kSliderRowSlots) / sizeof(kSliderRowSlots[0])},
    {"v4.slider_with_state", kSliderWithStateSlots, sizeof(kSliderWithStateSlots) / sizeof(kSliderWithStateSlots[0])},
    {"v4.action_tile", kActionTileSlots, sizeof(kActionTileSlots) / sizeof(kActionTileSlots[0])},
    {"v4.split_tile", kSplitTileSlots, sizeof(kSplitTileSlots) / sizeof(kSplitTileSlots[0])},
    {"v4.info_row", kInfoRowSlots, sizeof(kInfoRowSlots) / sizeof(kInfoRowSlots[0])},
};

const TemplateSpec* FindTemplate(std::string_view id) {
    for (const TemplateSpec& t : kTemplates) {
        if (id == t.id) return &t;
    }
    return nullptr;
}

const SlotSpec* FindSlot(const TemplateSpec& tmpl, std::string_view slot) {
    for (size_t i = 0; i < tmpl.slotCount; ++i) {
        if (slot == tmpl.slots[i].slot) return &tmpl.slots[i];
    }
    return nullptr;
}

bool KindAllowed(const KindList& list, std::string_view kind) {
    for (size_t i = 0; i < list.count; ++i) {
        if (kind == list.kinds[i]) return true;
    }
    return false;
}

const char* PrimitiveKernel(std::string_view id) {
    if (id == "v4.button") return "button";
    if (id == "v4.state_button") return "state_button";
    if (id == "v4.split_state_button") return "split_state_button";
    if (id == "v4.icon") return "icon";
    if (id == "v4.text") return "text";
    if (id == "v4.slider") return "slider";
    if (id == "v4.slider_trailing_button") return "slider_trailing_button";
    if (id == "v4.spacer") return "spacer";
    return nullptr;
}

bool OneOf(std::string_view value, std::initializer_list<std::string_view> allowed) {
    for (std::string_view a : allowed) {
        if (value == a) return true;
    }
    return false;
}

bool IsAllowedProp(std::string_view kind, std::string_view key) {
    if (kind == "v4.button") {
        return OneOf(key, {"visible", "enabled", "automationName", "status", "statusText", "errorCode",
                           "variant", "glyph", "label"});
    }
    if (kind == "v4.state_button") {
        return OneOf(key, {"visible", "enabled", "automationName", "status", "statusText", "errorCode",
                           "variant", "glyph", "label", "checked", "busy"});
    }
    if (kind == "v4.split_state_button") {
        return OneOf(key, {"visible", "enabled", "automationName", "status", "statusText", "errorCode",
                           "variant", "glyph", "label", "checked", "busy", "moreGlyph", "moreEnabled"});
    }
    if (kind == "v4.icon") {
        return OneOf(key, {"visible", "glyph", "size", "tone", "automationName"});
    }
    if (kind == "v4.text") {
        return OneOf(key, {"visible", "text", "typography", "tone", "maxLines", "automationName"});
    }
    if (kind == "v4.slider") {
        return OneOf(key, {"visible", "enabled", "automationName", "status", "statusText", "errorCode", "busy",
                           "min", "max", "step", "value", "unit", "showValue"});
    }
    if (kind == "v4.slider_trailing_button") {
        return OneOf(key, {"visible", "enabled", "automationName", "status", "statusText", "errorCode", "mode",
                           "checked", "glyph"});
    }
    if (kind == "v4.spacer") {
        return OneOf(key, {"visible", "width", "grow"});
    }
    return false;
}

bool IsAllowedGlyph(const std::string& glyph) {
    static const char* const kGlyphs[] = {
        "\xEE\x9C\x93",  // U+E713
        "\xEE\x9D\xB7",  // U+E777
        "\xEE\x9D\xA8",  // U+E768
        "\xEE\x9F\xA8",  // U+E7E8
        "\xEE\xA5\x85",  // U+E945
        "\xEE\xA7\x8A",  // U+E9CA
        "\xEE\xA3\x98",  // U+E8D8
        "\xEE\xAD\x90",  // U+EB50
        "\xEE\xB3\xA4",  // U+ECE4
        "\xEE\x9C\x8F",  // U+E70F
        "\xEE\x9C\xA1",  // U+E721
        "\xEE\x9C\xB5",  // U+E735
    };
    for (const char* g : kGlyphs) {
        if (glyph == g) return true;
    }
    return false;
}

// ---------------------------------------------------------------------------
// Primitive validators matching Python's exact error order and paths.
// ---------------------------------------------------------------------------
bool IsId(std::string_view s) {
    if (s.empty() || s.size() > 48) return false;
    if (s[0] < 'a' || s[0] > 'z') return false;
    for (size_t i = 1; i < s.size(); ++i) {
        const char c = s[i];
        if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-') continue;
        return false;
    }
    return true;
}

bool IsSlot(std::string_view s) {
    if (s.empty() || s.size() > 16) return false;
    if (s[0] < 'a' || s[0] > 'z') return false;
    for (size_t i = 1; i < s.size(); ++i) {
        const char c = s[i];
        if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_') continue;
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

bool IsErrorCode(std::string_view s) {
    if (s.empty() || s.size() > 32) return false;
    if (s[0] < 'a' || s[0] > 'z') return false;
    for (size_t i = 1; i < s.size(); ++i) {
        const char c = s[i];
        if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-') continue;
        return false;
    }
    return true;
}

bool RequireBool(const JsonValue& v, const std::string& path) {
    if (v.kind != JsonKind::Bool) Fail("invalid_type", path);
    return v.boolValue;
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

void CheckEnum(const JsonValue& v, const std::string& path, std::initializer_list<std::string_view> allowed) {
    if (v.kind != JsonKind::String) Fail("invalid_type", path);
    if (!OneOf(v.stringValue, allowed)) Fail("invalid_enum", path);
}

void CheckGlyph(const JsonValue& v, const std::string& path) {
    if (v.kind != JsonKind::String || !IsAllowedGlyph(v.stringValue)) Fail("invalid_glyph", path);
}

bool IsBidi(uint32_t cp) {
    return cp == 0x061Cu || cp == 0x200Eu || cp == 0x200Fu || (cp >= 0x202Au && cp <= 0x202Eu) ||
           (cp >= 0x2066u && cp <= 0x2069u);
}

void CheckText(const JsonValue& v, const std::string& path, size_t limit, bool allowLf = false, bool empty = true) {
    if (v.kind != JsonKind::String) Fail("invalid_type", path);
    const std::string& s = v.stringValue;
    if (!empty && s.empty()) Fail("invalid_text", path);
    size_t count = 0;
    size_t i = 0;
    while (i < s.size()) {
        uint32_t cp = 0;
        if (!NextCodePoint(s, i, cp)) break;
        ++count;
        if (count > limit) Fail("text_too_long", path);
    }
    // If decoding stopped early (should not happen for parser output), keep
    // scanning bytes for control codes and reject as invalid text.
    if (i < s.size()) Fail("invalid_text", path);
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

int64_t RequireIntRange(const JsonValue& v, const std::string& path, int64_t lo, int64_t hi) {
    if (v.kind != JsonKind::Int || !v.intFits || v.intValue < lo || v.intValue > hi) {
        Fail("invalid_number", path);
    }
    return v.intValue;
}

double RequireNumber(const JsonValue& v, const std::string& path) {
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

void ValidateProps(std::string_view kind, const JsonValue& props, const std::string& path) {
    if (props.kind != JsonKind::Object) Fail("invalid_type", path);
    for (const std::string& key : props.keys) {
        if (!IsAllowedProp(kind, key)) Fail("unknown_field", Dot(path, key));
    }

    // Common interactive fields, in the reference validator's order.
    if (const JsonValue* v = FindMember(props, "visible")) RequireBool(*v, Dot(path, "visible"));
    if (const JsonValue* v = FindMember(props, "enabled")) RequireBool(*v, Dot(path, "enabled"));
    if (const JsonValue* v = FindMember(props, "busy")) RequireBool(*v, Dot(path, "busy"));
    if (const JsonValue* v = FindMember(props, "automationName")) {
        CheckText(*v, Dot(path, "automationName"), 128);
    }
    if (const JsonValue* v = FindMember(props, "status")) {
        CheckEnum(*v, Dot(path, "status"), {"ok", "busy", "warning", "error", "offline"});
    }
    if (const JsonValue* v = FindMember(props, "statusText")) CheckText(*v, Dot(path, "statusText"), 32);
    if (const JsonValue* v = FindMember(props, "errorCode")) {
        const std::string ep = Dot(path, "errorCode");
        if (v->kind != JsonKind::String || !IsErrorCode(v->stringValue)) Fail("invalid_text", ep);
    }
    if (const JsonValue* v = FindMember(props, "variant")) {
        CheckEnum(*v, Dot(path, "variant"), {"standard", "accent", "subtle", "danger"});
    }

    if (kind == "v4.button" || kind == "v4.state_button" || kind == "v4.split_state_button") {
        if (const JsonValue* v = FindMember(props, "glyph")) CheckGlyph(*v, Dot(path, "glyph"));
        if (const JsonValue* v = FindMember(props, "label")) CheckText(*v, Dot(path, "label"), 128, false, false);
        if (!FindMember(props, "glyph") && !FindMember(props, "label")) {
            Fail("missing_field", Dot(path, "label"));
        }
        if (const JsonValue* v = FindMember(props, "checked")) RequireBool(*v, Dot(path, "checked"));
        if (kind == "v4.split_state_button") {
            if (const JsonValue* v = FindMember(props, "moreGlyph")) CheckGlyph(*v, Dot(path, "moreGlyph"));
            if (const JsonValue* v = FindMember(props, "moreEnabled")) RequireBool(*v, Dot(path, "moreEnabled"));
        }
        return;
    }

    if (kind == "v4.icon") {
        const JsonValue* glyph = FindMember(props, "glyph");
        if (!glyph) Fail("missing_field", Dot(path, "glyph"));
        CheckGlyph(*glyph, Dot(path, "glyph"));
        if (const JsonValue* v = FindMember(props, "size")) {
            CheckEnum(*v, Dot(path, "size"), {"small", "medium", "large"});
        }
        if (const JsonValue* v = FindMember(props, "tone")) {
            CheckEnum(*v, Dot(path, "tone"), {"default", "secondary", "accent", "success", "warning", "danger"});
        }
        return;
    }

    if (kind == "v4.text") {
        const JsonValue* text = FindMember(props, "text");
        if (!text) Fail("missing_field", Dot(path, "text"));
        CheckText(*text, Dot(path, "text"), 512, true);
        if (const JsonValue* v = FindMember(props, "typography")) {
            CheckEnum(*v, Dot(path, "typography"), {"title", "body", "caption", "value"});
        }
        if (const JsonValue* v = FindMember(props, "tone")) {
            CheckEnum(*v, Dot(path, "tone"), {"default", "secondary", "accent", "success", "warning", "danger"});
        }
        if (const JsonValue* v = FindMember(props, "maxLines")) {
            RequireIntRange(*v, Dot(path, "maxLines"), 1, 3);
        }
        return;
    }

    if (kind == "v4.slider") {
        for (const char* key : {"min", "max", "step", "value"}) {
            if (!FindMember(props, key)) Fail("missing_field", Dot(path, key));
        }
        const double mn = RequireNumber(*FindMember(props, "min"), Dot(path, "min"));
        const double mx = RequireNumber(*FindMember(props, "max"), Dot(path, "max"));
        const double step = RequireNumber(*FindMember(props, "step"), Dot(path, "step"));
        const double value = RequireNumber(*FindMember(props, "value"), Dot(path, "value"));
        if (!(mn < mx) || step <= 0.0) Fail("value_out_of_range", path);
        if (!(mn <= value && value <= mx)) Fail("value_out_of_range", Dot(path, "value"));
        const double ratio = (value - mn) / step;
        if (!std::isfinite(ratio)) Fail("not_quantized", Dot(path, "value"));
        if (std::fabs(ratio - std::round(ratio)) > 1e-9) Fail("not_quantized", Dot(path, "value"));
        if (const JsonValue* v = FindMember(props, "unit")) CheckText(*v, Dot(path, "unit"), 32);
        if (const JsonValue* v = FindMember(props, "showValue")) RequireBool(*v, Dot(path, "showValue"));
        return;
    }

    if (kind == "v4.slider_trailing_button") {
        const JsonValue* mode = FindMember(props, "mode");
        if (!mode) Fail("missing_field", Dot(path, "mode"));
        CheckEnum(*mode, Dot(path, "mode"), {"click", "toggle"});
        const JsonValue* glyph = FindMember(props, "glyph");
        if (!glyph) Fail("missing_field", Dot(path, "glyph"));
        CheckGlyph(*glyph, Dot(path, "glyph"));
        if (mode->stringValue == "toggle") {
            const JsonValue* checked = FindMember(props, "checked");
            if (!checked) Fail("missing_field", Dot(path, "checked"));
            RequireBool(*checked, Dot(path, "checked"));
        } else if (FindMember(props, "checked")) {
            Fail("unknown_field", Dot(path, "checked"));
        }
        return;
    }

    if (kind == "v4.spacer") {
        double width = 0.0;
        if (const JsonValue* v = FindMember(props, "width")) {
            width = RequireNumber(*v, Dot(path, "width"));
            if (width < 0.0 || width > 480.0) Fail("value_out_of_range", Dot(path, "width"));
        }
        bool grow = false;
        if (const JsonValue* v = FindMember(props, "grow")) {
            grow = RequireBool(*v, Dot(path, "grow"));
        }
        if (!(width > 0.0) && !grow) Fail("invalid_spacer", path);
        return;
    }
}

void ValidateItem(const JsonValue& item, const TemplateSpec& tmpl, const std::string& path) {
    RequireClosedObject(item, path, {"id", "slot", "kind", "stateRev", "props"},
                        {"id", "slot", "kind", "stateRev", "ackOpId", "props"});

    const JsonValue& id = *FindMember(item, "id");
    if (id.kind != JsonKind::String || !IsId(id.stringValue)) Fail("invalid_id", Dot(path, "id"));

    const JsonValue& slot = *FindMember(item, "slot");
    if (slot.kind != JsonKind::String || !IsSlot(slot.stringValue)) Fail("invalid_slot", Dot(path, "slot"));

    const JsonValue& kind = *FindMember(item, "kind");
    const char* kernel = kind.kind == JsonKind::String ? PrimitiveKernel(kind.stringValue) : nullptr;
    if (kernel == nullptr) Fail("invalid_kind", Dot(path, "kind"));

    const JsonValue& rev = *FindMember(item, "stateRev");
    if (rev.kind != JsonKind::Int || !rev.intFits || rev.intValue < 0) {
        Fail("invalid_number", Dot(path, "stateRev"));
    }

    if (const JsonValue* ack = FindMember(item, "ackOpId")) {
        if (ack->kind != JsonKind::String || !IsOpId(ack->stringValue)) {
            Fail("invalid_text", Dot(path, "ackOpId"));
        }
    }

    const JsonValue& props = *FindMember(item, "props");
    ValidateProps(kind.stringValue, props, Dot(path, "props"));

    const SlotSpec* slotSpec = FindSlot(tmpl, slot.stringValue);
    if (!slotSpec) Fail("unknown_slot", Dot(path, "slot"));
    if (!KindAllowed(slotSpec->allowed, kind.stringValue)) Fail("invalid_kind", Dot(path, "kind"));
}

void ValidateGroupValue(const JsonValue& doc, const std::string& root) {
    RequireClosedObject(doc, root, {"id", "title", "template", "items"},
                        {"id", "title", "template", "items"});

    const JsonValue& id = *FindMember(doc, "id");
    if (id.kind != JsonKind::String || !IsId(id.stringValue)) Fail("invalid_id", Dot(root, "id"));

    CheckText(*FindMember(doc, "title"), Dot(root, "title"), 64, false, false);

    const JsonValue& tpl = *FindMember(doc, "template");
    const TemplateSpec* tmpl = tpl.kind == JsonKind::String ? FindTemplate(tpl.stringValue) : nullptr;
    if (!tmpl) Fail("unknown_template", Dot(root, "template"));

    const JsonValue& items = *FindMember(doc, "items");
    if (items.kind != JsonKind::Array || items.values.empty() ||
        items.values.size() > static_cast<size_t>(kControlV4MaxItemsPerGroup)) {
        Fail("too_many_items", Dot(root, "items"));
    }

    std::vector<std::string> seenIds;
    std::vector<std::string> seenSlots;
    for (size_t i = 0; i < items.values.size(); ++i) {
        const JsonValue& item = items.values[i];
        const std::string p = Index(Dot(root, "items"), i);
        ValidateItem(item, *tmpl, p);
        const std::string& itemId = FindMember(item, "id")->stringValue;
        const std::string& itemSlot = FindMember(item, "slot")->stringValue;
        for (const std::string& s : seenIds) {
            if (s == itemId) Fail("duplicate_id", Dot(p, "id"));
        }
        for (const std::string& s : seenSlots) {
            if (s == itemSlot) Fail("duplicate_slot", Dot(p, "slot"));
        }
        seenIds.push_back(itemId);
        seenSlots.push_back(itemSlot);
    }
    for (size_t i = 0; i < tmpl->slotCount; ++i) {
        const SlotSpec& slot = tmpl->slots[i];
        if (!slot.required) continue;
        bool found = false;
        for (const std::string& s : seenSlots) {
            if (s == slot.slot) {
                found = true;
                break;
            }
        }
        if (!found) Fail("missing_slot", Dot(Dot(root, "items"), slot.slot));
    }
}

void ValidateGroupsValue(const JsonValue& doc) {
    if (doc.kind != JsonKind::Array || doc.values.size() > static_cast<size_t>(kControlV4MaxGroupsTotal)) {
        FailAt("too_many_groups", "$.groups");
    }
    std::vector<std::string> ids;
    for (size_t i = 0; i < doc.values.size(); ++i) {
        const JsonValue& group = doc.values[i];
        ValidateGroupValue(group, "$");
        const std::string& id = FindMember(group, "id")->stringValue;
        for (const std::string& seen : ids) {
            if (seen == id) {
                Fail("duplicate_id", "$.groups[" + std::to_string(i) + "].id");
            }
        }
        ids.push_back(id);
    }
}

void ValidateCatalogValue(const JsonValue& doc) {
    RequireClosedObject(doc, "$", {"schemaVersion", "catalogVersion", "primitives", "templates"},
                        {"schemaVersion", "catalogVersion", "primitives", "templates"});

    const JsonValue& version = *FindMember(doc, "schemaVersion");
    if (version.kind != JsonKind::Int || !version.intFits || version.intValue != 4) {
        FailAt("invalid_version", "$.schemaVersion");
    }
    CheckText(*FindMember(doc, "catalogVersion"), "$.catalogVersion", 64, false, false);

    const JsonValue& primitives = *FindMember(doc, "primitives");
    if (primitives.kind != JsonKind::Object || primitives.keys.empty() ||
        primitives.keys.size() > static_cast<size_t>(kControlV4MaxPrimitives)) {
        FailAt("invalid_catalog", "$.primitives");
    }
    const JsonValue& templates = *FindMember(doc, "templates");
    if (templates.kind != JsonKind::Object || templates.keys.empty() ||
        templates.keys.size() > static_cast<size_t>(kControlV4MaxTemplates)) {
        FailAt("invalid_catalog", "$.templates");
    }

    for (size_t i = 0; i < primitives.keys.size(); ++i) {
        const std::string& pid = primitives.keys[i];
        const JsonValue& body = primitives.values[i];
        const std::string path = "$.primitives." + pid;
        const char* kernel = PrimitiveKernel(pid);
        if (!kernel) Fail("unknown_primitive", path);
        RequireClosedObject(body, path, {"kernel"}, {"kernel"});
        const JsonValue& kv = *FindMember(body, "kernel");
        if (kv.kind != JsonKind::String || kv.stringValue != kernel) {
            Fail("invalid_kind", path + ".kernel");
        }
    }

    for (size_t i = 0; i < templates.keys.size(); ++i) {
        const std::string& tid = templates.keys[i];
        const JsonValue& body = templates.values[i];
        const std::string path = "$.templates." + tid;
        const TemplateSpec* tmpl = FindTemplate(tid);
        if (!tmpl) Fail("unknown_template", path);
        RequireClosedObject(body, path, {"slots"}, {"slots"});
        const JsonValue& slots = *FindMember(body, "slots");
        if (slots.kind != JsonKind::Array ||
            slots.values.size() > static_cast<size_t>(kControlV4MaxSlotsPerTemplate)) {
            Fail("invalid_catalog", path + ".slots");
        }
        std::vector<std::string> seenSlots;
        for (size_t j = 0; j < slots.values.size(); ++j) {
            const JsonValue& entry = slots.values[j];
            const std::string sp = path + ".slots[" + std::to_string(j) + "]";
            RequireClosedObject(entry, sp, {"slot", "primitive", "required"},
                                {"slot", "primitive", "required"});
            const JsonValue& slot = *FindMember(entry, "slot");
            const SlotSpec* slotSpec =
                slot.kind == JsonKind::String ? FindSlot(*tmpl, slot.stringValue) : nullptr;
            if (!slotSpec) Fail("unknown_slot", sp + ".slot");
            for (const std::string& seen : seenSlots) {
                if (seen == slot.stringValue) Fail("duplicate_slot", sp + ".slot");
            }
            seenSlots.push_back(slot.stringValue);
            const bool required = RequireBool(*FindMember(entry, "required"), sp + ".required");
            if (required != slotSpec->required) Fail("invalid_catalog", sp + ".required");
            const JsonValue& allowedList = *FindMember(entry, "primitive");
            if (allowedList.kind != JsonKind::Array || allowedList.values.empty()) {
                Fail("invalid_catalog", sp + ".primitive");
            }
            for (size_t k = 0; k < allowedList.values.size(); ++k) {
                const JsonValue& pv = allowedList.values[k];
                if (pv.kind != JsonKind::String || !KindAllowed(slotSpec->allowed, pv.stringValue)) {
                    Fail("unknown_primitive", sp + ".primitive[" + std::to_string(k) + "]");
                }
            }
        }
        for (size_t j = 0; j < tmpl->slotCount; ++j) {
            const SlotSpec& slot = tmpl->slots[j];
            if (!slot.required) continue;
            bool found = false;
            for (const std::string& seen : seenSlots) {
                if (seen == slot.slot) {
                    found = true;
                    break;
                }
            }
            if (!found) Fail("missing_slot", path + ".slots." + slot.slot);
        }
    }
}

void ValidateEventValue(const JsonValue& ev) {
    if (ev.kind != JsonKind::Object) FailAt("invalid_type", "$");
    const JsonValue* typeValue = FindMember(ev, "type");
    if (!typeValue || typeValue->kind != JsonKind::String) FailAt("invalid_enum", "$.type");
    const std::string& type = typeValue->stringValue;

    if (type == "click" || type == "more") {
        RequireClosedObject(ev, "$", {"schemaVersion", "type", "groupId", "itemId", "opId"},
                            {"schemaVersion", "type", "groupId", "itemId", "opId"});
    } else if (type == "toggle") {
        RequireClosedObject(ev, "$", {"schemaVersion", "type", "groupId", "itemId", "opId", "value"},
                            {"schemaVersion", "type", "groupId", "itemId", "opId", "value"});
    } else if (type == "change") {
        RequireClosedObject(ev, "$",
                            {"schemaVersion", "type", "groupId", "itemId", "value", "gestureId"},
                            {"schemaVersion", "type", "groupId", "itemId", "value", "gestureId"});
    } else if (type == "commit") {
        RequireClosedObject(ev, "$",
                            {"schemaVersion", "type", "groupId", "itemId", "opId", "value", "gestureId"},
                            {"schemaVersion", "type", "groupId", "itemId", "opId", "value", "gestureId"});
    } else {
        FailAt("invalid_enum", "$.type");
    }

    const JsonValue& version = *FindMember(ev, "schemaVersion");
    if (version.kind != JsonKind::Int || !version.intFits || version.intValue != 4) {
        FailAt("invalid_version", "$.schemaVersion");
    }
    const JsonValue& groupId = *FindMember(ev, "groupId");
    if (groupId.kind != JsonKind::String || !IsId(groupId.stringValue)) FailAt("invalid_id", "$.groupId");
    const JsonValue& itemId = *FindMember(ev, "itemId");
    if (itemId.kind != JsonKind::String || !IsId(itemId.stringValue)) FailAt("invalid_id", "$.itemId");

    if (const JsonValue* opId = FindMember(ev, "opId")) {
        if (opId->kind != JsonKind::String || !IsOpId(opId->stringValue)) FailAt("invalid_text", "$.opId");
    }
    if (const JsonValue* gestureId = FindMember(ev, "gestureId")) {
        if (gestureId->kind != JsonKind::String || !IsOpId(gestureId->stringValue)) {
            FailAt("invalid_text", "$.gestureId");
        }
    }
    if (type == "toggle") {
        RequireBool(*FindMember(ev, "value"), "$.value");
    } else if (type == "change" || type == "commit") {
        RequireNumber(*FindMember(ev, "value"), "$.value");
    }
}

// ---------------------------------------------------------------------------
// Public entry point wrapper.
// ---------------------------------------------------------------------------
template <typename ValidateFn>
bool ValidateRaw(std::string_view raw, size_t maxBytes, std::string* code, std::string* path, ValidateFn&& validateDoc) {
    try {
        if (raw.size() > maxBytes) FailAt("frame_too_large", "$");
        std::string owned;
        if (!raw.empty()) owned.assign(raw.data(), raw.size());
        if (!ValidateUtf8(owned)) FailAt("invalid_json", "$");
        JsonParser parser(owned);
        JsonValue doc = parser.ParseDocument();
        validateDoc(doc);
        if (code) code->clear();
        if (path) path->clear();
        return true;
    } catch (const Failure& e) {
        if (code) *code = e.code;
        if (path) *path = e.path;
        return false;
    }
}

}  // namespace

bool validate_group_json(std::string_view raw, std::string* code, std::string* path) {
    return ValidateRaw(raw, kControlV4MaxFrameBytes, code, path, [](const JsonValue& doc) {
        ValidateGroupValue(doc, "$");
    });
}

bool validate_groups_json(std::string_view raw, std::string* code, std::string* path) {
    return ValidateRaw(raw, kControlV4MaxFrameBytes, code, path, [](const JsonValue& doc) {
        ValidateGroupsValue(doc);
    });
}

bool validate_catalog_json(std::string_view raw, std::string* code, std::string* path) {
    return ValidateRaw(raw, kControlV4MaxCatalogBytes, code, path, [](const JsonValue& doc) {
        ValidateCatalogValue(doc);
    });
}

bool validate_event_json(std::string_view raw, std::string* code, std::string* path) {
    return ValidateRaw(raw, kControlV4MaxFrameBytes, code, path, [](const JsonValue& doc) {
        ValidateEventValue(doc);
    });
}
