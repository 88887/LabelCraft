using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Sdk;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public sealed class ShapeRenderingAndZplTests
    {
        private static readonly RenderOptions Print203 = new RenderOptions
        {
            Dpi = 203,
            Mode = RenderMode.Print1bpp,
            ThrowOnMissingFont = false
        };

        private static SKBitmap RenderSingleShape(RectElement shape, double pageW = 40, double pageH = 40, RenderOptions? options = null)
        {
            var renderer = new SkiaLabelRenderer();
            var tpl = new LabelTemplate
            {
                Name = "ShapeRenderTest",
                Page = new PageSetup { LabelWidthMm = pageW, LabelHeightMm = pageH, Columns = 1 },
                Elements = new List<LabelElement> { shape }
            };
            return renderer.RenderLabel(tpl, new ExpandedLabelData(), null, options ?? Print203);
        }

        private static (int BlackCount, bool StrictlyBlackAndWhite) Analyze1bpp(SKBitmap bmp)
        {
            var black = 0;
            var strict = true;
            var pixels = bmp.Pixels;
            for (var i = 0; i < pixels.Length; i++)
            {
                var c = pixels[i];
                if (c == SKColors.Black)
                {
                    black++;
                }
                else if (c != SKColors.White)
                {
                    strict = false;
                }
            }
            return (black, strict);
        }

        private static int CountPixelDifferences(SKBitmap a, SKBitmap b)
        {
            Assert.Equal(a.Width, b.Width);
            Assert.Equal(a.Height, b.Height);
            var pa = a.Pixels;
            var pb = b.Pixels;
            var diff = 0;
            for (var i = 0; i < pa.Length; i++)
            {
                if (pa[i] != pb[i]) diff++;
            }
            return diff;
        }

        [Fact]
        public void TC_SHP_01_All18ShapeKinds_20Presets_And4Rotations_RenderNonEmpty1bpp()
        {
            // Verify 5 categories, 20 presets, all 18 ShapeKind covered, Square/Circle equal-aspect mapping
            var allKinds = Enum.GetValues<ShapeKind>();
            Assert.Equal(18, allKinds.Length);
            Assert.Equal(20, ShapeLibraryCatalog.Presets.Count);
            Assert.Equal(5, ShapeLibraryCatalog.Presets.Select(p => p.Category).Distinct().Count());
            foreach (var kind in allKinds)
            {
                Assert.Contains(ShapeLibraryCatalog.Presets, p => p.ShapeKind == kind);
            }

            var squarePreset = ShapeLibraryCatalog.Presets.Single(p => p.Id == "square");
            Assert.Equal(ShapeKind.Rectangle, squarePreset.ShapeKind);
            Assert.True(squarePreset.IsEqualAspect);
            Assert.Equal(squarePreset.DefaultWidthMm, squarePreset.DefaultHeightMm);

            var circlePreset = ShapeLibraryCatalog.Presets.Single(p => p.Id == "circle");
            Assert.Equal(ShapeKind.Ellipse, circlePreset.ShapeKind);
            Assert.True(circlePreset.IsEqualAspect);
            Assert.Equal(circlePreset.DefaultWidthMm, circlePreset.DefaultHeightMm);

            // Render all 20 presets across all 4 rotations
            var rotations = new[] { RotationDegrees.Deg0, RotationDegrees.Deg90, RotationDegrees.Deg180, RotationDegrees.Deg270 };
            foreach (var preset in ShapeLibraryCatalog.Presets)
            {
                foreach (var rot in rotations)
                {
                    var el = ShapeLibraryCatalog.CreateElement(preset, xMm: 4, yMm: 4);
                    el.Rotation = rot;
                    using var bmp = RenderSingleShape(el);
                    var (black, strict) = Analyze1bpp(bmp);
                    Assert.True(strict, $"Preset '{preset.Id}' at {rot} must be strictly 1bpp black/white.");
                    Assert.True(black > 0, $"Preset '{preset.Id}' at {rot} must render non-empty black pixels.");
                }
            }

            // Asymmetric shapes in non-square bounds must differ across all 4 rotations
            foreach (var kind in new[] { ShapeKind.RightTriangle, ShapeKind.BlockArrow, ShapeKind.LineArrow })
            {
                var bitmaps = new List<SKBitmap>();
                try
                {
                    foreach (var rot in rotations)
                    {
                        var el = new RectElement
                        {
                            XMm = 4, YMm = 4, WidthMm = 24, HeightMm = 14,
                            ShapeKind = kind, StrokeThicknessMm = 0.5, Rotation = rot
                        };
                        bitmaps.Add(RenderSingleShape(el));
                    }

                    for (var i = 0; i < bitmaps.Count; i++)
                    {
                        for (var j = i + 1; j < bitmaps.Count; j++)
                        {
                            var diff = CountPixelDifferences(bitmaps[i], bitmaps[j]);
                            Assert.True(diff > 0, $"Asymmetric shape {kind} should differ between {rotations[i]} and {rotations[j]}.");
                        }
                    }
                }
                finally
                {
                    foreach (var b in bitmaps) b.Dispose();
                }
            }
        }

        [Fact]
        public void TC_SHP_02_StrokeWidths_4DashStyles_FillAndHollowAndOpenShapes()
        {
            // 1. Stroke widths: thicker stroke yields more black pixels
            using (var thin = RenderSingleShape(new RectElement { XMm = 4, YMm = 4, WidthMm = 24, HeightMm = 16, StrokeThicknessMm = 0.3 }))
            using (var thick = RenderSingleShape(new RectElement { XMm = 4, YMm = 4, WidthMm = 24, HeightMm = 16, StrokeThicknessMm = 1.2 }))
            {
                var (thinBlack, thinStrict) = Analyze1bpp(thin);
                var (thickBlack, thickStrict) = Analyze1bpp(thick);
                Assert.True(thinStrict && thickStrict);
                Assert.True(thickBlack > thinBlack, $"Thick stroke ({thickBlack}) should have more black pixels than thin ({thinBlack}).");
            }

            // 2. All 4 dash styles: strictly 1bpp and visually distinct
            var dashCounts = new Dictionary<ShapeDashStyle, int>();
            foreach (var style in Enum.GetValues<ShapeDashStyle>())
            {
                using var bmp = RenderSingleShape(new RectElement
                {
                    XMm = 4, YMm = 4, WidthMm = 28, HeightMm = 18,
                    StrokeThicknessMm = 0.6, DashStyle = style
                });
                var (black, strict) = Analyze1bpp(bmp);
                Assert.True(strict, $"DashStyle {style} must be strictly 1bpp.");
                Assert.True(black > 0, $"DashStyle {style} must be non-empty.");
                dashCounts[style] = black;
            }
            Assert.True(dashCounts[ShapeDashStyle.Solid] > dashCounts[ShapeDashStyle.Dash]);
            Assert.True(dashCounts[ShapeDashStyle.Dash] > dashCounts[ShapeDashStyle.Dot]);
            Assert.True(dashCounts[ShapeDashStyle.DashDot] > dashCounts[ShapeDashStyle.Dot]);

            // 3. Closed shapes support fill (including pure filled with StrokeThicknessMm = 0)
            using (var stroked = RenderSingleShape(new RectElement { XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 20, ShapeKind = ShapeKind.Star, StrokeThicknessMm = 0.4, IsFilled = false }))
            using (var filledNoStroke = RenderSingleShape(new RectElement { XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 20, ShapeKind = ShapeKind.Star, StrokeThicknessMm = 0.0, IsFilled = true }))
            {
                var (sBlack, _) = Analyze1bpp(stroked);
                var (fBlack, fStrict) = Analyze1bpp(filledNoStroke);
                Assert.True(fStrict);
                Assert.True(fBlack > sBlack * 2, $"Filled star ({fBlack}) should have significantly more black pixels than stroked star ({sBlack}).");
            }

            // 4. Ring hollow center stays strictly white even when filled
            using (var ringFilled = RenderSingleShape(new RectElement { XMm = 4, YMm = 4, WidthMm = 24, HeightMm = 24, ShapeKind = ShapeKind.Ring, InnerRatio = 0.50, IsFilled = true, StrokeThicknessMm = 0.3 }))
            {
                var (black, strict) = Analyze1bpp(ringFilled);
                Assert.True(strict && black > 0);
                var cx = SkiaLabelRenderer.MmToDots(16, 203);
                var cy = SkiaLabelRenderer.MmToDots(16, 203);
                Assert.Equal(SKColors.White, ringFilled.GetPixel(cx, cy));
            }

            // 5. Prohibition: center diagonal bar is black, interior D-cutouts (top-right & bottom-left) stay strictly white
            using (var prohibFilled = RenderSingleShape(new RectElement { XMm = 4, YMm = 4, WidthMm = 24, HeightMm = 24, ShapeKind = ShapeKind.Prohibition, AdjustRatio1 = 0.16, IsFilled = true, StrokeThicknessMm = 0.3 }))
            {
                var (black, strict) = Analyze1bpp(prohibFilled);
                Assert.True(strict && black > 0);
                var cx = SkiaLabelRenderer.MmToDots(16, 203);
                var cy = SkiaLabelRenderer.MmToDots(16, 203);
                var offset = SkiaLabelRenderer.MmToDots(4, 203);
                Assert.Equal(SKColors.Black, prohibFilled.GetPixel(cx, cy));
                Assert.Equal(SKColors.White, prohibFilled.GetPixel(cx + offset, cy - offset));
                Assert.Equal(SKColors.White, prohibFilled.GetPixel(cx - offset, cy + offset));
            }

            // 6. Open shapes ignore IsFilled completely (identical pixel output)
            var openCases = new[]
            {
                (ShapeKind.CornerBrackets, ShapeArcClosure.Chord),
                (ShapeKind.LineArrow, ShapeArcClosure.Chord),
                (ShapeKind.Arc, ShapeArcClosure.Open)
            };

            foreach (var (kind, closure) in openCases)
            {
                Assert.False(RectElement.ShapeSupportsFill(kind, closure));
                using var unfilled = RenderSingleShape(new RectElement { XMm = 4, YMm = 4, WidthMm = 24, HeightMm = 16, ShapeKind = kind, ArcClosure = closure, StrokeThicknessMm = 0.5, IsFilled = false });
                using var filled = RenderSingleShape(new RectElement { XMm = 4, YMm = 4, WidthMm = 24, HeightMm = 16, ShapeKind = kind, ArcClosure = closure, StrokeThicknessMm = 0.5, IsFilled = true });
                Assert.Equal(0, CountPixelDifferences(unfilled, filled));
            }

            // 7. Closed Arc modes (Chord / Pie) support fill
            Assert.True(RectElement.ShapeSupportsFill(ShapeKind.Arc, ShapeArcClosure.Chord));
            Assert.True(RectElement.ShapeSupportsFill(ShapeKind.Arc, ShapeArcClosure.Pie));
            using (var pieStroked = RenderSingleShape(new RectElement { XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 20, ShapeKind = ShapeKind.Arc, ArcStartAngleDeg = 0, ArcSweepAngleDeg = 120, ArcClosure = ShapeArcClosure.Pie, IsFilled = false }))
            using (var pieFilled = RenderSingleShape(new RectElement { XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 20, ShapeKind = ShapeKind.Arc, ArcStartAngleDeg = 0, ArcSweepAngleDeg = 120, ArcClosure = ShapeArcClosure.Pie, IsFilled = true }))
            {
                Assert.True(Analyze1bpp(pieFilled).BlackCount > Analyze1bpp(pieStroked).BlackCount * 2);
            }
        }

        [Fact]
        public void TC_SHP_03_GeometryParameterVariations_ProduceObservablePixelDifferences()
        {
            void AssertDiff(string label, RectElement a, RectElement b)
            {
                a.XMm = 4; a.YMm = 4; a.WidthMm = 24; a.HeightMm = 18; a.StrokeThicknessMm = 0.5;
                b.XMm = 4; b.YMm = 4; b.WidthMm = 24; b.HeightMm = 18; b.StrokeThicknessMm = 0.5;
                using var bmpA = RenderSingleShape(a);
                using var bmpB = RenderSingleShape(b);
                var diff = CountPixelDifferences(bmpA, bmpB);
                Assert.True(diff > 0, $"Expected observable pixel difference for {label}.");
            }

            // CornerRadius clamping: huge radius clamps to min(w,h)/2 safely and equals exact half-min
            using (var clamped = RenderSingleShape(new RectElement { XMm = 4, YMm = 4, WidthMm = 24, HeightMm = 16, ShapeKind = ShapeKind.RoundedRectangle, CornerRadiusMm = 999.0, StrokeThicknessMm = 0.5 }))
            using (var halfMin = RenderSingleShape(new RectElement { XMm = 4, YMm = 4, WidthMm = 24, HeightMm = 16, ShapeKind = ShapeKind.RoundedRectangle, CornerRadiusMm = 8.0, StrokeThicknessMm = 0.5 }))
            {
                Assert.Equal(0, CountPixelDifferences(clamped, halfMin));
            }

            AssertDiff("RoundedRectangle CornerRadius", new RectElement { ShapeKind = ShapeKind.RoundedRectangle, CornerRadiusMm = 0 }, new RectElement { ShapeKind = ShapeKind.RoundedRectangle, CornerRadiusMm = 4 });
            AssertDiff("ChamferedRectangle CornerRadius", new RectElement { ShapeKind = ShapeKind.ChamferedRectangle, CornerRadiusMm = 1 }, new RectElement { ShapeKind = ShapeKind.ChamferedRectangle, CornerRadiusMm = 5 });
            AssertDiff("Ring InnerRatio", new RectElement { ShapeKind = ShapeKind.Ring, InnerRatio = 0.25 }, new RectElement { ShapeKind = ShapeKind.Ring, InnerRatio = 0.75 });
            AssertDiff("Trapezoid AdjustRatio1", new RectElement { ShapeKind = ShapeKind.Trapezoid, AdjustRatio1 = 0.05 }, new RectElement { ShapeKind = ShapeKind.Trapezoid, AdjustRatio1 = 0.40 });
            AssertDiff("Parallelogram AdjustRatio1", new RectElement { ShapeKind = ShapeKind.Parallelogram, AdjustRatio1 = 0.05 }, new RectElement { ShapeKind = ShapeKind.Parallelogram, AdjustRatio1 = 0.40 });
            AssertDiff("Cross AdjustRatio1", new RectElement { ShapeKind = ShapeKind.Cross, AdjustRatio1 = 0.20 }, new RectElement { ShapeKind = ShapeKind.Cross, AdjustRatio1 = 0.70 });
            AssertDiff("Prohibition AdjustRatio1", new RectElement { ShapeKind = ShapeKind.Prohibition, AdjustRatio1 = 0.08, IsFilled = true }, new RectElement { ShapeKind = ShapeKind.Prohibition, AdjustRatio1 = 0.30, IsFilled = true });
            AssertDiff("CornerBrackets AdjustRatio1", new RectElement { ShapeKind = ShapeKind.CornerBrackets, AdjustRatio1 = 0.10 }, new RectElement { ShapeKind = ShapeKind.CornerBrackets, AdjustRatio1 = 0.40 });
            AssertDiff("LineArrow DoubleArrow", new RectElement { ShapeKind = ShapeKind.LineArrow, IsDoubleArrow = false }, new RectElement { ShapeKind = ShapeKind.LineArrow, IsDoubleArrow = true });
            AssertDiff("LineArrow AdjustRatio1/2", new RectElement { ShapeKind = ShapeKind.LineArrow, AdjustRatio1 = 0.15, AdjustRatio2 = 0.25 }, new RectElement { ShapeKind = ShapeKind.LineArrow, AdjustRatio1 = 0.50, AdjustRatio2 = 0.90 });
            AssertDiff("BlockArrow DoubleArrow", new RectElement { ShapeKind = ShapeKind.BlockArrow, IsDoubleArrow = false }, new RectElement { ShapeKind = ShapeKind.BlockArrow, IsDoubleArrow = true });
            AssertDiff("BlockArrow AdjustRatio1/2", new RectElement { ShapeKind = ShapeKind.BlockArrow, AdjustRatio1 = 0.25, AdjustRatio2 = 0.25 }, new RectElement { ShapeKind = ShapeKind.BlockArrow, AdjustRatio1 = 0.75, AdjustRatio2 = 0.60 });
            AssertDiff("RegularPolygon Sides", new RectElement { ShapeKind = ShapeKind.RegularPolygon, Sides = 3 }, new RectElement { ShapeKind = ShapeKind.RegularPolygon, Sides = 8 });
            AssertDiff("Star Sides", new RectElement { ShapeKind = ShapeKind.Star, Sides = 5 }, new RectElement { ShapeKind = ShapeKind.Star, Sides = 8 });
            AssertDiff("Star InnerRatio", new RectElement { ShapeKind = ShapeKind.Star, InnerRatio = 0.20 }, new RectElement { ShapeKind = ShapeKind.Star, InnerRatio = 0.75 });
            AssertDiff("Arc StartAngle", new RectElement { ShapeKind = ShapeKind.Arc, ArcStartAngleDeg = 0, ArcSweepAngleDeg = 120 }, new RectElement { ShapeKind = ShapeKind.Arc, ArcStartAngleDeg = 90, ArcSweepAngleDeg = 120 });
            AssertDiff("Arc SweepAngle", new RectElement { ShapeKind = ShapeKind.Arc, ArcStartAngleDeg = 0, ArcSweepAngleDeg = 90 }, new RectElement { ShapeKind = ShapeKind.Arc, ArcStartAngleDeg = 0, ArcSweepAngleDeg = 270 });
            AssertDiff("Arc Closure Open vs Pie", new RectElement { ShapeKind = ShapeKind.Arc, ArcClosure = ShapeArcClosure.Open, ArcSweepAngleDeg = 120 }, new RectElement { ShapeKind = ShapeKind.Arc, ArcClosure = ShapeArcClosure.Pie, ArcSweepAngleDeg = 120 });
        }

        [Fact]
        public async Task TC_SHP_03_InvalidShapeInPipeline_BlocksSubmitAndPreservesSerialProgress()
        {
            var dir = Path.Combine(Path.GetTempPath(), "labelcraft-shp03-pipe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(dir, "invalid_shape_serial.albl");
                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "BadShapeSerial",
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField
                            {
                                Id = "f_sn",
                                DisplayName = "流水号",
                                SourceType = FieldSourceType.SerialNumber,
                                SerialRule = new SerialRule { Prefix = "S-", DigitLength = 4, InitialStart = 1 }
                            }
                        },
                        Elements = new List<LabelElement>
                        {
                            new RectElement
                            {
                                Id = "bad_ring",
                                Name = "非法圆环",
                                XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 20,
                                ShapeKind = ShapeKind.Ring,
                                InnerRatio = 0.99 // invalid > 0.90
                            }
                        }
                    },
                    RuntimeState = new TemplateRuntimeState
                    {
                        SerialProgressMap = new Dictionary<string, SerialProgress>
                        {
                            ["f_sn"] = new SerialProgress { LastUsedNumber = 50, RulePrefixSnapshot = "S-", RuleDigitLengthSnapshot = 4 }
                        }
                    }
                };
                await repo.SaveTemplateAsync(tplPath, loaded, ct: TestContext.Current.CancellationToken);

                var backend = new FakeBackend();
                var pipeline = new PrintPipeline(repo, new CrossProcessTemplateLockProvider(), backend: backend);
                var result = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "TestPrinter",
                    Plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.SerialIncrement,
                        SerialCount = 3,
                        CopiesPerSerial = 1
                    }
                }, TestContext.Current.CancellationToken);

                Assert.False(result.Submitted);
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, result.ErrorCode);
                Assert.False(result.SerialProgressPersisted);
                Assert.Equal(0, backend.SubmitCalls);

                var reloaded = await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken);
                Assert.Equal(50, reloaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void TC_SHP_07_ZplCommandGenerator_NativeGbGcGe_AndGfaPixelEquivalence()
        {
            var zplGen = new ZplCommandGenerator();
            var cap = new PrinterCapability { Dpi = 203 };

            string GenerateSingleZpl(RectElement shape)
            {
                var tpl = new LabelTemplate
                {
                    Name = "ZplShapeTest",
                    Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40, Columns = 1 },
                    Elements = new List<LabelElement> { shape }
                };
                var job = new PrintJobContext
                {
                    Template = tpl,
                    TargetDpi = 203,
                    Rows = new List<PrintRow> { new PrintRow { RowIndex = 0, Slots = new[] { new ExpandedLabelData() } } }
                };
                return Encoding.UTF8.GetString(zplGen.GenerateJob(job, cap));
            }

            // 1. Solid Rectangle -> ^GB with exact DPI dot dimensions and stroke thickness
            var rectEl = new RectElement { XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 12, ShapeKind = ShapeKind.Rectangle, StrokeThicknessMm = 0.5 };
            var zplRect = GenerateSingleZpl(rectEl);
            var rx = SkiaLabelRenderer.MmToDots(4, 203);
            var ry = SkiaLabelRenderer.MmToDots(4, 203);
            var rw = SkiaLabelRenderer.MmToDots(20, 203);
            var rh = SkiaLabelRenderer.MmToDots(12, 203);
            var rt = Math.Max(1, SkiaLabelRenderer.MmToDots(0.5, 203));
            Assert.Contains($"^FO{rx},{ry}^GB{rw},{rh},{rt}^FS", zplRect);
            Assert.DoesNotContain("^GFA", zplRect);

            // 1b. Solid Filled Rectangle -> ^GB with thickness = min(w, h)
            var filledRectEl = new RectElement { XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 12, ShapeKind = ShapeKind.Rectangle, IsFilled = true, StrokeThicknessMm = 0.5 };
            var zplFilledRect = GenerateSingleZpl(filledRectEl);
            Assert.Contains($"^FO{rx},{ry}^GB{rw},{rh},{Math.Min(rw, rh)},B,0^FS", zplFilledRect);
            Assert.DoesNotContain("^GFA", zplFilledRect);

            // 2. Solid RoundedRectangle -> ^GB with exact DPI dots and rounding factor 1..8
            var roundEl = new RectElement { XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 12, ShapeKind = ShapeKind.RoundedRectangle, CornerRadiusMm = 3.0, StrokeThicknessMm = 0.5 };
            var zplRound = GenerateSingleZpl(roundEl);
            Assert.Matches($@"\^FO{rx},{ry}\^GB{rw},{rh},{rt},B,[1-8]\^FS", zplRound);
            Assert.DoesNotContain("^GFA", zplRound);

            // 3. Solid Circle (w == h) -> ^GC with exact diameter and thickness
            var circleEl = new RectElement { XMm = 4, YMm = 4, WidthMm = 16, HeightMm = 16, ShapeKind = ShapeKind.Ellipse, StrokeThicknessMm = 0.5 };
            var cd = SkiaLabelRenderer.MmToDots(16, 203);
            var zplCircle = GenerateSingleZpl(circleEl);
            Assert.Contains($"^FO{rx},{ry}^GC{cd},{rt},B^FS", zplCircle);
            Assert.DoesNotContain("^GFA", zplCircle);

            // 4. Solid Filled Ellipse (w != h) -> ^GE with exact width, height, and fill thickness
            var ellipseEl = new RectElement { XMm = 4, YMm = 4, WidthMm = 24, HeightMm = 14, ShapeKind = ShapeKind.Ellipse, IsFilled = true, StrokeThicknessMm = 0.5 };
            var ew = SkiaLabelRenderer.MmToDots(24, 203);
            var eh = SkiaLabelRenderer.MmToDots(14, 203);
            var zplEllipse = GenerateSingleZpl(ellipseEl);
            Assert.Contains($"^FO{rx},{ry}^GE{ew},{eh},{Math.Min(ew, eh)},B^FS", zplEllipse);
            Assert.DoesNotContain("^GFA", zplEllipse);

            // 5. Dashed Rectangle & Dashed Ellipse -> ^GFA
            var dashedRect = new RectElement { XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 12, ShapeKind = ShapeKind.Rectangle, DashStyle = ShapeDashStyle.Dash, StrokeThicknessMm = 0.5 };
            var zplDashed = GenerateSingleZpl(dashedRect);
            Assert.Contains("^GFA,", zplDashed);
            Assert.DoesNotContain("^GB", zplDashed);

            // 6. ALL 15 non-native shapes + dashed Rectangle/Ellipse + rotated shapes -> ^GFA pixel-for-pixel identical to SkiaLabelRenderer.RenderShapeElement1bpp
            var complexShapes = new List<RectElement>
            {
                dashedRect,
                new RectElement { XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 14, ShapeKind = ShapeKind.Ellipse, DashStyle = ShapeDashStyle.Dot, StrokeThicknessMm = 0.5 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 18, HeightMm = 14, ShapeKind = ShapeKind.ChamferedRectangle, CornerRadiusMm = 2.5, StrokeThicknessMm = 0.4 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 16, HeightMm = 16, ShapeKind = ShapeKind.Ring, IsFilled = true, InnerRatio = 0.5, StrokeThicknessMm = 0.3 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 18, HeightMm = 14, ShapeKind = ShapeKind.IsoscelesTriangle, StrokeThicknessMm = 0.4 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 18, HeightMm = 14, ShapeKind = ShapeKind.RightTriangle, Rotation = RotationDegrees.Deg180, StrokeThicknessMm = 0.4 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 14, ShapeKind = ShapeKind.Trapezoid, AdjustRatio1 = 0.25, StrokeThicknessMm = 0.4 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 14, ShapeKind = ShapeKind.Parallelogram, AdjustRatio1 = 0.2, StrokeThicknessMm = 0.4 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 16, HeightMm = 16, ShapeKind = ShapeKind.Cross, IsFilled = true, StrokeThicknessMm = 0.3 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 16, HeightMm = 16, ShapeKind = ShapeKind.Prohibition, IsFilled = true, StrokeThicknessMm = 0.3 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 14, ShapeKind = ShapeKind.CornerBrackets, StrokeThicknessMm = 0.4 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 22, HeightMm = 12, ShapeKind = ShapeKind.LineArrow, IsDoubleArrow = true, Rotation = RotationDegrees.Deg270, StrokeThicknessMm = 0.4 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 22, HeightMm = 14, ShapeKind = ShapeKind.BlockArrow, IsFilled = true, Rotation = RotationDegrees.Deg90, StrokeThicknessMm = 0.3 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 18, HeightMm = 14, ShapeKind = ShapeKind.Arc, ArcStartAngleDeg = 180, ArcSweepAngleDeg = 180, ArcClosure = ShapeArcClosure.Pie, IsFilled = true, StrokeThicknessMm = 0.3 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 16, HeightMm = 16, ShapeKind = ShapeKind.Diamond, StrokeThicknessMm = 0.4 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 18, HeightMm = 18, ShapeKind = ShapeKind.RegularPolygon, Sides = 6, StrokeThicknessMm = 0.4 },
                new RectElement { XMm = 4, YMm = 4, WidthMm = 18, HeightMm = 18, ShapeKind = ShapeKind.Star, Sides = 5, DashStyle = ShapeDashStyle.DashDot, StrokeThicknessMm = 0.5 }
            };

            foreach (var shape in complexShapes)
            {
                var zpl = GenerateSingleZpl(shape);
                var match = Regex.Match(zpl, @"\^GFA,(\d+),(\d+),(\d+),([0-9A-F]+)\^FS");
                Assert.True(match.Success, $"Expected ^GFA for {shape.ShapeKind}/{shape.DashStyle}, got: {zpl}");

                var totalBytes = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                var bytesPerRow = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
                var hex = match.Groups[4].Value;
                Assert.Equal(totalBytes * 2, hex.Length);

                using var expected = SkiaLabelRenderer.RenderShapeElement1bpp(shape, 203);
                Assert.Equal((expected.Width + 7) / 8, bytesPerRow);
                Assert.Equal(bytesPerRow * expected.Height, totalBytes);

                // Decode ^GFA bits and verify 100% pixel match
                for (var py = 0; py < expected.Height; py++)
                {
                    for (var px = 0; px < expected.Width; px++)
                    {
                        var byteIndex = (py * bytesPerRow) + (px / 8);
                        var b = Convert.ToByte(hex.Substring(byteIndex * 2, 2), 16);
                        var isBitSet = (b & (0x80 >> (px % 8))) != 0;
                        var expectedBlack = expected.GetPixel(px, py) == SKColors.Black;
                        Assert.Equal(expectedBlack, isBitSet);
                    }
                }
            }
        }

        [Fact]
        public async Task TC_SHP_08_Net10Sdk_V4ShapeTemplate_LoadsValidatesAndPrintsHeadless()
        {
            var dir = Path.Combine(Path.GetTempPath(), "labelcraft-shp08-net10-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(dir, "sdk_v4_shapes.albl");
                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "SDK_V4_Shapes",
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        Elements = new List<LabelElement>
                        {
                            new RectElement { Id = "s1", XMm = 2, YMm = 2, WidthMm = 14, HeightMm = 14, ShapeKind = ShapeKind.Ring, IsFilled = true, InnerRatio = 0.5 },
                            new RectElement { Id = "s2", XMm = 20, YMm = 2, WidthMm = 18, HeightMm = 12, ShapeKind = ShapeKind.BlockArrow, IsDoubleArrow = true, DashStyle = ShapeDashStyle.Dash },
                            new RectElement { Id = "s3", XMm = 42, YMm = 2, WidthMm = 14, HeightMm = 14, ShapeKind = ShapeKind.Prohibition, IsFilled = true },
                            new RectElement { Id = "s4", XMm = 60, YMm = 2, WidthMm = 14, HeightMm = 14, ShapeKind = ShapeKind.Star, Sides = 6, Rotation = RotationDegrees.Deg90 }
                        }
                    }
                };
                await repo.SaveTemplateAsync(tplPath, loaded, ct: TestContext.Current.CancellationToken);

                var reopened = await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken);
                Assert.Equal(4, reopened.Manifest.SchemaVersion);

                var backend = new FakeBackend();
                using var client = new LabelCraftClient(repo, new CrossProcessTemplateLockProvider(), backend);
                var printRes = await client.PrintAsync(new SdkPrintRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "TestPrinter",
                    Quantity = 1
                }, ct: TestContext.Current.CancellationToken);

                Assert.True(printRes.Submitted, printRes.ErrorMessage);
                Assert.Equal(1, printRes.TotalLabelsSubmitted);
                Assert.Equal(1, backend.SubmitCalls);

                // Cross-framework pixel-for-pixel equivalence matrix:
                // All 18 ShapeKind x 3 styles (Solid outline, Dashed outline, Filled solid where supported) x all 4 rotations (0/90/180/270)
                var matrixHash = ComputeCrossFramework1bppMatrixSha256();
                Assert.Equal(CrossFramework1bppMatrixExpectedSha256, matrixHash);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public async Task TC_SHP_04_HandCraftedLegacyV1V2V3Borders_RenderPixelIdenticalToCurrentRectangle()
        {
            var dir = Path.Combine(Path.GetTempPath(), "labelcraft-shp04-render-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var repo = new AlblTemplateRepository();
                var renderer = new SkiaLabelRenderer();
                var baselineTpl = new LabelTemplate
                {
                    Name = "BaselineRect",
                    Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40, Columns = 1 },
                    Elements = new List<LabelElement>
                    {
                        new RectElement { Id = "r1", Name = "边框 1", XMm = 3, YMm = 3, WidthMm = 54, HeightMm = 34, StrokeThicknessMm = 0.5, CornerRadiusMm = 2.0 }
                    }
                };
                using var baselineBmp = renderer.RenderLabel(baselineTpl, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnMissingFont = false });

                foreach (var ver in new[] { 1, 2, 3 })
                {
                    var path = Path.Combine(dir, $"legacy_render_v{ver}.albl");
                    using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (var archive = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
                    {
                        using (var w = new StreamWriter(archive.CreateEntry("manifest.json").Open(), new UTF8Encoding(false)))
                            w.Write($"{{\"schemaVersion\":{ver},\"templateId\":\"9f8c2a10-3b4e-4d5f-8a11-7e2c9b1d4e6f\"}}");
                        using (var w = new StreamWriter(archive.CreateEntry("template.json").Open(), new UTF8Encoding(false)))
                            w.Write($"{{\"schemaVersion\":{ver},\"name\":\"LegacyRenderV{ver}\",\"page\":{{\"labelWidthMm\":60,\"labelHeightMm\":40,\"columns\":1}},\"fields\":[],\"elements\":[{{\"type\":\"rect\",\"id\":\"r1\",\"name\":\"边框 1\",\"xMm\":3,\"yMm\":3,\"widthMm\":54,\"heightMm\":34,\"strokeThicknessMm\":0.5,\"cornerRadiusMm\":2.0}}]}}");
                        using (var w = new StreamWriter(archive.CreateEntry("runtime-state.json").Open(), new UTF8Encoding(false)))
                            w.Write("{}");
                    }

                    var loaded = await repo.LoadAsync(path, TestContext.Current.CancellationToken);
                    using (var loadedBmp = renderer.RenderLabel(loaded.Template, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnMissingFont = false }))
                    {
                        Assert.Equal(baselineBmp.Width, loadedBmp.Width);
                        Assert.Equal(baselineBmp.Height, loadedBmp.Height);
                        Assert.Equal(baselineBmp.Pixels, loadedBmp.Pixels);
                    }

                    await repo.SaveTemplateAsync(path, loaded, ct: TestContext.Current.CancellationToken);
                    var reopened = await repo.LoadAsync(path, TestContext.Current.CancellationToken);
                    using (var reopenedBmp = renderer.RenderLabel(reopened.Template, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnMissingFont = false }))
                    {
                        Assert.Equal(baselineBmp.Pixels, reopenedBmp.Pixels);
                    }
                }
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        // Shared deterministic 1bpp pixel SHA-256 across net10.0, net472 x64, and net472 x86 (216 bitmaps: 18 shapes x 3 styles x 4 rotations)
        private const string CrossFramework1bppMatrixExpectedSha256 = "1EF8C7EDBA188D44D08E047DE771E45C780EC3550B85412DB54ACC83581D0E50";

        private static string ComputeCrossFramework1bppMatrixSha256()
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            using var ms = new MemoryStream();
            var allKinds = (ShapeKind[])Enum.GetValues(typeof(ShapeKind));
            var rotations = new[] { RotationDegrees.Deg0, RotationDegrees.Deg90, RotationDegrees.Deg180, RotationDegrees.Deg270 };
            var styles = new (ShapeDashStyle Dash, bool Filled)[]
            {
                (ShapeDashStyle.Solid, false),
                (ShapeDashStyle.Dash, false),
                (ShapeDashStyle.Solid, true)
            };

            foreach (var kind in allKinds)
            {
                foreach (var (dash, filled) in styles)
                {
                    foreach (var rot in rotations)
                    {
                        var el = new RectElement
                        {
                            XMm = 2,
                            YMm = 2,
                            WidthMm = 14,
                            HeightMm = 10,
                            ShapeKind = kind,
                            DashStyle = dash,
                            IsFilled = filled && RectElement.ShapeSupportsFill(kind),
                            StrokeThicknessMm = 0.4,
                            CornerRadiusMm = kind == ShapeKind.RoundedRectangle || kind == ShapeKind.ChamferedRectangle ? 1.5 : 0.0,
                            Rotation = rot,
                            IsDoubleArrow = kind == ShapeKind.LineArrow || kind == ShapeKind.BlockArrow
                        };
                        using var bmp = SkiaLabelRenderer.RenderShapeElement1bpp(el, 203);
                        var wBytes = BitConverter.GetBytes(bmp.Width);
                        var hBytes = BitConverter.GetBytes(bmp.Height);
                        ms.Write(wBytes, 0, wBytes.Length);
                        ms.Write(hBytes, 0, hBytes.Length);
                        foreach (var px in bmp.Pixels)
                        {
                            Assert.True(px == SKColors.Black || px == SKColors.White);
                            ms.WriteByte(px == SKColors.Black ? (byte)1 : (byte)0);
                        }
                    }
                }
            }

            return BitConverter.ToString(sha.ComputeHash(ms.ToArray())).Replace("-", string.Empty);
        }

        private sealed class FakeBackend : IPrintBackend
        {
            public int SubmitCalls { get; private set; }
            public string BackendName => "FakeBackend";

            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new PrinterMediaInfo
            {
                PrinterName = printerName,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };

            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new PrinterStatusInfo
            {
                PrinterName = printerName,
                IsOnline = true,
                StatusText = "就绪"
            };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                SubmitCalls++;
                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = true,
                    ErrorCode = LabelCraftErrorCode.None,
                    RowsSubmitted = job.Rows.Count
                });
            }
        }
    }
}
