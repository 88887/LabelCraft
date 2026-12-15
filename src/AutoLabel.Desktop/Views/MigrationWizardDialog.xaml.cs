using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Storage;
using AutoLabel.Desktop.Services;
using Microsoft.Win32;

namespace AutoLabel.Desktop.Views
{
    public partial class MigrationWizardDialog : Window
    {
        private readonly ILabelTemplateRepository _repository;
        private readonly ITemplateLockProvider _lockProvider;
        private readonly bool _suppressModalDialogs;

        internal MigrationAnalysisReport? CurrentReport { get; private set; }
        public LoadedTemplate? GeneratedDraft { get; private set; }
        public string? GeneratedOutputPath { get; private set; }
        internal string LastErrorMessage { get; private set; } = string.Empty;

        public MigrationWizardDialog(
            ILabelTemplateRepository repository,
            ITemplateLockProvider lockProvider,
            bool suppressModalDialogs = false)
        {
            InitializeComponent();
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _lockProvider = lockProvider ?? throw new ArgumentNullException(nameof(lockProvider));
            _suppressModalDialogs = suppressModalDialogs;
        }

        private void OnKeyParameterChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (ConfirmRisksAndSerialCheck != null)
            {
                ConfirmRisksAndSerialCheck.IsChecked = false;
            }
        }

        private void OnKeyParameterToggleChanged(object sender, RoutedEventArgs e)
        {
            if (ConfirmRisksAndSerialCheck != null)
            {
                ConfirmRisksAndSerialCheck.IsChecked = false;
            }
        }

        private void OnBrowseSourceClick(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择 BarTender 2016 样本副本（只读）",
                Filter = "BarTender 迁移源 (*.xml;*.btw)|*.xml;*.btw|所有文件 (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) != true) return;
            LoadAndAnalyzeSource(dlg.FileName);
        }

        internal bool LoadAndAnalyzeSourceForTest(string sourcePath) => LoadAndAnalyzeSource(sourcePath);

        private bool LoadAndAnalyzeSource(string sourcePath)
        {
            ClearError();
            try
            {
                var report = MigrationWizardService.AnalyzeSourceReadOnly(sourcePath);
                CurrentReport = report;
                ConfirmRisksAndSerialCheck.IsChecked = false;
                SourcePathBox.Text = report.SourcePath;
                SourceHashText.Text = $"只读校验 SHA-256：{report.SourceSha256}（原文件保持只读不修改）";
                SummaryStatsText.Text =
                    $"文字对象：{report.DraftResult.TextObjectCount} · 条码对象：{report.DraftResult.BarcodeObjectCount} · 命名数据源：{report.DraftResult.ExtractedNamedDataSources.Count}";

                var extractedRows = report.DraftResult.ExtractedNamedDataSources
                    .Select(ds => $"[命名数据源] {ds} → 人工输入 / SDK:{ds}")
                    .Concat(report.DraftResult.DraftTemplate.Template.Elements.Select((el, idx) =>
                        $"[对象 {idx + 1}] {el.GetType().Name.Replace("Element", "")} ({el.WidthMm:0.#}×{el.HeightMm:0.#} mm)"))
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
                return true;
            }
            catch (AutoLabelException ex)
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

        private async void OnGenerateDraftClick(object sender, RoutedEventArgs e)
        {
            var initialDir = System.IO.Path.Combine(AppContext.BaseDirectory, "Templates");
            try { System.IO.Directory.CreateDirectory(initialDir); } catch { }
            var dlg = new SaveFileDialog
            {
                Title = "保存生成的 .albl 草稿",
                Filter = "AutoLabel 模板 (*.albl)|*.albl",
                DefaultExt = ".albl",
                AddExtension = true,
                InitialDirectory = initialDir,
                FileName = (TemplateNameBox.Text?.Trim() ?? "MigratedDraft") + ".albl"
            };
            if (dlg.ShowDialog(this) != true) return;

            var ok = await TryGenerateAndSaveDraftAsync(dlg.FileName);
            if (ok)
            {
                DialogResult = true;
            }
        }

        internal Task<bool> TryGenerateAndSaveDraftForTestAsync(string outputAlblPath)
            => TryGenerateAndSaveDraftAsync(outputAlblPath);

        private async Task<bool> TryGenerateAndSaveDraftAsync(string outputAlblPath)
        {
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
                RisksAndSerialConfirmedByOperator = ConfirmRisksAndSerialCheck.IsChecked == true
            };

            var built = MigrationWizardService.BuildConfirmedDraft(CurrentReport, confirmation);
            if (!built.IsValid || built.Draft == null)
            {
                ShowError(built.ErrorMessage ?? "草稿参数校验未通过。");
                return false;
            }

            try
            {
                await MigrationWizardService.SaveDraftAsync(
                    _repository,
                    _lockProvider,
                    outputAlblPath,
                    built.Draft,
                    CurrentReport?.SourcePath ?? string.Empty);

                GeneratedDraft = built.Draft;
                GeneratedOutputPath = outputAlblPath;
                return true;
            }
            catch (AutoLabelException ex)
            {
                ShowError(DailyPrintWorkbenchService.SanitizeErrorMessage(ex.ErrorCode, ex.Message));
                return false;
            }
            catch
            {
                ShowError("保存 .albl 草稿失败，请检查输出路径权限。");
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
    }
}
