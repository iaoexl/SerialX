namespace SerialX.Core.Protocol.Rules;

/// <summary>触发器执行上下文：记录触发时间、变量，并可请求外部脚本 hook。</summary>
public sealed class TriggerContext
{
    private readonly Dictionary<string, string> _variables = new(StringComparer.Ordinal);
    private readonly Func<string, CancellationToken, ValueTask>? _scriptHook;

    public TriggerContext(Func<string, CancellationToken, ValueTask>? scriptHook = null)
    {
        _scriptHook = scriptHook;
    }

    public DateTimeOffset TriggeredAtUtc { get; } = DateTimeOffset.UtcNow;

    public IReadOnlyDictionary<string, string> Variables => _variables;

    public void SetVariable(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _variables[name] = value ?? string.Empty;
    }

    public ValueTask RunScriptAsync(string scriptName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptName);
        return _scriptHook?.Invoke(scriptName, cancellationToken) ?? ValueTask.CompletedTask;
    }
}

/// <summary>帧命中后执行的触发器，可记录时间、赋值变量或调用脚本 hook。</summary>
public sealed record FrameTrigger
{
    public FrameTrigger(
        string name,
        Func<Frame, bool> match,
        Func<Frame, TriggerContext, CancellationToken, ValueTask> onTriggered)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("触发器名不能为空。", nameof(name));

        Name = name;
        Match = match ?? throw new ArgumentNullException(nameof(match));
        OnTriggered = onTriggered ?? throw new ArgumentNullException(nameof(onTriggered));
    }

    public string Name { get; }

    public Func<Frame, bool> Match { get; }

    public Func<Frame, TriggerContext, CancellationToken, ValueTask> OnTriggered { get; }
}
