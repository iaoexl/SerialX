using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;

namespace SerialX.App.ViewModels;

public sealed partial class BatchSendItemViewModel : ObservableObject
{
    [ObservableProperty] private string _hex = string.Empty;
    [ObservableProperty] private string _state = "待发";

    public BatchSendItemViewModel(string hex) => Hex = hex;
}

public sealed partial class BatchSendViewModel : ObservableObject, IDisposable
{
    private readonly SessionManager _manager;
    private CancellationTokenSource? _cts;

    [ObservableProperty] private ushort? _targetId;
    [ObservableProperty] private int _intervalMs = 100;
    [ObservableProperty] private bool _isSending;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _newFrameHex = string.Empty;

    public BatchSendViewModel(SessionManager manager)
    {
        _manager = manager;
        _manager.ActiveSessionChanged += (_, id) => TargetId = id;
        _manager.SessionsChanged += (_, _) =>
        {
            if (TargetId is { } id && _manager.Find(id) is null)
                TargetId = _manager.ActiveSessionId;
        };
        TargetId = _manager.ActiveSessionId;
    }

    public ObservableCollection<BatchSendItemViewModel> Items { get; } = new();

    public IReadOnlyList<SessionOption> Targets => _manager.Sessions.Select(s => new SessionOption(s.Id, s.Name)).ToArray();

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

    [RelayCommand]
    private void AddFrame()
    {
        if (string.IsNullOrWhiteSpace(NewFrameHex))
            return;
        Items.Add(new BatchSendItemViewModel(NewFrameHex));
        NewFrameHex = string.Empty;
    }

    [RelayCommand]
    private void RemoveFrame(BatchSendItemViewModel? item)
    {
        if (item is not null)
            Items.Remove(item);
    }

    [RelayCommand]
    private void Toggle()
    {
        if (IsSending)
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
            IsSending = false;
            StatusMessage = "批量发送已中止";
            return;
        }

        if (TargetId is null)
        {
            StatusMessage = "请先选择目标会话。";
            return;
        }

        _cts = new CancellationTokenSource();
        IsSending = true;
        foreach (BatchSendItemViewModel item in Items)
            item.State = "待发";
        _ = RunAsync(_cts.Token);
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            foreach (BatchSendItemViewModel item in Items)
            {
                if (cancellationToken.IsCancellationRequested)
                    break;

                byte[]? payload = ParseHex(item.Hex);
                if (payload is null)
                {
                    item.State = "失败：HEX 非法";
                    continue;
                }

                try
                {
                    await _manager.SendAsync(TargetId!.Value, payload, cancellationToken);
                    item.State = "已发";
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    item.State = $"失败：{ex.Message}";
                }

                if (IntervalMs > 0)
                    await Task.Delay(IntervalMs, cancellationToken);
            }
            StatusMessage = "批量发送结束";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = "批量发送已中止";
        }
        finally
        {
            IsSending = false;
        }
    }

    public static byte[]? ParseHex(string text)
    {
        string cleaned = text.Replace(" ", string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);
        if (cleaned.Length == 0 || cleaned.Length % 2 != 0)
            return null;
        try
        {
            var bytes = new byte[cleaned.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = byte.Parse(cleaned.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return bytes;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}
