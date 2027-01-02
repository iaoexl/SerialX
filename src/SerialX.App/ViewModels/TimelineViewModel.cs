using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;
using SerialX.Core;
using SerialX.Core.Recorder;

namespace SerialX.App.ViewModels;

/// <summary>
/// 多会话统一时间轴。显示通道以 16 ms 为周期批量排空；积压时抽稀，
/// 只丢弃显示副本，采集计数不受影响。所有状态变更都在 UI 线程完成，
/// 数据源 <see cref="ChannelReader{T}"/> 不执行任何阻塞 I/O。
/// </summary>
public sealed partial class TimelineViewModel : ObservableObject, IDisposable
{
    private const int MaxRows = 200_000;
    private const int MaxBatch = 2_000;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(16);

    private readonly DispatcherTimer _timer;
    private readonly Queue<Frame> _pending = new();
    private readonly object _feedGate = new();
    private readonly StopwatchCounter _counter = new();
    private readonly List<Session> _sessions = new();
    private readonly Dictionary<ushort, SessionStatsSnapshot> _lastSnapshots = new();
    private ChannelReader<Frame>? _source;
    private SessionTimelineAggregator? _aggregator;
    private CaptureWriter? _writer;
    private long _lastAggregatorDropped;
    private ulong _lastTsNs;
    private bool _disposed;

    public TimelineViewModel()
    {
        _timer = new DispatcherTimer(RefreshInterval, DispatcherPriority.Normal, OnRefresh);
        _timer.Start();
    }

    /// <summary>显示行集合。使用可虚拟化的列表控件绑定，不在 UI 线程做 I/O。</summary>
    public RangeObservableCollection<FrameRowModel> Rows { get; } = new();

    [ObservableProperty]
    private FrameRowModel? _selectedRow;

    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private string _recordingPath = string.Empty;
    [ObservableProperty] private long _recordedFrames;

    /// <summary>新帧进入时间轴时发出，供规则引擎等前端能力接入。</summary>
    public event Action<Frame>? FramePublished;

    /// <summary>Transport→Framer→Session 捕获总数（四口径之一）。</summary>
    [ObservableProperty]
    private long _sessionCapturedCount;

    /// <summary>汇聚通道（Session→Timeline UI 数据路径）丢弃数（四口径之一）。</summary>
    [ObservableProperty]
    private long _aggregatorDroppedCount;

    /// <summary>Timeline 抽稀丢弃数（四口径之一）。</summary>
    [ObservableProperty]
    private long _timelineDroppedCount;

    /// <summary>当前显示帧数（四口径之一）。</summary>
    [ObservableProperty]
    private long _displayCount;

    /// <summary>UI 刷新 tick 频率。它不是实际渲染帧率，不得用于 ≥50 fps 验收。</summary>
    [ObservableProperty]
    private double _uiRefreshHz;

    [ObservableProperty]
    private string _lastExportMessage = string.Empty;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private SendEncoding _receiveEncoding = SendEncoding.Hex;

    public IReadOnlyList<SendEncoding> ReceiveEncodings { get; } = Enum.GetValues<SendEncoding>();

    /// <summary>兼容旧的 HEX/ASCII 二值显示开关；与接收编码联动。</summary>
    public bool IsAsciiDisplay
    {
        get => ReceiveEncoding != SendEncoding.Hex;
        set => ReceiveEncoding = value ? SendEncoding.Plaintext : SendEncoding.Hex;
    }

    [ObservableProperty]
    private bool _autoWrap = true;

    [ObservableProperty]
    private bool _isRedirecting;

    [ObservableProperty]
    private string _redirectPath = string.Empty;

    [ObservableProperty]
    private long _redirectedFrames;

    private Channel<Frame>? _redirectChannel;
    private Task? _redirectTask;
    private long _redirectedFramesValue;

    public double DropRatio => SessionCapturedCount == 0
        ? 0
        : (double)(AggregatorDroppedCount + TimelineDroppedCount) / SessionCapturedCount;

    public string StatusText =>
        $"采集 {SessionCapturedCount.ToString("N0", CultureInfo.InvariantCulture)}　" +
        $"汇聚丢弃 {AggregatorDroppedCount.ToString("N0", CultureInfo.InvariantCulture)}　" +
        $"抽稀 {TimelineDroppedCount.ToString("N0", CultureInfo.InvariantCulture)}　" +
        $"显示 {DisplayCount.ToString("N0", CultureInfo.InvariantCulture)}　" +
        $"丢弃率 {DropRatio.ToString("P1", CultureInfo.InvariantCulture)}　" +
        $"UI 刷新 {UiRefreshHz.ToString("F0", CultureInfo.InvariantCulture)} Hz";

    /// <summary>接入汇聚器：数据源取其 Reader，丢弃数取同一汇聚器计数，保证口径同源。</summary>
    public void AttachAggregator(SessionTimelineAggregator aggregator)
    {
        ArgumentNullException.ThrowIfNull(aggregator);
        lock (_feedGate)
        {
            _aggregator = aggregator;
            _source = aggregator.Reader;
            _lastAggregatorDropped = aggregator.DroppedCount;
        }
    }

    /// <summary>接入任意帧读取端（合成数据用）；不提供汇聚丢弃计数。</summary>
    public void AttachSource(ChannelReader<Frame> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_feedGate)
        {
            _aggregator = null;
            _source = source;
        }
    }

    /// <summary>注册 Session 以汇总采集快照；帧数据仍由汇聚器通道提供。</summary>
    public void AttachSession(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_feedGate)
        {
            if (_sessions.Contains(session))
            {
                return;
            }

            _sessions.Add(session);
            _lastSnapshots[session.Id] = session.GetStatsSnapshot();
        }
    }

    /// <summary>注销 Session：同时释放统计引用，避免已注销对象被长期持有。</summary>
    public void DetachSession(Session session)
    {
        lock (_feedGate)
        {
            _sessions.Remove(session);
            _lastSnapshots.Remove(session.Id);
        }
    }

    /// <summary>开始把收到的帧异步转写到文本文件；不阻塞 UI 线程。</summary>
    public void StartRedirect(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("转写路径不能为空。", nameof(path));

        StopRedirect();
        var channel = Channel.CreateUnbounded<Frame>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        _redirectChannel = channel;
        RedirectPath = path;
        RedirectedFrames = 0;
        Interlocked.Exchange(ref _redirectedFramesValue, 0);
        IsRedirecting = true;
        _redirectTask = Task.Run(async () =>
        {
            await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 8192, useAsync: true);
            await using var writer = new StreamWriter(stream, Encoding.UTF8);
            await writer.WriteLineAsync("index,time_ns,session,direction,length,payload_hex,payload_ascii");
            long index = 0;
            await foreach (Frame frame in channel.Reader.ReadAllAsync())
            {
                byte[] bytes = frame.Payload.ToArray();
                string hex = string.Join(' ', bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
                string ascii = string.Concat(bytes.Select(b => b is >= 0x20 and <= 0x7E ? ((char)b).ToString() : "."));
                await writer.WriteLineAsync($"{index++},{frame.TsNs},{frame.SessionId},{frame.Direction},{frame.Payload.Length},{hex},{ascii}");
                Interlocked.Increment(ref _redirectedFramesValue);
            }
            await writer.FlushAsync();
        });
    }

    /// <summary>停止转写并等待缓冲区落盘。</summary>
    public async Task StopRedirectAsync()
    {
        Channel<Frame>? channel = _redirectChannel;
        Task? task = _redirectTask;
        if (channel is null)
            return;

        channel.Writer.TryComplete();
        if (task is not null)
            await task.ConfigureAwait(true);
        _redirectChannel = null;
        _redirectTask = null;
        IsRedirecting = false;
        RedirectedFrames = Interlocked.Read(ref _redirectedFramesValue);
    }

    public void StopRedirect()
    {
        Channel<Frame>? channel = _redirectChannel;
        if (channel is not null)
        {
            channel.Writer.TryComplete();
            _redirectChannel = null;
            _redirectTask = null;
            IsRedirecting = false;
            RedirectedFrames = Interlocked.Read(ref _redirectedFramesValue);
        }
    }

    private void Redirect(Frame frame) => _redirectChannel?.Writer.TryWrite(frame);

    private FrameRowModel CreateRow(Frame frame, double deltaMs) => new(
        (int)Interlocked.Increment(ref _rowIndex),
        frame.TsNs != 0 ? frame.TsNs : ToNs(Stopwatch.GetTimestamp()),
        frame.SessionId,
        frame.Direction.ToString(),
        frame.Payload.Length,
        deltaMs,
        frame.Payload.ToArray(),
        ReceiveEncoding != SendEncoding.Hex,
        AutoWrap,
        DateTimeOffset.Now,
        ReceiveEncoding);

    /// <summary>开始录制时间轴帧到 .sxcap；重复调用会先停止当前录制。</summary>
    public void StartRecording(string path, int? ringMb = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("抓包路径不能为空。", nameof(path));

        StopRecording();
        lock (_feedGate)
        {
            _writer = new CaptureWriter(new CaptureWriterOptions
            {
                Path = path,
                EpochUtcNs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L,
                RingMb = ringMb,
            });
        }

        RecordingPath = path;
        RecordedFrames = 0;
        IsRecording = true;
    }

    /// <summary>停止录制并写入索引与文件尾。</summary>
    public void StopRecording()
    {
        CaptureWriter? writer;
        lock (_feedGate)
        {
            writer = _writer;
            _writer = null;
        }

        if (writer is null)
            return;

        writer.Dispose();
        IsRecording = false;
    }

    /// <summary>直接推入一帧，供确定性合成数据或无 Channel 的调用方使用。所有队列访问在同一锁内。</summary>
    public void PushFrame(Frame frame)
    {
        lock (_feedGate)
        {
            _pending.Enqueue(frame);
            _writer?.Append(frame);
        }

        Redirect(frame);
        if (IsRecording)
            RecordedFrames++;
        FramePublished?.Invoke(frame);
    }

    /// <summary>生成用于开发期性能测量的确定性合成帧。</summary>
    public void LoadSyntheticFrames(int count, TimeSpan step, int sessionCount = 8)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentOutOfRangeException.ThrowIfLessThan(sessionCount, 1);

        ulong stepNs = (ulong)(step.TotalMilliseconds * 1_000_000);
        ulong baseNs = _lastTsNs == 0 ? ToNs(Stopwatch.GetTimestamp()) : _lastTsNs;

        for (int i = 0; i < count; i++)
        {
            byte[] payload = [(byte)(i & 0xFF), (byte)((i >> 8) & 0xFF), 0xAA, 0x55];
            PushFrame(new Frame(
                baseNs + (ulong)i * stepNs,
                (ushort)(i % sessionCount),
                Direction.Rx,
                FrameFlags.None,
                payload));
        }
    }

    /// <summary>
    /// 可重复的持续注入：默认 10,000 帧/秒 × 60 秒，按 16 ms 节拍分批推入，
    /// 生成线程不阻塞 UI Dispatcher。用于 M2-UI-acceptance-procedure.md 的性能测量。
    /// </summary>
    public async Task<int> RunThroughputProbeAsync(
        int framesPerSecond = 10_000,
        TimeSpan? duration = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(framesPerSecond);
        TimeSpan total = duration ?? TimeSpan.FromSeconds(60);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(16));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _readProbeCts.Token);

        int injected = 0;
        var sw = Stopwatch.StartNew();
        ulong baseNs = ToNs(Stopwatch.GetTimestamp());
        long tick = 0;

        while (sw.Elapsed < total && !linked.IsCancellationRequested)
        {
            if (!await timer.WaitForNextTickAsync(linked.Token).ConfigureAwait(false))
                break;

            tick++;
            int batch = Math.Max(1, (int)((long)framesPerSecond * tick * 16 / 1000) - injected);
            ulong batchStart = baseNs + (ulong)(sw.Elapsed.TotalMilliseconds * 1_000_000);

            for (int i = 0; i < batch && !linked.IsCancellationRequested; i++)
            {
                PushFrame(new Frame(
                    batchStart + (ulong)i * 100_000UL,
                    (ushort)(i % 8),
                    Direction.Rx,
                    FrameFlags.None,
                    new byte[] { (byte)(i & 0xFF), 0xAA, 0x55 }));
                injected++;
            }
        }

        return injected;
    }

    private readonly CancellationTokenSource _readProbeCts = new();

    [RelayCommand]
    private async Task RunThroughputProbe()
    {
        int injected = await RunThroughputProbeAsync();
        InjectedByProbe = injected;
    }

    /// <summary>最近一次吞吐探针注入的帧数，供验收记录读取。</summary>
    [ObservableProperty]
    private long _injectedByProbe;

    /// <summary>把当前时间轴导出为 CSV 日志，列与内容均与显示窗口一致（所见即所得）。</summary>
    public string BuildCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("#,时间,会话,方向,间隔,字节,内容");
        foreach (FrameRowModel row in Rows)
        {
            sb.Append(row.Index).Append(',')
              .Append(CsvField(row.TimeText)).Append(',')
              .Append(row.SessionId).Append(',')
              .Append(row.Direction).Append(',')
              .Append(CsvField(row.DeltaText)).Append(',')
              .Append(row.Length).Append(',')
              .Append(CsvField(row.Preview))
              .AppendLine();
        }

        return sb.ToString();
    }

    private static string CsvField(string value)
    {
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0)
            return value;
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>把当前数据帧导出为逐行 HEX。</summary>
    public string BuildHexDump()
    {
        var sb = new StringBuilder();
        foreach (FrameRowModel row in Rows)
            sb.AppendLine(row.PayloadHex);

        return sb.ToString();
    }

    /// <summary>复制选中帧时只输出负载 HEX，便于粘贴到其它调试工具。</summary>
    public static string BuildCopyText(FrameRowModel? row) => row?.PayloadHex ?? string.Empty;

    [RelayCommand]
    private void Clear()
    {
        Rows.Clear();
        DisplayCount = 0;
        TimelineDroppedCount = 0;
        SessionCapturedCount = 0;
        AggregatorDroppedCount = 0;
        _lastTsNs = 0;
        lock (_feedGate)
        {
            _pending.Clear();
            _lastSnapshots.Clear();
            _lastAggregatorDropped = _aggregator?.DroppedCount ?? 0;
            foreach (Session session in _sessions)
            {
                _lastSnapshots[session.Id] = session.GetStatsSnapshot();
            }
        }
    }

    private void OnRefresh(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        int pendingCount;
        int take;
        int stride;
        var selected = new List<Frame>(MaxBatch);

        lock (_feedGate)
        {
            ChannelReader<Frame>? source = _source;
            while (source is not null && source.TryRead(out Frame frame))
            {
                _pending.Enqueue(frame);
                Redirect(frame);
            }

            UpdateSessionStatsNoNotify();

            if (IsPaused)
                return;

            pendingCount = _pending.Count;
            if (pendingCount == 0)
                return;

            take = Math.Min(pendingCount, MaxBatch);
            stride = Math.Max(1, (pendingCount + take - 1) / take);
            for (int i = 0; i < pendingCount && selected.Count < take; i += stride)
            {
                selected.Add(_pending.Dequeue());
            }

            while (_pending.Count > 0)
            {
                _pending.Dequeue();
            }
        }

        var batch = new List<FrameRowModel>(selected.Count);
        foreach (Frame frame in selected)
        {
            ulong ts = frame.TsNs != 0 ? frame.TsNs : ToNs(Stopwatch.GetTimestamp());
            double delta = _lastTsNs == 0 || ts < _lastTsNs ? 0 : (ts - _lastTsNs) / 1_000_000.0;
            _lastTsNs = ts;
            batch.Add(CreateRow(frame, delta));
        }

        Rows.AddRange(batch);
        if (Rows.Count > MaxRows)
            Rows.TrimStart(Rows.Count - MaxRows);

        TimelineDroppedCount += pendingCount - batch.Count;
        DisplayCount += batch.Count;

        _counter.Tick(batch.Count);
        UiRefreshHz = _counter.RateHz;
        OnPropertyChanged(nameof(DropRatio));
        OnPropertyChanged(nameof(StatusText));
    }

    private void UpdateSessionStatsNoNotify()
    {
        long captured = 0;
        foreach (Session session in _sessions)
        {
            SessionStatsSnapshot snapshot = session.GetStatsSnapshot();
            if (_lastSnapshots.TryGetValue(session.Id, out SessionStatsSnapshot? previous) && previous is not null)
            {
                captured += Math.Max(0, snapshot.CapturedCount - previous.CapturedCount);
            }

            _lastSnapshots[session.Id] = snapshot;
        }

        if (captured > 0)
            SessionCapturedCount += captured;

        if (_aggregator is not null)
        {
            long totalDropped = _aggregator.DroppedCount;
            long delta = Math.Max(0, totalDropped - _lastAggregatorDropped);
            _lastAggregatorDropped = totalDropped;
            if (delta > 0)
                AggregatorDroppedCount += delta;
        }
    }

    private long _rowIndex;

    private static ulong ToNs(long ticks)
    {
        long frequency = Stopwatch.Frequency;
        return (ulong)(ticks / frequency) * 1_000_000_000UL +
               (ulong)(ticks % frequency) * 1_000_000_000UL / (ulong)frequency;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        StopRecording();
        _timer.Stop();
        _readProbeCts.Cancel();
        _readProbeCts.Dispose();
    }

    private sealed class StopwatchCounter
    {
        private long _ticks;
        private long _windowStart = Environment.TickCount64;

        public double RateHz { get; private set; }

        public void Tick(int frames)
        {
            _ticks++;
            long now = Environment.TickCount64;
            long elapsed = now - _windowStart;
            if (elapsed < 1_000)
                return;

            RateHz = _ticks * 1_000.0 / elapsed;
            _ticks = 0;
            _windowStart = now;
        }
    }
}

/// <summary>支持批量增删且只触发一次 Reset 通知的集合，避免 10 万行逐条刷新。</summary>
public sealed class RangeObservableCollection<T> : ObservableCollection<T>
{
    public void AddRange(IEnumerable<T> items)
    {
        var list = (List<T>)Items;
        int start = list.Count;
        list.AddRange(items);
        if (list.Count == start)
            return;
        // 使用 Add 而非 Reset，虚拟化面板才能按新增项累加 Extent 并正确贴底。
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(
            NotifyCollectionChangedAction.Add, list.GetRange(start, list.Count - start), start));
    }

    public void TrimStart(int count)
    {
        if (count <= 0)
            return;

        var list = (List<T>)Items;
        int actual = Math.Min(count, list.Count);
        if (actual <= 0)
            return;

        var removed = list.GetRange(0, actual);
        list.RemoveRange(0, actual);
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(
            NotifyCollectionChangedAction.Remove, removed, 0));
    }
}
