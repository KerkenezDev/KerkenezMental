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
    DateTimeOffset PeriodEndUtc,
    int ExcludedCount = 0);

public sealed record ExportBundleResult(
    string BundleText,
    int IncludedCount,
    DateTimeOffset PeriodStartUtc,
    DateTimeOffset PeriodEndUtc,
    IReadOnlyList<string>? MentionedHandles = null);

public sealed record SavedReflectionResult(
    string ReflectionId,
    DecryptedReflectionPayload Payload,
    DateTimeOffset PeriodStartUtc,
    DateTimeOffset PeriodEndUtc,
    ReflectionSource Source,
    string ProviderLabel,
    string Scope = "global");

public sealed class ReflectionService
{
    public ReflectionPeriodPreview ComputePeriodPreview(
        VaultSession session,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        string? scopePersonHandle = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        DateTimeOffset start = fromUtc.ToUniversalTime();
        DateTimeOffset end = toUtc.ToUniversalTime();

        int evaluatedCount = 0;
        int excludedCount = 0;
        Dictionary<string, PersonRecord>? peopleMap = null;

        if (session.IsUnlocked)
        {
            peopleMap = session.GetPeopleMap();
            var evals = session.GetDecryptedEvaluations(start, end);
            if (!string.IsNullOrWhiteSpace(scopePersonHandle))
            {
                string scope = scopePersonHandle.Trim();
                evaluatedCount = evals.Count(e => string.Equals(e.Payload.PersonHandle, scope, StringComparison.Ordinal));
            }
            else
            {
                foreach (var ev in evals)
                {
                    string? handle = ev.Payload.PersonHandle;
                    if (!string.IsNullOrWhiteSpace(handle) &&
                        peopleMap.TryGetValue(handle, out PersonRecord? person) &&
                        !person.IncludeInReflection)
                    {
                        excludedCount++;
                        continue;
                    }
                    evaluatedCount++;
                }
            }
        }

        int pendingCount = 0;
        foreach (var entry in session.Repository.GetPendingEntries().Where(e => e.CreatedUtc >= start && e.CreatedUtc <= end))
        {
            if (session.IsUnlocked && peopleMap is not null)
            {
                string? handle = session.DecryptRawEntryMeta(entry.Id, entry.EncryptedMeta)?.PersonHandle;
                if (!string.IsNullOrWhiteSpace(scopePersonHandle))
                {
                    if (!string.Equals(handle, scopePersonHandle.Trim(), StringComparison.Ordinal))
                        continue;
                }
                else if (!string.IsNullOrWhiteSpace(handle) &&
                         peopleMap.TryGetValue(handle, out PersonRecord? person) &&
                         !person.IncludeInReflection)
                {
                    continue;
                }
            }
            else if (!string.IsNullOrWhiteSpace(scopePersonHandle))
            {
                continue;
            }
            pendingCount++;
        }

        int failedCount = 0;
        foreach (var entry in session.Repository.GetFailedEntries().Where(e => e.CreatedUtc >= start && e.CreatedUtc <= end))
        {
            if (session.IsUnlocked && peopleMap is not null)
            {
                string? handle = session.DecryptRawEntryMeta(entry.Id, entry.EncryptedMeta)?.PersonHandle;
                if (!string.IsNullOrWhiteSpace(scopePersonHandle))
                {
                    if (!string.Equals(handle, scopePersonHandle.Trim(), StringComparison.Ordinal))
                        continue;
                }
                else if (!string.IsNullOrWhiteSpace(handle) &&
                         peopleMap.TryGetValue(handle, out PersonRecord? person) &&
                         !person.IncludeInReflection)
                {
                    continue;
                }
            }
            else if (!string.IsNullOrWhiteSpace(scopePersonHandle))
            {
                continue;
            }
            failedCount++;
        }

        return new ReflectionPeriodPreview(evaluatedCount, pendingCount, failedCount, start, end, excludedCount);
    }

    public ExportBundleResult BuildExportBundle(
        VaultSession session,
        MentalConfigStore configStore,
        MentalConfig config,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        bool markEvaluated = true,
        string? scopePersonHandle = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(configStore);
        ArgumentNullException.ThrowIfNull(config);

        DateTimeOffset start = fromUtc.ToUniversalTime();
        DateTimeOffset end = toUtc.ToUniversalTime();
        bool isScoped = !string.IsNullOrWhiteSpace(scopePersonHandle);
        string? normalizedScope = isScoped ? scopePersonHandle!.Trim() : null;

        Dictionary<string, PersonRecord> peopleMap = session.GetPeopleMap();
        List<DecryptedEvaluationItem> allEvals = session.GetDecryptedEvaluations(start, end);
        string? previousContinuity = GetLatestContinuitySummary(session, normalizedScope);

        var includedEvals = isScoped
            ? allEvals.Where(e => string.Equals(e.Payload.PersonHandle, normalizedScope, StringComparison.Ordinal)).ToList()
            : allEvals.Where(e =>
                string.IsNullOrWhiteSpace(e.Payload.PersonHandle) ||
                !peopleMap.TryGetValue(e.Payload.PersonHandle, out PersonRecord? p) ||
                p.IncludeInReflection).ToList();

        int includedCount = includedEvals.Count;

        string bundleText = ReflectionBundleBuilder.BuildBundle(
            allEvals,
            language: config.Language,
            previousContinuitySummary: previousContinuity,
            periodStartUtc: start,
            periodEndUtc: end,
            peopleByHandle: peopleMap,
            scopePersonHandle: normalizedScope);

        var mentionedHandles = includedEvals
            .Select(static e => e.Payload.PersonHandle)
            .Where(static h => !string.IsNullOrWhiteSpace(h))
            .Select(static h => h!.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static h => h, StringComparer.Ordinal)
            .ToList();

        if (markEvaluated && !isScoped)
        {
            config.LastEvaluatedUtc = DateTimeOffset.UtcNow;
            configStore.Save(config);
        }

        return new ExportBundleResult(bundleText, includedCount, start, end, mentionedHandles);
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
        CancellationToken cancellationToken = default,
        string? scopePersonHandle = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(llmClient);

        bool isScoped = !string.IsNullOrWhiteSpace(scopePersonHandle);
        string? normalizedScope = isScoped ? scopePersonHandle!.Trim() : null;
        string scope = isScoped ? "person" : "global";

        ExportBundleResult bundle = BuildExportBundle(session, configStore, config, fromUtc, toUtc, markEvaluated: false, scopePersonHandle: normalizedScope);
        string markdown = await llmClient.StreamReflectionAsync(provider, bundle.BundleText, onDelta, cancellationToken);

        var parsed = ReflectionResponseParser.Parse(markdown);
        var payload = new DecryptedReflectionPayload(
            MarkdownBody: markdown,
            ContinuitySummary: parsed.ContinuitySummary,
            PinnedTakeaway: parsed.Takeaway,
            BundleText: bundle.BundleText,
            FollowUp: [],
            ScopePersonHandle: normalizedScope);

        string id = session.SaveReflection(
            bundle.PeriodStartUtc,
            bundle.PeriodEndUtc,
            ReflectionSource.InApp,
            provider.Name,
            payload,
            scope: scope);

        if (!isScoped)
        {
            config.LastEvaluatedUtc = DateTimeOffset.UtcNow;
            configStore.Save(config);
        }

        return new SavedReflectionResult(id, payload, bundle.PeriodStartUtc, bundle.PeriodEndUtc, ReflectionSource.InApp, provider.Name, scope);
    }

    public SavedReflectionResult ImportExternalReflection(
        VaultSession session,
        MentalConfigStore configStore,
        MentalConfig config,
        string markdownResponse,
        DateTimeOffset periodStartUtc,
        DateTimeOffset periodEndUtc,
        string? bundleText = null,
        string providerLabel = "External AI",
        string? scopePersonHandle = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(configStore);
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(markdownResponse))
            throw new ArgumentException("Reflection text cannot be empty.", nameof(markdownResponse));

        bool isScoped = !string.IsNullOrWhiteSpace(scopePersonHandle);
        string? normalizedScope = isScoped ? scopePersonHandle!.Trim() : null;
        string scope = isScoped ? "person" : "global";

        DateTimeOffset start = periodStartUtc.ToUniversalTime();
        DateTimeOffset end = periodEndUtc.ToUniversalTime();
        var parsed = ReflectionResponseParser.Parse(markdownResponse);

        var payload = new DecryptedReflectionPayload(
            MarkdownBody: markdownResponse.Trim(),
            ContinuitySummary: parsed.ContinuitySummary,
            PinnedTakeaway: parsed.Takeaway,
            BundleText: bundleText,
            FollowUp: [],
            ScopePersonHandle: normalizedScope);

        string id = session.SaveReflection(start, end, ReflectionSource.Imported, providerLabel, payload, scope: scope);
        if (!isScoped)
        {
            config.LastEvaluatedUtc = DateTimeOffset.UtcNow;
            configStore.Save(config);
        }

        return new SavedReflectionResult(id, payload, start, end, ReflectionSource.Imported, providerLabel, scope);
    }

    public async Task<DecryptedReflectionPayload> AskFollowUpAsync(
        VaultSession session,
        string reflectionId,
        ReflectionProviderConfig provider,
        string userQuestion,
        IReflectionLlmClient llmClient,
        Action<string>? onDelta = null,
        CancellationToken cancellationToken = default,
        string language = "en")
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

        var activePeople = session.GetPeople(includeDeleted: false);
        var sanitized = PersonHandleTranslator.SanitizeNamesToHandles(userQuestion.Trim(), activePeople, language);
        string safeQuestion = sanitized.SanitizedText;

        var history = existing.FollowUp is null
            ? new List<FollowUpTurn>()
            : new List<FollowUpTurn>(existing.FollowUp);

        string answer = await llmClient.StreamFollowUpAsync(
            provider,
            existing.BundleText ?? string.Empty,
            existing.MarkdownBody,
            history,
            safeQuestion,
            onDelta,
            cancellationToken);

        history.Add(new FollowUpTurn("user", safeQuestion, DateTimeOffset.UtcNow));
        history.Add(new FollowUpTurn("assistant", answer, DateTimeOffset.UtcNow));

        var updated = existing with { FollowUp = history };
        session.SaveReflection(
            meta.PeriodStartUtc,
            meta.PeriodEndUtc,
            meta.Source,
            meta.ProviderLabel,
            updated,
            existingId: reflectionId,
            scope: meta.Scope);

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
            existingId: reflectionId,
            scope: meta.Scope);

        return updated;
    }

    public string? GetLatestContinuitySummary(VaultSession session, string? scopePersonHandle = null)
    {
        if (!session.IsUnlocked)
            return null;

        var list = session.Repository.ListReflections();
        if (list.Count == 0)
            return null;

        if (!string.IsNullOrWhiteSpace(scopePersonHandle))
        {
            string scope = scopePersonHandle.Trim();
            foreach (var item in list.Where(r => string.Equals(r.Scope, "person", StringComparison.Ordinal)))
            {
                var payload = session.GetDecryptedReflection(item.Id);
                if (payload is not null && string.Equals(payload.ScopePersonHandle, scope, StringComparison.Ordinal))
                    return payload.ContinuitySummary;
            }
            return null;
        }

        var latestGlobal = list.FirstOrDefault(r => !string.Equals(r.Scope, "person", StringComparison.Ordinal));
        if (latestGlobal is null)
            return null;

        return session.GetDecryptedReflection(latestGlobal.Id)?.ContinuitySummary;
    }

    public string? GetLatestTakeaway(VaultSession session)
    {
        if (!session.IsUnlocked)
            return null;

        var latestGlobal = session.Repository.ListReflections()
            .FirstOrDefault(r => !string.Equals(r.Scope, "person", StringComparison.Ordinal));
        if (latestGlobal is null)
            return null;

        return session.GetDecryptedReflection(latestGlobal.Id)?.PinnedTakeaway;
    }
}
