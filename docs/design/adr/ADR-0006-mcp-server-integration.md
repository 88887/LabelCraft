# ADR-0006：MCP 标签服务集成

- **状态**：已实现并经 R2 独立复核通过，待实机与跨会话验证（2026-12-15，T3.6；用户确认调整后的方案）
- **关联需求**：`REQ-MCP-01`、`REQ-MCP-02`、`REQ-MCP-03`、`REQ-MCP-04`
- **前置决策**：[ADR-0002](ADR-0002-windows-desktop-printing.md)；既有文件锁、原子写与版本兼容遵循[架构 §2.2](../architecture.md)。

## 背景与决策

为 MCP 客户端提供标签操作，新增独立 `AutoLabel.Mcp` 入口与测试工程，采用 stdio JSON-RPC 2.0，服务不新增外部依赖；支持握手、工具发现和七项工具调用，具体职责见[架构 §1.2](../architecture.md)。创建、增量调整和预览直接返回标准 MCP `image` 内容块，`mimeType` 为 `image/png`，数据为 PNG 的 base64。预览只读，不推进流水号或更改上次输入。

`print_label` 直接复用 `PrintPipeline`，不另设份数上限，不设 `confirm` 参数；保持既有数量校验、设备 DPI、1bpp、先原子落盘再提交队列及队列失败不回退语义。`list_printers` 由独立入口提供，不改变 SDK 契约。

以 `--workspace-root` / `AUTOLABEL_MCP_ROOT` 配置工作区白名单，规范化并核验路径边界，拒绝穿越、重解析点等绕过；文件操作仍须满足架构 §2.2 的既有限制。写入遵守跨进程锁、锁内重读与最新运行态合并、临时文件原子替换，冲突及损坏或高版本 fail-closed；业务错误返回脱敏的稳定 `AutoLabelErrorCode`。不更改 `.albl` 格式、`AutoLabel.Sdk` 或 `AutoLabel.Desktop`。

## 影响与验证

此方案引入新的本地进程入口和部署配置，依赖调用方提供可信工作区；协议和工具参数、边界校验须以测试覆盖。验证 `TC-MCP-01`~`TC-MCP-08`、文件锁和 SDK/打印回归及实际设备闭环；开发、独立复核、整体测试和交付手册同步尚待完成。
