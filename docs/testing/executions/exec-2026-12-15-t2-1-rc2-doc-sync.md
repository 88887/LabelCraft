# T2.1-RC2 启动默认进入模板设计模式与免密切换：开发前基线与文档同步记录（2026-12-15）

- **时间**：2026-12-15 08:44 ~ 08:56（UTC+8）
- **任务与范围**：`T2.1-RC2`（启动默认进入模板设计模式及双模式免密切换）；关联需求 `REQ-AUTH-01`、`REQ-AUTH-02`、`REQ-FILE-03`；关联页面 `UI-01`、`UI-02`；新增测试案例 `TC-UI-01a`、`TC-UI-02a`、`TC-UI-09a`（替代原 `TC-UI-01`、`TC-UI-02`、`TC-UI-09`）
- **任务拆解模型**：`Codex 6.1 Terra (Medium)`（`gpt-6.1-terra`, `reasoningEffort=medium`），追踪：`t3-thread://v2/0869c7e8-7143-46f6-bd2a-c80a0c5d20a0/thread:delegated-task:command%3Amcp%3A2d8ac49e-ddc0-4599-a45b-bf449217fae0%3Adelegate-task%3At2-1-rc2-plan-terra`
- **线程与环境说明**：
  - 用户在 `T2.7-RC4`（待验证）后于同一主线程提出并确认采用「方案 B」（默认直接进入模板设计模式、取消设计模式密码、保留双模式免密切换）；按 `workflow.md` 第 1 节如实登记该同线程追加的需求变更任务及前序 `T2.7-RC4`、`T2.8` 仍处于待验证状态，不把该记录写成制度明文允许跨任务复用的豁免。
  - 当前本机 `bartend.exe`（PID `18148`）保持运行，无运行中的 `AutoLabel.Desktop.exe`；全程严禁干预用户进程或修改 `docs/reference/samples/*`。
  - 当前会话未挂载 `codebase-memory-mcp`，代码检索按约定降级使用 `rg` 与定向文件读取。

## 1. 开发前涉及文件基线指纹（SHA-256）

| 文件路径 | 开发前基线 SHA-256 | 说明 |
| --- | --- | --- |
| `src/AutoLabel.Desktop/App.xaml.cs` | `B68F197E0970FDE192FA8E0BA2DD70649C98C6CB411CF9DEB81B647A2BE395FC` | 含 `--reset-design-password` 命令行重置入口（待移除） |
| `src/AutoLabel.Desktop/MainWindow.xaml` | `D58D9B43AADCE3F048E4377D2A67A30A1947962D22ADB60DD4791421E66CE9A8` | `ModeBadgeText` 与 `ToggleModeBtn` 初始文案仍为旧默认日常打印与「需密码」 |
| `src/AutoLabel.Desktop/MainWindow.xaml.cs` | `EF9DCE8AE7D9147B16F3D8AC3D8AE95E82612EF22C6C70B3D5D4080344F0E726` | 构造器默认日常模式、`OnToggleModeClick` 弹 `PasswordDialog`、`TryUnlockDesignModeForTest` |
| `src/AutoLabel.Desktop/Views/PasswordDialog.xaml` | `C88BFE1E97DA1ABE9F3DCFAA9A51A5160B2B926E2AA4F8E17EB6A7E91A336E7B` | 旧设计模式密码弹窗 XAML |
| `src/AutoLabel.Desktop/Views/PasswordDialog.xaml.cs` | `FC8F83B3DF008098801F79EB456C0A83BFC01B7015A4EAC42F60DD50AD385503` | 旧设计模式密码弹窗代码隐藏 |
| `src/AutoLabel.Core/Configuration/LocalAppConfigService.cs` | `138210E49E98C02CBF892204F7D0DD88F275C3F5CAAC830DD773184E2D7209F8` | 含 PBKDF2 密码哈希生成、校验与重置方法 |
| `docs/design/ui/UI-01-daily-print.png` | `67E0DEA8303310571ED83087124AB5FAA6732C1965BD483BED012BF370CADCAC`（更新前）→ `CB27DA996643BA16BBA66DDCB8B89F3831EFB4362119E10B1662C5C3DA4F10C0`（Stitch 更新后） | 已通过 Stitch `generate_variants`（`REFINE`）生成无锁图标/无「需密码」字样的 `screens/4fb3a4f0af5b4cea9c28e9443f206f19`（`files/19b267925efb4f24975c9950182249f1`）并归档 |
| `docs/design/ui/UI-02-designer.png` | `44F2DD22B70AFA74CFE45333204EB43EED1737BDAFCC133780AFEA5D66359BF0` | 已含右上角「返回日常打印」入口且标题无密码文案 |

## 2. 工作流第 6 节文档同步矩阵（开发前基线）

| 核对项 | 状态 | 位置或理由 |
| --- | --- | --- |
| `AGENTS.md` / `workflow.md` | 无影响 | 协作制度未变；同线程承接事项在治理文件中如实登记 |
| `docs/reference/` | 无影响 | 原始访谈记录与存量 `.btw` 样本保持只读归档，现行需求变更写入 `prd.md` |
| `CONTEXT.md` | 无影响 | 经核对术语表不含密码或默认启动模式条目，「模板设计人员 / 打印人员」角色定义仍适用 |
| `docs/design/prd.md` | 已同步 | 已修订 `REQ-AUTH-01`（默认启动进入模板设计模式）与 `REQ-AUTH-02`（双模式免密切换、日常只读门禁与历史配置兼容） |
| `architecture.md` / `ADR` | 已同步 | 已更新 `docs/design/architecture.md` 第 85 行 `config.json` 职责与历史字段忽略兼容说明（不涉及 `.albl` 格式、分层架构或打印/SDK 重大决策，无需新增 ADR） |
| `ui-coverage.md` / Stitch | 已同步 | 已通过 Stitch 生成并归档 `UI-01` 无密码切换原图 `screens/4fb3a4f0af5b4cea9c28e9443f206f19`，同步 `UI-01`/`UI-02` 覆盖映射（`UI-04` 变更稿与 `UI-08` 原图缺口保持如实记录） |
| `task-plan.md` | 已同步 | 已追加 `T2.1-RC2` 任务拆解，保留 `T2.1` 与 `T2.1-RC1` 历史条目 |
| `test-cases.md` / `traceability.md` | 已同步 | `TC-UI-01/02/09` 已按规范标注废弃并指向新增 `TC-UI-01a/02a/09a`，`traceability.md` 正反向映射已补齐 |
| `user-manual.md` | 已同步 | 第 1 节与第 4 节已更新为默认启动模板设计模式、免密切换日常打印模式并移除密码重置命令（显式标注 `T2.1-RC2` 草稿待实窗验证） |
| `sdk-guide.md` | 无影响 | 经检索 `AutoLabel.Sdk` 与 `sdk-guide.md` 均不依赖 `LocalAppConfigService` 或桌面双模式权限，SDK 契约不变 |
| `deployment-and-migration.md` | 已同步 | 第 1 节已补充 `config.json` 升级忽略旧密码字段、保留打印机绑定与最近模板的兼容说明（草稿待实窗升级验证） |
| `executions` / 治理三件套 | 待补充 | 开发前基线与启动状态已回写；待 `Gemini 4 Neon (Medium)` 完成代码与测试、`Codex 6.1 Terra (Medium)` 完成独立复核后追加独立验证记录并收口回写 |
