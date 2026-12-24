using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering.Fonts;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class DataSourceP2UiTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }
            public FixedClock(DateTime now) => Now = now;
        }

        private static void RunOnSta(Action action)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { captured = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (captured != null)
            {
                throw new Xunit.Sdk.XunitException($"STA test failed: {captured}");
            }
        }

        [Fact]
        public void UI08_P2_DataType_Transform_AndSerialization_Configure_Summary_UndoRedo_AndSave()
        {
            RunOnSta(() =>
            {
                var offsetField = new TemplateField { Id = "f_off", DisplayName = "OffsetDays", SourceType = FieldSourceType.ManualInput, DefaultValue = "7" };
                var snField = new TemplateField
                {
                    Id = "f_sn",
                    DisplayName = "SN",
                    SourceType = FieldSourceType.SerialNumber,
                    SerialRule = new SerialRule { DigitLength = 3, InitialStart = 10, Direction = SerialDirection.Descending, Radix = 34, ResetAt = 2, CopiesPerNumber = 3 }
                };
                var el = new TextElement
                {
                    Id = "el1",
                    Name = "文本 1",
                    XMm = 2, YMm = 2, WidthMm = 50, HeightMm = 12,
                    Segments = new List<DataSegment> { DataSegment.Fixed("42-AB") }
                };
                var tpl = new LabelTemplate
                {
                    Name = "P2UiTest",
                    Fields = new List<TemplateField> { offsetField, snField },
                    Elements = new List<LabelElement> { el }
                };

                var undo = new UndoRedoManager();
                var fontChecker = new SkiaFontChecker();
                var dlg = new ElementPropertiesDialog(
                    tpl,
                    0,
                    fontChecker,
                    () => undo.PushSnapshot(tpl),
                    () => { });
                Assert.True(dlg.SelectSegmentForTest(0));

                // 1. Configure P2 CharacterTemplate + CustomCharacterSet
                Assert.True(dlg.SetSelectedDataTypeForTest(new SegmentDataType
                {
                    ValueType = SegmentValueType.Text,
                    CharacterTemplate = "99-AA",
                    CustomCharacterSet = "ABC"
                }));
                Assert.Equal("99-AA", el.Segments[0].DataType!.CharacterTemplate);
                Assert.Equal(5, TemplateManifest.ComputeRequiredSchemaVersion(tpl));

                // 2. Configure P2 ConditionalSuppression + Regex SearchReplace + PositionEdits + Variable Offset
                Assert.True(dlg.SetSelectedTransformForTest(new SegmentTransform
                {
                    ConditionalSuppression = new ConditionalSuppressionRule { Operator = ConditionalSuppressionOperator.Contains, Operand = "SKIP" },
                    DateTimeOffsetFieldId = offsetField.Id,
                    DateTimeOffsetUnit = DateTimeOffsetUnit.Days,
                    SearchReplace = new List<SearchReplaceRule> { new SearchReplaceRule { Find = @"\d+", Replace = "99", IsRegex = true } },
                    PositionEdits = new List<PositionEditRule> { new PositionEditRule { Kind = PositionEditKind.Insert, Index = 0, Text = "#" } }
                }));

                var summaries = dlg.TransformSummariesForTest;
                Assert.Contains("条件：包含 \"SKIP\"", summaries["Suppression"]);
                Assert.Contains("变量「OffsetDays」", summaries["Offset"]);
                Assert.Equal("1 条规则", summaries["Replace"]);
                Assert.Equal("1 条操作", summaries["PosEdit"]);

                // 3. Undo restores previous state
                Assert.True(undo.CanUndo);
                var undone = undo.Undo(tpl);
                Assert.NotNull(undone);
                var undoneEl = Assert.IsType<TextElement>(undone!.Elements[0]);
                Assert.Null(undoneEl.Segments[0].Transform);
                Assert.Equal("99-AA", undoneEl.Segments[0].DataType!.CharacterTemplate);

                // 4. Serial P2 summary display
                el.Segments[0] = DataSegment.Field(snField.Id);
                var dlg2 = new ElementPropertiesDialog(tpl, 0, fontChecker, () => { }, () => { });
                Assert.True(dlg2.SelectSegmentForTest(0));
                var snSummaries = dlg2.TransformSummariesForTest;
                Assert.Contains("递减", snSummaries["Serial"]);
                Assert.Contains("34 进制", snSummaries["Serial"]);
                Assert.Contains("到 2 重置", snSummaries["Serial"]);
                Assert.Contains("每号 3 份", snSummaries["Serial"]);
            });
        }

        [Fact]
        public void DesignerTemplateSaveService_PreservesCopiesUsed_AndP2Snapshots_OnOverwriteAndSaveAs()
        {
            var snField = new TemplateField
            {
                Id = "sn1",
                DisplayName = "SN",
                SourceType = FieldSourceType.SerialNumber,
                SerialRule = new SerialRule
                {
                    DigitLength = 3,
                    InitialStart = 5,
                    Direction = SerialDirection.Descending,
                    Radix = 36,
                    ResetAt = 1,
                    CopiesPerNumber = 3
                }
            };
            var tpl = new LabelTemplate
            {
                Name = "SaveP2",
                Fields = new List<TemplateField> { snField },
                Elements = new List<LabelElement>
                {
                    new TextElement { Id = "el1", WidthMm = 40, HeightMm = 10, Segments = new List<DataSegment> { DataSegment.Field(snField.Id) } }
                }
            };

            var diskLoaded = new LoadedTemplate
            {
                Manifest = new TemplateManifest { TemplateId = tpl.TemplateId, SchemaVersion = 5 },
                Template = UndoRedoManager.CloneTemplate(tpl),
                RuntimeState = new TemplateRuntimeState
                {
                    SerialProgressMap =
                    {
                        [snField.Id] = new SerialProgress
                        {
                            LastUsedNumber = 4,
                            CopiesUsed = 2,
                            RuleDigitLengthSnapshot = 3,
                            RuleDirectionSnapshot = SerialDirection.Descending,
                            RuleRadixSnapshot = 36,
                            RuleResetAtSnapshot = 1,
                            RuleCopiesPerNumberSnapshot = 3,
                            LastUsedDateLocal = "2026-12-16"
                        }
                    }
                }
            };
            var working = new LoadedTemplate
            {
                Manifest = new TemplateManifest { TemplateId = tpl.TemplateId },
                Template = tpl,
                RuntimeState = new TemplateRuntimeState()
            };

            var fp = DesignerTemplateSaveService.ComputeDesignFingerprint(diskLoaded.Template, diskLoaded.Assets);
            var overwritten = DesignerTemplateSaveService.BuildMergedOverwritePayload(working, diskLoaded, fp);
            Assert.Equal(5, overwritten.Manifest.SchemaVersion);
            var ovProg = overwritten.RuntimeState.SerialProgressMap[snField.Id];
            Assert.Equal(4, ovProg.LastUsedNumber);
            Assert.Equal(2, ovProg.CopiesUsed);
            Assert.Equal(SerialDirection.Descending, ovProg.RuleDirectionSnapshot);
            Assert.Equal(36, ovProg.RuleRadixSnapshot);
            Assert.Equal(1, ovProg.RuleResetAtSnapshot);
            Assert.Equal(3, ovProg.RuleCopiesPerNumberSnapshot);

            var saveAs = DesignerTemplateSaveService.BuildIndependentSaveAsCopy(working, diskLoaded.RuntimeState);
            Assert.Equal(5, saveAs.Manifest.SchemaVersion);
            Assert.Equal(2, saveAs.RuntimeState.SerialProgressMap[snField.Id].CopiesUsed);
        }

        [Fact]
        public void SerialPreviewAndMultiColumnPreview_ReadOnly_AndMatchScheme2()
        {
            var clock = new FixedClock(new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Local));
            var snField = new TemplateField
            {
                Id = "sn1",
                DisplayName = "SN",
                SourceType = FieldSourceType.SerialNumber,
                SerialRule = new SerialRule { DigitLength = 2, InitialStart = 1, CopiesPerNumber = 3 }
            };
            var tpl = new LabelTemplate
            {
                Name = "PreviewP2",
                Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 20, Columns = 2 },
                Fields = new List<TemplateField> { snField },
                Elements = new List<LabelElement>
                {
                    new TextElement { Id = "el1", WidthMm = 30, HeightMm = 10, Segments = new List<DataSegment> { DataSegment.Field(snField.Id) } }
                }
            };
            var state = new TemplateRuntimeState
            {
                SerialProgressMap =
                {
                    [snField.Id] = new SerialProgress { LastUsedNumber = 1, CopiesUsed = 1, RuleDigitLengthSnapshot = 2, RuleCopiesPerNumberSnapshot = 3 }
                }
            };

            var mc = MultiColumnLayoutPreviewService.BuildPreview(
                tpl, state, isSerialMode: true, new Dictionary<string, string>(),
                fixedQtyText: "1", serialStartText: "1", serialCountText: "3", copiesPerSerialText: "1", clock: clock);
            Assert.True(mc.IsValid);
            Assert.Equal(3, mc.TotalLabels);
            Assert.Equal(2, mc.TotalRows);
            Assert.Equal(1, mc.TrailingBlankSlots);
            // Preview must NOT mutate state
            Assert.Equal(1, state.SerialProgressMap[snField.Id].LastUsedNumber);
            Assert.Equal(1, state.SerialProgressMap[snField.Id].CopiesUsed);

            // SerialPreviewController read-only check
            var expander = new BatchDataExpander();
            var expanded = expander.Expand(tpl, state, new PrintExecutionPlan
            {
                Mode = PrintMode.SerialIncrement,
                SerialCount = 3,
                CopiesPerSerial = 1
            }, clock).ToList();
            var ctrl = new SerialPreviewController(tpl, expanded);
            Assert.Equal(3, ctrl.TotalCount);
            Assert.Equal("01", ctrl.CurrentSerialDisplay);
            Assert.True(ctrl.NavigateLast());
            Assert.Equal("02", ctrl.CurrentSerialDisplay);
            Assert.Equal(1, state.SerialProgressMap[snField.Id].LastUsedNumber);
            Assert.Equal(1, state.SerialProgressMap[snField.Id].CopiesUsed);
        }

        private sealed class CapturingBackend : IPrintBackend
        {
            public string BackendName => "CapturingTestBackend";
            public List<List<PrintRow>> SubmittedRowBatches { get; } = new();

            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new()
            {
                PrinterName = printerName,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = 70,
                PaperHeightMm = 40
            };

            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new()
            {
                PrinterName = printerName,
                IsOnline = true,
                StatusText = "Ready"
            };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                SubmittedRowBatches.Add(job.Rows.ToList());
                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = true,
                    ErrorCode = LabelCraftErrorCode.None,
                    RowsSubmitted = job.Rows.Count
                });
            }
        }

        [Fact]
        public async Task P1_01_DailyPrint_DefaultContinuation_PreservesCopiesUsed_CrossProcessAdvance_AndAllowsManualOverride()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "P1_01_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(dir, "p1_01_copies.albl");
                var clock = new FixedClock(new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Local));

                var snField = new TemplateField
                {
                    Id = "f_sn",
                    DisplayName = "SN",
                    SourceType = FieldSourceType.SerialNumber,
                    SerialRule = new SerialRule
                    {
                        DigitLength = 4,
                        InitialStart = 1,
                        CopiesPerNumber = 3
                    }
                };
                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "P101Copies",
                        Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30, Columns = 1 },
                        Fields = new List<TemplateField> { snField },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_sn",
                                XMm = 3, YMm = 3, WidthMm = 50, HeightMm = 12,
                                FontFamily = "Arial", FontSizePt = 10,
                                Segments = new List<DataSegment> { DataSegment.Field(snField.Id) }
                            }
                        }
                    }
                };
                await repo.SaveTemplateAsync(tplPath, loaded, ct: TestContext.Current.CancellationToken);

                var backend = new CapturingBackend();
                var pipeline = new PrintPipeline(repository: repo, backend: backend, clock: clock);

                // Batch 1: M=3, print 1 label using unchanged default start ("0001") -> CopiesUsed=1
                var state0 = (await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken)).RuntimeState;
                var disp0 = DailyPrintWorkbenchService.BuildSerialDisplayState(loaded.Template, state0, clock.Now);
                Assert.Equal("0001", disp0.DefaultStartText);

                var plan1 = DailyPrintWorkbenchService.TryBuildValidatedPlan(
                    loaded.Template, true, new Dictionary<string, string>(),
                    "1", disp0.DefaultStartText, "1", "1", state0, false, clock.Now);
                Assert.True(plan1.IsValid);
                Assert.Empty(plan1.Plan!.ManualSerialStarts);

                var res1 = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = plan1.Plan
                }, TestContext.Current.CancellationToken);
                Assert.True(res1.Submitted);
                Assert.Equal(new[] { "0001" }, backend.SubmittedRowBatches.Last().Select(r => r.Slots[0]!.FieldValues[snField.Id]).ToArray());

                var state1 = (await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken)).RuntimeState;
                Assert.Equal(1, state1.SerialProgressMap[snField.Id].LastUsedNumber);
                Assert.Equal(1, state1.SerialProgressMap[snField.Id].CopiesUsed);

                // Batch 2: operator does NOT modify default start ("0001"), prints 2 labels -> finishes remaining 2 copies of 0001 (CopiesUsed=3)
                var disp1 = DailyPrintWorkbenchService.BuildSerialDisplayState(loaded.Template, state1, clock.Now);
                Assert.Equal("0001", disp1.DefaultStartText);
                Assert.Contains("余 2 份待续", disp1.HintText);

                var plan2 = DailyPrintWorkbenchService.TryBuildValidatedPlan(
                    loaded.Template, true, new Dictionary<string, string>(),
                    "1", disp1.DefaultStartText, "2", "1", state1, false, clock.Now);
                Assert.True(plan2.IsValid);
                Assert.Empty(plan2.Plan!.ManualSerialStarts);

                var res2 = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = plan2.Plan
                }, TestContext.Current.CancellationToken);
                Assert.True(res2.Submitted);
                Assert.Equal(new[] { "0001", "0001" }, backend.SubmittedRowBatches.Last().Select(r => r.Slots[0]!.FieldValues[snField.Id]).ToArray());

                var state2 = (await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken)).RuntimeState;
                Assert.Equal(1, state2.SerialProgressMap[snField.Id].LastUsedNumber);
                Assert.Equal(3, state2.SerialProgressMap[snField.Id].CopiesUsed);

                // Batch 3: unchanged default start now advances to "0002"
                var disp2 = DailyPrintWorkbenchService.BuildSerialDisplayState(loaded.Template, state2, clock.Now);
                Assert.Equal("0002", disp2.DefaultStartText);

                var plan3 = DailyPrintWorkbenchService.TryBuildValidatedPlan(
                    loaded.Template, true, new Dictionary<string, string>(),
                    "1", disp2.DefaultStartText, "1", "1", state2, false, clock.Now);
                Assert.True(plan3.IsValid);
                Assert.Empty(plan3.Plan!.ManualSerialStarts);

                var res3 = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = plan3.Plan
                }, TestContext.Current.CancellationToken);
                Assert.True(res3.Submitted);
                Assert.Equal(new[] { "0002" }, backend.SubmittedRowBatches.Last().Select(r => r.Slots[0]!.FieldValues[snField.Id]).ToArray());

                var state3 = (await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken)).RuntimeState;
                Assert.Equal(2, state3.SerialProgressMap[snField.Id].LastUsedNumber);
                Assert.Equal(1, state3.SerialProgressMap[snField.Id].CopiesUsed);

                // Cross-process scenario: Process A sees stale state3 (0002, CopiesUsed=1), does NOT change start box;
                // meanwhile Process B prints 5 labels on disk -> finishes 0002 (2 copies) + 0003 (3 copies) => LastUsed=3, CopiesUsed=3.
                var procBPlan = new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 5, CopiesPerSerial = 1 };
                var resB = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = procBPlan
                }, TestContext.Current.CancellationToken);
                Assert.True(resB.Submitted);
                Assert.Equal(new[] { "0002", "0002", "0003", "0003", "0003" }, backend.SubmittedRowBatches.Last().Select(r => r.Slots[0]!.FieldValues[snField.Id]).ToArray());

                var dispStaleA = DailyPrintWorkbenchService.BuildSerialDisplayState(loaded.Template, state3, clock.Now);
                Assert.Equal("0002", dispStaleA.DefaultStartText);
                var planA = DailyPrintWorkbenchService.TryBuildValidatedPlan(
                    loaded.Template, true, new Dictionary<string, string>(),
                    "1", dispStaleA.DefaultStartText, "1", "1", state3, false, clock.Now);
                Assert.True(planA.IsValid);
                Assert.Empty(planA.Plan!.ManualSerialStarts);

                // Process A submits with unchanged default -> pipeline reloads disk state and continues at 0004 (does NOT roll back to 0002!)
                var resA = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = planA.Plan
                }, TestContext.Current.CancellationToken);
                Assert.True(resA.Submitted);
                Assert.Equal(new[] { "0004" }, backend.SubmittedRowBatches.Last().Select(r => r.Slots[0]!.FieldValues[snField.Id]).ToArray());

                // Explicit operator manual override: operator changes start box to "0050" -> starts at 0050 with CopiesUsed reset to 0 -> 1
                var state4 = (await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken)).RuntimeState;
                var planOverride = DailyPrintWorkbenchService.TryBuildValidatedPlan(
                    loaded.Template, true, new Dictionary<string, string>(),
                    "1", "0050", "2", "1", state4, false, clock.Now);
                Assert.True(planOverride.IsValid);
                Assert.Equal(50L, planOverride.Plan!.ManualSerialStarts[snField.Id]);

                var resOverride = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = planOverride.Plan
                }, TestContext.Current.CancellationToken);
                Assert.True(resOverride.Submitted);
                Assert.Equal(new[] { "0050", "0050" }, backend.SubmittedRowBatches.Last().Select(r => r.Slots[0]!.FieldValues[snField.Id]).ToArray());

                var state5 = (await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken)).RuntimeState;
                Assert.Equal(50, state5.SerialProgressMap[snField.Id].LastUsedNumber);
                Assert.Equal(2, state5.SerialProgressMap[snField.Id].CopiesUsed);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task P1_03_DesignerCanvasPreview_MatchesBatchDataExpander_ForDescendingRadixResetAtAndPartialCopies()
        {
            var clock = new FixedClock(new DateTime(2026, 12, 16, 14, 0, 0, DateTimeKind.Local));
            var expander = new BatchDataExpander();

            var scenarios = new (string Name, SerialRule Rule, SerialProgress Progress, string ExpectedFirst)[]
            {
                (
                    "Descending",
                    new SerialRule { DigitLength = 4, InitialStart = 10, Step = 2, Direction = SerialDirection.Descending },
                    new SerialProgress { LastUsedNumber = 6, RuleDigitLengthSnapshot = 4, RuleDirectionSnapshot = SerialDirection.Descending, LastUsedDateLocal = "2026-12-16" },
                    "0004"
                ),
                (
                    "Radix36AboveDecimalMax",
                    new SerialRule { DigitLength = 3, InitialStart = 1, Radix = 36 },
                    new SerialProgress { LastUsedNumber = 12000, RuleDigitLengthSnapshot = 3, RuleRadixSnapshot = 36, LastUsedDateLocal = "2026-12-16" },
                    BatchDataExpander.FormatSerial(new SerialRule { DigitLength = 3, InitialStart = 1, Radix = 36 }, 12001)
                ),
                (
                    "Radix34SkipIO",
                    new SerialRule { DigitLength = 3, InitialStart = 1, Radix = 34 },
                    new SerialProgress { LastUsedNumber = 17, RuleDigitLengthSnapshot = 3, RuleRadixSnapshot = 34, LastUsedDateLocal = "2026-12-16" },
                    "00J"
                ),
                (
                    "ResetAtBoundary",
                    new SerialRule { DigitLength = 4, InitialStart = 10, Step = 1, ResetAt = 12 },
                    new SerialProgress { LastUsedNumber = 12, RuleDigitLengthSnapshot = 4, RuleResetAtSnapshot = 12, LastUsedDateLocal = "2026-12-16" },
                    "0010"
                ),
                (
                    "PartialCopiesResume",
                    new SerialRule { DigitLength = 4, InitialStart = 1, CopiesPerNumber = 3 },
                    new SerialProgress { LastUsedNumber = 7, CopiesUsed = 1, RuleDigitLengthSnapshot = 4, RuleCopiesPerNumberSnapshot = 3, LastUsedDateLocal = "2026-12-16" },
                    "0007"
                )
            };

            foreach (var sc in scenarios)
            {
                var snField = new TemplateField
                {
                    Id = "f_sn",
                    DisplayName = "SN",
                    SourceType = FieldSourceType.SerialNumber,
                    SerialRule = sc.Rule
                };
                var tpl = new LabelTemplate
                {
                    Name = "P103_" + sc.Name,
                    Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30, Columns = 1 },
                    Fields = new List<TemplateField> { snField },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "el_sn",
                            XMm = 3, YMm = 3, WidthMm = 50, HeightMm = 12,
                            FontFamily = "Arial", FontSizePt = 10,
                            Segments = new List<DataSegment> { DataSegment.Field(snField.Id) }
                        }
                    }
                };
                var state = new TemplateRuntimeState
                {
                    SerialProgressMap = { [snField.Id] = sc.Progress }
                };

                var expectedActualFirst = expander.Expand(tpl, state, new PrintExecutionPlan
                {
                    Mode = PrintMode.SerialIncrement,
                    SerialCount = 1,
                    CopiesPerSerial = 1
                }, clock).First();
                Assert.Equal(sc.ExpectedFirst, expectedActualFirst.FieldValues[snField.Id]);

                // Service-level designer preview plan must produce exact same first label and never mutate state
                var previewPlan = DailyPrintWorkbenchService.BuildDesignerPreviewPlan(tpl, state, clock.Now);
                var previewFirst = expander.Expand(tpl, state, previewPlan, clock).First();
                Assert.Equal(expectedActualFirst.FieldValues[snField.Id], previewFirst.FieldValues[snField.Id]);
                Assert.Equal(expectedActualFirst.ElementValues["el_sn"], previewFirst.ElementValues["el_sn"]);
                Assert.Equal(sc.Progress.LastUsedNumber, state.SerialProgressMap[snField.Id].LastUsedNumber);
                Assert.Equal(sc.Progress.CopiesUsed, state.SerialProgressMap[snField.Id].CopiesUsed);
            }

            // End-to-end MainWindow Design Mode verification on STA thread (Radix36 > 9999 + PartialCopiesResume)
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "P1_03_UI_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(dir, "p1_03_window.albl");
                var snField = new TemplateField
                {
                    Id = "f_sn",
                    DisplayName = "SN",
                    SourceType = FieldSourceType.SerialNumber,
                    SerialRule = new SerialRule { DigitLength = 3, InitialStart = 1, Radix = 36, CopiesPerNumber = 3 }
                };
                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "P103MainWindow",
                        Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30, Columns = 1 },
                        Fields = new List<TemplateField> { snField },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_sn",
                                XMm = 3, YMm = 3, WidthMm = 50, HeightMm = 12,
                                FontFamily = "Arial", FontSizePt = 10,
                                Segments = new List<DataSegment> { DataSegment.Field(snField.Id) }
                            }
                        }
                    },
                    RuntimeState = new TemplateRuntimeState
                    {
                        SerialProgressMap =
                        {
                            [snField.Id] = new SerialProgress
                            {
                                LastUsedNumber = 12000,
                                CopiesUsed = 1,
                                RuleDigitLengthSnapshot = 3,
                                RuleRadixSnapshot = 36,
                                RuleCopiesPerNumberSnapshot = 3,
                                LastUsedDateLocal = "2026-12-16"
                            }
                        }
                    }
                };
                await repo.SaveTemplateAsync(tplPath, loaded, ct: TestContext.Current.CancellationToken);

                var expectedFormatted = BatchDataExpander.FormatSerial(snField.SerialRule, 12000);
                RunOnSta(() =>
                {
                    var win = new MainWindow(
                        repository: repo,
                        backend: new CapturingBackend(),
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: clock,
                        suppressModalDialogs: true);
                    try
                    {
                        Assert.True(win.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                        win.SetDesignMode(true);
                        Assert.NotNull(win.LastPreviewLabelDataForTest);
                        Assert.Equal(expectedFormatted, win.LastPreviewLabelDataForTest!.FieldValues[snField.Id]);
                        Assert.Equal(expectedFormatted, win.LastPreviewLabelDataForTest!.ElementValues["el_sn"]);
                        // Runtime state remains untouched by preview
                        Assert.Equal(12000, win.CurrentLoaded!.RuntimeState.SerialProgressMap[snField.Id].LastUsedNumber);
                        Assert.Equal(1, win.CurrentLoaded!.RuntimeState.SerialProgressMap[snField.Id].CopiesUsed);
                    }
                    finally
                    {
                        win.Close();
                        Dispatcher.CurrentDispatcher.InvokeShutdown();
                    }
                });
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task P1_01_MultiSerialFields_SecondaryRuleChange_RequiresConfirmation_AndPreservesPrimaryCopiesUsed()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "P1_01_MultiSerial_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(dir, "p1_01_multi_serial.albl");
                var clock = new FixedClock(new DateTime(2026, 12, 16, 15, 0, 0, DateTimeKind.Local));

                var fieldA = new TemplateField
                {
                    Id = "f_sn_a",
                    DisplayName = "主箱流水号",
                    SourceType = FieldSourceType.SerialNumber,
                    SerialRule = new SerialRule
                    {
                        DigitLength = 4,
                        InitialStart = 1,
                        CopiesPerNumber = 3
                    }
                };
                var fieldB = new TemplateField
                {
                    Id = "f_sn_b",
                    DisplayName = "批次流水号",
                    SourceType = FieldSourceType.SerialNumber,
                    SerialRule = new SerialRule
                    {
                        Prefix = "B-",
                        DigitLength = 3,
                        InitialStart = 50,
                        Direction = SerialDirection.Descending,
                        Radix = 34
                    }
                };

                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "P101MultiSerial",
                        Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30, Columns = 1 },
                        Fields = new List<TemplateField> { fieldA, fieldB },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_a",
                                XMm = 3, YMm = 3, WidthMm = 50, HeightMm = 10,
                                FontFamily = "Arial", FontSizePt = 10,
                                Segments = new List<DataSegment> { DataSegment.Field(fieldA.Id) }
                            },
                            new TextElement
                            {
                                Id = "el_b",
                                XMm = 3, YMm = 15, WidthMm = 50, HeightMm = 10,
                                FontFamily = "Arial", FontSizePt = 10,
                                Segments = new List<DataSegment> { DataSegment.Field(fieldB.Id) }
                            }
                        }
                    },
                    RuntimeState = new TemplateRuntimeState
                    {
                        SerialProgressMap =
                        {
                            // Field A unchanged: LastUsed=5, CopiesUsed=1 out of 3 (2 copies remaining on 0005)
                            [fieldA.Id] = new SerialProgress
                            {
                                LastUsedNumber = 5,
                                CopiesUsed = 1,
                                RuleDigitLengthSnapshot = 4,
                                RuleCopiesPerNumberSnapshot = 3,
                                LastUsedDateLocal = "2026-12-16"
                            },
                            // Field B had old Ascending/Radix10/no-prefix rule; now changed to Prefix "B-" + Descending + Radix34
                            [fieldB.Id] = new SerialProgress
                            {
                                LastUsedNumber = 10,
                                CopiesUsed = 1,
                                RulePrefixSnapshot = string.Empty,
                                RuleSuffixSnapshot = string.Empty,
                                RuleDigitLengthSnapshot = 3,
                                RuleDirectionSnapshot = null,
                                RuleRadixSnapshot = null,
                                LastUsedDateLocal = "2026-12-16"
                            }
                        }
                    }
                };

                await repo.SaveTemplateAsync(tplPath, loaded, ct: TestContext.Current.CancellationToken);

                var backend = new CapturingBackend();
                var expectedB1 = BatchDataExpander.FormatSerial(fieldB.SerialRule, 20);
                var expectedB2 = BatchDataExpander.FormatSerial(fieldB.SerialRule, 19);

                RunOnSta(() =>
                {
                    var win = new MainWindow(
                        repository: repo,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: clock,
                        suppressModalDialogs: true);
                    try
                    {
                        Assert.True(win.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                        win.ModeSerialRadio.IsChecked = true;
                        win.SerialCountBox.Text = "2";
                        win.CopiesPerSerialBox.Text = "1";

                        // Banner must surface Field B's rule change even though Field A is unchanged
                        Assert.Equal(System.Windows.Visibility.Visible, win.SerialRuleConfirmBanner.Visibility);
                        Assert.Contains(fieldB.DisplayName, win.SerialRuleConfirmText.Text);
                        Assert.Equal(System.Windows.Visibility.Visible, win.AdditionalSerialFieldsPanel.Visibility);

                        var boxA = win.GetSerialStartBox(fieldA.Id);
                        var boxB = win.GetSerialStartBox(fieldB.Id);
                        Assert.Same(win.SerialStartBox, boxA);
                        Assert.NotNull(boxB);
                        Assert.Equal("0005", boxA!.Text);
                        Assert.Equal(string.Empty, boxB!.Text);

                        // 1) Print without confirming -> blocked with SerialConfirmationRequired, 0 jobs submitted, disk progress unchanged
                        var blockedEmpty = win.ExecutePrintAsync().GetAwaiter().GetResult();
                        Assert.NotNull(blockedEmpty);
                        Assert.False(blockedEmpty!.Submitted);
                        Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, blockedEmpty.ErrorCode);
                        Assert.Empty(backend.SubmittedRowBatches);

                        // 2) Fill Field B start but leave confirmation checkbox unchecked -> still blocked
                        boxB.Text = "20";
                        win.SerialRuleConfirmedCheck.IsChecked = false;
                        var blockedUnchecked = win.ExecutePrintAsync().GetAwaiter().GetResult();
                        Assert.NotNull(blockedUnchecked);
                        Assert.False(blockedUnchecked!.Submitted);
                        Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, blockedUnchecked.ErrorCode);
                        Assert.Empty(backend.SubmittedRowBatches);

                        var diskAfterBlock = repo.LoadAsync(tplPath).GetAwaiter().GetResult().RuntimeState;
                        Assert.Equal(5, diskAfterBlock.SerialProgressMap[fieldA.Id].LastUsedNumber);
                        Assert.Equal(1, diskAfterBlock.SerialProgressMap[fieldA.Id].CopiesUsed);
                        Assert.Equal(10, diskAfterBlock.SerialProgressMap[fieldB.Id].LastUsedNumber);
                        Assert.Null(diskAfterBlock.SerialProgressMap[fieldB.Id].RuleDirectionSnapshot);
                        Assert.Null(diskAfterBlock.SerialProgressMap[fieldB.Id].RuleRadixSnapshot);

                        // 3) Check confirmation and print -> succeeds: Field A continues remaining 2 copies of 0005, Field B outputs 20 -> 19 in Radix34 with prefix "B-"
                        win.SerialRuleConfirmedCheck.IsChecked = true;
                        var ok = win.ExecutePrintAsync().GetAwaiter().GetResult();
                        Assert.NotNull(ok);
                        Assert.True(ok!.Submitted);
                        Assert.Single(backend.SubmittedRowBatches);

                        var rows = backend.SubmittedRowBatches[0];
                        Assert.Equal(2, rows.Count);
                        Assert.Equal(new[] { "0005", "0005" }, rows.Select(r => r.Slots[0]!.FieldValues[fieldA.Id]).ToArray());
                        Assert.Equal(new[] { expectedB1, expectedB2 }, rows.Select(r => r.Slots[0]!.FieldValues[fieldB.Id]).ToArray());

                        // 4) Verify disk snapshots & progress updated cleanly and confirmation banner cleared
                        var diskAfterPrint = repo.LoadAsync(tplPath).GetAwaiter().GetResult().RuntimeState;
                        var progA = diskAfterPrint.SerialProgressMap[fieldA.Id];
                        Assert.Equal(5, progA.LastUsedNumber);
                        Assert.Equal(3, progA.CopiesUsed);

                        var progB = diskAfterPrint.SerialProgressMap[fieldB.Id];
                        Assert.Equal(19, progB.LastUsedNumber);
                        Assert.False(progB.RequiresManualConfirmation);
                        Assert.Equal("B-", progB.RulePrefixSnapshot);
                        Assert.Equal(SerialDirection.Descending, progB.RuleDirectionSnapshot);
                        Assert.Equal(34, progB.RuleRadixSnapshot);

                        Assert.Equal(System.Windows.Visibility.Collapsed, win.SerialRuleConfirmBanner.Visibility);
                    }
                    finally
                    {
                        win.Close();
                        Dispatcher.CurrentDispatcher.InvokeShutdown();
                    }
                });
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task P1_01_BatchCopiesInherited_SyncsDefaultSerialStart_AndPreservesRemainingCopiesUsed()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "P1_01_BatchCopies_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(dir, "batch_copies_resume.albl");
                var snField = new TemplateField
                {
                    Id = "f_sn",
                    DisplayName = "批次继承号",
                    SourceType = FieldSourceType.SerialNumber,
                    // CopiesPerNumber is intentionally null -> inherits batch CopiesPerSerial
                    SerialRule = new SerialRule
                    {
                        DigitLength = 4,
                        InitialStart = 1,
                        CopiesPerNumber = null
                    }
                };

                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "BatchCopiesResume",
                        Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30, Columns = 1 },
                        Fields = new List<TemplateField> { snField },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_sn",
                                XMm = 3, YMm = 3, WidthMm = 50, HeightMm = 12,
                                FontFamily = "Arial", FontSizePt = 10,
                                Segments = new List<DataSegment> { DataSegment.Field(snField.Id) }
                            }
                        }
                    },
                    RuntimeState = new TemplateRuntimeState
                    {
                        SerialProgressMap =
                        {
                            [snField.Id] = new SerialProgress
                            {
                                LastUsedNumber = 5,
                                CopiesUsed = 1,
                                RuleDigitLengthSnapshot = 4,
                                LastUsedDateLocal = "2026-12-16"
                            }
                        }
                    }
                };
                await repo.SaveTemplateAsync(tplPath, loaded, ct: TestContext.Current.CancellationToken);

                // Service-level parity check: BuildSerialDisplayState(batchCopiesPerSerial: 3) aligns with TryBuildValidatedPlan
                var display1 = DailyPrintWorkbenchService.BuildSerialDisplayState(loaded.Template, loaded.RuntimeState, new DateTime(2026, 12, 16, 10, 0, 0), batchCopiesPerSerial: 1);
                Assert.Equal("0006", display1.DefaultStartText);

                var display3 = DailyPrintWorkbenchService.BuildSerialDisplayState(loaded.Template, loaded.RuntimeState, new DateTime(2026, 12, 16, 10, 0, 0), batchCopiesPerSerial: 3);
                Assert.Equal("0005", display3.DefaultStartText);
                Assert.Contains("余 2 份待续", display3.HintText);

                var planCheck = DailyPrintWorkbenchService.TryBuildValidatedPlan(
                    loaded.Template,
                    isSerialMode: true,
                    manualInputs: new Dictionary<string, string>(),
                    fixedQtyText: "1",
                    serialStartText: display3.DefaultStartText,
                    serialCountText: "1",
                    copiesPerSerialText: "3",
                    runtimeState: loaded.RuntimeState,
                    localNow: new DateTime(2026, 12, 16, 10, 0, 0));
                Assert.True(planCheck.IsValid);
                Assert.False(planCheck.Plan!.ManualSerialStarts.ContainsKey(snField.Id));

                // End-to-end MainWindow STA test
                RunOnSta(() =>
                {
                    var backend = new CapturingBackend();
                    var clock = new FixedClock(new DateTime(2026, 12, 16, 10, 0, 0));
                    var win = new MainWindow(
                        repository: repo,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: clock,
                        suppressModalDialogs: true);
                    try
                    {
                        Assert.True(win.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                        win.ModeSerialRadio.IsChecked = true;
                        win.SerialCountBox.Text = "1";

                        // Initially CopiesPerSerialBox is "1", so default start shows "0006"
                        Assert.Equal("0006", win.SerialStartBox.Text);

                        // Operator changes CopiesPerSerialBox to "3" without editing SerialStartBox -> must auto-sync to "0005"
                        win.CopiesPerSerialBox.Text = "3";
                        Assert.Equal("0005", win.SerialStartBox.Text);
                        Assert.Contains("余 2 份待续", win.SerialProgressHint.Text);

                        // Execute print (1 * 3 = 3 labels): must output 0005, 0005 (remaining 2 copies) then 0006 (1st copy)
                        var res = win.ExecutePrintAsync().GetAwaiter().GetResult();
                        Assert.NotNull(res);
                        Assert.True(res!.Submitted);
                        Assert.Single(backend.SubmittedRowBatches);
                        var outputs = backend.SubmittedRowBatches[0].Select(r => r.Slots[0]!.FieldValues[snField.Id]).ToArray();
                        Assert.Equal(new[] { "0005", "0005", "0006" }, outputs);

                        var diskAfter = repo.LoadAsync(tplPath).GetAwaiter().GetResult().RuntimeState;
                        Assert.Equal(6, diskAfter.SerialProgressMap[snField.Id].LastUsedNumber);
                        Assert.Equal(1, diskAfter.SerialProgressMap[snField.Id].CopiesUsed);

                        // Operator explicitly overrides start number to "0020", then changes CopiesPerSerialBox -> manual override must NOT be overwritten
                        win.SerialStartBox.Text = "0020";
                        win.CopiesPerSerialBox.Text = "2";
                        Assert.Equal("0020", win.SerialStartBox.Text);

                        // R4 edge case: manual value happens to match another copies tier's default ("0006" when copies=3 vs "0007" when copies=1)
                        // After print above, LastUsedNumber=6, CopiesUsed=1: copies=1 -> default "0007", copies=3 -> default "0006".
                        // Reopen cleanly, enter manual "0006" at copies=1, switch copies 1 -> 3 -> 1: manual "0006" must never be overwritten back to "0007".
                        win.CopiesPerSerialBox.Text = "1";
                        Assert.True(win.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                        Assert.Equal("0007", win.SerialStartBox.Text);
                        win.SerialStartBox.Text = "0006";
                        win.CopiesPerSerialBox.Text = "3";
                        Assert.Equal("0006", win.SerialStartBox.Text);
                        win.CopiesPerSerialBox.Text = "1";
                        Assert.Equal("0006", win.SerialStartBox.Text);
                    }
                    finally
                    {
                        win.Close();
                        Dispatcher.CurrentDispatcher.InvokeShutdown();
                    }
                });
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }
    }
}
