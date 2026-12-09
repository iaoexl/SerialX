using Xunit;

namespace SerialX.Core.Tests;

/// <summary>
/// 契约一致性测试：代码里的版本常量必须与 <c>contracts/VERSION</c> 一致。
/// 这条测试存在的意义是：版本号是唯一真相，任何一处手改都必须同步另一处。
/// </summary>
public sealed class ContractVersionTests
{
    [Fact]
    public void ContractVersion_MatchesContractsFile()
    {
        var versionFile = RepoFiles.Find("contracts/VERSION");
        var expected = File.ReadAllText(versionFile).Trim();

        Assert.Equal(SerialXInfo.ContractVersion, expected);
    }

    [Fact]
    public void ContractVersion_IsSemVer()
    {
        var parts = SerialXInfo.ContractVersion.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.All(parts, p => Assert.True(int.TryParse(p, out _), $"'{p}' 不是数字"));
    }
}
