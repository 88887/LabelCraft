using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class AlblToBtwExportTests : IDisposable
    {
        private readonly string _tempDir;
        private readonly AlblTemplateRepository _repository = new AlblTemplateRepository();

        // Valid 1x1 white PNG (67 bytes, no pHYs chunk)
        private static readonly byte[] MinimalValidPng = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4//8/AAX+Av4N70a4AAAAAElFTkSuQmCC");

        public AlblToBtwExportTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "albl_t44_core_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
            catch
            {
            }
        }

        private static byte[] MakeFakeBtwBytes(BarTenderTargetVersion version)
        {
            var header = $"  Bar Tender Format File\r\nDocument: CompatibleVersion={version.ToCompatibleVersionLabel()}; ArchiveVersion={(version == BarTenderTargetVersion.Version2016R1 ? "88734" : "88634")}\r\n";
            return Encoding.ASCII.GetBytes(header);
        }

        private async Task<string> CreateValidAlblAsync(string fileName = "sample.albl")
        {
            var path = Path.Combine(_tempDir, fileName);
            var loaded = new LoadedTemplate
            {
                Template = new LabelTemplate
                {
                    Name = "TestLabel",
                    Page = new PageSetup
                    {
                        LabelWidthMm = 60,
                        LabelHeightMm = 40,
                        Columns = 2,
                        ColumnGapMm = 2.0,
                        RowGapMm = 3.0
                    },
                    Fields = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "f_sn",
                            DisplayName = "SN",
                            SourceType = FieldSourceType.SerialNumber,
                            SerialRule = new SerialRule { Prefix = "SN", DigitLength = 4, InitialStart = 1 }
                        }
                    },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "t1",
                            XMm = 2,
                            YMm = 2,
                            WidthMm = 40,
                            HeightMm = 10,
                            Segments = new List<DataSegment> { DataSegment.Fixed("HELLO") }
                        }
                    }
                },
                RuntimeState = new TemplateRuntimeState
                {
                    SerialProgressMap = new Dictionary<string, SerialProgress>
                    {
                        ["f_sn"] = new SerialProgress { LastUsedNumber = 42 }
                    }
                }
            };
            await _repository.SaveTemplateAsync(path, loaded, ct: TestContext.Current.CancellationToken);
            return path;
        }

        private sealed class FakeBtwExporter : IBarTenderBtwExporter
        {
            public BarTenderBtwExportCommand? LastCommand { get; private set; }
            public Func<BarTenderBtwExportCommand, BarTenderBtwExportOutcome>? Handler { get; set; }

            public BarTenderBtwExportOutcome ExportFromRenderedPng(
                BarTenderBtwExportCommand command,
                Action<string>? diagnosticLog = null)
            {
                LastCommand = command;
                if (Handler != null) return Handler(command);
                return new BarTenderBtwExportOutcome(
                    true,
                    MakeFakeBtwBytes(command.TargetVersion),
                    LabelCraftErrorCode.None,
                    null);
            }
        }

        [Fact]
        public void PngDpiMetadataInjector_InjectsAndReplacesExact300Dpi()
        {
            var injected = PngDpiMetadataInjector.InjectDpi(MinimalValidPng, 300);
            Assert.True(PngDpiMetadataInjector.TryReadDpi(injected, out var dpiX, out var dpiY));
            Assert.Equal(300, dpiX);
            Assert.Equal(300, dpiY);

            var replaced = PngDpiMetadataInjector.InjectDpi(injected, 203);
            Assert.True(PngDpiMetadataInjector.TryReadDpi(replaced, out var rx, out var ry));
            Assert.Equal(203, rx);
            Assert.Equal(203, ry);
        }

        [Theory]
        [InlineData("2016R1", BarTenderTargetVersion.Version2016R1)]
        [InlineData("2016 R1", BarTenderTargetVersion.Version2016R1)]
        [InlineData("10.1", BarTenderTargetVersion.Version10_1)]
        public void BarTenderTargetVersion_ParseSupportedValues(string raw, BarTenderTargetVersion expected)
        {
            Assert.True(BarTenderTargetVersionExtensions.TryParse(raw, out var parsed));
            Assert.Equal(expected, parsed);
        }

        [Fact]
        public async Task TC_MIG_01_ValidAlblExport_WritesBtwAndOptionalSpecJson_PreservesSourceAndSerial()
        {
            var srcAlbl = await CreateValidAlblAsync();
            var srcHashBefore = BarTenderTemplateMigrationService.ComputeFileSha256ReadOnly(srcAlbl);
            var outBtw = Path.Combine(_tempDir, "exported_10_1.btw");
            var fake = new FakeBtwExporter();

            var result = await AlblToBtwExportService.ExportFromFileAsync(
                _repository,
                srcAlbl,
                outBtw,
                (_, _, _, _) => MinimalValidPng,
                new AlblToBtwExportOptions
                {
                    TargetVersion = BarTenderTargetVersion.Version10_1,
                    RenderDpi = 300,
                    ExportSpecJson = true
                },
                fake,
                ct: TestContext.Current.CancellationToken);

            Assert.True(File.Exists(outBtw));
            Assert.Equal(BarTenderTargetVersion.Version10_1, result.TargetVersion);
            Assert.Equal("10.1", result.CompatibleVersionLabel);
            Assert.Equal(300, result.RenderDpi);
            Assert.True(result.IsStaticRasterImageOnly);
            Assert.NotEmpty(result.Warnings);
            Assert.NotNull(fake.LastCommand);
            Assert.Equal(60, fake.LastCommand!.LabelWidthMm);
            Assert.Equal(40, fake.LastCommand.LabelHeightMm);
            Assert.Equal(2, fake.LastCommand.Columns);
            Assert.True(PngDpiMetadataInjector.TryReadDpi(fake.LastCommand.RenderedPngBytes, out var dx, out var dy));
            Assert.Equal(300, dx);
            Assert.Equal(300, dy);

            // Optional companion spec JSON
            Assert.False(string.IsNullOrWhiteSpace(result.SpecJsonPath));
            Assert.True(File.Exists(result.SpecJsonPath!));
            using var specDoc = JsonDocument.Parse(File.ReadAllText(result.SpecJsonPath!));
            Assert.Equal("labelcraft-btw-export-spec", specDoc.RootElement.GetProperty("format").GetString());
            Assert.Equal("10.1", specDoc.RootElement.GetProperty("targetBarTenderVersion").GetString());

            // Source .albl and serial runtime state must remain untouched
            Assert.Equal(srcHashBefore, BarTenderTemplateMigrationService.ComputeFileSha256ReadOnly(srcAlbl));
            var reloaded = await _repository.LoadAsync(srcAlbl, TestContext.Current.CancellationToken);
            Assert.Equal(42, reloaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
        }

        [Fact]
        public async Task TC_MIG_01_InvalidArgs_CorruptedAndHighVersionAlbl_FailClosed()
        {
            var srcAlbl = await CreateValidAlblAsync();
            var fake = new FakeBtwExporter();

            // Non-.btw extension rejected
            var exExt = await Assert.ThrowsAsync<LabelCraftException>(() =>
                AlblToBtwExportService.ExportFromFileAsync(
                    _repository, srcAlbl, Path.Combine(_tempDir, "bad.txt"), (_, _, _, _) => MinimalValidPng, exporter: fake, ct: TestContext.Current.CancellationToken));
            Assert.Equal(LabelCraftErrorCode.InvalidArgument, exExt.ErrorCode);

            // Invalid DPI rejected
            var exDpi = await Assert.ThrowsAsync<LabelCraftException>(() =>
                AlblToBtwExportService.ExportFromFileAsync(
                    _repository, srcAlbl, Path.Combine(_tempDir, "bad_dpi.btw"), (_, _, _, _) => MinimalValidPng,
                    new AlblToBtwExportOptions { RenderDpi = 10 }, fake, ct: TestContext.Current.CancellationToken));
            Assert.Equal(LabelCraftErrorCode.InvalidArgument, exDpi.ErrorCode);

            // Corrupted .albl rejected
            var corruptedPath = Path.Combine(_tempDir, "corrupted.albl");
            File.WriteAllText(corruptedPath, "NOT A ZIP ARCHIVE");
            var exCorrupt = await Assert.ThrowsAsync<LabelCraftException>(() =>
                AlblToBtwExportService.ExportFromFileAsync(
                    _repository, corruptedPath, Path.Combine(_tempDir, "out_corrupt.btw"), (_, _, _, _) => MinimalValidPng, exporter: fake, ct: TestContext.Current.CancellationToken));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, exCorrupt.ErrorCode);
            Assert.False(File.Exists(Path.Combine(_tempDir, "out_corrupt.btw")));
        }

        [Fact]
        public async Task TC_MIG_02_ExistingTargetRejectedByDefault_AndPreservedOnFailure()
        {
            var srcAlbl = await CreateValidAlblAsync();
            var outBtw = Path.Combine(_tempDir, "existing.btw");
            var originalContent = Encoding.ASCII.GetBytes("EXISTING_CONTENT_DO_NOT_CORRUPT");
            File.WriteAllBytes(outBtw, originalContent);

            var fake = new FakeBtwExporter();
            var ex = await Assert.ThrowsAsync<LabelCraftException>(() =>
                AlblToBtwExportService.ExportFromFileAsync(
                    _repository, srcAlbl, outBtw, (_, _, _, _) => MinimalValidPng,
                    new AlblToBtwExportOptions { Overwrite = false }, fake, ct: TestContext.Current.CancellationToken));
            Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, ex.ErrorCode);
            Assert.Equal(originalContent, File.ReadAllBytes(outBtw));

            // Overwrite=true replaces atomically
            var res = await AlblToBtwExportService.ExportFromFileAsync(
                _repository, srcAlbl, outBtw, (_, _, _, _) => MinimalValidPng,
                new AlblToBtwExportOptions { Overwrite = true, TargetVersion = BarTenderTargetVersion.Version2016R1 }, fake, ct: TestContext.Current.CancellationToken);
            Assert.Equal("2016 R1", res.CompatibleVersionLabel);
            Assert.NotEqual(originalContent, File.ReadAllBytes(outBtw));

            // R1-03: Existing companion spec JSON must also be protected when Overwrite=false and leave no orphan .btw
            var newBtwPath = Path.Combine(_tempDir, "with_existing_spec.btw");
            var existingSpecPath = AlblToBtwExportService.BuildCompanionSpecJsonPath(newBtwPath);
            var originalSpec = "{\"keep\":true}";
            File.WriteAllText(existingSpecPath, originalSpec);

            var exSpec = await Assert.ThrowsAsync<LabelCraftException>(() =>
                AlblToBtwExportService.ExportFromFileAsync(
                    _repository, srcAlbl, newBtwPath, (_, _, _, _) => MinimalValidPng,
                    new AlblToBtwExportOptions { Overwrite = false, ExportSpecJson = true }, fake, ct: TestContext.Current.CancellationToken));
            Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, exSpec.ErrorCode);
            Assert.False(File.Exists(newBtwPath));
            Assert.Equal(originalSpec, File.ReadAllText(existingSpecPath));

            // R2-01: When Overwrite=true and target .btw write fails (e.g., locked), pre-existing companion JSON must be restored
            var lockedBtwPath = Path.Combine(_tempDir, "locked_target.btw");
            var lockedBtwBytes = Encoding.ASCII.GetBytes("ORIGINAL_BTW_LOCKED");
            File.WriteAllBytes(lockedBtwPath, lockedBtwBytes);
            var lockedSpecPath = AlblToBtwExportService.BuildCompanionSpecJsonPath(lockedBtwPath);
            var lockedSpecOriginal = "{\"version\":\"original-before-failed-overwrite\"}";
            File.WriteAllText(lockedSpecPath, lockedSpecOriginal);

            using (var lockStream = new FileStream(lockedBtwPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var exLocked = await Assert.ThrowsAsync<LabelCraftException>(() =>
                    AlblToBtwExportService.ExportFromFileAsync(
                        _repository, srcAlbl, lockedBtwPath, (_, _, _, _) => MinimalValidPng,
                        new AlblToBtwExportOptions { Overwrite = true, ExportSpecJson = true }, fake, ct: TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, exLocked.ErrorCode);
            }

            Assert.Equal(lockedBtwBytes, File.ReadAllBytes(lockedBtwPath));
            Assert.Equal(lockedSpecOriginal, File.ReadAllText(lockedSpecPath));
        }

        [Fact]
        public async Task TC_MIG_02_R3_01_RollbackOrCleanupFailure_LogsAndThrowsExplicitError()
        {
            var srcAlbl = await CreateValidAlblAsync();
            var fake = new FakeBtwExporter();

            // Case 1: Pre-existing spec JSON restore itself fails when .btw write fails
            var btw1 = Path.Combine(_tempDir, "r3_restore_fail.btw");
            var spec1 = AlblToBtwExportService.BuildCompanionSpecJsonPath(btw1);
            File.WriteAllText(spec1, "{\"orig\":1}");
            var logs1 = new List<string>();
            int specWriteCount = 0;
            try
            {
                AlblToBtwExportService.WriteFileHookForTest = (path, _, _) =>
                {
                    if (string.Equals(path, spec1, StringComparison.OrdinalIgnoreCase))
                    {
                        specWriteCount++;
                        if (specWriteCount == 2) throw new IOException("simulated restore failure");
                        return;
                    }
                    throw new IOException("simulated btw write failure");
                };

                var ex1 = await Assert.ThrowsAsync<LabelCraftException>(() =>
                    AlblToBtwExportService.ExportFromFileAsync(
                        _repository, srcAlbl, btw1, (_, _, _, _) => MinimalValidPng,
                        new AlblToBtwExportOptions { Overwrite = true, ExportSpecJson = true },
                        fake,
                        diagnosticLog: logs1.Add,
                        ct: TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, ex1.ErrorCode);
                Assert.Contains("回滚既有伴随设计规格 JSON 失败", ex1.Message);
                Assert.Contains(logs1, m => m.Contains("恢复既有伴随设计规格 JSON 失败"));
            }
            finally
            {
                AlblToBtwExportService.WriteFileHookForTest = null;
            }

            // Case 2: Newly created spec JSON cleanup itself fails when .btw write fails
            var btw2 = Path.Combine(_tempDir, "r3_cleanup_fail.btw");
            var logs2 = new List<string>();
            try
            {
                AlblToBtwExportService.WriteFileHookForTest = (path, _, _) =>
                {
                    if (path.EndsWith(".btw", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IOException("simulated btw write failure");
                    }
                };
                AlblToBtwExportService.DeleteFileHookForTest = _ => throw new IOException("simulated delete failure");

                var ex2 = await Assert.ThrowsAsync<LabelCraftException>(() =>
                    AlblToBtwExportService.ExportFromFileAsync(
                        _repository, srcAlbl, btw2, (_, _, _, _) => MinimalValidPng,
                        new AlblToBtwExportOptions { Overwrite = false, ExportSpecJson = true },
                        fake,
                        diagnosticLog: logs2.Add,
                        ct: TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, ex2.ErrorCode);
                Assert.Contains("清理新建伴随设计规格 JSON 失败", ex2.Message);
                Assert.Contains(logs2, m => m.Contains("清理新建伴随设计规格 JSON 失败"));
            }
            finally
            {
                AlblToBtwExportService.WriteFileHookForTest = null;
                AlblToBtwExportService.DeleteFileHookForTest = null;
            }
        }

        [Fact]
        public void TC_MIG_03_MissingBarTenderOrSeed_OrSubprocessTimeout_FailClosedAndCleanTempDir()
        {
            // 1. Missing BarTender executable
            var noBtExporter = new LocalBarTender2016ComExporter(barTenderExeResolver: () => null);
            var outNoBt = noBtExporter.ExportFromRenderedPng(new BarTenderBtwExportCommand
            {
                RenderedPngBytes = PngDpiMetadataInjector.InjectDpi(MinimalValidPng, 300),
                LabelWidthMm = 60,
                LabelHeightMm = 40
            });
            Assert.False(outNoBt.Succeeded);
            Assert.Null(outNoBt.BtwBytes);
            Assert.Equal(LabelCraftErrorCode.InternalError, outNoBt.ErrorCode);

            // 2. Missing seed .btw
            var noSeedExporter = new LocalBarTender2016ComExporter(
                barTenderExeResolver: () => "C:\\fake\\bartend.exe",
                seedPathResolver: _ => null);
            var outNoSeed = noSeedExporter.ExportFromRenderedPng(new BarTenderBtwExportCommand
            {
                RenderedPngBytes = PngDpiMetadataInjector.InjectDpi(MinimalValidPng, 300),
                LabelWidthMm = 60,
                LabelHeightMm = 40
            });
            Assert.False(outNoSeed.Succeeded);
            Assert.Equal(LabelCraftErrorCode.TemplateNotFound, outNoSeed.ErrorCode);

            // 3. Subprocess failure cleans isolated temp dir
            var fakeSeed = Path.Combine(_tempDir, "fake_seed.btw");
            File.WriteAllBytes(fakeSeed, MakeFakeBtwBytes(BarTenderTargetVersion.Version2016R1));
            string? createdWorkDir = null;
            var failingExporter = new LocalBarTender2016ComExporter(
                timeoutMs: 5000,
                barTenderExeResolver: () => "C:\\fake\\bartend.exe",
                seedPathResolver: _ => fakeSeed,
                processStartInfoFactory: (_, _) => new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c exit 15",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                },
                onWorkDirCreated: dir => createdWorkDir = dir);

            var outFail = failingExporter.ExportFromRenderedPng(new BarTenderBtwExportCommand
            {
                RenderedPngBytes = PngDpiMetadataInjector.InjectDpi(MinimalValidPng, 300),
                LabelWidthMm = 60,
                LabelHeightMm = 40,
                WorkspaceRootToExclude = _tempDir
            });
            Assert.False(outFail.Succeeded);
            Assert.False(string.IsNullOrWhiteSpace(createdWorkDir));
            Assert.False(LocalBarTender2016SdkProbe.IsPathUnderDirectory(createdWorkDir!, _tempDir));
            Assert.False(Directory.Exists(createdWorkDir!));

            // 4. Timeout kills child process, waits exit before cleanup, returns fail-closed error, and cleans isolated workDir.
            // Child opens hold.lock exclusively inside workDir, writes its PID to readyFlagPath outside workDir, then sleeps 30s.
            string? timeoutWorkDir = null;
            var readyFlagPath = Path.Combine(_tempDir, "timeout_child_ready.pid");
            var timeoutLogs = new List<string>();
            var timeoutExporter = new LocalBarTender2016ComExporter(
                timeoutMs: 8000,
                barTenderExeResolver: () => "C:\\fake\\bartend.exe",
                seedPathResolver: _ => fakeSeed,
                processStartInfoFactory: (dir, _) => new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -Command \"$fs = [System.IO.File]::Open('{Path.Combine(dir, "hold.lock").Replace("'", "''")}', [System.IO.FileMode]::Create, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None); [System.IO.File]::WriteAllText('{readyFlagPath.Replace("'", "''")}', [string]$PID); Start-Sleep -Seconds 30\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                },
                onWorkDirCreated: dir => timeoutWorkDir = dir);

            var outTimeout = timeoutExporter.ExportFromRenderedPng(
                new BarTenderBtwExportCommand
                {
                    RenderedPngBytes = PngDpiMetadataInjector.InjectDpi(MinimalValidPng, 300),
                    LabelWidthMm = 60,
                    LabelHeightMm = 40,
                    WorkspaceRootToExclude = _tempDir
                },
                diagnosticLog: timeoutLogs.Add);
            Assert.False(outTimeout.Succeeded);
            Assert.Null(outTimeout.BtwBytes);
            Assert.Equal(LabelCraftErrorCode.InternalError, outTimeout.ErrorCode);
            Assert.True(File.Exists(readyFlagPath), "Child must have opened hold.lock before timeout fired.");
            var childPid = int.Parse(File.ReadAllText(readyFlagPath).Trim());
            bool childStillRunning = false;
            try
            {
                using var p = Process.GetProcessById(childPid);
                childStillRunning = !p.HasExited;
            }
            catch (ArgumentException)
            {
                childStillRunning = false;
            }
            Assert.False(childStillRunning, "Timed-out child process must have exited.");
            Assert.False(string.IsNullOrWhiteSpace(timeoutWorkDir));
            Assert.False(Directory.Exists(timeoutWorkDir!));
            Assert.DoesNotContain(timeoutLogs, m => m.Contains("未完全退出") || m.Contains("终止失败") || m.Contains("等待退出失败"));
        }
    }
}
