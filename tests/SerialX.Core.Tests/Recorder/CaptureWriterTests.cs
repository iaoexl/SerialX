using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using SerialX.Core.Recorder;
using Xunit;

namespace SerialX.Core.Tests.Recorder;

public sealed class CaptureWriterTests
{
    private const long EpochUtcNs = 1_700_000_000_000_000_000L;

    [Fact]
    public void FileLayout_HeaderSessionTableRecordIndexFooter_AreByteExact()
    {
        using var temp = new TempCaptureFile();
        byte[] payload = [0x01, 0x03, 0x00, 0x00, 0x00, 0x01];

        using (var writer = new CaptureWriter(Options(temp.Path)))
        {
            writer.Append(new Frame(1234, 1, Direction.Rx, FrameFlags.None, payload));
        }

        byte[] bytes = File.ReadAllBytes(temp.Path);

        Assert.Equal("SXCP", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(1, U16(bytes, 4));
        Assert.Equal(64, U16(bytes, 6));
        Assert.Equal(2, U16(bytes, 8));
        Assert.Equal(0, U16(bytes, 10));
        Assert.Equal(EpochUtcNs, BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(12, 8)));
        for (int i = 20; i < 64; i++)
        {
            Assert.Equal(0, bytes[i]);
        }

        int p = 64;
        Assert.Equal(1, U16(bytes, p)); p += 2;
        Assert.Equal(4, U16(bytes, p)); p += 2;
        Assert.Equal("COM3", Encoding.ASCII.GetString(bytes, p, 4)); p += 4;
        Assert.Equal(15, U16(bytes, p)); p += 2;
        Assert.Equal("COM3 115200 8N1", Encoding.ASCII.GetString(bytes, p, 15)); p += 15;
        Assert.Equal(2, U16(bytes, p)); p += 2;
        Assert.Equal(3, U16(bytes, p)); p += 2;
        Assert.Equal("NET", Encoding.ASCII.GetString(bytes, p, 3)); p += 3;
        Assert.Equal(20, U16(bytes, p)); p += 2;
        Assert.Equal("tcp://127.0.0.1:9000", Encoding.ASCII.GetString(bytes, p, 20)); p += 20;
        Assert.Equal(118, p);

        Assert.Equal(1234UL, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(p, 8)));
        Assert.Equal(1, U16(bytes, p + 8));
        Assert.Equal(1, bytes[p + 10]);
        Assert.Equal(0, bytes[p + 11]);
        Assert.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(p + 12, 4)));
        Assert.Equal(payload, bytes.AsSpan(p + 16, 6).ToArray());

        int indexOffset = p + 22;
        Assert.Equal("SXIX", Encoding.ASCII.GetString(bytes, indexOffset, 4));
        Assert.Equal(1, U16(bytes, indexOffset + 4));
        Assert.Equal(0, U16(bytes, indexOffset + 6));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(indexOffset + 8, 4)));
        Assert.Equal((ulong)p, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(indexOffset + 12, 8)));

        int footerOffset = indexOffset + 20;
        Assert.Equal((ulong)indexOffset, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(footerOffset, 8)));
        Assert.Equal(20u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(footerOffset + 8, 4)));
        Assert.Equal("SXEN", Encoding.ASCII.GetString(bytes, footerOffset + 12, 4));
        Assert.Equal(footerOffset + 16, bytes.Length);
    }

    [Fact]
    public void Append_100kFrames_WritesFooterAndFullIndex()
    {
        using var temp = new TempCaptureFile();
        byte[] payload = [0x5A, 0x01];
        const int count = 100_000;
        long dataStart;

        using (var writer = new CaptureWriter(Options(temp.Path)))
        {
            dataStart = writer.DataStart;
            for (int i = 0; i < count; i++)
            {
                var direction = i % 2 == 0 ? Direction.Rx : Direction.Tx;
                writer.Append(new Frame((ulong)i, (ushort)(i % 2 + 1), direction, FrameFlags.None, payload));
            }
        }

        using var stream = File.OpenRead(temp.Path);
        long length = stream.Length;
        byte[] footer = new byte[16];
        stream.Position = length - footer.Length;
        stream.ReadExactly(footer);

        Assert.Equal("SXEN", Encoding.ASCII.GetString(footer, 12, 4));
        long indexOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(footer.AsSpan(0, 8));
        uint indexLength = BinaryPrimitives.ReadUInt32LittleEndian(footer.AsSpan(8, 4));
        Assert.Equal(12u + 8u * count, indexLength);
        Assert.Equal(length - footer.Length - indexLength, indexOffset);

        byte[] indexHead = new byte[20];
        stream.Position = indexOffset;
        stream.ReadExactly(indexHead);
        Assert.Equal("SXIX", Encoding.ASCII.GetString(indexHead, 0, 4));
        Assert.Equal((uint)count, BinaryPrimitives.ReadUInt32LittleEndian(indexHead.AsSpan(8, 4)));
        Assert.Equal((ulong)dataStart, BinaryPrimitives.ReadUInt64LittleEndian(indexHead.AsSpan(12, 8)));

        byte[] lastEntry = new byte[8];
        stream.Position = indexOffset + indexLength - lastEntry.Length;
        stream.ReadExactly(lastEntry);
        Assert.Equal((ulong)(dataStart + (long)(count - 1) * 18), BinaryPrimitives.ReadUInt64LittleEndian(lastEntry));
    }

    [Fact]
    public void Abort_KeepsRecordsButDoesNotWriteIndexOrFooter()
    {
        using var temp = new TempCaptureFile();
        long dataStart;
        using (var writer = new CaptureWriter(Options(temp.Path)))
        {
            dataStart = writer.DataStart;
            writer.Append(new Frame(10, 1, Direction.Rx, FrameFlags.None, new byte[] { 0xAA, 0xBB }));
            writer.Append(new Frame(20, 1, Direction.Tx, FrameFlags.None, new byte[] { 0xCC }));
            writer.Abort();
        }

        byte[] bytes = File.ReadAllBytes(temp.Path);
        Assert.True(bytes.Length >= dataStart + 18 + 17);
        Assert.Equal("SXCP", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.NotEqual("SXEN", Encoding.ASCII.GetString(bytes, bytes.Length - 4, 4));
        Assert.Equal(10UL, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan((int)dataStart, 8)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)dataStart + 12, 4)));
        Assert.Equal(20UL, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan((int)dataStart + 18, 8)));
    }

    [Fact]
    public void IncrementalIndex_FlushesEveryNRecords()
    {
        using var temp = new TempCaptureFile();
        long dataStart;
        long indexOffset;
        int indexLength;

        using (var writer = new CaptureWriter(Options(temp.Path, flushEvery: 2)))
        {
            dataStart = writer.DataStart;
            writer.Append(new Frame(1, 1, Direction.Rx, FrameFlags.None, new byte[] { 0x01 }));
            writer.Append(new Frame(2, 1, Direction.Tx, FrameFlags.None, new byte[] { 0x02 }));
            indexOffset = writer.IndexOffset;
            indexLength = writer.IndexLength;
            Assert.Equal(dataStart + 34, indexOffset);
            Assert.Equal(12 + 2 * 8, indexLength);
        }

        byte[] bytes = File.ReadAllBytes(temp.Path);
        Assert.Equal("SXIX", Encoding.ASCII.GetString(bytes, (int)indexOffset, 4));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)indexOffset + 8, 4)));
    }

    [Fact]
    public void OutOfOrderTimestamp_SetsFlagOnWrittenRecord()
    {
        using var temp = new TempCaptureFile();
        long dataStart;
        using (var writer = new CaptureWriter(Options(temp.Path)))
        {
            dataStart = writer.DataStart;
            writer.Append(new Frame(100, 1, Direction.Rx, FrameFlags.None, ReadOnlyMemory<byte>.Empty));
            writer.Append(new Frame(50, 1, Direction.Rx, FrameFlags.None, ReadOnlyMemory<byte>.Empty));
        }

        byte[] bytes = File.ReadAllBytes(temp.Path);
        Assert.Equal(4, bytes[(int)dataStart + 16 + 11]);
        Assert.Equal(0, bytes[(int)dataStart + 11]);
    }

    [Fact]
    public void Ring_WrapsAtRecordBoundaryAndKeepsNewestFrames()
    {
        using var temp = new TempCaptureFile();
        long dataStart;
        int recordCount;
        (ulong Offset, int Size)[] live;

        using (var writer = new CaptureWriter(Options(temp.Path, ringMb: 1)))
        {
            dataStart = writer.DataStart;
            byte[] payload = new byte[1000];
            for (int i = 0; i < 1200; i++)
            {
                Array.Fill(payload, (byte)(i % 251 + 1));
                writer.Append(new Frame((ulong)i, 1, Direction.Rx, FrameFlags.None, payload));
            }

            recordCount = writer.RecordCount;
            live = writer.LiveRecords.ToArray();
        }

        const int recordSize = 1016;
        long capacity = 1024 * 1024;
        int expectedLive = (int)(capacity / recordSize);
        int dropped = 1200 - expectedLive;
        Assert.Equal(expectedLive, recordCount);
        Assert.Equal(expectedLive, live.Length);
        Assert.Equal((ulong)(dataStart + (long)dropped * recordSize), live[0].Offset);
        Assert.Equal((ulong)(dataStart + (long)(dropped - 1) * recordSize), live[^1].Offset);

        byte[] bytes = File.ReadAllBytes(temp.Path);
        Assert.Equal((ulong)dropped, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan((int)live[0].Offset, 8)));

        long indexOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(bytes.Length - 16, 8));
        uint indexLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(bytes.Length - 8, 4));
        Assert.Equal(dataStart + capacity, indexOffset);
        Assert.Equal(bytes.Length - 16 - indexLength, indexOffset);
        Assert.Equal((uint)expectedLive, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)indexOffset + 8, 4)));
    }

    [Fact]
    public void Throughput_ExceedsTenMegabytesPerSecond()
    {
        using var temp = new TempCaptureFile();
        byte[] payload = new byte[256];
        Array.Fill(payload, (byte)0x7E);
        const int count = 100_000;
        long bytesWritten = (long)count * (16 + payload.Length);

        var watch = Stopwatch.StartNew();
        using (var writer = new CaptureWriter(Options(temp.Path)))
        {
            for (int i = 0; i < count; i++)
            {
                writer.Append(new Frame((ulong)i, 1, Direction.Rx, FrameFlags.None, payload));
            }
        }

        watch.Stop();
        double mbPerSecond = bytesWritten / 1024d / 1024d / watch.Elapsed.TotalSeconds;
        Assert.True(mbPerSecond >= 10, $"实测吞吐 {mbPerSecond:F1} MB/s，低于 10 MB/s 门槛。");
    }

    [Fact]
    public void Golden_SampleCapture_IsReproducible()
    {
        bool regenerate = string.Equals(
            Environment.GetEnvironmentVariable("SERIALX_WRITE_GOLDEN"),
            "1",
            StringComparison.Ordinal);
        string? goldenPath = FindGoldenPath(required: regenerate);
        if (goldenPath is null)
        {
            return;
        }

        using var temp = new TempCaptureFile();
        WriteSample(temp.Path);
        if (regenerate)
        {
            File.Copy(temp.Path, goldenPath, overwrite: true);
        }

        Assert.Equal(File.ReadAllBytes(goldenPath), File.ReadAllBytes(temp.Path));
    }

    [Theory]
    [InlineData(Direction.Unspecified)]
    [InlineData((Direction)4)]
    public void Append_InvalidDirection_Throws(Direction direction)
    {
        using var temp = new TempCaptureFile();
        using var writer = new CaptureWriter(Options(temp.Path));
        Assert.Throws<ArgumentException>(() =>
            writer.Append(new Frame(1, 1, direction, FrameFlags.None, ReadOnlyMemory<byte>.Empty)));
    }

    [Fact]
    public void Append_ReservedFlagBit_Throws()
    {
        using var temp = new TempCaptureFile();
        using var writer = new CaptureWriter(Options(temp.Path));
        Assert.Throws<ArgumentException>(() =>
            writer.Append(new Frame(1, 1, Direction.Rx, (FrameFlags)8, ReadOnlyMemory<byte>.Empty)));
    }

    [Fact]
    public void Append_OverFourMegabytePayload_Throws()
    {
        using var temp = new TempCaptureFile();
        using var writer = new CaptureWriter(Options(temp.Path));
        byte[] huge = new byte[4 * 1024 * 1024 + 1];
        Assert.Throws<ArgumentException>(() =>
            writer.Append(new Frame(1, 1, Direction.Rx, FrameFlags.None, huge)));
    }

    [Fact]
    public void Constructor_RejectsDuplicateSessionIds()
    {
        using var temp = new TempCaptureFile();
        var options = new CaptureWriterOptions
        {
            Path = temp.Path,
            Sessions =
            [
                new CaptureSessionInfo(1, "A", "a"),
                new CaptureSessionInfo(1, "B", "b"),
            ],
        };

        Assert.Throws<ArgumentException>(() => new CaptureWriter(options));
    }

    private static void WriteSample(string path)
    {
        using var writer = new CaptureWriter(new CaptureWriterOptions
        {
            Path = path,
            EpochUtcNs = EpochUtcNs,
            IndexFlushEvery = 8,
            Sessions =
            [
                new CaptureSessionInfo(1, "COM3", "COM3 115200 8N1"),
                new CaptureSessionInfo(2, "NET", "tcp://127.0.0.1:9000"),
            ],
        });

        for (int i = 0; i < 20; i++)
        {
            Direction direction = i % 3 == 0 ? Direction.Tx : Direction.Rx;
            FrameFlags flags = i == 7
                ? FrameFlags.CrcError
                : i == 13
                    ? FrameFlags.Truncated
                    : FrameFlags.None;
            byte[] payload = i == 19 ? [] : new byte[] { (byte)i, 0x5A, (byte)(255 - i) };
            writer.Append(new Frame((ulong)(i * 1_000_000), (ushort)(i % 2 + 1), direction, flags, payload));
        }
    }

    private static string? FindGoldenPath(bool required)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SerialX.sln")))
            {
                string path = Path.Combine(dir.FullName, "tests", "golden", "sample.sxcap");
                return File.Exists(path) || required ? path : null;
            }

            dir = dir.Parent;
        }

        if (required)
        {
            throw new InvalidOperationException("未能从测试输出目录向上找到 SerialX.sln");
        }

        return null;
    }

    private static ushort U16(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2));

    private static CaptureWriterOptions Options(string path, int flushEvery = 4096, int? ringMb = null) => new()
    {
        Path = path,
        EpochUtcNs = EpochUtcNs,
        Sessions =
        [
            new CaptureSessionInfo(1, "COM3", "COM3 115200 8N1"),
            new CaptureSessionInfo(2, "NET", "tcp://127.0.0.1:9000"),
        ],
        IndexFlushEvery = flushEvery,
        RingMb = ringMb,
    };

    private sealed class TempCaptureFile : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"sxcap-{Guid.NewGuid():N}.sxcap");

        public void Dispose()
        {
            if (File.Exists(Path))
            {
                File.Delete(Path);
            }
        }
    }
}
