using System.Diagnostics;
using SerialX.App.ViewModels;
using SerialX.Core;
using SerialX.Core.Recorder;
using Xunit;

namespace SerialX.App.Tests;

public sealed class ReplayTests
{
    private const string GoldenPath = "tests/golden/sample.sxcap";

    [Fact]
    public void Load_Golden_ReportsSessionsFramesAndTimeRange()
    {
        using var vm = new ReplayViewModel();
        vm.Load(FindRepoFile(GoldenPath));

        Assert.True(vm.IsLoaded);
        Assert.Equal(20, vm.FrameCount);
        Assert.Contains("COM3", vm.SessionSummary, StringComparison.Ordinal);
        Assert.Contains("NET", vm.SessionSummary, StringComparison.Ordinal);
        Assert.Contains("2023-11-14", vm.TimeRange, StringComparison.Ordinal);
        Assert.Contains("20 帧", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_Csv_UsesCoreExporter()
    {
        string output = Path.Combine(Path.GetTempPath(), $"serialx-export-{Guid.NewGuid():N}.csv");
        using var vm = new ReplayViewModel();
        vm.Load(FindRepoFile(GoldenPath));
        try
        {
            vm.Export(output, "csv");

            Assert.Contains("ts_utc,session,direction", File.ReadAllText(output), StringComparison.Ordinal);
            Assert.Contains("导出 CSV", vm.StatusMessage, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(output);
        }
    }

    [Fact]
    public void Load_MissingFile_ReportsErrorWithoutLoading()
    {
        using var vm = new ReplayViewModel();
        vm.Load(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.sxcap"));

        Assert.False(vm.IsLoaded);
        Assert.Equal(0, vm.FrameCount);
        Assert.Contains("加载失败", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_TruncatedFile_StillReadsAndMarksDegraded()
    {
        using var temp = new TempCaptureFile();
        byte[] golden = File.ReadAllBytes(FindRepoFile(GoldenPath));
        File.WriteAllBytes(temp.Path, golden[..^10]);

        using var vm = new ReplayViewModel();
        vm.Load(temp.Path);

        Assert.True(vm.IsLoaded);
        Assert.Equal(20, vm.FrameCount);
        Assert.Contains("降级", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Play_PushesAllFramesWithoutTouchingCaptureCounters()
    {
        using var timeline = new TimelineViewModel();
        using var vm = new ReplayViewModel();
        vm.AttachTimeline(timeline);
        vm.Load(FindRepoFile(GoldenPath));

        var frames = new List<Frame>();
        vm.AttachSink(frame => frames.Add(frame));
        vm.Speed = 8;

        await vm.PlayCommand.ExecuteAsync(null);

        Assert.Equal(20, frames.Count);
        for (int i = 0; i < frames.Count; i++)
        {
            Assert.Equal((ulong)(i * 1_000_000), frames[i].TsNs);
        }

        Assert.Equal(20, vm.Position);
        Assert.False(vm.IsPlaying);
        Assert.Equal(0, timeline.SessionCapturedCount);
        Assert.Equal(0, timeline.AggregatorDroppedCount);
    }

    [Fact]
    public void Seek_ClampsIndexAndStopReturnsToFirstFrame()
    {
        using var vm = new ReplayViewModel();
        vm.Load(FindRepoFile(GoldenPath));

        vm.SeekCommand.Execute(10);
        Assert.Equal(10, vm.Position);
        Assert.Equal(10, vm.SeekIndex);

        vm.SeekCommand.Execute(-5);
        Assert.Equal(0, vm.Position);

        vm.SeekCommand.Execute(999);
        Assert.Equal(19, vm.Position);

        vm.StopCommand.Execute(null);
        Assert.Equal(0, vm.Position);
        Assert.True(vm.PlayCommand.CanExecute(null));
        Assert.False(vm.PauseCommand.CanExecute(null));
    }

    [Fact]
    public void Load_500kFrames_UnderOneAndHalfSeconds()
    {
        using var temp = new TempCaptureFile();
        using (var writer = new CaptureWriter(new CaptureWriterOptions
        {
            Path = temp.Path,
            EpochUtcNs = 1_700_000_000_000_000_000L,
            Sessions = [new CaptureSessionInfo(1, "COM3", "115200")],
        }))
        {
            byte[] payload = [0x7F];
            for (int i = 0; i < 500_000; i++)
            {
                writer.Append(new Frame((ulong)i, 1, Direction.Rx, FrameFlags.None, payload));
            }
        }

        using var vm = new ReplayViewModel();
        var watch = Stopwatch.StartNew();
        vm.Load(temp.Path);
        watch.Stop();

        Assert.True(vm.IsLoaded);
        Assert.Equal(500_000, vm.FrameCount);
        Assert.True(watch.Elapsed.TotalSeconds < 1.5,
            $"回放页签打开耗时 {watch.Elapsed.TotalSeconds:F3}s，超过 1.5s 门槛。");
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

    private sealed class TempCaptureFile : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"sxcap-replay-{Guid.NewGuid():N}.sxcap");

        public void Dispose()
        {
            if (File.Exists(Path))
            {
                File.Delete(Path);
            }
        }
    }
}
