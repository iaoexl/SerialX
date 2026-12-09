using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;
using SerialX.Core.Protocol;

namespace SerialX.App.ViewModels;

public sealed partial class CrcViewModel : ObservableObject
{
    public IReadOnlyList<string> Presets { get; } =
        ["CRC-16/Modbus", "CRC-16/CCITT-False", "Add8", "Xor8", "自定义"];

    [ObservableProperty] private string _selectedPreset = "CRC-16/Modbus";
    [ObservableProperty] private bool _inputIsHex = true;
    [ObservableProperty] private string _input = string.Empty;
    [ObservableProperty] private string _outputHex = string.Empty;
    [ObservableProperty] private string _outputBytesBigEndian = string.Empty;
    [ObservableProperty] private string _outputBytesLittleEndian = string.Empty;
    [ObservableProperty] private string _outputDecimal = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;

    [ObservableProperty] private string _polynomial = "8005";
    [ObservableProperty] private string _initialValue = "FFFF";
    [ObservableProperty] private bool _reflectInput = true;
    [ObservableProperty] private bool _reflectOutput = true;
    [ObservableProperty] private string _xorOut = "0000";

    public bool IsCustom => SelectedPreset == "自定义";

    partial void OnSelectedPresetChanged(string value) => OnPropertyChanged(nameof(IsCustom));

    [RelayCommand]
    private void Compute()
    {
        try
        {
            byte[] data = InputIsHex ? ConversionModels.ParseHex(Input) : System.Text.Encoding.ASCII.GetBytes(Input);

            if (SelectedPreset is "Add8")
            {
                byte value = Crc.Add8(data);
                OutputHex = value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture);
                OutputBytesBigEndian = OutputHex;
                OutputBytesLittleEndian = OutputHex;
                OutputDecimal = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            else if (SelectedPreset is "Xor8")
            {
                byte value = Crc.Xor8(data);
                OutputHex = value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture);
                OutputBytesBigEndian = OutputHex;
                OutputBytesLittleEndian = OutputHex;
                OutputDecimal = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                Crc crc = SelectedPreset switch
                {
                    "CRC-16/Modbus" => Crc.Crc16Modbus,
                    "CRC-16/CCITT-False" => Crc.Crc16CcittFalse,
                    "自定义" => new Crc(new CrcParameters(
                        ParseHex16(Polynomial, "多项式"),
                        ParseHex16(InitialValue, "初值"),
                        ReflectInput,
                        ReflectOutput,
                        ParseHex16(XorOut, "异或输出"))),
                    _ => throw new InvalidOperationException($"未知预置：{SelectedPreset}"),
                };

                ushort result = crc.Compute(data);
                OutputHex = result.ToString("X4", System.Globalization.CultureInfo.InvariantCulture);
                OutputBytesBigEndian = $"{(byte)(result >> 8):X2} {(byte)result:X2}";
                OutputBytesLittleEndian = $"{(byte)result:X2} {(byte)(result >> 8):X2}";
                OutputDecimal = result.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            OutputHex = string.Empty;
            OutputDecimal = string.Empty;
            StatusMessage = $"错误：{ex.Message}";
        }
    }

    private static ushort ParseHex16(string text, string fieldName)
    {
        string cleaned = text.Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        if (!ushort.TryParse(cleaned, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out ushort value))
        {
            throw new FormatException($"{fieldName} 必须是 16 位十六进制值。");
        }

        return value;
    }
}
