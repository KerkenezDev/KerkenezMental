using System.Text.Encodings.Web;
using System.Text.Json;

namespace KerkenezMental.Core.Config;

public sealed class MentalConfigStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly MentalPaths _paths;

    public MentalConfigStore(MentalPaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    public MentalConfig Load()
    {
        if (!File.Exists(_paths.ConfigPath))
            return new MentalConfig();

        string json = File.ReadAllText(_paths.ConfigPath);
        return JsonSerializer.Deserialize<MentalConfig>(json, SerializerOptions) ?? new MentalConfig();
    }

    public void Save(MentalConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _paths.EnsureDataDirectory();

        string tempPath = _paths.ConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string json = JsonSerializer.Serialize(config, SerializerOptions);
        try
        {
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _paths.ConfigPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort cleanup */ }
            }
        }
    }
}
