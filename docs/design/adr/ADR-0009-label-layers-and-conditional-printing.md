# ADR-0009：标签层与条件打印

状态：已确认方案，待实现与验证。对应 REQ-DES-12、T2.24；方案 B 及兼容红线由用户确认（主线委派说明），独立 worktree 实施。

## 决策

模板具有有序层；列表顶部为最顶层，层间顺序优先于层内 ZIndex。层至少一层，元素属于一个层，新建元素落入活动层。层可新建、复制、改名、删除与排序；删除非空层须选择删除对象或迁移到其他层。设计态可见性只影响屏幕，锁定禁止命中、拖动、缩放、微调、删除和原位编辑，不影响显示和打印。Always 打印，Never 用作预印参考且不打印；DesignOpacity 仅用于设计态。操作支持单步撤销重做，日常打印模式只读。

Conditional 层按每张标签的数据源或变量评估结构化 PrintWhen 规则，支持 Equals、NotEquals、Contains、NotContains、IsEmpty、IsNotEmpty、GreaterThan、GreaterThanOrEqual、LessThan、LessThanOrEqual 及 AND/OR。条件不满足时跳过该层渲染、打印和对象校验。GDI、ZPL、TSPL、SDK、MCP 和 AI 一致执行；原生条码与 PrintRowRunCompressor 须感知逐张层可见性，不能穿透或错误合并。BtwXmlMigrationAnalyzer 只读提取 XML 层结构，不修改原始样本。

## 持久化与兼容

无 layers/layerId 的 v1–v10 模板加载为隐式默认「层 1」，不置脏；打开、预览、打印和 SDK 行为保持一致。仅多层、非默认层属性（名称、隐藏、锁定、打印模式、DesignOpacity 非 1.0、备注）或显式 layerId 绑定时要求 Schema v11；否则保存保持原有版本，新建默认单层亦不因层特性升版。软件版本对应 0.11.0.0。旧版上限低于 11 时拒绝 v11。空或重复 LayerId、孤立引用、非法 PrintWhen 引用或操作符、非法透明度及损坏包 fail-closed，返回稳定 AutoLabelErrorCode；不得暴露敏感路径或堆栈。沿用原子写入及流水号安全规则。

## 界面和设计同步

左侧 252px 区域为数据源、层、画布对象树三段，均可折叠并分配高度；层卡片包含实时缩略图、名称、可见/锁定控制和预印/条件徽标，双击或按钮打开属性弹窗。沿用统一设计系统 `assets/d1383cc39e114a84b304d636321230ab`，主线已通过 Stitch 生成并归档 `UI-02`（`screens/e0d1338488904404920fa067d38f7429`，[UI-02-designer.png](../ui/UI-02-designer.png)）与 `UI-12`（`screens/e2bfb7e622684fb7aa6776857fc313f0`，[UI-12-layer-properties.png](../ui/UI-12-layer-properties.png)）并登记至 [ui-coverage.md](../ui-coverage.md)；WPF 真实多 DPI 实窗观感与交互待 `TC-LYR-13` 补验。
