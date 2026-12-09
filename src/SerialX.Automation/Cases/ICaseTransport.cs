namespace SerialX.Automation.Cases;

/// <summary>用例执行所用的字节通道；由 CLI 的串口/网络适配器或测试假实现提供。</summary>
public interface ICaseTransport : IAsyncDisposable
{
    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default);

    ValueTask<byte[]> ReadAsync(CancellationToken cancellationToken = default);
}
