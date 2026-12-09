using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.Core.Protocol;

#pragma warning disable CA5350, CA5351

namespace SerialX.App.ViewModels;

/// <summary>一次计算的全部输出。</summary>
public sealed record ChecksumResult(
    string Crc16Hex,
    string Crc32Hex,
    string Md5Hex,
    string Sha1Hex,
    string Md5Base64,
    string Sha1Base64);

/// <summary>
/// 在线校验计算：CRC16 复用 Core 预设，CRC32/MD5/SHA1 用纯函数实现，
/// 支持 HEX 与 ASCII 两种输入、HEX 与 Base64 两种输出。
/// </summary>
public sealed partial class ChecksumViewModel : ObservableObject
{
    [ObservableProperty] private string _inputText = string.Empty;
    [ObservableProperty] private bool _hexInput;
    [ObservableProperty] private ChecksumResult? _result;
    [ObservableProperty] private string _errorMessage = string.Empty;

    [RelayCommand]
    private void Calculate()
    {
        try
        {
            byte[] bytes = ParseInput(InputText, HexInput);
            Result = Compute(bytes);
            ErrorMessage = string.Empty;
        }
        catch (Exception ex)
        {
            Result = null;
            ErrorMessage = $"计算失败：{ex.Message}";
        }
    }

    public static byte[] ParseInput(string text, bool hexInput)
    {
        if (hexInput)
        {
            string clean = text.Replace(" ", string.Empty).Replace("\t", string.Empty)
                .Replace(",", string.Empty).Replace("0x", string.Empty).Replace("0X", string.Empty);
            if ((clean.Length & 1) != 0)
                throw new FormatException("HEX 字节串长度必须为偶数。");

            var bytes = new byte[clean.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = byte.Parse(clean.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            }

            return bytes;
        }

        return Encoding.ASCII.GetBytes(text);
    }

    public static ChecksumResult Compute(ReadOnlySpan<byte> data)
    {
        ushort crc16 = Crc.Crc16Modbus.Compute(data);
        uint crc32 = Crc32(data);
        byte[] md5 = MD5.HashData(data);
        byte[] sha1 = SHA1.HashData(data);

        return new ChecksumResult(
            Convert.ToHexString([(byte)crc16, (byte)(crc16 >> 8)]),
            crc32.ToString("X8", CultureInfo.InvariantCulture),
            Convert.ToHexString(md5),
            Convert.ToHexString(sha1),
            Convert.ToBase64String(md5),
            Convert.ToBase64String(sha1));
    }

    /// <summary>生成剪贴板文本；field 为结果字段名，all 为全部结果。</summary>
    public string BuildClipboardText(string field)
    {
        ChecksumResult? result = Result;
        if (result is null)
            return string.Empty;

        return field switch
        {
            nameof(ChecksumResult.Crc16Hex) => result.Crc16Hex,
            nameof(ChecksumResult.Crc32Hex) => result.Crc32Hex,
            nameof(ChecksumResult.Md5Hex) => result.Md5Hex,
            nameof(ChecksumResult.Md5Base64) => result.Md5Base64,
            nameof(ChecksumResult.Sha1Hex) => result.Sha1Hex,
            nameof(ChecksumResult.Sha1Base64) => result.Sha1Base64,
            "all" => string.Join('\n',
                $"CRC16-Modbus: {result.Crc16Hex}",
                $"CRC32: {result.Crc32Hex}",
                $"MD5 HEX: {result.Md5Hex}",
                $"MD5 Base64: {result.Md5Base64}",
                $"SHA1 HEX: {result.Sha1Hex}",
                $"SHA1 Base64: {result.Sha1Base64}"),
            _ => string.Empty,
        };
    }

    /// <summary>CRC-32/IEEE 802.3，反射多项式 0xEDB88320。</summary>
    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }
}
