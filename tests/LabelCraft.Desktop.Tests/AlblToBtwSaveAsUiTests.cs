using System;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class AlblToBtwSaveAsUiTests : IDisposable
    {
        private readonly string _tempDir;

        public AlblToBtwSaveAsUiTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "albl_t44_ui_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
            catch
            {
            }
        }

        private static void RunOnStaThread(Func<Task> asyncAction)
        {
            ExceptionDispatchInfo? captured = null;
            using var done = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                async void Run()
                {
                    try
                    {
                        await asyncAction();
                    }
                    catch (Exception ex)
                    {
                        captured = ExceptionDispatchInfo.Capture(ex);
                    }
                    finally
                    {
                        Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                        done.Set();
                    }
                }
                Run();
                Dispatcher.Run();
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            done.Wait();
            thread.Join();
            captured?.Throw();
        }

        private sealed class FakeDesktopBtwExporter : IBarTenderBtwExporter
        {
            public BarTenderBtwExportCommand? LastCommand { get; private set; }
            public bool ShouldFail { get; set; }

            public BarTenderBtwExportOutcome ExportFromRenderedPng(
                BarTenderBtwExportCommand command,
                Action<string>? diagnosticLog = null)
            {
                LastCommand = command;
                if (ShouldFail)
                {
                    return new BarTenderBtwExportOutcome(
                        false,
                        null,
                        LabelCraftErrorCode.TemplateNotFound,
                        "未找到 BarTender 单图种子模板。");
                }

                var payload = Encoding.ASCII.GetBytes(
                    $"  Bar Tender Format File\r\nDocument: CompatibleVersion={command.TargetVersion.ToCompatibleVersionLabel()}; ArchiveVersion=88734\r\n");
                return new BarTenderBtwExportOutcome(true, payload, LabelCraftErrorCode.None, null);
            }
        }

        [Fact]
        public void TC_MIG_04_SaveAsDialogFilter_ContainsAlblAndTwoBarTenderVersions_AndRoutesCorrectly()
        {
            var filter = MainWindow.SaveAsFileDialogFilter;
            Assert.Contains("LabelCraft 模板 (*.lcf;*.albl)|*.lcf;*.albl", filter);
            Assert.Contains("BarTender 文档 - 2016 R1 和更高版本 (*.btw)|*.btw", filter);
            Assert.Contains("BarTender 文档 - 10.1 和更高版本 (*.btw)|*.btw", filter);

            Assert.False(MainWindow.TryResolveSaveAsBarTenderVersion(1, "demo.albl", out _));

            Assert.True(MainWindow.TryResolveSaveAsBarTenderVersion(2, "demo.btw", out var v2016));
            Assert.Equal(BarTenderTargetVersion.Version2016R1, v2016);

            Assert.True(MainWindow.TryResolveSaveAsBarTenderVersion(3, "demo.btw", out var v101));
            Assert.Equal(BarTenderTargetVersion.Version10_1, v101);

            Assert.True(MainWindow.TryResolveSaveAsBarTenderVersion(1, "manual.btw", out var vFallback));
            Assert.Equal(BarTenderTargetVersion.Version2016R1, vFallback);

            // R1-02: Rewriting extension from non-.btw to an already-existing .btw must trigger additional overwrite confirmation
            var existingBtw = Path.Combine(_tempDir, "conflict_target.btw");
            File.WriteAllText(existingBtw, "EXISTING_BTW");
            var resolvedRewritten = MainWindow.ResolveFinalBtwSaveAsPath(
                Path.Combine(_tempDir, "conflict_target.albl"),
                out var needsExtraConfirm);
            Assert.Equal(existingBtw, resolvedRewritten);
            Assert.True(needsExtraConfirm);

            // Direct .btw selection already covered by SaveFileDialog.OverwritePrompt
            var resolvedDirect = MainWindow.ResolveFinalBtwSaveAsPath(existingBtw, out var needsExtraDirect);
            Assert.Equal(existingBtw, resolvedDirect);
            Assert.False(needsExtraDirect);
        }

        [Fact]
        public void TC_MIG_04_DesignModeExportsBothVersions_DailyReadOnlyBlocked_FailureWritesNothing()
        {
            RunOnStaThread(async () =>
            {
                var win = new MainWindow(suppressModalDialogs: true);
                try
                {
                    var fakeExporter = new FakeDesktopBtwExporter();
                    win.BarTenderBtwExporterForTest = fakeExporter;

                    var out2016 = Path.Combine(_tempDir, "out_2016.btw");
                    var ok2016 = await win.ExportCurrentTemplateToBtwForTestAsync(
                        out2016,
                        BarTenderTargetVersion.Version2016R1,
                        overwrite: false);
                    Assert.True(ok2016);
                    Assert.True(File.Exists(out2016));
                    Assert.Equal(BarTenderTargetVersion.Version2016R1, fakeExporter.LastCommand!.TargetVersion);

                    var out101 = Path.Combine(_tempDir, "out_101.btw");
                    var ok101 = await win.ExportCurrentTemplateToBtwForTestAsync(
                        out101,
                        BarTenderTargetVersion.Version10_1,
                        overwrite: false);
                    Assert.True(ok101);
                    Assert.True(File.Exists(out101));
                    Assert.Equal(BarTenderTargetVersion.Version10_1, fakeExporter.LastCommand!.TargetVersion);

                    // Failure writes no fake file
                    fakeExporter.ShouldFail = true;
                    var outFail = Path.Combine(_tempDir, "out_fail.btw");
                    var okFail = await win.ExportCurrentTemplateToBtwForTestAsync(
                        outFail,
                        BarTenderTargetVersion.Version2016R1,
                        overwrite: false);
                    Assert.False(okFail);
                    Assert.False(File.Exists(outFail));

                    // Daily read-only mode blocks export completely
                    fakeExporter.ShouldFail = false;
                    win.ToggleModeBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Assert.False(win.IsDesignModeForTest);
                    var outDaily = Path.Combine(_tempDir, "out_daily.btw");
                    var okDaily = await win.ExportCurrentTemplateToBtwForTestAsync(
                        outDaily,
                        BarTenderTargetVersion.Version2016R1,
                        overwrite: false);
                    Assert.False(okDaily);
                    Assert.False(File.Exists(outDaily));
                }
                finally
                {
                    win.Close();
                }
            });
        }
    }
}
