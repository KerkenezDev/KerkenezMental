using System.Security.Cryptography;
using System.Text;
using KerkenezMental.Core.Models;
using KerkenezMental.Core.Telemetry;
using KerkenezMental.Core.Text;
using KerkenezMental.Crypto;
using KerkenezMental.Storage;

namespace KerkenezMental.Evaluation;

public sealed record BatchEvaluationProgress(
    int Completed,
    int Failed,
    int Total,
    string CurrentEntryId);

public sealed record BatchEvaluationResult(
    int TotalPendingAtStart,
    int Succeeded,
    int FailedThisRun,
    int MovedToFailedState,
    bool WasCanceled);

/// <summary>
/// Crash-safe per-entry transactional batch evaluator.
/// - Decrypts one entry at a time into zeroable buffers.
/// - Applies deterministic head+tail windowing when length &gt; MaxEntryChars (default 8000).
/// - Validates raw LLM output strictly against mental-eval.v1 (13 domains, 11 patterns with WIN in P:).
/// - Commits encrypted evaluation + done/shredded transition in a single SQLite transaction.
/// - Leaves in-flight entry pending untouched on cancellation so next unlock resumes cleanly.
/// - Tracks eval_attempts/eval_error on deterministic failures so poison-pill entries never deadlock the queue.
/// </summary>
public sealed class BatchEvaluationRunner
{
    public async Task<BatchEvaluationResult> RunPendingAsync(
        VaultSession session,
        IEvaluationInferenceClient client,
        bool autoShredAfterEval = false,
        int maxRetries = 3,
        IProgress<BatchEvaluationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(client);

        if (!session.IsUnlocked)
            throw new InvalidOperationException("Vault must be unlocked before running Evaluation.");

        List<RawEntryRecord> pending = session.Repository.GetPendingEntries();
        int total = pending.Count;
        int succeeded = 0;
        int failedThisRun = 0;
        int movedToFailed = 0;
        bool wasCanceled = false;

        foreach (var entry in pending)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                wasCanceled = true;
                break;
            }

            if (entry.SealedBlob is null)
            {
                session.Repository.RecordEvaluationFailure(entry.Id, "Missing sealed_blob on pending entry.", maxRetries);
                failedThisRun++;
                movedToFailed++;
                continue;
            }

            progress?.Report(new BatchEvaluationProgress(succeeded, failedThisRun, total, entry.Id));

            char[]? plainChars = null;
            try
            {
                using SecretBytes plainBytes = session.UnsealEntry(entry.SealedBlob);
                int charCount = Encoding.UTF8.GetCharCount(plainBytes.Span);
                plainChars = new char[charCount];
                Encoding.UTF8.GetChars(plainBytes.Span, plainChars);

                string rawText = new string(plainChars);
                EntryWindowResult windowed = EntryWindowing.ApplyHeadTailWindow(rawText, client.MaxEntryChars);

                string modelOutput = await client.EvaluateAsync(windowed.Text, cancellationToken);

                if (!MentalEvalParser.TryParseAndCanonicalizeModelOutput(modelOutput, out MentalEvalRecord? record, out string? parseError) || record is null)
                {
                    var newStatus = session.Repository.RecordEvaluationFailure(entry.Id, $"Invalid model output: {parseError}", maxRetries);
                    failedThisRun++;
                    if (newStatus == EntryEvalStatus.Failed)
                        movedToFailed++;
                    continue;
                }

                string? personHandle = session.DecryptRawEntryMeta(entry.Id, entry.EncryptedMeta)?.PersonHandle;
                string canonicalLine = MentalEvalFormatter.FormatRawLine(record);
                var payload = new DecryptedEvaluationPayload(
                    CodedLine: canonicalLine,
                    EntryCreatedUtc: entry.CreatedUtc,
                    WordCount: entry.WordCount,
                    CharCount: entry.CharCount,
                    WasWindowed: windowed.WasTruncated,
                    EvalRecord: record,
                    PersonHandle: personHandle);

                session.CommitEvaluation(
                    entryId: entry.Id,
                    payload: payload,
                    schemaVersion: MentalEvalV1.SchemaVersion,
                    modelId: client.ModelId,
                    autoShred: autoShredAfterEval);

                succeeded++;
            }
            catch (OperationCanceledException)
            {
                // Mid-batch UI close: leave in-flight entry untouched in 'pending' state.
                wasCanceled = true;
                break;
            }
            catch (Exception ex)
            {
                var newStatus = session.Repository.RecordEvaluationFailure(entry.Id, ex.Message, maxRetries);
                failedThisRun++;
                if (newStatus == EntryEvalStatus.Failed)
                    movedToFailed++;
            }
            finally
            {
                if (plainChars is not null)
                    CryptographicOperations.ZeroMemory(System.Runtime.InteropServices.MemoryMarshal.AsBytes(plainChars.AsSpan()));
            }
        }

        return new BatchEvaluationResult(total, succeeded, failedThisRun, movedToFailed, wasCanceled);
    }
}
