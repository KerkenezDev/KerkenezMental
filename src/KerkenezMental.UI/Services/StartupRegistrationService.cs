using Microsoft.Win32;

namespace KerkenezMental.UI.Services;

/// <summary>
/// Manages per-user Windows login startup registration for the unified KerkenezMental.exe
/// running in <c>--daemon</c> mode under HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// </summary>
public static class StartupRegistrationService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "KerkenezMentalDaemon";

    public static bool IsRegistered()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(ValueName) is string s && !string.IsNullOrWhiteSpace(s);
    }

    public static bool SetEnabled(bool enable, string? dataDirOverride = null)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);

        if (!enable)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            return true;
        }

        string? hostExe = NativeLauncherService.ResolveHostExecutable();
        if (hostExe is null)
            return false;

        string command = $"\"{hostExe}\" --daemon";
        if (!string.IsNullOrWhiteSpace(dataDirOverride))
            command += $" --data-dir \"{dataDirOverride}\"";

        key.SetValue(ValueName, command, RegistryValueKind.String);
        return true;
    }
}
