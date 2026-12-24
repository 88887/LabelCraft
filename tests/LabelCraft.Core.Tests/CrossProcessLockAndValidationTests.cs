using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class CrossProcessLockAndValidationTests : IDisposable
    {
        private readonly string _tempRoot;
        private readonly string _lockDir;
        private readonly AlblTemplateRepository _repo = new AlblTemplateRepository();
        private readonly CrossProcessTemplateLockProvider _lockProvider;

        public CrossProcessLockAndValidationTests()
        {
            _tempRoot = Path.Combine(AppContext.BaseDirectory, "test-scratch", "T1_3_7_" + Guid.NewGuid().ToString("N"));
            _lockDir = Path.Combine(_tempRoot, "locks");
            Directory.CreateDirectory(_tempRoot);
            _lockProvider = new CrossProcessTemplateLockProvider(_lockDir);
        }

        public void Dispose()
        {
            if (Directory.Exists(_tempRoot))
            {
                try { Directory.Delete(_tempRoot, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task TC_FILE_04_05_ReadOnlyBlocksAtomicWrite_OriginalHashPreserved()
        {
            var ct = TestContext.Current.CancellationToken;
            var path = Path.Combine(_tempRoot, "ro.albl");
            var loaded = CreateBasicTemplate(100);
            await _repo.SaveTemplateAsync(path, loaded, ct: ct);
            var origHash = ComputeSha256(path);

            File.SetAttributes(path, FileAttributes.ReadOnly);
            try
            {
                var nextState = new TemplateRuntimeState();
                nextState.SerialProgressMap["f_sn"] = new SerialProgress { LastUsedNumber = 105, RuleDigitLengthSnapshot = 4 };
                var ex = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.SaveRuntimeStateAtomicAsync(path, nextState, ct));
                Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, ex.ErrorCode);
                Assert.Equal(origHash, ComputeSha256(path));
            }
            finally
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
        }

        [Fact]
        public async Task TC_FILE_08_ConcurrentLayeredLocks_SerializeSerialUpdatesWithoutCorruption()
        {
            var ct = TestContext.Current.CancellationToken;
            var path = Path.Combine(_tempRoot, "concurrent.albl");
            await _repo.SaveTemplateAsync(path, CreateBasicTemplate(0), ct: ct);

            var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
            {
                using (await _lockProvider.AcquireAsync(path, TimeSpan.FromSeconds(10), ct))
                {
                    var current = await _repo.LoadAsync(path, ct);
                    current.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber += 1;
                    await _repo.SaveRuntimeStateAtomicAsync(path, current.RuntimeState, ct);
                }
            }, ct)).ToArray();

            await Task.WhenAll(tasks);

            var final = await _repo.LoadAsync(path, ct);
            Assert.Equal(8, final.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
            Assert.False(File.Exists(path + ".lock"), "Template directory must remain clean with no sidecar .lock file.");
            var expectedLockPath = _lockProvider.GetLockFilePath(path);
            Assert.True(File.Exists(expectedLockPath), "Lock file must be created in dedicated lock directory.");
            Assert.Equal(_lockDir, Path.GetDirectoryName(expectedLockPath));

            var defaultProvider = new CrossProcessTemplateLockProvider();
            Assert.Equal(CrossProcessTemplateLockProvider.GetDefaultLockDirectory(), defaultProvider.LockDirectory);
        }

        [Fact]
        public async Task TC_FILE_08_BackgroundLockFileContention_BlocksWriterAndFailsClosedOnTimeout()
        {
            var ct = TestContext.Current.CancellationToken;
            var path = Path.Combine(_tempRoot, "contended.albl");
            await _repo.SaveTemplateAsync(path, CreateBasicTemplate(1), ct: ct);

            Directory.CreateDirectory(_lockDir);
            var lockPath = _lockProvider.GetLockFilePath(path);
            using (new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                var ex = await Assert.ThrowsAsync<LabelCraftException>(() =>
                    _lockProvider.AcquireAsync(path, TimeSpan.FromMilliseconds(150), ct));
                Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, ex.ErrorCode);
            }

            Assert.False(File.Exists(path + ".lock"));
        }

        [Fact]
        public async Task TC_FILE_08_ReadOnlyLock_WhenLockDirExistsButLockFileMissing_CreatesNoDiskSideEffects()
        {
            var ct = TestContext.Current.CancellationToken;
            var path = Path.Combine(_tempRoot, "ro-no-lock.albl");
            await _repo.SaveTemplateAsync(path, CreateBasicTemplate(5), ct: ct);

            Directory.CreateDirectory(_lockDir);
            var expectedLockPath = _lockProvider.GetLockFilePath(path);
            Assert.False(File.Exists(expectedLockPath));

            using (await _lockProvider.AcquireReadOnlyAsync(path, TimeSpan.FromSeconds(5), ct))
            {
                Assert.False(File.Exists(expectedLockPath), "Read-only lock must not create .lock even when lock directory already exists.");
                Assert.False(File.Exists(path + ".lock"));
            }

            Assert.False(File.Exists(expectedLockPath));
            Assert.False(File.Exists(path + ".lock"));
        }

        [Fact]
        public void TC_FILE_08_DefaultLockDirectory_MissingLocalAppData_FailsClosed()
        {
            var exEmpty = Assert.Throws<LabelCraftException>(() =>
                CrossProcessTemplateLockProvider.ResolveDefaultLockDirectory(() => string.Empty));
            Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, exEmpty.ErrorCode);

            var exSpace = Assert.Throws<LabelCraftException>(() =>
                CrossProcessTemplateLockProvider.ResolveDefaultLockDirectory(() => "   "));
            Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, exSpace.ErrorCode);
        }

        [Fact]
        public void TC_FILE_08_LockHandleFinalPathVerification_RejectsNullOrRedirectedPath()
        {
            var expected = Path.Combine(_lockDir, "abc123.lock");

            // Case-insensitive exact match is allowed
            CrossProcessTemplateLockProvider.VerifyHandlePathMatchesExpected(expected.ToUpperInvariant(), expected);

            // Missing final path fails closed
            var exNull = Assert.Throws<LabelCraftException>(() =>
                CrossProcessTemplateLockProvider.VerifyHandlePathMatchesExpected(null, expected));
            Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, exNull.ErrorCode);

            // Redirected/replaced final path fails closed
            var redirected = Path.Combine(_tempRoot, "other", "abc123.lock");
            var exMismatch = Assert.Throws<LabelCraftException>(() =>
                CrossProcessTemplateLockProvider.VerifyHandlePathMatchesExpected(redirected, expected));
            Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, exMismatch.ErrorCode);
        }

        [Fact]
        public async Task TC_FILE_09_ExternalOverwrite_DirectlyUsesNewFileProgressWithoutConfirmation()
        {
            var ct = TestContext.Current.CancellationToken;
            var path = Path.Combine(_tempRoot, "external.albl");
            await _repo.SaveTemplateAsync(path, CreateBasicTemplate(100), ct: ct);

            // External replacement file carrying progress 250
            var replacement = Path.Combine(_tempRoot, "replacement.albl");
            await _repo.SaveTemplateAsync(replacement, CreateBasicTemplate(250), ct: ct);
            File.Copy(replacement, path, overwrite: true);

            var reloaded = await _repo.LoadAsync(path, ct);
            var expander = new BatchDataExpander();
            var labels = expander.Expand(
                reloaded.Template,
                reloaded.RuntimeState,
                new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 1, CopiesPerSerial = 1 },
                SystemClock.Instance).ToList();

            Assert.Equal("A-0251", labels[0].FieldValues["f_sn"]);
        }

        [Fact]
        public void T1_4_FixedContentMode_AlsoDetectsUnconfirmedRuleChange()
        {
            var loaded = CreateBasicTemplate(100);
            loaded.Template.Fields.Single(f => f.Id == "f_sn").SerialRule!.Prefix = "B-";

            var expander = new BatchDataExpander();
            var ex = Assert.Throws<LabelCraftException>(() =>
                expander.Expand(
                    loaded.Template,
                    loaded.RuntimeState,
                    new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 },
                    SystemClock.Instance).ToList());
            Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, ex.ErrorCode);
        }

        [Fact]
        public void TC_VAL_02_03_04_15_ValidatorAndDiagnosticLogger()
        {
            var validator = new LabelValidator();
            var template = CreateBasicTemplate(100).Template;

            // TC-VAL-02: invalid printer
            var r1 = validator.ValidateBeforeExpand(template, new PrinterMediaInfo { IsAvailable = false }, new Dictionary<string, string>());
            Assert.Contains(r1.Issues, i => i.ErrorCode == LabelCraftErrorCode.PrinterInvalid);

            // TC-VAL-03 (2026-12-11 Scheme B): unavailable & mismatched driver paper size do NOT block printing
            var r2 = validator.ValidateBeforeExpand(template, new PrinterMediaInfo { IsAvailable = true, PaperSizeAvailable = false }, new Dictionary<string, string>());
            Assert.DoesNotContain(r2.Issues, i => i.ErrorCode == LabelCraftErrorCode.PaperSizeUnavailable);

            var r3 = validator.ValidateBeforeExpand(
                template,
                new PrinterMediaInfo { IsAvailable = true, PaperSizeAvailable = true, PaperWidthMm = 100, PaperHeightMm = 60 },
                new Dictionary<string, string>());
            Assert.DoesNotContain(r3.Issues, i => i.ErrorCode == LabelCraftErrorCode.PaperSizeMismatch);

            // TC-VAL-04: required empty & fixed length mismatch
            var r4 = validator.ValidateBeforeExpand(
                template,
                new PrinterMediaInfo { IsAvailable = true, PaperSizeAvailable = true, PaperWidthMm = 162, PaperHeightMm = 50 },
                new Dictionary<string, string> { ["f_pn"] = "", ["f_lot"] = "12345" });
            Assert.Contains(r4.Issues, i => i.ErrorCode == LabelCraftErrorCode.FieldRequiredEmpty && i.FieldName == "产品编号");
            Assert.Contains(r4.Issues, i => i.ErrorCode == LabelCraftErrorCode.FieldLengthMismatch && i.FieldName == "批次号");

            // TC-VAL-15: rolling diagnostic logger writes structured entry
            var logDir = Path.Combine(_tempRoot, "logs");
            var logger = new FileDiagnosticLogger(logDir);
            logger.LogError("Validator", LabelCraftErrorCode.PaperSizeMismatch.ToString(), "驱动纸张尺寸不一致", new InvalidOperationException("internal"));
            var logFiles = Directory.GetFiles(logDir, "labelcraft-*.log");
            Assert.Single(logFiles);
            var content = File.ReadAllText(logFiles[0]);
            Assert.Contains("PaperSizeMismatch", content);
        }

        [Fact]
        public void TC_UI_19_InvalidDateTimeFormatAndNonPositiveFixedLength_AreRejectedBeforeExpand()
        {
            var tpl = new LabelTemplate
            {
                Name = "InvalidRules",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Fields = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "f_bad_len",
                        DisplayName = "非法定长字段",
                        SourceType = FieldSourceType.ManualInput,
                        FixedLength = 0
                    },
                    new TemplateField
                    {
                        Id = "f_bad_date",
                        DisplayName = "非法日期格式",
                        SourceType = FieldSourceType.CurrentDate,
                        DateTimeFormat = "q"
                    },
                    new TemplateField
                    {
                        Id = "f_bad_time",
                        DisplayName = "非法时间格式",
                        SourceType = FieldSourceType.CurrentTime,
                        DateTimeFormat = "HH'mm"
                    }
                }
            };

            var media = new PrinterMediaInfo
            {
                PrinterName = "Zebra",
                IsAvailable = true,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };

            var validator = new LabelValidator();
            var result = validator.ValidateBeforeExpand(tpl, media, new Dictionary<string, string>());

            Assert.False(result.IsValid);
            Assert.Contains(result.Issues, i => i.FieldName == "非法定长字段");
            Assert.Contains(result.Issues, i => i.FieldName == "非法日期格式");
            Assert.Contains(result.Issues, i => i.FieldName == "非法时间格式");
        }

        [Fact]
        public void TC_UI_20_InvalidSegmentFieldReferenceAndSerialRuleBounds_AreRejectedBeforeExpand()
        {
            var tpl = new LabelTemplate
            {
                Name = "InvalidSegmentAndSerial",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Fields = new List<TemplateField>
                {
                    new TemplateField { Id = "f_pn", DisplayName = "PN", SourceType = FieldSourceType.ManualInput },
                    new TemplateField
                    {
                        Id = "f_bad_sn",
                        DisplayName = "非法流水号",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule { Prefix = "A-", DigitLength = 3, InitialStart = 1000 }
                    }
                },
                Elements = new List<LabelElement>
                {
                    new BarcodeElement
                    {
                        Id = "el_bc_bad_ref",
                        XMm = 4,
                        YMm = 10,
                        WidthMm = 60,
                        HeightMm = 15,
                        Segments = new List<DataSegment> { DataSegment.Field("f_pn"), DataSegment.Fixed("-"), DataSegment.Field("f_missing") }
                    }
                }
            };

            var media = new PrinterMediaInfo
            {
                PrinterName = "Zebra",
                IsAvailable = true,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };

            var validator = new LabelValidator();
            var result = validator.ValidateBeforeExpand(tpl, media, new Dictionary<string, string>());

            Assert.False(result.IsValid);
            Assert.Contains(result.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "el_bc_bad_ref");
            Assert.Contains(result.Issues, i => i.FieldName == "非法流水号");
        }

        private static LoadedTemplate CreateBasicTemplate(long lastSerial)
        {
            return new LoadedTemplate
            {
                Template = new LabelTemplate
                {
                    Name = "Y00001_33",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 2, ColumnGapMm = 2 },
                    Fields = new List<TemplateField>
                    {
                        new TemplateField { Id = "f_pn", DisplayName = "产品编号", SourceType = FieldSourceType.ManualInput, IsRequired = true, SdkFieldName = "PN" },
                        new TemplateField { Id = "f_lot", DisplayName = "批次号", SourceType = FieldSourceType.ManualInput, FixedLength = 8, SdkFieldName = "LOTNO" },
                        new TemplateField
                        {
                            Id = "f_sn",
                            DisplayName = "流水号",
                            SourceType = FieldSourceType.SerialNumber,
                            SerialRule = new SerialRule { Prefix = "A-", DigitLength = 4, InitialStart = 1 }
                        }
                    }
                },
                RuntimeState = new TemplateRuntimeState
                {
                    SerialProgressMap = new Dictionary<string, SerialProgress>
                    {
                        ["f_sn"] = new SerialProgress
                        {
                            LastUsedNumber = lastSerial,
                            RulePrefixSnapshot = "A-",
                            RuleSuffixSnapshot = string.Empty,
                            RuleDigitLengthSnapshot = 4
                        }
                    }
                }
            };
        }

        private static string ComputeSha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(fs));
            }
        }
    }
}
