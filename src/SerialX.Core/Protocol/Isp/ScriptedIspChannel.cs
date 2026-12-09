namespace SerialX.Core.Protocol.Isp;

/// <summary>golden 测试用的脚本化通道，记录写入并按需返回预设响应。</summary>
public sealed class ScriptedIspChannel : IIspChannel
{
    private readonly Queue<byte[]> _responses;
    private byte[]? _pending;
    private int _offset;

    public ScriptedIspChannel(IEnumerable<byte[]> responses)
    {
        _responses = new Queue<byte[]>(responses);
    }

    public List<byte[]> Writes { get; } = [];

    public ValueTask WriteAsync(byte[] data, CancellationToken cancellationToken = default)
    {
        Writes.Add(data.ToArray());
        return ValueTask.CompletedTask;
    }

    public async ValueTask<byte> ReadByteAsync(CancellationToken cancellationToken = default)
    {
        byte[] bytes = await ReadAsync(1, cancellationToken);
        return bytes[0];
    }

    public ValueTask<byte[]> ReadAsync(int count, CancellationToken cancellationToken = default)
    {
        if (_pending is null || _offset >= _pending.Length)
        {
            if (_responses.Count == 0)
                throw new InvalidOperationException("脚本化通道响应已耗尽。");
            _pending = _responses.Dequeue();
            _offset = 0;
        }

        int take = Math.Min(count, _pending.Length - _offset);
        byte[] result = _pending.AsSpan(_offset, take).ToArray();
        _offset += take;
        return ValueTask.FromResult(result);
    }
}
