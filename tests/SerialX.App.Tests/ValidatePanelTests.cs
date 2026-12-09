using SerialX.App;
using SerialX.App.ViewModels;
using SerialX.Automation.Cases;
using Xunit;

namespace SerialX.App.Tests;

public sealed class ValidatePanelTests
{
    private const string GoldenPath = "tests/golden/cases/modbus_basic.yaml";

    [Fact]
    public void LoadGolden_ShowsCaseCount()
    {
        var vm = CreateViewModel(() => new EchoTransport());
        vm.CasePath = FindRepoFile(GoldenPath);

        vm.LoadCasesCommand.Execute(null);

        Assert.Equal(20, vm.CaseCount);
        Assert.Contains("20", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunGolden_AllPassAndGeneratesReport()
    {
        var vm = CreateViewModel(() => new ModbusResponseTransport());
        vm.CasePath = FindRepoFile(GoldenPath);
        vm.LoadCasesCommand.Execute(null);

        await vm.RunCommand.ExecuteAsync(null);

        Assert.Equal(20, vm.PassedCount);
        Assert.Equal(0, vm.FailedCount);
        Assert.Equal(20, vm.Results.Count);
        Assert.True(File.Exists(vm.ReportPath));
        Assert.Contains("<style>", File.ReadAllText(vm.ReportPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailedCase_ShowsExpectedAndActualHex()
    {
        using var yaml = new TempYaml("""
            cases:
              - name: mismatch
                timeout_ms: 1000
                steps:
                  - kind: send
                    hex: "AA"
                  - kind: expect
                    hex: "BB"
            """);
        var vm = CreateViewModel(() => new EchoTransport());
        vm.CasePath = yaml.Path;
        vm.LoadCasesCommand.Execute(null);

        await vm.RunCommand.ExecuteAsync(null);

        ValidateResultRow row = Assert.Single(vm.Results);
        Assert.Equal("失败", row.Status);
        Assert.Equal("BB", row.ExpectedHex);
        Assert.Equal("AA", row.ActualHex);
    }

    [Fact]
    public async Task OpenReport_UsesInjectedOpener()
    {
        string? opened = null;
        var vm = CreateViewModel(() => new EchoTransport(), path => opened = path);
        vm.CasePath = FindRepoFile(GoldenPath);

        await vm.RunCommand.ExecuteAsync(null);
        vm.OpenReportCommand.Execute(null);

        Assert.Equal(vm.ReportPath, opened);
    }

    [Fact]
    public void Toolbox_ExposesValidateViewModel()
    {
        var vm = new ToolboxViewModel();
        Assert.NotNull(vm.Validate);
    }

    private static ValidateViewModel CreateViewModel(
        Func<ICaseTransport> transportFactory,
        Action<string>? opener = null)
    {
        var manager = new SessionManager(_ => { }, _ => { });
        return new ValidateViewModel(manager, transportFactory, opener);
    }

    private static string FindRepoFile(string relativePath)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SerialX.sln")))
            {
                string path = Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(path), $"仓库文件缺失：{relativePath}");
                return path;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("未能从测试输出目录向上找到 SerialX.sln");
    }

    private sealed class EchoTransport : ICaseTransport
    {
        private byte[] _pending = [];

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            _pending = data.ToArray();
            return ValueTask.CompletedTask;
        }

        public ValueTask<byte[]> ReadAsync(CancellationToken cancellationToken = default)
        {
            byte[] result = _pending;
            _pending = [];
            return ValueTask.FromResult(result);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ModbusResponseTransport : ICaseTransport
    {
        private byte[] _pending = [];

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            ReadOnlySpan<byte> request = data.Span;
            byte register = request.Length > 3 ? request[3] : (byte)0;
            _pending = [0x01, 0x03, 0x02, 0x00, (byte)(0x64 + register)];
            return ValueTask.CompletedTask;
        }

        public ValueTask<byte[]> ReadAsync(CancellationToken cancellationToken = default)
        {
            byte[] result = _pending;
            _pending = [];
            return ValueTask.FromResult(result);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TempYaml : IDisposable
    {
        public TempYaml(string content)
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"serialx-validate-{Guid.NewGuid():N}.yaml");
            File.WriteAllText(Path, content);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (File.Exists(Path))
                File.Delete(Path);
        }
    }
}
