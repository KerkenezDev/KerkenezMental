using System.Text;
using KerkenezMental.Core.Config;
using KerkenezMental.Core.Models;
using KerkenezMental.Core.Telemetry;
using KerkenezMental.Crypto;
using KerkenezMental.Storage;

namespace KerkenezMental.Tests;

public sealed class VaultStorageTests : IDisposable
{
    private static readonly Argon2Params FastArgon2 = new(MemoryKiB: 8192, Iterations: 1, Parallelism: 1, SaltLength: 16);
    private readonly string _tempDir;
    private readonly MentalPaths _paths;

    public VaultStorageTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "KerkenezMentalTests_" + Guid.NewGuid().ToString("N"));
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
    public void VaultDb_EncryptsRawTelemetryAndReflections_ZeroPlaintextOnDisk()
    {
        var repo = new VaultRepository(_paths);
        repo.InitializeVaultOpSec("my-opsec-pass", FastArgon2);

        const string secretProse = "UNIQUE_RAW_PROSE_MARKER_XYZ_987654";
        const string reflectionBody = "UNIQUE_REFLECTION_BODY_MARKER_ABC_123456";
        const string reflectionTakeaway = "UNIQUE_TAKEAWAY_MARKER_DEF_654321";
        const string reflectionContinuity = "UNIQUE_CONTINUITY_MARKER_GHI_112233";

        // Write-only sealing works while locked!
        byte[] pub = repo.GetPublicKey();
        string entryId = repo.AppendSealedEntry(pub, Encoding.UTF8.GetBytes(secretProse), captureDurationMs: 1200);

        using var session = new VaultSession(repo);
        Assert.False(session.IsUnlocked);
        session.UnlockOpSec("my-opsec-pass");

        var evalRecord = new MentalEvalRecord(2, 3, 8, 4, 7, 5, 1, ["SL", "WK"], ["AVD", "RUM"]);
        string codedLine = MentalEvalFormatter.FormatRawLine(evalRecord);
        var evalPayload = new DecryptedEvaluationPayload(
            CodedLine: codedLine,
            EntryCreatedUtc: DateTimeOffset.UtcNow,
            WordCount: 1,
            CharCount: secretProse.Length,
            WasWindowed: false,
            EvalRecord: evalRecord);

        session.CommitEvaluation(entryId, evalPayload, MentalEvalV1.SchemaVersion, "kerkenez-eval-qwen3-1.7b-IQ4_XS", autoShred: true);

        string reflId = session.SaveReflection(
            periodStartUtc: DateTimeOffset.UtcNow.AddDays(-30),
            periodEndUtc: DateTimeOffset.UtcNow,
            source: ReflectionSource.Imported,
            providerLabel: "External",
            payload: new DecryptedReflectionPayload(reflectionBody, reflectionContinuity, reflectionTakeaway, "bundle-marker"));

        // Verify decrypted round-trips while unlocked.
        var evals = session.GetDecryptedEvaluations();
        Assert.Single(evals);
        Assert.Equal(codedLine, evals[0].Payload.CodedLine);

        var refl = session.GetDecryptedReflection(reflId);
        Assert.NotNull(refl);
        Assert.Equal(reflectionBody, refl!.MarkdownBody);
        Assert.Equal(reflectionTakeaway, refl.PinnedTakeaway);

        // Verify Auto-Shred cleared sealed_blob and set status to shredded.
        var rawRow = repo.GetRawEntry(entryId);
        Assert.NotNull(rawRow);
        Assert.Equal(EntryEvalStatus.Shredded, rawRow!.EvalStatus);
        Assert.Null(rawRow.SealedBlob);

        // Lock, checkpoint WAL, and scan raw vault.db bytes for ANY plaintext leak.
        session.Lock();
        repo.Database.CheckpointTruncate();
        byte[] dbBytes = File.ReadAllBytes(_paths.VaultDbPath);
        string dbAscii = Encoding.UTF8.GetString(dbBytes);

        Assert.DoesNotContain(secretProse, dbAscii);
        Assert.DoesNotContain(codedLine, dbAscii);
        Assert.DoesNotContain("M2 E3 T8 I4 O7 F5 R1", dbAscii);
        Assert.DoesNotContain(reflectionBody, dbAscii);
        Assert.DoesNotContain(reflectionTakeaway, dbAscii);
        Assert.DoesNotContain(reflectionContinuity, dbAscii);
    }

    [Fact]
    public void PoisonPillFailure_TransitionsToFailedAndCanBeRetried()
    {
        var repo = new VaultRepository(_paths);
        repo.InitializeVaultStandard();
        string entryId = repo.AppendSealedEntry(repo.GetPublicKey(), "bad entry"u8);

        Assert.Equal(EntryEvalStatus.Pending, repo.RecordEvaluationFailure(entryId, "err 1", maxRetries: 3));
        Assert.Equal(EntryEvalStatus.Pending, repo.RecordEvaluationFailure(entryId, "err 2", maxRetries: 3));
        Assert.Equal(EntryEvalStatus.Failed, repo.RecordEvaluationFailure(entryId, "err 3", maxRetries: 3));

        var failed = repo.GetFailedEntries();
        Assert.Single(failed);
        Assert.Equal(3, failed[0].EvalAttempts);
        Assert.Equal("err 3", failed[0].EvalError);

        Assert.True(repo.RetryFailedEntry(entryId));
        var pending = repo.GetPendingEntries();
        Assert.Single(pending);
        Assert.Equal(0, pending[0].EvalAttempts);
        Assert.Null(pending[0].EvalError);
    }

    [Fact]
    public void VaultSession_RewrapSwitchesModesWithoutReencryptingEntries()
    {
        var repo = new VaultRepository(_paths);
        repo.InitializeVaultStandard();
        byte[] initialPub = repo.GetPublicKey();
        repo.AppendSealedEntry(initialPub, "survives mode switches"u8);

        using var session = new VaultSession(repo);
        session.UnlockStandard();
        session.SwitchToOpSec("new-opsec-secret", FastArgon2);
        session.Lock();

        Assert.Equal(initialPub, repo.GetPublicKey());
        Assert.Throws<InvalidOperationException>(() => session.UnlockStandard());

        session.UnlockOpSec("new-opsec-secret");
        var entries = session.GetDecryptedRawEntries();
        Assert.Single(entries);
        Assert.Equal("survives mode switches", entries[0].Text);

        session.ChangePassphrase("rotated-secret", FastArgon2);
        session.Lock();
        session.UnlockOpSec("rotated-secret");
        session.SwitchToStandard();
        session.Lock();

        session.UnlockStandard();
        Assert.Equal("survives mode switches", session.GetDecryptedRawEntries()[0].Text);
    }
}
