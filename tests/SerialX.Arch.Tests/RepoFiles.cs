namespace SerialX.Arch.Tests;

/// <summary>在测试运行时定位仓库根目录。</summary>
internal static class RepoFiles
{
    /// <summary>仓库根目录绝对路径。</summary>
    public static readonly string Root = Locate();

    /// <summary>把仓库相对路径转成绝对路径（不检查存在性）。</summary>
    public static string Path(string relativePath)
        => System.IO.Path.Combine(Root, relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar));

    private static string Locate()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "SerialX.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("未能从测试输出目录向上找到 SerialX.sln");
    }
}
