namespace SerialX.Core;

/// <summary>
/// <see cref="ISession.ExpectAsync"/> 的判定条件。
/// </summary>
public sealed record ExpectOptions
{
    /// <summary>超时时间。默认 1 秒。</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>要求帧以该前缀开始；为 <see langword="null"/> 时匹配任意帧。</summary>
    public ReadOnlyMemory<byte>? Prefix { get; init; }

    /// <summary>额外的自定义判定；为 <see langword="null"/> 时只看前缀。</summary>
    public Func<ReadOnlyMemory<byte>, bool>? Predicate { get; init; }

    /// <summary>是否只匹配 RX 方向的帧。默认 <see langword="true"/>。</summary>
    public bool RxOnly { get; init; } = true;

    /// <summary>从超时起算前已缓存的帧中是否也参与匹配。默认 <see langword="false"/>。</summary>
    public bool IncludeBuffered { get; init; }
}
