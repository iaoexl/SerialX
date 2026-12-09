namespace SerialX.Automation;

/// <summary>
/// 脚本子进程的启动参数。脚本按<b>不可信代码</b>对待：独立进程、资源受限、可强杀。
/// </summary>
public sealed record ScriptHostOptions
{
    /// <summary>CPython 可执行文件路径。随安装包分发，不依赖系统 Python。</summary>
    public required string PythonPath { get; init; }

    /// <summary>脚本工作目录。</summary>
    public required string WorkingDirectory { get; init; }

    /// <summary>单次脚本执行的超时。默认 5 分钟。</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>内存上限（MB）。超出时由宿主强制终止。0 表示不限。</summary>
    public int MemoryLimitMb { get; init; } = 512;

    /// <summary>允许脚本访问网络。默认关闭，需用户在界面显式授权。</summary>
    public bool AllowNetwork { get; init; }

    /// <summary>允许脚本读写文件。默认关闭。</summary>
    public bool AllowFileSystem { get; init; }
}
