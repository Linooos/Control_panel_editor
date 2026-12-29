#pragma once
// deck_v4_wait.h - pure pending-activity helpers shared by the renderer tick
// and the native tests. Header-only, no WinRT, no allocation of XAML objects.
//
// v4 no longer draws a waiting marker inside any control. The host renderer
// owns one fixed-size global activity badge and only updates its Text through
// this 300 ms one/two/three-bullet phase helper. Per-item pending state stays
// fully concurrent: the helpers below aggregate how many visible interactive
// items are currently busy or waiting for display, so the single badge is
// shown while at least one item is active and hidden only after the last one
// clears.

#include <cstdint>
#include <string>
#include <vector>

namespace wcbv4 {

inline constexpr std::uint64_t kWaitPhaseMsV4 = 300;

inline unsigned WaitPhaseForTickV4(std::uint64_t tick_ms) {
    return static_cast<unsigned>((tick_ms / kWaitPhaseMsV4) % 3ULL);
}

inline std::string WaitMarkTextForPhaseV4(unsigned phase) {
    static const char* const kMarks[3] = {
        "\xE2\x80\xA2",                         // U+2022 bullet
        "\xE2\x80\xA2\xE2\x80\xA2",             // two bullets
        "\xE2\x80\xA2\xE2\x80\xA2\xE2\x80\xA2", // three bullets
    };
    return kMarks[phase % 3U];
}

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
