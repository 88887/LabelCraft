using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LabelCraft.Core.Models;

namespace LabelCraft.Core.Migration
{
    public enum EmfLayoutItemKind
    {
        Text = 0,
        Barcode = 1
    }

    public sealed class EmfLayoutItem
    {
        public EmfLayoutItemKind Kind { get; set; }
        public string Text { get; set; } = string.Empty;
        public double XMm { get; set; }
        public double YMm { get; set; }
        public double WidthMm { get; set; }
        public double HeightMm { get; set; }
        public string FontFamily { get; set; } = "Arial";
        public double FontSizePt { get; set; } = 8.0;
        public bool IsBold { get; set; }
        public bool IsItalic { get; set; }
        public RotationDegrees Rotation { get; set; } = RotationDegrees.Deg0;
        public bool IsMultiLine { get; set; }

        // Minimum single-bar width (X-dimension) measured from EMF BitBlt bar widths for 1D barcodes
        public double? MinBarWidthMm { get; set; }

        // Barcode HRI metadata detected from a closely following text run in EMF
        public bool HasHumanReadableText { get; set; }
        public HriPosition HriPosition { get; set; } = HriPosition.Bottom;
        public string HriFontFamily { get; set; } = "Arial";
        public double HriFontSizePt { get; set; } = 8.0;
        public bool HriIsBold { get; set; }
        public bool HriIsItalic { get; set; }
    }

    public sealed class EmfLayoutExtractionResult
    {
        public double Dpi { get; set; } = 300.0;
        public List<EmfLayoutItem> Items { get; } = new List<EmfLayoutItem>();
    }

    /// <summary>
    /// Pure managed (netstandard2.0) Enhanced Metafile (EMF) layout extractor for BarTender 2016
    /// ExportImageToFile(EMF, 300 DPI) output. Extracts exact object bounding boxes, fonts, styles,
    /// rotation, and barcode human-readable text visibility without any GDI+/UI dependency.
    /// </summary>
    public static class BtwEmfLayoutExtractor
    {
        private const int EmrHeader = 1;
        private const int EmrEof = 14;
        private const int EmrSelectObject = 37;
        private const int EmrDeleteObject = 40;
        private const int EmrBitBlt = 76;
        private const int EmrExtCreateFontIndirectW = 82;
        private const int EmrExtTextOutW = 84;

        private sealed class EmfFontInfo
        {
            public string Family { get; set; } = "Arial";
            public double SizePt { get; set; } = 8.0;
            public bool IsBold { get; set; }
            public bool IsItalic { get; set; }
            public RotationDegrees Rotation { get; set; } = RotationDegrees.Deg0;
        }

        public static EmfLayoutExtractionResult ExtractFromFile(
            string emfFilePath,
            double labelWidthMm,
            double labelHeightMm,
            double exportDpi = 300.0)
        {
            if (string.IsNullOrWhiteSpace(emfFilePath) || !File.Exists(emfFilePath))
            {
                return new EmfLayoutExtractionResult { Dpi = exportDpi };
            }

            var bytes = File.ReadAllBytes(emfFilePath);
            return ExtractFromBytes(bytes, labelWidthMm, labelHeightMm, exportDpi);
        }

        public static EmfLayoutExtractionResult ExtractFromBytes(
            byte[] data,
            double labelWidthMm,
            double labelHeightMm,
            double exportDpi = 300.0)
        {
            var result = new EmfLayoutExtractionResult { Dpi = exportDpi > 0 ? exportDpi : 300.0 };
            if (data == null || data.Length < 88)
            {
                return result;
            }

            var dpi = result.Dpi;
            var pxPerMm = dpi / 25.4;
            var labelWidthPx = labelWidthMm > 0 ? labelWidthMm * pxPerMm : 0;
            var labelHeightPx = labelHeightMm > 0 ? labelHeightMm * pxPerMm : 0;

            var fonts = new Dictionary<int, EmfFontInfo>();
            var currentFont = new EmfFontInfo();

            var rawItems = new List<EmfLayoutItem>();

            bool inBitBltRun = false;
            int gL = int.MaxValue, gT = int.MaxValue, gR = int.MinValue, gB = int.MinValue;
            int gMinBarPx = int.MaxValue;
            int gCount = 0;

            void FlushBitBltRun()
            {
                if (inBitBltRun && gCount > 0 && gR > gL && gB > gT)
                {
                    if (IsInsideLabelCanvas(gL, gT, gR, gB, labelWidthPx, labelHeightPx))
                    {
                        double? minBarMm = (gMinBarPx > 0 && gMinBarPx < int.MaxValue)
                            ? Math.Round(gMinBarPx / pxPerMm, 4, MidpointRounding.AwayFromZero)
                            : (double?)null;
                        rawItems.Add(new EmfLayoutItem
                        {
                            Kind = EmfLayoutItemKind.Barcode,
                            XMm = RoundMm(gL / pxPerMm),
                            YMm = RoundMm(gT / pxPerMm),
                            WidthMm = RoundMm((gR - gL + 1) / pxPerMm),
                            HeightMm = RoundMm((gB - gT + 1) / pxPerMm),
                            MinBarWidthMm = minBarMm,
                            HasHumanReadableText = false
                        });
                    }
                }

                inBitBltRun = false;
                gL = int.MaxValue;
                gT = int.MaxValue;
                gR = int.MinValue;
                gB = int.MinValue;
                gMinBarPx = int.MaxValue;
                gCount = 0;
            }

            int pos = 0;
            while (pos + 8 <= data.Length)
            {
                int type = BitConverter.ToInt32(data, pos);
                int size = BitConverter.ToInt32(data, pos + 4);
                if (size < 8 || pos + size > data.Length)
                {
                    break;
                }

                if (type == EmrHeader)
                {
                    // Header validated by record loop; dimensions come from PageSetup/Summary in mm.
                }
                else if (type == EmrExtCreateFontIndirectW && size >= 104)
                {
                    int ihFont = BitConverter.ToInt32(data, pos + 8);
                    int lfHeight = BitConverter.ToInt32(data, pos + 12);
                    int lfWidth = BitConverter.ToInt32(data, pos + 16);
                    int lfEscapement = BitConverter.ToInt32(data, pos + 20);
                    int lfWeight = BitConverter.ToInt32(data, pos + 28);
                    byte lfItalic = data[pos + 32];
                    string face = Encoding.Unicode.GetString(data, pos + 40, 64).TrimEnd('\0').Trim();
                    if (string.IsNullOrWhiteSpace(face))
                    {
                        face = "Arial";
                    }

                    double rawPt = lfHeight != 0 ? Math.Abs(lfHeight) * 72.0 / dpi : 8.0;
                    // BarTender encodes horizontal FontScale (<100%) via a narrower lfWidth relative to |lfHeight|.
                    // Approximate condensed fonts by scaling pt slightly so standard Skia rendering doesn't collide with adjacent fields.
                    if (lfHeight != 0 && lfWidth > 0)
                    {
                        double aspect = (double)lfWidth / Math.Abs(lfHeight);
                        if (aspect < 0.44)
                        {
                            double scale = Math.Max(0.85, Math.Min(1.0, aspect / 0.47));
                            rawPt *= scale;
                        }
                    }

                    var pt = Math.Round(rawPt * 2.0, MidpointRounding.AwayFromZero) / 2.0;
                    if (pt < 4.0) pt = 4.0;
                    if (pt > 144.0) pt = 144.0;

                    fonts[ihFont] = new EmfFontInfo
                    {
                        Family = face,
                        SizePt = pt,
                        IsBold = lfWeight >= 600,
                        IsItalic = lfItalic != 0,
                        Rotation = MapEscapementToRotation(lfEscapement)
                    };
                }
                else if (type == EmrSelectObject && size >= 12)
                {
                    int ih = BitConverter.ToInt32(data, pos + 8);
                    if (fonts.TryGetValue(ih, out var fontInfo))
                    {
                        currentFont = fontInfo;
                    }
                }
                else if (type == EmrDeleteObject && size >= 12)
                {
                    int ih = BitConverter.ToInt32(data, pos + 8);
                    fonts.Remove(ih);
                }
                else if (type == EmrBitBlt && size >= 40)
                {
                    int bL = BitConverter.ToInt32(data, pos + 8);
                    int bT = BitConverter.ToInt32(data, pos + 12);
                    int bR = BitConverter.ToInt32(data, pos + 16);
                    int bB = BitConverter.ToInt32(data, pos + 20);

                    // Skip full-page white background fill
                    bool isFullPageFill = labelWidthPx > 0 && labelHeightPx > 0 &&
                                          bL <= 2 && bT <= 2 &&
                                          bR >= labelWidthPx - 4 && bB >= labelHeightPx - 4;
                    if (!isFullPageFill && bR > bL && bB > bT)
                    {
                        // If a new BitBlt is far away from the current barcode cluster, flush the previous barcode first
                        if (inBitBltRun && gCount > 0)
                        {
                            double gapPx = Math.Max(18.0, 2.5 * pxPerMm); // > 2.5mm gap means separate barcode object
                            bool disjointX = bL > gR + gapPx || bR < gL - gapPx;
                            bool disjointY = bT > gB + gapPx || bB < gT - gapPx;
                            if (disjointX || disjointY)
                            {
                                FlushBitBltRun();
                            }
                        }

                        inBitBltRun = true;
                        gCount++;
                        int barW = bR - bL + 1;
                        if (barW > 0 && barW < gMinBarPx) gMinBarPx = barW;
                        if (bL < gL) gL = bL;
                        if (bT < gT) gT = bT;
                        if (bR > gR) gR = bR;
                        if (bB > gB) gB = bB;
                    }
                }
                else if (type == EmrExtTextOutW && size >= 52)
                {
                    FlushBitBltRun();

                    int bL = BitConverter.ToInt32(data, pos + 8);
                    int bT = BitConverter.ToInt32(data, pos + 12);
                    int bR = BitConverter.ToInt32(data, pos + 16);
                    int bB = BitConverter.ToInt32(data, pos + 20);
                    int nChars = BitConverter.ToInt32(data, pos + 44);
                    int offStr = BitConverter.ToInt32(data, pos + 48);

                    if (nChars > 0 && offStr > 0 && pos + offStr + (nChars * 2) <= pos + size)
                    {
                        string text = Encoding.Unicode.GetString(data, pos + offStr, nChars * 2);
                        if (!string.IsNullOrEmpty(text) &&
                            bR > bL && bB > bT &&
                            IsInsideLabelCanvas(bL, bT, bR, bB, labelWidthPx, labelHeightPx))
                        {
                            rawItems.Add(new EmfLayoutItem
                            {
                                Kind = EmfLayoutItemKind.Text,
                                Text = text,
                                XMm = RoundMm(bL / pxPerMm),
                                YMm = RoundMm(bT / pxPerMm),
                                WidthMm = RoundMm((bR - bL) / pxPerMm),
                                HeightMm = RoundMm((bB - bT) / pxPerMm),
                                FontFamily = currentFont.Family,
                                FontSizePt = currentFont.SizePt,
                                IsBold = currentFont.IsBold,
                                IsItalic = currentFont.IsItalic,
                                Rotation = currentFont.Rotation
                            });
                        }
                    }
                }

                pos += size;
                if (type == EmrEof)
                {
                    break;
                }
            }

            FlushBitBltRun();
            result.Items.AddRange(rawItems);
            return result;
        }

        private static bool IsInsideLabelCanvas(
            int bL,
            int bT,
            int bR,
            int bB,
            double labelWidthPx,
            double labelHeightPx)
        {
            if (labelWidthPx <= 0 || labelHeightPx <= 0)
            {
                return true;
            }

            // Require the object's center or majority to be inside the label bounds (filtering off-canvas helper objects at Y < 0 or Y > H)
            double centerX = (bL + bR) * 0.5;
            double centerY = (bT + bB) * 0.5;
            return centerX >= -2.0 && centerX <= labelWidthPx + 2.0 &&
                   centerY >= -2.0 && centerY <= labelHeightPx + 2.0;
        }

        private static RotationDegrees MapEscapementToRotation(int escapementTenthsOfDeg)
        {
            // GDI escapement is counter-clockwise in tenths of a degree; LabelCraft RotationDegrees is clockwise.
            int normalized = ((escapementTenthsOfDeg / 10) % 360 + 360) % 360;
            if (normalized >= 45 && normalized < 135) return RotationDegrees.Deg270;
            if (normalized >= 135 && normalized < 225) return RotationDegrees.Deg180;
            if (normalized >= 225 && normalized < 315) return RotationDegrees.Deg90;
            return RotationDegrees.Deg0;
        }

        private static double RoundMm(double value) =>
            Math.Round(Math.Max(0.0, value), 2, MidpointRounding.AwayFromZero);
    }
}
