#include "deck_v4_model.h"

#include <algorithm>
#include <cerrno>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <iomanip>
#include <limits>
#include <locale>
#include <sstream>
#include <unordered_set>

namespace wcbv4 {
namespace {

bool Fail(std::string* err, const char* code) {
    if (err) *err = code ? code : "invalid";
    return false;
}

void AppendUtf8(std::string& out, std::uint32_t cp) {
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

bool Hex4(const std::string& s, std::size_t at, std::uint32_t& out) {
    if (at + 4 > s.size()) return false;
    std::uint32_t v = 0;
    for (std::size_t i = 0; i < 4; ++i) {
        const char c = s[at + i];
        v <<= 4;
        if (c >= '0' && c <= '9') v |= static_cast<std::uint32_t>(c - '0');
        else if (c >= 'a' && c <= 'f') v |= static_cast<std::uint32_t>(c - 'a' + 10);
        else if (c >= 'A' && c <= 'F') v |= static_cast<std::uint32_t>(c - 'A' + 10);
        else return false;
    }
    out = v;
    return true;
}

class FlatPropsReader {
public:
    FlatPropsReader(std::string_view text, ItemPropsV4& out)
        : s_(text), out_(out) {}

    bool Parse(std::string* err) {
        SkipWs();
        if (!Consume('{')) return Fail(err, "invalid_props");
        SkipWs();
        if (Consume('}')) return Finish(err);
        for (;;) {
            std::string key;
            if (!ReadString(key)) return Fail(err, "invalid_props");
            if (!seen_keys_.insert(key).second) return Fail(err, "duplicate_key");
            SkipWs();
            if (!Consume(':')) return Fail(err, "invalid_props");
            if (!ApplyField(key, err)) return false;
            SkipWs();
            if (Consume(',')) continue;
            if (Consume('}')) return Finish(err);
            return Fail(err, "invalid_props");
        }
    }

private:
    std::string_view s_;
    std::size_t i_ = 0;
    ItemPropsV4& out_;
    bool seen_min_ = false, seen_max_ = false, seen_step_ = false, seen_value_ = false;
    bool seen_text_ = false, seen_mode_ = false, seen_trailing_glyph_ = false;
    bool seen_checked_ = false;
    bool seen_spacer_width_ = false;
    std::unordered_set<std::string> seen_keys_;

    void SkipWs() {
        while (i_ < s_.size()) {
            const char c = s_[i_];
            if (c == ' ' || c == '\t' || c == '\r' || c == '\n') ++i_;
            else break;
        }
    }
    bool Consume(char c) {
        if (i_ < s_.size() && s_[i_] == c) { ++i_; return true; }
        return false;
    }
    bool Finish(std::string* err) {
        SkipWs();
        if (i_ != s_.size()) return Fail(err, "invalid_props");
        if (out_.kind == "v4.text" && !seen_text_) return Fail(err, "missing_field");
        if (out_.kind == "v4.slider") {
            if (!seen_min_ || !seen_max_ || !seen_step_ || !seen_value_) return Fail(err, "missing_field");
        }
        if (out_.kind == "v4.slider_trailing_button") {
            if (!seen_mode_ || !seen_trailing_glyph_ || out_.trailing_glyph.empty()) return Fail(err, "missing_field");
            if (out_.trailing_mode == TrailingModeV4::Toggle && !seen_checked_) return Fail(err, "missing_field");
            if (out_.trailing_mode == TrailingModeV4::Click && seen_checked_) return Fail(err, "unknown_field");
        }
        if (out_.kind == "v4.spacer") {
            if (!(out_.spacer_width > 0.0) && !out_.spacer_grow) return Fail(err, "invalid_spacer");
        }
        return true;
    }
    bool ReadString(std::string& out) {
        SkipWs();
        if (i_ >= s_.size() || s_[i_] != '"') return false;
        ++i_;
        out.clear();
        while (i_ < s_.size()) {
            const unsigned char c = static_cast<unsigned char>(s_[i_++]);
            if (c == '"') return true;
            if (c < 0x20u) return false;
            if (c != '\\') { out.push_back(static_cast<char>(c)); continue; }
            if (i_ >= s_.size()) return false;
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
                    std::uint32_t cp = 0;
                    if (!Hex4(std::string(s_), i_, cp)) return false;
                    i_ += 4;
                    if (cp >= 0xD800u && cp <= 0xDBFFu) {
                        if (i_ + 2 > s_.size() || s_[i_] != '\\' || s_[i_ + 1] != 'u') return false;
                        i_ += 2;
                        std::uint32_t lo = 0;
                        if (!Hex4(std::string(s_), i_, lo)) return false;
                        i_ += 4;
                        if (lo < 0xDC00u || lo > 0xDFFFu) return false;
                        cp = 0x10000u + ((cp - 0xD800u) << 10) + (lo - 0xDC00u);
                    } else if (cp >= 0xDC00u && cp <= 0xDFFFu) {
                        return false;
                    }
                    AppendUtf8(out, cp);
                    break;
                }
                default: return false;
            }
        }
        return false;
    }
    bool ReadBool(bool& out) {
        SkipWs();
        if (s_.substr(i_, 4) == "true") { i_ += 4; out = true; return true; }
        if (s_.substr(i_, 5) == "false") { i_ += 5; out = false; return true; }
        return false;
    }
    bool ReadNumberToken(std::string& tok) {
        SkipWs();
        const std::size_t start = i_;
        if (i_ < s_.size() && (s_[i_] == '-' || s_[i_] == '+')) ++i_;
        while (i_ < s_.size()) {
            const char c = s_[i_];
            if ((c >= '0' && c <= '9') || c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-') ++i_;
            else break;
        }
        if (i_ == start) return false;
        tok.assign(s_.substr(start, i_ - start));
        return true;
    }
    bool ReadDouble(double& out) {
        std::string tok;
        if (!ReadNumberToken(tok)) return false;
        errno = 0;
        char* end = nullptr;
        const double v = std::strtod(tok.c_str(), &end);
        if (end != tok.c_str() + tok.size() || !std::isfinite(v)) return false;
        if (std::fabs(v) > kControlV4MaxAbsNumber) return false;
        out = v;
        return true;
    }
    bool ReadInt(int& out) {
        double v = 0.0;
        if (!ReadDouble(v)) return false;
        if (std::floor(v) != v || v < -2147483648.0 || v > 2147483647.0) return false;
        out = static_cast<int>(v);
        return true;
    }

    static bool AllowedField(const std::string& kind, const std::string& key) {
        if (kind == "v4.spacer") {
            return key == "visible" || key == "width" || key == "grow";
        }
        if (key == "visible" || key == "automationName") return true;
        const bool interactive = kind == "v4.button" || kind == "v4.state_button" ||
                                 kind == "v4.split_state_button" || kind == "v4.slider" ||
                                 kind == "v4.slider_trailing_button";
        if (key == "enabled" || key == "status" || key == "statusText" || key == "errorCode") {
            return interactive;
        }
        if (key == "busy") return kind == "v4.state_button" || kind == "v4.split_state_button" || kind == "v4.slider";
        if (key == "variant") return kind == "v4.button" || kind == "v4.state_button" || kind == "v4.split_state_button";
        if (key == "label" || key == "glyph") {
            return kind == "v4.button" || kind == "v4.state_button" ||
                   kind == "v4.split_state_button" || kind == "v4.icon" ||
                   kind == "v4.slider_trailing_button";
        }
        if (key == "checked") {
            return kind == "v4.state_button" || kind == "v4.split_state_button" ||
                   kind == "v4.slider_trailing_button";
        }
        if (key == "moreGlyph" || key == "moreEnabled") return kind == "v4.split_state_button";
        if (key == "size") return kind == "v4.icon";
        if (key == "text" || key == "typography" || key == "maxLines") return kind == "v4.text";
        if (key == "tone") return kind == "v4.icon" || kind == "v4.text";
        if (key == "min" || key == "max" || key == "step" || key == "value" ||
            key == "unit" || key == "showValue") return kind == "v4.slider";
        if (key == "mode") return kind == "v4.slider_trailing_button";
        return false;
    }

    bool ApplyField(const std::string& key, std::string* err) {
        const std::string& kind = out_.kind;
        if (!AllowedField(kind, key)) return Fail(err, "unknown_field");
        if (key == "visible") return RequireBool(out_.visible, err);
        if (key == "enabled") return RequireBool(out_.enabled, err);
        if (key == "busy") return RequireBool(out_.busy, err);
        if (key == "automationName") return RequireString(out_.automation_name, err);
        if (key == "status") return RequireString(out_.status, err);
        if (key == "statusText") return RequireString(out_.status_text, err);
        if (key == "errorCode") return RequireString(out_.error_code, err);
        if (key == "variant") return RequireString(out_.variant, err);
        if (key == "label") { out_.has_label = true; return RequireString(out_.label, err); }
        if (key == "glyph") {
            out_.has_glyph = true;
            if (kind == "v4.slider_trailing_button") {
                seen_trailing_glyph_ = true;
                return RequireString(out_.trailing_glyph, err);
            }
            return RequireString(out_.glyph, err);
        }
        if (key == "checked") {
            seen_checked_ = true;
            return RequireBool(out_.checked, err);
        }
        if (key == "moreGlyph") {
            out_.has_more_glyph = true;
            return RequireString(out_.more_glyph, err);
        }
        if (key == "moreEnabled") return RequireBool(out_.more_enabled, err);
        if (key == "size") return RequireString(out_.icon_size, err);
        if (key == "tone") return RequireString(out_.tone, err);
        if (key == "text") { seen_text_ = true; return RequireString(out_.text, err); }
        if (key == "typography") return RequireString(out_.typography, err);
        if (key == "maxLines") return ReadInt(out_.max_lines) ? true : Fail(err, "invalid_type");
        if (key == "min") { seen_min_ = true; return ReadDouble(out_.slider.min) ? true : Fail(err, "invalid_number"); }
        if (key == "max") { seen_max_ = true; return ReadDouble(out_.slider.max) ? true : Fail(err, "invalid_number"); }
        if (key == "step") { seen_step_ = true; return ReadDouble(out_.slider.step) ? true : Fail(err, "invalid_number"); }
        if (key == "value") { seen_value_ = true; return ReadDouble(out_.slider.value) ? true : Fail(err, "invalid_number"); }
        if (key == "unit") return RequireString(out_.slider.unit, err);
        if (key == "showValue") return RequireBool(out_.slider.show_value, err);
        if (key == "mode") {
            std::string mode;
            if (!ReadString(mode)) return Fail(err, "invalid_type");
            if (mode == "click") out_.trailing_mode = TrailingModeV4::Click;
            else if (mode == "toggle") out_.trailing_mode = TrailingModeV4::Toggle;
            else return Fail(err, "invalid_enum");
            seen_mode_ = true;
            return true;
        }
        if (key == "width") {
            seen_spacer_width_ = true;
            if (!ReadDouble(out_.spacer_width)) return Fail(err, "invalid_number");
            if (out_.spacer_width < 0.0 || out_.spacer_width > 480.0)
                return Fail(err, "value_out_of_range");
            return true;
        }
        if (key == "grow") return RequireBool(out_.spacer_grow, err);
        return Fail(err, "unknown_field");
    }

    bool RequireString(std::string& out, std::string* err) {
        return ReadString(out) ? true : Fail(err, "invalid_type");
    }
    bool RequireBool(bool& out, std::string* err) {
        return ReadBool(out) ? true : Fail(err, "invalid_type");
    }
};

bool IsKnownKind(const std::string& k) {
    return k == "v4.button" || k == "v4.state_button" || k == "v4.split_state_button" ||
           k == "v4.icon" || k == "v4.text" || k == "v4.slider" ||
           k == "v4.slider_trailing_button" || k == "v4.spacer";
}

void AppendJsonString(std::string& out, std::string_view s) {
    out.push_back('"');
    for (const unsigned char c : s) {
        switch (c) {
            case '"': out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\b': out += "\\b"; break;
            case '\f': out += "\\f"; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            default:
                if (c < 0x20u) {
                    char buf[8];
                    std::snprintf(buf, sizeof(buf), "\\u%04x", static_cast<unsigned>(c));
                    out += buf;
                } else {
                    out.push_back(static_cast<char>(c));
                }
        }
    }
    out.push_back('"');
}

std::string JsonNumber(double v) {
    if (!std::isfinite(v)) return "0";
    if (v == 0.0) return "0";
    std::ostringstream oss;
    oss.imbue(std::locale::classic());
    oss << std::setprecision(15) << v;
    return oss.str();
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

void ClearMainPending(ItemStateV4& st) {
    st.local_pending = false;
    st.local_kind = PendingKindV4::None;
    st.local_op_id.clear();
    st.pending_base_rev = 0;
    st.pending_desired_bool = false;
    st.pending_desired_number = 0.0;
    st.pending_since_ms = 0;
    st.pending_deadline_ms = 0;
}

void ClearQueuedCommit(ItemStateV4& st) {
    st.has_queued_commit = false;
    st.queued_commit_value = 0.0;
    st.queued_commit_op_id.clear();
    st.queued_commit_gesture_id.clear();
}

void ClearGesture(ItemStateV4& st) {
    st.dragging = false;
    st.pointer_down = false;
    st.gesture_id.clear();
    st.commit_dirty = false;
    st.last_change_sent_ms = 0;
    st.last_value_input_ms = 0;
}

} // namespace

bool ParseItemPropsV4(const ItemV4& item, ItemPropsV4* out, std::string* err) {
    if (err) err->clear();
    if (!out) return false;
    *out = ItemPropsV4{};
    if (!IsKnownKind(item.kind)) return Fail(err, "unknown_kind");
    out->kind = item.kind;
    FlatPropsReader reader(item.props_json, *out);
    if (!reader.Parse(err)) return false;

    if (out->kind == "v4.button" || out->kind == "v4.state_button" || out->kind == "v4.split_state_button") {
        if (!out->has_label && !out->has_glyph) return Fail(err, "missing_field");
    } else if (out->kind == "v4.icon") {
        if (!out->has_glyph) return Fail(err, "missing_field");
    } else if (out->kind == "v4.slider") {
        if (!(out->slider.min < out->slider.max) || !(out->slider.step > 0.0)) {
            return Fail(err, "value_out_of_range");
        }
    } else if (out->kind == "v4.slider_trailing_button") {
        // presence checks are enforced while the object is still open
    }
    return true;
}

bool BuildUiModelV4(const SnapshotV4& snapshot, UiModelV4* out, std::string* err) {
    if (err) err->clear();
    if (!out) return false;
    out->seq = snapshot.seq;
    out->truncated = snapshot.truncated;
    out->providers.clear();
    out->providers.reserve(snapshot.providers.size());
    for (std::size_t pi = 0; pi < snapshot.providers.size(); ++pi) {
        const ProviderV4& p = snapshot.providers[pi];
        ProviderModelV4 pm;
        pm.id = p.id;
        pm.title = p.title;
        pm.order = p.order;
        pm.online = p.online;
        for (std::size_t gi = 0; gi < p.groups.size(); ++gi) {
            const GroupV4& g = p.groups[gi];
            GroupModelV4 gm;
            gm.id = g.id;
            gm.title = g.title;
            gm.template_id = g.template_id;
            for (std::size_t ii = 0; ii < g.items.size(); ++ii) {
                const ItemV4& it = g.items[ii];
                ItemModelV4 im;
                im.raw = it;
                im.id = it.id;
                im.slot = it.slot;
                im.kind = it.kind;
                im.state_rev = it.state_rev;
                im.has_ack = it.ack_op_id.has_value();
                if (it.ack_op_id) im.ack_op_id = *it.ack_op_id;
                std::string perr;
                if (!ParseItemPropsV4(it, &im.props, &perr)) {
                    out->providers.clear();
                    out->seq = 0;
                    out->truncated = false;
                    if (err) {
                        std::ostringstream oss;
                        oss << "providers[" << pi << "].groups[" << gi << "].items[" << ii << "]: " << perr;
                        *err = oss.str();
                    }
                    return false;
                }
                if (it.pending) {
                    im.has_pending = true;
                    im.pending = *it.pending;
                }
                gm.items.push_back(std::move(im));
            }
            pm.groups.push_back(std::move(gm));
        }
        out->providers.push_back(std::move(pm));
    }
    return true;
}

std::string BuildEventJsonV4(const EventV4& ev) {
    std::string out;
    out.reserve(192);
    out += "{\"schemaVersion\":4,\"type\":";
    AppendJsonString(out, ev.type);
    out += ",\"groupId\":";
    AppendJsonString(out, ev.group_id);
    out += ",\"itemId\":";
    AppendJsonString(out, ev.item_id);
    if (!ev.op_id.empty() && ev.type != "change") {
        out += ",\"opId\":";
        AppendJsonString(out, ev.op_id);
    }
    if (ev.has_value) {
        out += ",\"value\":";
        if (ev.type == "toggle") out += ev.bool_value ? "true" : "false";
        else out += JsonNumber(ev.number_value);
    }
    if (ev.type == "change" || ev.type == "commit") {
        out += ",\"gestureId\":";
        AppendJsonString(out, ev.gesture_id);
    }
    out.push_back('}');
    return out;
}

double QuantizeSliderV4(double min, double max, double step, double raw) {
    if (!std::isfinite(min) || !std::isfinite(max) || !std::isfinite(step) || !(step > 0.0) || !(min < max)) {
        return std::isfinite(raw) ? raw : 0.0;
    }
    if (!std::isfinite(raw)) raw = min;
    const double clamped = std::clamp(raw, min, max);
    const long double ratio = (static_cast<long double>(clamped) - static_cast<long double>(min)) /
                              static_cast<long double>(step);
    if (!std::isfinite(static_cast<double>(ratio))) return clamped;
    const long double k = std::round(ratio);
    long double q = static_cast<long double>(min) + k * static_cast<long double>(step);
    if (q < static_cast<long double>(min)) q = static_cast<long double>(min);
    if (q > static_cast<long double>(max)) q = static_cast<long double>(max);
    const double out = static_cast<double>(q);
    if (!std::isfinite(out)) return clamped;
    return std::clamp(out, min, max);
}

std::string FormatSliderV4(double value, double step, const std::string& unit) {
    if (!std::isfinite(value)) return std::string();
    if (value == 0.0) value = 0.0; // normalise -0
    int decimals = DecimalsFor(std::fabs(value));
    if (std::isfinite(step) && step > 0.0) decimals = (std::max)(decimals, DecimalsFor(step));
    decimals = std::clamp(decimals, 0, 9);
    char buf[96];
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

std::string MakeOpIdV4(const std::string& session, std::uint64_t counter) {
    std::ostringstream oss;
    oss << 'o' << session << ':' << std::hex << counter;
    return oss.str();
}

std::string MakeGestureIdV4(const std::string& session, std::uint64_t counter) {
    std::ostringstream oss;
    oss << 'g' << session << ':' << std::hex << counter;
    return oss.str();
}

SpacerLayoutPlanV4 PlanSpacerLayoutV4(bool has_spacer_slot, bool visible, bool grow,
                                      bool has_main_slider) {
    SpacerLayoutPlanV4 plan;
    if (!has_spacer_slot) {
        plan.spacer_track = TrackKindV4::Auto;
    } else if (!visible) {
        plan.spacer_track = TrackKindV4::Zero;
    } else if (grow) {
        plan.spacer_track = TrackKindV4::Star;
    } else {
        plan.spacer_track = TrackKindV4::Auto;
    }
    if (!has_main_slider) {
        plan.main_track = TrackKindV4::Auto;
        plan.main_width = 0.0;
    } else if (has_spacer_slot && grow && visible) {
        // Grow spacer owns the free space; slider keeps a compact fixed column.
        plan.main_track = TrackKindV4::Auto;
        plan.main_width = 120.0;
    } else {
        // No spacer / fixed spacer / hidden grow spacer: slider takes the Star
        // column so items to its right stay right-aligned at the row edge.
        plan.main_track = TrackKindV4::Star;
        plan.main_width = 0.0;
    }
    return plan;
}

std::vector<ProviderSectionPlanV4> PlanProviderSectionsV4(
    const std::vector<ProviderModelV4>& providers) {
    std::vector<ProviderSectionPlanV4> sections;
    for (std::size_t pi = 0; pi < providers.size(); ++pi) {
        const auto& provider = providers[pi];
        if (provider.groups.empty()) continue; // no groups -> no empty section
        ProviderSectionPlanV4 section;
        section.provider_index = pi;
        section.group_indices.reserve(provider.groups.size());
        for (std::size_t gi = 0; gi < provider.groups.size(); ++gi) {
            section.group_indices.push_back(gi);
        }
        sections.push_back(std::move(section));
    }
    return sections;
}

// ---------------------------------------------------------------------------
// ItemStateV4
// ---------------------------------------------------------------------------

void ItemStateV4::ResetLocal() {
    ClearMainPending(*this);
    ClearQueuedCommit(*this);
    stale_pending_op.clear();
    more_inflight = false;
    more_op_id.clear();
    more_since_ms = 0;
    ClearGesture(*this);
    has_preview = false;
    preview_value = 0.0;
}

bool ItemStateV4::IsInteractive() const {
    return online && item.props.visible && item.props.enabled && !item.props.busy;
}

bool ItemStateV4::HasMainPending() const {
    const bool snapshot_pending = item.has_pending && IsInteractive() &&
        (stale_pending_op.empty() || item.pending.op_id != stale_pending_op);
    return local_pending || snapshot_pending;
}

bool ItemStateV4::PendingForDisplay() const {
    return HasMainPending() || has_queued_commit || more_inflight;
}

double ItemStateV4::DisplaySliderValue() const {
    if (has_preview) return preview_value;
    if (local_pending && local_kind == PendingKindV4::Commit) return pending_desired_number;
    if (IsInteractive() && item.has_pending && item.pending.is_commit() &&
        (stale_pending_op.empty() || item.pending.op_id != stale_pending_op)) {
        return item.pending.desired_number;
    }
    return item.props.slider.value;
}

void ItemStateV4::ApplySnapshot(const ItemModelV4& incoming, bool provider_online,
                                std::uint64_t now_ms, std::uint64_t link_generation_in) {
    if (!has_link || link_generation != link_generation_in) {
        ResetLocal();
    }
    has_link = true;
    link_generation = link_generation_in;
    online = provider_online;

    if (local_pending && (local_kind == PendingKindV4::Toggle || local_kind == PendingKindV4::Commit)) {
        const bool ack = incoming.state_rev > pending_base_rev &&
                         incoming.has_ack && incoming.ack_op_id == local_op_id;
        const bool superseded = incoming.has_pending &&
                                incoming.pending.op_id != local_op_id;
        if (ack || superseded) {
            const bool was_commit = local_kind == PendingKindV4::Commit;
            ClearMainPending(*this);
            if (was_commit) {
                if (dragging) {
                    // A newer gesture is in progress: its live preview wins
                    // over the older authoritative value.
                } else if (has_queued_commit) {
                    has_preview = true;
                    preview_value = queued_commit_value;
                } else {
                    has_preview = false;
                    preview_value = 0.0;
                }
            }
            if (!dragging) ClearGesture(*this);
        }
    }

    item = incoming;
    if (stale_pending_op.size() > 0 &&
        !(incoming.has_pending && incoming.pending.op_id == stale_pending_op)) {
        stale_pending_op.clear();
    }

    // Never adopt the Hub pending.deadline into the local deadline: the Hub
    // computes it from time.monotonic(), while this renderer uses Unix epoch
    // milliseconds. The two clocks are different time bases; comparing them
    // made echoed pending operations expire almost immediately. The local
    // kPendingTimeoutMs deadline started by Begin/AdoptToggle/Commit is the
    // renderer's only timeout authority; a later matching authoritative ack
    // still converges even after that local timeout.
    (void)now_ms;

    if (!online || !item.props.visible || !item.props.enabled || item.props.busy) {
        ResetLocal();
    }
}

bool ItemStateV4::Tick(std::uint64_t now_ms) {
    bool changed = false;
    if (local_pending && now_ms >= pending_deadline_ms) {
        const bool was_commit = local_kind == PendingKindV4::Commit;
        if (local_kind == PendingKindV4::Toggle || local_kind == PendingKindV4::Commit) {
            stale_pending_op = local_op_id;
        }
        const bool was_dragging = dragging;
        ClearMainPending(*this);
        if (!was_dragging) ClearGesture(*this);
        if (was_commit) {
            if (was_dragging) {
                // Keep the active newer gesture untouched.
            } else if (has_queued_commit) {
                has_preview = true;
                preview_value = queued_commit_value;
            } else {
                has_preview = false;
                preview_value = 0.0;
            }
        }
        changed = true;
    }
    if (more_inflight && now_ms >= more_since_ms + kEphemeralTimeoutMs) {
        more_inflight = false;
        more_op_id.clear();
        more_since_ms = 0;
        changed = true;
    }
    return changed;
}

bool ItemStateV4::KeyboardCommitReady(std::uint64_t now_ms) const {
    return dragging && !pointer_down && commit_dirty &&
           now_ms >= last_value_input_ms + kKeyboardCommitIdleMs;
}

bool ItemStateV4::MoreTimedOut(std::uint64_t now_ms) const {
    return more_inflight && now_ms >= more_since_ms + kEphemeralTimeoutMs;
}

bool ItemStateV4::BeginClick(std::uint64_t now_ms, const std::string& op_id,
                             EventV4* out, std::string* err) {
    if (err) err->clear();
    if (!out) return Fail(err, "invalid_argument");
    bool ok_kind = false;
    if (item.kind == "v4.button") ok_kind = true;
    else if (item.kind == "v4.slider_trailing_button" &&
             item.props.trailing_mode == TrailingModeV4::Click) ok_kind = true;
    if (!ok_kind) return Fail(err, "unsupported_event");
    if (!IsInteractive()) return Fail(err, "disabled");
    if (HasMainPending()) return Fail(err, "pending");
    if (op_id.empty()) return Fail(err, "invalid_op_id");

    *out = EventV4{};
    out->type = "click";
    out->item_id = item.id;
    out->op_id = op_id;
    local_pending = true;
    local_kind = PendingKindV4::Click;
    local_op_id = op_id;
    pending_base_rev = item.state_rev;
    pending_desired_bool = false;
    pending_desired_number = 0.0;
    pending_since_ms = now_ms;
    pending_deadline_ms = now_ms + kEphemeralTimeoutMs;
    return true;
}

bool ItemStateV4::BeginToggle(std::uint64_t now_ms, const std::string& op_id,
                              EventV4* out, std::string* err) {
    if (err) err->clear();
    if (!out) return Fail(err, "invalid_argument");
    bool ok_kind = item.kind == "v4.state_button" || item.kind == "v4.split_state_button";
    if (item.kind == "v4.slider_trailing_button" && item.props.trailing_mode == TrailingModeV4::Toggle) {
        ok_kind = true;
    }
    if (!ok_kind) return Fail(err, "unsupported_event");
    if (!IsInteractive()) return Fail(err, "disabled");
    if (HasMainPending()) return Fail(err, "pending");
    if (op_id.empty()) return Fail(err, "invalid_op_id");

    const bool desired = !item.props.checked;
    *out = EventV4{};
    out->type = "toggle";
    out->item_id = item.id;
    out->op_id = op_id;
    out->has_value = true;
    out->bool_value = desired;
    local_pending = true;
    local_kind = PendingKindV4::Toggle;
    local_op_id = op_id;
    pending_base_rev = item.state_rev;
    pending_desired_bool = desired;
    pending_desired_number = 0.0;
    pending_since_ms = now_ms;
    pending_deadline_ms = now_ms + kPendingTimeoutMs;
    return true;
}

bool ItemStateV4::AdoptToggle(std::uint64_t now_ms, const std::string& op_id, bool desired,
                              EventV4* out, std::string* err) {
    if (err) err->clear();
    if (!out) return Fail(err, "invalid_argument");
    bool ok_kind = item.kind == "v4.state_button" || item.kind == "v4.split_state_button";
    if (item.kind == "v4.slider_trailing_button" && item.props.trailing_mode == TrailingModeV4::Toggle) {
        ok_kind = true;
    }
    if (!ok_kind) return Fail(err, "unsupported_event");
    if (!IsInteractive()) return Fail(err, "disabled");
    if (HasMainPending()) return Fail(err, "pending");
    if (op_id.empty()) return Fail(err, "invalid_op_id");
    if (desired == item.props.checked) return Fail(err, "no_change");
    *out = EventV4{};
    out->type = "toggle";
    out->item_id = item.id;
    out->op_id = op_id;
    out->has_value = true;
    out->bool_value = desired;
    local_pending = true;
    local_kind = PendingKindV4::Toggle;
    local_op_id = op_id;
    pending_base_rev = item.state_rev;
    pending_desired_bool = desired;
    pending_desired_number = 0.0;
    pending_since_ms = now_ms;
    pending_deadline_ms = now_ms + kPendingTimeoutMs;
    return true;
}

bool ItemStateV4::BeginMore(std::uint64_t now_ms, const std::string& op_id,
                            EventV4* out, std::string* err) {
    if (err) err->clear();
    if (!out) return Fail(err, "invalid_argument");
    if (!IsInteractive()) return Fail(err, "disabled");
    if (item.kind != "v4.split_state_button") return Fail(err, "unsupported_event");
    if (!item.props.more_enabled) return Fail(err, "disabled");
    if (more_inflight) return Fail(err, "pending");
    if (op_id.empty()) return Fail(err, "invalid_op_id");

    *out = EventV4{};
    out->type = "more";
    out->item_id = item.id;
    out->op_id = op_id;
    more_inflight = true;
    more_op_id = op_id;
    more_since_ms = now_ms;
    return true;
}

bool ItemStateV4::BeginSliderGesture(std::uint64_t now_ms, const std::string& gesture_id_in,
                                     bool pointer, std::string* err) {
    if (err) err->clear();
    if (!IsInteractive()) return Fail(err, "disabled");
    if (item.kind != "v4.slider") return Fail(err, "unsupported_event");
    if (HasMainPending()) return Fail(err, "pending");
    if (dragging) return Fail(err, "active_gesture");
    if (gesture_id_in.empty()) return Fail(err, "invalid_gesture_id");
    dragging = true;
    pointer_down = pointer;
    gesture_id = gesture_id_in;
    commit_dirty = false;
    has_preview = false;
    preview_value = item.props.slider.value;
    last_change_sent_ms = 0;
    last_value_input_ms = now_ms;
    return true;
}

bool ItemStateV4::OnSliderPointerPressed(std::uint64_t now_ms, const std::string& gesture_id_in,
                                         std::string* err) {
    if (dragging && !pointer_down) {
        // A pointer press cancels an unconfirmed keyboard preview without
        // fabricating a commit for the abandoned gesture.
        DiscardSliderGesture();
    }
    return BeginSliderGesture(now_ms, gesture_id_in, true, err);
}

bool ItemStateV4::UpdateSliderValue(double raw_value, std::uint64_t now_ms,
                                    EventV4* out_change, bool* emit_change,
                                    std::string* err) {
    if (err) err->clear();
    if (emit_change) *emit_change = false;
    if (!dragging) return Fail(err, "no_gesture");
    if (!IsInteractive()) {
        DiscardSliderGesture();
        return Fail(err, "disabled");
    }
    const double q = QuantizeSliderV4(item.props.slider.min, item.props.slider.max,
                                      item.props.slider.step, raw_value);
    preview_value = q;
    has_preview = true;
    commit_dirty = true;
    last_value_input_ms = now_ms;
    const bool emit = last_change_sent_ms == 0 ||
                      now_ms >= last_change_sent_ms + kChangeThrottleMs;
    if (emit) {
        last_change_sent_ms = now_ms;
        if (emit_change) *emit_change = true;
        if (out_change) {
            *out_change = EventV4{};
            out_change->type = "change";
            out_change->item_id = item.id;
            out_change->gesture_id = gesture_id;
            out_change->has_value = true;
            out_change->number_value = q;
        }
    }
    return true;
}

bool ItemStateV4::CommitSlider(std::uint64_t now_ms, const std::string& op_id,
                               EventV4* out_commit, std::string* err) {
    if (err) err->clear();
    if (!dragging) return Fail(err, "no_gesture");
    if (!IsInteractive()) {
        DiscardSliderGesture();
        return Fail(err, "disabled");
    }
    if (!commit_dirty) {
        DiscardSliderGesture();
        return Fail(err, "no_change");
    }
    if (HasMainPending()) {
        DiscardSliderGesture();
        return Fail(err, "pending");
    }
    if (op_id.empty()) return Fail(err, "invalid_op_id");

    const double q = QuantizeSliderV4(item.props.slider.min, item.props.slider.max,
                                      item.props.slider.step, preview_value);
    if (out_commit) {
        *out_commit = EventV4{};
        out_commit->type = "commit";
        out_commit->item_id = item.id;
        out_commit->op_id = op_id;
        out_commit->gesture_id = gesture_id;
        out_commit->has_value = true;
        out_commit->number_value = q;
    }
    local_pending = true;
    local_kind = PendingKindV4::Commit;
    local_op_id = op_id;
    pending_base_rev = item.state_rev;
    pending_desired_bool = false;
    pending_desired_number = q;
    pending_since_ms = now_ms;
    pending_deadline_ms = now_ms + kPendingTimeoutMs;
    dragging = false;
    pointer_down = false;
    commit_dirty = false;
    has_preview = true;
    preview_value = q;
    return true;
}

bool ItemStateV4::AdoptCommit(std::uint64_t now_ms, const std::string& op_id,
                              const std::string& gesture_id_in, double value,
                              EventV4* out_commit, std::string* err) {
    if (err) err->clear();
    if (!out_commit) return Fail(err, "invalid_argument");
    if (!IsInteractive()) return Fail(err, "disabled");
    if (item.kind != "v4.slider") return Fail(err, "unsupported_event");
    if (HasMainPending()) return Fail(err, "pending");
    if (op_id.empty() || gesture_id_in.empty()) return Fail(err, "invalid_id");
    if (!std::isfinite(value)) return Fail(err, "invalid_number");
    const double q = QuantizeSliderV4(item.props.slider.min, item.props.slider.max,
                                      item.props.slider.step, value);
    const double tol = 1e-6 * (std::max)(1.0, std::fabs(item.props.slider.step));
    if (std::fabs(q - value) > tol) return Fail(err, "not_quantized");
    *out_commit = EventV4{};
    out_commit->type = "commit";
    out_commit->item_id = item.id;
    out_commit->op_id = op_id;
    out_commit->gesture_id = gesture_id_in;
    out_commit->has_value = true;
    out_commit->number_value = q;
    local_pending = true;
    local_kind = PendingKindV4::Commit;
    local_op_id = op_id;
    pending_base_rev = item.state_rev;
    pending_desired_bool = false;
    pending_desired_number = q;
    pending_since_ms = now_ms;
    pending_deadline_ms = now_ms + kPendingTimeoutMs;
    dragging = false;
    pointer_down = false;
    gesture_id = gesture_id_in;
    commit_dirty = false;
    has_preview = true;
    preview_value = q;
    return true;
}

bool ItemStateV4::AdoptCommitLatest(std::uint64_t now_ms, const std::string& op_id,
                                    const std::string& gesture_id_in, double value,
                                    EventV4* out_commit, bool* out_queued,
                                    std::string* err) {
    if (err) err->clear();
    if (out_queued) *out_queued = false;
    if (!out_commit) return Fail(err, "invalid_argument");
    if (!IsInteractive()) return Fail(err, "disabled");
    if (item.kind != "v4.slider") return Fail(err, "unsupported_event");
    if (op_id.empty() || gesture_id_in.empty()) return Fail(err, "invalid_id");
    if (!std::isfinite(value)) return Fail(err, "invalid_number");
    const double q = QuantizeSliderV4(item.props.slider.min, item.props.slider.max,
                                      item.props.slider.step, value);
    const double tol = 1e-6 * (std::max)(1.0, std::fabs(item.props.slider.step));
    if (std::fabs(q - value) > tol) return Fail(err, "not_quantized");

    *out_commit = EventV4{};
    if (HasMainPending() || has_queued_commit) {
        // Latest-wins: keep only the newest desired value; the in-flight
        // commit (or the live Hub pending slot) keeps its own opId. The
        // renderer promotes this queued value once the slot is free.
        has_queued_commit = true;
        queued_commit_value = q;
        queued_commit_op_id = op_id;
        queued_commit_gesture_id = gesture_id_in;
        dragging = false;
        pointer_down = false;
        gesture_id = gesture_id_in;
        commit_dirty = false;
        has_preview = true;
        preview_value = q;
        if (out_queued) *out_queued = true;
        return true;
    }

    out_commit->type = "commit";
    out_commit->item_id = item.id;
    out_commit->op_id = op_id;
    out_commit->gesture_id = gesture_id_in;
    out_commit->has_value = true;
    out_commit->number_value = q;
    local_pending = true;
    local_kind = PendingKindV4::Commit;
    local_op_id = op_id;
    pending_base_rev = item.state_rev;
    pending_desired_bool = false;
    pending_desired_number = q;
    pending_since_ms = now_ms;
    pending_deadline_ms = now_ms + kPendingTimeoutMs;
    dragging = false;
    pointer_down = false;
    gesture_id = gesture_id_in;
    commit_dirty = false;
    has_preview = true;
    preview_value = q;
    return true;
}

bool ItemStateV4::PromoteQueuedCommit(std::uint64_t now_ms, EventV4* out_commit) {
    if (!out_commit) return false;
    if (!has_queued_commit || local_pending || dragging) return false;
    if (!IsInteractive()) return false;
    // A live snapshot pending from the Hub still occupies the single pending
    // slot; wait until it clears or is known stale from our own timeout/reject.
    if (item.has_pending &&
        (stale_pending_op.empty() || item.pending.op_id != stale_pending_op)) {
        return false;
    }
    if (queued_commit_op_id.empty() || queued_commit_gesture_id.empty() ||
        !std::isfinite(queued_commit_value)) {
        ClearQueuedCommit(*this);
        return false;
    }

    const double q = queued_commit_value;
    *out_commit = EventV4{};
    out_commit->type = "commit";
    out_commit->item_id = item.id;
    out_commit->op_id = queued_commit_op_id;
    out_commit->gesture_id = queued_commit_gesture_id;
    out_commit->has_value = true;
    out_commit->number_value = q;

    local_pending = true;
    local_kind = PendingKindV4::Commit;
    local_op_id = queued_commit_op_id;
    pending_base_rev = item.state_rev;
    pending_desired_bool = false;
    pending_desired_number = q;
    pending_since_ms = now_ms;
    pending_deadline_ms = now_ms + kPendingTimeoutMs;
    dragging = false;
    pointer_down = false;
    gesture_id = queued_commit_gesture_id;
    commit_dirty = false;
    has_preview = true;
    preview_value = q;
    ClearQueuedCommit(*this);
    return true;
}

bool ItemStateV4::OnSliderPointerReleased(std::uint64_t now_ms, const std::string& op_id,
                                          EventV4* out_commit, bool* committed,
                                          std::string* err) {
    if (err) err->clear();
    if (committed) *committed = false;
    if (!dragging) return false;
    if (!pointer_down) return false; // capture-lost after normal release: already handled
    pointer_down = false;
    if (!commit_dirty) {
        DiscardSliderGesture();
        return true;
    }
    const bool ok = CommitSlider(now_ms, op_id, out_commit, err);
    if (committed) *committed = ok;
    return true;
}

bool ItemStateV4::OnSliderPointerCanceled() {
    if (!dragging || !pointer_down) return false;
    DiscardSliderGesture();
    return true;
}

void ItemStateV4::DiscardSliderGesture() {
    const bool commit_pending = local_pending && local_kind == PendingKindV4::Commit;
    ClearGesture(*this);
    if (!commit_pending) {
        has_preview = false;
        preview_value = item.props.slider.value;
    }
}

bool ItemStateV4::OnEventResult(const std::string& op_id, bool accepted,
                                std::uint64_t now_ms) {
    (void)now_ms;
    if (op_id.empty()) return false;
    if (local_pending && local_op_id == op_id) {
        if (local_kind == PendingKindV4::Click) {
            ClearMainPending(*this);
            return true;
        }
        if (local_kind == PendingKindV4::Toggle || local_kind == PendingKindV4::Commit) {
            if (!accepted) {
                const bool was_commit = local_kind == PendingKindV4::Commit;
                const bool was_dragging = dragging;
                stale_pending_op = local_op_id;
                ClearMainPending(*this);
                if (!was_dragging) ClearGesture(*this);
                if (was_commit) {
                    if (was_dragging) {
                        // Preserve the newer gesture's live preview.
                    } else if (has_queued_commit) {
                        has_preview = true;
                        preview_value = queued_commit_value;
                    } else {
                        has_preview = false;
                        preview_value = 0.0;
                    }
                }
                return true;
            }
            return false; // accepted: wait for matching ack or timeout
        }
    }
    if (more_inflight && more_op_id == op_id) {
        more_inflight = false;
        more_op_id.clear();
        more_since_ms = 0;
        return true;
    }
    return false;
}

} // namespace wcbv4
