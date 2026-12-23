# ADR-0008：全局数据源管理、导入导出与 4 码版本号联动设计

- **日期**：2026-12-17
- **状态**：已确认（2026-12-17 用户确认 L3 方案与 4 码版本、导入导出扩展）
- **关联任务**：[T2.13](../../governance/task-plan.md#t2-13)
- **关联需求**：`REQ-DES-11`、`REQ-VER-01`、`REQ-VAL-02`、`REQ-SDK-02`、`REQ-SDK-03`
- **关联决策**：[ADR-0003](ADR-0003-data-source-substrings.md)

---

## 1. 背景与决策目标

此前 AutoLabel 的所有数据源（`TemplateField`）均随单张 `.albl` 文件保存，跨模板共享公司/产线参数或共享同一流水号进度需要逐张模板维护，且无法在多标签间连续递增。本次决策在遵循离线内网、跨进程原子锁与 fail-closed 红线的前提下，引入独立于单张标签的**全局数据源库**、**安全导入导出**以及**软件 4 码版本号与 `.albl` Schema 版本联动**规范。

---

## 2. 全局数据源库存储与并发模型

1. **存储路径与独立版本**：
   - 默认路径：`%LocalAppData%\AutoLabel\global-data-sources.json`（与 `config.json` 同目录）。
   - 支持路径覆写：本地配置 `LocalAppConfig.GlobalDataSourceStorePath`、SDK 请求/客户端选项 `GlobalDataSourceStorePath` 与 MCP 配置均可覆写路径；空值回退默认路径。
   - 独立 JSON 结构 `schemaVersion = 1`（`MaxSupportedSchemaVersion = 1`），高版本或损坏 JSON 均 fail-closed 返回稳定错误码（`TEMPLATE_VERSION_UNSUPPORTED` / `TEMPLATE_CORRUPTED`），绝不静默重置。
   - 包含 `dataSources`（复用 `TemplateField` 规则字段，支持 `ManualInput` / `CurrentDate` / `CurrentTime` / `SerialNumber`）与 `runtimeState`（`lastManualValues`、`serialProgressMap`）。

2. **跨进程锁与原子写入**：
   - 复用 `CrossProcessTemplateLockProvider` 同款协议（进程内 FIFO 锁 + `Global\/Local\` 命名 Mutex + `%LocalAppData%\AutoLabel\locks\<路径SHA256>.lock` 独占文件锁 + 同目录临时文件刷盘原子替换）。
   - **固定锁序防死锁**：凡同时访问 `.albl` 模板与全局数据源库的路径（如 `PrintPipeline`、`AutoLabelClient`），必须严格遵循 **先模板锁 → 后全局库锁** 的顺序获取锁，按逆序释放。
   - **两文件落盘失败边界**：模板 `runtime-state.json` 与 `global-data-sources.json` 为两个独立文件的原子替换，不构成跨文件分布式事务。打印提交前若模板本地流水号落盘成功而全局库落盘失败，必须中止打印（不提交队列）并返回 `SERIAL_STATE_WRITE_FAILED`（已落盘进度按红线不自动回退），由操作员核对进度后重试；若仅涉及其中一侧进度，则只写对应一侧文件。

---

## 3. `.albl` 引用模型、按需升版与跨机缺失策略

1. **引用模型**：
   - `DataSegment` 新增可选属性 `isGlobalDataSourceReference`（`bool`，默认 `false` 不序列化）与 `globalDataSourceNameSnapshot`（`string?`，仅作设计器缺失提示与恢复辅助，**严禁**在打印/严格预览时替代 `Value` 中的 `GlobalDataSourceId` 进行静默按名解析）。
   - 校验与展开阶段通过 `GlobalDataSourceId` 唯一绑定全局库中的条目；模板本地字段与全局数据源互不覆盖。
2. **按需升版至 `v6`**：
   - `TemplateManifest.GlobalDataSourceSchemaVersion = 6`，`MaxSupportedSchemaVersion = 6`，`v7+` 严格 fail-closed。
   - 仅当模板至少有一个 `DataSegment` 设置 `isGlobalDataSourceReference == true` 时，保存按需写入 `schemaVersion = 6`；未引用全局数据源的模板仍按原 `v1`~`v5` 规则保存，保障旧模板与旧阅读器零回归。
3. **跨机缺失策略（方案 A，已确认）**：
   - 打印与严格预览遇到模板引用的 `GlobalDataSourceId` 在当前全局库中不存在时，返回稳定错误码 `GLOBAL_DATA_SOURCE_NOT_FOUND`（携带缺失名称摘要）并阻止打印，不落盘进度、不提交队列。
   - 非严格预览（如 `SdkPreviewRequest.StrictValidation = false`）记录 `GLOBAL_DATA_SOURCE_NOT_FOUND` 校验错误并允许继续出图（缺失段以占位空串渲染）。
   - 桌面端设计模式允许打开含缺失引用的 `.albl`，并在数据源面板与元素属性窗高亮提示缺失状态，提供三种一键恢复动作：① **导入全局数据源**；② **本地补建同名全局数据源**（保留原 `GlobalDataSourceId`，立即恢复全部引用）；③ **转为当前标签数据源**（创建本地 `TemplateField` 并将对应引用改写为本地字段引用）。

---

## 4. 全局数据源导入 / 导出语义

- **导出包格式**：独立 JSON（`schemaVersion = 1`，`packageKind = "AutoLabel.GlobalDataSources"`），包含数据源定义集合与可选 `runtimeState`。默认 `includeRuntimeState = false`（不含流水号当前进度与上次输入值），仅在用户显式勾选时导出运行态。
- **导入校验与冲突策略**：
  1. 锁外解析并全量校验版本、JSON 结构、每条数据源名称/必填/定长/流水号规则，任何单项非法整体 fail-closed 拒绝，不产生部分导入。
  2. 持全局库锁内重读最新磁盘状态后逐项判定冲突：
     - 优先按 `Id` 匹配；若 `Id` 不同但 `DisplayName`（忽略大小写）与现有项重名，同样视为冲突。
     - **跳过已有项（默认）**：保留本机现有定义与运行态。
     - **覆盖已有项**：以导入定义更新（若仅同名不同 ID，保留本机既有 ID 以免破坏本机既有模板引用，或在按 ID 匹配时直接更新定义）；**覆盖流水号默认保留本机当前进度**，仅当导入包携带运行态且用户显式勾选 `overwriteSerialProgress = true`（且目标仍为流水号类型）时才覆盖本机进度。若类型由流水号改为非流水号，清理对应无效进度键。
  3. 原子替换落盘，写失败原文件完好。

---

## 5. SDK、MCP 与 4 码版本号联动

1. **SDK 契约**：
   - `TemplateFieldInfo` 增加 `bool IsGlobal`（默认 `false`，兼容既有调用方）；`GetTemplateFieldsAsync` 返回模板本地字段及模板实际引用的全局数据源（按原契约逐项列出）。
   - `SdkPrintRequest` / `SdkPreviewRequest` / `AutoLabelClientOptions` 支持可选 `GlobalDataSourceStorePath` 覆盖默认全局库路径。
   - SDK 传值按字段名不区分大小写匹配（与现行重复键、未知键校验一致）；外部传值仅用于本次调用，不写回全局库 `lastManualValues`，不推进全局流水号。
2. **4 码版本号联动（`REQ-VER-01`）**：
   - [Directory.Build.props](../../../Directory.Build.props) 作为单一真相源采用 4 码版本 `Major.Schema.Patch1.Patch2`：
     - 第 1 码：大版本号（`1`）；
     - 第 2 码：严格绑定 `TemplateManifest.MaxSupportedSchemaVersion`（`1=v1`…`6=v6`，本次升为 **`1.6.0.0`**）；
     - 第 3、4 码：均用作 Patch（常规迭代递进第 3 码、热修递进第 4 码；`.albl` 升版时第 2 码递增且后 2 码归 `0.0`）。
   - `VersionPrefix = AssemblyVersion = FileVersion = 1.6.0.0`；[AppVersionInfo.cs](../../../src/AutoLabel.Core/Configuration/AppVersionInfo.cs) 完整输出 4 码；`AutoLabel.Core.Tests` 增加强制自动化守卫测试，断言程序集 `Minor == TemplateManifest.MaxSupportedSchemaVersion`。主窗体继续遵循 `T2.1-RC3` 不显示版本号。
