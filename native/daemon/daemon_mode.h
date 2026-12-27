#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <shellapi.h>

#include <cstdio>
#include <cwchar>
#include <string>

#include "common/mental_config_reader.h"
#include "resources/resource.h"

namespace kmental::daemon {

constexpr int kHotKeyId = 1;
constexpr UINT kTrayIconId = 1;
constexpr UINT kTrayCallbackMsg = WM_APP + 1;
constexpr UINT kMenuHotkeyConflict = 2000;
constexpr UINT kMenuCapture = 2001;
constexpr UINT kMenuOpenApp = 2002;
constexpr UINT kMenuStop = 2003;

struct DaemonState {
    std::wstring dataDirOverride;
    std::wstring windowTitle;
    std::wstring mutexName;
    std::string activeHotkey = "Ctrl+Alt+M";
    bool showTrayIcon = true;
    bool hotkeyRegistered = false;
    bool isTurkish = false;
    bool trayAdded = false;
    UINT taskbarCreatedMsg = 0;
    HICON trayIcon = nullptr;
};

inline DaemonState& State() {
    static DaemonState s;
    return s;
}

inline void BuildInstanceNames(const std::wstring& dataDirOverride, std::wstring& outMutex, std::wstring& outTitle) {
    if (dataDirOverride.empty()) {
        outMutex = L"Local\\KerkenezMental.Daemon.Singleton";
        outTitle = L"KerkenezMentalDaemonMsgWnd";
    } else {
        uint32_t h = config::Fnv1a32(dataDirOverride);
        wchar_t suffix[16] = {};
        std::swprintf(suffix, 16, L"_%08X", h);
        outMutex = std::wstring(L"Local\\KerkenezMental.Daemon.Singleton") + suffix;
        outTitle = std::wstring(L"KerkenezMentalDaemonMsgWnd") + suffix;
    }
}

inline bool IsDaemonWindowRunning(const std::wstring& dataDirOverride) {
    std::wstring mutexName, title;
    BuildInstanceNames(dataDirOverride, mutexName, title);
    return FindWindowW(L"KerkenezMentalDaemonMsgClass", title.c_str()) != nullptr;
}

inline void SpawnSelf(const wchar_t* modeArg, const std::wstring& dataDirOverride) {
    wchar_t selfPath[MAX_PATH] = {};
    DWORD len = GetModuleFileNameW(nullptr, selfPath, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) return;

    std::wstring cmdLine = std::wstring(L"\"") + selfPath + L"\"";
    if (modeArg && modeArg[0] != L'\0') {
        cmdLine += L" ";
        cmdLine += modeArg;
    }
    if (!dataDirOverride.empty()) {
        cmdLine += L" --data-dir \"" + dataDirOverride + L"\"";
    }

    std::wstring exeDir = config::GetExecutableDirectory();
    STARTUPINFOW si = {};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi = {};
    if (CreateProcessW(selfPath, cmdLine.data(), nullptr, nullptr, FALSE, 0, nullptr, exeDir.c_str(), &si, &pi)) {
        AllowSetForegroundWindow(pi.dwProcessId);
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
}

inline void LaunchOverlay() { SpawnSelf(L"--overlay", State().dataDirOverride); }
inline void LaunchMainApp() { SpawnSelf(nullptr, State().dataDirOverride); }

inline void AddTrayIcon(HWND hwnd) {
    auto& st = State();
    if (!st.showTrayIcon || st.trayAdded) return;

    if (!st.trayIcon) {
        int cx = GetSystemMetrics(SM_CXSMICON);
        int cy = GetSystemMetrics(SM_CYSMICON);
        st.trayIcon = static_cast<HICON>(LoadImageW(
            GetModuleHandleW(nullptr), MAKEINTRESOURCEW(IDI_APP_ICON), IMAGE_ICON, cx, cy, LR_DEFAULTCOLOR));
    }

    NOTIFYICONDATAW nid = {};
    nid.cbSize = sizeof(nid);
    nid.hWnd = hwnd;
    nid.uID = kTrayIconId;
    nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
    nid.uCallbackMessage = kTrayCallbackMsg;
    nid.hIcon = st.trayIcon;
    const wchar_t* tip = st.hotkeyRegistered
        ? L"Kerkenez Mental"
        : (st.isTurkish ? L"Kerkenez Mental (Kısayol meşgul)" : L"Kerkenez Mental (Hotkey busy)");
    std::wcsncpy(nid.szTip, tip, ARRAYSIZE(nid.szTip) - 1);

    if (Shell_NotifyIconW(NIM_ADD, &nid)) st.trayAdded = true;
}

inline void RemoveTrayIcon(HWND hwnd) {
    auto& st = State();
    if (!st.trayAdded) return;
    NOTIFYICONDATAW nid = {};
    nid.cbSize = sizeof(nid);
    nid.hWnd = hwnd;
    nid.uID = kTrayIconId;
    Shell_NotifyIconW(NIM_DELETE, &nid);
    st.trayAdded = false;
}

inline void ShowTrayContextMenu(HWND hwnd) {
    auto& st = State();
    HMENU menu = CreatePopupMenu();
    if (!menu) return;

    std::wstring hkW = config::Utf8ToWide(st.activeHotkey.data(), st.activeHotkey.size());
    if (!st.hotkeyRegistered) {
        std::wstring conflictLabel = st.isTurkish
            ? (L"Kısayol meşgul: " + hkW)
            : (L"Hotkey busy: " + hkW);
        AppendMenuW(menu, MF_STRING | MF_GRAYED, kMenuHotkeyConflict, conflictLabel.c_str());
        AppendMenuW(menu, MF_SEPARATOR, 0, nullptr);
    }

    std::wstring captureLabel = st.isTurkish
        ? (L"Hızlı Yakalama (" + hkW + L")")
        : (L"Quick Capture (" + hkW + L")");
    std::wstring openLabel = st.isTurkish ? L"Kerkenez Mental'i Aç" : L"Open Kerkenez Mental";
    std::wstring stopLabel = st.isTurkish ? L"Arka Plan Servisini Durdur" : L"Stop Daemon";

    AppendMenuW(menu, MF_STRING, kMenuCapture, captureLabel.c_str());
    AppendMenuW(menu, MF_STRING, kMenuOpenApp, openLabel.c_str());
    AppendMenuW(menu, MF_SEPARATOR, 0, nullptr);
    AppendMenuW(menu, MF_STRING, kMenuStop, stopLabel.c_str());

    POINT pt = {};
    GetCursorPos(&pt);
    SetForegroundWindow(hwnd);
    UINT cmd = TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, pt.x, pt.y, 0, hwnd, nullptr);
    PostMessageW(hwnd, WM_NULL, 0, 0);
    DestroyMenu(menu);

    if (cmd == kMenuCapture) LaunchOverlay();
    else if (cmd == kMenuOpenApp) LaunchMainApp();
    else if (cmd == kMenuStop) PostMessageW(hwnd, WM_CLOSE, 0, 0);
}

inline LRESULT CALLBACK DaemonWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    auto& st = State();
    if (st.taskbarCreatedMsg != 0 && msg == st.taskbarCreatedMsg) {
        st.trayAdded = false;
        AddTrayIcon(hwnd);
        return 0;
    }

    switch (msg) {
        case WM_HOTKEY:
            if (wParam == kHotKeyId) LaunchOverlay();
            return 0;

        case kTrayCallbackMsg:
            switch (LOWORD(lParam)) {
                case WM_LBUTTONUP:
                case WM_LBUTTONDBLCLK:
                    LaunchOverlay();
                    break;
                case WM_RBUTTONUP:
                case WM_CONTEXTMENU:
                    ShowTrayContextMenu(hwnd);
                    break;
            }
            return 0;

        case WM_CLOSE:
            DestroyWindow(hwnd);
            return 0;

        case WM_DESTROY:
            RemovePropW(hwnd, L"KerkenezHotkeyOk");
            RemoveTrayIcon(hwnd);
            if (st.trayIcon) { DestroyIcon(st.trayIcon); st.trayIcon = nullptr; }
            if (st.hotkeyRegistered) { UnregisterHotKey(hwnd, kHotKeyId); st.hotkeyRegistered = false; }
            PostQuitMessage(0);
            return 0;

        default:
            return DefWindowProcW(hwnd, msg, wParam, lParam);
    }
}

inline int RunDaemonMode(
    HINSTANCE hInstance,
    const std::wstring& dataDirOverride,
    const std::string& hotkeyOverride,
    bool stopRequested,
    bool trayFlagSet,
    bool trayFlagVal) {
    auto& st = State();
    st.dataDirOverride = dataDirOverride;
    BuildInstanceNames(dataDirOverride, st.mutexName, st.windowTitle);

    if (stopRequested) {
        HWND existing = FindWindowW(L"KerkenezMentalDaemonMsgClass", st.windowTitle.c_str());
        if (existing) {
            DWORD pid = 0;
            GetWindowThreadProcessId(existing, &pid);
            HANDLE proc = pid ? OpenProcess(SYNCHRONIZE, FALSE, pid) : nullptr;
            PostMessageW(existing, WM_CLOSE, 0, 0);
            if (proc) {
                WaitForSingleObject(proc, 3000);
                CloseHandle(proc);
            }
        }
        return 0;
    }

    HANDLE hMutex = CreateMutexW(nullptr, TRUE, st.mutexName.c_str());
    if (!hMutex || GetLastError() == ERROR_ALREADY_EXISTS) {
        if (hMutex) CloseHandle(hMutex);
        return 0;
    }

    auto cfg = config::LoadConfig(dataDirOverride);
    st.activeHotkey = hotkeyOverride.empty() ? cfg.hotkey : hotkeyOverride;
    st.showTrayIcon = trayFlagSet ? trayFlagVal : cfg.showTrayIcon;
    st.isTurkish = (config::ToLowerAscii(cfg.language) == "tr");

    UINT mods = 0, vk = 0;
    if (!config::ParseHotkeyCombo(st.activeHotkey, mods, vk)) {
        st.activeHotkey = "Ctrl+Alt+M";
        config::ParseHotkeyCombo(st.activeHotkey, mods, vk);
    }

    WNDCLASSEXW wc = {};
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = DaemonWndProc;
    wc.hInstance = hInstance;
    wc.lpszClassName = L"KerkenezMentalDaemonMsgClass";
    RegisterClassExW(&wc);

    // Hidden non-visible top-level window (receives WM_HOTKEY, WM_CLOSE, and TaskbarCreated broadcasts).
    HWND hwnd = CreateWindowExW(
        0, wc.lpszClassName, st.windowTitle.c_str(), WS_OVERLAPPED,
        0, 0, 0, 0, nullptr, nullptr, hInstance, nullptr);

    if (!hwnd) {
        CloseHandle(hMutex);
        return 1;
    }

    bool hotkeyOk = RegisterHotKey(hwnd, kHotKeyId, mods, vk) != FALSE;
    st.hotkeyRegistered = hotkeyOk;
    SetPropW(hwnd, L"KerkenezHotkeyOk", reinterpret_cast<HANDLE>(static_cast<INT_PTR>(hotkeyOk ? 1 : 0)));

    if (!hotkeyOk && !st.showTrayIcon) {
        DestroyWindow(hwnd);
        CloseHandle(hMutex);
        return 2;
    }

    if (st.showTrayIcon) {
        st.taskbarCreatedMsg = RegisterWindowMessageW(L"TaskbarCreated");
        AddTrayIcon(hwnd);
    }

    MSG msg = {};
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    CloseHandle(hMutex);
    return 0;
}

} // namespace kmental::daemon
