using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Desktop.Views;
using LabelCraft.Rendering.Fonts;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class DataSourceDescriptionAndUppercaseUiTests : IDisposable
    {
        private readonly string _tempDir;

        public DataSourceDescriptionAndUppercaseUiTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_DsDescUi_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
            }
            catch { }
        }

        private static void RunSta(Action action)
        {
            Exception? captured = null;
            var t = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { captured = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (captured != null) throw new AggregateException(captured);
        }

        private static T RequireControl<T>(FrameworkElement root, string name) where T : class
        {
            var found = root.FindName(name) as T;
            Assert.NotNull(found);
            return found!;
        }

        private static void PumpLayout(Window window)
        {
            window.Show();
            window.UpdateLayout();
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        [Fact]
        public void TC_DS_29_DialogThreeTypesBothScopes_ScopeSwitch_AndBothListsHoverToolTips()
        {
            RunSta(() =>
            {
                var storePath = Path.Combine(_tempDir, "global_ds.json");
                var store = new FileGlobalDataSourceStore(storePath);
                store.SaveAsync(new GlobalDataSourceDocument
                {
                    DataSources = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "g_with_desc",
                            DisplayName = "C_PLANT",
                            SdkFieldName = "C_PLANT",
                            SourceType = FieldSourceType.ManualInput,
                            DefaultValue = "PSH1",
                            Description = "工厂代码\n用于外箱识别"
                        },
                        new TemplateField
                        {
                            Id = "g_empty_desc",
                            DisplayName = "G_EMPTY",
                            SdkFieldName = "G_EMPTY",
                            SourceType = FieldSourceType.ManualInput,
                            Description = "   "
                        }
                    }
                }, storePath).GetAwaiter().GetResult();

                var tpl = new LabelTemplate
                {
                    Name = "TooltipTest",
                    Fields = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "f_manual",
                            DisplayName = "QTY",
                            SdkFieldName = "QTY",
                            SourceType = FieldSourceType.ManualInput,
                            DefaultValue = "1250"
                        },
                        new TemplateField
                        {
                            Id = "f_date",
                            DisplayName = "PRINT_DATE",
                            SourceType = FieldSourceType.CurrentDate,
                            DateTimeFormat = "yyyyMMdd"
                        },
                        new TemplateField
                        {
                            Id = "f_sn",
                            DisplayName = "SN",
                            SourceType = FieldSourceType.SerialNumber,
                            SerialRule = new SerialRule { Prefix = "S", DigitLength = 4, InitialStart = 1 }
                        },
                        new TemplateField
                        {
                            Id = "f_nodoc",
                            DisplayName = "REMARK",
                            SdkFieldName = "REMARK",
                            SourceType = FieldSourceType.ManualInput
                        }
                    },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "t1",
                            XMm = 2, YMm = 2, WidthMm = 40, HeightMm = 10,
                            Segments = new List<DataSegment>
                            {
                                DataSegment.Field("f_manual"),
                                DataSegment.GlobalDataSource("g_missing", "MISSING_G")
                            }
                        }
                    }
                };

                // 1. Edit descriptions across all 3 field types (local) + global scope in FieldManagementDialog
                var dlg = new FieldManagementDialog(
                    tpl,
                    suppressModalDialogs: true,
                    globalStore: store,
                    globalStorePath: storePath,
                    initialSelectGlobal: false);

                var descBox = RequireControl<TextBox>(dlg, "DescriptionBox");
                var fieldListBox = RequireControl<ListBox>(dlg, "FieldListBox");
                var globalListBox = RequireControl<ListBox>(dlg, "GlobalFieldListBox");

                // Edit ManualInput description (multiline)
                fieldListBox.SelectedIndex = 0;
                descBox.Text = "数量字段\r\n每箱标准件数";

                // Edit CurrentDate description
                fieldListBox.SelectedIndex = 1;
                descBox.Text = "打印日期说明";

                // Edit SerialNumber description
                fieldListBox.SelectedIndex = 2;
                descBox.Text = "箱号流水号说明";

                // Set whitespace-only description on REMARK -> must normalize to null
                fieldListBox.SelectedIndex = 3;
                descBox.Text = "   \r\n  ";

                // Verify dialog FieldListBox ToolTip rendering on realized containers
                dlg.Left = -10000;
                dlg.Top = -10000;
                PumpLayout(dlg);
                try
                {
                    var dialogTipStyle = Assert.IsType<Style>(fieldListBox.Resources[typeof(ToolTip)]);
                    Assert.Contains(dialogTipStyle.Setters.OfType<Setter>(), s => s.Property == FrameworkElement.MaxWidthProperty && Equals(s.Value, 320.0));

                    var item0 = (ListBoxItem)fieldListBox.ItemContainerGenerator.ContainerFromIndex(0);
                    Assert.NotNull(item0);
                    Assert.Equal("数量字段\r\n每箱标准件数", Assert.IsType<string>(item0.ToolTip));

                    var item3 = (ListBoxItem)fieldListBox.ItemContainerGenerator.ContainerFromIndex(3);
                    Assert.NotNull(item3);
                    Assert.Null(item3.ToolTip);
                }
                finally
                {
                    dlg.Close();
                }

                // Edit global field description
                globalListBox.SelectedIndex = 0;
                descBox.Text = "厂区代码\n全局统一维护";

                Assert.True(dlg.TryApplyForTest());
                Assert.Equal("数量字段\r\n每箱标准件数", dlg.ResultFields.Single(f => f.Id == "f_manual").Description);
                Assert.Equal("打印日期说明", dlg.ResultFields.Single(f => f.Id == "f_date").Description);
                Assert.Equal("箱号流水号说明", dlg.ResultFields.Single(f => f.Id == "f_sn").Description);
                Assert.Null(dlg.ResultFields.Single(f => f.Id == "f_nodoc").Description);

                var persistedGlobal = store.LoadAsync(storePath).GetAwaiter().GetResult();
                Assert.Equal("厂区代码\n全局统一维护", persistedGlobal.DataSources.Single(f => f.Id == "g_with_desc").Description);
                Assert.Null(persistedGlobal.DataSources.Single(f => f.Id == "g_empty_desc").Description);

                // 2. Scope switch (promote local -> global AND convert global -> local) preserves Description
                tpl.Fields = dlg.ResultFields;
                var dlgPromote = new FieldManagementDialog(
                    tpl,
                    suppressModalDialogs: true,
                    globalStore: store,
                    globalStorePath: storePath,
                    initialFieldId: "f_date",
                    initialSelectGlobal: false);
                Assert.True(dlgPromote.InvokeSwitchScopeForTest()); // promote f_date -> global
                Assert.True(dlgPromote.TryApplyForTest());
                var afterPromote = store.LoadAsync(storePath).GetAwaiter().GetResult();
                var promotedDate = afterPromote.DataSources.Single(f => f.DisplayName == "PRINT_DATE");
                Assert.Equal("打印日期说明", promotedDate.Description);

                // Convert global -> local (g_with_desc -> current template local field) and verify Description is preserved
                tpl.Fields = dlgPromote.ResultFields;
                var dlgDemote = new FieldManagementDialog(
                    tpl,
                    suppressModalDialogs: true,
                    globalStore: store,
                    globalStorePath: storePath,
                    initialFieldId: "g_with_desc",
                    initialSelectGlobal: true);
                Assert.True(dlgDemote.InvokeSwitchScopeForTest()); // convert g_with_desc -> local
                Assert.True(dlgDemote.TryApplyForTest());
                var demotedLocal = dlgDemote.ResultFields.Single(f => f.DisplayName == "C_PLANT");
                Assert.Equal("厂区代码\n全局统一维护", demotedLocal.Description);
                tpl.Fields = dlgDemote.ResultFields;

                // 3. MainWindow left DataSourcesList ToolTip verification (local desc, empty desc, global desc, missing global)
                var window = new MainWindow();
                window.Left = -10000;
                window.Top = -10000;
                window.SetGlobalDataSourceStoreForTest(store, storePath);
                window.LoadTemplateForTest(new LoadedTemplate
                {
                    Template = tpl,
                    RuntimeState = new TemplateRuntimeState()
                });
                window.SetDesignMode(true);

                // Switch left toolbox to Data Sources tab so ListBox containers realize
                var dsTabPanel = RequireControl<DockPanel>(window, "DataSourcesTabPanel");
                var elTabPanel = RequireControl<DockPanel>(window, "ElementsTabPanel");
                dsTabPanel.Visibility = Visibility.Visible;
                elTabPanel.Visibility = Visibility.Collapsed;

                PumpLayout(window);
                try
                {
                    var dsList = RequireControl<ListBox>(window, "DataSourcesList");
                    var items = dsList.Items.Cast<DataSourceDisplayItem>().ToList();

                    // Missing global reference retains original prompt and has no empty ToolTip
                    var missingIdx = items.FindIndex(i => i.DisplayText.Contains("缺失全局") && i.DisplayText.Contains("MISSING_G"));
                    Assert.True(missingIdx >= 0);
                    Assert.Null(items[missingIdx].ToolTipText);
                    var missingContainer = (ListBoxItem)dsList.ItemContainerGenerator.ContainerFromIndex(missingIdx);
                    Assert.Null(missingContainer.ToolTip);

                    // Verify implicit ToolTip style sets MaxWidth=320 for automatic wrapping
                    var mainTipStyle = Assert.IsType<Style>(dsList.Resources[typeof(ToolTip)]);
                    Assert.Contains(mainTipStyle.Setters.OfType<Setter>(), s => s.Property == FrameworkElement.MaxWidthProperty && Equals(s.Value, 320.0));

                    // Local field with multi-line description shows wrapped ToolTip text
                    var qtyIdx = items.FindIndex(i => i.DisplayText.StartsWith("QTY", StringComparison.Ordinal));
                    Assert.True(qtyIdx >= 0);
                    var qtyContainer = (ListBoxItem)dsList.ItemContainerGenerator.ContainerFromIndex(qtyIdx);
                    Assert.Equal("数量字段\r\n每箱标准件数", Assert.IsType<string>(qtyContainer.ToolTip));

                    // Local field without description has null ToolTip
                    var remarkIdx = items.FindIndex(i => i.DisplayText.StartsWith("REMARK", StringComparison.Ordinal));
                    Assert.True(remarkIdx >= 0);
                    var remarkContainer = (ListBoxItem)dsList.ItemContainerGenerator.ContainerFromIndex(remarkIdx);
                    Assert.Null(remarkContainer.ToolTip);

                    // Demoted local field (converted from global) retains its multi-line ToolTip text
                    var demotedPlantIdx = items.FindIndex(i => !i.DisplayText.Contains("[全局]") && i.DisplayText.Contains("C_PLANT"));
                    Assert.True(demotedPlantIdx >= 0);
                    var demotedPlantContainer = (ListBoxItem)dsList.ItemContainerGenerator.ContainerFromIndex(demotedPlantIdx);
                    Assert.Equal("厂区代码\n全局统一维护", Assert.IsType<string>(demotedPlantContainer.ToolTip));

                    // Promoted global field with description shows wrapped ToolTip text
                    var gDateIdx = items.FindIndex(i => i.DisplayText.Contains("[全局]") && i.DisplayText.Contains("PRINT_DATE"));
                    Assert.True(gDateIdx >= 0);
                    var gDateContainer = (ListBoxItem)dsList.ItemContainerGenerator.ContainerFromIndex(gDateIdx);
                    Assert.Equal("打印日期说明", Assert.IsType<string>(gDateContainer.ToolTip));

                    // Global field with whitespace description has null ToolTip
                    var gEmptyIdx = items.FindIndex(i => i.DisplayText.Contains("G_EMPTY"));
                    Assert.True(gEmptyIdx >= 0);
                    var gEmptyContainer = (ListBoxItem)dsList.ItemContainerGenerator.ContainerFromIndex(gEmptyIdx);
                    Assert.Null(gEmptyContainer.ToolTip);
                }
                finally
                {
                    window.Close();
                }
            });
        }

        [Fact]
        public void TC_DS_30_NameInputDefaultsToUppercase_AndPreservesUntouchedLegacyNames()
        {
            RunSta(() =>
            {
                var storePath = Path.Combine(_tempDir, "global_upper.json");
                var store = new FileGlobalDataSourceStore(storePath);

                var tpl = new LabelTemplate
                {
                    Name = "UpperTest",
                    Fields = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "f_edit",
                            DisplayName = "OLD_NAME",
                            SdkFieldName = "OLD_NAME",
                            SourceType = FieldSourceType.ManualInput,
                            DefaultValue = "1"
                        },
                        new TemplateField
                        {
                            Id = "f_legacy_lower",
                            DisplayName = "legacy_lot",
                            SdkFieldName = "legacy_lot",
                            SourceType = FieldSourceType.ManualInput,
                            DefaultValue = "A1"
                        }
                    },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "t1",
                            XMm = 2, YMm = 2, WidthMm = 50, HeightMm = 10,
                            Segments = new List<DataSegment>
                            {
                                DataSegment.Field("f_edit"),
                                DataSegment.Field("f_legacy_lower"),
                                DataSegment.Fixed("RAW")
                            }
                        }
                    }
                };

                // 1. FieldManagementDialog: CharacterCasing=Upper, edited name uppercased & synced to SdkFieldName, untouched legacy name preserved
                var dlg = new FieldManagementDialog(
                    tpl,
                    suppressModalDialogs: true,
                    globalStore: store,
                    globalStorePath: storePath,
                    initialSelectGlobal: false);

                var nameBox = RequireControl<TextBox>(dlg, "DisplayNameBox");
                var descBox = RequireControl<TextBox>(dlg, "DescriptionBox");
                var fieldListBox = RequireControl<ListBox>(dlg, "FieldListBox");

                Assert.Equal(CharacterCasing.Upper, nameBox.CharacterCasing);

                // Edit first field with lowercase -> auto uppercased
                fieldListBox.SelectedIndex = 0;
                nameBox.Text = "flag_01";
                Assert.Equal("FLAG_01", nameBox.Text);

                // Touch ONLY description of second field (legacy lowercase name) -> name must NOT be rewritten
                fieldListBox.SelectedIndex = 1;
                Assert.Equal("legacy_lot", nameBox.Text);
                descBox.Text = "存量小写字段仅加描述";

                Assert.True(dlg.TryApplyForTest());
                var edited = dlg.ResultFields.Single(f => f.Id == "f_edit");
                var legacy = dlg.ResultFields.Single(f => f.Id == "f_legacy_lower");
                Assert.Equal("FLAG_01", edited.DisplayName);
                Assert.Equal("FLAG_01", edited.SdkFieldName);
                Assert.Equal("legacy_lot", legacy.DisplayName);
                Assert.Equal("legacy_lot", legacy.SdkFieldName);
                Assert.Equal("存量小写字段仅加描述", legacy.Description);

                // 2. ElementPropertiesDialog: SegFieldNameBox CharacterCasing=Upper, edited rename uppercases, untouched legacy preserved, new shared name uppercases
                tpl.Fields = dlg.ResultFields;
                var elDlg = new ElementPropertiesDialog(
                    tpl,
                    0,
                    new SkiaFontChecker(),
                    () => { },
                    () => { });
                var segNameBox = RequireControl<TextBox>(elDlg, "SegFieldNameBox");
                var segRequiredCheck = RequireControl<CheckBox>(elDlg, "SegRequiredCheck");

                Assert.Equal(CharacterCasing.Upper, segNameBox.CharacterCasing);

                // Select segment 0 (f_edit) and rename with lowercase
                elDlg.SelectSegmentForTest(0);
                segNameBox.Text = "cus_lot";
                elDlg.CommitFieldPropertiesForTest();
                Assert.Equal("CUS_LOT", tpl.Fields.Single(f => f.Id == "f_edit").DisplayName);
                Assert.Equal("CUS_LOT", tpl.Fields.Single(f => f.Id == "f_edit").SdkFieldName);

                // Select segment 1 (f_legacy_lower) and toggle IsRequired WITHOUT editing name -> legacy_lot preserved
                elDlg.SelectSegmentForTest(1);
                Assert.Equal("legacy_lot", segNameBox.Text);
                segRequiredCheck.IsChecked = true;
                elDlg.CommitFieldPropertiesForTest();
                Assert.Equal("legacy_lot", tpl.Fields.Single(f => f.Id == "f_legacy_lower").DisplayName);
                Assert.True(tpl.Fields.Single(f => f.Id == "f_legacy_lower").IsRequired);

                // Select segment 2 (embedded fixed) and share as named field with lowercase -> created uppercase
                elDlg.SelectSegmentForTest(2);
                Assert.True(elDlg.ShareEmbeddedSegmentWithNameForTest("batch_no"));
                var createdField = tpl.Fields.Single(f => f.DisplayName == "BATCH_NO");
                Assert.Equal("BATCH_NO", createdField.SdkFieldName);
            });
        }
    }
}
