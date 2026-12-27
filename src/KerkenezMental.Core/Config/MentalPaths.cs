namespace KerkenezMental.Core.Config;

public sealed class MentalPaths
{
    public const string DefaultAppFolderName = "mental";
    public const string DefaultEngineSubPath = @"Programs\Kerkenez\EvaluationEngine";

    public MentalPaths(string? dataRoot = null, string? engineRoot = null)
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        DataRoot = string.IsNullOrWhiteSpace(dataRoot)
            ? Path.Combine(appData, "Kerkenez", DefaultAppFolderName)
            : Path.GetFullPath(dataRoot);

        EngineRoot = string.IsNullOrWhiteSpace(engineRoot)
            ? Path.Combine(localAppData, DefaultEngineSubPath)
            : Path.GetFullPath(engineRoot);
    }

    public string DataRoot { get; }
    public string ConfigPath => Path.Combine(DataRoot, "config.json");
    public string VaultDbPath => Path.Combine(DataRoot, "vault.db");
    public string VaultPublicKeyPath => Path.Combine(DataRoot, "vault.pub");

    /// <summary>
    /// Strict single-directory drop-in path for Kerkenez-evaluation-engine (IQ4_XS only).
    /// Never scans WinGet or sibling folders.
    /// </summary>
    public string EngineRoot { get; }

    public void EnsureDataDirectory() => Directory.CreateDirectory(DataRoot);
}
