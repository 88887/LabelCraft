using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class BarcodeP2SchemaAndValidationTests
    {
        private static PrinterMediaInfo DefaultPrinter() => new PrinterMediaInfo
        {
            PrinterName = "TestPrinter",
            IsAvailable = true,
            DpiX = 203,
            DpiY = 203
        };

        private static LabelTemplate CreateBaseBarcodeTemplate(BarcodeElement barcode) => new LabelTemplate
        {
            Name = "BarcodeP2Test",
            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
            Elements = new List<LabelElement> { barcode }
        };

        [Fact]
        public async Task TC_BC_19_SchemaVersion_OnDemandV5_DefaultOmitted_AndV6Rejected()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_BC19_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var repo = new AlblTemplateRepository();

                // 1. Baseline v1 barcode (no P1/P2 features) stays v1 and omits all P2 fields in JSON
                var v1Path = Path.Combine(dir, "v1.albl");
                var v1Loaded = new LoadedTemplate
                {
                    Template = CreateBaseBarcodeTemplate(new BarcodeElement
                    {
                        Id = "bc1",
                        XMm = 5, YMm = 5, WidthMm = 50, HeightMm = 15,
                        Symbology = BarcodeSymbology.Code128,
                        Segments = new List<DataSegment> { DataSegment.Fixed("ABC123") }
                    })
                };
                v1Loaded.RuntimeState.LastManualValues["k1"] = "preserved";
                var ct = TestContext.Current.CancellationToken;
                await repo.SaveTemplateAsync(v1Path, v1Loaded, ct: ct);

                var v1Reopened = await repo.LoadAsync(v1Path, ct);
                Assert.Equal(1, v1Reopened.Manifest.SchemaVersion);
                Assert.Equal(1, v1Reopened.Template.SchemaVersion);
                Assert.Equal("preserved", v1Reopened.RuntimeState.LastManualValues["k1"]);

                var v1Json = ReadZipEntry(v1Path, AlblTemplateRepository.TemplateEntryName);
                Assert.DoesNotContain("invertColors", v1Json);
                Assert.DoesNotContain("barWidthReductionDots", v1Json);
                Assert.DoesNotContain("borderEnabled", v1Json);
                Assert.DoesNotContain("borderWidthMm", v1Json);
                Assert.DoesNotContain("borderDashStyle", v1Json);
                Assert.DoesNotContain("borderCornerRadiusMm", v1Json);
                Assert.DoesNotContain("borderPaddingMm", v1Json);
                Assert.DoesNotContain("printMethod", v1Json);
                Assert.DoesNotContain("hriVisible", v1Json);

                // 2. Each T2.8-P2 property individually triggers v5 (including non-default border params while BorderEnabled == false)
                var p2Cases = new Action<BarcodeElement>[]
                {
                    bc => bc.InvertColors = true,
                    bc => bc.BarWidthReductionDots = 1,
                    bc => { bc.BorderEnabled = true; bc.BorderWidthMm = 0.3; },
                    bc => bc.BorderWidthMm = 0.4, // BorderEnabled remains false
                    bc => bc.BorderDashStyle = ShapeDashStyle.Dash,
                    bc => bc.BorderCornerRadiusMm = 1.0,
                    bc => bc.BorderPaddingMm = 1.5,
                    bc => bc.PrintMethod = BarcodePrintMethod.Native,
                    bc => bc.Segments[0].HriVisible = false
                };

                for (var i = 0; i < p2Cases.Length; i++)
                {
                    var bc = new BarcodeElement
                    {
                        Id = $"bc_p2_{i}",
                        XMm = 5, YMm = 5, WidthMm = 50, HeightMm = 15,
                        Symbology = BarcodeSymbology.Code128,
                        Segments = new List<DataSegment> { DataSegment.Fixed("ABC123") }
                    };
                    p2Cases[i](bc);
                    Assert.True(bc.UsesBarcodeP2Features, $"Case {i} should trigger UsesBarcodeP2Features");

                    var tpl = CreateBaseBarcodeTemplate(bc);
                    Assert.Equal(5, TemplateManifest.ComputeRequiredSchemaVersion(tpl));

                    var path = Path.Combine(dir, $"p2_{i}.albl");
                    await repo.SaveTemplateAsync(path, new LoadedTemplate { Template = tpl }, ct: ct);
                    var reloaded = await repo.LoadAsync(path, ct);
                    Assert.Equal(5, reloaded.Manifest.SchemaVersion);
                    Assert.Equal(5, reloaded.Template.SchemaVersion);
                }

                // 3. Round-trip preservation of all 5 P2 capabilities + T2.7-P2 mixed + RuntimeState
                var fullBc = new BarcodeElement
                {
                    Id = "bc_full",
                    XMm = 5, YMm = 5, WidthMm = 55, HeightMm = 20,
                    Symbology = BarcodeSymbology.Code128,
                    InvertColors = true,
                    BarWidthReductionDots = 2,
                    BorderEnabled = true,
                    BorderWidthMm = 0.4,
                    BorderDashStyle = ShapeDashStyle.DashDot,
                    BorderCornerRadiusMm = 1.5,
                    BorderPaddingMm = 1.2,
                    PrintMethod = BarcodePrintMethod.Native,
                    Segments = new List<DataSegment>
                    {
                        new DataSegment { Value = "LOT-", HriVisible = false },
                        new DataSegment { Value = "9988", HriVisible = true }
                    }
                };
                var mixedPath = Path.Combine(dir, "mixed_v5.albl");
                var mixedLoaded = new LoadedTemplate { Template = CreateBaseBarcodeTemplate(fullBc) };
                mixedLoaded.RuntimeState.LastManualValues["f_test"] = "val123";
                await repo.SaveTemplateAsync(mixedPath, mixedLoaded, ct: ct);

                var mixedReopened = await repo.LoadAsync(mixedPath, ct);
                Assert.Equal(5, mixedReopened.Manifest.SchemaVersion);
                Assert.Equal(5, mixedReopened.Template.SchemaVersion);
                var reopenedBc = Assert.IsType<BarcodeElement>(mixedReopened.Template.Elements[0]);
                Assert.True(reopenedBc.InvertColors);
                Assert.Equal(2, reopenedBc.BarWidthReductionDots);
                Assert.True(reopenedBc.BorderEnabled);
                Assert.Equal(0.4, reopenedBc.BorderWidthMm, 3);
                Assert.Equal(ShapeDashStyle.DashDot, reopenedBc.BorderDashStyle);
                Assert.Equal(1.5, reopenedBc.BorderCornerRadiusMm, 3);
                Assert.Equal(1.2, reopenedBc.BorderPaddingMm, 3);
                Assert.Equal(BarcodePrintMethod.Native, reopenedBc.PrintMethod);
                Assert.False(reopenedBc.Segments[0].HriVisible);
                Assert.True(reopenedBc.Segments[1].HriVisible);
                Assert.Equal("val123", mixedReopened.RuntimeState.LastManualValues["f_test"]);

                // 4. DataSegment.Clone preserves HriVisible
                var clonedHidden = reopenedBc.Segments[0].Clone();
                Assert.False(clonedHidden.HriVisible);
                var clonedVisible = reopenedBc.Segments[1].Clone();
                Assert.True(clonedVisible.HriVisible);

                // 5. future schema version (MaxSupportedSchemaVersion + 1) rejected fail-closed
                var unsupportedVersion = TemplateManifest.MaxSupportedSchemaVersion + 1;
                var futurePath = Path.Combine(dir, $"v{unsupportedVersion}.albl");
                File.Copy(mixedPath, futurePath, overwrite: true);
                RewriteZipEntry(futurePath, AlblTemplateRepository.ManifestEntryName, s => s.Replace("\"schemaVersion\": 5", $"\"schemaVersion\": {unsupportedVersion}"));
                RewriteZipEntry(futurePath, AlblTemplateRepository.TemplateEntryName, s => s.Replace("\"schemaVersion\": 5", $"\"schemaVersion\": {unsupportedVersion}"));
                var ex = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(futurePath, ct));
                Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, ex.ErrorCode);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_BC_16_17_LabelValidator_RejectsInvalidBwrAndBorderParameters()
        {
            var validator = new LabelValidator();

            // Negative BWR
            var negBwr = CreateBaseBarcodeTemplate(new BarcodeElement
            {
                Id = "bc_neg_bwr", WidthMm = 40, HeightMm = 15,
                Symbology = BarcodeSymbology.Code128,
                BarWidthReductionDots = -1,
                Segments = new List<DataSegment> { DataSegment.Fixed("12345") }
            });
            var resNeg = validator.ValidateBeforeExpand(negBwr, DefaultPrinter(), new Dictionary<string, string>());
            Assert.Contains(resNeg.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "bc_neg_bwr");

            // 2D symbologies with BWR > 0 must be rejected (QR, DataMatrix, Gs1DataMatrix, PDF417)
            foreach (var sym2d in new[] { BarcodeSymbology.QrCode, BarcodeSymbology.DataMatrix, BarcodeSymbology.Gs1DataMatrix, BarcodeSymbology.Pdf417 })
            {
                var tpl2d = CreateBaseBarcodeTemplate(new BarcodeElement
                {
                    Id = "bc_2d_bwr", WidthMm = 20, HeightMm = 20,
                    Symbology = sym2d,
                    BarWidthReductionDots = 1,
                    Segments = new List<DataSegment> { DataSegment.Fixed("12345") }
                });
                var res2d = validator.ValidateBeforeExpand(tpl2d, DefaultPrinter(), new Dictionary<string, string>());
                Assert.Contains(res2d.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "bc_2d_bwr");
            }

            // Border enabled with zero width
            var zeroBorderW = CreateBaseBarcodeTemplate(new BarcodeElement
            {
                Id = "bc_zero_bw", WidthMm = 40, HeightMm = 15,
                Symbology = BarcodeSymbology.Code128,
                BorderEnabled = true,
                BorderWidthMm = 0,
                Segments = new List<DataSegment> { DataSegment.Fixed("12345") }
            });
            var resZeroBw = validator.ValidateBeforeExpand(zeroBorderW, DefaultPrinter(), new Dictionary<string, string>());
            Assert.Contains(resZeroBw.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "bc_zero_bw");

            // Oversized corner radius (> min(W, H) / 2)
            var overRadius = CreateBaseBarcodeTemplate(new BarcodeElement
            {
                Id = "bc_over_rad", WidthMm = 40, HeightMm = 10,
                Symbology = BarcodeSymbology.Code128,
                BorderEnabled = true,
                BorderWidthMm = 0.3,
                BorderCornerRadiusMm = 5.5, // > 10/2 = 5.0
                Segments = new List<DataSegment> { DataSegment.Fixed("12345") }
            });
            var resRad = validator.ValidateBeforeExpand(overRadius, DefaultPrinter(), new Dictionary<string, string>());
            Assert.Contains(resRad.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "bc_over_rad");

            // Negative padding & NaN width & invalid enum
            var badEnums = CreateBaseBarcodeTemplate(new BarcodeElement
            {
                Id = "bc_bad_enum", WidthMm = 40, HeightMm = 15,
                Symbology = BarcodeSymbology.Code128,
                BorderPaddingMm = -0.5,
                BorderWidthMm = double.NaN,
                BorderDashStyle = (ShapeDashStyle)99,
                PrintMethod = (BarcodePrintMethod)42,
                Segments = new List<DataSegment> { DataSegment.Fixed("12345") }
            });
            var resBad = validator.ValidateBeforeExpand(badEnums, DefaultPrinter(), new Dictionary<string, string>());
            Assert.True(resBad.Issues.Count >= 4);
            Assert.All(resBad.Issues, i => Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, i.ErrorCode));
        }

        [Fact]
        public void TC_BC_13_BatchDataExpander_PreservesPerSegmentValuesWithoutAlteringEncodedPayload()
        {
            var bc = new BarcodeElement
            {
                Id = "bc_seg", WidthMm = 50, HeightMm = 15,
                Symbology = BarcodeSymbology.Code128,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "PRE-", HriVisible = false },
                    new DataSegment { Value = "", HriVisible = true },
                    new DataSegment { Value = "BODY", HriVisible = true },
                    new DataSegment { Value = "-END", HriVisible = false }
                }
            };
            var tpl = CreateBaseBarcodeTemplate(bc);
            var expander = new BatchDataExpander();
            var expanded = expander.Expand(tpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, SystemClock.Instance).Single();

            Assert.Equal("PRE-BODY-END", expanded.ElementValues["bc_seg"]);
            Assert.True(expanded.ElementSegmentValues.TryGetValue("bc_seg", out var segs));
            Assert.Equal(new[] { "PRE-", "", "BODY", "-END" }, segs);
        }

        private static string ReadZipEntry(string zipPath, string entryName)
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var entry = archive.GetEntry(entryName)!;
            using var sr = new StreamReader(entry.Open());
            return sr.ReadToEnd();
        }

        private static void RewriteZipEntry(string zipPath, string entryName, Func<string, string> transform)
        {
            using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Update);
            var entry = archive.GetEntry(entryName)!;
            string content;
            using (var sr = new StreamReader(entry.Open()))
            {
                content = sr.ReadToEnd();
            }
            entry.Delete();
            var newEntry = archive.CreateEntry(entryName);
            using var sw = new StreamWriter(newEntry.Open());
            sw.Write(transform(content));
        }
    }
}
