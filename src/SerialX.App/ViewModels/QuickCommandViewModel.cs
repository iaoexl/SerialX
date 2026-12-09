using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;

namespace SerialX.App.ViewModels;

public sealed partial class QuickCommandViewModel : ObservableObject
{
    private readonly SessionManager _manager;

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _payloadHex = string.Empty;
    [ObservableProperty] private ushort? _targetId;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private QuickCommandModel? _selectedCommand;

    public QuickCommandViewModel(SessionManager manager)
    {
        _manager = manager;
        _manager.ActiveSessionChanged += (_, id) =>
        {
            if (SelectedCommand is null)
                TargetId = id;
        };
        _manager.SessionsChanged += (_, _) =>
        {
            if (TargetId is { } id && _manager.Find(id) is null)
                TargetId = _manager.ActiveSessionId;
        };
        TargetId = _manager.ActiveSessionId;
    }

    public IReadOnlyList<QuickCommandModel> Commands { get; } = new List<QuickCommandModel>();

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
    private void Add()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            StatusMessage = "请输入指令名称。";
            return;
        }

        if (!TryParseHex(PayloadHex, out byte[] payload))
            return;

        var command = new QuickCommandModel(Name, payload, TargetId);
        ((List<QuickCommandModel>)Commands).Add(command);
        SelectedCommand = command;
        StatusMessage = $"已添加指令 {Name}";
        OnPropertyChanged(nameof(Commands));
    }

    [RelayCommand]
    private void Update()
    {
        if (SelectedCommand is not { } command)
        {
            StatusMessage = "请先选择指令。";
            return;
        }

        if (!TryParseHex(PayloadHex, out byte[] payload))
            return;

        command.Name = Name;
        command.Payload = payload;
        command.TargetId = TargetId;
        StatusMessage = $"已更新指令 {Name}";
        OnPropertyChanged(nameof(Commands));
    }

    [RelayCommand]
    private void Remove()
    {
        if (SelectedCommand is not { } command)
            return;

        ((List<QuickCommandModel>)Commands).Remove(command);
        SelectedCommand = null;
        StatusMessage = "已删除指令";
        OnPropertyChanged(nameof(Commands));
    }

    [RelayCommand]
    private async Task Send(CancellationToken cancellationToken)
    {
        if (SelectedCommand is not { } command)
        {
            StatusMessage = "请先选择指令。";
            return;
        }

        ushort? id = command.TargetId ?? TargetId ?? _manager.ActiveSessionId;
        if (id is null)
        {
            StatusMessage = "请先选择目标会话。";
            return;
        }

        int written = await _manager.SendAsync(id.Value, command.Payload, cancellationToken);
        StatusMessage = $"已发送 {written} 字节到会话 {id.Value}";
    }

    public void LoadSelected(QuickCommandModel? command)
    {
        SelectedCommand = command;
        if (command is null)
            return;

        Name = command.Name;
        PayloadHex = string.Join(' ', command.Payload.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
        TargetId = command.TargetId;
    }

    private bool TryParseHex(string text, out byte[] payload)
    {
        payload = [];
        string cleaned = text.Replace(" ", string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);
        if (cleaned.Length == 0 || cleaned.Length % 2 != 0)
        {
            StatusMessage = "负载 HEX 必须是偶数长度。";
            return false;
        }

        try
        {
            payload = new byte[cleaned.Length / 2];
            for (int i = 0; i < payload.Length; i++)
                payload[i] = byte.Parse(cleaned.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return true;
        }
        catch (FormatException)
        {
            StatusMessage = "负载 HEX 包含非法字符。";
            return false;
        }
    }
}
