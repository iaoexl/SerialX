namespace SerialX.Core.Protocol;

public sealed class Crc
{
    private readonly ushort[] _table;

    public static Crc Crc16Modbus { get; } = new(CrcParameters.Crc16Modbus);

    public static Crc Crc16CcittFalse { get; } = new(CrcParameters.Crc16CcittFalse);

    public Crc(CrcParameters parameters)
    {
        Parameters = parameters;
        _table = CreateTable(parameters.Polynomial);
    }

    public CrcParameters Parameters { get; }

    public ushort Compute(ReadOnlySpan<byte> data)
    {
        var crc = Parameters.InitialValue;

        foreach (var value in data)
        {
            var input = Parameters.ReflectInput ? ReflectByte(value) : value;
            var index = (byte)((crc >> 8) ^ input);
            crc = (ushort)((crc << 8) ^ _table[index]);
        }

        if (Parameters.ReflectOutput)
        {
            crc = ReflectWord(crc);
        }

        return (ushort)(crc ^ Parameters.XorOut);
    }

    public static byte Add8(ReadOnlySpan<byte> data)
    {
        byte checksum = 0;
        foreach (var value in data)
        {
            checksum = unchecked((byte)(checksum + value));
        }

        return checksum;
    }

    public static byte Xor8(ReadOnlySpan<byte> data)
    {
        byte checksum = 0;
        foreach (var value in data)
        {
            checksum ^= value;
        }

        return checksum;
    }

    private static ushort[] CreateTable(ushort polynomial)
    {
        var table = new ushort[256];

        for (var i = 0; i < table.Length; i++)
        {
            var crc = (ushort)(i << 8);

            for (var bit = 0; bit < 8; bit++)
            {
                crc = (ushort)((crc & 0x8000) != 0 ? (crc << 1) ^ polynomial : crc << 1);
            }

            table[i] = crc;
        }

        return table;
    }

    private static byte ReflectByte(byte value)
    {
        value = (byte)(((value & 0x55) << 1) | ((value >> 1) & 0x55));
        value = (byte)(((value & 0x33) << 2) | ((value >> 2) & 0x33));
        return (byte)((value << 4) | (value >> 4));
    }

    private static ushort ReflectWord(ushort value)
    {
        value = (ushort)(((value & 0x5555) << 1) | ((value >> 1) & 0x5555));
        value = (ushort)(((value & 0x3333) << 2) | ((value >> 2) & 0x3333));
        value = (ushort)(((value & 0x0F0F) << 4) | ((value >> 4) & 0x0F0F));
        return (ushort)((value << 8) | (value >> 8));
    }
}
