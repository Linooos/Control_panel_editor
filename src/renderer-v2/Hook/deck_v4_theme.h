#pragma once
// deck_v4_theme.h - pure C++ theme tokens for the v4 Hook primitives.
//
// The palette lives in a WinRT-free header so both the native WinUI layer
// (deck_primitives_v4.cpp) and the pure-logic test binary use one single
// source of truth for Light/Dark colors. Light tokens mirror the measured v2
// tile palette; Dark tokens are the conservative measured dark fallback.
//
// Contrast helpers implement WCAG 2.x relative luminance and alpha compositing
// so unit tests can verify that every text/background pair keeps readable
// contrast in both themes without starting XAML.

#include <algorithm>
#include <cmath>
#include <cstdint>

namespace wcbv4 {

struct ThemeColorV4 {
    std::uint8_t a = 0xFF;
    std::uint8_t r = 0x00;
    std::uint8_t g = 0x00;
    std::uint8_t b = 0x00;
};

struct ButtonPaletteV4 {
    ThemeColorV4 bg_normal;
    ThemeColorV4 border_normal;
    ThemeColorV4 fg_normal;
    ThemeColorV4 bg_checked;
    ThemeColorV4 border_checked;
    ThemeColorV4 fg_checked;
};

struct ThemePaletteV4 {
    bool light = true;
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

constexpr ThemePaletteV4 LightPaletteV4() {
    ThemePaletteV4 t{};
    t.light = true;
    // Measured v2 Light tokens: ARGB 179 white / ARGB 228 black.
    t.bg_normal = { 0xB3, 0xFF, 0xFF, 0xFF };
    t.bg_checked = { 0x26, 0x00, 0x00, 0x00 };
    t.border_normal = { 0x18, 0x00, 0x00, 0x00 };
    t.border_checked = { 0x33, 0x00, 0x00, 0x00 };
    t.fg = { 0xE4, 0x00, 0x00, 0x00 };
    t.fg_secondary = { 0x99, 0x00, 0x00, 0x00 };
    t.accent = { 0xFF, 0x00, 0x5F, 0xB8 };
    t.success = { 0xFF, 0x0F, 0x7B, 0x0F };
    t.warning = { 0xFF, 0x9D, 0x5D, 0x00 };
    t.danger = { 0xFF, 0xC4, 0x2B, 0x1C };
    t.accent_button = {
        { 0xFF, 0x00, 0x67, 0xC0 }, { 0xFF, 0x00, 0x5F, 0xB8 },
        { 0xFF, 0xFF, 0xFF, 0xFF }, { 0xFF, 0x00, 0x5B, 0xA8 },
        { 0xFF, 0x00, 0x3E, 0x75 }, { 0xFF, 0xFF, 0xFF, 0xFF },
    };
    t.danger_button = {
        { 0xFF, 0xC4, 0x2B, 0x1C }, { 0xFF, 0x9E, 0x20, 0x14 },
        { 0xFF, 0xFF, 0xFF, 0xFF }, { 0xFF, 0xA5, 0x23, 0x16 },
        { 0xFF, 0x7A, 0x17, 0x0E }, { 0xFF, 0xFF, 0xFF, 0xFF },
    };
    return t;
}

constexpr ThemePaletteV4 DarkPaletteV4() {
    ThemePaletteV4 t{};
    t.light = false;
    // Conservative Dark fallback matching the measured v2 tile tokens.
    t.bg_normal = { 0x14, 0xFF, 0xFF, 0xFF };
    t.bg_checked = { 0x3A, 0x4C, 0xC2, 0xFF };
    t.border_normal = { 0x2A, 0xFF, 0xFF, 0xFF };
    t.border_checked = { 0x99, 0x60, 0xCD, 0xFF };
    t.fg = { 0xFF, 0xFF, 0xFF, 0xFF };
    t.fg_secondary = { 0xB3, 0xFF, 0xFF, 0xFF };
    t.accent = { 0xFF, 0x60, 0xCD, 0xFF };
    t.success = { 0xFF, 0x6C, 0xCB, 0x5F };
    t.warning = { 0xFF, 0xFC, 0xE1, 0x00 };
    t.danger = { 0xFF, 0xFF, 0x99, 0xA4 };
    t.accent_button = {
        { 0xFF, 0x4C, 0xC2, 0xFF }, { 0xFF, 0x60, 0xCD, 0xFF },
        { 0xFF, 0x00, 0x00, 0x00 }, { 0xFF, 0x3B, 0xA7, 0xE0 },
        { 0xFF, 0x60, 0xCD, 0xFF }, { 0xFF, 0x00, 0x00, 0x00 },
    };
    t.danger_button = {
        { 0xFF, 0xC4, 0x2B, 0x1C }, { 0xFF, 0xFF, 0x99, 0xA4 },
        { 0xFF, 0xFF, 0xFF, 0xFF }, { 0xFF, 0xA5, 0x23, 0x16 },
        { 0xFF, 0xFF, 0x99, 0xA4 }, { 0xFF, 0xFF, 0xFF, 0xFF },
    };
    return t;
}

// Backdrop used only for contrast calculations: the Control Center card is
// near-white in Light and near-#202020 in Dark. Real Mica backdrops vary, so
// tests treat these as representative opaque surfaces.
constexpr ThemeColorV4 LightCardBackdropV4() { return { 0xFF, 0xFF, 0xFF, 0xFF }; }
constexpr ThemeColorV4 DarkCardBackdropV4() { return { 0xFF, 0x20, 0x20, 0x20 }; }

inline double SrgbLinearChannel(std::uint8_t v) {
    const double s = static_cast<double>(v) / 255.0;
    return (s <= 0.04045) ? (s / 12.92) : std::pow((s + 0.055) / 1.055, 2.4);
}

inline double RelativeLuminanceV4(ThemeColorV4 c) {
    return 0.2126 * SrgbLinearChannel(c.r) + 0.7152 * SrgbLinearChannel(c.g) +
           0.0722 * SrgbLinearChannel(c.b);
}

inline double ContrastRatioV4(ThemeColorV4 a, ThemeColorV4 b) {
    const double la = RelativeLuminanceV4(a);
    const double lb = RelativeLuminanceV4(b);
    const double hi = (std::max)(la, lb);
    const double lo = (std::min)(la, lb);
    return (hi + 0.05) / (lo + 0.05);
}

// Composite src (with alpha) over an opaque dst. Result is opaque.
inline ThemeColorV4 CompositeOverV4(ThemeColorV4 src, ThemeColorV4 dst) {
    const double sa = static_cast<double>(src.a) / 255.0;
    auto mix = [sa](std::uint8_t s, std::uint8_t d) -> std::uint8_t {
        const double v = sa * static_cast<double>(s) + (1.0 - sa) * static_cast<double>(d);
        const double clamped = (std::min)(255.0, (std::max)(0.0, v));
        return static_cast<std::uint8_t>(std::lround(clamped));
    };
    return ThemeColorV4{ 0xFF, mix(src.r, dst.r), mix(src.g, dst.g), mix(src.b, dst.b) };
}

// Effective opaque background of a token painted over a card backdrop.
inline ThemeColorV4 EffectiveBackgroundV4(ThemeColorV4 bg, ThemeColorV4 backdrop) {
    return CompositeOverV4(bg, backdrop);
}

// Contrast of a (possibly translucent) foreground against an opaque effective
// background. The foreground is composited over the background first.
inline double TextContrastV4(ThemeColorV4 fg, ThemeColorV4 effectiveBg) {
    const ThemeColorV4 opaqueFg = CompositeOverV4(fg, effectiveBg);
    return ContrastRatioV4(opaqueFg, effectiveBg);
}

} // namespace wcbv4
