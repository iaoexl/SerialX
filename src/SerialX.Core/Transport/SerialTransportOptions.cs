using System.IO.Ports;

namespace SerialX.Core.Transport;

/// <summary>
/// 串口传输参数。创建后不变；合法性在 <see cref="SerialTransport.OpenAsync"/> 时校验。
/// </summary>
public sealed record SerialTransportOptions
{
    /// <summary>端口名，如 <c>COM3</c> 或 <c>/dev/ttyUSB0</c>。</summary>
    public required string Port { get; init; }

    /// <summary>波特率，110..4000000，默认 115200。</summary>
    public int BaudRate { get; init; } = 115200;

    /// <summary>数据位，5..8，默认 8。</summary>
    public int DataBits { get; init; } = 8;

    /// <summary>校验位，默认无校验。</summary>
    public Parity Parity { get; init; } = Parity.None;

    /// <summary>停止位，默认 1 位。</summary>
    public StopBits StopBits { get; init; } = StopBits.One;

    /// <summary>流控，默认无。</summary>
    public Handshake Handshake { get; init; } = Handshake.None;

    /// <summary>读超时（毫秒）。超时后 ReadAsync 返回 0，不视为错误。默认 200。</summary>
    public int ReadTimeoutMs { get; init; } = 200;

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Port))
        {
            throw new ArgumentException("端口名不能为空。", nameof(Port));
        }

        if (BaudRate is < 110 or > 4_000_000)
        {
            throw new ArgumentOutOfRangeException(nameof(BaudRate), BaudRate, "波特率必须在 110..4000000 之间。");
        }

        if (DataBits is < 5 or > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(DataBits), DataBits, "数据位必须在 5..8 之间。");
        }

        if (ReadTimeoutMs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ReadTimeoutMs), ReadTimeoutMs, "读超时必须为正数。");
        }
    }

    internal string BuildDescription() =>
        $"{Port} {BaudRate} {DataBits}{ParityCode(Parity)}{StopCode(StopBits)}";

    private static char ParityCode(Parity parity) => parity switch
    {
        Parity.None => 'N',
        Parity.Odd => 'O',
        Parity.Even => 'E',
        Parity.Mark => 'M',
        Parity.Space => 'S',
        _ => '?',
    };

    private static string StopCode(StopBits stopBits) => stopBits switch
    {
        StopBits.One => "1",
        StopBits.OnePointFive => "1.5",
        StopBits.Two => "2",
        _ => "?",
    };
}
