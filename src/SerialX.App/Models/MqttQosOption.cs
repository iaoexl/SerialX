namespace SerialX.App.Models;

/// <summary>MQTT QoS 下拉选项，带中文备注说明。</summary>
public sealed record MqttQosOption(int Value, string Label)
{
    public static IReadOnlyList<MqttQosOption> Options { get; } =
    [
        new(0, "最多一次"),
        new(1, "至少一次"),
        new(2, "仅一次"),
    ];

    public static MqttQosOption FromValue(int value) =>
        Options.FirstOrDefault(o => o.Value == value) ?? Options[1];

    public override string ToString() => $"{Value} {Label}";
}
