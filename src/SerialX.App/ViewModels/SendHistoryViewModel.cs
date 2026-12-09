using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;
using SerialX.Core;

namespace SerialX.App.ViewModels;

public sealed partial class SendHistoryEntryViewModel : ObservableObject
{
    public SendHistoryEntryViewModel(ushort sessionId, byte[] payload, DateTimeOffset time)
    {
        SessionId = sessionId;
        Payload = payload;
        Time = time;
    }

    public ushort SessionId { get; }
    public byte[] Payload { get; }
    public DateTimeOffset Time { get; }

    public string Hex => string.Join(' ', Payload.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
    public string TimeText => Time.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
}

public sealed partial class SendHistoryViewModel : ObservableObject, IDisposable
{
    private const int MaxEntries = 100;
    private readonly SessionManager _manager;

    [ObservableProperty] private ushort? _filterSessionId;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public SendHistoryViewModel(SessionManager manager)
    {
        _manager = manager;
        _manager.FrameSent += OnFrameSent;
        _manager.SessionsChanged += (_, _) => OnPropertyChanged(nameof(Targets));
    }

    public ObservableCollection<SendHistoryEntryViewModel> AllEntries { get; } = new();

    public IReadOnlyList<SessionOption> Targets => _manager.Sessions.Select(s => new SessionOption(s.Id, s.Name)).ToArray();

    public SessionOption? SelectedFilter
    {
        get => Targets.FirstOrDefault(o => o.Id == FilterSessionId);
        set
        {
            FilterSessionId = value?.Id;
            OnPropertyChanged();
        }
    }

    partial void OnFilterSessionIdChanged(ushort? value) => OnPropertyChanged(nameof(SelectedFilter));

    public IReadOnlyList<SendHistoryEntryViewModel> Entries =>
        FilterSessionId is { } id
            ? AllEntries.Where(e => e.SessionId == id).ToArray()
            : AllEntries;

    private void OnFrameSent(Frame frame)
    {
        AllEntries.Insert(0, new SendHistoryEntryViewModel(frame.SessionId, frame.Payload.ToArray(), DateTimeOffset.UtcNow));
        while (AllEntries.Count > MaxEntries)
            AllEntries.RemoveAt(AllEntries.Count - 1);
        OnPropertyChanged(nameof(Entries));
    }

    [RelayCommand]
    private void Clear()
    {
        AllEntries.Clear();
        OnPropertyChanged(nameof(Entries));
    }

    [RelayCommand]
    private async Task Resend(SendHistoryEntryViewModel? entry, CancellationToken cancellationToken)
    {
        if (entry is null)
            return;
        int written = await _manager.SendAsync(entry.SessionId, entry.Payload, cancellationToken);
        StatusMessage = $"已重发 {written} 字节到会话 {entry.SessionId}";
    }

    public void Dispose() => _manager.FrameSent -= OnFrameSent;
}
