using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;

namespace LabelCraft.Printing.Backends
{
    public sealed class ZplGfaChunk
    {
        public bool IsEmpty { get; set; }
        public int OffsetX { get; set; }
        public int OffsetY { get; set; }
        public int BytesPerRow { get; set; }
        public int TotalBytes { get; set; }
        public string EncodedData { get; set; } = string.Empty;

        public string BuildFieldCommand(int baseX = 0, int baseY = 0)
        {
            if (IsEmpty || TotalBytes <= 0 || BytesPerRow <= 0)
            {
                return string.Empty;
            }

            var fx = Math.Max(0, baseX + OffsetX);
            var fy = Math.Max(0, baseY + OffsetY);
            return $"^FO{fx},{fy}^GFA,{TotalBytes},{TotalBytes},{BytesPerRow},{EncodedData}^FS";
        }
    }

    /// <summary>
    /// High-speed 1bpp tight-cropped ZPL II Type-A ASCII RLE encoder (^GFA) with zero LOH SKColor[] allocation.
    /// Follows Zebra ZPL II Programming Guide compression rules:
    ///   ':' = repeat previous row
    ///   ',' = fill remainder of row with '0' (white)
    ///   '!' = fill remainder of row with 'F' (black)
    ///   'G'..'Y' = 1..19 repeat count (uppercase 'Z' is strictly forbidden per ZPL II)
    ///   'g'..'z' = 20..400 repeat count in steps of 20
    /// </summary>
    public static class ZplGfaRleEncoder
    {
        private static readonly char[] HexChars = "0123456789ABCDEF".ToCharArray();

        public static ZplGfaChunk Encode1BppBitmap(SKBitmap bitmap, bool useRleCompression = true, bool trimWhiteMargins = true)
        {
            if (bitmap == null) throw new ArgumentNullException(nameof(bitmap));

            var width = bitmap.Width;
            var height = bitmap.Height;
            if (width <= 0 || height <= 0)
            {
                return new ZplGfaChunk { IsEmpty = true };
            }

            var fullBytesPerRow = (width + 7) / 8;
            var packed = PackTo1BppBytes(bitmap, fullBytesPerRow);

            var minY = 0;
            var maxY = height - 1;
            var minByteX = 0;
            var maxByteX = fullBytesPerRow - 1;

            if (trimWhiteMargins)
            {
                minY = height;
                maxY = -1;
                minByteX = fullBytesPerRow;
                maxByteX = -1;

                for (var y = 0; y < height; y++)
                {
                    var rowOffset = y * fullBytesPerRow;
                    for (var bx = 0; bx < fullBytesPerRow; bx++)
                    {
                        if (packed[rowOffset + bx] != 0)
                        {
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                            if (bx < minByteX) minByteX = bx;
                            if (bx > maxByteX) maxByteX = bx;
                        }
                    }
                }

                if (maxY < minY || maxByteX < minByteX)
                {
                    return new ZplGfaChunk { IsEmpty = true };
                }
            }

            var cropH = maxY - minY + 1;
            var cropBytesPerRow = maxByteX - minByteX + 1;
            var totalBytes = cropBytesPerRow * cropH;

            string encoded;
            if (!useRleCompression)
            {
                var hex = new StringBuilder(totalBytes * 2);
                for (var y = minY; y <= maxY; y++)
                {
                    var rowOffset = y * fullBytesPerRow;
                    for (var bx = minByteX; bx <= maxByteX; bx++)
                    {
                        var b = packed[rowOffset + bx];
                        hex.Append(HexChars[b >> 4]);
                        hex.Append(HexChars[b & 0x0F]);
                    }
                }
                encoded = hex.ToString();
            }
            else
            {
                encoded = CompressRowsToZplAsciiRle(packed, fullBytesPerRow, minY, maxY, minByteX, maxByteX);
            }

            return new ZplGfaChunk
            {
                IsEmpty = false,
                OffsetX = minByteX * 8,
                OffsetY = minY,
                BytesPerRow = cropBytesPerRow,
                TotalBytes = totalBytes,
                EncodedData = encoded
            };
        }

        private static byte[] PackTo1BppBytes(SKBitmap bitmap, int bytesPerRow)
        {
            var width = bitmap.Width;
            var height = bitmap.Height;
            var packed = new byte[bytesPerRow * height];

            if (bitmap.ColorType == SKColorType.Bgra8888)
            {
                var basePtr = bitmap.GetPixels();
                if (basePtr != IntPtr.Zero)
                {
                    var srcRowBytes = bitmap.RowBytes;
                    var srcRowBuffer = new byte[srcRowBytes];
                    for (var y = 0; y < height; y++)
                    {
                        var rowPtr = IntPtr.Add(basePtr, y * srcRowBytes);
                        Marshal.Copy(rowPtr, srcRowBuffer, 0, srcRowBytes);
                        var dstRowOffset = y * bytesPerRow;

                        for (var x = 0; x < width; x++)
                        {
                            var idx = x << 2;
                            var b = srcRowBuffer[idx];
                            var g = srcRowBuffer[idx + 1];
                            var r = srcRowBuffer[idx + 2];
                            var lum = (r * 299 + g * 587 + b * 114) / 1000;
                            if (lum < 128)
                            {
                                packed[dstRowOffset + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                            }
                        }
                    }
                    return packed;
                }
            }

            var pixels = bitmap.Pixels;
            for (var y = 0; y < height; y++)
            {
                var srcRow = y * width;
                var dstRowOffset = y * bytesPerRow;
                for (var x = 0; x < width; x++)
                {
                    var c = pixels[srcRow + x];
                    var lum = (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000;
                    if (lum < 128)
                    {
                        packed[dstRowOffset + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                }
            }

            return packed;
        }

        private static string CompressRowsToZplAsciiRle(
            byte[] packed,
            int fullBytesPerRow,
            int minY,
            int maxY,
            int minByteX,
            int maxByteX)
        {
            var cropBytesPerRow = maxByteX - minByteX + 1;
            var hexLen = cropBytesPerRow * 2;
            var currentHex = new char[hexLen];
            var previousHex = new char[hexLen];
            var hasPrevious = false;
            var sb = new StringBuilder(Math.Max(64, (maxY - minY + 1) * Math.Min(hexLen, 32)));

            for (var y = minY; y <= maxY; y++)
            {
                var rowOffset = y * fullBytesPerRow;
                var hi = 0;
                for (var bx = minByteX; bx <= maxByteX; bx++)
                {
                    var b = packed[rowOffset + bx];
                    currentHex[hi++] = HexChars[b >> 4];
                    currentHex[hi++] = HexChars[b & 0x0F];
                }

                if (hasPrevious && SequenceEquals(currentHex, previousHex))
                {
                    sb.Append(':');
                    continue;
                }

                EncodeSingleHexRow(currentHex, sb);

                var tmp = previousHex;
                previousHex = currentHex;
                currentHex = tmp;
                hasPrevious = true;
            }

            return sb.ToString();
        }

        private static void EncodeSingleHexRow(char[] rowHex, StringBuilder sb)
        {
            var len = rowHex.Length;
            var i = 0;
            while (i < len)
            {
                var ch = rowHex[i];
                var runEnd = i + 1;
                while (runEnd < len && rowHex[runEnd] == ch)
                {
                    runEnd++;
                }

                var runLen = runEnd - i;

                // Trailing fill shortcuts: ',' fills rest of row with '0', '!' fills rest of row with 'F'
                if (runEnd == len && (ch == '0' || ch == 'F') && runLen >= 2)
                {
                    sb.Append(ch == '0' ? ',' : '!');
                    break;
                }

                if (runLen <= 2)
                {
                    for (var k = 0; k < runLen; k++)
                    {
                        sb.Append(ch);
                    }
                }
                else
                {
                    AppendRepeatCount(sb, runLen, ch);
                }

                i = runEnd;
            }
        }

        private static void AppendRepeatCount(StringBuilder sb, int count, char hexChar)
        {
            var remaining = count;
            while (remaining >= 400)
            {
                sb.Append('z');
                remaining -= 400;
            }

            if (remaining >= 20)
            {
                var twenties = remaining / 20; // 1..19 -> 'g'..'y'
                sb.Append((char)('g' + twenties - 1));
                remaining -= twenties * 20;
            }

            if (remaining > 0)
            {
                // 1..19 -> 'G'..'Y' (uppercase 'Z' is never used in ZPL II)
                sb.Append((char)('G' + remaining - 1));
            }

            sb.Append(hexChar);
        }

        private static bool SequenceEquals(char[] a, char[] b)
        {
            if (a.Length != b.Length) return false;
            for (var i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        /// <summary>
        /// Decodes a ZPL II Type-A ASCII RLE string back into raw 1bpp bytes for round-trip verification.
        /// </summary>
        public static byte[] DecodeRleToBytes(string compressed, int bytesPerRow, int totalBytes)
        {
            if (compressed == null) throw new ArgumentNullException(nameof(compressed));
            if (bytesPerRow <= 0) throw new ArgumentOutOfRangeException(nameof(bytesPerRow));
            if (totalBytes <= 0 || totalBytes % bytesPerRow != 0) throw new ArgumentOutOfRangeException(nameof(totalBytes));

            var rows = totalBytes / bytesPerRow;
            var hexPerRow = bytesPerRow * 2;
            var result = new byte[totalBytes];
            var prevRow = new char[hexPerRow];
            var currRow = new char[hexPerRow];

            var rowIndex = 0;
            var colIndex = 0;
            var repeatAccumulator = 0;

            void CommitRow()
            {
                var dstOffset = rowIndex * bytesPerRow;
                for (var bx = 0; bx < bytesPerRow; bx++)
                {
                    var hi = ParseHexNibble(currRow[bx * 2]);
                    var lo = ParseHexNibble(currRow[bx * 2 + 1]);
                    result[dstOffset + bx] = (byte)((hi << 4) | lo);
                }
                Array.Copy(currRow, prevRow, hexPerRow);
                rowIndex++;
                colIndex = 0;
            }

            for (var i = 0; i < compressed.Length; i++)
            {
                var ch = compressed[i];
                if (char.IsWhiteSpace(ch))
                {
                    continue;
                }

                if (ch == 'Z')
                {
                    throw new FormatException("Invalid ZPL RLE token: uppercase 'Z' is forbidden.");
                }

                if (rowIndex >= rows)
                {
                    throw new FormatException("ZPL RLE data overflowed target byte count.");
                }

                if (ch == ':')
                {
                    if (rowIndex == 0)
                    {
                        throw new FormatException("Invalid ZPL RLE ':' row repeat on first row.");
                    }
                    if (colIndex != 0 || repeatAccumulator != 0)
                    {
                        throw new FormatException("Invalid ZPL RLE ':' row repeat mid-row.");
                    }
                    Array.Copy(prevRow, currRow, hexPerRow);
                    CommitRow();
                    continue;
                }

                if (ch == ',' || ch == '!')
                {
                    if (repeatAccumulator != 0)
                    {
                        throw new FormatException("Invalid repeat prefix before row fill token.");
                    }
                    var fill = ch == ',' ? '0' : 'F';
                    while (colIndex < hexPerRow)
                    {
                        currRow[colIndex++] = fill;
                    }
                    CommitRow();
                    continue;
                }

                if (ch >= 'G' && ch <= 'Y')
                {
                    repeatAccumulator += (ch - 'G') + 1;
                    continue;
                }

                if (ch >= 'g' && ch <= 'z')
                {
                    repeatAccumulator += ((ch - 'g') + 1) * 20;
                    continue;
                }

                var upper = char.ToUpperInvariant(ch);
                _ = ParseHexNibble(upper); // validate hex char

                var emitCount = repeatAccumulator > 0 ? repeatAccumulator : 1;
                repeatAccumulator = 0;

                for (var k = 0; k < emitCount; k++)
                {
                    if (rowIndex >= rows)
                    {
                        throw new FormatException("ZPL RLE data overflowed target byte count.");
                    }
                    currRow[colIndex++] = upper;
                    if (colIndex == hexPerRow)
                    {
                        CommitRow();
                    }
                }
            }

            if (rowIndex != rows || colIndex != 0 || repeatAccumulator != 0)
            {
                throw new FormatException($"ZPL RLE decoded row count mismatch: expected {rows}, got {rowIndex} (col={colIndex}, pendingRepeat={repeatAccumulator}).");
            }

            return result;
        }

        private static int ParseHexNibble(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            throw new FormatException($"Invalid hex character '{c}' in ZPL RLE stream.");
        }
    }
}
