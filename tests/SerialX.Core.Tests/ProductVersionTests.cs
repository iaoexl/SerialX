using System.Text.RegularExpressions;
using Xunit;

namespace SerialX.Core.Tests;

/// <summary>
/// 版本一致性测试：程序集版本必须与 <c>Directory.Build.props</c> 的 <c>Version</c> 一致。
/// 唯一真相在 Directory.Build.props，任何一处手改都必须同步。
/// </summary>
public sealed class ProductVersionTests
{
    [Fact]
    public void Version_MatchesBuildProps()
    {
        var props = File.ReadAllText(RepoFiles.Find("Directory.Build.props"));
        var match = Regex.Match(props, @"<Version>(?<v>[^<]+)</Version>");
        Assert.True(match.Success, "Directory.Build.props 缺少 Version");

        Assert.Equal(match.Groups["v"].Value.Trim(), SerialXInfo.Version);
    }

    [Fact]
    public void Version_IsSemVer()
    {
        var parts = SerialXInfo.Version.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.All(parts, p => Assert.True(int.TryParse(p, out _), $"'{p}' 不是数字"));
    }
}
