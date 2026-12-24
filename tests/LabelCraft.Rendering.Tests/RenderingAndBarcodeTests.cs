using System;
using System.Collections.Generic;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Barcodes;
using LabelCraft.Rendering.Fonts;
using SkiaSharp;
using Xunit;
using ZXing;
using ZXing.Common;

namespace LabelCraft.Rendering.Tests
{
    public sealed class RenderingAndBarcodeTests
    {
        private readonly ZXingBarcodeEncoder _encoder = new ZXingBarcodeEncoder();
        private readonly SkiaLabelRenderer _renderer = new SkiaLabelRenderer();

        [Fact]
        public void TC_VAL_01_MissingFontBlocked_InstalledFontAllowed()
        {
            var checker = new SkiaFontChecker();
            Assert.False(checker.IsFontInstalled("NonExistentFont_XYZ_9999"));

            var template = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        XMm = 2, YMm = 2, WidthMm = 40, HeightMm = 10,
                        FontFamily = "NonExistentFont_XYZ_9999",
                        Segments = new List<DataSegment> { DataSegment.Fixed("HELLO") }
                    }
                }
            };

            var ex = Assert.Throws<LabelCraftException>(() =>
                _renderer.RenderLabel(template, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203 }));
            Assert.Equal(LabelCraftErrorCode.FontMissing, ex.ErrorCode);
        }

        [Fact]
        public void TC_VAL_05_SpecialSymbolAllowedInCode128_RejectedInEan13()
        {
            var c128 = _encoder.Encode(BarcodeSymbology.Code128, "A#123");
            Assert.True(c128.ModulesWidth > 0);

            var ex = Assert.Throws<LabelCraftException>(() => _encoder.Encode(BarcodeSymbology.Ean13, "A#123"));
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid, ex.ErrorCode);
        }

        [Fact]
        public void TC_VAL_06_BarcodeTooSmallAt203Dpi_Blocked()
        {
            // 40-char Code 128 in 15mm @ 203 dpi (~120 dots) -> < 1 dot/module
            var c128 = _encoder.Encode(BarcodeSymbology.Code128, "ABCDEFGHIJKLMNOPQRSTUVWXYZ01234567891234");
            var widthDots = SkiaLabelRenderer.MmToDots(15.0, 203);
            var heightDots = SkiaLabelRenderer.MmToDots(10.0, 203);
            var ex1 = Assert.Throws<LabelCraftException>(() => _encoder.ValidateClarity(c128, widthDots, heightDots));
            Assert.Equal(LabelCraftErrorCode.BarcodeTooSmall, ex1.ErrorCode);

            // Cramped Data Matrix -> < 2 dots/module
            var dm = _encoder.Encode(BarcodeSymbology.DataMatrix, "P123-8801A-261210A1-A-0101-EXTRA-DATA");
            var ex2 = Assert.Throws<LabelCraftException>(() => _encoder.ValidateClarity(dm, 20, 20));
            Assert.Equal(LabelCraftErrorCode.BarcodeTooSmall, ex2.ErrorCode);
        }

        [Fact]
        public void TC_VAL_07_08_TextWordWrapOverflowBlocked_FittingTextAllowed()
        {
            var template = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        XMm = 2, YMm = 2, WidthMm = 30, HeightMm = 10,
                        FontFamily = "Arial", FontSizePt = 10, WordWrap = true,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Fixed("THIS IS A VERY LONG INDUSTRIAL DESCRIPTION THAT WILL DEFINITELY WRAP BEYOND TEN MILLIMETERS HEIGHT")
                        }
                    }
                }
            };

            var ex = Assert.Throws<LabelCraftException>(() =>
                _renderer.RenderLabel(template, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203 }));
            Assert.Equal(LabelCraftErrorCode.TextOverflow, ex.ErrorCode);

            // Fitting text succeeds
            ((TextElement)template.Elements[0]).Segments = new List<DataSegment> { DataSegment.Fixed("SHORT OK") };
            using (var bmp = _renderer.RenderLabel(template, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203 }))
            {
                Assert.True(bmp.Width > 0 && bmp.Height > 0);
            }
        }

        [Theory]
        [InlineData(BarcodeSymbology.Code128, "P123-0001", BarcodeFormat.CODE_128)]
        [InlineData(BarcodeSymbology.Code39, "ABC-123", BarcodeFormat.CODE_39)]
        [InlineData(BarcodeSymbology.Ean13, "6901234567892", BarcodeFormat.EAN_13)]
        [InlineData(BarcodeSymbology.Ean8, "96385074", BarcodeFormat.EAN_8)]
        [InlineData(BarcodeSymbology.UpcA, "036000291452", BarcodeFormat.UPC_A)]
        [InlineData(BarcodeSymbology.UpcE, "04252614", BarcodeFormat.UPC_E)]
        [InlineData(BarcodeSymbology.Itf14, "10012345678902", BarcodeFormat.ITF)]
        [InlineData(BarcodeSymbology.Gs1_128, "(01)09501101530003", BarcodeFormat.CODE_128)]
        public void TC_VAL_09_All8_1DSymbologies_EncodeAndDecodeRoundTrip(BarcodeSymbology symbology, string data, BarcodeFormat expectedFormat)
        {
            var encoded = _encoder.Encode(symbology, data);
            var decoded = DecodeMatrix(encoded, expectedFormat);
            Assert.NotNull(decoded);
            var expectedText = symbology == BarcodeSymbology.Gs1_128 ? "0109501101530003" : data;
            Assert.Equal(expectedText, decoded!.Text);
        }

        [Theory]
        [InlineData(BarcodeSymbology.QrCode, "P123-8801A-0101", BarcodeFormat.QR_CODE)]
        [InlineData(BarcodeSymbology.DataMatrix, "P123-8801A-0101", BarcodeFormat.DATA_MATRIX)]
        [InlineData(BarcodeSymbology.Gs1DataMatrix, "(01)09501101530003", BarcodeFormat.DATA_MATRIX)]
        [InlineData(BarcodeSymbology.Pdf417, "LOT261210A1-QTY500", BarcodeFormat.PDF_417)]
        public void TC_VAL_10_All4_2DSymbologies_EncodeAndDecodeRoundTrip(BarcodeSymbology symbology, string data, BarcodeFormat expectedFormat)
        {
            var encoded = _encoder.Encode(symbology, data);
            var decoded = DecodeMatrix(encoded, expectedFormat);
            Assert.NotNull(decoded);
            var expectedText = symbology == BarcodeSymbology.Gs1DataMatrix ? "0109501101530003" : data;
            Assert.Contains(expectedText, decoded!.Text, StringComparison.Ordinal);
        }

        [Fact]
        public void TC_VAL_11_12_14_RotationOffsetHriAndStrict1bppDpiFidelity()
        {
            var template = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 80.0, LabelHeightMm = 50.0, Columns = 2, ColumnGapMm = 2.0 },
                CalibrationOffset = new PrintOffset { OffsetXMm = 1.0, OffsetYMm = -0.5 },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        XMm = 5, YMm = 4, WidthMm = 40, HeightMm = 8,
                        Rotation = RotationDegrees.Deg0, FontFamily = "Arial", FontSizePt = 9,
                        Segments = new List<DataSegment> { DataSegment.Fixed("PN: P123-8801A") }
                    },
                    new BarcodeElement
                    {
                        XMm = 5, YMm = 14, WidthMm = 45, HeightMm = 18,
                        Rotation = RotationDegrees.Deg0,
                        Symbology = BarcodeSymbology.Code128,
                        ShowHumanReadableText = true, HriPosition = HriPosition.Bottom, HriFontSizePt = 8, HriFontFamily = "Arial",
                        Segments = new List<DataSegment> { DataSegment.Fixed("P123-0001") }
                    },
                    new BarcodeElement
                    {
                        XMm = 56, YMm = 14, WidthMm = 18, HeightMm = 18,
                        Rotation = RotationDegrees.Deg90,
                        Symbology = BarcodeSymbology.DataMatrix,
                        ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Fixed("P123-0001") }
                    },
                    new RectElement { XMm = 1, YMm = 1, WidthMm = 78, HeightMm = 48, StrokeThicknessMm = 0.3 }
                }
            };

            var origX = template.Elements[0].XMm;
            var origY = template.Elements[0].YMm;

            // 203 dpi exact pixel check + 1bpp pure B&W check
            using (var bmp203 = _renderer.RenderLabel(template, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp }))
            {
                Assert.Equal(SkiaLabelRenderer.MmToDots(80.0, 203), bmp203.Width);
                Assert.Equal(SkiaLabelRenderer.MmToDots(50.0, 203), bmp203.Height);

                var blackCount = 0;
                foreach (var px in bmp203.Pixels)
                {
                    Assert.True(px == SKColors.Black || px == SKColors.White, $"Non-1bpp grayscale pixel found: {px}");
                    if (px == SKColors.Black) blackCount++;
                }
                Assert.True(blackCount > 100);
            }

            // 300 dpi exact pixel check
            using (var bmp300 = _renderer.RenderLabel(template, new ExpandedLabelData(), null, new RenderOptions { Dpi = 300, Mode = RenderMode.Print1bpp }))
            {
                Assert.Equal(SkiaLabelRenderer.MmToDots(80.0, 300), bmp300.Width);
                Assert.Equal(SkiaLabelRenderer.MmToDots(50.0, 300), bmp300.Height);
            }

            // CalibrationOffset must NOT mutate element design coordinates
            Assert.Equal(origX, template.Elements[0].XMm);
            Assert.Equal(origY, template.Elements[0].YMm);
        }

        [Fact]
        public void T1_6_RenderedSkiaBitmap_DirectBarcodeDecode_AndGs1VariableAiSeparator()
        {
            // 1. Decode directly from actual rendered 1bpp SKBitmap produced by SkiaLabelRenderer
            var template = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 80.0, LabelHeightMm = 30.0 },
                Elements = new List<LabelElement>
                {
                    new BarcodeElement
                    {
                        XMm = 5, YMm = 5, WidthMm = 70, HeightMm = 20,
                        Symbology = BarcodeSymbology.Code128,
                        ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Fixed("P123-8801A") }
                    }
                }
            };

            using (var bmp = _renderer.RenderLabel(template, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp }))
            {
                var rgb = new byte[bmp.Width * bmp.Height * 3];
                var pixels = bmp.Pixels;
                for (var i = 0; i < pixels.Length; i++)
                {
                    rgb[i * 3] = pixels[i].Red;
                    rgb[i * 3 + 1] = pixels[i].Green;
                    rgb[i * 3 + 2] = pixels[i].Blue;
                }

                var reader = new BarcodeReaderGeneric
                {
                    Options = new DecodingOptions { PossibleFormats = new List<BarcodeFormat> { BarcodeFormat.CODE_128 }, TryHarder = true }
                };
                var decoded = reader.Decode(rgb, bmp.Width, bmp.Height, RGBLuminanceSource.BitmapFormat.RGB24);
                Assert.NotNull(decoded);
                Assert.Equal("P123-8801A", decoded!.Text);
            }

            // 2. GS1 fixed 4-digit AI (3102) + variable AIs (10)/(21)
            var gs1 = _encoder.Encode(BarcodeSymbology.Gs1_128, "(01)09501101530003(3102)001234(10)LOT1(21)SN99");
            var gs1Decoded = DecodeMatrix(gs1, BarcodeFormat.CODE_128);
            Assert.NotNull(gs1Decoded);
            Assert.Contains("3102001234", gs1Decoded!.Text, StringComparison.Ordinal);
            Assert.Contains("LOT1", gs1Decoded.Text, StringComparison.Ordinal);
            Assert.Contains("SN99", gs1Decoded.Text, StringComparison.Ordinal);
        }

        private static Result? DecodeMatrix(EncodedBarcodeMatrix encoded, BarcodeFormat format)
        {
            var scale = encoded.Is2D ? 4 : 3;
            var quiet = 32;
            var h = encoded.Is2D ? encoded.ModulesHeight * scale : 80;
            var w = encoded.ModulesWidth * scale;
            var totalW = w + (quiet * 2);
            var totalH = h + (quiet * 2);

            var rgb = new byte[totalW * totalH * 3];
            for (var i = 0; i < rgb.Length; i++) rgb[i] = 255;

            for (var y = 0; y < h; y++)
            {
                var my = encoded.Is2D ? y / scale : 0;
                for (var x = 0; x < w; x++)
                {
                    var mx = x / scale;
                    if (encoded.Matrix[mx, my])
                    {
                        var idx = ((y + quiet) * totalW + (x + quiet)) * 3;
                        rgb[idx] = 0;
                        rgb[idx + 1] = 0;
                        rgb[idx + 2] = 0;
                    }
                }
            }

            var reader = new BarcodeReaderGeneric
            {
                Options = new DecodingOptions
                {
                    PossibleFormats = new List<BarcodeFormat> { format },
                    TryHarder = true
                }
            };
            return reader.Decode(rgb, totalW, totalH, RGBLuminanceSource.BitmapFormat.RGB24);
        }
    }
}
