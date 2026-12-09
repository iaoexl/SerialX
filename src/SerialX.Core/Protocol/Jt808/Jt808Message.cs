namespace SerialX.Core.Protocol.Jt808;

/// <summary>JT/T 808-2013 消息（ADR-0005）。</summary>
public sealed record Jt808Message(
    ushort MessageId,
    ushort BodyAttributes,
    string PhoneNumber,
    ushort Serial,
    byte[] Body)
{
    public int BodyLength => Body.Length;

    public static ushort BuildAttributes(int bodyLength) => (ushort)(bodyLength & 0x3FF);
}

public sealed record Jt808Location(double Longitude, double Latitude, double SpeedKph, string TimeText);
