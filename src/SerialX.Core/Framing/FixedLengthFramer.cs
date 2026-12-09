using System;

namespace SerialX.Core.Framing;

public sealed class FixedLengthFramer : FramerBase, IFramer
{
    public int FrameLength { get; }
    public FramerKind Kind => FramerKind.FixedLength;

    public FixedLengthFramer(int length) : base(Math.Max(length * 4, 1024))
    {
        if (length <= 0)
            throw new ArgumentOutOfRangeException(nameof(length), "Frame length must be positive.");
        FrameLength = length;
    }

    public void Append(ReadOnlySpan<byte> chunk) => AppendCore(chunk);

    public bool TryReadFrame(out ReadOnlyMemory<byte> frame)
    {
        if (Length < FrameLength) { frame = default; return false; }
        byte[] copy = new byte[FrameLength];
        CurrentSpan.Slice(0, FrameLength).CopyTo(copy);
        ConsumeCore(FrameLength);
        CompleteFrame();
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
        frame = copy;
        return true;
    }

    public void Reset() => ResetCore();
}
