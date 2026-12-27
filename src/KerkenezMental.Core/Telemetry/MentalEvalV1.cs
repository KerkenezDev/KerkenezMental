using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace KerkenezMental.Core.Telemetry;

public static partial class MentalEvalV1
{
    public const string SchemaVersion = "mental-eval.v1";

    public static readonly IReadOnlyList<string> Axes = ["M", "E", "T", "I", "O", "F", "R"];

    public static readonly IReadOnlyList<string> DomainCodes =
    [
        "BD", "CRT", "ENV", "FN", "ISO", "NON", "OVR", "REC", "RL", "SL", "SLF", "ST", "WK"
    ];

    public static readonly IReadOnlyList<string> PatternCodes =
    [
        "AVD", "CAT", "CON", "COP", "DEN", "NEU", "PHY", "RUM", "SLB", "VNT", "WIN"
    ];

    public static readonly IReadOnlySet<string> DomainSet =
        new HashSet<string>(DomainCodes, StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> PatternSet =
        new HashSet<string>(PatternCodes, StringComparer.Ordinal);

    public const string SoloDomainCode = "NON";
    public const string SoloPatternCode = "NEU";

    public static string LoadEmbeddedGrammar() =>
        ReadEmbeddedText("KerkenezMental.Core.Assets.grammars.mental-eval.v1.gbnf");

    public static string LoadEmbeddedSystemPrompt() =>
        ReadEmbeddedText("KerkenezMental.Core.Assets.prompts.mental_eval.system.txt");

    private static string ReadEmbeddedText(string resourceName)
    {
        var assembly = typeof(MentalEvalV1).GetTypeInfo().Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded resource not found: {resourceName}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

public sealed record MentalEvalRecord(
    int M,
    int E,
    int T,
    int I,
    int O,
    int F,
    int R,
    IReadOnlyList<string> Domains,
    IReadOnlyList<string> Patterns)
{
    public int GetAxis(string axis) => axis switch
    {
        "M" => M,
        "E" => E,
        "T" => T,
        "I" => I,
        "O" => O,
        "F" => F,
        "R" => R,
        _ => throw new ArgumentOutOfRangeException(nameof(axis), axis, "Unknown axis code.")
    };

    public static bool IsValidAxisValue(int value) => value is >= 0 and <= 9;
}

public static partial class MentalEvalParser
{
    [GeneratedRegex(
        @"^M([0-9]) E([0-9]) T([0-9]) I([0-9]) O([0-9]) F([0-9]) R([0-9]) \| D:([A-Z]{2,3}(?:,[A-Z]{2,3}){0,2}) \| P:([A-Z]{3}(?:,[A-Z]{3}){0,2})$",
        RegexOptions.CultureInvariant)]
    private static partial Regex RawLineRegex();

    /// <summary>
    /// Strictly validates a raw line returned by llama-server.exe against mental-eval.v1.
    /// Rejects &lt;think&gt; blocks, extra prose/lines, unknown/duplicate/unsorted tags,
    /// NON/NEU combined with other tags, or any PII leakage outside the closed grammar.
    /// </summary>
    public static bool TryParseRawModelOutput(
        string? raw,
        out MentalEvalRecord? record,
        out string? error,
        bool requireSorted = true)
    {
        record = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "Model output is empty.";
            return false;
        }

        if (raw.Contains("<think", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("</think>", StringComparison.OrdinalIgnoreCase))
        {
            error = "Model output contains forbidden thinking tag.";
            return false;
        }

        string trimmed = raw.Trim();
        if (trimmed.Contains('\n') || trimmed.Contains('\r'))
        {
            error = "Model output must be exactly one line.";
            return false;
        }

        var match = RawLineRegex().Match(trimmed);
        if (!match.Success)
        {
            error = "Model output does not match mental-eval.v1 wire syntax.";
            return false;
        }

        int m = match.Groups[1].Value[0] - '0';
        int e = match.Groups[2].Value[0] - '0';
        int t = match.Groups[3].Value[0] - '0';
        int i = match.Groups[4].Value[0] - '0';
        int o = match.Groups[5].Value[0] - '0';
        int f = match.Groups[6].Value[0] - '0';
        int r = match.Groups[7].Value[0] - '0';

        string[] domains = match.Groups[8].Value.Split(',');
        string[] patterns = match.Groups[9].Value.Split(',');

        if (!ValidateTags(domains, MentalEvalV1.DomainSet, MentalEvalV1.SoloDomainCode, "domain", requireSorted, out error))
            return false;

        if (!ValidateTags(patterns, MentalEvalV1.PatternSet, MentalEvalV1.SoloPatternCode, "pattern", requireSorted, out error))
            return false;

        record = new MentalEvalRecord(m, e, t, i, o, f, r, domains, patterns);
        error = null;
        return true;
    }

    /// <summary>
    /// Parses a raw line from llama-server.exe and canonicalizes harmless GBNF-permitted
    /// duplicate/unsorted valid tags (matching training/schema.py canonicalize_tags).
    /// Still strictly rejects empty output, &lt;think&gt; tags, multiline/prose/PII,
    /// out-of-range digits, and any unknown domain or pattern code.
    /// </summary>
    public static bool TryParseAndCanonicalizeModelOutput(
        string? raw,
        out MentalEvalRecord? record,
        out string? error)
    {
        record = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "Model output is empty.";
            return false;
        }

        if (raw.Contains("<think", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("</think>", StringComparison.OrdinalIgnoreCase))
        {
            error = "Model output contains forbidden thinking tag.";
            return false;
        }

        string trimmed = raw.Trim();
        if (trimmed.Contains('\n') || trimmed.Contains('\r'))
        {
            error = "Model output must be exactly one line.";
            return false;
        }

        var match = RawLineRegex().Match(trimmed);
        if (!match.Success)
        {
            error = "Model output does not match mental-eval.v1 wire syntax.";
            return false;
        }

        int m = match.Groups[1].Value[0] - '0';
        int e = match.Groups[2].Value[0] - '0';
        int t = match.Groups[3].Value[0] - '0';
        int i = match.Groups[4].Value[0] - '0';
        int o = match.Groups[5].Value[0] - '0';
        int f = match.Groups[6].Value[0] - '0';
        int r = match.Groups[7].Value[0] - '0';

        string[] rawDomains = match.Groups[8].Value.Split(',');
        string[] rawPatterns = match.Groups[9].Value.Split(',');

        if (!CanonicalizeTags(rawDomains, MentalEvalV1.DomainSet, MentalEvalV1.SoloDomainCode, "domain", out List<string>? domains, out error) || domains is null)
            return false;

        if (!CanonicalizeTags(rawPatterns, MentalEvalV1.PatternSet, MentalEvalV1.SoloPatternCode, "pattern", out List<string>? patterns, out error) || patterns is null)
            return false;

        record = new MentalEvalRecord(m, e, t, i, o, f, r, domains, patterns);
        error = null;
        return true;
    }

    private static bool CanonicalizeTags(
        string[] tags,
        IReadOnlySet<string> allowed,
        string soloCode,
        string kind,
        out List<string>? canonical,
        out string? error)
    {
        canonical = null;
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (string tag in tags)
        {
            string code = tag.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(code))
                continue;
            if (!allowed.Contains(code))
            {
                error = $"Unknown {kind} code '{code}'.";
                return false;
            }
            unique.Add(code);
        }

        if (unique.Count == 0)
        {
            error = $"Expected 1-3 {kind} codes, got 0.";
            return false;
        }

        if (unique.Contains(soloCode))
        {
            if (unique.Count > 1)
                unique.Remove(soloCode);
            else
            {
                canonical = [soloCode];
                error = null;
                return true;
            }
        }

        canonical = unique.OrderBy(static s => s, StringComparer.Ordinal).Take(3).ToList();
        error = null;
        return true;
    }

    private static bool ValidateTags(
        string[] tags,
        IReadOnlySet<string> allowed,
        string soloCode,
        string kind,
        bool requireSorted,
        out string? error)
    {
        if (tags.Length is < 1 or > 3)
        {
            error = $"Expected 1-3 {kind} codes, got {tags.Length}.";
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string tag in tags)
        {
            if (!allowed.Contains(tag))
            {
                error = $"Unknown {kind} code '{tag}'.";
                return false;
            }
            if (!seen.Add(tag))
            {
                error = $"Duplicate {kind} code '{tag}'.";
                return false;
            }
        }

        if (seen.Contains(soloCode) && tags.Length > 1)
        {
            error = $"{kind} code '{soloCode}' must appear alone.";
            return false;
        }

        if (requireSorted)
        {
            for (int idx = 1; idx < tags.Length; idx++)
            {
                if (string.CompareOrdinal(tags[idx - 1], tags[idx]) > 0)
                {
                    error = $"{kind} codes must be sorted alphabetically.";
                    return false;
                }
            }
        }

        error = null;
        return true;
    }
}

public static class MentalEvalFormatter
{
    public static string FormatRawLine(MentalEvalRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        var domains = CanonicalizeAndValidate(record.Domains, MentalEvalV1.DomainSet, MentalEvalV1.SoloDomainCode, "domain");
        var patterns = CanonicalizeAndValidate(record.Patterns, MentalEvalV1.PatternSet, MentalEvalV1.SoloPatternCode, "pattern");

        ValidateAxis(record.M, "M");
        ValidateAxis(record.E, "E");
        ValidateAxis(record.T, "T");
        ValidateAxis(record.I, "I");
        ValidateAxis(record.O, "O");
        ValidateAxis(record.F, "F");
        ValidateAxis(record.R, "R");

        return string.Create(
            CultureInfo.InvariantCulture,
            $"M{record.M} E{record.E} T{record.T} I{record.I} O{record.O} F{record.F} R{record.R} | D:{string.Join(',', domains)} | P:{string.Join(',', patterns)}");
    }

    public static string FormatExportWireLine(
        DateTimeOffset timestamp,
        MentalEvalRecord eval,
        int charCount,
        TimeSpan? gapSincePrevious,
        string? whoToken = null)
    {
        if (charCount < 0)
            throw new ArgumentOutOfRangeException(nameof(charCount), "Character count cannot be negative.");

        string stamp = timestamp.ToString("yyMMdd'T'HHmm", CultureInfo.InvariantCulture);
        string coreLine = FormatRawLine(eval);
        string gapToken = FormatGapToken(gapSincePrevious);
        if (!string.IsNullOrWhiteSpace(whoToken))
            return string.Create(CultureInfo.InvariantCulture, $"{stamp} | {coreLine} | L:{charCount} G:{gapToken} | WHO:{whoToken.Trim()}");

        return string.Create(CultureInfo.InvariantCulture, $"{stamp} | {coreLine} | L:{charCount} G:{gapToken}");
    }

    public static string FormatGapToken(TimeSpan? gapSincePrevious)
    {
        if (gapSincePrevious is null)
            return "-";

        TimeSpan gap = gapSincePrevious.Value;
        if (gap < TimeSpan.Zero)
            gap = TimeSpan.Zero;

        if (gap.TotalMinutes < 60)
        {
            int mins = Math.Max(0, (int)Math.Round(gap.TotalMinutes, MidpointRounding.AwayFromZero));
            return string.Create(CultureInfo.InvariantCulture, $"{mins}m");
        }

        if (gap.TotalHours < 48)
        {
            int hours = Math.Max(1, (int)Math.Round(gap.TotalHours, MidpointRounding.AwayFromZero));
            return string.Create(CultureInfo.InvariantCulture, $"{hours}h");
        }

        int days = Math.Max(1, (int)Math.Round(gap.TotalDays, MidpointRounding.AwayFromZero));
        return string.Create(CultureInfo.InvariantCulture, $"{days}d");
    }

    private static void ValidateAxis(int value, string name)
    {
        if (!MentalEvalRecord.IsValidAxisValue(value))
            throw new ArgumentOutOfRangeException(name, value, $"Axis '{name}' must be in range 0..9.");
    }

    private static List<string> CanonicalizeAndValidate(
        IReadOnlyList<string> tags,
        IReadOnlySet<string> allowed,
        string soloCode,
        string kind)
    {
        ArgumentNullException.ThrowIfNull(tags);
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in tags)
        {
            string code = raw.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(code))
                continue;
            if (!allowed.Contains(code))
                throw new ArgumentException($"Unknown {kind} code '{code}'.", nameof(tags));
            unique.Add(code);
        }

        if (unique.Count == 0)
            throw new ArgumentException($"At least one {kind} code is required.", nameof(tags));

        if (unique.Contains(soloCode))
        {
            if (unique.Count > 1)
                unique.Remove(soloCode);
            else
                return [soloCode];
        }

        return unique.OrderBy(static s => s, StringComparer.Ordinal).Take(3).ToList();
    }
}
