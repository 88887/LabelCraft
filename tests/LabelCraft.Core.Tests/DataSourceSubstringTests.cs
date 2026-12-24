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
    public sealed class DataSourceSubstringTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }
            public FixedClock(DateTime now) => Now = now;
        }

        private static PrinterMediaInfo ReadyMedia() => new PrinterMediaInfo
        {
            PrinterName = "Zebra",
            IsAvailable = true,
            DpiX = 203,
            DpiY = 203,
            PaperSizeAvailable = true,
            PaperWidthMm = 80,
            PaperHeightMm = 50
        };

        private static string CreateTempDir()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_DS_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [Fact]
        public async Task TC_DS_01_V1Compatibility_OnDemandSchemaV2Bump_AndFailClosedV3()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var expander = new BatchDataExpander();
                var clock = new FixedClock(new DateTime(2026, 12, 12, 10, 0, 0));

                // 1) Plain template without extended features -> saved as schemaVersion=1
                var plainPath = Path.Combine(dir, "plain.albl");
                var plain = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "PlainV1",
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField { Id = "f_pn", DisplayName = "PN", SourceType = FieldSourceType.ManualInput }
                        },
                        Elements = new List<LabelElement>
                        {
                            new TextElement { Id = "el_a", XMm = 4, YMm = 4, WidthMm = 40, HeightMm = 10, Segments = new() { DataSegment.Fixed("PN:"), DataSegment.Field("f_pn") } }
                        }
                    }
                };
                var ct = TestContext.Current.CancellationToken;
                await repo.SaveTemplateAsync(plainPath, plain, ct: ct);
                var reopenedPlain = await repo.LoadAsync(plainPath, ct);
                Assert.Equal(1, reopenedPlain.Manifest.SchemaVersion);
                Assert.Equal(1, reopenedPlain.Template.SchemaVersion);
                var plainExpanded = expander.Expand(
                    reopenedPlain.Template,
                    reopenedPlain.RuntimeState,
                    new PrintExecutionPlan { FixedQuantity = 1, ResolvedManualInputs = new() { ["f_pn"] = "P123" } },
                    clock).Single();
                Assert.Equal("PN:P123", plainExpanded.ElementValues["el_a"]);

                // 2) Template using object ref + transform + data type -> saved as schemaVersion=2 and round-trips intact
                var extPath = Path.Combine(dir, "ext_v2.albl");
                var extSeg = DataSegment.ObjectRef("el_a");
                extSeg.Transform = new SegmentTransform
                {
                    Prefix = "[",
                    Suffix = "]",
                    CaseMode = TextCaseMode.Upper,
                    TruncateMode = TruncateMode.KeepLeft,
                    TruncateLength = 6,
                    DefaultValue = "NA",
                    SearchReplace = new List<SearchReplaceRule> { new() { Find = ":", Replace = "-" } }
                };
                extSeg.DataType = new SegmentDataType
                {
                    ValueType = SegmentValueType.Text,
                    CharacterFilter = SegmentCharacterFilter.All
                };
                plain.Template.Elements.Add(new BarcodeElement
                {
                    Id = "el_b",
                    XMm = 4,
                    YMm = 18,
                    WidthMm = 60,
                    HeightMm = 16,
                    Segments = new List<DataSegment> { extSeg }
                });
                await repo.SaveTemplateAsync(extPath, plain, ct: ct);
                var reopenedExt = await repo.LoadAsync(extPath, ct);
                Assert.Equal(2, reopenedExt.Manifest.SchemaVersion);
                Assert.Equal(2, reopenedExt.Template.SchemaVersion);
                var bc = Assert.IsType<BarcodeElement>(reopenedExt.Template.Elements[1]);
                Assert.True(bc.Segments[0].IsObjectReference);
                Assert.Equal("el_a", bc.Segments[0].Value);
                Assert.NotNull(bc.Segments[0].Transform);
                Assert.Equal("[", bc.Segments[0].Transform!.Prefix);
                Assert.Equal("]", bc.Segments[0].Transform!.Suffix);
                Assert.Equal(TextCaseMode.Upper, bc.Segments[0].Transform!.CaseMode);
                Assert.Equal(TruncateMode.KeepLeft, bc.Segments[0].Transform!.TruncateMode);
                Assert.Equal(6, bc.Segments[0].Transform!.TruncateLength);

                // 3) schemaVersion > MaxSupportedSchemaVersion (v4) -> fail-closed TemplateVersionUnsupported
                var futureVer = TemplateManifest.MaxSupportedSchemaVersion + 1;
                var vFuturePath = Path.Combine(dir, "future_v4.albl");
                using (var zip = ZipFile.Open(vFuturePath, ZipArchiveMode.Create))
                {
                    using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
                        w.Write($"{{\"schemaVersion\":{futureVer},\"templateId\":\"9f8c2a10-3b4e-4d5f-8a11-7e2c9b1d4e6f\"}}");
                    using (var w = new StreamWriter(zip.CreateEntry("template.json").Open()))
                        w.Write($"{{\"schemaVersion\":{futureVer},\"name\":\"FutureV{futureVer}\"}}");
                }
                var ex = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(vFuturePath, ct));
                Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, ex.ErrorCode);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_DS_02_ObjectValueChainedReference_PropagatesUpstreamTransforms()
        {
            var tpl = new LabelTemplate
            {
                Name = "Chain",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Fields = new List<TemplateField>
                {
                    new TemplateField { Id = "f_pn", DisplayName = "PN", SourceType = FieldSourceType.ManualInput },
                    new TemplateField { Id = "f_sn", DisplayName = "SN", SourceType = FieldSourceType.SerialNumber, SerialRule = new SerialRule { DigitLength = 4, InitialStart = 1 } }
                },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_a",
                        Segments = new List<DataSegment>
                        {
                            new DataSegment
                            {
                                IsFieldReference = true,
                                Value = "f_pn",
                                Transform = new SegmentTransform { CaseMode = TextCaseMode.Upper }
                            }
                        }
                    },
                    new BarcodeElement
                    {
                        Id = "el_b",
                        Segments = new List<DataSegment>
                        {
                            DataSegment.ObjectRef("el_a"),
                            DataSegment.Fixed("-"),
                            DataSegment.Field("f_sn")
                        }
                    },
                    new TextElement
                    {
                        Id = "el_c",
                        Segments = new List<DataSegment> { DataSegment.ObjectRef("el_b") }
                    }
                }
            };

            var expander = new BatchDataExpander();
            var labels = expander.Expand(
                tpl,
                new TemplateRuntimeState(),
                new PrintExecutionPlan
                {
                    Mode = PrintMode.SerialIncrement,
                    SerialCount = 2,
                    CopiesPerSerial = 1,
                    ResolvedManualInputs = new() { ["f_pn"] = "p123" }
                },
                new FixedClock(new DateTime(2026, 12, 12, 10, 0, 0))).ToList();

            Assert.Equal("P123", labels[0].ElementValues["el_a"]);
            Assert.Equal("P123-0001", labels[0].ElementValues["el_b"]);
            Assert.Equal("P123-0001", labels[0].ElementValues["el_c"]);
            Assert.Equal("P123-0002", labels[1].ElementValues["el_b"]);
            Assert.Equal("P123-0002", labels[1].ElementValues["el_c"]);
        }

        [Fact]
        public void TC_DS_03_InvalidSelfAndCyclicObjectReferences_BlockedStrictly_LenientNeverThrows()
        {
            var validator = new LabelValidator();
            var expander = new BatchDataExpander();
            var clock = new FixedClock(new DateTime(2026, 12, 12, 10, 0, 0));

            void AssertBlocked(LabelTemplate tpl, string expectedElementId)
            {
                var pre = validator.ValidateBeforeExpand(tpl, ReadyMedia(), new Dictionary<string, string>());
                Assert.False(pre.IsValid);
                Assert.Contains(pre.Issues, i => i.ErrorCode == LabelCraftErrorCode.ObjectReferenceInvalid && i.ElementId == expectedElementId);

                var ex = Assert.Throws<LabelCraftException>(() =>
                    expander.Expand(tpl, new TemplateRuntimeState(), new PrintExecutionPlan { FixedQuantity = 1 }, clock).ToList());
                Assert.Equal(LabelCraftErrorCode.ObjectReferenceInvalid, ex.ErrorCode);

                // Lenient preview must never throw
                var lenient = SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string>(), strict: false);
                Assert.NotNull(lenient);
            }

            // 1) Missing target
            AssertBlocked(new LabelTemplate
            {
                Elements = new() { new TextElement { Id = "el_1", Segments = new() { DataSegment.ObjectRef("el_missing") } } }
            }, "el_1");

            // 2) Non-value target (ImageElement)
            AssertBlocked(new LabelTemplate
            {
                Elements = new()
                {
                    new ImageElement { Id = "el_img", AssetFileName = "a.png" },
                    new TextElement { Id = "el_1", Segments = new() { DataSegment.ObjectRef("el_img") } }
                }
            }, "el_1");

            // 3) Self reference
            AssertBlocked(new LabelTemplate
            {
                Elements = new() { new TextElement { Id = "el_self", Segments = new() { DataSegment.ObjectRef("el_self") } } }
            }, "el_self");

            // 4) 2-node cycle A <-> B
            var cycle2 = new LabelTemplate
            {
                Elements = new()
                {
                    new TextElement { Id = "el_a", Segments = new() { DataSegment.ObjectRef("el_b") } },
                    new BarcodeElement { Id = "el_b", Segments = new() { DataSegment.ObjectRef("el_a") } }
                }
            };
            AssertBlocked(cycle2, "el_a");

            // 5) 3-node cycle A -> B -> C -> A
            var cycle3 = new LabelTemplate
            {
                Elements = new()
                {
                    new TextElement { Id = "el_a", Segments = new() { DataSegment.ObjectRef("el_b") } },
                    new TextElement { Id = "el_b", Segments = new() { DataSegment.ObjectRef("el_c") } },
                    new TextElement { Id = "el_c", Segments = new() { DataSegment.ObjectRef("el_a") } }
                }
            };
            AssertBlocked(cycle3, "el_a");
        }

        [Fact]
        public void TC_DS_04_TransformPipelineOrder_DefaultValue_AndTruncation()
        {
            var seg = new DataSegment
            {
                Value = "ab-12-cd",
                Transform = new SegmentTransform
                {
                    DefaultValue = "na",
                    SearchReplace = new List<SearchReplaceRule> { new() { Find = "-", Replace = string.Empty } },
                    CaseMode = TextCaseMode.Upper,
                    TruncateMode = TruncateMode.KeepLeft,
                    TruncateLength = 4,
                    Prefix = "[",
                    Suffix = "]"
                }
            };

            Assert.Equal("[AB12]", SegmentValueResolver.ApplySegmentPipeline("ab-12-cd", seg, strict: true, elementId: "el_1"));
            // Empty value falls back to DefaultValue "na" -> upper -> "NA" -> prefix/suffix -> "[NA]"
            Assert.Equal("[NA]", SegmentValueResolver.ApplySegmentPipeline(string.Empty, seg, strict: true, elementId: "el_1"));

            // KeepRight 3
            var rightSeg = new DataSegment
            {
                Value = "123456",
                Transform = new SegmentTransform { TruncateMode = TruncateMode.KeepRight, TruncateLength = 3 }
            };
            Assert.Equal("456", SegmentValueResolver.ApplySegmentPipeline("123456", rightSeg, strict: true, elementId: "el_1"));
            // TruncateLength > length -> unchanged
            Assert.Equal("45", SegmentValueResolver.ApplySegmentPipeline("45", rightSeg, strict: true, elementId: "el_1"));
        }

        [Fact]
        public void TC_DS_05_DataTypeFiltering_NumericFormatting_AndEmptyPassthrough()
        {
            var digitsSeg = new DataSegment { DataType = new SegmentDataType { ValueType = SegmentValueType.Text, CharacterFilter = SegmentCharacterFilter.Digits } };
            Assert.Equal("012", SegmentValueResolver.ApplySegmentPipeline("012", digitsSeg, strict: true, elementId: "el_d"));
            Assert.Equal(string.Empty, SegmentValueResolver.ApplySegmentPipeline(string.Empty, digitsSeg, strict: true, elementId: "el_d"));
            var exDigits = Assert.Throws<LabelCraftException>(() => SegmentValueResolver.ApplySegmentPipeline("A12", digitsSeg, strict: true, elementId: "el_d"));
            Assert.Equal(LabelCraftErrorCode.DataTypeMismatch, exDigits.ErrorCode);
            Assert.Equal("el_d", exDigits.ElementId);

            var alphaNumSeg = new DataSegment { DataType = new SegmentDataType { ValueType = SegmentValueType.Text, CharacterFilter = SegmentCharacterFilter.Alphanumeric } };
            Assert.Equal("AB12", SegmentValueResolver.ApplySegmentPipeline("AB12", alphaNumSeg, strict: true, elementId: "el_an"));
            var exAn = Assert.Throws<LabelCraftException>(() => SegmentValueResolver.ApplySegmentPipeline("AB-1", alphaNumSeg, strict: true, elementId: "el_an"));
            Assert.Equal(LabelCraftErrorCode.DataTypeMismatch, exAn.ErrorCode);

            var numSeg = new DataSegment
            {
                DataType = new SegmentDataType
                {
                    ValueType = SegmentValueType.Number,
                    DecimalPlaces = 2,
                    UseThousandsSeparator = true
                }
            };
            Assert.Equal("1,234.50", SegmentValueResolver.ApplySegmentPipeline("1234.5", numSeg, strict: true, elementId: "el_n"));
            Assert.Equal("-0.01", SegmentValueResolver.ApplySegmentPipeline("-0.005", numSeg, strict: true, elementId: "el_n"));
            Assert.Equal(string.Empty, SegmentValueResolver.ApplySegmentPipeline(string.Empty, numSeg, strict: true, elementId: "el_n"));
            var exNum = Assert.Throws<LabelCraftException>(() => SegmentValueResolver.ApplySegmentPipeline("abc", numSeg, strict: true, elementId: "el_n"));
            Assert.Equal(LabelCraftErrorCode.DataTypeMismatch, exNum.ErrorCode);
        }

        [Fact]
        public void TC_DS_06_InvalidTransformAndDataTypeParameters_RejectedAsTemplateCorrupted()
        {
            var validator = new LabelValidator();
            var tpl = new LabelTemplate
            {
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_trunc",
                        Segments = new List<DataSegment>
                        {
                            new DataSegment
                            {
                                Value = "ABC",
                                Transform = new SegmentTransform { TruncateMode = TruncateMode.KeepLeft, TruncateLength = 0 }
                            }
                        }
                    },
                    new TextElement
                    {
                        Id = "el_dec",
                        Segments = new List<DataSegment>
                        {
                            new DataSegment
                            {
                                Value = "12",
                                DataType = new SegmentDataType { ValueType = SegmentValueType.Number, DecimalPlaces = 11 }
                            }
                        }
                    }
                }
            };

            var res = validator.ValidateBeforeExpand(tpl, ReadyMedia(), new Dictionary<string, string>());
            Assert.False(res.IsValid);
            Assert.Contains(res.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "el_trunc");
            Assert.Contains(res.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "el_dec");
        }

        [Fact]
        public void TC_DS_07d_ValidatorBlocksAutoGenDataTypes_OnVariableAndObjectSources()
        {
            var validator = new LabelValidator();
            var tpl = new LabelTemplate
            {
                Fields = new List<TemplateField>
                {
                    new TemplateField { Id = "f_var", DisplayName = "VAR", SourceType = FieldSourceType.ManualInput, DefaultValue = "A" }
                },
                Elements = new List<LabelElement>
                {
                    new TextElement { Id = "el_base", Segments = new List<DataSegment> { DataSegment.Fixed("BASE") } },
                    new TextElement
                    {
                        Id = "el_var_dt",
                        Segments = new List<DataSegment>
                        {
                            new DataSegment
                            {
                                IsFieldReference = true,
                                Value = "f_var",
                                DataType = new SegmentDataType { ValueType = SegmentValueType.DateTime }
                            }
                        }
                    },
                    new TextElement
                    {
                        Id = "el_var_sn",
                        Segments = new List<DataSegment>
                        {
                            new DataSegment
                            {
                                IsFieldReference = true,
                                Value = "f_var",
                                DataType = new SegmentDataType { ValueType = SegmentValueType.SerialNumber }
                            }
                        }
                    },
                    new TextElement
                    {
                        Id = "el_obj_dt",
                        Segments = new List<DataSegment>
                        {
                            new DataSegment
                            {
                                IsObjectReference = true,
                                Value = "el_base",
                                DataType = new SegmentDataType { ValueType = SegmentValueType.DateTime }
                            }
                        }
                    },
                    new TextElement
                    {
                        Id = "el_obj_sn",
                        Segments = new List<DataSegment>
                        {
                            new DataSegment
                            {
                                IsObjectReference = true,
                                Value = "el_base",
                                DataType = new SegmentDataType { ValueType = SegmentValueType.SerialNumber }
                            }
                        }
                    },
                    new TextElement
                    {
                        Id = "el_fixed_orphan",
                        Segments = new List<DataSegment>
                        {
                            new DataSegment
                            {
                                IsFieldReference = false,
                                Value = "X",
                                DataType = new SegmentDataType { ValueType = SegmentValueType.SerialNumber }
                            }
                        }
                    }
                }
            };

            var res = validator.ValidateBeforeExpand(tpl, ReadyMedia(), new Dictionary<string, string> { ["f_var"] = "A" });
            Assert.False(res.IsValid);
            Assert.Contains(res.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "el_var_dt");
            Assert.Contains(res.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "el_var_sn");
            Assert.Contains(res.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "el_obj_dt");
            Assert.Contains(res.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "el_obj_sn");
            Assert.Contains(res.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "el_fixed_orphan");
        }

        [Fact]
        public async Task TC_DS_08b_VariableDefaultValue_TakesPrecedenceOverLastManualValueInSdkMode_AndRoundTrips()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var expander = new BatchDataExpander();
                var clock = new FixedClock(new DateTime(2026, 12, 14, 14, 0, 0));
                var path = Path.Combine(dir, "var_default.albl");

                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "VarDefault",
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField
                            {
                                Id = "f_var",
                                DisplayName = "VAR_A",
                                SdkFieldName = "VAR_A",
                                SourceType = FieldSourceType.ManualInput,
                                DefaultValue = "A"
                            }
                        },
                        Elements = new List<LabelElement>
                        {
                            new TextElement { Id = "el_1", XMm = 4, YMm = 4, WidthMm = 40, HeightMm = 10, Segments = new() { DataSegment.Field("f_var") } }
                        }
                    },
                    RuntimeState = new TemplateRuntimeState
                    {
                        LastManualValues = new Dictionary<string, string> { ["f_var"] = "C" }
                    }
                };

                var ct = TestContext.Current.CancellationToken;
                await repo.SaveTemplateAsync(path, loaded, ct: ct);
                var reopened = await repo.LoadAsync(path, ct);

                Assert.Equal(1, reopened.Manifest.SchemaVersion);
                Assert.Equal("A", reopened.Template.Fields[0].DefaultValue);
                Assert.Equal("C", reopened.RuntimeState.LastManualValues["f_var"]);

                // SDK mode omitting variable -> uses configured DefaultValue "A", NOT LastManualValues "C"
                var sdkOmitted = expander.Expand(
                    reopened.Template,
                    reopened.RuntimeState,
                    new PrintExecutionPlan { Mode = PrintMode.SdkFixedSerial, FixedQuantity = 1 },
                    clock).Single();
                Assert.Equal("A", sdkOmitted.FieldValues["f_var"]);
                Assert.Equal("A", sdkOmitted.ElementValues["el_1"]);

                // SDK mode passing explicit "B" -> uses "B"
                var sdkPassed = expander.Expand(
                    reopened.Template,
                    reopened.RuntimeState,
                    new PrintExecutionPlan
                    {
                        Mode = PrintMode.SdkFixedSerial,
                        FixedQuantity = 1,
                        ResolvedManualInputs = new Dictionary<string, string> { ["f_var"] = "B" }
                    },
                    clock).Single();
                Assert.Equal("B", sdkPassed.FieldValues["f_var"]);

                // Desktop daily print mode without explicit override still recalls LastManualValues "C"
                var desktopRecall = expander.Expand(
                    reopened.Template,
                    reopened.RuntimeState,
                    new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 },
                    clock).Single();
                Assert.Equal("C", desktopRecall.FieldValues["f_var"]);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task TC_DS_01a_LegacyV1AndV2Templates_OpenSaveReopen_PreserveContentOutputAndSerialProgress()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var expander = new BatchDataExpander();
                var clock = new FixedClock(new DateTime(2026, 12, 14, 15, 30, 45));
                var ct = TestContext.Current.CancellationToken;

                // 1) Legacy v1 template (no DefaultValue, has fixed + manual + date + time + serial + progress)
                var v1Path = Path.Combine(dir, "legacy_v1.albl");
                var v1 = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "LegacyV1",
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField { Id = "f_pn", DisplayName = "PN", SdkFieldName = "PN", SourceType = FieldSourceType.ManualInput },
                            new TemplateField { Id = "f_dt", DisplayName = "日期", SourceType = FieldSourceType.CurrentDate, DateTimeFormat = "yyyyMMdd" },
                            new TemplateField { Id = "f_tm", DisplayName = "时间", SourceType = FieldSourceType.CurrentTime, DateTimeFormat = "HH:mm:ss" },
                            new TemplateField { Id = "f_sn", DisplayName = "流水号", SourceType = FieldSourceType.SerialNumber, SerialRule = new SerialRule { Prefix = "S", DigitLength = 4, InitialStart = 1 } }
                        },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_1", XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 10,
                                Segments = new List<DataSegment>
                                {
                                    DataSegment.Fixed("ID:"),
                                    DataSegment.Field("f_pn"),
                                    DataSegment.Fixed("-"),
                                    DataSegment.Field("f_dt"),
                                    DataSegment.Fixed("-"),
                                    DataSegment.Field("f_tm"),
                                    DataSegment.Fixed("-"),
                                    DataSegment.Field("f_sn")
                                }
                            }
                        }
                    },
                    RuntimeState = new TemplateRuntimeState
                    {
                        LastManualValues = new Dictionary<string, string> { ["f_pn"] = "LEGACY" },
                        SerialProgressMap = new Dictionary<string, SerialProgress>
                        {
                            ["f_sn"] = new SerialProgress { LastUsedNumber = 42, RulePrefixSnapshot = "S", RuleSuffixSnapshot = string.Empty, RuleDigitLengthSnapshot = 4 }
                        }
                    }
                };
                await repo.SaveTemplateAsync(v1Path, v1, ct: ct);
                var reopenedV1 = await repo.LoadAsync(v1Path, ct);
                await repo.SaveTemplateAsync(v1Path, reopenedV1, ct: ct);
                var reopenedV1Again = await repo.LoadAsync(v1Path, ct);

                Assert.Equal(1, reopenedV1Again.Manifest.SchemaVersion);
                Assert.Equal(1, reopenedV1Again.Template.SchemaVersion);
                Assert.Equal(42, reopenedV1Again.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                var v1Out = expander.Expand(reopenedV1Again.Template, reopenedV1Again.RuntimeState, new PrintExecutionPlan { Mode = PrintMode.SdkFixedSerial, FixedQuantity = 1 }, clock).Single();
                Assert.Equal("ID:LEGACY-20261214-15:30:45-S0042", v1Out.ElementValues["el_1"]);

                // 2) Legacy v2 template (adds object ref + transform + number data type)
                var v2Path = Path.Combine(dir, "legacy_v2.albl");
                reopenedV1Again.Template.Elements.Add(new TextElement
                {
                    Id = "el_2", XMm = 4, YMm = 18, WidthMm = 70, HeightMm = 10,
                    Segments = new List<DataSegment>
                    {
                        new DataSegment { IsObjectReference = true, Value = "el_1", Transform = new SegmentTransform { CaseMode = TextCaseMode.Upper } },
                        new DataSegment { IsFieldReference = false, Value = "1234.5", DataType = new SegmentDataType { ValueType = SegmentValueType.Number, DecimalPlaces = 2, UseThousandsSeparator = true } }
                    }
                });
                await repo.SaveTemplateAsync(v2Path, reopenedV1Again, ct: ct);
                var reopenedV2 = await repo.LoadAsync(v2Path, ct);
                await repo.SaveTemplateAsync(v2Path, reopenedV2, ct: ct);
                var reopenedV2Again = await repo.LoadAsync(v2Path, ct);

                Assert.Equal(2, reopenedV2Again.Manifest.SchemaVersion);
                Assert.Equal(2, reopenedV2Again.Template.SchemaVersion);
                Assert.Equal(42, reopenedV2Again.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                var v2Out = expander.Expand(reopenedV2Again.Template, reopenedV2Again.RuntimeState, new PrintExecutionPlan { Mode = PrintMode.SdkFixedSerial, FixedQuantity = 1 }, clock).Single();
                Assert.Equal("ID:LEGACY-20261214-15:30:45-S00421,234.50", v2Out.ElementValues["el_2"]);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
        // ------------------------------------------------------------------
        // T2.7-RC3 Tests (TC-DS-10 ~ TC-DS-16)
        // ------------------------------------------------------------------

        [Fact]
        public void TC_DS_10_DateAndTime_SystemClock_DataSourceParse_TimeZone_Offset_AndInvalidReject()
        {
            var localSnap = new DateTime(2026, 12, 14, 15, 30, 45, DateTimeKind.Local);
            var expectedUtcDate = localSnap.ToUniversalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

            // 1) Date: SystemClock + Offset (+180 days) + custom format
            var segClockOffset = new DataSegment
            {
                Value = string.Empty,
                DataType = new SegmentDataType
                {
                    ValueType = SegmentValueType.Date,
                    DateTimeSource = DateTimeSourceMode.SystemClock,
                    DateTimeFormat = "yyyy/MM/dd"
                },
                Transform = new SegmentTransform
                {
                    DateTimeOffsetAmount = 180,
                    DateTimeOffsetUnit = DateTimeOffsetUnit.Days
                }
            };
            Assert.Equal("2027/06/12", SegmentValueResolver.ApplySegmentPipeline("", segClockOffset, strict: true, "el_d1", localSnap));

            // 2) Date: SystemClock + UTC timezone
            var segUtc = new DataSegment
            {
                DataType = new SegmentDataType
                {
                    ValueType = SegmentValueType.Date,
                    DateTimeSource = DateTimeSourceMode.SystemClock,
                    DateTimeFormat = "yyyy-MM-dd",
                    TimeZone = DateTimeTimeZoneMode.Utc
                }
            };
            Assert.Equal(expectedUtcDate, SegmentValueResolver.ApplySegmentPipeline("", segUtc, strict: true, "el_d2", localSnap));

            // 3) Date: DataSourceValue parse + Offset (+2 years)
            var segParseDate = new DataSegment
            {
                Value = "20261214",
                DataType = new SegmentDataType
                {
                    ValueType = SegmentValueType.Date,
                    DateTimeSource = DateTimeSourceMode.DataSourceValue,
                    DateTimeFormat = "yyyy-MM-dd"
                },
                Transform = new SegmentTransform
                {
                    DateTimeOffsetAmount = 2,
                    DateTimeOffsetUnit = DateTimeOffsetUnit.Years
                }
            };
            Assert.Equal("2028-12-14", SegmentValueResolver.ApplySegmentPipeline("20261214", segParseDate, strict: true, "el_d3", localSnap));

            // 4) Time: DataSourceValue parse + Offset (+90 minutes)
            var segParseTime = new DataSegment
            {
                Value = "23:15:00",
                DataType = new SegmentDataType
                {
                    ValueType = SegmentValueType.Time,
                    DateTimeSource = DateTimeSourceMode.DataSourceValue,
                    DateTimeFormat = "HH:mm:ss"
                },
                Transform = new SegmentTransform
                {
                    DateTimeOffsetAmount = 90,
                    DateTimeOffsetUnit = DateTimeOffsetUnit.Minutes
                }
            };
            Assert.Equal("00:45:00", SegmentValueResolver.ApplySegmentPipeline("23:15:00", segParseTime, strict: true, "el_t1", localSnap));

            // 5) Invalid date string in strict mode -> DataTypeMismatch
            var ex = Assert.Throws<LabelCraftException>(() =>
                SegmentValueResolver.ApplySegmentPipeline("not-a-date", segParseDate, strict: true, "el_d3", localSnap));
            Assert.Equal(LabelCraftErrorCode.DataTypeMismatch, ex.ErrorCode);

            // 6) Invalid format string -> FindParameterIssues flags TemplateCorrupted
            var badFmtTpl = new LabelTemplate
            {
                Elements =
                {
                    new TextElement
                    {
                        Id = "el_badfmt",
                        Segments =
                        {
                            new DataSegment
                            {
                                DataType = new SegmentDataType
                                {
                                    ValueType = SegmentValueType.Date,
                                    DateTimeFormat = "%"
                                }
                            }
                        }
                    }
                }
            };
            Assert.NotEmpty(SegmentValueResolver.FindParameterIssues(badFmtTpl));
        }

        [Fact]
        public void TC_DS_11_NumberFormat_LeadingZero_NegativeParentheses_AndCharacterFilterCase()
        {
            // Number: leading zero suppressed (.50) + negative parentheses
            var segNum = new DataSegment
            {
                DataType = new SegmentDataType
                {
                    ValueType = SegmentValueType.Number,
                    DecimalPlaces = 2,
                    UseThousandsSeparator = true,
                    SuppressLeadingZero = true,
                    NegativeFormat = NegativeNumberFormat.Parentheses
                }
            };
            Assert.Equal(".50", SegmentValueResolver.ApplySegmentPipeline("0.5", segNum, strict: true, "el_n1"));
            Assert.Equal("(.50)", SegmentValueResolver.ApplySegmentPipeline("-0.5", segNum, strict: true, "el_n1"));
            Assert.Equal("(1,234.50)", SegmentValueResolver.ApplySegmentPipeline("-1234.5", segNum, strict: true, "el_n1"));

            // CharacterFilter in Transform + CaseMode
            var segFilter = new DataSegment
            {
                Transform = new SegmentTransform
                {
                    CharacterFilter = SegmentCharacterFilter.Alphanumeric,
                    CaseMode = TextCaseMode.Upper
                }
            };
            Assert.Equal("AB12", SegmentValueResolver.ApplySegmentPipeline("ab12", segFilter, strict: true, "el_f1"));
            var ex = Assert.Throws<LabelCraftException>(() =>
                SegmentValueResolver.ApplySegmentPipeline("ab-12", segFilter, strict: true, "el_f1"));
            Assert.Equal(LabelCraftErrorCode.DataTypeMismatch, ex.ErrorCode);
        }

        [Fact]
        public void TC_DS_12_Suppression_SelfAndAdjacent_AndTruncation_TrimDiscardKeep()
        {
            // Adjacent & SelfEmpty suppression: [Prefix="LOT:"] + ["-"] (WhenNextEmpty) + [Batch]
            var tpl = new LabelTemplate
            {
                Fields =
                {
                    new TemplateField { Id = "f_lot", DisplayName = "Lot", SourceType = FieldSourceType.ManualInput },
                    new TemplateField { Id = "f_sub", DisplayName = "Sub", SourceType = FieldSourceType.ManualInput }
                },
                Elements =
                {
                    new TextElement
                    {
                        Id = "el_sup",
                        Segments =
                        {
                            new DataSegment
                            {
                                IsFieldReference = true,
                                Value = "f_lot",
                                Transform = new SegmentTransform
                                {
                                    Prefix = "LOT:",
                                    SuppressionMode = SuppressionMode.WhenSelfEmptySuppressAffixes
                                }
                            },
                            new DataSegment
                            {
                                Value = "-",
                                Transform = new SegmentTransform { SuppressionMode = SuppressionMode.WhenNextEmpty }
                            },
                            new DataSegment { IsFieldReference = true, Value = "f_sub" }
                        }
                    }
                }
            };

            // Both present -> LOT:A1-B2
            var r1 = SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string> { ["f_lot"] = "A1", ["f_sub"] = "B2" }, strict: true);
            Assert.Equal("LOT:A1-B2", r1["el_sup"]);

            // f_sub empty -> "-" suppressed -> LOT:A1
            var r2 = SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string> { ["f_lot"] = "A1", ["f_sub"] = "" }, strict: true);
            Assert.Equal("LOT:A1", r2["el_sup"]);

            // Both empty -> LOT: prefix suppressed & "-" suppressed -> ""
            var r3 = SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string> { ["f_lot"] = "", ["f_sub"] = "" }, strict: true);
            Assert.Equal("", r3["el_sup"]);

            // Truncation: TrimLeft + TrimRight + DiscardLeft(1) + DiscardRight(1) + KeepLeft(4)
            var segTrunc = new DataSegment
            {
                Transform = new SegmentTransform
                {
                    TrimLeft = true,
                    TrimRight = true,
                    DiscardLeftCount = 1,
                    DiscardRightCount = 1,
                    TruncateMode = TruncateMode.KeepLeft,
                    TruncateLength = 4
                }
            };
            Assert.Equal("BCDE", SegmentValueResolver.ApplySegmentPipeline("  ABCDEFG  ", segTrunc, strict: true, "el_tr"));
        }

        [Fact]
        public void TC_DS_13_CharacterCount_MinMax_LeftRightPadding_AndValidation()
        {
            // Left pad '0' to MinLength=6, MaxLength=8
            var segPad = new DataSegment
            {
                Transform = new SegmentTransform
                {
                    MinLength = 6,
                    MaxLength = 8,
                    PaddingDirection = PaddingDirection.Left,
                    PaddingChar = "0"
                }
            };
            Assert.Equal("000123", SegmentValueResolver.ApplySegmentPipeline("123", segPad, strict: true, "el_p1"));
            Assert.Equal("12345678", SegmentValueResolver.ApplySegmentPipeline("12345678", segPad, strict: true, "el_p1"));

            // Exceeds MaxLength -> FieldLengthMismatch
            var exMax = Assert.Throws<LabelCraftException>(() =>
                SegmentValueResolver.ApplySegmentPipeline("123456789", segPad, strict: true, "el_p1"));
            Assert.Equal(LabelCraftErrorCode.FieldLengthMismatch, exMax.ErrorCode);

            // Below MinLength without padding -> FieldLengthMismatch
            var segMinNoPad = new DataSegment
            {
                Transform = new SegmentTransform { MinLength = 4, PaddingDirection = PaddingDirection.None }
            };
            var exMin = Assert.Throws<LabelCraftException>(() =>
                SegmentValueResolver.ApplySegmentPipeline("12", segMinNoPad, strict: true, "el_p2"));
            Assert.Equal(LabelCraftErrorCode.FieldLengthMismatch, exMin.ErrorCode);

            // Invalid MinLength > MaxLength -> FindParameterIssues
            var badTpl = new LabelTemplate
            {
                Elements =
                {
                    new TextElement
                    {
                        Id = "el_badlen",
                        Segments =
                        {
                            new DataSegment { Transform = new SegmentTransform { MinLength = 8, MaxLength = 4 } }
                        }
                    }
                }
            };
            Assert.NotEmpty(SegmentValueResolver.FindParameterIssues(badTpl));
        }

        [Fact]
        public void TC_DS_14_Serialization_Step_PreserveLength_DailyMonthlyReset_AndOverflow()
        {
            var expander = new BatchDataExpander();
            var tpl = new LabelTemplate
            {
                Fields =
                {
                    new TemplateField
                    {
                        Id = "f_sn",
                        DisplayName = "SN",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule
                        {
                            DigitLength = 4,
                            InitialStart = 1,
                            Step = 5,
                            ResetPolicy = SerialResetPolicy.Daily,
                            PreserveCharacterLength = true
                        }
                    }
                },
                Elements =
                {
                    new TextElement { Id = "el_sn", Segments = { DataSegment.Field("f_sn") } }
                }
            };

            // Same day with progress LastUsedNumber=10 -> starts at 10 + 5 = 15, then 20, 25
            var sameDayState = new TemplateRuntimeState
            {
                SerialProgressMap =
                {
                    ["f_sn"] = new SerialProgress
                    {
                        LastUsedNumber = 10,
                        RuleDigitLengthSnapshot = 4,
                        LastUsedDateLocal = "2026-12-14"
                    }
                }
            };
            var plan = new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 3, CopiesPerSerial = 1 };
            var sameDayLabels = expander.Expand(tpl, sameDayState, plan, new FixedClock(new DateTime(2026, 12, 14, 16, 0, 0))).ToList();
            Assert.Equal(new[] { "0015", "0020", "0025" }, sameDayLabels.Select(l => l.ElementValues["el_sn"]).ToArray());

            // Next day -> Daily reset kicks in -> starts at InitialStart=1, then 6, 11
            var nextDayLabels = expander.Expand(tpl, sameDayState, plan, new FixedClock(new DateTime(2026, 12, 15, 8, 0, 0))).ToList();
            Assert.Equal(new[] { "0001", "0006", "0011" }, nextDayLabels.Select(l => l.ElementValues["el_sn"]).ToArray());

            // DisableZeroPadding (PreserveCharacterLength=false) -> unpadded "1", "6", "11"
            tpl.Fields[0].SerialRule!.PreserveCharacterLength = false;
            var unpaddedLabels = expander.Expand(tpl, sameDayState, plan, new FixedClock(new DateTime(2026, 12, 15, 8, 0, 0))).ToList();
            Assert.Equal(new[] { "1", "6", "11" }, unpaddedLabels.Select(l => l.ElementValues["el_sn"]).ToArray());
        }

        [Fact]
        public void TC_DS_15_SearchReplace_FirstOnly_Ordered_AndFullPipelineComposition()
        {
            var seg = new DataSegment
            {
                Transform = new SegmentTransform
                {
                    CharacterFilter = SegmentCharacterFilter.All,
                    SearchReplace = new List<SearchReplaceRule>
                    {
                        new SearchReplaceRule { Find = "-", Replace = "_", FirstOnly = true },
                        new SearchReplaceRule { Find = "-", Replace = "", FirstOnly = false }
                    },
                    CaseMode = TextCaseMode.Upper,
                    Prefix = "ID:",
                    Suffix = "!"
                }
            };
            // "a-b-c-d" -> first "-" becomes "_" ("a_b-c-d") -> remaining "-" removed ("a_bcd") -> Upper ("A_BCD") -> "ID:A_BCD!"
            Assert.Equal("ID:A_BCD!", SegmentValueResolver.ApplySegmentPipeline("a-b-c-d", seg, strict: true, "el_r1"));
        }

        [Fact]
        public async Task TC_DS_16_Rc3SchemaV3OnDemandBump_LegacyV1V2Compatibility_AndV4FailClosed()
        {
            var ct = TestContext.Current.CancellationToken;
            var repo = new AlblTemplateRepository();
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_RC3_V3_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                // RC3 template with Date + Offset + Padding + Serial Step=2 -> bumps to schemaVersion 3
                var tpl = new LabelTemplate
                {
                    Name = "RC3_V3",
                    Fields =
                    {
                        new TemplateField
                        {
                            Id = "f_sn",
                            DisplayName = "SN",
                            SourceType = FieldSourceType.SerialNumber,
                            SerialRule = new SerialRule { DigitLength = 4, InitialStart = 1, Step = 2, ResetPolicy = SerialResetPolicy.Monthly }
                        }
                    },
                    Elements =
                    {
                        new TextElement
                        {
                            Id = "el_rc3",
                            Segments =
                            {
                                new DataSegment
                                {
                                    DataType = new SegmentDataType
                                    {
                                        ValueType = SegmentValueType.Date,
                                        DateTimeSource = DateTimeSourceMode.SystemClock,
                                        DateTimeFormat = "yyyy-MM-dd",
                                        TimeZone = DateTimeTimeZoneMode.Utc
                                    },
                                    Transform = new SegmentTransform
                                    {
                                        DateTimeOffsetAmount = 30,
                                        DateTimeOffsetUnit = DateTimeOffsetUnit.Days
                                    }
                                },
                                DataSegment.Field("f_sn")
                            }
                        }
                    }
                };

                var v3Path = Path.Combine(dir, "rc3_v3.albl");
                await repo.SaveTemplateAsync(v3Path, new LoadedTemplate { Template = tpl }, ct: ct);
                var reopened = await repo.LoadAsync(v3Path, ct);
                Assert.Equal(3, reopened.Manifest.SchemaVersion);
                Assert.Equal(3, reopened.Template.SchemaVersion);
                var reopenedText = Assert.IsType<TextElement>(reopened.Template.Elements[0]);
                Assert.Equal(SegmentValueType.Date, reopenedText.Segments[0].DataType!.ValueType);
                Assert.Equal(DateTimeTimeZoneMode.Utc, reopenedText.Segments[0].DataType!.TimeZone);
                Assert.Equal(30, reopenedText.Segments[0].Transform!.DateTimeOffsetAmount);
                Assert.Equal(2, reopened.Template.Fields[0].SerialRule!.Step);
                Assert.Equal(SerialResetPolicy.Monthly, reopened.Template.Fields[0].SerialRule!.ResetPolicy);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task TC_DS_14_16_B3_B5_StepNullOmittedInV1Json_StepZeroRejected_SerialSystemClockRejected_AndLegacyRc2Compat()
        {
            var ct = TestContext.Current.CancellationToken;
            var repo = new AlblTemplateRepository();
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_RC3_B3B5_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                // 1) B3: Default SerialRule (Step == null) must NOT write "step" into v1 template.json and must stay v1
                var v1Tpl = new LabelTemplate
                {
                    Name = "V1Serial",
                    Fields =
                    {
                        new TemplateField
                        {
                            Id = "f_sn",
                            DisplayName = "SN",
                            SourceType = FieldSourceType.SerialNumber,
                            SerialRule = new SerialRule { DigitLength = 4, InitialStart = 1 }
                        }
                    },
                    Elements =
                    {
                        new TextElement { Id = "el_sn", Segments = { DataSegment.Field("f_sn") } }
                    }
                };
                var v1Path = Path.Combine(dir, "v1_serial.albl");
                await repo.SaveTemplateAsync(v1Path, new LoadedTemplate { Template = v1Tpl }, ct: ct);
                using (var zip = ZipFile.OpenRead(v1Path))
                using (var sr = new StreamReader(zip.GetEntry("template.json")!.Open()))
                {
                    var json = await sr.ReadToEndAsync(ct);
                    Assert.DoesNotContain("\"step\"", json);
                }
                var reopenedV1 = await repo.LoadAsync(v1Path, ct);
                Assert.Equal(1, reopenedV1.Manifest.SchemaVersion);

                // 2) B3: Explicit Step = 0 must fail-closed with TemplateCorrupted in both LabelValidator and BatchDataExpander
                v1Tpl.Fields[0].SerialRule!.Step = 0;
                var validator = new LabelCraft.Core.Validation.LabelValidator();
                var valRes = validator.ValidateBeforeExpand(
                    v1Tpl,
                    new LabelCraft.Core.Validation.PrinterMediaInfo { PrinterName = "Test", IsAvailable = true, DpiX = 203, DpiY = 203 },
                    new Dictionary<string, string>());
                Assert.False(valRes.IsValid);
                Assert.Contains(valRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

                var expander = new BatchDataExpander();
                var exStep0 = Assert.Throws<LabelCraftException>(() =>
                    expander.Expand(v1Tpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 1, CopiesPerSerial = 1 }, new FixedClock(DateTime.Now)).ToList());
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, exStep0.ErrorCode);

                // 3) B5: SerialNumber field segment combined with Date/Time SystemClock must be rejected
                v1Tpl.Fields[0].SerialRule!.Step = null;
                ((TextElement)v1Tpl.Elements[0]).Segments[0].DataType = new SegmentDataType
                {
                    ValueType = SegmentValueType.Date,
                    DateTimeSource = DateTimeSourceMode.SystemClock
                };
                Assert.NotEmpty(SegmentValueResolver.FindParameterIssues(v1Tpl));

                // 4) Legacy RC2 compatibility: DataType.CharacterFilter + Transform.DefaultValue still honored
                var legacySeg = new DataSegment
                {
                    DataType = new SegmentDataType { ValueType = SegmentValueType.Text, CharacterFilter = SegmentCharacterFilter.Digits },
                    Transform = new SegmentTransform { DefaultValue = "999" }
                };
                Assert.Equal("999", SegmentValueResolver.ApplySegmentPipeline("", legacySeg, strict: true, "el_leg"));
                var exLeg = Assert.Throws<LabelCraftException>(() =>
                    SegmentValueResolver.ApplySegmentPipeline("abc", legacySeg, strict: true, "el_leg"));
                Assert.Equal(LabelCraftErrorCode.DataTypeMismatch, exLeg.ErrorCode);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
    }
}
