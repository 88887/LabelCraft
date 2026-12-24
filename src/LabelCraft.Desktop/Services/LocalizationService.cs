using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Packaging;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Xml.Linq;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Localization;

namespace LabelCraft.Desktop.Services
{
    /// <summary>
    /// Centralized WPF runtime localization service supporting zh-CN, en-US, and vi-VN
    /// with instant zero-restart switching via merged ResourceDictionaries AND an
    /// attached logical/visual tree phrase translator covering all views & dialogs (REQ-LOC-01..03).
    /// </summary>
    public static class LocalizationService
    {
        private const string DictionaryPathPrefix = "Resources/Strings.";
        private static readonly object SyncRoot = new object();
        private static readonly Dictionary<string, ResourceDictionary> LoadedDictionaries =
            new Dictionary<string, ResourceDictionary>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, IReadOnlyDictionary<string, string>> LoadedStringTables =
            new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        static LocalizationService()
        {
            // Ensure pack:// URI scheme is registered even on MTA background threads or headless tests.
            _ = PackUriHelper.UriSchemePack;
            if (!UriParser.IsKnownScheme("pack"))
            {
                _ = Application.ResourceAssembly;
            }
        }

        private static readonly Lazy<IReadOnlyDictionary<string, string>> EnPhrases =
            new Lazy<IReadOnlyDictionary<string, string>>(() => LoadEmbeddedPhrases("UiPhrases.en-US.json"));
        private static readonly Lazy<IReadOnlyDictionary<string, string>> ViPhrases =
            new Lazy<IReadOnlyDictionary<string, string>>(() => LoadEmbeddedPhrases("UiPhrases.vi-VN.json"));

        private static readonly DependencyProperty OriginalTextProperty =
            DependencyProperty.RegisterAttached("OriginalText", typeof(string), typeof(LocalizationService), new PropertyMetadata(null));
        private static readonly DependencyProperty LastAppliedTextProperty =
            DependencyProperty.RegisterAttached("LastAppliedText", typeof(string), typeof(LocalizationService), new PropertyMetadata(null));
        private static readonly DependencyProperty OriginalContentProperty =
            DependencyProperty.RegisterAttached("OriginalContent", typeof(string), typeof(LocalizationService), new PropertyMetadata(null));
        private static readonly DependencyProperty LastAppliedContentProperty =
            DependencyProperty.RegisterAttached("LastAppliedContent", typeof(string), typeof(LocalizationService), new PropertyMetadata(null));
        private static readonly DependencyProperty OriginalHeaderProperty =
            DependencyProperty.RegisterAttached("OriginalHeader", typeof(string), typeof(LocalizationService), new PropertyMetadata(null));
        private static readonly DependencyProperty LastAppliedHeaderProperty =
            DependencyProperty.RegisterAttached("LastAppliedHeader", typeof(string), typeof(LocalizationService), new PropertyMetadata(null));
        private static readonly DependencyProperty OriginalToolTipProperty =
            DependencyProperty.RegisterAttached("OriginalToolTip", typeof(string), typeof(LocalizationService), new PropertyMetadata(null));
        private static readonly DependencyProperty LastAppliedToolTipProperty =
            DependencyProperty.RegisterAttached("LastAppliedToolTip", typeof(string), typeof(LocalizationService), new PropertyMetadata(null));
        private static readonly DependencyProperty BoundResourceKeyProperty =
            DependencyProperty.RegisterAttached("BoundResourceKey", typeof(string), typeof(LocalizationService), new PropertyMetadata(null));
        private static readonly DependencyProperty BoundResourceArgsProperty =
            DependencyProperty.RegisterAttached("BoundResourceArgs", typeof(object?[]), typeof(LocalizationService), new PropertyMetadata(null));

        private static string _currentLanguage = CoreLocalization.DefaultLanguage;

        public static string CurrentLanguage
        {
            get
            {
                lock (SyncRoot)
                {
                    return _currentLanguage;
                }
            }
        }

        public static event EventHandler<string>? LanguageChanged;

        public static string GetDictionaryUriString(string languageCode)
        {
            var resolved = CoreLocalization.ResolveOrDefault(languageCode);
            return $"pack://application:,,,/LabelCraft.Desktop;component/{DictionaryPathPrefix}{resolved}.xaml";
        }

        public static string GetRelativeDictionarySource(string languageCode)
        {
            var resolved = CoreLocalization.ResolveOrDefault(languageCode);
            return $"{DictionaryPathPrefix}{resolved}.xaml";
        }

        public static bool ShouldShowFirstRunLanguagePicker(
            bool isVelopackFirstRun,
            string? requestedCliLanguage,
            string? persistedLanguage)
        {
            if (CoreLocalization.NormalizeLanguageCode(requestedCliLanguage) != null)
            {
                return false;
            }

            if (isVelopackFirstRun)
            {
                return true;
            }

            return CoreLocalization.NormalizeLanguageCode(persistedLanguage) == null;
        }

        public static string ApplyLanguage(
            string? languageCode,
            bool persist = false,
            LocalAppConfigService? configService = null)
        {
            var resolved = CoreLocalization.ResolveOrDefault(languageCode);
            bool changed;

            lock (SyncRoot)
            {
                changed = !string.Equals(_currentLanguage, resolved, StringComparison.OrdinalIgnoreCase);
                _currentLanguage = resolved;
            }

            CoreLocalization.CurrentLanguage = resolved;
            var culture = CoreLocalization.GetCultureInfo(resolved);
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;

            ApplyToApplicationResources(resolved);

            if (persist)
            {
                try
                {
                    var svc = configService ?? new LocalAppConfigService();
                    svc.SaveUiLanguage(resolved);
                }
                catch
                {
                    // Never block UI language switch if local config write fails.
                }
            }

            if (changed)
            {
                LanguageChanged?.Invoke(null, resolved);
            }

            return resolved;
        }

        public static string Get(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return string.Empty;
            }

            var current = CurrentLanguage;
            var table = GetOrLoadStringTable(current);
            if (table != null && table.TryGetValue(key, out var val))
            {
                return val;
            }

            if (!string.Equals(current, CoreLocalization.DefaultLanguage, StringComparison.OrdinalIgnoreCase))
            {
                var fallback = GetOrLoadStringTable(CoreLocalization.DefaultLanguage);
                if (fallback != null && fallback.TryGetValue(key, out var fbVal))
                {
                    return fbVal;
                }
            }

            return key;
        }

        public static string Format(string key, params object?[] args)
        {
            var template = Get(key);
            if (args == null || args.Length == 0)
            {
                return template;
            }

            try
            {
                return string.Format(CoreLocalization.GetCultureInfo(CurrentLanguage), template, args);
            }
            catch
            {
                return template;
            }
        }

        /// <summary>
        /// Sets a runtime TextBlock's text from a localization resource key and remembers the key/args
        /// so subsequent zero-restart language switches automatically refresh this dynamic text.
        /// </summary>
        public static void SetLocalizedText(TextBlock target, string resourceKey, params object?[] args)
        {
            if (target == null) return;
            var formatted = args != null && args.Length > 0 ? Format(resourceKey, args) : Get(resourceKey);
            target.ClearValue(OriginalTextProperty);
            target.SetValue(BoundResourceKeyProperty, resourceKey);
            target.SetValue(BoundResourceArgsProperty, args != null && args.Length > 0 ? args : null);
            target.Text = formatted;
            target.SetValue(LastAppliedTextProperty, formatted);
        }

        /// <summary>
        /// Clears a runtime TextBlock's text and detaches any bound resource key / cached original text
        /// so subsequent language switches keep it empty.
        /// </summary>
        public static void ClearLocalizedText(TextBlock target)
        {
            if (target == null) return;
            target.ClearValue(OriginalTextProperty);
            target.ClearValue(LastAppliedTextProperty);
            target.ClearValue(BoundResourceKeyProperty);
            target.ClearValue(BoundResourceArgsProperty);
            target.Text = string.Empty;
        }

        private static readonly DependencyProperty AutoTranslateHookedProperty =
            DependencyProperty.RegisterAttached("AutoTranslateHooked", typeof(bool), typeof(LocalizationService), new PropertyMetadata(false));
        private static readonly DependencyProperty IsApplyingAutoTranslateProperty =
            DependencyProperty.RegisterAttached("IsApplyingAutoTranslate", typeof(bool), typeof(LocalizationService), new PropertyMetadata(false));

        /// <summary>
        /// Hooks a runtime TextBlock (such as MainWindow.StatusBarText) so any Chinese runtime status
        /// written directly to Text is automatically translated to the active language and re-translated
        /// cleanly on subsequent zero-restart language switches.
        /// </summary>
        public static void AttachAutoTranslateTextBlock(TextBlock? target)
        {
            if (target == null) return;
            if ((bool)target.GetValue(AutoTranslateHookedProperty)) return;
            target.SetValue(AutoTranslateHookedProperty, true);

            var dpd = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
            if (dpd == null) return;

            EventHandler handler = (_, _) => OnAutoTranslateTextChanged(target);
            dpd.AddValueChanged(target, handler);
            target.Unloaded += (_, _) =>
            {
                // Keep listener attached across tab switches; detach only when window closes if needed.
            };

            OnAutoTranslateTextChanged(target);
        }

        public static void RefreshAutoTranslateTextBlock(TextBlock? target)
        {
            if (target == null) return;
            if (target.GetValue(BoundResourceKeyProperty) is string boundKey && !string.IsNullOrWhiteSpace(boundKey))
            {
                var args = target.GetValue(BoundResourceArgsProperty) as object?[];
                SetLocalizedText(target, boundKey, args ?? Array.Empty<object?>());
                return;
            }

            var current = target.Text ?? string.Empty;
            var orig = target.GetValue(OriginalTextProperty) as string;
            var last = target.GetValue(LastAppliedTextProperty) as string;

            if (!string.IsNullOrEmpty(orig) && string.Equals(current, last, StringComparison.Ordinal))
            {
                var translated = TranslateRuntimeText(orig);
                target.SetValue(IsApplyingAutoTranslateProperty, true);
                try
                {
                    target.Text = translated;
                    target.SetValue(LastAppliedTextProperty, translated);
                }
                finally
                {
                    target.SetValue(IsApplyingAutoTranslateProperty, false);
                }
            }
            else if (!string.IsNullOrWhiteSpace(current))
            {
                OnAutoTranslateTextChanged(target);
            }
        }

        private static void OnAutoTranslateTextChanged(TextBlock target)
        {
            if ((bool)target.GetValue(IsApplyingAutoTranslateProperty)) return;
            if (target.GetValue(BoundResourceKeyProperty) is string boundKey && !string.IsNullOrWhiteSpace(boundKey))
            {
                var lastBound = target.GetValue(LastAppliedTextProperty) as string;
                if (string.Equals(target.Text, lastBound, StringComparison.Ordinal))
                {
                    return;
                }
                target.ClearValue(BoundResourceKeyProperty);
                target.ClearValue(BoundResourceArgsProperty);
            }

            var current = target.Text ?? string.Empty;
            if (string.IsNullOrEmpty(current))
            {
                target.ClearValue(OriginalTextProperty);
                target.ClearValue(LastAppliedTextProperty);
                return;
            }

            if (ContainsCjk(current))
            {
                target.SetValue(OriginalTextProperty, current);
                var translated = TranslateRuntimeText(current);
                if (!string.Equals(translated, current, StringComparison.Ordinal))
                {
                    target.SetValue(IsApplyingAutoTranslateProperty, true);
                    try
                    {
                        target.Text = translated;
                        target.SetValue(LastAppliedTextProperty, translated);
                    }
                    finally
                    {
                        target.SetValue(IsApplyingAutoTranslateProperty, false);
                    }
                }
                else
                {
                    target.SetValue(LastAppliedTextProperty, current);
                }
            }
        }

        public static string TranslateRuntimeText(string? text, string? languageCode = null)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return text ?? string.Empty;
            }

            var lang = CoreLocalization.ResolveOrDefault(languageCode ?? CurrentLanguage);
            if (string.Equals(lang, CoreLocalization.ChineseSimplified, StringComparison.OrdinalIgnoreCase))
            {
                return text!;
            }

            if (TryTranslatePhrase(text, lang, out var phraseHit))
            {
                return phraseHit;
            }

            var runtimeHit = TryTranslateRuntimeExact(text!.Trim(), lang);
            if (runtimeHit != null)
            {
                return runtimeHit;
            }

            return TranslateRuntimePatterns(text!, lang);
        }

        private static string? TryTranslateRuntimeExact(string zh, string lang)
        {
            var isEn = string.Equals(lang, CoreLocalization.EnglishUs, StringComparison.OrdinalIgnoreCase);
            return zh switch
            {
                "空白模板" => isEn ? "Untitled" : "Mẫu trống",
                "新建模板" => isEn ? "New Template" : "Mẫu mới",
                "文本属性" => isEn ? "Text Properties" : "Thuộc tính văn bản",
                "条形码属性" => isEn ? "Barcode Properties" : "Thuộc tính mã vạch",
                "图片属性" => isEn ? "Image Properties" : "Thuộc tính hình ảnh",
                "位置与旋转" => isEn ? "Position & Rotation" : "Vị trí & Xoay",
                "自动" => isEn ? "Auto" : "Tự động",
                "自动 - 正方形" => isEn ? "Auto - Square" : "Tự động - Vuông",
                "自动 - 矩形" => isEn ? "Auto - Rectangle" : "Tự động - Chữ nhật",
                "西欧 (ISO-8859-1)" => isEn ? "Western European (ISO-8859-1)" : "Tây Âu (ISO-8859-1)",
                "简体中文 (GB2312, 936)" => isEn ? "Chinese Simplified (GB2312, 936)" : "Tiếng Trung giản thể (GB2312, 936)",
                "日语 (SHIFT-JIS, 932)" => isEn ? "Japanese (SHIFT-JIS, 932)" : "Tiếng Nhật (SHIFT-JIS, 932)",
                "左对齐" => isEn ? "Left" : "Căn trái",
                "居中" => isEn ? "Center" : "Căn giữa",
                "右对齐" => isEn ? "Right" : "Căn phải",
                "顶对齐" => isEn ? "Top" : "Căn đỉnh",
                "垂直居中" => isEn ? "Middle" : "Giữa dọc",
                "底对齐" => isEn ? "Bottom" : "Căn đáy",
                "关闭（超框时拦截）" => isEn ? "Off (Block on Overflow)" : "Tắt (Chặn khi tràn)",
                "仅缩小字号" => isEn ? "Shrink Font Size Only" : "Chỉ thu nhỏ cỡ chữ",
                "仅压缩字宽" => isEn ? "Shrink Width Scale Only" : "Chỉ nén chiều ngang",
                "先缩字号再压字宽" => isEn ? "Shrink Font Then Width" : "Thu cỡ chữ trước rồi nén ngang",
                "条码下方" => isEn ? "Below Barcode" : "Dưới mã vạch",
                "条码上方" => isEn ? "Above Barcode" : "Trên mã vạch",
                "字母数字" => isEn ? "Alphanumeric" : "Chữ và số",
                "二进制" => isEn ? "Binary" : "Nhị phân",
                "日本汉字" => isEn ? "Kanji" : "Chữ Kanji",
                "阅读器初始化" => isEn ? "Reader Programming" : "Lập trình đầu đọc",
                "代码集 A" => isEn ? "Code Set A" : "Bộ mã A",
                "代码集 B" => isEn ? "Code Set B" : "Bộ mã B",
                "代码集 C" => isEn ? "Code Set C" : "Bộ mã C",
                "实线" => isEn ? "Solid" : "Nét liền",
                "虚线" => isEn ? "Dashed" : "Nét đứt",
                "点线" => isEn ? "Dotted" : "Nét chấm",
                "点划线" => isEn ? "Dash-Dot" : "Nét chấm gạch",
                "水平" => isEn ? "Horizontal" : "Ngang",
                "垂直" => isEn ? "Vertical" : "Dọc",
                "仅上下边" => isEn ? "Top & Bottom Only" : "Chỉ cạnh trên & dưới",
                "全包围保护框" => isEn ? "Full Surrounding Frame" : "Khung bao quanh đầy đủ",
                "标准矩形" => isEn ? "Rectangle" : "Hình chữ nhật",
                "返回日常打印" => isEn ? "Daily Print" : "In hằng ngày",
                "进入设计模式" => isEn ? "Design Mode" : "Chế độ thiết kế",
                "未命名模板" => isEn ? "Untitled Template" : "Mẫu chưa đặt tên",
                "等于 (=)" => isEn ? "Equals (=)" : "Bằng (=)",
                "不等于 (≠)" => isEn ? "Not Equals (≠)" : "Khác (≠)",
                "包含" => isEn ? "Contains" : "Chứa",
                "不包含" => isEn ? "Does Not Contain" : "Không chứa",
                "为空" => isEn ? "Is Empty" : "Rỗng",
                "不为空" => isEn ? "Is Not Empty" : "Không rỗng",
                "大于 (>)" => isEn ? "Greater Than (>)" : "Lớn hơn (>)",
                "大于等于 (≥)" => isEn ? "Greater or Equal (≥)" : "Lớn hơn hoặc bằng (≥)",
                "小于 (<)" => isEn ? "Less Than (<)" : "Nhỏ hơn (<)",
                "小于等于 (≤)" => isEn ? "Less or Equal (≤)" : "Nhỏ hơn hoặc bằng (≤)",
                "忽略大小写" => isEn ? "Ignore Case" : "Không phân biệt hoa/thường",
                "删除此规则" => isEn ? "Delete this rule" : "Xóa quy tắc này",
                "层名称不能为空。" => isEn ? "Layer name cannot be empty." : "Tên lớp không được để trống.",
                "条件打印模式至少需要一条有效规则。" => isEn ? "Conditional printing requires at least one valid rule." : "Chế độ in điều kiện cần ít nhất một quy tắc hợp lệ.",
                "已加密保存密钥（留空保持不变）" => isEn ? "API key encrypted & saved (leave blank to keep)" : "Đã mã hóa & lưu khóa API (để trống để giữ nguyên)",
                "未设置密钥" => isEn ? "No API key configured" : "Chưa thiết lập khóa API",
                "接口地址必须为有效的 http:// 或 https:// URL。" => isEn ? "Endpoint URL must be a valid http:// or https:// URL." : "Địa chỉ API phải là URL http:// hoặc https:// hợp lệ.",
                "请先填写接口地址与模型名称后再测试连接。" => isEn ? "Enter Endpoint URL and Model Name before testing." : "Vui lòng nhập địa chỉ API và tên mô hình trước khi kiểm tra.",
                "正在测试与 AI 服务的连通性..." => isEn ? "Testing connection to AI service..." : "Đang kiểm tra kết nối tới dịch vụ AI...",
                "连接测试失败，请检查网络或配置。" => isEn ? "Connection test failed. Check network or settings." : "Kiểm tra kết nối thất bại. Kiểm tra mạng hoặc cấu hình.",
                "异常" => isEn ? "Error" : "Lỗi",
                "已保存并停止服务" => isEn ? "Saved & service stopped" : "Đã lưu & dừng dịch vụ",
                "已复制 Streamable HTTP 地址" => isEn ? "Copied Streamable HTTP URL" : "Đã sao chép địa chỉ Streamable HTTP",
                "已复制 stdio JSON 配置" => isEn ? "Copied stdio JSON config" : "Đã sao chép cấu hình JSON stdio",
                "复制到剪贴板失败，请手动选择复制。" => isEn ? "Copy to clipboard failed. Please copy manually." : "Sao chép thất bại, vui lòng sao chép thủ công.",
                "选择 MCP 允许读写的本机固定 NTFS 目录" => isEn ? "Select local NTFS directory allowed for MCP" : "Chọn thư mục NTFS cục bộ cho phép MCP đọc/ghi",
                "正在检测打印机状态..." => isEn ? "Checking printer status..." : "Đang kiểm tra trạng thái máy in...",
                "正在检测本机打印机..." => isEn ? "Detecting local printers..." : "Đang tìm máy in cục bộ...",
                "⚠ 未检测到可用本机打印机，请先安装打印机驱动。" => isEn ? "⚠ No local printers detected. Please install a printer driver first." : "⚠ Không tìm thấy máy in cục bộ. Vui lòng cài trình điều khiển trước.",
                "请选择目标打印机" => isEn ? "Select target printer" : "Chọn máy in đích",
                "⚠ 无法获取本机打印机列表，请点击“刷新状态”重试。" => isEn ? "⚠ Failed to list printers. Click 'Refresh Status' to retry." : "⚠ Không thể lấy danh sách máy in. Nhấp 'Làm mới trạng thái' để thử lại.",
                "⚠ 无法读取打印机状态，请点击“刷新状态”重试。" => isEn ? "⚠ Unable to read printer status. Click 'Refresh Status' to retry." : "⚠ Không thể đọc trạng thái máy in. Nhấp 'Làm mới trạng thái' để thử lại.",
                "请先选择一台本机打印机。" => isEn ? "Please select a local printer first." : "Vui lòng chọn một máy in cục bộ trước.",
                "打印份数必须为大于 0 的整数。" => isEn ? "Print copies must be an integer greater than 0." : "Số bản in phải là số nguyên lớn hơn 0.",
                "本次共 0 张标签（当前预览范围为空，未修改模板进度）" => isEn ? "0 labels in preview (empty range; template serial unchanged)" : "0 nhãn xem trước (phạm vi trống; không đổi số nhảy)",
                "横向 90°" => isEn ? "Landscape 90°" : "Ngang 90°",
                "输入不是当前预览范围内的有效页码。" => isEn ? "Invalid page number for current preview range." : "Số trang không hợp lệ trong phạm vi xem trước hiện tại.",
                "预览渲染失败，请检查模板内容与字段数据。" => isEn ? "Preview rendering failed. Check template content and field values." : "Kết xuất xem trước thất bại. Kiểm tra nội dung mẫu và dữ liệu trường.",
                "始终打印" => isEn ? "Always Print" : "Luôn in",
                "永不打印" => isEn ? "Never Print" : "Không in",
                "条件打印" => isEn ? "Conditional" : "In điều kiện",
                "预印" => isEn ? "Preprint" : "In sẵn",
                "条件" => isEn ? "Cond." : "ĐK",
                "点击在画布中隐藏该层（不影响打印）" => isEn ? "Hide layer on canvas (still prints)" : "Ẩn lớp trên khung vẽ (vẫn in)",
                "点击在画布中显示该层" => isEn ? "Show layer on canvas" : "Hiện lớp trên khung vẽ",
                "点击解锁该层" => isEn ? "Unlock this layer" : "Mở khóa lớp này",
                "点击锁定该层（禁止画布编辑）" => isEn ? "Lock this layer (prevent editing)" : "Khóa lớp này (chặn chỉnh sửa)",
                "复制该层 (Ctrl+J)" => isEn ? "Duplicate layer (Ctrl+J)" : "Nhân bản lớp (Ctrl+J)",
                "MCP 异常" => isEn ? "MCP Error" : "Lỗi MCP",
                "MCP 已关闭" => isEn ? "MCP Off" : "MCP tắt",
                "MCP 服务异常 — 点击查看并修复" => isEn ? "MCP service error — Click to inspect & fix" : "Lỗi dịch vụ MCP — Nhấp để xem & khắc phục",
                "本机 MCP 服务已关闭 — 点击打开设置" => isEn ? "Local MCP service is off — Click to open settings" : "Dịch vụ MCP cục bộ đang tắt — Nhấp để mở cài đặt",
                "已取消绘制，恢复选择模式。" => isEn ? "Drawing canceled; returned to Select mode." : "Đã hủy vẽ, quay về chế độ chọn.",
                "已取消对象放置，恢复选择模式。" => isEn ? "Placement canceled; returned to Select mode." : "Đã hủy đặt đối tượng, quay về chế độ chọn.",
                "已退出测距模式。" => isEn ? "Exited Measure mode." : "Đã thoát chế độ đo.",
                "测距模式：在画布拖拽拉出临时标尺（自动吸附边框与元素边缘，按 Shift 水平/垂直锁定，Esc 或右键退出；关闭不保存）" => isEn
                    ? "Measure mode: Drag on canvas to create a temporary ruler (auto-snaps to edges, hold Shift to lock axis, Esc or right-click to exit)."
                    : "Chế độ đo: Kéo trên khung vẽ để tạo thước tạm (tự bắt dính cạnh, giữ Shift để khóa trục, Esc hoặc nhấp phải để thoát).",
                "正在编辑文字：按 Enter 或点击空白处保存，按 Esc 取消" => isEn
                    ? "Editing text: Press Enter or click outside to save, Esc to cancel"
                    : "Đang sửa văn bản: Nhấn Enter hoặc nhấp ra ngoài để lưu, Esc để hủy",
                "文字内容未变更。" => isEn ? "Text content unchanged." : "Nội dung văn bản không thay đổi.",
                "已取消文字编辑。" => isEn ? "Text editing canceled." : "Đã hủy sửa văn bản.",
                "已取消未保存的属性修改。" => isEn ? "Unsaved property changes canceled." : "Đã hủy các thay đổi thuộc tính chưa lưu.",
                "已取消画布编辑操作。" => isEn ? "Canvas edit canceled." : "Đã hủy thao tác chỉnh sửa.",
                "已原子重置流水号进度。" => isEn ? "Serial number progress reset atomically." : "Đã đặt lại tiến độ số nhảy.",
                "至少需要保留 1 个层，无法删除最后一层。" => isEn ? "At least 1 layer is required; cannot delete the last layer." : "Cần giữ ít nhất 1 lớp, không thể xóa lớp cuối cùng.",
                "选中的对象所在层已锁定或隐藏，无法删除。" => isEn ? "Selected object's layer is locked or hidden and cannot be deleted." : "Lớp của đối tượng đang chọn bị khóa hoặc ẩn, không thể xóa.",
                "选中的对象所在层已锁定或隐藏，无法微调移动。" => isEn ? "Selected object's layer is locked or hidden and cannot be nudged." : "Lớp của đối tượng đang chọn bị khóa hoặc ẩn, không thể dịch chuyển.",
                "该对象所在层已锁定或隐藏，无法原位编辑。" => isEn ? "Object's layer is locked or hidden and cannot be edited inline." : "Lớp của đối tượng bị khóa hoặc ẩn, không thể sửa trực tiếp.",
                "所选对象所在层已锁定，无法跨层移动" => isEn ? "Selected object's layer is locked; cannot move across layers." : "Lớp của đối tượng bị khóa, không thể di chuyển sang lớp khác.",
                "当前选中元素未加入编组。" => isEn ? "Selected elements are not in a group." : "Các phần tử đang chọn chưa thuộc nhóm nào.",
                "请选择单个元素以复制样式。" => isEn ? "Select a single element to copy its style." : "Chọn một phần tử duy nhất để sao chép kiểu.",
                "请先复制源元素样式。" => isEn ? "Copy a source element style first." : "Vui lòng sao chép kiểu từ phần tử nguồn trước.",
                "所选元素类型与已复制样式不匹配，未做修改。" => isEn ? "Selected element type does not match copied style." : "Loại phần tử không khớp với kiểu đã sao chép.",
                "已清除全部参考线。" => isEn ? "Cleared all guide lines." : "Đã xóa toàn bộ đường dẫn.",
                "已打开本地诊断日志目录。" => isEn ? "Opened local diagnostic log folder." : "Đã mở thư mục nhật ký chẩn đoán cục bộ.",
                "已准备本地诊断日志目录。" => isEn ? "Prepared local diagnostic log folder." : "Đã chuẩn bị thư mục nhật ký chẩn đoán cục bộ.",
                "文字" => isEn ? "Text" : "Văn bản",
                "文本" => isEn ? "Text" : "Văn bản",
                "条码" => isEn ? "Barcode" : "Mã vạch",
                "形状" => isEn ? "Shape" : "Hình",
                "对象" => isEn ? "Object" : "Đối tượng",
                "层" => isEn ? "Layer" : "Lớp",
                "一维条码" => isEn ? "1D Barcode" : "Mã vạch 1D",
                "二维条码" => isEn ? "2D Code" : "Mã 2D",
                "图片" => isEn ? "Image" : "Hình ảnh",
                "分隔线" => isEn ? "Line" : "Đường kẻ",
                "矩形" => isEn ? "Rectangle" : "Hình chữ nhật",
                "圆角矩形" => isEn ? "Rounded Rectangle" : "Chữ nhật bo góc",
                "椭圆" => isEn ? "Ellipse" : "Hình elip",
                "圆形" => isEn ? "Circle" : "Hình tròn",
                "三角形" => isEn ? "Triangle" : "Hình tam giác",
                "菱形" => isEn ? "Diamond" : "Hình thoi",
                "五角星" => isEn ? "Star" : "Ngôi sao",
                "右箭头" => isEn ? "Right Arrow" : "Mũi tên phải",
                "左箭头" => isEn ? "Left Arrow" : "Mũi tên trái",
                "上箭头" => isEn ? "Up Arrow" : "Mũi tên lên",
                "下箭头" => isEn ? "Down Arrow" : "Mũi tên xuống",
                "方框" => isEn ? "Boxes" : "Khung hộp",
                "基本形状" => isEn ? "Basic Shapes" : "Hình cơ bản",
                "箭头" => isEn ? "Arrows" : "Mũi tên",
                "圆弧与正多边形" => isEn ? "Arcs & Polygons" : "Cung tròn & Đa giác",
                "星形" => isEn ? "Stars" : "Ngôi sao",
                "切角矩形" => isEn ? "Chamfered Rectangle" : "Chữ nhật vát góc",
                "正方形" => isEn ? "Square" : "Hình vuông",
                "圆环" => isEn ? "Ring" : "Vòng tròn",
                "等腰三角形" => isEn ? "Isosceles Triangle" : "Tam giác cân",
                "直角三角形" => isEn ? "Right Triangle" : "Tam giác vuông",
                "梯形" => isEn ? "Trapezoid" : "Hình thang",
                "平行四边形" => isEn ? "Parallelogram" : "Hình bình hành",
                "十字" => isEn ? "Cross" : "Dấu cộng",
                "禁止符号" => isEn ? "Prohibition" : "Biểu tượng cấm",
                "四角框" => isEn ? "Corner Brackets" : "Khung bốn góc",
                "线条箭头" => isEn ? "Line Arrow" : "Mũi tên nét",
                "块状箭头" => isEn ? "Block Arrow" : "Mũi tên khối",
                "圆弧" => isEn ? "Arc" : "Cung tròn",
                "正多边形" => isEn ? "Regular Polygon" : "Đa giác đều",
                "(已锁定)" => isEn ? " (Locked)" : " (Đã khóa)",
                "列间距 (mm)" => isEn ? "Col Gap (mm)" : "Cách cột (mm)",
                "列间距 (单列禁用)" => isEn ? "Col Gap (1 col N/A)" : "Cách cột (1 cột tắt)",
                "参数无效" => isEn ? "Invalid Parameters" : "Tham số không hợp lệ",
                "等待有效页面参数" => isEn ? "Waiting for valid page settings" : "Đang chờ thông số trang hợp lệ",
                "页面参数无效，修正后将重新核对驱动纸张尺寸" => isEn ? "Invalid page settings. Driver paper check will re-run once fixed." : "Thông số trang không hợp lệ. Sẽ kiểm tra lại khổ giấy sau khi sửa.",
                "请先修正无效的单张尺寸、纸张尺寸、列数、间距或偏移数值。" => isEn ? "Please fix invalid label/paper size, columns, gap, or offset values first." : "Vui lòng sửa kích thước nhãn/giấy, số cột, khoảng cách hoặc độ lệch không hợp lệ.",
                "未选择本机打印机" => isEn ? "No local printer selected" : "Chưa chọn máy in cục bộ",
                "尚未选择打印机，无法核对驱动纸张尺寸（打印前将被阻止）" => isEn ? "No printer selected; cannot verify driver paper size (blocked before print)." : "Chưa chọn máy in, không thể kiểm tra khổ giấy (sẽ chặn trước khi in).",
                "请先在主界面选择可用的本机打印机。" => isEn ? "Please select an available local printer in the main window first." : "Vui lòng chọn máy in cục bộ khả dụng ở cửa sổ chính trước.",
                "所选打印机不存在或当前不可用，打印前将被阻止" => isEn ? "Selected printer does not exist or is unavailable (blocked before print)." : "Máy in đã chọn không tồn tại hoặc không khả dụng (sẽ chặn trước khi in).",
                "请在主界面重新选择可用打印机，或检查 Windows 打印机驱动状态。" => isEn ? "Please select another printer or check Windows printer driver status." : "Vui lòng chọn lại máy in hoặc kiểm tra trạng thái trình điều khiển Windows.",
                "当前预计走热敏原生指令通道，通常无需调整驱动纸张；若提交前发生安全回退至 Windows 驱动（此时可能使用驱动纸张）或需调整浓度/速度/传感器模式，可点击「打开驱动首选项」。" => isEn
                    ? "Native thermal command channel is expected; driver paper size usually does not need changes. Click 'Driver Preferences' if fallback occurs or to tune darkness/speed/sensor."
                    : "Dự kiến dùng kênh lệnh nhiệt gốc, thường không cần đổi khổ giấy driver. Nhấp 'Tùy chọn Driver' nếu cần chỉnh độ đậm/tốc độ/cảm biến.",
                "如需按标签纸规格出纸，可点击「打开驱动首选项」调整纸张规格；当前状态不阻止直接打印。" => isEn
                    ? "Click 'Driver Preferences' to configure label paper size if needed; printing is not blocked."
                    : "Nhấp 'Tùy chọn Driver' để chỉnh khổ giấy nhãn nếu cần; trạng thái hiện tại không chặn in.",
                "当前驱动纸张核对通过，打印偏移不会修改画布元素设计坐标。" => isEn
                    ? "Driver paper check passed. Print offsets do not alter canvas element coordinates."
                    : "Kiểm tra khổ giấy driver đạt. Độ lệch in không thay đổi tọa độ thiết kế trên khung vẽ.",
                "建议点击「打开驱动首选项」将纸张调整为不小于模板整排尺寸，或直接继续打印。" => isEn
                    ? "Click 'Driver Preferences' to set paper size >= template row size, or continue printing directly."
                    : "Nên nhấp 'Tùy chọn Driver' để đặt khổ giấy >= kích thước hàng mẫu, hoặc tiếp tục in trực tiếp.",
                "打印时将自动按模板尺寸下发；若个别驱动走纸长度异常，可点击「打开驱动首选项」调整纸张规格。" => isEn
                    ? "Template size will be sent automatically when printing. If feed length looks abnormal on a specific driver, click 'Driver Preferences' to adjust paper size."
                    : "Khi in sẽ tự động gửi theo kích thước mẫu. Nếu trình điều khiển kéo giấy bất thường, nhấp 'Tùy chọn Driver' để chỉnh khổ giấy.",
                "↑ 出纸方向 · 聚焦任意尺寸、边距或间距框查看标尺" => isEn
                    ? "↑ Feed Direction · Focus any size, margin, or gap box to view ruler"
                    : "↑ Hướng ra giấy · Chọn ô kích thước, lề hoặc khoảng cách để xem thước",
                "<无>" => isEn ? "<None>" : "<Không>",
                "一般数据" => isEn ? "Embedded Data" : "Dữ liệu nhúng",
                "变量" => isEn ? "Variable" : "Biến",
                "引用对象" => isEn ? "Object Value" : "Giá trị đối tượng",
                "对象值" => isEn ? "Object Value" : "Giá trị đối tượng",
                "固定文本" => isEn ? "Fixed Text" : "Văn bản cố định",
                "人工输入" => isEn ? "Manual Input" : "Nhập thủ công",
                "当前日期" => isEn ? "Current Date" : "Ngày hiện tại",
                "当前时间" => isEn ? "Current Time" : "Giờ hiện tại",
                "字段" => isEn ? "Field" : "Trường",
                "转换" => isEn ? "Transform" : "Chuyển đổi",
                "类型" => isEn ? "Type" : "Kiểu",
                "无效对象引用" => isEn ? "Invalid Object Ref" : "Tham chiếu đối tượng lỗi",
                "无效字段引用" => isEn ? "Invalid Field Ref" : "Tham chiếu trường lỗi",
                "（无效对象）" => isEn ? "(Invalid Object)" : "(Đối tượng lỗi)",
                "固定值" => isEn ? "Fixed Value" : "Giá trị cố định",
                "默认值（外部接口未传值时使用）" => isEn ? "Default Value (used when external API omits value)" : "Giá trị mặc định (dùng khi API không truyền)",
                "＋ 新建变量" => isEn ? "+ New Variable" : "+ Tạo biến mới",
                "＋ 新建共享数据源" => isEn ? "+ New Shared Data Source" : "+ Tạo nguồn dữ liệu chung",
                "取消共享（改为仅本对象固定文本）" => isEn ? "Unshare (convert to fixed text for this object)" : "Hủy chia sẻ (đổi thành văn bản cố định)",
                "一般数据（固定值）" => isEn ? "Embedded Data (Fixed Value)" : "Dữ liệu nhúng (Giá trị cố định)",
                "变量（新建）" => isEn ? "Variable (New)" : "Biến (Tạo mới)",
                "一般数据 — 日期 / 时间（当前时间）" => isEn ? "Embedded Data — Date / Time (System Clock)" : "Dữ liệu nhúng — Ngày / Giờ (Hệ thống)",
                "一般数据 — 流水号" => isEn ? "Embedded Data — Serial Number" : "Dữ liệu nhúng — Số nhảy",
                "引用已有数据源（当前标签）" => isEn ? "Link Existing Data Source (This Label)" : "Liên kết nguồn dữ liệu có sẵn (Nhãn này)",
                "🌐 引用全局数据源（跨标签共享）" => isEn ? "🌐 Link Global Data Source (Shared)" : "🌐 Liên kết nguồn dữ liệu toàn cục (Dùng chung)",
                "引用对象（取其他对象最终值）" => isEn ? "Object Value (Read Another Object)" : "Giá trị đối tượng (Lấy từ đối tượng khác)",
                "图形光栅 1bpp（推荐，驱动全兼容）" => isEn ? "1bpp Graphic Raster (Recommended, universal driver support)" : "Đồ họa raster 1bpp (Khuyên dùng, tương thích mọi driver)",
                "打印机原生条码指令（原生通道优先；Windows 驱动/预览/SDK 仍走 1bpp 光栅）" => isEn
                    ? "Native Printer Barcode Command (Native channel first; Windows driver/preview/SDK use 1bpp)"
                    : "Lệnh mã vạch gốc của máy in (Ưu tiên kênh gốc; driver Windows/xem trước/SDK dùng 1bpp)",
                "打印机原生条码指令（当前配置在原生通道不兼容，将自动整对象回退 1bpp）" => isEn
                    ? "Native Printer Barcode Command (Incompatible config; will auto-fallback to 1bpp raster)"
                    : "Lệnh mã vạch gốc của máy in (Cấu hình không tương thích; tự động quay về 1bpp)",
                "已实时生效（支持 Ctrl+Z 撤销）" => isEn ? "Applied live (Ctrl+Z to undo)" : "Đã áp dụng trực tiếp (Ctrl+Z để hoàn tác)",
                "旋转角度已更新（支持 Ctrl+Z 撤销）" => isEn ? "Rotation updated (Ctrl+Z to undo)" : "Đã cập nhật góc xoay (Ctrl+Z để hoàn tác)",
                "定位锚点已更新（支持 Ctrl+Z 撤销）" => isEn ? "Anchor point updated (Ctrl+Z to undo)" : "Đã cập nhật điểm neo (Ctrl+Z để hoàn tác)",
                "已复制子字符串，可粘贴到当前或其他对象。" => isEn ? "Substring copied; paste into this or another object." : "Đã sao chép chuỗi con; có thể dán vào đối tượng này hoặc khác.",
                "暂无子字符串。点击左下角「＋」新建固定文本、人工输入、日期、时间、流水号、引用字段或对象值。" => isEn
                    ? "No substrings yet. Click '+' below to add fixed text, variable, date/time, serial, field, or object value."
                    : "Chưa có chuỗi con. Nhấp '+' bên dưới để thêm văn bản cố định, biến, ngày/giờ, số nhảy hoặc đối tượng.",
                "全局数据源管理" => isEn ? "Global Data Sources" : "Quản lý nguồn dữ liệu toàn cục",
                "数据源" => isEn ? "Data Sources" : "Nguồn dữ liệu",
                "日期 / 时间" => isEn ? "Date / Time" : "Ngày / Giờ",
                "日期/时间" => isEn ? "Date / Time" : "Ngày / Giờ",
                "流水号" => isEn ? "Serial Number" : "Số nhảy",
                "转为当前标签" => isEn ? "Convert to Local" : "Chuyển thành cục bộ",
                "提升为全局" => isEn ? "Promote to Global" : "Nâng thành toàn cục",
                "规则有效" => isEn ? "Valid Rule" : "Quy tắc hợp lệ",
                "规则无效" => isEn ? "Invalid Rule" : "Quy tắc không hợp lệ",
                "无法预览（请修正无效规则）" => isEn ? "Cannot preview (fix invalid rule)" : "Không thể xem trước (sửa quy tắc lỗi)",
                "未被引用" => isEn ? "Not referenced" : "Chưa được tham chiếu",
                "当前标签未引用" => isEn ? "Not used in current label" : "Chưa dùng trong nhãn hiện tại",
                "日期 / 时间格式（通过格式区分日期、时间或完整时间戳）" => isEn ? "Date / Time format (distinguishes date, time, or full timestamp)" : "Định dạng Ngày / Giờ (phân biệt ngày, giờ hoặc dấu thời gian)",
                "全局流水号进度在本机跨标签共享（尚未打印使用），打印前原子落盘，队列失败不自动回退。" => isEn
                    ? "Global serial progress is shared across labels on this PC (not printed yet), persisted atomically before spooling."
                    : "Tiến độ số nhảy toàn cục dùng chung giữa các nhãn trên máy này (chưa in), lưu nguyên tử trước khi gửi in.",
                "通道说明：当前条码配置在 ZPL 原生通道下可使用原生条码指令；Windows 驱动、设计与 SDK 预览仍统一使用 1bpp 光栅。" => isEn
                    ? "Channel note: Native ZPL barcode command is supported for this config; Windows driver, Designer, and SDK preview still use 1bpp raster."
                    : "Ghi chú kênh: Hỗ trợ lệnh mã vạch ZPL gốc cho cấu hình này; driver Windows, Thiết kế và SDK vẫn dùng 1bpp.",
                "字体安装指引：请获取对应 TTF/OTF 字体文件，右键选择「为所有用户安装」（或拖入 Windows 控制面板 → 字体），安装完成后点击下方「重新校验并打印」。" => isEn
                    ? "Font Guide: Obtain the TTF/OTF font file, right-click 'Install for all users' (or drop into Control Panel → Fonts), then click 'Revalidate & Print'."
                    : "Hướng dẫn phông chữ: Lấy tệp TTF/OTF, nhấp phải chọn 'Install for all users', sau đó nhấp 'Kiểm tra lại & In'.",
                "已尝试打开所选打印机首选项；调整纸张尺寸并保存后，请点击「重新校验并打印」。" => isEn
                    ? "Opened Printer Preferences; after saving the paper size, click 'Revalidate & Print'."
                    : "Đã mở Tùy chọn máy in; sau khi lưu khổ giấy, nhấp 'Kiểm tra lại & In'.",
                "请先在主界面选择本机可用打印机，并在 Windows 打印首选项中核对纸张尺寸。" => isEn
                    ? "Select an available local printer in the main window and verify paper size in Windows Printer Preferences."
                    : "Chọn máy in cục bộ khả dụng ở cửa sổ chính và kiểm tra khổ giấy trong Tùy chọn máy in Windows.",
                "请取消模板文件的只读属性或恢复共享目录连接后，点击「重新校验并打印」。" => isEn
                    ? "Clear the read-only attribute or restore network share access, then click 'Revalidate & Print'."
                    : "Bỏ thuộc tính chỉ đọc hoặc khôi phục kết nối thư mục chia sẻ, sau đó nhấp 'Kiểm tra lại & In'.",
                _ => null
            };
        }

        private static string TranslateRuntimePatterns(string text, string lang)
        {
            var isEn = string.Equals(lang, CoreLocalization.EnglishUs, StringComparison.OrdinalIgnoreCase);
            var s = text;

            // Unsaved tab suffix handling
            var hadDirtyStar = s.EndsWith(" *", StringComparison.Ordinal);
            if (hadDirtyStar)
            {
                s = s.Substring(0, s.Length - 2);
            }

            if (s == "空白模板")
            {
                s = isEn ? "Untitled" : "Mẫu trống";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^新建模板\s*(\d+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^新建模板\s*(\d+)$", isEn ? "New Template $1" : "Mẫu mới $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^条码\s*(\d+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^条码\s*(\d+)$", isEn ? "Barcode $1" : "Mã vạch $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^文本\s*(\d+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^文本\s*(\d+)$", isEn ? "Text $1" : "Văn bản $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^图片\s*(\d+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^图片\s*(\d+)$", isEn ? "Image $1" : "Hình ảnh $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^分隔线\s*(\d+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^分隔线\s*(\d+)$", isEn ? "Line $1" : "Đường kẻ $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^形状\s*(\d+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^形状\s*(\d+)$", isEn ? "Shape $1" : "Hình $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^数据源[（(](\d+)[）)]$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^数据源[（(](\d+)[）)]$", isEn ? "Data Sources ($1)" : "Nguồn dữ liệu ($1)");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已新建模板标签页：(.+?)（未保存）。$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^已新建模板标签页：(.+?)（未保存）。$");
                var innerTitle = TranslateRuntimePatterns(m.Groups[1].Value, lang);
                s = isEn
                    ? $"Created new template tab: {innerTitle} (unsaved)."
                    : $"Đã tạo thẻ mẫu mới: {innerTitle} (chưa lưu).";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^层\s*(\d+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^层\s*(\d+)$", isEn ? "Layer $1" : "Lớp $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^(\d+)\s*层$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^(\d+)\s*层$");
                var n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                s = isEn ? (n == 1 ? "1 Layer" : $"{n} Layers") : $"{n} lớp";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^MCP\s*运行中\s*·\s*(\d+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^MCP\s*运行中\s*·\s*(\d+)$", isEn ? "MCP On · $1" : "MCP chạy · $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^MCP 服务运行中（(.+?)）— 点击配置$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^MCP 服务运行中（(.+?)）— 点击配置$", isEn ? "MCP service running ($1) — Click to configure" : "Dịch vụ MCP đang chạy ($1) — Nhấp để cấu hình");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^MCP 服务异常：(.+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^MCP 服务异常：(.+)$", isEn ? "MCP service error: $1" : "Lỗi dịch vụ MCP: $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已删除\s*(\d+)\s*个元素$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已删除\s*(\d+)\s*个元素$", isEn ? "Deleted $1 element(s)" : "Đã xóa $1 phần tử");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已复制\s*(\d+)\s*个元素（按 Ctrl\+V 粘贴）$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已复制\s*(\d+)\s*个元素（按 Ctrl\+V 粘贴）$", isEn ? "Copied $1 element(s) (press Ctrl+V to paste)" : "Đã sao chép $1 phần tử (nhấn Ctrl+V để dán)");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已粘贴\s*(\d+)\s*个元素$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已粘贴\s*(\d+)\s*个元素$", isEn ? "Pasted $1 element(s)" : "Đã dán $1 phần tử");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已全选\s*(\d+)\s*个元素$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已全选\s*(\d+)\s*个元素$", isEn ? "Selected all $1 element(s)" : "Đã chọn tất cả $1 phần tử");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已微调\s*(\d+)\s*个元素（(.+?)）$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已微调\s*(\d+)\s*个元素（(.+?)）$", isEn ? "Nudged $1 element(s) ($2)" : "Đã dịch $1 phần tử ($2)");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已切换模板：(.+)$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^已切换模板：(.+)$");
                var inner = TranslateRuntimePatterns(m.Groups[1].Value, lang);
                s = isEn ? $"Switched template: {inner}" : $"Đã chuyển mẫu: {inner}";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已打开模板：(.+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已打开模板：(.+)$", isEn ? "Opened template: $1" : "Đã mở mẫu: $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已覆盖保存：(.+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已覆盖保存：(.+)$", isEn ? "Saved: $1" : "Đã lưu: $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已另存为：(.+?)（已继承最新流水号进度，此后独立更新）$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已另存为：(.+?)（已继承最新流水号进度，此后独立更新）$", isEn ? "Saved as: $1 (inherited serial progress; tracked independently)" : "Đã lưu thành: $1 (kế thừa tiến độ số nhảy; theo dõi độc lập)");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已放置(.+?)：(.+)$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^已放置(.+?)：(.+)$");
                var toolName = TranslateRuntimeText(m.Groups[1].Value, lang);
                s = isEn ? $"Placed {toolName}: {m.Groups[2].Value}" : $"Đã đặt {toolName}: {m.Groups[2].Value}";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已绘制分隔线：长度\s*([\d.]+)\s*mm\s*·\s*角度\s*([\d.]+)°$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已绘制分隔线：长度\s*([\d.]+)\s*mm\s*·\s*角度\s*([\d.]+)°$", isEn ? "Drawn Line: Length $1 mm · Angle $2°" : "Đã vẽ đường kẻ: Dài $1 mm · Góc $2°");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^绘制分隔线：长度\s*([\d.]+)\s*mm\s*·\s*角度\s*([\d.]+)°(.*)$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^绘制分隔线：长度\s*([\d.]+)\s*mm\s*·\s*角度\s*([\d.]+)°(.*)$");
                var tag = m.Groups[3].Value
                    .Replace("[Shift 锁定]", isEn ? "[Shift Lock]" : "[Khóa Shift]")
                    .Replace("[正交吸附]", isEn ? "[Ortho Snap]" : "[Bắt dính trực giao]");
                s = isEn
                    ? $"Drawing Line: Length {m.Groups[1].Value} mm · Angle {m.Groups[2].Value}°{tag}"
                    : $"Đang vẽ đường kẻ: Dài {m.Groups[1].Value} mm · Góc {m.Groups[2].Value}°{tag}";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已绘制(.+?)：(.+)$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^已绘制(.+?)：(.+)$");
                var toolName = TranslateRuntimeText(m.Groups[1].Value, lang);
                s = isEn ? $"Drawn {toolName}: {m.Groups[2].Value}" : $"Đã vẽ {toolName}: {m.Groups[2].Value}";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^绘制形状（(.+?)）：(.+)$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^绘制形状（(.+?)）：(.+)$");
                var shapeName = TranslateRuntimeText(m.Groups[1].Value, lang);
                s = isEn ? $"Drawing Shape ({shapeName}): {m.Groups[2].Value}" : $"Đang vẽ hình ({shapeName}): {m.Groups[2].Value}";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^形状（(.+?)）$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^形状（(.+?)）$");
                var shapeName = TranslateRuntimeText(m.Groups[1].Value, lang);
                s = isEn ? $"Shape ({shapeName})" : $"Hình ({shapeName})";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已更新文字内容：(.+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已更新文字内容：(.+)$", isEn ? "Updated text: $1" : "Đã cập nhật văn bản: $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已新建层「(.+?)」$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^已新建层「(.+?)」$");
                var layerName = TranslateRuntimePatterns(m.Groups[1].Value, lang);
                s = isEn ? $"Created layer '{layerName}'" : $"Đã tạo lớp '{layerName}'";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已删除层「(.+?)」$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^已删除层「(.+?)」$");
                var layerName = TranslateRuntimePatterns(m.Groups[1].Value, lang);
                s = isEn ? $"Deleted layer '{layerName}'" : $"Đã xóa lớp '{layerName}'";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已复制层「(.+?)」，按 Ctrl\+V 粘贴$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^已复制层「(.+?)」，按 Ctrl\+V 粘贴$");
                var layerName = TranslateRuntimePatterns(m.Groups[1].Value, lang);
                s = isEn ? $"Copied layer '{layerName}' (press Ctrl+V to paste)" : $"Đã sao chép lớp '{layerName}' (nhấn Ctrl+V để dán)";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已复制层「(.+?)」$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^已复制层「(.+?)」$");
                var layerName = TranslateRuntimePatterns(m.Groups[1].Value, lang);
                s = isEn ? $"Duplicated layer '{layerName}'" : $"Đã nhân bản lớp '{layerName}'";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已调整层「(.+?)」顺序$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^已调整层「(.+?)」顺序$");
                var layerName = TranslateRuntimePatterns(m.Groups[1].Value, lang);
                s = isEn ? $"Reordered layer '{layerName}'" : $"Đã đổi thứ tự lớp '{layerName}'";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已更新层「(.+?)」属性$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^已更新层「(.+?)」属性$");
                var layerName = TranslateRuntimePatterns(m.Groups[1].Value, lang);
                s = isEn ? $"Updated layer '{layerName}' properties" : $"Đã cập nhật thuộc tính lớp '{layerName}'";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已将\s*(\d+)\s*个元素移动到层「(.+?)」$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^已将\s*(\d+)\s*个元素移动到层「(.+?)」$");
                var layerName = TranslateRuntimePatterns(m.Groups[2].Value, lang);
                s = isEn ? $"Moved {m.Groups[1].Value} element(s) to layer '{layerName}'" : $"Đã chuyển {m.Groups[1].Value} phần tử sang lớp '{layerName}'";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^目标层「(.+?)」已锁定，无法移入对象$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^目标层「(.+?)」已锁定，无法移入对象$");
                var layerName = TranslateRuntimePatterns(m.Groups[1].Value, lang);
                s = isEn ? $"Target layer '{layerName}' is locked; cannot move objects into it." : $"Lớp đích '{layerName}' đang bị khóa, không thể chuyển đối tượng vào.";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^测距：距离\s*(.+?)（ΔX\s*(.+?), ΔY\s*(.+?)）$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^测距：距离\s*(.+?)（ΔX\s*(.+?), ΔY\s*(.+?)）$", isEn ? "Measure: Distance $1 (ΔX $2, ΔY $3)" : "Đo: Khoảng cách $1 (ΔX $2, ΔY $3)");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已将样式应用至\s*(\d+)\s*个同类型元素。$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已将样式应用至\s*(\d+)\s*个同类型元素。$", isEn ? "Applied style to $1 matching element(s)." : "Đã áp dụng kiểu cho $1 phần tử cùng loại.");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已取消\s*(\d+)\s*个编组。$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已取消\s*(\d+)\s*个编组。$", isEn ? "Ungrouped $1 group(s)." : "Đã hủy $1 nhóm.");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已在 Y=([\d.]+) mm 添加水平参考线。$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已在 Y=([\d.]+) mm 添加水平参考线。$", isEn ? "Added horizontal guide at Y=$1 mm." : "Đã thêm đường dẫn ngang tại Y=$1 mm.");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已在 X=([\d.]+) mm 添加垂直参考线。$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已在 X=([\d.]+) mm 添加垂直参考线。$", isEn ? "Added vertical guide at X=$1 mm." : "Đã thêm đường dẫn dọc tại X=$1 mm.");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^本次共\s*(\d+)\s*张标签（预览不推进模板流水号进度）$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^本次共\s*(\d+)\s*张标签（预览不推进模板流水号进度）$", isEn ? "Total $1 label(s) (preview does not advance serials)" : "Tổng $1 nhãn (xem trước không tăng số nhảy)");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^/\s*(\d+)\s*张$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^/\s*(\d+)\s*张$", isEn ? "/ $1" : "/ $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^运行中 \((.+)\)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^运行中 \((.+)\)$", isEn ? "Running ($1)" : "Đang chạy ($1)");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^已保存并启动（端口\s*(\d+)）$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^已保存并启动（端口\s*(\d+)）$", isEn ? "Saved & started (Port $1)" : "Đã lưu & khởi chạy (Cổng $1)");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^第\s*(\d+)\s*条规则缺少数据源名称。$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^第\s*(\d+)\s*条规则缺少数据源名称。$", isEn ? "Rule #$1 is missing a data source name." : "Quy tắc #$1 thiếu tên nguồn dữ liệu.");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^第\s*(\d+)\s*条规则引用的数据源「(.+)」不存在。$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^第\s*(\d+)\s*条规则引用的数据源「(.+)」不存在。$", isEn ? "Rule #$1 references unknown data source '$2'." : "Quy tắc #$1 tham chiếu nguồn dữ liệu '$2' không tồn tại.");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^子字符串\s*(\d+)\s*/\s*(\d+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^子字符串\s*(\d+)\s*/\s*(\d+)$", isEn ? "Substring $1 / $2" : "Chuỗi con $1 / $2");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^([\d.]+)\s*字符/英寸$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^([\d.]+)\s*字符/英寸$", isEn ? "$1 cpi" : "$1 ký tự/inch");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^本段输出（全局）：(.*)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^本段输出（全局）：(.*)$", isEn ? "Segment Output (Global): $1" : "Đầu ra đoạn (Toàn cục): $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^本段输出：(.*)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^本段输出：(.*)$", isEn ? "Segment Output: $1" : "Đầu ra đoạn: $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^完整内容预览：(.*)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^完整内容预览：(.*)$", isEn ? "Full Preview: $1" : "Xem trước đầy đủ: $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^完整内容：(.*)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^完整内容：(.*)$", isEn ? "Full Content: $1" : "Nội dung đầy đủ: $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^共\s*(\d+)\s*个子字符串，按顺序拼接为最终内容。在左侧选择子字符串进行编辑，或使用左下角工具栏新建、复制、粘贴与排序。$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(
                    s,
                    @"^共\s*(\d+)\s*个子字符串，按顺序拼接为最终内容。在左侧选择子字符串进行编辑，或使用左下角工具栏新建、复制、粘贴与排序。$",
                    isEn ? "$1 substring(s), concatenated in order. Select a substring on the left to edit, or use the toolbar below." : "$1 chuỗi con, ghép nối theo thứ tự. Chọn chuỗi con bên trái để sửa hoặc dùng thanh công cụ bên dưới.");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^当前标签引用\s*(\d+)\s*处$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^当前标签引用\s*(\d+)\s*处$", isEn ? "Used $1 time(s) in current label" : "Đang dùng $1 lần trong nhãn hiện tại");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^数据源\s*—\s*(.+)$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^数据源\s*—\s*(.+)$");
                var inner = TranslateRuntimeText(m.Groups[1].Value, lang);
                s = isEn ? $"Data Sources — {inner}" : $"Nguồn dữ liệu — {inner}";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^通道说明：(.*)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^通道说明：(.*)$", isEn ? "Channel note: $1" : "Ghi chú kênh: $1");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^只读校验 SHA-256：(.+?)（原文件保持只读不修改）$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^只读校验 SHA-256：(.+?)（原文件保持只读不修改）$", isEn ? "Read-only SHA-256: $1 (source file untouched)" : "SHA-256 chỉ đọc: $1 (không sửa tệp gốc)");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^文字对象：(\d+)\s*·\s*条码对象：(\d+)\s*·\s*命名数据源：(\d+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^文字对象：(\d+)\s*·\s*条码对象：(\d+)\s*·\s*命名数据源：(\d+)$", isEn ? "Text: $1 · Barcodes: $2 · Named Data Sources: $3" : "Văn bản: $1 · Mã vạch: $2 · Nguồn đặt tên: $3");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^\[命名数据源\]\s*(.+?)\s*→\s*人工输入\s*/\s*SDK:(.+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^\[命名数据源\]\s*(.+?)\s*→\s*人工输入\s*/\s*SDK:(.+)$", isEn ? "[Named Source] $1 → Manual Input / SDK:$2" : "[Nguồn đặt tên] $1 → Nhập tay / SDK:$2");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^\[对象\s*(\d+)\]\s*(.+)$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^\[对象\s*(\d+)\]\s*(.+)$", isEn ? "[Object $1] $2" : "[Đối tượng $1] $2");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^—\s*(.+)$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^—\s*(.+)$");
                var inner = TranslateRuntimeText(m.Groups[1].Value, lang);
                s = $"— {inner}";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^整排纸张尺寸\s*=\s*([\d.]+)\s*mm\s*×\s*([\d.]+)\s*mm（(\d+)\s*列\s*·\s*列间距\s*([\d.]+)\s*mm）$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(
                    s,
                    @"^整排纸张尺寸\s*=\s*([\d.]+)\s*mm\s*×\s*([\d.]+)\s*mm（(\d+)\s*列\s*·\s*列间距\s*([\d.]+)\s*mm）$",
                    isEn ? "Row Paper Size = $1 mm × $2 mm ($3 col · Col Gap $4 mm)" : "Khổ giấy hàng = $1 mm × $2 mm ($3 cột · Cách cột $4 mm)");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^整排宽\s*([\d.]+)\s*mm\s*×\s*高\s*([\d.]+)\s*mm(.*)$"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, @"^整排宽\s*([\d.]+)\s*mm\s*×\s*高\s*([\d.]+)\s*mm(.*)$");
                var tail = TranslateRuntimeText(m.Groups[3].Value, lang);
                s = isEn
                    ? $"Row Width {m.Groups[1].Value} mm × Height {m.Groups[2].Value} mm{tail}"
                    : $"Rộng hàng {m.Groups[1].Value} mm × Cao {m.Groups[2].Value} mm{tail}";
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^驱动纸张（(.+?)）大于模板整排（(.+?)），可直接打印$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(
                    s,
                    @"^驱动纸张（(.+?)）大于模板整排（(.+?)），可直接打印$",
                    isEn ? "Driver paper ($1) is larger than template row ($2) — Ready to print" : "Khổ giấy driver ($1) lớn hơn hàng mẫu ($2) — Có thể in ngay");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^模板整排（(.+?)）超出驱动纸张（(.+?)），部分驱动可能裁切（仅提示，不阻止打印）$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(
                    s,
                    @"^模板整排（(.+?)）超出驱动纸张（(.+?)），部分驱动可能裁切（仅提示，不阻止打印）$",
                    isEn ? "Template row ($1) exceeds driver paper ($2); some drivers may clip (advisory only)" : "Hàng mẫu ($1) vượt khổ giấy driver ($2), có thể bị cắt mép (chỉ cảnh báo)");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^驱动纸张\s*(.+?)\s*与模板整排尺寸\s*(.+?)\s*一致（容差待现场实机定标）$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(
                    s,
                    @"^驱动纸张\s*(.+?)\s*与模板整排尺寸\s*(.+?)\s*一致（容差待现场实机定标）$",
                    isEn ? "Driver paper $1 matches template row $2" : "Khổ giấy driver $1 khớp với kích thước hàng mẫu $2");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^预计\s*(TSPL|ZPL)\s*原生直发\s*·\s*按模板整排（(.+?)）自动下发尺寸$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(
                    s,
                    @"^预计\s*(TSPL|ZPL)\s*原生直发\s*·\s*按模板整排（(.+?)）自动下发尺寸$",
                    isEn ? "Native $1 direct print · Auto-sending template row size ($2)" : "In trực tiếp $1 gốc · Tự gửi kích thước hàng mẫu ($2)");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^无法获取驱动纸张尺寸（模板整排\s*(.+?)，仅提示，不阻止打印）$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(
                    s,
                    @"^无法获取驱动纸张尺寸（模板整排\s*(.+?)，仅提示，不阻止打印）$",
                    isEn ? "Unable to read driver paper size (template row $1; advisory only)" : "Không thể đọc khổ giấy driver (hàng mẫu $1; chỉ cảnh báo)");
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^第\s*(\d+)\s*条规则使用数值比较，比较值必须为有效数字。$"))
            {
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^第\s*(\d+)\s*条规则使用数值比较，比较值必须为有效数字。$", isEn ? "Rule #$1 uses numeric comparison and requires a valid number." : "Quy tắc #$1 so sánh số nên cần giá trị số hợp lệ.");
            }
            else
            {
                s = s.Replace("(一维)", "(1D)").Replace("(二维)", "(2D)");
                s = s.Replace("[全局]", isEn ? "[Global]" : "[Toàn cục]")
                     .Replace("[缺失全局]", isEn ? "[Missing Global]" : "[Thiếu toàn cục]")
                     .Replace("（双击修复）", isEn ? " (double-click to fix)" : " (nhấp đúp để sửa)")
                     .Replace("[必填]", isEn ? "[Required]" : "[Bắt buộc]")
                     .Replace("[流水号]", isEn ? "[Serial]" : "[Số nhảy]");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"\[流水号·(\d+)\]", isEn ? "[Serial·$1]" : "[Số nhảy·$1]");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"\[定长(\d+)\]", isEn ? "[Len $1]" : "[Dài $1]");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"\[日期:([^\]]+)\]", isEn ? "[Date:$1]" : "[Ngày:$1]");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"\[时间:([^\]]+)\]", isEn ? "[Time:$1]" : "[Giờ:$1]");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"·\s*引用(\d+)", isEn ? "· $1 ref" : "· $1 tham chiếu");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"([LMQH])\s*-\s*恢复\s*(\d+%)", isEn ? "$1 - Recover $2" : "$1 - Khôi phục $2");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"(\d+)\s*列", isEn ? "$1 col" : "$1 cột");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"间距\s*([\d.]+)\s*mm", isEn ? "Gap $1 mm" : "Cách $1 mm");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"整排\s*([\d.]+×[\d.]+)\s*mm", isEn ? "Row $1 mm" : "Hàng $1 mm");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"纸张\s*([\d.]+\s*[×x]\s*[\d.]+)\s*mm", isEn ? "Paper $1 mm" : "Giấy $1 mm");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"模板\s*([\d.]+\s*[×x]\s*[\d.]+)\s*mm", isEn ? "Label $1 mm" : "Nhãn $1 mm");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"偏移\s*X:", isEn ? "Offset X:" : "Lệch X:");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"边距\s*L", isEn ? "Margins L" : "Lề L");
                s = s.Replace("水平 0 mm", isEn ? "Horizontal 0 mm" : "Ngang 0 mm")
                     .Replace("垂直 0 mm", isEn ? "Vertical 0 mm" : "Dọc 0 mm")
                     .Replace("纸张总尺寸 =", isEn ? "Total Paper Size =" : "Tổng khổ giấy =")
                     .Replace("（不可用）", isEn ? " (Unavailable)" : " (Không khả dụng)")
                     .Replace("↑ 出纸方向 ·", isEn ? "↑ Feed Direction ·" : "↑ Hướng ra giấy ·");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"向右\s*\+([\d.]+)\s*mm", isEn ? "Right +$1 mm" : "Sang phải +$1 mm");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"向左\s*(-?[\d.]+)\s*mm", isEn ? "Left $1 mm" : "Sang trái $1 mm");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"向下\s*\+([\d.]+)\s*mm", isEn ? "Down +$1 mm" : "Xuống +$1 mm");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"向上\s*(-?[\d.]+)\s*mm", isEn ? "Up $1 mm" : "Lên $1 mm");
                s = System.Text.RegularExpressions.Regex.Replace(s, @"请在画布上单击指定位置放置(.+?)（按 Esc 或画布右键取消）", m =>
                {
                    var tName = TranslateRuntimeText(m.Groups[1].Value, lang);
                    return isEn
                        ? $"Click on canvas to place {tName} (Esc or right-click to cancel)"
                        : $"Nhấp lên khung vẽ để đặt {tName} (Esc hoặc nhấp phải để hủy)";
                });
                s = System.Text.RegularExpressions.Regex.Replace(s, @"请在画布上拖拽绘制(.+?)大小，或单击按默认尺寸放置（按 Shift 等比/锁角，Esc 或右键取消）", m =>
                {
                    var tName = TranslateRuntimeText(m.Groups[1].Value, lang);
                    return isEn
                        ? $"Drag on canvas to draw {tName}, or click to place default size (Shift to lock ratio/angle, Esc or right-click to cancel)"
                        : $"Kéo trên khung vẽ để vẽ {tName}, hoặc nhấp để đặt kích thước mặc định (Shift khóa tỷ lệ/góc, Esc hoặc nhấp phải để hủy)";
                });
                s = System.Text.RegularExpressions.Regex.Replace(s, @"形状：(.+?)（点击展开 20 种形状并进入画布定点放置）", m =>
                {
                    var sName = TranslateRuntimeText(m.Groups[1].Value, lang);
                    return isEn
                        ? $"Shape: {sName} (Click to browse 20 shapes and place on canvas)"
                        : $"Hình: {sName} (Nhấp để mở 20 hình và đặt lên khung vẽ)";
                });
                s = System.Text.RegularExpressions.Regex.Replace(s, @"请在画布上拖拽绘制(.+?)（按 Esc 或画布右键取消）", m =>
                {
                    var tName = TranslateRuntimeText(m.Groups[1].Value, lang);
                    return isEn
                        ? $"Drag on canvas to draw {tName} (Esc or right-click to cancel)"
                        : $"Kéo trên khung vẽ để vẽ {tName} (Esc hoặc nhấp phải để hủy)";
                });
            }

            return hadDirtyStar ? s + " *" : s;
        }

        public static bool TryTranslatePhrase(string? zhSource, string? languageCode, out string translated)
        {
            translated = zhSource ?? string.Empty;
            if (string.IsNullOrWhiteSpace(zhSource))
            {
                return false;
            }

            var lang = CoreLocalization.ResolveOrDefault(languageCode ?? CurrentLanguage);
            if (string.Equals(lang, CoreLocalization.ChineseSimplified, StringComparison.OrdinalIgnoreCase))
            {
                translated = zhSource!;
                return true;
            }

            var map = string.Equals(lang, CoreLocalization.EnglishUs, StringComparison.OrdinalIgnoreCase)
                ? EnPhrases.Value
                : ViPhrases.Value;

            if (map.TryGetValue(zhSource!, out var hit) && !string.IsNullOrWhiteSpace(hit))
            {
                translated = hit;
                return true;
            }

            var trimmed = zhSource!.Trim();
            if (!string.Equals(trimmed, zhSource, StringComparison.Ordinal) &&
                map.TryGetValue(trimmed, out var trimmedHit) && !string.IsNullOrWhiteSpace(trimmedHit))
            {
                translated = zhSource.Replace(trimmed, trimmedHit);
                return true;
            }

            return false;
        }

        public static IReadOnlyDictionary<string, string> GetPhraseCatalogForTest(string languageCode)
        {
            var lang = CoreLocalization.ResolveOrDefault(languageCode);
            return string.Equals(lang, CoreLocalization.EnglishUs, StringComparison.OrdinalIgnoreCase)
                ? EnPhrases.Value
                : ViPhrases.Value;
        }

        public static ResourceDictionary LoadDictionaryForTest(string languageCode)
        {
            var resolved = CoreLocalization.ResolveOrDefault(languageCode);
            var dict = GetOrLoadDictionary(resolved);
            if (dict == null)
            {
                throw new InvalidOperationException($"Failed to load localization dictionary for '{resolved}'.");
            }

            return dict;
        }

        /// <summary>
        /// Ensures a Window resolves DynamicResource Str.* keys (even when Application.Current is null
        /// or a test host Application lacks Strings.*.xaml) and translates all literal Chinese UI
        /// elements live across zh-CN / en-US / vi-VN without restart.
        /// </summary>
        public static void AttachWindow(Window window)
        {
            if (window == null) return;

            var current = CurrentLanguage;
            EnsureWindowHasLanguageDictionaryIfNeeded(window, current);
            TranslateElementTree(window, current);

            window.Loaded += (_, _) =>
            {
                var lang = CurrentLanguage;
                EnsureWindowHasLanguageDictionaryIfNeeded(window, lang);
                TranslateElementTree(window, lang);
            };

            var weakWindow = new WeakReference<Window>(window);
            EventHandler<string>? handler = null;
            handler = (_, newLang) =>
            {
                if (!weakWindow.TryGetTarget(out var target))
                {
                    LanguageChanged -= handler;
                    return;
                }

                var dispatcher = target.Dispatcher;
                if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                {
                    LanguageChanged -= handler;
                    return;
                }

                void Refresh()
                {
                    if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                    {
                        return;
                    }
                    EnsureWindowHasLanguageDictionaryIfNeeded(target, newLang);
                    TranslateElementTree(target, newLang);
                }

                if (dispatcher.CheckAccess())
                {
                    Refresh();
                }
                else
                {
                    dispatcher.BeginInvoke(new Action(Refresh));
                }
            };

            LanguageChanged += handler;
            window.Closed += (_, _) => LanguageChanged -= handler;
        }

        private static bool HasLanguageDictionary(ResourceDictionary? resources)
        {
            if (resources?.MergedDictionaries == null) return false;
            foreach (var rd in resources.MergedDictionaries)
            {
                var src = rd.Source?.OriginalString;
                if (!string.IsNullOrWhiteSpace(src) &&
                    src!.IndexOf(DictionaryPathPrefix, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static void EnsureWindowHasLanguageDictionaryIfNeeded(Window targetWindow, string languageCode)
        {
            var app = Application.Current;
            if (app?.Resources != null && HasLanguageDictionary(app.Resources))
            {
                // Application-level dictionary already handles DynamicResource Str.*
                return;
            }

            var targetDict = GetOrLoadDictionary(languageCode);
            if (targetDict == null) return;

            var merged = targetWindow.Resources.MergedDictionaries;
            int existingIndex = -1;
            for (var i = 0; i < merged.Count; i++)
            {
                var src = merged[i].Source?.OriginalString;
                if (!string.IsNullOrWhiteSpace(src) &&
                    src!.IndexOf(DictionaryPathPrefix, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    existingIndex = i;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                merged[existingIndex] = targetDict;
            }
            else
            {
                merged.Add(targetDict);
            }
        }

        private static void TranslateElementTree(DependencyObject root, string languageCode)
        {
            var visited = new HashSet<object>();
            var stack = new Stack<object>();
            stack.Push(root);

            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (current == null || !visited.Add(current))
                {
                    continue;
                }

                if (current is DependencyObject depObj)
                {
                    TranslateSingleObject(depObj, languageCode);

                    if (depObj is FrameworkElement fe)
                    {
                        if (fe.ContextMenu != null)
                        {
                            stack.Push(fe.ContextMenu);
                        }
                        if (fe.ToolTip is DependencyObject tipDep)
                        {
                            stack.Push(tipDep);
                        }
                    }

                    if (depObj is Popup popup && popup.Child != null)
                    {
                        stack.Push(popup.Child);
                    }

                    if (depObj is ItemsControl itemsControl && itemsControl.Items != null)
                    {
                        foreach (var item in itemsControl.Items)
                        {
                            if (item is DependencyObject itemDep)
                            {
                                stack.Push(itemDep);
                            }
                        }
                    }

                    if (depObj is HeaderedContentControl hcc)
                    {
                        if (hcc.Header is DependencyObject headerDep) stack.Push(headerDep);
                        if (hcc.Content is DependencyObject contentDep) stack.Push(contentDep);
                    }
                    else if (depObj is ContentControl cc && cc.Content is DependencyObject ccDep)
                    {
                        stack.Push(ccDep);
                    }

                    if (depObj is TextBlock tb && tb.Inlines != null)
                    {
                        foreach (var inline in tb.Inlines)
                        {
                            stack.Push(inline);
                        }
                    }

                    foreach (var child in LogicalTreeHelper.GetChildren(depObj))
                    {
                        if (child is DependencyObject childDep)
                        {
                            stack.Push(childDep);
                        }
                    }

                    if (depObj is Visual || depObj is System.Windows.Media.Media3D.Visual3D)
                    {
                        int count = VisualTreeHelper.GetChildrenCount(depObj);
                        for (var i = 0; i < count; i++)
                        {
                            stack.Push(VisualTreeHelper.GetChild(depObj, i));
                        }
                    }
                }
            }
        }

        private static void TranslateSingleObject(DependencyObject obj, string languageCode)
        {
            if (obj is TextBlock tb)
            {
                TranslateStringProperty(tb, TextBlock.TextProperty, OriginalTextProperty, LastAppliedTextProperty, languageCode);
            }
            else if (obj is Run run)
            {
                TranslateStringProperty(run, Run.TextProperty, OriginalTextProperty, LastAppliedTextProperty, languageCode);
            }

            if (obj is HeaderedContentControl hcc)
            {
                TranslateStringProperty(hcc, HeaderedContentControl.HeaderProperty, OriginalHeaderProperty, LastAppliedHeaderProperty, languageCode);
            }

            if (obj is HeaderedItemsControl hic)
            {
                TranslateStringProperty(hic, HeaderedItemsControl.HeaderProperty, OriginalHeaderProperty, LastAppliedHeaderProperty, languageCode);
            }

            if (obj is ContentControl cc && cc is not Window)
            {
                TranslateStringProperty(cc, ContentControl.ContentProperty, OriginalContentProperty, LastAppliedContentProperty, languageCode);
            }

            if (obj is FrameworkElement fe)
            {
                TranslateStringProperty(fe, FrameworkElement.ToolTipProperty, OriginalToolTipProperty, LastAppliedToolTipProperty, languageCode);
            }
        }

        private static void TranslateStringProperty(
            DependencyObject obj,
            DependencyProperty targetProp,
            DependencyProperty originalProp,
            DependencyProperty lastAppliedProp,
            string languageCode)
        {
            // Never overwrite DynamicResource or data-bound properties
            var local = obj.ReadLocalValue(targetProp);
            if (local == DependencyProperty.UnsetValue)
            {
                return;
            }

            var typeName = local.GetType().Name;
            if (typeName.IndexOf("Expression", StringComparison.OrdinalIgnoreCase) >= 0 ||
                typeName.IndexOf("ResourceReference", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return;
            }

            var currentStr = local as string;
            var storedOriginal = obj.GetValue(originalProp) as string;
            var lastApplied = obj.GetValue(lastAppliedProp) as string;

            // Support runtime SetLocalizedText(...) bindings on TextBlock.Text
            if (targetProp == TextBlock.TextProperty)
            {
                var boundKey = obj.GetValue(BoundResourceKeyProperty) as string;
                if (!string.IsNullOrWhiteSpace(boundKey))
                {
                    if (string.Equals(currentStr, lastApplied, StringComparison.Ordinal))
                    {
                        var boundArgs = obj.GetValue(BoundResourceArgsProperty) as object?[];
                        var refreshed = boundArgs != null && boundArgs.Length > 0
                            ? Format(boundKey!, boundArgs)
                            : Get(boundKey!);
                        if (!string.Equals(currentStr, refreshed, StringComparison.Ordinal))
                        {
                            obj.SetValue(targetProp, refreshed);
                        }
                        obj.SetValue(lastAppliedProp, refreshed);
                        return;
                    }

                    // Overwritten or cleared externally -> detach bound resource key
                    obj.ClearValue(BoundResourceKeyProperty);
                    obj.ClearValue(BoundResourceArgsProperty);
                }
            }

            // Detect external runtime mutations (e.g. business code overwriting or clearing a feedback TextBlock)
            if (storedOriginal != null && !string.Equals(currentStr, lastApplied, StringComparison.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(currentStr))
                {
                    // Cleared by runtime code: drop stale cache and never resurrect old text
                    obj.ClearValue(originalProp);
                    obj.ClearValue(lastAppliedProp);
                    return;
                }

                if (ContainsCjk(currentStr!))
                {
                    // Updated to a new Chinese string: refresh source cache
                    storedOriginal = currentStr;
                    obj.SetValue(originalProp, storedOriginal);
                }
                else
                {
                    // Runtime code wrote a localized or dynamic non-CJK string directly: yield ownership
                    obj.ClearValue(originalProp);
                    obj.ClearValue(lastAppliedProp);
                    return;
                }
            }

            if (storedOriginal == null)
            {
                if (string.IsNullOrWhiteSpace(currentStr) || !ContainsCjk(currentStr!))
                {
                    return;
                }
                storedOriginal = currentStr;
                obj.SetValue(originalProp, storedOriginal);
            }

            if (string.Equals(languageCode, CoreLocalization.ChineseSimplified, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(currentStr, storedOriginal, StringComparison.Ordinal))
                {
                    obj.SetValue(targetProp, storedOriginal);
                }
                obj.SetValue(lastAppliedProp, storedOriginal);
                return;
            }

            if (TryTranslatePhrase(storedOriginal, languageCode, out var translated))
            {
                if (!string.Equals(currentStr, translated, StringComparison.Ordinal))
                {
                    obj.SetValue(targetProp, translated);
                }
                obj.SetValue(lastAppliedProp, translated);
            }
            else
            {
                obj.SetValue(lastAppliedProp, currentStr);
            }
        }

        private static bool ContainsCjk(string s)
        {
            for (var i = 0; i < s.Length; i++)
            {
                var ch = s[i];
                if (ch >= 0x4E00 && ch <= 0x9FFF)
                {
                    return true;
                }
            }
            return false;
        }

        private static IReadOnlyDictionary<string, string> LoadEmbeddedPhrases(string suffix)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var asm = typeof(LocalizationService).Assembly;
                string? resourceName = null;
                foreach (var name in asm.GetManifestResourceNames())
                {
                    if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        resourceName = name;
                        break;
                    }
                }

                if (resourceName == null) return result;

                using var stream = asm.GetManifestResourceStream(resourceName);
                if (stream == null) return result;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var json = reader.ReadToEnd();
                var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                if (parsed != null)
                {
                    foreach (var kv in parsed)
                    {
                        if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                        {
                            result[kv.Key] = kv.Value;
                        }
                    }
                }
            }
            catch
            {
                // Fail-safe: return whatever loaded cleanly without crashing UI.
            }

            return result;
        }

        private static IReadOnlyDictionary<string, string>? GetOrLoadStringTable(string languageCode)
        {
            var resolved = CoreLocalization.ResolveOrDefault(languageCode);
            lock (SyncRoot)
            {
                if (LoadedStringTables.TryGetValue(resolved, out var cached))
                {
                    return cached;
                }
            }

            // Prefer thread-agnostic XML parsing from embedded resource so MTA background threads
            // (e.g. async update checks after ConfigureAwait(false)) always resolve strings safely.
            var parsed = TryLoadStringTableFromEmbeddedXaml(resolved);
            if (parsed != null && parsed.Count > 0)
            {
                lock (SyncRoot)
                {
                    LoadedStringTables[resolved] = parsed;
                }
                return parsed;
            }

            var dict = GetOrLoadDictionary(resolved);
            if (dict != null)
            {
                var snapshot = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (DictionaryEntry entry in dict)
                {
                    if (entry.Key is string k && entry.Value is string v)
                    {
                        snapshot[k] = v;
                    }
                }

                lock (SyncRoot)
                {
                    LoadedStringTables[resolved] = snapshot;
                }
                return snapshot;
            }

            return null;
        }

        private static IReadOnlyDictionary<string, string>? TryLoadStringTableFromEmbeddedXaml(string resolvedLanguage)
        {
            try
            {
                var suffix = $"Strings.{resolvedLanguage}.xaml";
                var asm = typeof(LocalizationService).Assembly;
                string? resourceName = null;
                foreach (var name in asm.GetManifestResourceNames())
                {
                    if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        resourceName = name;
                        break;
                    }
                }

                if (resourceName == null) return null;

                using var stream = asm.GetManifestResourceStream(resourceName);
                if (stream == null) return null;

                var doc = XDocument.Load(stream);
                XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                if (doc.Root != null)
                {
                    foreach (var elem in doc.Root.Elements())
                    {
                        var key = elem.Attribute(xNs + "Key")?.Value;
                        if (!string.IsNullOrWhiteSpace(key))
                        {
                            map[key!] = elem.Value;
                        }
                    }
                }

                return map;
            }
            catch
            {
                return null;
            }
        }

        private static ResourceDictionary? GetOrLoadDictionary(string languageCode)
        {
            var resolved = CoreLocalization.ResolveOrDefault(languageCode);
            lock (SyncRoot)
            {
                if (LoadedDictionaries.TryGetValue(resolved, out var cached))
                {
                    return cached;
                }
            }

            try
            {
                _ = PackUriHelper.UriSchemePack;
                var uri = new Uri(GetDictionaryUriString(resolved), UriKind.Absolute);
                var dict = new ResourceDictionary { Source = uri };
                lock (SyncRoot)
                {
                    LoadedDictionaries[resolved] = dict;
                }
                return dict;
            }
            catch
            {
                return null;
            }
        }

        private static void ApplyToApplicationResources(string resolvedLanguage)
        {
            var app = Application.Current;
            if (app?.Resources == null)
            {
                return;
            }

            void Swap()
            {
                var merged = app.Resources.MergedDictionaries;
                var targetDict = GetOrLoadDictionary(resolvedLanguage);
                if (targetDict == null)
                {
                    return;
                }

                int existingIndex = -1;
                for (var i = 0; i < merged.Count; i++)
                {
                    var src = merged[i].Source?.OriginalString;
                    if (!string.IsNullOrWhiteSpace(src) &&
                        src!.IndexOf(DictionaryPathPrefix, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        existingIndex = i;
                        break;
                    }
                }

                if (existingIndex >= 0)
                {
                    merged[existingIndex] = targetDict;
                }
                else
                {
                    merged.Add(targetDict);
                }
            }

            var dispatcher = app.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                return;
            }

            if (dispatcher.CheckAccess())
            {
                Swap();
            }
            else
            {
                dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
                    {
                        Swap();
                    }
                }));
            }
        }
    }
}
