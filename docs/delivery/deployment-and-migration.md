# AutoLabel 部署、实机校准与 BarTender 迁移 SOP（交付草稿）

> **文档状态**：草稿，待验部分不作为正式操作依据（随 M4 多品牌实机验收与迁移工具交付补齐实测型号表与校准参数）。

## 1. 桌面端部署与升级
- 运行环境要求（Windows 10 / 11）、安装包分发与离线升级步骤。
- **本地配置升级兼容（`T2.1-RC2` / `T2.20-P1` 草稿，待实窗升级验证）**：2026-12-15 取消设计模式密码并改为默认启动进入「模板设计模式」后，升级覆盖安装无需清理既有 `%LocalAppData%\AutoLabel\config.json`——旧配置中的历史 `designPassword*` 字段会被自动忽略，既有「模板 → 本机上次打印机」记忆与「最近使用模板」列表原样保留，后续保存配置不再写入密码哈希（旧 `--reset-design-password` 命令行参数已移除）；2026-12-18 `T2.20-P1` 新增可选 `customMediaPresets` 数组保存本机自定义耗材预设（向下兼容缺省旧配置，内置预设不写入磁盘，自定义预设仅存本机不写入 `.albl`）。
- 共享目录存放 `.albl` 的现场协作规范（同一模板同一时间单机使用，定期自行备份）。

## 2. 多品牌打印机驱动配置与实机校准验收
- Zebra / TSC / 国产品牌 Windows 驱动纸张尺寸设置要点（整排宽度核算）。
- ±1 mm 位置/尺寸实测与偏移校准步骤、12 种码制工业扫码枪验收清单。
- 若启用原生指令通道（ZPL/TSPL）的切换与回退步骤。

## 3. BarTender 存量 `.btw` 分批迁移 SOP（对应 `UI-07`）
> 说明：桌面端 `UI-07` 辅助迁移向导已完成只读分析、风险显式标记、强制人工确认首批起始号与 `.albl` 草稿生成的自动化验证；实际 BarTender 2016 本机联调、原始样本对照及新旧同数据实打验收待现场 M4 环境补齐。

- 模板盘点与分批优先级建议。
- **只读辅助迁移入口（`UI-07`）**：在模板设计模式顶部工具栏点击「迁移向导 (.btw)」（日常打印模式下隐藏），仅选择样本副本（BTXML `.xml` 导出副本或 `.btw` 副本）；向导全程以只读方式打开并展示源文件 SHA-256 校验值，严禁修改或覆盖原样本文件。
- **风险核对与人工补全**：向导在界面清单中列出已识别的命名数据源与文字/条码对象，并显式标记 `VBScript`、`MultiSegment`、尺寸/坐标/旧流水号人工核对及未安装 BarTender 2016 时的原始二进制 `.btw` 限制（不伪造自动提取结果）；向导内可补全模板名、单张尺寸与流水号规则，生成草稿后再到设计器补全其余普通字段、多列设置与版式精调。
- **强制确认与安全落盘**：切换样本或修改尺寸/流水号关键参数时确认勾选自动清零；生成 `.albl` 草稿前必须勾选确认已核实全部风险项、旧流水号含义及首批起始号（未勾选或参数非法时禁止生成，取消不写盘），写入时获取跨进程命名 `Mutex` 锁并通过临时文件原子替换落盘（禁止覆盖源文件）；草稿生成后需在设计器精调版式，并执行新旧样张同数据对照实打验收（`TC-HW-01/02/05`）。

## 4. MCP 标签服务部署与配置（`T3.6` / `T3.7` 交付草稿，待实窗与实机验证）
> 说明：`AutoLabel.Mcp`（stdio）与 `AutoLabel.Desktop` 内嵌本机回环 Streamable HTTP MCP 托管均已完成 Windows 11 自动化测试及独立复核通过（0 阻断）；Windows 10/11 交互实窗、物理热敏打印机实打、跨 Windows 会话/两机共享断网及整体测试尚待现场补验，当前内容为草稿，不作为正式生产操作依据。

- **两种运行形态（零新增外部依赖，支持离线内网）**：
  1. **桌面端内嵌本机回环 Streamable HTTP（`T3.7` 推荐交互方式）**：打开 `AutoLabel.Desktop` 后默认关闭，点击右上角 MCP 状态徽章打开 `UI-09` 设置弹窗，配置白名单目录与端口（默认 `18765`，范围 `1024`~`65535`）并开启开关即可在 `http://127.0.0.1:<port>/mcp` 启动监听（仅绑定 `127.0.0.1` 回环网卡，校验回环 `Host`/`Origin`、仅允许 `POST` 与 `application/json` 并设请求体上限；关闭软件自动释放端口）。配置保存于本机 `%LocalAppData%\AutoLabel\config.json` 的可选 `mcp` 节点（不写入 `.albl`，向下兼容旧版配置文件）。
  2. **独立 stdio 进程（`T3.6` `AutoLabel.Mcp.exe`）**：由外部 MCP 客户端直接拉起，通过命令行 `--workspace-root <绝对目录>` 或环境变量 `AUTOLABEL_MCP_ROOT` 指定本机固定盘 NTFS 白名单目录（命令行参数优先），不开启网络监听端口。
- **工作区白名单要求**：无论 HTTP 还是 stdio 形态，均强制要求已存在的本机固定盘 NTFS 目录；未配置、目录不存在、UNC/映射驱动器、非 NTFS 或重解析点目录均 fail-closed 拒绝文件操作。
- **MCP 客户端接入示例**：
  - Streamable HTTP（桌面端开启后）：`http://127.0.0.1:18765/mcp`（可在桌面端 `UI-09` 一键复制）。
  - stdio（独立进程）：
  ```json
  {
    "command": "D:\\AutoLabel\\AutoLabel.Mcp.exe",
    "args": ["--workspace-root", "D:\\LabelTemplates"]
  }
  ```
- **日志与并发边界**：stdio 模式下 stdout 严格仅用于 JSON-RPC 2.0 通信；两种形态诊断日志均滚动写入 `%LocalAppData%\AutoLabel\logs\`。与桌面端或 SDK 并发访问同一 `.albl` 时共用跨进程锁与原子替换协议，且所有文件操作在获锁后二次校验路径链（防重解析点/硬链接 TOCTOU）。
- **MCP BarTender 转换边界（`T3.8` 草稿，待冷机与实打对照验证）**：`analyze_bartender_template` 与 `convert_bartender_template` 共用 `AutoLabel.Core` 只读迁移核心，严格只读句柄打开白名单内的 `.btw` / `.xml` 副本（禁用写/删共享），绝不修改或覆盖源文件；本机已安装 BarTender 2016 Automation SDK 时仅在工作区外的隔离临时目录（句柄防联接替换锁定，完成或超时强杀等待退出后清理）创建只读探针副本，未安装 BarTender 时诚实降级为 `fallback_unparsed` 且明确标记 `dimensionsExtracted: false`，绝不伪造提取结果。


## 6. `.albl` v5 格式升级与兼容边界（`T2.7-P2` 草稿，待旧版实机验证）

- **按需升版与旧版隔离**：自 `T2.7-P2` 起，`AutoLabel` 最高支持 `.albl` `schemaVersion=5`。仅当模板启用任一 P2 数据源转换或序列化特性时才按需升版至 `v5`；未启用 P2 特性的历史 `v1`～`v4` 模板保存重开仍保持原版本与语义。
- **升级与回退注意**：旧版软件（仅支持至 `v4`）打开 `v5` 模板将按 fail-closed 规则拒绝加载（返回 `TemplateVersionUnsupported`）且不损坏原文件；现场启用 `v5` 特性前建议统一升级同产线客户端与 SDK，并在必要时提前备份原模板文件，严禁使用旧版软件覆盖保存含 P2 特性的模板。
- **待验证范围**：真实旧版安装包打开 `v5` 文件的跨版本实机验证尚未执行。
## 5. 桌面端 AI 标签编辑助手部署与安全边界（T2.12 草稿，待实网与冷机验证）

- **网络与离线策略**：`AutoLabel.Ai` 仅由 `AutoLabel.Desktop` 引用（`AutoLabel.Sdk` 零依赖，保持 `net472` x86/x64 与 `net10.0` 无 UI 兼容）。支持内网自建 OpenAI-Compatible 服务（Ollama / vLLM / 私有网关）或公网 API；纯离线内网环境不配置 AI 时自动降级，不影响既有设计、MCP、SDK 与打印功能。
- **配置与密钥安全**：AI 连接参数保存于 `%LocalAppData%\AutoLabel\config.json` 的可选 `ai` 节点（`endpointUrl`、`model`、`protectedApiKey`、`timeoutSeconds`、`includeCanvasSnapshotDefault`），向下兼容历史 `config.json` 且不写入 `.albl`。`API Key` 使用 Windows DPAPI（`ProtectedData`，`DataProtectionScope.CurrentUser`）加密为 `dpapi:v1:` 密文落盘；若在另一 Windows 用户会话下无法解密或密文损坏则 fail-closed 提示重新配置。
- **日志脱敏与数据边界**：诊断日志滚动写入 `%LocalAppData%\AutoLabel\logs\`，严格剥离 API Key、`Authorization` 头、本地绝对路径、堆栈与附件原文；向 AI 自动修正回传的校验反馈亦仅包含脱敏的 `AutoLabelErrorCode` 与错误摘要。 `.btw` / BTXML 混合解析仍完全遵守只读源文件与隔离临时副本清理约束。


### T2.16 `.albl` Schema v7 升级与兼容边界（草稿，待实机补验）
- **按需升版与旧版拒绝**：升级至 `1.7.0.0` 后，仅当模板包含斜向分隔线时才会写入 `.albl` `schemaVersion=7`；不包含斜向分隔线的既有模板继续保持 `v1`~`v6`。旧版软件（`<= 1.6.x`）打开含斜向分隔线的 `v7` 模板时将按 `TEMPLATE_VERSION_UNSUPPORTED` fail-closed 拒绝，避免静默丢失斜线方向。
- **待验证范围**：旧版软件实机拒绝 `v7` 模板、Windows 10/11 实窗与物理打印机（GDI/TSPL/ZPL）实打待补验。

### T2.22 `.albl` Schema v10（文本属性 P0）升级与兼容边界（草稿，待实机补验）
- **按需升版与旧版隔离**：升级至 `0.10.0.0` 后，仅当模板包含文本 P0 新特性（字体增强、垂直对齐、Auto Fit、文本边框或反白）时按需写入 `.albl` `schemaVersion=10`；未启用新特性的既有 `v1`~`v9` 模板保存重开仍保持原版本与运行态不变。旧版软件（`MaxSupportedSchemaVersion <= 9`）打开 `v10` 模板将按 `TEMPLATE_VERSION_UNSUPPORTED` fail-closed 拒绝，不损坏原文件；现场启用前建议统一升级同产线客户端与 SDK。
- **待验证范围**：旧版二进制实机打开 `v10` 拒绝验证、Windows 10/11 四档 DPI 实窗（`TC-TXT-09`）与物理打印机实打（`TC-TXT-10`）待补验。

### T2.23 `.albl` 文件关联与原生缩略图扩展部署（草稿，待 Win10/11 实机补验）
- **部署产物与零外部依赖**：`AutoLabel.ShellExt.dll`（原生 C++ x64 COM DLL，仅依赖 Windows 系统 DLL，无 VC++/MinGW 运行时依赖）随 `AutoLabel.Desktop.exe` 放置于同一目录即可离线内网部署。
- **免管理员注册与迁移路径修复**：支持在软件「文件」菜单点击「注册/修复 .albl 文件关联」或通过命令行 `AutoLabel.Desktop.exe --register-shell` 写入 `HKCU\Software\Classes`（仅当前用户，无需 UAC 提权）；卸载或移动目录前可执行 `--unregister-shell` 或在菜单点击「取消 .albl 文件关联」（若 `explorer.exe` 占用旧版 DLL，注销后重新登录或重启资源管理器即可释放）。
- **待验证范围**：Windows 10/11 真实资源管理器双击唤起、大图标缩略图展示、刷新缓存、损坏/旧模板回退默认图标及 MSVC 工具链编译验证待实机补验。
## 7. `.albl` 导出 BarTender `.btw` 部署与兼容边界（T4.4-RC1 草稿，待 10.1 独立低版本与 Win10/11 实窗补验）

- **零外部运行依赖**：自 T4.4-RC1 起，`.albl` → `.btw` 导出（桌面端「另存为」与 MCP `export_albl_to_bartender` 工具）由 `AutoLabel.Core` 内置纯托管 MFC `CArchive` 序列化器离线完成，**不再依赖本机安装 BarTender 2016，也不再需要现场部署 `BarTenderPictureSeed.btw` 外部种子模板**。
- **格式与兼容边界**：
  - 统一输出 **BarTender 10.1 兼容格式（`ArchiveVersion = 88634`）**，支持在 BarTender 中直接打开并编辑原生文字、一维/二维码（Code 128、Code 39、EAN-13、QR、DataMatrix）、矩形、直线与图片图层；内置纯净原语资源（`NativeBtwPrimitives10_1.bin`）已剥离个人作者名与本地打印机路径，不引用任何第三方存量 `.btw` 样本。
  - 保留 `targetVersion`（`2016R1` / `10.1`）输入兼容，但对外明确区分请求兼容目标与实际输出格式（`10.1`）；暂不支持的高级特性通过 `warnings` 按对象明确提示。
- **待验证范围**：BarTender 10.1 独立低版本实机打开、其他 2016+ 版本实机打开、无 BarTender 纯净冷机实机与 Windows 10/11 交互实窗验证待补验。

## Schema v11（`0.11.0.0`）标签层升级与迁移兼容说明

- **按需升版与向下兼容**：版本 `0.11.0.0` 将最大支持 `.albl` 格式版本提升至 **Schema `v11`**。打开并重新保存未启用多层、非默认层属性或显式 `layerId` 的 `v1`~`v10` 旧模板时，继续保持原有 `v1`~`v10` 版本且不强行写出 `layers` 字段；启用标签层或条件打印特性的模板将按需写入 `v11`，旧版软件（上限 `< 11`）打开 `v11` 时将 fail-closed 返回 `TemplateVersionUnsupported`。
- **BarTender `.btw` XML 只读层迁移**：`BtwXmlMigrationAnalyzer` 支持从 BTXML 只读提取 `<Layers>/<Layer>` 结构、对象归属与顺序，遇不支持的条件脚本自动安全降级为「始终打印」并登记 `LayerPrintConditionUnsupported` 风险项供人工复核；原始 `.btw`/`.xml` 样本保持只读不变。
- **待验证范围**：Windows 10/11 四档 DPI 实窗（`TC-LYR-13`）、物理 GDI/ZPL/TSPL 打印机实打（`TC-LYR-14`）及旧版二进制打开 `v11` 拒绝验证（`TC-LYR-15`）待补验。

### T2.26 数据源描述（`TemplateField.Description`）兼容边界（草稿，待旧版二进制与实窗补验）

- **不触发 `.albl` 升版与旧版混用边界**：数据源「描述」为可选纯备注元数据（纯空白归一化为 `null` 并省略 JSON 属性），填写描述**不提升 `.albl` `SchemaVersion`**，旧版软件默认忽略未知 `description` 字段可正常打开并打印；但若使用旧版软件重新保存该模板，新添加的 `description` 备注字段会被丢弃（不影响打印内容、校验与流水号进度）。
- **待验证范围**：旧版真实二进制打开与重存实测（`TC-DS-28`）及 Windows 10/11 实窗悬停与输入大写观感（`TC-DS-29`/`TC-DS-30`）待补验。


## 8. 桌面端自动更新与发布部署（T4.5 草稿，待 GitHub Actions 与 Win10/11 实机安装升级补验）

- **四态更新源与离线内网支持**：
  - `AutoLabel.Desktop` 支持 4 种更新源模式：`GitHub`（默认 `https://github.com/88887/AutoLabel` Releases）、`Http`（内网静态 HTTP/HTTPS 目录）、`LocalDirectory`（本机或局域网 UNC 共享目录如 `\\fileserver\AutoLabel\updates`）以及 `Disabled`（关闭/纯离线）。
  - 配置保存于 `%LocalAppData%\AutoLabel\config.json` 的可选 `update` 节点（不写入 `.albl` 模板），向下兼容旧版配置文件；离线或断网时静默记录脱敏日志至 `%LocalAppData%\AutoLabel\logs\updater-YYYYMMDD.log`，绝不阻断设计与打印。
- **单一版本源与打包发布**：
  - 版本单一真相为 `Directory.Build.props` 中的 `VersionPrefix`（四段格式 `Major.Schema.Patch1.Patch2`）；Velopack 打包自动将末位为 `0` 的四段版本映射为三段 SemVer（如 `0.14.0.0` → `0.14.0`）。
  - **GitHub 自动发布**：修改 `VersionPrefix` 并推送匹配标签（如 `0.14.0.0`，不带 `v` 前缀）后，`.github/workflows/release.yml` 自动构建 `AutoLabel.Desktop`（含 `AutoLabel.Mcp.exe`、`AutoLabel.ShellExt.dll`、`AutoLabelTemplate.ico`）Velopack 安装包（`AutoLabelApp-win-Setup.exe`，安装于 `%LocalAppData%\AutoLabelApp`，与用户数据目录 `%LocalAppData%\AutoLabel` 物理隔离，避免首次安装误判已安装及卸载误删配置/日志）与增量包、独立 `AutoLabel.Sdk-<ver>.zip` 及 `SHA256SUMS.txt` 并发布至 GitHub Releases。
  - **内网离线打包与分发**：在预缓存依赖的构建机上运行 `pwsh -File scripts/Publish-VelopackRelease.ps1 -Offline -IncludeSdk` 生成更新包目录，将其中的 `releases.win.json`、`RELEASES`、`*.nupkg` 与 `AutoLabelApp-win-Setup.exe` 拷贝至内网 HTTP 目录或局域网共享文件夹即可。
- **`AutoLabel.ShellExt.dll` 升级重注册**：安装与增量升级完成后 Velopack 生命周期钩子自动调用 `WindowsShellAssociationService.RegisterCurrentUser()` 将 `HKCU` 关联指向新版本目录；卸载前自动调用 `UnregisterCurrentUser()` 清理注册表。
- **SDK 零依赖红线**：`AutoLabel.Sdk` 不引入 Velopack 或任何 UI/网络更新组件，继续保持 `net472`（x86/x64）与 `net10.0` 无 UI 兼容，随 Release 附件按需手动升级。
- **待验证范围**：真实 GitHub Actions 打 Tag 云端发布、Windows 10/11 实机 `Setup.exe` 安装 → 增量升级 → 资源管理器 `.albl` 缩略图关联与卸载清理（`TC-UPD-06`/`TC-UPD-08`）待补验。

## 9. 多语言部署与命令行静默预置（T2.33 草稿，待实机安装补验）

- **内置离线三语资源**：简体中文（`zh-CN`）、英文（`en-US`）、越南语（`vi-VN`）全部随安装包离线内置，无需联网下载语言包。
- **安装首次启动与静默预置**：安装完成后首次启动自动弹出语言选择框（`UI-14`）；产线批量部署或快捷方式启动可通过命令行参数 `--lang zh-CN`、`--lang en-US` 或 `--lang vi-VN`（也支持 `--lang=en-US`）静默写入 `%LocalAppData%\AutoLabel\config.json` 的 `uiLanguage` 字段并跳过首次弹窗。
- **配置与模板隔离**：界面语言仅保存于本机 `config.json`，不写入 `.albl` 模板文件，多语言工位可无缝共用同一份产线 `.albl` 模板与全局数据源。
- **待验证范围**：Windows 10/11 实机 `Setup.exe` 安装后首次运行语言选择弹窗及多档 DPI 英文/越南语排版（`TC-I18N-08`）待实机补验。


## 9. LabelCraft 品牌重命名与 `.lcf` / `.albl` 双后缀升级说明（T4.6 草稿，待实机安装与双后缀关联补验）

- **全量命名空间与安装包切换**：自 `T4.6` 起，产品正式更名为 **LabelCraft**（解决方案 `LabelCraft.sln`，安装包 `LabelCraftApp-win-Setup.exe`，安装目录 `%LocalAppData%\LabelCraftApp`，桌面快捷方式 `LabelCraft`，默认 GitHub 更新源 `https://github.com/88887/LabelCraft`）。旧版 `AutoLabelApp` 安装包不能跨 `packId` 自动升级，现场首次升级需运行一次 `LabelCraftApp-win-Setup.exe`，之后恢复正常增量自动更新。
- **用户数据无损迁移**：本地数据目录迁至 `%LocalAppData%\LabelCraft\`（日志位于 `%LocalAppData%\LabelCraft\logs\`）。首次启动时若新目录无 `config.json` 或 `global-data-sources.json` 且旧 `%LocalAppData%\AutoLabel\` 对应文件存在，软件以只读方式自动复制迁移至新目录，**绝不修改或删除旧目录文件**。
- **`.lcf` 主后缀与 `.albl` 兼容**：新建保存、另存为与迁移向导默认输出 `.lcf`，打开、拖放、命令行、SDK、MCP 及原生 `LabelCraft.ShellExt.dll` 缩略图扩展均同时兼容 `.lcf` 与 `.albl`；`WindowsShellAssociationService` 同时注册 `.lcf`（主）与 `.albl`（兼容）并指向独立白底折角 `LCF` 文件图标（`LabelCraftTemplate.ico`），与蓝底 `LC` 软件图标明确区分。
- **待补验边界**：Win10/11 实机安装 `LabelCraftApp-win-Setup.exe`、桌面快捷方式与 `.lcf`/`.albl` 文件图标区分观感、资源管理器缩略图与卸载清理（`TC-BRD-06`）待实机补验。
