# 执行记录：波次 0 存量阻塞项终审收口与虚拟打印机全链路验证（2026-12-22）

## 1. 任务与基线信息

- **范围**：按用户 2026-12-22 指令执行波次 0：1) 解除 `T2.8-P2`、`T2.26`、`T2.8-RC1` 阻塞并完成独立终审复核；2) 在本机虚拟打印机环境完成 GDI / ZPL / TSPL 全链路打印验证。
- **基线提交**：`d1c90e032cc8a155891885366157b47b53e41d28`（分支 `main`，保护工作区已有并行改动）
- **环境**：Windows 11 x64、.NET SDK 10.0.1、.NET Framework 4.7.2（x64 / x86）、本机虚拟打印机 `Microsoft Print to PDF` / `OneNote (Desktop)` / `Zebra ZT410 (300 dpi)` 驱动。
- **环境边界说明**：本记录所有打印验证均在**虚拟打印机与虚拟传输环境**完成，严格区分于物理热敏实机尺测与真机扫码。

## 2. 全量自动化基线与虚拟打印机验证结果

| 项目 / 用例 | 命令 | 结果 | 说明 |
| --- | --- | --- | --- |
| 全方案构建 | `dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` | 通过（0 错误） | 原 `MergedTitleBarUiTests.cs` 与 `ZXingBarcodeEncoder.cs` 外部编译阻塞均已解除 |
| `AutoLabel.Core.Tests` | `dotnet test AutoLabel.sln -c Debug --no-build --verbosity minimal` | 通过（147/147） | 0 失败 0 跳过 |
| `AutoLabel.Rendering.Tests` | 同上 | 通过（127/127） | 0 失败 0 跳过 |
| `AutoLabel.Desktop.Tests` | 同上 | 通过（260/260） | 0 失败 0 跳过 |
| `AutoLabel.Mcp.Tests` | 同上 | 通过（37/37） | 0 失败 0 跳过 |
| `AutoLabel.Ai.Tests` | 同上 | 通过（17/17） | 0 失败 0 跳过 |
| `AutoLabel.Sdk.Net472Tests` x64 | `dotnet build ... -p:PlatformTarget=x64 -o artifacts\net472-x64 && ...exe` | 通过（25/25 + 4 专项） | `IntPtr.Size=8`，含 `TC-LYR-08`/`TC-MIG-06`/`TC-GDS-12`/`TC-BC-24` |
| `AutoLabel.Sdk.Net472Tests` x86 | `dotnet build ... -p:PlatformTarget=x86 -o artifacts\net472-x86 && ...exe` | 通过（25/25 + 4 专项） | `IntPtr.Size=4`，同上 |
| 虚拟打印机全链路验证 | `dotnet test tests\AutoLabel.Rendering.Tests\AutoLabel.Rendering.Tests.csproj --no-restore -- --filter-class "*VirtualPrinterEndToEndVerificationTests*"` | 通过（1/1，2.1s） | 真实 Windows 虚拟打印机驱动探测 + `PreviewPrintController` 零弹窗 GDI 2 排渲染 + 虚拟 ZPL 300 DPI `^GFA` + 虚拟 TSPL 203 DPI `BITMAP` + 多列/条码P2/Aztec/文本P0/条件层/流水号先原子落盘队列失败不回退 |

## 3. 存量阻塞项独立终审复核记录（Codex 6.1 Terra Medium）

- **T2.8-RC1**：终审**通过**（`t2-8-rc1-review-terra-final`）。
- **T2.26**：终审**通过**（`t2-26-review-terra-r4`，Desktop 定向 `DataSourceDescriptionAndUppercaseUiTests` 2/2 通过）。
- **T2.8-P2**：R4 发现 `BarcodeHriFormatter.cs:35` 在存在隐藏分段且 `resolvedSegmentValues` 缺失或数量不匹配时回退 `defaultHri` 存在泄漏风险；已修复为 fail-closed 返回空串并补齐 3 项回归断言，Terra R5 终审**通过**（`t2-8-p2-review-terra-r5`，`BarcodeP2RenderingAndZplTests` 8/8 通过）。
