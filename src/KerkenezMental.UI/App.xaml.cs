using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using KerkenezMental.Core.Config;
using KerkenezMental.Evaluation;
using KerkenezMental.Storage;
using KerkenezMental.UI.Localization;
using KerkenezMental.UI.Services;

namespace KerkenezMental.UI;

public partial class App : Application
{
    private AppContextState? _context;
    private Mutex? _uiSingleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (TryHandleCliMode(e.Args, out int exitCode))
        {
            Shutdown(exitCode);
            return;
        }

        string? dataDirOverride = ParseFlagValue(e.Args, "--data-dir");
        string mutexName = string.IsNullOrWhiteSpace(dataDirOverride)
            ? @"Local\KerkenezMental.Ui.Singleton"
            : $@"Local\KerkenezMental.Ui.Singleton_{ComputeFnv1a32(dataDirOverride):X8}";

        _uiSingleInstanceMutex = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
        if (!createdNew)
        {
            FocusExistingMainWindow();
            _uiSingleInstanceMutex.Dispose();
            _uiSingleInstanceMutex = null;
            Shutdown(0);
            return;
        }

        base.OnStartup(e);

        var paths = new MentalPaths(dataRoot: dataDirOverride);
        _context = new AppContextState(paths);
        Strings.SetLanguage(_context.Config.Language);
        AppLocationHealingService.HealOnStartup(dataDirOverride: dataDirOverride);

        if (_context.Config.DaemonEnabled && !NativeLauncherService.IsDaemonRunning(dataDirOverride))
        {
            NativeLauncherService.StartDaemon(dataDirOverride, _context.Config.Hotkey, _context.Config.DaemonShowTrayIcon);
        }

        var window = new MainWindow(_context, dataDirOverride);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _context?.Dispose();
        _context = null;
        if (_uiSingleInstanceMutex is not null)
        {
            try { _uiSingleInstanceMutex.ReleaseMutex(); } catch { }
            _uiSingleInstanceMutex.Dispose();
            _uiSingleInstanceMutex = null;
        }
        base.OnExit(e);
    }

    private static bool TryHandleCliMode(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0)
            return false;

        string? dataDir = ParseFlagValue(args, "--data-dir");
        bool hasCapture = args.Any(a => a.Equals("--capture", StringComparison.OrdinalIgnoreCase) || a.Equals("--overlay", StringComparison.OrdinalIgnoreCase));
        bool hasDaemon = args.Any(a => a.Equals("--daemon", StringComparison.OrdinalIgnoreCase));
        bool hasDaemonStop = args.Any(a => a.Equals("--daemon-stop", StringComparison.OrdinalIgnoreCase) || a.Equals("--stop", StringComparison.OrdinalIgnoreCase));
        bool hasStatus = args.Any(a => a.Equals("--status", StringComparison.OrdinalIgnoreCase));

        if (!hasCapture && !hasDaemon && !hasDaemonStop && !hasStatus)
            return false;

        if (hasCapture)
        {
            exitCode = NativeLauncherService.LaunchOverlay(dataDir) ? 0 : 1;
            return true;
        }

        if (hasDaemonStop)
        {
            exitCode = NativeLauncherService.StopDaemon(dataDir) ? 0 : 1;
            return true;
        }

        if (hasDaemon)
        {
            var paths = new MentalPaths(dataRoot: dataDir);
            var cfg = new MentalConfigStore(paths).Load();
            exitCode = NativeLauncherService.StartDaemon(dataDir, cfg.Hotkey, cfg.DaemonShowTrayIcon) ? 0 : 1;
            return true;
        }

        if (hasStatus)
        {
            var paths = new MentalPaths(dataRoot: dataDir);
            var cfg = new MentalConfigStore(paths).Load();
            var repo = new VaultRepository(paths);
            bool initialized = repo.IsInitialized();
            var counts = initialized ? repo.GetCounts() : new Core.Models.VaultEntryCounts(0, 0, 0, 0);
            var engineStatus = new EvaluationEngineLocator(paths).Inspect(cfg.CustomGgufPath);

            var doc = new
            {
                initialized,
                data_root = paths.DataRoot,
                security_mode = initialized && repo.GetStoredVaultKey().KdfKind == Crypto.VaultKeyWrapping.KdfKindArgon2Id ? "opsec" : "standard",
                counts = new
                {
                    pending = counts.Pending,
                    done = counts.Done,
                    shredded = counts.Shredded,
                    failed = counts.Failed,
                    total = counts.Total
                },
                engine_state = engineStatus.State.ToString().ToLowerInvariant(),
                engine_quant = engineStatus.Manifest?.Quant,
                daemon_running = NativeLauncherService.IsDaemonRunning(dataDir),
                last_evaluated_utc = cfg.LastEvaluatedUtc
            };

            WriteWinExeStdout(JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
            exitCode = 0;
            return true;
        }

        return false;
    }

    private static void FocusExistingMainWindow()
    {
        IntPtr hwnd = FindWindowW(null, Strings.Get("AppTitle"));
        if (hwnd == IntPtr.Zero)
            hwnd = FindWindowW(null, "Kerkenez Mental");
        if (hwnd != IntPtr.Zero)
        {
            ShowWindow(hwnd, 9 /* SW_RESTORE */);
            SetForegroundWindow(hwnd);
        }
    }

    private static uint ComputeFnv1a32(string s)
    {
        uint hash = 2166136261u;
        foreach (char ch in s)
        {
            hash ^= ch;
            hash *= 16777619u;
        }
        return hash;
    }

    private static string? ParseFlagValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private static void WriteWinExeStdout(string text)
    {
        const int STD_OUTPUT_HANDLE = -11;
        IntPtr handle = GetStdHandle(STD_OUTPUT_HANDLE);
        if (handle != IntPtr.Zero && handle != new IntPtr(-1))
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text + Environment.NewLine);
            if (WriteFile(handle, bytes, (uint)bytes.Length, out _, IntPtr.Zero))
                return;
        }

        try
        {
            Console.Out.WriteLine(text);
        }
        catch { /* no console attached */ }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
