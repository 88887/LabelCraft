# ADR-0008：从 `.albl` 导出 `.btw`

状态：方案 A 已于 2026-12-22 获用户确认；已在隔离目录完成 BarTender 2016 R3 版本映射与嵌入图像持久性实测，T4.4-a/b/c 编码与自动化测试已完成，待独立复核与实机/10.1 跨环境补验。

## 背景与决策

主线报告本机 BarTender 2016 R3（11.0.3.3094）反射结果：.NET Print SDK 的 LabelFormatDocument 仅提供 Save/SaveAs，ActiveX COM 无从零新建设计对象能力。采用 300 DPI 1:1 静态底图（经纯托管 `PngDpiMetadataInjector` 写入 `pHYs` 300 DPI = 11811 px/m 元数据），复制预置单图种子 `.btw` 至工作区外隔离临时目录，由子进程调用 COM 的 `MeasurementUnits=3`（`btUnitsMillimeters`）、`PageSetup`（带单位参数 `3`）、`PicturePath` + `PercentWidth/Height=100`、`SaveAsVersion` 和 `SaveAs` 生成真实文件，可选同目录设计规格 JSON（`.albl-spec.json`）。原设计对象不可分别编辑。种子资产（`BarTenderPictureSeed.btw`）须由部署环境提供或放置于 `Assets/`/`%LocalAppData%\AutoLabel\`（许可合规、仅含 1 个 Picture 对象，禁止打包第三方版权样本或修改原始样本）。

## 隔离目录实测结论（2026-12-22，本机 BarTender 2016 R3 11.0.3.3094）

1. **版本映射实测**：
   - `SaveAsVersion = 1100` → 文件头实测写入 `Document: CompatibleVersion=2016 R1; ArchiveVersion=88734`（映射为 `BarTenderTargetVersion.Version2016R1` / 协议值 `2016R1`）。
   - `SaveAsVersion = 1010` → 文件头实测写入 `Document: CompatibleVersion=10.1; ArchiveVersion=88634`（映射为 `BarTenderTargetVersion.Version10_1` / 协议值 `10.1`）。
   - 导出前均校验证明目标 `.btw` 文件头包含期望的 `CompatibleVersion=` 标记，否则 fail-closed 拒绝输出。
2. **嵌入式图像持久性与 1:1 物理尺寸实测**：
   - 通过 COM 设置 `PicturePath` 后调用 `SaveAs`，BarTender 将底图**完整嵌入**至 `.btw` 内部；实测删除临时源 PNG 并移动 `.btw` 至另一目录后，BarTender 2016 R3 重开并导出渲染图仍完整保留原图内容，不依赖临时目录外链。
   - 配合 PNG `pHYs` 300 DPI 元数据与 `PercentWidth=100`、`PercentHeight=100`、`X=0`、`Y=0`，实测 `60×40 mm` 标签页面与图片对象精确对齐至 `59.995×40.005 mm`（BarTender 1/1000 英寸量化精度内）。

无 BarTender、种子缺失、COM 不可用、版本不支持或子进程失败时 fail-closed；清理隔离目录，不输出伪造 `.btw`。默认不覆盖目标。超时路径严格遵循「不干预外部 `bartend.exe`」原则（与既有 `LocalBarTender2016SdkProbe` 一致）：仅强杀本次拉起的脚本子进程并等待退出（记录异常或未退出诊断日志），随后重试清理隔离目录，绝不按 PID 跨进程强杀 `bartend.exe` 以杜绝并发或 PID 复用误杀用户实例的风险；若极端超时下外部 `bartend.exe` COM 进程仍暂持隔离目录句柄，清理重试失败仅记录脱敏诊断日志且不影响任何源 `.albl` 或目标 `.btw` 文件（外部 COM 进程的实机超时句柄释放行为未实测，列为已知运行边界）。BarTender 10.1 独立低版本环境的实际打开验证因本机仅安装 2016 R3 保持待验证。
