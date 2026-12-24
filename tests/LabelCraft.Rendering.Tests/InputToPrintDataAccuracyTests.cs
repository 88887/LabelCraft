using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
using LabelCraft.Rendering;
using LabelCraft.Sdk;
using SkiaSharp;
using Xunit;
using ZXing;
using ZXing.Common;

namespace LabelCraft.Rendering.Tests
{
    /// <summary>
    /// 传入数据 ↔ 打印数据端到端准确性验证：
    /// 1. 编程自建多字段、多列、多码制、含条件层与永不打印层的 .albl 模板；
    /// 2. 经由真实 SDK (LabelCraftClient.PrintAsync) 传入外部数据；
    /// 3. 拦截 ZPL (^GFA RLE)、TSPL (BITMAP 原始二进制) 与 Windows GDI (PreviewPrintController) 实际输出；
    /// 4. 将打印指令载荷逆向还原为 1bpp 位图，对每格一维码/二维码反向解码并与原始传入数据逐字节比对；
    /// 5. 校验空位无残留、条件层像素开关、永不打印层零像素泄漏，以及非法输入 fail-closed 拦截。
    /// </summary>
    public sealed class InputToPrintDataAccuracyTests
    {
        private const double LabelWidthMm = 70.0;
        private const double LabelHeightMm = 45.0;
        private const double ColumnGapMm = 4.0;
        private const double GridWidthMm = LabelWidthMm * 2 + ColumnGapMm; // 144 mm

        private sealed class CapturingRawTransport : IRawPrinterTransport
        {
            public Dictionary<string, RawPrinterInfo> Printers { get; } = new Dictionary<string, RawPrinterInfo>(StringComparer.OrdinalIgnoreCase);
            public List<(string Printer, string DocName, byte[] Payload)> SentJobs { get; } = new List<(string, string, byte[])>();

            public RawPrinterInfo QueryPrinterInfo(string printerName)
            {
                return Printers.TryGetValue(printerName, out var info)
                    ? info
                    : new RawPrinterInfo { PrinterName = printerName, IsAvailable = false };
            }

            public RawWriteResult SendRawBytes(string printerName, string documentName, byte[] payload, CancellationToken ct = default)
            {
                ct.ThrowIfCancellationRequested();
                SentJobs.Add((printerName, documentName, payload.ToArray()));
                return new RawWriteResult
                {
                    Succeeded = true,
                    BytesWritten = payload.Length,
                    FailedStage = RawWriteStage.None
                };
            }
        }

        private sealed class VirtualMediaBackend : IPrintBackend
        {
            public string BackendName => "VirtualMedia";
            public Dictionary<string, PrinterMediaInfo> Media { get; } = new Dictionary<string, PrinterMediaInfo>(StringComparer.OrdinalIgnoreCase);

            public PrinterMediaInfo QueryPrinterMedia(string printerName)
            {
                return Media.TryGetValue(printerName, out var info)
                    ? info
                    : new PrinterMediaInfo { PrinterName = printerName, IsAvailable = false };
            }

            public PrinterStatusInfo QueryPrinterStatus(string printerName)
            {
                return Media.ContainsKey(printerName)
                    ? new PrinterStatusInfo { PrinterName = printerName, IsOnline = true, StatusText = "就绪" }
                    : new PrinterStatusInfo { PrinterName = printerName, HasError = true, StatusText = "不可用" };
            }

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
                => Task.FromResult(new PrintSubmitResult { Submitted = true });
        }

        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; } = new DateTime(2026, 12, 23, 14, 30, 0);
        }

        private static LabelTemplate BuildSelfAuthoredAccuracyTemplate()
        {
            return new LabelTemplate
            {
                TemplateId = Guid.NewGuid(),
                Name = "AutoVerify-InputToPrint-Accuracy",
                Page = new PageSetup
                {
                    LabelWidthMm = LabelWidthMm,
                    LabelHeightMm = LabelHeightMm,
                    Columns = 2,
                    Rows = 1,
                    ColumnGapMm = ColumnGapMm,
                    RowGapMm = 2.0,
                    MarginLeftMm = 0,
                    MarginRightMm = 0,
                    MarginTopMm = 0,
                    MarginBottomMm = 0
                },
                Layers = new List<LabelLayer>
                {
                    new LabelLayer
                    {
                        Id = "layer-main",
                        Name = "主数据层",
                        PrintMode = LayerPrintMode.Always
                    },
                    new LabelLayer
                    {
                        Id = "layer-cond",
                        Name = "加急条件层",
                        PrintMode = LayerPrintMode.Conditional,
                        PrintWhen = new LayerConditionGroup
                        {
                            LogicalOperator = LayerConditionLogicalOperator.And,
                            Rules = new List<LayerConditionRule>
                            {
                                new LayerConditionRule
                                {
                                    SourceName = "FLAG",
                                    Operator = LayerConditionOperator.Equals,
                                    CompareValue = "URGENT"
                                }
                            }
                        }
                    },
                    new LabelLayer
                    {
                        Id = "layer-noprint",
                        Name = "预印底图参考层",
                        PrintMode = LayerPrintMode.Never
                    }
                },
                Fields = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "f_sku",
                        DisplayName = "SKU",
                        SdkFieldName = "SKU",
                        SourceType = FieldSourceType.ManualInput,
                        IsRequired = true
                    },
                    new TemplateField
                    {
                        Id = "f_batch",
                        DisplayName = "BATCH",
                        SdkFieldName = "BATCH",
                        SourceType = FieldSourceType.ManualInput,
                        IsRequired = true
                    },
                    new TemplateField
                    {
                        Id = "f_flag",
                        DisplayName = "FLAG",
                        SdkFieldName = "FLAG",
                        SourceType = FieldSourceType.ManualInput,
                        DefaultValue = "NORMAL"
                    },
                    new TemplateField
                    {
                        Id = "f_sn",
                        DisplayName = "SN",
                        SdkFieldName = "SN",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule
                        {
                            Prefix = "SN-",
                            DigitLength = 4,
                            InitialStart = 1
                        }
                    },
                    new TemplateField
                    {
                        Id = "f_date",
                        DisplayName = "MFG_DATE",
                        SourceType = FieldSourceType.CurrentDate,
                        DateTimeFormat = "yyyyMMdd"
                    }
                },
                Elements = new List<LabelElement>
                {
                    // Code 128 一维码：SKU-SN
                    new BarcodeElement
                    {
                        Id = "bc-c128",
                        Name = "SKU流水一维码",
                        LayerId = "layer-main",
                        XMm = 4,
                        YMm = 3,
                        WidthMm = 62,
                        HeightMm = 14,
                        Symbology = BarcodeSymbology.Code128,
                        XDimensionMm = 0.30,
                        ShowHumanReadableText = false,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Field("f_sku"),
                            DataSegment.Fixed("-"),
                            DataSegment.Field("f_sn")
                        }
                    },
                    // QR 二维码：SKU|BATCH|SN|MFG_DATE
                    new BarcodeElement
                    {
                        Id = "bc-qr",
                        Name = "全字段二维码",
                        LayerId = "layer-main",
                        XMm = 4,
                        YMm = 20,
                        WidthMm = 22,
                        HeightMm = 22,
                        Symbology = BarcodeSymbology.QrCode,
                        XDimensionMm = 0.50,
                        ShowHumanReadableText = false,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Field("f_sku"),
                            DataSegment.Fixed("|"),
                            DataSegment.Field("f_batch"),
                            DataSegment.Fixed("|"),
                            DataSegment.Field("f_sn"),
                            DataSegment.Fixed("|"),
                            DataSegment.Field("f_date")
                        }
                    },
                    // 文本展示
                    new TextElement
                    {
                        Id = "txt-info",
                        Name = "明文信息",
                        LayerId = "layer-main",
                        XMm = 30,
                        YMm = 20,
                        WidthMm = 36,
                        HeightMm = 10,
                        FontFamily = "Arial",
                        FontSizePt = 8,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Field("f_sku"),
                            DataSegment.Fixed(" "),
                            DataSegment.Field("f_sn")
                        }
                    },
                    // 条件层反白黑块（仅 FLAG == URGENT 打印）
                    new TextElement
                    {
                        Id = "txt-cond-marker",
                        Name = "加急标记",
                        LayerId = "layer-cond",
                        XMm = 30,
                        YMm = 32,
                        WidthMm = 16,
                        HeightMm = 8,
                        FontFamily = "Arial",
                        FontSizePt = 8,
                        IsBold = true,
                        InvertColors = true,
                        BorderEnabled = true,
                        BorderWidthMm = 0.3,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Fixed("URGENT")
                        }
                    },
                    // 永不打印层反白黑块（无论如何不得进入打印输出）
                    new TextElement
                    {
                        Id = "txt-never-marker",
                        Name = "参考层标记",
                        LayerId = "layer-noprint",
                        XMm = 50,
                        YMm = 32,
                        WidthMm = 16,
                        HeightMm = 8,
                        FontFamily = "Arial",
                        FontSizePt = 8,
                        IsBold = true,
                        InvertColors = true,
                        BorderEnabled = true,
                        BorderWidthMm = 0.3,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Fixed("NOPRINT")
                        }
                    }
                }
            };
        }

        private static int MmToPx(double mm, int dpi) => (int)Math.Round(mm * dpi / 25.4);

        private static SKBitmap CropWithWhitePadding(SKBitmap source, int x, int y, int width, int height, int pad = 16)
        {
            var cx = Math.Max(0, x);
            var cy = Math.Max(0, y);
            var cw = Math.Min(source.Width - cx, width);
            var ch = Math.Min(source.Height - cy, height);
            Assert.True(cw > 0 && ch > 0, $"Invalid crop region ({cx},{cy},{cw},{ch}) on {source.Width}x{source.Height}");

            var dst = new SKBitmap(cw + pad * 2, ch + pad * 2, SKColorType.Rgba8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(dst))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(
                    source,
                    new SKRectI(cx, cy, cx + cw, cy + ch),
                    new SKRect(pad, pad, pad + cw, pad + ch));
            }
            return dst;
        }

        private static string DecodeBarcodeRegion(SKBitmap pageBitmap, int dpi, int colIndex, double xMm, double yMm, double wMm, double hMm, BarcodeFormat format)
        {
            var colOffsetMm = colIndex * (LabelWidthMm + ColumnGapMm);
            var marginMm = 1.5;
            var x = MmToPx(Math.Max(0, colOffsetMm + xMm - marginMm), dpi);
            var y = MmToPx(Math.Max(0, yMm - marginMm), dpi);
            var w = MmToPx(wMm + marginMm * 2, dpi);
            var h = MmToPx(hMm + marginMm * 2, dpi);

            using var cropped = CropWithWhitePadding(pageBitmap, x, y, w, h, pad: 24);
            var lum = new RGBLuminanceSource(cropped.Bytes, cropped.Width, cropped.Height, RGBLuminanceSource.BitmapFormat.RGBA32);
            var binary = new BinaryBitmap(new HybridBinarizer(lum));
            var hints = new Dictionary<DecodeHintType, object>
            {
                [DecodeHintType.TRY_HARDER] = true,
                [DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat> { format }
            };

            var result = new MultiFormatReader().decode(binary, hints);
            Assert.NotNull(result);
            return result!.Text;
        }

        private static int CountDarkPixelsInRegion(SKBitmap pageBitmap, int dpi, int colIndex, double xMm, double yMm, double wMm, double hMm)
        {
            var colOffsetMm = colIndex * (LabelWidthMm + ColumnGapMm);
            var x0 = Math.Max(0, MmToPx(colOffsetMm + xMm, dpi));
            var y0 = Math.Max(0, MmToPx(yMm, dpi));
            var x1 = Math.Min(pageBitmap.Width, MmToPx(colOffsetMm + xMm + wMm, dpi));
            var y1 = Math.Min(pageBitmap.Height, MmToPx(yMm + hMm, dpi));

            var dark = 0;
            for (var y = y0; y < y1; y++)
            {
                for (var x = x0; x < x1; x++)
                {
                    var c = pageBitmap.GetPixel(x, y);
                    var lum = (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000;
                    if (lum < 128)
                    {
                        dark++;
                    }
                }
            }
            return dark;
        }

        private static void AssertPure1BppBitmap(SKBitmap bitmap)
        {
            for (var y = 0; y < bitmap.Height; y += 3)
            {
                for (var x = 0; x < bitmap.Width; x += 3)
                {
                    var c = bitmap.GetPixel(x, y);
                    var isBlack = c.Red == 0 && c.Green == 0 && c.Blue == 0;
                    var isWhite = c.Red == 255 && c.Green == 255 && c.Blue == 255;
                    Assert.True(isBlack || isWhite, $"Non-1bpp pixel at ({x},{y}): RGBA=({c.Red},{c.Green},{c.Blue},{c.Alpha})");
                }
            }
        }

        /// <summary>
        /// 逆向解析 ZPL 指令流中的每个 ^XA...^XZ 标签页，将 ^FOx,y^GFA,... 压缩数据还原为 SKBitmap。
        /// </summary>
        private static List<SKBitmap> DecodeZplPagesToBitmaps(string zplText, int pageWidthPx, int pageHeightPx)
        {
            var pages = new List<SKBitmap>();
            var pageMatches = Regex.Matches(zplText, @"\^XA(.*?)\^XZ", RegexOptions.Singleline);
            var gfaRegex = new Regex(@"\^FO(\d+),(\d+)\^GFA,(\d+),(\d+),(\d+),([^\^]+)\^FS", RegexOptions.Singleline);

            foreach (Match pm in pageMatches)
            {
                var body = pm.Groups[1].Value;
                var bmp = new SKBitmap(pageWidthPx, pageHeightPx, SKColorType.Rgba8888, SKAlphaType.Premul);
                using (var canvas = new SKCanvas(bmp))
                {
                    canvas.Clear(SKColors.White);
                }

                var gfaMatches = gfaRegex.Matches(body);
                foreach (Match gm in gfaMatches)
                {
                    var offsetX = int.Parse(gm.Groups[1].Value, CultureInfo.InvariantCulture);
                    var offsetY = int.Parse(gm.Groups[2].Value, CultureInfo.InvariantCulture);
                    var totalBytes = int.Parse(gm.Groups[3].Value, CultureInfo.InvariantCulture);
                    var bytesPerRow = int.Parse(gm.Groups[5].Value, CultureInfo.InvariantCulture);
                    var encoded = gm.Groups[6].Value;

                    var rows = totalBytes / bytesPerRow;
                    var rawBytes = DecodeZplAsciiRle(encoded, bytesPerRow, rows);
                    Blit1BppOntoBitmap(bmp, rawBytes, offsetX, offsetY, bytesPerRow, rows, oneIsBlack: true);
                }

                pages.Add(bmp);
            }

            return pages;
        }

        private static byte[] DecodeZplAsciiRle(string encoded, int bytesPerRow, int rows)
        {
            var hexLen = bytesPerRow * 2;
            var result = new byte[bytesPerRow * rows];
            var prevRow = new char[hexLen];
            var currRow = new char[hexLen];
            var rowIndex = 0;
            var col = 0;
            var repeat = 0;

            void CommitRow()
            {
                for (var bx = 0; bx < bytesPerRow; bx++)
                {
                    var hi = HexVal(currRow[bx * 2]);
                    var lo = HexVal(currRow[bx * 2 + 1]);
                    result[rowIndex * bytesPerRow + bx] = (byte)((hi << 4) | lo);
                }
                Array.Copy(currRow, prevRow, hexLen);
                rowIndex++;
                col = 0;
            }

            for (var i = 0; i < encoded.Length && rowIndex < rows; i++)
            {
                var ch = encoded[i];
                if (ch == '\r' || ch == '\n' || ch == ' ')
                {
                    continue;
                }

                if (ch == ':')
                {
                    Array.Copy(prevRow, currRow, hexLen);
                    CommitRow();
                    repeat = 0;
                    continue;
                }

                if (ch == ',' || ch == '!')
                {
                    var fill = ch == ',' ? '0' : 'F';
                    while (col < hexLen)
                    {
                        currRow[col++] = fill;
                    }
                    CommitRow();
                    repeat = 0;
                    continue;
                }

                if (ch >= 'G' && ch <= 'Y')
                {
                    repeat += (ch - 'G') + 1;
                    continue;
                }

                if (ch >= 'g' && ch <= 'z')
                {
                    repeat += ((ch - 'g') + 1) * 20;
                    continue;
                }

                var count = repeat > 0 ? repeat : 1;
                repeat = 0;
                for (var k = 0; k < count && col < hexLen; k++)
                {
                    currRow[col++] = char.ToUpperInvariant(ch);
                }

                if (col == hexLen)
                {
                    CommitRow();
                }
            }

            Assert.Equal(rows, rowIndex);
            return result;
        }

        private static int HexVal(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            throw new System.FormatException($"Invalid hex char: '{c}'");
        }

        /// <summary>
        /// 逆向解析 TSPL 原始二进制载荷中的每个 BITMAP x,y,widthBytes,heightDots,0,<raw> 块并还原为 SKBitmap。
        /// </summary>
        private static List<SKBitmap> DecodeTsplPagesToBitmaps(byte[] payload, int pageWidthPx, int pageHeightPx)
        {
            var pages = new List<SKBitmap>();
            var marker = Encoding.ASCII.GetBytes("BITMAP ");
            var pos = 0;

            while (pos < payload.Length)
            {
                var idx = IndexOfBytes(payload, marker, pos);
                if (idx < 0)
                {
                    break;
                }

                var headerStart = idx + marker.Length;
                // 读取 5 个逗号分隔参数：X,Y,widthBytes,heightDots,mode,
                var commas = 0;
                var cursor = headerStart;
                while (cursor < payload.Length && commas < 5)
                {
                    if (payload[cursor] == (byte)',')
                    {
                        commas++;
                    }
                    cursor++;
                }

                Assert.Equal(5, commas);
                var headerText = Encoding.ASCII.GetString(payload, headerStart, cursor - headerStart - 1);
                var parts = headerText.Split(',');
                var offsetX = int.Parse(parts[0], CultureInfo.InvariantCulture);
                var offsetY = int.Parse(parts[1], CultureInfo.InvariantCulture);
                var widthBytes = int.Parse(parts[2], CultureInfo.InvariantCulture);
                var heightDots = int.Parse(parts[3], CultureInfo.InvariantCulture);
                var rawLen = widthBytes * heightDots;

                Assert.True(cursor + rawLen <= payload.Length, "TSPL BITMAP payload truncated.");
                var rawBytes = new byte[rawLen];
                Buffer.BlockCopy(payload, cursor, rawBytes, 0, rawLen);

                var bmp = new SKBitmap(pageWidthPx, pageHeightPx, SKColorType.Rgba8888, SKAlphaType.Premul);
                using (var canvas = new SKCanvas(bmp))
                {
                    canvas.Clear(SKColors.White);
                }

                // TSPL2 极性：0 = 黑色打印点，1 = 白色空白点
                Blit1BppOntoBitmap(bmp, rawBytes, offsetX, offsetY, widthBytes, heightDots, oneIsBlack: false);
                pages.Add(bmp);

                pos = cursor + rawLen;
            }

            return pages;
        }

        private static int IndexOfBytes(byte[] haystack, byte[] needle, int startIndex)
        {
            for (var i = startIndex; i <= haystack.Length - needle.Length; i++)
            {
                var matched = true;
                for (var j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j])
                    {
                        matched = false;
                        break;
                    }
                }
                if (matched)
                {
                    return i;
                }
            }
            return -1;
        }

        private static void Blit1BppOntoBitmap(SKBitmap dst, byte[] packed, int offsetX, int offsetY, int bytesPerRow, int rows, bool oneIsBlack)
        {
            for (var y = 0; y < rows; y++)
            {
                var py = offsetY + y;
                if (py < 0 || py >= dst.Height) continue;

                var rowStart = y * bytesPerRow;
                for (var bx = 0; bx < bytesPerRow; bx++)
                {
                    var b = packed[rowStart + bx];
                    for (var bit = 0; bit < 8; bit++)
                    {
                        var px = offsetX + bx * 8 + bit;
                        if (px < 0 || px >= dst.Width) continue;

                        var isOne = (b & (0x80 >> bit)) != 0;
                        var isBlack = oneIsBlack ? isOne : !isOne;
                        dst.SetPixel(px, py, isBlack ? SKColors.Black : SKColors.White);
                    }
                }
            }
        }

        private static SKBitmap ConvertDrawingImageToSkBitmap(Image image)
        {
            var dpiX = image.HorizontalResolution > 0 ? image.HorizontalResolution : 96f;
            var dpiY = image.VerticalResolution > 0 ? image.VerticalResolution : 96f;
            var targetW = image.Width;
            var targetH = image.Height;
            if (targetW > 0 && targetH > 0 && dpiX < 150f)
            {
                var scale = (int)Math.Ceiling(300f / dpiX);
                targetW *= scale;
                targetH *= scale;
                dpiX *= scale;
                dpiY *= scale;
            }

            using var gdiBmp = new Bitmap(targetW, targetH, PixelFormat.Format32bppArgb);
            gdiBmp.SetResolution(dpiX, dpiY);
            using (var g = Graphics.FromImage(gdiBmp))
            {
                g.PageUnit = GraphicsUnit.Pixel;
                g.Clear(Color.White);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.None;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
                g.DrawImage(image, new Rectangle(0, 0, targetW, targetH));
            }
            using var ms = new MemoryStream();
            gdiBmp.Save(ms, ImageFormat.Png);
            ms.Position = 0;
            var sk = SKBitmap.Decode(ms);
            Assert.NotNull(sk);
            return sk!;
        }

        private static (int MinX, int MinY, int MaxX, int MaxY) FindDarkBoundingBox(SKBitmap bmp)
        {
            var minX = bmp.Width;
            var minY = bmp.Height;
            var maxX = -1;
            var maxY = -1;

            for (var y = 0; y < bmp.Height; y++)
            {
                for (var x = 0; x < bmp.Width; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    var lum = (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000;
                    if (lum < 128)
                    {
                        if (x < minX) minX = x;
                        if (y < minY) minY = y;
                        if (x > maxX) maxX = x;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            Assert.True(maxX >= minX && maxY >= minY, "No dark pixels found on rendered page.");
            return (minX, minY, maxX, maxY);
        }

        private static string? TryDecodeSkBitmap(SKBitmap bmp, BarcodeFormat format)
        {
            using var rgba = new SKBitmap(bmp.Width, bmp.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(rgba))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(bmp, 0, 0);
            }

            var lum = new RGBLuminanceSource(rgba.Bytes, rgba.Width, rgba.Height, RGBLuminanceSource.BitmapFormat.RGBA32);
            var binary = new BinaryBitmap(new HybridBinarizer(lum));
            var hints = new Dictionary<DecodeHintType, object>
            {
                [DecodeHintType.TRY_HARDER] = true,
                [DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat> { format }
            };

            return new MultiFormatReader().decode(binary, hints)?.Text;
        }

        private static string DecodeSkBitmapExact(SKBitmap bmp, BarcodeFormat format)
        {
            var text = TryDecodeSkBitmap(bmp, format);
            Assert.NotNull(text);
            return text!;
        }

        [Fact]
        public async Task SdkInput_To_ZplPayload_DecodeGfaBitmap_MatchesInputDataExactly()
        {
            var ct = TestContext.Current.CancellationToken;
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-Acc-ZPL-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var alblPath = Path.Combine(tempDir, "self-authored-accuracy.albl");

            try
            {
                var repo = new AlblTemplateRepository();
                var lockProvider = new CrossProcessTemplateLockProvider(Path.Combine(tempDir, "locks"));
                var renderer = new SkiaLabelRenderer();
                var expander = new BatchDataExpander();
                var clock = new FixedClock();

                await repo.SaveTemplateAsync(alblPath, new LoadedTemplate
                {
                    Template = BuildSelfAuthoredAccuracyTemplate(),
                    RuntimeState = new TemplateRuntimeState()
                }, ct: ct);

                const int dpi = 300;
                const string printerName = "Virtual-Zebra-ZT410-300";
                var mediaBackend = new VirtualMediaBackend();
                mediaBackend.Media[printerName] = new PrinterMediaInfo
                {
                    PrinterName = printerName,
                    IsAvailable = true,
                    DpiX = dpi,
                    DpiY = dpi,
                    IsHardwareDpiMeasured = true,
                    PaperSizeAvailable = true,
                    PaperWidthMm = GridWidthMm,
                    PaperHeightMm = LabelHeightMm
                };
                var rawTransport = new CapturingRawTransport();
                rawTransport.Printers[printerName] = new RawPrinterInfo
                {
                    PrinterName = printerName,
                    DriverName = "Zebra ZT410 (300 dpi)",
                    IsAvailable = true
                };

                var zplBackend = new ZebraZplPrintBackend(renderer, expander, rawTransport, mediaBackend);
                using var client = new LabelCraftClient(
                    repository: repo,
                    lockProvider: lockProvider,
                    backend: zplBackend,
                    clock: clock);

                // 第 1 批：经由 SDK (LabelCraftClient.PrintAsync，TC-SDK-09 FixedSerial 模式) 传入 3 张，FLAG = URGENT
                var batch1Resolved = new List<PrintedLabelValues>();
                var res1 = await client.PrintAsync(new SdkPrintRequest
                {
                    TemplatePath = alblPath,
                    PrinterName = printerName,
                    Quantity = 3,
                    FieldValues = new Dictionary<string, string>
                    {
                        ["SKU"] = "AL-9001",
                        ["BATCH"] = "LOT#2026A",
                        ["FLAG"] = "URGENT"
                    }
                }, batch => batch1Resolved.AddRange(batch), ct);

                Assert.True(res1.Submitted, $"{res1.ErrorCode}: {res1.ErrorMessage}");
                Assert.Equal(3, res1.TotalLabelsSubmitted);
                Assert.Equal(3, batch1Resolved.Count);
                Assert.All(batch1Resolved, item =>
                {
                    Assert.Equal("AL-9001", item.FieldValues["f_sku"]);
                    Assert.Equal("LOT#2026A", item.FieldValues["f_batch"]);
                    Assert.Equal("URGENT", item.FieldValues["f_flag"]);
                    Assert.Equal("SN-0001", item.FieldValues["f_sn"]);
                    Assert.Equal("20261223", item.FieldValues["f_date"]);
                });

                // 确认 TC-SDK-09：SDK 打印绝不改写模板流水号进度
                var afterSdk = await repo.LoadAsync(alblPath, ct);
                Assert.False(afterSdk.RuntimeState.SerialProgressMap.ContainsKey("f_sn"));

                Assert.Single(rawTransport.SentJobs);
                var zpl1 = Encoding.ASCII.GetString(rawTransport.SentJobs[0].Payload);
                var pageW = MmToPx(GridWidthMm, dpi);
                var pageH = MmToPx(LabelHeightMm, dpi);
                var pages1 = DecodeZplPagesToBitmaps(zpl1, pageW, pageH);
                try
                {
                    Assert.Equal(2, pages1.Count);
                    AssertPure1BppBitmap(pages1[0]);
                    AssertPure1BppBitmap(pages1[1]);

                    // 第 1 排左格与右格（2 列同批）
                    Assert.Equal("AL-9001-SN-0001", DecodeBarcodeRegion(pages1[0], dpi, 0, 4, 3, 62, 14, BarcodeFormat.CODE_128));
                    Assert.Equal("AL-9001|LOT#2026A|SN-0001|20261223", DecodeBarcodeRegion(pages1[0], dpi, 0, 4, 20, 22, 22, BarcodeFormat.QR_CODE));
                    Assert.True(CountDarkPixelsInRegion(pages1[0], dpi, 0, 30, 32, 16, 8) > 200, "条件层 URGENT 标记应打印");
                    Assert.Equal(0, CountDarkPixelsInRegion(pages1[0], dpi, 0, 50, 32, 16, 8));

                    Assert.Equal("AL-9001-SN-0001", DecodeBarcodeRegion(pages1[0], dpi, 1, 4, 3, 62, 14, BarcodeFormat.CODE_128));
                    Assert.Equal("AL-9001|LOT#2026A|SN-0001|20261223", DecodeBarcodeRegion(pages1[0], dpi, 1, 4, 20, 22, 22, BarcodeFormat.QR_CODE));
                    Assert.True(CountDarkPixelsInRegion(pages1[0], dpi, 1, 30, 32, 16, 8) > 200);
                    Assert.Equal(0, CountDarkPixelsInRegion(pages1[0], dpi, 1, 50, 32, 16, 8));

                    // 第 2 排左格有数据；右格空位必须 0 像素（无残留）
                    Assert.Equal("AL-9001-SN-0001", DecodeBarcodeRegion(pages1[1], dpi, 0, 4, 3, 62, 14, BarcodeFormat.CODE_128));
                    Assert.Equal("AL-9001|LOT#2026A|SN-0001|20261223", DecodeBarcodeRegion(pages1[1], dpi, 0, 4, 20, 22, 22, BarcodeFormat.QR_CODE));
                    Assert.Equal(0, CountDarkPixelsInRegion(pages1[1], dpi, 1, 0, 0, LabelWidthMm, LabelHeightMm));
                }
                finally
                {
                    foreach (var p in pages1) p.Dispose();
                }

                // 第 2 批：经由 PrintPipeline 流水号递增模式 (SerialIncrement) 打印 3 张，FLAG = NORMAL（不触发条件层），验证左右格 SN-0001/0002/0003 精确递增不串格
                var serialPipeline = new PrintPipeline(
                    repository: repo,
                    lockProvider: lockProvider,
                    validator: new LabelValidator(),
                    expander: expander,
                    renderer: renderer,
                    backend: zplBackend,
                    clock: clock);
                var res2 = await serialPipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = alblPath,
                    PrinterName = printerName,
                    Plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.SerialIncrement,
                        SerialCount = 3,
                        CopiesPerSerial = 1,
                        ResolvedManualInputs = new Dictionary<string, string>
                        {
                            ["f_sku"] = "AL-9002",
                            ["f_batch"] = "LOT#2026B",
                            ["f_flag"] = "NORMAL"
                        }
                    }
                }, ct);

                Assert.True(res2.Submitted, $"{res2.ErrorCode}: {res2.ErrorMessage}");
                Assert.True(res2.SerialProgressPersisted);
                Assert.Equal(2, rawTransport.SentJobs.Count);
                var zpl2 = Encoding.ASCII.GetString(rawTransport.SentJobs[1].Payload);
                var pages2 = DecodeZplPagesToBitmaps(zpl2, pageW, pageH);
                try
                {
                    Assert.Equal(2, pages2.Count);
                    Assert.Equal("AL-9002-SN-0001", DecodeBarcodeRegion(pages2[0], dpi, 0, 4, 3, 62, 14, BarcodeFormat.CODE_128));
                    Assert.Equal("AL-9002|LOT#2026B|SN-0001|20261223", DecodeBarcodeRegion(pages2[0], dpi, 0, 4, 20, 22, 22, BarcodeFormat.QR_CODE));
                    Assert.Equal("AL-9002-SN-0002", DecodeBarcodeRegion(pages2[0], dpi, 1, 4, 3, 62, 14, BarcodeFormat.CODE_128));
                    Assert.Equal("AL-9002|LOT#2026B|SN-0002|20261223", DecodeBarcodeRegion(pages2[0], dpi, 1, 4, 20, 22, 22, BarcodeFormat.QR_CODE));
                    Assert.Equal("AL-9002-SN-0003", DecodeBarcodeRegion(pages2[1], dpi, 0, 4, 3, 62, 14, BarcodeFormat.CODE_128));
                    Assert.Equal("AL-9002|LOT#2026B|SN-0003|20261223", DecodeBarcodeRegion(pages2[1], dpi, 0, 4, 20, 22, 22, BarcodeFormat.QR_CODE));
                    Assert.Equal(0, CountDarkPixelsInRegion(pages2[1], dpi, 1, 0, 0, LabelWidthMm, LabelHeightMm));

                    // FLAG = NORMAL 时，条件层标记块必须 0 像素
                    Assert.Equal(0, CountDarkPixelsInRegion(pages2[0], dpi, 0, 30, 32, 16, 8));
                    Assert.Equal(0, CountDarkPixelsInRegion(pages2[0], dpi, 1, 30, 32, 16, 8));
                    Assert.Equal(0, CountDarkPixelsInRegion(pages2[0], dpi, 0, 50, 32, 16, 8));
                }
                finally
                {
                    foreach (var p in pages2) p.Dispose();
                }

                // 验证流水号已原子落盘推进至 3
                var afterSerial = await repo.LoadAsync(alblPath, ct);
                Assert.Equal(3, afterSerial.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task SdkInput_To_TsplPayload_DecodeRawBitmap_MatchesInputDataExactly()
        {
            var ct = TestContext.Current.CancellationToken;
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-Acc-TSPL-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var alblPath = Path.Combine(tempDir, "self-authored-tspl.albl");

            try
            {
                var repo = new AlblTemplateRepository();
                var lockProvider = new CrossProcessTemplateLockProvider(Path.Combine(tempDir, "locks"));
                var renderer = new SkiaLabelRenderer();
                var expander = new BatchDataExpander();
                var clock = new FixedClock();

                await repo.SaveTemplateAsync(alblPath, new LoadedTemplate
                {
                    Template = BuildSelfAuthoredAccuracyTemplate(),
                    RuntimeState = new TemplateRuntimeState()
                }, ct: ct);

                const int dpi = 203;
                const string printerName = "Virtual-TSC-TTP244";
                var mediaBackend = new VirtualMediaBackend();
                mediaBackend.Media[printerName] = new PrinterMediaInfo
                {
                    PrinterName = printerName,
                    IsAvailable = true,
                    DpiX = dpi,
                    DpiY = dpi,
                    IsHardwareDpiMeasured = true,
                    PaperSizeAvailable = true,
                    PaperWidthMm = GridWidthMm,
                    PaperHeightMm = LabelHeightMm
                };
                var rawTransport = new CapturingRawTransport();
                rawTransport.Printers[printerName] = new RawPrinterInfo
                {
                    PrinterName = printerName,
                    DriverName = "TSC TTP-244 Pro",
                    IsAvailable = true
                };

                var tsplBackend = new TsplPrintBackend(renderer, expander, rawTransport, mediaBackend);
                using var client = new LabelCraftClient(
                    repository: repo,
                    lockProvider: lockProvider,
                    backend: tsplBackend,
                    clock: clock);

                var res = await client.PrintAsync(new SdkPrintRequest
                {
                    TemplatePath = alblPath,
                    PrinterName = printerName,
                    Quantity = 3,
                    FieldValues = new Dictionary<string, string>
                    {
                        ["SKU"] = "TS-8800",
                        ["BATCH"] = "B-2026-12",
                        ["FLAG"] = "URGENT"
                    }
                }, ct: ct);

                Assert.True(res.Submitted, $"{res.ErrorCode}: {res.ErrorMessage}");
                Assert.Single(rawTransport.SentJobs);

                var pageW = MmToPx(GridWidthMm, dpi);
                var pageH = MmToPx(LabelHeightMm, dpi);
                var pages = DecodeTsplPagesToBitmaps(rawTransport.SentJobs[0].Payload, pageW, pageH);
                try
                {
                    Assert.Equal(2, pages.Count);
                    AssertPure1BppBitmap(pages[0]);
                    AssertPure1BppBitmap(pages[1]);

                    // 第 1 排左右格（SDK FixedSerial 模式均使用当前基准流水号 SN-0001）
                    Assert.Equal("TS-8800-SN-0001", DecodeBarcodeRegion(pages[0], dpi, 0, 4, 3, 62, 14, BarcodeFormat.CODE_128));
                    Assert.Equal("TS-8800|B-2026-12|SN-0001|20261223", DecodeBarcodeRegion(pages[0], dpi, 0, 4, 20, 22, 22, BarcodeFormat.QR_CODE));
                    Assert.Equal("TS-8800-SN-0001", DecodeBarcodeRegion(pages[0], dpi, 1, 4, 3, 62, 14, BarcodeFormat.CODE_128));
                    Assert.Equal("TS-8800|B-2026-12|SN-0001|20261223", DecodeBarcodeRegion(pages[0], dpi, 1, 4, 20, 22, 22, BarcodeFormat.QR_CODE));
                    Assert.True(CountDarkPixelsInRegion(pages[0], dpi, 0, 30, 32, 16, 8) > 100);
                    Assert.Equal(0, CountDarkPixelsInRegion(pages[0], dpi, 0, 50, 32, 16, 8));

                    // 第 2 排左格与右空位
                    Assert.Equal("TS-8800-SN-0001", DecodeBarcodeRegion(pages[1], dpi, 0, 4, 3, 62, 14, BarcodeFormat.CODE_128));
                    Assert.Equal("TS-8800|B-2026-12|SN-0001|20261223", DecodeBarcodeRegion(pages[1], dpi, 0, 4, 20, 22, 22, BarcodeFormat.QR_CODE));
                    Assert.Equal(0, CountDarkPixelsInRegion(pages[1], dpi, 1, 0, 0, LabelWidthMm, LabelHeightMm));
                }
                finally
                {
                    foreach (var p in pages) p.Dispose();
                }

                // 追加验证 TSPL 流水号递增模式：同排左右格 SN-0001 / SN-0002 无串格
                var serialPipeline = new PrintPipeline(
                    repository: repo,
                    lockProvider: lockProvider,
                    validator: new LabelValidator(),
                    expander: expander,
                    renderer: renderer,
                    backend: tsplBackend,
                    clock: clock);
                var serialRes = await serialPipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = alblPath,
                    PrinterName = printerName,
                    Plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.SerialIncrement,
                        SerialCount = 2,
                        CopiesPerSerial = 1,
                        ResolvedManualInputs = new Dictionary<string, string>
                        {
                            ["f_sku"] = "TS-8801",
                            ["f_batch"] = "B-2026-99",
                            ["f_flag"] = "NORMAL"
                        }
                    }
                }, ct);

                Assert.True(serialRes.Submitted, $"{serialRes.ErrorCode}: {serialRes.ErrorMessage}");
                Assert.Equal(2, rawTransport.SentJobs.Count);
                var serialPages = DecodeTsplPagesToBitmaps(rawTransport.SentJobs[1].Payload, pageW, pageH);
                try
                {
                    Assert.Single(serialPages);
                    Assert.Equal("TS-8801-SN-0001", DecodeBarcodeRegion(serialPages[0], dpi, 0, 4, 3, 62, 14, BarcodeFormat.CODE_128));
                    Assert.Equal("TS-8801|B-2026-99|SN-0001|20261223", DecodeBarcodeRegion(serialPages[0], dpi, 0, 4, 20, 22, 22, BarcodeFormat.QR_CODE));
                    Assert.Equal("TS-8801-SN-0002", DecodeBarcodeRegion(serialPages[0], dpi, 1, 4, 3, 62, 14, BarcodeFormat.CODE_128));
                    Assert.Equal("TS-8801|B-2026-99|SN-0002|20261223", DecodeBarcodeRegion(serialPages[0], dpi, 1, 4, 20, 22, 22, BarcodeFormat.QR_CODE));
                }
                finally
                {
                    foreach (var p in serialPages) p.Dispose();
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task SdkInput_To_GdiVirtualPrinter_PreviewImage_MatchesInputDataExactly()
        {
            string? installedVirtualPrinter = null;
            foreach (string name in PrinterSettings.InstalledPrinters)
            {
                if (name.IndexOf("Microsoft Print to PDF", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("OneNote", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    installedVirtualPrinter = name;
                    break;
                }
            }

            if (installedVirtualPrinter == null)
            {
                return;
            }

            var ct = TestContext.Current.CancellationToken;
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-Acc-GDI-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var alblPath = Path.Combine(tempDir, "self-authored-gdi.albl");

            try
            {
                var repo = new AlblTemplateRepository();
                var lockProvider = new CrossProcessTemplateLockProvider(Path.Combine(tempDir, "locks"));
                var renderer = new SkiaLabelRenderer();
                var expander = new BatchDataExpander();
                var clock = new FixedClock();

                var gdiTemplate = BuildSelfAuthoredAccuracyTemplate();
                // GDI 办公/虚拟打印驱动（如 OneNote/PDF）通常带有约 6.35mm 硬件不可打印边距，
                // 设置 8mm 安全页边距确保左右两格条码均完整落在可打印区内。
                gdiTemplate.Page.MarginLeftMm = 8;
                gdiTemplate.Page.MarginRightMm = 8;
                gdiTemplate.Page.MarginTopMm = 8;
                gdiTemplate.Page.MarginBottomMm = 8;

                await repo.SaveTemplateAsync(alblPath, new LoadedTemplate
                {
                    Template = gdiTemplate,
                    RuntimeState = new TemplateRuntimeState()
                }, ct: ct);

                PreviewPrintController? capturedController = null;
                var gdiBackend = new WindowsDriverPrintBackend(
                    renderer,
                    expander,
                    () =>
                    {
                        capturedController = new PreviewPrintController();
                        return capturedController;
                    });

                using var client = new LabelCraftClient(
                    repository: repo,
                    lockProvider: lockProvider,
                    backend: gdiBackend,
                    clock: clock);

                var res = await client.PrintAsync(new SdkPrintRequest
                {
                    TemplatePath = alblPath,
                    PrinterName = installedVirtualPrinter,
                    Quantity = 2,
                    FieldValues = new Dictionary<string, string>
                    {
                        ["SKU"] = "GD-7700",
                        ["BATCH"] = "GDI-2026",
                        ["FLAG"] = "URGENT"
                    }
                }, ct: ct);

                Assert.True(res.Submitted, $"{res.ErrorCode}: {res.ErrorMessage}");
                Assert.NotNull(capturedController);
                var pages = capturedController!.GetPreviewPageInfo();
                Assert.Single(pages);

                using var pageSk = ConvertDrawingImageToSkBitmap(pages[0].Image);
                var bbox = FindDarkBoundingBox(pageSk);
                var contentW = bbox.MaxX - bbox.MinX + 1;
                var contentH = bbox.MaxY - bbox.MinY + 1;
                var halfW = contentW / 2;
                var topH = (int)Math.Round(contentH * 0.45);
                var bottomY = bbox.MinY + (int)Math.Round(contentH * 0.42);
                var bottomH = bbox.MaxY - bottomY + 1;

                // 左格（SN-0001）：上半区 Code128 + 下半区 QR
                using var leftTop = CropWithWhitePadding(pageSk, bbox.MinX, bbox.MinY, halfW, topH, pad: 32);
                using var leftBottom = CropWithWhitePadding(pageSk, bbox.MinX, bottomY, halfW, bottomH, pad: 32);
                Assert.Equal("GD-7700-SN-0001", DecodeSkBitmapExact(leftTop, BarcodeFormat.CODE_128));
                Assert.Equal("GD-7700|GDI-2026|SN-0001|20261223", DecodeSkBitmapExact(leftBottom, BarcodeFormat.QR_CODE));

                // 右格（SDK FixedSerial 模式同样为 SN-0001）：上半区 Code128 + 下半区 QR
                using var rightTop = CropWithWhitePadding(pageSk, bbox.MinX + halfW, bbox.MinY, contentW - halfW, topH, pad: 32);
                using var rightBottom = CropWithWhitePadding(pageSk, bbox.MinX + halfW, bottomY, contentW - halfW, bottomH, pad: 32);
                Assert.Equal("GD-7700-SN-0001", DecodeSkBitmapExact(rightTop, BarcodeFormat.CODE_128));
                Assert.Equal("GD-7700|GDI-2026|SN-0001|20261223", DecodeSkBitmapExact(rightBottom, BarcodeFormat.QR_CODE));
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task SdkInput_MissingRequiredFieldOrInvalidQuantity_FailClosedWithoutSubmitting()
        {
            var ct = TestContext.Current.CancellationToken;
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-Acc-FailClosed-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var alblPath = Path.Combine(tempDir, "self-authored-failclosed.albl");

            try
            {
                var repo = new AlblTemplateRepository();
                var lockProvider = new CrossProcessTemplateLockProvider(Path.Combine(tempDir, "locks"));
                var renderer = new SkiaLabelRenderer();
                var expander = new BatchDataExpander();
                var clock = new FixedClock();

                await repo.SaveTemplateAsync(alblPath, new LoadedTemplate
                {
                    Template = BuildSelfAuthoredAccuracyTemplate(),
                    RuntimeState = new TemplateRuntimeState()
                }, ct: ct);

                const string printerName = "Virtual-Zebra-ZT410-300";
                var mediaBackend = new VirtualMediaBackend();
                mediaBackend.Media[printerName] = new PrinterMediaInfo
                {
                    PrinterName = printerName,
                    IsAvailable = true,
                    DpiX = 300,
                    DpiY = 300,
                    IsHardwareDpiMeasured = true,
                    PaperSizeAvailable = true,
                    PaperWidthMm = GridWidthMm,
                    PaperHeightMm = LabelHeightMm
                };
                var rawTransport = new CapturingRawTransport();
                rawTransport.Printers[printerName] = new RawPrinterInfo
                {
                    PrinterName = printerName,
                    DriverName = "Zebra ZT410 (300 dpi)",
                    IsAvailable = true
                };

                var zplBackend = new ZebraZplPrintBackend(renderer, expander, rawTransport, mediaBackend);
                using var client = new LabelCraftClient(
                    repository: repo,
                    lockProvider: lockProvider,
                    backend: zplBackend,
                    clock: clock);

                // 1) 缺少必填字段 SKU
                var missingRes = await client.PrintAsync(new SdkPrintRequest
                {
                    TemplatePath = alblPath,
                    PrinterName = printerName,
                    Quantity = 2,
                    FieldValues = new Dictionary<string, string>
                    {
                        ["BATCH"] = "LOT-ONLY"
                    }
                }, ct: ct);

                Assert.False(missingRes.Submitted);
                Assert.NotEqual(LabelCraftErrorCode.None, missingRes.ErrorCode);
                Assert.Empty(rawTransport.SentJobs);

                // 2) 非法打印数量 Quantity = 0
                var qtyRes = await client.PrintAsync(new SdkPrintRequest
                {
                    TemplatePath = alblPath,
                    PrinterName = printerName,
                    Quantity = 0,
                    FieldValues = new Dictionary<string, string>
                    {
                        ["SKU"] = "AL-9001",
                        ["BATCH"] = "LOT-ONLY"
                    }
                }, ct: ct);

                Assert.False(qtyRes.Submitted);
                Assert.Equal(LabelCraftErrorCode.QuantityInvalid, qtyRes.ErrorCode);
                Assert.Empty(rawTransport.SentJobs);

                // 确认流水号未因非法调用而误推进
                var after = await repo.LoadAsync(alblPath, ct);
                Assert.False(after.RuntimeState.SerialProgressMap.ContainsKey("f_sn"));
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
