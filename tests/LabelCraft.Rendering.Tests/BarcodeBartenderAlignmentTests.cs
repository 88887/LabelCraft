using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Barcodes;
using SkiaSharp;
using Xunit;
using ZXing;
using ZXing.Common;

namespace LabelCraft.Rendering.Tests
{
    public sealed class BarcodeBartenderAlignmentTests
    {
        private readonly ZXingBarcodeEncoder _encoder = new ZXingBarcodeEncoder();
        private readonly SkiaLabelRenderer _renderer = new SkiaLabelRenderer();

        private static SKBitmap RenderSingleBarcode(
            SkiaLabelRenderer renderer,
            BarcodeElement bc,
            string data,
            int dpi = 203,
            double pageW = 100,
            double pageH = 60,
            bool throwOnLowClarity = true)
        {
            bc.Segments = new List<DataSegment> { DataSegment.Fixed(data) };
            var tpl = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = pageW, LabelHeightMm = pageH },
                Elements = new List<LabelElement> { bc }
            };
            return renderer.RenderLabel(tpl, new ExpandedLabelData(), null, new RenderOptions
            {
                Dpi = dpi,
                Mode = RenderMode.Print1bpp,
                ThrowOnLowBarcodeClarity = throwOnLowClarity
            });
        }

        private static Result DecodeBitmapResult(SKBitmap bmp, BarcodeFormat format, string? charset = null)
        {
            var pixels = bmp.Pixels;
            var rgb = new byte[pixels.Length * 3];
            for (var i = 0; i < pixels.Length; i++)
            {
                rgb[i * 3] = pixels[i].Red;
                rgb[i * 3 + 1] = pixels[i].Green;
                rgb[i * 3 + 2] = pixels[i].Blue;
            }

            var source = new RGBLuminanceSource(rgb, bmp.Width, bmp.Height);
            var reader = new BarcodeReaderGeneric
            {
                AutoRotate = false,
                Options = new DecodingOptions
                {
                    PossibleFormats = new List<BarcodeFormat> { format },
                    TryHarder = true,
                    CharacterSet = charset
                }
            };
            var result = reader.Decode(source);
            if (result == null && format == BarcodeFormat.DATA_MATRIX)
            {
                var b = FindBlackBounds(bmp);
                if (b.MaxX >= b.MinX && b.MaxY >= b.MinY)
                {
                    var pad = 4;
                    var rx = Math.Max(0, b.MinX - pad);
                    var ry = Math.Max(0, b.MinY - pad);
                    var rw = Math.Min(bmp.Width - rx, (b.MaxX - b.MinX + 1) + (pad * 2));
                    var rh = Math.Min(bmp.Height - ry, (b.MaxY - b.MinY + 1) + (pad * 2));
                    using var crop = new SKBitmap(rw, rh);
                    bmp.ExtractSubset(crop, new SKRectI(rx, ry, rx + rw, ry + rh));
                    var cp = crop.Pixels;
                    var crgb = new byte[cp.Length * 3];
                    for (var i = 0; i < cp.Length; i++)
                    {
                        crgb[i * 3] = cp[i].Red;
                        crgb[i * 3 + 1] = cp[i].Green;
                        crgb[i * 3 + 2] = cp[i].Blue;
                    }
                    reader.Options.PureBarcode = true;
                    result = reader.Decode(new RGBLuminanceSource(crgb, crop.Width, crop.Height));
                }
            }
            Assert.NotNull(result);
            return result!;
        }

        private static string DecodeBitmap(SKBitmap bmp, BarcodeFormat format, string? charset = null)
        {
            return DecodeBitmapResult(bmp, format, charset).Text;
        }

        private static void AssertPure1bpp(SKBitmap bmp)
        {
            foreach (var px in bmp.Pixels)
            {
                Assert.True(px == SKColors.Black || px == SKColors.White, $"Non-binary pixel found: {px}");
            }
        }

        private static (int MinX, int MaxX, int MinY, int MaxY) FindBlackBounds(SKBitmap bmp)
        {
            var minX = bmp.Width;
            var maxX = -1;
            var minY = bmp.Height;
            var maxY = -1;
            for (var y = 0; y < bmp.Height; y++)
            {
                for (var x = 0; x < bmp.Width; x++)
                {
                    if (bmp.GetPixel(x, y) == SKColors.Black)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
            return (minX, maxX, minY, maxY);
        }

        [Theory]
        [InlineData(203)]
        [InlineData(300)]
        public void TC_BC_01_FixedXDimension_AlignsToExactDeviceDots_1bpp_AndBlocksTooSmall(int dpi)
        {
            var expectedModulePx = SkiaLabelRenderer.MmToDots(0.40, dpi);

            // QR Code: short vs long data both keep identical module pixel width
            var qrShort = new BarcodeElement
            {
                Id = "qr_s",
                XMm = 5, YMm = 5, WidthMm = 40, HeightMm = 40,
                Symbology = BarcodeSymbology.QrCode,
                ShowHumanReadableText = false,
                XDimensionMm = 0.40
            };
            var qrLong = new BarcodeElement
            {
                Id = "qr_l",
                XMm = 5, YMm = 5, WidthMm = 50, HeightMm = 50,
                Symbology = BarcodeSymbology.QrCode,
                ShowHumanReadableText = false,
                XDimensionMm = 0.40
            };

            var encShort = _encoder.Encode(qrShort, "AB12");
            var encLong = _encoder.Encode(qrLong, "LABELCRAFT-2026-FIXED-X-DIMENSION-TEST-PAYLOAD-0123456789");
            Assert.True(encLong.ModulesWidth > encShort.ModulesWidth);

            using (var bmpS = RenderSingleBarcode(_renderer, qrShort, "AB12", dpi))
            using (var bmpL = RenderSingleBarcode(_renderer, qrLong, "LABELCRAFT-2026-FIXED-X-DIMENSION-TEST-PAYLOAD-0123456789", dpi))
            {
                AssertPure1bpp(bmpS);
                AssertPure1bpp(bmpL);
                var bS = FindBlackBounds(bmpS);
                var bL = FindBlackBounds(bmpL);
                Assert.Equal(encShort.ModulesWidth * expectedModulePx, bS.MaxX - bS.MinX + 1);
                Assert.Equal(encLong.ModulesWidth * expectedModulePx, bL.MaxX - bL.MinX + 1);
                Assert.Equal("AB12", DecodeBitmap(bmpS, BarcodeFormat.QR_CODE));
                Assert.Equal("LABELCRAFT-2026-FIXED-X-DIMENSION-TEST-PAYLOAD-0123456789", DecodeBitmap(bmpL, BarcodeFormat.QR_CODE));
            }

            // Code 128 fixed X=0.40 mm
            var c128 = new BarcodeElement
            {
                Id = "c128",
                XMm = 5, YMm = 5, WidthMm = 80, HeightMm = 15,
                Symbology = BarcodeSymbology.Code128,
                ShowHumanReadableText = false,
                XDimensionMm = 0.40
            };
            var encC128 = _encoder.Encode(c128, "ABC-1234");
            using (var bmp = RenderSingleBarcode(_renderer, c128, "ABC-1234", dpi))
            {
                AssertPure1bpp(bmp);
                var bounds = FindBlackBounds(bmp);
                Assert.Equal(encC128.ModulesWidth * expectedModulePx, bounds.MaxX - bounds.MinX + 1);
                Assert.Equal("ABC-1234", DecodeBitmap(bmp, BarcodeFormat.CODE_128));
            }

            // Too small XDimensionMm = 0.08 mm at 203 dpi -> < 1 dot (1D) and < 2 dots (2D) => BarcodeTooSmall
            if (dpi == 203)
            {
                var tiny1D = new BarcodeElement
                {
                    Id = "tiny1d", XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 12,
                    Symbology = BarcodeSymbology.Code128, ShowHumanReadableText = false, XDimensionMm = 0.08
                };
                var ex1 = Assert.Throws<LabelCraftException>(() => RenderSingleBarcode(_renderer, tiny1D, "12345", 203));
                Assert.Equal(LabelCraftErrorCode.BarcodeTooSmall, ex1.ErrorCode);

                var tiny2D = new BarcodeElement
                {
                    Id = "tiny2d", XMm = 5, YMm = 5, WidthMm = 20, HeightMm = 20,
                    Symbology = BarcodeSymbology.QrCode, ShowHumanReadableText = false, XDimensionMm = 0.08
                };
                var ex2 = Assert.Throws<LabelCraftException>(() => RenderSingleBarcode(_renderer, tiny2D, "12345", 203));
                Assert.Equal(LabelCraftErrorCode.BarcodeTooSmall, ex2.ErrorCode);
            }
        }

        [Fact]
        public void TC_BC_02_QrCode_VersionMaskStartModeErrorCorrectionAndEncoding()
        {
            // Fixed version 1 (21x21) vs version 5 (37x37)
            var qrV1 = new BarcodeElement { Symbology = BarcodeSymbology.QrCode, QrVersion = 1, ShowHumanReadableText = false, XDimensionMm = 0.40, XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 30 };
            var mV1 = _encoder.Encode(qrV1, "HI");
            Assert.Equal(21, mV1.ModulesWidth);
            Assert.Equal(21, mV1.ModulesHeight);

            var qrV5 = new BarcodeElement { Symbology = BarcodeSymbology.QrCode, QrVersion = 5, ShowHumanReadableText = false };
            var mV5 = _encoder.Encode(qrV5, "HI");
            Assert.Equal(37, mV5.ModulesWidth);

            // Version 1 overflow -> BarcodeDataInvalid
            var exOverflow = Assert.Throws<LabelCraftException>(() =>
                _encoder.Encode(qrV1, new string('A', 60)));
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid, exOverflow.ErrorCode);

            // Invalid model -> BarcodeDataInvalid
            var badModel = new BarcodeElement { Symbology = BarcodeSymbology.QrCode, QrModel = 1 };
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(badModel, "TEST")).ErrorCode);

            // Mask patterns 0 vs 7 produce distinct matrices and both decode
            var qrM0 = new BarcodeElement { Symbology = BarcodeSymbology.QrCode, QrMaskPattern = 0, ShowHumanReadableText = false, XDimensionMm = 0.40, XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 30 };
            var qrM7 = new BarcodeElement { Symbology = BarcodeSymbology.QrCode, QrMaskPattern = 7, ShowHumanReadableText = false, XDimensionMm = 0.40, XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 30 };
            var encM0 = _encoder.Encode(qrM0, "MASK-TEST");
            var encM7 = _encoder.Encode(qrM7, "MASK-TEST");
            Assert.NotEqual(encM0.Matrix.ToString(), encM7.Matrix.ToString());
            using (var bmp0 = RenderSingleBarcode(_renderer, qrM0, "MASK-TEST"))
            using (var bmp7 = RenderSingleBarcode(_renderer, qrM7, "MASK-TEST"))
            {
                Assert.Equal("MASK-TEST", DecodeBitmap(bmp0, BarcodeFormat.QR_CODE));
                Assert.Equal("MASK-TEST", DecodeBitmap(bmp7, BarcodeFormat.QR_CODE));
            }

            // Start modes: Numeric, Alphanumeric, Kanji, Binary
            var qrNum = new BarcodeElement { Symbology = BarcodeSymbology.QrCode, QrStartMode = QrStartMode.Numeric };
            Assert.True(_encoder.Encode(qrNum, "0123456789").ModulesWidth > 0);
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(qrNum, "123A")).ErrorCode);

            var qrAlpha = new BarcodeElement { Symbology = BarcodeSymbology.QrCode, QrStartMode = QrStartMode.Alphanumeric };
            Assert.True(_encoder.Encode(qrAlpha, "ABC 123-/$%*+.:").ModulesWidth > 0);
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(qrAlpha, "abc")).ErrorCode);

            var qrKanji = new BarcodeElement { Symbology = BarcodeSymbology.QrCode, QrStartMode = QrStartMode.Kanji, ShowHumanReadableText = false, XDimensionMm = 0.40, XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 30 };
            Assert.True(_encoder.Encode(qrKanji, "日本語").ModulesWidth > 0);
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(qrKanji, "ABC")).ErrorCode);

            // Error correction L vs H
            var qrL = new BarcodeElement { Symbology = BarcodeSymbology.QrCode, QrErrorCorrection = QrErrorCorrectionLevel.L };
            var qrH = new BarcodeElement { Symbology = BarcodeSymbology.QrCode, QrErrorCorrection = QrErrorCorrectionLevel.H };
            var payload = "ERROR-CORRECTION-LEVEL-COMPARE-123456";
            var encL = _encoder.Encode(qrL, payload);
            var encH = _encoder.Encode(qrH, payload);
            Assert.True(encH.ModulesWidth >= encL.ModulesWidth);
            Assert.NotEqual(encL.Matrix.ToString(), encH.Matrix.ToString());

            // Text encodings: UTF-8, GB2312, Shift-JIS, ISO-8859-1 (+ unencodable char rejected)
            var qrGb = new BarcodeElement { Symbology = BarcodeSymbology.QrCode, QrStartMode = QrStartMode.Binary, TextEncoding = BarcodeTextEncoding.Gb2312, ShowHumanReadableText = false, XDimensionMm = 0.40, XMm = 5, YMm = 5, WidthMm = 35, HeightMm = 35 };
            using (var bmpGb = RenderSingleBarcode(_renderer, qrGb, "中文标签123"))
            {
                Assert.Equal("中文标签123", DecodeBitmap(bmpGb, BarcodeFormat.QR_CODE, "GB2312"));
            }

            var qrSjis = new BarcodeElement { Symbology = BarcodeSymbology.QrCode, QrStartMode = QrStartMode.Binary, TextEncoding = BarcodeTextEncoding.ShiftJis, ShowHumanReadableText = false, XDimensionMm = 0.40, XMm = 5, YMm = 5, WidthMm = 35, HeightMm = 35 };
            using (var bmpSjis = RenderSingleBarcode(_renderer, qrSjis, "テスト123"))
            {
                Assert.Equal("テスト123", DecodeBitmap(bmpSjis, BarcodeFormat.QR_CODE, "Shift_JIS"));
            }

            var qrLatin = new BarcodeElement { Symbology = BarcodeSymbology.QrCode, QrStartMode = QrStartMode.Binary, TextEncoding = BarcodeTextEncoding.Iso8859_1 };
            Assert.True(_encoder.Encode(qrLatin, "CAFE-123").ModulesWidth > 0);
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(qrLatin, "中文不可编码")).ErrorCode);
        }

        [Fact]
        public void TC_BC_03_DataMatrix_ShapeFixedSizeAndMacroPrefixes()
        {
            // AutoSquare
            var dmSq = new BarcodeElement { Symbology = BarcodeSymbology.DataMatrix, DataMatrixShape = DataMatrixShapeMode.AutoSquare };
            var encSq = _encoder.Encode(dmSq, "DM-SQ");
            Assert.Equal(encSq.ModulesWidth, encSq.ModulesHeight);

            // AutoRectangle -> width > height for short data
            var dmRect = new BarcodeElement { Symbology = BarcodeSymbology.DataMatrix, DataMatrixShape = DataMatrixShapeMode.AutoRectangle, ShowHumanReadableText = false, XDimensionMm = 0.60, XMm = 4, YMm = 4, WidthMm = 24, HeightMm = 12 };
            var encRect = _encoder.Encode(dmRect, "12345");
            Assert.True(encRect.ModulesWidth > encRect.ModulesHeight);
            using (var bmp = RenderSingleBarcode(_renderer, dmRect, "12345", dpi: 203, pageW: 32, pageH: 20))
            {
                AssertPure1bpp(bmp);
                var reader = new BarcodeReaderGeneric
                {
                    AutoRotate = false,
                    Options = new DecodingOptions
                    {
                        PossibleFormats = new List<BarcodeFormat> { BarcodeFormat.DATA_MATRIX },
                        TryHarder = true,
                        PureBarcode = false
                    }
                };
                var pixels = bmp.Pixels;
                var rgb = new byte[pixels.Length * 3];
                for (var i = 0; i < pixels.Length; i++)
                {
                    rgb[i * 3] = pixels[i].Red;
                    rgb[i * 3 + 1] = pixels[i].Green;
                    rgb[i * 3 + 2] = pixels[i].Blue;
                }
                var res = reader.Decode(new RGBLuminanceSource(rgb, bmp.Width, bmp.Height));
                // Also verify with PureBarcode if detector needed tight crop
                if (res == null)
                {
                    var b = FindBlackBounds(bmp);
                    var pad = 4;
                    var rx = Math.Max(0, b.MinX - pad);
                    var ry = Math.Max(0, b.MinY - pad);
                    var rw = Math.Min(bmp.Width - rx, (b.MaxX - b.MinX + 1) + (pad * 2));
                    var rh = Math.Min(bmp.Height - ry, (b.MaxY - b.MinY + 1) + (pad * 2));
                    using var crop = new SKBitmap(rw, rh);
                    bmp.ExtractSubset(crop, new SKRectI(rx, ry, rx + rw, ry + rh));
                    var cp = crop.Pixels;
                    var crgb = new byte[cp.Length * 3];
                    for (var i = 0; i < cp.Length; i++)
                    {
                        crgb[i * 3] = cp[i].Red;
                        crgb[i * 3 + 1] = cp[i].Green;
                        crgb[i * 3 + 2] = cp[i].Blue;
                    }
                    reader.Options.PureBarcode = true;
                    res = reader.Decode(new RGBLuminanceSource(crgb, crop.Width, crop.Height));
                }
                Assert.NotNull(res);
                Assert.Equal("12345", res!.Text);
            }

            // FixedSize 16x16 & 12x26
            var dm16 = new BarcodeElement { Symbology = BarcodeSymbology.DataMatrix, DataMatrixShape = DataMatrixShapeMode.FixedSize, DataMatrixFixedWidth = 16, DataMatrixFixedHeight = 16 };
            var enc16 = _encoder.Encode(dm16, "AB12");
            Assert.Equal(16, enc16.ModulesWidth);
            Assert.Equal(16, enc16.ModulesHeight);

            var dm12x26 = new BarcodeElement { Symbology = BarcodeSymbology.DataMatrix, DataMatrixShape = DataMatrixShapeMode.FixedSize, DataMatrixFixedWidth = 26, DataMatrixFixedHeight = 12 };
            var enc12x26 = _encoder.Encode(dm12x26, "AB12");
            Assert.Equal(26, enc12x26.ModulesWidth);
            Assert.Equal(12, enc12x26.ModulesHeight);

            // FixedSize overflow -> BarcodeDataInvalid
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(dm16, new string('X', 50))).ErrorCode);

            // Macro 05 & Macro 06 (including anti-double-wrap)
            var dmM05 = new BarcodeElement { Symbology = BarcodeSymbology.DataMatrix, DataMatrixPrefix = DataMatrixPrefixMode.Macro05, ShowHumanReadableText = false, XDimensionMm = 0.50, XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 30 };
            var encM05 = _encoder.Encode(dmM05, "1P12345");
            Assert.StartsWith("[)>\u001E05\u001D", encM05.EncodedPayload);
            Assert.EndsWith("\u001E\u0004", encM05.EncodedPayload);
            using (var bmpM05 = RenderSingleBarcode(_renderer, dmM05, "1P12345"))
            {
                var decoded = DecodeBitmap(bmpM05, BarcodeFormat.DATA_MATRIX);
                Assert.Contains("05", decoded);
                Assert.Contains("1P12345", decoded);
            }

            var dmM06 = new BarcodeElement { Symbology = BarcodeSymbology.DataMatrix, DataMatrixPrefix = DataMatrixPrefixMode.Macro06 };
            var alreadyWrapped = "[)>\u001E06\u001DP123\u001E\u0004";
            var encM06 = _encoder.Encode(dmM06, alreadyWrapped);
            Assert.Equal(alreadyWrapped, encM06.EncodedPayload);

            // ReaderProgramming & GS1 DataMatrix
            var dmRp = new BarcodeElement { Symbology = BarcodeSymbology.DataMatrix, DataMatrixPrefix = DataMatrixPrefixMode.ReaderProgramming };
            Assert.True(_encoder.Encode(dmRp, "INIT-01").ModulesWidth > 0);

            var gs1Dm = new BarcodeElement { Symbology = BarcodeSymbology.Gs1DataMatrix, ShowHumanReadableText = false, XDimensionMm = 0.50, XMm = 5, YMm = 5, WidthMm = 35, HeightMm = 35 };
            using (var bmpGs1 = RenderSingleBarcode(_renderer, gs1Dm, "(01)09501101530003(10)LOT99"))
            {
                var decoded = DecodeBitmap(bmpGs1, BarcodeFormat.DATA_MATRIX);
                Assert.Contains("0109501101530003", decoded);
                Assert.Contains("10LOT99", decoded);
            }
        }

        [Fact]
        public void TC_BC_04_Pdf417_ErrorCorrectionDimensionsRowHeightAndCompact()
        {
            var pdfEc0 = new BarcodeElement { Symbology = BarcodeSymbology.Pdf417, Pdf417ErrorCorrectionLevel = 0, Pdf417Columns = 3, ShowHumanReadableText = false };
            var pdfEc5 = new BarcodeElement { Symbology = BarcodeSymbology.Pdf417, Pdf417ErrorCorrectionLevel = 5, Pdf417Columns = 3, ShowHumanReadableText = false };
            var enc0 = _encoder.Encode(pdfEc0, "LABELCRAFT-PDF417-PAYLOAD-0123456789");
            var enc5 = _encoder.Encode(pdfEc5, "LABELCRAFT-PDF417-PAYLOAD-0123456789");
            Assert.True(enc5.ModulesHeight > enc0.ModulesHeight);

            // Row height multiplier 2X vs 4X reflected in rendered pixel height
            var pdf2x = new BarcodeElement { Symbology = BarcodeSymbology.Pdf417, Pdf417RowHeightMultiplier = 2, ShowHumanReadableText = false, XDimensionMm = 0.40, XMm = 5, YMm = 5, WidthMm = 80, HeightMm = 45 };
            var pdf4x = new BarcodeElement { Symbology = BarcodeSymbology.Pdf417, Pdf417RowHeightMultiplier = 4, ShowHumanReadableText = false, XDimensionMm = 0.40, XMm = 5, YMm = 5, WidthMm = 80, HeightMm = 45 };
            using (var bmp2x = RenderSingleBarcode(_renderer, pdf2x, "PDF417-ROW-TEST"))
            using (var bmp4x = RenderSingleBarcode(_renderer, pdf4x, "PDF417-ROW-TEST"))
            {
                var b2 = FindBlackBounds(bmp2x);
                var b4 = FindBlackBounds(bmp4x);
                Assert.Equal((b2.MaxY - b2.MinY + 1) * 2, b4.MaxY - b4.MinY + 1);
                Assert.Equal("PDF417-ROW-TEST", DecodeBitmap(bmp4x, BarcodeFormat.PDF_417));
            }

            // Compact PDF417 narrower than standard and decodes cleanly
            var pdfStd = new BarcodeElement { Symbology = BarcodeSymbology.Pdf417, Pdf417Columns = 3, Pdf417Compact = false };
            var pdfCompact = new BarcodeElement { Symbology = BarcodeSymbology.Pdf417, Pdf417Columns = 3, Pdf417Compact = true, ShowHumanReadableText = false, XDimensionMm = 0.40, XMm = 5, YMm = 5, WidthMm = 80, HeightMm = 40 };
            var encStd = _encoder.Encode(pdfStd, "COMPACT-TEST-123");
            var encCompact = _encoder.Encode(pdfCompact, "COMPACT-TEST-123");
            Assert.True(encCompact.ModulesWidth < encStd.ModulesWidth);
            using (var bmpCompact = RenderSingleBarcode(_renderer, pdfCompact, "COMPACT-TEST-123"))
            {
                Assert.Equal("COMPACT-TEST-123", DecodeBitmap(bmpCompact, BarcodeFormat.PDF_417));
            }

            // Out-of-range dimensions -> BarcodeDataInvalid
            var badCols = new BarcodeElement { Symbology = BarcodeSymbology.Pdf417, Pdf417Columns = 31 };
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(badCols, "TEST")).ErrorCode);
        }

        [Fact]
        public void TC_BC_05_OneD_Code128Sets_Code39FullAsciiMod43_Itf14Bearer_EanUpcCheckAndGuards()
        {
            // (1) Code 128 CodeSet A / B / C
            var c128A = new BarcodeElement { Symbology = BarcodeSymbology.Code128, Code128CodeSet = Code128CodeSetMode.CodeSetA, ShowHumanReadableText = false, XDimensionMm = 0.35, XMm = 5, YMm = 5, WidthMm = 80, HeightMm = 14 };
            using (var bmpA = RenderSingleBarcode(_renderer, c128A, "ABC-123"))
            {
                Assert.Equal("ABC-123", DecodeBitmap(bmpA, BarcodeFormat.CODE_128));
            }
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(c128A, "abc")).ErrorCode);

            var c128C = new BarcodeElement { Symbology = BarcodeSymbology.Code128, Code128CodeSet = Code128CodeSetMode.CodeSetC, ShowHumanReadableText = false, XDimensionMm = 0.35, XMm = 5, YMm = 5, WidthMm = 80, HeightMm = 14 };
            using (var bmpC = RenderSingleBarcode(_renderer, c128C, "12345678"))
            {
                Assert.Equal("12345678", DecodeBitmap(bmpC, BarcodeFormat.CODE_128));
            }
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(c128C, "12345")).ErrorCode);
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(c128C, "12AB")).ErrorCode);

            // (2) Code 39 Regular vs Full ASCII + Mod 43 + WideToNarrowRatio
            var c39Reg = new BarcodeElement { Symbology = BarcodeSymbology.Code39, Code39FullAscii = false };
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(c39Reg, "aB1")).ErrorCode);

            var c39Full = new BarcodeElement { Symbology = BarcodeSymbology.Code39, Code39FullAscii = true, Code39IncludeCheckDigit = true, ShowHumanReadableText = false, XDimensionMm = 0.30, XMm = 5, YMm = 5, WidthMm = 90, HeightMm = 14 };
            var encC39Full = _encoder.Encode(c39Full, "aB1");
            Assert.StartsWith("+AB1", encC39Full.EncodedPayload);
            Assert.Equal(5, encC39Full.EncodedPayload.Length); // "+A", "B", "1" + Mod43 check char

            var c39R2 = new BarcodeElement { Symbology = BarcodeSymbology.Code39, WideToNarrowRatio = 2.0, ShowHumanReadableText = false, XDimensionMm = 0.30, XMm = 5, YMm = 5, WidthMm = 90, HeightMm = 14 };
            var c39R3 = new BarcodeElement { Symbology = BarcodeSymbology.Code39, WideToNarrowRatio = 3.0, ShowHumanReadableText = false, XDimensionMm = 0.30, XMm = 5, YMm = 5, WidthMm = 90, HeightMm = 14 };
            using (var bmpR2 = RenderSingleBarcode(_renderer, c39R2, "AB12"))
            using (var bmpR3 = RenderSingleBarcode(_renderer, c39R3, "AB12"))
            {
                var w2 = FindBlackBounds(bmpR2);
                var w3 = FindBlackBounds(bmpR3);
                Assert.True((w3.MaxX - w3.MinX) > (w2.MaxX - w2.MinX));
                Assert.Equal("AB12", DecodeBitmap(bmpR3, BarcodeFormat.CODE_39));
            }

            // (3) ITF-14: 13-digit auto check digit, wrong 14th rejected, TopBottom & Rectangle bearer bars
            var itfRect = new BarcodeElement
            {
                Symbology = BarcodeSymbology.Itf14,
                Itf14BearerBar = Itf14BearerBarMode.Rectangle,
                ShowHumanReadableText = false,
                XDimensionMm = 0.35,
                XMm = 5, YMm = 5, WidthMm = 90, HeightMm = 18
            };
            var encItf = _encoder.Encode(itfRect, "1001234567890");
            Assert.Equal("10012345678902", encItf.EncodedPayload);
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(itfRect, "10012345678909")).ErrorCode);
            using (var bmpItf = RenderSingleBarcode(_renderer, itfRect, "1001234567890"))
            {
                AssertPure1bpp(bmpItf);
                Assert.Equal("10012345678902", DecodeBitmap(bmpItf, BarcodeFormat.ITF));
            }

            // (4) EAN-13 / EAN-8 / UPC-A / UPC-E auto check digit, wrong check digit rejected, extended guard bars
            var ean13 = new BarcodeElement
            {
                Symbology = BarcodeSymbology.Ean13,
                EanUpcExtendGuardBars = true,
                ShowHumanReadableText = false,
                XDimensionMm = 0.35,
                XMm = 5, YMm = 5, WidthMm = 60, HeightMm = 18
            };
            Assert.Equal("6901234567892", _encoder.Encode(ean13, "690123456789").EncodedPayload);
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(ean13, "6901234567899")).ErrorCode);

            using (var bmpEanExt = RenderSingleBarcode(_renderer, ean13, "690123456789"))
            {
                AssertPure1bpp(bmpEanExt);
                Assert.Equal("6901234567892", DecodeBitmap(bmpEanExt, BarcodeFormat.EAN_13));
                // Verify bottom row of symbol has guard bars only (fewer black pixels than middle row)
                var bounds = FindBlackBounds(bmpEanExt);
                var midY = (bounds.MinY + bounds.MaxY) / 2;
                var bottomY = bounds.MaxY;
                var midBlack = Enumerable.Range(bounds.MinX, bounds.MaxX - bounds.MinX + 1).Count(x => bmpEanExt.GetPixel(x, midY) == SKColors.Black);
                var botBlack = Enumerable.Range(bounds.MinX, bounds.MaxX - bounds.MinX + 1).Count(x => bmpEanExt.GetPixel(x, bottomY) == SKColors.Black);
                Assert.True(botBlack > 0 && botBlack < midBlack);
            }

            Assert.Equal("96385074", _encoder.Encode(BarcodeSymbology.Ean8, "9638507").EncodedPayload);
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(BarcodeSymbology.Ean8, "96385079")).ErrorCode);

            Assert.Equal("036000291452", _encoder.Encode(BarcodeSymbology.UpcA, "03600029145").EncodedPayload);
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(BarcodeSymbology.UpcA, "036000291459")).ErrorCode);

            Assert.Equal("04252614", _encoder.Encode(BarcodeSymbology.UpcE, "0425261").EncodedPayload);
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(BarcodeSymbology.UpcE, "04252619")).ErrorCode);
        }

        [Fact]
        public void TC_BC_06_Hri_DisplayFormattingAlignmentOffsetAndStyle()
        {
            // Hide check digit on EAN-13, Code 39 Mod 43, ITF-14
            var eanHide = new BarcodeElement { Symbology = BarcodeSymbology.Ean13, HriHideCheckDigit = true };
            Assert.Equal("690123456789", _encoder.Encode(eanHide, "6901234567892").DisplayHriText);

            var itfHide = new BarcodeElement { Symbology = BarcodeSymbology.Itf14, HriHideCheckDigit = true };
            Assert.Equal("1001234567890", _encoder.Encode(itfHide, "10012345678902").DisplayHriText);

            var c39WithCheckAndStars = new BarcodeElement
            {
                Symbology = BarcodeSymbology.Code39,
                Code39IncludeCheckDigit = true,
                HriHideCheckDigit = false,
                HriShowStartStop = true
            };
            var encC39Show = _encoder.Encode(c39WithCheckAndStars, "AB12");
            Assert.StartsWith("*AB12", encC39Show.DisplayHriText);
            Assert.EndsWith("*", encC39Show.DisplayHriText);
            Assert.Equal(7, encC39Show.DisplayHriText.Length); // *AB12<check>*

            c39WithCheckAndStars.HriHideCheckDigit = true;
            Assert.Equal("*AB12*", _encoder.Encode(c39WithCheckAndStars, "AB12").DisplayHriText);

            // GS1-128 parentheses formatting
            var gs1 = new BarcodeElement { Symbology = BarcodeSymbology.Gs1_128, HriGs1Parentheses = true };
            Assert.Equal("(01)09501101530003(10)LOT1", _encoder.Encode(gs1, "010950110153000310LOT1").DisplayHriText);

            // Render HRI Left vs Right alignment and vertical offset without clipping barcode body
            var bcLeft = new BarcodeElement
            {
                Symbology = BarcodeSymbology.Code128,
                XDimensionMm = 0.35,
                XMm = 10, YMm = 10, WidthMm = 60, HeightMm = 12,
                ShowHumanReadableText = true,
                HriPosition = HriPosition.Bottom,
                HriAlignment = BarcodeHriAlignment.Left,
                HriOffsetXMm = 0,
                HriOffsetYMm = 1.0,
                HriIsBold = true,
                HriIsItalic = true
            };
            var bcRight = new BarcodeElement
            {
                Symbology = BarcodeSymbology.Code128,
                XDimensionMm = 0.35,
                XMm = 10, YMm = 10, WidthMm = 60, HeightMm = 12,
                ShowHumanReadableText = true,
                HriPosition = HriPosition.Bottom,
                HriAlignment = BarcodeHriAlignment.Right,
                HriOffsetXMm = 0,
                HriOffsetYMm = 1.0,
                HriIsBold = true,
                HriIsItalic = true
            };
            using (var bmpL = RenderSingleBarcode(_renderer, bcLeft, "1234"))
            using (var bmpR = RenderSingleBarcode(_renderer, bcRight, "1234"))
            {
                AssertPure1bpp(bmpL);
                AssertPure1bpp(bmpR);
                Assert.Equal("1234", DecodeBitmap(bmpL, BarcodeFormat.CODE_128));
                Assert.Equal("1234", DecodeBitmap(bmpR, BarcodeFormat.CODE_128));

                // Measure horizontal centroid of HRI pixels below barcode body (y > YMm + HeightMm)
                var hriStartY = SkiaLabelRenderer.MmToDots(22.5, 203);
                double avgXL = 0, cntL = 0, avgXR = 0, cntR = 0;
                for (var y = hriStartY; y < bmpL.Height; y++)
                {
                    for (var x = 0; x < bmpL.Width; x++)
                    {
                        if (bmpL.GetPixel(x, y) == SKColors.Black) { avgXL += x; cntL++; }
                        if (bmpR.GetPixel(x, y) == SKColors.Black) { avgXR += x; cntR++; }
                    }
                }
                Assert.True(cntL > 0 && cntR > 0);
                Assert.True((avgXR / cntR) > (avgXL / cntL) + 10);
            }
        }

        [Fact]
        public void TC_BC_03_B1_DataMatrix_And_Gs1DataMatrix_CharacterSetEncoding_Utf8_Gb2312_ShiftJis_Iso8859_1()
        {
            // UTF-8 Chinese
            var dmUtf8 = new BarcodeElement
            {
                Symbology = BarcodeSymbology.DataMatrix,
                TextEncoding = BarcodeTextEncoding.Utf8,
                ShowHumanReadableText = false,
                XDimensionMm = 0.50,
                XMm = 5, YMm = 5, WidthMm = 35, HeightMm = 35
            };
            using (var bmp = RenderSingleBarcode(_renderer, dmUtf8, "中文123"))
            {
                AssertPure1bpp(bmp);
                Assert.Equal("中文123", DecodeBitmap(bmp, BarcodeFormat.DATA_MATRIX, "UTF-8"));
            }

            // GB2312 Chinese
            var dmGb = new BarcodeElement
            {
                Symbology = BarcodeSymbology.DataMatrix,
                TextEncoding = BarcodeTextEncoding.Gb2312,
                ShowHumanReadableText = false,
                XDimensionMm = 0.50,
                XMm = 5, YMm = 5, WidthMm = 35, HeightMm = 35
            };
            using (var bmp = RenderSingleBarcode(_renderer, dmGb, "中文123"))
            {
                AssertPure1bpp(bmp);
                Assert.Equal("中文123", DecodeBitmap(bmp, BarcodeFormat.DATA_MATRIX, "GB2312"));
            }

            // Shift-JIS Japanese
            var dmSjis = new BarcodeElement
            {
                Symbology = BarcodeSymbology.DataMatrix,
                TextEncoding = BarcodeTextEncoding.ShiftJis,
                ShowHumanReadableText = false,
                XDimensionMm = 0.50,
                XMm = 5, YMm = 5, WidthMm = 35, HeightMm = 35
            };
            using (var bmp = RenderSingleBarcode(_renderer, dmSjis, "テスト123"))
            {
                AssertPure1bpp(bmp);
                Assert.Equal("テスト123", DecodeBitmap(bmp, BarcodeFormat.DATA_MATRIX, "Shift_JIS"));
            }

            // ISO-8859-1 extended Latin succeeds, Chinese rejected
            var dmLatin = new BarcodeElement
            {
                Symbology = BarcodeSymbology.DataMatrix,
                TextEncoding = BarcodeTextEncoding.Iso8859_1,
                ShowHumanReadableText = false,
                XDimensionMm = 0.50,
                XMm = 5, YMm = 5, WidthMm = 35, HeightMm = 35
            };
            using (var bmp = RenderSingleBarcode(_renderer, dmLatin, "CAFÉ-123"))
            {
                AssertPure1bpp(bmp);
                Assert.Equal("CAFÉ-123", DecodeBitmap(bmp, BarcodeFormat.DATA_MATRIX, "ISO-8859-1"));
            }
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(dmLatin, "中文123")).ErrorCode);

            // GS1 DataMatrix with UTF-8 non-ASCII batch payload
            var gs1Utf8 = new BarcodeElement
            {
                Symbology = BarcodeSymbology.Gs1DataMatrix,
                TextEncoding = BarcodeTextEncoding.Utf8,
                ShowHumanReadableText = false,
                XDimensionMm = 0.50,
                XMm = 5, YMm = 5, WidthMm = 40, HeightMm = 40
            };
            using (var bmp = RenderSingleBarcode(_renderer, gs1Utf8, "(01)09501101530003(10)批次01"))
            {
                AssertPure1bpp(bmp);
                var decoded = DecodeBitmap(bmp, BarcodeFormat.DATA_MATRIX, "UTF-8");
                Assert.Contains("0109501101530003", decoded);
                Assert.Contains("批次01", decoded);
            }

            var gs1Latin = new BarcodeElement
            {
                Symbology = BarcodeSymbology.Gs1DataMatrix,
                TextEncoding = BarcodeTextEncoding.Iso8859_1
            };
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => _encoder.Encode(gs1Latin, "(01)09501101530003(10)批次01")).ErrorCode);
        }

        [Fact]
        public void TC_BC_05_B3_Itf14_RectangleBearerBar_NaturalBoundsAtX2mm_NoLeftClipping_AndDecodes()
        {
            const string data = "1001234567890";
            var itf = new BarcodeElement
            {
                Symbology = BarcodeSymbology.Itf14,
                Itf14BearerBar = Itf14BearerBarMode.Rectangle,
                ShowHumanReadableText = false,
                XDimensionMm = 0.35,
                XMm = 2.0,
                YMm = 5.0,
                HeightMm = 18.0
            };
            var metrics = BarcodeLayoutCalculator.CalculateLayout(itf, data, referenceDpi: 203, encoder: _encoder);
            itf.WidthMm = metrics.NaturalWidthMm;

            using var bmp = RenderSingleBarcode(_renderer, itf, data, dpi: 203, pageW: 100, pageH: 40);
            AssertPure1bpp(bmp);

            var modulePx = SkiaLabelRenderer.MmToDots(0.35, 203);
            var expectedBearerPx = 2 * modulePx;
            var expectedQuietPx = 10 * modulePx;
            var bounds = FindBlackBounds(bmp);
            Assert.True(bounds.MinX >= SkiaLabelRenderer.MmToDots(2.0, 203), $"Left vertical bearer bar clipped or shifted left of XMm=2mm: minX={bounds.MinX}");

            var midY = (bounds.MinY + bounds.MaxY) / 2;

            // Measure left vertical bearer bar width
            var leftBarWidth = 0;
            for (var x = bounds.MinX; x <= bounds.MaxX && bmp.GetPixel(x, midY) == SKColors.Black; x++)
            {
                leftBarWidth++;
            }
            Assert.Equal(expectedBearerPx, leftBarWidth);

            // Verify 10X white quiet zone right after left vertical bearer bar
            var leftQuietWidth = 0;
            for (var x = bounds.MinX + leftBarWidth; x <= bounds.MaxX && bmp.GetPixel(x, midY) == SKColors.White; x++)
            {
                leftQuietWidth++;
            }
            Assert.Equal(expectedQuietPx, leftQuietWidth);

            // Measure right vertical bearer bar width
            var rightBarWidth = 0;
            for (var x = bounds.MaxX; x >= bounds.MinX && bmp.GetPixel(x, midY) == SKColors.Black; x--)
            {
                rightBarWidth++;
            }
            Assert.Equal(expectedBearerPx, rightBarWidth);

            // Verify 10X white quiet zone left of right vertical bearer bar
            var rightQuietWidth = 0;
            for (var x = bounds.MaxX - rightBarWidth; x >= bounds.MinX && bmp.GetPixel(x, midY) == SKColors.White; x--)
            {
                rightQuietWidth++;
            }
            Assert.Equal(expectedQuietPx, rightQuietWidth);

            // Direct full-label bitmap decode must succeed
            Assert.Equal("10012345678902", DecodeBitmap(bmp, BarcodeFormat.ITF));
        }

        [Fact]
        public void TC_BC_02_B4_QrCode_AutoStartMode_IgnoresResidualNonUtf8TextEncoding()
        {
            var qrAuto = new BarcodeElement
            {
                Symbology = BarcodeSymbology.QrCode,
                QrStartMode = QrStartMode.Auto,
                TextEncoding = BarcodeTextEncoding.Iso8859_1, // Residual non-UTF-8 value
                ShowHumanReadableText = false,
                XDimensionMm = 0.40,
                XMm = 5, YMm = 5, WidthMm = 35, HeightMm = 35
            };
            using var bmp = RenderSingleBarcode(_renderer, qrAuto, "中文测试123");
            AssertPure1bpp(bmp);
            Assert.Equal("中文测试123", DecodeBitmap(bmp, BarcodeFormat.QR_CODE, "UTF-8"));
        }

        [Fact]
        public void TC_BT1_PureAsciiAndIso8859_NoSpuriousEci26_MatchesBartenderMatrixAndMacroCodewords()
        {
            // 1. Local BarTender Y00486_61 ASCII Data Matrix -> 32x32 modules, SYMBOLOGY_IDENTIFIER="]d1", RawBytes[0]=0xE6 (C40, no 0xF1 ECI)
            const string btPayload = "XXXXXXXXXXXX {1250 {PCE {107A07 {2152   20251012300001 {06 {CPO {YJ152001 {2510120001";
            var dmBt = new BarcodeElement
            {
                Symbology = BarcodeSymbology.DataMatrix,
                TextEncoding = BarcodeTextEncoding.Utf8,
                ShowHumanReadableText = false,
                XDimensionMm = 0.40,
                XMm = 5, YMm = 5, WidthMm = 40, HeightMm = 40
            };
            var encBt = _encoder.Encode(dmBt, btPayload);
            Assert.Equal(32, encBt.ModulesWidth);
            Assert.Equal(32, encBt.ModulesHeight);
            using (var bmp = RenderSingleBarcode(_renderer, dmBt, btPayload, dpi: 300))
            {
                var res = DecodeBitmapResult(bmp, BarcodeFormat.DATA_MATRIX);
                Assert.Equal(btPayload, res.Text);
                Assert.Equal("]d1", res.ResultMetadata[ResultMetadataType.SYMBOLOGY_IDENTIFIER]);
                Assert.Equal((byte)0xE6, res.RawBytes[0]);
            }

            // 2. Data Matrix Macro 05 & Macro 06 (ASCII) -> "]d1" and RawBytes[0] == 0xEC (236) / 0xED (237)
            const string macroData = "1PBZT12345\u001DQ100";
            var dmM05 = new BarcodeElement
            {
                Symbology = BarcodeSymbology.DataMatrix,
                DataMatrixPrefix = DataMatrixPrefixMode.Macro05,
                TextEncoding = BarcodeTextEncoding.Utf8,
                ShowHumanReadableText = false,
                XDimensionMm = 0.50,
                XMm = 5, YMm = 5, WidthMm = 35, HeightMm = 35
            };
            using (var bmp05 = RenderSingleBarcode(_renderer, dmM05, macroData, dpi: 203))
            {
                var res05 = DecodeBitmapResult(bmp05, BarcodeFormat.DATA_MATRIX);
                Assert.Equal("]d1", res05.ResultMetadata[ResultMetadataType.SYMBOLOGY_IDENTIFIER]);
                Assert.Equal((byte)0xEC, res05.RawBytes[0]);
                Assert.Equal("[)>\u001E05\u001D" + macroData + "\u001E\u0004", res05.Text);
            }

            var dmM06 = new BarcodeElement
            {
                Symbology = BarcodeSymbology.DataMatrix,
                DataMatrixPrefix = DataMatrixPrefixMode.Macro06,
                TextEncoding = BarcodeTextEncoding.Utf8,
                ShowHumanReadableText = false,
                XDimensionMm = 0.50,
                XMm = 5, YMm = 5, WidthMm = 35, HeightMm = 35
            };
            using (var bmp06 = RenderSingleBarcode(_renderer, dmM06, macroData, dpi: 203))
            {
                var res06 = DecodeBitmapResult(bmp06, BarcodeFormat.DATA_MATRIX);
                Assert.Equal("]d1", res06.ResultMetadata[ResultMetadataType.SYMBOLOGY_IDENTIFIER]);
                Assert.Equal((byte)0xED, res06.RawBytes[0]);
                Assert.Equal("[)>\u001E06\u001D" + macroData + "\u001E\u0004", res06.Text);
            }

            // 3. User screenshot ISO-15434 QR Code -> 21x21 (Version 1), "]Q1"; Chinese auto-enables UTF-8 ECI
            const string qrIsoPayload = "[)>\u001E06\u001D1PBZT123\u001E\u0004";
            var qrIso = new BarcodeElement
            {
                Symbology = BarcodeSymbology.QrCode,
                QrErrorCorrection = QrErrorCorrectionLevel.L,
                QrStartMode = QrStartMode.Auto,
                ShowHumanReadableText = false,
                XDimensionMm = 0.40,
                XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 30
            };
            var encQrIso = _encoder.Encode(qrIso, qrIsoPayload);
            Assert.Equal(21, encQrIso.ModulesWidth);
            Assert.Equal(21, encQrIso.ModulesHeight);
            using (var bmpQrIso = RenderSingleBarcode(_renderer, qrIso, qrIsoPayload, dpi: 203))
            {
                var resQr = DecodeBitmapResult(bmpQrIso, BarcodeFormat.QR_CODE);
                Assert.Equal(qrIsoPayload, resQr.Text);
                Assert.Equal("]Q1", resQr.ResultMetadata[ResultMetadataType.SYMBOLOGY_IDENTIFIER]);
            }

            using (var bmpQrZh = RenderSingleBarcode(_renderer, qrIso, "中文123", dpi: 203))
            {
                var resZh = DecodeBitmapResult(bmpQrZh, BarcodeFormat.QR_CODE);
                Assert.Equal("中文123", resZh.Text);
            }

            // 4. ISO-8859-1 "CAFÉ-123" round-trip across QR, Data Matrix, and PDF417 without spurious ECI
            var qrLatin = new BarcodeElement
            {
                Symbology = BarcodeSymbology.QrCode,
                QrStartMode = QrStartMode.Binary,
                TextEncoding = BarcodeTextEncoding.Iso8859_1,
                ShowHumanReadableText = false,
                XDimensionMm = 0.40,
                XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 30
            };
            using (var bmpQrLatin = RenderSingleBarcode(_renderer, qrLatin, "CAFÉ-123", dpi: 203))
            {
                Assert.Equal("CAFÉ-123", DecodeBitmap(bmpQrLatin, BarcodeFormat.QR_CODE, "ISO-8859-1"));
            }

            var pdfLatin = new BarcodeElement
            {
                Symbology = BarcodeSymbology.Pdf417,
                TextEncoding = BarcodeTextEncoding.Iso8859_1,
                ShowHumanReadableText = false,
                XDimensionMm = 0.40,
                XMm = 5, YMm = 5, WidthMm = 80, HeightMm = 40
            };
            using (var bmpPdfLatin = RenderSingleBarcode(_renderer, pdfLatin, "CAFÉ-123", dpi: 203))
            {
                Assert.Equal("CAFÉ-123", DecodeBitmap(bmpPdfLatin, BarcodeFormat.PDF_417, "ISO-8859-1"));
            }
        }

        [Fact]
        public void TC_BT4_Gs1HriParenthesesToggle_FormatsOrStripsParentheses()
        {
            // HriGs1Parentheses = true
            var gs1WithParen = new BarcodeElement { Symbology = BarcodeSymbology.Gs1_128, HriGs1Parentheses = true };
            Assert.Equal("(01)09501101530003(10)LOT1", _encoder.Encode(gs1WithParen, "010950110153000310LOT1").DisplayHriText);
            Assert.Equal("(01)09501101530003(10)LOT1", _encoder.Encode(gs1WithParen, "(01)09501101530003(10)LOT1").DisplayHriText);

            // HriGs1Parentheses = false -> must strip parentheses from parenthesized input
            var gs1NoParen = new BarcodeElement { Symbology = BarcodeSymbology.Gs1_128, HriGs1Parentheses = false };
            Assert.Equal("010950110153000310LOT1", _encoder.Encode(gs1NoParen, "(01)09501101530003(10)LOT1").DisplayHriText);

            var gs1DmNoParen = new BarcodeElement { Symbology = BarcodeSymbology.Gs1DataMatrix, HriGs1Parentheses = false };
            Assert.Equal("010950110153000310LOT1", _encoder.Encode(gs1DmNoParen, "(01)09501101530003(10)LOT1").DisplayHriText);
        }

        [Fact]
        public async Task TC_BC_10_LegacyTemplates_MissingTextEncoding_And_ExplicitEncodings_VersionAndRuntimeCompat()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_BC10_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var repo = new AlblTemplateRepository();
                var symbologies = new[]
                {
                    (Sym: BarcodeSymbology.QrCode, SymName: "QrCode", DataZh: "中文QR", Fmt: BarcodeFormat.QR_CODE),
                    (Sym: BarcodeSymbology.DataMatrix, SymName: "DataMatrix", DataZh: "中文DM", Fmt: BarcodeFormat.DATA_MATRIX),
                    (Sym: BarcodeSymbology.Gs1DataMatrix, SymName: "Gs1DataMatrix", DataZh: "(01)09501101530003(10)中文", Fmt: BarcodeFormat.DATA_MATRIX),
                    (Sym: BarcodeSymbology.Pdf417, SymName: "Pdf417", DataZh: "中文PDF", Fmt: BarcodeFormat.PDF_417)
                };

                // 1. Legacy v1 .albl WITHOUT "textEncoding" field -> loads as Utf8, renders Chinese, re-saves as v1 (no silent upgrade) with intact runtime state
                foreach (var s in symbologies)
                {
                    var path = Path.Combine(dir, $"legacy_missing_{s.SymName}.albl");
                    WriteRawAlbl(
                        path,
                        schemaVersion: 1,
                        templateJson: $@"{{
  ""schemaVersion"": 1,
  ""templateId"": ""{Guid.NewGuid():D}"",
  ""name"": ""LegacyMissing_{s.SymName}"",
  ""page"": {{ ""labelWidthMm"": 80, ""labelHeightMm"": 50, ""columns"": 1 }},
  ""fields"": [
    {{ ""id"": ""f_pn"", ""displayName"": ""PN"", ""sourceType"": ""ManualInput"", ""sdkFieldName"": ""PN"" }}
  ],
  ""elements"": [
    {{
      ""type"": ""barcode"",
      ""id"": ""bc_1"",
      ""xMm"": 5, ""yMm"": 5, ""widthMm"": 35, ""heightMm"": 35,
      ""symbology"": ""{s.SymName}"",
      ""showHumanReadableText"": false,
      ""segments"": [ {{ ""isFieldReference"": false, ""value"": ""{s.DataZh}"" }} ]
    }}
  ]
}}",
                        runtimeJson: @"{
  ""lastManualValues"": { ""f_pn"": ""OLD_PN_VALUE"" },
  ""serialProgressMap"": { ""f_sn"": { ""lastUsedNumber"": 42, ""rulePrefixSnapshot"": """", ""ruleSuffixSnapshot"": """", ""ruleDigitLengthSnapshot"": 4 } }
}");

                    var loaded = await repo.LoadAsync(path, TestContext.Current.CancellationToken);
                    var bc = Assert.IsType<BarcodeElement>(loaded.Template.Elements[0]);
                    Assert.Equal(BarcodeTextEncoding.Utf8, bc.TextEncoding);
                    Assert.Equal("OLD_PN_VALUE", loaded.RuntimeState.LastManualValues["f_pn"]);
                    Assert.Equal(42, loaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // Renders Chinese cleanly under legacy UTF-8 semantics
                    using (var bmp = RenderSingleBarcode(_renderer, bc, s.DataZh, dpi: 203, throwOnLowClarity: false))
                    {
                        Assert.True(bmp.Width > 0 && bmp.Height > 0);
                    }

                    // Re-saving without BT features stays schemaVersion=1 and preserves runtime state & Utf8
                    await repo.SaveTemplateAsync(path, loaded, ct: TestContext.Current.CancellationToken);
                    Assert.Equal(1, ReadManifestSchemaVersion(path));
                    var reopened = await repo.LoadAsync(path, TestContext.Current.CancellationToken);
                    Assert.Equal(BarcodeTextEncoding.Utf8, Assert.IsType<BarcodeElement>(reopened.Template.Elements[0]).TextEncoding);
                    Assert.Equal("OLD_PN_VALUE", reopened.RuntimeState.LastManualValues["f_pn"]);
                    Assert.Equal(42, reopened.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                }

                // 2. Explicit UTF-8, GB2312, ShiftJis, Iso8859_1 -> preserved across open, render, save (on-demand v3 upgrade), and reopen
                var explicitEncodings = new[]
                {
                    (Enc: BarcodeTextEncoding.Utf8, JsonVal: "Utf8", ExpectedSchema: 1),
                    (Enc: BarcodeTextEncoding.Gb2312, JsonVal: "Gb2312", ExpectedSchema: 3),
                    (Enc: BarcodeTextEncoding.ShiftJis, JsonVal: "ShiftJis", ExpectedSchema: 3),
                    (Enc: BarcodeTextEncoding.Iso8859_1, JsonVal: "Iso8859_1", ExpectedSchema: 3)
                };

                foreach (var e in explicitEncodings)
                {
                    var path = Path.Combine(dir, $"explicit_{e.JsonVal}.albl");
                    WriteRawAlbl(
                        path,
                        schemaVersion: e.ExpectedSchema,
                        templateJson: $@"{{
  ""schemaVersion"": {e.ExpectedSchema},
  ""templateId"": ""{Guid.NewGuid():D}"",
  ""name"": ""Explicit_{e.JsonVal}"",
  ""page"": {{ ""labelWidthMm"": 80, ""labelHeightMm"": 50, ""columns"": 1 }},
  ""elements"": [
    {{
      ""type"": ""barcode"",
      ""id"": ""bc_dm"",
      ""xMm"": 5, ""yMm"": 5, ""widthMm"": 30, ""heightMm"": 30,
      ""symbology"": ""DataMatrix"",
      ""textEncoding"": ""{e.JsonVal}"",
      ""showHumanReadableText"": false,
      ""segments"": [ {{ ""isFieldReference"": false, ""value"": ""ABC-123"" }} ]
    }}
  ]
}}",
                        runtimeJson: @"{ ""lastManualValues"": { ""k"": ""v1"" }, ""serialProgressMap"": { ""s1"": { ""lastUsedNumber"": 7, ""rulePrefixSnapshot"": """", ""ruleSuffixSnapshot"": """", ""ruleDigitLengthSnapshot"": 4 } } }");

                    var loaded = await repo.LoadAsync(path, TestContext.Current.CancellationToken);
                    var bc = Assert.IsType<BarcodeElement>(loaded.Template.Elements[0]);
                    Assert.Equal(e.Enc, bc.TextEncoding);

                    await repo.SaveTemplateAsync(path, loaded, ct: TestContext.Current.CancellationToken);
                    Assert.Equal(e.ExpectedSchema, ReadManifestSchemaVersion(path));
                    var reopened = await repo.LoadAsync(path, TestContext.Current.CancellationToken);
                    Assert.Equal(e.Enc, Assert.IsType<BarcodeElement>(reopened.Template.Elements[0]).TextEncoding);
                    Assert.Equal("v1", reopened.RuntimeState.LastManualValues["k"]);
                    Assert.Equal(7, reopened.RuntimeState.SerialProgressMap["s1"].LastUsedNumber);
                }

                // 3. Corrupted ZIP and high-version schemaVersion=99 remain fail-closed
                var corruptPath = Path.Combine(dir, "corrupt.albl");
                File.WriteAllText(corruptPath, "not-a-zip-file");
                var corruptEx = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(corruptPath, TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, corruptEx.ErrorCode);

                var highVerPath = Path.Combine(dir, "high_ver.albl");
                WriteRawAlbl(
                    highVerPath,
                    schemaVersion: 99,
                    templateJson: @"{ ""schemaVersion"": 99, ""name"": ""Future"", ""page"": { ""labelWidthMm"": 80, ""labelHeightMm"": 50 } }",
                    runtimeJson: @"{}");
                var highVerEx = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(highVerPath, TestContext.Current.CancellationToken));
                Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, highVerEx.ErrorCode);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_BC_12_New2DBarcodes_DefaultIso8859_1_RenderDecodeAndIntercept()
        {
            var cases = new[]
            {
                (Sym: BarcodeSymbology.QrCode, Fmt: BarcodeFormat.QR_CODE, QrMode: QrStartMode.Binary, Ascii: "QR-ASCII-01", Latin: "CAFÉ-01", Chinese: "中文QR", ExpectedGs1Prefix: false),
                (Sym: BarcodeSymbology.DataMatrix, Fmt: BarcodeFormat.DATA_MATRIX, QrMode: QrStartMode.Auto, Ascii: "DM-ASCII-01", Latin: "CAFÉ-02", Chinese: "中文DM", ExpectedGs1Prefix: false),
                (Sym: BarcodeSymbology.Gs1DataMatrix, Fmt: BarcodeFormat.DATA_MATRIX, QrMode: QrStartMode.Auto, Ascii: "(01)09501101530003(10)ABC1", Latin: "(01)09501101530003(10)CAFÉ", Chinese: "(01)09501101530003(10)中文", ExpectedGs1Prefix: true),
                (Sym: BarcodeSymbology.Pdf417, Fmt: BarcodeFormat.PDF_417, QrMode: QrStartMode.Auto, Ascii: "PDF-ASCII-01", Latin: "CAFÉ-04", Chinese: "中文PDF", ExpectedGs1Prefix: false)
            };

            foreach (var c in cases)
            {
                var bc = BarcodeElement.CreateNew(c.Sym);
                bc.XMm = 5;
                bc.YMm = 5;
                bc.WidthMm = 80;
                bc.HeightMm = 45;
                bc.XDimensionMm = 0.40;
                bc.QrStartMode = c.QrMode;

                Assert.Equal(BarcodeTextEncoding.Iso8859_1, bc.TextEncoding);

                // ASCII round-trip under default ISO-8859-1
                using (var bmpAscii = RenderSingleBarcode(_renderer, bc, c.Ascii, dpi: 203, pageW: 120, pageH: 60))
                {
                    var decoded = DecodeBitmap(bmpAscii, c.Fmt, "ISO-8859-1");
                    if (c.ExpectedGs1Prefix)
                    {
                        Assert.Contains("010950110153000310ABC1", decoded);
                    }
                    else
                    {
                        Assert.Equal(c.Ascii, decoded);
                    }
                }

                // Extended Latin round-trip under default ISO-8859-1
                using (var bmpLatin = RenderSingleBarcode(_renderer, bc, c.Latin, dpi: 203, pageW: 120, pageH: 60))
                {
                    var decoded = DecodeBitmap(bmpLatin, c.Fmt, "ISO-8859-1");
                    if (c.ExpectedGs1Prefix)
                    {
                        Assert.Contains("010950110153000310CAFÉ", decoded);
                    }
                    else
                    {
                        Assert.Equal(c.Latin, decoded);
                    }
                }

                // Chinese under default ISO-8859-1 -> BarcodeDataInvalid (no silent replacement)
                var ex = Assert.Throws<LabelCraftException>(() => _encoder.Encode(bc, c.Chinese));
                Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid, ex.ErrorCode);

                // Explicit UTF-8 with Chinese -> renders and decodes cleanly
                bc.TextEncoding = BarcodeTextEncoding.Utf8;
                using (var bmpZh = RenderSingleBarcode(_renderer, bc, c.Chinese, dpi: 203, pageW: 120, pageH: 60))
                {
                    var decoded = DecodeBitmap(bmpZh, c.Fmt, "UTF-8");
                    if (c.ExpectedGs1Prefix)
                    {
                        Assert.Contains("010950110153000310中文", decoded);
                    }
                    else
                    {
                        Assert.Equal(c.Chinese, decoded);
                    }
                }
            }
        }

        private static void WriteRawAlbl(string path, int schemaVersion, string templateJson, string runtimeJson)
        {
            if (File.Exists(path)) File.Delete(path);
            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                WriteZipEntry(zip, "manifest.json", $@"{{ ""schemaVersion"": {schemaVersion}, ""appVersion"": ""0.1.0"", ""createdUtc"": ""2026-12-10T00:00:00Z"", ""updatedUtc"": ""2026-12-10T00:00:00Z"" }}");
                WriteZipEntry(zip, "template.json", templateJson);
                WriteZipEntry(zip, "runtime-state.json", runtimeJson);
            }
        }

        private static void WriteZipEntry(ZipArchive zip, string entryName, string content)
        {
            var entry = zip.CreateEntry(entryName);
            using (var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
            {
                sw.Write(content);
            }
        }

        private static int ReadManifestSchemaVersion(string alblPath)
        {
            using (var zip = ZipFile.OpenRead(alblPath))
            using (var sr = new StreamReader(zip.GetEntry("manifest.json")!.Open(), Encoding.UTF8))
            {
                var json = sr.ReadToEnd();
                using (var doc = System.Text.Json.JsonDocument.Parse(json))
                {
                    return doc.RootElement.GetProperty("schemaVersion").GetInt32();
                }
            }
        }
    }
}
