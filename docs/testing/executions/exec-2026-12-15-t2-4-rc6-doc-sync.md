# T2.4-RC6 窗体与视口尺寸变更画布自适应实时缩放：开发前复现基线与文档同步记录（2026-12-15）

- **时间**：2026-12-15 09:20 ~ 09:31（UTC+8）
- **产品与运行时版本**：AutoLabel `v1.0.0`；`.NET SDK 10.0.101`；Windows 11（`10.0.26100.0`）
- **任务与范围**：`T2.4-RC6`（窗体与视口尺寸变更时画布自适应实时缩放修复）；需求 `REQ-DES-03`；页面 `UI-02`；新增测试案例 `TC-UI-16a`，回归 `TC-UI-07/10/11/16`、`TC-BC-07`
- **任务拆解模型**：`Codex 6.1 Terra (Medium)`（`gpt-6.1-terra`, `reasoningEffort=medium`），追踪：`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3Af2b7d0ba-932a-43d2-ab5f-b3fd8e484099%3Adelegate-task%3At2-4-rc6-plan-terra`
- **运行态与线程说明**：
  - 用户在既有主线程即时反馈窗体尺寸变更后画布未自动跟随缩放并附实窗裁切截图；按 `workflow.md` 第 1 节如实登记该同线程缺陷修复子项（不视作制度自动豁免）。
  - 本机当前正在运行 `AutoLabel.Desktop.exe`（PID `6472`，窗口标题 `AutoLabel v1.0.0 — Y00486_61.albl [模板设计模式]`）与 `bartend.exe`（PID `18148`）；**全程严禁终止用户进程**，所有构建与测试统一使用隔离输出目录 `-p:UseArtifactsOutput=true -p:ArtifactsPath=C:\Temp\al-t24-rc6`。

## 1. 修复前最小输入复现证据与根因（`workflow.md` §7.3）

对当前隔离构建产物 `C:\Temp\al-t21-rc2-fix\bin\AutoLabel.Desktop\release\AutoLabel.Desktop.dll`（对应 `MainWindow.xaml.cs` SHA-256 `79871ECDAEE349EBB3355FB213B01836ED0C8F66C99976AEC94C488D178D8192`）执行只读 PowerShell WPF STA 连续布局探针（依次对 `MainWindow.Content` 执行 `Measure` + `Arrange` + `UpdateLayout`），实测输出如下：

```text
1800x1000 -> ZoomText=适应 sv.Actual=(1522.0,796.0) sv.Viewport=(1522.0,796.0) img.WH=(1095.3,684.6) img.Actual=(1094.7,684.6)
1120x680  -> ZoomText=适应 sv.Actual=(842.0,448.0)  sv.Viewport=(833.0,439.0)  img.WH=(1095.3,684.6) img.Actual=(1094.7,684.6)
800x500   -> ZoomText=适应 sv.Actual=(522.0,268.0)  sv.Viewport=(513.0,259.0)  img.WH=(574.4,359.0)  img.Actual=(574.0,359.0)
1600x900  -> ZoomText=适应 sv.Actual=(1322.0,696.0) sv.Viewport=(1322.0,696.0) img.WH=(286.4,179.0)  img.Actual=(286.2,179.0)
```

- **根因确认**：`MainWindow.xaml.cs` 第 1275~1280 行 `RefreshDesignerCanvasZoomLayout()` 在「适应」模式下优先读取 `DesignerCanvasScrollViewer.ViewportWidth / ViewportHeight`。在 WPF `SizeChanged` 触发瞬间，`ScrollViewer.ActualWidth / ActualHeight` 已更新为新尺寸，而 `ScrollViewer.ViewportWidth / ViewportHeight` 仍保持**上一布局周期的旧值**，且 `OnDesignerCanvasScrollChanged`（第 1367 行）在后续 `ScrollContentPresenter` 更新视口宽高时仅刷新了标尺而未重新适配画布尺寸，导致每次窗体单步缩放、最大化或还原均滞后一帧；同时视口放大导致有效缩放倍率上升时未按需触发预览位图 DPI 升级重绘。

## 2. 开发前涉及文件基线指纹（SHA-256）

| 文件路径 | 修改前基线 SHA-256 |
| --- | --- |
| `src/AutoLabel.Desktop/MainWindow.xaml` | `B236A2087568BF9F584CF09935AE68D96A076A72E388CB3BDF29DDFE1E92D9AF` |
| `src/AutoLabel.Desktop/MainWindow.xaml.cs` | `79871ECDAEE349EBB3355FB213B01836ED0C8F66C99976AEC94C488D178D8192` |
| `tests/AutoLabel.Desktop.Tests/CanvasSnapAndEditingTests.cs` | `9F951E48F4F49F66D832468D0BF34E1EFEE218F9E34A91B7C10BAC46609C4F31` |

## 3. 工作流第 6 节文档同步评估（开发前）

| 核对项 | 状态 | 位置或理由 |
| --- | --- | --- |
| `AGENTS.md` / `workflow.md`、`docs/reference/`、`CONTEXT.md` | 无影响 | 协作制度、只读归档样本与术语表未变 |
| `docs/design/prd.md` | 已同步 | `REQ-DES-03` 已明确设计画布「适应」模式随窗体与视口连续缩放实时跟随、手动倍率保持固定且点击「适应」恢复 |
| `architecture.md` / `ADR`、`sdk-guide.md`、`deployment-and-migration.md` | 无影响 | 仅涉及 WPF 画布视口事件与适配收敛，不改变分层、`.albl` 存储、SDK 契约或部署迁移 |
| `ui-coverage.md` / Stitch | 已同步 | 已在 `UI-02` 关联任务补入 `T2.4-RC6`；本次不改变界面控件结构与静态布局，沿用既有 Stitch `UI-02`（`UI-04`/`UI-08` 既有缺口保持如实记录） |
| `task-plan.md`、`test-cases.md`、`traceability.md` | 已同步 | 已追加 `T2.4-RC6` 与 `TC-UI-16a` 并建立 `REQ-DES-03` 双向追溯 |
| `user-manual.md` | 已同步 | 第 3 节画布缩放段落已明确默认「适应」模式随窗体变更/最大化还原实时等比缩放及手动倍率边界（草稿待实窗核验） |
| `executions` / 治理三件套 | 待补充 | 开发前复现基线与启动状态已回写；待 `Gemini 4 Neon (Medium)` 修复复测及 `Codex 6.1 Terra (Medium)` 独立复核后落盘最终验证记录并回写收口 |
