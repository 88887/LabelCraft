# 执行记录：波次 1–3 对标 BarTender 补齐（T2.28 / T2.29 / T2.30，2026-12-22）

## 1. 范围与基线信息

- **执行范围**：按用户 2026-12-22 明确确认的边界（排除 Excel/CSV 导入、外部数据库、VBScript/公式引擎、RFID 与企业套件），依次完成：
  - **波次 0**：收口 `T2.8-P2`（修复 `BarcodeHriFormatter.cs` 分段 HRI fail-closed 缺陷并获 Terra R5 通过）、`T2.26`（Terra R4 通过）、`T2.8-RC1`（Terra 终审通过），新增并跑通虚拟打印机全链路验证 `VirtualPrinterEndToEndVerificationTests`。
  - **波次 1（`T2.28` · Schema v13 / `0.13.0.0`）**：画布交互与对象管理对标 BarTender 补齐——对象编组/取消编组、9 宫格定位锚点（动态内容锚点固定）、设计态参考线及吸附、同类型格式刷、Z-Order 叠放顺序、右键菜单接线、任意角度旋转（`0°～360°`，正交角保持原生路径，非正交角 ZPL 自动回退 1bpp `^GFA`）；经 Terra R1 发现角度舍入边界缺陷并修复后，获 Terra R2 终审通过。
  - **波次 2（`T2.29` · Schema v14 / `0.14.0.0`）**：文本与排版对标 BarTender 补齐——段落两端对齐（`Justify`）、首行/左右缩进、段间距、`Error`/`Clip`/`Ellipsis` 溢出策略、真正东亚竖排文字（自上而下、列从右至左）、表格/布局网格对象（`TableElement`，支持行列合并、边框/反白、单元格数据源绑定与重叠合并 fail-closed 校验）、富文本段级样式覆写与上下标（两阶段动态行高布局与严格溢出/省略号处理）、圆弧路径文字及 ZPL 1bpp 光栅自动回退；经 Terra R1/R2 发现富文本溢出与动态行高/段间距省略号问题并修复后，获 Terra R3 终审通过。
  - **波次 3（`T2.30`）**：图片 1bpp 半色调抖动引擎（Threshold / Floyd-Steinberg / Ordered Bayer 4×4 + 亮度/对比度/反色）、日期高级编码表（ISO 8601 周数、儒略日、自定义年月字母映射）与作业元数据、EPL2 & CPCL 热敏指令生成器与设备参数透传（浓度/速度/切刀）。
- **基线提交**：`d1c90e032cc8a155891885366157b47b53e41d28`（分支 `main`，完整保留工作区既有并行改动，未擅自 commit/push）
- **环境**：Windows 11 x64、.NET SDK 10.0.1、.NET Framework 4.7.2（x64 & x86）、本机虚拟打印机环境（`Microsoft Print to PDF` / `OneNote (Desktop)` / 虚拟 ZPL & TSPL 传输）。

## 2. 最终全量自动化与虚拟打印机验证结果

| 测试项目 / 套件 | 命令 | 结果 | 说明 |
| --- | --- | --- | --- |
| 全方案构建 | `dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` | **通过（0 错误）** | Schema v14 / `0.14.0.0` 全项目编译通过 |
| `AutoLabel.Core.Tests` | `dotnet test AutoLabel.sln -c Debug --no-build --verbosity minimal` | **通过（152/152）** | 含 `CanvasInteractionV13Tests`（3/3）、`TypographyV14SchemaAndValidationTests`（2/2） |
| `AutoLabel.Rendering.Tests` | 同上 | **通过（137/137）** | 含 `VirtualPrinterEndToEndVerificationTests`（1/1）、`CanvasAnchorAndRotationRenderingTests`（3/3）、`TypographyV14RenderingAndPrintTests`（3/3）、`Wave3DitheringDateCodeAndThermalLanguagesTests`（3/3） |
| `AutoLabel.Desktop.Tests` | 同上 | **通过（262/262）** | 含 `CanvasGroupFormatPainterAndGuidesTests`（2/2）及全部 UI 回归 |
| `AutoLabel.Mcp.Tests` | 同上 | **通过（37/37）** | MCP 协议与工具零回归 |
| `AutoLabel.Ai.Tests` | 同上 | **通过（17/17）** | AI 标签助手零回归 |
| `AutoLabel.Sdk.Net472Tests` x64 | `dotnet build ... -t:Rebuild -p:PlatformTarget=x64 -o artifacts\net472-x64 && ...exe` | **通过（0 警告 0 错误）** | `IntPtr.Size=8`，25/25 + 4 专项全过 |
| `AutoLabel.Sdk.Net472Tests` x86 | `dotnet build ... -t:Rebuild -p:PlatformTarget=x86 -o artifacts\net472-x86 && ...exe` | **通过（0 警告 0 错误）** | `IntPtr.Size=4`，25/25 + 4 专项全过 |

## 3. 独立复核结论（Codex 6.1 Terra Medium）

- **波次 0**：`T2.8-RC1` 通过、`T2.26`（R4）通过、`T2.8-P2`（R5）通过。
- **波次 1（`T2.28`）**：R1 发现 `SetRotationAngle` 舍入边界缺陷，修复并补齐 5 组边界测试后，**Terra R2 终审通过**。
- **波次 2（`T2.29`）**：R1/R2 发现富文本溢出、动态行高与段间距省略号边界问题，修复并补齐回归测试后，**Terra R3 终审通过**。
- **波次 3（`T2.30`）**：R1 指出 CPCL 缺 `CUT`、未接入生产路径与真 1bpp 位打包；已补齐 `CUT` 透传、`Epl2PrintBackend`/`CpclPrintBackend`、`PackTo1BppBytes` 及 `SkiaLabelRenderer.DrawImage` 生产抖动集成，**Terra R2 终审通过**（`t2-30-review-terra-r2`，定向 3/3、Rendering 全量 137/137 通过）。

## 4. 环境边界与未替代项说明

- 本轮全部打印测试均基于**虚拟打印机与虚拟传输环境**完成，不冒充物理热敏实机尺测（`TC-HW-01~05`）、Win10/11 多档 DPI 人工交互实窗或两机共享断网实机验证；相关实机验收条目保留在全局待验清单中。
