using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace SerialX.Core.Recorder;

/// <summary>从抓包文件解出的一帧，负载由读取器持有副本，可安全留存。</summary>
public sealed record CaptureFrame(
    ulong TsNs,
    ushort SessionId,
    Direction Direction,
    FrameFlags Flags,
    byte[] Payload);

/// <summary>
/// 流式读取 <c>.sxcap</c>。打开时只解析文件头、会话表与尾部索引；
/// 缺失文件尾或索引损坏时顺序扫描重建索引并置 <see cref="WasTruncated"/>。
/// </summary>
public sealed class CaptureReader : IDisposable
{
    private const int FileHeaderSize = 64;
    private const int RecordHeaderSize = 16;
    private const int IndexHeaderSize = 12;
    private const int FooterSize = 16;
    private const int MaxPayloadLength = 4 * 1024 * 1024;
    private const ulong SupportedFormatVersion = 1;

    private readonly FileStream _stream;
    private readonly List<CaptureSessionInfo> _sessions = new();
    private ulong[] _offsets = Array.Empty<ulong>();
    private long _streamPosition;

    public CaptureReader(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            64 * 1024,
            FileOptions.RandomAccess);

        bool initialized = false;
        try
        {
            long length = _stream.Length;
            if (length < FileHeaderSize)
            {
                throw new InvalidDataException("抓包文件短于 64 字节文件头。");
            }

            Span<byte> header = stackalloc byte[FileHeaderSize];
            ReadExactlyAt(0, header);
            if (Encoding.ASCII.GetString(header[..4]) != "SXCP")
            {
                throw new InvalidDataException("抓包文件 magic 不是 SXCP。");
            }

            FormatVersion = BinaryPrimitives.ReadUInt16LittleEndian(header[4..6]);
            if (FormatVersion != SupportedFormatVersion)
            {
                throw new InvalidDataException($"不支持的抓包格式版本 {FormatVersion}，仅支持 {SupportedFormatVersion}。");
            }

            if (BinaryPrimitives.ReadUInt16LittleEndian(header[6..8]) != FileHeaderSize)
            {
                throw new InvalidDataException("抓包文件头长度不是 64 字节。");
            }

            ushort sessionCount = BinaryPrimitives.ReadUInt16LittleEndian(header[8..10]);
            if (BinaryPrimitives.ReadUInt16LittleEndian(header[10..12]) != 0)
            {
                throw new InvalidDataException("抓包文件头 reserved0 必须为 0。");
            }

            for (int i = 20; i < FileHeaderSize; i++)
            {
                if (header[i] != 0)
                {
                    throw new InvalidDataException("抓包文件头保留区必须为全 0。");
                }
            }

            EpochUtcNs = unchecked((long)BinaryPrimitives.ReadUInt64LittleEndian(header[12..20]));
            ReadSessionTable(sessionCount, length);
            DataStart = _streamPosition;

            if (!TryLoadIndex(length))
            {
                WasTruncated = true;
                RebuildIndex(length);
            }

            initialized = true;
        }
        finally
        {
            if (!initialized)
            {
                _stream.Dispose();
            }
        }
    }

    /// <summary>文件中的 formatVersion，当前必须为 1。</summary>
    public ushort FormatVersion { get; }

    /// <summary>录制起点墙钟（Unix 纳秒）。</summary>
    public long EpochUtcNs { get; }

    /// <summary>会话表。</summary>
    public IReadOnlyList<CaptureSessionInfo> Sessions => _sessions;

    /// <summary>可随机定位的记录数。</summary>
    public long FrameCount => _offsets.LongLength;

    /// <summary>文件尾缺失/损坏或索引无效时为 true。</summary>
    public bool WasTruncated { get; private set; }

    /// <summary>记录区起始偏移。</summary>
    public long DataStart { get; private set; }

    /// <summary>索引块起始偏移；降级模式下为 0。</summary>
    public long IndexOffset { get; private set; }

    /// <summary>索引块字节数；降级模式下为 0。</summary>
    public int IndexLength { get; private set; }

    /// <summary>按索引顺序随机取第 <paramref name="index"/> 帧。</summary>
    public CaptureFrame ReadAt(long index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        if ((ulong)index >= (ulong)_offsets.LongLength)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        return ReadRecord((long)_offsets[index]);
    }

    /// <summary>按记录顺序流式枚举全部帧，不把文件整体载入内存。</summary>
    public IEnumerable<CaptureFrame> ReadAll()
    {
        for (long i = 0; i < _offsets.LongLength; i++)
        {
            yield return ReadRecord((long)_offsets[i]);
        }
    }

    /// <summary>查会话名；未登记时返回十进制序号。</summary>
    public string SessionName(ushort id)
    {
        for (int i = 0; i < _sessions.Count; i++)
        {
            if (_sessions[i].Id == id)
            {
                return _sessions[i].Name;
            }
        }

        return id.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public void Dispose() => _stream.Dispose();

    private void ReadSessionTable(ushort sessionCount, long length)
    {
        byte[] text = new byte[255];
        byte[] prefix = new byte[4];
        byte[] descLengthBytes = new byte[2];
        for (int i = 0; i < sessionCount; i++)
        {
            ReadExactlyAt(_streamPosition, prefix);
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(prefix.AsSpan(..2));
            ushort nameLength = BinaryPrimitives.ReadUInt16LittleEndian(prefix.AsSpan(2..4));
            if (id == 0 || nameLength > 255 || _streamPosition + 4 + nameLength + 2 > length)
            {
                throw new InvalidDataException("会话表记录损坏。");
            }

            ReadExactlyAt(_streamPosition, text.AsSpan(0, nameLength));
            string name = Encoding.UTF8.GetString(text, 0, nameLength);

            ReadExactlyAt(_streamPosition, descLengthBytes);
            ushort descLength = BinaryPrimitives.ReadUInt16LittleEndian(descLengthBytes);
            if (descLength > 255 || _streamPosition + descLength > length)
            {
                throw new InvalidDataException("会话表描述长度损坏。");
            }

            ReadExactlyAt(_streamPosition, text.AsSpan(0, descLength));
            string description = Encoding.UTF8.GetString(text, 0, descLength);
            _sessions.Add(new CaptureSessionInfo(id, name, description));
        }
    }

    private bool TryLoadIndex(long length)
    {
        if ((ulong)length < (ulong)DataStart + FooterSize)
        {
            return false;
        }

        Span<byte> footer = stackalloc byte[FooterSize];
        ReadExactlyAt(length - FooterSize, footer);
        if (Encoding.ASCII.GetString(footer[12..16]) != "SXEN")
        {
            return false;
        }

        ulong indexOffset = BinaryPrimitives.ReadUInt64LittleEndian(footer[..8]);
        uint indexLength = BinaryPrimitives.ReadUInt32LittleEndian(footer[8..12]);
        if (indexOffset < (ulong)DataStart || indexOffset + indexLength + FooterSize != (ulong)length)
        {
            return false;
        }

        Span<byte> indexHeader = stackalloc byte[IndexHeaderSize];
        ReadExactlyAt((long)indexOffset, indexHeader);
        if (Encoding.ASCII.GetString(indexHeader[..4]) != "SXIX" ||
            BinaryPrimitives.ReadUInt16LittleEndian(indexHeader[4..6]) != SupportedFormatVersion ||
            BinaryPrimitives.ReadUInt16LittleEndian(indexHeader[6..8]) != 0)
        {
            return false;
        }

        uint entryCount = BinaryPrimitives.ReadUInt32LittleEndian(indexHeader[8..12]);
        if (indexLength != IndexHeaderSize + (long)entryCount * sizeof(ulong))
        {
            return false;
        }

        if (entryCount > (ulong)((length - DataStart) / RecordHeaderSize))
        {
            return false;
        }

        var offsets = new ulong[entryCount];
        ReadExactlyAt((long)indexOffset + IndexHeaderSize, MemoryMarshal.AsBytes(offsets.AsSpan()));
        for (int i = 0; i < offsets.Length; i++)
        {
            if (offsets[i] < (ulong)DataStart || offsets[i] + RecordHeaderSize > indexOffset)
            {
                return false;
            }
        }

        _offsets = offsets;
        IndexOffset = (long)indexOffset;
        IndexLength = (int)indexLength;
        return true;
    }

    private void RebuildIndex(long length)
    {
        var offsets = new List<ulong>();
        byte[] header = new byte[RecordHeaderSize];
        long position = DataStart;

        while (position + RecordHeaderSize <= length)
        {
            ReadExactlyAt(position, header);
            if (!TryParseHeader(header, out _, out _, out _, out _, out uint payloadLength) ||
                position + RecordHeaderSize + payloadLength > length)
            {
                break;
            }

            offsets.Add((ulong)position);
            position += RecordHeaderSize + payloadLength;
        }

        _offsets = offsets.ToArray();
        IndexOffset = 0;
        IndexLength = 0;
    }

    private CaptureFrame ReadRecord(long offset)
    {
        Span<byte> header = stackalloc byte[RecordHeaderSize];
        ReadExactlyAt(offset, header);
        if (!TryParseHeader(header, out ulong tsNs, out ushort sessionId, out Direction direction,
                out FrameFlags flags, out uint payloadLength))
        {
            throw new InvalidDataException($"记录头损坏（偏移 {offset}）。");
        }

        if (offset + RecordHeaderSize + payloadLength > _stream.Length)
        {
            throw new InvalidDataException($"记录负载被截断（偏移 {offset}）。");
        }

        byte[] payload = new byte[payloadLength];
        ReadExactlyAt(offset + RecordHeaderSize, payload);
        return new CaptureFrame(tsNs, sessionId, direction, flags, payload);
    }

    private static bool TryParseHeader(
        ReadOnlySpan<byte> header,
        out ulong tsNs,
        out ushort sessionId,
        out Direction direction,
        out FrameFlags flags,
        out uint payloadLength)
    {
        tsNs = BinaryPrimitives.ReadUInt64LittleEndian(header[..8]);
        sessionId = BinaryPrimitives.ReadUInt16LittleEndian(header[8..10]);
        byte dir = header[10];
        byte flagByte = header[11];
        payloadLength = BinaryPrimitives.ReadUInt32LittleEndian(header[12..16]);

        direction = dir is >= 1 and <= 3 ? (Direction)dir : Direction.Unspecified;
        flags = (FrameFlags)flagByte;
        return dir is >= 1 and <= 3
            && (flagByte & 0xF8) == 0
            && payloadLength <= MaxPayloadLength;
    }

    private void ReadExactlyAt(long offset, Span<byte> buffer)
    {
        if (buffer.Length == 0)
        {
            return;
        }

        if (_streamPosition != offset)
        {
            _stream.Position = offset;
            _streamPosition = offset;
        }

        _stream.ReadExactly(buffer);
        _streamPosition += buffer.Length;
    }
}
