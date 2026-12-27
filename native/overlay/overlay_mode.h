#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <d2d1.h>
#include <dwrite.h>

#include <cstdio>
#include <cstring>
#include <cwchar>
#include <string>

#include "common/mental_config_reader.h"
#include "common/sqlite_vault_writer.h"
#include "resources/resource.h"

namespace kmental::overlay {

#ifndef DWMWA_WINDOW_CORNER_PREFERENCE
#define DWMWA_WINDOW_CORNER_PREFERENCE 33
#endif
#ifndef DWMWCP_ROUND
#define DWMWCP_ROUND 2
#endif
#ifndef DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
#define DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 ((DPI_AWARENESS_CONTEXT)-4)
#endif

constexpr wchar_t kOverlayClassName[] = L"KerkenezMentalOverlayClass";
constexpr wchar_t kOverlayWindowTitle[] = L"KerkenezMentalOverlayWnd";
constexpr int kEditControlId = 1001;
constexpr UINT_PTR kFadeTimerId = 1;
constexpr UINT kMsgFocusOverlay = WM_APP + 10;
constexpr COLORREF kEditBgColor = RGB(0x21, 0x13, 0x2D);
constexpr COLORREF kEditTextColor = RGB(0xF3, 0xEC, 0xF8);

struct OverlayState {
    std::wstring dataDir;
    bool submitWithCtrlEnter = false;
    bool isTurkish = false;
    bool isClosing = false;
    bool isActivating = false;
    bool showSavedState = false;
    int fadeAlpha = 255;
    DWORD openTickCount = 0;

    HWND hwnd = nullptr;
    HWND hEdit = nullptr;
    WNDPROC origEditProc = nullptr;
    HFONT hEditFont = nullptr;
    HBRUSH hEditBrush = nullptr;
    UINT dpi = 96;

    HMODULE d2dModule = nullptr;
    HMODULE dwriteModule = nullptr;
    HMODULE dwmModule = nullptr;

    ID2D1Factory* d2dFactory = nullptr;
    IDWriteFactory* dwriteFactory = nullptr;
    ID2D1HwndRenderTarget* renderTarget = nullptr;
    IDWriteTextFormat* hintFormat = nullptr;
    IDWriteTextFormat* savedFormat = nullptr;
};

inline OverlayState& State() {
    static OverlayState s;
    return s;
}

inline int DipToPx(float dip, UINT dpi) {
    return static_cast<int>(dip * (static_cast<float>(dpi) / 96.0f) + 0.5f);
}

inline void WriteStdoutLine(const std::string& line) {
    HANDLE hOut = GetStdHandle(STD_OUTPUT_HANDLE);
    if (!hOut || hOut == INVALID_HANDLE_VALUE) return;
    std::string data = line + "\n";
    DWORD written = 0;
    WriteFile(hOut, data.data(), static_cast<DWORD>(data.size()), &written, nullptr);
}

inline void ScrubEditControl(HWND hEdit) {
    if (!hEdit) return;
    int len = GetWindowTextLengthW(hEdit);
    if (len > 0) {
        std::wstring zeros(static_cast<size_t>(len), L'\0');
        SetWindowTextW(hEdit, zeros.c_str());
    }
    SetWindowTextW(hEdit, L"");
    SendMessageW(hEdit, EM_EMPTYUNDOBUFFER, 0, 0);
}

inline void ApplyRoundedCornersLazy(HWND hwnd) {
    auto& st = State();
    if (!st.dwmModule) st.dwmModule = LoadLibraryW(L"dwmapi.dll");
    if (!st.dwmModule) return;

    using fnDwmSetWindowAttribute = HRESULT(WINAPI*)(HWND, DWORD, LPCVOID, DWORD);
    auto fn = reinterpret_cast<fnDwmSetWindowAttribute>(
        reinterpret_cast<void*>(GetProcAddress(st.dwmModule, "DwmSetWindowAttribute")));
    if (fn) {
        int cornerPref = DWMWCP_ROUND;
        fn(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, &cornerPref, sizeof(cornerPref));
    }
}

inline void EnsureDirect2DResources(HWND hwnd) {
    auto& st = State();
    if (!st.d2dFactory) {
        if (!st.d2dModule) st.d2dModule = LoadLibraryW(L"d2d1.dll");
        if (st.d2dModule) {
            using fnD2D1CreateFactory = HRESULT(WINAPI*)(D2D1_FACTORY_TYPE, REFIID, const D2D1_FACTORY_OPTIONS*, void**);
            auto createD2d = reinterpret_cast<fnD2D1CreateFactory>(
                reinterpret_cast<void*>(GetProcAddress(st.d2dModule, "D2D1CreateFactory")));
            if (createD2d) {
                createD2d(D2D1_FACTORY_TYPE_SINGLE_THREADED, __uuidof(ID2D1Factory), nullptr,
                          reinterpret_cast<void**>(&st.d2dFactory));
            }
        }
    }
    if (!st.dwriteFactory) {
        if (!st.dwriteModule) st.dwriteModule = LoadLibraryW(L"dwrite.dll");
        if (st.dwriteModule) {
            using fnDWriteCreateFactory = HRESULT(WINAPI*)(DWRITE_FACTORY_TYPE, REFIID, IUnknown**);
            auto createDw = reinterpret_cast<fnDWriteCreateFactory>(
                reinterpret_cast<void*>(GetProcAddress(st.dwriteModule, "DWriteCreateFactory")));
            if (createDw) {
                createDw(DWRITE_FACTORY_TYPE_SHARED, __uuidof(IDWriteFactory),
                         reinterpret_cast<IUnknown**>(&st.dwriteFactory));
            }
        }
    }
    if (!st.renderTarget && st.d2dFactory) {
        RECT rc = {};
        GetClientRect(hwnd, &rc);
        D2D1_SIZE_U size = D2D1::SizeU(
            static_cast<UINT32>(rc.right - rc.left),
            static_cast<UINT32>(rc.bottom - rc.top));
        D2D1_RENDER_TARGET_PROPERTIES rtProps = D2D1::RenderTargetProperties(
            D2D1_RENDER_TARGET_TYPE_SOFTWARE,
            D2D1::PixelFormat(DXGI_FORMAT_UNKNOWN, D2D1_ALPHA_MODE_PREMULTIPLIED),
            static_cast<float>(st.dpi),
            static_cast<float>(st.dpi));
        st.d2dFactory->CreateHwndRenderTarget(
            rtProps,
            D2D1::HwndRenderTargetProperties(hwnd, size),
            &st.renderTarget);
    }
    if (!st.hintFormat && st.dwriteFactory) {
        st.dwriteFactory->CreateTextFormat(
            L"Segoe UI", nullptr, DWRITE_FONT_WEIGHT_NORMAL, DWRITE_FONT_STYLE_NORMAL,
            DWRITE_FONT_STRETCH_NORMAL, 11.5f, L"", &st.hintFormat);
    }
    if (!st.savedFormat && st.dwriteFactory) {
        st.dwriteFactory->CreateTextFormat(
            L"Segoe UI", nullptr, DWRITE_FONT_WEIGHT_SEMI_BOLD, DWRITE_FONT_STYLE_NORMAL,
            DWRITE_FONT_STRETCH_NORMAL, 12.0f, L"", &st.savedFormat);
    }
}

inline void ReleaseDirect2DResources() {
    auto& st = State();
    if (st.savedFormat) { st.savedFormat->Release(); st.savedFormat = nullptr; }
    if (st.hintFormat) { st.hintFormat->Release(); st.hintFormat = nullptr; }
    if (st.renderTarget) { st.renderTarget->Release(); st.renderTarget = nullptr; }
    if (st.dwriteFactory) { st.dwriteFactory->Release(); st.dwriteFactory = nullptr; }
    if (st.d2dFactory) { st.d2dFactory->Release(); st.d2dFactory = nullptr; }
}

inline void PaintOverlay(HWND hwnd) {
    auto& st = State();
    EnsureDirect2DResources(hwnd);
    if (!st.renderTarget) return;

    st.renderTarget->BeginDraw();
    D2D1_SIZE_F size = st.renderTarget->GetSize();

    D2D1_GRADIENT_STOP stops[2] = {};
    stops[0].color = D2D1::ColorF(0x2A / 255.0f, 0x16 / 255.0f, 0x35 / 255.0f, 1.0f);
    stops[0].position = 0.0f;
    stops[1].color = D2D1::ColorF(0x1A / 255.0f, 0x10 / 255.0f, 0x26 / 255.0f, 1.0f);
    stops[1].position = 1.0f;

    ID2D1GradientStopCollection* stopCol = nullptr;
    ID2D1LinearGradientBrush* bgBrush = nullptr;
    st.renderTarget->CreateGradientStopCollection(stops, 2, &stopCol);
    if (stopCol) {
        st.renderTarget->CreateLinearGradientBrush(
            D2D1::LinearGradientBrushProperties(D2D1::Point2F(0, 0), D2D1::Point2F(size.width, size.height)),
            stopCol, &bgBrush);
        if (bgBrush) {
            st.renderTarget->FillRectangle(D2D1::RectF(0, 0, size.width, size.height), bgBrush);
            bgBrush->Release();
        }
        stopCol->Release();
    }

    ID2D1SolidColorBrush* borderBrush = nullptr;
    st.renderTarget->CreateSolidColorBrush(
        D2D1::ColorF(0x5B / 255.0f, 0x3A / 255.0f, 0x75 / 255.0f, 0.72f), &borderBrush);
    if (borderBrush) {
        st.renderTarget->DrawRoundedRectangle(
            D2D1::RoundedRect(D2D1::RectF(1.0f, 1.0f, size.width - 1.0f, size.height - 1.0f), 10.0f, 10.0f),
            borderBrush, 1.2f);
        borderBrush->Release();
    }

    if (st.showSavedState && st.savedFormat) {
        ID2D1SolidColorBrush* okBrush = nullptr;
        st.renderTarget->CreateSolidColorBrush(
            D2D1::ColorF(0xC9 / 255.0f, 0xA8 / 255.0f, 0xF0 / 255.0f, 0.95f), &okBrush);
        if (okBrush) {
            const wchar_t* msg = st.isTurkish ? L"Şifrelenip kaydedildi" : L"Sealed locally";
            st.renderTarget->DrawText(
                msg, static_cast<UINT32>(std::wcslen(msg)), st.savedFormat,
                D2D1::RectF(18.0f, size.height - 28.0f, size.width - 18.0f, size.height - 8.0f), okBrush);
            okBrush->Release();
        }
    } else if (st.hintFormat) {
        ID2D1SolidColorBrush* hintBrush = nullptr;
        st.renderTarget->CreateSolidColorBrush(
            D2D1::ColorF(0xB8 / 255.0f, 0xA2 / 255.0f, 0xCC / 255.0f, 0.72f), &hintBrush);
        if (hintBrush) {
            const wchar_t* hint = st.isTurkish
                ? (st.submitWithCtrlEnter
                       ? L"Ctrl+Enter kaydet · Esc vazgeç · Yerel şifreli kayıt"
                       : L"Enter kaydet · Shift+Enter yeni satır · Esc vazgeç")
                : (st.submitWithCtrlEnter
                       ? L"Ctrl+Enter seal · Esc discard · Encrypted drop-box"
                       : L"Enter seal · Shift+Enter newline · Esc discard");
            st.renderTarget->DrawText(
                hint, static_cast<UINT32>(std::wcslen(hint)), st.hintFormat,
                D2D1::RectF(18.0f, size.height - 26.0f, size.width - 18.0f, size.height - 8.0f), hintBrush);
            hintBrush->Release();
        }
    }

    HRESULT hr = st.renderTarget->EndDraw();
    if (hr == D2DERR_RECREATE_TARGET) {
        st.renderTarget->Release();
        st.renderTarget = nullptr;
    }
}

inline void BeginCalmFadeAndExit(HWND hwnd, bool saved) {
    auto& st = State();
    if (st.isClosing) return;
    st.isClosing = true;
    st.showSavedState = saved;
    if (saved) {
        InvalidateRect(hwnd, nullptr, FALSE);
        SetTimer(hwnd, kFadeTimerId, 16, nullptr);
    } else {
        ScrubEditControl(st.hEdit);
        DestroyWindow(hwnd);
    }
}

inline void SubmitAndSeal() {
    auto& st = State();
    if (!st.hEdit || st.isClosing) return;

    int len = GetWindowTextLengthW(st.hEdit);
    if (len <= 0) {
        BeginCalmFadeAndExit(st.hwnd, false);
        return;
    }

    std::wstring wideBuf(static_cast<size_t>(len) + 1, L'\0');
    int copied = GetWindowTextW(st.hEdit, wideBuf.data(), len + 1);
    wideBuf.resize(copied > 0 ? static_cast<size_t>(copied) : 0);

    bool hasContent = false;
    for (wchar_t ch : wideBuf) {
        if (ch != L' ' && ch != L'\t' && ch != L'\r' && ch != L'\n') {
            hasContent = true;
            break;
        }
    }
    if (!hasContent) {
        if (!wideBuf.empty()) SecureZeroMemory(wideBuf.data(), wideBuf.size() * sizeof(wchar_t));
        BeginCalmFadeAndExit(st.hwnd, false);
        return;
    }

    std::string utf8 = config::WideToUtf8(wideBuf.data(), wideBuf.size());
    if (!wideBuf.empty()) SecureZeroMemory(wideBuf.data(), wideBuf.size() * sizeof(wchar_t));

    DWORD elapsedMs = GetTickCount() - st.openTickCount;
    std::string entryId;
    std::string error;
    bool ok = storage::AppendSealedEntryToVault(
        st.dataDir, utf8, static_cast<int>(elapsedMs), entryId, error);

    if (!utf8.empty()) SecureZeroMemory(utf8.data(), utf8.size());
    ScrubEditControl(st.hEdit);

    if (ok) {
        BeginCalmFadeAndExit(st.hwnd, true);
    } else {
        std::wstring errW = config::Utf8ToWide(error.data(), error.size());
        MessageBoxW(
            st.hwnd,
            errW.empty() ? L"Could not seal entry to vault.db." : errW.c_str(),
            L"Kerkenez Mental",
            MB_OK | MB_ICONWARNING);
        BeginCalmFadeAndExit(st.hwnd, false);
    }
}

inline LRESULT CALLBACK EditSubclassProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    auto& st = State();
    if (msg == WM_KEYDOWN) {
        if (wParam == VK_ESCAPE) {
            BeginCalmFadeAndExit(st.hwnd, false);
            return 0;
        }
        if (wParam == VK_RETURN) {
            bool ctrlDown = (GetKeyState(VK_CONTROL) & 0x8000) != 0;
            bool shiftDown = (GetKeyState(VK_SHIFT) & 0x8000) != 0;
            if (st.submitWithCtrlEnter) {
                if (ctrlDown) {
                    SubmitAndSeal();
                    return 0;
                }
            } else {
                if (!shiftDown) {
                    SubmitAndSeal();
                    return 0;
                }
            }
        }
    }
    return CallWindowProcW(st.origEditProc, hwnd, msg, wParam, lParam);
}

inline void GetActiveMonitorWorkArea(RECT& outWork, UINT& outDpi) {
    HMONITOR hMon = nullptr;
    HWND fg = GetForegroundWindow();
    if (fg) hMon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
    if (!hMon) {
        POINT pt = {};
        GetCursorPos(&pt);
        hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
    }

    MONITORINFO mi = {};
    mi.cbSize = sizeof(mi);
    if (hMon && GetMonitorInfoW(hMon, &mi)) {
        outWork = mi.rcWork;
    } else {
        SystemParametersInfoW(SPI_GETWORKAREA, 0, &outWork, 0);
    }

    outDpi = 96;
    HMODULE shcore = GetModuleHandleW(L"shcore.dll");
    if (!shcore) shcore = LoadLibraryW(L"shcore.dll");
    if (shcore && hMon) {
        using fnGetDpiForMonitor = HRESULT(WINAPI*)(HMONITOR, int, UINT*, UINT*);
        auto fn = reinterpret_cast<fnGetDpiForMonitor>(
            reinterpret_cast<void*>(GetProcAddress(shcore, "GetDpiForMonitor")));
        UINT dx = 96, dy = 96;
        if (fn && SUCCEEDED(fn(hMon, 0, &dx, &dy))) outDpi = dx;
    }
}

inline void ForceFocusOverlay(HWND hwnd, HWND hEdit) {
    if (!hwnd || !IsWindow(hwnd)) return;
    auto& st = State();
    st.isActivating = true;

    HWND fg = GetForegroundWindow();
    DWORD fgTid = fg ? GetWindowThreadProcessId(fg, nullptr) : 0;
    DWORD curTid = GetCurrentThreadId();
    bool attached = false;
    if (fgTid != 0 && fgTid != curTid) {
        attached = AttachThreadInput(curTid, fgTid, TRUE) != FALSE;
    }

    SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
    BringWindowToTop(hwnd);
    SetForegroundWindow(hwnd);
    SetActiveWindow(hwnd);
    if (hEdit && IsWindow(hEdit)) {
        SetFocus(hEdit);
    }

    if (attached) {
        AttachThreadInput(curTid, fgTid, FALSE);
    }
    st.isActivating = false;
}

inline LRESULT CALLBACK OverlayWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    auto& st = State();
    switch (msg) {
        case WM_CREATE: {
            st.hwnd = hwnd;
            st.openTickCount = GetTickCount();
            st.hEditBrush = CreateSolidBrush(kEditBgColor);

            int fontHeight = -DipToPx(15.0f, st.dpi);
            st.hEditFont = CreateFontW(
                fontHeight, 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE,
                DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS,
                CLEARTYPE_QUALITY, DEFAULT_PITCH | FF_SWISS, L"Segoe UI");

            RECT rc = {};
            GetClientRect(hwnd, &rc);
            int padX = DipToPx(18.0f, st.dpi);
            int padTop = DipToPx(16.0f, st.dpi);
            int footerH = DipToPx(34.0f, st.dpi);

            st.hEdit = CreateWindowExW(
                0, L"EDIT", L"",
                WS_CHILD | WS_VISIBLE | ES_MULTILINE | ES_AUTOVSCROLL | ES_WANTRETURN,
                padX, padTop,
                (rc.right - rc.left) - (padX * 2),
                (rc.bottom - rc.top) - padTop - footerH,
                hwnd,
                reinterpret_cast<HMENU>(static_cast<INT_PTR>(kEditControlId)),
                GetModuleHandleW(nullptr),
                nullptr);

            if (st.hEdit) {
                if (st.hEditFont) {
                    SendMessageW(st.hEdit, WM_SETFONT, reinterpret_cast<WPARAM>(st.hEditFont), TRUE);
                }
                st.origEditProc = reinterpret_cast<WNDPROC>(
                    SetWindowLongPtrW(st.hEdit, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(EditSubclassProc)));
                SetFocus(st.hEdit);
            }
            return 0;
        }

        case WM_CTLCOLOREDIT: {
            HDC hdc = reinterpret_cast<HDC>(wParam);
            SetTextColor(hdc, kEditTextColor);
            SetBkColor(hdc, kEditBgColor);
            return reinterpret_cast<LRESULT>(st.hEditBrush);
        }

        case WM_PAINT: {
            PAINTSTRUCT ps = {};
            BeginPaint(hwnd, &ps);
            PaintOverlay(hwnd);
            EndPaint(hwnd, &ps);
            return 0;
        }

        case WM_ERASEBKGND:
            return 1;

        case WM_TIMER:
            if (wParam == kFadeTimerId) {
                st.fadeAlpha -= 28;
                if (st.fadeAlpha <= 0) {
                    KillTimer(hwnd, kFadeTimerId);
                    DestroyWindow(hwnd);
                } else {
                    SetLayeredWindowAttributes(hwnd, 0, static_cast<BYTE>(st.fadeAlpha), LWA_ALPHA);
                }
                return 0;
            }
            break;

        case WM_SETFOCUS:
        case WM_LBUTTONDOWN:
            if (st.hEdit && IsWindow(st.hEdit)) {
                SetFocus(st.hEdit);
            }
            return 0;

        case kMsgFocusOverlay:
            if (!st.isClosing && (GetForegroundWindow() != hwnd || GetFocus() != st.hEdit)) {
                ForceFocusOverlay(hwnd, st.hEdit);
            }
            return 0;

        case WM_ACTIVATE:
            if (LOWORD(wParam) == WA_INACTIVE) {
                if (!st.isClosing && !st.isActivating && (GetTickCount() - st.openTickCount) >= 250) {
                    if (!st.hEdit || GetWindowTextLengthW(st.hEdit) == 0) {
                        BeginCalmFadeAndExit(hwnd, false);
                    }
                }
                return 0;
            }
            if (st.hEdit && IsWindow(st.hEdit)) {
                SetFocus(st.hEdit);
            }
            return 0;

        case WM_CLOSE:
            ScrubEditControl(st.hEdit);
            DestroyWindow(hwnd);
            return 0;

        case WM_DESTROY:
            ScrubEditControl(st.hEdit);
            ReleaseDirect2DResources();
            if (st.hEditFont) { DeleteObject(st.hEditFont); st.hEditFont = nullptr; }
            if (st.hEditBrush) { DeleteObject(st.hEditBrush); st.hEditBrush = nullptr; }
            PostQuitMessage(0);
            return 0;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

inline int RunSealStdinMode(const std::wstring& dataDir) {
    HANDLE hIn = GetStdHandle(STD_INPUT_HANDLE);
    std::string utf8;
    char buf[4096];
    DWORD readBytes = 0;
    while (hIn && ReadFile(hIn, buf, sizeof(buf), &readBytes, nullptr) && readBytes > 0) {
        utf8.append(buf, readBytes);
    }
    SecureZeroMemory(buf, sizeof(buf));

    std::string entryId;
    std::string error;
    bool ok = storage::AppendSealedEntryToVault(dataDir, utf8, 0, entryId, error);
    if (!utf8.empty()) SecureZeroMemory(utf8.data(), utf8.size());

    if (ok) {
        WriteStdoutLine("SEALED:" + entryId);
        return 0;
    }
    WriteStdoutLine("ERROR:" + error);
    return 1;
}

inline HWND CreateAndShowOverlayWindow(HINSTANCE hInstance, bool stealFocus = true) {
    auto& st = State();
    RECT work = {};
    UINT dpi = 96;
    GetActiveMonitorWorkArea(work, dpi);
    st.dpi = dpi;

    int winW = DipToPx(620.0f, dpi);
    int winH = DipToPx(134.0f, dpi);
    int bottomMargin = DipToPx(18.0f, dpi);

    int workW = work.right - work.left;
    if (winW > workW - DipToPx(24.0f, dpi)) winW = workW - DipToPx(24.0f, dpi);
    int x = work.left + (workW - winW) / 2;
    int y = work.bottom - winH - bottomMargin;

    WNDCLASSEXW wc = {};
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = OverlayWndProc;
    wc.hInstance = hInstance;
    wc.hCursor = LoadCursorW(nullptr, IDC_IBEAM);
    wc.hIcon = LoadIconW(hInstance, MAKEINTRESOURCEW(IDI_APP_ICON));
    wc.hIconSm = static_cast<HICON>(LoadImageW(
        hInstance, MAKEINTRESOURCEW(IDI_APP_ICON), IMAGE_ICON,
        GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), LR_DEFAULTCOLOR));
    wc.lpszClassName = kOverlayClassName;
    RegisterClassExW(&wc);

    HWND hwnd = CreateWindowExW(
        WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_LAYERED,
        kOverlayClassName, kOverlayWindowTitle, WS_POPUP,
        x, y, winW, winH,
        nullptr, nullptr, hInstance, nullptr);

    if (!hwnd) return nullptr;

    SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
    ApplyRoundedCornersLazy(hwnd);

    ShowWindow(hwnd, stealFocus ? SW_SHOW : SW_SHOWNOACTIVATE);
    UpdateWindow(hwnd);
    if (stealFocus) {
        ForceFocusOverlay(hwnd, st.hEdit);
        PostMessageW(hwnd, kMsgFocusOverlay, 0, 0);
    }
    return hwnd;
}

inline int RunOverlayMode(
    HINSTANCE hInstance,
    const std::wstring& dataDirOverride,
    bool sealStdin,
    bool benchmarkStartup) {
    LARGE_INTEGER freq = {}, t0 = {}, t1 = {};
    QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&t0);

    if (HMODULE user32 = GetModuleHandleW(L"user32.dll")) {
        using fnSetDpiCtx = BOOL(WINAPI*)(HANDLE);
        auto setCtx = reinterpret_cast<fnSetDpiCtx>(
            reinterpret_cast<void*>(GetProcAddress(user32, "SetProcessDpiAwarenessContext")));
        if (setCtx) setCtx(reinterpret_cast<HANDLE>(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2));
    }

    auto cfg = config::LoadConfig(dataDirOverride);
    auto& st = State();
    st.dataDir = cfg.dataDir;
    st.submitWithCtrlEnter = cfg.submitWithCtrlEnter;
    st.isTurkish = (config::ToLowerAscii(cfg.language) == "tr");

    if (sealStdin) return RunSealStdinMode(st.dataDir);

    if (benchmarkStartup) {
        HWND hwnd = CreateAndShowOverlayWindow(hInstance, /*stealFocus=*/false);
        QueryPerformanceCounter(&t1);
        double elapsedMs = static_cast<double>(t1.QuadPart - t0.QuadPart) * 1000.0 / static_cast<double>(freq.QuadPart);
        char line[64] = {};
        std::snprintf(line, sizeof(line), "STARTUP_MS=%.2f", elapsedMs);
        WriteStdoutLine(line);
        if (hwnd) DestroyWindow(hwnd);
        return hwnd ? 0 : 1;
    }

    HANDLE hMutex = CreateMutexW(nullptr, TRUE, L"Local\\KerkenezMental.Overlay.Singleton");
    if (!hMutex || GetLastError() == ERROR_ALREADY_EXISTS) {
        if (hMutex) CloseHandle(hMutex);
        HWND existing = FindWindowW(kOverlayClassName, kOverlayWindowTitle);
        if (existing) {
            if (GetForegroundWindow() == existing) {
                PostMessageW(existing, WM_CLOSE, 0, 0);
            } else {
                DWORD existingPid = 0;
                GetWindowThreadProcessId(existing, &existingPid);
                if (existingPid != 0) AllowSetForegroundWindow(existingPid);
                PostMessageW(existing, kMsgFocusOverlay, 0, 0);
            }
        }
        return 0;
    }

    HWND hwnd = CreateAndShowOverlayWindow(hInstance, /*stealFocus=*/true);
    if (!hwnd) {
        CloseHandle(hMutex);
        return 1;
    }

    MSG msg = {};
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    CloseHandle(hMutex);
    return 0;
}

} // namespace kmental::overlay
