# ADR-0003：数据源子字符串、对象值、转换与数据类型的存储与解析

- **状态**：已采纳（2026-12-12）
- **关联需求**：`REQ-DES-06`、`REQ-DES-07`、`REQ-DES-08`、`REQ-DES-09`、`REQ-VAL-02`、`REQ-FILE-04`
- **关联任务**：`T2.7`

## 背景

用户要求参考 BarTender 2016 的「数据源」树：每个对象的数据由若干子字符串组成，可灵活新建/复制/排序，并支持对象值引用、转换与数据类型。现有 `.albl`（`schemaVersion=1`）中 `DataSegment` 仅有 `isFieldReference` 与 `value` 两个属性，无法表达新能力。

## 决策

> 以下为历史决策；RC3 目标以文末 RC3 节为准，尚未实施。

1. **数据模型（向后兼容扩展）**：`DataSegment` 保留 `isFieldReference`、`value`，新增可选属性：
   - `isObjectReference`（`bool`，默认 `false`，为 `true` 时 `value` 为被引用元素 `Id`，优先于 `isFieldReference`）；
   - `transform`（可空）：`defaultValue`、`searchReplace[] { find, replace }`、`caseMode`（`None/Upper/Lower`）、`truncateMode`（`None/KeepLeft/KeepRight`）、`truncateLength`、`prefix`、`suffix`；
   - `dataType`（可空）：`valueType`（`Text/Number`）、`characterFilter`（`All/Digits/Letters/Alphanumeric`）、`decimalPlaces`（0~10）、`useThousandsSeparator`。
   - 新属性均为「缺省 = 旧行为」，写入时省略默认值/空值，旧文件无需迁移即可读取。
2. **按需升版**：保存时若任一子字符串使用对象值、非空转换或非默认数据类型，`manifest.json` 与 `template.json` 写 `schemaVersion=2`；否则仍写 `1`，使不含新特性的模板在旧版软件中继续可用。当前软件最大支持版本为 `2`；旧版软件读取 `v2` 按既有规则返回 `TEMPLATE_VERSION_UNSUPPORTED`（fail-closed），避免静默丢弃新属性。
3. **统一解析器**：新增 Core `SegmentValueResolver`，桌面端渲染、预览、ZPL 生成与 SDK 共用：
   - 处理顺序固定：取源值 → 默认值 → 数据类型校验/格式化 → 查找替换 → 大小写 → 截断 → 前后缀；
   - 对象值按依赖深度优先求值，检测缺失/非法目标/自引用/间接循环；
   - **严格模式**（打印展开 `BatchDataExpander`）遇错抛出 `AutoLabelException`（`ObjectReferenceInvalid` / `DataTypeMismatch`），在流水号落盘与队列提交前中止；**宽松模式**（设计期画布预览）不抛错，无效引用解析为空、数据类型不符时保留原值，避免设计器崩溃。
4. **展开结果**：`ExpandedLabelData` 新增 `ElementValues`（元素 `Id` → 最终内容），由严格模式一次性计算；渲染器与 ZPL 生成器优先读取该值，缺失时（如设计期手工构造数据）按宽松模式即时计算。
5. **静态校验**：`LabelValidator.ValidateBeforeExpand` 新增对象值目标与循环检测（`ObjectReferenceInvalid`）及转换/数据类型参数合法性（截断长度 ≤ 0、小数位越界 → `TemplateCorrupted`）。
6. **稳定错误码**：`AutoLabelErrorCode` 末尾追加 `ObjectReferenceInvalid`（`OBJECT_REFERENCE_INVALID`）与 `DataTypeMismatch`（`DATA_TYPE_MISMATCH`），不改变既有枚举值。
7. **SDK 语义**：SDK 逐张返回的字段值仍为字段原值（转换前），转换与对象值只影响渲染输出；字段查询（`REQ-SDK-02`）不因对象值/转换新增字段。

## 后果

- 正面：与 BarTender 数据源概念对齐；旧模板与旧版软件在不使用新特性时完全兼容；打印与 SDK 共用同一解析路径，保证输出一致。
- 负面：使用新特性的模板无法被旧版软件打开，需统一升级现场软件；对象值引用增加了一层依赖，需在 UI 中提示被引用关系。
- 未决：转换/数据类型的更多选项（如正则、填充、日期再格式化）不在本次范围，需另行确认。

## 兼容补充说明（2026-12-14）

针对 `T2.7` 后六项设计器交互与易用性调整，`.albl` 存储格式与版本规则保持如下向后兼容：

1. **对象名称（`LabelElement.Name`）**：`LabelElement` 新增可选字符串属性 `name`（空值省略序列化），不触发 `schemaVersion` 从 `1` 升版至 `2`；打开不含 `name` 的既有模板时不原地改写属性（避免误触发未保存脏状态），仅在新建、复制或编辑改名时写入唯一对象名称。
2. **默认输入值与转换默认值分离**：普通共享数据源的设计预览与打印初始值复用 `runtime-state.json` 的 `lastManualValues`（兼容 `.albl` `v1`/`v2`，不触发升版），同时作为日常打印默认带出值与 SDK 未传值时的回退值；`SegmentTransform.DefaultValue` 仍仅作子字符串空值输出兜底（触发 `v2`），两者互不覆盖。
3. **数据源 UI 精简与控制符编码**：界面将「当前日期」「当前时间」合并为单一「日期 / 时间」类型并通过 `dateTimeFormat` 区分，底层 `FieldSourceType.CurrentDate` / `CurrentTime` 枚举保持兼容；属性窗「名称与类型」解耦（`<无>` 对应 `IsFieldReference=false`，命名共享对应 `IsFieldReference=true`）及 `Ω` ASCII 控制符编解码（界面展示 `«RS»`/`«GS»`/`«EOT»`/`«CR»`/`«LF»`/`«TAB»`，存储与渲染使用标准控制字符 `\u001E`/`\u001D`/`\u0004`/`\r`/`\n`/`\t`）均不新增 schema 字段或改变版本兼容规则。

## T2.7-RC2 兼容与存储决策（2026-12-14）

针对 `T2.7-RC2`「数据源三分类（一般数据 / 变量 / 引用对象）+ 日期/时间与流水号归入数据类型 + 变量默认值独立于上次手工输入值」，采用以下完全向后兼容方案：

1. **变量默认值独立持久化（`TemplateField.DefaultValue`）**：
   - `TemplateField` 新增可选属性 `defaultValue`（`string?`，`JsonIgnoreCondition.WhenWritingNull`），保存于 `template.json`，与 `runtime-state.json` 的 `lastManualValues` 彻底分离。
   - **不触发 schema 升版至 v3**：保持 `MaxSupportedSchemaVersion = 2` 与现有 `v1`/`v2` 按需升版规则（`TC-DS-01`、`TC-UI-20a`）；未设置 `DefaultValue`（`null`）的旧模板序列化不变。
   - **取值优先级**：
     - **外部接口 / SDK 模式（`SdkFixedSerial` 或显式传入 `SdkFieldValues`）**：`显式传值` > `TemplateField.DefaultValue`（非 `null` 时直接使用，即使 `runtime-state.json` 存在不同的 `lastManualValues` 也不采用）> 历史旧模板兼容回退（仅当 `DefaultValue == null` 时沿用 `lastManualValues`）> `""`。
     - **桌面日常打印模式**：`本次输入` > `lastManualValues` > `TemplateField.DefaultValue` > `""`；日常打印落盘仅更新 `lastManualValues`，绝不改写 `TemplateField.DefaultValue`。
     - **设计器覆盖保存**：`TemplateField.DefaultValue` 随 `template.json` 保存，不再被锁内读取的磁盘 `lastManualValues` 覆盖。
   - **SDK 字段查询**：`TemplateFieldInfo` 增量追加可选属性 `DefaultValue`，不破坏既有二进制/源码契约。
2. **三类来源与四类数据类型的底层映射与组合校验**：
   - 底层保留 `FieldSourceType.CurrentDate` / `CurrentTime` / `SerialNumber` 与 `SerialProgressMap`、`BatchDataExpander` 单张单次时钟快照及流水号全部安全规则，确保 `v1`/`v2` 旧模板零迁移无缝打开、保存重开输出与进度一致（`TC-DS-01a`）。
   - 在界面与逻辑视图中：引用 `CurrentDate`/`CurrentTime` 字段的子字符串映射为「来源 = 一般数据，数据类型 = 日期 / 时间（当前时间）」；引用 `SerialNumber` 字段的子字符串映射为「来源 = 一般数据，数据类型 = 流水号」，均隐藏固定值输入；引用 `ManualInput` 字段的子字符串映射为「来源 = 变量」；`IsObjectReference=true` 映射为「来源 = 引用对象」。
   - `SegmentValueType` 扩展 `DateTime = 2`、`SerialNumber = 3` 枚举项用于显式非法组合拦截：`FieldConfigurationService.ValidateSegments`、`SegmentValueResolver.FindParameterIssues` 与 `LabelValidator.ValidateBeforeExpand` 统一拒绝将「日期 / 时间（当前时间）」或「流水号」配置在「变量」或「引用对象」上（返回 `TemplateCorrupted`），与 UI-08 禁用策略一致。

## T2.7-RC3 兼容与存储决策（2026-12-14）

本节覆盖前文与 RC3 冲突的旧规则，历史 RC2 证据不变：

1. **Schema v3 按需升版与 fail-closed**：`TemplateManifest.Rc3SchemaVersion = 3`、`MaxSupportedSchemaVersion = 3`。无 RC3 特性时严格写 `1` 或 `2`；启用 RC3 特性（`Date`/`Time`、`SuppressLeadingZero`/`NegativeFormat`、偏移/抑制/Trim/丢弃/字符数补齐/仅首次替换、`SerialRule.Step` 非空且 ≠1/`DisableZeroPadding`/`ResetPolicy != None`）时按需写 `3`（旧 v2 阅读器 fail-closed）；`v4+` 与损坏文件拒绝加载。`SerialRule.Step` 采用 `int?`（`WhenWritingNull`），默认步长 1 不落盘以保护既有 v1/v2 设计态指纹；显式 `Step <= 0` fail-closed 报 `TemplateCorrupted`。
2. **三阶段执行顺序与旧模板兼容**：`来源（含旧 Transform.DefaultValue 兜底）→ 数据类型（日期/时间支持系统时钟或 InvariantCulture 常用格式解析、本地/UTC 时区与格式化前偏移；数字支持前导零/负数括号）→ 字符筛选（兼容旧 DataType.CharacterFilter）→ 搜索替换（支持仅首次）→ 大小写 → 截短（Trim/丢弃/保留）→ 字符数与左右补齐 → 前后缀（空值抑制前后缀）→ 单遍相邻抑制`。
3. **旧字段约束与非法组合拦截**：共享变量既有的字段级 `FixedLength` 保持前置校验生效，属性窗「转换 → 字符数」不静默覆盖或回填 `FixedLength`（避免静默升版 v3 或破坏共享约束）；禁止将 `Date`/`Time`（`SystemClock`）配置在变量、引用对象或已启用序列化的子字符串上（界面禁用且保存/打印校验一致拦截）；`SerialProgress.LastUsedDateLocal` 在打印落盘与设计器覆盖保存/另存为时完整保留，队列失败不回退。真实旧版 v2 样本缺失仍保留为未验证。

## T2.7-P2 兼容与存储设计（2026-12-16，待实现）

本节覆盖与前述 RC3 及形状 v4 设计冲突的目标规则，不改变历史证据。新模型属性为开发前设计，JSON 使用现有 camelCase，缺省值省略、克隆和保存保留配置。

1. **版本**：`TemplateManifest.MaxSupportedSchemaVersion = 5`；仅启用任一 P2 特性时 manifest 和 template 均按需写 v5，否则沿用现行 v1–v4 判定；v5 阅读器拒绝 v6+、损坏或不一致文件，不覆盖源文件。旧阅读器对 v5 fail-closed；回退前保留备份，不得用旧版保存丢弃 P2 配置。历史 v4/v5+ 禁止说明仅代表当时阅读器能力。
2. **模型**：在 `SegmentDataType` 增加可空 `CharacterTemplate`（模板字符串）、`CustomCharacterSet`（允许字符集合）、`InputMask`（掩码字符串）；掩码定义 `9` 为 ASCII 数字、`A` 为 ASCII 字母、`X` 为自定义字符集，反斜杠转义字面量，其他字符为字面量，按 Unicode 字符逐位完整匹配；字符模板使用同一语法，二者同时配置视为非法；空字符集或悬空转义非法。缺省不影响既有数据类型和筛选。
3. `SegmentTransform` 增加可空 `ConditionalSuppression`（`Operator` 为 Equal/NotEqual/Contains/StartsWith/EndsWith/Regex，`Operand` 字符串，序数、区分大小写比较，匹配即抑制本项）、`DateTimeOffsetFieldId`（引用字段 ID，与固定 `DateTimeOffsetAmount` 互斥）、`PositionEdits`（有序列表，每项 `Kind` Insert/Delete、`Index`、`Text` 或 `Length`）。位置以零起始 UTF-16 索引计，插入允许末尾，删除范围必须完全落在字符串内；禁止拆分代理项。`SearchReplaceRule` 新增 `IsRegex`（默认 false），沿用 `Find`、`Replace`、`FirstOnly`。正则使用 .NET 语法和显式有限超时；静态构造失败或运行超时分别以稳定 `TemplateCorrupted`、`DataTypeMismatch` 拦截，不暴露内部异常。
4. `SerialRule` 增加 `Direction`（Ascending 默认 / Descending）、`Radix`（10 默认 / 36 / 34）、可空 `ResetAt`（long，到达值）、`CopiesPerNumber`（可空正整数，null 或 1 继承批次）。其为字段规则：同一字段各子字符串配置必须一致，否则校验拒绝；不同字段各自独立。`SerialProgress` 增加可空 `CopiesUsed`（当前 `LastUsedNumber` 已使用张数）及规则快照以识别配置变化；旧进度缺省视为该号已完成，接续下一号。计数与数值一起在命名 Mutex 内重读、验证、原子落盘，重开与跨进程不得重复消费；配置变更先按既有进度规则要求人工确认，不静默重置。
5. **序号计算**：按非负 long 数值存储，进制仅决定输出字符，按位数及 long 范围校验溢出；步长仍为正，方向决定加减。到达指定值时该值照常输出满有效份数，下一号回到 `InitialStart`；不可达、方向不符、越界或步长跨过指定值拒绝。按天/月重置在批次开始按原规则计算，指定值重置在生成序列时生效；人工立即重置需保存规则与进度的一致状态。
6. **多字段与张数**：流水模式总张数沿用 `SerialCount × CopiesPerSerial`（批次参数），按逻辑张索引顺序生成；每字段有效份数为其 M>1 时 M，否则批次份数。每字段按已使用计数独立推进，故不同字段可在不同张变化；末批不足 M 的剩余计数持久化并在下一批继续。同字段多个引用输出同值。多列按逻辑张顺序从左至右填充，不因列数重算序号；固定内容模式不推进。逐号预览基于状态副本计算同序列但不写盘、不入队；SDK 固定流水号由调用方传值且不消耗或写回任何进度。验证、展开成功且所有字段进度原子写入后才提交队列；提交失败不回退。
7. **执行顺序**：来源及旧默认值 → 日期/时间解析和固定或变量偏移 → 数据类型与字符模板/掩码校验 → 字符筛选 → 有序字面/正则替换 → 指定位置插入删除 → 大小写 → 截短 → 字符数与补齐 → 前后缀 → 条件抑制 → 既有单遍相邻抑制。变量偏移读取同张字段原值，引用无效、非整数、溢出或依赖循环时打印与 SDK fail-closed；严格模式不输出部分结果。设计预览可展示定位错误但不得将其视作有效打印结果。
