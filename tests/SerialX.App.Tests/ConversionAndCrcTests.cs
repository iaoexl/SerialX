using System.Text;
using SerialX.App.Models;
using SerialX.App.ViewModels;
using SerialX.Core.Protocol;
using Xunit;

namespace SerialX.App.Tests;

public sealed class ConversionAndCrcTests
{
    [Fact]
    public void HexRoundTrip_WithSpacesAndPrefix()
    {
        byte[] bytes = ConversionModels.ParseHex("DE AD BE EF 0x42");
        Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x42 }, bytes);
        Assert.Equal("DE AD BE EF 42", ConversionModels.ToHex(bytes));
    }

    [Theory]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("GG")]
    public void ParseHex_InvalidInput_Throws(string input)
    {
        Assert.Throws<FormatException>(() => ConversionModels.ParseHex(input));
    }

    [Fact]
    public void AsciiAndBase64_RoundTripWithStandardApis()
    {
        const string text = "Hello, SerialX!";
        byte[] ascii = ConversionModels.AsciiToBytes(text);
        Assert.Equal(text, ConversionModels.BytesToAscii(ascii));

        string base64 = ConversionModels.Base64Encode(ascii);
        Assert.Equal(Convert.ToBase64String(Encoding.ASCII.GetBytes(text)), base64);
        Assert.Equal(ascii, ConversionModels.Base64Decode(base64));
    }

    [Fact]
    public void HexAscii_ChineseRoundTripUsesGbk()
    {
        const string text = "txt中文测试";
        const string hex = "74 78 74 D6 D0 CE C4 B2 E2 CA D4";

        Assert.Equal(hex, ConversionModels.ToHex(ConversionModels.TextToBytes(text, "GBK")));
        Assert.Equal(text, ConversionModels.BytesToText(ConversionModels.ParseHex(hex), "GBK"));
        Assert.Equal(text, ConversionModels.BytesToAscii(ConversionModels.ParseHex(hex)));

        var vm = new DataConverterViewModel { SelectedTextEncoding = "GBK", HexInput = hex };
        vm.HexToAsciiCommand.Execute(null);
        Assert.Equal(text, vm.AsciiOutput);
    }

    [Theory]
    [InlineData("255", 16, IntegerWidth.Bits16, false, "00FF")]
    [InlineData("255", 10, IntegerWidth.Bits16, false, "255")]
    [InlineData("255", 2, IntegerWidth.Bits8, false, "11111111")]
    [InlineData("-1", 10, IntegerWidth.Bits8, true, "-1")]
    public void IntegerToRadix_MatchesExpected(string input, int radix, IntegerWidth width, bool isSigned, string expected)
    {
        Assert.Equal(expected, ConversionModels.IntegerToRadix(input, radix, width, isSigned));
    }

    [Fact]
    public void IntegerBytes_BigAndLittleEndian()
    {
        byte[] little = ConversionModels.IntegerToBytes("4660", IntegerWidth.Bits16, false, Endianness.Little);
        Assert.Equal(new byte[] { 0x34, 0x12 }, little);
        Assert.Equal("4660", ConversionModels.BytesToInteger(little, IntegerWidth.Bits16, false, Endianness.Little));

        byte[] big = ConversionModels.IntegerToBytes("4660", IntegerWidth.Bits16, false, Endianness.Big);
        Assert.Equal(new byte[] { 0x12, 0x34 }, big);
        Assert.Equal("4660", ConversionModels.BytesToInteger(big, IntegerWidth.Bits16, false, Endianness.Big));
    }

    [Fact]
    public void FloatBytes_MatchBitConverter()
    {
        byte[] little = ConversionModels.FloatToBytes("1.5", false, Endianness.Little);
        Assert.Equal(BitConverter.GetBytes(1.5f), little);
        Assert.Equal("1.5", ConversionModels.BytesToFloat(little, false, Endianness.Little));

        byte[] big = ConversionModels.FloatToBytes("1.5", true, Endianness.Big);
        Assert.Equal(BitConverter.GetBytes(1.5d).Reverse().ToArray(), big);
        Assert.Equal("1.5", ConversionModels.BytesToFloat(big, true, Endianness.Big));
    }

    [Theory]
    [InlineData("CRC-16/Modbus", "01 03 00 00 00 01", "0A84")]
    [InlineData("CRC-16/CCITT-False", "31 32 33 34 35 36 37 38 39", "29B1")]
    public void CrcPresets_MatchReference(string preset, string inputHex, string expected)
    {
        CrcViewModel vm = new()
        {
            SelectedPreset = preset,
            InputIsHex = true,
            Input = inputHex,
        };

        vm.ComputeCommand.Execute(null);

        Assert.Equal(expected, vm.OutputHex);
        Assert.NotEmpty(vm.OutputBytesBigEndian);
        Assert.NotEmpty(vm.OutputBytesLittleEndian);
    }

    [Fact]
    public void CrcCustomParameters_MatchModbusWithEquivalentParameters()
    {
        CrcViewModel vm = new()
        {
            SelectedPreset = "自定义",
            InputIsHex = true,
            Input = "01 03 00 00 00 01",
            Polynomial = "8005",
            InitialValue = "FFFF",
            ReflectInput = true,
            ReflectOutput = true,
            XorOut = "0000",
        };

        vm.ComputeCommand.Execute(null);

        Assert.Equal("0A84", vm.OutputHex);
        Assert.Equal(Crc.Crc16Modbus.Compute(ConversionModels.ParseHex("01 03 00 00 00 01"))
            .ToString("X4", System.Globalization.CultureInfo.InvariantCulture), vm.OutputHex);
    }

    [Fact]
    public void CrcAdd8AndXor8_MatchManualCalculation()
    {
        byte[] data = ConversionModels.ParseHex("01 02 03");

        CrcViewModel add = new() { SelectedPreset = "Add8", InputIsHex = true, Input = "01 02 03" };
        add.ComputeCommand.Execute(null);
        Assert.Equal("06", add.OutputHex);

        CrcViewModel xor = new() { SelectedPreset = "Xor8", InputIsHex = true, Input = "01 02 03" };
        xor.ComputeCommand.Execute(null);
        Assert.Equal("00", xor.OutputHex);
    }

    [Fact]
    public void InvalidCrcInput_ReportsErrorWithoutThrowing()
    {
        CrcViewModel vm = new() { SelectedPreset = "CRC-16/Modbus", InputIsHex = true, Input = "ZZ" };
        vm.ComputeCommand.Execute(null);
        Assert.Contains("错误", vm.StatusMessage);
        Assert.Equal(string.Empty, vm.OutputHex);
    }

    [Fact]
    public void DataConverterViewModel_CommandsDoNotThrowOnInvalidInput()
    {
        DataConverterViewModel vm = new() { HexInput = "ZZ" };
        vm.HexToAsciiCommand.Execute(null);
        Assert.Contains("错误", vm.StatusMessage);
    }
}
