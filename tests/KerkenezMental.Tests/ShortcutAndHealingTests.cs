using KerkenezMental.Core.Config;
using KerkenezMental.UI.Services;

namespace KerkenezMental.Tests;

public sealed class ShortcutAndHealingTests : IDisposable
{
    private readonly string _tempDir;

    public ShortcutAndHealingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "KerkenezMentalShortcutTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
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

    [Fact]
    public void HealExistingShortcuts_UpdatesOnlyExisting_AndIsIdempotent()
    {
        string oldExe = Path.Combine(_tempDir, "OldLocation", "KerkenezMental.exe");
        string newExe = Path.Combine(_tempDir, "NewLocation", "KerkenezMental.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(oldExe)!);
        Directory.CreateDirectory(Path.GetDirectoryName(newExe)!);
        File.WriteAllBytes(oldExe, [0]);
        File.WriteAllBytes(newExe, [0]);

        string existingLnk = Path.Combine(_tempDir, "Kerkenez Mental.lnk");
        string missingLnk = Path.Combine(_tempDir, "DoesNotExist.lnk");

        Assert.True(ShortcutService.CreateShortcut(existingLnk, oldExe));
        Assert.Equal(Path.GetFullPath(oldExe), Path.GetFullPath(ShortcutService.ReadShortcutTarget(existingLnk)!), ignoreCase: true);

        int healedFirst = ShortcutService.HealExistingShortcuts(newExe, [existingLnk, missingLnk]);
        Assert.Equal(1, healedFirst);
        Assert.Equal(Path.GetFullPath(newExe), Path.GetFullPath(ShortcutService.ReadShortcutTarget(existingLnk)!), ignoreCase: true);
        Assert.False(File.Exists(missingLnk));

        int healedSecond = ShortcutService.HealExistingShortcuts(newExe, [existingLnk, missingLnk]);
        Assert.Equal(0, healedSecond);
    }

    [Fact]
    public void AppContextState_IsFirstLaunch_OnlyWhenConfigDoesNotExist()
    {
        string dataDir = Path.Combine(_tempDir, "vaultdata");
        var paths = new MentalPaths(dataRoot: dataDir, engineRoot: Path.Combine(_tempDir, "engine"));

        using (var first = new AppContextState(paths))
        {
            Assert.True(first.IsFirstLaunch);
            Assert.True(File.Exists(paths.ConfigPath));
        }

        using (var second = new AppContextState(paths))
        {
            Assert.False(second.IsFirstLaunch);
        }
    }
}
