using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace KerkenezMental.UI.Services;

/// <summary>
/// Self-heals registry install/executable entries, the HKCU Run daemon entry (if enabled),
/// and any existing Start Menu / Startup / Desktop shortcuts when KerkenezMental launches
/// from a new directory. Always targets the unified standalone <c>KerkenezMental.exe</c>.
/// </summary>
public static class AppLocationHealingService
{
    public const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\KerkenezMental";
    public const string AppInfoKeyPath = @"Software\Kerkenez\Mental";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static string CurrentVersion
    {
        get
        {
            try
            {
                string? infoVer = typeof(AppLocationHealingService).Assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                    .InformationalVersion;
                if (!string.IsNullOrWhiteSpace(infoVer))
                {
                    int plusIdx = infoVer.IndexOf('+');
                    string clean = (plusIdx > 0 ? infoVer[..plusIdx] : infoVer).Trim();
                    if (!string.IsNullOrEmpty(clean))
                        return clean;
                }
            }
            catch { }

            var ver = typeof(AppLocationHealingService).Assembly.GetName().Version;
            return ver is null ? "0.1.0" : $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
        }
    }

    public static void HealOnStartup(string? exePathOverride = null, string? dataDirOverride = null)
    {
        try
        {
            string? uiAppPath = Environment.ProcessPath;
            string? hostExePath = exePathOverride ?? NativeLauncherService.ResolveHostExecutable() ?? uiAppPath;
            if (string.IsNullOrWhiteSpace(hostExePath) ||
                !File.Exists(hostExePath) ||
                !hostExePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string exeName = Path.GetFileName(hostExePath);
            if (exeName.StartsWith("testhost", StringComparison.OrdinalIgnoreCase) ||
                exeName.StartsWith("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string installDir = Path.GetDirectoryName(hostExePath) ?? string.Empty;

            // 1. Heal HKCU\Software\Kerkenez\Mental location metadata.
            using (var appKey = Registry.CurrentUser.CreateSubKey(AppInfoKeyPath, writable: true))
            {
                appKey.SetValue("InstallLocation", installDir, RegistryValueKind.String);
                appKey.SetValue("ExecutablePath", hostExePath, RegistryValueKind.String);
                appKey.SetValue("Version", CurrentVersion, RegistryValueKind.String);
                if (!string.IsNullOrWhiteSpace(uiAppPath) && File.Exists(uiAppPath))
                    appKey.SetValue("UiAppPath", uiAppPath, RegistryValueKind.String);
            }

            // 2. Heal HKCU Uninstall entry for Windows Installed Apps.
            using (var uninstallKey = Registry.CurrentUser.CreateSubKey(UninstallKeyPath, writable: true))
            {
                uninstallKey.SetValue("DisplayName", "Kerkenez Mental", RegistryValueKind.String);
                uninstallKey.SetValue("DisplayVersion", CurrentVersion, RegistryValueKind.String);
                uninstallKey.SetValue("Publisher", "KerkenezDev", RegistryValueKind.String);
                uninstallKey.SetValue("InstallLocation", installDir, RegistryValueKind.String);
                uninstallKey.SetValue("DisplayIcon", hostExePath + ",0", RegistryValueKind.String);
                uninstallKey.SetValue("URLInfoAbout", "https://github.com/KerkenezDev/KerkenezMental", RegistryValueKind.String);
                uninstallKey.SetValue("NoModify", 1, RegistryValueKind.DWord);
                uninstallKey.SetValue("NoRepair", 1, RegistryValueKind.DWord);

                string uninstallScript = Path.Combine(installDir, "scripts", "uninstall.ps1");
                if (File.Exists(uninstallScript))
                {
                    uninstallKey.SetValue(
                        "UninstallString",
                        $"pwsh.exe -NoProfile -ExecutionPolicy Bypass -File \"{uninstallScript}\"",
                        RegistryValueKind.String);
                }
            }

            // 3. Heal HKCU Run startup daemon entry if enabled.
            if (StartupRegistrationService.IsRegistered())
            {
                using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
                string? existingRun = runKey?.GetValue(StartupRegistrationService.ValueName) as string;
                string expectedCmd = string.IsNullOrWhiteSpace(dataDirOverride)
                    ? $"\"{hostExePath}\" --daemon"
                    : $"\"{hostExePath}\" --daemon --data-dir \"{dataDirOverride}\"";

                if (!string.Equals(existingRun, expectedCmd, StringComparison.OrdinalIgnoreCase))
                {
                    StartupRegistrationService.SetEnabled(true, dataDirOverride);
                }
            }

            // 4. Heal ONLY existing Start Menu / Startup / Desktop shortcuts if moved.
            ShortcutService.HealExistingShortcuts(hostExePath);
        }
        catch
        {
            // Location healing must never block app launch.
        }
    }
}
