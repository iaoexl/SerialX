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
}
