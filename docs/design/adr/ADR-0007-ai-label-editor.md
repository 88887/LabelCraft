# ADR-0007：桌面 AI 标签编辑助手

- **状态**：2026-12-16 用户确认方案，待实现和验证（T2.12，L3）。
- **关联需求**：REQ-AI-01、REQ-AI-02、REQ-AI-03、REQ-AI-04、REQ-AI-05。
- **前置决策**：[ADR-0002](ADR-0002-windows-desktop-printing.md)、[ADR-0006](ADR-0006-mcp-server-integration.md)；不改变既有打印、文件与 MCP 安全契约。

## 背景与决策

设计模式新增 UI-10 右侧助手，提供自然语言、图片/文件与 BarTender 混合输入；日常打印模式保持只读。候选变更先在内存副本合并并经 `LabelValidator` 校验，展示结构化摘要及状态，用户明确应用后形成单步撤销快照。最多两轮脱敏校验反馈自动修正；AI 不直接写磁盘、打印或推进流水号。

将 MCP 标签 Patch 合并和 Schema 描述下沉 netstandard2.0 共享 Core，MCP 协议和持久化契约不变；AI 通过独立轻量层或桌面共享层以 `HttpClient` 和 `System.Text.Json` 调用 OpenAI-Compatible 服务，不依赖 SDK。配置为兼容旧版的可选 `ai` 节点，密钥以 Windows DPAPI CurrentUser 加密，日志和错误脱敏。插入图片本地注册资源并只传标识和比例；视觉参考使用多模态输入。BarTender 强制先本地只读解析隔离副本，AI 只精修草稿并保留真实风险。

## 影响与验证

此决策引入网络及敏感数据处理，须验证用户选择的输入、脱敏、密钥保护、离线降级，以及既有 SDK、MCP、文件与打印行为。Stitch UI-10、开发、TC-AI-01 至 TC-AI-08、独立复核和整体测试均待完成；实际设备与跨环境验证按计划单列，不以模拟替代。

