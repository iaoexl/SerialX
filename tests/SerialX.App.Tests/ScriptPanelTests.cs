using SerialX.App.ViewModels;
using SerialX.Automation;
using Xunit;

#pragma warning disable xUnit1051

namespace SerialX.App.Tests;

public sealed class ScriptPanelTests
{
    [Fact]
    public async Task Run_PushesOutputAndReportsSuccess()
    {
        using var script = new TempScript("print('hi')");
        var host = new FakeScriptHost(new ScriptRunResult(true, "hi", 0, TimeSpan.FromMilliseconds(12)));
        using var vm = new ScriptViewModel(_ => host);
        var outputs = new List<string>();
        vm.AttachSink(outputs.Add);
        vm.ScriptPath = script.Path;

        await vm.RunCommand.ExecuteAsync(null);

        Assert.Equal(["hi"], outputs);
        Assert.Contains("完成", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(0, vm.LastExitCode);
        Assert.False(vm.IsRunning);
        Assert.True(host.Started);
        Assert.True(host.Disposed);
    }

    [Fact]
    public async Task Run_TimeoutResult_ReportsForcedKillAndKeepsOutput()
    {
        using var script = new TempScript("while True: pass");
        var host = new FakeScriptHost(new ScriptRunResult(false, "脚本执行超时", int.MinValue, TimeSpan.FromSeconds(1)));
        using var vm = new ScriptViewModel(_ => host);
        var outputs = new List<string>();
        vm.AttachSink(outputs.Add);
        vm.ScriptPath = script.Path;

        await vm.RunCommand.ExecuteAsync(null);

        Assert.Contains("强制终止", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(int.MinValue, vm.LastExitCode);
        Assert.Contains("脚本执行超时", outputs[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_StartFailure_DoesNotEscapeToCaller()
    {
        using var script = new TempScript("print('hi')");
        var host = new FakeScriptHost(default, new InvalidOperationException("Python 不可用"));
        using var vm = new ScriptViewModel(_ => host);
        var outputs = new List<string>();
        vm.AttachSink(outputs.Add);
        vm.ScriptPath = script.Path;

        await vm.RunCommand.ExecuteAsync(null);

        Assert.Contains("启动失败", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("Python 不可用", outputs[0], StringComparison.Ordinal);
        Assert.False(vm.IsRunning);
    }

    [Fact]
    public async Task Stop_RequestsStopOnActiveHost()
    {
        using var script = new TempScript("import time; time.sleep(10)");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeScriptHost(new ScriptRunResult(true, "done", 0, TimeSpan.Zero), gate: gate.Task);
        using var vm = new ScriptViewModel(_ => host);
        vm.ScriptPath = script.Path;

        Task runTask = vm.RunCommand.ExecuteAsync(null);
        while (!host.Started)
            await Task.Delay(5);

        await vm.StopCommand.ExecuteAsync(null);
        gate.SetResult();
        await runTask;

        Assert.True(host.Stopped);
        Assert.False(vm.IsRunning);
    }

    [Fact]
    public void ResolveDefaultPythonPath_PrefersBundledRuntime()
    {
        string root = Path.Combine(Path.GetTempPath(), $"serialx-python-{Guid.NewGuid():N}");
        string runtimeDir = Path.Combine(root, "python", "runtime");
        string executable = OperatingSystem.IsWindows()
            ? Path.Combine(runtimeDir, "python.exe")
            : Path.Combine(runtimeDir, "bin", "python3");
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, string.Empty);

        try
        {
            Assert.Equal(executable, ScriptViewModel.ResolveDefaultPythonPath(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolveDefaultPythonPath_FallsBackToSystemPython()
    {
        string root = Path.Combine(Path.GetTempPath(), $"serialx-python-{Guid.NewGuid():N}");

        string expected = OperatingSystem.IsWindows() ? "python" : "python3";
        Assert.Equal(expected, ScriptViewModel.ResolveDefaultPythonPath(root));
    }

    [Fact]
    public void Toolbox_ExposesScriptViewModel()
    {
        var vm = new ToolboxViewModel();
        Assert.NotNull(vm.Script);
    }

    private sealed class FakeScriptHost : IScriptHost
    {
        private readonly ScriptRunResult _result;
        private readonly Exception? _startError;
        private readonly Task? _gate;

        public FakeScriptHost(ScriptRunResult result, Exception? startError = null, Task? gate = null)
        {
            _result = result;
            _startError = startError;
            _gate = gate;
        }

        public bool Started { get; private set; }
        public bool Stopped { get; private set; }
        public bool Disposed { get; private set; }
        public bool IsRunning => Started && !Disposed;

        public ValueTask StartAsync(CancellationToken cancellationToken = default)
        {
            if (_startError is not null)
                throw _startError;
            Started = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask StopAsync()
        {
            Stopped = true;
            return ValueTask.CompletedTask;
        }

        public async ValueTask<ScriptRunResult> RunFileAsync(
            string scriptPath,
            CancellationToken cancellationToken = default)
        {
            if (_gate is not null)
                await _gate.WaitAsync(cancellationToken);
            return _result;
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TempScript : IDisposable
    {
        public TempScript(string content)
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"serialx-script-{Guid.NewGuid():N}.py");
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
