using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class ShapeSchemaAndValidationTests
    {
        private static PrinterMediaInfo ValidPrinter => new PrinterMediaInfo
        {
            PrinterName = "TestPrinter",
            IsAvailable = true,
            DpiX = 203,
            DpiY = 203,
            PaperSizeAvailable = true,
            PaperWidthMm = 80,
            PaperHeightMm = 50
        };

        private static LabelTemplate CreateTemplateWithShape(RectElement shape)
        {
            return new LabelTemplate
            {
                Name = "ShapeValidationTest",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Elements = new List<LabelElement> { shape }
            };
        }

        [Fact]
        public void TC_SHP_03_ValidShapeParametersAndBoundaries_PassValidation()
        {
            var validator = new LabelValidator();

            var validShapes = new List<RectElement>
            {
                new RectElement { Id = "s1", Name = "矩形", XMm = 2, YMm = 2, WidthMm = 20, HeightMm = 12, StrokeThicknessMm = 0.3, CornerRadiusMm = 0 },
                new RectElement { Id = "s2", Name = "实心无描边", XMm = 2, YMm = 2, WidthMm = 20, HeightMm = 12, ShapeKind = ShapeKind.Ellipse, IsFilled = true, StrokeThicknessMm = 0 },
                new RectElement { Id = "s3", Name = "圆环下界", XMm = 2, YMm = 2, WidthMm = 16, HeightMm = 16, ShapeKind = ShapeKind.Ring, InnerRatio = 0.10 },
                new RectElement { Id = "s4", Name = "圆环上界", XMm = 2, YMm = 2, WidthMm = 16, HeightMm = 16, ShapeKind = ShapeKind.Ring, InnerRatio = 0.90 },
                new RectElement { Id = "s5", Name = "梯形边界", XMm = 2, YMm = 2, WidthMm = 20, HeightMm = 12, ShapeKind = ShapeKind.Trapezoid, AdjustRatio1 = 0.00 },
                new RectElement { Id = "s6", Name = "梯形上界", XMm = 2, YMm = 2, WidthMm = 20, HeightMm = 12, ShapeKind = ShapeKind.Trapezoid, AdjustRatio1 = 0.45 },
                new RectElement { Id = "s7", Name = "平行四边形", XMm = 2, YMm = 2, WidthMm = 20, HeightMm = 12, ShapeKind = ShapeKind.Parallelogram, AdjustRatio1 = 0.45 },
                new RectElement { Id = "s8", Name = "十字形", XMm = 2, YMm = 2, WidthMm = 16, HeightMm = 16, ShapeKind = ShapeKind.Cross, AdjustRatio1 = 0.80 },
                new RectElement { Id = "s9", Name = "禁止符", XMm = 2, YMm = 2, WidthMm = 16, HeightMm = 16, ShapeKind = ShapeKind.Prohibition, AdjustRatio1 = 0.05 },
                new RectElement { Id = "s10", Name = "角标", XMm = 2, YMm = 2, WidthMm = 20, HeightMm = 12, ShapeKind = ShapeKind.CornerBrackets, AdjustRatio1 = 0.45 },
                new RectElement { Id = "s11", Name = "线箭头", XMm = 2, YMm = 2, WidthMm = 20, HeightMm = 10, ShapeKind = ShapeKind.LineArrow, AdjustRatio1 = 0.10, AdjustRatio2 = 1.00, IsDoubleArrow = true },
                new RectElement { Id = "s12", Name = "块箭头", XMm = 2, YMm = 2, WidthMm = 20, HeightMm = 12, ShapeKind = ShapeKind.BlockArrow, AdjustRatio1 = 0.85, AdjustRatio2 = 0.70, IsFilled = true },
                new RectElement { Id = "s13", Name = "正多边形", XMm = 2, YMm = 2, WidthMm = 16, HeightMm = 16, ShapeKind = ShapeKind.RegularPolygon, Sides = 3 },
                new RectElement { Id = "s14", Name = "星形", XMm = 2, YMm = 2, WidthMm = 16, HeightMm = 16, ShapeKind = ShapeKind.Star, Sides = 12, InnerRatio = 0.40 },
                new RectElement { Id = "s15", Name = "圆弧", XMm = 2, YMm = 2, WidthMm = 16, HeightMm = 16, ShapeKind = ShapeKind.Arc, ArcStartAngleDeg = 0, ArcSweepAngleDeg = 1, ArcClosure = ShapeArcClosure.Open },
                new RectElement { Id = "s16", Name = "扇形", XMm = 2, YMm = 2, WidthMm = 16, HeightMm = 16, ShapeKind = ShapeKind.Arc, ArcStartAngleDeg = 360, ArcSweepAngleDeg = 360, ArcClosure = ShapeArcClosure.Pie, IsFilled = true, StrokeThicknessMm = 0 }
            };

            foreach (var shape in validShapes)
            {
                var res = validator.ValidateBeforeExpand(CreateTemplateWithShape(shape), ValidPrinter, new Dictionary<string, string>());
                Assert.True(res.IsValid, $"Expected valid shape '{shape.Name}' ({shape.ShapeKind}), got: {string.Join("; ", res.Issues.Select(i => i.Message))}");
            }
        }

        [Fact]
        public void TC_SHP_03_InvalidShapeParameters_FailClosedWithTemplateCorrupted()
        {
            var validator = new LabelValidator();

            var invalidCases = new (string CaseName, RectElement Element)[]
            {
                ("InvalidShapeKind", new RectElement { Id = "bad1", Name = "坏形状", ShapeKind = (ShapeKind)999 }),
                ("InvalidDashStyle", new RectElement { Id = "bad2", Name = "坏线型", DashStyle = (ShapeDashStyle)99 }),
                ("InvalidArcClosure", new RectElement { Id = "bad3", Name = "坏闭合", ShapeKind = ShapeKind.Arc, ArcClosure = (ShapeArcClosure)99 }),
                ("InvalidRotation", new RectElement { Id = "bad4", Name = "坏旋转", Rotation = (RotationDegrees)45 }),
                ("UnfilledZeroStroke", new RectElement { Id = "bad5", Name = "零线宽", IsFilled = false, StrokeThicknessMm = 0 }),
                ("UnfilledNegativeStroke", new RectElement { Id = "bad6", Name = "负线宽", IsFilled = false, StrokeThicknessMm = -0.2 }),
                ("FilledNegativeStroke", new RectElement { Id = "bad7", Name = "填充负线宽", IsFilled = true, StrokeThicknessMm = -0.1 }),
                ("OpenShapeFilledZeroStroke_LineArrow", new RectElement { Id = "bad8", Name = "线箭头零线宽", ShapeKind = ShapeKind.LineArrow, IsFilled = true, StrokeThicknessMm = 0 }),
                ("OpenShapeFilledZeroStroke_CornerBrackets", new RectElement { Id = "bad9", Name = "角标零线宽", ShapeKind = ShapeKind.CornerBrackets, IsFilled = true, StrokeThicknessMm = 0 }),
                ("OpenShapeFilledZeroStroke_OpenArc", new RectElement { Id = "bad10", Name = "开放弧零线宽", ShapeKind = ShapeKind.Arc, ArcClosure = ShapeArcClosure.Open, IsFilled = true, StrokeThicknessMm = 0 }),
                ("NaNStroke", new RectElement { Id = "bad11", Name = "NaN线宽", StrokeThicknessMm = double.NaN }),
                ("InfStroke", new RectElement { Id = "bad12", Name = "Inf线宽", StrokeThicknessMm = double.PositiveInfinity }),
                ("NegativeCornerRadius", new RectElement { Id = "bad13", Name = "负圆角", CornerRadiusMm = -0.1 }),
                ("NaNCornerRadius", new RectElement { Id = "bad14", Name = "NaN圆角", CornerRadiusMm = double.NaN }),
                ("InnerRatioTooLow", new RectElement { Id = "bad15", Name = "内径过小", ShapeKind = ShapeKind.Ring, InnerRatio = 0.09 }),
                ("InnerRatioTooHigh", new RectElement { Id = "bad16", Name = "内径过大", ShapeKind = ShapeKind.Star, InnerRatio = 0.91 }),
                ("InnerRatioNaN", new RectElement { Id = "bad17", Name = "内径NaN", ShapeKind = ShapeKind.Ring, InnerRatio = double.NaN }),
                ("TrapezoidRatioOutOfRange", new RectElement { Id = "bad18", Name = "梯形越界", ShapeKind = ShapeKind.Trapezoid, AdjustRatio1 = 0.46 }),
                ("ParallelogramRatioNegative", new RectElement { Id = "bad19", Name = "平行四边形负", ShapeKind = ShapeKind.Parallelogram, AdjustRatio1 = -0.01 }),
                ("CrossRatioTooLow", new RectElement { Id = "bad20", Name = "十字过小", ShapeKind = ShapeKind.Cross, AdjustRatio1 = 0.09 }),
                ("CrossRatioTooHigh", new RectElement { Id = "bad21", Name = "十字过大", ShapeKind = ShapeKind.Cross, AdjustRatio1 = 0.81 }),
                ("ProhibitionRatioTooLow", new RectElement { Id = "bad22", Name = "禁止符过细", ShapeKind = ShapeKind.Prohibition, AdjustRatio1 = 0.04 }),
                ("ProhibitionRatioTooHigh", new RectElement { Id = "bad23", Name = "禁止符过粗", ShapeKind = ShapeKind.Prohibition, AdjustRatio1 = 0.36 }),
                ("CornerBracketsRatioOutOfRange", new RectElement { Id = "bad24", Name = "角标越界", ShapeKind = ShapeKind.CornerBrackets, AdjustRatio1 = 0.46 }),
                ("LineArrowRatio1OutOfRange", new RectElement { Id = "bad25", Name = "线箭头长越界", ShapeKind = ShapeKind.LineArrow, AdjustRatio1 = 0.61 }),
                ("LineArrowRatio2OutOfRange", new RectElement { Id = "bad26", Name = "线箭头宽越界", ShapeKind = ShapeKind.LineArrow, AdjustRatio2 = 0.14 }),
                ("BlockArrowRatio1OutOfRange", new RectElement { Id = "bad27", Name = "块箭头杆越界", ShapeKind = ShapeKind.BlockArrow, AdjustRatio1 = 0.86 }),
                ("BlockArrowRatio2OutOfRange", new RectElement { Id = "bad28", Name = "块箭头头越界", ShapeKind = ShapeKind.BlockArrow, AdjustRatio2 = 0.71 }),
                ("SidesTooLow", new RectElement { Id = "bad29", Name = "边数过少", ShapeKind = ShapeKind.RegularPolygon, Sides = 2 }),
                ("SidesTooHigh", new RectElement { Id = "bad30", Name = "角数过多", ShapeKind = ShapeKind.Star, Sides = 13 }),
                ("ArcStartNegative", new RectElement { Id = "bad31", Name = "起始角负", ShapeKind = ShapeKind.Arc, ArcStartAngleDeg = -1 }),
                ("ArcStartOver360", new RectElement { Id = "bad32", Name = "起始角超限", ShapeKind = ShapeKind.Arc, ArcStartAngleDeg = 361 }),
                ("ArcSweepZero", new RectElement { Id = "bad33", Name = "扫描角零", ShapeKind = ShapeKind.Arc, ArcSweepAngleDeg = 0 }),
                ("ArcSweepOver360", new RectElement { Id = "bad34", Name = "扫描角超限", ShapeKind = ShapeKind.Arc, ArcSweepAngleDeg = 361 }),
                ("ArcSweepInf", new RectElement { Id = "bad35", Name = "扫描角Inf", ShapeKind = ShapeKind.Arc, ArcSweepAngleDeg = double.PositiveInfinity })
            };

            foreach (var (caseName, el) in invalidCases)
            {
                el.WidthMm = 20;
                el.HeightMm = 12;
                var res = validator.ValidateBeforeExpand(CreateTemplateWithShape(el), ValidPrinter, new Dictionary<string, string>());
                Assert.False(res.IsValid, $"Expected invalid case '{caseName}' to fail validation.");
                Assert.Contains(res.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == el.Id);
            }
        }

        [Fact]
        public async Task TC_SHP_04_OnDemandSchemaV4_LegacyV1V2V3Compatibility_AndFailClosedV5()
        {
            var dir = Path.Combine(Path.GetTempPath(), "labelcraft-shp04-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var repo = new AlblTemplateRepository();

                // 1. Hand-crafted raw historical v1/v2/v3 .albl ZIP archives (pre-T2.9 JSON with no v4 shape fields)
                //    verify lossless LoadAsync -> SaveTemplateAsync -> LoadAsync without unexpected v4 bump & preserving runtime state
                var legacyFixtures = new (int Version, string TemplateJson)[]
                {
                    (
                        1,
                        "{\"schemaVersion\":1,\"name\":\"RawLegacyV1\",\"page\":{\"labelWidthMm\":80,\"labelHeightMm\":50,\"columns\":1},\"fields\":[],\"elements\":[{\"type\":\"rect\",\"id\":\"r1\",\"name\":\"边框 1\",\"xMm\":2,\"yMm\":2,\"widthMm\":76,\"heightMm\":46,\"strokeThicknessMm\":0.4,\"cornerRadiusMm\":1.5}]}"
                    ),
                    (
                        2,
                        "{\"schemaVersion\":2,\"name\":\"RawLegacyV2\",\"page\":{\"labelWidthMm\":80,\"labelHeightMm\":50,\"columns\":1},\"fields\":[],\"elements\":[{\"type\":\"text\",\"id\":\"t1\",\"xMm\":4,\"yMm\":4,\"widthMm\":30,\"heightMm\":8,\"segments\":[{\"isFieldReference\":false,\"value\":\"abc\",\"transform\":{\"caseMode\":1}}]},{\"type\":\"rect\",\"id\":\"r2\",\"name\":\"边框 1\",\"xMm\":2,\"yMm\":2,\"widthMm\":76,\"heightMm\":46,\"strokeThicknessMm\":0.5,\"cornerRadiusMm\":2.0}]}"
                    ),
                    (
                        3,
                        "{\"schemaVersion\":3,\"name\":\"RawLegacyV3\",\"page\":{\"labelWidthMm\":80,\"labelHeightMm\":50,\"columns\":1},\"fields\":[{\"id\":\"sn\",\"displayName\":\"SN\",\"sourceType\":3,\"serialRule\":{\"digitLength\":4,\"step\":2}}],\"elements\":[{\"type\":\"rect\",\"id\":\"r3\",\"name\":\"边框 1\",\"xMm\":2,\"yMm\":2,\"widthMm\":76,\"heightMm\":46,\"strokeThicknessMm\":0.5,\"cornerRadiusMm\":2.0}]}"
                    )
                };
                const string legacyRuntimeJson = "{\"lastManualValues\":{\"f1\":\"VAL1\"},\"serialProgressMap\":{\"s1\":{\"lastUsedNumber\":42,\"ruleDigitLengthSnapshot\":4}}}";

                foreach (var (ver, rawTplJson) in legacyFixtures)
                {
                    var rawPath = Path.Combine(dir, $"handcrafted_legacy_v{ver}.albl");
                    WriteRawAlbl(rawPath, ver, rawTplJson, legacyRuntimeJson);

                    var loadedLegacy = await repo.LoadAsync(rawPath, TestContext.Current.CancellationToken);
                    Assert.Equal(ver, loadedLegacy.Manifest.SchemaVersion);
                    Assert.Equal(ver, loadedLegacy.Template.SchemaVersion);
                    Assert.Equal("VAL1", loadedLegacy.RuntimeState.LastManualValues["f1"]);
                    Assert.Equal(42, loadedLegacy.RuntimeState.SerialProgressMap["s1"].LastUsedNumber);
                    Assert.Equal(4, loadedLegacy.RuntimeState.SerialProgressMap["s1"].RuleDigitLengthSnapshot);

                    var rect = loadedLegacy.Template.Elements.OfType<RectElement>().Single();
                    Assert.Equal(ShapeKind.Rectangle, rect.ShapeKind);
                    Assert.Equal(ShapeDashStyle.Solid, rect.DashStyle);
                    Assert.False(rect.IsFilled);
                    Assert.False(rect.UsesExtendedShapeFeatures);
                    Assert.Equal("边框 1", rect.Name);

                    // Save & reopen must NOT bump schemaVersion to v4 and must preserve runtime state & omit default v4 fields
                    await repo.SaveTemplateAsync(rawPath, loadedLegacy, ct: TestContext.Current.CancellationToken);
                    var reopenedLegacy = await repo.LoadAsync(rawPath, TestContext.Current.CancellationToken);
                    Assert.Equal(ver, reopenedLegacy.Manifest.SchemaVersion);
                    Assert.Equal(ver, reopenedLegacy.Template.SchemaVersion);
                    Assert.Equal("VAL1", reopenedLegacy.RuntimeState.LastManualValues["f1"]);
                    Assert.Equal(42, reopenedLegacy.RuntimeState.SerialProgressMap["s1"].LastUsedNumber);
                    Assert.Equal(4, reopenedLegacy.RuntimeState.SerialProgressMap["s1"].RuleDigitLengthSnapshot);
                    var reopenedRect = reopenedLegacy.Template.Elements.OfType<RectElement>().Single();
                    Assert.Equal(ShapeKind.Rectangle, reopenedRect.ShapeKind);
                    Assert.Equal(ShapeDashStyle.Solid, reopenedRect.DashStyle);
                    Assert.False(reopenedRect.IsFilled);
                    Assert.Equal("边框 1", reopenedRect.Name);

                    var savedJson = ReadTemplateJsonFromArchive(rawPath);
                    Assert.Contains("\"type\": \"rect\"", savedJson);
                    Assert.DoesNotContain("\"shapeKind\"", savedJson);
                    Assert.DoesNotContain("\"dashStyle\"", savedJson);
                    Assert.DoesNotContain("\"isFilled\"", savedJson);
                }

                // 3. Every extended shape feature triggers schemaVersion = 4
                var extendedTriggers = new RectElement[]
                {
                    new RectElement { ShapeKind = ShapeKind.Ellipse },
                    new RectElement { DashStyle = ShapeDashStyle.Dash },
                    new RectElement { IsFilled = true },
                    new RectElement { InnerRatio = 0.5 },
                    new RectElement { AdjustRatio1 = 0.2 },
                    new RectElement { AdjustRatio2 = 0.4 },
                    new RectElement { Sides = 6 },
                    new RectElement { ArcStartAngleDeg = 90 },
                    new RectElement { ArcSweepAngleDeg = 180 },
                    new RectElement { ArcClosure = ShapeArcClosure.Pie },
                    new RectElement { IsDoubleArrow = true }
                };

                foreach (var trigger in extendedTriggers)
                {
                    Assert.True(trigger.UsesExtendedShapeFeatures);
                    var tpl = CreateTemplateWithShape(trigger);
                    Assert.Equal(4, TemplateManifest.ComputeRequiredSchemaVersion(tpl));
                }

                // 4. Template combining v3 RC3 feature + extended shape bumps to v4 and round-trips cleanly
                var v4Path = Path.Combine(dir, "shape_v4.albl");
                var v4Loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "ShapeV4",
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField { Id = "sn", SourceType = FieldSourceType.SerialNumber, SerialRule = new SerialRule { Step = 5 } }
                        },
                        Elements = new List<LabelElement>
                        {
                            new RectElement
                            {
                                Id = "star1",
                                Name = "形状 1",
                                XMm = 5, YMm = 5, WidthMm = 20, HeightMm = 20,
                                ShapeKind = ShapeKind.Star,
                                DashStyle = ShapeDashStyle.DashDot,
                                IsFilled = true,
                                StrokeThicknessMm = 0.4,
                                Sides = 6,
                                InnerRatio = 0.45,
                                Rotation = RotationDegrees.Deg90
                            }
                        }
                    }
                };
                await repo.SaveTemplateAsync(v4Path, v4Loaded, ct: TestContext.Current.CancellationToken);
                var reopenedV4 = await repo.LoadAsync(v4Path, TestContext.Current.CancellationToken);
                Assert.Equal(4, reopenedV4.Manifest.SchemaVersion);
                Assert.Equal(4, reopenedV4.Template.SchemaVersion);
                var star = Assert.IsType<RectElement>(reopenedV4.Template.Elements.Single());
                Assert.Equal(ShapeKind.Star, star.ShapeKind);
                Assert.Equal(ShapeDashStyle.DashDot, star.DashStyle);
                Assert.True(star.IsFilled);
                Assert.Equal(6, star.Sides);
                Assert.Equal(0.45, star.InnerRatio);
                Assert.Equal(RotationDegrees.Deg90, star.Rotation);

                var v4Json = ReadTemplateJsonFromArchive(v4Path);
                Assert.Contains("\"type\": \"rect\"", v4Json);

                // 5. Higher schema version (MaxSupportedSchemaVersion + 1) fails closed with TemplateVersionUnsupported without modifying the file
                Assert.True(TemplateManifest.MaxSupportedSchemaVersion >= TemplateManifest.ShapeSchemaVersion);
                var futureVersion = TemplateManifest.MaxSupportedSchemaVersion + 1;
                var futurePath = Path.Combine(dir, $"future_v{futureVersion}.albl");
                WriteRawAlbl(futurePath, futureVersion);
                var beforeBytes = File.ReadAllBytes(futurePath);
                var exFuture = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(futurePath, TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, exFuture.ErrorCode);
                Assert.Equal(beforeBytes, File.ReadAllBytes(futurePath));

                // 6. Corrupted file fails closed with TemplateCorrupted
                var corruptPath = Path.Combine(dir, "corrupt.albl");
                File.WriteAllText(corruptPath, "not-a-zip");
                var exCorrupt = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(corruptPath, TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, exCorrupt.ErrorCode);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        private static string ReadTemplateJsonFromArchive(string alblPath)
        {
            using var fs = new FileStream(alblPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read);
            var entry = archive.GetEntry(AlblTemplateRepository.TemplateEntryName);
            Assert.NotNull(entry);
            using var sr = new StreamReader(entry!.Open(), Encoding.UTF8);
            return sr.ReadToEnd();
        }

        private static void WriteRawAlbl(string path, int schemaVersion, string? templateJson = null, string? runtimeStateJson = null)
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
            using (var w = new StreamWriter(archive.CreateEntry("manifest.json").Open(), new UTF8Encoding(false)))
            {
                w.Write($"{{\"schemaVersion\":{schemaVersion},\"templateId\":\"9f8c2a10-3b4e-4d5f-8a11-7e2c9b1d4e6f\"}}");
            }
            using (var w = new StreamWriter(archive.CreateEntry("template.json").Open(), new UTF8Encoding(false)))
            {
                w.Write(templateJson ?? $"{{\"schemaVersion\":{schemaVersion},\"name\":\"Future\",\"page\":{{\"labelWidthMm\":80,\"labelHeightMm\":50}}}}");
            }
            using (var w = new StreamWriter(archive.CreateEntry("runtime-state.json").Open(), new UTF8Encoding(false)))
            {
                w.Write(runtimeStateJson ?? "{}");
            }
        }
    }
}
