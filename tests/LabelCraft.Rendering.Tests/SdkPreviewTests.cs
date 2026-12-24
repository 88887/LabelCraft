#pragma warning disable xUnit1051
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using LabelCraft.Sdk;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public sealed class SdkPreviewTests
    {
        private sealed class FixedClock : IClock
        {
            public FixedClock(DateTime now) => Now = now;
            public DateTime Now { get; }
        }

        private sealed class FakePrintBackend : IPrintBackend
        {
            public string BackendName => "FakePreviewConcurrencyBackend";

            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new PrinterMediaInfo
            {
                PrinterName = printerName,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = 80.0,
                PaperHeightMm = 50.0
            };

            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new PrinterStatusInfo
            {
                PrinterName = printerName,
                IsOnline = true,
                StatusText = "就绪"
            };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = true,
                    ErrorCode = LabelCraftErrorCode.None,
                    RowsSubmitted = job.Rows.Count
                });
            }
        }

        [Fact]
        public async Task TC_SDK_13_RenderPreview_Defaults_CaseInsensitive_DefaultValuePriority_LegacyFallback_And_1bpp()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var path = Path.Combine(dir, "preview-sample.albl");
                var loaded = CreatePreviewTemplate();
                await repo.SaveTemplateAsync(path, loaded);

                // No printer backend needed for preview (default LabelCraftClient)
                using var client = new LabelCraftClient(
                    repository: repo,
                    clock: new FixedClock(new DateTime(2026, 12, 15, 10, 30, 0)));

                // 1) Default preview without FieldValues:
                // - f_def has DefaultValue="DEF_VAL" & LastManualValues="OLD_DEF" -> must use DEF_VAL (REQ-SDK-03)
                // - f_legacy has DefaultValue=null & LastManualValues="LEGACY_OLD" -> must fallback to LEGACY_OLD
                // - f_sn has LastUsedNumber=42 -> must resolve "SN-0042" without incrementing
                var defaultRes = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = path
                });

                Assert.True(defaultRes.Succeeded, defaultRes.ErrorMessage);
                Assert.Equal(LabelCraftErrorCode.None, defaultRes.ErrorCode);
                Assert.NotNull(defaultRes.PngBytes);
                Assert.True(defaultRes.PngBytes!.Length > 0);
                Assert.Equal(SkiaLabelRenderer.MmToDots(80, 203), defaultRes.WidthPx);
                Assert.Equal(SkiaLabelRenderer.MmToDots(50, 203), defaultRes.HeightPx);
                Assert.Equal("DEF_VAL", defaultRes.ResolvedFieldValues["f_def"]);
                Assert.Equal("LEGACY_OLD", defaultRes.ResolvedFieldValues["f_legacy"]);
                Assert.Equal("20261215", defaultRes.ResolvedFieldValues["f_date"]);
                Assert.Equal("SN-0042", defaultRes.ResolvedFieldValues["f_sn"]);

                using (var decoded = SKBitmap.Decode(defaultRes.PngBytes))
                {
                    Assert.NotNull(decoded);
                    Assert.Equal(defaultRes.WidthPx, decoded!.Width);
                    Assert.Equal(defaultRes.HeightPx, decoded.Height);
                }

                // 2) Case-insensitive explicit FieldValues + same SdkFieldName multi-field + Use1bpp=true
                var explicitRes = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = path,
                    Dpi = 300,
                    Use1bpp = true,
                    FieldValues = new Dictionary<string, string>
                    {
                        ["defcode"] = "OVR_VAL",
                        ["lot"] = "LOT12345"
                    }
                });

                Assert.True(explicitRes.Succeeded, explicitRes.ErrorMessage);
                Assert.Equal(SkiaLabelRenderer.MmToDots(80, 300), explicitRes.WidthPx);
                Assert.Equal(SkiaLabelRenderer.MmToDots(50, 300), explicitRes.HeightPx);
                Assert.Equal("OVR_VAL", explicitRes.ResolvedFieldValues["f_def"]);
                Assert.Equal("LOT12345", explicitRes.ResolvedFieldValues["f_lot1"]);
                Assert.Equal("LOT12345", explicitRes.ResolvedFieldValues["f_lot2"]);
                Assert.Equal("SN-0042", explicitRes.ResolvedFieldValues["f_sn"]);

                using (var decoded1bpp = SKBitmap.Decode(explicitRes.PngBytes))
                {
                    Assert.NotNull(decoded1bpp);
                    Assert.Equal(explicitRes.WidthPx, decoded1bpp!.Width);
                    Assert.Equal(explicitRes.HeightPx, decoded1bpp.Height);
                    AssertPureBlackAndWhite(decoded1bpp);
                }
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Fact]
        public async Task TC_SDK_14_ThumbnailScaling_Boundaries_NeverUpscale_And_1bppRemainsPureBW()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var path = Path.Combine(dir, "thumb.albl");
                await repo.SaveTemplateAsync(path, CreatePreviewTemplate());

                using var client = new LabelCraftClient(
                    repository: repo,
                    clock: new FixedClock(new DateTime(2026, 12, 15, 10, 30, 0)));

                var srcW = SkiaLabelRenderer.MmToDots(80, 203); // 639
                var srcH = SkiaLabelRenderer.MmToDots(50, 203); // 400

                // 1) Width-only constraint (non-integer ratio)
                var wOnly = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = path,
                    MaxWidthPx = 200
                });
                Assert.True(wOnly.Succeeded, wOnly.ErrorMessage);
                var expectedScaleW = 200.0 / srcW;
                Assert.Equal(Math.Max(1, (int)Math.Floor(srcW * expectedScaleW)), wOnly.WidthPx);
                Assert.Equal(Math.Max(1, (int)Math.Floor(srcH * expectedScaleW)), wOnly.HeightPx);
                Assert.True(wOnly.WidthPx <= 200);
                AssertDecodedSizeMatches(wOnly);

                // 2) Height-only constraint
                var hOnly = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = path,
                    MaxHeightPx = 123
                });
                Assert.True(hOnly.Succeeded, hOnly.ErrorMessage);
                var expectedScaleH = 123.0 / srcH;
                Assert.Equal(Math.Max(1, (int)Math.Floor(srcW * expectedScaleH)), hOnly.WidthPx);
                Assert.Equal(Math.Max(1, (int)Math.Floor(srcH * expectedScaleH)), hOnly.HeightPx);
                Assert.True(hOnly.HeightPx <= 123);
                AssertDecodedSizeMatches(hOnly);

                // 3) Both constraints -> min ratio wins, and 1bpp remains pure B&W
                var both1bpp = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = path,
                    MaxWidthPx = 300,
                    MaxHeightPx = 100,
                    Use1bpp = true
                });
                Assert.True(both1bpp.Succeeded, both1bpp.ErrorMessage);
                var expectedScaleBoth = Math.Min(300.0 / srcW, 100.0 / srcH);
                Assert.Equal(Math.Max(1, (int)Math.Floor(srcW * expectedScaleBoth)), both1bpp.WidthPx);
                Assert.Equal(Math.Max(1, (int)Math.Floor(srcH * expectedScaleBoth)), both1bpp.HeightPx);
                Assert.True(both1bpp.WidthPx <= 300 && both1bpp.HeightPx <= 100);
                using (var bmp = SKBitmap.Decode(both1bpp.PngBytes))
                {
                    Assert.NotNull(bmp);
                    Assert.Equal(both1bpp.WidthPx, bmp!.Width);
                    Assert.Equal(both1bpp.HeightPx, bmp.Height);
                    AssertPureBlackAndWhite(bmp);
                }

                // 4) Extremely narrow boundary -> >= 1 px, never exceeds boundary
                var tiny = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = path,
                    MaxWidthPx = 1
                });
                Assert.True(tiny.Succeeded, tiny.ErrorMessage);
                Assert.Equal(1, tiny.WidthPx);
                Assert.Equal(1, tiny.HeightPx);
                AssertDecodedSizeMatches(tiny);

                // 5) Exact match -> no resize
                var exact = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = path,
                    MaxWidthPx = srcW,
                    MaxHeightPx = srcH
                });
                Assert.True(exact.Succeeded, exact.ErrorMessage);
                Assert.Equal(srcW, exact.WidthPx);
                Assert.Equal(srcH, exact.HeightPx);

                // 6) Larger bounds than source -> never upscale
                var noUpscale = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = path,
                    MaxWidthPx = srcW * 3,
                    MaxHeightPx = srcH * 3
                });
                Assert.True(noUpscale.Succeeded, noUpscale.ErrorMessage);
                Assert.Equal(srcW, noUpscale.WidthPx);
                Assert.Equal(srcH, noUpscale.HeightPx);
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Fact]
        public async Task TC_SDK_15_StrictVsNonStrictValidation_And_HardErrors()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                using var client = new LabelCraftClient(
                    repository: repo,
                    clock: new FixedClock(new DateTime(2026, 12, 15, 10, 30, 0)));

                // A) Invalid arguments -> INVALID_ARGUMENT in both modes
                foreach (var strict in new[] { true, false })
                {
                    var rNull = await client.RenderPreviewAsync(null!);
                    AssertHardFailure(rNull, LabelCraftErrorCode.InvalidArgument);

                    var rEmptyPath = await client.RenderPreviewAsync(new SdkPreviewRequest
                    {
                        TemplatePath = "   ",
                        StrictValidation = strict
                    });
                    AssertHardFailure(rEmptyPath, LabelCraftErrorCode.InvalidArgument);

                    var rBadDpi = await client.RenderPreviewAsync(new SdkPreviewRequest
                    {
                        TemplatePath = Path.Combine(dir, "any.albl"),
                        Dpi = 0,
                        StrictValidation = strict
                    });
                    AssertHardFailure(rBadDpi, LabelCraftErrorCode.InvalidArgument);

                    var rBadW = await client.RenderPreviewAsync(new SdkPreviewRequest
                    {
                        TemplatePath = Path.Combine(dir, "any.albl"),
                        MaxWidthPx = -10,
                        StrictValidation = strict
                    });
                    AssertHardFailure(rBadW, LabelCraftErrorCode.InvalidArgument);

                    var rBadH = await client.RenderPreviewAsync(new SdkPreviewRequest
                    {
                        TemplatePath = Path.Combine(dir, "any.albl"),
                        MaxHeightPx = 0,
                        StrictValidation = strict
                    });
                    AssertHardFailure(rBadH, LabelCraftErrorCode.InvalidArgument);
                }

                // B) Missing / Corrupted / High-version template -> hard errors, no sensitive path leaked
                var missingPath = Path.Combine(dir, "does-not-exist-secret.albl");
                var rMissing = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = missingPath,
                    StrictValidation = false
                });
                AssertHardFailure(rMissing, LabelCraftErrorCode.TemplateNotFound);
                Assert.DoesNotContain(dir, rMissing.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);

                var corruptedPath = Path.Combine(dir, "corrupted.albl");
                File.WriteAllText(corruptedPath, "not a zip archive");
                var rCorrupt = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = corruptedPath,
                    StrictValidation = false
                });
                AssertHardFailure(rCorrupt, LabelCraftErrorCode.TemplateCorrupted);

                var highVerPath = Path.Combine(dir, "high-ver.albl");
                var validTpl = CreatePreviewTemplate();
                await repo.SaveTemplateAsync(highVerPath, validTpl);
                RewriteManifestSchemaVersion(highVerPath, 99);
                var rHighVer = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = highVerPath,
                    StrictValidation = false
                });
                AssertHardFailure(rHighVer, LabelCraftErrorCode.TemplateVersionUnsupported);

                // C) Renderable issues: required empty (text-bound) + text overflow + barcode too small
                var renderablePath = Path.Combine(dir, "renderable-issues.albl");
                var renderableTpl = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "RenderableIssues",
                        Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30, Columns = 1 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField
                            {
                                Id = "f_req",
                                DisplayName = "工单号",
                                SourceType = FieldSourceType.ManualInput,
                                SdkFieldName = "OrderNo",
                                IsRequired = true
                            }
                        },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_req_text",
                                XMm = 2, YMm = 2, WidthMm = 20, HeightMm = 6,
                                FontFamily = "Arial", FontSizePt = 9,
                                Segments = new List<DataSegment> { DataSegment.Field("f_req") }
                            },
                            new TextElement
                            {
                                Id = "el_overflow",
                                XMm = 2, YMm = 10, WidthMm = 10, HeightMm = 4,
                                FontFamily = "Arial", FontSizePt = 14, WordWrap = false,
                                Segments = new List<DataSegment> { DataSegment.Fixed("VERY_LONG_OVERFLOW_TEXT_1234567890") }
                            },
                            new BarcodeElement
                            {
                                Id = "el_bc_small",
                                XMm = 2, YMm = 16, WidthMm = 15, HeightMm = 10,
                                Symbology = BarcodeSymbology.Code128,
                                XDimensionMm = 0.05, // Too small at 203 DPI
                                ShowHumanReadableText = false,
                                Segments = new List<DataSegment> { DataSegment.Fixed("ABC1234567890") }
                            }
                        }
                    }
                };
                await repo.SaveTemplateAsync(renderablePath, renderableTpl);

                // Strict -> fails without image
                var rStrict = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = renderablePath,
                    StrictValidation = true
                });
                AssertHardFailure(rStrict, LabelCraftErrorCode.FieldRequiredEmpty);

                // Non-strict -> succeeds with PNG and records FieldRequiredEmpty, TextOverflow, BarcodeTooSmall
                var rRelaxed = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = renderablePath,
                    StrictValidation = false
                });
                Assert.True(rRelaxed.Succeeded, rRelaxed.ErrorMessage);
                Assert.Equal(LabelCraftErrorCode.None, rRelaxed.ErrorCode);
                Assert.NotNull(rRelaxed.PngBytes);
                AssertDecodedSizeMatches(rRelaxed);
                Assert.Contains(rRelaxed.ValidationErrors, e => e.ErrorCode == LabelCraftErrorCode.FieldRequiredEmpty);
                Assert.Contains(rRelaxed.ValidationErrors, e => e.ErrorCode == LabelCraftErrorCode.TextOverflow && e.ElementId == "el_overflow");
                Assert.Contains(rRelaxed.ValidationErrors, e => e.ErrorCode == LabelCraftErrorCode.BarcodeTooSmall && e.ElementId == "el_bc_small");

                // D) Unknown / duplicate-case SDK fields -> hard error even when StrictValidation=false
                var rUnknown = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = renderablePath,
                    StrictValidation = false,
                    FieldValues = new Dictionary<string, string> { ["NoSuchField"] = "X" }
                });
                AssertHardFailure(rUnknown, LabelCraftErrorCode.SdkFieldUnknown);

                var rDup = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = renderablePath,
                    StrictValidation = false,
                    FieldValues = new Dictionary<string, string>
                    {
                        ["OrderNo"] = "1",
                        ["orderno"] = "2"
                    }
                });
                AssertHardFailure(rDup, LabelCraftErrorCode.SdkFieldDuplicateCase);

                // E) Missing font -> hard error even when StrictValidation=false
                var missingFontPath = Path.Combine(dir, "missing-font.albl");
                var missingFontTpl = CreatePreviewTemplate();
                ((TextElement)missingFontTpl.Template.Elements[0]).FontFamily = "NonExistentFont_LabelCraft_XYZ_9999";
                await repo.SaveTemplateAsync(missingFontPath, missingFontTpl);
                var rFont = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = missingFontPath,
                    StrictValidation = false
                });
                AssertHardFailure(rFont, LabelCraftErrorCode.FontMissing);

                // F) Unrenderable barcode data (EAN-13 non-digits) -> hard error even when StrictValidation=false
                var badBarcodePath = Path.Combine(dir, "bad-barcode.albl");
                var badBarcodeTpl = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "BadBarcode",
                        Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30, Columns = 1 },
                        Elements = new List<LabelElement>
                        {
                            new BarcodeElement
                            {
                                Id = "el_ean_bad",
                                XMm = 4, YMm = 4, WidthMm = 50, HeightMm = 20,
                                Symbology = BarcodeSymbology.Ean13,
                                Segments = new List<DataSegment> { DataSegment.Fixed("NOT_DIGITS_EAN") }
                            }
                        }
                    }
                };
                await repo.SaveTemplateAsync(badBarcodePath, badBarcodeTpl);
                var rBadBc = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = badBarcodePath,
                    StrictValidation = false
                });
                AssertHardFailure(rBadBc, LabelCraftErrorCode.BarcodeDataInvalid);
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Fact]
        public async Task TC_SDK_16_ReadOnly_Concurrency_Cancellation_And_Disposed()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var path = Path.Combine(dir, "readonly-concurrency.albl");
                await repo.SaveTemplateAsync(path, CreatePreviewTemplate());

                var beforeHash = ComputeFileSha256(path);

                var backend = new FakePrintBackend();
                using var client = new LabelCraftClient(
                    repository: repo,
                    backend: backend,
                    clock: new FixedClock(new DateTime(2026, 12, 15, 10, 30, 0)));

                // Concurrent preview + print calls on the same template
                var tasks = new List<Task>();
                for (var i = 0; i < 6; i++)
                {
                    var idx = i;
                    tasks.Add(Task.Run(async () =>
                    {
                        var pRes = await client.RenderPreviewAsync(new SdkPreviewRequest
                        {
                            TemplatePath = path,
                            MaxWidthPx = 240,
                            FieldValues = new Dictionary<string, string>
                            {
                                ["DefCode"] = $"CONC_{idx}",
                                ["Lot"] = "LOT88888"
                            }
                        });
                        Assert.True(pRes.Succeeded, pRes.ErrorMessage);
                        Assert.Equal("SN-0042", pRes.ResolvedFieldValues["f_sn"]);
                        AssertDecodedSizeMatches(pRes);
                    }));
                }

                for (var i = 0; i < 3; i++)
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        var prRes = await client.PrintAsync(new SdkPrintRequest
                        {
                            TemplatePath = path,
                            PrinterName = "FAKE_PRINTER",
                            Quantity = 1,
                            FieldValues = new Dictionary<string, string>
                            {
                                ["DefCode"] = "PRT_VAL",
                                ["Lot"] = "LOT99999"
                            }
                        });
                        Assert.True(prRes.Submitted, prRes.ErrorMessage);
                    }));
                }

                await Task.WhenAll(tasks);

                // Template bytes & runtime state & PreviewPng must be completely untouched
                var afterHash = ComputeFileSha256(path);
                Assert.Equal(beforeHash, afterHash);

                var reloaded = await repo.LoadAsync(path);
                Assert.Equal(42, reloaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                Assert.Equal("OLD_DEF", reloaded.RuntimeState.LastManualValues["f_def"]);
                Assert.Equal("LEGACY_OLD", reloaded.RuntimeState.LastManualValues["f_legacy"]);
                Assert.Null(reloaded.PreviewPng);

                // Pre-canceled token -> OperationCanceledException
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => client.RenderPreviewAsync(new SdkPreviewRequest { TemplatePath = path }, cts.Token));

                // Disposed client -> ObjectDisposedException
                client.Dispose();
                await Assert.ThrowsAsync<ObjectDisposedException>(
                    () => client.RenderPreviewAsync(new SdkPreviewRequest { TemplatePath = path }));
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Fact]
        public async Task TC_SDK_15_P1_MissingParentDir_And_ReadOnlyLock_NoDiskSideEffects()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var isolatedLockDir = Path.Combine(dir, "isolated-locks");
                var lockProvider = new CrossProcessTemplateLockProvider(isolatedLockDir);
                using var client = new LabelCraftClient(
                    repository: repo,
                    lockProvider: lockProvider,
                    clock: new FixedClock(new DateTime(2026, 12, 15, 10, 30, 0)));

                // 1) Missing nested directory -> must NOT create directory or .lock, must fail fast with TemplateNotFound
                var missingSubDir = Path.Combine(dir, "never_created_subdir");
                var missingPath = Path.Combine(missingSubDir, "missing.albl");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var rMissing = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = missingPath,
                    StrictValidation = false
                });
                sw.Stop();
                AssertHardFailure(rMissing, LabelCraftErrorCode.TemplateNotFound);
                Assert.False(Directory.Exists(missingSubDir), "Read-only preview must not create missing parent directories.");
                Assert.False(File.Exists(missingPath + ".lock"), "Read-only preview must not create sidecar .lock file.");
                Assert.False(Directory.Exists(isolatedLockDir), "Read-only preview must not create lock directory for missing template.");
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Missing path should fail fast, took {sw.Elapsed}.");

                // 2) Existing template + existing lock directory but missing .lock file -> read-only preview must NOT create .lock
                var roPath = Path.Combine(dir, "readonly-lock.albl");
                await repo.SaveTemplateAsync(roPath, CreatePreviewTemplate());
                Directory.CreateDirectory(isolatedLockDir);
                var lockPath = lockProvider.GetLockFilePath(roPath);
                var rNoLockFile = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = roPath
                });
                Assert.True(rNoLockFile.Succeeded, rNoLockFile.ErrorMessage);
                AssertDecodedSizeMatches(rNoLockFile);
                Assert.False(File.Exists(lockPath), "Read-only preview must not create .lock file even when lock directory exists.");
                Assert.False(File.Exists(roPath + ".lock"), "Template directory must not contain sidecar .lock file.");

                // 3) Existing template with read-only .lock file in lock directory -> read-only preview must still succeed
                File.WriteAllText(lockPath, string.Empty);
                File.SetAttributes(lockPath, FileAttributes.ReadOnly);
                try
                {
                    var rRo = await client.RenderPreviewAsync(new SdkPreviewRequest
                    {
                        TemplatePath = roPath
                    });
                    Assert.True(rRo.Succeeded, rRo.ErrorMessage);
                    AssertDecodedSizeMatches(rRo);
                    Assert.False(File.Exists(roPath + ".lock"), "Template directory must not contain sidecar .lock file.");
                }
                finally
                {
                    if (File.Exists(lockPath))
                    {
                        File.SetAttributes(lockPath, FileAttributes.Normal);
                    }
                }
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Fact]
        public async Task TC_SDK_15_P2_P3_EmptyRequiredBarcode_Rc3SubstringLength_And_ExtremeDpi()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                using var client = new LabelCraftClient(
                    repository: repo,
                    clock: new FixedClock(new DateTime(2026, 12, 15, 10, 30, 0)));

                // 1) Required empty field bound to barcode -> non-strict renders placeholder in both color & 1bpp modes
                var reqBcPath = Path.Combine(dir, "req-barcode.albl");
                var reqBcTpl = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "ReqBarcode",
                        Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30, Columns = 1 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField
                            {
                                Id = "f_wo",
                                DisplayName = "工单号",
                                SourceType = FieldSourceType.ManualInput,
                                SdkFieldName = "WorkOrder",
                                IsRequired = true
                            }
                        },
                        Elements = new List<LabelElement>
                        {
                            new BarcodeElement
                            {
                                Id = "el_wo_bc",
                                XMm = 4, YMm = 4, WidthMm = 50, HeightMm = 20,
                                Symbology = BarcodeSymbology.Code128,
                                Segments = new List<DataSegment> { DataSegment.Field("f_wo") }
                            }
                        }
                    }
                };
                await repo.SaveTemplateAsync(reqBcPath, reqBcTpl);

                foreach (var use1bpp in new[] { false, true })
                {
                    var rRelaxedBc = await client.RenderPreviewAsync(new SdkPreviewRequest
                    {
                        TemplatePath = reqBcPath,
                        StrictValidation = false,
                        Use1bpp = use1bpp
                    });
                    Assert.True(rRelaxedBc.Succeeded, rRelaxedBc.ErrorMessage);
                    Assert.Contains(rRelaxedBc.ValidationErrors, e => e.ErrorCode == LabelCraftErrorCode.FieldRequiredEmpty);
                    Assert.Contains(rRelaxedBc.ValidationErrors, e => e.ErrorCode == LabelCraftErrorCode.BarcodeDataInvalid && e.ElementId == "el_wo_bc");
                    AssertDecodedSizeMatches(rRelaxedBc);
                    if (use1bpp)
                    {
                        using var bmp = SKBitmap.Decode(rRelaxedBc.PngBytes);
                        Assert.NotNull(bmp);
                        AssertPureBlackAndWhite(bmp!);
                    }
                }

                // 2) RC3 substring MinLength/MaxLength -> strict fails, non-strict renders with FieldLengthMismatch; DataTypeMismatch remains hard error
                var rc3Path = Path.Combine(dir, "rc3-len.albl");
                var rc3Tpl = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "Rc3Length",
                        Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30, Columns = 1 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField
                            {
                                Id = "f_code",
                                DisplayName = "编码",
                                SourceType = FieldSourceType.ManualInput,
                                SdkFieldName = "Code"
                            }
                        },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_rc3_text",
                                XMm = 4, YMm = 4, WidthMm = 50, HeightMm = 12,
                                FontFamily = "Arial", FontSizePt = 10,
                                Segments = new List<DataSegment>
                                {
                                    new DataSegment
                                    {
                                        IsFieldReference = true,
                                        Value = "f_code",
                                        Transform = new SegmentTransform { MinLength = 6, MaxLength = 8 }
                                    }
                                }
                            }
                        }
                    }
                };
                await repo.SaveTemplateAsync(rc3Path, rc3Tpl);

                var rRc3Strict = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = rc3Path,
                    StrictValidation = true,
                    FieldValues = new Dictionary<string, string> { ["Code"] = "AB" }
                });
                AssertHardFailure(rRc3Strict, LabelCraftErrorCode.FieldLengthMismatch);

                var rRc3Relaxed = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = rc3Path,
                    StrictValidation = false,
                    FieldValues = new Dictionary<string, string> { ["Code"] = "AB" }
                });
                Assert.True(rRc3Relaxed.Succeeded, rRc3Relaxed.ErrorMessage);
                AssertDecodedSizeMatches(rRc3Relaxed);
                Assert.Contains(rRc3Relaxed.ValidationErrors, e => e.ErrorCode == LabelCraftErrorCode.FieldLengthMismatch && e.ElementId == "el_rc3_text");

                // 3) Extreme DPI -> InvalidArgument (not TemplateCorrupted)
                var rExtremeDpi = await client.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = rc3Path,
                    Dpi = int.MaxValue,
                    StrictValidation = false
                });
                AssertHardFailure(rExtremeDpi, LabelCraftErrorCode.InvalidArgument);
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Fact]
        public async Task TC_SDK_16_P4_ExistingPreviewPngPreserved_And_ConcurrentSerialIncrementAttribution()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var path = Path.Combine(dir, "with-embedded-preview.albl");
                var tpl = CreatePreviewTemplate();
                var embeddedPreviewBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02, 0x03 };
                await repo.SaveTemplateAsync(path, tpl, previewPng: embeddedPreviewBytes);
                var hashBefore = ComputeFileSha256(path);

                var lockProvider = new CrossProcessTemplateLockProvider();
                var clock = new FixedClock(new DateTime(2026, 12, 15, 10, 30, 0));
                using var previewClient = new LabelCraftClient(repository: repo, lockProvider: lockProvider, clock: clock);

                // Preview alone must not alter embedded preview.png or template bytes
                var singleRes = await previewClient.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = path,
                    MaxWidthPx = 200
                });
                Assert.True(singleRes.Succeeded, singleRes.ErrorMessage);
                Assert.Equal(hashBefore, ComputeFileSha256(path));

                // Concurrent preview + SerialIncrement PrintPipeline (serial advances by exactly 2 from print only)
                var pipeline = new LabelCraft.Printing.PrintPipeline(
                    repository: repo,
                    lockProvider: lockProvider,
                    backend: new FakePrintBackend(),
                    clock: clock);

                var previewTasks = Enumerable.Range(0, 4).Select(_ => Task.Run(() => previewClient.RenderPreviewAsync(new SdkPreviewRequest
                {
                    TemplatePath = path,
                    MaxWidthPx = 180
                }))).ToList();

                var serialPrintTask = Task.Run(() => pipeline.ExecuteAsync(new LabelCraft.Printing.PrintPipelineRequest
                {
                    TemplatePath = path,
                    PrinterName = "FAKE_PRINTER",
                    PersistManualInputs = false,
                    Plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.SerialIncrement,
                        SerialCount = 2,
                        CopiesPerSerial = 1,
                        ResolvedManualInputs = new Dictionary<string, string>
                        {
                            ["f_def"] = "DEF_VAL",
                            ["f_legacy"] = "LEGACY_OLD"
                        }
                    }
                }));

                var previewResults = await Task.WhenAll(previewTasks);
                var serialPrintResult = await serialPrintTask;
                foreach (var pr in previewResults)
                {
                    Assert.True(pr.Succeeded, pr.ErrorMessage);
                    AssertDecodedSizeMatches(pr);
                }
                Assert.True(serialPrintResult.Submitted, serialPrintResult.ErrorMessage);

                // Serial advanced from 42 -> 44 strictly attributed to PrintPipeline (SerialCount=2), embedded preview untouched
                var reloaded = await repo.LoadAsync(path);
                Assert.Equal(44, reloaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                Assert.Equal(embeddedPreviewBytes, reloaded.PreviewPng);
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        private static LoadedTemplate CreatePreviewTemplate()
        {
            return new LoadedTemplate
            {
                Template = new LabelTemplate
                {
                    Name = "SDK_Preview_Sample",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                    Fields = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "f_def",
                            DisplayName = "默认编码",
                            SourceType = FieldSourceType.ManualInput,
                            SdkFieldName = "DefCode",
                            IsRequired = true,
                            DefaultValue = "DEF_VAL"
                        },
                        new TemplateField
                        {
                            Id = "f_legacy",
                            DisplayName = "旧模板字段",
                            SourceType = FieldSourceType.ManualInput,
                            SdkFieldName = "LegacyCode",
                            IsRequired = true,
                            DefaultValue = null
                        },
                        new TemplateField
                        {
                            Id = "f_lot1",
                            DisplayName = "批次A",
                            SourceType = FieldSourceType.ManualInput,
                            SdkFieldName = "Lot",
                            IsRequired = false
                        },
                        new TemplateField
                        {
                            Id = "f_lot2",
                            DisplayName = "批次B",
                            SourceType = FieldSourceType.ManualInput,
                            SdkFieldName = "Lot",
                            FixedLength = 8
                        },
                        new TemplateField
                        {
                            Id = "f_date",
                            DisplayName = "日期",
                            SourceType = FieldSourceType.CurrentDate,
                            DateTimeFormat = "yyyyMMdd"
                        },
                        new TemplateField
                        {
                            Id = "f_sn",
                            DisplayName = "流水号",
                            SourceType = FieldSourceType.SerialNumber,
                            SerialRule = new SerialRule { Prefix = "SN-", DigitLength = 4, InitialStart = 1 }
                        }
                    },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "el_text",
                            XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 12,
                            FontFamily = "Arial", FontSizePt = 9,
                            Segments = new List<DataSegment>
                            {
                                DataSegment.Field("f_def"),
                                DataSegment.Fixed("-"),
                                DataSegment.Field("f_legacy"),
                                DataSegment.Fixed("-"),
                                DataSegment.Field("f_sn")
                            }
                        },
                        new BarcodeElement
                        {
                            Id = "el_bc",
                            XMm = 4, YMm = 18, WidthMm = 70, HeightMm = 20,
                            Symbology = BarcodeSymbology.Code128,
                            ShowHumanReadableText = false,
                            Segments = new List<DataSegment>
                            {
                                DataSegment.Field("f_def"),
                                DataSegment.Fixed("-"),
                                DataSegment.Field("f_sn")
                            }
                        }
                    }
                },
                RuntimeState = new TemplateRuntimeState
                {
                    LastManualValues = new Dictionary<string, string>
                    {
                        ["f_def"] = "OLD_DEF",
                        ["f_legacy"] = "LEGACY_OLD"
                    },
                    SerialProgressMap = new Dictionary<string, SerialProgress>
                    {
                        ["f_sn"] = new SerialProgress
                        {
                            LastUsedNumber = 42,
                            RulePrefixSnapshot = "SN-",
                            RuleSuffixSnapshot = string.Empty,
                            RuleDigitLengthSnapshot = 4
                        }
                    }
                }
            };
        }

        private static void AssertHardFailure(SdkPreviewResult result, LabelCraftErrorCode expectedCode)
        {
            Assert.False(result.Succeeded);
            Assert.Equal(expectedCode, result.ErrorCode);
            Assert.Null(result.PngBytes);
            Assert.Equal(0, result.WidthPx);
            Assert.Equal(0, result.HeightPx);
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        }

        private static void AssertDecodedSizeMatches(SdkPreviewResult result)
        {
            Assert.NotNull(result.PngBytes);
            using var bmp = SKBitmap.Decode(result.PngBytes);
            Assert.NotNull(bmp);
            Assert.Equal(result.WidthPx, bmp!.Width);
            Assert.Equal(result.HeightPx, bmp.Height);
        }

        private static void AssertPureBlackAndWhite(SKBitmap bitmap)
        {
            var pixels = bitmap.Pixels;
            for (var i = 0; i < pixels.Length; i++)
            {
                var p = pixels[i];
                var isBlack = p.Red == 0 && p.Green == 0 && p.Blue == 0 && p.Alpha == 255;
                var isWhite = p.Red == 255 && p.Green == 255 && p.Blue == 255 && p.Alpha == 255;
                Assert.True(isBlack || isWhite, $"Non-binary pixel at {i}: RGBA=({p.Red},{p.Green},{p.Blue},{p.Alpha})");
            }
        }

        private static void RewriteManifestSchemaVersion(string alblPath, int newSchemaVersion)
        {
            using var zip = System.IO.Compression.ZipFile.Open(alblPath, System.IO.Compression.ZipArchiveMode.Update);
            var entry = zip.GetEntry("manifest.json");
            Assert.NotNull(entry);
            string json;
            using (var reader = new StreamReader(entry!.Open()))
            {
                json = reader.ReadToEnd();
            }

            json = System.Text.RegularExpressions.Regex.Replace(
                json,
                "\"schemaVersion\"\\s*:\\s*\\d+",
                $"\"schemaVersion\": {newSchemaVersion}");

            entry.Delete();
            var newEntry = zip.CreateEntry("manifest.json");
            using var writer = new StreamWriter(newEntry.Open());
            writer.Write(json);
        }

        private static string ComputeFileSha256(string path)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(sha.ComputeHash(fs));
        }

        private static string CreateTempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_SdkPreviewTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void CleanupDir(string dir)
        {
            if (Directory.Exists(dir))
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }
    }
}
