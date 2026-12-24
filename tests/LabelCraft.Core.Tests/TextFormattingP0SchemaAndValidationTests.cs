using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class TextFormattingP0SchemaAndValidationTests
    {
        [Fact]
        public async Task TC_TXT_01_OnDemandSchemaV10_ZeroDriftForLegacy_AndFourPartVersionGuard()
        {
            // 1. Three-part SemVer version guard (REQ-VER-01: 0.<Schema>.0)
            var snap = AppVersionInfo.GetSnapshot();
            Assert.Equal(TemplateManifest.TypographyV14SchemaVersion, TemplateManifest.MaxSupportedSchemaVersion);
            Assert.Equal(TemplateManifest.MaxSupportedSchemaVersion, snap.TemplateSchemaVersion);
            Assert.Equal($"0.{TemplateManifest.MaxSupportedSchemaVersion}.0", snap.ShortTag);

            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_TXT01_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var repo = new AlblTemplateRepository();

                // 2. Default TextElement does NOT emit P0 properties and stays schemaVersion=1
                var legacyPath = Path.Combine(tempDir, "legacy.albl");
                var legacyTpl = new LabelTemplate
                {
                    Name = "LegacyText",
                    Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30 },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "txt1",
                            XMm = 2,
                            YMm = 2,
                            WidthMm = 40,
                            HeightMm = 10,
                            Segments = new List<DataSegment> { DataSegment.Fixed("HELLO") }
                        }
                    }
                };
                Assert.False(((TextElement)legacyTpl.Elements[0]).UsesTextFormattingP0Features);
                Assert.Equal(1, TemplateManifest.ComputeRequiredSchemaVersion(legacyTpl));

                var legacyState = new TemplateRuntimeState();
                legacyState.LastManualValues["f1"] = "KEEP_ME";
                await repo.SaveTemplateAsync(legacyPath, new LoadedTemplate { Template = legacyTpl, RuntimeState = legacyState }, null, TestContext.Current.CancellationToken);

                using (var zip = ZipFile.OpenRead(legacyPath))
                {
                    using var sr = new StreamReader(zip.GetEntry("template.json")!.Open(), Encoding.UTF8);
                    var json = await sr.ReadToEndAsync(TestContext.Current.CancellationToken);
                    Assert.DoesNotContain("isUnderline", json, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("fontScaleXPercent", json, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("autoFitMode", json, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("borderEnabled", json, StringComparison.OrdinalIgnoreCase);
                }

                var reloadedLegacy = await repo.LoadAsync(legacyPath, TestContext.Current.CancellationToken);
                Assert.Equal(1, reloadedLegacy.Manifest.SchemaVersion);
                Assert.Equal("KEEP_ME", reloadedLegacy.RuntimeState.LastManualValues["f1"]);

                // 3. P0 TextElement bumps schemaVersion on-demand to v10 and round-trips all 14 properties
                var v10Path = Path.Combine(tempDir, "text_p0_v10.albl");
                var p0El = new TextElement
                {
                    Id = "txt_p0",
                    Name = "文本 1",
                    XMm = 2,
                    YMm = 2,
                    WidthMm = 50,
                    HeightMm = 16,
                    FontFamily = "Arial",
                    FontSizePt = 11,
                    IsBold = true,
                    IsItalic = true,
                    IsUnderline = true,
                    IsStrikethrough = true,
                    FontScaleXPercent = 80,
                    LetterSpacingMm = 0.5,
                    InvertColors = true,
                    VerticalAlignment = TextVerticalAlignment.Center,
                    AutoFitMode = TextAutoFitMode.ShrinkFontSizeThenScaleX,
                    AutoFitMinFontSizePt = 6,
                    AutoFitMinScaleXPercent = 50,
                    BorderEnabled = true,
                    BorderWidthMm = 0.4,
                    BorderDashStyle = ShapeDashStyle.Dash,
                    BorderCornerRadiusMm = 1.5,
                    BorderPaddingMm = 0.8,
                    Segments = new List<DataSegment> { DataSegment.Fixed("P0-TEST") }
                };
                Assert.True(p0El.UsesTextFormattingP0Features);

                var v10Tpl = new LabelTemplate
                {
                    Name = "TextP0",
                    Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30 },
                    Elements = new List<LabelElement> { p0El }
                };
                Assert.Equal(TemplateManifest.TextFormattingP0SchemaVersion, TemplateManifest.ComputeRequiredSchemaVersion(v10Tpl));

                var v10State = new TemplateRuntimeState();
                v10State.LastManualValues["batch"] = "B001";
                await repo.SaveTemplateAsync(v10Path, new LoadedTemplate { Template = v10Tpl, RuntimeState = v10State }, null, TestContext.Current.CancellationToken);

                var loadedV10 = await repo.LoadAsync(v10Path, TestContext.Current.CancellationToken);
                Assert.Equal(10, loadedV10.Manifest.SchemaVersion);
                Assert.Equal("B001", loadedV10.RuntimeState.LastManualValues["batch"]);
                var rt = Assert.IsType<TextElement>(loadedV10.Template.Elements[0]);
                Assert.True(rt.IsUnderline);
                Assert.True(rt.IsStrikethrough);
                Assert.Equal(80.0, rt.FontScaleXPercent, 6);
                Assert.Equal(0.5, rt.LetterSpacingMm, 6);
                Assert.True(rt.InvertColors);
                Assert.Equal(TextVerticalAlignment.Center, rt.VerticalAlignment);
                Assert.Equal(TextAutoFitMode.ShrinkFontSizeThenScaleX, rt.AutoFitMode);
                Assert.Equal(6.0, rt.AutoFitMinFontSizePt);
                Assert.Equal(50.0, rt.AutoFitMinScaleXPercent);
                Assert.True(rt.BorderEnabled);
                Assert.Equal(0.4, rt.BorderWidthMm, 6);
                Assert.Equal(ShapeDashStyle.Dash, rt.BorderDashStyle);
                Assert.Equal(1.5, rt.BorderCornerRadiusMm, 6);
                Assert.Equal(0.8, rt.BorderPaddingMm, 6);

                // 4. Future v11 fail-closed
                var v11Path = Path.Combine(tempDir, "future_v11.albl");
                File.Copy(v10Path, v11Path, true);
                using (var zip = ZipFile.Open(v11Path, ZipArchiveMode.Update))
                {
                    void RewriteVer(string entryName)
                    {
                        var entry = zip.GetEntry(entryName)!;
                        string text;
                        using (var sr = new StreamReader(entry.Open(), Encoding.UTF8)) text = sr.ReadToEnd();
                        var futureVer = TemplateManifest.MaxSupportedSchemaVersion + 1;
                        text = text.Replace("\"schemaVersion\": 10", $"\"schemaVersion\": {futureVer}").Replace("\"schemaVersion\":10", $"\"schemaVersion\":{futureVer}");
                        entry.Delete();
                        var newEntry = zip.CreateEntry(entryName);
                        using var sw = new StreamWriter(newEntry.Open(), new UTF8Encoding(false));
                        sw.Write(text);
                    }
                    RewriteVer("manifest.json");
                    RewriteVer("template.json");
                }

                var ex = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(v11Path, TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, ex.ErrorCode);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_TXT_01b_EachOf14P0Properties_IndependentlyTriggersSchemaV10()
        {
            var mutators = new Action<TextElement>[]
            {
                t => t.IsUnderline = true,
                t => t.IsStrikethrough = true,
                t => t.FontScaleXPercent = 80,
                t => t.LetterSpacingMm = -0.5,
                t => t.InvertColors = true,
                t => t.VerticalAlignment = TextVerticalAlignment.Center,
                t => t.AutoFitMode = TextAutoFitMode.ShrinkFontSize,
                t => t.AutoFitMinFontSizePt = 5,
                t => t.AutoFitMinScaleXPercent = 60,
                t => t.BorderEnabled = true,
                t => t.BorderWidthMm = 0.3,
                t => t.BorderDashStyle = ShapeDashStyle.Dash,
                t => t.BorderCornerRadiusMm = 1.0,
                t => t.BorderPaddingMm = 0.5
            };

            Assert.Equal(14, mutators.Length);
            foreach (var mutate in mutators)
            {
                var el = new TextElement
                {
                    Id = "t_single",
                    XMm = 2,
                    YMm = 2,
                    WidthMm = 40,
                    HeightMm = 12,
                    Segments = new List<DataSegment> { DataSegment.Fixed("X") }
                };
                Assert.False(el.UsesTextFormattingP0Features);
                mutate(el);
                Assert.True(el.UsesTextFormattingP0Features);
                var tpl = new LabelTemplate
                {
                    Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30 },
                    Elements = new List<LabelElement> { el }
                };
                Assert.Equal(TemplateManifest.TextFormattingP0SchemaVersion, TemplateManifest.ComputeRequiredSchemaVersion(tpl));
            }
        }

        [Fact]
        public void TC_TXT_02_Validator_RejectsInvalidTextP0Parameters_AndContentAreaCollapse()
        {
            var validator = new LabelValidator();
            var media = new PrinterMediaInfo { PrinterName = "Test", IsAvailable = true, DpiX = 203, DpiY = 203 };

            ValidationResult Validate(Action<TextElement> mutate)
            {
                var el = new TextElement
                {
                    Id = "t1",
                    XMm = 2,
                    YMm = 2,
                    WidthMm = 20,
                    HeightMm = 10,
                    Segments = new List<DataSegment> { DataSegment.Fixed("ABC") }
                };
                mutate(el);
                var tpl = new LabelTemplate
                {
                    Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30 },
                    Elements = new List<LabelElement> { el }
                };
                return validator.ValidateBeforeExpand(tpl, media, new Dictionary<string, string>());
            }

            // Invalid FontScaleXPercent
            var rScaleLow = Validate(t => t.FontScaleXPercent = 10);
            Assert.Contains(rScaleLow.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "t1");

            var rScaleHigh = Validate(t => t.FontScaleXPercent = 500);
            Assert.Contains(rScaleHigh.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "t1");

            // Invalid LetterSpacingMm
            var rSpacing = Validate(t => t.LetterSpacingMm = 25);
            Assert.Contains(rSpacing.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "t1");

            // Invalid AutoFitMinFontSizePt > FontSizePt
            var rMinFont = Validate(t => { t.FontSizePt = 8; t.AutoFitMinFontSizePt = 10; });
            Assert.Contains(rMinFont.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "t1");

            // Invalid AutoFitMinScaleXPercent > FontScaleXPercent
            var rMinScale = Validate(t => { t.FontScaleXPercent = 60; t.AutoFitMinScaleXPercent = 80; });
            Assert.Contains(rMinScale.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "t1");

            // BorderEnabled with 0 width
            var rBorderZero = Validate(t => { t.BorderEnabled = true; t.BorderWidthMm = 0; });
            Assert.Contains(rBorderZero.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "t1");

            // Corner radius exceeds half short side
            var rRadius = Validate(t => { t.BorderEnabled = true; t.BorderWidthMm = 0.3; t.BorderCornerRadiusMm = 6.0; });
            Assert.Contains(rRadius.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "t1");

            // Content area collapse -> TextOverflow
            var rCollapse = Validate(t => { t.BorderEnabled = true; t.BorderWidthMm = 2.0; t.BorderPaddingMm = 4.0; });
            Assert.Contains(rCollapse.Issues, i => i.ErrorCode == LabelCraftErrorCode.TextOverflow && i.ElementId == "t1");
        }
    }
}
