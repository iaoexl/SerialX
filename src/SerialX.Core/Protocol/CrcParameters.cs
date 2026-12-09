namespace SerialX.Core.Protocol;

public readonly record struct CrcParameters(
    ushort Polynomial,
    ushort InitialValue,
    bool ReflectInput,
    bool ReflectOutput,
    ushort XorOut)
{
    public static CrcParameters Crc16Modbus { get; } = new(
        Polynomial: 0x8005,
        InitialValue: 0xFFFF,
        ReflectInput: true,
        ReflectOutput: true,
        XorOut: 0x0000);

    public static CrcParameters Crc16CcittFalse { get; } = new(
        Polynomial: 0x1021,
        InitialValue: 0xFFFF,
        ReflectInput: false,
        ReflectOutput: false,
        XorOut: 0x0000);
}
