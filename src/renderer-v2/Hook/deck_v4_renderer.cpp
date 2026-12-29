#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <deque>
#include <iomanip>
#include <limits>
#include <memory>
#include <mutex>
#include <optional>
#include <sstream>
#include <string>
#include <utility>
#include <vector>

#include <winrt/base.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.UI.h>
#include <winrt/Windows.UI.Text.h>
#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.Xaml.Automation.h>
#include <winrt/Windows.UI.Xaml.Controls.h>
#include <winrt/Windows.UI.Xaml.Media.h>

#include "config.h"
#include "deck_primitives_v4.h"
#include "deck_v4_model.h"
#include "deck_v4_poll.h"
#include "deck_v4_renderer.h"
#include "deck_v4_theme.h"
#include "deck_v4_wait.h"

#pragma comment(lib, "windowsapp.lib")

namespace x  = winrt::Windows::UI::Xaml;
namespace xc = winrt::Windows::UI::Xaml::Controls;
namespace xm = winrt::Windows::UI::Xaml::Media;
namespace xa = winrt::Windows::UI::Xaml::Automation;
namespace xui = winrt::Windows::UI;
namespace wf = winrt::Windows::Foundation;

namespace {

using wcbv4::ItemModelV4;
using wcbv4::ItemStateV4;
using wcbv4::PendingKindV4;
using wcbv4::UiModelV4;
using wcbv4::V4EventPost;
using wcbv4::V4EventResult;

constexpr std::size_t kMaxV4Groups = 64;

std::uint64_t NowEpochMs() {
    using namespace std::chrono;
    return static_cast<std::uint64_t>(duration_cast<milliseconds>(system_clock::now().time_since_epoch()).count());
}

winrt::hstring HStr(const std::string& utf8) { return winrt::hstring(Utf8ToWide(utf8)); }
winrt::hstring HStr(const std::wstring& wide) { return winrt::hstring(wide); }

std::string HrText(winrt::hresult_error const& e) {
    try { return WideToUtf8(std::wstring(e.message())); } catch (...) { return "hresult"; }
}

void SigAdd(std::ostringstream& o, const std::string& s) {
    o << s.size() << ':' << s << ';';
}

xui::Color ColorArgb(std::uint8_t a, std::uint8_t r, std::uint8_t g, std::uint8_t b) {
    return xui::ColorHelper::FromArgb(a, r, g, b);
}

xm::Brush MakeBrush(std::uint8_t a, std::uint8_t r, std::uint8_t g, std::uint8_t b) {
    return xm::SolidColorBrush(ColorArgb(a, r, g, b));
}

xm::Brush TitleBrush(x::ElementTheme theme) {
    if (theme == x::ElementTheme::Light) return MakeBrush(0xE4, 0x00, 0x00, 0x00);
    return MakeBrush(0xFF, 0xFF, 0xFF, 0xFF);
}

struct V4ItemUi {
    ItemStateV4 state;
    std::shared_ptr<wcbv4::PrimitiveVisual> visual;
    std::string provider_id;
    std::string group_id;
    std::string last_props_sig;
    std::string last_pending_sig;
    std::string last_more_sig;
    bool have_applied = false;
    bool last_offline = false;
    bool local_commit_active = false;
    bool needs_force_sync = false;
    bool last_main_active = false;
    bool last_more_active = false;
};

struct V4GroupUi {
    std::string provider_id;
    std::string group_id;
    std::string template_id;
    std::vector<std::shared_ptr<V4ItemUi>> items;
    x::FrameworkElement root{ nullptr };
    xc::TextBlock title_block{ nullptr };
    bool online = true;
    // Dynamic spacer layout handles (see PlanSpacerLayoutV4).
    std::shared_ptr<V4ItemUi> spacer_item;
    int spacer_col = -1;
    int main_col = -1;
    winrt::weak_ref<x::FrameworkElement> main_element;
    bool has_main_slider = false;
    int applied_spacer_layout = -1;
};

struct V4SectionUi {
    std::string provider_id;
    bool online = true;
    bool has_divider = false;
    x::FrameworkElement root{ nullptr }; // StackPanel row mounted in L1Grid
    xc::StackPanel stack{ nullptr };
    xc::Border divider{ nullptr };
    std::vector<std::shared_ptr<V4GroupUi>> groups;
};

struct V4L1ShiftRecord {
    winrt::weak_ref<x::FrameworkElement> element;
    int original = 0;
    int written = 0;
    V4L1ShiftRecord() = default;
    V4L1ShiftRecord(x::FrameworkElement const& fe, int orig, int wr)
        : element(winrt::make_weak(fe)), original(orig), written(wr) {}
};

struct V4HostProbe {
    xc::Grid grid{ nullptr };
    x::FrameworkElement slidersGroup{ nullptr };
    int sgRow = -1;
    double width = 0.0;
    std::wstring reason;
    // Horizontal bounds of the native inner content column measured relative
    // to L1Grid. Template rows use these instead of spanning the full L1Grid.
    double contentLeft = 0.0;
    double contentWidth = 0.0;
    double sgX = 0.0, sgWidth = 0.0;
    double sliderX = 0.0, sliderWidth = 0.0;
    double gvX = 0.0, gvWidth = 0.0;
    std::string geomSource;
};

bool IsPluginOwnedNode(x::DependencyObject const& node) {
    if (!node) return false;
    try {
        if (auto fe = node.try_as<x::FrameworkElement>()) {
            const std::wstring nm(fe.Name());
            if (nm.rfind(L"WinControlBar_", 0) == 0 || nm.rfind(L"WinControlBar.", 0) == 0) return true;
        }
        const std::wstring aid(xa::AutomationProperties::GetAutomationId(node));
        if (aid.rfind(L"WinControlBar.", 0) == 0) return true;
    } catch (...) {}
    return false;
}

bool ParentIsPanel(x::DependencyObject const& child, xc::Panel const& panel) {
    if (!child || !panel) return false;
    try {
        auto p = xm::VisualTreeHelper::GetParent(child);
        auto pp = p ? p.try_as<xc::Panel>() : nullptr;
        return pp && pp == panel;
    } catch (...) { return false; }
}

bool IsDescendantOrSelf(x::DependencyObject const& node, x::DependencyObject const& ancestor) {
    if (!node || !ancestor) return false;
    try {
        x::DependencyObject cur = node;
        for (int i = 0; i < 64 && cur; ++i) {
            if (cur == ancestor) return true;
            cur = xm::VisualTreeHelper::GetParent(cur);
        }
    } catch (...) {}
    return false;
}

x::DependencyObject FindDescendantByNameLocal(x::DependencyObject const& root,
                                              const wchar_t* target, int depth = 0) {
    if (!root || !target || depth > 16) return nullptr;
    try {
        if (auto fe = root.try_as<x::FrameworkElement>()) {
            if (std::wstring(fe.Name()) == target) return root;
        }
        const int n = xm::VisualTreeHelper::GetChildrenCount(root);
        for (int i = 0; i < n && i < 32; ++i) {
            auto child = xm::VisualTreeHelper::GetChild(root, i);
            if (auto hit = FindDescendantByNameLocal(child, target, depth + 1)) return hit;
        }
    } catch (...) {}
    return nullptr;
}

bool BoundsRelativeTo(x::DependencyObject const& node, x::UIElement const& relative_to,
                      double* out_x, double* out_w) {
    if (!node || !relative_to || !out_x || !out_w) return false;
    try {
        auto fe = node.try_as<x::FrameworkElement>();
        if (!fe) return false;
        const double w = fe.ActualWidth();
        if (!(w > 0.0) || !std::isfinite(w)) return false;
        auto xf = fe.TransformToVisual(relative_to);
        wf::Point pt = xf.TransformPoint(wf::Point{ 0.0f, 0.0f });
        if (!std::isfinite(pt.X)) return false;
        *out_x = static_cast<double>(pt.X);
        *out_w = w;
        return true;
    } catch (...) { return false; }
}

std::shared_ptr<V4ItemUi> FindSlot(const std::shared_ptr<V4GroupUi>& group, const char* slot) {
    if (!group) return nullptr;
    for (const auto& it : group->items) {
        if (it && it->state.item.slot == slot) return it;
    }
    return nullptr;
}

std::shared_ptr<V4ItemUi> FindItem(const std::shared_ptr<V4GroupUi>& group, const std::string& id) {
    if (!group) return nullptr;
    for (const auto& it : group->items) {
        if (it && it->state.item.id == id) return it;
    }
    return nullptr;
}

x::FrameworkElement RootOf(const std::shared_ptr<V4ItemUi>& item) {
    if (!item || !item->visual) return nullptr;
    try { return item->visual->Root().try_as<x::FrameworkElement>(); } catch (...) { return nullptr; }
}

xc::TextBlock MakeTitleBlock(const std::string& title, x::ElementTheme theme,
                             double maxWidth, double rightMargin) {
    xc::TextBlock tb;
    tb.Text(HStr(title));
    tb.FontFamily(xm::FontFamily(L"Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI"));
    tb.FontSize(12.0);
    tb.TextWrapping(x::TextWrapping::NoWrap);
    tb.TextTrimming(x::TextTrimming::CharacterEllipsis);
    tb.MaxLines(1);
    tb.MaxWidth(maxWidth);
    tb.VerticalAlignment(x::VerticalAlignment::Center);
    tb.HorizontalAlignment(x::HorizontalAlignment::Left);
    tb.Margin(x::ThicknessHelper::FromLengths(0, 0, rightMargin, 0));
    tb.IsHitTestVisible(false);
    tb.Foreground(TitleBrush(theme));
    return tb;
}

void DisposeGroups(std::vector<std::shared_ptr<V4GroupUi>>& groups) {
    for (auto& g : groups) {
        if (!g) continue;
        for (auto& it : g->items) {
            if (it && it->visual) {
                try { it->visual->dispose(); } catch (...) {}
                it->visual.reset();
            }
            if (it) it.reset();
        }
        g->items.clear();
        g->root = nullptr;
        g->title_block = nullptr;
    }
    groups.clear();
}

} // namespace

// ---------------------------------------------------------------------------
// Impl
// ---------------------------------------------------------------------------

struct V4HookRenderer::Impl {
    std::wstring bridge_path;
    LogFn log;
    FindNamedFn find_named;
    FindNativeSliderFn find_native_slider;
    LegacyVisualFn legacy_visual;

    std::shared_ptr<wcbv4::V4PollMailbox> box;
    std::unique_ptr<wcbv4::V4Poller> poller;
    bool started = false;

    std::string session;
    std::uint64_t op_counter = 0;
    std::uint64_t gesture_counter = 0;

    bool tainted = false;
    bool taint_logged = false;
    xc::Grid l1_host{ nullptr };
    int sg_row = -1;
    double mounted_host_width = 0.0;
    std::vector<xc::RowDefinition> inserted_defs;
    std::vector<V4L1ShiftRecord> shifted;
    std::vector<V4L1ShiftRecord> spanned;
    std::vector<std::shared_ptr<V4GroupUi>> groups;
    // Top-level provider sections mounted as L1Grid rows. `groups` stays flat
    // for state/event/update lookup; every group also belongs to exactly one
    // section here. Inserted RowDefinitions and native row shifts are counted
    // by sections, not groups.
    std::vector<std::shared_ptr<V4SectionUi>> sections;
    std::string manifest_sig;
    std::string failed_sig;
    std::uint64_t failed_at_ms = 0;
    x::ElementTheme current_theme = x::ElementTheme::Light;
    bool have_theme = false;

    std::uint64_t last_host_warn_ms = 0;
    std::wstring last_host_warn_reason;
    std::uint64_t last_ignore_log_ms = 0;

    // Single host-owned global activity indicator: plain three-dot text
    // appended to the footer host right after the Task Manager button (or the
    // FooterGrid's left edge as fallback). It is never inside L1Grid or a
    // template row and only Opacity toggles, so showing/hiding never reflows
    // the footer or any template. No circle, border, or background.
    xc::Panel activity_parent{ nullptr };
    xc::TextBlock activity_text{ nullptr };
    bool activity_in_footer_host = false;
    bool activity_visible = false;
    unsigned activity_active_count = 0;
    x::ElementTheme activity_theme = x::ElementTheme::Default;
    bool activity_have_theme = false;
    std::uint64_t last_activity_warn_ms = 0;

    Impl(std::wstring bridge_path_in, LogFn log_in, FindNamedFn find_named_in,
         FindNativeSliderFn find_native_slider_in, LegacyVisualFn legacy_visual_in)
        : bridge_path(std::move(bridge_path_in)),
          log(std::move(log_in)),
          find_named(std::move(find_named_in)),
          find_native_slider(std::move(find_native_slider_in)),
          legacy_visual(std::move(legacy_visual_in)) {
        std::ostringstream oss;
        oss << std::hex << (static_cast<unsigned>(GetCurrentProcessId()) & 0xffffu)
            << "x" << (static_cast<unsigned long long>(GetTickCount64()) & 0xffffffffULL);
        session = oss.str();
    }

    ~Impl() {
        if (poller) {
            try { poller->Stop(); } catch (...) {}
            poller.reset();
        }
    }

    void Log(const std::string& msg) {
        if (!log) return;
        try { log(msg); } catch (...) {}
    }

    void Stop() {
        if (poller) {
            try { poller->Stop(); } catch (...) {}
            poller.reset();
        }
        started = false;
    }

    std::string NextOpId() { return wcbv4::MakeOpIdV4(session, ++op_counter); }
    std::string NextGestureId() { return wcbv4::MakeGestureIdV4(session, ++gesture_counter); }

    x::ElementTheme EffectiveTheme() {
        x::ElementTheme theme = x::ElementTheme::Default;
        try {
            if (l1_host) theme = l1_host.ActualTheme();
            if (theme == x::ElementTheme::Default && find_named) {
                auto l1 = find_named(L"L1Grid");
                if (auto fe = l1 ? l1.try_as<x::FrameworkElement>() : nullptr) theme = fe.ActualTheme();
            }
            if (theme == x::ElementTheme::Default) {
                auto req = x::Application::Current().RequestedTheme();
                if (req == x::ApplicationTheme::Light) theme = x::ElementTheme::Light;
                else if (req == x::ApplicationTheme::Dark) theme = x::ElementTheme::Dark;
            }
        } catch (...) {}
        if (theme != x::ElementTheme::Light && theme != x::ElementTheme::Dark) theme = x::ElementTheme::Light;
        return theme;
    }

    V4HostProbe ResolveHost() {
        V4HostProbe probe;
        probe.reason = L"v4_l1_refused";
        try {
            if (tainted) {
                probe.reason = L"v4_l1_tainted:restore_conflict";
                return probe;
            }
            if (!find_named || !find_native_slider) {
                probe.reason = L"v4_l1_refused:callbacks_missing";
                return probe;
            }
            auto l1Node = find_named(L"L1Grid");
            auto sgNode = find_named(L"SlidersGroup");
            auto l1g = l1Node ? l1Node.try_as<xc::Grid>() : nullptr;
            auto sgFe = sgNode ? sgNode.try_as<x::FrameworkElement>() : nullptr;
            if (!l1g || !sgNode || !sgFe) {
                probe.reason = L"v4_l1_refused:l1_or_slidersgroup_missing";
                return probe;
            }
            if (!IsDescendantOrSelf(sgNode, l1g)) {
                probe.reason = L"v4_l1_refused:slidersgroup_not_under_l1grid";
                return probe;
            }
            if (!find_native_slider(sgNode)) {
                probe.reason = L"v4_l1_refused:no_native_slider_anchor";
                return probe;
            }
            const int sgRow = xc::Grid::GetRow(sgFe);
            if (sgRow < 0 || sgRow > static_cast<int>(l1g.RowDefinitions().Size())) {
                probe.reason = L"v4_l1_refused:invalid_sg_row";
                return probe;
            }
            double lw = l1g.ActualWidth();
            if (!(lw > 0.0)) {
                try { l1g.UpdateLayout(); lw = l1g.ActualWidth(); } catch (...) {}
            }
            if (!(lw > 0.0) || !std::isfinite(lw)) {
                probe.reason = L"v4_l1_refused:l1_zero_width";
                return probe;
            }
            probe.grid = l1g;
            probe.slidersGroup = sgFe;
            probe.sgRow = sgRow;
            probe.width = lw;
            // Measure native reference bounds (DIP, relative to L1Grid) so v4
            // template rows align to the native inner content column instead of
            // spanning/clipping at the full L1Grid edge.
            BoundsRelativeTo(sgNode, l1g, &probe.sgX, &probe.sgWidth);
            auto nativeSlider = find_native_slider(sgNode);
            if (nativeSlider) {
                BoundsRelativeTo(nativeSlider, l1g, &probe.sliderX, &probe.sliderWidth);
            }
            auto toggles = find_named(L"TogglesGroup");
            auto gvNode = toggles ? FindDescendantByNameLocal(toggles, L"RootGridView") : nullptr;
            if (gvNode) BoundsRelativeTo(gvNode, l1g, &probe.gvX, &probe.gvWidth);

            if (probe.gvWidth > 40.0 && probe.gvX >= -1.0 &&
                probe.gvX + probe.gvWidth <= lw + 2.0) {
                probe.contentLeft = (std::max)(0.0, probe.gvX);
                probe.contentWidth = (std::min)(probe.gvWidth, lw - probe.contentLeft);
                probe.geomSource = "root_grid_view";
            } else if (probe.sgWidth > 60.0) {
                // SlidersGroup spans the native row; inset to its inner content
                // column using the measured native-sided padding (16 DIP left,
                // 10 DIP right) as the conservative fallback.
                probe.contentLeft = std::clamp(probe.sgX + 16.0, 0.0, lw);
                probe.contentWidth = std::clamp(probe.sgWidth - 26.0, 120.0, lw - probe.contentLeft);
                probe.geomSource = "sliders_group_inset";
            } else {
                probe.contentLeft = 0.0;
                probe.contentWidth = lw;
                probe.geomSource = "l1_full_fallback";
            }
            if (!(probe.contentWidth > 80.0) || !std::isfinite(probe.contentWidth)) {
                probe.contentLeft = 0.0;
                probe.contentWidth = lw;
                probe.geomSource = "l1_full_fallback";
            }
            probe.reason.clear();
        } catch (const winrt::hresult_error& e) {
            probe.reason = L"v4_l1_refused:probe_hresult";
            Log("v4_l1_probe_hresult " + HrText(e));
        } catch (...) {
            probe.reason = L"v4_l1_refused:probe_exception";
        }
        return probe;
    }

    std::string ManifestSig(const UiModelV4& model, x::ElementTheme theme) const {
        std::ostringstream o;
        o << "v4r2|theme=" << static_cast<int>(theme) << '|';
        for (const auto& p : model.providers) {
            SigAdd(o, p.id);
            SigAdd(o, p.title);
            o << p.order << '|';
            for (const auto& g : p.groups) {
                SigAdd(o, g.id);
                SigAdd(o, g.title);
                SigAdd(o, g.template_id);
                o << g.items.size() << '|';
                for (const auto& it : g.items) {
                    SigAdd(o, it.id);
                    SigAdd(o, it.slot);
                    SigAdd(o, it.kind);
                    // Spacer visible/width/grow are applied dynamically through
                    // the primitive + PlanSpacerLayoutV4; they are deliberately
                    // not part of the structural manifest signature so toggling
                    // a spacer never tears down live rows, pending states, or
                    // queued events.
                    o << '|';
                }
            }
        }
        return o.str();
    }

    std::string PendingSig(const std::optional<PendingV4>& p) const {
        if (!p) return "-";
        std::ostringstream o;
        o << p->type << '|' << p->op_id << '|';
        if (p->is_toggle()) o << (p->desired_bool ? '1' : '0');
        else if (p->is_commit()) o << std::setprecision(15) << p->desired_number;
        else if (p->type == "click" || p->type == "more") o << "e";
        o << '|' << std::setprecision(15) << p->deadline;
        return o.str();
    }

    std::optional<PendingV4> MainPending(const ItemStateV4& st) const {
        if (st.local_pending) {
            PendingV4 p;
            p.op_id = st.local_op_id;
            p.deadline = static_cast<double>(st.pending_deadline_ms) / 1000.0;
            switch (st.local_kind) {
                case PendingKindV4::Toggle:
                    p.type = "toggle";
                    p.desired_bool = st.pending_desired_bool;
                    return p;
                case PendingKindV4::Commit:
                    p.type = "commit";
                    p.desired_number = st.pending_desired_number;
                    return p;
                case PendingKindV4::Click:
                    p.type = "click";
                    return p;
                case PendingKindV4::More:
                    break;
                case PendingKindV4::None:
                    break;
            }
        }
        if (st.item.has_pending && st.IsInteractive() &&
            (st.stale_pending_op.empty() || st.item.pending.op_id != st.stale_pending_op)) {
            return st.item.pending;
        }
        return std::nullopt;
    }

    std::optional<PendingV4> MorePending(const ItemStateV4& st) const {
        if (!st.more_inflight) return std::nullopt;
        if (!st.IsInteractive() || st.item.kind != "v4.split_state_button") return std::nullopt;
        PendingV4 p;
        p.type = "more";
        p.op_id = st.more_op_id;
        p.deadline = static_cast<double>(st.more_since_ms + wcbv4::kEphemeralTimeoutMs) / 1000.0;
        return p;
    }

    bool RowsAttached() {
        if (!l1_host || groups.empty() || sections.empty() || !find_named) return false;
        try {
            auto l1Now = find_named(L"L1Grid").try_as<xc::Grid>();
            if (!l1Now || l1Now != l1_host) return false;
            const double curW = l1Now.ActualWidth();
            if (!(curW > 0.0) || !std::isfinite(curW) ||
                std::fabs(curW - mounted_host_width) > 0.75) {
                return false; // panel resized: remeasure and remount
            }
            auto sgNow = find_named(L"SlidersGroup").try_as<x::FrameworkElement>();
            // Mount shifted SlidersGroup (and all native rows at/after it) down
            // by the number of inserted v4 rows (one row per provider section).
            // While mounted its current row is therefore sg_row + sections.size();
            // comparing it to the original insertion row would force a rebuild
            // on every timer tick.
            if (!sgNow || !ParentIsPanel(sgNow, l1_host) ||
                xc::Grid::GetRow(sgNow) != sg_row + static_cast<int>(sections.size())) {
                return false;
            }
            for (const auto& rd : inserted_defs) {
                uint32_t idx = 0;
                if (!l1_host.RowDefinitions().IndexOf(rd, idx)) return false;
            }
            for (const auto& s : sections) {
                if (!s || !s->root || !ParentIsPanel(s->root, l1_host)) return false;
                auto panel = s->root.try_as<xc::Panel>();
                if (!panel) return false;
                for (const auto& g : s->groups) {
                    if (!g || !g->root || !ParentIsPanel(g->root, panel)) return false;
                }
            }
            return true;
        } catch (...) { return false; }
    }

    // ---- host-owned global activity indicator --------------------------------

    void ResetActivityRefs() {
        activity_parent = nullptr;
        activity_text = nullptr;
        activity_in_footer_host = false;
        activity_visible = false;
        activity_active_count = 0;
        activity_have_theme = false;
    }

    bool ActivityAttached() {
        if (!activity_parent || !activity_text) return false;
        if (!ParentIsPanel(activity_text, activity_parent)) return false;
        if (activity_in_footer_host) {
            // The legacy footer builder recreates WinControlBar_FooterHost on
            // configuration/theme refresh; re-mount when the host object is
            // replaced instead of keeping a detached indicator.
            auto current = find_named ? find_named(L"WinControlBar_FooterHost") : nullptr;
            auto host = current ? current.try_as<xc::Panel>() : nullptr;
            if (!host || host != activity_parent) return false;
        }
        return true;
    }

    void DisposeActivityIndicator() {
        try {
            if (activity_parent && activity_text && ParentIsPanel(activity_text, activity_parent)) {
                uint32_t idx = 0;
                if (activity_parent.Children().IndexOf(activity_text, idx)) {
                    activity_parent.Children().RemoveAt(idx);
                }
            }
        } catch (...) {}
        ResetActivityRefs();
    }

    void ApplyActivityTheme(x::ElementTheme theme) {
        if (!activity_text) return;
        try {
            const bool light = theme != x::ElementTheme::Dark;
            // Light: plain black dots as requested. Dark: a near-white neutral
            // so the same text stays legible on the dark footer surface.
            if (light) activity_text.Foreground(MakeBrush(0xFF, 0x00, 0x00, 0x00));
            else activity_text.Foreground(MakeBrush(0xFF, 0xF3, 0xF3, 0xF3));
        } catch (...) {
            try {
                const bool light = theme != x::ElementTheme::Dark;
                if (light) activity_text.Foreground(MakeBrush(0xFF, 0x00, 0x00, 0x00));
                else activity_text.Foreground(MakeBrush(0xFF, 0xF3, 0xF3, 0xF3));
            } catch (...) {}
        }
        activity_theme = theme;
        activity_have_theme = true;
    }

    // Mount one plain text indicator outside the L1Grid row flow. Preferred
    // host is the Hook's own footer StackPanel so the dots sit immediately to
    // the right of the Task Manager button; fallback is FooterGrid's left
    // edge. There is no circle, Border, background, or reserved badge chrome.
    // Mount failure never touches rows or the L1 transaction.
    bool EnsureActivityIndicator() {
        if (activity_text && activity_parent && ActivityAttached()) return true;
        DisposeActivityIndicator();
        try {
            xc::TextBlock text;
            text.Name(L"WinControlBar_V4GlobalActivity");
            text.Width(24.0);
            text.Height(24.0);
            text.FontFamily(xm::FontFamily(L"Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI"));
            text.FontSize(12.0);
            text.TextAlignment(x::TextAlignment::Center);
            text.HorizontalAlignment(x::HorizontalAlignment::Center);
            text.VerticalAlignment(x::VerticalAlignment::Center);
            text.IsHitTestVisible(false);
            // Fixed slot: opacity-only toggle keeps footer layout stable.
            text.Visibility(x::Visibility::Visible);
            text.Opacity(0.0);
            text.Text(HStr(wcbv4::ActivityDotsTextV4()));
            xa::AutomationProperties::SetAutomationId(
                text, winrt::hstring(L"WinControlBar.V4.GlobalActivity"));
            xa::AutomationProperties::SetName(text, winrt::hstring(L"Activity"));

            bool mounted = false;
            bool in_footer_host = false;
            // Primary: append after the Task Manager footer button in the
            // Hook-owned horizontal StackPanel (Spacing=4 + margin left 4).
            auto footerHostNode = find_named ? find_named(L"WinControlBar_FooterHost") : nullptr;
            auto footerHost = footerHostNode ? footerHostNode.try_as<xc::Panel>() : nullptr;
            if (footerHost) {
                text.HorizontalAlignment(x::HorizontalAlignment::Left);
                text.VerticalAlignment(x::VerticalAlignment::Center);
                text.Margin(x::ThicknessHelper::FromLengths(4.0, 0.0, 0.0, 0.0));
                footerHost.Children().Append(text);
                if (ParentIsPanel(text, footerHost)) {
                    activity_parent = footerHost;
                    in_footer_host = true;
                    mounted = true;
                    Log("v4_activity_mount mode=footer_host");
                } else {
                    try { uint32_t idx = 0; if (footerHost.Children().IndexOf(text, idx)) footerHost.Children().RemoveAt(idx); } catch (...) {}
                }
            }
            if (!mounted) {
                auto footerNode = find_named ? find_named(L"FooterGrid") : nullptr;
                auto footer = footerNode ? footerNode.try_as<xc::Grid>() : nullptr;
                if (footer) {
                    text.HorizontalAlignment(x::HorizontalAlignment::Left);
                    text.VerticalAlignment(x::VerticalAlignment::Center);
                    text.Margin(x::ThicknessHelper::FromLengths(8.0, 0.0, 0.0, 0.0));
                    xc::Grid::SetColumn(text, 0);
                    xc::Grid::SetRow(text, 0);
                    footer.Children().Append(text);
                    if (ParentIsPanel(text, footer)) {
                        activity_parent = footer.try_as<xc::Panel>();
                        in_footer_host = false;
                        mounted = true;
                        Log("v4_activity_mount mode=footer_left");
                    } else {
                        try { uint32_t idx = 0; if (footer.Children().IndexOf(text, idx)) footer.Children().RemoveAt(idx); } catch (...) {}
                    }
                }
            }
            if (!mounted) return false;
            activity_text = text;
            activity_in_footer_host = in_footer_host;
            activity_visible = false;
            activity_active_count = 0;
            activity_have_theme = false;
            ApplyActivityTheme(have_theme ? current_theme : EffectiveTheme());
            return true;
        } catch (...) {
            DisposeActivityIndicator();
            return false;
        }
    }

    void UpdateActivityIndicator(std::uint64_t now) {
        if (groups.empty() || !l1_host) {
            if (activity_text || activity_parent) DisposeActivityIndicator();
            return;
        }
        if (!activity_text || !activity_parent || !ActivityAttached()) {
            DisposeActivityIndicator();
            if (!EnsureActivityIndicator()) {
                if (now - last_activity_warn_ms > 2000) {
                    last_activity_warn_ms = now;
                    Log("v4_activity_mount_failed");
                }
                return;
            }
        }
        if (activity_text && (!activity_have_theme || activity_theme != current_theme)) {
            ApplyActivityTheme(current_theme);
        }
        unsigned active = 0;
        for (const auto& gu : groups) {
            if (!gu) continue;
            for (const auto& it : gu->items) {
                if (!it) continue;
                wcbv4::ActivityItemV4 agg;
                agg.online = it->state.online;
                agg.visible = it->state.item.props.visible;
                agg.enabled = it->state.item.props.enabled;
                agg.busy = it->state.item.props.busy;
                agg.pending_for_display = it->state.PendingForDisplay();
                if (wcbv4::ItemContributesActivityV4(agg)) ++active;
            }
        }
        const bool show = wcbv4::ActivityIndicatorVisibleV4(active);
        if (show) {
            // Fixed three dots: no phase animation. Log the count when the
            // indicator becomes visible or the active item count changes.
            if (!activity_visible || active != activity_active_count) {
                activity_visible = true;
                activity_active_count = active;
                try { activity_text.Opacity(1.0); } catch (...) {}
                Log("v4_activity_show active=" + std::to_string(active));
            }
        } else if (activity_visible) {
            activity_visible = false;
            activity_active_count = 0;
            try { activity_text.Opacity(0.0); } catch (...) {}
            Log("v4_activity_hide");
        }
    }

    void UnmountRowsAndDispose() {
        if (l1_host) {
            for (auto& s : sections) {
                if (!s || !s->root) continue;
                try {
                    if (ParentIsPanel(s->root, l1_host)) {
                        uint32_t idx = 0;
                        if (l1_host.Children().IndexOf(s->root, idx)) l1_host.Children().RemoveAt(idx);
                    }
                } catch (...) {}
            }
            bool conflict = false;
            try {
                for (const auto& pr : shifted) {
                    if (auto fe = pr.element.get()) {
                        if (!ParentIsPanel(fe, l1_host) || xc::Grid::GetRow(fe) != pr.written) {
                            conflict = true;
                            Log("v4_l1_restore_conflict field=row");
                            break;
                        }
                    }
                }
                if (!conflict) {
                    for (const auto& pr : spanned) {
                        if (auto fe = pr.element.get()) {
                            if (!ParentIsPanel(fe, l1_host) || xc::Grid::GetRowSpan(fe) != pr.written) {
                                conflict = true;
                                Log("v4_l1_restore_conflict field=span");
                                break;
                            }
                        }
                    }
                }
                if (!conflict) {
                    for (const auto& pr : shifted) {
                        if (auto fe = pr.element.get()) xc::Grid::SetRow(fe, pr.original);
                    }
                    for (const auto& pr : spanned) {
                        if (auto fe = pr.element.get()) xc::Grid::SetRowSpan(fe, pr.original);
                    }
                    for (const auto& rd : inserted_defs) {
                        uint32_t idx = 0;
                        if (l1_host.RowDefinitions().IndexOf(rd, idx)) {
                            l1_host.RowDefinitions().RemoveAt(idx);
                        } else {
                            conflict = true;
                            Log("v4_l1_restore_conflict field=rowdef");
                            break;
                        }
                    }
                }
            } catch (...) {
                conflict = true;
                Log("v4_l1_restore_conflict field=exception");
            }
            if (conflict) {
                tainted = true;
                Log("v4_l1_tainted");
            }
        }
        for (auto& s : sections) {
            if (!s) continue;
            s->groups.clear();
            s->root = nullptr;
            s->stack = nullptr;
            s->divider = nullptr;
        }
        sections.clear();
        DisposeGroups(groups);
        // The indicator lives outside L1Grid; removing it never participates in
        // (or blocks) the native row restore / rollback above.
        DisposeActivityIndicator();
        l1_host = nullptr;
        inserted_defs.clear();
        shifted.clear();
        spanned.clear();
        sg_row = -1;
        mounted_host_width = 0.0;
    }

    void ClearUi() {
        UnmountRowsAndDispose();
        manifest_sig.clear();
        failed_sig.clear();
        failed_at_ms = 0;
        have_theme = false;
        if (poller) {
            try { poller->ClearOutgoing(); } catch (...) {}
        }
    }

    void OnLegacyActiveOnUI() {
        try {
            if (!groups.empty() || l1_host) {
                ClearUi();
                Log("v4_unmounted_legacy_priority");
            } else if (poller) {
                poller->ClearOutgoing();
            }
        } catch (const winrt::hresult_error& e) {
            Log("v4_on_legacy_active_hresult " + HrText(e));
        } catch (...) {
            Log("v4_on_legacy_active_exception");
        }
    }

    bool BuildGroupUi(const wcbv4::ProviderModelV4& provider, const wcbv4::GroupModelV4& groupModel,
                      x::ElementTheme theme, std::size_t rowIndex, std::shared_ptr<V4GroupUi>* out,
                      std::string* err) {
        auto group = std::make_shared<V4GroupUi>();
        group->provider_id = provider.id;
        group->group_id = groupModel.id;
        group->template_id = groupModel.template_id;
        group->online = provider.online;

        for (const auto& im : groupModel.items) {
            auto item = std::make_shared<V4ItemUi>();
            item->state = ItemStateV4(im);
            item->provider_id = provider.id;
            item->group_id = groupModel.id;

            wcbv4::PrimitiveCallbacks cb;
            cb.make_op_id = [this]() { return NextOpId(); };
            cb.make_gesture_id = [this]() { return NextGestureId(); };
            std::weak_ptr<V4GroupUi> weakGroup = group;
            const std::string itemId = im.id;
            cb.on_event = [this, weakGroup, itemId](const wcbv4::PrimitiveEvent& ev) {
                OnPrimitiveEvent(weakGroup, itemId, ev);
            };
            wcbv4::PrimitiveCreateOptions opts;
            if (im.kind == "v4.split_state_button") opts.split_main_action = wcbv4::SplitMainAction::Toggle;
            std::shared_ptr<wcbv4::PrimitiveVisual> visual;
            try {
                visual = wcbv4::create_primitive(im.raw, theme, std::move(cb), opts);
            } catch (const winrt::hresult_error& e) {
                Log("v4_primitive_create_hresult kind=" + im.kind + " what=" + HrText(e));
            } catch (...) {
                Log("v4_primitive_create_exception kind=" + im.kind);
            }
            if (!visual || !visual->valid()) {
                if (visual) { try { visual->dispose(); } catch (...) {} }
                if (err) *err = "primitive_invalid kind=" + im.kind + " item=" + im.id;
                return false;
            }
            item->visual = std::move(visual);
            group->items.push_back(std::move(item));
        }

        // ---- template-specific row layout (closed set of five templates) ----
        auto findI = [&](const char* slot) -> std::shared_ptr<V4ItemUi> { return FindSlot(group, slot); };
        const std::string& tpl = groupModel.template_id;
        // Fixed template frame contract (shared with the App preview): the
        // closed set of five templates has a fixed DIP row height. Unknown
        // template ids are rejected here and are never treated as rows.
        const wcbv4::TemplateFrameV4 frame = wcbv4::TemplateFrameForV4(tpl);
        if (!frame.known) {
            if (err) *err = "unknown_template";
            return false;
        }
        x::FrameworkElement rowFe{ nullptr };
        constexpr double kRowGap = 6.0;
        constexpr double kRowTitleMax = 88.0;
        constexpr double kTileTitleMax = 72.0;

        auto spacerItem = findI("spacer");
        x::FrameworkElement spacerFe{ nullptr };
        bool spacerGrow = false;
        // Always place an existing spacer slot. Visibility=false is applied by
        // the spacer primitive (Collapsed) plus PlanSpacerLayoutV4 (0-width
        // track), so later visible/grow/width changes never need a row rebuild.
        if (spacerItem) {
            spacerFe = RootOf(spacerItem);
            spacerGrow = spacerFe && spacerItem->state.item.props.spacer_grow;
            group->spacer_item = spacerItem;
        }

        if (tpl == "v4.slider_row" || tpl == "v4.slider_with_state") {
            xc::Grid row;
            row.Name(L"WinControlBar_V4Row_" + std::to_wstring(rowIndex));
            row.Height(frame.height); // fixed 42 DIP; children never grow the row
            row.HorizontalAlignment(x::HorizontalAlignment::Stretch);
            row.VerticalAlignment(x::VerticalAlignment::Center);
            xa::AutomationProperties::SetAutomationId(row, winrt::hstring(
                L"WinControlBar.V4.Row." + Utf8ToWide(provider.id) + L"." + Utf8ToWide(groupModel.id)));
            int col = 0;
            auto addAuto = [&]() {
                xc::ColumnDefinition cd;
                cd.Width(x::GridLengthHelper::Auto());
                row.ColumnDefinitions().Append(cd);
                return col++;
            };
            auto addStar = [&]() {
                xc::ColumnDefinition cd;
                cd.Width(x::GridLengthHelper::FromValueAndType(1.0, x::GridUnitType::Star));
                row.ColumnDefinitions().Append(cd);
                return col++;
            };
            auto place = [&](x::FrameworkElement fe, int c, double leftMargin) {
                fe.Margin(x::ThicknessHelper::FromLengths(leftMargin, 0, 0, 0));
                xc::Grid::SetColumn(fe, c);
                row.Children().Append(fe);
            };
            auto title = MakeTitleBlock(groupModel.title, theme, kRowTitleMax, 0.0);
            group->title_block = title;
            place(title, addAuto(), 0.0);
            if (auto lead = findI("lead")) {
                if (auto fe = RootOf(lead)) {
                    fe.VerticalAlignment(x::VerticalAlignment::Center);
                    fe.HorizontalAlignment(x::HorizontalAlignment::Center);
                    place(fe, addAuto(), kRowGap);
                }
            }
            if (spacerFe) {
                const int spacerCol = spacerGrow ? addStar() : addAuto();
                group->spacer_col = spacerCol;
                spacerFe.VerticalAlignment(x::VerticalAlignment::Center);
                if (spacerGrow) {
                    spacerFe.HorizontalAlignment(x::HorizontalAlignment::Stretch);
                    place(spacerFe, spacerCol, kRowGap);
                } else {
                    spacerFe.HorizontalAlignment(x::HorizontalAlignment::Left);
                    place(spacerFe, spacerCol, kRowGap);
                }
            }
            auto main = findI("main");
            if (!main) { if (err) *err = "missing_main"; return false; }
            if (auto mfe = RootOf(main)) {
                mfe.HorizontalAlignment(x::HorizontalAlignment::Stretch);
                mfe.VerticalAlignment(x::VerticalAlignment::Center);
                mfe.MinWidth(96.0);
                group->has_main_slider = true;
                group->main_element = winrt::make_weak(mfe);
                if (spacerGrow) {
                    // Grow spacer owns the free space; slider gets a compact
                    // fixed DIP column so trailing items are pushed right.
                    mfe.Width(120.0);
                    group->main_col = addAuto();
                    place(mfe, group->main_col, kRowGap);
                } else {
                    group->main_col = addStar();
                    place(mfe, group->main_col, kRowGap);
                }
            } else {
                if (err) *err = "missing_visual_main"; return false;
            }
            if (tpl == "v4.slider_with_state") {
                if (auto st = findI("state")) {
                    if (auto fe = RootOf(st)) {
                        fe.Height(36.0);
                        fe.MinWidth(56.0);
                        fe.VerticalAlignment(x::VerticalAlignment::Center);
                        fe.HorizontalAlignment(x::HorizontalAlignment::Left);
                        place(fe, addAuto(), kRowGap);
                    }
                }
            }
            if (auto val = findI("value")) {
                if (auto fe = RootOf(val)) {
                    fe.VerticalAlignment(x::VerticalAlignment::Center);
                    fe.HorizontalAlignment(x::HorizontalAlignment::Right);
                    fe.MaxWidth(96.0);
                    place(fe, addAuto(), kRowGap);
                }
            }
            if (tpl == "v4.slider_row") {
                if (auto trail = findI("trail")) {
                    if (auto fe = RootOf(trail)) {
                        fe.Width(32.0);
                        fe.Height(32.0);
                        fe.MinWidth(32.0);
                        fe.VerticalAlignment(x::VerticalAlignment::Center);
                        fe.HorizontalAlignment(x::HorizontalAlignment::Left);
                        place(fe, addAuto(), kRowGap);
                    }
                }
            }
            rowFe = row;
        } else if (tpl == "v4.info_row") {
            xc::Grid row;
            row.Name(L"WinControlBar_V4Row_" + std::to_wstring(rowIndex));
            row.Height(frame.height); // fixed 60 DIP; maxLines 1..3 centered inside
            row.HorizontalAlignment(x::HorizontalAlignment::Stretch);
            row.VerticalAlignment(x::VerticalAlignment::Center);
            xa::AutomationProperties::SetAutomationId(row, winrt::hstring(
                L"WinControlBar.V4.Row." + Utf8ToWide(provider.id) + L"." + Utf8ToWide(groupModel.id)));
            xa::AutomationProperties::SetName(row, HStr(groupModel.title));
            int col = 0;
            auto addAuto = [&]() {
                xc::ColumnDefinition cd;
                cd.Width(x::GridLengthHelper::Auto());
                row.ColumnDefinitions().Append(cd);
                return col++;
            };
            auto addStar = [&]() {
                xc::ColumnDefinition cd;
                cd.Width(x::GridLengthHelper::FromValueAndType(1.0, x::GridUnitType::Star));
                row.ColumnDefinitions().Append(cd);
                return col++;
            };
            bool first = true;
            auto place = [&](x::FrameworkElement fe, int c) {
                fe.Margin(x::ThicknessHelper::FromLengths(first ? 0.0 : kRowGap, 0, 0, 0));
                first = false;
                xc::Grid::SetColumn(fe, c);
                row.Children().Append(fe);
            };
            if (auto lead = findI("lead")) {
                if (auto fe = RootOf(lead)) {
                    fe.VerticalAlignment(x::VerticalAlignment::Center);
                    fe.HorizontalAlignment(x::HorizontalAlignment::Center);
                    place(fe, addAuto());
                }
            }
            if (spacerFe) {
                const int spacerCol = spacerGrow ? addStar() : addAuto();
                group->spacer_col = spacerCol;
                spacerFe.VerticalAlignment(x::VerticalAlignment::Center);
                if (spacerGrow) {
                    spacerFe.HorizontalAlignment(x::HorizontalAlignment::Stretch);
                    place(spacerFe, spacerCol);
                } else {
                    spacerFe.HorizontalAlignment(x::HorizontalAlignment::Left);
                    place(spacerFe, spacerCol);
                }
            }
            if (auto txt = findI("text")) {
                if (auto fe = RootOf(txt)) {
                    fe.VerticalAlignment(x::VerticalAlignment::Center);
                    if (spacerGrow) {
                        fe.HorizontalAlignment(x::HorizontalAlignment::Left);
                        fe.MaxWidth(168.0);
                        place(fe, addAuto());
                    } else {
                        fe.HorizontalAlignment(x::HorizontalAlignment::Stretch);
                        fe.MinWidth(48.0);
                        place(fe, addStar());
                    }
                }
            }
            if (auto act = findI("action")) {
                if (auto fe = RootOf(act)) {
                    fe.Height(36.0);
                    fe.MinWidth(64.0);
                    fe.VerticalAlignment(x::VerticalAlignment::Center);
                    fe.HorizontalAlignment(x::HorizontalAlignment::Right);
                    place(fe, addAuto());
                }
            }
            rowFe = row;
        } else if (tpl == "v4.action_tile" || tpl == "v4.split_tile") {
            // Grid (not StackPanel) so the optional spacer can grow and the
            // optional label can ellipsize inside the native content column.
            xc::Grid row;
            row.Name(L"WinControlBar_V4Row_" + std::to_wstring(rowIndex));
            row.Height(frame.height); // fixed 48 DIP; children never grow the row
            row.HorizontalAlignment(x::HorizontalAlignment::Stretch);
            row.VerticalAlignment(x::VerticalAlignment::Center);
            xa::AutomationProperties::SetAutomationId(row, winrt::hstring(
                L"WinControlBar.V4.Row." + Utf8ToWide(provider.id) + L"." + Utf8ToWide(groupModel.id)));
            int col = 0;
            auto addAuto = [&]() {
                xc::ColumnDefinition cd;
                cd.Width(x::GridLengthHelper::Auto());
                row.ColumnDefinitions().Append(cd);
                return col++;
            };
            auto addStar = [&]() {
                xc::ColumnDefinition cd;
                cd.Width(x::GridLengthHelper::FromValueAndType(1.0, x::GridUnitType::Star));
                row.ColumnDefinitions().Append(cd);
                return col++;
            };
            auto place = [&](x::FrameworkElement fe, int c, double leftMargin) {
                fe.Margin(x::ThicknessHelper::FromLengths(leftMargin, 0, 0, 0));
                xc::Grid::SetColumn(fe, c);
                row.Children().Append(fe);
            };
            auto title = MakeTitleBlock(groupModel.title, theme, kTileTitleMax, 0.0);
            group->title_block = title;
            place(title, addAuto(), 0.0);
            if (spacerFe) {
                const int spacerCol = spacerGrow ? addStar() : addAuto();
                group->spacer_col = spacerCol;
                spacerFe.VerticalAlignment(x::VerticalAlignment::Center);
                if (spacerGrow) {
                    spacerFe.HorizontalAlignment(x::HorizontalAlignment::Stretch);
                    place(spacerFe, spacerCol, kRowGap);
                } else {
                    spacerFe.HorizontalAlignment(x::HorizontalAlignment::Left);
                    place(spacerFe, spacerCol, kRowGap);
                }
            }
            auto action = findI("action");
            if (!action) { if (err) *err = "missing_action"; return false; }
            if (auto fe = RootOf(action)) {
                if (tpl == "v4.action_tile") {
                    fe.Width(128.0);
                    fe.MinWidth(128.0);
                    fe.Height(48.0);
                } else {
                    fe.Width(144.0);
                    fe.MinWidth(144.0);
                    fe.Height(48.0);
                }
                fe.HorizontalAlignment(x::HorizontalAlignment::Left);
                fe.VerticalAlignment(x::VerticalAlignment::Center);
                place(fe, addAuto(), kRowGap);
            } else {
                if (err) *err = "missing_visual_action"; return false;
            }
            if (auto badge = findI("badge")) {
                if (auto fe = RootOf(badge)) {
                    fe.VerticalAlignment(x::VerticalAlignment::Center);
                    fe.HorizontalAlignment(x::HorizontalAlignment::Left);
                    place(fe, addAuto(), kRowGap);
                }
            }
            if (auto label = findI("label")) {
                if (auto fe = RootOf(label)) {
                    fe.VerticalAlignment(x::VerticalAlignment::Center);
                    fe.HorizontalAlignment(x::HorizontalAlignment::Left);
                    if (spacerGrow) {
                        fe.MaxWidth(84.0);
                        place(fe, addAuto(), kRowGap);
                    } else {
                        fe.HorizontalAlignment(x::HorizontalAlignment::Stretch);
                        place(fe, addStar(), kRowGap);
                    }
                }
            }
            rowFe = row;
        } else {
            if (err) *err = "unknown_template";
            return false;
        }
        if (!rowFe) { if (err) *err = "row_build_failed"; return false; }
        group->root = rowFe;
        *out = group;
        return true;
    }

    bool BuildLocalGroups(const UiModelV4& model, x::ElementTheme theme,
                          double contentLeft, double contentWidth,
                          std::vector<std::shared_ptr<V4GroupUi>>* locals,
                          std::vector<std::shared_ptr<V4SectionUi>>* localSections,
                          std::string* err) {
        std::vector<std::shared_ptr<V4GroupUi>> built;
        std::vector<std::shared_ptr<V4SectionUi>> builtSections;
        const auto plan = wcbv4::PlanProviderSectionsV4(model.providers);
        if (plan.empty()) {
            if (err) *err = "no_provider_sections";
            return false;
        }
        const double safeWidth = (std::isfinite(contentWidth) && contentWidth > 80.0)
                                     ? contentWidth : 0.0;
        const wcbv4::ThemePaletteV4 palette =
            (theme == x::ElementTheme::Dark) ? wcbv4::DarkPaletteV4() : wcbv4::LightPaletteV4();
        xm::Brush dividerBrush{ nullptr };
        try {
            dividerBrush = MakeBrush(palette.border_normal.a, palette.border_normal.r,
                                     palette.border_normal.g, palette.border_normal.b);
        } catch (...) {
            try { dividerBrush = MakeBrush(0x30, 0x80, 0x80, 0x80); } catch (...) {}
        }

        for (std::size_t sectionIndex = 0; sectionIndex < plan.size(); ++sectionIndex) {
            const auto& sp = plan[sectionIndex];
            if (sp.provider_index >= model.providers.size() || sp.group_indices.empty()) {
                DisposeGroups(built);
                if (err) *err = "invalid_section_plan";
                return false;
            }
            const auto& prov = model.providers[sp.provider_index];
            auto section = std::make_shared<V4SectionUi>();
            section->provider_id = prov.id;
            section->online = prov.online;
            xc::StackPanel stack;
            stack.Name(L"WinControlBar_V4Section_" + std::to_wstring(sectionIndex));
            stack.Orientation(xc::Orientation::Vertical);
            stack.Spacing(wcbv4::kProviderSectionInnerGroupGapV4);
            stack.HorizontalAlignment(x::HorizontalAlignment::Stretch);
            stack.VerticalAlignment(x::VerticalAlignment::Center);
            xa::AutomationProperties::SetAutomationId(stack, winrt::hstring(
                L"WinControlBar.V4.Section." + Utf8ToWide(prov.id)));
            section->stack = stack;

            if (wcbv4::ProviderSectionHasDividerBeforeV4(plan, sectionIndex)) {
                xc::Border divider;
                divider.Name(L"WinControlBar_V4Divider_" + std::to_wstring(sectionIndex));
                divider.Height(wcbv4::kProviderSectionDividerThicknessV4);
                // StackPanel.Spacing already adds the inner group gap below
                // the divider; reduce the bottom margin by that amount so the
                // visual gap above/below stays at ~8 DIP each side.
                const double bottomGap = (std::max)(
                    0.0, wcbv4::kProviderSectionDividerGapV4 - wcbv4::kProviderSectionInnerGroupGapV4);
                divider.Margin(x::ThicknessHelper::FromLengths(
                    0.0, wcbv4::kProviderSectionDividerGapV4, 0.0, bottomGap));
                divider.HorizontalAlignment(x::HorizontalAlignment::Stretch);
                divider.VerticalAlignment(x::VerticalAlignment::Center);
                divider.IsHitTestVisible(false);
                if (dividerBrush) divider.Background(dividerBrush);
                xa::AutomationProperties::SetAutomationId(divider, winrt::hstring(
                    L"WinControlBar.V4.Divider." + Utf8ToWide(prov.id)));
                stack.Children().Append(divider);
                section->divider = divider;
                section->has_divider = true;
            }

            for (std::size_t gi : sp.group_indices) {
                if (gi >= prov.groups.size()) {
                    DisposeGroups(built);
                    if (err) *err = "invalid_group_index";
                    return false;
                }
                const auto& grp = prov.groups[gi];
                std::shared_ptr<V4GroupUi> g;
                std::string gerr;
                if (!BuildGroupUi(prov, grp, theme, sectionIndex, &g, &gerr)) {
                    DisposeGroups(built);
                    if (err) *err = gerr;
                    return false;
                }
                if (g && g->root) {
                    // Group rows stretch inside the section; the section root
                    // owns the measured native inner-column width/margin.
                    g->root.HorizontalAlignment(x::HorizontalAlignment::Stretch);
                    stack.Children().Append(g->root);
                    section->groups.push_back(g);
                }
                built.push_back(std::move(g));
                if (built.size() > kMaxV4Groups) {
                    DisposeGroups(built);
                    if (err) *err = "too_many_groups";
                    return false;
                }
            }
            if (section->groups.empty()) {
                DisposeGroups(built);
                if (err) *err = "empty_section";
                return false;
            }
            if (safeWidth > 0.0) {
                stack.Width(safeWidth);
                stack.MaxWidth(safeWidth);
                stack.HorizontalAlignment(x::HorizontalAlignment::Left);
                stack.Margin(x::ThicknessHelper::FromLengths(
                    (std::max)(0.0, contentLeft), 0, 0, 0));
            }
            section->root = stack;
            builtSections.push_back(std::move(section));
        }
        *locals = std::move(built);
        *localSections = std::move(builtSections);
        return true;
    }

    void ApplyModelToGroups(const UiModelV4& model, const std::vector<std::shared_ptr<V4GroupUi>>& target,
                            std::uint64_t now, std::uint64_t linkGen) {
        for (const auto& prov : model.providers) {
            for (const auto& grp : prov.groups) {
                std::shared_ptr<V4GroupUi> gu;
                for (const auto& cand : target) {
                    if (cand && cand->provider_id == prov.id && cand->group_id == grp.id) { gu = cand; break; }
                }
                if (!gu) continue;
                gu->online = prov.online;
                for (const auto& im : grp.items) {
                    auto it = FindItem(gu, im.id);
                    if (!it) continue;
                    const bool was_commit = it->state.local_pending && it->state.local_kind == PendingKindV4::Commit;
                    it->state.ApplySnapshot(im, prov.online, now, linkGen);
                    // An ack/reject-free snapshot may have freed the pending
                    // slot for a newer queued slider value: send it at once.
                    FlushQueuedCommit(*it, prov.id, grp.id, now);
                    const bool now_commit = it->state.local_pending && it->state.local_kind == PendingKindV4::Commit;
                    if (was_commit && !now_commit) it->needs_force_sync = true;
                }
            }
        }
    }

    void TickStates(const std::vector<std::shared_ptr<V4GroupUi>>& target, std::uint64_t now) {
        for (const auto& gu : target) {
            if (!gu) continue;
            for (const auto& it : gu->items) {
                if (!it) continue;
                const bool was_commit = it->state.local_pending && it->state.local_kind == PendingKindV4::Commit;
                const bool was_main = it->state.local_pending;
                const bool was_more = it->state.more_inflight;
                if (it->state.Tick(now)) {
                    FlushQueuedCommit(*it, gu->provider_id, gu->group_id, now);
                    const bool now_commit = it->state.local_pending && it->state.local_kind == PendingKindV4::Commit;
                    if (was_commit && !now_commit) it->needs_force_sync = true;
                    if (was_main && !it->state.local_pending) {
                        Log("v4_pending_timeout item=" + gu->group_id + "." + it->state.item.id);
                    }
                    if (was_more && !it->state.more_inflight) {
                        Log("v4_more_pending_timeout item=" + gu->group_id + "." + it->state.item.id);
                    }
                }
            }
        }
    }

    void UpdateItemVisual(V4ItemUi& it) {
        if (!it.visual) return;
        const bool was_commit = it.local_commit_active;
        const bool now_commit = it.state.local_pending && it.state.local_kind == PendingKindV4::Commit;
        if (was_commit && !now_commit) it.needs_force_sync = true;
        it.local_commit_active = now_commit;

        const auto mainP = MainPending(it.state);
        const auto moreP = MorePending(it.state);
        const std::string mainSig = PendingSig(mainP);
        const std::string moreSig = PendingSig(moreP);
        const std::string propsSig = it.state.item.raw.props_json + "\n" + it.state.item.id + "\n" + it.state.item.kind;
        const bool offline = !it.state.online;
        const bool propsChanged = !it.have_applied || propsSig != it.last_props_sig;
        const bool offlineChanged = !it.have_applied || offline != it.last_offline;
        const bool mainChanged = !it.have_applied || mainSig != it.last_pending_sig;
        const bool moreChanged = !it.have_applied || moreSig != it.last_more_sig;
        const bool force = it.needs_force_sync;
        const bool mainActiveNow = mainP.has_value();
        const bool moreActiveNow = moreP.has_value();
        if (it.have_applied && mainActiveNow != it.last_main_active) {
            Log(std::string("v4_pending_") + (mainActiveNow ? "begin" : "end") +
                " item=" + it.group_id + "." + it.state.item.id +
                (mainActiveNow ? (" type=" + mainP->type) : std::string()) +
                (mainActiveNow ? (" opId=" + mainP->op_id) : std::string()));
        }
        if (it.have_applied && moreActiveNow != it.last_more_active) {
            Log(std::string("v4_more_pending_") + (moreActiveNow ? "begin" : "end") +
                " item=" + it.group_id + "." + it.state.item.id);
        }
        it.last_main_active = mainActiveNow;
        it.last_more_active = moreActiveNow;

        if (force) {
            try { it.visual->reset_preview(); } catch (...) {}
            try { it.visual->update(it.state.item.raw); } catch (...) {}
            try { it.visual->set_offline(offline); } catch (...) {}
            try { it.visual->set_pending(mainP); } catch (...) {}
            try { it.visual->set_more_pending(moreP); } catch (...) {}
            try { it.visual->reset_preview(); } catch (...) {}
            it.needs_force_sync = false;
        } else {
            if (propsChanged) {
                try { it.visual->update(it.state.item.raw); } catch (...) {}
            }
            if (offlineChanged) {
                try { it.visual->set_offline(offline); } catch (...) {}
            }
            if (mainChanged) {
                try { it.visual->set_pending(mainP); } catch (...) {}
            }
            if (moreChanged) {
                try { it.visual->set_more_pending(moreP); } catch (...) {}
            }
        }
        it.last_props_sig = propsSig;
        it.last_offline = offline;
        it.last_pending_sig = mainSig;
        it.last_more_sig = moreSig;
        it.have_applied = true;
    }

    // Apply the pure spacer track plan to a mounted/built row Grid. Only writes
    // XAML when the plan actually changed, so steady-state ticks are cheap and
    // layout does not churn.
    void ApplySpacerLayout(const std::shared_ptr<V4GroupUi>& gu) {
        if (!gu || !gu->root) return;
        auto rootGrid = gu->root.try_as<xc::Grid>();
        if (!rootGrid) return;
        bool haveSlot = gu->spacer_item && gu->spacer_col >= 0;
        bool visible = false;
        bool grow = false;
        if (gu->spacer_item) {
            visible = gu->spacer_item->state.item.props.visible;
            grow = gu->spacer_item->state.item.props.spacer_grow;
        }
        const wcbv4::SpacerLayoutPlanV4 plan = wcbv4::PlanSpacerLayoutV4(
            haveSlot, visible, grow, gu->has_main_slider);
        const int code = static_cast<int>(plan.spacer_track) * 100 +
                         static_cast<int>(plan.main_track) * 10 +
                         (plan.main_width > 0.0 ? 1 : 0);
        if (gu->applied_spacer_layout == code) return;
        try {
            auto cols = rootGrid.ColumnDefinitions();
            auto trackLength = [](wcbv4::TrackKindV4 k) -> x::GridLength {
                if (k == wcbv4::TrackKindV4::Star)
                    return x::GridLengthHelper::FromValueAndType(1.0, x::GridUnitType::Star);
                if (k == wcbv4::TrackKindV4::Zero)
                    return x::GridLengthHelper::FromValueAndType(0.0, x::GridUnitType::Pixel);
                return x::GridLengthHelper::Auto();
            };
            if (haveSlot && gu->spacer_col >= 0 &&
                static_cast<uint32_t>(gu->spacer_col) < cols.Size()) {
                cols.GetAt(static_cast<uint32_t>(gu->spacer_col)).Width(trackLength(plan.spacer_track));
            }
            if (gu->has_main_slider && gu->main_col >= 0 &&
                static_cast<uint32_t>(gu->main_col) < cols.Size()) {
                cols.GetAt(static_cast<uint32_t>(gu->main_col)).Width(trackLength(plan.main_track));
                if (auto fe = gu->main_element.get()) {
                    fe.Width(plan.main_width > 0.0 ? plan.main_width
                                                   : std::numeric_limits<double>::quiet_NaN());
                }
            }
            gu->applied_spacer_layout = code;
        } catch (...) {
            Log("v4_spacer_layout_exception group=" + gu->provider_id + "." + gu->group_id);
        }
    }

    void UpdateAllVisuals(const std::vector<std::shared_ptr<V4GroupUi>>& target, x::ElementTheme theme) {
        (void)theme;
        for (const auto& gu : target) {
            if (!gu) continue;
            bool anyVisible = false;
            for (const auto& it : gu->items) {
                if (!it) continue;
                UpdateItemVisual(*it);
                    if (it->state.item.props.visible) anyVisible = true;
                }
            ApplySpacerLayout(gu);
            try {
                if (gu->root) gu->root.Visibility(anyVisible ? x::Visibility::Visible : x::Visibility::Collapsed);
                if (gu->title_block) gu->title_block.Opacity(gu->online ? 1.0 : 0.55);
            } catch (...) {}
        }
        UpdateSectionVisibility();
    }

    void UpdateSectionVisibility() {
        for (const auto& section : sections) {
            if (!section) continue;
            bool anyVisible = false;
            for (const auto& gu : section->groups) {
                if (!gu || !gu->root) continue;
                try {
                    if (gu->root.Visibility() == x::Visibility::Visible) {
                        anyVisible = true;
                        break;
                    }
                } catch (...) {}
            }
            try {
                if (section->divider) {
                    section->divider.Visibility(
                        (section->has_divider && anyVisible) ? x::Visibility::Visible
                                                            : x::Visibility::Collapsed);
                }
                if (section->root) {
                    section->root.Visibility(anyVisible ? x::Visibility::Visible
                                                        : x::Visibility::Collapsed);
                }
            } catch (...) {}
        }
    }

    void LogIgnored(const std::string& what) {
        const std::uint64_t now = NowEpochMs();
        if (now - last_ignore_log_ms > 2000) {
            last_ignore_log_ms = now;
            Log("v4_local_event_ignored " + what);
        }
    }

    bool EnqueueEvent(const std::string& provider_id, const std::string& group_id,
                      const std::string& item_id, const wcbv4::EventV4& ev) {
        if (!poller) return false;
        V4EventPost post;
        post.provider = provider_id;
        post.body = wcbv4::BuildEventJsonV4(ev);
        post.op_id = ev.op_id;
        post.group_id = group_id;
        post.item_id = item_id;
        post.type = ev.type;
        const bool ok = poller->Enqueue(std::move(post));
        if (ok && ev.type != "change") {
            Log("v4_event_queued type=" + ev.type + " provider=" + provider_id +
                " group=" + group_id + " item=" + item_id +
                (ev.op_id.empty() ? std::string() : (" opId=" + ev.op_id)));
        }
        return ok;
    }

    // Latest-wins successor: once the in-flight commit cleared, promote the
    // queued newest value to a real pending commit and send it in order. A
    // failure to enqueue is treated like a rejected event (never retried).
    bool FlushQueuedCommit(V4ItemUi& it, const std::string& provider_id,
                           const std::string& group_id, std::uint64_t now) {
        if (!it.state.HasQueuedCommit()) return false;
        wcbv4::EventV4 ev;
        if (!it.state.PromoteQueuedCommit(now, &ev)) return false;
        ev.group_id = group_id;
        Log("v4_commit_promoted item=" + group_id + "." + it.state.item.id +
            " desired=" + std::to_string(ev.number_value));
        if (!EnqueueEvent(provider_id, group_id, it.state.item.id, ev)) {
            it.state.OnEventResult(ev.op_id, false, now);
            it.needs_force_sync = true;
        }
        return true;
    }

    bool IsLiveGroup(const std::shared_ptr<V4GroupUi>& group) const {
        if (!group) return false;
        for (const auto& g : groups) {
            if (g == group) return true;
        }
        return false;
    }

    void OnPrimitiveEvent(const std::weak_ptr<V4GroupUi>& weakGroup, const std::string& item_id,
                          const wcbv4::PrimitiveEvent& ev) {
        try {
            auto group = weakGroup.lock();
            if (!group || !IsLiveGroup(group)) return;
            auto item = FindItem(group, item_id);
            if (!item) return;
            const std::uint64_t now = NowEpochMs();
            const std::string op = ev.op_id ? *ev.op_id : std::string();

            if (ev.type == wcbv4::PrimitiveEventType::Change) {
                if (!item->state.CanSendChange() || !ev.gesture_id || !ev.number_value) return;
                wcbv4::EventV4 ch;
                ch.type = "change";
                ch.group_id = group->group_id;
                ch.item_id = item->state.item.id;
                ch.gesture_id = *ev.gesture_id;
                ch.has_value = true;
                ch.number_value = *ev.number_value;
                EnqueueEvent(group->provider_id, group->group_id, item->state.item.id, ch);
                return;
            }

            wcbv4::EventV4 out;
            std::string err;
            bool ok = false;
            switch (ev.type) {
                case wcbv4::PrimitiveEventType::Click:
                    ok = item->state.BeginClick(now, op, &out, &err);
                    break;
                case wcbv4::PrimitiveEventType::Toggle: {
                    const bool desired = ev.bool_value ? *ev.bool_value : !item->state.item.props.checked;
                    ok = item->state.AdoptToggle(now, op, desired, &out, &err);
                    break;
                }
                case wcbv4::PrimitiveEventType::More:
                    ok = item->state.BeginMore(now, op, &out, &err);
                    break;
                case wcbv4::PrimitiveEventType::Commit:
                    if (ev.op_id && ev.gesture_id && ev.number_value) {
                        bool queued = false;
                        ok = item->state.AdoptCommitLatest(now, *ev.op_id, *ev.gesture_id, *ev.number_value,
                                                           &out, &queued, &err);
                        if (ok && queued) {
                            // A commit is already in flight (or waiting for the
                            // Hub slot): keep only this newest value in the
                            // queue and keep showing it as the live preview.
                            Log("v4_commit_queued item=" + group->group_id + "." + item->state.item.id +
                                " desired=" + std::to_string(*ev.number_value) +
                                " opId=" + *ev.op_id);
                            FlushQueuedCommit(*item, group->provider_id, group->group_id, now);
                            UpdateItemVisual(*item);
                            return;
                        }
                    } else {
                        err = "incomplete_commit_event";
                    }
                    break;
                default:
                    err = "unsupported_event";
                    break;
            }
            if (!ok) {
                LogIgnored("type=" + std::string(wcbv4::primitive_event_type_name(ev.type)) +
                           " item=" + item_id + " reason=" + err);
                if (ev.type == wcbv4::PrimitiveEventType::Commit || ev.type == wcbv4::PrimitiveEventType::Change) {
                    item->needs_force_sync = true;
                    UpdateItemVisual(*item);
                }
                return;
            }
            out.group_id = group->group_id;
            if (!EnqueueEvent(group->provider_id, group->group_id, item->state.item.id, out)) {
                item->state.OnEventResult(out.op_id, false, now);
                if (out.type == "commit") item->needs_force_sync = true;
            }
            UpdateItemVisual(*item);
        } catch (const winrt::hresult_error& e) {
            Log("v4_primitive_event_hresult " + HrText(e));
        } catch (...) {
            Log("v4_primitive_event_exception");
        }
    }

    void ApplyEventResult(const V4EventResult& res, std::uint64_t now) {
        for (const auto& gu : groups) {
            if (!gu || gu->provider_id != res.provider || gu->group_id != res.group_id) continue;
            auto it = FindItem(gu, res.item_id);
            if (!it) continue;
            const bool was_commit = it->state.local_pending && it->state.local_kind == PendingKindV4::Commit;
            const bool changed = it->state.OnEventResult(res.op_id, res.accepted, now);
            if (changed) {
                Log(std::string("v4_event_result accepted=") + (res.accepted ? "1" : "0") +
                    " type=" + res.type + " item=" + gu->group_id + "." + res.item_id +
                    " opId=" + res.op_id);
            }
            if (changed) {
                // Rejection/timeout of the in-flight commit frees the slot for
                // the newest queued value before visuals are refreshed.
                FlushQueuedCommit(*it, gu->provider_id, gu->group_id, now);
                const bool now_commit = it->state.local_pending && it->state.local_kind == PendingKindV4::Commit;
                if (was_commit && !now_commit) it->needs_force_sync = true;
                UpdateItemVisual(*it);
            }
            return;
        }
    }

    bool RebuildRows(const UiModelV4& model, x::ElementTheme theme, std::uint64_t now,
                     std::uint64_t gen, const std::string& sig) {
        ClearUi();
        V4HostProbe probe = ResolveHost();
        if (!probe.grid) {
            const std::uint64_t tnow = NowEpochMs();
            if (probe.reason != last_host_warn_reason || tnow - last_host_warn_ms > 2000) {
                last_host_warn_reason = probe.reason;
                last_host_warn_ms = tnow;
                Log("v4_no_safe_host reason=" + WideToUtf8(probe.reason));
            }
            return false;
        }
        Log("v4_host_ready sgRow=" + std::to_string(probe.sgRow) +
            " width=" + std::to_string(probe.width) +
            " contentLeft=" + std::to_string(probe.contentLeft) +
            " contentWidth=" + std::to_string(probe.contentWidth) +
            " sgX=" + std::to_string(probe.sgX) + " sgW=" + std::to_string(probe.sgWidth) +
            " sliderX=" + std::to_string(probe.sliderX) + " sliderW=" + std::to_string(probe.sliderWidth) +
            " gvX=" + std::to_string(probe.gvX) + " gvW=" + std::to_string(probe.gvWidth) +
            " geometry=" + probe.geomSource);
        std::vector<std::shared_ptr<V4GroupUi>> locals;
        std::vector<std::shared_ptr<V4SectionUi>> localSections;
        std::string berr;
        if (!BuildLocalGroups(model, theme, probe.contentLeft, probe.contentWidth,
                              &locals, &localSections, &berr)) {
            Log("v4_rows_build_failed reason=" + berr);
            failed_sig = sig;
            failed_at_ms = now;
            return false;
        }
        auto disposeLocal = [&]() {
            for (auto& s : localSections) {
                if (!s) continue;
                s->groups.clear();
                s->root = nullptr;
                s->stack = nullptr;
                s->divider = nullptr;
            }
            localSections.clear();
            for (auto& g : locals) {
                if (g) g->root = nullptr;
            }
            DisposeGroups(locals);
        };
        ApplyModelToGroups(model, locals, now, gen);
        TickStates(locals, now);
        UpdateAllVisuals(locals, theme);

        xc::Grid grid = probe.grid;
        const std::size_t n = localSections.size();
        const int sgRow = probe.sgRow;
        if (n == 0 || sgRow < 0 || sgRow > static_cast<int>(grid.RowDefinitions().Size()) ||
            static_cast<int>(grid.RowDefinitions().Size()) + static_cast<int>(n) > 256) {
            Log("v4_l1_mount_rejected invalid_sg_row_or_limit");
            disposeLocal();
            return false;
        }

        std::vector<V4L1ShiftRecord> localShifted, localSpanned;
        std::vector<xc::RowDefinition> localDefs;
        auto rollback = [&]() {
            bool conflict = false;
            for (auto& pr : localShifted) {
                if (auto fe = pr.element.get()) {
                    try {
                        if (ParentIsPanel(fe, grid) && xc::Grid::GetRow(fe) == pr.written) {
                            xc::Grid::SetRow(fe, pr.original);
                        } else conflict = true;
                    } catch (...) { conflict = true; }
                }
            }
            for (auto& pr : localSpanned) {
                if (auto fe = pr.element.get()) {
                    try {
                        if (ParentIsPanel(fe, grid) && xc::Grid::GetRowSpan(fe) == pr.written) {
                            xc::Grid::SetRowSpan(fe, pr.original);
                        } else conflict = true;
                    } catch (...) { conflict = true; }
                }
            }
            for (const auto& rd : localDefs) {
                try {
                    uint32_t idx = 0;
                    if (grid.RowDefinitions().IndexOf(rd, idx)) grid.RowDefinitions().RemoveAt(idx);
                    else conflict = true;
                } catch (...) { conflict = true; }
            }
            if (conflict) {
                tainted = true;
                Log("v4_l1_mount_rollback_conflict");
            }
        };

        try {
            const uint32_t cc = grid.Children().Size();
            for (uint32_t i = 0; i < cc; ++i) {
                auto fe = grid.Children().GetAt(i).try_as<x::FrameworkElement>();
                if (!fe || IsPluginOwnedNode(fe)) continue;
                const int r = xc::Grid::GetRow(fe);
                const int rs = xc::Grid::GetRowSpan(fe);
                if (r >= sgRow) {
                    const int written = r + static_cast<int>(n);
                    xc::Grid::SetRow(fe, written);
                    localShifted.emplace_back(fe, r, written);
                } else if (rs > 1 && r + rs > sgRow) {
                    const int written = rs + static_cast<int>(n);
                    xc::Grid::SetRowSpan(fe, written);
                    localSpanned.emplace_back(fe, rs, written);
                }
            }
            for (std::size_t di = 0; di < n; ++di) {
                xc::RowDefinition rd;
                rd.Height(x::GridLengthHelper::Auto());
                const uint32_t at = static_cast<uint32_t>(sgRow + static_cast<int>(di));
                if (at < grid.RowDefinitions().Size()) grid.RowDefinitions().InsertAt(at, rd);
                else grid.RowDefinitions().Append(rd);
                localDefs.push_back(rd);
            }
        } catch (const winrt::hresult_error& e) {
            Log("v4_l1_mount_shift_hresult " + HrText(e));
            rollback();
            disposeLocal();
            return false;
        } catch (...) {
            Log("v4_l1_mount_shift_exception");
            rollback();
            disposeLocal();
            return false;
        }

        std::vector<std::shared_ptr<V4SectionUi>> attached;
        bool attachOk = true;
        const int cols = static_cast<int>(grid.ColumnDefinitions().Size());
        for (auto& s : localSections) {
            try {
                grid.Children().Append(s->root);
                xc::Grid::SetRow(s->root, sgRow + static_cast<int>(attached.size()));
                xc::Grid::SetColumnSpan(s->root, (std::max)(1, cols));
            } catch (const winrt::hresult_error& e) {
                Log("v4_l1_attach_hresult " + HrText(e));
                attachOk = false;
                break;
            } catch (...) {
                attachOk = false;
                break;
            }
            if (!ParentIsPanel(s->root, grid)) { attachOk = false; break; }
            attached.push_back(s);
        }
        if (!attachOk) {
            for (auto it = attached.rbegin(); it != attached.rend(); ++it) {
                try {
                    if ((*it) && (*it)->root && ParentIsPanel((*it)->root, grid)) {
                        uint32_t idx = 0;
                        if (grid.Children().IndexOf((*it)->root, idx)) grid.Children().RemoveAt(idx);
                    }
                } catch (...) {}
            }
            rollback();
            disposeLocal();
            Log("v4_rows_attach_failed hostW=" + std::to_string(probe.width));
            return false;
        }

        l1_host = grid;
        sg_row = sgRow;
        mounted_host_width = probe.width;
        inserted_defs = std::move(localDefs);
        shifted = std::move(localShifted);
        spanned = std::move(localSpanned);
        groups = std::move(locals);
        sections = std::move(localSections);
        manifest_sig = sig;
        failed_sig.clear();
        failed_at_ms = 0;
        current_theme = theme;
        have_theme = true;
        UpdateSectionVisibility();
        std::size_t items = 0, pending = 0;
        for (const auto& g : groups) {
            items += g->items.size();
            for (const auto& it : g->items) if (it && it->state.PendingForDisplay()) ++pending;
        }
        Log("v4_rows_mounted sections=" + std::to_string(sections.size()) +
            " groups=" + std::to_string(groups.size()) +
            " items=" + std::to_string(items) + " pending=" + std::to_string(pending) +
            " insertRow=" + std::to_string(sgRow) +
            " hostW=" + std::to_string(probe.width) +
            " theme=" + std::to_string(static_cast<int>(theme)));
        // Mount the global indicator after the row transaction committed; a
        // host injection failure must never disturb L1 rows or rollback.
        if (!EnsureActivityIndicator()) {
            last_activity_warn_ms = now;
            Log("v4_activity_mount_failed");
        }
        return true;
    }

    void OnTick() {
        if (!started || !box) return;
        try {
            const bool legacyNow = legacy_visual ? legacy_visual() : false;
            if (legacyNow) {
                if (!groups.empty() || l1_host) OnLegacyActiveOnUI();
                return;
            }
            const std::uint64_t now = NowEpochMs();
            std::deque<V4EventResult> results;
            {
                std::lock_guard<std::mutex> lk(box->mu);
                results.swap(box->results);
            }
            for (const auto& r : results) ApplyEventResult(r, now);

            bool link = false;
            bool has = false;
            std::uint64_t gen = 0;
            UiModelV4 model;
            {
                std::lock_guard<std::mutex> lk(box->mu);
                link = box->link_up;
                has = box->has_model;
                gen = box->link_generation;
                if (has) model = box->model;
            }
            if (!link || !has) {
                if (!groups.empty() || l1_host) ClearUi();
                manifest_sig.clear();
                have_theme = false;
                return;
            }

            bool hasGroups = false;
            for (const auto& p : model.providers) {
                if (!p.groups.empty()) { hasGroups = true; break; }
            }
            const x::ElementTheme theme = EffectiveTheme();
            const std::string sig = ManifestSig(model, theme);
            if (!hasGroups) {
                if (!groups.empty() || l1_host) ClearUi();
                manifest_sig = sig;
                current_theme = theme;
                have_theme = true;
                return;
            }
            const bool attached = !groups.empty() && RowsAttached();
            if (groups.empty() || !attached || sig != manifest_sig || !have_theme || theme != current_theme) {
                // A bad/snapshot group that fails the row build leaves native
                // rows restored; throttle identical failures to one per 1.5 s
                // instead of re-running the build on every 120 ms tick.
                if (groups.empty() && !failed_sig.empty() && sig == failed_sig &&
                    now >= failed_at_ms && now - failed_at_ms < 1500) {
                    return;
                }
                RebuildRows(model, theme, now, gen, sig);
                UpdateActivityIndicator(now);
                return;
            }
            ApplyModelToGroups(model, groups, now, gen);
            TickStates(groups, now);
            UpdateAllVisuals(groups, theme);
            for (const auto& gu : groups) {
                if (!gu) continue;
                for (const auto& it : gu->items) {
                    if (!it || !it->visual) continue;
                    try { it->visual->on_tick(); } catch (...) {}
                }
            }
            UpdateActivityIndicator(now);
        } catch (const winrt::hresult_error& e) {
            Log("v4_tick_hresult " + HrText(e));
        } catch (...) {
            Log("v4_tick_exception");
        }
    }
};

// ---------------------------------------------------------------------------
// V4HookRenderer public surface
// ---------------------------------------------------------------------------

V4HookRenderer::V4HookRenderer(std::wstring bridge_config_path, LogFn log, FindNamedFn find_named,
                               FindNativeSliderFn find_native_slider, LegacyVisualFn legacy_visual_active)
    : impl_(std::make_unique<Impl>(std::move(bridge_config_path), std::move(log), std::move(find_named),
                                   std::move(find_native_slider), std::move(legacy_visual_active))) {}

V4HookRenderer::~V4HookRenderer() {
    if (impl_) {
        try { impl_->ClearUi(); } catch (...) {}
        try { impl_->Stop(); } catch (...) {}
    }
}

void V4HookRenderer::Start() {
    if (!impl_ || impl_->started) return;
    impl_->box = std::make_shared<wcbv4::V4PollMailbox>();
    Impl* self = impl_.get();
    impl_->poller = std::make_unique<wcbv4::V4Poller>(impl_->bridge_path, impl_->box,
        [self](const std::string& msg) { self->Log(msg); });
    impl_->poller->Start();
    impl_->started = true;
    impl_->Log("v4_poller_started bridgeConfig=" + WideToUtf8(impl_->bridge_path));
}

void V4HookRenderer::Stop() {
    if (!impl_) return;
    if (impl_->poller) {
        impl_->poller->Stop();
        impl_->poller.reset();
    }
    impl_->started = false;
}

void V4HookRenderer::OnTick() {
    if (impl_) impl_->OnTick();
}

void V4HookRenderer::OnLegacyActiveOnUI() {
    if (impl_) impl_->OnLegacyActiveOnUI();
}

void V4HookRenderer::ClearOnUI() {
    if (impl_) impl_->ClearUi();
}

void V4HookRenderer::ShutdownOnUI() {
    if (!impl_) return;
    try { impl_->ClearUi(); } catch (...) {}
    try { Stop(); } catch (...) {}
}
