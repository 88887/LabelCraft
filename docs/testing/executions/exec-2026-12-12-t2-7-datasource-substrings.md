# 测试执行记录 — T2.7 数据源子字符串灵活编排（2026-12-12）

- **执行日期**：2026-12-12
- **关联任务**：`T2.7`（`T2.7-a` / `T2.7-b` / `T2.7-c`）
- **关联需求**：`REQ-DES-06`、`REQ-DES-07`、`REQ-DES-08`、`REQ-DES-09`、`REQ-VAL-02`（扩展）
- **关联决策**：[ADR-0003](../../design/adr/ADR-0003-data-source-substrings.md)
- **执行环境**：Windows（本机开发环境，`.NET 10.0.1` x64 + `.NET Framework 4.7.2` x64），无头/STA 自动化测试；**未执行** Windows 10/11 真实交互桌面实窗与真实打印机实打。
- **流程偏离说明**：
  1. 本次任务拆解与实现复核均在当前线程完成，未委派 `DeepSeek-V4.1-Flash（High）` 独立拆解与复核；
  2. 按用户 2026-12-12 明确指令跳过 Stitch，`UI-08` 设计稿待补（已在 `docs/design/ui-coverage.md` 显式登记）。

## 编译与测试命令及实际结果

| 检查项 | 命令 | 结果 | 说明 |
| --- | --- | --- | --- |
| 全解决方案编译 | `dotnet build AutoLabel.sln --no-restore -m:1 -p:BuildInParallel=false` | **通过（0 警告 0 错误）** | 全 11 个工程（含 `net472` 与 `net10.0-windows`） |
| `AutoLabel.Core.Tests` | `tests\AutoLabel.Core.Tests\bin\Debug\net10.0\AutoLabel.Core.Tests.exe` | **39 / 39 通过** | 含新增 `DataSourceSubstringTests`（`TC-DS-01`~`TC-DS-06`）与适配后的 `TC-FILE-10`（v1/v2 不匹配 `TemplateCorrupted` + v3 拒绝 `TemplateVersionUnsupported`） |
| `AutoLabel.Rendering.Tests` | `tests\AutoLabel.Rendering.Tests\bin\Debug\net10.0\AutoLabel.Rendering.Tests.exe` | **19 / 19 通过** | `SkiaLabelRenderer` 改走 `ResolveElementContent` 无回归 |
| `AutoLabel.Sdk.Net472Tests` | `tests\AutoLabel.Sdk.Net472Tests\bin\Debug\net472\AutoLabel.Sdk.Net472Tests.exe` | **14 / 14 通过** | `.NET Framework 4.7.2` x64 回归全通过 |
| `AutoLabel.Desktop.Tests` | `tests\AutoLabel.Desktop.Tests\bin\Debug\net10.0-windows\AutoLabel.Desktop.Tests.exe` | **138 / 138 通过** | 首次全量 137/138（`TC-DS-07` 测试变量持有撤销前旧模板引用），修正后 `DataSourceSubstringUiAndPipelineTests` 2/2 通过 |

## 案例覆盖与未执行项

- **自动化已通过**：`TC-DS-01`、`TC-DS-02`、`TC-DS-03`、`TC-DS-04`、`TC-DS-05`、`TC-DS-06`、`TC-DS-07`（STA 无头自动化）、`TC-DS-08`（模拟队列流水线与 `SdkFixedSerial`）。
- **未执行 / 待补**：
  - `UI-08` 真实交互桌面实窗视觉与鼠标/右键菜单操作验证；
  - `UI-08` Stitch 设计稿回补；
  - `DeepSeek-V4.1-Flash（High）` 独立监督复核；
  - 真实热敏打印机实打、两机共享断网及整体现场门禁（同 M4 现场验收）。
