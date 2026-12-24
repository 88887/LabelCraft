# LabelCraft

面向 Windows 产线与仓库场景的工业标签条码设计与打印软件，提供 **WPF 桌面端**、**双目标 C# 打印 SDK**（`.NET Framework 4.7.2` / `.NET 10`）以及**本地 MCP 标签服务**（独立 stdio 与桌面端内嵌本机回环 Streamable HTTP）。

当前版本：`1.0.0`（见 [Directory.Build.props](Directory.Build.props)）· 业务术语以 [CONTEXT.md](CONTEXT.md) 为准。

---

## 核心特性

- **双模式 WPF 桌面端（`LabelCraft.Desktop`）**
  - 默认启动进入**模板设计模式**，支持一键免密切换至**日常打印模式**（只读防误触，隐藏设计入口）。
  - 提供毫米双标尺、画布缩放（`25%–400%` 与适应视口）、参考网格与吸附辅助线、多模板标签页、左侧数据源与画布对象树联动、多选六向对齐与等距分布、四向旋转（`0° / 90° / 180° / 270°`）及多列标签排布落位示意。
- **高保真渲染、12 种条码与矢量形状（`LabelCraft.Rendering`）**
  - 基于 SkiaSharp 与 ZXing.Net，按目标打印机原生 DPI 做 1:1 像素对齐与 1bpp 纯黑白二值输出。
  - 支持 12 种基线码制：`Code 128`、`GS1-128`、`Code 39`、`EAN-13`、`EAN-8`、`UPC-A`、`UPC-E`、`ITF-14`、`QR Code`、`Data Matrix`、`GS1 DataMatrix`、`PDF417`，含尺寸(X) 控制、码制特殊选项与 HRI 可读性配置。
  - 内置 5 大类 20 项工业常用矢量形状（方框、基本形状、箭头、圆弧与正多边形、星形），支持线宽、虚线样式、几何参数与 1bpp 实心填充。
- **数据源、子字符串与数据安全（`LabelCraft.Core` / `LabelCraft.Printing`）**
  - 支持共享数据源（变量、日期/时间、流水号）、对象子字符串（一般数据、变量、引用对象）、ASCII 控制符占位与有序转换。
  - `.albl` 写入采用跨进程命名 `Mutex` + 独占文件锁 + 临时文件原子替换；流水号先原子落盘再提交 Windows 打印队列（队列失败不自动回退）；损坏或高版本 `.albl` 按 fail-closed 原则拒绝。
  - 校验与运行失败统一返回稳定 `LabelCraftErrorCode`，不向界面或调用方直接暴露内部堆栈或敏感路径。
- **双目标 C# 打印 SDK（`LabelCraft.Sdk`）**
  - 同时面向 `.NET Framework 4.7.2`（打包携带 `x86` 与 `x64` 双原生 `libSkiaSharp.dll`）与 `.NET 10`，支持无 UI 进程内调用。
  - 与桌面端共用核心引擎，提供模板字段查询（`GetTemplateFieldsAsync`）、批量传值打印与回调（`PrintAsync`）以及无打印驱动依赖的 PNG 预览/缩略图生成（`RenderPreviewAsync`）。
- **本地 MCP 标签服务（`LabelCraft.Mcp`）**
  - 零新增外部依赖，支持独立 `stdio` 进程（`LabelCraft.Mcp.exe`）与桌面端内嵌本机回环 Streamable HTTP（默认 `http://127.0.0.1:18765/mcp`，默认关闭可一键启停）。
  - 双通道共享 9 个工具：`get_label_schema`、`inspect_label`、`create_label`、`update_label`、`render_label_preview`、`list_printers`、`print_label`、`analyze_bartender_template`、`convert_bartender_template`；强制校验本机固定磁盘 NTFS 工作区白名单、句柄绑定只读与隔离临时目录，拦截路径穿越、硬链接与重解析点。
- **BarTender 辅助迁移（桌面向导 + MCP 共享核心）**
  - 核心只读分析与 `.albl` 草稿构造逻辑位于 `LabelCraft.Core`，由桌面端迁移向导（`UI-07`）与 MCP 转换工具共用；支持 BTXML `.xml`、本机 BarTender 2016 SDK 隔离临时副本探针及无 SDK 时的诚实降级（绝不修改或覆盖原始 `.btw` / `.xml` 样本），显式返回风险清单并生成 `.albl` 草稿。

---

## 仓库与解决方案结构

```text
LabelCraft/
├── LabelCraft.sln
├── Directory.Build.props             # 统一版本与编译属性
├── CONTEXT.md                        # 核心业务术语表
├── AGENTS.md                         # 项目工程标准、红线与协作约定
├── src/
│   ├── LabelCraft.Core/               # netstandard2.0：领域模型、.albl 仓储、批次展开、校验、本地配置、BarTender 共享迁移核心、错误码
│   ├── LabelCraft.Rendering/          # netstandard2.0：SkiaSharp 1bpp 渲染、12 码制与形状绘制
│   ├── LabelCraft.Printing/           # net472;net10.0-windows：PrintPipeline、Windows 驱动打印后端、原生指令预留
│   ├── LabelCraft.Sdk/                # net472;net10.0-windows：第三方 C# 打印与预览公开契约
│   ├── LabelCraft.Mcp/                # net10.0-windows：独立 stdio CLI 与本机回环 Streamable HTTP MCP 服务
│   └── LabelCraft.Desktop/            # net10.0-windows (WPF)：双模式主界面、属性窗、迁移向导及内嵌 HTTP MCP 宿主
├── tests/
│   ├── LabelCraft.Core.Tests/         # Core 单元测试（net10.0）
│   ├── LabelCraft.Rendering.Tests/    # 渲染与条码单元测试（net10.0-windows）
│   ├── LabelCraft.Desktop.Tests/      # 桌面端 ViewModel 与交互测试（net10.0-windows）
│   ├── LabelCraft.Mcp.Tests/          # MCP stdio/HTTP 与宿主测试（net10.0-windows）
│   └── LabelCraft.Sdk.Net472Tests/    # SDK .NET Framework 4.7.2（x86/x64）兼容性测试
├── docs/
│   ├── design/                       # PRD、技术架构、ADR 决策记录与 UI 覆盖清单
│   ├── delivery/                     # 操作手册、SDK 接入指南、部署与迁移 SOP（交付草稿）
│   ├── governance/                   # 协作工作流、全局任务索引、任务计划/流水与变更记录
│   ├── testing/                      # 测试案例基线、需求追溯矩阵与执行记录
│   └── reference/                    # 原始调研、ZPL 参考与样本（只读归档）
└── scripts/
    ├── check-docs.ps1                # 只读文档一致性与链接检查器
    ├── test-check-docs.ps1           # 文档检查器回归测试
    └── task_tokens.py                # 任务 Token 统计只读脚本
```

---

## 环境要求与快速开始

### 开发与运行环境

- **操作系统**：Windows 10 / Windows 11（本机固定磁盘 NTFS 目录用于 `.albl` 跨进程锁与原子替换）
- **SDK / 运行时**：
  - [.NET 10 SDK](https://dotnet.microsoft.com/)（用于构建桌面端、MCP 与 `net10.0` 目标）
  - `.NET Framework 4.7.2` Targeting Pack / Developer Pack（用于构建和运行 `net472` 目标及 `LabelCraft.Sdk.Net472Tests`）
- **脚本工具**（可选）：PowerShell 7（`pwsh`，运行文档检查脚本）；Python 3.11+（运行 `scripts/task_tokens.py`）

### 构建与测试

在仓库根目录执行：

```powershell
# 全量构建
dotnet build LabelCraft.sln -c Release

# 运行全部测试
dotnet test LabelCraft.sln -c Release

# 单独验证 .NET Framework 4.7.2 SDK 兼容性（x64 / x86）
dotnet test tests/LabelCraft.Sdk.Net472Tests/LabelCraft.Sdk.Net472Tests.csproj -c Release -p:Platform=x64
dotnet test tests/LabelCraft.Sdk.Net472Tests/LabelCraft.Sdk.Net472Tests.csproj -c Release -p:Platform=x86

# 运行文档结构与链接检查
pwsh -NoProfile -File scripts/check-docs.ps1
```

### 启动桌面端

```powershell
dotnet run --project src/LabelCraft.Desktop/LabelCraft.Desktop.csproj -c Release
```

### 接入 MCP 服务

1. **桌面端内嵌 Streamable HTTP（推荐）**：启动 `LabelCraft.Desktop` 后，点击右上角 MCP 状态徽章，配置本机固定盘 NTFS 白名单目录与端口（默认 `18765`）并启用服务，随后在客户端连接 `http://127.0.0.1:18765/mcp`。
2. **独立 stdio 进程**：在 MCP 客户端中配置可执行文件与白名单目录（亦可通过环境变量 `LABELCRAFT_MCP_ROOT` 指定）：

```json
{
  "command": "D:\\LabelCraft\\LabelCraft.Mcp.exe",
  "args": ["--workspace-root", "D:\\LabelTemplates"]
}
```

---

## `.albl` 容器与本机数据路径

### `.albl` 文件结构（标准 ZIP）

```text
example.albl
├── manifest.json        # schemaVersion、templateId(GUID)、创建与更新时间
├── template.json        # 设计态：页面尺寸、偏移、字段定义、画布元素（全 mm 坐标）
├── runtime-state.json   # 运行态：上次手工输入值、流水号进度与规则快照
├── preview.png          # 保存时生成的预览缩略图
└── assets/<sha256>.png  # 按内容哈希去重的内嵌图片资源
```

### 本机配置与日志

- **本机配置**：`%LocalAppData%\LabelCraft\config.json`（保存模板与本机上次打印机记忆、最近模板及 MCP 宿主配置，不污染 `.albl` 文件）
- **诊断日志**：`%LocalAppData%\LabelCraft\logs\`（按滚动策略写入）

---

## 文档导航

| 类别 | 文档 | 说明 |
| --- | --- | --- |
| 业务与规范 | [CONTEXT.md](CONTEXT.md) / [AGENTS.md](AGENTS.md) | 统一业务术语、工程红线与协作约定 |
| 需求与架构 | [PRD](docs/design/prd.md) / [技术架构](docs/design/architecture.md) | 首期需求规格（`REQ-*`）、分层架构、`.albl` 契约与错误码 |
| UI 设计 | [页面覆盖清单](docs/design/ui-coverage.md) | Stitch 设计系统与 `UI-01`–`UI-09` 页面映射 |
| 交付手册（草稿） | [操作手册](docs/delivery/user-manual.md) · [SDK 接入指南](docs/delivery/sdk-guide.md) · [部署与迁移 SOP](docs/delivery/deployment-and-migration.md) | 产线/设计操作、C# SDK 接入与错误码、实机校准与迁移说明 |
| 测试与追溯 | [测试案例](docs/testing/test-cases.md) · [追溯矩阵](docs/testing/traceability.md) | `TC-*` 案例基线与需求双向追溯 |
| 进度与治理 | [全局任务索引](docs/governance/status-now.md) · [工作流](docs/governance/workflow.md) · [变更记录](docs/governance/changelog.md) | 当前任务状态、交接边界与历史变更 |

---

## 当前项目状态说明

核心引擎、WPF 桌面端、C# SDK（`net472` x86/x64 与 `net10.0`）及 MCP 服务（含 BarTender 模板分析/转换）均已通过 Windows 11 自动化构建与单元测试；**物理热敏打印机实打与扫码验收、Windows 10/11 交互实窗回归、无 BarTender 冷机环境、跨会话/两机共享断网测试及独立整体测试仍待现场环境补验**。实时任务状态与遗留边界请以 [docs/governance/status-now.md](docs/governance/status-now.md) 为准。

---

## 开源协议与第三方版权声明

- **开源协议**：本项目基于 [MIT License](LICENSE) 开源（`Copyright (c) 2026 LabelCraft`）。
- **第三方开源组件**：运行时引用的开源依赖（`PdfPig`、`ZXing.Net`、`SkiaSharp` / `SkiaSharp.NativeAssets.Win32` 及 Microsoft .NET 组件，均为 MIT 或 Apache-2.0 协议）的完整版权声明、许可原文及原生库第三方归属见 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)。构建与发布 `LabelCraft.Desktop`、`LabelCraft.Mcp` 及 `LabelCraft.Sdk` 时会自动随产物附带上述两份文件。
- **商标免责声明**：`BarTender®` 是 Seagull Scientific, Inc. 的注册商标；LabelCraft 与其无隶属、合作或官方背书关系，仅面向用户自有的模板与导出文件提供本地只读迁移辅助。
