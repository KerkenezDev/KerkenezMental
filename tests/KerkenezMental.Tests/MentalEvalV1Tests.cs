using KerkenezMental.Core.Models;
using KerkenezMental.Core.Reflection;
using KerkenezMental.Core.Telemetry;

namespace KerkenezMental.Tests;

public sealed class MentalEvalV1Tests
{
    [Fact]
    public void ShippedCodebooks_MatchEvaluationEngineV1()
    {
        Assert.Equal(7, MentalEvalV1.Axes.Count);
        Assert.Equal(13, MentalEvalV1.DomainCodes.Count);
        Assert.Equal(11, MentalEvalV1.PatternCodes.Count);
        Assert.DoesNotContain("WIN", MentalEvalV1.DomainSet);
        Assert.Contains("WIN", MentalEvalV1.PatternSet);
        Assert.Contains("NON", MentalEvalV1.DomainSet);
        Assert.Contains("NEU", MentalEvalV1.PatternSet);
    }

    [Fact]
    public void EmbeddedGrammarAndPrompt_LoadCleanly()
    {
        string grammar = MentalEvalV1.LoadEmbeddedGrammar();
        string prompt = MentalEvalV1.LoadEmbeddedSystemPrompt();

        Assert.Contains("\"WIN\"", grammar);
        Assert.Contains("pattern-code ::=", grammar);
        Assert.Contains("mental-eval.v1", prompt);
    }

    [Theory]
    [InlineData("M2 E3 T8 I4 O7 F5 R1 | D:SL,WK | P:AVD,RUM")]
    [InlineData("M8 E7 T1 I0 O1 F0 R9 | D:REC | P:COP,WIN")]
    [InlineData("M5 E5 T2 I1 O2 F1 R5 | D:NON | P:NEU")]
    [InlineData("M0 E0 T9 I9 O9 F9 R0 | D:FN,ISO,OVR | P:CAT,DEN,VNT")]
    public void TryParseRawModelOutput_AcceptsValidShippedLines(string line)
    {
        bool ok = MentalEvalParser.TryParseRawModelOutput(line, out MentalEvalRecord? record, out string? error);
        Assert.True(ok, error);
        Assert.NotNull(record);
        Assert.Equal(line, MentalEvalFormatter.FormatRawLine(record!));
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("<think>hmm</think>M5 E5 T2 I1 O2 F1 R5 | D:NON | P:NEU", "thinking")]
    [InlineData("M2 E3 T8 I4 O7 F5 R1 | D:WIN | P:RUM", "Unknown domain code")]
    [InlineData("M2 E3 T8 I4 O7 F5 R1 | D:NON,WK | P:RUM", "alone")]
    [InlineData("M2 E3 T8 I4 O7 F5 R1 | D:WK | P:NEU,RUM", "alone")]
    [InlineData("M2 E3 T8 I4 O7 F5 R1 | D:WK,SL | P:RUM", "sorted")]
    [InlineData("M2 E3 T8 I4 O7 F5 R1 | D:WK | P:RUM,AVD", "sorted")]
    [InlineData("M2 E3 T8 I4 O7 F5 R1 | D:WK,WK | P:RUM", "Duplicate")]
    [InlineData("M2 E3 T8 I4 O7 F5 R1 | D:WK | P:RUM\nExtra prose with John", "one line")]
    [InlineData("M10 E3 T8 I4 O7 F5 R1 | D:WK | P:RUM", "syntax")]
    [InlineData("261226T2345 | M2 E3 T8 I4 O7 F5 R1 | D:SL,WK | P:AVD,RUM | L:380 G:14m", "syntax")]
    public void TryParseRawModelOutput_RejectsInvalidOrDriftingLines(string raw, string expectedReasonFragment)
    {
        bool ok = MentalEvalParser.TryParseRawModelOutput(raw, out MentalEvalRecord? record, out string? error);
        Assert.False(ok);
        Assert.Null(record);
        Assert.NotNull(error);
        Assert.Contains(expectedReasonFragment, error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FormatExportWireLine_FormatsTimestampAndGapsDeterministically()
    {
        var rec = new MentalEvalRecord(2, 3, 8, 4, 7, 5, 1, ["SL", "WK"], ["AVD", "RUM"]);
        var ts = new DateTimeOffset(2026, 12, 26, 23, 45, 0, TimeSpan.Zero);

        Assert.Equal("261226T2345 | M2 E3 T8 I4 O7 F5 R1 | D:SL,WK | P:AVD,RUM | L:380 G:-",
            MentalEvalFormatter.FormatExportWireLine(ts, rec, 380, null));
        Assert.Equal("261226T2345 | M2 E3 T8 I4 O7 F5 R1 | D:SL,WK | P:AVD,RUM | L:380 G:14m",
            MentalEvalFormatter.FormatExportWireLine(ts, rec, 380, TimeSpan.FromMinutes(14)));
        Assert.Equal("261226T2345 | M2 E3 T8 I4 O7 F5 R1 | D:SL,WK | P:AVD,RUM | L:380 G:6h",
            MentalEvalFormatter.FormatExportWireLine(ts, rec, 380, TimeSpan.FromHours(6)));
        Assert.Equal("261226T2345 | M2 E3 T8 I4 O7 F5 R1 | D:SL,WK | P:AVD,RUM | L:380 G:3d",
            MentalEvalFormatter.FormatExportWireLine(ts, rec, 380, TimeSpan.FromDays(3)));
    }

    [Fact]
    public void ReflectionBundleAndParser_UseShippedCodebookAndRoundTripBlocks()
    {
        var rec = new MentalEvalRecord(6, 5, 3, 1, 2, 1, 7, ["REC", "WK"], ["COP", "WIN"]);
        var payload = new DecryptedEvaluationPayload(
            CodedLine: MentalEvalFormatter.FormatRawLine(rec),
            EntryCreatedUtc: new DateTimeOffset(2026, 12, 20, 18, 30, 0, TimeSpan.Zero),
            WordCount: 40,
            CharCount: 220,
            WasWindowed: false,
            EvalRecord: rec);
        var items = new[]
        {
            new DecryptedEvaluationItem("e1", "r1", payload.EntryCreatedUtc, MentalEvalV1.SchemaVersion, "kerkenez-eval-qwen3-1.7b-IQ4_XS", payload)
        };

        string bundle = ReflectionBundleBuilder.BuildBundle(items, "en", "Last month felt tense around deadlines.");
        Assert.Contains("`WIN` small win", bundle);
        Assert.Contains("Last month felt tense around deadlines.", bundle);
        Assert.Contains("| L:220 G:-", bundle);

        string mockReply = """
            ### Overview
            Things looked calmer this week.

            ### Takeaway
            Short evening walks consistently lifted tension.

            ### Continuity Summary
            Overall recovery trend improved compared to November.
            """;
        var parsed = ReflectionResponseParser.Parse(mockReply);
        Assert.Equal("Short evening walks consistently lifted tension.", parsed.Takeaway);
        Assert.Equal("Overall recovery trend improved compared to November.", parsed.ContinuitySummary);
    }

    [Theory]
    [InlineData("M3 E3 T7 I3 O6 F4 R2 | D:ST,ST | P:RUM", "M3 E3 T7 I3 O6 F4 R2 | D:ST | P:RUM")]
    [InlineData("M3 E3 T7 I3 O6 F4 R2 | D:WK,SL | P:RUM,AVD,RUM", "M3 E3 T7 I3 O6 F4 R2 | D:SL,WK | P:AVD,RUM")]
    [InlineData("M3 E3 T7 I3 O6 F4 R2 | D:NON,ST | P:NEU,WIN", "M3 E3 T7 I3 O6 F4 R2 | D:ST | P:WIN")]
    [InlineData("M5 E5 T2 I1 O2 F1 R5 | D:NON | P:NEU", "M5 E5 T2 I1 O2 F1 R5 | D:NON | P:NEU")]
    public void TryParseAndCanonicalizeModelOutput_CanonicalizesDuplicateAndUnsortedValidTags(string raw, string expected)
    {
        bool ok = MentalEvalParser.TryParseAndCanonicalizeModelOutput(raw, out MentalEvalRecord? record, out string? error);
        Assert.True(ok, error);
        Assert.NotNull(record);
        Assert.Equal(expected, MentalEvalFormatter.FormatRawLine(record!));
    }

    [Theory]
    [InlineData("M2 E3 T8 I4 O7 F5 R1 | D:WIN | P:RUM")]
    [InlineData("<think>hmm</think>M5 E5 T2 I1 O2 F1 R5 | D:ST,ST | P:NEU")]
    [InlineData("M2 E3 T8 I4 O7 F5 R1 | D:ST,ST | P:RUM\nExtra prose")]
    [InlineData("not telemetry")]
    public void TryParseAndCanonicalizeModelOutput_StillRejectsInvalidCodesAndProse(string raw)
    {
        bool ok = MentalEvalParser.TryParseAndCanonicalizeModelOutput(raw, out MentalEvalRecord? record, out string? error);
        Assert.False(ok);
        Assert.Null(record);
        Assert.NotNull(error);
    }
}
