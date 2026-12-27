using System.Text.RegularExpressions;

namespace KerkenezMental.Core.Reflection;

public sealed record ParsedReflectionBlocks(string? Takeaway, string? ContinuitySummary);

public static partial class ReflectionResponseParser
{
    [GeneratedRegex(@"(?ims)^#{1,4}\s*(?:Takeaway|Ana Çıkarım|Çıkarım)\s*$\r?\n(?<body>.+?)(?=^#{1,4}\s|\z)")]
    private static partial Regex TakeawayRegex();

    [GeneratedRegex(@"(?ims)^#{1,4}\s*(?:Continuity Summary|Süreklilik Özeti)\s*$\r?\n(?<body>.+?)(?=^#{1,4}\s|\z)")]
    private static partial Regex ContinuityRegex();

    public static ParsedReflectionBlocks Parse(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return new ParsedReflectionBlocks(null, null);

        string? takeaway = CleanMatch(TakeawayRegex().Match(markdown));
        string? continuity = CleanMatch(ContinuityRegex().Match(markdown));
        return new ParsedReflectionBlocks(takeaway, continuity);
    }

    private static string? CleanMatch(Match match)
    {
        if (!match.Success)
            return null;

        string value = match.Groups["body"].Value.Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
