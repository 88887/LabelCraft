# T2.7-RC3 开发前文档同步记录

- 时间：2026-12-14；环境：Windows / PowerShell 7；无 Git HEAD，全部文件未跟踪，保留原文件。
- 基线：`pwsh -NoProfile -File scripts/check-docs.ps1` 退出码 0，PASSED（0 issues）；未运行产品测试。
- 修改前 SHA-256：
  - `CONTEXT.md`：`422c06829a03bee0fc4e91e930ee3797d8877ffc37d4b973b63fbf09fcd2fc00`
  - `docs/governance/task-plan.md`：`08d3851409cdd54c0f61061d6486611aa66b7cf289d81956733f85e7574e986c`
  - `docs/design/prd.md`：`23188c1404f5a6de3a2af439740b391b2fea60bc8f29d4e975bf4572ca8b4f08`
  - `docs/design/architecture.md`：`46317b348f82f852e15269dfa8929a54ecbbaa56fed2aea073f2724a052d1da7`
  - `docs/design/adr/ADR-0003-data-source-substrings.md`：`4cb7f3de98c23776037dfe44823190689622fb9d3315d41c461f515ebd0bb56f`
  - `docs/design/ui-coverage.md`：`db993d7c95b376b53ec94698fb1005311c06c6fa4924297ce08f780eea0e7afd`
  - `docs/testing/test-cases.md`：`633634406698ccd5fef94ad84235c40d6c5a65860d752333137e2c9a731587cf`
  - `docs/testing/traceability.md`：`44a73a9bc9f22995f661c3678ef3564faf11333fa830cf316ed77197a2602b44`
  - `docs/governance/status-now.md`：`290d56cd2df514e6862c0f0ca1c09e21d900045ed65eea552967f955f9861c90`
  - `docs/governance/task-status.md`：`74faa78de1b3c96da8e65a421db1db10cab9de6c4c74ac02cfaae819f9d454dd`
  - `docs/governance/changelog.md`：`fd3a80cc432d9b0798d5331de047087aa7d0263aa51af33ef2688695d88a2c8f`

- 本轮为需求与计划，非产品实现或产品测试；实窗、真实旧版 v2、独立复核及整体测试均待后续执行。

- 中间检查：新增案例首次检查 8 项未映射；修正主追溯表后再次运行退出码 0，PASSED（0 issues），47 个 Markdown、97 个产品主案例。
- 未执行：产品测试、整体测试、真实旧 v2 兼容、实窗及独立复核。日期时间解析、转换顺序、序列化重置与版本细节待确认；交付手册待实现及验证后同步。
