namespace SerialX.Core.Protocol.Isp;

/// <summary>STC / IAP15 ISP 握手与写入流程（ADR-0008）。</summary>
public sealed class StcIsp
{
    private readonly IIspChannel _channel;

    public StcIsp(IIspChannel channel) => _channel = channel;

    public IReadOnlyList<string> Stages { get; } = new List<string>();

    public byte[]? DetectedModel { get; private set; }

    public async Task<bool> HandshakeAsync(CancellationToken cancellationToken = default)
    {
        ((List<string>)Stages).Add("sync");
        await _channel.WriteAsync([0x7F, 0x7F, 0x7F, 0x7F], cancellationToken);
        byte[] response = await _channel.ReadAsync(5, cancellationToken);
        if (response.Length < 5 || response[0] != 0x68)
            return false;

        DetectedModel = response[1..];
        ((List<string>)Stages).Add("identify");
        return true;
    }

    public async Task<bool> WriteAsync(byte[] data, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (DetectedModel is null)
            throw new InvalidOperationException("尚未完成型号识别。");

        ((List<string>)Stages).Add("erase");
        byte[] erase = [0x16, 0x11, 0x0A, 0x00, 0x00];
        await _channel.WriteAsync(erase, cancellationToken);

        ((List<string>)Stages).Add("write");
        var frame = new List<byte> { 0x22 };
        frame.AddRange(data);
        frame.Add(Checksum(frame));
        await _channel.WriteAsync([.. frame], cancellationToken);
        return true;
    }

    public static byte Checksum(IReadOnlyList<byte> bytes)
    {
        int sum = 0;
        foreach (byte b in bytes)
            sum += b;
        return (byte)sum;
    }
}
