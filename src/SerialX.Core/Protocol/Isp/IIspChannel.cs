namespace SerialX.Core.Protocol.Isp;

/// <summary>ISP 字节通道抽象：真实会话与 golden 脚本共用（ADR-0007/0008）。</summary>
public interface IIspChannel
{
    ValueTask WriteAsync(byte[] data, CancellationToken cancellationToken = default);

    ValueTask<byte> ReadByteAsync(CancellationToken cancellationToken = default);

    ValueTask<byte[]> ReadAsync(int count, CancellationToken cancellationToken = default);
}
