using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Validation;
using AutoLabel.Rendering;
using SkiaSharp;

namespace AutoLabel.Printing.Backends
{
    public sealed class WindowsDriverPrintBackend : IPrintBackend
    {
        private readonly ILabelRenderer _renderer;

        public WindowsDriverPrintBackend(ILabelRenderer? renderer = null)
        {
            _renderer = renderer ?? new SkiaLabelRenderer();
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
                if (res != null && res.X > 0 && res.Y > 0)
                {
                    info.DpiX = res.X;
                    info.DpiY = res.Y;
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
                // Leave PaperSizeAvailable = false so validator blocks safely.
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
                        ErrorCode = AutoLabelErrorCode.PrinterInvalid,
                        ErrorMessage = "指定的打印机不存在或当前不可用。"
                    });
                }

                var rowIndex = 0;
                var renderOptions = new RenderOptions
                {
                    Dpi = job.TargetDpi,
                    Mode = RenderMode.Print1bpp,
                    ThrowOnMissingFont = false,
                    ThrowOnTextOverflow = false
                };

                using (var doc = new PrintDocument())
                {
                    doc.PrinterSettings = settings;
                    doc.DocumentName = job.DocumentName;
                    doc.PrintController = new StandardPrintController();

                    doc.PrintPage += (sender, e) =>
                    {
                        if (ct.IsCancellationRequested || rowIndex >= job.Rows.Count)
                        {
                            e.HasMorePages = false;
                            return;
                        }

                        var row = job.Rows[rowIndex++];
                        using (var skBitmap = _renderer.RenderRow(job.Template, row, job.Assets, renderOptions))
                        using (var gdiBitmap = ToGdiBitmap(skBitmap, job.TargetDpi))
                        {
                            var g = e.Graphics;
                            if (g != null)
                            {
                                g.PageUnit = GraphicsUnit.Pixel;
                                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                                g.PixelOffsetMode = PixelOffsetMode.None;
                                g.SmoothingMode = SmoothingMode.None;
                                g.DrawImageUnscaled(gdiBitmap, 0, 0);
                            }
                        }

                        e.HasMorePages = rowIndex < job.Rows.Count && !ct.IsCancellationRequested;
                    };

                    doc.Print();
                }

                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = true,
                    ErrorCode = AutoLabelErrorCode.None,
                    RowsSubmitted = rowIndex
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
                    ErrorCode = AutoLabelErrorCode.SpoolerSubmitFailed,
                    ErrorMessage = "提交打印任务到 Windows 打印队列失败，请检查打印机连接与驱动状态。"
                });
            }
        }

        private static Bitmap ToGdiBitmap(SKBitmap skBitmap, int dpi)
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
                var buffer = new byte[stride * height];
                var pixels = skBitmap.Pixels;

                for (var y = 0; y < height; y++)
                {
                    var rowOffset = y * stride;
                    var srcRow = y * width;
                    for (var x = 0; x < width; x++)
                    {
                        var c = pixels[srcRow + x];
                        var lum = (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000;
                        if (lum >= 128)
                        {
                            buffer[rowOffset + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                        }
                    }
                }

                Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
            }
            finally
            {
                bmp.UnlockBits(data);
            }

            return bmp;
        }
    }
}
