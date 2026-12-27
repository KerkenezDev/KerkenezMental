using System.Text.Json;
using System.Text.Json.Serialization;
using KerkenezMental.Core.Text;

namespace KerkenezMental.Evaluation;

public sealed class EngineBundleManifest
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("repo")]
    public string Repo { get; set; } = "KerkenezDev/evaluation-engine";

    [JsonPropertyName("engine_version")]
    public string EngineVersion { get; set; } = "1.0.0";

    [JsonPropertyName("upstream_llama_cpp_tag")]
    public string UpstreamLlamaCppTag { get; set; } = "b10000";

    [JsonPropertyName("binary")]
    public string Binary { get; set; } = "llama-server.exe";

    [JsonPropertyName("binary_sha256")]
    public string? BinarySha256 { get; set; }

    [JsonPropertyName("model")]
    public string Model { get; set; } = "model.gguf";

    [JsonPropertyName("model_id")]
    public string ModelId { get; set; } = "kerkenez-eval-qwen3-1.7b";

    [JsonPropertyName("quant")]
    public string Quant { get; set; } = "IQ4_XS";

    [JsonPropertyName("model_sha256")]
    public string? ModelSha256 { get; set; }

    [JsonPropertyName("telemetry_schema")]
    public string TelemetrySchema { get; set; } = "mental-eval.v1";

    [JsonPropertyName("grammar_file")]
    public string GrammarFile { get; set; } = "grammars/mental-eval.v1.gbnf";

    [JsonPropertyName("system_prompt_file")]
    public string SystemPromptFile { get; set; } = "prompts/mental_eval.system.txt";

    [JsonPropertyName("health_endpoint")]
    public string HealthEndpoint { get; set; } = "/health";

    [JsonPropertyName("chat_endpoint")]
    public string ChatEndpoint { get; set; } = "/v1/chat/completions";

    [JsonPropertyName("default_host")]
    public string DefaultHost { get; set; } = "127.0.0.1";

    [JsonPropertyName("default_port")]
    public int DefaultPort { get; set; } = 18788;

    [JsonPropertyName("default_args")]
    public List<string> DefaultArgs { get; set; } = [];

    [JsonPropertyName("cpu_fallback_args")]
    public List<string> CpuFallbackArgs { get; set; } = [];

    [JsonPropertyName("recommended_max_chars")]
    public Dictionary<string, int> RecommendedMaxChars { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("recommended_sampling")]
    public Dictionary<string, SamplingConfig> RecommendedSampling { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public int RecommendedMaxEntryChars =>
        RecommendedMaxChars.TryGetValue("entry", out int value) && value >= 64
            ? value
            : EntryWindowing.DefaultMaxEntryChars;

    [JsonIgnore]
    public SamplingConfig MentalEvalSampling =>
        RecommendedSampling.TryGetValue("mental_eval", out SamplingConfig? cfg) && cfg is not null
            ? cfg
            : new SamplingConfig();

    public static EngineBundleManifest LoadFromFile(string path)
    {
        string json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<EngineBundleManifest>(json)
            ?? throw new InvalidDataException($"Invalid bundle manifest JSON: {path}");
    }
}

public sealed class SamplingConfig
{
    [JsonPropertyName("temperature")]
    public double Temperature { get; set; } = 0.0;

    [JsonPropertyName("max_tokens")]
    public int MaxTokens { get; set; } = 48;
}
