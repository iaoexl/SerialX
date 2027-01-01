namespace SerialX.Core;

/// <summary>产品版本信息。UI、CLI、报告均从此处取，不得各自硬编码。</summary>
public static class SerialXInfo
{
    /// <summary>产品名。</summary>
    public const string ProductName = "SerialX";

    /// <summary>
    /// 产品版本，取自程序集版本（由 <c>Directory.Build.props</c> 的 <c>Version</c> 唯一维护，当前 0.0.4）。
    /// </summary>
    public static string Version =>
        typeof(SerialXInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
