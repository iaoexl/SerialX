namespace SerialX.Automation.Cases;

/// <summary>YAML 用例文档结构。字段命名使用下划线，与 golden 用例保持一致。</summary>
public sealed class CaseSuiteDocument
{
    public List<CaseDocument> Cases { get; set; } = [];
}

public sealed class CaseDocument
{
    public string Name { get; set; } = string.Empty;
    public int TimeoutMs { get; set; } = 5_000;
    public List<StepDocument> Steps { get; set; } = [];
}

public sealed class StepDocument
{
    public string Kind { get; set; } = string.Empty;
    public string? Hex { get; set; }
    public string? Ascii { get; set; }
    public int Ms { get; set; }
    public string? Expected { get; set; }
    public string? Actual { get; set; }
    public string? Op { get; set; }
}

/// <summary>解析后的可执行用例。</summary>
public sealed record CaseDefinition(string Name, TimeSpan Timeout, IReadOnlyList<CaseStep> Steps);

public enum CaseStepKind
{
    Send,
    Expect,
    Delay,
    Assert,
}

public enum AssertOperator
{
    Equal,
    Contains,
}

/// <summary>单步动作。Hex/Expected 为已解析的字节，便于报告逐字节对照。</summary>
public sealed record CaseStep(
    CaseStepKind Kind,
    byte[] Data,
    byte[] Expected,
    TimeSpan Delay,
    AssertOperator Operator,
    string ActualSource);

/// <summary>执行状态。</summary>
public enum CaseStatus
{
    Passed,
    Failed,
    Timeout,
}

/// <summary>单步结果；FrameIndex 从 1 开始，对应用例中的帧序号。</summary>
public sealed record StepResult(
    int FrameIndex,
    CaseStepKind Kind,
    bool Success,
    string Detail,
    byte[]? Expected,
    byte[]? Actual);

public sealed record CaseRunResult(
    string Name,
    CaseStatus Status,
    TimeSpan Duration,
    IReadOnlyList<StepResult> Steps,
    string? ErrorMessage);

public sealed record SuiteRunResult(
    string SourcePath,
    IReadOnlyList<CaseRunResult> Cases,
    TimeSpan Duration)
{
    public int PassedCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < Cases.Count; i++)
            {
                if (Cases[i].Status == CaseStatus.Passed)
                    count++;
            }

            return count;
        }
    }

    public int FailedCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < Cases.Count; i++)
            {
                if (Cases[i].Status != CaseStatus.Passed)
                    count++;
            }

            return count;
        }
    }
}
