using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SerialX.Automation;

internal sealed class RpcParams
{
    public string Path { get; set; } = string.Empty;
    public int TimeoutMs { get; set; }
    public int MemoryLimitMb { get; set; }
    public bool AllowNetwork { get; set; }
    public bool AllowFileSystem { get; set; }
}

internal sealed class RpcRequest
{
    public string Jsonrpc { get; set; } = "2.0";
    public int Id { get; set; }
    public string Method { get; set; } = string.Empty;
    public RpcParams Params { get; set; } = new();
}

internal sealed class RpcErrorInfo
{
    public int Code { get; set; }
    public string Message { get; set; } = string.Empty;
}

internal sealed class RpcResult
{
    public bool Ready { get; set; }
    public bool Ok { get; set; }
    public int ExitCode { get; set; }
    public string Message { get; set; } = string.Empty;
    public long DurationMs { get; set; }
}

internal sealed class RpcResponse
{
    public string Jsonrpc { get; set; } = string.Empty;
    public int Id { get; set; }
    public RpcResult? Result { get; set; }
    public RpcErrorInfo? Error { get; set; }
}

[JsonSerializable(typeof(RpcRequest))]
[JsonSerializable(typeof(RpcResponse))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class RpcJsonContext : JsonSerializerContext;

/// <summary>子进程 stdio 上的 JSON-RPC 2.0 连接：每行一条消息。</summary>
internal sealed class JsonRpcConnection : IAsyncDisposable
{
    private readonly Process _process;
    private readonly StreamWriter _writer;
    private readonly StreamReader _reader;
    private readonly StreamReader _errorReader;
    private readonly StringBuilder _stderr = new();
    private readonly object _stderrGate = new();
    private int _nextId;

    private JsonRpcConnection(Process process)
    {
        _process = process;
        _writer = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false))
        {
            AutoFlush = true,
            NewLine = "\n",
        };
        _reader = new StreamReader(process.StandardOutput.BaseStream, new UTF8Encoding(false));
        _errorReader = new StreamReader(process.StandardError.BaseStream, new UTF8Encoding(false));
        _ = DrainStderrAsync();
    }

    public bool IsRunning
    {
        get
        {
            try
            {
                return !_process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    public long WorkingSetBytes
    {
        get
        {
            try
            {
                return IsRunning ? _process.WorkingSet64 : 0;
            }
            catch (InvalidOperationException)
            {
                return 0;
            }
        }
    }

    public string Stderr
    {
        get
        {
            lock (_stderrGate)
            {
                return _stderr.ToString();
            }
        }
    }

    public static async Task<JsonRpcConnection> StartAsync(
        string pythonPath,
        string sdkPath,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        string resolvedPython = ResolvePython(pythonPath);

        if (!File.Exists(sdkPath))
        {
            throw new InvalidOperationException($"Python SDK 缺失：{sdkPath}");
        }

        var startInfo = new ProcessStartInfo(resolvedPython)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-I");
        startInfo.ArgumentList.Add("-S");
        startInfo.ArgumentList.Add(sdkPath);
        startInfo.ArgumentList.Add("--rpc");

        Process? process = null;
        bool started = false;
        try
        {
            process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Python 子进程启动失败。");
            var connection = new JsonRpcConnection(process);
            RpcResponse response = await connection.SendAsync("hello", new RpcParams(), cancellationToken)
                .ConfigureAwait(false);
            if (response.Error is not null || response.Result?.Ready != true)
            {
                throw new InvalidOperationException($"脚本沙箱握手失败：{response.Error?.Message ?? "无 ready 应答"}");
            }

            started = true;
            return connection;
        }
        finally
        {
            if (!started && process is not null)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }

                process.Dispose();
            }
        }
    }

    private static string ResolvePython(string pythonPath)
    {
        if (File.Exists(pythonPath))
            return Path.GetFullPath(pythonPath);

        string? pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathVariable))
        {
            foreach (string directory in pathVariable.Split(Path.PathSeparator))
            {
                string candidate = Path.Combine(directory, pythonPath);
                if (File.Exists(candidate))
                    return candidate;

                if (OperatingSystem.IsWindows() && !Path.HasExtension(candidate))
                {
                    string withExtension = candidate + ".exe";
                    if (File.Exists(withExtension))
                        return withExtension;
                }
            }
        }

        throw new InvalidOperationException($"Python 不可用：找不到可执行文件 {pythonPath}");
    }

    public async Task<RpcResponse> SendAsync(
        string method,
        RpcParams parameters,
        CancellationToken cancellationToken)
    {
        int id = Interlocked.Increment(ref _nextId);
        var request = new RpcRequest { Id = id, Method = method, Params = parameters };
        string json = JsonSerializer.Serialize(request, RpcJsonContext.Default.RpcRequest);

        await _writer.WriteLineAsync(json).WaitAsync(cancellationToken).ConfigureAwait(false);
        await _writer.FlushAsync(cancellationToken).ConfigureAwait(false);

        while (true)
        {
            string? line = await _reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                throw new InvalidOperationException("脚本子进程已退出。");
            }

            RpcResponse? response = JsonSerializer.Deserialize(line, RpcJsonContext.Default.RpcResponse);
            if (response is null || response.Id != id)
            {
                continue;
            }

            return response;
        }
    }

    public void Kill()
    {
        if (IsRunning)
        {
            _process.Kill(entireProcessTree: true);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _writer.Dispose();
        _reader.Dispose();
        _errorReader.Dispose();
        if (IsRunning)
        {
            Kill();
        }

        await _process.WaitForExitAsync().ConfigureAwait(false);
        _process.Dispose();
    }

    private async Task DrainStderrAsync()
    {
        try
        {
            string text = await _errorReader.ReadToEndAsync().ConfigureAwait(false);
            if (text.Length == 0)
            {
                return;
            }

            lock (_stderrGate)
            {
                _stderr.Append(text);
            }
        }
        catch (ObjectDisposedException)
        {
            return;
        }
    }
}
