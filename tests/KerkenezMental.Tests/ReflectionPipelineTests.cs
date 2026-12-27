using System.Net;
using System.Text;
using KerkenezMental.Core.Config;
using KerkenezMental.Core.Models;
using KerkenezMental.Core.Telemetry;
using KerkenezMental.Crypto;
using KerkenezMental.Evaluation.Reflection;
using KerkenezMental.Storage;

namespace KerkenezMental.Tests;

public sealed class ReflectionPipelineTests : IDisposable
{
    private static readonly Argon2Params FastArgon2 = new(MemoryKiB: 8192, Iterations: 1, Parallelism: 1, SaltLength: 16);
    private readonly string _tempDir;
    private readonly MentalPaths _paths;

    public ReflectionPipelineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "KerkenezMentalReflTests_" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public void ProviderApiKeyProtector_RoundTripsDpapiAndHandlesEmpty()
    {
        Assert.Null(ProviderApiKeyProtector.Protect(null));
        Assert.Null(ProviderApiKeyProtector.Protect("   "));

        string? protectedVal = ProviderApiKeyProtector.Protect("sk-test-secret-key-123");
        Assert.NotNull(protectedVal);
        Assert.DoesNotContain("sk-test-secret-key-123", protectedVal);
        Assert.Equal("sk-test-secret-key-123", ProviderApiKeyProtector.Unprotect(protectedVal));
    }

    [Fact]
    public async Task OpenAiReflectionClient_StreamsSse_AndFallsBackToJson()
    {
        string sseBody =
            "data: {\"choices\":[{\"delta\":{\"content\":\"### Overview\\nCalm \"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"week.\\n\\n### Takeaway\\nWalks helped.\"}}]}\n\n" +
            "data: [DONE]\n";

        var sseHandler = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(sseBody, Encoding.UTF8, "text/event-stream")
        });

        using (var client = new OpenAiReflectionClient(new HttpClient(sseHandler), k => k))
        {
            var provider = new ReflectionProviderConfig("p1", "Test", "https://example.test", "gpt-test", "raw-key");
            var chunks = new List<string>();
            string full = await client.StreamReflectionAsync(provider, "CODED_BUNDLE_ONLY", c => chunks.Add(c));

            Assert.Contains("Calm week.", full);
            Assert.Contains("Walks helped.", full);
            Assert.Equal(2, chunks.Count);
            Assert.Equal("https://example.test/v1/chat/completions", sseHandler.LastUri!.ToString());
            Assert.Equal("Bearer raw-key", sseHandler.LastAuth);
            Assert.Contains("CODED_BUNDLE_ONLY", sseHandler.LastRequestBody);
        }

        string jsonBody = """{"choices":[{"message":{"content":"Non-stream reply"}}]}""";
        var jsonHandler = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        });

        using (var client = new OpenAiReflectionClient(new HttpClient(jsonHandler), k => k))
        {
            var provider = new ReflectionProviderConfig("p1", "Test", "https://example.test/v1", "gpt-test", "raw-key");
            string full = await client.StreamReflectionAsync(provider, "bundle");
            Assert.Equal("Non-stream reply", full);
            Assert.Equal("https://example.test/v1/chat/completions", jsonHandler.LastUri!.ToString());
        }
    }

    [Fact]
    public async Task ReflectionService_SymmetricInAppAndImport_EncryptsEverythingAndTracksFollowUp()
    {
        var store = new MentalConfigStore(_paths);
        var config = new MentalConfig { Language = "en" };
        store.Save(config);

        var repo = new VaultRepository(_paths);
        repo.InitializeVaultOpSec("pass123", FastArgon2);

        const string secretRaw = "ULTRA_SECRET_RAW_VENT_9988";
        string entry1 = repo.AppendSealedEntry(repo.GetPublicKey(), Encoding.UTF8.GetBytes(secretRaw), createdUtc: DateTimeOffset.UtcNow.AddDays(-2));
        string entry2 = repo.AppendSealedEntry(repo.GetPublicKey(), "bad poison entry"u8, createdUtc: DateTimeOffset.UtcNow.AddDays(-1));
        repo.RecordEvaluationFailure(entry2, "parse error", maxRetries: 1);

        using var session = new VaultSession(repo);
        session.UnlockOpSec("pass123");

        var evalRec = new MentalEvalRecord(6, 5, 3, 1, 2, 1, 7, ["REC", "WK"], ["COP", "WIN"]);
        session.CommitEvaluation(
            entry1,
            new DecryptedEvaluationPayload(MentalEvalFormatter.FormatRawLine(evalRec), DateTimeOffset.UtcNow.AddDays(-2), 1, secretRaw.Length, false, evalRec),
            MentalEvalV1.SchemaVersion,
            "kerkenez-eval-qwen3-1.7b-IQ4_XS",
            autoShred: false);

        var service = new ReflectionService();
        var preview = service.ComputePeriodPreview(session, DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(1));
        Assert.Equal(1, preview.EvaluatedCount);
        Assert.Equal(0, preview.PendingCount);
        Assert.Equal(1, preview.FailedCount);

        // 1. Export & Import round-trip
        var exported = service.BuildExportBundle(session, store, config, DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(1));
        Assert.DoesNotContain(secretRaw, exported.BundleText);
        Assert.Contains("`WIN`", exported.BundleText);
        Assert.NotNull(config.LastEvaluatedUtc);

        string importedReply = """
            ### Overview
            Steady improvement.

            ### Takeaway
            IMPORTED_TAKEAWAY_MARKER

            ### Continuity Summary
            IMPORTED_CONTINUITY_MARKER
            """;
        var imported = service.ImportExternalReflection(session, store, config, importedReply, exported.PeriodStartUtc, exported.PeriodEndUtc, exported.BundleText);
        Assert.Equal("IMPORTED_TAKEAWAY_MARKER", imported.Payload.PinnedTakeaway);
        Assert.Equal("IMPORTED_CONTINUITY_MARKER", imported.Payload.ContinuitySummary);

        // 2. In-app Reflection receives continuity summary from imported Reflection + zero raw prose
        var provider = new ReflectionProviderConfig("p1", "MockAI", "https://example.test", "mock-1");
        var fakeLlm = new FakeReflectionLlm(
            "### Overview\nINAPP_BODY_MARKER\n\n### Takeaway\nINAPP_TAKEAWAY_MARKER\n\n### Continuity Summary\nINAPP_CONTINUITY_MARKER",
            "FOLLOWUP_REPLY_MARKER");
        var inApp = await service.RunInAppReflectionAsync(
            session, store, config, provider, DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(1), fakeLlm);

        Assert.Contains("IMPORTED_CONTINUITY_MARKER", fakeLlm.LastBundle);
        Assert.DoesNotContain(secretRaw, fakeLlm.LastBundle);
        Assert.Equal("INAPP_TAKEAWAY_MARKER", inApp.Payload.PinnedTakeaway);

        // 3. Anchored follow-up persisted encrypted
        var updated = await service.AskFollowUpAsync(session, inApp.ReflectionId, provider, "What stood out?", fakeLlm);
        Assert.Equal(2, updated.FollowUp!.Count);
        Assert.Equal("FOLLOWUP_REPLY_MARKER", updated.FollowUp[1].Content);
        Assert.DoesNotContain(secretRaw, fakeLlm.LastFollowUpBundle!);

        // 4. Raw vault.db contains ZERO plaintext Reflection text or raw prose
        session.Lock();
        repo.Database.CheckpointTruncate();
        string rawDb = Encoding.UTF8.GetString(File.ReadAllBytes(_paths.VaultDbPath));
        Assert.DoesNotContain(secretRaw, rawDb);
        Assert.DoesNotContain("IMPORTED_TAKEAWAY_MARKER", rawDb);
        Assert.DoesNotContain("IMPORTED_CONTINUITY_MARKER", rawDb);
        Assert.DoesNotContain("INAPP_BODY_MARKER", rawDb);
        Assert.DoesNotContain("FOLLOWUP_REPLY_MARKER", rawDb);
    }

    private sealed class CapturingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public Uri? LastUri { get; private set; }
        public string? LastAuth { get; private set; }
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri;
            LastAuth = request.Headers.Authorization?.ToString();
            LastRequestBody = request.Content is not null ? await request.Content.ReadAsStringAsync(cancellationToken) : null;
            return respond(request);
        }
    }

    private sealed class FakeReflectionLlm(string reflectionReply, string followUpReply) : IReflectionLlmClient
    {
        public string? LastBundle { get; private set; }
        public string? LastFollowUpBundle { get; private set; }

        public Task<string> StreamReflectionAsync(ReflectionProviderConfig provider, string bundleText, Action<string>? onDelta = null, CancellationToken cancellationToken = default)
        {
            LastBundle = bundleText;
            onDelta?.Invoke(reflectionReply);
            return Task.FromResult(reflectionReply);
        }

        public Task<string> StreamFollowUpAsync(ReflectionProviderConfig provider, string bundleText, string reflectionMarkdown, IReadOnlyList<FollowUpTurn> history, string userQuestion, Action<string>? onDelta = null, CancellationToken cancellationToken = default)
        {
            LastFollowUpBundle = bundleText;
            onDelta?.Invoke(followUpReply);
            return Task.FromResult(followUpReply);
        }
    }
}
