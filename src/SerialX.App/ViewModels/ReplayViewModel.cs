using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.Core;
using SerialX.Core.Recorder;

namespace SerialX.App.ViewModels;

/// <summary>
/// 抓包回放页签：用 Core 的 <see cref="CaptureReader"/> 流式读取，
/// 按记录间时间戳差以指定倍速推入 Timeline；不触碰采集/汇聚计数。
/// </summary>
public sealed partial class ReplayViewModel : ObservableObject, IDisposable
{
    private CaptureReader? _reader;
    private CancellationTokenSource? _playbackCts;
    private Action<Frame>? _frameSink;
    private bool _internalPositionUpdate;
    private bool _disposed;

    [ObservableProperty] private string _filePath = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _sessionSummary = "未加载";
    [ObservableProperty] private long _frameCount;
    [ObservableProperty] private string _timeRange = "—";
    [ObservableProperty] private double _speed = 1;
    [ObservableProperty] private long _position;
    [ObservableProperty] private long _seekIndex;
    [ObservableProperty] private bool _isLoaded;
    [ObservableProperty] private bool _isPlaying;

    public static IReadOnlyList<double> Speeds => [0.5, 1, 2, 4, 8];

    /// <summary>把回放帧送入 Timeline；用lambda适配 <c>in Frame</c> 参数。</summary>
    public void AttachTimeline(TimelineViewModel timeline)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        AttachSink(frame => timeline.PushFrame(frame));
    }

    /// <summary>替换帧出口，便于测试与无视图环境使用。</summary>
    public void AttachSink(Action<Frame> sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        _frameSink = sink;
    }

    /// <summary>把当前抓包导出为 CSV / PCAPNG / HEX 文本。</summary>
    public void Export(string path, string format)
    {
        if (!IsLoaded || _reader is null)
        {
            StatusMessage = "请先加载抓包文件。";
            return;
        }
        if (string.IsNullOrWhiteSpace(path))
        {
            StatusMessage = "请选择导出路径。";
            return;
        }

        try
        {
            using FileStream stream = File.Create(path);
            switch (format)
            {
                case "csv":
                    CaptureExporter.ExportCsv(_reader, stream);
                    break;
                case "pcapng":
                    CaptureExporter.ExportPcapNg(_reader, stream);
                    break;
                case "hex":
                    CaptureExporter.ExportRawHex(_reader, stream);
                    break;
                default:
                    throw new ArgumentException($"未知导出格式：{format}", nameof(format));
            }

            StatusMessage = $"已导出 {format.ToUpperInvariant()}：{path}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"导出失败：{ex.Message}";
        }
    }

    /// <summary>加载抓包文件；只解析头部与索引，不整文件读入内存。</summary>
    public void Load(string path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(path))
        {
            StatusMessage = "请先选择抓包文件。";
            return;
        }

        DisposeReader();
        try
        {
            var reader = new CaptureReader(path);
            _reader = reader;
            FilePath = path;
            FrameCount = reader.FrameCount;
            SessionSummary = BuildSessionSummary(reader);
            TimeRange = BuildTimeRange(reader);
            IsLoaded = true;
            _internalPositionUpdate = true;
            Position = 0;
            _internalPositionUpdate = false;
            SeekIndex = 0;
            StatusMessage = reader.WasTruncated
                ? $"已加载 {FrameCount:N0} 帧（文件未正常关闭，已降级重建索引）"
                : $"已加载 {FrameCount:N0} 帧";
        }
        catch (Exception ex)
        {
            StatusMessage = $"加载失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private void LoadFile() => Load(FilePath);

    [RelayCommand(CanExecute = nameof(CanPlay))]
    private async Task Play()
    {
        if (_reader is null || _frameSink is null)
        {
            StatusMessage = "请先加载抓包文件并接入时间轴。";
            return;
        }

        CancelPlayback();
        var cts = new CancellationTokenSource();
        _playbackCts = cts;
        _internalPositionUpdate = true;
        IsPlaying = true;
        _internalPositionUpdate = false;
        NotifyPlaybackCommands();

        try
        {
            await RunPlaybackAsync(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        finally
        {
            IsPlaying = false;
            if (ReferenceEquals(_playbackCts, cts))
            {
                cts.Dispose();
                _playbackCts = null;
            }

            NotifyPlaybackCommands();
        }
    }

    private bool CanPlay() => IsLoaded && !IsPlaying && FrameCount > 0;

    [RelayCommand(CanExecute = nameof(CanPause))]
    private void Pause()
    {
        CancelPlayback();
        IsPlaying = false;
        StatusMessage = "已暂停";
        NotifyPlaybackCommands();
    }

    private bool CanPause() => IsPlaying;

    [RelayCommand]
    private void Stop()
    {
        CancelPlayback();
        IsPlaying = false;
        if (_reader is not null)
        {
            _internalPositionUpdate = true;
            Position = 0;
            _internalPositionUpdate = false;
        }

        StatusMessage = "已停止，回到首帧";
        NotifyPlaybackCommands();
    }

    [RelayCommand]
    private void Seek(long index)
    {
        if (_reader is null)
        {
            StatusMessage = "请先加载抓包文件。";
            return;
        }

        CancelPlayback();
        Position = Math.Clamp(index, 0, Math.Max(0, FrameCount - 1));
        SeekIndex = Position;
        StatusMessage = $"已定位到第 {Position + 1} 帧";
    }

    private async Task RunPlaybackAsync(CancellationToken cancellationToken)
    {
        CaptureReader reader = _reader!;
        long index = Position;
        ulong previousTs = index > 0 ? reader.ReadAt(index - 1).TsNs : 0;

        while (index < FrameCount && !cancellationToken.IsCancellationRequested)
        {
            CaptureFrame frame = reader.ReadAt(index);
            if (previousTs != 0 && frame.TsNs > previousTs)
            {
                double delayMs = (frame.TsNs - previousTs) / Math.Max(0.25, Speed) / 1_000_000.0;
                if (delayMs > 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(1000, delayMs)), cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            previousTs = frame.TsNs;
            _frameSink!(new Frame(frame.TsNs, frame.SessionId, frame.Direction, frame.Flags, frame.Payload));
            index++;

            _internalPositionUpdate = true;
            Position = index;
            _internalPositionUpdate = false;
            SeekIndex = Position;
            await Task.Yield();
        }

        if (index >= FrameCount)
        {
            StatusMessage = "回放结束";
        }
    }

    partial void OnPositionChanged(long value)
    {
        if (_internalPositionUpdate || _reader is null || FrameCount == 0)
        {
            return;
        }

        CancelPlayback();
        _internalPositionUpdate = true;
        Position = Math.Clamp(value, 0, FrameCount - 1);
        _internalPositionUpdate = false;
        StatusMessage = $"已定位到第 {Position + 1} 帧";
    }

    private void CancelPlayback()
    {
        if (_playbackCts is null)
        {
            return;
        }

        _playbackCts.Cancel();
        _playbackCts.Dispose();
        _playbackCts = null;
    }

    private void NotifyPlaybackCommands()
    {
        PlayCommand.NotifyCanExecuteChanged();
        PauseCommand.NotifyCanExecuteChanged();
    }

    private void DisposeReader()
    {
        CancelPlayback();
        _reader?.Dispose();
        _reader = null;
        IsLoaded = false;
        FrameCount = 0;
        TimeRange = "—";
        SessionSummary = "未加载";
    }

    private static string BuildSessionSummary(CaptureReader reader)
    {
        var parts = new string[reader.Sessions.Count];
        for (int i = 0; i < parts.Length; i++)
        {
            parts[i] = reader.Sessions[i].Name;
        }

        return parts.Length == 0 ? "无会话表" : string.Join(" / ", parts);
    }

    private static string BuildTimeRange(CaptureReader reader)
    {
        if (reader.FrameCount == 0)
        {
            return "无帧";
        }

        ulong first = reader.ReadAt(0).TsNs;
        ulong last = reader.ReadAt(reader.FrameCount - 1).TsNs;
        return $"{FormatTime(reader.EpochUtcNs, first)} → {FormatTime(reader.EpochUtcNs, last)}";
    }

    private static string FormatTime(long epochUtcNs, ulong tsNs)
    {
        long ticks = DateTime.UnixEpoch.Ticks + unchecked(epochUtcNs + (long)tsNs) / 100;
        if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
        {
            return "—";
        }

        return new DateTimeOffset(ticks, TimeSpan.Zero)
            .ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DisposeReader();
    }
}
