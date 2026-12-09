using System.Diagnostics;

namespace SerialX.Automation.Cases;

/// <summary>逐条执行一个用例的 send / expect / delay / assert 步骤。</summary>
public sealed class CaseRunner
{
    private readonly ICaseTransport _transport;

    public CaseRunner(ICaseTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
    }

    public async Task<CaseRunResult> RunAsync(
        CaseDefinition testCase,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(testCase);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(testCase.Timeout);

        var steps = new List<StepResult>(testCase.Steps.Count);
        byte[] lastRx = [];
        byte[] lastTx = [];
        var watch = Stopwatch.StartNew();

        try
        {
            for (int i = 0; i < testCase.Steps.Count; i++)
            {
                CaseStep step = testCase.Steps[i];
                int frameIndex = i + 1;
                switch (step.Kind)
                {
                    case CaseStepKind.Send:
                        await _transport.WriteAsync(step.Data, timeout.Token).ConfigureAwait(false);
                        lastTx = step.Data;
                        steps.Add(new StepResult(frameIndex, step.Kind, true, "已发送", null, null));
                        break;

                    case CaseStepKind.Expect:
                        byte[] received = await _transport.ReadAsync(timeout.Token).ConfigureAwait(false);
                        lastRx = received;
                        bool matched = received.AsSpan().SequenceEqual(step.Data);
                        steps.Add(new StepResult(
                            frameIndex,
                            step.Kind,
                            matched,
                            matched ? "匹配" : $"帧 {frameIndex} 期望与实际不一致",
                            step.Data,
                            received));
                        if (!matched)
                        {
                            return new CaseRunResult(
                                testCase.Name,
                                CaseStatus.Failed,
                                watch.Elapsed,
                                steps,
                                $"帧 {frameIndex} expect 失败");
                        }

                        break;

                    case CaseStepKind.Delay:
                        await Task.Delay(step.Delay, timeout.Token).ConfigureAwait(false);
                        steps.Add(new StepResult(frameIndex, step.Kind, true, $"等待 {step.Delay.TotalMilliseconds:0} ms", null, null));
                        break;

                    case CaseStepKind.Assert:
                        byte[] actual = ResolveActual(step.ActualSource, lastRx, lastTx);
                        bool asserted = step.Operator == AssertOperator.Equal
                            ? actual.AsSpan().SequenceEqual(step.Expected)
                            : Contains(actual, step.Expected);
                        steps.Add(new StepResult(
                            frameIndex,
                            step.Kind,
                            asserted,
                            asserted ? "通过" : $"帧 {frameIndex} assert 失败",
                            step.Expected,
                            actual));
                        if (!asserted)
                        {
                            return new CaseRunResult(
                                testCase.Name,
                                CaseStatus.Failed,
                                watch.Elapsed,
                                steps,
                                $"帧 {frameIndex} assert 失败");
                        }

                        break;
                }
            }

            return new CaseRunResult(testCase.Name, CaseStatus.Passed, watch.Elapsed, steps, null);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return new CaseRunResult(
                testCase.Name,
                CaseStatus.Timeout,
                watch.Elapsed,
                steps,
                $"用例在 {testCase.Timeout.TotalMilliseconds:0} ms 内未完成");
        }
    }

    private static byte[] ResolveActual(string source, byte[] lastRx, byte[] lastTx)
    {
        string name = source.Trim().ToLowerInvariant();
        return name switch
        {
            "tx" => lastTx,
            _ => lastRx,
        };
    }

    private static bool Contains(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0)
            return true;
        if (needle.Length > haystack.Length)
            return false;

        for (int i = 0; i + needle.Length <= haystack.Length; i++)
        {
            bool found = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    found = false;
                    break;
                }
            }

            if (found)
                return true;
        }

        return false;
    }
}

/// <summary>批量执行用例；单条超时只影响该条，不阻断后续用例。</summary>
public sealed class CaseSuiteRunner
{
    private readonly ICaseTransport _transport;

    public CaseSuiteRunner(ICaseTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
    }

    public async Task<SuiteRunResult> RunAsync(
        IReadOnlyList<CaseDefinition> cases,
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cases);
        var runner = new CaseRunner(_transport);
        var results = new List<CaseRunResult>(cases.Count);
        var watch = Stopwatch.StartNew();

        for (int i = 0; i < cases.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            results.Add(await runner.RunAsync(cases[i], cancellationToken).ConfigureAwait(false));
        }

        return new SuiteRunResult(sourcePath, results, watch.Elapsed);
    }

    public Task<SuiteRunResult> RunFileAsync(string path, CancellationToken cancellationToken = default) =>
        RunAsync(CaseSuiteParser.ParseFile(path), path, cancellationToken);
}
