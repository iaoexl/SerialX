namespace SerialX.Automation;

/// <summary>脚本执行结果。</summary>
/// <param name="Ok">是否成功完成（退出码 0 且无未捕获异常）。</param>
/// <param name="Message">失败时的错误摘要；成功时为最后一行输出。</param>
/// <param name="ExitCode">进程退出码。<see cref="int.MinValue"/> 表示被超时或内存限制强制终止。</param>
/// <param name="Duration">实际耗时。</param>
public readonly record struct ScriptRunResult(
    bool Ok,
    string Message,
    int ExitCode,
    TimeSpan Duration);

/// <summary>
/// 脚本宿主：在独立进程中运行用户 Python 脚本，通过 stdio 上的 JSON-RPC 2.0 与引擎通信。
/// 实现见任务卡 T-030。
/// </summary>
public interface IScriptHost : IAsyncDisposable
{
    /// <summary>子进程是否存活。</summary>
    bool IsRunning { get; }

    /// <summary>启动子进程并完成握手（<c>hello</c> 方法）。</summary>
    ValueTask StartAsync(CancellationToken cancellationToken = default);

    /// <summary>请求终止。超时未退出则强杀。</summary>
    ValueTask StopAsync();

    /// <summary>执行一个脚本文件并等待结束。</summary>
    ValueTask<ScriptRunResult> RunFileAsync(string scriptPath, CancellationToken cancellationToken = default);
}
