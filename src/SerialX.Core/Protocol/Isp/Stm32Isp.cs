namespace SerialX.Core.Protocol.Isp;

/// <summary>STM32 / GD32 bootloader 最小流程（ADR-0007）。</summary>
public sealed class Stm32Isp
{
    public const byte Ack = 0x79;
    public const byte Nak = 0x1F;

    private readonly IIspChannel _channel;

    public Stm32Isp(IIspChannel channel) => _channel = channel;

    public IReadOnlyList<string> Stages { get; } = new List<string>();

    public async Task<bool> HandshakeAsync(CancellationToken cancellationToken = default)
    {
        ((List<string>)Stages).Add("sync");
        await _channel.WriteAsync([0x7F], cancellationToken);
        if (!await ExpectAckAsync(cancellationToken))
            return false;

        ((List<string>)Stages).Add("get");
        await _channel.WriteAsync([0x00, 0xFF], cancellationToken);
        return await ExpectAckAsync(cancellationToken);
    }

    public async Task<bool> WriteMemoryAsync(uint address, byte[] data, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ((List<string>)Stages).Add("write");

        byte[] addrBytes =
        [
            (byte)(address >> 24), (byte)(address >> 16), (byte)(address >> 8), (byte)address,
        ];
        byte addrXor = Xor(addrBytes);
        byte len = checked((byte)data.Length);
        byte dataXor = Xor(data);

        var frame = new List<byte> { 0x31, 0xCE };
        frame.AddRange(addrBytes);
        frame.Add(addrXor);
        frame.Add(len);
        frame.AddRange(data);
        frame.Add(dataXor);
        await _channel.WriteAsync([.. frame], cancellationToken);
        return await ExpectAckAsync(cancellationToken);
    }

    private async Task<bool> ExpectAckAsync(CancellationToken cancellationToken)
    {
        byte response = await _channel.ReadByteAsync(cancellationToken);
        return response == Ack;
    }

    private static byte Xor(ReadOnlySpan<byte> bytes)
    {
        byte result = 0;
        foreach (byte b in bytes)
            result ^= b;
        return result;
    }
}
