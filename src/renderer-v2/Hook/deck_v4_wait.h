#pragma once
// deck_v4_wait.h - pure pending-activity helpers shared by the renderer tick
// and the native tests. Header-only, no WinRT, no allocation of XAML objects.
//
// v4 no longer draws a waiting marker inside any control. The host renderer
// owns one quiet footer indicator next to the Task Manager button and shows a
// fixed black three-dot mark ("...") while any item is busy or waiting for
// acknowledgement. There is no per-control wait mark and no 1/2/3 phase
// animation. Per-item pending state stays fully concurrent: the helpers below
// aggregate how many visible interactive items are currently busy or waiting
// for display, so the single footer indicator is shown while at least one item
// is active and hidden only after the last one clears.

#include <cstdint>
#include <string>
#include <vector>

namespace wcbv4 {

// Fixed three-bullet activity mark (U+2022 U+2022 U+2022). It never changes
// phase while an operation is pending and is rendered as plain foreground text
// without a circle, border, or badge background.
inline constexpr const char* kActivityDotsV4 = "\xE2\x80\xA2\xE2\x80\xA2\xE2\x80\xA2";

inline std::string ActivityDotsTextV4() { return std::string(kActivityDotsV4); }

struct ActivityItemV4 {
    bool online = false;
    bool visible = false;
    bool enabled = false;
    bool busy = false;
    bool pending_for_display = false;
};

// One displayed, interactive item contributes to the global indicator when it
// is busy or has a main/split-more pending operation. Hidden, disabled or
// offline items never contribute.
inline bool ItemContributesActivityV4(const ActivityItemV4& item) {
    return item.online && item.visible && item.enabled &&
           (item.busy || item.pending_for_display);
}

inline unsigned CountActivityItemsV4(const std::vector<ActivityItemV4>& items) {
    unsigned count = 0;
    for (const auto& item : items) {
        if (ItemContributesActivityV4(item)) ++count;
    }
    return count;
}

// Multiple pending items still show exactly one host indicator.
inline bool ActivityIndicatorVisibleV4(unsigned active_items) { return active_items > 0; }

} // namespace wcbv4
