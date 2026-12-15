# ADR-0005：边框扩展为工业常用形状图形库（BarTender 2016 对齐）

- **状态**：已采纳（2026-12-15，对应任务 `T2.9`）
- **关联需求**：`REQ-DES-02`、`REQ-DES-03`、`REQ-DES-10`、`REQ-VAL-02`、`REQ-ACC-01`
- **前置决策**：[ADR-0002](ADR-0002-windows-desktop-printing.md)（1bpp 设备 DPI 保真渲染）、[ADR-0003](ADR-0003-data-source-substrings.md)（`.albl` 按需升版）、[ADR-0004](ADR-0004-barcode-bartender-alignment.md)（BarTender 2016 R3 对齐基线）

## 1. 背景与调研依据

AutoLabel 早期版本仅通过 `RectElement` 提供矩形与圆角矩形描边边框（`StrokeThicknessMm` + `CornerRadiusMm`），缺少工业标签常见的圆形、圆环、三角形、梯形、菱形、多边形、十字形、禁止符、角标、箭头、圆弧/扇形与五角星等图形，且不支持虚线/点线样式、纯黑实心填充与几何参数微调。

经只读调研本机 BarTender 2016 R3（`11.0.3.3094`，`BtChs.dll` 字符串表 `34202`~`34273`、`2065`~`2075`、`8056`~`8060` 及对话框资源 `DLG#331`/`#6702`/`#7305`/`#7563`/`#7578`），并经用户 2026-12-15 确认，本轮按以下范围落地：
1. **图形范围**：采用精选工业常用集（5 大分类、20 个常用下拉预设，底层收敛为 18 个正交 `ShapeKind` 几何类型），全面支持 `0° / 90° / 180° / 270°` 四向旋转。
2. **1bpp 样式与可调几何参数**：在热敏黑白二值打印前提下支持描边线宽（mm）、虚线样式（实线/虚线/点线/点划线）、填充模式（无填充 / 黑色实心填充），以及各类图形对应的可调几何参数（边角半径、环内径比、梯形/平行四边形/十字/禁止符/角标比例、箭头长宽比与双向开关、正多边形边数、星形角数与内径比、圆弧起始角/扫描角/闭合方式）。
3. **工具栏入口与 Stitch 设计同步**：工具栏原「边框」按钮升级为「形状 ▾」分类下拉入口（保留 `AddRectElementBtn` 主放置按钮与 `T2.4-RC8` 定点放置体验），先完成 Stitch `UI-02` 与 `UI-08` 形状属性页设计同步再实施。

## 2. 决策内容

### 2.1 沿用并向后兼容扩展 `RectElement`

不新增平行元素类、不修改多态 JSON 鉴别符 `"rect"`，直接在 `AutoLabel.Core.Models.RectElement` 上向后兼容扩展形状属性（所有新增属性默认值省略序列化，确保历史 `.albl` `v1`/`v2`/`v3` 中的边框对象 100% 无损读取与原样渲染）：

- **`ShapeKind`（枚举，默认 `ShapeKind.Rectangle`）**：
  1. `Rectangle`（矩形；下含「正方形」等宽高下拉预设）
  2. `RoundedRectangle`（圆角矩形）
  3. `ChamferedRectangle`（斜角/切角矩形）
  4. `Ellipse`（椭圆；下含「圆形」等宽高下拉预设）
  5. `Ring`（圆环）
  6. `IsoscelesTriangle`（等腰三角形）
  7. `RightTriangle`（直角三角形）
  8. `Trapezoid`（梯形）
  9. `Parallelogram`（平行四边形）
  10. `Cross`（十字形）
  11. `Prohibition`（禁止符：外圆环 + 45° 斜杠）
  12. `CornerBrackets`（角标 / 四角定位框，非闭合）
  13. `LineArrow`（线箭头，非闭合，支持单向/双向）
  14. `BlockArrow`（块箭头，闭合，支持单向/双向）
  15. `Arc`（圆弧 / 扇形 / 半圆弦形）
  16. `Diamond`（菱形）
  17. `RegularPolygon`（正多边形，边数 `3`~`12`，新建默认 `6`）
  18. `Star`（星形，角数 `3`~`12` 默认 `5`）
  *(注：共 18 个枚举值 + 2 个等宽高预设「正方形」「圆形」构成下拉面板 20 项常用图形；「正方形」「圆形」落盘时分别映射为等宽高的 `Rectangle` 与 `Ellipse`，与 BarTender 2016 一致。)*
- **样式属性**：
  - `double StrokeThicknessMm`（默认 `0.3`；`!IsFilled` 时必须 `> 0`，`IsFilled` 时允许 `>= 0` 以支持纯实心无描边图形）。
  - `ShapeDashStyle DashStyle`（`Solid` / `Dash` / `Dot` / `DashDot`，默认 `Solid`）。
  - `bool IsFilled`（默认 `false`；`true` 表示 1bpp 纯黑色实心填充；对非闭合图形 `CornerBrackets`、`LineArrow` 及 `Arc` 的 `Open` 模式不生效且界面禁用填充切换）。
- **可调几何参数**（均带明确合法范围，缺省使用清晰工业默认比例）：
  - `double CornerRadiusMm`（既有属性，默认 `0.0`，范围 `>= 0`；适用于 `Rectangle`、`RoundedRectangle`、`ChamferedRectangle`，渲染时按 `min(w, h) / 2` 安全钳位）。
  - `double? InnerRatio`（范围 `0.10`~`0.90`；适用于 `Ring` 默认 `0.50`、`Star` 默认 `0.40`）。
  - `double? AdjustRatio1`（比例参数 1：适用于 `Trapezoid` 上底缩进比 `0.00`~`0.45` 默认 `0.20`、`Parallelogram` 倾斜比 `0.00`~`0.45` 默认 `0.20`、`Cross` 臂宽比 `0.10`~`0.80` 默认 `0.34`、`Prohibition` 环杠宽比 `0.05`~`0.35` 默认 `0.16`、`CornerBrackets` 角臂长比 `0.05`~`0.45` 默认 `0.25`、`LineArrow` 箭头长比 `0.10`~`0.60` 默认 `0.28`、`BlockArrow` 箭杆宽比 `0.15`~`0.85` 默认 `0.45`）。
  - `double? AdjustRatio2`（比例参数 2：适用于 `LineArrow` 箭头宽比 `0.15`~`1.00` 默认 `0.45`、`BlockArrow` 箭头长比 `0.15`~`0.70` 默认 `0.35`）。
  - `int? Sides`（整数 `3`~`12`：适用于 `RegularPolygon` 默认 `6`、`Star` 默认 `5`）。
  - `double? ArcStartAngleDeg`（范围 `0`~`360`，默认 `180`）与 `double? ArcSweepAngleDeg`（范围 `1`~`360`，默认 `180`）及 `ShapeArcClosure ArcClosure`（`Open` / `Pie` / `Chord`，默认 `Chord` 即半圆；仅适用于 `Arc`）。
  - `bool IsDoubleArrow`（默认 `false`，适用于 `LineArrow` 与 `BlockArrow`）。

### 2.2 `.albl` 按需升版与 Fail-Closed 兼容

- `TemplateManifest` 新增 `ShapeSchemaVersion = 4`，并将 `MaxSupportedSchemaVersion` 提升为 `4`；`v5+` 继续 fail-closed 抛出 `TEMPLATE_VERSION_UNSUPPORTED`。
- `RectElement.UsesExtendedShapeFeatures` 为 `true` 的判定条件：
  `ShapeKind != ShapeKind.Rectangle || DashStyle != ShapeDashStyle.Solid || IsFilled || InnerRatio.HasValue || AdjustRatio1.HasValue || AdjustRatio2.HasValue || Sides.HasValue || ArcStartAngleDeg.HasValue || ArcSweepAngleDeg.HasValue || ArcClosure != ShapeArcClosure.Chord || IsDoubleArrow`
  *(注：传统 `Rectangle` 仅配置 `StrokeThicknessMm` 与 `CornerRadiusMm` 时不触发 `v4` 升版，继续保持原有 `v1`/`v2`/`v3` 兼容落盘。)*
- `LabelValidator` 对形状元素执行严格参数校验：无效枚举、非有限数、未填充时 `StrokeThicknessMm <= 0` 或填充时 `< 0`、`CornerRadiusMm < 0` 或任意几何参数超出对应图形合法范围时，统一拦截并返回稳定错误码（`TemplateCorrupted`），阻止进入打印队列与修改流水号。

### 2.3 1bpp 矢量渲染与 ZPL 通道

- **统一几何构造器（`AutoLabel.Rendering.Shapes.ShapeGeometryBuilder`）**：在 `AutoLabel.Rendering` 中集中实现 18 种 `ShapeKind` 的 `SKPath` 构造与参数默认/钳位计算，保证设计期画布预览、逐号预览、桌面打印与 SDK（`net472` x86/x64 & `net10.0`）输出 100% 一致。
- **1bpp 保真描边与虚线**：`SkiaLabelRenderer` 关闭抗锯齿（`IsAntialias = false`），按目标 DPI 对齐整数描边像素；虚线样式按描边像素宽度生成清晰 `SKPathEffect.CreateDash` 间隔（`Dash: [4s, 2s]`、`Dot: [1s, 2s]`、`DashDot: [4s, 2s, 1s, 2s]`，最小 1 像素步进）；先填充（`SKPaintStyle.Fill`，`Ring` 与 `Prohibition` 采用 `SKPathFillType.EvenOdd` 保证中空区域严格留白）再描边（`StrokeThicknessMm > 0`），最终经 1bpp 二值化输出。
- **ZPL 原生通道（`ZplCommandGenerator`）**：实线矩形/圆角矩形继续生成原生 `^GB`（支持实心填充厚度与圆角系数）；实线正圆/椭圆生成 `^GC`/`^GE`；其余扩展图形或虚线样式通过 `SkiaLabelRenderer` 渲染单元素 1bpp 位图并编码为标准 ZPL `^GFA` 压缩/十六进制图形指令，保证与驱动打印一致。

### 2.4 设计器入口与属性窗交互

- **工具栏「形状 ▾」（`UI-02`）**：将原「边框」升级为单一合并按钮 `AddRectElementBtn`（文案「形状 ▾」），点击后展开 5 分类 20 项图标弹出面板并同步进入 `T2.4-RC8` 定点放置态（默认矩形，兼容既有 `TC-UI-16e`~`16h`），选定任一形状后更新当前记忆预设、关闭下拉并保持画布定点放置态，再次点击或按 `Esc`/右键取消。
- **属性窗与快速检查器（`UI-08` / `UI-02`）**：双击图形打开 `ElementPropertiesDialog`「形状属性」页（按 Stitch `UI-08` 三卡片分区：形状与几何参数、线条属性、填充属性，随 `ShapeKind` 动态显示对应几何参数与开放图形填充禁用态），同步主界面右侧快速属性栏与顶部快捷格式栏（线宽/线型/填充/旋转）；所有修改支持实时预览、单步 `Ctrl+Z` 撤销/重做与日常打印模式只读守卫。
- **对象命名**：新创建或未命名 `RectElement` 统一以「形状 1」「形状 2」编号（历史模板中已显式保存的自定义名称如「边框 1」原样保留不被覆盖）。

## 3. 风险与兼容控制

- **历史模板零回归**：未启用新形状特性的 `.albl` `v1`/`v2`/`v3` 文件打开、渲染、保存重开与原版本行为一致且不意外升版至 `v4`。
- **双目标 SDK 兼容**：全部几何算法与渲染位于 `netstandard2.0` 的 `AutoLabel.Core` / `AutoLabel.Rendering`，不引入额外第三方原生依赖，须通过 `AutoLabel.Sdk.Net472Tests`（x86 与 x64）与 `net10.0` 验证。
- **旋转与缩放一致性**：四向旋转沿用 `LabelElement.Rotation` 与既有 `90°/270°` 外框宽高互换策略，确保箭头、直角三角形、梯形与圆弧旋转后方向与外框严格对齐。
