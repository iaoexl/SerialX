using System.Globalization;
using System.Text;
using SerialX.App.Models;
using SerialX.App.ViewModels;
using SerialX.Core.Protocol.Jt808;
using SerialX.Core.Transport;
using Xunit;

namespace SerialX.App.Tests;

public sealed class ToolboxFeatureTests
{
    [Fact]
    public async Task QuickCommands_CrudAndSend()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        SessionHandle handle = await manager.CreateAsync(
            new SessionConfigModel { Kind = ConnectionKind.Loopback, Name = "quick" },
            TestContext.Current.CancellationToken);
        var vm = new QuickCommandViewModel(manager) { TargetId = handle.Id };

        vm.Name = "open";
        vm.PayloadHex = "11 AA";
        vm.AddCommand.Execute(null);
        Assert.Single(vm.Commands);

        vm.Name = "open2";
        vm.PayloadHex = "22";
        vm.UpdateCommand.Execute(null);
        Assert.Equal("open2", vm.Commands[0].Name);

        await vm.SendCommand.ExecuteAsync(TestContext.Current.CancellationToken);
        Assert.Contains("已发送", vm.StatusMessage);

        vm.RemoveCommand.Execute(null);
        Assert.Empty(vm.Commands);
    }

    [Fact]
    public void AsciiTable_IsCompleteAndFilterable()
    {
        var vm = new AsciiTableViewModel();
        Assert.Equal(128, vm.Entries.Count);
        Assert.Equal("NUL", vm.Entries[0].Name);
        Assert.Equal("7F", vm.Entries[127].Hex);
        Assert.Equal(" ", AsciiTableViewModel.CharacterFor(0x20));
        Assert.Equal(".", AsciiTableViewModel.CharacterFor(0x00));

        vm.Filter = "LF";
        vm.ApplyFilter();
        Assert.Contains(vm.Entries, e => e.Code == 0x0A);
        Assert.Single(vm.Entries);
    }

    [Fact]
    public async Task BatchSend_SendsInOrderAndStops()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        SessionHandle handle = await manager.CreateAsync(
            new SessionConfigModel { Kind = ConnectionKind.Loopback, Name = "batch" },
            TestContext.Current.CancellationToken);
        var vm = new BatchSendViewModel(manager) { TargetId = handle.Id, IntervalMs = 0 };

        for (int i = 0; i < 5; i++)
        {
            vm.NewFrameHex = i.ToString("X2", CultureInfo.InvariantCulture);
            vm.AddFrameCommand.Execute(null);
        }

        vm.ToggleCommand.Execute(null);
        for (int i = 0; i < 40 && vm.IsSending; i++)
            await Task.Delay(25, TestContext.Current.CancellationToken);

        Assert.False(vm.IsSending);
        Assert.All(vm.Items, item => Assert.Equal("已发", item.State));
        vm.Dispose();
    }

    [Fact]
    public async Task SendHistory_RecordsCapAndFilters()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        SessionHandle a = await manager.CreateAsync(
            new SessionConfigModel { Kind = ConnectionKind.Loopback, Name = "a" },
            TestContext.Current.CancellationToken);
        SessionHandle b = await manager.CreateAsync(
            new SessionConfigModel { Kind = ConnectionKind.Loopback, Name = "b" },
            TestContext.Current.CancellationToken);
        var vm = new SendHistoryViewModel(manager);

        for (int i = 0; i < 105; i++)
            await manager.SendAsync(i % 2 == 0 ? a.Id : b.Id, new byte[] { (byte)i }, TestContext.Current.CancellationToken);

        Assert.Equal(100, vm.AllEntries.Count);
        vm.FilterSessionId = a.Id;
        Assert.All(vm.Entries, e => Assert.Equal(a.Id, e.SessionId));

        SendHistoryEntryViewModel first = vm.Entries[0];
        await vm.ResendCommand.ExecuteAsync(first);
        Assert.Contains("已重发", vm.StatusMessage);
        vm.Dispose();
    }

    [Fact]
    public async Task HexBin_RoundTripAndInvalidInput()
    {
        Assert.True(HexBinViewModel.TryParseHex("11 aa bb", out byte[] spaced, out _));
        Assert.True(HexBinViewModel.TryParseHex("11aabb", out byte[] compact, out _));
        Assert.True(HexBinViewModel.TryParseHex("0x11 0xAA 0xBB", out byte[] prefixed, out _));
        Assert.Equal(spaced, compact);
        Assert.Equal(spaced, prefixed);
        Assert.Equal("11 AA BB", HexBinViewModel.FormatHex(spaced));

        Assert.False(HexBinViewModel.TryParseHex("11 GG", out _, out int position));
        Assert.Equal(2, position);

        var vm = new HexBinViewModel();
        string root = Path.Combine(Path.GetTempPath(), $"serialx-hexbin-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            string input = Path.Combine(root, "in.hex");
            string output = Path.Combine(root, "out.bin");
            await File.WriteAllTextAsync(input, "11 aa bb", TestContext.Current.CancellationToken);

            vm.InputPath = input;
            vm.OutputPath = output;
            vm.Direction = "HEX→BIN";
            await vm.ConvertAsync(TestContext.Current.CancellationToken);

            Assert.Equal(spaced, await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
            Assert.Equal("转换完成", vm.StatusMessage);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AsciiTable_ExposesCompleteColumns()
    {
        var vm = new AsciiTableViewModel();
        AsciiEntryModel lineFeed = vm.Entries[0x0A];
        Assert.Equal("10", lineFeed.DecimalText);
        Assert.Equal("012", lineFeed.Octal);
        Assert.Equal("00001010", lineFeed.Binary);

        AsciiEntryModel delete = vm.Entries[0x7F];
        Assert.Equal("127", delete.DecimalText);
        Assert.Equal("177", delete.Octal);
        Assert.Equal("01111111", delete.Binary);
    }

    [Fact]
    public async Task GpsViewModel_ManualLine_UpdatesMapAndLog()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        var vm = new GpsViewModel(manager);

        vm.ManualLine = "$GPGGA,123519,4807.038,N,01131.000,E,1,08,0.9,545.4,M,46.9,M,,*47";
        vm.ParseLineCommand.Execute(null);

        Assert.Equal("48.117300", vm.LatitudeText);
        Assert.Equal("11.516667", vm.LongitudeText);
        Assert.Contains("location", vm.MapLocationText);
        Assert.Contains("lng = 11.516667", vm.MapLocationText);
        Assert.Contains("lat = 48.117300", vm.MapLocationText);
        Assert.Contains("11.516667  48.117300", vm.MapCoordinateHeader);
        Assert.Contains(">>经度  11.516667", vm.FixHistoryText);
        Assert.Contains(">>纬度  48.117300", vm.FixHistoryText);
        Assert.DoesNotContain(">>经度", vm.ParseLogText);
        Assert.Contains($"[{DateTime.Now:yyyy-MM-dd}", vm.ParseLogText);
        Assert.Contains("纬度", vm.DetailText);
        Assert.Contains("11.516667,48.117300", vm.FixHistoryText);
        vm.Dispose();
    }

    [Fact]
    public async Task GpsViewModel_RmcLine_ShowsCourseAndFormattedTime()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        var vm = new GpsViewModel(manager);

        vm.ManualLine = "$GPRMC,123519,A,4807.038,N,01131.000,E,022.4,084.4,230394,003.1,W,*46";
        vm.ParseLineCommand.Execute(null);

        Assert.Equal("84.40", vm.CourseText);
        Assert.Contains(">>航向  84.40", vm.FixHistoryText);
        Assert.Contains(">>速度  41.5 km/h", vm.FixHistoryText);
        Assert.Contains("1994-03-23", vm.TimeText);
        vm.Dispose();
    }

    [Fact]
    public async Task GpsViewModel_BerlinRmc_MapsGlobalCoordinates()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        var vm = new GpsViewModel(manager);

        vm.ManualLine = "$GPRMC,202610.461,A,5231.594,N,01322.139,E,8629.7,078.9,010224,000.0,W*4B";
        vm.ParseLineCommand.Execute(null);

        Assert.Equal("13.368983", vm.LongitudeText);
        Assert.Equal("52.526567", vm.LatitudeText);
        Assert.Contains("lng = 13.368983", vm.MapLocationText);
        Assert.Contains("lat = 52.526567", vm.MapLocationText);
        Assert.InRange(vm.MapLeft, 380, 395);
        Assert.InRange(vm.MapTop, 45, 55);
        vm.Dispose();
    }

    [Fact]
    public async Task GpsViewModel_ClearCommands_ClearOnlyTheirPanel()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        var vm = new GpsViewModel(manager);

        vm.ManualLine = "$GPRMC,202610.461,A,5231.594,N,01322.139,E,8629.7,078.9,010224,000.0,W*4B";
        vm.ParseLineCommand.Execute(null);

        Assert.Contains("$GPRMC", vm.ParseLogText);
        Assert.Contains(">>经度", vm.FixHistoryText);

        vm.ClearLogCommand.Execute(null);
        Assert.DoesNotContain("$GPRMC", vm.ParseLogText);
        Assert.Contains(">>经度", vm.FixHistoryText);

        vm.ClearInfoCommand.Execute(null);
        Assert.DoesNotContain(">>经度", vm.FixHistoryText);
        vm.Dispose();
    }

    [Fact]
    public async Task GpsViewModel_MarkerMovesWithNewCoordinates()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        var vm = new GpsViewModel(manager);

        vm.ManualLine = "$GPRMC,202610.461,A,5231.594,N,01322.139,E,8629.7,078.9,010224,000.0,W*4B";
        vm.ParseLineCommand.Execute(null);
        double berlinLeft = vm.MapLeft;
        double berlinTop = vm.MapTop;

        vm.ManualLine = "$GPGGA,123519,4807.038,N,01131.000,E,1,08,0.9,545.4,M,46.9,M,,*47";
        vm.ParseLineCommand.Execute(null);

        Assert.NotEqual(berlinLeft, vm.MapLeft);
        Assert.NotEqual(berlinTop, vm.MapTop);
        vm.Dispose();
    }

    [Fact]
    public void FrameRowModel_TimeTextUsesFullDateTime()
    {
        DateTimeOffset capturedAt = new DateTimeOffset(1970, 1, 1, 1, 2, 3, 123, TimeSpan.Zero)
            .AddTicks(4560);
        var row = new FrameRowModel(1, 0, 1, "Tx", 1, 0, [0x01], capturedAt: capturedAt);

        Assert.Equal("1970-01-01 01:02:03.123456", row.TimeText);
    }

    [Fact]
    public void FrameRowModel_AsciiPreview_DecodesChineseText()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes("中文测试");
        var utf8Row = new FrameRowModel(1, 0, 1, "Rx", utf8.Length, 0, utf8, asciiPreview: true);
        Assert.Equal("中文测试", utf8Row.Preview);
        Assert.Equal("中文测试", utf8Row.AsciiText);

        byte[] gbk = Encoding.GetEncoding("GBK").GetBytes("中文测试");
        var gbkRow = new FrameRowModel(2, 0, 1, "Rx", gbk.Length, 0, gbk, asciiPreview: true);
        Assert.Equal("中文测试", gbkRow.Preview);
        Assert.Equal("中文测试", gbkRow.AsciiText);
    }

    [Fact]
    public void FrameRowModel_Preview_IsNotTruncated()
    {
        string text = "{\"reference\":\"50adb108-e8db-4c8c-954a-aac560a0c704\",\"confirmed\":true}";
        byte[] ascii = Encoding.UTF8.GetBytes(text);
        var asciiRow = new FrameRowModel(1, 0, 1, "Rx", ascii.Length, 0, ascii, asciiPreview: true);
        Assert.Equal(text, asciiRow.Preview);
        Assert.DoesNotContain("…", asciiRow.Preview);

        byte[] hex = Enumerable.Range(0, 120).Select(i => (byte)i).ToArray();
        var hexRow = new FrameRowModel(2, 0, 1, "Rx", hex.Length, 0, hex);
        Assert.Equal(hexRow.PayloadHex, hexRow.Preview);
        Assert.DoesNotContain("…", hexRow.Preview);
    }

    [Fact]
    public async Task Jt808ViewModel_GenerateLocationAndParse_UpdatesCoordinates()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        var vm = new Jt808ViewModel(manager)
        {
            LongitudeText = "118.785798",
            LatitudeText = "32.056544",
        };

        vm.GenerateLocationCommand.Execute(null);
        Assert.StartsWith("02 00", vm.BodyHex);

        byte[] body = ConversionModels.ParseHex(vm.BodyHex);
        byte[] frame = Jt808Codec.BuildFrame(0x0200, vm.PhoneNumber, 1, body);
        vm.BodyHex = ConversionModels.ToHex(frame);
        vm.ParseCommand.Execute(null);

        Assert.Equal("118.785798", vm.LongitudeText);
        Assert.Equal("32.056544", vm.LatitudeText);
        Assert.Contains("位置上报", vm.ParsedText);
    }
}
