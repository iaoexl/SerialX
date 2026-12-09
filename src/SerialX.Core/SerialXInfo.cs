namespace SerialX.Core;

/// <summary>产品与契约的版本信息。UI、CLI、报告均从此处取，不得各自硬编码。</summary>
public static class SerialXInfo
{
    /// <summary>产品名。</summary>
    public const string ProductName = "SerialX";

    /// <summary>
    /// 契约版本，必须与 <c>contracts/VERSION</c> 完全一致。
    /// 由 <c>SerialX.Core.Tests</c> 的一致性测试校验，不一致即构建失败。
    /// </summary>
    public const string ContractVersion = "1.0.1";
}
