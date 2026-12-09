namespace SerialX.Core.Recorder;

/// <summary>会话表条目，写入 .sxcap 文件头的会话描述。</summary>
public sealed record CaptureSessionInfo(ushort Id, string Name, string Description);

/// <summary>
/// 抓包写入参数。<see cref="EpochUtcNs"/> 是 Unix 纳秒墙钟基准，
/// 与记录的单调 <c>tsNs</c> 相加得到墙钟时间。
/// </summary>
public sealed record CaptureWriterOptions
{
    public required string Path { get; init; }

    public long EpochUtcNs { get; init; }

    public IReadOnlyList<CaptureSessionInfo> Sessions { get; init; } = Array.Empty<CaptureSessionInfo>();

    /// <summary>索引增量刷写间隔（记录数）。默认 4096。</summary>
    public int IndexFlushEvery { get; init; } = 4096;

    /// <summary>
    /// 环形容量（MiB）。为 null 时记录区无界增长；设置后超出容量从记录区起点覆写最旧数据。
    /// </summary>
    public int? RingMb { get; init; }

    public int BufferSize { get; init; } = 64 * 1024;

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Path))
        {
            throw new ArgumentException("抓包路径不能为空。", nameof(Path));
        }

        if (IndexFlushEvery <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(IndexFlushEvery));
        }

        if (RingMb is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(RingMb));
        }

        if (BufferSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(BufferSize));
        }

        if (Sessions.Count > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(Sessions));
        }

        var seenIds = new HashSet<ushort>();
        foreach (CaptureSessionInfo session in Sessions)
        {
            if (session.Id == 0)
            {
                throw new ArgumentException("会话序号必须从 1 开始。", nameof(Sessions));
            }

            if (!seenIds.Add(session.Id))
            {
                throw new ArgumentException("会话序号在单个文件内必须唯一。", nameof(Sessions));
            }

            if (System.Text.Encoding.UTF8.GetByteCount(session.Name) > 255 ||
                System.Text.Encoding.UTF8.GetByteCount(session.Description) > 255)
            {
                throw new ArgumentException("会话名与描述不得超过 255 字节。", nameof(Sessions));
            }
        }
    }
}
