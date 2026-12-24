using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Validation;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Images;
using SkiaSharp;

namespace LabelCraft.Printing.Backends
{
    /// <summary>
    /// Wave 3 (T2.30): Device-level thermal print control options (non-RFID: darkness, speed, cutter).
    /// </summary>
    public sealed class ThermalDeviceControlOptions
    {
        public int? Darkness { get; set; }
        public int? PrintSpeed { get; set; }
        public bool EnableCutter { get; set; }
    }

    /// <summary>
    /// Wave 3 (T2.30): EPL2 thermal printer command generator (Eltron / Zebra desktop printers).
    /// Encodes true 1bpp packed bitmap via GW raw binary command with optional darkness/speed/cutter.
    /// </summary>
    public static class Epl2CommandGenerator
    {
        public static byte[] GenerateBitmapJob(
            SKBitmap bitmap1Bpp,
            int gapDots = 24,
            int copies = 1,
            ThermalDeviceControlOptions? control = null)
        {
            if (bitmap1Bpp == null) throw new ArgumentNullException(nameof(bitmap1Bpp));
            if (copies <= 0) throw new ArgumentOutOfRangeException(nameof(copies));

            var width = bitmap1Bpp.Width;
            var height = bitmap1Bpp.Height;
            // EPL2 GW: 0 = black dot, 1 = white dot
            var packed = ImageDitheringProcessor.PackTo1BppBytes(bitmap1Bpp, blackIsOne: false, out var bytesPerRow);

            using var ms = new MemoryStream();
            void WriteAscii(string s)
            {
                var b = Encoding.ASCII.GetBytes(s);
                ms.Write(b, 0, b.Length);
            }

            WriteAscii("\r\nN\r\n");
            if (control?.Darkness != null)
            {
                var d = Math.Max(0, Math.Min(15, control.Darkness.Value));
                WriteAscii($"D{d}\r\n");
            }
            if (control?.PrintSpeed != null)
            {
                var s = Math.Max(1, Math.Min(6, control.PrintSpeed.Value));
                WriteAscii($"S{s}\r\n");
            }
            if (control?.EnableCutter == true)
            {
                WriteAscii("OC\r\n");
            }

            WriteAscii($"q{width}\r\n");
            WriteAscii($"Q{height},{Math.Max(0, gapDots)}\r\n");
            WriteAscii($"GW0,0,{bytesPerRow},{height},");
            ms.Write(packed, 0, packed.Length);
            WriteAscii($"\r\nP{copies}\r\n");
            return ms.ToArray();
        }
    }

    /// <summary>
    /// Wave 3 (T2.30): CPCL thermal printer command generator (Zebra / HPRT mobile & portable label printers).
    /// Encodes true 1bpp packed bitmap via EG (Expanded Graphics) ASCII hex command with tone/speed/cutter.
    /// </summary>
    public static class CpclCommandGenerator
    {
        public static byte[] GenerateBitmapJob(
            SKBitmap bitmap1Bpp,
            int dpi = 203,
            int copies = 1,
            ThermalDeviceControlOptions? control = null)
        {
            if (bitmap1Bpp == null) throw new ArgumentNullException(nameof(bitmap1Bpp));
            if (dpi <= 0) throw new ArgumentOutOfRangeException(nameof(dpi));
            if (copies <= 0) throw new ArgumentOutOfRangeException(nameof(copies));

            var width = bitmap1Bpp.Width;
            var height = bitmap1Bpp.Height;
            // CPCL EG: 1 = black dot, 0 = white dot
            var packed = ImageDitheringProcessor.PackTo1BppBytes(bitmap1Bpp, blackIsOne: true, out var bytesPerRow);

            var sb = new StringBuilder();
            sb.Append($"! 0 {dpi} {dpi} {height} {copies}\r\n");
            sb.Append($"PW {width}\r\n");
            if (control?.Darkness != null)
            {
                sb.Append($"TONE {Math.Max(0, Math.Min(200, control.Darkness.Value))}\r\n");
            }
            if (control?.PrintSpeed != null)
            {
                sb.Append($"SPEED {Math.Max(0, Math.Min(5, control.PrintSpeed.Value))}\r\n");
            }

            sb.Append($"EG {bytesPerRow} {height} 0 0 ");
            const string hexChars = "0123456789ABCDEF";
            for (var i = 0; i < packed.Length; i++)
            {
                var b = packed[i];
                sb.Append(hexChars[(b >> 4) & 0xF]);
                sb.Append(hexChars[b & 0xF]);
            }

            sb.Append("\r\n");
            if (control?.EnableCutter == true)
            {
                sb.Append("CUT\r\n");
            }
            sb.Append("FORM\r\nPRINT\r\n");
            return Encoding.ASCII.GetBytes(sb.ToString());
        }
    }

    /// <summary>
    /// Wave 3 (T2.30): Production IPrintBackend for EPL2 thermal printers integrated with PrintPipeline.
    /// </summary>
    public sealed class Epl2PrintBackend : IPrintBackend
    {
        private readonly ILabelRenderer _renderer;
        private readonly IBatchDataExpander _expander;
        private readonly IRawPrinterTransport _transport;
        private readonly IPrintBackend _mediaBackend;
        private readonly ThermalDeviceControlOptions? _control;

        public Epl2PrintBackend(
            ILabelRenderer? renderer = null,
            IBatchDataExpander? expander = null,
            IRawPrinterTransport? transport = null,
            IPrintBackend? mediaBackend = null,
            ThermalDeviceControlOptions? control = null)
        {
            _renderer = renderer ?? new SkiaLabelRenderer();
            _expander = expander ?? new BatchDataExpander();
            _transport = transport ?? new WinspoolRawPrinterTransport();
            _mediaBackend = mediaBackend ?? new WindowsDriverPrintBackend(_renderer, _expander);
            _control = control;
        }

        public string BackendName => "EPL2";

        public PrinterMediaInfo QueryPrinterMedia(string printerName) => _mediaBackend.QueryPrinterMedia(printerName);
        public PrinterStatusInfo QueryPrinterStatus(string printerName) => _mediaBackend.QueryPrinterStatus(printerName);

        public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (job == null) throw new ArgumentNullException(nameof(job));
            var info = _transport.QueryPrinterInfo(job.PrinterName);
            if (!info.IsAvailable)
            {
                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = false,
                    ErrorCode = LabelCraftErrorCode.PrinterInvalid,
                    ErrorMessage = "指定的 EPL2 打印机不存在或当前不可用。"
                });
            }

            var dpi = job.TargetDpi > 0 ? job.TargetDpi : 203;
            var gapDots = SkiaLabelRenderer.MmToDots(Math.Max(0, job.Template.Page.RowGapMm), dpi);
            var runs = PrintRowRunCompressor.Compress(job.Template, _expander, job.Rows);
            using var payloadStream = new MemoryStream();
            foreach (var run in runs)
            {
                ct.ThrowIfCancellationRequested();
                using var bmp = _renderer.RenderRow(job.Template, run.Row, job.Assets, new RenderOptions
                {
                    Dpi = dpi,
                    Mode = RenderMode.Print1bpp,
                    ApplyPageMargins = false
                });
                var cmd = Epl2CommandGenerator.GenerateBitmapJob(bmp, gapDots, run.RepeatCount, _control);
                payloadStream.Write(cmd, 0, cmd.Length);
            }

            var writeRes = _transport.SendRawBytes(job.PrinterName, job.Template.Name ?? "LabelCraft", payloadStream.ToArray(), ct);
            return Task.FromResult(new PrintSubmitResult
            {
                Submitted = writeRes.Succeeded,
                ErrorCode = writeRes.Succeeded ? LabelCraftErrorCode.None : LabelCraftErrorCode.SpoolerSubmitFailed,
                ErrorMessage = writeRes.Succeeded ? null : "EPL2 原始打印队列提交失败。"
            });
        }
    }

    /// <summary>
    /// Wave 3 (T2.30): Production IPrintBackend for CPCL thermal printers integrated with PrintPipeline.
    /// </summary>
    public sealed class CpclPrintBackend : IPrintBackend
    {
        private readonly ILabelRenderer _renderer;
        private readonly IBatchDataExpander _expander;
        private readonly IRawPrinterTransport _transport;
        private readonly IPrintBackend _mediaBackend;
        private readonly ThermalDeviceControlOptions? _control;

        public CpclPrintBackend(
            ILabelRenderer? renderer = null,
            IBatchDataExpander? expander = null,
            IRawPrinterTransport? transport = null,
            IPrintBackend? mediaBackend = null,
            ThermalDeviceControlOptions? control = null)
        {
            _renderer = renderer ?? new SkiaLabelRenderer();
            _expander = expander ?? new BatchDataExpander();
            _transport = transport ?? new WinspoolRawPrinterTransport();
            _mediaBackend = mediaBackend ?? new WindowsDriverPrintBackend(_renderer, _expander);
            _control = control;
        }

        public string BackendName => "CPCL";

        public PrinterMediaInfo QueryPrinterMedia(string printerName) => _mediaBackend.QueryPrinterMedia(printerName);
        public PrinterStatusInfo QueryPrinterStatus(string printerName) => _mediaBackend.QueryPrinterStatus(printerName);

        public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (job == null) throw new ArgumentNullException(nameof(job));
            var info = _transport.QueryPrinterInfo(job.PrinterName);
            if (!info.IsAvailable)
            {
                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = false,
                    ErrorCode = LabelCraftErrorCode.PrinterInvalid,
                    ErrorMessage = "指定的 CPCL 打印机不存在或当前不可用。"
                });
            }

            var dpi = job.TargetDpi > 0 ? job.TargetDpi : 203;
            var runs = PrintRowRunCompressor.Compress(job.Template, _expander, job.Rows);
            using var payloadStream = new MemoryStream();
            foreach (var run in runs)
            {
                ct.ThrowIfCancellationRequested();
                using var bmp = _renderer.RenderRow(job.Template, run.Row, job.Assets, new RenderOptions
                {
                    Dpi = dpi,
                    Mode = RenderMode.Print1bpp,
                    ApplyPageMargins = false
                });
                var cmd = CpclCommandGenerator.GenerateBitmapJob(bmp, dpi, run.RepeatCount, _control);
                payloadStream.Write(cmd, 0, cmd.Length);
            }

            var writeRes = _transport.SendRawBytes(job.PrinterName, job.Template.Name ?? "LabelCraft", payloadStream.ToArray(), ct);
            return Task.FromResult(new PrintSubmitResult
            {
                Submitted = writeRes.Succeeded,
                ErrorCode = writeRes.Succeeded ? LabelCraftErrorCode.None : LabelCraftErrorCode.SpoolerSubmitFailed,
                ErrorMessage = writeRes.Succeeded ? null : "CPCL 原始打印队列提交失败。"
            });
        }
    }
}
