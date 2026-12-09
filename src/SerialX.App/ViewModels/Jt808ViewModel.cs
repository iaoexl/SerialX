using System.Buffers.Binary;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;
using SerialX.Core.Protocol.Jt808;

namespace SerialX.App.ViewModels;

public sealed partial class Jt808ViewModel : ObservableObject
{
    private readonly SessionManager _manager;

    [ObservableProperty] private ushort? _targetId;
    [ObservableProperty] private string _phoneNumber = "013912345678";
    [ObservableProperty] private string _serialText = "1";
    [ObservableProperty] private string _bodyHex = "";
    [ObservableProperty] private string _parsedText = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _longitudeText = string.Empty;
    [ObservableProperty] private string _latitudeText = string.Empty;

    private static readonly Dictionary<ushort, string> MessageNames = new()
    {
        [0x0100] = "终端注册",
        [0x8100] = "注册应答",
        [0x0102] = "终端鉴权",
        [0x0200] = "位置上报",
    };

    public Jt808ViewModel(SessionManager manager)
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
    private async Task Send(CancellationToken cancellationToken)
    {
        if (TargetId is not { } id)
        {
            StatusMessage = "请先选择目标会话。";
            return;
        }

        if (!ushort.TryParse(SerialText, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort serial))
        {
            StatusMessage = "流水号无效。";
            return;
        }

        byte[]? body = ParseHex(BodyHex);
        if (body is null)
        {
            StatusMessage = "消息体 HEX 无效。";
            return;
        }

        ushort messageId = body.Length >= 2
            ? (ushort)((body[0] << 8) | body[1])
            : (ushort)0x0100;
        byte[] frame = Jt808Codec.BuildFrame(messageId, PhoneNumber, serial, body);
        int written = await _manager.SendAsync(id, frame, cancellationToken);
        StatusMessage = $"已发送 JT808 帧 {written} 字节";
    }

    [RelayCommand]
    private void GenerateLocation()
    {
        if (!double.TryParse(LongitudeText, NumberStyles.Float, CultureInfo.InvariantCulture, out double longitude)
            || !double.TryParse(LatitudeText, NumberStyles.Float, CultureInfo.InvariantCulture, out double latitude)
            || longitude is < -180 or > 180
            || latitude is < -90 or > 90)
        {
            StatusMessage = "经纬度无效。";
            return;
        }

        // 0x0200 标准基本体 28 字节，时间字段位于偏移 22。
        byte[] body = new byte[28];
        body[0] = 0x02;
        body[1] = 0x00;
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(8, 4),
            (uint)Math.Round(longitude * 1_000_000, MidpointRounding.AwayFromZero));
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(12, 4),
            (uint)Math.Round(latitude * 1_000_000, MidpointRounding.AwayFromZero));

        DateTime now = DateTime.Now;
        byte[] bcd =
        [
            ToBcd(now.Year % 100),
            ToBcd(now.Month),
            ToBcd(now.Day),
            ToBcd(now.Hour),
            ToBcd(now.Minute),
            ToBcd(now.Second),
        ];
        bcd.CopyTo(body.AsSpan(22, 6));

        BodyHex = string.Join(' ', body.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
        StatusMessage = "已生成 0x0200 位置上报消息体";
    }

    [RelayCommand]
    private void Parse()
    {
        byte[]? bytes = ParseHex(BodyHex.Replace(" ", string.Empty));
        if (bytes is null)
        {
            StatusMessage = "待解析数据 HEX 无效。";
            return;
        }

        var parts = new List<string>();
        foreach (byte[] frameBytes in Jt808Codec.SplitFrames(bytes))
        {
            if (!Jt808Codec.TryParseFrame(frameBytes, out Jt808Message? message) || message is null)
            {
                parts.Add("校验失败");
                continue;
            }

            string name = MessageNames.TryGetValue(message.MessageId, out string? label) ? label : "未知";
            parts.Add($"0x{message.MessageId:X4} {name} 手机 {message.PhoneNumber} 流水 {message.Serial} 长度 {message.BodyLength}");
            if (Jt808Codec.TryParseLocation(message, out Jt808Location? location) && location is not null)
            {
                parts.Add($"  经度 {location.Longitude:F6} 纬度 {location.Latitude:F6} 速度 {location.SpeedKph:F1} km/h 时间 {location.TimeText}");
                LongitudeText = location.Longitude.ToString("F6", CultureInfo.InvariantCulture);
                LatitudeText = location.Latitude.ToString("F6", CultureInfo.InvariantCulture);
            }
        }

        ParsedText = string.Join(Environment.NewLine, parts);
        StatusMessage = $"解析 {parts.Count} 帧";
    }

    private static byte ToBcd(int value) =>
        (byte)(((value / 10) << 4) | (value % 10));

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
