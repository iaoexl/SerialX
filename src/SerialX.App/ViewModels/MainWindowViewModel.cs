using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;
using SerialX.App.Services;
using SerialX.Core;
using SerialX.Core.Transport;

namespace SerialX.App.ViewModels;

/// <summary>主窗口的视图模型。承载时间轴、会话管理器与三个工作区面板。</summary>
public sealed partial class MainWindowViewModel : ObservableObject, IAsyncDisposable
{
    private SessionTimelineAggregator? _aggregator;
    private readonly SynchronizationContext? _uiContext = SynchronizationContext.Current;

    public MainWindowViewModel()
    {
        Timeline = new TimelineViewModel();
        _aggregator = new SessionTimelineAggregator();
        Timeline.AttachAggregator(_aggregator);

        SessionManager = new SessionManager(RegisterSession, UnregisterSession);
        Tabs = new SessionTabBarViewModel(SessionManager);
        Config = new SessionConfigViewModel(SessionManager);
        SendPanel = new SendPanelViewModel(SessionManager);
        Toolbox = new ToolboxViewModel();

        SessionManager.ActiveSessionChanged += (_, id) => DispatchToUi(() =>
        {
            if (Config.CurrentSessionId is { } previous && previous != id && SessionManager.Find(previous) is { } oldHandle)
                oldHandle.UpdateConfig(Config.BuildConfig());
            if (id is { } value && SessionManager.Find(value) is { } handle)
                Config.Load(handle.Config, handle.Id);
            ApplyEncodingDefaults();
        });
        SessionManager.SessionsChanged += (_, _) => DispatchToUi(() =>
        {
            RefreshStatus();
            ApplyEncodingDefaults();
        });
        SessionManager.FrameSent += frame => Timeline.PushFrame(frame);
        Timeline.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TimelineViewModel.IsPaused))
                SessionManager.IsPaused = Timeline.IsPaused;
            if (e.PropertyName is nameof(TimelineViewModel.SessionCapturedCount)
                or nameof(TimelineViewModel.DropRatio)
                or nameof(TimelineViewModel.UiRefreshHz))
            {
                DispatchToUi(RefreshStatus);
            }
        };
    }

    private (ushort? Id, TransportState State, ConnectionKind Kind) _encodingDefaultsApplied;

    /// <summary>活动会话变为 MQTT 时，将接收与发送编码默认为 Plaintext；仅在该会话上下文变化时应用一次，不覆盖用户手动选择。</summary>
    private void ApplyEncodingDefaults()
    {
        ushort? id = SessionManager.ActiveSessionId;
        SessionHandle? handle = id is { } value ? SessionManager.Find(value) : null;
        (ushort?, TransportState, ConnectionKind) context = handle is null
            ? (null, TransportState.Closed, ConnectionKind.Loopback)
            : (handle.Id, handle.State, handle.Kind);
        if (context == _encodingDefaultsApplied)
            return;
        _encodingDefaultsApplied = context;

        if (handle is { Kind: ConnectionKind.Mqtt })
        {
            Timeline.ReceiveEncoding = SendEncoding.Plaintext;
            SendPanel.Encoding = SendEncoding.Plaintext;
        }
    }

    private void DispatchToUi(Action action)
    {
        if (_uiContext is null || ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            action();
            return;
        }

        _uiContext.Post(_ => action(), null);
    }

    public TimelineViewModel Timeline { get; }

    public SessionManager SessionManager { get; }

    public SessionTabBarViewModel Tabs { get; }

    public SessionConfigViewModel Config { get; }

    public SendPanelViewModel SendPanel { get; }

    public ToolboxViewModel Toolbox { get; }

    public SessionTimelineAggregator Aggregator =>
        _aggregator ?? throw new ObjectDisposedException(nameof(MainWindowViewModel));

    public string Title { get; } = $"{SerialXInfo.ProductName} 跨平台串口 / 网络调试工作台";

    /// <summary>全局 RX：所有会话采集总数，直接读取 Timeline 的四口径之一。</summary>
    public long GlobalRxCount => Timeline.SessionCapturedCount;

    /// <summary>活跃会话数。</summary>
    public int ActiveSessionCount => SessionManager.Sessions.Count(h => h.State == TransportState.Open);

    public string StatusText =>
        $"RX {GlobalRxCount:N0}　TX {SessionManager.Sessions.Sum(h => h.TxCount):N0}　" +
        $"会话 {ActiveSessionCount}/{SessionManager.Sessions.Count}　" +
        $"丢弃率 {Timeline.DropRatio:P1}　UI {Timeline.UiRefreshHz:F0} Hz";

    [ObservableProperty]
    private string _updateNotice = string.Empty;

    [ObservableProperty]
    private string _updateReleaseUrl = string.Empty;

    /// <summary>窗口首次打开时放置一个默认未连接会话标签。</summary>
    public void EnsureDefaultSession()
    {
        if (SessionManager.Sessions.Count == 0)
            SessionManager.CreateClosedSession(new SessionConfigModel { Name = "新会话" });
    }

    /// <summary>启动时按用户设置自动检查远端最新版本；网络异常时静默忽略，不打断使用。</summary>
    public async Task AutoCheckForUpdatesAsync()
    {
        AppSettings settings = AppSettings.Load();
        DateTime utcNow = DateTime.UtcNow;
        if (!settings.ShouldCheck(utcNow))
            return;

        settings.MarkChecked(utcNow).Save();
        try
        {
            UpdateResult result = await UpdateService.CheckAsync(settings.UpdateFeed).ConfigureAwait(false);
            if (!result.IsNewerThan(BuildStamp.Version) || result.Version == settings.DismissedVersion)
                return;

            string url = UpdateService.ReleaseUrl(settings.UpdateFeed);
            DispatchToUi(() =>
            {
                UpdateReleaseUrl = url;
                UpdateNotice = $"发现新版本 {result.Version}，点击查看发布页";
            });
        }
        catch (Exception)
        {
            // 自动检查失败不影响程序启动。
        }
    }

    [RelayCommand]
    private void OpenUpdateRelease()
    {
        if (string.IsNullOrWhiteSpace(UpdateReleaseUrl))
            return;

        Process.Start(new ProcessStartInfo(UpdateReleaseUrl) { UseShellExecute = true });
        DismissUpdateNotice();
    }

    [RelayCommand]
    private void DismissUpdateNotice()
    {
        string? version = UpdateNotice.StartsWith("发现新版本 ", StringComparison.Ordinal)
            ? UpdateNotice["发现新版本 ".Length..].Split('，')[0]
            : null;
        AppSettings.Load().MarkChecked(DateTime.UtcNow, version).Save();
        UpdateNotice = string.Empty;
        UpdateReleaseUrl = string.Empty;
    }

    public void RefreshStatus()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(GlobalRxCount));
        OnPropertyChanged(nameof(ActiveSessionCount));
    }

    private void RegisterSession(Session session)
    {
        Aggregator.Register(session);
        Timeline.AttachSession(session);
    }

    private void UnregisterSession(Session session)
    {
        if (_aggregator is null)
            return;
        Aggregator.Unregister(session);
        Timeline.DetachSession(session);
    }

    public async ValueTask DisposeAsync()
    {
        if (_aggregator is null)
            return;

        SendPanel.Dispose();
        await SessionManager.DisposeAsync().ConfigureAwait(false);
        await _aggregator.DisposeAsync().ConfigureAwait(false);
        _aggregator = null;
        Timeline.Dispose();
    }
}
