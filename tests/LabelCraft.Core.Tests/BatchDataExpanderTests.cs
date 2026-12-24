using System;
using System.Collections.Generic;
using System.Linq;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class BatchDataExpanderTests
    {
        private readonly BatchDataExpander _expander = new BatchDataExpander();

        private sealed class SequenceClock : IClock
        {
            private readonly Queue<DateTime> _times;
            private DateTime _last;

            public SequenceClock(params DateTime[] times)
            {
                _times = new Queue<DateTime>(times);
                _last = times.Length > 0 ? times[times.Length - 1] : DateTime.Now;
            }

            public DateTime Now => _times.Count > 0 ? _times.Dequeue() : _last;
        }

        [Fact]
        public void TC_BATCH_01_SerialIncrementAndZeroPadding()
        {
            var template = CreateTemplateWithSerial(prefix: "A-", suffix: "-X", digitLength: 4);
            var state = new TemplateRuntimeState();
            state.SerialProgressMap["f_sn"] = new SerialProgress
            {
                LastUsedNumber = 99,
                RulePrefixSnapshot = "A-",
                RuleSuffixSnapshot = "-X",
                RuleDigitLengthSnapshot = 4
            };

            var plan = new PrintExecutionPlan
            {
                Mode = PrintMode.SerialIncrement,
                SerialCount = 3,
                CopiesPerSerial = 1
            };

            var labels = _expander.Expand(template, state, plan, SystemClock.Instance).ToList();
            Assert.Equal(3, labels.Count);
            Assert.Equal("A-0100-X", labels[0].FieldValues["f_sn"]);
            Assert.Equal("A-0101-X", labels[1].FieldValues["f_sn"]);
            Assert.Equal("A-0102-X", labels[2].FieldValues["f_sn"]);
            Assert.Equal(102, labels[2].SerialNumbersUsed["f_sn"]);
        }

        [Fact]
        public void TC_BATCH_02_SerialLimitExceeded_BlockedWithoutExpandingOrWrapping()
        {
            var template = CreateTemplateWithSerial(prefix: "", suffix: "", digitLength: 4);
            var state = new TemplateRuntimeState();
            var plan = new PrintExecutionPlan
            {
                Mode = PrintMode.SerialIncrement,
                SerialCount = 3,
                CopiesPerSerial = 1,
                ManualSerialStarts = new Dictionary<string, long> { ["f_sn"] = 9998 }
            };

            var ex = Assert.Throws<LabelCraftException>(() => _expander.Expand(template, state, plan, SystemClock.Instance).ToList());
            Assert.Equal(LabelCraftErrorCode.SerialLimitExceeded, ex.ErrorCode);
        }

        [Fact]
        public void TC_BATCH_03_ManualStartLessThanPreviousProgress_UsesSpecifiedStartAndReportsLastUsed()
        {
            var template = CreateTemplateWithSerial(prefix: "", suffix: "", digitLength: 4);
            var state = new TemplateRuntimeState();
            state.SerialProgressMap["f_sn"] = new SerialProgress { LastUsedNumber = 100, RuleDigitLengthSnapshot = 4 };

            var plan = new PrintExecutionPlan
            {
                Mode = PrintMode.SerialIncrement,
                SerialCount = 1,
                CopiesPerSerial = 1,
                ManualSerialStarts = new Dictionary<string, long> { ["f_sn"] = 42 }
            };

            var labels = _expander.Expand(template, state, plan, SystemClock.Instance).ToList();
            Assert.Single(labels);
            Assert.Equal("0042", labels[0].FieldValues["f_sn"]);
            Assert.Equal(42, labels[0].SerialNumbersUsed["f_sn"]);
        }

        [Fact]
        public void TC_BATCH_04_05_06_RuleChanges_PrefixSuffixIncreaseDecreaseAndInitialStart()
        {
            var template = CreateTemplateWithSerial(prefix: "A-", suffix: "-X", digitLength: 4);
            var snField = template.Fields.Single(f => f.Id == "f_sn");
            var state = new TemplateRuntimeState();
            state.SerialProgressMap["f_sn"] = new SerialProgress
            {
                LastUsedNumber = 100,
                RulePrefixSnapshot = "A-",
                RuleSuffixSnapshot = "-X",
                RuleDigitLengthSnapshot = 4
            };

            // 1. Only InitialStart changed -> existing progress unaffected, no confirmation required
            snField.SerialRule!.InitialStart = 500;
            SerialRuleChangeEvaluator.ApplyRuleChange(snField, state);
            Assert.False(state.SerialProgressMap["f_sn"].RequiresManualConfirmation);

            // 2. TC-BATCH-05: Increase digit length (4 -> 5) with same prefix/suffix -> continue & zero pad
            snField.SerialRule.DigitLength = 5;
            SerialRuleChangeEvaluator.ApplyRuleChange(snField, state);
            Assert.False(state.SerialProgressMap["f_sn"].RequiresManualConfirmation);
            var incLabels = _expander.Expand(template, state, new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 1, CopiesPerSerial = 1 }, SystemClock.Instance).ToList();
            Assert.Equal("A-00101-X", incLabels[0].FieldValues["f_sn"]);

            // 3. TC-BATCH-04: Change suffix -> requires manual confirmation
            snField.SerialRule.Suffix = "-Y";
            SerialRuleChangeEvaluator.ApplyRuleChange(snField, state);
            Assert.True(state.SerialProgressMap["f_sn"].RequiresManualConfirmation);
            var confEx = Assert.Throws<LabelCraftException>(() =>
                _expander.Expand(template, state, new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 1, CopiesPerSerial = 1 }, SystemClock.Instance).ToList());
            Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, confEx.ErrorCode);

            // 4. TC-BATCH-06: Decrease digit length (5 -> 3) -> requires confirmation and blocks start=1000
            snField.SerialRule.DigitLength = 3;
            SerialRuleChangeEvaluator.ApplyRuleChange(snField, state);
            Assert.True(state.SerialProgressMap["f_sn"].RequiresManualConfirmation);

            // Providing ManualSerialStarts alone WITHOUT explicit SerialRuleConfirmation must be rejected
            var unconfirmedEx = Assert.Throws<LabelCraftException>(() =>
                _expander.Expand(template, state, new PrintExecutionPlan
                {
                    Mode = PrintMode.SerialIncrement,
                    SerialCount = 1,
                    CopiesPerSerial = 1,
                    ManualSerialStarts = new Dictionary<string, long> { ["f_sn"] = 101 }
                }, SystemClock.Instance).ToList());
            Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, unconfirmedEx.ErrorCode);

            var currentConfirmation = SerialRuleChangeEvaluator.CreateConfirmation(snField, state)!;
            var overEx = Assert.Throws<LabelCraftException>(() =>
                _expander.Expand(template, state, new PrintExecutionPlan
                {
                    Mode = PrintMode.SerialIncrement,
                    SerialCount = 1,
                    CopiesPerSerial = 1,
                    ManualSerialStarts = new Dictionary<string, long> { ["f_sn"] = 1000 },
                    SerialRuleConfirmations = new Dictionary<string, SerialRuleConfirmation> { ["f_sn"] = currentConfirmation }
                }, SystemClock.Instance).ToList());
            Assert.Equal(LabelCraftErrorCode.SerialLimitExceeded, overEx.ErrorCode);

            var okLabels = _expander.Expand(template, state, new PrintExecutionPlan
            {
                Mode = PrintMode.SerialIncrement,
                SerialCount = 1,
                CopiesPerSerial = 1,
                ManualSerialStarts = new Dictionary<string, long> { ["f_sn"] = 101 },
                SerialRuleConfirmations = new Dictionary<string, SerialRuleConfirmation> { ["f_sn"] = currentConfirmation }
            }, SystemClock.Instance).ToList();
            Assert.Equal("A-101-Y", okLabels[0].FieldValues["f_sn"]);
        }

        [Fact]
        public void TC_BATCH_04_06_ManualStartAloneDoesNotConfirmRuleChange_ConfirmationMustBindLockedRuleAndProgress()
        {
            var template = CreateTemplateWithSerial(prefix: "B-", suffix: "-X", digitLength: 4);
            var snField = template.Fields.Single(f => f.Id == "f_sn");
            var state = new TemplateRuntimeState();
            state.SerialProgressMap["f_sn"] = new SerialProgress
            {
                LastUsedNumber = 100,
                RulePrefixSnapshot = "A-",
                RuleSuffixSnapshot = "-X",
                RuleDigitLengthSnapshot = 4,
                RequiresManualConfirmation = false
            };

            // 1. Manual start alone without SerialRuleConfirmation -> rejected
            var noConfirmEx = Assert.Throws<LabelCraftException>(() =>
                _expander.Expand(template, state, new PrintExecutionPlan
                {
                    Mode = PrintMode.SerialIncrement,
                    SerialCount = 1,
                    CopiesPerSerial = 1,
                    ManualSerialStarts = new Dictionary<string, long> { ["f_sn"] = 200 }
                }, SystemClock.Instance).ToList());
            Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, noConfirmEx.ErrorCode);

            // Capture confirmation bound to (rule=B-, progress=100, snapshot=A-)
            var boundConfirmation = SerialRuleChangeEvaluator.CreateConfirmation(snField, state)!;

            // 2. Mismatched rule (prefix changed B- -> C-) -> rejected
            snField.SerialRule!.Prefix = "C-";
            var ruleDriftEx = Assert.Throws<LabelCraftException>(() =>
                _expander.Expand(template, state, new PrintExecutionPlan
                {
                    Mode = PrintMode.SerialIncrement,
                    SerialCount = 1,
                    CopiesPerSerial = 1,
                    ManualSerialStarts = new Dictionary<string, long> { ["f_sn"] = 200 },
                    SerialRuleConfirmations = new Dictionary<string, SerialRuleConfirmation> { ["f_sn"] = boundConfirmation }
                }, SystemClock.Instance).ToList());
            Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, ruleDriftEx.ErrorCode);
            snField.SerialRule.Prefix = "B-";

            // 3. Mismatched progress (LastUsedNumber changed 100 -> 150) -> rejected
            state.SerialProgressMap["f_sn"].LastUsedNumber = 150;
            var progDriftEx = Assert.Throws<LabelCraftException>(() =>
                _expander.Expand(template, state, new PrintExecutionPlan
                {
                    Mode = PrintMode.SerialIncrement,
                    SerialCount = 1,
                    CopiesPerSerial = 1,
                    ManualSerialStarts = new Dictionary<string, long> { ["f_sn"] = 200 },
                    SerialRuleConfirmations = new Dictionary<string, SerialRuleConfirmation> { ["f_sn"] = boundConfirmation }
                }, SystemClock.Instance).ToList());
            Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, progDriftEx.ErrorCode);

            // 4. In-flight completion cleared requiresConfirmation (snapshot updated to B-, LastUsedNumber=200) -> old confirmation still rejected
            state.SerialProgressMap["f_sn"].LastUsedNumber = 200;
            state.SerialProgressMap["f_sn"].RulePrefixSnapshot = "B-";
            var staleAfterCompleteEx = Assert.Throws<LabelCraftException>(() =>
                _expander.Expand(template, state, new PrintExecutionPlan
                {
                    Mode = PrintMode.SerialIncrement,
                    SerialCount = 1,
                    CopiesPerSerial = 1,
                    ManualSerialStarts = new Dictionary<string, long> { ["f_sn"] = 200 },
                    SerialRuleConfirmations = new Dictionary<string, SerialRuleConfirmation> { ["f_sn"] = boundConfirmation }
                }, SystemClock.Instance).ToList());
            Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, staleAfterCompleteEx.ErrorCode);
        }

        [Fact]
        public void TC_BATCH_07_CrossMidnight_SingleClockSnapshotPerLabel()
        {
            var template = new LabelTemplate
            {
                Fields = new List<TemplateField>
                {
                    new TemplateField { Id = "f_date", DisplayName = "日期", SourceType = FieldSourceType.CurrentDate, DateTimeFormat = "yyyyMMdd" },
                    new TemplateField { Id = "f_time", DisplayName = "时间", SourceType = FieldSourceType.CurrentTime, DateTimeFormat = "HH:mm:ss" }
                }
            };

            var clock = new SequenceClock(
                new DateTime(2026, 12, 10, 23, 59, 59, 999),
                new DateTime(2026, 12, 11, 0, 0, 0, 1));

            var labels = _expander.Expand(
                template,
                new TemplateRuntimeState(),
                new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 2 },
                clock).ToList();

            Assert.Equal("20261210", labels[0].FieldValues["f_date"]);
            Assert.Equal("23:59:59", labels[0].FieldValues["f_time"]);
            Assert.Equal("20261211", labels[1].FieldValues["f_date"]);
            Assert.Equal("00:00:00", labels[1].FieldValues["f_time"]);
        }

        [Theory]
        [InlineData(PrintMode.FixedContent, 0, 1, 1)]
        [InlineData(PrintMode.FixedContent, -1, 1, 1)]
        [InlineData(PrintMode.SerialIncrement, 1, 0, 1)]
        [InlineData(PrintMode.SerialIncrement, 1, 1, 0)]
        public void TC_BATCH_08_NonPositiveQuantities_Rejected(PrintMode mode, int fixedQty, int serialCount, int copiesPerSerial)
        {
            var template = CreateTemplateWithSerial("", "", 4);
            var plan = new PrintExecutionPlan
            {
                Mode = mode,
                FixedQuantity = fixedQty,
                SerialCount = serialCount,
                CopiesPerSerial = copiesPerSerial
            };

            var ex = Assert.Throws<LabelCraftException>(() => _expander.Expand(template, new TemplateRuntimeState(), plan, SystemClock.Instance).ToList());
            Assert.Equal(LabelCraftErrorCode.QuantityInvalid, ex.ErrorCode);
        }

        [Fact]
        public void TC_BATCH_09_10_11_MultiColumnPacking_SameSerialContiguousAndTrailingBlank()
        {
            var template = CreateTemplateWithSerial("", "", 4);
            var state = new TemplateRuntimeState();

            // TC-BATCH-09: 2 columns, 0001 and 0002 each 3 copies -> [0001,0001], [0001,0002], [0002,0002]
            var labels6 = _expander.Expand(template, state, new PrintExecutionPlan
            {
                Mode = PrintMode.SerialIncrement,
                SerialCount = 2,
                CopiesPerSerial = 3,
                ManualSerialStarts = new Dictionary<string, long> { ["f_sn"] = 1 }
            }, SystemClock.Instance).ToList();

            var rows2Col = _expander.PackIntoRows(labels6, 2).ToList();
            Assert.Equal(3, rows2Col.Count);
            Assert.Equal("0001", rows2Col[0].Slots[0]!.FieldValues["f_sn"]);
            Assert.Equal("0001", rows2Col[0].Slots[1]!.FieldValues["f_sn"]);
            Assert.Equal("0001", rows2Col[1].Slots[0]!.FieldValues["f_sn"]);
            Assert.Equal("0002", rows2Col[1].Slots[1]!.FieldValues["f_sn"]);
            Assert.Equal("0002", rows2Col[2].Slots[0]!.FieldValues["f_sn"]);
            Assert.Equal("0002", rows2Col[2].Slots[1]!.FieldValues["f_sn"]);

            // TC-BATCH-10: 2 columns, 5 labels -> 3rd row has slot[1] == null
            var rows5 = _expander.PackIntoRows(labels6.Take(5), 2).ToList();
            Assert.Equal(3, rows5.Count);
            Assert.NotNull(rows5[2].Slots[0]);
            Assert.Null(rows5[2].Slots[1]);

            // TC-BATCH-11: 3 columns, 4 labels (2 serials x 2 copies) -> [0001,0001,0002], [0002,null,null]
            var labels4 = _expander.Expand(template, state, new PrintExecutionPlan
            {
                Mode = PrintMode.SerialIncrement,
                SerialCount = 2,
                CopiesPerSerial = 2,
                ManualSerialStarts = new Dictionary<string, long> { ["f_sn"] = 1 }
            }, SystemClock.Instance).ToList();
            var rows3Col = _expander.PackIntoRows(labels4, 3).ToList();
            Assert.Equal(2, rows3Col.Count);
            Assert.Equal("0001", rows3Col[0].Slots[0]!.FieldValues["f_sn"]);
            Assert.Equal("0001", rows3Col[0].Slots[1]!.FieldValues["f_sn"]);
            Assert.Equal("0002", rows3Col[0].Slots[2]!.FieldValues["f_sn"]);
            Assert.Equal("0002", rows3Col[1].Slots[0]!.FieldValues["f_sn"]);
            Assert.Null(rows3Col[1].Slots[1]);
            Assert.Null(rows3Col[1].Slots[2]);
        }

        [Fact]
        public void TC_VAL_13_MultiSegmentComposition_AndSharedField()
        {
            var template = CreateTemplateWithSerial("", "", 4);
            var segments = new List<DataSegment>
            {
                DataSegment.Field("f_pn"),
                DataSegment.Fixed("-"),
                DataSegment.Field("f_sn")
            };

            var labels = _expander.Expand(template, new TemplateRuntimeState(), new PrintExecutionPlan
            {
                Mode = PrintMode.SerialIncrement,
                SerialCount = 2,
                CopiesPerSerial = 1,
                ManualSerialStarts = new Dictionary<string, long> { ["f_sn"] = 1 },
                ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "P123" }
            }, SystemClock.Instance).ToList();

            Assert.Equal("P123-0001", _expander.ResolveSegments(segments, labels[0].FieldValues));
            Assert.Equal("P123-0002", _expander.ResolveSegments(segments, labels[1].FieldValues));
            Assert.Equal("0001", labels[0].FieldValues["f_sn"]);
            Assert.Equal("0002", labels[1].FieldValues["f_sn"]);
        }

        [Fact]
        public void EdgeCases_LongMaxOverflow_PrefixAutoDetect_MultiSerialZeroEmit_SdkFixedSerial()
        {
            // 1. long.MaxValue LastUsedNumber -> SerialLimitExceeded (not OverflowException)
            var t1 = CreateTemplateWithSerial("", "", 18);
            var s1 = new TemplateRuntimeState();
            s1.SerialProgressMap["f_sn"] = new SerialProgress { LastUsedNumber = long.MaxValue, RuleDigitLengthSnapshot = 18 };
            var ovEx = Assert.Throws<LabelCraftException>(() =>
                _expander.Expand(t1, s1, new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 1, CopiesPerSerial = 1 }, SystemClock.Instance).ToList());
            Assert.Equal(LabelCraftErrorCode.SerialLimitExceeded, ovEx.ErrorCode);

            // 2. Prefix changed directly on template without calling ApplyRuleChange -> Expand blocks with SerialConfirmationRequired
            var t2 = CreateTemplateWithSerial("B-", "", 4);
            var s2 = new TemplateRuntimeState();
            s2.SerialProgressMap["f_sn"] = new SerialProgress { LastUsedNumber = 100, RulePrefixSnapshot = "A-", RuleDigitLengthSnapshot = 4 };
            var preEx = Assert.Throws<LabelCraftException>(() =>
                _expander.Expand(t2, s2, new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 1, CopiesPerSerial = 1 }, SystemClock.Instance).ToList());
            Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, preEx.ErrorCode);

            // 3. Multiple serial fields where 2nd exceeds limit -> throws BEFORE emitting any label
            var t3 = new LabelTemplate
            {
                Fields = new List<TemplateField>
                {
                    new TemplateField { Id = "sn1", DisplayName = "SN1", SourceType = FieldSourceType.SerialNumber, SerialRule = new SerialRule { DigitLength = 4, InitialStart = 1 } },
                    new TemplateField { Id = "sn2", DisplayName = "SN2", SourceType = FieldSourceType.SerialNumber, SerialRule = new SerialRule { DigitLength = 2, InitialStart = 99 } }
                }
            };
            var multiEx = Assert.Throws<LabelCraftException>(() =>
                _expander.Expand(t3, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 3, CopiesPerSerial = 1 }, SystemClock.Instance));
            Assert.Equal(LabelCraftErrorCode.SerialLimitExceeded, multiEx.ErrorCode);

            // 4. SdkFixedSerial uses saved LastUsedNumber without incrementing and validates negative/out-of-range
            var t4 = CreateTemplateWithSerial("A-", "", 4);
            var s4 = new TemplateRuntimeState();
            s4.SerialProgressMap["f_sn"] = new SerialProgress { LastUsedNumber = 100, RulePrefixSnapshot = "A-", RuleDigitLengthSnapshot = 4 };
            var sdkLabels = _expander.Expand(t4, s4, new PrintExecutionPlan { Mode = PrintMode.SdkFixedSerial, FixedQuantity = 5 }, SystemClock.Instance).ToList();
            Assert.Equal(5, sdkLabels.Count);
            Assert.All(sdkLabels, l => Assert.Equal("A-0100", l.FieldValues["f_sn"]));

            s4.SerialProgressMap["f_sn"].LastUsedNumber = -5;
            var negSdkEx = Assert.Throws<LabelCraftException>(() =>
                _expander.Expand(t4, s4, new PrintExecutionPlan { Mode = PrintMode.SdkFixedSerial, FixedQuantity = 1 }, SystemClock.Instance));
            Assert.Equal(LabelCraftErrorCode.SerialLimitExceeded, negSdkEx.ErrorCode);
        }

        private static LabelTemplate CreateTemplateWithSerial(string prefix, string suffix, int digitLength)
        {
            return new LabelTemplate
            {
                Fields = new List<TemplateField>
                {
                    new TemplateField { Id = "f_pn", DisplayName = "产品编号", SourceType = FieldSourceType.ManualInput, SdkFieldName = "PN" },
                    new TemplateField
                    {
                        Id = "f_sn",
                        DisplayName = "流水号",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule { Prefix = prefix, Suffix = suffix, DigitLength = digitLength, InitialStart = 1 }
                    }
                }
            };
        }
    }
}
