# T2.7-RC4 开发前基线、Stitch 同步与文档核查记录（2026-12-15）

- **时间**：2026-12-15 08:03 ~ 08:13（UTC+8）
- **任务与范围**：`T2.7-RC4`（数据源管理入口文案一致性）；关联需求 `REQ-DES-03`、`REQ-DES-04`、`REQ-DES-08`；关联页面 `UI-02`、`UI-08`（入口回归关联 `UI-04`）；关联测试案例 `TC-UI-19a`、`TC-DS-13`、`TC-UI-20`
- **任务拆解模型**：`Codex 6.1 Terra (Medium)`（`gpt-6.1-terra`, `reasoningEffort=medium`），追踪：`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A89d33530-b585-4598-b86e-d41f9091d41c%3Adelegate-task%3At2-7-rc4-plan-terra`
- **线程治理与运行态说明**：
  - 用户在既有主线程即时追加指令（提供实窗截图指出主工具栏残留「字段管理」与悬停提示「管理命名字段、日期时间与流水号规则」，要求统一改为「数据源管理」）；按 `workflow.md` 第 1 节如实登记同线程承接该即时收口子项，不把记录本身视作制度豁免。
  - 本机当前正在运行 `AutoLabel.Desktop.exe`（PID `10664`，路径 `D:\code\AutoLabel\src\AutoLabel.Desktop\bin\Release\net10.0-windows\AutoLabel.Desktop.exe`，窗口含未保存 `Y00486_61.albl *`）与 `bartend.exe`（PID `18148`）；**严禁终止或重启用户进程**。后续构建与测试统一使用隔离输出目录 `-p:UseArtifactsOutput=true -p:ArtifactsPath=C:\Temp\al-t27-rc4`。
  - 当前会话未挂载 `codebase-memory-mcp`，代码检索按约定降级使用 `rg` 与直接文件读取。

## 1. 开发前涉及文件基线指纹（SHA-256）

工作区尚未建立 Git 提交（`git status --short` 为 `??`），实施前涉及源码、测试与原图基线指纹如下：

| 文件路径 | 修改前基线 SHA-256 | 说明 |
| --- | --- | --- |
| `src/AutoLabel.Desktop/MainWindow.xaml` | `D1B4DED5F49963CA098E2A8EE9C41596E28E411B4C3C0857FF99F881305B0436` | 第 94 行 `FieldManagerBtn` 现为 `Content="字段管理"`、`ToolTip="管理命名字段、日期时间与流水号规则"` |
| `src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml.cs` | `277E5495971120D09D05873644035B0CD88DB6CFA58D132B5E0703FC8F9D48BC` | 第 1451 行与第 1538 行两处属性提示含残留「字段管理」 |
| `tests/AutoLabel.Desktop.Tests/FieldConfigurationTests.cs` | `A64BA537E3DB94B3CF3E17AE41FF953616F4B53F2641C21FD051160964C97429` | 第 551/569 行验证 `FieldManagerBtn.Visibility` |
| `docs/design/ui/UI-02-designer.png` | `3E68792FFE0030E0D216CEE6A392E7D10666473D246743A78A0BFCF62A9E318A`（更新前）→ `44F2DD22B70AFA74CFE45333204EB43EED1737BDAFCC133780AFEA5D66359BF0`（Stitch 更新后） | 已通过 Stitch MCP（`projects/958565078278369753` + `assets/d1383cc39e114a84b304d636321230ab`）生成 `screens/021a8ee552be464ba1386a5962243be9`（`files/6e1e05771a7d4d598f984694d8439bd9`）并归档 |

## 2. 工作流第 6 节文档同步评估（开发前）

| 核对项 | 状态 | 位置或理由 |
| --- | --- | --- |
| `AGENTS.md` / `workflow.md` | 无影响 | 协作制度未变；同线程承接事项在 `status-now.md` 与 `task-status.md` 如实登记 |
| `docs/reference/` | 无影响 | 只读归档与 `.btw` 存量样本未触碰 |
| `CONTEXT.md` | 已同步 | 第 11~14 行已确立「数据源 / 共享数据源」术语并禁止混用旧称「具名数据源」 |
| `docs/design/prd.md` | 已同步 | `REQ-DES-03`、`REQ-DES-04` 已统一使用「数据源 / 数据源管理」，本次属界面残留文案修正 |
| `architecture.md` / `ADR` | 无影响 | 不改变分层、`.albl` 存储契约、接口或错误码 |
| `ui-coverage.md` / Stitch | 已同步 | 已通过 Stitch 生成并归档 `UI-02` 最新原图 `screens/021a8ee552be464ba1386a5962243be9`（含「数据源管理」主工具栏与悬停提示），同时如实保留 `UI-04` 变更待补与 `UI-08` 原图缺失说明 |
| `task-plan.md` | 已同步 | 已追加 `T2.7-RC4` 任务拆解条目 |
| `test-cases.md` / `traceability.md` | 已同步 | 已在 `TC-UI-19a`、`TC-DS-13`、`TC-UI-20` 补充文案与入口断言预期，并在 `traceability.md` 补齐 `T2.7-RC4` 双向映射 |
| `user-manual.md` | 已同步 | 已在草稿明确顶部操作栏「数据源管理」按钮及悬停提示，保留待交互实窗验证说明 |
| `sdk-guide.md` | 无影响 | `SDK 字段名`、参数、返回值与双目标兼容性未变 |
| `deployment-and-migration.md` | 无影响 | 部署、校准与迁移行为未变 |
| `executions` / 治理三件套 | 待补充 | 开发前基线已落盘本文件；待 `Gemini 4 Neon (Medium)` 完成代码与测试、`Codex 6.1 Terra (Medium)` 完成独立复核后追加独立验证记录并按序回写三件套 |
