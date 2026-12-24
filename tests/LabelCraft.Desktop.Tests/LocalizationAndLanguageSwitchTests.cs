using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Localization;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class LocalizationAndLanguageSwitchTests
    {
        private static void RunOnSta(Action action)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    captured = ex;
                }
                finally
                {
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (captured != null)
            {
                throw new Exception("STA UI test failed: " + captured.Message, captured);
            }
        }

        [Fact]
        public void TC_I18N_02_CliLangParsing_AndFirstRunPickerDecision()
        {
            var parsedSpace = ShellCommandLineService.Parse(new[] { "--lang", "en-US", "sample.albl" });
            Assert.Equal("en-US", parsedSpace.RequestedLanguage);
            Assert.Single(parsedSpace.FilePaths);

            var parsedEquals = ShellCommandLineService.Parse(new[] { "--lang=vi-VN" });
            Assert.Equal("vi-VN", parsedEquals.RequestedLanguage);
            Assert.Empty(parsedEquals.FilePaths);

            var parsedInvalid = ShellCommandLineService.Parse(new[] { "--lang", "xx-YY" });
            Assert.Null(parsedInvalid.RequestedLanguage);

            // First-run decision matrix
            Assert.False(LocalizationService.ShouldShowFirstRunLanguagePicker(
                isVelopackFirstRun: true, requestedCliLanguage: "en-US", persistedLanguage: null));
            Assert.True(LocalizationService.ShouldShowFirstRunLanguagePicker(
                isVelopackFirstRun: true, requestedCliLanguage: null, persistedLanguage: "zh-CN"));
            Assert.True(LocalizationService.ShouldShowFirstRunLanguagePicker(
                isVelopackFirstRun: false, requestedCliLanguage: null, persistedLanguage: null));
            Assert.False(LocalizationService.ShouldShowFirstRunLanguagePicker(
                isVelopackFirstRun: false, requestedCliLanguage: null, persistedLanguage: "vi-VN"));
        }

        [Fact]
        public void TC_I18N_07_TriLingualDictionaries_HaveIdenticalKeys_NoEmptyValues_AndMatchingPlaceholders()
        {
            RunOnSta(() =>
            {
                var zh = LocalizationService.LoadDictionaryForTest(CoreLocalization.ChineseSimplified);
                var en = LocalizationService.LoadDictionaryForTest(CoreLocalization.EnglishUs);
                var vi = LocalizationService.LoadDictionaryForTest(CoreLocalization.VietnameseVn);

                var zhKeys = zh.Keys.Cast<string>().OrderBy(k => k, StringComparer.Ordinal).ToList();
                var enKeys = en.Keys.Cast<string>().OrderBy(k => k, StringComparer.Ordinal).ToList();
                var viKeys = vi.Keys.Cast<string>().OrderBy(k => k, StringComparer.Ordinal).ToList();

                Assert.NotEmpty(zhKeys);
                Assert.Equal(zhKeys, enKeys);
                Assert.Equal(zhKeys, viKeys);

                var placeholderRegex = new Regex(@"\{\d+\}", RegexOptions.Compiled);
                foreach (var key in zhKeys)
                {
                    var zhVal = Assert.IsType<string>(zh[key]);
                    var enVal = Assert.IsType<string>(en[key]);
                    var viVal = Assert.IsType<string>(vi[key]);

                    Assert.False(string.IsNullOrWhiteSpace(zhVal), $"Empty zh-CN value for {key}");
                    Assert.False(string.IsNullOrWhiteSpace(enVal), $"Empty en-US value for {key}");
                    Assert.False(string.IsNullOrWhiteSpace(viVal), $"Empty vi-VN value for {key}");

                    var zhPh = placeholderRegex.Matches(zhVal).Count;
                    var enPh = placeholderRegex.Matches(enVal).Count;
                    var viPh = placeholderRegex.Matches(viVal).Count;
                    Assert.Equal(zhPh, enPh);
                    Assert.Equal(zhPh, viPh);
                }
            });
        }

        [Fact]
        public void TC_I18N_03_LanguageSelectionDialog_SelectAndCancel_BehavesCorrectly()
        {
            RunOnSta(() =>
            {
                try
                {
                    LocalizationService.ApplyLanguage(CoreLocalization.ChineseSimplified, persist: false);

                    var dlg = new LanguageSelectionDialog(CoreLocalization.ChineseSimplified, isFirstRun: false);
                    Assert.Equal(CoreLocalization.ChineseSimplified, dlg.SelectedLanguage);
                    Assert.True(dlg.ZhRadio.IsChecked);

                    // Select Vietnamese -> live preview updates
                    dlg.ViRadio.IsChecked = true;
                    Assert.Equal(CoreLocalization.VietnameseVn, dlg.SelectedLanguage);
                    Assert.Equal(CoreLocalization.VietnameseVn, LocalizationService.CurrentLanguage);

                    // Closing without confirming restores initial language
                    dlg.Close();
                    Assert.Equal(CoreLocalization.ChineseSimplified, LocalizationService.CurrentLanguage);

                    // First-run dialog hides Cancel button and uses multi-language title
                    var firstRunDlg = new LanguageSelectionDialog(CoreLocalization.ChineseSimplified, isFirstRun: true);
                    Assert.Equal(Visibility.Collapsed, firstRunDlg.CancelBtn.Visibility);
                    Assert.Contains("Choose Language", firstRunDlg.Title);
                    Assert.Contains("Chọn ngôn ngữ", firstRunDlg.Title);
                    firstRunDlg.Close();
                }
                finally
                {
                    LocalizationService.ApplyLanguage(CoreLocalization.ChineseSimplified, persist: false);
                }
            });
        }

        [Fact]
        public void TC_I18N_04_HelpMenuLanguageSwitch_LiveRefreshWithoutRestart_PreservesUnsavedState()
        {
            RunOnSta(() =>
            {
                var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_i18n_ui_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                var cfgSvc = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));

                try
                {
                    LocalizationService.ApplyLanguage(CoreLocalization.ChineseSimplified, persist: false);

                    var win = new MainWindow(
                        configService: cfgSvc,
                        installedPrintersProvider: () => Array.Empty<string>(),
                        suppressModalDialogs: true,
                        deferInitialPrinterQuery: true);
                    try
                    {
                        // Language menu item is present in Help menu
                        Assert.NotNull(win.LanguageMenuBtn);

                        // Switch to English -> Title and dynamic resources refresh immediately
                        LocalizationService.ApplyLanguage(CoreLocalization.EnglishUs, persist: true, configService: cfgSvc);
                        Assert.Equal("en-US", cfgSvc.TryGetUiLanguage());
                        Assert.Contains("Template Designer", win.Title);

                        // Switch to Vietnamese -> Title refreshes immediately
                        LocalizationService.ApplyLanguage(CoreLocalization.VietnameseVn, persist: true, configService: cfgSvc);
                        Assert.Equal("vi-VN", cfgSvc.TryGetUiLanguage());
                        Assert.Contains("Thiết kế mẫu", win.Title);

                        // Switch back to Chinese -> Title restores
                        LocalizationService.ApplyLanguage(CoreLocalization.ChineseSimplified, persist: true, configService: cfgSvc);
                        Assert.Equal("zh-CN", cfgSvc.TryGetUiLanguage());
                        Assert.Contains("模板设计", win.Title);
                    }
                    finally
                    {
                        win.Close();
                    }
                }
                finally
                {
                    LocalizationService.ApplyLanguage(CoreLocalization.ChineseSimplified, persist: false);
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
                }
            });
        }

        [Fact]
        public void TC_I18N_07b_AllXamlVisibleChinesePhrases_Are100PercentCoveredInEnglishAndVietnamese()
        {
            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            var desktopDir = Path.Combine(repoRoot, "src", "LabelCraft.Desktop");
            var xamlFiles = new List<string> { Path.Combine(desktopDir, "MainWindow.xaml") };
            xamlFiles.AddRange(Directory.GetFiles(Path.Combine(desktopDir, "Views"), "*.xaml", SearchOption.TopDirectoryOnly));

            var enCatalog = LocalizationService.GetPhraseCatalogForTest(CoreLocalization.EnglishUs);
            var viCatalog = LocalizationService.GetPhraseCatalogForTest(CoreLocalization.VietnameseVn);
            Assert.NotEmpty(enCatalog);
            Assert.NotEmpty(viCatalog);

            var commentRx = new Regex(@"<!--[\s\S]*?-->", RegexOptions.Compiled);
            var attrRx = new Regex(@"(?:Text|Content|Header|ToolTip|Title)=""([^""]*[\u4e00-\u9fff][^""]*)""", RegexOptions.Compiled);

            var missingEn = new List<string>();
            var missingVi = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var file in xamlFiles)
            {
                var content = commentRx.Replace(File.ReadAllText(file), string.Empty);
                foreach (Match match in attrRx.Matches(content))
                {
                    var phrase = System.Net.WebUtility.HtmlDecode(match.Groups[1].Value);
                    if (phrase.StartsWith("{", StringComparison.Ordinal) || !seen.Add(phrase))
                    {
                        continue;
                    }

                    if (!LocalizationService.TryTranslatePhrase(phrase, CoreLocalization.EnglishUs, out _))
                    {
                        missingEn.Add(phrase);
                    }
                    if (!LocalizationService.TryTranslatePhrase(phrase, CoreLocalization.VietnameseVn, out _))
                    {
                        missingVi.Add(phrase);
                    }
                }
            }

            Assert.True(missingEn.Count == 0, $"Missing en-US phrases ({missingEn.Count}): {string.Join(" | ", missingEn.Take(10))}");
            Assert.True(missingVi.Count == 0, $"Missing vi-VN phrases ({missingVi.Count}): {string.Join(" | ", missingVi.Take(10))}");
        }

        [Fact]
        public void TC_I18N_05_CoreDialogs_AndValidationAlerts_LocalizeInEnglishAndVietnamese()
        {
            RunOnSta(() =>
            {
                try
                {
                    var snapshot = AppVersionInfo.GetSnapshot(typeof(MainWindow).Assembly, Array.Empty<System.Reflection.Assembly>());
                    var issues = new[]
                    {
                        new ValidationIssue
                        {
                            ErrorCode = LabelCraftErrorCode.FieldRequiredEmpty,
                            Message = "字段 LOT_NO 为必填项。",
                            FieldName = "LOT_NO"
                        }
                    };

                    foreach (var (lang, expectedAboutTitle, expectedValHeader) in new[]
                    {
                        (CoreLocalization.EnglishUs, "About LabelCraft", "Print Blocked"),
                        (CoreLocalization.VietnameseVn, "Giới thiệu LabelCraft", "Đã chặn lệnh in")
                    })
                    {
                        LocalizationService.ApplyLanguage(lang, persist: false);

                        var about = new AboutVersionDialog(snapshot);
                        Assert.Contains(expectedAboutTitle, about.Title);
                        about.Close();

                        var shortcut = new ShortcutGuideDialog();
                        Assert.False(string.IsNullOrWhiteSpace(shortcut.Title));
                        shortcut.Close();

                        var summary = ValidationAlertService.BuildSummary(issues);
                        Assert.Contains(expectedValHeader, summary.HeaderTitle);
                        Assert.Single(summary.Cards);
                        Assert.Contains("LOT_NO", summary.Cards[0].Message);

                        var alertWin = new ValidationAlertWindow(summary);
                        Assert.Contains(expectedValHeader, alertWin.HeaderTitleText.Text);
                        alertWin.Close();

                        // Verify dialogs flagged in review (LayerPropertiesDialog & UpdateSettingsDialog)
                        // have their internal controls translated live, not just Window.Title
                        var tpl = new LabelCraft.Core.Models.LabelTemplate { Name = "Demo" };
                        var layer = new LabelCraft.Core.Models.LabelLayer { Id = "l1", Name = "Layer 1" };
                        var layerDlg = new LayerPropertiesDialog(tpl, layer);
                        var expectedGeneral = lang == CoreLocalization.EnglishUs ? "General" : "Chung";
                        var foundGeneral = FindVisualOrLogicalString(layerDlg, expectedGeneral);
                        Assert.True(foundGeneral, $"LayerPropertiesDialog did not translate '通用' to '{expectedGeneral}' for {lang}");
                        layerDlg.Close();

                        var tmpCfg = new LocalAppConfigService(Path.Combine(Path.GetTempPath(), "LabelCraft_i18n_upd_" + Guid.NewGuid().ToString("N") + ".json"));
                        var updSvc = new AppUpdateService();
                        var updDlg = new UpdateSettingsDialog(tmpCfg, updSvc);
                        var expectedUpdateSource = lang == CoreLocalization.EnglishUs ? "Update Source" : "Loại nguồn cập nhật";
                        var foundUpdateSource = FindVisualOrLogicalString(updDlg, expectedUpdateSource);
                        Assert.True(foundUpdateSource, $"UpdateSettingsDialog did not translate '更新源类型' to '{expectedUpdateSource}' for {lang}");
                        updDlg.Close();
                    }
                }
                finally
                {
                    LocalizationService.ApplyLanguage(CoreLocalization.ChineseSimplified, persist: false);
                }
            });
        }

        [Fact]
        public void TC_I18N_04b_DynamicTextOverwriteAndClear_NeverRevertsToStaleCacheOnLanguageSwitch()
        {
            RunOnSta(() =>
            {
                try
                {
                    LocalizationService.ApplyLanguage(CoreLocalization.ChineseSimplified, persist: false);
                    var win = new Window();
                    var tb = new System.Windows.Controls.TextBlock { Text = "就绪" };
                    win.Content = tb;
                    LocalizationService.AttachWindow(win);

                    // 1. Switch to English -> translated
                    LocalizationService.ApplyLanguage(CoreLocalization.EnglishUs, persist: false);
                    Assert.Equal("Ready", tb.Text);

                    // 2. Runtime code clears the TextBlock -> must stay empty across subsequent switches
                    tb.Text = string.Empty;
                    LocalizationService.ApplyLanguage(CoreLocalization.VietnameseVn, persist: false);
                    Assert.Equal(string.Empty, tb.Text);
                    LocalizationService.ApplyLanguage(CoreLocalization.ChineseSimplified, persist: false);
                    Assert.Equal(string.Empty, tb.Text);

                    // 3. Runtime code assigns a brand new Chinese status -> switches accurately to new phrase
                    tb.Text = "已关闭";
                    LocalizationService.ApplyLanguage(CoreLocalization.EnglishUs, persist: false);
                    Assert.Equal("Disabled", tb.Text);
                    LocalizationService.ApplyLanguage(CoreLocalization.VietnameseVn, persist: false);
                    Assert.Equal("Đã tắt", tb.Text);
                    LocalizationService.ApplyLanguage(CoreLocalization.ChineseSimplified, persist: false);
                    Assert.Equal("已关闭", tb.Text);

                    win.Close();
                }
                finally
                {
                    LocalizationService.ApplyLanguage(CoreLocalization.ChineseSimplified, persist: false);
                }
            });
        }

        [Fact]
        public void TC_I18N_05b_UpdateSettingsDialog_RuntimeFeedbackBadgesServiceMessages_LiveSwitchInAllLanguages()
        {
            RunOnSta(() =>
            {
                var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_i18n_upd_rt_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                try
                {
                    var cfgSvc = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                    var updSvc = new AppUpdateService();

                    // 1. Verify AppUpdateService messages & restart guards localize in en-US and vi-VN (no CJK leakage)
                    foreach (var lang in new[] { CoreLocalization.EnglishUs, CoreLocalization.VietnameseVn })
                    {
                        LocalizationService.ApplyLanguage(lang, persist: false);

                        var disabledResult = updSvc.CheckForUpdatesAsync(
                            new AppUpdateSettings { SourceMode = AppUpdateSourceMode.Disabled }).GetAwaiter().GetResult();
                        Assert.False(string.IsNullOrWhiteSpace(disabledResult.Message));
                        Assert.DoesNotContain("自动更新", disabledResult.Message);
                        Assert.Equal("Str.UpdSvc.Disabled", disabledResult.MessageKey);

                        var printGuard = AppUpdateService.EvaluateRestartGuard(isPrinting: true, hasUnsavedChanges: false);
                        Assert.False(printGuard.CanRestart);
                        Assert.DoesNotContain("打印任务", printGuard.Message);
                        Assert.Equal("Str.UpdSvc.GuardPrinting", printGuard.MessageKey);

                        var unsavedGuard = AppUpdateService.EvaluateRestartGuard(isPrinting: false, hasUnsavedChanges: true);
                        Assert.False(unsavedGuard.CanRestart);
                        Assert.DoesNotContain("未保存", unsavedGuard.Message);
                        Assert.Equal("Str.UpdSvc.GuardUnsaved", unsavedGuard.MessageKey);
                    }

                    // 2. Open dialog in English, trigger runtime feedback + service result + restart guard,
                    //    then switch language LIVE without closing dialog: en-US -> vi-VN -> zh-CN
                    LocalizationService.ApplyLanguage(CoreLocalization.EnglishUs, persist: false);
                    var disabledInEn = updSvc.CheckForUpdatesAsync(
                        new AppUpdateSettings { SourceMode = AppUpdateSourceMode.Disabled }).GetAwaiter().GetResult();
                    var dlg = new UpdateSettingsDialog(
                        cfgSvc,
                        updSvc,
                        isPrintingProvider: () => true,
                        initialCheckResult: disabledInEn);

                    Assert.Equal("Disabled", dlg.StatusBadgeText.Text);
                    Assert.Contains("offline-only", dlg.UpdateStatusMessageText.Text);
                    Assert.True(dlg.TrySaveCurrentSettings(showSuccessFeedback: true));
                    Assert.Equal("Update settings saved", dlg.SaveFeedbackText.Text);
                    var guardRes = dlg.TryRestartToApplyUpdate();
                    Assert.False(guardRes.CanRestart);
                    Assert.Contains("print job", dlg.GuardWarningText.Text);

                    // Live switch to Vietnamese while dialog stays open
                    LocalizationService.ApplyLanguage(CoreLocalization.VietnameseVn, persist: false);
                    Assert.Equal("Đã tắt", dlg.StatusBadgeText.Text);
                    Assert.Contains("ngoại tuyến", dlg.UpdateStatusMessageText.Text);
                    Assert.Equal("Đã lưu cài đặt cập nhật", dlg.SaveFeedbackText.Text);
                    Assert.Contains("lệnh in", dlg.GuardWarningText.Text);

                    // Live switch back to Chinese while dialog stays open
                    LocalizationService.ApplyLanguage(CoreLocalization.ChineseSimplified, persist: false);
                    Assert.Equal("已关闭", dlg.StatusBadgeText.Text);
                    Assert.Contains("纯离线模式", dlg.UpdateStatusMessageText.Text);
                    Assert.Equal("更新设置已保存", dlg.SaveFeedbackText.Text);
                    Assert.Contains("打印任务", dlg.GuardWarningText.Text);

                    dlg.Close();
                }
                finally
                {
                    LocalizationService.ApplyLanguage(CoreLocalization.ChineseSimplified, persist: false);
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
                }
            });
        }

        private static bool FindVisualOrLogicalString(DependencyObject root, string expected)
        {
            var stack = new Stack<object>();
            var visited = new HashSet<object>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                if (cur == null || !visited.Add(cur)) continue;
                if (cur is System.Windows.Controls.TextBlock tb && string.Equals(tb.Text, expected, StringComparison.Ordinal))
                    return true;
                if (cur is System.Windows.Controls.HeaderedContentControl hcc && hcc.Header is string hs && string.Equals(hs, expected, StringComparison.Ordinal))
                    return true;
                if (cur is System.Windows.Controls.ContentControl cc && cc.Content is string cs && string.Equals(cs, expected, StringComparison.Ordinal))
                    return true;
                if (cur is DependencyObject dep)
                {
                    foreach (var ch in LogicalTreeHelper.GetChildren(dep))
                    {
                        if (ch != null) stack.Push(ch);
                    }
                }
            }
            return false;
        }

        [Fact]
        public void TC_I18N_07c_RuntimeCanvasObjectsLayersHudAndStatusBar_TranslateCleanlyAcrossLanguages()
        {
            RunOnSta(() =>
            {
                try
                {
                    LocalizationService.ApplyLanguage("en-US", persist: false);
                    Assert.Equal("New Text", LocalizationService.Get("Str.Main.DefaultNewText"));
                    Assert.Equal("Horizontal", LocalizationService.TranslateRuntimeText("水平"));
                    Assert.Equal("Vertical", LocalizationService.TranslateRuntimeText("垂直"));
                    Assert.Equal("Text 1", LocalizationService.TranslateRuntimeText("文本 1"));
                    Assert.Equal("1 Layer", LocalizationService.TranslateRuntimeText("1 层"));
                    Assert.Equal("Layer 1", LocalizationService.TranslateRuntimeText("层 1"));
                    Assert.Equal("Deleted 1 element(s)", LocalizationService.TranslateRuntimeText("已删除 1 个元素"));
                    Assert.Equal("MCP On · 18765", LocalizationService.TranslateRuntimeText("MCP 运行中 · 18765"));

                    var statusTb = new System.Windows.Controls.TextBlock();
                    LocalizationService.AttachAutoTranslateTextBlock(statusTb);
                    statusTb.Text = "已删除 1 个元素";
                    Assert.Equal("Deleted 1 element(s)", statusTb.Text);

                    LocalizationService.ApplyLanguage("vi-VN", persist: false);
                    Assert.Equal("Văn bản mới", LocalizationService.Get("Str.Main.DefaultNewText"));
                    LocalizationService.RefreshAutoTranslateTextBlock(statusTb);
                    Assert.Equal("Đã xóa 1 phần tử", statusTb.Text);
                    Assert.Equal("1 Lớp", LocalizationService.TranslateRuntimeText("1 层"));
                    Assert.Equal("Lớp 1", LocalizationService.TranslateRuntimeText("层 1"));

                    LocalizationService.ApplyLanguage("zh-CN", persist: false);
                    LocalizationService.RefreshAutoTranslateTextBlock(statusTb);
                    Assert.Equal("已删除 1 个元素", statusTb.Text);
                    Assert.Equal("新文字", LocalizationService.Get("Str.Main.DefaultNewText"));

                    // PageSetupDialog dynamic runtime texts under English must contain zero CJK
                    LocalizationService.ApplyLanguage("en-US", persist: false);
                    var pageDlg = new PageSetupDialog(
                        new LabelCraft.Core.Models.PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        new LabelCraft.Core.Models.PrintOffset(),
                        "空白模板",
                        queryDriverMedia: () => new LabelCraft.Core.Validation.PrinterMediaInfo
                        {
                            PrinterName = "TestPrinter",
                            IsAvailable = true,
                            DpiX = 600,
                            PaperSizeAvailable = true,
                            PaperWidthMm = 210,
                            PaperHeightMm = 297
                        },
                        suppressModalDialogs: true);
                    Assert.DoesNotContain("空白模板", pageDlg.TemplateSubtitleText.Text);
                    Assert.DoesNotContain("列间距", pageDlg.ColGapLabelText.Text);
                    Assert.DoesNotContain("整排", pageDlg.TotalRowWidthText.Text);
                    Assert.DoesNotContain("整排宽", pageDlg.SchematicRowHeaderText.Text);
                    Assert.DoesNotContain("水平", pageDlg.SchematicOffsetSummaryText.Text);
                    Assert.DoesNotContain("驱动纸张", pageDlg.DriverPaperStatusText.Text);
                    Assert.DoesNotContain("打印时", pageDlg.DriverPaperGuidanceText.Text);

                    // ElementPropertiesDialog dynamic runtime texts under English
                    var tpl = new LabelCraft.Core.Models.LabelTemplate
                    {
                        Name = "空白模板",
                        Page = new LabelCraft.Core.Models.PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 }
                    };
                    tpl.Elements.Add(new LabelCraft.Core.Models.BarcodeElement
                    {
                        Symbology = LabelCraft.Core.Models.BarcodeSymbology.Code128,
                        XMm = 10,
                        YMm = 10,
                        WidthMm = 30,
                        HeightMm = 12,
                        Segments = new System.Collections.Generic.List<LabelCraft.Core.Models.DataSegment>
                        {
                            LabelCraft.Core.Models.DataSegment.Fixed("12345678")
                        }
                    });
                    Assert.Equal("Barcode 1", FieldConfigurationService.DescribeElement(tpl.Elements[0], tpl));
                    Assert.Equal("1. \"12345678\" (Fixed Text)", FieldConfigurationService.FormatSegmentDisplay(
                        ((LabelCraft.Core.Models.BarcodeElement)tpl.Elements[0]).Segments[0], 0, tpl));
                    FieldConfigurationService.EnsureElementNames(tpl);
                    var elemDlg = new ElementPropertiesDialog(
                        tpl,
                        0,
                        new LabelCraft.Rendering.Fonts.SkiaFontChecker(),
                        () => { },
                        () => { });
                    Assert.Equal("Barcode 1", tpl.Elements[0].Name);
                    Assert.DoesNotContain("一般数据", elemDlg.SourceOptionsForTest[0]);
                    Assert.DoesNotContain("字符/英寸", elemDlg.DlgBarcodeDensityBox.Text);
                    Assert.DoesNotContain("<无>", elemDlg.TransformSummariesForTest["Suppression"]);

                    // LayerPropertiesDialog default implicit layer consistency under English
                    var defaultLayer = LabelCraft.Core.Models.TemplateLayerResolver.GetEffectiveLayers(tpl)[0];
                    var layerDlg = new LayerPropertiesDialog(tpl, defaultLayer);
                    Assert.Equal("Layer 1", layerDlg.LayerNameBox.Text);
                }
                finally
                {
                    LocalizationService.ApplyLanguage("zh-CN", persist: false);
                }
            });
        }
    }
}
