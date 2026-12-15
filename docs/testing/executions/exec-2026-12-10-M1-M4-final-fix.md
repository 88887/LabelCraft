# 测试执行记录：M1~M3 复核缺陷全量修复 + M4（ZPL 生成器与 BarTender 辅助迁移器）

- **执行日期**：2026-12-10
- **执行环境**：Windows x64（`.NET SDK 10.0.101` + `.NET Framework 4.7.2` x86/x64 真实宿主进程，受限无交互桌面沙箱终端）
- **执行角色**：开发实现（Gemini 4 Neon · Medium）
- **对应任务**：`T1.3`/`T1.6`/`T1.8`、`T2.1`~`T2.6`、`T3.1`~`T3.4`、`T4.2`（ZPL 生成器）、`T4.3`（BTXML 只读迁移分析器）

## 本轮修复与新增清单

1. **跨线程释放 Mutex 缺陷修复**（`src/AutoLabel.Core/Storage/CrossProcessTemplateLockProvider.cs`）：引入专用归属线程 `DedicatedMutexLease`，确保 `Mutex.WaitOne` 与 `Mutex.ReleaseMutex` 永远在同一线程执行，彻底消除 `async/await` 切线程导致的 `Mutex` 归属异常。
2. **SDK 锁内原子字段映射修复**（`src/AutoLabel.Printing/PrintPipeline.cs`、`src/AutoLabel.Sdk/AutoLabelClient.cs`）：将 SDK 字段名映射、大小写查重、未知字段拦截全部移入 `PrintPipeline` 模板锁内执行，消除锁外读取与锁内重载之间的 TOCTOU 竞争。
3. **GS1 固定长度 AI 完整分类修复**（`src/AutoLabel.Rendering/Barcodes/ZXingBarcodeEncoder.cs`）：补齐 2 位（`00`~`04`、`11`~`20`）、3 位（`410`~`417`）与 4 位（`310n`~`369n`）固定长度 AI 判定，并补 `(01)...(3102)001234(10)LOT1(21)SN99` 编解码回读测试。
4. **真 1bpp 驱动位图与非等轴 DPI 防护**（`src/AutoLabel.Printing/Backends/WindowsDriverPrintBackend.cs`、`PrintPipeline.cs`）：`ToGdiBitmap` 改为真实 `PixelFormat.Format1bppIndexed`（黑白 2 色调色板 + 按位打包）；非等轴 DPI（`DpiX != DpiY`）显式返回错误阻止。
5. **配置损坏 fail-closed 安全修复**（`src/AutoLabel.Core/Configuration/LocalAppConfigService.cs`）：`config.json` 存在但损坏时直接抛 `AutoLabelException(TemplateCorrupted)`，严禁静默降级为默认密码；补单测验证。
6. **设计器功能补齐**（`src/AutoLabel.Desktop/MainWindow.xaml(.cs)`）：补齐 `+ 图片`（SHA-256 内嵌）、`+ 分隔线`、多选 `左对齐`/`顶对齐`。
7. **M4 代码交付**（`T4.2` & `T4.3`）：
   - `src/AutoLabel.Printing/Backends/ZplCommandGenerator.cs`（公开 ZPL II 规范干净重构生成器，实现 `IPrinterCommandGenerator`）；
   - `src/AutoLabel.Core/Migration/BtwXmlMigrationAnalyzer.cs`（只读解析真实 BarTender 2016 BTXML 响应 `Sharename`/`Visual Basic Script`/`Label Object String`/`Subtype`，实测验证 `y00001-33` 与 `m00001-15` 样本且原文件 SHA-256 不变，`TC-HW-05` 通过）。

## 新鲜重建与全量自动化测试结果

1. `dotnet build "d:\code\AutoLabel\AutoLabel.sln" -c Debug --no-restore`：**0 警告，0 错误**（全 8 工程）。
2. `dotnet build "d:\code\AutoLabel\tests\AutoLabel.Sdk.Net472Tests\AutoLabel.Sdk.Net472Tests.csproj" -c Debug -p:Platform=x86 --no-restore`：**0 警告，0 错误**。
3. `dotnet build "d:\code\AutoLabel\tests\AutoLabel.Sdk.Net472Tests\AutoLabel.Sdk.Net472Tests.csproj" -c Debug -p:Platform=x64 --no-restore`：**0 警告，0 错误**。
4. `dotnet run --project "d:\code\AutoLabel\tests\AutoLabel.Core.Tests\AutoLabel.Core.Tests.csproj" -c Debug --no-build`：**30/30 通过**（0 失败，0 跳过，耗时 563ms）。
5. `dotnet run --project "d:\code\AutoLabel\tests\AutoLabel.Rendering.Tests\AutoLabel.Rendering.Tests.csproj" -c Debug --no-build`：**19/19 通过**（0 失败，0 跳过，耗时 585ms）。
6. `bin\x86\Debug\net472\AutoLabel.Sdk.Net472Tests.exe`（新鲜重建）：**10/10 通过**（`IntPtr.Size=4, VerifyNativeRuntime=True`，退出码 0）。
7. `bin\x64\Debug\net472\AutoLabel.Sdk.Net472Tests.exe`（新鲜重建）：**10/10 通过**（`IntPtr.Size=8, VerifyNativeRuntime=True`，退出码 0）。

## 未执行项（物理/环境硬边界，不冒充通过）

- 普通非受限终端下 `dotnet test AutoLabel.sln` 外壳运行；
- 真实独立多进程/跨 Windows 会话锁竞争、共享目录两机断网实测；
- 交互桌面启动 `AutoLabel.Desktop.exe` 执行手工 UI 交互（`TC-UI-01`~`08`）与高 DPI 视觉检视；
- 实体热敏打印机（Zebra ZT410 203/300 dpi、TSC、国产品牌）±1 mm 实打、工业扫码枪回读与 10 万张级压测（`TC-HW-01`~`04`）；
- 未执行 `git commit` / `git push`。
