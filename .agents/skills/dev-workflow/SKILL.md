---
name: dev-workflow
description: 软件开发任务的标准流程：分级、规划、开发委派、独立复核、门禁、收口与交接。开始、接续、委派、复核或收口任何需求、缺陷、重构或治理变更时加载。项目差异（模型、路径、命令、红线）读取项目的 project-profile。
---

# 开发流程

适用于需求实现、缺陷修复、重构、文档或治理变更。只读问答和纯分析不需要走本流程。

## 先读

1. 项目根目录的 `AGENTS.md`：红线和不可绕过的门禁，优先级最高。
2. 项目配置 `docs/governance/project-profile.md`：角色与模型、降级、文档路径、门禁命令、编号和索引格式。
3. 状态索引里本任务那一行，以及它链接的执行记录。

本 skill 与全局 skill（如 `subagent-driven-development`、`finishing-a-development-branch`、`using-git-worktrees`、`requesting-code-review`）冲突时，以项目 `AGENTS.md` 和本 skill 为准。

## 角色

| 角色 | 职责 | 必读 |
| --- | --- | --- |
| 主线 | 分级、协调、合并结果、门禁、回写状态；**不写生产代码**，只改文档和治理文件 | 全部 |
| 规划 | 方案、拆解、补齐测试案例 | [intake.md](references/intake.md) |
| 开发 | 实现、自测、按意见整改 | [implement.md](references/implement.md) |
| 复核 | 独立复核与复验，不改被审代码 | [review.md](references/review.md) |

每个角色用哪个模型、怎么降级，见 project-profile。

## 流程

1. **接收**：定位任务，核对工作区和基线，判断级别。见 [intake.md](references/intake.md)。
2. **方案**：L3 先拟方案，等用户明确确认。确认前不写文件、不发委派。
3. **规划**：范围、依赖、验收标准、测试案例。案例不足时开发前补齐。
4. **开发**：委派开发角色，在授权范围内实现。见 [implement.md](references/implement.md)。
5. **门禁**：快速门禁或收口门禁，退出码必须为 0。
6. **复核**：改了代码就必须独立复核，意见逐条处理并复验。见 [review.md](references/review.md)。
7. **收口**：文档勾核、回写状态、提交建议、交接。见 [closeout.md](references/closeout.md)。

## 分级速查

| 环节 | L1 轻量 | L2 标准 | L3 复杂 |
| --- | --- | --- | --- |
| 用户确认方案 | 不需要 | 不需要 | 必须 |
| 规划 | 主线直接定边界 | 简要拆解，补正反例 | 完整方案，补异常与兼容案例 |
| 开发 | 纯文档由主线改；改代码交给开发角色 | 开发角色 | 开发角色，可分阶段 |
| 复核 | 改代码就轻量复核；纯文档只跑检查器 | 标准复核 | 深度复核，加兼容核查 |
| 门禁 | 快速 | 收口 | 收口加兼容专项 |

各级的定义见 [intake.md](references/intake.md)。不允许为了降级而把任务拆小。

## 硬性规则

- 没执行就写"未执行"，不得写成通过；模拟结果不能代替实机。
- 改代码必须独立复核，复核模型不能和开发模型相同。
- 熔断：同一问题整改 2 轮仍未通过，退回主线重新分析；累计复核超过 3 轮，向用户报告。
- 同时最多 2 个开发子代理；写同一个共享文件一律串行；子代理不再往下委派。
- 委派单写明要加载的本 skill 章节，不复制父线程历史。
- 共享治理文件写前先重读，只改本任务那一行或那一节；发现别人刚改过，先合并再写。
- 未经用户授权，不提交、不推送、不删除 Worktree 或历史证据。

## 模板

[委派单](templates/delegation.md) · [复核单](templates/review.md) · [执行记录](templates/exec-record.md) · [收口汇报](templates/closeout-report.md)
