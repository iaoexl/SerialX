using System.Diagnostics;
using System.Text;
using SerialX.Automation.Cases;
using SerialX.Automation.Report;
using Xunit;

#pragma warning disable xUnit1051

namespace SerialX.Integration.Tests;

public sealed class CaseRunnerTests
{
    private const string GoldenPath = "tests/golden/cases/modbus_basic.yaml";

    [Fact]
    public void ParseGolden_LoadsTwentyCases()
    {
        IReadOnlyList<CaseDefinition> cases = CaseSuiteParser.ParseFile(FindRepoFile(GoldenPath));

        Assert.Equal(20, cases.Count);
        Assert.Equal("read_holding_register_01", cases[0].Name);
        Assert.Equal(TimeSpan.FromMilliseconds(2000), cases[0].Timeout);
        Assert.Equal(2, cases[0].Steps.Count);
    }

    [Fact]
    public async Task RunGolden_AllTwentyCasesPass()
    {
        IReadOnlyList<CaseDefinition> cases = CaseSuiteParser.ParseFile(FindRepoFile(GoldenPath));
        await using var transport = new ModbusResponseTransport();
        var runner = new CaseSuiteRunner(transport);

        SuiteRunResult result = await runner.RunAsync(cases, GoldenPath);

        Assert.Equal(20, result.Cases.Count);
        Assert.Equal(20, result.PassedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.All(result.Cases, testCase => Assert.Equal(CaseStatus.Passed, testCase.Status));
    }

    [Fact]
    public async Task FailedExpect_ReportContainsExpectedActualAndFrameNumber()
    {
        const string yaml = """
            cases:
              - name: mismatch
                timeout_ms: 1000
                steps:
                  - kind: send
                    hex: "AA"
                  - kind: expect
                    hex: "BB"
            """;
        await using var transport = new EchoTransport();
        var runner = new CaseSuiteRunner(transport);
        SuiteRunResult result = await runner.RunAsync(CaseSuiteParser.Parse(yaml), "inline.yaml");

        Assert.Equal(1, result.FailedCount);
        CaseRunResult failed = Assert.Single(result.Cases);
        Assert.Equal(CaseStatus.Failed, failed.Status);
        Assert.Equal(2, failed.Steps[1].FrameIndex);
        Assert.Equal("AA", Convert.ToHexString(failed.Steps[1].Actual!));
        Assert.Equal("BB", Convert.ToHexString(failed.Steps[1].Expected!));

        string html = HtmlReportWriter.Render(result);
        Assert.Contains("BB", html, StringComparison.Ordinal);
        Assert.Contains("AA", html, StringComparison.Ordinal);
        Assert.Contains("帧 2", html, StringComparison.Ordinal);
        Assert.DoesNotContain("http://", html, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TimeoutCase_DoesNotBlockFollowingCase()
    {
        const string yaml = """
            cases:
              - name: slow
                timeout_ms: 100
                steps:
                  - kind: delay
                    ms: 3000
              - name: fast
                timeout_ms: 1000
                steps:
                  - kind: send
                    hex: "AA"
            """;
        await using var transport = new EchoTransport();
        var runner = new CaseSuiteRunner(transport);
        var watch = Stopwatch.StartNew();

        SuiteRunResult result = await runner.RunAsync(CaseSuiteParser.Parse(yaml), "inline.yaml");
        watch.Stop();

        Assert.Equal(2, result.Cases.Count);
        Assert.Equal(CaseStatus.Timeout, result.Cases[0].Status);
        Assert.Equal(CaseStatus.Passed, result.Cases[1].Status);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task AssertContains_ChecksLastReceivedBytes()
    {
        const string yaml = """
            cases:
              - name: contains
                timeout_ms: 1000
                steps:
                  - kind: send
                    hex: "AA BB CC"
                  - kind: assert
                    expected: "BB"
                    op: contains
                    actual: tx
            """;
        await using var transport = new EchoTransport();
        var runner = new CaseSuiteRunner(transport);

        SuiteRunResult result = await runner.RunAsync(CaseSuiteParser.Parse(yaml), "inline.yaml");

        Assert.Equal(1, result.PassedCount);
    }

    [Fact]
    public void HtmlReport_IsSelfContained()
    {
        IReadOnlyList<CaseDefinition> cases = CaseSuiteParser.ParseFile(FindRepoFile(GoldenPath));
        var result = new SuiteRunResult("modbus_basic.yaml", [], TimeSpan.Zero);
        Assert.Equal(20, cases.Count);

        byte[] bytes;
        using (var output = new MemoryStream())
        {
            HtmlReportWriter.Write(result, output);
            bytes = output.ToArray();
        }

        string html = Encoding.UTF8.GetString(bytes);
        Assert.Contains("<style>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<link", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.Ordinal);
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
}
