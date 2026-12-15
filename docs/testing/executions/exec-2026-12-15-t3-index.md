# T3 Code 协作优化第二阶段自检（方案 A）

2026-12-15 13:37 起，Windows、PowerShell 7.6.0，HEAD 0444f4c07eccd349cfc638ca963b45d6682d30d2。依据[计划与本轮授权](../../governance/task-plan.md#phase-two)，主线亲自修改、验证，不委派。保留第一阶段未提交的 AGENTS、五份治理文档及其执行记录。仅治理工具和文档，不适用产品设备测试。

## 文件指纹

Get-FileHash -Algorithm SHA256。第一阶段常驻规则、工作流及索引基线另见[第一阶段记录](exec-2026-12-15-t3-coordination.md)。

| 文件 | 修改前 | 自检版 |
| --- | --- | --- |
| AGENTS.md | 606E0F4D3BE2A5565011D2ACEC5FCACAFE6D02165252E2EE079A37F624BBF050 | AF2419BC5DB34611586B867A7897EF8270001425C3054F7C55D3D843F57DAA33 |
| workflow.md | 68240A51010BA821B1D7C72C1C0B3C91BA03EBCDFA5A89E2F0213140A229F0AB | 473F9F888FB47A441A98AF19960DC5F5BCD76E58F1AA41CB4501A3E3A735FA43 |
| check-docs.ps1 | 636ACC3B35BB7B1A3FE56AB51987EACA62DA52487892BDD4515A2B7CC5090BD5 | F86CEDE1099B424C9FC78EC6E8CA34FAC0F571D549FD62CA358E571E119A156F |
| test-check-docs.ps1 | 7CD4E94EF4CA41BFBF43C17A9ABAF8612BEC97AEF5605F73B2143B64DAC443C9 | F153771305AE998831D71C3CFBEAD575EC46E21A106BD699F616444A5D7AF340 |

## 验证过程

- 基线运行 pwsh -NoProfile -File scripts/check-docs.ps1 与 pwsh -NoProfile -File scripts/test-check-docs.ps1。66 份文档无错误，原 13 项隔离测试通过。旧检查器只读链接与编号等，未检查任务行。先在副本重复插入同一任务，期望 TASK-01 与非零退出，实际返回 0，新测试按预期失败。
- 增加索引检查后同一用例被拦截，原回归及首批扩展共 31 项通过。另加强存量五列、缺失分级、待确认链接、复核豁免的回归。
- 逐条核对模型分工、Stitch、命名及技术红线。常驻文件 10663 → 4735 字节，低频内容查工作流第 6、8、10 节。未测实际模型 Token。
- 迁移验证在内存移除新任务及新增列并还原旧表头，得到第一阶段索引原 SHA-256 7F1B531AA0845F3073F0E7510693E570339096882B5F05F015FBC6C575F4C1A9。原 13 行、状态与所有地址未变。用仓库外工作目录调用检查器，前后比较 70 份 Markdown 输入哈希一致，git diff --check 通过。

## 最终隔离回归与整体结论

再次运行 pwsh -NoProfile -File scripts/test-check-docs.ps1，退出 0，35/35。TC-DOC-01～04 原检查保持通过。TC-DOC-05～08 覆盖 15 项规则，正常输入和有据降级通过，活动主线重复及旧五列仅告警，其余错误分别匹配诊断和非零退出。变异后逐次核对输入内容不变。无产品代码、客户端、定时或实际模型委派测试。工具只校验可解析记录，授权、复核和证据内容仍需人工判断。

整体走查从全局索引到确认章节、执行记录和任务流水，历史缺少字段不阻断，明确异常不放行。13 项存量资料仍需按实际依据逐步核对。无独立复核，本次按用户自改指令以主线自检收口。

最终回写后从仓库外执行检查，扫描 67 份文档、0 错误、1 条合并存量警告。71 份 Markdown 输入前后哈希一致。
