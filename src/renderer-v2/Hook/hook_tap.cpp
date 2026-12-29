#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <commctrl.h>
#include <physicalmonitorenumerationapi.h>
#include <highlevelmonitorconfigurationapi.h>
#include <lowlevelmonitorconfigurationapi.h>
#include <unknwn.h>
#include <ocidl.h>
#include <xamlOM.h>
#include <shellapi.h>
#include <shlobj.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <deque>
#include <fstream>
#include <limits>
#include <memory>
#include <mutex>
#include <optional>
#include <sstream>
#include <string>
#include <thread>
#include <unordered_map>
#include <unordered_set>
#include <vector>

#include <winrt/base.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Devices.Input.h>
#include <winrt/Windows.UI.h>
#include <winrt/Windows.UI.Core.h>
#include <winrt/Windows.UI.Input.h>
#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.Xaml.Automation.h>
#include <winrt/Windows.UI.Xaml.Controls.h>
#include <winrt/Windows.UI.Xaml.Controls.Primitives.h>
#include <winrt/Windows.UI.Xaml.Input.h>
#include <winrt/Windows.UI.Xaml.Markup.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include <winrt/Windows.UI.Xaml.Media.Imaging.h>

#include "config.h"
#include "deck_catalog_v2.h"
#include "deck_snapshot_v2.h"
#include "deck_layout_v2.h"
#include "deck_bridge_v2.h"
#include "deck_outbox_v2.h"
#include "deck_v4_renderer.h"
#include "deck_custom_tile_theme.h"

#pragma comment(lib, "windowsapp.lib")
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "oleaut32.lib")
#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "comctl32.lib")
#pragma comment(lib, "dxva2.lib")

static const CLSID CLSID_WinControlBarHook = {
    0xc4b1a920, 0x6e54, 0x4b3d, { 0x9a, 0x1f, 0x80, 0x24, 0x11, 0x26, 0x00, 0x01 }
};

namespace wux  = winrt::Windows::UI::Xaml;
namespace wuxc = winrt::Windows::UI::Xaml::Controls;
namespace wuxp = winrt::Windows::UI::Xaml::Controls::Primitives;
namespace wuxa = winrt::Windows::UI::Xaml::Automation;
namespace wuxm = winrt::Windows::UI::Xaml::Media;
namespace wuc  = winrt::Windows::UI::Core;
namespace wf   = winrt::Windows::Foundation;
namespace wfc  = winrt::Windows::Foundation::Collections;

static std::mutex g_logMutex;
static std::wstring g_dataDir;
static std::atomic<long> g_refCount{ 0 };
static std::atomic<bool> g_clampEnabled{ true };
static std::atomic<bool> g_rememberScrollPos{ false };
static std::atomic<bool> g_v2ProviderRowsEnabled{ true };
static std::atomic<bool> g_v2ProviderTilesEnabled{ true };
static std::mutex g_ccHiddenMutex;
static void (*g_onCcHidden)(void*) = nullptr;
static void* g_onCcHiddenCtx = nullptr;
static HWND g_subclassedCcHwnd = nullptr;
static constexpr UINT_PTR kCcSubclassId = 0x57434231;

static std::wstring GetDefaultDataDir() {
    PWSTR path = nullptr;
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &path)) && path) {
        std::wstring dir = std::wstring(path) + L"\\WinControlBar";
        CoTaskMemFree(path);
        CreateDirectoryW(dir.c_str(), nullptr);
        return dir;
    }
    return L"C:\\Temp\\WinControlBar";
}

static void LogLine(const std::string& msg) {
    std::lock_guard<std::mutex> lock(g_logMutex);
    if (g_dataDir.empty()) return;
    std::wstring path = g_dataDir + L"\\hook.log";
    std::ofstream ofs(path, std::ios::app | std::ios::binary);
    if (!ofs) return;
    SYSTEMTIME st{};
    GetLocalTime(&st);
    char prefix[64];
    sprintf_s(prefix, "[%02d:%02d:%02d.%03d] ", st.wHour, st.wMinute, st.wSecond, st.wMilliseconds);
    ofs << prefix << msg << "\r\n";
    ofs.flush();
}

static void LogLineW(const std::wstring& msg) { LogLine(WideToUtf8(msg)); }

// ---------------------------------------------------------------------------
// Renderer v2 process-wide immutable catalog (read once per process).
// Only the explicit development env WCB_V2_CATALOG_FILE can override the
// installed operator path; Providers have no way to change it.
// ---------------------------------------------------------------------------
struct V2CatalogState {
    std::once_flag once;
    bool loaded = false;
    bool ok = false;
    std::wstring path;
    CatalogSnapshot catalog;
    CatalogError error;
};

static V2CatalogState& GetV2CatalogState() {
    static V2CatalogState s;
    return s;
}

static std::wstring V2ResolveCatalogPath() {
    wchar_t buf[32768]{};
    DWORD n = GetEnvironmentVariableW(L"WCB_V2_CATALOG_FILE", buf, 32768);
    if (n > 0 && n < 32768) return std::wstring(buf, n);
    n = GetEnvironmentVariableW(L"ProgramFiles", buf, 32768);
    std::wstring base = (n > 0 && n < 32768) ? std::wstring(buf, n) : std::wstring(L"C:\\Program Files");
    return base + L"\\WinControlBar\\renderer\\catalog.json";
}

static const V2CatalogState& LoadV2CatalogOnce() {
    V2CatalogState& s = GetV2CatalogState();
    std::call_once(s.once, [&s]() {
        s.loaded = true;
        s.path = V2ResolveCatalogPath();
        s.ok = LoadCatalogFile(s.path, s.catalog, &s.error);
        if (s.ok) {
            LogLine("v2_catalog_loaded schemaVersion=" + std::to_string(s.catalog.schemaVersion) +
                    " catalogVersion=" + s.catalog.catalogVersion +
                    " catalogHash=" + s.catalog.hash +
                    " file=" + WideToUtf8(s.path));
        } else {
            std::ostringstream oss;
            oss << "v2_catalog_rejected code=" << s.error.code
                << " path=" << s.error.path
                << " line=" << s.error.line
                << " column=" << s.error.column
                << " detail=" << s.error.detail
                << " rawSha256=" << s.error.rawSha256
                << " file=" << WideToUtf8(s.path);
            LogLine(oss.str());
        }
    });
    return s;
}

static std::wstring V2ResolveBridgePath() {
    wchar_t buf[32768]{};
    DWORD n = GetEnvironmentVariableW(L"WCB_V2_BRIDGE_FILE", buf, 32768);
    if (n > 0 && n < 32768) return std::wstring(buf, n);
    std::wstring base;
    PWSTR p = nullptr;
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &p)) && p) {
        base = p;
        CoTaskMemFree(p);
    }
    if (base.empty()) {
        n = GetEnvironmentVariableW(L"LOCALAPPDATA", buf, 32768);
        if (n > 0 && n < 32768) base.assign(buf, n);
    }
    if (base.empty()) return L"";
    // Same default state directory as src/deckhub2/__main__.py: WinControlBarDeck\v2.
    return base + L"\\WinControlBarDeck\\v2\\bridge.json";
}

static std::atomic<int> g_overlayPercent{ 100 };
static std::atomic<bool> g_overlayThreadRunning{ false };
static std::atomic<bool> g_overlayStop{ false };
static HWND g_overlayHwnd = nullptr;

static LRESULT CALLBACK DimOverlayWndProc(HWND hWnd, UINT msg, WPARAM wp, LPARAM lp) {
    if (msg == WM_PAINT) {
        PAINTSTRUCT ps{};
        HDC hdc = BeginPaint(hWnd, &ps);
        HBRUSH br = CreateSolidBrush(RGB(0, 0, 0));
        FillRect(hdc, &ps.rcPaint, br);
        DeleteObject(br);
        EndPaint(hWnd, &ps);
        return 0;
    }
    if (msg == WM_APP + 1) {
        int pct = g_overlayPercent.load();
        if (pct >= 100) {
            ShowWindow(hWnd, SW_HIDE);
        } else {
            int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int y = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int h = GetSystemMetrics(SM_CYVIRTUALSCREEN);

            BYTE alpha = (BYTE)std::clamp((int)std::lround((100 - pct) * 2.2), 0, 220);
            SetLayeredWindowAttributes(hWnd, 0, alpha, LWA_ALPHA);
            SetWindowPos(hWnd, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
        return 0;
    }
    if (msg == WM_DESTROY) {
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hWnd, msg, wp, lp);
}

static void SetSoftwareOverlayBrightness(int pct) {
    pct = std::clamp(pct, 10, 100);
    g_overlayPercent.store(pct);
    if (!g_overlayThreadRunning.exchange(true)) {
        g_overlayStop.store(false);
        std::thread([]() {
            WNDCLASSW wc{};
            wc.lpfnWndProc = DimOverlayWndProc;
            wc.hInstance = GetModuleHandleW(nullptr);
            wc.lpszClassName = L"WinControlBarDimOverlay";
            RegisterClassW(&wc);

            HWND hwnd = CreateWindowExW(
                WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                wc.lpszClassName, L"", WS_POPUP,
                0, 0, 100, 100, nullptr, nullptr, wc.hInstance, nullptr);
            g_overlayHwnd = hwnd;
            if (hwnd) PostMessageW(hwnd, WM_APP + 1, 0, 0);

            MSG msg{};
            while (!g_overlayStop.load() && GetMessageW(&msg, nullptr, 0, 0)) {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
            if (hwnd && IsWindow(hwnd)) DestroyWindow(hwnd);
            g_overlayHwnd = nullptr;
            g_overlayThreadRunning.store(false);
        }).detach();
    } else if (g_overlayHwnd && IsWindow(g_overlayHwnd)) {
        PostMessageW(g_overlayHwnd, WM_APP + 1, 0, 0);
    }
}

static void HideSoftwareOverlay() {
    g_overlayPercent.store(100);
    if (g_overlayHwnd && IsWindow(g_overlayHwnd)) {
        PostMessageW(g_overlayHwnd, WM_APP + 1, 0, 0);
    }
}

static void SetGammaBrightness(int pct) {
    pct = std::clamp(pct, 20, 100);
    double scale = pct / 100.0;
    HDC hdc = GetDC(nullptr);
    if (!hdc) return;
    WORD ramp[3][256]{};
    for (int i = 0; i < 256; ++i) {
        double v = (i * 256.0) * scale;
        WORD wv = (WORD)std::clamp((int)std::lround(v), 0, 65535);
        ramp[0][i] = ramp[1][i] = ramp[2][i] = wv;
    }
    BOOL ok = SetDeviceGammaRamp(hdc, ramp);
    ReleaseDC(nullptr, hdc);
    if (!ok) LogLine("Brightness [gamma]: SetDeviceGammaRamp returned FALSE on this display");
}

static void SetDdcBrightness(int pct, bool rawVcp) {
    pct = std::clamp(pct, 0, 100);
    HMONITOR hMon = MonitorFromWindow(GetDesktopWindow(), MONITOR_DEFAULTTOPRIMARY);
    DWORD count = 0;
    if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, &count) || count == 0) {
        LogLine("Brightness [DDC]: no physical monitors");
        return;
    }
    std::vector<PHYSICAL_MONITOR> mons(count);
    if (!GetPhysicalMonitorsFromHMONITOR(hMon, count, mons.data())) return;

    for (DWORD i = 0; i < count; ++i) {
        if (rawVcp) {
            MC_VCP_CODE_TYPE vct{};
            DWORD cur = 0, mx = 100;
            if (GetVCPFeatureAndVCPFeatureReply(mons[i].hPhysicalMonitor, 0x10, &vct, &cur, &mx) && mx > 0) {
                DWORD target = (DWORD)std::lround(mx * (pct / 100.0));
                SetVCPFeature(mons[i].hPhysicalMonitor, 0x10, target);
            } else {
                SetVCPFeature(mons[i].hPhysicalMonitor, 0x10, (DWORD)pct);
            }
        } else {
            DWORD mn = 0, cur = 0, mx = 100;
            if (GetMonitorBrightness(mons[i].hPhysicalMonitor, &mn, &cur, &mx) && mx > mn) {
                DWORD target = mn + (DWORD)std::lround((mx - mn) * (pct / 100.0));
                SetMonitorBrightness(mons[i].hPhysicalMonitor, target);
            }
        }
    }
    DestroyPhysicalMonitors(count, mons.data());
}

static int ReadInitialBrightness(const std::wstring& mode) {
    if (mode == L"overlay") return g_overlayPercent.load();
    if (mode == L"gamma") return 100;
    HMONITOR hMon = MonitorFromWindow(GetDesktopWindow(), MONITOR_DEFAULTTOPRIMARY);
    DWORD count = 0;
    if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, &count) || count == 0) return 100;
    std::vector<PHYSICAL_MONITOR> mons(count);
    int pct = 100;
    if (GetPhysicalMonitorsFromHMONITOR(hMon, count, mons.data())) {
        if (mode == L"ddc_hl") {
            DWORD mn = 0, cur = 0, mx = 0;
            if (GetMonitorBrightness(mons[0].hPhysicalMonitor, &mn, &cur, &mx) && mx > mn) {
                pct = (int)std::lround((double)(cur - mn) * 100.0 / (mx - mn));
            }
        } else if (mode == L"ddc_vcp") {
            MC_VCP_CODE_TYPE vct{};
            DWORD cur = 0, mx = 0;
            if (GetVCPFeatureAndVCPFeatureReply(mons[0].hPhysicalMonitor, 0x10, &vct, &cur, &mx) && mx > 0) {
                pct = (int)std::lround((double)cur * 100.0 / mx);
            }
        }
        DestroyPhysicalMonitors(count, mons.data());
    }
    return std::clamp(pct, 0, 100);
}

static void ApplyBrightnessAsync(const std::wstring& mode, int pct) {
    if (mode == L"overlay") {
        SetSoftwareOverlayBrightness(pct);
        return;
    }
    static std::atomic<int> s_pending{ -1 };
    static std::atomic<bool> s_busy{ false };
    static std::mutex s_modeMtx;
    static std::wstring s_mode;
    {
        std::lock_guard<std::mutex> lk(s_modeMtx);
        s_mode = mode;
    }
    s_pending.store(pct);
    if (s_busy.exchange(true)) return;

    std::thread([]() {
        while (true) {
            int val = s_pending.exchange(-1);
            if (val < 0) break;
            std::wstring m;
            {
                std::lock_guard<std::mutex> lk(s_modeMtx);
                m = s_mode;
            }
            if (m == L"ddc_hl") SetDdcBrightness(val, false);
            else if (m == L"ddc_vcp") SetDdcBrightness(val, true);
            else if (m == L"gamma") SetGammaBrightness(val);
            Sleep(45);
        }
        s_busy.store(false);
    }).detach();
}

static LRESULT CALLBACK ControlCenterSubclassProc(
    HWND hWnd, UINT uMsg, WPARAM wParam, LPARAM lParam,
    UINT_PTR, DWORD_PTR)
{
    if (uMsg == WM_WINDOWPOSCHANGING && g_clampEnabled.load()) {
        auto* wp = reinterpret_cast<WINDOWPOS*>(lParam);
        if (wp) {
            HMONITOR mon = MonitorFromWindow(hWnd, MONITOR_DEFAULTTONEAREST);
            MONITORINFO mi{};
            mi.cbSize = sizeof(mi);
            if (GetMonitorInfoW(mon, &mi)) {
                int topInset = mi.rcWork.top - mi.rcMonitor.top;
                int monH = mi.rcMonitor.bottom - mi.rcMonitor.top;
                RECT rcCur{};
                GetWindowRect(hWnd, &rcCur);
                int curX = (wp->flags & SWP_NOMOVE) ? rcCur.left : wp->x;
                int curY = (wp->flags & SWP_NOMOVE) ? rcCur.top : wp->y;
                int curH = (wp->flags & SWP_NOSIZE) ? (rcCur.bottom - rcCur.top) : wp->cy;

                if (!(wp->flags & SWP_NOSIZE) && monH > 0 && wp->cy > monH) {
                    wp->cy = monH;
                    curH = wp->cy;
                }

                int targetY = curY;
                if (topInset > 0) {

                    if (curY >= mi.rcWork.top && curY - topInset >= mi.rcMonitor.top) {
                        targetY = curY - topInset;
                    }
                }
                if (targetY < mi.rcMonitor.top) targetY = mi.rcMonitor.top;
                if (curH > 0 && targetY + curH > mi.rcMonitor.bottom) {
                    targetY = (std::max)((int)mi.rcMonitor.top, (int)mi.rcMonitor.bottom - curH);
                }

                if (targetY != curY) {
                    wp->flags &= ~SWP_NOMOVE;
                    wp->x = curX;
                    wp->y = targetY;
                }
            }
        }
    } else if ((uMsg == WM_SHOWWINDOW && wParam == FALSE) ||
               (uMsg == WM_ACTIVATE && LOWORD(wParam) == WA_INACTIVE)) {
        if (g_clampEnabled.load() && !g_rememberScrollPos.load()) {
            void (*cb)(void*) = nullptr;
            void* ctx = nullptr;
            {
                std::lock_guard<std::mutex> lock(g_ccHiddenMutex);
                cb = g_onCcHidden;
                ctx = g_onCcHiddenCtx;
            }
            if (cb && ctx) cb(ctx);
        }
    } else if (uMsg == WM_NCDESTROY) {
        RemoveWindowSubclass(hWnd, ControlCenterSubclassProc, kCcSubclassId);
        if (g_subclassedCcHwnd == hWnd) g_subclassedCcHwnd = nullptr;
    }
    return DefSubclassProc(hWnd, uMsg, wParam, lParam);
}

static BOOL CALLBACK FindControlCenterHwndProc(HWND hWnd, LPARAM lParam) {
    DWORD pid = 0;
    GetWindowThreadProcessId(hWnd, &pid);
    if (pid != GetCurrentProcessId()) return TRUE;
    wchar_t cls[64]{};
    GetClassNameW(hWnd, cls, 64);
    if (wcscmp(cls, L"ControlCenterWindow") == 0) {
        *reinterpret_cast<HWND*>(lParam) = hWnd;
        return FALSE;
    }
    return TRUE;
}

static void EnsureControlCenterSubclassed() {
    if (g_subclassedCcHwnd && IsWindow(g_subclassedCcHwnd)) return;
    HWND found = nullptr;
    EnumWindows(FindControlCenterHwndProc, reinterpret_cast<LPARAM>(&found));
    if (found) {
        if (SetWindowSubclass(found, ControlCenterSubclassProc, kCcSubclassId, 0)) {
            g_subclassedCcHwnd = found;
            HMONITOR mon = MonitorFromWindow(found, MONITOR_DEFAULTTONEAREST);
            MONITORINFO mi{};
            mi.cbSize = sizeof(mi);
            if (GetMonitorInfoW(mon, &mi)) {
                RECT r{};
                GetWindowRect(found, &r);
                int topInset = mi.rcWork.top - mi.rcMonitor.top;
                int h = r.bottom - r.top;
                int newY = r.top;
                if (topInset > 0 && r.top >= mi.rcWork.top && r.top - topInset >= mi.rcMonitor.top) {
                    newY = r.top - topInset;
                }
                if (newY != r.top) {
                    SetWindowPos(found, nullptr, r.left, newY, r.right - r.left, h,
                                 SWP_NOZORDER | SWP_NOACTIVATE);
                }
                LogLine("Subclassed ControlCenterWindow (rcMonitor mode, topInset=" +
                        std::to_string(topInset) + ", y=" + std::to_string(r.top) + "->" + std::to_string(newY) + ")");
            }
        }
    }
}

static void DismissControlCenter() {
    INPUT inputs[2]{};
    inputs[0].type = INPUT_KEYBOARD;
    inputs[0].ki.wVk = VK_ESCAPE;
    inputs[1].type = INPUT_KEYBOARD;
    inputs[1].ki.wVk = VK_ESCAPE;
    inputs[1].ki.dwFlags = KEYEVENTF_KEYUP;
    SendInput(2, inputs, sizeof(INPUT));
}

static void ExecuteCustomAction(const CustomActionConfig& act) {
    std::wstring type = act.actionType;
    std::wstring target = act.target;
    std::wstring title = act.title;
    bool closeFirst = act.closeBeforeExecute;
    bool runAsAdmin = act.runAsAdmin;
    LogLineW(L"Executing action '" + title + L"' type=" + type + L" target=" + target +
             L" closeFirst=" + (closeFirst ? L"YES" : L"NO") +
             L" runAsAdmin=" + (runAsAdmin ? L"YES" : L"NO"));

    std::thread([type, target, closeFirst, runAsAdmin]() {
        if (closeFirst) {
            DismissControlCenter();
            Sleep(260);
        }
        const wchar_t* execVerb = runAsAdmin ? L"runas" : L"open";
        if (type == L"builtin") {
            if (target == L"screenshot") {
                if (!closeFirst) Sleep(80);
                ShellExecuteW(nullptr, L"open", L"ms-screenclip:", nullptr, nullptr, SW_SHOWNORMAL);
            } else if (target == L"lock") {
                Sleep(60);
                LockWorkStation();
            } else if (target == L"screenoff") {
                Sleep(closeFirst ? 200 : 450);
                PostMessageW(HWND_BROADCAST, WM_SYSCOMMAND, SC_MONITORPOWER, (LPARAM)2);
            } else if (target == L"taskmgr") {
                ShellExecuteW(nullptr, execVerb, L"taskmgr.exe", nullptr, nullptr, SW_SHOWNORMAL);
            } else if (target == L"settings_display") {
                ShellExecuteW(nullptr, L"open", L"ms-settings:display", nullptr, nullptr, SW_SHOWNORMAL);
            } else if (target == L"settings_sound") {
                ShellExecuteW(nullptr, L"open", L"ms-settings:sound", nullptr, nullptr, SW_SHOWNORMAL);
            }
        } else if (type == L"uri") {
            ShellExecuteW(nullptr, L"open", target.c_str(), nullptr, nullptr, SW_SHOWNORMAL);
        } else if (type == L"exe") {
            ShellExecuteW(nullptr, execVerb, target.c_str(), nullptr, nullptr, SW_SHOWNORMAL);
        } else if (type == L"command") {
            std::wstring params = L"/c " + target;
            ShellExecuteW(nullptr, execVerb, L"cmd.exe", params.c_str(), nullptr, SW_HIDE);
        }
    }).detach();
}

struct DiscoveredTile {
    std::wstring id;
    std::wstring title;
    int index = 0;
};

struct ItemMeta {
    std::wstring id;
    std::wstring title;
};

class WinControlBarHook : public IObjectWithSite, public IVisualTreeServiceCallback2 {
    std::atomic<ULONG> m_refs{ 1 };
    winrt::com_ptr<IUnknown> m_site;
    winrt::com_ptr<IXamlDiagnostics> m_diag;
    winrt::com_ptr<IVisualTreeService3> m_vts;
    wuc::CoreDispatcher m_dispatcher{ nullptr };

    std::mutex m_dataMutex;
    std::unordered_map<InstanceHandle, std::wstring> m_names;
    std::atomic<bool> m_advised{ false };
    std::atomic<bool> m_stop{ false };
    std::atomic<bool> m_applyPending{ false };
    std::atomic<bool> m_isApplying{ false };

    HookConfig m_config;
    FILETIME m_lastConfigWrite{};
    std::string m_lastDiscoveredJson;
    std::atomic<uint64_t> m_configGeneration{ 1 };
    uint64_t m_builtCustomUiGen = 0;
    int m_builtCustomUiTheme = -1;
    wux::FrameworkElement m_customTileThemeAnchor{ nullptr };
    winrt::event_token m_customTileThemeToken{};
    bool m_customTileThemeHooked = false;
    std::atomic<bool> m_initialCaptureDone{ false };
    std::atomic<bool> m_l2RefreshPending{ false };
    uint64_t m_myEpoch = 0;
    static inline std::atomic<uint64_t> s_activeHookEpoch{ 0 };

    wf::IInspectable m_origItemsSource{ nullptr };
    winrt::event_token m_origVecChangedToken{};
    bool m_hasOrigVecChangedToken = false;
    std::vector<wf::IInspectable> m_origItems;
    std::unordered_map<void*, ItemMeta> m_itemMetaMap;
    wfc::IObservableVector<wf::IInspectable> m_filteredSource{ nullptr };
    std::vector<void*> m_lastAppliedAbiList;

    bool m_savedGridViewHeight = false;
    double m_origGridViewHeight = std::numeric_limits<double>::quiet_NaN();

    wuxc::Grid m_origGvHost{ nullptr };
    wuxc::ScrollViewer m_outerScrollViewer{ nullptr };
    wuxc::Grid m_outerContentGrid{ nullptr };
    wuxc::GridView m_wrappedGv{ nullptr };
    wuxc::ControlTemplate m_origGvTemplate{ nullptr };
    int m_origGvRow = 0, m_origGvCol = 0, m_origGvRowSpan = 1, m_origGvColSpan = 1;
    wux::Thickness m_origGvMargin{};
    wux::HorizontalAlignment m_origGvHAlign = wux::HorizontalAlignment::Stretch;
    wux::VerticalAlignment m_origGvVAlign = wux::VerticalAlignment::Stretch;

    wuxc::Canvas m_customOverlayCanvas{ nullptr };
    wuxc::Grid m_customOverlayParent{ nullptr };
    wux::FrameworkElement m_footerHost{ nullptr };
    wuxc::Grid m_footerParent{ nullptr };

    wux::FrameworkElement m_brightnessRow{ nullptr };
    wuxc::Grid m_brightnessHost{ nullptr };
    bool m_addedBrightnessRowDef = false;
    int m_brightnessInsertedRow = -1;
    std::vector<std::pair<winrt::weak_ref<wux::FrameworkElement>, int>> m_shiftedL1Elements;
    std::vector<std::pair<winrt::weak_ref<wux::FrameworkElement>, int>> m_spannedL1Elements;

    winrt::weak_ref<wuxc::ScrollViewer> m_trackedScrollViewer;
    winrt::event_token m_viewChangedToken{};
    bool m_hasViewChangedToken = false;

    double m_baseContentX = 0.0;
    double m_baseContentY = 0.0;
    double m_strideX = 108.0;
    double m_strideY = 96.0;
    int m_cols = 3;
    int m_visibleNativeCount = 0;
    std::vector<wux::FrameworkElement> m_overlayTileElements;
    std::vector<int> m_overlayTileSlots;

    std::thread m_watchThread;

#if 0 // v1 Deck renderer (proto1 / DeckBridgeClient) retired in renderer-v2.
    struct DeckUiState {
        std::wstring key;
        DeckWidget def;
        enum class Interaction { Idle, PointerActive, Finishing, KeyboardDirty, AwaitingResponse };
        Interaction interaction = Interaction::Idle;
        bool alive = true;
        bool suppress = false;
        bool commitDirty = false;
        bool hasPending = false;
        bool lastSentValid = false;
        uint32_t pointerId = 0;
        int64_t pendingMilli = 0;
        int64_t lastSentMilli = 0;
        int64_t awaitCommitMilli = 0;
        ULONGLONG lastSendTick = 0;
        ULONGLONG lastInputTick = 0;
        ULONGLONG finishTick = 0;
        ULONGLONG awaitUntil = 0;
        wuxc::Grid row{ nullptr };
        wuxc::Slider slider{ nullptr };
        wuxc::TextBlock labelText{ nullptr };
        wuxc::TextBlock detailText{ nullptr };
        wuxc::FontIcon icon{ nullptr };
    };
#endif // retired v1 DeckUiState

    // ------------------------------------------------------------------
    // Renderer v2 state (proto2 bridge, immutable catalog, planned rows).
    // Only the UI DispatcherTimer touches XAML. The bridge I/O thread only
    // fills V2BridgeMailbox and writes log lines.
    // ------------------------------------------------------------------
    struct V2SliderUi {
        std::string provider, rowId, slot, hubInstanceId, unit;
        int64_t layoutRev = 0, leaseEpoch = 0;
        int64_t minMilli = 0, maxMilli = 0, stepMilli = 1, valueMilli = 0;
        bool stateEnabled = false;
        bool online = false;
        bool effective = false;
        enum class Interaction { Idle, PointerActive, Finishing, KeyboardDirty, AwaitingResponse };
        Interaction interaction = Interaction::Idle;
        bool alive = true;
        bool suppress = false;
        bool commitDirty = false;
        bool hasPending = false;
        bool lastSentValid = false;
        uint32_t pointerId = 0;
        int64_t pendingMilli = 0, lastSentMilli = 0, awaitCommitMilli = 0;
        int64_t localMilli = 0;
        bool localPreview = false;
        ULONGLONG lastSendTick = 0, lastInputTick = 0, finishTick = 0, awaitUntil = 0;
        wuxc::Slider slider{ nullptr };
        wuxc::TextBlock label{ nullptr };
        wuxc::TextBlock valueText{ nullptr };
    };
    struct V2ButtonUi {
        std::string provider, rowId, slot, hubInstanceId;
        int64_t layoutRev = 0, leaseEpoch = 0;
        bool alive = true;
        bool enabled = false;
        wuxc::Button button{ nullptr };
    };
    struct V2TextUi {
        std::string slot;
        wuxc::TextBlock block{ nullptr };
    };
    struct V2RowUi {
        std::string provider, rowId;
        bool online = false;
        wuxc::Grid root{ nullptr }; // fixed-height row frame in the native vertical host
        std::vector<std::shared_ptr<V2SliderUi>> sliders;
        std::vector<std::shared_ptr<V2ButtonUi>> buttons;
        std::vector<V2TextUi> texts;
    };
    struct V2TileUi {
        std::string provider, tileId, hubInstanceId;
        V2TileKind kind = V2TileKind::Action;
        int64_t layoutRev = 0, leaseEpoch = 0;
        int col = 0, row = 0;
        bool active = false;
        bool alive = true;
        wuxc::Grid root{ nullptr };
        wuxc::Border surface{ nullptr };
        wuxc::Button mainButton{ nullptr };
        wuxc::Button moreButton{ nullptr };
        wuxc::FontIcon glyph{ nullptr };
        wuxc::TextBlock title{ nullptr };
        wuxc::FontIcon moreGlyph{ nullptr };
    };
    struct V2TileVisual {
        wuxm::Brush normalBg{ nullptr };
        wuxm::Brush activeBg{ nullptr };
        wuxm::Brush normalBorder{ nullptr };
        wuxm::Brush activeBorder{ nullptr };
        wuxm::Brush normalFg{ nullptr };
        wuxm::Brush activeFg{ nullptr };
        wux::CornerRadius radius{};
    };
    struct V2HostProbe {
        wuxc::Panel host{ nullptr };
        double width = 0.0;
        std::wstring reason;
    };
    struct V2L1ShiftRecord {
        winrt::weak_ref<wux::FrameworkElement> element;
        int original = 0;
        int written = 0;
        V2L1ShiftRecord(wux::FrameworkElement const& fe, int orig, int writtenValue)
            : element(winrt::make_weak(fe)), original(orig), written(writtenValue) {}
    };

    std::shared_ptr<V2BridgeMailbox> m_v2Box;
    std::unique_ptr<V2BridgeClient> m_v2Client;
    wux::DispatcherTimer m_v2Timer{ nullptr };
    winrt::event_token m_v2TimerToken{};
    bool m_v2TimerHooked = false;
    bool m_v2TimerTicket = false;
    uint64_t m_v2UiGen = ~uint64_t(0);
    uint64_t m_v2LastFailedGen = ~uint64_t(0);
    bool m_v2AppliedValid = false;
    bool m_v2HaveSnap = false;
    V2Snapshot m_v2LastSnap;
    ULONGLONG m_v2LastReconcileTick = 0;
    std::string m_v2LastParseErrorSig;
    ULONGLONG m_v2LastParseErrorLog = 0;
    std::string m_v2LayoutDiagSig;
    V2BridgeState m_v2LastBridgeState = V2BridgeState::Stopped;
    std::string m_v2LastBridgeError;
    ULONGLONG m_v2LastBridgeLog = 0;
    uint32_t m_v2SeenAuthCount = 0;

    std::string m_v2ManifestSig;
    std::vector<std::shared_ptr<V2RowUi>> m_v2Rows;
    wuxc::Panel m_v2Host{ nullptr };
    // Runtime G0 fact: SlidersGroup's vertical ItemsStackPanel is an internal
    // GridView items panel and rejects foreign children (ShellHost XAML
    // parameter fault). When no ordinary vertical StackPanel exists, rows are
    // inserted as direct siblings in the native L1Grid at the SlidersGroup row
    // and existing rows/spans are shifted transactionally.
    wuxc::Grid m_v2L1Fallback{ nullptr };
    std::vector<wuxc::RowDefinition> m_v2L1InsertedDefs;
    std::vector<V2L1ShiftRecord> m_v2L1ShiftedRows;
    std::vector<V2L1ShiftRecord> m_v2L1SpannedRows;
    // A failed/conflicting restore must never be followed by a fresh mount on
    // a tree whose ownership is uncertain. Only a new ShellHost session clears it.
    bool m_v2L1Tainted = false;
    double m_v2HostWidth = 0.0;
    bool m_v2HostWarned = false;
    uint64_t m_v2HostWarnGen = ~uint64_t(0);
    std::wstring m_v2HostWarnReason;

    std::vector<std::shared_ptr<V2TileUi>> m_v2Tiles;
    wuxc::Canvas m_v2TileCanvas{ nullptr };
    wuxc::Grid m_v2TileParent{ nullptr };
    wuxc::GridView m_v2TileGv{ nullptr };
    winrt::weak_ref<wuxc::ScrollViewer> m_v2TrackedScrollViewer;
    winrt::event_token m_v2ViewChangedToken{};
    bool m_v2HasViewChangedToken = false;
    std::string m_v2TileManifestSig;
    std::string m_v2TileGeomSig;
    V2TileVisual m_v2TileVisual{};
    bool m_v2GridMetricsValid = false;

    // ------------------------------------------------------------------
    // Renderer v4 (isolated Hub poll -> typed model -> native primitives).
    // Legacy v2 visuals have priority; v4 uses its own L1Grid transaction.
    // ------------------------------------------------------------------
    std::unique_ptr<V4HookRenderer> m_v4Renderer;
    wux::DispatcherTimer m_v4Timer{ nullptr };
    winrt::event_token m_v4TimerToken{};
    bool m_v4TimerHooked = false;
    bool m_v4TimerTicket = false;

#if 0 // retired v1 Deck helpers (proto1, replaced by renderer-v2)
    static long long DeckMilli(double v) { return (long long)std::llround(v * 1000.0); }
    static double DeckValue(long long m) { return (double)m / 1000.0; }
    static int64_t DeckQuantize(const DeckWidget& def, double v) {
        int64_t mn = DeckMilli(def.min), mx = DeckMilli(def.max), stp = DeckMilli(def.step);
        if (stp <= 0) stp = 1;
        int64_t m = DeckMilli(v);
        if (m < mn) m = mn;
        if (m > mx) m = mx;
        int64_t n = (m - mn) / stp;
        if ((m - mn) - n * stp >= (stp + 1) / 2) ++n;
        int64_t q = mn + n * stp;
        if (q < mn) q = mn;
        if (q > mx) q = mx;
        return q;
    }
    static bool DeckEffective(const DeckWidget& def) { return def.online && def.enabled; }
    static bool DeckLayoutEqual(const std::vector<DeckWidget>& a, const std::vector<DeckWidget>& b) {
        if (a.size() != b.size()) return false;
        for (size_t i = 0; i < a.size(); ++i) {
            const auto& x = a[i]; const auto& y = b[i];
            if (x.key != y.key || x.type != y.type || x.label != y.label || x.glyph != y.glyph ||
                x.unit != y.unit || x.order != y.order || x.provider != y.provider || x.id != y.id ||
                x.layoutRev != y.layoutRev || x.leaseEpoch != y.leaseEpoch ||
                DeckMilli(x.min) != DeckMilli(y.min) || DeckMilli(x.max) != DeckMilli(y.max) ||
                DeckMilli(x.step) != DeckMilli(y.step)) return false;
        }
        return true;
    }
    struct DeckSuppressGuard {
        bool& flag;
        explicit DeckSuppressGuard(bool& f) : flag(f) { flag = true; }
        ~DeckSuppressGuard() { flag = false; }
    };
    static bool DeckParentIs(wux::FrameworkElement const& fe, wuxc::Grid const& grid) {
        if (!fe || !grid) return false;
        try {
            auto p = wuxm::VisualTreeHelper::GetParent(fe);
            auto pg = p ? p.try_as<wuxc::Grid>() : nullptr;
            return pg && pg == grid;
        } catch (...) { return false; }
    }

    void EnsureDeckStarted() {
        if (m_stop.load() || m_deckClient) return;
        try {
            LogLine("Deck bridge client starting");
            m_deckBox = std::make_shared<DeckMailbox>();
            m_deckClient = std::make_unique<DeckBridgeClient>(m_deckBox, s_activeHookEpoch, m_myEpoch);
            m_deckClient->Start();
            LogLine("Deck bridge client started");
        } catch (...) {
            LogLine("Deck bridge start exception");
        }
    }

    void OnDeckTick(wf::IInspectable const&, wf::IInspectable const&) {
        try {
            if (m_stop.load() || m_myEpoch != s_activeHookEpoch.load()) {
                ShutdownDeckOnUI();
                return;
            }
            if (!g_clampEnabled.load()) {
                if (m_deckHost || !m_deckUi.empty()) RemoveDeckHostOnUI();
                m_deckAppliedValid = false;
                return;
            }
            ConsumeDeckMailboxOnUI();
            PumpDeckInteractionsOnUI();
        } catch (const winrt::hresult_error& e) {
            static ULONGLONG lastLog = 0;
            ULONGLONG now = GetTickCount64();
            if (now - lastLog > 2000) {
                lastLog = now;
                LogLineW(L"OnDeckTick hresult: " + std::wstring(e.message()));
            }
        } catch (...) {
            static ULONGLONG lastLog2 = 0;
            ULONGLONG now = GetTickCount64();
            if (now - lastLog2 > 2000) {
                lastLog2 = now;
                LogLine("OnDeckTick exception");
            }
        }
    }

    void EnsureDeckTimerOnUI() {
        if (m_deckTimer || m_stop.load() || !m_dispatcher) return;
        try {
            m_deckTimer = wux::DispatcherTimer();
            m_deckTimer.Interval(std::chrono::milliseconds(33));
            m_deckTimerToken = m_deckTimer.Tick({ this, &WinControlBarHook::OnDeckTick });
            m_deckTimerHooked = true;
            AddRef();
            m_deckTimerTicket = true;
            m_deckTimer.Start();
            LogLine("Deck UI timer started");
        } catch (...) {
            if (m_deckTimerTicket) { m_deckTimerTicket = false; Release(); }
            m_deckTimer = nullptr;
            m_deckTimerHooked = false;
            LogLine("Deck UI timer start failed");
        }
    }

    void ShutdownDeckOnUI() {
        if (!m_deckTimer && !m_deckClient && !m_deckTimerTicket) return;
        RemoveDeckHostOnUI();
        if (m_deckTimer) {
            try { m_deckTimer.Stop(); } catch (...) {}
            if (m_deckTimerHooked) {
                try { m_deckTimer.Tick(m_deckTimerToken); } catch (...) {}
                m_deckTimerHooked = false;
            }
            m_deckTimer = nullptr;
        }
        if (m_v2Client) {
            try { m_v2Client->Stop(); } catch (...) {}
            m_v2Client.reset();
        }
        m_v2Box.reset();
        LogLine("Deck UI shut down");
        if (m_deckTimerTicket) {
            m_deckTimerTicket = false;
            Release(); // may destroy this; do not touch members afterwards.
            return;
        }
    }

    void CancelAllDeckInteractions() {
        for (auto& kv : m_deckUi) {
            auto& st = kv.second;
            if (!st) continue;
            st->alive = false;
            st->suppress = true;
            st->interaction = DeckUiState::Interaction::Idle;
            st->pointerId = 0;
            st->hasPending = false;
            st->commitDirty = false;
            st->lastSentValid = false;
            st->awaitUntil = 0;
        }
    }

    void RemoveDeckHostOnUI() {
        if (!m_deckUi.empty()) CancelAllDeckInteractions();
        try {
            if (m_deckHost) {
                m_deckHost.IsHitTestVisible(false);
                if (m_deckHostL1 && DeckParentIs(m_deckHost, m_deckHostL1)) {
                    uint32_t idx = 0;
                    if (m_deckHostL1.Children().IndexOf(m_deckHost, idx)) m_deckHostL1.Children().RemoveAt(idx);
                }
            }
            if (m_deckHostL1) {
                for (auto& pr : m_deckShiftedRows) {
                    if (auto fe = pr.first.get()) {
                        if (DeckParentIs(fe, m_deckHostL1)) wuxc::Grid::SetRow(fe, pr.second);
                    }
                }
                for (auto& pr : m_deckSpannedRows) {
                    if (auto fe = pr.first.get()) {
                        if (DeckParentIs(fe, m_deckHostL1)) wuxc::Grid::SetRowSpan(fe, pr.second);
                    }
                }
                if (m_deckRowDef) {
                    uint32_t idx = 0;
                    if (m_deckHostL1.RowDefinitions().IndexOf(m_deckRowDef, idx)) {
                        m_deckHostL1.RowDefinitions().RemoveAt(idx);
                    } else if (m_deckHostRow >= 0 && m_deckHostRow < (int)m_deckHostL1.RowDefinitions().Size()) {
                        m_deckHostL1.RowDefinitions().RemoveAt((uint32_t)m_deckHostRow);
                    }
                }
            }
        } catch (const winrt::hresult_error& e) {
            LogLineW(L"RemoveDeckHost hresult: " + std::wstring(e.message()));
        } catch (...) {}
        m_deckUi.clear();
        m_deckHost = nullptr;
        m_deckHostL1 = nullptr;
        m_deckHostRow = -1;
        m_deckRowDef = nullptr;
        m_deckShiftedRows.clear();
        m_deckSpannedRows.clear();
        m_deckLayoutDefs.clear();
        m_deckLayoutValid = false;
        m_deckAppliedValid = false;
    }

    bool DeckSendEvent(const std::shared_ptr<DeckUiState>& st, const wchar_t* type, int64_t milli) {
        if (!st || !m_deckClient || !m_deckBox || !m_deckBox->linkUp.load()) return false;
        DeckEvent ev;
        ev.provider = st->def.provider;
        ev.widget = st->def.id;
        ev.type = type;
        ev.valueMilli = milli;
        ev.layoutRev = st->def.layoutRev;
        ev.leaseEpoch = st->def.leaseEpoch;
        return m_deckClient->EnqueueEvent(ev);
    }

    void CancelDeckInteraction(const std::shared_ptr<DeckUiState>& st) {
        if (!st) return;
        st->interaction = DeckUiState::Interaction::Idle;
        st->pointerId = 0;
        st->hasPending = false;
        st->commitDirty = false;
        st->lastSentValid = false;
        st->awaitUntil = 0;
    }

    void FinalizeDeckInteraction(const std::shared_ptr<DeckUiState>& st, ULONGLONG now) {
        if (!st || !st->alive) return;
        bool dirty = st->commitDirty && DeckEffective(st->def);
        st->pointerId = 0;
        if (!dirty) {
            st->interaction = DeckUiState::Interaction::Idle;
            st->hasPending = false;
            st->lastSentValid = false;
            st->awaitUntil = 0;
            return;
        }
        int64_t finalM = DeckQuantize(st->def, st->slider.Value());
        st->interaction = DeckUiState::Interaction::AwaitingResponse;
        st->awaitCommitMilli = finalM;
        st->awaitUntil = now + 500;
        if (!st->lastSentValid || st->hasPending || st->lastSentMilli != finalM) {
            DeckSendEvent(st, L"change", finalM);
        }
        bool sent = DeckSendEvent(st, L"commit", finalM);
        st->hasPending = false;
        st->commitDirty = false;
        st->lastSentMilli = finalM;
        st->lastSentValid = true;
        st->lastSendTick = now;
        if (!sent) CancelDeckInteraction(st);
    }

    void OnDeckSliderValueChanged(const std::shared_ptr<DeckUiState>& st, double newValue) {
        if (!st || !st->alive || st->suppress) return;
        ULONGLONG now = GetTickCount64();
        if (st->interaction == DeckUiState::Interaction::Idle ||
            st->interaction == DeckUiState::Interaction::AwaitingResponse) {
            st->interaction = DeckUiState::Interaction::KeyboardDirty;
            st->awaitUntil = 0;
        }
        st->commitDirty = true;
        st->lastInputTick = now;
        int64_t m = DeckQuantize(st->def, newValue);
        if (!st->lastSentValid || now - st->lastSendTick >= 33) {
            DeckSendEvent(st, L"change", m);
            st->lastSentMilli = m;
            st->lastSentValid = true;
            st->lastSendTick = now;
            st->hasPending = false;
        } else {
            st->pendingMilli = m;
            st->hasPending = true;
        }
    }

    void OnDeckPointerPressed(const std::shared_ptr<DeckUiState>& st, wux::Input::PointerRoutedEventArgs const& e) {
        if (!st || !st->alive || !DeckEffective(st->def)) return;
        try {
            auto dev = e.Pointer().PointerDeviceType();
            if (dev == winrt::Windows::Devices::Input::PointerDeviceType::Mouse) {
                auto props = e.GetCurrentPoint(st->slider.as<wux::UIElement>()).Properties();
                if (!props.IsLeftButtonPressed()) return;
            }
            if (st->interaction == DeckUiState::Interaction::PointerActive) return;
            ULONGLONG now = GetTickCount64();
            if (st->interaction == DeckUiState::Interaction::Finishing ||
                st->interaction == DeckUiState::Interaction::KeyboardDirty) {
                FinalizeDeckInteraction(st, now);
            }
            // New interaction takes ownership, superseding any old await.
            st->interaction = DeckUiState::Interaction::PointerActive;
            st->pointerId = e.Pointer().PointerId();
            st->awaitUntil = 0;
            st->commitDirty = false;
            st->hasPending = false;
            st->lastSentValid = false;
            st->lastInputTick = now;
        } catch (...) {}
    }

    void OnDeckPointerReleased(const std::shared_ptr<DeckUiState>& st, wux::Input::PointerRoutedEventArgs const& e, bool captureLost) {
        if (!st || !st->alive) return;
        try {
            ULONGLONG now = GetTickCount64();
            if (st->interaction == DeckUiState::Interaction::PointerActive) {
                if (captureLost || st->pointerId == 0 || e.Pointer().PointerId() == st->pointerId) {
                    st->interaction = DeckUiState::Interaction::Finishing;
                    st->finishTick = now;
                    st->pointerId = 0;
                }
            } else if (captureLost && st->interaction == DeckUiState::Interaction::Finishing) {
                st->finishTick = now;
                st->pointerId = 0;
            }
        } catch (...) {}
    }

    void OnDeckLostFocus(const std::shared_ptr<DeckUiState>& st) {
        if (!st || !st->alive) return;
        if (st->interaction == DeckUiState::Interaction::KeyboardDirty) st->lastInputTick = 0;
    }

    bool BuildDeckHostOnUI(const std::vector<DeckWidget>& widgets, wuxc::Grid l1, wux::FrameworkElement sgFe) {
        if (!l1 || !sgFe || widgets.empty()) return false;
        std::unordered_map<std::wstring, std::shared_ptr<DeckUiState>> localUi;
        try {
            auto sgDep = sgFe.try_as<wux::DependencyObject>();
            wuxc::Slider nativeSlider = FindNativeSlider(sgDep);
            wux::Style nativeSliderStyle = nativeSlider ? nativeSlider.Style() : nullptr;
            double volSliderX = 56.0, volSliderW = 246.0, volIconX = 24.0;
            if (nativeSlider && nativeSlider.ActualWidth() > 50.0) {
                auto ptS = nativeSlider.TransformToVisual(l1).TransformPoint({ 0, 0 });
                volSliderX = ptS.X;
                volSliderW = nativeSlider.ActualWidth();
                volIconX = (std::max)(8.0, volSliderX - 32.0);
                auto up = wuxm::VisualTreeHelper::GetParent(nativeSlider);
                for (int k = 0; k < 3 && up; ++k) {
                    int cnt = wuxm::VisualTreeHelper::GetChildrenCount(up);
                    bool found = false;
                    for (int i = 0; i < cnt; ++i) {
                        auto ch = wuxm::VisualTreeHelper::GetChild(up, i);
                        if (auto fi = ch.try_as<wuxc::FontIcon>()) {
                            auto ptI = fi.TransformToVisual(l1).TransformPoint({ 0, 0 });
                            if (ptI.X < volSliderX - 4.0) { volIconX = ptI.X; found = true; break; }
                        }
                    }
                    if (found) break;
                    up = wuxm::VisualTreeHelper::GetParent(up);
                }
            }

            wuxc::StackPanel host;
            host.Name(L"WinControlBar_DeckHost");
            host.Orientation(wuxc::Orientation::Vertical);
            host.Spacing(0);
            host.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
            std::vector<wuxc::Grid> rows;
            for (size_t idx = 0; idx < widgets.size(); ++idx) {
                const auto& w = widgets[idx];
                auto st = std::make_shared<DeckUiState>();
                st->key = w.key;
                st->def = w;
                st->alive = true;
                st->suppress = true;

                wuxc::Grid row;
                row.Name(L"WinControlBar_DeckRow_" + std::to_wstring(idx));
                row.MinHeight(54);
                row.Margin(wux::ThicknessHelper::FromLengths(0, 4, 0, 2));
                row.HorizontalAlignment(wux::HorizontalAlignment::Stretch);

                wuxc::FontIcon icon;
                icon.FontFamily(wuxm::FontFamily(L"Segoe Fluent Icons"));
                icon.Glyph(w.glyph.empty() ? winrt::hstring(L"\uE713") : winrt::hstring(w.glyph));
                icon.FontSize(16);
                icon.HorizontalAlignment(wux::HorizontalAlignment::Left);
                icon.VerticalAlignment(wux::VerticalAlignment::Center);
                icon.Margin(wux::ThicknessHelper::FromLengths(volIconX, 0, 0, 0));

                wuxc::StackPanel content;
                content.Orientation(wuxc::Orientation::Vertical);
                content.Spacing(0);
                content.Width(volSliderW);
                content.Margin(wux::ThicknessHelper::FromLengths(volSliderX, 0, 0, 0));
                content.HorizontalAlignment(wux::HorizontalAlignment::Left);

                wuxc::Grid header;
                wuxc::ColumnDefinition c0, c1;
                c0.Width(wux::GridLengthHelper::FromValueAndType(1.0, wux::GridUnitType::Star));
                c1.Width(wux::GridLengthHelper::Auto());
                header.ColumnDefinitions().Append(c0);
                header.ColumnDefinitions().Append(c1);
                header.HorizontalAlignment(wux::HorizontalAlignment::Stretch);

                wuxc::TextBlock lab;
                lab.Text(winrt::hstring(w.label));
                lab.FontSize(12);
                lab.TextWrapping(wux::TextWrapping::NoWrap);
                lab.TextTrimming(wux::TextTrimming::CharacterEllipsis);
                lab.VerticalAlignment(wux::VerticalAlignment::Center);
                wuxc::Grid::SetColumn(lab, 0);

                wuxc::TextBlock det;
                det.Text(winrt::hstring(w.online ? w.detail : L"Provider 离线"));
                det.FontSize(11);
                det.Opacity(0.72);
                det.TextAlignment(wux::TextAlignment::Right);
                det.TextWrapping(wux::TextWrapping::NoWrap);
                det.TextTrimming(wux::TextTrimming::CharacterEllipsis);
                det.MaxWidth(volSliderW * 0.55);
                det.VerticalAlignment(wux::VerticalAlignment::Center);
                det.Margin(wux::ThicknessHelper::FromLengths(8, 0, 0, 0));
                wuxc::Grid::SetColumn(det, 1);
                header.Children().Append(lab);
                header.Children().Append(det);

                wuxc::Slider slider;
                if (nativeSliderStyle) slider.Style(nativeSliderStyle);
                if (nativeSlider) {
                    slider.Padding(nativeSlider.Padding());
                    slider.Foreground(nativeSlider.Foreground());
                }
                double curMax = slider.Maximum();
                double curMin = slider.Minimum();
                if (w.min > curMax) slider.Maximum(w.min);
                if (w.max < curMin) slider.Minimum(w.max);
                slider.Minimum(w.min);
                slider.Maximum(w.max);
                slider.StepFrequency((std::max)(0.001, w.step));
                slider.Value(w.value);
                slider.Width(volSliderW);
                slider.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
                slider.VerticalAlignment(wux::VerticalAlignment::Center);
                std::wstring aid = L"WinControlBar.Widget." + w.provider + L"." + w.id;
                wuxa::AutomationProperties::SetAutomationId(slider, winrt::hstring(aid));
                wuxa::AutomationProperties::SetName(slider, winrt::hstring(w.label));
                std::wstring did = L"WinControlBar.Detail." + w.provider + L"." + w.id;
                wuxa::AutomationProperties::SetAutomationId(det, winrt::hstring(did));
                slider.IsEnabled(DeckEffective(w));

                st->row = row; st->slider = slider; st->labelText = lab; st->detailText = det; st->icon = icon;
                std::weak_ptr<DeckUiState> weak = st;
                slider.ValueChanged([this, weak](wf::IInspectable const&, wuxp::RangeBaseValueChangedEventArgs const& e) {
                    if (auto s = weak.lock()) { try { OnDeckSliderValueChanged(s, e.NewValue()); } catch (...) {} }
                });
                slider.PointerPressed([this, weak](wf::IInspectable const&, wux::Input::PointerRoutedEventArgs const& e) {
                    if (auto s = weak.lock()) OnDeckPointerPressed(s, e);
                });
                slider.PointerReleased([this, weak](wf::IInspectable const&, wux::Input::PointerRoutedEventArgs const& e) {
                    if (auto s = weak.lock()) OnDeckPointerReleased(s, e, false);
                });
                slider.PointerCaptureLost([this, weak](wf::IInspectable const&, wux::Input::PointerRoutedEventArgs const& e) {
                    if (auto s = weak.lock()) OnDeckPointerReleased(s, e, true);
                });
                slider.PointerCanceled([this, weak](wf::IInspectable const&, wux::Input::PointerRoutedEventArgs const& e) {
                    if (auto s = weak.lock()) OnDeckPointerReleased(s, e, true);
                });
                slider.LostFocus([this, weak](wf::IInspectable const&, wux::RoutedEventArgs const&) {
                    if (auto s = weak.lock()) OnDeckLostFocus(s);
                });

                content.Children().Append(header);
                content.Children().Append(slider);
                row.Children().Append(icon);
                row.Children().Append(content);
                host.Children().Append(row);
                rows.push_back(row);
                localUi.emplace(w.key, st);
                st->suppress = false;
            }

            // Pre-build complete: now touch the live L1Grid transactionally.
            int sgRow = wuxc::Grid::GetRow(sgFe);
            if (sgRow < 0) sgRow = 0;
            if (sgRow > (int)l1.RowDefinitions().Size()) sgRow = (int)l1.RowDefinitions().Size();
            std::vector<std::pair<winrt::weak_ref<wux::FrameworkElement>, int>> shifted, spanned;
            try {
                uint32_t cc = l1.Children().Size();
                for (uint32_t i = 0; i < cc; ++i) {
                    auto fe = l1.Children().GetAt(i).try_as<wux::FrameworkElement>();
                    if (!fe) continue;
                    int r = wuxc::Grid::GetRow(fe);
                    int rs = wuxc::Grid::GetRowSpan(fe);
                    if (r >= sgRow) {
                        shifted.emplace_back(winrt::make_weak(fe), r);
                        wuxc::Grid::SetRow(fe, r + 1);
                    } else if (rs > 1 && r + rs > sgRow) {
                        spanned.emplace_back(winrt::make_weak(fe), rs);
                        wuxc::Grid::SetRowSpan(fe, rs + 1);
                    }
                }
                wuxc::RowDefinition rd;
                rd.Height(wux::GridLengthHelper::Auto());
                if (sgRow < (int)l1.RowDefinitions().Size()) l1.RowDefinitions().InsertAt((uint32_t)sgRow, rd);
                else l1.RowDefinitions().Append(rd);
                m_deckRowDef = rd;
                m_deckHostRow = sgRow;
                m_deckShiftedRows = shifted;
                m_deckSpannedRows = spanned;
                wuxc::Grid::SetRow(host, sgRow);
                int cols = (int)l1.ColumnDefinitions().Size();
                wuxc::Grid::SetColumnSpan(host, (std::max)(1, cols));
                host.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
                l1.Children().Append(host);
                m_deckHost = host;
                m_deckHostL1 = l1;
                m_deckUi = std::move(localUi);
                m_deckLayoutDefs = widgets;
                m_deckLayoutValid = true;
                LogLine("DeckHost attached widgets=" + std::to_string(widgets.size()));
                return true;
            } catch (...) {
                for (auto& pr : shifted) if (auto fe = pr.first.get()) wuxc::Grid::SetRow(fe, pr.second);
                for (auto& pr : spanned) if (auto fe = pr.first.get()) wuxc::Grid::SetRowSpan(fe, pr.second);
                LogLine("DeckHost insert failed, rolled back");
                return false;
            }
        } catch (const winrt::hresult_error& e) {
            LogLineW(L"BuildDeckHost hresult: " + std::wstring(e.message()));
        } catch (...) {
            LogLine("BuildDeckHost exception");
        }
        for (auto& kv : localUi) if (kv.second) kv.second->alive = false;
        return false;
    }

    void UpdateDeckWidgetUI(const std::shared_ptr<DeckUiState>& st, const DeckWidget& w) {
        if (!st || !st->alive) return;
        st->def = w;
        bool eff = DeckEffective(w);
        if (!eff && st->interaction != DeckUiState::Interaction::Idle) CancelDeckInteraction(st);
        try {
            st->slider.IsEnabled(eff);
            st->row.Opacity(eff ? 1.0 : 0.5);
            st->labelText.Text(winrt::hstring(w.label));
            st->detailText.Text(winrt::hstring(w.online ? w.detail : L"Provider 离线"));
        } catch (...) {}
        bool apply = false;
        if (st->interaction == DeckUiState::Interaction::Idle) {
            apply = true;
        } else if (st->interaction == DeckUiState::Interaction::AwaitingResponse) {
            int64_t remote = DeckMilli(w.value);
            if (remote == st->awaitCommitMilli) {
                st->interaction = DeckUiState::Interaction::Idle;
                st->awaitUntil = 0;
                apply = true;
            }
        }
        if (apply) {
            try {
                DeckSuppressGuard g(st->suppress);
                st->slider.Value(w.value);
            } catch (...) {}
        }
    }

    void PumpDeckInteractionsOnUI() {
        ULONGLONG now = GetTickCount64();
        for (auto& kv : m_deckUi) {
            auto st = kv.second;
            if (!st || !st->alive) continue;
            if (!DeckEffective(st->def)) {
                if (st->interaction != DeckUiState::Interaction::Idle) CancelDeckInteraction(st);
                continue;
            }
            auto intr = st->interaction;
            if ((intr == DeckUiState::Interaction::PointerActive ||
                 intr == DeckUiState::Interaction::Finishing ||
                 intr == DeckUiState::Interaction::KeyboardDirty) &&
                st->hasPending && now - st->lastSendTick >= 33) {
                DeckSendEvent(st, L"change", st->pendingMilli);
                st->lastSentMilli = st->pendingMilli;
                st->lastSentValid = true;
                st->lastSendTick = now;
                st->hasPending = false;
            }
            if (intr == DeckUiState::Interaction::Finishing && now >= st->finishTick + 1) {
                FinalizeDeckInteraction(st, now);
            } else if (intr == DeckUiState::Interaction::KeyboardDirty &&
                       (st->lastInputTick == 0 || now - st->lastInputTick >= 250)) {
                FinalizeDeckInteraction(st, now);
            } else if (intr == DeckUiState::Interaction::AwaitingResponse && now >= st->awaitUntil) {
                try {
                    DeckSuppressGuard g(st->suppress);
                    st->slider.Value(st->def.value);
                } catch (...) {}
                st->interaction = DeckUiState::Interaction::Idle;
                st->awaitUntil = 0;
            }
        }
    }

    void ConsumeDeckMailboxOnUI() {
        if (!m_deckBox) return;
        if (!m_deckBox->linkUp.load()) {
            if (m_deckHost || !m_deckUi.empty()) RemoveDeckHostOnUI();
            m_deckAppliedValid = false;
            return;
        }
        DeckSnapshot snap;
        uint64_t gen = 0;
        {
            std::lock_guard<std::mutex> lk(m_deckBox->mu);
            if (!m_deckBox->latest) return;
            if (!m_deckBox->dirty && m_deckAppliedValid && m_deckHost) return;
            snap = *m_deckBox->latest;
            gen = m_deckBox->generation;
        }
        if (!snap.connected || snap.widgets.empty()) {
            RemoveDeckHostOnUI();
            return;
        }
        auto l1Node = FindNamedElement(L"L1Grid");
        auto sgNode = FindNamedElement(L"SlidersGroup");
        auto l1 = l1Node ? l1Node.try_as<wuxc::Grid>() : nullptr;
        auto sgFe = sgNode ? sgNode.try_as<wux::FrameworkElement>() : nullptr;
        if (!l1 || !sgFe) return;
        bool sameLayout = m_deckHost && m_deckHostL1 && m_deckHostL1 == l1 &&
                          DeckParentIs(m_deckHost, l1) && m_deckLayoutValid &&
                          DeckLayoutEqual(m_deckLayoutDefs, snap.widgets);
        if (!sameLayout) {
            if (m_deckHost || !m_deckUi.empty()) RemoveDeckHostOnUI();
            if (!BuildDeckHostOnUI(snap.widgets, l1, sgFe)) return;
        }
        for (const auto& w : snap.widgets) {
            auto it = m_deckUi.find(w.key);
            if (it != m_deckUi.end()) UpdateDeckWidgetUI(it->second, w);
        }
        {
            std::lock_guard<std::mutex> lk(m_deckBox->mu);
            if (m_deckBox->generation == gen) m_deckBox->dirty = false;
        }
        m_deckAppliedGen = gen;
        m_deckAppliedValid = true;
    }
#endif // v1 Deck renderer

    // ==================================================================
    // Renderer v2 implementation
    // ==================================================================

    static constexpr double kV2HorizontalGapDip = 8.0;
    static constexpr double kV2IconWidthDip = 24.0;
    static constexpr double kV2ButtonWidthDip = 36.0;
    static constexpr int kV2SliderMinDip = 96;
    static constexpr int kV2SliderMaxDip = 480;
    static constexpr double kV2TextMaxFraction = 0.35;
    static constexpr double kV2TextFallbackDip = 64.0;
    static constexpr double kV2TextMinDip = 16.0;
    static constexpr double kV2SplitArrowWidthDip = 28.0;
    static constexpr ULONGLONG kV2ReconcileMs = 150;

    static std::wstring V2Widen(const std::string& s) { return Utf8ToWide(s); }
    static winrt::hstring V2HStr(const std::string& s) { return winrt::hstring(Utf8ToWide(s)); }
    static winrt::hstring V2HStr(const std::wstring& s) { return winrt::hstring(s); }
    static std::wstring V2MilliText(int64_t milli) {
        bool neg = milli < 0;
        uint64_t a = neg ? (uint64_t)(-(milli + 1)) + 1 : (uint64_t)milli;
        std::wstring s = (neg ? L"-" : L"") + std::to_wstring(a / 1000);
        uint64_t frac = a % 1000;
        if (frac) {
            wchar_t f[3] = { wchar_t(L'0' + (frac / 100) % 10), wchar_t(L'0' + (frac / 10) % 10), wchar_t(L'0' + frac % 10) };
            int len = 3;
            while (len > 0 && f[len - 1] == L'0') --len;
            s += L".";
            s.append(f, (size_t)len);
        }
        return s;
    }
    static int64_t V2Quantize(int64_t mn, int64_t mx, int64_t step, double v) {
        if (step <= 0) step = 1;
        if (mx < mn) mx = mn;
        int64_t m = (int64_t)std::llround(v * 1000.0);
        if (m < mn) m = mn;
        if (m > mx) m = mx;
        int64_t n = (m - mn) / step;
        if ((m - mn) - n * step >= (step + 1) / 2) ++n;
        int64_t q = mn + n * step;
        if (q > mx) q = mx;
        if (q < mn) q = mn;
        return q;
    }
    static void V2SigAdd(std::ostringstream& o, const std::string& s) {
        o << s.size() << ':' << s << ';';
    }
    static std::string V2RowManifestKey(const V2SnapshotRow& r) {
        std::ostringstream o;
        V2SigAdd(o, r.provider); V2SigAdd(o, r.id); V2SigAdd(o, r.templateId);
        o << r.layoutRev << ',' << r.leaseEpoch << ',';
        for (const auto& it : r.items) {
            V2SigAdd(o, it.slot); V2SigAdd(o, it.primitive);
            o << (int)it.kernel << ',';
            switch (it.kernel) {
                case V2SnapshotKernel::Icon: V2SigAdd(o, it.icon.glyph); break;
                case V2SnapshotKernel::Slider:
                    o << (it.slider.length.fill ? "F" : "D") << it.slider.length.dip << ','
                      << it.slider.props.minMilli << ',' << it.slider.props.maxMilli << ','
                      << it.slider.props.stepMilli << ',';
                    V2SigAdd(o, it.slider.props.label); V2SigAdd(o, it.slider.props.unit);
                    break;
                case V2SnapshotKernel::TextDetail: V2SigAdd(o, it.text.propsText); break;
                case V2SnapshotKernel::ButtonIcon: V2SigAdd(o, it.button.glyph); V2SigAdd(o, it.button.label); break;
            }
            o << '|';
        }
        return o.str();
    }
    static std::string V2TileManifestSig(const V2Snapshot& s) {
        std::ostringstream o;
        V2SigAdd(o, s.hubInstanceId);
        o << s.tiles.size() << '|';
        for (const auto& t : s.tiles) {
            V2SigAdd(o, t.provider); V2SigAdd(o, t.id);
            o << (int)t.kind << ',' << (t.online ? 1 : 0) << ',' << t.order << ','
              << t.layoutRev << ',' << t.leaseEpoch << ',';
            V2SigAdd(o, t.glyph); V2SigAdd(o, t.title);
            o << '|';
        }
        return o.str();
    }
    static bool V2ParentIsGrid(wux::DependencyObject const& child, wuxc::Grid const& grid) {
        if (!child || !grid) return false;
        try {
            auto p = wuxm::VisualTreeHelper::GetParent(child);
            auto pg = p ? p.try_as<wuxc::Grid>() : nullptr;
            return pg && pg == grid;
        } catch (...) { return false; }
    }
    static bool V2ParentIsCanvas(wux::DependencyObject const& child, wuxc::Canvas const& canvas) {
        if (!child || !canvas) return false;
        try {
            auto p = wuxm::VisualTreeHelper::GetParent(child);
            auto pc = p ? p.try_as<wuxc::Canvas>() : nullptr;
            return pc && pc == canvas;
        } catch (...) { return false; }
    }
    static bool V2ParentIsStackPanel(wux::DependencyObject const& child, wuxc::Panel const& panel) {
        if (!child || !panel) return false;
        try {
            auto p = wuxm::VisualTreeHelper::GetParent(child);
            auto pp = p ? p.try_as<wuxc::Panel>() : nullptr;
            return pp && pp == panel;
        } catch (...) { return false; }
    }
    // True for anything created by this plugin. Native style/geometry sampling
    // must never pick up our own rows or sliders.
    static bool V2IsPluginOwnedNode(wux::DependencyObject const& node) {
        if (!node) return false;
        try {
            if (auto fe = node.try_as<wux::FrameworkElement>()) {
                std::wstring nm(fe.Name());
                if (nm.rfind(L"WinControlBar_", 0) == 0 || nm.rfind(L"WinControlBar.", 0) == 0) return true;
            }
            std::wstring aid(wuxa::AutomationProperties::GetAutomationId(node));
            if (aid.rfind(L"WinControlBar.", 0) == 0) return true;
        } catch (...) {}
        return false;
    }
    static bool V2IsDescendantOrSelf(wux::DependencyObject const& node, wux::DependencyObject const& ancestor) {
        if (!node || !ancestor) return false;
        try {
            wux::DependencyObject cur = node;
            for (int i = 0; i < 64 && cur; ++i) {
                if (cur == ancestor) return true;
                cur = wuxm::VisualTreeHelper::GetParent(cur);
            }
        } catch (...) {}
        return false;
    }
    struct V2SuppressGuard {
        bool& flag;
        explicit V2SuppressGuard(bool& f) : flag(f) { flag = true; }
        ~V2SuppressGuard() { flag = false; }
    };

    // ADR 0003: L1Grid sibling rows are the ONLY accepted Provider-row host.
    // Do not discover/reuse ordinary StackPanels or ItemsControl's internal
    // ItemsStackPanel: their layout ownership is not ours, and a foreign child
    // in ItemsStackPanel faults the native XAML core.
    V2HostProbe ResolveV2HostOnUI() {
        V2HostProbe probe;
        probe.reason = L"v2_l1_refused";
        try {
            if (m_v2L1Tainted) {
                probe.reason = L"v2_l1_tainted:restore_conflict";
                return probe;
            }
            wux::DependencyObject l1Node = FindNamedElement(L"L1Grid");
            wux::DependencyObject sgNode = FindNamedElement(L"SlidersGroup");
            auto l1g = l1Node ? l1Node.try_as<wuxc::Grid>() : nullptr;
            auto sgFe = sgNode ? sgNode.try_as<wux::FrameworkElement>() : nullptr;
            if (!l1g || !sgNode || !sgFe) { probe.reason = L"v2_l1_refused:l1_or_slidersgroup_missing"; return probe; }
            if (!V2IsDescendantOrSelf(sgNode, l1g)) { probe.reason = L"v2_l1_refused:slidersgroup_not_under_l1grid"; return probe; }
            wuxc::Slider native = FindNativeSlider(sgNode);
            if (!native) { probe.reason = L"v2_l1_refused:no_native_slider_anchor"; return probe; }
            int sgRow = wuxc::Grid::GetRow(sgFe);
            if (sgRow < 0 || sgRow > static_cast<int>(l1g.RowDefinitions().Size())) {
                probe.reason = L"v2_l1_refused:invalid_sg_row";
                return probe;
            }
            double lw = l1g.ActualWidth();
            if (!(lw > 0.0)) {
                try { l1g.UpdateLayout(); lw = l1g.ActualWidth(); } catch (...) {}
            }
            if (!(lw > 0.0) || !std::isfinite(lw)) {
                probe.reason = L"v2_l1_refused:l1_zero_width";
                return probe;
            }
            probe.host = l1g;
            probe.width = lw;
            probe.reason.clear();
        } catch (...) {
            probe.reason = L"v2_l1_refused:probe_exception";
        }
        return probe;
    }

    void EnsureV2StartedOnUI() {
        if (m_stop.load() || m_v2Client) return;
        const V2CatalogState& cs = GetV2CatalogState();
        if (!cs.ok) return;
        V2BridgeIdentity id;
        id.schemaVersion = kV2BridgeSchemaVersion;
        id.catalogVersion = cs.catalog.catalogVersion;
        id.catalogHash = cs.catalog.hash;
        id.contract = kV2BridgeContract;
        if (!V2BridgeIdentityValid(id)) {
            LogLine("v2_bridge_not_started identity_invalid");
            return;
        }
        std::wstring cfgPath = V2ResolveBridgePath();
        if (cfgPath.empty()) {
            LogLine("v2_bridge_not_started bridge_path_unavailable");
            return;
        }
        try {
            LogLine("v2_bridge_starting proto=2 schemaVersion=2 catalogVersion=" + id.catalogVersion +
                    " catalogHash=" + id.catalogHash + " bridgeConfig=" + WideToUtf8(cfgPath) +
                    " epoch=" + std::to_string(m_myEpoch));
            m_v2Box = std::make_shared<V2BridgeMailbox>();
            V2BridgeCallbacks cb;
            cb.onAuthenticated = [this]() {
                // I/O thread: log only, never touch XAML.
                LogLine("v2_bridge_authenticated");
            };
            cb.onRejected = [this](const V2BridgeReject& rej) {
                LogLine(std::string("v2_bridge_rejected code=") + V2BridgeRejectCodeName(rej.code) +
                        " detail=" + rej.detail);
            };
            m_v2Client = std::make_unique<V2BridgeClient>(m_v2Box, s_activeHookEpoch, m_myEpoch, id, cfgPath, cb);
            m_v2Client->Start();
            LogLine("v2_bridge_started");
        } catch (const std::exception& e) {
            LogLine(std::string("v2_bridge_start_exception what=") + e.what());
            m_v2Client.reset();
            m_v2Box.reset();
        } catch (...) {
            LogLine("v2_bridge_start_exception");
            m_v2Client.reset();
            m_v2Box.reset();
        }
    }

    void EnsureV2TimerOnUI() {
        if (m_v2Timer || m_stop.load() || !m_dispatcher) return;
        try {
            m_v2Timer = wux::DispatcherTimer();
            m_v2Timer.Interval(std::chrono::milliseconds(33));
            m_v2TimerToken = m_v2Timer.Tick({ this, &WinControlBarHook::OnV2Tick });
            m_v2TimerHooked = true;
            AddRef();
            m_v2TimerTicket = true;
            m_v2Timer.Start();
            LogLine("v2 UI timer started (33ms)");
        } catch (...) {
            if (m_v2TimerTicket) { m_v2TimerTicket = false; Release(); }
            m_v2Timer = nullptr;
            m_v2TimerHooked = false;
            LogLine("v2 UI timer start failed");
        }
    }

    void CancelV2Slider(const std::shared_ptr<V2SliderUi>& st) {
        if (!st) return;
        st->interaction = V2SliderUi::Interaction::Idle;
        st->pointerId = 0;
        st->hasPending = false;
        st->commitDirty = false;
        st->lastSentValid = false;
        st->awaitUntil = 0;
        st->localPreview = false;
    }

    void RemoveV2RowsOnUI() {
        for (auto& row : m_v2Rows) {
            if (!row) continue;
            for (auto& st : row->sliders) {
                if (!st) continue;
                CancelV2Slider(st);
                st->alive = false;
                st->slider = nullptr;
                st->label = nullptr;
                st->valueText = nullptr;
            }
            for (auto& b : row->buttons) {
                if (!b) continue;
                b->alive = false;
                b->button = nullptr;
            }
            for (auto& t : row->texts) t.block = nullptr;
        }
        try {
            if (m_v2Host) {
                for (auto it = m_v2Rows.rbegin(); it != m_v2Rows.rend(); ++it) {
                    auto root = (*it) ? (*it)->root : nullptr;
                    if (!root) continue;
                    try {
                        if (V2ParentIsStackPanel(root, m_v2Host)) {
                            uint32_t idx = 0;
                            if (m_v2Host.Children().IndexOf(root, idx)) m_v2Host.Children().RemoveAt(idx);
                        }
                    } catch (...) {}
                }
            }
        } catch (...) {}
        if (m_v2L1Fallback) {
            auto grid = m_v2L1Fallback;
            bool conflict = false;
            try {
                // Preflight every live native element before writing anything.
                for (const auto& pr : m_v2L1ShiftedRows) {
                    if (auto fe = pr.element.get()) {
                        if (!V2ParentIsStackPanel(fe, grid) || wuxc::Grid::GetRow(fe) != pr.written) {
                            conflict = true;
                            LogLine("v2_l1_restore_conflict field=row current=" +
                                    std::to_string(wuxc::Grid::GetRow(fe)) +
                                    " expectedWritten=" + std::to_string(pr.written));
                            break;
                        }
                    }
                }
                if (!conflict) {
                    for (const auto& pr : m_v2L1SpannedRows) {
                        if (auto fe = pr.element.get()) {
                            if (!V2ParentIsStackPanel(fe, grid) || wuxc::Grid::GetRowSpan(fe) != pr.written) {
                                conflict = true;
                                LogLine("v2_l1_restore_conflict field=span current=" +
                                        std::to_string(wuxc::Grid::GetRowSpan(fe)) +
                                        " expectedWritten=" + std::to_string(pr.written));
                                break;
                            }
                        }
                    }
                }
                if (!conflict) {
                    for (const auto& pr : m_v2L1ShiftedRows) {
                        if (auto fe = pr.element.get()) wuxc::Grid::SetRow(fe, pr.original);
                    }
                    for (const auto& pr : m_v2L1SpannedRows) {
                        if (auto fe = pr.element.get()) wuxc::Grid::SetRowSpan(fe, pr.original);
                    }
                    // Remove only the exact RowDefinition objects inserted by this
                    // transaction. Never RemoveAt(old index): native template updates
                    // may have inserted/removed definitions while we were mounted.
                    for (const auto& rd : m_v2L1InsertedDefs) {
                        uint32_t idx = 0;
                        if (grid.RowDefinitions().IndexOf(rd, idx)) {
                            grid.RowDefinitions().RemoveAt(idx);
                        } else {
                            conflict = true;
                            LogLine("v2_l1_restore_conflict field=rowdef missingOwnedDefinition");
                            break;
                        }
                    }
                }
            } catch (...) {
                conflict = true;
                LogLine("v2_l1_restore_conflict field=exception");
            }
            if (conflict) m_v2L1Tainted = true;
            m_v2L1Fallback = nullptr;
            m_v2L1InsertedDefs.clear();
            m_v2L1ShiftedRows.clear();
            m_v2L1SpannedRows.clear();
        }
        m_v2Rows.clear();
        m_v2Host = nullptr;
        m_v2HostWidth = 0.0;
        m_v2ManifestSig.clear();
    }

    void UnhookV2TileScrollViewer() {
        if (m_v2HasViewChangedToken) {
            try {
                if (auto sv = m_v2TrackedScrollViewer.get()) sv.ViewChanged(m_v2ViewChangedToken);
            } catch (...) {}
            m_v2HasViewChangedToken = false;
            m_v2TrackedScrollViewer = nullptr;
        }
    }

    void RemoveV2TileOverlayOnUI() {
        UnhookV2TileScrollViewer();
        for (auto& t : m_v2Tiles) {
            if (!t) continue;
            t->alive = false;
            t->root = nullptr;
            t->surface = nullptr;
            t->mainButton = nullptr;
            t->moreButton = nullptr;
            t->glyph = nullptr;
            t->title = nullptr;
            t->moreGlyph = nullptr;
        }
        try {
            if (m_v2TileCanvas) {
                m_v2TileCanvas.IsHitTestVisible(false);
                auto kids = m_v2TileCanvas.Children();
                while (kids.Size() > 0) kids.RemoveAt(kids.Size() - 1);
                if (m_v2TileParent) {
                    uint32_t idx = 0;
                    if (m_v2TileParent.Children().IndexOf(m_v2TileCanvas, idx)) m_v2TileParent.Children().RemoveAt(idx);
                }
            }
        } catch (...) {}
        m_v2Tiles.clear();
        m_v2TileCanvas = nullptr;
        m_v2TileParent = nullptr;
        m_v2TileGv = nullptr;
        m_v2TileManifestSig.clear();
        m_v2TileGeomSig.clear();
    }

    void ClearV2OnUI() {
        RemoveV2RowsOnUI();
        RemoveV2TileOverlayOnUI();
        m_v2AppliedValid = false;
    }

    void ShutdownV2OnUI() {
        if (!m_v2Timer && !m_v2Client && !m_v2TimerTicket) return;
        ClearV2OnUI();
        m_v2HaveSnap = false;
        if (m_v2Timer) {
            try { m_v2Timer.Stop(); } catch (...) {}
            if (m_v2TimerHooked) {
                try { m_v2Timer.Tick(m_v2TimerToken); } catch (...) {}
                m_v2TimerHooked = false;
            }
            m_v2Timer = nullptr;
        }
        if (m_v2Client) {
            try { m_v2Client->Stop(); } catch (...) {}
            m_v2Client.reset();
        }
        m_v2Box.reset();
        LogLine("v2 UI shut down");
        if (m_v2TimerTicket) {
            m_v2TimerTicket = false;
            Release(); // may destroy this; do not touch members afterwards.
        }
    }

    bool V2SendSliderEvent(const std::shared_ptr<V2SliderUi>& st, const char* type, int64_t milli) {
        if (!st || !m_v2Client || !m_v2Box || !m_v2Box->linkUp.load()) return false;
        if (st->hubInstanceId.empty()) return false;
        V2Event ev;
        ev.hubInstanceId = st->hubInstanceId;
        ev.provider = st->provider;
        ev.row = st->rowId;
        ev.item = st->slot;
        ev.type = type;
        ev.valueMilli = milli;
        ev.hasValue = true;
        ev.layoutRev = st->layoutRev;
        ev.leaseEpoch = st->leaseEpoch;
        return m_v2Client->EnqueueEvent(ev);
    }

    void UpdateV2SliderValueText(const std::shared_ptr<V2SliderUi>& st) {
        if (!st || !st->alive || !st->valueText) return;
        try {
            int64_t shown = st->localPreview ? st->localMilli : st->valueMilli;
            std::wstring text = V2MilliText(shown);
            if (!st->unit.empty()) text += Utf8ToWide(st->unit);
            st->valueText.Text(winrt::hstring(text));
        } catch (...) {}
    }

    void FinalizeV2Slider(const std::shared_ptr<V2SliderUi>& st, ULONGLONG now) {
        if (!st || !st->alive) return;
        bool dirty = st->commitDirty && st->effective;
        st->pointerId = 0;
        if (!dirty) {
            st->interaction = V2SliderUi::Interaction::Idle;
            st->hasPending = false;
            st->lastSentValid = false;
            st->awaitUntil = 0;
            st->localPreview = false;
            UpdateV2SliderValueText(st);
            return;
        }
        int64_t finalM = V2Quantize(st->minMilli, st->maxMilli, st->stepMilli, st->slider ? st->slider.Value() : (double)st->valueMilli / 1000.0);
        if (!st->lastSentValid || st->hasPending || st->lastSentMilli != finalM) {
            V2SendSliderEvent(st, "change", finalM);
        }
        bool sent = V2SendSliderEvent(st, "commit", finalM);
        st->hasPending = false;
        st->lastSentMilli = finalM;
        st->lastSentValid = true;
        st->lastSendTick = now;
        if (!sent) {
            st->interaction = V2SliderUi::Interaction::Idle;
            st->commitDirty = false;
            st->awaitUntil = 0;
            st->localPreview = false;
            try {
                if (st->slider) {
                    V2SuppressGuard g(st->suppress);
                    double dv = (double)st->valueMilli / 1000.0;
                    if (st->slider.Value() != dv) st->slider.Value(dv);
                }
            } catch (...) {}
            UpdateV2SliderValueText(st);
            return;
        }
        st->interaction = V2SliderUi::Interaction::AwaitingResponse;
        st->awaitCommitMilli = finalM;
        st->awaitUntil = now + 500;
        st->commitDirty = false;
        st->localMilli = finalM;
        st->localPreview = true;
        UpdateV2SliderValueText(st);
    }

    void OnV2SliderValueChanged(const std::shared_ptr<V2SliderUi>& st, double newValue) {
        if (!st || !st->alive || st->suppress) return;
        if (!st->effective) return;
        ULONGLONG now = GetTickCount64();
        if (st->interaction == V2SliderUi::Interaction::Idle ||
            st->interaction == V2SliderUi::Interaction::AwaitingResponse) {
            st->interaction = V2SliderUi::Interaction::KeyboardDirty;
            st->awaitUntil = 0;
        }
        st->commitDirty = true;
        st->lastInputTick = now;
        int64_t m = V2Quantize(st->minMilli, st->maxMilli, st->stepMilli, newValue);
        st->localMilli = m;
        st->localPreview = true;
        UpdateV2SliderValueText(st);
        if (!st->lastSentValid || now - st->lastSendTick >= 33) {
            if (V2SendSliderEvent(st, "change", m)) {
                st->lastSentMilli = m;
                st->lastSentValid = true;
                st->lastSendTick = now;
            }
            st->hasPending = false;
        } else {
            st->pendingMilli = m;
            st->hasPending = true;
        }
    }

    void OnV2SliderPointerPressed(const std::shared_ptr<V2SliderUi>& st, wux::Input::PointerRoutedEventArgs const& e) {
        if (!st || !st->alive || !st->effective || st->suppress) return;
        try {
            auto dev = e.Pointer().PointerDeviceType();
            if (dev == winrt::Windows::Devices::Input::PointerDeviceType::Mouse) {
                auto props = e.GetCurrentPoint(st->slider.as<wux::UIElement>()).Properties();
                if (!props.IsLeftButtonPressed()) return;
            }
            if (st->interaction == V2SliderUi::Interaction::PointerActive) return;
            ULONGLONG now = GetTickCount64();
            if (st->interaction == V2SliderUi::Interaction::Finishing ||
                st->interaction == V2SliderUi::Interaction::KeyboardDirty) {
                FinalizeV2Slider(st, now);
            }
            st->interaction = V2SliderUi::Interaction::PointerActive;
            st->pointerId = e.Pointer().PointerId();
            st->awaitUntil = 0;
            st->commitDirty = false;
            st->hasPending = false;
            st->lastSentValid = false;
            st->lastInputTick = now;
        } catch (...) {}
    }

    void OnV2SliderPointerReleased(const std::shared_ptr<V2SliderUi>& st, wux::Input::PointerRoutedEventArgs const& e, bool captureLost) {
        if (!st || !st->alive) return;
        try {
            ULONGLONG now = GetTickCount64();
            if (st->interaction == V2SliderUi::Interaction::PointerActive) {
                if (captureLost || st->pointerId == 0 || e.Pointer().PointerId() == st->pointerId) {
                    st->interaction = V2SliderUi::Interaction::Finishing;
                    st->finishTick = now;
                    st->pointerId = 0;
                }
            } else if (captureLost && st->interaction == V2SliderUi::Interaction::Finishing) {
                st->finishTick = now;
                st->pointerId = 0;
            }
        } catch (...) {}
    }

    void OnV2SliderLostFocus(const std::shared_ptr<V2SliderUi>& st) {
        if (!st || !st->alive) return;
        if (st->interaction == V2SliderUi::Interaction::KeyboardDirty) st->lastInputTick = 0;
    }

    void PumpV2InteractionsOnUI() {
        ULONGLONG now = GetTickCount64();
        for (auto& row : m_v2Rows) {
            if (!row) continue;
            for (auto& st : row->sliders) {
                if (!st || !st->alive) continue;
                if (!st->effective) {
                    if (st->interaction != V2SliderUi::Interaction::Idle) CancelV2Slider(st);
                    continue;
                }
                auto intr = st->interaction;
                if ((intr == V2SliderUi::Interaction::PointerActive ||
                     intr == V2SliderUi::Interaction::Finishing ||
                     intr == V2SliderUi::Interaction::KeyboardDirty) &&
                    st->hasPending && now - st->lastSendTick >= 33) {
                    if (V2SendSliderEvent(st, "change", st->pendingMilli)) {
                        st->lastSentMilli = st->pendingMilli;
                        st->lastSentValid = true;
                        st->lastSendTick = now;
                    }
                    st->hasPending = false;
                }
                if (intr == V2SliderUi::Interaction::Finishing && now >= st->finishTick + 1) {
                    FinalizeV2Slider(st, now);
                } else if (intr == V2SliderUi::Interaction::KeyboardDirty &&
                           (st->lastInputTick == 0 || now - st->lastInputTick >= 250)) {
                    FinalizeV2Slider(st, now);
                } else if (intr == V2SliderUi::Interaction::AwaitingResponse && now >= st->awaitUntil) {
                    try {
                        if (st->slider) {
                            V2SuppressGuard g(st->suppress);
                            double dv = (double)st->valueMilli / 1000.0;
                            if (st->slider.Value() != dv) st->slider.Value(dv);
                        }
                    } catch (...) {}
                    st->interaction = V2SliderUi::Interaction::Idle;
                    st->awaitUntil = 0;
                    st->localPreview = false;
                    UpdateV2SliderValueText(st);
                }
            }
        }
    }

    V2LayoutMetrics MakeV2LayoutMetrics(double rowAvailableDip, double tileOriginX, double tileOriginY,
                                        int existingSlots, wuxc::GridView const& gv) {
        V2LayoutMetrics m;
        // Engineering placeholders (see deck_layout_v2.h): not native measurements.
        m.rowAvailableWidthDip = (std::isfinite(rowAvailableDip) && rowAvailableDip > 0.0) ? rowAvailableDip : 480.0;
        m.horizontalGapDip = kV2HorizontalGapDip;
        m.iconWidthDip = kV2IconWidthDip;
        m.buttonWidthDip = kV2ButtonWidthDip;
        m.sliderMinDip = kV2SliderMinDip;
        m.sliderMaxDip = kV2SliderMaxDip;
        m.textMaxFraction = kV2TextMaxFraction;
        m.textFallbackDip = kV2TextFallbackDip;
        m.textMinDip = kV2TextMinDip;
        int cols = std::clamp(m_cols, 1, 6);
        double pitchX = (std::isfinite(m_strideX) && m_strideX > 0.0) ? m_strideX : 108.0;
        double pitchY = (std::isfinite(m_strideY) && m_strideY > 0.0) ? m_strideY : 96.0;
        double cellW = pitchX, cellH = pitchY;
        try {
            if (gv) {
                if (auto c0 = gv.ContainerFromIndex(0).try_as<wuxc::GridViewItem>()) {
                    if (c0.ActualWidth() > 40.0) cellW = c0.ActualWidth();
                    if (c0.ActualHeight() > 40.0) cellH = c0.ActualHeight();
                }
            }
        } catch (...) {}
        if (cellW > pitchX) cellW = pitchX;
        if (cellH > pitchY) cellH = pitchY;
        if (!(cellW > 0.0)) cellW = pitchX;
        if (!(cellH > 0.0)) cellH = pitchY;
        m.tileColumns = cols;
        m.tileCellWidthDip = cellW;
        m.tileCellHeightDip = cellH;
        m.tileGapXDip = pitchX - cellW;
        m.tileGapYDip = pitchY - cellH;
        m.tileExistingSlots = existingSlots > 0 ? existingSlots : 0;
        m.tileOriginXDip = std::isfinite(tileOriginX) ? tileOriginX : 0.0;
        m.tileOriginYDip = std::isfinite(tileOriginY) ? tileOriginY : 0.0;
        return m;
    }

    V2TileVisual MakeV2TileVisual(wux::ElementTheme theme) {
        // Light tokens follow the measured native PaginatedToggleButton
        // (ARGB 179 white background / ARGB 228 black foreground / 1px border).
        // Dark remains a conservative theme fallback until sampled.
        V2TileVisual v;
        using winrt::Windows::UI::ColorHelper;
        if (theme == wux::ElementTheme::Light) {
            v.normalBg = wuxm::SolidColorBrush(ColorHelper::FromArgb(0xB3, 0xFF, 0xFF, 0xFF));
            v.activeBg = wuxm::SolidColorBrush(ColorHelper::FromArgb(0x26, 0x00, 0x00, 0x00));
            v.normalBorder = wuxm::SolidColorBrush(ColorHelper::FromArgb(0x18, 0x00, 0x00, 0x00));
            v.activeBorder = wuxm::SolidColorBrush(ColorHelper::FromArgb(0x33, 0x00, 0x00, 0x00));
            v.normalFg = wuxm::SolidColorBrush(ColorHelper::FromArgb(0xE4, 0x00, 0x00, 0x00));
            v.activeFg = wuxm::SolidColorBrush(ColorHelper::FromArgb(0xE4, 0x00, 0x00, 0x00));
        } else {
            v.normalBg = wuxm::SolidColorBrush(ColorHelper::FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            v.activeBg = wuxm::SolidColorBrush(ColorHelper::FromArgb(0x3A, 0x4C, 0xC2, 0xFF));
            v.normalBorder = wuxm::SolidColorBrush(ColorHelper::FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
            v.activeBorder = wuxm::SolidColorBrush(ColorHelper::FromArgb(0x99, 0x60, 0xCD, 0xFF));
            v.normalFg = wuxm::SolidColorBrush(ColorHelper::FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
            v.activeFg = wuxm::SolidColorBrush(ColorHelper::FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
        }
        v.radius = wux::CornerRadiusHelper::FromUniformRadius(4.0);
        return v;
    }

    // S1 read-only runtime measurement. Only active when the developer sets
    // WCB_V2_NATIVE_PROBE=1 in the Hook's environment; never mutates native UI.
    void LogNativeTileProbeOnUI(wuxc::GridView const& gv) {
        static bool s_done = false;
        if (s_done || !gv) return;
        wchar_t flag[8]{};
        bool envOn = GetEnvironmentVariableW(L"WCB_V2_NATIVE_PROBE", flag, 8) == 1 && flag[0] == L'1';
        bool fileOn = GetFileAttributesW(L"C:\\WCB\\native_probe.flag") != INVALID_FILE_ATTRIBUTES;
        if (!envOn && !fileOn) return;
        s_done = true;
        try {
            auto items = gv.Items();
            uint32_t n = (std::min)(items.Size(), 4u);
            LogLine("v2_native_probe_begin samples=" + std::to_string(n) + " theme=" + std::to_string((int)gv.ActualTheme()));
            for (uint32_t i = 0; i < n; ++i) {
                auto root = gv.ContainerFromIndex(i);
                if (!root) { LogLine("v2_native_probe idx=" + std::to_string(i) + " container=null"); continue; }
                std::vector<std::pair<wux::DependencyObject, int>> q;
                q.emplace_back(root, 0);
                size_t emitted = 0;
                while (!q.empty() && emitted < 48) {
                    auto [node, depth] = q.front(); q.erase(q.begin());
                    std::wstring cl(winrt::get_class_name(node));
                    std::wstring nm; double w = -1, h = -1;
                    std::wstring extra;
                    if (auto fe = node.try_as<wux::FrameworkElement>()) {
                        try { nm = std::wstring(fe.Name()); } catch (...) {}
                        try { w = fe.ActualWidth(); h = fe.ActualHeight(); } catch (...) {}
                    }
                    if (auto ctl = node.try_as<wuxc::Control>()) {
                        try {
                            auto m = ctl.Margin(); auto p = ctl.Padding(); auto bt = ctl.BorderThickness();
                            auto fw = ctl.FontWeight();
                            std::ostringstream o;
                            o << " margin=" << m.Left << "," << m.Top << "," << m.Right << "," << m.Bottom
                              << " pad=" << p.Left << "," << p.Top << "," << p.Right << "," << p.Bottom
                              << " bth=" << bt.Left << "," << bt.Top << "," << bt.Right << "," << bt.Bottom
                              << " font=" << ctl.FontSize() << "/" << fw.Weight;
                            if (auto sb = ctl.Background().try_as<wuxm::SolidColorBrush>()) {
                                auto c = sb.Color(); o << " bg=" << (int)c.A << ":" << (int)c.R << "," << (int)c.G << "," << (int)c.B;
                            }
                            if (auto sf = ctl.Foreground().try_as<wuxm::SolidColorBrush>()) {
                                auto c = sf.Color(); o << " fg=" << (int)c.A << ":" << (int)c.R << "," << (int)c.G << "," << (int)c.B;
                            }
                            extra = Utf8ToWide(o.str());
                        } catch (...) {}
                    } else if (auto tb = node.try_as<wuxc::TextBlock>()) {
                        try {
                            auto fw = tb.FontWeight();
                            std::ostringstream o;
                            o << " font=" << tb.FontSize() << "/" << fw.Weight << " text=" << WideToUtf8(std::wstring(tb.Text()));
                            if (auto sf = tb.Foreground().try_as<wuxm::SolidColorBrush>()) {
                                auto c = sf.Color(); o << " fg=" << (int)c.A << ":" << (int)c.R << "," << (int)c.G << "," << (int)c.B;
                            }
                            extra = Utf8ToWide(o.str());
                        } catch (...) {}
                    }
                    if (auto br = node.try_as<wuxc::Border>()) {
                        try {
                            auto r = br.CornerRadius(); auto bt = br.BorderThickness();
                            std::ostringstream o;
                            o << " radius=" << r.TopLeft << " bth=" << bt.Left;
                            if (auto sb = br.Background().try_as<wuxm::SolidColorBrush>()) {
                                auto c = sb.Color(); o << " bg=" << (int)c.A << ":" << (int)c.R << "," << (int)c.G << "," << (int)c.B;
                            }
                            extra += Utf8ToWide(o.str());
                        } catch (...) {}
                    }
                    LogLine("v2_native_probe idx=" + std::to_string(i) + " d=" + std::to_string(depth) +
                            " type=" + WideToUtf8(cl) + " name=" + WideToUtf8(nm) +
                            " w=" + std::to_string(w) + " h=" + std::to_string(h) + WideToUtf8(extra));
                    emitted++;
                    if (depth < 8) {
                        int cc = 0;
                        try { cc = wuxm::VisualTreeHelper::GetChildrenCount(node); } catch (...) {}
                        for (int c = 0; c < cc && c < 8; ++c) {
                            try { q.emplace_back(wuxm::VisualTreeHelper::GetChild(node, c), depth + 1); } catch (...) {}
                        }
                    }
                }
            }
        } catch (...) { LogLine("v2_native_probe_failed"); }
    }

    void ApplyV2TileActive(const std::shared_ptr<V2TileUi>& t, bool active) {
        if (!t || !t->alive) return;
        t->active = active;
        try {
            const V2TileVisual& v = m_v2TileVisual;
            if (t->surface) {
                t->surface.Background(active ? v.activeBg : v.normalBg);
                t->surface.BorderBrush(active ? v.activeBorder : v.normalBorder);
            }
            wuxm::Brush fg = active ? v.activeFg : v.normalFg;
            if (t->glyph) t->glyph.Foreground(fg);
            if (t->title) t->title.Foreground(fg);
            if (t->moreGlyph) t->moreGlyph.Foreground(fg);
            if (t->mainButton) t->mainButton.Foreground(fg);
            if (t->moreButton) t->moreButton.Foreground(fg);
        } catch (...) {}
    }

    void OnV2TileClick(const std::shared_ptr<V2TileUi>& t, bool more) {
        if (!t || !t->alive || !m_v2Client || !m_v2Box || !m_v2Box->linkUp.load()) return;
        if (t->hubInstanceId.empty()) return;
        try {
            if (more && t->kind != V2TileKind::ToggleSplit) return;
            V2Event ev = MakeV2TileEvent(t->hubInstanceId, t->provider, t->tileId, more ? "more" : "click",
                                         t->layoutRev, t->leaseEpoch);
            if (!m_v2Client->EnqueueEvent(ev)) {
                static ULONGLONG last = 0;
                ULONGLONG now = GetTickCount64();
                if (now - last > 2000) { last = now; LogLine("v2_tile_event_enqueue_refused"); }
            }
        } catch (...) {}
    }

    void SyncV2TilePositionsOnUI() {
        try {
            if (!m_v2TileCanvas || m_v2Tiles.empty()) return;
            double sx = 0.0, sy = 0.0;
            if (!(m_outerContentGrid && m_v2TileParent == m_outerContentGrid)) {
                if (auto sv = m_v2TrackedScrollViewer.get()) {
                    sx = sv.HorizontalOffset();
                    sy = sv.VerticalOffset();
                }
            }
            for (auto& t : m_v2Tiles) {
                if (!t || !t->alive || !t->root) continue;
                double x = m_baseContentX + t->col * m_strideX - sx;
                double y = m_baseContentY + t->row * m_strideY - sy;
                wuxc::Canvas::SetLeft(t->root, x);
                wuxc::Canvas::SetTop(t->root, y);
            }
        } catch (...) {}
    }

    void OnV2Tick(wf::IInspectable const&, wf::IInspectable const&) {
        try {
            if (m_stop.load() || m_myEpoch != s_activeHookEpoch.load()) {
                ShutdownV2OnUI();
                return;
            }
            if (!g_clampEnabled.load()) {
                if (m_v2AppliedValid || !m_v2Rows.empty() || m_v2TileCanvas) ClearV2OnUI();
                return;
            }
            LogV2BridgeStatusOnUI();
            ConsumeV2MailboxOnUI();
            PumpV2InteractionsOnUI();
            SyncV2TilePositionsOnUI();
        } catch (const winrt::hresult_error& e) {
            static ULONGLONG lastLog = 0;
            ULONGLONG now = GetTickCount64();
            if (now - lastLog > 2000) {
                lastLog = now;
                LogLineW(L"OnV2Tick hresult: " + std::wstring(e.message()));
            }
        } catch (...) {
            static ULONGLONG lastLog2 = 0;
            ULONGLONG now = GetTickCount64();
            if (now - lastLog2 > 2000) {
                lastLog2 = now;
                LogLine("OnV2Tick exception");
            }
        }
    }

    void LogV2BridgeStatusOnUI() {
        if (!m_v2Client) return;
        try {
            V2BridgeStatus st = m_v2Client->Status();
            ULONGLONG now = GetTickCount64();
            if (st.authenticatedCount != m_v2SeenAuthCount) {
                // A new authenticated link (including a reconnect that began and
                // ended between two UI ticks) invalidates all local UI state and
                // any in-flight slider gesture. The bridge already cleared its outbox.
                if (m_v2SeenAuthCount != 0) {
                    ClearV2OnUI();
                    m_v2HaveSnap = false;
                    m_v2UiGen = ~uint64_t(0);
                    m_v2LastFailedGen = ~uint64_t(0);
                }
                m_v2SeenAuthCount = st.authenticatedCount;
            }
            if (st.state != m_v2LastBridgeState || (st.lastError != m_v2LastBridgeError && now - m_v2LastBridgeLog > 2000)) {
                m_v2LastBridgeState = st.state;
                m_v2LastBridgeError = st.lastError;
                m_v2LastBridgeLog = now;
                std::string msg = "v2_bridge_status state=" + std::to_string((int)st.state) +
                                  " linkUp=" + (st.linkUp ? "1" : "0") +
                                  " attempts=" + std::to_string(st.connectAttempts) +
                                  " authenticated=" + std::to_string(st.authenticatedCount) +
                                  " snapshots=" + std::to_string(st.snapshotsReceived) +
                                  " lastError=" + st.lastError;
                if (st.state == V2BridgeState::Rejected) {
                    msg += std::string(" rejectCode=") + V2BridgeRejectCodeName(st.reject.code) +
                           " rejectDetail=" + st.reject.detail;
                }
                LogLine(msg);
            }
        } catch (...) {}
    }

    // ------------------------------------------------------------------
    // Renderer v4 integration (UI thread only for XAML/timer)
    // ------------------------------------------------------------------
    bool V2LegacyVisualActiveForV4() const {
        if (!m_v2Rows.empty() || m_v2TileCanvas || !m_v2Tiles.empty()) return true;
        if (m_v2HaveSnap) {
            if (g_v2ProviderRowsEnabled.load() && !m_v2LastSnap.rows.empty()) return true;
            if (g_v2ProviderTilesEnabled.load() && !m_v2LastSnap.tiles.empty()) return true;
        }
        return false;
    }

    void EnsureV4StartedOnUI() {
        if (m_stop.load() || m_v4Renderer) return;
        try {
            std::wstring bridgePath = V2ResolveBridgePath();
            if (bridgePath.empty()) {
                LogLine("v4_renderer_not_started bridge_path_unavailable");
                return;
            }
            m_v4Renderer = std::make_unique<V4HookRenderer>(
                bridgePath,
                [](const std::string& msg) { LogLine(msg); },
                [this](const std::wstring& name) { return FindNamedElement(name); },
                [this](wux::DependencyObject const& node) { return FindNativeSlider(node); },
                [this]() { return V2LegacyVisualActiveForV4(); });
            m_v4Renderer->Start();
            LogLine("v4_renderer_started");
        } catch (const winrt::hresult_error& e) {
            LogLineW(L"v4_renderer_start_hresult: " + std::wstring(e.message()));
            m_v4Renderer.reset();
        } catch (...) {
            LogLine("v4_renderer_start_exception");
            m_v4Renderer.reset();
        }
    }

    void EnsureV4TimerOnUI() {
        if (m_v4Timer || m_stop.load() || !m_dispatcher) return;
        try {
            m_v4Timer = wux::DispatcherTimer();
            m_v4Timer.Interval(std::chrono::milliseconds(120));
            m_v4TimerToken = m_v4Timer.Tick({ this, &WinControlBarHook::OnV4Tick });
            m_v4TimerHooked = true;
            AddRef();
            m_v4TimerTicket = true;
            m_v4Timer.Start();
            LogLine("v4 UI timer started (120ms)");
        } catch (...) {
            if (m_v4TimerTicket) { m_v4TimerTicket = false; Release(); }
            m_v4Timer = nullptr;
            m_v4TimerHooked = false;
            LogLine("v4 UI timer start failed");
        }
    }

    void ShutdownV4OnUI() {
        if (!m_v4Timer && !m_v4Renderer && !m_v4TimerTicket) return;
        if (m_v4Renderer) {
            try { m_v4Renderer->ShutdownOnUI(); } catch (...) {}
            m_v4Renderer.reset();
        }
        if (m_v4Timer) {
            try { m_v4Timer.Stop(); } catch (...) {}
            if (m_v4TimerHooked) {
                try { m_v4Timer.Tick(m_v4TimerToken); } catch (...) {}
                m_v4TimerHooked = false;
            }
            m_v4Timer = nullptr;
        }
        LogLine("v4 UI shut down");
        if (m_v4TimerTicket) {
            m_v4TimerTicket = false;
            Release(); // may destroy this; do not touch members afterwards.
        }
    }

    void OnV4Tick(wf::IInspectable const&, wf::IInspectable const&) {
        try {
            if (m_stop.load() || m_myEpoch != s_activeHookEpoch.load()) {
                ShutdownV4OnUI();
                return;
            }
            if (!g_clampEnabled.load()) return;
            if (!m_v4Renderer) EnsureV4StartedOnUI();
            if (m_v4Renderer) m_v4Renderer->OnTick();
        } catch (const winrt::hresult_error& e) {
            static ULONGLONG lastLog = 0;
            ULONGLONG now = GetTickCount64();
            if (now - lastLog > 2000) {
                lastLog = now;
                LogLineW(L"OnV4Tick hresult: " + std::wstring(e.message()));
            }
        } catch (...) {
            static ULONGLONG lastLog = 0;
            ULONGLONG now = GetTickCount64();
            if (now - lastLog > 2000) {
                lastLog = now;
                LogLine("OnV4Tick exception");
            }
        }
    }

    void RenderV2ModelOnUI(const V2Snapshot& snap, uint64_t gen, bool reconcile) {
        const V2CatalogState& cs = GetV2CatalogState();
        if (!cs.ok) return;
        V2HostProbe probe = ResolveV2HostOnUI();
        bool hostOk = probe.host && probe.width > 0.0;
        double hostW = hostOk ? probe.width : 0.0;

        // Locate current native grid/scrollviewer (read-only; never alters them).
        wuxc::GridView gv{ nullptr };
        wuxc::ScrollViewer sv{ nullptr };
        wuxc::Grid tileHost{ nullptr };
        double gvW = 0.0, gvH = 0.0;
        try {
            auto toggles = FindNamedElement(L"TogglesGroup");
            auto gvNode = toggles ? FindDescendantByName(toggles, L"RootGridView") : nullptr;
            gv = gvNode ? gvNode.try_as<wuxc::GridView>() : nullptr;
            if (gv) {
                auto svNode = FindDescendantByName(gv, L"ScrollViewer");
                sv = svNode ? svNode.try_as<wuxc::ScrollViewer>() : nullptr;
                auto parentObj = wuxm::VisualTreeHelper::GetParent(gv);
                tileHost = parentObj ? parentObj.try_as<wuxc::Grid>() : nullptr;
                gvW = gv.ActualWidth();
                double gh = gv.Height();
                gvH = std::isnan(gh) ? gv.ActualHeight() : gh;
            }
        } catch (...) {}
        if (gv) LogNativeTileProbeOnUI(gv);

        int existingSlots = 0;
        if (gv) {
            try { existingSlots = (int)gv.Items().Size() + (int)m_overlayTileElements.size(); } catch (...) {}
        }
        if (existingSlots < 0) existingSlots = 0;
        double scrollX = 0.0, scrollY = 0.0;
        if (!(m_outerContentGrid && tileHost == m_outerContentGrid) && sv) {
            try { scrollX = sv.HorizontalOffset(); scrollY = sv.VerticalOffset(); } catch (...) {}
        }
        double originX = m_baseContentX - scrollX;
        double originY = m_baseContentY - scrollY;
        V2LayoutMetrics metrics = MakeV2LayoutMetrics(hostOk ? hostW : 0.0, originX, originY, existingSlots, gv);
        if (std::isfinite(gvH) && gvH > 0.0) {
            const double cellH = metrics.tileCellHeightDip;
            const double pitchY = cellH + metrics.tileGapYDip;
            if (std::isfinite(cellH) && std::isfinite(pitchY) && cellH > 0.0 && pitchY > 0.0) {
                const double fit = (gvH - cellH) / pitchY;
                if (std::isfinite(fit) && fit >= 0.0) {
                    int rows = static_cast<int>(std::floor(fit + 1e-6)) + 1;
                    metrics.tileMaxRows = std::clamp(rows, 1, 64);
                }
            }
        }

        V2LayoutPlan plan;
        V2LayoutError lerr;
        if (!PlanV2Layout(cs.catalog, snap, metrics, V2MeasuredWidths{}, plan, &lerr)) {
            static ULONGLONG lastPlanFailLog = 0;
            ULONGLONG now = GetTickCount64();
            if (now - lastPlanFailLog > 2000) {
                lastPlanFailLog = now;
                LogLine("v2_layout_failed code=" + lerr.code + " path=" + lerr.path + " detail=" + lerr.detail);
            }
            ClearV2OnUI();
            m_v2LastFailedGen = gen;
            return;
        }
        {
            std::ostringstream ds;
            for (const auto& d : plan.diagnostics) {
                V2SigAdd(ds, d.code); V2SigAdd(ds, d.provider); V2SigAdd(ds, d.row);
            }
            std::string dsig = ds.str();
            if (!dsig.empty() && dsig != m_v2LayoutDiagSig) {
                m_v2LayoutDiagSig = dsig;
                LogLine("v2_layout_diagnostics " + dsig);
            } else if (dsig.empty()) {
                m_v2LayoutDiagSig.clear();
            }
        }

        // ---------------- bottom rows in the native vertical host ----------------
        // Legacy v2 owns the shared L1Grid/tile surface whenever it will render
        // rows or tiles. Tell v4 to restore its independent L1Grid transaction
        // before v2 shifts/inserts anything, so the two transactions never mix.
        if (m_v4Renderer) {
            const bool legacyWillRender =
                (g_v2ProviderRowsEnabled.load() && !plan.rows.empty()) ||
                (g_v2ProviderTilesEnabled.load() && !plan.tiles.empty());
            if (legacyWillRender) {
                try { m_v4Renderer->OnLegacyActiveOnUI(); } catch (...) {}
            }
        }
        std::string rowSig;
        {
            std::ostringstream o;
            V2SigAdd(o, snap.hubInstanceId);
            for (const auto& r : snap.rows) { std::string k = V2RowManifestKey(r); V2SigAdd(o, k); }
            rowSig = o.str();
        }
        if (!g_v2ProviderRowsEnabled.load()) {
            // Operator-local hide: remove only our Provider rows. Native
            // SlidersGroup and the rest of takeover mode stay untouched.
            if (m_v2Host || !m_v2Rows.empty()) RemoveV2RowsOnUI();
            m_v2Host = nullptr;
            m_v2HostWarned = false;
        } else if (!hostOk) {
            if (!m_v2HostWarned || m_v2HostWarnGen != gen || m_v2HostWarnReason != probe.reason) {
                m_v2HostWarned = true;
                m_v2HostWarnGen = gen;
                m_v2HostWarnReason = probe.reason;
                LogLine("v2_no_safe_host reason=" + WideToUtf8(probe.reason) + " -> zero plugin rows");
            }
            if (m_v2Host || !m_v2Rows.empty()) RemoveV2RowsOnUI();
        } else {
            m_v2HostWarned = false;
            bool rowsAttached = m_v2Host && m_v2Host == probe.host;
            if (rowsAttached) {
                for (auto& r : m_v2Rows) {
                    if (!r || !r->root || !V2ParentIsStackPanel(r->root, m_v2Host)) { rowsAttached = false; break; }
                }
            }
            bool sameWidth = std::fabs(hostW - m_v2HostWidth) < 0.5;
            bool needRows = !rowsAttached || rowSig != m_v2ManifestSig || !sameWidth || m_v2Rows.size() != plan.rows.size();
            if (needRows) {
                RemoveV2RowsOnUI();
                if (plan.rows.empty()) {
                    m_v2Host = probe.host;
                    m_v2HostWidth = hostW;
                    m_v2ManifestSig = rowSig;
                } else if (BuildV2RowsOnUI(plan, snap, probe.host, hostW)) {
                    m_v2Host = probe.host;
                    m_v2HostWidth = hostW;
                    m_v2ManifestSig = rowSig;
                } else {
                    RemoveV2RowsOnUI();
                }
            } else {
                UpdateV2RowsStateOnUI(plan, snap);
            }
        }

        // ---------------- top provider tile overlay ----------------
        std::string tileSig = V2TileManifestSig(snap);
        std::string geomSig;
        {
            std::ostringstream g;
            g << "cols=" << metrics.tileColumns
              << ";cw=" << metrics.tileCellWidthDip << ";ch=" << metrics.tileCellHeightDip
              << ";gx=" << metrics.tileGapXDip << ";gy=" << metrics.tileGapYDip
              << ";ex=" << metrics.tileExistingSlots
              << ";gvw=" << gvW << ";gvh=" << gvH
              << ";base=" << m_baseContentX << "," << m_baseContentY
              << ";stride=" << m_strideX << "," << m_strideY
              << ";theme=" << (int)(gv ? gv.ActualTheme() : wux::ElementTheme::Default);
            geomSig = g.str();
        }
        bool geomUsable = m_v2GridMetricsValid && gv && tileHost && gvW > 0.0 && gvH > 0.0;
        if (!g_v2ProviderTilesEnabled.load()) {
            if (m_v2TileCanvas || !m_v2Tiles.empty()) RemoveV2TileOverlayOnUI();
        } else if (!geomUsable) {
            if (m_v2TileCanvas || !m_v2Tiles.empty()) RemoveV2TileOverlayOnUI();
        } else {
            bool tileAttached = m_v2TileCanvas && m_v2TileParent && m_v2TileGv &&
                                m_v2TileParent == tileHost && m_v2TileGv == gv &&
                                V2ParentIsGrid(m_v2TileCanvas, tileHost);
            if (tileAttached) {
                for (auto& t : m_v2Tiles) {
                    if (!t || !t->root || !V2ParentIsCanvas(t->root, m_v2TileCanvas)) { tileAttached = false; break; }
                }
            }
            if (tileAttached && m_v2Tiles.size() != plan.tiles.size()) tileAttached = false;
            if (tileAttached && tileSig == m_v2TileManifestSig && geomSig == m_v2TileGeomSig) {
                for (const auto& pt : plan.tiles) {
                    for (auto& t : m_v2Tiles) {
                        if (!t) continue;
                        if (t->provider == pt.provider && t->tileId == pt.tileId) {
                            if (t->active != pt.active) ApplyV2TileActive(t, pt.active);
                            break;
                        }
                    }
                }
            } else {
                RemoveV2TileOverlayOnUI();
                if (plan.tiles.empty()) {
                    m_v2TileManifestSig = tileSig;
                    m_v2TileGeomSig = geomSig;
                } else if (BuildV2TilesOnUI(plan, snap, gv, sv, tileHost, gvW, gvH)) {
                    m_v2TileManifestSig = tileSig;
                    m_v2TileGeomSig = geomSig;
                } else {
                    RemoveV2TileOverlayOnUI();
                }
            }
        }
        m_v2AppliedValid = true;
        (void)reconcile;
    }

    void ConsumeV2MailboxOnUI() {
        if (!m_v2Box) return;
        bool link = false, has = false;
        std::string json, hubId;
        uint64_t gen = 0;
        {
            std::lock_guard<std::mutex> lk(m_v2Box->mu);
            link = m_v2Box->linkUp.load();
            gen = m_v2Box->generation;
            if (link && m_v2Box->hasSnapshot) {
                has = true;
                json = m_v2Box->latestJson;
                hubId = m_v2Box->hubInstanceId;
            }
        }
        if (!link || !has) {
            if (m_v2AppliedValid || !m_v2Rows.empty() || m_v2TileCanvas) ClearV2OnUI();
            m_v2HaveSnap = false;
            m_v2UiGen = gen;
            m_v2AppliedValid = false;
            return;
        }
        ULONGLONG now = GetTickCount64();
        if (gen == m_v2UiGen && m_v2HaveSnap && m_v2AppliedValid && m_v2LastFailedGen != gen) {
            if (now - m_v2LastReconcileTick >= kV2ReconcileMs) {
                m_v2LastReconcileTick = now;
                RenderV2ModelOnUI(m_v2LastSnap, gen, true);
            }
            return;
        }
        if (gen == m_v2UiGen && m_v2LastFailedGen == gen) return;

        const V2CatalogState& cs = GetV2CatalogState();
        V2Snapshot snap;
        V2SnapshotError perr;
        bool ok = cs.ok && ParseV2SnapshotForCatalogUtf8(json, cs.catalog, snap, &perr);
        if (ok) {
            V2SnapshotIdentity expect;
            expect.proto = kV2SnapshotProto;
            expect.schemaVersion = kV2SnapshotSchemaVersion;
            expect.catalogVersion = cs.catalog.catalogVersion;
            expect.catalogHash = cs.catalog.hash;
            expect.hubInstanceId = hubId;
            ok = ValidateV2SnapshotIdentity(snap, expect, &perr);
        }
        if (!ok) {
            std::string sig = perr.code + "|" + perr.path + "|" + std::to_string(perr.line) + ":" + std::to_string(perr.column);
            if (sig != m_v2LastParseErrorSig || now - m_v2LastParseErrorLog > 5000) {
                m_v2LastParseErrorSig = sig;
                m_v2LastParseErrorLog = now;
                LogLine("v2_snapshot_rejected code=" + perr.code + " path=" + perr.path +
                        " line=" + std::to_string(perr.line) + " column=" + std::to_string(perr.column) +
                        " detail=" + perr.detail);
            }
            ClearV2OnUI();
            m_v2HaveSnap = false;
            m_v2UiGen = gen;
            m_v2LastFailedGen = gen;
            m_v2AppliedValid = false;
            return;
        }
        m_v2LastSnap = snap;
        m_v2HaveSnap = true;
        m_v2UiGen = gen;
        m_v2LastFailedGen = ~uint64_t(0);
        m_v2LastReconcileTick = now;
        if (m_v2LastParseErrorSig.size() > 0) {
            m_v2LastParseErrorSig.clear();
        }
        RenderV2ModelOnUI(m_v2LastSnap, gen, false);
    }

    bool BuildV2RowsOnUI(const V2LayoutPlan& plan, const V2Snapshot& snap,
                         wuxc::Panel const& host, double hostW) {
        if (!host || plan.rows.empty()) return false;
        std::vector<std::shared_ptr<V2RowUi>> localRows;
        try {
            wuxc::Slider nativeSlider{ nullptr };
            try {
                auto sg = FindNamedElement(L"SlidersGroup");
                if (sg) nativeSlider = FindNativeSlider(sg);
            } catch (...) {}
            wux::Style nativeStyle = nativeSlider ? nativeSlider.Style() : nullptr;
            wux::Thickness nativePadding{};
            wuxm::Brush nativeFg{ nullptr };
            bool haveNative = nativeSlider ? true : false;
            if (haveNative) {
                nativePadding = nativeSlider.Padding();
                nativeFg = nativeSlider.Foreground();
            }
            wuxm::FontFamily iconFont(L"Segoe Fluent Icons");
            wuxm::SolidColorBrush transparentBrush(winrt::Windows::UI::Colors::Transparent());
            const double gap = kV2HorizontalGapDip;

            for (size_t ri = 0; ri < plan.rows.size(); ++ri) {
                const V2RowLayout& pr = plan.rows[ri];
                const V2SnapshotRow* sr = snap.FindRow(pr.provider, pr.rowId);
                if (!sr) continue;
                auto ru = std::make_shared<V2RowUi>();
                ru->provider = pr.provider;
                ru->rowId = pr.rowId;
                ru->online = pr.online;

                std::wstring pW = V2Widen(pr.provider);
                std::wstring rW = V2Widen(pr.rowId);
                wuxc::Grid row;
                row.Name(L"WinControlBar_V2Row_" + std::to_wstring(ri));
                const double rowWidth = pr.leadingInsetDip + pr.totalWidthDip + pr.trailingInsetDip;
                row.Width((std::isfinite(rowWidth) && rowWidth > 0.0) ? rowWidth : hostW);
                row.Height((std::isfinite(pr.frameHeightDip) && pr.frameHeightDip > 0.0)
                               ? pr.frameHeightDip
                               : 42.0);
                row.HorizontalAlignment(wux::HorizontalAlignment::Left);
                row.VerticalAlignment(wux::VerticalAlignment::Center);
                row.Opacity(pr.online ? 1.0 : 0.5);
                wuxa::AutomationProperties::SetAutomationId(row, winrt::hstring(L"WinControlBar.V2.Row." + pW + L"." + rW));

                // Row geometry comes from the layout plan. Space-between uses
                // star spacer columns so item widths stay fixed and all slack
                // is distributed evenly (a single item is centered by two
                // equal star columns). Start templates use fixed pixel columns
                // for items and the planned uniform gap.
                const size_t itemCount = pr.items.size();
                std::vector<double> columnWidths;
                columnWidths.reserve(itemCount);
                for (const auto& pp : pr.items) {
                    columnWidths.push_back((std::isfinite(pp.widthDip) && pp.widthDip > 0.0) ? pp.widthDip : 0.0);
                }
                std::vector<int> itemColumns(itemCount, 0);
                auto appendPixelColumn = [&](double w) {
                    wuxc::ColumnDefinition cd;
                    cd.Width(wux::GridLengthHelper::FromValueAndType(
                        (std::isfinite(w) && w > 0.0) ? w : 0.0, wux::GridUnitType::Pixel));
                    row.ColumnDefinitions().Append(cd);
                };
                auto appendStarColumn = [&]() {
                    wuxc::ColumnDefinition cd;
                    cd.Width(wux::GridLengthHelper::FromValueAndType(1.0, wux::GridUnitType::Star));
                    row.ColumnDefinitions().Append(cd);
                };
                if (pr.justify == V2RowJustify::SpaceBetween) {
                    if (itemCount == 1u) {
                        appendStarColumn();
                        itemColumns[0] = 1;
                        appendPixelColumn(columnWidths[0]);
                        appendStarColumn();
                    } else {
                        int col = 0;
                        for (size_t j = 0; j < itemCount; ++j) {
                            if (j > 0u) {
                                appendStarColumn();
                                ++col;
                            }
                            appendPixelColumn(columnWidths[j]);
                            itemColumns[j] = col;
                            ++col;
                        }
                    }
                } else {
                    int col = 0;
                    const double planGap = (std::isfinite(pr.gapDip) && pr.gapDip >= 0.0) ? pr.gapDip : gap;
                    for (size_t j = 0; j < itemCount; ++j) {
                        appendPixelColumn(columnWidths[j]);
                        itemColumns[j] = col;
                        ++col;
                        if (j + 1u < itemCount) {
                            appendPixelColumn(planGap);
                            ++col;
                        }
                    }
                }

                size_t pi = 0;
                for (const auto& pp : pr.items) {
                    const size_t itemIndex = pi++;
                    const V2SnapshotItem* si = nullptr;
                    for (const auto& cand : sr->items) {
                        if (cand.slot == pp.slot) { si = &cand; break; }
                    }
                    if (!si) continue;
                    std::wstring sW = V2Widen(pp.slot);
                    std::wstring autoBase = L"WinControlBar.V2." + pW + L"." + rW + L"." + sW;
                    const int gridCol = itemIndex < itemColumns.size() ? itemColumns[itemIndex] : 0;
                    const double widthDip = itemIndex < columnWidths.size() ? columnWidths[itemIndex] : 0.0;
                    if (pp.kind == V2SnapshotKernel::Icon) {
                        wuxc::FontIcon icon;
                        icon.FontFamily(iconFont);
                        icon.Glyph(V2HStr(si->icon.glyph));
                        icon.FontSize(16.0);
                        icon.Width(widthDip);
                        icon.HorizontalAlignment(wux::HorizontalAlignment::Center);
                        icon.VerticalAlignment(wux::VerticalAlignment::Center);
                        wuxa::AutomationProperties::SetAutomationId(icon, winrt::hstring(L"WinControlBar.V2.Icon." + pW + L"." + rW + L"." + sW));
                        wuxc::Grid::SetColumn(icon, gridCol);
                        row.Children().Append(icon);
                    } else if (pp.kind == V2SnapshotKernel::Slider) {
                        wuxc::Grid cluster;
                        cluster.Name(L"WinControlBar_V2SliderCluster_" + pW + L"_" + rW + L"_" + sW);
                        cluster.Width(widthDip);
                        cluster.MinHeight(32.0);
                        cluster.HorizontalAlignment(wux::HorizontalAlignment::Left);
                        cluster.VerticalAlignment(wux::VerticalAlignment::Center);
                        wuxc::ColumnDefinition c0, c1, c2;
                        c0.Width(wux::GridLengthHelper::Auto());
                        c1.Width(wux::GridLengthHelper::FromValueAndType(1.0, wux::GridUnitType::Star));
                        c2.Width(wux::GridLengthHelper::Auto());
                        cluster.ColumnDefinitions().Append(c0);
                        cluster.ColumnDefinitions().Append(c1);
                        cluster.ColumnDefinitions().Append(c2);

                        wuxc::TextBlock label;
                        label.Text(V2HStr(si->slider.props.label));
                        label.FontSize(12.0);
                        label.VerticalAlignment(wux::VerticalAlignment::Center);
                        label.TextWrapping(wux::TextWrapping::NoWrap);
                        label.TextTrimming(wux::TextTrimming::CharacterEllipsis);
                        label.MaxLines(1);
                        label.MaxWidth((std::max)(16.0, widthDip * 0.28));
                        label.Margin(wux::ThicknessHelper::FromLengths(0, 0, 6, 0));
                        label.HorizontalAlignment(wux::HorizontalAlignment::Left);
                        wuxc::Grid::SetColumn(label, 0);

                        wuxc::Slider slider;
                        if (nativeStyle) slider.Style(nativeStyle);
                        if (haveNative) {
                            slider.Padding(nativePadding);
                            if (nativeFg) slider.Foreground(nativeFg);
                        }
                        double newMin = (double)si->slider.props.minMilli / 1000.0;
                        double newMax = (double)si->slider.props.maxMilli / 1000.0;
                        double newStep = (double)si->slider.props.stepMilli / 1000.0;
                        try {
                            double curMax = slider.Maximum();
                            double curMin = slider.Minimum();
                            if (newMax < curMin) slider.Minimum(newMax);
                            if (newMin > curMax) slider.Maximum(newMin);
                            slider.Minimum(newMin);
                            slider.Maximum(newMax);
                            slider.StepFrequency(newStep > 0.0 ? newStep : 0.001);
                            slider.Value((double)si->slider.state.valueMilli / 1000.0);
                        } catch (...) {}
                        slider.MinWidth(0.0);
                        slider.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
                        slider.VerticalAlignment(wux::VerticalAlignment::Center);
                        slider.IsEnabled(pp.enabled);
                        slider.Opacity(pp.enabled ? 1.0 : 0.5);
                        wuxa::AutomationProperties::SetAutomationId(slider, winrt::hstring(autoBase));
                        wuxa::AutomationProperties::SetName(slider, V2HStr(si->slider.props.label));
                        wuxc::Grid::SetColumn(slider, 1);

                        wuxc::TextBlock valueText;
                        valueText.FontSize(11.0);
                        valueText.Opacity(pp.enabled ? 0.72 : 0.36);
                        valueText.VerticalAlignment(wux::VerticalAlignment::Center);
                        valueText.TextAlignment(wux::TextAlignment::Right);
                        valueText.HorizontalAlignment(wux::HorizontalAlignment::Right);
                        valueText.TextWrapping(wux::TextWrapping::NoWrap);
                        valueText.MaxLines(1);
                        valueText.MaxWidth((std::max)(24.0, widthDip * 0.24));
                        valueText.Margin(wux::ThicknessHelper::FromLengths(6, 0, 0, 0));
                        wuxc::Grid::SetColumn(valueText, 2);
                        wuxa::AutomationProperties::SetAutomationId(valueText, winrt::hstring(autoBase + L".value"));

                        auto st = std::make_shared<V2SliderUi>();
                        st->provider = pr.provider;
                        st->rowId = pr.rowId;
                        st->slot = pp.slot;
                        st->hubInstanceId = snap.hubInstanceId;
                        st->unit = si->slider.props.unit;
                        st->layoutRev = pr.layoutRev;
                        st->leaseEpoch = pr.leaseEpoch;
                        st->minMilli = si->slider.props.minMilli;
                        st->maxMilli = si->slider.props.maxMilli;
                        st->stepMilli = si->slider.props.stepMilli;
                        st->valueMilli = si->slider.state.valueMilli;
                        st->stateEnabled = si->slider.state.enabled;
                        st->online = pr.online;
                        st->effective = pp.enabled;
                        st->alive = true;
                        st->slider = slider;
                        st->label = label;
                        st->valueText = valueText;
                        UpdateV2SliderValueText(st);

                        std::weak_ptr<V2SliderUi> weak = st;
                        slider.ValueChanged([this, weak](wf::IInspectable const&, wuxp::RangeBaseValueChangedEventArgs const& e) {
                            if (auto s = weak.lock()) { try { OnV2SliderValueChanged(s, e.NewValue()); } catch (...) {} }
                        });
                        slider.PointerPressed([this, weak](wf::IInspectable const&, wux::Input::PointerRoutedEventArgs const& e) {
                            if (auto s = weak.lock()) OnV2SliderPointerPressed(s, e);
                        });
                        slider.PointerReleased([this, weak](wf::IInspectable const&, wux::Input::PointerRoutedEventArgs const& e) {
                            if (auto s = weak.lock()) OnV2SliderPointerReleased(s, e, false);
                        });
                        slider.PointerCaptureLost([this, weak](wf::IInspectable const&, wux::Input::PointerRoutedEventArgs const& e) {
                            if (auto s = weak.lock()) OnV2SliderPointerReleased(s, e, true);
                        });
                        slider.PointerCanceled([this, weak](wf::IInspectable const&, wux::Input::PointerRoutedEventArgs const& e) {
                            if (auto s = weak.lock()) OnV2SliderPointerReleased(s, e, true);
                        });
                        slider.LostFocus([this, weak](wf::IInspectable const&, wux::RoutedEventArgs const&) {
                            if (auto s = weak.lock()) OnV2SliderLostFocus(s);
                        });

                        cluster.Children().Append(label);
                        cluster.Children().Append(slider);
                        cluster.Children().Append(valueText);
                        wuxc::Grid::SetColumn(cluster, gridCol);
                        row.Children().Append(cluster);
                        ru->sliders.push_back(st);
                    } else if (pp.kind == V2SnapshotKernel::TextDetail) {
                        wuxc::TextBlock tb;
                        tb.Text(V2HStr(si->text.stateText));
                        tb.FontSize(12.0);
                        tb.Opacity(pp.enabled ? 0.72 : 0.36);
                        tb.VerticalAlignment(wux::VerticalAlignment::Center);
                        tb.TextAlignment(wux::TextAlignment::Right);
                        tb.HorizontalAlignment(wux::HorizontalAlignment::Right);
                        tb.Width(widthDip);
                        tb.TextWrapping(wux::TextWrapping::NoWrap);
                        tb.TextTrimming(wux::TextTrimming::CharacterEllipsis);
                        tb.MaxLines(1);
                        wuxa::AutomationProperties::SetAutomationId(tb, winrt::hstring(autoBase));
                        wuxc::Grid::SetColumn(tb, gridCol);
                        row.Children().Append(tb);
                        V2TextUi tu;
                        tu.slot = pp.slot;
                        tu.block = tb;
                        ru->texts.push_back(tu);
                    } else if (pp.kind == V2SnapshotKernel::ButtonIcon) {
                        wuxc::Button btn;
                        btn.Width(widthDip);
                        btn.Height(36.0);
                        btn.Padding(wux::ThicknessHelper::FromUniformLength(0));
                        btn.HorizontalAlignment(wux::HorizontalAlignment::Left);
                        btn.VerticalAlignment(wux::VerticalAlignment::Center);
                        btn.Background(transparentBrush);
                        btn.BorderThickness(wux::ThicknessHelper::FromUniformLength(0));
                        btn.CornerRadius(wux::CornerRadiusHelper::FromUniformRadius(4));
                        btn.HorizontalContentAlignment(wux::HorizontalAlignment::Center);
                        btn.VerticalContentAlignment(wux::VerticalAlignment::Center);
                        if (nativeFg) btn.Foreground(nativeFg);
                        btn.IsEnabled(pp.enabled);
                        btn.Opacity(pp.enabled ? 1.0 : 0.5);
                        wuxc::FontIcon gi;
                        gi.FontFamily(iconFont);
                        gi.Glyph(V2HStr(si->button.glyph));
                        gi.FontSize(16.0);
                        gi.HorizontalAlignment(wux::HorizontalAlignment::Center);
                        gi.VerticalAlignment(wux::VerticalAlignment::Center);
                        btn.Content(gi);
                        wuxa::AutomationProperties::SetAutomationId(btn, winrt::hstring(autoBase));
                        std::wstring bname = si->button.label.empty() ? V2Widen(si->button.glyph) : V2Widen(si->button.label);
                        wuxa::AutomationProperties::SetName(btn, winrt::hstring(bname));

                        auto bu = std::make_shared<V2ButtonUi>();
                        bu->provider = pr.provider;
                        bu->rowId = pr.rowId;
                        bu->slot = pp.slot;
                        bu->hubInstanceId = snap.hubInstanceId;
                        bu->layoutRev = pr.layoutRev;
                        bu->leaseEpoch = pr.leaseEpoch;
                        bu->alive = true;
                        bu->enabled = pp.enabled;
                        bu->button = btn;
                        std::weak_ptr<V2ButtonUi> weakB = bu;
                        btn.Click([this, weakB](wf::IInspectable const&, wux::RoutedEventArgs const&) {
                            auto b = weakB.lock();
                            if (!b || !b->alive || !b->enabled) return;
                            if (!m_v2Client || !m_v2Box || !m_v2Box->linkUp.load() || b->hubInstanceId.empty()) return;
                            V2Event ev;
                            ev.hubInstanceId = b->hubInstanceId;
                            ev.provider = b->provider;
                            ev.row = b->rowId;
                            ev.item = b->slot;
                            ev.type = "click";
                            ev.valueMilli = 0;
                            ev.hasValue = false;
                            ev.layoutRev = b->layoutRev;
                            ev.leaseEpoch = b->leaseEpoch;
                            try { m_v2Client->EnqueueEvent(ev); } catch (...) {}
                        });
                        wuxc::Grid::SetColumn(btn, gridCol);
                        row.Children().Append(btn);
                        ru->buttons.push_back(bu);
                    }
                }
                ru->root = row;
                localRows.push_back(ru);
            }

            // Mount only after the complete local construction succeeded.
            std::vector<std::shared_ptr<V2RowUi>> attached;
            bool attachOk = true;
            wuxc::Grid fallbackGrid = host.try_as<wuxc::Grid>();
            bool fallbackL1 = fallbackGrid && fallbackGrid == FindNamedElement(L"L1Grid").try_as<wuxc::Grid>();
            std::vector<V2L1ShiftRecord> shifted, spanned;
            std::vector<wuxc::RowDefinition> insertedDefs;
            int sgRow = -1;
            if (fallbackL1) {
                auto sgNode = FindNamedElement(L"SlidersGroup");
                auto sgFe = sgNode ? sgNode.try_as<wux::FrameworkElement>() : nullptr;
                sgRow = sgFe ? wuxc::Grid::GetRow(sgFe) : -1;
                if (sgRow < 0 || sgRow > (int)fallbackGrid.RowDefinitions().Size() ||
                    (int)fallbackGrid.RowDefinitions().Size() + (int)localRows.size() > 256) {
                    LogLine("v2_l1_fallback_rejected invalid_sg_row_or_limit");
                    for (auto& r : localRows) for (auto& st : r->sliders) { if (st) { st->alive = false; CancelV2Slider(st); st->slider = nullptr; } }
                    return false;
                }
                try {
                    uint32_t cc = fallbackGrid.Children().Size();
                    for (uint32_t i = 0; i < cc; ++i) {
                        auto fe = fallbackGrid.Children().GetAt(i).try_as<wux::FrameworkElement>();
                        if (!fe || V2IsPluginOwnedNode(fe)) continue;
                        int r = wuxc::Grid::GetRow(fe);
                        int rs = wuxc::Grid::GetRowSpan(fe);
                        if (r >= sgRow) {
                            int written = r + (int)localRows.size();
                            wuxc::Grid::SetRow(fe, written);
                            shifted.emplace_back(fe, r, written);
                        } else if (rs > 1 && r + rs > sgRow) {
                            int written = rs + (int)localRows.size();
                            wuxc::Grid::SetRowSpan(fe, written);
                            spanned.emplace_back(fe, rs, written);
                        }
                    }
                    for (size_t di = 0; di < localRows.size(); ++di) {
                        wuxc::RowDefinition rd;
                        rd.Height(wux::GridLengthHelper::Auto());
                        uint32_t at = (uint32_t)(sgRow + (int)di);
                        if (at < fallbackGrid.RowDefinitions().Size()) fallbackGrid.RowDefinitions().InsertAt(at, rd);
                        else fallbackGrid.RowDefinitions().Append(rd);
                        insertedDefs.push_back(rd);
                    }
                } catch (...) {
                    bool rollbackConflict = false;
                    for (auto& pr : shifted) {
                        if (auto fe = pr.element.get()) {
                            if (V2ParentIsStackPanel(fe, fallbackGrid) && wuxc::Grid::GetRow(fe) == pr.written) {
                                try { wuxc::Grid::SetRow(fe, pr.original); } catch (...) { rollbackConflict = true; }
                            } else rollbackConflict = true;
                        }
                    }
                    for (auto& pr : spanned) {
                        if (auto fe = pr.element.get()) {
                            if (V2ParentIsStackPanel(fe, fallbackGrid) && wuxc::Grid::GetRowSpan(fe) == pr.written) {
                                try { wuxc::Grid::SetRowSpan(fe, pr.original); } catch (...) { rollbackConflict = true; }
                            } else rollbackConflict = true;
                        }
                    }
                    for (const auto& rd : insertedDefs) {
                        try {
                            uint32_t idx = 0;
                            if (fallbackGrid.RowDefinitions().IndexOf(rd, idx)) fallbackGrid.RowDefinitions().RemoveAt(idx);
                            else rollbackConflict = true;
                        } catch (...) { rollbackConflict = true; }
                    }
                    if (rollbackConflict) {
                        m_v2L1Tainted = true;
                        LogLine("v2_l1_fallback_shift_rollback_conflict");
                    } else {
                        LogLine("v2_l1_fallback_shift_failed_rolled_back");
                    }
                    for (auto& r : localRows) for (auto& st : r->sliders) { if (st) { st->alive = false; CancelV2Slider(st); st->slider = nullptr; } }
                    return false;
                }
            }
            for (auto& r : localRows) {
                try {
                    host.Children().Append(r->root);
                    if (fallbackL1) {
                        int cols = (int)fallbackGrid.ColumnDefinitions().Size();
                        wuxc::Grid::SetRow(r->root, sgRow + (int)attached.size());
                        wuxc::Grid::SetColumnSpan(r->root, (std::max)(1, cols));
                    }
                } catch (...) { attachOk = false; break; }
                if (!V2ParentIsStackPanel(r->root, host)) { attachOk = false; break; }
                attached.push_back(r);
            }
            if (!attachOk) {
                for (auto it = attached.rbegin(); it != attached.rend(); ++it) {
                    try {
                        if (V2ParentIsStackPanel((*it)->root, host)) {
                            uint32_t idx = 0;
                            if (host.Children().IndexOf((*it)->root, idx)) host.Children().RemoveAt(idx);
                        }
                    } catch (...) {}
                }
                if (fallbackL1) {
                    bool rollbackConflict = false;
                    for (auto& pr : shifted) if (auto fe = pr.element.get()) {
                        try {
                            if (V2ParentIsStackPanel(fe, fallbackGrid) && wuxc::Grid::GetRow(fe) == pr.written) wuxc::Grid::SetRow(fe, pr.original);
                            else rollbackConflict = true;
                        } catch (...) { rollbackConflict = true; }
                    }
                    for (auto& pr : spanned) if (auto fe = pr.element.get()) {
                        try {
                            if (V2ParentIsStackPanel(fe, fallbackGrid) && wuxc::Grid::GetRowSpan(fe) == pr.written) wuxc::Grid::SetRowSpan(fe, pr.original);
                            else rollbackConflict = true;
                        } catch (...) { rollbackConflict = true; }
                    }
                    for (const auto& rd : insertedDefs) {
                        try {
                            uint32_t idx = 0;
                            if (fallbackGrid.RowDefinitions().IndexOf(rd, idx)) fallbackGrid.RowDefinitions().RemoveAt(idx);
                            else rollbackConflict = true;
                        } catch (...) { rollbackConflict = true; }
                    }
                    if (rollbackConflict) {
                        m_v2L1Tainted = true;
                        LogLine("v2_rows_attach_rollback_conflict");
                    }
                }
                for (auto& r : localRows) {
                    for (auto& st : r->sliders) { if (st) { st->alive = false; CancelV2Slider(st); st->slider = nullptr; } }
                    for (auto& b : r->buttons) { if (b) { b->alive = false; b->button = nullptr; } }
                }
                LogLine("v2_rows_attach_failed hostW=" + std::to_string(hostW));
                return false;
            }
            m_v2Rows = std::move(localRows);
            if (fallbackL1) {
                m_v2L1Fallback = fallbackGrid;
                m_v2L1InsertedDefs = std::move(insertedDefs);
                m_v2L1ShiftedRows = std::move(shifted);
                m_v2L1SpannedRows = std::move(spanned);
                LogLine("v2_l1_fallback_attached rows=" + std::to_string(m_v2Rows.size()) + " insertRow=" + std::to_string(sgRow));
            }
            LogLine("v2_rows_built rows=" + std::to_string(m_v2Rows.size()) +
                    " hostW=" + std::to_string(hostW) +
                    " frameHeight=" + std::to_string(plan.rows.empty() ? 0.0 : plan.rows[0].frameHeightDip) +
                    " nativeStyle=" + (nativeStyle ? "1" : "0") +
                    " nativeSample=" + (haveNative ? "1" : "0") +
                    " palette=engineering_placeholder");
            return true;
        } catch (const winrt::hresult_error& e) {
            LogLineW(L"v2_rows_build_failed hresult: " + std::wstring(e.message()));
        } catch (...) {
            LogLine("v2_rows_build_failed exception");
        }
        for (auto& r : localRows) {
            if (!r) continue;
            for (auto& st : r->sliders) { if (st) { st->alive = false; CancelV2Slider(st); st->slider = nullptr; } }
            for (auto& b : r->buttons) { if (b) { b->alive = false; b->button = nullptr; } }
        }
        return false;
    }

    void UpdateV2RowsStateOnUI(const V2LayoutPlan& plan, const V2Snapshot& snap) {
        for (const auto& pr : plan.rows) {
            std::shared_ptr<V2RowUi> ui;
            for (auto& r : m_v2Rows) {
                if (r && r->provider == pr.provider && r->rowId == pr.rowId) { ui = r; break; }
            }
            if (!ui) continue;
            ui->online = pr.online;
            try { if (ui->root) ui->root.Opacity(pr.online ? 1.0 : 0.5); } catch (...) {}
            const V2SnapshotRow* sr = snap.FindRow(pr.provider, pr.rowId);
            if (!sr) continue;
            for (const auto& pp : pr.items) {
                const V2SnapshotItem* si = nullptr;
                for (const auto& cand : sr->items) {
                    if (cand.slot == pp.slot) { si = &cand; break; }
                }
                if (!si) continue;
                if (pp.kind == V2SnapshotKernel::Slider) {
                    std::shared_ptr<V2SliderUi> st;
                    for (auto& cand : ui->sliders) {
                        if (cand && cand->slot == pp.slot) { st = cand; break; }
                    }
                    if (!st || !st->alive) continue;
                    st->online = pr.online;
                    st->stateEnabled = si->slider.state.enabled;
                    st->effective = pp.enabled;
                    st->unit = si->slider.props.unit;
                    st->layoutRev = pr.layoutRev;
                    st->leaseEpoch = pr.leaseEpoch;
                    st->hubInstanceId = snap.hubInstanceId;
                    st->minMilli = si->slider.props.minMilli;
                    st->maxMilli = si->slider.props.maxMilli;
                    st->stepMilli = si->slider.props.stepMilli;
                    st->valueMilli = si->slider.state.valueMilli;
                    if (!pp.enabled && st->interaction != V2SliderUi::Interaction::Idle) CancelV2Slider(st);
                    try {
                        if (st->slider) {
                            st->slider.IsEnabled(pp.enabled);
                            st->slider.Opacity(pp.enabled ? 1.0 : 0.5);
                        }
                        if (st->label) st->label.Opacity(pp.enabled ? 1.0 : 0.5);
                        if (st->valueText) st->valueText.Opacity(pp.enabled ? 0.72 : 0.36);
                    } catch (...) {}
                    bool apply = false;
                    if (st->interaction == V2SliderUi::Interaction::Idle) {
                        apply = true;
                    } else if (st->interaction == V2SliderUi::Interaction::AwaitingResponse) {
                        if (st->valueMilli == st->awaitCommitMilli) {
                            st->interaction = V2SliderUi::Interaction::Idle;
                            st->awaitUntil = 0;
                            apply = true;
                        }
                    }
                    if (apply) {
                        st->localPreview = false;
                        try {
                            if (st->slider) {
                                V2SuppressGuard g(st->suppress);
                                double dv = (double)st->valueMilli / 1000.0;
                                if (st->slider.Value() != dv) st->slider.Value(dv);
                            }
                        } catch (...) {}
                        UpdateV2SliderValueText(st);
                    }
                } else if (pp.kind == V2SnapshotKernel::TextDetail) {
                    for (auto& tu : ui->texts) {
                        if (tu.slot != pp.slot || !tu.block) continue;
                        try {
                            tu.block.Text(V2HStr(si->text.stateText));
                            tu.block.Opacity(pp.enabled ? 0.72 : 0.36);
                        } catch (...) {}
                    }
                } else if (pp.kind == V2SnapshotKernel::ButtonIcon) {
                    std::shared_ptr<V2ButtonUi> bu;
                    for (auto& cand : ui->buttons) {
                        if (cand && cand->slot == pp.slot) { bu = cand; break; }
                    }
                    if (!bu || !bu->alive) continue;
                    bu->enabled = pp.enabled;
                    bu->layoutRev = pr.layoutRev;
                    bu->leaseEpoch = pr.leaseEpoch;
                    bu->hubInstanceId = snap.hubInstanceId;
                    try {
                        if (bu->button) {
                            bu->button.IsEnabled(pp.enabled);
                            bu->button.Opacity(pp.enabled ? 1.0 : 0.5);
                        }
                    } catch (...) {}
                }
            }
        }
    }

    bool BuildV2TilesOnUI(const V2LayoutPlan& plan, const V2Snapshot& snap,
                          wuxc::GridView const& gv, wuxc::ScrollViewer const& sv,
                          wuxc::Grid const& tileHost, double gvW, double gvH) {
        if (!gv || !tileHost || plan.tiles.empty()) return false;
        try {
            wux::ElementTheme theme = wux::ElementTheme::Default;
            try { theme = gv.ActualTheme(); } catch (...) {}
            m_v2TileVisual = MakeV2TileVisual(theme);
            const V2TileVisual& vis = m_v2TileVisual;
            wuxm::FontFamily iconFont(L"Segoe Fluent Icons");
            wuxm::FontFamily uiFont(L"Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
            wuxm::SolidColorBrush transparentBrush(winrt::Windows::UI::Colors::Transparent());

            wuxc::Canvas overlay;
            overlay.Name(L"WinControlBar_V2TileOverlay");
            overlay.HorizontalAlignment(gv.HorizontalAlignment());
            overlay.VerticalAlignment(gv.VerticalAlignment());
            overlay.Margin(gv.Margin());
            overlay.Width(gvW);
            overlay.Height(gvH);
            wuxc::Grid::SetRow(overlay, wuxc::Grid::GetRow(gv));
            wuxc::Grid::SetColumn(overlay, wuxc::Grid::GetColumn(gv));
            wuxc::Grid::SetRowSpan(overlay, wuxc::Grid::GetRowSpan(gv));
            wuxc::Grid::SetColumnSpan(overlay, wuxc::Grid::GetColumnSpan(gv));
            overlay.Background(nullptr);
            if (tileHost != m_outerContentGrid && gvW > 0.0 && gvH > 0.0) {
                wuxm::RectangleGeometry clip;
                clip.Rect({ 0.0f, 0.0f, (float)gvW, (float)gvH });
                overlay.Clip(clip);
            }

            std::vector<std::shared_ptr<V2TileUi>> localTiles;
            for (const auto& pt : plan.tiles) {
                const V2SnapshotTile* st = snap.FindTile(pt.provider, pt.tileId);
                if (!st) continue;
                auto t = std::make_shared<V2TileUi>();
                t->provider = pt.provider;
                t->tileId = pt.tileId;
                t->hubInstanceId = snap.hubInstanceId;
                t->kind = pt.kind;
                t->layoutRev = st->layoutRev;
                t->leaseEpoch = st->leaseEpoch;
                t->col = (int)pt.col;
                t->row = (int)pt.row;
                t->active = pt.active;
                t->alive = true;

                std::wstring pW = V2Widen(pt.provider);
                std::wstring tW = V2Widen(pt.tileId);
                bool split = (pt.kind == V2TileKind::ToggleSplit);
                double arrowW = split ? (std::min)(kV2SplitArrowWidthDip, (std::max)(12.0, pt.widthDip * 0.28)) : 0.0;

                wuxc::Grid root;
                root.Width(pt.widthDip);
                root.Height(pt.heightDip);
                root.HorizontalAlignment(wux::HorizontalAlignment::Left);
                root.VerticalAlignment(wux::VerticalAlignment::Top);
                wuxc::ColumnDefinition cMain;
                cMain.Width(wux::GridLengthHelper::FromValueAndType(1.0, wux::GridUnitType::Star));
                root.ColumnDefinitions().Append(cMain);
                if (split) {
                    wuxc::ColumnDefinition cArrow;
                    cArrow.Width(wux::GridLengthHelper::FromValueAndType(arrowW, wux::GridUnitType::Pixel));
                    root.ColumnDefinitions().Append(cArrow);
                }

                wuxc::Border surface;
                surface.Background(vis.normalBg);
                surface.BorderBrush(vis.normalBorder);
                surface.BorderThickness(wux::ThicknessHelper::FromUniformLength(1));
                surface.CornerRadius(vis.radius);
                surface.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
                surface.VerticalAlignment(wux::VerticalAlignment::Stretch);
                surface.IsHitTestVisible(false);
                wuxc::Grid::SetRow(surface, 0);
                wuxc::Grid::SetColumn(surface, 0);
                wuxc::Grid::SetColumnSpan(surface, split ? 2 : 1);
                root.Children().Append(surface);

                auto styleHitButton = [&](wuxc::Button& btn) {
                    btn.Padding(wux::ThicknessHelper::FromUniformLength(0));
                    btn.Background(transparentBrush);
                    btn.BorderThickness(wux::ThicknessHelper::FromUniformLength(0));
                    btn.CornerRadius(wux::CornerRadiusHelper::FromUniformRadius(4));
                    btn.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
                    btn.VerticalAlignment(wux::VerticalAlignment::Stretch);
                    btn.HorizontalContentAlignment(wux::HorizontalAlignment::Center);
                    btn.VerticalContentAlignment(wux::VerticalAlignment::Center);
                    btn.Foreground(vis.normalFg);
                    wuxc::Grid::SetRow(btn, 0);
                };

                std::wstring mainAid = L"WinControlBar.V2.Tile." + pW + L"." + tW;
                wuxc::Button mainBtn;
                styleHitButton(mainBtn);
                wuxc::Grid::SetColumn(mainBtn, 0);
                wuxc::StackPanel content;
                content.Orientation(wuxc::Orientation::Vertical);
                content.Spacing(2.0);
                content.HorizontalAlignment(wux::HorizontalAlignment::Center);
                content.VerticalAlignment(wux::VerticalAlignment::Center);
                wuxc::FontIcon glyph;
                glyph.FontFamily(iconFont);
                glyph.Glyph(V2HStr(pt.glyph));
                glyph.FontSize(16.0);
                glyph.HorizontalAlignment(wux::HorizontalAlignment::Center);
                glyph.VerticalAlignment(wux::VerticalAlignment::Center);
                glyph.Foreground(vis.normalFg);
                wuxc::TextBlock title;
                title.FontFamily(uiFont);
                title.Text(V2HStr(pt.title));
                title.FontSize(11.0);
                title.TextAlignment(wux::TextAlignment::Center);
                title.HorizontalAlignment(wux::HorizontalAlignment::Center);
                title.TextWrapping(wux::TextWrapping::NoWrap);
                title.TextTrimming(wux::TextTrimming::CharacterEllipsis);
                title.MaxLines(1);
                title.MaxWidth((std::max)(20.0, pt.widthDip - arrowW - 8.0));
                title.Foreground(vis.normalFg);
                content.Children().Append(glyph);
                content.Children().Append(title);
                mainBtn.Content(content);
                wuxa::AutomationProperties::SetAutomationId(mainBtn, winrt::hstring(mainAid));
                wuxa::AutomationProperties::SetName(mainBtn, V2HStr(pt.title));
                t->glyph = glyph;
                t->title = title;
                t->mainButton = mainBtn;
                std::weak_ptr<V2TileUi> weakT = t;
                mainBtn.Click([this, weakT](wf::IInspectable const&, wux::RoutedEventArgs const&) {
                    if (auto tt = weakT.lock()) OnV2TileClick(tt, false);
                });
                root.Children().Append(mainBtn);

                if (split) {
                    wuxc::Button moreBtn;
                    styleHitButton(moreBtn);
                    wuxc::Grid::SetColumn(moreBtn, 1);
                    wuxc::FontIcon chevron;
                    chevron.FontFamily(iconFont);
                    chevron.Glyph(L"\uE70D");
                    chevron.FontSize(11.0);
                    chevron.HorizontalAlignment(wux::HorizontalAlignment::Center);
                    chevron.VerticalAlignment(wux::VerticalAlignment::Center);
                    chevron.Foreground(vis.normalFg);
                    moreBtn.Content(chevron);
                    wuxa::AutomationProperties::SetAutomationId(moreBtn, winrt::hstring(mainAid + L".more"));
                    wuxa::AutomationProperties::SetName(moreBtn, V2HStr(pt.title + " more"));
                    t->moreButton = moreBtn;
                    t->moreGlyph = chevron;
                    moreBtn.Click([this, weakT](wf::IInspectable const&, wux::RoutedEventArgs const&) {
                        if (auto tt = weakT.lock()) OnV2TileClick(tt, true);
                    });
                    root.Children().Append(moreBtn);
                }
                t->surface = surface;
                t->root = root;
                ApplyV2TileActive(t, pt.active);
                wuxc::Canvas::SetLeft(root, pt.xDip);
                wuxc::Canvas::SetTop(root, pt.yDip);
                overlay.Children().Append(root);
                localTiles.push_back(t);
            }
            if (localTiles.empty()) return false;

            uint32_t gvIdx = 0;
            if (tileHost.Children().IndexOf(gv, gvIdx)) tileHost.Children().InsertAt(gvIdx + 1, overlay);
            else tileHost.Children().Append(overlay);

            m_v2TileCanvas = overlay;
            m_v2TileParent = tileHost;
            m_v2TileGv = gv;
            m_v2Tiles = std::move(localTiles);
            if (sv) {
                try {
                    m_v2TrackedScrollViewer = winrt::make_weak(sv);
                    m_v2ViewChangedToken = sv.ViewChanged([this](wf::IInspectable const&, wuxc::ScrollViewerViewChangedEventArgs const&) {
                        SyncV2TilePositionsOnUI();
                    });
                    m_v2HasViewChangedToken = true;
                } catch (...) {}
            }
            {
                std::ostringstream oss;
                oss << "v2_tiles_built count=" << m_v2Tiles.size() << " theme=" << (int)theme
                    << " canvas=" << gvW << "x" << gvH
                    << " style=native_probe_measured_v1";
                LogLine(oss.str());
            }
            SyncV2TilePositionsOnUI();
            return true;
        } catch (const winrt::hresult_error& e) {
            LogLineW(L"v2_tiles_build_failed hresult: " + std::wstring(e.message()));
        } catch (...) {
            LogLine("v2_tiles_build_failed exception");
        }
        return false;
    }

public:
    WinControlBarHook() { g_refCount.fetch_add(1); }
    ~WinControlBarHook() {
        {
            std::lock_guard<std::mutex> lock(g_ccHiddenMutex);
            if (g_onCcHiddenCtx == this) {
                g_onCcHidden = nullptr;
                g_onCcHiddenCtx = nullptr;
            }
        }
        m_stop.store(true);
        g_overlayStop.store(true);
        if (m_v4Renderer) {
            try { m_v4Renderer->ShutdownOnUI(); } catch (...) {}
            m_v4Renderer.reset();
        }
        if (m_v2Client) {
            try { m_v2Client->Stop(); } catch (...) {}
            m_v2Client.reset();
        }
        m_v2Box.reset();
        if (m_watchThread.joinable()) m_watchThread.join();
        g_refCount.fetch_sub(1);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (riid == __uuidof(IUnknown) || riid == __uuidof(IObjectWithSite)) {
            *ppv = static_cast<IObjectWithSite*>(this);
        } else if (riid == __uuidof(IVisualTreeServiceCallback) || riid == __uuidof(IVisualTreeServiceCallback2)) {
            *ppv = static_cast<IVisualTreeServiceCallback2*>(this);
        } else {
            return E_NOINTERFACE;
        }
        AddRef();
        return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return m_refs.fetch_add(1) + 1; }
    ULONG STDMETHODCALLTYPE Release() override {
        ULONG r = m_refs.fetch_sub(1) - 1;
        if (r == 0) delete this;
        return r;
    }

    HRESULT STDMETHODCALLTYPE SetSite(IUnknown* pUnkSite) override {
        try {
            if (!pUnkSite) {
                LogLine("SetSite(nullptr) - shutting down cleanly");
                {
                    std::lock_guard<std::mutex> lock(g_ccHiddenMutex);
                    if (g_onCcHiddenCtx == this) {
                        g_onCcHidden = nullptr;
                        g_onCcHiddenCtx = nullptr;
                    }
                }
                m_stop.store(true);
                HideSoftwareOverlay();
                if (m_v4Timer || m_v4Renderer || m_v4TimerTicket) ShutdownV4OnUI();
                if (m_hasOrigVecChangedToken && m_origItemsSource) {
                    if (auto obs = m_origItemsSource.try_as<wfc::IObservableVector<wf::IInspectable>>()) {
                        try { obs.VectorChanged(m_origVecChangedToken); } catch (...) {}
                    }
                    m_hasOrigVecChangedToken = false;
                }
                if (m_vts && m_advised.exchange(false)) {
                    m_vts->UnadviseVisualTreeChange(this);
                }
                m_vts = nullptr;
                m_diag = nullptr;
                m_site = nullptr;
                return S_OK;
            }
            if (m_stop.load()) return E_UNEXPECTED;

            m_site.copy_from(pUnkSite);
            m_diag = m_site.try_as<IXamlDiagnostics>();
            m_vts = m_site.try_as<IVisualTreeService3>();

            if (m_diag) {
                BSTR initData = nullptr;
                if (SUCCEEDED(m_diag->GetInitializationData(&initData)) && initData) {
                    std::wstring d(initData, SysStringLen(initData));
                    SysFreeString(initData);
                    if (!d.empty()) g_dataDir = d;
                }
            }
            if (g_dataDir.empty()) g_dataDir = GetDefaultDataDir();
            CreateDirectoryW(g_dataDir.c_str(), nullptr);

            m_myEpoch = s_activeHookEpoch.fetch_add(1) + 1;
            LogLineW(L"WinControlBar.Hook v2 (renderer-v2/proto2) attached! PID=" + std::to_wstring(GetCurrentProcessId()) +
                     L" epoch=" + std::to_wstring(m_myEpoch));
            const V2CatalogState& v2cat = LoadV2CatalogOnce();
            LogLine(std::string("v2 Hook catalog gate=") + (v2cat.ok ? "ok" : "rejected_zero_dynamic") +
                    " catalogVersion=" + (v2cat.ok ? v2cat.catalog.catalogVersion : std::string("(none)")) +
                    " catalogHash=" + (v2cat.ok ? v2cat.catalog.hash : std::string("(none)")));

            if (!m_vts || !m_diag) return E_FAIL;

            m_config = LoadHookConfig(g_dataDir + L"\\config.json");
            g_clampEnabled.store(m_config.enabled);
            g_rememberScrollPos.store(m_config.rememberScrollPosition);
            g_v2ProviderRowsEnabled.store(m_config.v2ProviderRowsEnabled);
            g_v2ProviderTilesEnabled.store(m_config.v2ProviderTilesEnabled);
            {
                std::lock_guard<std::mutex> lock(g_ccHiddenMutex);
                g_onCcHiddenCtx = this;
                g_onCcHidden = [](void* ctx) {
                    auto* self = static_cast<WinControlBarHook*>(ctx);
                    if (self->m_stop.load() || self->m_myEpoch != s_activeHookEpoch.load()) return;
                    if (!self->m_dispatcher) return;
                    try {
                        self->m_dispatcher.RunAsync(wuc::CoreDispatcherPriority::Normal, [self]() {
                            self->ResetScrollToTopOnUI();
                        });
                    } catch (...) {}
                };
            }

            HRESULT hr = m_vts->AdviseVisualTreeChange(this);
            if (SUCCEEDED(hr)) {
                m_advised.store(true);
                LogLine("AdviseVisualTreeChange OK");
            } else {
                LogLine("AdviseVisualTreeChange FAILED hr=" + std::to_string(hr));
                return hr;
            }

            EnsureControlCenterSubclassed();
            StartWatcherThread();
            if (m_config.enabled && v2cat.ok) {
                EnsureV2StartedOnUI();
                if (m_dispatcher) EnsureV2TimerOnUI();
            }
            if (m_config.enabled) {
                EnsureV4StartedOnUI();
                if (m_dispatcher) EnsureV4TimerOnUI();
            }
            return S_OK;
        } catch (const winrt::hresult_error& e) {
            LogLineW(L"SetSite hresult_error: " + std::wstring(e.message()));
            return e.code();
        } catch (...) {
            LogLine("SetSite unknown exception");
            return E_FAIL;
        }
    }

    HRESULT STDMETHODCALLTYPE GetSite(REFIID riid, void** ppv) override {
        if (!m_site) return E_FAIL;
        return m_site->QueryInterface(riid, ppv);
    }

    HRESULT STDMETHODCALLTYPE OnVisualTreeChange(
        ParentChildRelation,
        VisualElement element,
        VisualMutationType mutationType) override
    {
        if (m_myEpoch != s_activeHookEpoch.load()) return S_OK;
        try {
            bool interesting = false;
            bool l2Interesting = false;
            {
                std::lock_guard<std::mutex> lock(m_dataMutex);
                if (mutationType == Add) {
                    if (element.Name && element.Name[0] != L'\0') {
                        std::wstring name(element.Name);
                        m_names[element.Handle] = name;
                        if (name == L"TogglesGroup" || name == L"RootGridView" ||
                            name == L"SlidersGroup" || name == L"FooterGrid" ||
                            name == L"QuickActionsPager") {
                            interesting = true;
                            if (!m_isApplying.load() && (name == L"RootGridView" || name == L"TogglesGroup")) {
                                m_configGeneration.fetch_add(1);
                            }
                        }
                    }
                    if (element.Type && wcsstr(element.Type, L"GridViewItem") && !m_initialCaptureDone.load()) {
                        interesting = true;
                    }
                    if (element.Type && (wcsstr(element.Type, L"ToggleSwitch") || wcsstr(element.Type, L"Page"))) {
                        l2Interesting = true;
                    }
                    if (!m_dispatcher && m_diag) {
                        winrt::com_ptr<IInspectable> insp;
                        if (SUCCEEDED(m_diag->GetIInspectableFromHandle(element.Handle, insp.put())) && insp) {
                            if (auto dobj = insp.try_as<wux::DependencyObject>()) {
                                m_dispatcher = dobj.Dispatcher();
                            }
                        }
                    }
                } else if (mutationType == Remove) {
                    m_names.erase(element.Handle);
                }
            }
            if (interesting && !m_isApplying.load()) {
                ScheduleApply(32);
            }
            if (l2Interesting) {
                ScheduleL2HeaderRefresh();
            }
        } catch (...) {}
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE OnElementStateChanged(InstanceHandle, VisualElementState, LPCWSTR) override {
        return S_OK;
    }

private:
    wf::IInspectable GetObj(InstanceHandle h) {
        if (!m_diag || h == 0) return nullptr;
        winrt::com_ptr<IInspectable> raw;
        if (FAILED(m_diag->GetIInspectableFromHandle(h, raw.put())) || !raw) return nullptr;
        wf::IInspectable out{ nullptr };
        winrt::attach_abi(out, raw.detach());
        return out;
    }

    wux::DependencyObject FindNamedElement(const std::wstring& targetName) {
        std::unordered_map<InstanceHandle, std::wstring> names;
        {
            std::lock_guard<std::mutex> lock(m_dataMutex);
            names = m_names;
        }
        for (auto& kv : names) {
            if (kv.second == targetName) {
                if (auto obj = GetObj(kv.first)) {
                    if (auto dobj = obj.try_as<wux::DependencyObject>()) return dobj;
                }
            }
        }
        return nullptr;
    }

    wux::DependencyObject FindDescendantByName(wux::DependencyObject const& root, const std::wstring& name) {
        if (!root) return nullptr;
        if (auto fe = root.try_as<wux::FrameworkElement>()) {
            if (std::wstring(fe.Name()) == name) return root;
        }
        int cnt = wuxm::VisualTreeHelper::GetChildrenCount(root);
        for (int i = 0; i < cnt; ++i) {
            if (auto found = FindDescendantByName(wuxm::VisualTreeHelper::GetChild(root, i), name))
                return found;
        }
        return nullptr;
    }

    void CollectTileInfo(wux::DependencyObject const& node, std::wstring& bestAid,
                         std::wstring& bestTitle, int depth = 0)
    {
        if (!node || depth > 18) return;
        try {
            if (bestAid.empty()) {
                std::wstring aid(wuxa::AutomationProperties::GetAutomationId(node));
                if (!aid.empty() && aid.find(L"QuickAction") != std::wstring::npos) {
                    bestAid = aid;
                }
            }
            if (bestTitle.empty()) {
                std::wstring an(wuxa::AutomationProperties::GetName(node));
                if (!an.empty() && an.find(L"管理 ") == std::wstring::npos) {
                    bestTitle = an;
                }
            }
            if (bestTitle.empty()) {
                if (auto tb = node.try_as<wuxc::TextBlock>()) {
                    std::wstring t(tb.Text());
                    if (!t.empty() && !(t.size() == 1 && t[0] >= 0xE000 && t[0] <= 0xF8FF)) {
                        bestTitle = t;
                    }
                }
            }
            int cnt = wuxm::VisualTreeHelper::GetChildrenCount(node);
            for (int i = 0; i < cnt; ++i) {
                CollectTileInfo(wuxm::VisualTreeHelper::GetChild(node, i), bestAid, bestTitle, depth + 1);
            }
        } catch (...) {}
    }

    void SaveDiscoveredTiles(const std::vector<DiscoveredTile>& tiles) {
        if (tiles.empty()) return;
        std::ostringstream oss;
        oss << "[\r\n";
        for (size_t i = 0; i < tiles.size(); ++i) {
            oss << "  {\"id\":\"" << EscapeJsonUtf8(tiles[i].id)
                << "\",\"title\":\"" << EscapeJsonUtf8(tiles[i].title)
                << "\",\"index\":" << tiles[i].index << "}";
            if (i + 1 < tiles.size()) oss << ",";
            oss << "\r\n";
        }
        oss << "]\r\n";
        std::string json = oss.str();
        if (json == m_lastDiscoveredJson) return;
        m_lastDiscoveredJson = json;

        std::wstring path = g_dataDir + L"\\discovered_tiles.json";
        std::ofstream ofs(path, std::ios::binary | std::ios::trunc);
        if (ofs) {
            ofs << json;
            ofs.flush();
        }
    }

    void UnhookScrollViewer() {
        if (m_hasViewChangedToken) {
            if (auto sv = m_trackedScrollViewer.get()) {
                try { sv.ViewChanged(m_viewChangedToken); } catch (...) {}
            }
            m_hasViewChangedToken = false;
            m_trackedScrollViewer = nullptr;
        }
    }

    void RemoveBrightnessUIOnUI() {
        // Renderer v2: the legacy L1Grid brightness-slider insertion path is
        // disabled. There is nothing plugin-owned to restore here.
        m_shiftedL1Elements.clear();
        m_spannedL1Elements.clear();
        m_brightnessRow = nullptr;
        m_brightnessHost = nullptr;
        m_addedBrightnessRowDef = false;
        m_brightnessInsertedRow = -1;
    }

    // The custom action tiles pick their palette from the host's ActualTheme
    // at build time; ActualThemeChanged schedules ApplyConfigOnUI(), which
    // rebuilds the overlay when m_builtCustomUiTheme no longer matches.
    void UnhookCustomTileThemeOnUI() {
        try {
            if (m_customTileThemeHooked && m_customTileThemeAnchor) {
                m_customTileThemeAnchor.ActualThemeChanged(m_customTileThemeToken);
            }
        } catch (...) {}
        m_customTileThemeHooked = false;
        m_customTileThemeAnchor = nullptr;
        m_customTileThemeToken = {};
    }

    void RemoveCustomUIOnUI() {
        UnhookCustomTileThemeOnUI();
        m_builtCustomUiTheme = -1;
        UnhookScrollViewer();
        if (m_v4Renderer) {
            try { m_v4Renderer->ClearOnUI(); } catch (...) {}
        }
        RemoveV2RowsOnUI();
        RemoveV2TileOverlayOnUI();
        RemoveBrightnessUIOnUI();
        m_v2GridMetricsValid = false;
        m_v2AppliedValid = false;
        m_overlayTileElements.clear();
        try {
            if (m_customOverlayCanvas && m_customOverlayParent) {
                uint32_t idx = 0;
                if (m_customOverlayParent.Children().IndexOf(m_customOverlayCanvas, idx)) {
                    m_customOverlayParent.Children().RemoveAt(idx);
                }
            }
        } catch (...) {}
        m_customOverlayCanvas = nullptr;
        m_customOverlayParent = nullptr;

        try {
            if (m_footerHost && m_footerParent) {
                uint32_t idx = 0;
                if (m_footerParent.Children().IndexOf(m_footerHost, idx)) {
                    m_footerParent.Children().RemoveAt(idx);
                }
            }
        } catch (...) {}
        m_footerHost = nullptr;
        m_footerParent = nullptr;
    }

    void UnwrapOuterScrollViewer() {
        try {
            if (m_outerScrollViewer && m_origGvHost && m_outerContentGrid && m_wrappedGv) {
                uint32_t svIdx = 0;
                bool hasSv = m_origGvHost.Children().IndexOf(m_outerScrollViewer, svIdx);
                uint32_t gvIdx = 0;
                if (m_outerContentGrid.Children().IndexOf(m_wrappedGv, gvIdx)) {
                    m_outerContentGrid.Children().RemoveAt(gvIdx);
                }
                m_outerScrollViewer.Content(nullptr);
                if (hasSv) {
                    m_origGvHost.Children().RemoveAt(svIdx);
                }
                if (m_origGvTemplate) {
                    m_wrappedGv.Template(m_origGvTemplate);
                    m_wrappedGv.ApplyTemplate();
                    m_origGvTemplate = nullptr;
                }
                wuxc::Grid::SetRow(m_wrappedGv, m_origGvRow);
                wuxc::Grid::SetColumn(m_wrappedGv, m_origGvCol);
                wuxc::Grid::SetRowSpan(m_wrappedGv, m_origGvRowSpan);
                wuxc::Grid::SetColumnSpan(m_wrappedGv, m_origGvColSpan);
                m_wrappedGv.Margin(m_origGvMargin);
                m_wrappedGv.HorizontalAlignment(m_origGvHAlign);
                m_wrappedGv.VerticalAlignment(m_origGvVAlign);
                if (hasSv && svIdx <= m_origGvHost.Children().Size()) {
                    m_origGvHost.Children().InsertAt(svIdx, m_wrappedGv);
                } else {
                    m_origGvHost.Children().Append(m_wrappedGv);
                }
            }
        } catch (...) {}
        m_outerScrollViewer = nullptr;
        m_outerContentGrid = nullptr;
        m_origGvHost = nullptr;
        m_wrappedGv = nullptr;
    }

    void RemoveNamedChildrenFromGrid(wuxc::Grid const& grid, const wchar_t* targetName) {
        if (!grid) return;
        try {
            auto children = grid.Children();
            for (int i = (int)children.Size() - 1; i >= 0; --i) {
                if (auto fe = children.GetAt((uint32_t)i).try_as<wux::FrameworkElement>()) {
                    if (std::wstring(fe.Name()) == targetName) {
                        children.RemoveAt((uint32_t)i);
                    }
                }
            }
        } catch (...) {}
    }

    bool EnsureOuterScrollWrapper(wuxc::GridView const& gv) {
        try {
            if (m_outerScrollViewer && m_outerContentGrid && m_wrappedGv == gv &&
                wuxm::VisualTreeHelper::GetParent(gv) == m_outerContentGrid &&
                wuxm::VisualTreeHelper::GetParent(m_outerScrollViewer) == m_origGvHost) {
                return true;
            }
            if (m_outerScrollViewer) {
                UnwrapOuterScrollViewer();
            }

            auto parentObj = wuxm::VisualTreeHelper::GetParent(gv);
            auto hostGrid = parentObj ? parentObj.try_as<wuxc::Grid>() : nullptr;
            if (!hostGrid) return false;

            if (std::wstring(hostGrid.Name()) == L"WinControlBar_OuterContentGrid") {
                wux::DependencyObject cur = hostGrid;
                wuxc::ScrollViewer existingSv{ nullptr };
                for (int up = 0; up < 8 && cur; ++up) {
                    cur = wuxm::VisualTreeHelper::GetParent(cur);
                    if (!cur) break;
                    if (auto svCand = cur.try_as<wuxc::ScrollViewer>()) {
                        if (std::wstring(svCand.Name()) == L"WinControlBar_OuterScrollViewer") {
                            existingSv = svCand;
                            break;
                        }
                    }
                }
                if (existingSv) {
                    auto svParent = wuxm::VisualTreeHelper::GetParent(existingSv);
                    m_origGvHost = svParent ? svParent.try_as<wuxc::Grid>() : nullptr;
                    m_outerScrollViewer = existingSv;
                    m_outerContentGrid = hostGrid;
                    m_wrappedGv = gv;

                    RemoveNamedChildrenFromGrid(hostGrid, L"WinControlBar_CustomTilesInPager");
                    if (m_origGvHost) {
                        RemoveNamedChildrenFromGrid(m_origGvHost, L"WinControlBar_CustomTilesInPager");
                    }
                    LogLine("Adopted existing WinControlBar_OuterScrollViewer (prevented double-wrap)");
                    return true;
                }
            }

            uint32_t gvIdx = 0;
            if (!hostGrid.Children().IndexOf(gv, gvIdx)) return false;

            m_origGvHost = hostGrid;
            m_wrappedGv = gv;
            if (!m_origGvTemplate) {
                m_origGvTemplate = gv.Template();
            }

            try {
                auto bareTmpl = wux::Markup::XamlReader::Load(
                    L"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' "
                    L"TargetType='GridView'><ItemsPresenter/></ControlTemplate>")
                    .try_as<wuxc::ControlTemplate>();
                if (bareTmpl) {
                    gv.Template(bareTmpl);
                    gv.ApplyTemplate();
                    LogLine("Stripped inner ScrollViewer from RootGridView via bare ItemsPresenter template");
                }
            } catch (...) {
                LogLine("Failed to apply bare GridView template");
            }

            m_origGvRow = wuxc::Grid::GetRow(gv);
            m_origGvCol = wuxc::Grid::GetColumn(gv);
            m_origGvRowSpan = wuxc::Grid::GetRowSpan(gv);
            m_origGvColSpan = wuxc::Grid::GetColumnSpan(gv);
            m_origGvMargin = gv.Margin();
            m_origGvHAlign = gv.HorizontalAlignment();
            m_origGvVAlign = gv.VerticalAlignment();

            wuxc::ScrollViewer outerSv;
            outerSv.Name(L"WinControlBar_OuterScrollViewer");
            wuxc::Grid::SetRow(outerSv, m_origGvRow);
            wuxc::Grid::SetColumn(outerSv, m_origGvCol);
            wuxc::Grid::SetRowSpan(outerSv, m_origGvRowSpan);
            wuxc::Grid::SetColumnSpan(outerSv, m_origGvColSpan);
            outerSv.Margin(m_origGvMargin);
            outerSv.HorizontalAlignment(m_origGvHAlign);
            outerSv.VerticalAlignment(m_origGvVAlign);
            outerSv.Background(wuxm::SolidColorBrush(winrt::Windows::UI::Colors::Transparent()));
            outerSv.HorizontalScrollMode(wuxc::ScrollMode::Disabled);
            outerSv.HorizontalScrollBarVisibility(wuxc::ScrollBarVisibility::Disabled);
            outerSv.VerticalSnapPointsType(wuxc::SnapPointsType::None);
            outerSv.IsVerticalRailEnabled(true);
            outerSv.ZoomMode(wuxc::ZoomMode::Disabled);

            wuxc::Grid contentGrid;
            contentGrid.Name(L"WinControlBar_OuterContentGrid");
            contentGrid.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
            contentGrid.VerticalAlignment(wux::VerticalAlignment::Top);

            hostGrid.Children().RemoveAt(gvIdx);
            wuxc::Grid::SetRow(gv, 0);
            wuxc::Grid::SetColumn(gv, 0);
            wuxc::Grid::SetRowSpan(gv, 1);
            wuxc::Grid::SetColumnSpan(gv, 1);
            gv.Margin(wux::ThicknessHelper::FromUniformLength(0));
            gv.HorizontalAlignment(wux::HorizontalAlignment::Stretch);
            gv.VerticalAlignment(wux::VerticalAlignment::Top);

            contentGrid.Children().Append(gv);
            outerSv.Content(contentGrid);
            hostGrid.Children().InsertAt(gvIdx, outerSv);

            m_outerScrollViewer = outerSv;
            m_outerContentGrid = contentGrid;
            LogLine("Wrapped RootGridView in clean outer ScrollViewer");
            return true;
        } catch (...) {
            LogLine("EnsureOuterScrollWrapper exception");
            return false;
        }
    }

    void RestoreAllOnUI() {
        m_isApplying.store(true);
        try {
            HideSoftwareOverlay();
            RemoveCustomUIOnUI();
            UnwrapOuterScrollViewer();
            auto toggles = FindNamedElement(L"TogglesGroup");
            if (toggles) {
                if (auto gvNode = FindDescendantByName(toggles, L"RootGridView")) {
                    if (auto gv = gvNode.try_as<wuxc::GridView>()) {

                        gv.CanReorderItems(true);
                        gv.CanDragItems(true);
                        gv.AllowDrop(true);
                        if (m_origItemsSource) {
                            gv.ItemsSource(m_origItemsSource);
                            m_lastAppliedAbiList.clear();
                        }
                        uint32_t cnt = gv.Items().Size();
                        for (uint32_t i = 0; i < cnt; ++i) {
                            if (auto c = gv.ContainerFromIndex(i).try_as<wuxc::GridViewItem>()) {
                                c.RenderTransform(nullptr);
                            }
                        }
                        if (auto panel = gv.ItemsPanelRoot().try_as<wuxc::ItemsWrapGrid>()) {
                            panel.Height(std::numeric_limits<double>::quiet_NaN());
                            panel.MaxHeight(std::numeric_limits<double>::infinity());
                        }
                        if (m_savedGridViewHeight) {
                            gv.Height(m_origGridViewHeight);
                            m_savedGridViewHeight = false;
                        }
                        if (auto svNode = FindDescendantByName(gv, L"ScrollViewer")) {
                            if (auto sv = svNode.try_as<wuxc::ScrollViewer>()) {
                                sv.VerticalScrollMode(wuxc::ScrollMode::Enabled);
                                sv.VerticalScrollBarVisibility(wuxc::ScrollBarVisibility::Hidden);
                                sv.VerticalSnapPointsType(wuxc::SnapPointsType::MandatorySingle);
                            }
                        }
                        gv.UpdateLayout();
                    }
                }
                for (auto name : { L"QuickActionsPager", L"PreviousPageSensor", L"NextPageSensor" }) {
                    if (auto el = FindDescendantByName(toggles, name)) {
                        if (auto ui = el.try_as<wux::UIElement>()) {
                            ui.Visibility(wux::Visibility::Visible);
                        }
                    }
                }
            }
            m_builtCustomUiGen = 0;
            m_builtCustomUiTheme = -1;
            UnhookCustomTileThemeOnUI();
            LogLine("RestoreAllOnUI restored native drag + original ItemsSource");
        } catch (const winrt::hresult_error& e) {
            LogLineW(L"RestoreAllOnUI error: " + std::wstring(e.message()));
        } catch (...) {}
        m_isApplying.store(false);
    }

    std::unordered_map<int, ItemMeta> LoadCachedDiscoveredTiles() {
        std::unordered_map<int, ItemMeta> out;
        try {
            std::wstring path = g_dataDir + L"\\discovered_tiles.json";
            std::ifstream ifs(path, std::ios::binary);
            if (!ifs) return out;
            std::string raw((std::istreambuf_iterator<char>(ifs)), std::istreambuf_iterator<char>());
            size_t pos = 0;
            auto extractStr = [&](const std::string& obj, const char* key) -> std::wstring {
                std::string k = std::string("\"") + key + "\":\"";
                size_t p = obj.find(k);
                if (p == std::string::npos) return L"";
                p += k.size();
                size_t e = p;
                std::string val;
                while (e < obj.size() && obj[e] != '"') {
                    if (obj[e] == '\\' && e + 1 < obj.size()) { val.push_back(obj[e + 1]); e += 2; }
                    else { val.push_back(obj[e]); ++e; }
                }
                int wlen = MultiByteToWideChar(CP_UTF8, 0, val.data(), (int)val.size(), nullptr, 0);
                std::wstring w(wlen, L'\0');
                if (wlen > 0) MultiByteToWideChar(CP_UTF8, 0, val.data(), (int)val.size(), w.data(), wlen);
                return w;
            };
            while ((pos = raw.find('{', pos)) != std::string::npos) {
                size_t end = raw.find('}', pos);
                if (end == std::string::npos) break;
                std::string obj = raw.substr(pos, end - pos + 1);
                pos = end + 1;
                std::wstring id = extractStr(obj, "id");
                std::wstring title = extractStr(obj, "title");
                size_t ip = obj.find("\"index\":");
                if (!id.empty() && ip != std::string::npos) {
                    int idx = std::atoi(obj.c_str() + ip + 8);
                    out[idx] = ItemMeta{ id, title.empty() ? id : title };
                }
            }
        } catch (...) {}
        return out;
    }

    void CaptureOriginalItemsAndMeta(wuxc::GridView const& gv) {
        if (!m_origItemsSource) {
            auto src = gv.ItemsSource();
            if (src) {
                if (auto vec = src.try_as<wfc::IVector<wf::IInspectable>>()) {
                    m_origItemsSource = src;

                    if (!m_hasOrigVecChangedToken) {
                        if (auto obs = src.try_as<wfc::IObservableVector<wf::IInspectable>>()) {
                            m_origVecChangedToken = obs.VectorChanged(
                                [this](wfc::IObservableVector<wf::IInspectable> const&, wfc::IVectorChangedEventArgs const&) {
                                    m_initialCaptureDone.store(false);
                                    ScheduleApply(60);
                                });
                            m_hasOrigVecChangedToken = true;
                        }
                    }
                    LogLine("Captured original ItemsSource (" + std::to_string(vec.Size()) + " items)");
                }
            }
        }

        if (m_origItemsSource) {
            if (auto vec = m_origItemsSource.try_as<wfc::IVector<wf::IInspectable>>()) {
                uint32_t sz = vec.Size();
                m_origItems.clear();
                m_origItems.reserve(sz);
                for (uint32_t i = 0; i < sz; ++i) {
                    m_origItems.push_back(vec.GetAt(i));
                }
            }
        }

        uint32_t n = gv.Items().Size();
        for (uint32_t i = 0; i < n; ++i) {
            auto item = gv.Items().GetAt(i);
            if (!item) continue;
            void* key = winrt::get_abi(item);
            if (m_itemMetaMap.count(key)) continue;

            auto cont = gv.ContainerFromIndex(i).try_as<wuxc::GridViewItem>();
            if (!cont) continue;
            std::wstring aid, title;
            CollectTileInfo(cont, aid, title);
            if (!aid.empty() || !title.empty()) {
                m_itemMetaMap[key] = ItemMeta{ aid.empty() ? title : aid, title.empty() ? aid : title };
            }
        }

        if (!m_origItems.empty() && m_itemMetaMap.size() < m_origItems.size()) {
            auto cached = LoadCachedDiscoveredTiles();
            if (cached.size() == m_origItems.size()) {
                int filled = 0;
                for (size_t i = 0; i < m_origItems.size(); ++i) {
                    void* key = winrt::get_abi(m_origItems[i]);
                    if (!m_itemMetaMap.count(key)) {
                        auto cit = cached.find((int)i);
                        if (cit != cached.end()) {
                            m_itemMetaMap[key] = cit->second;
                            ++filled;
                        }
                    }
                }
                if (filled > 0) {
                    LogLine("Filled " + std::to_string(filled) + " virtualized tile(s) from discovered_tiles.json cache");
                }
            }
        }
    }

    void MeasureGridMetrics(wuxc::GridView const& gv, wuxc::ScrollViewer const& sv,
                            double& baseX, double& baseY,
                            double& strideX, double& strideY, int& cols)
    {
        baseX = 0.0;
        baseY = 0.0;
        strideX = 108.0;
        strideY = 96.0;
        cols = 3;
        try {
            auto panel = gv.ItemsPanelRoot().try_as<wuxc::ItemsWrapGrid>();
            if (!panel) return;
            panel.CacheLength(2.0);

            auto c0 = gv.ContainerFromIndex(0).try_as<wuxc::GridViewItem>();
            if (!c0) return;

            auto oldT0 = c0.RenderTransform();
            c0.RenderTransform(nullptr);
            auto p0Gv = c0.TransformToVisual(gv).TransformPoint({ 0, 0 });
            double sx = sv ? sv.HorizontalOffset() : 0.0;
            double sy = sv ? sv.VerticalOffset() : 0.0;
            baseX = p0Gv.X + sx;
            baseY = p0Gv.Y + sy;

            if (gv.Items().Size() > 1) {
                if (auto c1 = gv.ContainerFromIndex(1).try_as<wuxc::GridViewItem>()) {
                    auto oldT1 = c1.RenderTransform();
                    c1.RenderTransform(nullptr);
                    auto p1Gv = c1.TransformToVisual(gv).TransformPoint({ 0, 0 });
                    if (p1Gv.X - p0Gv.X > 40.0) {
                        strideX = p1Gv.X - p0Gv.X;
                        double pw = panel.ActualWidth();
                        if (pw > strideX) {
                            int detectedCols = (int)std::round(pw / strideX);
                            if (detectedCols >= 2 && detectedCols <= 6) cols = detectedCols;
                        }
                    }
                    c1.RenderTransform(oldT1);
                }
            }

            if (gv.Items().Size() > (uint32_t)cols) {
                if (auto cRow = gv.ContainerFromIndex((uint32_t)cols).try_as<wuxc::GridViewItem>()) {
                    auto oldTR = cRow.RenderTransform();
                    cRow.RenderTransform(nullptr);
                    auto pRGv = cRow.TransformToVisual(gv).TransformPoint({ 0, 0 });
                    if (pRGv.Y - p0Gv.Y > 40.0) {
                        strideY = pRGv.Y - p0Gv.Y;
                    }
                    cRow.RenderTransform(oldTR);
                }
            }
            c0.RenderTransform(oldT0);
        } catch (...) {}
    }

    void SyncOverlayTilePositions() {
        try {
            if (!m_customOverlayCanvas || m_overlayTileElements.empty()) return;

            double sx = 0.0, sy = 0.0;
            if (!m_outerContentGrid || m_customOverlayParent != m_outerContentGrid) {
                auto sv = m_trackedScrollViewer.get();
                sx = sv ? sv.HorizontalOffset() : 0.0;
                sy = sv ? sv.VerticalOffset() : 0.0;
            }

            for (size_t k = 0; k < m_overlayTileElements.size(); ++k) {
                int slot = (k < m_overlayTileSlots.size()) ? m_overlayTileSlots[k] : (m_visibleNativeCount + (int)k);
                int col = slot % m_cols;
                int row = slot / m_cols;
                double x = m_baseContentX + col * m_strideX - sx;
                double y = m_baseContentY + row * m_strideY - sy;
                wuxc::Canvas::SetLeft(m_overlayTileElements[k], x);
                wuxc::Canvas::SetTop(m_overlayTileElements[k], y);
            }
        } catch (...) {}
    }

    struct NativeTileStyle {
        bool valid = false;
        wuxm::Brush bg{ nullptr };
        wuxm::Brush borderBrush{ nullptr };
        wuxm::Brush fg{ nullptr };
        wux::Thickness borderThickness{};
        wux::CornerRadius cornerRadius{};
    };

    wuxp::ToggleButton FindUncheckedToggleButton(wux::DependencyObject const& node, int depth = 0) {
        if (!node || depth > 14) return nullptr;
        if (auto tb = node.try_as<wuxp::ToggleButton>()) {
            auto chk = tb.IsChecked();
            if (!chk || !chk.Value()) return tb;
        }
        int cnt = wuxm::VisualTreeHelper::GetChildrenCount(node);
        for (int i = 0; i < cnt; ++i) {
            if (auto found = FindUncheckedToggleButton(wuxm::VisualTreeHelper::GetChild(node, i), depth + 1))
                return found;
        }
        return nullptr;
    }

    wuxc::Button FindAnyNativeButton(wux::DependencyObject const& node, int depth = 0) {
        if (!node || depth > 14) return nullptr;
        if (auto b = node.try_as<wuxc::Button>()) {
            if (b.ActualWidth() >= 60) return b;
        }
        int cnt = wuxm::VisualTreeHelper::GetChildrenCount(node);
        for (int i = 0; i < cnt; ++i) {
            if (auto found = FindAnyNativeButton(wuxm::VisualTreeHelper::GetChild(node, i), depth + 1))
                return found;
        }
        return nullptr;
    }

    NativeTileStyle SampleNativeUncheckedStyle(wuxc::GridView const& gv) {
        NativeTileStyle st;
        try {
            uint32_t n = gv.Items().Size();
            for (uint32_t i = 0; i < n; ++i) {
                auto cont = gv.ContainerFromIndex(i).try_as<wuxc::GridViewItem>();
                if (!cont) continue;
                wuxp::ButtonBase btn{ nullptr };
                if (auto tb = FindUncheckedToggleButton(cont)) btn = tb;
                else if (auto b = FindAnyNativeButton(cont)) btn = b;
                if (!btn) continue;

                wuxm::Brush bg = btn.Background();
                wuxm::Brush bb = btn.BorderBrush();
                wux::Thickness bt = btn.BorderThickness();
                wux::CornerRadius cr = btn.CornerRadius();
                wuxm::Brush fg = btn.Foreground();

                if (auto cp = FindDescendantByName(btn, L"ContentPresenter")) {
                    if (auto cpCtrl = cp.try_as<wuxc::ContentPresenter>()) {
                        if (cpCtrl.Background()) bg = cpCtrl.Background();
                        if (cpCtrl.BorderBrush()) bb = cpCtrl.BorderBrush();
                        cr = cpCtrl.CornerRadius();
                    }
                }
                if (auto scb = bg.try_as<wuxm::SolidColorBrush>()) {
                    auto c = scb.Color();
                    char logBuf[128];
                    sprintf_s(logBuf, "Sampled native unchecked tile[%u]: bg=ARGB(%u,%u,%u,%u)",
                              i, c.A, c.R, c.G, c.B);
                    LogLine(logBuf);
                    if (c.A == 0) continue;
                }
                st.valid = true;
                st.bg = bg;
                st.borderBrush = bb;
                st.borderThickness = bt;
                st.cornerRadius = cr;
                st.fg = fg;
                return st;
            }
        } catch (...) {}

        st.valid = true;
        st.bg = wuxm::SolidColorBrush(winrt::Windows::UI::ColorHelper::FromArgb(0x0F, 0xFF, 0xFF, 0xFF));
        wuxm::Brush elevBorder{ nullptr };
        try {
            auto res = wux::Application::Current().Resources();
            if (res.HasKey(winrt::box_value(L"ControlElevationBorderBrush"))) {
                elevBorder = res.Lookup(winrt::box_value(L"ControlElevationBorderBrush")).try_as<wuxm::Brush>();
            }
        } catch (...) {}
        st.borderBrush = elevBorder
            ? elevBorder
            : wuxm::SolidColorBrush(winrt::Windows::UI::ColorHelper::FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
        st.borderThickness = wux::ThicknessHelper::FromUniformLength(1);
        st.cornerRadius = wux::CornerRadiusHelper::FromUniformRadius(4);
        st.fg = wuxm::SolidColorBrush(winrt::Windows::UI::Colors::White());
        LogLine(elevBorder
            ? "Applied native surface + ControlElevationBorderBrush"
            : "Applied native surface + fallback crisp border ARGB(42,255,255,255)");
        return st;
    }

    void SetPagerNumberOfPages(wux::DependencyObject const& pagerObj, int realPages) {
        if (!pagerObj || !m_vts || !m_diag) return;
        if (realPages < 1) realPages = 1;
        try {
            InstanceHandle pagerHandle = 0;
            wf::IInspectable pagerInsp = pagerObj;
            HRESULT hr = m_diag->RegisterInstance(reinterpret_cast<IInspectable*>(winrt::get_abi(pagerInsp)), &pagerHandle);
            if (FAILED(hr) || !pagerHandle) return;

            unsigned int srcCount = 0;
            PropertyChainSource* sources = nullptr;
            unsigned int propCount = 0;
            PropertyChainValue* props = nullptr;
            hr = m_vts->GetPropertyValuesChain(pagerHandle, &srcCount, &sources, &propCount, &props);
            if (FAILED(hr)) return;

            unsigned int numPagesIdx = 0;
            bool found = false;
            std::wstring curVal;
            for (unsigned int i = 0; i < propCount; ++i) {
                if (props[i].PropertyName && wcscmp(props[i].PropertyName, L"NumberOfPages") == 0) {
                    numPagesIdx = props[i].Index;
                    if (props[i].Value) curVal = props[i].Value;
                    found = true;
                    break;
                }
            }
            if (sources) {
                for (unsigned int i = 0; i < srcCount; ++i) {
                    if (sources[i].TargetType) SysFreeString(sources[i].TargetType);
                    if (sources[i].Name) SysFreeString(sources[i].Name);
                }
                CoTaskMemFree(sources);
            }
            if (props) {
                for (unsigned int i = 0; i < propCount; ++i) {
                    if (props[i].Type) SysFreeString(props[i].Type);
                    if (props[i].DeclaringType) SysFreeString(props[i].DeclaringType);
                    if (props[i].ValueType) SysFreeString(props[i].ValueType);
                    if (props[i].ItemType) SysFreeString(props[i].ItemType);
                    if (props[i].Value) SysFreeString(props[i].Value);
                    if (props[i].PropertyName) SysFreeString(props[i].PropertyName);
                }
                CoTaskMemFree(props);
            }

            if (!found) {
                LogLine("SetPagerNumberOfPages: NumberOfPages property not found in chain");
                return;
            }
            std::wstring targetStr = std::to_wstring(realPages);
            if (curVal == targetStr) return;

            wf::IInspectable boxedVal = winrt::box_value(static_cast<int32_t>(realPages));
            InstanceHandle valHandle = 0;
            hr = m_diag->RegisterInstance(reinterpret_cast<IInspectable*>(winrt::get_abi(boxedVal)), &valHandle);
            if (SUCCEEDED(hr) && valHandle) {
                hr = m_vts->SetProperty(pagerHandle, valHandle, numPagesIdx);
                LogLineW(L"SetPagerNumberOfPages: " + curVal + L" -> " + targetStr +
                         L" (hr=" + std::to_wstring((int)hr) + L")");
            }
        } catch (...) {
            LogLine("SetPagerNumberOfPages: exception");
        }
    }

    static bool FileExistsW(const std::wstring& path) {
        if (path.empty()) return false;
        DWORD attr = GetFileAttributesW(path.c_str());
        return attr != INVALID_FILE_ATTRIBUTES && !(attr & FILE_ATTRIBUTE_DIRECTORY);
    }

    static std::wstring ResolveCustomIconPath(const CustomActionConfig& act, wux::ElementTheme theme) {
        bool isLight = (theme == wux::ElementTheme::Light);
        const std::wstring& preferred = isLight ? act.iconLightPath : act.iconDarkPath;
        const std::wstring& fallback  = isLight ? act.iconDarkPath  : act.iconLightPath;
        if (FileExistsW(preferred)) return preferred;
        if (FileExistsW(fallback)) return fallback;
        return L"";
    }

    static std::wstring PathToFileUri(const std::wstring& path) {
        std::wstring norm = path;
        for (auto& ch : norm) {
            if (ch == L'\\') ch = L'/';
        }
        return L"file:///" + norm;
    }

    static wux::UIElement CreateCustomIconVisual(
        const CustomActionConfig& act,
        wux::FrameworkElement const& themeAnchor,
        double size,
        wuxm::Brush const& fallbackFg)
    {
        std::wstring initPath = ResolveCustomIconPath(act, themeAnchor.ActualTheme());
        if (!initPath.empty()) {
            try {
                wuxc::Image img;
                img.Width(size);
                img.Height(size);
                img.Stretch(wuxm::Stretch::Uniform);
                img.HorizontalAlignment(wux::HorizontalAlignment::Center);
                img.VerticalAlignment(wux::VerticalAlignment::Center);
                img.Source(wuxm::Imaging::BitmapImage(wf::Uri(PathToFileUri(initPath))));

                auto weakImg = winrt::make_weak(img);
                CustomActionConfig actCopy = act;
                themeAnchor.ActualThemeChanged([weakImg, actCopy](wux::FrameworkElement const& sender, wf::IInspectable const&) {
                    auto imgObj = weakImg.get();
                    if (!imgObj) return;
                    std::wstring p = ResolveCustomIconPath(actCopy, sender.ActualTheme());
                    if (!p.empty()) {
                        try {
                            imgObj.Source(wuxm::Imaging::BitmapImage(wf::Uri(PathToFileUri(p))));
                        } catch (...) {}
                    }
                });
                return img;
            } catch (...) {}
        }

        wuxc::FontIcon icon;
        icon.FontFamily(wuxm::FontFamily(L"Segoe Fluent Icons"));
        icon.Glyph(act.glyph.empty() ? L"\uE722" : act.glyph);
        icon.FontSize(size);
        if (fallbackFg) icon.Foreground(fallbackFg);
        icon.HorizontalAlignment(wux::HorizontalAlignment::Center);
        icon.VerticalAlignment(wux::VerticalAlignment::Center);
        return icon;
    }

    void BuildCustomTilesInPagerUI(wuxc::GridView const& gv,
                                   wuxc::ScrollViewer const& sv,
                                   const std::vector<CustomActionConfig>& tileActions)
    {
        if (tileActions.empty()) return;
        auto parentObj = wuxm::VisualTreeHelper::GetParent(gv);
        auto hostGrid = parentObj ? parentObj.try_as<wuxc::Grid>() : nullptr;
        if (!hostGrid) return;

        RemoveNamedChildrenFromGrid(hostGrid, L"WinControlBar_CustomTilesInPager");
        if (m_origGvHost && m_origGvHost != hostGrid) {
            RemoveNamedChildrenFromGrid(m_origGvHost, L"WinControlBar_CustomTilesInPager");
        }

        wuxc::Canvas overlay;
        overlay.Name(L"WinControlBar_CustomTilesInPager");
        overlay.HorizontalAlignment(gv.HorizontalAlignment());
        overlay.VerticalAlignment(gv.VerticalAlignment());
        overlay.Margin(gv.Margin());
        double gvW = gv.ActualWidth();
        double gvH = std::isnan(gv.Height()) ? gv.ActualHeight() : gv.Height();
        if (gvW > 0) overlay.Width(gvW);
        if (gvH > 0) overlay.Height(gvH);
        wuxc::Grid::SetRow(overlay, wuxc::Grid::GetRow(gv));
        wuxc::Grid::SetColumn(overlay, wuxc::Grid::GetColumn(gv));
        wuxc::Grid::SetRowSpan(overlay, wuxc::Grid::GetRowSpan(gv));
        wuxc::Grid::SetColumnSpan(overlay, wuxc::Grid::GetColumnSpan(gv));
        overlay.Background(nullptr);

        if (hostGrid != m_outerContentGrid && gvW > 0 && gvH > 0) {
            wuxm::RectangleGeometry clip;
            clip.Rect({ 0.0f, 0.0f, (float)gvW, (float)gvH });
            overlay.Clip(clip);
        }

        double tileW = 96.0;
        double tileH = 88.0;
        if (auto c0 = gv.ContainerFromIndex(0).try_as<wuxc::GridViewItem>()) {
            if (c0.ActualWidth() > 40) tileW = c0.ActualWidth();
            if (c0.ActualHeight() > 40) tileH = c0.ActualHeight();
        }

        wuxm::FontFamily uiFont(L"Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");

        // The overlay draws with explicit brushes, so pick them from the host's
        // ActualTheme instead of hard-coding the dark palette (white glyphs
        // were nearly invisible on a Light Control Center card).
        int tileTheme = static_cast<int>(wux::ElementTheme::Dark);
        try { tileTheme = static_cast<int>(hostGrid.ActualTheme()); } catch (...) {}
        const bool lightTheme = (tileTheme == static_cast<int>(wux::ElementTheme::Light));
        const wcb::custom_tile::Palette pal = wcb::custom_tile::PaletteForTheme(lightTheme);
        auto colorOf = [](const wcb::custom_tile::Argb& c) {
            return winrt::Windows::UI::ColorHelper::FromArgb(c.a, c.r, c.g, c.b);
        };

        wuxm::SolidColorBrush bgNormal(colorOf(pal.bg_normal));
        wuxm::SolidColorBrush bgHover(colorOf(pal.bg_hover));
        wuxm::SolidColorBrush bgPress(colorOf(pal.bg_press));

        wuxm::LinearGradientBrush borderGrad;
        borderGrad.StartPoint({ 0.0f, 0.0f });
        borderGrad.EndPoint({ 0.0f, 1.0f });
        wuxm::GradientStop gsTop;
        gsTop.Offset(0.0);
        gsTop.Color(colorOf(pal.border_top));
        wuxm::GradientStop gsBot;
        gsBot.Offset(1.0);
        gsBot.Color(colorOf(pal.border_bottom));
        borderGrad.GradientStops().Append(gsTop);
        borderGrad.GradientStops().Append(gsBot);

        wuxm::SolidColorBrush transparentBrush(winrt::Windows::UI::Colors::Transparent());
        wuxm::SolidColorBrush fgBrush(colorOf(pal.fg));
        m_overlayTileElements.clear();

        for (size_t i = 0; i < tileActions.size(); ++i) {
            const auto act = tileActions[i];

            wuxc::StackPanel tileRoot;
            tileRoot.Width(tileW);
            tileRoot.Height(tileH);
            tileRoot.Spacing(6);
            tileRoot.HorizontalAlignment(wux::HorizontalAlignment::Center);
            tileRoot.VerticalAlignment(wux::VerticalAlignment::Top);

            wuxc::Border surface;
            surface.Width(tileW);
            surface.Height(48);
            surface.CornerRadius(wux::CornerRadiusHelper::FromUniformRadius(4));
            surface.Background(bgNormal);
            surface.BorderBrush(borderGrad);
            surface.BorderThickness(wux::ThicknessHelper::FromUniformLength(1));

            surface.Child(CreateCustomIconVisual(act, surface, 16.0, fgBrush));

            wuxc::Grid hit;
            hit.Width(tileW);
            hit.Height(48);
            hit.Background(transparentBrush);
            hit.ManipulationMode(wux::Input::ManipulationModes::System);
            surface.ManipulationMode(wux::Input::ManipulationModes::System);
            tileRoot.ManipulationMode(wux::Input::ManipulationModes::System);
            hit.Children().Append(surface);
            wuxa::AutomationProperties::SetName(hit, act.title);
            wuxa::AutomationProperties::SetAutomationId(hit, L"WinControlBar.Custom." + act.id);

            struct PressState {
                bool active = false;
                double x = 0.0;
                double y = 0.0;
            };
            auto st = std::make_shared<PressState>();

            hit.PointerEntered([surface, bgHover](wf::IInspectable const&, wux::Input::PointerRoutedEventArgs const&) {
                surface.Background(bgHover);
            });
            hit.PointerExited([surface, bgNormal, st](wf::IInspectable const&, wux::Input::PointerRoutedEventArgs const&) {
                st->active = false;
                surface.Background(bgNormal);
            });
            hit.PointerCanceled([surface, bgNormal, st](wf::IInspectable const&, wux::Input::PointerRoutedEventArgs const&) {
                st->active = false;
                surface.Background(bgNormal);
            });
            hit.PointerCaptureLost([surface, bgNormal, st](wf::IInspectable const&, wux::Input::PointerRoutedEventArgs const&) {
                st->active = false;
                surface.Background(bgNormal);
            });
            hit.PointerPressed([surface, bgPress, st](wf::IInspectable const&, wux::Input::PointerRoutedEventArgs const& e) {
                auto pt = e.GetCurrentPoint(nullptr).Position();
                st->active = true;
                st->x = pt.X;
                st->y = pt.Y;
                surface.Background(bgPress);
            });
            hit.PointerReleased([surface, bgNormal, act, st](wf::IInspectable const&, wux::Input::PointerRoutedEventArgs const& e) {
                bool wasActive = st->active;
                st->active = false;
                surface.Background(bgNormal);
                if (!wasActive) return;
                auto pt = e.GetCurrentPoint(nullptr).Position();
                double dist = std::hypot(pt.X - st->x, pt.Y - st->y);
                if (dist <= 12.0) {
                    ExecuteCustomAction(act);
                }
            });

            wuxc::TextBlock label;
            label.FontFamily(uiFont);
            label.Text(act.title);
            label.FontSize(12);
            label.TextAlignment(wux::TextAlignment::Center);
            label.HorizontalAlignment(wux::HorizontalAlignment::Center);
            label.TextTrimming(wux::TextTrimming::CharacterEllipsis);
            label.MaxLines(1);
            label.Foreground(fgBrush);

            tileRoot.Children().Append(hit);
            tileRoot.Children().Append(label);

            overlay.Children().Append(tileRoot);
            m_overlayTileElements.push_back(tileRoot);
        }

        uint32_t gvIdx = 0;
        if (hostGrid.Children().IndexOf(gv, gvIdx)) {
            hostGrid.Children().InsertAt(gvIdx + 1, overlay);
        } else {
            hostGrid.Children().Append(overlay);
        }

        m_customOverlayCanvas = overlay;
        m_customOverlayParent = hostGrid;

        if (!m_customTileThemeHooked) {
            try {
                m_customTileThemeAnchor = hostGrid;
                m_customTileThemeToken = hostGrid.ActualThemeChanged(
                    [this](wux::FrameworkElement const&, wf::IInspectable const&) {
                        // Theme flipped: ScheduleApply() runs ApplyConfigOnUI(),
                        // which rebuilds the overlay once ActualTheme differs
                        // from m_builtCustomUiTheme.
                        ScheduleApply(16);
                    });
                m_customTileThemeHooked = true;
            } catch (...) {
                m_customTileThemeAnchor = nullptr;
                m_customTileThemeHooked = false;
            }
        }
        LogLine(std::string("custom_tiles_built theme=") + (lightTheme ? "light" : "dark") +
                " count=" + std::to_string(tileActions.size()));

        if (sv) {
            m_trackedScrollViewer = winrt::make_weak(sv);
            m_viewChangedToken = sv.ViewChanged([this](wf::IInspectable const&,
                                                        wuxc::ScrollViewerViewChangedEventArgs const&) {
                SyncOverlayTilePositions();
            });
            m_hasViewChangedToken = true;
        }

        SyncOverlayTilePositions();
    }

    wuxc::Slider FindNativeSlider(wux::DependencyObject const& node, int depth = 0) {
        if (!node || depth > 20) return nullptr;
        // v2: never sample plugin-owned rows/sliders as "native" style or anchors.
        if (V2IsPluginOwnedNode(node)) return nullptr;
        if (auto s = node.try_as<wuxc::Slider>()) return s;
        int cnt = wuxm::VisualTreeHelper::GetChildrenCount(node);
        for (int i = 0; i < cnt; ++i) {
            if (auto found = FindNativeSlider(wuxm::VisualTreeHelper::GetChild(node, i), depth + 1))
                return found;
        }
        return nullptr;
    }

    void BuildBrightnessSliderUI() {
        // Renderer v2: legacy standalone L1 brightness row is disabled. Do not
        // call this from the v2 configuration path.
        const std::wstring& mode = m_config.brightnessMode;
        if (mode.empty() || mode == L"off") {
            HideSoftwareOverlay();
            return;
        }
        if (mode != L"overlay") {
            HideSoftwareOverlay();
        }

        auto sg = FindNamedElement(L"SlidersGroup");
        auto l1Node = FindNamedElement(L"L1Grid");
        auto l1 = l1Node ? l1Node.try_as<wuxc::Grid>() : nullptr;
        if (!sg || !l1) return;

        RemoveNamedChildrenFromGrid(l1, L"WinControlBar_BrightnessSlider");

        auto sgFe = sg.try_as<wux::FrameworkElement>();
        if (!sgFe) return;

        wuxc::Slider nativeSlider = FindNativeSlider(sg);
        wux::Style nativeSliderStyle = nativeSlider ? nativeSlider.Style() : nullptr;

        int initialPct = ReadInitialBrightness(mode);

        double volSliderX = 56.0;
        double volSliderW = 246.0;
        double volIconX   = 24.0;
        try {
            if (nativeSlider && nativeSlider.ActualWidth() > 50.0) {
                auto ptS = nativeSlider.TransformToVisual(l1).TransformPoint({ 0, 0 });
                volSliderX = ptS.X;
                volSliderW = nativeSlider.ActualWidth();
                volIconX   = (std::max)(8.0, volSliderX - 32.0);

                auto sgFeGrid = wuxm::VisualTreeHelper::GetParent(nativeSlider);
                for (int up = 0; up < 3 && sgFeGrid; ++up) {
                    int cnt = wuxm::VisualTreeHelper::GetChildrenCount(sgFeGrid);
                    bool foundIcon = false;
                    for (int i = 0; i < cnt; ++i) {
                        auto ch = wuxm::VisualTreeHelper::GetChild(sgFeGrid, i);
                        if (auto fi = ch.try_as<wuxc::FontIcon>()) {
                            auto ptI = fi.TransformToVisual(l1).TransformPoint({ 0, 0 });
                            if (ptI.X < volSliderX - 4.0) {
                                volIconX = ptI.X;
                                foundIcon = true;
                                break;
                            }
                        }
                    }
                    if (foundIcon) break;
                    sgFeGrid = wuxm::VisualTreeHelper::GetParent(sgFeGrid);
                }
            }
        } catch (...) {}

        wuxc::Grid row;
        row.Name(L"WinControlBar_BrightnessSlider");
        row.Height(42);
        row.Margin(wux::ThicknessHelper::FromLengths(0, 12, 0, -14));
        row.HorizontalAlignment(wux::HorizontalAlignment::Stretch);

        wuxc::FontIcon icon;
        icon.FontFamily(wuxm::FontFamily(L"Segoe Fluent Icons"));
        icon.Glyph(L"\uE706");
        icon.FontSize(16);
        icon.HorizontalAlignment(wux::HorizontalAlignment::Left);
        icon.VerticalAlignment(wux::VerticalAlignment::Center);
        icon.Margin(wux::ThicknessHelper::FromLengths(volIconX, 0, 0, 0));

        wuxc::Slider slider;
        if (nativeSliderStyle) slider.Style(nativeSliderStyle);
        if (nativeSlider) {
            slider.Padding(nativeSlider.Padding());
            slider.Foreground(nativeSlider.Foreground());
        }
        slider.Minimum(mode == L"overlay" ? 10 : (mode == L"gamma" ? 20 : 0));
        slider.Maximum(100);
        slider.Value((double)initialPct);
        slider.Width(volSliderW);
        slider.HorizontalAlignment(wux::HorizontalAlignment::Left);
        slider.VerticalAlignment(wux::VerticalAlignment::Center);
        slider.Margin(wux::ThicknessHelper::FromLengths(volSliderX, 0, 0, 0));
        wuxa::AutomationProperties::SetName(slider, L"亮度");
        std::wstring modeCopy = mode;
        slider.ValueChanged([modeCopy](wf::IInspectable const&, wuxp::RangeBaseValueChangedEventArgs const& e) {
            ApplyBrightnessAsync(modeCopy, (int)std::lround(e.NewValue()));
        });

        row.Children().Append(icon);
        row.Children().Append(slider);

        char bBuf[180];
        sprintf_s(bBuf, "Brightness geometry matched: iconX=%.1f sliderX=%.1f sliderW=%.1f",
                  volIconX, volSliderX, volSliderW);
        LogLine(bBuf);

        int sgRow = wuxc::Grid::GetRow(sgFe);
        if (sgRow < 0) sgRow = 0;

        wuxc::RowDefinition rd;
        rd.Height(wux::GridLengthHelper::Auto());
        if (sgRow <= (int)l1.RowDefinitions().Size()) {
            l1.RowDefinitions().InsertAt((uint32_t)sgRow, rd);
        } else {
            l1.RowDefinitions().Append(rd);
        }
        m_addedBrightnessRowDef = true;
        m_brightnessInsertedRow = sgRow;

        m_shiftedL1Elements.clear();
        m_spannedL1Elements.clear();
        uint32_t childCount = l1.Children().Size();
        for (uint32_t i = 0; i < childCount; ++i) {
            if (auto fe = l1.Children().GetAt(i).try_as<wux::FrameworkElement>()) {
                int r = wuxc::Grid::GetRow(fe);
                int rs = wuxc::Grid::GetRowSpan(fe);
                if (r >= sgRow) {
                    m_shiftedL1Elements.push_back({ winrt::make_weak(fe), r });
                    wuxc::Grid::SetRow(fe, r + 1);
                } else if (rs > 1 && r + rs > sgRow) {
                    m_spannedL1Elements.push_back({ winrt::make_weak(fe), rs });
                    wuxc::Grid::SetRowSpan(fe, rs + 1);
                }
            }
        }

        int colCount = (int)l1.ColumnDefinitions().Size();
        if (colCount > 1) wuxc::Grid::SetColumnSpan(row, colCount);
        wuxc::Grid::SetRow(row, sgRow);
        l1.Children().Append(row);

        m_brightnessRow = row;
        m_brightnessHost = l1;
        LogLineW(L"Brightness slider placed ABOVE Volume (nativeStyle=" +
                 std::wstring(nativeSliderStyle ? L"YES" : L"NO") +
                 L", mode='" + mode + L"', initial=" + std::to_wstring(initialPct) + L")");
    }

    void BuildFooterButtonsUI(const std::vector<CustomActionConfig>& footerActions) {
        if (footerActions.empty()) return;

        auto fgNode = FindNamedElement(L"FooterGrid");
        auto footerGrid = fgNode ? fgNode.try_as<wuxc::Grid>() : nullptr;
        if (!footerGrid) return;

        RemoveNamedChildrenFromGrid(footerGrid, L"WinControlBar_FooterHost");

        wuxm::FontFamily uiFont(L"Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
        wuxm::SolidColorBrush transparentBrush(winrt::Windows::UI::Colors::Transparent());

        double leftOffset = 8.0;
        try {
            double fgW = footerGrid.ActualWidth();
            if (fgW > 40.0) {
                double maxRight = 0.0;
                uint32_t cnt = footerGrid.Children().Size();
                for (uint32_t i = 0; i < cnt; ++i) {
                    auto fe = footerGrid.Children().GetAt(i).try_as<wux::FrameworkElement>();
                    if (!fe || fe.Visibility() != wux::Visibility::Visible) continue;
                    if (std::wstring(fe.Name()) == L"WinControlBar_FooterHost") continue;
                    double w = fe.ActualWidth();
                    if (w < 4.0) continue;
                    auto pt = fe.TransformToVisual(footerGrid).TransformPoint({ 0, 0 });

                    if (pt.X < fgW * 0.50 && (pt.X + w) < fgW * 0.65) {
                        if (pt.X + w > maxRight) maxRight = pt.X + w;
                    }
                }
                if (maxRight > 4.0) {
                    leftOffset = maxRight + 6.0;
                }
            }
        } catch (...) {}

        wuxc::StackPanel sp;
        sp.Name(L"WinControlBar_FooterHost");
        sp.Orientation(wuxc::Orientation::Horizontal);
        sp.Spacing(4);
        sp.Margin(wux::ThicknessHelper::FromLengths(leftOffset, 0, 0, 0));
        sp.VerticalAlignment(wux::VerticalAlignment::Center);
        sp.HorizontalAlignment(wux::HorizontalAlignment::Left);

        char fBuf[120];
        sprintf_s(fBuf, "FooterButtons placed at leftOffset=%.1f (count=%zu)", leftOffset, footerActions.size());
        LogLine(fBuf);

        for (const auto& act : footerActions) {
            wuxc::Button btn;
            btn.Height(36);
            btn.Padding(wux::ThicknessHelper::FromLengths(10, 0, 10, 0));
            btn.CornerRadius(wux::CornerRadiusHelper::FromUniformRadius(4));
            btn.Background(transparentBrush);
            btn.BorderThickness(wux::ThicknessHelper::FromUniformLength(0));
            btn.FontFamily(uiFont);
            wuxa::AutomationProperties::SetName(btn, act.title);
            wuxa::AutomationProperties::SetAutomationId(btn, L"WinControlBar.Footer." + act.id);

            wuxc::StackPanel inner;
            inner.Orientation(wuxc::Orientation::Horizontal);
            inner.Spacing(6);
            inner.VerticalAlignment(wux::VerticalAlignment::Center);

            inner.Children().Append(CreateCustomIconVisual(act, btn, 15.0, nullptr));

            if (!act.title.empty()) {
                wuxc::TextBlock tb;
                tb.FontFamily(uiFont);
                tb.Text(act.title);
                tb.FontSize(12);
                tb.VerticalAlignment(wux::VerticalAlignment::Center);
                inner.Children().Append(tb);
            }

            btn.Content(inner);
            btn.Click([act](wf::IInspectable const&, wux::RoutedEventArgs const&) {
                ExecuteCustomAction(act);
            });
            sp.Children().Append(btn);
        }

        wuxc::Grid::SetColumn(sp, 0);
        int fgCols = (int)footerGrid.ColumnDefinitions().Size();
        if (fgCols > 2) wuxc::Grid::SetColumnSpan(sp, fgCols - 1);
        footerGrid.Children().Append(sp);
        m_footerHost = sp;
        m_footerParent = footerGrid;
    }

    wuxc::ToggleSwitch FindDescendantToggleSwitch(wux::DependencyObject const& node, int depth = 0) {
        if (!node || depth > 16) return nullptr;
        if (auto ts = node.try_as<wuxc::ToggleSwitch>()) return ts;
        int cnt = wuxm::VisualTreeHelper::GetChildrenCount(node);
        for (int i = 0; i < cnt; ++i) {
            if (auto found = FindDescendantToggleSwitch(wuxm::VisualTreeHelper::GetChild(node, i), depth + 1))
                return found;
        }
        return nullptr;
    }

    void ClearToggleSwitchTemplateMinWidth(wux::DependencyObject const& node, int depth = 0) {
        if (!node || depth > 7) return;
        try {
            if (auto fe = node.try_as<wux::FrameworkElement>()) {
                if (fe.MinWidth() > 50.0) fe.MinWidth(0.0);
                std::wstring nm(fe.Name());
                if (nm == L"OffContentPresenter" || nm == L"OnContentPresenter") {
                    fe.Visibility(wux::Visibility::Collapsed);
                }
            }
            if (auto g = node.try_as<wuxc::Grid>()) {
                auto cols = g.ColumnDefinitions();
                for (uint32_t i = 0; i < cols.Size(); ++i) {
                    auto cd = cols.GetAt(i);
                    if (cd.MinWidth() > 50.0) cd.MinWidth(0.0);
                }
            }
            int cnt = wuxm::VisualTreeHelper::GetChildrenCount(node);
            for (int i = 0; i < cnt; ++i) {
                ClearToggleSwitchTemplateMinWidth(wuxm::VisualTreeHelper::GetChild(node, i), depth + 1);
            }
        } catch (...) {}
    }

    void RefreshL2HeaderOnUI() {
        if (m_myEpoch != s_activeHookEpoch.load() || !m_config.enabled) return;
        try {
            auto l2Obj = FindNamedElement(L"L2Frame");
            auto l2Fe = l2Obj ? l2Obj.try_as<wux::FrameworkElement>() : nullptr;
            if (!l2Fe || l2Fe.Visibility() != wux::Visibility::Visible) return;
            double frameW = l2Fe.ActualWidth();
            if (frameW < 50.0) return;

            auto ts = FindDescendantToggleSwitch(l2Obj, 0);
            if (!ts) return;

            ts.MinWidth(0.0);
            ts.Padding(wux::ThicknessHelper::FromUniformLength(0));
            ts.OnContent(winrt::box_value(L""));
            ts.OffContent(winrt::box_value(L""));
            ts.HorizontalAlignment(wux::HorizontalAlignment::Right);
            ClearToggleSwitchTemplateMinWidth(ts, 0);
            ts.InvalidateMeasure();
            ts.InvalidateArrange();
            l2Fe.InvalidateMeasure();
            l2Fe.InvalidateArrange();
            l2Fe.UpdateLayout();

            double tsX = 0.0;
            try {
                auto pt = ts.TransformToVisual(l2Fe).TransformPoint({ 0, 0 });
                tsX = pt.X;
            } catch (...) {}

            char buf[160];
            sprintf_s(buf, "L2HeaderRefresh: frameW=%.1f tsX=%.1f tsW=%.1f",
                      frameW, tsX, ts.ActualWidth());
            LogLine(buf);
        } catch (...) {}
    }

    void ScheduleL2HeaderRefresh() {
        if (!m_dispatcher) return;
        if (m_l2RefreshPending.exchange(true)) return;
        std::thread([this]() {
            Sleep(35);
            if (!m_stop.load() && m_dispatcher) {
                try {
                    m_dispatcher.RunAsync(wuc::CoreDispatcherPriority::Normal, [this]() {
                        RefreshL2HeaderOnUI();
                    });
                } catch (...) {}
            }
            Sleep(110);
            m_l2RefreshPending.store(false);
            if (!m_stop.load() && m_dispatcher) {
                try {
                    m_dispatcher.RunAsync(wuc::CoreDispatcherPriority::Normal, [this]() {
                        RefreshL2HeaderOnUI();
                    });
                } catch (...) {}
            }
        }).detach();
    }

    void EnsureSystemManipulation(wux::DependencyObject const& node, int depth = 0) {
        if (!node || depth > 8) return;
        try {
            if (auto ui = node.try_as<wux::UIElement>()) {
                if (ui.ManipulationMode() != wux::Input::ManipulationModes::System) {
                    ui.ManipulationMode(wux::Input::ManipulationModes::System);
                }
            }
            int cnt = wuxm::VisualTreeHelper::GetChildrenCount(node);
            for (int i = 0; i < cnt; ++i) {
                EnsureSystemManipulation(wuxm::VisualTreeHelper::GetChild(node, i), depth + 1);
            }
        } catch (...) {}
    }

    void ResetScrollToTopOnUI() {
        if (m_myEpoch != s_activeHookEpoch.load()) return;
        if (!m_config.enabled || m_config.rememberScrollPosition) return;
        try {
            if (m_outerScrollViewer && m_outerScrollViewer.VerticalOffset() > 0.5) {
                m_outerScrollViewer.ChangeView(nullptr, 0.0, nullptr, true);
            }
        } catch (...) {}
    }

    void ApplyConfigOnUI() {
        if (m_myEpoch != s_activeHookEpoch.load()) return;
        if (m_isApplying.exchange(true)) return;

        try {
            EnsureControlCenterSubclassed();
            g_clampEnabled.store(m_config.enabled);
            {
                bool rows = m_config.v2ProviderRowsEnabled;
                bool tiles = m_config.v2ProviderTilesEnabled;
                bool changed = (rows != g_v2ProviderRowsEnabled.load()) ||
                               (tiles != g_v2ProviderTilesEnabled.load());
                g_v2ProviderRowsEnabled.store(rows);
                g_v2ProviderTilesEnabled.store(tiles);
                // Only plugin-owned rows/overlay are cleared; next timer tick
                // re-renders the retained authoritative snapshot when enabled.
                if (changed && m_v2HaveSnap) ClearV2OnUI();
            }

            if (!m_config.enabled) {
                if (m_v4Renderer) {
                    try { m_v4Renderer->ShutdownOnUI(); } catch (...) {}
                    m_v4Renderer.reset();
                    LogLine("v4 renderer stopped (config disabled)");
                }
                m_isApplying.store(false);
                RestoreAllOnUI();
                return;
            }

            {
                const V2CatalogState& v2cat = GetV2CatalogState();
                if (v2cat.ok) {
                    EnsureV2TimerOnUI();
                    EnsureV2StartedOnUI();
                }
            }
            EnsureV4StartedOnUI();
            EnsureV4TimerOnUI();

            auto toggles = FindNamedElement(L"TogglesGroup");
            if (!toggles) { m_isApplying.store(false); return; }

            auto gvNode = FindDescendantByName(toggles, L"RootGridView");
            auto gv = gvNode ? gvNode.try_as<wuxc::GridView>() : nullptr;
            if (!gv) { m_isApplying.store(false); return; }

            gv.CanReorderItems(false);
            gv.CanDragItems(false);
            gv.AllowDrop(false);

            CaptureOriginalItemsAndMeta(gv);
            if (!m_origItems.empty() && m_itemMetaMap.size() >= m_origItems.size()) {
                m_initialCaptureDone.store(true);
            }

            std::vector<DiscoveredTile> discovered;
            for (size_t i = 0; i < m_origItems.size(); ++i) {
                auto it = m_itemMetaMap.find(winrt::get_abi(m_origItems[i]));
                if (it != m_itemMetaMap.end()) {
                    discovered.push_back(DiscoveredTile{ it->second.id, it->second.title, (int)i });
                }
            }
            SaveDiscoveredTiles(discovered);

            std::unordered_set<std::wstring> hiddenSet(
                m_config.hiddenTileIds.begin(), m_config.hiddenTileIds.end());

            std::vector<CustomActionConfig> tileActions;
            std::vector<CustomActionConfig> footerActions;
            for (const auto& act : m_config.customActions) {
                if (!act.enabled) continue;
                if (act.placement == L"footer") {
                    if (footerActions.size() < 3) footerActions.push_back(act);
                } else {
                    tileActions.push_back(act);
                }
            }

            std::unordered_map<std::wstring, wf::IInspectable> nativeById;
            for (const auto& vm : m_origItems) {
                auto it = m_itemMetaMap.find(winrt::get_abi(vm));
                if (it != m_itemMetaMap.end()) {
                    nativeById[it->second.id] = vm;
                }
            }
            std::unordered_map<std::wstring, CustomActionConfig> customById;
            for (const auto& act : tileActions) customById[act.id] = act;

            struct UnifiedSlot {
                bool isCustom = false;
                wf::IInspectable nativeVm{ nullptr };
                CustomActionConfig customAct;
            };
            std::vector<UnifiedSlot> unified;
            std::unordered_set<void*> addedNativeAbi;
            std::unordered_set<std::wstring> addedCustomIds;

            auto tryAddNativeVm = [&](wf::IInspectable const& vm) {
                if (!vm) return;
                void* abi = winrt::get_abi(vm);
                if (addedNativeAbi.count(abi)) return;
                auto it = m_itemMetaMap.find(abi);
                if (it != m_itemMetaMap.end()) {
                    if (hiddenSet.count(it->second.id) || hiddenSet.count(it->second.title)) return;
                }
                addedNativeAbi.insert(abi);
                unified.push_back(UnifiedSlot{ false, vm, {} });
            };

            auto tryAddCustomId = [&](const std::wstring& cid) {
                if (addedCustomIds.count(cid)) return;
                auto cit = customById.find(cid);
                if (cit == customById.end()) return;
                addedCustomIds.insert(cid);
                unified.push_back(UnifiedSlot{ true, nullptr, cit->second });
            };

            for (const auto& entry : m_config.tileOrder) {
                if (entry.size() > 7 && entry.compare(0, 7, L"custom:") == 0) {
                    tryAddCustomId(entry.substr(7));
                } else {
                    auto nit = nativeById.find(entry);
                    if (nit != nativeById.end()) tryAddNativeVm(nit->second);
                }
            }

            for (const auto& vm : m_origItems) tryAddNativeVm(vm);
            for (const auto& act : tileActions) tryAddCustomId(act.id);

            std::vector<wf::IInspectable> orderedNative;
            std::vector<void*> wantAbi;
            std::vector<int> nativeUnifiedSlots;
            std::vector<CustomActionConfig> orderedCustomActions;
            std::vector<int> customUnifiedSlots;

            for (int slot = 0; slot < (int)unified.size(); ++slot) {
                if (unified[slot].isCustom) {
                    orderedCustomActions.push_back(unified[slot].customAct);
                    customUnifiedSlots.push_back(slot);
                } else {
                    orderedNative.push_back(unified[slot].nativeVm);
                    wantAbi.push_back(winrt::get_abi(unified[slot].nativeVm));
                    nativeUnifiedSlots.push_back(slot);
                }
            }

            if (!m_origItems.empty() && wantAbi != m_lastAppliedAbiList) {
                auto filtered = winrt::single_threaded_observable_vector<wf::IInspectable>();
                for (const auto& vm : orderedNative) filtered.Append(vm);
                m_filteredSource = filtered;
                gv.ItemsSource(m_filteredSource);
                m_lastAppliedAbiList = std::move(wantAbi);
                LogLine("Applied unified slot order: native=" + std::to_string(orderedNative.size()) +
                        " custom=" + std::to_string(orderedCustomActions.size()) +
                        " knownMeta=" + std::to_string(m_itemMetaMap.size()));
            }

            if (!m_savedGridViewHeight) {
                m_origGridViewHeight = gv.Height();
                m_savedGridViewHeight = true;
            }

            bool wrapped = EnsureOuterScrollWrapper(gv);
            gv.UpdateLayout();

            auto svNode = FindDescendantByName(gv, L"ScrollViewer");
            auto sv = svNode ? svNode.try_as<wuxc::ScrollViewer>() : nullptr;

            double baseX = 0.0, baseY = 0.0, strideX = 108.0, strideY = 96.0;
            int cols = 3;
            MeasureGridMetrics(gv, sv, baseX, baseY, strideX, strideY, cols);
            m_baseContentX = baseX;
            m_baseContentY = baseY;
            m_strideX = strideX;
            m_strideY = strideY;
            m_cols = cols;
            m_visibleNativeCount = (int)gv.Items().Size();
            m_overlayTileSlots = customUnifiedSlots;

            uint32_t realisedN = gv.Items().Size();
            for (uint32_t nIdx = 0; nIdx < realisedN && nIdx < nativeUnifiedSlots.size(); ++nIdx) {
                auto cont = gv.ContainerFromIndex(nIdx).try_as<wuxc::GridViewItem>();
                if (!cont) continue;
                int targetSlot = nativeUnifiedSlots[nIdx];
                int origCol = (int)(nIdx % (uint32_t)cols);
                int origRow = (int)(nIdx / (uint32_t)cols);
                int newCol  = targetSlot % cols;
                int newRow  = targetSlot / cols;
                double dx = (newCol - origCol) * strideX;
                double dy = (newRow - origRow) * strideY;
                if (std::fabs(dx) > 0.5 || std::fabs(dy) > 0.5) {
                    wuxm::TranslateTransform tt;
                    tt.X(dx);
                    tt.Y(dy);
                    cont.RenderTransform(tt);
                } else {
                    cont.RenderTransform(nullptr);
                }
            }

            int maxRows = std::clamp(m_config.maxVisibleRows, 1, 5);
            int totalCombined = (int)unified.size();
            int actualRows = (totalCombined == 0) ? 0 : (totalCombined + cols - 1) / cols;
            int shownRows = (actualRows > maxRows) ? maxRows : actualRows;
            bool fitsOnOnePage = (actualRows <= shownRows);
            double viewportH = (shownRows > 0) ? (shownRows * strideY) : 0.0;
            double exactContentH = (actualRows > 0) ? (actualRows * strideY) : 0.0;

            double panelActualH = 0.0;
            try {
                if (auto panel = gv.ItemsPanelRoot().try_as<wuxc::ItemsWrapGrid>()) {
                    panelActualH = panel.ActualHeight();
                    panel.MinHeight(0.0);
                    panel.Height(exactContentH);
                    panel.MaxHeight(exactContentH);
                    panel.InvalidateMeasure();
                    panel.InvalidateArrange();
                }
                if (wuxm::VisualTreeHelper::GetChildrenCount(gv) > 0) {
                    if (auto ip = wuxm::VisualTreeHelper::GetChild(gv, 0).try_as<wuxc::ItemsPresenter>()) {
                        ip.Padding(wux::ThicknessHelper::FromUniformLength(0));
                        ip.Margin(wux::ThicknessHelper::FromUniformLength(0));
                        ip.MinHeight(0.0);
                        ip.Height(exactContentH);
                        ip.MaxHeight(exactContentH);
                    }
                }
            } catch (...) {}

            if (wrapped && m_outerScrollViewer && m_outerContentGrid) {
                gv.Height(exactContentH);
                m_outerContentGrid.Height(exactContentH);
                m_outerContentGrid.ManipulationMode(wux::Input::ManipulationModes::System);
                gv.ManipulationMode(wux::Input::ManipulationModes::System);

                for (uint32_t i = 0; i < realisedN; ++i) {
                    if (auto cont = gv.ContainerFromIndex(i).try_as<wuxc::GridViewItem>()) {
                        EnsureSystemManipulation(cont, 0);
                    }
                }

                m_outerScrollViewer.Height((totalCombined == 0) ? 0.0 : viewportH);
                m_outerScrollViewer.VerticalSnapPointsType(wuxc::SnapPointsType::None);
                if (fitsOnOnePage) {
                    m_outerScrollViewer.VerticalScrollMode(wuxc::ScrollMode::Disabled);
                    m_outerScrollViewer.VerticalScrollBarVisibility(wuxc::ScrollBarVisibility::Disabled);
                    if (m_outerScrollViewer.VerticalOffset() > 0.5) {
                        m_outerScrollViewer.ChangeView(nullptr, 0.0, nullptr, true);
                    }
                } else {

                    m_outerScrollViewer.VerticalScrollMode(wuxc::ScrollMode::Enabled);
                    m_outerScrollViewer.VerticalScrollBarVisibility(wuxc::ScrollBarVisibility::Hidden);
                }
                gv.UpdateLayout();

                char diagBuf[240];
                sprintf_s(diagBuf, "OuterScrollMetrics: tiles=%d rows=%d/%d extH=%.1f vpH=%.1f contentH=%.1f innerSv=%d fits1=%d",
                          totalCombined, actualRows, shownRows,
                          m_outerScrollViewer.ExtentHeight(), m_outerScrollViewer.ViewportHeight(),
                          exactContentH, sv ? 1 : 0, fitsOnOnePage ? 1 : 0);
                LogLine(diagBuf);
            } else {
                if (totalCombined == 0) {
                    gv.Height(0);
                } else {
                    gv.Height(viewportH);
                }
                gv.UpdateLayout();

                if (sv) {
                    double extH = sv.ExtentHeight();
                    double vpH  = sv.ViewportHeight();

                    sv.VerticalSnapPointsType(wuxc::SnapPointsType::None);
                    if (fitsOnOnePage) {
                        sv.VerticalScrollMode(wuxc::ScrollMode::Disabled);
                        sv.VerticalScrollBarVisibility(wuxc::ScrollBarVisibility::Disabled);
                        if (sv.VerticalOffset() > 0.5) {
                            sv.ChangeView(nullptr, 0.0, nullptr, true);
                        }
                    } else {
                        sv.VerticalScrollMode(wuxc::ScrollMode::Enabled);
                        sv.VerticalScrollBarVisibility(wuxc::ScrollBarVisibility::Hidden);
                    }

                    char diagBuf[240];
                    sprintf_s(diagBuf, "ScrollMetrics: tiles=%d rows=%d/%d extH=%.1f vpH=%.1f pAct=%.1f fits1=%d",
                              totalCombined, actualRows, shownRows, extH, vpH, panelActualH,
                              fitsOnOnePage ? 1 : 0);
                    LogLine(diagBuf);
                }
            }

            if (auto pagerObj = FindDescendantByName(toggles, L"QuickActionsPager")) {
                SetPagerNumberOfPages(pagerObj, 1);
            }
            for (auto name : { L"QuickActionsPager", L"PreviousPageSensor", L"NextPageSensor" }) {
                if (auto el = FindDescendantByName(toggles, name)) {
                    if (auto ui = el.try_as<wux::UIElement>()) {
                        ui.Visibility(wux::Visibility::Collapsed);
                        ui.Opacity(0.0);
                        ui.IsHitTestVisible(false);
                    }
                }
            }

            uint64_t curGen = m_configGeneration.load();
            bool needCustomOverlay = !orderedCustomActions.empty();
            // Renderer v2: brightnessMode no longer inserts a second L1 slider row.
            bool needBrightness = false;
            bool needFooter = !footerActions.empty();
            bool customUiDetached =
                (needCustomOverlay && (!m_customOverlayCanvas || !wuxm::VisualTreeHelper::GetParent(m_customOverlayCanvas))) ||
                (needBrightness && (!m_brightnessRow || !wuxm::VisualTreeHelper::GetParent(m_brightnessRow))) ||
                (needFooter && (!m_footerHost || !wuxm::VisualTreeHelper::GetParent(m_footerHost)));

            int wantCustomTheme = static_cast<int>(wux::ElementTheme::Dark);
            try { wantCustomTheme = static_cast<int>(gv.ActualTheme()); } catch (...) {}
            if (m_builtCustomUiGen != curGen || customUiDetached ||
                m_builtCustomUiTheme != wantCustomTheme) {
                RemoveCustomUIOnUI();
                gv.UpdateLayout();

                BuildCustomTilesInPagerUI(gv, sv, orderedCustomActions);
                BuildFooterButtonsUI(footerActions);
                gv.UpdateLayout();
                m_builtCustomUiGen = curGen;
                m_builtCustomUiTheme = wantCustomTheme;
            } else {

                if (m_customOverlayCanvas) {
                    double gvW = gv.ActualWidth();
                    double gvH = std::isnan(gv.Height()) ? gv.ActualHeight() : gv.Height();
                    if (gvW > 0) m_customOverlayCanvas.Width(gvW);
                    if (gvH > 0) m_customOverlayCanvas.Height(gvH);
                    if (m_customOverlayParent != m_outerContentGrid && gvW > 0 && gvH > 0) {
                        wuxm::RectangleGeometry clip;
                        clip.Rect({ 0.0f, 0.0f, (float)gvW, (float)gvH });
                        m_customOverlayCanvas.Clip(clip);
                    } else {
                        m_customOverlayCanvas.Clip(nullptr);
                    }
                }
                SyncOverlayTilePositions();
            }

            if (m_itemMetaMap.size() < m_origItems.size()) {
                CaptureOriginalItemsAndMeta(gv);
                std::vector<DiscoveredTile> updatedDiscovered;
                for (size_t i = 0; i < m_origItems.size(); ++i) {
                    auto it = m_itemMetaMap.find(winrt::get_abi(m_origItems[i]));
                    if (it != m_itemMetaMap.end()) {
                        updatedDiscovered.push_back(DiscoveredTile{ it->second.id, it->second.title, (int)i });
                    }
                }
                SaveDiscoveredTiles(updatedDiscovered);
                if (!m_origItems.empty() && m_itemMetaMap.size() >= m_origItems.size()) {
                    m_initialCaptureDone.store(true);
                }
            }

            for (auto name : { L"QuickActionsPager", L"PreviousPageSensor", L"NextPageSensor" }) {
                if (auto el = FindDescendantByName(toggles, name)) {
                    if (auto ui = el.try_as<wux::UIElement>()) {
                        ui.Visibility(wux::Visibility::Collapsed);
                        ui.Opacity(0.0);
                        ui.IsHitTestVisible(false);
                    }
                }
            }
            m_v2GridMetricsValid = true;
            ConsumeV2MailboxOnUI();
        } catch (const winrt::hresult_error& e) {
            LogLineW(L"ApplyConfigOnUI hresult_error: " + std::wstring(e.message()));
        } catch (...) {
            LogLine("ApplyConfigOnUI unknown exception");
        }
        m_isApplying.store(false);
    }

    void ScheduleApply(DWORD delayMs = 32) {
        if (!m_dispatcher) return;
        if (m_applyPending.exchange(true)) return;
        std::thread([this, delayMs]() {
            Sleep(delayMs);
            m_applyPending.store(false);
            if (m_stop.load() || !m_dispatcher) return;
            try {
                m_dispatcher.RunAsync(wuc::CoreDispatcherPriority::Normal, [this]() {
                    ApplyConfigOnUI();
                });
            } catch (...) {}
        }).detach();
    }

    bool CheckConfigModified() {
        std::wstring path = g_dataDir + L"\\config.json";
        WIN32_FILE_ATTRIBUTE_DATA fad{};
        if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &fad)) return false;
        if (CompareFileTime(&fad.ftLastWriteTime, &m_lastConfigWrite) != 0) {
            m_lastConfigWrite = fad.ftLastWriteTime;
            return true;
        }
        return false;
    }

    void StartWatcherThread() {
        CheckConfigModified();
        m_watchThread = std::thread([this]() {
            HANDLE hEvent = CreateEventW(nullptr, FALSE, FALSE, L"Local\\WinControlBar_ReloadEvent");
            while (!m_stop.load() && m_myEpoch == s_activeHookEpoch.load()) {
                DWORD w = hEvent ? WaitForSingleObject(hEvent, 1000) : (Sleep(1000), WAIT_TIMEOUT);
                if (m_stop.load() || m_myEpoch != s_activeHookEpoch.load()) break;
                EnsureControlCenterSubclassed();
                bool signaled = (w == WAIT_OBJECT_0);
                if (signaled || CheckConfigModified()) {
                    HookConfig nextConfig;
                    if (!TryLoadHookConfig(g_dataDir + L"\\config.json", nextConfig)) {
                        // A non-atomic/in-progress write or damaged config must
                        // not reset operator choices to defaults. Keep the last
                        // complete valid snapshot and wait for the next change.
                        LogLine("config_reload_rejected kept_last_valid=1");
                        continue;
                    }
                    m_config = std::move(nextConfig);
                    m_configGeneration.fetch_add(1);
                    if (signaled) {
                        m_initialCaptureDone.store(false);
                        m_lastDiscoveredJson.clear();
                    }
                    g_clampEnabled.store(m_config.enabled);
                    g_rememberScrollPos.store(m_config.rememberScrollPosition);
                    LogLineW(L"Reloaded config.json (brightnessMode=" + m_config.brightnessMode +
                             L", orderCount=" + std::to_wstring(m_config.tileOrder.size()) + L")");
                    if (m_dispatcher) {
                        try {
                            m_dispatcher.RunAsync(wuc::CoreDispatcherPriority::Normal, [this]() {
                                ApplyConfigOnUI();
                            });
                        } catch (...) {}
                    }
                }
            }
            if (hEvent) CloseHandle(hEvent);
        });
    }
};

class HookClassFactory : public IClassFactory {
    std::atomic<ULONG> m_refs{ 1 };
public:
    HookClassFactory() { g_refCount.fetch_add(1); }
    ~HookClassFactory() { g_refCount.fetch_sub(1); }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (riid == __uuidof(IUnknown) || riid == __uuidof(IClassFactory)) {
            *ppv = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return m_refs.fetch_add(1) + 1; }
    ULONG STDMETHODCALLTYPE Release() override {
        ULONG r = m_refs.fetch_sub(1) - 1;
        if (r == 0) delete this;
        return r;
    }
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv) override {
        if (pUnkOuter) return CLASS_E_NOAGGREGATION;
        auto* hook = new (std::nothrow) WinControlBarHook();
        if (!hook) return E_OUTOFMEMORY;
        HRESULT hr = hook->QueryInterface(riid, ppv);
        hook->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL fLock) override {
        if (fLock) g_refCount.fetch_add(1);
        else g_refCount.fetch_sub(1);
        return S_OK;
    }
};

extern "C" HRESULT __stdcall DllGetClassObject(REFCLSID rclsid, REFIID riid, void** ppv) {
    if (rclsid == CLSID_WinControlBarHook) {
        auto* cf = new (std::nothrow) HookClassFactory();
        if (!cf) return E_OUTOFMEMORY;
        HRESULT hr = cf->QueryInterface(riid, ppv);
        cf->Release();
        return hr;
    }
    return CLASS_E_CLASSNOTAVAILABLE;
}

extern "C" HRESULT __stdcall DllCanUnloadNow() {
    return (g_refCount.load() == 0) ? S_OK : S_FALSE;
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) DisableThreadLibraryCalls(hModule);
    return TRUE;
}
