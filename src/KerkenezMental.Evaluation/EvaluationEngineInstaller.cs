using System.IO.Compression;
using System.Security.Cryptography;
using KerkenezMental.Core.Config;

namespace KerkenezMental.Evaluation;

public sealed record EngineDownloadProgress(
    string Stage,
    long BytesReceived,
    long? TotalBytes)
{
    public double? Percent => TotalBytes is > 0 ? Math.Clamp((double)BytesReceived / TotalBytes.Value * 100.0, 0.0, 100.0) : null;
}

public sealed record EngineInstallOptions(
    string BundleZipUrl,
    string Sha256SidecarUrl)
{
    public const string DefaultReleaseTag = "v1.0.0";
    public const string DefaultBundleAssetName = "kerkenez-evaluation-engine-win-x64.zip";

    public static EngineInstallOptions DefaultV1 { get; } = new(
        BundleZipUrl: $"https://github.com/KerkenezDev/evaluation-engine/releases/download/{DefaultReleaseTag}/{DefaultBundleAssetName}",
        Sha256SidecarUrl: $"https://github.com/KerkenezDev/evaluation-engine/releases/download/{DefaultReleaseTag}/{DefaultBundleAssetName}.sha256");
}

/// <summary>
/// Pure native C# opt-in installer for the self-contained IQ4_XS EvaluationEngine bundle.
/// Downloads via HTTPS, verifies the sidecar SHA-256 and every entry in SHA256SUMS.txt,
/// extracts atomically via <see cref="ZipFile"/>, never spawns PowerShell/cmd, and never
/// auto-executes <c>llama-server.exe</c>.
/// </summary>
public sealed class EvaluationEngineInstaller
{
    private readonly MentalPaths _paths;
    private readonly HttpClient _http;

    public EvaluationEngineInstaller(MentalPaths paths, HttpClient? httpClient = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
    }

    public async Task<EngineInstallStatus> InstallAsync(
        EngineInstallOptions? options = null,
        IProgress<EngineDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        options ??= EngineInstallOptions.DefaultV1;
        string targetRoot = _paths.EngineRoot;
        string parentDir = Path.GetDirectoryName(targetRoot)
            ?? throw new InvalidOperationException($"Invalid engine root: {targetRoot}");
        Directory.CreateDirectory(parentDir);

        string token = Guid.NewGuid().ToString("N");
        string tempZipPath = Path.Combine(parentDir, $".eval-engine-{token}.zip");
        string stagingDir = Path.Combine(parentDir, $"EvaluationEngine.staging.{token}");
        string backupDir = Path.Combine(parentDir, $"EvaluationEngine.backup.{token}");

        try
        {
            progress?.Report(new EngineDownloadProgress("Fetching checksum", 0, null));
            string sidecarText = await _http.GetStringAsync(options.Sha256SidecarUrl, cancellationToken);
            string expectedZipSha256 = ParseFirstHexHash(sidecarText)
                ?? throw new InvalidDataException("SHA-256 sidecar did not contain a valid 64-character hex digest.");

            await DownloadFileAsync(options.BundleZipUrl, tempZipPath, progress, cancellationToken);

            progress?.Report(new EngineDownloadProgress("Verifying archive checksum", 0, null));
            string actualZipSha256 = await ComputeSha256HexAsync(tempZipPath, cancellationToken);
            if (!string.Equals(actualZipSha256, expectedZipSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Bundle archive SHA-256 mismatch. Expected {expectedZipSha256}, got {actualZipSha256}.");
            }

            progress?.Report(new EngineDownloadProgress("Extracting bundle", 0, null));
            Directory.CreateDirectory(stagingDir);
            ExtractSafely(tempZipPath, stagingDir);

            // Handle archives wrapped inside a single top-level directory (e.g. evaluation-engine/).
            string payloadDir = ResolveExtractedPayloadDir(stagingDir);

            string sumsPath = Path.Combine(payloadDir, "SHA256SUMS.txt");
            if (!File.Exists(sumsPath))
                throw new InvalidDataException("Extracted bundle is missing SHA256SUMS.txt.");

            progress?.Report(new EngineDownloadProgress("Verifying bundle files", 0, null));
            await VerifyChecksumsFileAsync(payloadDir, sumsPath, cancellationToken);

            // Validate bundle manifest and IQ4_XS contract before swapping into place.
            var stagingPaths = new MentalPaths(dataRoot: _paths.DataRoot, engineRoot: payloadDir);
            var stagingStatus = new EvaluationEngineLocator(stagingPaths).Inspect();
            if (!stagingStatus.IsReady)
                throw new InvalidDataException($"Extracted bundle failed validation: {stagingStatus.Reason}");

            progress?.Report(new EngineDownloadProgress("Installing", 0, null));
            bool hadExisting = Directory.Exists(targetRoot);
            if (hadExisting)
                Directory.Move(targetRoot, backupDir);

            try
            {
                Directory.Move(payloadDir, targetRoot);
            }
            catch
            {
                if (hadExisting && Directory.Exists(backupDir) && !Directory.Exists(targetRoot))
                    Directory.Move(backupDir, targetRoot);
                throw;
            }

            if (Directory.Exists(backupDir))
            {
                try { Directory.Delete(backupDir, recursive: true); } catch { /* best-effort */ }
            }

            return new EvaluationEngineLocator(_paths).Inspect();
        }
        finally
        {
            TryDeleteFile(tempZipPath);
            TryDeleteDirectory(stagingDir);
        }
    }

    public static async Task<string> ComputeSha256HexAsync(string filePath, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexStringLower(hash);
    }

    public static string? ParseFirstHexHash(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        string firstLine = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? string.Empty;
        string token = firstLine.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        if (token.Length == 64 && token.All(Uri.IsHexDigit))
            return token.ToLowerInvariant();
        return null;
    }

    private async Task DownloadFileAsync(
        string url,
        string destinationPath,
        IProgress<EngineDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        byte[] buffer = new byte[81920];
        long received = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            received += read;
            progress?.Report(new EngineDownloadProgress("Downloading bundle", received, totalBytes));
        }
    }

    private static void ExtractSafely(string zipPath, string destinationDir)
    {
        string destFull = Path.GetFullPath(destinationDir) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;

            string targetPath = Path.GetFullPath(Path.Combine(destinationDir, entry.FullName));
            if (!targetPath.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Refusing unsafe zip entry path: {entry.FullName}");

            string? dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            entry.ExtractToFile(targetPath, overwrite: true);
        }
    }

    private static string ResolveExtractedPayloadDir(string stagingDir)
    {
        if (File.Exists(Path.Combine(stagingDir, "bundle.json")))
            return stagingDir;

        string[] subDirs = Directory.GetDirectories(stagingDir);
        string[] topFiles = Directory.GetFiles(stagingDir);
        if (subDirs.Length == 1 && topFiles.Length == 0 && File.Exists(Path.Combine(subDirs[0], "bundle.json")))
            return subDirs[0];

        return stagingDir;
    }

    private static async Task VerifyChecksumsFileAsync(string baseDir, string sumsPath, CancellationToken cancellationToken)
    {
        string baseFull = Path.GetFullPath(baseDir) + Path.DirectorySeparatorChar;
        int verifiedCount = 0;
        foreach (string rawLine in await File.ReadAllLinesAsync(sumsPath, cancellationToken))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
                continue;

            int sep = line.IndexOfAny([' ', '\t']);
            if (sep <= 0)
                throw new InvalidDataException($"Malformed line in SHA256SUMS.txt: {line}");

            string expectedHash = line[..sep].Trim();
            string relativePath = line[(sep + 1)..].Trim().TrimStart('*');
            if (expectedHash.Length != 64 || !expectedHash.All(Uri.IsHexDigit))
                throw new InvalidDataException($"Invalid SHA-256 hash in SHA256SUMS.txt: {line}");

            string fullPath = Path.GetFullPath(Path.Combine(baseDir, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!fullPath.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unsafe path in SHA256SUMS.txt: {relativePath}");

            if (!File.Exists(fullPath))
                throw new InvalidDataException($"Missing file listed in SHA256SUMS.txt: {relativePath}");

            string actualHash = await ComputeSha256HexAsync(fullPath, cancellationToken);
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Checksum mismatch for {relativePath}. Expected {expectedHash}, got {actualHash}.");

            verifiedCount++;
        }

        if (verifiedCount == 0)
            throw new InvalidDataException("SHA256SUMS.txt contained no file entries.");
    }

    private static void TryDeleteFile(string path)
    {
        if (File.Exists(path))
        {
            try { File.Delete(path); } catch { /* best-effort */ }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            try { Directory.Delete(path, recursive: true); } catch { /* best-effort */ }
        }
    }
}
