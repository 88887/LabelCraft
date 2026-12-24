# AutoLabel 首期详细技术架构与实现设计

> **对应需求**：[PRD](prd.md) · **关联决策**：[ADR-0001](adr/ADR-0001-new-templates-in-new-software.md)、[ADR-0002](adr/ADR-0002-windows-desktop-printing.md)、[ADR-0003](adr/ADR-0003-data-source-substrings.md)、[ADR-0004](adr/ADR-0004-barcode-bartender-alignment.md)、[ADR-0005](adr/ADR-0005-shape-library-extension.md)、[ADR-0006](adr/ADR-0006-mcp-server-integration.md) · **ZPL 参考**：[zpl-engine-reference.md](../reference/zpl-engine-reference.md)

---

## 1. 系统分层架构与工程划分

核心原则：**WPF 桌面端与 C# 打印 SDK 共享同一套核心引擎**，确保版式计算、前置校验、条码生成与打印输出 100% 一致；打印输出层抽象为 `IPrintBackend`，首期走 Windows 驱动，同时预留 Zebra ZPL / TSC TSPL 原生指令通道。

```mermaid
flowchart TB
    subgraph Entry["入口层"]
        Desktop["AutoLabel.Desktop (WPF net10.0-windows + 内嵌 HTTP MCP 托管)"]
        Mcp["AutoLabel.Mcp (stdio CLI & 127.0.0.1 Streamable HTTP)"]
        Sdk["AutoLabel.Sdk (net472;net10.0-windows)"]
        Migrator["AutoLabel.Migrator (BarTender 2016 辅助迁移)"]
    end
    subgraph Core["共享核心层 (netstandard2.0)"]
        Repo["模板仓储 (.albl ZIP + 原子写 + 跨进程锁)"]
        Val["统一前置校验引擎 (10 项校验 + 稳定错误码)"]
        Exp["批次展开器 (时钟快照 / 流水号 / 多列排布)"]
        Rend["SkiaSharp 渲染与 12 码制引擎 (1bpp 保真)"]
    end
    subgraph Print["打印输出层 (net472;net10.0-windows)"]
        Pipe["PrintPipeline (串行锁 / 先落盘后提交)"]
        Win["WindowsDriverPrintBackend (首期默认)"]
        Native["Zpl/TsplCommandGenerator (原生预留)"]
    end
    Desktop --> Pipe
    Desktop --> Rend
    Desktop -.进程内托管启停.-> Mcp
    Mcp --> Pipe & Repo & Val & Rend
    Sdk --> Pipe
    Migrator -.草稿.-> Repo
    Pipe --> Repo & Val & Exp & Win
    Pipe -.按型号切换.-> Native
    Val --> Rend
    Win --> Rend
```

### 1.1 解决方案结构与多目标/架构打包规范
```text
AutoLabel.sln
├── src/
│   ├── AutoLabel.Core/          # netstandard2.0：领域模型、.albl 仓储、展开器、规则校验、本地配置、错误码
│   ├── AutoLabel.Rendering/     # netstandard2.0：SkiaSharp 1bpp 渲染、换行溢出测量、ZXing.Net + GS1
│   ├── AutoLabel.Printing/      # net472;net10.0-windows：PrintPipeline、Windows 驱动后端、ZPL/TSPL 预留
│   ├── AutoLabel.Sdk/           # net472;net10.0-windows：第三方 C# 公开契约与分批回调
│   ├── AutoLabel.Mcp/           # net10.0-windows：独立 stdio CLI 与本机回环 Streamable HTTP MCP 服务
│   ├── AutoLabel.Desktop/       # net10.0-windows (WPF)：双模式主界面、UI-01~09 及内嵌 HTTP MCP 状态/开关宿主
│   └── AutoLabel.Migrator/      # BarTender 2016 只读解析辅助迁移工具
└── tests/
    ├── AutoLabel.Core.Tests/
    ├── AutoLabel.Rendering.Tests/
    ├── AutoLabel.Desktop.Tests/
    ├── AutoLabel.Mcp.Tests/
    └── AutoLabel.Sdk.Net472Tests/   # 独立验证 net472 (含 x86 与 x64) 真实兼容性
```

> **P0 工程硬约束（SDK x86/x64 原生依赖）**：
> `SkiaSharp` 依赖原生 `libSkiaSharp.dll`。由于老旧 `.NET Framework 4.7.2` 业务程序常以 **x86** 编译，`AutoLabel.Sdk` 必须编译为 `AnyCPU` 并在打包产物中**同时包含 `runtimes/win-x86/native/libSkiaSharp.dll` 与 `runtimes/win-x64/native/libSkiaSharp.dll`**，确保 x86/x64 调用方均零 `BadImageFormatException` / `DllNotFoundException`。

---

### 1.2 MCP 入口层与桌面端内嵌本机回环 HTTP 承载（T3.6 / T3.7）

新增 `src/AutoLabel.Mcp` 与 `tests/AutoLabel.Mcp.Tests`，作为独立 stdio 入口并同时提供可供桌面端进程内托管的本机回环 Streamable HTTP 承载，统一复用核心、渲染与打印层，不修改 `AutoLabel.Sdk` 契约或 `.albl` 格式。无需新增外部依赖，使用 JSON-RPC 2.0 实现 MCP 握手、发现与工具调用；stdio 模式下标准输出只承载协议消息。工具契约如下，具体参数及字段以工具 schema 为准：

| 工具 | 职责与结果 |
| --- | --- |
| `get_label_schema` | 返回标签创建与调整所需结构及约束 |
| `inspect_label` | 只读检查模板结构、字段与属性 |
| `create_label` | 创建并安全保存模板，返回标准 MCP image 内容块 PNG |
| `update_label` | 增量修改并安全保存模板，返回标准 MCP image 内容块 PNG |
| `render_label_preview` | 只读渲染单张预览，返回标准 MCP image 内容块 PNG，不推进运行态 |
| `list_printers` | 枚举本机打印机 |
| `print_label` | 复用 `PrintPipeline` 校验、流水进度落盘及队列提交 |

以 `--workspace-root`、`AUTOLABEL_MCP_ROOT` 或桌面端配置传入的工作区目录设定白名单（`WorkspacePathGuard`）；访问路径须规范化并验证处于本机固定磁盘 NTFS 根目录内，拒绝路径穿越、同名前缀、硬链接及重解析点等绕过，并遵循 §2.2 路径与存储限制，不能仅凭字符串前缀判断。创建和更新使用既有跨进程锁与原子替换；更新锁内重读最新文件，保护最新运行态并在设计态冲突、损坏或高版本时 fail-closed。打印不增加份数上限或 `confirm` 参数，沿用原有数量校验及先落盘再入队、队列失败不回退。协议错误遵循 JSON-RPC；业务错误通过稳定 `AutoLabelErrorCode` 脱敏返回，不暴露敏感路径或堆栈。stdio 基础决策详见 [ADR-0006](adr/ADR-0006-mcp-server-integration.md)。

#### 1.2.2 BarTender 共享迁移核心与 MCP 扩展（T3.8 已确认，待实现）

将 `MigrationWizardService` 与 UI 无关的 BTXML `.xml` 只读分析、本机 BarTender 2016 SDK 只读临时副本探针和 `.albl` 草稿构造下沉至 `AutoLabel.Core/Migration`，保持 `netstandard2.0`；桌面服务保留薄封装及 `UI-07` 原行为。SDK 不可用时返回 `fallback_unparsed`、`dimensionsExtracted=false`（`extractedPage=null`，另附默认草稿参考尺寸 `defaultDraftPage=80×50 mm`）与完整风险，不伪造解析或将默认尺寸冒充源尺寸。`analyze_bartender_template` 绝不向工作区写入任何文件、绝不修改源文件；仅在调用本机 BarTender 2016 SDK 探测 `.btw` 时，在工作区之外的隔离临时目录（若 `%TEMP%` 落在工作区内则自动回退至 `%LocalAppData%\AutoLabel\temp`，仍重叠则 fail-closed 拒绝启动探针）创建只读临时副本，并在探测完成或超时强杀等待退出后重试清理与记录诊断日志。

原七工具保留，stdio 与桌面内嵌回环 HTTP 增加 `analyze_bartender_template`、`convert_bartender_template`，共九项，更新 `get_label_schema`。分析返回模式、`dimensionsExtracted`、`extractedPage`（未提取时为 `null`）、`defaultDraftPage`、命名数据源、文字/条码摘要、全部风险与源 SHA-256；转换无需确认参数，支持 REQ-MCP-06 所列覆盖选项，返回摘要、`dimensionsExtracted`、`usedDefaultDimensions`、源哈希、设计指纹、完整风险及实际渲染 PNG 标准 MCP image。源读取通过 `WorkspacePathGuard.OpenVerifiedReadOnlySource` 以句柄绑定只读模式（`GENERIC_READ`、`FILE_SHARE_READ` 且禁用写/删共享、`FILE_FLAG_OPEN_REPARSE_POINT`）对已打开句柄直接校验 `GetFileInformationByHandle` 与 `GetFinalPathNameByHandleW`，消除复验后 TOCTOU 窗口；目标经过白名单及获锁后二次路径、重解析点、硬链接检查；禁止同源目标，默认不覆盖已有目标，使用跨进程锁及原子替换。schema 严格 `additionalProperties: false`，错误以 `AutoLabelErrorCode` 脱敏；不改变 SDK、容器格式或桌面 UI。

#### 1.2.1 本机回环 Streamable HTTP 承载与 `AutoLabel.Desktop` 生命周期设计（T3.7，方案 A，已实现与独立复核通过，待实窗/实机验证）

1. **零新增第三方包与传输共享**：在 `AutoLabel.Mcp` 中抽离传输无关的 JSON-RPC 2.0 请求/通知处理核心（供 `McpStdioServer` 与新增 `McpHttpServer` 共用），基于 .NET 内置 `System.Net.HttpListener` 实现本机回环 Streamable HTTP 承载；`AutoLabel.Desktop`（`net10.0-windows`）直接工程引用 `AutoLabel.Mcp` 在进程内托管 `McpHttpServer`，同时完整保留 `AutoLabel.Mcp.exe` 独立 stdio 可执行入口，`AutoLabel.Sdk`（`net472;net10.0-windows`）不引用 `AutoLabel.Mcp`。
2. **回环监听边界与本地 HTTP 防护**：
   - `HttpListener` 前缀固定注册 `http://127.0.0.1:<port>/mcp/`（默认端口 `18765`，合法端口范围 `1024`~`65535`，Windows 普通非管理员账户可直接启动，严禁注册 `+`、`*`、`0.0.0.0` 或非回环网卡）。
   - 请求路径仅允许 `/mcp`（兼容 `/mcp/`），其余子路径返回 `404 Not Found`；校验 `Host` 请求头属于本机回环地址（`127.0.0.1` / `localhost`），且当请求包含 `Origin` 头时仅放行本机回环 `Origin`（外部网页 `Origin` 返回 `403 Forbidden`，防止浏览器跨源请求与 DNS Rebinding）；限制单次请求体字节上限（如 `16 MB`，超限返回 `413 Payload Too Large`）。
   - **MCP Streamable HTTP（`2025-03-26` / `2024-11-05`）方法语义**：`POST /mcp` 要求 `Content-Type` 为 `application/json`（不符返回 `415 Unsupported Media Type`）；携带 `id` 的 JSON-RPC 请求（及包含请求的 JSON-RPC 批量请求）返回 `200 OK` 与 `application/json; charset=utf-8` 响应体；仅含无 `id` 通知（如 `notifications/initialized`）时返回 `202 Accepted` 空响应体；本服务为无状态请求—响应承载，对 `GET /mcp`、`DELETE /mcp` 等非 `POST` 方法返回 `405 Method Not Allowed`（附 `Allow: POST` 响应头），兼容标准 Streamable HTTP MCP 客户端探测。
3. **桌面端宿主状态机与双模式交互（`UI-01` / `UI-02` / `UI-09`）**：
   - `AutoLabel.Desktop` 内置宿主服务维护 `Stopped`（已关闭，默认）、`Running`（运行中，含活动端口与 `http://127.0.0.1:<port>/mcp` 地址）、`Faulted`（异常，含脱敏中文错误摘要）三种状态，并驱动 `MainWindow` 顶部栏右侧 MCP 状态徽章（模板设计模式与日常打印模式均可见、均可点击打开 `UI-09` `McpSettingsDialog`）。
   - **启动阶段**：加载 `LocalAppConfig.Mcp`；默认 `autoStart = false` 时保持 `Stopped` 不开启监听；仅当 `autoStart = true` 时校验已保存端口与白名单目录并尝试启动 `McpHttpServer`。若遇到端口已被占用（`HttpListenerException`）、白名单目录为空/不存在/非本机固定 NTFS/含重解析点等异常，捕获并转入 `Faulted` 状态、写入 `%LocalAppData%\AutoLabel\logs\` 诊断日志，绝不阻塞或崩溃主窗体启动。
   - **运行期启停与热重载**：在 `UI-09` 中启用服务或勾选自动启动时，前置校验端口（`1024`~`65535`）及白名单目录合法性（须为已存在的本机固定磁盘 NTFS 目录且无重解析点）；运行中修改端口或白名单目录并点击「保存并应用」时，先原子持久化 `config.json` 再优雅停止旧实例并在新配置上重启 `McpHttpServer`（若新端口冲突则转入 `Faulted` 并脱敏提示）；关闭开关时立即停止监听并切回 `Stopped`。日常打印模式下打开 `UI-09` 启停或保存 MCP 设置仅更新本机 MCP 宿主与 `config.json`，不解锁画布编辑、不改动当前打开模板内存态或绕过未保存修改门禁；HTTP 工作线程通过独立仓储与 §2.2 跨进程锁读写磁盘 `.albl`。
   - **退出阶段**：主窗体关闭与应用退出（`MainWindow.OnClosed` / `Application.OnExit`）时幂等取消后台监听循环并关闭 `HttpListener`，确保立即释放 TCP 端口且无后台线程残留。

---

## 2. `.albl` 模板容器格式与版本兼容策略

### 2.1 ZIP 归档结构
```text
Y00001_33.albl (标准 ZIP)
├── manifest.json        # schemaVersion=1 or 2, templateId(GUID), createdAt, updatedAt
├── template.json        # 纯设计态：page、calibrationOffset、fields、elements（全 mm 坐标）
├── runtime-state.json   # 运行态：lastManualValues、serialProgressMap（最后占用号 + 规则快照）
├── preview.png          # 保存时生成的预览缩略图
└── assets/<sha256>.png  # 内嵌图片（按内容哈希去重）
```

### 2.2 原子写入、跨进程锁与 Fail-Closed 兼容性
1. **跨进程串行锁（T1.3 实施规格）**：所有桌面端与 SDK 的模板保存和流水号读—修改—落盘均遵循同一协议，从读取最新文件前持锁至临时文件刷盘和原子替换结束；失败或取消时不提交打印队列。
   - 本机固定磁盘 NTFS 是本轮可实施的锁基线；UNC、映射驱动器、非 NTFS 或无法确认类型时，未证明相同的互斥和原子替换能力前必须拒绝写入。现有需求涉及共享目录断开，不能据此删减共享场景：共享存储支持范围、跨机协调及两机断网验证仍是 T1.3 开发前未解除的门禁。
   - 以 `Path.GetFullPath` 消除相对路径及 `.`/`..`，用 Windows 长路径解析统一短文件名及大小写，去除等价扩展路径前缀，以 Invariant 大写的 UTF-8 路径计算 SHA-256。路径任一组件为重解析点时拒绝；已有模板的硬链接数大于 1 或无法确认时拒绝。新文件使用已存在的父目录及文件名规范化。操作期间外部不得重命名或替换目录及祖先目录，无法确保的部署不支持；检测到关键操作期间身份改变须安全失败。
   - 按顺序取得进程内锁、命名 Mutex、统一后台锁目录（生产环境固定为 `%LocalAppData%\AutoLabel\locks\<路径SHA256>.lock`，自定义锁目录仅限 `internal` 自动化测试隔离）的 `FileShare.None` 独占句柄，不在模板同目录生成 `.lock` 文件。Mutex 优先 `Global\AutoLabel_Tpl_<hash>`，仅权限拒绝时降级 `Local\AutoLabel_Tpl_<hash>`；**同用户、同锁协议（`LabelCraft` 与采用后台锁目录协议的 `T1.3-RC1+` 旧版 `AutoLabel`）下的两种模式均取得同一个后台文件锁与命名 Mutex**，以覆盖同用户跨进程、过渡期同协议新旧版本及同用户混合权限（含 UAC 提权）并发。**明确不支持的部署边界**：早于 `T1.3-RC1` 使用同目录 `.lock` 协议的旧版本混跑并发写入同一 `.albl`、以及跨不同 Windows 登录账号/系统服务并发写入同一 `.albl`/`.lcf`（因各账号 `%LocalAppData%` 隔离）。锁路径在打开前校验全祖先链无重解析点，打开后在 Windows 上以 `GetFinalPathNameByHandleW` 核验内核句柄最终路径一致以防 TOCTOU 替换；只读模式（`AcquireReadOnlyAsync`）使用 `FileMode.Open` 且缺失模板/锁目录/锁文件时不创建任何目录或 `.lock` 文件（零磁盘副作用）。锁文件保持存在，不删除或重命名；异常退出由系统释放句柄。锁失败、取消或超时释放已持资源并安全失败；遗弃 Mutex 恢复后重新读取和校验文件。同时编辑同一模板时，依赖桌面端单实例复用、跨进程写锁串行及保存期设计态指纹冲突校验（fail-closed 报错拒绝覆盖）。
   - 同进程同模板请求使用显式 FIFO 队列；跨进程或会话不承诺 FIFO。替换后下一次持锁重新读取最新状态；外部非合作程序不受协议约束。同目录临时文件刷盘后原子替换，失败时停止并报告错误，不假设所有文件系统均支持原子性。
   - **设计器保存与另存合并/冲突协议**：设计器覆盖保存与同路径「另存为」须在取得模板锁后重新读取磁盘最新 `.albl`；若文件缺失、损坏或 `schemaVersion` 高于当前支持版本，或 `TemplateId` / 设计态指纹（`template.json` 与内嵌资源）发生外部变更，均 fail-closed 阻止盲覆并保持磁盘原文件不变；若仅运行态（`runtime-state.json`）被其他打印进程更新，则以磁盘最新运行态为权威按当前字段定义裁剪合并（保留最新 `LastUsedNumber`（含手改更低值，禁止取最大值替代业务语义）、规则快照与 `LastManualValues`，剔除已删或改型字段陈旧键）后原子落盘并刷新界面。不同路径「另存为」在源路径仍存在且同 `TemplateId` 时在锁内读取最新已保存运行态合并继承（源损坏或高版本时 fail-closed），并生成全新独立 `TemplateId` 以隔离后续进度与本机打印机记忆。
   - 验收覆盖多进程、不同会话及 Global/Local 混合权限竞争，路径归一、重解析点/硬链接/共享路径拒绝、异常退出及失败不提交。跨会话环境不可用时明确记录未执行。
2. **版本兼容（Fail-Closed）**：
   - `manifest.json` 缺失、ZIP 损坏或 JSON 解析失败 → 直接返回 `TEMPLATE_CORRUPTED` 并拒绝加载；
   - `schemaVersion` 高于当前软件支持版本 → 返回 `TEMPLATE_VERSION_UNSUPPORTED` 并提示升级软件，禁止静默丢字段覆盖保存；
   - 向下兼容：读取旧 `schemaVersion` 时按显式迁移器补齐默认值。
   - **按需升版（2026-12-12 v2 / 2026-12-14 RC3 v3 / 2026-12-15 形状扩展 v4，[ADR-0003](adr/ADR-0003-data-source-substrings.md)、[ADR-0005](adr/ADR-0005-shape-library-extension.md)）**：T2.9 时软件最大支持 `schemaVersion=4`；保存时无扩展特性写 `1`，仅使用 v2 扩展特性写 `2`，使用 RC3/T2.8 新特性（`Date`/`Time`、`SuppressLeadingZero`/`NegativeFormat`、偏移/抑制/Trim/丢弃/字符数补齐/仅首次替换、`SerialRule` 步长≠1/不补零/自动重置、T2.8 扩展条码选项）写 `3`，使用 T2.9 扩展形状特性（`ShapeKind != Rectangle`、`DashStyle != Solid`、`IsFilled` 或新增几何参数）按需写 `4`（旧 v1~v3 阅读器 fail-closed），当时 `v5+` 拒绝加载；现行 T2.7-P2 最高支持 v5，v6+ 拒绝，见文末。`v1`/`v2`/`v3` 历史边框文件无需迁移，新属性缺省即原矩形/圆角边框行为。
3. **本机独立配置（不写进 `.albl`）**：`%LocalAppData%\AutoLabel\config.json` 存储「模板 → 本机上次打印机」（`templatePrinterBindings`）、「最近使用模板」（`recentTemplates`）以及可选的桌面端内嵌 MCP 服务配置节点 `mcp`（`LocalAppConfig.Mcp` / `McpServerSettings`：`autoStart` 默认 `false`、`port` 默认 `18765`、`workspaceRoot` 默认空，2026-12-15 `T3.7` 新增）。2026-12-15 `T2.1-RC2` 取消设计模式密码后，新建或保存配置不再生成/写入密码哈希；读取含历史 `designPasswordSaltBase64`、`designPasswordHashBase64`、`passwordIterations` 字段或不含 `mcp` 节点的旧版 `config.json` 时自动忽略冗余字段、将缺失的 `mcp` 节点补齐为默认关闭状态，并完整保留既有打印机绑定与最近模板；同样，`RememberPrinterForTemplate` 与 `RecordRecentTemplate` 更新配置时完整保留已保存的 `mcp` 节点（配置文件 JSON 损坏仍 fail-closed 返回稳定错误码 `TEMPLATE_CORRUPTED`，不静默吞错）。

---

### 2.3 数据源子字符串模型（历史 RC2 现状；RC3 目标见本文末节）

```jsonc
// template.json → elements[i].segments[j]
{
  "isFieldReference": false,       // v1 已有：true 时 value = 字段 Id
  "isObjectReference": true,       // v2 新增：true 时 value = 被引用元素 Id（优先级最高）
  "value": "el_pn_text",
  "transform": {                   // v2 新增，可缺省
    "defaultValue": "NA", "searchReplace": [{ "find": "-", "replace": "" }],
    "caseMode": "Upper", "truncateMode": "KeepLeft", "truncateLength": 8,
    "prefix": "PN:", "suffix": ""
  },
  "dataType": {                    // v2 新增，可缺省
    "valueType": "Text", "characterFilter": "Alphanumeric",
    "decimalPlaces": 0, "useThousandsSeparator": false
  }
}
```

- **解析顺序**：取源值（固定文本 / 共享数据源值（含默认输入值/传入值）/ 对象最终值）→ 转换默认值（`transform.defaultValue`）→ 数据类型校验与格式化 → 查找替换 → 大小写 → 截断 → 前后缀。
- **对象名称（`LabelElement.Name`，2026-12-12 补充）**：`template.json` 中每个元素支持可选字符串属性 `name`（空值省略序列化，兼容 `.albl` `v1`/`v2` 且不触发升版）。`FieldConfigurationService.EnsureElementNames` 在新建/复制/编辑改名时按类型顺序分配唯一编号（`文本 1`、`条码 1`、`图片 1`、`分隔线 1`、`边框 1`）；打开不含 `name` 的旧模板时仅动态展示、不原地写入，避免触发未保存脏状态。
- **默认输入值与日期/时间兼容（2026-12-12 ~ 2026-12-14 补充）**：普通共享数据源的设计预览与打印默认输入值读写于 `runtime-state.json` 的 `lastManualValues`（兼容 `.albl` `v1`/`v2`，不触发升版，同时作为日常打印默认带出值与 SDK 未传值时的回退值，区别于 `transform.defaultValue`）。UI 将「当前日期」「当前时间」合并为单一「日期 / 时间」类型并通过 `dateTimeFormat` 区分；底层 `FieldSourceType` 仍保留 `CurrentDate` / `CurrentTime` 以兼容历史模板。
- **ASCII 控制符编解码（2026-12-14 补充）**：属性窗通过 `Ω` 按钮将控制字符以 `«RS»`/`«GS»`/`«EOT»`/`«CR»`/`«LF»`/`«TAB»`（兼容 `<RS>` 等尖括号输入）可视化编辑，落盘至 `template.json` / `runtime-state.json` 及传入渲染/打印引擎时编解码为标准 ASCII 控制字符（`\u001E`/`\u001D`/`\u0004`/`\r`/`\n`/`\t`），不增加额外 schema 字段或版本要求。
- **统一解析器** `SegmentValueResolver`（Core）：严格模式用于打印展开，遇对象引用无效/循环或数据类型不符即抛出稳定错误码，在流水号落盘与队列提交前中止；宽松模式用于设计期预览，不抛错。
- **展开结果**：`ExpandedLabelData.ElementValues`（元素 Id → 最终内容）由展开器一次性计算，渲染器、ZPL 生成器与逐号预览统一通过 `IBatchDataExpander.ResolveElementContent` 读取。
- **SDK**：逐张返回的字段值为字段原值（转换前），转换与对象值只影响渲染输出。

---

## 3. 打印保真渲染（1bpp）与流水线核心接口

### 3.1 热敏条码打印保真规范（P0 技术基线）
- **1:1 设备 DPI 光栅对齐**：渲染打印页时，按驱动返回的实际 `DpiX / DpiY`（如 203 或 300 dpi）计算物理像素 `dots = mm / 25.4 * dpi`，绘制时将 `PrintDocument` 图形变换设为 1:1 设备像素，禁用驱动隐式缩放与双线性插值。
- **1bpp 纯黑白二值化**：条码与文字打印路径关闭抗锯齿（`IsAntialias = false`）并经阈值二值化为纯黑白（避免热敏驱动对灰阶像素做半色调抖动导致条码边缘发虚）。
- **条码清晰度基线（待 M4 实机定标）**：一维码单模块 `< 1.0 dot`、二维码单模块 `< 2.0 dots` 是工程暂定候选值，不是已确认验收阈值；须结合码制、DPI 和实机定标，未定标前不得据此宣称满足清晰度验收。

### 3.2 核心接口契约（摘要）
```csharp
public interface ILabelTemplateRepository
{
    Task<LoadedTemplate> LoadAsync(string filePath, CancellationToken ct = default);
    Task SaveTemplateAsync(string filePath, LoadedTemplate loaded, byte[]? previewPng = null, CancellationToken ct = default);
    Task SaveRuntimeStateAtomicAsync(string filePath, TemplateRuntimeState state, CancellationToken ct = default);
}

public interface ILabelValidator
{
    ValidationResult ValidateBeforeExpand(LabelTemplate template, PrinterMediaInfo media, IReadOnlyDictionary<string, string> manualInputs);
    ValidationResult ValidateExpandedLabel(LabelTemplate template, ExpandedLabelData labelData, int targetDpi);
}

public interface IBatchDataExpander
{
    IEnumerable<ExpandedLabelData> Expand(LabelTemplate template, TemplateRuntimeState state, PrintExecutionPlan plan, IClock clock);
    IEnumerable<PrintRow> PackIntoRows(IEnumerable<ExpandedLabelData> labels, int columns);
}

public interface IPrintBackend
{
    string BackendName { get; } // "WindowsDriver" | "ZebraZpl" | "TscTspl"
    PrinterMediaInfo QueryPrinterMedia(string printerName);
    PrinterStatusInfo QueryPrinterStatus(string printerName);
    Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default);
}
```
- **锁内流水号规则确认契约**：`PrintExecutionPlan.ManualSerialStarts` 仅表示调用方传入的起始号，不得视为对规则变更的人工确认；当锁内重载的模板与进度需要人工核实（前缀/后缀变更、位数缩短或待确认标记）时，须同时提供与锁内当前规则（`Prefix`/`Suffix`/`DigitLength`）及进度状态（`LastUsedNumber`、规则快照与待确认标记）完全匹配的 `PrintExecutionPlan.SerialRuleConfirmations`；在途进度或规则变动后旧确认自动失效并触发 `SERIAL_CONFIRMATION_REQUIRED`（失败前不写进度、不提交队列）。`SdkFixedSerial` 仍按 `REQ-SDK-03` 沿用当前值、不递增不写回。
- **共享页面几何与设备不可打印区评估层（`PageLayoutGeometry`，T2.5-P2 P2/P3）**：在 `AutoLabel.Core.Models` 提供无 UI 依赖的 `PageLayoutGeometry`，统一封装毫米到设备像素转换、旋转后有效四边距（`0°` 与顺时针 `90°`）、含末行/末列防 1px 裁切兜底的整页纸张与有效标签网格尺寸、8 种打印顺序槽位在整页纸张中的毫米矩形及基于 `PrinterMediaInfo` 的可靠不可打印区风险评估；由 `SkiaLabelRenderer`、Windows GDI、Zebra ZPL、TSC TSPL、`AutoLabel.Sdk` 与桌面预览（`UI-03`/`UI-05`）共同复用，各打印后端仅叠加自身设备原点与指令语义，杜绝重复旋转或边距叠加。
- **打印通道透传与分层核对（`PrintChannelKind`，T2.32）**：`AutoLabel.Core.Validation.PrinterMediaInfo` 新增向后兼容枚举属性 `PrintChannel`（默认 `PrintChannelKind.WindowsDriver`，兼容 `net472` 与 `.NET 10` 旧调用方）；`AutoRoutingPrintBackend.QueryPrinterMedia` 复用与 `SubmitAsync` 完全一致的 `ResolveRoute`（含配置覆盖与虚拟/文件端口安全排除）回填预计路由通道，`ZebraZplPrintBackend` / `TsplPrintBackend` 直接查询分别标记 `ZplRaw` / `TsplRaw`。桌面端 `PageSetupService` 按预计通道分层核对（预计 TSPL/ZPL 原生直发显示正常绿灯并说明零写入安全回退至 Windows 驱动时可能使用驱动纸张；GDI 按总纸张尺寸区分匹配、大纸容小标中性信息、模板超出裁切风险与不可读取），不改变 RAW 零写入安全回退与防重打规则。

---

## 4. C# 打印 SDK 契约与稳定错误码

### 4.1 公开接口
```csharp
public interface IAutoLabelClient : IDisposable
{
    Task<IReadOnlyList<TemplateFieldInfo>> GetTemplateFieldsAsync(string templatePath, CancellationToken ct = default);
    Task<SdkPreviewResult> RenderPreviewAsync(SdkPreviewRequest request, CancellationToken ct = default);
    Task<SdkPrintResult> PrintAsync(
        SdkPrintRequest request,
        Action<IReadOnlyList<PrintedLabelValues>>? onLabelBatchResolved = null,
        CancellationToken ct = default);
}
```
- `onLabelBatchResolved` 以 `ResultBatchSize = 500` 作为工程暂定测试值分批回调每张标签的实际字段值（含跨午夜日期/时间）；10 万张低内存运行是待验证目标，非已确认性能指标。回调可选时如何完整返回逐张值、回调失败/取消及提交失败时已回调数据的含义须在 T3.1/T3.3 实施前明确，不能以可选回调替代逐张返回契约。

### 4.1.1 SDK 预览契约（T3.5，已实现，自动化验证与独立复核通过，Windows 10/跨会话/整体待验证）

- `SdkPreviewRequest`：`string TemplatePath` 必填；`Dictionary<string, string>? FieldValues` 可选；`int Dpi = 203`；`int? MaxWidthPx`、`int? MaxHeightPx` 可选；`bool Use1bpp = false`；`bool StrictValidation = true`。DPI 及提供的边界必须大于零；空请求、空路径及非法数值返回 `INVALID_ARGUMENT`。不检查打印机或驱动。
- `SdkPreviewResult`：`bool Succeeded`、`AutoLabelErrorCode ErrorCode`、`string? ErrorMessage`、`List<FieldValidationError> ValidationErrors`、`byte[]? PngBytes`、`int WidthPx`、`int HeightPx`、`Dictionary<string, string> ResolvedFieldValues`（单张解析后的字段原值）。成功时 `ErrorCode = None`，尺寸与 PNG 一致；失败时不返回 PNG，尺寸为 0，不泄露内部堆栈或敏感路径。
- 先按 DPI 渲染模板原尺寸 W × H；缩放比例 `s = min(1, MaxWidthPx / W（如提供）, MaxHeightPx / H（如提供）)`，未提供边界不参与计算。各输出尺寸为 `max(1, floor(原尺寸 × s))`，确保不超过所提供边界，整数像素量化可能产生至多一像素的比例误差；未设边界或原图已符合边界时不放大。`Use1bpp=false` 使用 `RenderMode.Preview`，`true` 使用 `RenderMode.Print1bpp`；缩放后 1bpp 输出仍须纯黑白。
- 字段解析及校验与 `PrintAsync` 一致：不区分大小写、拒绝重复和未知键，同名字段分别校验；默认值、旧模板回退和流水号按 REQ-SDK-03，返回单张字段原值。严格模式有校验错误即失败；非严格模式缺失必填、文本/条码溢出等可渲染问题记入 `ValidationErrors` 并继续出图，无法安全渲染的错误仍失败。文件不存在、损坏、高版本、缺字体、非法参数及重复/未知字段始终失败并返回对应稳定错误码；不得因放宽校验放行不可渲染数据。
- 以跨进程锁只读加载模板及运行态，预览绝不写回 `lastManualValues`、流水号或模板，亦不生成 .albl 内 `preview.png`；并发调用与打印保持锁一致性。兼容 `net472` x86/x64 与 `net10.0`，无需 UI 或目标打印机驱动。取消遵循现有异步调用的取消契约。

### 4.2 稳定错误码枚举（`AutoLabelErrorCode`）
第三方程序按错误码做精准分支，不得依赖中文消息文本解析：

| 错误码 | 触发场景 |
| --- | --- |
| `TEMPLATE_NOT_FOUND` / `TEMPLATE_CORRUPTED` / `TEMPLATE_VERSION_UNSUPPORTED` | 模板不存在、ZIP/JSON 损坏、版本高于当前软件 |
| `FONT_MISSING` | 本机缺少模板所用字体（附缺失字体列表） |
| `INVALID_ARGUMENT` | SDK 预览请求为空、模板路径为空或 DPI / 指定最大尺寸不大于零，或极端 DPI 超出安全像素范围（T3.5） |
| `PRINTER_INVALID` | 打印机名称无效、未安装或不可用 |
| `PAPER_SIZE_UNAVAILABLE` / `PAPER_SIZE_MISMATCH` | 无法读取驱动纸张尺寸，或与模板整排尺寸偏差超容差 |
| `FIELD_REQUIRED_EMPTY` / `FIELD_LENGTH_MISMATCH` | 人工字段必填为空，或长度不等于固定长度 |
| `SDK_FIELD_UNKNOWN` / `SDK_FIELD_DUPLICATE_CASE` | 传入未知 SDK 字段名，或大小写不同但同名的重复键 |
| `QUANTITY_INVALID` | 份数、流水号个数或每号份数 `≤ 0` |
| `SERIAL_LIMIT_EXCEEDED` / `SERIAL_CONFIRMATION_REQUIRED` | 超出数字位数上限，或前后缀变更/缩位/在途规则或进度变动未对当前锁内状态核实确认新起始号 |
| `SERIAL_STATE_WRITE_FAILED` | 模板只读/共享断开导致流水号原子落盘失败 |
| `BARCODE_DATA_INVALID` / `BARCODE_TOO_SMALL` | 数据不符合目标码制规范，或目标 DPI 下清晰度不足 |
| `TEXT_OVERFLOW` | 文字（含自动换行）超出设定文本框区域 |
| `SPOOLER_SUBMIT_FAILED` | Windows 打印队列拒绝接收（已落盘流水号不回退） |
| `OBJECT_REFERENCE_INVALID` | 子字符串对象值引用不存在、非文字/条码、自引用或循环引用（2026-12-12 新增） |
| `DATA_TYPE_MISMATCH` | 子字符串值不符合字符过滤或无法解析为数值（2026-12-12 新增） |
| `GLOBAL_DATA_SOURCE_NOT_FOUND` | 模板引用的全局数据源在当前全局数据源库中不存在（2026-12-17 T2.13 新增） |

---

## 5. 本地诊断日志与异常脱敏

- **落盘位置**：`%LocalAppData%\AutoLabel\logs\autolabel-YYYYMMDD.log`（JSONL 或结构化文本，按天滚动，工程暂定保留 14 天、单文件上限 20 MB，最终策略待确认）。
- **记录内容**：模板加载、前置校验失败码、流水号更新前/后值、打印提交结果与底层异常堆栈；**禁止**将完整内部异常堆栈直接展示给产线操作员，界面仅显示清晰可操作的中文引导与错误码。


### T2.7-RC2 兼容影响（待设计）

现有 `DataSegment`、`FieldSourceType` 及解析路径将受来源与数据类型重新分类影响。设计须分别覆盖 v1/v2 模板读取、保存重开及按需升版；旧日期/时间和流水号的语义映射；共享字段、对象引用、转换顺序；运行态 `lastManualValues`、变量配置默认值与外部传值的优先级及持久化；SDK 双目标与错误码；流水进度、锁内落盘及队列失败不回退。当前不指定存储结构、版本或迁移策略；接口未传变量时使用配置默认值，即使有上次手工输入值也不采用；具体持久化和旧模板映射仍待设计。历史结果不作为新实现的兼容证据。

### T2.7-RC3 架构与兼容实现（已冻结，待复核）

本节覆盖上文与 RC3 冲突的旧规格。Core 统一三阶段求值流水线顺序已冻结：① **来源求值**（一般数据/变量/引用对象，保留变量默认值优先级与每张标签单次时钟快照，兼容旧 `Transform.DefaultValue`）；② **数据类型解析、偏移与格式化**（`文本`、`日期`/`时间` 支持系统时钟或源值解析、本地/UTC 时区与格式化前常数偏移、`数字` 支持小数位/千分位/前导零/负数括号）；③ **转换顺序**：`字符筛选器` → `搜索并替换（有序、支持仅首次）` → `大小写` → `截短（去左/右空格 → 丢弃左/右 N 位 → 保留左/右 N 位）` → `字符数与左/右补齐` → `前缀和后缀（空值抑制前后缀）` → `单遍相邻抑制（前/后子字符串为空抑制本项，无递归且不重复推进序列号）`。

`DataSegment`、`SegmentDataType`、`SegmentTransform` 与 `SerialRule` 的新字段按需触发 `schemaVersion=3`（`MaxSupportedSchemaVersion=3`），无 RC3 特性保持 v1/v2；详见 [ADR-0003 RC3](adr/ADR-0003-data-source-substrings.md#t27-rc3-兼容与存储决策2026-12-14)。Desktop 预览/打印、SDK 渲染/打印与 ZPL 共用 Core；`SerialRule.Step` 使用可空 `int?` 缺省不落盘，显式 `<=0` 拒绝；`PrintPipeline` 与 `DesignerTemplateSaveService` 在锁内完整保留 `LastUsedDateLocal`，队列失败不回退。

### T2.8 条码与二维码 BarTender 2016 对齐架构设计（2026-12-14）

详见 [ADR-0004](adr/ADR-0004-barcode-bartender-alignment.md)：
1. **尺寸驱动与双向联动**：`BarcodeElement` 新增 `XDimensionMm`（固定 `尺寸(X)` 毫米模式为新建默认：1D `0.30 mm`、2D `0.40 mm`；`null` 为自动适应外框模式）与双宽码 `WideToNarrowRatio`（`2.0`~`3.0`）。`SkiaLabelRenderer` 按目标 DPI 将 `XDimensionMm` 校验清晰度后对齐整数设备像素绘制 1bpp 模块；设计器画布缩放与属性窗通过 `BarcodeLayoutCalculator` 双向联动 `XDimensionMm`、`HeightMm` 与外框尺寸。
2. **12 码制特殊选项与跨框架编码**：`ZXingBarcodeEncoder` 注册 `System.Text.Encoding.CodePages` 以在 `net472`（x86/x64）与 `net10.0` 下一致支持 `UTF-8 / GB2312 / Shift-JIS / ISO-8859-1` 及无法表示字符拦截；完整实现 QR Code（版本 1~40、模型 2、掩码 0~7、开始模式、纠错 L/M/Q/H）、Data Matrix / GS1 DM（形状/固定尺寸、Macro 05/06/GS1/阅读器初始化前缀）、PDF417（纠错 0~8、行列、行高 1X~10X、截短）、Code 128/GS1-128（代码集 Auto/A/B/C）、Code 39（Full ASCII、Mod 43 检验位）、ITF-14（13/14 位检验位与保护框）及 EAN/UPC（检验位补算/严格核验与延伸防护条）；`ZplCommandGenerator` 同步映射模块宽度与纠错参数。
   - 2026-12-15 待实现：区分新建对象的 `ISO-8859-1` 初始选择与历史 `.albl` 缺失 `TextEncoding` 时的 UTF-8 读取语义；显式值及用户选项保留。不得仅修改模型属性初始值而改变旧文件解释；保存、重开及按需 schema 升版须维持实际编码语义。QR 自动模式仍按 UTF-8，其他非二进制模式联动不变。具体实现及跨版本兼容性待测试验证。
3. **可读性分离与按需升版**：`ElementPropertiesDialog`（`UI-08`）条码导航拆分为「符号体系和大小」与「可读性」两页（二维条码默认无 HRI，支持对齐、偏移、粗斜体、隐藏检验位、Code 39 起止符 `*` 与 GS1 圆括号格式）；启用 T2.8 扩展条码属性时按需写入 `schemaVersion=3`。

### T2.9 形状图形库扩展架构设计（2026-12-15）

详见 [ADR-0005](adr/ADR-0005-shape-library-extension.md)：
1. **向后兼容模型扩展**：直接扩展 `RectElement`（保留 JSON `"$type": "rect"` 与 `StrokeThicknessMm`/`CornerRadiusMm`），新增 `ShapeKind`（18 个正交几何类型，配合等宽高「正方形」「圆形」预设形成 5 分类 20 项常用形状）、`ShapeDashStyle`（`Solid`/`Dash`/`Dot`/`DashDot`）、`IsFilled`（1bpp 纯黑实心填充）及可空几何参数（`InnerRatio`、`AdjustRatio1`、`AdjustRatio2`、`Sides`、`ArcStartAngleDeg`、`ArcSweepAngleDeg`、`ArcClosure`、`IsDoubleArrow`）；默认缺省不序列化。`TemplateManifest.MaxSupportedSchemaVersion` 升为 `4`，仅当 `RectElement.UsesExtendedShapeFeatures` 为 `true` 时按需写入 `schemaVersion=4`，当时 `v5+` fail-closed；现行版本支持 v5，v6+ 拒绝。
2. **统一 1bpp 渲染、校验与 ZPL 通道**：`AutoLabel.Rendering` 新增 `ShapeGeometryBuilder` 构建全部 18 种 `SKPath`（`Ring`/`Prohibition` 用 `EvenOdd` 保证中空留白，开放图形禁用填充），由 `SkiaLabelRenderer` 关闭抗锯齿按设备 DPI 对齐线宽与虚线间隔并二值化输出，确保桌面预览、打印与 SDK（`net472` x86/x64 & `net10.0`）一致；`LabelValidator` 校验线宽与几何参数范围，非法时 fail-closed 返回 `TemplateCorrupted`；`ZplCommandGenerator` 对实线矩形/圆角/椭圆输出 `^GB`/`^GC`/`^GE`，其余复杂图形或虚线按 1bpp 光栅化输出标准 `^GFA`。
3. **设计器交互与属性窗（`UI-02` / `UI-08`）**：工具栏原「边框」升级为「形状 ▾」分类下拉（保留 `AddRectElementBtn` 主按钮与 `T2.4-RC8` 定点放置体验），`ElementPropertiesDialog`「形状属性」页与右侧快速检查器按 `ShapeKind` 动态展示几何参数、线宽/线型与填充开关，支持实时预览、单步撤销重做与日常模式只读守卫。

### T2.7-P2 数据源与进度架构（开发前）

Core 的 `SegmentValueResolver`、`LabelValidator`、`BatchDataExpander` 与 `.albl` 存储共用 [ADR-0003 的 P2 模型和执行规则](adr/ADR-0003-data-source-substrings.md#t27-p2-兼容与存储设计2026-12-16待实现)；桌面、渲染与 SDK 共用解析及错误码。字段级进度和份数余量必须在跨进程锁内一并原子落盘，预览和 SDK 不写回。v5 按需升版、v6+ fail-closed 为目标行为，历史 v4 的 v5+ 拒绝描述仅适用于旧阅读器。此节不是实现或验证证据。

### T2.8-P2 条码架构（待实现）

Core 的分段 HRI、条码反白、点数削减、边框和打印方式以 [ADR-0004 P2](adr/ADR-0004-barcode-bartender-alignment.md#t28-p2-兼容与存储设计2026-12-16待实现) 为契约；渲染与驱动使用设备 DPI 的 1bpp，原生 ZPL 不等效时整对象光栅回退。与 T2.7-P2 共用 v5 按需升版，v6+ fail-closed；不启用 P2 时保持原 v1～v4 判定。历史 T2.8/T2.9 版本描述为当时决策，不代表现行最高版本。
### T2.12 桌面 AI 标签编辑助手（已确认，待实现）

- 将 `AutoLabel.Mcp.Services.TemplateMergeHelper` 中标签 Patch 合并能力及 `McpToolSchemas.BuildLabelSchemaDocument` 的标签 Schema 描述能力下沉至 `AutoLabel.Core` 共享，保留 MCP 协议行为；实现须兼容 Core 的 netstandard2.0，避免直接搬入不兼容 API。MCP 入口仍使用原有锁、指纹和保存语义，AI 只处理内存副本。
- 新增独立轻量 `AutoLabel.Ai`（或桌面/共享层），使用原生 `HttpClient` 和 `System.Text.Json` 实现 OpenAI-Compatible 接口，支持内网 Ollama/vLLM 与公网服务；不引入 `AutoLabel.Sdk` 依赖。`LocalAppConfigService` 的 `LocalAppConfig` 可选 `ai` 节点保存配置，旧配置无节点可加载；API Key 使用 Windows DPAPI `ProtectedData` CurrentUser 密文存储，错误和日志不得泄漏密钥、敏感路径或堆栈。
- Desktop UI-02 集成 UI-10 停靠面板及开关，布局与只读边界遵循 REQ-AI-01；具体 Stitch 设计和页面覆盖由主线同步，未完成前不得视为设计验收通过。
- 客户端构造模板、选中项、字体和可选画布图上下文，区分视觉参考和本地 `ImageAsset`；样本提取受限。BarTender 走 `BarTenderTemplateMigrationService` 的本地只读确定性解析、隔离副本与风险报告，再将报告、草稿、风险及预览交 AI 精修，不伪造解析。候选 Patch 在副本合并、`LabelValidator` 校验并显示摘要；失败只回传脱敏错误，最多两轮修正。明确点击且通过校验后才将候选写入内存并生成单步撤销快照；保存、打印和流水号继续走既有路径，AI 本身不操作它们。
- 未配置、网络异常及不可解析输入均需安全降级；历史 `.albl`、损坏/高版本拒绝、SDK 双目标与架构、MCP 双入口及打印保真按原契约回归。设计取舍和验收见 [ADR-0007](adr/ADR-0007-ai-label-editor.md)。

### T2.13 全局数据源管理、导入导出与 4 码版本联动（2026-12-17，已确认）

详见 [ADR-0008](adr/ADR-0008-global-data-sources-and-versioning.md)：
- **全局数据源仓储（`AutoLabel.Core/Storage`）**：默认存储于 `%LocalAppData%\AutoLabel\global-data-sources.json`（支持配置与 SDK 覆写路径），独立 `schemaVersion=1`（高版本/损坏 fail-closed），沿用进程内锁 + 命名 `Mutex` + `%LocalAppData%\AutoLabel\locks\<路径SHA256>.lock` 独占文件锁 + 临时文件原子替换。提供标准 JSON 导入/导出服务（默认不含运行态进度与上次输入，导入先全量校验再锁内合并，冲突支持跳过/覆盖且覆盖默认保护本机流水进度）。
- **`.albl` 按需升版至 `v6` 与跨机缺失处理**：`DataSegment` 支持 `IsGlobalDataSourceReference` 与只读 `GlobalDataSourceNameSnapshot`；仅当模板实际引用全局数据源时按需写入 `schemaVersion=6`（`v7+` fail-closed），未引用时保持 `v1`~`v5`。打印与严格预览遇缺失引用返回 `GLOBAL_DATA_SOURCE_NOT_FOUND` 拦截；设计器允许打开并提供导入、保留 ID 本地补建与转本地三种恢复方式。
- **锁序、打印、SDK 与 MCP**：同时访问模板与全局库的路径固定按「模板锁 → 全局库锁」加锁防止死锁；打印前按规则原子落盘进度再入队，队列失败不回退；SDK 扩展 `TemplateFieldInfo.IsGlobal` 与路径覆写，传值不写回全局状态、不推进全局流水号；MCP 复用核心解析与全局库。
- **4 码版本号联动**：`Directory.Build.props` 升级为 `1.6.0.0`（`Major.Schema.Patch1.Patch2`，第 2 码绑定 `TemplateManifest.MaxSupportedSchemaVersion`，后 2 码用作 Patch），同步 `AppVersionInfo` 与自动化测试守卫；主窗体保持无版本显示。

### T2.16 形状与任意方向分隔线拖拽绘制、Schema v7 与全链路渲染打印（2026-12-17，已确认）

- **任意方向分隔线模型（`AutoLabel.Core`）**：`LineElement` 沿用包围盒 `(XMm, YMm, WidthMm, HeightMm)` 与 `IsHorizontal`，新增可选 `LineOrientation`（`Horizontal` / `Vertical` / `DiagonalTopLeftToBottomRight` / `DiagonalBottomLeftToTopRight`，默认 `null` 时严格回退 `IsHorizontal`），由包围盒与四向枚举唯一确定起终点，天然兼容平移、多选、对齐分布、90° 旋转、边界校验与撤销重做。
- **`.albl` 按需升版 `v7` 与 4 码版本号 `1.7.0.0`**：`TemplateManifest.MaxSupportedSchemaVersion` 升至 `7`（`DiagonalLineSchemaVersion = 7`）；仅当模板存在斜向分隔线（`DiagonalTopLeftToBottomRight` 或 `DiagonalBottomLeftToTopRight`）时按需写入 `schemaVersion=7`，历史 `v1`~`v6` 及纯水平/垂直线不升版，高于 `v7` fail-closed 拒绝。同步将 `Directory.Build.props` 4 码版本号联动升级为 `1.7.0.0`（`Minor == 7`）并更新版本守卫。
- **全链路渲染、打印与 SDK（`AutoLabel.Rendering` / `AutoLabel.Printing` / `AutoLabel.Sdk`）**：`SkiaLabelRenderer.DrawLine` 完整支持四向绘制与 1bpp 像素对齐；新增轻量单形状轮廓绘制入口（覆盖全部 20 种 `ShapeKind`）供桌面端拖拽实时预览。Windows 驱动（GDI 1bpp）、TSPL/TSPL2（1bpp `BITMAP`）与 ZPL 全保真（`^GFA`）通过 `SkiaLabelRenderer` 自动一致；`ZplCommandGenerator` 原生路径对水平/垂直线输出 `^GB`，对斜向线输出原生 `^GD`（`L`/`R` 对应 `↘`/`↗`）。`AutoLabel.Sdk` 在 `net472`（x86/x64）与 `net10.0` 无 UI 预览/缩略图保持几何一致。
- **桌面端交互与 AI/MCP 契约**：`DesignerCanvasInteractionController` 与 `MainWindow` 实现形状/分隔线拖拽绘制（`< 4 px` 单击回退、`Shift` / `Alt`、分隔线 `<= 3°` 轻吸、`Esc`/右键/失焦取消、单次 Undo）及选中分隔线时的 2 端点手柄编辑；`TemplateEditingHelper`、`McpToolSchemas` 与 `AiLabelAssistantService` 同步支持 `orientation` 读写与非法值校验。

### T2.22 文本属性 P0 对标 BarTender、Schema v10 与 1bpp 渲染架构（2026-12-18，已确认）

- **领域模型与按需升版 `v10`（`AutoLabel.Core`）**：`TextElement` 新增 14 项 P0 属性（`IsUnderline`、`IsStrikethrough`、`FontScaleXPercent` 默认 `100%`、`LetterSpacingMm`、`InvertColors`、`VerticalAlignment`、`AutoFitMode`、`AutoFitMinFontSizePt`、`AutoFitMinScaleXPercent`、`BorderEnabled`、`BorderWidthMm`、`BorderDashStyle`、`BorderCornerRadiusMm`、`BorderPaddingMm`），默认值在 JSON 中全部省略以保证旧模板零漂移；仅当 `UsesTextFormattingP0Features == true` 时在 `TemplateManifest.ComputeRequiredSchemaVersion` 中按需升版至 `TextFormattingP0SchemaVersion = 10`（`MaxSupportedSchemaVersion = 10`），同步 `Directory.Build.props` 4 码版本号为 `0.10.0.0`，`v11+` 与损坏包 fail-closed 拒绝。
- **纯净校验与可选溢出评估解耦（`AutoLabel.Core.Validation` / `AutoLabel.Rendering.Layout`）**：`AutoLabel.Core`（`netstandard2.0`）保持零 `SkiaSharp` 依赖；新增 `ITextOverflowEvaluator` 接口并在 `LabelValidator` 提供可选构造注入，由 `AutoLabel.Rendering` 的 `SkiaTextOverflowEvaluator` 实现并接入 `PrintPipeline`、`AutoLabelClient`、`McpLabelToolDispatcher` 与 `AiLabelAssistantService`，确保 `AutoFitMode` 触及下限仍溢出或边框+内边距导致内容区坍缩时统一在流水号落盘与入队前返回 `AutoLabelErrorCode.TextOverflow`。
- **1:1 DPI 排版与固定绘制顺序（`AutoLabel.Rendering` / `AutoLabel.Printing`）**：`TextLayoutEngine` 按 Unicode 文本元素安全切分支持 `FontScaleXPercent`、`LetterSpacingMm` 与四模式 `TextAutoFitMode` 二分收敛；`SkiaLabelRenderer.DrawText` 严格执行「① 1bpp 边框外框 → ② 内边距纯白隔离 → ③ 反白黑底填充（圆角内缩防外溢） → ④ 1bpp 文本与整数像素下划线/删除线（含垂直对齐）」。`ZplCommandGenerator.GenerateJob` 检测到含 P0 文本特性时自动委托全保真 1bpp `^GFA` 光栅，确保 GDI / TSPL / ZPL 三通道与 `AutoLabel.Sdk`（`net472` x86/x64 与 `net10.0`）完全一致。
- **桌面端与 MCP/AI 契约**：`ElementPropertiesDialog`（`UI-08`）按已归档 Stitch 原图将文本左导航拆分为「字体」「文本格式」「边框」「位置与旋转」「数据源（N）」五页并新增 1bpp 实时预览，同步主界面右侧快速检查器常用项；`LabelSchemaBuilder`、`TemplateEditingHelper`、`McpToolSchemas` 同步全部 14 项字段与新枚举。

### T2.23 `.albl` 文件关联、单实例多标签页、内嵌缩略图与原生 C++ COM 缩略图扩展（2026-12-22，已确认）

- **内嵌 `preview.png` 自动生成（`TemplateThumbnailGenerator`）**：桌面端覆盖保存（`SaveCurrentTemplateAsync`）、另存为（`SaveAsTemplateAsync`）与迁移向导草稿保存（`MigrationWizardService.SaveDraftAsync`）复用 `SkiaLabelRenderer` 按 `203 DPI`（`RenderMode.Preview`，非严格不阻断保存）渲染单张静态快照，等比缩放到最大边 `≤ 512 px`（不放大），绘制白底与 `1 px` 浅灰外框（`#CBD5E1`），写入 `.albl` 既有 `preview.png` 条目；严格克隆 `RuntimeState` 只读展开，不推进流水号、不改变设计态指纹且不触发 `.albl` `schemaVersion` 升版。打印原子更新运行态（`AlblTemplateRepository.SaveRuntimeStateAtomicAsync`）自动保留原有 `preview.png` 字节。
- **单实例多标签页唤起（`ShellCommandLineService` + `SingleInstanceActivationService`）**：`App.xaml.cs` 解析命令行参数（支持 `--register-shell` / `--unregister-shell` 静默注册/注销及 `.albl` 路径）；使用当前用户 SID 哈希隔离的命名 `Mutex` 与 `NamedPipeServerStream`（`PipeSecurity` 显式禁用继承且仅授权 `CurrentUser` SID `FullControl`，限制消息体 `≤ 64 KB` / 路径数 `≤ 32`）。二次启动转发路径至首实例后立即退出；首实例在 UI 线程还原并置顶窗口，复用多标签打开逻辑（新路径开新标签，已打开同路径直接激活复用）；不存在、非 `.albl`、损坏或高版本文件及非法管道负载均 fail-closed 脱敏拦截且不损坏当前状态。
- **当前用户免管理员文件关联（`WindowsShellAssociationService`）**：写入 `HKCU\Software\Classes` 下的 `.albl`、`AutoLabel.Template`（`DefaultIcon` 与 `shell\open\command`）、`.albl\ShellEx\{e357fccd-a995-4576-b01f-234630154e96}` 及 `CLSID\{8B4F2C1E-7A3D-4E91-9C65-2F1A8D3E4B70}\InprocServer32`（`ThreadingModel=Apartment`），并在变更后调用 `SHChangeNotify(SHCNE_ASSOCCHANGED)`；取消关联仅清理本应用键与值，桌面「文件」菜单与命令行均提供入口。
- **原生 C++ x64 COM 缩略图扩展（`src/AutoLabel.ShellExt`）**：独立 CMake 工程（支持 MinGW-W64 UCRT x64 静态链接与 MSVC），零外部运行时依赖（实测仅依赖 Windows 系统 DLL：`KERNEL32.dll`、`GDI32.dll`、`ole32.dll`、`api-ms-win-crt-*`），绝不在 `explorer.exe` 中加载 `SkiaSharp` 或 `.NET` 运行时。实现 `IClassFactory`、`IInitializeWithStream`、`IThumbnailProvider`：仅从只读 `IStream` 解析 ZIP 中央目录提取 `preview.png`（内嵌边界受检的只读 Stored/RFC 1951 Inflate 解码器与 CRC32 校验，硬上限单条目 `≤ 4 MB` 防 Zip Bomb，不访问文件路径或抢占模板锁），经系统自带 WIC PNG 解码器校验宽高 `≤ 2048×2048` 并缩放输出 32bpp `HBITMAP`（`WTSAT_ARGB`）；缺失、损坏或超限返回 `E_FAIL` 由资源管理器平滑回退默认图标。
- **品牌图标扁平化**：基于 T2.10 `AutoLabel.svg` / `AutoLabel-small.svg` 保留斜角标签 + 四芒星 + 字母 `A` 造型，去除底部 `y=5` 3D 底座、高光及复杂渐变，统一为 `#0066CC` + `#FFFFFF` 纯色扁平风格并重制全套 ICO/PNG/托盘资源，供桌面端与 `.albl` 文件关联共享；`AutoLabel.Sdk`（`net472` x86/x64 与 `net10.0`）零改动。
## T4.4 `.albl` 导出 BarTender（待实现）

Desktop 系统保存对话框和 MCP 双通道调用 Core 导出服务；服务校验源、目标及覆盖策略，以 300 DPI 1:1 渲染静态图，在隔离临时目录复制预置单图 `.btw` 种子和图片，通过子进程调用本机 BarTender COM 设置页面、图片路径和保存版本，再输出真实 `.btw` 及可选同目录规格 JSON。子进程失败或超时须清理临时目录并安全拒绝；图片外链或嵌入的可迁移性必须实测，不能假定临时路径在清理后仍有效。无 BarTender 不输出伪造结果。方案及待验证边界见 [ADR-0008](adr/ADR-0008-albl-to-btw-export.md)。不改变 SDK 公开契约。

### T2.24 标签层与条件打印架构（ADR-0009，Schema v11 / `0.11.0.0`）

- **领域模型与统一解析器（`AutoLabel.Core.Models`）**：新增 `LabelLayer`、`LayerConditionGroup`、`LayerConditionRule` 及 `LayerPrintMode`/`LayerConditionLogicalOperator`/`LayerConditionOperator` 枚举；`LabelTemplate.Layers` 与 `LabelElement.LayerId` 均使用 `JsonIgnoreCondition.WhenWritingNull` 保持 `v1`~`v10` 零漂移。`TemplateLayerResolver` 为全链路单一真相源，提供隐式默认单层（不修改原模板）、设计/打印排序与过滤、逐张条件评估、活动层签名与共享 `ValidateLayers` fail-closed 校验。
- **Schema v11 与 4 码版本联动**：`TemplateManifest.LayersSchemaVersion = 11`、`MaxSupportedSchemaVersion = 11`，`Directory.Build.props` 升至 `0.11.0.0`；未启用层特性的默认单层在保存时不强行写出 `layers` 字段且维持原 Schema 版本；`AlblTemplateRepository` 加载期与 `LabelValidator` 打印前统一 fail-closed 拦截非法层定义与无效 `PrintWhen` 规则。
- **渲染、打印管线与压缩器（`AutoLabel.Rendering` / `AutoLabel.Printing`）**：`SkiaLabelRenderer` 通过 `RenderOptions.IsDesignCanvasPreview` 区分设计态（按 `IsVisible` 过滤并应用 `DesignOpacity`）与打印/预览态（按 `PrintMode` + `PrintWhen` 逐张过滤并强制 1bpp），并提供 `RenderSingleLayerThumbnail` 供层卡片防抖异步生成缩略图；`FontCheckerExtensions.FindMissingFonts` 按可打印层过滤字体；`ZplCommandGenerator` 逐张过滤原生条码杜绝穿透 `Never` 或条件为假层；`PrintRowRunCompressor` 将活动层签名纳入行等价性键防止不同可见层被错误合并。
- **桌面端、SDK、MCP、AI 与只读迁移**：`MainWindow.xaml` 左侧 252px 升级为 3 段可折叠布局（`MainWindow.Layers.cs` + `LayerManagementService` + `LayerPropertiesDialog`），`DesignerCanvasInteractionController` 按层逆序命中并跳过隐藏/锁定层；`AutoLabel.Sdk`、`LabelSchemaBuilder`、`TemplateEditingHelper`、`McpToolSchemas` 与 `BtwXmlMigrationAnalyzer`（只读 BTXML `<Layers>/<Layer>` 提取与不支持脚本降级风险登记）全部同步。

### T2.26 数据源描述、悬停提示与名称默认大写（2026-12-22）

- **数据模型与持久化兼容**：`TemplateField` 新增可选 `Description` 属性（`[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]`），通过 `TemplateField.NormalizeDescription` 将纯空白归一化为 `null`（省略 JSON 属性），非空多行原样保留；`TemplateField.Clone()`、`FieldConfigurationService.CloneFields()`、`GlobalDataSourceStore` 持久化与导入导出及本地/全局作用域互转均完整保留 `Description`。因 `Description` 为纯说明元数据且不影响打印、校验或流水号规则，**不触发 `.albl` `SchemaVersion` 升版**；旧版软件默认忽略未知 `description` 字段并可正常打开（旧版重新保存会丢弃该备注字段）。
- **桌面端与接口同步**：`FieldManagementDialog`（`UI-04`）在名称下方公共区新增多行「描述」输入框（覆盖变量/日期时间/流水号及本地/全局双作用域）；`MainWindow.DataSourcesList`（`UI-02`）与 `FieldManagementDialog` 左侧列表通过轻量展示项 `DataSourceDisplayItem` 与隐式 `ToolTip` 样式（`MaxWidth="320"`、`TextWrapping="Wrap"`）在悬停时展示描述，空描述 `ToolTip` 为 `null` 不弹空框，缺失全局引用保留原提示；`FieldManagementDialog.DisplayNameBox` 与 `ElementPropertiesDialog.SegFieldNameBox` 启用 `CharacterCasing="Upper"` 并在编辑/共享新建提交时做 `ToUpperInvariant()` 规范化且同步 `SdkFieldName`，未编辑的存量旧名称保持不变。`AutoLabel.Sdk`（`TemplateFieldInfo.Description`）与 `AutoLabel.Mcp`（`McpToolSchemas` / `inspect_label`）同步透出可选 `Description`。

### T2.27 扩展 ZXing.Net 7 种条码码制与 Schema v12（ADR-0004，2026-12-22）

- **模型、校验与 Schema v12 按需升版（`AutoLabel.Core`）**：`BarcodeSymbology` 追加 `Gs1QrCode(12)`、`Aztec(13)`、`Interleaved2Of5(14)`、`Code93(15)`、`Codabar(16)`、`Msi(17)`、`Plessey(18)`，共支持 19 种码制；`Is2DSymbology` 纳入 `Gs1QrCode` 与 `Aztec`。新增缺省省略序列化的可选属性 `AztecErrorCorrectionPercent`（默认 23，5..95）、`AztecLayers`（`null`=自动，`-4..-1` 紧凑、`1..32` 标准）、`CodabarStartChar`/`CodabarStopChar`（默认 `'A'`，允许 `A-D`）、`ItfIncludeCheckDigit`（默认 `false`）。`TemplateManifest.ExtendedBarcodesSchemaVersion = 12`、`MaxSupportedSchemaVersion = 12`，`Directory.Build.props` 升至 `0.12.0.0`；仅使用新码制或新属性时按需升 v12，旧 v1～v11 零漂移，v13+ fail-closed。
- **编码、1bpp 渲染与通道回退（`AutoLabel.Rendering` / `AutoLabel.Printing`）**：复用现有 `ZXing.Net 0.16.9`（零新增第三方包），`ZXingBarcodeEncoder` 补齐 7 种码制编码、非法字符/长度/参数预校验与 UK Plessey 5x 网格归一化为 1X 模块矩阵；`Interleaved2Of5` 复用双宽条渲染与 `WideToNarrowRatio (2.0..3.0)`；`Gs1QrCode` 启用 `GS1_FORMAT` 与 GS1 括号 HRI；`BarcodeHriFormatter` 同步分段 HRI；ZPL/TSPL 原生通道无法完全等效时按 ADR-0004 统一整对象 1bpp 光栅回退。
- **桌面 UI、MCP、AI 与迁移兼容**：沿用 `UI-08` BarTender 2016 属性窗风格（用户授权跳过 Stitch 新稿），`ElementPropertyService.SymbologyOptions` 扩充至 19 项，`ElementPropertiesDialog` 增量展示 Aztec / Interleaved 2-of-5 / Codabar 专属面板并复用 QR 面板承接 GS1 QR；`McpToolSchemas`、`LabelSchemaBuilder`、`TemplateEditingHelper`、`ReferenceImageBarcodeScanner`、`BtwXmlMigrationAnalyzer` 与 `NativeBarTenderBtwWriter`（`Gs1QrCode` 按原生 QR 导出并告警，其余 6 种明确跳过告警不产出损坏 `.btw`）全链路同步。


## T4.5 桌面端自动更新与发布流水线架构（2026-12-23）

- **依赖边界**：仅 `AutoLabel.Desktop` 引入 `Velopack`（MIT 协议）；`AutoLabel.Core` 仅保存无依赖的纯 POCO 配置模型（`AppUpdateConfig`、`AppUpdateSourceMode`）及配置读写兼容逻辑；`AutoLabel.Sdk`、`AutoLabel.Rendering`、`AutoLabel.Printing`、`AutoLabel.Mcp`、`AutoLabel.Ai` 零更新依赖。
- **启动入口与生命周期**：`AutoLabel.Desktop` 采用显式 `Program.Main` 入口，在 WPF `App` 启动前运行 `VelopackApp.Build()`，挂接 `OnAfterInstallFastCallback` / `OnAfterUpdateFastCallback`（调用 `WindowsShellAssociationService.RegisterCurrentUser()`）与 `OnBeforeUninstallFastCallback`（调用 `WindowsShellAssociationService.UnregisterCurrentUser()`），确保版本目录切换后资源管理器缩略图扩展 `AutoLabel.ShellExt.dll` 正确指向新目录，避免旧目录被 `explorer.exe` 占用导致覆盖失败。
- **四态更新源解析与离线降级**：`AppUpdateService` 将配置映射为 Velopack `IUpdateSource`（`GithubSource`、`SimpleWebSource`、`SimpleFileSource` 或 `Disabled`），在发起网络/目录访问前先校验协议与路径合法性；非 Velopack 安装态（`!UpdateManager.IsInstalled`）明确识别为非安装版，不抛未处理异常；网络/IO 失败统一脱敏记录日志，不阻断启动、设计与打印。
- **版本映射与发布流水线**：`Directory.Build.props` 的四段 `VersionPrefix`（如 `0.14.0.0`）作为软件与 SDK 单一真相；Velopack 遵循 SemVer 3 段主版本规范时，发布脚本与工作流按明确规则映射（四段末位为 `0` 时映射为 `Major.Schema.Patch1`，非 `0` 时映射为 `Major.Schema.Patch1-r.<Patch2>` 或等价严格单调递增 SemVer，以实际 `vpk pack` 验证结果为准）并在发布说明中保留完整四段版本与 `SHA256SUMS.txt`。
- **重启保护**：点击「立即重启并更新」前在主窗口执行统一守卫（存在未保存模板或打印任务进行中时阻断重启并给出温和引导），绝不静默强杀或自动重启。

## T2.33 桌面端多语言架构（简体中文 / 英文 / 越南语，方案 A，2026-12-23）

- **核心层本地化与配置兼容（`AutoLabel.Core`）**：
  - `LocalAppConfig` 新增可选 `UiLanguage` 字段（`zh-CN` / `en-US` / `vi-VN`，仅保存于本机 `%LocalAppData%\AutoLabel\config.json`，不写入 `.albl` 模板，不触发 Schema 升版）；缺失或非法语言码容错归一为 `null` 并默认回退 `zh-CN`。
  - `CoreLocalization` 提供零第三方依赖的语言码归一化、文化信息同步与全量 25 个 `AutoLabelErrorCode` 三语标题/消息脱敏映射，保持 `AutoLabelErrorCode` 枚举与 `AutoLabel.Sdk`（`net472` x86/x64 与 `net10.0`）公开契约完全不变。
- **桌面端动态热切换与离线资源（`AutoLabel.Desktop`）**：
  - 内置 `Resources/Strings.zh-CN.xaml`、`Strings.en-US.xaml`、`Strings.vi-VN.xaml` 三套离线 UTF-8 `ResourceDictionary`（无外网依赖）；`LocalizationService` 负责热替换 `Application.Current.Resources.MergedDictionaries`（并在无 `Application.Current` 的无头测试环境下通过 `AttachWindow(Window)` 自动挂载和热替换），同步 `CoreLocalization.CurrentLanguage`、`CultureInfo.CurrentUICulture` 并广播 `LanguageChanged` 事件刷新窗口标题、模式标签与状态栏，实现**零重启即时切换**。
  - 主窗口及全部 14 个弹窗字体回退链调整为 `"Segoe UI, Microsoft YaHei UI"`，确保越南语拉丁扩展重音字符与简体中文混排清晰无缺字。
  - `ValidationAlertService` 在非中文模式下通过 `CoreLocalization` 对全部前置校验拦截卡片做三语本地化包装，`zh-CN` 下保持原有精确中文消息零变更。
- **安装首次运行语言选择与帮助菜单入口**：
  - `Program.Main` 在 `VelopackApp.Build()` 中接入 `.OnFirstRun(...)` 标记安装首次运行；`App.OnStartup` 结合 `ShellCommandLineService` 的 `--lang zh-CN|en-US|vi-VN` 参数与本地 `UiLanguage` 配置判定是否弹出 `UI-14` `LanguageSelectionDialog`（首次弹窗期间临时切换 `ShutdownMode.OnExplicitShutdown` 防止关闭弹窗误退出进程）。
  - 主窗体顶栏「帮助 ▾」菜单内新增 `LanguageMenuBtn`（「语言 / Language / Ngôn ngữ...」），打开 `UI-14` 支持实时预览、确认持久化与取消自动回滚。


## T4.6 LabelCraft 全量品牌重命名与 `.lcf`/`.albl` 双后缀兼容架构（2026-12-24）

- **全量命名空间与模块映射**：`AutoLabel.*` → `LabelCraft.*`，`AutoLabelErrorCode` → `LabelCraftErrorCode`，`AutoLabelException` → `LabelCraftException`，`AutoLabelClient` → `LabelCraftClient`；`Directory.Build.props` 同步 `Company=LabelCraft`、`Product=LabelCraft`。
- **双后缀兼容策略**：`TemplateFileExtensions` 统一定义主扩展名 `.lcf` 与兼容扩展名 `.albl`；保存/另存为/新建草稿默认 `.lcf`；读取、拖放、命令行、SDK、MCP 与 `LabelCraft.ShellExt.dll` 缩略图扩展对 `.lcf` 与 `.albl` 一视同仁（同一 ZIP 容器与 Schema 校验逻辑）。
- **无损配置迁移**：`LocalAppConfigService` 与 `FileGlobalDataSourceStore` 默认路径迁至 `%LocalAppData%\LabelCraft\`，首次读取前若目标文件不存在且旧 `%LocalAppData%\AutoLabel\` 存在合法文件，通过原子临时文件只读复制迁移，绝不修改或删除旧目录，确保回退安全。
- **安装包隔离**：Velopack `--packId LabelCraftApp` 安装至 `%LocalAppData%\LabelCraftApp`，与数据目录 `%LocalAppData%\LabelCraft` 物理隔离，避免首次安装误判已安装及卸载误删配置。
