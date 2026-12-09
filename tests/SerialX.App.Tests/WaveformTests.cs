using SerialX.App.Models;
using SerialX.App.ViewModels;
using Xunit;

namespace SerialX.App.Tests;

public sealed class WaveformTests
{
    [Fact]
    public void Decimate_100kPoints_LimitsPointsAndKeepsExtremes()
    {
        double[] xs = new double[100_000];
        double[] ys = new double[100_000];
        for (int i = 0; i < xs.Length; i++)
        {
            xs[i] = i;
            ys[i] = Math.Sin(i / 100.0);
        }

        ys[50_000] = 1000;

        DecimatedSeries result = WaveformViewModel.Decimate(xs, ys, 2000);

        Assert.True(result.Ys.Length <= 2000);
        Assert.Contains(1000, result.Ys);
        Assert.Equal(result.Xs.Length, result.Ys.Length);
    }

    [Fact]
    public void Decimate_SmallInput_CopiesAllPoints()
    {
        double[] xs = [0, 1, 2];
        double[] ys = [10, 20, 30];

        DecimatedSeries result = WaveformViewModel.Decimate(xs, ys, 2000);

        Assert.Equal(xs, result.Xs);
        Assert.Equal(ys, result.Ys);
    }

    [Fact]
    public void Decimate_MismatchedLengths_Throws()
    {
        Assert.Throws<ArgumentException>(() => WaveformViewModel.Decimate([1, 2], [1], 2000));
    }

    [Fact]
    public void Append_MultipleSessions_CreatesChannels()
    {
        var vm = new WaveformViewModel();
        vm.Append(new[]
        {
            Row(0, 1, 8),
            Row(1_000_000, 2, 16),
            Row(2_000_000, 1, 12),
        });

        Assert.Equal(2, vm.RenderChannels.Count);
        Assert.Equal(3, vm.SampleCountDisplay);
        Assert.Equal(3, vm.RenderedPointCount);
        Assert.Equal((ushort)1, vm.RenderChannels[0].SessionId);
        Assert.Equal((ushort)2, vm.RenderChannels[1].SessionId);
    }

    [Fact]
    public void Append_RepeatedCalls_KeepMonotonicX()
    {
        var vm = new WaveformViewModel();
        vm.Append(new[] { Row(0, 1, 10), Row(1_000_000, 1, 20) });
        double firstLastX = vm.RenderChannels[0].Series.Xs[^1];

        vm.Append(new[] { Row(2_000_000, 1, 30) });

        double nextLastX = vm.RenderChannels[0].Series.Xs[^1];
        Assert.True(nextLastX > firstLastX);
        Assert.Equal(3, vm.SampleCountDisplay);
    }

    [Fact]
    public void Clear_ResetsCountersAndChannels()
    {
        var vm = new WaveformViewModel();
        vm.Append(new[] { Row(0, 1, 10) });

        vm.ClearCommand.Execute(null);

        Assert.Empty(vm.RenderChannels);
        Assert.Equal(0, vm.SampleCountDisplay);
        Assert.Equal(0, vm.RenderedPointCount);
        Assert.Equal("—", vm.LastRefreshMs);
    }

    [Fact]
    public void AppendNewRows_FullTableReplay_KeepsEachSampleOnce()
    {
        var vm = new WaveformViewModel();
        FrameRowModel[] first = [Row(1, 1, 10, index: 1), Row(2, 1, 12, index: 2)];
        FrameRowModel[] second = [.. first, Row(3, 1, 14, index: 3)];

        vm.AppendNewRows(first);
        vm.AppendNewRows(second);
        vm.AppendNewRows(second);

        Assert.Equal(3, vm.SampleCountDisplay);
        Assert.Equal(3, vm.RenderChannels[0].Series.Xs.Length);
    }

    [Fact]
    public void PlotLabels_UseAscii_ToAvoidMissingGlyphs()
    {
        Assert.Contains("Waveform", WaveformViewModel.PlotTitle);
        Assert.Equal("CH 7", WaveformViewModel.BuildLegendText(7));
    }

    [Fact]
    public void Toolbox_ExposesWaveformViewModel()
    {
        var vm = new ToolboxViewModel();
        Assert.NotNull(vm.Waveform);
    }

    private static FrameRowModel Row(ulong tsNs, ushort sessionId, int length, int index = 0) =>
        new(index, tsNs, sessionId, "RX", length, 0, []);
}
