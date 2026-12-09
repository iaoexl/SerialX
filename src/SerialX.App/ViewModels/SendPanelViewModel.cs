using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;
using SerialX.Core.Transport;

namespace SerialX.App.ViewModels;

/// <summary>底部发送区：HEX/ASCII 输入、目标会话、附加位、单次与循环发送、文件数据源。</summary>
public sealed partial class SendPanelViewModel : ObservableObject, IDisposable
{
    private readonly SessionManager _manager;
    private CancellationTokenSource? _loopCts;
    private CancellationTokenSource? _fileCts;
    private byte[]? _filePayload;

    [ObservableProperty]
    private bool _isHex = true;

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private ushort? _targetId;

    [ObservableProperty]
    private int _loopPeriodMs = 1000;

    [ObservableProperty]
    private bool _isLooping;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _clearAfterSend;

    [ObservableProperty]
    private bool _appendEnabled;

    [ObservableProperty]
    private string _appendHex = "0D";

    [ObservableProperty]
    private string _fileSourcePath = string.Empty;

    [ObservableProperty]
    private bool _isSendingFile;

    [ObservableProperty]
    private long _fileSentBytes;

    [ObservableProperty]
    private long _fileTotalBytes;

    public bool IsFileLoaded => _filePayload is not null;

    public SendPanelViewModel(SessionManager manager)
    {
        _manager = manager;
        _manager.SessionsChanged += (_, _) => RefreshTargets();
        _manager.ActiveSessionChanged += (_, id) => TargetId = id;
        RefreshTargets();
    }

    public IReadOnlyList<SessionOption> Targets
    {
        get
        {
            IReadOnlyList<SessionHandle> sessions = _manager.Sessions;
            var options = new SessionOption[sessions.Count];
            for (int i = 0; i < sessions.Count; i++)
                options[i] = new SessionOption(sessions[i].Id, sessions[i].Name);
            return options;
        }
    }

    public SessionOption? SelectedTarget
    {
        get => Targets.FirstOrDefault(o => o.Id == TargetId);
        set
        {
            TargetId = value?.Id;
            OnPropertyChanged();
        }
    }

    partial void OnTargetIdChanged(ushort? value) => OnPropertyChanged(nameof(SelectedTarget));

    private void RefreshTargets()
    {
        OnPropertyChanged(nameof(Targets));
        OnPropertyChanged(nameof(SelectedTarget));
        if (TargetId is null || !Targets.Any(o => o.Id == TargetId.Value))
        {
            IReadOnlyList<SessionOption> targets = Targets;
            ushort? active = _manager.ActiveSessionId is { } value && targets.Any(o => o.Id == value)
                ? value
                : targets.Count > 0 ? targets[0].Id : null;
            TargetId = active;
        }
    }

    public void SetTarget(ushort? id) => TargetId = id;

    /// <summary>解析输入；HEX 模式支持空格/0x 前缀，非 HEX 模式按 UTF-8 编码。</summary>
    public byte[]? ParsePayload()
    {
        byte[] payload;
        if (!IsHex)
        {
            payload = Encoding.UTF8.GetBytes(Input);
        }
        else
        {
            string cleaned = Input.Replace(" ", string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);
            if (cleaned.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned[2..];
            if (cleaned.Length == 0 || cleaned.Length % 2 != 0)
            {
                StatusMessage = "HEX 输入必须是偶数长度的十六进制字符串。";
                return null;
            }

            try
            {
                payload = new byte[cleaned.Length / 2];
                for (int i = 0; i < payload.Length; i++)
                    payload[i] = byte.Parse(cleaned.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                StatusMessage = "HEX 输入包含非法字符。";
                return null;
            }
        }

        if (!AppendEnabled)
            return payload;

        byte[]? suffix = ParseAppendBytes();
        if (suffix is null)
            return null;

        var combined = new byte[payload.Length + suffix.Length];
        payload.CopyTo(combined, 0);
        suffix.CopyTo(combined, payload.Length);
        return combined;
    }

    private byte[]? ParseAppendBytes()
    {
        string cleaned = AppendHex.Replace(" ", string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);
        if (cleaned.Length % 2 != 0)
        {
            StatusMessage = "附加位 HEX 必须是偶数长度。";
            return null;
        }

        try
        {
            var bytes = new byte[cleaned.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = byte.Parse(cleaned.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return bytes;
        }
        catch (FormatException)
        {
            StatusMessage = "附加位 HEX 包含非法字符。";
            return null;
        }
    }

    [RelayCommand]
    private async Task SendOnce(CancellationToken cancellationToken)
    {
        if (TargetId is not { } id)
        {
            StatusMessage = "请先选择目标会话。";
            return;
        }

        byte[]? payload = ParsePayload();
        if (payload is null)
            return;

        try
        {
            int written = await _manager.SendAsync(id, payload, cancellationToken);
            StatusMessage = $"已发送 {written} 字节到会话 {id}";
            if (ClearAfterSend)
                Input = string.Empty;
        }
        catch (Exception ex)
        {
            StatusMessage = $"发送失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private void ToggleLoop()
    {
        if (IsLooping)
        {
            StopLoop();
            return;
        }

        if (TargetId is null)
        {
            StatusMessage = "请先选择目标会话。";
            return;
        }

        byte[]? payload = ParsePayload();
        if (payload is null)
            return;

        _loopCts = new CancellationTokenSource();
        IsLooping = true;
        _ = LoopAsync(payload, _loopCts.Token);
    }

    private async Task LoopAsync(byte[] payload, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(10, LoopPeriodMs)));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                if (TargetId is not { } id)
                    continue;

                try
                {
                    await _manager.SendAsync(id, payload, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    StatusMessage = $"循环发送失败：{ex.Message}";
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 用户主动取消。
        }
        finally
        {
            IsLooping = false;
        }
    }

    private void StopLoop()
    {
        _loopCts?.Cancel();
        _loopCts?.Dispose();
        _loopCts = null;
        IsLooping = false;
        StatusMessage = "循环发送已停止";
    }

    /// <summary>载入文件数据到内存，编辑框改为只读。</summary>
    public async Task LoadFileAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        _filePayload = bytes;
        FileSourcePath = path;
        FileTotalBytes = bytes.Length;
        FileSentBytes = 0;
        Input = string.Join(' ', bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
        OnPropertyChanged(nameof(IsFileLoaded));
        StatusMessage = $"已载入文件 {bytes.Length} 字节";
    }

    /// <summary>清除文件数据源与输入框，不再发送旧内容。</summary>
    [RelayCommand]
    private void ClearInput()
    {
        StopFileSend();
        _filePayload = null;
        FileSourcePath = string.Empty;
        FileTotalBytes = 0;
        FileSentBytes = 0;
        Input = string.Empty;
        OnPropertyChanged(nameof(IsFileLoaded));
        StatusMessage = "输入已清除";
    }

    private void StopFileSend()
    {
        _fileCts?.Cancel();
        _fileCts?.Dispose();
        _fileCts = null;
        IsSendingFile = false;
    }

    /// <summary>按块发送已载入文件；使用 FileStream 分块读取，不一次性读入全部内存。</summary>
    public async Task SendFileAsync(int blockSize = 4096, CancellationToken cancellationToken = default)
    {
        if (TargetId is not { } id || string.IsNullOrWhiteSpace(FileSourcePath))
        {
            StatusMessage = "请先载入文件并选择目标会话。";
            return;
        }

        StopFileSend();
        _fileCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        IsSendingFile = true;
        FileSentBytes = 0;

        try
        {
            await using var stream = new FileStream(FileSourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, useAsync: true);
            var buffer = new byte[Math.Max(1, blockSize)];
            int read;
            while ((read = await stream.ReadAsync(buffer, _fileCts.Token)) > 0)
            {
                await _manager.SendAsync(id, buffer.AsMemory(0, read), _fileCts.Token);
                FileSentBytes += read;
            }
            StatusMessage = $"文件发送完成，共 {FileSentBytes} 字节";
        }
        catch (OperationCanceledException) when (_fileCts.IsCancellationRequested)
        {
            StatusMessage = "文件发送已中止";
        }
        catch (Exception ex)
        {
            StatusMessage = $"文件发送失败：{ex.Message}";
        }
        finally
        {
            StopFileSend();
        }
    }

    [RelayCommand]
    private void StopFileSendCommand() => StopFileSend();

    public void Dispose()
    {
        StopLoop();
        StopFileSend();
    }
}
