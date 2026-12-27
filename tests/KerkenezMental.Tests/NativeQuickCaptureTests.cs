using System.Diagnostics;
using System.Globalization;
using System.Text;
using KerkenezMental.Core.Config;
using KerkenezMental.Crypto;
using KerkenezMental.Storage;
using KerkenezMental.UI.Services;

namespace KerkenezMental.Tests;

public sealed class NativeQuickCaptureTests : IDisposable
{
    private static readonly Argon2Params FastArgon2 = new(MemoryKiB: 8192, Iterations: 1, Parallelism: 1, SaltLength: 16);
    private readonly string _tempDir;
    private readonly MentalPaths _paths;

    public NativeQuickCaptureTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "KerkenezMentalNativeTests_" + Guid.NewGuid().ToString("N"));
        _paths = new MentalPaths(dataRoot: _tempDir, engineRoot: Path.Combine(_tempDir, "engine"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { /* best-effort */ }
    }

    private static string FindUnifiedHostExe()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "native", "build", "bin", "KerkenezMental.exe");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Unified KerkenezMental.exe not found. Run scripts/build-native.ps1 first.");
    }

    [Fact]
    public async Task UnifiedOverlay_SealsKmd1IntoLockedOpSecVault_DecryptsByteForByteInCSharp()
    {
        string hostExe = FindUnifiedHostExe();

        var repo = new VaultRepository(_paths);
        repo.InitializeVaultOpSec("native-opsec-passphrase", FastArgon2);

        const string sample = "Gece 02:45 — çok yorgunum 😔 but staying calm";

        var psi = new ProcessStartInfo
        {
            FileName = hostExe,
            WorkingDirectory = Path.GetDirectoryName(hostExe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("--overlay");
        psi.ArgumentList.Add("--data-dir");
        psi.ArgumentList.Add(_tempDir);
        psi.ArgumentList.Add("--seal-stdin");

        using var proc = Process.Start(psi)!;
        byte[] utf8 = Encoding.UTF8.GetBytes(sample);
        await proc.StandardInput.BaseStream.WriteAsync(utf8);
        await proc.StandardInput.BaseStream.FlushAsync();
        proc.StandardInput.Close();

        string stdout = await proc.StandardOutput.ReadToEndAsync();
        await proc.WaitForExitAsync();

        Assert.Equal(0, proc.ExitCode);
        Assert.StartsWith("SEALED:", stdout.Trim(), StringComparison.Ordinal);

        repo.Database.CheckpointTruncate();
        string rawDb = Encoding.UTF8.GetString(File.ReadAllBytes(_paths.VaultDbPath));
        Assert.DoesNotContain("yorgunum", rawDb);
        Assert.DoesNotContain("staying calm", rawDb);

        using var session = new VaultSession(repo);
        session.UnlockOpSec("native-opsec-passphrase");
        var entries = session.GetDecryptedRawEntries();
        Assert.Single(entries);
        Assert.Equal(sample, entries[0].Text);
        Assert.Equal(sample.Length, entries[0].CharCount);
        Assert.Equal(9, entries[0].WordCount);
    }

    [Theory]
    [InlineData("--no-tray")]
    [InlineData("--tray")]
    public async Task UnifiedDaemon_MeetsIdleRamBudgetAndStopsCleanly(string trayFlag)
    {
        string hostExe = FindUnifiedHostExe();

        var startPsi = new ProcessStartInfo
        {
            FileName = hostExe,
            WorkingDirectory = Path.GetDirectoryName(hostExe)!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startPsi.ArgumentList.Add("--daemon");
        startPsi.ArgumentList.Add("--data-dir");
        startPsi.ArgumentList.Add(_tempDir);
        startPsi.ArgumentList.Add("--hotkey");
        startPsi.ArgumentList.Add("Ctrl+Alt+Shift+F9");
        startPsi.ArgumentList.Add(trayFlag);

        using var daemon = Process.Start(startPsi)!;
        try
        {
            await Task.Delay(500);
            daemon.Refresh();
            Assert.False(daemon.HasExited, daemon.HasExited ? $"Daemon exited early with code {daemon.ExitCode}" : "Daemon exited early.");

            long privateBytes = daemon.PrivateMemorySize64;
            const long maxBudgetBytes = 2L * 1024L * 1024L;
            Assert.True(
                privateBytes <= maxBudgetBytes,
                $"Daemon ({trayFlag}) PrivateMemorySize64 was {privateBytes / 1024.0:F1} KB ({privateBytes / (1024.0 * 1024.0):F2} MB), exceeding 2.00 MB budget.");
        }
        finally
        {
            var stopPsi = new ProcessStartInfo
            {
                FileName = hostExe,
                WorkingDirectory = Path.GetDirectoryName(hostExe)!,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            stopPsi.ArgumentList.Add("--daemon-stop");
            stopPsi.ArgumentList.Add("--data-dir");
            stopPsi.ArgumentList.Add(_tempDir);

            using var stopper = Process.Start(stopPsi)!;
            await stopper.WaitForExitAsync();

            if (!daemon.HasExited)
            {
                bool exited = daemon.WaitForExit(3000);
                if (!exited)
                    daemon.Kill(entireProcessTree: true);
                Assert.True(exited, "Daemon did not exit cleanly on --daemon-stop.");
            }
        }
    }

    [Fact]
    public async Task UnifiedOverlay_MeetsColdStartLatencyBudget()
    {
        string hostExe = FindUnifiedHostExe();

        var psi = new ProcessStartInfo
        {
            FileName = hostExe,
            WorkingDirectory = Path.GetDirectoryName(hostExe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("--overlay");
        psi.ArgumentList.Add("--data-dir");
        psi.ArgumentList.Add(_tempDir);
        psi.ArgumentList.Add("--benchmark-startup");

        using var proc = Process.Start(psi)!;
        string stdout = await proc.StandardOutput.ReadToEndAsync();
        await proc.WaitForExitAsync();

        Assert.Equal(0, proc.ExitCode);
        string line = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(l => l.StartsWith("STARTUP_MS=", StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Missing STARTUP_MS line in output: '{stdout}'");

        double startupMs = double.Parse(line["STARTUP_MS=".Length..], CultureInfo.InvariantCulture);
        Assert.True(startupMs < 150.0, $"Overlay cold startup was {startupMs:F2} ms, exceeding 150 ms budget.");
    }

    [Fact]
    public void MentalConfigStore_SavesHotkeyWithoutUnicodeEscaping()
    {
        var store = new MentalConfigStore(_paths);
        var cfg = new MentalConfig { Hotkey = "Ctrl+Alt+M" };
        store.Save(cfg);

        string json = File.ReadAllText(_paths.ConfigPath);
        Assert.Contains("\"hotkey\": \"Ctrl+Alt+M\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u002B", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UnifiedDaemon_StaysAliveWithTrayOnHotkeyConflict_AndDecodesUnicodeEscape()
    {
        const string testHotkey = "Ctrl+Alt+Shift+F10";
        string dir1 = Path.Combine(_tempDir, "holder");
        string dir2 = Path.Combine(_tempDir, "conflict");
        Directory.CreateDirectory(dir1);
        Directory.CreateDirectory(dir2);

        // Write legacy System.Text.Json escaped hotkey to prove native reader decodes \u002B.
        File.WriteAllText(
            Path.Combine(dir2, "config.json"),
            """
            {
              "hotkey": "Ctrl\u002BAlt\u002BShift\u002BF10",
              "daemon_enabled": true,
              "daemon_show_tray_icon": true
            }
            """);

        try
        {
            var holderState = await NativeLauncherService.StartDaemonAndWaitAsync(dir1, testHotkey, showTray: false, timeoutMs: 2500);
            Assert.Equal(DaemonRuntimeState.Running, holderState);

            // Do not pass --hotkey so daemon2 reads the escaped \u002B value from config.json.
            var conflictState = await NativeLauncherService.StartDaemonAndWaitAsync(dir2, hotkey: null, showTray: true, timeoutMs: 2500);
            Assert.Equal(DaemonRuntimeState.RunningHotkeyConflict, conflictState);
            Assert.Equal(DaemonRuntimeState.RunningHotkeyConflict, NativeLauncherService.GetDaemonState(dir2));

            Assert.True(NativeLauncherService.StopDaemon(dir2));
            Assert.Equal(DaemonRuntimeState.Stopped, NativeLauncherService.GetDaemonState(dir2));
        }
        finally
        {
            NativeLauncherService.StopDaemon(dir2);
            NativeLauncherService.StopDaemon(dir1);
        }
    }
}
