namespace SerialX.App.Models;

/// <summary>目标会话下拉项：显示为“编号:名称”，底层仍可当会话 ID 使用。</summary>
public sealed record SessionOption(ushort Id, string Name)
{
    public override string ToString() => $"{Id}:{Name}";

    public static implicit operator ushort(SessionOption option) => option.Id;

    public static implicit operator SessionOption(ushort id) => new(id, string.Empty);
}
