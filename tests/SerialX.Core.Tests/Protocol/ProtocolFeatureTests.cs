using System.Buffers.Binary;
using System.Globalization;
using SerialX.Core.Protocol.Isp;
using SerialX.Core.Protocol.Jt808;
using SerialX.Core.Protocol.Nmea;
using Xunit;

namespace SerialX.Core.Tests.Protocol;

public sealed class ProtocolFeatureTests
{
    private static string FindGolden(string relative)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SerialX.sln")))
                return Path.Combine(dir.FullName, "tests", "golden", relative);
            dir = dir.Parent;
        }
        throw new FileNotFoundException("找不到仓库根目录。");
    }

    [Fact]
    public void Jt808_GoldenFrames_ParseAndMatchBuild()
    {
        byte[] terminal = File.ReadAllBytes(FindGolden(Path.Combine("jt808", "terminal.bin")));
        byte[] server = File.ReadAllBytes(FindGolden(Path.Combine("jt808", "server.bin")));

        IReadOnlyList<byte[]> frames = Jt808Codec.SplitFrames(terminal);
        Assert.Equal(3, frames.Count);

        var ids = new List<ushort>();
        foreach (byte[] frame in frames)
        {
            Assert.True(Jt808Codec.TryParseFrame(frame, out Jt808Message? message));
            Assert.NotNull(message);
            ids.Add(message!.MessageId);
            Assert.Equal("013912345678", message.PhoneNumber);
        }
        Assert.Equal(new ushort[] { 0x0100, 0x0102, 0x0200 }, ids);

        Assert.True(Jt808Codec.TryParseFrame(server, out Jt808Message? ack));
        Assert.NotNull(ack);
        Assert.Equal((ushort)0x8100, ack!.MessageId);

        byte[] rebuilt = Jt808Codec.BuildFrame(0x0100, "013912345678", 1, ack.Body);
        Assert.True(Jt808Codec.TryParseFrame(rebuilt, out Jt808Message? roundtrip));
        Assert.NotNull(roundtrip);
        Assert.Equal(ack.Body, roundtrip!.Body);
    }

    [Fact]
    public void Jt808_LocationFrame_ParsesCoordinates()
    {
        byte[] terminal = File.ReadAllBytes(FindGolden(Path.Combine("jt808", "terminal.bin")));
        IReadOnlyList<byte[]> frames = Jt808Codec.SplitFrames(terminal);
        Assert.True(Jt808Codec.TryParseFrame(frames[2], out Jt808Message? message));
        Assert.True(Jt808Codec.TryParseLocation(message!, out Jt808Location? location));
        Assert.NotNull(location);
        Assert.Equal(101.874176, location!.Longitude, 4);
        Assert.Equal(45.900032, location.Latitude, 4);
        Assert.Equal(10.0, location.SpeedKph, 1);
    }

    [Fact]
    public void Jt808_EmptyBodyHeartbeat_RoundTrips()
    {
        byte[] frame = Jt808Codec.BuildFrame(0x0002, "013912345678", 7, []);
        Assert.Equal(15, frame.Length);
        Assert.True(Jt808Codec.TryParseFrame(frame, out Jt808Message? message));
        Assert.NotNull(message);
        Assert.Equal((ushort)0x0002, message!.MessageId);
        Assert.Equal(7, message.Serial);
        Assert.Empty(message.Body);
    }

    [Fact]
    public void Jt808_MinimalBody_RoundTrips()
    {
        byte[] frame = Jt808Codec.BuildFrame(0x0100, "013912345678", 8, [0xAB]);
        Assert.True(Jt808Codec.TryParseFrame(frame, out Jt808Message? message));
        Assert.NotNull(message);
        Assert.Equal(new byte[] { 0xAB }, message!.Body);
    }

    [Fact]
    public void Jt808_LocationTime_ReadsBcdAtOffset22AndIgnoresTlv()
    {
        byte[] body = BuildLocationBodyWithTime();
        byte[] withTlv = [.. body, 0x01, 0x02, 0x03, 0x04];

        foreach (byte[] candidate in new[] { body, withTlv })
        {
            var message = new Jt808Message(
                0x0200, Jt808Message.BuildAttributes(candidate.Length), "013912345678", 1, candidate);
            Assert.True(Jt808Codec.TryParseLocation(message, out Jt808Location? location));
            Assert.NotNull(location);
            Assert.Equal("2026-12-07 08:30:45", location!.TimeText);
            Assert.Equal(116.0, location.Longitude, 4);
            Assert.Equal(40.0, location.Latitude, 4);
        }
    }

    [Fact]
    public void Jt808_LocationTime_RejectsNonBcdDigits()
    {
        byte[] body = BuildLocationBodyWithTime();
        body[23] = 0x3F;
        var message = new Jt808Message(0x0200, Jt808Message.BuildAttributes(body.Length), "013912345678", 1, body);

        Assert.True(Jt808Codec.TryParseLocation(message, out Jt808Location? location));
        Assert.NotNull(location);
        Assert.Equal(string.Empty, location!.TimeText);
    }

    private static byte[] BuildLocationBodyWithTime()
    {
        byte[] body = new byte[28];
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(8, 4), 116_000_000);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(12, 4), 40_000_000);
        body[22] = 0x26;
        body[23] = 0x12;
        body[24] = 0x07;
        body[25] = 0x08;
        body[26] = 0x30;
        body[27] = 0x45;
        return body;
    }

    [Fact]
    public void Nmea_Golden_ValidAndInvalid()
    {
        var parser = new NmeaParser();
        string[] lines = File.ReadAllLines(FindGolden(Path.Combine("nmea", "valid.txt")));
        foreach (string line in lines)
            Assert.True(parser.TryParse(line, out NmeaFix? fix), line);
        Assert.Equal(6, parser.ValidCount);

        bool parsed = parser.TryParse(lines[1], out NmeaFix? rmc);
        Assert.True(parsed);
        Assert.NotNull(rmc);
        Assert.Equal(48.1173, rmc!.Latitude!.Value, 4);
        Assert.Equal(11.51667, rmc.Longitude!.Value, 4);
        Assert.Equal(41.4848, rmc.SpeedKph!.Value, 4);
        Assert.Equal(84.4, rmc.CourseDegrees!.Value, 4);
        Assert.Equal("1994-03-23", rmc.DateText);

        foreach (string line in File.ReadAllLines(FindGolden(Path.Combine("nmea", "invalid.txt"))))
            Assert.False(parser.TryParse(line, out _), line);
        Assert.Equal(2, parser.InvalidCount);
    }

    [Fact]
    public void Nmea_GgaTruncatedSentences_ReturnFalseWithValidChecksum()
    {
        var parser = new NmeaParser();
        string[] truncatedBodies =
        [
            "GPGGA,123519",
            "GPGGA,123519,4807.038",
            "GPGGA,123519,4807.038,N",
            "GPGGA,123519,4807.038,N,01131.000",
        ];

        foreach (string body in truncatedBodies)
        {
            string line = $"${body}*{NmeaChecksum(body):X2}";
            Assert.False(parser.TryParse(line, out _), line);
        }

        Assert.Equal(4, parser.InvalidCount);
        Assert.Equal(0, parser.ValidCount);
    }

    private static byte NmeaChecksum(string body)
    {
        byte sum = 0;
        foreach (char c in body)
            sum ^= (byte)c;
        return sum;
    }

    [Fact]
    public async Task Stm32Isp_GoldenSequence_MatchesCommands()
    {
        byte[] handshake = File.ReadAllBytes(FindGolden(Path.Combine("isp", "stm32_gd32", "handshake.bin")));
        var channel = new ScriptedIspChannel([handshake[1..2], handshake[4..5]]);
        var isp = new Stm32Isp(channel);

        Assert.True(await isp.HandshakeAsync(TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 0x7F }, channel.Writes[0]);
        Assert.Equal(new byte[] { 0x00, 0xFF }, channel.Writes[1]);

        byte[] write = File.ReadAllBytes(FindGolden(Path.Combine("isp", "stm32_gd32", "write.bin")));
        var writeChannel = new ScriptedIspChannel([write[^1..]]);
        var writeIsp = new Stm32Isp(writeChannel);
        Assert.True(await writeIsp.WriteMemoryAsync(0x08000000, [0x11, 0x22, 0x33], TestContext.Current.CancellationToken));
        Assert.Equal(write[..^1], writeChannel.Writes[0]);
    }

    [Fact]
    public async Task StcIsp_GoldenSequence_IdentifiesModel()
    {
        byte[] handshake = File.ReadAllBytes(FindGolden(Path.Combine("isp", "stc_iap15", "handshake.bin")));
        var channel = new ScriptedIspChannel([handshake[4..]]);
        var isp = new StcIsp(channel);

        Assert.True(await isp.HandshakeAsync(TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 0x7F, 0x7F, 0x7F, 0x7F }, channel.Writes[0]);
        Assert.Equal(new byte[] { 0x00, 0x16, 0x11, 0x0A }, isp.DetectedModel);

        byte[] write = File.ReadAllBytes(FindGolden(Path.Combine("isp", "stc_iap15", "write.bin")));
        var writeChannel = new ScriptedIspChannel([handshake[4..]]);
        var writeIsp = new StcIsp(writeChannel);
        Assert.True(await writeIsp.HandshakeAsync(TestContext.Current.CancellationToken));
        Assert.True(await writeIsp.WriteAsync([0x11, 0x22, 0x33], TestContext.Current.CancellationToken));
        Assert.Equal(write[..5], writeChannel.Writes[1]);
        Assert.Equal(write[5..], writeChannel.Writes[2]);
    }

    [Fact]
    public void StcIsp_Checksum_IsModulo256()
    {
        Assert.Equal((byte)0x55, StcIsp.Checksum([0x22, 0x11, 0x22]));
    }
}
