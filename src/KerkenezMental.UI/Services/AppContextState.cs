using System.IO;
using KerkenezMental.Core.Config;
using KerkenezMental.Crypto;
using KerkenezMental.Evaluation;
using KerkenezMental.Evaluation.Contacts;
using KerkenezMental.Evaluation.Reflection;
using KerkenezMental.Storage;

namespace KerkenezMental.UI.Services;

public sealed class AppContextState : IDisposable
{
    public AppContextState(MentalPaths paths)
    {
        Paths = paths ?? throw new ArgumentNullException(nameof(paths));
        IsFirstLaunch = !File.Exists(paths.ConfigPath);
        ConfigStore = new MentalConfigStore(paths);
        Config = ConfigStore.Load();
        Repository = new VaultRepository(paths);

        if (!Repository.IsInitialized())
        {
            Repository.InitializeVaultStandard();
            Config.SecurityMode = "standard";
            ConfigStore.Save(Config);
        }

        Session = new VaultSession(Repository);
        EngineLocator = new EvaluationEngineLocator(paths);
        EngineInstaller = new EvaluationEngineInstaller(paths);
        EvaluationServer = new LlamaEvaluationServer();
        BatchRunner = new BatchEvaluationRunner();
        ReflectionClient = new OpenAiReflectionClient();
        ReflectionService = new ReflectionService();
        ConnectBridge = new KerkenezConnectBridgeService();
        ConsentGate = new WindowsHelloConsentGate();

        // Standard Mode unlocks smoothly; OpSec Mode stays locked until passphrase prompt.
        var storedKey = Repository.GetStoredVaultKey();
        if (storedKey.KdfKind == VaultKeyWrapping.KdfKindDpapi)
        {
            try
            {
                Session.UnlockStandard();
            }
            catch
            {
                // Leave locked if DPAPI profile cannot unwrap.
            }
        }
    }

    public MentalPaths Paths { get; }
    public bool IsFirstLaunch { get; }
    public MentalConfigStore ConfigStore { get; }
    public MentalConfig Config { get; }
    public VaultRepository Repository { get; }
    public VaultSession Session { get; }
    public EvaluationEngineLocator EngineLocator { get; }
    public EvaluationEngineInstaller EngineInstaller { get; }
    public LlamaEvaluationServer EvaluationServer { get; }
    public BatchEvaluationRunner BatchRunner { get; }
    public OpenAiReflectionClient ReflectionClient { get; }
    public ReflectionService ReflectionService { get; }
    public KerkenezConnectBridgeService ConnectBridge { get; }
    public IUserConsentGate ConsentGate { get; }

    public DateTimeOffset LastActivityUtc { get; set; } = DateTimeOffset.UtcNow;

    public bool IsOpSecMode =>
        string.Equals(Repository.GetStoredVaultKey().KdfKind, VaultKeyWrapping.KdfKindArgon2Id, StringComparison.Ordinal);

    public event Action? StateChanged;

    public void NotifyStateChanged() => StateChanged?.Invoke();

    public void SaveConfig()
    {
        ConfigStore.Save(Config);
        NotifyStateChanged();
    }

    public void TouchActivity() => LastActivityUtc = DateTimeOffset.UtcNow;

    public void Dispose()
    {
        EvaluationServer.Dispose();
        ReflectionClient.Dispose();
        Session.Dispose();
    }
}
