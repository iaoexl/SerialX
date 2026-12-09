using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;
using SerialX.Core;
using SerialX.Core.Protocol.Nmea;

namespace SerialX.App.ViewModels;

public sealed partial class GpsViewModel : ObservableObject, IDisposable
{
    private const int LogLimit = 200;
    private const double MapWidth = 720;
    private const double MapHeight = 220;
    private const double MinLongitude = -180;
    private const double MaxLongitude = 180;
    private const double MinLatitude = -90;
    private const double MaxLatitude = 90;

    private readonly NmeaParser _parser = new();
    private readonly SessionManager _manager;
    private readonly List<string> _logLines = [];
    private readonly List<string> _infoLines = [];
    private TimelineViewModel? _timeline;
    private string _lastText = string.Empty;

    [ObservableProperty] private ushort? _sourceId;
    [ObservableProperty] private string _latitudeText = "—";
    [ObservableProperty] private string _longitudeText = "—";
    [ObservableProperty] private string _speedText = "—";
    [ObservableProperty] private string _courseText = "—";
    [ObservableProperty] private string _satelliteText = "—";
    [ObservableProperty] private string _altitudeText = "—";
    [ObservableProperty] private string _timeText = "—";
    [ObservableProperty] private string _statusMessage = "等待 NMEA 数据";
    [ObservableProperty] private string _selectedType = "全部";
    [ObservableProperty] private string _manualLine = string.Empty;
    [ObservableProperty] private string _mapLocationText = "location\nlng = —\nlat = —";
    [ObservableProperty] private string _mapCoordinateHeader = "—   —";
    [ObservableProperty] private string _detailText = "等待 NMEA 字符串...";
    [ObservableProperty] private string _fixHistoryText = "等待定位数据...";
    [ObservableProperty] private string _parseLogText = "#自动接收 GPS/NMEA 字符串数据，并解析定位数据......";
    [ObservableProperty] private double _mapLeft = MapWidth / 2;
    [ObservableProperty] private double _mapTop = MapHeight / 2;

    public GpsViewModel(SessionManager manager)
    {
        _manager = manager;
        _manager.ActiveSessionChanged += (_, id) =>
        {
            SourceId = id;
            OnPropertyChanged(nameof(Targets));
        };
        _manager.SessionsChanged += (_, _) =>
        {
            if (SourceId is { } id && _manager.Find(id) is null)
                SourceId = _manager.ActiveSessionId;
            OnPropertyChanged(nameof(Targets));
        };
        SourceId = _manager.ActiveSessionId;
    }

    public void AttachTimeline(TimelineViewModel timeline)
    {
        if (_timeline is not null)
            _timeline.FramePublished -= OnFrame;
        _timeline = timeline;
        timeline.FramePublished += OnFrame;
    }

    public IReadOnlyList<SessionOption> Targets => _manager.Sessions.Select(s => new SessionOption(s.Id, s.Name)).ToArray();

    public SessionOption? SelectedSource
    {
        get => Targets.FirstOrDefault(o => o.Id == SourceId);
        set
        {
            SourceId = value?.Id;
            OnPropertyChanged();
        }
    }

    partial void OnSourceIdChanged(ushort? value) => OnPropertyChanged(nameof(SelectedSource));

    public IReadOnlyList<string> SentenceTypes { get; } = ["全部", "GGA", "RMC", "GSV"];

    private void OnFrame(Frame frame)
    {
        if (SourceId is { } id && id != frame.SessionId)
            return;
        ApplyText(Encoding.ASCII.GetString(frame.Payload.ToArray()));
    }

    [RelayCommand]
    private void ParseLine() => ApplyText(ManualLine);

    [RelayCommand]
    private void Refresh() => ApplyText(_lastText.Length > 0 ? _lastText : ManualLine);

    [RelayCommand]
    private void ClearLog()
    {
        _logLines.Clear();
        ParseLogText = "#自动接收 GPS/NMEA 字符串数据，并解析定位数据......";
    }

    [RelayCommand]
    private void ClearInfo()
    {
        _infoLines.Clear();
        FixHistoryText = "等待定位数据...";
    }

    private void ApplyText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        _lastText = text;
        foreach (string rawLine in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            AppendLog($"[{stamp}] {line}");
            if (!_parser.TryParse(line, out NmeaFix? fix) || fix is null)
            {
                AppendInfo(">>[无效] 校验失败或无法识别的句子");
                StatusMessage = $"有效 {_parser.ValidCount} 无效 {_parser.InvalidCount}";
                continue;
            }

            if (SelectedType != "全部" && fix.SentenceType != SelectedType)
            {
                AppendInfo($">>[跳过 {fix.SentenceType}] 当前筛选：{SelectedType}");
                continue;
            }

            ApplyFix(fix, stamp);
            StatusMessage = $"有效 {_parser.ValidCount} 无效 {_parser.InvalidCount}";
        }
    }

    private void ApplyFix(NmeaFix fix, string stamp)
    {
        if (fix.Latitude is { } lat)
            LatitudeText = lat.ToString("F6", CultureInfo.InvariantCulture);
        if (fix.Longitude is { } lon)
            LongitudeText = lon.ToString("F6", CultureInfo.InvariantCulture);
        if (fix.SpeedKph is { } speed)
            SpeedText = speed.ToString("F1", CultureInfo.InvariantCulture) + " km/h";
        if (fix.CourseDegrees is { } course)
            CourseText = course.ToString("F2", CultureInfo.InvariantCulture);
        if (fix.SatelliteCount is { } satellites)
            SatelliteText = satellites.ToString(CultureInfo.InvariantCulture);
        if (fix.AltitudeMeters is { } altitude)
            AltitudeText = altitude.ToString("F1", CultureInfo.InvariantCulture) + " m";
        if (!string.IsNullOrWhiteSpace(fix.TimeText))
            TimeText = FormatFixTime(fix.DateText, fix.TimeText);

        DetailText = string.Join('\n',
            $"时间  {TimeText}",
            $"经度  {LongitudeText}",
            $"纬度  {LatitudeText}",
            $"航向  {CourseText}",
            $"速度  {SpeedText}",
            $"卫星  {SatelliteText}",
            $"海拔  {AltitudeText}");

        AppendInfo($">>时间  {TimeText}");
        AppendInfo($">>经度  {LongitudeText}");
        AppendInfo($">>纬度  {LatitudeText}");
        AppendInfo($">>航向  {CourseText}");
        AppendInfo($">>速度  {SpeedText}");

        if (fix.Latitude is not null && fix.Longitude is not null)
        {
            UpdateMap(fix.Longitude.Value, fix.Latitude.Value);
            AppendFixHistory(stamp, fix.Longitude.Value, fix.Latitude.Value);
        }
    }

    private static string FormatFixTime(string dateText, string timeText)
    {
        if (string.IsNullOrWhiteSpace(timeText))
            return "—";
        if (string.IsNullOrWhiteSpace(dateText)
            || !DateTime.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime date))
            return timeText;

        string digits = timeText.Length >= 6 ? timeText[..6] : timeText;
        if (!DateTime.TryParseExact(digits, "HHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime clock))
            return timeText;

        DateTime utc = new(date.Year, date.Month, date.Day, clock.Hour, clock.Minute, clock.Second, DateTimeKind.Utc);
        return utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    private void UpdateMap(double longitude, double latitude)
    {
        double x = (longitude - MinLongitude) / (MaxLongitude - MinLongitude);
        double y = (MaxLatitude - latitude) / (MaxLatitude - MinLatitude);
        MapLeft = Math.Clamp(x, 0, 1) * (MapWidth - 12) + 6;
        MapTop = Math.Clamp(y, 0, 1) * (MapHeight - 12) + 6;
        MapLocationText = "location\n" +
            $"lng = {longitude.ToString("F6", CultureInfo.InvariantCulture)}\n" +
            $"lat = {latitude.ToString("F6", CultureInfo.InvariantCulture)}";
        MapCoordinateHeader = $"{longitude.ToString("F6", CultureInfo.InvariantCulture)}  " +
            $"{latitude.ToString("F6", CultureInfo.InvariantCulture)}";
    }

    private void AppendFixHistory(string stamp, double longitude, double latitude)
    {
        string line = $"[{stamp[..19]}] {longitude.ToString("F6", CultureInfo.InvariantCulture)}," +
            latitude.ToString("F6", CultureInfo.InvariantCulture);
        AppendInfo(line);
    }

    private void AppendInfo(string line)
    {
        _infoLines.Add(line);
        if (_infoLines.Count > LogLimit)
            _infoLines.RemoveRange(0, _infoLines.Count - LogLimit);
        FixHistoryText = string.Join('\n', _infoLines);
    }

    private void AppendLog(string line)
    {
        _logLines.Add(line);
        if (_logLines.Count > LogLimit)
            _logLines.RemoveRange(0, _logLines.Count - LogLimit);
        ParseLogText = string.Join('\n', _logLines);
    }

    public void Dispose()
    {
        if (_timeline is not null)
            _timeline.FramePublished -= OnFrame;
    }
}
