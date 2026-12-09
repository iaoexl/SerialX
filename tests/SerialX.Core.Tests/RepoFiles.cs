namespace SerialX.Core.Tests;

/// <summary>
/// 在测试运行时定位仓库根目录。不依赖当前工作目录，避免 IDE 与 CI 下行为不一致。
/// </summary>
internal static class RepoFiles
{
    private static readonly string Root = Locate();

    /// <summary>把仓库相对路径解析为绝对路径，找不到时抛 <see cref="FileNotFoundException"/>。</summary>
    public static string Find(string relativePath)
    {
        var full = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(full))
        {
            throw new FileNotFoundException($"仓库文件缺失：{relativePath}（根目录推断为 {Root}）", full);
        }

        return full;
    }

    private static string Locate()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SerialX.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("未能从测试输出目录向上找到 SerialX.sln");
    }
}
