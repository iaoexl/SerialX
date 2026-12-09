using System.Text.RegularExpressions;
using Xunit;

namespace SerialX.Arch.Tests;

/// <summary>
/// 仓库规则检查。这些规则靠人记是记不住的，必须由 CI 拦。
/// </summary>
public sealed class RepoRuleTests
{
    [Theory]
    [InlineData("contracts/VERSION")]
    [InlineData("contracts/serialx.proto")]
    [InlineData("contracts/capture-spec.md")]
    [InlineData("contracts/schemas/session.schema.json")]
    public void RequiredFile_MustExist(string relativePath)
    {
        Assert.True(File.Exists(RepoFiles.Path(relativePath)), $"缺少文件：{relativePath}");
    }

    [Fact]
    public void PackageVersions_MustNotFloat()
    {
        var props = File.ReadAllText(RepoFiles.Path("Directory.Packages.props"));

        // 禁止 Version="*"、"1.*"、"[1.0,)" 这类浮动写法。
        var floating = Regex.Matches(props, "Version=\"(?<v>[^\"]*)\"")
            .Select(m => m.Groups["v"].Value)
            .Where(v => v.Contains('*', StringComparison.Ordinal)
                        || v.Contains('[', StringComparison.Ordinal)
                        || v.Contains('(', StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(floating);
    }

    [Fact]
    public void PackageVersions_MustBeExactTriples()
    {
        var props = File.ReadAllText(RepoFiles.Path("Directory.Packages.props"));

        var versions = Regex.Matches(props, "Version=\"(?<v>[^\"]*)\"")
            .Select(m => m.Groups["v"].Value)
            .ToArray();

        Assert.NotEmpty(versions);
        Assert.All(versions, v => Assert.Matches(@"^\d+\.\d+\.\d+([.-][0-9A-Za-z.-]+)?$", v));
    }

    [Fact]
    public void ProjectFiles_MustNotPinLocalVersions()
    {
        // 版本只允许出现在 Directory.Packages.props 里，csproj 中出现 Version= 视为违规。
        var offenders = Directory
            .EnumerateFiles(RepoFiles.Root, "*.csproj", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(p => Regex.IsMatch(File.ReadAllText(p), "<PackageReference[^>]*Version="))
            .Select(Path.GetFileName)
            .ToArray();

        Assert.Empty(offenders);
    }
}
