using System;

namespace SerialX.Core.Framing;

public sealed class DelimiterFramer : FramerBase, IFramer
{
    private readonly byte[] _delimiter;
    private readonly bool _includeDelimiter;

    public ReadOnlyMemory<byte> Delimiter => new(_delimiter);
    public bool IncludeDelimiter => _includeDelimiter;
    public FramerKind Kind => FramerKind.Delimiter;

    public DelimiterFramer(ReadOnlySpan<byte> delimiter, bool includeDelimiter = false, int maxFrame = 8192)
        : base(maxFrame)
    {
        if (delimiter.IsEmpty)
            throw new ArgumentException("Delimiter must be non-empty.", nameof(delimiter));
        _delimiter = delimiter.ToArray();
        _includeDelimiter = includeDelimiter;
    }

    public void Append(ReadOnlySpan<byte> chunk) => AppendCore(chunk);

    public bool TryReadFrame(out ReadOnlyMemory<byte> frame)
    {
        if (Length == 0) { frame = default; return false; }

        int idx = CurrentSpan.IndexOf(_delimiter.AsSpan());
        if (idx >= 0)
        {
            int frameLen = _includeDelimiter ? idx + _delimiter.Length : idx;
            byte[] copy = new byte[frameLen];
            CurrentSpan.Slice(0, frameLen).CopyTo(copy);
            ConsumeCore(idx + _delimiter.Length);
            CompleteFrame();
            frame = copy;
            return true;
        }

        if (Length >= MaxCapacity)
        {
            byte[] copy = new byte[MaxCapacity];
            CurrentSpan.Slice(0, MaxCapacity).CopyTo(copy);
            ConsumeCore(MaxCapacity);
            CompleteFrame();
            frame = copy;
            return true;
        }

        frame = default;
        return false;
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
