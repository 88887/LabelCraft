# 需求—设计—任务—测试 双向追溯矩阵（RTM）

> 本表维护 [PRD](../design/prd.md) 中每条已确认需求（`REQ-*`）到研发任务（[task-plan.md](../governance/task-plan.md)）、Stitch 页面（[ui-coverage.md](../design/ui-coverage.md)）及测试案例（[test-cases.md](test-cases.md)）的映射。范围排除项以文档审查验证；短横线表示不适用，并非测试通过。需求变更时必须同步更新本表与回归范围。

> 表中状态及后续分期记录保留当时结论。当前进度见[现状快照](../governance/status-now.md)，按版本核查[执行记录](executions/)与[任务流水](../governance/task-status.md)。同一编号补充步骤后需重新验证。

| 需求编号 | 需求摘要 | 关联页面 | 关联任务 | 对应测试案例 | 建表时验证状态 |
| --- | --- | --- | --- | --- | --- |
| **REQ-SHL-01** | 当前用户文件关联 | UI-02 | T2.23 | TC-SHL-05 | 自动化通过；Win10/11 实窗与 Explorer 待验 |
| **REQ-SHL-02** | 单实例与安全打开 | UI-02 | T2.23 | TC-SHL-03、TC-SHL-04 | 自动化通过；Win10/11 实窗待验 |
| **REQ-SHL-03** | 内嵌预览 | UI-02 | T2.23 | TC-SHL-01、TC-SHL-02 | 自动化通过 |
| **REQ-SHL-04** | Shell 缩略图 | — | T2.23 | TC-SHL-05、TC-SHL-06、TC-SHL-07 | 自动化通过（MinGW x64）；Win10/11 Explorer 与 MSVC 待验 |
| **REQ-SHL-05** | 扁平品牌图标 | UI-01、UI-02 | T2.23 | TC-SHL-08 | 资源自动化通过；Win10/11 多 DPI 实窗待验 |
| **REQ-MIG-02** | 纯托管导出原生可编辑 BarTender `.btw`（T4.4-RC1） | UI-02 | T4.4-RC1 | TC-MIG-01～TC-MIG-10 | 未执行 |
| **REQ-MCP-07** | MCP 导出原生 BarTender `.btw`（T4.4-RC1） | — | T4.4-RC1 | TC-MCP-16、TC-MCP-17 | 未执行 |
| **REQ-BRAND-01** | 智能标签应用图标 | UI-01、UI-02 及共用窗口 | T2.10 | `TC-BRAND-01`、`TC-BRAND-02`、`TC-BRAND-03` | 资源通过，Win11 100% 已查，Win10 与其他缩放待验证 |
| **REQ-AI-01** | 设计模式助手三栏与日常只读 | UI-02, UI-10 | T2.12 | TC-AI-01 | 未执行 |
| **REQ-AI-02** | 候选校验、人工应用、撤销与修正 | UI-02, UI-10 | T2.12, T2.22 | TC-AI-02, TC-AI-03, `TC-TXT-08` | 未执行 |
| **REQ-AI-03** | 图片与文件输入 | UI-10 | T2.12 | TC-AI-04, TC-AI-05 | 未执行 |
| **REQ-AI-04** | BarTender 本地解析及 AI 精修 | UI-10 | T2.12 | TC-AI-06 | 未执行 |
| **REQ-AI-05** | 连接、配置、密钥与兼容 | UI-10 | T2.12 | TC-AI-07, TC-AI-08 | 未执行 |
| **REQ-SCOPE-01** | Windows 10/11 桌面与 C# SDK、分阶段替代 | 全部 | T1.1, T3.4, T4.3 | `TC-SDK-12`, `TC-HW-05`；Windows 10/11 环境回归待补 | 未执行，覆盖不完整 |
| **REQ-SCOPE-02** | 首期范围与排除项 | 全部 | T1.1, T4.3 | 文档范围审查；无对应独立功能案例 | 未执行 |
| **REQ-SCOPE-03** | DOC/PDF 自动生成不纳入首期 | — | — | 文档范围审查；无首期实现案例 | 未执行 |
| **REQ-AUTH-01** | 启动默认直接进入模板设计模式（免密直接制版与试打） | UI-02 | T2.1, T2.1-RC2, T2.1-RC3 | `TC-UI-01`（已废弃）、TC-UI-01a、TC-UI-01b | 未执行 |
| **REQ-AUTH-02** | 双模式免密一键切换、日常打印只读门禁与历史本地配置兼容 | UI-01, UI-02 | T2.1, T2.2, T2.1-RC2, T2.1-RC3 | `TC-UI-02`（已废弃）、`TC-UI-09`（已废弃）、TC-UI-02a、TC-UI-09a、TC-UI-01b | 未执行 |
| **REQ-FILE-01** | `.albl` 单文件自包含（图片/偏移/上次值/进度） | UI-01, UI-02 | T1.2, T2.18, T2.20-P2, T2.22 | `TC-FILE-01`, `TC-FILE-15`~`19`, `TC-PAGE-04`, `TC-TXT-01` | 未执行 |
| **REQ-FILE-02** | 改名/移动续号；另存为独立分叉；外部覆盖直接沿用新文件进度 | UI-02 | T1.2, T1.3 | `TC-FILE-02`, `TC-FILE-03`, `TC-FILE-09` | 未执行 |
| **REQ-FILE-03** | 保存直覆；本机记住打印机；软件内缩略图及 T2.23 Shell 扩展 | UI-01, UI-02 | T1.2, T2.1, T2.23 | `TC-FILE-06`, `TC-FILE-07`, `TC-UI-04`, `TC-SHL-05`, `TC-SHL-06`, `TC-SHL-07` | 既有案例未执行；T2.23 缩略图自动化通过（MinGW x64），Win10/11 Explorer 与 MSVC 待验 |
| **REQ-FILE-04** | 流水号原子写入、跨进程保护、损坏/高版本 fail-closed | UI-06 | T1.3, T2.22 | `TC-FILE-04`, `TC-FILE-05`, `TC-FILE-08`, `TC-TXT-01` | 未执行 |
| **REQ-DES-01** | 单张宽高、多列、列间距与整体偏移（不改元素坐标） | UI-03 | T1.5, T2.5 | `TC-VAL-11`, `TC-UI-08` | 未执行 |
| **REQ-DES-02** | 文字（含字体增强/垂直对齐/AutoFit/1bpp边框/反白）/条码/图片/线框样式与四向旋转、条码 BT 尺寸(X)与 12 码制特殊选项、按类型唯一命名 | UI-02, UI-08 | T1.5, T1.6, T2.4, T2.7-RC1, T2.8, T2.8-RC1, T2.22 | `TC-VAL-09`~`12`、TC-UI-17b、`TC-BC-01`~`05`、`TC-BC-07`、`TC-BC-08`、`TC-BC-09`、`TC-BC-10`、`TC-BC-11`、`TC-BC-12`、`TC-TXT-01`~`10` | 未执行 |
| **REQ-DES-03** | 拖拽/mm输入/网格吸附不打印/对齐分布/撤销重做、画布对象定点放置与自定义光标、画布视图自适应缩放跟随、条码尺寸(X)画布联动、对象改名、编辑入口与面板调高 | UI-02, UI-08 | T2.4, T2.4-RC1, T2.4-RC2, T2.4-RC3, T2.4-RC6, T2.4-RC7, T2.4-RC8, T2.7-RC1, T2.7-RC4, T2.8, T2.21, T2.22 | `TC-UI-07`, `TC-UI-10`, `TC-UI-11`, `TC-UI-12`, `TC-UI-16`、TC-UI-16a、TC-UI-16b、TC-UI-16c、TC-UI-16d、TC-UI-16e、TC-UI-16f、TC-UI-16g、TC-UI-16h、TC-UI-17a、TC-UI-17b、TC-UI-19a、`TC-BC-07`、`TC-UI-54`~`56`、`TC-TXT-07`、`TC-TXT-09` | 未执行 |
| **REQ-DES-04** | 字段规则与多段数据组合、统一日期时间入口、名称与默认输入值、条码可读性页配置 | UI-02, UI-04, UI-08 | T1.4, T1.6, T2.6, T2.7-RC1, T2.7-RC4, T2.8 | `TC-VAL-04`, `TC-VAL-05`, `TC-VAL-13`、TC-UI-19a、TC-UI-19b、TC-DS-08a、TC-UI-20a、`TC-BC-06`、`TC-BC-07` | 未执行 |
| **REQ-DES-05** | 流水号前后缀/位数上限及改前后缀/增位/缩位/初始号规则 | UI-04 | T1.3, T1.4, T2.6 | `TC-BATCH-01`, `02`, `04`, `05`, `06` | 未执行 |
| **REQ-DES-06** | 数据源子字符串树：新建/删除/复制粘贴/排序、类型切换、自动建字段（2026-12-12 新增）、名称共享与类型分离、控制符及实时预览 | UI-08 | T2.7, T2.7-RC1 | `TC-DS-01`, `TC-DS-07`、TC-DS-07a、TC-DS-07b、TC-UI-19b、TC-UI-20a 、TC-DS-09、TC-DS-12、TC-DS-16 | 未执行 |
| **REQ-DES-07** | 对象值引用及无效/循环引用拦截（2026-12-12 新增） | UI-08, UI-06 | T2.7 | `TC-DS-02`, `TC-DS-03` | 未执行 |
| **REQ-DES-08** | 子字符串转换（默认值/查找替换/大小写/截断/前后缀）（2026-12-12 新增） | UI-08 | T2.7, T2.7-RC3, T2.7-RC4 | `TC-DS-04`, `TC-DS-06`, `TC-DS-08` 、TC-DS-09、TC-DS-11、TC-DS-12、TC-DS-13、TC-DS-14、TC-DS-15 | 未执行 |
| **REQ-DES-09** | 子字符串数据类型（字符过滤/数值格式）及不符拦截（2026-12-12 新增） | UI-08, UI-06 | T2.7 | `TC-DS-05`, `TC-DS-06` 、TC-DS-09、TC-DS-10、TC-DS-11 | 未执行 |
| **REQ-DES-10** | 形状分类预设、几何参数、1bpp 样式与属性交互 | UI-02, UI-08 | T2.9 | TC-SHP-01, TC-SHP-02, TC-SHP-03, TC-SHP-04, TC-SHP-05, TC-SHP-06, TC-SHP-07, TC-SHP-08 | 未执行 |
| **REQ-DES-11** | 全局数据源独立管理、跨标签共享、导入导出与缺失恢复 | UI-02, UI-04, UI-08 | T2.13 | `TC-GDS-01`~`08`, `TC-GDS-10` | 未执行 |
| **REQ-VER-01** | 4 码版本号与 `.albl` Schema 版本联动、底栏右下角版本入口及关于弹窗 | UI-01, UI-02, UI-11 | T2.13, T2.16, T2.19, T2.20-P2, T2.22 | `TC-GDS-09`、`TC-DRAW-04`、`TC-DRAW-05`、`TC-UI-39`、`TC-UI-40`、`TC-PAGE-04`、`TC-TXT-01` | 待验证 |
| **REQ-PRT-01** | 带出上次值、扫码枪回车跳转、直接打印免预览 | UI-01 | T2.2 | `TC-UI-03` | 未执行 |
| **REQ-PRT-02** | 固定/流水号打印、手改起始号覆盖、队列失败不回退 | UI-01 | T1.4, T1.8, T2.2 | `TC-BATCH-03`, `08`, `TC-UI-06` | 未执行 |
| **REQ-PRT-03** | 单张单次系统时钟快照（跨午夜日期时间一致） | UI-01, UI-05 | T1.4 | `TC-BATCH-07` | 未执行 |
| **REQ-PRT-04** | 多列排布（同号连续、末排留空、新排起打） | UI-01, UI-05 | T1.4, T1.8 | `TC-BATCH-09`~`11` | 未执行 |
| **REQ-PRT-05** | 独立逐号预览（不推进流水号进度） | UI-05 | T2.3 | `TC-UI-05` | 未执行 |
| **REQ-VAL-01** | 缺失字体、无效打印机、驱动纸张核对与错误码脱敏 | UI-03, UI-06 | T1.5, T1.7, T1.8, T2.3 | `TC-VAL-01`~`03`, `TC-VAL-15` | 未执行 |
| **REQ-VAL-02** | 必填/定长/数量/位数上限/文本属性与条码码制及特殊选项合法性拦截 | UI-06 | T1.6, T1.7, T2.3, T2.8, T2.8-RC1, T2.22 | `TC-VAL-04`, `05`, `TC-BATCH-02`, `08`, `TC-BC-02`~`05`, `TC-BC-08`, `TC-BC-11`, `TC-BC-12`, `TC-TXT-02`, `TC-TXT-08` | 未执行 |
| **REQ-VAL-03** | 文字换行与 AutoFit 下限/边框内容区溢出及目标 DPI 条码尺寸(X)清晰度拦截 | UI-06 | T1.5, T1.6, T1.7, T2.3, T2.8, T2.22 | `TC-VAL-06`~`08`, `TC-BC-01`, `TC-TXT-02`, `TC-TXT-05`, `TC-TXT-08` | 未执行 |
| **REQ-SDK-01** | `net472`(x86/x64) & `net10.0` 无 UI 进程内调用 | — | T3.1, T3.4, T2.8, T2.22 | `TC-SDK-01`, `TC-SDK-12`, `TC-BC-08`, `TC-TXT-08` | 未执行 |
| **REQ-SDK-02** | 独立字段查询（含同名多字段逐个返回） | — | T3.1 | `TC-SDK-02` | 未执行 |
| **REQ-SDK-03** | 大小写/查重/未知字段/同名校验/不写回/流水号不递增 | — | T3.2 | `TC-SDK-03`~`09` | 未执行 |
| **REQ-SDK-04** | 同模板并发排队（前错不阻后）与 10 万张分批回调 | — | T3.3 | `TC-SDK-10`, `TC-SDK-11` | 未执行 |
| **REQ-SDK-05** | SDK 单张预览、缩略图、严格校验与只读并发 | — | T3.5, T2.22 | `TC-SDK-13`~`16`, `TC-TXT-08` | 部分通过（Win11 `net10`/`net472` x86/x64 自动化与二次独立复核通过；T2.22 v10 文本特性、Win10/跨会话/整体待验） |
| **REQ-MCP-01** | stdio MCP 协议与七工具 | — | T3.6, T2.22 | `TC-MCP-01`, `TC-MCP-02`, `TC-TXT-08` | 部分通过（Win11 `net10` 自动化与 R1 整改复验通过，见 `exec-2026-12-15-t3-6.md`；T2.22 Schema 同步、R2 独立复核/Win10/整体待验） |
| **REQ-MCP-02** | 模板检查、创建、调整及 PNG 预览 | — | T3.6, T2.22 | `TC-MCP-02`, `TC-MCP-03`, `TC-MCP-04`, `TC-MCP-08`, `TC-TXT-08` | 部分通过（Win11 `net10` 自动化与 R1 整改复验通过，见 `exec-2026-12-15-t3-6.md`；T2.22 Patch 同步、R2 独立复核/Win10/跨会话/整体待验） |
| **REQ-MCP-03** | 打印机枚举及打印流水线 | — | T3.6 | `TC-MCP-05`, `TC-MCP-06` | 部分通过（Win11 `net10` Mock 打印自动化与 R1 整改复验通过，见 `exec-2026-12-15-t3-6.md`；物理打印机实打/R2 独立复核/Win10/整体待验） |
| **REQ-MCP-04** | 白名单、并发安全及脱敏 | — | T3.6 | `TC-MCP-03`, `TC-MCP-07`, `TC-MCP-08` | 部分通过（Win11 `net10` 自动化含受控并发与 TOCTOU 测试通过，见 `exec-2026-12-15-t3-6.md`；跨会话/两机/R2 独立复核/Win10/整体待验） |
| **REQ-MCP-05** | 桌面端双模式 MCP 状态徽章、`UI-09` 开关设置、内嵌 `127.0.0.1` HTTP 承载与默认关闭持久化兼容 | UI-01, UI-02, UI-09 | T3.7 | `TC-MCP-09`~`12` | 部分通过（Win11 `net10`/`net472` x64&x86 自动化通过，见 `exec-2026-12-15-t3-7.md`；独立复核/Win10&11交互实窗/物理实打/跨会话/整体待验） |
| **REQ-MCP-06** | BarTender 只读分析、直接转换草稿、PNG、风险与安全保护 | UI-07 回归 | T3.8 | `TC-MCP-13`, `TC-MCP-14`, `TC-MCP-15` | 部分通过（Win11 `net10`/`net472` x64&x86 自动化通过，见 `exec-2026-12-15-t3-8.md`；独立复核/Win10/无 BarTender 实机/跨会话/整体待验） |
| **REQ-MIG-01** | BarTender 2016 只读解析辅助迁移与旧进度人工核实 | UI-07 | T4.3 | `TC-HW-05` | 未执行 |
| **REQ-ACC-01** | ±1 mm 实机打印保真（1bpp 1:1 DPI）与 12 码制扫码 | — | T1.5, T1.6, T1.8, T2.8, T2.22, T4.1, T4.2 | `TC-VAL-09`, `10`, `14`, `TC-BC-01`~`06`, `TC-BC-08`, `TC-TXT-03`, `TC-TXT-04`, `TC-TXT-06`, `TC-TXT-10`, `TC-HW-01`~`04`, `TC-HW-04a`~`04h` | 部分通过（自动化通过，实机待验） |
| **REQ-UPD-01** | 四态更新源（GitHub / 内网 HTTP / 局域网共享目录 / 关闭）与本地配置兼容 | UI-13 | T4.5 | `TC-UPD-01`~`03`, `TC-UPD-05`, `TC-UPD-08` | 部分通过（自动化与离线打包通过，实机与 Actions 待验） |
| **REQ-UPD-02** | 默认启动后台静默检查与底栏温和提示（绝不强制重启） | UI-02, UI-11, UI-13 | T4.5 | `TC-UPD-02`, `TC-UPD-04`, `TC-UPD-05`, `TC-UPD-08` | 部分通过（自动化通过，Win10/11 实窗待验） |
| **REQ-UPD-03** | Velopack 生命周期 `ShellExt` 重注册与未保存/打印中重启保护 | UI-13 | T4.5 | `TC-UPD-04`, `TC-UPD-06`, `TC-UPD-08` | 部分通过（自动化与打包入口校验通过，实机安装升级待验） |
| **REQ-UPD-04** | 单一版本源、GitHub Actions 自动发布与本地离线打包（SDK 零更新依赖） | — | T4.5 | `TC-UPD-06`~`08` | 部分通过（本地离线全量+增量打包与 SDK 双位数回归通过，云端 Actions 待验） |
| **REQ-BRD-01** | LabelCraft 全量品牌、项目、命名空间、SDK、更新源与安装包重命名 | UI-01, UI-02, UI-11, UI-13 | T4.6 | `TC-BRD-01`, `TC-BRD-05`, `TC-BRD-06` | 实施中 |
| **REQ-BRD-02** | `.lcf` 主后缀、`.albl` 向下兼容、双后缀 Shell 关联与旧配置无损迁移 | UI-02 | T4.6 | `TC-BRD-02`, `TC-BRD-03`, `TC-BRD-04`, `TC-BRD-06` | 实施中 |
| **REQ-BRD-03** | Stitch 驱动 LabelCraft 主图标与 `.lcf` 文档图标多尺寸交付 | UI-02, UI-11 | T4.6 | `TC-BRD-04`, `TC-BRD-06` | 实施中 |
| **REQ-LOC-01** | 简体中文 / 英文 / 越南语内置离线三语资源、本机配置持久化与字体回退 | UI-14, UI-01~UI-13 | T2.33 | `TC-I18N-01`, `TC-I18N-05`, `TC-I18N-07`, `TC-I18N-08` | 部分通过（自动化与 Carbon R4 降级通过；待实机与 Terra 抽查） |
| **REQ-LOC-02** | Velopack 安装首次运行选语言、`UI-14` 语言弹窗与 `--lang` 静默预置 | UI-14 | T2.33 | `TC-I18N-02`, `TC-I18N-03`, `TC-I18N-08` | 部分通过（自动化与 Carbon R4 降级通过；待实机安装补验） |
| **REQ-LOC-03** | 帮助菜单语言切换入口与 WPF 动态资源零重启即时切换 | UI-01, UI-02, UI-14 | T2.33 | `TC-I18N-04`, `TC-I18N-05`, `TC-I18N-08` | 部分通过（自动化与 Carbon R4 降级通过；待实窗补验） |
| **REQ-LOC-04** | Core 校验与错误消息三语脱敏本地化（保持 `AutoLabelErrorCode` 与 SDK 契约不变） | UI-06 | T2.33 | `TC-I18N-06`, `TC-I18N-08` | 部分通过（自动化与 net472 x64/x86 全过；待实机补验） |


## 反向索引与未闭环项

以下为案例归属，组合案例可对应多条需求；具体任务以任务计划中的案例列为准。范围排除项通过评审而非虚构功能测试验证。

| 案例 | 需求 |
| --- | --- |
| TC-FILE-01~09 | REQ-FILE-01~04；TC-FILE-08 同时验证工程格式与锁；TC-FILE-09 验证外部覆盖直接沿用 |
| TC-BATCH-01~11 | REQ-DES-05、REQ-PRT-02~04、REQ-VAL-02 |
| TC-VAL-01~15 | REQ-DES-01、REQ-DES-02、REQ-DES-04、REQ-VAL-01~03、REQ-ACC-01；TC-VAL-15 同时验证工程错误码与脱敏 |
| TC-SDK-01~12 | REQ-SDK-01~04、REQ-SCOPE-01 |
| TC-SDK-13~16 | REQ-SDK-05、REQ-SDK-01、REQ-SDK-03；T3.5 |
| TC-MCP-01 | REQ-MCP-01；T3.6 |
| TC-MCP-02 | REQ-MCP-01、REQ-MCP-02；T3.6 |
| TC-MCP-03 | REQ-MCP-02、REQ-MCP-04；T3.6 |
| TC-MCP-04 | REQ-MCP-02；T3.6 |
| TC-MCP-05 | REQ-MCP-03；T3.6 |
| TC-MCP-06 | REQ-MCP-03；T3.6 |
| TC-MCP-07 | REQ-MCP-04；T3.6 |
| TC-MCP-08 | REQ-MCP-02、REQ-MCP-04；T3.6 |
| TC-MCP-09 | REQ-MCP-05、REQ-MCP-01~04；T3.7 |
| TC-MCP-10 | REQ-MCP-05、REQ-AUTH-02、REQ-FILE-03；T3.7 |
| TC-MCP-11 | REQ-MCP-05、REQ-AUTH-01、REQ-AUTH-02；T3.7 / UI-01、UI-02、UI-09 |
| TC-MCP-12 | REQ-MCP-05、REQ-MCP-01~04；T3.7 |
| TC-MCP-13 | REQ-MCP-06；T3.8 |
| TC-MCP-14 | REQ-MCP-06；T3.8 |
| TC-MCP-15 | REQ-MCP-06；T3.8；UI-07 回归 |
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
| REQ-DES-03、REQ-DES-04 | T2.7-RC4 / UI-02（关联 UI-04） | `TC-UI-19a`（历史主工具栏「数据源管理」文案、悬停提示「管理共享数据源、日期/时间与流水号规则」、设计模式可见性与打开 `UI-04` 行为；注：顶栏重复按钮已由 `T2.25-RC1` 移除，现以左侧「数据源」面板「管理...」与双击入口为准） |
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

## T3.6 MCP 标签服务执行状态追溯（2026-12-15 R2 独立复核通过，待实机与跨会话验证）

证据见 [exec-2026-12-15-t3-6.md](executions/exec-2026-12-15-t3-6.md)（Win11 `net10.0-windows` x64，11/11 自动化通过，含 `net472` x64/x86 与 Core/Rendering 回归；R2 独立复核 0 阻断通过）。

| 案例 | 需求 | 自动化执行状态与未执行边界 |
| --- | --- | --- |
| `TC-MCP-01` | `REQ-MCP-01` | 自动化通过 + R2 复核通过（真实子进程 stdio、版本协商、7 工具 schema 与 JSON-RPC 错误）；Win10/整体待验 |
| `TC-MCP-02` | `REQ-MCP-01`、`REQ-MCP-02` | 自动化通过 + R2 复核通过（schema 文档、创建与真 PNG 解码、非法结构 fail-closed）；Win10/整体待验 |
| `TC-MCP-03` | `REQ-MCP-02`、`REQ-MCP-04` | 自动化通过 + R2 复核通过（增量修改、必填设计态指纹冲突检测、受控并发打印+更新保留流水号进度）；跨会话/Win10/整体待验 |
| `TC-MCP-04` | `REQ-MCP-02` | 自动化通过 + R2 复核通过（只读预览、缩略图/1bpp 与硬错误不出图）；Win10/整体待验 |
| `TC-MCP-05` | `REQ-MCP-03` | 自动化部分通过 + R2 复核通过（Mock 打印管道、1:1 DPI、先落盘后提交、严格 schema 拒绝未知参数）；**物理热敏打印机实打**/Win10/整体待验 |
| `TC-MCP-06` | `REQ-MCP-03` | 自动化通过 + R2 复核通过（Mock 队列拒绝不回退、250 份无上限无 `confirm`）；**物理热敏打印机实打**/Win10/整体待验 |
| `TC-MCP-07` | `REQ-MCP-04` | 自动化通过 + R2 复核通过（白名单绕过、TOCTOU 硬链接与目录联接锁等待竞态、脱敏与环境变量）；Win10/整体待验 |
| `TC-MCP-08` | `REQ-MCP-02`、`REQ-MCP-04` | 自动化通过 + R2 复核通过（锁超时、双子进程并发串行与指纹冲突、损坏与高版本 fail-closed）；**跨 Windows 会话/两机共享断网**/Win10/整体待验 |

## T3.7 桌面端 MCP 状态与开关双向追溯（2026-12-15，Win11 自动化通过，待独立复核与实窗/实机验证）

证据见 [exec-2026-12-15-t3-7.md](executions/exec-2026-12-15-t3-7.md)（Win11 `net10.0-windows` x64，全仓 Release 编译 0 警告 0 错误，`Mcp.Tests` 13/13、`Core.Tests` 75/75、`Rendering.Tests` 47/47、`Desktop.Tests` 166/166、`Sdk.Net472Tests` x64 & x86 均 19/19 通过）。

| 需求 | 关联任务 / 页面 | 对应案例 | 状态 |
| --- | --- | --- | --- |
| `REQ-MCP-05` | `T3.7`（`T3.7-a`~`T3.7-d`） / `UI-01`、`UI-02`、`UI-09` | `TC-MCP-09`、`TC-MCP-10`、`TC-MCP-11`、`TC-MCP-12` | 部分通过（自动化通过，待独立复核/实窗/实机/整体） |
| `REQ-MCP-01`~`04` | `T3.7-b`、`T3.7-d` / — | `TC-MCP-09`、`TC-MCP-12`；回归 `TC-MCP-01`~`08` | 部分通过（自动化通过，待独立复核/实机/跨会话/整体） |
| `REQ-AUTH-01`、`REQ-AUTH-02`、`REQ-FILE-03` | `T3.7-a`、`T3.7-c` / `UI-01`、`UI-02`、`UI-09` | `TC-MCP-10`、`TC-MCP-11`；回归 `TC-UI-01a`、`TC-UI-02a`、`TC-UI-09a`、`TC-FILE-07` | 部分通过（自动化通过，待独立复核/实窗/整体） |

| 案例 | 需求 | 关联任务 / 页面与自动化执行状态 |
| --- | --- | --- |
| `TC-MCP-09` | `REQ-MCP-05`、`REQ-MCP-01`~`04` | `T3.7-b` / —：自动化通过（本机回环 `127.0.0.1` Streamable HTTP 握手、7 工具/PNG/Mock 打印与 HTTP 安全防护）；物理实打/独立复核/Win10/整体待验 |
| `TC-MCP-10` | `REQ-MCP-05`、`REQ-AUTH-02`、`REQ-FILE-03` | `T3.7-a` / —：自动化通过（`LocalAppConfig.Mcp` 默认关闭、原子持久化、旧版 `config.json` 向下兼容与端口/损坏拦截）；独立复核/Win10/整体待验 |
| `TC-MCP-11` | `REQ-MCP-05`、`REQ-AUTH-01`、`REQ-AUTH-02` | `T3.7-c` / `UI-01`、`UI-02`、`UI-09`：自动化通过（双模式顶部状态徽章、`UI-09` 启停与热重启、日常只读守卫、退出释放及冲突异常状态）；Win10&11 交互实窗与高 DPI/独立复核/整体待验 |
| `TC-MCP-12` | `REQ-MCP-05`、`REQ-MCP-01`~`04` | `T3.7-b`、`T3.7-d` / —：自动化通过（`AutoLabel.Mcp.exe` stdio 零回归与 HTTP+stdio 双入口跨进程并发锁安全）；跨会话/两机/独立复核/Win10/整体待验 |

以上 `TC-MCP-09`~`12` 已完成 Win11 自动化测试，尚未完成独立复核；Windows 10/11 交互实窗、物理打印机实打、跨会话/两机与独立整体 `TC-E2E-01/02` 按实际环境分别验证记录。

## T3.8 MCP BarTender 转换功能执行状态追溯（2026-12-15，Win11 自动化通过，待独立复核与跨环境验证）

证据见 [exec-2026-12-15-t3-8.md](executions/exec-2026-12-15-t3-8.md)（Win11 `net10.0-windows` x64，全仓 Release 编译 0 警告 0 错误，`Mcp.Tests` 17/17、`Core.Tests` 79/79、`Rendering.Tests` 47/47、`Desktop.Tests` 166/166、`Sdk.Net472Tests` x64 & x86 均 19/19 通过）。

| 案例 | 需求 | 关联任务与自动化执行状态 |
| --- | --- | --- |
| `TC-MCP-13` | `REQ-MCP-06` | `T3.8-a/b`：自动化通过（BTXML `.xml` 只读分析、本机 BarTender 2016 SDK 临时副本只读探针 `Y00486_61.btw` 副本、无 SDK 诚实降级 `fallback_unparsed`、源 SHA-256 零变化与工作区零写盘）；无 BarTender 独立实体机/独立复核/Win10/整体待验 |
| `TC-MCP-14` | `REQ-MCP-06` | `T3.8-b`：自动化通过（无需 `confirmRisksAndSerial` 直接转换生成可重开 `.albl` 草稿、全量可选参数与 `initialSerialStart`、真实渲染 `image/png` 解码、完整 `risks`/`sourceSha256`/`designFingerprint`、禁止覆盖源文件与 `overwrite=false` 保护）；独立复核/Win10/实机对照/整体待验 |
| `TC-MCP-15` | `REQ-MCP-06` | `T3.8-a/b/c`：自动化通过（stdio 与 `127.0.0.1` HTTP 双通道 9 工具发现与一致行为、`get_label_schema` 同步、严格 `additionalProperties: false`、白名单越界/硬链接/获锁后 TOCTOU 复验与脱敏、`UI-07` 零回归）；跨会话/两机/独立复核/Win10/整体待验 |

以上 `TC-MCP-13`~`15` 已完成 Win11 自动化测试，尚未完成独立复核与跨环境/实机/整体 `TC-E2E-01/02` 验证。

## T2.1-RC3 桌面端版本显示移除双向追溯（2026-12-15，开发前补齐）

| 案例 | 需求 | 关联任务 / 页面 | 状态 |
| --- | --- | --- | --- |
| TC-UI-01b | REQ-AUTH-01、REQ-AUTH-02 | T2.1-RC3 / UI-01、UI-02 | 部分通过（标题格式、无旧版本入口、静态品牌图标与无关于弹窗类型已通过自动化断言；相邻状态栏/MCP 入口交互与视觉排版待 Win10/11 实窗及独立整体测试） |

## T2.7-P2 双向追溯与反向索引（开发前，未执行）

| 需求 | 任务 / 页面 | 案例（同时为反向映射） |
| --- | --- | --- |
| REQ-DES-06、REQ-DES-09、REQ-VAL-02 | T2.7-P2-a / UI-08 | TC-DS-17、TC-DS-19 |
| REQ-DES-08、REQ-VAL-02 | T2.7-P2-a / UI-08 | TC-DS-18、TC-DS-19、TC-DS-20、TC-DS-21 |
| REQ-DES-05、REQ-DES-06、REQ-DES-08、REQ-VAL-02 | T2.7-P2-b / UI-08 | TC-DS-22、TC-DS-23 |
| REQ-DES-05、REQ-FILE-04、REQ-PRT-02、REQ-PRT-04、REQ-PRT-05、REQ-SDK-03 | T2.7-P2-b / UI-01、UI-05 | TC-DS-24 |
| REQ-FILE-01、REQ-FILE-04、REQ-DES-05 | T2.7-P2-c / — | TC-DS-25 |
| REQ-SDK-01、REQ-SDK-03、REQ-DES-08、REQ-VAL-02 | T2.7-P2-c / — | TC-DS-26 |

每个案例反查上表所在行全部需求；回归范围见 [任务计划](../governance/task-plan.md#t2-7-p2)。历史结果不代表新案例已通过。

| 案例 | 需求 |
| --- | --- |
| TC-DS-17 | REQ-DES-06、REQ-DES-09、REQ-VAL-02 |
| TC-DS-18 | REQ-DES-08、REQ-VAL-02 |
| TC-DS-19 | REQ-DES-08、REQ-DES-09、REQ-VAL-02 |
| TC-DS-20 | REQ-DES-08、REQ-VAL-02 |
| TC-DS-21 | REQ-DES-08、REQ-VAL-02 |
| TC-DS-22 | REQ-DES-05、REQ-DES-06、REQ-DES-08、REQ-VAL-02 |
| TC-DS-23 | REQ-DES-05、REQ-DES-06、REQ-DES-08、REQ-VAL-02 |
| TC-DS-24 | REQ-DES-05、REQ-FILE-04、REQ-PRT-02、REQ-PRT-04、REQ-PRT-05、REQ-SDK-03 |
| TC-DS-25 | REQ-FILE-01、REQ-FILE-04、REQ-DES-05 |
| TC-DS-26 | REQ-SDK-01、REQ-SDK-03、REQ-DES-08、REQ-VAL-02 |

## T2.8-P2 双向追溯（开发前，未执行）

| 案例 | 需求 | 任务 / 页面 |
| --- | --- | --- |
| TC-BC-13 | REQ-DES-04 | T2.8-P2-a/c / UI-08 |
| TC-BC-14 | REQ-DES-04、REQ-VAL-02 | T2.8-P2-a/c / UI-08 |
| TC-BC-15 | REQ-DES-02、REQ-ACC-01 | T2.8-P2-a/c / UI-08 |
| TC-BC-16 | REQ-DES-02、REQ-VAL-02、REQ-VAL-03 | T2.8-P2-a/c / UI-08 |
| TC-BC-17 | REQ-DES-02、REQ-VAL-02、REQ-VAL-03 | T2.8-P2-a/c / UI-08 |
| TC-BC-18 | REQ-DES-02、REQ-DES-04、REQ-ACC-01 | T2.8-P2-b/c / UI-08 |
| TC-BC-19 | REQ-DES-02、REQ-DES-04、REQ-VAL-02 | T2.8-P2-a/c / UI-08 |
| TC-BC-20 | REQ-DES-02、REQ-DES-04、REQ-ACC-01、REQ-SDK-01 | T2.8-P2-b/c / UI-08 |

上表每个需求可正向追至对应案例，案例可反查同一行所有需求；执行与回归范围见 [任务计划](../governance/task-plan.md#t2-8-p2)。

## T2.11 双向追溯（开发前，未执行）

| 需求 | 任务 / 页面 | 案例 |
| --- | --- | --- |
| REQ-AUTH-01、REQ-AUTH-02 | T2.11-b/c/d / UI-01、UI-02 | TC-UI-23、TC-UI-24、TC-UI-25、TC-UI-26、TC-UI-27、TC-UI-28 |
| REQ-FILE-03 | T2.11-c/d / UI-01、UI-02 | TC-UI-24、TC-UI-25 |
| REQ-DES-01 | T2.11-c/d / UI-01、UI-02 | TC-UI-25 |
| REQ-DES-03、REQ-DES-04 | T2.11-c/d / UI-02 | TC-UI-23、TC-UI-25、TC-UI-26 |
| REQ-MCP-05 | T2.11-b/c/d / UI-01、UI-02 | TC-UI-23、TC-UI-26、TC-UI-28 |

每个案例反查其所在行的全部需求；任务、验证和回归见 [计划](../governance/task-plan.md#t2-11)。历史标题格式在 TC-UI-01b 中已注明由 TC-UI-23 替代，其余断言保留。
## T2.12 AI 助手案例反向追溯（待执行）

| 案例 | 需求 | 任务 / 页面 | 状态 |
| --- | --- | --- | --- |
| TC-AI-01 | REQ-AI-01 | T2.12-c / UI-01、UI-02、UI-10 | 未执行 |
| TC-AI-02 | REQ-AI-02 | T2.12-c / UI-02、UI-10 | 未执行 |
| TC-AI-03 | REQ-AI-02 | T2.12-c / UI-10 | 未执行 |
| TC-AI-04 | REQ-AI-03 | T2.12-d / UI-10 | 未执行 |
| TC-AI-05 | REQ-AI-03 | T2.12-d / UI-10 | 未执行 |
| TC-AI-06 | REQ-AI-04 | T2.12-e / UI-10 | 未执行 |
| TC-AI-07 | REQ-AI-05 | T2.12-b / UI-10 | 未执行 |
| TC-AI-08 | REQ-AI-05 | T2.12-a、T2.12-e / — | 未执行 |

## T4.2 驱动对齐、提速与 Zebra ZPL RAW 直发通道双向追溯（2026-12-16）

| 案例 | 需求 | 任务 / 页面 | 状态 |
| --- | --- | --- | --- |
| TC-HW-04a | REQ-ACC-01 | T4.2-b / — | 自动化通过 |
| TC-HW-04b | REQ-PRT-04、REQ-ACC-01 | T4.2-a、T4.2-b / — | 自动化通过 |
| TC-HW-04c | REQ-PRT-02、REQ-VAL-01、REQ-ACC-01 | T4.2-b / — | 自动化通过 |
| TC-HW-04d | REQ-VAL-01、REQ-ACC-01、REQ-SDK-01 | T4.2-a、T4.2-c / — | 自动化通过 |
| TC-HW-04e | REQ-ACC-01 | T4.2-c / — | 待实机复验 |
| TC-HW-04f | REQ-ACC-01、REQ-PRT-04 | T4.2-d / — | 自动化通过 |
| TC-HW-04g | REQ-ACC-01、REQ-VAL-01 | T4.2-d / — | 自动化通过 |
| TC-HW-04h | REQ-PRT-02、REQ-VAL-01、REQ-ACC-01、REQ-SDK-01 | T4.2-d / — | 自动化通过（TSC 实机待验） |

## T2.13 全局数据源管理、导入导出与 4 码版本联动双向追溯（2026-12-17）

| 案例 | 需求 | 任务 / 页面 | 状态 |
| --- | --- | --- | --- |
| TC-GDS-01 | REQ-DES-11 | T2.13-a / — | 未执行 |
| TC-GDS-02 | REQ-DES-11、REQ-VAL-02 | T2.13-a / — | 未执行 |
| TC-GDS-03 | REQ-DES-11、REQ-VAL-02 | T2.13-a、T2.13-c / UI-04 | 未执行 |
| TC-GDS-04 | REQ-DES-11 | T2.13-a / UI-04 | 未执行 |
| TC-GDS-05 | REQ-DES-11、REQ-PRT-02 | T2.13-b / — | 未执行 |
| TC-GDS-06 | REQ-DES-11、REQ-FILE-04 | T2.13-a / — | 未执行 |
| TC-GDS-07 | REQ-DES-11、REQ-SDK-02、REQ-SDK-03 | T2.13-b / — | 未执行 |
| TC-GDS-08 | REQ-DES-11 | T2.13-c / UI-02、UI-04、UI-08 | 未执行 |
| TC-GDS-09 | REQ-VER-01、REQ-AUTH-01 | T2.13-a、T2.13-c、T2.19 / UI-01、UI-02 | 自动化已通过（Core 113/113 + Desktop 218/218）；Win10/11 实窗待补验 |
| TC-GDS-10 | REQ-DES-11、REQ-VAL-02 | T2.13-b、T2.13-c / UI-02、UI-04、UI-06 | 未执行 |

### T2.14 双向追溯（未执行）

REQ-DES-03 → UI-02（UI-01 模式边界）→ [T2.14](../governance/task-plan.md#t2-14) → TC-UI-29、TC-UI-30、TC-UI-31、TC-UI-32、TC-UI-33、TC-UI-34。反向：TC-UI-29～34 均对应 REQ-DES-03 / T2.14；分别覆盖缩放、刻度性能、外框边距、墨迹边距、手动测距、会话及输出隔离。回归与环境见任务计划。

| 案例 | 需求 | 任务与页面 |
| --- | --- | --- |
| TC-UI-29 | REQ-DES-03 | T2.14 / UI-02 |
| TC-UI-30 | REQ-DES-03 | T2.14 / UI-02 |
| TC-UI-31 | REQ-DES-03 | T2.14 / UI-02 |
| TC-UI-32 | REQ-DES-03 | T2.14 / UI-02 |
| TC-UI-33 | REQ-DES-03 | T2.14 / UI-02 |
| TC-UI-34 | REQ-DES-03 | T2.14 / UI-02 |

### T2.15 双向追溯（未执行）

REQ-AUTH-01、REQ-AUTH-02 → UI-02 / UI-01 → [T2.15](../governance/task-plan.md#t2-15) → TC-UI-35、TC-UI-36；REQ-FILE-03 → UI-02 / UI-01 → T2.15 → TC-UI-35。反向：TC-UI-35 对应 REQ-AUTH-01/02、REQ-FILE-03，覆盖入口、菜单及只读；TC-UI-36 对应 REQ-AUTH-01/02，覆盖最小宽与高 DPI 布局。TC-UI-23 左栏顺序随本任务同步更新，其余断言保留。

| 需求 | 任务 / 页面 | 测试案例 |
| --- | --- | --- |
| REQ-AUTH-01、REQ-AUTH-02、REQ-FILE-03 | T2.15 / UI-01、UI-02 | TC-UI-35 |
| REQ-AUTH-01、REQ-AUTH-02 | T2.15 / UI-01、UI-02 | TC-UI-36 |


### T2.16 双向追溯（自动化已通过；实窗、物理机、旧版拒绝及整体待补验）

| 需求 | 任务 / 页面 | 案例（反向对应本行需求） | 当前状态 |
| --- | --- | --- | --- |
| REQ-DES-03 | [T2.16-d](../governance/task-plan.md#t2-16) / UI-02 | TC-DRAW-01、TC-DRAW-02、TC-DRAW-03 | 自动化已通过；Win10/11 高 DPI 实窗待补验 |
| REQ-DES-02 | T2.16-b/d / UI-02 | TC-DRAW-03 | 自动化已通过；Win10/11 高 DPI 实窗待补验 |
| REQ-DES-10 | T2.16-c/d / UI-02 | TC-DRAW-02、TC-DRAW-06 | 自动化已通过；实窗与物理机待补验 |
| REQ-FILE-01、REQ-VER-01 | T2.16-b | TC-DRAW-04 | 自动化已通过；旧版软件实机拒绝 v7 待补验 |
| REQ-VER-01 | T2.16-b | TC-DRAW-05 | 自动化已通过 |
| REQ-ACC-01 | T2.16-c | TC-DRAW-06 | 自动化 1bpp/TSPL/ZPL 已通过；物理机尺测待补验 |
| REQ-SDK-01、REQ-SDK-05 | T2.16-c | TC-DRAW-07 | `net10` 与 `net472` x64/x86 自动化已通过；Win10 独立回归待补验 |
| REQ-MCP-01、REQ-MCP-02、REQ-MCP-04 | T2.16-e | TC-DRAW-08 | 自动化已通过 |

REQ-FILE-04、REQ-PRT-02/03、REQ-MCP-03 为既有安全与打印回归，见 [T2.16 执行记录](executions/exec-2026-12-17-t2-16.md)；需求正文已于开发前同步，实窗、物理打印机、旧版软件与独立整体 `TC-E2E-01/02` 未执行项均如实保留待验。

### T2.17 桌面端 UI 工业冷灰分层配色双向追溯（2026-12-17）

| 需求 | 任务 / 页面 | 案例（反向对应本行需求） | 当前状态 |
| --- | --- | --- | --- |
| `REQ-DES-03` | [T2.17](../governance/task-plan.md#t2-17) / `UI-02` | `TC-UI-37` | 自动化已通过（Win11 `net10.0-windows` x64） |
| `REQ-AUTH-01`、`REQ-AUTH-02`、`REQ-DES-03` | [T2.17](../governance/task-plan.md#t2-17) / `UI-01`、`UI-02`（含弹窗 `UI-03`～`UI-11`） | `TC-UI-38` | 部分通过（自动化已通过；Win10/11 高 DPI 实窗观感与 `TC-E2E-01/02` 待补验） |

回归覆盖既有 `AutoLabel.Desktop.Tests` 全部 UI 自动化案例；Windows 10/11 高 DPI 实窗观感与独立整体 `TC-E2E-01/02` 按实际环境分别记录，未执行项不记通过。

### T2.18 主窗口拖放 `.albl` 模板自动打开双向追溯（2026-12-18）

| 需求 | 任务 / 页面 | 案例（反向对应本行需求） | 当前状态 |
| --- | --- | --- | --- |
| `REQ-FILE-01`、`REQ-AUTH-01`、`REQ-AUTH-02` | [T2.18](../governance/task-plan.md#t2-18) / `UI-01`、`UI-02` | `TC-FILE-15` | 自动化已通过；Win10/11 实窗待补验 |
| `REQ-FILE-01` | [T2.18](../governance/task-plan.md#t2-18) / `UI-01`、`UI-02` | `TC-FILE-16`、`TC-FILE-17`、`TC-FILE-18` | 自动化已通过 |
| `REQ-FILE-01`、`REQ-AUTH-01`、`REQ-AUTH-02` | [T2.18](../governance/task-plan.md#t2-18) / `UI-02`、`UI-10` | `TC-FILE-19` | 自动化已通过；Win10/11 实窗待补验 |

回归覆盖 `TC-FILE-01/06/07/08/10/12`、`TC-AI-04/05`、`TC-UI-01a/02a/09a`；Windows 10/11 实窗拖放与独立整体 `TC-E2E-01/02` 另行记录。

### T2.19 状态栏右下角版本号显示与关于弹窗恢复双向追溯（2026-12-18）

| 需求 | 任务 / 页面 | 案例（反向对应本行需求） | 当前状态 |
| --- | --- | --- | --- |
| `REQ-VER-01` | [T2.19](../governance/task-plan.md#t2-19) / `UI-11` | `TC-UI-39` | 自动化已通过；Win10/11 实窗待补验 |
| `REQ-VER-01`、`REQ-AUTH-01`、`REQ-AUTH-02` | [T2.19](../governance/task-plan.md#t2-19) / `UI-01`、`UI-02` | `TC-UI-40`、`TC-UI-01b` | 自动化已通过；Win10/11 实窗待补验 |

回归覆盖 `TC-UI-01a/02a/23`、`TC-UI-37/38`、`TC-GDS-09`、`TC-DRAW-05`；Windows 10/11 1120px/四档 DPI 实窗与独立整体 `TC-E2E-01/02` 另行记录。

### T2.20-P1 页面设置动态标尺与双向布局计算双向追溯（2026-12-18）

| 需求 | 任务 / 页面 | 案例（反向对应本行需求） | 当前状态 |
| --- | --- | --- | --- |
| `REQ-DES-01` | [T2.20-P1](../governance/task-plan.md#t2-20) / `UI-03` | `TC-UI-41`、`TC-UI-42`、`TC-UI-43`、`TC-UI-44`、`TC-UI-45`、`TC-UI-46` | 自动化已通过（见 [exec-2026-12-18-t2-20-p1.md](executions/exec-2026-12-18-t2-20-p1.md)） |
| `REQ-VAL-01`、`REQ-DES-01` | [T2.20-P1](../governance/task-plan.md#t2-20) / `UI-03` | `TC-UI-47`、`TC-UI-18` | 自动化已通过（见 [exec-2026-12-18-t2-20-p1.md](executions/exec-2026-12-18-t2-20-p1.md)） |
| `REQ-DES-01`、`REQ-VAL-01` | [T2.20-P1](../governance/task-plan.md#t2-20) / `UI-03` | `TC-UI-48`、`TC-UI-49` | 待 Win10/11 实窗补验 |

回归覆盖 `PageMarginsUiTests`、`PageSetupAndPaperCheckTests`、`TC-VAL-03`、schema v1～v8 读写与高版本拒绝、页面边距渲染与打印对齐；Windows 10/11 实窗与独立整体 `TC-E2E-01/02` 另行记录。

### T2.20-P2 页面布局二期（多行、方向、形状、打印顺序与迁移）双向追溯（2026-12-18）

| 需求 | 任务 / 页面 | 案例（反向对应本行需求） | 当前状态 |
| --- | --- | --- | --- |
| `REQ-DES-01`、`REQ-FILE-01`、`REQ-VER-01` | [T2.20-P2](../governance/task-plan.md#t2-20) / `UI-03` | `TC-PAGE-03`、`TC-PAGE-04`、`TC-PAGE-05` | 自动化已通过（见 [exec-2026-12-18-t2-20-p2.md](executions/exec-2026-12-18-t2-20-p2.md)） |
| `REQ-DES-01`、`REQ-PRT-04`、`REQ-ACC-01`、`REQ-VAL-02` | [T2.20-P2](../governance/task-plan.md#t2-20) / `UI-02`、`UI-03` | `TC-PAGE-06`、`TC-PAGE-07`、`TC-PAGE-08` | 自动化已通过（见 [exec-2026-12-18-t2-20-p2.md](executions/exec-2026-12-18-t2-20-p2.md)） |
| `REQ-MIG-01`、`REQ-DES-01` | [T2.20-P2](../governance/task-plan.md#t2-20) / `UI-07` | `TC-PAGE-09` | 自动化已通过（见 [exec-2026-12-18-t2-20-p2.md](executions/exec-2026-12-18-t2-20-p2.md)） |
| `REQ-DES-01`、`REQ-VAL-01` | [T2.20-P2](../governance/task-plan.md#t2-20) / `UI-02`、`UI-03` | `TC-UI-50`、`TC-UI-51`、`TC-UI-52` | 自动化已通过（见 [exec-2026-12-18-t2-20-p2.md](executions/exec-2026-12-18-t2-20-p2.md)） |
| `REQ-DES-01`、`REQ-VAL-01` | [T2.20-P2](../governance/task-plan.md#t2-20) / `UI-02`、`UI-03` | `TC-UI-53` | 待 Win10/11 实窗与实机补验 |

### T2.5-P2 纸张与底纸四边距（上/下/左/右）双向追溯（2026-12-18）

| 需求 | 任务 / 页面 | 案例（反向对应本行需求） | 当前状态 |
| --- | --- | --- | --- |
| `REQ-DES-01`、`REQ-FILE-01`、`REQ-VER-01`、`REQ-VAL-02` | [T2.5-P2](../governance/task-plan.md#t2-5-p2) / — | `TC-PAGE-01` | 自动化已通过（`net10.0-windows` + `net472` x64/x86，Terra R7 通过） |
| `REQ-DES-01`、`REQ-PRT-04`、`REQ-ACC-01` | [T2.5-P2](../governance/task-plan.md#t2-5-p2) / — | `TC-PAGE-03`、`TC-PAGE-06`、`TC-PAGE-07`、`TC-PAGE-10` | P1 `TC-PAGE-07` 与 P2 `TC-PAGE-10` 自动化与 Carbon R2 独立复核已通过（Rendering 104/104、Core 115/115、`net472` x64/x86 各 24/24，见 [exec-2026-12-18-t2-5-p2.md](executions/exec-2026-12-18-t2-5-p2.md)） |
| `REQ-DES-01`、`REQ-VAL-01`、`REQ-ACC-01` | [T2.5-P2](../governance/task-plan.md#t2-5-p2) / `UI-03` | `TC-PAGE-02` | R8 已有自动化记录，[P0 软件复验通过](executions/exec-2026-12-18-t2-5-p2.md)，用户补填边距后确认正常，精确尺测及扫码待验 |
| `REQ-PRT-05`、`REQ-DES-01`、`REQ-VAL-01` | [T2.5-P2](../governance/task-plan.md#t2-5-p2) / `UI-05`、`UI-03` | `TC-UI-57`、`TC-UI-58` | `UI-05`/`UI-03` Stitch 已同步，`TC-UI-57` STA 自动化与 Carbon R2 独立复核已通过（见 [exec-2026-12-18-t2-5-p2.md](executions/exec-2026-12-18-t2-5-p2.md)）；`TC-UI-58` 待 Win10/11 实窗与实机补验 |

### T2.21 方向键精准微调与焦点路由优化双向追溯（2026-12-18）

| 需求 | 任务 / 页面 | 案例（反向对应本行需求） | 当前状态 |
| --- | --- | --- | --- |
| `REQ-DES-03` | [T2.21](../governance/task-plan.md#t2-21) / `UI-02` | `TC-UI-54` | 自动化已通过（见 [exec-2026-12-18-t2-21.md](executions/exec-2026-12-18-t2-21.md)） |
| `REQ-DES-03`、`REQ-AUTH-01`、`REQ-AUTH-02` | [T2.21](../governance/task-plan.md#t2-21) / `UI-02`、`UI-01` | `TC-UI-55` | 自动化已通过（见 [exec-2026-12-18-t2-21.md](executions/exec-2026-12-18-t2-21.md)） |
| `REQ-DES-03`、`REQ-AUTH-01`、`REQ-AUTH-02` | [T2.21](../governance/task-plan.md#t2-21) / `UI-02`、`UI-01` | `TC-UI-56` | 待 Win10/11 实窗补验 |

### T2.22 文本属性 P0 对标 BarTender 双向追溯（2026-12-18，开发前补齐，未执行）

| 需求 | 任务 / 页面 | 案例（反向对应本行需求） | 当前状态 |
| --- | --- | --- | --- |
| `REQ-FILE-01`、`REQ-FILE-04`、`REQ-VER-01`、`REQ-DES-02` | [T2.22-b](../governance/task-plan.md#t2-22) / `UI-11` | `TC-TXT-01` | 未执行（开发前补齐） |
| `REQ-VAL-02`、`REQ-VAL-03`、`REQ-DES-02` | [T2.22-b](../governance/task-plan.md#t2-22) / `UI-06` | `TC-TXT-02` | 未执行（开发前补齐） |
| `REQ-DES-02`、`REQ-ACC-01` | [T2.22-c](../governance/task-plan.md#t2-22) / — | `TC-TXT-03`、`TC-TXT-04`、`TC-TXT-06` | 未执行（开发前补齐） |
| `REQ-DES-02`、`REQ-VAL-03` | [T2.22-c](../governance/task-plan.md#t2-22) / `UI-06` | `TC-TXT-05` | 未执行（开发前补齐） |
| `REQ-DES-02`、`REQ-DES-03`、`REQ-AUTH-02` | [T2.22-d](../governance/task-plan.md#t2-22) / `UI-08`、`UI-02`、`UI-01` | `TC-TXT-07` | 未执行（开发前补齐） |
| `REQ-MCP-01`、`REQ-MCP-02`、`REQ-AI-02`、`REQ-SDK-01`、`REQ-SDK-05`、`REQ-VAL-02`、`REQ-VAL-03` | [T2.22-c](../governance/task-plan.md#t2-22)、[T2.22-e](../governance/task-plan.md#t2-22) / — | `TC-TXT-08` | 未执行（开发前补齐） |
| `REQ-DES-02`、`REQ-DES-03` | [T2.22-d](../governance/task-plan.md#t2-22)、[T2.22-f](../governance/task-plan.md#t2-22) / `UI-08`、`UI-02` | `TC-TXT-09` | 待 Win10/11 四档 DPI 实窗验证 |
| `REQ-DES-02`、`REQ-ACC-01` | [T2.22-c](../governance/task-plan.md#t2-22)、[T2.22-f](../governance/task-plan.md#t2-22) / — | `TC-TXT-10` | 待 203/300 DPI 物理热敏打印机实打验证 |

回归范围覆盖 `TC-VAL-01/06/07/08/11/14/15`、`TC-FILE-01`~`10`、`TC-GDS-09`、`TC-DRAW-05`、`TC-PAGE-04/08`、`TC-UI-01a/02a/17/17a/17b/21/32/37/38/39/40`、`TC-DS-01`~`26`、`TC-BC-15/17`、`TC-SDK-01`~`16`、`TC-MCP-01`~`12`、`TC-AI-02/03/08` 及独立整体 `TC-E2E-01/02`；Windows 10/11 实窗与物理打印机实打须独立记录，不得以单测或模拟替代。

## T2.23 双向追溯（已实现，自动化通过，实机待验）

| 需求 | 任务 | 案例 |
| --- | --- | --- |
| REQ-SHL-01 | T2.23-c | TC-SHL-05 |
| REQ-SHL-02 | T2.23-b | TC-SHL-03、TC-SHL-04 |
| REQ-SHL-03 | T2.23-a | TC-SHL-01、TC-SHL-02 |
| REQ-SHL-04 | T2.23-c、T2.23-d | TC-SHL-05、TC-SHL-06、TC-SHL-07 |
| REQ-SHL-05 | T2.23-e | TC-SHL-08 |

T2.23-f 汇总全部案例与回归；各案例反向对应以上需求和任务。
## T4.4 双向追溯（开发前，未执行）

| 需求 | 任务 | 案例（每项反查同一行需求） |
| --- | --- | --- |
| REQ-MIG-02 | T4.4-RC1-a/b/c/d/e | TC-MIG-01～TC-MIG-10 |
| REQ-MCP-07 | T4.4-RC1-d/e | TC-MCP-16、TC-MCP-17 |

### T2.24 标签层双向追溯（未执行）

| 需求 | 任务 | 案例 | 状态 |
| --- | --- | --- | --- |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-01` | 未执行：自动化 |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-02` | 未执行：自动化 |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-03` | 未执行：自动化 |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-04` | 未执行：自动化 |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-05` | 未执行：自动化 |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-06` | 未执行：WPF STA 自动化 |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-07` | 未执行：自动化 |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-08` | 未执行：自动化 |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-09` | 未执行：自动化 |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-10` | 未执行：自动化 |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-11` | 未执行：自动化 |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-12` | 未执行：自动化 |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-13` | 未执行：Win10/11 实窗待补验 |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-14` | 未执行：物理设备待补验 |
| `REQ-DES-12` | [T2.24](../governance/task-plan.md#t2-24) | `TC-LYR-15` | 未执行：旧版二进制待补验 |
| `REQ-DES-12` | [T2.24-RC1](../governance/task-plan.md#t2-24-rc1) | `TC-LYR-16` | 自动化通过（见 exec-2026-12-23-t2-24-rc1） |
| `REQ-DES-12` | [T2.24-RC1](../governance/task-plan.md#t2-24-rc1) | `TC-LYR-17` | 自动化通过（见 exec-2026-12-23-t2-24-rc1） |

关联需求：`REQ-FILE-01`、`REQ-FILE-04`、`REQ-VER-01`、`REQ-DES-03`、`REQ-DES-07`、`REQ-VAL-02`、`REQ-VAL-03`、`REQ-SDK-01`、`REQ-SDK-05`、`REQ-MCP-01`、`REQ-MCP-02`、`REQ-AI-02`、`REQ-MIG-01`、`REQ-ACC-01`；具体验收见上述案例及 ADR-0009。

### T2.25 顶栏工具与帮助菜单追溯（自动化通过，实窗与整体测试待补验）

| 需求与页面 | 任务 | 案例 |
| --- | --- | --- |
| REQ-AUTH-01/02、REQ-FILE-03、REQ-MIG-01、REQ-MCP-05、REQ-AI-01、REQ-SHL-01、REQ-VER-01；UI-02、UI-01、UI-11 | T2.25 | TC-UI-23、24、35、36、55、59、60、61；TC-E2E-01/02 回归 |


### T2.26 双向追溯（待实现、待执行）

| 需求 | 任务 | 测试案例 |
| --- | --- | --- |
| REQ-DES-04、REQ-DES-06：描述、兼容与名称 | T2.26-a、b | TC-DS-27～30、TC-GDS-11 |
| REQ-SDK-03：字段描述查询 | T2.26-c | TC-GDS-12 |

反向：TC-DS-27～30、TC-GDS-11 对应 REQ-DES-04/06；TC-GDS-12 对应 REQ-SDK-03。


### T2.27 条码扩展追溯（待执行）

| 案例 | 需求 | 任务 / 页面 |
| --- | --- | --- |
| TC-BC-21 | REQ-DES-02、REQ-VAL-02 | T2.27-b |
| TC-BC-22 | REQ-DES-02、REQ-DES-04、REQ-VAL-02 | T2.27-b/c |
| TC-BC-23 | REQ-VER-01、REQ-VAL-02 | T2.27-b |
| TC-BC-24 | REQ-ACC-01、REQ-VAL-03、REQ-SDK-01 | T2.27-c |
| TC-BC-25 | REQ-DES-02、REQ-DES-03、REQ-DES-04 | T2.27-d / UI-08 |
| TC-BC-26 | REQ-MCP-01、REQ-SDK-01、REQ-SDK-03 | T2.27-d/e |

### T2.32 打印通道与驱动纸张状态双向追溯（2026-12-23）

| 需求 | 任务 / 页面 | 案例（反向对应本行需求） | 当前状态 |
| --- | --- | --- | --- |
| `REQ-VAL-01`、`REQ-DES-01` | [T2.32](../governance/task-plan.md#t2-32) / `UI-03`、`UI-02`、`UI-01` | `TC-VAL-03`、`TC-UI-18`、`TC-UI-47`、`TC-UI-66` | 自动化与 Terra R6 终审通过（见 [exec-2026-12-23-t2-32.md](executions/exec-2026-12-23-t2-32.md)）；Win10/11 多档 DPI 实窗、物理热敏机与 `TC-E2E-01/02` 待补验 |


### T4.5 桌面端自动更新与发布流水线双向追溯（2026-12-23）

| 需求 | 任务 / 页面 | 案例（反向对应本行需求） | 当前状态 |
| --- | --- | --- | --- |
| `REQ-UPD-01` | [T4.5](../governance/task-plan.md#t4-5) / `UI-13` | `TC-UPD-01`、`TC-UPD-02`、`TC-UPD-03`、`TC-UPD-05`、`TC-UPD-08` | 实施中 |
| `REQ-UPD-02` | [T4.5](../governance/task-plan.md#t4-5) / `UI-02`、`UI-11`、`UI-13` | `TC-UPD-02`、`TC-UPD-04`、`TC-UPD-05`、`TC-UPD-08` | 实施中 |
| `REQ-UPD-03` | [T4.5](../governance/task-plan.md#t4-5) / `UI-13` | `TC-UPD-04`、`TC-UPD-06`、`TC-UPD-08` | 实施中 |
| `REQ-UPD-04` | [T4.5](../governance/task-plan.md#t4-5) | `TC-UPD-06`、`TC-UPD-07`、`TC-UPD-08` | 实施中 |

### T2.25-RC1 移除顶栏重复的数据源管理按钮双向追溯（2026-12-23）

| 需求 | 任务 / 页面 | 案例（反向对应本行需求） | 当前状态 |
| --- | --- | --- | --- |
| `REQ-DES-03`、`REQ-DES-04` | [T2.25-RC1](../governance/task-plan.md#t2-25-rc1) / `UI-02`（关联 `UI-04`） | `TC-UI-19a`（顶栏移除重复 `FieldManagerBtn`、左侧「管理...」悬停提示与日常/设计模式拦截及打开 `UI-04` 写回） | 自动化回归 289/289 通过，待独立复核与实窗补验 |

### T2.33 桌面端多语言支持双向追溯（2026-12-23）

| 需求 | 任务 / 页面 | 案例（反向对应本行需求） | 当前状态 |
| --- | --- | --- | --- |
| `REQ-LOC-01` | [T2.33](../governance/task-plan.md#t2-33) / `UI-14`、`UI-01`~`UI-13` | `TC-I18N-01`、`TC-I18N-05`、`TC-I18N-07`、`TC-I18N-08` | 自动化与 Carbon R4 降级通过（见 [exec-2026-12-23-t2-33.md](executions/exec-2026-12-23-t2-33.md)）；实机与 Terra 抽查待补验 |
| `REQ-LOC-02` | [T2.33](../governance/task-plan.md#t2-33) / `UI-14` | `TC-I18N-02`、`TC-I18N-03`、`TC-I18N-08` | 自动化与 Carbon R4 降级通过；实机安装待补验 |
| `REQ-LOC-03` | [T2.33](../governance/task-plan.md#t2-33) / `UI-01`、`UI-02`、`UI-14` | `TC-I18N-04`、`TC-I18N-05`、`TC-I18N-08` | 自动化与 Carbon R4 降级通过；多档 DPI 实窗待补验 |
| `REQ-LOC-04` | [T2.33](../governance/task-plan.md#t2-33) / `UI-06` | `TC-I18N-06`、`TC-I18N-08` | 自动化与 SDK net472 x64/x86 全通过；实机待补验 |
