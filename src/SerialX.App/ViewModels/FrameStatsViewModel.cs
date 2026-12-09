using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;

namespace SerialX.App.ViewModels;

/// <summary>一个直方图桶：区间下界与落在该区间的帧数。</summary>
public sealed record HistogramBucket(double LowerBound, int Count);

/// <summary>
/// 帧统计页签：从 Timeline 已汇聚的 FrameRowModel 增量计算帧长与帧间隔分布。
/// 统计算法是纯函数，便于 App.Tests 直接对拍；UI 只在切页/刷新时重绘。
/// </summary>
public sealed partial class FrameStatsViewModel : ObservableObject
{
    private const int BucketCount = 16;
    private const int MaxSamples = 20_000;
    private readonly List<FrameRowModel> _samples = new();

    [ObservableProperty] private ushort? _sessionFilter;
    [ObservableProperty] private double _maximumDeltaMs = 20;
    [ObservableProperty] private long _totalFrames;
    [ObservableProperty] private double _averageLength;
    [ObservableProperty] private double _averageDeltaMs;
    [ObservableProperty] private string _statusMessage = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<HistogramBucket> _lengthBuckets = Array.Empty<HistogramBucket>();

    [ObservableProperty]
    private IReadOnlyList<HistogramBucket> _deltaBuckets = Array.Empty<HistogramBucket>();

    public IReadOnlyList<ushort> AvailableSessions { get; private set; } = Array.Empty<ushort>();

    /// <summary>追加一批帧；超出上限时保留最近的样本，避免无界内存。</summary>
    public void Append(IEnumerable<FrameRowModel> rows)
    {
        foreach (FrameRowModel row in rows)
        {
            if (_samples.Count >= MaxSamples)
            {
                _samples.RemoveAt(0);
            }

            _samples.Add(row);
        }

        Recompute();
    }

    /// <summary>用全部数据重建统计（切换会话过滤或重置时调用）。</summary>
    public void Recompute()
    {
        var filtered = SessionFilter is { } id
            ? _samples.Where(s => s.SessionId == id).ToArray()
            : _samples.ToArray();

        AvailableSessions = _samples.Select(s => s.SessionId).Distinct().OrderBy(v => v).ToArray();
        OnPropertyChanged(nameof(AvailableSessions));

        TotalFrames = filtered.Length;
        AverageLength = filtered.Length == 0 ? 0 : filtered.Average(s => s.Length);
        AverageDeltaMs = filtered.Length == 0 ? 0 : filtered.Average(s => s.DeltaMs);

        LengthBuckets = BuildHistogram(
            filtered.Select(s => (double)s.Length),
            MaximumLength(filtered),
            BucketCount);

        DeltaBuckets = BuildHistogram(
            filtered.Select(s => s.DeltaMs),
            MaximumDeltaMs,
            BucketCount);

        StatusMessage = filtered.Length == 0 ? "暂无数据" : string.Empty;
    }

    [RelayCommand]
    private void Clear()
    {
        _samples.Clear();
        Recompute();
    }

    partial void OnSessionFilterChanged(ushort? value) => Recompute();

    partial void OnMaximumDeltaMsChanged(double value) => Recompute();

    /// <summary>纯函数：把非负样本分到 count 个等宽桶中。</summary>
    public static IReadOnlyList<HistogramBucket> BuildHistogram(IEnumerable<double> values, double maximum, int count)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        double max = maximum > 0 ? maximum : 1;
        var buckets = new HistogramBucket[count];
        for (int i = 0; i < count; i++)
        {
            buckets[i] = new HistogramBucket(max * i / count, 0);
        }

        foreach (double value in values)
        {
            if (double.IsNaN(value) || value < 0)
            {
                continue;
            }

            int index = value >= max ? count - 1 : (int)(value / max * count);
            buckets[index] = buckets[index] with { Count = buckets[index].Count + 1 };
        }

        return buckets;
    }

    private static double MaximumLength(FrameRowModel[] rows) =>
        rows.Length == 0 ? 1 : Math.Max(1, rows.Max(s => s.Length));
}
