using SerialX.App.Services;
using Xunit;

namespace SerialX.App.Tests;

public sealed class UpdateServiceTests
{
    [Theory]
    [InlineData("0.0.3", "0.0.3", false)]
    [InlineData("0.0.3", "0.0.4", true)]
    [InlineData("0.0.3", "0.1.0", true)]
    [InlineData("0.0.3", "1.0.0", true)]
    [InlineData("0.0.3", "0.0.2", false)]
    [InlineData("0.9.9", "0.10.0", true)]
    [InlineData("v0.0.3", "0.0.5", true)]
    [InlineData("0.0.3", "invalid", false)]
    public void IsNewerThan_ComparesSemVer(string current, string remote, bool expected)
    {
        Assert.Equal(expected, new UpdateResult(remote, null).IsNewerThan(current));
    }

    [Fact]
    public void ErrorResult_IsNotNewer()
    {
        Assert.False(new UpdateResult(null, "timeout").IsNewerThan("0.0.3"));
    }

    [Theory]
    [InlineData(UpdateFeed.GitHub, "https://github.com/iaoexl/SerialX/releases")]
    [InlineData(UpdateFeed.Cnb, "https://cnb.cool/iaoexl/techtest/SerialX/-/releases")]
    public void ReleaseUrl_MatchesReadme(UpdateFeed feed, string expected)
    {
        Assert.Equal(expected, UpdateService.ReleaseUrl(feed));
    }

    [Fact]
    public void AppSettings_DefaultsToAutoCheckEnabled()
    {
        var settings = new AppSettings();

        Assert.True(settings.AutoCheckUpdate);
        Assert.Equal(UpdateFeed.GitHub, settings.UpdateFeed);
        Assert.True(settings.ShouldCheck(DateTime.UtcNow));
    }

    [Fact]
    public void AppSettings_ThrottlesAndPersists()
    {
        string path = Path.Combine(Path.GetTempPath(), $"serialx-settings-{Guid.NewGuid():N}.json");
        try
        {
            DateTime now = DateTime.UtcNow;
            AppSettings saved = new AppSettings().WithAutoCheck(true, UpdateFeed.Cnb).MarkChecked(now).SaveAndReturn(path);

            Assert.Equal(TimeSpan.FromHours(1), AppSettings.CheckInterval);
            Assert.False(saved.ShouldCheck(now.AddMinutes(59)));
            Assert.True(saved.ShouldCheck(now.AddHours(1)));

            AppSettings loaded = AppSettings.Load(path);
            Assert.True(loaded.AutoCheckUpdate);
            Assert.Equal(UpdateFeed.Cnb, loaded.UpdateFeed);
            Assert.Equal(now, loaded.LastAutoCheckUtc);

            AppSettings disabled = loaded.WithAutoCheck(false, UpdateFeed.Cnb).SaveAndReturn(path);
            Assert.False(disabled.ShouldCheck(now.AddDays(2)));
            Assert.False(AppSettings.Load(path).AutoCheckUpdate);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void AppSettings_LoadHandlesMissingOrCorruptFile()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"serialx-settings-{Guid.NewGuid():N}");
        string path = Path.Combine(dir, "settings.json");
        Directory.CreateDirectory(dir);
        try
        {
            Assert.True(AppSettings.Load(path).AutoCheckUpdate);
            File.WriteAllText(path, "{not json");
            Assert.True(AppSettings.Load(path).AutoCheckUpdate);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
