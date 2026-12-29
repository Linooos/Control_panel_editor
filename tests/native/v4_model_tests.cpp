// Pure-logic tests for the v4 renderer state machine (deck_v4_model.*).
// Host build: Zig C++17/20, guest build: MSVC C++20. No WinRT required.
#include <cmath>
#include <cstdint>
#include <iostream>
#include <string>
#include <vector>

#include "deck_control_v4.h"
#include "deck_snapshot_v4.h"
#include "deck_v4_model.h"
#include "deck_v4_wait.h"

namespace {

int g_checks = 0;
int g_failures = 0;

void CheckImpl(bool ok, const char* expr, const char* file, int line) {
    ++g_checks;
    if (!ok) {
        ++g_failures;
        std::cerr << "FAIL " << file << ":" << line << ": " << expr << "\n";
    }
}

#define CHECK(expr) CheckImpl(static_cast<bool>(expr), #expr, __FILE__, __LINE__)

std::string Hex4(std::uint32_t cp) {
    static const char* hex = "0123456789abcdef";
    std::string s = "\\u";
    for (int shift = 12; shift >= 0; shift -= 4) s.push_back(hex[(cp >> shift) & 0xF]);
    return s;
}

wcbv4::ItemModelV4 MakeModel(const std::string& kind, const std::string& props,
                             std::int64_t rev = 1, const std::string& id = "it") {
    ItemV4 raw;
    raw.id = id;
    raw.slot = "main";
    raw.kind = kind;
    raw.state_rev = rev;
    raw.props_json = props;
    wcbv4::ItemModelV4 m;
    m.id = id;
    m.slot = "main";
    m.kind = kind;
    m.state_rev = rev;
    std::string err;
    const bool ok = wcbv4::ParseItemPropsV4(raw, &m.props, &err);
    CheckImpl(ok, ("ParseItemPropsV4 success (" + err + ")").c_str(), __FILE__, __LINE__);
    return m;
}

std::string StateButtonProps(bool checked, const std::string& extra = "") {
    std::string p = "{\"label\":\"WiFi\",\"glyph\":\"" + Hex4(0xE713) + "\",\"checked\":";
    p += checked ? "true" : "false";
    if (!extra.empty()) p += "," + extra;
    p += "}";
    return p;
}

std::string SliderProps(double value, const std::string& extra = "",
                        double min = 0.0, double max = 100.0, double step = 5.0) {
    auto n = [](double d) {
        std::string s = std::to_string(d);
        while (s.size() > 1 && s.back() == '0') s.pop_back();
        if (!s.empty() && s.back() == '.') s.pop_back();
        return s;
    };
    std::string p = "{\"min\":" + n(min) + ",\"max\":" + n(max) + ",\"step\":" + n(step) +
                    ",\"value\":" + n(value);
    if (!extra.empty()) p += "," + extra;
    p += "}";
    return p;
}

bool EventValid(const wcbv4::EventV4& ev) {
    const std::string json = wcbv4::BuildEventJsonV4(ev);
    std::string code, path;
    const bool ok = validate_event_json(json, &code, &path);
    if (!ok) std::cerr << "invalid event json: " << json << " code=" << code << " path=" << path << "\n";
    return ok;
}

const char* kAllTemplatesSnapshot = R"json({
  "schemaVersion": 4,
  "seq": 12,
  "truncated": false,
  "providers": [{
    "id": "p3.demo",
    "title": "P3 Demo",
    "order": 10,
    "online": true,
    "groups": [
      {
        "id": "fan", "title": "Fan", "template": "v4.slider_row",
        "items": [
          {"id": "duty", "slot": "main", "kind": "v4.slider", "stateRev": 7,
           "props": {"min": 0, "max": 100, "step": 5, "value": 40, "unit": "%", "automationName": "Fan duty"},
           "pending": {"opId": "remote:1", "type": "commit", "desired": 45, "deadline": 1700000000.0}},
          {"id": "lead", "slot": "lead", "kind": "v4.icon", "stateRev": 1, "props": {"glyph": "\uE713"}},
          {"id": "trail", "slot": "trail", "kind": "v4.slider_trailing_button", "stateRev": 2,
           "props": {"mode": "toggle", "glyph": "\uE721", "checked": false}},
          {"id": "val", "slot": "value", "kind": "v4.text", "stateRev": 1,
           "props": {"text": "auto", "typography": "caption", "tone": "secondary"}},
          {"id": "gap", "slot": "spacer", "kind": "v4.spacer", "stateRev": 1,
           "props": {"width": 24, "visible": true}}
        ]
      },
      {
        "id": "fanstate", "title": "Fan state", "template": "v4.slider_with_state",
        "items": [
          {"id": "duty", "slot": "main", "kind": "v4.slider", "stateRev": 1,
           "props": {"min": 0, "max": 10, "step": 1, "value": 3}},
          {"id": "power", "slot": "state", "kind": "v4.state_button", "stateRev": 1,
           "props": {"label": "Power", "glyph": "\uE7E8", "checked": false, "variant": "accent"}}
        ]
      },
      {
        "id": "action", "title": "Action", "template": "v4.action_tile",
        "items": [
          {"id": "go", "slot": "action", "kind": "v4.button", "stateRev": 1,
           "props": {"label": "Run", "glyph": "\uE768"}},
          {"id": "badge", "slot": "badge", "kind": "v4.icon", "stateRev": 1,
           "props": {"glyph": "\uE945", "size": "small", "tone": "accent"}},
          {"id": "caption", "slot": "label", "kind": "v4.text", "stateRev": 1,
           "props": {"text": "Do it", "typography": "caption"}}
        ]
      },
      {
        "id": "split", "title": "Split", "template": "v4.split_tile",
        "items": [
          {"id": "wifi", "slot": "action", "kind": "v4.split_state_button", "stateRev": 1,
           "props": {"label": "WiFi", "glyph": "\uE713", "checked": true,
                     "moreGlyph": "\uE70F", "moreEnabled": true}}
        ]
      },
      {
        "id": "info", "title": "Info", "template": "v4.info_row",
        "items": [
          {"id": "lead", "slot": "lead", "kind": "v4.icon", "stateRev": 1,
           "props": {"glyph": "\uE777", "tone": "success"}},
          {"id": "txt", "slot": "text", "kind": "v4.text", "stateRev": 1,
           "props": {"text": "Line1\nLine2", "typography": "body", "maxLines": 2}},
          {"id": "act", "slot": "action", "kind": "v4.button", "stateRev": 1,
           "props": {"label": "Open", "variant": "subtle"}}
        ]
      }
    ]
  }]
})json";

void TestParseProps() {
    {
        ItemV4 raw; raw.id = "a"; raw.slot = "action"; raw.kind = "v4.button"; raw.state_rev = 3;
        raw.props_json = std::string("{\"label\":\"Play \\\"now\\\"\",\"glyph\":\"") + Hex4(0xE768) +
                         "\",\"variant\":\"accent\",\"status\":\"warning\",\"statusText\":\"Hot\"}";
        wcbv4::ItemPropsV4 p;
        std::string err;
        CHECK(wcbv4::ParseItemPropsV4(raw, &p, &err));
        CHECK(p.kind == "v4.button");
        CHECK(p.label == "Play \"now\"");
        CHECK(p.glyph == "\xEE\x9D\xA8");
        CHECK(p.variant == "accent");
        CHECK(p.visible && p.enabled && !p.busy);
        CHECK(p.status == "warning" && p.status_text == "Hot");
        CHECK(p.tone == "default");
    }
    {
        ItemV4 raw; raw.kind = "v4.state_button"; raw.props_json = StateButtonProps(true, "\"busy\":true,\"moreEnabled\":false");
        // moreEnabled is not allowed on state_button: parser must fail closed.
        wcbv4::ItemPropsV4 p; std::string err;
        CHECK(!wcbv4::ParseItemPropsV4(raw, &p, &err));
        raw.props_json = StateButtonProps(true, "\"busy\":true,\"variant\":\"danger\",\"automationName\":\"WiFi toggle\"");
        CHECK(wcbv4::ParseItemPropsV4(raw, &p, &err));
        CHECK(p.checked && p.busy && p.variant == "danger");
        CHECK(p.automation_name == "WiFi toggle");
        CHECK(!p.more_glyph.size() && p.more_enabled);
    }
    {
        ItemV4 raw; raw.kind = "v4.split_state_button";
        raw.props_json = std::string("{\"label\":\"BT\",\"glyph\":\"") + Hex4(0xE713) +
                         "\",\"checked\":false,\"moreGlyph\":\"" + Hex4(0xE70F) +
                         "\",\"moreEnabled\":false,\"variant\":\"subtle\"}";
        wcbv4::ItemPropsV4 p; std::string err;
        CHECK(wcbv4::ParseItemPropsV4(raw, &p, &err));
        CHECK(!p.checked && !p.more_enabled);
        CHECK(p.more_glyph == "\xEE\x9C\x8F");
        CHECK(p.has_more_glyph);
        CHECK(p.variant == "subtle");
    }
    {
        ItemV4 raw; raw.kind = "v4.icon";
        raw.props_json = std::string("{\"glyph\":\"") + Hex4(0xE777) + "\",\"size\":\"large\",\"tone\":\"success\",\"visible\":false}";
        wcbv4::ItemPropsV4 p; std::string err;
        CHECK(wcbv4::ParseItemPropsV4(raw, &p, &err));
        CHECK(p.glyph == "\xEE\x9D\xB7");
        CHECK(p.icon_size == "large" && p.tone == "success" && !p.visible);
        ItemV4 bad; bad.kind = "v4.icon"; bad.props_json = "{\"size\":\"large\"}";
        CHECK(!wcbv4::ParseItemPropsV4(bad, &p, &err));
        bad.props_json = "{\"glyph\":\"\\uE777\",\"visible\":1}";
        CHECK(!wcbv4::ParseItemPropsV4(bad, &p, &err));
    }
    {
        ItemV4 raw; raw.kind = "v4.text";
        raw.props_json = "{\"text\":\"Line1\\nLine2 \xF0\x9F\x98\x80\",\"typography\":\"title\",\"tone\":\"accent\",\"maxLines\":2,\"automationName\":\"Info\"}";
        wcbv4::ItemPropsV4 p; std::string err;
        CHECK(wcbv4::ParseItemPropsV4(raw, &p, &err));
        CHECK(p.text == std::string("Line1\nLine2 \xF0\x9F\x98\x80"));
        CHECK(p.typography == "title" && p.tone == "accent" && p.max_lines == 2);
        CHECK(p.automation_name == "Info");
        ItemV4 surrogate; surrogate.kind = "v4.text";
        surrogate.props_json = "{\"text\":\"\\uD83D\\uDE00\"}";
        CHECK(wcbv4::ParseItemPropsV4(surrogate, &p, &err));
        CHECK(p.text == "\xF0\x9F\x98\x80");
        surrogate.props_json = "{\"text\":\"\\uD83D\"}";
        CHECK(!wcbv4::ParseItemPropsV4(surrogate, &p, &err));
        surrogate.props_json = "{}";
        CHECK(!wcbv4::ParseItemPropsV4(surrogate, &p, &err));
    }
    {
        ItemV4 raw; raw.kind = "v4.slider";
        raw.props_json = SliderProps(12.5, "\"unit\":\"%\",\"showValue\":false,\"busy\":true,\"enabled\":true", -10, 50, 0.5);
        wcbv4::ItemPropsV4 p; std::string err;
        CHECK(wcbv4::ParseItemPropsV4(raw, &p, &err));
        CHECK(p.slider.min == -10.0 && p.slider.max == 50.0 && p.slider.step == 0.5 && p.slider.value == 12.5);
        CHECK(p.slider.unit == "%" && !p.slider.show_value);
        CHECK(p.busy && p.enabled);
        raw.props_json = "{\"min\":0,\"max\":10,\"step\":1}";
        CHECK(!wcbv4::ParseItemPropsV4(raw, &p, &err));
        raw.props_json = "{\"min\":0,\"max\":10,\"step\":0,\"value\":5}";
        CHECK(!wcbv4::ParseItemPropsV4(raw, &p, &err));
    }
    {
        ItemV4 raw; raw.kind = "v4.slider_trailing_button";
        raw.props_json = std::string("{\"mode\":\"click\",\"glyph\":\"") + Hex4(0xE721) + "\"}";
        wcbv4::ItemPropsV4 p; std::string err;
        CHECK(wcbv4::ParseItemPropsV4(raw, &p, &err));
        CHECK(p.trailing_mode == wcbv4::TrailingModeV4::Click);
        CHECK(p.trailing_glyph == "\xEE\x9C\xA1");
        raw.props_json = std::string("{\"mode\":\"toggle\",\"glyph\":\"") + Hex4(0xE721) + "\",\"checked\":true}";
        CHECK(wcbv4::ParseItemPropsV4(raw, &p, &err));
        CHECK(p.trailing_mode == wcbv4::TrailingModeV4::Toggle && p.checked);
        raw.props_json = std::string("{\"mode\":\"toggle\",\"glyph\":\"") + Hex4(0xE721) + "\"}";
        CHECK(!wcbv4::ParseItemPropsV4(raw, &p, &err));
        raw.props_json = std::string("{\"mode\":\"click\",\"glyph\":\"") + Hex4(0xE721) + "\",\"checked\":true}";
        CHECK(!wcbv4::ParseItemPropsV4(raw, &p, &err));
    }
    {
        ItemV4 raw; raw.kind = "v4.button";
        raw.props_json = "{\"label\":\"A\",\"label\":\"B\"}";
        wcbv4::ItemPropsV4 p; std::string err;
        CHECK(!wcbv4::ParseItemPropsV4(raw, &p, &err)); // duplicate keys fail in parser
        raw.props_json = "{\"label\":123}";
        CHECK(!wcbv4::ParseItemPropsV4(raw, &p, &err));
        raw.props_json = "{\"label\":\"A\",\"xaml\":\"<X/>\"}";
        CHECK(!wcbv4::ParseItemPropsV4(raw, &p, &err));
    }
    {
        wcbv4::ItemPropsV4 p; std::string err;
        ItemV4 s; s.kind = "v4.spacer"; s.id = "gap"; s.slot = "spacer";
        s.props_json = "{\"width\":24}";
        CHECK(wcbv4::ParseItemPropsV4(s, &p, &err));
        CHECK(p.kind == "v4.spacer" && p.spacer_width == 24.0 && !p.spacer_grow && p.visible);
        s.props_json = "{\"width\":0,\"grow\":true}";
        CHECK(wcbv4::ParseItemPropsV4(s, &p, &err));
        CHECK(p.spacer_width == 0.0 && p.spacer_grow);
        s.props_json = "{\"grow\":true,\"visible\":false}";
        CHECK(wcbv4::ParseItemPropsV4(s, &p, &err));
        CHECK(p.spacer_grow && p.spacer_width == 0.0 && !p.visible);
        s.props_json = "{\"width\":480,\"grow\":true}";
        CHECK(wcbv4::ParseItemPropsV4(s, &p, &err));
        CHECK(p.spacer_width == 480.0 && p.spacer_grow);
        s.props_json = "{\"width\":0}";
        CHECK(!wcbv4::ParseItemPropsV4(s, &p, &err));
        CHECK(err == "invalid_spacer");
        s.props_json = "{}";
        CHECK(!wcbv4::ParseItemPropsV4(s, &p, &err));
        CHECK(err == "invalid_spacer");
        s.props_json = "{\"width\":481}";
        CHECK(!wcbv4::ParseItemPropsV4(s, &p, &err));
        CHECK(err == "value_out_of_range");
        s.props_json = "{\"width\":true}";
        CHECK(!wcbv4::ParseItemPropsV4(s, &p, &err));
        CHECK(err == "invalid_number");
        s.props_json = "{\"width\":12,\"grow\":1}";
        CHECK(!wcbv4::ParseItemPropsV4(s, &p, &err));
        CHECK(err == "invalid_type");
        s.props_json = "{\"width\":12,\"enabled\":false}";
        CHECK(!wcbv4::ParseItemPropsV4(s, &p, &err));
        CHECK(err == "unknown_field");
    }
}

void TestUiModel() {
    SnapshotV4 snap;
    std::string perr;
    CHECK(parse_snapshot_v4(kAllTemplatesSnapshot, &snap, &perr));
    wcbv4::UiModelV4 model;
    std::string err;
    CHECK(wcbv4::BuildUiModelV4(snap, &model, &err));
    CHECK(model.seq == 12 && !model.truncated);
    CHECK(model.providers.size() == 1);
    if (model.providers.size() != 1) return;
    const auto& prov = model.providers[0];
    CHECK(prov.id == "p3.demo" && prov.title == "P3 Demo" && prov.online && prov.order == 10);
    CHECK(prov.groups.size() == 5);
    if (prov.groups.size() != 5) return;
    CHECK(prov.groups[0].template_id == "v4.slider_row");
    CHECK(prov.groups[0].items.size() == 5);
    CHECK(prov.groups[0].items[0].id == "duty" && prov.groups[0].items[0].props.slider.value == 40.0);
    CHECK(prov.groups[0].items[0].has_pending && prov.groups[0].items[0].pending.is_commit());
    CHECK(prov.groups[0].items[0].pending.desired_number == 45.0);
    CHECK(prov.groups[0].items[4].id == "gap" && prov.groups[0].items[4].slot == "spacer");
    CHECK(prov.groups[0].items[4].props.kind == "v4.spacer");
    CHECK(prov.groups[0].items[4].props.spacer_width == 24.0 &&
          !prov.groups[0].items[4].props.spacer_grow);
    CHECK(prov.groups[1].template_id == "v4.slider_with_state");
    CHECK(prov.groups[1].items[1].props.kind == "v4.state_button");
    CHECK(prov.groups[2].template_id == "v4.action_tile");
    CHECK(prov.groups[3].template_id == "v4.split_tile");
    CHECK(prov.groups[3].items[0].props.more_glyph == "\xEE\x9C\x8F");
    CHECK(prov.groups[4].template_id == "v4.info_row");
    CHECK(prov.groups[4].items[1].props.text == "Line1\nLine2");
    CHECK(prov.groups[4].items[1].props.max_lines == 2);
}

void TestFormattingAndQuantize() {
    CHECK(wcbv4::QuantizeSliderV4(0, 100, 5, 47.0) == 45.0);
    CHECK(wcbv4::QuantizeSliderV4(0, 100, 5, 48.0) == 50.0);
    CHECK(wcbv4::QuantizeSliderV4(0, 100, 5, -2.0) == 0.0);
    CHECK(wcbv4::QuantizeSliderV4(0, 100, 5, 120.0) == 100.0);
    CHECK(std::fabs(wcbv4::QuantizeSliderV4(0.25, 1.25, 0.5, 0.7) - 0.75) < 1e-12);
    CHECK(wcbv4::FormatSliderV4(40.0, 5.0, "%") == "40%");
    CHECK(wcbv4::FormatSliderV4(12.5, 0.5, "%") == "12.5%");
    CHECK(wcbv4::FormatSliderV4(0.75, 0.25, "") == "0.75");
    CHECK(wcbv4::FormatSliderV4(0.30000000000000004, 0.1, "") == "0.3");
    CHECK(wcbv4::FormatSliderV4(1000.0, 10.0, " ms") == "1000 ms");
    CHECK(wcbv4::FormatSliderV4(-0.0, 1.0, "") == "0");
    CHECK(wcbv4::MakeOpIdV4("s1a", 10) == "os1a:a");
    CHECK(wcbv4::MakeGestureIdV4("s1a", 255) == "gs1a:ff");
}

void TestEventSerialization() {
    {
        wcbv4::EventV4 ev; ev.type = "click"; ev.group_id = "g"; ev.item_id = "it"; ev.op_id = "op:1";
        CHECK(wcbv4::BuildEventJsonV4(ev) ==
              "{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"g\",\"itemId\":\"it\",\"opId\":\"op:1\"}");
        CHECK(EventValid(ev));
    }
    {
        wcbv4::EventV4 ev; ev.type = "toggle"; ev.group_id = "g"; ev.item_id = "it"; ev.op_id = "op:2";
        ev.has_value = true; ev.bool_value = true;
        CHECK(wcbv4::BuildEventJsonV4(ev) ==
              "{\"schemaVersion\":4,\"type\":\"toggle\",\"groupId\":\"g\",\"itemId\":\"it\",\"opId\":\"op:2\",\"value\":true}");
        CHECK(EventValid(ev));
    }
    {
        wcbv4::EventV4 ev; ev.type = "more"; ev.group_id = "g"; ev.item_id = "it"; ev.op_id = "op:3";
        CHECK(EventValid(ev));
        CHECK(wcbv4::BuildEventJsonV4(ev).find("\"value\"") == std::string::npos);
    }
    {
        wcbv4::EventV4 ev; ev.type = "change"; ev.group_id = "g"; ev.item_id = "it"; ev.gesture_id = "g:1";
        ev.has_value = true; ev.number_value = 12.5;
        CHECK(wcbv4::BuildEventJsonV4(ev) ==
              "{\"schemaVersion\":4,\"type\":\"change\",\"groupId\":\"g\",\"itemId\":\"it\",\"value\":12.5,\"gestureId\":\"g:1\"}");
        CHECK(EventValid(ev));
    }
    {
        wcbv4::EventV4 ev; ev.type = "commit"; ev.group_id = "g"; ev.item_id = "it"; ev.op_id = "op:4";
        ev.gesture_id = "g:2"; ev.has_value = true; ev.number_value = 0.3;
        CHECK(wcbv4::BuildEventJsonV4(ev) ==
              "{\"schemaVersion\":4,\"type\":\"commit\",\"groupId\":\"g\",\"itemId\":\"it\",\"opId\":\"op:4\",\"value\":0.3,\"gestureId\":\"g:2\"}");
        CHECK(EventValid(ev));
    }
}

void FillEvent(wcbv4::EventV4& ev, const std::string& group) {
    ev.group_id = group;
}

void TestToggleStateMachine() {
    wcbv4::ItemStateV4 st(MakeModel("v4.state_button", StateButtonProps(false)));
    st.ApplySnapshot(st.item, true, 1000, 1);
    CHECK(st.IsInteractive() && !st.HasMainPending() && !st.DisplayChecked());
    wcbv4::EventV4 ev; std::string err;
    CHECK(st.BeginToggle(1000, "op:1", &ev, &err));
    FillEvent(ev, "g");
    CHECK(ev.type == "toggle" && ev.bool_value && ev.op_id == "op:1");
    CHECK(EventValid(ev));
    CHECK(st.local_pending && st.DisplayChecked() == false); // no optimistic checked
    CHECK(st.PendingForDisplay());
    CHECK(!st.BeginToggle(1010, "op:2", &ev, &err)); // repeat ignored while pending
    CHECK(err == "pending");
    CHECK(!st.OnEventResult("op:1", true, 1020)); // accepted is not an ack
    CHECK(st.local_pending);

    // Unrelated ack and stale revision must not clear local pending.
    wcbv4::ItemModelV4 wrong = st.item;
    wrong.state_rev = 2; wrong.has_ack = true; wrong.ack_op_id = "other";
    st.ApplySnapshot(wrong, true, 1100, 1);
    CHECK(st.local_pending);
    wcbv4::ItemModelV4 stale = st.item;
    stale.state_rev = 1; stale.has_ack = true; stale.ack_op_id = "op:1";
    st.ApplySnapshot(stale, true, 1110, 1);
    CHECK(st.local_pending);

    // Matching ack with an incremented stateRev clears pending and adopts checked.
    wcbv4::ItemModelV4 ack = MakeModel("v4.state_button", StateButtonProps(true), 2);
    ack.has_ack = true; ack.ack_op_id = "op:1";
    st.ApplySnapshot(ack, true, 1200, 1);
    CHECK(!st.local_pending && !st.HasMainPending());
    CHECK(st.DisplayChecked() == true);
    CHECK(st.item.state_rev == 2);

    // Rejected event clears pending without changing authoritative checked.
    CHECK(st.BeginToggle(1300, "op:3", &ev, &err));
    CHECK(st.local_pending && st.DisplayChecked());
    CHECK(st.OnEventResult("op:3", false, 1310));
    CHECK(!st.local_pending && st.DisplayChecked());

    // Timeout returns to the last authoritative state.
    wcbv4::ItemModelV4 off = MakeModel("v4.state_button", StateButtonProps(false), 2);
    st.ApplySnapshot(off, true, 2000, 1);
    CHECK(st.BeginToggle(2000, "op:4", &ev, &err));
    CHECK(st.local_pending);
    CHECK(st.Tick(2000 + wcbv4::kPendingTimeoutMs - 1) == false);
    CHECK(st.local_pending);
    CHECK(st.Tick(2000 + wcbv4::kPendingTimeoutMs) == true);
    CHECK(!st.local_pending && !st.DisplayChecked());

    // Wrong revision with matching ackOpId never clears; invalidation does.
    CHECK(st.BeginToggle(3000, "op:5", &ev, &err));
    wcbv4::ItemModelV4 early = MakeModel("v4.state_button", StateButtonProps(true), 1);
    early.has_ack = true; early.ack_op_id = "op:5";
    st.ApplySnapshot(early, true, 3050, 1);
    CHECK(st.local_pending);
    st.ApplySnapshot(early, false, 3100, 1); // offline
    CHECK(!st.local_pending && !st.PendingForDisplay());
    st.ApplySnapshot(early, true, 3110, 1);
    CHECK(st.BeginToggle(3110, "op:6", &ev, &err));
    st.ApplySnapshot(st.item, true, 3120, 2); // reconnect generation
    CHECK(!st.local_pending);
}

void TestInvalidation() {
    const std::string base = StateButtonProps(false);
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.state_button", base));
        st.ApplySnapshot(st.item, true, 100, 1);
        wcbv4::EventV4 ev; std::string err;
        CHECK(st.BeginToggle(100, "op:1", &ev, &err));
        auto disabled = MakeModel("v4.state_button", StateButtonProps(false, "\"enabled\":false"));
        st.ApplySnapshot(disabled, true, 110, 1);
        CHECK(!st.local_pending && !st.IsInteractive());
        st.ApplySnapshot(MakeModel("v4.state_button", StateButtonProps(false, "\"busy\":true")), true, 120, 1);
        CHECK(!st.local_pending && !st.IsInteractive());
        st.ApplySnapshot(MakeModel("v4.state_button", StateButtonProps(false, "\"visible\":false")), true, 130, 1);
        CHECK(st.BeginToggle(130, "op:2", &ev, &err) == false);
    }
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.state_button", base));
        st.ApplySnapshot(st.item, true, 100, 1);
        wcbv4::EventV4 ev; std::string err;
        CHECK(st.BeginToggle(100, "op:1", &ev, &err));
        st.ApplySnapshot(st.item, true, 110, 0);
        CHECK(!st.local_pending);
        CHECK(st.BeginToggle(120, "op:2", &ev, &err));
        st.ApplySnapshot(st.item, true, 130, 1);
        CHECK(!st.local_pending);
    }
}

void TestSplitAndTrailing() {
    {
        const std::string props = std::string("{\"label\":\"WiFi\",\"glyph\":\"") + Hex4(0xE713) +
                                  "\",\"checked\":false,\"moreGlyph\":\"" + Hex4(0xE70F) + "\",\"moreEnabled\":true}";
        wcbv4::ItemStateV4 st(MakeModel("v4.split_state_button", props));
        st.ApplySnapshot(st.item, true, 100, 1);
        wcbv4::EventV4 mainEv, moreEv; std::string err;
        CHECK(st.BeginToggle(100, "op:main", &mainEv, &err));
        CHECK(mainEv.type == "toggle" && mainEv.bool_value && !st.DisplayChecked());
        CHECK(st.BeginMore(100, "op:more", &moreEv, &err));
        CHECK(moreEv.type == "more" && moreEv.op_id == "op:more");
        CHECK(st.more_inflight && st.local_pending);
        CHECK(!st.BeginMore(101, "op:more2", &moreEv, &err));
        CHECK(!st.BeginToggle(102, "op:main2", &mainEv, &err));
        CHECK(st.OnEventResult("op:more", true, 110));
        CHECK(!st.more_inflight && st.local_pending); // more cleared, main untouched
        CHECK(!st.OnEventResult("op:main", true, 111));
        CHECK(st.local_pending);
        CHECK(st.BeginMore(120, "op:more3", &moreEv, &err)); // more not blocked by main pending
        CHECK(st.OnEventResult("op:more3", false, 121));
        CHECK(!st.more_inflight && st.local_pending);
        wcbv4::ItemModelV4 ack = MakeModel("v4.split_state_button",
            std::string("{\"label\":\"WiFi\",\"glyph\":\"") + Hex4(0xE713) + "\",\"checked\":true,\"moreGlyph\":\"" + Hex4(0xE70F) + "\",\"moreEnabled\":false}", 2);
        ack.has_ack = true; ack.ack_op_id = "op:main";
        st.ApplySnapshot(ack, true, 130, 1);
        CHECK(!st.local_pending && st.DisplayChecked());
        CHECK(!st.BeginMore(140, "op:more4", &moreEv, &err));
        CHECK(err == "disabled");
        CHECK(st.BeginToggle(150, "op:main3", &mainEv, &err)); // moreEnabled does not disable main
    }
    {
        const std::string props = std::string("{\"mode\":\"toggle\",\"glyph\":\"") + Hex4(0xE721) + "\",\"checked\":false}";
        wcbv4::ItemStateV4 st(MakeModel("v4.slider_trailing_button", props));
        st.ApplySnapshot(st.item, true, 100, 1);
        wcbv4::EventV4 ev; std::string err;
        CHECK(st.BeginToggle(100, "op:t", &ev, &err));
        CHECK(ev.type == "toggle" && ev.bool_value);
        CHECK(!st.BeginClick(100, "op:c", &ev, &err));
        CHECK(err == "unsupported_event");
    }
    {
        const std::string props = std::string("{\"mode\":\"click\",\"glyph\":\"") + Hex4(0xE721) + "\"}";
        wcbv4::ItemStateV4 st(MakeModel("v4.slider_trailing_button", props));
        st.ApplySnapshot(st.item, true, 100, 1);
        wcbv4::EventV4 ev; std::string err;
        CHECK(st.BeginClick(100, "op:c", &ev, &err));
        CHECK(ev.type == "click" && !ev.has_value);
        CHECK(st.local_pending);
        CHECK(st.OnEventResult("op:c", true, 110));
        CHECK(!st.local_pending);
        CHECK(!st.BeginToggle(110, "op:t", &ev, &err));
        CHECK(err == "unsupported_event");
    }
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.button", "{\"label\":\"Run\"}"));
        st.ApplySnapshot(st.item, true, 1000, 1);
        wcbv4::EventV4 ev; std::string err;
        CHECK(st.BeginClick(1000, "op:1", &ev, &err));
        CHECK(st.local_pending && st.Tick(1000 + wcbv4::kEphemeralTimeoutMs - 1) == false);
        CHECK(st.Tick(1000 + wcbv4::kEphemeralTimeoutMs) == true && !st.local_pending);
        CHECK(st.BeginClick(2000, "op:2", &ev, &err));
        CHECK(st.OnEventResult("op:2", false, 2001));
        CHECK(!st.local_pending);
    }
}

void TestSliderFlow() {
    wcbv4::ItemStateV4 st(MakeModel("v4.slider", SliderProps(40.0, "\"unit\":\"%\",\"automationName\":\"Duty\"", 0, 100, 5)));
    st.ApplySnapshot(st.item, true, 1000, 1);
    CHECK(st.DisplaySliderValue() == 40.0);
    CHECK(st.BeginSliderGesture(1000, "g:1", true));
    wcbv4::EventV4 ch; bool emit = false; std::string err;
    CHECK(st.UpdateSliderValue(52.0, 1000, &ch, &emit, &err));
    CHECK(emit && ch.type == "change" && ch.op_id.empty() && ch.gesture_id == "g:1" && ch.number_value == 50.0);
    FillEvent(ch, "g");
    CHECK(EventValid(ch));
    CHECK(st.DisplaySliderValue() == 50.0 && st.has_preview);
    CHECK(st.UpdateSliderValue(51.0, 1020, &ch, &emit, &err));
    CHECK(!emit); // change throttle
    CHECK(st.UpdateSliderValue(58.0, 1040, &ch, &emit, &err));
    CHECK(emit && ch.number_value == 60.0);
    wcbv4::EventV4 commit; bool committed = false;
    CHECK(st.OnSliderPointerReleased(1050, "op:c1", &commit, &committed, &err));
    CHECK(committed && commit.type == "commit" && commit.op_id == "op:c1" &&
          commit.gesture_id == "g:1" && commit.number_value == 60.0);
    FillEvent(commit, "g");
    CHECK(EventValid(commit));
    CHECK(st.local_pending && st.local_kind == wcbv4::PendingKindV4::Commit);
    CHECK(st.DisplaySliderValue() == 60.0);
    CHECK(!st.BeginSliderGesture(1060, "g:2", true, &err)); // pending blocks new gesture
    CHECK(err == "pending");
    bool dummy_committed = false;
    CHECK(!st.OnSliderPointerReleased(1070, "op:dup", &commit, &dummy_committed, &err));

    // Accepted POST is not an ack.
    CHECK(!st.OnEventResult("op:c1", true, 1080));
    CHECK(st.local_pending);
    // Matching ack with newer stateRev and new authoritative value.
    wcbv4::ItemModelV4 ack = MakeModel("v4.slider", SliderProps(60.0, "\"unit\":\"%\"", 0, 100, 5), 2);
    ack.has_ack = true; ack.ack_op_id = "op:c1";
    st.ApplySnapshot(ack, true, 1200, 1);
    CHECK(!st.local_pending && !st.has_preview);
    CHECK(st.DisplaySliderValue() == 60.0);
    CHECK(st.item.state_rev == 2);
}

void TestSliderCancelAndKeyboard() {
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.slider", SliderProps(40.0)));
        st.ApplySnapshot(st.item, true, 1000, 1);
        CHECK(st.BeginSliderGesture(1000, "g:1", true));
        wcbv4::EventV4 ch; bool emit = false; std::string err;
        CHECK(st.UpdateSliderValue(80.0, 1000, &ch, &emit, &err));
        CHECK(st.DisplaySliderValue() == 80.0);
        CHECK(st.OnSliderPointerCanceled());
        CHECK(!st.dragging && !st.has_preview && !st.commit_dirty);
        CHECK(st.DisplaySliderValue() == 40.0);
        CHECK(!st.local_pending);
        CHECK(!st.OnSliderPointerCanceled());
    }
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.slider", SliderProps(40.0)));
        st.ApplySnapshot(st.item, true, 1000, 1);
        CHECK(st.BeginSliderGesture(1000, "g:1", true));
        wcbv4::EventV4 ch; bool emit = false; std::string err;
        CHECK(st.UpdateSliderValue(55.0, 1000, &ch, &emit, &err));
        // Release without any movement must not fabricate a commit.
        wcbv4::ItemStateV4 st2(MakeModel("v4.slider", SliderProps(40.0)));
        st2.ApplySnapshot(st2.item, true, 1000, 1);
        CHECK(st2.OnSliderPointerPressed(1000, "g:2", &err));
        wcbv4::EventV4 commit; bool committed = true;
        CHECK(st2.OnSliderPointerReleased(1010, "op:none", &commit, &committed, &err));
        CHECK(!committed && !st2.local_pending && !st2.dragging);
        // Capture-lost after normal release is ignored.
        st.OnSliderPointerCanceled();
        CHECK(st.BeginSliderGesture(1100, "g:3", true));
        CHECK(st.UpdateSliderValue(60.0, 1100, &ch, &emit, &err));
        CHECK(st.OnSliderPointerReleased(1110, "op:c1", &commit, &committed, &err));
        CHECK(committed && st.local_pending);
        bool committed2 = true;
        CHECK(!st.OnSliderPointerReleased(1120, "op:dup", &commit, &committed2, &err));
        CHECK(!committed2);
    }
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.slider", SliderProps(40.0)));
        st.ApplySnapshot(st.item, true, 1000, 1);
        CHECK(st.BeginSliderGesture(1000, "g:k", false));
        wcbv4::EventV4 ch; bool emit = false; std::string err;
        CHECK(st.UpdateSliderValue(70.0, 1000, &ch, &emit, &err));
        CHECK(st.KeyboardCommitReady(1000 + wcbv4::kKeyboardCommitIdleMs - 1) == false);
        CHECK(st.KeyboardCommitReady(1000 + wcbv4::kKeyboardCommitIdleMs) == true);
        // A pointer press cancels an unconfirmed keyboard gesture without commit.
        wcbv4::EventV4 pressedErrEv;
        CHECK(st.OnSliderPointerPressed(1300, "g:p", &err));
        CHECK(st.dragging && st.pointer_down && !st.commit_dirty);
        CHECK(st.DisplaySliderValue() == 40.0);
        CHECK(!st.local_pending);
        // And keyboard debounce still commits cleanly on the new pointer gesture.
        CHECK(st.UpdateSliderValue(65.0, 1300, &ch, &emit, &err));
        CHECK(st.KeyboardCommitReady(1400) == false); // pointer_down blocks auto keyboard commit
        wcbv4::EventV4 commit; bool committed = false;
        CHECK(st.OnSliderPointerReleased(1550, "op:k", &commit, &committed, &err));
        CHECK(committed && commit.number_value == 65.0);
    }
}

void TestSliderRejectAndRemotePending() {
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.slider", SliderProps(40.0)));
        st.ApplySnapshot(st.item, true, 1'700'000'000'000ULL, 1);
        CHECK(st.BeginSliderGesture(1'700'000'000'000ULL, "g:1", true));
        wcbv4::EventV4 ch; bool emit = false; std::string err;
        CHECK(st.UpdateSliderValue(85.0, 1'700'000'000'000ULL, &ch, &emit, &err));
        wcbv4::EventV4 commit; bool committed = false;
        CHECK(st.OnSliderPointerReleased(1'700'000'000'020ULL, "op:1", &commit, &committed, &err));
        CHECK(committed && st.local_pending && st.DisplaySliderValue() == 85.0);
        CHECK(st.OnEventResult("op:1", false, 1'700'000'000'030ULL));
        CHECK(!st.local_pending && !st.has_preview && !st.dragging);
        CHECK(st.DisplaySliderValue() == 40.0);

        CHECK(st.BeginSliderGesture(1'700'000'000'100ULL, "g:2", true));
        CHECK(st.UpdateSliderValue(75.0, 1'700'000'000'100ULL, &ch, &emit, &err));
        CHECK(st.OnSliderPointerReleased(1'700'000'000'110ULL, "op:2", &commit, &committed, &err));
        CHECK(committed && st.local_pending);
        // Hub accepted and snapshot echoes pending for our op. Its deadline is
        // on the Hub's monotonic timebase and must not shorten the local 10 s
        // commit deadline started at the second release (base + 110 ms).
        wcbv4::ItemModelV4 snap = st.item;
        snap.has_pending = true;
        snap.pending.op_id = "op:2";
        snap.pending.type = "commit";
        snap.pending.desired_number = 75.0;
        snap.pending.deadline = 1'234.5; // Hub monotonic seconds (opaque here)
        st.ApplySnapshot(snap, true, 1'700'000'000'200ULL, 1);
        CHECK(st.local_pending && st.DisplaySliderValue() == 75.0);
        CHECK(st.Tick(1'700'000'010'109ULL) == false);
        CHECK(st.local_pending && st.DisplaySliderValue() == 75.0);
        CHECK(st.Tick(1'700'000'010'110ULL) == true);
        CHECK(!st.local_pending && !st.has_preview && st.DisplaySliderValue() == 40.0);
    }
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.slider", SliderProps(40.0)));
        st.ApplySnapshot(st.item, true, 1000, 1);
        wcbv4::ItemModelV4 remote = st.item;
        remote.has_pending = true;
        remote.pending.op_id = "other:7";
        remote.pending.type = "commit";
        remote.pending.desired_number = 55.0;
        remote.pending.deadline = 1700000010.0;
        st.ApplySnapshot(remote, true, 1100, 1);
        CHECK(st.HasMainPending() && st.DisplaySliderValue() == 55.0);
        std::string err;
        CHECK(!st.BeginSliderGesture(1200, "g:9", true, &err));
        CHECK(err == "pending");
        // Remote pending disappears without ack: preview goes back to authoritative.
        wcbv4::ItemModelV4 cleared = st.item;
        cleared.has_pending = false;
        st.ApplySnapshot(cleared, true, 1300, 1);
        CHECK(!st.HasMainPending() && st.DisplaySliderValue() == 40.0);
    }
    {
        // Remote toggle pending must never optimistically flip checked.
        wcbv4::ItemStateV4 st(MakeModel("v4.state_button", StateButtonProps(false)));
        st.ApplySnapshot(st.item, true, 1000, 1);
        wcbv4::ItemModelV4 remote = st.item;
        remote.has_pending = true;
        remote.pending.op_id = "other:1";
        remote.pending.type = "toggle";
        remote.pending.desired_bool = true;
        remote.pending.deadline = 1700000010.0;
        st.ApplySnapshot(remote, true, 1100, 1);
        CHECK(st.HasMainPending());
        CHECK(st.DisplayChecked() == false);
        wcbv4::EventV4 ev; std::string err;
        CHECK(!st.BeginToggle(1200, "op:x", &ev, &err));
        CHECK(err == "pending");
    }
}

void TestPrimitiveAdapters() {
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.state_button", StateButtonProps(false)));
        st.ApplySnapshot(st.item, true, 1000, 1);
        wcbv4::EventV4 ev; std::string err;
        CHECK(!st.AdoptToggle(1000, "op:same", false, &ev, &err));
        CHECK(err == "no_change");
        CHECK(st.AdoptToggle(1000, "op:prim", true, &ev, &err));
        CHECK(ev.type == "toggle" && ev.bool_value && ev.op_id == "op:prim");
        CHECK(st.local_pending && !st.DisplayChecked());
        CHECK(!st.AdoptToggle(1001, "op:prim2", true, &ev, &err));
        CHECK(err == "pending");
        FillEvent(ev, "g");
        CHECK(EventValid(ev));
    }
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.slider", SliderProps(40.0)));
        st.ApplySnapshot(st.item, true, 1000, 1);
        CHECK(st.CanSendChange());
        wcbv4::EventV4 ev; std::string err;
        CHECK(!st.AdoptCommit(1000, "op:bad", "g:1", 42.0, &ev, &err));
        CHECK(err == "not_quantized");
        CHECK(!st.local_pending && st.CanSendChange());
        CHECK(st.AdoptCommit(1000, "op:prim", "g:1", 60.0, &ev, &err));
        CHECK(ev.type == "commit" && ev.op_id == "op:prim" && ev.gesture_id == "g:1" && ev.number_value == 60.0);
        FillEvent(ev, "g");
        CHECK(EventValid(ev));
        CHECK(st.local_pending && st.DisplaySliderValue() == 60.0 && !st.CanSendChange());
        CHECK(!st.AdoptCommit(1001, "op:prim2", "g:2", 70.0, &ev, &err));
        CHECK(err == "pending");
        wcbv4::ItemModelV4 ack = MakeModel("v4.slider", SliderProps(60.0), 2);
        ack.has_ack = true; ack.ack_op_id = "op:prim";
        st.ApplySnapshot(ack, true, 1100, 1);
        CHECK(!st.local_pending && st.DisplaySliderValue() == 60.0 && st.CanSendChange());
    }
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.slider", SliderProps(40.0)));
        st.ApplySnapshot(st.item, true, 1000, 1);
        wcbv4::EventV4 ev; std::string err;
        CHECK(st.AdoptCommit(1000, "op:prim", "g:1", 60.0, &ev, &err));
        CHECK(!st.AdoptCommit(1000, "op:prim", "g:1", 60.0, &ev, &err)); // replay blocked as pending
        CHECK(st.OnEventResult("op:prim", false, 1010));
        CHECK(!st.local_pending && st.DisplaySliderValue() == 40.0 && st.CanSendChange());
    }
}

void TestSliderLatestWinsPending() {
    using namespace wcbv4;
    // --- queued newest value replaces intermediate releases, then is sent
    // after the in-flight commit's ack frees the single pending slot. ---
    {
        ItemStateV4 st(MakeModel("v4.slider", SliderProps(40.0)));
        st.ApplySnapshot(st.item, true, 1000, 1);
        EventV4 ev; bool queued = true; std::string err;
        CHECK(st.AdoptCommitLatest(1000, "op:1", "g:1", 60.0, &ev, &queued, &err));
        CHECK(!queued && ev.type == "commit" && ev.op_id == "op:1" &&
              ev.gesture_id == "g:1" && ev.number_value == 60.0);
        CHECK(st.local_pending && !st.has_queued_commit && st.DisplaySliderValue() == 60.0);
        // While op:1 waits for ack the user may keep dragging: newest wins.
        CHECK(st.AdoptCommitLatest(1100, "op:2", "g:2", 80.0, &ev, &queued, &err));
        CHECK(queued && st.has_queued_commit && st.queued_commit_value == 80.0 &&
              st.queued_commit_op_id == "op:2" && st.queued_commit_gesture_id == "g:2");
        CHECK(st.local_pending && st.local_op_id == "op:1");
        CHECK(st.DisplaySliderValue() == 80.0 && st.PendingForDisplay());
        CHECK(!st.CanSendChange());
        CHECK(st.AdoptCommitLatest(1200, "op:3", "g:3", 50.0, &ev, &queued, &err));
        CHECK(queued && st.queued_commit_value == 50.0 && st.queued_commit_op_id == "op:3" &&
              st.queued_commit_gesture_id == "g:3");
        CHECK(st.DisplaySliderValue() == 50.0);
        EventV4 promoted;
        CHECK(!st.PromoteQueuedCommit(1250, &promoted)); // in-flight op:1 still owns the slot
        CHECK(st.local_pending && st.has_queued_commit && promoted.type.empty());

        // Old ack (value 60) arrives: display must NOT bounce back to 60.
        ItemModelV4 ack1 = MakeModel("v4.slider", SliderProps(60.0), 2);
        ack1.has_ack = true; ack1.ack_op_id = "op:1";
        st.ApplySnapshot(ack1, true, 1300, 1);
        CHECK(!st.local_pending && st.has_queued_commit);
        CHECK(st.DisplaySliderValue() == 50.0 && st.PendingForDisplay());
        CHECK(st.PromoteQueuedCommit(1400, &promoted));
        CHECK(promoted.type == "commit" && promoted.op_id == "op:3" &&
              promoted.gesture_id == "g:3" && promoted.number_value == 50.0);
        CHECK(st.local_pending && st.local_op_id == "op:3" && !st.has_queued_commit);
        CHECK(st.pending_base_rev == 2 && st.pending_deadline_ms == 1400 + kPendingTimeoutMs);
        CHECK(st.DisplaySliderValue() == 50.0 && st.CanSendChange() == false);
        // Nothing else to promote while the newest commit is in flight.
        CHECK(!st.PromoteQueuedCommit(1500, &promoted));

        // Matching ack for the newest value settles on authority (50).
        ItemModelV4 ack3 = MakeModel("v4.slider", SliderProps(50.0), 3);
        ack3.has_ack = true; ack3.ack_op_id = "op:3";
        st.ApplySnapshot(ack3, true, 1600, 1);
        CHECK(!st.local_pending && !st.has_queued_commit && !st.has_preview);
        CHECK(st.DisplaySliderValue() == 50.0 && st.CanSendChange());
    }
    // --- old ack arriving while a newer gesture is being dragged must keep
    // the live preview/gesture; release then commits immediately. ---
    {
        ItemStateV4 st(MakeModel("v4.slider", SliderProps(40.0)));
        st.ApplySnapshot(st.item, true, 2000, 1);
        EventV4 ev; bool queued = true; std::string err;
        CHECK(st.AdoptCommitLatest(2000, "op:a", "g:a", 60.0, &ev, &queued, &err));
        CHECK(!queued && st.local_pending);
        // Primitive is mid-way through a second drag (live preview 55).
        st.dragging = true; st.pointer_down = true; st.gesture_id = "g:b";
        st.commit_dirty = true; st.has_preview = true; st.preview_value = 55.0;
        ItemModelV4 ackA = MakeModel("v4.slider", SliderProps(60.0), 2);
        ackA.has_ack = true; ackA.ack_op_id = "op:a";
        st.ApplySnapshot(ackA, true, 2100, 1);
        CHECK(!st.local_pending && st.dragging && st.pointer_down && st.gesture_id == "g:b");
        CHECK(st.has_preview && st.DisplaySliderValue() == 55.0);
        // Release emits the newest commit immediately because the slot is free.
        CHECK(st.AdoptCommitLatest(2200, "op:b", "g:b", 55.0, &ev, &queued, &err));
        CHECK(!queued && ev.op_id == "op:b" && ev.number_value == 55.0);
        CHECK(st.local_pending && st.local_op_id == "op:b" && !st.dragging);
        CHECK(st.DisplaySliderValue() == 55.0);
        ItemModelV4 ackB = MakeModel("v4.slider", SliderProps(55.0), 3);
        ackB.has_ack = true; ackB.ack_op_id = "op:b";
        st.ApplySnapshot(ackB, true, 2300, 1);
        CHECK(!st.local_pending && !st.has_preview && st.DisplaySliderValue() == 55.0);
    }
    // --- rejection of the old commit promotes the newest queued value once;
    // a rejection/timeout of the newest value returns to authority. ---
    {
        ItemStateV4 st(MakeModel("v4.slider", SliderProps(40.0)));
        st.ApplySnapshot(st.item, true, 3000, 1);
        EventV4 ev; bool queued = true; std::string err;
        CHECK(st.AdoptCommitLatest(3000, "op:r1", "g:r1", 60.0, &ev, &queued, &err));
        CHECK(!queued);
        CHECK(st.AdoptCommitLatest(3100, "op:r2", "g:r2", 75.0, &ev, &queued, &err));
        CHECK(queued && st.DisplaySliderValue() == 75.0);
        CHECK(st.OnEventResult("op:r1", false, 3200));
        CHECK(!st.local_pending && st.has_queued_commit && st.has_preview);
        CHECK(st.DisplaySliderValue() == 75.0 && st.PendingForDisplay());
        EventV4 promoted;
        CHECK(st.PromoteQueuedCommit(3300, &promoted));
        CHECK(promoted.op_id == "op:r2" && promoted.number_value == 75.0);
        CHECK(st.local_pending && st.local_op_id == "op:r2");
        // The newest commit itself is rejected: no further retry, authority.
        CHECK(st.OnEventResult("op:r2", false, 3400));
        CHECK(!st.local_pending && !st.has_queued_commit && !st.has_preview);
        CHECK(st.DisplaySliderValue() == 40.0);

        // Timeout of the old commit with a queued newest value also promotes.
        CHECK(st.AdoptCommitLatest(4000, "op:t1", "g:t1", 65.0, &ev, &queued, &err));
        CHECK(st.AdoptCommitLatest(4100, "op:t2", "g:t2", 85.0, &ev, &queued, &err));
        CHECK(queued && st.DisplaySliderValue() == 85.0);
        CHECK(!st.Tick(4000 + kPendingTimeoutMs - 1));
        CHECK(st.local_pending && st.has_queued_commit);
        CHECK(st.Tick(4000 + kPendingTimeoutMs));
        CHECK(!st.local_pending && st.has_queued_commit && st.DisplaySliderValue() == 85.0);
        CHECK(st.PromoteQueuedCommit(4000 + kPendingTimeoutMs + 1, &promoted));
        CHECK(promoted.op_id == "op:t2" && promoted.number_value == 85.0);
        const std::uint64_t t2_promoted = 4000 + kPendingTimeoutMs + 1;
        CHECK(st.local_pending && !st.has_queued_commit && st.DisplaySliderValue() == 85.0);
        CHECK(st.pending_deadline_ms == t2_promoted + kPendingTimeoutMs);
        CHECK(!st.Tick(t2_promoted + kPendingTimeoutMs - 1));
        CHECK(st.local_pending && st.DisplaySliderValue() == 85.0);
        CHECK(st.Tick(t2_promoted + kPendingTimeoutMs));
        CHECK(!st.local_pending && !st.has_queued_commit && !st.has_preview);
        CHECK(st.DisplaySliderValue() == 40.0); // newest itself timed out: no endless retry
    }
}

void TestSpacerLayoutPlan() {
    using wcbv4::PlanSpacerLayoutV4;
    using wcbv4::SpacerLayoutPlanV4;
    using wcbv4::TrackKindV4;

    // No spacer slot in the group: nothing to arrange, slider keeps its Star.
    SpacerLayoutPlanV4 p = PlanSpacerLayoutV4(false, true, true, true);
    CHECK(p.spacer_track == TrackKindV4::Auto);
    CHECK(p.main_track == TrackKindV4::Star && p.main_width == 0.0);

    // Slider row with a visible grow spacer: spacer Star, slider compact 120.
    p = PlanSpacerLayoutV4(true, true, true, true);
    CHECK(p.spacer_track == TrackKindV4::Star);
    CHECK(p.main_track == TrackKindV4::Auto && p.main_width == 120.0);

    // Hidden grow spacer: spacer column collapses to 0 and the slider expands
    // back into the Star column (no leftover blank filler space).
    p = PlanSpacerLayoutV4(true, false, true, true);
    CHECK(p.spacer_track == TrackKindV4::Zero);
    CHECK(p.main_track == TrackKindV4::Star && p.main_width == 0.0);

    // Visible fixed spacer: Auto column (primitive width), slider stays Star.
    p = PlanSpacerLayoutV4(true, true, false, true);
    CHECK(p.spacer_track == TrackKindV4::Auto);
    CHECK(p.main_track == TrackKindV4::Star && p.main_width == 0.0);

    // Hidden fixed spacer: Pixel(0) column, slider Star.
    p = PlanSpacerLayoutV4(true, false, false, true);
    CHECK(p.spacer_track == TrackKindV4::Zero);
    CHECK(p.main_track == TrackKindV4::Star && p.main_width == 0.0);

    // width+grow combined in a slider row: grow wins for track allocation
    // (Star) while the spacer primitive keeps width as MinWidth; main stays 120.
    p = PlanSpacerLayoutV4(true, true, true, true);
    CHECK(p.spacer_track == TrackKindV4::Star && p.main_width == 120.0);

    // Non-slider rows (info/tile) never touch a main slider column.
    p = PlanSpacerLayoutV4(true, true, true, false);
    CHECK(p.spacer_track == TrackKindV4::Star);
    CHECK(p.main_track == TrackKindV4::Auto && p.main_width == 0.0);
    p = PlanSpacerLayoutV4(true, false, true, false);
    CHECK(p.spacer_track == TrackKindV4::Zero);
    p = PlanSpacerLayoutV4(true, true, false, false);
    CHECK(p.spacer_track == TrackKindV4::Auto);
}

void TestOfflineRecoveryAndTimeout() {
    const std::uint64_t base = 1'700'000'010'000ULL;
    // Toggle pending expires at 10 s; a late ack/update still converges.
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.state_button", StateButtonProps(false)));
        st.ApplySnapshot(st.item, true, base, 1);
        wcbv4::EventV4 ev; std::string err;
        CHECK(st.AdoptToggle(base, "op:t1", true, &ev, &err));
        CHECK(st.local_pending && st.HasMainPending() && st.DisplayChecked() == false);
        CHECK(st.Tick(base + wcbv4::kPendingTimeoutMs - 1) == false);
        CHECK(st.local_pending && st.HasMainPending());
        CHECK(st.Tick(base + wcbv4::kPendingTimeoutMs) == true);
        CHECK(!st.local_pending && !st.HasMainPending());
        CHECK(st.DisplayChecked() == false); // no optimistic flip, no auto retry
        CHECK(st.stale_pending_op == "op:t1");
        // Hub echoes the still-pending opId after local timeout: ignored for display.
        wcbv4::ItemModelV4 echo = st.item;
        echo.has_pending = true;
        echo.pending.op_id = "op:t1";
        echo.pending.type = "toggle";
        echo.pending.desired_bool = true;
        echo.pending.deadline = 1'700'000'030.0;
        st.ApplySnapshot(echo, true, base + 10'100, 1);
        CHECK(!st.HasMainPending() && st.DisplayChecked() == false);
        // Late authoritative ack/update arrives: now the state converges.
        wcbv4::ItemModelV4 ack = MakeModel("v4.state_button", StateButtonProps(true), 2);
        ack.has_ack = true; ack.ack_op_id = "op:t1";
        st.ApplySnapshot(ack, true, base + 10'200, 1);
        CHECK(st.DisplayChecked() == true && !st.HasMainPending());
        CHECK(st.stale_pending_op.empty());
        // And the control is usable again without any retry.
        CHECK(st.AdoptToggle(base + 10'300, "op:t2", false, &ev, &err));
        CHECK(ev.bool_value == false && st.local_pending);
    }
    // A snapshot echo carries the Hub's monotonic-clock deadline (a small
    // number of seconds since boot), not epoch milliseconds. It must not
    // shorten the renderer's own 10 s timeout or drop the pending indicator.
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.state_button", StateButtonProps(false)));
        st.ApplySnapshot(st.item, true, base, 1);
        wcbv4::EventV4 ev; std::string err;
        CHECK(st.AdoptToggle(base, "op:tmono", true, &ev, &err));
        wcbv4::ItemModelV4 echo = st.item;
        echo.has_pending = true;
        echo.pending.op_id = "op:tmono";
        echo.pending.type = "toggle";
        echo.pending.desired_bool = true;
        echo.pending.deadline = 12'345.678; // monotonic seconds, far below epoch ms
        st.ApplySnapshot(echo, true, base + 700, 1);
        CHECK(st.local_pending && st.HasMainPending() && !st.DisplayChecked());
        CHECK(st.Tick(base + 1'000) == false);
        CHECK(st.local_pending && st.HasMainPending());
        wcbv4::ItemModelV4 ack = MakeModel("v4.state_button", StateButtonProps(true), 2);
        ack.has_ack = true; ack.ack_op_id = "op:tmono";
        st.ApplySnapshot(ack, true, base + 6'000, 1);
        CHECK(st.DisplayChecked() && !st.HasMainPending());
    }
    // Provider offline clears pending/preview and blocks input; online restores.
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.slider", SliderProps(40.0)));
        st.ApplySnapshot(st.item, true, base, 1);
        CHECK(st.BeginSliderGesture(base, "g:1", true));
        wcbv4::EventV4 ch; bool emit = false; std::string err;
        CHECK(st.UpdateSliderValue(80.0, base, &ch, &emit, &err));
        CHECK(st.DisplaySliderValue() == 80.0 && st.CanSendChange());
        st.ApplySnapshot(st.item, false, base + 100, 1); // offline
        CHECK(!st.IsInteractive() && !st.dragging && !st.has_preview);
        CHECK(st.DisplaySliderValue() == 40.0);
        CHECK(!st.CanSendChange());
        CHECK(!st.BeginSliderGesture(base + 200, "g:2", true, &err));
        CHECK(err == "disabled");
        st.ApplySnapshot(st.item, true, base + 300, 1); // back online, same rev
        CHECK(st.IsInteractive() && st.DisplaySliderValue() == 40.0);
        CHECK(st.CanSendChange());
        CHECK(st.BeginSliderGesture(base + 400, "g:3", true, &err));
        CHECK(st.UpdateSliderValue(55.0, base + 400, &ch, &emit, &err));
        CHECK(emit && ch.number_value == 55.0);
    }
    // Reconnect (new link generation) clears a pending commit and preview.
    {
        wcbv4::ItemStateV4 st(MakeModel("v4.slider", SliderProps(40.0)));
        st.ApplySnapshot(st.item, true, base, 1);
        wcbv4::EventV4 commit; std::string err;
        CHECK(st.AdoptCommit(base, "op:c1", "g:1", 70.0, &commit, &err));
        CHECK(st.local_pending && st.DisplaySliderValue() == 70.0);
        CHECK(!st.CanSendChange());
        // Same generation snapshot with no ack keeps the pinned pending preview.
        st.ApplySnapshot(st.item, true, base + 100, 1);
        CHECK(st.local_pending && st.DisplaySliderValue() == 70.0);
        // New link generation (Hub/ShellHost reconnect) drops old pending/preview.
        st.ApplySnapshot(st.item, true, base + 200, 2);
        CHECK(!st.local_pending && !st.has_preview && !st.dragging);
        CHECK(st.DisplaySliderValue() == 40.0 && st.CanSendChange());
        // An ack from the abandoned link/op can no longer resolve anything.
        wcbv4::ItemModelV4 late = MakeModel("v4.slider", SliderProps(70.0), 2);
        late.has_ack = true; late.ack_op_id = "op:c1";
        st.ApplySnapshot(late, true, base + 300, 2);
        CHECK(!st.local_pending && st.DisplaySliderValue() == 70.0);
        CHECK(st.CanSendChange());
    }
}

void TestTemplateFrameContract() {
    using namespace wcbv4;
    const TemplateFrameV4 slider = TemplateFrameForV4("v4.slider_row");
    CHECK(slider.known && slider.height == 42.0);
    const TemplateFrameV4 sliderState = TemplateFrameForV4("v4.slider_with_state");
    CHECK(sliderState.known && sliderState.height == 42.0);
    const TemplateFrameV4 info = TemplateFrameForV4("v4.info_row");
    CHECK(info.known && info.height == 60.0);
    const TemplateFrameV4 action = TemplateFrameForV4("v4.action_tile");
    CHECK(action.known && action.height == 48.0);
    const TemplateFrameV4 split = TemplateFrameForV4("v4.split_tile");
    CHECK(split.known && split.height == 48.0);

    CHECK(kTemplateSliderRowHeightV4 == 42.0);
    CHECK(kTemplateSliderWithStateHeightV4 == 42.0);
    CHECK(kTemplateInfoRowHeightV4 == 60.0);
    CHECK(kTemplateActionTileHeightV4 == 48.0);
    CHECK(kTemplateSplitTileHeightV4 == 48.0);

    // Unknown templates are not rows: no fallback row height is assumed.
    const TemplateFrameV4 unknown = TemplateFrameForV4("v4.canvas_tile");
    CHECK(!unknown.known && unknown.height == 0.0);
    CHECK(!TemplateFrameForV4("").known);
    CHECK(!TemplateFrameForV4("v4.slider_row ").known);
}

void TestProviderSectionPlan() {
    using namespace wcbv4;
    auto provider = [](const std::string& id, bool online, std::size_t groupCount) {
        ProviderModelV4 p;
        p.id = id;
        p.title = id;
        p.online = online;
        for (std::size_t i = 0; i < groupCount; ++i) {
            GroupModelV4 g;
            g.id = id + "-g" + std::to_string(i);
            g.title = g.id;
            g.template_id = "v4.info_row";
            p.groups.push_back(g);
        }
        return p;
    };

    // Provider order preserved; provider without groups produces no section;
    // offline provider still owns a full section.
    std::vector<ProviderModelV4> providers;
    providers.push_back(provider("p1", true, 2));
    providers.push_back(provider("empty", true, 0));
    providers.push_back(provider("p2", false, 3));
    providers.push_back(provider("p3", true, 1));
    const auto plan = PlanProviderSectionsV4(providers);
    CHECK(plan.size() == 3);
    CHECK(plan[0].provider_index == 0 && plan[1].provider_index == 2 &&
          plan[2].provider_index == 3);
    CHECK(plan[0].group_indices.size() == 2);
    CHECK(plan[1].group_indices.size() == 3);
    CHECK(plan[2].group_indices.size() == 1);
    CHECK(plan[0].group_indices[0] == 0 && plan[0].group_indices[1] == 1);
    CHECK(plan[1].group_indices[0] == 0 && plan[1].group_indices[1] == 1 &&
          plan[1].group_indices[2] == 2);
    CHECK(!providers[plan[1].provider_index].online);
    CHECK(providers[plan[1].provider_index].id == "p2");

    // Divider belongs only between sections (never before the first, never in
    // a single-provider layout).
    CHECK(!ProviderSectionHasDividerBeforeV4(plan, 0));
    CHECK(ProviderSectionHasDividerBeforeV4(plan, 1));
    CHECK(ProviderSectionHasDividerBeforeV4(plan, 2));
    CHECK(!ProviderSectionHasDividerBeforeV4(plan, 3));
    const auto single = PlanProviderSectionsV4({ provider("solo", true, 3) });
    CHECK(single.size() == 1);
    CHECK(!ProviderSectionHasDividerBeforeV4(single, 0));
    const auto none = PlanProviderSectionsV4({ provider("a", true, 0), provider("b", false, 0) });
    CHECK(none.empty());
    CHECK(!ProviderSectionHasDividerBeforeV4(none, 0));

    CHECK(kProviderSectionDividerThicknessV4 == 1.0);
    CHECK(kProviderSectionDividerGapV4 >= 8.0 && kProviderSectionDividerGapV4 <= 10.0);
    CHECK(kProviderSectionInnerGroupGapV4 < kProviderSectionDividerGapV4);
}

void TestGlobalActivityAggregation() {
    using namespace wcbv4;
    ActivityItemV4 idle;
    CHECK(!ItemContributesActivityV4(idle));
    CHECK(CountActivityItemsV4({}) == 0);
    CHECK(!ActivityIndicatorVisibleV4(0));

    ActivityItemV4 shown;
    shown.online = true;
    shown.visible = true;
    shown.enabled = true;
    CHECK(!ItemContributesActivityV4(shown));
    shown.pending_for_display = true;
    CHECK(ItemContributesActivityV4(shown));
    shown.pending_for_display = false;
    shown.busy = true;
    CHECK(ItemContributesActivityV4(shown));

    // Hidden, disabled or offline items never contribute, even when busy or
    // pending (pending state is invalidated/not displayed in those cases).
    ActivityItemV4 x = shown;
    x.online = false;
    CHECK(!ItemContributesActivityV4(x));
    x = shown;
    x.visible = false;
    CHECK(!ItemContributesActivityV4(x));
    x = shown;
    x.enabled = false;
    CHECK(!ItemContributesActivityV4(x));

    // Two pending items aggregate to one visible indicator; clearing only one
    // keeps the indicator visible until the last one finishes.
    std::vector<ActivityItemV4> items(3);
    items[0].online = items[0].visible = items[0].enabled = true;
    items[0].pending_for_display = true;
    items[1].online = items[1].visible = items[1].enabled = true;
    items[1].pending_for_display = true;
    items[2] = idle;
    CHECK(CountActivityItemsV4(items) == 2);
    CHECK(ActivityIndicatorVisibleV4(2));
    items[0].pending_for_display = false;
    CHECK(CountActivityItemsV4(items) == 1);
    CHECK(ActivityIndicatorVisibleV4(1));
    items[1].pending_for_display = false;
    CHECK(CountActivityItemsV4(items) == 0);
    CHECK(!ActivityIndicatorVisibleV4(0));

    // End-to-end with per-item model state: concurrent pendings stay
    // independent and each item's ack only clears its own contribution.
    ItemStateV4 a(MakeModel("v4.state_button", StateButtonProps(false), 1, "a"));
    ItemStateV4 b(MakeModel("v4.state_button", StateButtonProps(false), 1, "b"));
    a.ApplySnapshot(a.item, true, 100, 1);
    b.ApplySnapshot(b.item, true, 100, 1);
    EventV4 ev; std::string err;
    CHECK(a.AdoptToggle(110, "op:a", true, &ev, &err));
    CHECK(b.AdoptToggle(110, "op:b", true, &ev, &err));
    CHECK(a.local_pending && b.local_pending);
    auto contribution = [](const ItemStateV4& st) {
        ActivityItemV4 c;
        c.online = st.online;
        c.visible = st.item.props.visible;
        c.enabled = st.item.props.enabled;
        c.busy = st.item.props.busy;
        c.pending_for_display = st.PendingForDisplay();
        return c;
    };
    std::vector<ActivityItemV4> live = { contribution(a), contribution(b) };
    CHECK(CountActivityItemsV4(live) == 2);
    CHECK(ActivityIndicatorVisibleV4(CountActivityItemsV4(live)));
    ItemModelV4 ackA = MakeModel("v4.state_button", StateButtonProps(true), 2, "a");
    ackA.has_ack = true;
    ackA.ack_op_id = "op:a";
    a.ApplySnapshot(ackA, true, 200, 1);
    CHECK(!a.local_pending && b.local_pending);
    live = { contribution(a), contribution(b) };
    CHECK(CountActivityItemsV4(live) == 1);
    CHECK(ActivityIndicatorVisibleV4(CountActivityItemsV4(live)));
    ItemModelV4 ackB = MakeModel("v4.state_button", StateButtonProps(true), 2, "b");
    ackB.has_ack = true;
    ackB.ack_op_id = "op:b";
    b.ApplySnapshot(ackB, true, 200, 1);
    CHECK(!b.local_pending);
    live = { contribution(a), contribution(b) };
    CHECK(CountActivityItemsV4(live) == 0);
    CHECK(!ActivityIndicatorVisibleV4(CountActivityItemsV4(live)));
}

} // namespace

int main() {
    TestParseProps();
    TestUiModel();
    TestFormattingAndQuantize();
    TestEventSerialization();
    TestToggleStateMachine();
    TestInvalidation();
    TestSplitAndTrailing();
    TestSliderFlow();
    TestSliderCancelAndKeyboard();
    TestSliderRejectAndRemotePending();
    TestPrimitiveAdapters();
    TestSliderLatestWinsPending();
    TestSpacerLayoutPlan();
    TestOfflineRecoveryAndTimeout();
    TestTemplateFrameContract();
    TestProviderSectionPlan();
    TestGlobalActivityAggregation();
    if (g_failures != 0) {
        std::cerr << "v4_model_tests: FAIL (" << g_failures << " of " << g_checks << " checks failed)\n";
        return 1;
    }
    std::cout << "v4_model_tests: PASS (" << g_checks << " checks)\n";
    return 0;
}
