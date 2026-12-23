# ADR-0008：从 `.albl` 导出 `.btw`

状态：
- **T4.4 原方案 A（300 DPI 静态底图 + COM 替换单图种子）**：**已被 T4.4-RC1 替代**（用户于 2026-12-22 明确拒绝整图静态导出方式；下方保留历史决策与实测证据，不删改）。
- **T4.4-RC1 现行方案（纯托管原生可编辑 MFC `CArchive` `.btw` 序列化器）**：已于 2026-12-22 获用户批准进入 L3 实施；主线已完成阶段 1/2 隔离 PoC（纯代码生成多对象混合原生 `.btw` 并由本机 BarTender 2016 R3 零报错打开、回读属性与导出 300 DPI 渲染图），待纯净原语提取、正式编码、net472/net10 回归与独立复核。

## T4.4-RC1 决策：纯托管原生可编辑 `.btw` 生成器（2026-12-22）

1. **格式结构实测结论**：
   - `.btw` 为 4 段封装：`明文 ASCII 头` → `0x1A` → `未压缩二进制前导头（小端 uint32 ArchiveVersion）` → `2 张缩略图 PNG + 00 01` → `zlib (78 9C)` 压缩的 Microsoft MFC `CArchive` 对象流（无外层加密、无防篡改签名或整体长度偏移表）。
   - 主体流以 `uint16 N` + `N` 个顺序对象（首次写 `FF FF <schema> <len> <ASCII 类名>` 分配自增 class PID，后续同类写 `0x8000 | classPID`）+ `uint16 N` Z-Order 实例 PID 表 + 尾段（同步更新 `BackgroundData`/`DialogData` 实例 PID）组织。
   - 坐标与页面尺寸/边距统一为小端 `int32`（单位 `1/1000 英寸`，`round(mm / 0.0254)`）；文本字体采用标准 92 字节 Windows `LOGFONTW`（`lfHeight = -round(pt * 20)` twips）；字符串采用 MFC Unicode `CString` 编码。
2. **统一输出格式与版本契约**：
   - 纯托管 `.NET Standard 2.0` 生成器统一输出 **BarTender 10.1 兼容格式（`ArchiveVersion = 88634`）**，彻底消除对本机安装 BarTender 与外部单图种子 `BarTenderPictureSeed.btw` 的运行时依赖（无 BarTender 冷机可离线导出）。
   - 桌面与 MCP 保留已有 `2016R1` / `10.1` 目标版本输入以避免破坏调用方，但对外诚实区分**请求兼容目标**与**实际输出格式版本（`10.1`）**，不得将实际 10.1 格式谎称为 2016 R1 格式。
   - **兼容性证据边界**：本机仅安装 BarTender 2016 R3（11.0.3.3094），已验证 2016 R3 可原生打开、回读与渲染所生成的 10.1 格式文件；BarTender 10.1 独立低版本本体与其他 2016+ 版本打开仍须在对应实机环境补验，未实测前不宣称已验证。
3. **纯净原语合规红线**：
   - 严禁复用或打包客户/第三方存量 `.btw` 样本（如 `Y00486_61.btw`）。正式内置原语仅允许从本机 BarTender 2016 全新创建的空白纯净 10.1 参考模板（不含任何第三方素材）提取，并剥离个人作者名、本地打印机路径与冗余命名数据源后内置于 `AutoLabel.Core`。
4. **一期对象范围与降级边界**：
   - 支持页面设置（`FormatData`）、文本（`TextData`）、五类条码（`BcC128Data`、`BcC39Data`、`BcEan13Data`、`BcQrCodeData`、`BcDatamatrixData`）、矩形（`BoxData`）、线条（`LineData`）、图片图层（`PictureData`）。
   - 暂不支持的高级特性必须返回可定位的 `Warnings`；无法安全表达时 fail-closed 返回稳定 `AutoLabelErrorCode`。

---

## 历史记录：原方案 A 背景与实测结论（已被 T4.4-RC1 替代，仅作归档）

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
