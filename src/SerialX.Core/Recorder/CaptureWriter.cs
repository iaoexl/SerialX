using System.Buffers.Binary;
using System.Text;

namespace SerialX.Core.Recorder;

/// <summary>
/// 按 <c>contracts/capture-spec.md</c> 写入 <c>.sxcap</c> 抓包文件。
/// 写入路径同步、无 LINQ 分配；索引默认每 4096 条增量刷写，关闭时重写完整索引并补文件尾。
/// </summary>
public sealed class CaptureWriter : IDisposable, IAsyncDisposable
{
    private const int FileHeaderSize = 64;
    private const int RecordHeaderSize = 16;
    private const int IndexHeaderSize = 12;
    private const int FooterSize = 16;
    private const int MaxPayloadLength = 4 * 1024 * 1024;

    private readonly FileStream _stream;
    private readonly CaptureWriterOptions _options;
    private readonly long _dataStart;
    private readonly long _dataCapacity;
    private readonly long _indexStart;
    private readonly Queue<(ulong Offset, int Size)> _live = new();
    private long _writeOffset;
    private long _streamPosition;
    private long _ringWritePosition;
    private long _liveBytes;
    private long _appendedCount;
    private ulong _lastTsNs;
    private bool _hasFrame;
    private bool _closed;
    private bool _aborted;
    private long _indexOffset;
    private int _indexLength;

    /// <summary>以覆盖方式创建新抓包文件，并立即写入文件头与会话表。</summary>
    public CaptureWriter(CaptureWriterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = options;

        long sessionTableLength = 0;
        for (int i = 0; i < options.Sessions.Count; i++)
        {
            CaptureSessionInfo session = options.Sessions[i];
            sessionTableLength += 6L
                + Encoding.UTF8.GetByteCount(session.Name)
                + Encoding.UTF8.GetByteCount(session.Description);
        }

        _dataStart = FileHeaderSize + sessionTableLength;
        _dataCapacity = options.RingMb is int mb ? (long)mb * 1024 * 1024 : 0;
        _indexStart = _dataCapacity == 0 ? 0 : _dataStart + _dataCapacity;

        _stream = new FileStream(
            options.Path,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            options.BufferSize,
            FileOptions.None);

        WriteFileHeader();
        WriteSessionTable();
        _writeOffset = _dataStart;
        _streamPosition = _dataStart;
    }

    /// <summary>记录区起始偏移（文件头 + 会话表之后）。</summary>
    public long DataStart => _dataStart;

    /// <summary>已写入的索引块起始偏移；未刷写时为 0。</summary>
    public long IndexOffset => _indexOffset;

    /// <summary>最近一次索引块字节数。</summary>
    public int IndexLength => _indexLength;

    /// <summary>索引内记录数；环形模式只保留尚未被覆写的部分。</summary>
    public int RecordCount => _live.Count;

    /// <summary>是否已关闭（含强制中止）。</summary>
    public bool IsClosed => _closed;

    internal IEnumerable<(ulong Offset, int Size)> LiveRecords => _live;

    /// <summary>追加一帧。时间倒退时自动置 <see cref="FrameFlags.OutOfOrder"/>。</summary>
    public void Append(in Frame frame)
    {
        ThrowIfClosed();

        byte direction = (byte)frame.Direction;
        if (direction is < (byte)Direction.Rx or > (byte)Direction.Event)
        {
            throw new ArgumentException("帧方向必须为 RX / TX / EVENT。", nameof(frame));
        }

        byte flags = (byte)frame.Flags;
        if ((flags & 0xF8) != 0)
        {
            throw new ArgumentException("帧标志包含保留位。", nameof(frame));
        }

        if (frame.Payload.Length > MaxPayloadLength)
        {
            throw new ArgumentException("单帧负载不得超过 4 MiB。", nameof(frame));
        }

        if (_hasFrame && frame.TsNs < _lastTsNs)
        {
            flags |= (byte)FrameFlags.OutOfOrder;
        }

        _lastTsNs = frame.TsNs;
        _hasFrame = true;

        Span<byte> header = stackalloc byte[RecordHeaderSize];
        BinaryPrimitives.WriteUInt64LittleEndian(header[..8], frame.TsNs);
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..10], frame.SessionId);
        header[10] = direction;
        header[11] = flags;
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..16], (uint)frame.Payload.Length);

        int recordSize = RecordHeaderSize + frame.Payload.Length;
        long physicalOffset = ReserveRecordSpace(recordSize);
        _live.Enqueue(((ulong)physicalOffset, recordSize));
        _appendedCount++;

        _stream.Write(header);
        _stream.Write(frame.Payload.Span);
        _streamPosition = physicalOffset + recordSize;

        if (_appendedCount % _options.IndexFlushEvery == 0)
        {
            FlushIndexBlock(flushToDisk: true);
        }
    }

    /// <summary>把已缓冲的记录刷到磁盘，不改变索引。</summary>
    public void Flush()
    {
        ThrowIfAborted();
        _stream.Flush(flushToDisk: true);
    }

    /// <summary>把已缓冲的记录刷到磁盘，不改变索引。</summary>
    public ValueTask FlushAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfAborted();
        return new ValueTask(_stream.FlushAsync(cancellationToken));
    }

    /// <summary>强制中止：保留已写入的记录，但不写索引与文件尾，供降级读取测试使用。</summary>
    public void Abort()
    {
        if (_closed)
        {
            return;
        }

        _aborted = true;
        _closed = true;
        _stream.Flush(flushToDisk: true);
        _stream.Dispose();
    }

    /// <summary>正常关闭：重写完整索引、写入文件尾 <c>SXEN</c>。</summary>
    public void Dispose()
    {
        if (_closed)
        {
            return;
        }

        if (_aborted)
        {
            return;
        }

        _closed = true;
        FlushIndexBlock(flushToDisk: false);

        Span<byte> footer = stackalloc byte[FooterSize];
        BinaryPrimitives.WriteUInt64LittleEndian(footer[..8], (ulong)_indexOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(footer[8..12], (uint)_indexLength);
        "SXEN"u8.CopyTo(footer[12..16]);

        SeekIfNeeded(_indexOffset + _indexLength);
        _stream.Write(footer);
        _streamPosition += FooterSize;
        _stream.Flush(flushToDisk: true);
        _stream.Dispose();
    }

    /// <summary>异步关闭，落盘语义与 <see cref="Dispose"/> 相同。</summary>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private void ThrowIfClosed()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
    }

    private void ThrowIfAborted()
    {
        if (_aborted)
        {
            throw new ObjectDisposedException(nameof(CaptureWriter), "抓包写入已强制中止。");
        }
    }

    private void WriteFileHeader()
    {
        Span<byte> header = stackalloc byte[FileHeaderSize];
        header.Clear();
        "SXCP"u8.CopyTo(header[..4]);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..6], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..8], FileHeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..10], (ushort)_options.Sessions.Count);
        BinaryPrimitives.WriteUInt64LittleEndian(header[12..20], unchecked((ulong)_options.EpochUtcNs));
        _stream.Write(header);
    }

    private void WriteSessionTable()
    {
        Span<byte> text = stackalloc byte[255];
        Span<byte> lengths = stackalloc byte[4];

        for (int i = 0; i < _options.Sessions.Count; i++)
        {
            CaptureSessionInfo session = _options.Sessions[i];
            BinaryPrimitives.WriteUInt16LittleEndian(lengths[..2], session.Id);
            _stream.Write(lengths[..2]);

            int nameLength = Encoding.UTF8.GetBytes(session.Name, text);
            BinaryPrimitives.WriteUInt16LittleEndian(lengths[2..4], (ushort)nameLength);
            _stream.Write(lengths[2..4]);
            _stream.Write(text[..nameLength]);

            int descLength = Encoding.UTF8.GetBytes(session.Description, text);
            BinaryPrimitives.WriteUInt16LittleEndian(lengths[2..4], (ushort)descLength);
            _stream.Write(lengths[2..4]);
            _stream.Write(text[..descLength]);
        }
    }

    private void SeekIfNeeded(long target)
    {
        if (_streamPosition == target)
        {
            return;
        }

        _stream.Position = target;
        _streamPosition = target;
    }

    private long ReserveRecordSpace(int recordSize)
    {
        if (_dataCapacity == 0)
        {
            long offset = _writeOffset;
            _writeOffset += recordSize;
            SeekIfNeeded(offset);
            return offset;
        }

        if (recordSize > _dataCapacity)
        {
            throw new InvalidOperationException("单帧记录超过环形记录区容量，无法写入。");
        }

        while (_liveBytes + recordSize > _dataCapacity && _live.Count > 0)
        {
            (_, int size) = _live.Dequeue();
            _liveBytes -= size;
        }

        if (_ringWritePosition + recordSize > _dataCapacity)
        {
            _ringWritePosition = 0;
        }

        long physical = _dataStart + _ringWritePosition;
        _ringWritePosition += recordSize;
        _liveBytes += recordSize;
        SeekIfNeeded(physical);
        return physical;
    }

    private void FlushIndexBlock(bool flushToDisk)
    {
        long indexOffset = _dataCapacity == 0 ? _writeOffset : _indexStart;
        SeekIfNeeded(indexOffset);

        Span<byte> header = stackalloc byte[IndexHeaderSize];
        "SXIX"u8.CopyTo(header[..4]);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..6], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..8], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..12], (uint)_live.Count);
        _stream.Write(header);

        Span<byte> entry = stackalloc byte[sizeof(ulong)];
        foreach ((ulong offset, _) in _live)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(entry, offset);
            _stream.Write(entry);
        }

        _indexOffset = indexOffset;
        _indexLength = IndexHeaderSize + checked(_live.Count * sizeof(ulong));
        _streamPosition = indexOffset + _indexLength;

        if (_dataCapacity == 0)
        {
            SeekIfNeeded(_writeOffset);
        }

        if (flushToDisk)
        {
            _stream.Flush(flushToDisk: true);
        }
    }
}
