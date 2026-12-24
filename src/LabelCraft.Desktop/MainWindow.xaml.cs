using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Printing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Barcodes;
using LabelCraft.Rendering.Fonts;
using Microsoft.Win32;
using SkiaSharp;

namespace LabelCraft.Desktop
{
    public partial class MainWindow : Window
    {
        private readonly ILabelTemplateRepository _repository;
        private readonly ITemplateLockProvider _lockProvider;
        private readonly LocalAppConfigService _configService;
        private readonly AppUpdateService _updateService;
        private AppUpdateCheckResult? _latestBackgroundUpdateResult;
        private readonly BatchDataExpander _expander = new BatchDataExpander();
        private readonly IFontChecker _fontChecker;
        private readonly SkiaLabelRenderer _renderer;
        private readonly IPrintBackend _backend;
        private readonly PrintPipeline _pipeline;
        private readonly IClock _clock;
        private readonly IDiagnosticLogger _logger;
        private readonly McpHostController _mcpHostController;
        private readonly Func<IEnumerable<string>> _installedPrintersProvider;
        private readonly Action<string>? _openPrinterPreferencesAction;
        private readonly bool _suppressModalDialogs;
        private UndoRedoManager _undoRedo = new UndoRedoManager();
        private readonly DesignerCanvasInteractionController _canvasInteraction = new DesignerCanvasInteractionController();
        private readonly Dictionary<string, TextBox> _manualInputBoxes = new Dictionary<string, TextBox>(StringComparer.Ordinal);
        private readonly List<TextBox> _orderedManualInputBoxes = new List<TextBox>();
        private readonly List<DataSegment> _workingSegments = new List<DataSegment>();
        private readonly List<Border> _multiSelectionBoxes = new List<Border>();
        private readonly List<OpenTemplateTab> _openTabs = new List<OpenTemplateTab>();
        private int _activeTabIndex = -1;
        private int _untitledTabCounter = 1;
        private List<string> _elementClipboard = new List<string>();
        private int _clipboardPasteCount;
        private uint _internalCopyClipboardSeq;
        private int _inlineEditingElementIndex = -1;
        private bool _isClosingInlineEditor;
        private bool _isProcessingTemplateDrop;

        private const int SM_CXSIZEFRAME = 32;
        private const int SM_CYSIZEFRAME = 33;
        private const int SM_CXPADDEDBORDER = 92;

        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

        private sealed class OpenTemplateTab
        {
            public Guid TabId { get; } = Guid.NewGuid();
            public LoadedTemplate Loaded { get; set; } = new LoadedTemplate();
            public string? FilePath { get; set; }
            public string? LoadedDesignFingerprint { get; set; }
            public UndoRedoManager UndoRedo { get; set; } = new UndoRedoManager();
            public string? SelectedElementId { get; set; }
            public double? CanvasZoomFactor { get; set; }
            public bool IsInitialDefaultDemo { get; set; }

            /// <summary>设计器内存态参考底图 PNG（绝不写入 .albl、绝不参与打印）。</summary>
            public byte[]? ReferenceUnderlayPngBytes { get; set; }
            public BitmapImage? ReferenceUnderlayBitmapCache { get; set; }
            public bool ShowReferenceUnderlay { get; set; }
            public double ReferenceUnderlayOpacity { get; set; } = 0.28;

            /// <summary>设计器内存态边距标尺与临时测距标尺（绝不写入 .albl、绝不置脏、绝不参与打印）。</summary>
            public bool ShowMarginRuler { get; set; }
            public List<TemporaryRulerLine> TemporaryRulers { get; } = new();

            public string DisplayTitle
            {
                get
                {
                    if (!string.IsNullOrWhiteSpace(FilePath))
                    {
                        return Path.GetFileName(FilePath);
                    }
                    var rawName = string.IsNullOrWhiteSpace(Loaded?.Template?.Name) ? "新建模板" : Loaded.Template.Name;
                    return LocalizationService.TranslateRuntimeText(rawName);
                }
            }

            public bool IsDirty
            {
                get
                {
                    if (Loaded?.Template == null) return false;
                    if (string.IsNullOrWhiteSpace(FilePath))
                    {
                        return !IsInitialDefaultDemo || UndoRedo.CanUndo;
                    }
                    if (string.IsNullOrEmpty(LoadedDesignFingerprint)) return false;
                    var currentFp = DesignerTemplateSaveService.ComputeDesignFingerprint(Loaded.Template, Loaded.Assets);
                    return !string.Equals(currentFp, LoadedDesignFingerprint, StringComparison.Ordinal);
                }
            }
        }

        private sealed record FieldOptionItem(string FieldId, string Label);
        private sealed record ContentModeOptionItem(ElementContentBindingMode Mode, string Label);
        private sealed record PendingImagePlacement(byte[] Bytes, string Extension, string SourceLabel, LabelTemplate TargetTemplate);
        private sealed record DataSourceListEntry(bool IsGlobal, bool IsMissing, string Id, string? SnapshotName);

        private IGlobalDataSourceStore _globalDataSourceStore = new FileGlobalDataSourceStore();
        private string? _globalDataSourceStorePath;
        private GlobalDataSourceDocument _globalDataSourceDoc = new GlobalDataSourceDocument();
        private readonly List<DataSourceListEntry> _dataSourceListEntries = new List<DataSourceListEntry>();

        private LoadedTemplate? _currentLoaded;
        private string? _currentFilePath;
        private string? _loadedDesignFingerprint;
        private bool _isDesignMode;
        private bool _isBindingTemplate;
        private bool _isSyncingSelection;
        private bool _isSyncingInspector;
        private bool _isPrinting;
        private long _templateSessionVersion;
        private string? _selectedElementId;
        private CanvasPlacementTool _pendingPlacementTool = CanvasPlacementTool.None;
        private ShapePreset _selectedShapePreset = ShapeLibraryCatalog.Presets[0];
        private readonly List<Button> _shapePresetButtons = new();
        private PendingImagePlacement? _pendingImagePlacement;
        private bool _isSelectingPlacementImage;
        private bool _suppressNextCanvasContextMenu;
        private bool _suppressNextPlacementDoubleClick;
        private readonly AppVersionSnapshot _versionSnapshot;

        private readonly Dictionary<string, TextBox> _additionalSerialStartBoxes = new(StringComparer.Ordinal);
        private readonly HashSet<string> _manuallyEditedSerialFieldIds = new(StringComparer.Ordinal);
        private string? _primarySerialFieldId;
        private bool _isSyncingSerialDefaults;
        private int _pendingInlineEditCandidateIndex = -1;
        private CanvasSize _pendingInlineEditSurfaceSize;
        private System.Windows.Threading.DispatcherTimer? _inlineEditDelayTimer;
        private bool _isInitialPrinterDiscoveryPending;
        private bool _suppressLivePreviewDuringStartup;
        private bool _isWindowClosed;
        private long _printerListDiscoveryVersion;
        private long _printerStatusQueryVersion;
        private Task? _initialPrinterDiscoveryTask;

        internal Func<bool>? IsCanvasMouseCapturedOverride { get; set; }
        internal Action? ReleaseCanvasMouseCaptureOverride { get; set; }
        internal DesignerCanvasInteractionController CanvasInteraction => _canvasInteraction;
        internal UndoRedoManager UndoRedo => _undoRedo;
        internal LoadedTemplate? CurrentLoaded => _currentLoaded;
        internal bool IsDesignModeForTest => _isDesignMode;
        internal string? LastNotificationMessage { get; private set; }
        internal IReadOnlyList<ValidationIssue> LastValidationIssues { get; private set; } = Array.Empty<ValidationIssue>();
        internal ValidationAlertSummary? LastValidationSummary { get; private set; }
        internal McpHostController McpHostControllerForTest => _mcpHostController;
        internal Task? InitialPrinterDiscoveryTaskForTest => _initialPrinterDiscoveryTask;
        internal bool IsInitialPrinterDiscoveryPendingForTest => _isInitialPrinterDiscoveryPending;
        internal void TriggerDeferredPrinterDiscoveryForTest() => StartBackgroundPrinterDiscoveryIfPending();
        internal void SetDesignModeForTest(bool designMode) => SetDesignMode(designMode);
        internal McpSettingsDialog CreateMcpSettingsDialogForTest(Action<string>? clipboardWriter = null)
            => new McpSettingsDialog(_mcpHostController, clipboardWriter);

        private double _designOverflowPadLeftRatio;
        private double _designOverflowPadTopRatio;
        private double _designOverflowPadRightRatio;
        private double _designOverflowPadBottomRatio;
        private bool _hasDesignCanvasOverflow;
        private const double BaseDesignerCanvasSurfaceMarginDip = 24.0;

        internal bool HasDesignCanvasOverflowForTest => _hasDesignCanvasOverflow;
        internal Thickness DesignerCanvasSurfaceMarginForTest => DesignerCanvasSurface.Margin;
        internal Cursor? DesignerCanvasWorkspaceHostCursorForTest => DesignerCanvasWorkspaceHost?.Cursor;
        internal void RefreshLivePreviewForTest() => RefreshLivePreview();
        internal void CompleteCanvasDragForTest() => CompleteCanvasDrag();

        private bool IsCanvasMouseCaptured =>
            IsCanvasMouseCapturedOverride?.Invoke() ??
            (DesignerCanvasWorkspaceHost?.IsMouseCaptured == true || DesignerCanvasSurface.IsMouseCaptured);

        private void CaptureCanvasMouse()
        {
            if (DesignerCanvasWorkspaceHost != null)
            {
                DesignerCanvasWorkspaceHost.CaptureMouse();
            }
            else
            {
                DesignerCanvasSurface?.CaptureMouse();
            }
        }

        private void ReleaseCanvasMouseCapture()
        {
            if (ReleaseCanvasMouseCaptureOverride != null)
            {
                ReleaseCanvasMouseCaptureOverride();
            }
            else
            {
                if (DesignerCanvasWorkspaceHost != null && DesignerCanvasWorkspaceHost.IsMouseCaptured)
                {
                    DesignerCanvasWorkspaceHost.ReleaseMouseCapture();
                }
                if (DesignerCanvasSurface != null && DesignerCanvasSurface.IsMouseCaptured)
                {
                    DesignerCanvasSurface.ReleaseMouseCapture();
                }
            }
        }

        private void SetCanvasCursor(Cursor cursor)
        {
            if (DesignerCanvasWorkspaceHost != null)
            {
                DesignerCanvasWorkspaceHost.Cursor = cursor;
            }
            if (DesignerCanvasSurface != null)
            {
                DesignerCanvasSurface.Cursor = cursor;
            }
        }

        public MainWindow()
            : this(null, null, null, null, null, null, null, suppressModalDialogs: false, fontChecker: null, openPrinterPreferencesAction: null, deferInitialPrinterQuery: true)
        {
        }

        internal MainWindow(
            ILabelTemplateRepository? repository = null,
            LocalAppConfigService? configService = null,
            IPrintBackend? backend = null,
            Func<IEnumerable<string>>? installedPrintersProvider = null,
            ITemplateLockProvider? lockProvider = null,
            IClock? clock = null,
            IDiagnosticLogger? logger = null,
            bool suppressModalDialogs = false,
            IFontChecker? fontChecker = null,
            Action<string>? openPrinterPreferencesAction = null,
            bool deferInitialPrinterQuery = false,
            AppUpdateService? updateService = null)
        {
            InitializeComponent();
            LocalizationService.AttachWindow(this);
            LocalizationService.AttachAutoTranslateTextBlock(StatusBarText);
            LocalizationService.LanguageChanged += OnApplicationLanguageChanged;
            ElementsTreeList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnElementsTreeScrollChanged));
            ElementsTreeList.PreviewMouseWheel += OnElementsTreePreviewMouseWheel;
            _repository = repository ?? new AlblTemplateRepository();
            _lockProvider = lockProvider ?? new CrossProcessTemplateLockProvider();
            _configService = configService ?? new LocalAppConfigService();
            _updateService = updateService ?? new AppUpdateService();
            _fontChecker = fontChecker ?? new SkiaFontChecker();
            _renderer = new SkiaLabelRenderer(_expander, null, _fontChecker);
            _logger = logger ?? new FileDiagnosticLogger();
            _backend = backend ?? new AutoRoutingPrintBackend(_renderer, _logger, _expander);
            _clock = clock ?? SystemClock.Instance;
            _installedPrintersProvider = installedPrintersProvider ?? GetSystemInstalledPrinters;
            _openPrinterPreferencesAction = openPrinterPreferencesAction;
            _suppressModalDialogs = suppressModalDialogs;
            _versionSnapshot = AppVersionInfo.GetSnapshot(
                typeof(MainWindow).Assembly,
                new[]
                {
                    typeof(AppVersionInfo).Assembly,
                    typeof(SkiaLabelRenderer).Assembly,
                    typeof(PrintPipeline).Assembly
                });
            if (VersionStatusBtn != null)
            {
                VersionStatusBtn.Content = _versionSnapshot.ShortTag;
                VersionStatusBtn.ToolTip = $"{_versionSnapshot.ProductName} {_versionSnapshot.ShortTag} — {LocalizationService.Get("Str.Main.VersionTip")}";
            }
            _logger.LogInfo("AppStartup", $"LabelCraft {_versionSnapshot.ShortTag} (File={_versionSnapshot.FileVersion}, Schema=v{_versionSnapshot.TemplateSchemaVersion}) started.");
            _pipeline = new PrintPipeline(
                repository: _repository,
                lockProvider: _lockProvider,
                renderer: _renderer,
                fontChecker: _fontChecker,
                backend: _backend,
                clock: _clock,
                logger: _logger);
            LocalAppConfig? startupConfig = null;
            try
            {
                startupConfig = _configService.Load();
            }
            catch
            {
                // Individual subsystems keep their own fallback/error handling when local config is corrupted.
            }

            _mcpHostController = new McpHostController(
                configService: _configService,
                logger: _logger,
                printBackend: _backend,
                fontChecker: _fontChecker,
                clock: _clock);
            _mcpHostController.StatusChanged += OnMcpHostStatusChanged;
            _mcpHostController.InitializeOnStartup(startupConfig);
            UpdateMcpStatusBadge(_mcpHostController.CurrentStatus);

            if (!suppressModalDialogs || updateService != null)
            {
                var capturedStartupUpdateConfig = startupConfig?.Update;
                Loaded += (_, _) => _ = RunSilentStartupUpdateCheckAsync(capturedStartupUpdateConfig);
            }

            PropTextAlignCombo.ItemsSource = ElementPropertyService.TextAlignmentOptions;
            PropTextVerticalAlignCombo.ItemsSource = ElementPropertyService.TextVerticalAlignmentOptions;
            PropTextAutoFitCombo.ItemsSource = ElementPropertyService.TextAutoFitModeOptions;
            PropBarcodeSymbologyCombo.ItemsSource = ElementPropertyService.SymbologyOptions;
            PropBarcodeHriPosCombo.ItemsSource = ElementPropertyService.HriPositionOptions;
            PropLineOrientationCombo.ItemsSource = ElementPropertyService.LineOrientationOptions;
            PropShapeKindCombo.ItemsSource = ElementPropertyService.ShapeKindOptions;
            PropShapeDashStyleCombo.ItemsSource = ElementPropertyService.ShapeDashStyleOptions;
            PropShapeArcClosureCombo.ItemsSource = ElementPropertyService.ShapeArcClosureOptions;
            QuickFontSizeCombo.ItemsSource = new[] { "6", "7", "8", "9", "10", "11", "12", "14", "16", "18", "20", "24", "28", "36" };
            QuickStrokeThicknessCombo.ItemsSource = new[] { "0.2", "0.3", "0.5", "0.8", "1.0", "1.5", "2.0" };
            QuickDashStyleCombo.ItemsSource = ElementPropertyService.ShapeDashStyleOptions;
            InitializeShapePickerPopup();

            if (deferInitialPrinterQuery)
            {
                _isInitialPrinterDiscoveryPending = true;
                PrinterStatusText.Text = "正在后台检测本机打印机…";
                PrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139));
                Loaded += OnMainWindowLoadedStartBackgroundPrinterDiscovery;
            }
            else
            {
                LoadInstalledPrinters(updateStatus: false);
            }

            _suppressLivePreviewDuringStartup = true;
            try
            {
                LoadDefaultDemoTemplateInMemory(startupConfig);
                EnsureInitialTabRegistered();
                RefreshTemplateTabsBar();
                InitializeAiAssistant(startupConfig);
            }
            finally
            {
                _suppressLivePreviewDuringStartup = false;
            }

            SetDesignMode(true);
            UpdateWindowChromeLayoutState();
            ApplyWindowActiveVisualState(isActive: true);
            _lastObservedWindowState = WindowState;
            StateChanged += (_, _) =>
            {
                var previousState = _lastObservedWindowState;
                var currentState = WindowState;
                _lastObservedWindowState = currentState;

                if (currentState == WindowState.Minimized)
                {
                    return;
                }

                Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Loaded,
                    new Action(() =>
                    {
                        if (!_isDesignMode || WindowState == WindowState.Minimized)
                        {
                            return;
                        }

                        if (!_canvasZoomFactor.HasValue)
                        {
                            RefreshDesignerCanvasZoomLayout();
                        }
                        else if (previousState == WindowState.Maximized &&
                                 WindowState == WindowState.Normal &&
                                 TryGetDesignerViewportOuterSize(out var outerW, out var outerH) &&
                                 DoesFixedZoomCanvasExceedViewport(outerW, outerH))
                        {
                            ApplyCanvasZoom(null);
                        }
                    }));
            };
        }

        internal int PageSetupOpenAttemptCountForTest { get; private set; }
        internal int McpSettingsOpenAttemptCountForTest { get; private set; }
        internal int MigrationOpenAttemptCountForTest { get; private set; }
        internal int OpenTemplateDialogAttemptCountForTest { get; private set; }
        internal int DroppedTemplateOpenInvocationCountForTest { get; private set; }
        internal int SaveAsDialogAttemptCountForTest { get; private set; }
        internal int PreviewDialogAttemptCountForTest { get; private set; }
        internal int PrintTriggerAttemptCountForTest { get; private set; }

        internal void SyncWindowChromeStateForTest() => UpdateWindowChromeLayoutState();
        internal void ApplyWindowActiveVisualStateForTest(bool isActive) => ApplyWindowActiveVisualState(isActive);
        internal Func<int, uint, int>? SystemMetricForDpiProviderForTest { get; set; }
        internal void HandleDpiChangedForTest(DpiScale oldDpi, DpiScale newDpi) => OnDpiChanged(oldDpi, newDpi);

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            UpdateWindowChromeLayoutState(newDpi);
        }

        private int GetSystemMetricForDpiSafe(int nIndex, uint dpi)
        {
            if (SystemMetricForDpiProviderForTest != null)
            {
                return SystemMetricForDpiProviderForTest(nIndex, dpi);
            }

            if (dpi > 0)
            {
                try
                {
                    return GetSystemMetricsForDpi(nIndex, dpi);
                }
                catch (EntryPointNotFoundException)
                {
                    // Fallback for Windows versions predating GetSystemMetricsForDpi (Windows 10 1607).
                }
            }

            return GetSystemMetrics(nIndex);
        }

        internal static Thickness ComputeMaximizedContentCompensation(
            int cxSizeFramePx,
            int cySizeFramePx,
            int cxPaddedBorderPx,
            double dpiScaleX,
            double dpiScaleY,
            Thickness fallbackResizeBorderThickness)
            => ComputeMaximizedContentCompensation(
                cxSizeFramePx,
                cySizeFramePx,
                cxPaddedBorderPx,
                cxPaddedBorderPx,
                dpiScaleX,
                dpiScaleY,
                fallbackResizeBorderThickness);

        internal static Thickness ComputeMaximizedContentCompensation(
            int cxSizeFramePx,
            int cySizeFramePx,
            int horizontalPaddedBorderPx,
            int verticalPaddedBorderPx,
            double dpiScaleX,
            double dpiScaleY,
            Thickness fallbackResizeBorderThickness)
        {
            if (cxSizeFramePx <= 0 || cySizeFramePx <= 0 ||
                horizontalPaddedBorderPx < 0 || verticalPaddedBorderPx < 0 ||
                !double.IsFinite(dpiScaleX) || dpiScaleX <= 0 ||
                !double.IsFinite(dpiScaleY) || dpiScaleY <= 0)
            {
                return new Thickness(
                    Math.Max(0.0, fallbackResizeBorderThickness.Left),
                    Math.Max(0.0, fallbackResizeBorderThickness.Top),
                    Math.Max(0.0, fallbackResizeBorderThickness.Right),
                    Math.Max(0.0, fallbackResizeBorderThickness.Bottom));
            }

            var horizontalDip = (cxSizeFramePx + horizontalPaddedBorderPx) / dpiScaleX;
            var verticalDip = (cySizeFramePx + verticalPaddedBorderPx) / dpiScaleY;
            return new Thickness(horizontalDip, verticalDip, horizontalDip, verticalDip);
        }

        private Thickness ComputeCurrentMaximizedContentCompensation(DpiScale? explicitDpi = null)
        {
            var fallback = SystemParameters.WindowResizeBorderThickness;
            try
            {
                var dpi = explicitDpi ?? VisualTreeHelper.GetDpi(this);
                var dpiX = (uint)Math.Max(1, Math.Round(dpi.PixelsPerInchX));
                var dpiY = (uint)Math.Max(1, Math.Round(dpi.PixelsPerInchY));
                var cxSizeFrame = GetSystemMetricForDpiSafe(SM_CXSIZEFRAME, dpiX);
                var cySizeFrame = GetSystemMetricForDpiSafe(SM_CYSIZEFRAME, dpiY);
                var horizontalPaddedBorder = GetSystemMetricForDpiSafe(SM_CXPADDEDBORDER, dpiX);
                var verticalPaddedBorder = dpiY == dpiX
                    ? horizontalPaddedBorder
                    : GetSystemMetricForDpiSafe(SM_CXPADDEDBORDER, dpiY);
                return ComputeMaximizedContentCompensation(
                    cxSizeFrame,
                    cySizeFrame,
                    horizontalPaddedBorder,
                    verticalPaddedBorder,
                    dpi.DpiScaleX,
                    dpi.DpiScaleY,
                    fallback);
            }
            catch
            {
                return new Thickness(
                    Math.Max(0.0, fallback.Left),
                    Math.Max(0.0, fallback.Top),
                    Math.Max(0.0, fallback.Right),
                    Math.Max(0.0, fallback.Bottom));
            }
        }

        private void UpdateWindowChromeLayoutState(DpiScale? explicitDpi = null)
        {
            var isMaximized = WindowState == WindowState.Maximized;
            if (RootLayoutGrid != null)
            {
                RootLayoutGrid.Margin = isMaximized
                    ? ComputeCurrentMaximizedContentCompensation(explicitDpi)
                    : new Thickness(0);
            }

            if (MaximizeWindowIcon != null)
            {
                MaximizeWindowIcon.Visibility = isMaximized ? Visibility.Collapsed : Visibility.Visible;
            }

            if (RestoreWindowIcon != null)
            {
                RestoreWindowIcon.Visibility = isMaximized ? Visibility.Visible : Visibility.Collapsed;
            }

            if (MaximizeRestoreWindowBtn != null)
            {
                MaximizeRestoreWindowBtn.ToolTip = isMaximized ? "向下还原" : "最大化";
            }
        }

        private void ApplyWindowActiveVisualState(bool isActive)
        {
            if (MergedTitleBar != null)
            {
                MergedTitleBar.Background = new SolidColorBrush(
                    (Color)ColorConverter.ConvertFromString(isActive ? "#E5EAF0" : "#EDF1F6"));
            }

            if (MergedTitleText != null)
            {
                MergedTitleText.Foreground = new SolidColorBrush(
                    (Color)ColorConverter.ConvertFromString(isActive ? "#475569" : "#94A3B8"));
            }

            var captionBrush = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(isActive ? "#1E293B" : "#94A3B8"));
            if (MinimizeWindowBtn != null) MinimizeWindowBtn.Foreground = captionBrush;
            if (MaximizeRestoreWindowBtn != null) MaximizeRestoreWindowBtn.Foreground = captionBrush;
            if (CloseWindowBtn != null) CloseWindowBtn.Foreground = captionBrush;
        }

        private void OnWindowStateChanged(object? sender, EventArgs e)
        {
            if (FileMenuPopup != null)
            {
                FileMenuPopup.IsOpen = false;
            }
            UpdateWindowChromeLayoutState();
        }

        private void OnWindowActivated(object? sender, EventArgs e)
        {
            ApplyWindowActiveVisualState(isActive: true);
        }

        private void OnMinimizeWindowClick(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void OnMaximizeRestoreWindowClick(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            UpdateWindowChromeLayoutState();
        }

        private void OnCloseWindowClick(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private bool _isFileMenuOpen;
        private bool _isToolsMenuOpen;
        private bool _isHelpMenuOpen;

        internal bool IsFileMenuOpenForTest => _isFileMenuOpen || (FileMenuPopup != null && FileMenuPopup.IsOpen);
        internal bool IsToolsMenuOpenForTest => _isToolsMenuOpen || (ToolsMenuPopup != null && ToolsMenuPopup.IsOpen);
        internal bool IsHelpMenuOpenForTest => _isHelpMenuOpen || (HelpMenuPopup != null && HelpMenuPopup.IsOpen);
        internal Action<ShortcutGuideDialog, Window>? ShowShortcutGuideDialogOverride { get; set; }
        internal Action<string>? OpenLogsDirectoryOverride { get; set; }

        private void OnFileMenuButtonClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode)
            {
                CloseAllTitleBarMenuPopups();
                return;
            }

            var nextOpen = !(_isFileMenuOpen || (FileMenuPopup != null && FileMenuPopup.IsOpen));
            CloseToolsMenuPopup();
            CloseHelpMenuPopup();
            _isFileMenuOpen = nextOpen;
            if (FileMenuPopup != null)
            {
                FileMenuPopup.IsOpen = nextOpen;
            }
        }

        private void OnFileMenuPopupClosed(object? sender, EventArgs e)
        {
            _isFileMenuOpen = false;
        }

        private void OnFileMenuPopupPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && (_isFileMenuOpen || FileMenuPopup?.IsOpen == true))
            {
                CloseFileMenuPopup();
                FileMenuBtn?.Focus();
                e.Handled = true;
            }
        }

        private void CloseFileMenuPopup()
        {
            _isFileMenuOpen = false;
            if (FileMenuPopup != null)
            {
                FileMenuPopup.IsOpen = false;
            }
        }

        private void OnToolsMenuButtonClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode)
            {
                CloseAllTitleBarMenuPopups();
                return;
            }

            var nextOpen = !(_isToolsMenuOpen || (ToolsMenuPopup != null && ToolsMenuPopup.IsOpen));
            CloseFileMenuPopup();
            CloseHelpMenuPopup();
            _isToolsMenuOpen = nextOpen;
            if (ToolsMenuPopup != null)
            {
                ToolsMenuPopup.IsOpen = nextOpen;
            }
        }

        private void OnToolsMenuPopupClosed(object? sender, EventArgs e)
        {
            _isToolsMenuOpen = false;
        }

        private void OnToolsMenuPopupPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && (_isToolsMenuOpen || ToolsMenuPopup?.IsOpen == true))
            {
                CloseToolsMenuPopup();
                ToolsMenuBtn?.Focus();
                e.Handled = true;
            }
        }

        private void CloseToolsMenuPopup()
        {
            _isToolsMenuOpen = false;
            if (ToolsMenuPopup != null)
            {
                ToolsMenuPopup.IsOpen = false;
            }
        }

        private void OnHelpMenuButtonClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode)
            {
                CloseAllTitleBarMenuPopups();
                return;
            }

            var nextOpen = !(_isHelpMenuOpen || (HelpMenuPopup != null && HelpMenuPopup.IsOpen));
            CloseFileMenuPopup();
            CloseToolsMenuPopup();
            _isHelpMenuOpen = nextOpen;
            if (HelpMenuPopup != null)
            {
                HelpMenuPopup.IsOpen = nextOpen;
            }
        }

        private void OnHelpMenuPopupClosed(object? sender, EventArgs e)
        {
            _isHelpMenuOpen = false;
        }

        private void OnHelpMenuPopupPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && (_isHelpMenuOpen || HelpMenuPopup?.IsOpen == true))
            {
                CloseHelpMenuPopup();
                HelpMenuBtn?.Focus();
                e.Handled = true;
            }
        }

        private void CloseHelpMenuPopup()
        {
            _isHelpMenuOpen = false;
            if (HelpMenuPopup != null)
            {
                HelpMenuPopup.IsOpen = false;
            }
        }

        private void CloseAllTitleBarMenuPopups()
        {
            CloseFileMenuPopup();
            CloseToolsMenuPopup();
            CloseHelpMenuPopup();
        }

        private bool TryCloseOpenTitleBarMenuOnEscape()
        {
            if (_isFileMenuOpen || FileMenuPopup?.IsOpen == true)
            {
                CloseFileMenuPopup();
                FileMenuBtn?.Focus();
                return true;
            }

            if (_isToolsMenuOpen || ToolsMenuPopup?.IsOpen == true)
            {
                CloseToolsMenuPopup();
                ToolsMenuBtn?.Focus();
                return true;
            }

            if (_isHelpMenuOpen || HelpMenuPopup?.IsOpen == true)
            {
                CloseHelpMenuPopup();
                HelpMenuBtn?.Focus();
                return true;
            }

            return false;
        }

        private void OnFileMenuOpenTemplateClick(object sender, RoutedEventArgs e)
        {
            CloseFileMenuPopup();
            OnOpenTemplateClick(sender, e);
        }

        private void OnFileMenuNewTemplateClick(object sender, RoutedEventArgs e)
        {
            CloseFileMenuPopup();
            OnNewTemplateClick(sender, e);
        }

        private void OnFileMenuSaveTemplateClick(object sender, RoutedEventArgs e)
        {
            CloseFileMenuPopup();
            OnSaveTemplateClick(sender, e);
        }

        private void OnFileMenuSaveAsTemplateClick(object sender, RoutedEventArgs e)
        {
            CloseFileMenuPopup();
            OnSaveAsTemplateClick(sender, e);
        }

        private void OnToolsMenuMigrationWizardClick(object sender, RoutedEventArgs e)
        {
            CloseToolsMenuPopup();
            OnOpenMigrationWizardClick(sender, e);
        }

        private void OnToolsMenuMcpSettingsClick(object sender, RoutedEventArgs e)
        {
            CloseToolsMenuPopup();
            if (!_isDesignMode) return;
            OnOpenMcpSettingsClick(sender, e);
        }

        private void OnToolsMenuAiSettingsClick(object sender, RoutedEventArgs e)
        {
            CloseToolsMenuPopup();
            if (!_isDesignMode) return;
            OnOpenAiSettingsClick(sender, e);
        }

        private void OnToolsMenuRegisterShellAssocClick(object sender, RoutedEventArgs e)
        {
            CloseToolsMenuPopup();
            if (!_isDesignMode) return;
            var result = WindowsShellAssociationService.RegisterCurrentUser();
            StatusBarText.Text = result.Message;
            ShowNotification(
                result.Message,
                result.Succeeded ? "文件关联已更新" : "文件关联失败",
                result.Succeeded ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        private void OnToolsMenuUnregisterShellAssocClick(object sender, RoutedEventArgs e)
        {
            CloseToolsMenuPopup();
            if (!_isDesignMode) return;
            var result = WindowsShellAssociationService.UnregisterCurrentUser();
            StatusBarText.Text = result.Message;
            ShowNotification(
                result.Message,
                result.Succeeded ? "已取消文件关联" : "取消关联失败",
                result.Succeeded ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        private void OnHelpMenuShortcutGuideClick(object sender, RoutedEventArgs e)
        {
            CloseHelpMenuPopup();
            if (!_isDesignMode) return;
            if (ShowShortcutGuideDialogOverride != null)
            {
                var overrideDlg = new ShortcutGuideDialog();
                if (IsLoaded && IsVisible)
                {
                    overrideDlg.Owner = this;
                }
                ShowShortcutGuideDialogOverride(overrideDlg, this);
                return;
            }

            if (_suppressModalDialogs) return;
            var dlg = new ShortcutGuideDialog { Owner = this };
            dlg.ShowDialog();
        }

        private void OnHelpMenuOpenLogsFolderClick(object sender, RoutedEventArgs e)
        {
            CloseHelpMenuPopup();
            if (!_isDesignMode) return;

            var logsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LabelCraft",
                "logs");

            try
            {
                Directory.CreateDirectory(logsDir);
                if (OpenLogsDirectoryOverride != null)
                {
                    OpenLogsDirectoryOverride(logsDir);
                    StatusBarText.Text = "已打开本地诊断日志目录。";
                    return;
                }

                if (_suppressModalDialogs)
                {
                    StatusBarText.Text = "已准备本地诊断日志目录。";
                    return;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = logsDir,
                    UseShellExecute = true
                });
                StatusBarText.Text = "已打开本地诊断日志目录。";
            }
            catch
            {
                StatusBarText.Text = "打开诊断日志目录失败，请手动检查本地应用数据目录权限。";
                ShowNotification(
                    "无法打开本地诊断日志目录，请检查当前用户目录权限。",
                    "打开日志目录失败",
                    MessageBoxImage.Warning);
            }
        }

        private void OnHelpMenuAboutVersionClick(object sender, RoutedEventArgs e)
        {
            CloseHelpMenuPopup();
            if (!_isDesignMode) return;
            OnOpenAboutVersionClick(sender, e);
        }

        private void OnHelpMenuLanguageClick(object sender, RoutedEventArgs e)
        {
            CloseHelpMenuPopup();
            if (!_isDesignMode) return;
            OpenLanguageSelectionDialog();
        }

        internal void OpenLanguageSelectionDialog()
        {
            var dialog = new LanguageSelectionDialog(LocalizationService.CurrentLanguage, isFirstRun: false);
            if (IsVisible)
            {
                dialog.Owner = this;
            }

            if (ShowLanguageSelectionDialogOverride != null)
            {
                ShowLanguageSelectionDialogOverride(dialog, this);
                return;
            }

            if (dialog.ShowDialog() == true)
            {
                var applied = LocalizationService.ApplyLanguage(dialog.SelectedLanguage, persist: true, configService: _configService);
                StatusBarText.Text = LocalizationService.Format("Str.Lang.SwitchedStatus", Core.Localization.CoreLocalization.GetNativeLanguageName(applied));
            }
        }

        private void OnApplicationLanguageChanged(object? sender, string newLanguage)
        {
            if (_isWindowClosed) return;
            void Refresh()
            {
                UpdateWindowTitle();
                if (VersionStatusBtn != null)
                {
                    VersionStatusBtn.ToolTip = $"{_versionSnapshot.ProductName} {_versionSnapshot.ShortTag} — {LocalizationService.Get("Str.Main.VersionTip")}";
                }
                if (ModeBadgeText != null)
                {
                    ModeBadgeText.Text = _isDesignMode
                        ? LocalizationService.Get("Str.Main.ModeDesignBadge")
                        : LocalizationService.Get("Str.Main.ModeDailyBadge");
                }
                if (ToggleModeBtn != null)
                {
                    ToggleModeBtn.Content = _isDesignMode
                        ? LocalizationService.Get("Str.Main.ReturnDailyMode")
                        : LocalizationService.Get("Str.Main.EnterDesignMode");
                }
                UpdatePageSpecBadge();
                RefreshTemplateTabsBar();
                RefreshElementsTree();
                RefreshLayersPanel();
                RefreshDataSourcesList();
                InitializeShapePickerPopup();
                UpdateMcpStatusBadge(_mcpHostController.CurrentStatus);
                if (_latestBackgroundUpdateResult != null)
                {
                    ApplyBackgroundUpdateCheckResult(_latestBackgroundUpdateResult);
                }
                LocalizationService.RefreshAutoTranslateTextBlock(StatusBarText);
            }

            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
                return;
            }

            if (Dispatcher.CheckAccess())
            {
                Refresh();
            }
            else
            {
                Dispatcher.BeginInvoke((Action)Refresh);
            }
        }

        private void OnHelpMenuCheckUpdatesClick(object sender, RoutedEventArgs e)
        {
            CloseHelpMenuPopup();
            if (!_isDesignMode) return;
            OpenUpdateSettingsDialog();
        }

        private void OnUpdateBadgeClick(object sender, RoutedEventArgs e)
        {
            OpenUpdateSettingsDialog();
        }

        private void OnStatusPageSpecClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode) return;
            OnPageSetupClick(sender, e);
        }

        internal int OpenTabCountForTest => _openTabs.Count;
        internal bool CanUndoForTest => _undoRedo.CanUndo;
        internal int ActiveTabIndexForTest => _activeTabIndex;
        internal bool SwitchToTabForTest(int index) => SwitchToTab(index);
        internal bool CloseTabForTest(int index) => CloseTab(index);

        private void EnsureInitialTabRegistered()
        {
            if (_currentLoaded == null) return;
            if (_openTabs.Count == 0)
            {
                _openTabs.Add(new OpenTemplateTab
                {
                    Loaded = _currentLoaded,
                    FilePath = _currentFilePath,
                    LoadedDesignFingerprint = _loadedDesignFingerprint,
                    UndoRedo = _undoRedo,
                    SelectedElementId = _selectedElementId,
                    CanvasZoomFactor = _canvasZoomFactor,
                    IsInitialDefaultDemo = string.IsNullOrWhiteSpace(_currentFilePath)
                });
                _activeTabIndex = 0;
            }
        }

        private void SaveActiveTabState()
        {
            if (_activeTabIndex < 0 || _activeTabIndex >= _openTabs.Count || _currentLoaded == null) return;
            var tab = _openTabs[_activeTabIndex];
            tab.Loaded = _currentLoaded;
            tab.FilePath = _currentFilePath;
            tab.LoadedDesignFingerprint = _loadedDesignFingerprint;
            tab.UndoRedo = _undoRedo;
            tab.SelectedElementId = _selectedElementId;
            tab.CanvasZoomFactor = _canvasZoomFactor;
            if (_undoRedo.CanUndo)
            {
                tab.IsInitialDefaultDemo = false;
            }
        }

        private bool SwitchToTab(int index)
        {
            CancelPendingPlacement(updateStatus: false);
            if (index < 0 || index >= _openTabs.Count) return false;
            if (index == _activeTabIndex)
            {
                RefreshTemplateTabsBar();
                return true;
            }

            CancelActiveCanvasInteraction();
            CancelInlineTextEdit();
            SaveActiveTabState();

            var target = _openTabs[index];
            _activeTabIndex = index;
            _templateSessionVersion++;
            _currentLoaded = target.Loaded;
            _currentFilePath = target.FilePath;
            _loadedDesignFingerprint = target.LoadedDesignFingerprint;
            _undoRedo = target.UndoRedo;
            _selectedElementId = target.SelectedElementId;
            _canvasZoomFactor = target.CanvasZoomFactor;
            UpdateWindowTitle();

            BindLoadedTemplateToUi();
            RefreshDesignerCanvasZoomLayout();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            StatusBarText.Text = $"已切换模板：{target.DisplayTitle}";
            return true;
        }

        internal bool OpenTemplateInNewTabFromAi(
            LabelTemplate template,
            IReadOnlyDictionary<string, byte[]>? assets,
            bool activateTab = true)
        {
            if (!_isDesignMode || template == null) return false;
            CancelPendingPlacement(updateStatus: false);
            CancelActiveCanvasInteraction();
            CancelInlineTextEdit();
            SaveActiveTabState();

            var clonedTemplate = LabelCraft.Core.Editing.TemplateEditingHelper.CloneTemplate(template);
            clonedTemplate.TemplateId = Guid.NewGuid();
            if (string.IsNullOrWhiteSpace(clonedTemplate.Name))
            {
                _untitledTabCounter++;
                clonedTemplate.Name = $"AI 标签 {_untitledTabCounter}";
            }

            var loaded = new LoadedTemplate
            {
                Template = clonedTemplate
            };
            if (assets != null)
            {
                foreach (var kv in assets)
                {
                    if (kv.Value != null)
                    {
                        loaded.Assets[kv.Key] = (byte[])kv.Value.Clone();
                    }
                }
            }

            var newTab = new OpenTemplateTab
            {
                Loaded = loaded,
                FilePath = null,
                // Empty baseline fingerprint so the new AI-generated tab shows '*' unsaved indicator until user Ctrl+S saves.
                LoadedDesignFingerprint = string.Empty,
                UndoRedo = new UndoRedoManager(),
                SelectedElementId = null,
                CanvasZoomFactor = null,
                IsInitialDefaultDemo = false
            };

            _openTabs.Add(newTab);
            var newIndex = _openTabs.Count - 1;
            if (activateTab)
            {
                SwitchToTab(newIndex);
            }
            else
            {
                RefreshTemplateTabsBar();
            }

            return true;
        }

        private bool CloseTab(int index)
        {
            CancelPendingPlacement(updateStatus: false);
            if (index < 0 || index >= _openTabs.Count) return false;
            SaveActiveTabState();

            var tab = _openTabs[index];
            if (tab.IsDirty && !_suppressModalDialogs)
            {
                var confirm = MessageBox.Show(
                    this,
                    $"模板「{tab.DisplayTitle}」存在未保存的修改，确定要关闭该标签页吗？",
                    "关闭标签页",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (confirm != MessageBoxResult.Yes)
                {
                    return false;
                }
            }

            CancelActiveCanvasInteraction();
            CancelInlineTextEdit();

            _openTabs.RemoveAt(index);
            RemoveAiSessionForTab(tab.TabId);

            if (_openTabs.Count == 0)
            {
                _activeTabIndex = -1;
                _currentFilePath = null;
                _undoRedo = new UndoRedoManager();
                _canvasZoomFactor = null;
                LoadDefaultDemoTemplateInMemory();
                EnsureInitialTabRegistered();
                UpdateWindowTitle();
                RefreshDesignerCanvasZoomLayout();
                RefreshTemplateTabsBar();
                return true;
            }

            var nextIndex = Math.Min(index, _openTabs.Count - 1);
            _activeTabIndex = -1;
            return SwitchToTab(nextIndex);
        }

        private void RefreshTemplateTabsBar()
        {
            SaveActiveTabState();
            PopulateTabsPanel(TemplateTabsPanel);
            PopulateTabsPanel(DailyTemplateTabsPanel);
            SyncAiSessionToActiveTab();
            RefreshReferenceUnderlayUi();
            RefreshMeasurementRulerUi();
        }

        private void PopulateTabsPanel(StackPanel? panel)
        {
            if (panel == null) return;
            panel.Children.Clear();

            for (var i = 0; i < _openTabs.Count; i++)
            {
                var tabIndex = i;
                var tab = _openTabs[i];
                var isActive = i == _activeTabIndex;

                var tabBorder = new Border
                {
                    Background = new SolidColorBrush(isActive ? Color.FromRgb(255, 255, 255) : Color.FromRgb(237, 241, 246)),
                    BorderBrush = new SolidColorBrush(isActive ? Color.FromRgb(0, 102, 204) : Color.FromRgb(201, 210, 221)),
                    BorderThickness = isActive ? new Thickness(1, 2, 1, 0) : new Thickness(1, 1, 1, 0),
                    CornerRadius = new CornerRadius(6, 6, 0, 0),
                    Padding = new Thickness(10, 4, 6, 4),
                    Margin = new Thickness(0, 0, 4, 0),
                    Cursor = Cursors.Hand
                };

                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

                var titleText = new TextBlock
                {
                    Text = tab.IsDirty ? $"{tab.DisplayTitle} *" : tab.DisplayTitle,
                    FontSize = 11.5,
                    FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = new SolidColorBrush(isActive ? Color.FromRgb(15, 23, 42) : Color.FromRgb(71, 85, 105)),
                    VerticalAlignment = VerticalAlignment.Center,
                    MaxWidth = 180,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = string.IsNullOrWhiteSpace(tab.FilePath) ? tab.DisplayTitle : tab.FilePath
                };
                row.Children.Add(titleText);

                var closeBtn = new Button
                {
                    Content = "×",
                    Width = 18,
                    Height = 18,
                    Padding = new Thickness(0),
                    Margin = new Thickness(6, 0, 0, 0),
                    FontSize = 12,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                    ToolTip = "关闭标签页",
                    VerticalAlignment = VerticalAlignment.Center
                };
                closeBtn.Click += (s, args) =>
                {
                    args.Handled = true;
                    CloseTab(tabIndex);
                };
                row.Children.Add(closeBtn);

                tabBorder.Child = row;
                tabBorder.MouseLeftButtonDown += (s, args) =>
                {
                    SwitchToTab(tabIndex);
                    args.Handled = true;
                };

                panel.Children.Add(tabBorder);
            }
        }

        private static IEnumerable<string> GetSystemInstalledPrinters()
        {
            foreach (string printer in PrinterSettings.InstalledPrinters)
            {
                yield return printer;
            }
        }

        private void LoadInstalledPrinters(bool updateStatus = true)
        {
            _isInitialPrinterDiscoveryPending = false;
            Interlocked.Increment(ref _printerListDiscoveryVersion);
            Interlocked.Increment(ref _printerStatusQueryVersion);
            _isBindingTemplate = true;
            try
            {
                PrinterCombo.Items.Clear();
                foreach (var printer in _installedPrintersProvider())
                {
                    if (!string.IsNullOrWhiteSpace(printer))
                    {
                        PrinterCombo.Items.Add(printer);
                    }
                }
                if (PrinterCombo.Items.Count > 0)
                {
                    PrinterCombo.SelectedIndex = 0;
                }
                else
                {
                    PrinterCombo.SelectedIndex = -1;
                }
            }
            finally
            {
                _isBindingTemplate = false;
            }

            if (updateStatus)
            {
                UpdateSelectedPrinterStatusDisplay();
            }
        }

        private void OnMainWindowLoadedStartBackgroundPrinterDiscovery(object sender, RoutedEventArgs e)
        {
            Loaded -= OnMainWindowLoadedStartBackgroundPrinterDiscovery;
            StartBackgroundPrinterDiscoveryIfPending();
        }

        private void StartBackgroundPrinterDiscoveryIfPending()
        {
            if (!_isInitialPrinterDiscoveryPending || _isWindowClosed || _initialPrinterDiscoveryTask != null)
            {
                return;
            }

            var listVersion = Interlocked.Increment(ref _printerListDiscoveryVersion);
            _initialPrinterDiscoveryTask = RunBackgroundPrinterDiscoveryAsync(listVersion);
        }

        private async Task RunBackgroundPrinterDiscoveryAsync(long listVersion)
        {
            List<string> discovered;
            try
            {
                discovered = await Task.Run(() =>
                    (_installedPrintersProvider() ?? Array.Empty<string>())
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList()).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError("PrinterDiscovery", LabelCraftErrorCode.InternalError.ToString(), "后台枚举本机打印机失败。", ex);
                discovered = new List<string>();
            }

            if (_isWindowClosed || Volatile.Read(ref _printerListDiscoveryVersion) != listVersion)
            {
                return;
            }

            string? selectedPrinter = null;
            long statusVersion = 0;
            try
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isWindowClosed || Volatile.Read(ref _printerListDiscoveryVersion) != listVersion)
                    {
                        return;
                    }

                    _isInitialPrinterDiscoveryPending = false;
                    var tplKey = _currentLoaded?.Template?.TemplateId.ToString("N");
                    var remembered = !string.IsNullOrWhiteSpace(tplKey) ? TryGetRememberedPrinter(tplKey!) : null;

                    _isBindingTemplate = true;
                    try
                    {
                        PrinterCombo.Items.Clear();
                        foreach (var printer in discovered)
                        {
                            PrinterCombo.Items.Add(printer);
                        }

                        if (!string.IsNullOrWhiteSpace(remembered))
                        {
                            var matched = discovered.FirstOrDefault(p => string.Equals(p, remembered, StringComparison.OrdinalIgnoreCase));
                            if (matched != null)
                            {
                                PrinterCombo.SelectedItem = matched;
                                selectedPrinter = matched;
                            }
                            else
                            {
                                PrinterCombo.SelectedIndex = -1;
                                PrinterStatusText.Text = $"⚠ 上次使用的打印机「{remembered}」不可用，请重新选择本机打印机。";
                                PrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
                            }
                        }
                        else if (PrinterCombo.Items.Count > 0)
                        {
                            PrinterCombo.SelectedIndex = 0;
                            selectedPrinter = PrinterCombo.SelectedItem as string;
                        }
                        else
                        {
                            PrinterCombo.SelectedIndex = -1;
                            PrinterStatusText.Text = "⚠ 未检测到可用本机打印机，请先安装打印机驱动。";
                            PrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
                        }
                    }
                    finally
                    {
                        _isBindingTemplate = false;
                    }

                    if (!string.IsNullOrWhiteSpace(selectedPrinter))
                    {
                        statusVersion = Interlocked.Increment(ref _printerStatusQueryVersion);
                    }
                }).Task.ConfigureAwait(false);
            }
            catch
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(selectedPrinter) || _isWindowClosed || Volatile.Read(ref _printerStatusQueryVersion) != statusVersion)
            {
                return;
            }

            PrinterStatusInfo status;
            PrinterMediaInfo media;
            try
            {
                (status, media) = await Task.Run(() =>
                {
                    var s = _backend.QueryPrinterStatus(selectedPrinter!);
                    var m = _backend.QueryPrinterMedia(selectedPrinter!);
                    return (s, m);
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError("PrinterDiscovery", LabelCraftErrorCode.InternalError.ToString(), "后台查询打印机状态失败。", ex);
                status = new PrinterStatusInfo
                {
                    PrinterName = selectedPrinter!,
                    IsOnline = false,
                    HasError = true,
                    StatusText = "无法读取打印机状态"
                };
                media = new PrinterMediaInfo
                {
                    PrinterName = selectedPrinter!,
                    IsAvailable = false
                };
            }

            if (_isWindowClosed || Volatile.Read(ref _printerStatusQueryVersion) != statusVersion)
            {
                return;
            }

            try
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isWindowClosed ||
                        Volatile.Read(ref _printerStatusQueryVersion) != statusVersion ||
                        !string.Equals(PrinterCombo.SelectedItem as string, selectedPrinter, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    ApplyPrinterStatusDisplay(status, media);
                }).Task.ConfigureAwait(false);
            }
            catch
            {
                // Ignore dispatcher shutdown race when window closes during startup.
            }
        }

        private void LoadDefaultDemoTemplateInMemory(LocalAppConfig? preloadedConfig = null)
        {
            _templateSessionVersion++;
            _currentLoaded = new LoadedTemplate
            {
                Template = new LabelTemplate
                {
                    Name = "空白模板",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                    Fields = new List<TemplateField>(),
                    Elements = new List<LabelElement>()
                }
            };
            _loadedDesignFingerprint = null;
            BindLoadedTemplateToUi(preloadedConfig);
        }

        internal void LoadDemoSampleTemplateForTest()
        {
            _templateSessionVersion++;
            _currentLoaded = new LoadedTemplate
            {
                Template = new LabelTemplate
                {
                    Name = "测试示例模板",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                    Fields = new List<TemplateField>
                    {
                        new TemplateField { Id = "f_pn", DisplayName = "产品编号 (PN)", SourceType = FieldSourceType.ManualInput, SdkFieldName = "PN", IsRequired = true },
                        new TemplateField { Id = "f_sn", DisplayName = "流水号", SourceType = FieldSourceType.SerialNumber, SerialRule = new SerialRule { Prefix = "A-", DigitLength = 4, InitialStart = 1 } }
                    },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            XMm = 4, YMm = 4, WidthMm = 72, HeightMm = 10,
                            FontFamily = "Arial", FontSizePt = 10, IsBold = true,
                            Segments = new List<DataSegment> { DataSegment.Fixed("PN: "), DataSegment.Field("f_pn") }
                        },
                        new BarcodeElement
                        {
                            XMm = 4, YMm = 16, WidthMm = 72, HeightMm = 20,
                            Symbology = BarcodeSymbology.Code128,
                            Segments = new List<DataSegment> { DataSegment.Field("f_pn"), DataSegment.Fixed("-"), DataSegment.Field("f_sn") }
                        }
                    }
                }
            };
            _currentLoaded.RuntimeState.LastManualValues["f_pn"] = "P123-8801A";
            _loadedDesignFingerprint = null;
            if (_activeTabIndex >= 0 && _activeTabIndex < _openTabs.Count)
            {
                _openTabs[_activeTabIndex].Loaded = _currentLoaded;
                _openTabs[_activeTabIndex].LoadedDesignFingerprint = null;
            }
            BindLoadedTemplateToUi();
        }

        private void UpdatePageSpecBadge()
        {
            if (_currentLoaded == null || PageSpecText == null) return;
            var tpl = _currentLoaded.Template;
            var offsetPart = Math.Abs(tpl.CalibrationOffset.OffsetXMm) >= 0.0005 || Math.Abs(tpl.CalibrationOffset.OffsetYMm) >= 0.0005
                ? $" · 偏移 X:{tpl.CalibrationOffset.OffsetXMm:+0.##;-0.##;0} Y:{tpl.CalibrationOffset.OffsetYMm:+0.##;-0.##;0} mm"
                : string.Empty;
            var paperPart = tpl.Page.HasNonZeroMargins
                ? $" · 纸张 {tpl.Page.TotalPaperWidthMm:0.##}×{tpl.Page.TotalPaperHeightMm:0.##} mm"
                : $" · 整排 {tpl.Page.TotalRowWidthMm:0.##}×{tpl.Page.LabelHeightMm:0.##} mm";
            var rawSpec = $"{tpl.Page.LabelWidthMm:0.##}×{tpl.Page.LabelHeightMm:0.##} mm · {tpl.Page.Columns} 列 · 间距 {tpl.Page.ColumnGapMm:0.##} mm{paperPart}{offsetPart}";
            PageSpecText.Text = LocalizationService.TranslateRuntimeText(rawSpec);
        }

        private void BindLoadedTemplateToUi(LocalAppConfig? preloadedConfig = null)
        {
            CancelPendingPlacement(updateStatus: false);
            if (_currentLoaded == null) return;
            var tpl = _currentLoaded.Template;
            UpdatePageSpecBadge();

            if (!_isInitialPrinterDiscoveryPending)
            {
                // Restore remembered local printer if available (TC-UI-04, REQ-FILE-03)
                var templateKey = tpl.TemplateId.ToString("N");
                string? remembered = null;
                if (preloadedConfig != null)
                {
                    preloadedConfig.TemplatePrinterBindings.TryGetValue(templateKey, out remembered);
                }
                else
                {
                    remembered = TryGetRememberedPrinter(templateKey);
                }

                _isBindingTemplate = true;
                try
                {
                    if (!string.IsNullOrWhiteSpace(remembered))
                    {
                        var matchedRemembered = PrinterCombo.Items.Cast<object>()
                            .Select(item => item?.ToString())
                            .FirstOrDefault(p => string.Equals(p, remembered, StringComparison.OrdinalIgnoreCase));
                        if (matchedRemembered != null)
                        {
                            PrinterCombo.SelectedItem = matchedRemembered;
                            UpdateSelectedPrinterStatusDisplay();
                        }
                        else
                        {
                            // Do NOT silently fall back to another printer when the remembered printer is missing
                            PrinterCombo.SelectedIndex = -1;
                            PrinterStatusText.Text = $"⚠ 上次使用的打印机「{remembered}」不可用，请重新选择本机打印机。";
                            PrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
                        }
                    }
                    else
                    {
                        if (PrinterCombo.SelectedIndex < 0 && PrinterCombo.Items.Count > 0)
                        {
                            PrinterCombo.SelectedIndex = 0;
                        }
                        UpdateSelectedPrinterStatusDisplay();
                    }
                }
                finally
                {
                    _isBindingTemplate = false;
                }
            }

            // Build scanner-friendly manual input fields (Enter jumps to next box, TC-UI-03)
            ManualInputsPanel.Children.Clear();
            _manualInputBoxes.Clear();
            _orderedManualInputBoxes.Clear();

            foreach (var field in tpl.Fields.Where(f => f.SourceType == FieldSourceType.ManualInput))
            {
                var label = new TextBlock
                {
                    Text = field.DisplayName + (field.IsRequired ? " *" : "") + (field.FixedLength.HasValue ? $" (定长{field.FixedLength})" : ""),
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                    Margin = new Thickness(0, 4, 0, 2)
                };
                var hasLastVal = _currentLoaded.RuntimeState.LastManualValues.TryGetValue(field.Id, out var lastVal);
                var initialVal = hasLastVal ? (lastVal ?? string.Empty) : (field.DefaultValue ?? string.Empty);
                var box = new TextBox { Text = initialVal, Height = 28, Padding = new Thickness(4) };
                box.TextChanged += (_, _) => RefreshLivePreview();
                box.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter)
                    {
                        e.Handled = true;
                        HandleManualInputEnter(box);
                    }
                };
                ManualInputsPanel.Children.Add(label);
                ManualInputsPanel.Children.Add(box);
                _manualInputBoxes[field.Id] = box;
                _orderedManualInputBoxes.Add(box);
            }

            RefreshSerialDisplayFromRuntimeState();

            RefreshDataSourcesList(preloadedConfig);
            RefreshElementsTree();
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
        }

        internal void SetGlobalDataSourceStoreForTest(IGlobalDataSourceStore store, string? storePath = null)
        {
            _globalDataSourceStore = store ?? throw new ArgumentNullException(nameof(store));
            _globalDataSourceStorePath = string.IsNullOrWhiteSpace(storePath) ? null : storePath!.Trim();
            ReloadGlobalDataSources();
            RefreshDataSourcesList();
            RefreshLivePreview();
        }

        private void ReloadGlobalDataSources(LocalAppConfig? preloadedConfig = null)
        {
            try
            {
                var overridePath = !string.IsNullOrWhiteSpace(_globalDataSourceStorePath)
                    ? _globalDataSourceStorePath
                    : (preloadedConfig ?? _configService.Load()).GlobalDataSourceStorePath;
                _globalDataSourceDoc = _globalDataSourceStore.LoadAsync(overridePath).GetAwaiter().GetResult();
            }
            catch (LabelCraftException ex)
            {
                _globalDataSourceDoc = new GlobalDataSourceDocument();
                _logger.LogError("GlobalDataSources", ex.ErrorCode.ToString(), ex.Message);
            }
            catch (Exception ex)
            {
                _globalDataSourceDoc = new GlobalDataSourceDocument();
                _logger.LogError("GlobalDataSources", LabelCraftErrorCode.InternalError.ToString(), "加载全局数据源库失败。", ex);
            }
        }

        private void RefreshDataSourcesList(LocalAppConfig? preloadedConfig = null)
        {
            ReloadGlobalDataSources(preloadedConfig);
            _dataSourceListEntries.Clear();
            var displayItems = new List<DataSourceDisplayItem>();

            if (_currentLoaded != null)
            {
                var tpl = _currentLoaded.Template;
                var missingRefs = GlobalDataSourceResolver.FindMissingReferences(tpl, _globalDataSourceDoc);
                var seenMissing = new HashSet<string>(StringComparer.Ordinal);
                foreach (var miss in missingRefs)
                {
                    if (!seenMissing.Add(miss.GlobalDataSourceId)) continue;
                    _dataSourceListEntries.Add(new DataSourceListEntry(IsGlobal: true, IsMissing: true, miss.GlobalDataSourceId, miss.NameSnapshot));
                    displayItems.Add(new DataSourceDisplayItem(LocalizationService.TranslateRuntimeText($"⚠ [缺失全局] {miss.DisplayLabel}（双击修复）"), null));
                }

                foreach (var f in tpl.Fields)
                {
                    var refCount = FieldConfigurationService.GetFieldReferenceSummary(tpl, f.Id).TotalCount;
                    var refTag = refCount > 0 ? $" · 引用{refCount}" : string.Empty;
                    var label = f.SourceType switch
                    {
                        FieldSourceType.ManualInput =>
                            $"{f.DisplayName}{(f.IsRequired ? " [必填]" : "")}{(f.FixedLength.HasValue ? $" [定长{f.FixedLength}]" : "")}{(!string.IsNullOrWhiteSpace(f.SdkFieldName) && !string.Equals(f.SdkFieldName, f.DisplayName, StringComparison.OrdinalIgnoreCase) ? $" [SDK:{f.SdkFieldName}]" : "")}{refTag}",
                        FieldSourceType.CurrentDate => $"{f.DisplayName} [日期:{FieldConfigurationService.GetEffectiveDateTimeFormat(f.SourceType, f.DateTimeFormat)}]{refTag}",
                        FieldSourceType.CurrentTime => $"{f.DisplayName} [时间:{FieldConfigurationService.GetEffectiveDateTimeFormat(f.SourceType, f.DateTimeFormat)}]{refTag}",
                        FieldSourceType.SerialNumber => $"{f.DisplayName} [流水号]{refTag}",
                        _ => f.DisplayName
                    };
                    _dataSourceListEntries.Add(new DataSourceListEntry(IsGlobal: false, IsMissing: false, f.Id, f.DisplayName));
                    displayItems.Add(new DataSourceDisplayItem(LocalizationService.TranslateRuntimeText(label), f.Description));
                }
            }

            foreach (var g in _globalDataSourceDoc.DataSources)
            {
                var gRefCount = CountGlobalReferencesInCurrentTemplate(g.Id);
                var gRefTag = gRefCount > 0 ? $" · 引用{gRefCount}" : string.Empty;
                var gTypeTag = g.SourceType switch
                {
                    FieldSourceType.CurrentDate or FieldSourceType.CurrentTime => $" [日期:{FieldConfigurationService.GetEffectiveDateTimeFormat(g.SourceType, g.DateTimeFormat)}]",
                    FieldSourceType.SerialNumber => _globalDataSourceDoc.RuntimeState.SerialProgressMap.TryGetValue(g.Id, out var prog)
                        ? $" [流水号·{prog.LastUsedNumber}]"
                        : " [流水号]",
                    _ => string.Empty
                };
                _dataSourceListEntries.Add(new DataSourceListEntry(IsGlobal: true, IsMissing: false, g.Id, g.DisplayName));
                displayItems.Add(new DataSourceDisplayItem(LocalizationService.TranslateRuntimeText($"🌐 [全局] {g.DisplayName}{gTypeTag}{gRefTag}"), g.Description));
            }

            DataSourcesList.ItemsSource = displayItems.Count > 0 ? displayItems : null;
            UpdateLeftToolboxTabBadges();
        }

        private int CountGlobalReferencesInCurrentTemplate(string globalId)
        {
            if (_currentLoaded?.Template?.Elements == null || string.IsNullOrWhiteSpace(globalId)) return 0;
            var count = 0;
            foreach (var el in _currentLoaded.Template.Elements)
            {
                var segs = SegmentValueResolver.GetSegments(el);
                if (segs == null) continue;
                foreach (var seg in segs)
                {
                    if (seg != null && seg.IsGlobalDataSourceReference && string.Equals(seg.Value, globalId, StringComparison.Ordinal))
                    {
                        count++;
                    }
                }
            }
            return count;
        }

        private int GetCurrentBatchCopiesPerSerial()
        {
            return int.TryParse(CopiesPerSerialBox?.Text?.Trim(), out var parsed) && parsed > 0 ? parsed : 1;
        }

        private void RefreshSerialDisplayFromRuntimeState()
        {
            if (_currentLoaded == null) return;
            var batchCopies = GetCurrentBatchCopiesPerSerial();
            var display = DailyPrintWorkbenchService.BuildSerialDisplayState(
                _currentLoaded.Template,
                _currentLoaded.RuntimeState,
                _clock.Now,
                batchCopies);

            _isSyncingSerialDefaults = true;
            try
            {
                SerialProgressHint.Text = display.HintText;
                SerialStartBox.Text = display.DefaultStartText;
                SerialRuleConfirmedCheck.IsChecked = false;

                if (display.RequiresManualConfirmation)
                {
                    SerialRuleConfirmBanner.Visibility = Visibility.Visible;
                    SerialRuleConfirmText.Text = display.ConfirmationWarningText ?? "流水号规则已变更，打印前请人工核实本次起始号。";
                    SerialProgressHint.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
                }
                else
                {
                    SerialRuleConfirmBanner.Visibility = Visibility.Collapsed;
                    SerialProgressHint.Foreground = new SolidColorBrush(Color.FromRgb(0, 102, 204));
                }

                _additionalSerialStartBoxes.Clear();
                _manuallyEditedSerialFieldIds.Clear();
                _primarySerialFieldId = null;
                AdditionalSerialFieldsPanel.Children.Clear();

                var fields = display.Fields;
                if (fields != null && fields.Count > 0)
                {
                    _primarySerialFieldId = fields[0].FieldId;
                }

                if (fields != null && fields.Count > 1)
                {
                    SerialStartLabel.Text = $"本次起始号（{fields[0].DisplayName}）";
                    AdditionalSerialFieldsPanel.Visibility = Visibility.Visible;

                    for (int i = 1; i < fields.Count; i++)
                    {
                        var item = fields[i];
                        var rowBorder = new Border
                        {
                            Background = item.RequiresManualConfirmation
                                ? new SolidColorBrush(Color.FromRgb(255, 251, 235))
                                : new SolidColorBrush(Color.FromRgb(248, 250, 252)),
                            BorderBrush = item.RequiresManualConfirmation
                                ? new SolidColorBrush(Color.FromRgb(252, 211, 77))
                                : new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(5),
                            Padding = new Thickness(8, 6, 8, 6),
                            Margin = new Thickness(0, 0, 0, i < fields.Count - 1 ? 6 : 0)
                        };

                        var rowStack = new StackPanel();
                        var labelText = item.RequiresManualConfirmation
                            ? $"⚠ {item.DisplayName} 起始号（{item.ChangeReasonText ?? "规则已变更"} · 建议 {item.SuggestedStartText ?? "1"}）"
                            : $"{item.DisplayName} 起始号";
                        rowStack.Children.Add(new TextBlock
                        {
                            Text = labelText,
                            FontSize = 11,
                            Foreground = item.RequiresManualConfirmation
                                ? new SolidColorBrush(Color.FromRgb(146, 64, 14))
                                : new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                            FontWeight = item.RequiresManualConfirmation ? FontWeights.SemiBold : FontWeights.Normal,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 0, 0, 3)
                        });

                        var box = new TextBox
                        {
                            Text = item.DefaultStartText,
                            Height = 28,
                            ToolTip = item.HintText
                        };
                        box.TextChanged += OnPrintQuantityInputChanged;
                        _additionalSerialStartBoxes[item.FieldId] = box;

                        rowStack.Children.Add(box);
                        rowBorder.Child = rowStack;
                        AdditionalSerialFieldsPanel.Children.Add(rowBorder);
                    }
                }
                else
                {
                    SerialStartLabel.Text = "本次起始号";
                    AdditionalSerialFieldsPanel.Visibility = Visibility.Collapsed;
                }
            }
            finally
            {
                _isSyncingSerialDefaults = false;
            }
        }

        private void SyncSerialDefaultsForBatchCopiesChange()
        {
            if (_currentLoaded == null || _isSyncingSerialDefaults) return;
            var batchCopies = GetCurrentBatchCopiesPerSerial();
            var display = DailyPrintWorkbenchService.BuildSerialDisplayState(
                _currentLoaded.Template,
                _currentLoaded.RuntimeState,
                _clock.Now,
                batchCopies);

            _isSyncingSerialDefaults = true;
            try
            {
                SerialProgressHint.Text = display.HintText;
                var fields = display.Fields;
                if (fields == null || fields.Count == 0)
                {
                    return;
                }

                var first = fields[0];
                if (!first.RequiresManualConfirmation && !_manuallyEditedSerialFieldIds.Contains(first.FieldId))
                {
                    SerialStartBox.Text = first.DefaultStartText;
                }

                for (int i = 1; i < fields.Count; i++)
                {
                    var item = fields[i];
                    if (_additionalSerialStartBoxes.TryGetValue(item.FieldId, out var box))
                    {
                        box.ToolTip = item.HintText;
                        if (!item.RequiresManualConfirmation && !_manuallyEditedSerialFieldIds.Contains(item.FieldId))
                        {
                            box.Text = item.DefaultStartText;
                        }
                    }
                }
            }
            finally
            {
                _isSyncingSerialDefaults = false;
            }
        }

        private Dictionary<string, string>? CollectAdditionalSerialStartTexts()
        {
            if (_additionalSerialStartBoxes.Count == 0)
            {
                return null;
            }

            var result = new Dictionary<string, string>(_additionalSerialStartBoxes.Count, StringComparer.Ordinal);
            foreach (var kv in _additionalSerialStartBoxes)
            {
                result[kv.Key] = kv.Value.Text ?? string.Empty;
            }

            return result;
        }

        internal TextBox? GetSerialStartBox(string fieldId)
        {
            if (_additionalSerialStartBoxes.TryGetValue(fieldId, out var additionalBox))
            {
                return additionalBox;
            }

            var firstSerial = _currentLoaded?.Template.Fields.FirstOrDefault(f => f.SourceType == FieldSourceType.SerialNumber);
            if (firstSerial != null && string.Equals(firstSerial.Id, fieldId, StringComparison.Ordinal))
            {
                return SerialStartBox;
            }

            return null;
        }

        private void OnSerialRuleConfirmChanged(object sender, RoutedEventArgs e)
        {
            if (_isBindingTemplate) return;
            RefreshLivePreview();
        }

        internal TextBox? GetManualInputBox(string fieldId)
            => _manualInputBoxes.TryGetValue(fieldId, out var box) ? box : null;

        internal UIElement? HandleManualInputEnterForTest(TextBox currentBox)
            => HandleManualInputEnter(currentBox);

        private UIElement? HandleManualInputEnter(TextBox currentBox)
        {
            var idx = _orderedManualInputBoxes.IndexOf(currentBox);
            if (idx < 0) return null;

            if (idx + 1 < _orderedManualInputBoxes.Count)
            {
                var nextBox = _orderedManualInputBoxes[idx + 1];
                nextBox.Focus();
                nextBox.SelectAll();
                return nextBox;
            }

            // Last manual input box -> move focus to active quantity/start input without auto-submitting print
            var targetBox = ModeSerialRadio.IsChecked == true ? SerialStartBox : FixedQtyBox;
            targetBox.Focus();
            targetBox.SelectAll();
            return targetBox;
        }

        private int _elementsTreeScrollRequestId;
        private bool _isProgrammaticElementsTreeScroll;
        private double? _pendingProgrammaticElementsTreeOffset;

        private void OnElementsTreePreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            _pendingProgrammaticElementsTreeOffset = null;
            _elementsTreeScrollRequestId++;
        }

        private void OnElementsTreeScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (Math.Abs(e.VerticalChange) <= 0.001)
            {
                return;
            }

            if (_isProgrammaticElementsTreeScroll)
            {
                return;
            }

            if (_pendingProgrammaticElementsTreeOffset.HasValue &&
                Math.Abs(e.VerticalOffset - _pendingProgrammaticElementsTreeOffset.Value) <= 0.01)
            {
                _pendingProgrammaticElementsTreeOffset = null;
                return;
            }

            // Layout/ItemsSource reset can only clamp VerticalOffset downward (to 0 or ScrollableHeight)
            // when ExtentHeight/ViewportHeight changes; any other vertical change is a user/external scroll.
            var layoutChanged = Math.Abs(e.ExtentHeightChange) > 0.001 || Math.Abs(e.ViewportHeightChange) > 0.001;
            if (layoutChanged && e.VerticalChange < 0)
            {
                var sv = e.OriginalSource as ScrollViewer ?? FindVisualChild<ScrollViewer>(ElementsTreeList);
                var atTop = e.VerticalOffset <= 0.001;
                var atBottomClamp = sv != null && Math.Abs(e.VerticalOffset - sv.ScrollableHeight) <= 0.01;
                if (atTop || atBottomClamp)
                {
                    return;
                }
            }

            _pendingProgrammaticElementsTreeOffset = null;
            _elementsTreeScrollRequestId++;
        }

        private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T typed)
                {
                    return typed;
                }

                var nested = FindVisualChild<T>(child);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }

        private bool IsElementsTreeIndexVisible(int index)
        {
            if (ElementsTreeList == null || index < 0 || index >= ElementsTreeList.Items.Count)
            {
                return false;
            }

            var sv = FindVisualChild<ScrollViewer>(ElementsTreeList);
            if (sv == null || sv.ViewportHeight <= 0)
            {
                return false;
            }

            if (ElementsTreeList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container &&
                container.ActualHeight > 0)
            {
                var presenter = FindVisualChild<ScrollContentPresenter>(sv) as FrameworkElement ?? sv;
                if (presenter.ActualHeight > 0)
                {
                    var topLeft = container.TranslatePoint(new Point(0, 0), presenter);
                    var bottom = topLeft.Y + container.ActualHeight;
                    return topLeft.Y >= -0.5 && bottom <= presenter.ActualHeight + 0.5;
                }
            }

            return false;
        }

        private void TryScrollElementsTreeIndexIntoView(int index)
        {
            if (ElementsTreeList == null || index < 0 || index >= ElementsTreeList.Items.Count)
            {
                return;
            }

            if (IsElementsTreeIndexVisible(index))
            {
                return;
            }

            var sv = FindVisualChild<ScrollViewer>(ElementsTreeList);
            if (sv != null && sv.ViewportHeight > 0 && ScrollViewer.GetCanContentScroll(ElementsTreeList))
            {
                var visibleCount = Math.Max(1.0, Math.Floor(sv.ViewportHeight));
                if (index < sv.VerticalOffset)
                {
                    var targetOffset = Math.Clamp((double)index, 0.0, Math.Max(0.0, sv.ScrollableHeight));
                    _pendingProgrammaticElementsTreeOffset = targetOffset;
                    _isProgrammaticElementsTreeScroll = true;
                    try
                    {
                        sv.ScrollToVerticalOffset(targetOffset);
                    }
                    finally
                    {
                        _isProgrammaticElementsTreeScroll = false;
                    }
                    return;
                }

                if (index >= sv.VerticalOffset + visibleCount)
                {
                    var targetOffset = Math.Clamp(index - visibleCount + 1.0, 0.0, Math.Max(0.0, sv.ScrollableHeight));
                    _pendingProgrammaticElementsTreeOffset = targetOffset;
                    _isProgrammaticElementsTreeScroll = true;
                    try
                    {
                        sv.ScrollToVerticalOffset(targetOffset);
                    }
                    finally
                    {
                        _isProgrammaticElementsTreeScroll = false;
                    }
                    return;
                }
            }

            _pendingProgrammaticElementsTreeOffset = null;
            _isProgrammaticElementsTreeScroll = true;
            try
            {
                if (ElementsTreeList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container)
                {
                    container.BringIntoView();
                    return;
                }

                ElementsTreeList.ScrollIntoView(ElementsTreeList.Items[index]);
            }
            finally
            {
                _isProgrammaticElementsTreeScroll = false;
            }
        }

        private void EnsureElementsTreeItemVisible(int index, bool deferAfterLayout = false)
        {
            _pendingProgrammaticElementsTreeOffset = null;
            var requestId = ++_elementsTreeScrollRequestId;
            if (ElementsTreeList == null || index < 0 || index >= ElementsTreeList.Items.Count)
            {
                return;
            }

            if (!deferAfterLayout)
            {
                TryScrollElementsTreeIndexIntoView(index);
            }

            if (deferAfterLayout || !IsElementsTreeIndexVisible(index))
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
                {
                    if (requestId != _elementsTreeScrollRequestId) return;
                    if (ElementsTreeList == null || index < 0 || index >= ElementsTreeList.Items.Count) return;
                    TryScrollElementsTreeIndexIntoView(index);
                }));
            }
        }

        private void RefreshElementsTree(int? preferredIndex = null)
        {
            if (_currentLoaded == null) return;
            var elements = _currentLoaded.Template.Elements;
            var targetIndex = -1;

            _isSyncingSelection = true;
            try
            {
                ElementsTreeList.ItemsSource = null;
                ElementsTreeList.ItemsSource = elements
                    .Select(e => $"{LocalizationService.TranslateRuntimeText(FieldConfigurationService.DescribeElement(e, _currentLoaded.Template))}  ({e.XMm:0.#},{e.YMm:0.#})")
                    .ToList();

                if (preferredIndex.HasValue && preferredIndex.Value >= 0 && preferredIndex.Value < elements.Count)
                {
                    targetIndex = preferredIndex.Value;
                }
                else if (!string.IsNullOrEmpty(_selectedElementId))
                {
                    targetIndex = elements.FindIndex(e => string.Equals(e.Id, _selectedElementId, StringComparison.Ordinal));
                }

                ElementsTreeList.SelectedIndex = targetIndex;
                _selectedElementId = targetIndex >= 0 ? elements[targetIndex].Id : null;
            }
            finally
            {
                _isSyncingSelection = false;
            }

            SyncPropertyInspectorFromSelection();
            UpdateCanvasSelectionOverlay();
            UpdateUndoRedoButtonStates();
            UpdateArrangementButtonStates();
            RefreshLayersPanel();

            if (targetIndex >= 0)
            {
                EnsureElementsTreeItemVisible(targetIndex, deferAfterLayout: true);
            }
            else
            {
                _elementsTreeScrollRequestId++;
            }
        }

        private void SelectSingleElement(int index)
        {
            if (_currentLoaded == null) return;
            var elements = _currentLoaded.Template.Elements;
            var validIndex = (index >= 0 && index < elements.Count) ? index : -1;

            _isSyncingSelection = true;
            try
            {
                ElementsTreeList.SelectedItems.Clear();
                ElementsTreeList.SelectedIndex = validIndex;
                _selectedElementId = validIndex >= 0 ? elements[validIndex].Id : null;
            }
            finally
            {
                _isSyncingSelection = false;
            }

            SyncPropertyInspectorFromSelection();
            UpdateCanvasSelectionOverlay();
            UpdateUndoRedoButtonStates();
            UpdateArrangementButtonStates();
            RefreshLayersPanel();

            if (validIndex >= 0)
            {
                EnsureElementsTreeItemVisible(validIndex);
            }
            else
            {
                _elementsTreeScrollRequestId++;
            }
        }

        private void SyncPropertyInspectorFromSelection()
        {
            _isSyncingInspector = true;
            try
            {
                RefreshAiContextSummary();
                if (_currentLoaded == null || ElementsTreeList.SelectedIndex < 0 || ElementsTreeList.SelectedIndex >= _currentLoaded.Template.Elements.Count)
                {
                    PropXBox.Text = string.Empty;
                    PropYBox.Text = string.Empty;
                    PropWBox.Text = string.Empty;
                    PropHBox.Text = string.Empty;
                    PropRotationCombo.SelectedIndex = -1;
                    PropRotationPanel.Visibility = Visibility.Collapsed;
                    PropTextStylePanel.Visibility = Visibility.Collapsed;
                    PropBarcodeStylePanel.Visibility = Visibility.Collapsed;
                    PropImageStylePanel.Visibility = Visibility.Collapsed;
                    PropLineStylePanel.Visibility = Visibility.Collapsed;
                    PropRectStylePanel.Visibility = Visibility.Collapsed;
                    PropContentPanel.Visibility = Visibility.Collapsed;
                    SyncQuickFormatBarFromSelection(null);
                    return;
                }

                var tpl = _currentLoaded.Template;
                var el = tpl.Elements[ElementsTreeList.SelectedIndex];
                PropXBox.Text = FormatMmForInspector(el.XMm);
                PropYBox.Text = FormatMmForInspector(el.YMm);
                PropWBox.Text = FormatMmForInspector(el.WidthMm);
                PropHBox.Text = FormatMmForInspector(el.HeightMm);

                var supportsRotation = ElementPropertyService.SupportsRotation(el);
                PropRotationPanel.Visibility = supportsRotation ? Visibility.Visible : Visibility.Collapsed;
                PropRotationCombo.SelectedIndex = el.Rotation switch
                {
                    RotationDegrees.Deg90 => 1,
                    RotationDegrees.Deg180 => 2,
                    RotationDegrees.Deg270 => 3,
                    _ => 0
                };

                PropTextStylePanel.Visibility = Visibility.Collapsed;
                PropBarcodeStylePanel.Visibility = Visibility.Collapsed;
                PropImageStylePanel.Visibility = Visibility.Collapsed;
                PropLineStylePanel.Visibility = Visibility.Collapsed;
                PropRectStylePanel.Visibility = Visibility.Collapsed;

                switch (el)
                {
                    case TextElement textEl:
                    {
                        PropTextStylePanel.Visibility = Visibility.Visible;
                        var fontOpts = ElementPropertyService.BuildFontFamilyOptions(textEl.FontFamily, _fontChecker);
                        PropTextFontFamilyCombo.ItemsSource = fontOpts;
                        PropTextFontFamilyCombo.SelectedItem = fontOpts.FirstOrDefault(
                            f => string.Equals(f.FamilyName, textEl.FontFamily, StringComparison.OrdinalIgnoreCase))
                            ?? fontOpts.FirstOrDefault();
                        PropTextFontSizeBox.Text = textEl.FontSizePt.ToString("0.##", CultureInfo.InvariantCulture);
                        PropTextLineSpacingBox.Text = textEl.LineSpacing.ToString("0.##", CultureInfo.InvariantCulture);
                        PropTextBoldCheck.IsChecked = textEl.IsBold;
                        PropTextItalicCheck.IsChecked = textEl.IsItalic;
                        PropTextUnderlineCheck.IsChecked = textEl.IsUnderline;
                        PropTextStrikethroughCheck.IsChecked = textEl.IsStrikethrough;
                        PropTextInvertCheck.IsChecked = textEl.InvertColors;
                        PropTextAlignCombo.SelectedItem = ElementPropertyService.TextAlignmentOptions.FirstOrDefault(a => a.Value == textEl.Alignment)
                            ?? ElementPropertyService.TextAlignmentOptions[0];
                        PropTextVerticalAlignCombo.SelectedItem = ElementPropertyService.TextVerticalAlignmentOptions.FirstOrDefault(a => a.Value == textEl.VerticalAlignment)
                            ?? ElementPropertyService.TextVerticalAlignmentOptions[0];
                        PropTextAutoFitCombo.SelectedItem = ElementPropertyService.TextAutoFitModeOptions.FirstOrDefault(a => a.Value == textEl.AutoFitMode)
                            ?? ElementPropertyService.TextAutoFitModeOptions[0];
                        PropTextWordWrapCheck.IsChecked = textEl.WordWrap;
                        break;
                    }

                    case BarcodeElement bcEl:
                    {
                        PropBarcodeStylePanel.Visibility = Visibility.Visible;
                        PropBarcodeSymbologyCombo.SelectedItem = ElementPropertyService.SymbologyOptions.FirstOrDefault(s => s.Value == bcEl.Symbology)
                            ?? ElementPropertyService.SymbologyOptions[0];
                        PropBarcodeShowHriCheck.IsChecked = bcEl.ShowHumanReadableText;
                        PropBarcodeHriPosCombo.SelectedItem = ElementPropertyService.HriPositionOptions.FirstOrDefault(p => p.Value == bcEl.HriPosition)
                            ?? ElementPropertyService.HriPositionOptions[0];
                        PropBarcodeHriFontSizeBox.Text = bcEl.HriFontSizePt.ToString("0.##", CultureInfo.InvariantCulture);
                        var hriFontOpts = ElementPropertyService.BuildFontFamilyOptions(bcEl.HriFontFamily, _fontChecker);
                        PropBarcodeHriFontFamilyCombo.ItemsSource = hriFontOpts;
                        PropBarcodeHriFontFamilyCombo.SelectedItem = hriFontOpts.FirstOrDefault(
                            f => string.Equals(f.FamilyName, bcEl.HriFontFamily, StringComparison.OrdinalIgnoreCase))
                            ?? hriFontOpts.FirstOrDefault();
                        UpdateBarcodeHriControlsEnabled(bcEl.ShowHumanReadableText);
                        break;
                    }

                    case ImageElement imgEl:
                    {
                        PropImageStylePanel.Visibility = Visibility.Visible;
                        PropImageAssetNameText.Text = string.IsNullOrWhiteSpace(imgEl.AssetFileName)
                            ? "（未绑定图片资源）"
                            : imgEl.AssetFileName;
                        PropImageKeepAspectCheck.IsChecked = imgEl.KeepAspectRatio;
                        break;
                    }

                    case LineElement lineEl:
                    {
                        PropLineStylePanel.Visibility = Visibility.Visible;
                        var effOrient = lineEl.EffectiveOrientation;
                        PropLineOrientationCombo.SelectedItem = ElementPropertyService.LineOrientationOptions.FirstOrDefault(o => o.Value == effOrient)
                            ?? ElementPropertyService.LineOrientationOptions[0];
                        PropLineThicknessBox.Text = lineEl.StrokeThicknessMm.ToString("0.##", CultureInfo.InvariantCulture);
                        break;
                    }

                    case RectElement rectEl:
                    {
                        PropRectStylePanel.Visibility = Visibility.Visible;
                        PopulateInspectorShapeControls(rectEl);
                        break;
                    }
                }

                SyncQuickFormatBarFromSelection(el);

                var binding = FieldConfigurationService.InspectElementBinding(el);
                if (binding == null)
                {
                    PropContentPanel.Visibility = Visibility.Collapsed;
                    return;
                }

                PropContentPanel.Visibility = Visibility.Visible;
                var modes = new List<ContentModeOptionItem>
                {
                    new ContentModeOptionItem(ElementContentBindingMode.FixedText, "固定值"),
                    new ContentModeOptionItem(ElementContentBindingMode.FieldReference, "引用字段"),
                    new ContentModeOptionItem(ElementContentBindingMode.MultiSegmentPreserved, "多段有序组合")
                };

                PropContentModeCombo.ItemsSource = modes;
                PropContentModeCombo.DisplayMemberPath = nameof(ContentModeOptionItem.Label);
                PropContentModeCombo.SelectedItem = modes.First(m => m.Mode == binding.Mode);

                var fieldOptions = tpl.Fields.Select(f =>
                {
                    var kind = f.SourceType switch
                    {
                        FieldSourceType.ManualInput => "人工",
                        FieldSourceType.CurrentDate => "日期",
                        FieldSourceType.CurrentTime => "时间",
                        FieldSourceType.SerialNumber => "流水号",
                        _ => "字段"
                    };
                    return new FieldOptionItem(f.Id, $"[{kind}] {f.DisplayName}");
                }).ToList();

                PropFieldRefCombo.ItemsSource = fieldOptions;
                PropSegmentFieldCombo.ItemsSource = fieldOptions;
                PropFixedTextBox.Text = binding.FixedText;
                PropFieldRefCombo.SelectedItem = !string.IsNullOrEmpty(binding.FieldId)
                    ? fieldOptions.FirstOrDefault(o => string.Equals(o.FieldId, binding.FieldId, StringComparison.Ordinal))
                    : fieldOptions.FirstOrDefault();
                PropSegmentFieldCombo.SelectedItem = fieldOptions.FirstOrDefault();

                _workingSegments.Clear();
                var currentSegments = el switch
                {
                    TextElement t => t.Segments,
                    BarcodeElement b => b.Segments,
                    _ => null
                };
                if (currentSegments != null)
                {
                    _workingSegments.AddRange(FieldConfigurationService.CloneSegments(currentSegments));
                }
                RefreshWorkingSegmentsList();

                UpdateContentBindingModePanels(binding.Mode);
            }
            finally
            {
                _isSyncingInspector = false;
            }
        }

        private void UpdateContentBindingModePanels(ElementContentBindingMode mode)
        {
            PropFixedTextPanel.Visibility = mode == ElementContentBindingMode.FixedText ? Visibility.Visible : Visibility.Collapsed;
            PropFieldRefPanel.Visibility = mode == ElementContentBindingMode.FieldReference ? Visibility.Visible : Visibility.Collapsed;
            PropMultiSegmentPanel.Visibility = mode == ElementContentBindingMode.MultiSegmentPreserved ? Visibility.Visible : Visibility.Collapsed;
            PropMultiSegmentHintText.Visibility = mode == ElementContentBindingMode.MultiSegmentPreserved ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RefreshWorkingSegmentsList(int selectedIndex = -1)
        {
            if (_currentLoaded == null)
            {
                PropSegmentsList.ItemsSource = null;
                PropSegmentsPreviewText.Text = string.Empty;
                return;
            }

            var tpl = _currentLoaded.Template;
            PropSegmentsList.ItemsSource = null;
            PropSegmentsList.ItemsSource = _workingSegments
                .Select((seg, idx) => FieldConfigurationService.FormatSegmentDisplay(seg, idx, tpl))
                .ToList();

            if (selectedIndex >= 0 && selectedIndex < _workingSegments.Count)
            {
                PropSegmentsList.SelectedIndex = selectedIndex;
            }
            else if (_workingSegments.Count > 0)
            {
                PropSegmentsList.SelectedIndex = Math.Min(PropSegmentsList.SelectedIndex, _workingSegments.Count - 1);
            }

            if (_workingSegments.Count == 0)
            {
                PropSegmentsPreviewText.Text = "组合预览：（空，请至少添加 1 段）";
            }
            else
            {
                var parts = _workingSegments.Select(seg =>
                {
                    if (!seg.IsFieldReference) return seg.Value;
                    var f = tpl.Fields.FirstOrDefault(x => string.Equals(x.Id, seg.Value, StringComparison.Ordinal));
                    return f != null ? $"[{f.DisplayName}]" : $"[无效:{seg.Value}]";
                });
                PropSegmentsPreviewText.Text = $"组合预览：{string.Concat(parts)}";
            }
        }

        private void OnAddFixedSegmentClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            var text = PropNewFixedSegmentBox.Text ?? string.Empty;
            _workingSegments.Add(DataSegment.Fixed(text));
            PropNewFixedSegmentBox.Text = string.Empty;
            RefreshWorkingSegmentsList(_workingSegments.Count - 1);
            TryApplyInspectorLive();
        }

        private void OnAddFieldSegmentClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            if (PropSegmentFieldCombo.SelectedItem is not FieldOptionItem opt) return;
            _workingSegments.Add(DataSegment.Field(opt.FieldId));
            RefreshWorkingSegmentsList(_workingSegments.Count - 1);
            TryApplyInspectorLive();
        }

        private void OnRemoveSegmentClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            var idx = PropSegmentsList.SelectedIndex;
            if (idx < 0 || idx >= _workingSegments.Count) return;
            _workingSegments.RemoveAt(idx);
            RefreshWorkingSegmentsList(Math.Min(idx, _workingSegments.Count - 1));
            TryApplyInspectorLive();
        }

        private void OnMoveSegmentUpClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            var idx = PropSegmentsList.SelectedIndex;
            if (idx <= 0 || idx >= _workingSegments.Count) return;
            (_workingSegments[idx - 1], _workingSegments[idx]) = (_workingSegments[idx], _workingSegments[idx - 1]);
            RefreshWorkingSegmentsList(idx - 1);
            TryApplyInspectorLive();
        }

        private void OnMoveSegmentDownClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            var idx = PropSegmentsList.SelectedIndex;
            if (idx < 0 || idx >= _workingSegments.Count - 1) return;
            (_workingSegments[idx + 1], _workingSegments[idx]) = (_workingSegments[idx], _workingSegments[idx + 1]);
            RefreshWorkingSegmentsList(idx + 1);
            TryApplyInspectorLive();
        }

        private void UpdateBarcodeHriControlsEnabled(bool showHri)
        {
            PropBarcodeHriPosCombo.IsEnabled = showHri;
            PropBarcodeHriFontSizeBox.IsEnabled = showHri;
            PropBarcodeHriFontFamilyCombo.IsEnabled = showHri;
        }

        private void OnBarcodeShowHriChanged(object sender, RoutedEventArgs e)
        {
            if (_isSyncingInspector) return;
            UpdateBarcodeHriControlsEnabled(PropBarcodeShowHriCheck.IsChecked == true);
        }

        private void OnCancelElementPropsClick(object sender, RoutedEventArgs e)
        {
            SyncPropertyInspectorFromSelection();
            StatusBarText.Text = "已取消未保存的属性修改。";
        }

        private void OnPropContentModeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingInspector) return;
            if (PropContentModeCombo.SelectedItem is ContentModeOptionItem item)
            {
                UpdateContentBindingModePanels(item.Mode);
            }
        }

        internal static string FormatMmForInspector(double valueMm)
        {
            if (Math.Abs(valueMm) > 0 && Math.Abs(valueMm) < DesignerCanvasInteractionController.MinPositivePrecisionStepMm)
            {
                return valueMm.ToString("G", CultureInfo.InvariantCulture);
            }

            return valueMm.ToString("0.##", CultureInfo.InvariantCulture);
        }

        internal int MultiSelectionOverlayCountForTest => _multiSelectionBoxes.Count;

        private void ClearMultiSelectionBoxes()
        {
            foreach (var box in _multiSelectionBoxes)
            {
                DesignerSelectionOverlay.Children.Remove(box);
            }
            _multiSelectionBoxes.Clear();
        }

        private void UpdateCanvasSelectionOverlay()
        {
            ClearMultiSelectionBoxes();

            var selectedIndices = GetSelectedElementIndices();
            if (!_isDesignMode || _currentLoaded == null ||
                selectedIndices.Count == 0 ||
                DesignerCanvasImage.ActualWidth <= 0 ||
                DesignerCanvasImage.ActualHeight <= 0)
            {
                DesignerSelectionBox.Visibility = Visibility.Collapsed;
                DesignerCoordBadge.Visibility = Visibility.Collapsed;
                HideResizeHandles();
                UpdateDesignerRulerSelectionBars();
                RefreshMeasurementOverlays();
                return;
            }

            var primaryIndex = (ElementsTreeList.SelectedIndex >= 0 && selectedIndices.Contains(ElementsTreeList.SelectedIndex))
                ? ElementsTreeList.SelectedIndex
                : selectedIndices[0];
            var el = _currentLoaded.Template.Elements[primaryIndex];
            var surfaceSize = new CanvasSize(DesignerCanvasImage.ActualWidth, DesignerCanvasImage.ActualHeight);
            var rect = _canvasInteraction.GetElementVisualRectOnCanvas(el, _currentLoaded.Template, surfaceSize);

            var boxW = Math.Max(4, rect.Width);
            var boxH = Math.Max(4, rect.Height);
            Canvas.SetLeft(DesignerSelectionBox, rect.X);
            Canvas.SetTop(DesignerSelectionBox, rect.Y);
            DesignerSelectionBox.Width = boxW;
            DesignerSelectionBox.Height = boxH;
            DesignerSelectionBox.Visibility = Visibility.Visible;

            if (selectedIndices.Count == 1 && el is LineElement selectedLine)
            {
                DesignerSelectionBox.Visibility = Visibility.Collapsed;
                HideResizeHandles();
                var handleCenters = _canvasInteraction.GetResizeHandleCenters(selectedLine, _currentLoaded.Template, surfaceSize);
                if (handleCenters.TryGetValue(ResizeHandle.LineStart, out var startPt) &&
                    handleCenters.TryGetValue(ResizeHandle.LineEnd, out var endPt))
                {
                    SelectedLineHighlight.X1 = startPt.X;
                    SelectedLineHighlight.Y1 = startPt.Y;
                    SelectedLineHighlight.X2 = endPt.X;
                    SelectedLineHighlight.Y2 = endPt.Y;
                    SelectedLineHighlight.Visibility = Visibility.Visible;
                }
                PositionResizeHandle(ResizeHandleLineStart, handleCenters, ResizeHandle.LineStart);
                PositionResizeHandle(ResizeHandleLineEnd, handleCenters, ResizeHandle.LineEnd);
            }
            else if (selectedIndices.Count == 1)
            {
                SelectedLineHighlight.Visibility = Visibility.Collapsed;
                ResizeHandleLineStart.Visibility = Visibility.Collapsed;
                ResizeHandleLineEnd.Visibility = Visibility.Collapsed;
                var handleCenters = _canvasInteraction.GetResizeHandleCenters(el, _currentLoaded.Template, surfaceSize);
                PositionResizeHandle(ResizeHandleTopLeft, handleCenters, ResizeHandle.TopLeft);
                PositionResizeHandle(ResizeHandleTop, handleCenters, ResizeHandle.Top);
                PositionResizeHandle(ResizeHandleTopRight, handleCenters, ResizeHandle.TopRight);
                PositionResizeHandle(ResizeHandleRight, handleCenters, ResizeHandle.Right);
                PositionResizeHandle(ResizeHandleBottomRight, handleCenters, ResizeHandle.BottomRight);
                PositionResizeHandle(ResizeHandleBottom, handleCenters, ResizeHandle.Bottom);
                PositionResizeHandle(ResizeHandleBottomLeft, handleCenters, ResizeHandle.BottomLeft);
                PositionResizeHandle(ResizeHandleLeft, handleCenters, ResizeHandle.Left);
            }
            else
            {
                HideResizeHandles();
                foreach (var idx in selectedIndices)
                {
                    if (idx == primaryIndex) continue;
                    var secEl = _currentLoaded.Template.Elements[idx];
                    var secRect = _canvasInteraction.GetElementVisualRectOnCanvas(secEl, _currentLoaded.Template, surfaceSize);
                    var secBox = new Border
                    {
                        Width = Math.Max(4, secRect.Width),
                        Height = Math.Max(4, secRect.Height),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(0, 102, 204)),
                        BorderThickness = new Thickness(1.5),
                        Background = new SolidColorBrush(Color.FromArgb(20, 0, 102, 204)),
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(secBox, secRect.X);
                    Canvas.SetTop(secBox, secRect.Y);
                    DesignerSelectionOverlay.Children.Add(secBox);
                    _multiSelectionBoxes.Add(secBox);
                }
            }

            DesignerCoordBadgeText.Text = selectedIndices.Count > 1
                ? $"已多选 {selectedIndices.Count} 个元素"
                : (_canvasInteraction.IsResizing
                    ? $"X:{el.XMm:0.##} Y:{el.YMm:0.##} · {el.WidthMm:0.##}×{el.HeightMm:0.##} mm"
                    : $"X:{el.XMm:0.##} Y:{el.YMm:0.##} mm");
            var badgeTop = rect.Y >= 22 ? rect.Y - 22 : rect.Y + boxH + 4;
            var badgeLeft = double.IsFinite(rect.X) ? rect.X : 0;
            Canvas.SetLeft(DesignerCoordBadge, badgeLeft);
            Canvas.SetTop(DesignerCoordBadge, badgeTop);
            DesignerCoordBadge.Visibility = Visibility.Visible;
            UpdateSnapGuideLinesOverlay(surfaceSize);
            UpdateDesignerRulerSelectionBars();
            RefreshMeasurementOverlays();
        }

        private void UpdateSnapGuideLinesOverlay(CanvasSize surfaceSize)
        {
            if (SnapGuideVerticalLine == null || SnapGuideHorizontalLine == null) return;

            if (!_isDesignMode || _currentLoaded == null || !_canvasInteraction.IsDragging ||
                surfaceSize.Width <= 0 || surfaceSize.Height <= 0 ||
                _currentLoaded.Template.Page.LabelWidthMm <= 0 || _currentLoaded.Template.Page.LabelHeightMm <= 0)
            {
                SnapGuideVerticalLine.Visibility = Visibility.Collapsed;
                SnapGuideHorizontalLine.Visibility = Visibility.Collapsed;
                return;
            }

            if (_canvasInteraction.ActiveGuideVerticalXMm.HasValue)
            {
                var pt = _canvasInteraction.MmToCanvas(
                    new MmPoint(_canvasInteraction.ActiveGuideVerticalXMm.Value + _currentLoaded.Template.CalibrationOffset.OffsetXMm, 0),
                    surfaceSize,
                    _currentLoaded.Template.Page);
                SnapGuideVerticalLine.X1 = pt.X;
                SnapGuideVerticalLine.X2 = pt.X;
                SnapGuideVerticalLine.Y1 = 0;
                SnapGuideVerticalLine.Y2 = surfaceSize.Height;
                SnapGuideVerticalLine.Visibility = Visibility.Visible;
            }
            else
            {
                SnapGuideVerticalLine.Visibility = Visibility.Collapsed;
            }

            if (_canvasInteraction.ActiveGuideHorizontalYMm.HasValue)
            {
                var pt = _canvasInteraction.MmToCanvas(
                    new MmPoint(0, _canvasInteraction.ActiveGuideHorizontalYMm.Value + _currentLoaded.Template.CalibrationOffset.OffsetYMm),
                    surfaceSize,
                    _currentLoaded.Template.Page);
                SnapGuideHorizontalLine.X1 = 0;
                SnapGuideHorizontalLine.X2 = surfaceSize.Width;
                SnapGuideHorizontalLine.Y1 = pt.Y;
                SnapGuideHorizontalLine.Y2 = pt.Y;
                SnapGuideHorizontalLine.Visibility = Visibility.Visible;
            }
            else
            {
                SnapGuideHorizontalLine.Visibility = Visibility.Collapsed;
            }
        }

        private void OnCanvasAssistOptionChanged(object sender, RoutedEventArgs e)
        {
            if (ShowGridCheck == null || SnapGridCheck == null || SnapElementsCheck == null) return;
            _canvasInteraction.SnapOptions.ShowGrid = ShowGridCheck.IsChecked == true;
            _canvasInteraction.SnapOptions.SnapToGrid = SnapGridCheck.IsChecked == true;
            _canvasInteraction.SnapOptions.SnapToElements = SnapElementsCheck.IsChecked == true;
            RefreshDesignerGridOverlay();
        }

        private const double DipPerMm = 96.0 / 25.4;
        private const double MinCanvasZoom = CanvasMeasurementRulerService.MinCanvasZoom;
        private double? _canvasZoomFactor;
        private WindowState _lastObservedWindowState = WindowState.Normal;
        private int _canvasZoomLayoutDepth;
        private bool _isRefreshingLivePreview;
        private bool _pendingZoomDpiRefresh;

        internal double? CanvasZoomFactorForTest => _canvasZoomFactor;
        internal int LastPreviewRenderDpiForTest => _lastPreviewRenderDpi;
        internal int LivePreviewRenderCountForTest { get; private set; }
        internal int CanvasZoomLayoutPassCountForTest { get; private set; }
        internal int TopRulerTickCountForTest { get; private set; }
        internal double TopRulerMinorStepMmForTest { get; private set; }
        internal int LeftRulerTickCountForTest { get; private set; }
        internal double LeftRulerMinorStepMmForTest { get; private set; }

        internal void SetCanvasZoomForTest(double? zoomFactor) => ApplyCanvasZoom(zoomFactor);

        private double GetEffectiveCurrentZoomFactor()
        {
            if (_canvasZoomFactor.HasValue)
            {
                return _canvasZoomFactor.Value;
            }

            if (_currentLoaded?.Template?.Page != null &&
                _currentLoaded.Template.Page.LabelWidthMm > 0 &&
                DesignerCanvasImage != null)
            {
                var canvasWidth = (!double.IsNaN(DesignerCanvasImage.Width) && DesignerCanvasImage.Width > 0)
                    ? DesignerCanvasImage.Width
                    : DesignerCanvasImage.ActualWidth;
                if (canvasWidth > 0)
                {
                    return canvasWidth / (_currentLoaded.Template.Page.LabelWidthMm * DipPerMm);
                }
            }

            return 1.0;
        }

        private void ApplyCanvasZoom(double? zoomFactor)
        {
            if (!CanvasMeasurementRulerService.TryNormalizeZoomFactor(zoomFactor, out var normalized))
            {
                return;
            }

            _canvasZoomFactor = normalized;

            RefreshDesignerCanvasZoomLayout();
            if (_currentLoaded != null && ComputePreviewRenderDpi() != _lastPreviewRenderDpi)
            {
                RefreshLivePreview();
            }
        }

        internal static (double Width, double Height, double Scale) ComputeFitCanvasSize(
            double viewportWidth,
            double viewportHeight,
            double labelWidthMm,
            double labelHeightMm)
        {
            if (!double.IsFinite(viewportWidth) || !double.IsFinite(viewportHeight) ||
                !double.IsFinite(labelWidthMm) || !double.IsFinite(labelHeightMm) ||
                viewportWidth <= 1 || viewportHeight <= 1 || labelWidthMm <= 0 || labelHeightMm <= 0)
            {
                return (double.NaN, double.NaN, 1.0);
            }

            // Keep generous symmetric whitespace on left/right (~8%+ each side) and top/bottom (~7%+ each side)
            // while guaranteeing DesignerCanvasSurface Margin="24" (48 DIP total) never triggers scrollbar oscillation
            var horizPadding = Math.Max(96.0, viewportWidth * 0.16);
            var vertPadding = Math.Max(80.0, viewportHeight * 0.14);
            var maxInnerW = Math.Max(24.0, viewportWidth - 52.0);
            var maxInnerH = Math.Max(24.0, viewportHeight - 52.0);
            var availableW = Math.Min(maxInnerW, Math.Max(24.0, viewportWidth - horizPadding));
            var availableH = Math.Min(maxInnerH, Math.Max(24.0, viewportHeight - vertPadding));

            var baseW = labelWidthMm * DipPerMm;
            var baseH = labelHeightMm * DipPerMm;
            var fitScale = Math.Min(availableW / baseW, availableH / baseH);
            if (!double.IsFinite(fitScale) || fitScale <= 0)
            {
                return (double.NaN, double.NaN, 1.0);
            }
            fitScale = Math.Max(MinCanvasZoom, fitScale);

            return (Math.Round(baseW * fitScale, 1), Math.Round(baseH * fitScale, 1), fitScale);
        }

        private bool TryGetDesignerViewportOuterSize(out double outerW, out double outerH)
        {
            outerW = 0;
            outerH = 0;
            if (DesignerCanvasScrollViewer != null)
            {
                outerW = Math.Max(0, DesignerCanvasScrollViewer.ActualWidth
                    - DesignerCanvasScrollViewer.BorderThickness.Left
                    - DesignerCanvasScrollViewer.BorderThickness.Right
                    - DesignerCanvasScrollViewer.Padding.Left
                    - DesignerCanvasScrollViewer.Padding.Right);
                outerH = Math.Max(0, DesignerCanvasScrollViewer.ActualHeight
                    - DesignerCanvasScrollViewer.BorderThickness.Top
                    - DesignerCanvasScrollViewer.BorderThickness.Bottom
                    - DesignerCanvasScrollViewer.Padding.Top
                    - DesignerCanvasScrollViewer.Padding.Bottom);
            }
            if ((outerW <= 1 || outerH <= 1) && DesignerViewportGrid != null &&
                DesignerViewportGrid.ActualWidth > 28 && DesignerViewportGrid.ActualHeight > 24)
            {
                outerW = DesignerViewportGrid.ActualWidth - 26.0;
                outerH = DesignerViewportGrid.ActualHeight - 22.0;
            }
            return outerW > 1 && outerH > 1;
        }

        private bool DoesFixedZoomCanvasExceedViewport(double outerW, double outerH)
        {
            if (!_canvasZoomFactor.HasValue) return false;
            var page = _currentLoaded?.Template?.Page;
            if (page == null || page.LabelWidthMm <= 0 || page.LabelHeightMm <= 0) return false;
            if (!double.IsFinite(outerW) || !double.IsFinite(outerH) || outerW <= 1 || outerH <= 1) return false;

            var z = _canvasZoomFactor.Value;
            var targetW = page.LabelWidthMm * DipPerMm * z;
            var targetH = page.LabelHeightMm * DipPerMm * z;
            // DesignerCanvasSurface has Margin="24" (48 DIP total horizontally and vertically)
            const double canvasMarginTotal = 48.0;
            return targetW + canvasMarginTotal > outerW + 0.5 || targetH + canvasMarginTotal > outerH + 0.5;
        }

        private void RefreshDesignerCanvasZoomLayout()
        {
            CanvasZoomLayoutPassCountForTest++;
            if (DesignerCanvasImage == null || CanvasZoomPercentText == null) return;
            if (_canvasZoomLayoutDepth >= 2) return;

            _canvasZoomLayoutDepth++;
            try
            {
                var page = _currentLoaded?.Template?.Page;
                var hasValidPage = page != null && page.LabelWidthMm > 0 && page.LabelHeightMm > 0;

                if (_canvasZoomFactor.HasValue && hasValidPage)
                {
                    var z = _canvasZoomFactor.Value;
                    var targetW = page!.LabelWidthMm * DipPerMm * z;
                    var targetH = page.LabelHeightMm * DipPerMm * z;
                    DesignerCanvasImage.Width = targetW;
                    DesignerCanvasImage.Height = targetH;
                    LocalizationService.ClearLocalizedText(CanvasZoomPercentText);
                    CanvasZoomPercentText.Text = $"{Math.Round(z * 100):0}%";
                }
                else
                {
                    LocalizationService.SetLocalizedText(CanvasZoomPercentText, "Str.Main.ZoomFit");
                    var hasOuter = TryGetDesignerViewportOuterSize(out var outerW, out var outerH);

                    if (hasValidPage && hasOuter)
                    {
                        var (fitW, fitH, _) = ComputeFitCanvasSize(outerW, outerH, page!.LabelWidthMm, page.LabelHeightMm);
                        if ((fitW + 48.0 > outerW + 0.5 || fitH + 48.0 > outerH + 0.5) &&
                            DesignerCanvasScrollViewer != null &&
                            DesignerCanvasScrollViewer.ViewportWidth > 1 &&
                            DesignerCanvasScrollViewer.ViewportHeight > 1)
                        {
                            (fitW, fitH, _) = ComputeFitCanvasSize(
                                DesignerCanvasScrollViewer.ViewportWidth,
                                DesignerCanvasScrollViewer.ViewportHeight,
                                page.LabelWidthMm,
                                page.LabelHeightMm);
                        }

                        if (double.IsNaN(DesignerCanvasImage.Width) || Math.Abs(DesignerCanvasImage.Width - fitW) > 0.5)
                        {
                            DesignerCanvasImage.Width = fitW;
                        }
                        if (double.IsNaN(DesignerCanvasImage.Height) || Math.Abs(DesignerCanvasImage.Height - fitH) > 0.5)
                        {
                            DesignerCanvasImage.Height = fitH;
                        }
                        if (!_hasDesignCanvasOverflow && !_canvasInteraction.IsInteracting)
                        {
                            DesignerCanvasScrollViewer?.ScrollToHorizontalOffset(0);
                            DesignerCanvasScrollViewer?.ScrollToVerticalOffset(0);
                        }
                    }
                    else
                    {
                        DesignerCanvasImage.Width = double.NaN;
                        DesignerCanvasImage.Height = double.NaN;
                    }
                }

                UpdateDesignOverflowVisualLayout();
                UpdateCanvasSelectionOverlay();
                RefreshDesignerGridOverlay();
                RefreshDesignerRulers();

                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
                {
                    UpdateDesignOverflowVisualLayout();
                    UpdateCanvasSelectionOverlay();
                    RefreshDesignerGridOverlay();
                    RefreshDesignerRulers();
                }));

                if (_isDesignMode && !_isRefreshingLivePreview && _currentLoaded != null && !_pendingZoomDpiRefresh)
                {
                    _pendingZoomDpiRefresh = true;
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
                    {
                        _pendingZoomDpiRefresh = false;
                        if (_isDesignMode && !_isRefreshingLivePreview && _currentLoaded != null &&
                            ComputePreviewRenderDpi() != _lastPreviewRenderDpi)
                        {
                            RefreshLivePreview();
                        }
                    }));
                }
            }
            finally
            {
                _canvasZoomLayoutDepth--;
            }
        }

        private void OnZoomInClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode) return;
            var current = GetEffectiveCurrentZoomFactor();
            var next = CanvasMeasurementRulerService.ComputeZoomInTarget(current);
            ApplyCanvasZoom(next);
        }

        private void OnZoomOutClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode) return;
            var current = GetEffectiveCurrentZoomFactor();
            var next = CanvasMeasurementRulerService.ComputeZoomOutTarget(current);
            ApplyCanvasZoom(next);
        }

        private void OnZoom100Click(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode) return;
            ApplyCanvasZoom(1.0);
        }

        private void OnZoomFitClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode) return;
            ApplyCanvasZoom(null);
        }

        internal bool HandleDesignerCanvasMouseWheelForTest(int delta, ModifierKeys modifiers)
            => TryHandleDesignerCanvasZoomWheel(delta, modifiers);

        private bool TryHandleDesignerCanvasZoomWheel(int delta, ModifierKeys modifiers)
        {
            if (!_isDesignMode || modifiers != ModifierKeys.Control) return false;
            if (delta > 0)
            {
                OnZoomInClick(this, new RoutedEventArgs());
                return true;
            }
            if (delta < 0)
            {
                OnZoomOutClick(this, new RoutedEventArgs());
                return true;
            }
            return false;
        }

        private void OnDesignerCanvasPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (TryHandleDesignerCanvasZoomWheel(e.Delta, Keyboard.Modifiers))
            {
                e.Handled = true;
            }
        }

        private double _topRulerSpanWidth;
        private double _leftRulerSpanHeight;
        private double _topRulerOriginX;
        private double _leftRulerOriginY;

        internal double TopRulerSpanWidthForTest => _topRulerSpanWidth;
        internal double LeftRulerSpanHeightForTest => _leftRulerSpanHeight;
        internal double TopRulerOriginXForTest => _topRulerOriginX;
        internal double LeftRulerOriginYForTest => _leftRulerOriginY;

        private void OnDesignerCanvasScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (!_isDesignMode) return;
            if (!_canvasZoomFactor.HasValue &&
                (Math.Abs(e.ViewportWidthChange) > 0.5 || Math.Abs(e.ViewportHeightChange) > 0.5))
            {
                RefreshDesignerCanvasZoomLayout();
                return;
            }
            RefreshDesignerRulers();
        }

        private void OnDesignerRulerViewportChanged(object sender, SizeChangedEventArgs e)
        {
            if (!_isDesignMode || WindowState == WindowState.Minimized) return;
            if (!_canvasZoomFactor.HasValue)
            {
                RefreshDesignerCanvasZoomLayout();
                return;
            }

            var isViewportShrinking =
                e.PreviousSize.Width > 1 &&
                e.PreviousSize.Height > 1 &&
                (e.NewSize.Width < e.PreviousSize.Width - 0.5 || e.NewSize.Height < e.PreviousSize.Height - 0.5);

            if (isViewportShrinking &&
                TryGetDesignerViewportOuterSize(out var outerW, out var outerH) &&
                DoesFixedZoomCanvasExceedViewport(outerW, outerH))
            {
                ApplyCanvasZoom(null);
                return;
            }

            RefreshDesignerRulers();
        }

        private bool TryGetDesignerRulerMetrics(
            out double originX,
            out double originY,
            out double surfaceW,
            out double surfaceH,
            out double widthMm,
            out double heightMm)
        {
            originX = 0;
            originY = 0;
            surfaceW = 0;
            surfaceH = 0;
            widthMm = 0;
            heightMm = 0;

            if (!_isDesignMode || _currentLoaded?.Template?.Page == null ||
                DesignerTopRuler == null || DesignerLeftRuler == null || DesignerCanvasImage == null)
            {
                return false;
            }

            var page = _currentLoaded.Template.Page;
            widthMm = page.LabelWidthMm;
            heightMm = page.LabelHeightMm;
            surfaceW = (!double.IsNaN(DesignerCanvasImage.Width) && DesignerCanvasImage.Width > 0)
                ? DesignerCanvasImage.Width
                : DesignerCanvasImage.ActualWidth;
            surfaceH = (!double.IsNaN(DesignerCanvasImage.Height) && DesignerCanvasImage.Height > 0)
                ? DesignerCanvasImage.Height
                : DesignerCanvasImage.ActualHeight;
            if (widthMm <= 0 || heightMm <= 0 || surfaceW <= 0 || surfaceH <= 0)
            {
                return false;
            }

            try
            {
                if (DesignerCanvasImage.IsLoaded && DesignerTopRuler.IsLoaded && DesignerLeftRuler.IsLoaded)
                {
                    var topPt = DesignerCanvasImage.TranslatePoint(new Point(0, 0), DesignerTopRuler);
                    var leftPt = DesignerCanvasImage.TranslatePoint(new Point(0, 0), DesignerLeftRuler);
                    if (!double.IsNaN(topPt.X) && !double.IsInfinity(topPt.X))
                    {
                        originX = topPt.X;
                    }

                    if (!double.IsNaN(leftPt.Y) && !double.IsInfinity(leftPt.Y))
                    {
                        originY = leftPt.Y;
                    }
                }
            }
            catch (InvalidOperationException)
            {
                originX = 0;
                originY = 0;
            }

            return true;
        }

        private void RefreshDesignerRulers()
        {
            if (DesignerTopRuler == null || DesignerLeftRuler == null) return;

            DesignerTopRuler.Children.Clear();
            DesignerLeftRuler.Children.Clear();

            if (!TryGetDesignerRulerMetrics(out var originX, out var originY, out var surfaceW, out var surfaceH, out var widthMm, out var heightMm))
            {
                _topRulerSpanWidth = 0;
                _leftRulerSpanHeight = 0;
                _topRulerOriginX = 0;
                _leftRulerOriginY = 0;
                UpdateDesignerRulerSelectionBars();
                return;
            }

            _topRulerSpanWidth = surfaceW;
            _leftRulerSpanHeight = surfaceH;
            _topRulerOriginX = originX;
            _leftRulerOriginY = originY;

            var rulerW = DesignerTopRuler.ActualWidth > 0 ? DesignerTopRuler.ActualWidth : Math.Max(surfaceW + Math.Max(0, originX), surfaceW);
            var rulerH = DesignerLeftRuler.ActualHeight > 0 ? DesignerLeftRuler.ActualHeight : Math.Max(surfaceH + Math.Max(0, originY), surfaceH);

            var tickBrush = new SolidColorBrush(Color.FromRgb(100, 116, 139));
            var labelBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105));
            var edgeBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225));

            // Active white label span on top ruler (pinned to canvas top edge)
            var topSpanBand = new System.Windows.Shapes.Rectangle
            {
                Width = surfaceW,
                Height = 21,
                Fill = Brushes.White
            };
            Canvas.SetLeft(topSpanBand, originX);
            Canvas.SetTop(topSpanBand, 0);
            DesignerTopRuler.Children.Add(topSpanBand);

            DesignerTopRuler.Children.Add(new System.Windows.Shapes.Line
            {
                X1 = originX, X2 = originX, Y1 = 0, Y2 = 21,
                Stroke = edgeBrush, StrokeThickness = 1
            });
            DesignerTopRuler.Children.Add(new System.Windows.Shapes.Line
            {
                X1 = originX + surfaceW, X2 = originX + surfaceW, Y1 = 0, Y2 = 21,
                Stroke = edgeBrush, StrokeThickness = 1
            });

            var topTicks = CanvasMeasurementRulerService.ComputeVisibleRulerTicks(
                originX,
                surfaceW,
                widthMm,
                rulerW,
                overscanPx: 32.0);
            TopRulerTickCountForTest = topTicks.Ticks.Count;
            TopRulerMinorStepMmForTest = topTicks.MinorStepMm;
            var maxX = Math.Floor(widthMm);
            foreach (var tick in topTicks.Ticks)
            {
                var tickH = tick.IsMajor ? 9 : (tick.IsMid ? 6 : 3.5);
                DesignerTopRuler.Children.Add(new System.Windows.Shapes.Line
                {
                    X1 = tick.PixelPosition, X2 = tick.PixelPosition, Y1 = 21 - tickH, Y2 = 21,
                    Stroke = tickBrush, StrokeThickness = tick.IsMajor ? 1 : 0.7
                });

                if (tick.IsMajor && tick.Label != null)
                {
                    var lbl = new TextBlock
                    {
                        Text = tick.Label,
                        FontSize = 8.5,
                        Foreground = labelBrush
                    };
                    var leftPos = (Math.Abs(tick.Mm - maxX) < 1e-4 && surfaceW >= 40)
                        ? tick.PixelPosition - Math.Max(12, tick.Label.Length * 5.2) - 2
                        : tick.PixelPosition + 2;
                    Canvas.SetLeft(lbl, leftPos);
                    Canvas.SetTop(lbl, 1);
                    DesignerTopRuler.Children.Add(lbl);
                }
            }

            // Active white label span on left ruler (pinned to canvas left edge)
            var leftSpanBand = new System.Windows.Shapes.Rectangle
            {
                Width = 25,
                Height = surfaceH,
                Fill = Brushes.White
            };
            Canvas.SetLeft(leftSpanBand, 0);
            Canvas.SetTop(leftSpanBand, originY);
            DesignerLeftRuler.Children.Add(leftSpanBand);

            DesignerLeftRuler.Children.Add(new System.Windows.Shapes.Line
            {
                X1 = 0, X2 = 25, Y1 = originY, Y2 = originY,
                Stroke = edgeBrush, StrokeThickness = 1
            });
            DesignerLeftRuler.Children.Add(new System.Windows.Shapes.Line
            {
                X1 = 0, X2 = 25, Y1 = originY + surfaceH, Y2 = originY + surfaceH,
                Stroke = edgeBrush, StrokeThickness = 1
            });

            var leftTicks = CanvasMeasurementRulerService.ComputeVisibleRulerTicks(
                originY,
                surfaceH,
                heightMm,
                rulerH,
                overscanPx: 24.0);
            LeftRulerTickCountForTest = leftTicks.Ticks.Count;
            LeftRulerMinorStepMmForTest = leftTicks.MinorStepMm;
            var maxY = Math.Floor(heightMm);
            foreach (var tick in leftTicks.Ticks)
            {
                var tickW = tick.IsMajor ? 9 : (tick.IsMid ? 6 : 3.5);
                DesignerLeftRuler.Children.Add(new System.Windows.Shapes.Line
                {
                    X1 = 25 - tickW, X2 = 25, Y1 = tick.PixelPosition, Y2 = tick.PixelPosition,
                    Stroke = tickBrush, StrokeThickness = tick.IsMajor ? 1 : 0.7
                });

                if (tick.IsMajor && tick.Label != null)
                {
                    var lbl = new TextBlock
                    {
                        Text = tick.Label,
                        FontSize = 8.5,
                        Foreground = labelBrush
                    };
                    var topPos = (Math.Abs(tick.Mm - maxY) < 1e-4 && surfaceH >= 40) ? tick.PixelPosition - 11 : tick.PixelPosition + 1;
                    Canvas.SetLeft(lbl, 2);
                    Canvas.SetTop(lbl, topPos);
                    DesignerLeftRuler.Children.Add(lbl);
                }
            }

            UpdateDesignerRulerSelectionBars();
        }

        private void UpdateDesignerRulerSelectionBars()
        {
            if (DesignerTopRulerSelectionBar == null || DesignerLeftRulerSelectionBar == null) return;

            var selectedIndices = GetSelectedElementIndices();
            if (!_isDesignMode || _currentLoaded == null || selectedIndices.Count == 0 ||
                !TryGetDesignerRulerMetrics(out var originX, out var originY, out var surfaceW, out var surfaceH, out _, out _))
            {
                DesignerTopRulerSelectionBar.Visibility = Visibility.Collapsed;
                DesignerLeftRulerSelectionBar.Visibility = Visibility.Collapsed;
                return;
            }

            var surfaceSize = new CanvasSize(surfaceW, surfaceH);
            var minX = double.MaxValue;
            var maxX = double.MinValue;
            var minY = double.MaxValue;
            var maxY = double.MinValue;
            foreach (var idx in selectedIndices)
            {
                if (idx < 0 || idx >= _currentLoaded.Template.Elements.Count) continue;
                var rect = _canvasInteraction.GetElementVisualRectOnCanvas(_currentLoaded.Template.Elements[idx], _currentLoaded.Template, surfaceSize);
                minX = Math.Min(minX, rect.X);
                maxX = Math.Max(maxX, rect.X + rect.Width);
                minY = Math.Min(minY, rect.Y);
                maxY = Math.Max(maxY, rect.Y + rect.Height);
            }

            if (minX > maxX || minY > maxY)
            {
                DesignerTopRulerSelectionBar.Visibility = Visibility.Collapsed;
                DesignerLeftRulerSelectionBar.Visibility = Visibility.Collapsed;
                return;
            }

            Canvas.SetLeft(DesignerTopRulerSelectionBar, originX + minX);
            DesignerTopRulerSelectionBar.Width = Math.Max(2, maxX - minX);
            DesignerTopRulerSelectionBar.Visibility = Visibility.Visible;

            Canvas.SetTop(DesignerLeftRulerSelectionBar, originY + minY);
            DesignerLeftRulerSelectionBar.Height = Math.Max(2, maxY - minY);
            DesignerLeftRulerSelectionBar.Visibility = Visibility.Visible;
        }

        private void RefreshDesignerPageShapeGuide()
        {
            if (DesignerPageShapeGuideOverlay == null) return;
            DesignerPageShapeGuideOverlay.Children.Clear();
            if (!_isDesignMode || _currentLoaded == null)
            {
                DesignerPageShapeGuideOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            var page = _currentLoaded.Template.Page;
            if (page.LabelShape == LabelPageShape.Rectangle)
            {
                DesignerPageShapeGuideOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            var w = DesignerCanvasImage.ActualWidth;
            var h = DesignerCanvasImage.ActualHeight;
            if (w <= 0 || h <= 0 || page.LabelWidthMm <= 0 || page.LabelHeightMm <= 0)
            {
                DesignerPageShapeGuideOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            DesignerPageShapeGuideOverlay.Visibility = Visibility.Visible;
            var guideStroke = new SolidColorBrush(Color.FromArgb(165, 0, 102, 204));
            var dash = new DoubleCollection { 4, 3 };

            if (page.LabelShape == LabelPageShape.Ellipse)
            {
                var ellipse = new System.Windows.Shapes.Ellipse
                {
                    Width = w,
                    Height = h,
                    Stroke = guideStroke,
                    StrokeThickness = 1.2,
                    StrokeDashArray = dash,
                    Fill = Brushes.Transparent
                };
                Canvas.SetLeft(ellipse, 0);
                Canvas.SetTop(ellipse, 0);
                DesignerPageShapeGuideOverlay.Children.Add(ellipse);
            }
            else if (page.LabelShape == LabelPageShape.RoundedRectangle)
            {
                var rx = Math.Min(w / 2.0, (page.CornerRadiusMm / page.LabelWidthMm) * w);
                var ry = Math.Min(h / 2.0, (page.CornerRadiusMm / page.LabelHeightMm) * h);
                var rect = new System.Windows.Shapes.Rectangle
                {
                    Width = w,
                    Height = h,
                    RadiusX = Math.Max(0, rx),
                    RadiusY = Math.Max(0, ry),
                    Stroke = guideStroke,
                    StrokeThickness = 1.2,
                    StrokeDashArray = dash,
                    Fill = Brushes.Transparent
                };
                Canvas.SetLeft(rect, 0);
                Canvas.SetTop(rect, 0);
                DesignerPageShapeGuideOverlay.Children.Add(rect);
            }
        }

        private void RefreshDesignerGridOverlay()
        {
            RefreshReferenceUnderlayUi();
            RefreshDesignerPageShapeGuide();
            if (DesignerGridOverlay == null) return;

            var show = _isDesignMode && _currentLoaded != null && _canvasInteraction.SnapOptions.ShowGrid;
            DesignerGridOverlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            DesignerGridOverlay.Children.Clear();
            if (!show || _currentLoaded == null) return;

            var surfaceSize = new CanvasSize(DesignerCanvasImage.ActualWidth, DesignerCanvasImage.ActualHeight);
            var page = _currentLoaded.Template.Page;
            if (surfaceSize.Width <= 0 || surfaceSize.Height <= 0 || page.LabelWidthMm <= 0 || page.LabelHeightMm <= 0)
            {
                return;
            }

            var stepMm = Math.Max(0.5, _canvasInteraction.SnapOptions.GridStepMm);
            var brush = new SolidColorBrush(Color.FromArgb(45, 100, 116, 139));
            var maxLines = 200;
            var count = 0;
            for (var x = stepMm; x < page.LabelWidthMm && count < maxLines; x += stepMm, count++)
            {
                var px = (x / page.LabelWidthMm) * surfaceSize.Width;
                DesignerGridOverlay.Children.Add(new System.Windows.Shapes.Line
                {
                    X1 = px, X2 = px, Y1 = 0, Y2 = surfaceSize.Height,
                    Stroke = brush, StrokeThickness = 0.5
                });
            }

            count = 0;
            for (var y = stepMm; y < page.LabelHeightMm && count < maxLines; y += stepMm, count++)
            {
                var py = (y / page.LabelHeightMm) * surfaceSize.Height;
                DesignerGridOverlay.Children.Add(new System.Windows.Shapes.Line
                {
                    X1 = 0, X2 = surfaceSize.Width, Y1 = py, Y2 = py,
                    Stroke = brush, StrokeThickness = 0.5
                });
            }
        }

        private void HideResizeHandles()
        {
            ResizeHandleTopLeft.Visibility = Visibility.Collapsed;
            ResizeHandleTop.Visibility = Visibility.Collapsed;
            ResizeHandleTopRight.Visibility = Visibility.Collapsed;
            ResizeHandleRight.Visibility = Visibility.Collapsed;
            ResizeHandleBottomRight.Visibility = Visibility.Collapsed;
            ResizeHandleBottom.Visibility = Visibility.Collapsed;
            ResizeHandleBottomLeft.Visibility = Visibility.Collapsed;
            ResizeHandleLeft.Visibility = Visibility.Collapsed;
            SelectedLineHighlight.Visibility = Visibility.Collapsed;
            ResizeHandleLineStart.Visibility = Visibility.Collapsed;
            ResizeHandleLineEnd.Visibility = Visibility.Collapsed;
        }

        private static void PositionResizeHandle(
            Border handleBorder,
            IReadOnlyDictionary<ResizeHandle, CanvasPoint> centers,
            ResizeHandle handle)
        {
            if (centers.TryGetValue(handle, out var pt))
            {
                Canvas.SetLeft(handleBorder, pt.X - (handleBorder.Width / 2.0));
                Canvas.SetTop(handleBorder, pt.Y - (handleBorder.Height / 2.0));
                handleBorder.Visibility = Visibility.Visible;
            }
            else
            {
                handleBorder.Visibility = Visibility.Collapsed;
            }
        }

        private static Cursor GetCursorForResizeHandle(ResizeHandle handle) => handle switch
        {
            ResizeHandle.TopLeft or ResizeHandle.BottomRight => Cursors.SizeNWSE,
            ResizeHandle.TopRight or ResizeHandle.BottomLeft => Cursors.SizeNESW,
            ResizeHandle.Top or ResizeHandle.Bottom => Cursors.SizeNS,
            ResizeHandle.Left or ResizeHandle.Right => Cursors.SizeWE,
            ResizeHandle.LineStart or ResizeHandle.LineEnd => Cursors.Cross,
            _ => Cursors.Arrow
        };

        private void UpdateUndoRedoButtonStates()
        {
            UndoBtn.IsEnabled = _undoRedo.CanUndo;
            RedoBtn.IsEnabled = _undoRedo.CanRedo;
        }

        private Dictionary<string, string> CollectCurrentManualInputs()
        {
            var inputs = _manualInputBoxes.ToDictionary(kv => kv.Key, kv => kv.Value.Text ?? string.Empty, StringComparer.Ordinal);
            if (_isDesignMode && _currentLoaded != null)
            {
                // In Design Mode, preview and design test-print reflect configured variable DefaultValue (including empty "")
                // rather than stale hidden RuntimeState.LastManualValues in daily-print input boxes.
                foreach (var mf in _currentLoaded.Template.Fields.Where(f => f.SourceType == FieldSourceType.ManualInput && f.DefaultValue != null))
                {
                    inputs[mf.Id] = mf.DefaultValue!;
                }

                if (_globalDataSourceDoc?.DataSources != null)
                {
                    foreach (var gf in _globalDataSourceDoc.DataSources.Where(f => f.SourceType == FieldSourceType.ManualInput && f.DefaultValue != null))
                    {
                        inputs[gf.Id] = gf.DefaultValue!;
                    }
                }
            }

            return inputs;
        }

        private PrintExecutionPlan BuildCurrentPlan()
        {
            var inputs = CollectCurrentManualInputs();
            var isSerial = ModeSerialRadio.IsChecked == true;
            var plan = new PrintExecutionPlan
            {
                Mode = isSerial ? PrintMode.SerialIncrement : PrintMode.FixedContent,
                ResolvedManualInputs = inputs,
                FixedQuantity = int.TryParse(FixedQtyBox.Text, out var fq) ? fq : 0,
                SerialCount = int.TryParse(SerialCountBox.Text, out var sc) ? sc : 0,
                CopiesPerSerial = int.TryParse(CopiesPerSerialBox.Text, out var cs) ? cs : 0
            };

            if (_isDesignMode && _currentLoaded != null)
            {
                return DailyPrintWorkbenchService.BuildDesignerPreviewPlan(
                    _currentLoaded.Template,
                    _currentLoaded.RuntimeState,
                    _clock.Now,
                    inputs);
            }
            else if (isSerial && _currentLoaded != null)
            {
                var serialFields = _currentLoaded.Template.Fields
                    .Where(f => f.SourceType == FieldSourceType.SerialNumber)
                    .ToList();
                var additionalStarts = CollectAdditionalSerialStartTexts();
                var confirmed = SerialRuleConfirmedCheck.IsChecked == true;

                for (int i = 0; i < serialFields.Count; i++)
                {
                    var snField = serialFields[i];
                    string? rawText = null;
                    if (additionalStarts != null && additionalStarts.TryGetValue(snField.Id, out var perFieldText))
                    {
                        rawText = perFieldText;
                    }
                    else if (i == 0)
                    {
                        rawText = SerialStartBox.Text;
                    }

                    if (!long.TryParse((rawText ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var start))
                    {
                        continue;
                    }

                    var requiresConfirm = SerialRuleChangeEvaluator.RequiresManualConfirmation(snField, _currentLoaded.RuntimeState);
                    var isDefaultContinuation = false;
                    if (!requiresConfirm && snField.SerialRule != null)
                    {
                        _currentLoaded.RuntimeState.SerialProgressMap.TryGetValue(snField.Id, out var progress);
                        var defaultState = BatchDataExpander.ResolveDefaultSerialStart(
                            snField.SerialRule,
                            progress,
                            _clock.Now,
                            Math.Max(1, plan.CopiesPerSerial));
                        isDefaultContinuation = start == defaultState.StartNumber;
                    }

                    if (!isDefaultContinuation)
                    {
                        plan.ManualSerialStarts[snField.Id] = start;
                    }

                    if (confirmed && requiresConfirm)
                    {
                        var confirmation = SerialRuleChangeEvaluator.CreateConfirmation(snField, _currentLoaded.RuntimeState);
                        if (confirmation != null)
                        {
                            plan.SerialRuleConfirmations[snField.Id] = confirmation;
                        }
                    }
                }
            }

            return plan;
        }

        private int _lastPreviewRenderDpi = 300;

        private int ComputePreviewRenderDpi()
        {
            var page = _currentLoaded?.Template?.Page;
            if (page == null || page.LabelWidthMm <= 0 || page.LabelHeightMm <= 0)
            {
                return 300;
            }

            double screenScale = 1.0;
            try
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                screenScale = Math.Max(1.0, Math.Max(dpi.DpiScaleX, dpi.DpiScaleY));
            }
            catch
            {
                screenScale = 1.0;
            }

            var zoom = _isDesignMode ? Math.Max(1.0, GetEffectiveCurrentZoomFactor()) : 1.5;
            var desiredDpi = (int)Math.Round(300.0 * screenScale * Math.Min(2.0, zoom));
            desiredDpi = Math.Max(300, Math.Min(600, desiredDpi));

            // Keep preview bitmap within ~12M pixels for instant interactive rendering on very large labels
            const double maxPreviewPixels = 12_000_000.0;
            var wInches = page.LabelWidthMm / 25.4;
            var hInches = page.LabelHeightMm / 25.4;
            var areaSqIn = Math.Max(0.01, wInches * hInches);
            var maxSafeDpi = (int)Math.Floor(Math.Sqrt(maxPreviewPixels / areaSqIn));
            return Math.Max(150, Math.Min(desiredDpi, maxSafeDpi));
        }

        internal ExpandedLabelData? LastPreviewLabelDataForTest { get; private set; }

        private void RefreshLivePreview()
        {
            if (_currentLoaded == null || _suppressLivePreviewDuringStartup) return;
            _isRefreshingLivePreview = true;
            try
            {
                var plan = BuildCurrentPlan();
                plan.FixedQuantity = Math.Max(1, plan.FixedQuantity);
                plan.SerialCount = Math.Max(1, plan.SerialCount);
                plan.CopiesPerSerial = Math.Max(1, plan.CopiesPerSerial);
                plan.LenientElementResolution = true;

                var previewDpi = ComputePreviewRenderDpi();
                var projected = GlobalDataSourceResolver.Project(_currentLoaded.Template, _currentLoaded.RuntimeState, _globalDataSourceDoc);
                var effectiveTemplate = projected.EffectiveTemplate;
                var effectiveRuntime = projected.EffectiveRuntimeState;
                if (projected.MissingReferences.Count > 0)
                {
                    StatusBarText.Text = $"提示：模板引用了 {projected.MissingReferences.Count} 处本机缺失的全局数据源，可在左侧数据源面板双击修复或导入。";
                }

                var first = _expander.Expand(effectiveTemplate, effectiveRuntime, plan, _clock).First();
                LastPreviewLabelDataForTest = first;

                // 日常打印预览与标签裁剪基准图：严格按标签纸张尺寸裁切，绝不含画布外内容
                using var skBitmap = _renderer.RenderLabel(effectiveTemplate, first, _currentLoaded.Assets, new LabelCraft.Rendering.RenderOptions
                {
                    Dpi = previewDpi,
                    Mode = RenderMode.Preview,
                    IsDesignCanvasPreview = false,
                    ThrowOnMissingFont = false,
                    ThrowOnTextOverflow = false,
                    ThrowOnLowBarcodeClarity = false,
                    ThrowOnBarcodeDataInvalid = false
                });
                var croppedBmp = ConvertSkBitmapToBitmapImage(skBitmap);
                LivePreviewImage.Source = croppedBmp;

                if (_isDesignMode)
                {
                    using var designRender = _renderer.RenderDesignCanvas(effectiveTemplate, first, _currentLoaded.Assets, new LabelCraft.Rendering.RenderOptions
                    {
                        Dpi = previewDpi,
                        Mode = RenderMode.Preview,
                        IsDesignCanvasPreview = true,
                        ThrowOnMissingFont = false,
                        ThrowOnTextOverflow = false,
                        ThrowOnLowBarcodeClarity = false,
                        ThrowOnBarcodeDataInvalid = false
                    });
                    var designBmp = ConvertSkBitmapToBitmapImage(designRender.Bitmap);
                    _hasDesignCanvasOverflow = designRender.HasOverflow;
                    _designOverflowPadLeftRatio = designRender.LabelWidthPx > 0 ? (double)designRender.PadLeftPx / designRender.LabelWidthPx : 0;
                    _designOverflowPadTopRatio = designRender.LabelHeightPx > 0 ? (double)designRender.PadTopPx / designRender.LabelHeightPx : 0;
                    _designOverflowPadRightRatio = designRender.LabelWidthPx > 0 ? (double)designRender.PadRightPx / designRender.LabelWidthPx : 0;
                    _designOverflowPadBottomRatio = designRender.LabelHeightPx > 0 ? (double)designRender.PadBottomPx / designRender.LabelHeightPx : 0;

                    if (designRender.HasOverflow)
                    {
                        // DesignerCanvasImage 保持裁切后的标签尺寸占位与缩放基准（透明度置 0 防叠影），由不裁切扩展层完整显示画布内外内容
                        DesignerCanvasImage.Source = croppedBmp;
                        DesignerCanvasImage.Opacity = 0;
                        DesignerOverflowCanvasImage.Source = designBmp;
                        DesignerOverflowCanvasImage.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        DesignerOverflowCanvasImage.Source = null;
                        DesignerOverflowCanvasImage.Visibility = Visibility.Collapsed;
                        DesignerCanvasImage.Opacity = 1;
                        DesignerCanvasImage.Source = designBmp;
                    }
                }
                else
                {
                    _hasDesignCanvasOverflow = false;
                    _designOverflowPadLeftRatio = 0;
                    _designOverflowPadTopRatio = 0;
                    _designOverflowPadRightRatio = 0;
                    _designOverflowPadBottomRatio = 0;
                    DesignerOverflowCanvasImage.Source = null;
                    DesignerOverflowCanvasImage.Visibility = Visibility.Collapsed;
                    DesignerCanvasImage.Opacity = 1;
                    DesignerCanvasImage.Source = croppedBmp;
                }

                _lastPreviewRenderDpi = previewDpi;
                LivePreviewRenderCountForTest++;
                RefreshDesignerCanvasZoomLayout();
            }
            catch (LabelCraftException ex)
            {
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(ex.ErrorCode, ex.Message);
                StatusBarText.Text = $"预览提示：{safeMsg}";
            }
            catch (Exception ex)
            {
                _logger.LogError("DailyWorkbench", LabelCraftErrorCode.InternalError.ToString(), "实时预览渲染异常。", ex);
                StatusBarText.Text = "预览提示：实时预览渲染失败，请检查模板内容或查看本地诊断日志。";
            }
            finally
            {
                _isRefreshingLivePreview = false;
                RefreshMultiColumnLayoutSchematic();
            }
        }

        private static BitmapImage ConvertSkBitmapToBitmapImage(SKBitmap skBitmap)
        {
            using var img = SKImage.FromBitmap(skBitmap);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            using var ms = new MemoryStream(data.ToArray());
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }

        private void UpdateDesignOverflowVisualLayout()
        {
            if (DesignerCanvasSurface == null || DesignerOverflowCanvasImage == null || DesignerCanvasImage == null)
            {
                return;
            }

            var page = _currentLoaded?.Template?.Page;
            if (!_isDesignMode || !_hasDesignCanvasOverflow || page == null ||
                page.LabelWidthMm <= 0 || page.LabelHeightMm <= 0)
            {
                DesignerOverflowCanvasImage.Visibility = Visibility.Collapsed;
                if (!_canvasInteraction.IsInteracting)
                {
                    ApplyDesignerCanvasSurfaceMarginWithScrollCompensation(new Thickness(BaseDesignerCanvasSurfaceMarginDip));
                }
                return;
            }

            var surfaceW = (!double.IsNaN(DesignerCanvasImage.Width) && DesignerCanvasImage.Width > 0)
                ? DesignerCanvasImage.Width
                : DesignerCanvasImage.ActualWidth;
            var surfaceH = (!double.IsNaN(DesignerCanvasImage.Height) && DesignerCanvasImage.Height > 0)
                ? DesignerCanvasImage.Height
                : DesignerCanvasImage.ActualHeight;

            if (surfaceW <= 0 || surfaceH <= 0)
            {
                return;
            }

            var padLeftDip = surfaceW * _designOverflowPadLeftRatio;
            var padTopDip = surfaceH * _designOverflowPadTopRatio;
            var padRightDip = surfaceW * _designOverflowPadRightRatio;
            var padBottomDip = surfaceH * _designOverflowPadBottomRatio;

            Canvas.SetLeft(DesignerOverflowCanvasImage, -padLeftDip);
            Canvas.SetTop(DesignerOverflowCanvasImage, -padTopDip);
            DesignerOverflowCanvasImage.Width = surfaceW + padLeftDip + padRightDip;
            DesignerOverflowCanvasImage.Height = surfaceH + padTopDip + padBottomDip;
            DesignerOverflowCanvasImage.Visibility = Visibility.Visible;

            // T2.31 阻断-1 防护：拖拽/缩放交互期间冻结 DesignerCanvasSurface.Margin，防止改变白纸位置导致
            // GetPosition(DesignerCanvasImage) 出现坐标系正反馈漂移；待交互结束释放后再更新外边距并补偿滚动偏移。
            if (_canvasInteraction.IsInteracting)
            {
                return;
            }

            var targetMargin = new Thickness(
                BaseDesignerCanvasSurfaceMarginDip + Math.Ceiling(padLeftDip),
                BaseDesignerCanvasSurfaceMarginDip + Math.Ceiling(padTopDip),
                BaseDesignerCanvasSurfaceMarginDip + Math.Ceiling(padRightDip),
                BaseDesignerCanvasSurfaceMarginDip + Math.Ceiling(padBottomDip));

            ApplyDesignerCanvasSurfaceMarginWithScrollCompensation(targetMargin);
        }

        private void ApplyDesignerCanvasSurfaceMarginWithScrollCompensation(Thickness targetMargin)
        {
            var cur = DesignerCanvasSurface.Margin;
            var deltaLeft = targetMargin.Left - cur.Left;
            var deltaTop = targetMargin.Top - cur.Top;
            if (Math.Abs(deltaLeft) <= 0.5 &&
                Math.Abs(deltaTop) <= 0.5 &&
                Math.Abs(cur.Right - targetMargin.Right) <= 0.5 &&
                Math.Abs(cur.Bottom - targetMargin.Bottom) <= 0.5)
            {
                return;
            }

            var sv = DesignerCanvasScrollViewer;
            var compensateH = sv != null && sv.ScrollableWidth > 0.5 && Math.Abs(deltaLeft) > 0.5;
            var compensateV = sv != null && sv.ScrollableHeight > 0.5 && Math.Abs(deltaTop) > 0.5;
            var prevH = sv?.HorizontalOffset ?? 0;
            var prevV = sv?.VerticalOffset ?? 0;

            DesignerCanvasSurface.Margin = targetMargin;

            if (compensateH && sv != null)
            {
                sv.ScrollToHorizontalOffset(Math.Max(0, prevH + deltaLeft));
            }
            if (compensateV && sv != null)
            {
                sv.ScrollToVerticalOffset(Math.Max(0, prevV + deltaTop));
            }
        }

        internal MultiColumnLayoutPreviewResult? LastMultiColumnPreview { get; private set; }

        private void OnPrintQuantityInputChanged(object sender, TextChangedEventArgs e)
        {
            if (_isBindingTemplate || _isSyncingSerialDefaults || _currentLoaded == null) return;
            if (ReferenceEquals(sender, SerialStartBox) && _primarySerialFieldId != null)
            {
                _manuallyEditedSerialFieldIds.Add(_primarySerialFieldId);
            }
            else if (sender is TextBox editedBox)
            {
                foreach (var kv in _additionalSerialStartBoxes)
                {
                    if (ReferenceEquals(kv.Value, editedBox))
                    {
                        _manuallyEditedSerialFieldIds.Add(kv.Key);
                        break;
                    }
                }
            }
            if (ReferenceEquals(sender, CopiesPerSerialBox))
            {
                SyncSerialDefaultsForBatchCopiesChange();
            }
            RefreshMultiColumnLayoutSchematic();
        }

        private void RefreshMultiColumnLayoutSchematic()
        {
            if (MultiColumnLayoutCard == null || MultiColumnRowsPanel == null)
            {
                return;
            }

            if (_currentLoaded == null)
            {
                LastMultiColumnPreview = null;
                MultiColumnLayoutCard.Visibility = Visibility.Collapsed;
                MultiColumnRowsPanel.Children.Clear();
                return;
            }

            var inputs = CollectCurrentManualInputs();
            var preview = MultiColumnLayoutPreviewService.BuildPreview(
                _currentLoaded.Template,
                _currentLoaded.RuntimeState,
                ModeSerialRadio.IsChecked == true,
                inputs,
                FixedQtyBox.Text,
                SerialStartBox.Text,
                SerialCountBox.Text,
                CopiesPerSerialBox.Text,
                _clock,
                CollectAdditionalSerialStartTexts());

            LastMultiColumnPreview = preview;
            if (!preview.IsMultiColumn)
            {
                MultiColumnLayoutCard.Visibility = Visibility.Collapsed;
                MultiColumnRowsPanel.Children.Clear();
                return;
            }

            MultiColumnLayoutCard.Visibility = Visibility.Visible;
            MultiColumnHeaderText.Text = preview.HeaderText;
            MultiColumnRuleNoteText.Text = preview.RuleNoteText;
            MultiColumnRowsPanel.Children.Clear();

            var displayCols = preview.DisplayedColumns;
            for (var rIdx = 0; rIdx < preview.Rows.Count; rIdx++)
            {
                if (preview.HasOmittedMiddleRows && rIdx == preview.Rows.Count - 1)
                {
                    MultiColumnRowsPanel.Children.Add(new TextBlock
                    {
                        Text = $"⋮  （中间省略 {preview.TotalRows - preview.Rows.Count} 排）",
                        FontSize = 11,
                        Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                        Margin = new Thickness(42, 1, 0, 2)
                    });
                }

                var row = preview.Rows[rIdx];
                var rowDock = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var rowLabel = new TextBlock
                {
                    Text = $"排 {row.RowNumber}",
                    Width = 42,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                    VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(rowLabel, Dock.Left);
                rowDock.Children.Add(rowLabel);

                if (preview.HasOmittedTrailingColumns)
                {
                    var omittedCols = preview.Columns - displayCols;
                    var ellipsisBadge = new Border
                    {
                        Margin = new Thickness(6, 0, 0, 0),
                        Padding = new Thickness(6, 3, 6, 3),
                        CornerRadius = new CornerRadius(3),
                        BorderThickness = new Thickness(1),
                        Background = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = $"… +{omittedCols} 列",
                            FontSize = 10.5,
                            Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139))
                        }
                    };
                    DockPanel.SetDock(ellipsisBadge, Dock.Right);
                    rowDock.Children.Add(ellipsisBadge);
                }

                var slotPanel = new System.Windows.Controls.Primitives.UniformGrid
                {
                    Columns = displayCols,
                    Rows = 1
                };
                for (var c = 0; c < displayCols && c < row.Slots.Count; c++)
                {
                    var slot = row.Slots[c];
                    var slotBorder = new Border
                    {
                        Margin = new Thickness(c == 0 ? 0 : 4, 0, 0, 0),
                        Padding = new Thickness(6, 3, 6, 3),
                        CornerRadius = new CornerRadius(3),
                        BorderThickness = new Thickness(1),
                        Background = slot.IsBlank
                            ? new SolidColorBrush(Color.FromRgb(241, 245, 249))
                            : new SolidColorBrush(Color.FromRgb(239, 246, 255)),
                        BorderBrush = slot.IsBlank
                            ? new SolidColorBrush(Color.FromRgb(203, 213, 225))
                            : new SolidColorBrush(Color.FromRgb(147, 197, 253)),
                        Child = new TextBlock
                        {
                            Text = slot.LabelText,
                            FontSize = 11,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Foreground = slot.IsBlank
                                ? new SolidColorBrush(Color.FromRgb(148, 163, 184))
                                : new SolidColorBrush(Color.FromRgb(30, 64, 175)),
                            TextTrimming = TextTrimming.CharacterEllipsis
                        }
                    };
                    slotPanel.Children.Add(slotBorder);
                }

                rowDock.Children.Add(slotPanel);
                MultiColumnRowsPanel.Children.Add(rowDock);
            }
        }

        internal string ResolveDefaultTemplateDirectory()
        {
            var candidates = new List<string>();

            if (!string.IsNullOrWhiteSpace(_currentFilePath))
            {
                try
                {
                    var currentDir = Path.GetDirectoryName(_currentFilePath);
                    if (!string.IsNullOrWhiteSpace(currentDir))
                    {
                        candidates.Add(currentDir);
                    }
                }
                catch
                {
                    // Ignore malformed path
                }
            }

            if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory))
            {
                candidates.Add(Path.Combine(AppContext.BaseDirectory, "Templates"));
            }

            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (!string.IsNullOrWhiteSpace(docs))
            {
                candidates.Add(Path.Combine(docs, "LabelCraft", "Templates"));
            }

            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                candidates.Add(Path.Combine(userProfile, "LabelCraft", "Templates"));
            }

            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!string.IsNullOrWhiteSpace(desktop))
            {
                candidates.Add(Path.Combine(desktop, "LabelCraftTemplates"));
            }

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                candidates.Add(Path.Combine(localAppData, "LabelCraft", "Templates"));
            }

            foreach (var dir in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (TryEnsureWritableDirectory(dir))
                {
                    return dir;
                }
            }

            return Path.GetTempPath();
        }

        private static bool TryEnsureWritableDirectory(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            try
            {
                Directory.CreateDirectory(dir);
                var probePath = Path.Combine(dir, ".albl_write_probe_" + Guid.NewGuid().ToString("N") + ".tmp");
                using (File.Create(probePath)) { }
                File.Delete(probePath);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private async void OnOpenTemplateClick(object sender, RoutedEventArgs e)
        {
            OpenTemplateDialogAttemptCountForTest++;
            if (_suppressModalDialogs) return;

            var dlg = new OpenFileDialog
            {
                Filter = "LabelCraft 模板 (*.lcf;*.albl)|*.lcf;*.albl|LabelCraft 模板 (*.lcf)|*.lcf|旧版模板 (*.albl)|*.albl|所有文件 (*.*)|*.*",
                InitialDirectory = ResolveDefaultTemplateDirectory()
            };
            if (dlg.ShowDialog(this) != true) return;

            await OpenTemplateFileAsync(dlg.FileName);
        }

        internal LabelTemplate? CurrentTemplateForTest => _currentLoaded?.Template;

        internal void LoadTemplateForTest(LoadedTemplate loaded, string? filePath = null)
        {
            _currentLoaded = loaded ?? throw new ArgumentNullException(nameof(loaded));
            _currentFilePath = filePath;
            _loadedDesignFingerprint = DesignerTemplateSaveService.ComputeDesignFingerprint(loaded.Template, loaded.Assets);
            BindLoadedTemplateToUi();
        }

        private static string[]? TryExtractFileDropPaths(IDataObject? data)
        {
            if (data == null || !data.GetDataPresent(DataFormats.FileDrop))
            {
                return null;
            }

            return data.GetData(DataFormats.FileDrop) as string[];
        }

        internal DragDropEffects EvaluateWindowDragOverForTest(IEnumerable<string>? paths)
        {
            return TemplateFileDropService.HasTemplateFiles(paths)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        }

        private void OnWindowPreviewDragOver(object sender, DragEventArgs e)
        {
            var files = TryExtractFileDropPaths(e.Data);
            if (TemplateFileDropService.HasTemplateFiles(files))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private void OnWindowDragOver(object sender, DragEventArgs e)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        private async void OnWindowPreviewDrop(object sender, DragEventArgs e)
        {
            var files = TryExtractFileDropPaths(e.Data);
            if (!TemplateFileDropService.HasTemplateFiles(files))
            {
                return;
            }

            e.Handled = true;
            try
            {
                await OpenDroppedTemplateFilesAsync(files);
            }
            catch (Exception ex)
            {
                HandleGlobalUiException(ex);
            }
        }

        private void OnWindowDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
        }

        internal async System.Threading.Tasks.Task<int> OpenDroppedTemplateFilesAsync(IEnumerable<string>? rawPaths)
        {
            if (_isProcessingTemplateDrop)
            {
                return 0;
            }

            var templatePaths = TemplateFileDropService.ExtractTemplateFiles(rawPaths);
            if (templatePaths.Count == 0)
            {
                return 0;
            }

            _isProcessingTemplateDrop = true;
            DroppedTemplateOpenInvocationCountForTest++;
            var openedOrActivatedCount = 0;
            try
            {
                foreach (var filePath in templatePaths)
                {
                    EnsureInitialTabRegistered();
                    var existingIndex = _openTabs.FindIndex(t =>
                        TemplateFileDropService.PathsEqual(t.FilePath, filePath));
                    if (existingIndex >= 0)
                    {
                        if (SwitchToTab(existingIndex))
                        {
                            StatusBarText.Text = $"已切换模板：{_openTabs[existingIndex].DisplayTitle}";
                            openedOrActivatedCount++;
                        }
                        continue;
                    }

                    if (await OpenTemplateFileAsync(filePath))
                    {
                        openedOrActivatedCount++;
                    }
                }
            }
            finally
            {
                _isProcessingTemplateDrop = false;
            }

            return openedOrActivatedCount;
        }

        internal void ActivateAndBringToFront()
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            if (!IsVisible)
            {
                Show();
            }

            Activate();
            var previousTopmost = Topmost;
            Topmost = true;
            Topmost = previousTopmost;
            Focus();
        }

        internal void HandleInvalidSingleInstancePayload(string reason)
        {
            _logger.LogError("SingleInstance", LabelCraftErrorCode.InvalidArgument.ToString(), reason);
            StatusBarText.Text = "收到非法外部打开请求，已安全忽略。";
        }

        internal async System.Threading.Tasks.Task<int> OpenExternalTemplateFilesAsync(IEnumerable<string>? rawPaths)
        {
            if (rawPaths == null)
            {
                return 0;
            }

            var openedOrActivatedCount = 0;
            foreach (var rawPath in rawPaths)
            {
                if (!ShellCommandLineService.TryNormalizePath(rawPath, out var normalizedPath))
                {
                    _logger.LogError("ExternalOpen", LabelCraftErrorCode.InvalidArgument.ToString(), "外部传入模板路径格式非法。");
                    ShowNotification("无法打开目标文件：路径格式无效。", "打开失败", MessageBoxImage.Warning);
                    StatusBarText.Text = "外部打开失败：路径格式无效。";
                    continue;
                }

                if (!TemplateFileExtensions.IsSupportedTemplatePath(normalizedPath))
                {
                    _logger.LogError("ExternalOpen", LabelCraftErrorCode.InvalidArgument.ToString(), "外部传入文件扩展名非 .lcf 或 .albl。");
                    ShowNotification("仅支持直接打开 .lcf 或 .albl 模板文件。", "打开失败", MessageBoxImage.Warning);
                    StatusBarText.Text = "外部打开失败：仅支持 .lcf / .albl 模板文件。";
                    continue;
                }

                if (!File.Exists(normalizedPath))
                {
                    _logger.LogError("ExternalOpen", LabelCraftErrorCode.TemplateNotFound.ToString(), "外部传入模板文件不存在。");
                    var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(LabelCraftErrorCode.TemplateNotFound, null);
                    ShowNotification(safeMsg, "打开失败", MessageBoxImage.Warning);
                    StatusBarText.Text = $"打开失败（{LabelCraftErrorCode.TemplateNotFound}）：{safeMsg}";
                    continue;
                }

                EnsureInitialTabRegistered();
                var existingIndex = _openTabs.FindIndex(t =>
                    TemplateFileDropService.PathsEqual(t.FilePath, normalizedPath));
                if (existingIndex >= 0)
                {
                    if (SwitchToTab(existingIndex))
                    {
                        StatusBarText.Text = $"已切换模板：{_openTabs[existingIndex].DisplayTitle}";
                        openedOrActivatedCount++;
                    }
                    continue;
                }

                if (await OpenTemplateFileAsync(normalizedPath))
                {
                    openedOrActivatedCount++;
                }
            }

            return openedOrActivatedCount;
        }

        internal async System.Threading.Tasks.Task<bool> OpenTemplateFileAsync(string filePath)
        {
            var previousLoaded = _currentLoaded;
            var previousFilePath = _currentFilePath;
            var previousFingerprint = _loadedDesignFingerprint;
            var previousSessionVersion = _templateSessionVersion;
            var previousTitle = Title;
            var previousUndoRedo = _undoRedo;
            var previousCanvasZoomFactor = _canvasZoomFactor;
            var previousActiveTabIndex = _activeTabIndex;
            var previousTabsSnapshot = _openTabs
                .Select(t => (
                    Tab: t,
                    Loaded: t.Loaded,
                    FilePath: t.FilePath,
                    Fingerprint: t.LoadedDesignFingerprint,
                    UndoRedo: t.UndoRedo,
                    IsInitialDefaultDemo: t.IsInitialDefaultDemo))
                .ToList();
            var stateMutated = false;

            void RollbackMutatedState()
            {
                if (!stateMutated) return;
                _currentLoaded = previousLoaded;
                _currentFilePath = previousFilePath;
                _loadedDesignFingerprint = previousFingerprint;
                _templateSessionVersion = previousSessionVersion;
                _undoRedo = previousUndoRedo;
                _canvasZoomFactor = previousCanvasZoomFactor;
                Title = previousTitle;
                if (MergedTitleText != null) MergedTitleText.Text = previousTitle;

                _openTabs.Clear();
                foreach (var snap in previousTabsSnapshot)
                {
                    snap.Tab.Loaded = snap.Loaded;
                    snap.Tab.FilePath = snap.FilePath;
                    snap.Tab.LoadedDesignFingerprint = snap.Fingerprint;
                    snap.Tab.UndoRedo = snap.UndoRedo;
                    snap.Tab.IsInitialDefaultDemo = snap.IsInitialDefaultDemo;
                    _openTabs.Add(snap.Tab);
                }
                _activeTabIndex = previousActiveTabIndex;

                if (_currentLoaded != null)
                {
                    BindLoadedTemplateToUi();
                    RefreshDesignerCanvasZoomLayout();
                }
                RefreshTemplateTabsBar();
            }

            try
            {
                var loaded = await _repository.LoadAsync(filePath);
                if (loaded?.Template == null ||
                    loaded.Template.Page == null ||
                    loaded.Template.CalibrationOffset == null ||
                    loaded.Template.Fields == null ||
                    loaded.Template.Elements == null ||
                    loaded.RuntimeState == null ||
                    loaded.RuntimeState.LastManualValues == null ||
                    loaded.RuntimeState.SerialProgressMap == null)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.TemplateCorrupted,
                        "模板核心结构缺失或已损坏，无法打开。");
                }

                var newFingerprint = DesignerTemplateSaveService.ComputeDesignFingerprint(loaded.Template, loaded.Assets);
                CancelActiveCanvasInteraction();
                CancelInlineTextEdit();
                SaveActiveTabState();

                stateMutated = true;
                _templateSessionVersion++;
                _currentLoaded = loaded;
                _currentFilePath = filePath;
                _loadedDesignFingerprint = newFingerprint;
                _undoRedo = new UndoRedoManager();
                _canvasZoomFactor = null;
                UpdateWindowTitle();

                // Reuse existing tab if same file is already open; otherwise replace untouched initial demo tab or append a new tab
                var existingTabIndex = _openTabs.FindIndex(t =>
                    !string.IsNullOrWhiteSpace(t.FilePath) &&
                    string.Equals(t.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
                if (existingTabIndex >= 0)
                {
                    _openTabs[existingTabIndex].Loaded = loaded;
                    _openTabs[existingTabIndex].FilePath = filePath;
                    _openTabs[existingTabIndex].LoadedDesignFingerprint = newFingerprint;
                    _openTabs[existingTabIndex].UndoRedo = _undoRedo;
                    _openTabs[existingTabIndex].IsInitialDefaultDemo = false;
                    _activeTabIndex = existingTabIndex;
                }
                else if (_openTabs.Count == 1 && _openTabs[0].IsInitialDefaultDemo && !_openTabs[0].IsDirty)
                {
                    _openTabs[0].Loaded = loaded;
                    _openTabs[0].FilePath = filePath;
                    _openTabs[0].LoadedDesignFingerprint = newFingerprint;
                    _openTabs[0].UndoRedo = _undoRedo;
                    _openTabs[0].IsInitialDefaultDemo = false;
                    _activeTabIndex = 0;
                }
                else
                {
                    _openTabs.Add(new OpenTemplateTab
                    {
                        Loaded = loaded,
                        FilePath = filePath,
                        LoadedDesignFingerprint = newFingerprint,
                        UndoRedo = _undoRedo,
                        IsInitialDefaultDemo = false
                    });
                    _activeTabIndex = _openTabs.Count - 1;
                }

                BindLoadedTemplateToUi();
                RefreshDesignerCanvasZoomLayout();
                RefreshTemplateTabsBar();
                TryRecordRecentTemplate(filePath);
                _undoRedo.Clear();

                // TC-VAL-01: Detect missing local fonts immediately upon opening template
                var missingFonts = _fontChecker.FindMissingFonts(loaded.Template);
                if (missingFonts.Count > 0)
                {
                    var fontMsg = $"本机缺少模板所用字体：{string.Join(", ", missingFonts)}，安装缺失字体前将阻止打印。";
                    var fontIssue = new ValidationIssue
                    {
                        ErrorCode = LabelCraftErrorCode.FontMissing,
                        Message = fontMsg
                    };
                    LastValidationIssues = new[] { fontIssue };
                    LastValidationSummary = ValidationAlertService.BuildSummary(
                        LastValidationIssues,
                        loaded.Template,
                        null,
                        filePath);
                    LastNotificationMessage = fontMsg;
                    StatusBarText.Text = $"⚠ {fontMsg}";
                }
                else
                {
                    LastValidationIssues = Array.Empty<ValidationIssue>();
                    LastValidationSummary = null;
                    StatusBarText.Text = $"已打开模板：{Path.GetFileName(filePath)}";
                }

                return true;
            }
            catch (LabelCraftException ex)
            {
                RollbackMutatedState();

                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(ex.ErrorCode, ex.Message);
                ShowNotification(safeMsg, $"无法打开模板 ({ex.ErrorCode})", MessageBoxImage.Error);
                StatusBarText.Text = $"打开模板失败（{ex.ErrorCode}）：{safeMsg}";
                return false;
            }
            catch (Exception ex)
            {
                RollbackMutatedState();

                _logger.LogError("DailyWorkbench", LabelCraftErrorCode.InternalError.ToString(), "打开模板时发生未预期异常。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(LabelCraftErrorCode.InternalError, null);
                ShowNotification(safeMsg, $"无法打开模板 ({LabelCraftErrorCode.InternalError})", MessageBoxImage.Error);
                StatusBarText.Text = $"打开模板失败（{LabelCraftErrorCode.InternalError}）：{safeMsg}";
                return false;
            }
        }

        internal void CreateNewTemplateTabForTest() => OnNewTemplateClick(this, new RoutedEventArgs());

        private void OnNewTemplateClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode) return;
            CancelActiveCanvasInteraction();
            CancelInlineTextEdit();
            SaveActiveTabState();

            _untitledTabCounter++;
            _currentFilePath = null;
            _undoRedo = new UndoRedoManager();
            _canvasZoomFactor = null;
            LoadDefaultDemoTemplateInMemory();
            if (_currentLoaded != null)
            {
                _currentLoaded.Template.Name = $"新建模板 {_untitledTabCounter}";
            }

            _openTabs.Add(new OpenTemplateTab
            {
                Loaded = _currentLoaded!,
                FilePath = null,
                LoadedDesignFingerprint = _loadedDesignFingerprint,
                UndoRedo = _undoRedo,
                IsInitialDefaultDemo = false
            });
            _activeTabIndex = _openTabs.Count - 1;
            UpdateWindowTitle();
            RefreshDesignerCanvasZoomLayout();
            RefreshTemplateTabsBar();
            StatusBarText.Text = LocalizationService.TranslateRuntimeText($"已新建模板标签页：{_openTabs[_activeTabIndex].DisplayTitle}（未保存）。");
        }

        private async void OnSaveTemplateClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            if (string.IsNullOrWhiteSpace(_currentFilePath))
            {
                OnSaveAsTemplateClick(sender, e);
                return;
            }

            await SaveCurrentTemplateAsync();
        }

        internal System.Threading.Tasks.Task<bool> SaveCurrentTemplateForTestAsync(System.Threading.CancellationToken ct = default)
            => SaveCurrentTemplateAsync(ct);

        private async System.Threading.Tasks.Task<bool> SaveCurrentTemplateAsync(System.Threading.CancellationToken ct = default)
        {
            if (!_isDesignMode || _currentLoaded == null || string.IsNullOrWhiteSpace(_currentFilePath))
            {
                return false;
            }

            var targetPath = _currentFilePath;
            try
            {
                using var _ = await _lockProvider.AcquireAsync(targetPath, TimeSpan.FromSeconds(10), ct);
                var diskLoaded = await _repository.LoadAsync(targetPath, ct);
                var mergedPayload = DesignerTemplateSaveService.BuildMergedOverwritePayload(
                    _currentLoaded,
                    diskLoaded,
                    _loadedDesignFingerprint);

                var previewPng = TemplateThumbnailGenerator.TryGeneratePreviewPng(
                    mergedPayload,
                    _renderer,
                    _expander,
                    _clock,
                    _globalDataSourceDoc);
                await _repository.SaveTemplateAsync(targetPath, mergedPayload, previewPng: previewPng, ct: ct);

                _currentLoaded = mergedPayload;
                _loadedDesignFingerprint = DesignerTemplateSaveService.ComputeDesignFingerprint(
                    _currentLoaded.Template,
                    _currentLoaded.Assets);
                BindLoadedTemplateToUi();
                RefreshTemplateTabsBar();
                TryRecordRecentTemplate(targetPath);
                StatusBarText.Text = $"已覆盖保存：{Path.GetFileName(targetPath)}";
                return true;
            }
            catch (LabelCraftException ex)
            {
                _logger.LogError("DesignerSave", ex.ErrorCode.ToString(), "覆盖保存模板失败。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(ex.ErrorCode, ex.Message);
                ShowNotification(safeMsg, "保存失败", MessageBoxImage.Error);
                StatusBarText.Text = $"保存失败（{ex.ErrorCode}）：{safeMsg}";
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError("DesignerSave", LabelCraftErrorCode.InternalError.ToString(), "覆盖保存模板发生未预期异常。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(LabelCraftErrorCode.InternalError, null);
                ShowNotification(safeMsg, "保存失败", MessageBoxImage.Error);
                StatusBarText.Text = $"保存失败（{LabelCraftErrorCode.InternalError}）：{safeMsg}";
                return false;
            }
        }

        internal const string SaveAsFileDialogFilter =
            "LabelCraft 模板 (*.lcf;*.albl)|*.lcf;*.albl|" +
            "BarTender 文档 - 2016 R1 和更高版本 (*.btw)|*.btw|" +
            "BarTender 文档 - 10.1 和更高版本 (*.btw)|*.btw";

        internal IBarTenderBtwExporter? BarTenderBtwExporterForTest { get; set; }
        internal string? BarTenderSeedBtwPathForTest { get; set; }

        internal static bool TryResolveSaveAsBarTenderVersion(
            int filterIndex,
            string? selectedFileName,
            out BarTenderTargetVersion targetVersion)
        {
            if (filterIndex == 2)
            {
                targetVersion = BarTenderTargetVersion.Version2016R1;
                return true;
            }
            if (filterIndex == 3)
            {
                targetVersion = BarTenderTargetVersion.Version10_1;
                return true;
            }
            if (!string.IsNullOrWhiteSpace(selectedFileName) &&
                string.Equals(Path.GetExtension(selectedFileName.Trim()), ".btw", StringComparison.OrdinalIgnoreCase))
            {
                targetVersion = BarTenderTargetVersion.Version2016R1;
                return true;
            }

            targetVersion = BarTenderTargetVersion.Version2016R1;
            return false;
        }

        internal static string ResolveFinalBtwSaveAsPath(
            string dialogFileName,
            out bool requiresAdditionalOverwritePrompt)
        {
            var trimmed = (dialogFileName ?? string.Empty).Trim();
            if (string.Equals(Path.GetExtension(trimmed), ".btw", StringComparison.OrdinalIgnoreCase))
            {
                requiresAdditionalOverwritePrompt = false;
                return trimmed;
            }

            var rewritten = Path.ChangeExtension(trimmed, ".btw");
            requiresAdditionalOverwritePrompt =
                !string.Equals(rewritten, trimmed, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(rewritten);
            return rewritten;
        }

        private async void OnSaveAsTemplateClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            SaveAsDialogAttemptCountForTest++;
            if (_suppressModalDialogs) return;

            var defaultDir = ResolveDefaultTemplateDirectory();
            var rawName = string.IsNullOrWhiteSpace(_currentLoaded.Template.Name) ? "template" : _currentLoaded.Template.Name.Trim();
            foreach (var invalid in Path.GetInvalidFileNameChars())
            {
                rawName = rawName.Replace(invalid, '_');
            }
            var dlg = new SaveFileDialog
            {
                Filter = SaveAsFileDialogFilter,
                FilterIndex = 1,
                DefaultExt = ".lcf",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = TemplateFileExtensions.EnsurePrimaryExtension(rawName),
                InitialDirectory = defaultDir,
                RestoreDirectory = false
            };
            if (dlg.ShowDialog(this) != true) return;

            if (TryResolveSaveAsBarTenderVersion(dlg.FilterIndex, dlg.FileName, out var btwVersion))
            {
                var targetBtwPath = ResolveFinalBtwSaveAsPath(dlg.FileName, out var needExtraOverwriteConfirm);
                if (needExtraOverwriteConfirm)
                {
                    var confirm = MessageBox.Show(
                        this,
                        $"目标文件“{Path.GetFileName(targetBtwPath)}”已存在，是否覆盖？",
                        "确认覆盖 BarTender 文档",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning,
                        MessageBoxResult.No);
                    if (confirm != MessageBoxResult.Yes)
                    {
                        return;
                    }
                }
                await ExportCurrentTemplateToBtwAsync(targetBtwPath, btwVersion, overwrite: true);
                return;
            }

            await SaveAsTemplateAsync(dlg.FileName);
        }

        internal System.Threading.Tasks.Task<bool> SaveAsTemplateForTestAsync(string targetFilePath, System.Threading.CancellationToken ct = default)
            => SaveAsTemplateAsync(targetFilePath, ct);

        internal System.Threading.Tasks.Task<bool> ExportCurrentTemplateToBtwForTestAsync(
            string targetBtwPath,
            BarTenderTargetVersion targetVersion = BarTenderTargetVersion.Version2016R1,
            bool overwrite = false,
            bool exportSpecJson = false,
            System.Threading.CancellationToken ct = default)
            => ExportCurrentTemplateToBtwAsync(targetBtwPath, targetVersion, overwrite, exportSpecJson, ct);

        private async System.Threading.Tasks.Task<bool> ExportCurrentTemplateToBtwAsync(
            string targetBtwPath,
            BarTenderTargetVersion targetVersion,
            bool overwrite,
            bool exportSpecJson = false,
            System.Threading.CancellationToken ct = default)
        {
            if (!_isDesignMode || _currentLoaded == null || string.IsNullOrWhiteSpace(targetBtwPath))
            {
                return false;
            }

            try
            {
                var snapshot = _currentLoaded;
                var result = await AlblToBtwExportService.ExportFromLoadedTemplateAsync(
                    loaded: snapshot,
                    sourceAlblPath: _currentFilePath,
                    outputBtwPath: targetBtwPath,
                    renderPngProvider: (template, assets, dpi, _) => RenderSingleLabelPngBytesForBtwExport(
                        template,
                        snapshot.RuntimeState,
                        assets,
                        dpi),
                    options: new AlblToBtwExportOptions
                    {
                        TargetVersion = targetVersion,
                        RenderDpi = AlblToBtwExportOptions.DefaultRenderDpi,
                        Overwrite = overwrite,
                        ExportSpecJson = exportSpecJson,
                        SeedBtwPath = BarTenderSeedBtwPathForTest
                    },
                    exporter: BarTenderBtwExporterForTest,
                    diagnosticLog: msg => _logger.LogInfo("DesignerBtwExport", msg),
                    ct: ct);

                var actualVer = result.ActualFormatVersionLabel;
                var msg = result.IsStaticRasterImageOnly
                    ? $"已导出 BarTender {actualVer} 文档：{Path.GetFileName(result.OutputBtwPath)}（300 DPI 静态嵌入式底图）。"
                    : $"已导出原生可编辑 BarTender {actualVer} 格式文档：{Path.GetFileName(result.OutputBtwPath)}（可在 BarTender {actualVer} 及更高版本中直接打开并编辑文字、条码与图形对象）。";
                if (result.Warnings.Count > 0)
                {
                    msg += "\n\n提示：\n- " + string.Join("\n- ", result.Warnings.Take(5));
                }
                StatusBarText.Text = $"已导出 BarTender {actualVer} 文档：{Path.GetFileName(result.OutputBtwPath)}";
                ShowNotification(msg, "导出 BarTender (.btw) 成功", MessageBoxImage.Information);
                return true;
            }
            catch (LabelCraftException ex)
            {
                _logger.LogError("DesignerBtwExport", ex.ErrorCode.ToString(), "导出 BarTender .btw 失败。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(ex.ErrorCode, ex.Message);
                ShowNotification(safeMsg, "导出 BarTender (.btw) 失败", MessageBoxImage.Error);
                StatusBarText.Text = $"导出 .btw 失败（{ex.ErrorCode}）：{safeMsg}";
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError("DesignerBtwExport", LabelCraftErrorCode.InternalError.ToString(), "导出 BarTender .btw 发生未预期异常。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(LabelCraftErrorCode.InternalError, null);
                ShowNotification(safeMsg, "导出 BarTender (.btw) 失败", MessageBoxImage.Error);
                StatusBarText.Text = $"导出 .btw 失败（{LabelCraftErrorCode.InternalError}）：{safeMsg}";
                return false;
            }
        }

        private byte[] RenderSingleLabelPngBytesForBtwExport(
            LabelTemplate template,
            TemplateRuntimeState runtimeState,
            IReadOnlyDictionary<string, byte[]>? assets,
            int dpi)
        {
            var plan = BuildCurrentPlan();
            plan.FixedQuantity = 1;
            plan.SerialCount = 1;
            plan.CopiesPerSerial = 1;
            plan.LenientElementResolution = true;

            var first = _expander.Expand(template, runtimeState, plan, _clock).First();
            using var skBitmap = _renderer.RenderLabel(template, first, assets, new LabelCraft.Rendering.RenderOptions
            {
                Dpi = dpi,
                Mode = RenderMode.Preview,
                ThrowOnMissingFont = false,
                ThrowOnTextOverflow = false,
                ThrowOnLowBarcodeClarity = false,
                ThrowOnBarcodeDataInvalid = false
            });
            using var img = SKImage.FromBitmap(skBitmap);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        private async System.Threading.Tasks.Task<bool> SaveAsTemplateAsync(string targetFilePath, System.Threading.CancellationToken ct = default)
        {
            if (!_isDesignMode || _currentLoaded == null || string.IsNullOrWhiteSpace(targetFilePath))
            {
                return false;
            }

            if (DesignerTemplateSaveService.AreSameTemplatePath(targetFilePath, _currentFilePath))
            {
                return await SaveCurrentTemplateAsync(ct);
            }

            try
            {
                var authoritativeRuntimeState = _currentLoaded.RuntimeState;
                if (!string.IsNullOrWhiteSpace(_currentFilePath) && File.Exists(_currentFilePath))
                {
                    using var sourceLock = await _lockProvider.AcquireAsync(_currentFilePath, TimeSpan.FromSeconds(10), ct);
                    var sourceDisk = await _repository.LoadAsync(_currentFilePath, ct);
                    var currentId = DesignerTemplateSaveService.ResolveTemplateId(_currentLoaded);
                    var sourceDiskId = DesignerTemplateSaveService.ResolveTemplateId(sourceDisk);
                    if (currentId == Guid.Empty || sourceDiskId == currentId)
                    {
                        authoritativeRuntimeState = sourceDisk.RuntimeState;
                    }
                }

                // Prepare independent copy before writing so failed Save As never mutates in-memory TemplateId/state.
                var payloadToSave = DesignerTemplateSaveService.BuildIndependentSaveAsCopy(
                    _currentLoaded,
                    authoritativeRuntimeState);

                var previewPng = TemplateThumbnailGenerator.TryGeneratePreviewPng(
                    payloadToSave,
                    _renderer,
                    _expander,
                    _clock,
                    _globalDataSourceDoc);
                using var targetLock = await _lockProvider.AcquireAsync(targetFilePath, TimeSpan.FromSeconds(10), ct);
                await _repository.SaveTemplateAsync(targetFilePath, payloadToSave, previewPng: previewPng, ct: ct);

                _currentLoaded = payloadToSave;
                _loadedDesignFingerprint = DesignerTemplateSaveService.ComputeDesignFingerprint(
                    _currentLoaded.Template,
                    _currentLoaded.Assets);
                _templateSessionVersion++;
                _currentFilePath = targetFilePath;
                UpdateWindowTitle();
                if (_activeTabIndex >= 0 && _activeTabIndex < _openTabs.Count)
                {
                    _openTabs[_activeTabIndex].IsInitialDefaultDemo = false;
                }
                BindLoadedTemplateToUi();
                RefreshTemplateTabsBar();
                TryRecordRecentTemplate(targetFilePath);
                StatusBarText.Text = $"已另存为：{Path.GetFileName(targetFilePath)}（已继承最新流水号进度，此后独立更新）";
                return true;
            }
            catch (LabelCraftException ex)
            {
                _logger.LogError("DesignerSave", ex.ErrorCode.ToString(), "另存为模板失败。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(ex.ErrorCode, ex.Message);
                ShowNotification(safeMsg, "另存为失败", MessageBoxImage.Error);
                StatusBarText.Text = $"另存为失败（{ex.ErrorCode}）：{safeMsg}";
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError("DesignerSave", LabelCraftErrorCode.InternalError.ToString(), "另存为模板发生未预期异常。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(LabelCraftErrorCode.InternalError, null);
                ShowNotification(safeMsg, "另存为失败", MessageBoxImage.Error);
                StatusBarText.Text = $"另存为失败（{LabelCraftErrorCode.InternalError}）：{safeMsg}";
                return false;
            }
        }

        private void OnToggleModeClick(object sender, RoutedEventArgs e)
        {
            SetDesignMode(!_isDesignMode);
        }

        private void OnOpenMcpSettingsClick(object sender, RoutedEventArgs e)
        {
            McpSettingsOpenAttemptCountForTest++;
            if (_suppressModalDialogs)
            {
                return;
            }

            var dialog = new McpSettingsDialog(_mcpHostController)
            {
                Owner = this
            };
            dialog.ShowDialog();
            UpdateMcpStatusBadge(_mcpHostController.CurrentStatus);
        }

        private void OnMcpHostStatusChanged(object? sender, McpHostStatusSnapshot snapshot)
        {
            if (Dispatcher.CheckAccess())
            {
                UpdateMcpStatusBadge(snapshot);
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(() => UpdateMcpStatusBadge(snapshot)));
            }
        }

        private void UpdateMcpStatusBadge(McpHostStatusSnapshot snapshot)
        {
            if (McpStatusBadgeBtn == null || McpStatusDot == null || McpStatusBadgeText == null)
            {
                return;
            }

            switch (snapshot.State)
            {
                case McpHostState.Running:
                    McpStatusBadgeBtn.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F0FDF4"));
                    McpStatusBadgeBtn.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#86EFAC"));
                    McpStatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#16A34A"));
                    McpStatusBadgeText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#166534"));
                    McpStatusBadgeText.Text = LocalizationService.TranslateRuntimeText($"MCP 运行中 · {snapshot.Port}");
                    McpStatusBadgeBtn.ToolTip = LocalizationService.TranslateRuntimeText($"MCP 服务运行中（{snapshot.EndpointUrl}）— 点击配置");
                    break;
                case McpHostState.Faulted:
                    McpStatusBadgeBtn.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEF2F2"));
                    McpStatusBadgeBtn.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FCA5A5"));
                    McpStatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DC2626"));
                    McpStatusBadgeText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#991B1B"));
                    McpStatusBadgeText.Text = LocalizationService.TranslateRuntimeText("MCP 异常");
                    McpStatusBadgeBtn.ToolTip = string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
                        ? LocalizationService.TranslateRuntimeText("MCP 服务异常 — 点击查看并修复")
                        : LocalizationService.TranslateRuntimeText($"MCP 服务异常：{snapshot.ErrorMessage}");
                    break;
                default:
                    McpStatusBadgeBtn.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC"));
                    McpStatusBadgeBtn.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD5E1"));
                    McpStatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#94A3B8"));
                    McpStatusBadgeText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569"));
                    McpStatusBadgeText.Text = LocalizationService.TranslateRuntimeText("MCP 已关闭");
                    McpStatusBadgeBtn.ToolTip = LocalizationService.TranslateRuntimeText("本机 MCP 服务已关闭 — 点击打开设置");
                    break;
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            _isWindowClosed = true;
            LocalizationService.LanguageChanged -= OnApplicationLanguageChanged;
            Interlocked.Increment(ref _printerListDiscoveryVersion);
            Interlocked.Increment(ref _printerStatusQueryVersion);
            Loaded -= OnMainWindowLoadedStartBackgroundPrinterDiscovery;
            DisposeAiAssistant();
            _mcpHostController.StatusChanged -= OnMcpHostStatusChanged;
            _mcpHostController.Dispose();
            base.OnClosed(e);
        }

        private string? TryGetRememberedPrinter(string templateKey)
        {
            try
            {
                return _configService.GetRememberedPrinter(templateKey);
            }
            catch (Exception ex)
            {
                _logger.LogError("LocalConfig", LabelCraftErrorCode.TemplateCorrupted.ToString(), "读取本机打印机记忆失败。", ex);
                return null;
            }
        }

        private void TryRecordRecentTemplate(string templatePath)
        {
            try
            {
                _configService.RecordRecentTemplate(templatePath);
            }
            catch (Exception ex)
            {
                _logger.LogError("LocalConfig", LabelCraftErrorCode.TemplateCorrupted.ToString(), "记录最近使用模板失败。", ex);
            }
        }

        private void TryRememberPrinterForTemplate(string templateKey, string printerName)
        {
            try
            {
                _configService.RememberPrinterForTemplate(templateKey, printerName);
            }
            catch (Exception ex)
            {
                _logger.LogError("LocalConfig", LabelCraftErrorCode.TemplateCorrupted.ToString(), "保存本机打印机记忆失败。", ex);
            }
        }

        internal void SetDesignMode(bool designMode)
        {
            var cancelledInteraction = false;
            if (!designMode)
            {
                if (ShapePickerPopup != null) ShapePickerPopup.IsOpen = false;
                CancelPendingPlacement(updateStatus: false);
                cancelledInteraction = _canvasInteraction.IsInteracting;
                _canvasInteraction.CancelInteraction(_currentLoaded?.Template, revert: true);
                if (IsCanvasMouseCaptured)
                {
                    ReleaseCanvasMouseCapture();
                }
                SetCanvasCursor(Cursors.Arrow);
            }

            _isDesignMode = designMode;
            if (!designMode)
            {
                ExitMeasureTool(updateStatus: false);
            }
            DailyPrintPanel.Visibility = designMode ? Visibility.Collapsed : Visibility.Visible;
            DesignerPanel.Visibility = designMode ? Visibility.Visible : Visibility.Collapsed;

            var vis = designMode ? Visibility.Visible : Visibility.Collapsed;
            var dailyVis = designMode ? Visibility.Collapsed : Visibility.Visible;
            if (!designMode)
            {
                CloseAllTitleBarMenuPopups();
            }

            if (TitleBarDividerDaily != null) TitleBarDividerDaily.Visibility = dailyVis;
            if (DailyOpenTemplateBtn != null) DailyOpenTemplateBtn.Visibility = dailyVis;

            if (FileMenuHost != null) FileMenuHost.Visibility = vis;
            if (FileMenuBtn != null) FileMenuBtn.Visibility = vis;
            if (ToolsMenuHost != null) ToolsMenuHost.Visibility = vis;
            if (ToolsMenuBtn != null) ToolsMenuBtn.Visibility = vis;
            if (ToolsMcpSettingsMenuBtn != null) ToolsMcpSettingsMenuBtn.Visibility = vis;
            if (ToolsAiSettingsMenuBtn != null) ToolsAiSettingsMenuBtn.Visibility = vis;
            if (RegisterShellAssocMenuBtn != null) RegisterShellAssocMenuBtn.Visibility = vis;
            if (UnregisterShellAssocMenuBtn != null) UnregisterShellAssocMenuBtn.Visibility = vis;
            if (HelpMenuHost != null) HelpMenuHost.Visibility = vis;
            if (HelpMenuBtn != null) HelpMenuBtn.Visibility = vis;
            if (ShortcutGuideMenuBtn != null) ShortcutGuideMenuBtn.Visibility = vis;
            if (OpenLogsFolderMenuBtn != null) OpenLogsFolderMenuBtn.Visibility = vis;
            if (AboutVersionMenuBtn != null) AboutVersionMenuBtn.Visibility = vis;
            if (SaveTemplateMenuBtn != null) SaveTemplateMenuBtn.Visibility = vis;
            if (TitleBarDividerUndo != null) TitleBarDividerUndo.Visibility = vis;
            if (TitleBarDividerConfig != null) TitleBarDividerConfig.Visibility = vis;

            NewTemplateBtn.Visibility = vis;
            if (QuickNewTemplateBtn != null) QuickNewTemplateBtn.Visibility = vis;
            SaveTemplateBtn.Visibility = vis;
            SaveAsBtn.Visibility = vis;
            PageSetupBtn.Visibility = vis;
            if (MigrationWizardBtn != null) MigrationWizardBtn.Visibility = vis;
            UndoBtn.Visibility = vis;
            RedoBtn.Visibility = vis;
            if (DesignerPreviewBtn != null) DesignerPreviewBtn.Visibility = vis;
            if (DesignerPrintBtn != null) DesignerPrintBtn.Visibility = vis;
            if (NewTabQuickBtn != null) NewTabQuickBtn.Visibility = vis;
            UpdateAiPanelVisibilityForCurrentMode();

            if (StatusPageSpecBtn != null)
            {
                StatusPageSpecBtn.IsEnabled = designMode;
                StatusPageSpecBtn.Cursor = designMode ? Cursors.Hand : Cursors.Arrow;
                StatusPageSpecBtn.ToolTip = designMode
                    ? "点击打开页面与偏移设置"
                    : "当前模板纸张规格（日常打印模式下只读）";
            }

            ModeBadgeText.Text = designMode
                ? LocalizationService.Get("Str.Main.ModeDesignBadge")
                : LocalizationService.Get("Str.Main.ModeDailyBadge");
            ToggleModeBtn.Content = designMode
                ? LocalizationService.Get("Str.Main.ReturnDailyMode")
                : LocalizationService.Get("Str.Main.EnterDesignMode");
            UpdateWindowTitle();
            if (cancelledInteraction)
            {
                RefreshElementsTree();
            }
            else
            {
                RefreshLayersPanel();
            }
            UpdateCanvasSelectionOverlay();
            if (!designMode)
            {
                CancelPendingInlineTextEdit();
                CancelInlineTextEdit();
            }
            UpdateUndoRedoButtonStates();
            UpdateArrangementButtonStates();
            RefreshDesignerGridOverlay();
            RefreshDesignerRulers();
            RefreshLivePreview();
        }

        internal bool IsInlineTextEditingForTest => _inlineEditingElementIndex >= 0;

        internal bool BeginInlineTextEditForTest(int elementIndex, CanvasSize surfaceSize)
            => TryBeginInlineTextEdit(elementIndex, surfaceSize);

        internal bool CommitInlineTextEditForTest() => CommitInlineTextEdit();

        internal void CancelInlineTextEditForTest() => CancelInlineTextEdit();

        private bool TryBeginInlineTextEdit(int elementIndex, CanvasSize surfaceSize)
        {
            if (!_isDesignMode || _currentLoaded == null ||
                elementIndex < 0 || elementIndex >= _currentLoaded.Template.Elements.Count)
            {
                return false;
            }

            if (_currentLoaded.Template.Elements[elementIndex] is not TextElement textEl)
            {
                return false;
            }

            if (!TemplateLayerResolver.IsElementEditableOnCanvas(_currentLoaded.Template, textEl))
            {
                StatusBarText.Text = "该对象所在层已锁定或隐藏，无法原位编辑。";
                return false;
            }

            var isPureFixed = textEl.Segments == null ||
                              textEl.Segments.Count == 0 ||
                              (textEl.Segments.Count == 1 &&
                               textEl.Segments[0].Kind == SegmentSourceKind.FixedText &&
                               !textEl.Segments[0].UsesExtendedFeatures);
            if (!isPureFixed)
            {
                SelectSingleElement(elementIndex);
                StatusBarText.Text = "该文字已绑定动态字段或多段组合，请双击打开属性窗口在「数据源」页中编辑，以免覆盖字段绑定。";
                return false;
            }

            _canvasInteraction.CancelInteraction();
            if (IsCanvasMouseCaptured)
            {
                ReleaseCanvasMouseCapture();
            }

            SelectSingleElement(elementIndex);

            var rect = _canvasInteraction.GetElementVisualRectOnCanvas(textEl, _currentLoaded.Template, surfaceSize);
            var scalePxPerMm = (_currentLoaded.Template.Page.LabelHeightMm > 0 && surfaceSize.Height > 0)
                ? surfaceSize.Height / _currentLoaded.Template.Page.LabelHeightMm
                : (96.0 / 25.4);
            var fontSizeDip = Math.Max(10.0, textEl.FontSizePt * (25.4 / 72.0) * scalePxPerMm);

            var currentText = (textEl.Segments != null && textEl.Segments.Count == 1)
                ? (textEl.Segments[0].Value ?? string.Empty)
                : string.Empty;

            InlineCanvasTextEditor.Text = currentText;
            try
            {
                InlineCanvasTextEditor.FontFamily = new FontFamily(
                    string.IsNullOrWhiteSpace(textEl.FontFamily) ? "Microsoft YaHei UI" : textEl.FontFamily);
            }
            catch
            {
                InlineCanvasTextEditor.FontFamily = new FontFamily("Microsoft YaHei UI");
            }

            InlineCanvasTextEditor.FontSize = fontSizeDip;
            InlineCanvasTextEditor.FontWeight = textEl.IsBold ? FontWeights.Bold : FontWeights.Normal;
            InlineCanvasTextEditor.FontStyle = textEl.IsItalic ? FontStyles.Italic : FontStyles.Normal;
            InlineCanvasTextEditor.TextAlignment = textEl.Alignment switch
            {
                LabelCraft.Core.Models.TextAlignment.Center => System.Windows.TextAlignment.Center,
                LabelCraft.Core.Models.TextAlignment.Right => System.Windows.TextAlignment.Right,
                _ => System.Windows.TextAlignment.Left
            };
            InlineCanvasTextEditor.TextWrapping = TextWrapping.NoWrap;
            InlineCanvasTextEditor.MinWidth = Math.Max(48, rect.Width);
            InlineCanvasTextEditor.Width = double.NaN;
            InlineCanvasTextEditor.MinHeight = Math.Max(22, rect.Height);
            Canvas.SetLeft(InlineCanvasTextEditor, rect.X);
            Canvas.SetTop(InlineCanvasTextEditor, rect.Y);

            _inlineEditingElementIndex = elementIndex;
            InlineCanvasTextEditor.Visibility = Visibility.Visible;
            InlineCanvasTextEditor.Focus();
            InlineCanvasTextEditor.SelectAll();
            StatusBarText.Text = "正在编辑文字：按 Enter 或点击空白处保存，按 Esc 取消";
            return true;
        }

        private bool CommitInlineTextEdit()
        {
            if (_isClosingInlineEditor || _inlineEditingElementIndex < 0)
            {
                return false;
            }

            _isClosingInlineEditor = true;
            try
            {
                var idx = _inlineEditingElementIndex;
                var newText = InlineCanvasTextEditor.Text ?? string.Empty;
                _inlineEditingElementIndex = -1;
                InlineCanvasTextEditor.Visibility = Visibility.Collapsed;

                if (_currentLoaded == null || idx < 0 || idx >= _currentLoaded.Template.Elements.Count ||
                    _currentLoaded.Template.Elements[idx] is not TextElement textEl)
                {
                    return false;
                }

                var oldText = (textEl.Segments != null && textEl.Segments.Count == 1 && textEl.Segments[0].Kind == SegmentSourceKind.FixedText)
                    ? (textEl.Segments[0].Value ?? string.Empty)
                    : string.Empty;

                if (!string.Equals(newText, oldText, StringComparison.Ordinal))
                {
                    _undoRedo.PushSnapshot(_currentLoaded.Template);
                    textEl.Segments = new List<DataSegment> { DataSegment.Fixed(newText) };
                    if (!string.IsNullOrEmpty(newText) && !newText.Contains('\n'))
                    {
                        var (snugW, snugH) = MeasureSnugTextBoxMm(newText, textEl.FontFamily, textEl.FontSizePt);
                        if (snugW > textEl.WidthMm) textEl.WidthMm = snugW;
                        if (snugH > textEl.HeightMm) textEl.HeightMm = snugH;
                    }

                    RefreshElementsTree(idx);
                    SyncPropertyInspectorFromSelection();
                    RefreshLivePreview();
                    UpdateUndoRedoButtonStates();
                    StatusBarText.Text = $"已更新文字内容：{newText}";
                }
                else
                {
                    StatusBarText.Text = "文字内容未变更。";
                }

                DesignerCanvasSurface.Focus();
                return true;
            }
            finally
            {
                _isClosingInlineEditor = false;
            }
        }

        private void CancelInlineTextEdit()
        {
            if (_isClosingInlineEditor || _inlineEditingElementIndex < 0)
            {
                return;
            }

            _isClosingInlineEditor = true;
            try
            {
                _inlineEditingElementIndex = -1;
                if (InlineCanvasTextEditor != null)
                {
                    InlineCanvasTextEditor.Visibility = Visibility.Collapsed;
                }
                DesignerCanvasSurface?.Focus();
            }
            finally
            {
                _isClosingInlineEditor = false;
            }
        }

        private void OnInlineCanvasTextEditorPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                CommitInlineTextEdit();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelInlineTextEdit();
                StatusBarText.Text = "已取消文字编辑。";
            }
        }

        private void OnInlineCanvasTextEditorLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (_inlineEditingElementIndex >= 0 && !_isClosingInlineEditor)
            {
                CommitInlineTextEdit();
            }
        }

        private void UpdateWindowTitle()
        {
            var modeLabel = _isDesignMode
                ? LocalizationService.Get("Str.Main.ModeDesign")
                : LocalizationService.Get("Str.Main.ModeDaily");
            string docLabel;
            if (!string.IsNullOrWhiteSpace(_currentFilePath))
            {
                docLabel = Path.GetFileName(_currentFilePath);
            }
            else if (_activeTabIndex >= 0 && _activeTabIndex < _openTabs.Count)
            {
                docLabel = _openTabs[_activeTabIndex].DisplayTitle;
            }
            else if (_currentLoaded != null && !string.IsNullOrWhiteSpace(_currentLoaded.Template.Name))
            {
                docLabel = _currentLoaded.Template.Name;
            }
            else
            {
                docLabel = LocalizationService.Get("Str.Main.BlankTemplate");
            }

            var compactTitle = $"{docLabel} · {modeLabel}";
            Title = compactTitle;
            if (MergedTitleText != null)
            {
                MergedTitleText.Text = compactTitle;
            }
        }

        internal AppVersionSnapshot VersionSnapshotForTest => _versionSnapshot;
        internal Action<AboutVersionDialog, Window>? ShowAboutVersionDialogOverride { get; set; }
        internal Action<UpdateSettingsDialog, Window>? ShowUpdateSettingsDialogOverride { get; set; }
        internal Action<LanguageSelectionDialog, Window>? ShowLanguageSelectionDialogOverride { get; set; }
        internal bool IsPrintingForTest { get => _isPrinting; set => _isPrinting = value; }

        internal async Task<AppUpdateCheckResult?> RunSilentStartupUpdateCheckAsync(AppUpdateSettings? startupUpdateSettings = null)
        {
            try
            {
                var settings = startupUpdateSettings;
                if (settings == null)
                {
                    try
                    {
                        settings = _configService.Load().Update;
                    }
                    catch
                    {
                        return null;
                    }
                }

                var sanitized = AppUpdateSettings.Sanitize(settings);
                if (sanitized.SourceMode == AppUpdateSourceMode.Disabled || !sanitized.AutoCheckOnStartup)
                {
                    return null;
                }

                var result = await _updateService.CheckForUpdatesAsync(sanitized, isSilentBackground: true).ConfigureAwait(false);
                await Dispatcher.InvokeAsync(() => ApplyBackgroundUpdateCheckResult(result));
                return result;
            }
            catch
            {
                // Startup update check must never crash or interrupt design/print workflows.
                return null;
            }
        }

        private void ApplyBackgroundUpdateCheckResult(AppUpdateCheckResult result)
        {
            _latestBackgroundUpdateResult = result;
            if (UpdateAvailableBadgeBtn == null)
            {
                return;
            }

            if (result.Status == AppUpdateStatusKind.UpdateAvailable && !string.IsNullOrWhiteSpace(result.TargetVersion))
            {
                UpdateAvailableBadgeBtn.Content = LocalizationService.Format("Str.Main.UpdateAvailableBadge", result.TargetVersion);
                UpdateAvailableBadgeBtn.ToolTip = LocalizationService.Format("Str.Main.UpdateAvailableBadgeTip", result.TargetVersion);
                UpdateAvailableBadgeBtn.Visibility = Visibility.Visible;
            }
            else if (result.Status == AppUpdateStatusKind.ReadyToRestart && !string.IsNullOrWhiteSpace(result.TargetVersion))
            {
                UpdateAvailableBadgeBtn.Content = LocalizationService.Format("Str.Main.UpdateReadyBadge", result.TargetVersion);
                UpdateAvailableBadgeBtn.ToolTip = LocalizationService.Format("Str.Main.UpdateReadyBadgeTip", result.TargetVersion);
                UpdateAvailableBadgeBtn.Visibility = Visibility.Visible;
            }
            else
            {
                UpdateAvailableBadgeBtn.Visibility = Visibility.Collapsed;
            }
        }

        internal bool HasAnyUnsavedTemplateChanges()
        {
            SaveActiveTabState();

            if (_openTabs.Count > 0)
            {
                foreach (var tab in _openTabs)
                {
                    if (tab.Loaded == null)
                    {
                        continue;
                    }

                    if (!tab.IsInitialDefaultDemo && string.IsNullOrWhiteSpace(tab.FilePath))
                    {
                        return true;
                    }

                    if (!string.IsNullOrEmpty(tab.LoadedDesignFingerprint))
                    {
                        var currentFingerprint = DesignerTemplateSaveService.ComputeDesignFingerprint(
                            tab.Loaded.Template,
                            tab.Loaded.Assets);
                        if (!string.Equals(currentFingerprint, tab.LoadedDesignFingerprint, StringComparison.Ordinal))
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            if (_currentLoaded == null || string.IsNullOrEmpty(_loadedDesignFingerprint))
            {
                return false;
            }

            var activeFingerprint = DesignerTemplateSaveService.ComputeDesignFingerprint(
                _currentLoaded.Template,
                _currentLoaded.Assets);
            return !string.Equals(activeFingerprint, _loadedDesignFingerprint, StringComparison.Ordinal);
        }

        internal void OpenUpdateSettingsDialog()
        {
            var dlg = new UpdateSettingsDialog(
                configService: _configService,
                updateService: _updateService,
                isPrintingProvider: () => _isPrinting,
                hasUnsavedChangesProvider: HasAnyUnsavedTemplateChanges,
                initialCheckResult: _latestBackgroundUpdateResult);

            if (ShowUpdateSettingsDialogOverride != null)
            {
                if (new System.Windows.Interop.WindowInteropHelper(this).Handle != IntPtr.Zero)
                {
                    dlg.Owner = this;
                }
                ShowUpdateSettingsDialogOverride(dlg, this);
                if (dlg.LatestCheckResult != null)
                {
                    ApplyBackgroundUpdateCheckResult(dlg.LatestCheckResult);
                }
                return;
            }

            if (_suppressModalDialogs) return;
            dlg.Owner = this;
            dlg.ShowDialog();
            if (dlg.LatestCheckResult != null)
            {
                ApplyBackgroundUpdateCheckResult(dlg.LatestCheckResult);
            }
        }

        private void OnOpenAboutVersionClick(object sender, RoutedEventArgs e)
        {
            if (ShowAboutVersionDialogOverride != null)
            {
                var overrideDlg = new AboutVersionDialog(_versionSnapshot, checkUpdatesAction: OpenUpdateSettingsDialog);
                if (new System.Windows.Interop.WindowInteropHelper(this).Handle != IntPtr.Zero)
                {
                    overrideDlg.Owner = this;
                }
                ShowAboutVersionDialogOverride(overrideDlg, this);
                return;
            }
            if (_suppressModalDialogs) return;
            var dlg = new AboutVersionDialog(_versionSnapshot, checkUpdatesAction: OpenUpdateSettingsDialog) { Owner = this };
            dlg.ShowDialog();
        }

        private void CancelPendingInlineTextEdit()
        {
            _pendingInlineEditCandidateIndex = -1;
            if (_inlineEditDelayTimer != null)
            {
                _inlineEditDelayTimer.Stop();
            }
        }

        private void SchedulePendingInlineTextEdit(int elementIndex, CanvasSize surfaceSize)
        {
            CancelPendingInlineTextEdit();
            _inlineEditDelayTimer ??= new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(260)
            };

            EventHandler? handler = null;
            handler = (_, _) =>
            {
                if (_inlineEditDelayTimer != null)
                {
                    _inlineEditDelayTimer.Stop();
                    if (handler != null) _inlineEditDelayTimer.Tick -= handler;
                }

                if (!_isDesignMode || _currentLoaded == null || _inlineEditingElementIndex >= 0) return;
                var selected = GetSelectedElementIndices();
                if (selected.Count == 1 && selected[0] == elementIndex)
                {
                    TryBeginInlineTextEdit(elementIndex, surfaceSize);
                }
            };

            _inlineEditDelayTimer.Tick += handler;
            _inlineEditDelayTimer.Start();
        }

        internal bool HandleCanvasMouseDownForTest(CanvasPoint pos, CanvasSize surfaceSize, bool isCtrlPressed)
        {
            var handled = HandleCanvasLeftClick(pos, surfaceSize, clickCount: 1, isCtrlPressed: isCtrlPressed, captureMouse: false);
            if (handled && _isDragDrawing)
            {
                return TryCompleteDragDraw(pos, surfaceSize, isShiftPressed: false, isAltPressed: false);
            }
            return handled;
        }

        internal bool HandleCanvasLeftClickForTest(CanvasPoint pos, CanvasSize surfaceSize, int clickCount, bool isCtrlPressed = false)
            => HandleCanvasLeftClick(pos, surfaceSize, clickCount, isCtrlPressed, captureMouse: false);

        internal bool IsPlacementDoubleClickSuppressedForTest => _suppressNextPlacementDoubleClick;

        internal bool HasPendingInlineEditCandidateForTest => _pendingInlineEditCandidateIndex >= 0;

        internal CanvasPlacementTool PendingPlacementToolForTest => _pendingPlacementTool;
        internal Cursor? DesignerCanvasCursorForTest => DesignerCanvasSurface.Cursor;
        internal bool ArmImagePlacementFromFileForTest(string imagePath) => TryArmImagePlacementFromFile(imagePath, showErrorDialog: false);
        internal void CancelPendingPlacementForTest() => CancelPendingPlacement(updateStatus: false);
        internal bool HandleWindowEscapeKeyForTest()
        {
            if (!_isDesignMode) return false;
            if (_pendingPlacementTool != CanvasPlacementTool.None)
            {
                CancelPendingPlacement(updateStatus: true);
                return true;
            }
            if (_canvasInteraction.IsInteracting)
            {
                CancelActiveCanvasInteraction();
                return true;
            }
            return false;
        }
        internal void SimulateWindowDeactivatedForTest() => HandleWindowDeactivated();
        internal void UpdateCanvasHoverCursorForTest(CanvasPoint pos, CanvasSize surfaceSize) => UpdateDesignerCanvasHoverCursor(pos, surfaceSize);
        internal bool HandleCanvasContextMenuOpeningForTest()
        {
            if (_suppressNextCanvasContextMenu || _pendingPlacementTool != CanvasPlacementTool.None)
            {
                _suppressNextCanvasContextMenu = false;
                return false;
            }
            return true;
        }

        private bool HandleCanvasMouseDown(CanvasPoint pos, CanvasSize surfaceSize, bool isCtrlPressed, bool captureMouse)
        {
            if (!_isDesignMode || _currentLoaded == null) return false;
            CancelPendingInlineTextEdit();

            if (_pendingPlacementTool != CanvasPlacementTool.None)
            {
                _canvasInteraction.CancelInteraction();
                if (!DesignerCanvasInteractionController.IsPointWithinCanvas(pos, surfaceSize))
                {
                    return false;
                }

                if (SupportsDragDraw(_pendingPlacementTool))
                {
                    return TryBeginDragDraw(pos, surfaceSize, captureMouse);
                }

                return PlacePendingElementAtCanvasPoint(pos, surfaceSize);
            }

            if (isCtrlPressed)
            {
                _canvasInteraction.CancelInteraction();
                var hitIndex = _canvasInteraction.HitTestElementIndex(_currentLoaded.Template, pos, surfaceSize);
                if (hitIndex >= 0)
                {
                    var current = GetSelectedElementIndices();
                    int? scrollTarget;
                    if (current.Contains(hitIndex))
                    {
                        current.Remove(hitIndex);
                        scrollTarget = null;
                    }
                    else
                    {
                        current.Add(hitIndex);
                        scrollTarget = hitIndex;
                    }

                    SelectElementsByIndices(current, scrollTarget);
                    StatusBarText.Text = current.Count > 1
                        ? $"已多选 {current.Count} 个元素（可对齐/分布、Ctrl+C 复制或 Del 删除）"
                        : (current.Count == 1 ? "已选中 1 个元素" : "已取消选中");
                }
                return true;
            }

            var selectedIndices = GetSelectedElementIndices();
            var singleSelectedIndex = selectedIndices.Count == 1 ? selectedIndices[0] : -1;
            var res = _canvasInteraction.PointerDown(
                _currentLoaded.Template,
                _isDesignMode,
                pos,
                surfaceSize,
                _undoRedo,
                singleSelectedIndex);

            if (!res.Handled) return false;

            // Clicking an already-selected TextElement (not a resize handle) arms single-click inline editing on mouse-up if not dragged
            if (singleSelectedIndex >= 0 &&
                res.SelectedIndex == singleSelectedIndex &&
                res.ActiveHandle == ResizeHandle.None &&
                res.SelectedIndex < _currentLoaded.Template.Elements.Count &&
                _currentLoaded.Template.Elements[res.SelectedIndex] is TextElement)
            {
                _pendingInlineEditCandidateIndex = res.SelectedIndex;
                _pendingInlineEditSurfaceSize = surfaceSize;
            }

            SelectSingleElement(res.SelectedIndex);
            if (res.DragStarted && captureMouse)
            {
                CaptureCanvasMouse();
                SetCanvasCursor(res.ActiveHandle != ResizeHandle.None
                    ? GetCursorForResizeHandle(res.ActiveHandle)
                    : Cursors.SizeAll);
            }
            return true;
        }

        internal int HandleCanvasDoubleClickForTest(CanvasPoint pos, CanvasSize surfaceSize)
            => HandleCanvasDoubleClick(pos, surfaceSize);

        private int HandleCanvasDoubleClick(CanvasPoint pos, CanvasSize surfaceSize)
        {
            if (!_isDesignMode || _currentLoaded == null) return -1;
            var hitIndex = _canvasInteraction.HitTestElementIndex(_currentLoaded.Template, pos, surfaceSize);
            if (hitIndex >= 0)
            {
                // BarTender-style: double-click ANY element (including TextElement) opens dedicated Properties window
                SelectSingleElement(hitIndex);
                OpenSelectedElementPropertiesDialog();
            }

            return hitIndex;
        }

        private bool HandleCanvasLeftClick(CanvasPoint pos, CanvasSize surfaceSize, int clickCount, bool isCtrlPressed, bool captureMouse)
        {
            if (!_isDesignMode || _currentLoaded == null) return false;
            _suppressNextCanvasContextMenu = false;

            if (clickCount >= 2 && _suppressNextPlacementDoubleClick)
            {
                _suppressNextPlacementDoubleClick = false;
                return true;
            }

            if (clickCount <= 1)
            {
                _suppressNextPlacementDoubleClick = false;
            }

            if (TryHandleMeasureToolLeftDown(pos, surfaceSize, captureMouse))
            {
                return true;
            }

            if (_pendingPlacementTool == CanvasPlacementTool.None && clickCount == 2 && !isCtrlPressed)
            {
                if (HandleCanvasDoubleClick(pos, surfaceSize) >= 0)
                {
                    return true;
                }

                // BarTender-style: double-clicking blank canvas space opens Page Setup & Print Offset dialog
                OpenPageSetupDialog();
                return true;
            }

            return HandleCanvasMouseDown(pos, surfaceSize, isCtrlPressed, captureMouse);
        }

        private void OnDesignerCanvasMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            CancelPendingInlineTextEdit();
            if (_inlineEditingElementIndex >= 0)
            {
                CommitInlineTextEdit();
            }

            DesignerCanvasSurface.Focus();
            var surfaceSize = new CanvasSize(DesignerCanvasImage.ActualWidth, DesignerCanvasImage.ActualHeight);
            var pos = e.GetPosition(DesignerCanvasImage);
            var isCtrlPressed = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

            if (HandleCanvasLeftClick(new CanvasPoint(pos.X, pos.Y), surfaceSize, e.ClickCount, isCtrlPressed, captureMouse: true))
            {
                e.Handled = true;
            }
        }

        internal int HandleCanvasRightClickForTest(CanvasPoint pos, CanvasSize surfaceSize)
            => HandleCanvasRightClick(pos, surfaceSize);

        private int HandleCanvasRightClick(CanvasPoint pos, CanvasSize surfaceSize)
        {
            if (!_isDesignMode || _currentLoaded == null) return -1;
            if (_isMeasureToolActive)
            {
                ExitMeasureTool(updateStatus: true);
                _suppressNextCanvasContextMenu = true;
                return -1;
            }
            if (_pendingPlacementTool != CanvasPlacementTool.None)
            {
                CancelPendingPlacement(updateStatus: true);
                _suppressNextCanvasContextMenu = true;
                return -1;
            }
            _suppressNextCanvasContextMenu = false;
            if (_inlineEditingElementIndex >= 0)
            {
                CommitInlineTextEdit();
            }

            var hitIndex = _canvasInteraction.HitTestElementIndex(_currentLoaded.Template, pos, surfaceSize);
            if (hitIndex >= 0)
            {
                var current = GetSelectedElementIndices();
                if (!current.Contains(hitIndex))
                {
                    SelectSingleElement(hitIndex);
                }
                else
                {
                    EnsureElementsTreeItemVisible(hitIndex);
                }
            }

            return hitIndex;
        }

        private void OnDesignerCanvasMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            CancelPendingInlineTextEdit();
            DesignerCanvasSurface.Focus();
            var surfaceSize = new CanvasSize(DesignerCanvasImage.ActualWidth, DesignerCanvasImage.ActualHeight);
            var pos = e.GetPosition(DesignerCanvasImage);
            var wasPlacing = _pendingPlacementTool != CanvasPlacementTool.None || _isMeasureToolActive;
            HandleCanvasRightClick(new CanvasPoint(pos.X, pos.Y), surfaceSize);
            if (wasPlacing)
            {
                e.Handled = true;
            }
        }

        private void OnDesignerCanvasContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (_suppressNextCanvasContextMenu || _pendingPlacementTool != CanvasPlacementTool.None || _isMeasureToolActive)
            {
                _suppressNextCanvasContextMenu = false;
                e.Handled = true;
            }
        }

        private void OnDesignerCanvasMouseEnter(object sender, MouseEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            if (_pendingPlacementTool != CanvasPlacementTool.None)
            {
                var surfaceSize = new CanvasSize(DesignerCanvasImage.ActualWidth, DesignerCanvasImage.ActualHeight);
                var pos = e.GetPosition(DesignerCanvasImage);
                UpdateDesignerCanvasHoverCursor(new CanvasPoint(pos.X, pos.Y), surfaceSize);
            }
        }

        private void OnDesignerCanvasMouseLeave(object sender, MouseEventArgs e)
        {
            _suppressNextCanvasContextMenu = false;
            if (!_canvasInteraction.IsInteracting)
            {
                SetCanvasCursor(Cursors.Arrow);
            }
        }

        private void UpdateDesignerCanvasHoverCursor(CanvasPoint pos, CanvasSize surfaceSize)
        {
            if (!_isDesignMode || _currentLoaded == null)
            {
                SetCanvasCursor(Cursors.Arrow);
                return;
            }

            if (_isMeasureToolActive)
            {
                SetCanvasCursor(DesignerCanvasInteractionController.IsPointWithinCanvas(pos, surfaceSize)
                    ? Cursors.Cross
                    : Cursors.Arrow);
                return;
            }

            if (_pendingPlacementTool != CanvasPlacementTool.None)
            {
                SetCanvasCursor(DesignerCanvasInteractionController.IsPointWithinCanvas(pos, surfaceSize)
                    ? CanvasPlacementCursorFactory.GetCursor(_pendingPlacementTool)
                    : Cursors.Arrow);
                return;
            }

            var hoverHandle = _canvasInteraction.HitTestResizeHandle(
                _currentLoaded.Template,
                ElementsTreeList.SelectedIndex,
                pos,
                surfaceSize);
            if (hoverHandle != ResizeHandle.None)
            {
                SetCanvasCursor(GetCursorForResizeHandle(hoverHandle));
                return;
            }

            var hoverIdx = _canvasInteraction.HitTestElementIndex(
                _currentLoaded.Template,
                pos,
                surfaceSize);
            SetCanvasCursor(hoverIdx >= 0 ? Cursors.SizeAll : Cursors.Arrow);
        }

        private void OnDesignerContextMenuOpened(object sender, RoutedEventArgs e)
        {
            var hasSelection = _isDesignMode && _currentLoaded != null && GetSelectedElementIndices().Count > 0;
            var hasClipboard = _isDesignMode && _currentLoaded != null &&
                               (_elementClipboard.Count > 0 || HasExternalClipboardImage());

            if (CanvasPropsMenuItem != null) CanvasPropsMenuItem.IsEnabled = hasSelection;
            if (TreePropsMenuItem != null) TreePropsMenuItem.IsEnabled = hasSelection;
            if (CanvasCopyMenuItem != null) CanvasCopyMenuItem.IsEnabled = hasSelection;
            if (CanvasPasteMenuItem != null) CanvasPasteMenuItem.IsEnabled = hasClipboard;
            if (CanvasDeleteMenuItem != null) CanvasDeleteMenuItem.IsEnabled = hasSelection;
            if (TreeCopyMenuItem != null) TreeCopyMenuItem.IsEnabled = hasSelection;
            if (TreePasteMenuItem != null) TreePasteMenuItem.IsEnabled = hasClipboard;
            if (TreeDeleteMenuItem != null) TreeDeleteMenuItem.IsEnabled = hasSelection;
            PopulateMoveToLayerContextMenus();
        }

        private void OnElementsTreeMouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null || ElementsTreeList.SelectedIndex < 0) return;
            OpenSelectedElementPropertiesDialog();
            e.Handled = true;
        }

        private void OnOpenElementPropertiesClick(object sender, RoutedEventArgs e)
        {
            OpenSelectedElementPropertiesDialog();
        }

        internal ElementPropertiesDialog? CreateElementPropertiesDialogForTest()
        {
            if (!_isDesignMode || _currentLoaded == null || ElementsTreeList.SelectedIndex < 0) return null;
            var idx = ElementsTreeList.SelectedIndex;
            if (idx >= _currentLoaded.Template.Elements.Count) return null;
            return new ElementPropertiesDialog(
                _currentLoaded.Template,
                idx,
                _fontChecker,
                onBeforeMutate: () => _undoRedo.PushSnapshot(_currentLoaded.Template),
                onMutated: () =>
                {
                    RefreshDataSourcesList();
                    RefreshElementsTree(idx);
                    SyncPropertyInspectorFromSelection();
                    RefreshLivePreview();
                    UpdateUndoRedoButtonStates();
                    RefreshTemplateTabsBar();
                },
                onReplaceImage: () =>
                {
                    var dlg = new OpenFileDialog { Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp" };
                    return dlg.ShowDialog(this) == true && ReplaceSelectedImageAssetFromFile(dlg.FileName);
                },
                sampleManualValues: _currentLoaded.RuntimeState.LastManualValues,
                runtimeState: _currentLoaded.RuntimeState,
                onRuntimeStateChanged: RefreshSerialDisplayFromRuntimeState,
                onResetSerialProgress: ResetSerialProgressForField,
                globalDataSources: _globalDataSourceDoc);
        }

        private (bool Success, string? ErrorMessage) ResetSerialProgressForField(string fieldId)
        {
            if (_currentLoaded == null || string.IsNullOrWhiteSpace(fieldId))
            {
                return (false, "当前未加载模板或流水号字段无效。");
            }

            if (string.IsNullOrWhiteSpace(_currentFilePath))
            {
                _currentLoaded.RuntimeState.SerialProgressMap.Remove(fieldId);
                RefreshSerialDisplayFromRuntimeState();
                return (true, null);
            }

            var targetPath = _currentFilePath;
            try
            {
                using var _ = _lockProvider.AcquireAsync(targetPath, TimeSpan.FromSeconds(10), default).GetAwaiter().GetResult();
                var diskLoaded = _repository.LoadAsync(targetPath, default).GetAwaiter().GetResult();
                if (diskLoaded.Template.TemplateId != _currentLoaded.Template.TemplateId)
                {
                    return (false, "磁盘模板标识已变更，无法重置流水号进度，请重新打开模板。");
                }

                var updatedState = DesignerTemplateSaveService.ReconcileRuntimeState(_currentLoaded.Template, diskLoaded.RuntimeState);
                updatedState.SerialProgressMap.Remove(fieldId);

                _repository.SaveRuntimeStateAtomicAsync(targetPath, updatedState, default).GetAwaiter().GetResult();
                _currentLoaded.RuntimeState = updatedState;
                RefreshSerialDisplayFromRuntimeState();
                StatusBarText.Text = "已原子重置流水号进度。";
                return (true, null);
            }
            catch (LabelCraftException ex)
            {
                _logger.LogError("SerialReset", ex.ErrorCode.ToString(), "立即重置流水号进度失败。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(ex.ErrorCode, ex.Message);
                return (false, safeMsg);
            }
            catch (Exception ex)
            {
                _logger.LogError("SerialReset", LabelCraftErrorCode.SerialStateWriteFailed.ToString(), "立即重置流水号进度发生异常。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(LabelCraftErrorCode.SerialStateWriteFailed, null);
                return (false, safeMsg);
            }
        }

        private void OpenSelectedElementPropertiesDialog()
        {
            if (!_isDesignMode || _currentLoaded == null || ElementsTreeList.SelectedIndex < 0) return;
            var dlg = CreateElementPropertiesDialogForTest();
            if (dlg == null) return;
            if (!_suppressModalDialogs)
            {
                dlg.Owner = this;
                dlg.ShowDialog();
            }
        }

        private void OnContextMenuCopyClick(object sender, RoutedEventArgs e)
            => TryHandleDesignerCopyKey(isTextInputFocused: false);

        private void OnContextMenuPasteClick(object sender, RoutedEventArgs e)
            => TryHandleDesignerPasteKey(isTextInputFocused: false);

        private void OnContextMenuDeleteClick(object sender, RoutedEventArgs e)
            => TryHandleDesignerDeleteKey(isTextInputFocused: false);

        private void OnDesignerCanvasMouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            var surfaceSize = new CanvasSize(DesignerCanvasImage.ActualWidth, DesignerCanvasImage.ActualHeight);
            var pos = e.GetPosition(DesignerCanvasImage);

            if (_isDraggingMeasureRuler)
            {
                var lockAxis = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                TryHandleMeasureToolMouseMove(new CanvasPoint(pos.X, pos.Y), surfaceSize, lockAxis);
                return;
            }

            if (_isDragDrawing)
            {
                var isShift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                var isAlt = (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt;
                TryUpdateDragDraw(new CanvasPoint(pos.X, pos.Y), surfaceSize, isShift, isAlt);
                return;
            }

            if (!_canvasInteraction.IsInteracting)
            {
                UpdateDesignerCanvasHoverCursor(new CanvasPoint(pos.X, pos.Y), surfaceSize);
                return;
            }

            var move = _canvasInteraction.PointerMove(
                _currentLoaded.Template,
                _isDesignMode,
                new CanvasPoint(pos.X, pos.Y),
                surfaceSize,
                isShiftPressed: (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift);

            if (move.Moved)
            {
                CancelPendingInlineTextEdit();
                SyncPropertyInspectorFromSelection();
                UpdateCanvasSelectionOverlay();
                RefreshLivePreview();
                StatusBarText.Text = move.ActiveHandle != ResizeHandle.None
                    ? $"缩放元素：X={move.NewXMm:0.##} mm, Y={move.NewYMm:0.##} mm, W={move.NewWidthMm:0.##} mm, H={move.NewHeightMm:0.##} mm"
                    : $"拖动元素：X={move.NewXMm:0.##} mm, Y={move.NewYMm:0.##} mm";
            }
        }

        private void OnDesignerCanvasMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDesignMode) return;
            if (TryHandleMeasureToolLeftUp())
            {
                e.Handled = true;
                return;
            }
            if (_isDragDrawing)
            {
                var surfaceSize = new CanvasSize(DesignerCanvasImage.ActualWidth, DesignerCanvasImage.ActualHeight);
                var pos = e.GetPosition(DesignerCanvasImage);
                var isShift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                var isAlt = (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt;
                TryCompleteDragDraw(new CanvasPoint(pos.X, pos.Y), surfaceSize, isShift, isAlt);
                e.Handled = true;
                return;
            }
            CompleteCanvasDrag();
            e.Handled = true;
        }

        private void OnDesignerCanvasLostMouseCapture(object sender, MouseEventArgs e)
        {
            if (_isDraggingMeasureRuler)
            {
                TryHandleMeasureToolLeftUp();
                return;
            }
            if (_isDragDrawing)
            {
                CancelDragDraw(updateStatus: true);
                CancelPendingPlacement(updateStatus: false);
                return;
            }
            if (_isDesignMode && _canvasInteraction.IsInteracting)
            {
                CompleteCanvasDrag();
            }
        }

        private void OnDesignerCanvasSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateCanvasSelectionOverlay();
            RefreshDesignerGridOverlay();
            RefreshDesignerRulers();
        }

        internal void CompleteCanvasDrag()
        {
            PointerUpResult up;
            if (_currentLoaded == null)
            {
                _canvasInteraction.CancelInteraction();
                up = new PointerUpResult(Committed: false, ElementIndex: -1);
            }
            else
            {
                up = _canvasInteraction.PointerUp(_currentLoaded.Template, _undoRedo);
            }

            if (IsCanvasMouseCaptured)
            {
                ReleaseCanvasMouseCapture();
            }

            SetCanvasCursor(Cursors.Arrow);

            if (up.Committed && _currentLoaded != null && up.ElementIndex >= 0 && up.ElementIndex < _currentLoaded.Template.Elements.Count)
            {
                CancelPendingInlineTextEdit();
                var el = _currentLoaded.Template.Elements[up.ElementIndex];
                if (up.WasResize && el is BarcodeElement bc && bc.XDimensionMm.HasValue && bc.XDimensionMm.Value > 0)
                {
                    SyncBarcodeXDimensionAfterCanvasResize(bc, up.CompletedHandle);
                }
                RefreshElementsTree(up.ElementIndex);
                RefreshLivePreview();
                UpdateUndoRedoButtonStates();
                StatusBarText.Text = up.WasResize
                    ? $"已缩放元素：X={el.XMm:0.##} mm, Y={el.YMm:0.##} mm, W={el.WidthMm:0.##} mm, H={el.HeightMm:0.##} mm"
                    : $"已移动元素至 X={el.XMm:0.##} mm, Y={el.YMm:0.##} mm";
            }
            else
            {
                UpdateDesignOverflowVisualLayout();
                UpdateCanvasSelectionOverlay();
                if (_pendingInlineEditCandidateIndex >= 0)
                {
                    var candidateIndex = _pendingInlineEditCandidateIndex;
                    var candidateSurface = _pendingInlineEditSurfaceSize;
                    _pendingInlineEditCandidateIndex = -1;
                    SchedulePendingInlineTextEdit(candidateIndex, candidateSurface);
                }
            }
        }

        internal void CancelActiveCanvasInteraction()
        {
            if (!_canvasInteraction.IsInteracting) return;
            _canvasInteraction.CancelInteraction(_currentLoaded?.Template, revert: true);
            if (IsCanvasMouseCaptured)
            {
                ReleaseCanvasMouseCapture();
            }
            SetCanvasCursor(Cursors.Arrow);
            RefreshElementsTree();
            RefreshLivePreview();
            StatusBarText.Text = "已取消画布编辑操作。";
        }

        internal void RefreshInstalledPrintersPreservingSelectionForTest() => RefreshInstalledPrintersPreservingSelection();

        private void OnPrinterComboDropDownOpened(object sender, EventArgs e)
        {
            RefreshInstalledPrintersPreservingSelection();
        }

        private List<string> RefreshInstalledPrintersPreservingSelection()
        {
            _isInitialPrinterDiscoveryPending = false;
            Interlocked.Increment(ref _printerListDiscoveryVersion);
            Interlocked.Increment(ref _printerStatusQueryVersion);
            var previousSelected = PrinterCombo.SelectedItem as string;
            var fresh = (_installedPrintersProvider() ?? Array.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            _isBindingTemplate = true;
            try
            {
                PrinterCombo.Items.Clear();
                foreach (var printer in fresh)
                {
                    PrinterCombo.Items.Add(printer);
                }

                if (!string.IsNullOrWhiteSpace(previousSelected) &&
                    fresh.Any(p => string.Equals(p, previousSelected, StringComparison.OrdinalIgnoreCase)))
                {
                    PrinterCombo.SelectedItem = fresh.First(p => string.Equals(p, previousSelected, StringComparison.OrdinalIgnoreCase));
                }
                else if (PrinterCombo.Items.Count > 0)
                {
                    PrinterCombo.SelectedIndex = 0;
                }
                else
                {
                    PrinterCombo.SelectedIndex = -1;
                }
            }
            finally
            {
                _isBindingTemplate = false;
            }

            UpdateSelectedPrinterStatusDisplay();
            return fresh;
        }

        private void OnPrinterChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isBindingTemplate) return;

            var printerName = PrinterCombo.SelectedItem as string;
            if (!string.IsNullOrWhiteSpace(printerName) && _currentLoaded != null)
            {
                TryRememberPrinterForTemplate(_currentLoaded.Template.TemplateId.ToString("N"), printerName);
            }

            UpdateSelectedPrinterStatusDisplay();
        }

        private PrinterStatusInfo UpdateSelectedPrinterStatusDisplay()
        {
            if (_isInitialPrinterDiscoveryPending && PrinterCombo.Items.Count == 0)
            {
                PrinterStatusText.Text = "正在后台检测本机打印机…";
                PrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139));
                return new PrinterStatusInfo
                {
                    PrinterName = string.Empty,
                    IsOnline = false,
                    HasError = false,
                    StatusText = "正在后台检测本机打印机…"
                };
            }

            Interlocked.Increment(ref _printerStatusQueryVersion);
            var printerName = PrinterCombo.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(printerName))
            {
                PrinterStatusText.Text = PrinterCombo.Items.Count == 0
                    ? "⚠ 未检测到可用本机打印机，请先安装打印机驱动。"
                    : "请选择本机打印机";
                PrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
                return new PrinterStatusInfo
                {
                    PrinterName = string.Empty,
                    IsOnline = false,
                    HasError = true,
                    StatusText = "未选择打印机"
                };
            }

            var status = _backend.QueryPrinterStatus(printerName);
            var media = _backend.QueryPrinterMedia(printerName);
            ApplyPrinterStatusDisplay(status, media);
            return status;
        }

        private void ApplyPrinterStatusDisplay(PrinterStatusInfo status, PrinterMediaInfo media)
        {
            if (!media.IsAvailable)
            {
                PrinterStatusText.Text = $"⚠ 打印机不可用（{status.StatusText}），请重新选择本机打印机。";
                PrinterStatusText.Foreground = new SolidColorBrush(Color.FromRgb(220, 38, 38));
                return;
            }

            DriverPaperVisualLevel level;
            if (_currentLoaded != null)
            {
                var paperCheck = PageSetupService.EvaluateDriverPaperMatch(_currentLoaded.Template.Page, media);
                var formatted = PageSetupService.FormatCompactPrinterStatus(
                    status,
                    media,
                    paperCheck,
                    includeMatchedSuffix: false);
                PrinterStatusText.Text = formatted.Text;
                level = formatted.Level;
            }
            else if (media.PrintChannel == PrintChannelKind.TsplRaw || media.PrintChannel == PrintChannelKind.ZplRaw)
            {
                var channelLabel = media.PrintChannel == PrintChannelKind.TsplRaw ? "TSPL" : "ZPL";
                var dpiPart = media.DpiX > 0 ? $" ({media.DpiX} dpi)" : string.Empty;
                PrinterStatusText.Text = $"状态：{status.StatusText} · 预计 {channelLabel} 原生直发{dpiPart}";
                level = (status.HasError || status.IsOutOfPaper || !status.IsOnline)
                    ? DriverPaperVisualLevel.Warning
                    : DriverPaperVisualLevel.Ok;
            }
            else
            {
                PrinterStatusText.Text = media.PaperSizeAvailable
                    ? $"状态：{status.StatusText} · 驱动纸张：{media.PaperWidthMm:0.#}×{media.PaperHeightMm:0.#} mm ({media.DpiX} dpi)"
                    : $"状态：{status.StatusText} · ⚠ 无法获取驱动纸张尺寸";
                level = (status.HasError || status.IsOutOfPaper || !status.IsOnline || !media.PaperSizeAvailable)
                    ? DriverPaperVisualLevel.Warning
                    : DriverPaperVisualLevel.Ok;
            }

            PrinterStatusText.Foreground = level switch
            {
                DriverPaperVisualLevel.Error => new SolidColorBrush(Color.FromRgb(220, 38, 38)),
                DriverPaperVisualLevel.Warning => new SolidColorBrush(Color.FromRgb(180, 83, 9)),
                DriverPaperVisualLevel.Info => new SolidColorBrush(Color.FromRgb(29, 78, 216)),
                _ => new SolidColorBrush(Color.FromRgb(21, 128, 61))
            };
        }

        private void OnPrintModeChanged(object sender, RoutedEventArgs e)
        {
            if (FixedQtyPanel == null || SerialQtyPanel == null) return;
            var isSerial = ModeSerialRadio.IsChecked == true;
            FixedQtyPanel.Visibility = isSerial ? Visibility.Collapsed : Visibility.Visible;
            SerialQtyPanel.Visibility = isSerial ? Visibility.Visible : Visibility.Collapsed;
            RefreshLivePreview();
        }

        private void OnPreviewClick(object sender, RoutedEventArgs e)
        {
            if (_currentLoaded == null) return;
            var inputs = CollectCurrentManualInputs();
            var validated = DailyPrintWorkbenchService.TryBuildValidatedPlan(
                _currentLoaded.Template,
                ModeSerialRadio.IsChecked == true,
                inputs,
                FixedQtyBox.Text,
                SerialStartBox.Text,
                SerialCountBox.Text,
                CopiesPerSerialBox.Text,
                _currentLoaded.RuntimeState,
                SerialRuleConfirmedCheck.IsChecked == true,
                _clock.Now,
                CollectAdditionalSerialStartTexts());
            if (!validated.IsValid || validated.Plan == null)
            {
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(validated.ErrorCode, validated.ErrorMessage);
                ShowNotification(safeMsg, $"无法预览 ({validated.ErrorCode})", MessageBoxImage.Warning);
                StatusBarText.Text = $"无法预览（{validated.ErrorCode}）：{safeMsg}";
                return;
            }

            try
            {
                ReloadGlobalDataSources();
                var projected = GlobalDataSourceResolver.Project(_currentLoaded.Template, _currentLoaded.RuntimeState, _globalDataSourceDoc);
                if (projected.MissingReferences.Count > 0)
                {
                    var missIssues = GlobalDataSourceResolver.BuildMissingValidationIssues(projected.MissingReferences);
                    var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(missIssues[0].ErrorCode, missIssues[0].Message);
                    ShowNotification(safeMsg, $"无法预览 ({missIssues[0].ErrorCode})", MessageBoxImage.Warning);
                    StatusBarText.Text = $"无法预览（{missIssues[0].ErrorCode}）：{safeMsg}";
                    return;
                }

                var expanded = _expander.Expand(projected.EffectiveTemplate, projected.EffectiveRuntimeState, validated.Plan, _clock).ToList();
                PreviewDialogAttemptCountForTest++;
                if (_suppressModalDialogs) return;
                var win = new SerialPreviewWindow(
                    projected.EffectiveTemplate,
                    expanded,
                    _currentLoaded.Assets,
                    _renderer,
                    QuerySelectedPrinterMediaSafely()) { Owner = this };
                win.ShowDialog();
            }
            catch (LabelCraftException ex)
            {
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(ex.ErrorCode, ex.Message);
                ShowNotification(safeMsg, $"无法预览 ({ex.ErrorCode})", MessageBoxImage.Warning);
            }
        }

        private async void OnPrintClick(object sender, RoutedEventArgs e)
        {
            if (_isPrinting) return;
            PrintTriggerAttemptCountForTest++;
            try
            {
                if (_isDesignMode && !_suppressModalDialogs && _currentLoaded != null)
                {
                    var isUnsaved = string.IsNullOrWhiteSpace(_currentFilePath) ||
                        (!string.IsNullOrEmpty(_loadedDesignFingerprint) &&
                         !string.Equals(
                             DesignerTemplateSaveService.ComputeDesignFingerprint(_currentLoaded.Template, _currentLoaded.Assets),
                             _loadedDesignFingerprint,
                             StringComparison.Ordinal));
                    var initialCopies = int.TryParse(FixedQtyBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var c) && c > 0 ? c : 1;
                    // Pass cached printer list so the print dialog opens immediately; live printer list and driver status refresh asynchronously inside the dialog.
                    var cachedPrinters = PrinterCombo.Items.Cast<object>()
                        .Select(item => item?.ToString())
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .Select(p => p!)
                        .ToList();

                    var dlg = new PrintOptionsDialog(
                        _currentLoaded.Template,
                        cachedPrinters,
                        PrinterCombo.SelectedItem as string,
                        initialCopies,
                        isUnsaved,
                        _backend,
                        OpenPrinterPreferencesSafe,
                        _installedPrintersProvider)
                    {
                        Owner = this
                    };

                    if (dlg.ShowDialog() != true)
                    {
                        SyncMainWindowPrinterList(dlg.LatestPrinters, dlg.HasRefreshedPrinters, refreshStatus: true);
                        return;
                    }

                    SyncMainWindowPrinterList(dlg.LatestPrinters, dlg.HasRefreshedPrinters, refreshStatus: string.IsNullOrWhiteSpace(dlg.SelectedPrinter));
                    ApplyDesignPrintDialogSelection(dlg.SelectedPrinter, dlg.SelectedCopies);
                }

                await ExecutePrintAsync();
            }
            catch (Exception ex)
            {
                HandleUnexpectedPrintEntryException(ex);
            }
        }

        internal void SyncMainWindowPrinterListForTest(IReadOnlyList<string>? latestPrinters, bool hasRefreshedPrinters)
            => SyncMainWindowPrinterList(latestPrinters, hasRefreshedPrinters, refreshStatus: true);

        private void SyncMainWindowPrinterList(IReadOnlyList<string>? latestPrinters, bool hasRefreshedPrinters, bool refreshStatus = true)
        {
            if (!hasRefreshedPrinters) return;

            var wasPendingDiscovery = _isInitialPrinterDiscoveryPending;
            _isInitialPrinterDiscoveryPending = false;
            Interlocked.Increment(ref _printerListDiscoveryVersion);

            var normalized = (latestPrinters ?? Array.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var existing = PrinterCombo.Items.Cast<object>()
                .Select(item => item?.ToString() ?? string.Empty)
                .ToList();
            if (existing.Count == normalized.Count &&
                existing.SequenceEqual(normalized, StringComparer.OrdinalIgnoreCase))
            {
                if (refreshStatus && wasPendingDiscovery)
                {
                    UpdateSelectedPrinterStatusDisplay();
                }
                return;
            }

            var previousSelected = PrinterCombo.SelectedItem as string;
            _isBindingTemplate = true;
            try
            {
                PrinterCombo.Items.Clear();
                foreach (var printer in normalized)
                {
                    PrinterCombo.Items.Add(printer);
                }

                if (!string.IsNullOrWhiteSpace(previousSelected) &&
                    normalized.Any(p => string.Equals(p, previousSelected, StringComparison.OrdinalIgnoreCase)))
                {
                    PrinterCombo.SelectedItem = normalized.First(p => string.Equals(p, previousSelected, StringComparison.OrdinalIgnoreCase));
                }
                else if (PrinterCombo.Items.Count > 0)
                {
                    PrinterCombo.SelectedIndex = 0;
                }
                else
                {
                    PrinterCombo.SelectedIndex = -1;
                }
            }
            finally
            {
                _isBindingTemplate = false;
            }

            var newSelected = PrinterCombo.SelectedItem as string;
            var selectionChanged = !string.Equals(previousSelected, newSelected, StringComparison.OrdinalIgnoreCase);
            if (refreshStatus && (wasPendingDiscovery || selectionChanged))
            {
                UpdateSelectedPrinterStatusDisplay();
            }
        }

        internal void ApplyDesignPrintDialogSelection(string selectedPrinter, int copies)
        {
            if (!string.IsNullOrWhiteSpace(selectedPrinter))
            {
                _isInitialPrinterDiscoveryPending = false;
                Interlocked.Increment(ref _printerListDiscoveryVersion);

                var matched = PrinterCombo.Items.Cast<object>()
                    .Select(item => item?.ToString())
                    .FirstOrDefault(p => string.Equals(p, selectedPrinter, StringComparison.OrdinalIgnoreCase));
                if (matched == null)
                {
                    PrinterCombo.Items.Add(selectedPrinter);
                    matched = selectedPrinter;
                }

                var previousSelected = PrinterCombo.SelectedItem as string;
                PrinterCombo.SelectedItem = matched;
                if (string.Equals(previousSelected, matched, StringComparison.Ordinal))
                {
                    if (_currentLoaded != null)
                    {
                        TryRememberPrinterForTemplate(_currentLoaded.Template.TemplateId.ToString("N"), matched);
                    }
                    UpdateSelectedPrinterStatusDisplay();
                }
            }

            if (copies > 0)
            {
                ModeFixedRadio.IsChecked = true;
                FixedQtyBox.Text = copies.ToString(CultureInfo.InvariantCulture);
            }
        }

        private void HandleUnexpectedPrintEntryException(Exception ex)
        {
            _logger.LogError("DailyWorkbench", LabelCraftErrorCode.InternalError.ToString(), "打印入口发生未预期异常。", ex);
            var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(LabelCraftErrorCode.InternalError, null);
            ShowNotification(safeMsg, $"打印失败 ({LabelCraftErrorCode.InternalError})", MessageBoxImage.Error);
            StatusBarText.Text = $"打印失败（{LabelCraftErrorCode.InternalError}）：{safeMsg}";
        }

        internal void ScheduleRevalidatePrintForTest()
            => ScheduleRevalidatePrint();

        private void ScheduleRevalidatePrint()
        {
            _ = Dispatcher.BeginInvoke(new Action(() => _ = ExecuteRevalidatePrintSafeAsync()));
        }

        internal async System.Threading.Tasks.Task ExecuteRevalidatePrintSafeAsync()
        {
            if (_isPrinting) return;
            try
            {
                await ExecutePrintAsync();
            }
            catch (Exception ex)
            {
                HandleUnexpectedPrintEntryException(ex);
            }
        }

        internal System.Threading.Tasks.Task<PrintPipelineResult?> TriggerShortcutF9ForTestAsync()
        {
            if (_isPrinting)
            {
                return System.Threading.Tasks.Task.FromResult<PrintPipelineResult?>(null);
            }

            return ExecutePrintAsync();
        }

        internal async System.Threading.Tasks.Task<PrintPipelineResult?> ExecutePrintAsync(System.Threading.CancellationToken ct = default)
        {
            if (_isPrinting)
            {
                return null;
            }

            _isPrinting = true;
            PrintNowBtn.IsEnabled = false;
            if (DesignerPrintBtn != null) DesignerPrintBtn.IsEnabled = false;
            var revalidateRequested = false;
            try
            {
                LastNotificationMessage = null;
                LastValidationIssues = Array.Empty<ValidationIssue>();
                LastValidationSummary = null;

                if (_currentLoaded == null)
                {
                    ShowNotification("请先新建或打开一个 .lcf / .albl 模板文件后再发起打印。", "提示", MessageBoxImage.Information);
                    StatusBarText.Text = "打印已拦截：请先新建或打开一个模板。";
                    return null;
                }

                var isUnsavedFile = string.IsNullOrWhiteSpace(_currentFilePath);
                var hasUnsavedDesignChanges = !string.IsNullOrEmpty(_loadedDesignFingerprint) &&
                    !string.Equals(
                        DesignerTemplateSaveService.ComputeDesignFingerprint(_currentLoaded.Template, _currentLoaded.Assets),
                        _loadedDesignFingerprint,
                        StringComparison.Ordinal);

                var useInMemoryDesignDraft = _isDesignMode && (isUnsavedFile || hasUnsavedDesignChanges);
                if (!_isDesignMode)
                {
                    if (isUnsavedFile)
                    {
                        ShowNotification("请先保存或打开一个 .lcf / .albl 模板文件后再发起打印。", "提示", MessageBoxImage.Information);
                        StatusBarText.Text = "打印已拦截：请先打开一个 .lcf / .albl 模板文件。";
                        return null;
                    }

                    if (hasUnsavedDesignChanges)
                    {
                        const string unsavedMsg = "模板存在未保存的设计或页面设置修改，请先保存模板后再发起打印。";
                        ShowNotification(unsavedMsg, "请先保存模板", MessageBoxImage.Warning);
                        StatusBarText.Text = $"打印已拦截：{unsavedMsg}";
                        return new PrintPipelineResult
                        {
                            Submitted = false,
                            ErrorCode = LabelCraftErrorCode.None,
                            ErrorMessage = unsavedMsg
                        };
                    }
                }

                var templatePath = _currentFilePath ?? string.Empty;
                var templateSession = _templateSessionVersion;

                bool IsSameTemplateActive() =>
                    _templateSessionVersion == templateSession &&
                    string.Equals(_currentFilePath ?? string.Empty, templatePath, StringComparison.OrdinalIgnoreCase);

                var inputs = CollectCurrentManualInputs();
                var validated = DailyPrintWorkbenchService.TryBuildValidatedPlan(
                    _currentLoaded.Template,
                    ModeSerialRadio.IsChecked == true,
                    inputs,
                    FixedQtyBox.Text,
                    SerialStartBox.Text,
                    SerialCountBox.Text,
                    CopiesPerSerialBox.Text,
                    _currentLoaded.RuntimeState,
                    SerialRuleConfirmedCheck.IsChecked == true,
                    _clock.Now,
                    CollectAdditionalSerialStartTexts());

                var selectedPrinter = PrinterCombo.SelectedItem as string ?? string.Empty;
                var currentMedia = !string.IsNullOrWhiteSpace(selectedPrinter)
                    ? _backend.QueryPrinterMedia(selectedPrinter)
                    : new PrinterMediaInfo { PrinterName = string.Empty, IsAvailable = false, PaperSizeAvailable = false };

                if (!validated.IsValid || validated.Plan == null)
                {
                    var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(validated.ErrorCode, validated.ErrorMessage);
                    var issue = new ValidationIssue
                    {
                        ErrorCode = validated.ErrorCode,
                        FieldName = validated.FieldName,
                        Message = safeMsg
                    };
                    var invalidResult = new PrintPipelineResult
                    {
                        Submitted = false,
                        ErrorCode = validated.ErrorCode,
                        ErrorMessage = safeMsg
                    };
                    invalidResult.ValidationIssues.Add(issue);
                    revalidateRequested = ShowValidationAlerts(invalidResult.ValidationIssues, _currentLoaded.Template, currentMedia, templatePath);
                    StatusBarText.Text = $"打印已拦截（{validated.ErrorCode}）：{safeMsg}";
                    return invalidResult;
                }

                var printerName = selectedPrinter;
                PrintPipelineResult result;
                try
                {
                    var effectiveGlobalStorePath = !string.IsNullOrWhiteSpace(_globalDataSourceStorePath)
                        ? _globalDataSourceStorePath
                        : _configService.Load().GlobalDataSourceStorePath;
                    result = await _pipeline.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = useInMemoryDesignDraft ? string.Empty : templatePath,
                        InMemoryTemplate = useInMemoryDesignDraft ? _currentLoaded : null,
                        GlobalDataSourceStorePath = effectiveGlobalStorePath,
                        InMemoryGlobalDataSources = useInMemoryDesignDraft ? _globalDataSourceDoc : null,
                        PrinterName = printerName,
                        Plan = validated.Plan,
                        PersistManualInputs = !useInMemoryDesignDraft
                    }, ct);
                    if (result.Submitted || result.SerialProgressPersisted)
                    {
                        ReloadGlobalDataSources();
                        RefreshDataSourcesList();
                    }
                }
                catch (OperationCanceledException ex)
                {
                    var canceledEx = ex as PrintPipelineCanceledException;
                    var serialPersisted = canceledEx?.SerialProgressPersisted == true;
                    var submissionAttempted = canceledEx?.SubmissionAttempted == true;

                    if (serialPersisted || submissionAttempted)
                    {
                        var safeCanceledSummary = (serialPersisted, submissionAttempted) switch
                        {
                            (true, true) => "打印提交已取消，队列提交结果不确定，流水号进度已保存且不自动回退。",
                            (false, true) => "打印提交已取消，队列提交结果不确定，请检查打印机队列以防重复打印。",
                            _ => "打印已取消，未提交至打印队列，但流水号进度已保存且不自动回退。"
                        };
                        var logDetail = (serialPersisted, submissionAttempted) switch
                        {
                            (true, true) => "流水号进度落盘后打印队列提交被取消。",
                            (false, true) => "已进入打印队列提交后被取消（未涉及流水号进度落盘）。",
                            _ => "流水号进度落盘后在进入打印队列提交前被取消。"
                        };
                        _logger.LogError("DailyWorkbench", LabelCraftErrorCode.SpoolerSubmitFailed.ToString(), logDetail, ex);

                        if (IsSameTemplateActive())
                        {
                            var reloadFailed = false;
                            if (serialPersisted)
                            {
                                try
                                {
                                    var reloaded = await _repository.LoadAsync(templatePath);
                                    if (!IsSameTemplateActive())
                                    {
                                        return new PrintPipelineResult
                                        {
                                            Submitted = false,
                                            ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                                            ErrorMessage = safeCanceledSummary,
                                            SerialProgressPersisted = true,
                                            SubmissionAttempted = submissionAttempted
                                        };
                                    }

                                    _currentLoaded = reloaded;
                                    _loadedDesignFingerprint = DesignerTemplateSaveService.ComputeDesignFingerprint(reloaded.Template, reloaded.Assets);
                                    RefreshSerialDisplayFromRuntimeState();
                                    RefreshLivePreview();
                                }
                                catch (Exception reloadEx)
                                {
                                    reloadFailed = true;
                                    _logger.LogError("DailyWorkbench", LabelCraftErrorCode.SpoolerSubmitFailed.ToString(), "提交取消后重载模板进度失败。", reloadEx);
                                }
                            }

                            var canceledDriverStatus = UpdateSelectedPrinterStatusDisplay();
                            string title;
                            string detail;
                            if (serialPersisted && submissionAttempted)
                            {
                                title = "打印已取消（进度已保存）";
                                detail = reloadFailed
                                    ? $"打印提交已取消，队列提交结果不确定，流水号进度已保存且不自动回退（重新加载进度失败，请重新打开模板核对最新进度并检查打印机队列；驱动状态：{canceledDriverStatus.StatusText}）"
                                    : $"打印提交已取消，队列提交结果不确定，流水号进度已保存且不自动回退，已重新加载最新进度；如需补打请核对打印机队列后手动调整起始号。（驱动状态：{canceledDriverStatus.StatusText}）";
                            }
                            else if (submissionAttempted)
                            {
                                title = "打印已取消（请检查打印机队列）";
                                detail = $"打印提交已取消，队列提交结果不确定，请检查打印机队列后再决定是否重新打印。（流水号进度未发生变化；驱动状态：{canceledDriverStatus.StatusText}）";
                            }
                            else
                            {
                                title = "打印已取消（进度已保存）";
                                detail = reloadFailed
                                    ? $"打印已取消，未提交至打印队列，但流水号进度已保存且不自动回退（重新加载进度失败，请重新打开模板核对最新进度；驱动状态：{canceledDriverStatus.StatusText}）"
                                    : $"打印已取消，未提交至打印队列，但流水号进度已保存且不自动回退，已重新加载最新进度；如需补打请手动调整起始号。（驱动状态：{canceledDriverStatus.StatusText}）";
                            }

                            ShowNotification(detail, title, MessageBoxImage.Warning);
                            StatusBarText.Text = detail;
                        }

                        return new PrintPipelineResult
                        {
                            Submitted = false,
                            ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                            ErrorMessage = safeCanceledSummary,
                            SerialProgressPersisted = serialPersisted,
                            SubmissionAttempted = submissionAttempted
                        };
                    }

                    const string canceledBeforeSubmitMsg = "打印已取消，未提交至打印队列，流水号进度未发生变化。";
                    _logger.LogInfo("DailyWorkbench", "打印在提交打印队列前已取消，流水号进度未发生变化。");
                    if (IsSameTemplateActive())
                    {
                        ShowNotification(canceledBeforeSubmitMsg, "打印已取消", MessageBoxImage.Information);
                        StatusBarText.Text = canceledBeforeSubmitMsg;
                    }

                    return new PrintPipelineResult
                    {
                        Submitted = false,
                        ErrorCode = LabelCraftErrorCode.None,
                        ErrorMessage = canceledBeforeSubmitMsg,
                        SerialProgressPersisted = false,
                        SubmissionAttempted = false
                    };
                }

                if (!IsSameTemplateActive())
                {
                    return result;
                }

                var driverStatus = UpdateSelectedPrinterStatusDisplay();
                var latestMedia = !string.IsNullOrWhiteSpace(printerName)
                    ? _backend.QueryPrinterMedia(printerName)
                    : new PrinterMediaInfo { PrinterName = string.Empty, IsAvailable = false, PaperSizeAvailable = false };

                if (!result.Submitted)
                {
                    // Per REQ-PRT-02 & TC-UI-06: if serial progress was already persisted before spooler rejection,
                    // NEVER roll back; reload disk state so UI reflects persisted progress accurately.
                    // Also reload on SerialConfirmationRequired so operator sees the latest locked rule & progress before re-confirming.
                    if (result.SerialProgressPersisted || result.ErrorCode == LabelCraftErrorCode.SerialConfirmationRequired)
                    {
                        try
                        {
                            var reloaded = await _repository.LoadAsync(templatePath);
                            if (!IsSameTemplateActive())
                            {
                                return result;
                            }

                            _currentLoaded = reloaded;
                            _loadedDesignFingerprint = DesignerTemplateSaveService.ComputeDesignFingerprint(reloaded.Template, reloaded.Assets);
                            RefreshSerialDisplayFromRuntimeState();
                            RefreshLivePreview();
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError("DailyWorkbench", result.ErrorCode.ToString(), "打印失败后重载模板状态失败。", ex);
                        }
                    }

                    var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(result.ErrorCode, result.ErrorMessage);
                    if (result.ValidationIssues.Count > 0 && !result.SerialProgressPersisted)
                    {
                        var sanitizedIssues = result.ValidationIssues
                            .Select(i => new ValidationIssue
                            {
                                ErrorCode = i.ErrorCode,
                                FieldName = i.FieldName,
                                ElementId = i.ElementId,
                                Message = DailyPrintWorkbenchService.SanitizeErrorMessage(i.ErrorCode, i.Message)
                            })
                            .ToList();
                        revalidateRequested = ShowValidationAlerts(sanitizedIssues, _currentLoaded?.Template, latestMedia, templatePath);
                        StatusBarText.Text = $"打印已拦截（{result.ErrorCode}）：{sanitizedIssues[0].Message}";
                    }
                    else
                    {
                        var detail = result.SerialProgressPersisted
                            ? $"发送失败（{result.ErrorCode}）：{safeMsg}（流水号进度已保存，不自动回退；驱动状态：{driverStatus.StatusText}）"
                            : $"发送失败（{result.ErrorCode}）：{safeMsg}（驱动状态：{driverStatus.StatusText}）";
                        ShowNotification(detail, $"打印失败 ({result.ErrorCode})", MessageBoxImage.Error);
                        StatusBarText.Text = detail;
                    }

                    return result;
                }

                if (useInMemoryDesignDraft)
                {
                    driverStatus = UpdateSelectedPrinterStatusDisplay();
                    StatusBarText.Text = $"设计试打已发送 {result.TotalLabelsSubmitted} 张标签到打印队列：{printerName}（当前模板尚未保存，未写入磁盘或更新流水号进度；驱动状态：{driverStatus.StatusText}）";
                    return result;
                }

                // Reload runtime state so updated serial progress and last manual values show immediately
                var reloadedSuccess = await _repository.LoadAsync(templatePath);
                if (!IsSameTemplateActive())
                {
                    return result;
                }

                _currentLoaded = reloadedSuccess;
                _loadedDesignFingerprint = DesignerTemplateSaveService.ComputeDesignFingerprint(reloadedSuccess.Template, reloadedSuccess.Assets);
                if (!string.IsNullOrWhiteSpace(printerName))
                {
                    TryRememberPrinterForTemplate(reloadedSuccess.Template.TemplateId.ToString("N"), printerName);
                }
                BindLoadedTemplateToUi();
                driverStatus = UpdateSelectedPrinterStatusDisplay();
                StatusBarText.Text = $"已发送 {result.TotalLabelsSubmitted} 张标签到打印队列：{printerName}（驱动状态：{driverStatus.StatusText}）";
                return result;
            }
            finally
            {
                _isPrinting = false;
                PrintNowBtn.IsEnabled = true;
                if (DesignerPrintBtn != null) DesignerPrintBtn.IsEnabled = true;
                if (revalidateRequested)
                {
                    ScheduleRevalidatePrint();
                }
            }
        }

        private void ShowNotification(string message, string title, MessageBoxImage icon)
        {
            LastNotificationMessage = message;
            if (!_suppressModalDialogs)
            {
                MessageBox.Show(this, message, title, MessageBoxButton.OK, icon);
            }
        }

        private bool ShowValidationAlerts(
            IReadOnlyList<ValidationIssue> issues,
            LabelTemplate? template = null,
            PrinterMediaInfo? printerMedia = null,
            string? templatePath = null)
        {
            LastValidationIssues = issues;
            LastValidationSummary = ValidationAlertService.BuildSummary(
                issues,
                template ?? _currentLoaded?.Template,
                printerMedia,
                templatePath ?? _currentFilePath);
            LastNotificationMessage = LastValidationSummary.Cards.Count > 0
                ? LastValidationSummary.Cards[0].Message
                : (issues.Count > 0 ? issues[0].Message : null);

            if (_suppressModalDialogs)
            {
                return false;
            }

            var printerName = PrinterCombo.SelectedItem as string ?? string.Empty;
            var alert = new ValidationAlertWindow(
                LastValidationSummary,
                onOpenPrinterPreferences: () => OpenPrinterPreferencesSafe(printerName),
                onRecheckFilePermission: () => ValidationAlertService.CheckTemplateFileWritable(templatePath ?? _currentFilePath))
            {
                Owner = this
            };

            alert.ShowDialog();
            if (alert.RequestedAction == ValidationAlertDialogAction.LocateTarget && alert.SelectedTargetCard != null)
            {
                LocateValidationTarget(alert.SelectedTargetCard);
                return false;
            }

            return alert.RequestedAction == ValidationAlertDialogAction.RevalidateAndPrint;
        }

        internal UIElement? LocateValidationTargetForTest(ValidationAlertCard card)
            => LocateValidationTarget(card);

        internal FileWriteCheckResult RecheckTemplateFilePermissionForTest()
            => ValidationAlertService.CheckTemplateFileWritable(_currentFilePath);

        private UIElement? LocateValidationTarget(ValidationAlertCard card)
        {
            if (card == null) return null;

            if (!string.IsNullOrWhiteSpace(card.TargetFieldId) &&
                _manualInputBoxes.TryGetValue(card.TargetFieldId, out var manualBox))
            {
                manualBox.Focus();
                manualBox.SelectAll();
                StatusBarText.Text = $"已定位到输入项：{card.TargetFieldName ?? card.TargetFieldId}";
                return manualBox;
            }

            if (string.Equals(card.TargetFieldName, "打印份数", StringComparison.Ordinal))
            {
                FixedQtyBox.Focus();
                FixedQtyBox.SelectAll();
                StatusBarText.Text = "已定位到输入项：打印份数";
                return FixedQtyBox;
            }

            if (string.Equals(card.TargetFieldName, "流水号个数", StringComparison.Ordinal))
            {
                SerialCountBox.Focus();
                SerialCountBox.SelectAll();
                StatusBarText.Text = "已定位到输入项：流水号个数";
                return SerialCountBox;
            }

            if (string.Equals(card.TargetFieldName, "每号份数", StringComparison.Ordinal))
            {
                CopiesPerSerialBox.Focus();
                CopiesPerSerialBox.SelectAll();
                StatusBarText.Text = "已定位到输入项：每号份数";
                return CopiesPerSerialBox;
            }

            if (card.ErrorCode == LabelCraftErrorCode.SerialLimitExceeded ||
                card.ErrorCode == LabelCraftErrorCode.SerialConfirmationRequired ||
                (card.ErrorCode == LabelCraftErrorCode.QuantityInvalid && ModeSerialRadio.IsChecked == true))
            {
                TextBox targetSerialBox = SerialStartBox;
                if (!string.IsNullOrWhiteSpace(card.TargetFieldName) && _currentLoaded != null)
                {
                    var matchedField = _currentLoaded.Template.Fields.FirstOrDefault(f =>
                        f.SourceType == FieldSourceType.SerialNumber &&
                        string.Equals(f.DisplayName, card.TargetFieldName, StringComparison.Ordinal));
                    if (matchedField != null)
                    {
                        targetSerialBox = GetSerialStartBox(matchedField.Id) ?? SerialStartBox;
                    }
                }

                targetSerialBox.Focus();
                targetSerialBox.SelectAll();
                StatusBarText.Text = !string.IsNullOrWhiteSpace(card.TargetFieldName)
                    ? $"已定位到输入项：{card.TargetFieldName} 起始号"
                    : "已定位到输入项：本次起始号";
                return targetSerialBox;
            }

            if (!string.IsNullOrWhiteSpace(card.TargetElementId) && _currentLoaded != null)
            {
                var idx = _currentLoaded.Template.Elements.FindIndex(e =>
                    string.Equals(e.Id, card.TargetElementId, StringComparison.Ordinal));
                if (idx >= 0)
                {
                    SelectSingleElement(idx);
                    StatusBarText.Text = $"已定位到模板元素：#{idx + 1} ({card.TargetElementId})";
                    return ElementsTreeList;
                }
            }

            if (card.ErrorCode == LabelCraftErrorCode.PrinterInvalid ||
                card.ErrorCode == LabelCraftErrorCode.PaperSizeUnavailable ||
                card.ErrorCode == LabelCraftErrorCode.PaperSizeMismatch)
            {
                PrinterCombo.Focus();
                StatusBarText.Text = "已定位到打印机选择框。";
                return PrinterCombo;
            }

            return null;
        }

        private void OpenPrinterPreferencesSafe(string printerName)
        {
            if (string.IsNullOrWhiteSpace(printerName))
            {
                PrinterCombo.Focus();
                return;
            }

            if (_openPrinterPreferencesAction != null)
            {
                _openPrinterPreferencesAction(printerName);
                return;
            }

            try
            {
                var safeName = printerName.Replace("\"", string.Empty);
                Process.Start(new ProcessStartInfo
                {
                    FileName = "rundll32.exe",
                    Arguments = $"printui.dll,PrintUIEntry /e /n \"{safeName}\"",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                _logger.LogError("DailyWorkbench", LabelCraftErrorCode.PrinterInvalid.ToString(), "无法打开打印机首选项窗口。", ex);
            }
        }

        internal void InvokeDailyReadOnlyGuardCheck_AddText()
        {
            OnAddTextElement(this, new RoutedEventArgs());
        }

        internal void RefreshPrinterStatusForTest() => UpdateSelectedPrinterStatusDisplay();

        internal string PrinterStatusTextForTest => PrinterStatusText.Text;

        internal PageSetupDialog CreatePageSetupDialogForTest() => CreatePageSetupDialog();

        internal bool ApplyPageSetupForTest(PageSetup page, PrintOffset offset) => ApplyPageSetup(page, offset);

        private PageSetupDialog CreatePageSetupDialog()
        {
            if (_currentLoaded == null)
            {
                throw new InvalidOperationException("当前未加载模板。");
            }

            var templateDisplayName = !string.IsNullOrWhiteSpace(_currentFilePath)
                ? Path.GetFileName(_currentFilePath)
                : _currentLoaded.Template.Name;

            return new PageSetupDialog(
                _currentLoaded.Template.Page,
                _currentLoaded.Template.CalibrationOffset,
                templateDisplayName,
                queryDriverMedia: () =>
                {
                    var printerName = PrinterCombo.SelectedItem as string ?? string.Empty;
                    return QuerySelectedPrinterMediaSafely()
                        ?? new PrinterMediaInfo { PrinterName = printerName, IsAvailable = false, PaperSizeAvailable = false };
                },
                openPrinterPreferencesAction: () =>
                {
                    var printerName = PrinterCombo.SelectedItem as string ?? string.Empty;
                    OpenPrinterPreferencesSafe(printerName);
                },
                suppressModalDialogs: _suppressModalDialogs,
                configService: _configService,
                templateElements: _currentLoaded.Template.Elements);
        }

        private PrinterMediaInfo? QuerySelectedPrinterMediaSafely()
        {
            try
            {
                var printerName = PrinterCombo.SelectedItem as string;
                if (string.IsNullOrWhiteSpace(printerName))
                {
                    return null;
                }

                return _backend.QueryPrinterMedia(printerName);
            }
            catch
            {
                return null;
            }
        }

        private bool ApplyPageSetup(PageSetup page, PrintOffset offset)
        {
            if (!_isDesignMode || _currentLoaded == null)
            {
                return false;
            }

            var validated = PageSetupService.ValidateModel(page, offset);
            if (!validated.IsValid || validated.Page == null || validated.Offset == null)
            {
                ShowNotification(validated.ErrorMessage ?? "页面设置参数无效。", "参数无效", MessageBoxImage.Warning);
                return false;
            }

            _undoRedo.PushSnapshot(_currentLoaded.Template);
            _currentLoaded.Template.Page = validated.Page;
            _currentLoaded.Template.CalibrationOffset = validated.Offset;
            BindLoadedTemplateToUi();
            var updatedPaperSummary = validated.Page.HasNonZeroMargins
                ? $"纸张 {validated.Page.TotalPaperWidthMm:0.##}×{validated.Page.TotalPaperHeightMm:0.##} mm"
                : $"整排 {validated.Page.TotalRowWidthMm:0.##} mm";
            StatusBarText.Text = $"已更新页面设置：单张 {validated.Page.LabelWidthMm:0.##}×{validated.Page.LabelHeightMm:0.##} mm，{validated.Page.Columns} 列（{updatedPaperSummary}），偏移 X:{validated.Offset.OffsetXMm:+0.##;-0.##;0} Y:{validated.Offset.OffsetYMm:+0.##;-0.##;0} mm（元素坐标不变）。";
            return true;
        }

        private void OnPageSetupClick(object sender, RoutedEventArgs e)
        {
            OpenPageSetupDialog();
        }

        private void OpenPageSetupDialog()
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            PageSetupOpenAttemptCountForTest++;
            if (_suppressModalDialogs)
            {
                return;
            }

            var dlg = CreatePageSetupDialog();
            dlg.Owner = this;
            if (dlg.ShowDialog() == true)
            {
                ApplyPageSetup(dlg.ResultPage, dlg.ResultOffset);
            }
            else
            {
                UpdateSelectedPrinterStatusDisplay();
            }
        }

        private async void OnOpenMigrationWizardClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode) return;
            MigrationOpenAttemptCountForTest++;
            if (_suppressModalDialogs)
            {
                return;
            }

            var dlg = CreateMigrationWizardDialog();
            dlg.Owner = this;
            if (dlg.ShowDialog() == true)
            {
                if (!string.IsNullOrWhiteSpace(dlg.GeneratedOutputPath))
                {
                    await OpenTemplateFileAsync(dlg.GeneratedOutputPath);
                }
                else if (dlg.GeneratedDraft != null)
                {
                    OpenMigratedDraftInNewTab(dlg.GeneratedDraft);
                }
            }
        }

        internal void OpenMigratedDraftInNewTabForTest(LoadedTemplate draft) => OpenMigratedDraftInNewTab(draft);

        private void OpenMigratedDraftInNewTab(LoadedTemplate draft)
        {
            if (draft == null) return;

            CancelActiveCanvasInteraction();
            CancelInlineTextEdit();
            SaveActiveTabState();

            _templateSessionVersion++;
            _currentLoaded = draft;
            _currentFilePath = null;
            _loadedDesignFingerprint = null;
            _undoRedo = new UndoRedoManager();
            _canvasZoomFactor = null;
            BindLoadedTemplateToUi();

            var newTab = new OpenTemplateTab
            {
                Loaded = _currentLoaded,
                FilePath = null,
                LoadedDesignFingerprint = null,
                UndoRedo = _undoRedo,
                IsInitialDefaultDemo = false
            };

            if (_openTabs.Count == 1 && _openTabs[0].IsInitialDefaultDemo && _openTabs[0].FilePath == null)
            {
                _openTabs[0] = newTab;
                _activeTabIndex = 0;
            }
            else
            {
                _openTabs.Add(newTab);
                _activeTabIndex = _openTabs.Count - 1;
            }

            UpdateWindowTitle();
            RefreshDesignerCanvasZoomLayout();
            RefreshTemplateTabsBar();
            StatusBarText.Text = $"已导入迁移草稿至编辑区：{newTab.DisplayTitle}（未保存，按 Ctrl+S 可保存）。";
        }

        internal MigrationWizardDialog CreateMigrationWizardDialogForTest() => CreateMigrationWizardDialog();

        private MigrationWizardDialog CreateMigrationWizardDialog()
            => new MigrationWizardDialog(_repository, _lockProvider, _suppressModalDialogs);

        private void OnDataSourcesListMouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (!_isDesignMode) return;
            var idx = DataSourcesList.SelectedIndex;
            if (idx >= 0 && idx < _dataSourceListEntries.Count)
            {
                var entry = _dataSourceListEntries[idx];
                if (entry.IsMissing)
                {
                    HandleMissingGlobalDataSourceRecovery(entry.Id, entry.SnapshotName);
                    e.Handled = true;
                    return;
                }

                OpenFieldManagerDialog(entry.Id, initialSelectGlobal: entry.IsGlobal);
                e.Handled = true;
                return;
            }

            OpenFieldManagerDialog(initialFieldId: null, initialSelectGlobal: _currentLoaded == null);
            e.Handled = true;
        }

        private void OnOpenFieldManagerClick(object sender, RoutedEventArgs e)
        {
            OpenFieldManagerDialog(initialFieldId: null, initialSelectGlobal: _currentLoaded == null);
        }

        internal Func<FieldManagementDialog, bool?>? FieldManagementDialogLauncherForTest { get; set; }

        internal void OpenGlobalDataSourceManagerForTest()
            => OpenFieldManagerDialog(initialFieldId: null, initialSelectGlobal: true);

        private void OpenFieldManagerDialog(string? initialFieldId, bool initialSelectGlobal = false)
        {
            if (!_isDesignMode) return;
            var effectiveGlobalStorePath = !string.IsNullOrWhiteSpace(_globalDataSourceStorePath)
                ? _globalDataSourceStorePath
                : _configService.Load().GlobalDataSourceStorePath;

            var dlg = new FieldManagementDialog(
                _currentLoaded?.Template,
                _clock,
                _suppressModalDialogs,
                _currentLoaded?.RuntimeState,
                initialFieldId,
                _globalDataSourceStore,
                effectiveGlobalStorePath,
                initialSelectGlobal);
            bool? dialogResult;
            if (FieldManagementDialogLauncherForTest != null)
            {
                dialogResult = FieldManagementDialogLauncherForTest(dlg);
            }
            else
            {
                dlg.Owner = this;
                dialogResult = dlg.ShowDialog();
            }
            if (dialogResult == true)
            {
                ReloadGlobalDataSources();
                if (_currentLoaded != null)
                {
                    if (ApplyFieldDefinitions(dlg.ResultFields, dlg.PendingSegmentRewrites))
                    {
                        BindLoadedTemplateToUi();
                    }
                }
                else
                {
                    RefreshDataSourcesList();
                    StatusBarText.Text = $"已更新全局数据源库（共 {_globalDataSourceDoc.DataSources.Count} 项）。";
                }
            }
        }

        private void HandleMissingGlobalDataSourceRecovery(string missingGlobalId, string? snapshotName)
        {
            if (_currentLoaded == null) return;
            var displayName = !string.IsNullOrWhiteSpace(snapshotName) ? snapshotName! : missingGlobalId;
            if (_suppressModalDialogs)
            {
                RecoverMissingGlobalDataSourceForTest(missingGlobalId, "recreate");
                return;
            }

            var choice = MessageBox.Show(
                this,
                $"模板引用的全局数据源「{displayName}」在本机不存在。\n\n" +
                "选择「是」：在本地补建同名全局数据源（保留原 ID，立即恢复全部引用）；\n" +
                "选择「否」：将其转为当前标签本地数据源；\n" +
                "选择「取消」：打开全局数据源管理弹窗进行导入。",
                "修复缺失全局数据源",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (choice == MessageBoxResult.Yes)
            {
                RecoverMissingGlobalDataSourceForTest(missingGlobalId, "recreate");
            }
            else if (choice == MessageBoxResult.No)
            {
                RecoverMissingGlobalDataSourceForTest(missingGlobalId, "convert_local");
            }
            else
            {
                OpenFieldManagerDialog(initialFieldId: null, initialSelectGlobal: true);
            }
        }

        internal bool RecoverMissingGlobalDataSourceForTest(string missingGlobalId, string action, string? importFilePath = null)
        {
            if (!_isDesignMode || _currentLoaded == null || string.IsNullOrWhiteSpace(missingGlobalId)) return false;

            var effectiveGlobalStorePath = !string.IsNullOrWhiteSpace(_globalDataSourceStorePath)
                ? _globalDataSourceStorePath
                : _configService.Load().GlobalDataSourceStorePath;

            var missingRef = GlobalDataSourceResolver.FindMissingReferences(_currentLoaded.Template, _globalDataSourceDoc)
                .FirstOrDefault(m => string.Equals(m.GlobalDataSourceId, missingGlobalId, StringComparison.Ordinal));
            var baseName = !string.IsNullOrWhiteSpace(missingRef?.NameSnapshot) ? missingRef!.NameSnapshot! : $"全局数据源_{missingGlobalId.Substring(0, Math.Min(6, missingGlobalId.Length))}";

            if (string.Equals(action, "import", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(importFilePath))
            {
                _globalDataSourceStore.ImportFromFileAsync(importFilePath!, new GlobalDataSourceImportOptions(), effectiveGlobalStorePath).GetAwaiter().GetResult();
                ReloadGlobalDataSources();
                RefreshDataSourcesList();
                RefreshLivePreview();
                return true;
            }

            if (string.Equals(action, "recreate", StringComparison.OrdinalIgnoreCase))
            {
                _globalDataSourceStore.UpdateAsync(doc =>
                {
                    if (!doc.DataSources.Any(f => string.Equals(f.Id, missingGlobalId, StringComparison.Ordinal)))
                    {
                        var uniqueName = baseName;
                        var n = 2;
                        while (doc.DataSources.Any(f => string.Equals(f.DisplayName, uniqueName, StringComparison.OrdinalIgnoreCase)))
                        {
                            uniqueName = $"{baseName}_{n++}";
                        }

                        doc.DataSources.Add(new TemplateField
                        {
                            Id = missingGlobalId,
                            DisplayName = uniqueName,
                            SdkFieldName = uniqueName,
                            SourceType = FieldSourceType.ManualInput,
                            DefaultValue = string.Empty
                        });
                    }
                    return doc;
                }, effectiveGlobalStorePath).GetAwaiter().GetResult();

                ReloadGlobalDataSources();
                RefreshDataSourcesList();
                RefreshLivePreview();
                StatusBarText.Text = $"已在本地补建全局数据源「{baseName}」（保留原 ID），引用已恢复。";
                return true;
            }

            if (string.Equals(action, "convert_local", StringComparison.OrdinalIgnoreCase))
            {
                _undoRedo.PushSnapshot(_currentLoaded.Template);
                var localId = "f_" + Guid.NewGuid().ToString("N").Substring(0, 10);
                var uniqueLocalName = baseName;
                var n = 2;
                while (_currentLoaded.Template.Fields.Any(f => string.Equals(f.DisplayName, uniqueLocalName, StringComparison.OrdinalIgnoreCase)))
                {
                    uniqueLocalName = $"{baseName}_{n++}";
                }

                _currentLoaded.Template.Fields.Add(new TemplateField
                {
                    Id = localId,
                    DisplayName = uniqueLocalName,
                    SdkFieldName = uniqueLocalName,
                    SourceType = FieldSourceType.ManualInput,
                    DefaultValue = string.Empty
                });

                RewriteGlobalSegmentsToLocal(_currentLoaded.Template, missingGlobalId, localId);
                BindLoadedTemplateToUi();
                StatusBarText.Text = $"已将缺失全局数据源「{baseName}」转为当前标签本地数据源「{uniqueLocalName}」。";
                return true;
            }

            return false;
        }

        private static void RewriteGlobalSegmentsToLocal(LabelTemplate template, string globalId, string localFieldId)
        {
            if (template.Elements == null) return;
            foreach (var el in template.Elements)
            {
                var segs = SegmentValueResolver.GetSegments(el);
                if (segs == null) continue;
                foreach (var seg in segs)
                {
                    if (seg != null && seg.IsGlobalDataSourceReference && string.Equals(seg.Value, globalId, StringComparison.Ordinal))
                    {
                        seg.IsGlobalDataSourceReference = false;
                        seg.GlobalDataSourceNameSnapshot = null;
                        seg.IsFieldReference = true;
                        seg.Value = localFieldId;
                    }
                }
            }
        }

        private static void RewriteLocalSegmentsToGlobal(LabelTemplate template, string localFieldId, string globalId, string snapshotName)
        {
            if (template.Elements == null) return;
            foreach (var el in template.Elements)
            {
                var segs = SegmentValueResolver.GetSegments(el);
                if (segs == null) continue;
                foreach (var seg in segs)
                {
                    if (seg != null && !seg.IsObjectReference && !seg.IsGlobalDataSourceReference && seg.IsFieldReference &&
                        string.Equals(seg.Value, localFieldId, StringComparison.Ordinal))
                    {
                        seg.IsFieldReference = false;
                        seg.IsGlobalDataSourceReference = true;
                        seg.Value = globalId;
                        seg.GlobalDataSourceNameSnapshot = snapshotName;
                    }
                }
            }
        }

        private bool ApplyFieldDefinitions(
            List<TemplateField> updatedFields,
            IReadOnlyList<(bool ToGlobal, string FromId, string ToId, string SnapshotName)>? segmentRewrites = null)
        {
            if (!_isDesignMode || _currentLoaded == null || updatedFields == null) return false;

            foreach (var field in updatedFields)
            {
                var check = FieldConfigurationService.ValidateField(field, _clock.Now, _currentLoaded.RuntimeState);
                if (!check.IsValid)
                {
                    ShowNotification(check.ErrorMessage ?? "字段规则无效。", "字段规则无效", MessageBoxImage.Warning);
                    return false;
                }
            }

            _undoRedo.PushSnapshot(_currentLoaded.Template);
            _currentLoaded.Template.Fields = FieldConfigurationService.CloneFields(updatedFields);
            if (segmentRewrites != null)
            {
                foreach (var rw in segmentRewrites)
                {
                    if (rw.ToGlobal)
                    {
                        RewriteLocalSegmentsToGlobal(_currentLoaded.Template, rw.FromId, rw.ToId, rw.SnapshotName);
                    }
                    else
                    {
                        RewriteGlobalSegmentsToLocal(_currentLoaded.Template, rw.FromId, rw.ToId);
                    }
                }
            }
            BindLoadedTemplateToUi();
            StatusBarText.Text = $"已更新数据源配置（当前标签 {_currentLoaded.Template.Fields.Count} 个，全局 {_globalDataSourceDoc.DataSources.Count} 个）。";
            return true;
        }

        internal bool ApplyFieldDefinitionsForTest(List<TemplateField> updatedFields)
            => ApplyFieldDefinitions(updatedFields);

        internal void RefreshDesignerFromTemplateForTest()
        {
            RefreshDataSourcesList();
            RefreshElementsTree();
            RefreshLivePreview();
        }

        internal bool ApplyElementBindingViaInspectorForTest(
            int elementIndex,
            ElementContentBindingMode mode,
            string? fixedText = null,
            string? fieldId = null)
        {
            if (!_isDesignMode || _currentLoaded == null || elementIndex < 0 || elementIndex >= _currentLoaded.Template.Elements.Count)
            {
                return false;
            }

            SelectSingleElement(elementIndex);

            if (PropContentModeCombo.ItemsSource is IEnumerable<ContentModeOptionItem> modeItems)
            {
                var targetMode = modeItems.FirstOrDefault(m => m.Mode == mode);
                if (targetMode == null) return false;
                PropContentModeCombo.SelectedItem = targetMode;
            }

            if (mode == ElementContentBindingMode.FixedText)
            {
                PropFixedTextBox.Text = fixedText ?? string.Empty;
            }
            else if (mode == ElementContentBindingMode.FieldReference &&
                     PropFieldRefCombo.ItemsSource is IEnumerable<FieldOptionItem> fieldItems)
            {
                PropFieldRefCombo.SelectedItem = fieldItems.FirstOrDefault(f => string.Equals(f.FieldId, fieldId, StringComparison.Ordinal));
            }

            return ApplySelectedElementPropsInternal();
        }

        internal void SelectElementForTest(int elementIndex) => SelectSingleElement(elementIndex);

        internal void SwitchInspectorToMultiSegmentModeForTest()
        {
            if (PropContentModeCombo.ItemsSource is IEnumerable<ContentModeOptionItem> items)
            {
                var target = items.FirstOrDefault(m => m.Mode == ElementContentBindingMode.MultiSegmentPreserved);
                if (target != null)
                {
                    PropContentModeCombo.SelectedItem = target;
                }
            }
        }

        internal void ClearWorkingSegmentsForTest()
        {
            if (!_isDesignMode) return;
            _workingSegments.Clear();
            RefreshWorkingSegmentsList();
        }

        internal void AddFixedSegmentInInspectorForTest(string text)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            PropNewFixedSegmentBox.Text = text;
            OnAddFixedSegmentClick(this, new RoutedEventArgs());
        }

        internal void AddFieldSegmentInInspectorForTest(string fieldId)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            if (PropSegmentFieldCombo.ItemsSource is IEnumerable<FieldOptionItem> opts)
            {
                var found = opts.FirstOrDefault(o => string.Equals(o.FieldId, fieldId, StringComparison.Ordinal));
                if (found != null)
                {
                    PropSegmentFieldCombo.SelectedItem = found;
                    OnAddFieldSegmentClick(this, new RoutedEventArgs());
                    return;
                }
            }
            _workingSegments.Add(DataSegment.Field(fieldId));
            RefreshWorkingSegmentsList(_workingSegments.Count - 1);
        }

        internal void RemoveSegmentInInspectorForTest(int segmentIndex)
        {
            if (!_isDesignMode || segmentIndex < 0 || segmentIndex >= _workingSegments.Count) return;
            PropSegmentsList.SelectedIndex = segmentIndex;
            OnRemoveSegmentClick(this, new RoutedEventArgs());
        }

        internal void MoveSegmentUpInInspectorForTest(int segmentIndex)
        {
            if (!_isDesignMode || segmentIndex <= 0 || segmentIndex >= _workingSegments.Count) return;
            PropSegmentsList.SelectedIndex = segmentIndex;
            OnMoveSegmentUpClick(this, new RoutedEventArgs());
        }

        internal void MoveSegmentDownInInspectorForTest(int segmentIndex)
        {
            if (!_isDesignMode || segmentIndex < 0 || segmentIndex >= _workingSegments.Count - 1) return;
            PropSegmentsList.SelectedIndex = segmentIndex;
            OnMoveSegmentDownClick(this, new RoutedEventArgs());
        }

        internal bool CommitInspectorChangesForTest() => ApplySelectedElementPropsInternal();

        internal void CancelInspectorEditsForTest() => OnCancelElementPropsClick(this, new RoutedEventArgs());

        internal bool ApplyElementSegmentsViaInspectorForTest(int elementIndex, IReadOnlyList<DataSegment> segments)
        {
            if (!_isDesignMode || _currentLoaded == null || elementIndex < 0 || elementIndex >= _currentLoaded.Template.Elements.Count)
            {
                return false;
            }

            SelectSingleElement(elementIndex);
            SwitchInspectorToMultiSegmentModeForTest();
            _workingSegments.Clear();
            _workingSegments.AddRange(FieldConfigurationService.CloneSegments(segments));
            RefreshWorkingSegmentsList();
            return ApplySelectedElementPropsInternal();
        }

        private static string ResolveDefaultTextFontFamily()
        {
            var installed = new HashSet<string>(SKFontManager.Default.FontFamilies, StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in new[] { "Microsoft YaHei UI", "Microsoft YaHei", "微软雅黑", "SimHei", "SimSun", "Arial" })
            {
                if (installed.Contains(candidate))
                {
                    return candidate;
                }
            }

            return "Arial";
        }

        private static (double WidthMm, double HeightMm) MeasureSnugTextBoxMm(string text, string fontFamily, double fontSizePt)
        {
            var ptToMm = 25.4 / 72.0;
            var textSizeMm = (float)Math.Max(1.0, fontSizePt * ptToMm);
            try
            {
                using var tf = SKTypeface.FromFamilyName(fontFamily, SKFontStyle.Normal)
                    ?? SKFontManager.Default.MatchCharacter(text.Length > 0 ? text[0] : 'A')
                    ?? SKTypeface.Default;
                using var paint = new SKPaint { Typeface = tf, TextSize = textSizeMm };
                var measuredW = paint.MeasureText(text ?? string.Empty);
                var metrics = paint.FontMetrics;
                var measuredH = Math.Max(textSizeMm, metrics.Descent - metrics.Ascent);
                // Add snug padding (~1.6mm horizontal, ~1.0mm vertical) so frame hugs text without overflow
                var w = Math.Ceiling((measuredW + 1.6) * 2.0) / 2.0;
                var h = Math.Ceiling((measuredH + 1.0) * 2.0) / 2.0;
                return (Math.Max(8.0, w), Math.Max(4.5, h));
            }
            catch
            {
                return (13.0, 5.0);
            }
        }

        private string GetPlacementToolDisplayName(CanvasPlacementTool tool) => tool switch
        {
            CanvasPlacementTool.Text => "文字",
            CanvasPlacementTool.Barcode1D => "一维条码",
            CanvasPlacementTool.Barcode2D => "二维条码",
            CanvasPlacementTool.Image => "图片",
            CanvasPlacementTool.Line => "分隔线",
            CanvasPlacementTool.Rect => $"形状（{(_selectedShapePreset ?? ShapeLibraryCatalog.Presets[0]).DisplayName}）",
            _ => string.Empty
        };

        private void UpdatePlacementToolButtonsUi()
        {
            if (AddTextElementBtn != null) AddTextElementBtn.Tag = _pendingPlacementTool == CanvasPlacementTool.Text ? "Active" : null;
            if (AddBarcode1DElementBtn != null) AddBarcode1DElementBtn.Tag = _pendingPlacementTool == CanvasPlacementTool.Barcode1D ? "Active" : null;
            if (AddBarcode2DElementBtn != null) AddBarcode2DElementBtn.Tag = _pendingPlacementTool == CanvasPlacementTool.Barcode2D ? "Active" : null;
            if (AddImageElementBtn != null) AddImageElementBtn.Tag = _pendingPlacementTool == CanvasPlacementTool.Image ? "Active" : null;
            if (AddLineElementBtn != null) AddLineElementBtn.Tag = _pendingPlacementTool == CanvasPlacementTool.Line ? "Active" : null;
            if (AddRectElementBtn != null) AddRectElementBtn.Tag = _pendingPlacementTool == CanvasPlacementTool.Rect ? "Active" : null;
        }

        private void CancelPendingPlacement(bool updateStatus = false)
        {
            if (_isDragDrawing)
            {
                CancelDragDraw(updateStatus: false);
            }
            if (ShapePickerPopup != null) ShapePickerPopup.IsOpen = false;
            var wasActive = _pendingPlacementTool != CanvasPlacementTool.None || _pendingImagePlacement != null;
            _pendingPlacementTool = CanvasPlacementTool.None;
            _pendingImagePlacement = null;
            _suppressNextCanvasContextMenu = false;
            _suppressNextPlacementDoubleClick = false;
            UpdatePlacementToolButtonsUi();
            if (!_canvasInteraction.IsInteracting && DesignerCanvasSurface != null)
            {
                SetCanvasCursor(Cursors.Arrow);
            }

            if (wasActive && updateStatus && StatusBarText != null)
            {
                StatusBarText.Text = "已取消对象放置，恢复选择模式。";
            }
        }

        private void ToggleOrArmPlacementTool(CanvasPlacementTool tool)
        {
            if (!_isDesignMode || _currentLoaded == null || tool == CanvasPlacementTool.None) return;
            CancelPendingInlineTextEdit();
            if (_inlineEditingElementIndex >= 0)
            {
                CommitInlineTextEdit();
            }
            if (_canvasInteraction.IsInteracting)
            {
                CancelActiveCanvasInteraction();
            }

            if (_pendingPlacementTool == tool)
            {
                CancelPendingPlacement(updateStatus: true);
                return;
            }

            if (_isMeasureToolActive)
            {
                ExitMeasureTool(updateStatus: false);
            }
            _pendingImagePlacement = null;
            _pendingPlacementTool = tool;
            UpdatePlacementToolButtonsUi();
            if (DesignerCanvasSurface != null)
            {
                SetCanvasCursor(DesignerCanvasSurface.IsMouseOver
                    ? CanvasPlacementCursorFactory.GetCursor(tool)
                    : Cursors.Arrow);
            }
            StatusBarText.Text = SupportsDragDraw(tool)
                ? $"请在画布上拖拽绘制{GetPlacementToolDisplayName(tool)}大小，或单击按默认尺寸放置（按 Shift 等比/锁角，Esc 或右键取消）"
                : $"请在画布上单击指定位置放置{GetPlacementToolDisplayName(tool)}（按 Esc 或画布右键取消）";
        }

        private bool TryArmImagePlacementFromFile(string imagePath, bool showErrorDialog)
        {
            if (!_isDesignMode || _currentLoaded == null || string.IsNullOrWhiteSpace(imagePath)) return false;
            var targetTemplate = _currentLoaded.Template;
            try
            {
                if (!File.Exists(imagePath) || !IsSupportedImageExtension(imagePath))
                {
                    var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(LabelCraftErrorCode.TemplateCorrupted, "仅支持 PNG/JPG/JPEG/BMP 图片文件，请重新选择。");
                    if (showErrorDialog) ShowNotification(safeMsg, "图片导入失败", MessageBoxImage.Warning);
                    StatusBarText.Text = $"图片导入失败：{safeMsg}";
                    return false;
                }

                var bytes = File.ReadAllBytes(imagePath);
                if (bytes.Length == 0)
                {
                    var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(LabelCraftErrorCode.TemplateCorrupted, "所选图片文件为空，请重新选择。");
                    if (showErrorDialog) ShowNotification(safeMsg, "图片导入失败", MessageBoxImage.Warning);
                    StatusBarText.Text = $"图片导入失败：{safeMsg}";
                    return false;
                }

                using (var ms = new MemoryStream(bytes))
                using (var codec = SKCodec.Create(ms))
                {
                    if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0)
                    {
                        var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(LabelCraftErrorCode.TemplateCorrupted, "所选图片文件已损坏或无法解码，请重新选择。");
                        if (showErrorDialog) ShowNotification(safeMsg, "图片导入失败", MessageBoxImage.Warning);
                        StatusBarText.Text = $"图片导入失败：{safeMsg}";
                        return false;
                    }
                }

                if (!_isDesignMode || _currentLoaded == null || !ReferenceEquals(_currentLoaded.Template, targetTemplate))
                {
                    return false;
                }

                _pendingImagePlacement = new PendingImagePlacement(
                    bytes,
                    Path.GetExtension(imagePath),
                    Path.GetFileName(imagePath),
                    targetTemplate);
                _pendingPlacementTool = CanvasPlacementTool.Image;
                UpdatePlacementToolButtonsUi();
                if (DesignerCanvasSurface != null)
                {
                    SetCanvasCursor(DesignerCanvasSurface.IsMouseOver
                        ? CanvasPlacementCursorFactory.GetCursor(CanvasPlacementTool.Image)
                        : Cursors.Arrow);
                }
                StatusBarText.Text = $"已选择图片「{Path.GetFileName(imagePath)}」，请在画布上单击指定位置放置（按 Esc 或画布右键取消）";
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError("DesignerImage", LabelCraftErrorCode.TemplateCorrupted.ToString(), "读取或校验待放置图片发生异常。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(LabelCraftErrorCode.TemplateCorrupted, "无法读取所选图片文件，请检查文件格式与访问权限。");
                if (showErrorDialog) ShowNotification(safeMsg, "图片导入失败", MessageBoxImage.Warning);
                StatusBarText.Text = $"图片导入失败：{safeMsg}";
                return false;
            }
        }

        private bool PlacePendingElementAtCanvasPoint(CanvasPoint pos, CanvasSize surfaceSize)
        {
            if (!_isDesignMode || _currentLoaded == null || _pendingPlacementTool == CanvasPlacementTool.None)
            {
                return false;
            }

            var tool = _pendingPlacementTool;
            var tpl = _currentLoaded.Template;
            var placed = false;

            switch (tool)
            {
                case CanvasPlacementTool.Text:
                {
                    var defaultText = LocalizationService.Get("Str.Main.DefaultNewText");
                    const double defaultFontSizePt = 10;
                    var fontFamily = ResolveDefaultTextFontFamily();
                    var (snugW, snugH) = MeasureSnugTextBoxMm(defaultText, fontFamily, defaultFontSizePt);
                    var mm = _canvasInteraction.ComputePlacementPositionMm(tpl, pos, surfaceSize, snugW, snugH);
                    _undoRedo.PushSnapshot(tpl);
                    var newTextEl = new TextElement
                    {
                        XMm = mm.XMm,
                        YMm = mm.YMm,
                        WidthMm = snugW,
                        HeightMm = snugH,
                        FontFamily = fontFamily,
                        FontSizePt = defaultFontSizePt,
                        Segments = new List<DataSegment> { DataSegment.Fixed(defaultText) }
                    };
                    AssignActiveLayerIfExplicit(newTextEl);
                    tpl.Elements.Add(newTextEl);
                    placed = true;
                    break;
                }

                case CanvasPlacementTool.Barcode1D:
                case CanvasPlacementTool.Barcode2D:
                {
                    var symbology = tool == CanvasPlacementTool.Barcode2D
                        ? BarcodeSymbology.DataMatrix
                        : BarcodeSymbology.Code128;
                    var bc = CreateDefaultBarcodeElement(symbology);
                    var mm = _canvasInteraction.ComputePlacementPositionMm(tpl, pos, surfaceSize, bc.WidthMm, bc.HeightMm);
                    bc.XMm = mm.XMm;
                    bc.YMm = mm.YMm;
                    _undoRedo.PushSnapshot(tpl);
                    AssignActiveLayerIfExplicit(bc);
                    tpl.Elements.Add(bc);
                    placed = true;
                    break;
                }

                case CanvasPlacementTool.Line:
                {
                    const double defaultW = 76;
                    const double defaultH = 0.5;
                    var mm = _canvasInteraction.ComputePlacementPositionMm(tpl, pos, surfaceSize, defaultW, defaultH);
                    _undoRedo.PushSnapshot(tpl);
                    var newLineEl = new LineElement
                    {
                        XMm = mm.XMm,
                        YMm = mm.YMm,
                        WidthMm = defaultW,
                        HeightMm = defaultH,
                        StrokeThicknessMm = 0.2,
                        IsHorizontal = true
                    };
                    AssignActiveLayerIfExplicit(newLineEl);
                    tpl.Elements.Add(newLineEl);
                    placed = true;
                    break;
                }

                case CanvasPlacementTool.Rect:
                {
                    var preset = _selectedShapePreset ?? ShapeLibraryCatalog.Presets[0];
                    var mm = _canvasInteraction.ComputePlacementPositionMm(tpl, pos, surfaceSize, preset.DefaultWidthMm, preset.DefaultHeightMm);
                    _undoRedo.PushSnapshot(tpl);
                    var shapeEl = ShapeLibraryCatalog.CreateElement(preset, mm.XMm, mm.YMm);
                    AssignActiveLayerIfExplicit(shapeEl);
                    tpl.Elements.Add(shapeEl);
                    placed = true;
                    break;
                }

                case CanvasPlacementTool.Image:
                {
                    var pendingImg = _pendingImagePlacement;
                    if (pendingImg == null || !ReferenceEquals(pendingImg.TargetTemplate, tpl))
                    {
                        CancelPendingPlacement(updateStatus: false);
                        return false;
                    }

                    var (widthMm, heightMm) = ComputeImportedImageSizeMm(pendingImg.Bytes, tpl.Page);
                    var mm = _canvasInteraction.ComputePlacementPositionMm(tpl, pos, surfaceSize, widthMm, heightMm);
                    placed = ImportImageElementFromBytes(
                        pendingImg.Bytes,
                        pendingImg.Extension,
                        sourceLabel: pendingImg.SourceLabel,
                        explicitPositionMm: mm);
                    CancelPendingPlacement(updateStatus: false);
                    if (placed)
                    {
                        _suppressNextPlacementDoubleClick = true;
                    }
                    return placed;
                }
            }

            if (!placed)
            {
                return false;
            }

            CancelPendingPlacement(updateStatus: false);
            _suppressNextPlacementDoubleClick = true;
            var newIndex = tpl.Elements.Count - 1;
            var addedEl = tpl.Elements[newIndex];
            RefreshElementsTree(newIndex);
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            StatusBarText.Text = $"已放置{GetPlacementToolDisplayName(tool)}：X={addedEl.XMm:0.##} mm, Y={addedEl.YMm:0.##} mm";
            return true;
        }

        private void OnAddTextElement(object sender, RoutedEventArgs e)
            => ToggleOrArmPlacementTool(CanvasPlacementTool.Text);

        private string ResolveBarcodePreviewData(BarcodeElement bc)
        {
            if (_currentLoaded == null)
            {
                return BarcodeLayoutCalculator.GetFallbackSampleData(bc.Symbology);
            }

            try
            {
                var plan = BuildCurrentPlan();
                plan.FixedQuantity = Math.Max(1, plan.FixedQuantity);
                plan.SerialCount = Math.Max(1, plan.SerialCount);
                plan.CopiesPerSerial = Math.Max(1, plan.CopiesPerSerial);
                plan.LenientElementResolution = true;
                var first = _expander.Expand(_currentLoaded.Template, _currentLoaded.RuntimeState, plan, _clock).First();
                return _expander.ResolveElementContent(_currentLoaded.Template, bc, first);
            }
            catch
            {
                return BarcodeLayoutCalculator.GetFallbackSampleData(bc.Symbology);
            }
        }

        private void SyncBarcodeXDimensionAfterCanvasResize(BarcodeElement bc, ResizeHandle handle)
        {
            if (_currentLoaded == null || handle == ResizeHandle.None) return;

            var is2D = BarcodeElement.Is2DSymbology(bc.Symbology);
            var rotated90 = BarcodeLayoutCalculator.IsRotated90(bc.Rotation);
            var isVerticalOnly = handle is ResizeHandle.Top or ResizeHandle.Bottom;
            var isHorizontalOnly = handle is ResizeHandle.Left or ResizeHandle.Right;

            // 1D barcode bar-height-only resize keeps X-dimension unchanged:
            // 0°/180° -> Top/Bottom changes local bar height; 90°/270° -> Left/Right changes local bar height.
            if (!is2D && ((!rotated90 && isVerticalOnly) || (rotated90 && isHorizontalOnly)))
            {
                return;
            }

            var previewData = ResolveBarcodePreviewData(bc);
            var localTargetW = rotated90 ? bc.HeightMm : bc.WidthMm;
            var localTargetH = rotated90 ? bc.WidthMm : bc.HeightMm;
            var useHeightAxis = is2D && (rotated90 ? isHorizontalOnly : isVerticalOnly);

            var newXDim = BarcodeLayoutCalculator.BackCalculateXDimensionFromBox(
                bc, previewData, localTargetW, localTargetH, useHeightAxis: useHeightAxis);
            bc.XDimensionMm = newXDim;

            var metrics = BarcodeLayoutCalculator.CalculateLayout(bc, previewData);
            var affectsLeft = handle is ResizeHandle.Left or ResizeHandle.TopLeft or ResizeHandle.BottomLeft;
            var affectsTop = handle is ResizeHandle.Top or ResizeHandle.TopLeft or ResizeHandle.TopRight;
            BarcodeLayoutCalculator.ApplyNaturalCanvasBounds(bc, metrics, anchorRight: affectsLeft, anchorBottom: affectsTop);
        }

        private void OnAddBarcode1DElement(object sender, RoutedEventArgs e)
            => ToggleOrArmPlacementTool(CanvasPlacementTool.Barcode1D);

        private void OnAddBarcode2DElement(object sender, RoutedEventArgs e)
            => ToggleOrArmPlacementTool(CanvasPlacementTool.Barcode2D);

        internal BarcodeElement? AddBarcodeElementForTest(BarcodeSymbology symbology)
            => AddNewBarcodeElement(symbology);

        private static BarcodeElement CreateDefaultBarcodeElement(BarcodeSymbology symbology)
        {
            var is2D = BarcodeElement.Is2DSymbology(symbology);
            var sampleData = BarcodeLayoutCalculator.GetFallbackSampleData(symbology);
            var bc = BarcodeElement.CreateNew(symbology);
            bc.XMm = is2D ? 56 : 5;
            bc.YMm = is2D ? 14 : 18;
            bc.XDimensionMm = is2D
                ? BarcodeLayoutCalculator.Default2DXDimensionMm
                : BarcodeLayoutCalculator.Default1DXDimensionMm;
            if (!is2D)
            {
                bc.HeightMm = BarcodeLayoutCalculator.Default1DHeightMm;
            }
            bc.Segments = new List<DataSegment> { DataSegment.Fixed(sampleData) };
            var metrics = BarcodeLayoutCalculator.CalculateLayout(bc, sampleData);
            bc.WidthMm = metrics.NaturalWidthMm;
            if (is2D)
            {
                bc.HeightMm = metrics.NaturalHeightMm;
            }
            return bc;
        }

        private BarcodeElement? AddNewBarcodeElement(BarcodeSymbology symbology)
        {
            if (!_isDesignMode || _currentLoaded == null) return null;
            _undoRedo.PushSnapshot(_currentLoaded.Template);
            var bc = CreateDefaultBarcodeElement(symbology);
            _currentLoaded.Template.Elements.Add(bc);
            RefreshElementsTree(_currentLoaded.Template.Elements.Count - 1);
            RefreshLivePreview();
            return bc;
        }

        private void OnAddRectElement(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            if (_pendingPlacementTool == CanvasPlacementTool.Rect)
            {
                if (ShapePickerPopup != null) ShapePickerPopup.IsOpen = false;
                CancelPendingPlacement(updateStatus: true);
                return;
            }

            ToggleOrArmPlacementTool(CanvasPlacementTool.Rect);
            if (ShapePickerPopup != null) ShapePickerPopup.IsOpen = true;
        }

        internal ShapePreset SelectedShapePresetForTest => _selectedShapePreset;
        internal IReadOnlyList<Button> ShapePresetButtonsForTest => _shapePresetButtons;

        internal bool OpenShapeDropdownForTest()
        {
            if (!_isDesignMode || _currentLoaded == null || ShapePickerPopup == null) return false;
            ShapePickerPopup.IsOpen = true;
            return ShapePickerPopup.IsOpen;
        }

        internal bool SelectShapePresetForTest(string presetId)
        {
            if (!_isDesignMode || _currentLoaded == null) return false;
            var preset = ShapeLibraryCatalog.Presets.FirstOrDefault(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
            if (preset == null) return false;
            SelectShapePresetAndArmPlacement(preset);
            return true;
        }

        private void InitializeShapePickerPopup()
        {
            if (ShapePickerCategoriesHost == null) return;
            ShapePickerCategoriesHost.Children.Clear();
            _shapePresetButtons.Clear();

            var presetById = ShapeLibraryCatalog.Presets.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);

            // 5 categories (20 presets total) aligned with UI-02-designer.png & ShapeLibraryCatalog
            var groups = new (string Title, int Columns, string[] Ids)[]
            {
                ("方框", 4, new[] { "rectangle", "rounded-rectangle", "chamfered-rectangle", "square" }),
                ("基本形状", 5, new[] { "circle", "ellipse", "ring", "isosceles-triangle", "right-triangle", "trapezoid", "parallelogram", "cross", "prohibition", "corner-brackets" }),
                ("箭头", 4, new[] { "line-arrow", "block-arrow" }),
                ("圆弧与正多边形", 4, new[] { "arc", "diamond", "regular-polygon" }),
                ("星形", 4, new[] { "star" })
            };

            for (var g = 0; g < groups.Length; g++)
            {
                var group = groups[g];
                var header = new TextBlock
                {
                    Text = LocalizationService.TranslateRuntimeText(group.Title),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)),
                    Margin = g == 0 ? new Thickness(2, 0, 0, 6) : new Thickness(2, 10, 0, 6)
                };
                ShapePickerCategoriesHost.Children.Add(header);

                var grid = new System.Windows.Controls.Primitives.UniformGrid
                {
                    Columns = group.Columns,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };

                foreach (var id in group.Ids)
                {
                    if (!presetById.TryGetValue(id, out var preset)) continue;
                    var btn = CreateShapePresetButton(preset);
                    _shapePresetButtons.Add(btn);
                    grid.Children.Add(btn);
                }

                ShapePickerCategoriesHost.Children.Add(grid);
            }

            UpdateShapePresetPickerVisuals();
        }

        private Button CreateShapePresetButton(ShapePreset preset)
        {
            var iconPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(GetShapePresetIconGeometry(preset.Id)),
                Stroke = new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A)),
                StrokeThickness = 1.4,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Fill = Brushes.Transparent,
                Width = 20,
                Height = 16,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 4)
            };

            var label = new TextBlock
            {
                Text = preset.DisplayName,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B)),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            var stack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            stack.Children.Add(iconPath);
            stack.Children.Add(label);

            var btn = new Button
            {
                Content = stack,
                Tag = preset,
                Uid = preset.Id,
                Margin = new Thickness(2),
                Padding = new Thickness(4, 6, 4, 6),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = $"{preset.DisplayName}（默认 {preset.DefaultWidthMm:0.#}×{preset.DefaultHeightMm:0.#} mm）"
            };
            btn.Click += (_, _) => SelectShapePresetAndArmPlacement(preset);
            return btn;
        }

        private void SelectShapePresetAndArmPlacement(ShapePreset preset)
        {
            if (!_isDesignMode || _currentLoaded == null || preset == null) return;
            if (ShapePickerPopup != null) ShapePickerPopup.IsOpen = false;

            _selectedShapePreset = preset;
            UpdateShapePresetPickerVisuals();

            CancelPendingInlineTextEdit();
            if (_inlineEditingElementIndex >= 0)
            {
                CommitInlineTextEdit();
            }
            if (_canvasInteraction.IsInteracting)
            {
                CancelActiveCanvasInteraction();
            }

            _pendingImagePlacement = null;
            _pendingPlacementTool = CanvasPlacementTool.Rect;
            UpdatePlacementToolButtonsUi();
            if (DesignerCanvasSurface != null)
            {
                SetCanvasCursor(DesignerCanvasSurface.IsMouseOver
                    ? CanvasPlacementCursorFactory.GetCursor(CanvasPlacementTool.Rect)
                    : Cursors.Arrow);
            }
            StatusBarText.Text = $"请在画布上单击指定位置放置{GetPlacementToolDisplayName(CanvasPlacementTool.Rect)}（按 Esc 或画布右键取消）";
        }

        private void UpdateShapePresetPickerVisuals()
        {
            var activePreset = _selectedShapePreset ?? ShapeLibraryCatalog.Presets[0];
            if (AddRectElementBtn != null)
            {
                AddRectElementBtn.ToolTip = LocalizationService.TranslateRuntimeText($"形状：{activePreset.DisplayName}（点击展开 20 种形状并进入画布定点放置）");
            }

            foreach (var btn in _shapePresetButtons)
            {
                var isSelected = btn.Tag is ShapePreset p && string.Equals(p.Id, activePreset.Id, StringComparison.OrdinalIgnoreCase);
                btn.Background = isSelected
                    ? new SolidColorBrush(Color.FromRgb(0xEF, 0xF6, 0xFF))
                    : Brushes.Transparent;
                btn.BorderBrush = isSelected
                    ? new SolidColorBrush(Color.FromRgb(0x00, 0x66, 0xCC))
                    : Brushes.Transparent;
            }
        }

        private static string GetShapePresetIconGeometry(string presetId) => presetId switch
        {
            "rectangle" => "M 2,4 H 18 V 14 H 2 Z",
            "rounded-rectangle" => "M 5,4 H 15 A 3,3 0 0 1 18,7 V 11 A 3,3 0 0 1 15,14 H 5 A 3,3 0 0 1 2,11 V 7 A 3,3 0 0 1 5,4 Z",
            "chamfered-rectangle" => "M 5,4 H 15 L 18,7 V 11 L 15,14 H 5 L 2,11 V 7 Z",
            "square" => "M 4,2 H 16 V 14 H 4 Z",
            "circle" => "M 10,2 A 6,6 0 1 1 9.99,2 Z",
            "ellipse" => "M 10,4 A 8,5 0 1 1 9.99,4 Z",
            "ring" => "M 10,2 A 6,6 0 1 1 9.99,2 Z M 10,5 A 3,3 0 1 1 9.99,5 Z",
            "isosceles-triangle" => "M 10,2 L 18,14 H 2 Z",
            "right-triangle" => "M 3,2 V 14 H 17 Z",
            "trapezoid" => "M 5,3 H 15 L 18,14 H 2 Z",
            "parallelogram" => "M 5,3 H 18 L 15,14 H 2 Z",
            "cross" => "M 7,2 H 13 V 6 H 17 V 10 H 13 V 14 H 7 V 10 H 3 V 6 H 7 Z",
            "prohibition" => "M 10,2 A 6,6 0 1 1 9.99,2 Z M 6,4 L 14,12",
            "corner-brackets" => "M 2,6 V 2 H 6 M 14,2 H 18 V 6 M 18,10 V 14 H 14 M 6,14 H 2 V 10",
            "line-arrow" => "M 2,8 H 17 M 12,4 L 17,8 L 12,12",
            "block-arrow" => "M 2,6 H 11 V 3 L 18,8 L 11,13 V 10 H 2 Z",
            "arc" => "M 3,12 A 7,7 0 0 1 17,12 Z",
            "diamond" => "M 10,2 L 18,8 L 10,14 L 2,8 Z",
            "regular-polygon" => "M 6,2 H 14 L 18,8 L 14,14 H 6 L 2,8 Z",
            "star" => "M 10,1.5 L 12.2,6.2 L 17.4,6.9 L 13.6,10.5 L 14.5,15.6 L 10,13.1 L 5.5,15.6 L 6.4,10.5 L 2.6,6.9 L 7.8,6.2 Z",
            _ => "M 2,4 H 18 V 14 H 2 Z"
        };

        private void OnAddLineElement(object sender, RoutedEventArgs e)
            => ToggleOrArmPlacementTool(CanvasPlacementTool.Line);

        private void OnAddImageElement(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            if (_pendingPlacementTool == CanvasPlacementTool.Image)
            {
                CancelPendingPlacement(updateStatus: true);
                return;
            }

            CancelPendingPlacement(updateStatus: false);
            var dlg = new OpenFileDialog { Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp" };
            bool? result;
            _isSelectingPlacementImage = true;
            try
            {
                result = dlg.ShowDialog(this);
            }
            finally
            {
                _isSelectingPlacementImage = false;
            }

            if (result != true)
            {
                return;
            }

            TryArmImagePlacementFromFile(dlg.FileName, showErrorDialog: true);
        }

        internal bool ImportImageElementFromFileForTest(string imagePath)
            => ImportImageElementFromFile(imagePath);

        internal bool PasteImageBytesForTest(byte[] imageBytes, string extension = ".png")
            => ImportImageElementFromBytes(imageBytes, extension, sourceLabel: "剪贴板图片");

        private static bool IsSupportedImageExtension(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var ext = Path.GetExtension(path);
            return ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                   ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                   ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                   ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasExternalClipboardImage()
        {
            try
            {
                if (Clipboard.ContainsImage()) return true;
                if (Clipboard.ContainsFileDropList())
                {
                    var files = Clipboard.GetFileDropList();
                    if (files != null)
                    {
                        foreach (string? file in files)
                        {
                            if (!string.IsNullOrWhiteSpace(file) && File.Exists(file) && IsSupportedImageExtension(file))
                            {
                                return true;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignore transient Windows clipboard lock
            }
            return false;
        }

        private bool TryPasteExternalImageFromClipboard()
        {
            if (!_isDesignMode || _currentLoaded == null) return false;
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var files = Clipboard.GetFileDropList();
                    var imageFiles = new List<string>();
                    if (files != null)
                    {
                        foreach (string? file in files)
                        {
                            if (!string.IsNullOrWhiteSpace(file) && File.Exists(file) && IsSupportedImageExtension(file))
                            {
                                imageFiles.Add(file);
                            }
                        }
                    }

                    if (imageFiles.Count > 0)
                    {
                        var importedAny = false;
                        for (var i = 0; i < imageFiles.Count; i++)
                        {
                            var f = imageFiles[i];
                            if (ImportImageElementFromBytes(File.ReadAllBytes(f), Path.GetExtension(f), offsetMm: i * 2.0, sourceLabel: Path.GetFileName(f)))
                            {
                                importedAny = true;
                            }
                        }
                        return importedAny;
                    }
                }

                if (Clipboard.ContainsImage())
                {
                    var bmpSource = Clipboard.GetImage();
                    if (bmpSource != null)
                    {
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bmpSource));
                        using var ms = new MemoryStream();
                        encoder.Save(ms);
                        return ImportImageElementFromBytes(ms.ToArray(), ".png", sourceLabel: "剪贴板图片");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError("DesignerImage", LabelCraftErrorCode.TemplateCorrupted.ToString(), "从系统剪贴板粘贴图片失败。", ex);
                StatusBarText.Text = "无法读取系统剪贴板中的图片，请重试复制图片后再粘贴。";
            }

            return false;
        }

        private static (double WidthMm, double HeightMm) ComputeImportedImageSizeMm(byte[] bytes, PageSetup page)
        {
            var maxW = Math.Max(8.0, Math.Min(26.0, page.LabelWidthMm * 0.45));
            var maxH = Math.Max(8.0, Math.Min(22.0, page.LabelHeightMm * 0.55));
            var widthMm = 16.0;
            var heightMm = 10.0;
            using var ms = new MemoryStream(bytes);
            using var codec = SKCodec.Create(ms);
            if (codec != null && codec.Info.Width > 0 && codec.Info.Height > 0)
            {
                var aspect = (double)codec.Info.Width / codec.Info.Height;
                if (maxW / maxH > aspect)
                {
                    heightMm = maxH;
                    widthMm = Math.Max(4.0, Math.Round(heightMm * aspect, 2, MidpointRounding.AwayFromZero));
                }
                else
                {
                    widthMm = maxW;
                    heightMm = Math.Max(4.0, Math.Round(widthMm / aspect, 2, MidpointRounding.AwayFromZero));
                }
            }

            return (widthMm, heightMm);
        }

        private bool ImportImageElementFromBytes(byte[] bytes, string extension, double offsetMm = 0, string? sourceLabel = null, MmPoint? explicitPositionMm = null)
        {
            if (!_isDesignMode || _currentLoaded == null || bytes == null || bytes.Length == 0) return false;
            try
            {
                var ext = string.IsNullOrWhiteSpace(extension) ? ".png" : extension;
                var assetName = _currentLoaded.AddOrDeduplicateImageAsset(bytes, ext);

                // Compute aspect-ratio-preserving snug size fitting comfortably on the label
                var (widthMm, heightMm) = ComputeImportedImageSizeMm(bytes, _currentLoaded.Template.Page);

                var xMm = explicitPositionMm.HasValue
                    ? explicitPositionMm.Value.XMm
                    : Math.Round(4 + offsetMm, 2, MidpointRounding.AwayFromZero);
                var yMm = explicitPositionMm.HasValue
                    ? explicitPositionMm.Value.YMm
                    : Math.Round(4 + offsetMm, 2, MidpointRounding.AwayFromZero);

                _undoRedo.PushSnapshot(_currentLoaded.Template);
                _currentLoaded.Template.Elements.Add(new ImageElement
                {
                    XMm = xMm,
                    YMm = yMm,
                    WidthMm = widthMm,
                    HeightMm = heightMm,
                    AssetFileName = assetName,
                    KeepAspectRatio = true
                });
                RefreshElementsTree(_currentLoaded.Template.Elements.Count - 1);
                RefreshLivePreview();
                UpdateUndoRedoButtonStates();
                RefreshTemplateTabsBar();
                UpdateUndoRedoButtonStates();
                StatusBarText.Text = string.IsNullOrWhiteSpace(sourceLabel)
                    ? $"已导入图片（{widthMm:0.#}×{heightMm:0.#} mm）"
                    : $"已粘贴 {sourceLabel}（{widthMm:0.#}×{heightMm:0.#} mm）";
                return true;
            }
            catch (LabelCraftException ex)
            {
                _logger.LogError("DesignerImage", ex.ErrorCode.ToString(), "导入模板图片失败。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(ex.ErrorCode, ex.Message);
                ShowNotification(safeMsg, "图片导入失败", MessageBoxImage.Warning);
                StatusBarText.Text = $"图片导入失败：{safeMsg}";
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError("DesignerImage", LabelCraftErrorCode.TemplateCorrupted.ToString(), "读取或导入模板图片发生异常。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(LabelCraftErrorCode.TemplateCorrupted, "无法读取所选图片文件，请检查文件格式与访问权限。");
                ShowNotification(safeMsg, "图片导入失败", MessageBoxImage.Warning);
                StatusBarText.Text = $"图片导入失败：{safeMsg}";
                return false;
            }
        }

        private bool ImportImageElementFromFile(string imagePath)
        {
            if (!_isDesignMode || _currentLoaded == null || string.IsNullOrWhiteSpace(imagePath)) return false;
            try
            {
                var bytes = File.ReadAllBytes(imagePath);
                var ext = Path.GetExtension(imagePath);
                return ImportImageElementFromBytes(bytes, ext, sourceLabel: Path.GetFileName(imagePath));
            }
            catch (Exception ex)
            {
                _logger.LogError("DesignerImage", LabelCraftErrorCode.TemplateCorrupted.ToString(), "读取或导入模板图片发生异常。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(LabelCraftErrorCode.TemplateCorrupted, "无法读取所选图片文件，请检查文件格式与访问权限。");
                ShowNotification(safeMsg, "图片导入失败", MessageBoxImage.Warning);
                StatusBarText.Text = $"图片导入失败：{safeMsg}";
                return false;
            }
        }

        private void OnReplaceSelectedImageClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null || ElementsTreeList.SelectedIndex < 0) return;
            if (_currentLoaded.Template.Elements[ElementsTreeList.SelectedIndex] is not ImageElement) return;
            var dlg = new OpenFileDialog { Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp" };
            if (dlg.ShowDialog(this) != true) return;
            ReplaceSelectedImageAssetFromFile(dlg.FileName);
        }

        internal bool ReplaceSelectedImageAssetFromFileForTest(string imagePath)
            => ReplaceSelectedImageAssetFromFile(imagePath);

        private bool ReplaceSelectedImageAssetFromFile(string imagePath)
        {
            if (!_isDesignMode || _currentLoaded == null || string.IsNullOrWhiteSpace(imagePath)) return false;
            var selectedIdx = ElementsTreeList.SelectedIndex;
            if (selectedIdx < 0 || selectedIdx >= _currentLoaded.Template.Elements.Count) return false;
            if (_currentLoaded.Template.Elements[selectedIdx] is not ImageElement imgEl) return false;

            try
            {
                var bytes = File.ReadAllBytes(imagePath);
                var ext = Path.GetExtension(imagePath);
                var assetName = _currentLoaded.AddOrDeduplicateImageAsset(bytes, ext);
                _undoRedo.PushSnapshot(_currentLoaded.Template);
                imgEl.AssetFileName = assetName;
                RefreshElementsTree(selectedIdx);
                RefreshLivePreview();
                StatusBarText.Text = $"已更换图片资源：{assetName}";
                return true;
            }
            catch (LabelCraftException ex)
            {
                _logger.LogError("DesignerImage", ex.ErrorCode.ToString(), "更换模板图片失败。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(ex.ErrorCode, ex.Message);
                ShowNotification(safeMsg, "更换图片失败", MessageBoxImage.Warning);
                StatusBarText.Text = $"更换图片失败：{safeMsg}";
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError("DesignerImage", LabelCraftErrorCode.TemplateCorrupted.ToString(), "读取或更换模板图片发生异常。", ex);
                var safeMsg = DailyPrintWorkbenchService.SanitizeErrorMessage(LabelCraftErrorCode.TemplateCorrupted, "无法读取所选图片文件，请检查文件格式与访问权限。");
                ShowNotification(safeMsg, "更换图片失败", MessageBoxImage.Warning);
                StatusBarText.Text = $"更换图片失败：{safeMsg}";
                return false;
            }
        }

        private List<int> GetSelectedElementIndices()
        {
            if (_currentLoaded == null || ElementsTreeList == null)
            {
                return new List<int>();
            }

            return ElementsTreeList.SelectedItems.Cast<object>()
                .Select(item => ElementsTreeList.Items.IndexOf(item))
                .Where(idx => idx >= 0 && idx < _currentLoaded.Template.Elements.Count)
                .Distinct()
                .OrderBy(idx => idx)
                .ToList();
        }

        private void UpdateArrangementButtonStates()
        {
            if (AlignLeftBtn == null || DistributeHBtn == null)
            {
                return;
            }

            var count = (_isDesignMode && _currentLoaded != null) ? GetSelectedElementIndices().Count : 0;
            var canAlign = ElementArrangementService.CanApply(count, ElementArrangementAction.AlignLeft);
            var canDistribute = ElementArrangementService.CanApply(count, ElementArrangementAction.DistributeHorizontal);

            AlignLeftBtn.IsEnabled = canAlign;
            AlignCenterHBtn.IsEnabled = canAlign;
            AlignRightBtn.IsEnabled = canAlign;
            AlignTopBtn.IsEnabled = canAlign;
            AlignCenterVBtn.IsEnabled = canAlign;
            AlignBottomBtn.IsEnabled = canAlign;
            DistributeHBtn.IsEnabled = canDistribute;
            DistributeVBtn.IsEnabled = canDistribute;
        }

        internal void SelectElementsForTest(IEnumerable<int> indices) => SelectElementsByIndices(indices);

        private void SelectElementsByIndices(IEnumerable<int> indices, int? scrollTargetIndex = null)
        {
            if (_currentLoaded == null) return;
            var valid = indices
                .Where(i => i >= 0 && i < _currentLoaded.Template.Elements.Count && i < ElementsTreeList.Items.Count)
                .Distinct()
                .OrderBy(i => i)
                .ToList();

            _isSyncingSelection = true;
            try
            {
                ElementsTreeList.SelectedItems.Clear();
                foreach (var idx in valid)
                {
                    ElementsTreeList.SelectedItems.Add(ElementsTreeList.Items[idx]);
                }

                _selectedElementId = valid.Count > 0 ? _currentLoaded.Template.Elements[valid[0]].Id : null;
            }
            finally
            {
                _isSyncingSelection = false;
            }

            SyncPropertyInspectorFromSelection();
            UpdateCanvasSelectionOverlay();
            UpdateArrangementButtonStates();

            int? resolvedScrollTarget = null;
            if (scrollTargetIndex.HasValue && valid.Contains(scrollTargetIndex.Value))
            {
                resolvedScrollTarget = scrollTargetIndex.Value;
            }
            else if (valid.Count > 0)
            {
                resolvedScrollTarget = valid[0];
            }

            if (resolvedScrollTarget.HasValue)
            {
                EnsureElementsTreeItemVisible(resolvedScrollTarget.Value);
            }
            else
            {
                _elementsTreeScrollRequestId++;
            }
        }

        internal bool ArrangeSelectedElementsForTest(ElementArrangementAction action) => ArrangeSelectedElements(action);

        internal void UndoForTest() => OnUndoClick(this, new RoutedEventArgs());

        internal void RedoForTest() => OnRedoClick(this, new RoutedEventArgs());

        private bool ArrangeSelectedElements(ElementArrangementAction action)
        {
            if (!_isDesignMode || _currentLoaded == null)
            {
                return false;
            }

            var indices = GetSelectedElementIndices();
            var applied = ElementArrangementService.Apply(
                _currentLoaded.Template,
                indices,
                action,
                onBeforeMutate: () => _undoRedo.PushSnapshot(_currentLoaded.Template));

            if (!applied)
            {
                return false;
            }

            RefreshElementsTree(indices[0]);
            SelectElementsByIndices(indices);
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            return true;
        }

        private void OnAlignLeftClick(object sender, RoutedEventArgs e) => ArrangeSelectedElements(ElementArrangementAction.AlignLeft);
        private void OnAlignCenterHClick(object sender, RoutedEventArgs e) => ArrangeSelectedElements(ElementArrangementAction.AlignCenterHorizontal);
        private void OnAlignRightClick(object sender, RoutedEventArgs e) => ArrangeSelectedElements(ElementArrangementAction.AlignRight);
        private void OnAlignTopClick(object sender, RoutedEventArgs e) => ArrangeSelectedElements(ElementArrangementAction.AlignTop);
        private void OnAlignCenterVClick(object sender, RoutedEventArgs e) => ArrangeSelectedElements(ElementArrangementAction.AlignCenterVertical);
        private void OnAlignBottomClick(object sender, RoutedEventArgs e) => ArrangeSelectedElements(ElementArrangementAction.AlignBottom);
        private void OnDistributeHorizontalClick(object sender, RoutedEventArgs e) => ArrangeSelectedElements(ElementArrangementAction.DistributeHorizontal);
        private void OnDistributeVerticalClick(object sender, RoutedEventArgs e) => ArrangeSelectedElements(ElementArrangementAction.DistributeVertical);

        internal bool CopySelectedElementsForTest(bool isTextInputFocused = false)
            => TryHandleDesignerCopyKey(isTextInputFocused);

        internal bool PasteClipboardElementsForTest(bool isTextInputFocused = false)
            => TryHandleDesignerPasteKey(isTextInputFocused);

        private bool TryHandleDesignerCopyKey(bool isTextInputFocused)
        {
            if (!_isDesignMode || _currentLoaded == null || _canvasInteraction.IsInteracting || isTextInputFocused)
            {
                return false;
            }

            var indices = GetSelectedElementIndices();
            var copied = CanvasSnapAndEditService.CopySelectedElementsToClipboard(_currentLoaded.Template, indices);
            if (copied.Count == 0)
            {
                return false;
            }

            _elementClipboard = copied;
            _clipboardPasteCount = 0;
            _internalCopyClipboardSeq = GetClipboardSequenceNumber();
            StatusBarText.Text = $"已复制 {copied.Count} 个元素（按 Ctrl+V 粘贴）";
            return true;
        }

        private bool TryHandleDesignerPasteKey(bool isTextInputFocused)
        {
            if (!_isDesignMode || _currentLoaded == null || _canvasInteraction.IsInteracting || isTextInputFocused)
            {
                return false;
            }

            // If an external image was copied to Windows clipboard after our last internal Ctrl+C (or internal clipboard is empty), paste external image first!
            var currentClipboardSeq = GetClipboardSequenceNumber();
            var externalClipboardUpdated = currentClipboardSeq != _internalCopyClipboardSeq;
            if ((externalClipboardUpdated || _elementClipboard.Count == 0) && HasExternalClipboardImage())
            {
                if (TryPasteExternalImageFromClipboard())
                {
                    return true;
                }
            }

            if (_elementClipboard.Count == 0)
            {
                return false;
            }

            var nextOffsetMm = 2.0 * (_clipboardPasteCount + 1);
            var added = CanvasSnapAndEditService.PasteElementsFromClipboard(
                _currentLoaded.Template,
                _elementClipboard,
                offsetMm: nextOffsetMm,
                onBeforeMutate: () => _undoRedo.PushSnapshot(_currentLoaded.Template));

            if (added.Count == 0)
            {
                return false;
            }

            _clipboardPasteCount++;
            RefreshElementsTree(added[0]);
            SelectElementsByIndices(added);
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            StatusBarText.Text = $"已粘贴 {added.Count} 个元素";
            return true;
        }

        internal bool DeleteSelectedElementsForTest() => DeleteSelectedElements();

        private bool DeleteSelectedElements()
        {
            if (!_isDesignMode || _currentLoaded == null) return false;
            var allIndices = GetSelectedElementIndices();
            var indices = allIndices
                .Where(i => i >= 0 && i < _currentLoaded.Template.Elements.Count &&
                            TemplateLayerResolver.IsElementEditableOnCanvas(_currentLoaded.Template, _currentLoaded.Template.Elements[i]))
                .ToList();
            if (allIndices.Count > 0 && indices.Count == 0)
            {
                StatusBarText.Text = "选中的对象所在层已锁定或隐藏，无法删除。";
                return false;
            }
            var deleted = CanvasSnapAndEditService.DeleteSelectedElements(
                _currentLoaded.Template,
                indices,
                onBeforeMutate: () => _undoRedo.PushSnapshot(_currentLoaded.Template));

            if (!deleted) return false;
            RefreshElementsTree();
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            StatusBarText.Text = $"已删除 {indices.Count} 个元素";
            return true;
        }

        private void OnSelectedElementChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingSelection) return;
            _elementsTreeScrollRequestId++;
            if (_currentLoaded != null && ElementsTreeList.SelectedIndex >= 0 && ElementsTreeList.SelectedIndex < _currentLoaded.Template.Elements.Count)
            {
                _selectedElementId = _currentLoaded.Template.Elements[ElementsTreeList.SelectedIndex].Id;
            }
            else
            {
                _selectedElementId = null;
            }

            SyncPropertyInspectorFromSelection();
            UpdateCanvasSelectionOverlay();
            UpdateUndoRedoButtonStates();
            UpdateArrangementButtonStates();
            RefreshLayersPanel();
        }

        private void TryApplyInspectorLive()
        {
            if (_isSyncingInspector || _isBindingTemplate || _isSyncingSelection || !_isDesignMode || _suppressModalDialogs)
            {
                return;
            }

            ApplySelectedElementPropsInternal();
        }

        private void OnInspectorTextBoxCommit(object sender, KeyboardFocusChangedEventArgs e)
        {
            TryApplyInspectorLive();
        }

        private void OnInspectorTextBoxPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                TryApplyInspectorLive();
                DesignerCanvasSurface?.Focus();
            }
        }

        private void OnInspectorComboCommit(object sender, EventArgs e)
        {
            TryApplyInspectorLive();
        }

        private void OnInspectorComboSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox cb && (cb.IsDropDownOpen || cb.IsKeyboardFocusWithin))
            {
                TryApplyInspectorLive();
            }
        }

        private void OnInspectorCheckBoxClick(object sender, RoutedEventArgs e)
        {
            TryApplyInspectorLive();
        }

        private void OnApplyElementPropsClick(object sender, RoutedEventArgs e)
        {
            ApplySelectedElementPropsInternal();
        }

        private void SyncQuickFormatBarFromSelection(LabelElement? el)
        {
            if (QuickFontFamilyCombo == null || QuickRotate90Btn == null) return;

            var canEdit = _isDesignMode && el != null;
            QuickRotate90Btn.IsEnabled = canEdit && ElementPropertyService.SupportsRotation(el);
            if (QuickPropertiesBtn != null) QuickPropertiesBtn.IsEnabled = canEdit;

            var isText = canEdit && el is TextElement;
            QuickFontFamilyCombo.IsEnabled = isText;
            QuickFontSizeCombo.IsEnabled = isText;
            QuickBoldToggle.IsEnabled = isText;
            QuickItalicToggle.IsEnabled = isText;
            QuickAlignLeftBtn.IsEnabled = isText;
            QuickAlignCenterBtn.IsEnabled = isText;
            QuickAlignRightBtn.IsEnabled = isText;

            if (isText && el is TextElement textEl)
            {
                QuickFontFamilyCombo.ItemsSource = PropTextFontFamilyCombo.ItemsSource;
                QuickFontFamilyCombo.SelectedItem = PropTextFontFamilyCombo.SelectedItem;
                var sizeText = textEl.FontSizePt.ToString("0.##", CultureInfo.InvariantCulture);
                QuickFontSizeCombo.SelectedItem = sizeText;
                QuickBoldToggle.IsChecked = textEl.IsBold;
                QuickItalicToggle.IsChecked = textEl.IsItalic;
                QuickAlignLeftBtn.IsChecked = textEl.Alignment == LabelCraft.Core.Models.TextAlignment.Left;
                QuickAlignCenterBtn.IsChecked = textEl.Alignment == LabelCraft.Core.Models.TextAlignment.Center;
                QuickAlignRightBtn.IsChecked = textEl.Alignment == LabelCraft.Core.Models.TextAlignment.Right;
            }
            else
            {
                QuickBoldToggle.IsChecked = false;
                QuickItalicToggle.IsChecked = false;
                QuickAlignLeftBtn.IsChecked = false;
                QuickAlignCenterBtn.IsChecked = false;
                QuickAlignRightBtn.IsChecked = false;
            }

            var isStroke = canEdit && (el is LineElement or RectElement);
            QuickStrokeThicknessCombo.IsEnabled = isStroke;
            if (isStroke)
            {
                var strokeMm = el is LineElement le ? le.StrokeThicknessMm : ((RectElement)el!).StrokeThicknessMm;
                QuickStrokeThicknessCombo.SelectedItem = strokeMm.ToString("0.#", CultureInfo.InvariantCulture);
            }
            else
            {
                QuickStrokeThicknessCombo.SelectedIndex = -1;
            }

            var isShape = canEdit && el is RectElement;
            if (QuickDashStyleCombo != null)
            {
                QuickDashStyleCombo.IsEnabled = isShape;
                QuickDashStyleCombo.SelectedItem = isShape && el is RectElement shapeEl
                    ? ElementPropertyService.ShapeDashStyleOptions.FirstOrDefault(d => d.Value == shapeEl.DashStyle)
                    : null;
            }
            if (QuickShapeFillToggle != null)
            {
                if (isShape && el is RectElement shapeEl)
                {
                    var canFill = RectElement.ShapeSupportsFill(shapeEl.ShapeKind, shapeEl.ArcClosure);
                    QuickShapeFillToggle.IsEnabled = canFill;
                    QuickShapeFillToggle.IsChecked = canFill && shapeEl.IsFilled;
                }
                else
                {
                    QuickShapeFillToggle.IsEnabled = false;
                    QuickShapeFillToggle.IsChecked = false;
                }
            }
        }

        internal void QuickRotateSelected90ForTest() => OnQuickRotate90Click(this, new RoutedEventArgs());

        private void ApplyQuickMutation(Action<LabelElement> mutate, string statusText)
        {
            if (_isSyncingInspector || !_isDesignMode || _currentLoaded == null || ElementsTreeList.SelectedIndex < 0) return;
            var idx = ElementsTreeList.SelectedIndex;
            if (idx >= _currentLoaded.Template.Elements.Count) return;

            _undoRedo.PushSnapshot(_currentLoaded.Template);
            var el = _currentLoaded.Template.Elements[idx];
            mutate(el);
            RefreshElementsTree(idx);
            SyncPropertyInspectorFromSelection();
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            StatusBarText.Text = statusText;
        }

        private void OnQuickFontFamilyChanged(object sender, EventArgs e)
        {
            if (_isSyncingInspector || QuickFontFamilyCombo.SelectedItem is not FontFamilyOptionItem opt) return;
            ApplyQuickMutation(el =>
            {
                if (el is TextElement te) te.FontFamily = opt.FamilyName;
            }, $"已切换字体：{opt.FamilyName}");
        }

        private void OnQuickFontFamilySelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (QuickFontFamilyCombo.IsDropDownOpen || QuickFontFamilyCombo.IsKeyboardFocusWithin)
            {
                OnQuickFontFamilyChanged(sender, e);
            }
        }

        private void OnQuickFontSizeChanged(object sender, EventArgs e)
        {
            if (_isSyncingInspector || QuickFontSizeCombo.SelectedItem is not string sizeStr) return;
            if (!double.TryParse(sizeStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var pt) || pt <= 0) return;
            ApplyQuickMutation(el =>
            {
                if (el is TextElement te)
                {
                    te.FontSizePt = pt;
                    if (te.AutoFitMinFontSizePt.HasValue && te.AutoFitMinFontSizePt.Value > pt + 1e-6)
                    {
                        te.AutoFitMinFontSizePt = pt;
                    }
                }
            }, $"已设置字号：{pt:0.##} pt");
        }

        private void OnQuickFontSizeSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (QuickFontSizeCombo.IsDropDownOpen || QuickFontSizeCombo.IsKeyboardFocusWithin)
            {
                OnQuickFontSizeChanged(sender, e);
            }
        }

        private void OnQuickBoldClick(object sender, RoutedEventArgs e)
        {
            if (_isSyncingInspector) return;
            var isBold = QuickBoldToggle.IsChecked == true;
            ApplyQuickMutation(el =>
            {
                if (el is TextElement te) te.IsBold = isBold;
            }, isBold ? "已开启粗体" : "已取消粗体");
        }

        private void OnQuickItalicClick(object sender, RoutedEventArgs e)
        {
            if (_isSyncingInspector) return;
            var isItalic = QuickItalicToggle.IsChecked == true;
            ApplyQuickMutation(el =>
            {
                if (el is TextElement te) te.IsItalic = isItalic;
            }, isItalic ? "已开启斜体" : "已取消斜体");
        }

        private void OnQuickAlignLeftClick(object sender, RoutedEventArgs e) => ApplyQuickTextAlignment(LabelCraft.Core.Models.TextAlignment.Left, "左对齐");
        private void OnQuickAlignCenterClick(object sender, RoutedEventArgs e) => ApplyQuickTextAlignment(LabelCraft.Core.Models.TextAlignment.Center, "水平居中");
        private void OnQuickAlignRightClick(object sender, RoutedEventArgs e) => ApplyQuickTextAlignment(LabelCraft.Core.Models.TextAlignment.Right, "右对齐");

        private void ApplyQuickTextAlignment(LabelCraft.Core.Models.TextAlignment align, string label)
        {
            if (_isSyncingInspector) return;
            ApplyQuickMutation(el =>
            {
                if (el is TextElement te) te.Alignment = align;
            }, $"已设置文本{label}");
        }

        private void OnQuickStrokeThicknessChanged(object sender, EventArgs e)
        {
            if (_isSyncingInspector || QuickStrokeThicknessCombo.SelectedItem is not string valStr) return;
            if (!double.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var mm) || mm <= 0) return;
            ApplyQuickMutation(el =>
            {
                if (el is LineElement le) le.StrokeThicknessMm = mm;
                else if (el is RectElement re) re.StrokeThicknessMm = mm;
            }, $"已设置线宽：{mm:0.##} mm");
        }

        private void OnQuickStrokeThicknessSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (QuickStrokeThicknessCombo.IsDropDownOpen || QuickStrokeThicknessCombo.IsKeyboardFocusWithin)
            {
                OnQuickStrokeThicknessChanged(sender, e);
            }
        }

        private void OnQuickDashStyleChanged(object sender, EventArgs e)
        {
            if (_isSyncingInspector || QuickDashStyleCombo?.SelectedItem is not ShapeDashStyleOptionItem opt) return;
            ApplyQuickMutation(el =>
            {
                if (el is RectElement re) re.DashStyle = opt.Value;
            }, $"已设置线型：{opt.Label}");
        }

        private void OnQuickDashStyleSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (QuickDashStyleCombo != null && (QuickDashStyleCombo.IsDropDownOpen || QuickDashStyleCombo.IsKeyboardFocusWithin))
            {
                OnQuickDashStyleChanged(sender, e);
            }
        }

        private void OnQuickShapeFillClick(object sender, RoutedEventArgs e)
        {
            if (_isSyncingInspector || QuickShapeFillToggle == null) return;
            var filled = QuickShapeFillToggle.IsChecked == true;
            ApplyQuickMutation(el =>
            {
                if (el is RectElement re && RectElement.ShapeSupportsFill(re.ShapeKind, re.ArcClosure))
                {
                    re.IsFilled = filled;
                    if (!filled && re.StrokeThicknessMm <= 0)
                    {
                        re.StrokeThicknessMm = 0.2;
                    }
                }
            }, filled ? "已开启黑色实心填充 (1bpp)" : "已切换为无填充（仅描边）");
        }

        private void PopulateInspectorShapeControls(RectElement rectEl)
        {
            PropShapeKindCombo.SelectedItem = ElementPropertyService.ShapeKindOptions.FirstOrDefault(k => k.Value == rectEl.ShapeKind)
                ?? ElementPropertyService.ShapeKindOptions[0];
            PropRectThicknessBox.Text = rectEl.StrokeThicknessMm.ToString("0.##", CultureInfo.InvariantCulture);
            PropShapeDashStyleCombo.SelectedItem = ElementPropertyService.ShapeDashStyleOptions.FirstOrDefault(d => d.Value == rectEl.DashStyle)
                ?? ElementPropertyService.ShapeDashStyleOptions[0];

            var supportsFill = RectElement.ShapeSupportsFill(rectEl.ShapeKind, rectEl.ArcClosure);
            PropShapeFilledCheck.IsEnabled = supportsFill;
            PropShapeFilledCheck.IsChecked = supportsFill && rectEl.IsFilled;
            PropShapeFillHintText.Visibility = supportsFill ? Visibility.Collapsed : Visibility.Visible;

            PropRectCornerRadiusBox.Text = rectEl.CornerRadiusMm.ToString("0.##", CultureInfo.InvariantCulture);
            PropShapeSidesBox.Text = (rectEl.Sides ?? ShapeLibraryCatalog.GetDefaultSides(rectEl.ShapeKind)).ToString(CultureInfo.InvariantCulture);
            PropShapeInnerRatioBox.Text = (rectEl.InnerRatio ?? ShapeLibraryCatalog.GetDefaultInnerRatio(rectEl.ShapeKind)).ToString("0.##", CultureInfo.InvariantCulture);

            if (ShapeLibraryCatalog.TryGetAdjustRatio1Range(rectEl.ShapeKind, out _, out _, out var def1))
            {
                PropShapeAdjust1Box.Text = (rectEl.AdjustRatio1 ?? def1).ToString("0.##", CultureInfo.InvariantCulture);
            }
            if (ShapeLibraryCatalog.TryGetAdjustRatio2Range(rectEl.ShapeKind, out _, out _, out var def2))
            {
                PropShapeAdjust2Box.Text = (rectEl.AdjustRatio2 ?? def2).ToString("0.##", CultureInfo.InvariantCulture);
            }

            PropShapeDoubleArrowCheck.IsChecked = rectEl.IsDoubleArrow;
            PropShapeArcStartBox.Text = (rectEl.ArcStartAngleDeg ?? ShapeLibraryCatalog.DefaultArcStartAngleDeg).ToString("0.##", CultureInfo.InvariantCulture);
            PropShapeArcSweepBox.Text = (rectEl.ArcSweepAngleDeg ?? ShapeLibraryCatalog.DefaultArcSweepAngleDeg).ToString("0.##", CultureInfo.InvariantCulture);
            PropShapeArcClosureCombo.SelectedItem = ElementPropertyService.ShapeArcClosureOptions.FirstOrDefault(c => c.Value == rectEl.ArcClosure)
                ?? ElementPropertyService.ShapeArcClosureOptions[0];

            UpdateInspectorShapeDynamicPanels(rectEl.ShapeKind, rectEl.ArcClosure);
        }

        private void UpdateInspectorShapeDynamicPanels(ShapeKind kind, ShapeArcClosure arcClosure)
        {
            var spec = ElementPropertyService.GetShapeParameterUiSpec(kind);

            PropRectCornerRadiusPanel.Visibility = spec.UsesCornerRadius ? Visibility.Visible : Visibility.Collapsed;
            if (spec.CornerRadiusLabel != null) PropRectCornerRadiusLabel.Text = spec.CornerRadiusLabel;

            PropShapeSidesPanel.Visibility = spec.UsesSides ? Visibility.Visible : Visibility.Collapsed;
            if (spec.SidesLabel != null) PropShapeSidesLabel.Text = spec.SidesLabel;

            PropShapeInnerRatioPanel.Visibility = spec.UsesInnerRatio ? Visibility.Visible : Visibility.Collapsed;
            if (spec.InnerRatioLabel != null) PropShapeInnerRatioLabel.Text = spec.InnerRatioLabel;

            PropShapeAdjust1Panel.Visibility = spec.UsesAdjustRatio1 ? Visibility.Visible : Visibility.Collapsed;
            if (spec.AdjustRatio1Label != null) PropShapeAdjust1Label.Text = spec.AdjustRatio1Label;

            PropShapeAdjust2Panel.Visibility = spec.UsesAdjustRatio2 ? Visibility.Visible : Visibility.Collapsed;
            if (spec.AdjustRatio2Label != null) PropShapeAdjust2Label.Text = spec.AdjustRatio2Label;

            PropShapeDoubleArrowCheck.Visibility = spec.UsesDoubleArrow ? Visibility.Visible : Visibility.Collapsed;
            PropShapeArcPanel.Visibility = spec.UsesArcAngles ? Visibility.Visible : Visibility.Collapsed;

            var supportsFill = RectElement.ShapeSupportsFill(kind, arcClosure);
            PropShapeFilledCheck.IsEnabled = supportsFill;
            if (!supportsFill) PropShapeFilledCheck.IsChecked = false;
            PropShapeFillHintText.Visibility = supportsFill ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnPropShapeKindCommit(object sender, EventArgs e)
        {
            if (_isSyncingInspector || PropShapeKindCombo?.SelectedItem is not ShapeKindOptionItem opt) return;
            PrepareInspectorDefaultsForShapeKind(opt.Value);
            TryApplyInspectorLive();
        }

        private void OnPropShapeKindSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingInspector) return;
            if (PropShapeKindCombo != null && (PropShapeKindCombo.IsDropDownOpen || PropShapeKindCombo.IsKeyboardFocusWithin) &&
                PropShapeKindCombo.SelectedItem is ShapeKindOptionItem opt)
            {
                PrepareInspectorDefaultsForShapeKind(opt.Value);
                TryApplyInspectorLive();
            }
        }

        private void PrepareInspectorDefaultsForShapeKind(ShapeKind newKind)
        {
            var prevSync = _isSyncingInspector;
            _isSyncingInspector = true;
            try
            {
                if (newKind == ShapeKind.RoundedRectangle || newKind == ShapeKind.ChamferedRectangle)
                {
                    if (!double.TryParse(PropRectCornerRadiusBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) || r <= 0)
                    {
                        PropRectCornerRadiusBox.Text = "2";
                    }
                }
                PropShapeSidesBox.Text = ShapeLibraryCatalog.GetDefaultSides(newKind).ToString(CultureInfo.InvariantCulture);
                PropShapeInnerRatioBox.Text = ShapeLibraryCatalog.GetDefaultInnerRatio(newKind).ToString("0.##", CultureInfo.InvariantCulture);
                if (ShapeLibraryCatalog.TryGetAdjustRatio1Range(newKind, out _, out _, out var def1))
                {
                    PropShapeAdjust1Box.Text = def1.ToString("0.##", CultureInfo.InvariantCulture);
                }
                if (ShapeLibraryCatalog.TryGetAdjustRatio2Range(newKind, out _, out _, out var def2))
                {
                    PropShapeAdjust2Box.Text = def2.ToString("0.##", CultureInfo.InvariantCulture);
                }
                if (newKind == ShapeKind.Arc)
                {
                    PropShapeArcStartBox.Text = ShapeLibraryCatalog.DefaultArcStartAngleDeg.ToString("0.##", CultureInfo.InvariantCulture);
                    PropShapeArcSweepBox.Text = ShapeLibraryCatalog.DefaultArcSweepAngleDeg.ToString("0.##", CultureInfo.InvariantCulture);
                    PropShapeArcClosureCombo.SelectedItem = ElementPropertyService.ShapeArcClosureOptions[0];
                }
                var closure = (PropShapeArcClosureCombo.SelectedItem as ShapeArcClosureOptionItem)?.Value ?? ShapeArcClosure.Chord;
                UpdateInspectorShapeDynamicPanels(newKind, closure);
            }
            finally
            {
                _isSyncingInspector = prevSync;
            }
        }

        private void OnPropShapeArcClosureCommit(object sender, EventArgs e)
        {
            if (_isSyncingInspector) return;
            var kind = (PropShapeKindCombo.SelectedItem as ShapeKindOptionItem)?.Value ?? ShapeKind.Arc;
            var closure = (PropShapeArcClosureCombo.SelectedItem as ShapeArcClosureOptionItem)?.Value ?? ShapeArcClosure.Chord;
            UpdateInspectorShapeDynamicPanels(kind, closure);
            TryApplyInspectorLive();
        }

        private void OnPropShapeArcClosureSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingInspector) return;
            if (PropShapeArcClosureCombo != null && (PropShapeArcClosureCombo.IsDropDownOpen || PropShapeArcClosureCombo.IsKeyboardFocusWithin))
            {
                OnPropShapeArcClosureCommit(sender, e);
            }
        }

        private void OnQuickRotate90Click(object sender, RoutedEventArgs e)
        {
            if (_isSyncingInspector) return;
            ApplyQuickMutation(el =>
            {
                var next = el.Rotation switch
                {
                    RotationDegrees.Deg0 => RotationDegrees.Deg90,
                    RotationDegrees.Deg90 => RotationDegrees.Deg180,
                    RotationDegrees.Deg180 => RotationDegrees.Deg270,
                    _ => RotationDegrees.Deg0
                };
                if (el is LineElement or RectElement or BarcodeElement)
                {
                    (el.WidthMm, el.HeightMm) = (el.HeightMm, el.WidthMm);
                }
                el.Rotation = next;
            }, "已顺时针旋转 90°");
        }

        private bool ApplySelectedElementPropsInternal()
        {
            if (!_isDesignMode || _currentLoaded == null || ElementsTreeList.SelectedIndex < 0) return false;
            var selectedIdx = ElementsTreeList.SelectedIndex;
            if (selectedIdx >= _currentLoaded.Template.Elements.Count) return false;
            var el = _currentLoaded.Template.Elements[selectedIdx];

            var rotation = PropRotationCombo.SelectedIndex switch
            {
                1 => RotationDegrees.Deg90,
                2 => RotationDegrees.Deg180,
                3 => RotationDegrees.Deg270,
                _ => RotationDegrees.Deg0
            };

            var editInput = new ElementPropertyEditInput(
                XText: PropXBox.Text,
                YText: PropYBox.Text,
                WText: PropWBox.Text,
                HText: PropHBox.Text,
                Rotation: rotation,
                FontFamily: (PropTextFontFamilyCombo.SelectedItem as FontFamilyOptionItem)?.FamilyName,
                FontSizePtText: PropTextFontSizeBox.Text,
                IsBold: PropTextBoldCheck.IsChecked == true,
                IsItalic: PropTextItalicCheck.IsChecked == true,
                Alignment: (PropTextAlignCombo.SelectedItem as TextAlignmentOptionItem)?.Value ?? LabelCraft.Core.Models.TextAlignment.Left,
                LineSpacingText: PropTextLineSpacingBox.Text,
                WordWrap: PropTextWordWrapCheck.IsChecked == true,
                Symbology: (PropBarcodeSymbologyCombo.SelectedItem as SymbologyOptionItem)?.Value ?? BarcodeSymbology.Code128,
                ShowHumanReadableText: PropBarcodeShowHriCheck.IsChecked == true,
                HriPosition: (PropBarcodeHriPosCombo.SelectedItem as HriPositionOptionItem)?.Value ?? HriPosition.Bottom,
                HriFontSizePtText: PropBarcodeHriFontSizeBox.Text,
                HriFontFamily: (PropBarcodeHriFontFamilyCombo.SelectedItem as FontFamilyOptionItem)?.FamilyName,
                KeepAspectRatio: PropImageKeepAspectCheck.IsChecked == true,
                LineIsHorizontal: (PropLineOrientationCombo.SelectedItem as LineOrientationOptionItem)?.IsHorizontal ?? true,
                LineStrokeThicknessText: PropLineThicknessBox.Text,
                RectStrokeThicknessText: PropRectThicknessBox.Text,
                RectCornerRadiusText: PropRectCornerRadiusBox.Text,
                RectShapeKind: (PropShapeKindCombo.SelectedItem as ShapeKindOptionItem)?.Value,
                RectDashStyle: (PropShapeDashStyleCombo.SelectedItem as ShapeDashStyleOptionItem)?.Value,
                RectIsFilled: PropShapeFilledCheck.IsChecked == true,
                RectInnerRatioText: PropShapeInnerRatioPanel.Visibility == Visibility.Visible ? PropShapeInnerRatioBox.Text : null,
                RectAdjustRatio1Text: PropShapeAdjust1Panel.Visibility == Visibility.Visible ? PropShapeAdjust1Box.Text : null,
                RectAdjustRatio2Text: PropShapeAdjust2Panel.Visibility == Visibility.Visible ? PropShapeAdjust2Box.Text : null,
                RectSidesText: PropShapeSidesPanel.Visibility == Visibility.Visible ? PropShapeSidesBox.Text : null,
                RectArcStartAngleText: PropShapeArcPanel.Visibility == Visibility.Visible ? PropShapeArcStartBox.Text : null,
                RectArcSweepAngleText: PropShapeArcPanel.Visibility == Visibility.Visible ? PropShapeArcSweepBox.Text : null,
                RectArcClosure: (PropShapeArcClosureCombo.SelectedItem as ShapeArcClosureOptionItem)?.Value,
                RectIsDoubleArrow: PropShapeDoubleArrowCheck.Visibility == Visibility.Visible ? PropShapeDoubleArrowCheck.IsChecked == true : null,
                LineOrientation: (PropLineOrientationCombo.SelectedItem as LineOrientationOptionItem)?.Value,
                TextIsUnderline: PropTextUnderlineCheck.IsChecked == true,
                TextIsStrikethrough: PropTextStrikethroughCheck.IsChecked == true,
                TextInvertColors: PropTextInvertCheck.IsChecked == true,
                TextVerticalAlignment: (PropTextVerticalAlignCombo.SelectedItem as TextVerticalAlignmentOptionItem)?.Value,
                TextAutoFitMode: (PropTextAutoFitCombo.SelectedItem as TextAutoFitModeOptionItem)?.Value);

            if (!ElementPropertyService.TryValidate(el, editInput, out var patch, out var propErr) || patch == null)
            {
                ShowNotification(propErr ?? "请输入有效的元素属性值。", "提示", MessageBoxImage.Warning);
                return false;
            }

            ElementContentBindingMode? requestedMode = null;
            string? requestedFixed = null;
            string? requestedFieldId = null;

            if (PropContentPanel.Visibility == Visibility.Visible &&
                PropContentModeCombo.SelectedItem is ContentModeOptionItem modeItem)
            {
                requestedMode = modeItem.Mode;
                requestedFixed = PropFixedTextBox.Text;
                requestedFieldId = (PropFieldRefCombo.SelectedItem as FieldOptionItem)?.FieldId;

                if (requestedMode == ElementContentBindingMode.FieldReference &&
                    (string.IsNullOrWhiteSpace(requestedFieldId) ||
                     !_currentLoaded.Template.Fields.Any(f => string.Equals(f.Id, requestedFieldId, StringComparison.Ordinal))))
                {
                    ShowNotification("请选择一个有效的模板字段作为引用数据源。", "提示", MessageBoxImage.Warning);
                    return false;
                }

                if (requestedMode == ElementContentBindingMode.MultiSegmentPreserved &&
                    !FieldConfigurationService.ValidateSegments(_workingSegments, _currentLoaded.Template, out var segErr))
                {
                    ShowNotification(segErr ?? "多段组合配置无效。", "提示", MessageBoxImage.Warning);
                    return false;
                }
            }

            var oldSymbology = (el as BarcodeElement)?.Symbology;
            var oldShowHri = (el as BarcodeElement)?.ShowHumanReadableText;
            var oldW = el.WidthMm;
            var oldH = el.HeightMm;
            var oldRot = el.Rotation;

            _undoRedo.PushSnapshot(_currentLoaded.Template);
            ElementPropertyService.ApplyPatch(el, patch);

            if (requestedMode.HasValue)
            {
                if (requestedMode.Value == ElementContentBindingMode.MultiSegmentPreserved)
                {
                    FieldConfigurationService.TryApplyElementSegments(
                        el,
                        _currentLoaded.Template,
                        _workingSegments,
                        out _);
                }
                else
                {
                    FieldConfigurationService.TryApplyElementBinding(
                        el,
                        _currentLoaded.Template,
                        requestedMode.Value,
                        requestedFixed,
                        requestedFieldId,
                        out _);
                }
            }

            if (el is BarcodeElement bc)
            {
                var symChanged = oldSymbology.HasValue && bc.Symbology != oldSymbology.Value;
                var oldIs2D = oldSymbology.HasValue && BarcodeElement.Is2DSymbology(oldSymbology.Value);
                var newIs2D = BarcodeElement.Is2DSymbology(bc.Symbology);

                if (symChanged && bc.Symbology is BarcodeSymbology.Gs1_128 or BarcodeSymbology.Gs1DataMatrix)
                {
                    bc.HriGs1Parentheses = true;
                }

                if (symChanged && oldIs2D != newIs2D)
                {
                    if (oldShowHri.HasValue && bc.ShowHumanReadableText == oldShowHri.Value)
                    {
                        bc.ShowHumanReadableText = !newIs2D;
                    }
                    if (bc.XDimensionMm.HasValue)
                    {
                        if (newIs2D && Math.Abs(bc.XDimensionMm.Value - BarcodeLayoutCalculator.Default1DXDimensionMm) < 0.005)
                        {
                            bc.XDimensionMm = BarcodeLayoutCalculator.Default2DXDimensionMm;
                        }
                        else if (!newIs2D && Math.Abs(bc.XDimensionMm.Value - BarcodeLayoutCalculator.Default2DXDimensionMm) < 0.005)
                        {
                            bc.XDimensionMm = BarcodeLayoutCalculator.Default1DXDimensionMm;
                        }
                    }
                    if (!newIs2D && BarcodeLayoutCalculator.GetLocalBarHeightMm(bc) < 5.0)
                    {
                        BarcodeLayoutCalculator.SetLocalBarHeightMm(bc, BarcodeLayoutCalculator.Default1DHeightMm);
                    }
                }

                if (bc.XDimensionMm.HasValue && bc.XDimensionMm.Value > 0)
                {
                    var previewData = ResolveBarcodePreviewData(bc);
                    var rotated90 = BarcodeLayoutCalculator.IsRotated90(bc.Rotation);
                    var rotatedChanged = BarcodeLayoutCalculator.IsRotated90(oldRot) != rotated90;

                    if (!symChanged && !rotatedChanged)
                    {
                        var wChanged = Math.Abs(bc.WidthMm - oldW) > 1e-6;
                        var hChanged = Math.Abs(bc.HeightMm - oldH) > 1e-6;
                        var longAxisChanged = rotated90 ? hChanged : wChanged;
                        var shortAxisChanged = rotated90 ? wChanged : hChanged;
                        if (longAxisChanged || (newIs2D && shortAxisChanged))
                        {
                            var localW = rotated90 ? bc.HeightMm : bc.WidthMm;
                            var localH = rotated90 ? bc.WidthMm : bc.HeightMm;
                            bc.XDimensionMm = BarcodeLayoutCalculator.BackCalculateXDimensionFromBox(
                                bc, previewData, localW, localH, useHeightAxis: newIs2D && !longAxisChanged && shortAxisChanged);
                        }
                    }

                    var metrics = BarcodeLayoutCalculator.CalculateLayout(bc, previewData);
                    BarcodeLayoutCalculator.ApplyNaturalCanvasBounds(bc, metrics);
                }
            }

            RefreshDataSourcesList();
            RefreshElementsTree(selectedIdx);
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            return true;
        }

        private void OnUndoClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            CancelPendingPlacement(updateStatus: false);
            var prev = _undoRedo.UndoWithAssets(_currentLoaded.Template, _currentLoaded.Assets);
            if (prev != null)
            {
                _currentLoaded.Template = prev.Template;
                if (prev.Assets != null)
                {
                    _currentLoaded.Assets.Clear();
                    foreach (var kv in prev.Assets)
                    {
                        _currentLoaded.Assets[kv.Key] = kv.Value;
                    }
                }
                BindLoadedTemplateToUi();
                RefreshAiContextSummary();
            }
        }

        private void OnRedoClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            CancelPendingPlacement(updateStatus: false);
            var next = _undoRedo.RedoWithAssets(_currentLoaded.Template, _currentLoaded.Assets);
            if (next != null)
            {
                _currentLoaded.Template = next.Template;
                if (next.Assets != null)
                {
                    _currentLoaded.Assets.Clear();
                    foreach (var kv in next.Assets)
                    {
                        _currentLoaded.Assets[kv.Key] = kv.Value;
                    }
                }
                BindLoadedTemplateToUi();
                RefreshAiContextSummary();
            }
        }

        internal bool HandleDeleteKeyForTest(bool isTextInputFocused = false)
            => TryHandleDesignerDeleteKey(isTextInputFocused);

        private bool TryHandleDesignerDeleteKey(bool isTextInputFocused)
        {
            if (!_isDesignMode || _currentLoaded == null || _canvasInteraction.IsInteracting || isTextInputFocused)
            {
                return false;
            }

            return DeleteSelectedElements();
        }

        private static bool IsTextInputFocused()
            => Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox;

        internal const double ArrowNudgeStepMm = 1.0;
        internal const double ShiftArrowNudgeStepMm = 0.1;

        internal bool SelectAllElementsForTest() => SelectAllCanvasElements();
        internal bool CutSelectedElementsForTest() => TryHandleDesignerCutKey(isTextInputFocused: false);
        internal bool NudgeSelectedElementsForTest(double dxMm, double dyMm) => TryNudgeSelectedElements(dxMm, dyMm);
        internal bool DispatchWindowPreviewArrowKeyForTest(
            Key key,
            ModifierKeys mods = ModifierKeys.None,
            DependencyObject? focusedElement = null,
            DependencyObject? originalSource = null,
            DependencyObject? mouseCaptured = null)
            => TryHandleWindowPreviewArrowKey(key, mods, focusedElement, originalSource, mouseCaptured);

        private bool SelectAllCanvasElements()
        {
            if (!_isDesignMode || _currentLoaded == null || _currentLoaded.Template.Elements.Count == 0)
            {
                return false;
            }

            SelectElementsByIndices(Enumerable.Range(0, _currentLoaded.Template.Elements.Count));
            StatusBarText.Text = $"已全选 {_currentLoaded.Template.Elements.Count} 个元素";
            return true;
        }

        private bool TryHandleDesignerCutKey(bool isTextInputFocused)
        {
            if (!TryHandleDesignerCopyKey(isTextInputFocused))
            {
                return false;
            }

            return DeleteSelectedElements();
        }

        private bool TryNudgeSelectedElements(double dxMm, double dyMm)
        {
            if (!_isDesignMode || _currentLoaded == null || _canvasInteraction.IsInteracting || _isDragDrawing || _isMeasureToolActive)
            {
                return false;
            }

            var allIndices = GetSelectedElementIndices();
            if (allIndices.Count == 0) return false;
            var indices = allIndices
                .Where(i => i >= 0 && i < _currentLoaded.Template.Elements.Count &&
                            TemplateLayerResolver.IsElementEditableOnCanvas(_currentLoaded.Template, _currentLoaded.Template.Elements[i]))
                .ToList();
            if (indices.Count == 0)
            {
                StatusBarText.Text = "选中的对象所在层已锁定或隐藏，无法微调移动。";
                return false;
            }

            _undoRedo.PushSnapshot(_currentLoaded.Template);
            foreach (var idx in indices)
            {
                var el = _currentLoaded.Template.Elements[idx];
                el.XMm = Math.Round(el.XMm + dxMm, 2, MidpointRounding.AwayFromZero);
                el.YMm = Math.Round(el.YMm + dyMm, 2, MidpointRounding.AwayFromZero);
            }

            RefreshElementsTree(indices[0]);
            SelectElementsByIndices(indices);
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            StatusBarText.Text = $"已微调 {indices.Count} 个元素（{(dxMm >= 0 ? "+" : "")}{dxMm:0.##}, {(dyMm >= 0 ? "+" : "")}{dyMm:0.##} mm）";
            return true;
        }

        private static bool IsArrowKey(Key key)
            => key is Key.Left or Key.Right or Key.Up or Key.Down;

        private bool IsAnyOverlayMenuOrPopupOpen()
            => _isFileMenuOpen
               || FileMenuPopup?.IsOpen == true
               || _isToolsMenuOpen
               || ToolsMenuPopup?.IsOpen == true
               || _isHelpMenuOpen
               || HelpMenuPopup?.IsOpen == true
               || ShapePickerPopup?.IsOpen == true
               || CanvasContextMenu?.IsOpen == true
               || ElementsTreeContextMenu?.IsOpen == true
               || LayersContextMenu?.IsOpen == true
               || IsAnyComboBoxDropDownOpen(this);

        private static bool IsAnyComboBoxDropDownOpen(DependencyObject? root)
        {
            if (root == null) return false;
            var stack = new Stack<DependencyObject>();
            var visited = new HashSet<DependencyObject>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (!visited.Add(current)) continue;

                if (current is ComboBox cb && cb.IsDropDownOpen)
                {
                    return true;
                }

                if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
                {
                    var count = VisualTreeHelper.GetChildrenCount(current);
                    for (var i = 0; i < count; i++)
                    {
                        var child = VisualTreeHelper.GetChild(current, i);
                        if (child != null) stack.Push(child);
                    }
                }

                foreach (var logicalChild in LogicalTreeHelper.GetChildren(current))
                {
                    if (logicalChild is DependencyObject dep)
                    {
                        stack.Push(dep);
                    }
                }
            }

            return false;
        }

        private bool IsExcludedFromArrowNudge(DependencyObject? node)
        {
            var current = node;
            var visited = new HashSet<DependencyObject>();
            while (current != null && visited.Add(current))
            {
                if (ReferenceEquals(current, ElementsTreeList)
                    || ReferenceEquals(current, DataSourcesList)
                    || ReferenceEquals(current, PropSegmentsList))
                {
                    return true;
                }

                if (current is System.Windows.Controls.Primitives.TextBoxBase
                    or PasswordBox
                    or System.Windows.Controls.Primitives.Selector
                    or ListBoxItem
                    or ComboBox
                    or ComboBoxItem
                    or Slider
                    or System.Windows.Controls.ContextMenu
                    or System.Windows.Controls.Primitives.MenuBase
                    or MenuItem
                    or System.Windows.Controls.Primitives.Popup)
                {
                    return true;
                }

                DependencyObject? parent = null;
                if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
                {
                    parent = VisualTreeHelper.GetParent(current);
                }

                parent ??= LogicalTreeHelper.GetParent(current);
                if (parent == null && current is FrameworkElement fe)
                {
                    parent = fe.Parent ?? fe.TemplatedParent;
                }

                current = parent;
            }

            return false;
        }

        private bool TryHandleWindowPreviewArrowKey(
            Key key,
            ModifierKeys mods,
            DependencyObject? focusedElement,
            DependencyObject? originalSource,
            DependencyObject? mouseCaptured = null)
        {
            if (!IsArrowKey(key)) return false;
            if (mods != ModifierKeys.None && mods != ModifierKeys.Shift) return false;
            if (!_isDesignMode || _currentLoaded == null || _canvasInteraction.IsInteracting || _isDragDrawing || _isMeasureToolActive)
            {
                return false;
            }

            if (_inlineEditingElementIndex >= 0 || IsAnyOverlayMenuOrPopupOpen())
            {
                return false;
            }

            if (IsExcludedFromArrowNudge(focusedElement)
                || IsExcludedFromArrowNudge(originalSource)
                || IsExcludedFromArrowNudge(mouseCaptured))
            {
                return false;
            }

            var step = mods == ModifierKeys.Shift ? ShiftArrowNudgeStepMm : ArrowNudgeStepMm;
            return key switch
            {
                Key.Left => TryNudgeSelectedElements(-step, 0),
                Key.Right => TryNudgeSelectedElements(step, 0),
                Key.Up => TryNudgeSelectedElements(0, -step),
                Key.Down => TryNudgeSelectedElements(0, step),
                _ => false
            };
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (TryHandleWindowPreviewArrowKey(
                e.Key,
                Keyboard.Modifiers,
                Keyboard.FocusedElement as DependencyObject,
                e.OriginalSource as DependencyObject,
                Mouse.Captured as DependencyObject))
            {
                e.Handled = true;
            }
        }

        private void OnWindowDeactivated(object? sender, EventArgs e)
            => HandleWindowDeactivated();

        private void HandleWindowDeactivated()
        {
            CloseAllTitleBarMenuPopups();
            ApplyWindowActiveVisualState(isActive: false);
            if (!_isSelectingPlacementImage && _pendingPlacementTool != CanvasPlacementTool.None)
            {
                CancelPendingPlacement(updateStatus: false);
            }
        }

        internal bool DispatchWindowShortcutForTest(Key key, ModifierKeys mods = ModifierKeys.None, bool textFocused = false)
            => HandleWindowKeyShortcut(this, new RoutedEventArgs(), key, Key.None, mods, textFocused, layersListFocused: false);

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && TryCloseOpenTitleBarMenuOnEscape())
            {
                e.Handled = true;
                return;
            }

            if (HandleWindowKeyShortcut(sender, e, e.Key, e.SystemKey, Keyboard.Modifiers, IsTextInputFocused(), IsLayersListFocused()))
            {
                e.Handled = true;
            }
        }

        private bool HandleWindowKeyShortcut(object sender, RoutedEventArgs e, Key key, Key systemKey, ModifierKeys mods, bool textFocused, bool layersListFocused = false)
        {
            if (key == Key.Escape && TryCloseOpenTitleBarMenuOnEscape())
            {
                return true;
            }

            // 1. Function keys (work globally)
            if (key == Key.F5 && mods == ModifierKeys.None)
            {
                OnPreviewClick(sender, e);
                return true;
            }

            if (key == Key.F9 && mods == ModifierKeys.None)
            {
                if (!_isPrinting) OnPrintClick(sender, e);
                return true;
            }

            // 2. Standard Windows Ctrl+Shift shortcuts
            if (mods == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                if (_isDesignMode && key == Key.S)
                {
                    OnSaveAsTemplateClick(sender, e);
                    return true;
                }
                if (_isDesignMode && !textFocused && key == Key.Z && _undoRedo.CanRedo)
                {
                    OnRedoClick(sender, e);
                    return true;
                }
                if (_isDesignMode && !textFocused && key == Key.D && TryHandleDuplicateActiveLayerShortcut())
                {
                    return true;
                }
                if (key == Key.Tab && _openTabs.Count > 1)
                {
                    SwitchToTab((_activeTabIndex - 1 + _openTabs.Count) % _openTabs.Count);
                    return true;
                }
            }

            // 3. Standard Windows Ctrl shortcuts (file, print, tab management — work even when input focused)
            if (mods == ModifierKeys.Control)
            {
                if (key == Key.O)
                {
                    OnOpenTemplateClick(sender, e);
                    return true;
                }
                if (key == Key.P)
                {
                    if (!_isPrinting) OnPrintClick(sender, e);
                    return true;
                }
                if (key == Key.W && _openTabs.Count > 0 && _activeTabIndex >= 0)
                {
                    CloseTab(_activeTabIndex);
                    return true;
                }
                if (key == Key.Tab && _openTabs.Count > 1)
                {
                    SwitchToTab((_activeTabIndex + 1) % _openTabs.Count);
                    return true;
                }
                if (_isDesignMode && key == Key.N)
                {
                    OnNewTemplateClick(sender, e);
                    return true;
                }
                if (_isDesignMode && key == Key.S)
                {
                    OnSaveTemplateClick(sender, e);
                    return true;
                }
            }

            // 4. Design-mode canvas & formatting shortcuts (only when NOT typing in a text box)
            if (!_isDesignMode) return false;

            if (mods == ModifierKeys.Alt && (systemKey == Key.Enter || key == Key.Enter))
            {
                OpenSelectedElementPropertiesDialog();
                return true;
            }

            if (key == Key.Escape && _isMeasureToolActive)
            {
                ExitMeasureTool(updateStatus: true);
                return true;
            }

            if (key == Key.Escape && _pendingPlacementTool != CanvasPlacementTool.None)
            {
                CancelPendingPlacement(updateStatus: true);
                return true;
            }

            if (key == Key.Escape && _canvasInteraction.IsInteracting)
            {
                CancelActiveCanvasInteraction();
                return true;
            }

            if (textFocused) return false;

            if (key == Key.Delete && mods == ModifierKeys.None)
            {
                return TryHandleDesignerDeleteKey(isTextInputFocused: false);
            }

            // Arrow-key precision nudge (1.0 mm; Shift+Arrow = 0.1 mm) is handled in OnWindowPreviewKeyDown
            // so ScrollViewer / keyboard focus navigation cannot swallow arrow keys, and excluded controls
            // (ElementsTreeList, inputs, ComboBox, Popups) are never nudged on bubble either.

            if (mods == ModifierKeys.Control)
            {
                if (key == Key.A && SelectAllCanvasElements())
                {
                    return true;
                }
                else if (key == Key.J && TryHandleDuplicateActiveLayerShortcut())
                {
                    return true;
                }
                else if (key == Key.D && layersListFocused && TryHandleDuplicateActiveLayerShortcut())
                {
                    return true;
                }
                else if (key == Key.C)
                {
                    if (layersListFocused)
                    {
                        return TryCopyActiveLayerToClipboard();
                    }
                    if (TryHandleDesignerCopyKey(isTextInputFocused: false))
                    {
                        return true;
                    }
                }
                else if (key == Key.X && TryHandleDesignerCutKey(isTextInputFocused: false))
                {
                    return true;
                }
                else if (key == Key.V)
                {
                    if (layersListFocused)
                    {
                        return TryPasteCopiedLayer();
                    }
                    if (TryHandleDesignerPasteKey(isTextInputFocused: false))
                    {
                        return true;
                    }
                }
                else if (key == Key.Z && _undoRedo.CanUndo)
                {
                    OnUndoClick(sender, e);
                    return true;
                }
                else if (key == Key.Y && _undoRedo.CanRedo)
                {
                    OnRedoClick(sender, e);
                    return true;
                }
                else if (key == Key.B && QuickBoldToggle != null && QuickBoldToggle.IsEnabled)
                {
                    QuickBoldToggle.IsChecked = QuickBoldToggle.IsChecked != true;
                    OnQuickBoldClick(sender, e);
                    return true;
                }
                else if (key == Key.I && QuickItalicToggle != null && QuickItalicToggle.IsEnabled)
                {
                    QuickItalicToggle.IsChecked = QuickItalicToggle.IsChecked != true;
                    OnQuickItalicClick(sender, e);
                    return true;
                }
                else if (key == Key.R && QuickRotate90Btn != null && QuickRotate90Btn.IsEnabled)
                {
                    OnQuickRotate90Click(sender, e);
                    return true;
                }
                else if (key == Key.OemPlus || key == Key.Add)
                {
                    OnZoomInClick(sender, e);
                    return true;
                }
                else if (key == Key.OemMinus || key == Key.Subtract)
                {
                    OnZoomOutClick(sender, e);
                    return true;
                }
                else if (key == Key.D0 || key == Key.NumPad0)
                {
                    OnZoom100Click(sender, e);
                    return true;
                }
            }

            return false;
        }
    }
}
