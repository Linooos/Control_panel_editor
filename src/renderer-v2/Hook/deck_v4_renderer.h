#pragma once
// Isolated v4 Hook renderer: Hub polling transport (deck_v4_poll) + template
// layout in L1Grid + seven primitive visuals (deck_primitives_v4).
//
// Threading contract: Start/Stop/OnTick/OnLegacyActiveOnUI/ClearOnUI/
// ShutdownOnUI and the destructor must be called on the XAML UI thread.
// The poller worker thread never touches XAML. Legacy v2 rows/tiles take
// priority: when the legacy visual callback reports an active legacy layout,
// v4 rows are unmounted and all local pending/preview is discarded.

#include <functional>
#include <memory>
#include <string>

#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.Xaml.Controls.h>

class V4HookRenderer {
public:
    using LogFn = std::function<void(const std::string&)>;
    using FindNamedFn = std::function<winrt::Windows::UI::Xaml::DependencyObject(const std::wstring&)>;
    using FindNativeSliderFn = std::function<winrt::Windows::UI::Xaml::Controls::Slider(
        const winrt::Windows::UI::Xaml::DependencyObject&)>;
    using LegacyVisualFn = std::function<bool()>;

    V4HookRenderer(std::wstring bridge_config_path,
                   LogFn log,
                   FindNamedFn find_named,
                   FindNativeSliderFn find_native_slider,
                   LegacyVisualFn legacy_visual_active);
    ~V4HookRenderer();
    V4HookRenderer(const V4HookRenderer&) = delete;
    V4HookRenderer& operator=(const V4HookRenderer&) = delete;

    void Start();
    void Stop();

    // UI timer tick: drain HTTP results, apply latest snapshot, expire local
    // pending/previews, mount or update v4 rows, refresh primitive visuals.
    void OnTick();

    // Called by the legacy v2 renderer before it mutates L1Grid / tile overlay.
    // Unmounts v4 rows (restoring the native RowDefinitions transaction) and
    // clears v4 state so legacy owns the layout. Poller keeps running.
    void OnLegacyActiveOnUI();

    // Remove v4 rows and clear local state without stopping the poller.
    void ClearOnUI();

    // Remove v4 rows, clear local state, and stop/join the poller thread.
    void ShutdownOnUI();

private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};
