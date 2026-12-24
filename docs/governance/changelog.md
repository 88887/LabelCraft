# 项目变更记录

## 2026-12-24 T4.6 LabelCraft 全量品牌重命名、`.lcf` 后缀兼容与品牌图标焕新（L3 复杂，Terra R3 终审通过，待实机补验）

- **修改内容与原因**：按用户确认的 L3 方案将项目全量重命名为 **LabelCraft**：① **全量模块与 SDK 更名**：`AutoLabel.sln` → `LabelCraft.sln`，8 个源码模块（含原生 C++ COM `LabelCraft.ShellExt`）与 6 个测试项目全量迁至 `LabelCraft.*`，公开类型更新为 `LabelCraftClient`、`LabelCraftErrorCode`、`LabelCraftException`，保持 `LabelCraft.Sdk` 零 UI/零 Velopack 依赖及 `net472` x86/x64 + `net10.0-windows` 双目标兼容；② **`.lcf` 主后缀与 `.albl` 全链路兼容**：新增 `TemplateFileExtensions` 统一管理 `.lcf`（主保存/另存为/迁移草稿）与 `.albl`（打开/拖放/命令行/SDK/MCP/AI/缩略图向下兼容），`WindowsShellAssociationService` 同时注册与按归属清理 `.lcf` 与 `.albl`，`LabelCraft.Mcp` 优先读取 `LABELCRAFT_MCP_ROOT` 并回退 `AUTOLABEL_MCP_ROOT`；③ **无损配置迁移与跨版本锁兼容**：数据目录迁至 `%LocalAppData%\LabelCraft\`，首次启动以直接只读流 fail-closed 原子复制迁移旧 `%LocalAppData%\AutoLabel\` 的 `config.json` 与 `global-data-sources.json`（绝不修改或删除旧目录，读取/占用/权限错误 fail-closed 抛 `TemplateCorrupted`），自动将旧默认更新源 `88887/AutoLabel` 升级至 `88887/LabelCraft`（保留自定义源），同时保持跨版本统一锁协议（`%LocalAppData%\AutoLabel\locks` + `AutoLabel_Tpl_`）确保与 `T1.3-RC1+` 旧版并发互斥；④ **Stitch 品牌图标与安装包**：通过 Stitch（`screens/c39fe8fca533479d903e8b509577cf8b`）设计并生成 8 帧 `LabelCraft.ico`（蓝底 `LC` + 定位折角 + 条码）与 8 帧 `LabelCraftTemplate.ico`（白底折角条码 + 底部蓝标 `LCF`），Velopack 安装包迁至 `LabelCraftApp-win-Setup.exe`（`%LocalAppData%\LabelCraftApp`）。
- **受影响文件与文档**：`LabelCraft.sln`、`src/LabelCraft.*`、`tests/LabelCraft.*`、`Directory.Build.props`、`AGENTS.md`、`README.md`、`CONTEXT.md`、`THIRD-PARTY-NOTICES.txt`、`.github/workflows/release.yml`、`scripts/Publish-VelopackRelease.ps1`、`scripts/Unblock-LabelCraft.ps1`、`docs/design/ui/labelcraft-icon-preview.png`、`prd.md`、`architecture.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`deployment-and-migration.md`、`user-manual.md`、`sdk-guide.md`、`exec-2026-12-24-t4-6.md` 及治理三件套。
- **关联需求与测试**：`REQ-BRD-01`～`03` / `TC-BRD-01`～`06`。
- **验证与复核结果**：`Core.Tests` **155/155**、`Rendering.Tests` **146/146**、`Desktop.Tests` **305/305**、`Mcp.Tests`、`Ai.Tests`、`LabelCraft.ShellExt.Tests.exe`、`LabelCraft.Sdk.Net472Tests`（x64 & x86）及 `Publish-VelopackRelease.ps1 -SelfContained:$true -IncludeSdk` 全部通过；**Codex 6.1 Terra (Medium)** 经 R1～R3 复核，R3 终审 **通过**（0 阻断，源码与产物 SHA-256 指纹 100% 一致）。证据：[exec-2026-12-24-t4-6.md](../testing/executions/exec-2026-12-24-t4-6.md)。
- **未完成项**：新旧版本跨进程互斥实测、Win10/11 实机安装 `LabelCraftApp-win-Setup.exe` 与图标/缩略图观感、GitHub Actions 云端发布及独立整体 `TC-E2E-01/02` 待补验。

## 2026-12-23 T2.33 桌面端多语言支持（简体中文 / 英文 / 越南语，方案 A，Carbon R4 降级终审通过，待实机与 Terra 抽查补验）

- **修改内容与原因**：按用户确认的**方案 A**实现桌面端简体中文（`zh-CN`）、英文（`en-US`）与越南语（`vi-VN`）三语支持：① **Core 配置与三语错误本地化**：新增 `CoreLocalization.cs`（语言码归一化、文化信息同步与全量 25 个 `AutoLabelErrorCode` 三语脱敏标题/消息映射，保持 SDK `net472` x64/x86 与 `net10.0` 契约零变更）；`LocalAppConfig` 新增可选本机 `uiLanguage` 字段（不写入 `.albl`，旧配置与非法值安全回退 `zh-CN`）；② **桌面端零重启动态热切换与离线资源**：新增 `LocalizationService.cs`、三套离线 `Strings.*.xaml`（同时以 `WithCulture="false"` 嵌入并采用线程无关 `XDocument` 解析确保 MTA 后台线程安全）与内嵌三语短语资源 `UiPhrases.en-US.json` / `UiPhrases.vi-VN.json`（覆盖 `MainWindow.xaml` 与全部 15 个弹窗共 704 条唯一可见中文短语；双状态 `Original`/`LastApplied` 与 `SetLocalizedText`/`ClearLocalizedText` 支持运行时动态文本即时热刷新且绝不回写已清空/覆写的旧文案），主窗体与全部弹窗字体回退调整为 `"Segoe UI, Microsoft YaHei UI"` 支持越南语重音字符；③ **安装/首次运行选语言与帮助菜单切换**：接入 Velopack `OnFirstRun` 钩子与 `--lang zh-CN|en-US|vi-VN` 命令行静默参数，新增 `UI-14` `LanguageSelectionDialog`（用户授权跳过 Stitch），主窗体设计模式顶部「帮助 ▾」菜单新增语言切换项（实时预览、确定持久化、取消回滚），同步完成 `ValidationAlertService`、`AppUpdateService` 全量 25 处服务消息与 `UpdateSettingsDialog` 运行时三语化。
- **受影响文件与文档**：`CoreLocalization.cs`、`LocalAppConfigService.cs`、`LocalizationService.cs`、`AppUpdateService.cs`、`ShellCommandLineService.cs`、`ValidationAlertService.cs`、`LanguageSelectionDialog.xaml/.cs`、`Program.cs`、`App.xaml/.cs`、`MainWindow.xaml/.cs`、全部 14 个既有弹窗 XAML/CS、`Strings.*.xaml`、`UiPhrases.*.json`、`AutoLabel.Desktop.csproj`；新增 `CoreLocalizationAndConfigTests.cs`、`LocalizationAndLanguageSwitchTests.cs`，适配 `IndustrialCoolGrayThemeTests.cs`；同步 `prd.md`、`architecture.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`deployment-and-migration.md`（草稿）、`exec-2026-12-23-t2-33.md` 及治理索引。
- **关联需求与测试**：`REQ-LOC-01`～`04` / `UI-14` / `TC-I18N-01`～`08`。
- **验证与复核结果**：全量自动化全部通过（`Core` 155/155、`Rendering` 142/142、`Desktop` 295/295 + R4 复验 8/8 & 7/7、`Mcp` 37/37、`Ai` 17/17、`Sdk.Net472Tests` x64 & x86 各 25/25 + 扩展全过）；经 Terra R1–R3 逐项整改后，R4 因 Terra 服务明确提示额度不足（`usage limit`）按规则自动降级由 **Gemini 4 Carbon (Medium)** 独立复验并**降级通过**（0 阻断）。证据：[exec-2026-12-23-t2-33.md](../testing/executions/exec-2026-12-23-t2-33.md)。
- **未完成项**：待 Terra 额度恢复后补一次 L3 终审抽查；另待 Windows 10/11 实机安装首次运行与多档 DPI 英文/越南语排版目视（`TC-I18N-08`）及独立整体 `TC-E2E-01/02` 补验。

## 2026-12-23 T4.5 桌面端自动更新与 GitHub Actions 发布流水线（L3 复杂，Velopack 方案 A，Terra R3 终审通过，待云端发布与实机补验）

- **修改内容与原因**：按用户确认的**方案 A**为 `AutoLabel.Desktop` 建立基于 Git Tag 驱动的自动更新与离线内网分发能力：① **四态配置与兼容**：`AutoLabel.Core.Configuration.LocalAppConfigService` 新增 `AppUpdateSourceMode`（`GitHub` / `Http` / `LocalDirectory` / `Disabled`）与 `AppUpdateSettings`（默认 `GitHub` + `AutoCheckOnStartup = true`，严格校验 URL/UNC 绝对路径并拒绝内嵌凭据，向下兼容旧版 `config.json`）；② **Velopack 入口与更新服务**：仅在 `AutoLabel.Desktop` 引入 `Velopack 1.2.161`（`AutoLabel.Sdk` 零依赖），显式 `Program.Main` 入口最前执行 `VelopackApp.Build()...Run()`，安装与升级后自动调用 `WindowsShellAssociationService.RegisterCurrentUser()`、卸载前调用 `UnregisterCurrentUser()`；`AppUpdateService` 实现四态源映射、关闭态零 IO、非安装态与断网异常脱敏降级、5 MB / 14 天滚动日志（`%LocalAppData%\AutoLabel\logs\updater-YYYYMMDD.log`）以及未保存模板/打印中重启守卫；③ **UI 入口与 `UI-13` 弹窗**：顶栏「帮助 ▾」新增「检查更新与设置...」、底栏新增温和蓝色徽标 `UpdateAvailableBadgeBtn`、「关于 AutoLabel」弹窗新增「检查更新...」、新增工业冷灰 `UpdateSettingsDialog`（授权跳过 Stitch）；④ **CI 发布与本地离线打包**：新增 `.github/workflows/release.yml`（Tag 与 `Directory.Build.props` 强校验、MSVC 编译 `AutoLabel.ShellExt.dll`、逐项测试退出码检查、Velopack 打包、SDK 压缩包与 GitHub Releases 发布）及 `scripts/Publish-VelopackRelease.ps1`（严格锁定单一版本源、强制核验 `AutoLabel.ShellExt.dll` 与必需产物、支持 `-Offline` 与 `-IncludeSdk`、输出 `SHA256SUMS.txt`）。
- **受影响文件与文档**：`LocalAppConfigService.cs`、`AutoLabel.Desktop.csproj`、`Program.cs`、`AppUpdateService.cs`、`UpdateSettingsDialog.xaml/.cs`、`AboutVersionDialog.xaml/.cs`、`MainWindow.xaml/.cs`、`AutoLabel.Mcp.csproj`、`.github/workflows/release.yml`、`scripts/Publish-VelopackRelease.ps1`、`THIRD-PARTY-NOTICES.txt`；新增 `AutoUpdateServiceAndUiTests.cs`，同步 `IndustrialCoolGrayThemeTests.cs`、`prd.md`、`architecture.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`deployment-and-migration.md`（草稿）、`user-manual.md`（草稿）、`exec-2026-12-23-t4-5.md` 及治理三件套。
- **关联需求与测试**：`REQ-UPD-01`～`04` / `UI-13` / `TC-UPD-01`～`08`。
- **验证与复核结果**：`Core.Tests` **152/152**、`AutoUpdateServiceAndUiTests` **7/7** + `IndustrialCoolGrayThemeTests`、`Sdk.Net472Tests`（x64 & x86）及 `Publish-VelopackRelease.ps1 -Offline -IncludeSdk` 单版本离线打包全部通过；**Codex 6.1 Terra (Medium)** 经 R1～R3 复核，R3 终审 **通过**（0 阻断）。证据：[exec-2026-12-23-t4-5.md](../testing/executions/exec-2026-12-23-t4-5.md)。
- **未完成项**：正式双版本增量包生成、GitHub Actions 云端发布、Win10/11 实机安装升级卸载、实窗交互及独立整体 `TC-E2E-01/02` 待补验。

## 2026-12-23 T2.32 按预计打印通道分层核对驱动纸张状态（L3 复杂，方案 A，Terra R5/R6 终审通过，待实窗与实机补验）

- **修改内容与原因**：响应用户反馈 TSC MF3400（300 dpi，4"×6" 默认驱动纸张 104.1×152.4 mm）打印 80×50 mm 模板时误报黄色「驱动纸张不一致」警告，经第一性原理分析并按用户确认的**方案 A**跨模块改善：① **通道透传**：`AutoLabel.Core.Validation.PrinterMediaInfo` 新增向后兼容枚举属性 `PrintChannel`（`PrintChannelKind`：`WindowsDriver = 0` / `ZplRaw = 1` / `TsplRaw = 2`，默认 `WindowsDriver`，兼容 `net472` 与 `.NET 10`）；`AutoRoutingPrintBackend.QueryPrinterMedia` 复用 `ResolveRoute`（含配置覆盖与虚拟/文件端口安全排除）回填预计路由通道，`ZebraZplPrintBackend` / `TsplPrintBackend` 直接查询分别标记对应 RAW 通道，完全保留既有 RAW 零写入安全回退与防重打逻辑；② **分层判定与精度保真**：`PageSetupService.EvaluateDriverPaperMatch` 与 `FormatCompactPrinterStatus` 对未选/不可用保持红灯拦截；可用预计 TSPL/ZPL 原生直发呈现绿灯正常态（按模板整排自动下发尺寸，并说明若提交前发生零写入安全回退至 Windows 驱动时可能使用驱动纸张）；GDI 按总纸张尺寸与容差逐维区分匹配（绿灯）、大纸容小标（中性蓝提示，可直接打印）、任一维模板超出驱动纸张（黄色裁切风险）与不可读取（黄色非阻塞）；新增逐维自适应 `FormatAxisPairMm`（2~6 位小数及 `"R"` 最短精确往返格式），确保任何有限浮点边界均不被舍入掩盖；③ **三处 UI 与 Stitch 同步**：`PageSetupDialog`、`PrintOptionsDialog`、`MainWindow` 统一接入四级语义色与共享格式化逻辑（含主窗口未打开模板分支），保留「打开驱动首选项」入口，并同步归档 `UI-03` Stitch 原图（`screens/5fbec08d58d14ee8ae34b726b28a6480`）。
- **受影响文件与文档**：`LabelValidator.cs`、`AutoRoutingPrintBackend.cs`、`ZebraZplPrintBackend.cs`、`TsplPrintBackend.cs`、`PageSetupService.cs`、`PageSetupDialog.xaml.cs`、`PrintOptionsDialog.xaml.cs`、`MainWindow.xaml.cs`；新增 `PrintChannelMediaRoutingTests.cs`、`PrintChannelPaperCheckUiTests.cs`，适配 4 份既有测试；同步 `prd.md`、`architecture.md`、`ui-coverage.md`、`UI-03-page-setup.png`、`task-plan.md`、`test-cases.md`（`TC-VAL-03`/`TC-UI-18`/`TC-UI-47`/`TC-UI-66`）、`traceability.md`、`user-manual.md`（草稿）、`sdk-guide.md`（草稿）、`exec-2026-12-23-t2-32.md` 及治理三件套。
- **关联需求与测试**：`REQ-VAL-01`、`REQ-DES-01` / `TC-VAL-03`、`TC-UI-18`、`TC-UI-47`、`TC-UI-66`。
- **验证与复核结果**：`Core.Tests` **152/152**、`Rendering.Tests` **142/142**、`Desktop.Tests` **281/281**、`Sdk.Net472Tests`（`win-x64` & `win-x86`）各 **25/25 + 4 项专项** 通过；**Codex 6.1 Terra (Medium)** 经 R1～R6 复核（R5 独立编译 0/0 与受影响 58/58 + 3/3 全通过，R6 终审文档整改 **通过**）。证据：[exec-2026-12-23-t2-32.md](../testing/executions/exec-2026-12-23-t2-32.md)。
- **未完成项**：Windows 10/11 多档 DPI 实窗 `TC-UI-66`、TSC MF3400/Zebra/GDI 物理机实打及独立整体 `TC-E2E-01/02` 待补验。

## 2026-12-23 T4.2 补充：修复 TSC 打印机 TSPL RAW 通道不自动到撕纸位置（L1 轻量，对齐 Zebra 策略，实机通过）

- **修改内容与原因**：响应用户反馈「TSC 的打印机不会自动到撕纸位置，zebra 没这个问题」并经用户确认参照 Zebra 策略修改：① `TsplCommandGenerator.GenerateFullFidelityJob` 改为仅在显式配置 `gapMmOverride`（含 `0` 表示连续纸）或单行模板 `RowGapMm > 0` 时下发 `GAP`，默认 `RowGapMm <= 0` 或多行无覆盖时省略 `GAP`，不再强行下发 `GAP 0 mm, 0 mm` 将已校准间隙/黑标打印机覆盖为连续纸模式（与 `ZplCommandGenerator` 保留打印机传感器设置一致）；② 在 TSPL 指令头补发 `SET TEAR ON`，确保间隙纸打印完成后自动进纸到撕纸位置。
- **受影响文件与文档**：`src/AutoLabel.Printing/Backends/TsplCommandGenerator.cs`、`tests/AutoLabel.Rendering.Tests/TsplAndPrinterProfileTests.cs`、`tests/AutoLabel.Rendering.Tests/PageLayoutP2PipelineAndMigrationTests.cs`；同步 `docs/testing/test-cases.md`（`TC-HW-04f`）及治理三件套。
- **关联需求与测试**：`REQ-PRT-02`、`REQ-PRT-04` / `TC-HW-04`、`TC-HW-04f`、`TC-PAGE-06`、`TC-PAGE-07`。
- **验证结果**：`AutoLabel.Rendering.Tests` **139/139 通过**，`AutoLabel.Sdk.Net472Tests` **x64 与 x86 均全量通过**；TSC 物理机实打撕纸位已通过用户验证。
- **未完成项**：无（本缺陷修复已验证通过）。

## 2026-12-23 T2.31 设计器画布外内容可见与全套交互（只显示不打印）（L3 复杂，方案 A，Carbon R3 终审通过，待实窗补验）

- **修改内容与原因**：响应用户需求「内容在画布外也需要显示，只是不打印；且画布外内容可移动、查看属性与右键弹出菜单」，按用户确认的推荐方案与选项 **A** 跨模块实现：① **渲染与单格裁切**：`SkiaLabelRenderer` 新增 `DesignCanvasRenderResult`、`RenderDesignCanvas`（透明底扩展视口渲染，安全上限 `8192 px / 32M px`；复用动态锚点重定位与正交/任意角旋转精确包围盒，画布内条码不误触溢出）及 `ExpandOrthogonalBarcodeHriOverhangMm`；`RenderRow` 每标签格增加 `ClipRect` 单格裁切，`ZplCommandGenerator` 计入 `CalibrationOffset` 及正交旋转非边框外悬 HRI 越界并回退 `1bpp ^GFA` 光栅通道，确保所有打印与日常预览路径绝不打印画布外内容且不串格；② **桌面显示与交互**：`MainWindow.xaml(.cs)` 保留 `DesignerCanvasSurface` 白纸与标尺/缩放基准，独立 `DesignerCanvasPaperShadow` 承载纸张阴影防裁切，上层叠加不裁切 `DesignerOverflowCanvasImage`（100% 不透明，像素比精准对齐）；外包覆盖可滚动工作区的 `DesignerCanvasWorkspaceHost` 承接画布内外点击选中、`Ctrl` 多选、拖拽移动、8 控点缩放、双击属性/空白页面设置、右键菜单与统一光标；拖拽/缩放期间冻结白纸外边距防坐标系正反馈漂移，释放后解冻并带滚动补偿更新；`DesignerCoordBadge` 解除横向白纸钳制。
- **受影响文件与文档**：`SkiaLabelRenderer.cs`、`ZplCommandGenerator.cs`、`MainWindow.xaml`、`MainWindow.xaml.cs`、`MainWindow.DragDraw.cs`、`MainWindow.MeasurementRulers.cs`；新增 `DesignCanvasOverflowAndPrintClippingTests.cs`、`OutOfCanvasDisplayAndInteractionTests.cs`；同步 `task-plan.md`、`test-cases.md`（`TC-UI-62`～`65`）、`user-manual.md`（草稿）、`exec-2026-12-23-t2-31.md` 及治理三件套。
- **关联需求与测试**：`REQ-DES-01`、`REQ-DES-05`、`REQ-PRT-01` / `TC-UI-62`～`65`。
- **验证与复核结果**：`AutoLabel.Rendering.Tests`（Release）**139/139 通过**、`AutoLabel.Desktop.Tests`（Release）**277/277 通过**；因 Codex 6.1 Terra 于 `09:20` 明确返回 `usage limit` 额度上限，按既定规则降级由 **Gemini 4 Carbon（Medium）** 完成 R1/R2 整改闭环及 R3 终审 **通过**（0 阻断、0 新问题）。证据：[exec-2026-12-23-t2-31.md](../testing/executions/exec-2026-12-23-t2-31.md)。
- **未完成项**：Windows 10/11 多档 DPI 实窗走查（`TC-UI-65`）及独立整体 `TC-E2E-01/02` 待补验。

## 2026-12-23 T2.4-RC6 补充：窗口缩小/还原时固定倍率超界自动切回「适应」（L2 标准，Carbon R1 独立复核通过，待实窗补验）

- **修改内容与原因**：响应用户反馈「软件缩小后自适应没有调整到位」（当画布处于 `400%` 等手动固定倍率时缩小窗口导致标签被滚动条裁切）并按用户确认方案调整 `AutoLabel.Desktop`：① `MainWindow.xaml.cs` 新增 `_lastObservedWindowState`、`TryGetDesignerViewportOuterSize` 与 `DoesFixedZoomCanvasExceedViewport`；② 在 `OnDesignerRulerViewportChanged` 中当视口实际缩小（`e.PreviousSize > 1` 且 `e.NewSize` 缩小超过 `0.5 DIP`）且固定倍率画布（含 48 DIP 外边距）超出新视口时自动调用 `ApplyCanvasZoom(null)` 切回「适应」模式完整居中显示，并在 `StateChanged` 中为 `Maximized -> Normal` 还原补充同口径兜底；③ 显式保护窗口最小化（`WindowState.Minimized`）、窗口放大、固定窗口内手动放大及未超界场景不被误重置，且不改写元素毫米坐标与 `.albl` 格式。
- **受影响文件与文档**：`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`；同步 `docs/testing/test-cases.md`（`TC-UI-16a`）、`docs/delivery/user-manual.md`（草稿）、`docs/testing/executions/exec-2026-12-23-t2-4-rc6-rc1.md` 及治理三件套。
- **关联需求与测试**：`REQ-DES-03`、`UI-02` / `TC-UI-16a`。
- **验证与复核结果**：`AutoLabel.Desktop` Debug/Release 构建均 0 警告 0 错误；隔离产物 `TC_UI_16a` 专项测试 **2/2 通过**（覆盖原有 Fit 零滞后连续缩放与新增缩小超界回退/未超界保留/放大与手动放大保留/最小化保护正反例）；因 Codex 6.1 Terra 明确返回 `usage limit` 额度不足，按授权降级由 **Gemini 4 Carbon（Medium）** 完成 R1 独立复核并 **通过**（0 阻断，2 项非阻断优化建议）。证据：[exec-2026-12-23-t2-4-rc6-rc1.md](../testing/executions/exec-2026-12-23-t2-4-rc6-rc1.md)。
- **未完成项**：Windows 10/11 四档 DPI 实窗交互补验、待并行测试文件收口后标准路径全量 `AutoLabel.Desktop.Tests` 补跑与独立整体 `TC-E2E-01/02`。

## 2026-12-23 T2.24-RC2 条件打印空比较值规则行自动删除（L2 标准，Carbon R2 终审通过，待实窗补验）

- **修改内容与原因**：响应用户对「层属性 -> 打印选项 -> 条件打印」规则行在无内容时自动删除的需求并明确边界：① `LayerPropertiesDialog.xaml.cs` 新增 `OperatorNeedsCompareValue`、`IsEmptyConditionRow`、`IsDescendantOf`（支持 `ContextMenu.PlacementTarget`/`Popup.PlacementTarget` 回溯与防环守卫）、幂等 `RemoveRuleRow` 与 `RemoveEmptyRuleRows`；在 `border.LostKeyboardFocus`（冒泡）、`border.IsKeyboardFocusWithinChanged`、`valBox.ContextMenuClosing`、`sourceCombo/opCombo.DropDownClosed` 触发 `TryAutoRemoveIfEmpty`，当焦点离开规则行且比较值为空或纯空白时立即自动删除该行，同时保护同行控件切换、右键菜单、窗口失活（`IsVisible && !IsActive` 与 `FocusManager.GetFocusedElement(this)` 双重守卫）及「为空/不为空」操作符不误删；② 点击「确定」时 `TryBuildAndValidateResult` 先执行 `RemoveEmptyRuleRows()` 兜底清理，若删空后剩余 0 条规则则阻止保存并提示「条件打印模式至少需要一条有效规则。」。
- **受影响文件与文档**：`src/AutoLabel.Desktop/Views/LayerPropertiesDialog.xaml.cs`、`tests/AutoLabel.Desktop.Tests/LayerDesignerUiTests.cs`；同步 `docs/testing/test-cases.md`（`TC-LYR-06`）、`docs/delivery/user-manual.md`（草稿）、`docs/testing/executions/exec-2026-12-23-t2-24-rc2.md` 及治理三件套。
- **关联需求与测试**：`REQ-DES-12`、`UI-12` / `TC-LYR-06`、`TC-LYR-06b`。
- **验证与复核结果**：隔离构建 0 错误，`LayerDesignerUiTests` **9/9 通过**；因 Codex 6.1 Terra 明确提示 `usage limit` 额度不足，按授权降级由 **Gemini 4 Carbon（Medium）** 完成 R1（`R1-P1-1`/`R1-P1-2`/`R1-P2-3` 全部采纳整改）与 R2 独立复核并终审 **通过**（含独立 Release 9/9 与原生 `TextEditorContextMenu` 实窗探针）。证据：[exec-2026-12-23-t2-24-rc2.md](../testing/executions/exec-2026-12-23-t2-24-rc2.md)。
- **未完成项**：Windows 10/11 四档 DPI 真实桌面交互实窗（`TC-LYR-13`）与独立整体 `TC-E2E-01/02` 待补验。

## 2026-12-23 T2.24-RC1 图层复制快捷键、鼠标上下拖动排序与层属性确定按钮样式修复（L2 标准，Carbon R2 终审通过，待实窗补验）

- **修改内容与原因**：响应用户新增图层复制快捷入口与快捷键、层列表鼠标上下拖动排序及修复「层属性」确定按钮鼠标悬停白底白字的体验需求：① **图层复制快捷入口与快捷键**：设计态全局支持 `Ctrl+J` 与 `Ctrl+Shift+D` 一键复制当前活动层，焦点在层列表内额外支持 `Ctrl+D` 直接复制及 `Ctrl+C`/`Ctrl+V` 同模板复制粘贴层（独占分支不穿透画布剪贴板，基于 `TabId`/`TemplateId` 稳定作用域免疫同模板撤销与保存）；层卡片新增直接复制按钮（`❐`），层列表新增右键菜单（右键先切换选中再弹出，同步纳入浮层方向键隔离，防连点按钮误触发双击属性窗），工具栏 ToolTip 与 `ShortcutGuideDialog` 同步更新；`SetDesignMode` 同步刷新层面板修复切回设计模式按钮灰显问题；`LayerManagementService.DuplicateLayer` 同步克隆同层编组并重映射 ID，`DeleteLayer(..., DeleteObjects)` 同步调用 `ElementGroupService.CleanupGroupsAfterElementChanges` 防止悬空编组；② **图层鼠标上下拖动排序**：新增 `LayerManagementService.MoveLayerToIndex`（重排前显式绑定隐式底层元素 `LayerId` 防归属漂移），层列表启用 `AllowDrop` 与鼠标左键拖拽（忽略子按钮、超系统拖拽阈值启动、提供 `#0066CC` 顶/底 3px 蓝色落点指示线、UI 反序到模型索引精确换算、原地拖动不入撤销栈、单步 `Ctrl+Z`/`Ctrl+Y` 撤销重做及日常打印模式只读阻断）；③ **「层属性」确定按钮悬浮样式修复**：`LayerPropertiesDialog.xaml` 的 `OkBtn` 改用 `Style="{StaticResource PrimaryButtonStyle}"`，消除悬停白底白字问题。
- **受影响文件与文档**：`LayerManagementService.cs`、`MainWindow.xaml`、`MainWindow.Layers.cs`、`MainWindow.xaml.cs`、`ShortcutGuideDialog.xaml`、`LayerPropertiesDialog.xaml`、`LayerDesignerUiTests.cs`；同步 `prd.md`、`task-plan.md`、`test-cases.md`（新增 `TC-LYR-16`/`17`）、`traceability.md`、`user-manual.md`（草稿）、`exec-2026-12-23-t2-24-rc1.md` 及治理三件套。
- **关联需求与测试**：`REQ-DES-12`、`UI-02`、`UI-01` / `TC-LYR-04/05/06/16/16b/17`。
- **验证与复核结果**：隔离构建 0 错误；`LayerDesignerUiTests`（8/8）+ `MergedTitleBarUiTests`（12/12）+ `CanvasSnapAndEditingTests`（11/11）共 **31/31 通过**；`check-docs.ps1` 对本次新增项 0 报错；因主模型 Codex 6.1 Terra 明确提示 `usage limit` 额度不足，按授权降级由 **Gemini 4 Carbon（Medium）** 完成 R1（`R1-01`～`R1-05` 全部采纳整改）与 R2 独立复核并终审 **通过**。证据：[exec-2026-12-23-t2-24-rc1.md](../testing/executions/exec-2026-12-23-t2-24-rc1.md)。
- **未完成项**：Windows 10/11 四档 DPI 真实桌面交互实窗（`TC-LYR-13` 扩展范围）与独立整体 `TC-E2E-01/02` 待补验。

## 2026-12-22 波次 0–3 对标 BarTender 补齐（T2.8-P2/T2.26/T2.8-RC1 收口 + T2.28/T2.29/T2.30，Schema v14 / `0.14.0.0`，Terra 全波次终审通过，待实窗与物理机补验）

- **修改内容与原因**：按用户确认的范围边界（排除 Excel/CSV 导入、外部数据库、VBScript/公式引擎、RFID 与企业套件），完成四个波次连续推进与独立复核闭环：① **波次 0**：解除外部并行编译阻塞，修复 `BarcodeHriFormatter.cs` 分段 HRI 在存在隐藏段且解析值缺失/长度不匹配时的 fail-closed 回退缺陷，补齐虚拟打印机全链路验证 `VirtualPrinterEndToEndVerificationTests`；② **波次 1（`T2.28` · Schema v13）**：新增 `CanvasInteractionModels.cs`、`CanvasFormatPainterAndOrderService.cs`、`MainWindow.CanvasV13.cs`，补齐对象编组/取消编组、9 宫格动态锚点、参考线与吸附、同类型格式刷、Z-Order 叠放顺序、右键菜单、任意角度旋转（`0°～360°` 舍入归一化边界保护，ZPL 非正交角/非默认锚点自动回退 1bpp `^GFA`）与 MCP/AI Patch 契约；③ **波次 2（`T2.29` · Schema v14 / `0.14.0.0`）**：新增 `TypographyV14Models.cs`、`SkiaLabelRenderer.TypographyV14.cs`，补齐段落两端对齐/缩进/段距/`Error`/`Clip`/`Ellipsis` 溢出策略、东亚竖排、表格/布局网格（`TableElement` 合并/反白/数据绑定与重叠校验）、富文本段级样式/上下标（两阶段动态行高与严格溢出/段间距省略号）、圆弧文字及 ZPL 1bpp 光栅回退；④ **波次 3（`T2.30`）**：新增 `ImageDitheringProcessor.cs`（Threshold / Floyd-Steinberg / Ordered Bayer 4×4 与真 1bpp 位打包 `PackTo1BppBytes`，接入 `SkiaLabelRenderer.DrawImage`）、`DateCodeAndJobMetadataHelper.cs`（ISO 8601 周数、儒略日、年月编码表、作业元数据）及 `EplAndCpclCommandGenerators.cs`（`Epl2PrintBackend` / `CpclPrintBackend` 与浓度/速度/切刀透传）。
- **验证与复核结果**：全方案 0 错误；`Core.Tests` **152/152**、`Rendering.Tests` **137/137**、`Desktop.Tests` **262/262**、`Mcp.Tests` **37/37**、`Ai.Tests` **17/17**（合计 605/605）、`Sdk.Net472Tests` **x64 & x86 全部通过**；**Codex 6.1 Terra（Medium）** 逐波次独立复核：`T2.8-RC1`、`T2.26`（R4）、`T2.8-P2`（R5）、`T2.28`（R2）、`T2.29`（R3）、`T2.30`（R2）全部终审 **通过**。证据：[exec-2026-12-22-wave0-virtual-printer.md](../testing/executions/exec-2026-12-22-wave0-virtual-printer.md)、[exec-2026-12-22-waves-1-to-3-bt-alignment.md](../testing/executions/exec-2026-12-22-waves-1-to-3-bt-alignment.md)。
- **未完成项**：Windows 10/11 多档 DPI 交互实窗与物理热敏打印机实打尺测/真机扫码待现场补验。

## 2026-12-22 T2.27 补齐 ZXing.Net 7 种条码码制（Schema v12 / `0.12.0.0`，跳过 Stitch 授权例外，Terra R6 终审通过，待实机与实窗补验）

- **修改内容与原因**：基于现有 `ZXing.Net 0.16.9`（零新增第三方包），按用户确认的 L3 推荐方案补齐其全部 7 种尚未接入的开箱编码器，使 AutoLabel 支持码制由 12 种扩充至 19 种：① **模型与 Schema v12 按需升版**：`BarcodeSymbology` 追加 `Gs1QrCode(12)`、`Aztec(13)`、`Interleaved2Of5(14)`、`Code93(15)`、`Codabar(16)`、`Msi(17)`、`Plessey(18)`，`Is2DSymbology` 纳入 `Gs1QrCode` 与 `Aztec`；新增默认省略序列化的 `AztecErrorCorrectionPercent`（默认 23，5..95）、`AztecLayers`（自动/`-4..-1`/`1..32`）、`CodabarStartChar`/`CodabarStopChar`（默认 `'A'`，`A-D`）、`ItfIncludeCheckDigit`（默认 `false`）；`TemplateManifest.ExtendedBarcodesSchemaVersion = 12`、`MaxSupportedSchemaVersion = 12`，`Directory.Build.props` 升至 `0.12.0.0`，仅使用新码制或新属性时按需升 v12，旧 v1～v11 零漂移，v13+ fail-closed；② **编码、渲染与打印回退**：`ZXingBarcodeEncoder` 补齐 7 种码制编码与非法输入拦截、`Gs1QrCode` 启用 FNC1 `GS1_FORMAT`、`Interleaved2Of5` 复用双宽条与 Mod 10 校验、`Plessey` 裁去 ZXing 内置空白并按 5x 网格归一化为 1X 模块矩阵；`BarcodeHriFormatter`/`BarcodeLayoutCalculator` 同步；ZPL/TSPL 原生通道无法完全等效时整对象 1bpp 光栅回退；③ **桌面 UI、MCP、AI 与迁移**：`ElementPropertyService` 扩至 19 项，`ElementPropertiesDialog` 增量增加 Aztec / Interleaved 2-of-5 / Codabar 专属参数面板与 GS1 QR 复用 QR 面板；`McpToolSchemas`、`TemplateEditingHelper`、`BtwXmlMigrationAnalyzer`、`NativeBarTenderBtwWriter`（`Gs1QrCode` 按原生 QR 输出并告警，其余 6 种跳过告警不产出损坏 `.btw`）与 `ReferenceImageBarcodeScanner`（按 14 位合法 Mod 10 区分 `Itf14` 与 `Interleaved2Of5`）全链路同步。
- **受影响文件与文档**：`Directory.Build.props`、`LabelElements.cs`、`TemplateModels.cs`、`LabelValidator.cs`、`TemplateEditingHelper.cs`、`BtwXmlMigrationAnalyzer.cs`、`NativeBarTenderBtwWriter.cs`、`ZXingBarcodeEncoder.cs`、`BarcodeHriFormatter.cs`、`BarcodeLayoutCalculator.cs`、`ElementPropertyService.cs`、`ElementPropertiesDialog.xaml(.cs)`、`McpToolSchemas.cs`、`ReferenceImageBarcodeScanner.cs`、`ReferenceImagePixelAligner.cs`；新增 `ExtendedBarcodeSymbologiesTests.cs`、`ExtendedBarcodeUiTests.cs` 并扩展 `AutoLabel.Sdk.Net472Tests/Program.cs`；同步 `prd.md`、`ADR-0004`、`architecture.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`sdk-guide.md`（草稿）、`exec-2026-12-22-t2-27.md` 及治理三件套。
- **关联需求与测试**：`REQ-DES-02/03/04`、`REQ-VAL-02/03`、`REQ-ACC-01`、`REQ-VER-01`、`REQ-SDK-01/03`、`REQ-MCP-01` / `TC-BC-21～26`。
- **验证与复核结果**：Core **147/147**、Rendering **127/127**（全部 7 种新码制 1bpp 渲染→解码闭环，含 GS1 QR `]Q3`+`\u001D` 与 Plessey 8-bit CRC 校验）、MCP **37/37**、AI **17/17**、Desktop 受影响 3 类 **16/16**、`Sdk.Net472Tests` **x64 & x86 双架构全通过**（含 `TC-BC-24 PASSED`）；**Codex 6.1 Terra (Medium)** 完成拆解与 R1–R6 独立复核（`R1-1`/`R2-1`/`R5B-1` 全部整改闭环），R6 终审 **通过**。证据：[exec-2026-12-22-t2-27.md](../testing/executions/exec-2026-12-22-t2-27.md)。
- **未完成项**：物理热敏打印机实打与实体扫码枪核对、Windows 10/11 四档 DPI 实窗走查（`TC-BC-25`）、旧版 v11 二进制打开 v12 实测及独立整体 `TC-E2E-01/02` 待补验。

## 2026-12-22 T2.26 数据源描述、左侧悬停提示与名称默认大写（方案确认，跳过 Stitch 授权例外，自动化全通过，待外部并行编译阻塞解除后终审）

- **修改内容与原因**：响应用户为数据源添加描述、左侧列表鼠标悬停展示描述及数据源名称默认转大写的需求，按用户确认的 L3 推荐方案完成全链路实现：① `TemplateField` 新增可选 `Description`（`JsonIgnore WhenWritingNull`，纯空白归一化为 `null`，非空多行完整保留），同步更新 `TemplateField.Clone()`、`FieldConfigurationService.CloneFields()`，保持 `.albl` `SchemaVersion` 不升版（旧版忽略未知属性，重存丢描述，不影响打印与校验），全局数据源持久化/导入导出及本地↔全局互转均保留描述；② `FieldManagementDialog`（`UI-04`）在名称下方公共区新增多行「描述」输入框（覆盖变量/日期时间/流水号及本地/全局双作用域）；`MainWindow.DataSourcesList`（`UI-02`）与 `UI-04` 左侧列表通过 `DataSourceDisplayItem` 与隐式 `ToolTip` 样式（`MaxWidth="320"`、`TextWrapping="Wrap"`）实现悬停自动换行展示描述，空描述不弹空提示，缺失全局引用保留原提示；③ `UI-04` `DisplayNameBox` 与 `UI-08` `SegFieldNameBox` 启用 `CharacterCasing="Upper"` 并在编辑提交与共享新建时做 `ToUpperInvariant()` 规范化且同步 `SdkFieldName`，未编辑存量旧名称保持原样不篡改；④ `AutoLabel.Sdk`（`TemplateFieldInfo.Description`）与 `AutoLabel.Mcp`（`McpToolSchemas` / `inspect_label`）同步透出可选描述。
- **受影响文件与文档**：修改 `TemplateModels.cs`、`SdkModels.cs`、`AutoLabelClient.cs`、`McpToolSchemas.cs`、`FieldConfigurationService.cs`、`FieldManagementDialog.xaml(.cs)`、`ElementPropertiesDialog.xaml(.cs)`、`MainWindow.xaml(.cs)`、`AutoLabel.Sdk.Net472Tests/Program.cs`；新增 `DataSourceDescriptionAndCompatTests.cs`、`DataSourceDescriptionSdkTests.cs`、`McpDataSourceDescriptionTests.cs`、`DataSourceDescriptionAndUppercaseUiTests.cs`；同步 `prd.md`、`architecture.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`sdk-guide.md`、`user-manual.md`（草稿）、`deployment-and-migration.md`、`exec-2026-12-22-t2-26.md` 及治理三件套。
- **关联需求与测试**：`REQ-DES-04/06`、`REQ-SDK-03` / `TC-DS-27～30`、`TC-GDS-11～12`。
- **验证与复核结果**：Core **147/147**、Rendering **110/110**、AI **17/17**、MCP **37/37**、Desktop **259/259**、`Sdk.Net472Tests` **x64 & x86 双架构全部通过**；Terra R1 意见 `R1-1`/`R1-2` 已整改关闭，R2 核对 16 文件指纹一致，R3 独立带编译跑通 Core/Rendering/MCP/Desktop 定向测试；R4 终审时因外部并行线程修改 `ZXingBarcodeEncoder.cs:509` 引起 `CS1503` 阻断 net472 重编译（非 T2.26 引入），暂标已阻塞。证据：[exec-2026-12-22-t2-26.md](../testing/executions/exec-2026-12-22-t2-26.md)。
- **未完成项**：待外部并行线程修复 `ZXingBarcodeEncoder.cs:509` 后补跑 net472 重编译与 Terra 终审独立复核；真实旧版二进制互操作、Windows 10/11 实窗悬停与大写体验及独立整体 `TC-E2E-01/02` 待补验。

## 2026-12-22 T2.25 顶栏工具与帮助菜单重构（方案 A，跳过 Stitch 授权例外，Terra R6 终审通过，待多 DPI 实窗补验）

- **修改内容与原因**：响应用户将「文件 ▾」中的 `BTW 转换` 与 `.albl` 文件关联功能移入独立「工具 ▾」菜单、同步加入 MCP/AI 设置入口并新增「帮助 ▾」菜单的需求，按用户确认的 L3 **方案 A**（并明确授权跳过 Stitch 出图）完成 `AutoLabel.Desktop` 顶栏重构：① 模板设计模式（`UI-02`）顶栏左侧顺序调整为 `品牌图标 → 文件 ▾ → 工具 ▾ → 帮助 ▾ → 新建 → 快捷保存 → 打印 (F9) → 预览 (F5) → | → 撤销/重做 → | → 页面与偏移 → 数据源管理`，移除重复外显的 `QuickBtwConvertBtn`；② 「文件 ▾」保留 `打开模板`、`新建`、`保存`、`另存为` 4 项并更新 ToolTip；③ 新增「工具 ▾」（5 项分 3 组：`BTW 转换`、`MCP 服务设置`、`AI 模型与连接设置`、`注册/修复 .albl 文件关联`、`取消 .albl 文件关联`，保留右侧 MCP 状态徽章与 AI 面板设置按钮）；④ 新增「帮助 ▾」（3 项分 2 组：新建工业冷灰风格只读弹窗 `ShortcutGuideDialog`「快捷键说明」、打开 `%LocalAppData%\AutoLabel\logs\` 诊断日志目录含异常脱敏提示、「关于 AutoLabel」复用 `AboutVersionDialog`，保留底栏右下角版本号入口）；⑤ 三个下拉菜单互斥展开、支持点击外部/`Esc`/窗口失焦/切换模式关闭、展开时隔离画布方向键微调，`UI-01` 日常打印模式隐藏并保持只读守卫。
- **受影响文件与文档**：新增 `src/AutoLabel.Desktop/Views/ShortcutGuideDialog.xaml(.cs)`；修改 `src/AutoLabel.Desktop/MainWindow.xaml`、`MainWindow.xaml.cs`、`MainWindow.AiAssistant.cs`、`tests/AutoLabel.Desktop.Tests/MergedTitleBarUiTests.cs`、`IndustrialCoolGrayThemeTests.cs`；同步 `prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`exec-2026-12-22-t2-25.md` 及治理三件套。
- **关联需求与测试**：`REQ-AUTH-01/02`、`REQ-FILE-03`、`REQ-MIG-01`、`REQ-MCP-05`、`REQ-AI-01`、`REQ-SHL-01`、`REQ-VER-01` / `TC-UI-23/24/35/36/37/38/55/59/60/61`。
- **验证与复核结果**：`MergedTitleBarUiTests` + `IndustrialCoolGrayThemeTests` 基于最新指纹 **14/14 通过**（含 1120px 拖拽区 `>= 80px`、互斥/关闭/方向键隔离与日志目录异常脱敏断言），全量 `AutoLabel.Desktop.Tests` **257/257 通过**（并行任务 T2.26 更新共享文件前基线）；**Codex 6.1 Terra (Medium)** 完成拆解与 R1–R6 独立复核并终审 **通过**。证据：[exec-2026-12-22-t2-25.md](../testing/executions/exec-2026-12-22-t2-25.md)。
- **未完成项**：Windows 10/11 四档 DPI 交互实窗 `TC-UI-61` 与独立整体 `TC-E2E-01/02` 待补验；`UI-02` Stitch 原图因用户授权本次跳过而未覆盖本次顶栏变更。

## 2026-12-22 T4.4-RC1 纯托管原生可编辑 `.btw` 导出（替代整图方案 A，Terra R4 终审通过，待低版本与冷机实机补验）

- **修改内容与原因**：响应用户拒绝原 T4.4 整张静态图片嵌入方案，经本机 `.btw` 底层 MFC `CArchive` 格式剖析与多对象混合 PoC 验证后，按用户确认的 L3 方案全面升级为**纯托管原生可编辑 `.btw` 导出器**：① 基于用户全新创建的纯净参考模板提取零个人用户名/本地路径/第三方样本残留的 10.1 原语包 `NativeBtwPrimitives10_1.bin`（4,642 字节）内置于 `AutoLabel.Core`，彻底消除对本机 BarTender 与外部种子 `BarTenderPictureSeed.btw` 的运行时依赖；② 新增 `NativeBarTenderBtwWriter.cs`（纯托管 RFC 1950 `ManagedZlibCodec` + Adler-32、`MfcCStringCodec` 支持 `<255`/`255..65533`/`>=65534` `FF FF FF` 及代理对、统一 `CArchive` PID 分配器含多 `PictureData` 类复用、页面设置、9 类原生对象映射、EAN-13 严格 12/13 位与校验码验证、字号/字体超限及不支持特性可定位 `Warnings`）；③ 统一输出 BarTender 10.1 兼容格式（`ArchiveVersion=88634`），`AlblToBtwExportService`、`MainWindow.xaml.cs` 与 `McpLabelToolDispatcher` / `McpToolSchemas` 保留 `targetVersion` 输入兼容并诚实区分 `requestedTargetVersion` 与 `actualFormatVersion`（`"10.1"`）、`isStaticRasterImageOnly = false`。
- **受影响文件与文档**：新增 `src/AutoLabel.Core/Migration/Resources/NativeBtwPrimitives10_1.bin`、`src/AutoLabel.Core/Migration/NativeBarTenderBtwWriter.cs`、`tests/AutoLabel.Core.Tests/NativeAlblToBtwExportTests.cs`；修改 `AutoLabel.Core.csproj`、`AlblToBtwExportService.cs`、`MainWindow.xaml.cs`、`McpLabelToolDispatcher.cs`、`McpToolSchemas.cs`、`McpAlblToBtwExportTests.cs`、`AutoLabel.Sdk.Net472Tests/Program.cs`；同步 `prd.md`、`ADR-0008-albl-to-btw-export.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`、`deployment-and-migration.md`、`exec-2026-12-22-t4-4-rc1.md` 及治理三件套。
- **验证与复核结果**：`Core.Tests` **144/144**（含本机 BarTender 2016 R3 实机打开 10 合 1 含双图原生 `.btw`、回读、原生编辑重保存、300 DPI 渲染及 0/60 对象实机打开）、`Mcp.Tests` **36/36**、`Desktop.Tests` **255/255**、`Rendering.Tests` **109/109**、`Sdk.Net472Tests` **x64 25/25 + TC-LYR-08 + TC-MIG-06** 全通过；**Codex 6.1 Terra（Medium）** 完成拆解与 R1–R4 独立复核并终审通过。证据：[exec-2026-12-22-t4-4-rc1.md](../testing/executions/exec-2026-12-22-t4-4-rc1.md)。
- **未完成项**：BarTender 10.1 独立低版本实机、无 BarTender 纯净冷机实机、net472 纯 32 位 x86、Win10/11 交互实窗与独立整体 `TC-E2E-01/02` 待补验。

## 2026-12-22 T1.3-RC1 跨进程模板锁文件迁移至后台锁目录（方案 A，Terra R3 终审通过，待实窗与跨会话实机补验）

- **修改内容与原因**：响应用户反馈 `Templates` 目录存在 `.albl.lock` 残留并确认采用**方案 A**（保留同时编辑冲突报错）：① 将 `CrossProcessTemplateLockProvider` 生产锁文件从模板同目录迁至固定后台目录 `%LocalAppData%\AutoLabel\locks\<PathSha256>.lock`（`LocalApplicationData` 不可用时 fail-closed 抛 `SerialStateWriteFailed`，不回退临时目录；自定义 `lockDirectory` 构造与 `GetLockFilePath` 限 `internal` 测试隔离）；② 补全锁路径全祖先链重解析点校验及 Windows `GetFinalPathNameByHandleW` 内核句柄最终路径核验防 TOCTOU 替换；③ `AcquireReadOnlyAsync` 改为 `FileMode.Open` 且在缺失模板/锁目录/锁文件及只读锁文件场景下均保持零磁盘副作用；④ 明确不支持新旧版本混跑并发写入与跨 Windows 登录账号并发写入，历史遗留 `.albl.lock` 可在关闭旧版程序后手动删除。
- **受影响文件与文档**：`src/AutoLabel.Core/Storage/CrossProcessTemplateLockProvider.cs`、`src/AutoLabel.Core/AutoLabel.Core.csproj`、`tests/AutoLabel.Core.Tests/CrossProcessLockAndValidationTests.cs`、`tests/AutoLabel.Rendering.Tests/SdkPreviewTests.cs`、`tests/AutoLabel.Mcp.Tests/McpHttpServerTests.cs`、`tests/AutoLabel.Sdk.Net472Tests/Program.cs`；同步 `architecture.md`、`ADR-0008-global-data-sources-and-versioning.md`、`test-cases.md`、`task-plan.md`、`exec-2026-12-22-t1-3-rc1.md` 及治理三件套。
- **验证与复核结果**：`Core.Tests` **138/138**、`Rendering.Tests` **109/109**、`Mcp.Tests` **35/35**（含 `TC_MCP_12` 真实子进程并发与过期设计态指纹冲突报错 + 模板目录零 `.lock` 断言）、`Desktop.Tests` **255/255**、`Sdk.Net472Tests` **x64 & x86 各 25/25 + `TC-LYR-08`** 全部通过；**Codex 6.1 Terra（Medium）** 完成 R1–R3 独立复核并终审通过。证据：[exec-2026-12-22-t1-3-rc1.md](../testing/executions/exec-2026-12-22-t1-3-rc1.md)。
- **未完成项**：真实桌面端实窗核对 `Templates` 零 `.lock`、跨会话/同用户提权实机并发及独立整体 `TC-E2E-01/02` 待补验。

## 2026-12-22 T2.24 标签层（Layers）与条件打印（方案 B · 左侧 3 段可折叠 · Schema v11 / `0.11.0.0`）合入 `main` 并完成与 T2.23 / T4.4 联合回归

- **修改内容与原因**：将独立 worktree 完成并通过 **Codex 6.1 Terra Medium** R1–R5 复核的标签层与条件打印（方案 B，原编号顺延重编为 **`T2.24`** 与主线 Shell 集成 `T2.23` 隔离）及 **`T4.4`**（`.albl` 导出 `.btw`）依次合入 `main`（提交 `90c28d5`、`aea7272`），同步补齐 `McpToolSchemas.cs` 中 `bartenderMigration` 对 `export_albl_to_bartender` 的声明，并归档 Stitch `UI-02`（`screens/e0d1338488904404920fa067d38f7429`）与 `UI-12`（`screens/e2bfb7e622684fb7aa6776857fc313f0`）原图与全套文档。
- **联合验证结果（`main`）**：`Core.Tests` **134/134**、`Rendering.Tests` **109/109**、`Desktop.Tests` **255/255**、`Mcp.Tests` **35/35**、`Ai.Tests` **17/17**、`Sdk.Net472Tests` **x64 & x86 各 25/25 + `TC-LYR-08 PASSED`**，全部 0 失败 0 跳过。证据：[exec-2026-12-22-t2-24.md](../testing/executions/exec-2026-12-22-t2-24.md)、[exec-2026-12-22-t4-4.md](../testing/executions/exec-2026-12-22-t4-4.md)。
- **未完成项**：Win10/11 四档 DPI 实窗（`TC-LYR-13`）、物理热敏机实打（`TC-LYR-14`）、旧版二进制互操作（`TC-LYR-15`）、BarTender 10.1/冷机与独立整体 `TC-E2E-01/02` 待实机补验。

## 2026-12-22 T2.23-SHL（计划编号 T2.23）`.albl` 文件关联、单实例多标签页、内嵌缩略图、原生 C++ COM 缩略图扩展与扁平图标（Terra R7 复核通过，待 Win10/11 Explorer 与多 DPI 实机补验）

- **修改内容与原因**：按用户确认完整版方案，打通 `.albl` 模板文件在 Windows 下的双击直开与资源管理器缩略图预览体验，同时维持 `.albl` Schema `v10` 不升版与 `AutoLabel.Sdk` 零改动：① **内嵌 `preview.png` 自动生成**：新增 `TemplateThumbnailGenerator`，在桌面覆盖保存、另存为及迁移草稿保存时复用 `SkiaLabelRenderer` 按 203 DPI 渲染并等比缩放到最大边 `≤ 512 px`（白底 + 1px `#CBD5E1` 边框）写入既有 `preview.png`，克隆运行态只读展开不推进流水号，打印更新运行态保留原缩略图；② **单实例多标签页唤起**：新增 `ShellCommandLineService` 与 `SingleInstanceActivationService`（用户级命名 `Mutex` + 仅限 `CurrentUser` SID 的 `NamedPipeServerStreamAcl`，支持 3 秒独立读超时、退避重试、超过 32 路径明确拒绝与 `WaitForPipeDrain`），在 `App.xaml.cs` / `MainWindow.xaml.cs` 实现双击冷/热启动、已有标签复用、异常回滚 `RollbackMutatedState()` 保护原标签页与撤销栈；③ **当前用户免管理员文件关联**：新增 `WindowsShellAssociationService`，写入 `HKCU\Software\Classes` 下 `.albl`、`AutoLabel.Template`、`ShellEx` 与 COM `CLSID` 并调用 `SHChangeNotify`，支持「文件」菜单与 `--register-shell`/`--unregister-shell`，注销时严格守卫第三方接管所有权；④ **原生 C++ x64 COM 缩略图扩展（`src/AutoLabel.ShellExt`）**：CMake 支持 MinGW-W64 UCRT x64 静态链接与 MSVC，仅从只读 `IStream` 解析 ZIP/Deflate 提取 `preview.png`（4 MB 防 Zip Bomb 硬上限 + CRC32 + PNG 魔数 + 系统 WIC `≤ 2048×2048` 缩放输出 32bpp `HBITMAP` + COM 边界异常拦截），`AutoLabel.ShellExt.dll`（658 KB）实测零非系统运行时依赖；⑤ **品牌图标扁平化**：保留 T2.10 斜角标签 + 四芒星 + 字母 `A` 造型，去除 3D 底座、高光与渐变，重制 `#0066CC` + `#FFFFFF` 全套 SVG/ICO/PNG/托盘资源（用户授权跳过 Stitch）。
- **受影响文件与文档**：`src/AutoLabel.Desktop/`（`App.xaml(.cs)`、`MainWindow.xaml(.cs)`、`AutoLabel.Desktop.csproj`、`Services/TemplateThumbnailGenerator.cs`、`ShellCommandLineService.cs`、`SingleInstanceActivationService.cs`、`WindowsShellAssociationService.cs`、`MigrationWizardService.cs`、`Assets/Brand/*`）、新增 `src/AutoLabel.ShellExt/`、`.gitignore`、`tests/AutoLabel.Desktop.Tests/ShellIntegrationAndThumbnailTests.cs`；同步 `prd.md`、`architecture.md`、`ui-coverage.md`、`autolabel-icon-preview.png`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`deployment-and-migration.md`（草稿）、`exec-2026-12-22-t2-23.md` 及治理三件套。
- **关联需求与测试**：`REQ-SHL-01`～`05`、`REQ-FILE-03` / `TC-SHL-01`～`08`。
- **验证与复核结果**：`Desktop.Tests` **249/249**（专项 **6/6**）、`Core.Tests` **116/116**、`Rendering.Tests` **106/106**、`Mcp.Tests` **31/31**、`Sdk.Net472Tests` **x64 & x86 各 25/25**、原生 `AutoLabel.ShellExt.Tests.exe` 全部通过且 `objdump -p` 确认零非系统 DLL 依赖；**Codex 6.1 Terra (Medium)** 拆解并完成 R1～R7 独立复核，R1～R6 全部整改关闭，R7 终审 **通过**。证据：[exec-2026-12-22-t2-23.md](../testing/executions/exec-2026-12-22-t2-23.md)。
- **未完成项**：Windows 10/11 真实资源管理器双击与缩略图缓存实测、多档 DPI 扁平图标实窗观感、MSVC 工具链构建及独立整体 `TC-E2E-01/02` 待实机补验。

## 2026-12-18 T2.22 文本属性 P0 对标 BarTender（字体增强、垂直对齐、Auto Fit、1bpp 边框与反白；Schema v10 / `0.10.0.0`；Carbon R2 复核通过，待实窗与实机补验）

- **修改内容与原因**：对标 BarTender 文本属性并严守 1bpp 热敏打印红线，完成 P0 四项核心能力全链路落地：① **字体增强**：`TextElement` 新增下划线（`IsUnderline`）、删除线（`IsStrikethrough`）、水平字宽缩放（`FontScaleXPercent`，25%~400%）、字符间距（`LetterSpacingMm`，-5~20 mm，支持负字距单调包络测量防左溢）、黑底白字反白（`InvertColors`）；② **文本格式与 Auto Fit**：新增 `TextVerticalAlignment`（`Top`/`Center`/`Bottom`，底对齐为末行下划线预留裁剪余量）与四模式 `TextAutoFitMode`（`None`/`ShrinkFontSize`/`ShrinkScaleX`/`ShrinkFontSizeThenScaleX`）及最小字号/字宽下限，触及下限仍溢出时经 `ITextOverflowEvaluator` + `LabelValidator` 统一返回 `TextOverflow` 拦截（同时保证 SDK/MCP 非严格预览与 `.btw` 迁移草稿放行并去重告警）；③ **1bpp 文本边框**：复用条码边框结构（`BorderEnabled`/`BorderWidthMm`/`BorderDashStyle`/`BorderCornerRadiusMm`/`BorderPaddingMm`），固定按「外框 → 内边距纯白隔离 → 反白黑底填充 → 1bpp 文本与装饰线」顺序绘制，`ZplCommandGenerator` 自动委托全保真 1bpp `^GFA`；④ **Schema v10 与 `0.10.0.0`**：按需升版 `v10`（旧模板 `v1`~`v9` 零漂移，`v11+`/损坏 fail-closed），`Directory.Build.props` 升至 `0.10.0.0`；⑤ **Stitch UI-08 与 MCP/AI**：归档 Stitch 原图 `UI-08-text-properties.png`，将 `ElementPropertiesDialog` 文本页拆分为「字体」「文本格式」「边框」「位置与旋转」「数据源（N）」五页并同步右侧快速检查器、快捷字号自动钳位下限、MCP Schema/Patch 与 AI 布局评估。
- **受影响文件与文档**：`Directory.Build.props`、`LabelElements.cs`、`TemplateModels.cs`、`LabelValidator.cs`、`LabelSchemaBuilder.cs`、`TemplateEditingHelper.cs`、`TextLayoutEngine.cs`、`SkiaLabelRenderer.cs`、`ZplCommandGenerator.cs`、`PrintPipeline.cs`、`AutoLabelClient.cs`、`McpToolSchemas.cs`、`McpLabelToolDispatcher.cs`、`AiLabelAssistantService.cs`、`ElementPropertyService.cs`、`ElementPropertiesDialog.xaml(.cs)`、`MainWindow.xaml(.cs)`、`AboutVersionDialog.xaml` 及 5 套新增/扩展测试；同步 `prd.md`、`architecture.md`、`ui-coverage.md`、`UI-08-text-properties.png`、`task-plan.md`、`test-cases.md`、`traceability.md`、三本交付手册草稿、`exec-2026-12-18-t2-22.md` 及治理三件套。
- **关联需求与测试**：`REQ-DES-02/03`、`REQ-VAL-02/03`、`REQ-FILE-01/04`、`REQ-VER-01`、`REQ-ACC-01`、`REQ-SDK-01/05`、`REQ-MCP-01/02`、`REQ-AI-02` / `TC-TXT-01`~`TC-TXT-10`。
- **验证与复核结果**：`Core.Tests` **116/116**、`Rendering.Tests` **106/106**、`Desktop.Tests` **242/242**、`Mcp.Tests` **31/31**、`Ai.Tests` **17/17**、`Sdk.Net472Tests` **x64 & x86 各 25/25** 全部通过；因 Codex 6.1 Terra 额度不足按预授权降级由 **Gemini 4 Carbon (Medium)** 执行拆解与 R1/R2 独立复核，R1 全部 5 项阻断与建议项整改关闭，R2 终审 **通过**。证据：[exec-2026-12-18-t2-22.md](../testing/executions/exec-2026-12-18-t2-22.md)。
- **未完成项**：Win10/11 四档 DPI 实窗 `TC-TXT-09`、物理热敏打印机实打 `TC-TXT-10`、旧版二进制打开 `v10` fail-closed 实测与独立整体 `TC-E2E-01/02` 待补验。

## 2026-12-18 T2.5-P2 P1–P3 完成（非对称横向三通道回归、共享页面几何 `PageLayoutGeometry` 与 `UI-05`/`UI-03` 不可打印区风险提示；P4 取消；Carbon R2 复核通过，待实窗与实机补验）

- **修改内容与原因**：按用户确认「p1-P3 继续 P4 取消」及两项 P3 规则完成三阶段演进：① **P1 (`TC-PAGE-07`)**：补齐 `203/300 DPI` 下横向 90°、四边异值不对称边距、`2×3`、行列间距、校准偏移、驱动物理偏移及末页空槽在 GDI/TSPL/ZPL 三通道的实像素解码回归测试；② **P2 (`TC-PAGE-10`)**：在 `AutoLabel.Core.Models` 新增 `netstandard2.0` 兼容、无 UI 依赖的共享几何与不可打印区评估层 `PageLayoutGeometry`，由 `SkiaLabelRenderer`、`ZplCommandGenerator`、`TsplCommandGenerator`、`WindowsDriverPrintBackend`、`AutoLabelClient` 与桌面预览统一复用，同时严格保留三通道各自设备适配语义；③ **P3 (`TC-UI-57`)**：同步 Stitch `UI-05`（`screens/510c1330a99346d4a141ec28d897de6a`）与 `UI-03`（`screens/b7aa153c687844cd88251d52e23dab33`）高清原图，升级 `SerialPreviewWindow`（整页底纸/模切槽位/当前槽位高亮/横向 90° 同步旋转/非阻塞风险提示与叠层，只读不推进流水号）与 `PageSetupDialog`（复用 `_cachedDriverMedia` 实时评估并在未旋转示意图按方向正确映射底边/左边风险带、不阻塞保存），并加固 `MainWindow`/`PageSetupDialog` 驱动查询异常安全降级与 `SKPathEffect` 确定性释放。
- **受影响文件与文档**：`PageLayoutGeometry.cs`、`SkiaLabelRenderer.cs`、`ZplCommandGenerator.cs`、`TsplCommandGenerator.cs`、`WindowsDriverPrintBackend.cs`、`AutoLabelClient.cs`、`SerialPreviewWindow.xaml(.cs)`、`PageSetupDialog.xaml(.cs)`、`MainWindow.xaml.cs`、`PageLayoutP2PipelineAndMigrationTests.cs`、`SerialPreviewWindowTests.cs`、`PageSetupLayoutAndRulerTests.cs`；同步 `prd.md`、`architecture.md`、`ui-coverage.md`、`UI-05-serial-preview.png`、`UI-03-page-setup.png`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`exec-2026-12-18-t2-5-p2.md` 及治理三件套。
- **关联需求与测试**：`REQ-DES-01`、`REQ-PRT-04`、`REQ-PRT-05`、`REQ-VAL-01`、`REQ-ACC-01` / `TC-PAGE-02`、`TC-PAGE-07`、`TC-PAGE-10`、`TC-UI-57`、`TC-UI-58`。
- **验证与复核结果**：`Core.Tests` **115/115**、`Rendering.Tests` **104/104**、`Desktop.Tests` 全量 **242/242**（R2 整改后目标 3 类 **22/22**）、`Sdk.Net472Tests` **x64/x86 各 24/24**、`AutoLabel.Desktop` Release **0 警告 0 错误**；Terra 拆解完成后因限额至 18:35 依规降级由 **Gemini 4 Carbon（Medium）** 独立复核，R1 发现 3 项问题（横向 90° 示意图风险叠层方向、驱动查询异常捕获、`SKPathEffect` 释放）全部整改关闭，R2 终审结论 **PASS（软件侧）**。证据：[exec-2026-12-18-t2-5-p2.md](../testing/executions/exec-2026-12-18-t2-5-p2.md)。
- **未完成项**：Win10/11 多档 DPI 交互实窗 `TC-UI-58`、物理热敏打印机精确尺测/扫码（`TC-PAGE-02`/`TC-PAGE-07`/`TC-HW-04`）及独立整体测试 `TC-E2E-01/02` 待补验。

## 2026-12-18 T2.21 方向键精准微调与焦点路由优化（自动化与 R2 复核通过，待实窗补验）

- **修改内容与原因**：优化模板设计器（`UI-02`）方向键元素移动交互——普通方向键（`↑`/`↓`/`←`/`→`）每次移动 `1.0 mm`，`Shift + 方向键` 每次精细移动 `0.1 mm`（支持单选/多选同步平移、属性面板与状态栏刷新及单步撤销/重做）；接入窗口 `PreviewKeyDown` 隧道拦截并移除冒泡 `KeyDown` 重复微调分支，解决焦点在画布、滚动区或常规工具栏按钮时方向键被 `ScrollViewer` 或焦点导航吞掉的问题；同时排除列表选择器（`ElementsTreeList`、`DataSourcesList`、`PropSegmentsList` 等）、文本输入框、内联文本编辑框、AI 输入框、`PasswordBox`、`ComboBox`（含展开态与鼠标捕获态）、`Slider`、打开的 `Popup`/右键菜单、拖拽/绘制/测距交互态、无选中元素、其他修饰键与 `UI-01` 日常打印只读模式。
- **受影响文件与文档**：`src/AutoLabel.Desktop/MainWindow.xaml`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`；同步 `docs/design/prd.md`、`docs/design/ui-coverage.md`、`docs/governance/task-plan.md`、`docs/testing/test-cases.md`、`docs/testing/traceability.md`、`docs/delivery/user-manual.md`（草稿）、`docs/testing/executions/exec-2026-12-18-t2-21.md` 及治理三件套。
- **关联需求与测试**：`REQ-DES-03`、`REQ-AUTH-01`、`REQ-AUTH-02` / `TC-UI-54`、`TC-UI-55`、`TC-UI-56`。
- **验证与复核结果**：`TC-UI-54`、`TC-UI-55` 定向 2/2 通过，`AutoLabel.Desktop.Tests` Release 全量回归 **239/239 通过**（0 失败，0 跳过）；Terra 拆解完成后 R1 复核因 Terra 额度不足按约定降级由 Gemini 4 Carbon (Medium) 执行，R1 提出 4 项意见全部整改关闭，R2 独立复验 **通过**。证据：[exec-2026-12-18-t2-21.md](../testing/executions/exec-2026-12-18-t2-21.md)。
- **未完成项**：Windows 10/11 多档 DPI 交互实窗 `TC-UI-56` 与独立整体测试 `TC-E2E-01/02` 待补验。

## 2026-12-18 T2.5-P2 补填边距后位置正常，启动 P1–P3

用户确认 P0 位置恢复，精确尺测和扫码仍待验证。继续布局回归、跨通道几何和预览，取消 P4。[执行记录](../testing/executions/exec-2026-12-18-t2-5-p2.md)

## 2026-12-18 T2.5-P2 实测位置未通过

TC-PAGE-02 新抓包仍为 Y=47，核对打印输入前保持代码不变。[记录](../testing/executions/exec-2026-12-18-t2-5-p2.md)

## 2026-12-18 T2.5-P2 P0 软件复验通过，待 ZT410 实测

304 dpi 的 1.5 mm 上边距下移 18 点，测试光栅高度和 X 不变。Release 已编译，实机留白与扫码尚待验证。[复验证据](../testing/executions/exec-2026-12-18-t2-5-p2.md)

## 2026-12-18 T2.5-P2 纵向单排 ZPL 上边距修复（待复验）

驱动 Y 为零时也使用显式上边距。常规输出扩展正向偏移所需高度，全保真输出继续保留设备标定长度。横向坐标、多排、旋转及其他打印通道行为不变。[验证记录](../testing/executions/exec-2026-12-18-t2-5-p2.md)

## 2026-12-18 T2.5-P2 启动纵向单排 ZPL 上边距 P0

相同约 4 mm 的设计留白下，AutoLabel 与 BT 实测相差约 1.5 mm。按[已确认范围](task-plan.md#t2-5-p2)复现，保留横向坐标和其他通道。

## 2026-12-18：完成 T2.5-P2 R8 增量修复（移除 `104 mm` 默认纸宽对称底纸推算误右偏）及 Terra R8 软件侧通过（待实机复验）

- **修改内容与原因**：实机抓包 `ES3DB_80x50_5.prn`（`^PW1065`、`^FO136,35`）发现 Zebra ZT410 驱动默认纸张宽为 `104 mm`（4.09 英寸整头满宽），左对齐工业机不可将驱动满宽按对称底纸推算；移除 `ZplCommandGenerator.ComputeHardwareOriginShiftDots` 中 `(DriverPaperWidthMm - gridWidthMm)/2` 推算分支，始终只按显式底纸左边距（Portrait `MarginLeftMm` / Landscape `MarginBottomMm`）减 `DriverPhysicalOffsetXDots` 计算，并在 `PageMarginsAndPaperAlignmentTests.cs` 补充 `DriverPaperWidthMm = 104.0 mm` 回归测试（验证 `shiftX == -36` 且 `^PW == gridPw`）。
- **受影响文件与验证**：`ZplCommandGenerator.cs`、`PageMarginsAndPaperAlignmentTests.cs`、`exec-2026-12-18-t2-5-p2.md` 及状态三件套；`AutoLabel.Desktop` Release **0 警告 0 错误**；经 **Codex 6.1 Terra（Medium）R8 独立复核结论：PASS（软件侧）**（独立实跑 Rendering **90/90**、net472 SDK **x64/x86 各 24/24**）；待 Zebra ZT410 实机出标复验后结项。

## 2026-12-18：完成 T2.5-P2 ZPL RAW 通道 Windows 驱动硬件物理偏移（`PHYSICALOFFSETX/Y`）自动补偿及 Terra R7 软件侧终审通过（待实机复验）

- **修改内容与原因**：结合 Zebra ZT410 (300 dpi) 机台自检页（`LEFT POSITION=+0000`、`LABEL TOP=+000`、`12/MM FULL`）与打印站 `GetDeviceCaps` 实测（`DPI=304x304`、`PHYSICALOFFSET=36, 0`），数学还原 BarTender `H00001_1.btw_1.prn`（`^FO8` / `^FO643`）的物理坐标公式 `X_ZPL = X_template + MarginLeft(12) - PHYSICALOFFSETX(36)`，按用户确认落地硬件物理偏移自动补偿（L2 标准）：① `LabelValidator.cs` / `WindowsDriverPrintBackend.cs` / `ZebraZplPrintBackend.cs` 读取硬件 DC `PHYSICALOFFSETX/Y` 并对 `Generic / Text Only`、不可用及非实测驱动清零；② `IPrintBackend.cs` / `PrintPipeline.cs` 透传驱动物理偏移与驱动纸张宽度；③ `SkiaLabelRenderer.cs` / `ZplCommandGenerator.cs` 新增打印头级后置像素偏移 `PostRotateOffsetXPx/YPx` 与 `ComputeHardwareOriginShiftDots`（支持显式四边距与零边距 82mm 驱动纸张对称底纸自动推算，正向补偿扩展画布与 `^PW`/`^LL` 防右/底裁切，负向越界按物理死区一致裁切且混合原生条码自动回退 1bpp 光栅）；④ `PageMarginsAndPaperAlignmentTests.cs` 补齐 ZT410 `^FO8`/`^FO643` 1:1 复现、零边距对称推算、文本驱动清零、跨界回退及 Portrait/Landscape/多行正向防裁切测试。
- **受影响文件与关联需求/测试**：`LabelValidator.cs`、`WindowsDriverPrintBackend.cs`、`ZebraZplPrintBackend.cs`、`IPrintBackend.cs`、`PrintPipeline.cs`、`SkiaLabelRenderer.cs`、`ZplCommandGenerator.cs`、`PageMarginsAndPaperAlignmentTests.cs`、`exec-2026-12-18-t2-5-p2.md` 及状态三件套；关联 `REQ-DES-01`、`REQ-PRT-04`、`REQ-VAL-01`、`TC-PAGE-01/02/07`、`TC-HW-04`。
- **验证与复核结果**：经 **Gemini 4 Neon（Medium）** 实现与 **Codex 6.1 Terra（Medium）** R1～R7 独立复核（闭环正向 X/Y 补偿画布与 `^LL` 扩展），**R7 终审结论：PASS（软件侧）**，8 文件 SHA-256 全部一致；独立串行实跑 `AutoLabel.Rendering.Tests` **90/90**、`AutoLabel.Core.Tests` **113/113**、`AutoLabel.Sdk.Net472Tests` **x64 24/24、x86 24/24**、`AutoLabel.Desktop` Release **0 警告 0 错误**；待 Zebra ZT410 实机出标复验后结项。

## 2026-12-18：优化 T2.20 页面设置防卡顿（驱动纸张缓存 + 冻结画刷）与画布空白处双击打开页面设置（Terra 复核通过）

- **修改内容与原因**：响应用户实窗体验反馈（L2 标准）：① 在 `PageSetupDialog.xaml.cs` 引入驱动纸张信息缓存（`_cachedDriverMedia`），仅在打开弹窗、点击「重新核对」与关闭「打开驱动首选项」时查询 Windows 打印驱动，连续输入数值、切换焦点与开关均 0 次驱动阻塞，同时将高频 `SolidColorBrush` 替换为静态冻结画刷；② 在 `MainWindow.xaml` 与 `MainWindow.xaml.cs` 实现模板设计模式下双击标签纸内部空白处或画布外侧灰底空白区（排除滚动条，且非放置态/测距态/非 Ctrl）直接打开「页面设置与打印偏移校准（`UI-03`）」，双击元素保持打开属性窗，日常打印模式保持只读守卫。
- **受影响文件与验证**：`PageSetupDialog.xaml.cs`、`MainWindow.xaml`、`MainWindow.xaml.cs`、`PageSetupLayoutAndRulerTests.cs`、`user-manual.md`（草稿）、`exec-2026-12-18-t2-20-p2.md`；定向回归 **44/44 通过**，Codex 6.1 Terra (Medium) 独立复核（带编译 16/16）结论 **通过**；Win10/11 真实交互桌面流畅度与实机打印待补验。

## 2026-12-18：完成 T2.5-P2 方案 A 增量修正（ZPL/TSPL 热敏直发底纸边距语义对齐 BarTender PRN）及 Terra R2 独立复核通过（待实机复验）

- **修改内容与原因**：对照 Zebra ZT410 实机抓包 `ES3DB_80x50_2.prn` 与 BarTender 真实抓包 `H00001_1.btw_1.prn`（`82×53` 纸张 + `L1/R1/T1.5/B1.5` 边距下仍输出 `^FO8,176` 即 `0.67 mm < 1.0 mm`），按用户确认的**方案 A**（L2 标准）修正热敏 RAW 直发边距语义：① `SkiaLabelRenderer.cs` 新增 `RenderOptions.ApplyPageMargins`（默认 `true`，保持 GDI 驱动与既有调用零回归）及 `ComputeRowPixelSize(page, dpi, includePageMargins)` 重载；② `ZplCommandGenerator.cs` 与 `TsplCommandGenerator.cs` 在热敏直发通道置 `ApplyPageMargins = false`，底纸边距仅用于驱动纸张尺寸核对与预览示意，不再叠加到 `^FO`/`BITMAP` 坐标或推高 `^PW`/`SIZE`，整体偏移完全由 `CalibrationOffset` 控制；③ 闭环 Terra R1 负偏移发现：`ZplCommandGenerator.GenerateJob` 检测到负 `CalibrationOffset` 时自动转交 `GenerateFullFidelityJob`，`GenerateFullFidelityJob` 新增 `HasNonNegativeOriginAcrossAllSlots` 在混合原生条码原点 `< 0` 时自动回退统一 1bpp 光栅通道防止截零错位。
- **受影响文件与关联需求/测试**：`SkiaLabelRenderer.cs`、`ZplCommandGenerator.cs`、`TsplCommandGenerator.cs`、`PageMarginsAndPaperAlignmentTests.cs`、`PageLayoutP2PipelineAndMigrationTests.cs`、`exec-2026-12-18-t2-5-p2.md` 及状态三件套；关联 `REQ-DES-01`、`REQ-PRT-04`、`REQ-VAL-01`、`TC-PAGE-01/02/07`。
- **验证与复核结果**：`AutoLabel.Rendering.Tests` **85/85**、`AutoLabel.Core.Tests` **113/113**、`AutoLabel.Sdk.Net472Tests`（`net472` x64 & x86）各 **24/24** 全通过；经 **Codex 6.1 Terra（Medium）** R1～R2 独立复核闭环负偏移边界，**R2 终审结论：通过（PASS）**；因桌面进程运行锁定 Release 目录，待关闭桌面重编 Release 并在 Zebra ZT410 (300 dpi) 实机复验，维持「待验证（未结项）」。

## 2026-12-18：完成 T2.20-P2 页面布局二期（多行、方向、形状、打印顺序、`.btw` 迁移与 Schema v9 / `0.9.0.0`）及 Terra R2 独立复核通过（待实窗与实机补验）

- **修改内容与原因**：延续用户确认的 `T2.20` **方案 B** 与「保持现有左设置单页卡片 + 右实时预览」双栏结构，完成二期全链路能力落地（L3 复杂任务）：① **模型、Schema v9 与版本联动**：遵循 `REQ-VER-01` 将 `Directory.Build.props` 升级至 **`0.9.0.0`**，`PageSetup` 新增 `Rows`（默认 `1`）、`Orientation`（`Portrait`/`Landscape`）、`LabelShape`（`Rectangle`/`RoundedRectangle`/`Ellipse`）、`CornerRadiusMm`、`PrintOrder`（8 种起始角×水平/垂直）及 `SlotsPerPageLong`（防溢出上限 `10000`）、`EffectivePaperWidthMm/HeightMm`、`ComputeSlotGridPosition`；任一二期特性非默认时按需升至 **Schema `v9`**（未启用保持 v1～v8），`AlblTemplateRepository` 加载期强制检验版本一致性、枚举/半径合法性与 `v10+` fail-closed；同步扩展 `LabelMediaPreset` 二期可选字段（向下兼容旧 `config.json`）；② **渲染、三通道打印与校验**：`PrintPipeline` 按 `SlotsPerPage` 打包物理页、`SkiaLabelRenderer` 统一执行多行网格映射与 `Landscape` 整页顺时针 `90°` 单次旋转；TSPL 使用有效输出宽高并分离单行走纸间隙与多行页内 `RowGapMm`；ZPL 适配多行坐标且在 `Landscape` 时安全走统一旋转光栅；GDI 与 SDK 统一使用有效输出纸张尺寸；`LabelValidator` 对圆角矩形/椭圆实施保守越界校验（越界返回 `TextOverflow`），辅助轮廓不进入 1bpp 打印输出；③ **`.btw` 只读迁移**：`BtwXmlMigrationAnalyzer` 提取多行/多列/四边距/行列间距/方向/形状，任意缺失项保留安全默认并显式登记 `PageLayoutDefaulted` 提示，原始样本只读不变；④ **Stitch UI-03 与桌面交互**：归档二期 Stitch 原图 `screens/766bc32c059047ca9da1fd42fc008c6d`（[UI-03-page-setup.png](../design/ui/UI-03-page-setup.png)），`PageSetupDialog` 保持单页 5 卡片并集成行数、方向、形状/半径、8 种打印顺序及右侧多行网格/填充序号/形状/大网格截断/动态标尺预览，`MainWindow` 画布新增 `DesignerPageShapeGuideOverlay` 辅助裁切轮廓。
- **受影响文件与关联需求/测试**：`Directory.Build.props`、`TemplateModels.cs`、`AlblTemplateRepository.cs`、`LabelValidator.cs`、`LocalAppConfigService.cs`、`BtwXmlMigrationAnalyzer.cs`、`SkiaLabelRenderer.cs`、`PrintPipeline.cs`、`TsplCommandGenerator.cs`、`ZplCommandGenerator.cs`、`WindowsDriverPrintBackend.cs`、`AutoLabelClient.cs`、`PageSetupService.cs`、`PageSetupDialog.xaml(.cs)`、`MainWindow.xaml(.cs)`、`PageLayoutP2PipelineAndMigrationTests.cs`、`PageSetupLayoutAndRulerTests.cs`、`GlobalDataSourceAndVersioningTests.cs`、`DiagonalLineSchemaAndVersioningTests.cs`、`McpDiagonalLineContractTests.cs`、`UI-03-page-setup.png`、`prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`exec-2026-12-18-t2-20-p2.md` 及状态三件套；关联 `REQ-DES-01`、`REQ-FILE-01`、`REQ-VER-01`、`REQ-PRT-04`、`REQ-VAL-01/02`、`REQ-ACC-01`、`REQ-MIG-01`、`UI-02`/`UI-03`/`UI-07` 与 `TC-PAGE-03`～`09`、`TC-UI-50`～`53`。
- **验证与复核结果**：`Core.Tests` **113/113**、`Rendering.Tests` **84/84**（含 `TC-PAGE-03`～`09`）、页面设置定向 `Desktop.Tests` **38/38**（含 `TC-UI-50`～`52`）、`Sdk.Net472Tests` x64 **24/24**（216 图 SHA-256 零漂移）与 `McpDiagonalLineContractTests` 全通过；经 **Codex 6.1 Terra（Medium）** 拆解与 R1～R2 独立复核闭环迁移缺项判断与 `SlotsPerPage` 防溢出上限，**R2 终审结论：通过**；Win10/11 实窗 `TC-UI-53`、物理打印机实打、旧版二进制打开 v9、net472 x86 及 `TC-E2E-01/02` 待补验，保持「待验证（未结项）」。

## 2026-12-18：完成 T2.19 后续微调（去掉版本号 `v` 前缀且大版本自 `0` 起算）及 Terra R4 独立复核通过

- **修改内容与原因**：按用户指令「版本号里面去掉V吧 大版本从0 开始」，调整软件版本号统一真相源与展示格式：① `Directory.Build.props` 将 `<VersionPrefix>` 调整为 `0.8.0.0`（保留第 2 码与 `.albl` `MaxSupportedSchemaVersion=8` 联动）；② `AppVersionInfo.cs` 改为 `ShortTag => DisplayVersion`、剪贴板组件列表去掉 `v` 前缀（保留 `.albl Schema v8` 格式标识）、默认兜底更新为 `0.8.0.0`；③ `MainWindow.xaml` 与 `AboutVersionDialog.xaml` 去掉 `v` 前缀并同步默认文案为 `0.8.0.0`；④ 同步更新 `REQ-VER-01`、版本守卫单测、`TC-GDS-09`/`TC-UI-39`/`TC-PAGE-01`、`user-manual.md` 草稿及 `exec-2026-12-18-t2-19.md`。
- **受影响文件与验证结果**：`Directory.Build.props`、`AppVersionInfo.cs`、`MainWindow.xaml`、`AboutVersionDialog.xaml`、`GlobalDataSourceAndVersioningTests.cs`、`DiagonalLineSchemaAndVersioningTests.cs`、`CanvasSnapAndEditingTests.cs`、`prd.md`、`task-plan.md`、`test-cases.md`、`user-manual.md`、`exec-2026-12-18-t2-19.md` 及状态三件套；`AutoLabel.Core.Tests` **113/113 通过**、`AutoLabel.Desktop.Tests` **225/225 通过**（0 失败，0 跳过）；经 Codex 6.1 Terra (Medium) R3～R4 独立复核闭环两项文档口径意见，R4 终审 **通过**；Win10/11 实窗与 `TC-E2E-01/02` 仍待补验。

## 2026-12-18：完成 T2.20-P1 页面布局与间距动态标尺对齐 BarTender（一期，方案 B）及 Terra R5 独立复核通过（待实窗补验）

- **修改内容与原因**：响应用户需求「纸张间距设定参考 BarTender 增加标尺提示并分析 BT 页面布局整体方案」，用户确认**方案 B（分两期对齐，一期零 `.albl` schema 升版）**并指定**保持现有「左设置单页卡片 + 右实时预览」双栏结构**（L3 复杂任务）：① 通过 Stitch 项目 `projects/958565078278369753` 与统一设计系统 `assets/d1383cc39e114a84b304d636321230ab` 生成并归档最新 `UI-03` 原图 `screens/b0c50cd502ce4cd0b8ec66d62011bb21`（[UI-03-page-setup.png](../design/ui/UI-03-page-setup.png)）；② 在 `PageSetupService` 新增纸张/模板正反双向计算（`ComputePaperSizeFromTemplate`、`TryComputeTemplateSizeFromPaper`，先舍入 6 位再检验有限性与 `> 0`）、对称边距判定及 `BuildRulerDescriptor`；③ 在 `PageSetupDialog.xaml(.cs)` 保持单页 5 张卡片，升级右侧连续卷纸渐隐示意与 12 项焦点联动动态标尺（聚焦四边距、列/行间距、模板/纸张宽高或偏移 X/Y 时绘制延伸虚线、对向箭头与毫米徽标，`0 mm` 仍可辨认，底部双行汇总纸张/模板尺寸），新增「手动设置模板大小」双向联动开关、「上下/左右对称」边距联动开关（载入非对称模板自动关闭且不改值）、单列列间距禁用保留原值，并校准驱动纸张不符/不可读取为黄色非阻塞警示（`REQ-VAL-01`）；④ 在 `LocalAppConfigService` 新增 `LabelMediaPreset` 及本机自定义耗材预设持久化（`config.json` 可选 `customMediaPresets`，内置项不可删，不写入 `.albl` 也不触发 schema 升版）。
- **受影响文件与关联需求/测试**：`LocalAppConfigService.cs`、`PageSetupService.cs`、`PageSetupDialog.xaml(.cs)`、`MainWindow.xaml.cs`、`PageSetupLayoutAndRulerTests.cs`、`UI-03-page-setup.png`、`prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`deployment-and-migration.md`（草稿）、`exec-2026-12-18-t2-20-p1.md` 及状态三件套；关联 `REQ-DES-01`、`REQ-VAL-01`、`UI-03` 与 `TC-UI-18`、`TC-UI-41`～`TC-UI-49`。
- **验证与复核结果**：`AutoLabel.Desktop.Tests` 全量 **225/225**（其中页面设置定向 **35/35**）、`AutoLabel.Core.Tests` **113/113**、`AutoLabel.Rendering.Tests` **77/77** 全部通过（失败 0、跳过 0）；经 **Codex 6.1 Terra（Medium）** 拆解与 R1～R5 独立复核（逐条闭环反算舍入边界、驱动警示颜色及任务计划/追溯口径一致），**R5 终审结论：通过**；Win10/11 实窗 `TC-UI-48/49`、`TC-E2E-01/02`、物理实打及二期 `T2.20-P2`（多行/方向/形状/打印顺序/`.btw` 迁移）留待后续补验与推进，保持「待验证（未结项）」。

## 2026-12-18：完成 T2.5-P2 纸张与底纸四边距（Schema v8 / `1.8.0.0`）全链路实现及 Terra R7 软件侧终审通过（待 Zebra 实机复验）

- **修改内容与原因**：响应用户对照 BarTender `82×53 mm` 纸张 / `80×50 mm` 模板（上下 `1.5 mm`、左右 `1.0 mm` 底纸边距）后明确确认产品级落地（L3 复杂任务）：① **模型、存储与版本联动**：`PageSetup` 新增非负有限 `MarginLeftMm`/`MarginRightMm`/`MarginTopMm`/`MarginBottomMm`（默认 `0`）及计算属性 `TotalPaperWidthMm`/`TotalPaperHeightMm`/`HasNonZeroMargins`/`Clone()`；非零边距按需升至 **Schema v8** 并同步 `Directory.Build.props` 至 **`1.8.0.0`**（`REQ-VER-01`），零边距模板维持 v1～v7 兼容，损坏与高版本 fail-closed；② **渲染、三通道打印与 SDK**：`SkiaLabelRenderer.RenderLabel` 保持单张模板尺寸，新增 `SkiaLabelRenderer.ComputeRowPixelSize(PageSetup, int)` 统一计算含四边距与多列末列取整兜底像素尺寸，保证 `RenderRow` 位图与 `ZplCommandGenerator`（`GenerateJob`/`GenerateFullFidelityJob`）`^PW` 严格一致；同步对齐 TSPL `SIZE`、GDI `ResolvePaperSize` 及 SDK `AutoLabelClient` 总纸张尺寸；③ **UI-03 与驱动核对**：通过 Stitch 归档 `UI-03` 原图，在 `PageSetupDialog` 新增四边距输入与三层示意图，`PageSetupService.EvaluateDriverPaperMatch` 与主窗体规格文本统一按总纸张尺寸核对与展示。
- **受影响文件与关联需求/测试**：`Directory.Build.props`、`TemplateModels.cs`、`AlblTemplateRepository.cs`、`LabelValidator.cs`、`SkiaLabelRenderer.cs`、`WindowsDriverPrintBackend.cs`、`ZplCommandGenerator.cs`、`TsplCommandGenerator.cs`、`AutoLabelClient.cs`、`PageSetupService.cs`、`PageSetupDialog.xaml(.cs)`、`MainWindow.xaml.cs`、`PageMarginsAndPaperAlignmentTests.cs`、`PageMarginsUiTests.cs`、`GlobalDataSourceAndVersioningTests.cs`、`DiagonalLineSchemaAndVersioningTests.cs`、`tests/AutoLabel.Sdk.Net472Tests/Program.cs`、`UI-03-page-setup.png`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`exec-2026-12-18-t2-5-p2.md` 及状态三件套；关联 `REQ-DES-01`、`REQ-FILE-01`、`REQ-VER-01`、`REQ-VAL-01/02`、`REQ-ACC-01`、`UI-03` 与 `TC-PAGE-01/02`。
- **验证与复核结果**：`Core.Tests` **113/113**、`Rendering.Tests` **77/77**、`Desktop.Tests` **216/216**（含 `PageMarginsUiTests` 2/2）、`Sdk.Net472Tests` x64 & x86 各 **24/24**（216 图 SHA-256 零漂移）；经 **Codex 6.1 Terra（Medium）** R1～R7 独立复核闭环全部意见，**R7 终审结论：通过（软件侧）**；Zebra ZT410 (300 dpi) 实机对照 BarTender 样张尺测待用户复验，保持「待验证（未结项）」。

## 2026-12-18：完成 T2.19 底部状态栏右下角版本号显示与 `AboutVersionDialog` 弹窗恢复（方案 B）及 Terra R2 独立复核通过（待实窗补验）

- **修改内容与原因**：响应用户需求「右下角增加版本号显示」并确认**方案 B（恢复原 `AboutVersionDialog` 弹窗，放到右下角，L3 复杂）**：① 通过 Stitch 项目 `projects/958565078278369753` 与统一设计系统 `assets/d1383cc39e114a84b304d636321230ab` 生成并归档 `UI-11` 关于弹窗原图 `screens/870d6fcb2b554989922eec57d96d7359`（`files/b59871b62c4f4d3f9efca6cbca03a335`，[UI-11-about-version.png](../design/ui/UI-11-about-version.png)）；② 在 `MainWindow.xaml` 将底部状态栏调整为三列自适应 `Grid`，最右侧 `Auto` 列放置细竖分隔线与可点击 `VersionStatusBtn`（直接绑定单一真相源 `AppVersionInfo.GetSnapshot().ShortTag`，当前 `v1.7.0.0`，在模板设计模式 `UI-02` 与日常打印模式 `UI-01` 均可见且不挤压截断，窗口标题与顶部左侧仍不恢复版本号或版本按钮）；③ 以历史 `4ee1989^` 为基线恢复 `Views/AboutVersionDialog.xaml(.cs)` 并适配 `T2.17` 工业冷灰分层配色（外壳 `#EFF2F6`、底栏 `#E9EDF3`、结构边线 `#C9D2DD`、三张 `#FFFFFF` 卡片），展示主版本、文件版本、`.albl Schema` 版本、运行框架、操作系统与核心模块版本列表，提供「复制版本信息」剪贴板反馈及「关闭」按钮。
- **受影响文件与关联需求/测试**：`MainWindow.xaml`、`MainWindow.xaml.cs`、`Views/AboutVersionDialog.xaml(.cs)`、`CanvasSnapAndEditingTests.cs`、`IndustrialCoolGrayThemeTests.cs`、`UI-11-about-version.png`、`prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`exec-2026-12-18-t2-19.md` 及状态三件套；关联 `REQ-VER-01`、`REQ-AUTH-01/02`、`UI-01`/`UI-02`/`UI-11` 与 `TC-UI-01b`、`TC-UI-37/38`、`TC-UI-39`、`TC-UI-40`、`TC-GDS-09`。
- **验证与复核结果**：`AutoLabel.Desktop.Tests` 全量 **225/225 通过（失败 0、跳过 0）**，`AutoLabel.Core.Tests` 全量 **113/113 通过（失败 0、跳过 0）**，`scripts/check-docs.ps1` 对 `T2.19` 自身 **0 问题**；经 **Codex 6.1 Terra（Medium）** R1～R2 独立复核闭环 `R1-01`（双模式点击入口实际构造弹窗与预期 Owner/字段断言）与 `R1-02`（`TC-GDS-09` 追溯同步），R2 终审结论 **通过**；Windows 10/11 1120px 窄窗、四档 DPI 实窗、系统剪贴板与独立整体 `TC-E2E-01/02` 待补验，保持「待验证（未结项）」。

## 2026-12-18：完成 T2.18 主窗口拖放 `.albl` 模板自动打开及 Terra R3 独立复核通过（待实窗补验）

- **修改内容与原因**：响应用户需求「支持 albl 文件往程序里面拖放自动打开功能」（L2 标准）：① 新增 `TemplateFileDropService` 对 `DataFormats.FileDrop` 载荷做大小写不敏感 `.albl` 过滤、目录排除、规范化前后双阶段非法路径字符/段拦截（防 `bad|segment\..\valid.albl` 折叠绕过）与保序去重；② 在 `MainWindow.xaml(.cs)` 启用窗口级 `AllowDrop="True"` 与 `PreviewDragOver`/`PreviewDrop` + `DragOver`/`Drop` 路由，支持设计模式与日常打印模式（维持只读守卫）拖入单/多个 `.albl` 按序串行自动打开，忽略混合非模板文件且全无有效模板时返回 `DragDropEffects.None` 不弹窗；重复拖入已打开模板直接切换至既有标签页以完整保留未保存修改与撤销栈，新模板沿用既有 `OpenTemplateFileAsync`（替换唯一未修改初始示例或追加新标签页，保留 fail-closed、脱敏错误码与缺失字体告警，单文件失败不阻止后续有效模板打开且不修改原文件）；③ 在 `MainWindow.AiAssistant.cs` 协调右侧 AI 助手面板及输入框拖放边界，含 `.albl` 时由主窗口单次接管打开模板（不误增 AI 附件），纯图片/参考文件完整保留原 AI 附件行为。
- **受影响文件与关联需求/测试**：`TemplateFileDropService.cs`、`MainWindow.xaml`、`MainWindow.xaml.cs`、`MainWindow.AiAssistant.cs`、`TemplateFileDropTests.cs`、`prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`exec-2026-12-18-t2-18.md` 及状态三件套；关联 `REQ-FILE-01`、`REQ-AUTH-01/02`、`UI-01`/`UI-02`/`UI-10` 与 `TC-FILE-15`～`TC-FILE-19`。
- **验证与复核结果**：专项 `TemplateFileDropTests` **7/7 通过**，`AutoLabel.Desktop.Tests` **214/214 通过**，`AutoLabel.Core.Tests` **113/113 通过**；经 **Codex 6.1 Terra（Medium）** R1～R3 独立复核闭环全部意见（真实 WPF 路由验证、非法路径及 `..` 折叠前段校验、追溯状态一致），R3 终审结论 **通过**；Windows 10/11 资源管理器实窗拖放与独立整体 `TC-E2E-01/02` 待补验，保持「待验证（未结项）」。

## 2026-12-18：修复 T4.2 Zebra ZPL 直发通道覆写打印机左移（^LS0）与间隙纸传感器长度（^LL）导致的整体偏上偏右问题

- **修改内容与原因**：响应 Zebra 300 DPI 实机反馈「整体偏上偏右，模板太多应默认沿用打印机设定（除非模板有特殊设定）」：① 在 `ZplCommandGenerator.GenerateFullFidelityJob` 中移除硬编码 `^LS0`，保留打印机自身校准的 Left Position（`^LS`）与 Label Top（`^LT`）；② 仅在连续纸（`RowGapMm <= 0`）时下发 `^LL{ll}`，间隙纸（`RowGapMm > 0`）不发 `^LL` 以避免覆盖打印机介质传感器自动测高；③ 模板自身的 `CalibrationOffset` 仍在渲染阶段按需叠加，满足「默认用打印机设定，模板有特殊设定才额外偏移」。
- **受影响文件与验证**：`ZplCommandGenerator.cs`、`PrintingAlignmentAndZplRawTests.cs`、`tests/AutoLabel.Sdk.Net472Tests/Program.cs`、`exec-2026-12-16-t4-2.md`；`AutoLabel.Rendering.Tests` **75/75**、`AutoLabel.Sdk.Net472Tests`（`net472` x64/x86）各 **23/23**、`AutoLabel.Desktop` Release **0 警告 0 错误**通过，待 Zebra 300 DPI 实机复测确认。

## 2026-12-17：完成 T2.17 桌面端 UI 工业冷灰分层配色（方案 A）与 Stitch 同步及 Terra R4 独立复核通过（待实窗补验）

- **修改内容与原因**：响应用户“UI 整体太白”反馈并确认**方案 A（工业冷灰分层，L2 标准）**，建立四级明度阶梯以消除全屏刺眼纯白并突出纯白物理热敏标签纸：① 更新 Stitch 统一设计系统 `assets/d1383cc39e114a84b304d636321230ab` 及 `UI-01`（`screens/cfc0396d0b944c35b1a4e9f6088148d9`）、`UI-02`（`screens/1a3fb6ad91124d7ba9a492b8a839df87`）高清原图；② 在 `Themes/FluentLight.xaml` 收敛四级语义画刷 Token（L0 顶栏/标签栏 `#E5EAF0`、失活顶栏 `#EDF1F6`、状态栏 `#E9EDF3`；L1 工具栏/侧边栏/弹窗壳体 `#EFF2F6`、标尺 `#E4E9F0`；L2 画布工作台 `#D6DDE6` + `#B8C3D0` 点阵；L3 纯白 `#FFFFFF` 仅保留给物理标签纸、输入框、浮起卡片与激活标签页；结构分割线 `#C9D2DD`）；③ 同步更新 `MainWindow.xaml(.cs)`、`MainWindow.AiAssistant.cs` 及全部 10 个 `Views/*.xaml` 弹窗壳体、顶/底栏与结构边框，保持物理标签纸 `DesignerCanvasSurface` 纯白与既有双模式只读边界零回归。
- **受影响文件与关联需求/测试**：`FluentLight.xaml`、`MainWindow.xaml`、`MainWindow.xaml.cs`、`MainWindow.AiAssistant.cs`、`Views/*.xaml`（10 个弹窗）、`IndustrialCoolGrayThemeTests.cs`、`MergedTitleBarUiTests.cs`、`UI-01-daily-print.png`、`UI-02-designer.png`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`exec-2026-12-17-t2-17.md` 及状态三件套；关联 `REQ-AUTH-01/02`、`REQ-DES-03`、`UI-01`～`UI-10` 与 `TC-UI-37`、`TC-UI-38`。
- **验证与复核结果**：`AutoLabel.Desktop.Tests` **207/207 通过（失败 0、跳过 0）**；经 **Codex 6.1 Terra（Medium）** R1～R4 独立复核逐条闭环所有整改意见，R4 终审结论 **通过**；Windows 10/11 高 DPI 交互实窗观感与独立整体 `TC-E2E-01/02` 待补验，保持「待验证（未结项）」。

## 2026-12-17：L1 调整新建形状与分隔线默认线宽为 `0.2 mm`

- **修改内容与原因**：按用户指令将新建分隔线（`LineElement`）与形状（`RectElement` / 20 种预设）的默认线宽由 `0.3 mm` 统一调整为 `0.2 mm`（含画布拖拽绘制、单击默认放置、快速栏无填充切回描边恢复值及 MCP Schema 默认值），不影响已有 `.albl` 模板中已保存的线宽。
- **受影响文件与验证**：`LabelElements.cs`、`ShapeLibraryCatalog.cs`、`MainWindow.DragDraw.cs`、`MainWindow.xaml.cs`、`McpToolSchemas.cs`、`DiagonalLineSchemaAndVersioningTests.cs`、`exec-2026-12-17-t2-16.md`；Release 构建 0 错误，`Core.Tests` 113/113、`Rendering.Tests` 75/75、`CanvasDragDrawAndLineEndpointsTests` 5/5、`ShapeLibraryDesktopTests` 2/2、`McpDiagonalLineContractTests` 1/1 全部通过。

## 2026-12-17：完成 T2.16 形状与任意方向分隔线拖拽绘制、Schema v7（`1.7.0.0`）与全链路渲染打印及 Terra R8 独立复核通过（待实窗与实机补验）

- **修改内容与原因**：响应用户需求「点击形状之后到画布上需要可以用鼠标控制大小、分割线也是；分割线需要支持横向竖向或任意方向；拖动显示具体形状轮廓；渲染不要只考虑 ZPL」（L3 方案确认并授权复用既有设计系统跳过 Stitch）：① **Core 与 `.albl` Schema v7 / `1.7.0.0` 联动**：在 `LineElement` 新增可选四向 `LineOrientation`（`Horizontal` / `Vertical` / `DiagonalTopLeftToBottomRight ↘` / `DiagonalBottomLeftToTopRight ↗`，`Orientation` 写入横/竖时同步 `IsHorizontal`），纯横/竖线保持旧版本兼容，仅含斜向分隔线时按需升至 `schemaVersion=7`（修复混合全局数据源 v6 + 斜线 v7 取最高版本），高于 `v7` fail-closed 拒绝；`Directory.Build.props` 4 码版本号同步升至 `1.7.0.0`（`Minor == 7`）；`LabelValidator` 补齐线宽/旋转/方向枚举校验；`TemplateEditingHelper`、`LabelSchemaBuilder`、`McpToolSchemas` 同步支持 `orientation` 并显式 `Enum.IsDefined` 拒绝 `"999"` 等非法值。② **全链路渲染与多后端打印**：`ShapeGeometryBuilder.BuildSvgPathData` 同源输出全部 20 种形状预设矢量轮廓；`SkiaLabelRenderer.DrawLine` 支持四向 1bpp 纯黑白对齐（同步覆盖桌面预览、GDI 驱动打印、TSPL/TSPL2 1bpp `BITMAP`、ZPL 全保真 `^GFA` 及 `AutoLabel.Sdk` `net472` x64/x86 与 `net10.0` 预览/缩略图）；`ZplCommandGenerator` 原生路径按视觉中心输出 `^GB` 并对斜线输出原生 `^GD`（`L`/`R`）。③ **桌面端拖拽绘制与双端点编辑**：新增 `CanvasDragDrawService` 与 `MainWindow.DragDraw.cs`，实现形状与分隔线左键拖拽控制大小、松手创建（最终位移 `< 4 px` 回退默认尺寸单击放置）、四向拖拽、网格吸附、`Esc`/右键/失焦取消、单次撤销与安全鼠标捕获释放顺序；形状拖动实时渲染具体形状矢量轮廓 + `W × H mm` 浮标（`Shift` 锁 1:1、`Alt` 中心展开、最小 1.0 mm）；分隔线自由拖拽且无 `Shift` 时距水平/垂直 `≤ 3°` 自动轻吸、`Shift` 锁 `0°/45°/90°/135°`；单选分隔线仅显示起点/终点 **2 个端点手柄**（拖端点不漂移离网固定端），右侧属性检查器与 `ElementPropertiesDialog` 同步支持四项方向选择。
- **受影响文件与关联需求/测试**：`Directory.Build.props`、`LabelElements.cs`、`TemplateModels.cs`、`LabelValidator.cs`、`TemplateEditingHelper.cs`、`LabelSchemaBuilder.cs`、`McpToolSchemas.cs`、`ShapeGeometryBuilder.cs`、`SkiaLabelRenderer.cs`、`ZplCommandGenerator.cs`、`CanvasDragDrawService.cs`、`DesignerCanvasInteractionController.cs`、`ElementPropertyService.cs`、`MainWindow.xaml`、`MainWindow.xaml.cs`、`MainWindow.DragDraw.cs`、`ElementPropertiesDialog.xaml.cs`、4 份新增专项测试（`DiagonalLineSchemaAndVersioningTests.cs`、`DiagonalLineAndShapeContourTests.cs`、`CanvasDragDrawAndLineEndpointsTests.cs`、`McpDiagonalLineContractTests.cs`）、`prd.md`、`architecture.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`、`sdk-guide.md`、`deployment-and-migration.md`、`exec-2026-12-17-t2-16.md` 及状态三件套；关联 `REQ-DES-02/03/10`、`REQ-FILE-01/04`、`REQ-VER-01`、`REQ-ACC-01`、`REQ-SDK-01/05`、`REQ-MCP-01/02/04` 与 `TC-DRAW-01`~`08`。
- **验证与复核结果**：自动化全通过（Core **113/113**、Rendering **75/75**、Desktop **205/205**、MCP **30/30**、AI **17/17**、`AutoLabel.Sdk.Net472Tests` x64 **23/23** & x86 **23/23**）；经 **Codex 6.1 Terra（Medium）** R1~R8 独立复核闭环全部意见，R8 终审结论 **通过（0 阻断）**；Win10/11 高 DPI 实窗、真实 GDI/TSPL/ZPL 物理打印机、旧版软件拒绝 v7 与独立整体 `TC-E2E-01/02` 待补验，保持「待验证（未结项）」。

## 2026-12-17：完成 T2.15 顶栏外显「新建」与「BTW 转换」快捷入口实现及 Stitch UI-02 同步（自动化 200/200 通过，待实窗复验）

- **修改内容与原因**：响应用户需求「常用的新建标签 btw 转换功能放出来」（L3 方案 A 已确认）：① 通过 Stitch 项目 `projects/958565078278369753` 同步生成并归档 `UI-02` 顶栏最新顺序原图 `screens/bb53c3f4176d4039a20a277135aa5555`（`files/1784a2e6bc52407e9e539a9c96f7ba26`）；② 在 `MainWindow.xaml` 模板设计模式顶部融合标题栏 `TitleBarLeftPanel` 直接外显 `QuickNewTemplateBtn`（「新建」，位于「文件 ▾」右侧，触发 `OnNewTemplateClick`）和 `QuickBtwConvertBtn`（「BTW 转换」，按用户实窗反馈置于「预览 (F5)」右侧，触发 `OnOpenMigrationWizardClick` 只读迁移向导），配置 `WindowChrome.IsHitTestVisibleInChrome="True"`，完整保留「文件 ▾」原有 5 项菜单并微调顶栏按钮间距以满足 1120px 最小宽度（含「AI 助手」按钮）下中间可拖拽标题区 `>= 80px` 无裁切重叠的自动化布局要求；③ 在 `MainWindow.xaml.cs` `SetDesignMode` 中同步控制显隐，确保日常打印模式（`UI-01`）完全隐藏且只读守卫有效。
- **受影响文件与关联需求/测试**：`MainWindow.xaml`、`MainWindow.xaml.cs`、`MergedTitleBarUiTests.cs`、`UI-02-designer.png`、`prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`exec-2026-12-17-t2-15.md` 及状态三件套；关联 `REQ-AUTH-01/02`、`REQ-FILE-03`、`REQ-MIG-01`、`UI-02`（及 `UI-01` 只读）与 `TC-UI-23`、`TC-UI-35`、`TC-UI-36`。
- **验证与复核结果**：`MergedTitleBarUiTests` **10/10 通过**，`AutoLabel.Desktop.Tests` 全量 **200/200 通过（失败 0、跳过 0）**；经 **Codex 6.1 Terra（Medium）** R1～R5 独立复核确认代码、守卫、最新顺序 Stitch 原图与文档一致性，R5 终审结论 **通过**；Windows 10/11 交互实窗、四档 DPI 视觉与命中及独立整体测试 `TC-E2E-01/02` 待补验，保持「待验证（未结项）」。

## 2026-12-17：完成 T2.14 画布无上限缩放与文字/条码边距测量标尺实现及 Terra R3 独立复核通过（待实窗复验）

- **修改内容与原因**：响应用户需求「1. 画布的标签缩放 最大不要限制；2. 增加标尺 可以量元素到边框的距离（计算文字或条码的边距） 标尺内容关闭时候不用保存」（L3 方案确认并明确授权本次跳过 Stitch）：① **无上限画布缩放**：移除 `MaxCanvasZoom = 4.0` 上限（含 `+`/`−`、`Ctrl+滚轮` 及小标签「适应」模式），保留 `25%` 最小下限与非有限值防呆；实现高倍率自适应递增步进、`CanvasZoomPercentText` 自适应宽度防截断、预览位图 12M 像素防 OOM 上限与边缘毫米标尺可见视口裁剪（高倍率自动加密至 `0.5 mm`/`0.1 mm` 细刻度）。② **自动边距标尺与文字/条码真实墨迹净边距**：新增 `CanvasMeasurementRulerService.cs` 与 `MainWindow.MeasurementRulers.cs`，在 `UI-02` 工具栏新增「边距标尺」开关，单选/多选实时绘制元素到标签四边框的毫米距离；对文字及一维/二维条码通过单元素渲染扫描实际非白墨迹（含可见 HRI），在画布叠层清晰区分实际墨迹净边距（红色实线）与元素外框边距（蓝色虚线）。③ **临时测距标尺与会话隔离**：新增「测距」工具与清空按钮，支持独立全画布文字/条码墨迹边缘与标签边框/元素外框吸附（无需先开边距标尺或选中元素）、`Shift` 水平/垂直锁定、多条保留、单条删除、一键清空及 `Esc`/右键退出；所有标尺与测距内容仅保存在标签页内存（`OpenTemplateTab`），绝不置脏、不写入 `.albl`、不进入 1bpp 打印输出，关闭即丢弃且日常打印模式（`UI-01`）完全隐藏只读。
- **受影响文件与关联需求/测试**：`MainWindow.xaml`、`MainWindow.xaml.cs`、`MainWindow.MeasurementRulers.cs`、`CanvasMeasurementRulerService.cs`、`CanvasSnapAndEditingTests.cs`、`CanvasUnboundedZoomAndRulerTests.cs`、`prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（第 34 行及草稿 §8）、`exec-2026-12-17-t2-14.md` 及状态三件套；关联 `REQ-DES-03`、`UI-02`（及 `UI-01` 只读）与 `TC-UI-29`～`TC-UI-34`。
- **验证与复核结果**：`AutoLabel.Desktop.Tests` 全量 **198/198 通过（失败 0、跳过 0）**；经 **Codex 6.1 Terra（Medium）** R1～R3 独立复核逐条闭环 `[B1]`、`[B2]` 与 `[NB1]`，R3 终审结论 **通过**；Windows 10/11 高 DPI 交互实窗与独立整体测试 `TC-E2E-01/02` 待补验，保持「待验证（未结项）」。

## 2026-12-17：完成 T2.13 全局数据源管理、导入导出与 4 码版本联动（`1.6.0.0`）实现及 Terra R6 独立复核通过（待实窗与两机复验）

- **修改内容与原因**：响应用户需求「数据源增加全局数据源的管理 不受每一张标签限制」及补充要求（4 码版本号第 2 码绑定 `.albl` Schema 版本、全局数据源导入导出）：① **全局数据源库与导入导出**：新增 `FileGlobalDataSourceStore`（默认 `%LocalAppData%\AutoLabel\global-data-sources.json`，支持配置与 SDK 路径覆写，独立 `schemaVersion=1`，损坏/缺 `dataSources` 数组/高版本 fail-closed，复用跨进程命名 `Mutex` + `.lock` 文件锁 + 原子替换）；支持标准 JSON 导入导出（默认不含运行态防重号、可显式勾选包含、禁止覆盖当前库文件、`packageKind` 必填、运行态全量校验、冲突支持跳过/覆盖且覆盖默认保留本机流水进度）。② **`.albl` 按需升版 `v6` 与打印/SDK/MCP 全链路**：`DataSegment` 支持全局引用，`GlobalDataSourceResolver` 实现运行期投影与本地/全局运行态分离落盘；仅引用全局数据源时按需升版至 `v6`（`v1`~`v5` 保持兼容，`v7+` fail-closed）；`PrintPipeline` 与 `AutoLabelClient` 严格遵守「模板锁 → 全局库锁」锁序防死锁，跨标签共享全局流水号且先落盘后入队、队列失败不回退；跨机缺失按方案 A 返回 `GlobalDataSourceNotFound` 拦截；`AutoLabel.Sdk` 扩展 `TemplateFieldInfo.IsGlobal` 与路径覆写，只读不写回不推进全局流水号。③ **4 码版本号联动**：`Directory.Build.props` 升为 `1.6.0.0`（`Major.Schema.Patch1.Patch2`，同步 `AppVersionInfo` 与自动化测试守卫断言 `Minor == MaxSupportedSchemaVersion`），主窗体继续保持不显示版本号。④ **桌面端 UI 与 Stitch 归档**：经 Stitch 归档 `UI-04` 双分组设计稿（`screens/117bcd3caf3f406c9e108be6ad2643eb`），实现 `FieldManagementDialog` 双分组/无标签管理全局/提升与转本地/导入导出、`MainWindow` 左侧分组与缺失全局数据源三种一键恢复（导入/本地保留 ID 补建/转本地）、`ElementPropertiesDialog` 全局数据源引用与缺失预览。
- **受影响文件与关联需求/测试**：`Directory.Build.props`、`AppVersionInfo.cs`、`AutoLabelErrorCode.cs`、`LocalAppConfigService.cs`、`TemplateModels.cs`、`LabelElements.cs`、`GlobalDataSourceStore.cs`、`GlobalDataSourceResolver.cs`、`LabelValidator.cs`、`PrintPipeline.cs`、`SdkModels.cs`、`AutoLabelClient.cs`、`McpLabelToolDispatcher.cs`、`FieldManagementDialog.xaml(.cs)`、`ElementPropertiesDialog.xaml.cs`、`MainWindow.xaml.cs`、`GlobalDataSourceAndVersioningTests.cs`、`GlobalDataSourcePipelineAndSdkTests.cs`、`GlobalDataSourceUiTests.cs`、`UI-04-field-rules.png`、`ADR-0008`、`prd.md`、`architecture.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`sdk-guide.md`、`user-manual.md`、`exec-2026-12-17-t2-13.md` 及状态三件套；关联 `REQ-DES-11`、`REQ-VER-01`、`REQ-VAL-02`、`REQ-SDK-02/03`、`UI-02/04/08` 与 `TC-GDS-01`~`10`。
- **验证与复核结果**：`Core.Tests` **110/110**、`Rendering.Tests` **72/72**、`Desktop.Tests` **191/191**（R5 整改后 `GlobalDataSourceUiTests` **2/2**）、`Mcp.Tests` **19/19**、`Ai.Tests` **17/17**、`Sdk.Net472Tests`（`net472` x64 & x86）各 **23/23** 全通过；经 **Codex 6.1 Terra（Medium）** R1~R6 独立复核闭环全部意见，R6 结论 **通过**；Windows 10/11 交互实窗、真实两机与物理打印待补验，保持「待验证（未结项）」。
## 2026-12-22：完成 T4.4 `.albl` 导出 BarTender `.btw`（方案 A + 另存为 2016 R1 / 10.1 版本选项）实现、自动化与本机实机验证及 Terra 独立复核 R1～R12 闭环通过（转入待验证）

- **修改内容与原因**：响应用户需求「增加 `.albl` 格式转 `.btw` 类型」（明确确认方案 A，并参考 BarTender 另存为在保存类型中增加 `2016 R1 和更高版本 (*.btw)` 与 `10.1 和更高版本 (*.btw)` 两个选项）：① `AutoLabel.Core` 新增 `AlblToBtwExportService.cs`（含纯托管 `PngDpiMetadataInjector` 写入 300 DPI `pHYs` 元数据、`BarTenderTargetVersion` `1100=2016 R1`/`1010=10.1`、`LocalBarTender2016ComExporter` 隔离目录 COM 子进程与不干预外部 `bartend.exe` 安全超时清理、`.btw` 与伴随 `.albl-spec.json` 双目标覆盖校验及失败快照回滚）与 `AlblTemplateRepository.LoadFromStreamAsync` 句柄绑定流加载；② `AutoLabel.Desktop` 扩展「文件 ▾ → 另存为」系统对话框为三选项过滤器（`.albl` / BarTender `2016 R1` / BarTender `10.1`），新增扩展名改写额外覆盖确认守卫、保持日常只读拦截与源模板状态/流水号不变；③ `AutoLabel.Mcp` 新增第 10 个工具 `export_albl_to_bartender`（stdio 与回环 HTTP 双通道一致，锁内句柄绑定流加载、TOCTOU 复验与脱敏错误码），并同步 `LabelSchemaBuilder`。
- **受影响文件与关联需求/测试**：`AlblToBtwExportService.cs`、`AlblTemplateRepository.cs`、`LabelSchemaBuilder.cs`、`AutoLabel.Core.csproj`、`MainWindow.xaml.cs`、`McpToolSchemas.cs`、`McpLabelToolDispatcher.cs`、`AlblToBtwExportTests.cs`、`AlblToBtwSaveAsUiTests.cs`、`McpAlblToBtwExportTests.cs`、`McpBarTenderMigrationTests.cs`、`McpHttpServerTests.cs`、`McpProtocolAndToolsTests.cs`、`prd.md`、`architecture.md`、`ADR-0008-albl-to-btw-export.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`exec-2026-12-22-t4-4.md`、`user-manual.md`（草稿 §7）、`deployment-and-migration.md`（草稿 §7）及状态三件套；关联 `REQ-MIG-02`、`REQ-MCP-07` 与 `TC-MIG-01`～`05`、`TC-MCP-16`～`17`。
- **验证与复核结果**：`Core.Tests` **113/113**、`Mcp.Tests` **21/21**（1 既有跳过）、`Desktop.Tests` **191/191**、`Rendering.Tests` **69/69**、`Ai.Tests` **16/16**、`Sdk.Net472Tests`（x64 & x86）各 **23/23** 全通过；本机 BarTender 2016 R3 隔离实测 `2016 R1`（29,731 B，`CompatibleVersion=2016 R1`）与 `10.1`（29,256 B，`CompatibleVersion=10.1`）均成功且删除临时 PNG 后嵌入图像完整保留；经 **Codex 6.1 Terra（Medium）** 独立复核 R1～R12 逐项闭环全部问题，最终通过。BarTender 10.1 独立低版本实机打开、无 BarTender 冷机、Win10/11 交互实窗、纯净单图种子部署及独立整体 `TC-E2E-01/02` 待补验，保持「待验证（未结项）」。

## 2026-12-16：完成 T4.2-d TSPL/TSPL2 原生指令直发通道与本机打印机设备档案（范围 1）实现及 Terra R2 独立复核通过（待实机复验）

- **修改内容与原因**：响应用户确认的范围 1（零 UI/XAML 改动），补齐面向 TSC/佳博/汉印/芯烨等热敏机的 TSPL/TSPL2 原生直发通道及通用多机型精准适配底座：① 新增 `TsplCommandGenerator`（严格遵守 TSPL2 `0=黑/1=白` 极性、非 8 倍宽尾部补白 `1`、ASCII 指令头 + 原始二进制 `BITMAP` 拼接、`SIZE`/`GAP`（`<= 0` 发 `GAP 0 mm, 0 mm` 不猜测正间隙）/`DIRECTION 1,0`/`REFERENCE 0,0`/`CLS`/`PRINT n,1` 硬件连打）与 `TsplPrintBackend`；② 在 `LocalAppConfigService` 新增向下兼容的 `PrinterProfiles`（支持按打印机名大小写不敏感配置 `ChannelOverride`、`DeviceOffsetXMm`/`DeviceOffsetYMm`、`DpiOverride`、`GapMmOverride`，不污染原内存模板与 `.albl` 文件）；③ 升级 `AutoRoutingPrintBackend` 支持 ZPL/TSPL/GDI 三通道路由（虚拟驱动与 `FILE:`/`PORTPROMPT:` 端口强制安全排除，协议冲突不猜测，仅 `OpenPrinter`/`StartDoc`/`StartPage` 0 字节前置失败安全回退 GDI，进入 `WritePrinter` 严禁回退防重打）。
- **受影响文件与关联需求/测试**：`LocalAppConfigService.cs`、`TsplCommandGenerator.cs`、`TsplPrintBackend.cs`、`AutoRoutingPrintBackend.cs`、`TsplAndPrinterProfileTests.cs`、`tests/AutoLabel.Sdk.Net472Tests/Program.cs`、`task-plan.md`、`test-cases.md`、`traceability.md`、`exec-2026-12-16-t4-2.md` 及状态三件套；关联 `REQ-ACC-01`、`REQ-PRT-02`、`REQ-PRT-04`、`REQ-VAL-01`、`REQ-SDK-01` 与 `TC-HW-04f`～`04h`。
- **验证与复核结果**：`Core.Tests` **101/101**、`Rendering.Tests` **69/69**、`Mcp.Tests` **19/19**、`Sdk.Net472Tests`（`net472` x64 & x86）各 **23/23** 全通过；经 **Codex 6.1 Terra（Medium）** R1～R2 独立复核闭环 P1/P2，R2 结论 **通过**；Zebra 300 DPI 与 TSC 实机验证待补验，保持「待验证（未结项）」。

## 2026-12-16：完成 T4.2 驱动位置对齐、渲染提速与 Zebra ZPL RAW 直发通道（方案 A + B）实现与独立复核 R3 通过（待实机复验）

- **修改内容与原因**：响应用户反馈 Zebra 300 DPI 实机打印位置偏上 1–2 mm 且速度慢于 BarTender（确认方案 A + 方案 B，零 UI/XAML 改动）：① **方案 A 驱动对齐与提速**：`PrinterMediaInfo` 新增 `IsHardwareDpiMeasured`；`WindowsDriverPrintBackend` 通过 `GetDeviceCaps(LOGPIXELSX/Y, PHYSICALOFFSETX/Y)` 读取真实硬件 DPI 与物理偏移，匹配/下发模板 `PaperSize` 与零边距、负向补偿 `HardMargin` 并以显式 1:1 像素矩形绘制消除缩放与偏上，支持单段重复排合并驱动 `Copies`、多段排位图复用及渲染期取消 `e.Cancel = true` (`AbortDoc`)；`SkiaLabelRenderer.BinarizeInPlace` 与 `ToGdiBitmap` 改为单行 `Marshal.Copy` 消除 LOH 大数组拷贝；`PrintPipeline` 预校验按内容签名去重。② **方案 B Zebra ZPL RAW 直发与自动路由**：新增 `WinspoolRawPrinterTransport`（`net472` x86/x64 兼容）、`ZplGfaRleEncoder`（紧致裁边 + ZPL II Type-A ASCII RLE 压缩 `^GFA`）、`ZplCommandGenerator.GenerateFullFidelityJob`（`^PON`/`^LH0,0`/`^LS0`/`^PW`/`^LL`/`^PQn,0,1,Y` + 对象引用过滤混合 `Native` 条码，保留原 `GenerateJob` 零回归）、`ZebraZplPrintBackend` 与 `AutoRoutingPrintBackend`（自动识别 Zebra/ZPL、支持 `Generic / Text Only` 名称 DPI 推断、仅 0 字节写入前安全回退 GDI、中途失败 `AbortPrinter` 防重打并脱敏返回 `SpoolerSubmitFailed`），并在 `PrintPipeline`、`MainWindow.xaml.cs`、`McpLabelToolDispatcher.cs` 默认接线（SDK 自动继承）。
- **受影响文件与关联需求/测试**：`LabelValidator.cs`、`SkiaLabelRenderer.cs`、`PrintPipeline.cs`、`WindowsDriverPrintBackend.cs`、`ZplCommandGenerator.cs`、`PrintRowRunCompressor.cs`、`ZplGfaRleEncoder.cs`、`IRawPrinterTransport.cs`、`ZebraZplPrintBackend.cs`、`AutoRoutingPrintBackend.cs`、`AutoLabel.Printing.csproj`、`MainWindow.xaml.cs`、`McpLabelToolDispatcher.cs`、`PrintingAlignmentAndZplRawTests.cs`、`tests/AutoLabel.Sdk.Net472Tests/Program.cs`、`task-plan.md`、`test-cases.md`、`traceability.md`、`exec-2026-12-16-t4-2.md` 及状态三件套；关联 `REQ-ACC-01`、`REQ-PRT-02`、`REQ-PRT-04`、`REQ-VAL-01`、`REQ-SDK-01` 与 `TC-HW-04`、`TC-HW-04a`～`04e`。
- **验证与复核结果**：`Core.Tests` **101/101**、`Rendering.Tests` **66/66**、`Mcp.Tests` **19/19**、`Desktop.Tests` **186/186**、`Sdk.Net472Tests`（`net472` x64/x86）各 **22/22** 全通过；经 **Gemini 4 Carbon（Medium）**（Terra 额度不足按规降级）独立复核 R1～R3 逐项闭环全部 4 P1 + 2 P2，R3 结论 **通过（PASS，0 阻断）**；Zebra 300 DPI 实机尺测对齐与连续出标速度（`TC-HW-04` / `TC-HW-04e`）待实机复验，保持「待验证（未结项）」。

## 2026-12-16：完成 T2.12 桌面端右侧 AI 标签编辑助手实现、Stitch UI-10 归档与独立复核 R6 通过（0 阻断，转入待验证）

- **修改内容与原因**：响应用户需求「在右侧区域增加 AI 对话功能，支持提示词、上传文件/图片或 BarTender 模板对标签进行编辑和修改」（确认方案 A 手动确认应用 + 三类输入一次性交付）：① 将 `AutoLabel.Mcp` 中的标签增量 Patch 合并与 Schema 描述能力下沉至 `AutoLabel.Core/Editing`（`TemplateEditingHelper.cs`、`LabelSchemaBuilder.cs`，保持 `netstandard2.0` 兼容），`AutoLabel.Mcp` 复用且 9 工具零回归；② 扩展 `LocalAppConfig.Ai`（可选节点向下兼容）并新增独立轻量 `src/AutoLabel.Ai`（原生 `HttpClient` + `System.Text.Json` OpenAI-Compatible 接口，兼容内网 Ollama/vLLM 与公网网关，DPAPI CurrentUser 密钥保护、日志脱敏、离线降级；`AutoLabel.Sdk` 零依赖）；③ 实现三类输入与安全边界：图片显式区分「参考图仿制」与「内嵌 Logo」（本地注册 `ImageAsset`，禁止模型输出 base64），`.csv`/`.txt`/`.json`/`.albl` 与 `.btw`/`.xml` 全面采用单次受限流读取消除大小 TOCTOU 竞态（上限 5 MB / 2 MB / 20 MB），`.btw`/`.xml` 与 `.albl` 从工作区外隔离只读副本解析并在 `finally` 显式重试清理；④ `AutoLabel.Desktop` 经 Stitch 归档 `UI-10`（`screens/6f89cebbb41943b696f54e0a83c450a5`），在模板设计模式实现右侧可折叠/可拖宽 AI 面板（默认 360px、可拖 280–480px，日常打印模式严格只读隐藏）、`AiSettingsDialog`、2 轮 `LabelValidator` 自动修正、变更摘要确认卡片、未绑定/切页/手改/重复旧方案 fail-closed 拒绝与 `UndoRedoManager` 单步撤销（含 `Assets`）。
- **受影响文件与关联需求/测试**：`AutoLabel.sln`、`src/AutoLabel.Core/Editing/**`、`LocalAppConfigService.cs`、`src/AutoLabel.Ai/**`、`src/AutoLabel.Mcp/**`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`MainWindow.AiAssistant.cs`、`AiSettingsDialog.xaml(.cs)`、`UndoRedoManager.cs`、`tests/AutoLabel.Ai.Tests/**`、`AiConfigAndEditingTests.cs`、`AiAssistantPanelTests.cs`、`UI-10-ai-assistant.png`、`prd.md`、`architecture.md`、`ADR-0007-ai-label-editor.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`exec-2026-12-16-t2-12.md`、`user-manual.md`（草稿 §6）、`deployment-and-migration.md`（草稿 §5）及状态三件套；关联 `REQ-AI-01`～`REQ-AI-05`、`UI-10` 与 `TC-AI-01`～`TC-AI-08`。
- **验证与复核结果**：`Ai.Tests` **8/8**、`Core.Tests` **86/86**、`Rendering.Tests` **47/47**、`Mcp.Tests` **19/19**、`Desktop.Tests` **169/169**、`Sdk.Net472Tests`（`net472` x64/x86）各 **19/19**、`scripts/check-docs.ps1` **PASSED (0 issues)** 全通过；经 **Codex 6.1 Terra（Medium）** 独立复核 R1～R6 逐项闭环全部阻断（`R1-01`、`R1-02`、`R2-01`、`R4-01`、`R5-01`、`R5-02`）及手册建议（`R4-02`），R6 结论 **通过（0 阻断，0 建议）**；Windows 10/11 交互实窗、真实在线/内网 LLM 服务、有/无 BarTender 本机实测、跨会话 DPAPI、物理打印与独立整体测试 `TC-E2E-01/02` 待补验，保持「待验证（未结项）」。

## 2026-12-16：完成 T2.11 主窗体标题菜单栏融合（WindowChrome 集成顶栏）实施、R1～R3 独立复核通过（0 阻断，转入待验证）

- **修改内容与原因**：响应用户确认的 L3 方案 A，解决主窗体顶部 4 层头栏挤压画布高度及中等宽度/高 DPI 下右侧模式切换按钮截断的问题：① 通过 Stitch 统一设计系统生成并归档 `UI-01`（`screens/8c9b0e061d404202a67439f85cd430dc`）与 `UI-02`（`screens/f16d94ca17d04f7f825bd76a94f0f52b`）融合顶栏原图；② `AutoLabel.Desktop` 集成 `WindowChrome` 单行 40px 融合标题菜单栏（三列 `Grid`、正式品牌资源 `TitleBarBrandIcon`、设计态「文件 ▾」下拉菜单及 `Esc` 键盘关闭、快捷保存/打印/预览/纯图标撤销重做/页面与偏移/数据源管理、日常态只读精简、中段可拖拽区与精简标题、右侧 MCP 徽章/模式切换与自绘 Win11 窗口控制按钮、`GetSystemMetricsForDpi` + `OnDpiChanged` 跨 DPI 最大化边缘防裁切补偿）；③ 将长纸张规格胶囊 `PageSpecText` 移至底部状态栏左侧（设计态点击打开「页面与偏移」，日常态只读）。
- **受影响文件与关联需求/测试**：`AutoLabel.Desktop.csproj`、`MainWindow.xaml`、`MainWindow.xaml.cs`、`FluentLight.xaml`、`MergedTitleBarUiTests.cs`、`CanvasSnapAndEditingTests.cs`、`DesignModeAndTemplateSaveTests.cs`、`UI-01-daily-print.png`、`UI-02-designer.png`、`prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`exec-2026-12-16-t2-11.md` 及状态三件套；关联 `REQ-AUTH-01/02`、`REQ-DES-01/03/04`、`REQ-FILE-03`、`REQ-MCP-05`、`REQ-BRAND-01` 与 `TC-UI-01b`、`TC-UI-23`～`28`。
- **验证与复核结果**：`dotnet build AutoLabel.sln -v minimal` 0 警告 0 错误；`AutoLabel.Desktop.Tests` **182/182 通过**（0 失败，0 跳过）；经 **Codex 6.1 Terra（Medium）** 独立复核 R1～R3 逐条闭环全部意见（`R1-1`、`R1-2`、`R1-3`），R3 结论 **通过（0 阻断）**；Windows 10/11 多 DPI（100%/125%/150%/200%）与跨屏交互实窗（`TC-UI-27/28`）及独立整体测试 `TC-E2E-01/02` 待验证，保持「待验证（未结项）」。

## 2026-12-16：T2.10 接入 Windows 应用图标

- REQ-BRAND-01 使用多帧 ICO 统一 EXE、快捷方式和窗口图标。TC-BRAND-01 通过，TC-BRAND-02/03 已核对 Win11 100%，其余系统与缩放待验。[验证与复核](../testing/executions/exec-2026-12-16-t2-10.md)。

## 2026-12-16：T2.10 新增图标源稿

- 新增标签穿孔星芒与折带 A 主图，另绘 16～24 px 简化版。

## 2026-12-16：T2.10 恢复设计

- 用户指定 Astra Medium 绘制方案 A，取消本次 Stitch 等待。

## 2026-12-16：T2.10 确认智能标签图标方案 A

- 登记 REQ-BRAND-01、多尺寸资源与 Windows 入口验收范围。按用户要求等 Stitch 接通后再绘制，未替换程序图标。见[执行记录](../testing/executions/exec-2026-12-16-t2-10.md)。

## 2026-12-16：完成 T2.7-P2 数据源转换与序列化 P2 实现、R1～R5 独立复核通过（0 阻断，转入待验证）

- **修改内容与原因**：按用户确认的 L3 方案实施 `T2.7-P2`（6 项数据源转换与序列化 P2 能力、序列化每序号份数采用方案 2、本次授权跳过 Stitch）：① `AutoLabel.Core` 将 `.albl` 最高支持版本按需升至 `schemaVersion=5`（未启用 P2 特性严格保持 `v1`～`v4`，`v6+` 与损坏 fail-closed），落地字符模板/自定义字符集/输入掩码、6 种复杂条件抑制、变量日期偏移（含对象值与字段偏移统一依赖图循环拦截）、正则搜索替换（含 200ms 超时与脱敏）、UTF-16 位置插删（防拆分代理对）以及递增/递减、10/36/34（排除 I/O）进制、`ResetAt` 到达重置、方案 2 每序号份数与 `SerialProgress.CopiesUsed` 跨批续接；② `AutoLabel.Printing`、`Desktop` 与 `Mcp` 跨进程锁内完整保全 `CopiesUsed` 与 P2 规则快照，日常打印工作台补齐多流水号字段规则变更聚合确认、批次每号份数联动同步默认起始号与显式手工起始号保护，设计器画布预览统一复用 `BatchDataExpander.ResolveDefaultSerialStart`；③ `UI-08`（`ElementPropertiesDialog`）接入 6 项 P2 配置、摘要联动与日常模式只读守卫。
- **受影响文件与关联需求/测试**：`TemplateModels.cs`、`LabelElements.cs`、`SegmentValueResolver.cs`、`BatchDataExpander.cs`、`BatchModels.cs`、`SerialRuleChangeEvaluator.cs`、`LabelValidator.cs`、`PrintPipeline.cs`、`DailyPrintWorkbenchService.cs`、`DesignerTemplateSaveService.cs`、`FieldConfigurationService.cs`、`MultiColumnLayoutPreviewService.cs`、`MainWindow.xaml(.cs)`、`ElementPropertiesDialog.xaml(.cs)`、`TemplateMergeHelper.cs`、`DataSourceP2Tests.cs`、`DataSourceP2RenderingAndSdkTests.cs`、`DataSourceP2UiTests.cs`、`ShapeSchemaAndValidationTests.cs`、`Sdk.Net472Tests/Program.cs`、`prd.md`、`ADR-0003`、`architecture.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`exec-2026-12-16-t2-7-p2.md`、三份交付手册草稿及状态三件套；关联 `REQ-DES-05/06/08/09`、`REQ-VAL-02`、`REQ-FILE-01/04`、`REQ-SDK-01/03` 与 `TC-DS-17`～`26`。
- **验证与复核结果**：Debug 全量构建 0 警告 0 错误，`Core.Tests` **93/93**、`Rendering.Tests` **50/50**、`Mcp.Tests` **19/19**、`Desktop.Tests` **173/173**（共 **335/335**）、`Sdk.Net472Tests`（`net472` x64/x86）各 **20/20** 全通过，`scripts/check-docs.ps1` **PASSED（0 issues）**；经 **Codex 6.1 Terra（Medium）** 独立复核 R1～R5 逐项闭环全部阻断项，R5 结论 **通过（0 阻断）**；Windows 10/11 交互实窗、真实旧版 v4 软件打开 v5、物理热敏打印机、真实跨会话/两机并发及独立整体测试 `TC-E2E-01/02` 待验证，保持「待验证（未结项）」。

## 2026-12-15：完成 T3.8 MCP BarTender 转换功能实现、安全加固与独立复核 R5 通过（0 阻断，转入待验证）

- **修改内容与原因**：响应用户需求「MCP 增加 BarTender 转换功能」（选定选项 2：`convert_bartender_template` 无需显式确认参数，调用即生成 `.albl` 草稿并返回风险清单与实际 PNG 渲染图）：① 将 `AutoLabel.Desktop` 中无 UI 依赖的 BarTender 只读分析（BTXML `.xml`、本机 BarTender 2016 SDK 隔离临时副本探针、无 SDK 诚实降级 `fallback_unparsed`）与 `.albl` 草稿构造逻辑下沉至 `AutoLabel.Core/Migration/BarTenderTemplateMigrationService.cs`（保持 `netstandard2.0` 与零新增第三方 NuGet 依赖），桌面端 `MigrationWizardService` 保留薄封装确保 `UI-07` 零回归；② `AutoLabel.Mcp` 由 7 工具扩展为 9 工具（新增 `analyze_bartender_template` 与 `convert_bartender_template`，stdio 与 `127.0.0.1` HTTP 双通道共享，同步更新 `get_label_schema`）；③ 落地 `WorkspacePathGuard.OpenVerifiedReadOnlySource` 句柄绑定只读（禁用写/删共享防 TOCTOU）、隔离临时目录重解析点/物理路径 fail-closed 与 `workDir` 禁用 `FILE_SHARE_DELETE` 句柄锁定防联接替换、`DimensionsExtracted` 区分提取尺寸与默认尺寸（降级时 `extractedPage: null`）、严禁覆盖源文件、默认 `overwrite=false`、严格 `additionalProperties: false` 与 `AutoLabelErrorCode` 脱敏。
- **受影响文件与关联需求/测试**：`BtwXmlMigrationAnalyzer.cs`、`BarTenderTemplateMigrationService.cs`、`MigrationWizardService.cs`、`WorkspacePathGuard.cs`、`McpToolSchemas.cs`、`McpLabelToolDispatcher.cs`、`BarTenderMigrationCoreTests.cs`、`McpBarTenderMigrationTests.cs`、`McpProtocolAndToolsTests.cs`、`McpHttpServerTests.cs`、`prd.md`、`architecture.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`exec-2026-12-15-t3-8.md`、`deployment-and-migration.md`（草稿）、`user-manual.md`（草稿）及状态三件套；关联 `REQ-MCP-06`、`REQ-MIG-01` 与 `TC-MCP-13`～`15`。
- **验证与复核结果**：Release 全量编译 0 警告 0 错误，`Core.Tests` **84/84**、`Mcp.Tests` **19/19**、`Rendering.Tests` **47/47**、`Desktop.Tests` **166/166**、`Sdk.Net472Tests`（`net472` x64/x86）各 **19/19** 全通过；经 **Codex 6.1 Terra（Medium）** 独立复核 R1～R5 逐项闭环全部阻断（`R1-01`～`R1-04`、`R2-01`～`R2-02`、`R3-01`、`R4-01`），R5 结论 **通过（0 阻断）**；Windows 10、无 BarTender 实体机冷机、跨会话/两机、物理热敏打印机新旧实打对照及独立整体测试 `TC-E2E-01/02` 待补验，保持「待验证（未结项）」。

## 2026-12-15：完成 T2.1-RC3 桌面端版本显示与关于弹窗移除、自动化回归与 R2 独立复核通过（0 阻断，转入待验证）

- **修改内容与原因**：响应用户确认需求（仅移除桌面端界面上的版本显示与关于弹窗，保留 `Directory.Build.props`、`AppVersionInfo.cs` 及 `AutoLabel.Mcp` 版本读取）：① 删除 `AboutVersionDialog.xaml(.cs)`；② 移除 `MainWindow.xaml` 底部状态栏版本号按钮 `VersionStatusBtn`，将顶部左侧应用图标由可点击的 `AppVersionLogoBtn` 改为纯静态品牌图标 `AppBrandIcon`（无点击事件与版本提示）；③ `MainWindow.xaml.cs` 的 `UpdateWindowTitle()` 去除版本号（改为 `AutoLabel — {docLabel} [{modeLabel}]`），移除 `_versionSnapshot`、`VersionSnapshotForTest` 与弹窗事件，同时通过局部读取保留 `AppStartup` 启动诊断日志；④ 更新 `CanvasSnapAndEditingTests.cs` 覆盖 `TC-UI-01b`。
- **受影响文件与关联需求/测试**：`AboutVersionDialog.xaml(.cs)`（删除）、`MainWindow.xaml(.cs)`、`CanvasSnapAndEditingTests.cs`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`exec-2026-12-15-t2-1-rc3.md` 及状态三件套；关联 `REQ-AUTH-01`/`02`、`UI-01`/`02` 与 `TC-UI-01b`。
- **验证与复核结果**：`AutoLabel.Desktop.Tests` **166/166**、`AutoLabel.Mcp.Tests` **19/19**、`scripts/check-docs.ps1` **PASSED（0 issues）**；经 **Codex 6.1 Terra（Medium）** 独立复核 R1（2 项文档口径收紧）及整改后 R2 **通过（0 阻断）**；Windows 10/11 交互实窗与独立整体 `TC-E2E-01/02` 待验证。

## 2026-12-15 结项与定期报告增加每个子任务的 Token 统计

按方案 A 增加只读统计脚本、专项测试、结项模板与日报周报提示。按运行去重，保留中断、重试和同模型各子任务，实际、估算、未知分列。7 项专项测试与实样核对通过，[执行记录](../testing/executions/exec-2026-12-15-task-tokens.md)注明部分用量及采集边界。无产品变更。未验证定时实际投递。

## 2026-12-15：完成 T3.7 桌面端 MCP 状态显示、双模式开关与内嵌本机回环 HTTP MCP 服务实现、Stitch 同步与独立复核 R1 通过（0 阻断，转入待验证）

- **修改内容与原因**：响应用户需求「在标签制作软件打开时增加 MCP 状态显示与功能开关」（选定方案 A + 默认关闭可手动开启 + 日常打印/设计双模式均可操作）：① `AutoLabel.Core` 扩展 `LocalAppConfig.Mcp`（`McpServerSettings`：默认 `Enabled=false`、`AutoStart=false`、`Port=18765`、`WorkspaceRoot=""`，兼容无 `mcp` 节点的历史 `config.json` 并校验端口 `1024..65535`）；② `AutoLabel.Mcp` 抽离共用 `McpJsonRpcProcessor` 并新增基于 .NET 内置 `HttpListener` 的本机回环 `McpHttpServer`（零新增第三方包，仅绑定 `http://127.0.0.1:<port>/mcp/`，校验回环 `Host`/`Origin`、仅 `POST`、`application/json` 与 16 MB 流式体上限，完整复用 7 工具/PNG 返回/PrintPipeline/TOCTOU 与脱敏；保留 `AutoLabel.Mcp.exe` stdio 零回归）；③ `AutoLabel.Desktop` 经 Stitch 归档 `UI-09`（`screens/d3b9d205505f4e6a801699e6e56c0ca6`），新增 `McpHostController`（`Stopped`/`Running`/`Faulted` 三态与退出释放端口）、`MainWindow` 双模式常驻 MCP 状态徽章与 `UI-09` `McpSettingsDialog`（开关、自动启动、目录浏览、端口热重启、一键复制 HTTP/stdio 配置），日常打印模式对模板/画布的只读防误触守卫不变。
- **受影响文件与关联需求/测试**：`LocalAppConfigService.cs`、`WorkspacePathGuard.cs`、`McpJsonRpcProcessor.cs`、`McpStdioServer.cs`、`McpHttpServer.cs`、`AutoLabel.Desktop.csproj`、`McpHostController.cs`、`McpSettingsDialog.xaml(.cs)`、`MainWindow.xaml(.cs)`、`App.xaml.cs`、`LocalAppConfigServiceTests.cs`、`McpHttpServerTests.cs`、`McpDesktopHostAndUiTests.cs`、`UI-09-mcp-settings.png`、`prd.md`、`architecture.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`exec-2026-12-15-t3-7.md`、`deployment-and-migration.md`（草稿）、`user-manual.md`（草稿）及状态三件套；关联 `REQ-MCP-05`、`UI-09` 与 `TC-MCP-09`～`12`。
- **验证与复核结果**：Release 全量编译 0 警告 0 错误，`Mcp.Tests` **13/13**、`Core.Tests` **75/75**、`Rendering.Tests` **47/47**、`Desktop.Tests` **166/166**、`Sdk.Net472Tests`（`net472` x64/x86）各 **19/19** 全通过；因主模型 Codex 6.1 Terra 明确报告额度不足，依规由 **Gemini 4 Carbon（Medium）** 执行独立复核 R1 **通过（0 阻断，2 项非阻断建议）**；Windows 10/11 交互实窗与高 DPI、物理热敏打印机实打、跨会话/两机与独立整体测试 `TC-E2E-01/02` 待补验，保持「待验证（未结项）」。

## 2026-12-15：完成 T3.6 MCP 标签服务（创建、调整、直出图片与打印）实现、自动化回归与 R2 独立复核通过（0 阻断，转入待验证）

- **修改内容与原因**：响应用户需求「增加 MCP 功能（创建/调整标签、创建后直出实际图片、执行打印，且不设份数上限、无需 `confirm` 参数）」：① 新增 `src/AutoLabel.Mcp`（`net10.0-windows` 本地 stdio JSON-RPC 2.0 控制台服务，零新增第三方 NuGet 依赖）与 `tests/AutoLabel.Mcp.Tests` 并接入 `AutoLabel.sln`；② 提供 7 个 MCP 工具：`get_label_schema`、`inspect_label`、`create_label`、`update_label`、`render_label_preview`、`list_printers`、`print_label`；`create_label`/`update_label`/`render_label_preview` 通过 `SkiaLabelRenderer` 直出标准 MCP `image`（`image/png` Base64）实际渲染图；`update_label` 强制要求 `expectedDesignFingerprint` 并在跨进程锁内合并最新磁盘 `runtime-state.json`（保留流水号进度）后原子落盘；`print_label` 直接复用 `PrintPipeline`（无份数上限、无 `confirm`、先原子落盘后入队、队列拒绝不回退）；③ 落实 `--workspace-root` / `AUTOLABEL_MCP_ROOT` 白名单、获锁后二次路径链与硬链接/悬空重解析点校验（防 TOCTOU）、7 工具严格 `additionalProperties: false`、协议版本协商收敛与 `AutoLabelErrorCode` 错误脱敏；未改动 `AutoLabel.Core`/`Sdk`/`Printing`/`Rendering`/`Desktop`、`.albl` 格式及原始 `.btw` 样本。
- **受影响文件与关联需求/测试**：`AutoLabel.sln`、`src/AutoLabel.Mcp/**`、`tests/AutoLabel.Mcp.Tests/**`、`prd.md`、`architecture.md`、`ADR-0006-mcp-server-integration.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`exec-2026-12-15-t3-6.md`、`deployment-and-migration.md`（草稿）、`user-manual.md`（草稿）及状态三件套；关联 `REQ-MCP-01`～`REQ-MCP-04` 与 `TC-MCP-01`～`TC-MCP-08`。
- **验证与复核结果**：Win11 `net10.0-windows` x64 下 Release 构建 0 警告 0 错误，`AutoLabel.Mcp.Tests` **11/11**、`Core.Tests` **74/74**、`Rendering.Tests` **47/47**、`Sdk.Net472Tests`（`net472` x64/x86）各 **19/19** 全通过；经 **Codex 6.1 Terra（Medium）** R1 复核提出 5 项阻断（`R1-01`～`R1-05`）并全部整改复验，R2 复核因主模型明确报告额度不足按规启用 **Gemini 4 Carbon（Medium）** 只读独立复核 **0 阻断通过**；物理热敏打印机实打、跨 Windows 会话/两机共享断网、Windows 10 与独立整体测试 `TC-E2E-01/02` 尚未执行，保持「待验证（未结项）」。

## 2026-12-15 任务 Token 统计启动

用户确认方案 A，按主线及每个子任务逐项统计，拟更新结项与既有报告。文档基线通过，专项场景待验证。

## 2026-12-15 第三阶段 Worktree 与只读调度

按方案 A 更新 AGENTS 和工作流，明确工作区选择、冲突回退和交接，配置每天文档检查、工作日日报和周五周报。无产品需求变化。TC-DOC-01～08 隔离回归 35/35，[执行记录](../testing/executions/exec-2026-12-15-t3-worktree.md)列出调度回读及首次时间。未实际投递或实跑多工作区。

## 2026-12-15 第三阶段方案 A 启动

登记独立工作区选择与三个只读计划，保留既有 12 个待提交文件。基线结构检查通过，待实施、验证与本地提交。

## 2026-12-15 第二阶段方案 A 落地

精简 AGENTS，详细规范移至工作流，索引增加授权、模型与验收字段。扩展文档检查器及隔离测试，关联 TC-DOC-05～08 与追溯。新增重复登记用例先失败后通过，35 项隔离回归全部通过。[执行记录](../testing/executions/exec-2026-12-15-t3-index.md)保留版本和验证边界。原 13 条记录待核对新字段，无产品需求变化。

## 2026-12-15 第二阶段方案 A 启动

保留第一阶段索引并扩充字段，历史未知项待核对。计划增补治理案例和隔离回归。原检查通过，新增规则待实施。

## 2026-12-15 T3 Code 协作优化第一阶段落地

为避免重复派发和跨任务覆盖，更新 AGENTS、workflow、计划与全局索引，按 L1/L2/L3 处理授权，采用任务独立交接、简报及串行回写。无产品需求或案例变化。[自检](../testing/executions/exec-2026-12-15-t3-coordination.md)核对 12 项待办及原有引用，T3 地址格式修正后文档检查通过。并发仅模拟，存量主线归属待核实。

## 2026-12-15 T3 Code 协作优化第一阶段启动

按用户延时指令登记治理范围和验证计划，基线结构检查通过，待主线实施及自检。无产品需求变化。

## 2026-12-15：完成 T3.5 SDK 预览图与缩略图渲染接口（`RenderPreviewAsync`）实现、双目标回归与二次独立复核通过（0 阻断，转入待验证）

- **修改内容与原因**：响应用户需求「SDK 暴露缩略图/预览图接口」（经方案确认：单一 `RenderPreviewAsync`、`StrictValidation` 默认 `true` 可切 `false`、本轮仅做 SDK）：① 在 `IAutoLabelClient` / `SdkModels` / `AutoLabelClient` 新增 `RenderPreviewAsync(SdkPreviewRequest, CancellationToken)` 及 `SdkPreviewRequest`/`SdkPreviewResult`，支持 `Dpi`（默认 203）、`MaxWidthPx`/`MaxHeightPx` 等比缩小（`max(1, floor(src * s))`，绝不放大）、`Use1bpp`（彩色预览 / 纯黑白二值缩放重二值化）与 `StrictValidation`（默认严格；非严格模式对缺失必填、文本溢出、条码清晰度不足、空串条码占位及 RC3 子字符串长度约束记录 `ValidationErrors` 并继续出图，文件不存在/损坏/高版本/缺字体/非法参数/重复或未知字段/非空非法码制数据/`DataTypeMismatch`/`ObjectReferenceInvalid` 仍硬失败不出图）；② 新增稳定错误码 `AutoLabelErrorCode.InvalidArgument`（`INVALID_ARGUMENT`）；③ 在 `CrossProcessTemplateLockProvider` 新增只读锁 `IReadOnlyTemplateLockProvider.AcquireReadOnlyAsync`，保证缺失路径不创建目录与 `.lock` 且不空转，只读目录/只读 `.lock` 下正常预览，绝不写回 `.albl` 运行态、流水号或 `preview.png`。
- **受影响文件与关联需求/测试**：`AutoLabelErrorCode.cs`、`CrossProcessTemplateLockProvider.cs`、`BatchModels.cs`、`SegmentValueResolver.cs`、`BatchDataExpander.cs`、`SkiaLabelRenderer.cs`、`PrintPipeline.cs`、`IAutoLabelClient.cs`、`SdkModels.cs`、`AutoLabelClient.cs`、`SdkPreviewTests.cs`、`AutoLabel.Sdk.Net472Tests/Program.cs`、`prd.md`、`architecture.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`sdk-guide.md`、`exec-2026-12-15-t3-5.md` 及治理三件套；关联 `REQ-SDK-01/03/05` 与 `TC-SDK-13`~`16`。
- **验证结果**：`Core.Tests`（`net10.0`）**74/74**、`Rendering.Tests`（`net10.0-windows`）**47/47**、`Sdk.Net472Tests`（`net472` x64 & x86）各 **19/19** 全部通过（0 警告 0 错误）；因主模型 Codex 6.1 Terra（Medium）报告额度上限，依规由备用模型 **Gemini 4 Carbon（Medium）** 执行一轮复核整改闭环与二轮独立复核 **0 阻断通过**（12/12 SHA-256 一致）；`pwsh -NoProfile -File scripts/check-docs.ps1` **PASSED（0 issues）**。
- **未完成项**：Windows 10 独立回归、跨会话/两机共享实测（`TC-FILE-13`）、物理设备打印与跨模块整体测试 `TC-E2E-01/02` 尚未执行，任务保持「待验证（未结项）」。

## 2026-12-15：T2.9 工具栏「形状」与「▾」合并为单一按钮（「形状 ▾」）

- **修改内容与原因**：按用户实窗截图反馈，移除独立 `AddShapeDropdownBtn`，将「形状」与「▾」合并为单一 `AddRectElementBtn`（`[图标] 形状 ▾`）：点击后直接展开 5 分类 20 项形状面板并同步进入画布定点放置态，点选任意形状后关闭下拉并保持定点放置态，再次点击或按 `Esc`/右键取消；同步更新 `ShapeLibraryDesktopTests.cs`、`ADR-0005`、`user-manual.md` 与 `exec-2026-12-15-t2-9.md`。
- **验证结果**：`Release` 全量构建 **0 警告 0 错误**，`AutoLabel.Desktop.Tests`（Release）**165 / 165 通过**，`scripts/check-docs.ps1` **PASSED（0 issues）**（本机 Debug 进程 7112 占用未覆盖 Debug 目录；微调尚未另行独立复核，待实窗确认）。

## 2026-12-15：完成 T2.9 形状图形库扩展（BarTender 2016 对齐）全栈实现、Stitch 同步与三轮独立复核通过（0 阻断，转入待验证）

- **修改内容与原因**：响应用户「边框功能需要扩展支持常见图形」需求，经只读调研本机 BarTender 2016 R3（`11.0.3.3094`，`BtChs.dll` 与对话框资源）并按用户确认范围落地：① **Core 模型、校验与按需 v4 持久化**：在既有 `RectElement`（保留 `"rect"` 鉴别符与默认字段省略序列化）上向后兼容扩展 18 种 `ShapeKind`、5 分类 20 项工业常用预设（`ShapeLibraryCatalog`）、4 种线型（实线/虚线/点线/点划线）、1bpp 黑色实心填充及动态几何参数（圆角/斜角半径、内径比、梯形/平行四边形/十字/禁止符/角标比例、箭头长宽比与双向开关、多边形边数/星形角数 `3`~`12`、圆弧起始角/扫描角/闭合方式）；`TemplateManifest.MaxSupportedSchemaVersion` 升至 `4`（传统边框不升版，扩展形状按需 v4，`v5+` fail-closed）；`LabelValidator` 拦截非法几何参数返回 `TemplateCorrupted`；② **Rendering & ZPL**：新增 `ShapeGeometryBuilder` 与 `SkiaLabelRenderer.RenderShapeElement1bpp` 实现 18 种图形 1bpp 关抗锯齿二值渲染（`Ring`/`Prohibition` 使用 `EvenOdd` 留白，开放图形禁填，支持四向旋转）；`ZplCommandGenerator` 对实线矩形/圆角/正圆/椭圆输出原生 `^GB`/`^GC`/`^GE`，其余复杂与虚线图形输出 1bpp `^GFA`；③ **Desktop `UI-02` / `UI-08` 与 Stitch 同步**：通过 Stitch 归档 `UI-02` 形状分类下拉（`screens/bdcdc989619346ecb087bac72b4653cd`）与 `UI-08` 形状属性页（`screens/c499a86d8f714523a27a56e0c64bc52f`）；工具栏原「边框」升级为「形状 ▾」（保留 `AddRectElementBtn` 与 `T2.4-RC8` 定点放置兼容 + 5 分类 20 项弹出面板），属性窗与右侧快速检查器支持动态几何参数、线型/填充、实时 1bpp 预览、单步撤销重做与日常模式只读，未命名对象默认按「形状 N」编号并保留历史「边框 1」名称。
- **受影响文件与关联需求/测试**：`LabelElements.cs`、`ShapeLibraryCatalog.cs`、`TemplateModels.cs`、`LabelValidator.cs`、`ShapeGeometryBuilder.cs`、`SkiaLabelRenderer.cs`、`ZplCommandGenerator.cs`、`ElementPropertyService.cs`、`FieldConfigurationService.cs`、`ValidationAlertService.cs`、`MainWindow.xaml(.cs)`、`ElementPropertiesDialog.xaml(.cs)`、`ShapeSchemaAndValidationTests.cs`、`ShapeRenderingAndZplTests.cs`、`AutoLabel.Sdk.Net472Tests/Program.cs`、`ShapeLibraryDesktopTests.cs`、`CanvasObjectPlacementTests.cs`、`CONTEXT.md`、`prd.md`、`architecture.md`、`ADR-0005`、`ui-coverage.md`、`UI-02-designer.png`、`UI-08-shape-properties.png`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`、`exec-2026-12-15-t2-9.md` 及治理三件套；关联 `REQ-DES-02/03/10`、`REQ-VAL-02`、`REQ-ACC-01`、`UI-02`/`UI-08` 与 `TC-SHP-01`~`08`。
- **验证结果**：`Release` 与 `Debug` 全解决方案构建 **0 警告 0 错误**；`Core.Tests` **74/74**、`Rendering.Tests` **40/40**、`Desktop.Tests` **165/165**、`Sdk.Net472Tests` **x64 18/18 & x86 18/18**（18 形状 × 3 样式 × 4 旋转共 216 组 1bpp 位图在 `net10.0`、`net472` x64 与 x86 三端逐像素 SHA-256 完全一致）；经 **Codex 6.1 Terra（Medium）** R1/R2 整改闭环与 R3 终轮独立复核 **0 阻断通过**（22/22 SHA-256 一致）；`pwsh -NoProfile -File scripts/check-docs.ps1` **PASSED（0 issues）**。
- **未完成项**：Windows 10/11 真实交互桌面实窗核对、真实产线旧版 `.albl` 抽检、物理热敏打印机尺测与扫码（`TC-HW-01`~`05`）、两机断网、GPU 及独立整体测试 `TC-E2E-01/02` 待执行，`UI-04` 变更稿与 `UI-08` 条码/数据源页 Stitch 原图仍待补，任务未结项。

## 2026-12-15：完成 T2.4-RC8（参考 BarTender 的画布对象定点放置与自定义光标）实现、回归验证与二次独立复核（0 阻断通过，转入待验证）

- **修改内容与原因**：响应用户需求「添加对象时 光标出现变化 可以指定到画布具体位置放置 参考BT」：① 新增 `CanvasPlacementCursorFactory`，基于 WPF `DrawingVisual` + Win32 `CreateIconIndirect` 与 `SafeIconHandle` 缓存生成六类对象（文字、一维码、二维码、图片、分隔线、边框）的「十字准星 `(7,7)` 热点 + 右下角对象类型小图标」自定义光标（含异常回退 `Cursors.Cross`）；② 顶部创建工具栏六按钮保留 `Button` 类型并通过 `Tag="Active"` 呈现蓝色高亮激活态，单击画布目标位置按「视口坐标 → 视觉 mm → 减 `CalibrationOffset` → 2 位舍入 → 既有 `CanvasSnapAndEditService` 吸附（元素优先于网格）」放置对象，不静默裁剪或改写尺寸/偏移，放置优先于已有对象选择/拖动/缩放/双击属性/原位编辑，单次放置后自动退出放置态、恢复光标并选中新对象（单步撤销）；③ 支持 `Esc`、画布右键（取消放置并防误弹右键菜单且不误拦后续正常右键）、再次点击同工具、切换工具、切至日常打印模式、新建/打开/切换/关闭标签页、撤销/重做及非选文件期间窗体失焦取消，并抑制放置后紧邻连续双击误弹属性窗；图片工具在激活时先选择并校验图片文件，选择成功后再于画布定点放置。
- **受影响文件与关联需求/测试**：`src/AutoLabel.Desktop/Services/CanvasPlacementCursorFactory.cs`、`src/AutoLabel.Desktop/Services/CanvasSnapAndEditService.cs`、`src/AutoLabel.Desktop/Services/DesignerCanvasInteractionController.cs`、`src/AutoLabel.Desktop/Themes/FluentLight.xaml`、`src/AutoLabel.Desktop/MainWindow.xaml`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/CanvasObjectPlacementTests.cs` 及 5 个既有测试文件适配；关联 `REQ-DES-03`、`REQ-AUTH-02`、`UI-02`（Stitch `screens/60ae3acca3754104acb02e99357fd2c7`）、`TC-UI-16e`～`TC-UI-16h` 及 [exec-2026-12-15-t2-4-rc8.md](../testing/executions/exec-2026-12-15-t2-4-rc8.md)。
- **验证结果**：`AutoLabel.Desktop.Tests` **163 / 163 通过**（0 失败，0 跳过），`pwsh -NoProfile -File scripts/check-docs.ps1` **PASSED（0 issues）**；经 **Codex 6.1 Terra（Medium）** 首次复核检出 2 项阻断（连续双击误弹属性窗、右键菜单抑制标志清理）与 1 项文档不一致并全部整改复测后，二次独立复核 **0 阻断通过**。
- **未完成项**：Windows 10/11 真实交互桌面实窗核验（真实光标图像/热点/高 DPI/系统文件框/鼠标事件时序）及独立整体测试 `TC-E2E-01/02` 尚未执行，任务保持「待验证（未结项）」。

## 2026-12-15 复杂任务开工前确认方案

按用户要求在 AGENTS 和 workflow 第 1、2、4 节增加风险分级、方案确认及超范围暂停规则，更新治理计划与交接。无产品需求变化。[治理走查](../testing/executions/exec-2026-12-15-complexity.md)符合预期，全库检查仍有四项基线引用问题。

## 2026-12-15：完成 T2.4-RC6（窗体与视口尺寸变更时画布自适应实时缩放修复）代码修复、回归验证与二次独立复核（0 阻断通过，转入待验证）

- **修改内容与原因**：修复用户反馈的窗体尺寸变更后「适应」模式画布未同步自动缩放（滞后一帧）缺陷：① `MainWindow.RefreshDesignerCanvasZoomLayout` 在「适应」模式下改按 `DesignerCanvasScrollViewer` 真实外框可用尺寸（扣除边框/内边距与 `48 DIP` 双侧外边距防滚动条震荡）一步收敛，同时在 `ScrollChanged` 视口宽高变化与 `StateChanged`（最大化/还原）时带有限重入深度保护触发同步刷新；② 视口放大导致有效缩放倍率上升时在 `Background` 队列合并按需重绘预览位图 DPI（且 `_lastPreviewRenderDpi` 仅在成功赋值图像源后更新，闭环 `[NB1]`）；③ 完整补齐 `TC-UI-16a` 运行时 WPF STA 自动化测试（覆盖连续视口缩放无滞后无滚动条、网格与 8 手柄坐标对齐、大页面 `MinCanvasZoom` 滚动条收敛 0 震荡、预览重绘次数有界及 `100%`/`+`/`−`/滚轮/`适应` 全部入口，闭环 `[B1]`/`[B2]`）。
- **受影响文件与关联需求/测试**：`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/testing/executions/exec-2026-12-15-t2-4-rc6.md` 及治理三件套；关联 `REQ-DES-03`（`UI-02`）与 `TC-UI-16a`。
- **验证结果**：先运行 `TC-UI-16a` 精确复现 `1120×680` 宽度滞留在上一帧 `1095.3` 的失败断言；修复后隔离运行 `AutoLabel.Desktop.Tests` **156 / 156 通过**，`Core.Tests` **71/71**、`Rendering.Tests` **31/31** 通过，`Release` 与 `Debug` 构建 **0 警告 0 错误**；经 **Codex 6.1 Terra（Medium）** 二次独立复核 **0 项阻断通过**（SHA-256 4/4 一致）；`pwsh -NoProfile -File scripts/check-docs.ps1` **PASSED（0 issues）**。
- **未完成项**：Windows 10/11 实窗拖拽窗体边框、系统最大化/还原及真实硬件键盘 `Ctrl+滚轮` 操作待人工核验；物理打印扫码与独立整体测试 `TC-E2E-01/02` 待执行，任务未结项。

## 2026-12-15：补充二维条码编码默认值需求与测试

- 为 T2.8-RC1 更新 PRD、架构、任务计划和 TC-BC-09～12 及追溯，明确新建默认值、旧模板兼容和 QR 模式规则。文档结构检查通过；产品实现与验证已委派、结果未返回，独立复核未执行，Stitch 证据待补。

## 2026-12-15：明确二维条码默认编码的兼容边界

- 拆解采用新建对象默认 ISO-8859-1，保留历史模板语义及 QR 非二进制模式联动；无法表示字符沿用现有拦截，避免影响已有数据。计划与需求文档委派中，实施与验证尚未开始；详见任务流水。

## 2026-12-15：登记二维条码默认编码需求

- 用户确认支持文本编码设置的二维条码默认使用 ISO-8859-1；涉及 REQ-DES-02、REQ-VAL-02 与 TC-BC-02/03 等，具体任务、兼容性和回归范围待拆解。
- 已登记现状与基线；相关渲染测试 31 项及文档结构检查通过，均为修改前基线。需求正文、实现、新需求测试与复核尚未完成，证据及指纹见任务流水。

## 2026-12-15：修复设计器实时预览因同画布异常元素导致新增文字与条码不显示的冻结缺陷

- **修改内容与原因**：用户实窗反馈「新增的文字有内容不显示、条码也是」。排查根因：① `MainWindow.RefreshLivePreview` 经 `BatchDataExpander.Expand` 解析元素内容时固定采用 `strict: true`，当模板内任意元素存在临时未完成的数据类型/字符筛选/长度/对象引用异常时即抛出 `AutoLabelException` 并中断整张画布渲染，导致 `DesignerCanvasImage.Source` 停留在旧位图，后续新增或修改的文字/条码仅更新蓝框而无内容；② `SkiaLabelRenderer.DrawBarcode` 在 `RenderMode.Preview` 下若任意条码绑定空字段或数据暂不符合码制规范即抛出 `BarcodeDataInvalid` 中断整页渲染；③ 设计模式 `BuildCurrentPlan` 在流水号存在历史进度且命中重置条件时未附带预览确认。修复方案：在 `PrintExecutionPlan` 增加 `LenientElementResolution`（默认 `false` 保持打印与 SDK 严格 fail-closed，仅实时预览启用宽松解析）；在 `RenderOptions` 增加 `ThrowOnBarcodeDataInvalid`（默认 `true`，仅实时预览设为 `false` 并在异常条码区域绘制占位提示，不阻塞其他元素渲染）；补全设计模式流水号预览确认；新增回归测试验证异常兄弟元素下新增文字与条码正常显示且严格打印路径仍 fail-closed。
- **受影响文件与关联测试**：`src/AutoLabel.Core/Batch/BatchModels.cs`、`src/AutoLabel.Core/Batch/BatchDataExpander.cs`、`src/AutoLabel.Rendering/SkiaLabelRenderer.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`（新增 `DesignerLivePreview_DoesNotFreezeOnInvalidSiblingElement_NewlyAddedTextAndBarcodeRender_WhileStrictPrintRemainsFailClosed`）。
- **验证结果**：`AutoLabel.Core.Tests` **71/71**、`AutoLabel.Rendering.Tests` **31/31**、`AutoLabel.Desktop.Tests` **153/153** 全部通过；`AutoLabel.Desktop` `Release` 与 `Debug` 构建均 **0 警告 0 错误**。
- **未完成项**：待用户在桌面实窗复测确认（如实窗仍有其他复现路径，需结合具体模板内容进一步定位）。

## 2026-12-15 方式 C 独立委派与文件交接

按用户选择减少重复上下文。AGENTS 与 workflow §2–4 明确按角色读取、独立委派、文件写入范围和简短回报，快照只启动一项。关联 task-plan 末节治理场景，无产品需求或案例变更。[主线自检](../testing/executions/exec-2026-12-15-delegation.md)及文档结构检查通过。本次按用户要求停止后续委派，未执行独立复核和完整链路测试，产品遗留不变。

## 2026-12-15 方式 C 本次改由主线处理

按用户追加指令停止实施委派，主线接手规则与验证，未改变后续任务模型分工。待检查。

## 2026-12-15 方式 C 委派治理启动

按用户选择追加治理计划及验证场景，登记单任务快照。基线文档检查通过，待实施与独立复核，无产品需求变更。

## 2026-12-15：完成 T2.4-RC6（窗体与视口尺寸变更时画布自适应实时缩放修复）复现定位、Terra 拆解与开发前案例同步（进行中）

- **修改内容与原因**：响应用户实窗反馈「窗体尺寸变更，画布需要跟着自动缩放」，经只读 WPF STA 布局探针精确复现 `RefreshDesignerCanvasZoomLayout` 在 `SizeChanged` 期间读取滞后一帧的 `ScrollViewer.ViewportWidth/ViewportHeight` 且 `ScrollChanged` 未响应视口尺寸变化导致画布宽高卡在上一帧的问题；由 Codex 6.1 Terra（Medium）完成 `T2.4-RC6` 拆解，在实施前同步 `REQ-DES-03`、`UI-02` 任务映射、`TC-UI-16a` 测试案例、追溯矩阵及操作手册草稿。
- **受影响文件**：`docs/design/prd.md`、`docs/design/ui-coverage.md`、`docs/governance/task-plan.md`、`docs/testing/test-cases.md`、`docs/testing/traceability.md`、`docs/delivery/user-manual.md`、`docs/testing/executions/exec-2026-12-15-t2-4-rc6-doc-sync.md` 及治理三件套。
- **验证结果**：已保存修复前 STA 探针失败输出与基线 SHA-256；待执行 `pwsh -NoProfile -File scripts/check-docs.ps1` 检查文档结构。
- **未完成项**：待 Gemini 4 Neon（Medium）完成失败回归单测、代码修复与全量测试，并经 Codex 6.1 Terra（Medium）独立复核。

## 2026-12-15：完成 T2.1-RC2（方案 B：启动默认进入模板设计模式及双模式免密切换）代码落地、多目标全量回归与二次独立复核（0 阻断通过，转入待验证）

- **修改内容与原因**：按已确认的 `REQ-AUTH-01/02` 方案 B 完成实现与复核闭环：① `MainWindow` 启动默认直接进入「模板设计模式」，右上角「返回日常打印 ↔ 进入设计模式」免密一键双向切换（去除「已解锁 / 免登录 / 需密码」字样，保留日常模式只读防误触与未保存修改先保存后打印门禁，以及设计模式内存试打语义）；② 删除 `PasswordDialog.xaml(.cs)` 与 `App.xaml.cs` `--reset-design-password` 命令行分支；③ `LocalAppConfigService` 移除密码哈希生成与校验 API，兼容读取含历史密码字段的旧 `config.json` 并完整保留打印机绑定与最近模板（损坏配置仍 fail-closed 脱敏报错）；④ 落地 `TC-UI-01a`、`TC-UI-02a`、`TC-UI-09a` 并迁移全部 15 份相关测试文件（含闭环首轮复核 `[B1]` 隔离 `ArtifactsPath` 仓库根解析与 `[B2]` 多列/校验日常打印测试显式切入日常模式）。
- **受影响文件与关联需求/测试**：删除 `src/AutoLabel.Desktop/Views/PasswordDialog.xaml(.cs)`；修改 `LocalAppConfigService.cs`、`App.xaml.cs`、`MainWindow.xaml(.cs)`、`LocalAppConfigServiceTests.cs`、`BtwXmlMigrationAnalyzerTests.cs` 及 13 份 `AutoLabel.Desktop.Tests` 测试文件；更新 `docs/testing/executions/exec-2026-12-15-t2-1-rc2.md` 及治理三件套；关联 `REQ-AUTH-01`、`REQ-AUTH-02`、`REQ-FILE-03` 与 `TC-UI-01a`、`TC-UI-02a`、`TC-UI-09a`。
- **验证结果**：`Release` 与 `Debug` 全解决方案构建 **0 警告 0 错误**；标准与隔离输出目录下 `Core.Tests` **71/71**、`Rendering.Tests` **31/31**、`Desktop.Tests` **151/151**、`Sdk.Net472Tests` **x64 16/16 & x86 16/16** 全部通过；经 **Codex 6.1 Terra（Medium）** 二次独立复核 **0 阻断通过**（SHA-256 21/21 一致，并按 `[NB-R2-1]` 补登两份只读 BTXML 样本 SHA-256 基准）；`pwsh -NoProfile -File scripts/check-docs.ps1` **PASSED（0 issues）**。
- **未完成项**：Windows 10/11 真实交互桌面实窗核对、物理热敏打印机尺测与扫码枪实扫（`TC-HW-01`~`05`）、两机断网/GPU、独立整体 `TC-E2E-01/02` 及 `UI-04`/`UI-08` Stitch 设计稿回补待执行，任务未结项。

## 2026-12-15：完成 T2.1-RC2（方案 B：启动默认进入模板设计模式及双模式免密切换）需求、Stitch UI-01 与测试基线同步（进行中）

- **修改内容与原因**：经用户明确确认采用「方案 B」修订 `REQ-AUTH-01`/`REQ-AUTH-02`（软件启动默认直接进入「模板设计模式」，取消设计模式密码，保留「模板设计模式 ↔ 日常打印模式」免密一键切换，兼容读取含历史密码字段的 `config.json`），由 Codex 6.1 Terra（Medium）完成任务拆解（`T2.1-RC2`），并在开发实施前同步需求、架构、Stitch `UI-01`（去除锁图标与「需密码」字样，`screens/4fb3a4f0af5b4cea9c28e9443f206f19`）、任务计划、测试案例（`TC-UI-01/02/09` 标注废弃替代并新增 `TC-UI-01a/02a/09a`）、追溯矩阵及两份交付手册草稿。
- **受影响文件**：`docs/design/prd.md`、`docs/design/architecture.md`、`docs/design/ui/UI-01-daily-print.png`、`docs/design/ui-coverage.md`、`docs/governance/task-plan.md`、`docs/testing/test-cases.md`、`docs/testing/traceability.md`、`docs/delivery/user-manual.md`、`docs/delivery/deployment-and-migration.md`、`docs/testing/executions/exec-2026-12-15-t2-1-rc2-doc-sync.md` 及治理三件套。
- **验证结果**：待执行 `pwsh -NoProfile -File scripts/check-docs.ps1` 核验开发前文档结构；产品代码与自动化测试尚未执行。
- **未完成项**：待 Gemini 4 Neon（Medium）完成代码与全量测试实施，并经 Codex 6.1 Terra（Medium）独立复核。

## 2026-12-15：完成 T2.7-RC4 数据源管理入口文案一致性修正、Stitch UI-02 同步与二次独立复核（0 阻断通过，转入待验证）

- **修改内容与原因**：响应用户实窗截图指令，收口 `CONTEXT.md`「数据源 / 共享数据源」统一术语（登记为 `T2.7-RC4`）：① 通过 Stitch MCP（`projects/958565078278369753` + `assets/d1383cc39e114a84b304d636321230ab`）生成并归档 `UI-02` 同步稿 `screens/021a8ee552be464ba1386a5962243be9`；② 将 `MainWindow.xaml` 主操作栏按钮 `FieldManagerBtn` 文案由「字段管理」改为「数据源管理」、悬停提示由「管理命名字段、日期时间与流水号规则」改为「管理共享数据源、日期/时间与流水号规则」；③ 将 `ElementPropertiesDialog.xaml.cs` 两处兼容与流水号规则提示中的「字段管理」统一改为「数据源管理」；④ 按先复现失败断言再修改原则新增 3 项 WPF STA 运行时测试（含首轮复核 `[NB1]` 补充的 `FieldManagerBtn` 点击事件链路与写回断言），并对齐 `user-manual.md` 与 `ui-coverage.md` 关于 `UI-02` Stitch 回补状态表述（闭环 `[B1]`）。
- **受影响文件与关联需求/测试**：`src/AutoLabel.Desktop/MainWindow.xaml`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml.cs`、`tests/AutoLabel.Desktop.Tests/FieldConfigurationTests.cs`、`docs/design/ui/UI-02-designer.png`、`docs/design/ui-coverage.md`、`docs/governance/task-plan.md`、`docs/testing/test-cases.md`、`docs/testing/traceability.md`、`docs/delivery/user-manual.md`、`docs/testing/executions/exec-2026-12-15-t2-7-rc4-doc-sync.md`、`docs/testing/executions/exec-2026-12-15-t2-7-rc4.md` 及治理三件套；关联 `REQ-DES-03`、`REQ-DES-04`、`REQ-DES-08` 与 `TC-UI-19a`、`TC-DS-13`、`TC-UI-20`。
- **验证结果**：先运行新增 3 项 STA 断言确认全部精准复现失败；修改后隔离全量 `AutoLabel.Desktop.Tests` **151 / 151 通过**，本机标准 `Release` 与 `Debug` 构建均 **0 警告 0 错误**；经 **Codex 6.1 Terra（Medium）** 二次独立复核 **0 阻断、0 非阻断通过**（SHA-256 6/6 一致）；`pwsh -NoProfile -File scripts/check-docs.ps1` **PASSED（0 issues）**。
- **未完成项**：Windows 10/11 真实交互桌面悬停、点击 `ShowDialog()` 实窗及 Stitch 窄视口折行对照待人工核验；`UI-04` 近期变更稿与 `UI-08` 原图待 Stitch 回补；独立整体 `TC-E2E-01/02` 与项目级硬件打印扫码待执行，任务未结项。

## 2026-12-14：完成 T2.8 本机 BT 比对修复（BT-1~BT-4）Codex 6.1 Terra 独立复核（0 阻断通过，转入待验证）

- **修改内容与原因**：Codex 6.1 Terra（Medium）完成 T2.8 本机 BarTender 2016 R3 实测比对修复（`BT-1`~`BT-4`）的独立复核，结论为 **0 阻断通过**（SHA-256 7/7 一致，全套自动化测试与 `check-docs.ps1` 独立复跑通过），如实登记非阻断测试覆盖细化建议 `BT-R1-NB1` 并按顺序回写 `status-now.md`、`task-status.md`、`changelog.md` 与 `exec-2026-12-14-t2-8.md`。
- **验证结果**：`Core.Tests` 71/71、`Rendering.Tests` 31/31、`Desktop.Tests` 148/148、`Sdk.Net472Tests` x64 16/16 & x86 16/16、`scripts/check-docs.ps1` PASSED（0 issues，51 files）。
- **未完成项**：`BT-R1-NB1` 两项细化组合单测待补、`UI-08` Stitch 原图待补、交互式实窗人工核对、真实热敏打印机尺测与扫码枪实扫（`TC-HW-01`~`04`）及独立整体 `TC-E2E-01/02` 待执行，任务未结项。

## 2026-12-14：完成 T2.8 本机 BarTender 2016 R3 实图与截图比对差异（BT-1~BT-4）对齐修复（待复核）

- **修改内容与原因**：通过本机 BarTender 2016 R3（`11.0.3.3094`）`Seagull.BarTender.Print.Engine` 导出 `Y00486_61.btw` 只读副本 300 DPI 实图、解析 `BtChs.dll` 原生对话框并对比 `ElementPropertiesDialog` 真实渲染截图，由 Gemini 4 Neon（Medium）复现修复 4 项差异：① `BT-1` 消除纯 7-bit ASCII 与 `ISO-8859-1` 下多余的 `ECI 000026` 注入，使同款 Data Matrix 恢复与 BT 完全一致的 `32×32`（`]d1`，首码字 `0xE6`）、`Macro 05/06` 首码字恢复标准 `0xEC`/`0xED`、ISO-15434 QR 恢复 `21×21`（`]Q1`）；② `BT-2` 修复 `尺寸(X)` `+` 按钮因全局 `Padding` 被裁切成 `-` 的视觉缺陷；③ `BT-3` 对齐 BT `尺寸` 标题、`0.40` 两位小数格式、QR 模型 `2`、2D 禁用 `高度(H)` 留空及 `630px` 零滚动条高度；④ `BT-4` 对齐 GS1 `可读性` 圆括号默认勾选及取消勾选剥离括号。
- **受影响文件**：`ZXingBarcodeEncoder.cs`、`ElementPropertiesDialog.xaml(.cs)`、`MainWindow.xaml.cs`、`BarcodeBartenderAlignmentTests.cs`、`BarcodePropertiesAndResizeUiTests.cs`、`ADR-0004`、`exec-2026-12-14-t2-8.md` 及治理三件套。
- **验证结果**：Release 构建 0 警告 0 错误；`Core.Tests` 71/71、`Rendering.Tests` 31/31、`Desktop.Tests` 148/148、`Sdk.Net472Tests` x64/x86 各 16/16 全通过；二次离屏截图与 `check-docs.ps1` 核验通过。
- **未完成项**：待 Codex 6.1 Terra（Medium）独立复核；`UI-08` Stitch 原图缺失（本次授权跳过）；交互式实窗与物理热敏打印机扫码待验。

## 2026-12-14：完成 T2.8 终轮独立复核（0 阻断通过，转入待验证）

- **修改内容与原因**：记录独立 Gemini 4 Carbon（Medium）终轮复核结论（0 阻断、0 新检出问题；首轮 `B1`~`B4`、`NB1`~`NB3` 与二次复核 `R2-B1`、`NB-R2-1` 全部核验闭环，18/18 文件 SHA-256 逐字一致），按强制顺序回写 `status-now.md`、`task-status.md`、`changelog.md` 与 `exec-2026-12-14-t2-8.md`。
- **验证结果**：独立复核复跑 Release 全量构建 0 警告 0 错误、`Core.Tests` 71/71、`Rendering.Tests` 29/29、`Desktop.Tests` 147/147、`Sdk.Net472Tests` x64 16/16 & x86 16/16 全通过；`pwsh -NoProfile -File scripts/check-docs.ps1` PASSED（0 issues，51 files）。
- **未完成项**：`UI-08` Stitch 原图缺失（本次授权跳过）；Windows 10/11 实窗与本机 BarTender 2016 交互对照、真实打印机尺测与扫码枪实扫（`TC-HW-01`~`04`）、两机断网、GPU 及独立整体测试 `TC-E2E-01/02` 待执行，任务未结项。

## 2026-12-14：完成 T2.8 二次独立复核 `R2-B1` 与 `NB-R2-1` 闭环整改与全量复测（待终轮复核）

- **修改内容与原因**：由 Gemini 4 Neon（Medium）先补齐失败回归断言确认复现，再最小修复 `R2-B1`（`ElementPropertiesDialog.CommitBarcodeDetailsLive` 仅在提交前后均为 QR `Binary` 模式时读取 `DlgQrEncodingCombo`，杜绝非二进制固定展示值反向覆盖已存编码）与 `NB-R2-1`（`ZplCommandGenerator` 一维 `90°/270°` 旋转取 `BarcodeLayoutCalculator.GetLocalBarHeightMm` 局部条高点数）。
- **受影响文件**：`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml.cs`、`src/AutoLabel.Printing/Backends/ZplCommandGenerator.cs`、`tests/AutoLabel.Desktop.Tests/BarcodePropertiesAndResizeUiTests.cs`、`docs/testing/executions/exec-2026-12-14-t2-8.md` 及治理三件套。
- **验证结果**：Release 构建 0 警告 0 错误；`Core.Tests` 71/71、`Rendering.Tests` 29/29、`Desktop.Tests` 147/147、`Sdk.Net472Tests` x64/x86 各 16/16 全通过；`scripts/check-docs.ps1` PASSED（0 issues）。
- **未完成项**：待终轮独立复核；`UI-08` Stitch 原图缺失（本次授权跳过）；Windows 10/11 实窗与实机/整体测试待执行。

## 2026-12-14：登记 T2.8 二次独立复核 `R2-B1` 残余问题并同步用户手册旋转说明（需整改）

- **修改内容与原因**：独立 Gemini 4 Carbon（Medium）完成 T2.8 二次复核，确认首轮 `B1`~`B3`、`NB1`~`NB3` 及 `B4` 跨页/主窗联动全部闭环，检出残余阻断 `R2-B1`（QR 从非二进制模式切入二进制模式时读取禁用态编码下拉展示值覆盖 `bc.TextEncoding`）与非阻断 `NB-R2-1`（`ZplCommandGenerator` 一维旋转局部条高）；同步在 `docs/delivery/user-manual.md` 旋转宽高交换说明补入「条码」字样，并移交 Gemini 4 Neon（Medium）完成最小复现修复。
- **关联证据**：[exec-2026-12-14-t2-8.md](../testing/executions/exec-2026-12-14-t2-8.md) 第 8 节。

## 2026-12-14：完成 T2.8 首轮独立复核 B1~B4 与 NB1~NB3 整改与全量复测（待二次复核）

- **修改内容与原因**：由 Gemini 4 Neon（Medium）先补充复现失败的回归用例，再逐项完成首轮复核全部 4 项阻断与 3 项非阻断优化：① `EncodeDataMatrix` 补齐 `CHARACTER_SET` 传递并新增 4 字符集正反例回读；② `BarcodeLayoutCalculator`/`ElementPropertyService`/`ElementPropertiesDialog`/`MainWindow` 统一 `90°/270°` 旋转轴向交换、对侧锚点保持与单步撤销；③ `SkiaLabelRenderer` 修复 ITF-14 矩形保护框整体定位防左边框负偏移裁切；④ 修复属性窗位置页跨页同步、主界面右侧快速栏 1D↔2D 外框联动及 QR 自动模式 UTF-8 无污染；⑤ 补齐 HRI CJK 字体回退、11 枚举 `Enum.IsDefined` 校验与默认值 JSON 省略。
- **受影响文件**：`LabelElements.cs`、`LabelValidator.cs`、`ZXingBarcodeEncoder.cs`、`BarcodeLayoutCalculator.cs`、`SkiaLabelRenderer.cs`、`ElementPropertyService.cs`、`ElementPropertiesDialog.xaml.cs`、`MainWindow.xaml.cs` 及 `Core.Tests`/`Rendering.Tests`/`Desktop.Tests`、`exec-2026-12-14-t2-8.md` 与治理三件套。
- **验证结果**：Release 构建 0 警告 0 错误；`Core.Tests` 71/71、`Rendering.Tests` 29/29、`Desktop.Tests` 147/147、`Sdk.Net472Tests` x64/x86 各 16/16 全通过；`scripts/check-docs.ps1` PASSED（0 issues）。
- **未完成项**：待二次独立复核；`UI-08` Stitch 原图缺失（本次授权跳过）；Windows 10/11 实窗与实机/整体测试待执行。

## 2026-12-14：登记 T2.8 首轮独立复核问题并启动整改（需整改）

- **修改内容与原因**：独立 Gemini 4 Carbon（Medium）完成 T2.8 首轮复核（因 Terra 额度受限至 18:21 按预授权替代），检出 4 项阻断（B1 Data Matrix 缺少 `CHARACTER_SET` 提示、B2 90°/270° 旋转条码外框与缩放轴向未交换、B3 ITF-14 矩形保护框左边框负偏移裁切、B4 属性窗位置页/主窗右侧栏同步与 QR 自动模式编码污染）及 NB1~NB4。已按规范更新现状、任务状态与执行记录第 6 节，移交 Gemini 4 Neon（Medium）执行复现整改。
- **关联证据**：[exec-2026-12-14-t2-8.md](../testing/executions/exec-2026-12-14-t2-8.md)。

## 2026-12-14：完成 T2.8 条码与二维码 BarTender 2016 对齐开发实现、手册草稿同步与全量回归（待复核）

- **修改内容与原因**：按 [ADR-0004](../design/adr/ADR-0004-barcode-bartender-alignment.md) 与用户确认的本机 BarTender 2016 R3 对齐方案，由 Gemini 4 Neon（Medium）完成：① `BarcodeElement` 扩展 `尺寸(X)`、宽窄比、12 码制特殊选项与可读性扩展属性及 Schema `v3` 按需升版；② 引入 `System.Text.Encoding.CodePages`（`5.0.0`）实现跨 `net472`（x86/x64）与 `net10.0` 一致的 `UTF-8/GB2312/Shift-JIS/ISO-8859-1` 无损编码校验，完成 QR 版本/模型2/掩码/开始模式/纠错 L~H、Data Matrix 形状/固定尺寸/Macro 05·06·GS1、PDF417 纠错/行列/行高/截短、Code 128 强制代码集 A/B/C、Code 39 Full ASCII 与 Mod 43、ITF-14 保护框、EAN/UPC 检验位严格核验与延伸防护条、1bpp 像素对齐渲染及 ZPL 指令参数同步；③ `ElementPropertiesDialog`（`UI-08`）条形码拆分为「符号体系和大小」与「可读性」双页（完整保留既有转换弹窗与 33 项 ASCII 控制符菜单），支持画布拖拽缩放与 `尺寸(X)`/`高度(H)` 双向换算及单步撤销，并同步 `user-manual.md` 草稿。
- **受影响文件**：`src/AutoLabel.Core/Models/LabelElements.cs`、`TemplateModels.cs`、`src/AutoLabel.Core/Validation/LabelValidator.cs`、`src/AutoLabel.Rendering/AutoLabel.Rendering.csproj`、`ZXingBarcodeEncoder.cs`、`BarcodeLayoutCalculator.cs`、`SkiaLabelRenderer.cs`、`src/AutoLabel.Printing/Backends/ZplCommandGenerator.cs`、`src/AutoLabel.Desktop/Services/ElementPropertyService.cs`、`DesignerCanvasInteractionController.cs`、`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml(.cs)`、`MainWindow.xaml.cs`、4 个测试工程、`docs/delivery/user-manual.md`、`docs/testing/executions/exec-2026-12-14-t2-8.md` 及治理三件套。
- **关联需求与测试**：`REQ-DES-02/03/04`、`REQ-VAL-02/03`、`REQ-SDK-01`、`REQ-ACC-01`；`TC-BC-01`~`08` 及全量回归。
- **验证结果**：Release 全量构建 0 警告 0 错误；`Core.Tests` 66/66、`Rendering.Tests` 26/26、`Desktop.Tests` 145/145、`Sdk.Net472Tests` x64 16/16 & x86 16/16 全通过；`scripts/check-docs.ps1` 检查通过（0 issues）。证据：[exec-2026-12-14-t2-8.md](../testing/executions/exec-2026-12-14-t2-8.md)。
- **未完成项**：待独立复核；`UI-08` Stitch 原图缺失（本次授权跳过）；Windows 10/11 实窗、实机打标扫码（`TC-HW-01`~`04`）与独立整体 `TC-E2E-01/02` 未执行，任务未结项。

## 2026-12-14：T2.8 条码与二维码 BarTender 2016 对齐开发前需求、架构与测试基线同步

- **修改内容与原因**：对照本机 BarTender 2016 R3（`11.0.3.3094`）规格与用户确认的 12 种基线码制对齐范围（含上线前免除旧 `.albl` 像素零漂移包袱及本次跳过 Stitch 授权），在实施前更新术语表、PRD、架构说明、新增 [ADR-0004](../design/adr/ADR-0004-barcode-bartender-alignment.md)、UI 覆盖清单、任务计划（`T2.8-a/b/c`）、测试案例（`TC-BC-01`~`08`）与双向追溯矩阵。16:59 优先委派 Codex 6.1 Terra（Medium）拆解提示额度受限（至 18:21），按预授权由 Gemini 4 Carbon（Medium）完成本次拆解。
- **受影响文档**：`CONTEXT.md`、`docs/design/prd.md`、`docs/design/architecture.md`、`docs/design/adr/ADR-0004-barcode-bartender-alignment.md`、`docs/design/ui-coverage.md`、`docs/governance/task-plan.md`、`docs/testing/test-cases.md`、`docs/testing/traceability.md`、`docs/testing/executions/exec-2026-12-14-t2-8-doc-sync.md` 及治理三件套。
- **关联需求与测试**：`REQ-DES-02/03/04`、`REQ-VAL-02/03`、`REQ-SDK-01`、`REQ-ACC-01`；`TC-BC-01`~`08`（待开发后执行）。
- **验证结果**：`pwsh -NoProfile -File scripts/check-docs.ps1` 结构与双向追溯检查通过（0 issues）；本轮未改动产品代码，产品案例尚未执行。
- **未完成项**：待委派 Gemini 4 Neon（Medium）完成 `T2.8-a/b` 开发与测试、同步 `user-manual.md` 草稿、执行独立复核及实窗/实机验证；`UI-08` Stitch 原图待后续回补。

## 2026-12-14：前后缀弹窗与固定值接入 BarTender 完整 33 项 ASCII 控制字符菜单

- **修改内容与原因**：对照 BarTender「前缀后缀」弹窗，在「前缀和后缀」弹出对话框中将前缀/后缀改为上下分行并在右侧增设 `▸` 控制字符插入按钮，完整支持 33 项标准 ASCII 控制字符（`NUL`~`US`、`DEL`，按 BT 分组，兼容 `«HT»`/`«TAB»`），同时扩展 `FormatVisibleControlChars` / `ParseVisibleControlChars` 编解码与摘要可见化，并与固定值 `Ω` 按钮共用同一完整菜单。
- **受影响文件**：`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml`、`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml.cs`。
- **验证结果**：Release 与 Debug 全量重编 0 警告 0 错误，待实窗核对与回归复测。

## 2026-12-14：转换页签「编辑」交互改为 BarTender 风格模态弹出对话框

- **修改内容与原因**：按用户实窗反馈，将 `ElementPropertiesDialog` 转换页签点击各行「编辑」按钮时的内联展开卡片改为居中模态弹出对话框（支持 Esc 关闭、确定提交与弹窗内校验报错，关闭后自动同步摘要）。
- **受影响文件**：`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml`、`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml.cs`。
- **验证结果**：Release 与 Debug 全量重编 0 警告 0 错误，正复跑 `AutoLabel.Desktop.Tests` 全量回归（UI 交互微调待实窗核对与后续复核）。

## 2026-12-14：完成 T2.7-RC3 终轮独立复核（代码与自动化通过，转入待验证）

- **修改内容与原因**：记录 Gemini 4 Carbon（Medium）终轮独立复核结论（0 阻断；`R2-B1` 磁盘原子重置闭环及 `NB-R2-1~3` 全部核验通过），按强制回写顺序更新 `status-now.md`、`task-status.md`、`changelog.md` 与 `exec-2026-12-14-t2-7-rc3.md`。
- **验证结果**：独立复核隔离复跑 `AutoLabel.Desktop.Tests` 143/143、前序回归 `Core.Tests` 50/50、`Rendering.Tests` 19/19、`Sdk.Net472Tests` x64/x86 各 14/14；`scripts/check-docs.ps1` PASSED（0 issues）。
- **未完成项**：Windows 10/11 实窗、真实旧版 v1 独立复验与真实旧版 v2 样本（缺样）、真实设备与扫码、两机断网、GPU、整体 `TC-E2E-01/02`、交付手册同步与 UI-08 Stitch 原图（本次授权跳过）均未完成，任务未结项。

## 2026-12-14：完成 T2.7-RC3 二次独立复核 `R2-B1` 闭环整改与复测（待终轮复核）

- **修改内容与原因**：针对二次独立复核检出的 `R2-B1`（「立即重置进度」仅清内存未原子落盘）与 `NB-R2-1~3`，在 `MainWindow.ResetSerialProgressForField` 实现跨进程锁内 `TemplateId` 校验与 `SaveRuntimeStateAtomicAsync` 原子持久化重置，同步收口多列预览 `Step<=0` 防除零、UI-04 预览 RC3 规则保留与共享菜单 `SystemClock` 自动切换，并新增磁盘覆盖保存/另存为/重开端到端回归测试。
- **验证结果**：`Core.Tests` 50/50、`Rendering.Tests` 19/19、`Desktop.Tests` 143/143（隔离 `C:\Temp\al-rc3`）、`Sdk.Net472Tests` x64 14/14 & x86 14/14 全通过，更新 SHA-256 指纹见 `docs/testing/executions/exec-2026-12-14-t2-7-rc3.md`。
- **未完成项**：待终轮独立复核；UI-08 Stitch 原图缺失（用户仅本次授权跳过）；实窗、真实旧版 v1/v2、实机、整体 `TC-E2E-01/02` 与交付手册同步未完成，任务未结项。

## 2026-12-14：完成 T2.7-RC3 首轮独立复核 5 项阻断整改与全量复测（待二次复核）

- **修改内容与原因**：针对 Gemini 4 Carbon（Medium）首轮独立复核检出的 B1~B5 阻断项与 NB3 边界，逐项完成整改：桌面端保存/工作台/多列预览接入步长与按日按月重置并保留 `LastUsedDateLocal`；共享变量 `FixedLength` 改为只读兼容提示不静默升版 v3；`SerialRule.Step` 改为可空 `int?` 默认不落盘且显式 `<=0` fail-closed；统一转换执行顺序、补齐序列化「立即重置进度」并同步 `prd.md`/`architecture.md`/`ADR-0003`/`test-cases.md`；拦截序列化与系统时钟叠加并回滚失败字段写入。
- **验证结果**：`Core.Tests` 50/50（0 警告）、`Rendering.Tests` 19/19、`Desktop.Tests` 142/142（0 警告，隔离 `C:\Templ-rc3`）、`Sdk.Net472Tests` x64 14/14 & x86 14/14 全通过，含 B1~B5 专项回归与 SHA-256 指纹（见 `docs/testing/executions/exec-2026-12-14-t2-7-rc3.md`）。
- **未完成项**：待二次独立复核；UI-08 Stitch 原图缺失（用户仅本次授权跳过）；实窗、真实旧版 v1/v2、实机、整体 `TC-E2E-01/02` 与交付手册同步未完成，任务未结项。

## 2026-12-14：完成 T2.7-RC3 三页签与 P1 转换实现及自动化回归（待复核）

- **修改内容与原因**：按本机 BarTender 2016 R3 实测结论与 T2.7-RC3 拆解计划，由 Gemini 4 Neon（Medium）完成 Core Schema v3 按需升版与三阶段求值流水线、Printing 序列化日历重置落盘及 Desktop 属性窗 BT 风格三页签重构（文本/日期/时间/数字 + 动态偏移行 + 摘要列表 + 抑制/字符筛选器/截短/字符数与补齐/序列化/搜索替换仅首次/前后缀）。
- **受影响文件**：`src/AutoLabel.Core/Models/LabelElements.cs`、`TemplateModels.cs`、`src/AutoLabel.Core/Batch/SegmentValueResolver.cs`、`BatchDataExpander.cs`、`src/AutoLabel.Core/Validation/LabelValidator.cs`、`src/AutoLabel.Printing/PrintPipeline.cs`、`src/AutoLabel.Desktop/Services/FieldConfigurationService.cs`、`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml(.cs)`、`tests/AutoLabel.Core.Tests/`、`tests/AutoLabel.Desktop.Tests/`、`docs/testing/executions/exec-2026-12-14-t2-7-rc3.md` 及状态文档。
- **关联需求与测试**：`REQ-DES-04/05/06/07/08/09`、`REQ-VAL-02`、`REQ-FILE-01/04`、`REQ-PRT-02/03`、`REQ-SDK-03`；`TC-DS-09`~`16` 及既有回归。
- **验证结果**：隔离 Release 构建 0 警告 0 错误；`Core.Tests` 49/49、`Rendering.Tests` 19/19、`Desktop.Tests` 141/141、`Sdk.Net472Tests` x64 14/14 & x86 14/14 全通过（见 `docs/testing/executions/exec-2026-12-14-t2-7-rc3.md`）。
- **未完成项**：待 Codex 6.1 Terra（Medium）独立复核；UI-08 Stitch 原图缺失（用户仅本次授权跳过）；Windows 10/11 实窗、真实旧版 v1 独立复验与真实旧版 v2 样本、实机与整体 `TC-E2E-01/02`、交付手册同步均未完成，任务未结项。

## 2026-12-14：T2.7-RC3 开发前需求与拆解

根据用户确认的本机 BarTender 2016 R3 P1 结论，更新术语、PRD、架构、ADR、UI 覆盖、任务计划及双向测试追溯；登记 v1/v2 和 RC2 迁移、流水号与 SDK 边界以及本次 Stitch 例外。关联 REQ-DES-04~09、REQ-FILE-01/04、REQ-PRT-02/03、REQ-VAL-02、REQ-SDK-03 与 TC-DS-09~16。文档检查及基线见 [执行记录](../testing/executions/exec-2026-12-14-t2-7-rc3-doc-sync.md)；产品案例、独立复核、整体测试、真实旧 v2 和手册随实现同步均未完成，待定细节须确认。

## 2026-12-14：完成字段名整改独立复核

二次复核未发现字段名整改的新阻断缺陷，定向复测 1/1；旧 v1 运行证据未独立复验，真实旧 v2、实窗及整体测试仍待验证，T2.7-RC2 未结项。

## 2026-12-14：发起字段名兼容整改复核

二次独立复核已委派，结果未返回；真实旧版 v2 和整体测试仍待验证。

## 2026-12-14：T2.7-RC2 独立复核整改（修复历史独立 SdkFieldName 覆盖并修正旧版样本兼容口径）

- **修改内容及原因**：响应 Codex 6.1 Terra（Medium）首轮独立复核意见：① 先新增复现测试确认 `ElementPropertiesDialog.CommitFieldProperties` 在仅修改必填勾选时将历史模板独立 `SdkFieldName`（`"PN"`）覆盖为显示名（`"产品编号 (PN)"`），再最小修复为仅在显示名实际变更时同步 `SdkFieldName`，保留历史独立 `SdkFieldName` 且正常改名仍按 `REQ-DES-04`/`REQ-SDK-03` 自动同步；② 核查工作区真实旧版 `.albl` 样本：用 3 份 2026-12-12 真实旧版 v1 `.albl` 隔离副本验证读写重开、SDK 默认回退与流水号进度保持（原件只读未改动），确认工作区无真实旧版生成的 v2 `.albl` 样本，修正执行记录与现状中过度宣称的旧版兼容结论，将真实旧版 v2 兼容明确保留为未验证。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml.cs`、`tests/AutoLabel.Desktop.Tests/DataSourceSubstringUiAndPipelineTests.cs`、`docs/testing/executions/exec-2026-12-14-t2-7-rc2.md`、`docs/governance/status-now.md`、`docs/governance/task-status.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-04`、`REQ-SDK-03`；`TC-DS-07`（新增历史独立 `SdkFieldName` 保留与改名同步回归）、`TC-DS-01a` 及全量回归。
- **验证结果**：`Release` 构建 0 警告 0 错误（未关闭用户 Debug 进程）；`Core.Tests` 42/42、`Rendering.Tests` 19/19、`Desktop.Tests` 141/141、`Sdk.Net472Tests` x64 14/14 & x86 14/14 全通过；3 份 2026-12-12 真实旧版 v1 样本隔离副本验证通过；`pwsh -NoProfile -File scripts/check-docs.ps1` 通过（0 issues，46 files）。证据：[exec-2026-12-14-t2-7-rc2.md](../testing/executions/exec-2026-12-14-t2-7-rc2.md)。
- **未完成项**：待 Codex 6.1 Terra（Medium）二次独立复核；真实旧版生成的 v2 `.albl` 样本兼容未验证；`UI-08` Stitch 原图缺失；Windows 10/11 实窗与整体/实机测试未执行。

## 2026-12-14：登记 T2.7-RC2 独立复核问题

历史 SDK 字段名可能在提交变量其他属性时被覆盖；旧版模板兼容测试缺少真实旧版生成文件。两项待整改或验证，任务未验收；此前自动化结果不证明上述路径。

## 2026-12-14：发起 T2.7-RC2 独立复核

委派 Codex 6.1 Terra（Medium）审查实现、兼容性、文档和测试证据；结论尚未返回，未结项。

## 2026-12-14：T2.7-RC2 数据源分类调整实现与自动化回归（待独立复核）

- **修改内容及原因**：按用户确认的 `T2.7-RC2` 需求与兼容方案，将属性窗（`UI-08`）子字符串数据源调整为三类（`一般数据`、`变量`、`引用对象`），将「日期 / 时间（当前时间）」与「流水号」移入数据类型；仅允许「一般数据」搭配当前时间与流水号并隐藏固定值输入，变量与引用对象在界面禁用且保存/打印校验统一拦截。新增 `TemplateField.DefaultValue`（存盘于 `template.json`，与 `runtime-state.json` `lastManualValues` 分离，保持 `v1`/`v2` 兼容不升版至 v3），外部接口（SDK）未传该变量时优先使用配置默认值而非上次手工输入值；原流水号规则、进度安全与旧模板兼容完全保持不变。
- **受影响文档或功能**：`AutoLabel.Core`（`TemplateModels`、`LabelElements`、`SegmentValueResolver`、`BatchDataExpander`）、`AutoLabel.Printing`（`PrintPipeline`）、`AutoLabel.Sdk`（`SdkModels`、`AutoLabelClient`）、`AutoLabel.Desktop`（`ElementPropertiesDialog`、`FieldManagementDialog`、`FieldConfigurationService`、`MainWindow`）；同步更新 `CONTEXT.md`、`prd.md`、`ADR-0003`、`task-plan.md`、`test-cases.md`、`ui-coverage.md`、`user-manual.md`、`sdk-guide.md` 及治理三件套。
- **关联需求与测试**：`REQ-DES-04/05/06/07/08/09`、`REQ-SDK-03`；`TC-DS-07c`/`07d`/`08b`/`01a` 及全量回归。
- **验证结果**：`Release` 构建 0 警告 0 错误；`Core.Tests` 42/42、`Rendering.Tests` 19/19、`Desktop.Tests` 140/140、`Sdk.Net472Tests` x64 14/14 & x86 14/14 全部通过；文档结构自动检查通过。证据：[exec-2026-12-14-t2-7-rc2.md](../testing/executions/exec-2026-12-14-t2-7-rc2.md)。
- **未完成项**：本次按用户授权暂时跳过 Stitch，`UI-08` 原图仍缺失；待 Codex 6.1 Terra（Medium）独立复核、Windows 10/11 实窗与整体/实机测试；日期非当前时间指定值解析待需求确认。

## 2026-12-14：本次暂时跳过 Stitch

用户授权 T2.7-RC2 暂时不使用 Stitch；UI-08 设计缺图保留，恢复条件待后续安排。继续推进兼容方案、实现和测试，尚未验证。

## 2026-12-14：确认变量缺省值优先规则

T2.7-RC2、REQ-DES-04/06、REQ-SDK-03：接口未传变量时使用配置默认值，即使存在上次手工输入值。更新待实施需求与 TC-DS-08b；兼容方案、实现与测试尚未完成。

## 2026-12-14：补充数据源调整的测试准备

T2.7-RC2 补充待实施术语、架构兼容影响、UI 缺口和测试追溯，覆盖 REQ-DES-04/05/06/07/09、REQ-SDK-03。测试未执行；Stitch 设计、兼容方案、实现和复核仍未完成。

## 2026-12-14：确认数据源组合规则（待实施）

T2.7-RC2 确认变量未传值使用配置默认值；当前时间及流水号暂仅搭配一般数据，隐藏固定值输入。影响 REQ-DES-04/05/06/09、REQ-SDK-03、UI-08；需求与候选验收已记录，Stitch、正式案例、兼容方案、实现与测试待完成。

## 2026-12-14：登记数据源分类调整（未实施）

按用户确认登记 T2.7-RC2：一般数据、变量、引用对象及日期/时间、流水号的数据类型归类；关联 REQ-DES-04/05/06/07/09、REQ-SDK-03 和 UI-08。变量缺省行为、自动生成组合、Stitch 设计、兼容方案、测试和复核待完成。文档结构基线检查通过；产品验证未执行，详见 [执行记录](../testing/executions/exec-2026-12-14-t2-7-rc2-intake.md)。

## 2026-12-14 — T2.7-RC1-g 治理工具整改复核通过

独立复核确认两项漏测已补、子任务核对边界已明确，维护风险已登记。回写现状与流水，追加[TC-DOC-01~04 和整体结论](../testing/executions/exec-2026-12-14-t2-7-rc1-governance.md)。本次仅关闭治理工具子项，产品与 Stitch 验收不变。

## 2026-12-14 — T2.7-RC1-g 落实八项治理规则与文档检查

为避免漏计、旧证据误用和复核提前收口，更新 AGENTS、工作流、计划、现状和任务流水，统一三份手册草稿标识。新增只读检查器、隔离副本测试、案例和追溯。TC-DOC-01~04 已执行，补齐首轮复核发现的两个负例并明确主任务检查边界，见[执行证据](../testing/executions/exec-2026-12-14-t2-7-rc1-governance.md)。待整改复核，未测试产品。

## 2026-12-14 — T2.7-RC1-g 限定监督与拆解的备用模型

按用户授权在 AGENTS、工作流、现状和任务流水明确 Terra 额度不足时可用 Gemini 4 Carbon（Medium）。开发模型不变。已核对配置选项，未实测额度耗尽。关联 TC-DOC-03 检查分工链接。

## 2026-12-14 — T2.7-RC1-g 调整任务拆解与监督模型

按用户确认，AGENTS 集中定义 Codex 6.1 Terra（Medium）负责拆解及监督，Gemini 4 Neon（Medium）继续开发。工作流和计划按链接引用，现状、任务流水同步。已核对模型选项，链接随 TC-DOC-03 验证，独立复核待执行。

## 2026-12-14 — T2.7-RC1-g 登记治理优化与检查工具

为避免漏计案例和复核提前收口，登记治理与文档工具范围，更新现状和任务流水。TC-DOC-01~04 待执行，无产品行为变更。

## 2026-12-14 — T2.7-RC1 修正文档复核发现的追溯与统计缺口

因旧统计漏掉两个 E2E 编号，修正为 89 个主案例。补齐 AGENTS 与工作流门禁、任务计划、REQ-DES-02/03/04/06 追溯摘要和 8 个子步骤，明确旧步骤替代及 ADR-0003 升版预期。现状、任务流水和原执行记录已同步追加复核结论。静态核对编号差集为空，产品案例未执行，Stitch 仍待补。

## 2026-12-14 — T2.7-RC1 强制文档同步并补齐六项历史变更

- 因产品行为与正文脱节，在 AGENTS.md 与[工作流](workflow.md#doc-sync)加入影响矩阵、四态核对、交接模板和验收门禁。同步任务计划、现状、任务流水与术语。
- 补齐设计器对象命名、数据源管理、字段名和 SDK、初值、日期时间、共享与控制符说明，修正双击编辑入口。更新 PRD、架构、ADR-0003、UI-02/04/08 覆盖、用户和 SDK 手册、案例与[追溯](../testing/traceability.md)。涉及 REQ-DES-02~04、06~09、REQ-SDK-02/03 及 TC-DS-01~08、TC-UI-17/19/20 等。
- [静态检查](../testing/executions/exec-2026-12-14-t2-7-rc1-doc-sync.md)核对编号与链接。未改产品，未运行产品测试。Stitch 三页、实窗及产品独立复核待补，覆盖保存初值风险已登记。

## 2026-12-14 — T2.7-RC1 启动文档一致性核查

因 REQ-DES-06 和手册仍列旧入口，更新现状和任务流水，登记历史差异核查。TC-DS-07 等产品案例本轮未执行，文档核查待完成。

## 2026-12-14 — 方案 1 落地：属性窗数据源完全对齐 BarTender（名称与类型解耦、左侧树显示实时值、`Ω` 控制符插入）

- **修改内容及原因**：按用户确认的「方案 1」进一步对齐 BarTender 2016「数据源」页签交互：① 顶部改为正交两行——**`名称`**（`<无>` 表示固定文本，输入名称或通过右侧 `共享 ▾` 链接/新建即成为共享数据源并同步默认嵌入值，支持一键取消共享恢复固定文本且保留值）+ **`类型`**（精简为 `嵌入的数据` / `日期 / 时间` / `流水号` / `对象值` 四类，消除固定文本与人工输入的割裂）；② 嵌入数据框右侧新增 **`Ω`** 快捷按钮，支持一键插入并可视化展示 `«RS»`/`«GS»`/`«EOT»`/`«CR»`/`«LF»`/`«TAB»` ASCII 控制符（满足 ISO/IEC 15434 二维码拼装，免写脚本），命名数据源的嵌入内容实时回写 `RuntimeState.LastManualValues` 并刷新画布；③ 左侧子字符串树直接显示各段实时预览值（含可视化控制符），更直观清爽。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/DataSourceSubstringUiAndPipelineTests.cs`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-06`~`09`、`UI-08`、`TC-DS-07`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`DataSourceSubstringUiAndPipelineTests` **2/2**（含新增名称共享/取消共享、默认值实时回写与控制符编解码断言）、`CanvasSnapAndEditingTests` **5/5**、`FieldConfigurationTests` **6/6** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗体验；未执行 `git commit`/`git push`。

## 2026-12-12 — 合并「当前日期」与「当前时间」为单一「日期 / 时间」类型并修复打开模板不误改元素名

- **修改内容及原因**：响应用户要求「日期和时间合并为一个字段，用格式方式去区分」，在 `ElementPropertiesDialog` 与 `FieldManagementDialog` 中将「当前日期」「当前时间」合并为单一「日期 / 时间」类型，并在格式输入框下方提供 4 个常用快捷格式按钮（`yyyyMMdd`、`yyyy-MM-dd`、`HH:mm:ss`、`yyyy-MM-dd HH:mm:ss`），底层保持兼容已有 `.albl`；同时修复 `RefreshElementsTree` 打开模板时不原地写入 `Element.Name`（避免触发未保存脏状态导致打印前校验跳过）。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml(.cs)`、`src/AutoLabel.Desktop/Views/FieldManagementDialog.xaml(.cs)`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-04`、`REQ-DES-06`、`UI-04`、`UI-08`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`FieldConfigurationTests` **6/6**、`DataSourceSubstringUiAndPipelineTests` **2/2** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗核对；未执行 `git commit`/`git push`。

## 2026-12-12 — 画布对象改为 BarTender 风格按类型顺序唯一编号并支持自定义改名

- **修改内容及原因**：响应用户确认将随机 8 位十六进制 GUID 编号改为 BarTender 风格可读唯一编号：① `LabelElement` 新增可选 `Name` 属性（向后兼容 `.albl` v1/v2）；② 新增 `FieldConfigurationService.EnsureElementNames(...)`，自动按类型赋予唯一顺序编号（`条码 1`、`条码 2`、`文本 1`、`文本 2`、`图片 1`、`分隔线 1`、`边框 1`），复制粘贴时自动分配下一个唯一编号；③ 画布对象树（如 `条码 1  (3,3)`、`文本 1  (3,21)`）、元素属性窗标题与「对象值」引用下拉统一展示对象名称；④ 元素属性窗「位置与旋转」页新增「对象名称」输入框，支持自定义改名并校验名称唯一性，修改实时生效且可撤销。
- **受影响文档或功能**：`src/AutoLabel.Core/Models/LabelElements.cs`、`src/AutoLabel.Desktop/Services/FieldConfigurationService.cs`、`src/AutoLabel.Desktop/Services/CanvasSnapAndEditService.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml(.cs)`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-03`、`REQ-DES-07`、`UI-02`、`UI-08`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`CanvasSnapAndEditingTests` **5/5**、`DataSourceSubstringUiAndPipelineTests` **2/2** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗核对；未执行 `git commit`/`git push`。

## 2026-12-12 — 数据源管理新增默认值输入、画布对象树与引用下拉统一显示对象唯一编号

- **修改内容及原因**：响应用户两项反馈：① 在 `FieldManagementDialog` 普通数据源配置区新增「默认值（设计预览与打印初始值）」输入框（`DefaultValueBox`），读写模板 `RuntimeState.LastManualValues`（兼容 `.albl` v1/v2，确认后立即刷新画布预览与日常打印默认带出值，亦作为 SDK 未传值时的回退值）；② 新增 `FieldConfigurationService.FormatElementCode(element)`，在主界面「画布对象树」、元素属性窗标题以及「对象值」引用下拉中统一展示元素唯一编号（如 `4. 文本 [A1B2C3D4] (3,32.4)` / `文本 4 [A1B2C3D4]`），便于精准识别与跨对象引用。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Views/FieldManagementDialog.xaml(.cs)`、`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml.cs`、`src/AutoLabel.Desktop/Services/FieldConfigurationService.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-04`、`REQ-DES-07`、`UI-02`、`UI-04`、`UI-08`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`FieldConfigurationTests` **6/6**、`DataSourceSubstringUiAndPipelineTests` **2/2**、`CanvasSnapAndEditingTests` **5/5** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗核对默认值填写与唯一编号展示；未执行 `git commit`/`git push`。

## 2026-12-12 — 精简「数据源」命名、合并 SDK 字段名与名称、去除人工输入类型字样、左侧面板支持拖拽调高

- **修改内容及原因**：响应用户反馈：① 统一将「具名数据源」/「数据源（字段）」精简为「数据源」，列表项普通数据不再显示冗余 `[人工]` 与同名 `[SDK:...]`；② 在 `FieldManagementDialog` 与 `ElementPropertiesDialog` 中移除重复的「SDK 字段名」输入框并与「名称」合并（修改名称自动同步为 `SdkFieldName`，兼顾已有测试）；③ 普通数据源隐藏「类型：人工输入数据源」标签，仅流水号/日期/时间显示类型；④ 主界面左侧「数据源」与「画布对象树」之间新增可上下拖动的 `GridSplitter`（最小高度各 `110px`），方便按字段和元素数量自由分配高度。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Views/FieldManagementDialog.xaml(.cs)`、`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml(.cs)`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-04`、`REQ-DES-06`、`UI-02`、`UI-04`、`UI-08`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`FieldConfigurationTests` **6/6**、`SerialRuleAndMultiSegmentTests` **5/5**、`DataSourceSubstringUiAndPipelineTests` **2/2** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗体验；未执行 `git commit`/`git push`。

## 2026-12-12 — 参考 BarTender「具名数据源」重构字段管理弹窗并支持主界面双击定位编辑

- **修改内容及原因**：响应用户提供 BarTender「具名数据源」参考图，将 `FieldManagementDialog` 对齐为与 `ElementPropertiesDialog` 一致的 BarTender 风格：① 移除顶栏宽按钮，标题栏直接显示「具名数据源 — 模板名」；② 左侧为紧凑树形「具名数据源」列表（精简条目为 `▸ 名称 [类型]`，消除横向溢出）+ 底部图标工具栏（`+ ▾` 新建人工/流水号/日期/时间、`×` 删除、复制、`↑` 上移、`↓` 下移）；③ 右侧采用 BarTender 左标签表单布局（`名称` / `类型` + 无嵌套参数区 + 底部浅蓝预览条）；④ 主界面左侧 `DataSourcesList` 支持双击某数据源直接打开「具名数据源」弹窗并定位到该项。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Views/FieldManagementDialog.xaml(.cs)`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-04`、`REQ-DES-05`、`UI-04`、`TC-UI-19`、`TC-UI-20`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`FieldConfigurationTests` **6/6**、`SerialRuleAndMultiSegmentTests` **5/5** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗核对 BarTender 风格「具名数据源」弹窗；未执行 `git commit`/`git push`。

## 2026-12-12 — T2.7 参考 BarTender 重构数据源子字符串树并新增对象值、转换与数据类型（`REQ-DES-06`~`09`）

- **修改内容及原因**：响应用户「分析 BarTender 数据源并灵活添加」及确认「方案 A + B」走需求变更流程，完成：① 实施前更新 PRD（新增 `REQ-DES-06`~`09`、扩展 `REQ-VAL-02`）、[ADR-0003](../design/adr/ADR-0003-data-source-substrings.md)、架构文档、术语表、测试案例（`TC-DS-01`~`08`）、追溯矩阵、任务拆解（`T2.7`）与页面覆盖清单（记录 `UI-08` 按用户指令跳过 Stitch）；② Core 新增 `SegmentTransform` / `SegmentDataType` / `DataSegment.IsObjectReference`、`SegmentValueResolver`（严格打印 / 宽松预览）、`ExpandedLabelData.ElementValues`、`LabelValidator` 对象引用/循环与参数校验、稳定错误码 `ObjectReferenceInvalid` / `DataTypeMismatch`，`.albl` 按需升版（最大 `schemaVersion=2`，未用新特性仍写 `1`）；③ 渲染器、ZPL 生成器与逐号预览统一改用 `ResolveElementContent`；④ `ElementPropertiesDialog` 重构为左侧子字符串树 + 底部工具栏（新建▾ / 删除 / 复制 / 粘贴 / 上移 / 下移）+ 右侧「数据源 / 数据类型 / 转换」三页签，支持新建人工/日期/时间/流水号自动创建共享模板字段与跨对象粘贴；⑤ 同步更新用户手册与 SDK 指南并落盘独立执行记录。
- **受影响文档或功能**：`CONTEXT.md`、`docs/design/prd.md`、`docs/design/architecture.md`、`docs/design/adr/ADR-0003-data-source-substrings.md`、`docs/design/ui-coverage.md`、`docs/testing/test-cases.md`、`docs/testing/traceability.md`、`docs/testing/executions/exec-2026-12-12-t2-7-datasource-substrings.md`、`docs/delivery/user-manual.md`、`docs/delivery/sdk-guide.md`、`docs/governance/{task-plan,status-now,task-status,changelog}.md`、`src/AutoLabel.Core/*`、`src/AutoLabel.Rendering/SkiaLabelRenderer.cs`、`src/AutoLabel.Printing/Backends/ZplCommandGenerator.cs`、`src/AutoLabel.Desktop/*`、`tests/AutoLabel.Core.Tests/*`、`tests/AutoLabel.Desktop.Tests/*`。
- **关联需求与测试**：`REQ-DES-06`~`09`、`REQ-VAL-02`、`T2.7`、`TC-DS-01`~`08`、`TC-FILE-10`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`Core.Tests` **39/39**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **138/138** 全部通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗体验 `UI-08` 子字符串树与三页签；待 `DeepSeek-V4.1-Flash（High）` 独立复核与 `UI-08` Stitch 设计稿回补；未执行 `git commit`/`git push`。

## 2026-12-12 — 修复画布「适应」模式溢出问题并实现居中留白自适应缩放

- **修改内容及原因**：响应用户反馈「点适应的时候，模板需要正好在页面的中间，两边留出一定的空白区域」，定位到此前「适应」模式将 `DesignerCanvasImage.Width/Height` 设为 `NaN` 后，在 `ScrollViewer` 无限测量空间内会按高分预览位图原始像素尺寸撑大溢出；现新增 `MainWindow.ComputeFitCanvasSize(...)`，按当前 `DesignerCanvasScrollViewer` 视口尺寸扣除对称四周留白（左右共约 `16%`、至少 `96px`，上下共约 `14%`、至少 `80px`）等比计算目标显示尺寸并重置滚动偏移，使模板居中完整显示且无滚动条；窗口缩放/最大化时在「适应」模式下自动重算居中。
- **受影响文档或功能**：`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/governance/changelog.md`。
- **关联需求与测试**：`UI-02`、`REQ-DES-03`、`TC-UI-16`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`CanvasSnapAndEditingTests` **5/5** 通过（含 `ComputeFitCanvasSize` 留白与等比缩放断言）。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗点击「适应」确认居中留白效果；未执行 `git commit`/`git push`。

## 2026-12-12 — 启动与新建模板改为直接空白画布（不再预填示例字段与条码）

- **修改内容及原因**：响应用户要求「每次打开不要带默认的模板，直接空白就好」，调整 `MainWindow.LoadDefaultDemoTemplateInMemory()`：启动应用、点击「新建」或关闭最后一个标签页时均创建干净的 `80×50 mm` 空白模板（`Fields` 为空、`Elements` 为空、无默认 `PN: P123-8801A` 示例元素与预填值）；同时提供仅测试可见的 `LoadDemoSampleTemplateForTest()` 供既有测试初始化示例对象，并在 `DailyPrintWorkbenchTests` 补充默认启动为空白模板的回归断言。
- **受影响文档或功能**：`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/*.cs`（7 个测试文件适配空白默认启动）、`docs/governance/changelog.md`。
- **关联需求与测试**：`UI-01`、`UI-02`、`TC-UI-01`、`TC-UI-16`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` 全量 **136/136** 通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗确认启动直接为空白模板；未执行 `git commit`/`git push`。

## 2026-12-12 — 扁平化精简「模板字段与数据源管理」弹窗布局

- **修改内容及原因**：响应用户反馈「数据源页面整体太凌乱、不够简洁」，重构 `FieldManagementDialog.xaml`：① 接入统一 `FluentLight.xaml` Windows 11 主题，移除顶栏冗余徽章并将新增按钮精简为紧凑单行（`+ 人工输入` / `+ 流水号` / `+ 日期` / `+ 时间`）；② 左侧字段列表禁用横向滚动条并收窄至 `248px`；③ 右侧详情区彻底去除 3~4 层「框套框」嵌套边框与冗长提示卡片，改为单行预览条 + 扁平两列对齐表单 + 简洁单行脚注，常规配置一屏完整呈现无需滚动。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Views/FieldManagementDialog.xaml`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-FLD-01`、`UI-04`、`TC-UI-19`、`TC-UI-20`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`FieldConfigurationTests` **6/6**、`SerialRuleAndMultiSegmentTests` **5/5** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗核对精简后的字段管理页面；未执行 `git commit`/`git push`。

## 2026-12-12 — 软件统一版本管理、解锁模式移至标题栏、文本双击打开属性/选中单击原位编辑

- **修改内容及原因**：响应用户三项体验优化要求：① **统一版本管理**：在 `Directory.Build.props` 建立单一版本真源（`VersionPrefix=1.0.0`、`AssemblyVersion`/`FileVersion`/`InformationalVersion` 自动同步至全部 5 个项目与 SDK），新增 `AppVersionInfo` 与独立「关于 / 版本信息」弹窗 `AboutVersionDialog`（展示软件版本、文件版本、`.albl` Schema 版本、运行框架、各模块版本并支持一键复制），在窗口标题栏与状态栏右下角常驻显示版本号（点击图标或版本号均可弹出），并在启动日志记录版本；② **解锁模式移至标题栏**：新增 `UpdateWindowTitle()` 将当前模式（`[模板设计模式（已解锁）]` / `[日常打印模式]`）与软件版本统一显示在窗口标题栏，移除顶部工具栏左侧宽版文字与模式徽章（仅保留紧凑 28px 应用图标，保留隐藏旧控件兼容测试），释放约 220px 顶部工具栏宽度；③ **文本交互调整**：画布上**双击文本**统一打开独立属性窗口（与条码/图片/线框一致），**已选中的文本再次单击**（无拖动，经 260ms 延迟与双击去重）进入原位文字编辑。
- **受影响文档或功能**：`Directory.Build.props`、`src/AutoLabel.Core/Configuration/AppVersionInfo.cs`、`src/AutoLabel.Desktop/Views/AboutVersionDialog.xaml(.cs)`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-02`、`REQ-DES-03`、`UI-01`、`UI-02`、`TC-UI-16`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`CanvasSnapAndEditingTests` **5/5**、`DailyPrintWorkbenchTests` **24/24** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗体验标题栏状态、版本弹窗及文本单击编辑/双击属性交互；未执行 `git commit`/`git push`。

## 2026-12-12 — 元素属性弹窗「多段有序组合」支持直接编辑选中子段类型与内容并优化操作按钮栏

- **修改内容及原因**：响应用户反馈「多段有序组合需要可以调整类型和内容，再优化按钮」，重构 `ElementPropertiesDialog` 数据源多段组合面板：① 将原有三行分散按钮整合为列表上方单行紧凑操作栏（左侧蓝色高亮 `+ 固定文本` / `+ 引用字段` 直接追加并自动选中新子段，右侧 `↑ 上移` / `↓ 下移` / `删除`）；② 在列表下方新增「编辑选中子段」卡片，选中任意子段后可直接切换类型（`固定文本` ↔ `引用字段`）并在右侧文本框或字段下拉框中原地修改内容，回车/失焦/选定立即实时生效并支持 `Ctrl+Z` 撤销，无需先删后加；③ 底部组合结果预览改为浅蓝信息条卡片展示。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-03`、`REQ-FLD-01`、`UI-02`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`CanvasSnapAndEditingTests` **5/5** 全通过（含新增的多段子段原地修改固定文本与切换引用字段回归断言）。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗体验多段组合编辑与按钮布局；未执行 `git commit`/`git push`。

## 2026-12-12 — 点击打印与展开打印机下拉时自动实时刷新本机打印机列表

- **修改内容及原因**：响应用户反馈「点打印后需要自动刷新新的打印机」，新增 `MainWindow.RefreshInstalledPrintersPreservingSelection()`：① 在设计模式点击「打印 (F9)」/`Ctrl+P` 打开 `PrintOptionsDialog` 前自动重新枚举 Windows 本机已安装打印机并保留当前选中项，无需重启软件即可发现新接入/新安装的打印机；② 在 `PrintOptionsDialog` 内点击「刷新状态」同步刷新打印机下拉列表；③ 在日常打印模式展开 `PrinterCombo` 下拉时同步自动刷新打印机列表。
- **受影响文档或功能**：`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`src/AutoLabel.Desktop/Views/PrintOptionsDialog.xaml.cs`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-PRT-01`、`UI-01`、`UI-02`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`CanvasSnapAndEditingTests` **5/5** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗验证新增打印机即时发现；未执行 `git commit`/`git push`。

## 2026-12-12 — 提升画布与实时预览清晰度（300~600 DPI 自适应高分渲染 + HighQuality 缩放）

- **修改内容及原因**：响应用户反馈「预览与画布显示的内容不够清晰」，定位到此前 `RefreshLivePreview()` 固定按 `203 DPI`（80×50 mm 仅 `639×400 px`）渲染后再由 WPF 线性拉伸至高分屏/大缩放比例导致文字与条码发虚；现改为 `ComputePreviewRenderDpi()` 结合显示器 DPI 缩放系数与当前画布缩放比例在 `300~600 DPI` 动态高清渲染（超大标签自动按 1200 万像素上限保护性能，缩放切换时自动按新清晰度重绘），并为 `LivePreviewImage` 与 `DesignerCanvasImage` 开启 `RenderOptions.BitmapScalingMode="HighQuality"` 与 `SnapsToDevicePixels="True"`。该优化仅用于屏幕预览，绝不影响 1bpp 实际打印 DPI。
- **受影响文档或功能**：`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`docs/governance/changelog.md`。
- **关联需求与测试**：`UI-01`、`UI-02`、`REQ-DES-03`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`CanvasSnapAndEditingTests` **5/5** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗核对清晰度；未执行 `git commit`/`git push`。

## 2026-12-12 — 参考 BarTender 将元素属性改为独立弹窗（左分类树 + 右属性页）并释放全宽画布

- **修改内容及原因**：响应用户要求「属性参考 BarTender 用单独的页面」，新增 Windows 11 风格独立元素属性弹窗 [ElementPropertiesDialog.xaml(.cs)](../../src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml)：① 左侧按元素类型自动展示分类导航（字体与样式 / 符号体系与可读性 / 图片属性 / 分隔线属性 / 边框属性 / 位置与旋转 / 数据源），右侧展示对应完整配置页，所有修改实时生效并同步至画布且支持 `Ctrl+Z` 撤销，底部仅留「关闭」按钮；② 在 `MainWindow.xaml` 隐藏右侧属性边栏（保留控件供既有测试回归兼容），大幅释放中央制图画布空间；③ 支持通过顶部工具栏「属性...」、画布/对象树右键「属性... (Alt+Enter)」、快捷键 `Alt+Enter`、对象树双击、以及画布双击条码/图片/线框/动态字段文字打开独立属性窗（画布双击纯固定文本仍保持原位快速编辑）。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml(.cs)`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-02`、`REQ-DES-03`、`UI-02`、`TC-UI-16`、`TC-UI-18`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`CanvasSnapAndEditingTests` **5/5**、`ElementPropertiesAndStylesTests` **7/7** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗体验独立属性弹窗与全宽画布；未执行 `git commit`/`git push`。

## 2026-12-12 — 修复 `.btw` 导入为空白：接入本机 BarTender 2016 SDK 只读副本提取并用真实样本 `Y00486_61.btw` 验证通过

- **修改内容及原因**：响应用户反馈「导入 `Y00486_61.btw` 生成空白模板」的问题，定位到此前 `MigrationWizardService.AnalyzeSourceReadOnly` 仅解析 `.xml`（BTXML），对 `.btw` 直接返回空草稿；现新增本机 BarTender 2016 SDK（`Seagull.BarTender.Print.dll`）静默只读副本解析通道：① 严格复制 `.btw` 至隔离临时目录再调用 BarTender 引擎（绝不打开或改写原 `.btw` 文件，SHA-256 保持字节级一致），提取精确标签尺寸（`LabelWidth`/`LabelHeight`）、全部命名数据源及示例值、并通过 `XMLScript` BTXML 响应提取全部文字/条码对象、码制映射（全 12 种）及 VBScript/多段组合风险项；② 增强 `BtwXmlMigrationAnalyzer` 自动解析 `<Summary>` 尺寸、按双列自动排布避免溢出底边，并将样本值写入 `LastManualValues` 确保打开草稿后画布立即渲染可见内容；③ 在 `MigrationWizardDialog` 中自动回填提取到的标签宽高，并为保存 `.albl` 草稿设置默认可写目录。无 BarTender 的机器仍诚实降级提示，不伪造结果。
- **受影响文档或功能**：`src/AutoLabel.Core/Migration/BtwXmlMigrationAnalyzer.cs`、`src/AutoLabel.Desktop/Services/MigrationWizardService.cs`、`src/AutoLabel.Desktop/Views/MigrationWizardDialog.xaml.cs`、`tests/AutoLabel.Desktop.Tests/EndToEndAndMigrationTests.cs`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-MIG-01`、`UI-07`、`TC-UI-22`、`TC-HW-05`（本机 BarTender 2016 真实样本 `Y00486_61.btw` 验证）。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`EndToEndAndMigrationTests` **3/3 通过**（含新增的真实样本 `RealBtwSample_Y00486_61_ReadOnlyImport_ExtractsFieldsObjectsDimensions_AndPreservesSourceSha256`：原 `Y00486_61.btw` SHA-256 零变动、成功提取 `80.01×50.01 mm` 尺寸、13 个命名数据源、文字/条码对象与示例值并生成非空 `.albl` 草稿）。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 在「迁移 (.btw)」向导中实窗导入 `Y00486_61.btw` 核对效果；未执行 `git commit`/`git push`。

## 2026-12-12 — 设计器毫米标尺固定到画布视口边缘并随滚动/缩放/选中同步

- **修改内容及原因**：响应用户要求「标尺固定到画布边缘」，对照 [UI-02-designer.png](../design/ui/UI-02-designer.png) 重构设计器画布标尺布局：① 将左上角 `mm` 单位角标、顶部水平标尺（`DesignerTopRuler`）与左侧垂直标尺（`DesignerLeftRuler`）移出 `DesignerCanvasScrollViewer`，固定在中央画布视口（`DesignerViewportGrid`）的顶部与左侧边缘，缩放与滚动时标尺始终常驻不随画布滚出视野；② 在 `RefreshDesignerRulers()` 中通过 `TranslatePoint` 将标尺 `0 mm` 原点与标签纸白卡（`DesignerCanvasImage`）精确对齐，以浅灰底轨道 + 纯白标签区间带标识有效打印范围，并监听 `ScrollChanged` 与 `SizeChanged` 实时同步刻度与边界线；③ 新增 `DesignerTopRulerSelectionBar` / `DesignerLeftRulerSelectionBar` 蓝色选中高亮指示条，选中或拖拽元素时在双标尺边缘实时映射选中范围。
- **受影响文档或功能**：`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/governance/changelog.md`。
- **关联需求与测试**：`UI-02`、`REQ-DES-02`、`REQ-DES-03`、`TC-UI-16`。
- **验证结果**：`dotnet build src\AutoLabel.Desktop\AutoLabel.Desktop.csproj --no-restore --no-dependencies -m:1 -p:BuildInParallel=false` 与 `tests\AutoLabel.Desktop.Tests\AutoLabel.Desktop.Tests.csproj` 均 **0 警告 0 错误**；`AutoLabel.Desktop.Tests` 全量 **135/135** 通过（注：全量 `AutoLabel.sln` 编译时 `src/AutoLabel.Core/Migration/BtwXmlMigrationAnalyzer.cs:226` 存在无关并发修改导致的 `BarcodeSymbology.Gs1128` 编译报错，未在本任务中改动）。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗核对标尺边缘固定、滚动对齐与选中蓝条效果；未执行 `git commit`/`git push`。

## 2026-12-12 — 补齐常用功能 Windows 标准快捷键（文件/打印/标签页/编辑/格式/方向键微调）

- **修改内容及原因**：响应用户反馈，按 Windows 通用习惯补齐顶部常用功能与设计器编辑快捷键并同步更新全部按钮悬浮提示：`Ctrl+O` 打开、`Ctrl+N` 新建、`Ctrl+S` 保存、`Ctrl+Shift+S` 另存为、`Ctrl+P` / `F9` 打印、`F5` 预览、`Ctrl+W` 关闭当前标签页、`Ctrl+Tab` / `Ctrl+Shift+Tab` 切换标签页、`Ctrl+A` 全选、`Ctrl+C` / `Ctrl+X` / `Ctrl+V` 复制/剪切/粘贴、`Ctrl+Z` 撤销、`Ctrl+Y` / `Ctrl+Shift+Z` 重做、`Ctrl+B` / `Ctrl+I` 粗体/斜体、`Ctrl+R` 顺时针旋转 90°、`Delete` 删除、`↑↓←→` 微调 0.5 mm（`Shift+方向键` 微调 0.1 mm）以及 `Ctrl++`/`-`/`0`/滚轮缩放。
- **受影响文档或功能**：`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-03`、`REQ-PRT-01`、`UI-01`、`UI-02`、`TC-UI-16`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`CanvasSnapAndEditingTests` **5/5** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗体验快捷键；未执行 `git commit`/`git push`。

## 2026-12-12 — 参考 BarTender 与 UI-02 落地双层快捷功能栏与画布齐顶多模板 Tab 布局

- **修改内容及原因**：按用户确认落地布局与高频功能栏优化：① 在 [FluentLight.xaml](../../src/AutoLabel.Desktop/Themes/FluentLight.xaml) 新增 `ToolbarToggleButtonStyle`；② 在 [MainWindow.xaml](../../src/AutoLabel.Desktop/MainWindow.xaml) 与 [MainWindow.xaml.cs](../../src/AutoLabel.Desktop/MainWindow.xaml.cs) 设计模式新增第二层「高频快捷格式栏」，同步字体下拉、字号下拉、粗体 `B`、斜体 `I`、文本左/中/右对齐、分隔线/边框线宽下拉与通用一键顺时针「旋转 90°」按钮，选中对应元素自动启用、操作即时生效并与右侧属性检查器双向同步，全程支持 `Ctrl+Z` 撤销；③ 将多模板 `TemplateTabsBar` 移至中央画布区正上方（紧贴毫米标尺顶部，左侧数据源/对象树与右侧属性检查器通顶显示），并在日常打印模式右侧预览区顶部同步展示已打开模板 Tab 条。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Themes/FluentLight.xaml`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/delivery/user-manual.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`UI-01`、`UI-02`、`REQ-DES-02`、`REQ-DES-03`、`TC-UI-12`~`18`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`CanvasSnapAndEditingTests` **5/5**、`ElementPropertiesAndStylesTests` **7/7** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗体验双层快捷功能栏与画布齐顶 Tab 布局；未执行 `git commit`/`git push`。

## 2026-12-12 — 响应实窗反馈：外部剪贴板粘贴图片、线框旋转、标尺随缩放同步、多模板 Tab 页与属性实时生效

- **修改内容及原因**：响应用户实窗试用的五项体验优化：① **外部粘贴图片**：在 `TryHandleDesignerPasteKey` 中接入系统剪贴板序号检测（`GetClipboardSequenceNumber`），支持 `Ctrl+V` 与右键「粘贴」直接粘贴外部截图、图片与资源管理器复制的 `.png`/`.jpg`/`.bmp` 文件，自动按原图宽高比缩放并按内容哈希去重内嵌进 `.albl`；② **分隔线与边框支持四向旋转**：放开 `ElementPropertyService.SupportsRotation` 至全部六类元素，并在分隔线/边框切换 `90°/270°` 时自动交换外框宽高；③ **标尺随画布缩放同步**：修复 `RefreshDesignerCanvasZoomLayout` 与 `RefreshDesignerRulers` 在布局前读取旧 `ActualWidth`/`ActualHeight` 导致标尺尺寸滞后的问题，并按缩放比例自适应刻度密度；④ **多模板 Tab 页签**：新增顶部 `TemplateTabsBar`，支持同时打开/新建多个模板独立切换（各自保存撤销栈、缩放比例、选中态与 `*` 未保存标记）并支持 `×` 关闭；⑤ **属性检查器即时生效**：移除底部冗余的「取消修改 / 应用属性修改」按钮，下拉框、复选框、分段按钮与输入框（失焦 / `Enter`）设定完立即生效并支持 `Ctrl+Z` 撤销。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/ElementPropertyService.cs`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/{ElementPropertiesAndStylesTests,CanvasSnapAndEditingTests}.cs`、`docs/delivery/user-manual.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-02`、`REQ-DES-03`、`UI-02`、`TC-UI-12`~`18`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`ElementPropertiesAndStylesTests` **7/7**、`CanvasSnapAndEditingTests` **5/5** 全通过（全量 `Desktop.Tests` 135 项此前 134/135 通过，修复 `Line/Rect` `Rotation` 透传后失败项已转绿）。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗体验五项改进；未执行 `git commit`/`git push`。

## 2026-12-11 — 响应实窗反馈：设计器画布与对象树新增右键菜单（复制 / 粘贴 / 删除）

- **修改内容及原因**：响应用户实窗试用反馈，为设计器画布（`DesignerCanvasSurface`）与左侧对象树（`ElementsTreeList`）增加右键上下文菜单，支持「复制 (Ctrl+C)」「粘贴 (Ctrl+V)」与「删除 (Del)」；在画布右键点击未选中元素时自动选中该元素，右键点击已多选集合中的元素时保留多选集合便于批量删除或复制，全部操作支持单步撤销/重做。
- **受影响文档或功能**：`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-03`、`UI-02`、`TC-UI-16`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`CanvasSnapAndEditingTests` **5/5** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗体验右键删除；未执行 `git commit`/`git push`。

## 2026-12-11 — 响应实窗反馈：画布双击文字元素直接原位编辑

- **修改内容及原因**：响应用户实窗试用反馈，在设计器画布叠层新增 `InlineCanvasTextEditor`：设计模式下双击纯固定文本的文字元素即可直接在画布原位编辑文字（匹配原字体/字号/粗斜体/对齐方式，`Enter` 或失焦自动提交并按需自动扩展单行外框、写入单步撤销栈，`Esc` 取消编辑）；若文字已绑定动态字段或多段组合，自动保护不误覆盖并在状态栏引导至右侧「数据源子字符串」面板编辑。
- **受影响文档或功能**：`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/delivery/user-manual.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-02`、`REQ-DES-03`、`UI-02`、`TC-UI-16`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`CanvasSnapAndEditingTests` **5/5** 全通过（含双击原位编辑提交、外框自动扩展、`Esc` 取消、单步撤销还原与动态字段保护断言）。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗体验双击编辑；未执行 `git commit`/`git push`。

## 2026-12-11 — 需求变更（方案 B）：驱动纸张尺寸校验改为非阻塞黄色提示；新增文字/一维码默认外框贴合内容

- **修改内容及原因**：按用户确认实施两项变更：① **REQ-VAL-01 方案 B**：将驱动纸张尺寸无法获取/与模板整排尺寸不一致由强制阻止打印降级为界面状态栏、页面设置弹窗与打印选择弹窗的黄色提示（保留「打开打印首选项」入口，不再阻止向虚拟 PDF 打印机等设备直接打印；打印机不可用、缺失字体、字段规则、条码规范、文字溢出与只读文件仍保持拦截），同步更新 `prd.md`、`test-cases.md`、`user-manual.md`、`LabelValidator.cs`、`PageSetupService.cs`、`MainWindow.xaml.cs`、`PrintOptionsDialog.xaml.cs` 及受影响的 4 组自动化测试；② **新增元素紧凑外框**：`OnAddTextElement` 改为按 `SKPaint` 实际测量 `"新文字"`（10pt）字形尺寸 + 少量边距（约 `12.5×5 mm`，替代原 `35×8 mm`），`OnAddBarcode1DElement` 同步收敛至 `34×10 mm`，避免新增元素外框过大留白。
- **受影响文档或功能**：`docs/design/prd.md`、`docs/testing/test-cases.md`、`docs/delivery/user-manual.md`、`src/AutoLabel.Core/Validation/LabelValidator.cs`、`src/AutoLabel.Desktop/Services/PageSetupService.cs`、`src/AutoLabel.Desktop/Views/PrintOptionsDialog.xaml.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Core.Tests/CrossProcessLockAndValidationTests.cs`、`tests/AutoLabel.Desktop.Tests/{PageSetupAndPaperCheckTests,ValidationAlertAndGuidanceTests,EndToEndAndMigrationTests,CanvasSnapAndEditingTests}.cs`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-VAL-01`、`REQ-DES-02`、`TC-VAL-03`、`TC-E2E-02`、`TC-UI-16`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；全量 4 套测试套件全部通过：`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **135/135**（合计 201/201）。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗核对 PDF 打印直出与新增文字紧凑外框；未执行 `git commit`/`git push`。

## 2026-12-11 — 响应实窗反馈：设计模式打印新增打印机选择弹窗、修复另存为默认目录写权限探测

- **修改内容及原因**：响应用户实窗试用反馈的两项关键优化：① 新增 Windows 11 风格 [PrintOptionsDialog.xaml(.cs)](../../src/AutoLabel.Desktop/Views/PrintOptionsDialog.xaml)，在模板设计模式下点击「打印 (F9)」或按 `F9` 时弹出目标打印机选择弹窗（支持切换本机打印机、实时核对驱动纸张尺寸与 DPI、一键打开打印首选项、设置打印份数，未保存草稿时明确提示为设计试打不写盘）；日常打印模式仍保留主界面直选打印机 + `F9` 免弹窗极速打标；② 重构 `MainWindow.ResolveDefaultTemplateDirectory()`，按「当前模板目录 → 程序目录 `Templates` → `Documents\AutoLabel\Templates` → 用户主目录 `AutoLabel\Templates` → 桌面 → `LocalAppData\AutoLabel\Templates` → 临时目录」顺序执行真实创建+写探针验证（`TryEnsureWritableDirectory`），并清理模板名非法文件名字符、显式设置 `DefaultExt = ".albl"`，避免 `SaveFileDialog` 落入 `D:\` 或 `AppData\Local` 等无写权限/系统受限目录。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Views/PrintOptionsDialog.xaml(.cs)`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/delivery/user-manual.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-PRT-01`、`REQ-DES-03`、`UI-02`、`TC-UI-16`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`CanvasSnapAndEditingTests` **5/5**、`DesignModeAndTemplateSaveTests` 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗核对打印机选择与另存为保存流程；未执行 `git commit`/`git push`。

## 2026-12-11 — 深度对标 Stitch UI-01 / UI-02 视觉美化（全套 Win11 控件模板、矢量图标与点阵制图画布）

- **修改内容及原因**：响应用户「UI 继续对标美化」反馈，对照 [UI-01-daily-print.png](../design/ui/UI-01-daily-print.png) 与 [UI-02-designer.png](../design/ui/UI-02-designer.png) 完成第二轮深度视觉精细化：① 在 [FluentLight.xaml](../../src/AutoLabel.Desktop/Themes/FluentLight.xaml) 补齐 `ComboBox`/`ComboBoxItem`（彻底消除默认 WPF 灰色立体下拉框）、`CheckBox`、`RadioButton`、`PasswordBox` 与现代细条 `ScrollBar` 的完整 Windows 11 控件模板，并新增设计器胶囊开关样式（`PillToggleCheckBoxStyle`）、日常模式分段切换样式（`SegmentedRadioStyle`）及点阵工程画布画刷（`DottedCanvasBackgroundBrush`）；② 在 [MainWindow.xaml](../../src/AutoLabel.Desktop/MainWindow.xaml) 全面替换字符符号为统一单色矢量 `Path` 图标（品牌标识、顶部操作、元素创建、六向对齐与两向等距分布图标按钮），并为日常打印与设计器画布区统一应用点阵工程底板与立体阴影白卡，日常打印左侧改用分组卡片 + 分段模式切换与底部吸底操作栏。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Themes/FluentLight.xaml`、`src/AutoLabel.Desktop/MainWindow.xaml`、`docs/governance/changelog.md`。
- **关联需求与测试**：`UI-01`、`UI-02`、`REQ-DES-02`~`04`、`REQ-PRT-01`~`05`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` 全量 **135/135** 通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗核对视觉效果；未执行 `git commit`/`git push`。

## 2026-12-11 — 对照 Stitch UI-02 设计稿重构编辑模式视觉与布局（Windows 11 Fluent Light）

- **修改内容及原因**：响应用户「对照当初的设计稿重新优化编辑模式、原默认 WPF 控件过丑」的反馈，对照 [UI-02-designer.png](../design/ui/UI-02-designer.png) 全面重构设计器视觉与布局：① 新增 [FluentLight.xaml](../../src/AutoLabel.Desktop/Themes/FluentLight.xaml) 统一 Windows 11 浅灰/纯白工业风格（`#0066CC` 主色、圆角扁平按钮/工具栏按钮/输入框/选中高亮 `#E8F2FF` 列表项与分组卡片样式），并在 `App.xaml` 与 `MainWindow.xaml` 合并加载；② 将原先堆挤在左侧栏的「元素创建」「多选对齐与分布」「网格与吸附」「缩放控制」上移至顶部独立的横向设计工具条，左侧面板清爽专用于「数据源（字段）」与「画布对象树」；③ 中央画布区采用全幅工业制图灰底 `#E8ECF1`、纯白齐边毫米双标尺与带柔和立体阴影的白底标签纸卡片；④ 右侧「属性检查器」改为分组白底卡片 + 底部常驻吸底「取消修改 / 应用属性修改」操作栏；⑤ 底部状态栏右侧展示快捷键提示。所有控件 `x:Name` 与既有功能/保护门禁保持 100% 兼容。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Themes/FluentLight.xaml`、`src/AutoLabel.Desktop/App.xaml`、`src/AutoLabel.Desktop/MainWindow.xaml`、`docs/governance/changelog.md`。
- **关联需求与测试**：`UI-02`、`REQ-DES-02`~`04`、`TC-UI-12`~`18`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` 全量 **135/135** 通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗核对视觉效果；未执行 `git commit`/`git push`。

## 2026-12-11 — 响应实窗反馈：快捷键复制/删除、画布 Ctrl 多选、设计中模板直接试打与另存为默认可写目录

- **修改内容及原因**：响应用户实窗试用反馈的四项交互优化：① 移除设计器左侧「复制选中」与「删除 (Del)」按钮，改为 `Ctrl+C` / `Ctrl+V` 复制粘贴（连续粘贴自动错位、生成唯一 ID、单步撤销/重做）与 `Delete` 键删除，输入框聚焦及日常打印模式自动拦截不误触发；② 支持在设计器画布按住 `Ctrl` 点击多选/取消选中元素，并为全部选中元素渲染蓝色高亮框；③ 在 `PrintPipelineRequest` 新增 `InMemoryTemplate`，允许设计模式下对尚未保存或正在编辑的模板直接发起内存试打（完整执行校验与 1bpp 渲染，不改写磁盘文件或推进磁盘流水号进度），同时日常打印模式继续严格拦截未保存修改；④ 为打开/另存为对话框设置默认可写目录（当前模板目录或 `%UserProfile%\Documents\AutoLabel\Templates`），避免默认落入无权限的磁盘根目录（如 `D:\`）。
- **受影响文档或功能**：`src/AutoLabel.Printing/PrintPipeline.cs`、`src/AutoLabel.Desktop/Services/CanvasSnapAndEditService.cs`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/delivery/user-manual.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-03`、`REQ-PRT-01`、`UI-02`、`TC-UI-16`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` 全量 **135/135** 通过（含 `CanvasSnapAndEditingTests` 5/5、`PageSetupAndPaperCheckTests` 26/26）。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗核对；未执行 `git commit`/`git push`。

## 2026-12-11 — 响应实窗反馈：HRI 文字不压缩条码高度、设计模式支持预览与打印

- **修改内容及原因**：响应用户实窗试用反馈：① 修改 `SkiaLabelRenderer.DrawBarcode`，将条码符号高度固定为元素自身 `HeightMm`（`symbolH = drawH`），HRI 文字绘制在条码区域外部上方/下方，开关 HRI 或调整字号不再压缩条码高度；② 在 `MainWindow` 设计模式顶部工具栏新增「预览 (F5)」与「打印 (F9)」按钮，并放开设计模式下的 `F5`/`F9` 快捷键（未保存设计修改时仍受既有保护门禁拦截提示先保存）。
- **受影响文档或功能**：`src/AutoLabel.Rendering/SkiaLabelRenderer.cs`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-02`、`REQ-PRT-03`、`REQ-PRT-05`、`UI-02`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`Rendering.Tests` **19/19**、`CanvasSnapAndEditingTests` **5/5**、`ElementPropertiesAndStylesTests` **7/7** 全通过。
- **未完成项**：待用户重新启动 `AutoLabel.Desktop.exe` 实窗核对；未执行 `git commit`/`git push`。

## 2026-12-11 — 响应实窗反馈：设计器画布视图缩放（Ctrl+滚轮 / 快捷键 / 工具条）

- **修改内容及原因**：响应用户实窗试用反馈，在 `UI-02` 设计器中央画布区新增 `ScrollViewer` 与顶部缩放条（`−` / `+` / `100%` / `适应窗口`，范围 `25%~400%`、步长 `25%`），支持 `Ctrl+鼠标滚轮` 与 `Ctrl+`/`Ctrl-`/`Ctrl+0` 快捷键缩放；缩放联动毫米双标尺、参考网格、选中框、八点缩放与拖动坐标映射，绝不改写元素设计坐标或影响 1bpp 打印输出。
- **受影响文档或功能**：`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/delivery/user-manual.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-03`、`UI-02`、`TC-UI-16`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`CanvasSnapAndEditingTests` **4/4** 全通过（含 `25%~400%` 缩放夹紧、物理尺寸计算、适应窗口还原与元素设计坐标不变断言）。
- **未完成项**：待用户在实窗重新启动 `AutoLabel.Desktop.exe` 核对缩放体验；未执行 `git commit`/`git push`。

## 2026-12-11 — 响应实窗反馈：支持 Del 键删除、文字默认样式与中文渲染回退、画布毫米双标尺

- **修改内容及原因**：响应用户实窗试用反馈的三项交互改进：① 设计模式支持键盘 `Delete` 键删除选中元素（点击画布自动转移焦点至画布，文本输入框聚焦时不误删，日常打印模式禁止）；② 「+ 文字」默认设置 `FontFamily = "Microsoft YaHei"`、`FontSizePt = 10` 与默认文本 `新文字`，并在 `SkiaLabelRenderer.DrawText` 增加缺字形自动回退（修复 `Arial` 等西文字体下中文渲染为空白的问题）；③ 设计器画布四周新增毫米水平/垂直双标尺（`DesignerTopRuler` / `DesignerLeftRuler`，仅用于 UI 编辑，不进入 1bpp 打印输出）。
- **受影响文档或功能**：`src/AutoLabel.Rendering/SkiaLabelRenderer.cs`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/delivery/user-manual.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-02`、`REQ-DES-03`、`UI-02`、`TC-UI-16`、`TC-VAL-14`。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`Rendering.Tests` **19/19**、`CanvasSnapAndEditingTests` **4/4** 全通过（含 `Delete` 键删除/输入框保护、`+ 文字` 默认中文字体与 `Arial` 中文回退渲染可见像素、双标尺控件断言）。
- **未完成项**：待用户在实窗重新启动 `AutoLabel.Desktop.exe` 核对三项体验；未执行 `git commit`/`git push`。

## 2026-12-11 — T4.3-RC1 二次独立复核通过（DeepSeek-V4.1-Flash High）：全部七页自动化开发阶段收口放行

- **修改内容及原因**：记录 `DeepSeek-V4.1-Flash（High）` 对 `T4.3-RC1` 阻断项与加固项修复的二次独立复核放行结论，同步修正 `docs/delivery/deployment-and-migration.md` 第 3 节风险项表述与实现完全一致，并将 `status-now.md` 下一阶段切换为现场实窗/实机/BarTender 2016 最终验收。
- **受影响文档或功能**：`docs/delivery/deployment-and-migration.md`、`docs/governance/status-now.md`、`docs/governance/task-status.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-MIG-01`、`UI-07`、`T4.3-RC1`、`TC-UI-22`、模拟队列 `TC-E2E-01/02`；证据见 [exec-2026-12-11-t4-3-rc1-e2e.md](../testing/executions/exec-2026-12-11-t4-3-rc1-e2e.md)。
- **验证结果**：独立全量 Rebuild **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **133/133**（合计 199 项自动化用例/断言）全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗（`UI-01`~`UI-07`）、真实 BarTender 2016 Automation 联调（`TC-HW-05`）、真实打印机驱动/热敏实打与容差/清晰度定标（`TC-HW-01`~`04`）、真实跨进程/两机共享断网（`TC-FILE-05/08/13/14`）及 GPU 环境均未执行，项目整体未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 修复 T4.3-RC1 独立复核阻断项（跨进程锁、提取清单与手册对齐）及确认重置加固

- **修改内容及原因**：响应 `DeepSeek-V4.1-Flash（High）` 复核意见：`MigrationWizardService.SaveDraftAsync` 接入 `ITemplateLockProvider` 获取跨进程命名 `Mutex` 锁后原子写入 `.albl` 草稿；`MigrationWizardDialog.xaml(.cs)` 新增 `ExtractedItemsListBox` 列表展示命名数据源与文字/条码对象，并实现换源或修改尺寸/流水号关键参数时自动重置确认勾选；同步对齐 `docs/delivery/deployment-and-migration.md` 第 3 节与风险提示文案；在 `EndToEndAndMigrationTests.cs` 补齐锁获取、清单展示、确认重置、非法宽高/位数/起始号拦截与字段/元素回读断言。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/MigrationWizardService.cs`、`src/AutoLabel.Desktop/Views/MigrationWizardDialog.xaml(.cs)`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/EndToEndAndMigrationTests.cs`、`docs/delivery/deployment-and-migration.md`、`docs/testing/executions/exec-2026-12-11-t4-3-rc1-e2e.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-MIG-01`、`UI-07`、`T4.3-RC1`、`TC-UI-22`；证据见 [exec-2026-12-11-t4-3-rc1-e2e.md](../testing/executions/exec-2026-12-11-t4-3-rc1-e2e.md) §4。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **133/133** 全通过。
- **未完成项**：待 `DeepSeek-V4.1-Flash（High）` 二次独立复核；真实 BarTender 2016 联调、Windows 10/11 实窗、真实打印机实打、真实跨进程/两机断网与 GPU 均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 完成 T4.3-RC1（UI-07 BarTender 辅助迁移向导）与模拟队列 E2E 回归（待独立复核）

- **修改内容及原因**：落实已登记 P2 子项 `T4.3-RC1`（`UI-07`），新增 `MigrationWizardService` 与 `MigrationWizardDialog.xaml(.cs)` 并在 `MainWindow` 设计模式接入「迁移向导 (.btw)」（日常模式隐藏），实现严格只读解析样本副本（计算 SHA-256、绝不修改原文件）、显式标记 VBScript/多段/二进制 `.btw` 限制、强制人工确认风险项与首批起始号、禁止覆盖源文件及原子保存 `.albl` 草稿；新增 `EndToEndAndMigrationTests.cs` 覆盖 `TC-UI-22` 与模拟队列 `TC-E2E-01/02`；同步更新 `docs/delivery/deployment-and-migration.md` 第 3 节。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/MigrationWizardService.cs`、`src/AutoLabel.Desktop/Views/MigrationWizardDialog.xaml(.cs)`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/EndToEndAndMigrationTests.cs`、`docs/delivery/deployment-and-migration.md`、`docs/testing/executions/exec-2026-12-11-t4-3-rc1-e2e.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-MIG-01`、`UI-07`、`T4.3-RC1`、`TC-UI-22`、模拟队列 `TC-E2E-01/02`；证据见 [exec-2026-12-11-t4-3-rc1-e2e.md](../testing/executions/exec-2026-12-11-t4-3-rc1-e2e.md)。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **133/133**（含 `EndToEndAndMigrationTests` 2/2）全通过。
- **未完成项**：待 `DeepSeek-V4.1-Flash（High）` 独立复核；真实 BarTender 2016 联调（`TC-HW-05`）、Windows 10/11 实窗、真实打印机实打（`TC-HW-01~04`）、真实跨进程/两机断网与 GPU 均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — T2.4-RC4 独立复核通过（DeepSeek-V4.1-Flash High）：自动化放行进入 T4.3-RC1

- **修改内容及原因**：记录 `DeepSeek-V4.1-Flash（High）` 对 `T2.4-RC4` 的独立复核通过结论，M2 全部桌面端 RC 子项均已通过自动化独立复核，将下一步切换至 `T4.3-RC1`（`UI-07` 迁移向导）与自动化跨模块 E2E 回归。
- **受影响文档或功能**：`docs/governance/status-now.md`、`docs/governance/task-status.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-03`、`UI-02`、`T2.4-RC4`、`TC-UI-16`、`TC-UI-07`、`TC-VAL-14`；证据见 [exec-2026-12-11-t2-4-rc4.md](../testing/executions/exec-2026-12-11-t2-4-rc4.md)。
- **验证结果**：独立全量 Rebuild **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **131/131**（`CanvasSnapAndEditingTests` **3/3**）及 32/32 独立探针全通过。
- **未完成项**：Windows 10/11 实窗、整体端到端、真实打印机与 GPU 均未执行，未结项；非阻断项（非零校准偏移下网格坐标系确认、五类元素深拷贝/辅助线清零永久用例补强）留待实窗前确认；未执行 `git commit`/`git push`。

## 2026-12-11 — 完成 T2.4-RC4 参考网格、元素吸附、辅助线不输出与多选复制/删除（待独立复核与实窗验收）

- **修改内容及原因**：落实已登记 P1 子项 `T2.4-RC4`（`UI-02`），新增 `CanvasSnapAndEditService` 并接入 `DesignerCanvasInteractionController` 与 `MainWindow.xaml(.cs)`，提供参考网格叠层、拖动网格/元素边缘中心吸附与蓝色虚线辅助线（仅限 WPF 叠层，绝不进入 1bpp 打印位图；工程默认值显式标注待现场确认）、多选复制（独立 ID）/多选删除与单次撤销重做，并顺带补齐 `SetDesignMode` 按钮状态刷新；同步更新 `docs/delivery/user-manual.md` 第 3 节。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/CanvasSnapAndEditService.cs`、`src/AutoLabel.Desktop/Services/DesignerCanvasInteractionController.cs`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`、`docs/delivery/user-manual.md`、`docs/testing/executions/exec-2026-12-11-t2-4-rc4.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-DES-03`、`UI-02`、`T2.4-RC4`、`TC-UI-16`、`TC-UI-07`、`TC-VAL-14`；证据见 [exec-2026-12-11-t2-4-rc4.md](../testing/executions/exec-2026-12-11-t2-4-rc4.md)。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **131/131**（含 `CanvasSnapAndEditingTests` 3/3）全通过。
- **未完成项**：待 `DeepSeek-V4.1-Flash（High）` 独立复核；Windows 10/11 实窗、整体端到端、真实打印机与 GPU 均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — T2.4-RC3 独立复核通过（DeepSeek-V4.1-Flash High）：自动化放行进入 T2.4-RC4

- **修改内容及原因**：记录 `DeepSeek-V4.1-Flash（High）` 对 `T2.4-RC3` 的独立复核通过结论，修正 `status-now.md` 第 18 行旧残留文案，将下一步切换至 `T2.4-RC4`。
- **受影响文档或功能**：`docs/governance/status-now.md`、`docs/governance/task-status.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-03`、`UI-02`、`T2.4-RC3`、`TC-UI-12`；证据见 [exec-2026-12-11-t2-4-rc3.md](../testing/executions/exec-2026-12-11-t2-4-rc3.md)。
- **验证结果**：独立全量 Rebuild **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **128/128**（`ElementArrangementTests` **3/3**）及独立边界探针全通过。
- **未完成项**：Windows 10/11 实窗、整体端到端、真实打印机与 GPU 均未执行，未结项；非阻断建议（`SetDesignMode` 刷新排列按钮状态等）随 `T2.4-RC4` 一并补齐；未执行 `git commit`/`git push`。

## 2026-12-11 — 完成 T2.4-RC3 多选六向对齐与两向均匀分布（待独立复核与实窗验收）

- **修改内容及原因**：落实已登记 P1 子项 `T2.4-RC3`（`UI-02`），新增 `ElementArrangementService` 并在 `MainWindow.xaml(.cs)` 补齐六向对齐（左/水平居中/右/顶/垂直居中/底，需 `≥2` 元素）与两向等间距分布（水平/垂直，需 `≥3` 元素，两端位置与全部尺寸保持不变），实现数量不足自动禁用、单次操作单次撤销/重做、保存重开及日常打印模式只读保护；同步更新 `docs/delivery/user-manual.md` 第 3 节。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/ElementArrangementService.cs`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/ElementArrangementTests.cs`、`docs/delivery/user-manual.md`、`docs/testing/executions/exec-2026-12-11-t2-4-rc3.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-DES-03`、`UI-02`、`T2.4-RC3`、`TC-UI-12`（回归 `TC-UI-07`、`10`、`11`）；证据见 [exec-2026-12-11-t2-4-rc3.md](../testing/executions/exec-2026-12-11-t2-4-rc3.md)。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **128/128**（含 `ElementArrangementTests` 3/3）全通过。
- **未完成项**：待 `DeepSeek-V4.1-Flash（High）` 独立复核；Windows 10/11 实窗、整体端到端、真实打印机与 GPU 均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — T2.2-RC2 二次独立复核通过（DeepSeek-V4.1-Flash High）：自动化放行进入 T2.4-RC3

- **修改内容及原因**：记录 `DeepSeek-V4.1-Flash（High）` 对 `T2.2-RC2` D1/D2 修复的二次独立复核通过结论，修正 `status-now.md` 第 7 行残留文案并将下一步切换至 `T2.4-RC3`。
- **受影响文档或功能**：`docs/governance/status-now.md`、`docs/governance/task-status.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-PRT-04`、`UI-01`、`T2.2-RC2`、`TC-UI-15`、`TC-BATCH-09~11`；证据见 [exec-2026-12-11-t2-2-rc2.md](../testing/executions/exec-2026-12-11-t2-2-rc2.md)。
- **验证结果**：独立全量 Rebuild **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **125/125**（`MultiColumnLayoutTests` **4/4**）及独立对抗探针全通过。
- **未完成项**：Windows 10/11 实窗、整体端到端、真实多列打印机实打、跨进程/两机断网与 GPU 均未执行，未结项；非阻断 P3（固定模式 >6 排越界预览提示）留待后续；未执行 `git commit`/`git push`。

## 2026-12-11 — 修复 T2.2-RC2 独立复核 D1（>6 列显式截断提示）与 D2（超宽列数 O(1) 有界预览）

- **修改内容及原因**：响应 `DeepSeek-V4.1-Flash（High）` 复核指出的 D1/D2：当列数 >6 时，在 `MultiColumnLayoutPreviewService` 标题显式标注「仅示意前 6 列，共 N 列」，并在 `MainWindow` 每排末尾渲染 `… +K 列` 省略徽章（不再静默截断）；超 6 列或超 6 排统一使用 O(4×6) 有界预览合成并在预览前校验流水号位数上限；同步更新 `docs/delivery/user-manual.md` 第 2 节；将一致性口径准确限定为「在展示范围内逐槽一致，超出范围明确标注省略排数/列数，实际打印按完整列数与排数输出」。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/MultiColumnLayoutPreviewService.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/MultiColumnLayoutTests.cs`、`docs/delivery/user-manual.md`、`docs/testing/executions/exec-2026-12-11-t2-2-rc2.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-PRT-04`、`UI-01`、`T2.2-RC2`、`TC-UI-15`、`TC-BATCH-09~11`；证据见 [exec-2026-12-11-t2-2-rc2.md](../testing/executions/exec-2026-12-11-t2-2-rc2.md) §4。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **125/125**（`MultiColumnLayoutTests` 4/4）全通过。
- **未完成项**：待 `DeepSeek-V4.1-Flash（High）` 二次独立复核；实窗、整体端到端、真实多列打印机实打、跨进程/两机断网与 GPU 均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 完成 T2.2-RC2 多列落位示意与多列批次排布规则回归（待独立复核与实窗验收）

- **修改内容及原因**：落实已登记 P1 子项 `T2.2-RC2`（`UI-01`），新增 `MultiColumnLayoutPreviewService` 与 `MainWindow` 右侧 `MultiColumnLayoutCard`，与真实打印管线共用 `BatchDataExpander.Expand` + `PackIntoRows` 保证界面示意与打印输出 100% 一致（同号连续、末排留空、新任务从新排起、单列隐藏、大批量安全截断、预览不改文件与进度）；同步更新 `docs/delivery/user-manual.md` 第 2 节。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/MultiColumnLayoutPreviewService.cs`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/MultiColumnLayoutTests.cs`、`docs/delivery/user-manual.md`、`docs/testing/executions/exec-2026-12-11-t2-2-rc2.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-PRT-04`、`UI-01`、`T2.2-RC2`、`TC-UI-15`、`TC-BATCH-09~11`；证据见 [exec-2026-12-11-t2-2-rc2.md](../testing/executions/exec-2026-12-11-t2-2-rc2.md)。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **124/124**（含 `MultiColumnLayoutTests` 3/3）全通过。
- **未完成项**：待 `DeepSeek-V4.1-Flash（High）` 独立复核；Windows 10/11 实窗、整体端到端（`TC-E2E-01/02`）、真实多列热敏打印机实打（`TC-HW-03`）、真实跨进程/两机断网与 GPU 均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — T2.5-RC1 独立复核通过（DeepSeek-V4.1-Flash High）：自动化放行进入 T2.2-RC2

- **修改内容及原因**：记录 `DeepSeek-V4.1-Flash（High）` 对 `T2.5-RC1` 嵌套 `Segments` / `LastManualValues` 空值 fail-closed 及强制 Bind 失败回滚的独立复核结论，更新下一线程启动包至 `T2.2-RC2`。
- **受影响文档或功能**：`docs/governance/status-now.md`、`docs/governance/task-status.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-DES-01`、`REQ-VAL-01`、`REQ-FILE-01`、`T2.5-RC1`、`TC-UI-18`、`TC-UI-08`、`TC-VAL-03/11`；证据见 [exec-2026-12-11-t2-5-rc1.md](../testing/executions/exec-2026-12-11-t2-5-rc1.md)。
- **验证结果**：独立全量 Rebuild **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **121/121**（`PageSetupAndPaperCheckTests` **26/26**）及 7/7 独立对抗探针全通过。
- **未完成项**：Windows 10/11 实窗、校准测试页实机、整体端到端（`TC-E2E-01/02`）、真实打印机驱动/热敏实打/容差定标（`TC-HW-01`~`03`）、真实跨进程/两机断网与 GPU 测试均未执行，未结项；非阻断 P3 遗留（`ValidationAlertService` 内存污染集合防御判空、Barcode `segments` 空值常驻测试）留待后续顺带补齐；未执行 `git commit`/`git push`。

## 2026-12-11 — 补齐 T2.5-RC1 嵌套 Segments / LastManualValues 空值 fail-closed 与 Bind 失败回滚回归测试

- **修改内容及原因**：响应 `DeepSeek-V4.1-Flash（High）` 复核指出的嵌套 `Segments` 与 `LastManualValues` 空值阻断项，在 `AlblTemplateRepository.LoadAsync` 补齐 `TextElement`/`BarcodeElement.Segments` 集合与元素及 `RuntimeState.LastManualValues` 空值的 fail-closed 拦截（`TemplateCorrupted`）；在 `LabelValidator` 对 `Segments == null` 记入 `TemplateCorrupted`；在 `ValidationAlertService.ResolveTargets` 防御 `seg == null` 避免 `BuildSummary` 抛 NRE；在 `PageSetupAndPaperCheckTests` 新增包含强制 `BindLoadedTemplateToUi()` 失败回滚验证的回归用例。
- **受影响文档或功能**：`src/AutoLabel.Core/Storage/AlblTemplateRepository.cs`、`src/AutoLabel.Core/Validation/LabelValidator.cs`、`src/AutoLabel.Desktop/Services/ValidationAlertService.cs`、`tests/AutoLabel.Desktop.Tests/PageSetupAndPaperCheckTests.cs`、`docs/testing/executions/exec-2026-12-11-t2-5-rc1.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-FILE-01`、`REQ-DES-01`、`REQ-VAL-01`、`T2.5-RC1`；证据见 [exec-2026-12-11-t2-5-rc1.md](../testing/executions/exec-2026-12-11-t2-5-rc1.md) §7。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`Desktop.Tests` **121/121**（含 `PageSetupAndPaperCheckTests` 26/26）、`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14** 全通过。
- **未完成项**：待 `DeepSeek-V4.1-Flash（High）` 复核确认放行进入 `T2.2-RC2`；实窗、校准测试页实机、整体端到端、真实打印机驱动/实机、跨进程/两机断网与 GPU 均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 关闭 T2.5-RC1 二次复核深层 null fail-closed 与打开失败回滚阻断项（待终次独立复核）

- **修改内容及原因**：响应 `DeepSeek-V4.1-Flash（High）` 二次独立复核指出的深层 null fail-closed 阻断项，补齐 `AlblTemplateRepository.LoadAsync` 对 `Fields`/`Elements` 数组元素、`RuntimeState` 字典及条目 null 与 `Page`/`CalibrationOffset` 非有限数值的 fail-closed 校验；加固 `LabelValidator` 对 null 字段/元素/段的防御校验；在 `MainWindow.OpenTemplateFileAsync` 增加 `BindLoadedTemplateToUi()` 失败时的状态回滚；修正 `< 5e-7` 负偏移 `-0` 格式化；新增 `tests/AutoLabel.Desktop.Tests/AssemblyInfo.cs` 禁用 WPF STA 测试并行消除 `Application.LoadComponent` 资源加载竞争。
- **受影响文档或功能**：`src/AutoLabel.Core/Storage/AlblTemplateRepository.cs`、`src/AutoLabel.Core/Validation/LabelValidator.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`src/AutoLabel.Desktop/Services/PageSetupService.cs`、`src/AutoLabel.Desktop/Views/PageSetupDialog.xaml.cs`、`tests/AutoLabel.Desktop.Tests/AssemblyInfo.cs`、`tests/AutoLabel.Desktop.Tests/PageSetupAndPaperCheckTests.cs`、`docs/testing/executions/exec-2026-12-11-t2-5-rc1.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-FILE-01`、`REQ-DES-01`、`REQ-VAL-01`、`T2.5-RC1`、`TC-UI-18`、`TC-VAL-03/11`；证据见 [exec-2026-12-11-t2-5-rc1.md](../testing/executions/exec-2026-12-11-t2-5-rc1.md) §6。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`Desktop.Tests` **120/120**（含 `PageSetupAndPaperCheckTests` 25/25）、`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14** 全通过。
- **未完成项**：待 `DeepSeek-V4.1-Flash（High）` 终次复核确认放行进入 `T2.2-RC2`；实窗、校准测试页实机、整体端到端、真实打印机驱动/实机、跨进程/两机断网与 GPU 均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 修复 T2.5-RC1 独立复核 P1 fail-closed 与 P2/P3 边界项（待二次独立复核与实窗验收）

- **修改内容及原因**：响应 `DeepSeek-V4.1-Flash（High）` 首轮独立复核指出的 P1 fail-closed 缺口与 P2/P3 风险：先按 TDD 在 `PageSetupAndPaperCheckTests.cs` 新增 4 项失败用例（4/4 红灯），再实施最小修复——`AlblTemplateRepository.LoadAsync` 与 `LabelValidator.ValidateBeforeExpand` 对 `null` 偏移/页面/字段/元素 fail-closed 返回 `TemplateCorrupted`；`MainWindow.OpenTemplateFileAsync` 失败时保留原有效模板状态；`MainWindow.ExecutePrintAsync` 依据设计指纹拦截未保存的页面设置/设计修改（避免静默按磁盘旧配置打印）；`LabelValidator` 与 `PageSetupService` 增加基于设备/参考 DPI 的像素可表示与列数防 OOM 安全边界（不编造 1~6 列等业务上限）；`PageSetupDialog` 保留高精度、消除 `-0` 文案、非法输入清空陈旧驱动卡片、超 6 列示意图注明仅示意前 6 列、行间距标注预留，弹窗取消后同步刷新主界面驱动状态；同步更新 `docs/delivery/user-manual.md` 并明示工程暂定 `1.0 mm` 容差当前仍在门禁生效。
- **受影响文档或功能**：`src/AutoLabel.Core/Storage/AlblTemplateRepository.cs`、`src/AutoLabel.Core/Validation/LabelValidator.cs`、`src/AutoLabel.Desktop/Services/PageSetupService.cs`、`src/AutoLabel.Desktop/Views/PageSetupDialog.xaml(.cs)`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/PageSetupAndPaperCheckTests.cs`、`docs/delivery/user-manual.md`、`docs/testing/executions/exec-2026-12-11-t2-5-rc1.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-DES-01`、`REQ-VAL-01`、`REQ-FILE-01`、`T2.5-RC1`、`TC-UI-18`、`TC-UI-08`、`TC-VAL-03`、`TC-VAL-11`；证据见 [exec-2026-12-11-t2-5-rc1.md](../testing/executions/exec-2026-12-11-t2-5-rc1.md) §5。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **119/119**、`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Sdk.Net472Tests` **14/14** 全通过。
- **未完成项**：待 `DeepSeek-V4.1-Flash（High）` 二次独立复核；Windows 10/11 实窗、校准测试页实机、整体端到端（`TC-E2E-01/02`）、真实打印机驱动/纸张容差定标（`TC-HW-01`~`03`）、真实跨进程/两机断网与 GPU 测试均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 调整模型分工：以 DeepSeek-V4.1-Flash（High）替代 Codex 6.1 Terra（Medium）

- **修改内容及原因**：因 Codex 触及配额上限，按用户要求将项目治理约定中的任务拆解与任务监督模型由 `Codex 6.1 Terra（Medium）` 调整为 `DeepSeek-V4.1-Flash（High）`，开发实现继续由 `Gemini 4 Neon（Medium）` 承担；历史记录保持原样不改写。
- **受影响文档或功能**：`AGENTS.md`、`docs/governance/workflow.md`、`docs/governance/task-plan.md`、`docs/governance/status-now.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：过程治理与协作分工调整，不涉及产品代码、需求或测试结果变更；当前待独立复核项仍为 `T2.5-RC1`。
- **验证结果**：已核对 `AGENTS.md`、`workflow.md`、`task-plan.md`、`status-now.md` 同步一致；未重新运行产品测试。
- **未完成项**：`T2.5-RC1` 独立复核（转由 `DeepSeek-V4.1-Flash（High）` 承接）及既有未执行门禁（实窗、整体端到端、真实设备/跨进程/两机断网/GPU）均维持待验。

## 2026-12-11 — 完成 T2.5-RC1 页面设置、正负偏移校准与整排驱动纸张核对（待独立复核与实窗验收）

- **修改内容及原因**：落实已登记 P1 子项 `T2.5-RC1`（`UI-03`），补齐单张标签尺寸、多列排布（`≥1`）与列/行间距、正负整体打印偏移保存重开、偏移仅作用于渲染输出而不修改元素设计坐标，以及整排纸张尺寸与打印机驱动核对、不可获取/不符时禁止提交并提供可理解引导的能力；遵循 PRD 与现场待定边界，不从 Stitch 原图编造已确认容差或列数上限，未实测的校准测试页保持禁用不冒充完成。先按 TDD 新增 `PageSetupAndPaperCheckTests.cs`（20 项）确认红灯（46 个编译错误），再新增 `PageSetupService`、按 Stitch `UI-03` 升级 `PageSetupDialog.xaml(.cs)`、增强 `LabelValidator` 对无效页面/偏移与非正驱动纸张的防御校验，并更新 `MainWindow.xaml.cs` 接线与主界面驱动整排尺寸实时预警；同步更新 `docs/delivery/user-manual.md` 第 3 节。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/PageSetupService.cs`、`src/AutoLabel.Desktop/Views/PageSetupDialog.xaml`、`src/AutoLabel.Desktop/Views/PageSetupDialog.xaml.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`src/AutoLabel.Core/Validation/LabelValidator.cs`、`tests/AutoLabel.Desktop.Tests/PageSetupAndPaperCheckTests.cs`、`docs/delivery/user-manual.md`、`docs/testing/executions/exec-2026-12-11-t2-5-rc1.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-DES-01`、`REQ-VAL-01`、`REQ-AUTH-01`、`REQ-FILE-01`、`UI-03`、`T2.5-RC1`、`TC-UI-18`、`TC-UI-08`、`TC-VAL-03`、`TC-VAL-11`；证据见 [exec-2026-12-11-t2-5-rc1.md](../testing/executions/exec-2026-12-11-t2-5-rc1.md)。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **115/115**、`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗（`TC-UI-18`、`TC-UI-08`、`UI-03`）、校准测试页实机验证、整体端到端（`TC-E2E-01/02`）、真实打印机驱动读取/纸张容差定标（`TC-HW-01`~`03`）、真实跨进程多客户端并发/两机共享断网及 GPU 环境测试均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 标签元素属性独立复核

- 检查属性与绑定应用，关联 REQ-DES-02/04、TC-UI-17；独立运行 Desktop.Tests 95/95 通过。
- 实窗、整体与硬件测试未执行；继续 T2.5-RC1。

## 2026-12-11 — 完成 T2.4-RC5 六类元素样式、四向旋转、条码码制/HRI 与内容属性编辑（待独立复核与实窗验收）

- **修改内容及原因**：落实已登记 P1 子项 `T2.4-RC5`（`UI-02`），补齐模板设计器右侧属性检查器对六类画布元素及文字/条码/图片/线框全部已确认模型属性的编辑、校验与持久化能力，不引入任何示意数值或未确认清晰度阈值。先按 TDD 新增 `ElementPropertiesAndStylesTests.cs` 确认红灯（6/6 失败），再新增 `ElementPropertyService` 并更新 `MainWindow.xaml(.cs)`：支持文字（Windows 本机已安装字体且保留既有模板缺失字体名、字号、粗体、斜体、对齐、行距、自动换行）、条码（全部 12 种已确认码制与 HRI 显示/隐藏、上/下方位置、字号、字体）、文字/条码/图片四向旋转（`0°/90°/180°/270°`，线框隐藏旋转并保留历史值）、内嵌图片（资源名、保持宽高比、更换图片并去重）、分隔线（水平/垂直、线宽）及边框（线宽、圆角半径）编辑与保存重开；非法属性值在推入撤销栈前拦截；无效码制数据在提交打印队列前以 `BarcodeDataInvalid` 拦截且不推进进度；修改、取消、撤销、重做均保留多段组合与流水号进度；日常打印模式保持严格只读；同步更新 `docs/delivery/user-manual.md` 第 3 节。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/ElementPropertyService.cs`、`src/AutoLabel.Desktop/MainWindow.xaml`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/ElementPropertiesAndStylesTests.cs`、`docs/delivery/user-manual.md`、`docs/testing/executions/exec-2026-12-11-t2-4-rc5.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-DES-02`、`REQ-DES-04`、`REQ-AUTH-01`、`REQ-DES-01`、`REQ-VAL-02`、`UI-02`、`T2.4-RC5`、`TC-UI-17`、`TC-VAL-09~13`、`TC-UI-08`；证据见 [exec-2026-12-11-t2-4-rc5.md](../testing/executions/exec-2026-12-11-t2-4-rc5.md)。
- **验证结果**：`dotnet build AutoLabel.sln --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **95/95**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Core.Tests` **33/33** 全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗（`TC-UI-17`、`TC-UI-08`、`UI-02`）、整体端到端（`TC-E2E-01/02`）、真实热敏打印机/驱动实测（`TC-HW-01`~`03`）、真实跨进程多客户端并发/两机共享断网及 GPU 环境测试均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 模板保存并发修复独立复核

- 核对锁内重读和运行态合并，关联 REQ-FILE-04、TC-FILE-08；独立运行 Desktop.Tests 88/88 通过。
- 真实跨进程、实窗、整体与硬件测试未执行；继续 T2.4-RC5。

## 2026-12-11 — 修复 T2.1-RC1 设计器锁内最新状态合并、外部替换 fail-closed 与另存进度继承缺陷（待二次独立复核与实窗验收）

- **修改内容及原因**：响应 `T2.1-RC1` 监督独立复核指出的关键数据安全缺陷——`MainWindow.SaveCurrentTemplateAsync` 与同路径 `SaveAsTemplateAsync` 获取模板锁后直接写回打开时缓存的 `_currentLoaded`（含旧 `RuntimeState`），可能覆盖并发打印已落盘的流水号进度（含正常推进与按 `REQ-PRT-02` 手改更低值）与 `LastManualValues` 导致重复流水号；外部替换/设计变更/损坏/高版本文件未在锁内拦截；不同路径另存为未读取原文件最新已保存进度。先按 TDD 在 `DesignModeAndTemplateSaveTests.cs` 新增 5 项基于真实 `AlblTemplateRepository`、`CrossProcessTemplateLockProvider`、`PrintPipeline` 与 WPF STA `MainWindow` 的可控测试确认红灯（5/5 失败）；再做最小修复：新增 `DesignerTemplateSaveService` 负责规范路径比较、设计态指纹计算、按目标字段定义裁剪合并磁盘权威 `RuntimeState`（严禁取最大值替代业务语义）、锁内 `TemplateId` 与设计态指纹冲突 fail-closed 检出及独立 `TemplateId` 另存副本构造；在 `MainWindow` 维护 `_loadedDesignFingerprint`，使覆盖保存与同路径另存为在锁内 `LoadAsync` 后合并落盘并刷新 UI，不同路径另存为在源文件存在且同 `TemplateId` 时锁内读取最新运行态继承（源损坏/高版本 fail-closed）并保持原文件不变与身份隔离；同步更新 `docs/design/architecture.md` §2.2 与 `docs/delivery/user-manual.md` 第 3 节。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/DesignerTemplateSaveService.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/DesignModeAndTemplateSaveTests.cs`、`docs/design/architecture.md`、`docs/delivery/user-manual.md`、`docs/testing/executions/exec-2026-12-11-t2-1-rc1.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-FILE-02`、`REQ-FILE-04`、`REQ-PRT-02`、`REQ-DES-05`、`T2.1-RC1`、`TC-FILE-02/04/05/06/08/09`；证据见 [exec-2026-12-11-t2-1-rc1.md](../testing/executions/exec-2026-12-11-t2-1-rc1.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` 与 `net472` x86 构建均 **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **88/88**、`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Sdk.Net472Tests`（x64 **14/14**、x86 **14/14**）全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗（`TC-UI-01/02/09`、`UI-01`/`UI-02`）、真实跨进程多客户端并发（`TC-FILE-08`/`13`）、真实两机共享断网（`TC-FILE-05`）、整体端到端（`TC-E2E-01/02`）、真实热敏打印机/驱动实测（`TC-HW-01`~`03`）及 GPU 环境测试均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 模板保存进度并发独立复核

- 发现设计器覆盖保存可能把缓存进度写回而覆盖其他进程的最新进度，关联 REQ-FILE-04、REQ-PRT-02、TC-FILE-08；登记 T2.1-RC1 待修复。
- 独立 Desktop.Tests 83/83、Core.Tests 33/33 通过但未覆盖此竞态；实窗、真实跨进程和整体未执行。[执行记录](../testing/executions/exec-2026-12-11-t2-1-rc1.md)。

## 2026-12-11 — 完成 T2.1-RC1 双模式权限、密码安全与模板保存/另存回归复核与修复（待独立复核与实窗验收）

- **修改内容及原因**：按 `T2.1-RC1`（`UI-01`/`UI-02`）逐项核验现有实现与测试，发现 5 处缺口：① `MainWindow` 覆盖保存/另存为未取得跨进程模板锁（违背 `.albl` 写入须经跨进程命名 `Mutex` + 原子替换红线）；② 另存为新路径沿用原 `TemplateId` 导致原模板与副本本机打印机记忆键碰撞且未更新窗口标题，保存/另存失败未兜底非 `AutoLabelException` 与状态栏刷新；③ `MainWindow.OnToggleModeClick` 未捕获损坏 `config.json` 触发的 fail-closed 异常；④ `LocalAppConfigService.ResetDesignPassword` 先 `Load()` 导致无法恢复已损坏的 `config.json`，且 `Save` 非原子写；⑤ 默认第 0 项打印机未切换时打印成功后未被记入本机配置，图片导入在校验前推入撤销快照且未脱敏 IO 异常。先按 TDD 在 `LocalAppConfigServiceTests.cs` 补充损坏配置重置失败用例（退出 1）并新增 `DesignModeAndTemplateSaveTests.cs`（5 项 WPF STA + 真实仓储/锁/配置端到端回归用例，21 个编译错误确认红灯），再完成最小修复并同步 `docs/delivery/user-manual.md` 第 1、3 节。
- **受影响文档或功能**：`src/AutoLabel.Core/Configuration/LocalAppConfigService.cs`、`src/AutoLabel.Desktop/Services/UndoRedoManager.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Core.Tests/LocalAppConfigServiceTests.cs`、`tests/AutoLabel.Desktop.Tests/DesignModeAndTemplateSaveTests.cs`、`docs/delivery/user-manual.md`、`docs/testing/executions/exec-2026-12-11-t2-1-rc1.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-AUTH-01`、`REQ-AUTH-02`、`REQ-FILE-01`、`REQ-FILE-02`、`REQ-FILE-03`、`UI-01`、`UI-02`、`T2.1-RC1`、`TC-UI-01/02/09`、`TC-FILE-01~03/06/07/09`；证据见 [exec-2026-12-11-t2-1-rc1.md](../testing/executions/exec-2026-12-11-t2-1-rc1.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` 与 `net472` x86 构建均 **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **83/83**、`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Sdk.Net472Tests`（x64 **14/14**、x86 **14/14**）全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗（`TC-UI-01/02/09`、`UI-01`/`UI-02`）、真实跨进程多客户端并发（`TC-FILE-08`/`13`）、真实两机共享断网（`TC-FILE-05`）、整体端到端（`TC-E2E-01/02`）、真实热敏打印机/驱动实测（`TC-HW-01`~`03`）及 GPU 环境测试均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 取消状态修复独立复核

- 核对固定与流水号模式提交状态，关联 REQ-PRT-02、TC-UI-06/21；独立运行 Desktop.Tests 78/78 通过。
- 真实队列、实窗、整体与硬件测试未执行；继续 T2.1-RC1。

## 2026-12-11 — 修复 T2.3-RC2 固定模式与队列提交阶段取消状态区分（待三次复核与实窗验收）

- **修改内容及原因**：响应 `T2.3-RC2` 二次独立复核指出的缺陷——固定内容/SDK 模式下 `serialPersisted=false` 并不代表未执行 `_backend.SubmitAsync`，后端进入提交后抛 `OperationCanceledException` 时 UI 误报「未提交至打印队列」，可能误导重复打印。先按 TDD 在 `ValidationAlertAndGuidanceTests.cs` 使用真实 `AlblTemplateRepository`、可控 `FakePrintBackend` 与 WPF STA 复现固定内容模式提交前/提交中取消并确认红灯（提交中取消用例失败，UI 错误提示未提交）；再做最小修复：在 `PrintPipelineResult` 与 `PrintPipelineCanceledException` 新增独立 `SubmissionAttempted` 属性，进入 `_backend.SubmitAsync` 前先检 `ct.ThrowIfCancellationRequested()` 再置 `submissionAttempted = true`，在 `serialPersisted || submissionAttempted` 时抛出脱敏的 `PrintPipelineCanceledException : OperationCanceledException`（维持 SDK `OperationCanceledException` 兼容语义且不泄露后端路径/堆栈），两者皆为 `false` 时原样传播 `OperationCanceledException`；`MainWindow.ExecutePrintAsync` 按 `(SubmissionAttempted, SerialProgressPersisted)` 独立提示——进入提交后取消明确告知队列结果不确定并提示检查打印机队列、绝不误报未提交，提交前取消可明确提示未提交，进度标记独立准确并按需重载最新进度与恢复交互；同步更新 `docs/delivery/user-manual.md` 第 4 节。
- **受影响文档或功能**：`src/AutoLabel.Printing/PrintPipeline.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/ValidationAlertAndGuidanceTests.cs`、`tests/AutoLabel.Sdk.Net472Tests/Program.cs`、`docs/delivery/user-manual.md`、`docs/testing/executions/exec-2026-12-11-t2-3-rc2.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-PRT-02`、`TC-UI-06`、`TC-UI-21`、SDK 取消契约；证据见 [exec-2026-12-11-t2-3-rc2.md](../testing/executions/exec-2026-12-11-t2-3-rc2.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` 与 `net472` x86 构建均 **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **78/78**、`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Sdk.Net472Tests`（x64 **14/14**、x86 **14/14**）全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗（`TC-UI-21`、`TC-UI-06`、`UI-06`）、真实驱动与热敏打印机/Windows Spooler 队列及清晰度实测（`TC-HW-01`~`03`）、真实两机共享断网（`TC-FILE-05`）、真实跨进程并发、整体端到端（`TC-E2E-01/02`）及 GPU 环境测试均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 固定打印取消状态独立复核

- 独立 Desktop.Tests 76/76 通过；发现固定模式提交期间取消可能错误显示未提交，关联 REQ-PRT-02、TC-UI-06/21，登记待修复。
- 实窗、真实队列和整体测试未执行；见 [执行记录](../testing/executions/exec-2026-12-11-t2-3-rc2.md)。

## 2026-12-11 — 修复 T2.3-RC2 进度落盘前/后取消异常与 Dispatcher 异步重检传播（待二次复核与实窗验收）

- **修改内容及原因**：响应 `T2.3-RC2` 独立复核指出的进度落盘后 `SubmitAsync` 抛 `OperationCanceledException` 直接向上传播导致界面不能可靠告知进度已保存并重载，以及 `Dispatcher.BeginInvoke` 中 `async void` 异常传播风险。先按 TDD 在 `ValidationAlertAndGuidanceTests.cs` 使用真实 `AlblTemplateRepository`、可控 `FakePrintBackend` 与 WPF STA 复现落盘前/后取消两路径并确认红灯（2 项失败）；再在不破坏 SDK 已有取消契约前提下最小修复：`PrintPipeline` 新增 `PrintPipelineCanceledException : OperationCanceledException`（带 `SerialProgressPersisted`），落盘前与 SDK 模式（`SdkFixedSerial`）保持原样抛出 `OperationCanceledException`，仅落盘后提交阶段取消时记录诊断日志并抛出脱敏的 `PrintPipelineCanceledException(SerialProgressPersisted = true)`；`MainWindow.ExecutePrintAsync` 捕获并区分两路径——落盘后明确告知提交结果不确定、进度已保存不回退并重载最新进度与恢复交互，落盘前仅告知已取消未提交且绝不声称已保存；消除 `Dispatcher.BeginInvoke(new Action(async () => ...))` 未捕获异常传播，改由 `ScheduleRevalidatePrint()` → `ExecuteRevalidatePrintSafeAsync()` 统一捕获脱敏；对外错误严格脱敏无路径/堆栈泄露。
- **受影响文档或功能**：`src/AutoLabel.Printing/PrintPipeline.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/{ValidationAlertAndGuidanceTests,DailyPrintWorkbenchTests}.cs`、`tests/AutoLabel.Sdk.Net472Tests/Program.cs`、`docs/testing/executions/exec-2026-12-11-t2-3-rc2.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-PRT-02`、`TC-UI-06`、`TC-UI-21`、SDK 取消契约；证据见 [exec-2026-12-11-t2-3-rc2.md](../testing/executions/exec-2026-12-11-t2-3-rc2.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` 与 `net472` x86 构建均 **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **76/76**、`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Sdk.Net472Tests`（x64 **12/12**、x86 **12/12**）全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗（`TC-UI-21`、`TC-UI-06`、`UI-06`）、真实驱动与热敏打印机/Windows Spooler 队列及清晰度实测（`TC-HW-01`~`03`）、真实两机共享断网（`TC-FILE-05`）、真实跨进程并发、整体端到端（`TC-E2E-01/02`）及 GPU 环境测试均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 打印校验引导独立复核

- 独立 Desktop.Tests 72/72 通过；发现进度落盘后取消异常可能缺少状态提示，关联 REQ-PRT-02、TC-UI-06/21，登记待验证。
- 实窗、真实队列与整体测试未执行；见 [执行记录](../testing/executions/exec-2026-12-11-t2-3-rc2.md)。

## 2026-12-11 — 实现 T2.3-RC2 打印前校验拦截与引导（UI-06）及自动化验证（待独立复核与实窗验收）

- **修改内容及原因**：落实已登记 P0 子项 `T2.3-RC2`（`UI-06`），沿用 Stitch `UI-06` 设计与既有暂定工程阈值完成可理解、可定位的前置校验提示与纠正后重新校验闭环：先按 TDD 在 `ValidationAlertAndGuidanceTests.cs` 新增 6 项基于真实交互路径、`AlblTemplateRepository` 与 `FakePrintBackend` 的失败测试确认红灯（42 个编译错误），再做最小实现。新增 `ValidationAlertService`（四类卡片分类、字段/元素/字体/打印机/仅文件名定位、模板与驱动纸张尺寸对比、非破坏性文件权限重检），升级 `ValidationAlertWindow`（`UI-06` 卡片与「查看字体安装指引」「打开打印首选项」「定位到输入项/元素」「重新检测文件权限」「返回修改」「重新校验并打印」），在 `MainWindow` 接入打开模板即检缺失字体、目标定位与重新校验闭环，补全 `DailyPrintWorkbenchService.SanitizeErrorMessage` 全错误码兜底与路径/堆栈脱敏，修正 `PrintPipeline.ExecuteAsync` 中 `serialPersisted` 严格在原子落盘成功后置 `true` 且队列拒绝或提交抛异常后不丢失已落盘标记（不回退进度），并同步 `docs/delivery/user-manual.md` 第 4 节。
- **受影响文档或功能**：`src/AutoLabel.Printing/PrintPipeline.cs`、`src/AutoLabel.Desktop/Services/{DailyPrintWorkbenchService,ValidationAlertService}.cs`、`src/AutoLabel.Desktop/Views/ValidationAlertWindow.xaml(.cs)`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/ValidationAlertAndGuidanceTests.cs`、`docs/delivery/user-manual.md`、`docs/testing/executions/exec-2026-12-11-t2-3-rc2.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-VAL-01`~`03`、`REQ-FILE-04`、`UI-06`、`T2.3-RC2`、`TC-UI-21`、`TC-VAL-01`~`08`/`15`、`TC-FILE-04`/`05`、`TC-UI-06`；证据见 [exec-2026-12-11-t2-3-rc2.md](../testing/executions/exec-2026-12-11-t2-3-rc2.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **72/72**、`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Sdk.Net472Tests`（`net472` x64 **10/10**、x86 **10/10**）全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗验收（`TC-UI-21`、`UI-06`）、真实热敏打印机驱动纸张读取与清晰度实测（`TC-HW-01`~`03`，阈值待 M4 实机定标）、真实两机共享断网（`TC-FILE-05`）、真实跨进程并发、整体端到端（`TC-E2E-01/02`）及 GPU 环境测试均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 流水号确认竞态修复独立复核

- 核对确认与锁内规则/进度匹配，关联 REQ-DES-05、TC-BATCH-04~06；独立运行 Desktop.Tests 66/66、Core.Tests 33/33 通过。
- 真实跨进程、实窗、整体与硬件测试未执行；继续 T2.3-RC2。

## 2026-12-11 — 修复 T2.6-RC2 锁内流水号确认绑定安全缺陷（待二次复核与实窗验收）

- **修改内容及原因**：响应 `T2.6-RC2` 独立复核指出的竞态安全缺陷——UI 按缓存规则/进度决定是否要求确认并始终传入 `ManualSerialStarts`，而 `PrintPipeline` 锁内重载模板后 `BatchDataExpander` 将 `ManualSerialStarts` 含字段视为已确认，导致外部修改前后缀/缩位可绕过人工核实，或在途进度变动可误用旧确认。先按 TDD 在 `SerialRuleAndMultiSegmentTests.cs` 新增可控真实 `AlblTemplateRepository` + 锁内重载 + `FakePrintBackend` 复现用例确认红灯，再做最小修复：新增 `SerialRuleConfirmation` 与 `PrintExecutionPlan.SerialRuleConfirmations`，将确认严格绑定锁内当前规则与进度快照，禁止以 `ManualSerialStarts` 替代确认并使在途进度/规则变动后的旧确认失效（返回 `SerialConfirmationRequired`、文件进度不变、提交次数 0）；UI 收到拦截后重载磁盘状态供操作员核实当前规则再打印；保持单独增位延续、`FixedContent` 拦截与 `SdkFixedSerial` 双目标契约不变，不引入未确认阈值。
- **受影响文档或功能**：`src/AutoLabel.Core/Batch/{BatchModels,SerialRuleChangeEvaluator,BatchDataExpander}.cs`、`src/AutoLabel.Printing/PrintPipeline.cs`、`src/AutoLabel.Desktop/Services/DailyPrintWorkbenchService.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Core.Tests/BatchDataExpanderTests.cs`、`tests/AutoLabel.Desktop.Tests/SerialRuleAndMultiSegmentTests.cs`、`docs/design/architecture.md`、`docs/testing/test-cases.md`、`docs/testing/executions/exec-2026-12-11-t2-6-rc2.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-DES-05`、`REQ-SDK-01/03`、`T2.6-RC2`、`TC-BATCH-04~06`、`TC-UI-20`、`TC-SDK-01~12`；证据见 [exec-2026-12-11-t2-6-rc2.md](../testing/executions/exec-2026-12-11-t2-6-rc2.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Desktop.Tests` **66/66**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Sdk.Net472Tests`（`net472` x64 **10/10**、x86 **10/10**）全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗（`TC-UI-20`）、真实跨进程多客户端并发、整体端到端（`TC-E2E-01/02`）、真实热敏打印机/驱动队列、两机共享断网及 GPU 环境测试均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 流水号确认跨进程独立复核

- 发现缓存状态的人工确认与锁内重载规则之间可能出现竞态，关联 REQ-DES-05、TC-BATCH-04~06；登记 T2.6-RC2 待修复。
- 独立 Desktop.Tests 65/65 通过但未覆盖此竞态；实窗、整体及实机未执行。[执行记录](../testing/executions/exec-2026-12-11-t2-6-rc2.md)。

## 2026-12-11 — 实现 T2.6-RC2 流水号规则与多段有序组合及自动化验证（待复核与实窗验收）

- **修改内容及原因**：落实已登记 P0 子项 `T2.6-RC2`（`UI-04`/`UI-02`），沿用 Stitch 设计实现流水号字段前缀、后缀、1~18 位数字位数（含 `-`/`+` 调整）与初始起始号配置、对象多段有序组合（固定文本与字段添加/删除/上移下移排序、多对象字段复用、无效字段引用拦截、取消恢复原值），以及打印前流水号规则变更人工核实拦截（前后缀变更或缩位须核实确认、取消确认与超位拦截、单独增位延续补零、已有进度不因修改初始号重置、设计期修改与打印提交严格分离且不自动回退/改写历史进度、日常模式只读）。先按 TDD 新增 4 项 Desktop STA/服务用例与 1 项 Core 前置校验用例确认红灯，再实施最小实现。
- **受影响文档或功能**：`src/AutoLabel.Core/Batch/SerialRuleChangeEvaluator.cs`、`src/AutoLabel.Core/Validation/LabelValidator.cs`、`src/AutoLabel.Desktop/Services/FieldConfigurationService.cs`、`src/AutoLabel.Desktop/Services/DailyPrintWorkbenchService.cs`、`src/AutoLabel.Desktop/Views/FieldManagementDialog.xaml(.cs)`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/SerialRuleAndMultiSegmentTests.cs`、`tests/AutoLabel.Core.Tests/CrossProcessLockAndValidationTests.cs`、`docs/testing/executions/exec-2026-12-11-t2-6-rc2.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-DES-04`、`REQ-DES-05`、`UI-04`、`UI-02`、`T2.6-RC2`、`TC-UI-20`、`TC-BATCH-01/02/04~06`、`TC-VAL-13`；证据见 [exec-2026-12-11-t2-6-rc2.md](../testing/executions/exec-2026-12-11-t2-6-rc2.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **65/65**、`AutoLabel.Core.Tests` **32/32**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗验收（`TC-UI-20`）、整体端到端（`TC-E2E-01/02`）、真实热敏打印机/驱动队列、`net472` x86/x64 探针、跨进程/两机断网及 GPU 环境测试均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 字段默认格式修复独立复核

- 核对旧模板空日期/时间格式的默认处理，关联 REQ-DES-04、TC-UI-19；独立运行 Desktop.Tests 61/61 通过。
- 实窗、整体和硬件测试未执行；下一项 T2.6-RC2。

## 2026-12-11 — 修复 T2.6-RC1 旧模板日期/时间空格式兼容性缺陷（待二次复核与实窗验收）

- **修改内容及原因**：响应 `T2.6-RC1` 独立复核意见，核对 `BatchDataExpander` 与 `LabelValidator` 对 `CurrentDate`/`CurrentTime` `null`/空白格式采用默认 `yyyyMMdd` / `HH:mm:ss`，而 `FieldConfigurationService.ValidateDateTimeFieldInput` 拒绝空格式导致合法旧模板编辑其他字段无法应用。先按 TDD 在 `FieldConfigurationTests.cs` 新增基于真实 `AlblTemplateRepository` 的旧模板加载、编辑其他字段、应用保存重开及展开回归用例确认红灯，再做最小统一：`BatchDataExpander` 抽出 `DefaultDateFormat`/`DefaultTimeFormat` 常量且原展开行为不变，`FieldConfigurationService` 新增 `GetEffectiveDateTimeFormat` 并在 `ValidateDateTimeFieldInput` 中对 `null`/空白回退默认格式校验预览、继续拒绝非法非空格式，`FieldManagementDialog` 应用时保留空白格式为 `null` 并在列表与 `MainWindow` 数据源列表展示有效格式。未破坏旧模板、多对象引用、自定义日期时间格式或引入未确认需求。
- **受影响文档或功能**：`src/AutoLabel.Core/Batch/BatchDataExpander.cs`、`src/AutoLabel.Desktop/Services/FieldConfigurationService.cs`、`src/AutoLabel.Desktop/Views/FieldManagementDialog.xaml.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/FieldConfigurationTests.cs`、`docs/testing/executions/exec-2026-12-11-t2-6-rc1.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-DES-04`、`TC-UI-19`、`T2.6-RC1`；证据见 [exec-2026-12-11-t2-6-rc1.md](../testing/executions/exec-2026-12-11-t2-6-rc1.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **61/61**、`AutoLabel.Core.Tests` **31/31**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗验收（`TC-UI-19`）、整体端到端（`TC-E2E-01/02`）、真实热敏打印机/驱动队列、`net472` 探针、跨进程/两机断网及 GPU 环境测试均未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 字段配置兼容性独立复核

- 发现旧模板日期/时间空格式在展开器与字段管理界面中处理不一致，关联 REQ-DES-04、TC-UI-19，待修复；Desktop.Tests 60/60、Core.Tests 31/31 独立通过。
- 实窗和整体测试未执行，见 [执行记录](../testing/executions/exec-2026-12-11-t2-6-rc1.md)。

## 2026-12-11 — 实现 T2.6-RC1 字段与数据源配置及自动化验证（待复核与实窗验收）

- **修改内容及原因**：落实已登记 P0 子项 `T2.6-RC1`（`UI-04`/`UI-02`），在设计模式下支持配置人工输入字段（必填、正整数定长、SDK 专用字段名且不限字符类型）、固定值、当前日期（无偏移，自定义格式）与当前时间（自定义格式），支持多对象（文字与条码）引用与复用同一字段、`.albl` 保存重开保持、无效规则明确提示并阻止应用/打印，以及日常打印模式不可编辑。未扩展 `T2.6-RC2` 流水号规则编辑与多段有序组合编辑器，既有流水号字段与多段组合元素均只读/原样保留。先写 5 项 WPF STA 用例与 1 项 Core 非法规则前置校验用例确认红灯，再实施最小实现。
- **受影响文档或功能**：`src/AutoLabel.Core/Validation/LabelValidator.cs`、`src/AutoLabel.Core/Batch/BatchDataExpander.cs`、`src/AutoLabel.Desktop/Services/FieldConfigurationService.cs`、`src/AutoLabel.Desktop/Views/FieldManagementDialog.xaml(.cs)`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/FieldConfigurationTests.cs`、`tests/AutoLabel.Core.Tests/CrossProcessLockAndValidationTests.cs`、`docs/testing/executions/exec-2026-12-11-t2-6-rc1.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-DES-04`、`UI-04`、`UI-02`、`T2.6-RC1`、`TC-UI-19`、`TC-VAL-04/05/13`；证据见 [exec-2026-12-11-t2-6-rc1.md](../testing/executions/exec-2026-12-11-t2-6-rc1.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **60/60**、`AutoLabel.Core.Tests` **31/31**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗验收（`TC-UI-19`）、整体端到端（`TC-E2E-01/02`）、真实热敏打印机/驱动队列、`net472` 探针、跨进程/两机断网及 GPU 环境测试未执行，未结项；`T2.6-RC2`（`TC-UI-20`）待后续实施；未执行 `git commit`/`git push`。

## 2026-12-11 — 日常打印重入修复独立复核

- 核对在途守卫与模板会话保护，关联 REQ-PRT-02、TC-UI-14，独立运行 Desktop.Tests 55/55 通过。
- 实窗、真实队列、整体和硬件测试未执行；继续 T2.6-RC1。

## 2026-12-11 — 修复 T2.2-RC1 异步打印重入重复提交与切模板错刷新风险（待二次复核与实窗验收）

- **修改内容及原因**：响应 `T2.2-RC1` 独立复核意见，针对 `ExecutePrintAsync` 异步等待期间按钮/`F9` 可重入导致同一手动起始号提交重复流水号的风险，以及 `await` 期间切换模板后可能错刷新界面与 `_currentLoaded` 的问题，先通过可控阻塞异步 `FakePrintBackend`、WPF STA `DispatcherSynchronizationContext` 与真实 `MainWindow` 按钮 `ClickEvent`/`F9` `KeyDownEvent` 编写 3 项复现测试确认红灯（55 项中 3 项失败），再在 `MainWindow.xaml.cs` 实施最小修复：增加 `_isPrinting` 守卫与 `PrintNowBtn.IsEnabled` 禁用并在 `finally` 统一恢复（覆盖完成、失败与异常路径），守卫 `F9`/`OnPrintClick`/`TriggerShortcutF9ForTestAsync` 入口并兜底处理 `async void` 异常；增加 `_templateSessionVersion` 与路径比对防止 `await` 后切模板错刷状态；保持 `PrintPipeline.cs` 锁内流水号先落盘与队列拒绝不自动回退规则不变。
- **受影响文档或功能**：`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/DailyPrintWorkbenchTests.cs`、`docs/testing/executions/exec-2026-12-11-t2-2-rc1.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-PRT-02`、`TC-UI-14`、`TC-UI-06`、`T2.2-RC1`；证据见 [exec-2026-12-11-t2-2-rc1.md](../testing/executions/exec-2026-12-11-t2-2-rc1.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **55/55**、`AutoLabel.Core.Tests` **30/30**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗验收（`TC-UI-14`、`TC-UI-01/03/04/06`）、真实热敏打印机/驱动队列、`net472` 探针、整体端到端（`TC-E2E-01/02`）、跨进程/两机断网及 GPU 环境测试未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 日常打印独立复核

- 独立重跑 Desktop.Tests 52/52 通过；发现异步打印可重复触发并可能重复提交手动起始号，关联 REQ-PRT-02、TC-UI-14，需复现并修复。
- 真实队列、实窗及整体测试未执行；见 [执行记录](../testing/executions/exec-2026-12-11-t2-2-rc1.md)。

## 2026-12-11 — 实现 T2.2-RC1 日常打印工作台与自动化验证（待复核与实窗验收）

- **修改内容及原因**：落实已登记 P0 子项 `T2.2-RC1`（`UI-01`），修复日常打印工作台的 4 类缺陷：上次记忆打印机不可用时清空选中并拦截而非静默回退他机；新增 `DailyPrintWorkbenchService` 对固定份数、流水号个数、每号份数及手改起始号执行严格整数前置校验，阻止零/负数/小数/非整数/空值提交且不静默回退默认号；完善扫码枪回车顺序跳框与 `F9` 免预览直打；队列拒绝且流水号已落盘时不自动回退并立即重载磁盘进度与驱动状态、成功提交展示「已发送」与驱动状态；统一脱敏对外错误（拦截路径与堆栈）并为全部模板修改事件补齐日常模式只读守卫。先写 21 项 WPF STA 失败测试确认红灯再最小实现，未改动或清理其他未跟踪工作区改动，未引入 Stitch 稿中未确认的数量快捷项或阈值。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/DailyPrintWorkbenchService.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/DailyPrintWorkbenchTests.cs`、`docs/testing/executions/exec-2026-12-11-t2-2-rc1.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-AUTH-01`、`REQ-FILE-03`、`REQ-PRT-01`、`REQ-PRT-02`、`UI-01`、`T2.2-RC1`、`TC-UI-14`、`TC-UI-01/03/04/06`、`TC-BATCH-03/08`；证据见 [exec-2026-12-11-t2-2-rc1.md](../testing/executions/exec-2026-12-11-t2-2-rc1.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **52/52**、`AutoLabel.Core.Tests` **30/30**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗验收（`TC-UI-14`、`TC-UI-01/03/04/06`）、真实打印机/驱动队列、`net472` 探针、整体端到端（`TC-E2E-01/02`）、跨进程/两机断网及 GPU 环境测试未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 逐号预览跳转二次复核

- 核对页码解析和提示，关联 REQ-PRT-05、TC-UI-13；独立运行 Desktop.Tests 31/31 通过。
- 实窗、整体及硬件测试未执行；预览维持待验，继续实施 T2.2-RC1。

## 2026-12-11 — 修复 T2.3-RC1 纯数字流水号与页码输入歧义（待二次复核与实窗验收）

- **修改内容及原因**：响应 `T2.3-RC1` 独立复核意见，核对 `REQ-PRT-05`、`docs/governance/task-plan.md` 与 Stitch `UI-05` 原图后确认输入框为 1-based 页码语义且未确认支持格式化流水号输入；移除 `SerialPreviewController.TryNavigateByInput` 中未确认的格式化流水号回退解析与「或有效流水号」误导提示，收口为严格 1-based 整数页码解析（拒绝带前导零纯数字如 `0042`/`01`、`+3`、格式化流水号及越界整数），并为 `SerialPreviewWindow` 输入框和按钮补充页码提示，避免纯数字补零流水号静默跳错页或给出误导性错误提示。先补失败测试确认复现（`"0042"` 误跳至第 42 页）后再修复。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/SerialPreviewController.cs`、`src/AutoLabel.Desktop/Views/SerialPreviewWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/SerialPreviewWindowTests.cs`、`docs/testing/executions/exec-2026-12-11-t2-3-rc1.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-PRT-05`、`UI-05`、`T2.3-RC1`、`TC-UI-13`、`TC-UI-05`、回归 `TC-BATCH-01/02`；证据见 [exec-2026-12-11-t2-3-rc1.md](../testing/executions/exec-2026-12-11-t2-3-rc1.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **31/31**、`AutoLabel.Core.Tests` **30/30**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗验收（`TC-UI-13`、`TC-UI-05`）、`net472` 探针、整体端到端（`TC-E2E-01/02`）、跨进程/两机断网及实机硬件测试未执行，未结项；未执行 `git commit`/`git push`。

## 2026-12-11 — 逐号预览独立复核

- 发现纯数字流水号与页码输入歧义，登记 T2.3-RC1 待修复，关联 REQ-PRT-05、TC-UI-13。
- 独立重跑 Desktop.Tests 30/30；上述边界、实窗和整体测试未通过验收，详见 [执行记录](../testing/executions/exec-2026-12-11-t2-3-rc1.md)。

## 2026-12-11 — 实现 T2.3-RC1 独立逐号打印预览与自动化验证（待复核与实窗验收）

- **修改内容及原因**：落实已登记 P0 子项 `T2.3-RC1`（`UI-05`），新增 `SerialPreviewController` 并按 Stitch `UI-05` 设计系统更新 `SerialPreviewWindow`，实现范围内首张/上一张/下一张/末张及跳号（1-based 序号或格式化流水号）访问、当前字段值与条码解析内容展示、空范围与越界安全处理，确保反复预览及关闭重开严格不修改 `.albl` 文件与流水号进度；不实现需求外缩放、多列视图、示例清晰度阈值或预览内打印入口，不改动或清理 RC3 及其他既有代码。先写 5 项 WPF STA 失败测试确认红灯再最小实现。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/SerialPreviewController.cs`、`src/AutoLabel.Desktop/Views/SerialPreviewWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/SerialPreviewWindowTests.cs`、`docs/testing/executions/exec-2026-12-11-t2-3-rc1.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-PRT-05`、`UI-05`、`T2.3-RC1`、`TC-UI-13`、`TC-UI-05`、回归 `TC-BATCH-01/02`；证据见 [exec-2026-12-11-t2-3-rc1.md](../testing/executions/exec-2026-12-11-t2-3-rc1.md)。
- **验证结果**：`dotnet build AutoLabel.sln` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **30/30**、`AutoLabel.Core.Tests` **30/30**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- **未完成项**：Windows 10/11 真实交互桌面实窗验收（`TC-UI-13`、`TC-UI-05`）、`net472` 探针重跑、整体端到端（`TC-E2E-01/02`）、跨进程/两机断网及实机硬件测试未执行；T2.4-RC3 取消终态仍待原监督线程核实；未执行 `git commit`/`git push`。

## 2026-12-11 — Stitch 七页差距拆解与测试设计

依据静态对照将已确认需求拆为页面任务，补异常、回归与整体测试并建立追溯，供后续开发；不变更 PRD 或 Stitch 原图。影响任务计划、案例、追溯、现状和状态记录；关联 REQ-AUTH、DES、PRT、VAL、FILE、MIG，案例见任务计划。验证：检查七页面及新增案例在计划、案例集和追溯中的引用；产品、实窗、整体及设备测试未执行。RC3 停止终态及未跟踪文件归属待核实，实机阈值待定。

## 2026-12-11 — Stitch 页面静态对照

- 按用户要求核对 UI-01~07 设计稿与当前实现，记录功能与视觉差距，关联 UI-01~07、T2.2~T2.6、T4.3；证据：[对照记录](../testing/executions/exec-2026-12-11-stitch-ui-comparison.md)。
- 仅静态对照，实窗和整体测试未执行；T2.4-RC3 已请求停止，实际状态待核对。

## 2026-12-11 — 登记多选对齐与分布修复

- 基于 REQ-DES-03、Stitch UI-02 和 T2.4 登记 T2.4-RC3、TC-UI-12，补全多选对齐与均匀分布的测试追溯；未新增需求。
- RC2 独立重跑 Desktop.Tests 25/25，RC3 尚未实施或验证；实窗、整体与硬件测试未执行。

## 2026-12-11 — 修复 T2.4-RC2 未经确认的 0.5 mm / 0.1 mm 缩放尺寸限制（待复核与实窗验收）

- **修改内容及原因**：响应 `T2.4-RC2` 独立复核意见，移除 `DesignerCanvasInteractionController` 中未经确认的 `0.5 mm` / `0.1 mm` 业务缩放下限；改为仅按 2 位小数数值精度步长 `MinPositivePrecisionStepMm = 0.01` 约束反向/归零拖动，并对既有 `< 0.01 mm` 正尺寸元素取 `Math.Min(0.01, init)` 防止向上跳变，确保严格正值、无翻转、对侧锚定、图片 `KeepAspectRatio` 等比与单次撤销还原；同时在 `MainWindow` 新增 `FormatMmForInspector` 与 `double.IsFinite` 校验，使极小正数在属性框中不显示为 `"0"`，与现有属性正数输入规则一致。先补失败测试确认复现再修复。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/DesignerCanvasInteractionController.cs`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/DesignerCanvasResizeTests.cs`、`docs/testing/executions/exec-2026-12-11-t2-4-rc2.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-DES-03`、`UI-02`、`T2.4-RC2`、`TC-UI-11`；证据见 [exec-2026-12-11-t2-4-rc2.md](../testing/executions/exec-2026-12-11-t2-4-rc2.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **25/25**、`AutoLabel.Core.Tests` **30/30**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- **未完成项**：真实交互桌面实窗验收（`TC-UI-11`、`TC-UI-10`、`TC-UI-01`/`07`/`08`）、`net472` 探针重跑、整体端到端与实机硬件测试未执行；未执行 `git commit`/`git push`。

## 2026-12-11 — 八点缩放独立复核

- 复核发现未确认的 0.5 mm 最小尺寸及 0.1 mm 下限，关联 REQ-DES-03、TC-UI-11，状态改为待修复。
- 独立执行 Desktop.Tests 24/24 通过；实窗、整体及硬件测试未执行，详见 [执行记录](../testing/executions/exec-2026-12-11-t2-4-rc2.md)。

## 2026-12-11 — 实现 T2.4-RC2 设计器元素八点缩放与自动化验证（待复核与实窗验收）

- **修改内容及原因**：针对 `T2.4-RC2`，严格沿用 Stitch `UI-02` 实现设计模式选中元素的 8 控制点（四角+四边）缩放，支持边点单轴/角点双轴与对侧锚定、`ImageElement.KeepAspectRatio` 角点等比缩放、零/反向拖动最小正尺寸钳制（`0.5 mm`）、窗口缩放与 `CalibrationOffset` 坐标对齐、单次操作撤销重做、`Escape` 与切换日常打印取消回滚（先取消再释放捕获）、`.albl` 保存重开与日常打印只读；并在 `RenderOptions` 新增 `ThrowOnLowBarcodeClarity`（默认 `true` 不改打印/校验红线，仅预览关闭）确保缩小条码时实时预览同步更新。先写失败测试再实现。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/DesignerCanvasInteractionController.cs`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`src/AutoLabel.Rendering/SkiaLabelRenderer.cs`、`tests/AutoLabel.Desktop.Tests/DesignerCanvasResizeTests.cs`、`docs/testing/executions/exec-2026-12-11-t2-4-rc2.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-DES-03`、`UI-02`、`T2.4-RC2`、`TC-UI-11`（及回归 `TC-UI-10`）；证据见 [exec-2026-12-11-t2-4-rc2.md](../testing/executions/exec-2026-12-11-t2-4-rc2.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **24/24**（含 14 项新增缩放/预览/WPF STA 测试 + 10 项 RC1 回归）、`AutoLabel.Core.Tests` **30/30**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- **未完成项**：真实交互桌面实窗验收（`TC-UI-11`、`TC-UI-10`、`TC-UI-01`/`07`/`08`）、`net472` 双架构探针重跑、整体端到端与实机硬件测试未执行；未执行 `git commit`/`git push`。

## 2026-12-11 — 登记画布八点缩放修复

- 原因与影响：按既有 Stitch UI-02、T2.4 与 REQ-DES-03 补齐缺失缩放交互；登记 T2.4-RC2、TC-UI-11 及追溯映射，不引入新需求。
- 验证：设计稿和已有代码静态对照；案例尚未执行，实窗与整体测试未执行。T2.4-RC1 仍待实窗验收。

## 2026-12-11 — T2.4-RC1 事件顺序独立复核

- 复核修复代码并独立重跑 Desktop.Tests：10/10 通过、0 跳过；涉及 REQ-DES-03、TC-UI-10。
- 实窗、完整 TC-UI-07、整体及硬件验收未执行，维持待验；证据见 [执行记录](../testing/executions/exec-2026-12-11-t2-4-rc1.md)。

## 2026-12-11 — 修复 T2.4-RC1 模式切换鼠标捕获释放顺序并补 WPF 事件链回归测试

- **修改内容及原因**：修复 `MainWindow.SetDesignMode(false)` 先调用 `ReleaseMouseCapture()` 导致同步触发 `LostMouseCapture` 提前调用 `CompleteCanvasDrag()` 提交未完成拖动的问题；调整为先 `CancelDrag(..., revertPosition: true)` 再释放捕获并在取消拖动后同步对象树/属性栏，同时调整 `CompleteCanvasDrag()` 先 `PointerUp` 再释放捕获并加固 `OnDesignerCanvasLostMouseCapture` 的 `_isDesignMode && _canvasInteraction.IsDragging` 守卫。
- **受影响文档或功能**：`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`src/AutoLabel.Desktop/AutoLabel.Desktop.csproj`、`tests/AutoLabel.Desktop.Tests/MainWindowDragCaptureOrderTests.cs`、`docs/testing/executions/exec-2026-12-11-t2-4-rc1.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-DES-03`、`UI-02`、`T2.4-RC1`、`TC-UI-10`；证据见 [exec-2026-12-11-t2-4-rc1.md](../testing/executions/exec-2026-12-11-t2-4-rc1.md)。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` 0 警告 0 错误；`AutoLabel.Desktop.Tests` **10/10**（含 3 项新增 WPF STA `MainWindow` 事件链回归）、`AutoLabel.Core.Tests` **30/30**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- **未完成项**：未在真实交互式桌面启动实窗执行 `TC-UI-10` 与 `TC-UI-01`/`07`/`08` 实窗验收；`net472` 双架构探针、整体端到端与实机硬件测试未执行；未执行 `git commit`/`git push`。

## 2026-12-11 — T2.4-RC1 独立复核事件顺序

- 复核发现模式切换释放鼠标捕获可能先提交拖动，追加待修复状态，修正现状中对控制器单测覆盖范围的表述；关联 REQ-DES-03、TC-UI-10。
- 本轮独立运行 Desktop.Tests：7/7 通过；UI 启动失败（ShellExecuteW 2），WPF 事件链及实窗、整体和硬件测试未验证。

## 2026-12-11 — 完成 T2.4-RC1 设计器画布单元素点选与拖动实现及单元测试（待复核与实窗验收）

- **修改内容及原因**：针对 `T2.4-RC1` 复核缺口，严格沿用 Stitch `UI-02` 实现设计模式画布单元素点选、毫米坐标拖动、选中框/坐标徽章与对象树/属性栏同步、单次拖动单次撤销重做、保存重开及日常打印只读；未扩展缩放手柄、网格吸附或字段规则 UI。
- **受影响文档或功能**：`src/AutoLabel.Desktop/Services/{DesignerCanvasInteractionController,UndoRedoManager}.cs`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/AutoLabel.Desktop.Tests/*`、`AutoLabel.sln`、`docs/testing/executions/exec-2026-12-11-t2-4-rc1.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-DES-03`、`UI-02`、`T2.4-RC1`、`TC-UI-10`；证据见 [exec-2026-12-11-t2-4-rc1.md](../testing/executions/exec-2026-12-11-t2-4-rc1.md)。
- **验证结果**：独立目录与全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` 均 0 警告 0 错误（未关闭任何用户进程）；`AutoLabel.Desktop.Tests` **7/7**、`AutoLabel.Core.Tests` **30/30**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- **未完成项**：`TC-UI-10` 与 `TC-UI-01`/`07`/`08` 真实交互桌面实窗验收、`net472` 双架构探针重跑、整体端到端与实机硬件验收未执行；`T2.4` 其余缺口与 `T2.6` 界面仍待后续处理；未执行 `git commit`/`git push`。

## 2026-12-11 — 登记设计器复核缺口

- 原因与影响：复核发现 T2.4 的画布直接交互等已确认需求未完成，修正现状快照，追加复核记录和 T2.4-RC1 子项、TC-UI-10；不改写历史测试结果。
- 关联：REQ-DES-03、UI-02、TC-UI-07/10；记录见 [执行记录](../testing/executions/exec-2026-12-11-t2-4-rc1.md)。
- 验证：静态检查画布 XAML 与事件处理；构建被运行中的桌面进程锁文件阻塞。TC-UI-10、整体与实机验证未执行；修复待实施。
- 补充：比对 UI-01/UI-02 原图和 XAML、检查 UI-03/UI-04，记录多处设计与实现差距；实窗启动返回访问拒绝，未完成实窗验收。REQ-DES-03 追溯矩阵补充 T2.4-RC1 / TC-UI-10。
- 进展：用户授权关闭占用进程时该进程已退出，重新构建全方案退出 0（0 警告、0 错误）；再次尝试实窗启动仍被拒绝。修复与交互验收尚未完成。

## 2026-12-10 — M1/M2/M3 独立综合复核

- 原因与影响：复核实现与需求红线，追加三份执行记录、更新现状及任务状态；涉及 REQ-DES-02~04、REQ-SDK-03~04 及打印/文件安全相关需求。
- 验证：构建 0 警告/错误，Core 29/29、Rendering 19/19；现有 net472 x86/x64 探针各 10/10，未重建平台产物。
- 未完成：跨线程锁、SDK 字段映射竞争、GS1 AI、打印像素格式/DPI、设计器缺口与配置异常降级待修复；实机、交互桌面、跨进程及整体端到端未执行。关联测试与证据见各执行记录。

## 2026-12-10 — T1.2、T1.4、T1.5、T1.6 独立复核

- 原因与影响：独立复核修复及渲染实现，更新现状、任务状态和三个执行记录；关联 REQ-FILE-01~04、REQ-PRT-02、REQ-VAL-03、REQ-ACC-01 与 TC-FILE-10~12、TC-BATCH-04~06、TC-VAL-09~14。
- 验证：Debug 构建 0 警告 0 错误；Core 22/22、Rendering 18/18，均无跳过。
- 遗留：固定模式规则变化漏检、条码静区及 GS1 变长 AI 分隔和实际渲染回读待修复补测；硬件及整体端到端未执行。

## 2026-12-10 — T1.2 二次复核与 T1.4 独立复核

- 原因与影响：复核 TC-FILE-10~12、TC-BATCH-01~11、TC-VAL-13；两项均发现缺陷或验证缺口，状态改为待修复，具体条目和证据见两份执行记录及任务状态。
- 验证：Windows x64 独立构建退出 0、0 警告 0 错误；核心测试 21/21、0 跳过。未执行实机和整体端到端，缺陷未修复。


## 2026-12-10 — T1.2 独立复核与 T1.3 锁规格

- 原因与影响：独立复核 T1.2，记录版本、资产名及错误脱敏缺陷；明确 T1.3 锁顺序、路径范围与拒绝策略，更新架构、测试案例、追溯和治理文档。
- 关联 REQ-FILE-01/04、T1.2/T1.3、TC-FILE-08、TC-FILE-10~14；证据：[执行记录](../testing/executions/exec-2026-12-10-T1.2.md)。
- 验证：独立构建 0 警告、0 错误；Core 测试 7/7 通过。新增案例及锁协议未执行，T1.2 待修复；共享目录、跨机协调与两机断网方案仍是 T1.3 门禁，跨会话、整体端到端和实机测试未执行。

---

## 2026-12-10 — T1.1 独立监督复核

- **修改内容及原因**：复核 8 个工程配置与测试入口，追加执行记录并更新现状及状态流水；未修改工程配置。
- **影响与关联**：T1.1、REQ-SDK-01 / REQ-SCOPE-01；构建及冒烟、net472 双架构原生探针，证据见 [执行记录 §5](../testing/executions/exec-2026-12-10-T1.1.md)。
- **验证结果与未完成项**：独立构建、两组各 1/1 冒烟与 x86/x64 探针通过；`dotnet test AutoLabel.sln --no-build` 因命名管道拒绝访问失败，待普通终端复测，T1.1 保持待复核。最终 SDK 打包验证在 T3.4；整体交付及实机测试未执行。

---

## 2026-12-10 — 完成 `T1.1` 多目标解决方案骨架搭建与构建/探针验证（待复核）

- **修改内容及原因**：按 `docs/governance/task-plan.md`（`T1.1`）与 `docs/design/architecture.md §1` 补齐解决方案骨架：创建 `AutoLabel.sln` 并纳入 `src/AutoLabel.{Core,Rendering,Printing,Sdk,Desktop}` 与 `tests/AutoLabel.{Core.Tests,Rendering.Tests,Sdk.Net472Tests}` 共 8 个工程；补齐 `AutoLabel.Desktop` 占位窗体（`App.xaml/.cs`、`MainWindow.xaml/.cs`）、`AutoLabel.Core.Tests` / `AutoLabel.Rendering.Tests` 冒烟测试（切换为 `xunit.v3 2.0.3` + Microsoft.Testing.Platform 运行器）及 `AutoLabel.Sdk.Net472Tests` 的 `Program.cs` 原生探针；落盘执行记录并按序回写状态文档。
- **受影响文档或功能**：`AutoLabel.sln`、`src/AutoLabel.Desktop/`、`tests/AutoLabel.Core.Tests/`、`tests/AutoLabel.Rendering.Tests/`、`tests/AutoLabel.Sdk.Net472Tests/`、`docs/testing/executions/exec-2026-12-10-T1.1.md`、`docs/governance/status-now.md`、`docs/governance/task-status.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`T1.1`（`REQ-SDK-01`、`REQ-SCOPE-01` 多目标与 `net472` x86/x64 兼容基线）；构建与原生探针验证记录见 `docs/testing/executions/exec-2026-12-10-T1.1.md`。
- **验证结果**：
  - 通过：`dotnet restore AutoLabel.sln`、`dotnet build AutoLabel.sln -c Debug --no-restore`、`AutoLabel.Sdk.Net472Tests` `x86`/`x64` 编译全部 0 警告 0 错误；`net472` x86（`IntPtr.Size=4`）、x64（`IntPtr.Size=8`）、AnyCPU 原生 `libSkiaSharp.dll` 探针均返回 `VerifyNativeRuntime=True`（退出码 0）；`AutoLabel.Core.Tests` 与 `AutoLabel.Rendering.Tests` 经 `dotnet run --no-build`（xUnit v3 MTP）各自 1/1 通过；核验 `libSkiaSharp.dll`（x86/x64/arm64）存在于 `net472` 与 `net10.0` 输出目录。
  - 受阻/未通过：受限沙箱终端下 `dotnet test AutoLabel.sln` 外壳命令因跨进程 `OpenProcess` / 命名管道 `Access Denied` 未能完成 IPC 握手（已如实记录，未报通过）。
- **未完成项 / 待确认**：待监督线程或在非受限本机终端复核 `dotnet test AutoLabel.sln` 后将 `T1.1` 标为「已完成」，再进入 `T1.2`；未执行 `git commit` / `git push`。

---

## 2026-12-10 — 项目文档交叉复核

- 原因与影响：对照访谈纠正固定文字、HRI、迁移与码制确认边界；标明条码阈值、日志与批次大小为工程暂定，修正跨会话锁和 SDK 返回契约风险、ADR 及术语。涉及 PRD、架构、ADR、术语、任务计划、追溯矩阵及测试案例。
- 关联：REQ-SCOPE-01~03、REQ-DES-02/04、REQ-SDK-04、REQ-MIG-01、REQ-ACC-01；TC-VAL-06、TC-SDK-11、TC-HW-01/05。
- 验证：文档交叉核对；产品测试、真实设备与整体测试未执行。跨会话/路径别名互斥、SDK 结果语义、双系统及迁移验收案例仍待补齐，详见现状与追溯矩阵。


按完成时间倒序追加；一项逻辑变更涉及多个文件时可合并为一条。记录实际结果，不得将未执行的验证写为通过。

---

## 2026-12-10 — 修复 M1~M3 复核全部关键缺陷并完成 M4（`ZplCommandGenerator` & `BtwXmlMigrationAnalyzer`）

- **修改内容及原因**：针对 Codex 综合复核结论修复跨线程 Mutex 释放（引入专用归属线程 `DedicatedMutexLease`）、SDK 锁外字段映射 TOCTOU（移入 `PrintPipeline` 锁内）、GS1 2/3/4 位固定长度 AI 分类、真 `Format1bppIndexed` 驱动位图与非等轴 DPI 拒绝、`LocalAppConfigService` 损坏 fail-closed 及设计器图片/分隔线/多选对齐；同时完成 `T4.2`（`ZplCommandGenerator`）与 `T4.3`（`BtwXmlMigrationAnalyzer` 及 `TC-HW-05` 真实样本只读解析单测）。
- **受影响文档或功能**：`src/AutoLabel.Core/{Storage,Configuration,Migration}/*`、`src/AutoLabel.Rendering/Barcodes/ZXingBarcodeEncoder.cs`、`src/AutoLabel.Printing/**/*`、`src/AutoLabel.Sdk/AutoLabelClient.cs`、`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`、`tests/**/*`、`docs/testing/executions/exec-2026-12-10-M1-M4-final-fix.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：全量单机自动化测试 **69/69 通过**（`Core.Tests` 30/30、`Rendering.Tests` 19/19、新鲜重建 `net472 x86` 10/10、新鲜重建 `net472 x64` 10/10）。
- **验证结果**：`AutoLabel.sln`、`net472 x86`、`net472 x64` 均 0 警告 0 错误；交互桌面实窗、实体热敏打印机 ±1 mm 实打、两机断网与 10 万张压测受物理环境限制尚未执行。
- **未完成项 / 待确认**：待本机交互桌面与实体打印机环境完成 M4 现场验收及最终 Codex 终审；未执行 `git commit` / `git push`。

---

## 2026-12-10 — 完成 M2（`T2.1`~`T2.6` WPF 桌面端核心闭环）实现与本地配置安全单测（待复核）

- **修改内容及原因**：在 `AutoLabel.Core` 实现 `LocalAppConfigService`（PBKDF2-HMAC-SHA256 密码哈希/重置、本机打印机记忆、最近模板），在 `AutoLabel.Desktop` 实现 `UndoRedoManager`、`MainWindow`（免登录日常打印 `UI-01` + 密码解锁设计器 `UI-02`）、`PasswordDialog`、`PageSetupDialog`（`UI-03`）、`SerialPreviewWindow`（`UI-05`）、`ValidationAlertWindow`（`UI-06`）及 `--reset-design-password` 恢复入口；并在 `AutoLabel.Sdk.Net472Tests.csproj` 补齐 `RuntimeIdentifiers=win-x86;win-x64` 消除多平台还原告警。
- **受影响文档或功能**：`src/AutoLabel.Core/Configuration/*`、`src/AutoLabel.Desktop/**/*`、`tests/AutoLabel.Core.Tests/LocalAppConfigServiceTests.cs`、`docs/testing/executions/exec-2026-12-10-M2-Desktop.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-AUTH-01`~`02`、`REQ-FILE-03`、`REQ-DES-01`~`05`、`REQ-PRT-01`~`05`；全方案 8 工程 0 警告 0 错误，`Core.Tests` **29/29**、`Rendering.Tests` **19/19**、`net472 x86` **10/10**、`net472 x64` **10/10** 全通过。
- **验证结果**：无交互桌面下完成全部自动化测试与全方案编译；WPF 实窗手工交互、实体打印机实打及 M4 迁移工具尚未执行。
- **未完成项 / 待确认**：待 Codex 独立复核 M1+M2+M3；未执行 `git commit` / `git push`。

---

## 2026-12-10 — 完成 M3（`T3.1`~`T3.4` C# 打印 SDK）实现及 `net472` x86/x64 实测（待复核）

- **修改内容及原因**：在 `AutoLabel.Sdk` 实现 `IAutoLabelClient`、`AutoLabelClient` 与全套 DTO，支持无 UI 字段查询、大小写不敏感匹配、重复大小写键与未知字段拦截、同名多字段独立校验、缺省沿用不写回、流水号不递增不写回、同模板并发排队与分批回调；在 `AutoLabel.Sdk.Net472Tests` 实现 10 项端到端断言并在真实 `net472` x86 与 x64 宿主下实测通过。
- **受影响文档或功能**：`src/AutoLabel.Sdk/*`、`tests/AutoLabel.Sdk.Net472Tests/Program.cs`、`docs/testing/executions/exec-2026-12-10-M3-SDK.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-SDK-01`~`04`、`REQ-PRT-02`；`net472` x86（`IntPtr.Size=4`）与 x64（`IntPtr.Size=8`）均 10/10 通过（`TC-SDK-01`~`12` + `TC-UI-06`）。
- **验证结果**：全方案 0 警告 0 错误；`net472` x86/x64 实测 0 退出码；未执行 10 万张压测与实体热敏驱动实打。
- **未完成项 / 待确认**：即将进入 M2（WPF 桌面端 `T2.1`~`T2.6`）；未执行 `git commit` / `git push`。

---

## 2026-12-10 — 完成 M1 剩余核心任务（`T1.3`/`T1.7`/`T1.8`）及 `T1.4`/`T1.6` 复核修复

- **修改内容及原因**：修复 `T1.4` 固定内容模式规则变更检测与 `T1.6` 条码静区/GS1 变长 AI 分隔；实现 `T1.3`（`CrossProcessTemplateLockProvider` 分层锁）、`T1.7`（`LabelValidator` + `FileDiagnosticLogger`）与 `T1.8`（`WindowsDriverPrintBackend` + `PrintPipeline`）。
- **受影响文档或功能**：`src/AutoLabel.Core/{Batch,Storage,Validation,Diagnostics}/*`、`src/AutoLabel.Rendering/**/*`、`src/AutoLabel.Printing/**/*`、`tests/AutoLabel.{Core,Rendering}.Tests/*`、`docs/testing/executions/exec-2026-12-10-T1.3-T1.7-T1.8.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`Core.Tests` **27/27**、`Rendering.Tests` **19/19** 全通过（含实际渲染 1bpp 位图扫码回读、分层锁、外部覆盖、错误码与滚动日志）。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` 0 警告 0 错误；`Core.Tests` 27/27、`Rendering.Tests` 19/19 通过；未执行实机打印与跨会话独立多进程测试。
- **未完成项 / 待确认**：即将进入 M3（C# SDK）与 M2（WPF 桌面端）；未执行 `git commit` / `git push`。

---

## 2026-12-10 — 修复 `T1.2`/`T1.4` 复核缺陷并完成 `T1.5`（1bpp 渲染）与 `T1.6`（12 码制编码与清晰度校验）

- **修改内容及原因**：
  1. 修复 `T1.2` 复核发现：读写两端校验资源扩展名白名单、拒绝重复 `schemaVersion` 属性、统一脱敏非法路径异常并补取消测试。
  2. 修复 `T1.4` 复核发现：捕获 `LastUsedNumber + 1` 极值溢出为 `SerialLimitExceeded`、固定/SDK 模式边界校验、`Expand` 自动检测规则变更并补多流水号/极值单测。
  3. 实现 `T1.5` 与 `T1.6`：`SkiaFontChecker`、`ZXingBarcodeEncoder`（12 种码制 + GS1 + 清晰度基线）、`TextLayoutEngine`、`SkiaLabelRenderer`（1:1 DPI + 1bpp 二值化 + 四向旋转 + 偏移不改元素坐标）及 18 项单元测试。
- **受影响文档或功能**：`src/AutoLabel.Core/{Storage,Batch}/*`、`src/AutoLabel.Rendering/**/*`、`tests/AutoLabel.{Core,Rendering}.Tests/*`、`docs/testing/executions/exec-2026-12-10-T1.5-T1.6.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-DES-01`~`02`、`REQ-VAL-01`~`03`、`REQ-ACC-01`；`Core.Tests` **22/22**、`Rendering.Tests` **18/18** 通过（全方案 0 警告 0 错误）。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` 0 警告 0 错误；`Core.Tests` 22/22 通过、`Rendering.Tests` 18/18 通过；未执行实机打印、工业扫码枪验收与整体端到端测试。
- **未完成项 / 待确认**：待 Codex 独立复核 `T1.2`/`T1.4`/`T1.5`/`T1.6`；清晰度阈值待 M4 实机定标；未执行 `git commit` / `git push`。

---

## 2026-12-10 — 修复 `T1.2` 容器边界缺陷（`TC-FILE-10`~`12`）并完成 `T1.4` 批次展开与多列排布（待复核）

- **修改内容及原因**：
  1. 按 Codex 复核结论修复 `AlblTemplateRepository` 与 `LoadedTemplate`：严格校验 `manifest`/`template` 的 `schemaVersion` 必选正整数且一致；读写两端校验资产名称防穿越/分隔符/大小写冲突与扩展名白名单；统一脱敏读写 `IOException`/`UnauthorizedAccessException` 不暴露路径与内部异常链；二进制分块复制响应取消。
  2. 实现 `T1.4`：`src/AutoLabel.Core/Batch/*`（`IClock`、`BatchModels`、`BatchDataExpander`、`SerialRuleChangeEvaluator`）及对应单元测试。
- **受影响文档或功能**：`src/AutoLabel.Core/{Storage,Batch}/*`、`tests/AutoLabel.Core.Tests/{AlblTemplateRepositoryTests,BatchDataExpanderTests}.cs`、`docs/testing/executions/exec-2026-12-10-{T1.2,T1.4}.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-FILE-01`~`04`、`REQ-DES-04`~`05`、`REQ-PRT-02`~`04`、`REQ-VAL-02`；`AutoLabel.Core.Tests` 21/21 通过（`TC-FILE-01`~`03`/`06`/`08` 格式部分/`10`~`12`、`TC-BATCH-01`~`11`、`TC-VAL-13`）。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` 0 警告 0 错误；`AutoLabel.Core.Tests` 21/21 通过，`AutoLabel.Rendering.Tests` 1/1 通过；未执行跨进程锁、实机及整体测试。
- **未完成项 / 待确认**：待 Codex 独立复核 `T1.2` 与 `T1.4`；未执行 `git commit` / `git push`。

---

## 2026-12-10 — T1.2 领域模型与 `.albl` 容器仓储实现及单元测试（待复核）

- **修改内容及原因**：在 `AutoLabel.Core` 实现 `AutoLabelErrorCode`/`AutoLabelException`、模板/字段/多态画布元素领域模型、`LoadedTemplate`（SHA-256 图片内容去重）及 `AlblTemplateRepository`（ZIP 容器读写、临时文件 + `File.Replace` 原子替换、缺失/损坏/高版本 fail-closed），并补齐单元测试。
- **受影响文档或功能**：`src/AutoLabel.Core/{Errors,Models,Storage}/*`、`tests/AutoLabel.Core.Tests/AlblTemplateRepositoryTests.cs`、`docs/testing/executions/exec-2026-12-10-T1.2.md`、`docs/governance/{status-now,task-status,changelog}.md`。
- **关联需求与测试**：`REQ-FILE-01`~`04`；`TC-FILE-01`、`02`、`03`、`06`、`08`（格式/fail-closed 部分）单元测试通过。
- **验证结果**：`dotnet build AutoLabel.sln -c Debug --no-restore` 0 警告 0 错误；`AutoLabel.Core.Tests` 7/7 通过，`AutoLabel.Rendering.Tests` 1/1 通过；未执行跨进程锁测试（属 `T1.3`）及实机测试。
- **未完成项 / 待确认**：待 Codex 独立复核 `T1.2` 并确定 `T1.3` 跨会话/路径别名锁规范后进入 `T1.3`；未执行 `git commit` / `git push`。

---

## 2026-12-10 — 确认 5 项产品决策并同步需求与测试基线（案例 60 → 61）

- **修改内容及原因**：根据用户拍板结果更新 `docs/design/prd.md`：① 外部直接覆盖替换 `.albl` 直接沿用新文件进度，不触发人工复核；② 流水号修改后缀同修改前缀强制人工核实起始号，修改初始起始号仅对无进度新模板生效；③ 首期仅软件内展示缩略图，不注册资源管理器 Shell 扩展；④ WPF 桌面端采用自包含发布；⑤ 锁定 12 种常用码制作为首期基线。同步在 `docs/testing/test-cases.md` 新增 `TC-FILE-09`、扩展 `TC-BATCH-04`，并更新 `traceability.md`、`status-now.md`、`task-status.md`。
- **受影响文档或功能**：`docs/design/prd.md`、`docs/testing/test-cases.md`、`docs/testing/traceability.md`、`docs/governance/status-now.md`、`docs/governance/task-status.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-SCOPE-01`、`REQ-FILE-02`、`REQ-FILE-03`、`REQ-DES-05`、`REQ-ACC-01`；`TC-FILE-09`、`TC-BATCH-04`（案例总数 61）。
- **验证结果**：文档一致性核对完成；尚未编写产品代码或执行产品测试。
- **未完成项 / 待确认**：剩余 3 项实机/现场待定项（打印机型号清单、清晰度与纸张实机阈值、业务系统对接与最终替代验收标准），不阻塞 M1~M3 开发；按用户指令暂缓启动编码。

---

## 2026-12-10 — 初始化本地 Git 仓库并新增 `.gitignore`（未提交、未开始编码）

- **修改内容及原因**：在工作区根目录新增标准 `.NET / WPF` [`.gitignore`](../../.gitignore)（忽略 `bin/`、`obj/`、`.vs/`、`.run/`、`TestResults/`、`*.albl.tmp` 等），并执行 `git init` 初始化本地仓库，做好开工前准备。
- **受影响文档或功能**：`.gitignore`、`.git/`、`docs/governance/status-now.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：无功能代码变更；未执行产品测试。
- **验证结果**：`git init` 返回成功（`D:/code/AutoLabel/.git/` 已创建）；未执行 `git commit` 或 `git push`。
- **未完成项 / 待确认**：按用户要求暂不开始编码，等待指令后开启新线程执行 `T1.1`。

---

## 2026-12-10 — 补齐技术红线测试案例（57 → 60）并完成开工前环境检查

- **修改内容及原因**：对照 `AGENTS.md` 技术红线，在 `docs/testing/test-cases.md` 新增 `TC-VAL-14`（1:1 设备 DPI + 1bpp 纯黑白二值输出）、`TC-VAL-15`（稳定 `AutoLabelErrorCode`、异常脱敏与本地滚动日志）、`TC-UI-09`（设计模式密码 PBKDF2 哈希与重置），同步更新 `traceability.md`、`task-plan.md`、`status-now.md` 与 `task-status.md`；并实测检查本机编译环境。
- **受影响文档或功能**：`docs/testing/test-cases.md`、`docs/testing/traceability.md`、`docs/governance/task-plan.md`、`docs/governance/status-now.md`、`docs/governance/task-status.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：`REQ-AUTH-02`、`REQ-VAL-01`、`REQ-ACC-01`；`TC-VAL-14`、`TC-VAL-15`、`TC-UI-09`（总案例数 60）。
- **验证结果**：本机命令实测 `.NET SDK 10.0.101` 已安装、`.NET Framework 4.7.2` Reference Assemblies 已安装；确认工作区尚未初始化 `.git` 与 `.gitignore`；**尚未编写产品代码或执行产品测试**。
- **未完成项 / 待确认**：建议开工前补充 `.gitignore`（及确认是否 `git init`）；4 项轻量业务待定项见 `docs/design/prd.md §9`。

---

## 2026-12-10 — 补齐 `AGENTS.md` 工程标准与技术红线（仅治理文档）

- **修改内容及原因**：在 `AGENTS.md` 新增「工程标准与技术红线」章节，固化命名与编号规范、SDK `net472`(x86/x64) & `net10.0` 兼容红线、1bpp 打印保真与跨进程原子写/fail-closed 红线、稳定错误码与脱敏、离线依赖/原 `.btw` 只读/Git 边界及 `docs/delivery/` 手册同步门禁。
- **受影响文档或功能**：`AGENTS.md`、`docs/governance/changelog.md`。
- **关联需求与测试**：约束全量 `REQ-*`、`TC-FILE-08`、`TC-SDK-12` 及 `docs/delivery/` 交付物。
- **验证结果**：文档一致性检查通过；尚未编写产品代码或执行产品测试。
- **未完成项 / 待确认**：基础文档与过程管控体系已全部就绪；按用户要求暂缓编码，待指令后再按 `docs/governance/status-now.md` 启动 `T1.1`。

---

## 2026-12-10 — 标准化开发期文档目录体系并补齐工程基线（仅文档与设计）

- **修改内容及原因**：
  1. 重新定义面向开发期的 5 目录标准结构：`docs/design/`（需求、架构、UI、ADR）、`docs/governance/`（作业规范、覆盖式现状、任务计划、状态流水、变更记录）、`docs/testing/`（测试案例、双向追溯矩阵、执行记录目录）、`docs/delivery/`（操作手册、C# SDK 接入指南、部署与迁移 SOP 基线）、`docs/reference/`（只读调研与旧样本归档），同步更新 [AGENTS.md](../../AGENTS.md) 全链路映射，清理旧散落文件与重复测试文件。
  2. 从需求开始建立统一编号体系（`REQ-*`、`UI-01`~`07`、`ADR-0001`~`0002`、`T1.1`~`T4.3`、`TC-*`），新增 [prd.md](../design/prd.md) 与 [traceability.md](../testing/traceability.md) 双向追溯矩阵。
  3. 在 [architecture.md](../design/architecture.md) 中补齐软件工程复盘识别的关键约束：SDK `net472` x86/x64 双原生 `libSkiaSharp.dll` 打包、1:1 DPI + 1bpp 纯黑白热敏打印保真、跨进程命名 `Mutex` 锁、`.albl` `schemaVersion` fail-closed 策略、`AutoLabelErrorCode` 稳定错误码表、本地诊断日志与设计模式密码 PBKDF2 哈希规范；并在 [test-cases.md](../testing/test-cases.md) 补齐 `TC-FILE-08` 及 `TC-SDK-12` x86/x64 验收要求（案例总数 56 → 57）。
- **受影响文档或功能**：`AGENTS.md` 及 `docs/` 全部文档与 Stitch 原图归档；尚未创建产品代码。
- **关联需求与测试**：覆盖 `REQ-SCOPE-01`~`REQ-ACC-01` 全量需求与 `TC-FILE-01`~`TC-HW-05`（57 条案例）。
- **验证结果**：目录结构、文件归档与相互引用核对完成；**尚未编写产品代码，未执行任何单元测试、集成测试或实机打印测试**。
- **未完成项 / 待确认**：4 项待定决策（见 `prd.md §9`）；M1~M4 共 21 项任务均未开始，下一步按 [status-now.md](status-now.md) 启动包开启 `T1.1`。
