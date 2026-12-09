using CommunityToolkit.Mvvm.ComponentModel;
using SerialX.Core;
using SerialX.Core.Transport;

namespace SerialX.App.ViewModels;

/// <summary>主窗口的视图模型。承载时间轴、会话管理器与三个工作区面板。</summary>
public sealed partial class MainWindowViewModel : ObservableObject, IAsyncDisposable
{
    private SessionTimelineAggregator? _aggregator;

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

        SessionManager.ActiveSessionChanged += (_, id) =>
        {
            if (id is { } value && SessionManager.Find(value) is { } handle)
                Config.Load(handle.Config, handle.Id);
        };
        SessionManager.SessionsChanged += (_, _) => RefreshStatus();
        SessionManager.FrameSent += frame => Timeline.PushFrame(frame);
        Timeline.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TimelineViewModel.SessionCapturedCount)
                or nameof(TimelineViewModel.DropRatio)
                or nameof(TimelineViewModel.UiRefreshHz))
            {
                RefreshStatus();
            }
        };
    }

    public TimelineViewModel Timeline { get; }

    public SessionManager SessionManager { get; }

    public SessionTabBarViewModel Tabs { get; }

    public SessionConfigViewModel Config { get; }

    public SendPanelViewModel SendPanel { get; }

    public ToolboxViewModel Toolbox { get; }

    public SessionTimelineAggregator Aggregator =>
        _aggregator ?? throw new ObjectDisposedException(nameof(MainWindowViewModel));

    public string Title { get; } = $"{SerialXInfo.ProductName} {SerialXInfo.ContractVersion}";

    public string Headline { get; } = SerialXInfo.ProductName;

    public string Subline { get; } = $"串口 / 网络调试工作台　契约版本 {SerialXInfo.ContractVersion}";

    /// <summary>全局 RX：所有会话采集总数，直接读取 Timeline 的四口径之一。</summary>
    public long GlobalRxCount => Timeline.SessionCapturedCount;

    /// <summary>活跃会话数。</summary>
    public int ActiveSessionCount => SessionManager.Sessions.Count(h => h.State == TransportState.Open);

    public string StatusText =>
        $"RX {GlobalRxCount:N0}　TX {SessionManager.Sessions.Sum(h => h.TxCount):N0}　" +
        $"会话 {ActiveSessionCount}/{SessionManager.Sessions.Count}　" +
        $"丢弃率 {Timeline.DropRatio:P1}　UI {Timeline.UiRefreshHz:F0} Hz";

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
