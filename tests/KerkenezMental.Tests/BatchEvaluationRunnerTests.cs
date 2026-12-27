using System.Text;
using KerkenezMental.Core.Config;
using KerkenezMental.Core.Models;
using KerkenezMental.Evaluation;
using KerkenezMental.Storage;

namespace KerkenezMental.Tests;

public sealed class BatchEvaluationRunnerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly MentalPaths _paths;

    public BatchEvaluationRunnerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "KerkenezMentalBatchTests_" + Guid.NewGuid().ToString("N"));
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
    public async Task BatchRunner_HandlesWindowingPoisonPillAndAutoShred()
    {
        var repo = new VaultRepository(_paths);
        repo.InitializeVaultStandard();
        byte[] pub = repo.GetPublicKey();

        string id1 = repo.AppendSealedEntry(pub, Encoding.UTF8.GetBytes("normal entry 1"), createdUtc: DateTimeOffset.UtcNow.AddMinutes(-3));
        string id2 = repo.AppendSealedEntry(pub, Encoding.UTF8.GetBytes("POISON_BAD_OUTPUT"), createdUtc: DateTimeOffset.UtcNow.AddMinutes(-2));
        string id3 = repo.AppendSealedEntry(pub, Encoding.UTF8.GetBytes(new string('X', 25000)), createdUtc: DateTimeOffset.UtcNow.AddMinutes(-1));

        using var session = new VaultSession(repo);
        session.UnlockStandard();

        var client = new FakeClient(input =>
        {
            if (input.Contains("POISON_BAD_OUTPUT"))
                return "not valid telemetry prose";
            return "M6 E5 T3 I1 O2 F1 R7 | D:REC,WK | P:COP,WIN";
        });

        var runner = new BatchEvaluationRunner();
        var result = await runner.RunPendingAsync(session, client, autoShredAfterEval: true, maxRetries: 1);

        Assert.Equal(3, result.TotalPendingAtStart);
        Assert.Equal(2, result.Succeeded);
        Assert.Equal(1, result.FailedThisRun);
        Assert.Equal(1, result.MovedToFailedState);
        Assert.False(result.WasCanceled);

        // Verify windowing applied to the 25,000-char entry.
        Assert.True(client.ReceivedInputs[2].Length <= 8000);

        Assert.Equal(EntryEvalStatus.Shredded, repo.GetRawEntry(id1)!.EvalStatus);
        Assert.Null(repo.GetRawEntry(id1)!.SealedBlob);
        Assert.Equal(EntryEvalStatus.Failed, repo.GetRawEntry(id2)!.EvalStatus);
        Assert.Equal(EntryEvalStatus.Shredded, repo.GetRawEntry(id3)!.EvalStatus);

        var evals = session.GetDecryptedEvaluations();
        Assert.Equal(2, evals.Count);
        Assert.False(evals[0].Payload.WasWindowed);
        Assert.True(evals[1].Payload.WasWindowed);
    }

    [Fact]
    public async Task BatchRunner_CancellationLeavesInFlightEntryPendingWithoutIncrementingAttempts()
    {
        var repo = new VaultRepository(_paths);
        repo.InitializeVaultStandard();
        byte[] pub = repo.GetPublicKey();

        string id1 = repo.AppendSealedEntry(pub, "entry 1"u8, createdUtc: DateTimeOffset.UtcNow.AddMinutes(-2));
        string id2 = repo.AppendSealedEntry(pub, "entry 2"u8, createdUtc: DateTimeOffset.UtcNow.AddMinutes(-1));

        using var session = new VaultSession(repo);
        session.UnlockStandard();

        using var cts = new CancellationTokenSource();
        int calls = 0;
        var client = new FakeClient(_ =>
        {
            calls++;
            if (calls == 2)
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            }
            return "M5 E5 T2 I1 O2 F1 R5 | D:NON | P:NEU";
        });

        var runner = new BatchEvaluationRunner();
        var run1 = await runner.RunPendingAsync(session, client, cancellationToken: cts.Token);

        Assert.True(run1.WasCanceled);
        Assert.Equal(1, run1.Succeeded);
        Assert.Equal(0, run1.FailedThisRun);
        Assert.Equal(EntryEvalStatus.Done, repo.GetRawEntry(id1)!.EvalStatus);
        var entry2 = repo.GetRawEntry(id2)!;
        Assert.Equal(EntryEvalStatus.Pending, entry2.EvalStatus);
        Assert.Equal(0, entry2.EvalAttempts);

        // Resume cleanly on next run.
        var resumeClient = new FakeClient(_ => "M7 E6 T1 I0 O1 F0 R8 | D:REC | P:WIN");
        var run2 = await runner.RunPendingAsync(session, resumeClient);
        Assert.Equal(1, run2.TotalPendingAtStart);
        Assert.Equal(1, run2.Succeeded);
        Assert.False(run2.WasCanceled);
        Assert.Equal(EntryEvalStatus.Done, repo.GetRawEntry(id2)!.EvalStatus);
    }

    [Fact]
    public async Task BatchRunner_CanonicalizesDuplicateAndUnsortedValidTagsFromModel()
    {
        var repo = new VaultRepository(_paths);
        repo.InitializeVaultStandard();
        byte[] pub = repo.GetPublicKey();

        string id = repo.AppendSealedEntry(pub, "long study session stress"u8);
        using var session = new VaultSession(repo);
        session.UnlockStandard();

        var client = new FakeClient(_ => "M3 E3 T7 I3 O6 F4 R2 | D:ST,ST | P:RUM,AVD");
        var runner = new BatchEvaluationRunner();
        var result = await runner.RunPendingAsync(session, client, maxRetries: 1);

        Assert.Equal(1, result.Succeeded);
        Assert.Equal(0, result.FailedThisRun);
        Assert.Equal(EntryEvalStatus.Done, repo.GetRawEntry(id)!.EvalStatus);

        var evals = session.GetDecryptedEvaluations();
        Assert.Single(evals);
        Assert.Equal("M3 E3 T7 I3 O6 F4 R2 | D:ST | P:AVD,RUM", evals[0].Payload.CodedLine);
    }

    private sealed class FakeClient(Func<string, string> respond) : IEvaluationInferenceClient
    {
        public string ModelId => "fake-IQ4_XS";
        public int MaxEntryChars => 8000;
        public List<string> ReceivedInputs { get; } = [];

        public Task<string> EvaluateAsync(string entryText, CancellationToken cancellationToken = default)
        {
            ReceivedInputs.Add(entryText);
            return Task.FromResult(respond(entryText));
        }
    }
}
