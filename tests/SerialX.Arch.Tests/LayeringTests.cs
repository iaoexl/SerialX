using System.Reflection;
using System.Xml.Linq;
using Xunit;

namespace SerialX.Arch.Tests;

/// <summary>
/// 分层强制检查。
/// <para>
/// 检查分两层，各自解决不同问题：
/// <list type="bullet">
/// <item><b>csproj 声明图</b>——管"谁被允许依赖谁"。这是权威来源，因为未使用的
/// ProjectReference 不会出现在程序集元数据里，只看元数据会漏判。</item>
/// <item><b>程序集元数据</b>——管"实际用了什么"，用于发现通过包或反射绕过声明的引用。</item>
/// </list>
/// </para>
/// </summary>
public sealed class LayeringTests
{
    private static readonly string[] UiFrameworks =
    [
        "Avalonia",
        "Avalonia.Base",
        "Avalonia.Controls",
        "PresentationFramework",
        "System.Windows.Forms",
        "System.Windows",
        "Microsoft.WinUI",
    ];

    [Fact]
    public void Core_ProjectMustNotDeclareHigherLayerOrUiReferences()
    {
        var core = ProjectGraph.Load("SerialX.Core");

        Assert.DoesNotContain("SerialX.Automation", core.ProjectReferences);
        Assert.DoesNotContain("SerialX.App", core.ProjectReferences);
        Assert.DoesNotContain("SerialX.Cli", core.ProjectReferences);
        Assert.DoesNotContain(core.PackageReferences, IsUiPackage);
    }

    [Fact]
    public void Automation_ProjectMustNotDeclareUiReferences()
    {
        var automation = ProjectGraph.Load("SerialX.Automation");

        Assert.DoesNotContain("SerialX.App", automation.ProjectReferences);
        Assert.DoesNotContain("SerialX.Cli", automation.ProjectReferences);
        Assert.DoesNotContain(automation.PackageReferences, IsUiPackage);
    }

    [Fact]
    public void Automation_ProjectMustReferenceCore()
    {
        var automation = ProjectGraph.Load("SerialX.Automation");
        Assert.Contains("SerialX.Core", automation.ProjectReferences);
    }

    [Fact]
    public void App_ProjectMustReferenceCoreAndAutomation()
    {
        var app = ProjectGraph.Load("SerialX.App");

        Assert.Contains("SerialX.Core", app.ProjectReferences);
        Assert.Contains("SerialX.Automation", app.ProjectReferences);
    }

    [Fact]
    public void Cli_ProjectMustNotReferenceUi()
    {
        var cli = ProjectGraph.Load("SerialX.Cli");

        Assert.DoesNotContain("SerialX.App", cli.ProjectReferences);
        Assert.DoesNotContain(cli.PackageReferences, IsUiPackage);
    }

    [Fact]
    public void Core_AssemblyMustNotReferenceUiFrameworks()
    {
        var refs = ReferencesOf("SerialX.Core");
        Assert.DoesNotContain(refs, r => UiFrameworks.Contains(r, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void Core_MustRemainHeadless()
    {
        // Core 里不允许出现 gRPC / AspNetCore 宿主，保持"纯库"属性。
        var refs = ReferencesOf("SerialX.Core");

        Assert.DoesNotContain(refs, r => r.Contains("AspNetCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.Contains("Grpc", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsUiPackage(string packageId)
        => packageId.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase);

    private static string[] ReferencesOf(string assemblyName)
    {
        var assembly = Assembly.Load(assemblyName);
        return assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();
    }

    /// <summary>从 csproj 读出的依赖声明。</summary>
    private sealed record ProjectGraph(
        string Name,
        IReadOnlyList<string> ProjectReferences,
        IReadOnlyList<string> PackageReferences)
    {
        public static ProjectGraph Load(string projectName)
        {
            var csproj = Directory
                .EnumerateFiles(RepoFiles.Root, $"{projectName}.csproj", SearchOption.AllDirectories)
                .FirstOrDefault(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

            Assert.True(csproj is not null, $"找不到 {projectName}.csproj");

            var doc = XDocument.Load(csproj!);

            var projects = doc.Descendants()
                .Where(e => e.Name.LocalName == "ProjectReference")
                .Select(e => (string?)e.Attribute("Include") ?? string.Empty)
                .Select(p => Path.GetFileNameWithoutExtension(p.Replace('\\', Path.DirectorySeparatorChar)))
                .Where(n => n.Length > 0)
                .ToArray();

            var packages = doc.Descendants()
                .Where(e => e.Name.LocalName == "PackageReference")
                .Select(e => (string?)e.Attribute("Include") ?? string.Empty)
                .Where(n => n.Length > 0)
                .ToArray();

            return new ProjectGraph(projectName, projects, packages);
        }
    }
}
