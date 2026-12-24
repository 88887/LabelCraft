using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using ZXing;
using ZXing.Aztec;
using ZXing.Common;
using ZXing.Datamatrix;
using ZXing.Datamatrix.Encoder;
using ZXing.OneD;
using ZXing.PDF417;
using ZXing.PDF417.Internal;
using ZXing.QrCode;
using ZXing.QrCode.Internal;

namespace LabelCraft.Rendering.Barcodes
{
    public sealed class BarcodeClarityThresholds
    {
        /// <summary>Engineering provisional baseline (awaiting M4 hardware calibration).</summary>
        public double Min1DDotsPerModule { get; set; } = 1.0;

        /// <summary>Engineering provisional baseline (awaiting M4 hardware calibration).</summary>
        public double Min2DDotsPerModule { get; set; } = 2.0;
    }

    public sealed class EncodedBarcodeMatrix
    {
        public BarcodeSymbology Symbology { get; set; }
        public bool Is2D { get; set; }
        public int ModulesWidth { get; set; }
        public int ModulesHeight { get; set; }
        public BitMatrix Matrix { get; set; } = null!;
        public string EncodedPayload { get; set; } = string.Empty;
        public string DisplayHriText { get; set; } = string.Empty;

        /// <summary>
        /// Optional alternating bar/space run widths (even index = bar, odd index = space; true = wide, false = narrow)
        /// for dual-width 1D symbologies (Code 39 / ITF-14) to render exact WideToNarrowRatio (2.0..3.0).
        /// </summary>
        public bool[]? DualWidthIsWideRuns { get; set; }
    }

    public interface IBarcodeEncoder
    {
        EncodedBarcodeMatrix Encode(BarcodeSymbology symbology, string data, string? elementId = null);
        EncodedBarcodeMatrix Encode(BarcodeElement element, string data);
        void ValidateClarity(EncodedBarcodeMatrix encoded, int targetWidthDots, int targetHeightDots, BarcodeClarityThresholds? thresholds = null, string? elementId = null);
    }

    public sealed class ZXingBarcodeEncoder : IBarcodeEncoder
    {
        private const string Code39Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-. $/+%";
        private const string QrAlphanumericChars = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";

        // Standard ISO/IEC 16388 Code 39 9-element patterns (5 bars + 4 spaces alternating, '1'=wide, '0'=narrow)
        private static readonly string[] Code39Patterns = new[]
        {
            "000110100", // 0
            "100100001", // 1
            "001100001", // 2
            "101100000", // 3
            "000110001", // 4
            "100110000", // 5
            "001110000", // 6
            "000100101", // 7
            "100100100", // 8
            "001100100", // 9
            "100001001", // A
            "001001001", // B
            "101001000", // C
            "000011001", // D
            "100011000", // E
            "001011000", // F
            "000001101", // G
            "100001100", // H
            "001001100", // I
            "000011100", // J
            "100000011", // K
            "001000011", // L
            "101000010", // M
            "000010011", // N
            "100010010", // O
            "001010010", // P
            "000000111", // Q
            "100000110", // R
            "001000110", // S
            "000010110", // T
            "110000001", // U
            "011000001", // V
            "111000000", // W
            "010010001", // X
            "110010000", // Y
            "011010000", // Z
            "010000101", // -
            "110000100", // .
            "011000100", // (space)
            "010101000", // $
            "010100010", // /
            "010001010", // +
            "000101010"  // %
        };
        private const string Code39StartStopPattern = "010010100"; // *

        // Standard ISO/IEC 16388 Full ASCII expansion table for 0x00..0x7F
        private static readonly string[] Code39FullAsciiMap = new[]
        {
            "%U", "$A", "$B", "$C", "$D", "$E", "$F", "$G", "$H", "$I", "$J", "$K", "$L", "$M", "$N", "$O",
            "$P", "$Q", "$R", "$S", "$T", "$U", "$V", "$W", "$X", "$Y", "$Z", "%A", "%B", "%C", "%D", "%E",
            " ",  "/A", "/B", "/C", "/D", "/E", "/F", "/G", "/H", "/I", "/J", "/K", "/L", "-",  ".",  "/O",
            "0",  "1",  "2",  "3",  "4",  "5",  "6",  "7",  "8",  "9",  "/Z", "%F", "%G", "%H", "%I", "%J",
            "%V", "A",  "B",  "C",  "D",  "E",  "F",  "G",  "H",  "I",  "J",  "K",  "L",  "M",  "N",  "O",
            "P",  "Q",  "R",  "S",  "T",  "U",  "V",  "W",  "X",  "Y",  "Z",  "%K", "%L", "%M", "%N", "%O",
            "%W", "+A", "+B", "+C", "+D", "+E", "+F", "+G", "+H", "+I", "+J", "+K", "+L", "+M", "+N", "+O",
            "+P", "+Q", "+R", "+S", "+T", "+U", "+V", "+W", "+X", "+Y", "+Z", "%P", "%Q", "%R", "%S", "%T"
        };

        // Standard ITF (Interleaved 2 of 5) 5-element digit patterns ('1'=wide, '0'=narrow)
        private static readonly string[] ItfDigitPatterns = new[]
        {
            "00110", // 0
            "10001", // 1
            "01001", // 2
            "11000", // 3
            "00101", // 4
            "10100", // 5
            "01100", // 6
            "00011", // 7
            "10010", // 8
            "01010"  // 9
        };

        // ISO/IEC 15417 Code 128 bar/space width patterns (indices 0..106)
        private static readonly int[][] Code128Patterns = new[]
        {
            new[]{2,1,2,2,2,2}, new[]{2,2,2,1,2,2}, new[]{2,2,2,2,2,1}, new[]{1,2,1,2,2,3}, new[]{1,2,1,3,2,2},
            new[]{1,3,1,2,2,2}, new[]{1,2,2,2,1,3}, new[]{1,2,2,3,1,2}, new[]{1,3,2,2,1,2}, new[]{2,2,1,2,1,3},
            new[]{2,2,1,3,1,2}, new[]{2,3,1,2,1,2}, new[]{1,1,2,2,3,2}, new[]{1,2,2,1,3,2}, new[]{1,2,2,2,3,1},
            new[]{1,1,3,2,2,2}, new[]{1,2,3,1,2,2}, new[]{1,2,3,2,2,1}, new[]{2,2,3,2,1,1}, new[]{2,2,1,1,3,2},
            new[]{2,2,1,2,3,1}, new[]{2,1,3,2,1,2}, new[]{2,2,3,1,1,2}, new[]{3,1,2,1,3,1}, new[]{3,1,1,2,2,2},
            new[]{3,2,1,1,2,2}, new[]{3,2,1,2,2,1}, new[]{3,1,2,2,1,2}, new[]{3,2,2,1,1,2}, new[]{3,2,2,2,1,1},
            new[]{2,1,2,1,2,3}, new[]{2,1,2,3,2,1}, new[]{2,3,2,1,2,1}, new[]{1,1,1,3,2,3}, new[]{1,3,1,1,2,3},
            new[]{1,3,1,3,2,1}, new[]{1,1,2,3,1,3}, new[]{1,3,2,1,1,3}, new[]{1,3,2,3,1,1}, new[]{2,1,1,3,1,3},
            new[]{2,3,1,1,1,3}, new[]{2,3,1,3,1,1}, new[]{1,1,2,1,3,3}, new[]{1,1,2,3,3,1}, new[]{1,3,2,1,3,1},
            new[]{1,1,3,1,2,3}, new[]{1,1,3,3,2,1}, new[]{1,3,3,1,2,1}, new[]{3,1,3,1,2,1}, new[]{2,1,1,3,3,1},
            new[]{2,3,1,1,3,1}, new[]{2,1,3,1,1,3}, new[]{2,1,3,3,1,1}, new[]{2,1,3,1,3,1}, new[]{3,1,1,1,2,3},
            new[]{3,1,1,3,2,1}, new[]{3,3,1,1,2,1}, new[]{3,1,2,1,1,3}, new[]{3,1,2,3,1,1}, new[]{3,3,2,1,1,1},
            new[]{3,1,4,1,1,1}, new[]{2,2,1,4,1,1}, new[]{4,3,1,1,1,1}, new[]{1,1,1,2,2,4}, new[]{1,1,1,4,2,2},
            new[]{1,2,1,1,2,4}, new[]{1,2,1,4,2,1}, new[]{1,4,1,1,2,2}, new[]{1,4,1,2,2,1}, new[]{1,1,2,2,1,4},
            new[]{1,1,2,4,1,2}, new[]{1,2,2,1,1,4}, new[]{1,2,2,4,1,1}, new[]{1,4,2,1,1,2}, new[]{1,4,2,2,1,1},
            new[]{2,4,1,2,1,1}, new[]{2,2,1,1,1,4}, new[]{4,1,3,1,1,1}, new[]{2,4,1,1,1,2}, new[]{1,3,4,1,1,1},
            new[]{1,1,1,2,4,2}, new[]{1,2,1,1,4,2}, new[]{1,2,1,2,4,1}, new[]{1,1,4,2,1,2}, new[]{1,2,4,1,1,2},
            new[]{1,2,4,2,1,1}, new[]{4,1,1,2,1,2}, new[]{4,2,1,1,1,2}, new[]{4,2,1,2,1,1}, new[]{2,1,2,1,4,1},
            new[]{2,1,4,1,2,1}, new[]{4,1,2,1,2,1}, new[]{1,1,1,1,4,3}, new[]{1,1,1,3,4,1}, new[]{1,3,1,1,4,1},
            new[]{1,1,4,1,1,3}, new[]{1,1,4,3,1,1}, new[]{4,1,1,1,1,3}, new[]{4,1,1,3,1,1}, new[]{1,1,3,1,4,1},
            new[]{1,1,4,1,3,1}, new[]{3,1,1,1,4,1}, new[]{4,1,1,1,3,1}, // 102 = FNC1
            new[]{2,1,1,4,1,2}, // 103 = Start A
            new[]{2,1,1,2,1,4}, // 104 = Start B
            new[]{2,1,1,2,3,2}, // 105 = Start C
            new[]{2,3,3,1,1,1,2} // 106 = Stop (7 elements)
        };

        static ZXingBarcodeEncoder()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        public EncodedBarcodeMatrix Encode(BarcodeSymbology symbology, string data, string? elementId = null)
        {
            var defaultEl = new BarcodeElement
            {
                Id = elementId ?? string.Empty,
                Symbology = symbology
            };
            return Encode(defaultEl, data);
        }

        public EncodedBarcodeMatrix Encode(BarcodeElement element, string data)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            var elementId = string.IsNullOrEmpty(element.Id) ? null : element.Id;

            if (string.IsNullOrEmpty(data))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    "条码数据不能为空。",
                    elementId: elementId);
            }

            try
            {
                var hints = new Dictionary<EncodeHintType, object>
                {
                    [EncodeHintType.MARGIN] = 0
                };

                BitMatrix matrix;
                bool is2D = false;
                string encodedPayload = data;
                string displayHri = data;
                bool[]? dualWidthRuns = null;

                switch (element.Symbology)
                {
                    case BarcodeSymbology.Code128:
                    {
                        if (element.Code128CodeSet == Code128CodeSetMode.Auto)
                        {
                            matrix = new Code128Writer().encode(data, BarcodeFormat.CODE_128, 0, 1, hints);
                        }
                        else
                        {
                            matrix = EncodeCode128ForcedSet(data, element.Code128CodeSet, isGs1: false, elementId);
                        }
                        break;
                    }

                    case BarcodeSymbology.Gs1_128:
                    {
                        var normalized = NormalizeGs1Payload(data);
                        encodedPayload = normalized;
                        if (element.Code128CodeSet == Code128CodeSetMode.Auto)
                        {
                            hints[EncodeHintType.GS1_FORMAT] = true;
                            matrix = new Code128Writer().encode(normalized, BarcodeFormat.CODE_128, 0, 1, hints);
                        }
                        else
                        {
                            matrix = EncodeCode128ForcedSet(normalized, element.Code128CodeSet, isGs1: true, elementId);
                        }
                        displayHri = FormatGs1Hri(data, normalized, element.HriGs1Parentheses);
                        break;
                    }

                    case BarcodeSymbology.Code39:
                    {
                        string expanded;
                        if (element.Code39FullAscii)
                        {
                            expanded = ExpandCode39FullAscii(data, elementId);
                        }
                        else
                        {
                            ValidateCode39Regular(data, elementId);
                            expanded = data;
                        }

                        char? checkChar = null;
                        var payloadWithCheck = expanded;
                        if (element.Code39IncludeCheckDigit)
                        {
                            checkChar = ComputeCode39Mod43CheckChar(expanded);
                            payloadWithCheck = expanded + checkChar.Value;
                        }

                        encodedPayload = payloadWithCheck;
                        dualWidthRuns = BuildCode39Runs(payloadWithCheck);
                        matrix = BuildBitMatrixFromDualWidthRuns(dualWidthRuns, wideUnits: 2);

                        var hriBody = (!element.HriHideCheckDigit && checkChar.HasValue)
                            ? data + checkChar.Value
                            : data;
                        displayHri = element.HriShowStartStop ? "*" + hriBody + "*" : hriBody;
                        break;
                    }

                    case BarcodeSymbology.Ean13:
                    {
                        var full = NormalizeAndVerifyMod10(data, 12, 13, "EAN-13", oddWeightFirst: false, elementId);
                        encodedPayload = full;
                        matrix = new EAN13Writer().encode(full, BarcodeFormat.EAN_13, 0, 1, hints);
                        displayHri = element.HriHideCheckDigit ? full.Substring(0, 12) : full;
                        break;
                    }

                    case BarcodeSymbology.Ean8:
                    {
                        var full = NormalizeAndVerifyMod10(data, 7, 8, "EAN-8", oddWeightFirst: true, elementId);
                        encodedPayload = full;
                        matrix = new EAN8Writer().encode(full, BarcodeFormat.EAN_8, 0, 1, hints);
                        displayHri = element.HriHideCheckDigit ? full.Substring(0, 7) : full;
                        break;
                    }

                    case BarcodeSymbology.UpcA:
                    {
                        var full = NormalizeAndVerifyMod10(data, 11, 12, "UPC-A", oddWeightFirst: true, elementId);
                        encodedPayload = full;
                        matrix = new UPCAWriter().encode(full, BarcodeFormat.UPC_A, 0, 1, hints);
                        displayHri = element.HriHideCheckDigit ? full.Substring(0, 11) : full;
                        break;
                    }

                    case BarcodeSymbology.UpcE:
                    {
                        var full = NormalizeAndVerifyUpcE(data, elementId);
                        encodedPayload = full;
                        matrix = new UPCEWriter().encode(full, BarcodeFormat.UPC_E, 0, 1, hints);
                        displayHri = element.HriHideCheckDigit ? full.Substring(0, 7) : full;
                        break;
                    }

                    case BarcodeSymbology.Itf14:
                    {
                        var full = NormalizeAndVerifyMod10(data, 13, 14, "ITF-14", oddWeightFirst: true, elementId);
                        encodedPayload = full;
                        dualWidthRuns = BuildItf14Runs(full);
                        matrix = BuildBitMatrixFromDualWidthRuns(dualWidthRuns, wideUnits: 2);
                        displayHri = element.HriHideCheckDigit ? full.Substring(0, 13) : full;
                        break;
                    }

                    case BarcodeSymbology.QrCode:
                    {
                        is2D = true;
                        matrix = EncodeQrCode(element, data, hints, elementId);
                        break;
                    }

                    case BarcodeSymbology.Gs1QrCode:
                    {
                        is2D = true;
                        var normalized = NormalizeGs1Payload(data);
                        encodedPayload = normalized;
                        hints[EncodeHintType.GS1_FORMAT] = true;
                        matrix = EncodeQrCode(element, normalized, hints, elementId);
                        displayHri = FormatGs1Hri(data, normalized, element.HriGs1Parentheses);
                        break;
                    }

                    case BarcodeSymbology.Aztec:
                    {
                        is2D = true;
                        matrix = EncodeAztec(element, data, hints, elementId);
                        break;
                    }

                    case BarcodeSymbology.Interleaved2Of5:
                    {
                        var payloadWithCheck = NormalizeAndVerifyInterleaved2Of5(data, element.ItfIncludeCheckDigit, elementId);
                        encodedPayload = payloadWithCheck;
                        dualWidthRuns = BuildItf14Runs(payloadWithCheck);
                        matrix = BuildBitMatrixFromDualWidthRuns(dualWidthRuns, wideUnits: 2);
                        displayHri = (element.ItfIncludeCheckDigit && !element.HriHideCheckDigit)
                            ? payloadWithCheck
                            : data;
                        break;
                    }

                    case BarcodeSymbology.Code93:
                    {
                        ValidateCode93(data, elementId);
                        matrix = new Code93Writer().encode(data, BarcodeFormat.CODE_93, 0, 1, hints);
                        break;
                    }

                    case BarcodeSymbology.Codabar:
                    {
                        var fullCodabar = NormalizeAndValidateCodabar(data, element.CodabarStartChar, element.CodabarStopChar, elementId, out var body);
                        encodedPayload = fullCodabar;
                        matrix = new CodaBarWriter().encode(fullCodabar, BarcodeFormat.CODABAR, 0, 1, hints);
                        displayHri = element.HriShowStartStop ? fullCodabar : body;
                        break;
                    }

                    case BarcodeSymbology.Msi:
                    {
                        ValidateDigitsOnly(data, "MSI Plessey", elementId);
                        matrix = new MSIWriter().encode(data, BarcodeFormat.MSI, 0, 1, hints);
                        break;
                    }

                    case BarcodeSymbology.Plessey:
                    {
                        var upper = ValidateAndNormalizePlessey(data, elementId);
                        encodedPayload = upper;
                        var rawMatrix = new PlesseyWriter().encode(upper, BarcodeFormat.PLESSEY, 0, 1, hints);
                        matrix = TrimAndNormalizePlesseyMatrix(rawMatrix);
                        displayHri = upper;
                        break;
                    }

                    case BarcodeSymbology.DataMatrix:
                    case BarcodeSymbology.Gs1DataMatrix:
                    {
                        is2D = true;
                        matrix = EncodeDataMatrix(element, data, hints, elementId, out encodedPayload, out displayHri);
                        break;
                    }

                    case BarcodeSymbology.Pdf417:
                    {
                        is2D = true;
                        matrix = EncodePdf417(element, data, elementId);
                        break;
                    }

                    default:
                        throw new LabelCraftException(
                            LabelCraftErrorCode.BarcodeDataInvalid,
                            $"不支持的条码码制：{element.Symbology}。",
                            elementId: elementId);
                }

                return new EncodedBarcodeMatrix
                {
                    Symbology = element.Symbology,
                    Is2D = is2D,
                    ModulesWidth = matrix.Width,
                    ModulesHeight = matrix.Height,
                    Matrix = matrix,
                    EncodedPayload = encodedPayload,
                    DisplayHriText = displayHri,
                    DualWidthIsWideRuns = dualWidthRuns
                };
            }
            catch (LabelCraftException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    $"条码数据不符合 {element.Symbology} 码制编码规范：{ex.Message}",
                    elementId: elementId);
            }
        }

        public void ValidateClarity(
            EncodedBarcodeMatrix encoded,
            int targetWidthDots,
            int targetHeightDots,
            BarcodeClarityThresholds? thresholds = null,
            string? elementId = null)
        {
            if (encoded == null) throw new ArgumentNullException(nameof(encoded));

            var cfg = thresholds ?? new BarcodeClarityThresholds();
            if (targetWidthDots <= 0 || targetHeightDots <= 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeTooSmall,
                    "条码尺寸过小，无法清晰输出。",
                    elementId: elementId);
            }

            if (!encoded.Is2D)
            {
                var dotsPerModule = (double)targetWidthDots / encoded.ModulesWidth;
                if (dotsPerModule < cfg.Min1DDotsPerModule)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.BarcodeTooSmall,
                        $"一维码 {encoded.Symbology} 在当前分辨率下宽度不足以清晰输出（单模块 {dotsPerModule:F2} dots）。",
                        elementId: elementId);
                }
            }
            else
            {
                var dotsPerModuleX = (double)targetWidthDots / encoded.ModulesWidth;
                var dotsPerModuleY = (double)targetHeightDots / encoded.ModulesHeight;
                var minDots = Math.Min(dotsPerModuleX, dotsPerModuleY);
                if (minDots < cfg.Min2DDotsPerModule)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.BarcodeTooSmall,
                        $"二维码 {encoded.Symbology} 在当前分辨率下尺寸不足以清晰输出（单模块 {minDots:F2} dots）。",
                        elementId: elementId);
                }
            }
        }

        // ------------------------------------------------------------------
        // QR Code
        // ------------------------------------------------------------------

        private static BitMatrix EncodeAztec(
            BarcodeElement element,
            string data,
            Dictionary<EncodeHintType, object> hints,
            string? elementId)
        {
            if (element.AztecErrorCorrectionPercent < 5 || element.AztecErrorCorrectionPercent > 95)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    $"Aztec 纠错百分比 {element.AztecErrorCorrectionPercent} 超出有效范围（5~95）。",
                    elementId: elementId);
            }

            if (element.AztecLayers.HasValue)
            {
                var layers = element.AztecLayers.Value;
                if (layers == 0 || layers < -4 || layers > 32)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.BarcodeDataInvalid,
                        $"Aztec 层数 {layers} 无效（仅支持自动、紧凑层 -4~-1 或标准层 1~32）。",
                        elementId: elementId);
                }
                hints[EncodeHintType.AZTEC_LAYERS] = layers;
            }

            ValidateTextEncodingLossless(data, element.TextEncoding, elementId);
            ApplyCharacterSetHintIfNeeded(hints, element.TextEncoding, data);
            hints[EncodeHintType.ERROR_CORRECTION] = element.AztecErrorCorrectionPercent;

            return new AztecWriter().encode(data, BarcodeFormat.AZTEC, 0, 0, hints);
        }

        private static string NormalizeAndVerifyInterleaved2Of5(string data, bool includeCheckDigit, string? elementId)
        {
            ValidateDigitsOnly(data, "Interleaved 2-of-5", elementId);
            if (includeCheckDigit)
            {
                if (data.Length % 2 == 0)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.BarcodeDataInvalid,
                        "启用 Mod 10 校验位时，Interleaved 2-of-5 输入数据长度必须为奇数位（附加校验位后凑成偶数位）。",
                        elementId: elementId);
                }

                var sum = 0;
                for (var i = 0; i < data.Length; i++)
                {
                    var d = data[data.Length - 1 - i] - '0';
                    sum += (i % 2 == 0) ? d * 3 : d;
                }
                var checkDigit = (10 - (sum % 10)) % 10;
                return data + (char)('0' + checkDigit);
            }

            if (data.Length < 2 || data.Length % 2 != 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    "Interleaved 2-of-5 数据必须为至少 2 位的偶数位纯数字。",
                    elementId: elementId);
            }

            return data;
        }

        private static void ValidateCode93(string data, string? elementId)
        {
            foreach (var c in data)
            {
                if (Code39Alphabet.IndexOf(c) < 0)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.BarcodeDataInvalid,
                        $"Code 93 包含非法字符 '{c}'（仅支持 0-9、大写 A-Z、空格及 - . $ / + %）。",
                        elementId: elementId);
                }
            }
        }

        private static bool IsCodabarGuard(char c)
        {
            var u = char.ToUpperInvariant(c);
            return u == 'A' || u == 'B' || u == 'C' || u == 'D';
        }

        private static string NormalizeAndValidateCodabar(
            string data,
            char startChar,
            char stopChar,
            string? elementId,
            out string body)
        {
            var start = char.ToUpperInvariant(startChar);
            var stop = char.ToUpperInvariant(stopChar);
            if (!IsCodabarGuard(start) || !IsCodabarGuard(stop))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    "Codabar 起始符与终止符仅支持 A、B、C、D。",
                    elementId: elementId);
            }

            string effectiveBody;
            char effectiveStart;
            char effectiveStop;

            if (data.Length >= 3 && IsCodabarGuard(data[0]) && IsCodabarGuard(data[data.Length - 1]))
            {
                effectiveStart = char.ToUpperInvariant(data[0]);
                effectiveStop = char.ToUpperInvariant(data[data.Length - 1]);
                effectiveBody = data.Substring(1, data.Length - 2);
            }
            else
            {
                effectiveStart = start;
                effectiveStop = stop;
                effectiveBody = data;
            }

            if (effectiveBody.Length == 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    "Codabar 数据内容不能为空。",
                    elementId: elementId);
            }

            const string codabarBodyChars = "0123456789-$:/.+";
            foreach (var c in effectiveBody)
            {
                if (codabarBodyChars.IndexOf(c) < 0)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.BarcodeDataInvalid,
                        $"Codabar 包含非法字符 '{c}'（仅支持 0-9 及 - $ : / . +）。",
                        elementId: elementId);
                }
            }

            body = effectiveBody;
            return effectiveStart + effectiveBody + effectiveStop;
        }

        private static void ValidateDigitsOnly(string data, string symbologyName, string? elementId)
        {
            foreach (var c in data)
            {
                if (c < '0' || c > '9')
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.BarcodeDataInvalid,
                        $"{symbologyName} 仅允许纯数字 0~9，发现非法字符 '{c}'。",
                        elementId: elementId);
                }
            }
        }

        private static string ValidateAndNormalizePlessey(string data, string? elementId)
        {
            var upper = data.ToUpperInvariant();
            foreach (var c in upper)
            {
                if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F')))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.BarcodeDataInvalid,
                        $"UK Plessey 仅允许十六进制字符 0~9 与 A~F，发现非法字符 '{c}'。",
                        elementId: elementId);
                }
            }
            return upper;
        }

        private static BitMatrix TrimAndNormalizePlesseyMatrix(BitMatrix raw)
        {
            var left = 0;
            while (left < raw.Width && !raw[left, 0]) left++;
            var right = raw.Width - 1;
            while (right >= left && !raw[right, 0]) right--;

            if (left > right)
            {
                return raw;
            }

            // ZXing PlesseyWriter encodes modules on a 5x grid (B5/W20, B14/W11, B25) with 100-unit margins.
            // Normalize each run by dividing by 5 (rounded) so X-dimension corresponds to 1X narrow bar.
            var runs = new List<(bool isBar, int units)>();
            var cur = raw[left, 0];
            var len = 0;
            var totalUnits = 0;
            for (var x = left; x <= right; x++)
            {
                var bit = raw[x, 0];
                if (bit == cur)
                {
                    len++;
                }
                else
                {
                    var u = Math.Max(1, (int)Math.Round(len / 5.0, MidpointRounding.AwayFromZero));
                    runs.Add((cur, u));
                    totalUnits += u;
                    cur = bit;
                    len = 1;
                }
            }
            if (len > 0)
            {
                var u = Math.Max(1, (int)Math.Round(len / 5.0, MidpointRounding.AwayFromZero));
                runs.Add((cur, u));
                totalUnits += u;
            }

            var normalized = new BitMatrix(totalUnits, 1);
            var pos = 0;
            foreach (var (isBar, units) in runs)
            {
                if (isBar)
                {
                    for (var i = 0; i < units; i++)
                    {
                        normalized[pos + i, 0] = true;
                    }
                }
                pos += units;
            }
            return normalized;
        }

        private static BitMatrix EncodeQrCode(
            BarcodeElement element,
            string data,
            Dictionary<EncodeHintType, object> hints,
            string? elementId)
        {
            if (element.QrModel != 2)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    "QR Code 仅支持标准模型 2。",
                    elementId: elementId);
            }

            if (element.QrVersion.HasValue && (element.QrVersion.Value < 1 || element.QrVersion.Value > 40))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    $"QR Code 版本 {element.QrVersion.Value} 超出有效范围（1~40）。",
                    elementId: elementId);
            }

            if (element.QrMaskPattern.HasValue && (element.QrMaskPattern.Value < 0 || element.QrMaskPattern.Value > 7))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    $"QR Code 掩码 {element.QrMaskPattern.Value} 超出有效范围（0~7）。",
                    elementId: elementId);
            }

            BarcodeTextEncoding effectiveEncoding;
            switch (element.QrStartMode)
            {
                case QrStartMode.Numeric:
                    foreach (var c in data)
                    {
                        if (c < '0' || c > '9')
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.BarcodeDataInvalid,
                                "QR Code 数字开始模式仅允许数字 0~9。",
                                elementId: elementId);
                        }
                    }
                    effectiveEncoding = BarcodeTextEncoding.Iso8859_1;
                    break;

                case QrStartMode.Alphanumeric:
                    foreach (var c in data)
                    {
                        if (QrAlphanumericChars.IndexOf(c) < 0)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.BarcodeDataInvalid,
                                "QR Code 字母数字开始模式仅允许 0-9、大写 A-Z、空格及 $%*+-./: 符号。",
                                elementId: elementId);
                        }
                    }
                    effectiveEncoding = BarcodeTextEncoding.Iso8859_1;
                    break;

                case QrStartMode.Kanji:
                    ValidateQrKanjiShiftJis(data, elementId);
                    effectiveEncoding = BarcodeTextEncoding.ShiftJis;
                    break;

                case QrStartMode.Binary:
                    ValidateTextEncodingLossless(data, element.TextEncoding, elementId);
                    effectiveEncoding = element.TextEncoding;
                    break;

                case QrStartMode.Auto:
                default:
                    ValidateTextEncodingLossless(data, BarcodeTextEncoding.Utf8, elementId);
                    effectiveEncoding = BarcodeTextEncoding.Utf8;
                    break;
            }

            hints[EncodeHintType.ERROR_CORRECTION] = MapQrErrorCorrection(element.QrErrorCorrection);
            ApplyCharacterSetHintIfNeeded(hints, effectiveEncoding, data);

            if (element.QrVersion.HasValue)
            {
                hints[EncodeHintType.QR_VERSION] = element.QrVersion.Value;
            }

            if (element.QrMaskPattern.HasValue)
            {
                hints[EncodeHintType.QR_MASK_PATTERN] = element.QrMaskPattern.Value;
            }

            var matrix = new QRCodeWriter().encode(data, BarcodeFormat.QR_CODE, 0, 0, hints);
            if (element.QrVersion.HasValue)
            {
                var expectedDim = 17 + (4 * element.QrVersion.Value);
                if (matrix.Width != expectedDim || matrix.Height != expectedDim)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.BarcodeDataInvalid,
                        $"数据超出 QR Code 版本 {element.QrVersion.Value} 容量上限。",
                        elementId: elementId);
                }
            }

            return matrix;
        }

        private static ErrorCorrectionLevel MapQrErrorCorrection(QrErrorCorrectionLevel level)
        {
            switch (level)
            {
                case QrErrorCorrectionLevel.L: return ErrorCorrectionLevel.L;
                case QrErrorCorrectionLevel.Q: return ErrorCorrectionLevel.Q;
                case QrErrorCorrectionLevel.H: return ErrorCorrectionLevel.H;
                default: return ErrorCorrectionLevel.M;
            }
        }

        private static void ValidateQrKanjiShiftJis(string data, string? elementId)
        {
            var sjis = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            byte[] bytes;
            try
            {
                bytes = sjis.GetBytes(data);
            }
            catch (EncoderFallbackException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    "QR Code 日本汉字模式包含无法用 Shift-JIS 编码的字符。",
                    elementId: elementId);
            }

            if (bytes.Length == 0 || (bytes.Length % 2) != 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    "QR Code 日本汉字模式仅允许 Shift-JIS 双字节汉字字符。",
                    elementId: elementId);
            }

            for (var i = 0; i < bytes.Length; i += 2)
            {
                var code = (bytes[i] << 8) | bytes[i + 1];
                var validRange = (code >= 0x8140 && code <= 0x9FFC) || (code >= 0xE040 && code <= 0xEBBF);
                if (!validRange)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.BarcodeDataInvalid,
                        "QR Code 日本汉字模式包含超出 ISO/IEC 18004 汉字区段的字符。",
                        elementId: elementId);
                }
            }
        }

        // ------------------------------------------------------------------
        // Data Matrix / GS1 DataMatrix
        // ------------------------------------------------------------------

        private static BitMatrix EncodeDataMatrix(
            BarcodeElement element,
            string data,
            Dictionary<EncodeHintType, object> hints,
            string? elementId,
            out string encodedPayload,
            out string displayHri)
        {
            ValidateTextEncodingLossless(data, element.TextEncoding, elementId);

            var effectivePrefix = element.Symbology == BarcodeSymbology.Gs1DataMatrix
                ? DataMatrixPrefixMode.Gs1Fnc1
                : element.DataMatrixPrefix;

            encodedPayload = data;
            displayHri = data;

            switch (effectivePrefix)
            {
                case DataMatrixPrefixMode.Gs1Fnc1:
                    hints[EncodeHintType.GS1_FORMAT] = true;
                    encodedPayload = NormalizeGs1Payload(data);
                    displayHri = FormatGs1Hri(data, encodedPayload, element.HriGs1Parentheses);
                    break;

                case DataMatrixPrefixMode.Macro05:
                    if (!data.StartsWith("[)>\u001E", StringComparison.Ordinal))
                    {
                        encodedPayload = "[)>\u001E05\u001D" + data + "\u001E\u0004";
                    }
                    break;

                case DataMatrixPrefixMode.Macro06:
                    if (!data.StartsWith("[)>\u001E", StringComparison.Ordinal))
                    {
                        encodedPayload = "[)>\u001E06\u001D" + data + "\u001E\u0004";
                    }
                    break;

                case DataMatrixPrefixMode.ReaderProgramming:
                    // Keep payload clean & decodable across scanners; ZXing DataMatrixWriter encodes standard ECC 200.
                    break;
            }

            ApplyCharacterSetHintIfNeeded(hints, element.TextEncoding, encodedPayload);

            switch (element.DataMatrixShape)
            {
                case DataMatrixShapeMode.AutoRectangle:
                    hints[EncodeHintType.DATA_MATRIX_SHAPE] = SymbolShapeHint.FORCE_RECTANGLE;
                    break;

                case DataMatrixShapeMode.FixedSize:
                {
                    if (!element.DataMatrixFixedWidth.HasValue || element.DataMatrixFixedWidth.Value <= 0 ||
                        !element.DataMatrixFixedHeight.HasValue || element.DataMatrixFixedHeight.Value <= 0)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.BarcodeDataInvalid,
                            "Data Matrix 固定尺寸必须指定正整数宽高。",
                            elementId: elementId);
                    }

                    // ECC 200 rectangular symbols have Width >= Height (e.g. 26x12), normalize if user passed (12, 26)
                    var rawW = element.DataMatrixFixedWidth.Value;
                    var rawH = element.DataMatrixFixedHeight.Value;
                    var dimW = rawW >= rawH ? rawW : rawH;
                    var dimH = rawW >= rawH ? rawH : rawW;

                    var dim = new Dimension(dimW, dimH);
                    hints[EncodeHintType.DATA_MATRIX_SHAPE] = dimW == dimH ? SymbolShapeHint.FORCE_SQUARE : SymbolShapeHint.FORCE_RECTANGLE;
                    hints[EncodeHintType.MIN_SIZE] = dim;
                    hints[EncodeHintType.MAX_SIZE] = dim;

                    var fixedMatrix = new DataMatrixWriter().encode(encodedPayload, BarcodeFormat.DATA_MATRIX, 0, 0, hints);
                    if (fixedMatrix.Width != dimW || fixedMatrix.Height != dimH)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.BarcodeDataInvalid,
                            $"数据无法适配 Data Matrix 固定尺寸 {dimH}×{dimW}。",
                            elementId: elementId);
                    }
                    return fixedMatrix;
                }

                case DataMatrixShapeMode.AutoSquare:
                default:
                    hints[EncodeHintType.DATA_MATRIX_SHAPE] = SymbolShapeHint.FORCE_SQUARE;
                    break;
            }

            return new DataMatrixWriter().encode(encodedPayload, BarcodeFormat.DATA_MATRIX, 0, 0, hints);
        }

        // ------------------------------------------------------------------
        // PDF417 (logical 1-module-per-row BitMatrix so renderer scales by Pdf417RowHeightMultiplier)
        // ------------------------------------------------------------------

        private static BitMatrix EncodePdf417(BarcodeElement element, string data, string? elementId)
        {
            ValidateTextEncodingLossless(data, element.TextEncoding, elementId);

            if (element.Pdf417ErrorCorrectionLevel.HasValue &&
                (element.Pdf417ErrorCorrectionLevel.Value < 0 || element.Pdf417ErrorCorrectionLevel.Value > 8))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    "PDF417 纠错级别必须在 0 到 8 之间。",
                    elementId: elementId);
            }

            if (element.Pdf417Columns.HasValue && (element.Pdf417Columns.Value < 1 || element.Pdf417Columns.Value > 30))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    "PDF417 列数必须在 1 到 30 之间。",
                    elementId: elementId);
            }

            if (element.Pdf417Rows.HasValue && (element.Pdf417Rows.Value < 3 || element.Pdf417Rows.Value > 90))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    "PDF417 行数必须在 3 到 90 之间。",
                    elementId: elementId);
            }

            var hints = new Dictionary<EncodeHintType, object>
            {
                [EncodeHintType.MARGIN] = 0,
                [EncodeHintType.ERROR_CORRECTION] = element.Pdf417ErrorCorrectionLevel ?? 2
            };
            ApplyCharacterSetHintIfNeeded(hints, element.TextEncoding, data);

            if (element.Pdf417Compact)
            {
                hints[EncodeHintType.PDF417_COMPACT] = true;
            }

            if (element.Pdf417Columns.HasValue || element.Pdf417Rows.HasValue)
            {
                var minCols = element.Pdf417Columns ?? 1;
                var maxCols = element.Pdf417Columns ?? 30;
                var minRows = element.Pdf417Rows ?? 3;
                var maxRows = element.Pdf417Rows ?? 90;
                hints[EncodeHintType.PDF417_DIMENSIONS] = new Dimensions(minCols, maxCols, minRows, maxRows);
            }

            var rawMatrix = new PDF417Writer().encode(data, BarcodeFormat.PDF_417, 0, 0, hints);
            if (rawMatrix.Width <= 0 || rawMatrix.Height <= 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    "PDF417 编码结果为空。",
                    elementId: elementId);
            }

            // PDF417Writer in ZXing.Net scales each logical row vertically by a fixed factor (typically 4).
            // Collapse consecutive identical pixel rows into 1 logical row so SkiaLabelRenderer scales cleanly
            // by element.Pdf417RowHeightMultiplier (1X..10X).
            var logicalRows = new List<int>(rawMatrix.Height);
            for (var y = 0; y < rawMatrix.Height; y++)
            {
                if (logicalRows.Count == 0 || !AreMatrixRowsEqual(rawMatrix, logicalRows[logicalRows.Count - 1], y))
                {
                    logicalRows.Add(y);
                }
            }

            var normalized = new BitMatrix(rawMatrix.Width, logicalRows.Count);
            for (var ly = 0; ly < logicalRows.Count; ly++)
            {
                var srcY = logicalRows[ly];
                for (var x = 0; x < rawMatrix.Width; x++)
                {
                    if (rawMatrix[x, srcY])
                    {
                        normalized[x, ly] = true;
                    }
                }
            }

            return normalized;
        }

        private static bool AreMatrixRowsEqual(BitMatrix matrix, int y1, int y2)
        {
            for (var x = 0; x < matrix.Width; x++)
            {
                if (matrix[x, y1] != matrix[x, y2])
                {
                    return false;
                }
            }
            return true;
        }

        // ------------------------------------------------------------------
        // Code 128 / GS1-128 Forced Code Set A / B / C (ISO/IEC 15417)
        // ------------------------------------------------------------------

        private static BitMatrix EncodeCode128ForcedSet(
            string data,
            Code128CodeSetMode codeSet,
            bool isGs1,
            string? elementId)
        {
            var codewords = new List<int>(data.Length + 4);

            switch (codeSet)
            {
                case Code128CodeSetMode.CodeSetA:
                    codewords.Add(103); // Start A
                    if (isGs1) codewords.Add(102); // FNC1
                    foreach (var c in data)
                    {
                        if (isGs1 && c == '\u001D')
                        {
                            codewords.Add(102);
                            continue;
                        }
                        if (c >= 0x20 && c <= 0x5F)
                        {
                            codewords.Add(c - 0x20);
                        }
                        else if (c <= 0x1F)
                        {
                            codewords.Add(c + 64);
                        }
                        else
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.BarcodeDataInvalid,
                                "Code 128 代码集 A 仅支持 ASCII 0x00~0x5F（控制符、数字、大写字母与基础符号，不支持小写字母）。",
                                elementId: elementId);
                        }
                    }
                    break;

                case Code128CodeSetMode.CodeSetB:
                    codewords.Add(104); // Start B
                    if (isGs1) codewords.Add(102); // FNC1
                    foreach (var c in data)
                    {
                        if (isGs1 && c == '\u001D')
                        {
                            codewords.Add(102);
                            continue;
                        }
                        if (c >= 0x20 && c <= 0x7F)
                        {
                            codewords.Add(c - 0x20);
                        }
                        else
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.BarcodeDataInvalid,
                                "Code 128 代码集 B 仅支持可打印 ASCII 字符（0x20~0x7F）。",
                                elementId: elementId);
                        }
                    }
                    break;

                case Code128CodeSetMode.CodeSetC:
                    codewords.Add(105); // Start C
                    if (isGs1) codewords.Add(102); // FNC1

                    var parts = isGs1 ? data.Split('\u001D') : new[] { data };
                    for (var p = 0; p < parts.Length; p++)
                    {
                        if (p > 0) codewords.Add(102); // FNC1 separator
                        var part = parts[p];
                        if ((part.Length % 2) != 0)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.BarcodeDataInvalid,
                                "Code 128 代码集 C 要求偶数位纯数字（0~9）。",
                                elementId: elementId);
                        }
                        for (var i = 0; i < part.Length; i += 2)
                        {
                            if (part[i] < '0' || part[i] > '9' || part[i + 1] < '0' || part[i + 1] > '9')
                            {
                                throw new LabelCraftException(
                                    LabelCraftErrorCode.BarcodeDataInvalid,
                                    "Code 128 代码集 C 仅允许偶数位纯数字（0~9）。",
                                    elementId: elementId);
                            }
                            codewords.Add((part[i] - '0') * 10 + (part[i + 1] - '0'));
                        }
                    }
                    break;

                default:
                    throw new LabelCraftException(
                        LabelCraftErrorCode.BarcodeDataInvalid,
                        $"不支持的 Code 128 代码集：{codeSet}。",
                        elementId: elementId);
            }

            // Compute Mod 103 check digit
            var checksum = codewords[0];
            for (var i = 1; i < codewords.Count; i++)
            {
                checksum += codewords[i] * i;
            }
            codewords.Add(checksum % 103);
            codewords.Add(106); // Stop

            // Total width: each normal codeword = 11 modules, Stop = 13 modules
            var totalWidth = ((codewords.Count - 1) * 11) + 13;
            var matrix = new BitMatrix(totalWidth, 1);
            var pos = 0;
            foreach (var cw in codewords)
            {
                var pattern = Code128Patterns[cw];
                var isBar = true;
                for (var j = 0; j < pattern.Length; j++)
                {
                    var w = pattern[j];
                    if (isBar)
                    {
                        for (var k = 0; k < w; k++)
                        {
                            matrix[pos + k, 0] = true;
                        }
                    }
                    pos += w;
                    isBar = !isBar;
                }
            }

            return matrix;
        }

        // ------------------------------------------------------------------
        // Code 39 (Regular / Full ASCII / Mod 43 / Dual-width runs)
        // ------------------------------------------------------------------

        private static void ValidateCode39Regular(string data, string? elementId)
        {
            foreach (var c in data)
            {
                if (Code39Alphabet.IndexOf(c) < 0)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.BarcodeDataInvalid,
                        "Code 39 (Regular) 仅支持大写字母、数字及 -. $/+% 符号；如需小写或其他 ASCII 字符请切换为 Full ASCII。",
                        elementId: elementId);
                }
            }
        }

        private static string ExpandCode39FullAscii(string data, string? elementId)
        {
            var sb = new StringBuilder(data.Length * 2);
            foreach (var c in data)
            {
                if (c > 0x7F)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.BarcodeDataInvalid,
                        "Code 39 (Full ASCII) 仅支持标准 7 位 ASCII 字符（0x00~0x7F）。",
                        elementId: elementId);
                }
                sb.Append(Code39FullAsciiMap[c]);
            }
            return sb.ToString();
        }

        private static char ComputeCode39Mod43CheckChar(string regularData)
        {
            var sum = 0;
            foreach (var c in regularData)
            {
                var idx = Code39Alphabet.IndexOf(c);
                if (idx >= 0) sum += idx;
            }
            return Code39Alphabet[sum % 43];
        }

        private static bool[] BuildCode39Runs(string regularData)
        {
            // Each character: 9 elements (bar, space, bar, space, bar, space, bar, space, bar)
            // Separated by 1 narrow space between characters; wrapped with start '*' and stop '*'
            var charCount = regularData.Length + 2;
            var totalRuns = (charCount * 9) + (charCount - 1);
            var runs = new bool[totalRuns];
            var pos = 0;

            void AppendPattern(string pat, bool appendInterCharGap)
            {
                for (var i = 0; i < 9; i++)
                {
                    runs[pos++] = pat[i] == '1';
                }
                if (appendInterCharGap)
                {
                    runs[pos++] = false; // narrow inter-character space
                }
            }

            AppendPattern(Code39StartStopPattern, true);
            for (var i = 0; i < regularData.Length; i++)
            {
                var idx = Code39Alphabet.IndexOf(regularData[i]);
                AppendPattern(Code39Patterns[idx], true);
            }
            AppendPattern(Code39StartStopPattern, false);

            return runs;
        }

        // ------------------------------------------------------------------
        // ITF-14 (Dual-width runs)
        // ------------------------------------------------------------------

        private static bool[] BuildItf14Runs(string digits14)
        {
            // Start: 4 narrow (b, s, b, s)
            // 7 pairs * 10 interleaved elements = 70
            // Stop: 3 elements (wide bar, narrow space, narrow bar)
            var runs = new bool[4 + (digits14.Length * 5) + 3];
            var pos = 0;

            // Start: nnnn
            runs[pos++] = false;
            runs[pos++] = false;
            runs[pos++] = false;
            runs[pos++] = false;

            for (var i = 0; i < digits14.Length; i += 2)
            {
                var barPat = ItfDigitPatterns[digits14[i] - '0'];
                var spcPat = ItfDigitPatterns[digits14[i + 1] - '0'];
                for (var j = 0; j < 5; j++)
                {
                    runs[pos++] = barPat[j] == '1';
                    runs[pos++] = spcPat[j] == '1';
                }
            }

            // Stop: wnn
            runs[pos++] = true;
            runs[pos++] = false;
            runs[pos++] = false;

            return runs;
        }

        private static BitMatrix BuildBitMatrixFromDualWidthRuns(bool[] runs, int wideUnits)
        {
            var totalModules = 0;
            for (var i = 0; i < runs.Length; i++)
            {
                totalModules += runs[i] ? wideUnits : 1;
            }

            var matrix = new BitMatrix(totalModules, 1);
            var x = 0;
            for (var i = 0; i < runs.Length; i++)
            {
                var w = runs[i] ? wideUnits : 1;
                if ((i & 1) == 0) // bar
                {
                    for (var k = 0; k < w; k++)
                    {
                        matrix[x + k, 0] = true;
                    }
                }
                x += w;
            }
            return matrix;
        }

        // ------------------------------------------------------------------
        // EAN / UPC / ITF-14 Check Digit Auto-Compute & Strict Verification
        // ------------------------------------------------------------------

        private static string NormalizeAndVerifyMod10(
            string data,
            int withoutCheckLen,
            int withCheckLen,
            string name,
            bool oddWeightFirst,
            string? elementId)
        {
            EnsureDigitsAndLength(data, withoutCheckLen, withCheckLen, name, elementId);
            var body = data.Substring(0, withoutCheckLen);
            var expectedCheck = ComputeMod10CheckDigit(body, oddWeightFirst);

            if (data.Length == withoutCheckLen)
            {
                return body + expectedCheck;
            }

            if (data[withCheckLen - 1] != expectedCheck)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    $"{name} 检验位错误：末位应为「{expectedCheck}」，实际为「{data[withCheckLen - 1]}」。",
                    elementId: elementId);
            }

            return data;
        }

        private static char ComputeMod10CheckDigit(string digits, bool oddWeightFirst)
        {
            var sum = 0;
            for (var i = 0; i < digits.Length; i++)
            {
                var d = digits[i] - '0';
                var weight = ((i % 2) == 0) ? (oddWeightFirst ? 3 : 1) : (oddWeightFirst ? 1 : 3);
                sum += d * weight;
            }
            var check = (10 - (sum % 10)) % 10;
            return (char)('0' + check);
        }

        private static string NormalizeAndVerifyUpcE(string data, string? elementId)
        {
            EnsureDigitsAndLength(data, 7, 8, "UPC-E", elementId);
            if (data[0] != '0' && data[0] != '1')
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    "UPC-E 首位数字必须为 0 或 1。",
                    elementId: elementId);
            }

            var upcA11 = ConvertUpcE7ToUpcA11(data.Substring(0, 7));
            var expectedCheck = ComputeMod10CheckDigit(upcA11, oddWeightFirst: true);
            if (data.Length == 7)
            {
                return data + expectedCheck;
            }

            if (data[7] != expectedCheck)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    $"UPC-E 检验位错误：末位应为「{expectedCheck}」，实际为「{data[7]}」。",
                    elementId: elementId);
            }

            return data;
        }

        private static string ConvertUpcE7ToUpcA11(string upcE7)
        {
            var ns = upcE7[0];
            var d1 = upcE7[1];
            var d2 = upcE7[2];
            var d3 = upcE7[3];
            var d4 = upcE7[4];
            var d5 = upcE7[5];
            var last = upcE7[6];

            switch (last)
            {
                case '0':
                case '1':
                case '2':
                    return $"{ns}{d1}{d2}{last}0000{d3}{d4}{d5}";
                case '3':
                    return $"{ns}{d1}{d2}{d3}00000{d4}{d5}";
                case '4':
                    return $"{ns}{d1}{d2}{d3}{d4}00000{d5}";
                default:
                    return $"{ns}{d1}{d2}{d3}{d4}{d5}0000{last}";
            }
        }

        // ------------------------------------------------------------------
        // Text Encoding & GS1 Helpers
        // ------------------------------------------------------------------

        public static string GetCharsetName(BarcodeTextEncoding encoding)
        {
            switch (encoding)
            {
                case BarcodeTextEncoding.Gb2312: return "GB2312";
                case BarcodeTextEncoding.ShiftJis: return "Shift_JIS";
                case BarcodeTextEncoding.Iso8859_1: return "ISO-8859-1";
                default: return "UTF-8";
            }
        }

        private static Encoding GetEncoding(BarcodeTextEncoding encoding)
        {
            switch (encoding)
            {
                case BarcodeTextEncoding.Gb2312:
                    return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                case BarcodeTextEncoding.ShiftJis:
                    return Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                case BarcodeTextEncoding.Iso8859_1:
                    return Encoding.GetEncoding(28591, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                default:
                    return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            }
        }

        private static bool IsAllAscii7Bit(string s)
        {
            foreach (var c in s)
            {
                if (c > 0x7F)
                {
                    return false;
                }
            }
            return true;
        }

        private static void ApplyCharacterSetHintIfNeeded(
            IDictionary<EncodeHintType, object> hints,
            BarcodeTextEncoding encoding,
            string payload)
        {
            switch (encoding)
            {
                case BarcodeTextEncoding.Iso8859_1:
                    // ZXing defaults to ISO-8859-1 single-byte encoding; omitting CHARACTER_SET avoids spurious ECI headers.
                    return;

                case BarcodeTextEncoding.Utf8:
                    if (!IsAllAscii7Bit(payload))
                    {
                        hints[EncodeHintType.CHARACTER_SET] = "UTF-8";
                    }
                    return;

                case BarcodeTextEncoding.Gb2312:
                    hints[EncodeHintType.CHARACTER_SET] = "GB2312";
                    return;

                case BarcodeTextEncoding.ShiftJis:
                    hints[EncodeHintType.CHARACTER_SET] = "Shift_JIS";
                    return;
            }
        }

        private static void ValidateTextEncodingLossless(string data, BarcodeTextEncoding textEncoding, string? elementId)
        {
            var enc = GetEncoding(textEncoding);
            try
            {
                _ = enc.GetBytes(data);
            }
            catch (EncoderFallbackException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    $"条码数据包含无法使用 {GetCharsetName(textEncoding)} 编码表示的字符。",
                    elementId: elementId);
            }
        }

        private static bool IsFixedLengthGs1Ai(string ai)
        {
            if (string.IsNullOrEmpty(ai)) return false;

            if (ai.Length == 2)
            {
                return ai == "00" || ai == "01" || ai == "02" || ai == "03" || ai == "04" ||
                       ai == "11" || ai == "12" || ai == "13" || ai == "14" || ai == "15" ||
                       ai == "16" || ai == "17" || ai == "18" || ai == "19" || ai == "20";
            }

            if (ai.Length == 3 && ai.StartsWith("41", StringComparison.Ordinal) && ai[2] >= '0' && ai[2] <= '7')
            {
                return true;
            }

            if (ai.Length == 4 && ai[0] == '3' && ai[1] >= '1' && ai[1] <= '6' && char.IsDigit(ai[2]) && char.IsDigit(ai[3]))
            {
                return true;
            }

            return false;
        }

        private static string NormalizeGs1Payload(string data)
        {
            if (!data.Contains("("))
            {
                return data;
            }

            var sb = new StringBuilder(data.Length + 4);
            var i = 0;
            while (i < data.Length)
            {
                if (data[i] == '(')
                {
                    var closeIdx = data.IndexOf(')', i + 1);
                    if (closeIdx > i + 1)
                    {
                        var ai = data.Substring(i + 1, closeIdx - i - 1);
                        var nextOpen = data.IndexOf('(', closeIdx + 1);
                        var value = nextOpen > closeIdx
                            ? data.Substring(closeIdx + 1, nextOpen - closeIdx - 1)
                            : data.Substring(closeIdx + 1);

                        sb.Append(ai);
                        sb.Append(value);

                        var hasFollowingAi = nextOpen > closeIdx;
                        if (hasFollowingAi && !IsFixedLengthGs1Ai(ai))
                        {
                            sb.Append('\u001D');
                        }

                        i = hasFollowingAi ? nextOpen : data.Length;
                        continue;
                    }
                }

                sb.Append(data[i]);
                i++;
            }

            return sb.ToString();
        }

        private static string FormatGs1Hri(string rawData, string normalizedPayload, bool useParentheses)
        {
            if (!useParentheses)
            {
                return normalizedPayload.Replace("\u001D", string.Empty);
            }

            if (rawData.Contains("(") && rawData.Contains(")"))
            {
                return rawData.Replace("\u001D", string.Empty);
            }

            // Auto-format common GS1 AIs into (AI)value pairs from unparenthesized payload
            var sb = new StringBuilder(normalizedPayload.Length + 8);
            var idx = 0;
            while (idx < normalizedPayload.Length)
            {
                if (normalizedPayload[idx] == '\u001D')
                {
                    idx++;
                    continue;
                }

                var remaining = normalizedPayload.Length - idx;
                if (remaining >= 2 && TryMatchKnownGs1Ai(normalizedPayload, idx, out var aiLen, out var fixedValLen))
                {
                    var ai = normalizedPayload.Substring(idx, aiLen);
                    idx += aiLen;
                    sb.Append('(').Append(ai).Append(')');

                    if (fixedValLen > 0)
                    {
                        var take = Math.Min(fixedValLen, normalizedPayload.Length - idx);
                        sb.Append(normalizedPayload, idx, take);
                        idx += take;
                    }
                    else
                    {
                        var gsIdx = normalizedPayload.IndexOf('\u001D', idx);
                        if (gsIdx >= 0)
                        {
                            sb.Append(normalizedPayload, idx, gsIdx - idx);
                            idx = gsIdx + 1;
                        }
                        else
                        {
                            sb.Append(normalizedPayload, idx, normalizedPayload.Length - idx);
                            idx = normalizedPayload.Length;
                        }
                    }
                }
                else
                {
                    sb.Append(normalizedPayload, idx, remaining);
                    break;
                }
            }

            return sb.ToString();
        }

        private static bool TryMatchKnownGs1Ai(string payload, int offset, out int aiLen, out int fixedValLen)
        {
            aiLen = 0;
            fixedValLen = 0;
            var rem = payload.Length - offset;
            if (rem < 2 || !char.IsDigit(payload[offset]) || !char.IsDigit(payload[offset + 1]))
            {
                return false;
            }

            var ai2 = payload.Substring(offset, 2);
            switch (ai2)
            {
                case "00": aiLen = 2; fixedValLen = 18; return true;
                case "01":
                case "02": aiLen = 2; fixedValLen = 14; return true;
                case "11":
                case "12":
                case "13":
                case "14":
                case "15":
                case "16":
                case "17": aiLen = 2; fixedValLen = 6; return true;
                case "20": aiLen = 2; fixedValLen = 2; return true;
                case "10":
                case "21":
                case "22": aiLen = 2; fixedValLen = 0; return true;
            }

            if (rem >= 4 && payload[offset] == '3' && payload[offset + 1] >= '1' && payload[offset + 1] <= '6' &&
                char.IsDigit(payload[offset + 2]) && char.IsDigit(payload[offset + 3]))
            {
                aiLen = 4;
                fixedValLen = 6;
                return true;
            }

            if (rem >= 3 && payload[offset] == '4' && payload[offset + 1] == '1' &&
                payload[offset + 2] >= '0' && payload[offset + 2] <= '7')
            {
                aiLen = 3;
                fixedValLen = 13;
                return true;
            }

            return false;
        }

        private static void EnsureDigitsAndLength(string data, int minLen, int maxLen, string name, string? elementId)
        {
            if (data.Length < minLen || data.Length > maxLen)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.BarcodeDataInvalid,
                    $"{name} 数据长度必须为 {minLen}" + (minLen == maxLen ? string.Empty : $" 或 {maxLen}") + " 位数字。",
                    elementId: elementId);
            }

            foreach (var c in data)
            {
                if (c < '0' || c > '9')
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.BarcodeDataInvalid,
                        $"{name} 仅允许纯数字字符。",
                        elementId: elementId);
                }
            }
        }
    }
}
