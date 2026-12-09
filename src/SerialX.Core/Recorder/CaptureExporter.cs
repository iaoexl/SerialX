using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace SerialX.Core.Recorder;

/// <summary>把抓包文件流式导出为 CSV / PCAPNG / 原始 HEX 文本。</summary>
public static class CaptureExporter
{
    private const uint LinkTypeUserDefined = 147;
    private const uint ShimMagic = 0x0A0D0D0A;
    private const uint ByteOrderMagic = 0x1A2B3C4D;
    private const uint BlockTypeInterface = 1;
    private const uint BlockTypeEnhancedPacket = 6;

    /// <summary>导出 CSV：<c>ts_utc, session, direction, flags, len, hex, ascii</c>。</summary>
    public static void ExportCsv(CaptureReader reader, Stream output)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(output);

        using var writer = new StreamWriter(output, new UTF8Encoding(false), 64 * 1024, leaveOpen: true)
        {
            NewLine = "\n",
        };
        writer.WriteLine("ts_utc,session,direction,flags,len,hex,ascii");

        foreach (CaptureFrame frame in reader.ReadAll())
        {
            writer.Write(FormatTimestamp(reader.EpochUtcNs, frame.TsNs));
            writer.Write(',');
            writer.Write(EscapeCsv(reader.SessionName(frame.SessionId)));
            writer.Write(',');
            writer.Write(FormatDirection(frame.Direction));
            writer.Write(',');
            writer.Write(FormatFlags(frame.Flags));
            writer.Write(',');
            writer.Write(frame.Payload.Length.ToString(CultureInfo.InvariantCulture));
            writer.Write(',');
            writer.Write(Convert.ToHexString(frame.Payload));
            writer.Write(',');
            writer.WriteLine(FormatAscii(frame.Payload));
        }

        writer.Flush();
    }

    /// <summary>导出 PCAPNG：User-Defined DLT 147，每个会话一个 IDB，每帧一个 EPB。</summary>
    public static void ExportPcapNg(CaptureReader reader, Stream output)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(output);

        WriteSectionHeader(output);
        if (reader.Sessions.Count == 0)
        {
            WriteInterface(output, new CaptureSessionInfo(0, "session", "capture"));
        }
        else
        {
            for (int i = 0; i < reader.Sessions.Count; i++)
            {
                WriteInterface(output, reader.Sessions[i]);
            }
        }

        foreach (CaptureFrame frame in reader.ReadAll())
        {
            WritePacket(output, reader, frame);
        }
    }

    /// <summary>导出原始 HEX 文本：每行一帧负载，仅字节。</summary>
    public static void ExportRawHex(CaptureReader reader, Stream output)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(output);

        using var writer = new StreamWriter(output, new UTF8Encoding(false), 64 * 1024, leaveOpen: true)
        {
            NewLine = "\n",
        };

        foreach (CaptureFrame frame in reader.ReadAll())
        {
            writer.WriteLine(BitConverter.ToString(frame.Payload).Replace('-', ' '));
        }

        writer.Flush();
    }

    private static void WriteSectionHeader(Stream output)
    {
        Span<byte> block = stackalloc byte[28];
        block.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(block[0..4], ShimMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(block[4..8], 28);
        BinaryPrimitives.WriteUInt32LittleEndian(block[8..12], ByteOrderMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(block[12..14], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(block[14..16], 0);
        BinaryPrimitives.WriteInt64LittleEndian(block[16..24], -1);
        BinaryPrimitives.WriteUInt32LittleEndian(block[24..28], 28);
        output.Write(block);
    }

    private static void WriteInterface(Stream output, CaptureSessionInfo session)
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(
            string.IsNullOrEmpty(session.Description) ? session.Name : session.Description);
        if (nameBytes.Length > ushort.MaxValue)
        {
            nameBytes = nameBytes[..ushort.MaxValue];
        }

        int paddedLength = (nameBytes.Length + 3) & ~3;
        int totalLength = 28 + paddedLength;
        byte[] rented = ArrayPool<byte>.Shared.Rent(totalLength);
        try
        {
            Span<byte> block = rented.AsSpan(0, totalLength);
            block.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(block[0..4], BlockTypeInterface);
            BinaryPrimitives.WriteUInt32LittleEndian(block[4..8], (uint)totalLength);
            BinaryPrimitives.WriteUInt16LittleEndian(block[8..10], (ushort)LinkTypeUserDefined);
            BinaryPrimitives.WriteUInt16LittleEndian(block[10..12], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(block[12..16], 262_144);
            BinaryPrimitives.WriteUInt16LittleEndian(block[16..18], 2);
            BinaryPrimitives.WriteUInt16LittleEndian(block[18..20], (ushort)nameBytes.Length);
            nameBytes.CopyTo(block[20..]);
            BinaryPrimitives.WriteUInt16LittleEndian(block[(20 + paddedLength)..(22 + paddedLength)], 0);
            BinaryPrimitives.WriteUInt16LittleEndian(block[(22 + paddedLength)..(24 + paddedLength)], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(block[(24 + paddedLength)..(28 + paddedLength)], (uint)totalLength);
            output.Write(block);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static void WritePacket(Stream output, CaptureReader reader, CaptureFrame frame)
    {
        int paddedLength = (frame.Payload.Length + 3) & ~3;
        int totalLength = 32 + paddedLength;
        byte[] rented = ArrayPool<byte>.Shared.Rent(totalLength);
        try
        {
            Span<byte> block = rented.AsSpan(0, totalLength);
            block.Clear();
            int interfaceId = FindInterface(reader.Sessions, frame.SessionId);

            ulong timestampMicros = unchecked((ulong)(reader.EpochUtcNs + (long)frame.TsNs) / 1000);
            BinaryPrimitives.WriteUInt32LittleEndian(block[0..4], BlockTypeEnhancedPacket);
            BinaryPrimitives.WriteUInt32LittleEndian(block[4..8], (uint)totalLength);
            BinaryPrimitives.WriteUInt32LittleEndian(block[8..12], (uint)interfaceId);
            BinaryPrimitives.WriteUInt32LittleEndian(block[12..16], (uint)(timestampMicros >> 32));
            BinaryPrimitives.WriteUInt32LittleEndian(block[16..20], (uint)timestampMicros);
            BinaryPrimitives.WriteUInt32LittleEndian(block[20..24], (uint)frame.Payload.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(block[24..28], (uint)frame.Payload.Length);
            frame.Payload.AsSpan().CopyTo(block[28..]);
            BinaryPrimitives.WriteUInt32LittleEndian(block[(totalLength - 4)..totalLength], (uint)totalLength);
            output.Write(block);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static int FindInterface(IReadOnlyList<CaptureSessionInfo> sessions, ushort sessionId)
    {
        for (int i = 0; i < sessions.Count; i++)
        {
            if (sessions[i].Id == sessionId)
            {
                return i;
            }
        }

        return 0;
    }

    private static string FormatTimestamp(long epochUtcNs, ulong tsNs)
    {
        long ticks = DateTime.UnixEpoch.Ticks + unchecked(epochUtcNs + (long)tsNs) / 100;
        if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
        {
            return "0001-01-01T00:00:00.000000Z";
        }

        return new DateTimeOffset(ticks, TimeSpan.Zero)
            .ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture);
    }

    private static string FormatDirection(Direction direction) => direction switch
    {
        Direction.Rx => "RX",
        Direction.Tx => "TX",
        Direction.Event => "EVENT",
        _ => "UNKNOWN",
    };

    private static string FormatFlags(FrameFlags flags)
    {
        if (flags == FrameFlags.None)
        {
            return "NONE";
        }

        var parts = new List<string>(3);
        if ((flags & FrameFlags.Truncated) != 0)
        {
            parts.Add("TRUNCATED");
        }

        if ((flags & FrameFlags.CrcError) != 0)
        {
            parts.Add("CRC_ERROR");
        }

        if ((flags & FrameFlags.OutOfOrder) != 0)
        {
            parts.Add("OUT_OF_ORDER");
        }

        return string.Join('|', parts);
    }

    private static string FormatAscii(byte[] payload)
    {
        char[] chars = new char[payload.Length];
        for (int i = 0; i < payload.Length; i++)
        {
            chars[i] = payload[i] is >= 32 and <= 126 ? (char)payload[i] : '.';
        }

        return new string(chars);
    }

    private static string EscapeCsv(string value)
    {
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0)
        {
            return value;
        }

        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
