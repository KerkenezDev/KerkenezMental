using KerkenezMental.Core.Config;
using KerkenezMental.Core.Models;
using KerkenezMental.Core.Reflection;
using KerkenezMental.Storage;

namespace KerkenezMental.Evaluation.Reflection;

public sealed record ReflectionPeriodPreview(
    int EvaluatedCount,
    int PendingCount,
    int FailedCount,
    DateTimeOffset PeriodStartUtc,
    DateTimeOffset PeriodEndUtc);

public sealed record ExportBundleResult(
    string BundleText,
    int IncludedCount,
    DateTimeOffset PeriodStartUtc,
    DateTimeOffset PeriodEndUtc);

public sealed record SavedReflectionResult(
    string ReflectionId,
    DecryptedReflectionPayload Payload,
    DateTimeOffset PeriodStartUtc,
    DateTimeOffset PeriodEndUtc,
    ReflectionSource Source,
    string ProviderLabel);

public sealed class ReflectionService
{
    public ReflectionPeriodPreview ComputePeriodPreview(
        VaultSession session,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc)
    {
        ArgumentNullException.ThrowIfNull(session);
        DateTimeOffset start = fromUtc.ToUniversalTime();
        DateTimeOffset end = toUtc.ToUniversalTime();

        int evaluatedCount = 0;
        if (session.IsUnlocked)
        {
            evaluatedCount = session.GetDecryptedEvaluations(start, end).Count;
        }

        int pendingCount = session.Repository.GetPendingEntries()
            .Count(e => e.CreatedUtc >= start && e.CreatedUtc <= end);
        int failedCount = session.Repository.GetFailedEntries()
            .Count(e => e.CreatedUtc >= start && e.CreatedUtc <= end);

        return new ReflectionPeriodPreview(evaluatedCount, pendingCount, failedCount, start, end);
    }

    public ExportBundleResult BuildExportBundle(
        VaultSession session,
        MentalConfigStore configStore,
        MentalConfig config,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        bool markEvaluated = true)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(configStore);
        ArgumentNullException.ThrowIfNull(config);

        DateTimeOffset start = fromUtc.ToUniversalTime();
        DateTimeOffset end = toUtc.ToUniversalTime();

        List<DecryptedEvaluationItem> evals = session.GetDecryptedEvaluations(start, end);
        string? previousContinuity = GetLatestContinuitySummary(session);

        string bundleText = ReflectionBundleBuilder.BuildBundle(
            evals,
            language: config.Language,
            previousContinuitySummary: previousContinuity,
            periodStartUtc: start,
            periodEndUtc: end);

        if (markEvaluated)
        {
            config.LastEvaluatedUtc = DateTimeOffset.UtcNow;
            configStore.Save(config);
        }

        return new ExportBundleResult(bundleText, evals.Count, start, end);
    }

    public async Task<SavedReflectionResult> RunInAppReflectionAsync(
        VaultSession session,
        MentalConfigStore configStore,
        MentalConfig config,
        ReflectionProviderConfig provider,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        IReflectionLlmClient llmClient,
        Action<string>? onDelta = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(llmClient);

        ExportBundleResult bundle = BuildExportBundle(session, configStore, config, fromUtc, toUtc, markEvaluated: false);
        string markdown = await llmClient.StreamReflectionAsync(provider, bundle.BundleText, onDelta, cancellationToken);

        var parsed = ReflectionResponseParser.Parse(markdown);
        var payload = new DecryptedReflectionPayload(
            MarkdownBody: markdown,
            ContinuitySummary: parsed.ContinuitySummary,
            PinnedTakeaway: parsed.Takeaway,
            BundleText: bundle.BundleText,
            FollowUp: []);

        string id = session.SaveReflection(
            bundle.PeriodStartUtc,
            bundle.PeriodEndUtc,
            ReflectionSource.InApp,
            provider.Name,
            payload);

        config.LastEvaluatedUtc = DateTimeOffset.UtcNow;
        configStore.Save(config);

        return new SavedReflectionResult(id, payload, bundle.PeriodStartUtc, bundle.PeriodEndUtc, ReflectionSource.InApp, provider.Name);
    }

    public SavedReflectionResult ImportExternalReflection(
        VaultSession session,
        MentalConfigStore configStore,
        MentalConfig config,
        string markdownResponse,
        DateTimeOffset periodStartUtc,
        DateTimeOffset periodEndUtc,
        string? bundleText = null,
        string providerLabel = "External AI")
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(configStore);
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(markdownResponse))
            throw new ArgumentException("Reflection text cannot be empty.", nameof(markdownResponse));

        DateTimeOffset start = periodStartUtc.ToUniversalTime();
        DateTimeOffset end = periodEndUtc.ToUniversalTime();
        var parsed = ReflectionResponseParser.Parse(markdownResponse);

        var payload = new DecryptedReflectionPayload(
            MarkdownBody: markdownResponse.Trim(),
            ContinuitySummary: parsed.ContinuitySummary,
            PinnedTakeaway: parsed.Takeaway,
            BundleText: bundleText,
            FollowUp: []);

        string id = session.SaveReflection(start, end, ReflectionSource.Imported, providerLabel, payload);
        config.LastEvaluatedUtc = DateTimeOffset.UtcNow;
        configStore.Save(config);

        return new SavedReflectionResult(id, payload, start, end, ReflectionSource.Imported, providerLabel);
    }

    public async Task<DecryptedReflectionPayload> AskFollowUpAsync(
        VaultSession session,
        string reflectionId,
        ReflectionProviderConfig provider,
        string userQuestion,
        IReflectionLlmClient llmClient,
        Action<string>? onDelta = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(llmClient);
        if (string.IsNullOrWhiteSpace(userQuestion))
            throw new ArgumentException("Follow-up question cannot be empty.", nameof(userQuestion));

        var meta = session.Repository.ListReflections().FirstOrDefault(r => r.Id == reflectionId)
            ?? throw new InvalidOperationException($"Reflection '{reflectionId}' not found.");
        var existing = session.GetDecryptedReflection(reflectionId)
            ?? throw new InvalidOperationException($"Reflection '{reflectionId}' payload missing.");

        var history = existing.FollowUp is null
            ? new List<FollowUpTurn>()
            : new List<FollowUpTurn>(existing.FollowUp);

        string answer = await llmClient.StreamFollowUpAsync(
            provider,
            existing.BundleText ?? string.Empty,
            existing.MarkdownBody,
            history,
            userQuestion.Trim(),
            onDelta,
            cancellationToken);

        history.Add(new FollowUpTurn("user", userQuestion.Trim(), DateTimeOffset.UtcNow));
        history.Add(new FollowUpTurn("assistant", answer, DateTimeOffset.UtcNow));

        var updated = existing with { FollowUp = history };
        session.SaveReflection(
            meta.PeriodStartUtc,
            meta.PeriodEndUtc,
            meta.Source,
            meta.ProviderLabel,
            updated,
            existingId: reflectionId);

        return updated;
    }

    public DecryptedReflectionPayload UpdatePinnedTakeaway(
        VaultSession session,
        string reflectionId,
        string? takeaway)
    {
        var meta = session.Repository.ListReflections().FirstOrDefault(r => r.Id == reflectionId)
            ?? throw new InvalidOperationException($"Reflection '{reflectionId}' not found.");
        var existing = session.GetDecryptedReflection(reflectionId)
            ?? throw new InvalidOperationException($"Reflection '{reflectionId}' payload missing.");

        var updated = existing with { PinnedTakeaway = string.IsNullOrWhiteSpace(takeaway) ? null : takeaway.Trim() };
        session.SaveReflection(
            meta.PeriodStartUtc,
            meta.PeriodEndUtc,
            meta.Source,
            meta.ProviderLabel,
            updated,
            existingId: reflectionId);

        return updated;
    }

    public string? GetLatestContinuitySummary(VaultSession session)
    {
        if (!session.IsUnlocked)
            return null;

        var list = session.Repository.ListReflections();
        if (list.Count == 0)
            return null;

        var latest = session.GetDecryptedReflection(list[0].Id);
        return latest?.ContinuitySummary;
    }

    public string? GetLatestTakeaway(VaultSession session)
    {
        if (!session.IsUnlocked)
            return null;

        var list = session.Repository.ListReflections();
        if (list.Count == 0)
            return null;

        var latest = session.GetDecryptedReflection(list[0].Id);
        return latest?.PinnedTakeaway;
    }
}
