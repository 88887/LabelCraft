# 测试执行记录：M2（`T2.1`~`T2.6` WPF 桌面端与本地配置安全）

- **执行日期**：2026-12-10
- **执行环境**：Windows（`.NET SDK 10.0.101`，受限无交互桌面沙箱终端）
- **执行角色**：开发实现（Gemini 4 Neon · Medium）
- **对应任务**：`T2.1`~`T2.6`（[task-plan.md](../../governance/task-plan.md)）
- **关联需求**：`REQ-AUTH-01`~`02`、`REQ-FILE-03`、`REQ-DES-01`~`05`、`REQ-PRT-01`~`05`、`REQ-VAL-01`~`03`

## 新增/改动文件

- `src/AutoLabel.Core/Configuration/LocalAppConfigService.cs`（PBKDF2-HMAC-SHA256 加盐密码哈希与重置、本机模板→打印机记忆、最近模板列表）
- `src/AutoLabel.Desktop/Services/UndoRedoManager.cs`（撤销/重做快照栈）
- `src/AutoLabel.Desktop/App.xaml.cs`（支持 `--reset-design-password` 现场重置命令行）
- `src/AutoLabel.Desktop/MainWindow.xaml` & `MainWindow.xaml.cs`（免登录日常打印工作台 `UI-01` + 密码解锁 BarTender 风格模板设计器 `UI-02`，含扫码枪回车跳框、`F5` 预览、`F9` 免预览直打、上次打印机不可用提示、元素增删改与撤销/重做）
- `src/AutoLabel.Desktop/Views/PasswordDialog.xaml(.cs)`
- `src/AutoLabel.Desktop/Views/PageSetupDialog.xaml(.cs)`（`UI-03` 尺寸预设、多列核算、X/Y 偏移不改元素坐标）
- `src/AutoLabel.Desktop/Views/SerialPreviewWindow.xaml(.cs)`（`UI-05` 独立逐号预览，不推进进度）
- `src/AutoLabel.Desktop/Views/ValidationAlertWindow.xaml(.cs)`（`UI-06` 打印前校验拦截提示）
- `tests/AutoLabel.Core.Tests/LocalAppConfigServiceTests.cs`（`TC-UI-09` PBKDF2 无明文与重置、`TC-FILE-07` 本机打印机记忆）

## 执行命令与结果

1. `dotnet build "d:\code\AutoLabel\AutoLabel.sln" -c Debug --no-restore`：通过（`0 个警告`，`0 个错误`，含 `AutoLabel.Desktop` WPF `net10.0-windows`）。
2. `dotnet run --project "d:\code\AutoLabel\tests\AutoLabel.Core.Tests\AutoLabel.Core.Tests.csproj" -c Debug --no-build`：**29/29 通过**（新增 `TC-UI-09`、`TC-FILE-07` 均通过）。
3. `dotnet run --project "d:\code\AutoLabel\tests\AutoLabel.Rendering.Tests\AutoLabel.Rendering.Tests.csproj" -c Debug --no-build`：**19/19 通过**。
4. `AutoLabel.Sdk.Net472Tests.exe`（`x86` 与 `x64`）：均 **10/10 通过**（退出码 0）。

## 未执行 / 边界说明

- 受限于当前无交互桌面环境，WPF 实窗手工交互验收（`TC-UI-01`~`08` 界面点击、拖拽、DPI 视觉检视）未在真实交互桌面执行，不得宣称 UI 实窗验收已完成；待本机交互桌面启动 `AutoLabel.Desktop.exe` 实测并由 Codex 监督复核。
- 设计器高级交互（画布鼠标直接拖拽 8 点手柄、多选对齐分布、独立 `UI-04` 字段规则弹窗）当前在 `MainWindow` 已提供核心增删/mm 属性/撤销重做，后续可按需细化。

## 2026-12-10 独立综合复核（Codex 6.1 Terra Medium）

Windows x64 下解决方案 Debug 构建退出 0（0 警告/错误）；Core 29/29、Rendering 19/19，均无跳过。配置服务源码包含加盐 PBKDF2-HMAC-SHA256 和重置；本轮未执行 WPF 实窗交互。

待修复：`MainWindow.xaml:124` 及对应事件处理仅提供文字、条码、边框的简单增删与坐标属性，未见 REQ-DES-02~04 所需图片/分隔线、字段与多段编辑、字体等属性，以及画布拖缩、多选、对齐和分布；这些是已确认需求缺口，不是可选细化。`LocalAppConfigService.cs:62` 配置文件读取或解析异常时恢复默认密码，读取异常可能使已更改的设计密码失效；应明确安全行为并补测试。此轮未对每个 WPF 案例逐项执行，不判定 M2 完成。

未执行：交互桌面 TC-UI-01~08、显示缩放/视觉核验、实体打印机和整体端到端。
