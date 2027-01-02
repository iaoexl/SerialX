using System.Text.Json;
using System.Text.Json.Serialization;

namespace SerialX.App.Services;

/// <summary>用户偏好设置，持久化到 LocalApplicationData/SerialX/settings.json。</summary>
public sealed record AppSettings
{
    [JsonPropertyName("autoCheckUpdate")]
    public bool AutoCheckUpdate { get; init; } = true;

    [JsonPropertyName("updateFeed")]
    public UpdateFeed UpdateFeed { get; init; } = UpdateFeed.GitHub;

    [JsonPropertyName("lastAutoCheckUtc")]
    public DateTime? LastAutoCheckUtc { get; init; }

    [JsonPropertyName("dismissedVersion")]
    public string? DismissedVersion { get; init; }

    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    /// <summary>自动检查的最小间隔（每小时一次，启动时仍会触发检测）。</summary>
    public static TimeSpan CheckInterval => TimeSpan.FromHours(1);

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SerialX",
        "settings.json");

    public bool ShouldCheck(DateTime utcNow) =>
        AutoCheckUpdate && (LastAutoCheckUtc is null || utcNow - LastAutoCheckUtc.Value >= CheckInterval);

    public static AppSettings Load(string? path = null)
    {
        string target = path ?? FilePath;
        try
        {
            if (!File.Exists(target))
                return new AppSettings();
            AppSettings? settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(target));
            return settings ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public void Save(string? path = null)
    {
        string target = path ?? FilePath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, JsonSerializer.Serialize(this, SerializerOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 设置写入失败不应影响程序运行。
        }
    }

    public AppSettings WithAutoCheck(bool enabled, UpdateFeed feed) =>
        this with { AutoCheckUpdate = enabled, UpdateFeed = feed };

    public AppSettings MarkChecked(DateTime utcNow, string? dismissedVersion = null) =>
        this with { LastAutoCheckUtc = utcNow, DismissedVersion = dismissedVersion ?? DismissedVersion };

    public AppSettings SaveAndReturn(string? path = null)
    {
        Save(path);
        return this;
    }
}
