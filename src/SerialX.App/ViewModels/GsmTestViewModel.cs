using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;

namespace SerialX.App.ViewModels;

public sealed partial class GsmTestViewModel : ObservableObject
{
    private readonly SessionManager _manager;

    [ObservableProperty] private ushort? _targetId;
    [ObservableProperty] private string _phoneNumber = "+8613800138000";
    [ObservableProperty] private string _text = "Hello";
    [ObservableProperty] private string _generatedCommand = string.Empty;
    [ObservableProperty] private bool _usePdu;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _helpText = "鼠标悬浮到指令上可查看命令与说明。";

    public GsmTestViewModel(SessionManager manager)
    {
        _manager = manager;
        _manager.SessionsChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Targets));
            OnPropertyChanged(nameof(SelectedTarget));
            if (TargetId is null || !Targets.Any(o => o.Id == TargetId.Value))
                TargetId = Targets.Count > 0 ? Targets[0].Id : null;
        };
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

    public static IReadOnlyList<AtCommandTemplate> TextCommands => GsmCommands.TextCommands;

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
    private void Generate()
    {
        try
        {
            GeneratedCommand = UsePdu
                ? BuildPduCommand()
                : GsmCommands.BuildTextSms(PhoneNumber, Text);
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            StatusMessage = $"生成失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private void SendTextCommand(string command)
    {
        Send(ResolveCommand(command));
    }

    [RelayCommand]
    private void SendGenerated()
    {
        Send(GeneratedCommand);
    }

    private async void Send(string? command)
    {
        if (string.IsNullOrEmpty(command))
        {
            StatusMessage = "请先生成指令。";
            return;
        }

        if (TargetId is not { } id)
        {
            StatusMessage = "请先选择目标会话。";
            return;
        }

        try
        {
            byte[] bytes = System.Text.Encoding.ASCII.GetBytes(command);
            int written = await _manager.SendAsync(id, bytes, CancellationToken.None);
            StatusMessage = $"已发送 {written} 字节到会话 {id}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"发送失败：{ex.Message}";
        }
    }

    private string ResolveCommand(string command)
    {
        string resolved = command
            .Replace("{phone}", PhoneNumber, StringComparison.Ordinal)
            .Replace("{text}", Text, StringComparison.Ordinal);

        if (resolved.Contains("{sms}", StringComparison.Ordinal))
        {
            string sms = UsePdu ? BuildPduCommand() : GsmCommands.BuildTextSms(PhoneNumber, Text);
            resolved = resolved.Replace("{sms}", sms, StringComparison.Ordinal);
        }

        return resolved;
    }

    private string BuildPduCommand()
    {
        (int cpLength, string pdu) = GsmCommands.BuildUcs2Pdu(PhoneNumber, Text);
        return $"AT+CMGF=0\r\nAT+CMGS={cpLength}\r\n{pdu}\u001A";
    }
}
