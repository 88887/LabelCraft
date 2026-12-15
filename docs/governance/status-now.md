# 当前水位（2026-12-15）

## 当前任务：T2.9 形状图形库扩展（BarTender 2016 对齐 — 待验证，未结项）

- 已完成 `T2.9` 全部开发前设计（`REQ-DES-10`、`ADR-0005`、Stitch `UI-02` 形状分类下拉 `screens/bdcdc989619346ecb087bac72b4653cd` 与 `UI-08` 形状属性页 `screens/c499a86d8f714523a27a56e0c64bc52f`、`TC-SHP-01`~`08` 与双向追溯）、Core/Rendering/ZPL/SDK/Desktop 全量实现、`user-manual.md` 草稿同步，以及 Codex 6.1 Terra（Medium）三轮独立复核（R3 **0 阻断通过**，22/22 SHA-256 一致）。
- 自动化结果：`Release`/`Debug` 构建 0 警告 0 错误；`Core.Tests` **74/74**、`Rendering.Tests` **40/40**、`Desktop.Tests` **165/165**、`Sdk.Net472Tests` **x64 18/18 & x86 18/18**（18 形状 × 3 样式 × 4 旋转共 216 组 1bpp 矩阵 SHA-256 三端一致：`1EF8C7EDBA188D44D08E047DE771E45C780EC3550B85412DB54ACC83581D0E50`）；`scripts/check-docs.ps1` **PASSED（0 issues）**。详见 [exec-2026-12-15-t2-9.md](../testing/executions/exec-2026-12-15-t2-9.md)。
- 尚未验证边界：Windows 10/11 真实交互桌面实窗核对（形状分类下拉弹出面板、定点放置自定义光标、`UI-08` 形状属性页实时预览与快捷键交互）、真实产线旧版 `.albl` 抽检、物理热敏打印机实打尺测与扫码（`TC-HW-01`~`05`）、两机断网、GPU 及独立整体测试 `TC-E2E-01/02` 均未执行，任务保持「待验证（未结项）」。

## 下一线程启动包

- 任务：`T2.9` 形状图形库扩展 Windows 10/11 交互实窗验收（或继续跟进并行 `T2.8-RC1` 收口）。
- 入口：[计划](task-plan.md#t29-形状图形库扩展bartender-2016-对齐2026-12-15-需求变更) · [案例](../testing/test-cases.md)（`TC-SHP-01`~`08`） · [执行记录](../testing/executions/exec-2026-12-15-t2-9.md) §1 指纹、§4 未执行边界、§5 复核。
- 当前状态：自动化回归与 R3 独立复核 0 阻断通过，待实窗/实机与独立整体测试，未结项。
- 本轮目标：在可交互 Windows 10/11 桌面启动 `AutoLabel.Desktop.exe`，实窗核对工具栏「形状 ▾」5 分类 20 项预设、画布定点放置、属性窗与快速检查器动态几何参数、1bpp 线型/填充预览、撤销重做及日常打印只读。
- 不做：不干预 `bartend.exe`，不修改存量 `.btw`/`.xml` 样本，不执行 `git commit`/`git push`。
- 验收：分环境记录 `TC-SHP-05`/`06` 实窗结果；实机打印与 `TC-E2E-01/02` 独立记录，缺环境保持待验证。

## 其他待办（不随本轮启动）

- [T3.5](../testing/executions/exec-2026-12-15-t3-5.md)（SDK 预览图与缩略图渲染接口 `RenderPreviewAsync`，`REQ-SDK-05` / `TC-SDK-13`~`16`：`Core.Tests` 74/74、`Rendering.Tests` 47/47、`Sdk.Net472Tests` x64/x86 各 19/19 通过，Gemini 4 Carbon Medium 替代二次独立复核 0 阻断通过；待 Windows 10 独立回归、跨会话/两机与独立整体 `TC-E2E-01/02` 验证，未结项）。
- `T2.8-RC1`（二维条码默认编码 `ISO-8859-1`，原登记实现委派 `t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A9ccb548e-9853-4f80-a437-c489569aaaf4%3Adelegate-task%3A04fb1d91-622d-47dc-aa5e-ef4baed6da82` 待接续核查与独立复核）。
- [T2.4-RC6](../testing/executions/exec-2026-12-15-t2-4-rc6.md)、[T2.1-RC2](../testing/executions/exec-2026-12-15-t2-1-rc2.md)、[T2.7-RC4](../testing/executions/exec-2026-12-15-t2-7-rc4.md)、[T2.8](../testing/executions/exec-2026-12-14-t2-8.md)、[T2.7-RC3](../testing/executions/exec-2026-12-14-t2-7-rc3.md) 及 RC2、RC1、T2.4-RC7/RC8 均待实窗/实机与整体测试验证。
- 物理打印尺测与扫码 `TC-HW-01`~`05`、两机断网、GPU、独立整体 `TC-E2E-01/02`、`UI-04` 变更稿与 `UI-08` 条码/数据源页 Stitch 原图及正式手册仍待收口。
