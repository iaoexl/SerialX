namespace SerialX.Core.Transport;

public sealed record ReconnectPolicy
{
    /// <summary>是否启用自动重连。默认启用。</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>最大重连次数。0 表示无限次（仅在 <see cref="Enabled"/> 为 true 时生效）。</summary>
    public int MaxAttempts { get; init; }

    /// <summary>重连间隔（毫秒）。0 表示使用默认值 1000 ms。</summary>
    public int DelayMs { get; init; } = 1_000;

    /// <summary>禁用自动重连的策略。</summary>
    public static ReconnectPolicy Disabled { get; } = new() { Enabled = false };

    internal void Validate()
    {
        if (MaxAttempts < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxAttempts), "最大重连次数不能为负数。");
        }

        if (DelayMs < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(DelayMs), "重连间隔不能为负数。");
        }
    }

    internal int EffectiveDelayMs => DelayMs == 0 ? 1_000 : DelayMs;
}
