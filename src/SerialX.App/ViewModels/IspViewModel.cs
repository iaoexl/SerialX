using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;
using SerialX.Core.Protocol.Isp;
using SerialX.Core.Transport;

namespace SerialX.App.ViewModels;

/// <summary>把会话传输适配为 ISP 字节通道（ADR-0007/0008）。</summary>
public sealed class TransportIspChannel : IIspChannel
{
    private readonly ITransport _transport;

    public TransportIspChannel(ITransport transport) => _transport = transport;

    public async ValueTask WriteAsync(byte[] data, CancellationToken cancellationToken = default)
        => await _transport.WriteAsync(data, cancellationToken);

    public async ValueTask<byte> ReadByteAsync(CancellationToken cancellationToken = default)
    {
        var buffer = new byte[1];
        int read = await _transport.ReadAsync(buffer, cancellationToken);
        if (read == 0)
            throw new IOException("ISP 通道在读取响应时关闭。");
        return buffer[0];
    }

    public async ValueTask<byte[]> ReadAsync(int count, CancellationToken cancellationToken = default)
    {
        var buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int read = await _transport.ReadAsync(buffer.AsMemory(offset), cancellationToken);
            if (read == 0)
                throw new IOException("ISP 通道在读取响应时关闭。");
            offset += read;
        }
        return buffer;
    }
}

public sealed partial class IspViewModel : ObservableObject
{
    private readonly SessionManager _manager;

    [ObservableProperty] private ushort? _targetId;
    [ObservableProperty] private string _family = "STM32/GD32";
    [ObservableProperty] private string _addressHex = "08000000";
    [ObservableProperty] private string _dataHex = "11 22 33";
    [ObservableProperty] private string _statusMessage = string.Empty;

    public IspViewModel(SessionManager manager)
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

    public IReadOnlyList<string> Families { get; } = ["STM32/GD32", "STC/IAP15"];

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
    private async Task Run(CancellationToken cancellationToken)
    {
        if (TargetId is not { } id)
        {
            StatusMessage = "请先选择目标会话。";
            return;
        }

        SessionHandle? handle = _manager.Find(id);
        if (handle is null)
        {
            StatusMessage = "目标会话不存在。";
            return;
        }

        byte[]? data = ParseHex(DataHex);
        if (data is null)
        {
            StatusMessage = "数据 HEX 无效。";
            return;
        }

        try
        {
            var channel = new TransportIspChannel(handle.Transport);
            if (Family == "STM32/GD32")
            {
                uint address = uint.Parse(AddressHex.Replace(" ", string.Empty), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                var isp = new Stm32Isp(channel);
                bool handshake = await isp.HandshakeAsync(cancellationToken);
                bool written = handshake && await isp.WriteMemoryAsync(address, data, cancellationToken);
                StatusMessage = written ? "ISP 写入成功" : $"ISP 失败于 {string.Join(" → ", isp.Stages)}";
            }
            else
            {
                var isp = new StcIsp(channel);
                bool handshake = await isp.HandshakeAsync(cancellationToken);
                bool written = handshake && await isp.WriteAsync(data, cancellationToken);
                StatusMessage = written
                    ? $"ISP 写入成功，型号 {string.Join(' ', (isp.DetectedModel ?? []).Select(b => b.ToString("X2", CultureInfo.InvariantCulture)))}"
                    : $"ISP 失败于 {string.Join(" → ", isp.Stages)}";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"ISP 异常：{ex.Message}";
        }
    }

    private static byte[]? ParseHex(string text)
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
}
