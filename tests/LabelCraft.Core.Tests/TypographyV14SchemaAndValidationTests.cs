using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class TypographyV14SchemaAndValidationTests
    {
        [Fact]
        public async Task TC_TYPO_01_SchemaV14_OnDemandBump_LegacyPreserved_And_V15FailClosed()
        {
            var ct = TestContext.Current.CancellationToken;
            Assert.Equal(14, TemplateManifest.TypographyV14SchemaVersion);
            Assert.Equal(14, TemplateManifest.MaxSupportedSchemaVersion);
            Assert.Equal(14, typeof(TemplateManifest).Assembly.GetName().Version!.Minor);

            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-T229-V14-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var repo = new AlblTemplateRepository();

                // Plain text stays v1
                var legacy = new LabelTemplate
                {
                    Name = "LegacyText",
                    Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30 },
                    Elements = new List<LabelElement>
                    {
                        new TextElement { Id = "t1", XMm = 4, YMm = 4, WidthMm = 40, HeightMm = 10, Segments = new List<DataSegment> { DataSegment.Fixed("Plain") } }
                    }
                };
                Assert.Equal(1, TemplateManifest.ComputeRequiredSchemaVersion(legacy));

                // TableElement bumps to v14 and round-trips
                var tblTpl = new LabelTemplate
                {
                    Name = "TableV14",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                    Elements = new List<LabelElement>
                    {
                        new TableElement
                        {
                            Id = "tbl1",
                            Name = "表格 1",
                            XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 30,
                            ColumnWidthsMm = new List<double> { 20, 50 },
                            RowHeightsMm = new List<double> { 10, 10, 10 },
                            Cells = new List<TableCell>
                            {
                                new TableCell { Row = 0, Column = 0, ColSpan = 2, InvertColors = true, Segments = new List<DataSegment> { DataSegment.Fixed("HEADER") } },
                                new TableCell { Row = 1, Column = 0, Segments = new List<DataSegment> { DataSegment.Fixed("PN") } },
                                new TableCell { Row = 1, Column = 1, Segments = new List<DataSegment> { DataSegment.Fixed("ABC-123") } }
                            }
                        }
                    }
                };
                Assert.Equal(14, TemplateManifest.ComputeRequiredSchemaVersion(tblTpl));

                var v14Path = Path.Combine(tempDir, "v14.albl");
                await repo.SaveTemplateAsync(v14Path, new LoadedTemplate { Template = tblTpl }, ct: ct);
                var reloaded = await repo.LoadAsync(v14Path, ct);
                Assert.Equal(14, reloaded.Manifest.SchemaVersion);
                var reloadedTbl = Assert.IsType<TableElement>(reloaded.Template.Elements[0]);
                Assert.Equal(3, reloadedTbl.Cells.Count);
                Assert.Equal(2, reloadedTbl.Cells[0].ColSpan);

                // Future v15 fails closed
                var v15Path = Path.Combine(tempDir, "v15.albl");
                File.Copy(v14Path, v15Path, overwrite: true);
                using (var zip = System.IO.Compression.ZipFile.Open(v15Path, System.IO.Compression.ZipArchiveMode.Update))
                {
                    foreach (var entryName in new[] { "manifest.json", "template.json" })
                    {
                        var entry = zip.GetEntry(entryName)!;
                        string content;
                        using (var sr = new StreamReader(entry.Open())) content = sr.ReadToEnd();
                        content = content.Replace("\"schemaVersion\":14", "\"schemaVersion\":15")
                                         .Replace("\"schemaVersion\": 14", "\"schemaVersion\": 15");
                        entry.Delete();
                        var newEntry = zip.CreateEntry(entryName);
                        using (var sw = new StreamWriter(newEntry.Open())) sw.Write(content);
                    }
                }
                var ex = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(v15Path, ct));
                Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, ex.ErrorCode);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void TC_TYPO_02_And_05_InvalidTypographyAndOverlappingTableMerges_AreRejectedFailClosed()
        {
            var validator = new LabelValidator();
            var media = new PrinterMediaInfo { IsAvailable = true, PaperSizeAvailable = true, PaperWidthMm = 80, PaperHeightMm = 50 };

            // 1) Negative indent rejected
            var negIndent = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30 },
                Elements = new List<LabelElement>
                {
                    new TextElement { Id = "t1", XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 10, LeftIndentMm = -1 }
                }
            };
            Assert.False(validator.ValidateBeforeExpand(negIndent, media, new Dictionary<string, string>()).IsValid);

            // 2) Vertical + Arc mutually exclusive rejected
            var conflict = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30 },
                Elements = new List<LabelElement>
                {
                    new TextElement { Id = "t2", XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 20, IsVerticalText = true, ArcText = new ArcTextOptions { RadiusMm = 12 } }
                }
            };
            Assert.False(validator.ValidateBeforeExpand(conflict, media, new Dictionary<string, string>()).IsValid);

            // 3) Non-positive arc radius rejected
            var badArc = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30 },
                Elements = new List<LabelElement>
                {
                    new TextElement { Id = "t3", XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 20, ArcText = new ArcTextOptions { RadiusMm = 0 } }
                }
            };
            Assert.False(validator.ValidateBeforeExpand(badArc, media, new Dictionary<string, string>()).IsValid);

            // 4) Overlapping table cell merges rejected
            var badTable = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                Elements = new List<LabelElement>
                {
                    new TableElement
                    {
                        Id = "tbl_overlap",
                        XMm = 4, YMm = 4, WidthMm = 40, HeightMm = 20,
                        ColumnWidthsMm = new List<double> { 20, 20 },
                        RowHeightsMm = new List<double> { 10, 10 },
                        Cells = new List<TableCell>
                        {
                            new TableCell { Row = 0, Column = 0, ColSpan = 2 },
                            new TableCell { Row = 0, Column = 1, RowSpan = 2 }
                        }
                    }
                }
            };
            var tblRes = validator.ValidateBeforeExpand(badTable, media, new Dictionary<string, string>());
            Assert.False(tblRes.IsValid);
            Assert.Contains(tblRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);
        }
    }
}
