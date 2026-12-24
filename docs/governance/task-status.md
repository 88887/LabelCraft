# 开发任务状态记录

> 当前水位以 [status-now.md](status-now.md) 为准。本文件采用**追加记录原则**，不改写历史状态与证据；任务范围内适用案例未执行或未通过，不得标为已完成。

## 2026-12-22 — 波次 0–3 对标 BarTender 补齐（T2.8-P2/T2.26/T2.8-RC1 收口 + T2.28/T2.29/T2.30，Schema v14 / `0.14.0.0`）：全量自动化与虚拟打印机验证通过、Terra 全部终审通过（实窗与物理机待验）

- **波次 0**：外部编译阻塞解除，修复 `BarcodeHriFormatter.cs` 分段 HRI fail-closed 缺陷后，`T2.8-RC1`、`T2.26`（R4）、`T2.8-P2`（R5）全部获 Codex 6.1 Terra（Medium）终审通过；新增并跑通虚拟打印机全链路验证 `VirtualPrinterEndToEndVerificationTests`（真实 Windows 虚拟打印机驱动探测 + GDI `PreviewPrintController` 零弹窗 2 排渲染 + ZPL/TSPL 虚拟捕获 + 流水号先原子落盘队列失败不回退）。证据：[exec-2026-12-22-wave0-virtual-printer.md](../testing/executions/exec-2026-12-22-wave0-virtual-printer.md)。
- **波次 1（`T2.28` · Schema v13）**：实现对象编组/取消编组、9 宫格动态锚点、设计态参考线与吸附、同类型格式刷、Z-Order 叠放顺序、右键菜单、任意角度旋转（非正交角自动 ZPL 光栅回退）；修复 Terra R1 指出的 `SetRotationAngle` 舍入边界缺陷并获 Terra R2 终审通过。
- **波次 2（`T2.29` · Schema v14 / `0.14.0.0`）**：实现段落两端对齐/缩进/段距/`Error`/`Clip`/`Ellipsis` 溢出策略、真正东亚竖排、表格/布局网格对象（行列合并、边框/反白、单元格数据源绑定与重叠合并 fail-closed 校验）、富文本段级样式与上下标（两阶段动态行高布局）、圆弧路径文字及 ZPL 1bpp 光栅回退；修复 Terra R1/R2 指出的富文本溢出、动态行高与段间距省略号问题并获 Terra R3 终审通过。
- **波次 3（`T2.30`）**：实现图片 1bpp 半色调抖动引擎（Threshold / Floyd-Steinberg / Ordered Bayer 4×4 + 真 1bpp 位打包 `PackTo1BppBytes` 并接入 `SkiaLabelRenderer.DrawImage`）、日期高级编码表与作业元数据、`Epl2PrintBackend` / `CpclPrintBackend`（含浓度/速度/切刀透传）；响应 Terra R1 三项意见整改后获 Terra R2 终审通过。
- **全量验证**：`AutoLabel.sln` 0 错误；`Core.Tests` **152/152**、`Rendering.Tests` **137/137**、`Desktop.Tests` **262/262**、`Mcp.Tests` **37/37**、`Ai.Tests` **17/17**（合计 605/605）、`Sdk.Net472Tests` **x64 & x86 全部通过**。证据：[exec-2026-12-22-waves-1-to-3-bt-alignment.md](../testing/executions/exec-2026-12-22-waves-1-to-3-bt-alignment.md)。Windows 10/11 实窗与物理热敏机实打待补验。

## 2026-12-12 — T2.7 数据源子字符串灵活编排（对象值 / 转换 / 数据类型与 UI-08）：自动化验证通过，待实窗验证与独立复核（未结项）

- 按用户确认的「方案 A + B」完成需求变更（`REQ-DES-06`~`09`、[ADR-0003](../design/adr/ADR-0003-data-source-substrings.md)）全链路实现：Core 扩展 `DataSegment` 与 `SegmentValueResolver`（严格/宽松双模式）、`ExpandedLabelData.ElementValues`、`LabelValidator` 对象引用/循环与参数校验、新增稳定错误码 `ObjectReferenceInvalid` / `DataTypeMismatch`、`.albl` 按需升版（最大 `schemaVersion=2`）；渲染器/ZPL/逐号预览/打印流水线与 SDK 统一读取解析结果；桌面端 `ElementPropertiesDialog` 重构为左侧子字符串树 + 底部工具栏（新建▾/删除/复制/粘贴/上移/下移）+ 右侧「数据源 / 数据类型 / 转换」三页签并支持新建字段自动创建与跨对象粘贴。
- 全量编译 **0 警告 0 错误**；`Core.Tests` **39/39**（含 `TC-DS-01`~`06`）、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **138/138**（含 `TC-DS-07`~`08`）全部通过。
- 流程偏离与遗留：按用户明确指令跳过 Stitch（`UI-08` 设计稿待补）；本次拆解与验证均在当前线程完成，尚未经 `DeepSeek-V4.1-Flash（High）` 独立复核；实窗与实机未执行，暂不得标为已完成。证据：[exec-2026-12-12-t2-7-datasource-substrings.md](../testing/executions/exec-2026-12-12-t2-7-datasource-substrings.md)。

## 2026-12-11 — T4.3-RC1 二次独立复核通过（DeepSeek-V4.1-Flash High）：全部七页自动化开发阶段收口放行（实窗/真实 BarTender/实机仍待验，项目未结项）

- 监督模型 `DeepSeek-V4.1-Flash（High）` 独立全量 Rebuild（0 警告 0 错误）并复跑全部四套测试（`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **133/133**），确认跨进程命名 `Mutex` 锁、`ExtractedItemsListBox` 清单展示、换源/改参自动重置确认及边界回归断言均已关闭，**自动化开发阶段全部收口放行**。已同步修正 `deployment-and-migration.md` 第 3 节「列数」表述与实现风险项完全一致。
- Windows 10/11 实窗、真实 BarTender 2016 联调、真实打印机驱动/热敏实打/扫码与阈值定标、真实跨进程/两机断网与 GPU 均未执行，项目整体维持未结项，转入现场验收。证据：[exec-2026-12-11-t4-3-rc1-e2e.md](../testing/executions/exec-2026-12-11-t4-3-rc1-e2e.md)。

## 2026-12-11 — T4.3-RC1 复核两项阻断项与两项加固项修复：待二次独立复核（自动化 133/133 通过，实窗/真实 BarTender/实机待验）

- 响应 `DeepSeek-V4.1-Flash（High）` 复核意见：`MigrationWizardService.SaveDraftAsync` 接入 `ITemplateLockProvider` 跨进程命名 `Mutex` 锁；`MigrationWizardDialog` 新增 `ExtractedItemsListBox` 列表展示已识别命名数据源与文字/条码对象并与 `deployment-and-migration.md` 第 3 节文案对齐；换源与修改关键参数自动重置确认勾选；`EndToEndAndMigrationTests` 补齐锁获取、清单展示、确认重置、非法宽高/位数/起始号拦截及字段/元素回读断言。
- 全方案构建 **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **133/133** 全通过。证据：[exec-2026-12-11-t4-3-rc1-e2e.md](../testing/executions/exec-2026-12-11-t4-3-rc1-e2e.md) §4。真实 BarTender 2016、实窗与实机未执行，不得结项。

## 2026-12-11 — T4.3-RC1（UI-07 迁移向导）与模拟队列 E2E 实现与自动化验证：待独立复核（自动化 133/133 通过，实窗/真实 BarTender/实机待验）

- 对照 `REQ-MIG-01`、`TC-UI-22` 与 Stitch `UI-07`：新增 `MigrationWizardService` 与 `MigrationWizardDialog.xaml(.cs)`，并在 `MainWindow` 设计模式接入「迁移向导 (.btw)」（日常模式隐藏），严格只读解析副本并校验 SHA-256、显式标记风险项、强制人工确认首批起始号、禁止覆盖源文件并原子生成 `.albl` 草稿；新增 `EndToEndAndMigrationTests.cs`（2 项）覆盖 `TC-UI-22` 与模拟队列 `TC-E2E-01/02`；同步更新 `docs/delivery/deployment-and-migration.md` 第 3 节。
- 全方案构建 **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **133/133** 全通过。证据：[exec-2026-12-11-t4-3-rc1-e2e.md](../testing/executions/exec-2026-12-11-t4-3-rc1-e2e.md)。真实 BarTender 2016、实窗与实机均未执行，不得结项。

## 2026-12-11 — T2.4-RC4 独立复核通过（DeepSeek-V4.1-Flash High）：自动化阶段放行进入 T4.3-RC1（实窗/整体/实机仍待验，未结项）

- 监督模型 `DeepSeek-V4.1-Flash（High）` 独立全量 Rebuild（0 警告 0 错误）、复跑四套测试（`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **131/131**，含 `CanvasSnapAndEditingTests` **3/3**）及 32/32 独立探针，确认吸附/辅助线清零、1bpp 无污染与多选复制/删除无阻断缺陷，自动化阶段放行进入 `T4.3-RC1`；实窗、整体与实机未执行，维持未结项。证据：[exec-2026-12-11-t2-4-rc4.md](../testing/executions/exec-2026-12-11-t2-4-rc4.md)。

## 2026-12-11 — T2.4-RC4 网格与元素吸附、辅助线不输出与多选复制删除实现与自动化验证：待独立复核（自动化 131/131 通过，实窗/整体/实机待验）

- 对照 `REQ-DES-03`、`TC-UI-16`、`TC-UI-07`、`TC-VAL-14` 与 Stitch `UI-02`：新增 `CanvasSnapAndEditService` 并接入 `DesignerCanvasInteractionController` 与 `MainWindow.xaml(.cs)`，实现参考网格叠层、拖动网格/元素边缘中心吸附与蓝色虚线辅助线（严禁输出到 1bpp 打印位图，默认步长/容差显式标注为工程可配置值）、多选复制（独立 ID）/多选删除与单次撤销重做、日常模式只读及 `SetDesignMode` 按钮状态刷新；同步更新 `docs/delivery/user-manual.md` 第 3 节。
- 全方案构建 **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **131/131**（含 `CanvasSnapAndEditingTests` **3/3**）全通过。证据：[exec-2026-12-11-t2-4-rc4.md](../testing/executions/exec-2026-12-11-t2-4-rc4.md)。实窗、整体与实机未执行，不得结项。

## 2026-12-11 — T2.4-RC3 独立复核通过（DeepSeek-V4.1-Flash High）：自动化阶段放行进入 T2.4-RC4（实窗/整体/实机仍待验，未结项）

- 监督模型 `DeepSeek-V4.1-Flash（High）` 独立全量 Rebuild（0 警告 0 错误）、复跑四套测试（`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **128/128**，含 `ElementArrangementTests` **3/3**）及独立边界探针，确认六向对齐与两向等间距分布无阻断缺陷，自动化阶段放行进入 `T2.4-RC4`。非阻断建议（`SetDesignMode` 刷新按钮状态）将在 `T2.4-RC4` 一并补齐；实窗、整体与实机未执行，维持未结项。证据：[exec-2026-12-11-t2-4-rc3.md](../testing/executions/exec-2026-12-11-t2-4-rc3.md)。

## 2026-12-11 — T2.4-RC3 多选六向对齐与两向均匀分布实现与自动化验证：待独立复核（自动化 128/128 通过，实窗/整体/实机待验）

- 对照 `REQ-DES-03`、`TC-UI-12` 与 Stitch `UI-02`：新增 `ElementArrangementService`（六向对齐 `≥2`、两向等间距分布 `≥3`、保持尺寸与两端端点不变、无变化不压撤销栈），升级 `MainWindow.xaml(.cs)` 补齐 8 个排列入口与动态启用/禁用状态、多选保留、单次撤销/重做及保存重开，日常模式只读；同步更新 `docs/delivery/user-manual.md` 第 3 节。
- 全方案构建 **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **128/128**（含 `ElementArrangementTests` **3/3**）全通过。证据：[exec-2026-12-11-t2-4-rc3.md](../testing/executions/exec-2026-12-11-t2-4-rc3.md)。实窗、整体与实机未执行，不得结项。

## 2026-12-11 — T2.2-RC2 二次独立复核通过（DeepSeek-V4.1-Flash High）：自动化阶段放行进入 T2.4-RC3（实窗/整体/实机仍待验，未结项）

- 监督模型 `DeepSeek-V4.1-Flash（High）` 独立全量 Rebuild（0 警告 0 错误）、复跑四套测试（`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **125/125**，含 `MultiColumnLayoutTests` **4/4**）及独立对抗探针，确认 D1（>6 列截断显式提示与行尾省略徽章）与 D2（超宽列数 O(1) 有界预览）均已关闭，自动化阶段放行进入 `T2.4-RC3`。实窗、整体端到端与实机仍未执行，维持未结项。证据：[exec-2026-12-11-t2-2-rc2.md](../testing/executions/exec-2026-12-11-t2-2-rc2.md)。

## 2026-12-11 — T2.2-RC2 复核 D1/D2 修复与全量回归：待二次独立复核（自动化 125/125 通过，实窗/整体/实机待验）

- 响应 `DeepSeek-V4.1-Flash（High）` 复核指出的 D1（>6 列静默丢列）与 D2（超宽列数无界展开）：超 6 列时标题显式标注「仅示意前 6 列，共 N 列」并在每排末尾渲染 `… +K 列` 省略徽章；超 6 列或超 6 排统一走 O(1) 有界预览并校验流水号上限；同步更新 `docs/delivery/user-manual.md` 第 2 节；新增 8 列与 50,000 列回归测试（`MultiColumnLayoutTests` 4/4）。
- 全方案构建 **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **125/125** 全通过。证据：[exec-2026-12-11-t2-2-rc2.md](../testing/executions/exec-2026-12-11-t2-2-rc2.md) §4。实窗、整体与实机未执行，不得结项。

## 2026-12-11 — T2.2-RC2 多列落位示意与多列批次排布规则实现与自动化验证：待独立复核（自动化 124/124 通过，实窗/整体/实机待验）

- 对照 `REQ-PRT-04`、`TC-UI-15`、`TC-BATCH-09~11` 与 Stitch `UI-01`：新增 `MultiColumnLayoutPreviewService`（与 `PrintPipeline` 共用 `BatchDataExpander.Expand` + `PackIntoRows`，大批量安全截断、只读不改文件与进度），在 `MainWindow` 右侧实时预览区新增 `MultiColumnLayoutCard` 并联动打印模式与数量输入实时刷新，同步更新 `docs/delivery/user-manual.md` 第 2 节。
- 全方案构建 **0 警告 0 错误**；`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **124/124**（含 `MultiColumnLayoutTests` **3/3**）全通过。证据：[exec-2026-12-11-t2-2-rc2.md](../testing/executions/exec-2026-12-11-t2-2-rc2.md)。实窗、整体端到端与实机未执行，不得结项。

## 2026-12-11 — T2.5-RC1 独立复核通过（DeepSeek-V4.1-Flash High）：自动化阶段放行进入 T2.2-RC2（实窗/测试页/整体/实机仍待验，未结项）

- 监督模型 `DeepSeek-V4.1-Flash（High）` 独立全量 Rebuild（0 警告 0 错误）、复跑全部测试（`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14**、`Desktop.Tests` **121/121**，含 `PageSetupAndPaperCheckTests` **26/26**）并执行 7/7 独立对抗探针（覆盖 Barcode `segments` 空值与 `LastManualValues` 空值），确认全部 P1/P2/P3 阻断项均已关闭，自动化阶段放行进入 `T2.2-RC2`。
- 非阻断 P3 遗留：后续可在 `ValidationAlertService.ResolveTargets` 增加内存污染集合判空并把 Barcode `segments` 空值用例落盘常驻测试。实窗、测试页实机、整体端到端、真实打印机驱动/热敏实打/容差定标、跨进程/两机断网及 GPU 均未执行，维持未结项。证据：[exec-2026-12-11-t2-5-rc1.md](../testing/executions/exec-2026-12-11-t2-5-rc1.md)。

## 2026-12-11 — T2.5-RC1 嵌套 Segments 与 LastManualValues 空值 fail-closed 补齐：待独立复核放行（自动化 121/121 通过，实窗/整体/实机待验）

- 响应 `DeepSeek-V4.1-Flash（High）` 复核指出的嵌套 `Segments` 与 `LastManualValues` 空值残留：在 `AlblTemplateRepository.LoadAsync` 增加 `TextElement`/`BarcodeElement.Segments` 集合及元素、`RuntimeState.LastManualValues` 空值 fail-closed 校验；`LabelValidator` 对 `Segments == null` 显式记入 `TemplateCorrupted`；`ValidationAlertService.ResolveTargets` 防御 `seg == null`；在 `PageSetupAndPaperCheckTests` 新增回归测试（26 项），含强制 `BindLoadedTemplateToUi()` 失败回滚断言。
- 全方案构建 **0 警告 0 错误**；`Desktop.Tests` **121/121**、`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14** 全通过。证据：[exec-2026-12-11-t2-5-rc1.md](../testing/executions/exec-2026-12-11-t2-5-rc1.md) §7。实窗、整体与实机未执行，不得结项。

## 2026-12-11 — T2.5-RC1 二次复核残留阻断项修复（深层 null fail-closed 与打开回滚）：待终次独立复核（自动化 120/120 通过，实窗/整体/实机待验）

- 响应 `DeepSeek-V4.1-Flash（High）` 二次复核指出的深层 null fail-closed 阻断项：在 `AlblTemplateRepository.LoadAsync` 增加 `Fields`/`Elements` 元素、`RuntimeState` 字典/条目深层 null 与 `Page`/`CalibrationOffset` 非有限数值 fail-closed 校验；在 `LabelValidator` 增加集合与元素 null 防御；在 `MainWindow.OpenTemplateFileAsync` 增加 `BindLoadedTemplateToUi()` 异常时的完整状态回滚；修正 `< 5e-7` 负偏移归零；新增 `tests/AutoLabel.Desktop.Tests/AssemblyInfo.cs` 禁用 WPF STA 并行消除 `Application.LoadComponent` 竞争；新增回归测试至 `PageSetupAndPaperCheckTests`（25 项）。
- 全方案 `dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`Desktop.Tests` **120/120**、`Core.Tests` **33/33**、`Rendering.Tests` **19/19**、`Sdk.Net472Tests` **14/14** 全通过。证据：[exec-2026-12-11-t2-5-rc1.md](../testing/executions/exec-2026-12-11-t2-5-rc1.md) §6。实窗、整体与实机未执行，不得结项。

## 2026-12-11 — T2.5-RC1 独立复核（DeepSeek-V4.1-Flash High）发现项修复与全量回归：待二次独立复核（自动化通过，实窗/整体/实机待验）

- 响应 `DeepSeek-V4.1-Flash（High）` 首轮独立复核结论（P1 fail-closed 缺口及 P2/P3 加固项）：
  - TDD 红灯：在 `tests/AutoLabel.Desktop.Tests/PageSetupAndPaperCheckTests.cs` 新增 4 项回归测试（合计 24 项），先运行确认 4/4 新测试失败。
  - 修复实现：`AlblTemplateRepository.LoadAsync` 与 `LabelValidator.ValidateBeforeExpand` 对 `null` 页面/偏移/字段/元素 fail-closed 返回 `TemplateCorrupted`；`MainWindow.OpenTemplateFileAsync` 失败时保持原加载状态不被污染；`MainWindow.ExecutePrintAsync` 拦截未保存的设计/页面设置修改；`LabelValidator` 与 `PageSetupService` 增加像素可表示与列数防 OOM 安全边界（不编造业务列数上限）；`PageSetupDialog` 保留高精度、消除 `-0`、非法输入清空陈旧驱动卡片、超 6 列标注仅示意前 6 列、行间距标注预留；取消弹窗后主界面同步刷新驱动状态；同步更新 `docs/delivery/user-manual.md` 并明示工程暂定 `1.0 mm` 容差当前仍在门禁生效。
- 全方案 `dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **119/119**、`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Sdk.Net472Tests` **14/14** 全通过。
- 证据：[exec-2026-12-11-t2-5-rc1.md](../testing/executions/exec-2026-12-11-t2-5-rc1.md) §5。实窗、校准测试页实机、整体端到端、真实驱动/热敏打印机、真实跨进程/两机断网与 GPU 均未执行，待二次独立复核，不得结项。

## 2026-12-11 — T2.5-RC1 页面设置与打印偏移校准、整排纸张核对实现与自动化验证：待独立复核（单测与 STA 自动化通过，实窗/测试页/整体/实机待验）

- 对照 `REQ-DES-01`、`REQ-VAL-01`、`task-plan.md`（`T2.5-RC1`）、`test-cases.md`（`TC-UI-18`、`TC-UI-08`、`TC-VAL-03`、`TC-VAL-11`）与 Stitch `UI-03`（不从设计稿编造业务容差或列数上限，校准测试页保持禁用不冒充完成，保留工作区其他改动）：
  - TDD 红灯：新增 `tests/AutoLabel.Desktop.Tests/PageSetupAndPaperCheckTests.cs`（20 项，含 14 项非法/非有限输入边界 Theory 与 6 项 Fact），实现前构建确认退出 1（46 个编译错误），覆盖非法输入拦截、正负偏移与多列整排宽计算、日常模式只读、撤销/重做与真实仓储保存重开、偏移仅作用渲染像素不改元素设计坐标、驱动纸张不可获取/不符拦截（队列 0 提交、进度与文件哈希不变）及修正后放行、`LabelValidator` 无效页面与非正驱动纸张防御校验、测试页按钮保持禁用。
  - 最小实现：新增 `src/AutoLabel.Desktop/Services/PageSetupService.cs`；按 Stitch `UI-03` 升级 `src/AutoLabel.Desktop/Views/PageSetupDialog.xaml(.cs)`（单张尺寸预设与输入、多列步进与整排尺寸条、正负偏移 `±0.1 mm` 微调、驱动纸张核对卡片与「打开驱动首选项」/「重新核对」、右侧排布与偏移示意图、内联校验错误横幅，校准测试页按钮保持禁用）；更新 `src/AutoLabel.Core/Validation/LabelValidator.cs` 增加模板页面/偏移有限性与非正驱动纸张拦截；更新 `src/AutoLabel.Desktop/MainWindow.xaml.cs` 接线与主界面驱动整排尺寸实时预警；同步更新 `docs/delivery/user-manual.md` 第 3 节。
- 全方案 `dotnet build AutoLabel.sln --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **115/115**、`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- 证据：[exec-2026-12-11-t2-5-rc1.md](../testing/executions/exec-2026-12-11-t2-5-rc1.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-18`、`TC-UI-08`、`UI-03`）、校准测试页实机验证、整体端到端（`TC-E2E-01/02`）、真实打印机驱动读取/纸张容差定标（`TC-HW-01`~`03`）、真实跨进程并发/两机断网及 GPU 环境测试未执行，不得标为已完成或结项。

## 2026-12-11 — T2.4-RC5 独立复核

- 检查元素属性与绑定应用流程，独立运行 Desktop.Tests 95/95、0 跳过；实窗、整体和硬件测试未执行，维持待验。下一项 T2.5-RC1。

## 2026-12-11 — T2.4-RC5 六类元素样式、四向旋转、条码码制/HRI 与内容属性实现与自动化验证：待独立复核（单测与 STA 自动化通过，实窗/整体/实机待验）

- 对照 `REQ-DES-02`、`REQ-DES-04`、`task-plan.md`（`T2.4-RC5`）、`test-cases.md`（`TC-UI-17`、`TC-VAL-09~13`、`TC-UI-08`）与 Stitch `UI-02`（不引入示意数值或未确认清晰度阈值，完整保留工作区其他改动）：
  - TDD 红灯：新增 `tests/AutoLabel.Desktop.Tests/ElementPropertiesAndStylesTests.cs`（先 6 项红灯确认 6/6 失败、0 警告 0 错误，实现后补齐至 7 项），覆盖六类元素创建与属性保存重开、12 种码制切换与 HRI 渲染输出差异、无效码制数据打印前拦截与修正后放行、非法属性值拒绝不改模型与撤销栈、修改/取消/撤销/重做保留多段组合与流水号进度、既有模板缺失字体与 `CalibrationOffset` 兼容不改设计坐标及日常模式只读。
  - 最小实现：新增 `src/AutoLabel.Desktop/Services/ElementPropertyService.cs`，升级 `src/AutoLabel.Desktop/MainWindow.xaml(.cs)` 右侧属性检查器，支持文字（本机字体且保留缺失字体名、字号、粗斜、对齐、行距、自动换行）、条码（12 种码制、HRI 显示/隐藏/位置/字号/字体）、文字/条码/图片四向旋转（线框隐藏旋转并保留历史值）、内嵌图片（资源名、保持宽高比、更换图片并去重）、分隔线（水平/垂直、线宽）及边框（线宽、圆角半径）编辑与保存重开，并同步更新 `docs/delivery/user-manual.md` 第 3 节。
- 全方案 `dotnet build AutoLabel.sln --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **95/95**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Core.Tests` **33/33** 全通过。
- 证据：[exec-2026-12-11-t2-4-rc5.md](../testing/executions/exec-2026-12-11-t2-4-rc5.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-17`、`TC-UI-08`、`UI-02`）、整体端到端（`TC-E2E-01/02`）、真实热敏打印机/驱动实测（`TC-HW-01`~`03`）、真实跨进程并发/两机断网及 GPU 环境测试未执行，不得标为已完成或结项。

## 2026-12-11 — T2.1-RC1 保存修复独立复核

- 核对锁内重读、设计指纹/身份冲突检查与运行态合并；独立运行 Desktop.Tests 88/88、0 跳过。真实跨进程、实窗及整体未执行，维持待验；下一项 T2.4-RC5。

## 2026-12-11 — T2.1-RC1 设计器锁内最新状态合并、外部替换 fail-closed 与另存语义修复：待二次独立复核（单测、STA 与 net472 探针通过，实窗/真实跨进程/两机断网/整体/实机待验）

- 响应监督独立复核指出的关键数据安全缺陷（`SaveCurrentTemplateAsync` 与同路径 `SaveAsTemplateAsync` 取锁后直接写回缓存 `_currentLoaded` 含旧 `RuntimeState` 可能覆盖并发打印已落盘进度导致重复流水号；外部替换不得盲覆；不同路径另存需继承最新已保存进度并保留身份隔离）：
  - TDD 红灯：在 `tests/AutoLabel.Desktop.Tests/DesignModeAndTemplateSaveTests.cs` 新增 5 项基于真实 `AlblTemplateRepository`、`CrossProcessTemplateLockProvider`、`PrintPipeline` 与 WPF STA `MainWindow` 的可控测试（`T2_1_RC1_*`，覆盖 42→43 推进及同路径另存、42→10 手改更低值不取最大值、`LastManualValues` 与字段增删/规则变更协调、外部替换不同 `TemplateId`/外部设计变更/损坏/高版本 fail-closed 原文件不变、不同路径另存继承最新进度且身份隔离及损坏源 fail-closed）；修复前运行 `--filter-method "*T2_1_RC1_*"` 确认 **退出 1，5/5 失败**。
  - 最小修复：新增 `src/AutoLabel.Desktop/Services/DesignerTemplateSaveService.cs`，在 `src/AutoLabel.Desktop/MainWindow.xaml.cs` 维护 `_loadedDesignFingerprint`；覆盖保存与同路径另存为在锁内重新 `LoadAsync`，校验 `TemplateId` 与设计态指纹（外部替换/设计变更/损坏/高版本均 fail-closed 保留原文件不变），仅运行态更新时以磁盘权威 `RuntimeState` 按目标字段定义精确裁剪合并（含手改更低值与规则快照，无取最大值启发式）后原子落盘并刷新 UI；不同路径另存为在源文件存在且同 `TemplateId` 时锁内读取最新运行态合并继承（源损坏/高版本 fail-closed），并生成全新独立 `TemplateId` 副本；同步更新 `docs/design/architecture.md` §2.2 与 `docs/delivery/user-manual.md` 第 3 节。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` 与 `net472` x86 构建均 **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **88/88**、`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Sdk.Net472Tests`（x64 **14/14**、x86 **14/14**）全通过。
- 证据：[exec-2026-12-11-t2-1-rc1.md](../testing/executions/exec-2026-12-11-t2-1-rc1.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-01/02/09`、`UI-01`/`UI-02`）、真实跨进程多客户端并发（`TC-FILE-08`/`13`）、真实两机共享断网（`TC-FILE-05`）、整体端到端（`TC-E2E-01/02`）、真实热敏打印机/驱动实测（`TC-HW-01`~`03`）及 GPU 环境测试未执行，不得标为已完成或结项。

## 2026-12-11 — T2.1-RC1 独立复核：保存进度覆盖待修复

- Desktop.Tests 83/83、Core.Tests 33/33 独立通过。`SaveCurrentTemplateAsync` 获取锁后直接保存缓存的 `_currentLoaded`（包括旧 RuntimeState），可能覆盖其他进程更新的流水号进度；须在锁内校验/读取最新磁盘状态并防止丢失更新。另存新路径语义另行核对。实窗及真实跨进程未验。[证据](../testing/executions/exec-2026-12-11-t2-1-rc1.md)。

## 2026-12-11 — T2.1-RC1 双模式权限、密码安全与模板保存/另存回归复核与修复：待独立复核（单测、STA 与 net472 探针通过，实窗/跨进程/两机断网/整体/实机待验）

- 对照 `REQ-AUTH-01/02`、`REQ-FILE-01~03`、`task-plan.md`（`T2.1-RC1`）、`test-cases.md`（`TC-UI-01/02/09`、`TC-FILE-01~03/06/07/09`）与既有 Stitch `UI-01`/`UI-02`，核验现有实现与测试（不清理其他工作区），发现并修复如下缺口：
  - TDD 红灯：在 `tests/AutoLabel.Core.Tests/LocalAppConfigServiceTests.cs` 补充损坏 `config.json` 下 `ResetDesignPassword` 恢复断言，运行 `--filter-method "*TC_UI_09*"` 确认退出 1（`Load()` 抛出 `TemplateCorrupted` 阻断管理员重置）；新增 `tests/AutoLabel.Desktop.Tests/DesignModeAndTemplateSaveTests.cs`（5 项基于真实 `AlblTemplateRepository`、`LocalAppConfigService`、`CrossProcessTemplateLockProvider`、`FakePrintBackend` 与 WPF STA 的端到端回归测试），实现前构建确认退出 1（21 个编译错误）。
  - 最小修复：`LocalAppConfigService.Save` 改用同目录临时文件原子替换、`ResetDesignPassword` 支持从损坏配置重建 PBKDF2 哈希（`Load`/`VerifyDesignPassword` 保持 fail-closed）；`UndoRedoManager` 新增 `CloneTemplate`；`MainWindow` 保存/另存为统一经 `_lockProvider.AcquireAsync` 跨进程锁写入，另存为新路径生成独立 `TemplateId` 副本且仅在落盘成功后切换内存与窗口标题（失败时原文件 SHA-256 与当前状态完好、状态栏明确报错且脱敏），`TryUnlockDesignMode` 捕获损坏配置与异常并脱敏保持日常模式，`ExecutePrintAsync` 成功后记录本机打印机记忆（绝不写入 `.albl`），`ImportImageElementFromFile` 先嵌入图片再推撤销快照并脱敏异常；同步更新 `docs/delivery/user-manual.md` 第 1、3 节。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` 及 `net472` x86 构建均 **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **83/83**、`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Sdk.Net472Tests`（x64 **14/14**、x86 **14/14**）全通过。
- 证据：[exec-2026-12-11-t2-1-rc1.md](../testing/executions/exec-2026-12-11-t2-1-rc1.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-01/02/09`、`UI-01`/`UI-02`）、真实跨进程多客户端并发（`TC-FILE-08`/`13`）、真实两机共享断网（`TC-FILE-05`）、整体端到端（`TC-E2E-01/02`）、真实热敏打印机/驱动实测（`TC-HW-01`~`03`）及 GPU 环境测试未执行，不得标为已完成或结项。

## 2026-12-11 — T2.3-RC2 取消状态独立复核

- 核对提交尝试与流水号落盘分别标记；独立运行 Desktop.Tests 78/78、0 跳过。真实队列、实窗和整体测试未执行，维持待验；下一项 T2.1-RC1。

## 2026-12-11 — T2.3-RC2 固定模式与队列提交阶段取消区分修复：待三次复核（单测、STA 与 net472 探针通过，实窗/真实驱动/两机断网/整体/实机待验）

- 响应二次独立复核指出的固定内容/SDK 模式 `serialPersisted=false` 不能代表未执行 `SubmitAsync`、进入提交后取消仍被 UI 错误声称未提交可能误导重复打印的缺陷：
  - TDD 红灯：在 `tests/AutoLabel.Desktop.Tests/ValidationAlertAndGuidanceTests.cs` 新增真实 `AlblTemplateRepository` + 可控 `FakePrintBackend` + WPF STA 复现用例（固定内容模式提交前取消与提交中取消两路径），修复前运行 `--filter-method "*FixedContent_Cancel*"` 确认退出 1（提交中取消用例失败，UI 输出「打印已取消，未提交至打印队列，流水号进度未发生变化。」）。
  - 最小修复：在 `src/AutoLabel.Printing/PrintPipeline.cs` 为 `PrintPipelineResult` 与 `PrintPipelineCanceledException` 新增独立 `SubmissionAttempted` 标志，显式区分是否已进入 `_backend.SubmitAsync` 与流水号进度是否已落盘（`SerialProgressPersisted`），进入 `SubmitAsync` 前先检 `ct.ThrowIfCancellationRequested()`，在 `serialPersisted || submissionAttempted` 时抛出脱敏的 `PrintPipelineCanceledException : OperationCanceledException`（维持 SDK `OperationCanceledException` 兼容语义且不泄露路径/堆栈）；在 `src/AutoLabel.Desktop/MainWindow.xaml.cs` 按 2×2 组合分别提示——进入提交后取消提示队列结果不确定并请检查打印机队列、绝不误报未提交，提交前取消可声称未提交，进度标记独立准确并按需重载最新进度、恢复交互；同步补充 `ValidationAlertAndGuidanceTests.cs`（78 项）、`Sdk.Net472Tests/Program.cs`（14/14）及 `docs/delivery/user-manual.md` 第 4 节。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` 及 `net472` x86 构建 **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **78/78**、`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Sdk.Net472Tests`（x64 **14/14**、x86 **14/14**）全通过。
- 证据：[exec-2026-12-11-t2-3-rc2.md](../testing/executions/exec-2026-12-11-t2-3-rc2.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-21`、`TC-UI-06`、`UI-06`）、真实驱动与热敏打印机/Windows Spooler 队列取消及清晰度实测（`TC-HW-01`~`03`）、真实两机共享断网（`TC-FILE-05`）、真实跨进程并发、整体端到端（`TC-E2E-01/02`）及 GPU 环境测试未执行，不得标为已完成或结项。

## 2026-12-11 — T2.3-RC2 固定模式取消提示待修复

- 独立 Desktop.Tests 76/76 通过；固定内容模式 `serialPersisted` 始终为 false，队列提交期间取消仍提示未提交，可能误导补打。须区分是否开始提交而非仅凭流水号落盘标志；实窗和真实队列未验。[证据](../testing/executions/exec-2026-12-11-t2-3-rc2.md)。

## 2026-12-11 — T2.3-RC2 取消异常与 Dispatcher 异步重检修复：待二次复核（单测、STA 与 net472 探针通过，实窗/真实驱动/两机断网/整体/实机待验）

- 响应独立复核指出的进度落盘后 `SubmitAsync` 抛 `OperationCanceledException` 直接向上传播导致界面不能可靠告知进度已保存与重载，以及 `Dispatcher.BeginInvoke` `async void` 异常传播隐患：
  - TDD 红灯：在 `tests/AutoLabel.Desktop.Tests/ValidationAlertAndGuidanceTests.cs` 新增真实 `AlblTemplateRepository` + 可控 `FakePrintBackend` + WPF STA 复现用例（落盘前取消与落盘后取消两路径），修复前运行 `--filter-method "*Cancel*"` 确认 2 项均失败（退出 1，`OperationCanceledException` 直接穿透）。
  - 最小修复：在 `src/AutoLabel.Printing/PrintPipeline.cs` 新增 `PrintPipelineCanceledException : OperationCanceledException`（含 `SerialProgressPersisted`），落盘前与 SDK 模式（`SdkFixedSerial`）维持原样抛出 `OperationCanceledException` 不破坏 SDK 取消契约，仅在原子落盘后提交阶段取消时记录日志并抛出脱敏的 `PrintPipelineCanceledException(SerialProgressPersisted = true)`；在 `src/AutoLabel.Desktop/MainWindow.xaml.cs` 中 `ExecutePrintAsync` 区分落盘后取消（明确告知提交结果不确定、进度已保存不回退并重载最新进度、恢复交互）与落盘前取消（告知未提交且进度未变、不声称已保存、恢复交互），并将 `Dispatcher.BeginInvoke` 重检改为 `ScheduleRevalidatePrint()` → `ExecuteRevalidatePrintSafeAsync()` 统一捕获脱敏；补充 `ValidationAlertAndGuidanceTests.cs`（4 项）、`DailyPrintWorkbenchTests.cs`（更新 Part 2）与 `Sdk.Net472Tests/Program.cs`（12/12）覆盖。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` 及 `net472` x86 构建 **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **76/76**、`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Sdk.Net472Tests`（x64 **12/12**、x86 **12/12**）全通过。
- 证据：[exec-2026-12-11-t2-3-rc2.md](../testing/executions/exec-2026-12-11-t2-3-rc2.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-21`、`TC-UI-06`、`UI-06`）、真实驱动与热敏打印机/Windows Spooler 队列取消及清晰度实测（`TC-HW-01`~`03`）、真实两机共享断网（`TC-FILE-05`）、真实跨进程并发、整体端到端（`TC-E2E-01/02`）及 GPU 环境测试未执行，不得标为已完成或结项。

## 2026-12-11 — T2.3-RC2 独立复核：取消异常状态待验证

- 独立 Desktop.Tests 72/72 通过；`PrintPipeline` 在进度落盘后遇 `OperationCanceledException` 直接抛出，界面可能无法区分进度已保存的失败。需模拟取消发生位置、核对状态与交互恢复，并保持 SDK 取消契约；实窗和真实队列未验。[证据](../testing/executions/exec-2026-12-11-t2-3-rc2.md)。

## 2026-12-11 — T2.3-RC2 打印前校验拦截与引导（UI-06）实现与自动化验证：待复核（单测、STA 与 net472 探针通过，实窗/真实驱动/两机断网/整体/实机待验）

- 对照 `REQ-VAL-01`~`03`、`REQ-FILE-04`、`task-plan.md`（`T2.3-RC2`）、`test-cases.md`（`TC-UI-21`、`TC-VAL-01`~`08`/`15`、`TC-FILE-04`/`05`、`TC-UI-06`）与 Stitch `UI-06`（不编造未确认清晰度/纸张容差阈值，完整保留其他工作区改动）：
  - TDD 红灯：新增 `tests/AutoLabel.Desktop.Tests/ValidationAlertAndGuidanceTests.cs`（6 项真实交互路径 + `FakePrintBackend` + 真实 `AlblTemplateRepository` 用例，覆盖字段/码制错误与定位、缺字体打开即提示与打印拦截、不可用打印机与纸张不可读/不符、自动换行溢出/边界放行与清晰度拦截、只读/写入失败保护与非破坏性权限重检、纠正后重试、队列拒绝与提交异常后已落盘进度不回退、对外脱敏与诊断日志、Stitch `UI-06` 弹窗交互），实现前确认构建退出 1（42 个编译错误）。
  - 最小实现：新增 `src/AutoLabel.Desktop/Services/ValidationAlertService.cs`，升级 `src/AutoLabel.Desktop/Views/ValidationAlertWindow.xaml(.cs)` 与 `src/AutoLabel.Desktop/MainWindow.xaml.cs`（打开模板即检测缺失字体、分类卡片与字段/元素/纸张对比展示、四类引导操作与「重新校验并打印」闭环）；补全 `DailyPrintWorkbenchService.SanitizeErrorMessage` 全错误码兜底与堆栈/路径脱敏；修正 `PrintPipeline.ExecuteAsync` 中 `serialPersisted` 仅在 `SaveRuntimeStateAtomicAsync` 成功后置 `true` 且队列提交拒绝或抛异常后保持 `true` 不回退；同步更新 `docs/delivery/user-manual.md` 第 4 节。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **72/72**（含 6 项新增 + 66 项回归）、`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Sdk.Net472Tests`（`net472` x64 **10/10**、x86 **10/10**）全通过。
- 证据：[exec-2026-12-11-t2-3-rc2.md](../testing/executions/exec-2026-12-11-t2-3-rc2.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-21`、`UI-06`）、真实驱动纸张读取与热敏打印机/Windows Spooler 实机（`TC-HW-01`~`03`）、真实两机共享断网（`TC-FILE-05`）、真实跨进程并发、整体端到端（`TC-E2E-01/02`）及 GPU 环境测试未执行，不得标为已完成或结项。

## 2026-12-11 — T2.6-RC2 锁内确认修复独立复核

- 核对确认凭据与锁内规则、进度的匹配及请求传递；独立运行 Desktop.Tests 66/66、Core.Tests 33/33，均 0 跳过。真实跨进程、实窗及整体测试未执行，维持待验。下一项 T2.3-RC2。

## 2026-12-11 — T2.6-RC2 锁内流水号确认绑定安全缺陷修复：待二次复核（单测、STA 与 net472 探针通过，实窗/真实跨进程/整体/实机待验）

- 响应独立复核指出的 UI 按缓存模板/进度判断确认、锁内重载后核心以 `ManualSerialStarts` 含字段即视为确认的竞态绕过缺陷：
  - TDD 红灯：在 `tests/AutoLabel.Desktop.Tests/SerialRuleAndMultiSegmentTests.cs` 新增可控真实 `AlblTemplateRepository` + `PrintPipeline` 锁内重载 + `FakePrintBackend` 复现用例 `TC_BATCH_04_05_06_ExternalRuleAndInFlightProgressChange_CannotBypassConfirmationWithStaleManualStartOrOldConfirmation`，修复前确认 1 项失败（外部改前缀后旧手动号绕过确认）。
  - 最小修复：在 `BatchModels.cs`、`SerialRuleChangeEvaluator.cs`、`BatchDataExpander.cs`、`PrintPipeline.cs`、`DailyPrintWorkbenchService.cs`、`MainWindow.xaml.cs` 引入 `SerialRuleConfirmation` 与 `PrintExecutionPlan.SerialRuleConfirmations`，将人工确认严格绑定至锁内规则（`Prefix`/`Suffix`/`DigitLength`）及进度状态（`LastUsedNumber`/规则快照/`RequiresManualConfirmation`），避免仅因传入 `ManualSerialStarts` 默认放行；在途进度或规则变动后旧确认失效并拦截（进度不变、提交次数 0）；收到 `SerialConfirmationRequired` 后 UI 自动重载磁盘最新规则供人工核实；保持单独增位延续补零、`FixedContent` 拦截与 `SdkFixedSerial` 双目标契约不变。同步更新 `architecture.md` 与 `test-cases.md`。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Core.Tests` **33/33**、`AutoLabel.Desktop.Tests` **66/66**、`AutoLabel.Rendering.Tests` **19/19**、`AutoLabel.Sdk.Net472Tests`（`net472` x64 **10/10**、x86 **10/10**）全通过。
- 证据：[exec-2026-12-11-t2-6-rc2.md](../testing/executions/exec-2026-12-11-t2-6-rc2.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-20`）、真实跨进程多客户端并发、整体端到端（`TC-E2E-01/02`）、真实热敏打印机/驱动队列、两机共享断网及 GPU 环境测试未执行，不得标为已完成或结项。

## 2026-12-11 — T2.6-RC2 独立复核：锁内确认待修复

- Desktop.Tests 独立 65/65 通过。界面按缓存模板及状态判断是否确认；PrintPipeline 锁内重载后，BatchDataExpander 以 `ManualSerialStarts` 含字段认定已确认。外部在两步之间修改规则时可能未经人工核实而提交，须复现并保证确认绑定实际锁内规则。实窗及整体未执行。[证据](../testing/executions/exec-2026-12-11-t2-6-rc2.md)。

## 2026-12-11 — T2.6-RC2 流水号规则与多段有序组合实现与自动化验证：待复核（单测与 STA 自动化通过，实窗与实机待验）

- 对照 `REQ-DES-04/05`、`task-plan.md`（`T2.6-RC2`）、`test-cases.md`（`TC-UI-20`、`TC-BATCH-01/02/04~06`、`TC-VAL-13`）与 Stitch `UI-04`/`UI-02`：
  - TDD 红灯：新增 `tests/AutoLabel.Desktop.Tests/SerialRuleAndMultiSegmentTests.cs`（4 项用例）与 `tests/AutoLabel.Core.Tests/CrossProcessLockAndValidationTests.cs`（`TC_UI_20_InvalidSegmentFieldReferenceAndSerialRuleBounds_AreRejectedBeforeExpand`），实现前确认 Core 1 项失败、Desktop 56 个编译错误。
  - 实现内容：`SerialRuleChangeEvaluator.RequiresManualConfirmation`、`LabelValidator` 流水号规则上限与无效段字段引用校验、`FieldConfigurationService` 流水号规则校验/实时预览与多段校验、`FieldManagementDialog`（`UI-04`）流水号规则配置与取消保留、`DailyPrintWorkbenchService` 打印前规则变更人工核实拦截、`MainWindow`（`UI-02`/`UI-01`）对象多段有序组合编辑器（添加/删除/上移下移排序、多对象复用、无效字段拦截、取消恢复）与打印前核实横幅；严格区分规则修改与打印提交，不改写或重置历史进度，日常模式只读。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **65/65**、`AutoLabel.Core.Tests` **32/32**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- 证据：[exec-2026-12-11-t2-6-rc2.md](../testing/executions/exec-2026-12-11-t2-6-rc2.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-20`）、整体端到端（`TC-E2E-01/02`）、真实热敏打印机/驱动队列、`net472` 探针、跨进程/两机断网及 GPU 环境测试未执行，不得标为已完成或结项。

## 2026-12-11 — T2.6-RC1 空格式兼容修复独立复核

- 已核对默认格式与展开器一致；独立运行 Desktop.Tests 61/61、0 跳过。实窗、整体与设备测试未执行，维持待验；下一项 T2.6-RC2。

## 2026-12-11 — T2.6-RC1 旧模板日期/时间空格式兼容性缺陷修复：待二次复核（单测与 STA 自动化通过，实窗与实机待验）

- 响应独立复核指出的 `BatchDataExpander` 对 `CurrentDate`/`CurrentTime` `null`/空白格式采用默认 `yyyyMMdd` / `HH:mm:ss`、而 `FieldConfigurationService.ValidateDateTimeFieldInput` 拒绝空格式导致合法旧模板无法应用其他字段变更的问题：
  - TDD 红灯：在 `tests/AutoLabel.Desktop.Tests/FieldConfigurationTests.cs` 新增 `LegacyTemplate_WithNullOrBlankDateTimeFormat_CanEditOtherFields_SaveReopenAndExpandWithDefaults`（真实 `AlblTemplateRepository` 落盘加载含 `null`/空白日期时间格式的旧模板、仅编辑人工字段、应用保存重开并验证展开仍输出默认格式），修复前运行确认 1 项失败（`字段「旧日期」：日期/时间格式不能为空...`）。
  - 最小修复：在 `BatchDataExpander` 抽出 `DefaultDateFormat`/`DefaultTimeFormat` 常量（不改展开行为）；在 `FieldConfigurationService` 新增 `GetEffectiveDateTimeFormat` 并使 `ValidateDateTimeFieldInput` 对 `null`/空/空白格式按默认格式校验与预览、仍拒绝非法非空格式；在 `FieldManagementDialog` 应用时保留空白格式为 `null` 并在列表与 `MainWindow` 数据源列表展示有效格式。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **61/61**、`AutoLabel.Core.Tests` **31/31**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- 证据：[exec-2026-12-11-t2-6-rc1.md](../testing/executions/exec-2026-12-11-t2-6-rc1.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-19`）、整体端到端（`TC-E2E-01/02`）、真实热敏打印机/驱动队列、`net472` 探针、跨进程/两机断网及 GPU 环境测试未执行，不得标为已完成或结项。

## 2026-12-11 — T2.6-RC1 独立复核：待修复

- Desktop.Tests 60/60、Core.Tests 31/31 独立通过；字段管理拒绝空日期/时间格式，而批次展开器将其作为默认格式，导致兼容旧模板时无法应用其他更改。需补回归并统一语义；实窗未执行。证据：[执行记录](../testing/executions/exec-2026-12-11-t2-6-rc1.md)。

## 2026-12-11 — T2.6-RC1 字段与数据源配置实现与自动化验证：待复核（单测与 STA 自动化通过，实窗与实机待验）

- 对照 `REQ-DES-04`、`task-plan.md`（`T2.6-RC1`）、`test-cases.md`（`TC-UI-19`、`TC-VAL-04/05/13`）与 Stitch `UI-04`/`UI-02`（不扩展 `T2.6-RC2` 流水号规则编辑与多段有序组合编辑器，不编造阈值）：
  - 先写 `tests/AutoLabel.Desktop.Tests/FieldConfigurationTests.cs`（5 项用例）及 `tests/AutoLabel.Core.Tests/CrossProcessLockAndValidationTests.cs`（1 项非法日期/时间格式与非正数定长前置校验用例）确认 TDD 红灯（Core 31 项中 1 项失败，Desktop 28 个编译错误）。
  - 实施最小实现：新增 `FieldConfigurationService` 与 Stitch `UI-04` 风格 `FieldManagementDialog`（人工必填/定长/SDK 名且不限字符类型、当前日期无偏移自定义格式、当前时间自定义格式、实时预览、无效规则提示、引用计数与删除拦截、既有流水号只读保留）；在 `MainWindow`（`UI-02`）新增设计模式专属 `FieldManagerBtn`、左侧 `数据源（字段）` 列表及右侧属性检查器 `内容数据源绑定`（固定值、多对象引用同一字段、保留既有 `>1` 段多段组合、日常模式严格只读）；在 `LabelValidator`/`BatchDataExpander` 补齐无效日期时间格式与非正数定长校验。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **60/60**、`AutoLabel.Core.Tests` **31/31**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- 证据：[exec-2026-12-11-t2-6-rc1.md](../testing/executions/exec-2026-12-11-t2-6-rc1.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-19`）、整体端到端（`TC-E2E-01/02`）、真实热敏打印机/驱动队列、`net472` 探针、跨进程/两机断网及 GPU 环境测试未执行，不得标为已完成或结项。

## 2026-12-11 — T2.2-RC1 重入修复独立复核

- 已核对打印在途守卫、finally 恢复和模板会话校验；Desktop.Tests 独立运行 55/55、0 跳过。实窗、真实队列和整体测试未执行，维持待验。下一项 T2.6-RC1 依计划实施。

## 2026-12-11 — T2.2-RC1 异步打印重入保护与切模板防错刷新修复：待二次复核（单测与 STA 自动化通过，实窗与实机待验）

- 响应独立复核指出的 `ExecutePrintAsync` 异步等待期间按钮/`F9` 可重入并可能以同一手动起始号提交重复流水号风险：先在 `tests/AutoLabel.Desktop.Tests/DailyPrintWorkbenchTests.cs` 新增可控阻塞异步 `FakePrintBackend`、WPF STA `DispatcherSynchronizationContext` 消息泵与真实 `MainWindow` 按钮 `ClickEvent` / 窗口 `F9` `KeyDownEvent` 的 3 项用例，修复前确认红灯失败（55 项中 3 项失败，在途打印期间按钮仍可用且重入进入模板锁阻塞等待）。
- 最小修复 `src/AutoLabel.Desktop/MainWindow.xaml.cs`（未修改 `PrintPipeline.cs`，不改变锁内流水号先原子落盘与队列拒绝不自动回退规则）：新增 `_isPrinting` 重入守卫与 `PrintNowBtn.IsEnabled = false` 禁用并在 `finally` 统一恢复交互（覆盖成功、校验拦截、队列拒绝与异常路径），同步守卫 `OnWindowKeyDown(F9)`、`OnPrintClick` 与 `TriggerShortcutF9ForTestAsync`；新增 `_templateSessionVersion` 并在 `await` 返回前后比对会话版本与文件路径，避免打印期间切换模板导致错刷 UI 与状态。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **55/55**、`AutoLabel.Core.Tests` **30/30**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- 证据：[exec-2026-12-11-t2-2-rc1.md](../testing/executions/exec-2026-12-11-t2-2-rc1.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-14`、`TC-UI-01/03/04/06`）、真实热敏打印机/驱动队列、`net472` 探针、整体端到端（`TC-E2E-01/02`）、跨进程/两机断网及 GPU 环境测试未执行，不得标为已完成或结项。

## 2026-12-11 — T2.2-RC1 独立复核：重复提交风险待验证

- 独立 Desktop.Tests 52/52 通过。`ExecutePrintAsync` 的 await 期间未见按钮/F9 重入保护，且请求携带手动起始号；快速重复触发可能提交重复流水号，须测试并修复。实窗及真实队列未执行。[执行记录](../testing/executions/exec-2026-12-11-t2-2-rc1.md)。

## 2026-12-11 — T2.2-RC1 日常打印工作台实现与自动化验证：待复核（单测与 STA 自动化通过，实窗与实机待验）

- 对照 `REQ-AUTH-01`、`REQ-FILE-03`、`REQ-PRT-01/02`、`task-plan.md`（`T2.2-RC1`）与 Stitch `UI-01`（不引入未确认数量快捷项或阈值），新增 `src/AutoLabel.Desktop/Services/DailyPrintWorkbenchService.cs` 并更新 `src/AutoLabel.Desktop/MainWindow.xaml.cs`：修复记忆打印机缺失时清空选中并拦截提示、所选打印机不可用状态与拦截、扫码枪回车顺序跳框与 `F9` 免预览直打、固定/流水号数量与手改起始号严格整数校验（不静默回退默认号）、流水号先原子落盘后提交队列且队列拒绝不自动回退并重载进度/展示驱动状态、对外错误脱敏及日常打印模式版式只读守卫。
- 先新增 `tests/AutoLabel.Desktop.Tests/DailyPrintWorkbenchTests.cs`（21 项 WPF STA 用例）确认红灯失败（退出 1，24 个编译错误），最小实现后全部转绿。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **52/52**（含 21 项 `T2.2-RC1` 新增 + 31 项回归）、`AutoLabel.Core.Tests` **30/30**（含 `TC-BATCH-03/08`）、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- 证据：[exec-2026-12-11-t2-2-rc1.md](../testing/executions/exec-2026-12-11-t2-2-rc1.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-14`、`TC-UI-01/03/04/06`）、真实热敏打印机/驱动队列、`net472` 探针、整体端到端（`TC-E2E-01/02`）、跨进程/两机断网及 GPU 环境测试未执行，不得标为已完成或结项。

## 2026-12-11 — T2.3-RC1 跳转修复独立复核

- 代码按页码解析并对前导零提示，Desktop.Tests 独立运行 31/31、0 跳过；TC-UI-13/05 实窗和整体测试未执行，维持待验。下一项 T2.2-RC1 按计划实施。

## 2026-12-11 — T2.3-RC1 页码输入语义收口修复与自动化验证：待复核（单测与 STA 自动化通过，实窗待验）

- 响应独立复核指出的纯数字流水号与页码输入歧义：对照 `REQ-PRT-05`、`task-plan.md` 与 Stitch `UI-05` 确认输入框为 1-based 页码语义（未确认支持格式化流水号输入），移除 `SerialPreviewController.TryNavigateByInput` 中未确认的流水号回退解析与「或有效流水号」误导提示，改为严格 1-based 正整数页码解析（拒绝带前导零的纯数字如 `0042`/`01`、`+3`、非整数、格式化流水号及越界页码），并补充 `SerialPreviewWindow` 页码 `ToolTip` 与明确提示。
- 先在 `tests/AutoLabel.Desktop.Tests/SerialPreviewWindowTests.cs` 新增 `SerialPreviewWindow_NumericOnlySerial_PageSemanticsDoNotMisjumpOrClaimSerialInput` 验证红灯失败（31 项中 1 项失败：`"0042"` 误跳至第 42 页），修复并补充越界/非法输入断言后全部转绿。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **31/31**（含纯数字流水号冲突、进度不变、空范围及越界回归 + 25 项 RC1/RC2 回归）、`AutoLabel.Core.Tests` **30/30**（含 `TC-BATCH-01/02`）、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- 证据：[exec-2026-12-11-t2-3-rc1.md](../testing/executions/exec-2026-12-11-t2-3-rc1.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-13`、`TC-UI-05`）、`net472` 探针、整体端到端（`TC-E2E-01/02`）、跨进程/两机断网与实机硬件测试未执行，不得标为已完成或结项。

## 2026-12-11 — T2.3-RC1 独立复核：待修复

- Desktop.Tests 独立 30/30 通过。`TryNavigateByInput` 优先按整数解析页码，纯数字流水号（如 `0042`）会被当作第 42 张，和可按格式化流水号跳转的实现声明不符；需明确输入语义并补测。实窗未执行。证据见 [执行记录](../testing/executions/exec-2026-12-11-t2-3-rc1.md)。

## 2026-12-11 — T2.3-RC1 独立逐号打印预览实现与自动化验证：待复核（单测与 STA 自动化通过，实窗待验）

- 严格按 `T2.3-RC1`（`REQ-PRT-05`、`TC-UI-13`、`TC-UI-05`）与 Stitch `UI-05` 新增 `SerialPreviewController` 并更新 `SerialPreviewWindow.xaml(.cs)`，支持首张/上一张/下一张/末张、按 1-based 序号及格式化流水号跳号、当前字段与条码内容核对、空范围与越界安全处理，严格不修改 `.albl` 文件与流水号进度；未实现需求外缩放、多列整排视图切换、设计稿示例清晰度阈值或预览内打印入口，未清理或覆盖其他工作区改动。
- 先编写 `tests/AutoLabel.Desktop.Tests/SerialPreviewWindowTests.cs`（5 项 WPF STA 测试）并验证红灯失败（退出 1，86 编译错误），再最小实现转绿。
- 全方案 `dotnet build AutoLabel.sln` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **30/30**（含 5 项新增 + 25 项 RC1/RC2 回归）、`AutoLabel.Core.Tests` **30/30**（含 `TC-BATCH-01/02`）、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- 证据：[exec-2026-12-11-t2-3-rc1.md](../testing/executions/exec-2026-12-11-t2-3-rc1.md)。Windows 10/11 真实交互桌面实窗（`TC-UI-13`、`TC-UI-05`）、`net472` 探针重跑、整体端到端（`TC-E2E-01/02`）、跨进程/两机断网与实机硬件测试未执行，不标为已完成。

## 2026-12-11 — Stitch 页面静态对照

- 完成 UI-01~07 设计稿与 XAML/代码对照；字段规则和迁移向导未发现对应界面，其他页面存在功能与布局差距。证据：[对照记录](../testing/executions/exec-2026-12-11-stitch-ui-comparison.md)。T2.4-RC3 已请求停止、结果待核对；实窗与整体测试未执行。

## 2026-12-11 — T2.4-RC3 多选对齐与均匀分布：待实施

- RC2 Desktop.Tests 独立复跑 25/25 通过，实窗未执行。T2.4 已确认的多选对齐和均匀分布仅实现左/顶对齐，登记 RC3 与 TC-UI-12；未实施及测试。

## 2026-12-11 — T2.4-RC2 缩放尺寸边界修复与自动化验证：待复核（单测与 STA 事件链通过，实窗待验）

- 消除独立复核指出的未经确认 `0.5 mm` / `0.1 mm` 缩放业务下限：在 `DesignerCanvasInteractionController` 移除 `MinElementSizeMm`，改为仅受 2 位小数数值精度步长 `MinPositivePrecisionStepMm = 0.01`（对既有 `< 0.01 mm` 正尺寸元素取 `Math.Min(0.01, init)` 保持自身正下界不向上跳变）约束，保证严格正值、无翻转、对侧锚定、图片等比与单次撤销；`MainWindow` 新增 `FormatMmForInspector` 与 `double.IsFinite` 校验，使属性显示与现有正数输入规则一致。
- 先补 `< 0.5 mm` / `< 0.1 mm` / `< 0.01 mm` 与反向拖动边界测试确认失败（25 项中 2 项失败），实施修复后全通过。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **25/25**、`AutoLabel.Core.Tests` **30/30**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- 证据：[exec-2026-12-11-t2-4-rc2.md](../testing/executions/exec-2026-12-11-t2-4-rc2.md)。真实交互桌面实窗（`TC-UI-11`、`TC-UI-10`、`TC-UI-01`/`07`/`08`）、`net472` 探针重跑、整体端到端与实机硬件测试未执行，不标为已完成。

## 2026-12-11 — T2.4-RC2 独立复核：待修复

- Desktop.Tests 独立重跑 24/24 通过；代码新增未确认的 0.5 mm 最小尺寸及 0.1 mm 下限，超出尺寸须为正的约束。需消除未确认阈值并补测，实窗未执行。证据：[执行记录](../testing/executions/exec-2026-12-11-t2-4-rc2.md)。

## 2026-12-11 — T2.4-RC2 八点缩放实现与自动化验证：待复核（单测与 STA 事件链通过，实窗待验）

- 严格按 `T2.4-RC2`、`TC-UI-11` 与 Stitch `UI-02` 实现设计器选中元素 8 控制点缩放（`DesignerCanvasInteractionController`、`MainWindow.xaml/.cs`、`SkiaLabelRenderer.RenderOptions.ThrowOnLowBarcodeClarity`），未扩展吸附/标尺/字段规则 UI；先编写 `tests/AutoLabel.Desktop.Tests/DesignerCanvasResizeTests.cs`（14 项）并验证实现前失败，再实施通过。
- 覆盖 8 方向控制点单轴/双轴与对侧锚定、`ImageElement.KeepAspectRatio` 比例规则、缩至零/反向正尺寸钳制、窗口尺寸变化与 `CalibrationOffset` 映射、单次缩放单次撤销重做、`Escape` 与 `SetDesignMode(false)` 取消回滚（先取消再释放捕获）、日常打印只读、`.albl` 保存重开与文字/条码/图片预览一致性。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **24/24**、`AutoLabel.Core.Tests` **30/30**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- 证据：[exec-2026-12-11-t2-4-rc2.md](../testing/executions/exec-2026-12-11-t2-4-rc2.md)。真实交互桌面实窗（`TC-UI-11`、`TC-UI-10`、`TC-UI-01`/`08`）、`net472` 探针重跑、整体端到端与实机硬件测试未执行，不标为已完成。

## 2026-12-11 — T2.4-RC2 八点缩放：待实施

- 现有 Stitch UI-02 已显示八个控制点，源码尚未实现；登记 T2.4-RC2 和 TC-UI-11，关联 REQ-DES-03。未执行缩放测试及实窗验收。

## 2026-12-11 — T2.4-RC1 事件顺序修复独立复核

- 检查代码确认切换模式先取消并回滚拖动、再释放捕获；独立运行 Desktop.Tests 10/10 通过，0 跳过。实窗、完整 TC-UI-07 与整体验证仍未执行，维持待验。证据：[执行记录](../testing/executions/exec-2026-12-11-t2-4-rc1.md)。

## 2026-12-11 — T2.4-RC1 鼠标捕获释放顺序修复与 WPF 事件链回归验证：待复核（单测与 STA 事件链通过，实窗待验）

- 修复 `MainWindow.SetDesignMode(false)` 事件顺序：先执行 `_canvasInteraction.CancelDrag(..., revertPosition: true)` 回滚坐标并清除拖动状态，再释放鼠标捕获并刷新对象树/属性栏，避免 `ReleaseMouseCapture()` 同步触发 `LostMouseCapture` 提前提交拖动；同步调整 `CompleteCanvasDrag()` 先 `PointerUp` 再释放捕获并加固 `OnDesignerCanvasLostMouseCapture` 的 `_isDesignMode && _canvasInteraction.IsDragging` 守卫。
- 新增 `tests/AutoLabel.Desktop.Tests/MainWindowDragCaptureOrderTests.cs`（3 项 WPF STA `MainWindow` + `UIElement.LostMouseCaptureEvent` 路由事件回归测试）。
- 全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` **0 警告 0 错误**；`AutoLabel.Desktop.Tests` **10/10**、`AutoLabel.Core.Tests` **30/30**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- 证据：[exec-2026-12-11-t2-4-rc1.md](../testing/executions/exec-2026-12-11-t2-4-rc1.md)。真实交互桌面实窗（`TC-UI-10`、`TC-UI-01`/`07`/`08`）、`net472` 探针重跑、整体端到端及实机硬件测试未执行，不标为已完成。

## 2026-12-11 — T2.4-RC1 独立复核：待修复

- 控制器测试独立重跑 7/7 通过；WPF 事件链未被该单测覆盖。`SetDesignMode(false)` 先释放捕获，可能同步触发 `LostMouseCapture` 并提交未完成拖动，随后取消已无法恢复。须修复事件顺序并验证。实窗未执行，不得结项。证据见 [执行记录](../testing/executions/exec-2026-12-11-t2-4-rc1.md)。

## 2026-12-11 — T2.4-RC1 实现与自动化验证：待复核（单测通过，实窗待验）

- 严格按 `T2.4-RC1` 范围与 Stitch `UI-02` 实现设计模式画布单元素点选与拖动（`DesignerCanvasInteractionController`、`UndoRedoManager` 快照扩展、`MainWindow.xaml/.cs` 鼠标交互与选中框/坐标徽章同步），不扩展缩放/吸附/字段规则 UI；日常打印模式保持只读。
- 独立目录与全方案 `dotnet build AutoLabel.sln -c Debug --no-restore` 均 0 警告 0 错误（未关闭任何用户进程）；`AutoLabel.Desktop.Tests` **7/7**、`AutoLabel.Core.Tests` **30/30**、`AutoLabel.Rendering.Tests` **19/19** 全通过。
- 证据：[exec-2026-12-11-t2-4-rc1.md](../testing/executions/exec-2026-12-11-t2-4-rc1.md)。`TC-UI-10` 及 `TC-UI-01`/`07`/`08` 真实交互桌面实窗验收、整体端到端与实机测试尚未执行，故不标为已完成。

## 2026-12-11 — T2.4-RC1 独立复核：待修复

- T2.4 未完成：画布为静态图片，不支持直接选择、拖动；缩放、标尺和吸附等亦未实现。此前“按需增强”表述不符合已确认的 REQ-DES-03 / T2.4。T2.6 字段规则 UI 亦待补齐。
- 本轮构建 `dotnet build AutoLabel.sln -c Debug --no-restore` 退出 1：运行中 AutoLabel.Desktop 进程占用输出 DLL；未关闭进程。TC-UI-07、TC-UI-10、整体与实机测试均未执行。
- 证据：[执行记录](../testing/executions/exec-2026-12-11-t2-4-rc1.md)；后续按 T2.4-RC1 任务实施。

### 2026-12-11 — T2.4-RC1 修复进行中

- 占用输出的原进程已退出；再次构建全方案退出 0、0 警告、0 错误。窗口工具再次启动程序仍返回 ShellExecuteW 5；交互和整体测试未执行。详见同一执行记录。

## 任务状态总表

| 任务 ID | 阶段 | 任务名称 | 状态 | 最近更新 | 测试与证据 | 阻塞 / 遗留 |
| --- | --- | --- | --- | --- | --- | --- |
| T1.1 | M1 | 搭建多目标解决方案骨架 | 待复核 | 2026-12-10 | 见 [exec-2026-12-10-T1.1.md](../testing/executions/exec-2026-12-10-T1.1.md)：restore/build（含 net472 x86/x64 与 net10.0）、net472 x86/x64/AnyCPU SkiaSharp 探针、Core/Rendering 冒烟测试（经 `dotnet run`）均 0 错误通过 | 受限沙箱终端阻止跨进程句柄与命名管道，致 `dotnet test AutoLabel.sln` 外壳 IPC 报 Access Denied；待非受限终端复核 |
| T1.2 | M1 | 领域模型与 `.albl` 容器仓储 | 待复核 | 2026-12-10 | 已修复 `TC-FILE-10`~`12` 边界缺陷；全方案 0 警告 0 错误，`AutoLabel.Core.Tests` 21/21 通过。证据：[exec-2026-12-10-T1.2.md](../testing/executions/exec-2026-12-10-T1.2.md) | `TC-FILE-08` 跨进程锁归属 T1.3；待 Codex 二次复核 |
| T1.3 | M1 | 流水号原子写入、跨进程锁与规则变更检测 | 待复核 | 2026-12-10 | `Core.Tests` 27/27 通过（`TC-FILE-04`, `05`, `08` 分层锁, `09` 外部覆盖）。证据：[exec-2026-12-10-T1.3-T1.7-T1.8.md](../testing/executions/exec-2026-12-10-T1.3-T1.7-T1.8.md) | 跨会话独立多进程/共享目录两机测试未执行；待 Codex 复核 |
| T1.4 | M1 | 批次展开、跨午夜时钟与多列排布 | 待复核 | 2026-12-10 | 已修复固定内容模式规则变更检测；`Core.Tests` 27/27 通过。证据：[exec-2026-12-10-T1.3-T1.7-T1.8.md](../testing/executions/exec-2026-12-10-T1.3-T1.7-T1.8.md) | 待 Codex 复核 |
| T1.5 | M1 | SkiaSharp 1bpp 保真渲染与溢出测量 | 已完成（单测范围） | 2026-12-10 | 经 Codex 独立复核通过；`Rendering.Tests` 19/19 通过 | 实机打印保真留待 M4 |
| T1.6 | M1 | 12 种条码编码、GS1 封装与清晰度校验 | 待复核 | 2026-12-10 | 已修复静区与 GS1 变长 AI 分隔，补齐实际渲染位图回读；`Rendering.Tests` 19/19 通过 | 清晰度阈值待 M4 实机定标；待 Codex 复核 |
| T1.7 | M1 | 统一前置校验引擎与稳定错误码 | 待复核 | 2026-12-10 | `LabelValidator` + `FileDiagnosticLogger` 实现，`Core.Tests` 27/27 通过（`TC-VAL-02`~`04`, `15`） | 待 Codex 复核 |
| T1.8 | M1 | Windows 驱动打印后端与流水线 | 待复核 | 2026-12-10 | `WindowsDriverPrintBackend` + `PrintPipeline` 双目标编译 0 警告 0 错误 | 本机无实体热敏驱动；流水线集成测试随 M3 补齐；待 Codex 复核 |
| T2.1 | M2 | 双模式主框架、密码安全与本地配置 | 待复核 | 2026-12-10 | `LocalAppConfigService`（PBKDF2-HMAC-SHA256 + `--reset-design-password` + 本机打印机记忆）；`Core.Tests` 29/29 通过（`TC-FILE-07`, `TC-UI-09`）。证据：[exec-2026-12-10-M2-Desktop.md](../testing/executions/exec-2026-12-10-M2-Desktop.md) | 交互桌面实窗点击未执行；待 Codex 复核 |
| T2.2 | M2 | 日常打印快捷工作台（`UI-01`） | 待复核 | 2026-12-10 | `MainWindow` 日常打印模式（免登录、扫码枪回车跳框、`F5`/`F9`、实时预览）0 警告编译通过 | 交互桌面实窗验收未执行；待 Codex 复核 |
| T2.3 | M2 | 独立逐号预览与校验拦截引导（`UI-05`/`UI-06`） | 待复核 | 2026-12-10 | `SerialPreviewWindow` + `ValidationAlertWindow` 实现并编译通过 | 交互桌面实窗验收未执行；待 Codex 复核 |
| T2.4 | M2 | BarTender 风格模板设计器（`UI-02`） | 待复核 | 2026-12-10 | `MainWindow` 设计模式（对象树、增删、mm 属性、旋转、`UndoRedoManager`）编译通过 | 鼠标画布直拖手柄与对齐分布可按需增强；交互实窗未执行 |
| T2.5 | M2 | 页面设置与打印偏移校准（`UI-03`） | 待复核 | 2026-12-10 | `PageSetupDialog`（预设、多列核算、X/Y 偏移不改元素坐标）实现并编译通过 | 交互桌面实窗验收未执行；待 Codex 复核 |
| T2.6 | M2 | 字段与流水号规则管理（`UI-04`） | 待复核 | 2026-12-10 | 模板字段与流水号核心规则已与 `Core` 打通并随 `MainWindow` 编译通过 | 独立 `UI-04` 规则弹窗待后续迭代补齐；待 Codex 复核 |
| T3.1 | M3 | SDK 公开契约与字段查询 | 待复核 | 2026-12-10 | `net472` x86/x64 10/10 全通过（`TC-SDK-01`, `02`）。证据：[exec-2026-12-10-M3-SDK.md](../testing/executions/exec-2026-12-10-M3-SDK.md) | 待 Codex 复核 |
| T3.2 | M3 | SDK 传值匹配、校验与只读防污染 | 待复核 | 2026-12-10 | `net472` x86/x64 10/10 全通过（`TC-SDK-03`~`09`）。证据：[exec-2026-12-10-M3-SDK.md](../testing/executions/exec-2026-12-10-M3-SDK.md) | 待 Codex 复核 |
| T3.3 | M3 | 同模板并发排队与 10 万张分批回调 | 待复核 | 2026-12-10 | `net472` x86/x64 10/10 全通过（`TC-SDK-10`, `11` 分批与跨午夜） | 10 万张极限压测留待性能复核；待 Codex 复核 |
| T3.4 | M3 | `net472`(x86/x64) & `net10.0` 打包实测 | 待复核 | 2026-12-10 | 真实 `net472` x86 (`IntPtr.Size=4`) 与 x64 (`IntPtr.Size=8`) 均 0 错误运行并验证 `libSkiaSharp.dll` 原生加载 | 待 Codex 复核与正式 NuGet 打包 |
| T4.1 | M4 | 多品牌实机保真验收与阈值标定 | 未开始 | 2026-12-10 | 待执行 `TC-HW-01`~`03` | 依赖实机打印机清单与现场设备 |
| T4.2 | M4 | 原生指令通道（按 T4.1 结果按需启用） | 待复核 | 2026-12-10 | 已实现 `ZplCommandGenerator`（`IPrinterCommandGenerator`）并随全方案 0 警告编译通过 | 实机 Zebra 下发验证（`TC-HW-04`）待现场设备 |
| T4.3 | M4 | BarTender 2016 辅助迁移工具（`UI-07`） | 待复核 | 2026-12-10 | 已实现 `BtwXmlMigrationAnalyzer`，`TC-HW-05` 实测只读解析 `Y00001_33`/`M00001_15` 样本且原文件 SHA-256 不变（`Core.Tests` 30/30 通过） | 实机新旧样张对标实打待 M4 现场设备 |

---

## 状态变更流水（按时间倒序追加）

### 2026-12-10 — M1~M3 复核缺陷全量修复 + M4（`T4.2` ZPL 生成器 & `T4.3` BTXML 只读迁移分析器）完成（待终审）
- 修复全部复核缺陷：`DedicatedMutexLease` 同线程 Mutex 归属、SDK 字段映射移入模板锁内、GS1 2/3/4 位固定 AI 分类、真 `Format1bppIndexed` 驱动位图与非等轴 DPI 拦截、`LocalAppConfigService` 损坏 fail-closed、设计器补齐图片/分隔线/多选对齐。
- 新增 `ZplCommandGenerator` 与 `BtwXmlMigrationAnalyzer`（实测 `TC-HW-05` 解析 `Y00001_33`/`M00001_15` 原文件无改动）。
- 新鲜重建全 8 工程及 `net472 x86`/`x64` 均 0 警告 0 错误；`Core.Tests` **30/30**、`Rendering.Tests` **19/19**、`net472 x86` **10/10**、`net472 x64` **10/10** 全通过。证据：[exec-2026-12-10-M1-M4-final-fix.md](../testing/executions/exec-2026-12-10-M1-M4-final-fix.md)。

### 2026-12-10 — `T1.2`/`T1.4` 复核缺陷修复完成 + `T1.5`/`T1.6` 渲染与 12 码制实现完成（均待复核）
- 修复 `T1.2`（读写扩展名白名单、重复 `schemaVersion` 拒绝、非法路径异常脱敏与取消测试）与 `T1.4`（`long.MaxValue` 溢出安全、固定/SDK 模式边界校验、`Expand` 自动规则变更检测、多流水号零输出测试），`Core.Tests` **22/22 通过**。
- 实现 `T1.5` 与 `T1.6`（`SkiaFontChecker`、`ZXingBarcodeEncoder`、`TextLayoutEngine`、`SkiaLabelRenderer`），`Rendering.Tests` **18/18 通过**（12 码制编解码回读 100%、203/300 dpi 1bpp 纯黑白无灰阶、文字换行溢出、缺失字体与清晰度拦截）。证据：[exec-2026-12-10-T1.5-T1.6.md](../testing/executions/exec-2026-12-10-T1.5-T1.6.md)。待 Codex 独立复核。

### 2026-12-10 — `T1.2` 复核缺陷修复 & `T1.4` 批次展开与多列排布实现完成，转入待复核
- 修复 `T1.2` 复核提出的 `TC-FILE-10`（版本缺失/零/负/不一致 fail-closed）、`TC-FILE-11`（资产名安全与扩展名白名单）、`TC-FILE-12`（读写异常脱敏与取消响应）。
- 实现 `T1.4`（`IClock`、`BatchDataExpander`、`SerialRuleChangeEvaluator`），覆盖流水号递增/上限/手改、规则变更、跨午夜单张单次时钟、双列/三列排布与多段组合。
- `dotnet build AutoLabel.sln` 0 警告 0 错误；`AutoLabel.Core.Tests` **21/21 通过**，`AutoLabel.Rendering.Tests` **1/1 通过**。证据：[exec-2026-12-10-T1.2.md](../testing/executions/exec-2026-12-10-T1.2.md)、[exec-2026-12-10-T1.4.md](../testing/executions/exec-2026-12-10-T1.4.md)。待 Codex 独立复核。

### 2026-12-10 — T1.2 独立复核：待修复
- 独立构建 0 警告 0 错误，Core 测试 7/7 通过；静态复核发现版本、资产名、对外错误边界缺陷，新增 TC-FILE-10~12 尚未执行，故不标完成。证据：[执行记录](../testing/executions/exec-2026-12-10-T1.2.md)。
- T1.3 本机锁、路径别名及排序基线已记入架构 §2.2，TC-FILE-13~14 待实现与验证；共享目录、跨机协调与两机断网方案仍是门禁，T1.3 未开始。

### 2026-12-10 — `T1.2` 领域模型与 `.albl` 容器仓储实现与单元测试通过，转入待复核
- 在 `AutoLabel.Core` 完成错误码、领域模型、SHA-256 图片去重内嵌与 `AlblTemplateRepository`（ZIP 容器读写、临时文件原子替换、损坏/高版本 fail-closed）。
- `dotnet build AutoLabel.sln` 0 警告 0 错误；`AutoLabel.Core.Tests` 7/7 通过，`AutoLabel.Rendering.Tests` 1/1 通过；证据落盘 [exec-2026-12-10-T1.2.md](../testing/executions/exec-2026-12-10-T1.2.md)。待 Codex 独立复核。

### 2026-12-10 — `T1.1` 多目标解决方案骨架搭建完成，转入待复核
- 创建 `AutoLabel.sln`（含 `Core`/`Rendering`/`Printing`/`Sdk`/`Desktop` 及 3 个测试工程），补齐 `AutoLabel.Desktop` 占位窗体与 `Core.Tests`/`Rendering.Tests`/`Sdk.Net472Tests` 冒烟与探针代码。
- 验证通过：`dotnet restore AutoLabel.sln`、`dotnet build AutoLabel.sln -c Debug --no-restore`、`AutoLabel.Sdk.Net472Tests` `x86`/`x64` 编译（0 警告 0 错误）；`net472` x86（`IntPtr.Size=4`）、x64（`IntPtr.Size=8`）、AnyCPU SkiaSharp 原生探针均返回 `VerifyNativeRuntime=True`；`AutoLabel.Core.Tests` 与 `AutoLabel.Rendering.Tests`（`xunit.v3` MTP）经 `dotnet run --no-build` 各自 1/1 通过；核验 `libSkiaSharp.dll`（x86/x64/arm64）随 `net472` 与 `net10.0` 产物输出。
- 未通过/受限项：受限沙箱终端下 `dotnet test AutoLabel.sln` 外壳命令因跨进程 `OpenProcess` / 命名管道 `Access Denied` 受阻，按红线不标为「已完成」，置为「待复核」待非受限终端确认。
- 证据：[exec-2026-12-10-T1.1.md](../testing/executions/exec-2026-12-10-T1.1.md)。

### 2026-12-10 — 5 项业务待定决策拍板入基线（案例 60 → 61）
- 确认并回写 `prd.md`、`test-cases.md`、`traceability.md`：外部覆盖 `.albl` 直接沿用新文件进度且不人工复核（新增 `TC-FILE-09`）；改后缀同改前缀须人工核实起始号、改初始起始号不影响已有进度（扩展 `TC-BATCH-04`）；首期仅软件内展示缩略图；WPF 自包含发布；首期锁定 12 种常用码制基线。
- 解除 `T1.3` 原「待定-01 外部覆盖策略待确认」阻塞；余 3 项现场/实机待定项不阻塞 M1~M3。

### 2026-12-10 — 补齐 3 条技术红线测试案例（57 → 60）与本机编译环境核验
- 新增 `TC-VAL-14`（1bpp/1:1 DPI 保真）、`TC-VAL-15`（稳定错误码/异常脱敏/滚动日志）、`TC-UI-09`（PBKDF2 密码哈希与重置），同步映射到 `T1.5`、`T1.7`、`T2.1` 及 `traceability.md`。
- 实测本机环境：`.NET SDK 10.0.101` 与 `.NET Framework 4.7.2` Targeting Pack 均已安装；工作区尚未建 `.git` 与 `.gitignore`。

### 2026-12-10 — 标准化文档目录重构与开发基线建档（仅文档与设计）
- 按「需求 → 架构 → UI → 治理 → 测试 → 归档」四目录结构完成重构；补齐 `REQ-*` 编号、[traceability.md](../testing/traceability.md)、跨进程锁/1bpp 保真/x86-x64 原生依赖/稳定错误码规范及 `TC-FILE-08`。
- 登记 M1~M4 共 21 项研发任务（全部初始「未开始」）与 57 条测试案例；尚未编写业务代码或执行产品测试。

### 2026-12-10 — 文档交叉复核
- 保持各研发任务原状态；识别 T1.3 跨会话/别名锁与排序、T3.1/T3.3 逐张结果语义、T4.3 迁移和双 Windows 环境案例缺口，开发前须解决。
- 证据：本次文档变更及 [追溯矩阵](../testing/traceability.md) 的反向索引；产品测试、实机测试及整体测试均未执行。

### 2026-12-10 — `T1.1` 独立监督复核，维持待复核
- 独立构建 0 警告、0 错误；Core/Rendering 直接运行各 1/1 通过，net472 x86/x64 原生探针通过。
- `dotnet test AutoLabel.sln --no-build` 因 MTP 命名管道拒绝访问退出 1；普通终端复测未完成，不能标为已完成。`dotnet test` 不覆盖独立 net472 探针；最终 SDK 打包验证归 T3.4。
- 证据：[独立复核记录 §5](../testing/executions/exec-2026-12-10-T1.1.md)。

### 2026-12-10 独立监督复核：T1.2 / T1.4 待修复

- T1.2：待修复。TC-FILE-11 读写扩展名绕过；TC-FILE-12 非法路径异常与取消覆盖不足；TC-FILE-10 重复版本字段存在歧义。证据：[T1.2 二次复核](../testing/executions/exec-2026-12-10-T1.2.md)。
- T1.4：待修复。进度 long 极值异常泄漏，固定/SDK 模式绕过上限与确认，规则检测集成及状态落盘案例不足。证据：[T1.4 独立复核](../testing/executions/exec-2026-12-10-T1.4.md)。
- 独立构建退出 0（0 警告、0 错误）；核心测试 21/21、0 跳过。未执行实机和整体端到端。

## 2026-12-10 独立监督复核：T1.2 / T1.4 / T1.5 / T1.6

- T1.2：本轮修复单元测试范围完成；跨进程锁、运行中取消完整覆盖及整体验证仍待后续。
- T1.4：待修复。固定内容模式仅检查已有确认标记，未对照规则快照自动检测前后缀或缩位变化。流水号递增模式极值、多字段预检及 SDK 固定号现有单测通过；进度持久化及队列集成待验证。
- T1.5：TC-VAL-14 已执行的尺寸与黑白像素单元测试范围完成；实际位图为 BGRA8888 二值像素，并非打包的 1 位格式；四方向、HRI 等完整断言和端到端打印未完成。
- T1.6：待修复。编码器无静区且渲染不保证静区；GS1 括号输入仅删除括号，变长 AI 后未自动插入分隔符。现有回读对编码矩阵人为添加静区，不能证明实际渲染可扫或 GS1 FNC1 正确。
- 独立执行：Windows x64、.NET 10.0.1；Debug 构建 0 警告 0 错误；Core 22/22、Rendering 18/18，均无跳过。证据见三个对应执行记录；未执行真实设备、跨进程锁及整体端到端。


## 2026-12-10 — M1/M2/M3 独立综合复核

状态：待修复，不能整体完成。M1：跨线程 Mutex、GS1 AI 分类、驱动 1bpp/非等轴 DPI 待修复；M2：已确认设计器功能缺口与配置读取异常降级风险待修复；M3：锁外字段映射竞争及共享锁问题待修复。独立构建 0 警告/错误；Core 29/29、Rendering 19/19；现有 net472 x86/x64 探针各 10/10（本轮未重建平台产物）。证据见 [M1](../testing/executions/exec-2026-12-10-T1.3-T1.7-T1.8.md)、[M2](../testing/executions/exec-2026-12-10-M2-Desktop.md)、[M3](../testing/executions/exec-2026-12-10-M3-SDK.md)。实机、交互桌面、跨进程/两机及整体端到端未执行；修复、补案例及复测后再评定。

## 2026-12-11 — 七页差距任务与测试设计

- 本轮规划完成，新增任务待实施；RC1/RC2 维持待实窗复核，RC3 收到停止请求但终态未确认。全仓未跟踪，无法归属或排除遗留改动；未清理。
- 文档证据：[任务计划](task-plan.md)、[案例](../testing/test-cases.md)、[追溯](../testing/traceability.md)、[静态对照](../testing/executions/exec-2026-12-11-stitch-ui-comparison.md)。本轮未执行产品、实窗、整体或实机测试。下一项 T2.3-RC1，见现状启动包。

- 文档复核：UI-01~07 均在计划列出，TC-UI-13~22、TC-E2E-01/02 均在计划、案例集与追溯中出现；这是引用检查，非产品测试。

## 2026-12-14 T2.7-RC1 启动

按用户确认的同步方案核查在维护的项目文档，重点对照 T2.7 后六项产品变更。初查 PRD 与手册仍列两个日期入口。尚无本轮验证结果。

## 2026-12-14 T2.7-RC1 文档核查交接（未结项）

- 范围：T2.7 后六项，REQ-DES-02/03/04/06~09、REQ-SDK-02/03，UI-02/04/08。TC-DS-01~08、TC-UI-17/19/20、TC-FILE-10 等见[双向索引](../testing/traceability.md)。
- 已同步：AGENTS.md、workflow.md、task-plan.md、CONTEXT.md、PRD、架构、ADR-0003 兼容说明、页面覆盖清单、案例与追溯、用户及 SDK 手册、执行记录、现状及治理流水。
- 无影响：六项未引入安装、升级或迁移步骤变化，部署迁移手册无需变更。只读归档与历史证据保留。
- 待补充：当前无 Stitch 工具，恢复原项目后先更新 UI-02/04/08 原图。独立设计初值是否需要持久化待确认，未改变磁盘优先规则。
- 验证：Windows 本机静态文档检查见[执行记录](../testing/executions/exec-2026-12-14-t2-7-rc1-doc-sync.md)。没有运行产品、实窗、实机或整体测试，产品独立复核仍待执行。

## 2026-12-14 T2.7-RC1 独立文档复核意见处理（未结项）

已同步制度矩阵与六项门禁、任务计划、案例集及追溯主表和索引。8 个补充步骤可独立记录结果，旧入口步骤原位标记废弃。执行记录 exec-2026-12-14-t2-7-rc1-doc-sync.md 末节更正主案例为 89 个。仅文档核验，产品代码、已有架构决策与部署无变化。三页 Stitch 和产品验证仍待补充。

## 2026-12-14 T2.7-RC1-g 进行中

按用户确认范围同步 AGENTS、工作流、计划、手册草稿标识、测试与追溯、治理流水及文档检查脚本。无产品需求、术语、架构、界面或归档变化。Git 无 HEAD，原工作区均未跟踪；AGENTS 与 workflow 初始 SHA-256 前缀分别为 F935DF981FDE、675BBD75C11B。原脚本目录无文档检查工具，TC-DOC-01~04 尚未运行。

## 2026-12-14 T2.7-RC1-g 模型分工更新（进行中）

按用户确认，仅替换拆解及监督模型为 Codex 6.1 Terra（Medium），开发仍由 Gemini 4 Neon（Medium）负责。本项最初拆解已由 DeepSeek-V4.1-Flash（High）完成，后续独立复核按新分工。已核对可用标识与档位。旧记录保留。

## 2026-12-14 T2.7-RC1-g 补充额度不足时的授权（进行中）

仅当 Terra 明确额度不足时允许 Carbon 替代拆解或监督。已核对 gemini-4-carbon 可选 medium，默认 high，委派须显式指定。未触发额度切换，未实际运行 Carbon。

## 2026-12-14 T2.7-RC1-g 进行中 → 需整改 → 待复核

首次独立复核指出用例覆盖不足及子任务检查边界不明确。补充两项负例和区间正例，工作流写明主任务范围。真实仓库、临时目录和 13 个副本场景复验通过。详见[验证记录](../testing/executions/exec-2026-12-14-t2-7-rc1-governance.md)，待整改复核结论。

## 2026-12-14 T2.7-RC1-g 待复核 → 已完成

Terra（Medium）确认三项整改通过。已同步制度、计划、现状、任务流水、变更、草稿标识、案例与 RTM。[TC-DOC-01~04 及工具整体验证](../testing/executions/exec-2026-12-14-t2-7-rc1-governance.md)通过。无影响：产品行为、术语、架构、页面、部署步骤和归档未改动。未触发 Carbon 额度回退，未跑产品测试。子项编号人工核对；父任务三页 Stitch 待补。


## 2026-12-14：T2.7-RC2 数据源分类调整

待开始 → 已阻塞：已确认一般数据、变量、引用对象三类及日期/时间、流水号归入数据类型；变量缺省与自动生成组合规则待用户确认。UI-08 设计须使用 Stitch，当前会话无可用 Stitch 工具。无提交，工作区文件均未跟踪，未执行产品测试；文档结构基线通过，见 [执行记录](../testing/executions/exec-2026-12-14-t2-7-rc2-intake.md)。未修改产品实现，验收未通过。恢复条件：用户明确待定规则、恢复 Stitch；再完成需求、兼容方案、测试与指定模型开发及独立复核。

文档矩阵：CONTEXT、PRD、架构、UI 覆盖、计划、测试和追溯、手册均待补充，依赖规则和设计定稿；执行记录及状态已登记；reference 无影响（不修改原始资料），AGENTS/workflow 无影响（不改制度），部署迁移待兼容方案评估。


2026-12-14，T2.7-RC2：已阻塞 → 已阻塞。用户确认变量未传值时使用配置默认值；当前时间与流水号仅搭配一般数据，并隐藏固定值输入。需求及候选验收已登记；Stitch 仍不可用，未实施或执行产品测试。下一步恢复 Stitch，完成设计、旧模板与 SDK 兼容方案及正式案例映射。


2026-12-14，T2.7-RC2：已阻塞 → 已阻塞。补充待实施术语、兼容性影响、候选测试步骤与需求追溯，均未执行；无产品代码变动。Stitch 不可用，设计及实现仍受阻；变量默认值与上次输入值的存储及优先级待明确。证据见 [执行记录](../testing/executions/exec-2026-12-14-t2-7-rc2-intake.md)。文档矩阵：CONTEXT、PRD、架构、UI、计划、测试和追溯已登记待实施内容，定稿仍待设计；手册待实现验证；reference、治理制度无影响；SDK 与部署手册待兼容方案确定。


2026-12-14，T2.7-RC2：已阻塞 → 已阻塞。用户确认变量未收到接口传值时，即使有上次手工输入值也使用配置默认值。需求及测试预期已更新；存储兼容设计、Stitch、实现和测试仍待完成。


2026-12-14，T2.7-RC2：已阻塞 → 进行中。用户明确授权本次暂时跳过 Stitch；UI-08 原图仍缺失，不作为已完成设计。继续准备兼容方案并委派 Gemini 4 Neon Medium 实施，验证及独立复核待执行。


## 2026-12-14：T2.7-RC2 数据源分类调整 — 进行中 → 待复核

- 变化原因：完成兼容方案定稿、核心/打印/SDK/桌面端实现、需求与手册同步及四套自动化回归验证。
- 版本与指纹：无 git 提交；关键文件 SHA-256 前 12 位见 [执行记录](../testing/executions/exec-2026-12-14-t2-7-rc2.md)。
- 影响范围：`T2.7-RC2`，`REQ-DES-04/05/06/07/08/09`、`REQ-SDK-03`，`UI-08`、`UI-04`；案例 `TC-DS-07c`/`07d`/`08b`/`01a` 及全量回归。
- 案例与结果：`Release` 构建 0 警告 0 错误；`Core.Tests` 42/42、`Rendering.Tests` 19/19、`Desktop.Tests` 140/140、`Sdk.Net472Tests` x64 14/14 & x86 14/14 全部通过。证据：[exec-2026-12-14-t2-7-rc2.md](../testing/executions/exec-2026-12-14-t2-7-rc2.md)。
- 文档矩阵：CONTEXT、PRD、ADR-0003、task-plan、test-cases、user-manual（草稿）、sdk-guide（草稿）、executions、status-now/task-status/changelog **已同步**；ui-coverage **待补充**（按用户 2026-12-14 授权暂跳过 Stitch，UI-08 原图仍缺失）；traceability **已同步**（既有 T2.7-RC2 双向索引与本次案例一致）；AGENTS/workflow、reference、deployment-and-migration **无影响**（未改制度、归档及部署迁移步骤）。
- 复核结论与处置：尚未发起独立复核。未执行项：Stitch 回补（UI-08）、Codex 6.1 Terra（Medium）独立复核、Windows 10/11 实窗、真实打印/扫码、两机断网、TC-E2E-01/02、日期指定值解析（待需求确认）。下一步：转交 Codex 6.1 Terra（Medium）独立复核。


2026-12-14，T2.7-RC2：待复核 → 待复核。已委派 Codex 6.1 Terra（Medium）独立审查当前未提交工作区代码、兼容、文档与测试证据；`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A2efa1e68-a145-43e3-a404-b167f5761e91%3Adelegate-task%3A90fc894c-0cca-4917-bf06-6be0ca0c7acd`。结论未返回，不得视为通过；实窗、整体及实机遗留见现状。


2026-12-14，T2.7-RC2：待复核 → 需整改。Codex 6.1 Terra Medium 独立复核未通过：历史模板显示名与 SDK 字段名不同时，提交变量其他属性可能覆盖 SDK 字段名；仅代码路径分析，待复现、修复及复测。现有 v1/v2 兼容测试使用当前程序生成样本，不能证明真实旧版文件兼容；须取得旧版生成样本验证或保留未验证。复核未复跑测试，实窗及整体测试仍未执行。下一步指定开发模型复现整改并更新证据，再独立复核。


## 2026-12-14：T2.7-RC2 独立复核整改 — 需整改 → 待复核

- 变化原因：响应 Codex 6.1 Terra（Medium）首轮独立复核两项意见，复现并最小修复 `ElementPropertiesDialog.CommitFieldProperties` 覆盖历史独立 `SdkFieldName` 缺陷，核查并实测真实旧版 v1 `.albl` 样本，修正过度宣称的旧版 v2 兼容结论。
- 版本与指纹：无 git 提交；`ElementPropertiesDialog.xaml.cs`（`E10C670FB4BA`）、`DataSourceSubstringUiAndPipelineTests.cs`（`A36A12BCBDD3`）；完整证据见 [exec-2026-12-14-t2-7-rc2.md](../testing/executions/exec-2026-12-14-t2-7-rc2.md) 第 5 节。
- 复现与修复：新增 `TC_DS_07_LegacyDistinctSdkFieldName_PreservedWhenEditingRequiredOrFixedLength_SyncedOnRename` 先在修复前复现失败（仅取消勾选必填后 `SdkFieldName` 由 `"PN"` 被覆盖为 `"产品编号 (PN)"`，退出码 1）；修复为仅在显示名实际变更时同步 `SdkFieldName`，保留历史独立 `SdkFieldName` 且正常改名仍同步（`REQ-DES-04`/`REQ-SDK-03`）。
- 案例与结果：`Release` 构建 0 警告 0 错误（未关闭用户 Debug 进程）；`Core.Tests` 42/42、`Rendering.Tests` 19/19、`Desktop.Tests` 141/141、`Sdk.Net472Tests` x64 14/14 & x86 14/14 全通过；3 份 2026-12-12 真实旧版 v1 `.albl`（`110.albl`、`新建模板.albl`、`Y00486_61.albl`）隔离副本读写重开、SDK 默认回退与流水号进度实测通过（原件 SHA-256 均未变）；**工作区无真实旧版 v2 `.albl` 样本，真实旧版 v2 兼容明确保留未验证**。
- 文档矩阵：executions、status-now、task-status、changelog **已同步**；CONTEXT、PRD、ADR-0003、task-plan、test-cases、traceability、user-manual、sdk-guide、deployment-and-migration、AGENTS/workflow、reference **无影响**（本次为缺陷最小修复与执行证据/兼容口径修正，未改需求、架构契约与手册操作）；ui-coverage **待补充**（UI-08 Stitch 原图仍缺失）。
- 未完成与下一步：待 Codex 6.1 Terra（Medium）二次独立复核；真实旧版 v2 `.albl` 兼容、UI-08 Stitch 回补、Windows 10/11 实窗、实机打印/扫码、两机断网与 `TC-E2E-01/02` 均仍为未验证/遗留项。


2026-12-14，T2.7-RC2：待复核 → 待复核。已委派 Codex 6.1 Terra Medium 二次独立复核 SDK 字段名整改及旧模板证据，追踪 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Af9cc94f8-edb6-46de-bdf2-5a37e5ef8a9e%3Adelegate-task%3A078371c9-bd2b-429d-98fb-7c51c0e21356`；结论未返回。真实旧版 v2、实窗及整体测试仍未验证。


2026-12-14，T2.7-RC2：待复核 → 待验证。Codex 6.1 Terra Medium 二次独立复核：字段名覆盖整改未发现新的阻断代码缺陷，基于既有 Release 产物定向测试 1/1 通过；字段管理入口仅代码核查，未做交互测试。旧版 v1 样本哈希与记录一致，但未找到独立运行脚本或原始日志，运行结果未独立复验；真实旧版 v2、实窗、真实设备和整体 E2E 未验证。意见处置：字段名缺陷已修复并定向复测；旧文件证据缺口保留待验证。完整证据见 [执行记录](../testing/executions/exec-2026-12-14-t2-7-rc2.md)。


## 2026-12-14：T2.7-RC3 开发前拆解 — 待开始

- 范围：REQ-DES-04~09、REQ-VAL-02、REQ-FILE-01/04、REQ-PRT-02/03、REQ-SDK-03；UI-08、受影响 UI-04；TC-DS-09~16，回归及整体测试见任务计划。无 HEAD，原文件均未跟踪，修改前 SHA-256 与基线检查见 [执行记录](../testing/executions/exec-2026-12-14-t2-7-rc3-doc-sync.md)。
- 文档矩阵：CONTEXT、PRD、architecture/ADR、task-plan、test-cases/traceability、status/task-status/changelog **已同步开发前目标**；ui-coverage **待补充**（用户本次授权跳过 Stitch，UI-08 原图缺失，UI-02/04 旧稿仍待回补）；executions **已同步**本轮文档检查记录，产品及整体执行记录**待补充**（开发和实际验证后）；user-manual、sdk-guide、deployment-and-migration **待补充**（实现、契约与验证后按交付门禁同步，现阶段不得写成已实现）；AGENTS/workflow **无影响**（协作制度未变）；reference **无影响**（原始资料只读，引用用户提供的本机结论，未修改样本）。
- 现状与证据：本轮不改产品实现；产品案例、真实旧 v2、实窗、整体及独立复核未执行；基线检查通过，最终检查见执行记录。旧 v1 运行证据未独立复验。
- 阻塞与下一步：确认 PRD 中解析、顺序、序列化重置等待定项及格式版本，再完善预期，委派 Gemini 4 Neon Medium 开发，完成后交 Codex 6.1 Terra Medium 独立复核。


2026-12-14，T2.7-RC3：待开始 → 待复核。Gemini 4 Neon（Medium）完成 P1 实现：Core 数据模型与 Schema v3 按需升版（v1/v2 保持、v3 保护 RC3 特性、v4+ fail-closed）、三阶段求值流水线（日期/时间解析与偏移、数字前导零与负数格式、字符筛选/替换含仅首次/大小写/截短含去空格与丢弃/字符数与左右补齐/前后缀与自身及相邻抑制）、序列化步长/保位宽/按日按月重置及 `LastUsedDateLocal` 原子落盘（队列失败不回退），以及 Desktop 属性窗 BT 风格三页签重构。隔离 Release 全量构建 0 警告 0 错误（未关闭用户运行中的 `AutoLabel.Desktop.exe`）；自动化回归 Core 49/49、Rendering 19/19、Desktop 141/141、SDK net472 x64 14/14 & x86 14/14 全通过。完整证据见 [执行记录](../testing/executions/exec-2026-12-14-t2-7-rc3.md)。尚未完成 Codex 6.1 Terra（Medium）独立复核、Windows 10/11 实窗、真实旧版 v1/v2 样本复验、实机及整体 `TC-E2E-01/02`、交付手册同步，任务未结项。


2026-12-14，T2.7-RC3：待复核 → 需整改 → 待复核（二次）。首轮独立复核（Gemini 4 Carbon Medium，因 Terra 额度不足至 18:21 按 AGENTS.md 预授权替代）检出 5 项阻断（B1~B5）与 3 项非阻断（NB1~NB3）。Gemini 4 Neon Medium 已逐项修复：B1 补齐保存/工作台/多列预览步长与日历重置；B2 共享变量 `FixedLength` 改为只读兼容提示不静默升版 v3；B3 `SerialRule.Step` 改 `int?` 默认不落盘且显式 `<=0` fail-closed；B4 对齐执行顺序、新增「立即重置进度」并同步 `prd.md`/`architecture.md`/`ADR-0003`/`test-cases.md`；B5 拦截序列化+系统时钟叠加并回滚失败字段变更。文档同步核对：术语（无新增变化）、需求/架构/ADR/测试案例/现状/任务状态/变更日志/执行记录（已同步）、UI-08 Stitch（本次授权跳过，缺图保留）、交付手册（待验收前同步）。整改后全量回归 Core 50/50、Rendering 19/19、Desktop 142/142、SDK net472 x64/x86 各 14/14 全通过，详见 [执行记录](../testing/executions/exec-2026-12-14-t2-7-rc3.md)。待二次独立复核及实窗/实机/整体测试，未结项。


2026-12-14，T2.7-RC3：待复核（二次）→ 需整改 → 待复核（终轮）。二次独立复核（Gemini 4 Carbon Medium）核验 B1、B2、B3、B5 及 B4 顺序/文档全通过，检出 1 项阻断 `R2-B1`（「立即重置进度」仅清内存未落盘）。Gemini 4 Neon Medium 已完成锁内 `TemplateId` 校验与 `SaveRuntimeStateAtomicAsync` 原子落盘整改，并收口 `NB-R2-1~3`，补齐磁盘覆盖保存/另存为/重开回归测试。全量回归 Core 50/50、Rendering 19/19、Desktop 143/143、SDK net472 x64/x86 各 14/14 全通过，详见 [执行记录](../testing/executions/exec-2026-12-14-t2-7-rc3.md)。待终轮独立复核确认闭环，实窗/实机/整体测试未完成，未结项。


2026-12-14，T2.7-RC3：待复核（终轮）→ 待验证。终轮独立复核（Gemini 4 Carbon Medium，因 Terra 额度受限按预授权替代）通过，0 阻断：`R2-B1` 磁盘原子落盘重置闭环与 `NB-R2-1~3` 全部核验通过，SHA-256 指纹逐字一致，独立隔离复跑 `Desktop.Tests` 143/143 与 `check-docs.ps1` 0 issues。完整结论见 [执行记录](../testing/executions/exec-2026-12-14-t2-7-rc3.md)。Windows 10/11 实窗、真实旧版 v1/v2 样本、实机与整体 `TC-E2E-01/02`、交付手册同步及 UI-08 Stitch 原图（本次授权跳过）仍待验证，任务未结项。


## 2026-12-14：T2.8 条码与二维码 BarTender 2016 对齐 — 待开始 → 进行中（开发前文档同步与拆解完成）

- 版本与指纹：无 Git 提交；修改前基线指纹与本机 BarTender 2016 R3（`11.0.3.3094`）只读核查记录见 [执行记录](../testing/executions/exec-2026-12-14-t2-8-doc-sync.md)。
- 影响范围与模型记录：`REQ-DES-02/03/04`、`REQ-VAL-02/03`、`REQ-SDK-01`、`REQ-ACC-01`，页面 `UI-08`/`UI-02`，案例 `TC-BC-01`~`08`。16:59 优先委派 `Codex 6.1 Terra (Medium)` 执行拆解，服务明确返回额度受限（`You've hit your usage limit ... try again at 6:21 PM.`，追踪 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A6bff1992-7d4a-48c4-837a-e2a04c6b180d%3Adelegate-task%3At2-8-breakdown-terra-1`），按 [AGENTS.md](../../AGENTS.md#model-roles) 预授权由 `Gemini 4 Carbon (Medium)` 完成拆解。
- 文档矩阵：CONTEXT、PRD、architecture/ADR-0004、task-plan、test-cases/traceability、executions（开发前基线）、status-now/task-status/changelog **已同步**；ui-coverage **待补充**（按用户 2026-12-14 授权本次 `T2.8` 暂时跳过 Stitch，`UI-08` 原图保留待补）；user-manual **待补充**（随开发实现同步草稿）；AGENTS/workflow、reference、sdk-guide、deployment-and-migration **无影响**（未改制度、归档、公开 SDK 方法签名及离线部署步骤）。
- 未执行项与下一步：产品代码与 `TC-BC-01`~`08` 尚未执行；下一步委派 `Gemini 4 Neon (Medium)` 实施 `T2.8-a` 与 `T2.8-b`。


## 2026-12-14：T2.8 条码与二维码 BarTender 2016 对齐 — 进行中 → 待复核

- 版本与指纹：无 Git 提交；17 份源码/测试文件 SHA-256 指纹与主线程独立复跑日志见 [执行记录](../testing/executions/exec-2026-12-14-t2-8.md)（开发委派：`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A6bff1992-7d4a-48c4-837a-e2a04c6b180d%3Adelegate-task%3At2-8-impl-neon-1`）。
- 案例与结果：Release 全量构建 0 警告 0 错误；`Core.Tests` **66/66**、`Rendering.Tests` **26/26**、`Desktop.Tests` **145/145**、`Sdk.Net472Tests` **x64 16/16 & x86 16/16** 全通过（覆盖 `TC-BC-01`~`08` 及全仓既有回归）。
- 文档矩阵：CONTEXT、PRD、architecture/ADR-0004、task-plan、test-cases/traceability、user-manual（草稿，标注待实窗/实机验证）、executions、status-now/task-status/changelog **已同步**；ui-coverage **待补充**（用户授权本次跳过 Stitch，`UI-08` 原图仍缺失）；AGENTS/workflow、reference、sdk-guide、deployment-and-migration **无影响**。
- 未执行项与下一步：发起独立复核；Windows 10/11 实窗、实机打标与扫码（`TC-HW-01`~`04`）、两机断网、GPU 及独立整体 `TC-E2E-01/02` 保留未执行。


2026-12-14，T2.8：待复核 → 需整改。优先委派 Codex 6.1 Terra Medium（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A99a3d6a4-078e-42f3-ab67-1d93a1062e92%3Adelegate-task%3At2-8-review-terra-r1`）返回额度受限至 18:21，按预授权委派独立 Gemini 4 Carbon Medium（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A99a3d6a4-078e-42f3-ab67-1d93a1062e92%3Adelegate-task%3At2-8-review-carbon-r1`）完成首轮独立复核：检出 4 项阻断（B1 Data Matrix 遗漏 `CHARACTER_SET` 提示导致中/日文编码失败；B2 固定尺寸 X 条码在 90°/270° 旋转下画布外框与手柄缩放轴向错位；B3 ITF-14 矩形保护框左边框负偏移被裁切；B4 属性窗位置页/主界面右侧快速栏外框失步与 QR 自动模式残留编码污染）及 NB1~NB4，详见 [执行记录](../testing/executions/exec-2026-12-14-t2-8.md) 第 6 节。下一步委派 Gemini 4 Neon Medium 先补复现测试并完成 B1~B4 与 NB1~NB3 整改，再重新提交二次独立复核。


## 2026-12-14：T2.8 首轮独立复核整改完成 — 需整改 → 待复核（二次）

- 版本与指纹：无 Git 提交；8 份源码与 3 份测试文件更新 SHA-256 指纹见 [执行记录](../testing/executions/exec-2026-12-14-t2-8.md) 第 7 节（整改委派：`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A62df8964-88ec-4c4a-8e5f-9f37dffe1d3e%3Adelegate-task%3At2-8-fix-neon-r1`）。
- 复现与修复：先新增 11 项回归断言确认修复前全部失败，再逐项修复 `B1`（Data Matrix `CHARACTER_SET` 传递）、`B2`（`90°/270°` 旋转外框与 8 手柄轴向/锚点/撤销）、`B3`（ITF-14 矩形保护框左竖框完整定位）、`B4`（位置页跨页同步、主界面右侧快速栏联动与 QR 自动模式 UTF-8 无污染）及 `NB1`~`NB3`（HRI CJK 字体回退、枚举 `Enum.IsDefined` 校验、默认值 JSON 省略）。
- 案例与结果：Release 构建 0 警告 0 错误；`Core.Tests` **71/71**、`Rendering.Tests` **29/29**、`Desktop.Tests` **147/147**、`Sdk.Net472Tests` **x64 16/16 & x86 16/16** 全通过。
- 文档矩阵：executions、status-now、task-status、changelog **已同步**；其余矩阵项与上一状态一致（`ui-coverage` 按授权暂跳过 Stitch 保留待补）。
- 未执行项与下一步：发起二次独立复核核验闭环；Windows 10/11 实窗、实机打标扫码（`TC-HW-01`~`04`）与整体 `TC-E2E-01/02` 保留未执行。


2026-12-14，T2.8：待复核（二次）→ 需整改。二次独立复核（独立 Gemini 4 Carbon Medium，追踪 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A1119d506-00b0-42a3-97a5-d1917c4b4374%3Adelegate-task%3At2-8-review-carbon-r2`，因 Terra 仍处 18:21 前额度受限按预授权替代）确认 `B1`、`B2`、`B3`、`NB1`~`NB3` 及 `B4` 跨页/主窗联动全部闭环通过；检出 1 项残余阻断 `R2-B1`（QR 从非二进制模式切回二进制模式时读取禁用态编码下拉展示值覆盖 `bc.TextEncoding`）与非阻断 `NB-R2-1`（`ZplCommandGenerator` 一维 90°/270° 旋转局部条高）。已同步更新 `user-manual.md` 旋转说明并委派 Gemini 4 Neon Medium 执行最小复现修复。


## 2026-12-14：T2.8 二次复核 `R2-B1` 与 `NB-R2-1` 整改完成 — 需整改 → 待复核（终轮）

- 版本与指纹：无 Git 提交；3 份更新文件 SHA-256 指纹见 [执行记录](../testing/executions/exec-2026-12-14-t2-8.md) 第 9 节（整改委派：`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A81b2be98-842d-441f-9d2b-aa784a54be76%3Adelegate-task%3At2-8-fix-neon-r2`）。
- 复现与修复：先新增 `R2-B1` 两条模式切换路径与 `NB-R2-1` ZPL 旋转条高断言运行确认失败，再最小修复 `ElementPropertiesDialog.CommitBarcodeDetailsLive` 与 `ZplCommandGenerator`；全量回归 Core 71/71、Rendering 29/29、Desktop 147/147、SDK net472 x64/x86 各 16/16 全通过。
- 下一步：发起终轮独立复核确认 0 阻断闭环。


## 2026-12-14：T2.8 终轮独立复核通过 — 待复核（终轮） → 待验证

- 版本与指纹：无 Git 提交；全部 17 份源码/测试文件及只读存量样本 SHA-256 指纹与三轮复核闭环证据见 [执行记录](../testing/executions/exec-2026-12-14-t2-8.md) 第 4、7、9、10 节。
- 复核结论与处置：终轮独立复核（独立 Gemini 4 Carbon Medium，追踪 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A1e41ed9a-3f29-4478-84df-2f99a7011476%3Adelegate-task%3At2-8-review-carbon-r3`，因 Terra 额度受限按预授权替代）**通过（0 阻断，0 新检出问题）**，确认首轮 `B1`~`B4`、`NB1`~`NB3` 及二次复核 `R2-B1`、`NB-R2-1` 全部核验闭环，独立复跑全套测试与 `scripts/check-docs.ps1` 全绿。
- 文档同步矩阵（workflow §6 终核）：
  - CONTEXT、PRD、architecture / ADR-0004、task-plan、test-cases / traceability、executions、user-manual（草稿，显式标注待实窗/实机范围）、status-now / task-status / changelog：**已同步**；
  - ui-coverage / Stitch：**待补充**（按用户 2026-12-14 明确授权本次 `T2.8` 跳过 Stitch，`UI-08` 原图仍缺失待补，已在 `ui-coverage.md` 如实登记）；
  - AGENTS.md / workflow、docs/reference/、sdk-guide、deployment-and-migration：**无影响**（未改协作制度、未改只读归档样本、未改 SDK 公开方法签名与错误码枚举、未改离线部署与迁移步骤）。
- 未执行项与下一步：Windows 10/11 人工交互桌面实窗核对、真实热敏打印机物理尺测与工业扫码枪实扫（`TC-HW-01`~`04`）、两机断网、GPU 及独立整体测试 `TC-E2E-01/02` 尚未执行，任务保持「待验证（未结项）」。


## 2026-12-14：T2.8 本机 BarTender 2016 R3 实图与实窗截图逐项比对整改 — 待验证 → 待复核

- 变化原因：执行本机 BarTender 2016 R3（`11.0.3.3094`）`Seagull.BarTender.Print.Engine` 300 DPI 只读副本导出、`BtChs.dll` 对话框解析与 AutoLabel 真实离屏截图逐像素比对，检出并由 Gemini 4 Neon Medium 复现修复 `BT-1`（消除纯 7-bit ASCII/ISO-8859-1 下多余 `ECI 000026` 注入，对齐 BT `32×32` `]d1` Data Matrix、`0xEC/0xED` Macro 码字与 `21×21` `]Q1` QR）、`BT-2`（修复 `+` 微调按钮 `Padding` 裁切）、`BT-3`（对齐 BT `尺寸`/`0.40`/`2`/2D 高度禁用留空与零滚动条窗高 `630`）、`BT-4`（对齐 GS1 圆括号默认勾选与关闭剥离）。
- 版本与指纹：无 Git 提交；6 份更新文件 SHA-256 指纹与实测对比证据见 [执行记录](../testing/executions/exec-2026-12-14-t2-8.md) 第 11 节（开发追踪：`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A45936f9a-5b0d-460f-b050-e5b5edc67a90%3Adelegate-task%3At2-8-bt-compare-fix-neon`）。
- 案例与结果：Release 构建 0 警告 0 错误；`Core.Tests` **71/71**、`Rendering.Tests` **31/31**、`Desktop.Tests` **148/148**、`Sdk.Net472Tests` **x64 16/16 & x86 16/16** 全通过；二次离屏截图核验通过。
- 文档矩阵：ADR-0004、executions、status-now、task-status、changelog **已同步**；其余矩阵项保持不变。
- 下一步：提交 Codex 6.1 Terra（Medium）独立复核确认 `BT-1`~`BT-4` 0 阻断闭环。


## 2026-12-14：T2.8 本机 BT 比对修复（BT-1~BT-4）独立复核通过 — 待复核 → 待验证

- 复核结论与证据：**Codex 6.1 Terra（Medium）** 独立复核（追踪 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A93db8461-36ee-4aba-927b-22e93b1e6580%3Adelegate-task%3At2-8-bt-compare-review-terra`）**通过（0 阻断）**；核对 6 份更新源码/测试文件及 `.btw` 样本 SHA-256 7/7 一致，独立复跑 `check-docs.ps1` 0 issues、`Core.Tests` 71/71、`Rendering.Tests` 31/31、`Desktop.Tests` 148/148、`Sdk.Net472Tests` x64/x86 各 16/16 全绿（详见 [执行记录](../testing/executions/exec-2026-12-14-t2-8.md) 第 12 节）。
- 非阻断与未验证项：如实保留 `BT-R1-NB1` 两项细化组合测试缺口不作过度宣称；`UI-08` Stitch 原图缺失（本次授权跳过）、交互式实窗人工体验、真实热敏打印机物理尺测与扫码枪实扫（`TC-HW-01`~`04`）、两机断网/GPU 及独立整体 `TC-E2E-01/02` 保留待验证，任务未结项。


## 2026-12-15：T2.7-RC4 数据源管理入口文案一致性启动、实现与二次独立复核通过 — 待开始 → 进行中 → 待复核 → 需整改 → 待复核（二次） → 待验证

- **变化原因与线程说明**：用户于既有主线程即时提供实窗截图指令，要求将主工具栏残留「字段管理」（及悬停提示「管理命名字段、日期时间与流水号规则」）统一改为「数据源管理」（按 `workflow.md` 第 1 节如实记录同线程承接该即时收口子项，不视作制度自动豁免）。由 **Codex 6.1 Terra（Medium）** 完成任务拆解（追踪 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A89d33530-b585-4598-b86e-d41f9091d41c%3Adelegate-task%3At2-7-rc4-plan-terra`），并在开发前完成 Stitch `UI-02` 设计同步（`screens/021a8ee552be464ba1386a5962243be9`）、案例与追溯补齐（[开发前基线](../testing/executions/exec-2026-12-15-t2-7-rc4-doc-sync.md)）。
- **版本与指纹**：AutoLabel `v1.0.0`（`.NET SDK 10.0.101`，Windows 11 `10.0.26100.0`，无 Git 提交）；6 项被测代码、测试、Stitch 原图与只读 `.btw` 样本前后 SHA-256 指纹见 [执行记录](../testing/executions/exec-2026-12-15-t2-7-rc4.md) 第 1 节。
- **影响范围、案例与结果**：需求 `REQ-DES-03`、`REQ-DES-04`、`REQ-DES-08`；页面 `UI-02`、`UI-08`（关联 `UI-04`）；案例 `TC-UI-19a`、`TC-DS-13`、`TC-UI-20`。由 **Gemini 4 Neon（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A89d33530-b585-4598-b86e-d41f9091d41c%3Adelegate-task%3At2-7-rc4-impl-neon` 与 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A206a5bf9-c51b-48f9-9075-8ace30567498%3Adelegate-task%3At2-7-rc4-fix-neon-r1`）先复现 3 项失败断言再修改 `MainWindow.xaml`、`ElementPropertiesDialog.xaml.cs` 并补齐 `FieldManagerBtn` 点击事件链路测试；全量 `AutoLabel.Desktop.Tests` **151/151 通过**，`Release` / `Debug` 构建均 **0 警告 0 错误**。
- **复核结论与处置**：
  - 首轮复核（`Codex 6.1 Terra Medium`，`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Afa444714-e0f4-4a00-aa7f-badece4aa90f%3Adelegate-task%3At2-7-rc4-review-terra-r1`）检出 `[B1]`（`user-manual.md` 第 21 行 `UI-02` Stitch 待补表述与 `ui-coverage.md` 已回补冲突）与 `[NB1]`（`TC_UI_19a` 未触发按钮点击事件链路）→ 两项全部采纳修复并复测通过；
  - 二次复核（`Codex 6.1 Terra Medium`，`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A206a5bf9-c51b-48f9-9075-8ace30567498%3Adelegate-task%3At2-7-rc4-review-terra-r2`）**通过（0 阻断，0 非阻断）**，独立核验 6/6 SHA-256 一致、`check-docs.ps1` 0 issues、`AutoLabel.Desktop.Tests` 151/151 全绿。
- **文档同步矩阵（workflow §6 终核）**：
  - `CONTEXT.md`、`docs/design/prd.md`、`docs/design/ui-coverage.md`（含 Stitch `UI-02` 同步稿；`UI-04` 变更稿与 `UI-08` 原图如实保留待补）、`docs/governance/task-plan.md`、`docs/testing/test-cases.md` / `traceability.md`、`docs/testing/executions/`、`docs/delivery/user-manual.md`（草稿，显式标注待实窗核对范围）、`status-now.md` / `task-status.md` / `changelog.md`：**已同步**；
  - `AGENTS.md` / `workflow.md`、`docs/reference/`、`architecture.md` / `ADR`、`sdk-guide.md`、`deployment-and-migration.md`：**无影响**（未改协作制度、只读归档样本、分层/存储/SDK 契约与部署迁移流程）。
- **未执行项与下一步**：Windows 10/11 真实交互桌面鼠标悬停、点击 `ShowDialog()` 实窗与 Stitch 窄视口折行对照尚未人工执行；独立整体 `TC-E2E-01/02` 未执行；硬件打印/扫码、两机断网与 GPU 对本次纯界面文案不适用（项目整体仍待硬件现场验证），任务保持「待验证（未结项）」。


## 2026-12-15：T2.1-RC2 启动默认进入模板设计模式及双模式免密切换（方案 B）开发前基线同步 — 待开始 → 进行中

- **变化原因与线程说明**：用户确认采用「方案 B」修订 `REQ-AUTH-01/02`（软件启动默认直接进入模板设计模式，取消设计模式密码，保留双模式免密一键切换，兼容历史 `config.json`）；按 `workflow.md` 第 1 节如实登记同线程承接该需求变更及前序 `T2.7-RC4`、`T2.8` 保持待验证状态（不视作制度自动豁免）。
- **拆解与基线指纹**：由 **Codex 6.1 Terra（Medium）** 完成任务拆解（追踪 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A2d8ac49e-ddc0-4599-a45b-bf449217fae0%3Adelegate-task%3At2-1-rc2-plan-terra`）；涉及 8 项源码与 Stitch 原图开发前基线 SHA-256 指纹已落盘于 [exec-2026-12-15-t2-1-rc2-doc-sync.md](../testing/executions/exec-2026-12-15-t2-1-rc2-doc-sync.md)。
- **文档同步矩阵（开发前）**：`prd.md`、`architecture.md`、`ui-coverage.md`（含 Stitch `UI-01` 无密码同步稿 `screens/4fb3a4f0af5b4cea9c28e9443f206f19`）、`task-plan.md`、`test-cases.md`（废弃 `TC-UI-01/02/09` 并新增 `TC-UI-01a/02a/09a`）、`traceability.md`、`user-manual.md`（草稿）、`deployment-and-migration.md`（草稿）**已同步**；`AGENTS.md`/`workflow.md`、`docs/reference/`、`CONTEXT.md`、`sdk-guide.md` **无影响**；`executions`（产品验证记录）与收口三件套 **待补充**。
- **下一步**：委派 **Gemini 4 Neon（Medium）** 完成代码实施、旧测试迁移与 `TC-UI-01a/02a/09a` 全套回归验证。


## 2026-12-15：T2.1-RC2 启动默认进入模板设计模式及双模式免密切换实施与二次独立复核通过 — 进行中 → 待复核 → 需整改 → 待复核（二次） → 待验证

- **版本与指纹**：AutoLabel `v1.0.0`（`.NET SDK 10.0.101`，Windows 11 `10.0.26100.0`，无 Git 提交）；删除 `PasswordDialog.xaml(.cs)` 2 份死文件，修改 4 份源码与 15 份测试文件，连同 Stitch 原图及只读 `.btw`/`.xml` 样本共 23 项 SHA-256 指纹见 [执行记录](../testing/executions/exec-2026-12-15-t2-1-rc2.md) 第 1 节。
- **影响范围、案例与结果**：需求 `REQ-AUTH-01`、`REQ-AUTH-02`、`REQ-FILE-03`；页面 `UI-01`、`UI-02`；案例 `TC-UI-01a`、`TC-UI-02a`、`TC-UI-09a` 及全仓回归。由 **Gemini 4 Neon（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A2d8ac49e-ddc0-4599-a45b-bf449217fae0%3Adelegate-task%3At2-1-rc2-impl-neon` 与 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Ac52f8a22-a830-4fbc-b406-df74c1723e90%3Adelegate-task%3At2-1-rc2-fix-neon-r1`）完成开发与测试加固：全解决方案 `Release` / `Debug` 构建 **0 警告 0 错误**；`Core.Tests` **71/71**、`Rendering.Tests` **31/31**、`Desktop.Tests` **151/151**、`Sdk.Net472Tests` **x64 16/16 & x86 16/16** 全部通过。
- **复核结论与处置**：
  - 首轮复核（`Codex 6.1 Terra Medium`，`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Ac52f8a22-a830-4fbc-b406-df74c1723e90%3Adelegate-task%3At2-1-rc2-review-terra-r1`）检出 `[B1]`（`BtwXmlMigrationAnalyzerTests` 在隔离输出目录下向上回溯 5 级定位仓库根失败）与 `[B2]`（`MultiColumnLayoutTests` 与 `ValidationAlertAndGuidanceTests` 构造窗口后未显式切入日常模式）→ 全部采纳修复并在隔离输出目录下复验全绿；
  - 二次复核（`Codex 6.1 Terra Medium`，`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A1c8b8d25-1d1c-48e8-b221-6f263bab253e%3Adelegate-task%3At2-1-rc2-review-terra-r2`）**通过（0 阻断，1 非阻断 `[NB-R2-1]`）**，核验 21/21 SHA-256 一致、隔离目录 `Core.Tests` 71/71、`Desktop.Tests` 151/151、`Sdk.Net472Tests` x64/x86 各 16/16、`check-docs.ps1` 0 issues；已按 `[NB-R2-1]` 在执行记录补登两份只读 BTXML 样本当前 SHA-256 基准。
- **文档同步矩阵（workflow §6 终核）**：
  - `prd.md`、`architecture.md`、`ui-coverage.md`（含 Stitch `UI-01` 同步稿；`UI-04` 变更稿与 `UI-08` 原图如实保留待补）、`task-plan.md`、`test-cases.md` / `traceability.md`、`executions`、`user-manual.md`（草稿）、`deployment-and-migration.md`（草稿）、`status-now.md` / `task-status.md` / `changelog.md`：**已同步**；
  - `AGENTS.md` / `workflow.md`、`docs/reference/`、`CONTEXT.md`、`sdk-guide.md`：**无影响**（协作制度、只读归档样本、业务术语表与 SDK 公开契约均未变化）。
- **未执行项与下一步**：Windows 10/11 真实交互桌面实窗核对、物理热敏打印机尺测与扫码枪实扫（`TC-HW-01`~`05`）、两机断网/GPU 及独立整体 `TC-E2E-01/02` 尚未执行，任务保持「待验证（未结项）」。


## 2026-12-15：T2.4-RC6 窗体与视口尺寸变更时画布自适应实时缩放修复开发前基线同步 — 待开始 → 进行中

- **变化原因与复现根因**：用户实窗反馈窗体尺寸变更后画布未自动跟随缩放（附裁切截图）；按 `workflow.md` 第 1 节与第 7.3 节如实登记同线程缺陷修复子项，并通过只读 WPF STA 连续布局探针（`1800×1000 → 1120×680 → 800×500 → 1600×900`）精确复现 `RefreshDesignerCanvasZoomLayout` 因读取滞后一帧的 `ScrollViewer.ViewportWidth/ViewportHeight` 导致画布尺寸卡在上一布局周期的根因（复现输出与 3 份涉及文件基线 SHA-256 已落盘于 [exec-2026-12-15-t2-4-rc6-doc-sync.md](../testing/executions/exec-2026-12-15-t2-4-rc6-doc-sync.md)）。
- **任务拆解与文档矩阵（开发前）**：由 **Codex 6.1 Terra（Medium）** 完成拆解（追踪 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Af2b7d0ba-932a-43d2-ab5f-b3fd8e484099%3Adelegate-task%3At2-4-rc6-plan-terra`），保留既有 `MinWidth/MinHeight` 与手动固定倍率契约；`prd.md`（`REQ-DES-03`）、`ui-coverage.md`（`UI-02`）、`task-plan.md`、`test-cases.md`（新增 `TC-UI-16a`）、`traceability.md`、`user-manual.md`（草稿）**已同步**；`AGENTS.md`/`workflow.md`、`docs/reference/`、`CONTEXT.md`、`architecture.md`/`ADR`、`sdk-guide.md`、`deployment-and-migration.md` **无影响**；产品验证记录与收口三件套 **待补充**。
- **下一步**：委派 **Gemini 4 Neon（Medium）** 在隔离 `ArtifactsPath` 下先写 `TC-UI-16a` 失败回归测试确认复现，再实施修复并运行全套回归。

## 2026-12-15 方式 C 委派节省上下文｜进行中

用户选择方式 C。Terra Medium 拆解，Neon Medium 实施，另委派 Terra Medium 复核。无 HEAD，全仓未跟踪，基线检查 0 issues。范围为 AGENTS、workflow、task-plan 末节治理场景、执行记录及状态三件套。无产品行为、术语、需求、架构、UI、样本、案例映射或交付变化，对应正文和手册无影响。按计划验证正常与异常交接、门禁和引用，未复核不结项。

2026-12-15 方式 C｜进行中，执行方式变更。用户明确本次核心规则由主线亲自处理，停止 Neon 实施委派，接手时两份规则 SHA-256 与基线一致。Terra 已完成计划。后续由主线修改并自检，不再委派，未发起独立复核。例外仅限本次，若后续要求独立复核须针对届时版本另行核查。

2026-12-15 方式 C｜规则已落盘，按本次用户指令主线自检通过，独立复核未执行。AGENTS、workflow、task-plan、[执行记录](../testing/executions/exec-2026-12-15-delegation.md) 与状态三件套已同步。仅调整协作流程，原始资料、术语、PRD、架构与 ADR、UI 与 Stitch、产品案例与追溯、三类交付手册均无影响。快照恢复 T2.1-RC2 单项实窗待验证，其余待办分列。正常与异常场景走查、快照定位、指纹及结构检查通过。未实跑完整委派链路，未将自检记为独立复核。

## 2026-12-15：二维条码默认编码需求 — 待拆解

- 用户确认所有支持文本编码设置的二维条码默认使用 ISO-8859-1，包含 QR Code、Data Matrix、GS1 DataMatrix、PDF417；任务编号和具体兼容方案待拆解。原 T2.1-RC2 保持待验证。
- 工作区所有项目文件均为未跟踪文件，仓库无 HEAD；保留原有内容。开发前基线：Windows、.NET 10 x64，`dotnet test tests/AutoLabel.Rendering.Tests/AutoLabel.Rendering.Tests.csproj --no-restore --filter "FullyQualifiedName~BarcodeBartenderAlignmentTests"` 31 项通过；`pwsh -NoProfile -File scripts/check-docs.ps1` 通过。以上不是新需求的验证结果。
- 基线 SHA-256：`LabelElements.cs` 646E9758DDD902502F39192A89019DF82657308C5E4CC4AE624901E90CCE4853；`ZXingBarcodeEncoder.cs` CBB6F3D23A77AC7AFB29EA9B54C9727A6F5CAFE5BFB1715DEF10906E7969684C；`prd.md` 9AC89170B48AE2716318BC0C3C5C9EB7C7302323A7AE254443F60152E6D3A988；`BarcodeBartenderAlignmentTests.cs` BE0AE291266A10FC6145CB9A83E8932BE4FCD5C27A0D2ABE90E2CBDBEB1E5BCA。
- 文档矩阵初评：PRD、task-plan、test-cases/traceability、executions **待补充**（拆解后确认编号及范围）；architecture、ui-coverage/Stitch、三类交付手册、CONTEXT **待评估**（取决于兼容及界面行为）；AGENTS/workflow、reference **无影响**（不改变协作制度或归档资料）；status-now/task-status/changelog **已登记**，最终实现后仍须复核。
- 拆解委派：`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A9ccb548e-9853-4f80-a437-c489569aaaf4%3Adelegate-task%3Ae5b564aa-7a24-422e-a013-b38a7cd5bce6`，尚待最终结论。下一步取得结论并在实施前同步需求、计划和测试；未执行新需求测试、独立复核或实机验证。

2026-12-15：只读调查已完成。依据既有兼容要求，拆解按新建对象默认 ISO-8859-1、保留旧模板编码语义及 QR 非二进制模式既有联动、不可表示字符沿用拦截执行；开发前文档与计划委派 Codex 6.1 Terra Medium，追踪 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A9ccb548e-9853-4f80-a437-c489569aaaf4%3Adelegate-task%3A435f6a73-7a78-4797-b641-50b80a116372`。尚未实施和复核。

2026-12-15，T2.8-RC1：待拆解 → 进行中。Terra Medium 已完成开发前需求、架构、计划、TC-BC-09～12 与追溯；文档结构检查通过，不代表产品测试通过。实现前文档矩阵：PRD、architecture、task-plan、test-cases、traceability 已更新；UI-08 默认显示变化的 Stitch 设计证据及 ui-coverage 待补（当前无可用 Stitch 工具），user-manual 待按实际实现同步；executions 待测试后追加；SDK、部署与迁移手册待确认兼容结果；CONTEXT、AGENTS/workflow、reference 无影响（概念、制度和原始资料未变化）。下一步委派 Neon Medium 实现，独立复核和新案例均未执行。

2026-12-15，T2.8-RC1：进行中。实现与测试已委派 Gemini 4 Neon Medium，追踪 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A9ccb548e-9853-4f80-a437-c489569aaaf4%3Adelegate-task%3A04fb1d91-622d-47dc-aa5e-ef4baed6da82`；尚无实施结论。


## 2026-12-15：T2.4-RC6 窗体与视口尺寸变更时画布自适应实时缩放修复完成与二次独立复核通过 — 进行中 → 待复核 → 需整改 → 待复核（二次） → 待验证

- **版本与指纹**：AutoLabel `v1.0.0`（`.NET SDK 10.0.101`，Windows 11 `10.0.26100.0`，无 Git 提交）；`MainWindow.xaml`、`MainWindow.xaml.cs`、`CanvasSnapAndEditingTests.cs` 及只读 `.btw` 样本共 4 项最终 SHA-256 指纹见 [执行记录](../testing/executions/exec-2026-12-15-t2-4-rc6.md) 第 1 节。
- **影响范围、案例与结果**：需求 `REQ-DES-03`；页面 `UI-02`；案例 `TC-UI-16a` 及回归 `TC-UI-07/10/11/16`、`TC-BC-07`。由 **Gemini 4 Neon（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Af2b7d0ba-932a-43d2-ab5f-b3fd8e484099%3Adelegate-task%3At2-4-rc6-impl-neon` 与 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Ae93280b0-51bf-4791-8de5-9dff26cb64fa%3Adelegate-task%3At2-4-rc6-fix-neon-r1`）按先复现失败断言再修复完成；全量 `AutoLabel.Desktop.Tests` **156 / 156 通过**，`Core.Tests` **71/71**、`Rendering.Tests` **31/31** 通过，`Release` 与 `Debug` 构建均 **0 警告 0 错误**。
- **复核结论与处置**：
  - 首轮复核（`Codex 6.1 Terra Medium`，`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Ae93280b0-51bf-4791-8de5-9dff26cb64fa%3Adelegate-task%3At2-4-rc6-review-terra-r1`）检出 `[B1]`（并发任务合入后指纹前进）、`[B2]`（`TC-UI-16a` 补齐 `MinCanvasZoom` 滚动条收敛无震荡、重绘次数有界、网格/8 手柄坐标及全部缩放按钮入口断言）、`[NB1]`（`_lastPreviewRenderDpi` 在渲染成功前更新）→ 100% 保留工作区并发改动并逐项采纳修复复测通过；
  - 二次复核（`Codex 6.1 Terra Medium`，`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A9078b805-b193-4f42-af9d-2cf695ad95bf%3Adelegate-task%3At2-4-rc6-review-terra-r2`）**通过（0 项阻断，1 项非阻断说明）**，核验 4/4 SHA-256 前后一致、`check-docs.ps1` 0 issues（59 Markdown）、隔离 `AutoLabel.Desktop.Tests` **156/156 通过**。
- **文档同步矩阵（workflow §6 终核）**：`prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md` / `traceability.md`、`executions`、`user-manual.md`（草稿）、`status-now.md` / `task-status.md` / `changelog.md` **已同步**；`AGENTS.md` / `workflow.md`、`docs/reference/`、`CONTEXT.md`、`architecture.md` / `ADR`、`sdk-guide.md`、`deployment-and-migration.md` **无影响**。
- **未执行项与下一步**：Windows 10/11 实窗拖拽窗体边框、系统最大化/还原与真实硬件键盘 `Ctrl+滚轮` 交互核验、物理打印扫码及独立整体 `TC-E2E-01/02` 尚未执行，任务保持「待验证（未结项）」。

## 2026-12-15 复杂任务方案确认｜进行中

本次为局部治理文本修订，主线沿用本次核心规则亲自处理的指令。影响 AGENTS、workflow、计划、执行记录及状态三件套。无产品行为、术语、归档、PRD、架构、UI、案例映射、手册影响。验证分级、确认、恢复及变更。无 HEAD，基线文档检查已有 TC-UI-16e 至 TC-UI-16h 四处未定义，保留并行任务现场。

2026-12-15 复杂任务方案确认｜进行中 → 待验证。规则、计划、启动与委派模板、状态和[执行记录](../testing/executions/exec-2026-12-15-complexity.md)已同步，无其他文档影响。主线走查及 10 项文本核查通过。既有四处未定义引用阻塞全库检查，待相关案例同步后重跑。


## 2026-12-15：T2.4-RC8 画布对象定点放置与自定义光标 — 待开始 → 进行中 → 待复核 → 需整改 → 待复核（二次） → 待验证

- **版本与指纹**：AutoLabel（`.NET SDK 10.0.101`，Windows 11 `10.0.26100.0`，无 Git 提交）；核心改动与测试共 7 项最终 SHA-256 前 16 位指纹见 [执行记录](../testing/executions/exec-2026-12-15-t2-4-rc8.md) 第 1 节（其中 `MainWindow.xaml.cs` 为 `FEE106BF36001FFC`，`CanvasObjectPlacementTests.cs` 为 `DDD16DEBAAF4ACD5`）。
- **影响范围、案例与结果**：需求 `REQ-DES-03`、`REQ-AUTH-02`；页面 `UI-02`（Stitch `screens/60ae3acca3754104acb02e99357fd2c7` / `files/21452b54f30843caa616e271b0187003`）；案例 `TC-UI-16e`～`TC-UI-16h` 及受影响既有回归。拆解由 **Codex 6.1 Terra（Medium）** 完成，实现由 **Gemini 4 Neon（Medium）** 完成；全量 `AutoLabel.Desktop.Tests` **163 / 163 通过**（0 失败，0 跳过），`pwsh -NoProfile -File scripts/check-docs.ps1` **PASSED（0 issues）**。
- **复核结论与处置**：
  - 首次独立复核（**Codex 6.1 Terra Medium**，`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A44a638d5-21e5-4b47-9f0b-82d109aac1eb%3Adelegate-task%3At2-4-rc8-review-terra-1`）结论「需整改」：检出 `[阻断 #1]` 放置后连续双击可能误弹属性窗、`[阻断 #2]` 右键取消后 `_suppressNextCanvasContextMenu` 若未触发 `ContextMenuOpening` 可能误拦后续正常右键、`[非阻断 #3]` `task-plan.md` / `user-manual.md` / `ui-coverage.md` 表述不一致 → 全部采纳整改并补充双击序列与双路径右键序列回归测试，全量复测 `163/163` 通过；
  - 二次独立复核（**Codex 6.1 Terra Medium**，`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A44a638d5-21e5-4b47-9f0b-82d109aac1eb%3Adelegate-task%3At2-4-rc8-review-terra-2`）**通过（0 阻断）**，确认三项整改全部关闭且未发现新阻断性回归。
- **文档同步矩阵（workflow §6 终核）**：`prd.md`、`ui-coverage.md`（Stitch `UI-02`）、`task-plan.md`、`test-cases.md` / `traceability.md`、`executions`、`user-manual.md`（草稿）、`status-now.md` / `task-status.md` / `changelog.md` **已同步**；`AGENTS.md` / `workflow.md`、`docs/reference/`、`CONTEXT.md`、`architecture.md` / `ADR`、`sdk-guide.md`、`deployment-and-migration.md` **无影响**（不改变协作制度、业务术语、`.albl` 存储格式、SDK 契约或部署迁移流程）。
- **未执行项与下一步**：Windows 10/11 交互实窗核验（真实 Win32 光标图标与 `(7,7)` 热点、高 DPI 缩放、按钮高亮、系统 `OpenFileDialog` 交互及真实右键/双击事件时序）与跨模块独立整体测试 `TC-E2E-01/02` 尚未执行，任务保持「待验证（未结项）」。


## 2026-12-15：T2.9 形状图形库扩展（BarTender 2016 对齐）完成实现、全量测试与终轮独立复核通过 — 待开始 → 进行中 → 待复核 → 需整改 → 待复核（R2/R3） → 待验证

- **变化原因与调研依据**：用户提出「边框功能需要扩展，支持常见的图形」并确认采用 5 大类 20 项工业常用图形集、1bpp 描边/虚线/黑色实心填充与可调几何参数、工具栏原「边框」升级为「形状 ▾」分类下拉并先通过 Stitch 同步设计稿；只读调研本机 BarTender 2016 R3（`11.0.3.3094`，`BtChs.dll` 字符串与 `DLG#331/#6702/#7305/#7563/#7578`）确定命名与属性分区。
- **版本与指纹**：AutoLabel `v1.0.0`（`.NET SDK 10.0.101`，`.NET Framework 4.7.2` x64/x86，Windows 11 `10.0.26100.0`，无 Git 提交）；全部 22 份代码、测试与 Stitch 原图 SHA-256 指纹见 [exec-2026-12-15-t2-9.md](../testing/executions/exec-2026-12-15-t2-9.md) 第 1 节。
- **影响范围、拆解与实施**：需求 `REQ-DES-02`、`REQ-DES-03`、`REQ-DES-10`、`REQ-VAL-02`、`REQ-ACC-01`；页面 `UI-02`、`UI-08`；案例 `TC-SHP-01`~`08`。
  - 拆解：**Codex 6.1 Terra（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A4c228f80-8679-4339-ab03-3bed85f062f0%3Adelegate-task%3At2-9-plan-terra-20261215`）。
  - 阶段一实现（Core/Rendering/ZPL/SDK）：**Gemini 4 Neon（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A4c228f80-8679-4339-ab03-3bed85f062f0%3Adelegate-task%3At2-9-impl-core-rend-neon-20261215`）。
  - 阶段二实现（Desktop UI-02/UI-08 与 WPF STA 测试）：**Gemini 4 Neon（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A57d6ebae-e642-427f-9c95-36e3f63a5b32%3Adelegate-task%3At2-9-impl-desktop-neon-20261215`）。
- **自动化验证结果**：`Release` 与 `Debug` 全解决方案构建 **0 警告 0 错误**；`Core.Tests` **74/74**、`Rendering.Tests` **40/40**、`Desktop.Tests` **165/165**、`Sdk.Net472Tests` **x64 18/18 & x86 18/18**（18 形状 × 3 样式 × 4 旋转共 216 组 1bpp 位图在 `net10.0`、`net472` x64、`net472` x86 三端逐像素 SHA-256 完全一致：`1EF8C7EDBA188D44D08E047DE771E45C780EC3550B85412DB54ACC83581D0E50`）。
- **复核结论与处置**：
  - R1（`Codex 6.1 Terra Medium`，`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A8f744c4b-14e7-408e-a8d3-2c62813bb9aa%3Adelegate-task%3At2-9-review-terra-r1-20261215`）：检出 `[B1]`（`TC-SHP-04` 补手工原始 `v1`/`v2`/`v3` ZIP 往返与渲染对比）、`[B2]`（`TC-SHP-07`/`08` 补 ZPL 点阵参数、15 类 `^GFA` 逐像素及跨框架逐像素矩阵校验）、`[NB1]`（`ui-coverage.md` 第 23 行区分 `UI-08` 形状页已归档与条码/数据源页待补）→ 全部采纳整改并复测。
  - R2（`Codex 6.1 Terra Medium`，`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A8f744c4b-14e7-408e-a8d3-2c62813bb9aa%3Adelegate-task%3At2-9-review-terra-r2-20261215`）：`[B2]`、`[NB1]` 闭环，检出 `[B1]` 残余项（补 `RuleDigitLengthSnapshot` 断言并收紧执行记录 `^GFA` 样例组合表述）→ 采纳整改并复测 `Core.Tests` 74/74 通过。
  - R3（`Codex 6.1 Terra Medium`，`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A8f744c4b-14e7-408e-a8d3-2c62813bb9aa%3Adelegate-task%3At2-9-review-terra-r3-20261215`）：**通过（0 阻断）**，22/22 SHA-256 一致，`Core.Tests` 74/74 与 `check-docs.ps1` PASSED（0 issues）。
- **文档同步矩阵（workflow §6 终核）**：
  - `CONTEXT.md`、`docs/design/prd.md`（新增 `REQ-DES-10`）、`docs/design/architecture.md` & `ADR-0005`、`docs/design/ui-coverage.md` & Stitch 原图（`UI-02` `screens/bdcdc989619346ecb087bac72b4653cd`、`UI-08` 形状属性页 `screens/c499a86d8f714523a27a56e0c64bc52f`；`UI-04` 变更稿与 `UI-08` 条码/数据源页如实保留待补）、`docs/governance/task-plan.md`、`docs/testing/test-cases.md`（`TC-SHP-01`~`08`）& `traceability.md`、`docs/testing/executions/exec-2026-12-15-t2-9.md`、`docs/delivery/user-manual.md`（草稿，显式标注待实窗/实机范围）、`status-now.md` / `task-status.md` / `changelog.md`：**已同步**；
  - `AGENTS.md` / `workflow.md`、`docs/reference/`、`docs/delivery/sdk-guide.md`、`docs/delivery/deployment-and-migration.md`：**无影响**（未变更协作制度、只读归档、SDK 公开调用签名/错误码枚举及部署迁移步骤）。
- **未执行项与下一步**：Windows 10/11 真实交互桌面实窗核对、真实产线旧版 `.albl` 抽检、物理热敏打印机实打尺测与扫码（`TC-HW-01`~`05`）、两机断网、GPU 及独立整体测试 `TC-E2E-01/02` 待执行，任务保持「待验证（未结项）」。

- **2026-12-15 实窗反馈微调（按钮合并）**：按用户实窗截图将「形状」与「▾」合并为单一 `AddRectElementBtn`（「形状 ▾」），同步更新 `ShapeLibraryDesktopTests.cs`、`ADR-0005`、`user-manual.md` 与 [exec-2026-12-15-t2-9.md](../testing/executions/exec-2026-12-15-t2-9.md)；Release 构建 0 警告 0 错误，`AutoLabel.Desktop.Tests`（Release）**165/165 通过**，`check-docs.ps1` **PASSED（0 issues）**；此项微调尚未另行独立复核，待实窗确认。


## 2026-12-15：T3.5 SDK 预览图与缩略图渲染接口 — 待开始 → 进行中 → 待复核 → 需整改 → 待复核（R2） → 待验证

- **变化原因与确认依据**：用户提出「SDK 暴露缩略图/预览图接口」，按复杂任务流程先提交方案并于 2026-12-15 获用户明确确认（单一 `RenderPreviewAsync`、`StrictValidation` 默认 `true` 可切 `false`、本轮仅做 SDK，不含 Desktop UI 与写入 `.albl` `preview.png`）。
- **版本与指纹**：Windows 11 `10.0.26100.0`，`.NET SDK 10.0.101`，`.NET Framework 4.7.2`（x64 & x86），无 Git 提交；全部 12 份源码与测试文件 SHA-256 指纹见 [exec-2026-12-15-t3-5.md](../testing/executions/exec-2026-12-15-t3-5.md) 第 1 节。
- **影响范围与分工**：需求 `REQ-SDK-01/03/05`，案例 `TC-SDK-13`~`16`。
  - 开发前拆解与文档同步：**Codex 6.1 Terra（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Ab5cb04e3-c22d-4627-97a2-e997e03bd163%3Adelegate-task%3At3-5-plan-and-docs-20261215`，写入 `prd.md`、`architecture.md`、`task-plan.md`、`test-cases.md`、`traceability.md` 后报告 usage limit，主线核对 `check-docs.ps1` PASSED）。
  - 实现与双目标测试：**Gemini 4 Neon（Medium）**（主线实施，覆盖 `AutoLabelErrorCode.InvalidArgument`、`IReadOnlyTemplateLockProvider.AcquireReadOnlyAsync`、`AllowEmptyBarcodePlaceholder`、`OnNonFatalElementLengthMismatch`、`IAutoLabelClient.RenderPreviewAsync` 与双目标测试）。
  - 独立复核与降级记录：2026-12-15 11:05 发起复核时主模型 **Codex 6.1 Terra（Medium）** 明确报告额度上限（`usage limit`，预计 13:08 恢复），依 [AGENTS.md 模型分工](../../AGENTS.md#model-roles) 切换备用模型 **Gemini 4 Carbon（Medium）** 执行一轮复核（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Ab5cb04e3-c22d-4627-97a2-e997e03bd163%3Adelegate-task%3At3-5-independent-review-carbon-20261215`，结论「需整改」：P1 只读锁副作用、P2 非严格空必填条码与 RC3 子字符串长度约束、P3 极端 DPI、P4 测试补强、P5 文档措辞 → 全部采纳整改并复测）与二轮独立复核（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A866131a7-8e2b-45f7-9ca3-f660275e696c%3Adelegate-task%3At3-5-recheck-carbon-20261215`，结论 **通过，0 阻断**；附 1 项非阻断建议 NB-1）。
- **自动化验证结果**：`Core.Tests`（`net10.0` x64）**74/74**、`Rendering.Tests`（`net10.0-windows` x64，含 `TC-SDK-13`~`16` 及 P1~P4 回归）**47/47**、`Sdk.Net472Tests`（`net472` x64 & x86，含 `TC-SDK-01`~`16`）各 **19/19** 全部通过（0 警告 0 错误）；`pwsh -NoProfile -File scripts/check-docs.ps1` **PASSED（0 issues）**。
- **文档同步矩阵（workflow §6 终核）**：
  - `docs/design/prd.md`、`docs/design/architecture.md`、`docs/governance/task-plan.md`、`docs/testing/test-cases.md` / `traceability.md`、`docs/testing/executions/exec-2026-12-15-t3-5.md`、`docs/delivery/sdk-guide.md`（草稿）、`status-now.md` / `task-status.md` / `changelog.md`：**已同步**；
  - `AGENTS.md` / `workflow.md`、`docs/reference/`、`CONTEXT.md`、`ui-coverage.md` / Stitch、`user-manual.md`、`deployment-and-migration.md`：**无影响**（纯 SDK 增量 API，不涉及 UI 页面、桌面操作、术语或部署迁移流程变更）。
- **未执行项与下一步**：Windows 10 独立环境回归、跨会话/混合权限多进程实测（`TC-FILE-13`）、两机断网、物理设备打印及跨模块整体测试 `TC-E2E-01/02` 尚未执行，任务保持「待验证（未结项）」。

## 2026-12-15 13:30 T3 Code 协作优化第一阶段｜进行中

L3，涉及多线程状态与授权。用户对已提第一阶段指定延迟 2.5 小时实施，按本次指令由主线亲自修订和自检，不委派。范围为 AGENTS、workflow、计划、索引、流水、变更记录和治理执行记录。仅调整协作，无产品、术语、架构、UI、测试映射、手册或归档变化。HEAD 0444f4c，启动工作区干净，文档检查 65 份、0 问题。按计划走查授权、去重、恢复和并发。

2026-12-15 T3 Code 协作优化第一阶段｜进行中 → 已完成（限本次获准主线自检的治理范围）。AGENTS、workflow、任务计划、全局索引、流水、变更记录及[执行记录](../testing/executions/exec-2026-12-15-t3-coordination.md)已同步。第 6 节其余项无影响，原因同启动记录。授权、恢复与任务级交接走查符合预期，旧链接保留、并发内存推演与结构复查通过。未执行独立复核、实际并发或产品测试。未核实的存量主线保留待核对，不改变产品验收。

## 2026-12-15 T3 Code 协作优化第二阶段｜进行中

L3，用户对方案 A 回复「是的 继续 自己修改」，本轮主线亲自实施、自检，不委派，不将自检当作独立复核。范围为常驻规则、工作流、全局索引、计划与状态三件套、检查器及其隔离测试、治理案例和追溯、执行记录。纯协作工具改动，归档、术语、产品需求、架构、UI、三类交付手册无影响。HEAD 0444f4c，保留第一阶段未提交文件。基线文档 66 份、隔离回归 13 项均通过。

2026-12-15 T3 Code 协作优化第二阶段｜进行中 → 已完成（本次授权主线自检）。AGENTS、工作流、全局索引、计划与状态三件套、治理案例 TC-DOC-05～08、追溯和[执行记录](../testing/executions/exec-2026-12-15-t3-index.md)已同步，其他项无影响理由同启动记录。规则体积减少约 56%，15 项索引检查落地，隔离回归 35/35，存量 13 项缺失信息按 A 仅告警，逐项核对后再补录。未进行独立复核、产品或模型运行测试。

## 2026-12-15 T3 Code 协作优化第三阶段｜进行中

用户选择第三阶段 A（L3），本轮主线自行实施与自检，不委派。登记 Worktree 隔离流程、三项只读调度并仅在本地提交三阶段治理文件。基线 0444f4c，main 单工作区，已核对前两阶段 12 个文件、无已暂存文件；67 份文档零错误，13 条历史资料合并告警。影响 AGENTS、工作流、计划、索引、流水、变更与执行记录。仅调整工作方式，不改变产品需求、术语、架构、UI、样本、产品测试映射或手册。沿用 TC-DOC-01～08，补充计划走查。

2026-12-15 T3 Code 协作优化第三阶段｜进行中 → 已完成（规则和配置）。按 A 由主线自检。AGENTS、工作流、任务计划、全局索引、流水、变更与[执行记录](../testing/executions/exec-2026-12-15-t3-worktree.md)已同步，其余无影响理由同启动记录。TC-DOC-01～08 隔离回归 35/35，三项只读调度已启用并回读，等待各自首次运行。未运行真实并行开发、独立复核或产品测试。三阶段治理文件仅在本地提交。

## 2026-12-15 任务 Token 统计｜进行中

L3，用户选择 A、要求每个子任务单列。本次主线亲自修改自检。HEAD cbe175a，保留并行 MCP 任务的代码、设计、计划、测试与记录。基线文档 69 份零错误。范围为 AGENTS、工作流、计划与状态三件套、只读脚本和测试、执行记录、既有日报和周报提示。仅治理工具，不涉及产品需求、架构、术语、UI、归档、产品测试映射或手册。脚本专项验证见计划。

## 2026-12-15 — T3.6 MCP 标签服务（创建、调整、直出图片与打印）：自动化验证与 R2 独立复核通过（0 阻断），待实机与跨会话验证（未结项）

- **任务与变更范围**：`T3.6`（L3 复杂，用户于 2026-12-15 明确确认调整后方案：不设打印份数上限、无需 `confirm` 参数）；覆盖 `REQ-MCP-01`～`REQ-MCP-04`、`ADR-0006`、`TC-MCP-01`～`TC-MCP-08`；新增 `src/AutoLabel.Mcp`（`net10.0-windows`，stdio JSON-RPC 2.0，零新增第三方 NuGet 依赖）与 `tests/AutoLabel.Mcp.Tests` 并接入 `AutoLabel.sln`，未修改 `AutoLabel.Core`/`Sdk`/`Printing`/`Rendering`/`Desktop`、`.albl` 格式与原始 `.btw` 样本。
- **分工与复核闭环**：
  - 拆解与基线文档同步：**Codex 6.1 Terra（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Aee4d2e92-52f7-4def-b909-67f24f3fdda7%3Adelegate-task%3At3-6-mcp-decompose-01`）；
  - 实现与 R1 整改复验：**Gemini 4 Neon（Medium）**（初版 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Aee4d2e92-52f7-4def-b909-67f24f3fdda7%3Adelegate-task%3At3-6-mcp-impl-01`；整改 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Ad6df3737-b19e-4791-8e70-c4a8687201fa%3Adelegate-task%3At3-6-mcp-fix-r1`）；
  - 独立复核 R1：**Codex 6.1 Terra（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Ad6df3737-b19e-4791-8e70-c4a8687201fa%3Adelegate-task%3At3-6-mcp-review-01`），提出 `R1-01`～`R1-05` 共 5 项阻断（强制指纹、锁内二次路径复验防 TOCTOU、严格 `additionalProperties: false`、协议版本协商收敛、受控并发交错测试与追溯同步），已全部采纳整改并复验；
  - 独立复核 R2 与额度降级：`2026-12-15 14:42:50+08:00` 发起 R2 时主模型 **Codex 6.1 Terra（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A1240eadc-7305-4e3d-b733-829af04039dd%3Adelegate-task%3At3-6-mcp-review-02`）明确提示额度不足（`usage limit ... try again at 6:08 PM`），依 [AGENTS.md 模型分工](../../AGENTS.md#model-roles) 启用备用模型 **Gemini 4 Carbon（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A1240eadc-7305-4e3d-b733-829af04039dd%3Adelegate-task%3At3-6-mcp-review-02-carbon`）执行只读独立复核，结论 **通过（0 阻断）**。
- **文档核对**：PRD、架构、ADR-0006、task-plan、test-cases、traceability、exec-2026-12-15-t3-6、deployment-and-migration（草稿）、user-manual（草稿）及状态三件套均**已同步**；AGENTS/workflow、docs/reference、CONTEXT、ui-coverage/Stitch、sdk-guide **无影响**（无协作规则/原始资料/术语/UI 页面/SDK 契约变更）。
- **验证与未执行项**：Windows 11 `net10.0-windows` x64 下 Release 构建 0 警告 0 错误，`AutoLabel.Mcp.Tests` **11/11**、`Core.Tests` **74/74**、`Rendering.Tests` **47/47**、`Sdk.Net472Tests`（`net472` x64/x86）各 **19/19** 全通过，证据见 [exec-2026-12-15-t3-6.md](../testing/executions/exec-2026-12-15-t3-6.md)。物理热敏打印机实打（`TC-MCP-05`/`06` 硬件部分）、跨 Windows 会话/两机共享断网（`TC-MCP-08` 跨会话边界、`TC-FILE-13/14`）、Windows 10 实机及独立整体测试（`TC-E2E-01/02`）未执行，任务保持「待验证（未结项）」。

## 2026-12-15 — T3.7 桌面端 MCP 状态显示、双模式开关与内嵌本机回环 HTTP MCP 服务：自动化验证与独立复核 R1 通过（0 阻断），待实窗与实机验证（未结项）

- **任务与变更范围**：`T3.7`（L3 复杂，用户于 2026-12-15 明确选定方案 A + 默认关闭可手动开启 + 日常打印/设计双模式均可操作）；覆盖 `REQ-MCP-05`、`UI-09`（含 `UI-01`/`UI-02` 顶部状态徽章）、`TC-MCP-09`～`TC-MCP-12`；修改 `AutoLabel.Core`（`LocalAppConfigService` 可选 `mcp` 节点向下兼容）、`AutoLabel.Mcp`（抽离 `McpJsonRpcProcessor`，新增基于内置 `HttpListener` 的本机回环 `McpHttpServer`，保留 stdio 零回归）、`AutoLabel.Desktop`（`McpHostController`、`MainWindow` 双模式徽章、`UI-09` `McpSettingsDialog` 与退出端口释放）及三套测试工程，未修改 `AutoLabel.Sdk`、`.albl` 格式与原始 `.btw` 样本。
- **Stitch 设计与模型分工闭环**：
  - Stitch 设计：在项目 `958565078278369753`（设计系统 `assets/d1383cc39e114a84b304d636321230ab`）生成并归档 `UI-09` 原图 [UI-09-mcp-settings.png](../design/ui/UI-09-mcp-settings.png)（`screens/d3b9d205505f4e6a801699e6e56c0ca6`）。
  - 拆解与基线文档同步：优先委派 Codex 6.1 Terra（Medium）于 `15:24:02` 报告额度不足（`usage limit ... try again at 6:08 PM`），依规由 **Gemini 4 Carbon（Medium）** 完成（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A1f609fd2-5836-4a14-93d0-c7e9c57bf2e0%3Adelegate-task%3At3-7-mcp-ui-decompose-01-carbon`）。
  - 实现与自动化测试：**Gemini 4 Neon（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Aaef20750-6a14-457d-a82b-923ddf3d9e1d%3Adelegate-task%3At3-7-mcp-ui-impl-01`）。
  - 独立复核 R1：优先委派 Codex 6.1 Terra（Medium）于 `15:45:16` 再次报告额度不足，依规由 **Gemini 4 Carbon（Medium）** 执行只读独立复核（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A25be49d9-9a66-4d34-aa0a-a67869b161a0%3Adelegate-task%3At3-7-mcp-ui-review-01-carbon`），结论 **通过（0 阻断，2 项非阻断建议 `R1-01`/`R1-02`）**；`R1-01` 文档同步已由主线收口完成。
- **文档核对**：PRD、架构、ui-coverage / Stitch（`UI-09`）、task-plan、test-cases、traceability、exec-2026-12-15-t3-7、deployment-and-migration（草稿）、user-manual（草稿）及状态三件套均**已同步**；AGENTS/workflow、docs/reference、CONTEXT、sdk-guide **无影响**（无协作规则/原始资料/术语/SDK 契约变更）。
- **验证与未执行项**：Win11 `net10.0-windows` x64 下 Release 构建 0 警告 0 错误，`Mcp.Tests` **13/13**、`Core.Tests` **75/75**、`Rendering.Tests` **47/47**、`Desktop.Tests` **166/166**、`Sdk.Net472Tests`（`net472` x64/x86）各 **19/19** 全通过，证据见 [exec-2026-12-15-t3-7.md](../testing/executions/exec-2026-12-15-t3-7.md)。Windows 10/11 交互实窗与高 DPI 人工核验、物理热敏打印机实打、跨 Windows 会话/两机共享断网及独立整体测试（`TC-E2E-01/02`）未执行，保持「待验证（未结项）」。

2026-12-15 任务 Token 统计｜进行中 → 已完成（用户授权主线自检）。前次运行失败后保留其部分用量，本次恢复。AGENTS、工作流 §8、9、计划、状态三件套、[执行记录](../testing/executions/exec-2026-12-15-task-tokens.md)、只读脚本及测试、日报周报均已同步。第 6 节其他项无影响，理由同启动记录。7 项测试、实际两子任务样本、日期与任务查询一致性通过。文档 72 份零错误，保留其他任务共享线程及存量警告。未委派或独立复核，未手动触发定时报告，产品测试不适用。当前轮未结束，结项快照为已记录部分。

## 2026-12-15 — T2.1-RC3 桌面端版本显示与关于弹窗移除：自动化验证与独立复核 R2 通过（0 阻断），待实窗验证（未结项）

- **范围与保留边界**：`T2.1-RC3`（L2 标准，用户确认仅移除桌面端界面版本显示与关于弹窗）；删除 `AboutVersionDialog.xaml(.cs)`，移除 `MainWindow.xaml` 底部 `VersionStatusBtn` 并将顶部左侧 `AppVersionLogoBtn` 改为静态 `AppBrandIcon`，移除 `MainWindow.xaml.cs` 标题版本号、`_versionSnapshot` 及弹窗事件并保留 `AppStartup` 诊断日志；完整保留 `Directory.Build.props`、`AppVersionInfo.cs` 及 `AutoLabel.Mcp`。
- **分工与复核**：拆解（Codex 6.1 Terra Medium）→ 实现（Gemini 4 Neon Medium）→ 独立复核 R1（Codex 6.1 Terra Medium，代码 0 阻断，提 2 处文档表述收紧）→ 整改后独立复核 R2（Codex 6.1 Terra Medium，**通过**）。
- **验证与证据**：Win11 `Release` 下 `AutoLabel.Desktop.Tests` **166/166**、`AutoLabel.Mcp.Tests` **19/19**、`scripts/check-docs.ps1` **0 问题**；证据见 [exec-2026-12-15-t2-1-rc3.md](../testing/executions/exec-2026-12-15-t2-1-rc3.md)。Windows 10/11 交互实窗与独立整体 `TC-E2E-01/02` 待验证。

## 2026-12-15 — T3.8 MCP BarTender 转换功能：自动化验证与独立复核 R5 通过（0 阻断），待冷机与实打对照验证（未结项）

- **任务与变更范围**：`T3.8`（L3 复杂，用户于 2026-12-15 明确选定选项 2：`convert_bartender_template` 无需显式传确认参数，调用即只读解析并直接生成 `.albl` 草稿、返回风险清单与实际 PNG 渲染图）；覆盖 `REQ-MCP-06`、`TC-MCP-13`～`TC-MCP-15`；下沉共享只读 BarTender 迁移核心至 `AutoLabel.Core/Migration`（`BarTenderTemplateMigrationService.cs` + `BtwXmlMigrationAnalyzer.cs`，`netstandard2.0` 兼容），桌面端 `MigrationWizardService` 保留薄封装；`AutoLabel.Mcp` 扩展为 9 工具（新增 `analyze_bartender_template`、`convert_bartender_template`，stdio 与 `127.0.0.1` HTTP 双通道共享）；落地句柄绑定只读（禁用写/删共享）防源 TOCTOU、隔离临时目录重解析点/物理路径 fail-closed 与 `workDir` 禁用 `FILE_SHARE_DELETE` 句柄锁定防联接替换、`DimensionsExtracted` 区分提取尺寸与默认尺寸；未修改 `AutoLabel.Sdk`、`.albl` 格式、原始 `.btw` 样本与桌面 UI。
- **分工与复核闭环**：
  - 拆解与基线文档同步：**Codex 6.1 Terra（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Ab46fefa0-0dfd-4d7d-83c5-b3ae2eb24377%3Adelegate-task%3At3-8-mcp-btw-decompose-01`）；
  - 实现与 R1 整改：**Gemini 4 Neon（Medium）**（初版 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Ab46fefa0-0dfd-4d7d-83c5-b3ae2eb24377%3Adelegate-task%3At3-8-mcp-btw-impl-01`；R1 整改 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A0c766a53-a30f-4591-9a8c-93ac04c7f0ed%3Adelegate-task%3At3-8-mcp-btw-fix-r1`）；R2/R3/R4 局部加固由主线（Gemini 4 Neon Medium）直接修正并复验；
  - 独立复核 R1～R5：**Codex 6.1 Terra（Medium）** 逐轮核验并闭环 `R1-01`～`R1-04`、`R2-01`～`R2-02`、`R3-01`、`R4-01`，最终 R5（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A5629bd01-8ec5-46fd-b4dc-aa2b8dd3175b%3Adelegate-task%3At3-8-mcp-btw-review-05`）结论 **通过（0 阻断）**。
- **文档核对**：PRD、架构、task-plan、test-cases、traceability、exec-2026-12-15-t3-8、deployment-and-migration（草稿）、user-manual（草稿）及状态三件套均**已同步**；AGENTS/workflow、docs/reference、CONTEXT、ui-coverage/Stitch、sdk-guide **无影响**。
- **验证与未执行项**：Win11 Release 构建 0 警告 0 错误，`Core.Tests` **84/84**、`Mcp.Tests` **19/19**、`Rendering.Tests` **47/47**、`Desktop.Tests` **166/166**、`Sdk.Net472Tests`（`net472` x64/x86）各 **19/19** 全通过，证据见 [exec-2026-12-15-t3-8.md](../testing/executions/exec-2026-12-15-t3-8.md)。Windows 10、无 BarTender 实体机、跨 Windows 会话/两机共享断网、物理热敏打印机新旧实打对照及独立整体测试（`TC-E2E-01/02`）未执行，保持「待验证（未结项）」。


## 2026-12-16 — T2.7-P2 数据源转换与序列化 P2：全链路实现、R1～R5 独立复核通过（0 阻断），转入待验证（未结项）

- **范围与确认**：L3 复杂任务，用户于 2026-12-16 明确确认先实施 `T2.7-P2` 后实施 `T2.8-P2`、跳过 Stitch（`UI-08` 数据源页原图保留缺口）及序列化「每序号份数」采用方案 2（`M > 1` 覆盖批次每号份数，未设置或 `M = 1` 沿用批次份数）。
- **核心交付**：`AutoLabel.Core` 落地 `.albl` 按需升版 `v5`（未启用 P2 特性保持 `v1`～`v4`，`v6+`/损坏 fail-closed）、6 项 P2 能力（字符模板/自定义字符集/输入掩码、6 种复杂条件抑制、变量日期偏移含统一依赖图循环拦截、正则搜索替换含 200ms 防 ReDoS 超时与脱敏、UTF-16 位置插删防拆代理对、递减/36·34 进制/`ResetAt`/方案 2 每序号份数与 `CopiesUsed` 跨批续接）、12 步固定执行顺序；`AutoLabel.Printing` / `Desktop` / `Mcp` 完整保全 `CopiesUsed` 与 P2 规则快照，日常打印支持多流水号规则变更聚合确认与批次份数切换时默认起始号自动同步/手工值显式保护，`UI-08` 接入 6 项配置且日常模式只读。
- **验证与独立复核**：Debug 全量编译 **0 警告 0 错误**；`Core.Tests` **93/93**、`Rendering.Tests` **50/50**、`Mcp.Tests` **19/19**、`Desktop.Tests` **173/173**（共 **335/335**）；`Sdk.Net472Tests` `win-x64` 与 `win-x86` 各 **20/20** 通过；`scripts/check-docs.ps1` **0 issues**。经 **Codex 6.1 Terra（Medium）** 独立复核 R1～R5 逐项闭环全部阻断项，R5 结论 **通过（0 阻断）**。
- **文档同步评估**：PRD / ADR-0003 / architecture / ui-coverage（登记跳过 Stitch 例外） / task-plan / test-cases（`TC-DS-17`～`26`） / traceability / exec-2026-12-16-t2-7-p2 / user-manual（草稿） / sdk-guide（草稿） / deployment-and-migration（草稿） / 状态三件套：**已同步**；CONTEXT / docs/reference / AGENTS / workflow：**无影响**（无新增业务术语或流程制度变化，原始参考样本只读）。
- **未验证与交接**：Windows 10/11 交互实窗、真实旧版软件（v4）打开 v5、物理热敏打印机、真实跨会话/两机并发与独立整体测试 `TC-E2E-01/02` 未执行，保持「待验证（未结项）」。证据：[exec-2026-12-16-t2-7-p2.md](../testing/executions/exec-2026-12-16-t2-7-p2.md)。

## 2026-12-16 T2.10 应用图标（已阻塞）

- 用户选 A 并要求保留 Stitch。REQ-BRAND-01、UI-01/02、TC-BRAND-01～03。已同步 PRD、计划、案例、追溯、执行记录和治理三表。设计清单已登记，Stitch 原图待补。
- 无影响：协作制度、参考资料、术语、架构与 ADR、三类手册，因只规划标识资源，无操作、契约、安装依赖或迁移变化。
- [拆解与基线](../testing/executions/exec-2026-12-16-t2-10.md)已登记。由进行中转已阻塞，恢复 Stitch 访问后按[已确认方案](task-plan.md#brand-icon)绘制。未开发、未实测、未复核。

### T2.10 恢复设计

2026-12-16 用户取消等待 Stitch，指定 Astra Medium 设计，已更新计划、设计清单、案例与追溯。原范围及其余文档评估不变。main，D:/code/AutoLabel，8a94716，48 项已有变动含主窗口，串行共享，仅新增品牌资源和必要桌面引用。

T2.10 原创 SVG 两版已完成，Neon 导出及接入中，委派见[记录](../testing/executions/exec-2026-12-16-t2-10.md)。

### T2.10 应用图标已接入，待验证

REQ-BRAND-01，UI-01/02。资源通过，Win11 100% 实窗及桌面回归 174/174 通过，R1 实现复核无阻断。PRD、设计清单、计划、案例、追溯、[执行证据](../testing/executions/exec-2026-12-16-t2-10.md)及治理记录已同步，其余文档无影响，理由同启动评估。补验 TC-BRAND-02/03 的 Win10 和其他缩放。


## 2026-12-16 — T2.11 主窗体标题菜单栏融合（WindowChrome 集成顶栏）：实施完成、R3 独立复核通过（0 阻断），转入待验证（未结项）

- **范围与确认**：L3 复杂任务，用户于 2026-12-16 在主线对话明确确认“方案A 开始实施”；基线 `main` / `8a94716`，共享工作区串行保护已有未提交改动。
- **核心交付**：基于项目统一 Stitch 设计系统生成并归档 `UI-01`（`screens/8c9b0e061d404202a67439f85cd430dc`）与 `UI-02`（`screens/f16d94ca17d04f7f825bd76a94f0f52b`）最新高清原图；WPF 端落地 `WindowChrome` 40px 单行融合标题菜单栏（三列 `Grid` 布局、正式品牌图标 `TitleBarBrandIcon`、设计态「文件 ▾」下拉菜单与 `Esc` 关闭、快捷保存/打印/预览/纯图标撤销重做/页面与偏移/数据源管理、日常态只读精简、中段可拖拽区与精简标题、右侧 MCP 徽章/模式切换/自绘 Win11 窗口控制按钮、跨屏 `GetSystemMetricsForDpi` + `OnDpiChanged` 最大化边缘防裁切补偿），并将纸张规格胶囊 `PageSpecText` 移至底部状态栏左侧（设计态可点击打开「页面与偏移」，日常态只读）。
- **验证与独立复核**：`dotnet build AutoLabel.sln -v minimal` 0 警告 0 错误；`dotnet test tests/AutoLabel.Desktop.Tests/AutoLabel.Desktop.Tests.csproj -v minimal` **182/182 通过**（含 `TC-UI-23`～`26`、`TC-UI-23b/23c`、`TC-UI-24b` 及既有回归）；经 **Codex 6.1 Terra（Medium）** 独立复核 R1～R3 逐条闭环 `R1-1`（品牌图标）、`R1-2`（Esc 关菜单）、`R1-3`（跨 DPI 最大化补偿），R3 结论 **通过（0 阻断）**。
- **文档同步评估**：PRD / ui-coverage / Stitch（`UI-01`、`UI-02`） / task-plan（`#t2-11`） / test-cases（`TC-UI-23`～`28`、`TC-UI-01b`） / traceability / exec-2026-12-16-t2-11 / user-manual（草稿） / 状态三件套：**已同步**；architecture / ADR / sdk-guide / deployment-and-migration / CONTEXT / docs/reference / AGENTS / workflow：**无影响**（仅桌面 UI 层顶栏/底栏布局调整，不改变分层、契约、存储、部署或协作制度，原始参考资料只读）。
- **未验证与交接**：Windows 10/11 真机 `100%/125%/150%/200%` DPI 交互实窗、跨不同 DPI 显示器与任务栏位置最大化边缘核验（`TC-UI-27` / `TC-UI-28`）及独立整体测试 `TC-E2E-01/02` 未执行，保持「待验证（未结项）」。证据：[exec-2026-12-16-t2-11.md](../testing/executions/exec-2026-12-16-t2-11.md)。
## 2026-12-16 — T2.12 桌面端右侧 AI 标签编辑助手：自动化验证与独立复核 R6 通过（0 阻断），待实窗与真实 LLM 服务验证（未结项）

- **任务与变更范围**：`T2.12`（L3 复杂，用户于 2026-12-16 明确确认右侧三栏区域、方案 A 手动确认卡片应用、三类输入一次性交付）；覆盖 `REQ-AI-01`～`REQ-AI-05`、`UI-10`（及 `UI-02` 右侧三栏扩展）、`TC-AI-01`～`TC-AI-08`。下沉共享 Patch 与 Schema 至 `AutoLabel.Core.Editing`（`netstandard2.0`，MCP 9 工具零回归），新增独立轻量 `AutoLabel.Ai`（原生 OpenAI-Compatible HTTP、DPAPI CurrentUser 密钥保护、日志脱敏、参考图 vs 内嵌 Logo 区分、受限流读取消除图片/样本/`.btw` 大小 TOCTOU 竞态、隔离只读副本与显式重试必清理），桌面端 `MainWindow` 实现模板设计模式右侧可折叠/可拖宽 AI 面板（日常打印模式严格只读隐藏）、`AiSettingsDialog`、2 轮 `LabelValidator` 自动修正、未绑定/切页/手改/重复旧方案 fail-closed 拒绝与 `UndoRedoManager` 单步撤销（含 `Assets`）；未修改 `AutoLabel.Sdk` 契约、`.albl` 格式及原始 `.btw`/`.xml` 样本。
- **Stitch 设计与模型分工闭环**：
  - Stitch 设计：在项目 `projects/958565078278369753`（设计系统 `assets/d1383cc39e114a84b304d636321230ab`）生成并归档 `UI-10` 原图 [UI-10-ai-assistant.png](../design/ui/UI-10-ai-assistant.png)（`screens/6f89cebbb41943b696f54e0a83c450a5`）。
  - 拆解与开发前基线：**Codex 6.1 Terra（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A022cc6c7-00ce-4813-b5f6-fe24d221fe33%3Adelegate-task%3At2-10-plan-terra-01`）。
  - 实现与自动化测试：**Gemini 4 Neon（Medium）**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A022cc6c7-00ce-4813-b5f6-fe24d221fe33%3Adelegate-task%3At2-10-impl-neon-01`）；R1/R2/R4/R5 局部精准整改由主线（Gemini 4 Neon Medium）直接修正并复验。
  - 独立复核 R1～R6：**Codex 6.1 Terra（Medium）** 逐轮核验并闭环 `R1-01`、`R1-02`、`R2-01`、`R4-01`、`R4-02`、`R5-01`、`R5-02`，最终 R6（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Ad51dc8e5-faaf-412a-9fbd-6583db5b2d75%3Adelegate-task%3At2-10-review-terra-r6`）结论 **通过（0 阻断，0 建议）**。
- **文档核对**：PRD、architecture、ADR-0007、ui-coverage/Stitch、task-plan、test-cases、traceability、exec-2026-12-16-t2-10、user-manual（草稿 §6）、deployment-and-migration（草稿 §5）及状态三件套均**已同步**；AGENTS/workflow、docs/reference、CONTEXT、sdk-guide **无影响**。
- **验证与未执行项**：Win11 `net10.0-windows` 下 `Ai.Tests` **8/8**、`Core.Tests` **86/86**、`Rendering.Tests` **47/47**、`Mcp.Tests` **19/19**、`Desktop.Tests` **169/169**、`Sdk.Net472Tests`（`net472` x64/x86）各 **19/19**、`scripts/check-docs.ps1` **0 issues** 全通过，证据见 [exec-2026-12-16-t2-12.md](../testing/executions/exec-2026-12-16-t2-12.md)。Windows 10/11 交互实窗、真实在线/内网 LLM 服务、有/无 BarTender 本机实测、跨会话 DPAPI、物理打印及独立整体测试（`TC-E2E-01/02`）未执行，保持「待验证（未结项）」。

## 2026-12-16 — T4.2 驱动对齐、渲染提速与 Zebra ZPL RAW 直发通道（方案 A + 方案 B）：实施与 R3 独立复核通过（0 阻断），待 Zebra 300 DPI 实机复验（未结项）

- **范围与确认**：L3 复杂任务，针对用户反馈 Zebra 300 DPI 实机偏上 1–2 mm 且速度慢于 BarTender，用户于 2026-12-16 明确确认按「方案 A + 方案 B」推进（零 UI/XAML 改动，保护并行工作区 T2.12 未提交改动）。
- **模型分工与闭环**：原定由 Codex 6.1 Terra（Medium）拆解与复核，因明确提示额度不足至 20:17，按 [AGENTS.md](../../AGENTS.md#model-roles) 自动降级由 **Gemini 4 Carbon（Medium）** 完成拆解与 R1～R3 独立复核（R1 提出 4 P1 + 2 P2，R2 复验 5 项闭环，R3 终审确认 `[P1-04]` 闭环，结论 **通过 PASS，0 阻断**）；开发实现由主线 **Gemini 4 Neon（Medium）** 完成。
- **验证与证据**：`Core.Tests` **101/101**、`Rendering.Tests` **66/66**（含 `TC-HW-04a`～`04d` 全项）、`Mcp.Tests` **19/19**、`Desktop.Tests` **186/186**、`Sdk.Net472Tests`（`net472` x64 & x86）各 **22/22**（216 图 SHA-256 零漂移）全通过；证据见 [exec-2026-12-16-t4-2.md](../testing/executions/exec-2026-12-16-t4-2.md)。
- **文档同步**：task-plan（`#t4-2`）、test-cases（`TC-HW-04a`～`04e`）、traceability、executions 及状态三件套已同步；UI/PRD/SDK 契约/参考资料无影响。Zebra 300 DPI 实机尺测与连打速度标定（`TC-HW-04` / `TC-HW-04e`）待实机复验，保持「待验证（未结项）」。

## 2026-12-16 — T4.2-d 补充 TSPL/TSPL2 原生指令直发通道与本机打印机设备档案：实施与 Terra R2 独立复核通过，待 Zebra/TSC 实机复验（未结项）

- **范围与确认**：L3 增量扩展，用户明确确认按「范围 1（零 UI/XAML 改动）」补充 TSPL/TSPL2 原生指令直发与 `config.json` 打印机设备档案，现场含 TSC 实机。
- **模型分工与闭环**：**Codex 6.1 Terra（Medium）** 负责拆解与 R1～R2 独立复核（R1 提出 `StartPage` 0 字节回退边界 P1 及跨框架核验 P2；R2 实跑预编译产物核验后结论 **通过 PASS**）；主线 **Gemini 4 Neon（Medium）** 负责实现。
- **验证与证据**：`Core.Tests` **101/101**、`Rendering.Tests` **69/69**（含 `TC-HW-04f`～`04h`）、`Mcp.Tests` **19/19**、`Sdk.Net472Tests`（`net472` x64 & x86）各 **23/23** 全通过；证据见 [exec-2026-12-16-t4-2.md](../testing/executions/exec-2026-12-16-t4-2.md) §6。Zebra 300 DPI 与 TSC 实机验证待补验，保持「待验证（未结项）」。


## 2026-12-17：T2.13（全局数据源管理、导入导出与 4 码版本联动）待开始 → 待验证

- **变化原因**：用户确认 L3 方案（全局数据源库 + 跨机缺失方案 A + 标准 JSON 导入导出 + 4 码版本 `1.6.0.0` 第 2 码绑定 `.albl` Schema 版本），完成 Terra 拆解、Stitch `UI-04` 归档（`screens/117bcd3caf3f406c9e108be6ad2643eb`）、基线文档同步、全分层实现、自动化与 `net472` x64/x86 全量回归及 Terra R1~R6 独立复核闭环（R6 终审 **通过**）。
- **版本与影响范围**：软件/SDK 版本升至 `1.6.0.0`（`.albl` 按需升版至 `v6`，`v7+` fail-closed）；覆盖 `Directory.Build.props`、`AppVersionInfo.cs`、`AutoLabelErrorCode.cs`、`LocalAppConfigService.cs`、`TemplateModels.cs`、`LabelElements.cs`、`GlobalDataSourceStore.cs`、`GlobalDataSourceResolver.cs`、`LabelValidator.cs`、`PrintPipeline.cs`、`SdkModels.cs`、`AutoLabelClient.cs`、`McpLabelToolDispatcher.cs`、`FieldManagementDialog.xaml(.cs)`、`ElementPropertiesDialog.xaml.cs`、`MainWindow.xaml.cs` 及测试与文档。
- **案例与结果**：`Core.Tests` 110/110、`Rendering.Tests` 72/72、`Desktop.Tests` 191/191（R5 整改后 `GlobalDataSourceUiTests` 2/2）、`Mcp.Tests` 19/19、`Ai.Tests` 17/17、`Sdk.Net472Tests` x64 23/23 & x86 23/23 全部通过；证据见 [exec-2026-12-17-t2-13.md](../testing/executions/exec-2026-12-17-t2-13.md)。
- **复核结论与处置**：Codex 6.1 Terra（Medium）R1~R6 独立复核，逐条闭环 R1（运行态全量校验 + `packageKind` 必填）、R2（防导出覆盖当前库路径 + 原始 JSON `dataSources` 数组强检）、R5（全局时间按钮 `CurrentTime` + 双校验后再写盘），R6 结论 **通过**。
- **未执行项及下一步**：待在 Windows 10/11 真实交互桌面实窗与真实两机环境补验 `TC-GDS-08` / `TC-GDS-10` 及物理热敏打印实测后方可结项。


## 2026-12-17：T2.14（画布无上限缩放与文字/条码边距测量标尺）待开始 → 待验证

- **变化原因**：用户确认 L3 推荐方案并授权本次跳过 Stitch（`不走sticth`），完成 Codex 6.1 Terra (Medium) 任务拆解与基线文档同步、主线 Gemini 4 Neon (Medium) 开发实现与全量回归、以及 Terra R1～R3 独立复核闭环（R3 终审 **通过**）。
- **版本与指纹**：`HEAD = 1aa70fc25c17c5394a77aa5f248f321775a186be` + 本地改动；涉及 `MainWindow.xaml`、`MainWindow.xaml.cs`、`MainWindow.MeasurementRulers.cs`、`CanvasMeasurementRulerService.cs`、`CanvasSnapAndEditingTests.cs`、`CanvasUnboundedZoomAndRulerTests.cs`、`prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿 §8）与 [exec-2026-12-17-t2-14.md](../testing/executions/exec-2026-12-17-t2-14.md)（完整 SHA-256 见执行记录 §2）。
- **案例与结果**：`AutoLabel.Desktop.Tests` 全量 **198/198 通过（失败 0、跳过 0）**（含新增 `TC-UI-29`～`TC-UI-34` 及回归 `TC-UI-07/10/11/12/16/16a/16e/16f/16h`、`TC-BC-07`），独立复核 R2 隔离复跑亦 **198/198 通过**。
- **复核结论与处置**：Codex 6.1 Terra (Medium) R1 提出 `[B1]`（测距墨迹吸附依赖标尺开关与选中状态）与 `[B2]`（并行 AI 测试偶发 1 项失败）→ 采纳整改新增独立全画布墨迹吸附缓存并补齐单测，R2 复验 `[B1]`/`[B2]` 通过并提出 `[NB1]`（用户手册两处表述冲突）→ 统一修正手册后 R3 终审 **通过**。
- **未执行项及下一步**：Windows 10/11 高 DPI 交互实窗与独立整体测试 `TC-E2E-01/02` 尚未执行，保持「待验证（未结项）」。


## 2026-12-17：T2.15（顶栏外显新建标签与 BTW 转换入口）待开始 → 待验证

- **变化原因**：用户明确确认 L3 方案 A（仅在 `UI-02` 模板设计模式顶部融合标题栏「文件 ▾」右侧外显「新建」和「BTW 转换」快捷按钮，保留文件菜单完整 5 项与 `UI-01` 日常打印模式只读守卫，1120px 最小宽含 AI 助手时拖拽区 `>= 80px`），完成 Codex 6.1 Terra (Medium) 任务拆解、Stitch `UI-02` 原图同步（`screens/8eba732b89964d79aff9c4f18c74ebee`）、主线 Gemini 4 Neon (Medium) 实现与全量自动化回归，以及 Terra R1～R3 独立复核闭环（R3 终审 **通过**）。
- **版本与指纹**：`HEAD = 1aa70fc25c17c5394a77aa5f248f321775a186be` + 本地改动；涉及 `MainWindow.xaml`、`MainWindow.xaml.cs`、`MergedTitleBarUiTests.cs`、`UI-02-designer.png`、`prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md` 与 [exec-2026-12-17-t2-15.md](../testing/executions/exec-2026-12-17-t2-15.md)（完整 SHA-256 见执行记录）。
- **案例与结果**：`MergedTitleBarUiTests` **10/10 通过**（含 `TC-UI-23` 顺序同步及新增 `TC-UI-35`、`TC-UI-36` 自动化部分），`AutoLabel.Desktop.Tests` 全量 **200/200 通过（失败 0、跳过 0）**。
- **复核结论与处置**：Codex 6.1 Terra (Medium) R1 确认代码实现与守卫无缺陷，提出 `R1-1`（实窗/四档 DPI/整体测试未执行不得标已完成）、`R1-2`（测试证据表述边界）、`R1-3`（PRD 状态同步）→ 已全部采纳整改；R2 核验 `R1-2`/`R1-3` 已闭环并指出三件套尚未回写 `T2.15` → 按顺序回写三件套后，R3 终审结论 **通过**；随后按用户实窗反馈将「BTW 转换」移至「预览 (F5)」右侧并同步 Stitch `UI-02`（`screens/bb53c3f4176d4039a20a277135aa5555`）与文档，经 R4/R5 复核后 R5 结论 **通过**。
- **未执行项及下一步**：Windows 10/11 交互实窗、100%/125%/150%/200% DPI 视觉与命中及独立整体测试 `TC-E2E-01/02` 尚未执行，保持「待验证（未结项）」。


## 2026-12-17 — T2.16 形状与任意方向分隔线拖拽绘制实现及 Terra R8 独立复核通过：待验证（自动化全通过，实窗与实机待补验）

- **范围与授权**：L3，用户 2026-12-17 确认实施方案并授权复用现有设计系统跳过 Stitch 出图；基线 HEAD `1aa70fc`，保护并行未提交改动；拆解与独立复核由 Codex 6.1 Terra (Medium) 负责，实现由主线 Gemini 4 Neon (Medium) 负责。
- **验证与复核**：全解决方案自动化回归通过（Core 113/113、Rendering 75/75、Desktop 205/205、MCP 30/30、AI 17/17、`AutoLabel.Sdk.Net472Tests` x64 23/23 & x86 23/23）；经 Terra R1~R8 逐项闭环全部 6 项复核意见（原生 ZPL 横竖线居中、离网固定端不漂移、追溯状态同步、`Orientation` 同步 `IsHorizontal`、`"999"` 枚举校验、拖出再移回 `<4px` 回退、鼠标捕获释放重入顺序），R8 终审结论 **通过**。证据：[exec-2026-12-17-t2-16.md](../testing/executions/exec-2026-12-17-t2-16.md)。
- **文档同步**：PRD、architecture、ui-coverage（含跳过 Stitch 授权）、task-plan、test-cases、traceability、user-manual（草稿）、sdk-guide（草稿）、deployment-and-migration（草稿）、executions、status-now/task-status/changelog 均已同步；AGENTS/workflow、CONTEXT、reference 无影响。
- **交接四要素**：① 做到哪一步：全链路代码实现、自动化回归与 Terra R8 独立复核通过；② 证据在哪：[exec-2026-12-17-t2-16.md](../testing/executions/exec-2026-12-17-t2-16.md)；③ 下一步唯一动作：在 Win10/11 高 DPI 实窗、真实 GDI/TSPL/ZPL 物理打印机、旧版软件拒绝 v7 与独立整体 `TC-E2E-01/02` 补验；④ 阻塞与恢复条件：当前本地无实体热敏机与多系统实窗环境，具备实机环境后补验。


## 2026-12-17：T2.17（桌面端 UI 工业冷灰分层配色·方案 A）待开始 → 待验证

- **变化原因**：响应用户“UI 整体太白”反馈并明确选定**方案 A（工业冷灰分层，L2 标准）**，完成 Stitch 统一设计系统 `assets/d1383cc39e114a84b304d636321230ab` 与 `UI-01`/`UI-02` 同步原图更新、主线 Gemini 4 Neon (Medium) 主题画刷与主窗体/10 弹窗配色重构、`AutoLabel.Desktop.Tests` 207/207 回归通过及 Codex 6.1 Terra (Medium) R1～R4 独立复核闭环（R4 终审 **通过**）。
- **版本与影响范围**：基线 `HEAD = 1aa70fc25c17c5394a77aa5f248f321775a186be` + 本地改动（保护 T2.13～T2.16 未提交改动）；涉及 `Themes/FluentLight.xaml`、`MainWindow.xaml(.cs)`、`MainWindow.AiAssistant.cs`、全部 10 个 `Views/*.xaml` 弹窗、`IndustrialCoolGrayThemeTests.cs`、`MergedTitleBarUiTests.cs`、`UI-01-daily-print.png`、`UI-02-designer.png`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md` 与 [exec-2026-12-17-t2-17.md](../testing/executions/exec-2026-12-17-t2-17.md)。
- **案例与结果**：`AutoLabel.Desktop.Tests` **207/207 通过（失败 0、跳过 0）**，含新增 `TC-UI-37`（自动化通过）与 `TC-UI-38`（自动化通过；Win10/11 高 DPI 实窗待补验）。
- **复核结论与处置**：Codex 6.1 Terra (Medium) R1 指出 4 个弹窗顶底栏残留纯白/旧边框、`TC-UI-38` 覆盖不足与 `traceability.md` 状态未同步；R2/R3 进一步补强标签页切换互换、日常只读拦截、零残留 `#DDE2E8` 与顶层/嵌套结构条必填属性断言；逐条整改复验后 R4 终审结论 **通过**。
- **交接四要素**：① 做到哪一步：Stitch 设计系统与 `UI-01`/`UI-02` 原图同步、WPF 工业冷灰分层实现、207/207 自动化回归与 Terra R4 独立复核通过；② 证据在哪：[exec-2026-12-17-t2-17.md](../testing/executions/exec-2026-12-17-t2-17.md)；③ 下一步唯一动作：在 Win10/11 及 100%/125%/150%/200% DPI 实窗核对整体视觉观感与独立整体 `TC-E2E-01/02`；④ 阻塞与恢复条件：当前无多系统交互实窗人工观感验收环境，实窗核验通过后即可结项。


## 2026-12-18：T2.18（主窗口拖放 `.albl` 模板自动打开）待开始 → 待验证

- **变化原因**：响应用户需求「支持 albl 文件往程序里面拖放自动打开功能」（L2 标准，单模块 `AutoLabel.Desktop` 交互增强），完成 Codex 6.1 Terra (Medium) 任务拆解、主线 Gemini 4 Neon (Medium) 实现与自动化回归，以及 Terra R1～R3 独立复核闭环（R3 终审 **通过**）。
- **版本与指纹**：基线 `HEAD = 1aa70fc` + 本地改动（保护 T2.13～T2.17 未提交改动）；涉及 `TemplateFileDropService.cs`、`MainWindow.xaml`、`MainWindow.xaml.cs`、`MainWindow.AiAssistant.cs`、`TemplateFileDropTests.cs`、`prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）与 [exec-2026-12-18-t2-18.md](../testing/executions/exec-2026-12-18-t2-18.md)（完整 SHA-256 见执行记录）。
- **案例与结果**：专项 `TemplateFileDropTests` **7/7 通过**（覆盖 `TC-FILE-15`～`TC-FILE-19`、真实 WPF 路由与非法路径筛除），`AutoLabel.Desktop.Tests` 全量 **214/214 通过（失败 0、跳过 0）**，`AutoLabel.Core.Tests` 全量 **113/113 通过（失败 0、跳过 0）**。
- **复核结论与处置**：Codex 6.1 Terra (Medium) R1 指出 `F-01`（缺少真实 WPF 拖放事件路由测试）、`F-02`（非法路径字符未被筛除）、`F-03`（追溯状态未同步）→ 全部采纳整改；R2 复现专项 7/7 通过并发现 `R2-F-01`（`Path.GetFullPath` 折叠 `..` 前可能消除非法目录段如 `bad|segment\..\valid.albl`）→ 采纳并在 `GetFullPath` 前校验原始路径各段及补反例；R3 独立核验哈希与复跑 7/7 通过，终审结论 **通过**。
- **交接四要素**：① 做到哪一步：主窗口拖放自动打开实现、全量自动化回归与 Terra R3 独立复核通过；② 证据在哪：[exec-2026-12-18-t2-18.md](../testing/executions/exec-2026-12-18-t2-18.md)；③ 下一步唯一动作：在 Win10/11 资源管理器实窗补验单/多 `.albl`、混合文件与 AI 面板拖放，以及独立整体 `TC-E2E-01/02`；④ 阻塞与恢复条件：当前无多系统交互桌面资源管理器人工拖放实窗环境，具备环境补验通过后即可结项。


## 2026-12-18：T2.5-P2（纸张与底纸四边距及总纸张尺寸联动）待开始 → 待验证

- **变化原因**：响应用户对照 BarTender `82×53 mm` 纸张 / `80×50 mm` 模板（上下 `1.5 mm`、左右 `1.0 mm` 底纸边距）后明确确认按产品级方案落地（L3 复杂任务），完成 Stitch `UI-03` 原图归档、Codex 6.1 Terra (Medium) 拆解、主线 Gemini 4 Neon (Medium) 全链路实现（`.albl` Schema v8 + `1.8.0.0` + 渲染/ZPL/TSPL/GDI/SDK/桌面 UI-03）及 Terra R1～R7 独立复核闭环（**R7 终审软件侧通过**）。
- **验证与复核**：`Core.Tests` **113/113**、`Rendering.Tests` **77/77**（含 R4/R5/R6 单列/多列 203 DPI 边缘取整与 ZPL `^PW` 一致性回归）、`Desktop.Tests` **216/216**（含 `PageMarginsUiTests` 2/2）、`Sdk.Net472Tests` x64 & x86 各 **24/24**（216 图 SHA-256 `1EF8C7EDBA188D44D08E047DE771E45C780EC3550B85412DB54ACC83581D0E50` 零漂移）。Terra R1/R2 闭环 `1.8.0.0` 版本联动与测试断言；R4/R5/R6 闭环单列/多列取整防 1px 裁切并抽离 `SkiaLabelRenderer.ComputeRowPixelSize` 统一 `RenderRow` 与 ZPL `^PW`/`^LL`；R7 终审结论 **通过（软件侧）**。证据：[exec-2026-12-18-t2-5-p2.md](../testing/executions/exec-2026-12-18-t2-5-p2.md)。
- **交接四要素**：① 做到哪一步：全链路实现、Stitch `UI-03` 归档、全量自动化回归与 Terra R7 软件侧终审通过；② 证据在哪：[exec-2026-12-18-t2-5-p2.md](../testing/executions/exec-2026-12-18-t2-5-p2.md)；③ 下一步唯一动作：用户在 Zebra ZT410 (300 dpi) 实机对 `sample_ES3DB_80x50.albl` 配置上/下 `1.5 mm`、左/右 `1.0 mm` 边距并对照 BarTender 样张尺测验收；④ 阻塞与恢复条件：需真实 Zebra ZT410 打印机实打确认。


## 2026-12-18：T2.19（状态栏右下角版本号显示与关于弹窗恢复·方案 B）待开始 → 待验证

- **变化原因**：响应用户需求「右下角增加版本号显示」并明确选定**方案 B（恢复原 `AboutVersionDialog` 弹窗，放到右下角，L3 复杂）**，完成 Codex 6.1 Terra (Medium) 任务拆解、Stitch `UI-11` 原图生成归档、主线 Gemini 4 Neon (Medium) 实现与自动化回归，以及 Terra R1～R2 独立复核闭环（R2 终审 **通过**）。
- **版本与指纹**：基线 `HEAD = 1aa70fc` + 本地改动（保护 T2.13～T2.18 未提交改动）；涉及 `MainWindow.xaml`、`MainWindow.xaml.cs`、`Views/AboutVersionDialog.xaml(.cs)`、`CanvasSnapAndEditingTests.cs`、`IndustrialCoolGrayThemeTests.cs`、`UI-11-about-version.png`、`prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）与 [exec-2026-12-18-t2-19.md](../testing/executions/exec-2026-12-18-t2-19.md)（完整 SHA-256 见执行记录）。
- **案例与结果**：`AutoLabel.Desktop.Tests` 全量 **225/225 通过（失败 0、跳过 0）**（覆盖 `TC-UI-01b`、`TC-UI-37/38`、`TC-UI-39`、`TC-UI-40`、`TC-UI-01a/02a/23`），`AutoLabel.Core.Tests` 全量 **113/113 通过（失败 0、跳过 0）**（覆盖 `TC-GDS-09`、`TC-DRAW-05`）。
- **复核结论与处置**：Codex 6.1 Terra (Medium) R1 指出 `R1-01`（阻断：版本入口弹窗打开行为未被自动化验证）与 `R1-02`（非阻断：`TC-GDS-09` 追溯状态和 `T2.19` 关联未同步）→ 全部采纳整改（新增 `ShowAboutVersionDialogOverride` 钩子并在 `TC_UI_40` 中补充双模式点击实际构造弹窗、核对预期 `Owner`/`CenterOwner` 与版本字段绑定断言，并同步 `traceability.md` 与执行记录）；复验 225/225 通过后 R2 终审结论 **通过（0 阻断）**。
- **交接四要素**：① 做到哪一步：Stitch `UI-11` 原图归档、底栏右下角版本入口与工业冷灰配色关于弹窗恢复、全量自动化回归与 Terra R2 独立复核通过；② 证据在哪：[exec-2026-12-18-t2-19.md](../testing/executions/exec-2026-12-18-t2-19.md)；③ 下一步唯一动作：在 Win10/11 1120px 最小窗宽与 100%/125%/150%/200% DPI 实窗补验底栏版本按钮命中、关于弹窗居中与系统剪贴板复制，以及独立整体 `TC-E2E-01/02`；④ 阻塞与恢复条件：当前无多系统交互桌面与四档 DPI 实窗验收环境，具备环境补验通过后即可结项。


## 2026-12-18：T2.20-P1 页面布局与间距动态标尺对齐 BarTender（一期，方案 B）自动化验证与 Terra R5 独立复核通过（待实窗补验）

- **状态与边界**：L3 复杂（用户 2026-12-18 明确确认**方案 B**，并指定 `UI-03` 保持现有「左设置单页卡片 + 右实时预览」双栏结构，不拆分为左侧 Tab）。主线程 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/f6ecf237-71f3-47da-9bf9-455cee8d90e9`，基线 HEAD `1aa70fc`。一期零 `.albl` schema 升版（保持 v8）。
- **设计、实现与验证**：① 通过 Stitch 项目 `projects/958565078278369753`（设计系统 `assets/d1383cc39e114a84b304d636321230ab`）生成并归档 `UI-03` 原图 `screens/b0c50cd502ce4cd0b8ec66d62011bb21`（[UI-03-page-setup.png](../design/ui/UI-03-page-setup.png)）；② 在 `LocalAppConfigService` 新增 `LabelMediaPreset` 及本机自定义耗材预设读写/校验/删除与内置保护（仅存 `config.json`，不写入 `.albl`）；③ 在 `PageSetupService` 新增正反算（先舍入 6 位后校验）、对称边距判定及 `BuildRulerDescriptor`；④ 在 `PageSetupDialog.xaml(.cs)` 升级单页 5 卡片 + 右侧连续卷纸预览与 12 项焦点联动动态标尺（含 `0 mm` 可视、单列列间距禁用保留原值、对称边距联动、纸张/模板双向联动防递归、非阻塞黄色驱动警示）；⑤ 自动化回归 `AutoLabel.Desktop.Tests` **225/225**（其中页面设置定向 **35/35**）、`AutoLabel.Core.Tests` **113/113**、`AutoLabel.Rendering.Tests` **77/77** 全通过；⑥ 经 Codex 6.1 Terra (Medium) 拆解（`t2-20-decompose-terra-01`）与 R1～R5 独立复核（`t2-20-p1-review-terra-r5`），**R5 终审结论：通过**。
- **交接四要素**：① 做到哪一步：T2.20-P1 一期 Stitch 设计、服务与弹窗实现、415 项自动化回归、Terra R5 独立复核与文档同步全部完成；② 证据在哪：[exec-2026-12-18-t2-20-p1.md](../testing/executions/exec-2026-12-18-t2-20-p1.md)；③ 下一步唯一动作：在 Win10/11 与四档 DPI 实窗补验 `TC-UI-48/49`、`TC-E2E-01/02` 与物理实打，并按方案 B 排期推进二期 `T2.20-P2`（多行 `Rows`、页面方向、标签形状、打印顺序与 `.btw` 迁移）；④ 阻塞与恢复条件：当前无 Win10/11 交互实窗及实机打印验收环境，具备环境补验后即可结项。


## 2026-12-18：T2.19 后续微调（去掉版本号 `v` 前缀且大版本从 `0` 开始）待验证 → 待验证

- **变化原因**：响应用户指令「版本号里面去掉V吧 大版本从0 开始」，将 `Directory.Build.props` `<VersionPrefix>` 调整为 `0.8.0.0`（保留第 2 码与 `MaxSupportedSchemaVersion=8` 联动），去掉 `AppVersionInfo.ShortTag`、剪贴板组件版本及 `AboutVersionDialog`/`MainWindow` 界面展示中的软件版本 `v` 前缀（保留 `.albl Schema v8` 格式标识）。
- **验证与复核**：`AutoLabel.Core.Tests` **113/113 通过**、`AutoLabel.Desktop.Tests` **225/225 通过**（0 失败，0 跳过）；经 Codex 6.1 Terra (Medium) R3 指出执行记录第 3 节与 `TC-PAGE-01` 版本号残留并逐项修正后，R4 终审 **通过（0 阻断）**。证据：[exec-2026-12-18-t2-19.md](../testing/executions/exec-2026-12-18-t2-19.md)。
- **交接四要素**：① 做到哪一步：去 `v` 前缀与大版本 `0` 起算实现、回归与 Terra R4 独立复核通过；② 证据在哪：[exec-2026-12-18-t2-19.md](../testing/executions/exec-2026-12-18-t2-19.md)；③ 下一步唯一动作：Win10/11 1120px 与四档 DPI 实窗补验底栏版本号 `0.8.0.0` 命中、关于弹窗居中/剪贴板及独立整体 `TC-E2E-01/02`；④ 阻塞与恢复条件：当前无多系统交互实窗环境，具备环境补验后结项。


## 2026-12-18：T2.20-P2 页面布局二期（多行、方向、形状、打印顺序、迁移与 Schema v9 / `0.9.0.0`）自动化验证与 Terra R2 独立复核通过（待实窗与实机补验）

- **状态与边界**：L3 复杂（延续用户确认的方案 B 与「保持现有左设置单页卡片 + 右实时预览」结构）。主线程 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/f6ecf237-71f3-47da-9bf9-455cee8d90e9`，遵循 `REQ-VER-01` 升级 `Directory.Build.props` 至 **`0.9.0.0`**，`.albl` 按需升版至 **Schema `v9`**。
- **设计、实现与验证**：① 通过 Stitch 归档二期 `UI-03` 原图 `screens/766bc32c059047ca9da1fd42fc008c6d`（[UI-03-page-setup.png](../design/ui/UI-03-page-setup.png)）；② `PageSetup` 新增 `Rows`、`Orientation`、`LabelShape`、`CornerRadiusMm`、`PrintOrder` 及 `SlotsPerPageLong`（上限 `MaxSlotsPerPage = 10000`）、`EffectivePaperWidthMm/HeightMm`、`ComputeSlotGridPosition`，加载器校验版本一致与非法值 fail-closed，校验器新增圆角矩形/椭圆保守越界校验；③ `SkiaLabelRenderer`、`PrintPipeline`、ZPL、TSPL（区分单行/多行 GAP）、GDI 与 SDK 统一适配多行整页、8 种打印顺序与 `Landscape` 整页顺时针 90° 单次旋转；④ `BtwXmlMigrationAnalyzer` 支持只读提取多行/多列/四边距/行列间距/方向/形状，缺失项标记 `PageLayoutDefaulted`；⑤ `PageSetupDialog` 与 `MainWindow` 同步支持多行网格、填充序号、形状轮廓与焦点标尺；⑥ 自动化验证 `Core.Tests` **113/113**、`Rendering.Tests` **84/84**（含 `TC-PAGE-03`～`09`）、页面设置定向 `Desktop.Tests` **38/38**（含 `TC-UI-50`～`52`）、`Sdk.Net472Tests` x64 **24/24** 与 `McpDiagonalLineContractTests` 全部通过；⑦ 经 Codex 6.1 Terra (Medium) 二期拆解（`t2-20-p2-decompose-terra-01`）与 R1～R2 独立复核（`t2-20-p2-review-terra-r2`），**R2 终审结论：通过**。
- **交接四要素**：① 做到哪一步：T2.20 方案 B 一期（P1）与二期（P2）设计、全链路实现、自动化回归、Terra 独立复核与文档同步全部完成；② 证据在哪：[exec-2026-12-18-t2-20-p2.md](../testing/executions/exec-2026-12-18-t2-20-p2.md) 与 [exec-2026-12-18-t2-20-p1.md](../testing/executions/exec-2026-12-18-t2-20-p1.md)；③ 下一步唯一动作：在 Win10/11 四档 DPI 实窗补验 `TC-UI-48/49/53`、物理打印机实打多行与 `Landscape` 90° 对齐、旧版二进制打开 v9、net472 x86 及独立整体 `TC-E2E-01/02`；④ 阻塞与恢复条件：当前无多系统交互实窗及物理打印机验收环境，具备环境补验通过后即可结项。


## 2026-12-18：T2.5-P2 增量修正（方案 A：ZPL/TSPL 热敏直发底纸边距语义对齐 BarTender PRN）待验证 → 待验证

- **变化原因**：Zebra ZT410 (300 dpi) 实打 `ES3DB_80x50_2.prn` 对照 BarTender `H00001_1.btw_1.prn`（纸张 `82×53` + `L1/R1/T1.5/B1.5` 边距下 ZPL 起点仍为 `^FO8,176` 即 `0.67 mm < 1.0 mm`）证实 BarTender 热敏直发不把底纸边距叠加进 `^FO` 平移；用户明确确认「按方案 A」修正（L2 标准）。
- **实现与复核**：① `SkiaLabelRenderer.cs` 新增 `RenderOptions.ApplyPageMargins`（默认 `true` 保持 GDI 驱动与既有调用零回归）及 `ComputeRowPixelSize(page, dpi, includePageMargins)` 重载；② `ZplCommandGenerator.cs` 与 `TsplCommandGenerator.cs` 在热敏直发路径置 `ApplyPageMargins = false`，`^PW` / `SIZE` 按有效标签排布尺寸（Landscape 互换）下发，整体偏移完全由 `CalibrationOffset` 控制；③ 响应 Codex 6.1 Terra (Medium) R1 复核指出的负偏移边界问题，`GenerateJob` 负偏移自动转交 `GenerateFullFidelityJob`，混合原生条码原点 `< 0` 自动回退统一 1bpp 光栅防止截零错位，并补齐回归测试；④ 经 Terra R2 独立复核（`t2-5-p2-plan-a-review-terra-r2`）**通过（PASS）**，独立复跑 `AutoLabel.Rendering.Tests` **85/85**、`AutoLabel.Sdk.Net472Tests` **x64 24/24、x86 24/24**（`Core.Tests` **113/113**）。证据：[exec-2026-12-18-t2-5-p2.md](../testing/executions/exec-2026-12-18-t2-5-p2.md)。
- **交接四要素**：① 做到哪一步：方案 A 代码修改、负偏移边界闭环、自动化回归与 Terra R2 独立复核通过；② 证据在哪：[exec-2026-12-18-t2-5-p2.md](../testing/executions/exec-2026-12-18-t2-5-p2.md)；③ 下一步唯一动作：关闭运行中的 `AutoLabel.Desktop` 进程重编 Release 产物，在 Zebra ZT410 (300 dpi) 实机复验 `sample_ES3DB_80x50.albl` 对齐；④ 阻塞与恢复条件：需关闭锁定的桌面进程并实机出纸验收。


## 2026-12-18：T2.5-P2 硬件物理偏移补偿根治（ZPL RAW 读取 `PHYSICALOFFSETX/Y`）待验证 → 待验证

- **变化原因**：实机自检页（`LEFT POSITION=+0000`、`LABEL TOP=+000`、`12/MM FULL`）与打印站 `GetDeviceCaps` 实测（`DPI=304x304`、`PHYSICALOFFSET=36, 0`）联合证实 BarTender ZPL `^FO8` / `^FO643` 来自 `X_template + MarginLeft(12) - PHYSICALOFFSETX(36) = X_template - 24 dots`；用户确认按根治方案落地（L2 标准）。
- **实现与复核**：由 **Gemini 4 Neon（Medium）** 实现驱动硬件物理偏移读取/透传、非实测/`Generic / Text Only` 清零、Portrait/Landscape 打印头坐标系后置补偿、零边距 82mm 驱动纸张对称底纸自动推算，并闭环 **Codex 6.1 Terra（Medium）** R1/R2 提出的正向 X/Y 补偿画布与 `^PW`/`^LL` 扩展防裁切；Terra **R7 终审结论：PASS（软件侧）**，8 文件 SHA-256 核对一致，独立串行实跑 `AutoLabel.Rendering.Tests` **90/90**、`AutoLabel.Core.Tests` **113/113**、`AutoLabel.Sdk.Net472Tests` **x64 24/24、x86 24/24**，`AutoLabel.Desktop` Release **0 警告 0 错误**。证据：[exec-2026-12-18-t2-5-p2.md](../testing/executions/exec-2026-12-18-t2-5-p2.md)。
- **交接四要素**：① 做到哪一步：硬件物理偏移补偿实现、Terra R7 终审通过、Release 编译与文档同步全部完成；② 证据在哪：[exec-2026-12-18-t2-5-p2.md](../testing/executions/exec-2026-12-18-t2-5-p2.md)；③ 下一步唯一动作：用户在 Zebra ZT410 (300 dpi) 实机运行最新 Release `AutoLabel.Desktop.exe` 验证零手工偏移下左右/上下居中对齐；④ 阻塞与恢复条件：需物理打印机实打验收后结项。


## 2026-12-18：T2.5-P2 R8 增量修复（移除 `104 mm` 默认纸宽对称推算误右偏）待验证 → 待验证

- **变化原因**：实机抓包 `ES3DB_80x50_5.prn`（`^PW1065`、`^FO136,35`）发现 ZT410 驱动默认纸张宽为 `104 mm`，零边距时的对称推算 `(DriverPaperWidthMm - gridWidthMm)/2` 误加 `+12 mm (+144 dots)` 导致右偏 `+9 mm`。
- **修复与复核**：移除 `ZplCommandGenerator.ComputeHardwareOriginShiftDots` 中对称底纸推算分支（始终仅按显式底纸左边距减 `DriverPhysicalOffsetXDots`），更新 `PageMarginsAndPaperAlignmentTests.cs` 覆盖 `104 mm` 满宽纸张回归并重编 Release（0 警告 0 错误）；**Codex 6.1 Terra（Medium）R8 独立复核结论：PASS（软件侧）**（`t2-5-p2-physoffset-review-terra-r8`，独立实跑 Rendering **90/90**、net472 SDK **x64/x86 各 24/24**）。证据：[exec-2026-12-18-t2-5-p2.md](../testing/executions/exec-2026-12-18-t2-5-p2.md)。
- **交接四要素**：① 做到哪一步：`104 mm` 满宽误推算修复、Terra R8 复核通过与 Release 重编完成；② 证据在哪：[exec-2026-12-18-t2-5-p2.md](../testing/executions/exec-2026-12-18-t2-5-p2.md)；③ 下一步唯一动作：用户在 Zebra ZT410 (300 dpi) 实机运行最新 Release，配置模板 `80×50` + 边距 `L1/R1/T1.5/B1.5`（偏移 `0,0`）验收对齐；④ 阻塞与恢复条件：需物理实打验收后结项。

## 2026-12-18 T2.5-P2 上边距 P0 启动

用户确认「先按P0实施」。L3 涉及既有模板打印保真。仅改纵向单排 ZPL 和对应测试。同步 REQ-DES-01、任务计划、TC-PAGE-02（REQ-VAL-01、REQ-ACC-01）、追溯、手册待验说明、执行及状态记录。无流程、参考资料、术语、架构决策、界面设计、SDK 契约、部署或迁移变化。保留 R8 及工作区已有改动。

T2.5-P2 P0 已登记 TC-PAGE-02 和手册草稿。Neon 开发 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A6548adc9-e0f9-4c5d-8fed-94ad06f8928b%3Adelegate-task%3A1be837bc-e233-4ba6-84d6-ab0124641913` 限 ZPL 生成器和边距回归测试。

T2.5-P2 P0 开发回归 91/91，桌面 Release 已编，进入独立复核。实机留白与扫码待验。见[执行记录](../testing/executions/exec-2026-12-18-t2-5-p2.md)。

2026-12-18 T2.5-P2 P0 Terra 独立复验通过，无整改。Rendering 91/91，net472 x64、x86 各 24/24。下一步在 ZT410 实测 TC-PAGE-02，未结项。[执行记录](../testing/executions/exec-2026-12-18-t2-5-p2.md)

T2.5-P2 P0 实机位置未通过，保留软件复验记录。[新抓包分析](../testing/executions/exec-2026-12-18-t2-5-p2.md)显示 Y 未变，待核对实际打印模板与版本。

## 2026-12-18 T2.5-P2 继续 P1–P3，取消 P4

用户明确选定 P1–P3，L3 涉及打印输出和预览。P1 核对 90°、非对称边距及多行多列，P2 统一页面几何并保留各后端设备适配，P3 以 Stitch 设计完善预览和不可打印区提示。不新增按打印机保存偏移。核对 REQ-DES-01、REQ-ACC-01、TC-PAGE-02/03/06/07、UI-03/05，预计同步 PRD、架构、计划、案例、追溯、设计覆盖、执行、用户手册和治理记录。流程、参考、术语、SDK 契约、部署迁移暂不变。Terra Medium 拆解 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Abfe89502-9ce0-405a-b1d9-9478a7a7aa58%3Adelegate-task%3A2245d8e7-a574-4e9a-9b9e-7c81027f9388`。

T2.5-P2 P1 由 Gemini 4 Neon Medium 开发 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Abfe89502-9ce0-405a-b1d9-9478a7a7aa58%3Adelegate-task%3A22f3fbd1-267b-4e13-a909-cb32f3df6b70`，仅修改 PageLayoutP2PipelineAndMigrationTests.cs，初始 SHA-256 AE96B31F4E6A1478969DA2C8763BB90E4F8A381138451D6A605B19626C1179E1。P3 Stitch 依赖只读核验 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Abfe89502-9ce0-405a-b1d9-9478a7a7aa58%3Adelegate-task%3A16e715c0-899b-4f6c-be74-2a8a29b3fa60`。


## 2026-12-18 T2.21 方向键精准微调与焦点路由优化

- **状态变化**：`待开始 → 进行中 → 已实现 → 待复核 → 需整改 → 待复核 → 待验证`（L2 标准任务；Terra 拆解后主线 Neon 实现，R1 因 Terra 额度不足按约定降级由 Gemini 4 Carbon Medium 复核提出 4 项意见，整改复验后 R2 结论 **通过**；因实窗 `TC-UI-56` 与独立整体 `TC-E2E-01/02` 未执行，状态记为 `待验证`）。
- **版本与指纹**：基线 HEAD `1aa70fc`，产品版本 `0.9.0.0`（`.albl Schema v9` 未变更）；修改文件 SHA-256 见 [exec-2026-12-18-t2-21.md](../testing/executions/exec-2026-12-18-t2-21.md)。
- **影响范围**：`REQ-DES-03`、`REQ-AUTH-01`、`REQ-AUTH-02` / `UI-02`、`UI-01` / `src/AutoLabel.Desktop/MainWindow.xaml`、`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`。
- **案例与结果**：`TC-UI-54`、`TC-UI-55` 自动化 **通过**（定向 2/2，全量 Release `AutoLabel.Desktop.Tests` **239/239 通过**，0 失败 0 跳过）；`TC-UI-56` 与 `TC-E2E-01/02` 待实窗/整体补验。
- **复核结论与处置**：拆解由 Codex 6.1 Terra (Medium) 完成（`t2-21-decompose-terra-01`）；R1 委派 Terra 额度不足（`usage limit until 6:35 PM`）按约定降级由 Gemini 4 Carbon (Medium) 执行（`t2-21-review-carbon-r1` 提 `R1-01`～`R1-04` 4 项意见，全部采纳整改并复验）；R2 复验（`t2-21-review-carbon-r2`）**通过**，问题清单为无。
- **文档核对**：`prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`exec-2026-12-18-t2-21.md` 及状态三件套已同步；`AGENTS/workflow`、`docs/reference/`、`CONTEXT`、`architecture/ADR`、`sdk-guide`、`deployment-and-migration` 无影响。
- **交接四要素**：① 做到哪一步：开发、R1 整改、自动化 239/239 回归、R2 独立复验通过与文档同步完成；② 证据在哪：[exec-2026-12-18-t2-21.md](../testing/executions/exec-2026-12-18-t2-21.md)；③ 下一步唯一动作：在 Windows 10/11 多档 DPI 实窗补验 `TC-UI-56` 及独立整体 `TC-E2E-01/02`；④ 阻塞与恢复条件：需真实交互桌面实窗与整体测试环境补验后方可标记已完成。


## 2026-12-18：T2.5-P2 P1–P3（非对称横向三通道回归、共享页面几何 `PageLayoutGeometry` 与 `UI-05`/`UI-03` 不可打印区风险提示；P4 取消）进行中 → 待验证

- **变化原因与用户确认**：用户确认「p1-P3 继续 P4 取消」，并明确两项 P3 规则（进入可靠设备不可打印区时高亮风险并提示、允许继续打印且预览不推进流水号；无可靠可打印区时只显示纸张与标签边界、不额外提示）。
- **设计、实现与独立复核闭环**：
  - Stitch 设计：在项目 `projects/958565078278369753`（设计系统 `assets/d1383cc39e114a84b304d636321230ab`）同步归档 `UI-05`（`screens/510c1330a99346d4a141ec28d897de6a` → `UI-05-serial-preview.png`）与 `UI-03`（`screens/b7aa153c687844cd88251d52e23dab33` → `UI-03-page-setup.png`）并更新 `ui-coverage.md`。
  - 拆解与实现：**Codex 6.1 Terra（Medium）** 完成 P1–P3 拆解；**Gemini 4 Neon（Medium）** 完成 P1（`TC-PAGE-07` 横向 90°/四边异值/`2×3`/校准/驱动偏移/末页空槽三通道实像素回归）、P2（`AutoLabel.Core.Models.PageLayoutGeometry` 共享几何与不可打印区评估层及 Rendering/ZPL/TSPL/GDI/SDK 复用，`TC-PAGE-10`）与 P3（`UI-05`/`UI-03`/`MainWindow` 预览与非阻塞风险提示，`TC-UI-57`）。
  - 独立复核（Terra 限额至 18:35 依规降级由 **Gemini 4 Carbon Medium** 执行）：R1（`t2-5-p2-p1p2p3-review-carbon-r1`）发现 3 项问题（P1-1 `UI-03` 横向 90° 风险叠层方向映射、P1-2 `MainWindow`/`PageSetupDialog` 驱动查询异常捕获、P2-1 `SerialPreviewWindow` `SKPathEffect` 显式释放）→ 全部整改并补齐测试后，R2（`t2-5-p2-p1p2p3-review-carbon-r2`）终审结论 **PASS（软件侧通过）**，14 文件 SHA-256 零漂移。
- **验证与文档核对**：`Core.Tests` **115/115**、`Rendering.Tests` **104/104**、`Desktop.Tests` 全量 **242/242**（R2 整改后定向 `SerialPreviewWindowTests` / `PageSetupLayoutAndRulerTests` / `PageMarginsUiTests` **22/22**）、`Sdk.Net472Tests` **x64/x86 各 24/24**、`AutoLabel.Desktop` Release **0 警告 0 错误**。已同步 `prd.md`、`architecture.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`exec-2026-12-18-t2-5-p2.md` 及治理三件套；`AGENTS/workflow`、`docs/reference/`、`CONTEXT`、`sdk-guide`、`deployment-and-migration` 无影响。
- **交接四要素**：① 做到哪一步：P1–P3 全部实现、Stitch `UI-05`/`UI-03` 归档、全套自动化回归、Carbon R2 独立复核通过、Release 编译与文档同步完成（P4 已取消）；② 证据在哪：[exec-2026-12-18-t2-5-p2.md](../testing/executions/exec-2026-12-18-t2-5-p2.md)；③ 下一步唯一动作：在 Win10/11 多档 DPI 实窗补验 `TC-UI-58`，在 Zebra ZT410 / TSC 实机补验精确尺测与扫码（`TC-PAGE-02`/`TC-PAGE-07`/`TC-HW-04`），并执行独立整体 `TC-E2E-01/02`；④ 阻塞与恢复条件：需真实 Win10/11 交互实窗与物理热敏机环境补验后方可标记已完成。


## 2026-12-18 T2.22 文本属性 P0 对标 BarTender（Schema v10 / `0.10.0.0`）

- **状态变化**：`待开始 → 进行中 → 已实现 → 待复核 → 需整改 → 待复核 → 待验证`（L3 复杂任务，方案由用户明确确认；因 Codex 6.1 Terra 明确报 usage limit 额度不足，按 `AGENTS.md` 预授权降级由 **Gemini 4 Carbon Medium** 完成拆解与 R1/R2 独立复核；主线 **Gemini 4 Neon Medium** 完成开发与 R1 全部 5 项阻断+2 项建议整改，R2 终审 **通过**；因实窗 `TC-TXT-09`、物理实打 `TC-TXT-10`、旧版二进制拒绝 `v10` 及 `TC-E2E-01/02` 未执行，状态记为 `待验证`）。
- **版本与指纹**：基线 HEAD `1aa70fc`，产品与 SDK 版本 `0.10.0.0`（`.albl` Schema 按需升版 `v10`，`MaxSupportedSchemaVersion = 10`）；Stitch `UI-08` 文本属性页原图归档为 [UI-08-text-properties.png](../design/ui/UI-08-text-properties.png)（`screens/c1095e16a3cd414c9de9b2a8b825fe19`）。
- **影响范围**：`REQ-DES-02/03`、`REQ-VAL-02/03`、`REQ-FILE-01/04`、`REQ-VER-01`、`REQ-ACC-01`、`REQ-SDK-01/05`、`REQ-MCP-01/02`、`REQ-AI-02` / `UI-08`、`UI-02`、`UI-06`、`UI-01`、`UI-11` / `Directory.Build.props`、`AutoLabel.Core`、`AutoLabel.Rendering`、`AutoLabel.Printing`、`AutoLabel.Sdk`、`AutoLabel.Desktop`、`AutoLabel.Mcp`、`AutoLabel.Ai` 及 6 套测试项目。
- **案例与结果**：`TC-TXT-01`~`TC-TXT-08` 自动化全部 **通过**（`Core.Tests` **116/116**、`Rendering.Tests` **106/106**、`Desktop.Tests` **242/242**、`Mcp.Tests` **31/31**、`Ai.Tests` **17/17**、`Sdk.Net472Tests` **x64 & x86 各 25/25**）；`TC-TXT-09`、`TC-TXT-10`、旧版实机拒绝 `v10` 及 `TC-E2E-01/02` 待实窗/实机补验。
- **文档核对**：`prd.md`、`architecture.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`sdk-guide.md`（草稿）、`deployment-and-migration.md`（草稿）、`exec-2026-12-18-t2-22.md` 及状态三件套已同步；`AGENTS/workflow`、`docs/reference/`、`CONTEXT` 无影响。
- **交接四要素**：① 做到哪一步：Stitch 设计、拆解、Core/Rendering/Printing/Sdk/Desktop/Mcp/Ai 全链路开发、R1 整改、全仓 6 套测试通过、Carbon R2 独立复核通过与文档同步完成；② 证据在哪：[exec-2026-12-18-t2-22.md](../testing/executions/exec-2026-12-18-t2-22.md)；③ 下一步唯一动作：在 Win10/11 四档 DPI 实窗补验 `TC-TXT-09`，在物理热敏机（GDI/ZPL/TSPL）补验 `TC-TXT-10`，实机验证旧版二进制打开 `v10` 拒绝与独立整体 `TC-E2E-01/02`；④ 阻塞与恢复条件：需真实交互实窗与物理打印机环境补验后方可标记已完成。


## 2026-12-22 T2.23-SHL（计划编号 T2.23）`.albl` 文件关联、单实例多标签页、内嵌缩略图、原生 C++ COM 缩略图扩展与扁平图标

- **状态变化**：`待开始 → 进行中 → 已实现 → 待复核 → 需整改（R1/R2/R3/R4/R5/R6） → 待复核 → 待验证`（L3 复杂任务；用户于 2026-12-22 确认完整版方案、单实例激活窗口并开新标签页、原生 C++ x64 COM DLL、沿用 T2.10 图标做扁平化处理并授权跳过 Stitch 出图；由 **Codex 6.1 Terra Medium** 完成拆解及 R1～R7 独立复核，主线 **Gemini 4 Neon Medium** 完成全部实现与 6 轮整改，R7 终审结论 **通过**；因 Win10/11 Explorer、多 DPI 实窗、MSVC 构建与独立整体 `TC-E2E-01/02` 待实机补验，状态记为 `待验证`）。
- **版本与指纹**：基线 HEAD `c0c3a91`（主工作区 `D:\code\AutoLabel`，未提交）；产品与 SDK 版本维持 `0.10.0.0`，`.albl` Schema 维持 `v10` 不升版，`AutoLabel.Sdk` 零改动。
- **影响范围**：`REQ-SHL-01`～`05`、`REQ-FILE-03` / `UI-01`、`UI-02` / `AutoLabel.Desktop`（`TemplateThumbnailGenerator`、`ShellCommandLineService`、`SingleInstanceActivationService`、`WindowsShellAssociationService`、`App.xaml(.cs)`、`MainWindow.xaml(.cs)`、`MigrationWizardService.cs`、`Assets/Brand/*`）、新增 `src/AutoLabel.ShellExt`（CMake 原生 C++ x64 COM DLL）及 `tests/AutoLabel.Desktop.Tests/ShellIntegrationAndThumbnailTests.cs`。
- **案例与结果**：`TC-SHL-01`～`08` 自动化与静态复核全部 **通过**（`Desktop.Tests` **249/249**、专项 6/6、`Core.Tests` **116/116**、`Rendering.Tests` **106/106**、`Mcp.Tests` **31/31**、`Sdk.Net472Tests` **x64 & x86 各 25/25**、原生 `AutoLabel.ShellExt.Tests.exe` 全部通过且 `objdump -p` 验证零非系统 DLL 依赖）；Win10/11 Explorer 实机、多 DPI 实窗、MSVC 工具链构建及 `TC-E2E-01/02` 待补验。
- **文档核对**：`prd.md`、`architecture.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`deployment-and-migration.md`（草稿）、`exec-2026-12-22-t2-23.md` 及全局状态三件套已按序同步；`AGENTS/workflow`、`docs/reference/`、`CONTEXT`、`sdk-guide.md` 无影响。
- **交接四要素**：① 做到哪一步：`T2.23-a`～`e` 实现、R1～R6 全部整改、全仓自动化回归、原生 C++ COM DLL 编译与依赖校验、Terra R7 终审通过与文档同步完成；② 证据在哪：[exec-2026-12-22-t2-23.md](../testing/executions/exec-2026-12-22-t2-23.md)；③ 下一步唯一动作：在 Windows 10/11 真实资源管理器执行注册/双击冷热启动/大图标缩略图/缓存刷新/损坏回退实测、多档 DPI 扁平图标实窗核验、MSVC 工具链构建验证及 `TC-E2E-01/02`；④ 阻塞与恢复条件：需真实 Win10/11 交互桌面、Explorer 与 MSVC 环境补验后方可标记已完成。
## 2026-12-22 — T4.4 `.albl` 导出 `.btw`（方案 A + 另存为 2016 R1 / 10.1 版本选项）：已完成拆解与开发前文档基线，进入隔离实测与实现

- **日期与状态**：2026-12-22，`T4.4`，待开始 → 进行中（用户明确确认方案 A 及另存为增加 2016 R1 / 10.1 两个 `.btw` 保存类型选项；Terra 完成拆解）。
- **版本与指纹**：分支 `t3/albl-to-btw-conversion`，基线提交 `1aa70fc`。
- **模型分工与委派**：拆解阶段由 **Codex 6.1 Terra（Medium）** 执行（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A3796a5c1-4289-4377-bd2a-6ffdc401ddae%3Adelegate-task%3At4-4-plan-terra-01`），已完成 [task-plan.md](task-plan.md#t4-4)、[prd.md](../design/prd.md)、[architecture.md](../design/architecture.md)、[ADR-0008](../design/adr/ADR-0008-albl-to-btw-export.md)、[test-cases.md](../testing/test-cases.md) 与 [traceability.md](../testing/traceability.md) 开发前基线（新增 `REQ-MIG-02`、`REQ-MCP-07`、`T4.4-a/b/c`、`TC-MIG-01～05`、`TC-MCP-16～17`、`ADR-0008`）。
- **下一步**：在工作区外隔离临时目录实测本机 BarTender 2016 R3 的 `SaveAsVersion`（2016 R1 与 10.1）及图片嵌入/外链持久性，再依次实现 `T4.4-a/b/c`。

## 2026-12-22 — T4.4 `.albl` 导出 `.btw`（方案 A + 另存为 2016 R1 / 10.1 版本选项）：实现、自动化回归、本机 2016 R3 实测与 Terra 独立复核 R1～R12 全部闭环通过，转入待验证（未结项）

- **日期与状态**：2026-12-22，`T4.4`，进行中 → 待验证（实现与独立复核全部闭环通过，保留跨环境实机与实窗待验边界）。
- **版本与指纹**：分支 `t3/albl-to-btw-conversion`，基线提交 `1aa70fc25c17c5394a77aa5f248f321775a8186be`，工作区含本任务新增与修改文件。
- **影响范围与实现**：`AlblToBtwExportService.cs`（`BarTenderTargetVersion` `1100=2016 R1` / `1010=10.1`、`PngDpiMetadataInjector` 300 DPI `pHYs`、`LocalBarTender2016ComExporter` 隔离 COM 子进程与不干预外部 `bartend.exe` 超时清理、双目标原子写入与失败快照回滚）、`AlblTemplateRepository.LoadFromStreamAsync`、`LabelSchemaBuilder.cs`、`MainWindow.xaml.cs`（另存为三选项过滤器、版本路由、扩展名改写额外覆盖确认、日常只读守卫）、`McpToolSchemas.cs` & `McpLabelToolDispatcher.cs`（第 10 工具 `export_albl_to_bartender` 双通道与句柄绑定流加载/TOCTOU 防护）。
- **验证与复核**：`Core.Tests` **113/113**、`Mcp.Tests` **21/21**（1 既有跳过）、`Desktop.Tests` **191/191**、`Rendering.Tests` **69/69**、`Ai.Tests` **16/16**、`Sdk.Net472Tests`（x64 & x86）各 **23/23** 全通过；本机 BarTender 2016 R3 实机端到端生成 `2016 R1`（29,731 字节，`CompatibleVersion=2016 R1`）与 `10.1`（29,256 字节，`CompatibleVersion=10.1`）均成功且删除临时 PNG 后嵌入图像持久保留。经 **Codex 6.1 Terra（Medium）** 独立复核 R1～R12 逐项闭环全部问题（`R1-01/02/03`、`R2-01`、`R3-01`、`P1-01`），R6 全码审查 + R11/R12 复验结论均为 **通过**。证据见 [exec-2026-12-22-t4-4.md](../testing/executions/exec-2026-12-22-t4-4.md)。
- **未执行项与下一步**：BarTender 10.1 独立低版本实机打开、无 BarTender 冷机、Win10/11 交互实窗另存为操作、现场纯净单图种子 `BarTenderPictureSeed.btw` 部署及独立整体测试 `TC-E2E-01/02` 待补验。


## 2026-12-22 T2.24 标签层（Layers）与条件打印（方案 B · 左侧 3 段可折叠 · Schema v11 / `0.11.0.0`）合入 `main` 并完成与 T2.23 / T4.4 联合回归

- **状态变化**：`待验证`（独立 worktree 完成全链路开发与 **Codex 6.1 Terra Medium** R1–R5 终审通过后，按用户指令将 `T4.4`（`90c28d5`）与本任务顺延重编为 `T2.24`（`aea7272`，与主线 Shell 集成 `T2.23` 编号隔离）依次无代码冲突合入 `main`，并同步修复 `McpToolSchemas.cs` 合并后 `export_albl_to_bartender` 声明同步；联合全量回归 100% 通过）。
- **联合自动化验证结果（`main`）**：`Core.Tests` **134/134**、`Rendering.Tests` **109/109**、`Desktop.Tests` **255/255**、`Mcp.Tests` **35/35**、`Ai.Tests` **17/17**、`Sdk.Net472Tests` **x64 & x86 各 25/25 + `TC-LYR-08 PASSED`**（共 550 项 `net10.0` 用例 + 50 项 `net472` 双架构断言，0 失败 0 跳过）。
- **交接四要素**：① 做到哪一步：`T2.23` + `T4.4` + `T2.24` 三项特性已全部合入 `main` 且联合全量回归通过；② 证据在哪：[exec-2026-12-22-t2-24.md](../testing/executions/exec-2026-12-22-t2-24.md)、[exec-2026-12-22-t4-4.md](../testing/executions/exec-2026-12-22-t4-4.md)；③ 下一步唯一动作：按各项执行记录在实窗、物理热敏机、BarTender 10.1/冷机及旧版二进制环境补验；④ 阻塞与恢复条件：需实机/实窗补验后方可标记已完成。

## 2026-12-22 — T1.3-RC1 跨进程模板锁文件迁移至后台锁目录（方案 A，Terra R3 终审通过，转入待验证）

- **日期与状态**：2026-12-22，`T1.3-RC1`，待开始 → 待验证（用户确认方案 A 并要求保留同时编辑冲突报错；实现、全量回归与 Terra R1–R3 独立复核闭环通过）。
- **版本与指纹**：基线提交 `d1c90e0`（保护并行任务既有未提交改动）。
- **影响范围**：`CrossProcessTemplateLockProvider.cs`、`AutoLabel.Core.csproj`、`CrossProcessLockAndValidationTests.cs`、`SdkPreviewTests.cs`、`McpHttpServerTests.cs`、`AutoLabel.Sdk.Net472Tests/Program.cs`；同步 `architecture.md`、`ADR-0008-global-data-sources-and-versioning.md`、`test-cases.md`、`task-plan.md`、`exec-2026-12-22-t1-3-rc1.md` 及治理三件套。
- **验证与复核**：`Core.Tests` **138/138**、`Rendering.Tests` **109/109**、`Mcp.Tests` **35/35**（含 `TC_MCP_12` 真实子进程并发与指纹冲突报错 + 零 `.lock` 断言）、`Desktop.Tests` **255/255**、`Sdk.Net472Tests` **x64 & x86 各 25/25 + `TC-LYR-08`** 全通过；**Codex 6.1 Terra（Medium）** R1/R2 全部意见整改关闭，R3 终审通过并独立实跑 Core 138/138、Mcp 35/35。证据：[exec-2026-12-22-t1-3-rc1.md](../testing/executions/exec-2026-12-22-t1-3-rc1.md)。
- **交接四要素**：① 做到哪一步：代码、全量自动化回归、文档同步与 Terra R3 终审通过；② 证据在哪：[exec-2026-12-22-t1-3-rc1.md](../testing/executions/exec-2026-12-22-t1-3-rc1.md)；③ 下一步唯一动作：在真实桌面端实窗核对 `Templates` 目录零 `.lock` 生成，并在跨会话/同用户提权实机环境与 `TC-E2E-01/02` 补验；④ 阻塞与恢复条件：单用户单会话自动化环境未覆盖跨会话实机并发，待实机补验后结项。

## 2026-12-22 — T4.4-RC1 纯托管原生可编辑 `.btw` 导出（替代整图方案 A，Terra R4 终审通过，转入待验证）

- **日期与状态**：2026-12-22，`T4.4-RC1`，待开始 → 待验证（用户拒绝整张静态图片导出并批准纯托管原生可编辑方案；实现、全量回归、本机 BarTender 2016 R3 实机打开/编辑重存/渲染及 Terra R1–R4 独立复核全部通过）。
- **版本与指纹**：基线提交 `d1c90e0`（保护并行任务既有未提交改动）。
- **影响范围**：新增 `src/AutoLabel.Core/Migration/Resources/NativeBtwPrimitives10_1.bin`（4,642 字节零 PII 纯净原语包）、`src/AutoLabel.Core/Migration/NativeBarTenderBtwWriter.cs`、`tests/AutoLabel.Core.Tests/NativeAlblToBtwExportTests.cs`；修改 `AutoLabel.Core.csproj`、`AlblToBtwExportService.cs`、`MainWindow.xaml.cs`、`McpLabelToolDispatcher.cs`、`McpToolSchemas.cs`、`McpAlblToBtwExportTests.cs`、`AutoLabel.Sdk.Net472Tests/Program.cs`；同步 `prd.md`、`ADR-0008-albl-to-btw-export.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`、`deployment-and-migration.md`、`exec-2026-12-22-t4-4-rc1.md` 及治理三件套。
- **验证与复核**：`Core.Tests` **144/144**（含本机 BarTender 2016 R3 实机打开 10 合 1 含双图原生 `.btw`、属性回读、编辑 `X=20/FontSize=18` 重保存与重开、300 DPI 渲染及 0/60 对象实机打开）、`Mcp.Tests` **36/36**、`Desktop.Tests` **255/255**、`Rendering.Tests` **109/109**、`Sdk.Net472Tests` **x64 25/25 + TC-LYR-08 + TC-MIG-06** 全通过；**Codex 6.1 Terra（Medium）** 完成拆解与 R1–R4 独立复核，R4 终审 **通过**。证据：[exec-2026-12-22-t4-4-rc1.md](../testing/executions/exec-2026-12-22-t4-4-rc1.md)。
- **交接四要素**：① 做到哪一步：纯托管原生导出代码、全量回归、本机 BarTender 2016 实机闭环、文档同步与 Terra R4 终审通过；② 证据在哪：[exec-2026-12-22-t4-4-rc1.md](../testing/executions/exec-2026-12-22-t4-4-rc1.md)；③ 下一步唯一动作：在 BarTender 10.1 独立低版本、无 BarTender 纯净冷机、net472 纯 32 位 x86、Win10/11 交互实窗与 `TC-E2E-01/02` 补验；④ 阻塞与恢复条件：本机仅安装 BarTender 2016 R3，低版本/冷机实机环境待补验后结项。


### 2026-12-22｜T2.25 顶栏工具与帮助菜单重构（待开始 → 待验证）
- **变化原因**：用户确认 L3 方案 A 并明确授权跳过 Stitch 出图；完成 Codex 6.1 Terra (Medium) 拆解、主线 Gemini 4 Neon (Medium) 实现、桌面端全量回归（基线 257/257）与最新指纹专项复验（14/14）及 Terra R1–R6 独立复核终审通过。
- **版本与指纹**：基线 `HEAD = d1c90e0`（`shared` 主工作区，保护其他并行任务改动）；8 项源码/测试/手册最新 SHA256 详见 [exec-2026-12-22-t2-25.md](../testing/executions/exec-2026-12-22-t2-25.md)。
- **影响范围**：`AutoLabel.Desktop` 顶栏菜单（`MainWindow.xaml`、`MainWindow.xaml.cs`、`MainWindow.AiAssistant.cs`）、新增 `ShortcutGuideDialog.xaml(.cs)`、`MergedTitleBarUiTests.cs`、`IndustrialCoolGrayThemeTests.cs`；同步 `prd.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）。
- **案例与结果**：`TC-UI-23/24/35/36/37/38/59/60` 自动化 **14/14 通过**（基于最新指纹）；桌面端全量回归 **257/257 通过**（并行任务 T2.26 修改共享文件前基线）；文档检查 `T2.25` 0 报错。
- **证据位置**：[exec-2026-12-22-t2-25.md](../testing/executions/exec-2026-12-22-t2-25.md)；拆解 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A282de291-783c-4b4e-975c-1bf172156ed2%3Adelegate-task%3At2-25-plan-terra-01`；终审 R6 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A282de291-783c-4b4e-975c-1bf172156ed2%3Adelegate-task%3At2-25-review-terra-r6`。
- **复核结论与处置**：R1–R5 全部整改关闭（指纹一致、文档状态同步、日志目录异常脱敏断言补齐），R6 终审 **通过**。
- **交接四要素**：① 做到哪一步：方案 A 实现、自动化测试、文档同步与 Terra R6 终审通过；② 证据在哪：[exec-2026-12-22-t2-25.md](../testing/executions/exec-2026-12-22-t2-25.md)；③ 下一步唯一动作：在 Windows 10/11 四档 DPI 实窗补验 `TC-UI-61` 及独立整体 `TC-E2E-01/02`；④ 阻塞与恢复条件：本机未执行多系统/多 DPI 交互实窗，另保留跳过 Stitch 授权例外。


### 2026-12-22｜T2.26 数据源描述、悬停提示及名称默认大写（待开始 → 已阻塞）
- **变化原因**：用户确认 L3 推荐方案并授权跳过 Stitch 出图；完成 Codex 6.1 Terra (Medium) 拆解、主线 Gemini 4 Neon (Medium) 全链路实现（Core/Desktop/SDK/MCP）、全量自动化回归（Core 147/147、Rendering 110/110、AI 17/17、MCP 37/37、Desktop 259/259、net472 x64/x86 全部通过）及 Terra R1–R3 整改与独立复跑；R4 终审时因外部并行线程修改 `src/AutoLabel.Rendering/Barcodes/ZXingBarcodeEncoder.cs:509` 造成 `CS1503` 编译错误阻断 net472 重编译，按隔离原则暂停不触碰无关文件，转入已阻塞等待恢复。
- **版本与指纹**：基线 `HEAD = d1c90e0`（`shared` 主工作区，保护其他并行任务改动）；16 项代码/测试文件 SHA-256 指纹详见 [exec-2026-12-22-t2-26.md](../testing/executions/exec-2026-12-22-t2-26.md)。
- **影响范围**：`TemplateModels.cs`、`SdkModels.cs`、`AutoLabelClient.cs`、`McpToolSchemas.cs`、`FieldConfigurationService.cs`、`FieldManagementDialog.xaml(.cs)`、`ElementPropertiesDialog.xaml(.cs)`、`MainWindow.xaml(.cs)` 及 5 项测试文件；同步 `prd.md`、`architecture.md`、`ui-coverage.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`sdk-guide.md`、`user-manual.md`（草稿）、`deployment-and-migration.md`。
- **案例与结果**：`TC-DS-27～30`、`TC-GDS-11～12` 自动化与全量回归全部通过；R1 意见 `R1-1`（补齐全局→本地描述保留断言）与 `R1-2`（修正 `SdkModels.cs` 指纹）均已整改关闭并复跑通过。
- **证据位置**：[exec-2026-12-22-t2-26.md](../testing/executions/exec-2026-12-22-t2-26.md)；拆解 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Ad1074ed3-d528-4439-9ee1-ed5163e47a27%3Adelegate-task%3At2-26-plan-terra-01`；复核 R4 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Ad1074ed3-d528-4439-9ee1-ed5163e47a27%3Adelegate-task%3At2-26-review-terra-r4`。
- **交接四要素**：① 做到哪一步：T2.26 实现、自动化全量回归、文档同步及 R1 整改全部完成，R2 核对 16 文件指纹一致，R3 独立跑通 Core/Rendering/MCP/Desktop 定向测试；② 证据在哪：[exec-2026-12-22-t2-26.md](../testing/executions/exec-2026-12-22-t2-26.md)；③ 下一步唯一动作：待并行线程修复 `ZXingBarcodeEncoder.cs:509` 编译错误后，重跑 net472 x64/x86 重编译并补跑 Codex 6.1 Terra (Medium) 终审独立复核；④ 阻塞与恢复条件：外部并行改动阻断 `AutoLabel.Rendering` 编译（非 T2.26 引入），另保留 Win10/11 实窗、旧版二进制与 `TC-E2E-01/02` 待补验边界。


### 2026-12-22｜T2.27 补齐 ZXing.Net 7 种条码（Schema v12）（待开始 → 待验证）
- **变化原因**：用户于 2026-12-22 明确回复「按建议」确认 L3 推荐方案（基于现有 `ZXing.Net 0.16.9` 补齐 7 种尚未接入的开箱编码器、按需升至 Schema v12 / `0.12.0.0`、授权跳过 Stitch 出新稿沿用 `UI-08` 增量扩展）；完成 Codex 6.1 Terra (Medium) 拆解、主线 Gemini 4 Neon (Medium) 全链路实现、自动化全量与双架构 SDK 回归及 Terra R1–R6 独立复核（R1-1、R2-1、R5B-1 全部整改关闭，R6 终审通过）。
- **版本与指纹**：产品版本 `0.12.0.0` / `MaxSupportedSchemaVersion = 12`，基线提交 `d1c90e0`（保护工作区已有其他任务未提交改动）。
- **影响范围**：`Directory.Build.props`、`LabelElements.cs`、`TemplateModels.cs`、`LabelValidator.cs`、`TemplateEditingHelper.cs`、`BtwXmlMigrationAnalyzer.cs`、`NativeBarTenderBtwWriter.cs`、`ZXingBarcodeEncoder.cs`、`BarcodeHriFormatter.cs`、`BarcodeLayoutCalculator.cs`、`ElementPropertyService.cs`、`ElementPropertiesDialog.xaml(.cs)`、`McpToolSchemas.cs`、`ReferenceImageBarcodeScanner.cs`、`ReferenceImagePixelAligner.cs`；新增 `ExtendedBarcodeSymbologiesTests.cs`、`ExtendedBarcodeUiTests.cs` 及 `AutoLabel.Sdk.Net472Tests/Program.cs` 扩展；同步 `prd.md`、`ADR-0004`、`architecture.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）、`sdk-guide.md`（草稿）与 `exec-2026-12-22-t2-27.md`。
- **案例与结果**：`TC-BC-21～26` 自动化全通过（Core 147/147、Rendering 127/127 含全部 7 种码制 1bpp 渲染→解码闭环及 GS1 QR `]Q3`/`\u001D` 与 Plessey 8-bit CRC 校验、MCP 37/37、AI 17/17、Desktop 受影响 3 类 16/16、`Sdk.Net472Tests` x64 & x86 双架构全通过）。
- **证据位置**：[exec-2026-12-22-t2-27.md](../testing/executions/exec-2026-12-22-t2-27.md)；拆解 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A3bccaf2b-c870-40fd-abe1-af6880489db4%3Adelegate-task%3At2-27-plan-terra-02`；终审 R6 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A3bccaf2b-c870-40fd-abe1-af6880489db4%3Adelegate-task%3At2-27-review-terra-r6`。
- **复核结论与处置**：R1-1（补齐 Plessey 1bpp 扫描线 CRC 解码闭环）、R2-1（补齐 GS1 QR `]Q3` 与 `\u001D` 分隔符解码验证）、R5B-1（`ReferenceImageBarcodeScanner` 按 14 位合法 Mod 10 区分 `Itf14` 与 `Interleaved2Of5`）全部采纳整改并复验通过；R6 终审 **通过**。
- **交接四要素**：① 做到哪一步：7 种新码制全链路实现、自动化与 net472 双架构回归、文档同步及 Terra R6 终审通过；② 证据在哪：[exec-2026-12-22-t2-27.md](../testing/executions/exec-2026-12-22-t2-27.md)；③ 下一步唯一动作：在物理热敏打印机（实打扫码）、Windows 10/11 四档 DPI 实窗（`TC-BC-25`）、旧版 v11 二进制打开 v12 与独立整体 `TC-E2E-01/02` 补验；④ 阻塞与恢复条件：无实机与多系统实窗环境，另保留跳过 Stitch 新稿授权例外。


### 2026-12-23｜T2.24-RC1 图层复制快捷键、鼠标拖拽排序与层属性确定按钮样式（待开始 → 待验证）
- **变化原因**：响应用户新增图层复制快捷入口与快捷键、层列表鼠标上下拖动排序及修复「层属性」确定按钮鼠标悬停变白底白字的需求（L2 标准，单模块 `AutoLabel.Desktop` 增量交互与样式修复，不改 Schema/SDK/打印引擎）。完成实现、R1 独立复核 5 项意见全量整改、31/31 桌面自动化回归与文档同步；因主模型 Codex 6.1 Terra 于 `08:45` 明确提示 `usage limit` 额度不足，按 `AGENTS.md` 授权降级由 Gemini 4 Carbon (Medium) 完成 R1/R2 独立复核并终审 **通过**。
- **版本与指纹**：基线 `HEAD = d1c90e0`（`shared` 主工作区，保护其他并行任务改动）；7 项源码与测试文件 SHA-256 指纹详见 [exec-2026-12-23-t2-24-rc1.md](../testing/executions/exec-2026-12-23-t2-24-rc1.md)。
- **影响范围**：`LayerManagementService.cs`、`MainWindow.xaml`、`MainWindow.Layers.cs`、`MainWindow.xaml.cs`、`ShortcutGuideDialog.xaml`、`LayerPropertiesDialog.xaml`、`LayerDesignerUiTests.cs`；同步 `prd.md`、`task-plan.md`、`test-cases.md`、`traceability.md`、`user-manual.md`（草稿）。
- **案例与结果**：`TC-LYR-04/05/06/16/16b/17`、`TC-UI-16/23/24/25/35/36/54/55/59/60` 自动化 **31/31 通过**（`LayerDesignerUiTests` 8/8 + `MergedTitleBarUiTests` 12/12 + `CanvasSnapAndEditingTests` 11/11）；`check-docs.ps1` 对 `T2.24-RC1`/`TC-LYR-16`/`TC-LYR-17` 0 新增错误。
- **证据位置**：[exec-2026-12-23-t2-24-rc1.md](../testing/executions/exec-2026-12-23-t2-24-rc1.md)；R2 终审 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A72053929-f5c3-47b7-a3fb-710a163d9c68%3Adelegate-task%3At2-24-rc1-review-carbon-r2`。
- **复核结论与处置**：R1 发现的 `R1-01`（层列表 `Ctrl+C`/`Ctrl+V` 不穿透画布剪贴板 + `TabId` 稳定作用域）、`R1-02`（`SetDesignMode` 同步刷新层面板）、`R1-03`（删层清理孤立编组）、`R1-04`（补齐自动化断言）、`R1-05`（右键聚焦重建项/浮层隔离/连点按钮防误弹属性窗）全部采纳整改，Carbon R2 终审 **通过**。
- **交接四要素**：① 做到哪一步：实现、R1 整改、31/31 自动化回归、文档同步与 Carbon R2 终审通过；② 证据在哪：[exec-2026-12-23-t2-24-rc1.md](../testing/executions/exec-2026-12-23-t2-24-rc1.md)；③ 下一步唯一动作：在 Windows 10/11 四档 DPI 实窗补验图层复制快捷键、鼠标上下拖拽排序、右键菜单、「层属性」确定按钮悬浮效果及独立整体 `TC-E2E-01/02`；④ 阻塞与恢复条件：当前自动化环境未执行多系统多 DPI 交互实窗验证。


### 2026-12-23｜T2.24-RC2 条件打印空比较值规则行自动删除（待开始 → 待验证）
- **变化原因**：响应用户对「层属性 -> 打印选项 -> 条件打印」中空规则行的清理需求并确认触发时机与边界（L2 标准，单模块 `AutoLabel.Desktop` 交互与校验变更）：输入完或失焦离开规则行时，若需要比较值的规则行比较值为空（含纯空白）立即自动删除（「为空/不为空」保留不删，同行控件切换、右键菜单与窗口失活不误删）；点击「确定」时同步兜底清理空行，若删空后剩余 0 条则阻止保存并提示「条件打印模式至少需要一条有效规则。」。因主模型 Codex 6.1 Terra 于 `09:03` 明确返回 `usage limit` 额度不足（至 11:24 AM），按授权降级由 Gemini 4 Carbon (Medium) 完成 R1（3 项意见全量采纳整改）与 R2 独立复核并终审 **通过**。
- **版本与指纹**：基线 `HEAD = d1c90e0`（`shared` 主工作区，保护其他并行任务改动）；4 项变更文件 SHA-256 指纹详见 [exec-2026-12-23-t2-24-rc2.md](../testing/executions/exec-2026-12-23-t2-24-rc2.md)。
- **影响范围**：`LayerPropertiesDialog.xaml.cs`、`LayerDesignerUiTests.cs`；同步 `test-cases.md`（`TC-LYR-06`）、`user-manual.md`（草稿）。
- **案例与结果**：`LayerDesignerUiTests` **9/9 通过**（含更新后的 `TC_LYR_06` 与新增 `TC_LYR_06b`）；Carbon 独立 Release 构建与原生 `TextEditorContextMenu` 树回溯探针验证均通过。
- **证据位置**：[exec-2026-12-23-t2-24-rc2.md](../testing/executions/exec-2026-12-23-t2-24-rc2.md)；R2 终审 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Ab3710938-cf40-4df5-861c-0fb488f6355a%3Adelegate-task%3At2-24-rc1-review-carbon-r2`。
- **复核结论与处置**：R1 发现的 `R1-P1-1`（右键菜单 `PlacementTarget` 回溯与 `ContextMenuClosing` 补查）、`R1-P1-2`（窗口失活双重守卫与 `border.LostKeyboardFocus` 冒泡监听）、`R1-P2-3`（`TC_LYR_06b` 补强测试）全部采纳整改，Carbon R2 终审 **通过**。
- **交接四要素**：① 做到哪一步：实现、R1 整改、9/9 自动化回归、文档同步与 Carbon R2 终审通过；② 证据在哪：[exec-2026-12-23-t2-24-rc2.md](../testing/executions/exec-2026-12-23-t2-24-rc2.md)；③ 下一步唯一动作：关闭旧版进程重编译运行后，在 Windows 10/11 四档 DPI 实窗补验 `TC-LYR-13` 与独立整体 `TC-E2E-01/02`；④ 阻塞与恢复条件：无自动化阻塞，实窗人工手测待补验。


### 2026-12-23｜T2.4-RC6 补充：窗口缩小/还原时固定倍率超界自动切回「适应」（待验证 → 待验证，补齐缩小超界自适应行为）
- **变化原因**：响应用户反馈「软件缩小后自适应没有调整到位」（截图处于 `400%` 固定倍率模式）并经用户选定方案（L2 标准，单模块 `AutoLabel.Desktop`）：当窗口/视口缩小或从最大化还原为 `Normal` 时，若当前处于手动固定倍率且画布（含 48 DIP 外边距）超出新视口，则自动切回「适应」模式完整居中显示；若未超界、窗口放大、固定窗口内手动放大或窗口最小化，则保持手动倍率不变。因主复核模型 Codex 6.1 Terra 于 `09:18` 返回 `usage limit` 额度不足，按 `AGENTS.md` 降级由 Gemini 4 Carbon (Medium) 完成 R1 独立复核并 **通过**（0 阻断，2 非阻断）。
- **版本与指纹**：基线 `HEAD = d1c90e0`（`shared` 主工作区，保留存量/并行改动）；4 项变更文件 SHA-256 详见 [exec-2026-12-23-t2-4-rc6-rc1.md](../testing/executions/exec-2026-12-23-t2-4-rc6-rc1.md)。
- **影响范围**：`src/AutoLabel.Desktop/MainWindow.xaml.cs`、`tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs`；同步 `docs/testing/test-cases.md`（`TC-UI-16a`）与 `docs/delivery/user-manual.md`（第 36 行草稿说明）。
- **案例与结果**：`AutoLabel.Desktop` Debug/Release 均 0 警告 0 错误；`TC-UI-16a` 自动化 **2/2 通过**（含新增缩小超界回退、未超界保留、手动放大与放大窗口保留、最小化保护正反例）；`check-docs.ps1` 本次变更 0 新增错误。
- **证据位置**：[exec-2026-12-23-t2-4-rc6-rc1.md](../testing/executions/exec-2026-12-23-t2-4-rc6-rc1.md)；R1 复核 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A0ec3dc6c-7f52-42be-87e3-9d99a284abc4%3Adelegate-task%3At2-4-rc6-shrink-fit-review-carbon-r1`。
- **交接四要素**：① 做到哪一步：实现、构建、`TC-UI-16a` 2/2 自动化、文档同步与 Carbon R1 独立复核通过；② 证据在哪：[exec-2026-12-23-t2-4-rc6-rc1.md](../testing/executions/exec-2026-12-23-t2-4-rc6-rc1.md)；③ 下一步唯一动作：在 Win10/11 四档 DPI 实窗补验拖拽缩小与最大化还原自适应，及并行测试文件收口后补跑标准路径全量 `AutoLabel.Desktop.Tests`；④ 阻塞与恢复条件：无自动化阻塞，实窗人工手测待补验。

### 2026-12-23 T2.31 设计器画布外内容可见与全套交互（只显示不打印）

- **状态**：待验证（自动化与独立复核全部通过；实窗 `TC-UI-65` 与 `TC-E2E-01/02` 待补验）
- **基线与工作区**：`main` / `d1c90e0`（`D:\code\AutoLabel`，保护工作区既有未提交改动）
- **方案与授权**：L3 复杂；用户于 `2026-12-23` 确认推荐方案并选定选项 **A**（100% 不透明原样显示画布外内容，仅靠白纸与阴影区分可打印区）；不新增或重构页面，跳过 Stitch。
- **验证与复核**：`AutoLabel.Rendering.Tests`（Release）**139/139**、`AutoLabel.Desktop.Tests`（Release）**277/277** 全部通过；因 `2026-12-23 09:20` Codex 6.1 Terra 明确返回额度上限（`usage limit` 至 `11:24 AM`），按既定规则降级至 **Gemini 4 Carbon（Medium）** 执行 R1（4 阻断 3 建议全整改）、R2（2 阻断 1 建议全整改）与 R3 终审 **通过**（`t2-31-review-carbon-r3`）。
- **交接四要素**：① 做到哪一步：渲染外扩与单格裁切、ZPL 越界回退、桌面画布外显示与全套鼠标交互、全量自动化回归、Carbon R3 终审通过及文档状态三件套回写完成；② 证据在哪：[exec-2026-12-23-t2-31.md](../testing/executions/exec-2026-12-23-t2-31.md)；③ 下一步唯一动作：关闭旧运行的 Debug 进程并重新启动编译后的 `AutoLabel.Desktop`，在 Win10/11 多档 DPI 实窗补验 `TC-UI-65` 与独立整体 `TC-E2E-01/02`；④ 阻塞与恢复条件：无自动化阻塞，实窗手测待补验。

### 2026-12-23｜T4.2 补充：修复 TSC 打印机 TSPL RAW 通道不自动到撕纸位置（待验证 → 待验证，对齐 Zebra 传感器保留策略）
- **变化原因**：响应用户反馈「TSC 的打印机不会自动到撕纸位置，zebra 没这个问题」并经用户确认参照 Zebra 策略修改（L1 轻量缺陷修复，单模块 `AutoLabel.Printing`）：`TsplCommandGenerator.GenerateFullFidelityJob` 原逻辑在单行默认 `RowGapMm == 0`（或多行无覆盖）时会主动下发 `GAP 0 mm, 0 mm`，强制将 TSC 打印机覆盖为连续纸模式并关闭间隙传感器，且未下发 `SET TEAR ON`。修改后：① 仅在显式配置 `gapMmOverride`（含 `0` 表示显式连续纸）或单行模板显式设置 `RowGapMm > 0` 时下发 `GAP`；否则省略 `GAP`，保留打印机自身校准的间隙/黑标传感器（与 `ZplCommandGenerator` 不发 `^MN`/`^LL` 一致）；② 指令头统一补发 `SET TEAR ON`，确保打印完成后自动进纸到撕纸位置。
- **影响范围**：`src/AutoLabel.Printing/Backends/TsplCommandGenerator.cs`、`tests/AutoLabel.Rendering.Tests/TsplAndPrinterProfileTests.cs`、`tests/AutoLabel.Rendering.Tests/PageLayoutP2PipelineAndMigrationTests.cs`；同步 `docs/testing/test-cases.md`（`TC-HW-04f`）及治理三件套。
- **案例与结果**：`AutoLabel.Rendering.Tests` **139/139 通过**；`AutoLabel.Sdk.Net472Tests` **x64 / x86 均全量通过**（25/25 + TC-LYR-08 / TC-MIG-06 / TC-GDS-12 / TC-BC-24）；TSC 物理机实打撕纸位用户实测通过。
- **未完成项**：本缺陷项已通过实机验证；T4.2 其余尺测对齐与连打速度项待后续统一补验。


## 2026-12-23 — T2.32 按预计打印通道分层核对驱动纸张状态（L3 复杂，方案 A，Terra R5/R6 终审通过，待实窗与实机补验）

- **变化原因与确认依据**：用户反馈 TSC MF3400（300 dpi，默认驱动纸张 104.1×152.4 mm）在 80×50 mm 模板下仍弹出黄色「驱动纸张与模板整排不一致」警告而实际可直接打印；经第一性原理分析并由用户确认 **方案 A**（`AutoLabel.Core` 透传打印通道枚举、`AutoLabel.Printing` 查询侧复用提交路由、`AutoLabel.Desktop` 按预计打印通道分层判定并统一页面设置/打印弹窗/主界面状态栏三处 UI）。
- **分工与复核闭环**：
  - 拆解：**Codex 6.1 Terra (Medium)**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Aeb43c932-6fb6-42ae-8260-8ee464265211%3Adelegate-task%3At2-32-decompose-terra-01`）；
  - 实现与整改：**Gemini 4 Neon (Medium)**（主线实施，同步 `UI-03` Stitch 原图 `screens/5fbec08d58d14ee8ae34b726b28a6480`）；
  - 独立复核：**Codex 6.1 Terra (Medium)** 经 R1～R6 逐轮闭环（R1-01 补充预计通道与 RAW 零写入安全回退说明、R1-02 重构为逐维自适应精度 + `.NET 10` 最短精确往返格式 `"R"`、R5 独立确认构建 0/0 与受影响 58/58 + 3/3 全通过、R6 终审确认四份文档措辞与 Token 统计表收口，最终结论 **通过**）。
- **验证与未完成项**：`Core.Tests` **152/152**、`Rendering.Tests` **142/142**、`Desktop.Tests` **281/281**、`Sdk.Net472Tests`（`win-x64` & `win-x86`）各 **25/25 + 4 项专项** 通过，证据见 [exec-2026-12-23-t2-32.md](../testing/executions/exec-2026-12-23-t2-32.md)。Windows 10/11 多档 DPI 实窗 `TC-UI-66`、TSC MF3400/Zebra/GDI 物理机实打及独立整体 `TC-E2E-01/02` 待补验。


## 2026-12-23 — T4.5 桌面端自动更新与发布流水线（Velopack 方案 A，L3 复杂，Terra R3 终审通过，待云端发布与实机补验）

- **变化原因与确认依据**：响应用户需求为 `AutoLabel.Desktop` 建立从 Git 自动更新能力，经方案评审并由用户明确确认 **方案 A**（GitHub Actions + Velopack，支持 GitHub Releases / 内网 HTTP / 局域网共享目录 / 关闭四态；启动默认后台静默检查，发现新版本仅温和提示不强制重启；授权跳过 Stitch 出图并沿用现行工业冷灰设计系统；在当前工作区保护既有 `T2.32` 未提交改动）。
- **分工与复核闭环**：
  - 拆解：**Codex 6.1 Terra (Medium)**（`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A8876fc34-23ef-4d4c-bfce-b44e2ebc11c2%3Adelegate-task%3At4-5-plan-terra-01`）；
  - 实现与整改：**Gemini 4 Neon (Medium)**（主线实施）；
  - 独立复核：**Codex 6.1 Terra (Medium)** 经 R1～R3 逐轮闭环（R1 提出 4 项阻断：CI 退出码检查、ShellExt 缺失 fail-closed、移除 `VersionOverride` 锁定单一版本源、诊断日志 5 MB 轮转与 14 天清理；R2 查出 `dotnet tool install` 漏检退出码并明确历史差分与当前脚本边界；R3 终审结论 **通过**，0 阻断）。
- **验证与未完成项**：`Core.Tests` **152/152**、`AutoUpdateServiceAndUiTests` **7/7** + `IndustrialCoolGrayThemeTests`（含新弹窗 Scheme A 配色校验）全通过、`Sdk.Net472Tests`（x64 & x86）双位数全通过（确认 `AutoLabel.Sdk` 零更新依赖）、本地离线打包脚本 `Publish-VelopackRelease.ps1 -Offline -IncludeSdk` 通过，证据见 [exec-2026-12-23-t4-5.md](../testing/executions/exec-2026-12-23-t4-5.md)。正式双版本增量包生成、GitHub Actions 云端发布、Win10/11 实机安装升级卸载及 `TC-E2E-01/02` 待补验。


## 2026-12-24 — T4.6 LabelCraft 全量品牌重命名、`.lcf` 后缀兼容与品牌图标焕新（L3 复杂，Terra R3 终审通过，待实机补验）

- **变化原因与确认依据**：用户选定新品牌名 **LabelCraft** 并明确确认 L3 方案：先按功能原子提交建立干净基线 `2f8ebd8`（不 push），全量深度更名 `AutoLabel.*` → `LabelCraft.*`；启用 `.lcf` 为主后缀并全面向下兼容 `.albl`；默认更新源改为 `https://github.com/88887/LabelCraft`；先用 Stitch 生成 LabelCraft 主图标与 `.lcf` 文件图标再落地。
- **分工与复核闭环**：
  - 拆解：**Codex 6.1 Terra (Medium)**（`t4-6-plan-terra-01`）；
  - 设计与实现：**Gemini 4 Neon (Medium)**（主线实施，Stitch 生成并归档 `screens/c39fe8fca533479d903e8b509577cf8b` → `labelcraft-icon-preview.png`）；
  - 独立复核：**Codex 6.1 Terra (Medium)** 经 R1～R3 闭环（R1 提出跨版本锁协议、迁移 fail-closed、旧默认更新源迁移、文档同步矩阵与双后缀文案 5 项意见；R2 提出去除 `File.Exists` 直接只读打开旧文件与补充 SHA-256 指纹证据 2 项阻断；R3 终审全部通过，0 阻断，源码与打包产物 SHA-256 指纹 100% 核对一致）。
- **验证与未完成项**：`Core.Tests` **155/155**、`Rendering.Tests` **146/146**（含 `net10.0-windows` SDK 集成测试）、`Desktop.Tests` **305/305**、`Mcp.Tests`、`Ai.Tests`、`LabelCraft.ShellExt.Tests.exe`、`LabelCraft.Sdk.Net472Tests`（x64 & x86）及 `Publish-VelopackRelease.ps1 -SelfContained:$true -IncludeSdk`（产出 `LabelCraftApp-win-Setup.exe` 与 `LabelCraft.Sdk-0.14.0.0.zip`）全部通过，证据见 [exec-2026-12-24-t4-6.md](../testing/executions/exec-2026-12-24-t4-6.md)。新旧版本跨进程互斥实测、Win10/11 实机安装与图标/缩略图观感、GitHub Actions 云端发布与独立整体 `TC-E2E-01/02` 待补验。
