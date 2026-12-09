using System.Buffers;

namespace SerialX.Core.Framing;

public abstract class FramerBase
{
    private byte[] _buffer = Array.Empty<byte>();
    private int _allocatedCapacity;

    protected int Length { get; private set; }
    protected int MaxCapacity { get; }
    protected ReadOnlySpan<byte> CurrentSpan => _buffer.AsSpan(0, Length);

    /// <summary>
    /// 最近一次产出的帧是否因超过 maxFrame 被截断。
    /// 调用方在 TryReadFrame/TryFlushFrame 返回 true 后读取此属性，据此置 FrameFlags.Truncated。
    /// </summary>
    public bool LastFrameTruncated { get; private set; }

    private bool _truncatedPending;

    protected FramerBase(int maxCapacity)
    {
        if (maxCapacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxCapacity), "Max capacity must be positive.");
        MaxCapacity = maxCapacity;
    }

    protected void AppendCore(ReadOnlySpan<byte> chunk)
    {
        if (chunk.IsEmpty) return;
        int toCopy = Math.Min(MaxCapacity - Length, chunk.Length);
        EnsureCapacity(Length + toCopy);
        chunk[..toCopy].CopyTo(_buffer.AsSpan(Length));
        Length += toCopy;
        if (toCopy < chunk.Length) _truncatedPending = true;
    }

    /// <summary>产出帧时调用，把挂起的截断标记转移到 LastFrameTruncated。</summary>
    protected void CompleteFrame()
    {
        LastFrameTruncated = _truncatedPending;
        _truncatedPending = false;
    }

    private void EnsureCapacity(int required)
    {
        if (required <= _allocatedCapacity) return;
        int newCapacity = Math.Max(_allocatedCapacity * 2, required);
        byte[] newBuffer = ArrayPool<byte>.Shared.Rent(newCapacity);
        if (Length > 0) _buffer.AsSpan(0, Length).CopyTo(newBuffer);
        if (_buffer.Length > 0) ArrayPool<byte>.Shared.Return(_buffer, clearArray: true);
        _buffer = newBuffer;
        _allocatedCapacity = newCapacity;
    }

    protected ReadOnlyMemory<byte> GetFrameCore(int count)
        => new(_buffer, 0, count);

    protected void ConsumeCore(int count)
    {
        if (count < 0 || count > Length)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (count == Length) { Length = 0; return; }
        _buffer.AsSpan(count, Length - count).CopyTo(_buffer);
        Length -= count;
    }

    protected void ResetCore()
    {
        if (_buffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_buffer, clearArray: true);
            _buffer = Array.Empty<byte>();
            _allocatedCapacity = 0;
        }
        Length = 0;
        LastFrameTruncated = false;
        _truncatedPending = false;
    }
}
