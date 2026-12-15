# 需求—设计—任务—测试 双向追溯矩阵（RTM）

> 本表维护 [PRD](../design/prd.md) 中每条已确认需求（`REQ-*`）到研发任务（[task-plan.md](../governance/task-plan.md)）、Stitch 页面（[ui-coverage.md](../design/ui-coverage.md)）及测试案例（[test-cases.md](test-cases.md)）的映射。范围排除项以文档审查验证；短横线表示不适用，并非测试通过。需求变更时必须同步更新本表与回归范围。

> 表中状态及后续分期记录保留当时结论。当前进度见[现状快照](../governance/status-now.md)，按版本核查[执行记录](executions/)与[任务流水](../governance/task-status.md)。同一编号补充步骤后需重新验证。

| 需求编号 | 需求摘要 | 关联页面 | 关联任务 | 对应测试案例 | 建表时验证状态 |
| --- | --- | --- | --- | --- | --- |
| **REQ-SCOPE-01** | Windows 10/11 桌面与 C# SDK、分阶段替代 | 全部 | T1.1, T3.4, T4.3 | `TC-SDK-12`, `TC-HW-05`；Windows 10/11 环境回归待补 | 未执行，覆盖不完整 |
| **REQ-SCOPE-02** | 首期范围与排除项 | 全部 | T1.1, T4.3 | 文档范围审查；无对应独立功能案例 | 未执行 |
| **REQ-SCOPE-03** | DOC/PDF 自动生成不纳入首期 | — | — | 文档范围审查；无首期实现案例 | 未执行 |
| **REQ-AUTH-01** | 启动默认直接进入模板设计模式（免密直接制版与试打） | UI-02 | T2.1, T2.1-RC2 | `TC-UI-01`（已废弃）、TC-UI-01a | 未执行 |
| **REQ-AUTH-02** | 双模式免密一键切换、日常打印只读门禁与历史本地配置兼容 | UI-01, UI-02 | T2.1, T2.2, T2.1-RC2 | `TC-UI-02`（已废弃）、`TC-UI-09`（已废弃）、TC-UI-02a、TC-UI-09a | 未执行 |
| **REQ-FILE-01** | `.albl` 单文件自包含（图片/偏移/上次值/进度） | UI-01, UI-02 | T1.2 | `TC-FILE-01` | 未执行 |
| **REQ-FILE-02** | 改名/移动续号；另存为独立分叉；外部覆盖直接沿用新文件进度 | UI-02 | T1.2, T1.3 | `TC-FILE-02`, `TC-FILE-03`, `TC-FILE-09` | 未执行 |
| **REQ-FILE-03** | 保存直覆；本机记住打印机；仅软件内展示缩略图（无 Shell 扩展） | UI-01, UI-02 | T1.2, T2.1 | `TC-FILE-06`, `TC-FILE-07`, `TC-UI-04` | 未执行 |
| **REQ-FILE-04** | 流水号原子写入、跨进程保护、损坏/高版本 fail-closed | UI-06 | T1.3 | `TC-FILE-04`, `TC-FILE-05`, `TC-FILE-08` | 未执行 |
| **REQ-DES-01** | 单张宽高、多列、列间距与整体偏移（不改元素坐标） | UI-03 | T1.5, T2.5 | `TC-VAL-11`, `TC-UI-08` | 未执行 |
| **REQ-DES-02** | 文字/条码/图片/线框样式与四向旋转、条码 BT 尺寸(X)与 12 码制特殊选项、按类型唯一命名 | UI-02, UI-08 | T1.5, T1.6, T2.4, T2.7-RC1, T2.8, T2.8-RC1 | `TC-VAL-09`~`12`、TC-UI-17b、`TC-BC-01`~`05`、`TC-BC-07`、`TC-BC-08`、`TC-BC-09`、`TC-BC-10`、`TC-BC-11`、`TC-BC-12` | 未执行 |
| **REQ-DES-03** | 拖拽/mm输入/网格吸附不打印/对齐分布/撤销重做、画布对象定点放置与自定义光标、画布视图自适应缩放跟随、条码尺寸(X)画布联动、对象改名、编辑入口与面板调高 | UI-02, UI-08 | T2.4, T2.4-RC1, T2.4-RC2, T2.4-RC3, T2.4-RC6, T2.4-RC7, T2.4-RC8, T2.7-RC1, T2.7-RC4, T2.8 | `TC-UI-07`, `TC-UI-10`, `TC-UI-11`, `TC-UI-12`, `TC-UI-16`、TC-UI-16a、TC-UI-16b、TC-UI-16c、TC-UI-16d、TC-UI-16e、TC-UI-16f、TC-UI-16g、TC-UI-16h、TC-UI-17a、TC-UI-17b、TC-UI-19a、`TC-BC-07` | 未执行 |
| **REQ-DES-04** | 字段规则与多段数据组合、统一日期时间入口、名称与默认输入值、条码可读性页配置 | UI-02, UI-04, UI-08 | T1.4, T1.6, T2.6, T2.7-RC1, T2.7-RC4, T2.8 | `TC-VAL-04`, `TC-VAL-05`, `TC-VAL-13`、TC-UI-19a、TC-UI-19b、TC-DS-08a、TC-UI-20a、`TC-BC-06`、`TC-BC-07` | 未执行 |
| **REQ-DES-05** | 流水号前后缀/位数上限及改前后缀/增位/缩位/初始号规则 | UI-04 | T1.3, T1.4, T2.6 | `TC-BATCH-01`, `02`, `04`, `05`, `06` | 未执行 |
| **REQ-DES-06** | 数据源子字符串树：新建/删除/复制粘贴/排序、类型切换、自动建字段（2026-12-12 新增）、名称共享与类型分离、控制符及实时预览 | UI-08 | T2.7, T2.7-RC1 | `TC-DS-01`, `TC-DS-07`、TC-DS-07a、TC-DS-07b、TC-UI-19b、TC-UI-20a 、TC-DS-09、TC-DS-12、TC-DS-16 | 未执行 |
| **REQ-DES-07** | 对象值引用及无效/循环引用拦截（2026-12-12 新增） | UI-08, UI-06 | T2.7 | `TC-DS-02`, `TC-DS-03` | 未执行 |
| **REQ-DES-08** | 子字符串转换（默认值/查找替换/大小写/截断/前后缀）（2026-12-12 新增） | UI-08 | T2.7, T2.7-RC3, T2.7-RC4 | `TC-DS-04`, `TC-DS-06`, `TC-DS-08` 、TC-DS-09、TC-DS-11、TC-DS-12、TC-DS-13、TC-DS-14、TC-DS-15 | 未执行 |
| **REQ-DES-09** | 子字符串数据类型（字符过滤/数值格式）及不符拦截（2026-12-12 新增） | UI-08, UI-06 | T2.7 | `TC-DS-05`, `TC-DS-06` 、TC-DS-09、TC-DS-10、TC-DS-11 | 未执行 |
| **REQ-DES-10** | 形状分类预设、几何参数、1bpp 样式与属性交互 | UI-02, UI-08 | T2.9 | TC-SHP-01, TC-SHP-02, TC-SHP-03, TC-SHP-04, TC-SHP-05, TC-SHP-06, TC-SHP-07, TC-SHP-08 | 未执行 |
| **REQ-PRT-01** | 带出上次值、扫码枪回车跳转、直接打印免预览 | UI-01 | T2.2 | `TC-UI-03` | 未执行 |
| **REQ-PRT-02** | 固定/流水号打印、手改起始号覆盖、队列失败不回退 | UI-01 | T1.4, T1.8, T2.2 | `TC-BATCH-03`, `08`, `TC-UI-06` | 未执行 |
| **REQ-PRT-03** | 单张单次系统时钟快照（跨午夜日期时间一致） | UI-01, UI-05 | T1.4 | `TC-BATCH-07` | 未执行 |
| **REQ-PRT-04** | 多列排布（同号连续、末排留空、新排起打） | UI-01, UI-05 | T1.4, T1.8 | `TC-BATCH-09`~`11` | 未执行 |
| **REQ-PRT-05** | 独立逐号预览（不推进流水号进度） | UI-05 | T2.3 | `TC-UI-05` | 未执行 |
| **REQ-VAL-01** | 缺失字体、无效打印机、驱动纸张核对与错误码脱敏 | UI-03, UI-06 | T1.5, T1.7, T1.8, T2.3 | `TC-VAL-01`~`03`, `TC-VAL-15` | 未执行 |
| **REQ-VAL-02** | 必填/定长/数量/位数上限/码制及特殊选项合法性拦截 | UI-06 | T1.6, T1.7, T2.3, T2.8, T2.8-RC1 | `TC-VAL-04`, `05`, `TC-BATCH-02`, `08`, `TC-BC-02`~`05`, `TC-BC-08`, `TC-BC-11`, `TC-BC-12` | 未执行 |
| **REQ-VAL-03** | 文字换行溢出与目标 DPI 条码尺寸(X)清晰度拦截 | UI-06 | T1.5, T1.6, T1.7, T2.3, T2.8 | `TC-VAL-06`~`08`, `TC-BC-01` | 未执行 |
| **REQ-SDK-01** | `net472`(x86/x64) & `net10.0` 无 UI 进程内调用 | — | T3.1, T3.4, T2.8 | `TC-SDK-01`, `TC-SDK-12`, `TC-BC-08` | 未执行 |
| **REQ-SDK-02** | 独立字段查询（含同名多字段逐个返回） | — | T3.1 | `TC-SDK-02` | 未执行 |
| **REQ-SDK-03** | 大小写/查重/未知字段/同名校验/不写回/流水号不递增 | — | T3.2 | `TC-SDK-03`~`09` | 未执行 |
| **REQ-SDK-04** | 同模板并发排队（前错不阻后）与 10 万张分批回调 | — | T3.3 | `TC-SDK-10`, `TC-SDK-11` | 未执行 |
| **REQ-SDK-05** | SDK 单张预览、缩略图、严格校验与只读并发 | — | T3.5 | `TC-SDK-13`~`16` | 部分通过（Win11 `net10`/`net472` x86/x64 自动化与二次独立复核通过；Win10/跨会话/整体待验） |
| **REQ-MIG-01** | BarTender 2016 只读解析辅助迁移与旧进度人工核实 | UI-07 | T4.3 | `TC-HW-05` | 未执行 |
| **REQ-ACC-01** | ±1 mm 实机打印保真（1bpp 1:1 DPI）与 12 码制扫码 | — | T1.5, T1.6, T1.8, T2.8, T4.1, T4.2 | `TC-VAL-09`, `10`, `14`, `TC-BC-01`~`06`, `TC-BC-08`, `TC-HW-01`~`04` | 未执行 |


## 反向索引与未闭环项

以下为案例归属，组合案例可对应多条需求；具体任务以任务计划中的案例列为准。范围排除项通过评审而非虚构功能测试验证。

| 案例 | 需求 |
| --- | --- |
| TC-FILE-01~09 | REQ-FILE-01~04；TC-FILE-08 同时验证工程格式与锁；TC-FILE-09 验证外部覆盖直接沿用 |
| TC-BATCH-01~11 | REQ-DES-05、REQ-PRT-02~04、REQ-VAL-02 |
| TC-VAL-01~15 | REQ-DES-01、REQ-DES-02、REQ-DES-04、REQ-VAL-01~03、REQ-ACC-01；TC-VAL-15 同时验证工程错误码与脱敏 |
| TC-SDK-01~12 | REQ-SDK-01~04、REQ-SCOPE-01 |
| TC-SDK-13~16 | REQ-SDK-05、REQ-SDK-01、REQ-SDK-03；T3.5 |
| TC-UI-01~09 | REQ-AUTH-01~02、REQ-FILE-03、REQ-DES-01、REQ-DES-03、REQ-PRT-01~02、REQ-PRT-05 |
| TC-HW-01~05 | REQ-ACC-01、REQ-MIG-01、REQ-SCOPE-01；TC-HW-04 为按需触发的工程方案验证 |

现有映射不是验收闭环：Windows 10/11 双环境、迁移后的同数据新旧实打及字段组合核对、SDK 逐张结果在无回调和失败时的语义尚缺完整案例或契约；分别在 T3.1/T3.3、T4.3 开发前补齐。硬件案例须按实际条件执行，不能用文档审查代替。
# 2026-12-10 复核补充追溯

- REQ-FILE-01/04 → T1.2 → TC-FILE-10、TC-FILE-11、TC-FILE-12（待修复及执行）。
- REQ-FILE-04 → T1.3 → TC-FILE-08、TC-FILE-13、TC-FILE-14（待实现及执行；跨会话须实际环境）。



## 2026-12-11 七页差距子项双向追溯（待执行）

| 需求 / 页面 | 新增子项 | 案例（含既有回归） |
| --- | --- | --- |
| REQ-AUTH-01/02、FILE-01~03 / UI-01、02 | T2.1-RC1、T2.2-RC1 | TC-UI-01~04、09、14；TC-FILE-01~03、06、07、09 |
| REQ-PRT-01/02 / UI-01 | T2.2-RC1 | TC-UI-03、04、06、14；TC-BATCH-03、08 |
| REQ-PRT-04 / UI-01、05 | T2.2-RC2 | TC-UI-15；TC-BATCH-09~11 |
| REQ-PRT-05 / UI-05 | T2.3-RC1 | TC-UI-05、13；TC-BATCH-01、02 |
| REQ-DES-03 / UI-02 | T2.4-RC1~RC4 | TC-UI-07、10~12、16；TC-VAL-14 |
| REQ-DES-02/04 / UI-02、04 | T2.4-RC5、T2.6-RC1/RC2 | TC-UI-17、19、20；TC-VAL-04、05、09~13 |
| REQ-DES-05 / UI-04 | T2.6-RC2 | TC-UI-20；TC-BATCH-01、02、04~06 |
| REQ-DES-01、VAL-01 / UI-03 | T2.5-RC1 | TC-UI-08、18；TC-VAL-03、11 |
| REQ-VAL-01~03、FILE-04 / UI-06 | T2.3-RC2 | TC-UI-21；TC-VAL-01~08、15；TC-FILE-04、05 |
| REQ-MIG-01 / UI-07 | T4.3-RC1 | TC-UI-22、TC-HW-05；TC-HW-01/02 实打 |
| REQ-PRT-03 / UI-01、05 | T1.4，整体门禁 | TC-BATCH-07；TC-E2E-01/02 不替代跨午夜专项 |

反向：TC-UI-13→PRT-05；14→AUTH-01、FILE-03、PRT-01/02；15→PRT-04；16→DES-03；17→DES-02/04；18→DES-01、VAL-01；19→DES-04；20→DES-04/05；21→VAL-01~03、FILE-04；22→MIG-01。TC-E2E-01/02 跨 DES-01/04/05、PRT-01/02/04/05、VAL-01/02、FILE-04。所有新增案例待执行，不改变原有历史结果；真实两机、双 Windows 环境、硬件与 SDK 契约门禁仍按计划分别验证。

显式索引：TC-UI-14 → T2.2-RC1；TC-UI-16 → T2.4-RC4；TC-UI-18 → T2.5-RC1；TC-UI-19 → T2.6-RC1；TC-E2E-02 → 整体异常门禁。

## 2026-12-14 T2.7-RC1 六项变更双向索引

按行可从需求或案例反查。适用步骤见[案例集末节](test-cases.md)，原任务 T2.7 的自动化证据仅对应当时版本。下表为本次新增或调整的回归范围，均待执行。

| 变化 | 需求 | 页面 | 案例 |
| --- | --- | --- | --- |
| 管理窗与双击定位 | REQ-DES-04 | UI-02、UI-04 | TC-UI-19。补充步骤 TC-UI-19a |
| 名称统一、面板调高 | REQ-DES-03、REQ-DES-04、REQ-SDK-02、REQ-SDK-03 | UI-02、UI-04、UI-08 | TC-UI-19、TC-SDK-02。补充步骤 TC-UI-19a |
| 数据源初值与转换默认值 | REQ-DES-04、REQ-DES-06、REQ-DES-08、REQ-SDK-03 | UI-04、UI-08 | TC-UI-19、TC-DS-04、TC-DS-08。补充步骤 TC-DS-08a |
| 编辑入口、对象命名、引用与打开旧模板 | REQ-DES-02、REQ-DES-03、REQ-DES-07、REQ-FILE-01 | UI-02、UI-08 | TC-UI-17、TC-DS-01、TC-DS-02、TC-DS-03、TC-DS-07、TC-FILE-10。补充步骤 TC-UI-17a、TC-UI-17b |
| 日期时间入口合并 | REQ-DES-04、REQ-DES-05、REQ-DES-06、REQ-PRT-03 | UI-04、UI-08 | TC-DS-07、TC-UI-19、TC-UI-20、TC-BATCH-07。补充步骤 TC-UI-19b、TC-UI-20a |
| 共享、控制符与树预览 | REQ-DES-04、REQ-DES-06、REQ-DES-08、REQ-DES-09 | UI-08 | TC-DS-04、TC-DS-05、TC-DS-06、TC-DS-07、TC-DS-08。补充步骤 TC-DS-07a、TC-DS-07b、TC-UI-20a |

REQ-DES-06、REQ-DES-07、REQ-DES-09：TC-DS-07c、TC-DS-07d。
REQ-DES-04、REQ-SDK-03：TC-DS-08b。
REQ-FILE-01、REQ-DES-05：TC-DS-01a。

## T2.7-RC1-g 治理工具追溯

工作流第 6、9 节与文档检查规则 ↔ T2.7-RC1-g ↔ TC-DOC-01、TC-DOC-02、TC-DOC-03、TC-DOC-04。第二阶段索引检查 ↔ TC-DOC-05、TC-DOC-06、TC-DOC-07、TC-DOC-08。仅验证治理工具，不对应产品 REQ，不计入产品验收。


## T2.7-RC2 数据源分类追溯（待执行）

REQ-DES-06/07/09、UI-08 → T2.7-RC2 → TC-DS-07c、TC-DS-07d；REQ-DES-04、REQ-SDK-03 → T2.7-RC2 → TC-DS-08b；REQ-DES-05、REQ-FILE-01 → T2.7-RC2 → TC-DS-01a、TC-UI-20、TC-BATCH-04/05/06。反向：TC-DS-07c/07d 对应来源与类型组合；TC-DS-08b 对应变量传值与默认值；TC-DS-01a 对应旧模板与进度兼容。所有新增步骤未执行。

| 需求 | 测试步骤 |
| --- | --- |
| REQ-DES-06、REQ-DES-07、REQ-DES-09 | TC-DS-07c、TC-DS-07d |
| REQ-DES-04、REQ-SDK-03 | TC-DS-08b |
| REQ-FILE-01、REQ-DES-05 | TC-DS-01a |

## T2.7-RC3 双向追溯（开发前，未执行）

| 需求 | 任务 / 页面 | 案例及反向关系 |
| --- | --- | --- |
| REQ-DES-06、REQ-DES-07 | T2.7-RC3 / UI-08 | TC-DS-09、TC-DS-12、TC-DS-16 |
| REQ-DES-08、REQ-DES-09、REQ-VAL-02 | T2.7-RC3 / UI-08 | TC-DS-09、TC-DS-10、TC-DS-11、TC-DS-12、TC-DS-13、TC-DS-14、TC-DS-15 |
| REQ-DES-04、REQ-SDK-03 | T2.7-RC3 / UI-04、UI-08 | TC-DS-13、TC-DS-16 |
| REQ-DES-05、REQ-PRT-02、REQ-FILE-04 | T2.7-RC3 / UI-08 | TC-DS-14、TC-DS-16 |
| REQ-FILE-01、REQ-PRT-03 | T2.7-RC3 / UI-08 | TC-DS-10、TC-DS-16 |

反向以表中每个案例所在行的需求为准；TC-DS-04/05/06/07c/07d 的旧入口与组合预期由 RC3 新案例替代，历史结果不改写，旧版输出仍须回归。

| 案例 | 需求 |
| --- | --- |
| TC-DS-09 | REQ-DES-06、REQ-DES-08、REQ-DES-09 |
| TC-DS-10 | REQ-DES-09、REQ-PRT-03 |
| TC-DS-11 | REQ-DES-08、REQ-DES-09、REQ-VAL-02 |
| TC-DS-12 | REQ-DES-06、REQ-DES-08 |
| TC-DS-13 | REQ-DES-04、REQ-DES-08、REQ-VAL-02 |
| TC-DS-14 | REQ-DES-05、REQ-DES-08、REQ-FILE-04、REQ-PRT-02 |
| TC-DS-15 | REQ-DES-08 |
| TC-DS-16 | REQ-FILE-01、REQ-DES-04、REQ-DES-05、REQ-DES-06、REQ-DES-07、REQ-SDK-03 |

## T2.8 条码与二维码 BarTender 2016 对齐双向追溯（2026-12-14，开发前补齐）

| 案例 | 需求 | 关联任务 / 页面 |
| --- | --- | --- |
| TC-BC-01 | REQ-DES-02、REQ-VAL-03、REQ-ACC-01 | T2.8 / UI-08 |
| TC-BC-02 | REQ-DES-02、REQ-VAL-02、REQ-ACC-01 | T2.8 / UI-08 |
| TC-BC-03 | REQ-DES-02、REQ-VAL-02、REQ-ACC-01 | T2.8 / UI-08 |
| TC-BC-04 | REQ-DES-02、REQ-VAL-02、REQ-ACC-01 | T2.8 / UI-08 |
| TC-BC-05 | REQ-DES-02、REQ-VAL-02、REQ-ACC-01 | T2.8 / UI-08 |
| TC-BC-06 | REQ-DES-04、REQ-ACC-01 | T2.8 / UI-08 |
| TC-BC-07 | REQ-DES-02、REQ-DES-03、REQ-DES-04 | T2.8 / UI-02、UI-08 |
| TC-BC-08 | REQ-DES-02、REQ-VAL-02、REQ-SDK-01、REQ-ACC-01 | T2.8 / — |

## T2.7-RC4 数据源管理入口文案一致性双向追溯（2026-12-15，开发前补齐）

| 需求 | 任务 / 页面 | 案例与补充断言 |
| --- | --- | --- |
| REQ-DES-03、REQ-DES-04 | T2.7-RC4 / UI-02（关联 UI-04） | `TC-UI-19a`（主工具栏「数据源管理」文案、悬停提示「管理共享数据源、日期/时间与流水号规则」、设计模式可见性与打开 `UI-04` 行为） |
| REQ-DES-04、REQ-DES-08 | T2.7-RC4 / UI-08 | `TC-DS-13`（共享变量固定长度兼容提示「来自旧模板或数据源管理」）、`TC-UI-20`（流水号规则摘要提示「请在主界面「数据源管理」中修改」） |

## T2.1-RC2 启动默认设计模式与免密切换双向追溯（2026-12-15，开发前补齐）

| 案例 | 需求 | 关联任务 / 页面 |
| --- | --- | --- |
| TC-UI-01a | REQ-AUTH-01 | T2.1-RC2 / UI-02 |
| TC-UI-02a | REQ-AUTH-01、REQ-AUTH-02 | T2.1-RC2 / UI-01、UI-02 |
| TC-UI-09a | REQ-AUTH-02、REQ-FILE-03 | T2.1-RC2 / — |

## T2.4-RC6 窗体尺寸变更画布自适应实时缩放双向追溯（2026-12-15，开发前补齐）

| 案例 | 需求 | 关联任务 / 页面 |
| --- | --- | --- |
| TC-UI-16a | REQ-DES-03 | T2.4-RC6 / UI-02 |

## T2.4-RC7 对象树选中跟随滚动双向追溯（2026-12-15，开发前补齐）

| 案例 | 需求 | 关联任务 / 页面 |
| --- | --- | --- |
| TC-UI-16b | REQ-DES-03 | T2.4-RC7 / UI-02：画布选择及多选定位 |
| TC-UI-16c | REQ-DES-03 | T2.4-RC7 / UI-02：编辑、刷新与空状态 |
| TC-UI-16d | REQ-DES-03 | T2.4-RC7 / UI-02：树内交互及属性联动回归 |

以上案例均待执行；历史证据不作为本次版本的验证结果。


## T2.8-RC1 二维条码编码默认值追溯（待验证）

| 需求 | 任务 / 页面 | 正反例及回归 | 状态 |
| --- | --- | --- | --- |
| REQ-DES-02 | T2.8-RC1 / UI-08 | TC-BC-09、TC-BC-10、TC-BC-11、TC-BC-12；回归 TC-BC-02/03/04/07/08、TC-VAL-10 | 未执行 |
| REQ-VAL-02 | T2.8-RC1 / UI-08 | TC-BC-11、TC-BC-12；回归 TC-BC-02/03/04/08 | 未执行 |

TC-BC-09～TC-BC-12 均反查 REQ-DES-02；TC-BC-11/12 同时覆盖 REQ-VAL-02。旧模板、SDK、文件与整体回归范围见任务计划；历史结果不作为本次验证证据。

## T2.4-RC8 画布对象定点放置与自定义光标双向追溯（2026-12-15，开发前补齐）

| 案例 | 需求 | 关联任务 / 页面 |
| --- | --- | --- |
| TC-UI-16e | REQ-DES-03 | T2.4-RC8 / UI-02：六类工具激活高亮、自定义光标与单击放置 |
| TC-UI-16f | REQ-DES-03 | T2.4-RC8 / UI-02：缩放/滚动、校准偏移、吸附与边缘超尺寸坐标 |
| TC-UI-16g | REQ-DES-03 | T2.4-RC8 / UI-02：取消/切换条件与图片选取流程 |
| TC-UI-16h | REQ-DES-03、REQ-AUTH-02 | T2.4-RC8 / UI-02：单步撤销重做、保存重开、已有对象命中优先及只读兼容 |

以上案例均待执行；历史证据不作为本次版本的验证结果。


## T2.9 形状图形库双向追溯（开发前，未执行）

| 需求 | 任务 / 页面 | 案例 |
| --- | --- | --- |
| REQ-DES-02 | T2.9 / UI-02、UI-08 | TC-SHP-01、TC-SHP-02、TC-SHP-04、TC-SHP-06、TC-SHP-08 |
| REQ-DES-03 | T2.9 / UI-02、UI-08 | TC-SHP-05、TC-SHP-06 |
| REQ-DES-10 | T2.9 / UI-02、UI-08 | TC-SHP-01、TC-SHP-02、TC-SHP-03、TC-SHP-04、TC-SHP-05、TC-SHP-06、TC-SHP-07、TC-SHP-08 |
| REQ-VAL-02 | T2.9 / UI-08 | TC-SHP-03、TC-SHP-04 |
| REQ-ACC-01 | T2.9 / UI-02、UI-08 | TC-SHP-01、TC-SHP-02、TC-SHP-07、TC-SHP-08 |

| 案例 | 需求 | 任务 / 页面 |
| --- | --- | --- |
| TC-SHP-01 | REQ-DES-02、REQ-DES-10、REQ-ACC-01 | T2.9 / UI-02、UI-08 |
| TC-SHP-02 | REQ-DES-02、REQ-DES-10、REQ-ACC-01 | T2.9 / UI-08 |
| TC-SHP-03 | REQ-DES-10、REQ-VAL-02 | T2.9 / UI-08 |
| TC-SHP-04 | REQ-DES-02、REQ-DES-10、REQ-VAL-02 | T2.9 / UI-08 |
| TC-SHP-05 | REQ-DES-03、REQ-DES-10 | T2.9 / UI-02 |
| TC-SHP-06 | REQ-DES-02、REQ-DES-03、REQ-DES-10 | T2.9 / UI-02、UI-08 |
| TC-SHP-07 | REQ-DES-10、REQ-ACC-01 | T2.9 / — |
| TC-SHP-08 | REQ-DES-02、REQ-DES-10、REQ-ACC-01 | T2.9 / — |

所有案例待执行；真实设备及整体测试不能由自动化渲染比较替代。
