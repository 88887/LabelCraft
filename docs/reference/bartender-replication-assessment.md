# BarTender 2016 本机功能盘点与复刻可行性评估

本评估以本机安装为准（`C:\Program Files\Seagull`），结合已完成的 SDK 只读验证与 BTXML 虚拟打印探测，判断「新软件能否复刻 BarTender 的相关功能」。

## 本机环境事实

- 主程序 `bartend.exe`：文件版本 `11.0.3.3094`，产品版本 **2016 R3**；此前验证以 **Enterprise Automation** 许可运行。
- Print Engine SDK：`Seagull.BarTender.Print.dll`（11.0.3.3094）；Print Server SDK：`Seagull.Services.PrintScheduler.dll`。
- 安装布局：`BarTender Suite\`（设计器与引擎）、`Printer Drivers\`（Seagull 原生打印驱动包 12.3）。

## 功能全景（按安装组件盘点）

| 领域 | 本机证据 | 说明 |
| --- | --- | --- |
| 设计器 | `bartend.exe`、`Seagull.Wpf.dll`、DevExpress/Codejock UI 组件 | 可视化标签设计、模板、数据输入表单 |
| 条码引擎 | `BarCode_Aztec/Code93i/Composite/DataMatrix/DotCode/GridMatrix/HanXin/iQRCode/MaxiCode/QRCode.dll` + 内核一维码 + `usps4cb.dll`（USPS） | 覆盖常见一维、二维、复合码及 USPS 专用码 |
| 图像/PDF | `LEADTOOLS\`、`QuickPDF\`、`SLImage.dll` | 图像处理与 PDF 渲染 |
| 数据库连接 | `FirebirdSql`、`IBM.Data.DB2`、`Npgsql`(PostgreSQL)、`Oracle.ManagedDataAccess`、`System.Data.CData.MySQL`、`EntityFramework`、`Database\`(SQL Server 脚本) | 多数据库数据源 |
| 云/存储 | AWS SDK(`AWSSDK.S3.dll`)、`SecureBlackbox.*`(SFTP/FTP/DAV/HTTP/LDAP)、`Librarian.exe` | 云端/网络文档库与文件传输 |
| 打印驱动 | `Printer Drivers\Packages\12.3\Seagull_PrintModule_ZPL.dll`、`Seagull_ConfigModule_ZPL.dll`、`Seagull_V3_Print.dll` | Seagull 原生驱动内核，ZPL 打印模块 |
| 驱动覆盖 | `ThermalPrinters.xml` 收录 **62 个品牌**，含 Zebra、TSC、Godex、Postek、Datamax、Intermec、SATO 等 | 按品牌原生驱动，直接输出打印机指令 |
| 自动化/集成 | `Integration.Service.exe`、`IntegrationBuilder.exe`、`PrintScheduler.Service.exe`、`EventSystem.*`、`BarTender.Services.Integrations.dll` | 集成生成器、打印调度、事件路由 |
| 周边 | `BatchMaker.exe`、`HistoryExplorer.exe`、`ReprintConsole.exe`、`PrintStation.exe`、`Maestro.exe`、`Librarian.exe`、`BtwConv.exe` | 批处理、历史、补打、打印站、集中管理、文档库、文档转换 |
| XML 接口 | `XMLLabel_2.0.xsd`、`XMLPages_2.0.xsd`、`XMLResponse_2.0.xsd`、`XMLFormatChecksum_2.0.xsd`、`btxmlscript_*.xsd` | 文档/页面/响应/校验的 XML 协议 |

## 复刻可行性分级

### 第一档：可复刻，且已在首期范围内

- **设计器基础元素**：文字、一维/二维码、图片、分隔线、边框；拖动定位、拖边调大小、按毫米输入位置尺寸。标准 UI + 2D 绘图即可实现。
- **常用条码**：Code 128、Code 39、EAN-8/13、UPC-A/E、ITF-14、GS1-128、QR、Data Matrix、PDF417。有成熟的条码库（如 ZXing.Net、BarcodeLib 或商用库）可用，属标准算法。
- **打印业务逻辑**：固定内容重复、流水号递增、补打、本机进度保存。纯应用逻辑。
- **通过 Windows 驱动打印**：与 ADR-0002 一致，走 Windows 打印假脱机。

结论：首期目标（设计 + 打印 + 常用条码 + 流水号）的**核心可复刻**。

### 第二档：可复刻，但成本或风险显著

- **多品牌打印保真（与「打印效果优先」直接冲突）**：BarTender 靠 `Seagull_PrintModule_ZPL.dll` 等**原生驱动**直接生成各品牌打印机指令，实现条码原生下发、字体缓存、可变数据优化和速度保证。新软件按 ADR-0002 走 Windows 驱动（Zebra 的 ZDesigner、TSC 通用驱动等），**不经过 Seagull 这套原生驱动**。这是「打印效果优先」下最大的不确定项，必须逐型号实机验证尺寸、缩放、偏移与扫码效果。
  - 已确认这些原生模块**不能直接被第三方程序调用**：`Seagull_PrintModule_ZPL.dll` 是原生 C++ 插件（ProductName「ALL Driver (Engine)」），仅导出 6 个未文档化的驱动框架函数（`CreatePrinterModel`、`CreatePrtDev`、`DestroyPrinterModel`、`DestroyPrtDev`、`GetDriverConfigDependencies`、`DllMain`），且依赖 `Seagull_DriverCore.dll` / `Seagull_PrintBase.dll` 才能运行；安装目录和 SDK 中都没有对应的头文件/库/类型库。绕过 BarTender 直接调用属于未公开接口，且违反 Seagull 许可条款。
- **数据转换**：字符过滤/截取/替换/日期偏移/序列化可复刻；**VBScript 需内嵌脚本引擎**，首期不建议纳入，遇到时按「不支持需人工处理」呈现。
- **存量版式自动复刻**：BTXML 响应能拿到对象类别、码制和部分数据来源，但**拿不到坐标、字体、脚本源码和完整转换规则**。因此「自动导出完整可编辑版式」不可行；只能走「工具带结构 + 人工校对」的半自动迁移（已记录在需求中）。

### 第三档：不建议复刻，首期不必要

- Librarian（文档库/版本）、Maestro（集中管理/集群）、HistoryExplorer（打印历史中心库）、BatchMaker、ReprintConsole、Integration Builder/Service、Web Print、System Database、云存储、多数据库连接、事件系统（SMTP/AOL 等）。

这些面向多厂区、多用户、集中管控的场景，与本项目「内部单机、按模板打印」的首期定位不符，复刻成本极高且无对应需求。

## 结论

- 对**首期范围**而言，BarTender 的「设计器 + 条码 + 打印 + 流水号」是可复刻的，技术上没有不可逾越的障碍。
- 真正的风险集中在两点，都与「打印效果优先」相关：
  1. **多品牌打印保真**：不复刻 Seagull 原生驱动，改用 Windows 驱动后，Zebra/TSC/国产品牌的实际打印效果必须逐型号验证（尺寸、缩放、偏移、扫码）。
  2. **存量模板迁移**：官方接口不能完整导出可编辑版式，自动迁移只能到「带结构 + 人工校对」为止。
- 结论：**可以复刻首期所需功能，但「打印保真」和「版式迁移」不能靠复刻 BarTender 内部实现来解决，只能靠实机验证 + 人工校对闭环。**
