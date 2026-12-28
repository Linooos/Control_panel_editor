#pragma once

// Pure, WinRT-free palette selection for the legacy custom action tiles drawn
// over the Control Center quick-action GridView (hook_tap.cpp,
// BuildCustomTilesInPagerUI). The overlay is built once per config/shape
// generation, so its colours must follow the host's ActualTheme and the
// overlay must be rebuilt when the theme changes.
//
// Dark keeps the original hard-coded white-on-low-alpha-white palette
// byte-for-byte. Light previously reused that palette, which made the white
// glyphs nearly invisible on the light acrylic card (custom:lock /
// custom:screenshot looked disabled). The Light palette mirrors the native
// tile look: near-white translucent surface, subtle dark hairline borders and
// a dark 0xE4-alpha foreground (same alpha as the v4 Light fg token).

#include <cmath>
#include <cstdint>

namespace wcb::custom_tile {

struct Argb {
    std::uint8_t a;
    std::uint8_t r;
    std::uint8_t g;
    std::uint8_t b;
};

struct Palette {
    Argb fg;
    Argb bg_normal;
    Argb bg_hover;
    Argb bg_press;
    Argb border_top;
    Argb border_bottom;
};

inline constexpr Palette PaletteForTheme(bool light) {
    if (light) {
        return Palette{
            Argb{ 0xE4, 0x00, 0x00, 0x00 }, // fg: dark, 89% alpha
            Argb{ 0x8C, 0xFF, 0xFF, 0xFF }, // bg_normal: white 55%, lifts tile off card
            Argb{ 0xB3, 0xFF, 0xFF, 0xFF }, // bg_hover: white 70%
            Argb{ 0x59, 0xFF, 0xFF, 0xFF }, // bg_press: white 35%
            Argb{ 0x1A, 0x00, 0x00, 0x00 }, // border_top: dark hairline
            Argb{ 0x12, 0x00, 0x00, 0x00 }, // border_bottom
        };
    }
    return Palette{
        Argb{ 0xFF, 0xFF, 0xFF, 0xFF },
        Argb{ 0x10, 0xFF, 0xFF, 0xFF },
        Argb{ 0x19, 0xFF, 0xFF, 0xFF },
        Argb{ 0x0B, 0xFF, 0xFF, 0xFF },
        Argb{ 0x26, 0xFF, 0xFF, 0xFF },
        Argb{ 0x1D, 0xFF, 0xFF, 0xFF },
    };
}

// Source-over composite of a (possibly translucent) src over an opaque dst.
inline Argb CompositeOver(Argb src, Argb dst) {
    const std::uint32_t sa = src.a;
    const std::uint32_t ia = 255u - sa;
    const auto blend = [sa, ia](std::uint8_t s, std::uint8_t d) -> std::uint8_t {
        return static_cast<std::uint8_t>((s * sa + d * ia + 127u) / 255u);
    };
    return Argb{ 0xFF, blend(src.r, dst.r), blend(src.g, dst.g), blend(src.b, dst.b) };
}

inline double RelativeLuminance(Argb opaque) {
    const auto lin = [](std::uint8_t c) -> double {
        const double s = static_cast<double>(c) / 255.0;
        return (s <= 0.04045) ? (s / 12.92) : std::pow((s + 0.055) / 1.055, 2.4);
    };
    return 0.2126 * lin(opaque.r) + 0.7152 * lin(opaque.g) + 0.0722 * lin(opaque.b);
}

inline double ContrastRatio(Argb a, Argb b) {
    double la = RelativeLuminance(a);
    double lb = RelativeLuminance(b);
    if (la < lb) {
        const double t = la;
        la = lb;
        lb = t;
    }
    return (la + 0.05) / (lb + 0.05);
}

} // namespace wcb::custom_tile
