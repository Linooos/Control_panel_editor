#pragma once
#include <string>
#include <vector>

struct CustomActionConfig {
    std::wstring id;
    std::wstring title;
    std::wstring glyph;
    std::wstring iconDarkPath;
    std::wstring iconLightPath;
    std::wstring actionType;
    std::wstring target;
    std::wstring placement;
    bool closeBeforeExecute = false;
    bool runAsAdmin = false;
    bool enabled = true;
};

struct HookConfig {
    bool enabled = true;
    bool hidePager = false;
    bool rememberScrollPosition = false;
    // Operator-local visibility (App config); absent fields default visible.
    bool v2ProviderRowsEnabled = true;
    bool v2ProviderTilesEnabled = true;
    int maxVisibleRows = 3;
    std::wstring brightnessMode = L"off";
    std::vector<std::wstring> hiddenTileIds;
    std::vector<std::wstring> tileOrder;
    std::vector<CustomActionConfig> customActions;
};

HookConfig LoadHookConfig(const std::wstring& jsonPath);
// Strict-enough whole-document parse for reload: on false the caller keeps its
// previous valid HookConfig instead of silently reverting to defaults.
bool TryLoadHookConfig(const std::wstring& jsonPath, HookConfig& out);
std::string EscapeJsonUtf8(const std::wstring& w);
std::wstring Utf8ToWide(const std::string& s);
std::string WideToUtf8(const std::wstring& w);
