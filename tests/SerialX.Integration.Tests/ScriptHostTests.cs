using System.ComponentModel;
using System.Diagnostics;
using SerialX.Automation;
using Xunit;

#pragma warning disable xUnit1051

namespace SerialX.Integration.Tests;

public sealed class ScriptHostTests
{
    [Fact]
    public async Task HelloScript_ReturnsOkAndCapturedOutput()
    {
        string? python = FindPython();
        if (python is null)
        {
            await AssertMissingPythonError();
            return;
        }

        await using var host = CreateHost(python, TimeSpan.FromSeconds(10));
        await host.StartAsync();
        Assert.True(host.IsRunning);

        ScriptRunResult result = await host.RunFileAsync(FindRepoFile("tests/golden/scripts/hello.py"));

        Assert.True(result.Ok);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("hi", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InfiniteLoop_IsKilledOnTimeout()
    {
        string? python = FindPython();
        if (python is null)
        {
            await AssertMissingPythonError();
            return;
        }

        await using var host = CreateHost(python, TimeSpan.FromSeconds(1));
        await host.StartAsync();

        var watch = Stopwatch.StartNew();
        ScriptRunResult result = await host.RunFileAsync(FindRepoFile("tests/golden/scripts/spin.py"));
        watch.Stop();

        Assert.False(result.Ok);
        Assert.Equal(int.MinValue, result.ExitCode);
        Assert.Contains("超时", result.Message, StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.False(host.IsRunning);
    }

    [Fact]
    public async Task ScriptException_ReportsTypeAndLineNumber()
    {
        string? python = FindPython();
        if (python is null)
        {
            await AssertMissingPythonError();
            return;
        }

        await using var host = CreateHost(python, TimeSpan.FromSeconds(10));
        await host.StartAsync();

        ScriptRunResult result = await host.RunFileAsync(FindRepoFile("tests/golden/scripts/fail.py"));

        Assert.False(result.Ok);
        Assert.Contains("ValueError", result.Message, StringComparison.Ordinal);
        Assert.Contains("line 3", result.Message, StringComparison.Ordinal);
        Assert.Contains("boom", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingPython_StartAsyncThrowsClearError()
    {
        await AssertMissingPythonError();
    }

    [Fact]
    public async Task DisallowedImport_IsRejected()
    {
        string? python = FindPython();
        if (python is null)
        {
            await AssertMissingPythonError();
            return;
        }

        string script = Path.Combine(Path.GetTempPath(), $"serialx-import-{Guid.NewGuid():N}.py");
        File.WriteAllText(script, "import json\n");
        try
        {
            await using var host = CreateHost(python, TimeSpan.FromSeconds(10));
            await host.StartAsync();
            ScriptRunResult result = await host.RunFileAsync(script);

            Assert.False(result.Ok);
            Assert.Contains("白名单", result.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(script);
        }
    }

    [Fact]
    public async Task StopAsync_TerminatesChildProcess()
    {
        string? python = FindPython();
        if (python is null)
        {
            await AssertMissingPythonError();
            return;
        }

        var host = CreateHost(python, TimeSpan.FromSeconds(10));
        await host.StartAsync();
        Assert.True(host.IsRunning);

        await host.StopAsync();
        Assert.False(host.IsRunning);
        await host.DisposeAsync();
    }

    private static ScriptHost CreateHost(string python, TimeSpan timeout) => new(new ScriptHostOptions
    {
        PythonPath = python,
        WorkingDirectory = FindRepoRoot(),
        Timeout = timeout,
        MemoryLimitMb = 256,
    });

    private static async Task AssertMissingPythonError()
    {
        string missing = Path.Combine(Path.GetTempPath(), $"no-python-{Guid.NewGuid():N}.exe");
        await using var host = new ScriptHost(new ScriptHostOptions
        {
            PythonPath = missing,
            WorkingDirectory = FindRepoRoot(),
            Timeout = TimeSpan.FromSeconds(5),
        });

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await host.StartAsync());
        Assert.Contains("Python", error.Message, StringComparison.Ordinal);
    }

    private static string? FindPython()
    {
        string? configured = Environment.GetEnvironmentVariable("SERIALX_PYTHON");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return configured;

        foreach (string name in new[] { "python", "python3" })
        {
            try
            {
                var startInfo = new ProcessStartInfo(name, "--version")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                using Process? process = Process.Start(startInfo);
                if (process is null)
                    continue;

                process.StandardOutput.ReadToEnd();
                process.WaitForExit(2000);
                if (process.ExitCode == 0)
                    return name;
            }
            catch (Exception ex) when (ex is IOException or Win32Exception)
            {
                continue;
            }
        }

        return null;
    }

    private static string FindRepoFile(string relativePath)
    {
        string path = Path.Combine(FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"仓库文件缺失：{relativePath}");
        return path;
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SerialX.sln")))
                return dir.FullName;

            dir = dir.Parent;
        }

        throw new InvalidOperationException("未能从测试输出目录向上找到 SerialX.sln");
    }
}
