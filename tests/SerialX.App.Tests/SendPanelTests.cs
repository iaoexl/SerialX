using SerialX.App.Models;
using SerialX.App.ViewModels;
using SerialX.Core.Transport;
using Xunit;

namespace SerialX.App.Tests;

public sealed class SendPanelTests
{
    private static SessionManager CreateManager() => new(_ => { }, _ => { });

    [Fact]
    public async Task HexAndAscii_RespectAppendAndMode()
    {
        await using var manager = CreateManager();
        var vm = new SendPanelViewModel(manager)
        {
            IsHex = true,
            Input = "11 aa bb",
        };
        Assert.Equal(new byte[] { 0x11, 0xAA, 0xBB }, vm.ParsePayload());

        vm.AppendEnabled = true;
        vm.AppendHex = "0D 0A";
        Assert.Equal(new byte[] { 0x11, 0xAA, 0xBB, 0x0D, 0x0A }, vm.ParsePayload());

        vm.IsHex = false;
        vm.AppendEnabled = false;
        vm.Input = "AB";
        Assert.Equal(new byte[] { 0x41, 0x42 }, vm.ParsePayload());
        vm.Dispose();
    }

    [Fact]
    public async Task SendOnce_ClearAfterSend_EmptiesInput()
    {
        await using var manager = CreateManager();
        SessionHandle handle = await manager.CreateAsync(
            new SessionConfigModel { Kind = ConnectionKind.Loopback, Name = "send" },
            TestContext.Current.CancellationToken);
        var vm = new SendPanelViewModel(manager)
        {
            TargetId = handle.Id,
            IsHex = true,
            Input = "AA",
            ClearAfterSend = true,
        };

        await vm.SendOnceCommand.ExecuteAsync(TestContext.Current.CancellationToken);
        Assert.Equal(string.Empty, vm.Input);
        Assert.Contains("已发送", vm.StatusMessage);
        vm.Dispose();
    }

    [Fact]
    public async Task LoadFile_ThenClearInput_RemovesDataSource()
    {
        await using var manager = CreateManager();
        var vm = new SendPanelViewModel(manager);
        string path = Path.Combine(Path.GetTempPath(), $"serialx-send-{Guid.NewGuid():N}.bin");
        try
        {
            await File.WriteAllBytesAsync(path, [0x01, 0x02, 0x03], TestContext.Current.CancellationToken);
            await vm.LoadFileAsync(path, TestContext.Current.CancellationToken);
            Assert.True(vm.IsFileLoaded);
            Assert.Equal(3, vm.FileTotalBytes);

            vm.ClearInputCommand.Execute(null);
            Assert.False(vm.IsFileLoaded);
            Assert.Equal(string.Empty, vm.Input);
            Assert.Equal(string.Empty, vm.FileSourcePath);
        }
        finally
        {
            vm.Dispose();
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public async Task SendFile_Chunked_DeliversAllBytes()
    {
        await using var manager = CreateManager();
        SessionHandle handle = await manager.CreateAsync(
            new SessionConfigModel { Kind = ConnectionKind.Loopback, Name = "file" },
            TestContext.Current.CancellationToken);
        var vm = new SendPanelViewModel(manager) { TargetId = handle.Id };

        string path = Path.Combine(Path.GetTempPath(), $"serialx-file-{Guid.NewGuid():N}.bin");
        try
        {
            byte[] data = new byte[1024];
            for (int i = 0; i < data.Length; i++)
                data[i] = (byte)(i % 251);
            await File.WriteAllBytesAsync(path, data, TestContext.Current.CancellationToken);

            await vm.LoadFileAsync(path, TestContext.Current.CancellationToken);
            await vm.SendFileAsync(blockSize: 128, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(1024, vm.FileSentBytes);
            Assert.Contains("文件发送完成", vm.StatusMessage);
        }
        finally
        {
            vm.Dispose();
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}
