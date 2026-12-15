# BarTender 2016 功能与迁移调研

本调研依据 BarTender 2016 官方文档，结合已确认需求整理。尚未检查实际 `.btw` 文件或在用户的授权环境中验证，不能据此判断存量模板的实际功能分布或自动迁移成功率。

## 功能与首期范围

| 方面 | BarTender 2016 文档说明 | 当前项目及迁移关注点 |
| --- | --- | --- |
| 文档和版式 | 一个 `.btw` 文档可含多个模板和数据输入表单，同一文档的模板尺寸相同。 | 首期设计器按单张标签设计。应盘点旧文件是否含多个模板或条件选择，避免把一个文件误当成一个版式。 |
| 数据来源 | 支持固定数据、时钟、数据库、命名数据源、外部文件、对象值及 VBScript 等。 | 已确认固定值、人工输入、日期时间、流水号和 SDK 命名传值。数据库及脚本依赖需识别和分类，具体迁移方式待定。 |
| 数据转换 | 支持字符过滤、截取、替换、日期偏移、序列化、前后缀和 VBScript 等。 | 首期规则范围小于旧软件。遇到不支持的转换时需明确标识，不能当作完整迁移。 |
| 打印数量 | 支持序列号数量和每个序列号的份数。 | 人工打印已确认分别设置，SDK 不负责流水号递增。 |
| 打印优化 | 可借助驱动及打印机原生字体、图形缓存、原生序列化和可变数据优化。 | 项目优先打印效果。不同品牌与型号需实测尺寸、扫描、速度及驱动状态，不能仅凭预览推断。 |
| 自动调用 | 2016 Automation 的命名数据源可由程序读取或赋值，BTXML 也支持设置命名数据源后打印。 | 新 SDK 计划使用设计人员指定的字段名。应盘点现有调用所用名称及数据规则。 |

来源：[文档与模板](https://help.seagullscientific.com/2016/en/Content/CreateModifyDocs_LP.htm)、[数据来源](https://help.seagullscientific.com/2016/en/content/Select_Data_Source.htm)、[数据转换](https://help.seagullscientific.com/2016/en/content/HIDD_DATASOURCEPAGE.htm)、[打印设置](https://help.seagullscientific.com/2016/en/Content/Printing_Label_Formats.htm)、[命名数据源接口](https://help.seagullscientific.com/2016/en/Subsystems/ActiveX/Content/NamedSubStrings_collection_.htm)。

## 迁移验证

- 在已授权的 BarTender 2016 Automation 环境中，用真实模板检查可导出的版式、对象属性、命名数据源和规则。官方文档列有图片导出和打印机代码模板导出，但这不证明能导出完整且可编辑的版式与规则。BTXML 可设置数据源并发起打印，也不能据此认定它是完整模板转换格式。
- 先选代表性样本，覆盖常用标签尺寸、单列和多列、文字、图片、常见条码、SDK 命名数据源，以及现场实际使用的特殊规则。记录每项可自动迁移、需人工重建或暂不支持。
- 用同一组及变化后的输入值分别打印，测量位置和尺寸，核对可读文字与扫码内容。使用实际设备和标签纸验证，设备型号与测量方法仍待确定。
- 先前“自动带入版式和字段规则”是目标，实际可读取程度需要样本验证。转换结果应供人员校对，不支持的功能需要明确呈现。

来源：[2016 文件菜单](https://help.seagullscientific.com/2016/en/Content/HID_MAIN_MENU1.htm)、[BTXML 设置命名数据源](https://help.seagullscientific.com/2016/en/Subsystems/BTXML/Content/Setting_Label_Field_Data.htm)、[VBScript 转换](https://help.seagullscientific.com/2016/en/Subsystems/BTVBScript/Content/sib_intro_vb_script_transform.htm)。

## 尚需现场确认

- 旧模板是否实际使用多模板文档、数据库、VBScript、日期偏移或特殊序列化，及其数量。
- 典型 `.btw` 文件、现有程序调用代码、打印机型号、标签纸参数和扫码设备。
- 辅助迁移无法识别某项内容时，操作员如何处理，以及何种情况可以投入使用。
- Windows 驱动在实际设备上能否读取所需纸张尺寸，条码尺寸检查的判定依据。

## 两份样本的只读检查

- `Y00001_33.btw`（SHA-256 `30c73847e84b3e34705a70991fc05ca6f3801068a1af44229a159073fbc8dc5c`）文件头标记 BarTender 10.1 SR4、Enterprise Automation 和 Zebra ZT410 203 dpi。文件中嵌入的图像展示公司标识、产品编号、数量、批次、客户料号、序列号、日期代码、多条一维码、一个二维图案及竖排文字。
- `M00001_15.btw`（SHA-256 `694be9148dec36ba9bde63786010e0907f2a27f4d140cb5a50e51979b3d5a0cb`）文件头同样标记 BarTender 10.1 SR4、Enterprise Automation，关联 Zebra ZT410 300 dpi。嵌入图像展示产品编号、批次、数量、日期代码、序列号、ERP 编码、多条一维码和一个二维图案。
- 文件头所记版本是样本文件的元信息，与用户所述可用的 BarTender 2016 Automation 迁移环境分别记录，不能据此推定实际使用版本或兼容性。
- 嵌入图像可用于初步比较版式，但不能单独证明当前模板内容、物理尺寸、码制、扫码结果、SDK 字段名、数据库或脚本规则。后续只读 SDK 检查见下文，尚未实际打印验证。
- 本机 `bartend.exe` 文件版本标记为 2016 R3。官方说明 BTXML 的打印响应可包含页面、模板、对象和数据源详情；该能力可能有助于迁移调研，但需要验证触发方式，不能据此宣称无需打印即可完整提取可编辑定义。

来源：[BTXML 响应](https://help.seagullscientific.com/2016/en/Subsystems/BTXML/Content/XMLResponseOverview.htm)。

## 本机 SDK 只读验证

- 通过本机 BarTender .NET Print Engine SDK 启动 `2016 R3 / Enterprise Automation`，打开两份样本的临时副本，读取后以不保存更改的方式关闭文档和引擎。未调用打印接口。
- 将读取单位设置为毫米后，两份样本的 `LabelWidth` 和 `LabelHeight` 都为 `80.01 × 50.013 mm`。这是本次打开后的 SDK 返回值，是否与现场实物一致仍需核对。
- `Y00001_33.btw` 读取到 10 个命名数据源：`PN`、`PRODUCT_DATE`、`CPN`、`SHIPUNIQUECODE`、`LOGOFLAG`、`QTY`、`LOTNO`、`ENCRYPTION`、`PRODUCT_DC`、`MSL`。
- `M00001_15.btw` 读取到 9 个命名数据源：`HF`、`PN`、`PRODUCT_DATE`、`SHIPUNIQUECODE`、`FACTORY`、`DC`、`QTY`、`LOTNO`、`MSL`。
- 两份文档的 `DatabaseConnections.Count` 均为 0，结果仅表示本次 SDK 未列出文档级数据库连接，不能证明没有外部文件、脚本或其他依赖。命名数据源类型返回 `ScreenData`，不能据此确定 SDK 字段的业务含义或完整转换逻辑。
- 两个文件头原打印机分别为 Zebra ZT410 203 dpi、300 dpi。本机没有这两个打印机，SDK 打开时均解析到 Epson。前者读取到 2 列、5 行和 215.9 × 279.4 mm 纸张，后者读取到 1 列、1 行和 81.991 × 53.01 mm 纸张；这些是当前环境下的返回值，不能当作原设备的排版参数。BarTender 官方说明找不到原打印机及同型号设备时会使用 Windows 默认打印机。
- 当前验证证明可读出部分结构化字段及页面属性，尚未验证文本和条码对象的坐标、码制、图片、脚本、字段关联及规则是否可完整提取。需要进一步验证 BTXML 或其他官方接口及原打印机驱动环境。

来源：[打印机选择行为](https://help.seagullscientific.com/2016/en/content/Printing_Label_Formats.htm)。

## BTXML 虚拟打印探测

- 在确认 `Microsoft Print to PDF` 是虚拟驱动后，对两份临时副本分别执行 BTXML 打印命令，并在弹出虚拟打印文件保存对话框时取消；未生成 PDF，也未向实体打印机发送任务。两次响应均为 `JobLastStatus=Error`、`JobCompleted=false`，不能作为打印成功或打印效果的证据。
- 即使作业被取消，响应中仍返回了标签对象和数据来源。本次 `M00001_15.btw` 响应包含 23 个对象：17 个文字、5 个 Code 128、1 个 Data Matrix；其中 5 个对象数据来源标为 `Visual Basic Script`，包括 Data Matrix 条码。条码关联还有 `Label Object String` 类型。
- 本次 `Y00001_33.btw` 响应包含 25 个对象：16 个文字、6 个 Code 128、1 个 Data Matrix、2 个 `MergeFields` 条件项。Data Matrix 对象包含 11 个有顺序的数据来源，包含对象值引用、`PRODUCT_DATE` 和 `ENCRYPTION` 命名数据源。条件项本次响应存在，但其具体触发规则仍需进一步验证。
- 两份响应中的对象都没有返回 `Object.Properties/Property`。因此本次仅证明可获取对象类别、码制及部分数据来源，不证明可提取坐标、字体、脚本源码、引用目标和完整转换规则。SDK 提供的 `SubString.SerializeBy` 属性并不能单独证明字段启用了序列化。
- XML 响应包含样本标签的实际业务值及环境信息，保存在 `docs/bartender-probe/`，供本地后续核查。输出文件的 XML 编码声明已调整为实际写入的 UTF-8，内容未作为完整模板定义使用。
- `M00001_15.btw` 在虚拟打印时产生纸张尺寸不受支持、已自动调整的警告；由于真实 Zebra 驱动未安装，本次结果不可用于位置、尺寸或打印质量验收。
