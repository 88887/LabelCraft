using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using LabelCraft.Core.Batch;
using LabelCraft.Rendering;
using SkiaSharp;

namespace LabelCraft.Printing.Backends
{
    public sealed class TsplBitmapChunk
    {
        public bool IsEmpty { get; set; }
        public int OffsetX { get; set; }
        public int OffsetY { get; set; }
        public int WidthBytes { get; set; }
        public int HeightDots { get; set; }
        /// <summary>
        /// Raw TSPL2 1bpp binary bitmap payload: 0 = black (printed dot), 1 = white (blank dot).
        /// Trailing padding bits beyond image width are strictly filled with 1 (white).
        /// </summary>
        public byte[] RawBytes { get; set; } = Array.Empty<byte>();
    }

    /// <summary>
    /// Clean-room TSPL / TSPL2 command generator (compatible with TSC, Gprinter, HPRT, Xprinter).
    /// Emits ASCII headers + raw binary 1bpp BITMAP payloads (0 = black, 1 = white) + PRINT n,1 hardware copies.
    /// </summary>
    public sealed class TsplCommandGenerator : IPrinterCommandGenerator
    {
        private readonly IBatchDataExpander _expander;
        private readonly SkiaLabelRenderer _renderer;

        public TsplCommandGenerator(IBatchDataExpander? expander = null, SkiaLabelRenderer? renderer = null)
        {
            _expander = expander ?? new BatchDataExpander();
            _renderer = renderer ?? new SkiaLabelRenderer(_expander);
        }

        public string Language => "TSPL";

        public byte[] GenerateJob(PrintJobContext job, PrinterCapability capability)
        {
            if (job == null) throw new ArgumentNullException(nameof(job));
            if (capability == null) throw new ArgumentNullException(nameof(capability));

            var dpi = capability.Dpi > 0 ? capability.Dpi : job.TargetDpi;
            return GenerateFullFidelityJob(job, dpi, gapMmOverride: null);
        }

        public byte[] GenerateFullFidelityJob(PrintJobContext job, int dpi, double? gapMmOverride = null)
        {
            if (job == null) throw new ArgumentNullException(nameof(job));

            var effectiveDpi = dpi > 0 ? dpi : (job.TargetDpi > 0 ? job.TargetDpi : 203);
            var runs = PrintRowRunCompressor.Compress(job.Template, _expander, job.Rows);
            if (runs.Count == 0)
            {
                return Array.Empty<byte>();
            }

            // Thermal RAW TSPL uses effective label grid dimensions (backing liner margins are for driver paper matching & preview only).
            var effectiveDims = Core.Models.PageLayoutGeometry.GetEffectiveDimensionsMm(job.Template.Page);
            var widthMm = effectiveDims.GridWidthMm;
            var heightMm = effectiveDims.GridHeightMm;
            // For single-row roll media, positive RowGapMm represents inter-label feed gap.
            // For multi-row sheet layouts (Rows > 1), RowGapMm is intra-page vertical spacing already included in TotalColumnHeightMm;
            // inter-page gap is NOT inferred from RowGapMm.
            // Align with Zebra ZPL (which preserves printer's calibrated media sensor instead of forcing continuous mode):
            // only emit GAP when explicitly specified via gapMmOverride (including 0 for explicit continuous media) or single-row RowGapMm > 0.
            double? effectiveGapMm = gapMmOverride.HasValue && gapMmOverride.Value >= 0.0
                ? gapMmOverride.Value
                : (job.Template.Page.Rows <= 1 && job.Template.Page.RowGapMm > 0.0 ? job.Template.Page.RowGapMm : (double?)null);

            var renderOptions = new RenderOptions
            {
                Dpi = effectiveDpi,
                Mode = RenderMode.Print1bpp,
                ApplyPageMargins = false,
                ThrowOnMissingFont = false,
                ThrowOnTextOverflow = false,
                ThrowOnLowBarcodeClarity = false,
                ThrowOnBarcodeDataInvalid = false
            };

            using (var ms = new MemoryStream(runs.Count * 8192))
            {
                WriteAsciiLine(ms, string.Format(
                    CultureInfo.InvariantCulture,
                    "SIZE {0:0.##} mm, {1:0.##} mm",
                    widthMm,
                    heightMm));

                if (effectiveGapMm.HasValue)
                {
                    WriteAsciiLine(ms, string.Format(
                        CultureInfo.InvariantCulture,
                        "GAP {0:0.##} mm, 0 mm",
                        effectiveGapMm.Value));
                }

                WriteAsciiLine(ms, "DIRECTION 1,0");
                WriteAsciiLine(ms, "REFERENCE 0,0");
                WriteAsciiLine(ms, "SET TEAR ON");

                for (var r = 0; r < runs.Count; r++)
                {
                    var run = runs[r];
                    WriteAsciiLine(ms, "CLS");

                    using (var rowBitmap = _renderer.RenderRow(job.Template, run.Row, job.Assets, renderOptions))
                    {
                        var chunk = Encode1BppBitmap(rowBitmap, trimWhiteMargins: true);
                        if (!chunk.IsEmpty && chunk.RawBytes.Length > 0)
                        {
                            // TSPL2: BITMAP X,Y,width_bytes,height_dots,mode,raw_binary_data
                            // mode 0 = OVERWRITE
                            var header = string.Format(
                                CultureInfo.InvariantCulture,
                                "BITMAP {0},{1},{2},{3},0,",
                                chunk.OffsetX,
                                chunk.OffsetY,
                                chunk.WidthBytes,
                                chunk.HeightDots);
                            var headerBytes = Encoding.ASCII.GetBytes(header);
                            ms.Write(headerBytes, 0, headerBytes.Length);
                            ms.Write(chunk.RawBytes, 0, chunk.RawBytes.Length);
                            ms.WriteByte((byte)'\r');
                            ms.WriteByte((byte)'\n');
                        }
                    }

                    WriteAsciiLine(ms, string.Format(
                        CultureInfo.InvariantCulture,
                        "PRINT {0},1",
                        run.RepeatCount));
                }

                return ms.ToArray();
            }
        }

        /// <summary>
        /// Encodes an SKBitmap into tight-cropped TSPL2 1bpp binary bytes where 0 = black (printed) and 1 = white (blank).
        /// Non-multiple-of-8 trailing bits are strictly filled with 1 (white).
        /// </summary>
        public static TsplBitmapChunk Encode1BppBitmap(SKBitmap bitmap, bool trimWhiteMargins = true)
        {
            if (bitmap == null) throw new ArgumentNullException(nameof(bitmap));

            var width = bitmap.Width;
            var height = bitmap.Height;
            if (width <= 0 || height <= 0)
            {
                return new TsplBitmapChunk { IsEmpty = true };
            }

            var fullBytesPerRow = (width + 7) / 8;
            var packed = PackToTspl1BppBytes(bitmap, fullBytesPerRow);

            var minY = 0;
            var maxY = height - 1;
            var minByteX = 0;
            var maxByteX = fullBytesPerRow - 1;

            if (trimWhiteMargins)
            {
                minY = height;
                maxY = -1;
                minByteX = fullBytesPerRow;
                maxByteX = -1;

                for (var y = 0; y < height; y++)
                {
                    var rowOffset = y * fullBytesPerRow;
                    for (var bx = 0; bx < fullBytesPerRow; bx++)
                    {
                        // In TSPL2 polarity, 0xFF is all-white; any byte != 0xFF contains at least one black dot (0 bit)
                        if (packed[rowOffset + bx] != 0xFF)
                        {
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                            if (bx < minByteX) minByteX = bx;
                            if (bx > maxByteX) maxByteX = bx;
                        }
                    }
                }

                if (maxY < minY || maxByteX < minByteX)
                {
                    return new TsplBitmapChunk { IsEmpty = true };
                }
            }

            var cropHeight = maxY - minY + 1;
            var cropWidthBytes = maxByteX - minByteX + 1;
            var cropped = new byte[cropWidthBytes * cropHeight];

            for (var y = 0; y < cropHeight; y++)
            {
                var srcOffset = (minY + y) * fullBytesPerRow + minByteX;
                Buffer.BlockCopy(packed, srcOffset, cropped, y * cropWidthBytes, cropWidthBytes);
            }

            return new TsplBitmapChunk
            {
                IsEmpty = false,
                OffsetX = minByteX * 8,
                OffsetY = minY,
                WidthBytes = cropWidthBytes,
                HeightDots = cropHeight,
                RawBytes = cropped
            };
        }

        private static byte[] PackToTspl1BppBytes(SKBitmap bitmap, int bytesPerRow)
        {
            var width = bitmap.Width;
            var height = bitmap.Height;
            var packed = new byte[bytesPerRow * height];

            // Initialize all bits to 1 (white) so trailing padding bits beyond width are guaranteed white!
            for (var i = 0; i < packed.Length; i++)
            {
                packed[i] = 0xFF;
            }

            if (bitmap.ColorType == SKColorType.Bgra8888)
            {
                var basePtr = bitmap.GetPixels();
                if (basePtr != IntPtr.Zero)
                {
                    var srcRowBytes = bitmap.RowBytes;
                    var srcRowBuffer = new byte[srcRowBytes];
                    for (var y = 0; y < height; y++)
                    {
                        var rowPtr = IntPtr.Add(basePtr, y * srcRowBytes);
                        Marshal.Copy(rowPtr, srcRowBuffer, 0, srcRowBytes);
                        var dstRowOffset = y * bytesPerRow;

                        for (var x = 0; x < width; x++)
                        {
                            var idx = x << 2;
                            var b = srcRowBuffer[idx];
                            var g = srcRowBuffer[idx + 1];
                            var r = srcRowBuffer[idx + 2];
                            var lum = (r * 299 + g * 587 + b * 114) / 1000;
                            if (lum < 128)
                            {
                                // TSPL2 polarity: clear bit to 0 for black dot
                                packed[dstRowOffset + (x >> 3)] &= (byte)~(0x80 >> (x & 7));
                            }
                        }
                    }
                    return packed;
                }
            }

            var pixels = bitmap.Pixels;
            for (var y = 0; y < height; y++)
            {
                var srcRow = y * width;
                var dstRowOffset = y * bytesPerRow;
                for (var x = 0; x < width; x++)
                {
                    var c = pixels[srcRow + x];
                    var lum = (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000;
                    if (lum < 128)
                    {
                        packed[dstRowOffset + (x >> 3)] &= (byte)~(0x80 >> (x & 7));
                    }
                }
            }

            return packed;
        }

        private static void WriteAsciiLine(Stream stream, string line)
        {
            var bytes = Encoding.ASCII.GetBytes(line + "\r\n");
            stream.Write(bytes, 0, bytes.Length);
        }
    }
}
