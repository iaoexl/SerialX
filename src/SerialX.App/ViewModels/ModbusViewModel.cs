using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;
using SerialX.Core;
using SerialX.Core.Protocol.Modbus;

namespace SerialX.App.ViewModels;

public enum ModbusMode
{
    Rtu,
    Ascii,
    Tcp,
}

/// <summary>功能码下拉项，显示为用户约定的十六进制标签。</summary>
public sealed record ModbusFunctionOption(ModbusFunctionCode Code, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Modbus 指令页签的收发通道；默认走目标会话，测试可注入假实现。</summary>
public interface IModbusChannel : IAsyncDisposable
{
    ValueTask WriteAsync(byte[] frame, CancellationToken cancellationToken = default);

    ValueTask<byte[]> ReadAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// 用 Core 构造 01/02/03/04/05/06/0F/10 请求，按 RTU/ASCII/TCP 模式收发并校验响应。
/// </summary>
public sealed partial class ModbusViewModel : ObservableObject
{
    private readonly SessionManager _manager;
    private readonly Func<IModbusChannel> _channelFactory;
    private readonly bool _requiresTargetSession;
    private ushort _transactionId;

    [ObservableProperty] private ModbusMode _mode = ModbusMode.Rtu;
    [ObservableProperty] private ModbusFunctionCode _functionCode = ModbusFunctionCode.ReadHoldingRegisters;
    [ObservableProperty] private string _slaveIdText = "1";
    [ObservableProperty] private string _addressText = "0";
    [ObservableProperty] private string _valueText = "1";
    [ObservableProperty] private string _registersText = "000A 000B";
    [ObservableProperty] private ushort? _targetId;
    [ObservableProperty] private string _requestHex = "—";
    [ObservableProperty] private string _responseHex = "—";
    [ObservableProperty] private string _validationStatus = "—";
    [ObservableProperty] private string _dataHex = "—";
    [ObservableProperty] private string _detail = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public ModbusViewModel(SessionManager manager, Func<IModbusChannel>? channelFactory = null)
    {
        ArgumentNullException.ThrowIfNull(manager);
        _manager = manager;
        _requiresTargetSession = channelFactory is null;
        _channelFactory = channelFactory ?? (() => new SessionModbusChannel(manager, TargetId!.Value));
        manager.SessionsChanged += (_, _) => RefreshTargets();
        manager.ActiveSessionChanged += (_, id) => TargetId = id;
        RefreshTargets();
    }

    public IReadOnlyList<SessionOption> Targets
    {
        get
        {
            IReadOnlyList<SessionHandle> sessions = _manager.Sessions;
            var options = new SessionOption[sessions.Count];
            for (int i = 0; i < sessions.Count; i++)
                options[i] = new SessionOption(sessions[i].Id, sessions[i].Name);

            return options;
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

    partial void OnTargetIdChanged(ushort? value) => OnPropertyChanged(nameof(SelectedTarget));

    private void RefreshTargets()
    {
        OnPropertyChanged(nameof(Targets));
        OnPropertyChanged(nameof(SelectedTarget));
        if (TargetId is null || !Targets.Any(o => o.Id == TargetId.Value))
        {
            IReadOnlyList<SessionOption> targets = Targets;
            TargetId = _manager.ActiveSessionId is { } active && targets.Any(o => o.Id == active)
                ? active
                : targets.Count > 0 ? targets[0].Id : null;
        }
    }

    public static IReadOnlyList<ModbusMode> Modes => [ModbusMode.Rtu, ModbusMode.Ascii, ModbusMode.Tcp];

    public static IReadOnlyList<ModbusFunctionOption> Functions =>
    [
        new(ModbusFunctionCode.ReadCoils, "01H:读线圈"),
        new(ModbusFunctionCode.ReadDiscreteInputs, "02H:读离散量输入"),
        new(ModbusFunctionCode.ReadHoldingRegisters, "03H:读保持寄存器"),
        new(ModbusFunctionCode.ReadInputRegisters, "04H:读输入寄存器"),
        new(ModbusFunctionCode.WriteSingleCoil, "05H:写单个线圈"),
        new(ModbusFunctionCode.WriteSingleRegister, "06H:写单个寄存器"),
        new(ModbusFunctionCode.WriteMultipleCoils, "0FH:写多个线圈"),
        new(ModbusFunctionCode.WriteMultipleRegisters, "10H:写多个寄存器"),
    ];

    public ModbusFunctionOption? SelectedFunction
    {
        get => Functions.FirstOrDefault(option => option.Code == FunctionCode);
        set
        {
            if (value is not null)
                FunctionCode = value.Code;
        }
    }

    partial void OnFunctionCodeChanged(ModbusFunctionCode value)
    {
        OnPropertyChanged(nameof(SelectedFunction));
    }

    [RelayCommand]
    private void Build()
    {
        try
        {
            byte[] frame = BuildFrame();
            RequestHex = FormatFrame(frame);
            StatusMessage = $"已构造 {FunctionCode} 请求（{frame.Length} 字节）。";
        }
        catch (Exception ex)
        {
            StatusMessage = $"构造失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task Send()
    {
        if (_requiresTargetSession && TargetId is null)
        {
            StatusMessage = "请先选择目标会话。";
            return;
        }

        IModbusChannel channel = _channelFactory();
        try
        {
            byte[] request = BuildFrame();
            RequestHex = Convert.ToHexString(request);
            await channel.WriteAsync(request);

            byte[] response = await channel.ReadAsync();
            ResponseHex = FormatFrame(response);

            ModbusResponseResult result = Mode switch
            {
                ModbusMode.Tcp => ModbusTcp.ParseResponse(response),
                ModbusMode.Ascii => ModbusAscii.ParseResponse(response),
                _ => ModbusRtu.ParseResponse(response),
            };
            ValidationStatus = FormatStatus(result.Status);
            DataHex = result.Data.Length == 0 ? "—" : Convert.ToHexString(result.Data);
            Detail = result.Message;
            StatusMessage = result.IsValid ? "响应校验通过。" : $"响应校验未通过：{result.Status}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"发送/解析失败：{ex.Message}";
            ValidationStatus = "异常";
            Detail = ex.Message;
        }
        finally
        {
            await channel.DisposeAsync();
        }
    }

    private string FormatFrame(byte[] frame) =>
        Mode == ModbusMode.Ascii ? Encoding.ASCII.GetString(frame) : Convert.ToHexString(frame);

    private byte[] BuildFrame()
    {
        if (!TryParseUInt16(SlaveIdText, out ushort slaveRaw) || slaveRaw > 247)
            throw new ArgumentException("从站地址必须为 0~247 的十进制或 0x 前缀十六进制。");
        if (!TryParseUInt16(AddressText, out ushort address))
            throw new ArgumentException("寄存器/线圈地址格式无效。");
        if (!TryParseUInt16(ValueText, out ushort value))
            throw new ArgumentException("值/数量格式无效。");

        byte slaveId = (byte)slaveRaw;
        ReadOnlySpan<ushort> registers = FunctionCode == ModbusFunctionCode.WriteMultipleRegisters
            ? ParseRegisters(RegistersText)
            : ReadOnlySpan<ushort>.Empty;
        ReadOnlySpan<byte> coilBytes = FunctionCode == ModbusFunctionCode.WriteMultipleCoils
            ? ParseCoilBytes(RegistersText)
            : ReadOnlySpan<byte>.Empty;

        return Mode switch
        {
            ModbusMode.Tcp => ModbusTcp.BuildFrame(++_transactionId, FunctionCode, slaveId, address, value, registers, coilBytes),
            ModbusMode.Ascii => ModbusAscii.BuildFrame(FunctionCode, slaveId, address, value, registers, coilBytes),
            _ => ModbusRtu.BuildFrame(FunctionCode, slaveId, address, value, registers, coilBytes),
        };
    }

    private static byte[] ParseCoilBytes(string text)
    {
        string clean = text.Replace(" ", string.Empty).Replace(",", string.Empty)
            .Replace("\t", string.Empty).Replace("0x", string.Empty).Replace("0X", string.Empty);
        if (clean.Length == 0 || (clean.Length & 1) != 0)
            throw new ArgumentException("线圈数据必须是偶数长度的十六进制字节串。");

        return Convert.FromHexString(clean);
    }

    private static ushort[] ParseRegisters(string text)
    {
        string[] parts = text.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var values = new ushort[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!ushort.TryParse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out values[i]))
                throw new ArgumentException($"寄存器值格式无效：{parts[i]}");
        }

        return values;
    }

    private static bool TryParseUInt16(string text, out ushort value)
    {
        string trimmed = text.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ushort.TryParse(
                trimmed.AsSpan(2),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out value);
        }

        return ushort.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static string FormatStatus(ModbusValidationStatus status) => status switch
    {
        ModbusValidationStatus.Valid => "通过",
        ModbusValidationStatus.InvalidCrc => "CRC 错误",
        ModbusValidationStatus.InvalidLength => "长度错误",
        ModbusValidationStatus.ExceptionResponse => "异常响应",
        ModbusValidationStatus.UnknownFunction => "未知功能码",
        _ => status.ToString(),
    };

    private sealed class SessionModbusChannel(SessionManager manager, ushort sessionId) : IModbusChannel
    {
        public async ValueTask WriteAsync(byte[] frame, CancellationToken cancellationToken = default)
        {
            await manager.SendAsync(sessionId, frame, cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask<byte[]> ReadAsync(CancellationToken cancellationToken = default)
        {
            SessionHandle? handle = manager.Find(sessionId);
            if (handle is null)
                throw new KeyNotFoundException($"会话 {sessionId} 不存在或已关闭。");

            Frame response = await handle.Session.ExpectAsync(
                new ExpectOptions { Timeout = TimeSpan.FromSeconds(2) },
                cancellationToken).ConfigureAwait(false);
            return response.Payload.ToArray();
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
