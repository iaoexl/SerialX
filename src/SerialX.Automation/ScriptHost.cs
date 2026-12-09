using System.Diagnostics;

namespace SerialX.Automation;

/// <summary>
/// 在独立 CPython 进程中运行不可信脚本。通过 stdio JSON-RPC 2.0 通信，
/// 超时或内存越界时用 <see cref="Process.Kill()"/> 强杀，结果退出码为 <see cref="int.MinValue"/>。
/// </summary>
public sealed class ScriptHost : IScriptHost
{
    private readonly ScriptHostOptions _options;
    private readonly string _sdkPath;
    private JsonRpcConnection? _connection;
    private CancellationTokenSource? _memoryMonitorCts;
    private bool _killedByLimit;
    private bool _disposed;

    public ScriptHost(ScriptHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.PythonPath))
            throw new ArgumentException("PythonPath 不能为空。", nameof(options));
        if (string.IsNullOrWhiteSpace(options.WorkingDirectory) || !Directory.Exists(options.WorkingDirectory))
            throw new ArgumentException("WorkingDirectory 必须是已存在的目录。", nameof(options));
        if (options.Timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "Timeout 必须为正数。");
        if (options.MemoryLimitMb < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MemoryLimitMb 不能为负数。");

        _options = options;
        _sdkPath = LocateSdk();
    }

    public bool IsRunning => _connection?.IsRunning == true;

    public async ValueTask StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsRunning)
            return;

        _connection = await JsonRpcConnection
            .StartAsync(_options.PythonPath, _sdkPath, _options.WorkingDirectory, cancellationToken)
            .ConfigureAwait(false);
        _killedByLimit = false;
        StartMemoryMonitor();
    }

    public async ValueTask<ScriptRunResult> RunFileAsync(
        string scriptPath,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsRunning)
            await StartAsync(cancellationToken).ConfigureAwait(false);

        string fullPath = Path.GetFullPath(scriptPath, _options.WorkingDirectory);
        if (!File.Exists(fullPath))
            return new ScriptRunResult(false, $"脚本不存在：{fullPath}", 1, TimeSpan.Zero);

        _killedByLimit = false;
        var watch = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);

        var parameters = new RpcParams
        {
            Path = fullPath,
            TimeoutMs = (int)_options.Timeout.TotalMilliseconds,
            MemoryLimitMb = _options.MemoryLimitMb,
            AllowNetwork = _options.AllowNetwork,
            AllowFileSystem = _options.AllowFileSystem,
        };

        JsonRpcConnection connection = _connection!;
        try
        {
            RpcResponse response = await connection.SendAsync("run", parameters, timeout.Token)
                .ConfigureAwait(false);
            watch.Stop();

            if (response.Error is not null)
            {
                return new ScriptRunResult(false, response.Error.Message, 1, watch.Elapsed);
            }

            RpcResult? result = response.Result;
            if (result is null)
            {
                return new ScriptRunResult(false, "脚本未返回结果。", 1, watch.Elapsed);
            }

            string message = result.Message;
            if (!result.Ok && string.IsNullOrEmpty(message))
            {
                message = connection.Stderr;
            }

            return new ScriptRunResult(result.Ok, message, result.ExitCode, watch.Elapsed);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            watch.Stop();
            connection.Kill();
            _connection = null;
            StopMemoryMonitor();
            return new ScriptRunResult(false, $"脚本执行超时（{_options.Timeout.TotalSeconds:F1}s），已强制终止。",
                int.MinValue, watch.Elapsed);
        }
        catch (InvalidOperationException) when (_killedByLimit)
        {
            watch.Stop();
            _connection = null;
            return new ScriptRunResult(false, $"脚本内存超过 {_options.MemoryLimitMb} MB，已强制终止。",
                int.MinValue, watch.Elapsed);
        }
    }

    public async ValueTask StopAsync()
    {
        JsonRpcConnection? connection = _connection;
        if (connection is null)
            return;

        bool closed = await TrySendShutdownAsync(connection).ConfigureAwait(false);
        if (!closed || connection.IsRunning)
        {
            connection.Kill();
        }

        _connection = null;
        StopMemoryMonitor();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        _disposed = true;
        StopMemoryMonitor();
        JsonRpcConnection? connection = _connection;
        _connection = null;
        if (connection is not null)
            await connection.DisposeAsync().ConfigureAwait(false);
    }

    private static async Task<bool> TrySendShutdownAsync(JsonRpcConnection connection)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            RpcResponse response = await connection.SendAsync("shutdown", new RpcParams(), cts.Token)
                .ConfigureAwait(false);
            return response.Error is null && response.Result?.Ready == true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void StartMemoryMonitor()
    {
        if (_options.MemoryLimitMb <= 0)
            return;

        StopMemoryMonitor();
        _memoryMonitorCts = new CancellationTokenSource();
        _ = MonitorMemoryAsync(_memoryMonitorCts.Token);
    }

    private void StopMemoryMonitor()
    {
        if (_memoryMonitorCts is null)
            return;

        _memoryMonitorCts.Cancel();
        _memoryMonitorCts.Dispose();
        _memoryMonitorCts = null;
    }

    private async Task MonitorMemoryAsync(CancellationToken cancellationToken)
    {
        long limitBytes = (long)_options.MemoryLimitMb * 1024 * 1024;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            JsonRpcConnection? connection = _connection;
            if (connection is null || !connection.IsRunning)
                continue;

            if (connection.WorkingSetBytes > limitBytes)
            {
                _killedByLimit = true;
                connection.Kill();
                _connection = null;
                return;
            }
        }
    }

    private static string LocateSdk()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "python", "serialx", "serialx.py");
        if (File.Exists(local))
            return local;

        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SerialX.sln")))
            {
                return Path.Combine(dir.FullName, "python", "serialx", "serialx.py");
            }

            dir = dir.Parent;
        }

        return local;
    }
}
