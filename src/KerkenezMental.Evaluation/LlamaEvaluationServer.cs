using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace KerkenezMental.Evaluation;

/// <summary>
/// Manages the local <c>llama-server.exe</c> lifecycle strictly inside the main UI process:
/// - Fresh cryptographically random ephemeral <c>--api-key</c> per launch (localhost isolation).
/// - Windows Job Object with <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c> so child never orphans.
/// - Configurable warm keep-alive timer (default 60 s) that cleanly terminates the server on idle.
/// </summary>
public sealed class LlamaEvaluationServer : IDisposable
{
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly object _stateLock = new();
    private readonly HttpClient _healthHttp;
    private readonly IntPtr _jobHandle;

    private Process? _process;
    private string? _ephemeralApiKey;
    private Uri? _baseUri;
    private Timer? _keepAliveTimer;
    private TimeSpan _keepAliveDuration = TimeSpan.FromSeconds(60);
    private bool _disposed;

    public LlamaEvaluationServer()
    {
        _healthHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        _jobHandle = CreateKillOnCloseJob();
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    public bool IsRunning
    {
        get
        {
            lock (_stateLock)
                return _process is { HasExited: false };
        }
    }

    public Uri? BaseUri
    {
        get
        {
            lock (_stateLock)
                return _baseUri;
        }
    }

    public string? EphemeralApiKey
    {
        get
        {
            lock (_stateLock)
                return _ephemeralApiKey;
        }
    }

    public int? ProcessId
    {
        get
        {
            lock (_stateLock)
                return _process is { HasExited: false } p ? p.Id : null;
        }
    }

    public async Task<LlamaServerEndpoint> EnsureStartedAsync(
        EngineInstallStatus status,
        bool cpuOnly = false,
        int? portOverride = null,
        TimeSpan? keepAliveDuration = null,
        TimeSpan? startupTimeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!status.IsReady || status.Manifest is null || status.BinaryPath is null || status.ModelPath is null)
            throw new InvalidOperationException($"EvaluationEngine is not ready: {status.Reason}");

        await _lifecycleLock.WaitAsync(cancellationToken);
        try
        {
            if (keepAliveDuration is not null)
                _keepAliveDuration = keepAliveDuration.Value;

            lock (_stateLock)
            {
                if (_process is { HasExited: false } && _baseUri is not null && _ephemeralApiKey is not null)
                {
                    ResetKeepAliveTimerLocked();
                    return new LlamaServerEndpoint(_baseUri, _ephemeralApiKey);
                }
            }

            StopInternal();

            string host = status.Manifest.DefaultHost;
            int port = portOverride ?? status.Manifest.DefaultPort;
            string apiKey = GenerateEphemeralApiKey();
            var baseUri = new Uri($"http://{host}:{port}");

            var args = BuildLaunchArguments(status.Manifest, status.ModelPath, host, port, cpuOnly, apiKey);
            var startInfo = new ProcessStartInfo
            {
                FileName = status.BinaryPath,
                WorkingDirectory = status.EngineRoot,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (string arg in args)
                startInfo.ArgumentList.Add(arg);

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            if (!process.Start())
                throw new InvalidOperationException("Failed to start llama-server.exe.");

            // Drain stdout/stderr asynchronously to avoid blocking the child process pipe.
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            AssignProcessToJob(process);

            lock (_stateLock)
            {
                _process = process;
                _baseUri = baseUri;
                _ephemeralApiKey = apiKey;
            }

            try
            {
                TimeSpan timeout = startupTimeout ?? TimeSpan.FromSeconds(45);
                await WaitForHealthAsync(baseUri, status.Manifest.HealthEndpoint, apiKey, process, timeout, cancellationToken);
            }
            catch
            {
                StopInternal();
                throw;
            }

            lock (_stateLock)
            {
                ResetKeepAliveTimerLocked();
            }

            return new LlamaServerEndpoint(baseUri, apiKey);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public void TouchKeepAlive()
    {
        lock (_stateLock)
        {
            if (_process is { HasExited: false })
                ResetKeepAliveTimerLocked();
        }
    }

    public void Stop()
    {
        StopInternal();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        StopInternal();
        _healthHttp.Dispose();
        _lifecycleLock.Dispose();
        if (_jobHandle != IntPtr.Zero)
            CloseHandle(_jobHandle);
    }

    internal static List<string> BuildLaunchArguments(
        EngineBundleManifest manifest,
        string modelPath,
        string host,
        int port,
        bool cpuOnly,
        string ephemeralApiKey)
    {
        IReadOnlyList<string> template = cpuOnly && manifest.CpuFallbackArgs.Count > 0
            ? manifest.CpuFallbackArgs
            : manifest.DefaultArgs;

        var args = new List<string>(template.Count + 6);
        bool hasLogVerbosity = false;

        for (int i = 0; i < template.Count; i++)
        {
            string token = template[i]
                .Replace("{model}", modelPath, StringComparison.Ordinal)
                .Replace("{host}", host, StringComparison.Ordinal)
                .Replace("{port}", port.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

            if (token is "-lv" or "--log-verbosity")
                hasLogVerbosity = true;

            args.Add(token);
        }

        if (!hasLogVerbosity)
        {
            args.Add("-lv");
            args.Add("0");
        }

        args.Add("--api-key");
        args.Add(ephemeralApiKey);

        return args;
    }

    private async Task WaitForHealthAsync(
        Uri baseUri,
        string healthEndpoint,
        string apiKey,
        Process process,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        var healthUri = new Uri(baseUri, healthEndpoint.StartsWith('/') ? healthEndpoint : "/" + healthEndpoint);

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process.HasExited)
                throw new InvalidOperationException($"llama-server.exe exited prematurely with code {process.ExitCode}.");

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, healthUri);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                using var resp = await _healthHttp.SendAsync(req, cancellationToken);
                if (resp.IsSuccessStatusCode)
                    return;
            }
            catch (HttpRequestException)
            {
                // Still booting.
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Single probe timed out while loading model.
            }

            await Task.Delay(200, cancellationToken);
        }

        throw new TimeoutException($"llama-server.exe did not become healthy within {timeout.TotalSeconds:F1} s.");
    }

    private void ResetKeepAliveTimerLocked()
    {
        _keepAliveTimer?.Dispose();
        if (_keepAliveDuration <= TimeSpan.Zero || _disposed)
        {
            _keepAliveTimer = null;
            return;
        }

        _keepAliveTimer = new Timer(
            static state => ((LlamaEvaluationServer)state!).StopInternal(),
            this,
            _keepAliveDuration,
            Timeout.InfiniteTimeSpan);
    }

    private void StopInternal()
    {
        Process? toKill;
        lock (_stateLock)
        {
            _keepAliveTimer?.Dispose();
            _keepAliveTimer = null;
            toKill = _process;
            _process = null;
            _baseUri = null;
            _ephemeralApiKey = null;
        }

        if (toKill is null)
            return;

        try
        {
            if (!toKill.HasExited)
            {
                toKill.Kill(entireProcessTree: true);
                toKill.WaitForExit(3000);
            }
        }
        catch
        {
            // Process already exited.
        }
        finally
        {
            toKill.Dispose();
        }
    }

    private void OnProcessExit(object? sender, EventArgs e) => StopInternal();

    private static string GenerateEphemeralApiKey()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        try
        {
            return Convert.ToHexStringLower(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    #region Windows Job Object

    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    private static IntPtr CreateKillOnCloseJob()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return IntPtr.Zero;

        IntPtr handle = CreateJobObject(IntPtr.Zero, null);
        if (handle == IntPtr.Zero)
            return IntPtr.Zero;

        var ext = new JobObjectExtendedLimitInformation
        {
            BasicLimitInformation = new JobObjectBasicLimitInformation
            {
                LimitFlags = JobObjectLimitKillOnJobClose
            }
        };

        int size = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(ext, ptr, false);
            if (!SetInformationJobObject(handle, 9, ptr, (uint)size))
            {
                CloseHandle(handle);
                return IntPtr.Zero;
            }
            return handle;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private void AssignProcessToJob(Process process)
    {
        if (_jobHandle == IntPtr.Zero || process.HasExited)
            return;

        try
        {
            AssignProcessToJobObject(_jobHandle, process.Handle);
        }
        catch
        {
            // Best-effort; StopInternal() also kills the process tree explicitly.
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(IntPtr hJob, int jobObjectInfoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryLimit;
        public UIntPtr PeakJobMemoryLimit;
    }

    #endregion
}

public sealed record LlamaServerEndpoint(Uri BaseUri, string ApiKey);
