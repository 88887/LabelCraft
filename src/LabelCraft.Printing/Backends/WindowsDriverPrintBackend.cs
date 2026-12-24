using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Validation;
using LabelCraft.Rendering;
using SkiaSharp;

namespace LabelCraft.Printing.Backends
{
    public sealed class WindowsDriverPrintBackend : IPrintBackend
    {
        private const int LOGPIXELSX = 88;
        private const int LOGPIXELSY = 90;
        private const int PHYSICALOFFSETX = 112;
        private const int PHYSICALOFFSETY = 113;

        private readonly ILabelRenderer _renderer;
        private readonly IBatchDataExpander _expander;
        private readonly Func<PrintController> _printControllerFactory;

        public WindowsDriverPrintBackend(ILabelRenderer? renderer = null, IBatchDataExpander? expander = null)
            : this(renderer, expander, null)
        {
        }

        internal WindowsDriverPrintBackend(
            ILabelRenderer? renderer,
            IBatchDataExpander? expander,
            Func<PrintController>? printControllerFactory)
        {
            _renderer = renderer ?? new SkiaLabelRenderer();
            _expander = expander ?? new BatchDataExpander();
            _printControllerFactory = printControllerFactory ?? (() => new StandardPrintController());
        }

        public string BackendName => "WindowsDriver";

        public PrinterMediaInfo QueryPrinterMedia(string printerName)
        {
            var info = new PrinterMediaInfo { PrinterName = printerName ?? string.Empty };
            if (string.IsNullOrWhiteSpace(printerName))
            {
                return info;
            }

            try
            {
                var settings = new PrinterSettings { PrinterName = printerName };
                if (!settings.IsValid)
                {
                    return info;
                }

                info.IsAvailable = true;
                var pageSettings = settings.DefaultPageSettings;
                var res = pageSettings.PrinterResolution;
                var resX = res != null ? res.X : 0;
                var resY = res != null ? res.Y : 0;

                int dcDpiX = 0;
                int dcDpiY = 0;
                int physOffsetX = 0;
                int physOffsetY = 0;
                var dcMeasured = TryReadHardwareDpi(settings, pageSettings, out dcDpiX, out dcDpiY, out physOffsetX, out physOffsetY);

                var resolvedDpi = ResolveEffectiveDpi(dcDpiX, dcDpiY, resX, resY, out var measured);
                info.DpiX = resolvedDpi.DpiX;
                info.DpiY = resolvedDpi.DpiY;
                info.IsHardwareDpiMeasured = measured;
                if (dcMeasured && dcDpiX > 0 && dcDpiY > 0)
                {
                    info.PhysicalOffsetXDots = Math.Max(0, physOffsetX);
                    info.PhysicalOffsetYDots = Math.Max(0, physOffsetY);
                }

                var paper = pageSettings.PaperSize;
                if (paper != null && paper.Width > 0 && paper.Height > 0)
                {
                    // PaperSize Width/Height are in hundredths of an inch
                    var wMm = paper.Width / 100.0 * 25.4;
                    var hMm = paper.Height / 100.0 * 25.4;
                    if (pageSettings.Landscape)
                    {
                        var tmp = wMm;
                        wMm = hMm;
                        hMm = tmp;
                    }

                    info.PaperWidthMm = wMm;
                    info.PaperHeightMm = hMm;
                    info.PaperSizeAvailable = true;
                }
            }
            catch
            {
                // Leave PaperSizeAvailable = false so validator handles safely.
            }

            return info;
        }

        public PrinterStatusInfo QueryPrinterStatus(string printerName)
        {
            var status = new PrinterStatusInfo { PrinterName = printerName ?? string.Empty };
            if (string.IsNullOrWhiteSpace(printerName))
            {
                status.StatusText = "未选择打印机";
                return status;
            }

            try
            {
                var settings = new PrinterSettings { PrinterName = printerName };
                if (!settings.IsValid)
                {
                    status.HasError = true;
                    status.StatusText = "打印机不存在或不可用";
                    return status;
                }

                status.IsOnline = true;
                status.StatusText = "就绪";
            }
            catch
            {
                status.HasError = true;
                status.StatusText = "无法读取打印机状态";
            }

            return status;
        }

        public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (job == null) throw new ArgumentNullException(nameof(job));

            try
            {
                var settings = new PrinterSettings { PrinterName = job.PrinterName };
                if (!settings.IsValid)
                {
                    return Task.FromResult(new PrintSubmitResult
                    {
                        Submitted = false,
                        ErrorCode = LabelCraftErrorCode.PrinterInvalid,
                        ErrorMessage = "指定的打印机不存在或当前不可用。"
                    });
                }

                var runs = PrintRowRunCompressor.Compress(job.Template, _expander, job.Rows);
                if (runs.Count == 0)
                {
                    return Task.FromResult(new PrintSubmitResult
                    {
                        Submitted = true,
                        ErrorCode = LabelCraftErrorCode.None,
                        RowsSubmitted = 0
                    });
                }

                var effectivePaperDims = Core.Models.PageLayoutGeometry.GetEffectiveDimensionsMm(job.Template.Page);
                var targetPaperSize = ResolvePaperSize(
                    EnumeratePaperSizes(settings),
                    effectivePaperDims.PaperWidthMm,
                    effectivePaperDims.PaperHeightMm);

                // Collapse homogeneous single-run batch into hardware driver Copies when supported
                var useHardwareCopies =
                    runs.Count == 1 &&
                    runs[0].RepeatCount > 1 &&
                    runs[0].RepeatCount <= short.MaxValue &&
                    settings.MaximumCopies >= runs[0].RepeatCount;

                if (useHardwareCopies)
                {
                    settings.Copies = (short)runs[0].RepeatCount;
                }
                else
                {
                    settings.Copies = 1;
                }

                var runIndex = 0;
                var copyInRun = 0;
                var logicalRowsSubmitted = 0;
                Bitmap? cachedBitmap = null;
                var cachedRunIndex = -1;
                var cachedDpi = -1;

                try
                {
                    using (var doc = new PrintDocument())
                    {
                        doc.PrinterSettings = settings;
                        doc.DocumentName = job.DocumentName;
                        doc.OriginAtMargins = false;
                        doc.PrintController = _printControllerFactory();

                        ApplyTemplatePageSettings(doc.DefaultPageSettings, targetPaperSize);

                        doc.QueryPageSettings += (sender, e) =>
                        {
                            ApplyTemplatePageSettings(e.PageSettings, targetPaperSize);
                        };

                        doc.PrintPage += (sender, e) =>
                        {
                            if (ct.IsCancellationRequested)
                            {
                                e.Cancel = true;
                                e.HasMorePages = false;
                                return;
                            }

                            if (runIndex >= runs.Count)
                            {
                                e.HasMorePages = false;
                                return;
                            }

                            var currentRun = runs[runIndex];
                            var g = e.Graphics;
                            if (g != null)
                            {
                                var effectiveDpi = job.TargetDpi > 0 ? job.TargetDpi : 203;
                                int? physOffsetX = null;
                                int? physOffsetY = null;
                                var dcDpiX = 0;
                                var dcDpiY = 0;

                                if (TryReadGraphicsDeviceCaps(g, out var capDpiX, out var capDpiY, out var capOffX, out var capOffY))
                                {
                                    dcDpiX = capDpiX;
                                    dcDpiY = capDpiY;
                                    physOffsetX = capOffX;
                                    physOffsetY = capOffY;
                                    if (capDpiX > 0 && capDpiX == capDpiY)
                                    {
                                        effectiveDpi = capDpiX;
                                    }
                                }

                                if (cachedBitmap == null || cachedRunIndex != runIndex || cachedDpi != effectiveDpi)
                                {
                                    cachedBitmap?.Dispose();
                                    var renderOptions = new RenderOptions
                                    {
                                        Dpi = effectiveDpi,
                                        Mode = RenderMode.Print1bpp,
                                        ThrowOnMissingFont = false,
                                        ThrowOnTextOverflow = false
                                    };

                                    using (var skBitmap = _renderer.RenderRow(job.Template, currentRun.Row, job.Assets, renderOptions))
                                    {
                                        cachedBitmap = ToGdiBitmap(skBitmap, effectiveDpi);
                                    }

                                    cachedRunIndex = runIndex;
                                    cachedDpi = effectiveDpi;
                                }

                                var drawDpiX = dcDpiX > 0 ? dcDpiX : effectiveDpi;
                                var drawDpiY = dcDpiY > 0 ? dcDpiY : effectiveDpi;
                                var origin = ComputePhysicalOriginOffsetPx(
                                    physOffsetX,
                                    physOffsetY,
                                    e.PageSettings.HardMarginX,
                                    e.PageSettings.HardMarginY,
                                    drawDpiX,
                                    drawDpiY);

                                g.PageUnit = GraphicsUnit.Pixel;
                                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                                g.PixelOffsetMode = PixelOffsetMode.None;
                                g.SmoothingMode = SmoothingMode.None;

                                // Explicit 1:1 device-pixel rectangle avoids GDI+ DrawImageUnscaled DPI rescaling
                                g.DrawImage(
                                    cachedBitmap,
                                    new Rectangle(origin.OffsetX, origin.OffsetY, cachedBitmap.Width, cachedBitmap.Height));
                            }

                            if (ct.IsCancellationRequested)
                            {
                                e.Cancel = true;
                                e.HasMorePages = false;
                                return;
                            }

                            if (useHardwareCopies)
                            {
                                logicalRowsSubmitted += currentRun.RepeatCount;
                                runIndex++;
                                e.HasMorePages = false;
                            }
                            else
                            {
                                logicalRowsSubmitted++;
                                copyInRun++;
                                if (copyInRun >= currentRun.RepeatCount)
                                {
                                    runIndex++;
                                    copyInRun = 0;
                                }

                                e.HasMorePages = runIndex < runs.Count;
                            }
                        };

                        doc.Print();
                        ct.ThrowIfCancellationRequested();
                    }
                }
                finally
                {
                    cachedBitmap?.Dispose();
                }

                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = true,
                    ErrorCode = LabelCraftErrorCode.None,
                    RowsSubmitted = logicalRowsSubmitted
                });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = false,
                    ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                    ErrorMessage = "提交打印任务到 Windows 打印队列失败，请检查打印机连接与驱动状态。"
                });
            }
        }

        internal static (int DpiX, int DpiY) ResolveEffectiveDpi(int dcDpiX, int dcDpiY, int resolutionX, int resolutionY)
        {
            return ResolveEffectiveDpi(dcDpiX, dcDpiY, resolutionX, resolutionY, out _);
        }

        internal static (int DpiX, int DpiY) ResolveEffectiveDpi(int dcDpiX, int dcDpiY, int resolutionX, int resolutionY, out bool isHardwareMeasured)
        {
            if (dcDpiX > 0 && dcDpiY > 0)
            {
                isHardwareMeasured = true;
                return (dcDpiX, dcDpiY);
            }

            if (resolutionX > 0 && resolutionY > 0)
            {
                isHardwareMeasured = true;
                return (resolutionX, resolutionY);
            }

            isHardwareMeasured = false;
            return (203, 203);
        }

        internal static PaperSize ResolvePaperSize(IEnumerable<PaperSize>? supportedSizes, double widthMm, double heightMm)
        {
            var w100 = Math.Max(1, (int)Math.Round(widthMm / 25.4 * 100.0, MidpointRounding.AwayFromZero));
            var h100 = Math.Max(1, (int)Math.Round(heightMm / 25.4 * 100.0, MidpointRounding.AwayFromZero));

            if (supportedSizes != null)
            {
                foreach (var candidate in supportedSizes)
                {
                    if (candidate == null) continue;
                    if (Math.Abs(candidate.Width - w100) <= 1 && Math.Abs(candidate.Height - h100) <= 1)
                    {
                        return candidate;
                    }
                }
            }

            return new PaperSize("LabelCraft", w100, h100);
        }

        internal static (int OffsetX, int OffsetY) ComputePhysicalOriginOffsetPx(
            int? dcPhysicalOffsetX,
            int? dcPhysicalOffsetY,
            float hardMarginXHundredthsInch,
            float hardMarginYHundredthsInch,
            int dpiX,
            int dpiY)
        {
            var effDpiX = dpiX > 0 ? dpiX : 203;
            var effDpiY = dpiY > 0 ? dpiY : 203;

            var offX = dcPhysicalOffsetX.HasValue && dcPhysicalOffsetX.Value >= 0
                ? dcPhysicalOffsetX.Value
                : Math.Max(0, (int)Math.Round(hardMarginXHundredthsInch / 100.0 * effDpiX, MidpointRounding.AwayFromZero));

            var offY = dcPhysicalOffsetY.HasValue && dcPhysicalOffsetY.Value >= 0
                ? dcPhysicalOffsetY.Value
                : Math.Max(0, (int)Math.Round(hardMarginYHundredthsInch / 100.0 * effDpiY, MidpointRounding.AwayFromZero));

            // Shift drawing origin negatively to cancel non-printable hardware margin and align to physical (0,0)
            return (-offX, -offY);
        }

        private static IEnumerable<PaperSize> EnumeratePaperSizes(PrinterSettings settings)
        {
            var list = new List<PaperSize>();
            try
            {
                foreach (PaperSize ps in settings.PaperSizes)
                {
                    if (ps != null)
                    {
                        list.Add(ps);
                    }
                }
            }
            catch
            {
                // Some virtual drivers throw when enumerating PaperSizes; fall back to custom PaperSize.
            }

            return list;
        }

        private static void ApplyTemplatePageSettings(PageSettings pageSettings, PaperSize targetPaperSize)
        {
            try
            {
                pageSettings.PaperSize = targetPaperSize;
                pageSettings.Margins = new Margins(0, 0, 0, 0);
                pageSettings.Landscape = false;
            }
            catch
            {
                // Ignore driver-specific PaperSize assignment restrictions; physical offset compensation still applies.
            }
        }

        private static bool TryReadHardwareDpi(
            PrinterSettings settings,
            PageSettings pageSettings,
            out int dpiX,
            out int dpiY,
            out int physOffsetX,
            out int physOffsetY)
        {
            dpiX = 0;
            dpiY = 0;
            physOffsetX = 0;
            physOffsetY = 0;
            try
            {
                using (var g = settings.CreateMeasurementGraphics(pageSettings))
                {
                    if (TryReadGraphicsDeviceCaps(g, out dpiX, out dpiY, out physOffsetX, out physOffsetY))
                    {
                        return dpiX > 0 && dpiY > 0;
                    }
                }
            }
            catch
            {
                // Fall back to PrinterResolution
            }

            return false;
        }

        private static bool TryReadGraphicsDeviceCaps(Graphics g, out int dpiX, out int dpiY, out int physOffsetX, out int physOffsetY)
        {
            dpiX = 0;
            dpiY = 0;
            physOffsetX = 0;
            physOffsetY = 0;

            var hdc = IntPtr.Zero;
            try
            {
                hdc = g.GetHdc();
                if (hdc == IntPtr.Zero)
                {
                    return false;
                }

                dpiX = GetDeviceCaps(hdc, LOGPIXELSX);
                dpiY = GetDeviceCaps(hdc, LOGPIXELSY);
                physOffsetX = GetDeviceCaps(hdc, PHYSICALOFFSETX);
                physOffsetY = GetDeviceCaps(hdc, PHYSICALOFFSETY);
                return dpiX > 0 && dpiY > 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (hdc != IntPtr.Zero)
                {
                    try
                    {
                        g.ReleaseHdc(hdc);
                    }
                    catch
                    {
                        // Ignore cleanup exception
                    }
                }
            }
        }

        [DllImport("gdi32.dll")]
        private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

        internal static Bitmap ToGdiBitmap(SKBitmap skBitmap, int dpi)
        {
            // True 1bpp indexed bitmap (0 = Black, 1 = White) per AGENTS.md 1bpp print fidelity red line
            var width = skBitmap.Width;
            var height = skBitmap.Height;
            var bmp = new Bitmap(width, height, PixelFormat.Format1bppIndexed);
            bmp.SetResolution(dpi, dpi);

            var palette = bmp.Palette;
            palette.Entries[0] = Color.Black;
            palette.Entries[1] = Color.White;
            bmp.Palette = palette;

            var data = bmp.LockBits(
                new Rectangle(0, 0, width, height),
                ImageLockMode.WriteOnly,
                PixelFormat.Format1bppIndexed);
            try
            {
                var stride = Math.Abs(data.Stride);
                var dstRowBuffer = new byte[stride];

                if (skBitmap.ColorType == SKColorType.Bgra8888)
                {
                    var basePtr = skBitmap.GetPixels();
                    if (basePtr != IntPtr.Zero)
                    {
                        var srcRowBytes = skBitmap.RowBytes;
                        var srcRowBuffer = new byte[srcRowBytes];
                        for (var y = 0; y < height; y++)
                        {
                            Array.Clear(dstRowBuffer, 0, stride);
                            var srcRowPtr = IntPtr.Add(basePtr, y * srcRowBytes);
                            Marshal.Copy(srcRowPtr, srcRowBuffer, 0, srcRowBytes);

                            for (var x = 0; x < width; x++)
                            {
                                var idx = x << 2;
                                var b = srcRowBuffer[idx];
                                var g = srcRowBuffer[idx + 1];
                                var r = srcRowBuffer[idx + 2];
                                var lum = (r * 299 + g * 587 + b * 114) / 1000;
                                if (lum >= 128)
                                {
                                    dstRowBuffer[x >> 3] |= (byte)(0x80 >> (x & 7));
                                }
                            }

                            var dstRowPtr = IntPtr.Add(data.Scan0, y * data.Stride);
                            Marshal.Copy(dstRowBuffer, 0, dstRowPtr, stride);
                        }

                        return bmp;
                    }
                }

                var pixels = skBitmap.Pixels;
                for (var y = 0; y < height; y++)
                {
                    Array.Clear(dstRowBuffer, 0, stride);
                    var srcRow = y * width;
                    for (var x = 0; x < width; x++)
                    {
                        var c = pixels[srcRow + x];
                        var lum = (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000;
                        if (lum >= 128)
                        {
                            dstRowBuffer[x >> 3] |= (byte)(0x80 >> (x & 7));
                        }
                    }

                    var dstRowPtr = IntPtr.Add(data.Scan0, y * data.Stride);
                    Marshal.Copy(dstRowBuffer, 0, dstRowPtr, stride);
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }

            return bmp;
        }
    }
}
