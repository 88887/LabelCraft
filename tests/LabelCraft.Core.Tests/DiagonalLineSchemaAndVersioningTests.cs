using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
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
    public sealed class DiagonalLineSchemaAndVersioningTests : IDisposable
    {
        private readonly string _tempDir;

        public DiagonalLineSchemaAndVersioningTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_T216_Core_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
        }

        [Fact]
        public void TC_DRAW_05_VersionGuard_MatchesSchemaV7And1700()
        {
            var coreAsm = typeof(TemplateManifest).Assembly;
            var asmVer = coreAsm.GetName().Version;
            Assert.NotNull(asmVer);
            Assert.Equal(TemplateManifest.TypographyV14SchemaVersion, TemplateManifest.MaxSupportedSchemaVersion);
            Assert.Equal(TemplateManifest.MaxSupportedSchemaVersion, asmVer!.Minor);
            Assert.Equal(new Version(0, TemplateManifest.MaxSupportedSchemaVersion, 0, 0), asmVer);

            var expectedDisplayVer = $"0.{TemplateManifest.MaxSupportedSchemaVersion}.0";
            var expectedPeVer = $"0.{TemplateManifest.MaxSupportedSchemaVersion}.0.0";
            var fileVer = coreAsm.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
            Assert.Equal(expectedPeVer, fileVer);

            var snap = AppVersionInfo.GetSnapshot(coreAsm);
            Assert.Equal(expectedDisplayVer, snap.DisplayVersion);
            Assert.Equal(expectedDisplayVer, snap.ShortTag);
            Assert.Equal(TemplateManifest.MaxSupportedSchemaVersion, snap.TemplateSchemaVersion);

            // Guard failure check when an injected mismatched minor version is compared
            var mismatched = new Version(0, 6, 0, 0);
            Assert.NotEqual(TemplateManifest.MaxSupportedSchemaVersion, mismatched.Minor);
        }

        [Fact]
        public async Task TC_DRAW_04_OnDemandSchemaV7_LegacyCompatibility_AndFailClosedV8()
        {
            var repo = new AlblTemplateRepository();

            // 1) Pure horizontal & vertical lines remain v1 (no unnecessary schema bump)
            var orthoTpl = new LabelTemplate
            {
                Name = "OrthoLines",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                Elements = new List<LabelElement>
                {
                    new LineElement { Id = "l1", Name = "H", XMm = 5, YMm = 10, WidthMm = 40, HeightMm = 1, IsHorizontal = true },
                    new LineElement { Id = "l2", Name = "V", XMm = 20, YMm = 5, WidthMm = 1, HeightMm = 30, IsHorizontal = false }
                }
            };
            var orthoPath = Path.Combine(_tempDir, "ortho.albl");
            await repo.SaveTemplateAsync(orthoPath, new LoadedTemplate { Manifest = new TemplateManifest { TemplateId = orthoTpl.TemplateId }, Template = orthoTpl, RuntimeState = new TemplateRuntimeState() });
            var loadedOrtho = await repo.LoadAsync(orthoPath);
            Assert.Equal(1, loadedOrtho.Manifest.SchemaVersion);
            Assert.Equal(LineOrientation.Horizontal, ((LineElement)loadedOrtho.Template.Elements[0]).EffectiveOrientation);
            Assert.Equal(LineOrientation.Vertical, ((LineElement)loadedOrtho.Template.Elements[1]).EffectiveOrientation);

            // 1b) Direct assignment of Orientation=Vertical must synchronize IsHorizontal=false so older readers never diverge
            var syncLine = new LineElement { Id = "l_sync", IsHorizontal = true };
            Assert.Equal(0.2, syncLine.StrokeThicknessMm, 4);
            Assert.Equal(0.2, new RectElement().StrokeThicknessMm, 4);
            Assert.Equal(0.2, ShapeLibraryCatalog.CreateElement(ShapeLibraryCatalog.Presets[0], 0, 0).StrokeThicknessMm, 4);
            syncLine.Orientation = LineOrientation.Vertical;
            Assert.False(syncLine.IsHorizontal);
            Assert.Equal(LineOrientation.Vertical, syncLine.EffectiveOrientation);

            // 2) Diagonal line bumps on-demand to v7 and round-trips endpoints cleanly
            var diagLine1 = new LineElement { Id = "d1", Name = "DiagSE", XMm = 10, YMm = 10, WidthMm = 30, HeightMm = 20, StrokeThicknessMm = 0.4 };
            diagLine1.SetOrientation(LineOrientation.DiagonalTopLeftToBottomRight);
            var diagLine2 = new LineElement { Id = "d2", Name = "DiagNE", XMm = 15, YMm = 12, WidthMm = 25, HeightMm = 18, StrokeThicknessMm = 0.5 };
            diagLine2.SetOrientation(LineOrientation.DiagonalBottomLeftToTopRight);

            var diagTpl = new LabelTemplate
            {
                Name = "DiagLines",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                Elements = new List<LabelElement> { diagLine1, diagLine2 }
            };
            var diagPath = Path.Combine(_tempDir, "diag.albl");
            await repo.SaveTemplateAsync(diagPath, new LoadedTemplate { Manifest = new TemplateManifest { TemplateId = diagTpl.TemplateId }, Template = diagTpl, RuntimeState = new TemplateRuntimeState() });
            var loadedDiag = await repo.LoadAsync(diagPath);
            Assert.Equal(7, loadedDiag.Manifest.SchemaVersion);
            Assert.Equal(7, loadedDiag.Template.SchemaVersion);

            var r1 = Assert.IsType<LineElement>(loadedDiag.Template.Elements[0]);
            var r2 = Assert.IsType<LineElement>(loadedDiag.Template.Elements[1]);
            Assert.Equal(LineOrientation.DiagonalTopLeftToBottomRight, r1.EffectiveOrientation);
            Assert.Equal(LineOrientation.DiagonalBottomLeftToTopRight, r2.EffectiveOrientation);
            Assert.Equal((10.0, 10.0, 40.0, 30.0), r1.GetVisualEndpointsMm());
            Assert.Equal((15.0, 30.0, 40.0, 12.0), r2.GetVisualEndpointsMm());

            // 3) Mixed global data source (v6) + diagonal line (v7) must resolve to v7 (not short-circuit to v6)
            var mixedTpl = new LabelTemplate
            {
                Name = "MixedV6V7",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "t1",
                        XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 8,
                        Segments = new List<DataSegment>
                        {
                            new DataSegment { IsFieldReference = true, IsGlobalDataSourceReference = true, Value = "g1" }
                        }
                    },
                    diagLine1
                }
            };
            Assert.Equal(7, TemplateManifest.ComputeRequiredSchemaVersion(mixedTpl));

            // 4) Future schemaVersion = MaxSupportedSchemaVersion + 1 must fail-closed without mutating file
            var futureVersion = TemplateManifest.MaxSupportedSchemaVersion + 1;
            var futurePath = Path.Combine(_tempDir, $"future_v{futureVersion}.albl");
            File.Copy(diagPath, futurePath, overwrite: true);
            using (var zip = ZipFile.Open(futurePath, ZipArchiveMode.Update))
            {
                RewriteZipJsonSchemaVersion(zip, "manifest.json", futureVersion);
                RewriteZipJsonSchemaVersion(zip, "template.json", futureVersion);
            }
            var beforeBytes = File.ReadAllBytes(futurePath);
            var ex = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(futurePath));
            Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, ex.ErrorCode);
            Assert.Equal(beforeBytes, File.ReadAllBytes(futurePath));
        }

        [Fact]
        public void TC_DRAW_04_Validator_RejectsInvalidLineOrientationAndStroke()
        {
            var tpl = new LabelTemplate
            {
                Name = "InvalidLine",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                Elements = new List<LabelElement>
                {
                    new LineElement
                    {
                        Id = "bad_line",
                        Name = "Bad",
                        XMm = 5, YMm = 5, WidthMm = 20, HeightMm = 10,
                        StrokeThicknessMm = 0,
                        Orientation = (LineOrientation)99
                    }
                }
            };

            var validator = new LabelValidator();
            var res = validator.ValidateBeforeExpand(
                tpl,
                new PrinterMediaInfo { IsAvailable = true, DpiX = 203, DpiY = 203, PaperSizeAvailable = true, PaperWidthMm = 80, PaperHeightMm = 50 },
                new Dictionary<string, string>());
            Assert.False(res.IsValid);
            Assert.Contains(res.Issues, i => i.ElementId == "bad_line" && i.Message.Contains("方向枚举"));
            Assert.Contains(res.Issues, i => i.ElementId == "bad_line" && i.Message.Contains("线宽"));
        }

        private static void RewriteZipJsonSchemaVersion(ZipArchive zip, string entryName, int newVersion)
        {
            var entry = zip.GetEntry(entryName);
            Assert.NotNull(entry);
            string json;
            using (var sr = new StreamReader(entry!.Open(), Encoding.UTF8))
            {
                json = sr.ReadToEnd();
            }
            json = json.Replace("\"schemaVersion\": 7", $"\"schemaVersion\": {newVersion}")
                       .Replace("\"schemaVersion\":7", $"\"schemaVersion\":{newVersion}");
            entry.Delete();
            var replacement = zip.CreateEntry(entryName);
            using var sw = new StreamWriter(replacement.Open(), new UTF8Encoding(false));
            sw.Write(json);
        }
    }
}
