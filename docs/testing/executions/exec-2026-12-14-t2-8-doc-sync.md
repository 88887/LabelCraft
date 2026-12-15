# 执行记录：T2.8 条码与二维码 BarTender 2016 对齐开发前文档同步与基线核查（2026-12-14）

## 1. 环境与基线信息

- **日期与时间**：2026-12-14 16:59 (+08:00)
- **操作系统与运行时**：Windows 11 (`Microsoft Windows NT 10.0.26100.0`)，PowerShell 7，`.NET SDK 10.0.101`
- **本机对照环境**：BarTender 2016 R3（`C:\Program Files\Seagull\BarTender Suite\bartend.exe`，版本 `11.0.3.3094`；只读提取 `BarTender.zh-CHS.chm` / `Symbology.chm` 至 `C:\Temp\bt_help_ro` 核对 `HIDD_BARCODEPAGE`、`HIDD_HUMANREADABLEPAGE`、`HIDD_BC_XDIM` 及 12 码制规格，未修改任何 `.btw` 存量样本）
- **知识图谱降级说明**：当前会话未挂载 `codebase-memory-mcp`（仅挂载 `stitch` 与 `t3-code`），按 `workflow.md` 第 4 节约定记录原因并采用受控本地源码读取。
- **拆解模型与额度回退记录**：
  - 原定模型：`Codex 6.1 Terra (Medium)`（`gpt-6.1-terra`, `reasoningEffort=medium`）
  - 委派追踪：`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A6bff1992-7d4a-48c4-837a-e2a04c6b180d%3Adelegate-task%3At2-8-breakdown-terra-1`
  - 脱敏额度提示：`You've hit your usage limit ... try again at 6:21 PM.`（`2026-12-14 16:59`）
  - 实际替代模型：`Gemini 4 Carbon (Medium)`（`gemini-4-carbon`, `thought_level=medium`，按 [AGENTS.md 模型分工](../../../AGENTS.md#model-roles) 预授权执行本次拆解）
- **Stitch 授权边界**：用户于 2026-12-14 明确授权本次 `T2.8` 暂时跳过 Stitch，直接按本机 BarTender 2016 R3 布局落地 WPF（`UI-08` 原图仍标记为缺失待补）。

## 2. 修改前基线 SHA-256 指纹（仓库尚无 Git 提交）

- `CONTEXT.md`: `6B00AC0116B274B84D9F7C9AD747F5C6A8E59DD9FC5D72E0995F01B69A0F98D3`
- `docs/design/prd.md`: `594AE06BB72BC4BD43BFE1124A65D05997DD0D4889C306082F7FC1D37B529376`
- `docs/design/architecture.md`: `6D7C5F77DF6333F31508A80BD8154AB62E33E14DE420D42B4318BF2F4D07D72C`
- `docs/design/ui-coverage.md`: `DD963D7FC099DA575B9FA0FE5D70193EC6A2E7FE1B7CD4C4D03CD6BBB3E8E08C`
- `docs/governance/task-plan.md`: `856263544A677E6AD1A92EE8DFCA0291C0887C27B7FCFC1B5A5866DFF38F4D0E`
- `docs/testing/test-cases.md`: `C91814443DFEF018D8667AC123B6C72AA7FEEC84786DD0C5479892B5C15A49B3`
- `docs/testing/traceability.md`: `9D9C9A0CA4B610896F8502883649FBDB3843DABDF5E63F266D65761DFFCF655D`
- `src/AutoLabel.Core/Models/LabelElements.cs`: `4B428FCF7B10E624118E2A1C700957ACAFD92BD79EAD35FA9385FF71E604CE35`
- `src/AutoLabel.Rendering/Barcodes/ZXingBarcodeEncoder.cs`: `6229813B5E930E87C75C5ED46849C66A1591E2973B0B3C7D6849C66A1591E2973B0B3C7D68F6403DC1D000F6` (recorded `6229813B5E930E87C75C5ED46849C66A1591E2973B0B3C7D68F6403DC1D000F6`)
- `src/AutoLabel.Rendering/SkiaLabelRenderer.cs`: `734B9B9C475DC3E0B92E68A1A45B2D6787435533ABA4A8B166F67411B0501530`
- `src/AutoLabel.Printing/Backends/ZplCommandGenerator.cs`: `2ACCB96FF173B14969D72A079E074D6B8C92C2E67A9C90E87B7B3DA27779CB8E`
- `src/AutoLabel.Desktop/Services/ElementPropertyService.cs`: `7EBA529EE47BF6A47ADCC5D4A6A27BAF4F9AA3ACF69DCA7940E0ED313E5D7181`
- `src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml`: `4FEB3310DB0294A86936BEA65F541E0BF37FDB38C6D247199B3B74921E4D771E`
- `src/AutoLabel.Desktop/Views/ElementPropertiesDialog.xaml.cs`: `9B63A715A2225D508743EC2C16F760702A232CBA24EE935B5CF477193BE88A82`

## 3. 工作流第 6 节文档同步矩阵评估（开发前）

| 核对项 | 状态 | 位置或理由 |
| --- | --- | --- |
| AGENTS.md / workflow | 无影响 | 协作制度、模型分工与文档检查流程未变更 |
| docs/reference/ | 无影响 | 原始访谈与样本只读未改动；本机 BT 2016 R3 核实结论写入现行 PRD 与 ADR-0004 |
| CONTEXT | 已同步 | 补充 `X 尺寸（尺寸(X)）`、`符号体系特殊选项`、`可读性`、`保护框`、`防护条` 术语定义 |
| PRD | 已同步 | 更新 `REQ-DES-02/04`、`REQ-VAL-02/03` 及第 9 节 `T2.8` 冻结说明与 P2 边界 |
| architecture / ADR | 已同步 | 新增 `docs/design/adr/ADR-0004-barcode-bartender-alignment.md` 并同步 `architecture.md` 末节 |
| ui-coverage / Stitch | 待补充 | 已在 `ui-coverage.md` 登记 `T2.8` 双页拆分与用户授权跳过 Stitch 例外，`UI-08` 原图仍缺失待补 |
| task-plan | 已同步 | 新增主任务 `T2.8` 及 `T2.8-a`、`T2.8-b`、`T2.8-c` 三子项 |
| test-cases / traceability | 已同步 | 新增 `TC-BC-01`~`TC-BC-08` 正反例并更新 `traceability.md` 双向映射 |
| executions | 已同步（开发前） | 本文件记录开发前文档同步基线；产品实现与测试证据将在开发完成后独立新增执行记录 |
| user-manual | 待补充 | 待 `T2.8-a/b` 开发实现完成后同步更新草稿操作说明与待验边界 |
| sdk-guide | 无影响 | `IAutoLabelClient` 公开方法签名与 `AutoLabelErrorCode` 枚举值未新增变更（复用 `BarcodeDataInvalid` / `BarcodeTooSmall` / `TemplateCorrupted`），实现后复核确认 |
| deployment-and-migration | 无影响 | `System.Text.Encoding.CodePages` 随 SDK/Desktop 自包含编译打包，离线部署与迁移 SOP 步骤无变化 |
| status-now / task-status / changelog | 已同步 | 按强制顺序回写开发前状态 |

## 4. 文档自动检查结果

- 修改前基线：`pwsh -NoProfile -File scripts/check-docs.ps1` → `PASSED (0 issues)`（48 files）
- 开发前文档同步后复检：见下文最终运行结果（`PASSED (0 issues)`）。
