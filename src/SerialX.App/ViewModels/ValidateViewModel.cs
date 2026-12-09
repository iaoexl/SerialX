using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.Automation.Cases;
using SerialX.Automation.Report;
using SerialX.Core;

namespace SerialX.App.ViewModels;

/// <summary>协议校验结果行，供 XAML 直接绑定展示期望与实际十六进制。</summary>
public sealed class ValidateResultRow
{
    public string Name { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string ExpectedHex { get; init; } = "—";
    public string ActualHex { get; init; } = "—";
}

/// <summary>
/// 工具箱“协议校验”页签：复用 T-050 的 runner 与 HTML 报告，
/// 通过目标会话的 SendAsync / ExpectAsync 收发字节。
/// </summary>
public sealed partial class ValidateViewModel : ObservableObject
{
    private readonly SessionManager _manager;
    private readonly Func<ICaseTransport> _transportFactory;
    private readonly Action<string> _reportOpener;
    private IReadOnlyList<CaseDefinition> _cases = Array.Empty<CaseDefinition>();

    [ObservableProperty] private string _casePath = string.Empty;
    [ObservableProperty] private ushort _targetId = 1;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _reportPath = string.Empty;
    [ObservableProperty] private int _caseCount;
    [ObservableProperty] private int _passedCount;
    [ObservableProperty] private int _failedCount;

    public string TargetLabel => _manager.Find(TargetId) is { } handle
        ? $"{handle.Id}:{handle.Name}"
        : $"{TargetId}:";

    partial void OnTargetIdChanged(ushort value) => OnPropertyChanged(nameof(TargetLabel));

    public ValidateViewModel(
        SessionManager manager,
        Func<ICaseTransport>? transportFactory = null,
        Action<string>? reportOpener = null)
    {
        ArgumentNullException.ThrowIfNull(manager);
        _manager = manager;
        _transportFactory = transportFactory ?? (() => new SessionCaseTransport(manager, TargetId));
        _reportOpener = reportOpener ?? (path => Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = true,
        }));
    }

    public ObservableCollection<ValidateResultRow> Results { get; } = [];

    [RelayCommand]
    private void LoadCases()
    {
        if (string.IsNullOrWhiteSpace(CasePath))
        {
            StatusMessage = "请选择 YAML 用例文件。";
            return;
        }

        try
        {
            _cases = CaseSuiteParser.ParseFile(CasePath);
            CaseCount = _cases.Count;
            PassedCount = 0;
            FailedCount = 0;
            Results.Clear();
            StatusMessage = $"已加载 {CaseCount} 条用例。";
        }
        catch (Exception ex)
        {
            _cases = Array.Empty<CaseDefinition>();
            CaseCount = 0;
            StatusMessage = $"加载用例失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task Run()
    {
        if (IsRunning)
        {
            StatusMessage = "用例正在运行。";
            return;
        }

        if (_cases.Count == 0)
        {
            LoadCases();
            if (_cases.Count == 0)
                return;
        }

        if (string.IsNullOrWhiteSpace(CasePath))
        {
            StatusMessage = "请先选择用例文件。";
            return;
        }

        IsRunning = true;
        RunCommand.NotifyCanExecuteChanged();
        ICaseTransport transport = _transportFactory();
        try
        {
            var runner = new CaseSuiteRunner(transport);
            SuiteRunResult suite = await runner.RunAsync(_cases, CasePath);

            Results.Clear();
            for (int i = 0; i < suite.Cases.Count; i++)
            {
                Results.Add(ToRow(suite.Cases[i]));
            }

            PassedCount = suite.PassedCount;
            FailedCount = suite.FailedCount;
            ReportPath = Path.Combine(
                Path.GetTempPath(),
                $"serialx-validate-{Guid.NewGuid():N}.html");
            HtmlReportWriter.WriteToFile(suite, ReportPath);
            StatusMessage = $"完成：通过 {PassedCount}，失败/超时 {FailedCount}。报告已生成。";
        }
        catch (Exception ex)
        {
            StatusMessage = $"运行用例失败：{ex.Message}";
        }
        finally
        {
            await transport.DisposeAsync();
            IsRunning = false;
            RunCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private void OpenReport()
    {
        if (string.IsNullOrWhiteSpace(ReportPath) || !File.Exists(ReportPath))
        {
            StatusMessage = "报告尚未生成。";
            return;
        }

        try
        {
            _reportOpener(ReportPath);
        }
        catch (Exception ex)
        {
            StatusMessage = $"打开报告失败：{ex.Message}";
        }
    }

    private static ValidateResultRow ToRow(CaseRunResult result)
    {
        string expected = "—";
        string actual = "—";
        string detail = result.ErrorMessage ?? string.Empty;
        for (int i = 0; i < result.Steps.Count; i++)
        {
            StepResult step = result.Steps[i];
            if (step.Expected is not null || step.Actual is not null)
            {
                expected = FormatHex(step.Expected);
                actual = FormatHex(step.Actual);
                if (!step.Success)
                    detail = step.Detail;
            }
        }

        string status = result.Status switch
        {
            CaseStatus.Passed => "通过",
            CaseStatus.Timeout => "超时",
            _ => "失败",
        };

        return new ValidateResultRow
        {
            Name = result.Name,
            Status = status,
            Detail = detail,
            ExpectedHex = expected,
            ActualHex = actual,
        };
    }

    private static string FormatHex(byte[]? bytes) =>
        bytes is null || bytes.Length == 0 ? "—" : Convert.ToHexString(bytes);

    /// <summary>把用例收发桥接到指定会话，直接使用 Core 的 ExpectAsync。</summary>
    private sealed class SessionCaseTransport(SessionManager manager, ushort sessionId) : ICaseTransport
    {
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            await manager.SendAsync(sessionId, data, cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask<byte[]> ReadAsync(CancellationToken cancellationToken = default)
        {
            SessionHandle? handle = manager.Find(sessionId);
            if (handle is null)
                throw new KeyNotFoundException($"会话 {sessionId} 不存在或已关闭。");

            Frame frame = await handle.Session.ExpectAsync(
                new ExpectOptions { Timeout = TimeSpan.FromSeconds(30) },
                cancellationToken).ConfigureAwait(false);
            return frame.Payload.ToArray();
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
