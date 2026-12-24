using System;
using System.Collections.Generic;
using System.Text;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public class DesignCanvasOverflowAndPrintClippingTests
    {
        private static int CountDarkOpaquePixels(SKBitmap bmp, int x0, int y0, int x1, int y1)
        {
            var left = Math.Max(0, x0);
            var top = Math.Max(0, y0);
            var right = Math.Min(bmp.Width, x1);
            var bottom = Math.Min(bmp.Height, y1);
            var count = 0;
            for (var y = top; y < bottom; y++)
            {
                for (var x = left; x < right; x++)
                {
                    var px = bmp.GetPixel(x, y);
                    if (px.Alpha >= 200 && px.Red < 128 && px.Green < 128 && px.Blue < 128)
                    {
                        count++;
                    }
                }
            }
            return count;
        }

        private static LabelTemplate CreateTemplateWithOutOfCanvasElement(
            double labelW = 60,
            double labelH = 40,
            double elX = 15,
            double elY = -10,
            double elW = 20,
            double elH = 7)
        {
            var tpl = new LabelTemplate
            {
                Name = "OutOfCanvasTest",
                Page = new PageSetup
                {
                    LabelWidthMm = labelW,
                    LabelHeightMm = labelH,
                    Columns = 1,
                    Rows = 1
                }
            };

            tpl.Elements.Add(new RectElement
            {
                Id = "el-outside-rect",
                XMm = elX,
                YMm = elY,
                WidthMm = elW,
                HeightMm = elH,
                IsFilled = true,
                StrokeThicknessMm = 0.5
            });

            return tpl;
        }

        [Fact]
        public void TC_UI_62_RenderDesignCanvas_ShowsOutOfCanvasElements_AtFullOpacity_AndCapsExtremeCoordinates()
        {
            var renderer = new SkiaLabelRenderer();
            var tpl = CreateTemplateWithOutOfCanvasElement(60, 40, elX: 15, elY: -10, elW: 20, elH: 7);
            var data = new ExpandedLabelData();

            using (var res = renderer.RenderDesignCanvas(tpl, data, null, new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Preview,
                IsDesignCanvasPreview = true,
                ThrowOnMissingFont = false,
                ThrowOnTextOverflow = false,
                ThrowOnLowBarcodeClarity = false,
                ThrowOnBarcodeDataInvalid = false
            }))
            {
                Assert.True(res.HasOverflow);
                Assert.True(res.PadTopPx > 0);
                Assert.Equal(0, res.PadBottomPx);
                Assert.Equal(res.LabelWidthPx + res.PadLeftPx + res.PadRightPx, res.Bitmap.Width);
                Assert.Equal(res.LabelHeightPx + res.PadTopPx + res.PadBottomPx, res.Bitmap.Height);

                // Top overflow area (above label y=0) must contain opaque dark pixels from the out-of-canvas rect
                var overflowDarkPixels = CountDarkOpaquePixels(res.Bitmap, 0, 0, res.Bitmap.Width, res.PadTopPx);
                Assert.True(overflowDarkPixels > 200, $"Expected visible opaque pixels in top overflow region, got {overflowDarkPixels}.");

                // Label area itself (inside white paper) has no elements, so transparent (0 dark opaque pixels)
                var insideDarkPixels = CountDarkOpaquePixels(
                    res.Bitmap,
                    res.PadLeftPx,
                    res.PadTopPx,
                    res.PadLeftPx + res.LabelWidthPx,
                    res.PadTopPx + res.LabelHeightPx);
                Assert.Equal(0, insideDarkPixels);
            }

            // All-inside template produces zero overflow padding
            var insideTpl = CreateTemplateWithOutOfCanvasElement(60, 40, elX: 10, elY: 10, elW: 20, elH: 10);
            using (var insideRes = renderer.RenderDesignCanvas(insideTpl, data, null, new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Preview,
                IsDesignCanvasPreview = true,
                ThrowOnMissingFont = false
            }))
            {
                Assert.False(insideRes.HasOverflow);
                Assert.Equal(0, insideRes.PadLeftPx);
                Assert.Equal(0, insideRes.PadTopPx);
                Assert.Equal(0, insideRes.PadRightPx);
                Assert.Equal(0, insideRes.PadBottomPx);
            }

            // Extreme coordinates must be capped safely without OOM/exception
            var extremeTpl = CreateTemplateWithOutOfCanvasElement(60, 40, elX: -5000, elY: -5000, elW: 20, elH: 10);
            using (var extremeRes = renderer.RenderDesignCanvas(extremeTpl, data, null, new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Preview,
                IsDesignCanvasPreview = true,
                ThrowOnMissingFont = false
            }))
            {
                Assert.True(extremeRes.Bitmap.Width <= 8192);
                Assert.True(extremeRes.Bitmap.Height <= 8192);
                Assert.True((long)extremeRes.Bitmap.Width * extremeRes.Bitmap.Height <= 32_000_000);
            }

            // Orthogonal rotation (Deg180) fully inside canvas must NOT falsely trigger HasOverflow
            var orthoInsideTpl = CreateTemplateWithOutOfCanvasElement(60, 40, elX: 10, elY: 2, elW: 40, elH: 6);
            orthoInsideTpl.Elements[0].Rotation = RotationDegrees.Deg180;
            using (var orthoRes = renderer.RenderDesignCanvas(orthoInsideTpl, data, null, new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Preview,
                IsDesignCanvasPreview = true,
                ThrowOnMissingFont = false
            }))
            {
                Assert.False(orthoRes.HasOverflow);
                Assert.Equal(0, orthoRes.PadTopPx);
                Assert.Equal(0, orthoRes.PadBottomPx);
            }

            // Arbitrary rotation around non-center anchor (BottomRight) swinging above top edge must be visible in overflow
            var arbAnchorTpl = CreateTemplateWithOutOfCanvasElement(60, 40, elX: 10, elY: 2, elW: 25, elH: 6);
            arbAnchorTpl.Elements[0].AnchorPoint = ElementAnchorPoint.BottomRight;
            arbAnchorTpl.Elements[0].RotationAngleDeg = 45.0;
            using (var arbRes = renderer.RenderDesignCanvas(arbAnchorTpl, data, null, new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Preview,
                IsDesignCanvasPreview = true,
                ThrowOnMissingFont = false
            }))
            {
                Assert.True(arbRes.HasOverflow);
                Assert.True(arbRes.PadTopPx > 0);
                var arbTopDark = CountDarkOpaquePixels(arbRes.Bitmap, 0, 0, arbRes.Bitmap.Width, arbRes.PadTopPx);
                Assert.True(arbTopDark > 50, $"Expected rotated non-center anchor pixels in top overflow, got {arbTopDark}.");
            }

            // In-canvas top-near barcode with Bottom HRI must NOT falsely trigger HasOverflow
            var inCanvasBcTpl = new LabelTemplate
            {
                Name = "InCanvasBarcodeNoFalseOverflow",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40, Columns = 1, Rows = 1 }
            };
            inCanvasBcTpl.Elements.Add(new BarcodeElement
            {
                Id = "bc_inside_top_near",
                Symbology = BarcodeSymbology.Code128,
                ShowHumanReadableText = true,
                BorderEnabled = false,
                HriPosition = HriPosition.Bottom,
                HriFontSizePt = 10,
                Segments = new List<DataSegment> { DataSegment.Fixed("IN12345") },
                XMm = 10,
                YMm = 3,
                WidthMm = 30,
                HeightMm = 12
            });
            var inCanvasBcData = new ExpandedLabelData
            {
                ElementValues = { ["bc_inside_top_near"] = "IN12345" },
                ElementSegmentValues = { ["bc_inside_top_near"] = new[] { "IN12345" } }
            };
            using (var inCanvasBcRes = renderer.RenderDesignCanvas(inCanvasBcTpl, inCanvasBcData, null, new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Preview,
                IsDesignCanvasPreview = true,
                ThrowOnMissingFont = false
            }))
            {
                Assert.False(inCanvasBcRes.HasOverflow);
            }

            // In-canvas MiddleCenter anchored fixed X-dimension barcode must NOT falsely trigger HasOverflow
            var inCanvasAnchorBcTpl = new LabelTemplate
            {
                Name = "InCanvasMiddleCenterAnchorBarcode",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1, Rows = 1 }
            };
            inCanvasAnchorBcTpl.Elements.Add(new BarcodeElement
            {
                Id = "bc_inside_mc",
                Symbology = BarcodeSymbology.Code128,
                AnchorPoint = ElementAnchorPoint.MiddleCenter,
                XDimensionMm = 0.25,
                ShowHumanReadableText = true,
                BorderEnabled = false,
                HriPosition = HriPosition.Bottom,
                HriFontSizePt = 10,
                Segments = new List<DataSegment> { DataSegment.Fixed("MC1234") },
                XMm = 25,
                YMm = 15,
                WidthMm = 30,
                HeightMm = 12
            });
            var inCanvasAnchorBcData = new ExpandedLabelData
            {
                ElementValues = { ["bc_inside_mc"] = "MC1234" },
                ElementSegmentValues = { ["bc_inside_mc"] = new[] { "MC1234" } }
            };
            using (var inCanvasAnchorRes = renderer.RenderDesignCanvas(inCanvasAnchorBcTpl, inCanvasAnchorBcData, null, new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Preview,
                IsDesignCanvasPreview = true,
                ThrowOnMissingFont = false
            }))
            {
                Assert.False(inCanvasAnchorRes.HasOverflow);
            }

            // Deg90 out-of-canvas large-font HRI (20pt) overhangs left edge and must be visible in left overflow
            var deg90HriTpl = new LabelTemplate
            {
                Name = "Deg90LargeHriOverflow",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40, Columns = 1, Rows = 1 }
            };
            deg90HriTpl.Elements.Add(new BarcodeElement
            {
                Id = "bc_deg90_hri",
                Symbology = BarcodeSymbology.Code128,
                Rotation = RotationDegrees.Deg90,
                ShowHumanReadableText = true,
                BorderEnabled = false,
                HriPosition = HriPosition.Bottom,
                HriFontSizePt = 20,
                Segments = new List<DataSegment> { DataSegment.Fixed("ROT90") },
                XMm = 0.5,
                YMm = 5,
                WidthMm = 12,
                HeightMm = 30
            });
            var deg90HriData = new ExpandedLabelData
            {
                ElementValues = { ["bc_deg90_hri"] = "ROT90" },
                ElementSegmentValues = { ["bc_deg90_hri"] = new[] { "ROT90" } }
            };
            using (var deg90Res = renderer.RenderDesignCanvas(deg90HriTpl, deg90HriData, null, new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Preview,
                IsDesignCanvasPreview = true,
                ThrowOnMissingFont = false
            }))
            {
                Assert.True(deg90Res.HasOverflow);
                Assert.True(deg90Res.PadLeftPx > 0);
                var leftDark = CountDarkOpaquePixels(deg90Res.Bitmap, 0, 0, deg90Res.PadLeftPx, deg90Res.Bitmap.Height);
                Assert.True(leftDark > 30, $"Expected Deg90 20pt HRI pixels in left overflow, got {leftDark}.");
            }
        }

        [Fact]
        public void TC_UI_63_PrintAndDailyPreviewChannels_StrictlyClipOutOfCanvasElements_IncludingMultiRowAndMargins()
        {
            var renderer = new SkiaLabelRenderer();
            var tpl = CreateTemplateWithOutOfCanvasElement(60, 40, elX: 15, elY: -10, elW: 20, elH: 7);
            tpl.Page.MarginLeftMm = 12;
            tpl.Page.MarginTopMm = 15;
            tpl.Page.Columns = 2;
            tpl.Page.Rows = 2;
            tpl.Page.ColumnGapMm = 2;
            tpl.Page.RowGapMm = 2;

            // Add a native ZPL barcode placed outside the label canvas as well
            tpl.Elements.Add(new BarcodeElement
            {
                Id = "el-outside-bc",
                Symbology = BarcodeSymbology.Code128,
                PrintMethod = BarcodePrintMethod.Native,
                Segments = new List<DataSegment> { DataSegment.Fixed("OUTSIDE123") },
                XMm = 5,
                YMm = -20,
                WidthMm = 30,
                HeightMm = 10
            });

            var data = new ExpandedLabelData
            {
                ElementValues = { ["el-outside-bc"] = "OUTSIDE123" },
                ElementSegmentValues = { ["el-outside-bc"] = new[] { "OUTSIDE123" } }
            };

            // 1. RenderLabel Print1bpp must contain zero dark pixels
            using (var printBmp = renderer.RenderLabel(tpl, data, null, new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Print1bpp,
                IsDesignCanvasPreview = false,
                ThrowOnMissingFont = false,
                ThrowOnTextOverflow = false,
                ThrowOnLowBarcodeClarity = false,
                ThrowOnBarcodeDataInvalid = false
            }))
            {
                Assert.Equal(0, CountDarkOpaquePixels(printBmp, 0, 0, printBmp.Width, printBmp.Height));
            }

            // 2. RenderLabel Preview (daily preview) must contain zero dark pixels
            using (var dailyBmp = renderer.RenderLabel(tpl, data, null, new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Preview,
                IsDesignCanvasPreview = false,
                ThrowOnMissingFont = false,
                ThrowOnTextOverflow = false,
                ThrowOnLowBarcodeClarity = false,
                ThrowOnBarcodeDataInvalid = false
            }))
            {
                Assert.Equal(0, CountDarkOpaquePixels(dailyBmp, 0, 0, dailyBmp.Width, dailyBmp.Height));
            }

            // 3. RenderRow (2x2 with 15mm top margin) must clip every slot: zero dark pixels anywhere
            //    (neither in top margin nor bleeding from row 2 into row 1!)
            var row = new PrintRow
            {
                RowIndex = 0,
                Slots = new[] { data, data, data, data }
            };
            using (var rowBmp = renderer.RenderRow(tpl, row, null, new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Print1bpp,
                ApplyPageMargins = true,
                ThrowOnMissingFont = false,
                ThrowOnTextOverflow = false,
                ThrowOnLowBarcodeClarity = false,
                ThrowOnBarcodeDataInvalid = false
            }))
            {
                Assert.Equal(0, CountDarkOpaquePixels(rowBmp, 0, 0, rowBmp.Width, rowBmp.Height));
            }

            // 4. ZPL generator must NOT emit native ^BC for out-of-canvas barcode (falls back to clipped raster)
            var zplGen = new ZplCommandGenerator(renderer: renderer);
            var job = new PrintJobContext
            {
                Template = tpl,
                Rows = new[] { row },
                TargetDpi = 203,
                PrinterName = "ZDesigner Test"
            };
            var zpl = Encoding.UTF8.GetString(zplGen.GenerateJob(job, new PrinterCapability { Dpi = 203 }));
            Assert.DoesNotContain("^BC", zpl, StringComparison.Ordinal);

            // 5. ZPL native barcode pushed out of right edge by positive CalibrationOffset or overhanging Top HRI must also fall back to clipped raster
            var offsetTpl = new LabelTemplate
            {
                Name = "ZplOffsetAndTopHriTest",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40, Columns = 1, Rows = 1 },
                CalibrationOffset = new PrintOffset { OffsetXMm = 5, OffsetYMm = 0 }
            };
            offsetTpl.Elements.Add(new BarcodeElement
            {
                Id = "bc_pushed_right",
                Symbology = BarcodeSymbology.Code128,
                PrintMethod = BarcodePrintMethod.Native,
                Segments = new List<DataSegment> { DataSegment.Fixed("PUSH123") },
                XMm = 32,
                YMm = 10,
                WidthMm = 25,
                HeightMm = 12
            });
            var offsetData = new ExpandedLabelData
            {
                ElementValues = { ["bc_pushed_right"] = "PUSH123" },
                ElementSegmentValues = { ["bc_pushed_right"] = new[] { "PUSH123" } }
            };
            var offsetJob = new PrintJobContext
            {
                Template = offsetTpl,
                Rows = new[] { new PrintRow { RowIndex = 0, Slots = new[] { offsetData } } },
                TargetDpi = 203,
                PrinterName = "ZDesigner Test"
            };
            var offsetZpl = Encoding.UTF8.GetString(zplGen.GenerateJob(offsetJob, new PrinterCapability { Dpi = 203 }));
            Assert.DoesNotContain("^BC", offsetZpl, StringComparison.Ordinal);

            var topHriTpl = new LabelTemplate
            {
                Name = "ZplTopHriOverflowTest",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40, Columns = 1, Rows = 1 }
            };
            topHriTpl.Elements.Add(new BarcodeElement
            {
                Id = "bc_top_hri",
                Symbology = BarcodeSymbology.Code128,
                PrintMethod = BarcodePrintMethod.Native,
                ShowHumanReadableText = true,
                BorderEnabled = false,
                HriPosition = HriPosition.Top,
                HriFontSizePt = 12,
                Segments = new List<DataSegment> { DataSegment.Fixed("HRI123") },
                XMm = 10,
                YMm = 0.5,
                WidthMm = 30,
                HeightMm = 12
            });
            var topHriData = new ExpandedLabelData
            {
                ElementValues = { ["bc_top_hri"] = "HRI123" },
                ElementSegmentValues = { ["bc_top_hri"] = new[] { "HRI123" } }
            };
            var topHriJob = new PrintJobContext
            {
                Template = topHriTpl,
                Rows = new[] { new PrintRow { RowIndex = 0, Slots = new[] { topHriData } } },
                TargetDpi = 203,
                PrinterName = "ZDesigner Test"
            };
            var topHriZpl = Encoding.UTF8.GetString(zplGen.GenerateJob(topHriJob, new PrinterCapability { Dpi = 203 }));
            Assert.DoesNotContain("^BC", topHriZpl, StringComparison.Ordinal);

            // 6. Orthogonal rotated barcodes (Deg90 + Bottom HRI near left edge; Deg180 + Bottom HRI near top edge) must fall back to clipped raster
            var deg90LeftTpl = new LabelTemplate
            {
                Name = "ZplDeg90LeftHriOverflowTest",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40, Columns = 1, Rows = 1 }
            };
            deg90LeftTpl.Elements.Add(new BarcodeElement
            {
                Id = "bc_deg90_left",
                Symbology = BarcodeSymbology.Code128,
                PrintMethod = BarcodePrintMethod.Native,
                Rotation = RotationDegrees.Deg90,
                ShowHumanReadableText = true,
                BorderEnabled = false,
                HriPosition = HriPosition.Bottom,
                HriFontSizePt = 12,
                Segments = new List<DataSegment> { DataSegment.Fixed("R90L") },
                XMm = 0.5,
                YMm = 5,
                WidthMm = 12,
                HeightMm = 30
            });
            var deg90LeftData = new ExpandedLabelData
            {
                ElementValues = { ["bc_deg90_left"] = "R90L" },
                ElementSegmentValues = { ["bc_deg90_left"] = new[] { "R90L" } }
            };
            var deg90LeftJob = new PrintJobContext
            {
                Template = deg90LeftTpl,
                Rows = new[] { new PrintRow { RowIndex = 0, Slots = new[] { deg90LeftData } } },
                TargetDpi = 203,
                PrinterName = "ZDesigner Test"
            };
            var deg90LeftZpl = Encoding.UTF8.GetString(zplGen.GenerateJob(deg90LeftJob, new PrinterCapability { Dpi = 203 }));
            Assert.DoesNotContain("^BC", deg90LeftZpl, StringComparison.Ordinal);

            var deg180TopTpl = new LabelTemplate
            {
                Name = "ZplDeg180TopHriOverflowTest",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40, Columns = 1, Rows = 1 }
            };
            deg180TopTpl.Elements.Add(new BarcodeElement
            {
                Id = "bc_deg180_top",
                Symbology = BarcodeSymbology.Code128,
                PrintMethod = BarcodePrintMethod.Native,
                Rotation = RotationDegrees.Deg180,
                ShowHumanReadableText = true,
                BorderEnabled = false,
                HriPosition = HriPosition.Bottom,
                HriFontSizePt = 12,
                Segments = new List<DataSegment> { DataSegment.Fixed("R180T") },
                XMm = 10,
                YMm = 0.5,
                WidthMm = 30,
                HeightMm = 12
            });
            var deg180TopData = new ExpandedLabelData
            {
                ElementValues = { ["bc_deg180_top"] = "R180T" },
                ElementSegmentValues = { ["bc_deg180_top"] = new[] { "R180T" } }
            };
            var deg180TopJob = new PrintJobContext
            {
                Template = deg180TopTpl,
                Rows = new[] { new PrintRow { RowIndex = 0, Slots = new[] { deg180TopData } } },
                TargetDpi = 203,
                PrinterName = "ZDesigner Test"
            };
            var deg180TopZpl = Encoding.UTF8.GetString(zplGen.GenerateJob(deg180TopJob, new PrinterCapability { Dpi = 203 }));
            Assert.DoesNotContain("^BC", deg180TopZpl, StringComparison.Ordinal);
        }
    }
}
