using System.Net;
using System.Text;
using KerkenezMental.Core.Config;
using KerkenezMental.Core.Telemetry;
using KerkenezMental.Evaluation;
using KerkenezMental.Storage;

namespace KerkenezMental.Tests;

public sealed class LiveEvaluationEngineTests : IDisposable
{
    private readonly string _tempDir;
    private readonly MentalPaths _paths;

    public LiveEvaluationEngineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "KerkenezMentalLiveTests_" + Guid.NewGuid().ToString("N"));
        string? envEngine = Environment.GetEnvironmentVariable("KERKENEZ_EVAL_ENGINE_DIR");
        string defaultEngine = new MentalPaths().EngineRoot;
        string profileEngine = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "AppData", "Local", "Programs", "Kerkenez", "EvaluationEngine");
        string engineRoot = !string.IsNullOrWhiteSpace(envEngine) && Directory.Exists(envEngine)
            ? envEngine
            : Directory.Exists(defaultEngine)
                ? defaultEngine
                : profileEngine;
        _paths = new MentalPaths(dataRoot: _tempDir, engineRoot: engineRoot);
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
    public async Task LiveEngine_EnforcesEphemeralApiKey_EvaluatesEnTrMixed_AndStopsOnKeepAliveExpiry()
    {
        var locator = new EvaluationEngineLocator(_paths);
        var status = locator.Inspect();
        if (!status.IsReady)
            return; // Machine does not have EvaluationEngine installed locally.

        var repo = new VaultRepository(_paths);
        repo.InitializeVaultStandard();
        byte[] pub = repo.GetPublicKey();

        string markerEn = "LIVE_EN_SECRET_MARKER_4422";
        string markerTr = "LIVE_TR_SECRET_MARKER_7733";
        string markerMix = "LIVE_MIX_SECRET_MARKER_9911";

        repo.AppendSealedEntry(pub, Encoding.UTF8.GetBytes($"{markerEn}: Exhausted from deadlines all week, couldn't sleep again and I keep replaying that meeting."), createdUtc: DateTimeOffset.UtcNow.AddMinutes(-3));
        repo.AppendSealedEntry(pub, Encoding.UTF8.GetBytes($"{markerTr}: Bugün biraz daha rahatım, yürüyüş yaptım ve ertesi gün için plan yaptım."), createdUtc: DateTimeOffset.UtcNow.AddMinutes(-2));
        repo.AppendSealedEntry(pub, Encoding.UTF8.GetBytes($"{markerMix}: I'm fine ya, önemli değil really, just dead tired and skipping everything."), createdUtc: DateTimeOffset.UtcNow.AddMinutes(-1));

        using var session = new VaultSession(repo);
        session.UnlockStandard();

        using var server = new LlamaEvaluationServer();
        var endpoint = await server.EnsureStartedAsync(
            status,
            cpuOnly: false,
            portOverride: 18798,
            keepAliveDuration: TimeSpan.FromSeconds(3),
            startupTimeout: TimeSpan.FromSeconds(60));

        Assert.True(server.IsRunning);
        int serverPid = server.ProcessId!.Value;

        // Verify unauthenticated request to 127.0.0.1:18798 is rejected (401 Unauthorized).
        using (var unauthHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
        {
            var unauthResp = await unauthHttp.PostAsync(
                new Uri(endpoint.BaseUri, "/v1/chat/completions"),
                new StringContent("{\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}],\"max_tokens\":8}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Unauthorized, unauthResp.StatusCode);
        }

        string grammar = File.ReadAllText(status.GrammarPath!);
        string prompt = File.ReadAllText(status.SystemPromptPath!);
        using var client = new LlamaEvaluationClient(endpoint, status.Manifest!, grammar, prompt, onRequestCompleted: server.TouchKeepAlive);

        var runner = new BatchEvaluationRunner();
        var result = await runner.RunPendingAsync(session, client, autoShredAfterEval: false, maxRetries: 2);

        Assert.Equal(3, result.TotalPendingAtStart);
        Assert.Equal(3, result.Succeeded);
        Assert.Equal(0, result.FailedThisRun);

        var evals = session.GetDecryptedEvaluations();
        Assert.Equal(3, evals.Count);
        foreach (var ev in evals)
        {
            Assert.True(MentalEvalParser.TryParseRawModelOutput(ev.Payload.CodedLine, out _, out string? err), err);
        }

        // Verify zero plaintext raw prose or coded telemetry in vault.db.
        session.Lock();
        repo.Database.CheckpointTruncate();
        string dbRaw = Encoding.UTF8.GetString(File.ReadAllBytes(_paths.VaultDbPath));
        Assert.DoesNotContain(markerEn, dbRaw);
        Assert.DoesNotContain(markerTr, dbRaw);
        Assert.DoesNotContain(markerMix, dbRaw);
        foreach (var ev in evals)
            Assert.DoesNotContain(ev.Payload.CodedLine, dbRaw);

        // Wait for the 3s warm keep-alive timer to expire and confirm llama-server.exe stopped.
        var waitDeadline = DateTime.UtcNow.AddSeconds(10);
        while (server.IsRunning && DateTime.UtcNow < waitDeadline)
            await Task.Delay(200);

        Assert.False(server.IsRunning);
        Assert.ThrowsAny<Exception>(() =>
        {
            var p = System.Diagnostics.Process.GetProcessById(serverPid);
            if (p.HasExited)
                throw new ArgumentException("Exited");
        });
    }
}
