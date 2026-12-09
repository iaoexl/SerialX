using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using SerialX.Core.Recorder;
using Xunit;

namespace SerialX.Core.Tests.Recorder;

public sealed class CaptureReaderTests
{
    private const long EpochUtcNs = 1_700_000_000_000_000_000L;
    private const string GoldenPath = "tests/golden/sample.sxcap";

    [Fact]
    public void ReadGolden_AllFramesAndSessionsMatch()
    {
        using var reader = new CaptureReader(FindRepoFile(GoldenPath));
        Assert.False(reader.WasTruncated);
        Assert.Equal(1, reader.FormatVersion);
        Assert.Equal(EpochUtcNs, reader.EpochUtcNs);
        Assert.Equal(2, reader.Sessions.Count);
        Assert.Equal("COM3", reader.Sessions[0].Name);
        Assert.Equal("COM3 115200 8N1", reader.Sessions[0].Description);
        Assert.Equal(20, reader.FrameCount);

        CaptureFrame[] frames = reader.ReadAll().ToArray();
        Assert.Equal(20, frames.Length);
        for (int i = 0; i < frames.Length; i++)
        {
            Assert.Equal((ulong)(i * 1_000_000), frames[i].TsNs);
            Assert.Equal((ushort)(i % 2 + 1), frames[i].SessionId);
            Assert.Equal(i == 7 ? FrameFlags.CrcError : i == 13 ? FrameFlags.Truncated : FrameFlags.None, frames[i].Flags);
            Assert.Equal(i % 3 == 0 ? Direction.Tx : Direction.Rx, frames[i].Direction);
            Assert.Equal(i == 19 ? 0 : 3, frames[i].Payload.Length);
        }
    }

    [Fact]
    public void RandomAccess_MatchesSequentialResult()
    {
        using var temp = new TempCaptureFile();
        using (var writer = new CaptureWriter(Options(temp.Path)))
        {
            byte[] payload = [0x11, 0x22];
            for (int i = 0; i < 10_000; i++)
            {
                writer.Append(new Frame((ulong)i, 1, Direction.Rx, FrameFlags.None, payload));
            }
        }

        using var reader = new CaptureReader(temp.Path);
        CaptureFrame[] sequential = reader.ReadAll().ToArray();
        Assert.Equal(10_000, sequential.Length);

        foreach (int index in new List<int> { 0, 1, 17, 4095, 4096, 9999 })
        {
            AssertFrameEqual(sequential[index], reader.ReadAt(index));
        }
    }

    [Fact]
    public void TruncatedFile_IsReadableAndMarked()
    {
        using var temp = new TempCaptureFile();
        byte[] golden = File.ReadAllBytes(FindRepoFile(GoldenPath));
        File.WriteAllBytes(temp.Path, golden[..^10]);

        using var reader = new CaptureReader(temp.Path);
        Assert.True(reader.WasTruncated);
        Assert.Equal(0, reader.IndexOffset);
        Assert.Equal(20, reader.FrameCount);
        Assert.Equal(20, reader.ReadAll().Count());
    }

    [Fact]
    public void CorruptFooter_FallsBackToSequentialScan()
    {
        using var temp = new TempCaptureFile();
        byte[] golden = File.ReadAllBytes(FindRepoFile(GoldenPath));
        golden[^1] = (byte)'X';
        File.WriteAllBytes(temp.Path, golden);

        using var reader = new CaptureReader(temp.Path);
        Assert.True(reader.WasTruncated);
        Assert.Equal(20, reader.FrameCount);
    }

    [Fact]
    public void CorruptRecord_StopsScanBeforeInvalidFrame()
    {
        using var temp = new TempCaptureFile();
        long dataStart;
        using (var writer = new CaptureWriter(Options(temp.Path)))
        {
            dataStart = writer.DataStart;
            writer.Append(new Frame(1, 1, Direction.Rx, FrameFlags.None, new byte[] { 0x01 }));
            writer.Append(new Frame(2, 1, Direction.Rx, FrameFlags.None, new byte[] { 0x02 }));
            writer.Abort();
        }

        byte[] bytes = File.ReadAllBytes(temp.Path);
        bytes[(int)dataStart + 17 + 10] = 0;
        File.WriteAllBytes(temp.Path, bytes);

        using var reader = new CaptureReader(temp.Path);
        Assert.True(reader.WasTruncated);
        Assert.Equal(1, reader.FrameCount);
        CaptureFrame only = Assert.Single(reader.ReadAll());
        Assert.Equal(1UL, only.TsNs);
    }

    [Fact]
    public void Open_500kFrames_UnderOneAndHalfSeconds()
    {
        using var temp = new TempCaptureFile();
        using (var writer = new CaptureWriter(Options(temp.Path)))
        {
            byte[] payload = [0x7F];
            for (int i = 0; i < 500_000; i++)
            {
                writer.Append(new Frame((ulong)i, 1, Direction.Rx, FrameFlags.None, payload));
            }
        }

        var watch = Stopwatch.StartNew();
        using var reader = new CaptureReader(temp.Path);
        watch.Stop();

        Assert.Equal(500_000, reader.FrameCount);
        Assert.True(watch.Elapsed.TotalSeconds < 1.5,
            $"打开耗时 {watch.Elapsed.TotalSeconds:F3}s，超过 1.5s 门槛。");
    }

    [Fact]
    public void ReadAt_OutOfRange_Throws()
    {
        using var reader = new CaptureReader(FindRepoFile(GoldenPath));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.ReadAt(20));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.ReadAt(-1));
    }

    [Fact]
    public void UnsupportedFormatVersion_IsRejected()
    {
        using var temp = new TempCaptureFile();
        byte[] golden = File.ReadAllBytes(FindRepoFile(GoldenPath));
        BinaryPrimitives.WriteUInt16LittleEndian(golden.AsSpan(4, 2), 2);
        File.WriteAllBytes(temp.Path, golden);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => new CaptureReader(temp.Path));
        Assert.Contains("版本", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CsvExport_HeaderAndRowsFollowSpec()
    {
        using var reader = new CaptureReader(FindRepoFile(GoldenPath));
        using var output = new MemoryStream();
        CaptureExporter.ExportCsv(reader, output);

        string[] lines = Encoding.UTF8.GetString(output.ToArray())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("ts_utc,session,direction,flags,len,hex,ascii", lines[0]);
        Assert.Equal("2023-11-14T22:13:20.000000Z,COM3,TX,NONE,3,005AFF,.Z.", lines[1]);
        Assert.Equal("2023-11-14T22:13:20.007000Z,NET,RX,CRC_ERROR,3,075AF8,.Z.", lines[8]);
        Assert.Equal(21, lines.Length);
    }

    [Fact]
    public void RawHexExport_WritesPayloadOnly()
    {
        using var reader = new CaptureReader(FindRepoFile(GoldenPath));
        using var output = new MemoryStream();
        CaptureExporter.ExportRawHex(reader, output);

        string[] lines = Encoding.UTF8.GetString(output.ToArray()).Split('\n');
        Assert.Equal(21, lines.Length);
        Assert.Equal("00 5A FF", lines[0]);
        Assert.Equal(string.Empty, lines[19]);
    }

    [Fact]
    public void PcapNgExport_WritesValidBlockChain()
    {
        using var reader = new CaptureReader(FindRepoFile(GoldenPath));
        using var output = new MemoryStream();
        CaptureExporter.ExportPcapNg(reader, output);
        byte[] bytes = output.ToArray();

        Assert.Equal(0x0A0D0D0Au, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0, 4)));
        Assert.Equal(28u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4)));
        Assert.Equal(0x1A2B3C4Du, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8, 4)));
        Assert.Equal(147u, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28 + 8, 2)));

        int position = 0;
        int shbCount = 0;
        int idbCount = 0;
        int epbCount = 0;
        while (position + 12 <= bytes.Length)
        {
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position, 4));
            uint blockLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position + 4, 4));
            Assert.True(blockLength >= 12 && blockLength % 4 == 0 && position + blockLength <= bytes.Length);
            Assert.Equal(blockLength,
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position + (int)blockLength - 4, 4)));

            switch (type)
            {
                case 0x0A0D0D0A:
                    shbCount++;
                    break;
                case 1:
                    idbCount++;
                    break;
                case 6:
                    epbCount++;
                    break;
            }

            position += (int)blockLength;
        }

        Assert.Equal(bytes.Length, position);
        Assert.Equal(1, shbCount);
        Assert.Equal(2, idbCount);
        Assert.Equal(20, epbCount);

        string? capinfos = FindTool("capinfos");
        if (capinfos is null)
        {
            Console.WriteLine("capinfos 未安装，跳过 PCAPNG 外部校验。");
            return;
        }

        using var temp = new TempCaptureFile();
        File.WriteAllBytes(temp.Path, bytes);
        using var process = Process.Start(new ProcessStartInfo(capinfos, temp.Path)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        });
        Assert.NotNull(process);
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private static void AssertFrameEqual(CaptureFrame expected, CaptureFrame actual)
    {
        Assert.Equal(expected.TsNs, actual.TsNs);
        Assert.Equal(expected.SessionId, actual.SessionId);
        Assert.Equal(expected.Direction, actual.Direction);
        Assert.Equal(expected.Flags, actual.Flags);
        Assert.Equal(expected.Payload, actual.Payload);
    }

    private static string FindRepoFile(string relativePath)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SerialX.sln")))
            {
                string path = Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(path), $"仓库文件缺失：{relativePath}");
                return path;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("未能从测试输出目录向上找到 SerialX.sln");
    }

    private static string? FindTool(string name)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        string fileName = name + (OperatingSystem.IsWindows() ? ".exe" : string.Empty);
        foreach (string dir in path.Split(Path.PathSeparator))
        {
            string candidate = Path.Combine(dir, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static CaptureWriterOptions Options(string path) => new()
    {
        Path = path,
        EpochUtcNs = EpochUtcNs,
        Sessions =
        [
            new CaptureSessionInfo(1, "COM3", "COM3 115200 8N1"),
            new CaptureSessionInfo(2, "NET", "tcp://127.0.0.1:9000"),
        ],
    };

    private sealed class TempCaptureFile : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"sxcap-read-{Guid.NewGuid():N}.sxcap");

        public void Dispose()
        {
            if (File.Exists(Path))
            {
                File.Delete(Path);
            }
        }
    }
}
