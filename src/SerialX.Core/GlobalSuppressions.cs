using System.Diagnostics.CodeAnalysis;

// 本文件只用于放置带理由的定点抑制。
// 规则：一条抑制必须写明为什么不能改代码，而不是为什么懒得改。
// 禁止在这里塞 CA 系列的大范围屏蔽——要屏蔽就先讨论是不是设计有问题。

[assembly: SuppressMessage(
    "Naming",
    "CA1711:Identifiers should not have incorrect suffix",
    Justification = "FrameFlags 是线格式契约名（对应 contracts/serialx.proto 的 FrameFlags 与 .sxcap 的 flags 字节），改名会让代码与规范脱节。",
    Scope = "type",
    Target = "~T:SerialX.Core.FrameFlags")]
