using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;
using SerialX.Core;
using SerialX.Core.Transport;

namespace SerialX.App.ViewModels;

/// <summary>单个会话标签的视图模型。</summary>
public sealed partial class SessionTabViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    public SessionTabViewModel(ushort id, string name, ConnectionKindDisplay kind)
    {
        Id = id;
        Name = name;
        Kind = kind;
    }

    public ushort Id { get; }

    [ObservableProperty]
    private string _name;

    partial void OnNameChanged(string value) => OnPropertyChanged(nameof(DisplayText));

    /// <summary>标签标题：编号:名称，例如 1:新会话。</summary>
    public string DisplayText => $"{Id}:{Name}";

    public ConnectionKindDisplay Kind { get; }

    public string KindIcon => Kind switch
    {
        ConnectionKindDisplay.Loopback => "↔",
        ConnectionKindDisplay.Serial => "⌁",
        ConnectionKindDisplay.TcpClient => "→",
        ConnectionKindDisplay.TcpServer => "←",
        ConnectionKindDisplay.Udp => "⇄",
        ConnectionKindDisplay.Mqtt => "⌁",
        _ => "?",
    };

    [ObservableProperty]
    private TransportState _state = TransportState.Closed;

    [ObservableProperty]
    private bool _isFaulted;

    [ObservableProperty]
    private long _rxCount;

    [ObservableProperty]
    private long _txCount;

    [ObservableProperty]
    private string _statusText = string.Empty;

    public IBrush TabBackground => IsSelected
        ? new SolidColorBrush(Color.FromArgb(0x33, 0x00, 0x78, 0xD7))
        : Brushes.Transparent;

    partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(TabBackground));

    public string StateColor => IsFaulted ? "#E81123" : State switch
    {
        TransportState.Open => "#107C10",
        TransportState.Reconnecting => "#FFB900",
        TransportState.Opening => "#FFB900",
        _ => "#808080",
    };
}

public enum ConnectionKindDisplay
{
    Loopback,
    Serial,
    TcpClient,
    TcpServer,
    Udp,
    Mqtt,
}

/// <summary>会话标签栏：维护标签集合与选中态，状态由 SessionManager 刷新。</summary>
public sealed partial class SessionTabBarViewModel : ObservableObject
{
    private readonly SynchronizationContext? _uiContext;
    private int _activityRefreshPending;

    public SessionTabBarViewModel(SessionManager manager)
    {
        Manager = manager;
        _uiContext = SynchronizationContext.Current;
        manager.SessionsChanged += (_, _) => RefreshFromAnyThread();
        manager.SessionActivityChanged += (_, _) => RefreshActivityFromAnyThread();
        manager.ActiveSessionChanged += (_, _) => RefreshFromAnyThread();
    }

    public SessionManager Manager { get; }

    public ObservableCollection<SessionTabViewModel> Tabs { get; } = new();

    [ObservableProperty]
    private ushort? _selectedId;

    [ObservableProperty]
    private SessionTabViewModel? _selectedTab;

    private void RefreshFromAnyThread()
    {
        if (_uiContext is null || ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            Refresh();
            return;
        }

        _uiContext.Post(_ => Refresh(), null);
    }

    /// <summary>高频统计刷新：同一时刻最多保留一个待处理 UI 回调，避免 Dispatcher 积压。</summary>
    private void RefreshActivityFromAnyThread()
    {
        if (_uiContext is null || ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            Refresh();
            return;
        }

        if (Interlocked.Exchange(ref _activityRefreshPending, 1) != 0)
            return;

        _uiContext.Post(_ =>
        {
            Interlocked.Exchange(ref _activityRefreshPending, 0);
            Refresh();
        }, null);
    }

    public void Refresh()
    {
        var handles = Manager.Sessions;
        var existing = Tabs.ToDictionary(t => t.Id);

        for (int i = Tabs.Count - 1; i >= 0; i--)
        {
            if (!handles.Any(h => h.Id == Tabs[i].Id))
            {
                Tabs.RemoveAt(i);
            }
        }

        foreach (SessionHandle handle in handles)
        {
            if (existing.TryGetValue(handle.Id, out SessionTabViewModel? tab))
            {
                tab.Name = handle.Name;
                tab.State = handle.State;
                tab.IsFaulted = handle.IsFaulted;
                SessionStatsSnapshot snapshot = handle.Session.GetStatsSnapshot();
                tab.RxCount = snapshot.CapturedCount;
                tab.TxCount = handle.TxCount;
                tab.StatusText = handle.Transport.Status.Description;
            }
            else
            {
                SessionStatsSnapshot snapshot = handle.Session.GetStatsSnapshot();
                Tabs.Add(new SessionTabViewModel(
                    handle.Id,
                    handle.Name,
                    (ConnectionKindDisplay)handle.Kind)
                {
                    State = handle.State,
                    IsFaulted = handle.IsFaulted,
                    RxCount = snapshot.CapturedCount,
                    TxCount = handle.TxCount,
                    StatusText = handle.Transport.Status.Description,
                });
            }
        }

        // 尊重管理器决定的活动会话（包括已关闭标签，供切回编辑配置），不主动改写。
        ushort? active = Manager.ActiveSessionId;
        SelectedId = active is { } current && Tabs.Any(t => t.Id == current) ? active : null;
        SelectedTab = Tabs.FirstOrDefault(t => t.Id == SelectedId);
        foreach (SessionTabViewModel tab in Tabs)
        {
            tab.IsSelected = tab.Id == SelectedId;
        }
    }

    [RelayCommand]
    private void Select(SessionTabViewModel tab)
    {
        Manager.SetActiveSession(tab.Id);
        SelectedId = tab.Id;
        SelectedTab = tab;
        foreach (SessionTabViewModel item in Tabs)
        {
            item.IsSelected = item.Id == tab.Id;
        }
    }

    [RelayCommand]
    private void AddSession()
    {
        Manager.CreateClosedSession(new SessionConfigModel
        {
            Name = $"新会话{Manager.Sessions.Count + 1}",
        });
    }

    [RelayCommand]
    private async Task Close(SessionTabViewModel tab)
    {
        await Manager.RemoveAsync(tab.Id);
    }
}
