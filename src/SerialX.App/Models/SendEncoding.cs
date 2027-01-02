namespace SerialX.App.Models;

/// <summary>发送区负载编码，与 MQTTX 的编码选项一致。</summary>
public enum SendEncoding
{
    /// <summary>按 UTF-8 直接发送输入文本。</summary>
    Plaintext = 0,

    /// <summary>校验 JSON 后按 UTF-8 发送原文。</summary>
    Json = 1,

    /// <summary>将 Base64 文本解码为字节。</summary>
    Base64 = 2,

    /// <summary>将十六进制文本解码为字节。</summary>
    Hex = 3,

    /// <summary>将 JSON 输入编码为 CBOR 二进制。</summary>
    Cbor = 4,

    /// <summary>将 JSON 输入编码为 MessagePack 二进制。</summary>
    MsgPack = 5,
}
