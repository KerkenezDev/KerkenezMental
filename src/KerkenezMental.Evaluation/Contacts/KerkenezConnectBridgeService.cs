using System.Diagnostics;
using System.IO;
using System.Text;
using KerkenezMental.Core.Contacts;
using Microsoft.Win32;

namespace KerkenezMental.Evaluation.Contacts;

public enum ConnectBridgeStatus
{
    Success,
    NotInstalled,
    Cancelled,
    Busy,
    InvalidArguments,
    Error
}

public sealed record ConnectProcessResult(
    int ExitCode,
    string StdOut,
    string StdErr);

public sealed record ConnectBridgeResult(
    ConnectBridgeStatus Status,
    ConnectMentalContactsPayload? Payload,
    string? ErrorMessage = null);

public interface IConnectProcessRunner
{
    Task<ConnectProcessResult> RunAsync(string exePath, IReadOnlyList<string> args, CancellationToken cancellationToken);
}

public sealed class DefaultConnectProcessRunner : IConnectProcessRunner
{
    public async Task<ConnectProcessResult> RunAsync(string exePath, IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start KerkenezConnect.exe.");

        // Read both streams concurrently to prevent pipe deadlocks.
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken);
        string[] outputs = await Task.WhenAll(stdoutTask, stderrTask);

        return new ConnectProcessResult(process.ExitCode, outputs[0], outputs[1]);
    }
}

/// <summary>
/// Approval-gated bridge to KerkenezConnect v1.2.0+ (--export-for-mental).
/// Prefers zero-disk --stdout transport and falls back to a validated %TEMP% --out file
/// that is zero-overwritten and deleted immediately after reading.
/// </summary>
public sealed class KerkenezConnectBridgeService
{
    private const string UninstallRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\KerkenezConnect";
    private const string ExeName = "KerkenezConnect.exe";

    private readonly IConnectProcessRunner _runner;
    private readonly Func<string?> _discoverExe;

    public KerkenezConnectBridgeService(
        IConnectProcessRunner? runner = null,
        Func<string?>? discoverExe = null)
    {
        _runner = runner ?? new DefaultConnectProcessRunner();
        _discoverExe = discoverExe ?? TryDiscoverExecutablePath;
    }

    public static string? TryDiscoverExecutablePath()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(UninstallRegistryPath);
            string? installDir = key?.GetValue("InstallLocation") as string;
            if (string.IsNullOrWhiteSpace(installDir))
                return null;

            string candidate = Path.Combine(installDir.Trim().Trim('"'), ExeName);
            return File.Exists(candidate) ? candidate : null;
        }
        catch
        {
            return null;
        }
    }

    public bool IsInstalled() => _discoverExe() is not null;

    public async Task<ConnectBridgeResult> ImportAsync(string? deviceId = null, CancellationToken cancellationToken = default)
    {
        string? exePath = _discoverExe();
        if (string.IsNullOrWhiteSpace(exePath))
            return new ConnectBridgeResult(ConnectBridgeStatus.NotInstalled, null, "KerkenezConnect is not installed.");

        var stdoutArgs = new List<string> { "--export-for-mental", "--stdout" };
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            stdoutArgs.Add("--device");
            stdoutArgs.Add(deviceId.Trim());
        }

        ConnectProcessResult result;
        try
        {
            result = await _runner.RunAsync(exePath, stdoutArgs, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return new ConnectBridgeResult(ConnectBridgeStatus.Cancelled, null);
        }
        catch (Exception ex)
        {
            return new ConnectBridgeResult(ConnectBridgeStatus.Error, null, ex.Message);
        }

        switch (result.ExitCode)
        {
            case 0:
                return ParsePayloadResult(result.StdOut);
            case 1:
                return new ConnectBridgeResult(ConnectBridgeStatus.Cancelled, null);
            case 4:
                return new ConnectBridgeResult(ConnectBridgeStatus.Busy, null, "Another KerkenezConnect export session or dialog is already open.");
            case 3:
                return new ConnectBridgeResult(ConnectBridgeStatus.Error, null, FirstNonEmpty(result.StdErr, "KerkenezConnect export failed."));
            case 2:
                return await RunTempFileFallbackAsync(exePath, deviceId, cancellationToken);
            default:
                return new ConnectBridgeResult(ConnectBridgeStatus.Error, null, FirstNonEmpty(result.StdErr, $"Unexpected exit code {result.ExitCode}."));
        }
    }

    private async Task<ConnectBridgeResult> RunTempFileFallbackAsync(
        string exePath,
        string? deviceId,
        CancellationToken cancellationToken)
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"km-connect-{Guid.NewGuid():N}.json");
        var args = new List<string> { "--export-for-mental", "--out", tempPath };
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            args.Add("--device");
            args.Add(deviceId.Trim());
        }

        try
        {
            ConnectProcessResult result = await _runner.RunAsync(exePath, args, cancellationToken);
            switch (result.ExitCode)
            {
                case 0:
                    if (!File.Exists(tempPath))
                        return new ConnectBridgeResult(ConnectBridgeStatus.Error, null, "KerkenezConnect returned success but did not write the export file.");
                    string json = await File.ReadAllTextAsync(tempPath, Encoding.UTF8, cancellationToken);
                    return ParsePayloadResult(json);
                case 1:
                    return new ConnectBridgeResult(ConnectBridgeStatus.Cancelled, null);
                case 2:
                    return new ConnectBridgeResult(ConnectBridgeStatus.InvalidArguments, null, FirstNonEmpty(result.StdErr, "Invalid bridge arguments."));
                case 4:
                    return new ConnectBridgeResult(ConnectBridgeStatus.Busy, null, "Another KerkenezConnect export session or dialog is already open.");
                default:
                    return new ConnectBridgeResult(ConnectBridgeStatus.Error, null, FirstNonEmpty(result.StdErr, $"KerkenezConnect fallback export failed (exit {result.ExitCode})."));
            }
        }
        catch (OperationCanceledException)
        {
            return new ConnectBridgeResult(ConnectBridgeStatus.Cancelled, null);
        }
        catch (Exception ex)
        {
            return new ConnectBridgeResult(ConnectBridgeStatus.Error, null, ex.Message);
        }
        finally
        {
            ShredTempFile(tempPath);
        }
    }

    private static ConnectBridgeResult ParsePayloadResult(string json)
    {
        try
        {
            ConnectMentalContactsPayload payload = ContactImportParser.ParseConnectMentalContactsJson(json);
            return new ConnectBridgeResult(ConnectBridgeStatus.Success, payload);
        }
        catch (Exception ex)
        {
            return new ConnectBridgeResult(ConnectBridgeStatus.Error, null, ex.Message);
        }
    }

    private static void ShredTempFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return;

            var info = new FileInfo(path);
            if (info.Length > 0 && info.Length <= 16 * 1024 * 1024)
            {
                byte[] zeros = new byte[(int)info.Length];
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
                fs.Write(zeros, 0, zeros.Length);
                fs.Flush(flushToDisk: true);
            }
            File.Delete(path);
        }
        catch
        {
            try { File.Delete(path); } catch { /* best-effort */ }
        }
    }

    private static string FirstNonEmpty(string? preferred, string fallback) =>
        string.IsNullOrWhiteSpace(preferred) ? fallback : preferred.Trim();
}
