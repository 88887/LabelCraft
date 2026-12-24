using System;
using LabelCraft.Core.Models;

namespace LabelCraft.Rendering.Barcodes
{
    public sealed class BarcodeLayoutMetrics
    {
        public double EffectiveXDimensionMm { get; set; }
        public double NaturalWidthMm { get; set; }
        public double NaturalHeightMm { get; set; }
        public int ModulesWidth { get; set; }
        public int ModulesHeight { get; set; }
        public double TotalUnitsX { get; set; }
        public double TotalUnitsY { get; set; }
        public double? DensityCpi { get; set; }
        public double ModulesPerMm { get; set; }
    }

    /// <summary>
    /// Computes physical dimensions (mm), density (CPI), and reverse X-dimension from bounding box
    /// for BarTender-aligned fixed X-dimension and auto-fit barcode modes (ADR-0004).
    /// </summary>
    public static class BarcodeLayoutCalculator
    {
        public const double Default1DXDimensionMm = 0.30;
        public const double Default2DXDimensionMm = 0.40;
        public const double Default1DHeightMm = 12.0;
        public const double MinXDimensionMm = 0.05;
        public const double MaxXDimensionMm = 50.0;

        public static string GetFallbackSampleData(BarcodeSymbology symbology)
        {
            switch (symbology)
            {
                case BarcodeSymbology.Ean13: return "6901234567892";
                case BarcodeSymbology.Ean8: return "96385074";
                case BarcodeSymbology.UpcA: return "036000291452";
                case BarcodeSymbology.UpcE: return "04252614";
                case BarcodeSymbology.Itf14: return "10012345678902";
                case BarcodeSymbology.Gs1_128: return "(01)09501101530003";
                case BarcodeSymbology.Gs1DataMatrix: return "(01)09501101530003";
                case BarcodeSymbology.Gs1QrCode: return "(01)09501101530003";
                case BarcodeSymbology.Code39: return "CODE39";
                case BarcodeSymbology.QrCode: return "LABELCRAFT";
                case BarcodeSymbology.Aztec: return "AZTEC-001";
                case BarcodeSymbology.DataMatrix: return "DM-0001";
                case BarcodeSymbology.Pdf417: return "PDF417-001";
                case BarcodeSymbology.Interleaved2Of5: return "12345678";
                case BarcodeSymbology.Code93: return "CODE93";
                case BarcodeSymbology.Codabar: return "123456";
                case BarcodeSymbology.Msi: return "12345678";
                case BarcodeSymbology.Plessey: return "1234AB";
                default: return "12345678";
            }
        }

        public static bool SupportsWideToNarrowRatio(BarcodeSymbology symbology) =>
            symbology == BarcodeSymbology.Code39 ||
            symbology == BarcodeSymbology.Itf14 ||
            symbology == BarcodeSymbology.Interleaved2Of5;

        public static bool IsRotated90(RotationDegrees rotation) =>
            rotation == RotationDegrees.Deg90 || rotation == RotationDegrees.Deg270;

        public static double GetLocalBarHeightMm(BarcodeElement element)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            return IsRotated90(element.Rotation) ? element.WidthMm : element.HeightMm;
        }

        public static void SetLocalBarHeightMm(BarcodeElement element, double localBarHeightMm)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            if (IsRotated90(element.Rotation))
            {
                element.WidthMm = localBarHeightMm;
            }
            else
            {
                element.HeightMm = localBarHeightMm;
            }
        }

        public static void ApplyNaturalCanvasBounds(
            BarcodeElement element,
            BarcodeLayoutMetrics metrics,
            bool anchorRight = false,
            bool anchorBottom = false)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            if (metrics == null) throw new ArgumentNullException(nameof(metrics));

            var rightEdge = element.XMm + element.WidthMm;
            var bottomEdge = element.YMm + element.HeightMm;
            var is2D = BarcodeElement.Is2DSymbology(element.Symbology);

            if (IsRotated90(element.Rotation))
            {
                element.HeightMm = metrics.NaturalWidthMm;
                if (is2D)
                {
                    element.WidthMm = metrics.NaturalHeightMm;
                }
            }
            else
            {
                element.WidthMm = metrics.NaturalWidthMm;
                if (is2D)
                {
                    element.HeightMm = metrics.NaturalHeightMm;
                }
            }

            if (anchorRight)
            {
                element.XMm = RoundMm(rightEdge - element.WidthMm);
            }
            if (anchorBottom)
            {
                element.YMm = RoundMm(bottomEdge - element.HeightMm);
            }
        }

        public static double ComputeDualWidthUnits(bool[] runs, double ratio)
        {
            double total = 0;
            for (var i = 0; i < runs.Length; i++)
            {
                total += runs[i] ? ratio : 1.0;
            }
            return total;
        }

        public static BarcodeLayoutMetrics CalculateLayout(
            BarcodeElement element,
            string? data,
            int referenceDpi = 203,
            IBarcodeEncoder? encoder = null)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            var enc = encoder ?? new ZXingBarcodeEncoder();
            var payload = string.IsNullOrEmpty(data) ? GetFallbackSampleData(element.Symbology) : data!;

            EncodedBarcodeMatrix encoded;
            try
            {
                encoded = enc.Encode(element, payload);
            }
            catch
            {
                // If current data is temporarily invalid for the symbology (e.g. mid-edit), fall back to valid sample
                payload = GetFallbackSampleData(element.Symbology);
                var safeCopy = new BarcodeElement
                {
                    Symbology = element.Symbology,
                    WideToNarrowRatio = element.WideToNarrowRatio,
                    QrErrorCorrection = element.QrErrorCorrection,
                    DataMatrixShape = element.DataMatrixShape == DataMatrixShapeMode.FixedSize ? DataMatrixShapeMode.AutoSquare : element.DataMatrixShape,
                    Pdf417RowHeightMultiplier = Math.Max(1, Math.Min(10, element.Pdf417RowHeightMultiplier)),
                    Pdf417Compact = element.Pdf417Compact,
                    Itf14BearerBar = element.Itf14BearerBar,
                    EanUpcExtendGuardBars = element.EanUpcExtendGuardBars
                };
                encoded = enc.Encode(safeCopy, payload);
            }

            ComputeTotalModuleUnits(element, encoded, out var coreUnitsX, out var totalUnitsX, out var totalUnitsY);
            var borderExtraMm = GetBorderTotalInsetMm(element) * 2.0;

            double effectiveX;
            double naturalW;
            double naturalH;

            if (element.XDimensionMm.HasValue && element.XDimensionMm.Value > 0)
            {
                effectiveX = element.XDimensionMm.Value;
                naturalW = RoundMm((totalUnitsX * effectiveX) + borderExtraMm);
                if (encoded.Is2D)
                {
                    var hriExtraMm = (element.BorderEnabled && element.ShowHumanReadableText)
                        ? ((element.HriFontSizePt / 72.0 * 25.4 * 1.4) + 1.0)
                        : 0.0;
                    naturalH = RoundMm((totalUnitsY * effectiveX) + borderExtraMm + hriExtraMm);
                }
                else
                {
                    naturalH = RoundMm(Math.Max(1.0, GetLocalBarHeightMm(element)));
                }
            }
            else
            {
                var isRotated90 = IsRotated90(element.Rotation);
                var boxW = Math.Max(1.0, isRotated90 ? element.HeightMm : element.WidthMm);
                var boxH = Math.Max(1.0, isRotated90 ? element.WidthMm : element.HeightMm);
                var innerW = Math.Max(1.0, boxW - borderExtraMm);
                var innerH = Math.Max(1.0, boxH - borderExtraMm);
                effectiveX = encoded.Is2D
                    ? Math.Min(innerW / totalUnitsX, innerH / totalUnitsY)
                    : innerW / totalUnitsX;
                naturalW = RoundMm(boxW);
                naturalH = RoundMm(boxH);
            }

            double? densityCpi = null;
            if (!encoded.Is2D && payload.Length > 0 && coreUnitsX > 0 && effectiveX > 0)
            {
                var coreWidthMm = coreUnitsX * effectiveX;
                densityCpi = payload.Length / (coreWidthMm / 25.4);
            }

            return new BarcodeLayoutMetrics
            {
                EffectiveXDimensionMm = effectiveX,
                NaturalWidthMm = Math.Max(1.0, naturalW),
                NaturalHeightMm = Math.Max(1.0, naturalH),
                ModulesWidth = encoded.ModulesWidth,
                ModulesHeight = encoded.ModulesHeight,
                TotalUnitsX = totalUnitsX,
                TotalUnitsY = totalUnitsY,
                DensityCpi = densityCpi,
                ModulesPerMm = effectiveX > 0 ? 1.0 / effectiveX : 0
            };
        }

        public static double GetBorderTotalInsetMm(BarcodeElement element)
        {
            if (element == null || !element.BorderEnabled)
            {
                return 0.0;
            }

            var stroke = element.BorderWidthMm > 0 && !double.IsNaN(element.BorderWidthMm) && !double.IsInfinity(element.BorderWidthMm)
                ? element.BorderWidthMm
                : 0.0;
            var padding = element.BorderPaddingMm > 0 && !double.IsNaN(element.BorderPaddingMm) && !double.IsInfinity(element.BorderPaddingMm)
                ? element.BorderPaddingMm
                : 0.0;
            return stroke + padding;
        }

        public static double BackCalculateXDimensionFromBox(
            BarcodeElement element,
            string? data,
            double targetWidthMm,
            double targetHeightMm,
            bool useHeightAxis = false,
            IBarcodeEncoder? encoder = null)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            var metrics = CalculateLayout(element, data, 203, encoder);
            var borderExtraMm = GetBorderTotalInsetMm(element) * 2.0;
            var innerW = Math.Max(0.5, targetWidthMm - borderExtraMm);
            var innerH = Math.Max(0.5, targetHeightMm - borderExtraMm);

            double rawX;
            if (BarcodeElement.Is2DSymbology(element.Symbology))
            {
                if (useHeightAxis)
                {
                    rawX = innerH / Math.Max(1.0, metrics.TotalUnitsY);
                }
                else
                {
                    rawX = innerW / Math.Max(1.0, metrics.TotalUnitsX);
                }
            }
            else
            {
                rawX = innerW / Math.Max(1.0, metrics.TotalUnitsX);
            }

            if (double.IsNaN(rawX) || double.IsInfinity(rawX))
            {
                rawX = BarcodeElement.Is2DSymbology(element.Symbology) ? Default2DXDimensionMm : Default1DXDimensionMm;
            }

            var clamped = Math.Max(MinXDimensionMm, Math.Min(MaxXDimensionMm, rawX));
            return Math.Round(clamped, 2, MidpointRounding.AwayFromZero);
        }

        internal static void ComputeTotalModuleUnits(
            BarcodeElement element,
            EncodedBarcodeMatrix encoded,
            out double coreUnitsX,
            out double totalUnitsX,
            out double totalUnitsY)
        {
            if (!encoded.Is2D)
            {
                if (encoded.DualWidthIsWideRuns != null && SupportsWideToNarrowRatio(element.Symbology))
                {
                    var ratio = element.WideToNarrowRatio ?? 2.5;
                    coreUnitsX = ComputeDualWidthUnits(encoded.DualWidthIsWideRuns, ratio);
                }
                else
                {
                    coreUnitsX = encoded.ModulesWidth;
                }

                // 10X quiet zone on each side
                var quietX = 10.0;
                var extraBearerX = (element.Symbology == BarcodeSymbology.Itf14 && element.Itf14BearerBar == Itf14BearerBarMode.Rectangle)
                    ? 2.0
                    : 0.0;
                totalUnitsX = coreUnitsX + (2.0 * (quietX + extraBearerX));
                totalUnitsY = 1.0;
            }
            else
            {
                coreUnitsX = encoded.ModulesWidth;
                var quiet = 2.0;
                totalUnitsX = encoded.ModulesWidth + (2.0 * quiet);
                var rowMult = element.Symbology == BarcodeSymbology.Pdf417
                    ? Math.Max(1, Math.Min(10, element.Pdf417RowHeightMultiplier))
                    : 1;
                totalUnitsY = (encoded.ModulesHeight * rowMult) + (2.0 * quiet);
            }
        }

        private static double RoundMm(double mm)
        {
            return Math.Round(mm, 2, MidpointRounding.AwayFromZero);
        }
    }
}
