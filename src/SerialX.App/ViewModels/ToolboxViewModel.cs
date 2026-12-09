using CommunityToolkit.Mvvm.ComponentModel;
using SerialX.App;

namespace SerialX.App.ViewModels;

public sealed partial class ToolboxViewModel : ObservableObject
{
    [ObservableProperty] private int _selectedIndex;

    public DataConverterViewModel DataConverter { get; } = new();

    public CrcViewModel Crc { get; } = new();

    public FrameStatsViewModel FrameStats { get; } = new();

    public GsmTestViewModel Gsm { get; private set; }

    public DataForwardViewModel DataForward { get; private set; }

    public ReplayViewModel Replay { get; } = new();

    public ScriptViewModel Script { get; } = new();

    public ValidateViewModel Validate { get; private set; }

    public ModbusViewModel Modbus { get; private set; }

    public WaveformViewModel Waveform { get; } = new();

    public ChecksumViewModel Checksum { get; } = new();

    public RulesViewModel Rules { get; private set; } = new();

    public QuickCommandViewModel QuickCommands { get; private set; }

    public AsciiTableViewModel AsciiTable { get; } = new();

    public BatchSendViewModel BatchSend { get; private set; }

    public SendHistoryViewModel SendHistory { get; private set; }

    public HexBinViewModel HexBin { get; } = new();

    public Jt808ViewModel Jt808 { get; private set; }

    public GpsViewModel Gps { get; private set; }

    public IspViewModel Isp { get; private set; }

    public ToolboxViewModel()
    {
        var placeholder = new SessionManager(_ => { }, _ => { });
        Gsm = new GsmTestViewModel(placeholder);
        DataForward = new DataForwardViewModel(placeholder);
        Validate = new ValidateViewModel(placeholder);
        Modbus = new ModbusViewModel(placeholder);
        QuickCommands = new QuickCommandViewModel(placeholder);
        BatchSend = new BatchSendViewModel(placeholder);
        SendHistory = new SendHistoryViewModel(placeholder);
        Jt808 = new Jt808ViewModel(placeholder);
        Gps = new GpsViewModel(placeholder);
        Isp = new IspViewModel(placeholder);
    }

    /// <summary>由主窗口在会话管理器就绪后接线；避免改动 MainWindowViewModel 之外的数据源。</summary>
    public void AttachSessionManager(SessionManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);
        Gsm = new GsmTestViewModel(manager);
        DataForward = new DataForwardViewModel(manager);
        Validate = new ValidateViewModel(manager);
        Modbus = new ModbusViewModel(manager);
        QuickCommands = new QuickCommandViewModel(manager);
        BatchSend = new BatchSendViewModel(manager);
        SendHistory = new SendHistoryViewModel(manager);
        Jt808 = new Jt808ViewModel(manager);
        Gps = new GpsViewModel(manager);
        Isp = new IspViewModel(manager);
        OnPropertyChanged(nameof(Gsm));
        OnPropertyChanged(nameof(DataForward));
        OnPropertyChanged(nameof(Validate));
        OnPropertyChanged(nameof(Modbus));
        OnPropertyChanged(nameof(QuickCommands));
        OnPropertyChanged(nameof(BatchSend));
        OnPropertyChanged(nameof(SendHistory));
        OnPropertyChanged(nameof(Jt808));
        OnPropertyChanged(nameof(Gps));
        OnPropertyChanged(nameof(Isp));
    }

    /// <summary>规则引擎需要同时拿到会话管理器与时间轴，由视图挂载时接线。</summary>
    public void AttachTimeline(SessionManager manager, TimelineViewModel timeline)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(timeline);
        Rules = new RulesViewModel();
        Rules.Attach(manager, timeline);
        OnPropertyChanged(nameof(Rules));
    }

    public IReadOnlyList<string> Tabs { get; } =
        ["数据转换", "CRC", "校验计算", "帧统计", "波形", "数据透传", "GSM 测试", "抓包回放", "脚本", "协议校验", "ModBus 指令", "规则引擎",
         "快捷指令", "ASCII 码表", "批量发送", "历史发送", "HEX/BIN 转换",
         "JT808 终端", "GPS调试", "ISP 烧写"];
}
