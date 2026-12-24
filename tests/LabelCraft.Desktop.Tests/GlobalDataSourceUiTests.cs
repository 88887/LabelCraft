using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Desktop.Views;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class GlobalDataSourceUiTests : IDisposable
    {
        private readonly string _tempDir;

        public GlobalDataSourceUiTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_GdsUi_" + Guid.NewGuid().ToString("N"));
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

        [Fact]
        public void TC_GDS_08_ManageGlobalWithoutTemplate_AndScopeSwitchAndImport()
        {
            RunSta(() =>
            {
                var storePath = Path.Combine(_tempDir, "ui_global.json");
                var store = new FileGlobalDataSourceStore(storePath);

                // 1. Open UI-04 with NO template (template == null) and add global data sources
                var dlgNoTpl = new FieldManagementDialog(
                    template: null,
                    suppressModalDialogs: true,
                    globalStore: store,
                    globalStorePath: storePath,
                    initialSelectGlobal: true);

                dlgNoTpl.InvokeAddGlobalManualFieldForTest("工厂代码", "SZ01");
                dlgNoTpl.InvokeAddGlobalSerialFieldForTest("全厂号");
                Assert.True(dlgNoTpl.TryApplyForTest());
                Assert.Equal(2, dlgNoTpl.WorkingGlobalFieldsCountForTest);

                var persisted = store.LoadAsync(storePath).GetAwaiter().GetResult();
                Assert.Equal(2, persisted.DataSources.Count);
                Assert.Contains(persisted.DataSources, f => f.DisplayName == "工厂代码" && f.DefaultValue == "SZ01");

                // 2. Open UI-04 with a template and promote a local field to global
                var tpl = new LabelTemplate
                {
                    Name = "TestLabel",
                    Fields = new List<TemplateField>
                    {
                        new TemplateField { Id = "f_local", DisplayName = "本地变量", SdkFieldName = "本地变量", SourceType = FieldSourceType.ManualInput, DefaultValue = "LOC" }
                    },
                    Elements = new List<LabelElement>
                    {
                        new TextElement { Id = "t1", Segments = new List<DataSegment> { DataSegment.Field("f_local") } }
                    }
                };

                var dlgWithTpl = new FieldManagementDialog(
                    tpl,
                    suppressModalDialogs: true,
                    globalStore: store,
                    globalStorePath: storePath,
                    initialSelectGlobal: false);

                Assert.True(dlgWithTpl.InvokeSwitchScopeForTest()); // promotes f_local -> global
                Assert.True(dlgWithTpl.TryApplyForTest());
                Assert.Empty(dlgWithTpl.ResultFields);
                Assert.Single(dlgWithTpl.PendingSegmentRewrites);
                Assert.True(dlgWithTpl.PendingSegmentRewrites[0].ToGlobal);
                Assert.Equal(3, store.LoadAsync(storePath).GetAwaiter().GetResult().DataSources.Count);

                // 3. R5 regression: invalid local field blocks TryApply WITHOUT persisting pending global changes
                var bytesBeforeInvalid = File.ReadAllBytes(storePath);
                var badLocalTpl = new LabelTemplate
                {
                    Name = "BadLocal",
                    Fields = new List<TemplateField>
                    {
                        new TemplateField { Id = "f_bad", DisplayName = "", SourceType = FieldSourceType.ManualInput }
                    }
                };
                var dlgBad = new FieldManagementDialog(
                    badLocalTpl,
                    suppressModalDialogs: true,
                    globalStore: store,
                    globalStorePath: storePath,
                    initialSelectGlobal: true);
                dlgBad.InvokeAddGlobalTimeFieldForTest("全局时间项");
                Assert.False(dlgBad.TryApplyForTest());
                Assert.Equal(bytesBeforeInvalid, File.ReadAllBytes(storePath));
            });
        }

        [Fact]
        public void TC_GDS_08_MissingGlobalRecovery_RecreateAndConvertLocal()
        {
            RunSta(() =>
            {
                var storePath = Path.Combine(_tempDir, "recovery_global.json");
                var store = new FileGlobalDataSourceStore(storePath);
                var tpl = new LabelTemplate
                {
                    Name = "MissingGlobalLabel",
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "t1",
                            XMm = 5,
                            YMm = 5,
                            WidthMm = 50,
                            HeightMm = 10,
                            Segments = new List<DataSegment>
                            {
                                DataSegment.GlobalDataSource("g_missing_1", "缺失全局1"),
                                DataSegment.GlobalDataSource("g_missing_2", "缺失全局2")
                            }
                        }
                    }
                };

                var win = new MainWindow(suppressModalDialogs: true);
                try
                {
                    win.SetGlobalDataSourceStoreForTest(store, storePath);
                    win.LoadTemplateForTest(new LoadedTemplate { Template = tpl }, filePath: null);

                    // Recover #1 by recreating with original ID
                    Assert.True(win.RecoverMissingGlobalDataSourceForTest("g_missing_1", "recreate"));
                    var doc = store.LoadAsync(storePath).GetAwaiter().GetResult();
                    Assert.Contains(doc.DataSources, f => f.Id == "g_missing_1");

                    // Recover #2 by converting to current label local field
                    Assert.True(win.RecoverMissingGlobalDataSourceForTest("g_missing_2", "convert_local"));
                    var segs = ((TextElement)tpl.Elements[0]).Segments;
                    Assert.True(segs[0].IsGlobalDataSourceReference);
                    Assert.False(segs[1].IsGlobalDataSourceReference);
                    Assert.True(segs[1].IsFieldReference);
                    Assert.Single(tpl.Fields);

                    // Title must still NOT expose software version (REQ-VER-01 / T2.1-RC3)
                    Assert.DoesNotContain("1.7.0.0", win.Title ?? string.Empty);
                }
                finally
                {
                    win.Close();
                }
            });
        }
    }
}
