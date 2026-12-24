using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class DataSourceP2Tests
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
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_P2_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static LabelTemplate CreateSingleManualTemplate(DataSegment segment, out TemplateField field, bool isRequired = false, int? fixedLength = null)
        {
            field = new TemplateField
            {
                Id = "f1",
                DisplayName = "Input",
                SdkFieldName = "Input",
                SourceType = FieldSourceType.ManualInput,
                IsRequired = isRequired,
                FixedLength = fixedLength
            };
            segment.IsFieldReference = true;
            segment.Value = field.Id;
            return new LabelTemplate
            {
                Name = "P2Test",
                Fields = new List<TemplateField> { field },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el1",
                        XMm = 2,
                        YMm = 2,
                        WidthMm = 40,
                        HeightMm = 10,
                        Segments = new List<DataSegment> { segment }
                    }
                }
            };
        }

        [Fact]
        public void TC_DS_17_CharacterTemplate_InputMask_CustomSet_AndEscapes()
        {
            var validator = new LabelValidator();

            // 1. Valid pattern: 9=digit, A=letter, X=custom set, \9=literal '9', -=literal '-'
            var seg = new DataSegment
            {
                DataType = new SegmentDataType
                {
                    ValueType = SegmentValueType.Text,
                    InputMask = @"99-AA-X\9",
                    CustomCharacterSet = "PQ"
                }
            };
            var tpl = CreateSingleManualTemplate(seg, out var f1, isRequired: false, fixedLength: null);
            Assert.True(validator.ValidateBeforeExpand(tpl, ReadyMedia(), new Dictionary<string, string> { [f1.Id] = "42-Az-P9" }).IsValid);

            var ok = SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string> { [f1.Id] = "42-Az-P9" }, strict: true);
            Assert.Equal("42-Az-P9", ok["el1"]);

            // Empty value passes when not required
            var emptyOk = SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string> { [f1.Id] = "" }, strict: true);
            Assert.Equal("", emptyOk["el1"]);

            // Invalid inputs: wrong char class, wrong literal, wrong length, char outside custom set
            foreach (var bad in new[] { "4A-Az-P9", "42-A1-P9", "42-Az-R9", "42-Az-P8", "42-Az-P", "42-Az-P90" })
            {
                var ex = Assert.Throws<LabelCraftException>(() =>
                    SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string> { [f1.Id] = bad }, strict: true));
                Assert.Equal(LabelCraftErrorCode.DataTypeMismatch, ex.ErrorCode);
                Assert.Equal("el1", ex.ElementId);
            }

            // 2. CharacterTemplate same syntax & mutual exclusion with InputMask
            var mutualSeg = new DataSegment
            {
                DataType = new SegmentDataType
                {
                    CharacterTemplate = "99",
                    InputMask = "99"
                }
            };
            var mutualTpl = CreateSingleManualTemplate(mutualSeg, out _);
            var mutualRes = validator.ValidateBeforeExpand(mutualTpl, ReadyMedia(), new Dictionary<string, string>());
            Assert.False(mutualRes.IsValid);
            Assert.Contains(mutualRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            // 3. Dangling escape '\' rejected
            var danglingSeg = new DataSegment { DataType = new SegmentDataType { CharacterTemplate = @"99\" } };
            var danglingTpl = CreateSingleManualTemplate(danglingSeg, out _);
            var danglingRes = validator.ValidateBeforeExpand(danglingTpl, ReadyMedia(), new Dictionary<string, string>());
            Assert.False(danglingRes.IsValid);
            Assert.Contains(danglingRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            // 4. Empty CustomCharacterSet or X without CustomCharacterSet rejected
            var emptySetSeg = new DataSegment { DataType = new SegmentDataType { InputMask = "X", CustomCharacterSet = "" } };
            var emptySetTpl = CreateSingleManualTemplate(emptySetSeg, out _);
            var emptySetRes = validator.ValidateBeforeExpand(emptySetTpl, ReadyMedia(), new Dictionary<string, string>());
            Assert.False(emptySetRes.IsValid);
            Assert.Contains(emptySetRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            // 5. Required empty & legacy FixedLength preserved
            var reqTpl = CreateSingleManualTemplate(new DataSegment
            {
                DataType = new SegmentDataType { CharacterTemplate = "9999" }
            }, out var fReq, isRequired: true, fixedLength: 4);
            var reqEmpty = validator.ValidateBeforeExpand(reqTpl, ReadyMedia(), new Dictionary<string, string> { [fReq.Id] = "" });
            Assert.Contains(reqEmpty.Issues, i => i.ErrorCode == LabelCraftErrorCode.FieldRequiredEmpty);
            var reqShort = validator.ValidateBeforeExpand(reqTpl, ReadyMedia(), new Dictionary<string, string> { [fReq.Id] = "12" });
            Assert.Contains(reqShort.Issues, i => i.ErrorCode == LabelCraftErrorCode.FieldLengthMismatch);
        }

        [Fact]
        public void TC_DS_18_ConditionalSuppression_AllSixOperators_CaseSensitive_AndInvalidRegex()
        {
            string Run(string input, ConditionalSuppressionOperator op, string operand)
            {
                var seg = new DataSegment
                {
                    Transform = new SegmentTransform
                    {
                        ConditionalSuppression = new ConditionalSuppressionRule { Operator = op, Operand = operand }
                    }
                };
                var tpl = CreateSingleManualTemplate(seg, out var f1);
                ((TextElement)tpl.Elements[0]).Segments.Add(DataSegment.Fixed("-KEEP"));
                return SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string> { [f1.Id] = input }, strict: true)["el1"];
            }

            // Equal (case-sensitive)
            Assert.Equal("-KEEP", Run("NA", ConditionalSuppressionOperator.Equal, "NA"));
            Assert.Equal("na-KEEP", Run("na", ConditionalSuppressionOperator.Equal, "NA"));
            Assert.Equal("-KEEP", Run("", ConditionalSuppressionOperator.Equal, ""));

            // NotEqual
            Assert.Equal("OK-KEEP", Run("OK", ConditionalSuppressionOperator.NotEqual, "OK"));
            Assert.Equal("-KEEP", Run("NO", ConditionalSuppressionOperator.NotEqual, "OK"));

            // Contains
            Assert.Equal("-KEEP", Run("LOT-VOID-01", ConditionalSuppressionOperator.Contains, "VOID"));
            Assert.Equal("LOT-void-01-KEEP", Run("LOT-void-01", ConditionalSuppressionOperator.Contains, "VOID"));

            // StartsWith
            Assert.Equal("-KEEP", Run("TEST_1", ConditionalSuppressionOperator.StartsWith, "TEST"));
            Assert.Equal("X_TEST-KEEP", Run("X_TEST", ConditionalSuppressionOperator.StartsWith, "TEST"));

            // EndsWith
            Assert.Equal("-KEEP", Run("ITEM_00", ConditionalSuppressionOperator.EndsWith, "_00"));
            Assert.Equal("ITEM_01-KEEP", Run("ITEM_01", ConditionalSuppressionOperator.EndsWith, "_00"));

            // Regex
            Assert.Equal("-KEEP", Run("ERR-404", ConditionalSuppressionOperator.Regex, @"^ERR-\d{3}$"));
            Assert.Equal("ERR-40-KEEP", Run("ERR-40", ConditionalSuppressionOperator.Regex, @"^ERR-\d{3}$"));

            // Invalid regex rejected by validator & strict resolver
            var badSeg = new DataSegment
            {
                Transform = new SegmentTransform
                {
                    ConditionalSuppression = new ConditionalSuppressionRule
                    {
                        Operator = ConditionalSuppressionOperator.Regex,
                        Operand = "[unclosed"
                    }
                }
            };
            var badTpl = CreateSingleManualTemplate(badSeg, out var fBad);
            var valRes = new LabelValidator().ValidateBeforeExpand(badTpl, ReadyMedia(), new Dictionary<string, string> { [fBad.Id] = "abc" });
            Assert.False(valRes.IsValid);
            Assert.Contains(valRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            var ex = Assert.Throws<LabelCraftException>(() =>
                SegmentValueResolver.ResolveElementValues(badTpl, new Dictionary<string, string> { [fBad.Id] = "abc" }, strict: true));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex.ErrorCode);
        }

        [Fact]
        public void TC_DS_19_VariableDateTimeOffset_PositiveNegativeZero_CrossMonth_Errors_AndCycle()
        {
            var offsetField = new TemplateField { Id = "f_off", DisplayName = "ShelfDays", SdkFieldName = "ShelfDays", SourceType = FieldSourceType.ManualInput };
            var dateSeg = new DataSegment
            {
                IsFieldReference = false,
                Value = "",
                DataType = new SegmentDataType
                {
                    ValueType = SegmentValueType.Date,
                    DateTimeSource = DateTimeSourceMode.SystemClock,
                    DateTimeFormat = "yyyy-MM-dd",
                    TimeZone = DateTimeTimeZoneMode.Local
                },
                Transform = new SegmentTransform
                {
                    DateTimeOffsetFieldId = offsetField.Id,
                    DateTimeOffsetUnit = DateTimeOffsetUnit.Days
                }
            };
            var tpl = new LabelTemplate
            {
                Name = "VarOffset",
                Fields = new List<TemplateField> { offsetField },
                Elements = new List<LabelElement>
                {
                    new TextElement { Id = "el1", XMm = 1, YMm = 1, WidthMm = 40, HeightMm = 10, Segments = new List<DataSegment> { dateSeg } }
                }
            };

            var snap = new DateTime(2026, 1, 30, 23, 30, 0, DateTimeKind.Local);
            // +3 days crosses month boundary -> 2026-02-02
            var rPos = SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string> { [offsetField.Id] = "3" }, strict: true, timestampSnapshot: snap);
            Assert.Equal("2026-02-02", rPos["el1"]);
            // -5 days -> 2026-01-25
            var rNeg = SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string> { [offsetField.Id] = "-5" }, strict: true, timestampSnapshot: snap);
            Assert.Equal("2026-01-25", rNeg["el1"]);
            // 0 days -> 2026-01-30
            var rZero = SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string> { [offsetField.Id] = "0" }, strict: true, timestampSnapshot: snap);
            Assert.Equal("2026-01-30", rZero["el1"]);

            // Non-integer -> DataTypeMismatch
            var exBad = Assert.Throws<LabelCraftException>(() =>
                SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string> { [offsetField.Id] = "3.5" }, strict: true, timestampSnapshot: snap));
            Assert.Equal(LabelCraftErrorCode.DataTypeMismatch, exBad.ErrorCode);

            // Overflow -> DataTypeMismatch
            var exOverflow = Assert.Throws<LabelCraftException>(() =>
                SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string> { [offsetField.Id] = "99999999" }, strict: true, timestampSnapshot: snap));
            Assert.Equal(LabelCraftErrorCode.DataTypeMismatch, exOverflow.ErrorCode);

            // Missing field reference -> TemplateCorrupted
            dateSeg.Transform!.DateTimeOffsetFieldId = "missing_id";
            var valMissing = new LabelValidator().ValidateBeforeExpand(tpl, ReadyMedia(), new Dictionary<string, string>());
            Assert.Contains(valMissing.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            // Mutual exclusion with fixed DateTimeOffsetAmount -> TemplateCorrupted
            dateSeg.Transform.DateTimeOffsetFieldId = offsetField.Id;
            dateSeg.Transform.DateTimeOffsetAmount = 1;
            var valMutual = new LabelValidator().ValidateBeforeExpand(tpl, ReadyMedia(), new Dictionary<string, string>());
            Assert.Contains(valMutual.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            // Self-field cycle -> ObjectReferenceInvalid
            dateSeg.IsFieldReference = true;
            dateSeg.Value = offsetField.Id;
            dateSeg.DataType!.DateTimeSource = DateTimeSourceMode.DataSourceValue;
            dateSeg.Transform.DateTimeOffsetAmount = 0;
            dateSeg.Transform.DateTimeOffsetFieldId = offsetField.Id;
            var valCycle = new LabelValidator().ValidateBeforeExpand(tpl, ReadyMedia(), new Dictionary<string, string>());
            Assert.Contains(valCycle.Issues, i => i.ErrorCode == LabelCraftErrorCode.ObjectReferenceInvalid);
        }

        [Fact]
        public void P1_02_VariableOffset_DirectAndIndirectCycles_FailClosedInStaticStrictAndSafeInLenient()
        {
            var snap = new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Local);
            var validator = new LabelValidator();

            // 1. Direct self-reference variable offset (f_a offset by f_a)
            var fA = new TemplateField { Id = "f_a", DisplayName = "A", SourceType = FieldSourceType.ManualInput };
            var fB = new TemplateField { Id = "f_b", DisplayName = "B", SourceType = FieldSourceType.ManualInput };
            var fC = new TemplateField { Id = "f_c", DisplayName = "C", SourceType = FieldSourceType.ManualInput };

            var directTpl = new LabelTemplate
            {
                Name = "DirectOffsetCycle",
                Fields = new List<TemplateField> { fA },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_a", XMm = 1, YMm = 1, WidthMm = 40, HeightMm = 10,
                        Segments = new List<DataSegment>
                        {
                            new DataSegment
                            {
                                IsFieldReference = true,
                                Value = fA.Id,
                                DataType = new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.DataSourceValue },
                                Transform = new SegmentTransform { DateTimeOffsetFieldId = fA.Id, DateTimeOffsetUnit = DateTimeOffsetUnit.Days }
                            }
                        }
                    }
                }
            };
            var directVal = validator.ValidateBeforeExpand(directTpl, ReadyMedia(), new Dictionary<string, string> { [fA.Id] = "2026-06-15" });
            Assert.Contains(directVal.Issues, i => i.ErrorCode == LabelCraftErrorCode.ObjectReferenceInvalid);
            var directEx = Assert.Throws<LabelCraftException>(() =>
                SegmentValueResolver.ResolveElementValues(directTpl, new Dictionary<string, string> { [fA.Id] = "2026-06-15" }, strict: true, timestampSnapshot: snap));
            Assert.Equal(LabelCraftErrorCode.ObjectReferenceInvalid, directEx.ErrorCode);
            var directLenient = SegmentValueResolver.ResolveElementValues(directTpl, new Dictionary<string, string> { [fA.Id] = "2026-06-15" }, strict: false, timestampSnapshot: snap);
            Assert.True(directLenient.ContainsKey("el_a"));

            // 2. Two-hop field offset cycle: el_a (f_a offset by f_b) <-> el_b (f_b offset by f_a)
            var twoHopTpl = new LabelTemplate
            {
                Name = "TwoHopOffsetCycle",
                Fields = new List<TemplateField> { fA, fB },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_a", XMm = 1, YMm = 1, WidthMm = 40, HeightMm = 10,
                        Segments = new List<DataSegment>
                        {
                            new DataSegment
                            {
                                IsFieldReference = true,
                                Value = fA.Id,
                                DataType = new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.DataSourceValue },
                                Transform = new SegmentTransform { DateTimeOffsetFieldId = fB.Id, DateTimeOffsetUnit = DateTimeOffsetUnit.Days }
                            }
                        }
                    },
                    new TextElement
                    {
                        Id = "el_b", XMm = 1, YMm = 12, WidthMm = 40, HeightMm = 10,
                        Segments = new List<DataSegment>
                        {
                            new DataSegment
                            {
                                IsFieldReference = true,
                                Value = fB.Id,
                                DataType = new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.DataSourceValue },
                                Transform = new SegmentTransform { DateTimeOffsetFieldId = fA.Id, DateTimeOffsetUnit = DateTimeOffsetUnit.Days }
                            }
                        }
                    }
                }
            };
            var twoHopVal = validator.ValidateBeforeExpand(twoHopTpl, ReadyMedia(), new Dictionary<string, string> { [fA.Id] = "1", [fB.Id] = "2" });
            Assert.Contains(twoHopVal.Issues, i => i.ErrorCode == LabelCraftErrorCode.ObjectReferenceInvalid);
            var twoHopEx = Assert.Throws<LabelCraftException>(() =>
                SegmentValueResolver.ResolveElementValues(twoHopTpl, new Dictionary<string, string> { [fA.Id] = "1", [fB.Id] = "2" }, strict: true, timestampSnapshot: snap));
            Assert.Equal(LabelCraftErrorCode.ObjectReferenceInvalid, twoHopEx.ErrorCode);
            var twoHopLenient = SegmentValueResolver.ResolveElementValues(twoHopTpl, new Dictionary<string, string> { [fA.Id] = "1", [fB.Id] = "2" }, strict: false, timestampSnapshot: snap);
            Assert.Equal(2, twoHopLenient.Count);

            // 3. Three-hop mixed ObjectValue + VariableOffset cycle:
            //    el_a (FieldReference f_a + ObjectValue el_b) -> el_b (ObjectValue el_c) -> el_c (DateTimeOffsetFieldId f_a) -> el_a
            var threeHopMixedTpl = new LabelTemplate
            {
                Name = "ThreeHopMixedCycle",
                Fields = new List<TemplateField> { fA },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_a", XMm = 1, YMm = 1, WidthMm = 40, HeightMm = 10,
                        Segments = new List<DataSegment> { DataSegment.Field(fA.Id), new DataSegment { IsObjectReference = true, Value = "el_b" } }
                    },
                    new TextElement
                    {
                        Id = "el_b", XMm = 1, YMm = 12, WidthMm = 40, HeightMm = 10,
                        Segments = new List<DataSegment> { new DataSegment { IsObjectReference = true, Value = "el_c" } }
                    },
                    new TextElement
                    {
                        Id = "el_c", XMm = 1, YMm = 24, WidthMm = 40, HeightMm = 10,
                        Segments = new List<DataSegment>
                        {
                            new DataSegment
                            {
                                IsFieldReference = false,
                                Value = "",
                                DataType = new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.SystemClock, DateTimeFormat = "yyyy-MM-dd" },
                                Transform = new SegmentTransform { DateTimeOffsetFieldId = fA.Id, DateTimeOffsetUnit = DateTimeOffsetUnit.Days }
                            }
                        }
                    }
                }
            };
            var threeHopVal = validator.ValidateBeforeExpand(threeHopMixedTpl, ReadyMedia(), new Dictionary<string, string> { [fA.Id] = "3" });
            Assert.Contains(threeHopVal.Issues, i => i.ErrorCode == LabelCraftErrorCode.ObjectReferenceInvalid);
            var threeHopEx = Assert.Throws<LabelCraftException>(() =>
                SegmentValueResolver.ResolveElementValues(threeHopMixedTpl, new Dictionary<string, string> { [fA.Id] = "3" }, strict: true, timestampSnapshot: snap));
            Assert.Equal(LabelCraftErrorCode.ObjectReferenceInvalid, threeHopEx.ErrorCode);
            var threeHopLenient = SegmentValueResolver.ResolveElementValues(threeHopMixedTpl, new Dictionary<string, string> { [fA.Id] = "3" }, strict: false, timestampSnapshot: snap);
            Assert.Equal(3, threeHopLenient.Count);

            // 4. Three-hop intra-element field offset cycle: f_a -> f_b -> f_c -> f_a in single element
            var intraTpl = new LabelTemplate
            {
                Name = "IntraElementThreeHopCycle",
                Fields = new List<TemplateField> { fA, fB, fC },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_single", XMm = 1, YMm = 1, WidthMm = 40, HeightMm = 10,
                        Segments = new List<DataSegment>
                        {
                            new DataSegment { IsFieldReference = true, Value = fA.Id, DataType = new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.DataSourceValue }, Transform = new SegmentTransform { DateTimeOffsetFieldId = fB.Id, DateTimeOffsetUnit = DateTimeOffsetUnit.Days } },
                            new DataSegment { IsFieldReference = true, Value = fB.Id, DataType = new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.DataSourceValue }, Transform = new SegmentTransform { DateTimeOffsetFieldId = fC.Id, DateTimeOffsetUnit = DateTimeOffsetUnit.Days } },
                            new DataSegment { IsFieldReference = true, Value = fC.Id, DataType = new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.DataSourceValue }, Transform = new SegmentTransform { DateTimeOffsetFieldId = fA.Id, DateTimeOffsetUnit = DateTimeOffsetUnit.Days } }
                        }
                    }
                }
            };
            var intraVal = validator.ValidateBeforeExpand(intraTpl, ReadyMedia(), new Dictionary<string, string> { [fA.Id] = "1", [fB.Id] = "2", [fC.Id] = "3" });
            Assert.Contains(intraVal.Issues, i => i.ErrorCode == LabelCraftErrorCode.ObjectReferenceInvalid);
            var intraEx = Assert.Throws<LabelCraftException>(() =>
                SegmentValueResolver.ResolveElementValues(intraTpl, new Dictionary<string, string> { [fA.Id] = "1", [fB.Id] = "2", [fC.Id] = "3" }, strict: true, timestampSnapshot: snap));
            Assert.Equal(LabelCraftErrorCode.ObjectReferenceInvalid, intraEx.ErrorCode);

            // 5. Positive control: valid template (same element displays f_a AND offsets SystemClock by f_a, plus another element referencing f_a)
            var validTpl = new LabelTemplate
            {
                Name = "ValidVarOffsetNoCycle",
                Fields = new List<TemplateField> { fA },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_days", XMm = 1, YMm = 1, WidthMm = 40, HeightMm = 10,
                        Segments = new List<DataSegment> { DataSegment.Field(fA.Id) }
                    },
                    new TextElement
                    {
                        Id = "el_exp", XMm = 1, YMm = 12, WidthMm = 40, HeightMm = 10,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Field(fA.Id),
                            DataSegment.Fixed("d:"),
                            new DataSegment
                            {
                                IsFieldReference = false,
                                Value = "",
                                DataType = new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.SystemClock, DateTimeFormat = "yyyy-MM-dd" },
                                Transform = new SegmentTransform { DateTimeOffsetFieldId = fA.Id, DateTimeOffsetUnit = DateTimeOffsetUnit.Days }
                            }
                        }
                    }
                }
            };
            var validRes = validator.ValidateBeforeExpand(validTpl, ReadyMedia(), new Dictionary<string, string> { [fA.Id] = "5" });
            Assert.True(validRes.IsValid);
            var resolved = SegmentValueResolver.ResolveElementValues(validTpl, new Dictionary<string, string> { [fA.Id] = "5" }, strict: true, timestampSnapshot: snap);
            Assert.Equal("5d:2026-06-20", resolved["el_exp"]);
        }

        [Fact]
        public void TC_DS_20_RegexSearchReplace_CaptureGroups_FirstOnly_InvalidPattern_AndTimeout()
        {
            var seg = new DataSegment
            {
                Transform = new SegmentTransform
                {
                    SearchReplace = new List<SearchReplaceRule>
                    {
                        new SearchReplaceRule { Find = @"(\w+)-(\d+)", Replace = "$2:$1", IsRegex = true, FirstOnly = true },
                        new SearchReplaceRule { Find = @"\d", Replace = "#", IsRegex = true, FirstOnly = false }
                    }
                }
            };
            var tpl = CreateSingleManualTemplate(seg, out var f1);
            var resolved = SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string> { [f1.Id] = "A-12 B-34" }, strict: true);
            // First rule (FirstOnly): "A-12 B-34" -> "12:A B-34"
            // Second rule (All): "12:A B-34" -> "##:A B-##"
            Assert.Equal("##:A B-##", resolved["el1"]);

            // Invalid regex pattern -> TemplateCorrupted
            var invalidSeg = new DataSegment
            {
                Transform = new SegmentTransform
                {
                    SearchReplace = new List<SearchReplaceRule>
                    {
                        new SearchReplaceRule { Find = "(unclosed", Replace = "x", IsRegex = true }
                    }
                }
            };
            var invalidTpl = CreateSingleManualTemplate(invalidSeg, out var fInv);
            var valRes = new LabelValidator().ValidateBeforeExpand(invalidTpl, ReadyMedia(), new Dictionary<string, string> { [fInv.Id] = "abc" });
            Assert.Contains(valRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            // Catastrophic backtracking timeout -> DataTypeMismatch (sanitized, no stack trace)
            var evilSeg = new DataSegment
            {
                Transform = new SegmentTransform
                {
                    SearchReplace = new List<SearchReplaceRule>
                    {
                        new SearchReplaceRule { Find = @"^(a+)+$", Replace = "X", IsRegex = true }
                    }
                }
            };
            var evilTpl = CreateSingleManualTemplate(evilSeg, out var fEvil);
            var evilInput = new string('a', 35) + "!";
            var exTimeout = Assert.Throws<LabelCraftException>(() =>
                SegmentValueResolver.ResolveElementValues(evilTpl, new Dictionary<string, string> { [fEvil.Id] = evilInput }, strict: true));
            Assert.Equal(LabelCraftErrorCode.DataTypeMismatch, exTimeout.ErrorCode);
            Assert.DoesNotContain("RegexMatchTimeoutException", exTimeout.Message);
        }

        [Fact]
        public void TC_DS_21_PositionEdits_Order_Bounds_SurrogateSafety_AndPipelineComposition()
        {
            // Insert at start, insert at end, zero-length delete, delete inside, combined with Replace + Case + ConditionalSuppression
            var seg = new DataSegment
            {
                Transform = new SegmentTransform
                {
                    SearchReplace = new List<SearchReplaceRule> { new SearchReplaceRule { Find = "-", Replace = "" } },
                    PositionEdits = new List<PositionEditRule>
                    {
                        new PositionEditRule { Kind = PositionEditKind.Insert, Index = 0, Text = "[" },
                        new PositionEditRule { Kind = PositionEditKind.Insert, Index = 5, Text = "]" }, // end of "[ab12" (len 5)
                        new PositionEditRule { Kind = PositionEditKind.Delete, Index = 2, Length = 0 }, // zero-length no-op
                        new PositionEditRule { Kind = PositionEditKind.Delete, Index = 1, Length = 1 }  // remove 'a' -> "[b12]"
                    },
                    CaseMode = TextCaseMode.Upper,
                    ConditionalSuppression = new ConditionalSuppressionRule
                    {
                        Operator = ConditionalSuppressionOperator.Equal,
                        Operand = "[SUPPRESS]"
                    }
                }
            };
            var tpl = CreateSingleManualTemplate(seg, out var f1);
            var res = SegmentValueResolver.ResolveElementValues(tpl, new Dictionary<string, string> { [f1.Id] = "ab-12" }, strict: true);
            Assert.Equal("[B12]", res["el1"]);

            // Delete out of range -> DataTypeMismatch
            var oobSeg = new DataSegment
            {
                Transform = new SegmentTransform
                {
                    PositionEdits = new List<PositionEditRule>
                    {
                        new PositionEditRule { Kind = PositionEditKind.Delete, Index = 2, Length = 5 }
                    }
                }
            };
            var oobTpl = CreateSingleManualTemplate(oobSeg, out var fOob);
            var exOob = Assert.Throws<LabelCraftException>(() =>
                SegmentValueResolver.ResolveElementValues(oobTpl, new Dictionary<string, string> { [fOob.Id] = "abc" }, strict: true));
            Assert.Equal(LabelCraftErrorCode.DataTypeMismatch, exOob.ErrorCode);

            // Surrogate pair split forbidden (😀 = U+1F600, 2 UTF-16 code units at index 0 and 1)
            var surrSeg = new DataSegment
            {
                Transform = new SegmentTransform
                {
                    PositionEdits = new List<PositionEditRule>
                    {
                        new PositionEditRule { Kind = PositionEditKind.Insert, Index = 1, Text = "X" }
                    }
                }
            };
            var surrTpl = CreateSingleManualTemplate(surrSeg, out var fSurr);
            var exSurr = Assert.Throws<LabelCraftException>(() =>
                SegmentValueResolver.ResolveElementValues(surrTpl, new Dictionary<string, string> { [fSurr.Id] = "\U0001F600A" }, strict: true));
            Assert.Equal(LabelCraftErrorCode.DataTypeMismatch, exSurr.ErrorCode);

            // Inserting at index 2 (after surrogate pair) succeeds
            surrSeg.Transform!.PositionEdits![0].Index = 2;
            var surrOk = SegmentValueResolver.ResolveElementValues(surrTpl, new Dictionary<string, string> { [fSurr.Id] = "\U0001F600A" }, strict: true);
            Assert.Equal("\U0001F600XA", surrOk["el1"]);
        }

        [Fact]
        public void TC_DS_22_SerialRadix36_Radix34_Descending_ResetAt_AndValidation()
        {
            var expander = new BatchDataExpander();
            var clock = new FixedClock(new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Local));

            // 1. Radix 36 boundaries: 0->00, 9->09, 10->0A, 35->0Z, 36->10, 1295->ZZ
            var r36 = new SerialRule { DigitLength = 2, Radix = 36, InitialStart = 35 };
            Assert.Equal("00", BatchDataExpander.FormatSerial(r36, 0));
            Assert.Equal("0Z", BatchDataExpander.FormatSerial(r36, 35));
            Assert.Equal("10", BatchDataExpander.FormatSerial(r36, 36));
            Assert.Equal("ZZ", BatchDataExpander.FormatSerial(r36, 1295));

            // 2. Radix 34 excludes I and O: 17->H, 18->J (skips I), 22->N, 23->P (skips O), 33->Z, 34->10
            var r34 = new SerialRule { DigitLength = 2, Radix = 34, InitialStart = 17 };
            Assert.Equal("0H", BatchDataExpander.FormatSerial(r34, 17));
            Assert.Equal("0J", BatchDataExpander.FormatSerial(r34, 18));
            Assert.Equal("0N", BatchDataExpander.FormatSerial(r34, 22));
            Assert.Equal("0P", BatchDataExpander.FormatSerial(r34, 23));
            Assert.Equal("0Z", BatchDataExpander.FormatSerial(r34, 33));
            Assert.Equal("10", BatchDataExpander.FormatSerial(r34, 34));
            Assert.DoesNotContain('I', BatchDataExpander.Radix34Alphabet);
            Assert.DoesNotContain('O', BatchDataExpander.Radix34Alphabet);

            // 3. Descending + ResetAt: 5 -> 3 -> 1 -> 5 -> 3 (with M=2)
            var descField = new TemplateField
            {
                Id = "sn_desc",
                DisplayName = "DescSN",
                SourceType = FieldSourceType.SerialNumber,
                SerialRule = new SerialRule
                {
                    DigitLength = 2,
                    InitialStart = 5,
                    Step = 2,
                    Direction = SerialDirection.Descending,
                    ResetAt = 1,
                    CopiesPerNumber = 2
                }
            };
            var tpl = new LabelTemplate
            {
                Name = "DescReset",
                Fields = new List<TemplateField> { descField },
                Elements = new List<LabelElement>
                {
                    new TextElement { Id = "el1", XMm = 1, YMm = 1, WidthMm = 40, HeightMm = 10, Segments = new List<DataSegment> { DataSegment.Field(descField.Id) } }
                }
            };

            var labels = expander.Expand(tpl, new TemplateRuntimeState(), new PrintExecutionPlan
            {
                Mode = PrintMode.SerialIncrement,
                SerialCount = 4,
                CopiesPerSerial = 2 // 8 logical labels
            }, clock).ToList();

            Assert.Equal(new[] { "05", "05", "03", "03", "01", "01", "05", "05" }, labels.Select(l => l.FieldValues[descField.Id]).ToArray());

            // 4. Descending underflow (< 0) without ResetAt -> SerialLimitExceeded
            descField.SerialRule.ResetAt = null;
            var exUnderflow = Assert.Throws<LabelCraftException>(() =>
                expander.Expand(tpl, new TemplateRuntimeState(), new PrintExecutionPlan
                {
                    Mode = PrintMode.SerialIncrement,
                    SerialCount = 4,
                    CopiesPerSerial = 2
                }, clock).ToList());
            Assert.Equal(LabelCraftErrorCode.SerialLimitExceeded, exUnderflow.ErrorCode);

            // 5. Unreachable / skipped ResetAt -> TemplateCorrupted
            descField.SerialRule.ResetAt = 2; // 5 - 2 = 3, 3 - 2 = 1 (skips 2!)
            var valSkip = new LabelValidator().ValidateBeforeExpand(tpl, ReadyMedia(), new Dictionary<string, string>());
            Assert.Contains(valSkip.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            // 6. Wrong direction ResetAt -> TemplateCorrupted
            descField.SerialRule.ResetAt = 9; // Descending but ResetAt > InitialStart
            var valDir = new LabelValidator().ValidateBeforeExpand(tpl, ReadyMedia(), new Dictionary<string, string>());
            Assert.Contains(valDir.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);
        }

        [Fact]
        public void TC_DS_23_CopiesPerNumber_Scheme2_PartialResume_MultiField_AndSharedConflict()
        {
            var expander = new BatchDataExpander();
            var clock = new FixedClock(new DateTime(2026, 12, 16, 11, 0, 0, DateTimeKind.Local));

            var snA = new TemplateField
            {
                Id = "snA",
                DisplayName = "SN_A",
                SourceType = FieldSourceType.SerialNumber,
                SerialRule = new SerialRule { DigitLength = 3, InitialStart = 1, CopiesPerNumber = 3 } // M=3 overrides batch
            };
            var snB = new TemplateField
            {
                Id = "snB",
                DisplayName = "SN_B",
                SourceType = FieldSourceType.SerialNumber,
                SerialRule = new SerialRule { DigitLength = 3, InitialStart = 10, CopiesPerNumber = null } // inherits batch
            };
            var tpl = new LabelTemplate
            {
                Name = "Scheme2",
                Fields = new List<TemplateField> { snA, snB },
                Elements = new List<LabelElement>
                {
                    new TextElement { Id = "elA", XMm = 1, YMm = 1, WidthMm = 30, HeightMm = 10, Segments = new List<DataSegment> { DataSegment.Field(snA.Id) } },
                    new TextElement { Id = "elB", XMm = 1, YMm = 12, WidthMm = 30, HeightMm = 10, Segments = new List<DataSegment> { DataSegment.Field(snB.Id) } }
                }
            };

            // Batch 1: SerialCount=2, CopiesPerSerial=2 -> 4 logical labels
            var state = new TemplateRuntimeState();
            var batch1 = expander.Expand(tpl, state, new PrintExecutionPlan
            {
                Mode = PrintMode.SerialIncrement,
                SerialCount = 2,
                CopiesPerSerial = 2
            }, clock).ToList();

            Assert.Equal(4, batch1.Count);
            Assert.Equal(new[] { "001", "001", "001", "002" }, batch1.Select(l => l.FieldValues[snA.Id]).ToArray());
            Assert.Equal(new[] { "010", "010", "011", "011" }, batch1.Select(l => l.FieldValues[snB.Id]).ToArray());
            Assert.Equal(1, batch1.Last().SerialCopiesUsed[snA.Id]);
            Assert.Equal(2, batch1.Last().SerialCopiesUsed[snB.Id]);

            // Persist end-of-batch state (A has LastUsedNumber=2, CopiesUsed=1; B completed 11)
            state.SerialProgressMap[snA.Id] = new SerialProgress
            {
                LastUsedNumber = 2,
                CopiesUsed = 1,
                RuleDigitLengthSnapshot = 3,
                RuleCopiesPerNumberSnapshot = 3
            };
            state.SerialProgressMap[snB.Id] = new SerialProgress
            {
                LastUsedNumber = 11,
                CopiesUsed = null,
                RuleDigitLengthSnapshot = 3
            };

            // Batch 2: SerialCount=1, CopiesPerSerial=2 -> 2 logical labels
            var batch2 = expander.Expand(tpl, state, new PrintExecutionPlan
            {
                Mode = PrintMode.SerialIncrement,
                SerialCount = 1,
                CopiesPerSerial = 2
            }, clock).ToList();

            // A finishes remaining 2 copies of 002; B advances to 012 for 2 copies
            Assert.Equal(new[] { "002", "002" }, batch2.Select(l => l.FieldValues[snA.Id]).ToArray());
            Assert.Equal(new[] { "012", "012" }, batch2.Select(l => l.FieldValues[snB.Id]).ToArray());
            Assert.Equal(3, batch2.Last().SerialCopiesUsed[snA.Id]);

            // Shared field conflict rejected by LabelValidator
            var conflictEl = new TextElement
            {
                Id = "elConflict",
                XMm = 1,
                YMm = 24,
                WidthMm = 30,
                HeightMm = 10,
                Segments = new List<DataSegment>
                {
                    new DataSegment
                    {
                        IsFieldReference = true,
                        Value = snA.Id,
                        SerialRule = new SerialRule { DigitLength = 3, InitialStart = 1, CopiesPerNumber = 5 } // conflicts with M=3
                    }
                }
            };
            tpl.Elements.Add(conflictEl);
            var conflictRes = new LabelValidator().ValidateBeforeExpand(tpl, ReadyMedia(), new Dictionary<string, string>());
            Assert.False(conflictRes.IsValid);
            Assert.Contains(conflictRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);
        }

        [Fact]
        public async Task TC_DS_25_SchemaV5OnDemandBump_V1ToV4Preserved_AndV6FailClosed()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var ct = TestContext.Current.CancellationToken;

                // 1. Plain v1 template stays v1
                var v1Path = Path.Combine(dir, "v1.albl");
                var v1Loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "V1",
                        Elements = new List<LabelElement>
                        {
                            new TextElement { Id = "t1", WidthMm = 20, HeightMm = 10, Segments = new List<DataSegment> { DataSegment.Fixed("HI") } }
                        }
                    }
                };
                await repo.SaveTemplateAsync(v1Path, v1Loaded, ct: ct);
                var r1 = await repo.LoadAsync(v1Path, ct);
                Assert.Equal(1, r1.Manifest.SchemaVersion);
                Assert.Equal(1, r1.Template.SchemaVersion);

                // 2. Extended shape v4 template stays v4 (not bumped to v5)
                var v4Path = Path.Combine(dir, "v4.albl");
                var v4Loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "V4",
                        Elements = new List<LabelElement>
                        {
                            new RectElement { Id = "r1", WidthMm = 20, HeightMm = 20, ShapeKind = ShapeKind.Star, Sides = 5 }
                        }
                    }
                };
                await repo.SaveTemplateAsync(v4Path, v4Loaded, ct: ct);
                var r4 = await repo.LoadAsync(v4Path, ct);
                Assert.Equal(4, r4.Manifest.SchemaVersion);
                Assert.Equal(4, r4.Template.SchemaVersion);

                // 3. Enabling any P2 feature bumps to v5 (both manifest & template) and round-trips completely
                var v5Path = Path.Combine(dir, "v5.albl");
                var sn = new TemplateField
                {
                    Id = "sn1",
                    DisplayName = "SN",
                    SourceType = FieldSourceType.SerialNumber,
                    SerialRule = new SerialRule
                    {
                        DigitLength = 3,
                        InitialStart = 10,
                        Direction = SerialDirection.Descending,
                        Radix = 34,
                        ResetAt = 0,
                        CopiesPerNumber = 3
                    }
                };
                var v5Loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "V5",
                        Fields = new List<TemplateField> { sn },
                        Elements = new List<LabelElement>
                        {
                            new RectElement { Id = "r1", WidthMm = 20, HeightMm = 20, ShapeKind = ShapeKind.Star, Sides = 5 },
                            new TextElement
                            {
                                Id = "t1",
                                WidthMm = 40,
                                HeightMm = 10,
                                Segments = new List<DataSegment>
                                {
                                    new DataSegment
                                    {
                                        IsFieldReference = true,
                                        Value = sn.Id,
                                        DataType = new SegmentDataType { InputMask = "XXX", CustomCharacterSet = BatchDataExpander.Radix34Alphabet },
                                        Transform = new SegmentTransform
                                        {
                                            SearchReplace = new List<SearchReplaceRule> { new SearchReplaceRule { Find = "^0", Replace = "X", IsRegex = true } },
                                            PositionEdits = new List<PositionEditRule> { new PositionEditRule { Kind = PositionEditKind.Insert, Index = 0, Text = "#" } },
                                            ConditionalSuppression = new ConditionalSuppressionRule { Operator = ConditionalSuppressionOperator.Equal, Operand = "NEVER" }
                                        }
                                    }
                                }
                            }
                        }
                    },
                    RuntimeState = new TemplateRuntimeState
                    {
                        SerialProgressMap =
                        {
                            [sn.Id] = new SerialProgress
                            {
                                LastUsedNumber = 8,
                                CopiesUsed = 2,
                                RuleDigitLengthSnapshot = 3,
                                RuleDirectionSnapshot = SerialDirection.Descending,
                                RuleRadixSnapshot = 34,
                                RuleResetAtSnapshot = 0,
                                RuleCopiesPerNumberSnapshot = 3
                            }
                        }
                    }
                };
                await repo.SaveTemplateAsync(v5Path, v5Loaded, ct: ct);
                var r5 = await repo.LoadAsync(v5Path, ct);
                Assert.Equal(5, r5.Manifest.SchemaVersion);
                Assert.Equal(5, r5.Template.SchemaVersion);
                Assert.Equal(34, r5.Template.Fields[0].SerialRule!.Radix);
                Assert.Equal(SerialDirection.Descending, r5.Template.Fields[0].SerialRule!.Direction);
                Assert.Equal(2, r5.RuntimeState.SerialProgressMap[sn.Id].CopiesUsed);

                // Disabling P2 features drops back to v4 (due to Star shape)
                r5.Template.Fields[0].SerialRule = new SerialRule { DigitLength = 3, InitialStart = 1 };
                ((TextElement)r5.Template.Elements[1]).Segments[0].DataType = null;
                ((TextElement)r5.Template.Elements[1]).Segments[0].Transform = null;
                await repo.SaveTemplateAsync(v5Path, r5, ct: ct);
                var r5Downgraded = await repo.LoadAsync(v5Path, ct);
                Assert.Equal(4, r5Downgraded.Manifest.SchemaVersion);

                // 4. future schema version (MaxSupportedSchemaVersion + 1) fails closed without overwriting source file
                var unsupportedVersion = TemplateManifest.MaxSupportedSchemaVersion + 1;
                var futurePath = Path.Combine(dir, $"v{unsupportedVersion}.albl");
                using (var fs = new FileStream(futurePath, FileMode.Create, FileAccess.Write))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                    var m = zip.CreateEntry("manifest.json");
                    using (var w = new StreamWriter(m.Open(), utf8NoBom))
                        w.Write($"{{\"schemaVersion\":{unsupportedVersion},\"templateId\":\"00000000-0000-0000-0000-000000000001\"}}");
                    var t = zip.CreateEntry("template.json");
                    using (var w = new StreamWriter(t.Open(), utf8NoBom))
                        w.Write($"{{\"schemaVersion\":{unsupportedVersion},\"templateId\":\"00000000-0000-0000-0000-000000000001\",\"page\":{{}},\"calibrationOffset\":{{}},\"fields\":[],\"elements\":[]}}");
                }
                var futureBytesBefore = File.ReadAllBytes(futurePath);
                var exFuture = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(futurePath, ct));
                Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, exFuture.ErrorCode);
                Assert.Equal(futureBytesBefore, File.ReadAllBytes(futurePath));
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }
    }
}
