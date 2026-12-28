#include "deck_primitives_v4.h"

#define WIN32_LEAN_AND_MEAN
#include <unknwn.h>

#include <winrt/base.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.UI.h>
#include <winrt/Windows.UI.Input.h>
#include <winrt/Windows.UI.Text.h>
#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.Xaml.Automation.h>
#include <winrt/Windows.UI.Xaml.Controls.h>
#include <winrt/Windows.UI.Xaml.Controls.Primitives.h>
#include <winrt/Windows.UI.Xaml.Input.h>
#include <winrt/Windows.UI.Xaml.Media.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <limits>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include "deck_v4_theme.h"
#include "deck_v4_wait.h"

namespace wcbv4 {

namespace wuxc = winrt::Windows::UI::Xaml::Controls;
namespace wuxp = winrt::Windows::UI::Xaml::Controls::Primitives;
namespace wuxa = winrt::Windows::UI::Xaml::Automation;
namespace wuxm = winrt::Windows::UI::Xaml::Media;
namespace wuxi = winrt::Windows::UI::Xaml::Input;
namespace wui = winrt::Windows::UI;
namespace wut = winrt::Windows::UI::Text;
namespace wf = winrt::Windows::Foundation;


// ===========================================================================
// Public helpers / id rules
// ===========================================================================

const char* primitive_event_type_name(PrimitiveEventType type) {
    switch (type) {
    case PrimitiveEventType::Click: return "click";
    case PrimitiveEventType::Toggle: return "toggle";
    case PrimitiveEventType::More: return "more";
    case PrimitiveEventType::Change: return "change";
    case PrimitiveEventType::Commit: return "commit";
    }
    return "";
}

bool is_supported_primitive_kind(std::string_view kind) {
    return kind == "v4.button" || kind == "v4.state_button" ||
           kind == "v4.split_state_button" || kind == "v4.icon" ||
           kind == "v4.text" || kind == "v4.slider" ||
           kind == "v4.slider_trailing_button" || kind == "v4.spacer";
}

namespace {

bool IsIdToken(std::string_view s) {
    if (s.empty() || s.size() > 64) return false;
    for (char ch : s) {
        const unsigned char c = static_cast<unsigned char>(ch);
        const bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                        (c >= '0' && c <= '9') || c == ':' || c == '_' ||
                        c == '.' || c == '-';
        if (!ok) return false;
    }
    return true;
}

std::atomic<std::uint64_t>& OpCounter() {
    static std::atomic<std::uint64_t> counter{ 0 };
    return counter;
}

std::atomic<std::uint64_t>& GestureCounter() {
    static std::atomic<std::uint64_t> counter{ 0 };
    return counter;
}

std::string BuiltinOpId() {
    char buf[48]{};
    const auto n = static_cast<unsigned long long>(++OpCounter());
    std::snprintf(buf, sizeof(buf), "v4op:%llx", n);
    return std::string(buf);
}

std::string BuiltinGestureId() {
    char buf[48]{};
    const auto n = static_cast<unsigned long long>(++GestureCounter());
    std::snprintf(buf, sizeof(buf), "v4gest:%llx", n);
    return std::string(buf);
}

// ===========================================================================
// Strict flat JSON props parser (fail-closed; independent of hook_tap)
// ===========================================================================

struct Props {
    bool valid = false;
    bool visible = true;
    bool enabled = true;
    bool busy = false;
    std::string automation_name;
    std::string status;
    std::string status_text;
    std::string error_code;

    std::string variant = "standard";
    std::string label;
    bool has_label = false;
    std::string glyph;
    bool has_glyph = false;
    bool checked = false;
    bool saw_checked = false;
    std::string more_glyph; // U+E70D when absent
    bool has_more_glyph = false;
    bool more_enabled = true;

    std::string icon_size = "medium";
    std::string tone = "default";

    std::string text;
    std::string typography = "body";
    int max_lines = 1;

    double min = 0.0;
    double max = 100.0;
    double step = 1.0;
    double value = 0.0;
    bool saw_min = false;
    bool saw_max = false;
    bool saw_step = false;
    bool saw_value = false;
    std::string unit;
    bool show_value = true;

    std::string mode; // required for trailing, "click" | "toggle"

    // v4.spacer (blank, transparent layout primitive; no events/automation)
    double spacer_width = 0.0;
    bool spacer_grow = false;
};

bool InList(std::string_view value, std::initializer_list<std::string_view> list) {
    for (const auto item : list) {
        if (value == item) return true;
    }
    return false;
}

bool IsAllowedProp(std::string_view kind, std::string_view key) {
    if (kind == "v4.button") {
        return InList(key, { "visible", "enabled", "automationName", "status", "statusText",
                             "errorCode", "variant", "glyph", "label" });
    }
    if (kind == "v4.state_button") {
        return InList(key, { "visible", "enabled", "automationName", "status", "statusText",
                             "errorCode", "variant", "glyph", "label", "checked", "busy" });
    }
    if (kind == "v4.split_state_button") {
        return InList(key, { "visible", "enabled", "automationName", "status", "statusText",
                             "errorCode", "variant", "glyph", "label", "checked", "busy",
                             "moreGlyph", "moreEnabled" });
    }
    if (kind == "v4.icon") {
        return InList(key, { "visible", "glyph", "size", "tone", "automationName" });
    }
    if (kind == "v4.text") {
        return InList(key, { "visible", "text", "typography", "tone", "maxLines",
                             "automationName" });
    }
    if (kind == "v4.slider") {
        return InList(key, { "visible", "enabled", "automationName", "status", "statusText",
                             "errorCode", "busy", "min", "max", "step", "value", "unit",
                             "showValue" });
    }
    if (kind == "v4.slider_trailing_button") {
        return InList(key, { "visible", "enabled", "automationName", "status", "statusText",
                             "errorCode", "mode", "checked", "glyph" });
    }
    if (kind == "v4.spacer") {
        return InList(key, { "visible", "width", "grow" });
    }
    return false;
}

bool NextUtf8(std::string_view s, std::size_t& i, std::uint32_t& cp) {
    if (i >= s.size()) return false;
    const auto b0 = static_cast<unsigned char>(s[i]);
    if (b0 < 0x80) {
        cp = b0;
        ++i;
        return true;
    }
    auto cont = [&](std::size_t at) -> bool {
        return at < s.size() && (static_cast<unsigned char>(s[at]) & 0xC0) == 0x80;
    };
    if (b0 >= 0xC2 && b0 <= 0xDF) {
        if (i + 1 >= s.size() || !cont(i + 1)) return false;
        cp = (static_cast<std::uint32_t>(b0 & 0x1F) << 6) |
             static_cast<std::uint32_t>(static_cast<unsigned char>(s[i + 1]) & 0x3F);
        i += 2;
        return true;
    }
    if (b0 >= 0xE0 && b0 <= 0xEF) {
        if (i + 2 >= s.size() || !cont(i + 1) || !cont(i + 2)) return false;
        const auto b1 = static_cast<unsigned char>(s[i + 1]);
        if (b0 == 0xE0 && b1 < 0xA0) return false;
        if (b0 == 0xED && b1 >= 0xA0) return false; // surrogates
        cp = (static_cast<std::uint32_t>(b0 & 0x0F) << 12) |
             (static_cast<std::uint32_t>(b1 & 0x3F) << 6) |
             static_cast<std::uint32_t>(static_cast<unsigned char>(s[i + 2]) & 0x3F);
        i += 3;
        return true;
    }
    if (b0 >= 0xF0 && b0 <= 0xF4) {
        if (i + 3 >= s.size() || !cont(i + 1) || !cont(i + 2) || !cont(i + 3)) return false;
        const auto b1 = static_cast<unsigned char>(s[i + 1]);
        if (b0 == 0xF0 && b1 < 0x90) return false;
        if (b0 == 0xF4 && b1 > 0x8F) return false;
        cp = (static_cast<std::uint32_t>(b0 & 0x07) << 18) |
             (static_cast<std::uint32_t>(b1 & 0x3F) << 12) |
             (static_cast<std::uint32_t>(static_cast<unsigned char>(s[i + 2]) & 0x3F) << 6) |
             static_cast<std::uint32_t>(static_cast<unsigned char>(s[i + 3]) & 0x3F);
        i += 4;
        return true;
    }
    return false;
}

void AppendUtf8(std::string& out, std::uint32_t cp) {
    if (cp <= 0x7F) {
        out.push_back(static_cast<char>(cp));
    } else if (cp <= 0x7FF) {
        out.push_back(static_cast<char>(0xC0 | (cp >> 6)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else if (cp <= 0xFFFF) {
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

bool IsBidiControl(std::uint32_t cp) {
    return cp == 0x061C || cp == 0x200E || cp == 0x200F ||
           (cp >= 0x202A && cp <= 0x202E) || (cp >= 0x2066 && cp <= 0x2069);
}

bool ValidPlainText(std::string_view s, std::size_t max_scalars, bool allow_empty,
                    bool allow_lf) {
    std::size_t i = 0;
    std::size_t count = 0;
    while (i < s.size()) {
        std::uint32_t cp = 0;
        if (!NextUtf8(s, i, cp)) return false;
        if (cp == 0x0A) {
            if (!allow_lf) return false;
        } else if (cp == 0x09 || cp == 0x0D || cp < 0x20 ||
                   (cp >= 0x7F && cp <= 0x9F) || IsBidiControl(cp)) {
            return false;
        }
        ++count;
        if (count > max_scalars) return false;
    }
    return allow_empty || count > 0;
}

class FlatPropsParser {
public:
    explicit FlatPropsParser(std::string_view raw) : s_(raw) {}

    bool Parse(std::string_view kind, Props* out) {
        if (!out) return false;
        if (s_.size() > kControlV4MaxFrameBytes) return false;
        *out = Props{};
        pos_ = 0;
        SkipWs();
        if (!Consume('{')) return false;
        SkipWs();
        if (Consume('}')) {
            if (!AtEnd()) return false;
            return Validate(kind, *out);
        }
        for (;;) {
            SkipWs();
            std::string key;
            if (!ParseString(&key)) return false;
            if (!IsAllowedProp(kind, key)) return false;
            for (const auto& seen : seen_) {
                if (seen == key) return false;
            }
            seen_.push_back(key);
            SkipWs();
            if (!Consume(':')) return false;
            SkipWs();
            if (!ParseField(kind, key, out)) return false;
            SkipWs();
            if (Consume(',')) continue;
            if (Consume('}')) break;
            return false;
        }
        SkipWs();
        if (!AtEnd()) return false;
        return Validate(kind, *out);
    }

private:
    bool AtEnd() const { return pos_ == s_.size(); }
    char Peek() const { return pos_ < s_.size() ? s_[pos_] : '\0'; }

    void SkipWs() {
        while (pos_ < s_.size()) {
            const char c = s_[pos_];
            if (c == ' ' || c == '\t' || c == '\n' || c == '\r') ++pos_;
            else break;
        }
    }

    bool Consume(char c) {
        if (Peek() != c) return false;
        ++pos_;
        return true;
    }

    bool ParseHex4(std::uint32_t* out) {
        if (s_.size() - pos_ < 4) return false;
        std::uint32_t v = 0;
        for (int k = 0; k < 4; ++k) {
            const char c = s_[pos_ + static_cast<std::size_t>(k)];
            std::uint32_t d = 0;
            if (c >= '0' && c <= '9') d = static_cast<std::uint32_t>(c - '0');
            else if (c >= 'a' && c <= 'f') d = static_cast<std::uint32_t>(c - 'a' + 10);
            else if (c >= 'A' && c <= 'F') d = static_cast<std::uint32_t>(c - 'A' + 10);
            else return false;
            v = (v << 4) | d;
        }
        pos_ += 4;
        *out = v;
        return true;
    }

    bool ParseString(std::string* out) {
        out->clear();
        if (!Consume('"')) return false;
        for (;;) {
            if (pos_ >= s_.size()) return false;
            const char c = s_[pos_];
            if (c == '"') {
                ++pos_;
                return true;
            }
            if (static_cast<unsigned char>(c) < 0x20) return false;
            if (c == '\\') {
                ++pos_;
                if (pos_ >= s_.size()) return false;
                const char esc = s_[pos_++];
                switch (esc) {
                case '"': out->push_back('"'); break;
                case '\\': out->push_back('\\'); break;
                case '/': out->push_back('/'); break;
                case 'b': out->push_back('\b'); break;
                case 'f': out->push_back('\f'); break;
                case 'n': out->push_back('\n'); break;
                case 'r': out->push_back('\r'); break;
                case 't': out->push_back('\t'); break;
                case 'u': {
                    std::uint32_t cp = 0;
                    if (!ParseHex4(&cp)) return false;
                    if (cp >= 0xD800 && cp <= 0xDBFF) {
                        if (s_.size() - pos_ < 2 || s_[pos_] != '\\' || s_[pos_ + 1] != 'u')
                            return false;
                        pos_ += 2;
                        std::uint32_t lo = 0;
                        if (!ParseHex4(&lo)) return false;
                        if (lo < 0xDC00 || lo > 0xDFFF) return false;
                        cp = 0x10000u + ((cp - 0xD800u) << 10) + (lo - 0xDC00u);
                    } else if (cp >= 0xDC00 && cp <= 0xDFFF) {
                        return false;
                    }
                    AppendUtf8(*out, cp);
                    break;
                }
                default:
                    return false;
                }
                continue;
            }
            // Raw UTF-8 sequence: validate strictly and copy verbatim.
            std::size_t next = pos_;
            std::uint32_t cp = 0;
            if (!NextUtf8(s_, next, cp)) return false;
            out->append(s_.data() + pos_, next - pos_);
            pos_ = next;
        }
    }

    bool ParseLiteral(std::string_view lit) {
        if (s_.size() - pos_ < lit.size()) return false;
        if (s_.compare(pos_, lit.size(), lit) != 0) return false;
        pos_ += lit.size();
        return true;
    }

    bool ParseBool(bool* out) {
        if (Peek() == 't') {
            if (!ParseLiteral("true")) return false;
            *out = true;
            return true;
        }
        if (Peek() == 'f') {
            if (!ParseLiteral("false")) return false;
            *out = false;
            return true;
        }
        return false;
    }

    bool ParseNumber(double* out) {
        const std::size_t start = pos_;
        if (Peek() == '-') ++pos_;
        if (pos_ >= s_.size()) return false;
        if (s_[pos_] == '0') {
            ++pos_;
        } else if (s_[pos_] >= '1' && s_[pos_] <= '9') {
            while (pos_ < s_.size() && s_[pos_] >= '0' && s_[pos_] <= '9') ++pos_;
        } else {
            return false;
        }
        if (pos_ < s_.size() && s_[pos_] == '.') {
            ++pos_;
            const std::size_t digits = pos_;
            while (pos_ < s_.size() && s_[pos_] >= '0' && s_[pos_] <= '9') ++pos_;
            if (pos_ == digits) return false;
        }
        if (pos_ < s_.size() && (s_[pos_] == 'e' || s_[pos_] == 'E')) {
            ++pos_;
            if (pos_ < s_.size() && (s_[pos_] == '+' || s_[pos_] == '-')) ++pos_;
            const std::size_t digits = pos_;
            while (pos_ < s_.size() && s_[pos_] >= '0' && s_[pos_] <= '9') ++pos_;
            if (pos_ == digits) return false;
        }
        const std::size_t len = pos_ - start;
        if (len == 0 || len >= 128) return false;
        char buf[128]{};
        std::memcpy(buf, s_.data() + start, len);
        char* end = nullptr;
        const double v = std::strtod(buf, &end);
        if (end != buf + len || !std::isfinite(v) || std::fabs(v) > 1e9) return false;
        *out = v;
        return true;
    }

    bool ParseStringField(std::string* field) { return ParseString(field); }

    bool ParseField(std::string_view kind, const std::string& key, Props* out) {
        if (key == "visible") return ParseBool(&out->visible);
        if (key == "enabled") return ParseBool(&out->enabled);
        if (key == "busy") return ParseBool(&out->busy);
        if (key == "checked") {
            out->saw_checked = true;
            return ParseBool(&out->checked);
        }
        if (key == "moreEnabled") return ParseBool(&out->more_enabled);
        if (key == "showValue") return ParseBool(&out->show_value);

        if (key == "min") { out->saw_min = true; return ParseNumber(&out->min); }
        if (key == "max") { out->saw_max = true; return ParseNumber(&out->max); }
        if (key == "step") { out->saw_step = true; return ParseNumber(&out->step); }
        if (key == "value") { out->saw_value = true; return ParseNumber(&out->value); }
        if (key == "width") {
            if (kind != "v4.spacer") return false;
            return ParseNumber(&out->spacer_width);
        }
        if (key == "grow") {
            if (kind != "v4.spacer") return false;
            return ParseBool(&out->spacer_grow);
        }
        if (key == "maxLines") {
            double d = 0.0;
            if (!ParseNumber(&d)) return false;
            if (std::floor(d) != d || d < 1.0 || d > 3.0) return false;
            out->max_lines = static_cast<int>(d);
            return true;
        }

        if (key == "automationName") return ParseStringField(&out->automation_name);
        if (key == "status") return ParseStringField(&out->status);
        if (key == "statusText") return ParseStringField(&out->status_text);
        if (key == "errorCode") return ParseStringField(&out->error_code);
        if (key == "variant") return ParseStringField(&out->variant);
        if (key == "label") {
            out->has_label = true;
            return ParseStringField(&out->label);
        }
        if (key == "glyph") {
            out->has_glyph = true;
            return ParseStringField(&out->glyph);
        }
        if (key == "moreGlyph") {
            out->has_more_glyph = true;
            return ParseStringField(&out->more_glyph);
        }
        if (key == "size") return ParseStringField(&out->icon_size);
        if (key == "tone") return ParseStringField(&out->tone);
        if (key == "text") return ParseStringField(&out->text);
        if (key == "typography") return ParseStringField(&out->typography);
        if (key == "unit") return ParseStringField(&out->unit);
        if (key == "mode") return ParseStringField(&out->mode);
        (void)kind;
        return false;
    }

    bool HasSeen(std::string_view key) const {
        for (const auto& k : seen_) {
            if (k == key) return true;
        }
        return false;
    }

    static bool ValidErrorCode(std::string_view s) {
        if (s.empty() || s.size() > 32) return false;
        if (!(s[0] >= 'a' && s[0] <= 'z')) return false;
        for (std::size_t i = 1; i < s.size(); ++i) {
            const unsigned char c = static_cast<unsigned char>(s[i]);
            if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' ||
                  c == '.' || c == '-')) {
                return false;
            }
        }
        return true;
    }

    bool Validate(std::string_view kind, Props& p) {
        auto text_ok = [](const std::string& s, std::size_t max, bool allow_lf) {
            return ValidPlainText(s, max, true, allow_lf);
        };
        if (!text_ok(p.automation_name, 128, false)) return false;
        if (!text_ok(p.status_text, 32, false)) return false;
        if (!p.status.empty() &&
            !InList(p.status, { "ok", "busy", "warning", "error", "offline" })) return false;
        if (!p.error_code.empty() && !ValidErrorCode(p.error_code)) return false;
        if (!p.automation_name.empty() && !ValidPlainText(p.automation_name, 128, true, false))
            return false;
        if (!p.status_text.empty() && !ValidPlainText(p.status_text, 32, true, false))
            return false;

        if (kind == "v4.button" || kind == "v4.state_button" ||
            kind == "v4.split_state_button") {
            if (!InList(p.variant, { "standard", "accent", "subtle", "danger" })) return false;
            if (!p.has_label && !p.has_glyph) return false;
            if (p.has_label && !ValidPlainText(p.label, 128, false, false)) return false;
            if (p.has_glyph &&
                (!ValidPlainText(p.glyph, 16, false, false) || p.glyph.empty())) return false;
            if (kind == "v4.split_state_button" && p.has_more_glyph &&
                (!ValidPlainText(p.more_glyph, 16, false, false) || p.more_glyph.empty()))
                return false;
            if (!p.has_more_glyph) p.more_glyph = "\xEE\x9C\x8D";
            return true;
        }

        if (kind == "v4.icon") {
            if (!p.has_glyph || p.glyph.empty()) return false;
            if (!ValidPlainText(p.glyph, 16, false, false)) return false;
            if (!InList(p.icon_size, { "small", "medium", "large" })) return false;
            if (!InList(p.tone, { "default", "secondary", "accent", "success", "warning",
                                  "danger" })) return false;
            return true;
        }

        if (kind == "v4.text") {
            if (!HasSeen("text")) return false;
            if (!ValidPlainText(p.text, 512, true, true)) return false;
            if (!InList(p.typography, { "title", "body", "caption", "value" })) return false;
            if (!InList(p.tone, { "default", "secondary", "accent", "success", "warning",
                                  "danger" })) return false;
            if (p.max_lines < 1 || p.max_lines > 3) return false;
            return true;
        }

        if (kind == "v4.slider") {
            if (!p.saw_min || !p.saw_max || !p.saw_step || !p.saw_value) return false;
            if (!(p.min < p.max) || !(p.step > 0.0)) return false;
            if (!(p.value >= p.min && p.value <= p.max)) return false;
            const double ratio = (p.value - p.min) / p.step;
            if (!std::isfinite(ratio) || std::fabs(ratio - std::round(ratio)) > 1e-9)
                return false;
            if (!text_ok(p.unit, 32, false)) return false;
            return true;
        }

        if (kind == "v4.slider_trailing_button") {
            if (!p.has_glyph || p.glyph.empty()) return false;
            if (!ValidPlainText(p.glyph, 16, false, false)) return false;
            if (!InList(p.mode, { "click", "toggle" })) return false;
            if (p.mode == "toggle") {
                if (!p.saw_checked) return false;
            } else {
                if (p.saw_checked) return false;
            }
            return true;
        }

        if (kind == "v4.spacer") {
            if (!std::isfinite(p.spacer_width) || p.spacer_width < 0.0 || p.spacer_width > 480.0)
                return false;
            if (!(p.spacer_width > 0.0) && !p.spacer_grow) return false;
            return true;
        }
        return false;
    }

    std::string_view s_;
    std::size_t pos_ = 0;
    std::vector<std::string> seen_;
};

bool ParseProps(std::string_view kind, std::string_view raw, Props* out) {
    FlatPropsParser parser(raw);
    if (!parser.Parse(kind, out)) return false;
    out->valid = true;
    return true;
}

// ===========================================================================
// Theme tokens / palette
// ===========================================================================

wui::Color Argb(std::uint8_t a, std::uint8_t r, std::uint8_t g, std::uint8_t b) {
    return wui::ColorHelper::FromArgb(a, r, g, b);
}

struct ThemeTokens {
    bool light = false;
    ThemeColorV4 transparent;
    ThemeColorV4 bg_normal;
    ThemeColorV4 bg_checked;
    ThemeColorV4 border_normal;
    ThemeColorV4 border_checked;
    ThemeColorV4 fg;
    ThemeColorV4 fg_secondary;
    ThemeColorV4 accent;
    ThemeColorV4 success;
    ThemeColorV4 warning;
    ThemeColorV4 danger;
    ButtonPaletteV4 accent_button;
    ButtonPaletteV4 danger_button;
};

ThemeTokens MakeTokens(wux::ElementTheme theme) {
    ThemeTokens t{};
    t.light = (theme == wux::ElementTheme::Light);
    t.transparent = { 0x00, 0x00, 0x00, 0x00 };
    // Single source of truth shared with the pure contrast tests.
    const ThemePaletteV4 p = t.light ? LightPaletteV4() : DarkPaletteV4();
    t.bg_normal = p.bg_normal;
    t.bg_checked = p.bg_checked;
    t.border_normal = p.border_normal;
    t.border_checked = p.border_checked;
    t.fg = p.fg;
    t.fg_secondary = p.fg_secondary;
    t.accent = p.accent;
    t.success = p.success;
    t.warning = p.warning;
    t.danger = p.danger;
    t.accent_button = p.accent_button;
    t.danger_button = p.danger_button;
    return t;
}

ButtonPaletteV4 ResolveButtonPalette(const ThemeTokens& t, const std::string& variant) {
    if (variant == "accent") return t.accent_button;
    if (variant == "danger") return t.danger_button;
    if (variant == "subtle") {
        return ButtonPaletteV4{
            t.transparent, t.transparent, t.fg,
            t.bg_checked, t.border_checked, t.fg,
        };
    }
    return ButtonPaletteV4{
        t.bg_normal, t.border_normal, t.fg,
        t.bg_checked, t.border_checked, t.fg,
    };
}

ThemeColorV4 ToneColor(const ThemeTokens& t, const std::string& tone) {
    if (tone == "secondary") return t.fg_secondary;
    if (tone == "accent") return t.accent;
    if (tone == "success") return t.success;
    if (tone == "warning") return t.warning;
    if (tone == "danger") return t.danger;
    return t.fg;
}

wuxm::SolidColorBrush Brush(const wui::Color& c) {
    return wuxm::SolidColorBrush(c);
}

wuxm::SolidColorBrush Brush(const ThemeColorV4& c) {
    return wuxm::SolidColorBrush(Argb(c.a, c.r, c.g, c.b));
}

winrt::hstring H(const std::string& s) {
    if (s.empty()) return winrt::hstring();
    return winrt::to_hstring(s);
}

// ---- safe waiting animation helpers (pure, shared with the unit tests) ----
unsigned WaitPhaseForTickMs(std::uint64_t tick_ms) {
    return WaitPhaseForTickV4(tick_ms);
}

std::string WaitMarkTextForPhase(unsigned phase) {
    return WaitMarkTextForPhaseV4(phase);
}

wuxm::FontFamily UiFont() {
    return wuxm::FontFamily(L"Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
}

wuxm::FontFamily IconFont() {
    return wuxm::FontFamily(L"Segoe Fluent Icons");
}

wuxc::Border MakeSurface() {
    wuxc::Border surface;
    surface.BorderThickness(wux::ThicknessHelper::FromUniformLength(1.0));
    surface.CornerRadius(wux::CornerRadiusHelper::FromUniformRadius(4.0));
    surface.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
    surface.VerticalAlignment(wux::VerticalAlignment::Stretch);
    surface.IsHitTestVisible(false);
    return surface;
}

void StyleHitButton(wuxc::Button& button, const wux::Thickness& padding) {
    button.Padding(padding);
    button.Background(Brush(Argb(0, 0, 0, 0)));
    button.BorderThickness(wux::ThicknessHelper::FromUniformLength(0.0));
    button.CornerRadius(wux::CornerRadiusHelper::FromUniformRadius(4.0));
    button.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
    button.VerticalAlignment(wux::VerticalAlignment::Stretch);
    button.HorizontalContentAlignment(wux::HorizontalAlignment::Center);
    button.VerticalContentAlignment(wux::VerticalAlignment::Center);
    button.MinWidth(0.0);
    button.MinHeight(0.0);
}

wuxc::FontIcon MakeGlyphIcon(double size) {
    wuxc::FontIcon glyph;
    glyph.FontFamily(IconFont());
    glyph.FontSize(size);
    glyph.HorizontalAlignment(wux::HorizontalAlignment::Center);
    glyph.VerticalAlignment(wux::VerticalAlignment::Center);
    glyph.Visibility(wux::Visibility::Collapsed);
    return glyph;
}

wuxc::TextBlock MakeButtonLabel(double size) {
    wuxc::TextBlock label;
    label.FontFamily(UiFont());
    label.FontSize(size);
    label.FontWeight(wut::FontWeights::SemiBold());
    label.TextAlignment(wux::TextAlignment::Center);
    label.TextWrapping(wux::TextWrapping::NoWrap);
    label.TextTrimming(wux::TextTrimming::CharacterEllipsis);
    label.MaxLines(1);
    label.VerticalAlignment(wux::VerticalAlignment::Center);
    label.Visibility(wux::Visibility::Collapsed);
    return label;
}

wuxc::TextBlock MakeWaitMark() {
    // ShellHost-safe waiting marker: the v2-proven TextBlock/FontIcon set only.
    // ProgressRing/Storyboard were avoided after a native ShellHost crash
    // during first primitive construction. The renderer tick updates only the
    // Text of this fixed-width mark (bullet, two, three, repeat), which gives a
    // lightweight pulse without touching templates, visual states or layout.
    wuxc::TextBlock mark;
    mark.Text(H(WaitMarkTextForPhase(0)));
    mark.FontFamily(UiFont());
    mark.FontSize(12.0);
    mark.TextAlignment(wux::TextAlignment::Center);
    mark.Width(16.0);
    mark.MinWidth(16.0);
    mark.IsHitTestVisible(false);
    mark.HorizontalAlignment(wux::HorizontalAlignment::Center);
    mark.VerticalAlignment(wux::VerticalAlignment::Center);
    mark.Visibility(wux::Visibility::Collapsed);
    return mark;
}

void SetAutomation(const wux::DependencyObject& element, const std::string& id,
                   const std::string& name, const std::string& help) {
    (void)help;
    if (!element) return;
    try {
        wuxa::AutomationProperties::SetAutomationId(element, H("WinControlBar.V4." + id));
        if (!name.empty()) wuxa::AutomationProperties::SetName(element, H(name));
    } catch (...) {
    }
}

// ===========================================================================
// Primitive implementation base
// ===========================================================================

class PrimitiveBase : public PrimitiveVisual {
public:
    PrimitiveBase(std::string kind, wux::ElementTheme theme, PrimitiveCallbacks callbacks)
        : m_kind(std::move(kind)), m_theme(theme), m_callbacks(std::move(callbacks)) {}

    ~PrimitiveBase() override {
        // Never revoke WinRT events from a destructor that may run off the UI
        // thread. dispose() does that explicitly; weak handlers are inert here.
        m_callbacks = {};
        m_unsubscribers.clear();
    }

    wux::UIElement Root() const override { return m_root; }
    const std::string& kind() const override { return m_kind; }
    bool valid() const override { return m_valid && !m_disposed; }

    void dispose() override {
        if (m_disposed) return;
        m_pending.reset();
        dispose_common();
    }

protected:
    void set_root(const wux::UIElement& root) { m_root = root; }

    void dispose_common() {
        if (m_disposed) return;
        m_disposed = true;
        m_callbacks = {};
        auto unsubs = std::move(m_unsubscribers);
        m_unsubscribers.clear();
        for (auto& fn : unsubs) {
            if (fn) {
                try {
                    fn();
                } catch (...) {
                }
            }
        }
    }

    ThemeTokens Tokens() const { return MakeTokens(m_theme); }

    std::string MakeOpId() {
        if (m_callbacks.make_op_id) {
            try {
                std::string id = m_callbacks.make_op_id();
                if (IsIdToken(id)) return id;
            } catch (...) {
            }
        }
        return BuiltinOpId();
    }

    std::string MakeGestureId() {
        if (m_callbacks.make_gesture_id) {
            try {
                std::string id = m_callbacks.make_gesture_id();
                if (IsIdToken(id)) return id;
            } catch (...) {
            }
        }
        return BuiltinGestureId();
    }

    void EmitEvent(PrimitiveEvent ev) {
        if (m_disposed) return;
        auto callback = m_callbacks.on_event;
        if (!callback) return;
        try {
            callback(ev);
        } catch (...) {
        }
    }

    std::string m_kind;
    wux::ElementTheme m_theme = wux::ElementTheme::Dark;
    PrimitiveCallbacks m_callbacks;
    wux::UIElement m_root{ nullptr };
    std::string m_item_id;
    bool m_valid = false;
    bool m_offline = false;
    bool m_disposed = false;
    std::optional<PendingV4> m_pending;
    std::vector<std::function<void()>> m_unsubscribers;
};

// ===========================================================================
// v4.button / v4.state_button
// ===========================================================================

class ButtonVisual final : public PrimitiveBase {
public:
    ButtonVisual(const ItemV4& item, wux::ElementTheme theme, PrimitiveCallbacks callbacks)
        : PrimitiveBase(item.kind, theme, std::move(callbacks)),
          m_is_state(item.kind == "v4.state_button") {
        m_grid.MinWidth(44.0);
        m_grid.MinHeight(32.0);
        m_grid.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
        m_grid.VerticalAlignment(wux::VerticalAlignment::Stretch);

        m_surface = MakeSurface();
        wuxc::Grid::SetRow(m_surface, 0);
        m_grid.Children().Append(m_surface);

        m_button = wuxc::Button();
        StyleHitButton(m_button, wux::ThicknessHelper::FromLengths(10.0, 6.0, 10.0, 6.0));
        m_button.MinWidth(44.0);
        m_button.MinHeight(32.0);
        m_button.Foreground(Brush(MakeTokens(theme).fg));

        m_content.Orientation(wuxc::Orientation::Horizontal);
        m_content.Spacing(6.0);
        m_content.HorizontalAlignment(wux::HorizontalAlignment::Center);
        m_content.VerticalAlignment(wux::VerticalAlignment::Center);
        m_ring = MakeWaitMark();
        m_glyph = MakeGlyphIcon(16.0);
        m_label = MakeButtonLabel(13.0);
        m_content.Children().Append(m_ring);
        m_content.Children().Append(m_glyph);
        m_content.Children().Append(m_label);
        m_button.Content(m_content);
        wuxc::Grid::SetRow(m_button, 0);
        m_grid.Children().Append(m_button);

        set_root(m_grid);
    }

    void wire(const std::shared_ptr<ButtonVisual>& self) {
        std::weak_ptr<ButtonVisual> weak = self;
        auto token = m_button.Click([weak](wf::IInspectable const&,
                                           wux::RoutedEventArgs const&) {
            if (auto s = weak.lock()) s->OnClick();
        });
        m_unsubscribers.emplace_back([button = m_button, token]() {
            try {
                button.Click(token);
            } catch (...) {
            }
        });
    }

    void update(const ItemV4& item) override {
        if (m_disposed) return;
        if (item.kind != m_kind) {
            FailClosed();
            return;
        }
        Props parsed;
        if (!ParseProps(m_kind, item.props_json, &parsed)) {
            FailClosed();
            return;
        }
        if (m_valid && item.id != m_item_id) {
            m_pending.reset();
        }
        m_item_id = item.id;
        m_props = std::move(parsed);
        m_valid = true;
        if (!m_props.visible || !m_props.enabled || m_props.busy || m_offline) {
            m_pending.reset();
        }
        Refresh();
    }

    void set_offline(bool offline) override {
        if (m_disposed) return;
        m_offline = offline;
        if (offline) m_pending.reset();
        Refresh();
    }

    void set_pending(const std::optional<PendingV4>& pending) override {
        if (m_disposed) return;
        std::optional<PendingV4> next;
        if (pending && PendingAllowed() && AcceptsPendingType(pending->type)) {
            next = pending;
        }
        m_pending = std::move(next);
        Refresh();
    }

    void set_wait_phase(unsigned phase) override {
        if (m_disposed || !m_valid) return;
        if (!(m_props.busy || m_pending.has_value())) return;
        if (m_wait_phase == phase) return;
        m_wait_phase = phase;
        try {
            m_ring.Text(H(WaitMarkTextForPhase(phase)));
        } catch (...) {
        }
    }

    void dispose() override {
        if (m_disposed) return;
        m_pending.reset();
        try {
            if (m_button) m_button.IsEnabled(false);
            if (m_ring) m_ring.Visibility(wux::Visibility::Collapsed);
        } catch (...) {
        }
        dispose_common();
    }

private:
    bool AcceptsPendingType(const std::string& type) const {
        if (m_is_state) return type == "toggle" || type == "click";
        return type == "click";
    }

    bool PendingAllowed() const {
        return m_valid && !m_disposed && m_props.visible && m_props.enabled &&
               !m_props.busy && !m_offline;
    }

    bool CanClick() const {
        return PendingAllowed() && !m_pending.has_value();
    }

    void FailClosed() {
        m_valid = false;
        m_pending.reset();
        try {
            if (m_root) m_root.Visibility(wux::Visibility::Collapsed);
            if (m_button) m_button.IsEnabled(false);
            if (m_ring) m_ring.Visibility(wux::Visibility::Collapsed);
        } catch (...) {
        }
    }

    void OnClick() {
        if (m_disposed || !CanClick()) return;
        if (!m_is_state) {
            PrimitiveEvent ev;
            ev.type = PrimitiveEventType::Click;
            ev.item_id = m_item_id;
            ev.op_id = MakeOpId();
            EmitEvent(std::move(ev));
            return;
        }
        PrimitiveEvent ev;
        ev.type = PrimitiveEventType::Toggle;
        ev.item_id = m_item_id;
        ev.op_id = MakeOpId();
        ev.bool_value = !m_props.checked; // desired target only; never optimistic
        EmitEvent(std::move(ev));
    }

    void Refresh() {
        if (!m_root || !m_surface || !m_button) return;
        if (!m_valid) {
            m_root.Visibility(wux::Visibility::Collapsed);
            m_button.IsEnabled(false);
            m_ring.Visibility(wux::Visibility::Collapsed);
            return;
        }
        try {
            m_root.Visibility(m_props.visible ? wux::Visibility::Visible
                                              : wux::Visibility::Collapsed);
            m_root.Opacity((m_offline || !m_props.enabled) ? 0.5 : 1.0);

            const ThemeTokens tokens = Tokens();
            const bool checked = m_is_state && m_props.checked;
            const auto pal = ResolveButtonPalette(tokens, m_props.variant);
            const auto bg = checked ? pal.bg_checked : pal.bg_normal;
            const auto border = checked ? pal.border_checked : pal.border_normal;
            const auto fg = checked ? pal.fg_checked : pal.fg_normal;

            m_surface.Background(Brush(bg));
            m_surface.BorderBrush(Brush(border));
            m_surface.BorderThickness(wux::ThicknessHelper::FromUniformLength(1.0));
            m_surface.CornerRadius(wux::CornerRadiusHelper::FromUniformRadius(4.0));

            m_button.Background(Brush(tokens.transparent));
            m_button.Foreground(Brush(fg));
            m_glyph.Foreground(Brush(fg));
            m_label.Foreground(Brush(fg));
            m_ring.Foreground(Brush(fg));

            const bool waiting = m_props.busy || m_pending.has_value();
            if (m_props.has_glyph) {
                m_glyph.Glyph(H(m_props.glyph));
                m_glyph.Visibility((!waiting) ? wux::Visibility::Visible
                                              : wux::Visibility::Collapsed);
            } else {
                m_glyph.Glyph(winrt::hstring());
                m_glyph.Visibility(wux::Visibility::Collapsed);
            }
            if (m_props.has_label) {
                m_label.Text(H(m_props.label));
                m_label.Visibility(wux::Visibility::Visible);
            } else {
                m_label.Text(winrt::hstring());
                m_label.Visibility(wux::Visibility::Collapsed);
            }
            m_ring.Visibility(waiting ? wux::Visibility::Visible
                                      : wux::Visibility::Collapsed);
            if (!waiting) {
                m_wait_phase = 0xFFFFFFFFu;
            } else if (m_wait_phase == 0xFFFFFFFFu) {
                m_ring.Text(H(WaitMarkTextForPhase(0)));
            }

            m_button.IsEnabled(CanClick());

            std::string autoName = m_props.automation_name;
            if (autoName.empty()) autoName = m_props.has_label ? m_props.label : m_item_id;
            SetAutomation(m_button, m_item_id, autoName, m_props.status_text);
        } catch (...) {
            FailClosed();
        }
    }

    bool m_is_state = false;
    Props m_props;
    wuxc::Grid m_grid;
    wuxc::Border m_surface;
    wuxc::Button m_button;
    wuxc::StackPanel m_content;
    wuxc::FontIcon m_glyph;
    wuxc::TextBlock m_label;
    wuxc::TextBlock m_ring;
    unsigned m_wait_phase = 0xFFFFFFFFu;
};

// ===========================================================================
// v4.split_state_button
// ===========================================================================

class SplitVisual final : public PrimitiveBase {
public:
    SplitVisual(const ItemV4& item, wux::ElementTheme theme, PrimitiveCallbacks callbacks,
                PrimitiveCreateOptions options)
        : PrimitiveBase(item.kind, theme, std::move(callbacks)),
          m_main_click(options.split_main_action == SplitMainAction::Click) {
        m_grid.MinWidth(84.0);
        m_grid.MinHeight(32.0);
        m_grid.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
        m_grid.VerticalAlignment(wux::VerticalAlignment::Stretch);
        wuxc::ColumnDefinition mainCol;
        mainCol.Width(wux::GridLengthHelper::FromValueAndType(1.0, wux::GridUnitType::Star));
        wuxc::ColumnDefinition moreCol;
        moreCol.Width(wux::GridLengthHelper::FromValueAndType(30.0, wux::GridUnitType::Pixel));
        m_grid.ColumnDefinitions().Append(mainCol);
        m_grid.ColumnDefinitions().Append(moreCol);

        m_surface = MakeSurface();
        wuxc::Grid::SetColumnSpan(m_surface, 2);
        m_grid.Children().Append(m_surface);

        m_divider.Width(1.0);
        m_divider.HorizontalAlignment(wux::HorizontalAlignment::Left);
        m_divider.VerticalAlignment(wux::VerticalAlignment::Stretch);
        m_divider.Margin(wux::ThicknessHelper::FromLengths(0.0, 6.0, 0.0, 6.0));
        m_divider.IsHitTestVisible(false);
        wuxc::Grid::SetColumn(m_divider, 1);
        m_grid.Children().Append(m_divider);

        m_mainButton = wuxc::Button();
        StyleHitButton(m_mainButton,
                       wux::ThicknessHelper::FromLengths(10.0, 6.0, 10.0, 6.0));
        m_mainButton.MinWidth(54.0);
        m_mainButton.MinHeight(32.0);
        m_mainButton.Foreground(Brush(MakeTokens(theme).fg));
        m_mainContent.Orientation(wuxc::Orientation::Horizontal);
        m_mainContent.Spacing(6.0);
        m_mainContent.HorizontalAlignment(wux::HorizontalAlignment::Center);
        m_mainContent.VerticalAlignment(wux::VerticalAlignment::Center);
        m_mainRing = MakeWaitMark();
        m_mainGlyph = MakeGlyphIcon(16.0);
        m_mainLabel = MakeButtonLabel(13.0);
        m_mainContent.Children().Append(m_mainRing);
        m_mainContent.Children().Append(m_mainGlyph);
        m_mainContent.Children().Append(m_mainLabel);
        m_mainButton.Content(m_mainContent);
        wuxc::Grid::SetColumn(m_mainButton, 0);
        m_grid.Children().Append(m_mainButton);

        m_moreButton = wuxc::Button();
        StyleHitButton(m_moreButton, wux::ThicknessHelper::FromUniformLength(0.0));
        m_moreButton.MinWidth(30.0);
        m_moreButton.MinHeight(32.0);
        m_moreButton.Foreground(Brush(MakeTokens(theme).fg));
        m_moreContent.Orientation(wuxc::Orientation::Horizontal);
        m_moreContent.HorizontalAlignment(wux::HorizontalAlignment::Center);
        m_moreContent.VerticalAlignment(wux::VerticalAlignment::Center);
        m_moreRing = MakeWaitMark();
        m_moreGlyph = MakeGlyphIcon(12.0);
        m_moreContent.Children().Append(m_moreRing);
        m_moreContent.Children().Append(m_moreGlyph);
        m_moreButton.Content(m_moreContent);
        wuxc::Grid::SetColumn(m_moreButton, 1);
        m_grid.Children().Append(m_moreButton);

        set_root(m_grid);
    }

    void wire(const std::shared_ptr<SplitVisual>& self) {
        std::weak_ptr<SplitVisual> weak = self;
        auto mainToken = m_mainButton.Click([weak](wf::IInspectable const&,
                                                   wux::RoutedEventArgs const&) {
            if (auto s = weak.lock()) s->OnMainClick();
        });
        m_unsubscribers.emplace_back([button = m_mainButton, mainToken]() {
            try {
                button.Click(mainToken);
            } catch (...) {
            }
        });
        auto moreToken = m_moreButton.Click([weak](wf::IInspectable const&,
                                                   wux::RoutedEventArgs const&) {
            if (auto s = weak.lock()) s->OnMoreClick();
        });
        m_unsubscribers.emplace_back([button = m_moreButton, moreToken]() {
            try {
                button.Click(moreToken);
            } catch (...) {
            }
        });
    }

    void update(const ItemV4& item) override {
        if (m_disposed) return;
        if (item.kind != m_kind) {
            FailClosed();
            return;
        }
        Props parsed;
        if (!ParseProps(m_kind, item.props_json, &parsed)) {
            FailClosed();
            return;
        }
        if (m_valid && item.id != m_item_id) {
            m_pending.reset();
            m_morePending.reset();
        }
        m_item_id = item.id;
        m_props = std::move(parsed);
        m_valid = true;
        if (!m_props.visible || !m_props.enabled || m_offline) {
            m_pending.reset();
            m_morePending.reset();
        } else {
            if (m_props.busy) m_pending.reset();
            if (!m_props.more_enabled) m_morePending.reset();
        }
        Refresh();
    }

    void set_offline(bool offline) override {
        if (m_disposed) return;
        m_offline = offline;
        if (offline) {
            m_pending.reset();
            m_morePending.reset();
        }
        Refresh();
    }

    void set_pending(const std::optional<PendingV4>& pending) override {
        if (m_disposed) return;
        std::optional<PendingV4> next;
        if (pending && PendingAllowed()) {
            if (PendingIsMain(*pending)) {
                next = pending;
            }
        }
        m_pending = std::move(next);
        Refresh();
    }

    void set_more_pending(const std::optional<PendingV4>& pending) override {
        if (m_disposed) return;
        std::optional<PendingV4> next;
        if (pending && MorePendingAllowed() && PendingIsMore(*pending)) {
            next = pending;
        }
        m_morePending = std::move(next);
        Refresh();
    }

    void set_wait_phase(unsigned phase) override {
        if (m_disposed || !m_valid) return;
        try {
            if (m_props.busy || PendingMainActive()) {
                if (m_main_wait_phase != phase) {
                    m_main_wait_phase = phase;
                    m_mainRing.Text(H(WaitMarkTextForPhase(phase)));
                }
            }
            if (PendingMoreActive() && m_props.more_enabled && m_more_wait_phase != phase) {
                m_more_wait_phase = phase;
                m_moreRing.Text(H(WaitMarkTextForPhase(phase)));
            }
        } catch (...) {
        }
    }

    void dispose() override {
        if (m_disposed) return;
        m_pending.reset();
        m_morePending.reset();
        try {
            if (m_mainButton) m_mainButton.IsEnabled(false);
            if (m_moreButton) m_moreButton.IsEnabled(false);
            if (m_mainRing) m_mainRing.Visibility(wux::Visibility::Collapsed);
            if (m_moreRing) m_moreRing.Visibility(wux::Visibility::Collapsed);
        } catch (...) {
        }
        dispose_common();
    }

private:
    static bool PendingIsMain(const PendingV4& p) {
        return p.type == "toggle" || p.type == "click";
    }
    static bool PendingIsMore(const PendingV4& p) { return p.type == "more"; }

    bool PendingAllowed() const {
        return m_valid && !m_disposed && m_props.visible && m_props.enabled &&
               !m_props.busy && !m_offline;
    }

    // The secondary region is independent of main-region busy/pending.
    bool MorePendingAllowed() const {
        return m_valid && !m_disposed && m_props.visible && m_props.enabled &&
               m_props.more_enabled && !m_offline;
    }

    bool PendingMainActive() const {
        return m_pending.has_value() && PendingIsMain(*m_pending);
    }

    bool PendingMoreActive() const {
        return m_morePending.has_value() && PendingIsMore(*m_morePending);
    }

    bool CanMainClick() const {
        return PendingAllowed() && !PendingMainActive();
    }

    bool CanMoreClick() const {
        return MorePendingAllowed() && !PendingMoreActive();
    }

    void FailClosed() {
        m_valid = false;
        m_pending.reset();
        m_morePending.reset();
        try {
            if (m_root) m_root.Visibility(wux::Visibility::Collapsed);
            if (m_mainButton) m_mainButton.IsEnabled(false);
            if (m_moreButton) m_moreButton.IsEnabled(false);
            if (m_mainRing) m_mainRing.Visibility(wux::Visibility::Collapsed);
            if (m_moreRing) m_moreRing.Visibility(wux::Visibility::Collapsed);
        } catch (...) {
        }
    }

    void OnMainClick() {
        if (m_disposed || !CanMainClick()) return;
        PrimitiveEvent ev;
        ev.type = m_main_click ? PrimitiveEventType::Click : PrimitiveEventType::Toggle;
        ev.item_id = m_item_id;
        ev.op_id = MakeOpId();
        if (!m_main_click) ev.bool_value = !m_props.checked; // desired target only
        EmitEvent(std::move(ev));
    }

    void OnMoreClick() {
        if (m_disposed || !CanMoreClick()) return;
        PrimitiveEvent ev;
        ev.type = PrimitiveEventType::More;
        ev.item_id = m_item_id;
        ev.op_id = MakeOpId();
        EmitEvent(std::move(ev));
    }

    void Refresh() {
        if (!m_root || !m_surface || !m_mainButton || !m_moreButton) return;
        if (!m_valid) {
            m_root.Visibility(wux::Visibility::Collapsed);
            m_mainButton.IsEnabled(false);
            m_moreButton.IsEnabled(false);
            m_mainRing.Visibility(wux::Visibility::Collapsed);
            m_moreRing.Visibility(wux::Visibility::Collapsed);
            return;
        }
        try {
            m_root.Visibility(m_props.visible ? wux::Visibility::Visible
                                              : wux::Visibility::Collapsed);
            m_root.Opacity((m_offline || !m_props.enabled) ? 0.5 : 1.0);

            const ThemeTokens tokens = Tokens();
            const bool checked = m_props.checked;
            const auto pal = ResolveButtonPalette(tokens, m_props.variant);
            const auto bg = checked ? pal.bg_checked : pal.bg_normal;
            const auto border = checked ? pal.border_checked : pal.border_normal;
            const auto fg = checked ? pal.fg_checked : pal.fg_normal;

            m_surface.Background(Brush(bg));
            m_surface.BorderBrush(Brush(border));
            m_surface.BorderThickness(wux::ThicknessHelper::FromUniformLength(1.0));
            m_surface.CornerRadius(wux::CornerRadiusHelper::FromUniformRadius(4.0));
            m_divider.Background(Brush(border));
            m_divider.Opacity(0.9);

            m_mainButton.Background(Brush(tokens.transparent));
            m_moreButton.Background(Brush(tokens.transparent));
            m_mainButton.Foreground(Brush(fg));
            m_moreButton.Foreground(Brush(fg));
            m_mainGlyph.Foreground(Brush(fg));
            m_mainLabel.Foreground(Brush(fg));
            m_mainRing.Foreground(Brush(fg));
            m_moreGlyph.Foreground(Brush(fg));
            m_moreRing.Foreground(Brush(fg));

            const bool mainWaiting = m_props.busy || PendingMainActive();
            const bool moreWaiting = PendingMoreActive() && m_props.more_enabled;
            if (m_props.has_glyph) {
                m_mainGlyph.Glyph(H(m_props.glyph));
                m_mainGlyph.Visibility((!mainWaiting) ? wux::Visibility::Visible
                                                      : wux::Visibility::Collapsed);
            } else {
                m_mainGlyph.Glyph(winrt::hstring());
                m_mainGlyph.Visibility(wux::Visibility::Collapsed);
            }
            if (m_props.has_label) {
                m_mainLabel.Text(H(m_props.label));
                m_mainLabel.Visibility(wux::Visibility::Visible);
            } else {
                m_mainLabel.Text(winrt::hstring());
                m_mainLabel.Visibility(wux::Visibility::Collapsed);
            }
            m_mainRing.Visibility(mainWaiting ? wux::Visibility::Visible
                                              : wux::Visibility::Collapsed);

            m_moreGlyph.Glyph(H(m_props.more_glyph));
            m_moreGlyph.Visibility((!moreWaiting) ? wux::Visibility::Visible
                                                  : wux::Visibility::Collapsed);
            m_moreRing.Visibility(moreWaiting ? wux::Visibility::Visible
                                              : wux::Visibility::Collapsed);
            const double moreChromeOpacity = m_props.more_enabled ? 1.0 : 0.5;
            m_moreGlyph.Opacity(moreChromeOpacity);
            m_moreRing.Opacity(moreChromeOpacity);
            if (!mainWaiting) {
                m_main_wait_phase = 0xFFFFFFFFu;
            } else if (m_main_wait_phase == 0xFFFFFFFFu) {
                m_mainRing.Text(H(WaitMarkTextForPhase(0)));
            }
            if (!moreWaiting) {
                m_more_wait_phase = 0xFFFFFFFFu;
            } else if (m_more_wait_phase == 0xFFFFFFFFu) {
                m_moreRing.Text(H(WaitMarkTextForPhase(0)));
            }

            // Main and more are deliberately independent: model `busy` and a
            // main pending state never disable an enabled secondary region.
            m_mainButton.IsEnabled(CanMainClick());
            m_moreButton.IsEnabled(CanMoreClick());

            std::string autoName = m_props.automation_name;
            if (autoName.empty()) autoName = m_props.has_label ? m_props.label : m_item_id;
            SetAutomation(m_mainButton, m_item_id, autoName, m_props.status_text);
            SetAutomation(m_moreButton, m_item_id + ".more", autoName + " more",
                          m_props.status_text);
        } catch (...) {
            FailClosed();
        }
    }

    bool m_main_click = false;
    Props m_props;
    wuxc::Grid m_grid;
    wuxc::Border m_surface;
    wuxc::Border m_divider;
    wuxc::Button m_mainButton;
    wuxc::Button m_moreButton;
    wuxc::StackPanel m_mainContent;
    wuxc::StackPanel m_moreContent;
    wuxc::FontIcon m_mainGlyph;
    wuxc::TextBlock m_mainLabel;
    wuxc::TextBlock m_mainRing;
    wuxc::FontIcon m_moreGlyph;
    wuxc::TextBlock m_moreRing;
    std::optional<PendingV4> m_morePending;
    unsigned m_main_wait_phase = 0xFFFFFFFFu;
    unsigned m_more_wait_phase = 0xFFFFFFFFu;
};

// ===========================================================================
// v4.slider_trailing_button
// ===========================================================================

class TrailingVisual final : public PrimitiveBase {
public:
    TrailingVisual(const ItemV4& item, wux::ElementTheme theme, PrimitiveCallbacks callbacks)
        : PrimitiveBase(item.kind, theme, std::move(callbacks)) {
        m_grid.Width(32.0);
        m_grid.Height(32.0);
        m_grid.MinWidth(32.0);
        m_grid.MinHeight(32.0);
        m_grid.HorizontalAlignment(wux::HorizontalAlignment::Center);
        m_grid.VerticalAlignment(wux::VerticalAlignment::Center);

        m_surface = MakeSurface();
        m_grid.Children().Append(m_surface);

        m_button = wuxc::Button();
        StyleHitButton(m_button, wux::ThicknessHelper::FromUniformLength(0.0));
        m_button.Foreground(Brush(MakeTokens(theme).fg));

        m_content.HorizontalAlignment(wux::HorizontalAlignment::Center);
        m_content.VerticalAlignment(wux::VerticalAlignment::Center);
        m_ring = MakeWaitMark();
        m_glyph = MakeGlyphIcon(16.0);
        m_content.Children().Append(m_ring);
        m_content.Children().Append(m_glyph);
        m_button.Content(m_content);
        m_grid.Children().Append(m_button);

        set_root(m_grid);
    }

    void wire(const std::shared_ptr<TrailingVisual>& self) {
        std::weak_ptr<TrailingVisual> weak = self;
        auto token = m_button.Click([weak](wf::IInspectable const&,
                                           wux::RoutedEventArgs const&) {
            if (auto s = weak.lock()) s->OnClick();
        });
        m_unsubscribers.emplace_back([button = m_button, token]() {
            try {
                button.Click(token);
            } catch (...) {
            }
        });
    }

    void update(const ItemV4& item) override {
        if (m_disposed) return;
        if (item.kind != m_kind) {
            FailClosed();
            return;
        }
        Props parsed;
        if (!ParseProps(m_kind, item.props_json, &parsed)) {
            FailClosed();
            return;
        }
        if (m_valid && item.id != m_item_id) {
            m_pending.reset();
        }
        m_item_id = item.id;
        m_props = std::move(parsed);
        m_valid = true;
        if (m_pending && m_pending->type != ExpectedPendingType()) m_pending.reset();
        if (!m_props.visible || !m_props.enabled || m_offline) m_pending.reset();
        Refresh();
    }

    void set_offline(bool offline) override {
        if (m_disposed) return;
        m_offline = offline;
        if (offline) m_pending.reset();
        Refresh();
    }

    void set_pending(const std::optional<PendingV4>& pending) override {
        if (m_disposed) return;
        std::optional<PendingV4> next;
        if (pending && PendingAllowed() && pending->type == ExpectedPendingType()) {
            next = pending;
        }
        m_pending = std::move(next);
        Refresh();
    }

    void set_wait_phase(unsigned phase) override {
        if (m_disposed || !m_valid || !m_pending.has_value()) return;
        if (m_wait_phase == phase) return;
        m_wait_phase = phase;
        try {
            m_ring.Text(H(WaitMarkTextForPhase(phase)));
        } catch (...) {
        }
    }

    void dispose() override {
        if (m_disposed) return;
        m_pending.reset();
        try {
            if (m_button) m_button.IsEnabled(false);
            if (m_ring) m_ring.Visibility(wux::Visibility::Collapsed);
        } catch (...) {
        }
        dispose_common();
    }

private:
    bool IsToggleMode() const { return m_props.mode == "toggle"; }

    std::string ExpectedPendingType() const {
        return IsToggleMode() ? std::string("toggle") : std::string("click");
    }

    bool PendingAllowed() const {
        return m_valid && !m_disposed && m_props.visible && m_props.enabled && !m_offline;
    }

    bool CanClick() const {
        return PendingAllowed() && !m_pending.has_value();
    }

    void FailClosed() {
        m_valid = false;
        m_pending.reset();
        try {
            if (m_root) m_root.Visibility(wux::Visibility::Collapsed);
            if (m_button) m_button.IsEnabled(false);
            if (m_ring) m_ring.Visibility(wux::Visibility::Collapsed);
        } catch (...) {
        }
    }

    void OnClick() {
        if (m_disposed || !CanClick()) return;
        PrimitiveEvent ev;
        ev.item_id = m_item_id;
        ev.op_id = MakeOpId();
        if (IsToggleMode()) {
            ev.type = PrimitiveEventType::Toggle;
            ev.bool_value = !m_props.checked; // desired target only
        } else {
            ev.type = PrimitiveEventType::Click;
        }
        EmitEvent(std::move(ev));
    }

    void Refresh() {
        if (!m_root || !m_surface || !m_button) return;
        if (!m_valid) {
            m_root.Visibility(wux::Visibility::Collapsed);
            m_button.IsEnabled(false);
            m_ring.Visibility(wux::Visibility::Collapsed);
            return;
        }
        try {
            m_root.Visibility(m_props.visible ? wux::Visibility::Visible
                                              : wux::Visibility::Collapsed);
            m_root.Opacity((m_offline || !m_props.enabled) ? 0.5 : 1.0);

            const ThemeTokens tokens = Tokens();
            const auto pal = ResolveButtonPalette(tokens, "standard");
            const bool checked = IsToggleMode() && m_props.checked;
            const auto bg = checked ? pal.bg_checked : pal.bg_normal;
            const auto border = checked ? pal.border_checked : pal.border_normal;
            const auto fg = checked ? pal.fg_checked : pal.fg_normal;

            m_surface.Background(Brush(bg));
            m_surface.BorderBrush(Brush(border));
            m_surface.BorderThickness(wux::ThicknessHelper::FromUniformLength(1.0));
            m_surface.CornerRadius(wux::CornerRadiusHelper::FromUniformRadius(4.0));

            m_button.Background(Brush(tokens.transparent));
            m_button.Foreground(Brush(fg));
            m_glyph.Foreground(Brush(fg));
            m_ring.Foreground(Brush(fg));

            const bool waiting = m_pending.has_value();
            m_glyph.Glyph(H(m_props.glyph));
            m_glyph.Visibility((!waiting) ? wux::Visibility::Visible
                                          : wux::Visibility::Collapsed);
            m_ring.Visibility(waiting ? wux::Visibility::Visible
                                      : wux::Visibility::Collapsed);
            if (!waiting) {
                m_wait_phase = 0xFFFFFFFFu;
            } else if (m_wait_phase == 0xFFFFFFFFu) {
                m_ring.Text(H(WaitMarkTextForPhase(0)));
            }
            m_button.IsEnabled(CanClick());

            std::string autoName = m_props.automation_name;
            if (autoName.empty()) autoName = m_item_id;
            SetAutomation(m_button, m_item_id, autoName, m_props.status_text);
        } catch (...) {
            FailClosed();
        }
    }

    Props m_props;
    wuxc::Grid m_grid;
    wuxc::Border m_surface;
    wuxc::Button m_button;
    wuxc::Grid m_content;
    wuxc::FontIcon m_glyph;
    wuxc::TextBlock m_ring;
    unsigned m_wait_phase = 0xFFFFFFFFu;
};

// ===========================================================================
// v4.icon
// ===========================================================================

double IconSizeFor(const std::string& size) {
    if (size == "small") return 12.0;
    if (size == "large") return 20.0;
    return 16.0;
}

class IconVisual final : public PrimitiveBase {
public:
    IconVisual(const ItemV4& item, wux::ElementTheme theme, PrimitiveCallbacks callbacks)
        : PrimitiveBase(item.kind, theme, std::move(callbacks)) {
        m_icon.FontFamily(IconFont());
        m_icon.IsHitTestVisible(false);
        m_icon.HorizontalAlignment(wux::HorizontalAlignment::Center);
        m_icon.VerticalAlignment(wux::VerticalAlignment::Center);
        set_root(m_icon);
    }

    void update(const ItemV4& item) override {
        if (m_disposed) return;
        if (item.kind != m_kind) {
            FailClosed();
            return;
        }
        Props parsed;
        if (!ParseProps(m_kind, item.props_json, &parsed)) {
            FailClosed();
            return;
        }
        m_item_id = item.id;
        m_props = std::move(parsed);
        m_valid = true;
        Refresh();
    }

    void set_offline(bool offline) override {
        if (m_disposed) return;
        m_offline = offline;
        Refresh();
    }

    void set_pending(const std::optional<PendingV4>&) override {}

    void dispose() override {
        dispose_common();
    }

private:
    void FailClosed() {
        m_valid = false;
        try {
            if (m_icon) m_icon.Visibility(wux::Visibility::Collapsed);
        } catch (...) {
        }
    }

    void Refresh() {
        if (!m_icon) return;
        if (!m_valid) {
            m_icon.Visibility(wux::Visibility::Collapsed);
            return;
        }
        try {
            const ThemeTokens tokens = Tokens();
            m_icon.Visibility(m_props.visible ? wux::Visibility::Visible
                                              : wux::Visibility::Collapsed);
            m_icon.Opacity(m_offline ? 0.5 : 1.0);
            m_icon.Glyph(H(m_props.glyph));
            m_icon.FontSize(IconSizeFor(m_props.icon_size));
            m_icon.Foreground(Brush(ToneColor(tokens, m_props.tone)));
            std::string autoName = m_props.automation_name;
            if (autoName.empty()) autoName = m_item_id;
            SetAutomation(m_icon, m_item_id, autoName, std::string());
        } catch (...) {
            FailClosed();
        }
    }

    Props m_props;
    wuxc::FontIcon m_icon;
};

// ===========================================================================
// v4.text
// ===========================================================================

class TextVisual final : public PrimitiveBase {
public:
    TextVisual(const ItemV4& item, wux::ElementTheme theme, PrimitiveCallbacks callbacks)
        : PrimitiveBase(item.kind, theme, std::move(callbacks)) {
        m_text.FontFamily(UiFont());
        m_text.IsHitTestVisible(false);
        m_text.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
        m_text.VerticalAlignment(wux::VerticalAlignment::Center);
        m_text.TextTrimming(wux::TextTrimming::CharacterEllipsis);
        set_root(m_text);
    }

    void update(const ItemV4& item) override {
        if (m_disposed) return;
        if (item.kind != m_kind) {
            FailClosed();
            return;
        }
        Props parsed;
        if (!ParseProps(m_kind, item.props_json, &parsed)) {
            FailClosed();
            return;
        }
        m_item_id = item.id;
        m_props = std::move(parsed);
        m_valid = true;
        Refresh();
    }

    void set_offline(bool offline) override {
        if (m_disposed) return;
        m_offline = offline;
        Refresh();
    }

    void set_pending(const std::optional<PendingV4>&) override {}

    void dispose() override {
        dispose_common();
    }

private:
    static void TypographyFor(const std::string& typography, double* size,
                              wut::FontWeight* weight) {
        if (typography == "title") {
            *size = 15.0;
            *weight = wut::FontWeights::SemiBold();
        } else if (typography == "caption") {
            *size = 11.0;
            *weight = wut::FontWeights::Normal();
        } else if (typography == "value") {
            *size = 13.0;
            *weight = wut::FontWeights::SemiBold();
        } else {
            *size = 13.0;
            *weight = wut::FontWeights::Normal();
        }
    }

    void FailClosed() {
        m_valid = false;
        try {
            if (m_text) m_text.Visibility(wux::Visibility::Collapsed);
        } catch (...) {
        }
    }

    void Refresh() {
        if (!m_text) return;
        if (!m_valid) {
            m_text.Visibility(wux::Visibility::Collapsed);
            return;
        }
        try {
            const ThemeTokens tokens = Tokens();
            m_text.Visibility(m_props.visible ? wux::Visibility::Visible
                                              : wux::Visibility::Collapsed);
            m_text.Opacity(m_offline ? 0.5 : 1.0);
            m_text.Text(H(m_props.text));
            m_text.Foreground(Brush(ToneColor(tokens, m_props.tone)));
            const int lines = std::clamp(m_props.max_lines, 1, 3);
            double fontSize = 13.0;
            wut::FontWeight weight = wut::FontWeights::Normal();
            TypographyFor(m_props.typography, &fontSize, &weight);
            m_text.FontSize(fontSize);
            m_text.FontWeight(weight);
            m_text.MaxLines(lines);
            m_text.TextWrapping(lines > 1 ? wux::TextWrapping::Wrap
                                          : wux::TextWrapping::NoWrap);
            m_text.TextTrimming(wux::TextTrimming::CharacterEllipsis);
            std::string autoName = m_props.automation_name;
            if (autoName.empty()) autoName = m_props.text.empty() ? m_item_id : m_props.text;
            SetAutomation(m_text, m_item_id, autoName, std::string());
        } catch (...) {
            FailClosed();
        }
    }

    Props m_props;
    wuxc::TextBlock m_text;
};

// ===========================================================================
// Slider helpers
// ===========================================================================

double QuantizeValue(double min, double max, double step, double raw) {
    if (!std::isfinite(min) || !std::isfinite(max) || !std::isfinite(step) ||
        !(step > 0.0) || !(min < max)) {
        return std::isfinite(raw) ? raw : 0.0;
    }
    if (!std::isfinite(raw)) raw = min;
    const double clamped = std::clamp(raw, min, max);
    const long double ratio = (static_cast<long double>(clamped) -
                               static_cast<long double>(min)) /
                              static_cast<long double>(step);
    if (!std::isfinite(ratio)) return clamped;
    long double q = static_cast<long double>(min) +
                    std::round(ratio) * static_cast<long double>(step);
    if (q < static_cast<long double>(min)) q = static_cast<long double>(min);
    if (q > static_cast<long double>(max)) q = static_cast<long double>(max);
    const double out = static_cast<double>(q);
    if (!std::isfinite(out)) return clamped;
    return std::clamp(out, min, max);
}

int DecimalsFor(double x) {
    for (int d = 0; d <= 9; ++d) {
        const double scale = std::pow(10.0, d);
        const double scaled = x * scale;
        if (!std::isfinite(scaled) || std::fabs(scaled) > 9.0e15) break;
        const double rounded = std::round(scaled) / scale;
        if (std::fabs(rounded - x) <= 1e-9 * (std::max)(1.0, std::fabs(x))) return d;
    }
    return 9;
}

std::string FormatSliderValue(double value, double step, const std::string& unit) {
    if (!std::isfinite(value)) return std::string();
    if (value == 0.0) value = 0.0; // normalise -0
    int decimals = DecimalsFor(std::fabs(value));
    if (std::isfinite(step) && step > 0.0) {
        decimals = (std::max)(decimals, DecimalsFor(step));
    }
    decimals = std::clamp(decimals, 0, 9);
    char buf[112]{};
    std::snprintf(buf, sizeof(buf), "%.*f", decimals, value);
    std::string text(buf);
    if (decimals > 0) {
        const std::size_t dot = text.find('.');
        if (dot != std::string::npos) {
            while (!text.empty() && text.back() == '0') text.pop_back();
            if (!text.empty() && text.back() == '.') text.pop_back();
        }
    }
    if (text == "-0") text = "0";
    text += unit;
    return text;
}

// Decision table for a pointer-capture loss on the slider.
//
// The native Slider consumes PointerPressed / PointerReleased in its own class
// handlers before the primitive's routed handlers run, so PointerCaptureLost
// is the release signal the primitive actually receives. Capture ownership is
// only ever taken by a pointer on this Slider; pure keyboard gestures never
// capture and never see this event.
//
//   * pointer still in contact: a pointer-attributed gesture was interrupted
//     (alt-tab / lock / forced capture steal) -> cancel and restore the
//     authoritative value. A keyboard-attributed gesture is left alone.
//   * pointer no longer in contact: normal release of a pointer gesture ->
//     commit iff a value actually changed and the slider is still interactive,
//     otherwise restore. This also covers a track click, where the native
//     Slider reports ValueChanged during release (after the physical button is
//     already up), so the gesture was initially attributed to the keyboard; the
//     capture loss proves the pointer drove it.
enum class CaptureLostDecision { Ignore, Commit, Restore };

extern "C" __declspec(dllimport) short __stdcall GetAsyncKeyState(int vKey);
#pragma comment(lib, "user32.lib")

bool PhysicalLeftDown() {
    return (::GetAsyncKeyState(0x01) & 0x8000) != 0;
}

CaptureLostDecision DecideCaptureLost(bool dragging, bool pointer_down, bool still_in_contact,
                                      bool dirty, bool interactive) {
    if (!dragging) return CaptureLostDecision::Ignore;
    if (still_in_contact) {
        return pointer_down ? CaptureLostDecision::Restore : CaptureLostDecision::Ignore;
    }
    return (dirty && interactive) ? CaptureLostDecision::Commit : CaptureLostDecision::Restore;
}

// Keyboard arrow/page steps must follow the declared slider step. WinUI's
// Slider moves by RangeBase::SmallChange (default 1.0) for arrow keys and
// LargeChange for PageUp/PageDown, independently of StepFrequency; leaving
// the defaults makes Left/Right from an on-step value quantize back to the
// same value (no visible or emitted change).
double SliderKeyboardStep(double step) {
    return (std::isfinite(step) && step > 0.0) ? step : 1.0;
}

// The native Slider marks PointerPressed/PointerReleased handled before the
// primitive's routed handlers run, so the start of a gesture is classified by
// the physical left mouse button: down at the first ValueChanged means a
// pointer drag or track click; up means keyboard stepping.
bool SliderGesturePointerFromButton(bool left_button_down) {
    return left_button_down;
}

// ===========================================================================
// v4.slider
// ===========================================================================

class SliderVisual final : public PrimitiveBase {
public:
    SliderVisual(const ItemV4& item, wux::ElementTheme theme, PrimitiveCallbacks callbacks)
        : PrimitiveBase(item.kind, theme, std::move(callbacks)) {
        m_grid.MinWidth(96.0);
        m_grid.MinHeight(32.0);
        m_grid.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
        m_grid.VerticalAlignment(wux::VerticalAlignment::Center);
        wuxc::ColumnDefinition sliderCol;
        sliderCol.Width(wux::GridLengthHelper::FromValueAndType(1.0, wux::GridUnitType::Star));
        wuxc::ColumnDefinition valueCol;
        valueCol.Width(wux::GridLengthHelper::Auto());
        wuxc::ColumnDefinition ringCol;
        ringCol.Width(wux::GridLengthHelper::Auto());
        m_grid.ColumnDefinitions().Append(sliderCol);
        m_grid.ColumnDefinitions().Append(valueCol);
        m_grid.ColumnDefinitions().Append(ringCol);

        m_slider.Minimum(0.0);
        m_slider.Maximum(100.0);
        m_slider.StepFrequency(1.0);
        m_slider.Value(0.0);
        m_slider.MinWidth(80.0);
        m_slider.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
        m_slider.VerticalAlignment(wux::VerticalAlignment::Center);
        m_slider.IsEnabled(false);
        wuxc::Grid::SetColumn(m_slider, 0);
        m_grid.Children().Append(m_slider);

        m_valueText.FontFamily(UiFont());
        m_valueText.FontSize(12.0);
        m_valueText.TextAlignment(wux::TextAlignment::Right);
        m_valueText.TextWrapping(wux::TextWrapping::NoWrap);
        m_valueText.VerticalAlignment(wux::VerticalAlignment::Center);
        m_valueText.Margin(wux::ThicknessHelper::FromLengths(8.0, 0.0, 0.0, 0.0));
        m_valueText.MinWidth(32.0);
        wuxc::Grid::SetColumn(m_valueText, 1);
        m_grid.Children().Append(m_valueText);

        m_ring = MakeWaitMark();
        m_ring.Margin(wux::ThicknessHelper::FromLengths(6.0, 0.0, 0.0, 0.0));
        wuxc::Grid::SetColumn(m_ring, 2);
        m_grid.Children().Append(m_ring);

        set_root(m_grid);
    }

    void wire(const std::shared_ptr<SliderVisual>& self) {
        std::weak_ptr<SliderVisual> weak = self;
        auto changed = m_slider.ValueChanged(
            [weak](wf::IInspectable const&, wuxp::RangeBaseValueChangedEventArgs const& e) {
                if (auto s = weak.lock()) s->OnValueChanged(e.NewValue());
            });
        m_unsubscribers.emplace_back([slider = m_slider, changed]() {
            try {
                slider.ValueChanged(changed);
            } catch (...) {
            }
        });
        auto lost = m_slider.LostFocus([weak](wf::IInspectable const&,
                                              wux::RoutedEventArgs const&) {
            if (auto s = weak.lock()) s->OnLostFocus();
        });
        m_unsubscribers.emplace_back([slider = m_slider, lost]() {
            try {
                slider.LostFocus(lost);
            } catch (...) {
            }
        });

        // PointerCaptureLost is the release signal that actually arrives:
        // the native Slider consumes PointerPressed / PointerReleased in its
        // own class handlers. The direct PointerPressed / PointerReleased
        // subscriptions are kept for hosts/templates where those routed events
        // do bubble unhandled; the gesture state machine is idempotent if both
        // a routed release and capture-lost arrive.
        auto pressed = m_slider.PointerPressed(
            [weak](wf::IInspectable const&, wuxi::PointerRoutedEventArgs const& e) {
                if (auto s = weak.lock()) s->OnPointerPressed(e);
            });
        m_unsubscribers.emplace_back([slider = m_slider, pressed]() {
            try {
                slider.PointerPressed(pressed);
            } catch (...) {
            }
        });
        auto released = m_slider.PointerReleased(
            [weak](wf::IInspectable const&, wuxi::PointerRoutedEventArgs const&) {
                if (auto s = weak.lock()) s->OnPointerReleased();
            });
        m_unsubscribers.emplace_back([slider = m_slider, released]() {
            try {
                slider.PointerReleased(released);
            } catch (...) {
            }
        });
        auto captureLost = m_slider.PointerCaptureLost(
            [weak](wf::IInspectable const&, wuxi::PointerRoutedEventArgs const& e) {
                if (auto s = weak.lock()) s->OnPointerCaptureLost(e);
            });
        m_unsubscribers.emplace_back([slider = m_slider, captureLost]() {
            try {
                slider.PointerCaptureLost(captureLost);
            } catch (...) {
            }
        });
        auto canceled = m_slider.PointerCanceled(
            [weak](wf::IInspectable const&, wuxi::PointerRoutedEventArgs const&) {
                if (auto s = weak.lock()) s->OnPointerCanceled();
            });
        m_unsubscribers.emplace_back([slider = m_slider, canceled]() {
            try {
                slider.PointerCanceled(canceled);
            } catch (...) {
            }
        });
        auto keyUp = m_slider.KeyUp(
            [weak](wf::IInspectable const&, wuxi::KeyRoutedEventArgs const&) {
                if (auto s = weak.lock()) s->OnKeyUp();
            });
        m_unsubscribers.emplace_back([slider = m_slider, keyUp]() {
            try {
                slider.KeyUp(keyUp);
            } catch (...) {
            }
        });
    }

    void update(const ItemV4& item) override {
        if (m_disposed) return;
        if (item.kind != m_kind) {
            FailClosed();
            return;
        }
        Props parsed;
        if (!ParseProps(m_kind, item.props_json, &parsed)) {
            FailClosed();
            return;
        }
        const bool had_valid = m_valid;
        const bool range_changed =
            had_valid && (parsed.min != m_props.min || parsed.max != m_props.max ||
                          parsed.step != m_props.step);
        if (had_valid && item.id != m_item_id) {
            m_pending.reset();
            ClearGestureState();
            m_has_preview = false;
        } else if (range_changed && m_dragging) {
            ClearGestureState();
        }
        m_item_id = item.id;
        m_props = std::move(parsed);
        m_valid = true;
        if (!m_props.visible || !m_props.enabled || m_props.busy || m_offline) {
            m_pending.reset();
            ClearGestureState();
            m_has_preview = false;
        } else if (!m_dragging) {
            const auto pendingValue = PendingCommitValue();
            if (pendingValue) {
                m_has_preview = true;
                m_preview_value = *pendingValue;
            } else {
                m_has_preview = false;
            }
        }
        if (!m_dragging) ApplyRangeAndSync();
        Refresh();
    }

    void set_offline(bool offline) override {
        if (m_disposed) return;
        m_offline = offline;
        if (offline) {
            m_pending.reset();
            ClearGestureState();
            m_has_preview = false;
            if (m_valid) {
                SyncSliderToDisplay();
                UpdateValueText();
            }
        }
        Refresh();
    }

    void set_pending(const std::optional<PendingV4>& pending) override {
        if (m_disposed) return;
        std::optional<PendingV4> next;
        if (pending && PendingAllowed() && pending->type == "commit") {
            next = pending;
        }
        m_pending = std::move(next);
        if (!m_dragging && m_valid) {
            const auto pendingValue = PendingCommitValue();
            if (pendingValue) {
                m_has_preview = true;
                m_preview_value = *pendingValue;
            } else {
                m_has_preview = false;
            }
            SyncSliderToDisplay();
            UpdateValueText();
        }
        Refresh();
    }

    void set_wait_phase(unsigned phase) override {
        if (m_disposed || !m_valid) return;
        if (!(m_props.busy || HasPendingCommit())) return;
        if (m_wait_phase == phase) return;
        m_wait_phase = phase;
        try {
            m_ring.Text(H(WaitMarkTextForPhase(phase)));
        } catch (...) {
        }
    }

    void reset_preview() override {
        if (m_disposed) return;
        ClearGestureState();
        m_has_preview = false;
        if (!m_valid) return;
        const auto pendingValue = PendingCommitValue();
        if (pendingValue) {
            m_has_preview = true;
            m_preview_value = *pendingValue;
        }
        SyncSliderToDisplay();
        Refresh();
    }

    // Safety net driven by the renderer tick. PointerReleased is normally
    // swallowed by the native Slider, so the release is observed through
    // PointerCaptureLost; if that routed event is ever missed (e.g. capture
    // torn down without a capture-lost notification), the physical button
    // state is the fallback. Keyboard gestures (pointer_down == false) are
    // never finalized here.
    void on_tick() override {
        if (m_disposed || !m_dragging || !m_pointer_down) return;
        if (PhysicalLeftDown()) return;
        OnPointerReleased();
    }

    void dispose() override {
        if (m_disposed) return;
        m_pending.reset();
        ClearGestureState();
        m_has_preview = false;
        try {
            if (m_slider) m_slider.IsEnabled(false);
            if (m_ring) m_ring.Visibility(wux::Visibility::Collapsed);
        } catch (...) {
        }
        dispose_common();
    }

private:
    double Quantize(double raw) const {
        return QuantizeValue(m_props.min, m_props.max, m_props.step, raw);
    }

    double DisplayValue() const {
        return m_has_preview ? m_preview_value : m_props.value;
    }

    bool PendingAllowed() const {
        return m_valid && !m_disposed && m_props.visible && m_props.enabled &&
               !m_props.busy && !m_offline;
    }

    bool IsInteractive() const {
        // A commit that is waiting for its ack pins the local preview; keep
        // accepting change/commit events from a second gesture would make the
        // slider look draggable while the model drops the events. Temporarily
        // disable it until ack/rejection/timeout clears m_pending.
        return PendingAllowed() && !m_pending.has_value();
    }

    bool HasPendingCommit() const {
        return m_pending.has_value() && m_pending->type == "commit";
    }

    std::optional<double> PendingCommitValue() const {
        if (!HasPendingCommit()) return std::nullopt;
        if (!std::isfinite(m_pending->desired_number)) return std::nullopt;
        return Quantize(m_pending->desired_number);
    }

    void ClearGestureState() {
        m_dragging = false;
        m_pointer_down = false;
        m_gesture_dirty = false;
        m_gesture_id.clear();
        m_gesture_start = m_props.value;
    }

    void FailClosed() {
        m_valid = false;
        m_pending.reset();
        ClearGestureState();
        m_has_preview = false;
        try {
            if (m_root) m_root.Visibility(wux::Visibility::Collapsed);
            if (m_slider) m_slider.IsEnabled(false);
            if (m_ring) m_ring.Visibility(wux::Visibility::Collapsed);
        } catch (...) {
        }
    }

    void ApplyRangeAndSync() {
        if (!m_valid || !m_slider) return;
        try {
            m_syncing = true;
            const double curMin = m_slider.Minimum();
            const double curMax = m_slider.Maximum();
            if (m_props.min > curMax) {
                m_slider.Maximum(m_props.max);
                m_slider.Minimum(m_props.min);
            } else if (m_props.max < curMin) {
                m_slider.Minimum(m_props.min);
                m_slider.Maximum(m_props.max);
            } else {
                m_slider.Minimum(m_props.min);
                m_slider.Maximum(m_props.max);
            }
            m_slider.StepFrequency(m_props.step > 0.0 ? m_props.step : 1.0);
            const double keyboard_step = SliderKeyboardStep(m_props.step);
            m_slider.SmallChange(keyboard_step);
            m_slider.LargeChange(keyboard_step);
            const double shown = Quantize(DisplayValue());
            if (m_has_preview) m_preview_value = shown;
            m_slider.Value(shown);
            m_slider.IsEnabled(IsInteractive());
            m_syncing = false;
        } catch (...) {
            m_syncing = false;
            FailClosed();
        }
    }

    void SyncSliderToDisplay() {
        if (!m_valid || !m_slider) return;
        SyncSliderValue(Quantize(DisplayValue()));
        UpdateValueText();
    }

    void SyncSliderValue(double value) {
        if (!m_slider) return;
        try {
            m_syncing = true;
            m_slider.Value(value);
            m_syncing = false;
        } catch (...) {
            m_syncing = false;
        }
    }

    void UpdateValueText() {
        if (!m_valid || !m_valueText) return;
        try {
            m_valueText.Visibility(m_props.show_value ? wux::Visibility::Visible
                                                      : wux::Visibility::Collapsed);
            if (m_props.show_value) {
                const double shown = Quantize(DisplayValue());
                m_valueText.Text(H(FormatSliderValue(shown, m_props.step, m_props.unit)));
            }
        } catch (...) {
        }
    }

    void Refresh() {
        if (!m_grid || !m_slider || !m_valueText || !m_ring) return;
        if (!m_valid) {
            m_grid.Visibility(wux::Visibility::Collapsed);
            m_slider.IsEnabled(false);
            m_ring.Visibility(wux::Visibility::Collapsed);
            return;
        }
        try {
            const ThemeTokens tokens = Tokens();
            m_grid.Visibility(m_props.visible ? wux::Visibility::Visible
                                              : wux::Visibility::Collapsed);
            m_grid.Opacity((m_offline || !m_props.enabled) ? 0.5 : 1.0);
            m_slider.Foreground(Brush(tokens.accent));
            m_valueText.Foreground(Brush(tokens.fg_secondary));
            m_ring.Foreground(Brush(tokens.accent));

            const bool waiting = m_props.busy || HasPendingCommit();
            m_ring.Visibility(waiting ? wux::Visibility::Visible
                                      : wux::Visibility::Collapsed);
            if (!waiting) {
                m_wait_phase = 0xFFFFFFFFu;
            } else if (m_wait_phase == 0xFFFFFFFFu) {
                m_ring.Text(H(WaitMarkTextForPhase(0)));
            }
            m_valueText.Visibility(m_props.show_value ? wux::Visibility::Visible
                                                      : wux::Visibility::Collapsed);
            if (m_props.show_value) {
                const double shown = Quantize(DisplayValue());
                m_valueText.Text(H(FormatSliderValue(shown, m_props.step, m_props.unit)));
            }
            m_slider.IsEnabled(IsInteractive());
            std::string autoName = m_props.automation_name;
            if (autoName.empty()) autoName = m_item_id;
            SetAutomation(m_slider, m_item_id, autoName, m_props.status_text);
        } catch (...) {
            FailClosed();
        }
    }

    void OnValueChanged(double raw) {
        if (m_disposed || m_syncing || !m_valid) return;
        if (!IsInteractive()) {
            SyncSliderToDisplay();
            return;
        }
        const double q = Quantize(raw);
        if (!m_dragging) {
            // The native Slider handles PointerPressed / PointerReleased in its
            // own class handlers and marks them handled, so the primitive's
            // routed handlers for those two events never run. Infer the gesture
            // origin from the physical left button at the first ValueChanged:
            // a drag starts while the button is down, a keyboard step starts
            // with it up. pointer_down then stays true for the whole pointer
            // gesture even if the last ValueChanged is dispatched just after
            // the button was released. A track click may report its only
            // ValueChanged during release (button already up); it is then
            // recognized as a pointer gesture by PointerCaptureLost, see
            // DecideCaptureLost.
            BeginGesture(SliderGesturePointerFromButton(PhysicalLeftDown()), DisplayValue());
        }
        const bool hadPreview = m_has_preview;
        const double oldPreview = m_preview_value;
        const double start = m_gesture_start;
        m_has_preview = true;
        m_preview_value = q;
        m_gesture_dirty = std::fabs(q - start) > 1e-12;
        SyncSliderValue(q);
        UpdateValueText();

        if (!hadPreview || std::fabs(q - oldPreview) > 1e-12) {
            PrimitiveEvent ev;
            ev.type = PrimitiveEventType::Change;
            ev.item_id = m_item_id;
            ev.gesture_id = m_gesture_id;
            ev.number_value = q;
            EmitEvent(std::move(ev));
        }
    }

    void BeginGesture(bool pointer, double start) {
        m_dragging = true;
        m_pointer_down = pointer;
        m_gesture_dirty = false;
        m_gesture_start = start;
        m_gesture_id = MakeGestureId();
    }

    void RestoreDisplayAfterGesture() {
        ClearGestureState();
        const auto pendingValue = PendingCommitValue();
        if (pendingValue) {
            m_has_preview = true;
            m_preview_value = *pendingValue;
        } else {
            m_has_preview = false;
        }
        SyncSliderToDisplay();
    }

    void OnPointerPressed(const wuxi::PointerRoutedEventArgs& e) {
        if (m_disposed || !IsInteractive()) return;
        try {
            if (e.GetCurrentPoint(m_slider).Properties().IsRightButtonPressed()) return;
        } catch (...) {
        }
        if (m_dragging) {
            if (m_pointer_down) return;
            // A pointer press cancels an unconfirmed keyboard preview without
            // fabricating a commit; a pending commit preview is restored.
            RestoreDisplayAfterGesture();
        }
        BeginGesture(true, DisplayValue());
    }

    void OnPointerReleased() {
        if (m_disposed || !m_dragging) return;
        m_pointer_down = false;
        if (m_gesture_dirty && IsInteractive()) {
            FinalizeCommit();
        } else {
            RestoreDisplayAfterGesture();
        }
    }

    void OnPointerCaptureLost(const wuxi::PointerRoutedEventArgs& e) {
        if (m_disposed || !m_dragging) return;
        bool still_in_contact = false;
        try {
            still_in_contact = e.Pointer().IsInContact();
        } catch (...) {
            try {
                still_in_contact = e.GetCurrentPoint(m_slider).Properties().IsLeftButtonPressed();
            } catch (...) {
                still_in_contact = false;
            }
        }
        const CaptureLostDecision decision =
            DecideCaptureLost(m_dragging, m_pointer_down, still_in_contact, m_gesture_dirty,
                              IsInteractive());
        if (decision == CaptureLostDecision::Ignore) return;
        m_pointer_down = false;
        if (decision == CaptureLostDecision::Commit) {
            FinalizeCommit();
        } else {
            RestoreDisplayAfterGesture();
        }
    }

    void OnPointerCanceled() {
        if (m_disposed) return;
        if (m_dragging && m_pointer_down) RestoreDisplayAfterGesture();
    }

    void OnLostFocus() {
        if (m_disposed) return;
        if (m_dragging) RestoreDisplayAfterGesture();
    }

    void OnKeyUp() {
        if (m_disposed || !m_dragging || m_pointer_down) return;
        if (m_gesture_dirty && IsInteractive()) {
            FinalizeCommit();
        } else {
            RestoreDisplayAfterGesture();
        }
    }

    void FinalizeCommit() {
        if (m_disposed || !m_dragging || !m_gesture_dirty) {
            RestoreDisplayAfterGesture();
            return;
        }
        const double q = Quantize(m_has_preview ? m_preview_value : DisplayValue());
        const std::string gesture = m_gesture_id;
        ClearGestureState();
        m_has_preview = true;
        m_preview_value = q;
        SyncSliderToDisplay();

        PrimitiveEvent ev;
        ev.type = PrimitiveEventType::Commit;
        ev.item_id = m_item_id;
        ev.op_id = MakeOpId();
        ev.gesture_id = gesture;
        ev.number_value = q;
        EmitEvent(std::move(ev));
    }

    Props m_props;
    wuxc::Grid m_grid;
    wuxc::Slider m_slider;
    wuxc::TextBlock m_valueText;
    wuxc::TextBlock m_ring;

    bool m_syncing = false;
    bool m_dragging = false;
    bool m_pointer_down = false;
    bool m_gesture_dirty = false;
    bool m_has_preview = false;
    double m_preview_value = 0.0;
    double m_gesture_start = 0.0;
    std::string m_gesture_id;
    unsigned m_wait_phase = 0xFFFFFFFFu;
};

// ===========================================================================
// v4.spacer: blank transparent layout element (no hit test, no focus, no events)
// ===========================================================================

class SpacerVisual final : public PrimitiveBase {
public:
    SpacerVisual(const ItemV4& item, wux::ElementTheme theme, PrimitiveCallbacks callbacks)
        : PrimitiveBase(item.kind, theme, std::move(callbacks)) {
        m_surface.Background(nullptr);
        m_surface.BorderThickness(wux::ThicknessHelper::FromUniformLength(0.0));
        m_surface.IsHitTestVisible(false);
        m_surface.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
        m_surface.VerticalAlignment(wux::VerticalAlignment::Stretch);
        m_surface.MinHeight(1.0);
        set_root(m_surface);
    }

    void update(const ItemV4& item) override {
        if (m_disposed) return;
        if (item.kind != m_kind) {
            FailClosed();
            return;
        }
        Props parsed;
        if (!ParseProps(m_kind, item.props_json, &parsed)) {
            FailClosed();
            return;
        }
        m_props = parsed;
        m_item_id = item.id;
        m_valid = true;
        try {
            if (!m_props.visible) {
                m_surface.Visibility(wux::Visibility::Collapsed);
                m_surface.Width(0.0);
                m_surface.MinWidth(0.0);
                return;
            }
            m_surface.Visibility(wux::Visibility::Visible);
            if (m_props.spacer_grow) {
                // Star column stretches a grow spacer to all spare width.
                // A nonzero width is a minimum width in grow mode.
                m_surface.Width(std::numeric_limits<double>::quiet_NaN());
                m_surface.MinWidth(m_props.spacer_width > 0.0 ? m_props.spacer_width : 0.0);
            } else {
                m_surface.Width(m_props.spacer_width);
                m_surface.MinWidth(m_props.spacer_width);
            }
        } catch (...) {
            FailClosed();
        }
    }

    // Spacer visibility is authoritative props.visible only; it has no
    // interactive/offline waiting state and no pending semantics.
    void set_offline(bool offline) override { m_offline = offline; }
    void set_pending(const std::optional<PendingV4>&) override {}
    void set_more_pending(const std::optional<PendingV4>&) override {}
    void reset_preview() override {}

    void FailClosed() {
        m_valid = false;
        try {
            if (m_surface) {
                m_surface.Visibility(wux::Visibility::Collapsed);
                m_surface.Width(0.0);
            }
        } catch (...) {
        }
    }

private:
    Props m_props;
    wuxc::Border m_surface;
};

} // namespace

// ===========================================================================
// Factory
// ===========================================================================

std::shared_ptr<PrimitiveVisual> create_primitive(const ItemV4& item,
                                                  wux::ElementTheme theme,
                                                  PrimitiveCallbacks callbacks,
                                                  PrimitiveCreateOptions options) {
    try {
        if (item.kind == "v4.button" || item.kind == "v4.state_button") {
            auto visual = std::make_shared<ButtonVisual>(item, theme, std::move(callbacks));
            visual->wire(visual);
            visual->update(item);
            return visual;
        }
        if (item.kind == "v4.split_state_button") {
            auto visual = std::make_shared<SplitVisual>(item, theme, std::move(callbacks),
                                                        options);
            visual->wire(visual);
            visual->update(item);
            return visual;
        }
        if (item.kind == "v4.icon") {
            auto visual = std::make_shared<IconVisual>(item, theme, std::move(callbacks));
            visual->update(item);
            return visual;
        }
        if (item.kind == "v4.text") {
            auto visual = std::make_shared<TextVisual>(item, theme, std::move(callbacks));
            visual->update(item);
            return visual;
        }
        if (item.kind == "v4.slider") {
            auto visual = std::make_shared<SliderVisual>(item, theme, std::move(callbacks));
            visual->wire(visual);
            visual->update(item);
            return visual;
        }
        if (item.kind == "v4.slider_trailing_button") {
            auto visual = std::make_shared<TrailingVisual>(item, theme, std::move(callbacks));
            visual->wire(visual);
            visual->update(item);
            return visual;
        }
        if (item.kind == "v4.spacer") {
            auto visual = std::make_shared<SpacerVisual>(item, theme, std::move(callbacks));
            visual->update(item);
            return visual;
        }
    } catch (...) {
        return nullptr;
    }
    return nullptr;
}

#ifdef WCBV4_PRIMITIVES_TESTING
// Pure helper accessors for tests/native/v4_primitives_tests.cpp. Compiled only
// when the test translation unit asks for them; no WinRT object is touched by
// these functions, so the console test needs no XAML runtime initialisation.
namespace detail {

struct PropsTestView {
    bool valid = false;
    bool visible = true;
    bool enabled = true;
    bool busy = false;
    bool checked = false;
    bool has_label = false;
    std::string label;
    bool has_glyph = false;
    std::string glyph;
    std::string variant;
    std::string more_glyph;
    bool more_enabled = true;
    std::string icon_size;
    std::string tone;
    std::string text;
    std::string typography;
    int max_lines = 0;
    double min = 0.0;
    double max = 0.0;
    double step = 0.0;
    double value = 0.0;
    std::string unit;
    bool show_value = true;
    std::string mode;
    std::string automation_name;
    std::string status_text;
};

bool ParsePropsForTest(std::string_view kind, std::string_view raw, PropsTestView* out) {
    Props p;
    if (!ParseProps(kind, raw, &p)) return false;
    if (out) {
        *out = PropsTestView{};
        out->valid = p.valid;
        out->visible = p.visible;
        out->enabled = p.enabled;
        out->busy = p.busy;
        out->checked = p.checked;
        out->has_label = p.has_label;
        out->label = p.label;
        out->has_glyph = p.has_glyph;
        out->glyph = p.glyph;
        out->variant = p.variant;
        out->more_glyph = p.more_glyph;
        out->more_enabled = p.more_enabled;
        out->icon_size = p.icon_size;
        out->tone = p.tone;
        out->text = p.text;
        out->typography = p.typography;
        out->max_lines = p.max_lines;
        out->min = p.min;
        out->max = p.max;
        out->step = p.step;
        out->value = p.value;
        out->unit = p.unit;
        out->show_value = p.show_value;
        out->mode = p.mode;
        out->automation_name = p.automation_name;
        out->status_text = p.status_text;
    }
    return true;
}

double QuantizeForTest(double min, double max, double step, double raw) {
    return QuantizeValue(min, max, step, raw);
}

std::string FormatSliderForTest(double value, double step, const std::string& unit) {
    return FormatSliderValue(value, step, unit);
}

bool IsIdTokenForTest(std::string_view s) {
    return IsIdToken(s);
}

bool ValidPlainTextForTest(std::string_view s, std::size_t max_scalars, bool allow_empty,
                           bool allow_lf) {
    return ValidPlainText(s, max_scalars, allow_empty, allow_lf);
}

std::string BuiltinOpIdForTest() {
    return BuiltinOpId();
}

std::string BuiltinGestureIdForTest() {
    return BuiltinGestureId();
}

unsigned WaitPhaseForTickForTest(std::uint64_t tick_ms) {
    return WaitPhaseForTickMs(tick_ms);
}

std::string WaitMarkTextForPhaseForTest(unsigned phase) {
    return WaitMarkTextForPhase(phase);
}

int CaptureLostDecisionForTest(bool dragging, bool pointer_down, bool still_in_contact,
                               bool dirty, bool interactive) {
    const CaptureLostDecision d =
        DecideCaptureLost(dragging, pointer_down, still_in_contact, dirty, interactive);
    if (d == CaptureLostDecision::Commit) return 1;
    if (d == CaptureLostDecision::Restore) return 2;
    return 0;
}

double SliderKeyboardStepForTest(double step) {
    return SliderKeyboardStep(step);
}

bool SliderGesturePointerFromButtonForTest(bool left_button_down) {
    return SliderGesturePointerFromButton(left_button_down);
}

} // namespace detail
#endif

} // namespace wcbv4
