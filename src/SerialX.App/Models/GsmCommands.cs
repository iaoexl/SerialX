using System.Globalization;
using System.Text;

namespace SerialX.App.Models;

/// <summary>
/// GSM AT 指令与 SMS PDU 构造。纯函数，不依赖具体传输；结果交给会话发送。
/// </summary>
public sealed record AtCommandTemplate(string Name, string Command, string Help);

public static class GsmCommands
{
    public static IReadOnlyList<AtCommandTemplate> TextCommands { get; } =
    [
        new("AT测试", "AT\r\n", "发送 AT 握手，模块应返回 OK；用于确认串口与模块通信正常。"),
        new("SIM卡状态", "AT+CPIN?\r\n", "查询 SIM 卡状态；返回 READY 表示已就绪。"),
        new("开启指令回显", "ATE1\r\n", "开启命令回显，便于在接收区看到发送内容。"),
        new("关闭指令回显", "ATE0\r\n", "关闭命令回显，适合脚本解析响应。"),
        new("开启来电显示", "AT+CLIP=1\r\n", "开启来电号码显示。"),
        new("关闭来电显示", "AT+CLIP=0\r\n", "关闭来电号码显示。"),
        new("拨打电话", "ATD{phone};\r\n", "拨打号码输入框中的号码，分号表示语音呼叫。"),
        new("挂断电话", "ATH\r\n", "挂断当前通话。"),
        new("接听电话", "ATA\r\n", "接听当前来电。"),
        new("重拨电话", "ATDL\r\n", "重拨最后一次呼叫号码。"),
        new("发送短信", "{sms}", "根据下方短信设置生成文本或 PDU 短信并发送。"),
        new("读取短信", "AT+CMGR=1\r\n", "读取第 1 条短信。"),
        new("删除全部短信", "AT+CMGD=1,4\r\n", "删除模块中的全部短信。"),
        new("读取全部短信", "AT+CMGL=\"ALL\"\r\n", "列出模块中的全部短信。"),
        new("查询厂家标识", "AT+GMI\r\n", "查询模块厂家标识。"),
        new("查询模块标识", "AT+CGMI\r\n", "点击发送命令 AT+CGMI 查询模块标识；常见响应后跟 OK。"),
        new("查询模块IMEI", "AT+CGSN\r\n", "查询模块 IMEI。"),
        new("查询模块IMSI", "AT+CIMI\r\n", "查询 SIM 卡 IMSI。"),
        new("查询SIM卡版本", "AT+CCID\r\n", "查询 SIM 卡 ICCID/版本信息。"),
        new("查询本号码", "AT+CNUM\r\n", "查询本机号码。"),
        new("查询模块版本", "AT+CGMR\r\n", "查询模块固件版本。"),
        new("查询运营商", "AT+COPS?\r\n", "查询当前注册运营商。"),
        new("查询信号强度", "AT+CSQ\r\n", "查询信号质量，返回信号与误码率等级。"),
        new("查询网络注册状态", "AT+CREG?\r\n", "查询网络注册状态。"),
    ];

    /// <summary>
    /// 构造文本模式发送指令：AT+CMGS="号码"&lt;CR&gt;文本&lt;CTRL-Z&gt;。
    /// </summary>
    public static string BuildTextSms(string phoneNumber, string text)
    {
        ArgumentNullException.ThrowIfNull(phoneNumber);
        ArgumentNullException.ThrowIfNull(text);
        return $"AT+CMGS=\"{phoneNumber}\"\r{text}\u001A";
    }

    /// <summary>
    /// 构造 PDU 模式短信（UCS-2，无 SMSC，提交类型 0x01）。
    /// 返回 CP 数据长度（PDU 去掉首字节 SMSC 长度后的字节数）与完整 PDU 十六进制。
    /// </summary>
    public static (int CpLength, string PduHex) BuildUcs2Pdu(string phoneNumber, string text)
    {
        ArgumentNullException.ThrowIfNull(phoneNumber);
        ArgumentNullException.ThrowIfNull(text);

        string called = SwapDialDigits(phoneNumber);
        byte[] userData = Encoding.BigEndianUnicode.GetBytes(text);
        if (userData.Length > 140)
        {
            throw new ArgumentException("UCS-2 短信正文不得超过 70 个字符（140 字节）。", nameof(text));
        }

        var pdu = new List<byte>
        {
            0x00,                                   // SMSC：使用默认值
            0x01,                                   // PDU 类型：提交
            0x00,                                   // 消息参考号
            (byte)called.Length,                    // 目标号码长度（BCD 位数）
            0x91,                                   // 号码类型：国际
        };
        pdu.AddRange(ParseBcdDigits(called));
        pdu.Add(0x00);                              // 协议标识
        pdu.Add(0x08);                              // UCS-2 编码
        pdu.Add(0xFF);                              // 有效期：最大
        pdu.Add((byte)userData.Length);             // 用户数据长度（字节）
        pdu.AddRange(userData);

        int cpLength = pdu.Count - 1;
        return (cpLength, ToHex(pdu));
    }

    private static string SwapDialDigits(string phone)
    {
        string digits = new(phone.Where(char.IsDigit).ToArray());
        if (digits.Length == 0)
        {
            throw new ArgumentException("手机号码必须包含数字。", nameof(phone));
        }

        if (digits.Length % 2 != 0)
        {
            digits += "F";
        }

        var sb = new StringBuilder(digits.Length);
        for (int i = 0; i < digits.Length; i += 2)
        {
            sb.Append(digits[i + 1]).Append(digits[i]);
        }

        return sb.ToString();
    }

    private static byte[] ParseBcdDigits(string swapped)
    {
        var bytes = new byte[swapped.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = byte.Parse(swapped.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        return bytes;
    }

    private static string ToHex(IEnumerable<byte> bytes) =>
        string.Concat(bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
}
