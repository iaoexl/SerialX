using SerialX.App;
using SerialX.App.Models;
using SerialX.App.ViewModels;
using SerialX.Core.Framing;
using SerialX.Core.Protocol.Modbus;
using SerialX.Core.Transport;
using Xunit;

#pragma warning disable xUnit1051

namespace SerialX.App.Tests;

public sealed class ModbusPanelTests
{
    [Fact]
    public void Build_ReadHoldingRegisters_MatchesPublicVector()
    {
        var vm = CreateViewModel([]);
        vm.FunctionCode = ModbusFunctionCode.ReadHoldingRegisters;
        vm.SlaveIdText = "1";
        vm.AddressText = "0";
        vm.ValueText = "1";

        vm.BuildCommand.Execute(null);

        Assert.Equal("010300000001840A", vm.RequestHex);
    }

    [Fact]
    public void Functions_ExposeRequiredLabelsInOrder()
    {
        string[] labels = ModbusViewModel.Functions.Select(f => f.Label).ToArray();

        Assert.Equal(
        [
            "01H:读线圈",
            "02H:读离散量输入",
            "03H:读保持寄存器",
            "04H:读输入寄存器",
            "05H:写单个线圈",
            "06H:写单个寄存器",
            "0FH:写多个线圈",
            "10H:写多个寄存器",
        ], labels);
    }

    [Fact]
    public void Build_ModbusAscii_UsesColonAndLrc()
    {
        var vm = CreateViewModel([]);
        vm.Mode = ModbusMode.Ascii;
        vm.FunctionCode = ModbusFunctionCode.ReadHoldingRegisters;
        vm.SlaveIdText = "1";
        vm.AddressText = "0";
        vm.ValueText = "1";

        vm.BuildCommand.Execute(null);

        Assert.Equal(":010300000001FB\r\n", vm.RequestHex);
    }

    [Fact]
    public void Build_ModbusTcp_HasMbapHeader()
    {
        var vm = CreateViewModel([]);
        vm.Mode = ModbusMode.Tcp;
        vm.FunctionCode = ModbusFunctionCode.ReadHoldingRegisters;
        vm.SlaveIdText = "1";
        vm.AddressText = "0";
        vm.ValueText = "1";

        vm.BuildCommand.Execute(null);

        Assert.StartsWith("000100000006010300000001", vm.RequestHex, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WriteMultipleRegisters_UsesRegisterList()
    {
        var vm = CreateViewModel([]);
        vm.FunctionCode = ModbusFunctionCode.WriteMultipleRegisters;
        vm.AddressText = "1";
        vm.ValueText = "2";
        vm.RegistersText = "000A 000B";

        vm.BuildCommand.Execute(null);

        Assert.StartsWith("01100001000204000A000B", vm.RequestHex, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Send_ValidResponse_ShowsPassAndData()
    {
        byte[] response = ModbusRtu.AppendCrc([0x01, 0x03, 0x04, 0x00, 0x01, 0x00, 0x02]);
        var channel = new FakeChannel(response);
        var manager = new SessionManager(_ => { }, _ => { });
        var vm = new ModbusViewModel(manager, () => channel);

        await vm.SendCommand.ExecuteAsync(null);

        Assert.Equal("通过", vm.ValidationStatus);
        Assert.Equal("00010002", vm.DataHex);
        Assert.Equal(Convert.ToHexString(response), vm.ResponseHex);
        Assert.Single(channel.WrittenFrames);
    }

    [Fact]
    public async Task Send_ExceptionResponse_ShowsExceptionCode()
    {
        byte[] response = ModbusRtu.AppendCrc([0x01, 0x83, 0x02]);
        var vm = CreateViewModel(response);

        await vm.SendCommand.ExecuteAsync(null);

        Assert.Equal("异常响应", vm.ValidationStatus);
        Assert.Contains("0x02", vm.Detail, StringComparison.Ordinal);
        Assert.Equal("—", vm.DataHex);
    }

    [Fact]
    public async Task Send_BadCrc_ShowsCrcError()
    {
        byte[] response = ModbusRtu.AppendCrc([0x01, 0x03, 0x02, 0x00, 0x64]);
        response[^1] ^= 0xFF;
        var vm = CreateViewModel(response);

        await vm.SendCommand.ExecuteAsync(null);

        Assert.Equal("CRC 错误", vm.ValidationStatus);
        Assert.Contains("CRC", vm.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Send_ChannelFailure_ReportsError()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var vm = new ModbusViewModel(manager, () => new FakeChannel([]) { Failure = new IOException("链路断开") });

        await vm.SendCommand.ExecuteAsync(null);

        Assert.Equal("异常", vm.ValidationStatus);
        Assert.Contains("链路断开", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Targets_FollowSessions_AndFallbackAfterRemove()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var vm = new ModbusViewModel(manager);
        Assert.Null(vm.TargetId);
        Assert.Empty(vm.Targets);

        SessionHandle first = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.Loopback,
            Name = "first",
            FramerKind = FramerKind.FixedLength,
            FrameLength = 1,
        });
        Assert.Equal(first.Id, vm.TargetId);

        SessionHandle second = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.Loopback,
            Name = "second",
            FramerKind = FramerKind.FixedLength,
            FrameLength = 1,
        });
        Assert.Equal(2, vm.Targets.Count);

        await manager.RemoveAsync(first.Id);
        Assert.Equal(second.Id, vm.TargetId);
        Assert.Equal(new[] { second.Id }, vm.Targets.Select(o => o.Id));

        await manager.RemoveAsync(second.Id);
        Assert.Null(vm.TargetId);
        await manager.DisposeAsync();
    }

    [Fact]
    public async Task Send_WithoutSessions_ReportsMissingTarget()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var vm = new ModbusViewModel(manager);

        await vm.SendCommand.ExecuteAsync(null);

        Assert.Contains("请先选择目标会话", vm.StatusMessage, StringComparison.Ordinal);
        await manager.DisposeAsync();
    }

    [Fact]
    public void Toolbox_ExposesModbusViewModel()
    {
        var vm = new ToolboxViewModel();
        Assert.NotNull(vm.Modbus);
        bool found = false;
        foreach (string tab in vm.Tabs)
        {
            if (tab.Contains("ModBus", StringComparison.Ordinal))
                found = true;
        }

        Assert.True(found);
    }

    private static ModbusViewModel CreateViewModel(byte[] response)
    {
        var manager = new SessionManager(_ => { }, _ => { });
        return new ModbusViewModel(manager, () => new FakeChannel(response));
    }

    private sealed class FakeChannel(byte[] response) : IModbusChannel
    {
        public List<byte[]> WrittenFrames { get; } = [];
        public Exception? Failure { get; init; }

        public ValueTask WriteAsync(byte[] frame, CancellationToken cancellationToken = default)
        {
            if (Failure is not null)
                throw Failure;
            WrittenFrames.Add(frame);
            return ValueTask.CompletedTask;
        }

        public ValueTask<byte[]> ReadAsync(CancellationToken cancellationToken = default)
        {
            if (Failure is not null)
                throw Failure;
            return ValueTask.FromResult(response);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
