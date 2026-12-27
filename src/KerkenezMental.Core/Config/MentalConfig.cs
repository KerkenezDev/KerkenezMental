using System.Text.Json.Serialization;
using KerkenezMental.Core.Models;

namespace KerkenezMental.Core.Config;

public sealed class MentalConfig
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("security_mode")]
    public string SecurityMode { get; set; } = "standard";

    [JsonPropertyName("auto_shred_after_eval")]
    public bool AutoShredAfterEval { get; set; }

    [JsonPropertyName("lock_reflections")]
    public bool LockReflections { get; set; } = true;

    [JsonPropertyName("idle_lock_minutes")]
    public int IdleLockMinutes { get; set; } = 15;

    [JsonPropertyName("eval_batch_threshold")]
    public int EvalBatchThreshold { get; set; } = 10;

    [JsonPropertyName("eval_keepalive_seconds")]
    public int EvalKeepAliveSeconds { get; set; } = 60;

    [JsonPropertyName("eval_max_retries")]
    public int EvalMaxRetries { get; set; } = 3;

    [JsonPropertyName("reflection_interval_days")]
    public int ReflectionIntervalDays { get; set; } = 30;

    [JsonPropertyName("last_evaluated_utc")]
    public DateTimeOffset? LastEvaluatedUtc { get; set; }

    [JsonPropertyName("language")]
    public string Language { get; set; } = "en";

    [JsonPropertyName("cpu_only")]
    public bool CpuOnly { get; set; }

    [JsonPropertyName("custom_gguf_path")]
    public string? CustomGgufPath { get; set; }

    [JsonPropertyName("daemon_enabled")]
    public bool DaemonEnabled { get; set; } = true;

    [JsonPropertyName("daemon_start_with_windows")]
    public bool DaemonStartWithWindows { get; set; }

    [JsonPropertyName("daemon_show_tray_icon")]
    public bool DaemonShowTrayIcon { get; set; } = true;

    [JsonPropertyName("hotkey")]
    public string Hotkey { get; set; } = "Ctrl+Alt+M";

    [JsonPropertyName("submit_with_ctrl_enter")]
    public bool SubmitWithCtrlEnter { get; set; }

    [JsonPropertyName("show_rhythm_strip")]
    public bool ShowRhythmStrip { get; set; } = true;

    [JsonPropertyName("show_latest_takeaway")]
    public bool ShowLatestTakeaway { get; set; } = true;

    [JsonPropertyName("first_run_disclaimer_acknowledged")]
    public bool FirstRunDisclaimerAcknowledged { get; set; }

    [JsonPropertyName("reflection_providers")]
    public List<ReflectionProviderConfig> ReflectionProviders { get; set; } = [];
}
