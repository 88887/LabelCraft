using System;
using System.Collections.Generic;
using System.Text;
using LabelCraft.Core.Models;

namespace LabelCraft.Rendering.Barcodes
{
    /// <summary>
    /// Formats barcode Human Readable Interpretation (HRI) text with per-segment visibility
    /// (<see cref="DataSegment.HriVisible"/>) per ADR-0004 (T2.8-P2).
    /// </summary>
    public static class BarcodeHriFormatter
    {
        /// <summary>
        /// Computes the final display HRI text for a barcode element.
        /// Encoded payload is never modified; <see cref="BarcodeElement.ShowHumanReadableText"/> takes precedence.
        /// </summary>
        public static string FormatDisplayHri(
            BarcodeElement element,
            EncodedBarcodeMatrix encoded,
            string fullRawData,
            IReadOnlyList<string>? resolvedSegmentValues)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            if (encoded == null) throw new ArgumentNullException(nameof(encoded));

            // Master HRI toggle takes precedence
            if (!element.ShowHumanReadableText)
            {
                return string.Empty;
            }

            var defaultHri = string.IsNullOrEmpty(encoded.DisplayHriText) ? (fullRawData ?? string.Empty) : encoded.DisplayHriText;

            var segments = element.Segments;
            if (segments == null || segments.Count == 0)
            {
                return defaultHri;
            }

            var allVisible = true;
            var anyVisible = false;
            for (var i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                var vis = seg == null || seg.HriVisible;
                if (vis) anyVisible = true;
                else allVisible = false;
            }

            // All selected -> 100% identical to existing formatter
            if (allVisible)
            {
                return defaultHri;
            }

            // None selected -> empty
            if (!anyVisible)
            {
                return string.Empty;
            }

            // Fail-closed: hidden segments exist, so never fall back to full defaultHri when segment values are missing or mismatched.
            if (resolvedSegmentValues == null || resolvedSegmentValues.Count != segments.Count)
            {
                return string.Empty;
            }

            // Determine last non-empty segment (owner of any trailing/auto-generated check digit)
            var lastNonEmptyIdx = -1;
            for (var i = segments.Count - 1; i >= 0; i--)
            {
                if (!string.IsNullOrEmpty(resolvedSegmentValues[i]))
                {
                    lastNonEmptyIdx = i;
                    break;
                }
            }

            var lastNonEmptyVisible = lastNonEmptyIdx >= 0 && (segments[lastNonEmptyIdx]?.HriVisible ?? true);

            // Build full payload with per-character visibility mask and visible concatenation
            var totalLen = 0;
            for (var i = 0; i < segments.Count; i++)
            {
                totalLen += (resolvedSegmentValues[i] ?? string.Empty).Length;
            }

            var fullPayloadBuilder = new StringBuilder(totalLen);
            var charVisible = new bool[totalLen];
            var visibleConcatBuilder = new StringBuilder(totalLen);
            var pos = 0;

            for (var i = 0; i < segments.Count; i++)
            {
                var val = resolvedSegmentValues[i] ?? string.Empty;
                var isVis = segments[i]?.HriVisible ?? true;
                if (val.Length > 0)
                {
                    fullPayloadBuilder.Append(val);
                    for (var k = 0; k < val.Length; k++)
                    {
                        charVisible[pos++] = isVis;
                    }
                    if (isVis)
                    {
                        visibleConcatBuilder.Append(val);
                    }
                }
            }

            var visibleConcat = visibleConcatBuilder.ToString();
            if (visibleConcat.Length == 0)
            {
                return string.Empty;
            }

            var fullPayload = fullPayloadBuilder.ToString();

            switch (element.Symbology)
            {
                case BarcodeSymbology.Code39:
                    return FormatCode39SegmentedHri(element, encoded, visibleConcat, lastNonEmptyVisible);

                case BarcodeSymbology.Ean13:
                    return FormatFixedLengthCheckDigitHri(element, encoded, fullRawData ?? string.Empty, visibleConcat, lastNonEmptyVisible, dataLenWithoutCheck: 12);

                case BarcodeSymbology.Ean8:
                    return FormatFixedLengthCheckDigitHri(element, encoded, fullRawData ?? string.Empty, visibleConcat, lastNonEmptyVisible, dataLenWithoutCheck: 7);

                case BarcodeSymbology.UpcA:
                    return FormatFixedLengthCheckDigitHri(element, encoded, fullRawData ?? string.Empty, visibleConcat, lastNonEmptyVisible, dataLenWithoutCheck: 11);

                case BarcodeSymbology.UpcE:
                    return FormatFixedLengthCheckDigitHri(element, encoded, fullRawData ?? string.Empty, visibleConcat, lastNonEmptyVisible, dataLenWithoutCheck: 7);

                case BarcodeSymbology.Itf14:
                    return FormatFixedLengthCheckDigitHri(element, encoded, fullRawData ?? string.Empty, visibleConcat, lastNonEmptyVisible, dataLenWithoutCheck: 13);

                case BarcodeSymbology.Gs1_128:
                case BarcodeSymbology.Gs1DataMatrix:
                case BarcodeSymbology.Gs1QrCode:
                    return FormatGs1SegmentedHri(fullPayload, charVisible, element.HriGs1Parentheses);

                case BarcodeSymbology.Interleaved2Of5:
                    if (element.ItfIncludeCheckDigit &&
                        lastNonEmptyVisible &&
                        !element.HriHideCheckDigit &&
                        !string.IsNullOrEmpty(encoded.EncodedPayload) &&
                        encoded.EncodedPayload.Length == fullPayload.Length + 1)
                    {
                        return visibleConcat + encoded.EncodedPayload[encoded.EncodedPayload.Length - 1];
                    }
                    return visibleConcat;

                case BarcodeSymbology.Codabar:
                    if (element.HriShowStartStop &&
                        !string.IsNullOrEmpty(encoded.EncodedPayload) &&
                        encoded.EncodedPayload.Length >= 2)
                    {
                        return encoded.EncodedPayload[0] + visibleConcat + encoded.EncodedPayload[encoded.EncodedPayload.Length - 1];
                    }
                    return visibleConcat;

                case BarcodeSymbology.DataMatrix:
                    if (element.DataMatrixPrefix == DataMatrixPrefixMode.Gs1Fnc1)
                    {
                        return FormatGs1SegmentedHri(fullPayload, charVisible, element.HriGs1Parentheses);
                    }
                    return visibleConcat;

                default:
                    return visibleConcat;
            }
        }

        private static string FormatCode39SegmentedHri(
            BarcodeElement element,
            EncodedBarcodeMatrix encoded,
            string visibleConcat,
            bool lastNonEmptyVisible)
        {
            var body = visibleConcat;
            if (element.Code39IncludeCheckDigit &&
                lastNonEmptyVisible &&
                !element.HriHideCheckDigit &&
                !string.IsNullOrEmpty(encoded.EncodedPayload))
            {
                var checkChar = encoded.EncodedPayload[encoded.EncodedPayload.Length - 1];
                body = visibleConcat + checkChar;
            }

            return element.HriShowStartStop ? "*" + body + "*" : body;
        }

        private static string FormatFixedLengthCheckDigitHri(
            BarcodeElement element,
            EncodedBarcodeMatrix encoded,
            string fullRawData,
            string visibleConcat,
            bool lastNonEmptyVisible,
            int dataLenWithoutCheck)
        {
            var fullLen = dataLenWithoutCheck + 1;
            var isAutoGeneratedCheck = fullRawData.Length == dataLenWithoutCheck;
            var isExplicitCheck = fullRawData.Length == fullLen;

            if (isAutoGeneratedCheck)
            {
                // Auto-generated check digit is shown ONLY when its source last segment is visible and HideCheckDigit is false
                if (lastNonEmptyVisible &&
                    !element.HriHideCheckDigit &&
                    !string.IsNullOrEmpty(encoded.EncodedPayload) &&
                    encoded.EncodedPayload.Length == fullLen)
                {
                    return visibleConcat + encoded.EncodedPayload[fullLen - 1];
                }
                return visibleConcat;
            }

            if (isExplicitCheck)
            {
                // Explicit check digit resides at the end of the last non-empty segment.
                // If HideCheckDigit is true and the last segment is visible, remove ONLY that trailing check digit;
                // if the last segment is already hidden, do NOT strip characters from other segments.
                if (element.HriHideCheckDigit && lastNonEmptyVisible && visibleConcat.Length > 0)
                {
                    return visibleConcat.Substring(0, visibleConcat.Length - 1);
                }
                return visibleConcat;
            }

            return visibleConcat;
        }

        private static string FormatGs1SegmentedHri(string fullPayload, bool[] charVisible, bool useParentheses)
        {
            if (string.IsNullOrEmpty(fullPayload))
            {
                return string.Empty;
            }

            if (!useParentheses)
            {
                var plain = new StringBuilder(fullPayload.Length);
                for (var i = 0; i < fullPayload.Length; i++)
                {
                    if (!charVisible[i]) continue;
                    var c = fullPayload[i];
                    if (c == '(' || c == ')' || c == '\u001D') continue;
                    plain.Append(c);
                }
                return plain.ToString();
            }

            if (fullPayload.IndexOf('(') >= 0 && fullPayload.IndexOf(')') >= 0)
            {
                return FormatExplicitParenthesizedGs1Hri(fullPayload, charVisible);
            }

            // Parse GS1 AIs across the FULL payload so leading, trailing, or middle hidden segments
            // are accurately tracked. Format with parentheses ONLY when the entire AI (code + value)
            // lies strictly within visible characters; any AI spanning a hidden segment emits its
            // visible characters verbatim without parentheses.
            var sb = new StringBuilder(fullPayload.Length + 8);
            var idx = 0;
            while (idx < fullPayload.Length)
            {
                if (fullPayload[idx] == '\u001D')
                {
                    idx++;
                    continue;
                }

                var remaining = fullPayload.Length - idx;
                if (remaining >= 2 && TryMatchKnownGs1Ai(fullPayload, idx, out var aiLen, out var fixedValLen))
                {
                    if (fixedValLen > 0)
                    {
                        if (remaining < aiLen + fixedValLen)
                        {
                            AppendVisibleVerbatim(sb, fullPayload, charVisible, idx, fullPayload.Length);
                            break;
                        }

                        var tokenEnd = idx + aiLen + fixedValLen;
                        if (IsRangeFullyVisible(charVisible, idx, tokenEnd))
                        {
                            sb.Append('(').Append(fullPayload, idx, aiLen).Append(')');
                            sb.Append(fullPayload, idx + aiLen, fixedValLen);
                        }
                        else
                        {
                            AppendVisibleVerbatim(sb, fullPayload, charVisible, idx, tokenEnd);
                        }

                        idx = tokenEnd;
                    }
                    else
                    {
                        var valStart = idx + aiLen;
                        var gsIdx = fullPayload.IndexOf('\u001D', valStart);
                        var valEnd = gsIdx >= 0 ? gsIdx : fullPayload.Length;
                        var valLen = valEnd - valStart;

                        if (valLen > 0 && IsRangeFullyVisible(charVisible, idx, valEnd))
                        {
                            sb.Append('(').Append(fullPayload, idx, aiLen).Append(')');
                            sb.Append(fullPayload, valStart, valLen);
                        }
                        else
                        {
                            AppendVisibleVerbatim(sb, fullPayload, charVisible, idx, valEnd);
                        }

                        idx = gsIdx >= 0 ? gsIdx + 1 : fullPayload.Length;
                    }
                }
                else
                {
                    AppendVisibleVerbatim(sb, fullPayload, charVisible, idx, fullPayload.Length);
                    break;
                }
            }

            return sb.ToString();
        }

        private static string FormatExplicitParenthesizedGs1Hri(string fullPayload, bool[] charVisible)
        {
            var sb = new StringBuilder(fullPayload.Length);
            var idx = 0;
            while (idx < fullPayload.Length)
            {
                if (fullPayload[idx] == '\u001D')
                {
                    idx++;
                    continue;
                }

                if (TryParseExplicitAiTag(fullPayload, idx, out var closeParenIdx))
                {
                    var valStart = closeParenIdx + 1;
                    var scan = valStart;
                    while (scan < fullPayload.Length &&
                           fullPayload[scan] != '\u001D' &&
                           !TryParseExplicitAiTag(fullPayload, scan, out _))
                    {
                        scan++;
                    }

                    var valEnd = scan;
                    if (valEnd > valStart && IsRangeFullyVisible(charVisible, idx, valEnd))
                    {
                        sb.Append(fullPayload, idx, valEnd - idx);
                    }
                    else
                    {
                        AppendVisibleStripParens(sb, fullPayload, charVisible, idx, valEnd);
                    }

                    idx = scan < fullPayload.Length && fullPayload[scan] == '\u001D' ? scan + 1 : scan;
                }
                else
                {
                    var nextTag = idx + 1;
                    while (nextTag < fullPayload.Length &&
                           fullPayload[nextTag] != '\u001D' &&
                           !TryParseExplicitAiTag(fullPayload, nextTag, out _))
                    {
                        nextTag++;
                    }

                    AppendVisibleStripParens(sb, fullPayload, charVisible, idx, nextTag);
                    idx = nextTag < fullPayload.Length && fullPayload[nextTag] == '\u001D' ? nextTag + 1 : nextTag;
                }
            }

            return sb.ToString();
        }

        private static bool TryParseExplicitAiTag(string text, int start, out int closeParenIdx)
        {
            closeParenIdx = -1;
            if (start >= text.Length || text[start] != '(') return false;
            var p = start + 1;
            var digitCount = 0;
            while (p < text.Length && char.IsDigit(text[p]) && digitCount < 4)
            {
                p++;
                digitCount++;
            }

            if (digitCount < 2 || p >= text.Length || text[p] != ')') return false;
            closeParenIdx = p;
            return true;
        }

        private static void AppendVisibleStripParens(StringBuilder sb, string text, bool[] charVisible, int start, int endExclusive)
        {
            for (var i = start; i < endExclusive; i++)
            {
                if (!charVisible[i]) continue;
                var c = text[i];
                if (c == '(' || c == ')' || c == '\u001D') continue;
                sb.Append(c);
            }
        }

        private static bool IsRangeFullyVisible(bool[] charVisible, int start, int endExclusive)
        {
            for (var i = start; i < endExclusive; i++)
            {
                if (!charVisible[i]) return false;
            }
            return true;
        }

        private static void AppendVisibleVerbatim(StringBuilder sb, string text, bool[] charVisible, int start, int endExclusive)
        {
            for (var i = start; i < endExclusive; i++)
            {
                if (!charVisible[i]) continue;
                var c = text[i];
                if (c == '\u001D') continue;
                sb.Append(c);
            }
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
    }
}
