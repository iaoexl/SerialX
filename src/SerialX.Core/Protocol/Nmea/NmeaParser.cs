using System.Globalization;

namespace SerialX.Core.Protocol.Nmea;

/// <summary>NMEA 0183 GGA/RMC/GSV 解析（ADR-0006）。</summary>
public sealed class NmeaParser
{
    private NmeaFix _current = new(string.Empty, null, null, null, null, null, string.Empty, string.Empty, null);

    public NmeaFix Current => _current;

    public long ValidCount { get; private set; }

    public long InvalidCount { get; private set; }

    /// <summary>解析单行；返回 false 表示校验失败或句子不在支持范围。</summary>
    public bool TryParse(string line, out NmeaFix? fix)
    {
        fix = null;
        if (string.IsNullOrWhiteSpace(line) || !line.StartsWith('$') || !line.Contains('*'))
        {
            InvalidCount++;
            return false;
        }

        int star = line.LastIndexOf('*');
        string body = line[1..star];
        if (!byte.TryParse(line[(star + 1)..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte expected)
            || Checksum(body) != expected)
        {
            InvalidCount++;
            return false;
        }

        string[] parts = body.Split(',');
        string type = parts[0].Length >= 5 ? parts[0][2..] : string.Empty;
        if (type is not ("GGA" or "RMC" or "GSV"))
        {
            InvalidCount++;
            return false;
        }

        double? latitude = _current.Latitude;
        double? longitude = _current.Longitude;
        double? speedKph = _current.SpeedKph;
        int? satellites = _current.SatelliteCount;
        double? altitude = _current.AltitudeMeters;
        string time = _current.TimeText;
        string date = _current.DateText;
        double? course = _current.CourseDegrees;

        if (type == "GGA")
        {
            // 标准 GGA 前 6 段为 时间/纬度/南北/经度/东西；截断输入按无效句处理。
            if (parts.Length < 6)
            {
                InvalidCount++;
                return false;
            }

            if (parts[2].Length > 0)
                latitude = ParseCoordinate(parts[2], parts[3]);
            if (parts[4].Length > 0)
                longitude = ParseCoordinate(parts[4], parts[5]);
            if (parts.Length > 7 && int.TryParse(parts[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
                satellites = count;
            if (parts.Length > 9 && double.TryParse(parts[9], NumberStyles.Float, CultureInfo.InvariantCulture, out double alt))
                altitude = alt;
            if (parts.Length > 1 && parts[1].Length > 0)
                time = parts[1];
        }
        else if (type == "RMC")
        {
            if (parts.Length > 4 && parts[4].Length > 0)
                latitude = ParseCoordinate(parts[3], parts[4]);
            if (parts.Length > 6 && parts[6].Length > 0)
                longitude = ParseCoordinate(parts[5], parts[6]);
            if (parts.Length > 7 && double.TryParse(parts[7], NumberStyles.Float, CultureInfo.InvariantCulture, out double knots))
                speedKph = knots * 1.852;
            if (parts.Length > 8 && double.TryParse(parts[8], NumberStyles.Float, CultureInfo.InvariantCulture, out double courseDegrees))
                course = courseDegrees;
            if (parts.Length > 9 && parts[9].Length == 6
                && int.TryParse(parts[9][..2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int day)
                && int.TryParse(parts[9].AsSpan(2, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int month)
                && int.TryParse(parts[9][4..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int year))
            {
                int fullYear = year <= 49 ? 2000 + year : 1900 + year;
                date = $"{fullYear:0000}-{month:00}-{day:00}";
            }
            if (parts.Length > 1 && parts[1].Length > 0)
                time = parts[1];
        }
        else if (type == "GSV" && parts.Length > 3
                 && int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int visible))
        {
            satellites = visible;
        }

        _current = new NmeaFix(type, latitude, longitude, speedKph, satellites, altitude, time, date, course);
        fix = _current;
        ValidCount++;
        return true;
    }

    private static double? ParseCoordinate(string value, string hemisphere)
    {
        // 纬度 ddmm.mmmm（2 位度），经度 dddmm.mmmm（3 位度）。
        int degreeDigits = hemisphere is "E" or "W" ? 3 : 2;
        if (value.Length <= degreeDigits
            || !double.TryParse(value[degreeDigits..], NumberStyles.Float, CultureInfo.InvariantCulture, out double minutes)
            || !double.TryParse(value[..degreeDigits], NumberStyles.Float, CultureInfo.InvariantCulture, out double degrees))
            return null;

        double result = degrees + minutes / 60.0;
        return hemisphere is "S" or "W" ? -result : result;
    }

    private static byte Checksum(string text)
    {
        byte sum = 0;
        foreach (char c in text)
            sum ^= (byte)c;
        return sum;
    }
}
