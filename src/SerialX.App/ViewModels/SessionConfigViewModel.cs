using System.Globalization;
using System.IO.Ports;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;
using SerialX.Core.Framing;
using SerialX.Core.Transport;

namespace SerialX.App.ViewModels;

/// <summary>左侧会话配置面板。绑定到当前选中标签的配置副本，打开会话时创建运行时对象。</summary>
public sealed partial class SessionConfigViewModel : ObservableObject
{
    private readonly SessionManager _manager;
    private bool _syncingBaudRate;
    private bool _syncingConfig;
    private ConnectionKind _lastKind = ConnectionKind.Loopback;
    private MqttServerType _lastMqttServerType = MqttServerType.Mqtt;

    [ObservableProperty]
    private ConnectionKind _kind = ConnectionKind.Loopback;

    [ObservableProperty]
    private string _name = "新会话";

    [ObservableProperty]
    private string _port = "COM3";

    [ObservableProperty]
    private int _baudRate = 115200;

    [ObservableProperty]
    private string _baudRateText = "115200";

    [ObservableProperty]
    private int _dataBits = 8;

    [ObservableProperty]
    private Parity _parity = Parity.None;

    [ObservableProperty]
    private StopBits _stopBits = StopBits.One;

    [ObservableProperty]
    private Handshake _handshake = Handshake.None;

    [ObservableProperty]
    private string _host = "127.0.0.1";

    [ObservableProperty]
    private int _portNumber = 9000;

    [ObservableProperty]
    private int _remotePort = 9001;

    [ObservableProperty]
    private string _bindInterface = string.Empty;

    [ObservableProperty]
    private string _bindAddress = "0.0.0.0";

    [ObservableProperty]
    private int _maxClients = 4;

    [ObservableProperty]
    private int _heartbeatTimeoutMinutes = 720;

    [ObservableProperty]
    private bool _suppressConnectPrompt;

    [ObservableProperty]
    private string _mqttPublishTopic = "serialx/tx";

    [ObservableProperty]
    private string _mqttSubscribeTopic = "serialx/rx";

    [ObservableProperty]
    private string _mqttClientId = string.Empty;

    [ObservableProperty]
    private string _mqttUserName = string.Empty;

    [ObservableProperty]
    private string _mqttPassword = string.Empty;

    [ObservableProperty]
    private int _mqttQos = 1;

    [ObservableProperty]
    private int? _mqttPublishQos;

    [ObservableProperty]
    private string _mqttServerTypeText = "mqtt://";

    [ObservableProperty]
    private string _mqttWebSocketPath = "/";

    [ObservableProperty]
    private bool _enableBroadcast;

    [ObservableProperty]
    private int _readTimeoutMs = 200;

    [ObservableProperty]
    private FramerKind _framerKind = FramerKind.Idle;

    [ObservableProperty]
    private int _gapMs = 20;

    [ObservableProperty]
    private int _frameLength = 16;

    [ObservableProperty]
    private string _delimiterHex = "0D0A";

    [ObservableProperty]
    private int _maxFrame = 8192;

    [ObservableProperty] private string _lengthHeaderHex = "0000";
    [ObservableProperty] private int _lengthOffset = 4;
    [ObservableProperty] private int _lengthSize = 2;
    [ObservableProperty] private bool _lengthBigEndian = true;
    [ObservableProperty] private bool _lengthIncludesHeader = true;

    [ObservableProperty] private bool _reconnectEnabled = true;
    [ObservableProperty] private int _reconnectMaxAttempts;
    [ObservableProperty] private int _reconnectDelayMs = 1000;
    [ObservableProperty] private int _connectTimeoutMs = 5000;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private ushort? _currentSessionId;

    public SessionConfigViewModel(SessionManager manager)
    {
        _manager = manager;
        manager.SessionsChanged += (_, _) =>
        {
            if (CurrentSessionId is { } id && manager.Find(id) is null)
            {
                CurrentSessionId = null;
                StatusMessage = "当前会话已关闭";
            }
        };
    }

    /// <summary>把左侧配置面板切换为某个已创建会话的配置副本。</summary>
    public void Load(SessionConfigModel config, ushort? sessionId = null)
    {
        ArgumentNullException.ThrowIfNull(config);

        CurrentSessionId = sessionId;
        CloseSessionCommand.NotifyCanExecuteChanged();
        _syncingConfig = true;
        _lastKind = config.Kind;
        _lastMqttServerType = config.MqttServerType;
        _syncingBaudRate = true;
        Kind = config.Kind;
        Name = config.Name;
        Port = config.Port;
        BaudRate = config.BaudRate;
        BaudRateText = config.BaudRate.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _syncingBaudRate = false;
        DataBits = config.DataBits;
        Parity = config.Parity;
        StopBits = config.StopBits;
        Handshake = config.Handshake;
        Host = config.Host;
        PortNumber = config.PortNumber;
        RemotePort = config.RemotePort;
        BindInterface = config.BindInterface;
        BindAddress = config.BindAddress;
        MaxClients = config.MaxClients;
        HeartbeatTimeoutMinutes = config.HeartbeatTimeoutMinutes;
        SuppressConnectPrompt = config.SuppressConnectPrompt;
        MqttPublishTopic = config.MqttPublishTopic;
        MqttSubscribeTopic = config.MqttSubscribeTopic;
        MqttClientId = config.MqttClientId;
        MqttUserName = config.MqttUserName;
        MqttPassword = config.MqttPassword;
        MqttQos = config.MqttQos;
        MqttPublishQos = config.MqttPublishQos;
        MqttServerTypeText = config.MqttServerType.Scheme();
        MqttWebSocketPath = string.IsNullOrWhiteSpace(config.MqttWebSocketPath) ? "/" : config.MqttWebSocketPath;
        EnableBroadcast = config.EnableBroadcast;
        ReadTimeoutMs = config.ReadTimeoutMs;
        FramerKind = config.FramerKind;
        GapMs = config.GapMs;
        FrameLength = config.FrameLength;
        DelimiterHex = config.DelimiterHex;
        MaxFrame = config.MaxFrame;
        LengthHeaderHex = config.LengthHeaderHex;
        LengthOffset = config.LengthOffset;
        LengthSize = config.LengthSize;
        LengthBigEndian = config.LengthBigEndian;
        LengthIncludesHeader = config.LengthIncludesHeader;
        ReconnectEnabled = config.ReconnectEnabled;
        ReconnectMaxAttempts = config.ReconnectMaxAttempts;
        ReconnectDelayMs = config.ReconnectDelayMs;
        ConnectTimeoutMs = config.ConnectTimeoutMs;
        StatusMessage = $"已切换到会话 {config.Name}";
        _syncingConfig = false;
        OnPropertyChanged(nameof(IsMqttWebSocket));
    }

    public IReadOnlyList<ConnectionKind> ConnectionKinds { get; } = Enum.GetValues<ConnectionKind>();

    public IReadOnlyList<Parity> Parities { get; } = Enum.GetValues<Parity>();

    public IReadOnlyList<StopBits> StopBitsValues { get; } = Enum.GetValues<StopBits>();

    public IReadOnlyList<Handshake> Handshakes { get; } = Enum.GetValues<Handshake>();

    public IReadOnlyList<int> BaudRates { get; } =
        [110, 300, 600, 1200, 2400, 4800, 7200, 9000, 9600, 14400, 19200, 28800, 38400, 57600, 115200, 230400, 460800, 921600];

    public IReadOnlyList<FramerKind> FramerKinds { get; } = Enum.GetValues<FramerKind>();

    public bool IsSerial => Kind == ConnectionKind.Serial;

    public bool IsTcpClient => Kind == ConnectionKind.TcpClient;

    public bool IsTcpServer => Kind == ConnectionKind.TcpServer;

    public bool IsUdp => Kind == ConnectionKind.Udp;

    public bool IsMqtt => Kind == ConnectionKind.Mqtt;

    public bool IsNetwork => IsTcpClient || IsTcpServer || IsUdp || IsMqtt;

    public bool ShowRemoteHost => IsTcpClient || IsUdp || IsMqtt;

    public bool ShowLocalBindAddress => IsTcpServer || IsUdp;

    public IReadOnlyList<MqttQosOption> MqttQosValues { get; } = MqttQosOption.Options;

    public MqttQosOption SelectedMqttQosOption
    {
        get => MqttQosOption.FromValue(MqttQos);
        set => MqttQos = value.Value;
    }

    partial void OnMqttQosChanged(int value) => OnPropertyChanged(nameof(SelectedMqttQosOption));

    public IReadOnlyList<string> MqttServerTypes { get; } = ["mqtt://", "mqtts://", "ws://", "wss://"];

    public MqttServerType SelectedMqttServerType => ParseMqttServerType(MqttServerTypeText);

    public bool IsMqttWebSocket => IsMqtt && SelectedMqttServerType.IsWebSocket();

    private static MqttServerType ParseMqttServerType(string value) => value switch
    {
        "mqtts://" => MqttServerType.Mqtts,
        "ws://" => MqttServerType.Ws,
        "wss://" => MqttServerType.Wss,
        _ => MqttServerType.Mqtt,
    };

    partial void OnMqttServerTypeTextChanged(string value)
    {
        MqttServerType selected = ParseMqttServerType(value);
        if (!_syncingConfig && IsMqtt && PortNumber == _lastMqttServerType.DefaultPort())
            PortNumber = selected.DefaultPort();
        _lastMqttServerType = selected;
        OnPropertyChanged(nameof(SelectedMqttServerType));
        OnPropertyChanged(nameof(IsMqttWebSocket));
    }

    public string RemoteHostLabel => Kind switch
    {
        ConnectionKind.Udp => "远端主机 IP",
        ConnectionKind.Mqtt => "Broker 地址",
        _ => "远程主机 IP",
    };

    public string LocalAddressLabel => IsTcpServer ? "本地监听 IP" : "本地绑定 IP";

    public string PortLabel => Kind switch
    {
        ConnectionKind.TcpClient => "远程端口",
        ConnectionKind.TcpServer => "本地监听端口",
        ConnectionKind.Udp => "本地端口",
        ConnectionKind.Mqtt => "Broker 端口",
        _ => "端口",
    };

    /// <summary>空值表示自动选择本地主机地址；非空值表示指定网卡名或本机 IP。</summary>
    public bool BindInterfaceAuto
    {
        get => string.IsNullOrWhiteSpace(BindInterface);
        set
        {
            if (value)
            {
                BindInterface = string.Empty;
            }
            else if (string.IsNullOrWhiteSpace(BindInterface))
            {
                BindInterface = "127.0.0.1";
            }

            OnPropertyChanged();
        }
    }

    partial void OnBindInterfaceChanged(string value) => OnPropertyChanged(nameof(BindInterfaceAuto));

    public bool IsIdleFramer => FramerKind == FramerKind.Idle;

    public bool IsFixedFramer => FramerKind == FramerKind.FixedLength;

    public bool IsDelimiterFramer => FramerKind == FramerKind.Delimiter;

    public bool IsLengthFieldFramer => FramerKind == FramerKind.LengthField;

    partial void OnBaudRateChanged(int value)
    {
        if (_syncingBaudRate)
            return;

        _syncingBaudRate = true;
        BaudRateText = value.ToString(CultureInfo.InvariantCulture);
        _syncingBaudRate = false;
    }

    partial void OnBaudRateTextChanged(string value)
    {
        if (_syncingBaudRate)
            return;
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int baud) || baud <= 0)
            return;

        _syncingBaudRate = true;
        BaudRate = baud;
        _syncingBaudRate = false;
    }

    partial void OnFramerKindChanged(FramerKind value)
    {
        OnPropertyChanged(nameof(IsIdleFramer));
        OnPropertyChanged(nameof(IsFixedFramer));
        OnPropertyChanged(nameof(IsDelimiterFramer));
        OnPropertyChanged(nameof(IsLengthFieldFramer));
    }

    partial void OnKindChanged(ConnectionKind value)
    {
        if (value == ConnectionKind.Mqtt && _lastKind != ConnectionKind.Mqtt)
        {
            PortNumber = SelectedMqttServerType.DefaultPort();
        }
        else if (_lastKind == ConnectionKind.Mqtt && value != ConnectionKind.Mqtt && PortNumber == SelectedMqttServerType.DefaultPort())
        {
            PortNumber = 9000;
        }
        _lastKind = value;

        OnPropertyChanged(nameof(IsSerial));
        OnPropertyChanged(nameof(IsTcpClient));
        OnPropertyChanged(nameof(IsTcpServer));
        OnPropertyChanged(nameof(IsUdp));
        OnPropertyChanged(nameof(IsMqtt));
        OnPropertyChanged(nameof(IsNetwork));
        OnPropertyChanged(nameof(ShowRemoteHost));
        OnPropertyChanged(nameof(ShowLocalBindAddress));
        OnPropertyChanged(nameof(RemoteHostLabel));
        OnPropertyChanged(nameof(LocalAddressLabel));
        OnPropertyChanged(nameof(PortLabel));
        OnPropertyChanged(nameof(IsMqttWebSocket));
    }

    public SessionConfigModel BuildConfig() => new()
    {
        Kind = Kind,
        Name = string.IsNullOrWhiteSpace(Name) ? Kind.ToString() : Name,
        Port = Port,
        BaudRate = BaudRate,
        DataBits = DataBits,
        Parity = Parity,
        StopBits = StopBits,
        Handshake = Handshake,
        Host = Host,
        PortNumber = PortNumber,
        RemotePort = RemotePort,
        BindInterface = BindInterface,
        BindAddress = BindAddress,
        MaxClients = MaxClients,
        HeartbeatTimeoutMinutes = HeartbeatTimeoutMinutes,
        SuppressConnectPrompt = SuppressConnectPrompt,
        MqttPublishTopic = MqttPublishTopic,
        MqttSubscribeTopic = MqttSubscribeTopic,
        MqttClientId = MqttClientId,
        MqttUserName = MqttUserName,
        MqttPassword = MqttPassword,
        MqttQos = MqttQos,
        MqttPublishQos = MqttPublishQos,
        MqttServerType = SelectedMqttServerType,
        MqttWebSocketPath = string.IsNullOrWhiteSpace(MqttWebSocketPath) ? "/" : MqttWebSocketPath,
        EnableBroadcast = EnableBroadcast,
        ReadTimeoutMs = ReadTimeoutMs,
        FramerKind = FramerKind,
        GapMs = GapMs,
        FrameLength = FrameLength,
        DelimiterHex = DelimiterHex,
        MaxFrame = MaxFrame,
        LengthHeaderHex = LengthHeaderHex,
        LengthOffset = LengthOffset,
        LengthSize = LengthSize,
        LengthBigEndian = LengthBigEndian,
        LengthIncludesHeader = LengthIncludesHeader,
        ReconnectEnabled = ReconnectEnabled,
        ReconnectMaxAttempts = ReconnectMaxAttempts,
        ReconnectDelayMs = ReconnectDelayMs,
        ConnectTimeoutMs = ConnectTimeoutMs,
    };

    public bool CanCloseSession => CurrentSessionId is { } id && _manager.Find(id) is { } handle && handle.State != TransportState.Closed;

    [RelayCommand(CanExecute = nameof(CanCloseSession))]
    private async Task CloseSession(CancellationToken cancellationToken)
    {
        if (CurrentSessionId is not { } id)
            return;

        try
        {
            await _manager.CloseSessionAsync(id);
            StatusMessage = $"已关闭会话 {id}（标签与配置已保留，可修改后重新打开）";
        }
        catch (Exception ex)
        {
            StatusMessage = $"关闭失败：{ex.Message}";
        }
        finally
        {
            CloseSessionCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private async Task OpenSession(CancellationToken cancellationToken)
    {
        try
        {
            SessionHandle handle = CurrentSessionId is { } existingId
                && _manager.Find(existingId) is { } existing
                && existing.State == TransportState.Closed
                ? await _manager.ReopenAsync(existingId, BuildConfig(), cancellationToken)
                : await _manager.CreateAsync(BuildConfig(), cancellationToken);
            CurrentSessionId = handle.Id;
            StatusMessage = $"已打开会话 {handle.Id}:{handle.Name}";
            CloseSessionCommand.NotifyCanExecuteChanged();
        }
        catch (Exception ex)
        {
            StatusMessage = SuppressConnectPrompt
                ? "连接失败（已省略详细信息）"
                : $"打开失败：{ex.Message}";
        }
    }
}
