using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using Xunit;

namespace LabelCraft.Desktop.Tests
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
                    // Switch between all 3 BarTender-style bottom toolbox tabs (default: Elements)
                    Assert.True(win.IsDataSourcesSectionCollapsedForTest);
                    Assert.True(win.IsLayersSectionCollapsedForTest);
                    Assert.False(win.IsElementsSectionCollapsedForTest);

                    win.ToggleDataSourcesSectionForTest();
                    Assert.False(win.IsDataSourcesSectionCollapsedForTest);
                    Assert.True(win.IsLayersSectionCollapsedForTest);
                    Assert.True(win.IsElementsSectionCollapsedForTest);

                    win.ToggleLayersSectionForTest();
                    Assert.True(win.IsDataSourcesSectionCollapsedForTest);
                    Assert.False(win.IsLayersSectionCollapsedForTest);
                    Assert.True(win.IsElementsSectionCollapsedForTest);

                    win.ToggleElementsSectionForTest();
                    Assert.False(win.IsElementsSectionCollapsedForTest);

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

                    // Valid conditional rule succeeds & source combo is non-editable with selected item
                    dlg.LayerNameBox.Text = "生产专属层";
                    dlg.LayerOpacitySlider.Value = 60;
                    dlg.PrintConditionalRadio.IsChecked = true;
                    var firstRowBorder = Assert.IsType<System.Windows.Controls.Border>(dlg.ConditionRulesPanel.Children[0]);
                    var firstRowGrid = Assert.IsType<System.Windows.Controls.Grid>(firstRowBorder.Child);
                    var sourceCombo = Assert.IsType<System.Windows.Controls.ComboBox>(firstRowGrid.Children[0]);
                    var valueBox = Assert.IsType<System.Windows.Controls.TextBox>(firstRowGrid.Children[2]);
                    Assert.False(sourceCombo.IsEditable);
                    Assert.Equal("Env", sourceCombo.SelectedItem);
                    valueBox.Text = "PROD";
                    Assert.True(dlg.TryBuildAndValidateResult(out var okErr), okErr);
                    Assert.Equal("生产专属层", dlg.ResultLayer.Name);
                    Assert.Equal(0.6, dlg.ResultLayer.DesignOpacity, 2);
                    Assert.Equal(LayerPrintMode.Conditional, dlg.ResultLayer.PrintMode);

                    // Apply to MainWindow and verify sync
                    Assert.Same(dlg.FindResource("PrimaryButtonStyle"), dlg.OkBtn.Style);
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
        public void TC_LYR_06b_ConditionalPrintEmptyRuleRow_AutoRemovedOnBlurAndConfirm_WithZeroRuleGuard()
        {
            RunSta(() =>
            {
                var tpl = new LabelTemplate
                {
                    Name = "CondRuleAutoRemoveTest",
                    Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 },
                    Fields = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "f_qty",
                            DisplayName = "QTY",
                            SdkFieldName = "QTY",
                            SourceType = FieldSourceType.ManualInput,
                            DefaultValue = "10"
                        }
                    }
                };
                var layer = new LabelLayer { Id = "l1", Name = "层 1", PrintMode = LayerPrintMode.Always };
                var dlg = new LayerPropertiesDialog(tpl, layer);
                try
                {
                    dlg.PrintConditionalRadio.IsChecked = true;
                    Assert.Equal(1, dlg.ConditionRulesPanel.Children.Count);

                    // 1. Focus moving to another control inside the same row (e.g. OperatorCombo) must NOT remove the row
                    var row0Border = Assert.IsType<System.Windows.Controls.Border>(dlg.ConditionRulesPanel.Children[0]);
                    var row0Grid = Assert.IsType<System.Windows.Controls.Grid>(row0Border.Child);
                    var row0SourceCombo = Assert.IsType<System.Windows.Controls.ComboBox>(row0Grid.Children[0]);
                    var row0OpCombo = Assert.IsType<System.Windows.Controls.ComboBox>(row0Grid.Children[1]);
                    var row0ValBox = Assert.IsType<System.Windows.Controls.TextBox>(row0Grid.Children[2]);
                    row0ValBox.Text = "   ";
                    row0ValBox.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(
                        System.Windows.Input.Keyboard.PrimaryDevice, 0, row0ValBox, row0OpCombo)
                    {
                        RoutedEvent = System.Windows.UIElement.LostKeyboardFocusEvent
                    });
                    Assert.Equal(1, dlg.ConditionRulesPanel.Children.Count);

                    // 1b. Opening TextBox context menu (ContextMenu / MenuItem hosted in detached popup) must NOT remove the row
                    var pasteMenuItem = new System.Windows.Controls.MenuItem { Header = "粘贴" };
                    var editorMenu = new System.Windows.Controls.ContextMenu { PlacementTarget = row0ValBox };
                    editorMenu.Items.Add(pasteMenuItem);
                    row0ValBox.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(
                        System.Windows.Input.Keyboard.PrimaryDevice, 0, row0ValBox, editorMenu)
                    {
                        RoutedEvent = System.Windows.UIElement.LostKeyboardFocusEvent
                    });
                    Assert.Equal(1, dlg.ConditionRulesPanel.Children.Count);
                    row0ValBox.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(
                        System.Windows.Input.Keyboard.PrimaryDevice, 0, row0ValBox, pasteMenuItem)
                    {
                        RoutedEvent = System.Windows.UIElement.LostKeyboardFocusEvent
                    });
                    Assert.Equal(1, dlg.ConditionRulesPanel.Children.Count);

                    // 1c. Window deactivation (logical focus stays in row while Keyboard.FocusedElement becomes Window/null) must NOT remove the row
                    System.Windows.Input.FocusManager.SetFocusedElement(dlg, row0ValBox);
                    row0ValBox.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(
                        System.Windows.Input.Keyboard.PrimaryDevice, 0, row0ValBox, dlg)
                    {
                        RoutedEvent = System.Windows.UIElement.LostKeyboardFocusEvent
                    });
                    Assert.Equal(1, dlg.ConditionRulesPanel.Children.Count);
                    row0ValBox.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(
                        System.Windows.Input.Keyboard.PrimaryDevice, 0, row0ValBox, null)
                    {
                        RoutedEvent = System.Windows.UIElement.LostKeyboardFocusEvent
                    });
                    Assert.Equal(1, dlg.ConditionRulesPanel.Children.Count);

                    // 2. Focus leaving the row from ValueBox while compare value is empty immediately removes the row
                    row0ValBox.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(
                        System.Windows.Input.Keyboard.PrimaryDevice, 0, row0ValBox, dlg.OkBtn)
                    {
                        RoutedEvent = System.Windows.UIElement.LostKeyboardFocusEvent
                    });
                    Assert.Equal(0, dlg.ConditionRulesPanel.Children.Count);

                    // 2b. Focusing only SourceCombo/OperatorCombo (never touching ValueBox) then leaving the row also removes empty row
                    dlg.AddConditionRuleBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Assert.Equal(1, dlg.ConditionRulesPanel.Children.Count);
                    var rowComboOnlyBorder = Assert.IsType<System.Windows.Controls.Border>(dlg.ConditionRulesPanel.Children[0]);
                    var rowComboOnlyGrid = Assert.IsType<System.Windows.Controls.Grid>(rowComboOnlyBorder.Child);
                    var rowComboOnlySource = Assert.IsType<System.Windows.Controls.ComboBox>(rowComboOnlyGrid.Children[0]);
                    rowComboOnlySource.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(
                        System.Windows.Input.Keyboard.PrimaryDevice, 0, rowComboOnlySource, dlg.OkBtn)
                    {
                        RoutedEvent = System.Windows.UIElement.LostKeyboardFocusEvent
                    });
                    Assert.Equal(0, dlg.ConditionRulesPanel.Children.Count);

                    // 3. Confirming with 0 rules blocks save with expected message
                    Assert.False(dlg.TryBuildAndValidateResult(out var zeroErr));
                    Assert.Equal("条件打印模式至少需要一条有效规则。", zeroErr);

                    // 4. Re-add two rows: row A with value, row B empty -> confirm cleans empty row B and saves row A
                    dlg.AddConditionRuleBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    dlg.AddConditionRuleBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Assert.Equal(2, dlg.ConditionRulesPanel.Children.Count);

                    var rowABorder = Assert.IsType<System.Windows.Controls.Border>(dlg.ConditionRulesPanel.Children[0]);
                    var rowAGrid = Assert.IsType<System.Windows.Controls.Grid>(rowABorder.Child);
                    var rowAValBox = Assert.IsType<System.Windows.Controls.TextBox>(rowAGrid.Children[2]);
                    rowAValBox.Text = "5";

                    Assert.True(dlg.TryBuildAndValidateResult(out var savedErr), savedErr);
                    Assert.Equal(1, dlg.ConditionRulesPanel.Children.Count);
                    Assert.Single(dlg.ResultLayer.PrintWhen!.Rules);
                    Assert.Equal("5", dlg.ResultLayer.PrintWhen.Rules[0].CompareValue);

                    // 5. IsEmpty & IsNotEmpty operators require no compare value and must NOT be removed on blur or confirm
                    dlg.AddConditionRuleBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    dlg.AddConditionRuleBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Assert.Equal(3, dlg.ConditionRulesPanel.Children.Count);

                    var rowCBorder = Assert.IsType<System.Windows.Controls.Border>(dlg.ConditionRulesPanel.Children[1]);
                    var rowCGrid = Assert.IsType<System.Windows.Controls.Grid>(rowCBorder.Child);
                    var rowCOpCombo = Assert.IsType<System.Windows.Controls.ComboBox>(rowCGrid.Children[1]);
                    var rowCValBox = Assert.IsType<System.Windows.Controls.TextBox>(rowCGrid.Children[2]);
                    // Index 4 is LayerConditionOperator.IsEmpty ("为空")
                    rowCOpCombo.SelectedIndex = 4;
                    rowCValBox.Text = string.Empty;
                    rowCValBox.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(
                        System.Windows.Input.Keyboard.PrimaryDevice, 0, rowCValBox, dlg.OkBtn)
                    {
                        RoutedEvent = System.Windows.UIElement.LostKeyboardFocusEvent
                    });

                    var rowDBorder = Assert.IsType<System.Windows.Controls.Border>(dlg.ConditionRulesPanel.Children[2]);
                    var rowDGrid = Assert.IsType<System.Windows.Controls.Grid>(rowDBorder.Child);
                    var rowDOpCombo = Assert.IsType<System.Windows.Controls.ComboBox>(rowDGrid.Children[1]);
                    var rowDValBox = Assert.IsType<System.Windows.Controls.TextBox>(rowDGrid.Children[2]);
                    // Index 5 is LayerConditionOperator.IsNotEmpty ("不为空")
                    rowDOpCombo.SelectedIndex = 5;
                    rowDValBox.Text = string.Empty;
                    rowDValBox.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(
                        System.Windows.Input.Keyboard.PrimaryDevice, 0, rowDValBox, dlg.OkBtn)
                    {
                        RoutedEvent = System.Windows.UIElement.LostKeyboardFocusEvent
                    });

                    Assert.Equal(3, dlg.ConditionRulesPanel.Children.Count);
                    Assert.True(dlg.TryBuildAndValidateResult(out var isEmptyErr), isEmptyErr);
                    Assert.Equal(3, dlg.ResultLayer.PrintWhen!.Rules.Count);
                    Assert.Equal(LayerConditionOperator.IsEmpty, dlg.ResultLayer.PrintWhen.Rules[1].Operator);
                    Assert.Null(dlg.ResultLayer.PrintWhen.Rules[1].CompareValue);
                    Assert.Equal(LayerConditionOperator.IsNotEmpty, dlg.ResultLayer.PrintWhen.Rules[2].Operator);
                    Assert.Null(dlg.ResultLayer.PrintWhen.Rules[2].CompareValue);
                }
                finally
                {
                    dlg.Close();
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

        [Fact]
        public void TC_LYR_16_DuplicateLayerShortcuts_CardAndContextMenu_UndoRedoAndDailyReadOnlyGuard()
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
                            Id = "el_dup_1", Name = "批号", XMm = 4, YMm = 4, WidthMm = 28, HeightMm = 8,
                            FontFamily = "Arial", FontSizePt = 10,
                            Segments = new List<DataSegment> { DataSegment.Fixed("LOT-01") }
                        });
                        win.RefreshElementsTreeForTest();
                    }
                    int initialElCount = tpl.Elements.Count;
                    Assert.True(initialElCount > 0);

                    // 1. Text-input focus blocks Ctrl+J / Ctrl+Shift+D
                    Assert.False(win.DispatchWindowShortcutForTest(System.Windows.Input.Key.J, System.Windows.Input.ModifierKeys.Control, textFocused: true));
                    Assert.False(win.DispatchWindowShortcutForTest(
                        System.Windows.Input.Key.D,
                        System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift,
                        textFocused: true));
                    Assert.Single(TemplateLayerResolver.GetEffectiveLayers(win.CurrentTemplateForTest!));

                    // 2. Canvas element clipboard isolation: copying a canvas element first, then pressing Ctrl+V in LayersListBox
                    // before copying any layer MUST NOT fall through and paste the canvas element
                    win.SelectElementForTest(0);
                    Assert.True(win.CopySelectedElementsForTest());
                    Assert.False(win.DispatchLayerListShortcutForTest(System.Windows.Input.Key.V, System.Windows.Input.ModifierKeys.Control));
                    Assert.Equal(initialElCount, win.CurrentTemplateForTest!.Elements.Count);

                    // 3. Ctrl+J duplicates active layer in design mode
                    Assert.True(win.DispatchWindowShortcutForTest(System.Windows.Input.Key.J, System.Windows.Input.ModifierKeys.Control));
                    tpl = win.CurrentTemplateForTest!;
                    Assert.Equal(2, tpl.Layers!.Count);
                    Assert.Equal(initialElCount * 2, tpl.Elements.Count);
                    var copy1Id = tpl.Layers[1].Id;
                    Assert.Equal(copy1Id, win.ActiveLayerIdForTest);
                    Assert.Equal(copy1Id, tpl.Elements[initialElCount].LayerId);

                    // Single-step Undo / Redo
                    win.UndoForTest();
                    Assert.Single(TemplateLayerResolver.GetEffectiveLayers(win.CurrentTemplateForTest!));
                    Assert.Equal(initialElCount, win.CurrentTemplateForTest!.Elements.Count);
                    win.RedoForTest();
                    Assert.Equal(2, win.CurrentTemplateForTest!.Layers!.Count);

                    // 4. Ctrl+Shift+D duplicates active layer in design mode
                    Assert.True(win.DispatchWindowShortcutForTest(
                        System.Windows.Input.Key.D,
                        System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift));
                    Assert.Equal(3, win.CurrentTemplateForTest!.Layers!.Count);

                    // 5. Ctrl+D outside LayersListBox does NOT duplicate layer
                    Assert.False(win.DispatchWindowShortcutForTest(System.Windows.Input.Key.D, System.Windows.Input.ModifierKeys.Control));
                    Assert.Equal(3, win.CurrentTemplateForTest!.Layers!.Count);

                    // 6. Ctrl+D inside LayersListBox duplicates active layer
                    Assert.True(win.DispatchLayerListShortcutForTest(System.Windows.Input.Key.D, System.Windows.Input.ModifierKeys.Control));
                    Assert.Equal(4, win.CurrentTemplateForTest!.Layers!.Count);

                    // 7. Ctrl+C / Ctrl+V inside LayersListBox copies & pastes, and survives same-template Undo
                    var firstLayerId = win.CurrentTemplateForTest!.Layers![0].Id;
                    win.SetActiveLayerForTest(firstLayerId);
                    Assert.True(win.DispatchLayerListShortcutForTest(System.Windows.Input.Key.C, System.Windows.Input.ModifierKeys.Control));
                    Assert.True(win.DispatchLayerListShortcutForTest(System.Windows.Input.Key.V, System.Windows.Input.ModifierKeys.Control));
                    Assert.Equal(5, win.CurrentTemplateForTest!.Layers!.Count);
                    win.UndoForTest();
                    Assert.Equal(4, win.CurrentTemplateForTest!.Layers!.Count);
                    // Same-template Undo must NOT invalidate layer clipboard
                    Assert.True(win.DispatchLayerListShortcutForTest(System.Windows.Input.Key.V, System.Windows.Input.ModifierKeys.Control));
                    Assert.Equal(5, win.CurrentTemplateForTest!.Layers!.Count);

                    // 8. Direct card duplicate button path (DuplicateLayerByIdForTest) & context menu state
                    Assert.True(win.DuplicateLayerByIdForTest(firstLayerId));
                    Assert.Equal(6, win.CurrentTemplateForTest!.Layers!.Count);
                    win.RefreshLayersContextMenuForTest();
                    Assert.True(win.IsLayerContextDuplicateEnabledForTest);
                    Assert.True(win.IsDuplicateLayerToolbarBtnEnabledForTest);
                    Assert.True(win.AreAllLayerCardDuplicateButtonsEnabledForTest());

                    // 9. Daily print mode (read-only) blocks all layer duplicate shortcuts, card buttons & context menu;
                    // returning to design mode restores card & toolbar buttons
                    win.SetDesignMode(false);
                    win.RefreshLayersContextMenuForTest();
                    Assert.False(win.IsLayerContextDuplicateEnabledForTest);
                    Assert.False(win.IsDuplicateLayerToolbarBtnEnabledForTest);
                    Assert.False(win.AreAllLayerCardDuplicateButtonsEnabledForTest());
                    int countBeforeDaily = win.CurrentTemplateForTest!.Layers!.Count;
                    Assert.False(win.DispatchWindowShortcutForTest(System.Windows.Input.Key.J, System.Windows.Input.ModifierKeys.Control));
                    Assert.False(win.DispatchWindowShortcutForTest(
                        System.Windows.Input.Key.D,
                        System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift));
                    Assert.False(win.DispatchLayerListShortcutForTest(System.Windows.Input.Key.D, System.Windows.Input.ModifierKeys.Control));
                    Assert.False(win.DispatchLayerListShortcutForTest(System.Windows.Input.Key.C, System.Windows.Input.ModifierKeys.Control));
                    Assert.False(win.DispatchLayerListShortcutForTest(System.Windows.Input.Key.V, System.Windows.Input.ModifierKeys.Control));
                    Assert.False(win.DuplicateLayerByIdForTest(firstLayerId));
                    Assert.Equal(countBeforeDaily, win.CurrentTemplateForTest!.Layers!.Count);

                    // Returning to design mode must immediately re-enable layer card & toolbar buttons
                    win.SetDesignMode(true);
                    win.RefreshLayersContextMenuForTest();
                    Assert.True(win.IsLayerContextDuplicateEnabledForTest);
                    Assert.True(win.IsDuplicateLayerToolbarBtnEnabledForTest);
                    Assert.True(win.AreAllLayerCardDuplicateButtonsEnabledForTest());

                    // 10. ShortcutGuideDialog documents Ctrl + J
                    var guide = new ShortcutGuideDialog();
                    try
                    {
                        var xamlText = System.Windows.Markup.XamlWriter.Save(guide.Content);
                        Assert.Contains("Ctrl + J", xamlText, StringComparison.Ordinal);
                    }
                    finally
                    {
                        guide.Close();
                    }
                }
                finally
                {
                    win.Close();
                }
            });
        }

        [Fact]
        public void TC_LYR_16b_DuplicateLayer_ClonesIntraLayerGroupsWithoutMutatingSource()
        {
            var tpl = new LabelTemplate
            {
                Name = "LayerGroupCloneTest",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 },
                Layers = new List<LabelLayer>
                {
                    new LabelLayer { Id = "l1", Name = "层 1" }
                },
                Elements = new List<LabelElement>
                {
                    new TextElement { Id = "e1", Name = "A", LayerId = "l1", XMm = 2, YMm = 2, WidthMm = 15, HeightMm = 6 },
                    new TextElement { Id = "e2", Name = "B", LayerId = "l1", XMm = 2, YMm = 10, WidthMm = 15, HeightMm = 6 }
                },
                Groups = new List<ElementGroup>
                {
                    new ElementGroup { Id = "g1", Name = "头部组", MemberElementIds = new List<string> { "e1", "e2" } }
                }
            };

            var copyLayer = LayerManagementService.DuplicateLayer(tpl, "l1");

            Assert.Equal(2, tpl.Layers.Count);
            Assert.Equal(4, tpl.Elements.Count);
            Assert.Equal(2, tpl.Groups.Count);

            var origGroup = tpl.Groups[0];
            var clonedGroup = tpl.Groups[1];
            Assert.NotEqual(origGroup.Id, clonedGroup.Id);
            Assert.Equal(new[] { "e1", "e2" }, origGroup.MemberElementIds);
            Assert.Equal(2, clonedGroup.MemberElementIds.Count);
            Assert.All(clonedGroup.MemberElementIds, id =>
            {
                Assert.DoesNotContain(id, origGroup.MemberElementIds);
                var el = tpl.Elements.Single(e => e.Id == id);
                Assert.Equal(copyLayer.Id, el.LayerId);
            });

            // Deleting the duplicated layer with DeleteObjects must also clean up its cloned group so validation passes
            Assert.True(LayerManagementService.DeleteLayer(tpl, copyLayer.Id, DeleteLayerObjectsStrategy.DeleteObjects));
            Assert.Single(tpl.Layers);
            Assert.Equal(2, tpl.Elements.Count);
            Assert.Single(tpl.Groups);
            Assert.Equal("g1", tpl.Groups[0].Id);
            var issues = ElementGroupService.ValidateCanvasInteractionMetadata(tpl);
            Assert.Empty(issues);
        }

        [Fact]
        public void TC_LYR_17_LayerDragReorder_UiDropIndexMapping_ImplicitBottomBinding_UndoRedoAndDailyReadOnly()
        {
            // Pure UI-drop index mapping verification (UI 0 = topmost = model N-1)
            Assert.Equal(0, MainWindow.ComputeTargetModelIndexForUiDrop(3, sourceUiIndex: 0, targetUiIndex: 2, insertBefore: false));
            Assert.Equal(2, MainWindow.ComputeTargetModelIndexForUiDrop(3, sourceUiIndex: 2, targetUiIndex: 0, insertBefore: true));
            Assert.Equal(-1, MainWindow.ComputeTargetModelIndexForUiDrop(3, sourceUiIndex: 0, targetUiIndex: 1, insertBefore: true)); // no-op
            Assert.Equal(1, MainWindow.ComputeTargetModelIndexForUiDrop(3, sourceUiIndex: 0, targetUiIndex: 1, insertBefore: false));

            RunSta(() =>
            {
                var win = new MainWindow(suppressModalDialogs: true);
                try
                {
                    var tpl = win.CurrentTemplateForTest!;
                    tpl.Elements.Clear();
                    // Element with null LayerId implicitly belongs to initial bottom layer (layer 1)
                    tpl.Elements.Add(new TextElement
                    {
                        Id = "el_implicit_bottom", Name = "底层文本", LayerId = null,
                        XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 8,
                        FontFamily = "Arial", FontSizePt = 10,
                        Segments = new List<DataSegment> { DataSegment.Fixed("BTM") }
                    });

                    win.AddLayerForTest(); // layer 2 (middle)
                    win.AddLayerForTest(); // layer 3 (top)
                    tpl = win.CurrentTemplateForTest!;
                    Assert.Equal(3, tpl.Layers!.Count);

                    var l1 = tpl.Layers[0].Id; // bottom (UI idx 2)
                    var l2 = tpl.Layers[1].Id; // middle (UI idx 1)
                    var l3 = tpl.Layers[2].Id; // top (UI idx 0)

                    // Drag top layer (l3) below bottom layer (l1) -> l3 becomes bottommost (model idx 0)
                    Assert.True(win.ReorderLayerByDragForTest(l3, l1, insertBefore: false));
                    tpl = win.CurrentTemplateForTest!;
                    Assert.Equal(new[] { l3, l1, l2 }, tpl.Layers!.Select(l => l.Id).ToArray());
                    Assert.Equal(l3, win.ActiveLayerIdForTest);
                    // Implicit-bottom element must have been explicitly bound to l1 so l3 does NOT steal it
                    Assert.Equal(l1, tpl.Elements.Single(e => e.Id == "el_implicit_bottom").LayerId);

                    // No-op drag (dropping l2 above l1 when l2 is already immediately above l1) returns false
                    Assert.False(win.ReorderLayerByDragForTest(l2, l1, insertBefore: true));

                    // Single-step Undo restores original order [l1, l2, l3]
                    win.UndoForTest();
                    Assert.Equal(new[] { l1, l2, l3 }, win.CurrentTemplateForTest!.Layers!.Select(l => l.Id).ToArray());

                    // Redo reapplies [l3, l1, l2]
                    win.RedoForTest();
                    Assert.Equal(new[] { l3, l1, l2 }, win.CurrentTemplateForTest!.Layers!.Select(l => l.Id).ToArray());

                    // Drag l3 back to top (above l2)
                    Assert.True(win.ReorderLayerByDragForTest(l3, l2, insertBefore: true));
                    Assert.Equal(new[] { l1, l2, l3 }, win.CurrentTemplateForTest!.Layers!.Select(l => l.Id).ToArray());

                    // Daily print mode blocks drag reorder
                    win.SetDesignMode(false);
                    Assert.False(win.ReorderLayerByDragForTest(l3, l1, insertBefore: false));
                    Assert.Equal(new[] { l1, l2, l3 }, win.CurrentTemplateForTest!.Layers!.Select(l => l.Id).ToArray());
                }
                finally
                {
                    win.Close();
                }
            });
        }

        private sealed class CapturingLayerPrintBackend : IPrintBackend
        {
            public string BackendName => "CapturingLayerTest";
            public List<PrintJobContext> SubmittedJobs { get; } = new List<PrintJobContext>();

            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new PrinterMediaInfo
            {
                PrinterName = printerName,
                IsAvailable = true,
                PaperSizeAvailable = true,
                DpiX = 300,
                DpiY = 300,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };

            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new PrinterStatusInfo
            {
                PrinterName = printerName,
                StatusText = "就绪"
            };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                SubmittedJobs.Add(job);
                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = true,
                    RowsSubmitted = job.Rows.Count
                });
            }
        }

        [Fact]
        public void DesignTestPrint_EmptyDefaultValueOverridesStaleLastManualValues_ForConditionalLayers()
        {
            RunSta(() =>
            {
                var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_LayerCondTest_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                var alblPath = Path.Combine(tempDir, "Y00486_61_repro.albl");
                try
                {
                    var repo = new AlblTemplateRepository();
                    var tpl = new LabelTemplate
                    {
                        Name = "Y00486_61",
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField
                            {
                                Id = "f_remark",
                                DisplayName = "REMARK",
                                SdkFieldName = "REMARK",
                                SourceType = FieldSourceType.ManualInput,
                                DefaultValue = null
                            }
                        },
                        Layers = new List<LabelLayer>
                        {
                            new LabelLayer
                            {
                                Id = "layer_1",
                                Name = "层 1",
                                PrintMode = LayerPrintMode.Conditional,
                                PrintWhen = new LayerConditionGroup
                                {
                                    LogicalOperator = LayerConditionLogicalOperator.And,
                                    Rules = new List<LayerConditionRule>
                                    {
                                        new LayerConditionRule
                                        {
                                            SourceName = "REMARK",
                                            Operator = LayerConditionOperator.IsNotEmpty
                                        }
                                    }
                                }
                            },
                            new LabelLayer
                            {
                                Id = "layer_2",
                                Name = "层 2",
                                PrintMode = LayerPrintMode.Conditional,
                                PrintWhen = new LayerConditionGroup
                                {
                                    LogicalOperator = LayerConditionLogicalOperator.And,
                                    Rules = new List<LayerConditionRule>
                                    {
                                        new LayerConditionRule
                                        {
                                            SourceName = "REMARK",
                                            Operator = LayerConditionOperator.IsEmpty
                                        }
                                    }
                                }
                            }
                        },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_l1", Name = "层1文本", LayerId = "layer_1",
                                XMm = 5, YMm = 5, WidthMm = 40, HeightMm = 10,
                                FontFamily = "Arial", FontSizePt = 10,
                                Segments = new List<DataSegment> { DataSegment.Fixed("LAYER1-ONLY") }
                            },
                            new TextElement
                            {
                                Id = "el_l2", Name = "层2文本", LayerId = "layer_2",
                                XMm = 5, YMm = 20, WidthMm = 40, HeightMm = 10,
                                FontFamily = "Arial", FontSizePt = 10,
                                Segments = new List<DataSegment> { DataSegment.Fixed("LAYER2-ONLY") }
                            }
                        }
                    };
                    var state = new TemplateRuntimeState();
                    state.LastManualValues["f_remark"] = "YJ152001 {";
                    repo.SaveTemplateAsync(alblPath, new LoadedTemplate { Template = tpl, RuntimeState = state }).GetAwaiter().GetResult();

                    var backend = new CapturingLayerPrintBackend();
                    var win = new MainWindow(
                        repository: repo,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra ZT410 (300 dpi)" },
                        suppressModalDialogs: true);
                    try
                    {
                        Assert.True(win.OpenTemplateFileAsync(alblPath).GetAwaiter().GetResult());
                        win.SetDesignMode(true);

                        // User clears REMARK DefaultValue to "" in Data Source dialog (making template an unsaved design draft)
                        var updatedFields = FieldConfigurationService.CloneFields(win.CurrentTemplateForTest!.Fields);
                        updatedFields[0].DefaultValue = string.Empty;
                        Assert.True(win.ApplyFieldDefinitionsForTest(updatedFields));

                        // Design test-print must use configured DefaultValue ("") instead of stale LastManualValues ("YJ152001 {")
                        var result = win.ExecutePrintAsync().GetAwaiter().GetResult();
                        Assert.NotNull(result);
                        Assert.True(result!.Submitted, result.ErrorMessage);
                        Assert.Single(backend.SubmittedJobs);

                        var submittedJob = backend.SubmittedJobs[0];
                        var firstSlot = submittedJob.Rows[0].Slots[0]!;
                        Assert.Equal(string.Empty, firstSlot.FieldValues["f_remark"]);

                        var activeLayerIds = TemplateLayerResolver.GetActiveLayerIdsForPrint(submittedJob.Template, firstSlot.FieldValues);
                        Assert.Equal(new[] { "layer_2" }, activeLayerIds);

                        var printableElements = TemplateLayerResolver.GetOrderedElementsForPrint(submittedJob.Template, firstSlot);
                        Assert.Single(printableElements);
                        Assert.Equal("el_l2", printableElements[0].Id);

                        // Unsaved design test-print does not mutate persisted LastManualValues on disk
                        var diskAfter = repo.LoadAsync(alblPath).GetAwaiter().GetResult();
                        Assert.Equal("YJ152001 {", diskAfter.RuntimeState.LastManualValues["f_remark"]);
                    }
                    finally
                    {
                        win.Close();
                    }
                }
                finally
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
                }
            });
        }

        [Fact]
        public void LayerActionBar_MatchesCompactIconStyleAndFitsMinPanelWidth()
        {
            RunSta(() =>
            {
                var win = new MainWindow(suppressModalDialogs: true);
                try
                {
                    win.SetDesignMode(true);
                    var layersTabPanel = Assert.IsType<System.Windows.Controls.DockPanel>(win.FindName("LayersTabPanel"));
                    layersTabPanel.Visibility = System.Windows.Visibility.Visible;

                    var expectedNames = new[]
                    {
                        "AddLayerBtn",
                        "DeleteLayerBtn",
                        "DuplicateLayerBtn",
                        "MoveLayerUpBtn",
                        "MoveLayerDownBtn",
                        "LayerPropsBtn"
                    };

                    var buttons = expectedNames
                        .Select(name => Assert.IsType<System.Windows.Controls.Button>(win.FindName(name)))
                        .ToList();

                    var panel = Assert.IsType<System.Windows.Controls.StackPanel>(buttons[0].Parent);
                    Assert.Equal(System.Windows.Controls.Orientation.Horizontal, panel.Orientation);
                    Assert.Equal(System.Windows.HorizontalAlignment.Center, panel.HorizontalAlignment);
                    Assert.Equal(expectedNames, panel.Children.OfType<System.Windows.Controls.Button>().Select(b => b.Name).ToArray());

                    var iconToolbarStyle = Assert.IsType<System.Windows.Style>(win.TryFindResource("IconToolbarButtonStyle"));
                    foreach (var btn in buttons)
                    {
                        Assert.NotNull(btn.Style);
                        Assert.Same(iconToolbarStyle, btn.Style.BasedOn);
                        Assert.Equal(26.0, btn.Width);
                        Assert.Equal(26.0, btn.Height);
                        Assert.False(string.IsNullOrWhiteSpace(btn.ToolTip as string));

                        var iconPath = Assert.IsType<System.Windows.Shapes.Path>(btn.Content);
                        Assert.InRange(iconPath.Width, 10.0, 12.0);
                        Assert.InRange(iconPath.Height, 10.0, 12.0);
                    }

                    // Measure & arrange at minimum left-toolbox column width (210 DIP minus 10+10 margin = 190 DIP)
                    var leftCol = Assert.IsType<System.Windows.Controls.ColumnDefinition>(win.FindName("LeftToolboxCol"));
                    Assert.Equal(210.0, leftCol.MinWidth);
                    panel.Measure(new System.Windows.Size(190.0, 36.0));
                    Assert.True(panel.DesiredSize.Width <= 190.0, $"Expected layer action bar width <= 190 DIP, actual={panel.DesiredSize.Width}");
                    panel.Arrange(new System.Windows.Rect(0, 0, 190.0, 36.0));
                    panel.UpdateLayout();
                    foreach (var btn in buttons)
                    {
                        Assert.Equal(26.0, btn.ActualWidth);
                        Assert.Equal(26.0, btn.ActualHeight);
                        var leftEdge = btn.TranslatePoint(new System.Windows.Point(0, 0), panel).X;
                        var rightEdge = btn.TranslatePoint(new System.Windows.Point(btn.ActualWidth, 0), panel).X;
                        Assert.True(leftEdge >= 0.0 && rightEdge <= 190.0,
                            $"Button {btn.Name} clipped in 190 DIP panel: [{leftEdge}, {rightEdge}]");
                    }

                    // Single-layer design mode button states
                    Assert.True(buttons[0].IsEnabled);  // AddLayerBtn
                    Assert.False(buttons[1].IsEnabled); // DeleteLayerBtn
                    Assert.True(buttons[2].IsEnabled);  // DuplicateLayerBtn
                    Assert.False(buttons[3].IsEnabled); // MoveLayerUpBtn
                    Assert.False(buttons[4].IsEnabled); // MoveLayerDownBtn
                    Assert.True(buttons[5].IsEnabled);  // LayerPropsBtn

                    // Daily mode disables all 6 layer action buttons
                    win.SetDesignMode(false);
                    Assert.All(buttons, b => Assert.False(b.IsEnabled));
                }
                finally
                {
                    win.Close();
                }
            });
        }
    }
}
