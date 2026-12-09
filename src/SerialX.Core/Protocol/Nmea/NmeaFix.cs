namespace SerialX.Core.Protocol.Nmea;

/// <summary>NMEA 定位快照（ADR-0006）。</summary>
public sealed record NmeaFix(
    string SentenceType,
    double? Latitude,
    double? Longitude,
    double? SpeedKph,
    int? SatelliteCount,
    double? AltitudeMeters,
    string TimeText,
    string DateText,
    double? CourseDegrees);
