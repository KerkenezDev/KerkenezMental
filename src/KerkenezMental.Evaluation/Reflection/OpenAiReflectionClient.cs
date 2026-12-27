using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using KerkenezMental.Core.Models;

namespace KerkenezMental.Evaluation.Reflection;

public interface IReflectionLlmClient
{
    Task<string> StreamReflectionAsync(
        ReflectionProviderConfig provider,
        string bundleText,
        Action<string>? onDelta = null,
        CancellationToken cancellationToken = default);

    Task<string> StreamFollowUpAsync(
        ReflectionProviderConfig provider,
        string bundleText,
        string reflectionMarkdown,
        IReadOnlyList<FollowUpTurn> history,
        string userQuestion,
        Action<string>? onDelta = null,
        CancellationToken cancellationToken = default);
}

public sealed class OpenAiReflectionClient : IReflectionLlmClient, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Func<string?, string?> _unprotectKey;

    public OpenAiReflectionClient(HttpClient? httpClient = null, Func<string?, string?>? unprotectKey = null)
    {
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        _unprotectKey = unprotectKey ?? ProviderApiKeyProtector.Unprotect;
    }

    public static Uri NormalizeChatCompletionsUri(string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new ArgumentException("Provider base URL is required.", nameof(baseUrl));

        string trimmed = baseUrl.Trim().TrimEnd('/');
        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            return new Uri(trimmed);
        if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            return new Uri(trimmed + "/chat/completions");
        return new Uri(trimmed + "/v1/chat/completions");
    }

    public Task<string> StreamReflectionAsync(
        ReflectionProviderConfig provider,
        string bundleText,
        Action<string>? onDelta = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var messages = new List<object>
        {
            new { role = "user", content = bundleText }
        };
        return SendStreamingChatAsync(provider, messages, onDelta, cancellationToken);
    }

    public Task<string> StreamFollowUpAsync(
        ReflectionProviderConfig provider,
        string bundleText,
        string reflectionMarkdown,
        IReadOnlyList<FollowUpTurn> history,
        string userQuestion,
        Action<string>? onDelta = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var messages = new List<object>
        {
            new
            {
                role = "system",
                content = "You are continuing a calm, non-clinical personal reflection using ONLY the coded mental-eval.v1 telemetry bundle and previous reflection below. Never diagnose. Zero raw journal text exists. If pseudonymous person handles (@P01, @P02, ...) appear, refer to people strictly by those exact handles."
            },
            new { role = "user", content = bundleText },
            new { role = "assistant", content = reflectionMarkdown }
        };

        foreach (var turn in history)
        {
            string role = string.Equals(turn.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user";
            messages.Add(new { role, content = turn.Content });
        }

        messages.Add(new { role = "user", content = userQuestion });
        return SendStreamingChatAsync(provider, messages, onDelta, cancellationToken);
    }

    private async Task<string> SendStreamingChatAsync(
        ReflectionProviderConfig provider,
        List<object> messages,
        Action<string>? onDelta,
        CancellationToken cancellationToken)
    {
        Uri endpoint = NormalizeChatCompletionsUri(provider.BaseUrl);
        string? apiKey = _unprotectKey(provider.ProtectedApiKey);

        var body = new Dictionary<string, object?>
        {
            ["model"] = provider.Model,
            ["messages"] = messages,
            ["stream"] = true
        };
        if (provider.Temperature is not null)
            body["temperature"] = provider.Temperature.Value;

        string json = JsonSerializer.Serialize(body);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        if (provider.CustomHeaders is not null)
        {
            foreach (var (name, value) in provider.CustomHeaders)
            {
                if (!string.IsNullOrWhiteSpace(name))
                    request.Headers.TryAddWithoutValidation(name, value);
            }
        }

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            string errBody = await response.Content.ReadAsStringAsync(cancellationToken);
            string summary = errBody.Length > 300 ? errBody[..300] : errBody;
            throw new HttpRequestException($"Reflection provider returned {(int)response.StatusCode} {response.ReasonPhrase}: {summary}", null, response.StatusCode);
        }

        string mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        if (mediaType.Contains("application/json", StringComparison.OrdinalIgnoreCase))
        {
            string nonStreamBody = await response.Content.ReadAsStringAsync(cancellationToken);
            string full = ExtractNonStreamingContent(nonStreamBody);
            if (!string.IsNullOrEmpty(full))
                onDelta?.Invoke(full);
            return full;
        }

        var result = new StringBuilder();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
        {
            if (line.Length == 0 || !line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                continue;

            string data = line[5..].Trim();
            if (data == "[DONE]")
                break;

            if (TryExtractSseDelta(data, out string delta) && delta.Length > 0)
            {
                result.Append(delta);
                onDelta?.Invoke(delta);
            }
        }

        return result.ToString();
    }

    private static string ExtractNonStreamingContent(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
        {
            var first = choices[0];
            if (first.TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var content))
                return content.GetString() ?? string.Empty;
        }
        return string.Empty;
    }

    private static bool TryExtractSseDelta(string dataJson, out string delta)
    {
        delta = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(dataJson);
            if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
            {
                var first = choices[0];
                if (first.TryGetProperty("delta", out var deltaObj) && deltaObj.TryGetProperty("content", out var contentEl))
                {
                    if (contentEl.ValueKind == JsonValueKind.String)
                    {
                        delta = contentEl.GetString() ?? string.Empty;
                        return true;
                    }
                }
                else if (first.TryGetProperty("message", out var msgObj) && msgObj.TryGetProperty("content", out var msgContent))
                {
                    if (msgContent.ValueKind == JsonValueKind.String)
                    {
                        delta = msgContent.GetString() ?? string.Empty;
                        return true;
                    }
                }
            }
        }
        catch (JsonException)
        {
            return false;
        }
        return false;
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
