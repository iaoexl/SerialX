using System.Security.Cryptography;
using System.Text;
using SerialX.App.ViewModels;
using Xunit;

#pragma warning disable CA5350, CA5351

namespace SerialX.App.Tests;

public sealed class ChecksumPanelTests
{
    [Fact]
    public void Crc16_MatchesCoreReferenceVector()
    {
        var vm = new ChecksumViewModel
        {
            HexInput = true,
            InputText = "01 03 00 00 00 01",
        };

        vm.CalculateCommand.Execute(null);

        Assert.Equal("840A", vm.Result!.Crc16Hex);
        Assert.Equal(string.Empty, vm.ErrorMessage);
    }

    [Fact]
    public void Crc32_MatchesKnownVector()
    {
        var vm = new ChecksumViewModel
        {
            HexInput = false,
            InputText = "123456789",
        };

        vm.CalculateCommand.Execute(null);

        Assert.Equal("CBF43926", vm.Result!.Crc32Hex);
    }

    [Fact]
    public void Md5AndSha1_MatchDotNetStandardApi()
    {
        byte[] bytes = Encoding.ASCII.GetBytes("123456789");
        var vm = new ChecksumViewModel
        {
            HexInput = false,
            InputText = "123456789",
        };

        vm.CalculateCommand.Execute(null);

        ChecksumResult result = vm.Result!;
        Assert.Equal(Convert.ToHexString(MD5.HashData(bytes)), result.Md5Hex);
        Assert.Equal(Convert.ToHexString(SHA1.HashData(bytes)), result.Sha1Hex);
        Assert.Equal(Convert.ToBase64String(MD5.HashData(bytes)), result.Md5Base64);
        Assert.Equal(Convert.ToBase64String(SHA1.HashData(bytes)), result.Sha1Base64);
    }

    [Fact]
    public void HexAndAsciiInputs_ProduceSameResults()
    {
        var ascii = new ChecksumViewModel { InputText = "A" };
        var hex = new ChecksumViewModel { HexInput = true, InputText = "41" };

        ascii.CalculateCommand.Execute(null);
        hex.CalculateCommand.Execute(null);

        Assert.Equal(ascii.Result!.Crc16Hex, hex.Result!.Crc16Hex);
        Assert.Equal(ascii.Result.Md5Hex, hex.Result.Md5Hex);
    }

    [Fact]
    public void InvalidHex_ReportsErrorAndClearsResult()
    {
        var vm = new ChecksumViewModel { HexInput = true, InputText = "0G" };

        vm.CalculateCommand.Execute(null);

        Assert.Null(vm.Result);
        Assert.Contains("计算失败", vm.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildClipboardText_CopiesSingleAndAllResults()
    {
        var vm = new ChecksumViewModel
        {
            HexInput = true,
            InputText = "01 03 00 00 00 01",
        };
        vm.CalculateCommand.Execute(null);

        Assert.Equal("840A", vm.BuildClipboardText("Crc16Hex"));
        Assert.Contains("CRC16-Modbus: 840A", vm.BuildClipboardText("all"), StringComparison.Ordinal);
        Assert.Equal(string.Empty, vm.BuildClipboardText("unknown"));
        Assert.Equal(string.Empty, new ChecksumViewModel().BuildClipboardText("all"));
    }

    [Fact]
    public void Toolbox_ExposesChecksumViewModel()
    {
        var vm = new ToolboxViewModel();
        Assert.NotNull(vm.Checksum);
    }
}
