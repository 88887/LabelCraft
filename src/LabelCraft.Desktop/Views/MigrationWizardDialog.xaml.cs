using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Storage;
using LabelCraft.Desktop.Services;
using Microsoft.Win32;

namespace LabelCraft.Desktop.Views
{
    public partial class MigrationWizardDialog : Window
    {
        private const int LongRunningHintThresholdSeconds = 3;
        private static bool _rememberSaveBesideSource;

        private readonly ILabelTemplateRepository _repository;
        private readonly ITemplateLockProvider _lockProvider;
        private readonly bool _suppressModalDialogs;
        private bool _isAnalyzing;
        private DispatcherTimer? _loadingTimer;
        private Stopwatch? _loadingStopwatch;

        internal MigrationAnalysisReport? CurrentReport { get; private set; }
        public LoadedTemplate? GeneratedDraft { get; private set; }
        public string? GeneratedOutputPath { get; private set; }
        internal string LastErrorMessage { get; private set; } = string.Empty;
        internal string LastWarningMessage { get; private set; } = string.Empty;

        public MigrationWizardDialog(
            ILabelTemplateRepository repository,
            ITemplateLockProvider lockProvider,
            bool suppressModalDialogs = false)
        {
            InitializeComponent();
            LabelCraft.Desktop.Services.LocalizationService.AttachWindow(this);
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _lockProvider = lockProvider ?? throw new ArgumentNullException(nameof(lockProvider));
            _suppressModalDialogs = suppressModalDialogs;
            SaveBesideSourceCheck.IsChecked = _rememberSaveBesideSource;
            Closed += (_, _) => StopLoadingIndicator();
        }

        private void OnSaveBesideSourceChanged(object sender, RoutedEventArgs e)
        {
            _rememberSaveBesideSource = SaveBesideSourceCheck?.IsChecked == true;
        }

        private async void OnBrowseSourceClick(object sender, RoutedEventArgs e)
        {
            if (_isAnalyzing) return;

            var dlg = new OpenFileDialog
            {
                Title = "选择 BarTender 2016 样本副本（只读）",
                Filter = "BarTender 迁移源 (*.xml;*.btw)|*.xml;*.btw|所有文件 (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) != true) return;
            var loaded = await LoadAndAnalyzeSourceAsync(dlg.FileName);
            if (loaded &&
                CurrentReport != null &&
                CurrentReport.IsBtxmlFormat &&
                CurrentReport.DraftResult.DraftTemplate.Template.Elements.Count > 0)
            {
                // Auto-complete into the editor once structured conversion succeeds
                var ok = await CompleteMigrationToEditorAsync();
                if (ok)
                {
                    DialogResult = true;
                }
            }
        }

        internal bool LoadAndAnalyzeSourceForTest(string sourcePath) => LoadAndAnalyzeSource(sourcePath);

        internal Task<bool> LoadAndAnalyzeSourceAsyncForTest(string sourcePath) => LoadAndAnalyzeSourceAsync(sourcePath);

        private async Task<bool> LoadAndAnalyzeSourceAsync(string sourcePath)
        {
            if (_isAnalyzing) return false;
            ClearError();
            ClearWarning();
            StartLoadingIndicator(sourcePath);
            try
            {
                var report = await Task.Run(() => MigrationWizardService.AnalyzeSourceReadOnly(sourcePath));
                ApplyAnalysisReport(report);
                return true;
            }
            catch (LabelCraftException ex)
            {
                ShowError(DailyPrintWorkbenchService.SanitizeErrorMessage(ex.ErrorCode, ex.Message));
                return false;
            }
            catch
            {
                ShowError("读取迁移样本失败，请确认文件存在且格式正确。");
                return false;
            }
            finally
            {
                StopLoadingIndicator();
            }
        }

        private bool LoadAndAnalyzeSource(string sourcePath)
        {
            ClearError();
            ClearWarning();
            try
            {
                var report = MigrationWizardService.AnalyzeSourceReadOnly(sourcePath);
                ApplyAnalysisReport(report);
                return true;
            }
            catch (LabelCraftException ex)
            {
                ShowError(DailyPrintWorkbenchService.SanitizeErrorMessage(ex.ErrorCode, ex.Message));
                return false;
            }
            catch
            {
                ShowError("读取迁移样本失败，请确认文件存在且格式正确。");
                return false;
            }
        }

        private void ApplyAnalysisReport(MigrationAnalysisReport report)
        {
            CurrentReport = report;
            SourcePathBox.Text = report.SourcePath;
            SourceHashText.Text = LocalizationService.TranslateRuntimeText($"只读校验 SHA-256：{report.SourceSha256}（原文件保持只读不修改）");
            SummaryStatsText.Text = LocalizationService.TranslateRuntimeText(
                $"文字对象：{report.DraftResult.TextObjectCount} · 条码对象：{report.DraftResult.BarcodeObjectCount} · 命名数据源：{report.DraftResult.ExtractedNamedDataSources.Count}");

            var extractedRows = report.DraftResult.ExtractedNamedDataSources
                .Select(ds => LocalizationService.TranslateRuntimeText($"[命名数据源] {ds} → 人工输入 / SDK:{ds}"))
                .Concat(report.DraftResult.DraftTemplate.Template.Elements.Select((el, idx) =>
                    LocalizationService.TranslateRuntimeText($"[对象 {idx + 1}] {el.GetType().Name.Replace("Element", "")} ({el.WidthMm:0.#}×{el.HeightMm:0.#} mm)")))
                .ToList();
            ExtractedItemsListBox.ItemsSource = extractedRows;

            RisksListBox.ItemsSource = report.DraftResult.Risks
                .Select(r => $"[{r.RiskType}] {r.Description}")
                .ToList();
            TemplateNameBox.Text = report.DraftResult.DraftTemplate.Template.Name;
            var page = report.DraftResult.DraftTemplate.Template.Page;
            if (page != null && page.LabelWidthMm > 0 && page.LabelHeightMm > 0)
            {
                WidthBox.Text = page.LabelWidthMm.ToString("0.##", CultureInfo.InvariantCulture);
                HeightBox.Text = page.LabelHeightMm.ToString("0.##", CultureInfo.InvariantCulture);
            }

            var elementCount = report.DraftResult.DraftTemplate.Template.Elements.Count;
            if (string.Equals(report.ParseMode, BarTenderParseModes.FallbackUnparsed, StringComparison.Ordinal) ||
                elementCount == 0)
            {
                var firstRisk = report.DraftResult.Risks.FirstOrDefault()?.Description;
                var detail = string.IsNullOrWhiteSpace(firstRisk)
                    ? "未能从样本中提取到可绘制的文字或条码对象，直接生成草稿将得到空白模板。"
                    : $"未能从样本中提取到可绘制的画布对象（直接生成草稿将为空白模板）。原因：{firstRisk}";
                ShowWarning(detail);
            }
        }

        private void StartLoadingIndicator(string sourcePath)
        {
            _isAnalyzing = true;
            if (BrowseSourceBtn != null) BrowseSourceBtn.IsEnabled = false;
            if (SaveAsDraftBtn != null) SaveAsDraftBtn.IsEnabled = false;
            if (GenerateDraftBtn != null) GenerateDraftBtn.IsEnabled = false;

            var fileName = System.IO.Path.GetFileName(sourcePath);
            var isBtw = string.Equals(System.IO.Path.GetExtension(sourcePath), ".btw", StringComparison.OrdinalIgnoreCase);
            if (LoadingBannerText != null)
            {
                LoadingBannerText.Text = isBtw
                    ? $"正在调用本机 BarTender 引擎只读解析「{fileName}」，首次启动可能耗时较长，请稍候..."
                    : $"正在只读解析「{fileName}」，请稍候...";
            }
            if (LoadingBanner != null)
            {
                LoadingBanner.Visibility = Visibility.Visible;
            }

            _loadingStopwatch = Stopwatch.StartNew();
            _loadingTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _loadingTimer.Tick += (_, _) =>
            {
                if (!_isAnalyzing || _loadingStopwatch == null || LoadingBannerText == null) return;
                var sec = (int)_loadingStopwatch.Elapsed.TotalSeconds;
                if (sec >= LongRunningHintThresholdSeconds)
                {
                    LoadingBannerText.Text =
                        $"导入解析耗时较长（已等待 {sec} 秒），正在等待 BarTender 引擎完成只读解析「{fileName}」，请耐心稍候，切勿关闭窗口...";
                }
            };
            _loadingTimer.Start();
        }

        private void StopLoadingIndicator()
        {
            _isAnalyzing = false;
            if (_loadingTimer != null)
            {
                _loadingTimer.Stop();
                _loadingTimer = null;
            }
            _loadingStopwatch?.Stop();
            _loadingStopwatch = null;

            if (LoadingBanner != null) LoadingBanner.Visibility = Visibility.Collapsed;
            if (BrowseSourceBtn != null) BrowseSourceBtn.IsEnabled = true;
            if (SaveAsDraftBtn != null) SaveAsDraftBtn.IsEnabled = true;
            if (GenerateDraftBtn != null) GenerateDraftBtn.IsEnabled = true;
        }

        private async void OnGenerateDraftClick(object sender, RoutedEventArgs e)
        {
            var ok = await CompleteMigrationToEditorAsync();
            if (ok)
            {
                DialogResult = true;
            }
        }

        private async void OnSaveAsDraftClick(object sender, RoutedEventArgs e)
        {
            var initialDir = System.IO.Path.Combine(AppContext.BaseDirectory, "Templates");
            try { System.IO.Directory.CreateDirectory(initialDir); } catch { }
            var dlg = new SaveFileDialog
            {
                Title = "保存生成的 .lcf 草稿",
                Filter = "LabelCraft 模板 (*.lcf)|*.lcf|兼容旧版模板 (*.albl)|*.albl",
                DefaultExt = ".lcf",
                AddExtension = true,
                InitialDirectory = initialDir,
                FileName = (TemplateNameBox.Text?.Trim() ?? "MigratedDraft") + ".lcf"
            };
            if (dlg.ShowDialog(this) != true) return;

            var ok = await TryGenerateAndSaveDraftAsync(dlg.FileName);
            if (ok)
            {
                DialogResult = true;
            }
        }

        internal Task<bool> CompleteMigrationToEditorForTestAsync()
            => CompleteMigrationToEditorAsync();

        internal Task<bool> TryGenerateAndSaveDraftForTestAsync(string outputAlblPath)
            => TryGenerateAndSaveDraftAsync(outputAlblPath);

        private async Task<bool> CompleteMigrationToEditorAsync()
        {
            if (SaveBesideSourceCheck?.IsChecked == true)
            {
                if (CurrentReport == null || string.IsNullOrWhiteSpace(CurrentReport.SourcePath))
                {
                    ShowError("请先选择并分析 BarTender 样本副本（.xml 或 .btw）。");
                    return false;
                }

                string besidePath;
                try
                {
                    besidePath = MigrationWizardService.BuildBesideSourceOutputPath(
                        CurrentReport.SourcePath,
                        TemplateNameBox.Text);
                }
                catch (LabelCraftException ex)
                {
                    ShowError(DailyPrintWorkbenchService.SanitizeErrorMessage(ex.ErrorCode, ex.Message));
                    return false;
                }

                return await TryGenerateAndSaveDraftAsync(besidePath);
            }

            if (!TryBuildDraftFromInputs(out var draft) || draft == null)
            {
                return false;
            }

            GeneratedDraft = draft;
            GeneratedOutputPath = null;
            return true;
        }

        private bool TryBuildDraftFromInputs(out LoadedTemplate? draft)
        {
            draft = null;
            ClearError();

            if (!MigrationWizardService.TryParsePositiveDouble(WidthBox.Text, out var widthMm) ||
                !MigrationWizardService.TryParsePositiveDouble(HeightBox.Text, out var heightMm))
            {
                ShowError("单张宽度与高度必须为大于 0 的有效数值（mm）。");
                return false;
            }

            var includeSerial = IncludeSerialCheck.IsChecked == true;
            var digitLen = 4;
            long serialStart = 1;
            if (includeSerial)
            {
                if (!int.TryParse(SerialDigitsBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out digitLen) ||
                    digitLen < 1 || digitLen > 18)
                {
                    ShowError("流水号数字位数必须为 1 到 18 之间的整数。");
                    return false;
                }

                if (!long.TryParse(SerialStartBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out serialStart) ||
                    serialStart < 0)
                {
                    ShowError("首批起始号必须为大于或等于 0 的整数。");
                    return false;
                }
            }

            var confirmation = new MigrationDraftConfirmation
            {
                TemplateName = TemplateNameBox.Text ?? string.Empty,
                LabelWidthMm = widthMm,
                LabelHeightMm = heightMm,
                IncludeSerialField = includeSerial,
                SerialFieldName = SerialNameBox.Text ?? "SN",
                SerialPrefix = SerialPrefixBox.Text ?? string.Empty,
                SerialDigitLength = digitLen,
                ConfirmedFirstSerialStart = serialStart,
                RisksAndSerialConfirmedByOperator = true
            };

            var built = MigrationWizardService.BuildConfirmedDraft(CurrentReport, confirmation);
            if (!built.IsValid || built.Draft == null)
            {
                ShowError(built.ErrorMessage ?? "草稿参数校验未通过。");
                return false;
            }

            draft = built.Draft;
            return true;
        }

        private async Task<bool> TryGenerateAndSaveDraftAsync(string outputAlblPath)
        {
            if (!TryBuildDraftFromInputs(out var draft) || draft == null)
            {
                return false;
            }

            try
            {
                await MigrationWizardService.SaveDraftAsync(
                    _repository,
                    _lockProvider,
                    outputAlblPath,
                    draft,
                    CurrentReport?.SourcePath ?? string.Empty);

                GeneratedDraft = draft;
                GeneratedOutputPath = outputAlblPath;
                return true;
            }
            catch (LabelCraftException ex)
            {
                ShowError(DailyPrintWorkbenchService.SanitizeErrorMessage(ex.ErrorCode, ex.Message));
                return false;
            }
            catch
            {
                ShowError("保存 .lcf / .albl 草稿失败，请检查输出路径权限。");
                return false;
            }
        }

        private void ShowError(string message)
        {
            LastErrorMessage = message;
            ErrorBannerText.Text = message;
            ErrorBanner.Visibility = Visibility.Visible;
            if (!_suppressModalDialogs)
            {
                MessageBox.Show(this, message, "迁移向导提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ClearError()
        {
            LastErrorMessage = string.Empty;
            ErrorBannerText.Text = string.Empty;
            ErrorBanner.Visibility = Visibility.Collapsed;
        }

        private void ShowWarning(string message)
        {
            LastWarningMessage = message;
            if (WarningBannerText != null) WarningBannerText.Text = message;
            if (WarningBanner != null) WarningBanner.Visibility = Visibility.Visible;
        }

        private void ClearWarning()
        {
            LastWarningMessage = string.Empty;
            if (WarningBannerText != null) WarningBannerText.Text = string.Empty;
            if (WarningBanner != null) WarningBanner.Visibility = Visibility.Collapsed;
        }
    }
}
