namespace SerialX.App.Models;

/// <summary>快捷指令：名称 + 负载 + 目标会话。</summary>
public sealed class QuickCommandModel
{
    public QuickCommandModel(string name, byte[] payload, ushort? targetId)
    {
        Name = name;
        Payload = payload;
        TargetId = targetId;
    }

    public string Name { get; set; }

    public byte[] Payload { get; set; }

    public ushort? TargetId { get; set; }
}
