using System.Text.RegularExpressions;
using System.Xml.Linq;
using KerkenezMental.UI.Localization;

namespace KerkenezMental.Tests;

public sealed partial class ThemeAndLocalizationTests
{
    [GeneratedRegex(@"#[0-9A-Fa-f]{6,8}\b")]
    private static partial Regex HexColorRegex();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "KerkenezMental.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate KerkenezMental.sln.");
    }

    [Fact]
    public void ViewsAndDialogs_ContainZeroHardcodedHexColors()
    {
        string root = FindRepoRoot();
        string uiDir = Path.Combine(root, "src", "KerkenezMental.UI");

        var xamlFiles = new List<string>
        {
            Path.Combine(uiDir, "MainWindow.xaml")
        };
        xamlFiles.AddRange(Directory.GetFiles(Path.Combine(uiDir, "Views"), "*.xaml"));
        xamlFiles.AddRange(Directory.GetFiles(Path.Combine(uiDir, "Dialogs"), "*.xaml"));

        foreach (string file in xamlFiles)
        {
            string content = File.ReadAllText(file);
            var matches = HexColorRegex().Matches(content);
            Assert.True(
                matches.Count == 0,
                $"File '{Path.GetFileName(file)}' contains hardcoded hex color literal(s): {string.Join(", ", matches.Select(m => m.Value))}");
        }
    }

    [Fact]
    public void ThemeTokensDoc_CoversEveryBrushInMentalThemeTokens()
    {
        string root = FindRepoRoot();
        string tokensPath = Path.Combine(root, "src", "KerkenezMental.UI", "Themes", "MentalThemeTokens.xaml");
        string docPath = Path.Combine(root, "docs", "theme-tokens.md");

        string docText = File.ReadAllText(docPath);
        var xdoc = XDocument.Load(tokensPath);
        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";

        var brushKeys = xdoc.Descendants()
            .Where(e => e.Name.LocalName.EndsWith("Brush", StringComparison.Ordinal))
            .Select(e => e.Attribute(xNs + "Key")?.Value)
            .Where(k => !string.IsNullOrEmpty(k))
            .ToList();

        Assert.NotEmpty(brushKeys);
        foreach (string? key in brushKeys)
        {
            Assert.Contains(key!, docText);
        }
    }

    [Fact]
    public void Localization_EnAndTrHaveFullParity_AndNeverExposeTierJargon()
    {
        var enKeys = Strings.En.Keys.OrderBy(static k => k, StringComparer.Ordinal).ToList();
        var trKeys = Strings.Tr.Keys.OrderBy(static k => k, StringComparer.Ordinal).ToList();
        Assert.Equal(enKeys, trKeys);

        foreach (var (k, v) in Strings.En.Concat(Strings.Tr))
        {
            Assert.DoesNotContain("Tier 1", v, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Tier 2", v, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Q4_K_M", v, StringComparison.OrdinalIgnoreCase);
        }
    }
}
