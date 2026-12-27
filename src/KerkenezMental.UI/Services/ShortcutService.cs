using System.IO;
using System.Runtime.InteropServices;

namespace KerkenezMental.UI.Services;

/// <summary>
/// Creates, reads, and heals Windows shortcuts (.lnk) for Kerkenez Mental.
/// Start Menu shortcuts live under %APPDATA%\Microsoft\Windows\Start Menu\Programs\Kerkenez\.
/// </summary>
public static class ShortcutService
{
    public const string ShortcutFileName = "Kerkenez Mental.lnk";
    public const string ShortcutDescription = "Kerkenez Mental - Private Local-First Journal";

    public static string StartMenuFolderPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        "Kerkenez");

    public static string StartMenuShortcutPath => Path.Combine(StartMenuFolderPath, ShortcutFileName);

    public static string StartupFolderShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        ShortcutFileName);

    public static string DesktopShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        ShortcutFileName);

    public static bool CreateShortcut(string shortcutPath, string targetExePath, string description = ShortcutDescription)
    {
        if (string.IsNullOrWhiteSpace(shortcutPath) || string.IsNullOrWhiteSpace(targetExePath))
            return false;

        object? shellObj = null;
        object? shortcutObj = null;
        try
        {
            string? dir = Path.GetDirectoryName(shortcutPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
                return false;

            shellObj = Activator.CreateInstance(shellType);
            if (shellObj is null)
                return false;

            dynamic shell = shellObj;
            shortcutObj = shell.CreateShortcut(shortcutPath);
            dynamic shortcut = shortcutObj;
            shortcut.TargetPath = targetExePath;
            shortcut.WorkingDirectory = Path.GetDirectoryName(targetExePath) ?? string.Empty;
            shortcut.Description = description;
            shortcut.IconLocation = targetExePath + ",0";
            shortcut.Save();
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (shortcutObj is not null && Marshal.IsComObject(shortcutObj))
                Marshal.FinalReleaseComObject(shortcutObj);
            if (shellObj is not null && Marshal.IsComObject(shellObj))
                Marshal.FinalReleaseComObject(shellObj);
        }
    }

    public static string? ReadShortcutTarget(string shortcutPath)
    {
        if (string.IsNullOrWhiteSpace(shortcutPath) || !File.Exists(shortcutPath))
            return null;

        object? shellObj = null;
        object? shortcutObj = null;
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
                return null;

            shellObj = Activator.CreateInstance(shellType);
            if (shellObj is null)
                return null;

            dynamic shell = shellObj;
            shortcutObj = shell.CreateShortcut(shortcutPath);
            dynamic shortcut = shortcutObj;
            string? target = shortcut.TargetPath as string;
            return string.IsNullOrWhiteSpace(target) ? null : target;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (shortcutObj is not null && Marshal.IsComObject(shortcutObj))
                Marshal.FinalReleaseComObject(shortcutObj);
            if (shellObj is not null && Marshal.IsComObject(shellObj))
                Marshal.FinalReleaseComObject(shellObj);
        }
    }

    public static bool CreateShortcuts(
        bool createStartMenu = true,
        bool createDesktop = true,
        string? exePathOverride = null)
    {
        string? exePath = exePathOverride ?? NativeLauncherService.ResolveHostExecutable() ?? Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return false;

        bool ok = true;
        if (createStartMenu)
            ok &= CreateShortcut(StartMenuShortcutPath, exePath);
        if (createDesktop)
            ok &= CreateShortcut(DesktopShortcutPath, exePath);
        return ok;
    }

    /// <summary>
    /// Heals ONLY shortcuts that already exist on disk if their TargetPath no longer matches
    /// <paramref name="currentExePath"/>. Never creates missing shortcuts.
    /// </summary>
    public static int HealExistingShortcuts(
        string currentExePath,
        IEnumerable<string>? candidateShortcutPaths = null)
    {
        if (string.IsNullOrWhiteSpace(currentExePath))
            return 0;

        string normalizedCurrent = Path.GetFullPath(currentExePath);
        var candidates = candidateShortcutPaths ??
        [
            StartMenuShortcutPath,
            StartupFolderShortcutPath,
            DesktopShortcutPath
        ];

        int healed = 0;
        foreach (string shortcutPath in candidates)
        {
            if (string.IsNullOrWhiteSpace(shortcutPath) || !File.Exists(shortcutPath))
                continue;

            string? existingTarget = ReadShortcutTarget(shortcutPath);
            bool matches = false;
            if (!string.IsNullOrWhiteSpace(existingTarget))
            {
                try
                {
                    matches = string.Equals(
                        Path.GetFullPath(existingTarget),
                        normalizedCurrent,
                        StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                    matches = false;
                }
            }

            if (!matches && CreateShortcut(shortcutPath, normalizedCurrent))
                healed++;
        }

        return healed;
    }
}
