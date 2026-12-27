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
    DateTimeOffset? EvaluatedUtc);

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
    [property: JsonPropertyName("eval_record")] MentalEvalRecord EvalRecord);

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
    string ProviderLabel);

public sealed record FollowUpTurn(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content,
    [property: JsonPropertyName("created_utc")] DateTimeOffset CreatedUtc);

public sealed record DecryptedReflectionPayload(
    [property: JsonPropertyName("markdown_body")] string MarkdownBody,
    [property: JsonPropertyName("continuity_summary")] string? ContinuitySummary,
    [property: JsonPropertyName("pinned_takeaway")] string? PinnedTakeaway,
    [property: JsonPropertyName("bundle_text")] string? BundleText,
    [property: JsonPropertyName("followup")] List<FollowUpTurn>? FollowUp = null);

public sealed record ReflectionProviderConfig(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("base_url")] string BaseUrl,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("protected_api_key")] string? ProtectedApiKey = null,
    [property: JsonPropertyName("temperature")] double? Temperature = null,
    [property: JsonPropertyName("custom_headers")] Dictionary<string, string>? CustomHeaders = null);
