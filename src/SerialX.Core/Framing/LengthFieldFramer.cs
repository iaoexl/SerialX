using System.Buffers.Binary;

namespace SerialX.Core.Framing;

/// <summary>
/// 按帧头 + 长度字段切帧。长度字段偏移、字长、字节序与是否包含帧头前缀均可配置。
/// 帧头不匹配时逐字节滑动查找；空帧可跳过；长度超界时丢弃并重置缓冲。
/// </summary>
public sealed class LengthFieldFramer : FramerBase, IFramer
{
    private readonly byte[] _header;
    private readonly int _lengthOffset;
    private readonly int _lengthSize;
    private readonly bool _bigEndian;
    private readonly bool _lengthIncludesHeader;
    private readonly bool _skipEmptyFrames;

    public LengthFieldFramer(
        ReadOnlyMemory<byte> header,
        int lengthOffset,
        int lengthSize,
        bool bigEndian,
        bool lengthIncludesHeader,
        int maxFrame,
        bool skipEmptyFrames = true)
        : base(maxFrame)
    {
        if (header.Length == 0)
            throw new ArgumentException("帧头不能为空。", nameof(header));
        if (lengthOffset < header.Length)
            throw new ArgumentOutOfRangeException(nameof(lengthOffset), "长度字段偏移不能落在帧头内部。");
        if (lengthSize is not (1 or 2 or 4))
            throw new ArgumentOutOfRangeException(nameof(lengthSize), "长度字段字长只支持 1/2/4 字节。");

        _header = header.ToArray();
        _lengthOffset = lengthOffset;
        _lengthSize = lengthSize;
        _bigEndian = bigEndian;
        _lengthIncludesHeader = lengthIncludesHeader;
        _skipEmptyFrames = skipEmptyFrames;
    }

    public FramerKind Kind => FramerKind.LengthField;

    /// <summary>按 Modbus-TCP 形态构造：帧头 00 02，长度偏移 4，2 字节大端，不含帧头。</summary>
    public static LengthFieldFramer CreateModbusTcp(int maxFrame = 4096) =>
        new(new byte[] { 0x00, 0x02 }, 4, 2, bigEndian: true, lengthIncludesHeader: false, maxFrame);

    public void Append(ReadOnlySpan<byte> chunk) => AppendCore(chunk);

    public bool TryReadFrame(out ReadOnlyMemory<byte> frame)
    {
        while (true)
        {
            int headerIndex = IndexOfHeader(CurrentSpan, _header);
            if (headerIndex < 0)
            {
                int keep = _header.Length - 1;
                if (Length > keep)
                    ConsumeCore(Length - keep);
                frame = default;
                return false;
            }

            if (headerIndex > 0)
            {
                ConsumeCore(headerIndex);
            }

            if (Length < _lengthOffset + _lengthSize)
            {
                frame = default;
                return false;
            }

            long declaredLength = ReadLength(CurrentSpan.Slice(_lengthOffset, _lengthSize));
            if (declaredLength == 0 && _skipEmptyFrames)
            {
                ConsumeCore(_lengthOffset + _lengthSize);
                if (Length == 0)
                {
                    frame = default;
                    return false;
                }

                continue;
            }

            long totalLength = _lengthIncludesHeader
                ? declaredLength
                : (long)_lengthOffset + _lengthSize + declaredLength;

            if (totalLength < _lengthOffset + _lengthSize || totalLength > MaxCapacity)
            {
                ResetCore();
                frame = default;
                return false;
            }

            if (Length < totalLength)
            {
                frame = default;
                return false;
            }

            byte[] copy = new byte[(int)totalLength];
            CurrentSpan[..(int)totalLength].CopyTo(copy);
            ConsumeCore((int)totalLength);
            CompleteFrame();
            frame = copy;
            return true;
        }
    }

    public bool TryFlushFrame(out ReadOnlyMemory<byte> frame)
    {
        if (Length == 0)
        {
            frame = default;
            return false;
        }

        byte[] copy = new byte[Length];
        CurrentSpan.CopyTo(copy);
        ConsumeCore(Length);
        CompleteFrame();
        frame = copy;
        return true;
    }

    public void Reset() => ResetCore();

    private long ReadLength(ReadOnlySpan<byte> field) => _lengthSize switch
    {
        1 => field[0],
        2 => _bigEndian
            ? BinaryPrimitives.ReadUInt16BigEndian(field)
            : BinaryPrimitives.ReadUInt16LittleEndian(field),
        4 => _bigEndian
            ? BinaryPrimitives.ReadUInt32BigEndian(field)
            : BinaryPrimitives.ReadUInt32LittleEndian(field),
        _ => throw new InvalidOperationException("不支持的长度字段字长。"),
    };

    private static int IndexOfHeader(ReadOnlySpan<byte> buffer, ReadOnlySpan<byte> header)
    {
        if (buffer.Length < header.Length)
            return -1;

        for (int i = 0; i <= buffer.Length - header.Length; i++)
        {
            bool matched = true;
            for (int j = 0; j < header.Length; j++)
            {
                if (buffer[i + j] != header[j])
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
                return i;
        }

        return -1;
    }
}
