using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class LayerSchemaAndConditionalPrintTests
    {
        private static LabelTemplate CreateBaseTemplate()
        {
            return new LabelTemplate
            {
                Name = "LayerBase",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Fields = new List<TemplateField>
                {
                    new TemplateField { Id = "f_type", DisplayName = "Type", SdkFieldName = "Type", SourceType = FieldSourceType.ManualInput, DefaultValue = "VIP" },
                    new TemplateField { Id = "f_qty", DisplayName = "Qty", SdkFieldName = "Qty", SourceType = FieldSourceType.ManualInput, DefaultValue = "10" },
                    new TemplateField { Id = "f_note", DisplayName = "Note", SdkFieldName = "Note", SourceType = FieldSourceType.ManualInput, DefaultValue = "" }
                },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_base",
                        Name = "文本 1",
                        XMm = 4, YMm = 4, WidthMm = 40, HeightMm = 10,
                        FontFamily = "Arial", FontSizePt = 10,
                        Segments = new List<DataSegment> { DataSegment.Fixed("BASE") }
                    }
                }
            };
        }

        [Fact]
        public async Task TC_LYR_01_LegacyTemplateWithoutLayers_LoadsImplicitLayer1_AndDoesNotBumpSchema()
        {
            var repo = new AlblTemplateRepository();
            var tpl = CreateBaseTemplate();
            Assert.Null(tpl.Layers);
            Assert.False(TemplateLayerResolver.UsesLayerFeatures(tpl));
            Assert.Equal(1, TemplateManifest.ComputeRequiredSchemaVersion(tpl));

            // Implicit effective layer without mutating template.Layers
            var effective = TemplateLayerResolver.GetEffectiveLayers(tpl);
            Assert.Single(effective);
            Assert.Equal(LabelLayer.DefaultLayerName, effective[0].Name);
            Assert.Null(tpl.Layers);

            var tmpPath = Path.Combine(Path.GetTempPath(), $"labelcraft-lyr01-{Guid.NewGuid():N}.albl");
            try
            {
                await repo.SaveTemplateAsync(tmpPath, new LoadedTemplate { Template = tpl });
                var reloaded = await repo.LoadAsync(tmpPath);
                Assert.Equal(1, reloaded.Manifest.SchemaVersion);
                Assert.Null(reloaded.Template.Layers);

                // Even if an explicit single default layer exists in memory, saving without non-default props stays v1 and omits layers
                reloaded.Template.Layers = new List<LabelLayer> { LabelLayer.CreateImplicitDefault() };
                await repo.SaveTemplateAsync(tmpPath, reloaded);
                using (var archive = ZipFile.OpenRead(tmpPath))
                using (var reader = new StreamReader(archive.GetEntry("template.json")!.Open(), Encoding.UTF8))
                {
                    var json = await reader.ReadToEndAsync();
                    Assert.DoesNotContain("\"layers\"", json, StringComparison.OrdinalIgnoreCase);
                }
                var reloaded2 = await repo.LoadAsync(tmpPath);
                Assert.Equal(1, reloaded2.Manifest.SchemaVersion);
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Fact]
        public async Task TC_LYR_02_EnablingAnyLayerFeature_BumpsToSchemaV11_AndMatchesVersion011()
        {
            Assert.Equal(11, TemplateManifest.LayersSchemaVersion);
            Assert.Equal(TemplateManifest.TypographyV14SchemaVersion, TemplateManifest.MaxSupportedSchemaVersion);
            var versionSnap = AppVersionInfo.GetSnapshot();
            Assert.StartsWith($"0.{TemplateManifest.MaxSupportedSchemaVersion}.", versionSnap.ShortTag, StringComparison.Ordinal);

            // 1. Multiple layers
            var multi = CreateBaseTemplate();
            multi.Layers = new List<LabelLayer> { LabelLayer.CreateImplicitDefault(), new LabelLayer { Id = "l2", Name = "层 2" } };
            Assert.Equal(11, TemplateManifest.ComputeRequiredSchemaVersion(multi));

            // 2. Non-default single layer properties
            var renamed = CreateBaseTemplate();
            renamed.Layers = new List<LabelLayer> { new LabelLayer { Id = "l1", Name = "主内容" } };
            Assert.Equal(11, TemplateManifest.ComputeRequiredSchemaVersion(renamed));

            var hidden = CreateBaseTemplate();
            hidden.Layers = new List<LabelLayer> { new LabelLayer { Id = "l1", Name = "层 1", IsVisible = false } };
            Assert.Equal(11, TemplateManifest.ComputeRequiredSchemaVersion(hidden));

            var locked = CreateBaseTemplate();
            locked.Layers = new List<LabelLayer> { new LabelLayer { Id = "l1", Name = "层 1", IsLocked = true } };
            Assert.Equal(11, TemplateManifest.ComputeRequiredSchemaVersion(locked));

            var neverPrint = CreateBaseTemplate();
            neverPrint.Layers = new List<LabelLayer> { new LabelLayer { Id = "l1", Name = "层 1", PrintMode = LayerPrintMode.Never } };
            Assert.Equal(11, TemplateManifest.ComputeRequiredSchemaVersion(neverPrint));

            var opacity = CreateBaseTemplate();
            opacity.Layers = new List<LabelLayer> { new LabelLayer { Id = "l1", Name = "层 1", DesignOpacity = 0.5 } };
            Assert.Equal(11, TemplateManifest.ComputeRequiredSchemaVersion(opacity));

            var notes = CreateBaseTemplate();
            notes.Layers = new List<LabelLayer> { new LabelLayer { Id = "l1", Name = "层 1", Notes = "预印底图" } };
            Assert.Equal(11, TemplateManifest.ComputeRequiredSchemaVersion(notes));

            // 3. Explicit element LayerId
            var explicitEl = CreateBaseTemplate();
            explicitEl.Elements[0].LayerId = LabelLayer.DefaultLayerId;
            Assert.Equal(11, TemplateManifest.ComputeRequiredSchemaVersion(explicitEl));

            // 4. Round-trip persistence of v11 template with Conditional layer
            var full = CreateBaseTemplate();
            full.Layers = new List<LabelLayer>
            {
                new LabelLayer { Id = "l_preprint", Name = "预印底图", PrintMode = LayerPrintMode.Never, DesignOpacity = 0.4, IsLocked = true, Notes = "工厂预印" },
                new LabelLayer
                {
                    Id = "l_cond",
                    Name = "VIP 标识层",
                    PrintMode = LayerPrintMode.Conditional,
                    PrintWhen = new LayerConditionGroup
                    {
                        LogicalOperator = LayerConditionLogicalOperator.And,
                        Rules = new List<LayerConditionRule>
                        {
                            new LayerConditionRule { SourceName = "Type", Operator = LayerConditionOperator.Equals, CompareValue = "VIP", IgnoreCase = true },
                            new LayerConditionRule { SourceName = "Qty", Operator = LayerConditionOperator.GreaterThanOrEqual, CompareValue = "10" }
                        }
                    }
                }
            };
            full.Elements[0].LayerId = "l_cond";

            var repo = new AlblTemplateRepository();
            var tmpPath = Path.Combine(Path.GetTempPath(), $"labelcraft-lyr02-{Guid.NewGuid():N}.albl");
            try
            {
                await repo.SaveTemplateAsync(tmpPath, new LoadedTemplate { Template = full });
                var reloaded = await repo.LoadAsync(tmpPath);
                Assert.Equal(11, reloaded.Manifest.SchemaVersion);
                Assert.NotNull(reloaded.Template.Layers);
                Assert.Equal(2, reloaded.Template.Layers!.Count);
                Assert.Equal(LayerPrintMode.Never, reloaded.Template.Layers[0].PrintMode);
                Assert.Equal(0.4, reloaded.Template.Layers[0].DesignOpacity, 3);
                Assert.Equal(LayerPrintMode.Conditional, reloaded.Template.Layers[1].PrintMode);
                Assert.Equal(2, reloaded.Template.Layers[1].PrintWhen!.Rules.Count);
                Assert.Equal("l_cond", reloaded.Template.Elements[0].LayerId);
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Fact]
        public async Task TC_LYR_03_InvalidLayerDefinitionsAndHigherVersion_FailClosed()
        {
            // Empty LayerId
            var t1 = CreateBaseTemplate();
            t1.Layers = new List<LabelLayer> { new LabelLayer { Id = " ", Name = "层 1" } };
            Assert.Contains(TemplateLayerResolver.ValidateLayers(t1), i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            // Duplicate LayerId
            var t2 = CreateBaseTemplate();
            t2.Layers = new List<LabelLayer>
            {
                new LabelLayer { Id = "dup", Name = "层 1" },
                new LabelLayer { Id = "dup", Name = "层 2" }
            };
            Assert.Contains(TemplateLayerResolver.ValidateLayers(t2), i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            // Orphan element LayerId
            var t3 = CreateBaseTemplate();
            t3.Layers = new List<LabelLayer> { new LabelLayer { Id = "l1", Name = "层 1" } };
            t3.Elements[0].LayerId = "non_existent";
            Assert.Contains(TemplateLayerResolver.ValidateLayers(t3), i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "el_base");

            // Invalid DesignOpacity
            var t4 = CreateBaseTemplate();
            t4.Layers = new List<LabelLayer> { new LabelLayer { Id = "l1", Name = "层 1", DesignOpacity = 0.05 } };
            Assert.Contains(TemplateLayerResolver.ValidateLayers(t4), i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            // Conditional missing rules / missing field / non-numeric compare value
            var t5 = CreateBaseTemplate();
            t5.Layers = new List<LabelLayer>
            {
                new LabelLayer { Id = "l1", Name = "条件层", PrintMode = LayerPrintMode.Conditional, PrintWhen = null }
            };
            Assert.Contains(TemplateLayerResolver.ValidateLayers(t5), i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            var t6 = CreateBaseTemplate();
            t6.Layers = new List<LabelLayer>
            {
                new LabelLayer
                {
                    Id = "l1", Name = "条件层", PrintMode = LayerPrintMode.Conditional,
                    PrintWhen = new LayerConditionGroup
                    {
                        Rules = new List<LayerConditionRule>
                        {
                            new LayerConditionRule { SourceName = "MissingField", Operator = LayerConditionOperator.Equals, CompareValue = "X" }
                        }
                    }
                }
            };
            Assert.Contains(TemplateLayerResolver.ValidateLayers(t6), i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            var t7 = CreateBaseTemplate();
            t7.Layers = new List<LabelLayer>
            {
                new LabelLayer
                {
                    Id = "l1", Name = "条件层", PrintMode = LayerPrintMode.Conditional,
                    PrintWhen = new LayerConditionGroup
                    {
                        Rules = new List<LayerConditionRule>
                        {
                            new LayerConditionRule { SourceName = "Qty", Operator = LayerConditionOperator.GreaterThan, CompareValue = "not_a_number" }
                        }
                    }
                }
            };
            Assert.Contains(TemplateLayerResolver.ValidateLayers(t7), i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            // Repository load rejects v12+
            var tmpPath = Path.Combine(Path.GetTempPath(), $"labelcraft-v12-{Guid.NewGuid():N}.albl");
            try
            {
                var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                using (var fs = new FileStream(tmpPath, FileMode.Create))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    var futureVer = TemplateManifest.MaxSupportedSchemaVersion + 1;
                    using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open(), utf8NoBom))
                        await w.WriteAsync($"{{\"schemaVersion\":{futureVer}}}");
                    using (var w = new StreamWriter(zip.CreateEntry("template.json").Open(), utf8NoBom))
                        await w.WriteAsync($"{{\"schemaVersion\":{futureVer},\"name\":\"Future\",\"page\":{{}},\"calibrationOffset\":{{}},\"fields\":[],\"elements\":[]}}");
                }

                var repo = new AlblTemplateRepository();
                var ex = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(tmpPath));
                Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, ex.ErrorCode);
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Fact]
        public void TC_LYR_09_AllTenOperatorsAndLogicalAndOr_EvaluateAccurately()
        {
            var tpl = CreateBaseTemplate();
            var values = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["f_type"] = "RoHS-VIP",
                ["f_qty"] = "15.5",
                ["f_note"] = ""
            };

            bool Eval(string src, LayerConditionOperator op, string? cmp, bool ignoreCase = false)
            {
                var layer = new LabelLayer
                {
                    Id = "lc", Name = "C", PrintMode = LayerPrintMode.Conditional,
                    PrintWhen = new LayerConditionGroup
                    {
                        LogicalOperator = LayerConditionLogicalOperator.And,
                        Rules = new List<LayerConditionRule>
                        {
                            new LayerConditionRule { SourceName = src, Operator = op, CompareValue = cmp, IgnoreCase = ignoreCase }
                        }
                    }
                };
                return TemplateLayerResolver.EvaluateLayerPrintCondition(tpl, layer, values);
            }

            Assert.True(Eval("Type", LayerConditionOperator.Equals, "RoHS-VIP"));
            Assert.False(Eval("Type", LayerConditionOperator.Equals, "rohs-vip", ignoreCase: false));
            Assert.True(Eval("Type", LayerConditionOperator.Equals, "rohs-vip", ignoreCase: true));
            Assert.True(Eval("Type", LayerConditionOperator.NotEquals, "OTHER"));
            Assert.True(Eval("Type", LayerConditionOperator.Contains, "VIP"));
            Assert.True(Eval("Type", LayerConditionOperator.Contains, "vip", ignoreCase: true));
            Assert.True(Eval("Type", LayerConditionOperator.NotContains, "HAZARD"));
            Assert.True(Eval("Note", LayerConditionOperator.IsEmpty, null));
            Assert.False(Eval("Type", LayerConditionOperator.IsEmpty, null));
            Assert.True(Eval("Type", LayerConditionOperator.IsNotEmpty, null));
            Assert.False(Eval("Note", LayerConditionOperator.IsNotEmpty, null));
            Assert.True(Eval("Qty", LayerConditionOperator.GreaterThan, "10"));
            Assert.False(Eval("Qty", LayerConditionOperator.GreaterThan, "15.5"));
            Assert.True(Eval("Qty", LayerConditionOperator.GreaterThanOrEqual, "15.5"));
            Assert.True(Eval("Qty", LayerConditionOperator.LessThan, "20"));
            Assert.True(Eval("Qty", LayerConditionOperator.LessThanOrEqual, "15.5"));

            // OR combination
            var orLayer = new LabelLayer
            {
                Id = "lor", Name = "OR", PrintMode = LayerPrintMode.Conditional,
                PrintWhen = new LayerConditionGroup
                {
                    LogicalOperator = LayerConditionLogicalOperator.Or,
                    Rules = new List<LayerConditionRule>
                    {
                        new LayerConditionRule { SourceName = "Type", Operator = LayerConditionOperator.Equals, CompareValue = "NOPE" },
                        new LayerConditionRule { SourceName = "Qty", Operator = LayerConditionOperator.GreaterThan, CompareValue = "10" }
                    }
                }
            };
            Assert.True(TemplateLayerResolver.EvaluateLayerPrintCondition(tpl, orLayer, values));
        }

        [Fact]
        public void TC_LYR_11_LabelValidator_SkipsNeverAndFalseConditionalElements_ButRejectsInvalidPrintWhen()
        {
            var tpl = CreateBaseTemplate();
            tpl.Page.LabelShape = LabelPageShape.Ellipse;
            tpl.Layers = new List<LabelLayer>
            {
                new LabelLayer { Id = "l_main", Name = "主层", PrintMode = LayerPrintMode.Always },
                new LabelLayer { Id = "l_never", Name = "预印层", PrintMode = LayerPrintMode.Never },
                new LabelLayer
                {
                    Id = "l_cond", Name = "条件层", PrintMode = LayerPrintMode.Conditional,
                    PrintWhen = new LayerConditionGroup
                    {
                        Rules = new List<LayerConditionRule>
                        {
                            new LayerConditionRule { SourceName = "Type", Operator = LayerConditionOperator.Equals, CompareValue = "VIP" }
                        }
                    }
                }
            };
            // Put base element safely inside ellipse
            tpl.Elements[0].LayerId = "l_main";
            tpl.Elements[0].XMm = 25; tpl.Elements[0].YMm = 20; tpl.Elements[0].WidthMm = 30; tpl.Elements[0].HeightMm = 10;

            // Put out-of-ellipse element on Never layer & Conditional layer
            tpl.Elements.Add(new TextElement
            {
                Id = "el_never_corner", LayerId = "l_never", XMm = 0, YMm = 0, WidthMm = 10, HeightMm = 10,
                FontFamily = "Arial", FontSizePt = 10, Segments = new List<DataSegment> { DataSegment.Fixed("PRE") }
            });
            tpl.Elements.Add(new TextElement
            {
                Id = "el_cond_corner", LayerId = "l_cond", XMm = 0, YMm = 0, WidthMm = 10, HeightMm = 10,
                FontFamily = "Arial", FontSizePt = 10, Segments = new List<DataSegment> { DataSegment.Fixed("VIP") }
            });

            var validator = new LabelValidator();
            var media = new PrinterMediaInfo { PrinterName = "Test", IsAvailable = true, DpiX = 203, DpiY = 203 };

            // When Type != VIP -> both Never and Conditional layers skipped -> Valid!
            var resFalse = validator.ValidateBeforeExpand(tpl, media, new Dictionary<string, string> { ["f_type"] = "STD" });
            Assert.True(resFalse.IsValid);

            // When Type == VIP -> Conditional layer active -> el_cond_corner triggers TextOverflow!
            var resTrue = validator.ValidateBeforeExpand(tpl, media, new Dictionary<string, string> { ["f_type"] = "VIP" });
            Assert.False(resTrue.IsValid);
            Assert.Contains(resTrue.Issues, i => i.ErrorCode == LabelCraftErrorCode.TextOverflow && i.ElementId == "el_cond_corner");
            Assert.DoesNotContain(resTrue.Issues, i => i.ElementId == "el_never_corner");
        }

        [Fact]
        public void TC_LYR_12_BtwXmlMigrationAnalyzer_ExtractsLayersReadOnly_AndPreservesSourceHash()
        {
            const string btxml = """
            <?xml version="1.0" encoding="utf-8"?>
            <Response Version="2.0">
              <Command Name="Export">
                <ExportPrintPreviewToImage>
                  <Summary>
                    <LabelWidth>3150</LabelWidth>
                    <LabelHeight>1969</LabelHeight>
                  </Summary>
                  <Layers>
                    <Layer Id="bg" Name="预印底图" Visible="true" Locked="true" PrintMode="Never" Opacity="40" />
                    <Layer Id="main" Name="主内容" Visible="true" Locked="false" PrintMode="Always" />
                    <Layer Id="cond" Name="条件警示" Visible="true" Locked="false" PrintMode="Conditional">
                      <PrintWhen>Value = "HAZARD"</PrintWhen>
                    </Layer>
                  </Layers>
                  <Object Name="BgText" Type="Text" Layer="预印底图">
                    <SubString Type="Embedded"><Value>PREPRINT</Value></SubString>
                  </Object>
                  <Object Name="MainCode" Type="Barcode" Subtype="Code 128" Layer="main">
                    <SubString Type="Embedded" Sharename="PartNo"><Value>P-100</Value></SubString>
                  </Object>
                </ExportPrintPreviewToImage>
              </Command>
            </Response>
            """;

            var tmpXml = Path.Combine(Path.GetTempPath(), $"labelcraft-btxml-lyr-{Guid.NewGuid():N}.xml");
            try
            {
                File.WriteAllText(tmpXml, btxml, Encoding.UTF8);
                var hashBefore = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(tmpXml)));

                var analyzer = new BtwXmlMigrationAnalyzer();
                var draft = analyzer.AnalyzeBtxmlResponseFile(tmpXml);

                var hashAfter = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(tmpXml)));
                Assert.Equal(hashBefore, hashAfter);

                Assert.NotNull(draft.DraftTemplate.Template.Layers);
                Assert.Equal(3, draft.DraftTemplate.Template.Layers!.Count);
                Assert.Equal("预印底图", draft.DraftTemplate.Template.Layers[0].Name);
                Assert.Equal(LayerPrintMode.Never, draft.DraftTemplate.Template.Layers[0].PrintMode);
                Assert.True(draft.DraftTemplate.Template.Layers[0].IsLocked);
                Assert.Equal(0.4, draft.DraftTemplate.Template.Layers[0].DesignOpacity, 2);

                Assert.Equal("主内容", draft.DraftTemplate.Template.Layers[1].Name);
                Assert.Equal(LayerPrintMode.Always, draft.DraftTemplate.Template.Layers[1].PrintMode);

                // Conditional script safely downgraded to Always with explicit MigrationRiskItem
                Assert.Equal("条件警示", draft.DraftTemplate.Template.Layers[2].Name);
                Assert.Equal(LayerPrintMode.Always, draft.DraftTemplate.Template.Layers[2].PrintMode);
                Assert.Contains(draft.Risks, r => r.RiskType == "LayerPrintConditionUnsupported");

                // Object layer ownership preserved
                var bgObj = draft.DraftTemplate.Template.Elements.First(e => e.Name == "BgText");
                var mainObj = draft.DraftTemplate.Template.Elements.First(e => e.Name == "MainCode");
                Assert.Equal("bg", bgObj.LayerId);
                Assert.Equal("main", mainObj.LayerId);
            }
            finally
            {
                if (File.Exists(tmpXml)) File.Delete(tmpXml);
            }
        }

        [Theory]
        [InlineData(LayerPrintMode.Always)]
        [InlineData(LayerPrintMode.Never)]
        public async Task NonConditionalLayer_WithInvalidPrintWhen_FailsClosedOnLoadAndValidation(LayerPrintMode printMode)
        {
            var repo = new AlblTemplateRepository();
            var validator = new LabelValidator();
            var media = new PrinterMediaInfo { PrinterName = "Test", IsAvailable = true, DpiX = 203, DpiY = 203 };

            // Case 1: missing data source reference in PrintWhen even when PrintMode != Conditional
            var missingSourceTemplate = new LabelTemplate
            {
                Name = "NonConditionalMissingSource",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 },
                Fields = new List<TemplateField>
                {
                    new TemplateField { Id = "f_qty", DisplayName = "QTY", SdkFieldName = "QTY", SourceType = FieldSourceType.ManualInput, DefaultValue = "10" }
                },
                Layers = new List<LabelLayer>
                {
                    new LabelLayer
                    {
                        Id = "layer-1",
                        Name = "层 1",
                        PrintMode = printMode,
                        PrintWhen = new LayerConditionGroup
                        {
                            LogicalOperator = LayerConditionLogicalOperator.And,
                            Rules = new List<LayerConditionRule>
                            {
                                new LayerConditionRule
                                {
                                    SourceName = "NON_EXISTENT_FIELD",
                                    Operator = LayerConditionOperator.Equals,
                                    CompareValue = "1"
                                }
                            }
                        }
                    }
                }
            };

            var valRes1 = validator.ValidateBeforeExpand(missingSourceTemplate, media, new Dictionary<string, string>());
            Assert.False(valRes1.IsValid);
            Assert.Contains(valRes1.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.FieldName == "NON_EXISTENT_FIELD");

            var tmp1 = Path.Combine(Path.GetTempPath(), $"labelcraft-r1-01-src-{Guid.NewGuid():N}.albl");
            try
            {
                await repo.SaveTemplateAsync(tmp1, new LoadedTemplate { Template = missingSourceTemplate });
                var ex1 = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(tmp1));
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex1.ErrorCode);
            }
            finally
            {
                if (File.Exists(tmp1)) File.Delete(tmp1);
            }

            // Case 2: invalid numeric compare value in PrintWhen even when PrintMode != Conditional
            var badNumTemplate = new LabelTemplate
            {
                Name = "NonConditionalBadNum",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 },
                Fields = new List<TemplateField>
                {
                    new TemplateField { Id = "f_qty", DisplayName = "QTY", SdkFieldName = "QTY", SourceType = FieldSourceType.ManualInput, DefaultValue = "10" }
                },
                Layers = new List<LabelLayer>
                {
                    new LabelLayer
                    {
                        Id = "layer-1",
                        Name = "层 1",
                        PrintMode = printMode,
                        PrintWhen = new LayerConditionGroup
                        {
                            LogicalOperator = LayerConditionLogicalOperator.And,
                            Rules = new List<LayerConditionRule>
                            {
                                new LayerConditionRule
                                {
                                    SourceName = "QTY",
                                    Operator = LayerConditionOperator.GreaterThan,
                                    CompareValue = "not-a-number"
                                }
                            }
                        }
                    }
                }
            };

            var valRes2 = validator.ValidateBeforeExpand(badNumTemplate, media, new Dictionary<string, string>());
            Assert.False(valRes2.IsValid);
            Assert.Contains(valRes2.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.FieldName == "QTY");

            var tmp2 = Path.Combine(Path.GetTempPath(), $"labelcraft-r1-01-num-{Guid.NewGuid():N}.albl");
            try
            {
                await repo.SaveTemplateAsync(tmp2, new LoadedTemplate { Template = badNumTemplate });
                var ex2 = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(tmp2));
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex2.ErrorCode);
            }
            finally
            {
                if (File.Exists(tmp2)) File.Delete(tmp2);
            }
        }

        [Fact]
        public void R3A2_BtwMigration_AlwaysWithPrintWhen_AndUnmatchedLayerRef_RecordExplicitRisks()
        {
            var btxml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Response Version=""2.0"">
  <Summary><LabelWidth>2362</LabelWidth><LabelHeight>1575</LabelHeight></Summary>
  <Layers>
    <Layer Id=""bg"" Name=""预印底图"" PrintMode=""Never"" Locked=""true"" />
    <Layer Id=""main"" Name=""主内容"" PrintMode=""Always"">
      <PrintWhen>Field(""Type"") = ""EXPORT""</PrintWhen>
    </Layer>
  </Layers>
  <Objects>
    <Object Name=""OrphanText"" Type=""Text"" LayerId=""deleted-layer""><Value>HELLO</Value></Object>
  </Objects>
</Response>";
            var tmpXml = Path.Combine(Path.GetTempPath(), $"labelcraft-r3a2-{Guid.NewGuid():N}.xml");
            try
            {
                File.WriteAllText(tmpXml, btxml, Encoding.UTF8);
                var analyzer = new BtwXmlMigrationAnalyzer();
                var draft = analyzer.AnalyzeBtxmlResponseFile(tmpXml);

                // R3A2-01: PrintMode="Always" + <PrintWhen> must still record LayerPrintConditionUnsupported
                Assert.Contains(draft.Risks, r => r.RiskType == "LayerPrintConditionUnsupported" && r.ObjectName == "主内容");

                // R3A2-02: Unmatched layer reference must record LayerReferenceUnmatched and fall back to printable Always layer ("main"), not Never ("bg")
                Assert.Contains(draft.Risks, r => r.RiskType == "LayerReferenceUnmatched" && r.ObjectName == "OrphanText");
                var orphan = draft.DraftTemplate.Template.Elements.First(e => e.Name == "OrphanText");
                Assert.Equal("main", orphan.LayerId);
            }
            finally
            {
                if (File.Exists(tmpXml)) File.Delete(tmpXml);
            }
        }
    }
}
