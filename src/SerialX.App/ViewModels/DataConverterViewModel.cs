using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;

namespace SerialX.App.ViewModels;

public sealed partial class DataConverterViewModel : ObservableObject
{
    [ObservableProperty] private string _hexInput = string.Empty;
    [ObservableProperty] private string _hexOutput = string.Empty;
    [ObservableProperty] private string _asciiInput = string.Empty;
    [ObservableProperty] private string _asciiOutput = string.Empty;
    [ObservableProperty] private string _integerInput = "255";
    [ObservableProperty] private string _integerOutput = string.Empty;
    [ObservableProperty] private IntegerWidth _integerWidth = IntegerWidth.Bits16;
    [ObservableProperty] private bool _integerSigned;
    [ObservableProperty] private int _integerRadix = 16;
    [ObservableProperty] private bool _floatIsDouble;
    [ObservableProperty] private Endianness _floatEndian = Endianness.Little;
    [ObservableProperty] private string _floatInput = "1.5";
    [ObservableProperty] private string _floatOutput = string.Empty;
    [ObservableProperty] private string _base64Input = string.Empty;
    [ObservableProperty] private string _base64Output = string.Empty;
    [ObservableProperty] private string _encodingInput = string.Empty;
    [ObservableProperty] private string _encodingOutput = string.Empty;
    [ObservableProperty] private string _fromEncoding = "UTF-8";
    [ObservableProperty] private string _toEncoding = "UTF-16";
    [ObservableProperty] private string _selectedTextEncoding = "GBK";
    [ObservableProperty] private string _statusMessage = string.Empty;

    public IReadOnlyList<IntegerWidth> IntegerWidths { get; } = Enum.GetValues<IntegerWidth>();

    public IReadOnlyList<int> Radixes { get; } = [2, 10, 16];

    public IReadOnlyList<Endianness> Endiannesses { get; } = Enum.GetValues<Endianness>();

    public IReadOnlyList<string> Encodings { get; } = ["UTF-8", "UTF-16", "UTF-32", "ASCII"];

    public IReadOnlyList<string> TextEncodings { get; } = ["GBK", "UTF-8", "UTF-16", "ASCII"];

    private void Report(Exception ex) => StatusMessage = $"错误：{ex.Message}";

    [RelayCommand]
    private void HexToAscii()
    {
        try
        {
            AsciiOutput = ConversionModels.BytesToText(ConversionModels.ParseHex(HexInput), SelectedTextEncoding);
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    [RelayCommand]
    private void AsciiToHex()
    {
        try
        {
            HexOutput = ConversionModels.ToHex(ConversionModels.TextToBytes(AsciiInput, SelectedTextEncoding));
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    [RelayCommand]
    private void ConvertInteger()
    {
        try
        {
            IntegerOutput = ConversionModels.IntegerToRadix(IntegerInput, IntegerRadix, IntegerWidth, IntegerSigned);
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    [RelayCommand]
    private void FloatToHex()
    {
        try
        {
            FloatOutput = ConversionModels.ToHex(ConversionModels.FloatToBytes(FloatInput, FloatIsDouble, FloatEndian));
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    [RelayCommand]
    private void HexToFloat()
    {
        try
        {
            FloatOutput = ConversionModels.BytesToFloat(ConversionModels.ParseHex(FloatInput), FloatIsDouble, FloatEndian);
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    [RelayCommand]
    private void EncodeBase64()
    {
        try
        {
            Base64Output = ConversionModels.Base64Encode(ConversionModels.ParseHex(Base64Input));
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    [RelayCommand]
    private void DecodeBase64()
    {
        try
        {
            Base64Output = ConversionModels.ToHex(ConversionModels.Base64Decode(Base64Input));
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    [RelayCommand]
    private void ConvertTextEncoding()
    {
        try
        {
            EncodingOutput = ConversionModels.ConvertEncoding(
                Encoding.GetEncoding(FromEncoding).GetBytes(EncodingInput), FromEncoding, ToEncoding);
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }
}
