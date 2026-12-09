using SerialX.App.Models;
using SerialX.App.ViewModels;
using SerialX.Core;
using Xunit;

namespace SerialX.App.Tests;

public sealed class FrameStatsTests
{
    private static FrameRowModel Row(int index, ushort session, int length, double delta) => new(
        index, (ulong)(index + 1) * 1_000_000UL, session, "Rx", length, delta, new byte[length]);

    [Fact]
    public void BuildHistogram_EmptyCollection_ReturnsEmptyBuckets()
    {
        IReadOnlyList<HistogramBucket> buckets = FrameStatsViewModel.BuildHistogram(
            Array.Empty<double>(), 100, 8);

        Assert.Equal(8, buckets.Count);
        Assert.All(buckets, b => Assert.Equal(0, b.Count));
    }

    [Fact]
    public void BuildHistogram_SingleFrame_LandsInCorrectBucket()
    {
        IReadOnlyList<HistogramBucket> buckets = FrameStatsViewModel.BuildHistogram(
            new List<double> { 0.0, 25.0, 99.0 }, 100, 4);

        Assert.Equal(1, buckets[0].Count);
        Assert.Equal(1, buckets[1].Count);
        Assert.Equal(0, buckets[2].Count);
        Assert.Equal(1, buckets[3].Count);
    }

    [Fact]
    public void BuildHistogram_OutOfRangeAndNegative_AreClampedOrIgnored()
    {
        IReadOnlyList<HistogramBucket> buckets = FrameStatsViewModel.BuildHistogram(
            new List<double> { -1.0, 500.0, double.NaN }, 100, 4);

        Assert.Equal(1, buckets.Sum(b => b.Count));
        Assert.Equal(1, buckets[3].Count);
    }

    [Fact]
    public void AppendAndFilter_ComputeAveragesAndSessionBuckets()
    {
        var vm = new FrameStatsViewModel();
        vm.Append(new[]
        {
            Row(1, 1, 10, 1.0),
            Row(2, 1, 20, 3.0),
            Row(3, 2, 30, 5.0),
        });

        Assert.Equal(3, vm.TotalFrames);
        Assert.Equal(20, vm.AverageLength);
        Assert.Equal(3, vm.AverageDeltaMs);
        Assert.Equal(new ushort[] { 1, 2 }, vm.AvailableSessions);

        vm.SessionFilter = 1;
        Assert.Equal(2, vm.TotalFrames);
        Assert.Equal(15, vm.AverageLength);
        Assert.Equal(2, vm.AverageDeltaMs);
    }

    [Fact]
    public void Clear_RemovesAllSamples()
    {
        var vm = new FrameStatsViewModel();
        vm.Append(new[] { Row(1, 1, 10, 1.0) });
        vm.ClearCommand.Execute(null);

        Assert.Equal(0, vm.TotalFrames);
        Assert.Equal("暂无数据", vm.StatusMessage);
        Assert.All(vm.LengthBuckets, bucket => Assert.Equal(0, bucket.Count));
        Assert.All(vm.DeltaBuckets, bucket => Assert.Equal(0, bucket.Count));
    }
}
