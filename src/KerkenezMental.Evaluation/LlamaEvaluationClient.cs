using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KerkenezMental.Core.Telemetry;

namespace KerkenezMental.Evaluation;

public sealed class LlamaEvaluationClient : IEvaluationInferenceClient, IDisposable
{
    private readonly HttpClient _http;
    private readonly Uri _chatUri;
    private readonly string _apiKey;
    private readonly string _systemPrompt;
    private readonly string _grammar;
    private readonly double _temperature;
    private readonly int _maxTokens;
    private readonly Action? _onRequestCompleted;
    private readonly bool _ownsHttp;

    public LlamaEvaluationClient(
        LlamaServerEndpoint endpoint,
        EngineBundleManifest manifest,
        string? grammarText = null,
        string? systemPromptText = null,
        Action? onRequestCompleted = null,
        HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(manifest);

        _chatUri = new Uri(endpoint.BaseUri, manifest.ChatEndpoint.StartsWith('/') ? manifest.ChatEndpoint : "/" + manifest.ChatEndpoint);
        _apiKey = endpoint.ApiKey;
        ModelId = $"{manifest.ModelId}-{manifest.Quant}";
        MaxEntryChars = manifest.RecommendedMaxEntryChars;
        _systemPrompt = systemPromptText ?? MentalEvalV1.LoadEmbeddedSystemPrompt();
        _grammar = grammarText ?? MentalEvalV1.LoadEmbeddedGrammar();
        _temperature = manifest.MentalEvalSampling.Temperature;
        _maxTokens = manifest.MentalEvalSampling.MaxTokens;
        _onRequestCompleted = onRequestCompleted;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    }

    public string ModelId { get; }
    public int MaxEntryChars { get; }

    public async Task<string> EvaluateAsync(string entryText, CancellationToken cancellationToken = default)
    {
        var payload = new
        {
            messages = new[]
            {
                new { role = "system", content = _systemPrompt },
                new { role = "user", content = entryText }
            },
            temperature = _temperature,
            max_tokens = _maxTokens,
            stream = false,
            grammar = _grammar
        };

        byte[] bodyBytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _chatUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
            request.Content = new ByteArrayContent(bodyBytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            using var response = await _http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            byte[] responseBytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            try
            {
                using var doc = JsonDocument.Parse(responseBytes);
                string content = doc.RootElement
                    .GetProperty("choices")[0]
                    .GetProperty("message")
                    .GetProperty("content")
                    .GetString() ?? string.Empty;

                _onRequestCompleted?.Invoke();
                return content.Trim();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(responseBytes);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bodyBytes);
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
