using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;
using SerialX.Core;

namespace SerialX.App.ViewModels;

/// <summary>
/// 数据透传：在两个已打开会话之间双向转发收到的帧负载。
/// 转发在 Session 的 OnFrame 回调（后台读循环线程）中发起写，不在 UI 线程阻塞。
/// </summary>
public sealed partial class DataForwardViewModel : ObservableObject, IDisposable
{
    private readonly SessionManager _manager;
    private IDisposable? _forwardSubscription;
    private IDisposable? _reverseSubscription;
    private CancellationTokenSource? _cts;

    [ObservableProperty] private ushort? _sourceId;
    [ObservableProperty] private ushort? _targetId;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private long _forwardedCount;
    [ObservableProperty] private long _reverseCount;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public DataForwardViewModel(SessionManager manager)
    {
        _manager = manager;
        _manager.SessionsChanged += (_, _) => RefreshTargets();
        RefreshTargets();
    }

    public SessionOption? SelectedSource
    {
        get => Targets.FirstOrDefault(o => o.Id == SourceId);
        set
        {
            SourceId = value?.Id;
            OnPropertyChanged();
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

    partial void OnSourceIdChanged(ushort? value) => OnPropertyChanged(nameof(SelectedSource));
    partial void OnTargetIdChanged(ushort? value) => OnPropertyChanged(nameof(SelectedTarget));

    private void RefreshTargets()
    {
        OnPropertyChanged(nameof(Targets));
        OnPropertyChanged(nameof(SelectedSource));
        OnPropertyChanged(nameof(SelectedTarget));
        IReadOnlyList<SessionOption> targets = Targets;
        if (SourceId is null || !targets.Any(o => o.Id == SourceId.Value))
            SourceId = targets.Count > 0 ? targets[0].Id : null;
        if (TargetId is null || !targets.Any(o => o.Id == TargetId.Value))
            TargetId = targets.Count > 1 ? targets[1].Id : null;
    }

    public IReadOnlyList<SessionOption> Targets
    {
        get
        {
            IReadOnlyList<SessionHandle> sessions = _manager.Sessions;
            var ids = new SessionOption[sessions.Count];
            for (int i = 0; i < sessions.Count; i++)
                ids[i] = new SessionOption(sessions[i].Id, sessions[i].Name);
            return ids;
        }
    }

    [RelayCommand]
    private void Start()
    {
        if (IsRunning)
            return;

        if (SourceId is not { } source || TargetId is not { } target || source == target)
        {
            StatusMessage = "请选择两个不同的会话。";
            return;
        }

        SessionHandle? sourceHandle = _manager.Find(source);
        SessionHandle? targetHandle = _manager.Find(target);
        if (sourceHandle is null || targetHandle is null)
        {
            StatusMessage = "会话不存在或已关闭。";
            return;
        }

        _cts = new CancellationTokenSource();
        CancellationToken token = _cts.Token;
        _forwardSubscription = sourceHandle.Session.OnFrame(frame =>
            _ = ForwardAsync(targetHandle, frame.Payload.ToArray(), true, token));
        _reverseSubscription = targetHandle.Session.OnFrame(frame =>
            _ = ForwardAsync(sourceHandle, frame.Payload.ToArray(), false, token));

        IsRunning = true;
        StatusMessage = $"透传中：{source} ↔ {target}";
    }

    private async Task ForwardAsync(SessionHandle destination, byte[] payload, bool forward, CancellationToken token)
    {
        if (token.IsCancellationRequested)
            return;

        try
        {
            int written = await destination.Transport.WriteAsync(payload, token);
            destination.RecordWrite(written);
            if (forward)
                ForwardedCount += written;
            else
                ReverseCount += written;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"透传失败：{ex.Message}";
            Stop();
        }
    }

    [RelayCommand]
    private void Stop()
    {
        if (!IsRunning)
            return;

        _cts?.Cancel();
        _forwardSubscription?.Dispose();
        _reverseSubscription?.Dispose();
        _forwardSubscription = null;
        _reverseSubscription = null;
        _cts?.Dispose();
        _cts = null;
        IsRunning = false;
        StatusMessage = "透传已停止";
    }

    public void Dispose() => Stop();
}
