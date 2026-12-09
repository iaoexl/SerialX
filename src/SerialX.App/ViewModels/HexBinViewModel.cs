using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SerialX.App.ViewModels;

public sealed partial class HexBinViewModel : ObservableObject
{
    [ObservableProperty] private string _inputPath = string.Empty;
    [ObservableProperty] private string _outputPath = string.Empty;
    [ObservableProperty] private string _direction = "HEX→BIN";
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isBusy;

    public IReadOnlyList<string> Directions { get; } = ["HEX→BIN", "BIN→HEX"];

    /// <summary>解析 HEX 文本：支持空格分隔、无分隔、0x 前缀；返回字节与非法字符位置。</summary>
    public static bool TryParseHex(string text, out byte[] bytes, out int errorPosition)
    {
        bytes = [];
        errorPosition = -1;
        string cleaned = text.Replace("\r", string.Empty).Replace("\n", string.Empty).Replace(" ", string.Empty);
        cleaned = cleaned.Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase)
                         .Replace("0X", string.Empty, StringComparison.OrdinalIgnoreCase);
        if (cleaned.Length % 2 != 0)
        {
            errorPosition = cleaned.Length - 1;
            return false;
        }

        var parsed = new byte[cleaned.Length / 2];
        for (int i = 0; i < parsed.Length; i++)
        {
            if (!byte.TryParse(cleaned.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out parsed[i]))
            {
                errorPosition = i * 2;
                return false;
            }
        }
        bytes = parsed;
        return true;
    }

    public static string FormatHex(byte[] bytes) =>
        string.Join(' ', bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

    /// <summary>执行文件转换，输出在临时文件写完后再移动到目标，避免半成品。</summary>
    public async Task ConvertAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(InputPath) || string.IsNullOrWhiteSpace(OutputPath))
        {
            StatusMessage = "请选择输入和输出路径。";
            return;
        }

        IsBusy = true;
        string tempPath = OutputPath + ".tmp";
        try
        {
            if (Direction == "HEX→BIN")
            {
                string text = await File.ReadAllTextAsync(InputPath, cancellationToken);
                if (!TryParseHex(text, out byte[] bytes, out int errorPosition))
                {
                    StatusMessage = $"HEX 非法字符位置：{errorPosition}";
                    return;
                }
                await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken);
            }
            else
            {
                byte[] bytes = await File.ReadAllBytesAsync(InputPath, cancellationToken);
                await File.WriteAllTextAsync(tempPath, FormatHex(bytes), cancellationToken);
            }

            File.Move(tempPath, OutputPath, overwrite: true);
            StatusMessage = "转换完成";
        }
        catch (Exception ex)
        {
            StatusMessage = $"转换失败：{ex.Message}";
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
            IsBusy = false;
        }
    }
}
