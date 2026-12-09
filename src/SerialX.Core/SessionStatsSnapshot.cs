namespace SerialX.Core;

/// <summary>
/// Session 统计快照：一次读取内的计数自洽，供 UI 计算全链路丢弃率。
/// </summary>
/// <param name="CapturedCount">Transport→Framer→Session 成功构成的帧总数。</param>
/// <param name="ChannelDroppedCount">显示通道因 DropOldest 丢弃的帧数。</param>
public sealed record SessionStatsSnapshot(long CapturedCount, long ChannelDroppedCount);
