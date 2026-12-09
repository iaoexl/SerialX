# SerialX

<p align="center">
<b>跨平台串口 / 网络调试工作台</b><br>
<sub>面向嵌入式工程师 · 多会话并发 · 波形 · 抓包 · 自动化脚本 · 协议一致性校验</sub>
</p>

<p align="center">
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-10%20LTS-512BD4" alt=".NET 10 LTS"></a>
  <a href="https://avaloniaui.net/"><img src="https://img.shields.io/badge/Avalonia-12.2.1-orange" alt="Avalonia 12.2.1"></a>
  <a href="https://www.python.org/"><img src="https://img.shields.io/badge/CPython-3.12.10-blue" alt="CPython 3.12.10"></a>
  <a href="contracts/VERSION"><img src="https://img.shields.io/badge/Contracts-1.0.0-green" alt="Contracts 1.0.0"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-yellow.svg" alt="MIT License"></a>
</p>

---

> **SerialX** 是替代 Cutecom / Termite / QModMaster 的调试工作台。
> 单一应用内并行调试 **串口 / TCP Client / TCP Server / UDP / MQTT / 虚拟回环**，支持实时波形、原生 `.sxcap` 抓包回放、CPython 自动化脚本、JT808 / NMEA GPS / Modbus / ISP 等协议工具与协议一致性校验。

---

## ✨ 特性

### 🔌 多传输并发
| 传输 | 说明 |
|---|---|
| 串口 | `System.IO.Ports`，1200–6 Mbps，标准波特率下拉 |
| TCP Client | 自动/指定本地绑定地址、断线重连、连接超时 |
| TCP Server | 多客户端广播、心跳超时清理、会话级 RX |
| UDP | 收发独立端口 |
| MQTT | MQTTnet 5.x，发布/订阅主题、ClientId、账号、QoS、断线重连 |
| 虚拟回环 | `VirtualLoopbackTransport`，无硬件自测 |

### ✂️ 四种分帧策略
| 分帧器 | 参数 | 场景 |
|---|---|---|
| `IdleFramer` | 空闲间隔 `gapMs`、最大帧长 `maxFrame` | 通用串口（默认 20 ms） |
| `DelimiterFramer` | 分隔符、是否保留分隔符 | AT 指令、文本协议 |
| `FixedLengthFramer` | 固定长度 | 定长报文 |
| `LengthFieldFramer` | 头偏移 / 长度字长 / 字节序 / 是否含帧头 | Modbus-TCP 等二进制协议 |

左侧会话设置可配置分帧方式、接收/发送区、重连、超时、心跳、最大包长与分包时间；已关闭的标签保留配置供修改并可复用原编号重开。目标会话在下拉框中统一显示为 `编号:名称`（例如 `1:新会话`）。

### 🧰 工具箱页签
数据转换 / HEX-BIN / CRC 校验 / 校验和 / 帧统计 / 波形 / 数据透传 / GSM AT-PDU / 抓包回放 / 脚本 / 协议校验(JT808 / NMEA GPS / Modbus / ISP) / 自动应答与触发器规则 / 快捷指令 / ASCII 表 / 批量发送 / 历史发送。

### 📈 实时波形
- ScottPlot 5 Avalonia 原生控件
- 抽稀渲染，UI 积压不反压采集链路；显示副本丢弃不影响落盘与计数

### 💾 原生抓包 `.sxcap`
- 文件头 + 会话表 + 记录区 + 尾部索引，小端手写 `BinaryPrimitives`，规范见 [`contracts/capture-spec.md`](contracts/capture-spec.md)
- 支持 `capture info` / `capture convert`（CSV / PCAPNG / HEX）
- 录制支持环形覆写

### 🤖 Python 自动化
- CPython 3.12.10 embeddable 子进程，JSON-RPC 2.0 单条 stdio 管道
- 脚本崩溃不带走主程序；用例 YAML 批量执行并生成 HTML 报告
- 脚本侧 SDK 见 `python/serialx/serialx.py` 与 `.pyi` 类型存根

### 🏗️ 工程质量
- 分层由 csproj 引用与 `SerialX.Arch.Tests` 双重保证；`SerialX.Core` 零 UI 依赖
- 依赖版本在 `Directory.Packages.props` 精确锁定
- 唯一验证入口 `scripts/verify.ps1` / `scripts/verify.sh`
- 契约变更须 bump `contracts/VERSION` 并通过 `scripts/check-contracts.ps1`

---

## 🚀 快速开始

### 前置条件
| 工具 | 版本 |
|---|---|
| .NET SDK | 10.0.404（由 `global.json` 锁定，`rollForward: latestFeature`） |
| 操作系统 | Windows 10+ / glibc 2.31+ / macOS 12+ |
| PowerShell | Windows PowerShell 5.1+ 或 PowerShell 7+（运行 `scripts/verify.ps1`） |

### 获取与构建
```powershell
git clone https://cnb.cool/iaoexl/techtest/SerialX.git
cd SerialX

# 下载并解压 CPython 3.12.10 embeddable 到 python/runtime（不入库）
pwsh scripts/fetch-python-runtime.ps1 -Force

# 构建
dotnet build SerialX.sln -c Release -warnaserror

# 启动 GUI
dotnet run --project src/SerialX.App -c Release
```

> `-Force` 仅在 `python/runtime` 只有占位文件时需要；脚本会校验下载包的 MD5（`fe8ef205f2e9c3ba44d0cf9954e1abd3`）并写出 `artifacts/preview/python-runtime-manifest.json`。

### 无头 CLI
```powershell
# 版本与能力
dotnet run --project src/SerialX.Cli -c Release -- --info

# 抓包信息 / 导出
dotnet run --project src/SerialX.Cli -c Release -- capture info tests/golden/sample.sxcap
dotnet run --project src/SerialX.Cli -c Release -- capture convert tests/golden/sample.sxcap out.csv csv

# 回放 / 执行用例
dotnet run --project src/SerialX.Cli -c Release -- replay tests/golden/sample.sxcap
dotnet run --project src/SerialX.Cli -c Release -- run tests/golden/cases/modbus_basic.yaml
```

### 一键验证
```powershell
# format → build(warnaserror) → Core.Tests → Integration.Tests → Arch.Tests → 契约检查
pwsh scripts/verify.ps1

# App.Tests 不在 verify.ps1 内，需单独执行
dotnet test tests/SerialX.App.Tests -c Release --no-build
```

### 预览包
当前预览包位于 `artifacts/preview/`：
- `win-x64-main-v6` —— 基于合并后的 `main` 构建，自包含、内嵌 CPython 3.12.10，含 `manifest.json` 与 SHA256 校验记录。
- 预览目录为免安装 zip 形态，未签名、无安装包；正式安装包/签名/公证仍属后续阶段。

---

## 🏗️ 架构

### 分层引用（由编译器强制）
```
SerialX.App  ─┐
SerialX.Cli  ─┼──▶ SerialX.Automation ──▶ SerialX.Core
              └──────────────────────────▶ SerialX.Core
```

`SerialX.Core` 包含：传输（serial / tcp / udp / mqtt / loopback）、分帧、协议编解码（Modbus / JT808 / NMEA / ISP / Rules）、抓包读写、Session 与规则引擎。

> **Core 零 UI 铁律**：不得引用 Avalonia / Automation / App / Cli，违反即 `SerialX.Arch.Tests` 失败。

### 读循环与背压
```
每会话一个 async Task：
  transport.ReadAsync → framer.Append → TryReadFrame
    → recorder.Append（同步落盘）→ rules.Apply → displayChannel.TryWrite（DropOldest）
UI 侧 16 ms 定时器批量 Drain 后一次渲染；积压时只丢显示副本，不丢计数与落盘。
```

高频统计事件在标签栏合并为单次 UI 刷新；TCP Server 客户端 I/O 失败会关闭并注销连接，广播跳过失效客户端继续投递。

---

## 📂 项目结构
```
serialx/
├─ SerialX.sln                       解决方案（verify 使用）
├─ Directory.Build.props             统一 net10.0 / C# 14 / Nullable / TreatWarningsAsErrors
├─ Directory.Packages.props          中央包版本锁定
├─ global.json                       .NET SDK + Microsoft.Testing.Platform
├─ contracts/                        proto / capture-spec / schemas / VERSION
├─ src/
│  ├─ SerialX.Core/                   传输 · 分帧 · 协议 · 抓包 · Session（零 UI）
│  ├─ SerialX.Automation/             Python 沙箱 · JSON-RPC · 用例 runner
│  ├─ SerialX.Cli/                    无头入口
│  └─ SerialX.App/                    Avalonia 界面（Views / ViewModels / Models / Assets）
├─ python/
│  ├─ runtime/                       CPython 3.12 embeddable（脚本下载，不入库）
│  └─ serialx/                       脚本侧 SDK 与类型存根
├─ tests/
│  ├─ SerialX.Core.Tests/             单元 + golden 对拍
│  ├─ SerialX.Integration.Tests/      集成（本机 socket / CLI）
│  ├─ SerialX.App.Tests/              视图模型/UI 行为
│  ├─ SerialX.Arch.Tests/             分层规则
│  └─ golden/                        报文 / 抓包 / 脚本 / YAML 样本
├─ scripts/                          verify.* / check-contracts.* / fetch-python-runtime.ps1
└─ artifacts/preview/                本地预览包与 manifest
```

---

## 🛠️ 技术栈
| 层 | 选型 | 锁定版本 |
|---|---|---|
| 语言 / 运行时 | C# 14 / .NET 10 LTS | SDK `10.0.404` |
| UI | Avalonia + XAML + MVVM | `12.2.1` |
| MVVM | CommunityToolkit.Mvvm | `8.4.2` |
| 波形 | ScottPlot.Avalonia | `5.1.59` |
| 串口 | System.IO.Ports | `10.0.15` |
| MQTT | MQTTnet | `5.2.0.1603` |
| DI / 日志 | Microsoft.Extensions.DependencyInjection / Logging + Serilog | `10.0.15` / `4.4.1` |
| YAML | YamlDotNet | `16.3.0` |
| JSON | System.Text.Json（source generator） | 随 .NET 10 |
| 脚本 | CPython embeddable | `3.12.10` |
| 测试 | xUnit v3 + Microsoft.Testing.Platform | `4.0.3` |

**已移除、不要加回**：`Avalonia.Diagnostics`、`Microsoft.NET.Test.Sdk`、`xunit.runner.visualstudio`。

---

## 📖 文档
| 文档 | 内容 |
|---|---|
| [`contracts/`](contracts/) | 契约、`capture-spec.md`、JSON Schema、`VERSION` |

---

## 🤝 贡献
1. `pwsh scripts/verify.ps1` 全绿，并在 PR 描述中贴完整输出。
2. 提交信息格式：`<type>(<task-id>)[<tool>]: <50 字以内描述>`。

> 契约变更只能由架构负责人执行并 bump `contracts/VERSION`；不确定时先查 `contracts/`，仍无结论则提 issue 给维护者，不要猜。

---

## 📝 许可证
[SerialX 采用 MIT License](LICENSE)。仓库自身代码与文档按 MIT 授权；随包分发的第三方组件（.NET / Avalonia / ScottPlot / MQTTnet / Serilog / CommunityToolkit.Mvvm 等）沿用各自许可，内嵌 CPython 运行时采用 PSF License，其许可证文本随运行时目录分发。

<!-- 项目主页与镜像入口见 SPONSOR.md 与各托管平台仓库设置。 -->

<!--
## 你可以在这些地方找到我 (Find Me Here)

<p align="center">
  <a href="https://gitcode.com/techtest/SerialX.git" target="_blank" rel="noopener">
    <img src="images/6e5e33151cf7d4b69bc75e984af332d9.png" width="18" height="18" alt="GitCode">&nbsp;GitCode
  </a>
  <span style="color: #999;">&nbsp;/&nbsp;</span>
  <a href="https://atomgit.com/techtest/SerialX.git" target="_blank" rel="noopener">&nbsp;AtomGit
  </a>
  &nbsp;&nbsp;
  <a href="https://cnb.cool/iaoexl/techtest/SerialX.git" target="_blank" rel="noopener">
    <img src="images/204dc4444f152572ee9977c2ee15b1e4.png" width="18" height="18" alt="腾讯云 CNB">&nbsp;腾讯云 CNB
  </a>
  &nbsp;&nbsp;
  <a href="https://github.com/iaoexl/SerialX.git" target="_blank" rel="noopener">
    <img src="images/c31718c62908f5248d95dff0fe0c96f7.png" width="18" height="18" alt="GitHub">&nbsp;GitHub
  </a>
  &nbsp;&nbsp;
  <a href="https://gitee.com/techtest/SerialX.git" target="_blank" rel="noopener">
    <img src="images/2765d9743c9a0ddfdf7a9bd9df4cab82.png" width="18" height="18" alt="Gitee">&nbsp;Gitee
  </a>
</p>

## 支持这个项目（Support This Project）

如果这个项目对你有帮助，欢迎[赞助支持](SPONSOR.md)。
-->