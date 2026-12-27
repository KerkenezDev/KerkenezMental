using KerkenezMental.Core.Config;

namespace KerkenezMental.Evaluation;

public enum EngineInstallState
{
    Installed,
    Missing,
    Corrupt
}

public sealed record EngineInstallStatus(
    EngineInstallState State,
    string EngineRoot,
    EngineBundleManifest? Manifest = null,
    string? BinaryPath = null,
    string? ModelPath = null,
    string? GrammarPath = null,
    string? SystemPromptPath = null,
    string? Reason = null)
{
    public bool IsReady => State == EngineInstallState.Installed;
}

/// <summary>
/// Strictly checks ONLY the single drop-in directory (<c>%LOCALAPPDATA%\Programs\Kerkenez\EvaluationEngine\</c>
/// or an explicit test override). Never scans WinGet, PATH, or sibling folders.
/// </summary>
public sealed class EvaluationEngineLocator
{
    public const string RequiredQuant = "IQ4_XS";

    private readonly MentalPaths _paths;

    public EvaluationEngineLocator(MentalPaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    public EngineInstallStatus Inspect(string? customGgufPath = null)
    {
        string root = _paths.EngineRoot;
        if (!Directory.Exists(root))
            return new EngineInstallStatus(EngineInstallState.Missing, root, Reason: "EvaluationEngine folder not installed.");

        string manifestPath = Path.Combine(root, "bundle.json");
        if (!File.Exists(manifestPath))
            return new EngineInstallStatus(EngineInstallState.Missing, root, Reason: "Missing bundle.json.");

        EngineBundleManifest manifest;
        try
        {
            manifest = EngineBundleManifest.LoadFromFile(manifestPath);
        }
        catch (Exception ex)
        {
            return new EngineInstallStatus(EngineInstallState.Corrupt, root, Reason: $"Invalid bundle.json: {ex.Message}");
        }

        string binaryPath = Path.Combine(root, manifest.Binary);
        string bundledModelPath = Path.Combine(root, manifest.Model);
        string grammarPath = Path.Combine(root, manifest.GrammarFile.Replace('/', Path.DirectorySeparatorChar));
        string promptPath = Path.Combine(root, manifest.SystemPromptFile.Replace('/', Path.DirectorySeparatorChar));

        bool usingCustomModel = !string.IsNullOrWhiteSpace(customGgufPath);
        string resolvedModelPath = usingCustomModel ? Path.GetFullPath(customGgufPath!) : bundledModelPath;

        if (!File.Exists(binaryPath))
            return new EngineInstallStatus(EngineInstallState.Corrupt, root, manifest, Reason: $"Missing binary: {manifest.Binary}");

        if (!usingCustomModel && !string.Equals(manifest.Quant, RequiredQuant, StringComparison.OrdinalIgnoreCase))
            return new EngineInstallStatus(EngineInstallState.Corrupt, root, manifest, Reason: $"Unsupported bundled quant '{manifest.Quant}'. Only '{RequiredQuant}' is supported.");

        if (!File.Exists(resolvedModelPath))
            return new EngineInstallStatus(EngineInstallState.Corrupt, root, manifest, Reason: usingCustomModel ? $"Custom GGUF not found: {resolvedModelPath}" : $"Missing model: {manifest.Model}");

        if (!File.Exists(grammarPath))
            return new EngineInstallStatus(EngineInstallState.Corrupt, root, manifest, Reason: $"Missing grammar: {manifest.GrammarFile}");

        if (!File.Exists(promptPath))
            return new EngineInstallStatus(EngineInstallState.Corrupt, root, manifest, Reason: $"Missing system prompt: {manifest.SystemPromptFile}");

        return new EngineInstallStatus(
            State: EngineInstallState.Installed,
            EngineRoot: root,
            Manifest: manifest,
            BinaryPath: binaryPath,
            ModelPath: resolvedModelPath,
            GrammarPath: grammarPath,
            SystemPromptPath: promptPath);
    }
}
