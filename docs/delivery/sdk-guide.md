# AutoLabel C# 打印 SDK 接入指南（交付草稿）

> **文档状态**：草稿，待验部分不作为正式操作依据（既有 `Sdk.Net472Tests` 结果仅对应当时版本，后续数据源变更新增步骤尚未回归；现场实机与桌面实窗联调待补齐，随 M3/M4 验收补齐实测代码示例与包版本号）。
> **技术契约**：[architecture.md §4](../design/architecture.md#4-c-打印-sdk-契约与稳定错误码) · **适用框架**：`.NET Framework 4.7.2`（x86/x64）与 `.NET 10`。

## 1. 安装与依赖说明
- NuGet / DLL 引用方式及离线部署文件清单。
- **架构兼容注意**：`.NET Framework 4.7.2` x86 / x64 宿主需保留 `runtimes/win-x86/native/libSkiaSharp.dll` 与 `runtimes/win-x64/native/libSkiaSharp.dll`。
- 无 UI 进程内调用前提（本机须安装目标 Windows 打印机驱动及模板所用字体）。

## 2. 接口说明与调用示例
- `GetTemplateFieldsAsync(templatePath)`：逐个列出模板全部字段的原名称（`DisplayName`）、可选描述（`Description`，`T2.26` 新增，纯空白归一化为 `null`）、`SdkFieldName`、来源类型（`SourceType`，底层兼容 `CurrentDate`/`CurrentTime`/`SerialNumber`/`ManualInput`）、必填、固定长度、配置默认值（`DefaultValue`，同名 SDK 字段亦逐个返回）及 `IsGlobal`。
- `PrintAsync(request, onLabelBatchResolved)`：传值打印、大批量（如 10 万张为待验证目标）分批回调读取每张实际字段值与跨午夜日期/时间。
- `RenderPreviewAsync(request)`（`T3.5` / `REQ-SDK-05`）：无 UI、无目标打印机驱动依赖的单张 PNG 预览与缩略图生成接口；支持 `Dpi`（默认 203）、`MaxWidthPx`/`MaxHeightPx` 等比缩小（不放大）、`Use1bpp`（`false` 彩色预览 / `true` 纯黑白二值）、`StrictValidation`（默认 `true` 与打印口径一致；`false` 对缺失必填或文本/条码溢出等可渲染问题继续出图并记录 `ValidationErrors`，硬错误仍阻断）。只读加载，绝不写回模板、上次手工输入或流水号进度。

## 3. 传值、校验与并发行为约定
- **名称与 SDK 字段名合并**：设计器中新建或修改变量「名称」时自动同步为 `SdkFieldName`（底层同时兼容历史模板中独立设置的 `SdkFieldName`）；SDK 传值按 `SdkFieldName` 大小写不敏感匹配，重复大小写键或未知字段名报错拦截，同名多字段同步赋值并独立校验。
- **变量默认值优先与不写回（`T2.7-RC2`）**：变量的「默认值」独立存于模板定义 `TemplateField.DefaultValue`（与运行态 `lastManualValues` 分离）。**SDK 未传该变量时优先使用配置的 `DefaultValue`，即使模板运行态存在不同的上次手工输入值（`lastManualValues`）也不采用上次手工输入值**；历史未配置 `DefaultValue`（`null`）的旧模板按兼容规则回退 `lastManualValues`（必填仍为空则报错）。显式传值不写回模板或运行态；遇到流水号沿用模板当前值，不递增不写回。子字符串「转换默认值」（`REQ-DES-08`）仅在源值为空时影响渲染输出，不改写 `FieldValues` 返回原值。
- 同模板并发排队（前一请求失败不影响后续）与跨进程锁行为。

## 4. 错误码对照与排查表
- 完整 `AutoLabelErrorCode` 枚举说明、触发原因与调用方推荐处理策略（对应 [architecture.md §4.2](../design/architecture.md#42-稳定错误码枚举autolabelerrorcode)）。
- **数据源子字符串与扩展错误码（2026-12-12，`REQ-DES-06`~`09`）**：
  - 模板使用对象值引用、子字符串转换或数据类型约束时，`.albl` 自动升版为 `schemaVersion=2`（未使用新特性的模板保持 `v1`）；SDK 与桌面端共用同一解析器，保证打印输出一致。
  - `PrintAsync` 按标签逐张返回的 `FieldValues` 始终为字段原值（转换前），子字符串转换与对象值仅作用于最终渲染输出，且不写回模板 `lastManualValues` 或流水号进度。
  - 新增稳定错误码：`ObjectReferenceInvalid`（对象值引用不存在/不支持/自引用/循环引用）与 `DataTypeMismatch`（值不符合文本字符过滤或无法解析为数值），均在提交打印队列前拦截且不推进流水号进度。
- **SDK 预览与缩略图扩展错误码（2026-12-15，`REQ-SDK-05` / `T3.5`）**：
  - 新增稳定错误码：`InvalidArgument`（`INVALID_ARGUMENT`），当 `RenderPreviewAsync` 传入空请求、空模板路径、非正 `Dpi` 或非正 `MaxWidthPx`/`MaxHeightPx` 时返回，且不输出图像。


## 6. 数据源转换与序列化 P2 及 `.albl` v5 兼容说明（`T2.7-P2` 草稿，待实机与 Win10 验证）

- **`.albl` 按需升版至 `v5`**：启用任一 `T2.7-P2` 特性（字符模板/输入掩码/自定义字符集、复杂条件抑制、变量日期偏移、正则替换、位置插删、递减/36·34 进制/`ResetAt`/每序号份数）时，模板 `manifest.json` 与 `template.json` 按需写入 `schemaVersion=5`；未启用 P2 特性时严格保持 `v1`～`v4`。读取 `v6+` 或损坏文件仍 fail-closed 返回 `TemplateVersionUnsupported` / `TemplateCorrupted`。
- **SDK 语义与双目标一致**：`AutoLabel.Sdk`（`.NET Framework 4.7.2` x86/x64 与 `.NET 10`）共用同一 `SegmentValueResolver` 与 `LabelValidator`，全部 6 项 P2 转换/校验结果与桌面端一致；SDK 固定流水号模式继续只读、不消耗也不写回 `SerialProgress`（含 `CopiesUsed`）。
- **错误码补充**：非法正则表达式或互斥参数返回 `TemplateCorrupted`；正则匹配超时、字符模板/输入掩码不匹配或变量偏移非整数/溢出返回 `DataTypeMismatch`；变量偏移直接或间接循环引用返回 `ObjectReferenceInvalid`。所有错误均对外脱敏。
- **待验证范围**：Windows 10 独立回归、物理打印机实打与跨会话/两机场景尚未执行。

## 7. 全局数据源与 4 码版本号说明（`T2.13` 草稿，待实机与两机验证）

- **4 码版本号联动（`REQ-VER-01`）**：自 `T2.13` 起软件与 `AutoLabel.Sdk` 统一采用 4 码版本号 `Major.Schema.Patch1.Patch2`（当前为 **`1.6.0.0`**），其中第 2 码严格对应支持的 `.albl` 最高格式版本（`6 = v6`）。
- **全局数据源契约（`REQ-DES-11` / `REQ-SDK-02/03`）**：
  - `TemplateFieldInfo` 新增 `bool IsGlobal` 字段标识该字段是否来自全局数据源库（默认 `false` 兼容旧调用方）。
  - `AutoLabelClient` 构造函数、`SdkPrintRequest` 与 `SdkPreviewRequest` 均支持可选 `GlobalDataSourceStorePath` 覆写默认路径（`%LocalAppData%\AutoLabel\global-data-sources.json`）。
  - SDK 传值按字段名大小写不敏感覆盖且**绝不写回全局库上次输入值，绝不推进全局流水号进度**。
- **新增错误码**：模板引用了本机全局数据源库中不存在的 ID 时，打印与严格预览返回 `GlobalDataSourceNotFound`（`GLOBAL_DATA_SOURCE_NOT_FOUND`）并停止；非严格预览（`StrictValidation = false`）记录该错误并继续出图。
- **待验证范围**：Windows 10 独立回归、真实两机跨机分发与物理打印机实打待补验。


### T2.16 `.albl` v7（斜向分隔线）与 1.7.0.0 版本联动（草稿，待 Win10/物理机补验）
- **版本与兼容**：`AutoLabel.Sdk` 随核心升级为 4 码版本号 `1.7.0.0`（`Minor == TemplateManifest.MaxSupportedSchemaVersion == 7`）；仅包含斜向分隔线的模板按需升至 `v7`，历史 `v1`~`v6` 及纯水平/垂直线模板保持原版本不变，高于 `v7` 或损坏模板严格 fail-closed 拒绝。
- **双目标渲染一致**：`RenderPreviewAsync`（全尺寸预览与缩略图）在 `.NET Framework 4.7.2`（x86/x64）与 `.NET 10` 下均无 UI 一致渲染 20 种形状与四向分隔线，且不写回模板或运行态；待 Win10 冷机与真实物理设备补验。

### T2.22 `.albl` v10（文本属性 P0）与 `0.10.0.0` 版本联动（草稿，待 Win10/物理机补验）
- **版本与兼容**：`AutoLabel.Sdk` 随核心升级为 4 码版本号 `0.10.0.0`（`Major = 0`, `Minor == TemplateManifest.MaxSupportedSchemaVersion == 10`）；仅启用文本 P0 特性（下划线/删除线/字宽缩放/字距/反白/垂直对齐/Auto Fit/1bpp 边框）的模板按需升版至 `v10`，未启用时维持 `v1`~`v9` 零漂移，`v11+` 与损坏包 fail-closed 拒绝。
- **双目标渲染与校验一致**：`AutoLabelClient`（`.NET Framework 4.7.2` x86/x64 与 `.NET 10`）默认接入 `SkiaTextOverflowEvaluator`，对 Auto Fit 触及下限仍溢出或边框内边距导致内容区坍缩在落盘与入队前统一返回 `TextOverflow`（`TEXT_OVERFLOW`），参数越界返回 `TemplateCorrupted`；无 UI 渲染与打印结果同桌面端 1bpp 一致，待物理热敏机实打 `TC-TXT-10` 补验。


## 标签层与条件打印兼容（Schema v11 / `0.11.0.0`）

- **零破坏双目标兼容**：`AutoLabel.Sdk`（`.NET Framework 4.7.2` x86/x64 与 `.NET 10`）无新增破坏性公共 API 变更。调用 `RenderPreviewAsync` 与 `PrintAsync` 时，自动遵循模板的层叠放顺序、`Never`（预印跳过）与 `Conditional`（按传入 `FieldValues` 逐张评估 `PrintWhen` 规则）语义；`IsVisible` 与 `DesignOpacity` 仅作用于桌面设计画布，不影响 SDK 预览与打印输出。
- **校验与只读红线**：不打印层或条件为假层内的缺失字体与元素溢出不阻断 SDK 预览/打印；非法层定义或无效 `PrintWhen` 规则在加载与校验阶段 fail-closed 返回稳定脱敏 `AutoLabelErrorCode`（如 `TemplateCorrupted`），SDK 仍保持只读不写回模板运行态。

## 8. 扩展条码码制与 Schema v12（`T2.27` 草稿，待实机扫码补验）

- **19 种支持码制**：在原有 12 种基线码制基础上新增 7 种 `ZXing.Net` 开箱码制：`Gs1QrCode`、`Aztec`、`Interleaved2Of5`、`Code93`、`Codabar`、`Msi`、`Plessey`；SDK 无 UI 进程内在 `.NET Framework 4.7.2`（x86 与 x64）及 `.NET 10` 下均可直接渲染与预览。
- **兼容与按需升版**：仅当模板使用上述 7 种新码制或新增专属属性（`AztecErrorCorrectionPercent` / `AztecLayers` / `CodabarStartChar` / `CodabarStopChar` / `ItfIncludeCheckDigit`）时，保存按需升至 **Schema v12**（软件版本 `0.12.0.0`）；既有 v1～v11 模板零漂移，v13+ 模板 fail-closed 返回 `TemplateVersionUnsupported`。
- **待验证范围**：物理热敏打印机实打与实体扫码枪逐码实测待现场补验，正式交付前须完成实机验证。

### T2.32 打印通道字段增量（向后兼容，草稿待实机补验）
- `AutoLabel.Core.Validation.PrinterMediaInfo` 新增公开枚举属性 `PrintChannel`（类型 `PrintChannelKind`：`WindowsDriver = 0` / `ZplRaw = 1` / `TsplRaw = 2`），默认值为 `WindowsDriver`，完全向后兼容 `.NET Framework 4.7.2`（x86/x64）与 `.NET 10` 既有调用方，不改变既有打印提交或 RAW 零写入安全回退行为。


## T4.6 `LabelCraft.Sdk` 全量命名空间更名与 `.lcf`/`.albl` 兼容说明（2026-12-24 草稿）

- **命名空间与类型变更**：原 `AutoLabel.Sdk` / `AutoLabelClient` / `AutoLabelErrorCode` / `AutoLabelException` 全量更名为 **`LabelCraft.Sdk`** / **`LabelCraftClient`** / **`LabelCraftErrorCode`** / **`LabelCraftException`**；继续保持零 UI、零 Velopack 依赖，完整兼容 `.NET Framework 4.7.2`（x86 & x64 双原生 `libSkiaSharp.dll`）与 `.NET 10`。
- **模板路径兼容**：SDK 所有加载、预览、缩略图与打印接口同时支持 `.lcf` 与旧版 `.albl` 模板文件，原有 `.albl` 产线模板无需转换即可继续调用。
