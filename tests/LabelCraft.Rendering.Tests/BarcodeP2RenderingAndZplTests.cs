using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Barcodes;
using LabelCraft.Sdk;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public sealed class BarcodeP2RenderingAndZplTests
    {
        private readonly ZXingBarcodeEncoder _encoder = new ZXingBarcodeEncoder();
        private readonly SkiaLabelRenderer _renderer = new SkiaLabelRenderer();

        [Fact]
        public void TC_BC_13_SegmentedHri_MultiSegment_Empty_HideFirstMiddleLast_All_None_AndMasterToggle()
        {
            var bc = new BarcodeElement
            {
                Id = "bc_hri",
                Symbology = BarcodeSymbology.Code128,
                ShowHumanReadableText = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "AAA", HriVisible = true },
                    new DataSegment { Value = "", HriVisible = true },
                    new DataSegment { Value = "BBB", HriVisible = true },
                    new DataSegment { Value = "CCC", HriVisible = true }
                }
            };
            var segVals = new[] { "AAA", "", "BBB", "CCC" };
            var fullData = string.Concat(segVals);
            var encoded = _encoder.Encode(bc, fullData);
            Assert.Equal("AAABBBCCC", encoded.EncodedPayload);

            // All selected -> 100% identical to legacy DisplayHriText
            Assert.Equal(encoded.DisplayHriText, BarcodeHriFormatter.FormatDisplayHri(bc, encoded, fullData, segVals));

            // Hide middle
            bc.Segments[2].HriVisible = false;
            Assert.Equal("AAACCC", BarcodeHriFormatter.FormatDisplayHri(bc, encoded, fullData, segVals));

            // Hide first
            bc.Segments[0].HriVisible = false;
            bc.Segments[2].HriVisible = true;
            Assert.Equal("BBBCCC", BarcodeHriFormatter.FormatDisplayHri(bc, encoded, fullData, segVals));

            // Hide last
            bc.Segments[0].HriVisible = true;
            bc.Segments[3].HriVisible = false;
            Assert.Equal("AAABBB", BarcodeHriFormatter.FormatDisplayHri(bc, encoded, fullData, segVals));

            // Hide all -> empty
            foreach (var s in bc.Segments) s.HriVisible = false;
            Assert.Equal(string.Empty, BarcodeHriFormatter.FormatDisplayHri(bc, encoded, fullData, segVals));

            // Master toggle off -> always empty even when all segments visible
            foreach (var s in bc.Segments) s.HriVisible = true;
            bc.ShowHumanReadableText = false;
            Assert.Equal(string.Empty, BarcodeHriFormatter.FormatDisplayHri(bc, encoded, fullData, segVals));
        }

        [Fact]
        public void TC_BC_14_HriFormatInteraction_Code39_Ean13_And_Gs1()
        {
            // 1. Code 39: auto Mod43 check digit + HideCheckDigit + ShowStartStop
            var c39 = new BarcodeElement
            {
                Id = "bc_c39",
                Symbology = BarcodeSymbology.Code39,
                ShowHumanReadableText = true,
                Code39IncludeCheckDigit = true,
                HriShowStartStop = true,
                HriHideCheckDigit = false,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "AB", HriVisible = true },
                    new DataSegment { Value = "12", HriVisible = true }
                }
            };
            var c39Segs = new[] { "AB", "12" };
            var c39Enc = _encoder.Encode(c39, "AB12");
            var checkChar = c39Enc.EncodedPayload[^1];

            // All visible -> *AB12<check>*
            Assert.Equal($"*AB12{checkChar}*", BarcodeHriFormatter.FormatDisplayHri(c39, c39Enc, "AB12", c39Segs));

            // Hide last segment -> auto check digit belongs to last segment, MUST NOT appear! Start/stop still wraps visible segment
            c39.Segments[1].HriVisible = false;
            Assert.Equal("*AB*", BarcodeHriFormatter.FormatDisplayHri(c39, c39Enc, "AB12", c39Segs));

            // Hide first segment, last segment visible -> auto check digit appears because source last segment is visible
            c39.Segments[0].HriVisible = false;
            c39.Segments[1].HriVisible = true;
            Assert.Equal($"*12{checkChar}*", BarcodeHriFormatter.FormatDisplayHri(c39, c39Enc, "AB12", c39Segs));

            // HideCheckDigit = true -> check digit suppressed
            c39.HriHideCheckDigit = true;
            Assert.Equal("*12*", BarcodeHriFormatter.FormatDisplayHri(c39, c39Enc, "AB12", c39Segs));

            // All hidden -> empty (no "**")
            c39.Segments[1].HriVisible = false;
            Assert.Equal(string.Empty, BarcodeHriFormatter.FormatDisplayHri(c39, c39Enc, "AB12", c39Segs));

            // 2. EAN-13 explicit check digit (13 digits): hiding last segment must NOT strip digits from earlier segments
            var eanExplicit = new BarcodeElement
            {
                Id = "bc_ean_exp",
                Symbology = BarcodeSymbology.Ean13,
                ShowHumanReadableText = true,
                HriHideCheckDigit = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "690123", HriVisible = true },
                    new DataSegment { Value = "4567892", HriVisible = false }
                }
            };
            var eanExpSegs = new[] { "690123", "4567892" };
            var eanExpEnc = _encoder.Encode(eanExplicit, "6901234567892");
            // Last segment hidden -> "690123" intact (not "69012"!)
            Assert.Equal("690123", BarcodeHriFormatter.FormatDisplayHri(eanExplicit, eanExpEnc, "6901234567892", eanExpSegs));

            // Now last segment visible, first hidden -> trailing check digit '2' removed, leaving "456789"
            eanExplicit.Segments[0].HriVisible = false;
            eanExplicit.Segments[1].HriVisible = true;
            Assert.Equal("456789", BarcodeHriFormatter.FormatDisplayHri(eanExplicit, eanExpEnc, "6901234567892", eanExpSegs));

            // 3. EAN-13 auto-generated check digit (12 digits input): check digit shown only when last segment visible & !HriHideCheckDigit
            var eanAuto = new BarcodeElement
            {
                Id = "bc_ean_auto",
                Symbology = BarcodeSymbology.Ean13,
                ShowHumanReadableText = true,
                HriHideCheckDigit = false,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "690123", HriVisible = true },
                    new DataSegment { Value = "456789", HriVisible = false }
                }
            };
            var eanAutoSegs = new[] { "690123", "456789" };
            var eanAutoEnc = _encoder.Encode(eanAuto, "690123456789");
            Assert.Equal("690123", BarcodeHriFormatter.FormatDisplayHri(eanAuto, eanAutoEnc, "690123456789", eanAutoSegs));
            eanAuto.Segments[0].HriVisible = false;
            eanAuto.Segments[1].HriVisible = true;
            Assert.Equal("4567892", BarcodeHriFormatter.FormatDisplayHri(eanAuto, eanAutoEnc, "690123456789", eanAutoSegs));

            // 4. GS1-128: complete AI in visible segment formatted; cross-hidden-segment incomplete AI stays verbatim
            var gs1 = new BarcodeElement
            {
                Id = "bc_gs1",
                Symbology = BarcodeSymbology.Gs1_128,
                ShowHumanReadableText = true,
                HriGs1Parentheses = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "0109501", HriVisible = true },      // incomplete AI 01 (split across hidden seg)
                    new DataSegment { Value = "101530003", HriVisible = false },   // hidden remainder of AI 01
                    new DataSegment { Value = "17261231", HriVisible = true }      // complete AI 17
                }
            };
            var gs1Segs = new[] { "0109501", "101530003", "17261231" };
            var gs1Enc = _encoder.Encode(gs1, string.Concat(gs1Segs));
            Assert.Equal("0109501(17)261231", BarcodeHriFormatter.FormatDisplayHri(gs1, gs1Enc, string.Concat(gs1Segs), gs1Segs));

            // When HriGs1Parentheses = false -> no parentheses
            gs1.HriGs1Parentheses = false;
            Assert.Equal("010950117261231", BarcodeHriFormatter.FormatDisplayHri(gs1, gs1Enc, string.Concat(gs1Segs), gs1Segs));

            // 5. GS1-128 variable-length AI crossing hidden segment must stay verbatim (P1-04)
            var gs1VarSplit = new BarcodeElement
            {
                Id = "bc_gs1_var_split",
                Symbology = BarcodeSymbology.Gs1_128,
                ShowHumanReadableText = true,
                HriGs1Parentheses = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "10ABC", HriVisible = true },
                    new DataSegment { Value = "DEF", HriVisible = false }
                }
            };
            var gs1VarSplitSegs = new[] { "10ABC", "DEF" };
            var gs1VarSplitEnc = _encoder.Encode(gs1VarSplit, string.Concat(gs1VarSplitSegs));
            Assert.Equal("10ABC", BarcodeHriFormatter.FormatDisplayHri(gs1VarSplit, gs1VarSplitEnc, string.Concat(gs1VarSplitSegs), gs1VarSplitSegs));

            // Fixed-length AI (01) complete in visible run + variable-length AI (10) crossing into hidden segment
            var gs1Mixed = new BarcodeElement
            {
                Id = "bc_gs1_mixed",
                Symbology = BarcodeSymbology.Gs1_128,
                ShowHumanReadableText = true,
                HriGs1Parentheses = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "0109501101530003", HriVisible = true },
                    new DataSegment { Value = "10ABC", HriVisible = true },
                    new DataSegment { Value = "DEF", HriVisible = false }
                }
            };
            var gs1MixedSegs = new[] { "0109501101530003", "10ABC", "DEF" };
            var gs1MixedEnc = _encoder.Encode(gs1Mixed, string.Concat(gs1MixedSegs));
            Assert.Equal("(01)0950110153000310ABC", BarcodeHriFormatter.FormatDisplayHri(gs1Mixed, gs1MixedEnc, string.Concat(gs1MixedSegs), gs1MixedSegs));

            // Variable-length AI explicitly terminated by FNC1 (\u001D) at end of visible segment -> complete, formatted with parentheses
            var gs1Fnc1End = new BarcodeElement
            {
                Id = "bc_gs1_fnc1_end",
                Symbology = BarcodeSymbology.Gs1_128,
                ShowHumanReadableText = true,
                HriGs1Parentheses = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "10ABC\u001D", HriVisible = true },
                    new DataSegment { Value = "21XYZ", HriVisible = false }
                }
            };
            var gs1Fnc1EndSegs = new[] { "10ABC\u001D", "21XYZ" };
            var gs1Fnc1EndEnc = _encoder.Encode(gs1Fnc1End, string.Concat(gs1Fnc1EndSegs));
            Assert.Equal("(10)ABC", BarcodeHriFormatter.FormatDisplayHri(gs1Fnc1End, gs1Fnc1EndEnc, string.Concat(gs1Fnc1EndSegs), gs1Fnc1EndSegs));

            // Variable-length AI terminated by leading FNC1 (\u001D) at start of following hidden segment -> complete
            var gs1Fnc1Next = new BarcodeElement
            {
                Id = "bc_gs1_fnc1_next",
                Symbology = BarcodeSymbology.Gs1_128,
                ShowHumanReadableText = true,
                HriGs1Parentheses = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "10ABC", HriVisible = true },
                    new DataSegment { Value = "\u001D21XYZ", HriVisible = false }
                }
            };
            var gs1Fnc1NextSegs = new[] { "10ABC", "\u001D21XYZ" };
            var gs1Fnc1NextEnc = _encoder.Encode(gs1Fnc1Next, string.Concat(gs1Fnc1NextSegs));
            Assert.Equal("(10)ABC", BarcodeHriFormatter.FormatDisplayHri(gs1Fnc1Next, gs1Fnc1NextEnc, string.Concat(gs1Fnc1NextSegs), gs1Fnc1NextSegs));

            // R2 P1-04 reverse boundary: leading hidden variable-length AI ("10ABC") without FNC1 continues into visible segment ("21XYZ")
            // Full payload is AI 10 with value "ABC21XYZ" -> visible part "21XYZ" is NOT a standalone AI 21, must remain verbatim "21XYZ"
            var gs1LeadingHidden = new BarcodeElement
            {
                Id = "bc_gs1_leading_hidden",
                Symbology = BarcodeSymbology.Gs1_128,
                ShowHumanReadableText = true,
                HriGs1Parentheses = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "10ABC", HriVisible = false },
                    new DataSegment { Value = "21XYZ", HriVisible = true }
                }
            };
            var gs1LeadingHiddenSegs = new[] { "10ABC", "21XYZ" };
            var gs1LeadingHiddenEnc = _encoder.Encode(gs1LeadingHidden, string.Concat(gs1LeadingHiddenSegs));
            Assert.Equal("21XYZ", BarcodeHriFormatter.FormatDisplayHri(gs1LeadingHidden, gs1LeadingHiddenEnc, string.Concat(gs1LeadingHiddenSegs), gs1LeadingHiddenSegs));

            // Leading hidden variable-length AI explicitly terminated by FNC1 -> following visible AI 21 IS complete and formatted as "(21)XYZ"
            var gs1LeadingHiddenFnc1A = new BarcodeElement
            {
                Id = "bc_gs1_leading_hidden_fnc1_a",
                Symbology = BarcodeSymbology.Gs1_128,
                ShowHumanReadableText = true,
                HriGs1Parentheses = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "10ABC\u001D", HriVisible = false },
                    new DataSegment { Value = "21XYZ", HriVisible = true }
                }
            };
            var gs1LeadingHiddenFnc1ASegs = new[] { "10ABC\u001D", "21XYZ" };
            var gs1LeadingHiddenFnc1AEnc = _encoder.Encode(gs1LeadingHiddenFnc1A, string.Concat(gs1LeadingHiddenFnc1ASegs));
            Assert.Equal("(21)XYZ", BarcodeHriFormatter.FormatDisplayHri(gs1LeadingHiddenFnc1A, gs1LeadingHiddenFnc1AEnc, string.Concat(gs1LeadingHiddenFnc1ASegs), gs1LeadingHiddenFnc1ASegs));

            var gs1LeadingHiddenFnc1B = new BarcodeElement
            {
                Id = "bc_gs1_leading_hidden_fnc1_b",
                Symbology = BarcodeSymbology.Gs1_128,
                ShowHumanReadableText = true,
                HriGs1Parentheses = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "10ABC", HriVisible = false },
                    new DataSegment { Value = "\u001D21XYZ", HriVisible = true }
                }
            };
            var gs1LeadingHiddenFnc1BSegs = new[] { "10ABC", "\u001D21XYZ" };
            var gs1LeadingHiddenFnc1BEnc = _encoder.Encode(gs1LeadingHiddenFnc1B, string.Concat(gs1LeadingHiddenFnc1BSegs));
            Assert.Equal("(21)XYZ", BarcodeHriFormatter.FormatDisplayHri(gs1LeadingHiddenFnc1B, gs1LeadingHiddenFnc1BEnc, string.Concat(gs1LeadingHiddenFnc1BSegs), gs1LeadingHiddenFnc1BSegs));

            // Leading hidden half of fixed-length AI 01 + visible remaining digits + complete visible AI 10 -> "01530003(10)LOT1"
            var gs1LeadingFixedSplit = new BarcodeElement
            {
                Id = "bc_gs1_leading_fixed_split",
                Symbology = BarcodeSymbology.Gs1_128,
                ShowHumanReadableText = true,
                HriGs1Parentheses = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "01095011", HriVisible = false },
                    new DataSegment { Value = "01530003", HriVisible = true },
                    new DataSegment { Value = "10LOT1", HriVisible = true }
                }
            };
            var gs1LeadingFixedSplitSegs = new[] { "01095011", "01530003", "10LOT1" };
            var gs1LeadingFixedSplitEnc = _encoder.Encode(gs1LeadingFixedSplit, string.Concat(gs1LeadingFixedSplitSegs));
            Assert.Equal("01530003(10)LOT1", BarcodeHriFormatter.FormatDisplayHri(gs1LeadingFixedSplit, gs1LeadingFixedSplitEnc, string.Concat(gs1LeadingFixedSplitSegs), gs1LeadingFixedSplitSegs));

            // R3 P1-04 explicit parenthesized input spanning hidden segment:
            // Visible "(10)A" + hidden "BC" -> AI 10 spans hidden segment, strip AI parentheses and keep visible raw "10A"
            var gs1ExplicitSplit = new BarcodeElement
            {
                Id = "bc_gs1_explicit_split",
                Symbology = BarcodeSymbology.Gs1_128,
                ShowHumanReadableText = true,
                HriGs1Parentheses = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "(10)A", HriVisible = true },
                    new DataSegment { Value = "BC", HriVisible = false }
                }
            };
            var gs1ExplicitSplitSegs = new[] { "(10)A", "BC" };
            var gs1ExplicitSplitEnc = _encoder.Encode(gs1ExplicitSplit, string.Concat(gs1ExplicitSplitSegs));
            Assert.Equal("10A", BarcodeHriFormatter.FormatDisplayHri(gs1ExplicitSplit, gs1ExplicitSplitEnc, string.Concat(gs1ExplicitSplitSegs), gs1ExplicitSplitSegs));

            // Explicit complete visible AI "(01)..." followed by split AI "(10)A" + hidden "BC" -> "(01)0950110153000310A"
            var gs1ExplicitMixed = new BarcodeElement
            {
                Id = "bc_gs1_explicit_mixed",
                Symbology = BarcodeSymbology.Gs1_128,
                ShowHumanReadableText = true,
                HriGs1Parentheses = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "(01)09501101530003", HriVisible = true },
                    new DataSegment { Value = "(10)A", HriVisible = true },
                    new DataSegment { Value = "BC", HriVisible = false }
                }
            };
            var gs1ExplicitMixedSegs = new[] { "(01)09501101530003", "(10)A", "BC" };
            var gs1ExplicitMixedEnc = _encoder.Encode(gs1ExplicitMixed, string.Concat(gs1ExplicitMixedSegs));
            Assert.Equal("(01)0950110153000310A", BarcodeHriFormatter.FormatDisplayHri(gs1ExplicitMixed, gs1ExplicitMixedEnc, string.Concat(gs1ExplicitMixedSegs), gs1ExplicitMixedSegs));

            // Explicit hidden AI "(10)AB" followed by complete visible AI "(21)XYZ" -> "(21)XYZ"
            var gs1ExplicitLeadingHidden = new BarcodeElement
            {
                Id = "bc_gs1_explicit_leading_hidden",
                Symbology = BarcodeSymbology.Gs1_128,
                ShowHumanReadableText = true,
                HriGs1Parentheses = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "(10)AB", HriVisible = false },
                    new DataSegment { Value = "(21)XYZ", HriVisible = true }
                }
            };
            var gs1ExplicitLeadingHiddenSegs = new[] { "(10)AB", "(21)XYZ" };
            var gs1ExplicitLeadingHiddenEnc = _encoder.Encode(gs1ExplicitLeadingHidden, string.Concat(gs1ExplicitLeadingHiddenSegs));
            Assert.Equal("(21)XYZ", BarcodeHriFormatter.FormatDisplayHri(gs1ExplicitLeadingHidden, gs1ExplicitLeadingHiddenEnc, string.Concat(gs1ExplicitLeadingHiddenSegs), gs1ExplicitLeadingHiddenSegs));

            // Fail-closed: when hidden segments exist and resolvedSegmentValues is null or count-mismatched, never leak defaultHri
            var secretBc = new BarcodeElement
            {
                Id = "bc_hidden_failclosed",
                Symbology = BarcodeSymbology.Code128,
                ShowHumanReadableText = true,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "PUB-", HriVisible = true },
                    new DataSegment { Value = "SECRET99", HriVisible = false }
                }
            };
            var secretEnc = _encoder.Encode(secretBc, "PUB-SECRET99");
            Assert.Equal(string.Empty, BarcodeHriFormatter.FormatDisplayHri(secretBc, secretEnc, "PUB-SECRET99", null));
            Assert.Equal(string.Empty, BarcodeHriFormatter.FormatDisplayHri(secretBc, secretEnc, "PUB-SECRET99", new[] { "PUB-" }));
            Assert.Equal(string.Empty, BarcodeHriFormatter.FormatDisplayHri(secretBc, secretEnc, "PUB-SECRET99", new[] { "PUB-", "SECRET99", "EXTRA" }));
        }

        [Fact]
        public void TC_BC_15_InvertColors_1D_And_2D_Pure1Bpp_BlackQuietZone_WhiteModules()
        {
            // 1D Code 128 inverted
            var bc1d = new BarcodeElement
            {
                Id = "bc_inv_1d",
                XMm = 5, YMm = 5, WidthMm = 60, HeightMm = 18,
                Symbology = BarcodeSymbology.Code128,
                XDimensionMm = 0.40,
                ShowHumanReadableText = true,
                InvertColors = true,
                Segments = new List<DataSegment> { DataSegment.Fixed("INV123") }
            };
            var tpl1d = new LabelTemplate
            {
                Name = "Inv1D",
                Page = new PageSetup { LabelWidthMm = 70, LabelHeightMm = 35 },
                Elements = new List<LabelElement> { bc1d }
            };
            var data1d = new ExpandedLabelData
            {
                ElementValues = { ["bc_inv_1d"] = "INV123" },
                ElementSegmentValues = { ["bc_inv_1d"] = new[] { "INV123" } }
            };

            using (var bmp = _renderer.RenderLabel(tpl1d, data1d, null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp }))
            {
                AssertPure1bpp(bmp);
                // Sample inside the inverted 1D quiet zone (near left inside barcode bounds) -> must be Black
                var x0 = SkiaLabelRenderer.MmToDots(5, 203);
                var yMid = SkiaLabelRenderer.MmToDots(5 + 9, 203);
                var wPx = SkiaLabelRenderer.MmToDots(60, 203);
                var blackCount = 0;
                var whiteCount = 0;
                for (var x = x0; x < x0 + wPx; x++)
                {
                    var p = bmp.GetPixel(x, yMid);
                    if (p == SKColors.Black) blackCount++;
                    else if (p == SKColors.White) whiteCount++;
                }
                Assert.True(blackCount > 40, $"Expected inverted black quiet zone + spaces, got {blackCount}");
                Assert.True(whiteCount > 20, $"Expected inverted white bars, got {whiteCount}");
            }

            // 2D QR Code inverted
            var bc2d = new BarcodeElement
            {
                Id = "bc_inv_2d",
                XMm = 5, YMm = 5, WidthMm = 25, HeightMm = 25,
                Symbology = BarcodeSymbology.QrCode,
                XDimensionMm = 0.50,
                ShowHumanReadableText = false,
                InvertColors = true,
                Segments = new List<DataSegment> { DataSegment.Fixed("LABELCRAFT-QR") }
            };
            var tpl2d = new LabelTemplate
            {
                Name = "Inv2D",
                Page = new PageSetup { LabelWidthMm = 35, LabelHeightMm = 35 },
                Elements = new List<LabelElement> { bc2d }
            };
            var data2d = new ExpandedLabelData
            {
                ElementValues = { ["bc_inv_2d"] = "LABELCRAFT-QR" },
                ElementSegmentValues = { ["bc_inv_2d"] = new[] { "LABELCRAFT-QR" } }
            };

            using (var bmp = _renderer.RenderLabel(tpl2d, data2d, null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp }))
            {
                AssertPure1bpp(bmp);
                // Find bounding box of black pixels (the inverted protection box)
                FindBlackBounds(bmp, out var minX, out var maxX, out var minY, out var maxY);
                Assert.True(maxX > minX + 40 && maxY > minY + 40);
                // All 4 corner pixels of the protection box (in the quiet zone) MUST be pure Black!
                Assert.Equal(SKColors.Black, bmp.GetPixel(minX, minY));
                Assert.Equal(SKColors.Black, bmp.GetPixel(maxX, minY));
                Assert.Equal(SKColors.Black, bmp.GetPixel(minX, maxY));
                Assert.Equal(SKColors.Black, bmp.GetPixel(maxX, maxY));
                // Inside the QR finder pattern area, there must be White modules
                var interiorWhite = 0;
                for (var y = minY + 8; y <= maxY - 8; y++)
                {
                    for (var x = minX + 8; x <= maxX - 8; x++)
                    {
                        if (bmp.GetPixel(x, y) == SKColors.White) interiorWhite++;
                    }
                }
                Assert.True(interiorWhite > 100);
            }
        }

        [Theory]
        [InlineData(203, 0.50)] // modulePx = 4
        [InlineData(300, 0.42)] // modulePx = 5
        public void TC_BC_16_Bwr_LeftRightSplit_OuterWidthConstant_And_UnderflowRejected(int dpi, double xDimMm)
        {
            var modulePx = SkiaLabelRenderer.MmToDots(xDimMm, dpi);
            Assert.True(modulePx >= 4);

            int[] bwrValues = { 0, 1, 2, 3 };
            List<(int Start, int Width)>? baselineRuns = null;

            foreach (var bwr in bwrValues)
            {
                var bc = new BarcodeElement
                {
                    Id = "bc_bwr",
                    XMm = 2, YMm = 2, WidthMm = 80, HeightMm = 15,
                    Symbology = BarcodeSymbology.Code128,
                    XDimensionMm = xDimMm,
                    ShowHumanReadableText = false,
                    BarWidthReductionDots = bwr,
                    Segments = new List<DataSegment> { DataSegment.Fixed("123456") }
                };
                var tpl = new LabelTemplate
                {
                    Name = "BWR",
                    Page = new PageSetup { LabelWidthMm = 90, LabelHeightMm = 25 },
                    Elements = new List<LabelElement> { bc }
                };
                var data = new ExpandedLabelData
                {
                    ElementValues = { ["bc_bwr"] = "123456" },
                    ElementSegmentValues = { ["bc_bwr"] = new[] { "123456" } }
                };

                using var bmp = _renderer.RenderLabel(tpl, data, null, new RenderOptions { Dpi = dpi, Mode = RenderMode.Print1bpp });
                AssertPure1bpp(bmp);
                var yMid = SkiaLabelRenderer.MmToDots(2 + 7.5, dpi);
                var runs = ExtractBlackHorizontalRuns(bmp, yMid);
                Assert.True(runs.Count > 10);

                if (bwr == 0)
                {
                    baselineRuns = runs;
                }
                else
                {
                    Assert.Equal(baselineRuns!.Count, runs.Count);
                    var expectedLeftTrim = bwr / 2;
                    for (var i = 0; i < runs.Count; i++)
                    {
                        Assert.Equal(baselineRuns[i].Start + expectedLeftTrim, runs[i].Start);
                        Assert.Equal(baselineRuns[i].Width - bwr, runs[i].Width);
                        Assert.True(runs[i].Width >= 1);
                    }
                }
            }

            // BWR == modulePx (leaves 0 dots on narrowest bar) -> must throw BarcodeTooSmall!
            var tooMuchBwr = new BarcodeElement
            {
                Id = "bc_bwr_fail",
                XMm = 2, YMm = 2, WidthMm = 80, HeightMm = 15,
                Symbology = BarcodeSymbology.Code128,
                XDimensionMm = xDimMm,
                ShowHumanReadableText = false,
                BarWidthReductionDots = modulePx,
                Segments = new List<DataSegment> { DataSegment.Fixed("123456") }
            };
            var tplFail = new LabelTemplate
            {
                Name = "BWRFail",
                Page = new PageSetup { LabelWidthMm = 90, LabelHeightMm = 25 },
                Elements = new List<LabelElement> { tooMuchBwr }
            };
            var ex = Assert.Throws<LabelCraftException>(() =>
                _renderer.RenderLabel(tplFail, new ExpandedLabelData { ElementValues = { ["bc_bwr_fail"] = "123456" } }, null, new RenderOptions { Dpi = dpi, Mode = RenderMode.Print1bpp }));
            Assert.Equal(LabelCraftErrorCode.BarcodeTooSmall, ex.ErrorCode);
        }

        [Fact]
        public void TC_BC_16_Bwr_EnforcesMin1DDotsPerModuleThresholdAfterReduction()
        {
            var opts = new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Print1bpp,
                ClarityThresholds = new BarcodeClarityThresholds { Min1DDotsPerModule = 2.0 }
            };

            // 0.26 mm @ 203 DPI -> exactDots = 2.078 >= 2.0, modulePx = 2; BWR = 1 leaves 1 dot < Min1DDotsPerModule(2) -> BarcodeTooSmall
            var bcFail = new BarcodeElement
            {
                Id = "bc_bwr_min2_fail",
                XMm = 2, YMm = 2, WidthMm = 80, HeightMm = 15,
                Symbology = BarcodeSymbology.Code128,
                XDimensionMm = 0.26,
                ShowHumanReadableText = false,
                BarWidthReductionDots = 1,
                Segments = new List<DataSegment> { DataSegment.Fixed("123456") }
            };
            Assert.Equal(2, SkiaLabelRenderer.MmToDots(bcFail.XDimensionMm.Value, 203));
            var tplFail = new LabelTemplate
            {
                Name = "BWRMin2Fail",
                Page = new PageSetup { LabelWidthMm = 90, LabelHeightMm = 25 },
                Elements = new List<LabelElement> { bcFail }
            };
            var ex = Assert.Throws<LabelCraftException>(() =>
                _renderer.RenderLabel(tplFail, new ExpandedLabelData { ElementValues = { ["bc_bwr_min2_fail"] = "123456" } }, null, opts));
            Assert.Equal(LabelCraftErrorCode.BarcodeTooSmall, ex.ErrorCode);
            Assert.Contains("BWR=1", ex.Message);

            // 0.38 mm @ 203 DPI -> exactDots = 3.037 >= 2.0, modulePx = 3; BWR = 1 leaves 2 dots >= Min1DDotsPerModule(2) -> passes
            var bcPass = new BarcodeElement
            {
                Id = "bc_bwr_min2_pass",
                XMm = 2, YMm = 2, WidthMm = 80, HeightMm = 15,
                Symbology = BarcodeSymbology.Code128,
                XDimensionMm = 0.38,
                ShowHumanReadableText = false,
                BarWidthReductionDots = 1,
                Segments = new List<DataSegment> { DataSegment.Fixed("123456") }
            };
            Assert.Equal(3, SkiaLabelRenderer.MmToDots(bcPass.XDimensionMm.Value, 203));
            var tplPass = new LabelTemplate
            {
                Name = "BWRMin2Pass",
                Page = new PageSetup { LabelWidthMm = 90, LabelHeightMm = 25 },
                Elements = new List<LabelElement> { bcPass }
            };
            using var bmp = _renderer.RenderLabel(tplPass, new ExpandedLabelData { ElementValues = { ["bc_bwr_min2_pass"] = "123456" } }, null, opts);
            AssertPure1bpp(bmp);
        }

        [Fact]
        public void TC_BC_17_Border_AllDashStyles_PaddingIsolation_OverflowBlocked_And_ZeroDriftLegacy()
        {
            // 1. All 4 dash styles + rounded corners + padding + invert isolation
            foreach (var style in new[] { ShapeDashStyle.Solid, ShapeDashStyle.Dash, ShapeDashStyle.Dot, ShapeDashStyle.DashDot })
            {
                var bc = new BarcodeElement
                {
                    Id = "bc_border",
                    XMm = 4, YMm = 4, WidthMm = 68, HeightMm = 28,
                    Symbology = BarcodeSymbology.Code128,
                    XDimensionMm = 0.30,
                    ShowHumanReadableText = true,
                    InvertColors = true,
                    BorderEnabled = true,
                    BorderWidthMm = 0.5,
                    BorderDashStyle = style,
                    BorderCornerRadiusMm = 2.0,
                    BorderPaddingMm = 2.0,
                    Segments = new List<DataSegment> { DataSegment.Fixed("BORDER1") }
                };
                var tpl = new LabelTemplate
                {
                    Name = "Border",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 40 },
                    Elements = new List<LabelElement> { bc }
                };
                var data = new ExpandedLabelData
                {
                    ElementValues = { ["bc_border"] = "BORDER1" },
                    ElementSegmentValues = { ["bc_border"] = new[] { "BORDER1" } }
                };

                using var bmp = _renderer.RenderLabel(tpl, data, null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp });
                AssertPure1bpp(bmp);

                // Verify white padding separates black border from black inverted quiet zone
                var xOrigin = SkiaLabelRenderer.MmToDots(4, 203);
                var yOrigin = SkiaLabelRenderer.MmToDots(4, 203);
                var strokePx = Math.Max(1, SkiaLabelRenderer.MmToDots(0.5, 203));
                var padPx = SkiaLabelRenderer.MmToDots(2.0, 203);
                // Pixel inside top padding strip (between border inner edge and content top) MUST be White!
                var padSampleY = yOrigin + strokePx + (padPx / 2);
                var padSampleX = xOrigin + SkiaLabelRenderer.MmToDots(34, 203);
                Assert.Equal(SKColors.White, bmp.GetPixel(padSampleX, padSampleY));
            }

            // 2. Insufficient space for border + padding + quiet zone -> throws BarcodeTooSmall (no clipping)
            var tightBc = new BarcodeElement
            {
                Id = "bc_tight",
                XMm = 2, YMm = 2, WidthMm = 20, HeightMm = 12,
                Symbology = BarcodeSymbology.Code128,
                XDimensionMm = 0.30,
                ShowHumanReadableText = true,
                BorderEnabled = true,
                BorderWidthMm = 1.0,
                BorderPaddingMm = 3.0,
                Segments = new List<DataSegment> { DataSegment.Fixed("TOO-WIDE-FOR-BOX") }
            };
            var tightTpl = new LabelTemplate
            {
                Name = "Tight",
                Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 25 },
                Elements = new List<LabelElement> { tightBc }
            };
            var exTooSmall = Assert.Throws<LabelCraftException>(() =>
                _renderer.RenderLabel(tightTpl, new ExpandedLabelData { ElementValues = { ["bc_tight"] = "TOO-WIDE-FOR-BOX" } }, null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp }));
            Assert.Equal(LabelCraftErrorCode.BarcodeTooSmall, exTooSmall.ErrorCode);

            // 3. BarcodeLayoutCalculator includes border + padding in NaturalWidthMm
            var baseBc = new BarcodeElement
            {
                Id = "bc_calc",
                Symbology = BarcodeSymbology.Code128,
                XDimensionMm = 0.30,
                HeightMm = 15,
                Segments = new List<DataSegment> { DataSegment.Fixed("12345678") }
            };
            var mNoBorder = BarcodeLayoutCalculator.CalculateLayout(baseBc, "12345678");
            baseBc.BorderEnabled = true;
            baseBc.BorderWidthMm = 0.5;
            baseBc.BorderPaddingMm = 1.5;
            var mWithBorder = BarcodeLayoutCalculator.CalculateLayout(baseBc, "12345678");
            Assert.Equal(Math.Round(mNoBorder.NaturalWidthMm + 4.0, 2), mWithBorder.NaturalWidthMm, 2);
        }

        [Fact]
        public async Task TC_BC_20_ZplNative_Vs_GfaFallback_And_SdkNet10Consistency()
        {
            var zplGen = new ZplCommandGenerator();
            var cap = new PrinterCapability { Dpi = 203 };

            // 0. Default Raster1Bpp plain Code128 and QR Code MUST ALWAYS emit ^GFA and never ^BC/^BQ (P1-01, TC-BC-18)
            var rasterPlain1d = new BarcodeElement
            {
                Id = "bc_raster_plain_1d",
                XMm = 5, YMm = 5, WidthMm = 50, HeightMm = 15,
                Symbology = BarcodeSymbology.Code128,
                XDimensionMm = 0.35,
                ShowHumanReadableText = true,
                Segments = new List<DataSegment> { DataSegment.Fixed("RASTER123") }
            };
            Assert.Equal(BarcodePrintMethod.Raster1Bpp, rasterPlain1d.PrintMethod);
            var zplRaster1d = Encoding.UTF8.GetString(zplGen.GenerateJob(BuildSingleRowJob(rasterPlain1d, "RASTER123"), cap));
            Assert.Contains("^GFA,", zplRaster1d);
            Assert.DoesNotContain("^BC", zplRaster1d);

            var rasterPlainQr = new BarcodeElement
            {
                Id = "bc_raster_plain_qr",
                XMm = 5, YMm = 5, WidthMm = 20, HeightMm = 20,
                Symbology = BarcodeSymbology.QrCode,
                XDimensionMm = 0.40,
                ShowHumanReadableText = false,
                Segments = new List<DataSegment> { DataSegment.Fixed("RASTER-QR") }
            };
            var zplRasterQr = Encoding.UTF8.GetString(zplGen.GenerateJob(BuildSingleRowJob(rasterPlainQr, "RASTER-QR"), cap));
            Assert.Contains("^GFA,", zplRasterQr);
            Assert.DoesNotContain("^BQ", zplRasterQr);

            // 1. Plain Code128 with Native -> emits native ^BC
            var nativePlain = new BarcodeElement
            {
                Id = "bc_native_ok",
                XMm = 5, YMm = 5, WidthMm = 50, HeightMm = 15,
                Symbology = BarcodeSymbology.Code128,
                XDimensionMm = 0.35,
                ShowHumanReadableText = true,
                PrintMethod = BarcodePrintMethod.Native,
                Segments = new List<DataSegment> { DataSegment.Fixed("NATIVE123") }
            };
            Assert.True(ZplCommandGenerator.CanUseNativeBarcodeCommand(nativePlain, out _));
            var zplNative = Encoding.UTF8.GetString(zplGen.GenerateJob(BuildSingleRowJob(nativePlain, "NATIVE123"), cap));
            Assert.Contains("^BCN,", zplNative);
            Assert.DoesNotContain("^GFA,", zplNative);

            // 1b. Native with custom HriFontFamily or HriFontSizePt when HRI enabled -> falls back to ^GFA; when HRI disabled -> native ^BC (P1-02)
            var nativeCustomFont = new BarcodeElement
            {
                Id = "bc_native_hri_font",
                XMm = 5, YMm = 5, WidthMm = 50, HeightMm = 15,
                Symbology = BarcodeSymbology.Code128,
                XDimensionMm = 0.35,
                ShowHumanReadableText = true,
                HriFontFamily = "Consolas",
                PrintMethod = BarcodePrintMethod.Native,
                Segments = new List<DataSegment> { DataSegment.Fixed("FONT123") }
            };
            Assert.False(ZplCommandGenerator.CanUseNativeBarcodeCommand(nativeCustomFont, out var fontReason));
            Assert.False(string.IsNullOrWhiteSpace(fontReason));
            var zplCustomFont = Encoding.UTF8.GetString(zplGen.GenerateJob(BuildSingleRowJob(nativeCustomFont, "FONT123"), cap));
            Assert.Contains("^GFA,", zplCustomFont);
            Assert.DoesNotContain("^BC", zplCustomFont);

            var nativeCustomSize = new BarcodeElement
            {
                Id = "bc_native_hri_size",
                XMm = 5, YMm = 5, WidthMm = 50, HeightMm = 15,
                Symbology = BarcodeSymbology.Code128,
                XDimensionMm = 0.35,
                ShowHumanReadableText = true,
                HriFontSizePt = 12.0,
                PrintMethod = BarcodePrintMethod.Native,
                Segments = new List<DataSegment> { DataSegment.Fixed("SIZE123") }
            };
            Assert.False(ZplCommandGenerator.CanUseNativeBarcodeCommand(nativeCustomSize, out var sizeReason));
            Assert.False(string.IsNullOrWhiteSpace(sizeReason));
            var zplCustomSize = Encoding.UTF8.GetString(zplGen.GenerateJob(BuildSingleRowJob(nativeCustomSize, "SIZE123"), cap));
            Assert.Contains("^GFA,", zplCustomSize);
            Assert.DoesNotContain("^BC", zplCustomSize);

            var nativeCustomHriDisabled = new BarcodeElement
            {
                Id = "bc_native_hri_off",
                XMm = 5, YMm = 5, WidthMm = 50, HeightMm = 15,
                Symbology = BarcodeSymbology.Code128,
                XDimensionMm = 0.35,
                ShowHumanReadableText = false,
                HriFontFamily = "Consolas",
                HriFontSizePt = 12.0,
                PrintMethod = BarcodePrintMethod.Native,
                Segments = new List<DataSegment> { DataSegment.Fixed("NOHRI123") }
            };
            Assert.True(ZplCommandGenerator.CanUseNativeBarcodeCommand(nativeCustomHriDisabled, out _));
            var zplHriOff = Encoding.UTF8.GetString(zplGen.GenerateJob(BuildSingleRowJob(nativeCustomHriDisabled, "NOHRI123"), cap));
            Assert.Contains("^BCN,", zplHriOff);
            Assert.DoesNotContain("^GFA,", zplHriOff);

            // 2. Native with InvertColors -> falls back to whole-object ^GFA
            var nativeInv = new BarcodeElement
            {
                Id = "bc_native_inv",
                XMm = 5, YMm = 5, WidthMm = 60, HeightMm = 18,
                Symbology = BarcodeSymbology.Code128,
                XDimensionMm = 0.35,
                ShowHumanReadableText = true,
                InvertColors = true,
                PrintMethod = BarcodePrintMethod.Native,
                Segments = new List<DataSegment> { DataSegment.Fixed("INV123") }
            };
            Assert.False(ZplCommandGenerator.CanUseNativeBarcodeCommand(nativeInv, out var invReason));
            Assert.False(string.IsNullOrWhiteSpace(invReason));
            var zplInv = Encoding.UTF8.GetString(zplGen.GenerateJob(BuildSingleRowJob(nativeInv, "INV123"), cap));
            Assert.Contains("^GFA,", zplInv);
            Assert.DoesNotContain("^BC", zplInv);

            // 3. Native with BWR / Border / Hidden HRI segment -> all fall back to whole-object ^GFA
            var nativeBwr = new BarcodeElement
            {
                Id = "bc_native_bwr", XMm = 5, YMm = 5, WidthMm = 60, HeightMm = 18,
                Symbology = BarcodeSymbology.Code128, XDimensionMm = 0.40,
                BarWidthReductionDots = 1, PrintMethod = BarcodePrintMethod.Native,
                Segments = new List<DataSegment> { DataSegment.Fixed("BWR123") }
            };
            Assert.False(ZplCommandGenerator.CanUseNativeBarcodeCommand(nativeBwr, out _));
            Assert.Contains("^GFA,", Encoding.UTF8.GetString(zplGen.GenerateJob(BuildSingleRowJob(nativeBwr, "BWR123"), cap)));

            var nativeBorder = new BarcodeElement
            {
                Id = "bc_native_brd", XMm = 5, YMm = 5, WidthMm = 65, HeightMm = 24,
                Symbology = BarcodeSymbology.Code128, XDimensionMm = 0.30,
                BorderEnabled = true, BorderWidthMm = 0.4, BorderPaddingMm = 1.0, PrintMethod = BarcodePrintMethod.Native,
                Segments = new List<DataSegment> { DataSegment.Fixed("BRD123") }
            };
            Assert.False(ZplCommandGenerator.CanUseNativeBarcodeCommand(nativeBorder, out _));
            Assert.Contains("^GFA,", Encoding.UTF8.GetString(zplGen.GenerateJob(BuildSingleRowJob(nativeBorder, "BRD123"), cap)));

            var nativeHiddenHri = new BarcodeElement
            {
                Id = "bc_native_hri", XMm = 5, YMm = 5, WidthMm = 60, HeightMm = 18,
                Symbology = BarcodeSymbology.Code128, XDimensionMm = 0.35,
                ShowHumanReadableText = true, PrintMethod = BarcodePrintMethod.Native,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "PRE-", HriVisible = false },
                    new DataSegment { Value = "123", HriVisible = true }
                }
            };
            Assert.False(ZplCommandGenerator.CanUseNativeBarcodeCommand(nativeHiddenHri, out _));
            var hiddenJob = new PrintJobContext
            {
                Template = new LabelTemplate { Name = "H", Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 40 }, Elements = new List<LabelElement> { nativeHiddenHri } },
                TargetDpi = 203,
                Rows = new[]
                {
                    new PrintRow
                    {
                        RowIndex = 0,
                        Slots = new[]
                        {
                            new ExpandedLabelData
                            {
                                ElementValues = { ["bc_native_hri"] = "PRE-123" },
                                ElementSegmentValues = { ["bc_native_hri"] = new[] { "PRE-", "123" } }
                            }
                        }
                    }
                }
            };
            Assert.Contains("^GFA,", Encoding.UTF8.GetString(zplGen.GenerateJob(hiddenJob, cap)));

            // 4. SDK net10.0 renders preview identically for Raster1Bpp vs Native (driver & SDK always 1bpp raster)
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_BC20_Sdk_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var repo = new AlblTemplateRepository();
                var p1 = Path.Combine(dir, "raster.albl");
                var p2 = Path.Combine(dir, "native.albl");

                BarcodeElement MakeP2Bc(BarcodePrintMethod pm) => new BarcodeElement
                {
                    Id = "bc_sdk", XMm = 4, YMm = 4, WidthMm = 68, HeightMm = 26,
                    Symbology = BarcodeSymbology.Code128, XDimensionMm = 0.35,
                    ShowHumanReadableText = true, InvertColors = true, BarWidthReductionDots = 1,
                    BorderEnabled = true, BorderWidthMm = 0.4, BorderDashStyle = ShapeDashStyle.Dash,
                    BorderCornerRadiusMm = 1.5, BorderPaddingMm = 1.5, PrintMethod = pm,
                    Segments = new List<DataSegment>
                    {
                        new DataSegment { Value = "H-", HriVisible = false },
                        new DataSegment { Value = "SDK20", HriVisible = true }
                    }
                };

                var ct = TestContext.Current.CancellationToken;
                await repo.SaveTemplateAsync(p1, new LoadedTemplate { Template = new LabelTemplate { Name = "R", Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 40 }, Elements = new List<LabelElement> { MakeP2Bc(BarcodePrintMethod.Raster1Bpp) } } }, ct: ct);
                await repo.SaveTemplateAsync(p2, new LoadedTemplate { Template = new LabelTemplate { Name = "R", Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 40 }, Elements = new List<LabelElement> { MakeP2Bc(BarcodePrintMethod.Native) } } }, ct: ct);

                using var sdk = new LabelCraftClient();
                var r1 = await sdk.RenderPreviewAsync(new SdkPreviewRequest { TemplatePath = p1, Dpi = 203 }, ct);
                var r2 = await sdk.RenderPreviewAsync(new SdkPreviewRequest { TemplatePath = p2, Dpi = 203 }, ct);
                Assert.True(r1.Succeeded, r1.ErrorMessage);
                Assert.True(r2.Succeeded, r2.ErrorMessage);
                Assert.Equal(r1.PngBytes, r2.PngBytes);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        private static PrintJobContext BuildSingleRowJob(BarcodeElement bc, string value) => new PrintJobContext
        {
            Template = new LabelTemplate
            {
                Name = "ZplTest",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 40 },
                Elements = new List<LabelElement> { bc }
            },
            TargetDpi = 203,
            Rows = new[]
            {
                new PrintRow
                {
                    RowIndex = 0,
                    Slots = new[]
                    {
                        new ExpandedLabelData
                        {
                            ElementValues = { [bc.Id] = value },
                            ElementSegmentValues = { [bc.Id] = new[] { value } }
                        }
                    }
                }
            }
        };

        private static void AssertPure1bpp(SKBitmap bmp)
        {
            var pixels = bmp.Pixels;
            for (var i = 0; i < pixels.Length; i++)
            {
                var p = pixels[i];
                Assert.True(p == SKColors.Black || p == SKColors.White, $"Non-1bpp pixel found: {p}");
            }
        }

        private static void FindBlackBounds(SKBitmap bmp, out int minX, out int maxX, out int minY, out int maxY)
        {
            minX = bmp.Width;
            maxX = -1;
            minY = bmp.Height;
            maxY = -1;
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
        }

        private static List<(int Start, int Width)> ExtractBlackHorizontalRuns(SKBitmap bmp, int y)
        {
            var runs = new List<(int Start, int Width)>();
            var x = 0;
            while (x < bmp.Width)
            {
                if (bmp.GetPixel(x, y) != SKColors.Black)
                {
                    x++;
                    continue;
                }
                var start = x;
                while (x < bmp.Width && bmp.GetPixel(x, y) == SKColors.Black) x++;
                runs.Add((start, x - start));
            }
            return runs;
        }
    }
}
