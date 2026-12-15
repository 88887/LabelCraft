# 复杂度与方案确认规则自检（2026-12-15）

Windows、PowerShell，仓库无 HEAD，Get-FileHash SHA256 修改前后如下。并行产品任务保留，记录文件按当前内容增补。

- AGENTS.md 8EAD75A2C18EF1FAC961C35DC675CDB97C719F18904D550098A13368773B2F81 → DF25652161E0C165A19000F26792C0ED48633A454D14E0F18CC8C1269F1B2B38
- workflow.md D09932D5FA14210F25A9BB14BE55CD73F34D68DC21A5D5778A64A944FFB82D84 → 2BCB21DF00175197A107C1FB28BA0CE7E427BE9A08FAC2956136E1654A75ADE2

按计划走查工作流第 1、2、4 节。局部错字直接走原流程；旧模板格式变更触发方案等待，不写文件或委派实施；只说继续、换线程且无确认依据仍等待；明确选择方案后在授权范围内推进；扩大范围暂停并重提。以上与预期一致。PowerShell 读取两份正文检查引用与锚点、分级、确认前限制、模糊回复、同范围接续、无依据等待、变更暂停及委派边界共 10 项均匹配。仅为规则走查，未运行跨模型任务或产品测试，无独立复核。

修改前与规则修改后运行 pwsh -NoProfile -File scripts/check-docs.ps1 均报 task-plan 第 233 行 TC-UI-16e 至 TC-UI-16h 未定义，未新增诊断。待关联案例同步后重跑。
