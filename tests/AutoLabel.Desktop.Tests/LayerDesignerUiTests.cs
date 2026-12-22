using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AutoLabel.Core.Models;
using AutoLabel.Desktop;
using AutoLabel.Desktop.Services;
using AutoLabel.Desktop.Views;
using Xunit;

namespace AutoLabel.Desktop.Tests
{
    public sealed class LayerDesignerUiTests
    {
        private static void RunSta(Action action)
        {
            Exception? caught = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    caught = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (caught != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(caught).Throw();
            }
        }

        [Fact]
        public void TC_LYR_04_LayerCrudReorderMoveAndDeleteStrategies_WithSingleStepUndoRedo()
        {
            RunSta(() =>
            {
                var win = new MainWindow(suppressModalDialogs: true);
                try
                {
                    var tpl = win.CurrentTemplateForTest!;
                    if (tpl.Elements.Count == 0)
                    {
                        tpl.Elements.Add(new TextElement
                        {
                            Id = "el_seed_1", Name = "文本 1", XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 10,
                            FontFamily = "Arial", FontSizePt = 10,
                            Segments = new List<DataSegment> { DataSegment.Fixed("SEED") }
                        });
                    }
                    int initialElCount = tpl.Elements.Count;

                    // Initially implicit 1 layer; cannot delete last layer
                    Assert.Single(TemplateLayerResolver.GetEffectiveLayers(tpl));
                    Assert.False(win.DeleteLayerForTest(LabelLayer.DefaultLayerId, DeleteLayerObjectsStrategy.DeleteObjects));

                    // Add layer -> 2 layers
                    win.AddLayerForTest();
                    tpl = win.CurrentTemplateForTest!;
                    Assert.Equal(2, tpl.Layers!.Count);
                    var layer1Id = tpl.Layers[0].Id;
                    var layer2Id = tpl.Layers[1].Id;
                    Assert.Equal(layer2Id, win.ActiveLayerIdForTest);

                    // Move layer2 down (now index 0), then up (back to index 1)
                    win.MoveActiveLayerDownForTest();
                    Assert.Equal(layer2Id, win.CurrentTemplateForTest!.Layers![0].Id);
                    win.MoveActiveLayerUpForTest();
                    Assert.Equal(layer2Id, win.CurrentTemplateForTest!.Layers![1].Id);

                    // Move first element to layer2
                    var firstElId = win.CurrentTemplateForTest!.Elements[0].Id;
                    Assert.True(win.MoveElementsToLayerForTest(new[] { firstElId }, layer2Id));
                    Assert.Equal(layer2Id, win.CurrentTemplateForTest!.Elements[0].LayerId);

                    // Duplicate layer2 -> 3 layers and element duplicated
                    win.DuplicateActiveLayerForTest();
                    Assert.Equal(3, win.CurrentTemplateForTest!.Layers!.Count);
                    Assert.Equal(initialElCount + 1, win.CurrentTemplateForTest!.Elements.Count);

                    // Undo duplicate -> back to 2 layers and original element count
                    win.UndoForTest();
                    Assert.Equal(2, win.CurrentTemplateForTest!.Layers!.Count);
                    Assert.Equal(initialElCount, win.CurrentTemplateForTest!.Elements.Count);

                    // Redo duplicate -> 3 layers again
                    win.RedoForTest();
                    Assert.Equal(3, win.CurrentTemplateForTest!.Layers!.Count);

                    // Delete non-empty layer with MoveToTargetLayer preserves objects
                    var dupLayerId = win.CurrentTemplateForTest!.Layers![2].Id;
                    Assert.True(win.DeleteLayerForTest(dupLayerId, DeleteLayerObjectsStrategy.MoveToTargetLayer, layer1Id));
                    Assert.Equal(2, win.CurrentTemplateForTest!.Layers!.Count);
                    Assert.Equal(initialElCount + 1, win.CurrentTemplateForTest!.Elements.Count);

                    // Delete non-empty layer with DeleteObjects removes objects on that layer
                    Assert.True(win.DeleteLayerForTest(layer2Id, DeleteLayerObjectsStrategy.DeleteObjects));
                    Assert.Single(win.CurrentTemplateForTest!.Layers!);
                    Assert.Equal(initialElCount, win.CurrentTemplateForTest!.Elements.Count);
                }
                finally
                {
                    win.Close();
                }
            });
        }

        [Fact]
        public void TC_LYR_05_LockedAndHiddenLayer_BlocksCanvasHitTestNudgeDeleteAndDailyPrintReadOnly()
        {
            RunSta(() =>
            {
                var win = new MainWindow(suppressModalDialogs: true);
                try
                {
                    var tpl = win.CurrentTemplateForTest!;
                    if (tpl.Elements.Count == 0)
                    {
                        tpl.Elements.Add(new TextElement
                        {
                            Id = "el_seed_lock", Name = "文本 1", XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 10,
                            FontFamily = "Arial", FontSizePt = 10,
                            Segments = new List<DataSegment> { DataSegment.Fixed("LOCK") }
                        });
                    }
                    Assert.NotEmpty(tpl.Elements);
                    var el = tpl.Elements[0];
                    var origX = el.XMm;

                    // Lock layer 1
                    var layerId = TemplateLayerResolver.GetEffectiveLayers(tpl)[0].Id;
                    Assert.True(win.ToggleLayerLockForTest(layerId));
                    Assert.True(win.CurrentTemplateForTest!.Layers![0].IsLocked);

                    // Hit test skips locked element
                    var controller = new DesignerCanvasInteractionController();
                    var surface = new CanvasSize(400, 250);
                    var centerPt = controller.MmToCanvas(
                        new MmPoint(el.XMm + el.WidthMm / 2.0, el.YMm + el.HeightMm / 2.0),
                        surface,
                        win.CurrentTemplateForTest!.Page);
                    Assert.Equal(-1, controller.HitTestElementIndex(win.CurrentTemplateForTest!, centerPt, surface));
                    Assert.Equal(ResizeHandle.None, controller.HitTestResizeHandle(win.CurrentTemplateForTest!, 0, centerPt, surface));

                    // Arrow nudge & Delete blocked on locked element
                    win.SelectElementForTest(0);
                    Assert.False(win.NudgeSelectedElementsForTest(1.0, 0));
                    Assert.Equal(origX, win.CurrentTemplateForTest!.Elements[0].XMm);
                    Assert.False(win.HandleDeleteKeyForTest(isTextInputFocused: false));
                    Assert.NotEmpty(win.CurrentTemplateForTest!.Elements);

                    // Unlock -> editable again
                    Assert.True(win.ToggleLayerLockForTest(layerId));
                    Assert.True(win.NudgeSelectedElementsForTest(1.0, 0));
                    Assert.Equal(Math.Round(origX + 1.0, 2), win.CurrentTemplateForTest!.Elements[0].XMm);

                    // Daily print mode: layer mutations blocked
                    win.SetDesignMode(false);
                    int countBefore = win.CurrentTemplateForTest!.Layers!.Count;
                    win.AddLayerForTest();
                    Assert.Equal(countBefore, win.CurrentTemplateForTest!.Layers!.Count);
                }
                finally
                {
                    win.Close();
                }
            });
        }

        [Fact]
        public void TC_LYR_06_ThreeSectionCollapsibleDock_AndLayerPropertiesDialogValidation()
        {
            RunSta(() =>
            {
                var win = new MainWindow(suppressModalDialogs: true);
                try
                {
                    // Toggle all 3 sections independently
                    Assert.False(win.IsDataSourcesSectionCollapsedForTest);
                    Assert.False(win.IsLayersSectionCollapsedForTest);
                    Assert.False(win.IsElementsSectionCollapsedForTest);

                    win.ToggleDataSourcesSectionForTest();
                    Assert.True(win.IsDataSourcesSectionCollapsedForTest);
                    win.ToggleLayersSectionForTest();
                    Assert.True(win.IsLayersSectionCollapsedForTest);
                    win.ToggleElementsSectionForTest();
                    Assert.True(win.IsElementsSectionCollapsedForTest);

                    win.ToggleLayersSectionForTest();
                    Assert.False(win.IsLayersSectionCollapsedForTest);

                    // LayerPropertiesDialog validation & update
                    var tpl = win.CurrentTemplateForTest!;
                    tpl.Fields.Add(new TemplateField
                    {
                        Id = "f_env",
                        DisplayName = "Env",
                        SdkFieldName = "Env",
                        SourceType = FieldSourceType.ManualInput,
                        DefaultValue = "PROD"
                    });

                    var dlg = win.CreateLayerPropertiesDialogForTest();
                    Assert.NotNull(dlg);

                    // Empty name fails validation
                    dlg!.LayerNameBox.Text = "   ";
                    Assert.False(dlg.TryBuildAndValidateResult(out var emptyErr));
                    Assert.False(string.IsNullOrWhiteSpace(emptyErr));

                    // Valid conditional rule succeeds
                    dlg.LayerNameBox.Text = "生产专属层";
                    dlg.LayerOpacitySlider.Value = 60;
                    dlg.PrintConditionalRadio.IsChecked = true;
                    Assert.True(dlg.TryBuildAndValidateResult(out var okErr), okErr);
                    Assert.Equal("生产专属层", dlg.ResultLayer.Name);
                    Assert.Equal(0.6, dlg.ResultLayer.DesignOpacity, 2);
                    Assert.Equal(LayerPrintMode.Conditional, dlg.ResultLayer.PrintMode);

                    // Apply to MainWindow and verify sync
                    Assert.True(win.ApplyLayerPropertiesEdit(dlg.ResultLayer));
                    Assert.Equal("生产专属层", win.CurrentTemplateForTest!.Layers![0].Name);
                }
                finally
                {
                    win.Close();
                }
            });
        }

        [Fact]
        public void R3B_01_MoveElementsToLayer_BlockedWhenSourceOrTargetLayerIsLocked()
        {
            var tpl = new LabelTemplate
            {
                Name = "LockMoveGuard",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 },
                Layers = new List<LabelLayer>
                {
                    new LabelLayer { Id = "l1", Name = "层 1", IsLocked = false },
                    new LabelLayer { Id = "l2", Name = "锁定目标层", IsLocked = true }
                },
                Elements = new List<LabelElement>
                {
                    new TextElement { Id = "el1", Name = "文本 1", LayerId = "l1", XMm = 2, YMm = 2, WidthMm = 20, HeightMm = 8 },
                    new TextElement { Id = "el2", Name = "文本 2", LayerId = "l2", XMm = 2, YMm = 12, WidthMm = 20, HeightMm = 8 }
                }
            };

            // Moving into locked target layer must be blocked
            Assert.False(LayerManagementService.MoveElementsToLayer(tpl, new[] { "el1" }, "l2"));
            Assert.Equal("l1", tpl.Elements[0].LayerId);

            // Moving out of locked source layer must be blocked
            Assert.False(LayerManagementService.MoveElementsToLayer(tpl, new[] { "el2" }, "l1"));
            Assert.Equal("l2", tpl.Elements[1].LayerId);

            // Once unlocked, moving succeeds
            tpl.Layers[1].IsLocked = false;
            Assert.True(LayerManagementService.MoveElementsToLayer(tpl, new[] { "el1" }, "l2"));
            Assert.Equal("l2", tpl.Elements[0].LayerId);
        }
    }
}
