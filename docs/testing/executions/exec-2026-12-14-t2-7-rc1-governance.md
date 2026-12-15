# T2.7-RC1-g 治理与文档检查工具验证

## 2026-12-14 基线与范围

- Windows 本机，PowerShell 7.6.0，Python 3.11.9 用于交叉核对。Git 尚无 HEAD，工作区均未跟踪，按文件 SHA-256 识别版本。改前 AGENTS.md 为 F935DF981FDEBA0FEEF6475B90858E9675FA384FF38F624C8CF54A97439B1CDA，workflow.md 为 675BBD75C11BC6A288279629F42D8A6398BAE6B5BF8FCF0ED06BF32065522ABA。原仓库没有此检查器。
- 用户确认八项规则与交付草稿界限，随后指定仅改拆解和监督模型。原拆解 DeepSeek-V4.1-Flash（High），开发 Gemini 4 Neon（Medium），后续监督按 [AGENTS](../../../AGENTS.md#model-roles) 执行。
- 静态交叉核对：读取项目约定、工作流、计划与三份手册，检查现行分工、九个状态各出现一次、复核门禁、基线与兼容步骤、草稿标识。编号集合按数字区间展开后对照 RTM，32 个需求、22 个主任务、8 个页面、89 个产品案例、4 个治理案例、8 个子步骤，双向差集为空。
- 产品行为、SDK、界面与部署无调整，未跑产品构建、实机及端到端产品验收。本轮只验证治理流程和工具。检查范围与命令见[工作流](../../governance/workflow.md)及[案例集](../test-cases.md)。

## 2026-12-14 初验、复核与整改

Windows 10.0.26100，pwsh 7.6.0。实际开发模型 Gemini 4 Neon（Medium），独立监督 Codex 6.1 Terra（Medium）。Carbon 仅确认 Medium 选项，未触发额度回退。

| 文件 | SHA-256 |
| --- | --- |
| scripts/check-docs.ps1 | 636ACC3B35BB7B1A3FE56AB51987EACA62DA52487892BDD4515A2B7CC5090BD5 |
| scripts/test-check-docs.ps1 | 7CD4E94EF4CA41BFBF43C17A9ABAF8612BEC97AEF5605F73B2143B64DAC443C9 |
| AGENTS.md | 2525E6412464BF71CA4BC04FD8A06CD56D668E5AD596767AA4DEC1024042C9DF |
| workflow.md | B9C0EBACF44CD481D52170798D808D15C23FF8DA4676B094C52DADB675A41B5B |

- TC-DOC-01：分别在仓库和系统临时目录执行 pwsh -NoProfile -File 加检查器绝对路径，均退出 0。44 份文档，32 需求、22 主任务、8 页面、89 产品案例、4 治理案例、8 子步骤。比对运行前后所有 Markdown 的 Get-FileHash，内容不变。
- 首轮 pwsh -NoProfile -File scripts/test-check-docs.ps1 的 10 个隔离负例均符合预期。Terra 指出缺少独立删除定义和移除产品映射两个反例，初验覆盖不足。已补两项并加入区间正例。另采纳主任务检查范围建议，在工作流第 9 节明确子项需人工核对。本次 T2.7-RC1-g 已在任务计划、案例集与 RTM 对应登记。检查器解析逻辑较长，规则变更需回归，未为压缩行数重写。
- 复验同一命令返回 0。隔离副本 1 个正例和 12 个负例均符合预期，错误均由检查器返回 1。TC-DOC-02 覆盖反引号区间、删除 TC-DS-02 定义、重复 E2E、孤立子步骤和越界区间。TC-DOC-03 覆盖断链、缺锚点和缺执行证据。TC-DOC-04 覆盖移除 TC-DS-02 全部产品映射、缺失需求行、缺治理映射、无效子步骤和废弃无替代。再次执行主检查返回 0。

## 独立整改复核与工具整体验证

Terra（Medium）只读复核三项处置，确认通过。两项负例分别断言 UNKNOWN-TC 与 UNMAPPED-TC，子项人工核对边界已明示，复杂度列为非阻断维护风险。复核者未重跑测试。

工具整体结论：在真实仓库完成工作流、规则链接、计划、案例、RTM、手册、交接与执行记录的跨文档检查；追加首轮复核与处置记录后运行 pwsh -NoProfile -File scripts/check-docs.ps1，44 份文档，0 个结构问题。隔离异常检出和只读核对符合预期。此结论仅覆盖文档工具，不能证明业务语义、额度自动切换或产品通过。
