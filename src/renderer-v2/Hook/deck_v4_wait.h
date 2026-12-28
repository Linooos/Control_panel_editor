#pragma once
// deck_v4_wait.h - pure pending-animation helpers shared by the primitives
// layer and the renderer tick. Header-only, no WinRT, no allocation of XAML
// objects: the wait mark is a fixed-width TextBlock whose text cycles through
// one, two and three bullets every 300 ms.

#include <cstdint>
#include <string>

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

} // namespace wcbv4
