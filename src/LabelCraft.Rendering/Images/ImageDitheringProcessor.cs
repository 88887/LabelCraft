using System;
using SkiaSharp;

namespace LabelCraft.Rendering.Images
{
    /// <summary>
    /// Wave 3 (T2.30): 1bpp halftone / dithering mode for thermal image printing.
    /// </summary>
    public enum ImageDitheringMode
    {
        Threshold = 0,
        FloydSteinberg = 1,
        OrderedBayer4x4 = 2
    }

    public sealed class ImageProcessingOptions
    {
        public ImageDitheringMode DitheringMode { get; set; } = ImageDitheringMode.FloydSteinberg;
        public int Threshold { get; set; } = 128;
        public int Brightness { get; set; } = 0;
        public int Contrast { get; set; } = 0;
        public bool Invert { get; set; }
    }

    /// <summary>
    /// Wave 3 (T2.30): Pure 1bpp monochrome image processor supporting Threshold, Floyd-Steinberg error diffusion,
    /// Ordered Bayer 4x4 halftone, brightness/contrast adjustment, and inversion for thermal printers.
    /// </summary>
    public static class ImageDitheringProcessor
    {
        private static readonly int[,] Bayer4x4 =
        {
            {  0,  8,  2, 10 },
            { 12,  4, 14,  6 },
            {  3, 11,  1,  9 },
            { 15,  7, 13,  5 }
        };

        public static SKBitmap ConvertTo1Bpp(SKBitmap source, ImageProcessingOptions? options = null)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var opts = options ?? new ImageProcessingOptions();
            var threshold = Math.Max(1, Math.Min(254, opts.Threshold));
            var brightness = Math.Max(-100, Math.Min(100, opts.Brightness));
            var contrast = Math.Max(-100, Math.Min(100, opts.Contrast));
            var contrastFactor = (259.0 * (contrast + 255.0)) / (255.0 * (259.0 - contrast));

            var w = source.Width;
            var h = source.Height;
            var gray = new double[h, w];

            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var px = source.GetPixel(x, y);
                    // Composite alpha over white background (thermal label stock is white)
                    var alpha = px.Alpha / 255.0;
                    var r = px.Red * alpha + 255.0 * (1.0 - alpha);
                    var g = px.Green * alpha + 255.0 * (1.0 - alpha);
                    var b = px.Blue * alpha + 255.0 * (1.0 - alpha);

                    var lum = 0.299 * r + 0.587 * g + 0.114 * b;
                    lum = contrastFactor * (lum - 128.0) + 128.0 + brightness * 2.55;
                    if (opts.Invert) lum = 255.0 - lum;
                    gray[y, x] = Math.Max(0.0, Math.Min(255.0, lum));
                }
            }

            var output = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);

            if (opts.DitheringMode == ImageDitheringMode.FloydSteinberg)
            {
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        var oldVal = gray[y, x];
                        var newVal = oldVal < threshold ? 0.0 : 255.0;
                        var err = oldVal - newVal;
                        output.SetPixel(x, y, newVal == 0.0 ? SKColors.Black : SKColors.White);

                        if (x + 1 < w) gray[y, x + 1] += err * 7.0 / 16.0;
                        if (y + 1 < h)
                        {
                            if (x > 0) gray[y + 1, x - 1] += err * 3.0 / 16.0;
                            gray[y + 1, x] += err * 5.0 / 16.0;
                            if (x + 1 < w) gray[y + 1, x + 1] += err * 1.0 / 16.0;
                        }
                    }
                }
            }
            else if (opts.DitheringMode == ImageDitheringMode.OrderedBayer4x4)
            {
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        var bayerThreshold = ((Bayer4x4[y & 3, x & 3] + 0.5) / 16.0) * 255.0;
                        // Blend user threshold shift around 128
                        var effThreshold = Math.Max(1.0, Math.Min(254.0, bayerThreshold + (threshold - 128)));
                        output.SetPixel(x, y, gray[y, x] < effThreshold ? SKColors.Black : SKColors.White);
                    }
                }
            }
            else
            {
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        output.SetPixel(x, y, gray[y, x] < threshold ? SKColors.Black : SKColors.White);
                    }
                }
            }

            return output;
        }

        /// <summary>
        /// Packs a monochrome SKBitmap into true 1-bit-per-pixel packed row bytes (MSB first).
        /// When blackIsOne is true (CPCL/ZPL), black pixel = bit 1; when false (EPL2/TSPL), black pixel = bit 0.
        /// </summary>
        public static byte[] PackTo1BppBytes(SKBitmap bitmap, bool blackIsOne, out int bytesPerRow)
        {
            if (bitmap == null) throw new ArgumentNullException(nameof(bitmap));
            var w = bitmap.Width;
            var h = bitmap.Height;
            bytesPerRow = (w + 7) / 8;
            var packed = new byte[bytesPerRow * h];
            if (!blackIsOne)
            {
                for (var i = 0; i < packed.Length; i++) packed[i] = 0xFF;
            }

            for (var y = 0; y < h; y++)
            {
                var rowOffset = y * bytesPerRow;
                for (var x = 0; x < w; x++)
                {
                    var px = bitmap.GetPixel(x, y);
                    var isBlack = px.Red < 128 && px.Green < 128 && px.Blue < 128;
                    if (isBlack)
                    {
                        var mask = (byte)(0x80 >> (x & 7));
                        if (blackIsOne)
                            packed[rowOffset + (x >> 3)] |= mask;
                        else
                            packed[rowOffset + (x >> 3)] &= (byte)~mask;
                    }
                }
            }

            return packed;
        }
    }
}
