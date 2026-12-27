#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <shellapi.h>

#include <string>
#include <vector>

#include "common/mental_config_reader.h"
#include "daemon/daemon_mode.h"
#include "overlay/overlay_mode.h"

namespace {

std::wstring ParentDirectory(const std::wstring& path) {
    size_t pos = path.find_last_of(L"\\/");
    if (pos == std::wstring::npos || pos == 0) return {};
    return path.substr(0, pos);
}

bool FileExistsW(const std::wstring& path) {
    DWORD attrs = GetFileAttributesW(path.c_str());
    return attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) == 0;
}

std::wstring ResolveUiAppPath() {
    std::wstring exeDir = kmental::config::GetExecutableDirectory();
    const wchar_t* directCandidates[] = {
        L"app\\KerkenezMental.App.exe",
        L"KerkenezMental.App.exe",
    };

    for (const wchar_t* rel : directCandidates) {
        std::wstring candidate = kmental::config::JoinPath(exeDir, rel);
        if (FileExistsW(candidate)) return candidate;
    }

    // Dev fallback: walk upward to src\KerkenezMental.UI\bin\{Release,Debug}\net10.0-windows10.0.19041.0\KerkenezMental.App.exe
    std::wstring dir = exeDir;
    for (int depth = 0; depth < 6 && !dir.empty(); ++depth) {
        std::wstring relPath = kmental::config::JoinPath(
            dir, L"src\\KerkenezMental.UI\\bin\\Release\\net10.0-windows10.0.19041.0\\KerkenezMental.App.exe");
        if (FileExistsW(relPath)) return relPath;

        std::wstring dbgPath = kmental::config::JoinPath(
            dir, L"src\\KerkenezMental.UI\\bin\\Debug\\net10.0-windows10.0.19041.0\\KerkenezMental.App.exe");
        if (FileExistsW(dbgPath)) return dbgPath;

        std::wstring next = ParentDirectory(dir);
        if (next == dir) break;
        dir = next;
    }
    return {};
}

int ForwardToUiApp(const std::wstring& appPath, const std::vector<std::wstring>& args, bool waitForExit, bool inheritHandles) {
    std::wstring cmdLine = L"\"" + appPath + L"\"";
    for (const auto& a : args) {
        cmdLine += L" \"" + a + L"\"";
    }

    std::wstring workDir = ParentDirectory(appPath);
    STARTUPINFOW si = {};
    si.cb = sizeof(si);
    if (inheritHandles) {
        si.dwFlags = STARTF_USESTDHANDLES;
        si.hStdInput = GetStdHandle(STD_INPUT_HANDLE);
        si.hStdOutput = GetStdHandle(STD_OUTPUT_HANDLE);
        si.hStdError = GetStdHandle(STD_ERROR_HANDLE);
    }

    PROCESS_INFORMATION pi = {};
    if (!CreateProcessW(
            appPath.c_str(),
            cmdLine.data(),
            nullptr,
            nullptr,
            inheritHandles ? TRUE : FALSE,
            0,
            nullptr,
            workDir.empty() ? nullptr : workDir.c_str(),
            &si,
            &pi)) {
        return 1;
    }

    int exitCode = 0;
    if (waitForExit) {
        WaitForSingleObject(pi.hProcess, INFINITE);
        DWORD code = 0;
        if (GetExitCodeProcess(pi.hProcess, &code)) exitCode = static_cast<int>(code);
    }
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return exitCode;
}

void EnsureDaemonIfEnabled(const std::wstring& dataDirOverride) {
    auto cfg = kmental::config::LoadConfig(dataDirOverride);
    if (!cfg.daemonEnabled) return;
    if (kmental::daemon::IsDaemonWindowRunning(dataDirOverride)) return;

    wchar_t selfPath[MAX_PATH] = {};
    DWORD len = GetModuleFileNameW(nullptr, selfPath, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) return;

    std::wstring cmdLine = std::wstring(L"\"") + selfPath + L"\" --daemon";
    cmdLine += cfg.showTrayIcon ? L" --tray" : L" --no-tray";
    if (!dataDirOverride.empty()) {
        cmdLine += L" --data-dir \"" + dataDirOverride + L"\"";
    }

    std::wstring exeDir = kmental::config::GetExecutableDirectory();
    STARTUPINFOW si = {};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi = {};
    if (CreateProcessW(selfPath, cmdLine.data(), nullptr, nullptr, FALSE, 0, nullptr, exeDir.c_str(), &si, &pi)) {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
}

} // namespace

int WINAPI wWinMain(HINSTANCE hInstance, HINSTANCE, LPWSTR, int) {
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);

    std::vector<std::wstring> rawArgs;
    std::wstring dataDirOverride;
    std::string hotkeyOverride;

    bool overlayMode = false;
    bool sealStdin = false;
    bool benchmarkStartup = false;

    bool daemonMode = false;
    bool stopRequested = false;
    bool trayFlagSet = false;
    bool trayFlagVal = true;

    bool statusMode = false;

    for (int i = 1; i < argc; ++i) {
        std::wstring arg = argv[i];
        rawArgs.push_back(arg);

        if (arg == L"--data-dir" && i + 1 < argc) {
            dataDirOverride = argv[++i];
            rawArgs.push_back(dataDirOverride);
        } else if (arg == L"--hotkey" && i + 1 < argc) {
            std::wstring hkW = argv[++i];
            rawArgs.push_back(hkW);
            hotkeyOverride = kmental::config::WideToUtf8(hkW.data(), hkW.size());
        } else if (arg == L"--overlay" || arg == L"--capture") {
            overlayMode = true;
        } else if (arg == L"--seal-stdin") {
            overlayMode = true;
            sealStdin = true;
        } else if (arg == L"--benchmark-startup") {
            overlayMode = true;
            benchmarkStartup = true;
        } else if (arg == L"--daemon") {
            daemonMode = true;
        } else if (arg == L"--daemon-stop" || arg == L"--stop") {
            daemonMode = true;
            stopRequested = true;
        } else if (arg == L"--tray") {
            trayFlagSet = true;
            trayFlagVal = true;
        } else if (arg == L"--no-tray") {
            trayFlagSet = true;
            trayFlagVal = false;
        } else if (arg == L"--status") {
            statusMode = true;
        }
    }
    if (argv) LocalFree(argv);

    if (overlayMode) {
        return kmental::overlay::RunOverlayMode(hInstance, dataDirOverride, sealStdin, benchmarkStartup);
    }

    if (daemonMode) {
        return kmental::daemon::RunDaemonMode(
            hInstance, dataDirOverride, hotkeyOverride, stopRequested, trayFlagSet, trayFlagVal);
    }

    std::wstring uiAppPath = ResolveUiAppPath();
    if (statusMode) {
        if (uiAppPath.empty()) return 1;
        return ForwardToUiApp(uiAppPath, rawArgs, /*waitForExit=*/true, /*inheritHandles=*/true);
    }

    // Normal click / shortcut launch: start daemon if enabled & not already running,
    // and always open the main UI regardless of whether the daemon is enabled.
    EnsureDaemonIfEnabled(dataDirOverride);

    if (uiAppPath.empty()) {
        MessageBoxW(
            nullptr,
            L"Could not locate KerkenezMental.App.exe (expected in app\\KerkenezMental.App.exe).",
            L"Kerkenez Mental",
            MB_OK | MB_ICONWARNING);
        return 1;
    }

    return ForwardToUiApp(uiAppPath, rawArgs, /*waitForExit=*/false, /*inheritHandles=*/false);
}
