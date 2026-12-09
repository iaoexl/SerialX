using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;

namespace SerialX.App.ViewModels;

/// <summary>抽稀后的单通道序列，X 为相对时间（ms），Y 为帧长。</summary>
public sealed record DecimatedSeries(double[] Xs, double[] Ys);

/// <summary>按会话区分的波形通道。</summary>
public sealed record WaveformChannel(ushort SessionId, DecimatedSeries Series);

/// <summary>
/// 多通道波形数据源：按会话缓存采样点，绘制前做 min/max 抽稀，
/// 并记录采样点数、绘制点数与刷新耗时。
/// </summary>
public sealed partial class WaveformViewModel : ObservableObject
{
    private const int MaxSamples = 1_000_000;
    private const int DefaultMaxRenderPoints = 2000;

    /// <summary>ScottPlot 默认字体不含 CJK 字形，图内文字用 ASCII，中文说明留在 XAML 标题。</summary>
    public const string PlotTitle = "Waveform (X: relative ms, Y: frame length)";

    public static string BuildLegendText(ushort sessionId) => $"CH {sessionId}";

    private readonly Dictionary<ushort, List<double>> _xs = new();
    private readonly Dictionary<ushort, List<double>> _ys = new();
    private long _sampleCount;
    private ulong? _baseTs;
    private int _lastRowIndex = -1;

    [ObservableProperty] private IReadOnlyList<WaveformChannel> _renderChannels = Array.Empty<WaveformChannel>();
    [ObservableProperty] private long _sampleCountDisplay;
    [ObservableProperty] private int _renderedPointCount;
    [ObservableProperty] private string _lastRefreshMs = "—";

    /// <summary>追加帧行；同一会话的样本按到达顺序累积，超过上限时丢弃最旧样本。</summary>
    public void Append(IEnumerable<FrameRowModel> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var watch = Stopwatch.StartNew();

        foreach (FrameRowModel row in rows)
        {
            _baseTs ??= row.TsNs;
            double x = (row.TsNs - _baseTs.Value) / 1_000_000.0;
            AppendSample(row.SessionId, x, row.Length);
        }

        Refresh(watch);
    }

    /// <summary>
    /// 只追加时间轴里尚未采样的新行。视图每次 Reset 都会传回整张表，
    /// 用行的自增序号过滤，避免历史行被重复喂入导致曲线与采样数失真。
    /// </summary>
    public void AppendNewRows(IEnumerable<FrameRowModel> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var fresh = rows.Where(row => row.Index > _lastRowIndex).ToArray();
        if (fresh.Length == 0)
            return;

        _lastRowIndex = fresh[^1].Index;
        Append(fresh);
    }

    /// <summary>直接追加一个采样点，便于测试与无视图环境使用。</summary>
    public void AppendSample(ushort sessionId, double x, double y)
    {
        if (!_xs.TryGetValue(sessionId, out List<double>? xs))
        {
            xs = [];
            _xs[sessionId] = xs;
            _ys[sessionId] = [];
        }

        List<double> ys = _ys[sessionId];
        xs.Add(x);
        ys.Add(y);
        _sampleCount++;

        if (_sampleCount > MaxSamples)
        {
            foreach (ushort key in _xs.Keys)
            {
                if (_xs[key].Count > 0)
                {
                    _xs[key].RemoveAt(0);
                    _ys[key].RemoveAt(0);
                }
            }

            _sampleCount = 0;
            foreach (ushort key in _xs.Keys)
                _sampleCount += _xs[key].Count;
        }
    }

    [RelayCommand]
    private void Clear()
    {
        _xs.Clear();
        _ys.Clear();
        _sampleCount = 0;
        _baseTs = null;
        RenderChannels = Array.Empty<WaveformChannel>();
        SampleCountDisplay = 0;
        RenderedPointCount = 0;
        LastRefreshMs = "—";
    }

    /// <summary>把每个会话的样本按 min/max 桶抽稀，桶数取目标点数的一半。</summary>
    public static DecimatedSeries Decimate(
        IReadOnlyList<double> xs,
        IReadOnlyList<double> ys,
        int maxPoints = DefaultMaxRenderPoints)
    {
        ArgumentNullException.ThrowIfNull(xs);
        ArgumentNullException.ThrowIfNull(ys);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPoints);
        if (xs.Count != ys.Count)
            throw new ArgumentException("X 与 Y 样本数必须一致。", nameof(ys));
        if (xs.Count == 0)
            return new DecimatedSeries([], []);

        if (xs.Count <= maxPoints)
            return new DecimatedSeries([.. xs], [.. ys]);

        int buckets = Math.Max(1, maxPoints / 2);
        int bucketSize = (xs.Count + buckets - 1) / buckets;
        var resultX = new List<double>(maxPoints);
        var resultY = new List<double>(maxPoints);

        for (int start = 0; start < xs.Count; start += bucketSize)
        {
            int end = Math.Min(start + bucketSize, xs.Count);
            int minIndex = start;
            int maxIndex = start;
            for (int i = start + 1; i < end; i++)
            {
                if (ys[i] < ys[minIndex]) minIndex = i;
                if (ys[i] > ys[maxIndex]) maxIndex = i;
            }

            int first = Math.Min(minIndex, maxIndex);
            int second = Math.Max(minIndex, maxIndex);
            resultX.Add(xs[first]);
            resultY.Add(ys[first]);
            if (second != first)
            {
                resultX.Add(xs[second]);
                resultY.Add(ys[second]);
            }
        }

        return new DecimatedSeries([.. resultX], [.. resultY]);
    }

    private void Refresh(Stopwatch watch)
    {
        ushort[] keys = [.. _xs.Keys];
        var channels = new List<WaveformChannel>(keys.Length);
        int totalPoints = 0;
        foreach (ushort key in keys)
        {
            DecimatedSeries series = Decimate(_xs[key], _ys[key]);
            totalPoints += series.Ys.Length;
            channels.Add(new WaveformChannel(key, series));
        }

        RenderChannels = channels;
        SampleCountDisplay = _sampleCount;
        RenderedPointCount = totalPoints;
        watch.Stop();
        LastRefreshMs = watch.Elapsed.TotalMilliseconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " ms";
    }
}
