# 项目配置（project-profile）

[dev-workflow skill](../../.agents/skills/dev-workflow/SKILL.md) 中所有与本项目相关的取值都写在这里。模型名只在本文件出现。红线和不可绕过的门禁以 [AGENTS.md](../../AGENTS.md) 为准。

<a id="models"></a>
## 1. 角色与模型

| 角色 | 主模型 | 降级模型 | T3 派发方式 |
| --- | --- | --- | --- |
| 主线 | Codex 6.1 Terra（Medium，`gpt-6.1-terra`） | Gemini 4 Carbon（Medium，`gemini-4-carbon`） | 主线程本身使用的模型 |
| 规划 | Terra（Medium） | Carbon（Medium） | 和主线同一模型来源，用原生子代理；否则用 `delegate_task` |
| 开发 / 整改 | Gemini 4 Neon（Medium，`gemini-4-neon`） | 无，不可用就暂停 | `delegate_task`，显式传入模型和 Medium 档位 |
| 复核 / 复验 | Terra（Medium） | Carbon（Medium） | 每一轮都新开委派 |

**降级规则**（凡是用 Terra 的角色都适用）：

- 只有服务明确提示 Terra 额度不足时，才把这个角色换成 Carbon（Medium），不需要再次授权。
- 超时、网络故障、权限错误或者原因不明，都不能换模型。
- 每次降级都在执行记录的"委派与模型"表里写一行：时间、角色、原模型、实际模型、脱敏后的额度提示。
- 下一次委派仍然先用 Terra。
- Carbon 复核 Neon 写的代码时，两者同属 Gemini 系列，复核结论要标为"降级通过"。L3 任务在 Terra 额度恢复后，要补一次终审抽查。
- 本线程第一次使用 `delegate_task` 前，先调用 `orchestrator_capabilities` 核对提供方、模型和 Medium 档位。
- 用户明确授权的例外，只适用于用户说明的范围，并在执行记录里写明依据。

## 2. L3 红线触发项

任务只要涉及下列任一项，就按 L3 处理：

- `.albl` 格式或 Schema 升版；
- `AutoLabel.Sdk` 公开契约或 `AutoLabelErrorCode`；
- 打印路径（DPI 对齐、1bpp 二值输出、ZPL/TSPL/GDI 通道）；
- 流水号的落盘与提交顺序；
- 跨进程锁和原子写入；
- 权限与模式切换；
- `.btw` 迁移；
- 部署或升级行为。

## 3. 门禁命令

在仓库根目录用 PowerShell 7 执行。

| 档位 | 命令 |
| --- | --- |
| 快速 | `pwsh -NoProfile -File scripts/check-docs.ps1`；`dotnet build AutoLabel.sln --no-restore`；`dotnet test tests/<受影响项目>/<受影响项目>.csproj --no-restore` |
| 收口 | 快速门禁的三项，再加：`Core`、`Rendering`、`Desktop`、`Mcp`、`Ai` 五个测试项目全量 `dotnet test`；`dotnet run --project tests/AutoLabel.Sdk.Net472Tests/AutoLabel.Sdk.Net472Tests.csproj -r win-x64` 及 `-r win-x86` |
| 检查器变更 | 增加执行 `pwsh -NoProfile -File scripts/test-check-docs.ps1` |

全量测试耗时还没实测，计时结果出来后再评估是否需要拆档。

<a id="doc-matrix"></a>
## 4. 文档矩阵

路径相对于仓库根目录。只更新实际受影响的文档。

| 矩阵项 | 文件 | 触发条件 |
| --- | --- | --- |
| 规则 | `AGENTS.md`、`.agents/skills/dev-workflow/`、本文件 | 协作制度变化 |
| 术语 | `CONTEXT.md` | 概念、同义词或边界变化 |
| 需求 | `docs/design/prd.md`（`REQ-*`） | 功能、交互、限制或异常规则变化；实施前更新 |
| 架构 | `docs/design/architecture.md`、`docs/design/adr/ADR-NNNN-*.md` | 分层、数据结构、兼容性或接口变化；重大决策追加 ADR |
| UI | `docs/design/ui-coverage.md`、`docs/design/ui/UI-NN-*.png` | 页面、布局或交互变化（Stitch 规则见第 6 节） |
| 计划 | `docs/governance/task-plan.md`（`T<阶段>.<序号>`） | 范围、依赖、阶段或验收变化 |
| 案例与追溯 | `docs/testing/test-cases.md`（`TC-*`）、`docs/testing/traceability.md` | 行为新增、修改、删除或缺陷修复 |
| 执行记录 | `docs/testing/executions/exec-YYYY-MM-DD-<scope>.md` | 每次验证 |
| 手册 | `docs/delivery/user-manual.md`、`sdk-guide.md`、`deployment-and-migration.md` | 操作提示、SDK 契约或错误码、部署配置变化 |
| 状态 | `docs/governance/status-now.md` | 状态变化 |
| 变更 | `docs/governance/changelog.md` | 提交或发版时写摘要 |
| 归档 | `docs/reference/`（只读）、`docs/governance/task-status.md`（2026-12-23 起停止追加） | 只作引用 |

## 5. 兼容性核查清单（涉及时逐项给结论）

- 旧版 `.albl` 能打开，保存后重开正常，按需升版；损坏文件和高版本文件 fail-closed 拒绝。
- 流水进度和上次输入保留；已落盘的流水号禁止回退。
- SDK 在 net472 x86/x64 与 net10 下都可用，参数和错误码不变。
- 打印尺寸、1bpp 输出和扫码内容一致。
- 升级、备份、迁移和安全回退路径。
- 实机结果和模拟结果分开登记。

<a id="stitch"></a>
## 6. 设计工具（Stitch）

- **必须用 Stitch**：新增页面，或改变页面主布局（区域划分、主要导航）。Web 与 WPF 沿用统一设计系统，同步维护设计文档和页面覆盖清单。
- **可以不出图**：控件、文案、样式或局部交互的调整，沿用现有设计系统，在 `ui-coverage.md` 的对应页面下注明"未出图，沿用设计系统"及任务编号。
- Stitch 不可用时，说明阻塞原因；不能用其他工具冒充 Stitch 的结果。

## 7. 编号与命名

- 编号：需求 `REQ-*`，任务 `T<阶段>.<序号>`（子项 `T<阶段>.<序号>-<后缀>`），案例 `TC-*`，页面 `UI-NN`，架构决策 `ADR-NNNN`。
- 治理任务在任务计划里用 `## <名称>（YYYY-MM-DD）` 作二级标题。
- 文档用小写 kebab-case；`docs/` 根目录不放零散文件。

<a id="index-format"></a>
## 8. 状态索引格式

`status-now.md` 每个任务占一行，共 6 列，单元格里不能有竖线：

| 列 | 取值 |
| --- | --- |
| 任务 | 计划里定义过的完整编号，或治理任务名 |
| 状态 | 见 skill 收口文档第 3 节 |
| 下一步 | 唯一的下一个动作；"进行中"时不能为空 |
| 执行记录 | 本地 Markdown 链接；"已完成"和"待现场验收"必须链接到 `executions/` 下的执行记录 |
| 级别 | L1 / L2 / L3 |
| 复核 | 通过 / 降级通过 / 待复核 / 需整改 / 豁免 / 不适用 |

- "不适用"只能用于 L1 纯文档任务：执行记录列必须链接到执行记录，且该记录写明“改动类型：纯文档”。只要改了代码或脚本，就必须复核。检查器目前只校验 L1，纯文档标记暂时人工核对。
- "豁免"必须在执行记录里附上用户授权依据。
- 线程链接、委派标识、模型和方案依据都写进执行记录。

## 9. Token 与定期汇报

- Token 用量不作为收口条件。需要时运行 `python -B scripts/task_tokens.py --since YYYY-MM-DD --until YYYY-MM-DD`，按线程统计。
- 定期只读汇报（每日文档检查、工作日开发汇总、周报）只读不写，也不能代替任务验收。
