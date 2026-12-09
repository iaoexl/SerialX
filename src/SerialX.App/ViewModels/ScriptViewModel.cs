using System.Diagnostics;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.Automation;
using SerialX.Core;

namespace SerialX.App.ViewModels;

/// <summary>
/// 工具箱“脚本”页签：只通过 <see cref="IScriptHost"/> 沙箱运行用户脚本，
/// 把脚本输出作为 EVENT 帧推入 Timeline，不在 UI 进程执行用户代码。
/// </summary>
public sealed partial class ScriptViewModel : ObservableObject, IDisposable
{
    private readonly Func<ScriptHostOptions, IScriptHost> _hostFactory;
    private IScriptHost? _host;
    private Action<string>? _outputSink;
    private bool _disposed;

    [ObservableProperty] private string _scriptPath = string.Empty;
    [ObservableProperty] private string _pythonPath = string.Empty;
    [ObservableProperty] private string _workingDirectory;
    [ObservableProperty] private double _timeoutSeconds = 30;
    [ObservableProperty] private int _memoryLimitMb = 256;
    [ObservableProperty] private bool _allowNetwork;
    [ObservableProperty] private bool _allowFileSystem;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private int _lastExitCode;
    [ObservableProperty] private string _lastDuration = "—";

    public ScriptViewModel(Func<ScriptHostOptions, IScriptHost>? hostFactory = null)
    {
        _hostFactory = hostFactory ?? (options => new ScriptHost(options));
        _pythonPath = ResolveDefaultPythonPath(AppContext.BaseDirectory);
        _workingDirectory = Environment.CurrentDirectory;
    }

    /// <summary>
    /// 优先使用随包 Python；未随包交付时回退系统 PATH。
    /// 正式交付应通过 fetch-python-runtime.ps1 放入固定 3.12 运行时。
    /// </summary>
    public static string ResolveDefaultPythonPath(string baseDirectory)
    {
        string bundled = OperatingSystem.IsWindows()
            ? Path.Combine(baseDirectory, "python", "runtime", "python.exe")
            : Path.Combine(baseDirectory, "python", "runtime", "bin", "python3");
        if (File.Exists(bundled))
            return bundled;

        return OperatingSystem.IsWindows() ? "python" : "python3";
    }

    /// <summary>把输出接到时间轴，使用单调时钟纳秒生成 EVENT 帧。</summary>
    public void AttachTimeline(TimelineViewModel timeline)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        AttachSink(text =>
        {
            ulong tsNs = (ulong)Stopwatch.GetTimestamp() * 1_000_000_000UL / (ulong)Stopwatch.Frequency;
            timeline.PushFrame(new Frame(
                tsNs,
                0,
                Direction.Event,
                FrameFlags.None,
                Encoding.UTF8.GetBytes(text)));
        });
    }

    /// <summary>替换输出出口，便于测试与无视图环境使用。</summary>
    public void AttachSink(Action<string> sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        _outputSink = sink;
    }

    [RelayCommand]
    private async Task Run()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(ScriptPath) || !File.Exists(ScriptPath))
        {
            StatusMessage = "请选择存在的脚本文件。";
            return;
        }

        if (_host is not null)
        {
            StatusMessage = "已有脚本在运行，请先停止。";
            return;
        }

        if (TimeoutSeconds <= 0 || MemoryLimitMb < 0)
        {
            StatusMessage = "超时必须大于 0，内存上限不能为负数。";
            return;
        }

        IScriptHost host = CreateHost();
        _host = host;
        IsRunning = true;
        RunCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();

        try
        {
            await host.StartAsync();
            ScriptRunResult result = await host.RunFileAsync(ScriptPath);
            string output = string.IsNullOrEmpty(result.Message)
                ? result.Ok ? "脚本完成（无输出）" : "脚本失败（无输出）"
                : result.Message;
            Emit(output);

            LastExitCode = result.ExitCode;
            LastDuration = result.Duration.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture) + " s";
            StatusMessage = result.Ok
                ? $"脚本完成，耗时 {LastDuration}"
                : result.ExitCode == int.MinValue
                    ? $"脚本被强制终止（超时或资源超限）：{result.Message}"
                    : $"脚本失败（退出码 {result.ExitCode}）：{result.Message}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"脚本启动失败：{ex.Message}";
            Emit(ex.Message);
        }
        finally
        {
            try
            {
                await host.DisposeAsync();
            }
            catch (Exception ex)
            {
                StatusMessage += $"；释放脚本宿主失败：{ex.Message}";
            }

            _host = null;
            IsRunning = false;
            RunCommand.NotifyCanExecuteChanged();
            StopCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private async Task Stop()
    {
        IScriptHost? host = _host;
        if (host is null)
        {
            StatusMessage = "当前没有运行中的脚本。";
            return;
        }

        try
        {
            await host.StopAsync();
            StatusMessage = "已请求停止脚本。";
        }
        catch (Exception ex)
        {
            StatusMessage = $"停止脚本失败：{ex.Message}";
        }
    }

    private IScriptHost CreateHost() => _hostFactory(new ScriptHostOptions
    {
        PythonPath = PythonPath,
        WorkingDirectory = string.IsNullOrWhiteSpace(WorkingDirectory)
            ? Environment.CurrentDirectory
            : WorkingDirectory,
        Timeout = TimeSpan.FromSeconds(TimeoutSeconds),
        MemoryLimitMb = MemoryLimitMb,
        AllowNetwork = AllowNetwork,
        AllowFileSystem = AllowFileSystem,
    });

    private void Emit(string text) => _outputSink?.Invoke(text);

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        IScriptHost? host = _host;
        _host = null;
        host?.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
