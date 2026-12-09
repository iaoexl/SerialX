using System.Diagnostics;

namespace SerialX.Core.Framing;

public sealed class IdleFramer(int gapMs = 20, int maxFrame = 4096)
    : FramerBase(maxFrame), IFramer
{
    public int GapMs { get; } = gapMs;
    public int MaxFrame { get; } = maxFrame;
    public FramerKind Kind => FramerKind.Idle;

    private long _lastAppendTimestamp;

    public void Append(ReadOnlySpan<byte> chunk)
    {
        AppendCore(chunk);
        _lastAppendTimestamp = Stopwatch.GetTimestamp();
    }

    public bool TryReadFrame(out ReadOnlyMemory<byte> frame)
    {
        if (Length == 0) { frame = default; return false; }

        bool forced = Length >= MaxFrame;
        bool idleExpired = _lastAppendTimestamp != 0
            && Stopwatch.GetElapsedTime(_lastAppendTimestamp).TotalMilliseconds >= GapMs;

        if (!forced && !idleExpired) { frame = default; return false; }

        byte[] copy = new byte[Length];
        CurrentSpan.CopyTo(copy);
        ConsumeCore(Length);
        CompleteFrame();
        _lastAppendTimestamp = 0;
        frame = copy;
        return true;
    }

    public bool TryFlushFrame(out ReadOnlyMemory<byte> frame)
    {
        if (Length == 0) { frame = default; return false; }
        byte[] copy = new byte[Length];
        CurrentSpan.CopyTo(copy);
        ConsumeCore(Length);
        CompleteFrame();
        _lastAppendTimestamp = 0;
        frame = copy;
        return true;
    }

    public void Reset()
    {
        ResetCore();
        _lastAppendTimestamp = 0;
    }
}
