using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace KerkenezMental.UI.Services;

public enum DaemonRuntimeState
{
    Stopped,
    Running,
    RunningHotkeyConflict
}

/// <summary>
/// Launches and queries the unified standalone native executable (<c>KerkenezMental.exe</c>):
///   - <c>--overlay</c>     : lazy-loaded Direct2D bottom-edge quick-capture box
///   - <c>--daemon</c>      : ultra-light native Win32 hotkey/tray loop
///   - <c>--daemon-stop</c> : gracefully shuts down the running daemon window
/// </summary>
public static class NativeLauncherService
{
    public const string HostExeName = "KerkenezMental.exe";
    private const string DaemonWindowClass = "KerkenezMentalDaemonMsgClass";
    private const string DefaultDaemonWindowTitle = "KerkenezMentalDaemonMsgWnd";
    private const string HotkeyOkPropName = "KerkenezHotkeyOk";
    private const uint WmNull = 0x0000;
    private const uint SmtoAbortIfHung = 0x0002;

    public static string? ResolveHostExecutable()
    {
        string baseDir = AppContext.BaseDirectory;

        // Release layout: app\KerkenezMental.App.exe -> parent holds KerkenezMental.exe
        string? parent = Directory.GetParent(baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName;
        if (!string.IsNullOrEmpty(parent))
        {
            string parentCandidate = Path.Combine(parent, HostExeName);
            if (File.Exists(parentCandidate))
                return parentCandidate;
        }

        string beside = Path.Combine(baseDir, HostExeName);
        if (File.Exists(beside))
            return beside;

        // Dev layout: walk upward to native\build\bin\KerkenezMental.exe
        var dir = new DirectoryInfo(baseDir);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "native", "build", "bin", HostExeName);
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        return null;
    }

    public static bool LaunchOverlay(string? dataDirOverride = null)
    {
        string? exe = ResolveHostExecutable();
        if (exe is null)
            return false;

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false
        };
        psi.ArgumentList.Add("--overlay");
        if (!string.IsNullOrWhiteSpace(dataDirOverride))
        {
            psi.ArgumentList.Add("--data-dir");
            psi.ArgumentList.Add(dataDirOverride);
        }

        using var proc = Process.Start(psi);
        if (proc is not null)
        {
            AllowSetForegroundWindow(proc.Id);
            return true;
        }
        return false;
    }

    public static bool StartDaemon(string? dataDirOverride = null, string? hotkey = null, bool? showTray = null)
    {
        using var proc = StartDaemonProcess(dataDirOverride, hotkey, showTray);
        return proc is not null;
    }

    public static async Task<DaemonRuntimeState> StartDaemonAndWaitAsync(
        string? dataDirOverride = null,
        string? hotkey = null,
        bool? showTray = null,
        int timeoutMs = 1500)
    {
        using var proc = StartDaemonProcess(dataDirOverride, hotkey, showTray);
        if (proc is null)
            return DaemonRuntimeState.Stopped;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            string title = BuildDaemonWindowTitle(dataDirOverride);
            IntPtr hwnd = FindWindowW(DaemonWindowClass, title);
            if (hwnd != IntPtr.Zero)
            {
                // Ensure daemon has finished registering the hotkey and setting window properties.
                SendMessageTimeoutW(hwnd, WmNull, IntPtr.Zero, IntPtr.Zero, SmtoAbortIfHung, 200, out _);
                var state = GetDaemonState(dataDirOverride);
                if (state != DaemonRuntimeState.Stopped)
                    return state;
            }

            if (proc.HasExited)
                break;

            await Task.Delay(40);
        }

        return GetDaemonState(dataDirOverride);
    }

    private static Process? StartDaemonProcess(string? dataDirOverride, string? hotkey, bool? showTray)
    {
        string? exe = ResolveHostExecutable();
        if (exe is null)
            return null;

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false
        };
        psi.ArgumentList.Add("--daemon");
        if (!string.IsNullOrWhiteSpace(dataDirOverride))
        {
            psi.ArgumentList.Add("--data-dir");
            psi.ArgumentList.Add(dataDirOverride);
        }
        if (!string.IsNullOrWhiteSpace(hotkey))
        {
            psi.ArgumentList.Add("--hotkey");
            psi.ArgumentList.Add(hotkey);
        }
        if (showTray is true)
        {
            psi.ArgumentList.Add("--tray");
        }
        else if (showTray is false)
        {
            psi.ArgumentList.Add("--no-tray");
        }

        return Process.Start(psi);
    }

    public static bool StopDaemon(string? dataDirOverride = null)
    {
        string? exe = ResolveHostExecutable();
        if (exe is null)
            return false;

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("--daemon-stop");
        if (!string.IsNullOrWhiteSpace(dataDirOverride))
        {
            psi.ArgumentList.Add("--data-dir");
            psi.ArgumentList.Add(dataDirOverride);
        }

        using var proc = Process.Start(psi);
        proc?.WaitForExit(4000);
        return true;
    }

    public static bool RestartDaemon(string? dataDirOverride = null, string? hotkey = null, bool? showTray = null)
    {
        StopDaemon(dataDirOverride);
        return StartDaemon(dataDirOverride, hotkey, showTray);
    }

    public static async Task<DaemonRuntimeState> RestartDaemonAndWaitAsync(
        string? dataDirOverride = null,
        string? hotkey = null,
        bool? showTray = null,
        int timeoutMs = 1500)
    {
        await Task.Run(() => StopDaemon(dataDirOverride));
        return await StartDaemonAndWaitAsync(dataDirOverride, hotkey, showTray, timeoutMs);
    }

    public static DaemonRuntimeState GetDaemonState(string? dataDirOverride = null)
    {
        string title = BuildDaemonWindowTitle(dataDirOverride);
        IntPtr hwnd = FindWindowW(DaemonWindowClass, title);
        if (hwnd == IntPtr.Zero)
            return DaemonRuntimeState.Stopped;

        IntPtr prop = GetPropW(hwnd, HotkeyOkPropName);
        return prop != IntPtr.Zero
            ? DaemonRuntimeState.Running
            : DaemonRuntimeState.RunningHotkeyConflict;
    }

    public static bool IsDaemonRunning(string? dataDirOverride = null) =>
        GetDaemonState(dataDirOverride) != DaemonRuntimeState.Stopped;

    public static string BuildDaemonWindowTitle(string? dataDirOverride)
    {
        if (string.IsNullOrWhiteSpace(dataDirOverride))
            return DefaultDaemonWindowTitle;

        uint hash = 2166136261u;
        foreach (char ch in dataDirOverride)
        {
            hash ^= ch;
            hash *= 16777619u;
        }
        return $"{DefaultDaemonWindowTitle}_{hash:X8}";
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetPropW(IntPtr hWnd, string lpString);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd,
        uint msg,
        IntPtr wParam,
        IntPtr lParam,
        uint fuFlags,
        uint uTimeout,
        out IntPtr lpdwResult);
}
