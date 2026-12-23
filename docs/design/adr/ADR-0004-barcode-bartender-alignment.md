# ADR-0004：条码与二维码对齐 BarTender 2016（尺寸 X 驱动、12 码制特殊选项与可读性）

- **状态**：已采纳（2026-12-14，对应任务 `T2.8`）
- **关联需求**：`REQ-DES-02`、`REQ-DES-03`、`REQ-DES-04`、`REQ-VAL-02`、`REQ-VAL-03`、`REQ-ACC-01`
- **前置决策**：[ADR-0002](ADR-0002-windows-desktop-printing.md)（1bpp 设备 DPI 保真渲染）、[ADR-0003](ADR-0003-data-source-substrings.md)（`.albl` Schema v3 按需升版）

## 1. 背景与差距

AutoLabel 早期条码实现（`T1.6` / `T2.4`）仅在 `BarcodeElement` 上提供 `Symbology`、`ShowHumanReadableText`、`HriPosition`（上/下）、`HriFontSizePt`、`HriFontFamily`，并以画布外框 `WidthMm × HeightMm` 自动拉伸模块像素，二维码纠错固定硬编码 `M`、UTF-8，缺少本机 BarTender 2016 R3（`11.0.3.3094`）「条形码属性」中的核心能力：
1. **缺少 `尺寸(X)` 模块宽度驱动**：变长变量或流水号导致条码模块忽粗忽细，无法像 BarTender 那样固定单模块物理宽度（如 `0.40 mm`）让符号随模块数自然伸缩。
2. **缺少「符号体系特殊选项」**：无法配置 QR Code 版本/掩码/开始模式/纠错（L/M/Q/H）/文本编码、Data Matrix 形状/固定尺寸/Macro 05·06 前缀、PDF417 纠错/行列/行高/截短、Code 128 代码集（Auto/A/B/C）、Code 39 Full ASCII 与 Mod 43 检验位、ITF-14 保护框及 EAN/UPC 延伸防护条。
3. **「符号体系」与「可读性」混为一页**：二维码新建时未默认关闭 HRI，且缺少 HRI 对齐、偏移、粗斜体及隐藏检验位/显示起止符 `*`/GS1 括号格式。

用户已于 2026-12-14 确认：覆盖首期 12 种基线码制核心 BT 对齐；上线前无需背负旧 `.albl` 零漂移包袱；本次授权跳过 Stitch 直接按本机 BarTender 2016 R3 布局落地 WPF（`UI-08` 原图保留待补）。

## 2. 决策内容

### 2.1 `BarcodeElement` 领域模型扩展与 `.albl` Schema 契约

在 `AutoLabel.Core.Models.BarcodeElement` 上新增可选（默认省略 JSON 序列化）属性：
- **尺寸配置**：
  - `double? XDimensionMm`：非空（`> 0`）时为 BarTender 默认「固定 `尺寸(X)` 模式」（新建一维码默认 `0.30 mm`，新建二维条码默认 `0.40 mm`）；为 `null` 时表示「自动适应外框（Auto-fit）」模式（兼容既有代码构造与固定格防撑破场景）。
  - `double? WideToNarrowRatio`：双宽一维码（Code 39、ITF-14）宽窄条比例，`null` 表示 `自动`（默认按 `2.5` 渲染），显式范围 `2.0` ~ `3.0`（步进 `0.1`）。
- **QR Code 特殊选项**：
  - `int? QrVersion`（`null`=自动，或 `1`~`40`）、`int QrModel`（固定 `2`，ISO/IEC 18004 标准 Model 2）、`int? QrMaskPattern`（`null`=自动，或 `0`~`7`）、`QrStartMode QrStartMode`（`Auto` / `Numeric` / `Alphanumeric` / `Binary` / `Kanji`）、`QrErrorCorrectionLevel QrErrorCorrection`（默认 `M`，支持 `L` / `M` / `Q` / `H`）、`BarcodeTextEncoding TextEncoding`（`Utf8` / `Gb2312` / `ShiftJis` / `Iso8859_1`；QR 在 `Binary` 模式开放选择，`Kanji` 固定 `ShiftJis`，其余按标准联动）。
- **Data Matrix / GS1 DataMatrix 特殊选项**：
  - `DataMatrixShapeMode DataMatrixShape`（`AutoSquare` / `AutoRectangle` / `FixedSize`）、`int? DataMatrixFixedWidth` & `int? DataMatrixFixedHeight`（ECC 200 标准正方形 `10×10`~`144×144` 与矩形 `8×18`~`16×48`）、`DataMatrixPrefixMode DataMatrixPrefix`（`None` / `Macro05` / `Macro06` / `Gs1Fnc1` / `ReaderProgramming`；`Gs1DataMatrix` 固定 `Gs1Fnc1`）、共用 `TextEncoding`。
- **PDF417 特殊选项**：
  - `int? Pdf417ErrorCorrectionLevel`（`null`=自动，默认按 ZXing 标准 `2`，或显式 `0`~`8`）、`int? Pdf417Columns`（`null`=自动，或 `1`~`30`）、`int? Pdf417Rows`（`null`=自动，或 `3`~`90`）、`int Pdf417RowHeightMultiplier`（`1`~`10`，默认 `3` 即 `3X`）、`bool Pdf417Compact`（截短 Compact PDF417）、共用 `TextEncoding`。
- **一维码特殊选项**：
  - `Code128CodeSetMode Code128CodeSet`（`Auto` / `CodeSetA` / `CodeSetB` / `CodeSetC`；适用于 Code 128 与 GS1-128）。
  - `bool Code39FullAscii`（默认 `false` 即 Regular 43 字符；`true` 将全 ASCII 编码为 Code 39 双字符序列）、`bool Code39IncludeCheckDigit`（Mod 43 检验位，默认 `false`）。
  - `Itf14BearerBarMode Itf14BearerBar`（`None` / `TopBottom` / `Rectangle`，线宽按 `2X` 绘制）。
  - `bool EanUpcExtendGuardBars`（EAN-13/8、UPC-A/E 防护条向下延伸开关，默认 `false` 保全既有紧凑框，开启时数据条底部预留 `5X` 延伸基准条）。
- **可读性（HRI）扩展**：
  - `TextAlignment HriAlignment`（默认 `Center`，支持 `Left` / `Center` / `Right`）、`double HriOffsetXMm`、`double HriOffsetYMm`、`bool HriIsBold`、`bool HriIsItalic`、`bool HriHideCheckDigit`（Code 39 / EAN / UPC / ITF-14）、`bool HriShowStartStop`（Code 39 前后 `*`）、`bool HriGs1Parentheses`（GS1-128 / GS1 DataMatrix 人眼可读圆括号展示，默认开启当源含括号或勾选时格式化）。
- **按需升版**：当 `BarcodeElement.UsesBtBarcodeFeatures` 为 `true` 时，`TemplateManifest.ComputeRequiredSchemaVersion` 返回 `3`（复用现有 `MaxSupportedSchemaVersion = 3`，不破坏既有 `v1`/`v2` 回归及 `v4+` fail-closed 门禁）；`LabelValidator` 对越界版本号、掩码、比例、行列数、非正 `XDimensionMm` 统一返回 `TemplateCorrupted`。

### 2.2 编码、跨框架字符集与 1bpp 像素保真渲染

1. **双目标字符集支持与非冗余 ECI 规则（`net472` x86/x64 & `net10.0`）**：
   - `AutoLabel.Rendering` 引入离线缓存已就绪的 MIT 官方包 `System.Text.Encoding.CodePages`（`5.0.0`），在编码器静态初始化中幂等调用 `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)`，确保 `.NET 10` 与 `.NET Framework 4.7.2`（x86/x64）在 `GB2312 (936)`、`Shift-JIS (932)`、`ISO-8859-1 (28591)` 与 `UTF-8` 下行为 100% 一致；当输入包含目标字符集无法编码的字符时（预检无损往返或 `EncoderExceptionFallback`），严格抛出 `AutoLabelErrorCode.BarcodeDataInvalid`。
   - **对齐本机 BarTender 2016 R3 的 ECI 触发边界**：当生效编码为 `ISO-8859-1`，或生效编码为 `UTF-8` 且编码载荷全部属于 7-bit ASCII（`c <= 0x7F`）时，**不向 ZXing 传入 `CHARACTER_SET` 提示**，从而不注入多余的 `ECI 000026` 头（保证纯 ASCII Data Matrix 保持 `]d1` 与紧凑模块尺寸、Data Matrix `Macro 05/06` 首码字保持标准 `236/237`，纯 ASCII QR Code 保持 `]Q1` 不膨胀版本）；仅当 `UTF-8` 载荷包含非 ASCII 字符（`> 0x7F`）或显式指定 `GB2312` / `Shift-JIS` 时才写入对应 `CHARACTER_SET` ECI。
2. **`ZXingBarcodeEncoder` 扩展契约**：
   - 新增 `Encode(BarcodeElement element, string data)`（保留原 `Encode(BarcodeSymbology, string, string?)` 重载以兼容调用方）。
   - **QR Code**：校验 `QrStartMode`（`Numeric` 仅 `0-9`；`Alphanumeric` 仅 ISO 45 字符集；`Kanji` 校验 Shift-JIS 双字节汉字区段），透传 `QR_VERSION`、`QR_MASK_PATTERN`、`ERROR_CORRECTION`、`CHARACTER_SET`；固定版本容量不足时捕获并映射为清晰的 `BarcodeDataInvalid`。
   - **Data Matrix / GS1 DataMatrix**：映射 `DATA_MATRIX_SHAPE` 与 `MIN_SIZE`/`MAX_SIZE`（固定尺寸不容纳数据时抛 `BarcodeDataInvalid`）；`Macro05`/`Macro06` 自动封装 `[)>\x1E05\x1D...\x1E\x04` / `[)>\x1E06\x1D...\x1E\x04`（若数据已自带 `[)>\x1E` 头则不重复包裹）；`ReaderProgramming` 支持阅读器初始化前缀。
   - **PDF417**：映射 `ERROR_CORRECTION`（`0`~`8`）、`PDF417_DIMENSIONS`（列/行范围）、`PDF417_COMPACT`、`CHARACTER_SET`。
   - **一维码**：Code 128 支持 `FORCE_CODE_SET`（代码集 A/B/C 非法字符或奇数位纯数字不满足 C 集时明确报 `BarcodeDataInvalid`）；Code 39 支持 Full ASCII 转义与 Mod 43 检验位附加；EAN-13（12/13 位）、EAN-8（7/8 位）、UPC-A（11/12 位）、UPC-E（7/8 位）、ITF-14（13/14 位）统一支持「无检验位自动补算 + 含检验位严格核验（检验位不符报 `BarcodeDataInvalid` 而非静默放行）」；返回 `EncodedBarcodeMatrix` 同时携带最终 `EncodedPayload`、`DisplayHriText` 与 `CustomBarWidths`（供双宽码 `2.0`~`3.0` 比例精确渲染）。
3. **`SkiaLabelRenderer` 1bpp 渲染与画布尺寸联动**：
   - 当 `XDimensionMm > 0` 时：精确模块点数 `exactDots = XDimensionMm.Value / 25.4 * options.Dpi`，先经 `ValidateClarity` 校验最小模块点数（低于阈值抛 `BarcodeTooSmall`），再取整数 `modulePx = Math.Max(1, MmToDots(XDimensionMm.Value, options.Dpi))` 绘制模块（零亚像素抗锯齿）；PDF417 单行像素高为 `modulePx * Pdf417RowHeightMultiplier`；Code 39 / ITF-14 按窄单元 `modulePx`、宽单元 `Math.Max(modulePx + 1, (int)Math.Round(modulePx * ratio))` 绘制；ITF-14 按 `Itf14BearerBar` 绘制上下横线或完整矩形保护框；EAN/UPC 开启 `EanUpcExtendGuardBars` 时将起始/中间/终止防护条延伸。
   - 设计器与属性窗提供统一辅助计算 `BarcodeLayoutCalculator`：在固定 `尺寸(X)` 模式下，新建条码、切换码制/特殊选项、修改 `尺寸(X)`/`高度(H)` 或子字符串内容变化时自动将 `BarcodeElement.WidthMm`（二维同步 `HeightMm`）对齐至符号物理毫米尺寸；画布拖拽左右/四角控制点缩放时，反向换算更新 `XDimensionMm`（保留 2 位小数），一维码上下控制点更新 `HeightMm`，全链路单步可 `Ctrl+Z` 撤销。
4. **`ZplCommandGenerator` 同步**：
   - 同步映射 `XDimensionMm` → `^BY` 模块点数、QR 纠错级别 `H/Q/M/L` → `^FD<EC>A,...`、PDF417 `^B7` 参数及 HRI 开关/上方位置，消除固定硬编码。

## 3. 影响与风险控制

- **既有模板与测试兼容**：未设置 `XDimensionMm` 的历史模板与存量测试保持 `AutoFit` 路径及 `v1`/`v2` 版本号不变；所有新增枚举与可空属性使用安全默认值。
- **SDK x86/x64 兼容**：`System.Text.Encoding.CodePages` 为纯托管官方程序集，不影响 `libSkiaSharp.dll` x86/x64 双原生加载，仍须通过 `AutoLabel.Sdk.Net472Tests` x86 与 x64 双平台实测验证。

<a id="t28-p2-兼容与存储设计2026-12-16待实现"></a>
## T2.8-P2 兼容与存储设计（2026-12-16，待实现）

本节为当前设计目标，覆盖本文 P1 时点最大版本和旧阅读器的历史描述；当前基线 T2.7-P2 最高支持 v5，v6+ 拒绝。任一 T2.7-P2 或本节非默认属性触发 v5，其他情况仍按既有 v1～v4 最高需求计算；manifest 与 template 版本一致。缺失属性取下述默认，不新增语义变化；旧模板保存、预览、编码和打印须零漂移，含运行态不丢失。旧软件对 v5 的拒绝属于旧阅读器行为。

**精确模型**：`DataSegment.HriVisible: bool = true`；`BarcodeElement.InvertColors: bool = false`、`BarWidthReductionDots: int = 0`、`BorderEnabled: bool = false`、`BorderWidthMm: double = 0`、`BorderDashStyle: ShapeDashStyle = Solid`、`BorderCornerRadiusMm: double = 0`、`BorderPaddingMm: double = 0`、`PrintMethod: BarcodePrintMethod = Raster1Bpp`（另一枚举值 `Native`）。缺省值省略序列化；非默认任一字段触发 v5，即使边框关闭也保留已设置参数。点数是目标 DPI 的设备点，不换算为毫米或跨 DPI 维持物理宽度。值必须有限、非负；启用边框时线宽必须大于零，枚举必须有效，非法结构返回既有稳定错误码 `TemplateCorrupted`。不得改变现有 T2.7-P2 的版本判定。

**HRI**：先独立解析所有段并按原顺序拼接编码载荷，勾选只影响显示；总 HRI 开关优先，关闭时不显示任何字符。对被选段拼接的显示值应用既有码制格式；校验位隐藏只移除可见显示值中归属于原载荷末尾的检验位，若末段隐藏不得暴露或删除其他段字符；自动生成校验位仅在其来源末段可见且未勾选隐藏时显示。Code 39 起止符仅在至少一段可见且启用对应选项时添加；GS1 括号只对可见段内完整 AI 进行格式化，跨隐藏段或不完整 AI 保持可见原文，不生成或泄露隐藏内容。全选时与现有格式完全一致；全不选为空。

**1bpp 几何**：先按既有编码、DPI 与清晰度规则获得整数模块和各码制规定最小静区。反白时在符号及四周完整静区内先铺黑，再绘制白色原实模块；静区保持黑色。HRI 位于其预留区域，反白时白字及黑底，不能侵入静区。BWR 为每个连续实条总共削减 N 点，左侧取 floor(N/2)、右侧取余数，中心误差不超过半点；原空隙相应增宽，外尺寸不变。二维矩阵不适用 BWR，非零配置必须拦截而非忽略；每条削减后至少 1 dot，且仍需通过既有最小模块清晰度校验，否则 `BarcodeTooSmall`。保护条和起止条同样适用，不能越界。反白发生在削减之后，保持纯黑白无抗锯齿。

**边框**：对象外框包含线条、内边距、完整静区、符号及 HRI；从外向内依次为边框线、内边距、静区与符号，边框线不得侵占静区。圆角及线宽按设备 DPI 整数对齐，线型复用 T2.9，半径不超过外框短边一半，线宽与内边距必须能容纳完整内容；不足时阻止打印，不裁切、不缩静区。反白黑色保护区与边框分开，边框始终黑色，必要时由内边距隔离。

**通道**：驱动、预览和 SDK 始终使用相同 1bpp 光栅；`Native` 仅向支持的原生通道请求原生命令。ZPL 只有能精确表达码制、数据、HRI、静区、BWR 与边框全部配置时才使用原生命令；反白只有确认 `^FR` 作用域覆盖符号与完整保护区且顺序正确时可用，否则整对象 `^GFA` 1bpp 回退。原生无法等效时统一整对象回退，界面与手册说明实际通道和回退，不静默丢特性；其他原生通道亦遵守此规则。此设计尚需实机扫码、SDK 双架构及独立复核。


<a id="t227-扩展-7-种码制与-schema-v12"></a>
## T2.27 扩展 7 种码制与 Schema v12（2026-12-22）

本节为已确认方案，待实现与验证。新增 `BarcodeSymbology`：`Gs1QrCode = 12`、`Aztec = 13`、`Interleaved2Of5 = 14`、`Code93 = 15`、`Codabar = 16`、`Msi = 17`、`Plessey = 18`；`Is2DSymbology` 新增 `Gs1QrCode` 与 `Aztec`。

新增可选属性，默认值在 JSON 序列化时省略：`AztecErrorCorrectionPercent` 默认 23，范围 5..95；`AztecLayers` 为 null 时自动，-4..-1 为紧凑层、1..32 为标准层；`CodabarStartChar`、`CodabarStopChar` 默认 'A'，允许 A/B/C/D；`ItfIncludeCheckDigit` 默认 false，仅适用于 Interleaved2Of5。编码及校验须遵循各码制约束，非法数据和参数在打印前拦截；HRI 与实际编码、校验位及起止符保持一致。

`ExtendedBarcodesSchemaVersion = 12`、`MaxSupportedSchemaVersion = 12`，`Directory.Build.props` 版本升为 `0.12.0.0`。仅使用新码制或新属性时按需升 v12；旧 v1～v11 零漂移，v13 及以上 fail-closed。

渲染和打印保留设备 DPI 对齐、1bpp、静区及双宽规则；ZPL、TSPL 无法原生等效时对整个对象作 1bpp 回退，不拆分遗漏 HRI。原生 `.btw` 导出仅映射可等效的码制；不支持时明确降级或提示，不产出损坏文件。实机打印及迁移兼容须单独验证。
