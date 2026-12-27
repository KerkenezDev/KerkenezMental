using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KerkenezMental.Core.Config;
using KerkenezMental.Evaluation;

namespace KerkenezMental.Tests;

public sealed class EvaluationEngineInstallerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly MentalPaths _paths;

    public EvaluationEngineInstallerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "KerkenezMentalInstallerTests_" + Guid.NewGuid().ToString("N"));
        _paths = new MentalPaths(dataRoot: Path.Combine(_tempDir, "data"), engineRoot: Path.Combine(_tempDir, "EvaluationEngine"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { /* best-effort */ }
    }

    [Fact]
    public void Locator_ChecksOnlyConfiguredEngineRoot()
    {
        var locator = new EvaluationEngineLocator(_paths);
        var missing = locator.Inspect();
        Assert.Equal(EngineInstallState.Missing, missing.State);
        Assert.False(missing.IsReady);
    }

    [Fact]
    public async Task Installer_DownloadsVerifiesAndInstallsAtomically()
    {
        (byte[] zipBytes, string zipSha) = BuildFakeBundleZip(quant: "IQ4_XS");
        var handler = new FakeBundleHandler(zipBytes, $"{zipSha}  kerkenez-evaluation-engine-win-x64.zip\n");
        using var http = new HttpClient(handler);
        var installer = new EvaluationEngineInstaller(_paths, http);

        var options = new EngineInstallOptions(
            "https://example.test/bundle.zip",
            "https://example.test/bundle.zip.sha256");

        var status = await installer.InstallAsync(options);
        Assert.True(status.IsReady, status.Reason);
        Assert.Equal(EngineInstallState.Installed, status.State);
        Assert.Equal("IQ4_XS", status.Manifest!.Quant);
        Assert.True(File.Exists(status.BinaryPath));
        Assert.True(File.Exists(status.ModelPath));
    }

    [Fact]
    public async Task Installer_RejectsTamperedZipChecksum()
    {
        (byte[] zipBytes, _) = BuildFakeBundleZip(quant: "IQ4_XS");
        string wrongSha = new string('0', 64);
        var handler = new FakeBundleHandler(zipBytes, $"{wrongSha}  kerkenez-evaluation-engine-win-x64.zip\n");
        using var http = new HttpClient(handler);
        var installer = new EvaluationEngineInstaller(_paths, http);

        var options = new EngineInstallOptions(
            "https://example.test/bundle.zip",
            "https://example.test/bundle.zip.sha256");

        await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(options));
        Assert.False(Directory.Exists(_paths.EngineRoot));
    }

    private static (byte[] ZipBytes, string Sha256Hex) BuildFakeBundleZip(string quant)
    {
        var files = new Dictionary<string, byte[]>
        {
            ["bundle.json"] = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                schema_version = 1,
                engine_version = "1.0.0",
                binary = "llama-server.exe",
                model = "model.gguf",
                model_id = "kerkenez-eval-qwen3-1.7b",
                quant,
                grammar_file = "grammars/mental-eval.v1.gbnf",
                system_prompt_file = "prompts/mental_eval.system.txt",
                default_host = "127.0.0.1",
                default_port = 18788
            })),
            ["llama-server.exe"] = "FAKE_BIN"u8.ToArray(),
            ["model.gguf"] = "FAKE_MODEL"u8.ToArray(),
            ["grammars/mental-eval.v1.gbnf"] = "root ::= \"x\""u8.ToArray(),
            ["prompts/mental_eval.system.txt"] = "system"u8.ToArray()
        };

        var sums = new StringBuilder();
        foreach (var (name, bytes) in files)
        {
            string h = Convert.ToHexStringLower(SHA256.HashData(bytes));
            sums.AppendLine($"{h}  {name}");
        }
        files["SHA256SUMS.txt"] = Encoding.UTF8.GetBytes(sums.ToString());

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in files)
            {
                var entry = zip.CreateEntry(name);
                using var es = entry.Open();
                es.Write(bytes);
            }
        }
        byte[] zipBytes = ms.ToArray();
        string sha = Convert.ToHexStringLower(SHA256.HashData(zipBytes));
        return (zipBytes, sha);
    }

    private sealed class FakeBundleHandler(byte[] zipBytes, string sidecar) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sidecar, Encoding.UTF8, "text/plain")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zipBytes)
            });
        }
    }
}
