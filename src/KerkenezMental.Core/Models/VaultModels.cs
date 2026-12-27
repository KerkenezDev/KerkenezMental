using System.Text.Json.Serialization;
using KerkenezMental.Core.Telemetry;

namespace KerkenezMental.Core.Models;

public enum EntryEvalStatus
{
    Pending,
    Done,
    Shredded,
    Failed
}

public enum SecurityMode
{
    Standard,
    OpSec
}

public enum ReflectionSource
{
    InApp,
    Imported
}

public static class PersonGroups
{
    public const string Family = "family";
    public const string Friend = "friend";
    public const string Partner = "partner";
    public const string Work = "work";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [Family, Friend, Partner, Work, Other];

    public static string? Normalize(string? group)
    {
        if (string.IsNullOrWhiteSpace(group))
            return null;

        string normalized = group.Trim().ToLowerInvariant();
        return normalized switch
        {
            Family => Family,
            Friend => Friend,
            Partner => Partner,
            Work => Work,
            Other => Other,
            _ => null
        };
    }
}

public sealed record DecryptedPersonProfile(
    [property: JsonPropertyName("display_name")] string DisplayName,
    [property: JsonPropertyName("group")] string? Group = null,
    [property: JsonPropertyName("source_uid")] string? SourceUid = null,
    [property: JsonPropertyName("notes")] string? Notes = null);

public sealed record PersonRecord(
    string Handle,
    long SequenceNumber,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? DeletedUtc,
    bool IncludeInReflection,
    DecryptedPersonProfile? Profile)
{
    public bool IsDeleted => DeletedUtc is not null || Profile is null;
}

public sealed record RawEntryMetaPayload(
    [property: JsonPropertyName("person_handle")] string? PersonHandle = null);

public sealed record ImportedContactCandidate(
    string DisplayName,
    string? SourceUid,
    string? Group = null);

public sealed record RawEntryRecord(
    string Id,
    DateTimeOffset CreatedUtc,
    byte[]? SealedBlob,
    int WordCount,
    int CharCount,
    int CaptureDurationMs,
    EntryEvalStatus EvalStatus,
    int EvalAttempts,
    string? EvalError,
    DateTimeOffset? EvaluatedUtc,
    byte[]? EncryptedMeta = null);

public sealed record VaultEntryCounts(
    int Pending,
    int Done,
    int Shredded,
    int Failed)
{
    public int Total => Pending + Done + Shredded + Failed;
}

public sealed record DecryptedEvaluationPayload(
    [property: JsonPropertyName("coded_line")] string CodedLine,
    [property: JsonPropertyName("entry_created_utc")] DateTimeOffset EntryCreatedUtc,
    [property: JsonPropertyName("word_count")] int WordCount,
    [property: JsonPropertyName("char_count")] int CharCount,
    [property: JsonPropertyName("was_windowed")] bool WasWindowed,
    [property: JsonPropertyName("eval_record")] MentalEvalRecord EvalRecord,
    [property: JsonPropertyName("person_handle")] string? PersonHandle = null);

public sealed record DecryptedEvaluationItem(
    string EvaluationId,
    string EntryId,
    DateTimeOffset CreatedUtc,
    string SchemaVersion,
    string ModelId,
    DecryptedEvaluationPayload Payload);

public sealed record ReflectionListItem(
    string Id,
    DateTimeOffset CreatedUtc,
    DateTimeOffset PeriodStartUtc,
    DateTimeOffset PeriodEndUtc,
    ReflectionSource Source,
    string ProviderLabel,
    string Scope = "global");

public sealed record FollowUpTurn(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content,
    [property: JsonPropertyName("created_utc")] DateTimeOffset CreatedUtc);

public sealed record DecryptedReflectionPayload(
    [property: JsonPropertyName("markdown_body")] string MarkdownBody,
    [property: JsonPropertyName("continuity_summary")] string? ContinuitySummary,
    [property: JsonPropertyName("pinned_takeaway")] string? PinnedTakeaway,
    [property: JsonPropertyName("bundle_text")] string? BundleText,
    [property: JsonPropertyName("followup")] List<FollowUpTurn>? FollowUp = null,
    [property: JsonPropertyName("scope_person_handle")] string? ScopePersonHandle = null);

public sealed record ReflectionProviderConfig(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("base_url")] string BaseUrl,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("protected_api_key")] string? ProtectedApiKey = null,
    [property: JsonPropertyName("temperature")] double? Temperature = null,
    [property: JsonPropertyName("custom_headers")] Dictionary<string, string>? CustomHeaders = null);
