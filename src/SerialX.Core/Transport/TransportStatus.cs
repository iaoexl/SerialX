namespace SerialX.Core.Transport;

/// <summary>
/// 传输快照。UI 与 CLI 只读这个对象，不直接访问具体传输实现。
/// </summary>
/// <param name="State">当前状态。</param>
/// <param name="Description">人类可读描述，如 <c>COM3 115200 8N1</c> 或 <c>TCP 192.168.1.10:8080</c>。</param>
/// <param name="LastError">最近一次错误，无错误时为 <see langword="null"/>。</param>
public readonly record struct TransportStatus(
    TransportState State,
    string Description,
    string? LastError)
{
    /// <summary>是否可收发。</summary>
    public bool IsUsable => State == TransportState.Open;
}
