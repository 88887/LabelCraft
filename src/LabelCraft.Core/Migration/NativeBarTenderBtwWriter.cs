using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;

namespace LabelCraft.Core.Migration
{
    /// <summary>
    /// Pure managed RFC 1950 zlib codec (netstandard2.0 compatible: .NET Framework 4.7.2 &amp; .NET 10).
    /// Writes full zlib header (0x78 0x9C) + DEFLATE stream + big-endian Adler-32 checksum.
    /// </summary>
    internal static class ManagedZlibCodec
    {
        public static byte[] Compress(byte[] rawBytes)
        {
            if (rawBytes == null) throw new ArgumentNullException(nameof(rawBytes));

            using (var ms = new MemoryStream())
            {
                // RFC 1950 header: CMF=0x78 (Deflate, 32K window), FLG=0x9C (default compression, FCHECK valid: (0x78*256+0x9C)%31 == 0)
                ms.WriteByte(0x78);
                ms.WriteByte(0x9C);

                using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                {
                    deflate.Write(rawBytes, 0, rawBytes.Length);
                }

                var adler = ComputeAdler32(rawBytes);
                ms.WriteByte((byte)((adler >> 24) & 0xFF));
                ms.WriteByte((byte)((adler >> 16) & 0xFF));
                ms.WriteByte((byte)((adler >> 8) & 0xFF));
                ms.WriteByte((byte)(adler & 0xFF));
                return ms.ToArray();
            }
        }

        public static byte[] Decompress(byte[] zlibBytes)
        {
            if (zlibBytes == null || zlibBytes.Length < 6)
            {
                throw new InvalidDataException("Invalid zlib stream.");
            }

            byte cmf = zlibBytes[0];
            byte flg = zlibBytes[1];
            if ((cmf & 0x0F) != 8 || (((cmf << 8) + flg) % 31) != 0)
            {
                throw new InvalidDataException("Invalid zlib header.");
            }

            int offset = 2;
            if ((flg & 0x20) != 0)
            {
                // FDICT present (4 bytes)
                offset += 4;
            }
            if (offset >= zlibBytes.Length - 4)
            {
                throw new InvalidDataException("Truncated zlib stream.");
            }

            using (var input = new MemoryStream(zlibBytes, offset, zlibBytes.Length - offset - 4, writable: false))
            using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                deflate.CopyTo(output);
                var result = output.ToArray();

                uint expectedAdler =
                    ((uint)zlibBytes[zlibBytes.Length - 4] << 24) |
                    ((uint)zlibBytes[zlibBytes.Length - 3] << 16) |
                    ((uint)zlibBytes[zlibBytes.Length - 2] << 8) |
                    zlibBytes[zlibBytes.Length - 1];
                uint actualAdler = ComputeAdler32(result);
                if (actualAdler != expectedAdler)
                {
                    throw new InvalidDataException("Zlib Adler-32 checksum mismatch.");
                }
                return result;
            }
        }

        public static uint ComputeAdler32(byte[] data)
        {
            const uint modAdler = 65521;
            uint s1 = 1;
            uint s2 = 0;
            for (int i = 0; i < data.Length; i++)
            {
                s1 = (s1 + data[i]) % modAdler;
                s2 = (s2 + s1) % modAdler;
            }
            return (s2 << 16) | s1;
        }
    }

    /// <summary>
    /// MFC Unicode CString binary encoder (AfxWriteStringLength + UTF-16LE payload).
    /// Supports empty strings, BMP/CJK, &gt;254 UTF-16 code units, and surrogate pairs.
    /// </summary>
    internal static class MfcCStringCodec
    {
        public static byte[] EncodeUnicode(string? value)
        {
            var text = value ?? string.Empty;
            int codeUnits = text.Length; // UTF-16 code units, matching MFC CStringW::GetLength()
            var utf16 = Encoding.Unicode.GetBytes(text);

            using (var ms = new MemoryStream(utf16.Length + 10))
            {
                // MFC Unicode string tag: FF FE FF
                ms.WriteByte(0xFF);
                ms.WriteByte(0xFE);
                ms.WriteByte(0xFF);

                if (codeUnits < 0xFF)
                {
                    ms.WriteByte((byte)codeUnits);
                }
                else if (codeUnits < 0xFFFE)
                {
                    ms.WriteByte(0xFF);
                    ms.WriteByte((byte)(codeUnits & 0xFF));
                    ms.WriteByte((byte)((codeUnits >> 8) & 0xFF));
                }
                else
                {
                    // MFC AfxWriteStringLength: 0xFF + 0xFFFF + uint32 length
                    ms.WriteByte(0xFF);
                    ms.WriteByte(0xFF);
                    ms.WriteByte(0xFF);
                    ms.WriteByte((byte)(codeUnits & 0xFF));
                    ms.WriteByte((byte)((codeUnits >> 8) & 0xFF));
                    ms.WriteByte((byte)((codeUnits >> 16) & 0xFF));
                    ms.WriteByte((byte)((codeUnits >> 24) & 0xFF));
                }

                if (utf16.Length > 0)
                {
                    ms.Write(utf16, 0, utf16.Length);
                }

                return ms.ToArray();
            }
        }

        public static byte[] ReplaceAll(byte[] source, byte[] pattern, byte[] replacement)
        {
            if (pattern.Length == 0) return source;
            int first = IndexOf(source, pattern, 0);
            if (first < 0) return source;

            using (var ms = new MemoryStream(source.Length + Math.Max(0, replacement.Length - pattern.Length) * 2))
            {
                int pos = 0;
                int match = first;
                while (match >= 0)
                {
                    if (match > pos)
                    {
                        ms.Write(source, pos, match - pos);
                    }
                    if (replacement.Length > 0)
                    {
                        ms.Write(replacement, 0, replacement.Length);
                    }
                    pos = match + pattern.Length;
                    match = IndexOf(source, pattern, pos);
                }
                if (pos < source.Length)
                {
                    ms.Write(source, pos, source.Length - pos);
                }
                return ms.ToArray();
            }
        }

        public static int IndexOf(byte[] buffer, byte[] pattern, int startIndex)
        {
            if (pattern.Length == 0 || startIndex < 0 || startIndex > buffer.Length - pattern.Length)
            {
                return -1;
            }

            byte first = pattern[0];
            int limit = buffer.Length - pattern.Length;
            for (int i = startIndex; i <= limit; i++)
            {
                if (buffer[i] != first) continue;
                bool matched = true;
                for (int j = 1; j < pattern.Length; j++)
                {
                    if (buffer[i + j] != pattern[j])
                    {
                        matched = false;
                        break;
                    }
                }
                if (matched) return i;
            }
            return -1;
        }
    }

    internal sealed class NativeBtwPrimitivePack
    {
        public int ArchiveVersion { get; set; }
        public string CompatibleVersion { get; set; } = "10.1";
        public ushort StartPid { get; set; }
        public int HeadPaperWhOffset { get; set; }
        public int HeadMarginsAndLabelWhOffset { get; set; }
        public int HeadRowsColsOffset { get; set; }
        public int TailBgInstPidOffset { get; set; }
        public int TailDlgInstPidOffset { get; set; }
        public int TailNumFmtClsPidOffset { get; set; }
        public int TextFontNameOffset { get; set; }
        public int TextAnchorOffset { get; set; } = 62;
        public int BoxWhOffset { get; set; }
        public int LineCoordsOffset { get; set; }

        public byte[] Prefix { get; set; } = Array.Empty<byte>();
        public byte[] Head { get; set; } = Array.Empty<byte>();
        public byte[] Tail { get; set; } = Array.Empty<byte>();
        public byte[] TextData { get; set; } = Array.Empty<byte>();
        public byte[] BcC128Data { get; set; } = Array.Empty<byte>();
        public byte[] BcC39FullAsciiData { get; set; } = Array.Empty<byte>();
        public byte[] BcQrcodeData { get; set; } = Array.Empty<byte>();
        public byte[] BcEAN13Data { get; set; } = Array.Empty<byte>();
        public byte[] BcDatamatrixData { get; set; } = Array.Empty<byte>();
        public byte[] BoxData { get; set; } = Array.Empty<byte>();
        public byte[] LineData { get; set; } = Array.Empty<byte>();
        public byte[] PictureData { get; set; } = Array.Empty<byte>();

        private static readonly Lazy<NativeBtwPrimitivePack> _instance10_1 = new Lazy<NativeBtwPrimitivePack>(() => LoadFromEmbeddedResource("NativeBtwPrimitives10_1.bin"));
        private static readonly Lazy<NativeBtwPrimitivePack> _instance2016R1 = new Lazy<NativeBtwPrimitivePack>(() => LoadFromEmbeddedResource("NativeBtwPrimitives2016R1.bin"));

        public static NativeBtwPrimitivePack Instance => _instance10_1.Value;

        public static NativeBtwPrimitivePack GetForVersion(BarTenderTargetVersion version) => version switch
        {
            BarTenderTargetVersion.Version2016R1 => _instance2016R1.Value,
            BarTenderTargetVersion.Version10_1 => _instance10_1.Value,
            _ => throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "不支持的 BarTender 目标版本。")
        };

        private static NativeBtwPrimitivePack LoadFromEmbeddedResource(string resourceFileName)
        {
            var asm = typeof(NativeBtwPrimitivePack).GetTypeInfo().Assembly;
            var resName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(resourceFileName, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(resName))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InternalError,
                    $"缺少内置 BarTender 原生原语资源包（{resourceFileName}），无法导出 .btw。");
            }

            byte[] container;
            using (var s = asm.GetManifestResourceStream(resName!))
            using (var ms = new MemoryStream())
            {
                if (s == null)
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InternalError, "无法读取内置 BarTender 原生原语资源。");
                }
                s.CopyTo(ms);
                container = ms.ToArray();
            }

            if (container.Length < 16 ||
                container[0] != (byte)'A' || container[1] != (byte)'L' || container[2] != (byte)'B' ||
                container[3] != (byte)'T' || container[4] != (byte)'1' || container[5] != (byte)'0' ||
                container[6] != (byte)'1' || container[7] != 0)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InternalError, "内置 BarTender 原生原语资源格式损坏。");
            }

            int metaLen = BitConverter.ToInt32(container, 8);
            if (metaLen <= 0 || 12 + metaLen >= container.Length)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InternalError, "内置 BarTender 原生原语元数据长度无效。");
            }

            var metaJson = Encoding.UTF8.GetString(container, 12, metaLen);
            var compressedBlobs = new byte[container.Length - 12 - metaLen];
            Buffer.BlockCopy(container, 12 + metaLen, compressedBlobs, 0, compressedBlobs.Length);
            var rawBlobs = ManagedZlibCodec.Decompress(compressedBlobs);

            using (var doc = JsonDocument.Parse(metaJson))
            {
                var root = doc.RootElement;
                var blobs = root.GetProperty("blobs");

                byte[] Slice(string key)
                {
                    var entry = blobs.GetProperty(key);
                    int off = entry.GetProperty("offset").GetInt32();
                    int len = entry.GetProperty("length").GetInt32();
                    var buf = new byte[len];
                    Buffer.BlockCopy(rawBlobs, off, buf, 0, len);
                    return buf;
                }

                return new NativeBtwPrimitivePack
                {
                    ArchiveVersion = root.GetProperty("archiveVersion").GetInt32(),
                    CompatibleVersion = root.GetProperty("compatibleVersion").GetString() ?? "10.1",
                    StartPid = (ushort)root.GetProperty("startPid").GetInt32(),
                    HeadPaperWhOffset = root.GetProperty("headPaperWhOffset").GetInt32(),
                    HeadMarginsAndLabelWhOffset = root.GetProperty("headMarginsAndLabelWhOffset").GetInt32(),
                    HeadRowsColsOffset = root.GetProperty("headRowsColsOffset").GetInt32(),
                    TailBgInstPidOffset = root.GetProperty("tailBgInstPidOffset").GetInt32(),
                    TailDlgInstPidOffset = root.GetProperty("tailDlgInstPidOffset").GetInt32(),
                    TailNumFmtClsPidOffset = root.GetProperty("tailNumFmtClsPidOffset").GetInt32(),
                    TextFontNameOffset = root.GetProperty("textFontNameOffset").GetInt32(),
                    TextAnchorOffset = root.TryGetProperty("textAnchorOffset", out var anchorProp) ? anchorProp.GetInt32() : 62,
                    BoxWhOffset = root.GetProperty("boxWhOffset").GetInt32(),
                    LineCoordsOffset = root.GetProperty("lineCoordsOffset").GetInt32(),
                    Prefix = Slice("prefix"),
                    Head = Slice("head"),
                    Tail = Slice("tail"),
                    TextData = Slice("TextData"),
                    BcC128Data = Slice("BcC128Data"),
                    BcC39FullAsciiData = Slice("BcC39FullAsciiData"),
                    BcQrcodeData = Slice("BcQrcodeData"),
                    BcEAN13Data = Slice("BcEAN13Data"),
                    BcDatamatrixData = Slice("BcDatamatrixData"),
                    BoxData = Slice("BoxData"),
                    LineData = Slice("LineData"),
                    PictureData = Slice("PictureData"),
                };
            }
        }
    }

    /// <summary>
    /// Pure managed native editable BarTender 10.1 (.btw / ArchiveVersion=88634) serializer (T4.4-RC1 / ADR-0008).
    /// Requires no local BarTender installation and no external seed files.
    /// </summary>
    public sealed class NativeBarTenderBtwWriter
    {
        private const int MaxObjectsPerDocument = 4000;
        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        private static readonly byte[] PngIendMarker = { 0x49, 0x45, 0x4E, 0x44 };
        private static readonly byte[] SeedTextName = MfcCStringCodec.EncodeUnicode("文本 2");
        private static readonly byte[] SeedTextValue = MfcCStringCodec.EncodeUnicode("AL_TEXT_SEED");
        private static readonly byte[] SeedC128Name = MfcCStringCodec.EncodeUnicode("条形码 1");
        private static readonly byte[] SeedC128Value = MfcCStringCodec.EncodeUnicode("AL128SEED");
        private static readonly byte[] SeedC39Name = MfcCStringCodec.EncodeUnicode("条形码 2");
        private static readonly byte[] SeedC39Value = MfcCStringCodec.EncodeUnicode("AL39SEED");
        private static readonly byte[] SeedQrName = MfcCStringCodec.EncodeUnicode("条形码 3");
        private static readonly byte[] SeedQrValue = MfcCStringCodec.EncodeUnicode("AL_QR_SEED");
        private static readonly byte[] SeedEan13Name = MfcCStringCodec.EncodeUnicode("条形码 4");
        private static readonly byte[] SeedEan13Value = MfcCStringCodec.EncodeUnicode("123456789012");
        private static readonly byte[] SeedDmName = MfcCStringCodec.EncodeUnicode("条形码 5");
        private static readonly byte[] SeedDmValue = MfcCStringCodec.EncodeUnicode("AL_DM_SEED");
        private static readonly byte[] SeedBoxName = MfcCStringCodec.EncodeUnicode("方框 1");
        private static readonly byte[] SeedLineName = MfcCStringCodec.EncodeUnicode("线条 1");
        private static readonly byte[] SeedPicName = MfcCStringCodec.EncodeUnicode("图片 1");
        private static readonly byte[] BarcodeHriTextMarker = Encoding.Unicode.GetBytes("Text 1");
        private static readonly byte[] BoxOptionsMarker = Encoding.Unicode.GetBytes("Box Options");

        private static readonly byte[] ImageHandleClassHdr = BuildNewClassHeader("ImageHandle");
        private static readonly byte[] ImageHandleRefClassHdr = BuildNewClassHeader("ImageHandleRef");

        public BarTenderBtwExportOutcome Build(
            LoadedTemplate loaded,
            BarTenderTargetVersion requestedVersion,
            IReadOnlyDictionary<string, string>? fieldValues = null,
            Action<string>? diagnosticLog = null)
        {
            if (loaded == null || loaded.Template == null)
            {
                return new BarTenderBtwExportOutcome(false, null, LabelCraftErrorCode.TemplateCorrupted, "源模板内容为空，无法导出 .btw。");
            }

            var template = loaded.Template;
            var page = template.Page;
            if (page == null ||
                !BarTenderTemplateMigrationService.IsFinitePositive(page.LabelWidthMm) ||
                !BarTenderTemplateMigrationService.IsFinitePositive(page.LabelHeightMm))
            {
                return new BarTenderBtwExportOutcome(false, null, LabelCraftErrorCode.TemplateCorrupted, "源模板页面尺寸无效，无法导出 .btw。");
            }

            var pack = NativeBtwPrimitivePack.GetForVersion(requestedVersion);
            var warnings = new List<string>();

            // Build read-only snapshot field values (never mutates template or advances serial state)
            var resolvedInputs = BuildReadOnlyFieldValues(template, loaded.RuntimeState, fieldValues);
            var resolvedElementValues = SegmentValueResolver.ResolveElementValues(
                template,
                resolvedInputs,
                strict: false,
                timestampSnapshot: null,
                onNonFatalLengthMismatch: null,
                segmentValuesOut: null);

            // Resolve ordered printable elements (respecting T2.24 Layers order & ZIndex)
            var activeLayers = TemplateLayerResolver.GetEffectiveLayers(template);
            var neverLayerIds = new HashSet<string>(
                activeLayers.Where(l => l.PrintMode == LayerPrintMode.Never).Select(l => l.Id),
                StringComparer.Ordinal);
            if (neverLayerIds.Count > 0)
            {
                warnings.Add($"已跳过 {neverLayerIds.Count} 个设为“永不打印（Never）”的标签层。");
            }

            var conditionalLayers = activeLayers.Where(l => l.PrintMode == LayerPrintMode.Conditional).ToList();
            if (conditionalLayers.Count > 0)
            {
                warnings.Add($"模板包含 {conditionalLayers.Count} 个条件打印层，已按当前快照值决定是否导出对应对象（BarTender 10.1 静态导出不保留条件公式）。");
            }

            var orderedElements = TemplateLayerResolver.GetOrderedElementsForPrint(
                template,
                new ExpandedLabelData
                {
                    FieldValues = resolvedInputs,
                    ElementValues = resolvedElementValues
                });

            if (orderedElements.Count > MaxObjectsPerDocument)
            {
                return new BarTenderBtwExportOutcome(
                    false,
                    null,
                    LabelCraftErrorCode.InvalidArgument,
                    $"模板对象数量（{orderedElements.Count}）超过原生 .btw 单文档安全上限（{MaxObjectsPerDocument}）。");
            }

            var classPids = new Dictionary<string, ushort>(StringComparer.Ordinal);
            ushort nextPid = pack.StartPid;
            ushort? imageHandleClassPid = null;
            ushort? imageHandleRefClassPid = null;

            var serializedObjects = new List<byte[]>(orderedElements.Count);
            var zOrderPids = new List<ushort>(orderedElements.Count);
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            byte[] WriteClassHeader(string className)
            {
                if (!classPids.TryGetValue(className, out var clsPid))
                {
                    clsPid = nextPid;
                    nextPid++;
                    classPids[className] = clsPid;
                    return BuildNewClassHeader(className);
                }
                return BitConverter.GetBytes((ushort)(0x8000 | clsPid));
            }

            string AllocateUniqueName(LabelElement el, string fallbackPrefix, int index)
            {
                var baseName = string.IsNullOrWhiteSpace(el.Name) ? $"{fallbackPrefix}_{index}" : el.Name!.Trim();
                if (baseName.Length > 80) baseName = baseName.Substring(0, 80);
                var candidate = baseName;
                int suffix = 2;
                while (!usedNames.Add(candidate))
                {
                    candidate = $"{baseName}_{suffix++}";
                }
                return candidate;
            }

            int objOrdinal = 0;
            foreach (var element in orderedElements)
            {
                objOrdinal++;
                var displayId = !string.IsNullOrWhiteSpace(element.Name) ? element.Name! : element.Id;

                if (element is TextElement textEl)
                {
                    var name = AllocateUniqueName(textEl, "Text", objOrdinal);
                    var content = ResolveTextValue(textEl, resolvedElementValues, resolvedInputs);
                    WarnUnsupportedTextFeatures(textEl, displayId, warnings);

                    var clsHdr = WriteClassHeader("TextData");
                    ushort instPid = nextPid;
                    nextPid += 6; // TextData + 5 internal sub-objects

                    var body = BuildTextBody(pack, textEl, displayId, name, content, warnings);
                    serializedObjects.Add(Combine(clsHdr, body));
                    zOrderPids.Add(instPid);
                }
                else if (element is BarcodeElement bcEl)
                {
                    var name = AllocateUniqueName(bcEl, "Barcode", objOrdinal);
                    var content = ResolveTextValue(bcEl, resolvedElementValues, resolvedInputs);
                    if (string.IsNullOrEmpty(content))
                    {
                        if (bcEl.Symbology == BarcodeSymbology.Ean13)
                        {
                            return new BarTenderBtwExportOutcome(
                                false,
                                null,
                                LabelCraftErrorCode.InvalidArgument,
                                $"EAN-13 条码对象「{displayId}」内容为空，无法生成合法商品条码，已拒绝导出。");
                        }
                        content = "000000";
                        warnings.Add($"条码对象「{displayId}」内容为空，已使用默认占位数据以保证 BarTender 可打开。");
                    }

                    if (!TryMapBarcodePrimitive(pack, bcEl, displayId, content, warnings, out var className, out var templateBytes, out var seedName, out var seedValue, out var normalizedData, out var fatalError))
                    {
                        if (!string.IsNullOrEmpty(fatalError))
                        {
                            return new BarTenderBtwExportOutcome(
                                false,
                                null,
                                LabelCraftErrorCode.InvalidArgument,
                                fatalError);
                        }
                        continue;
                    }

                    WarnUnsupportedBarcodeFeatures(bcEl, displayId, warnings);

                    var clsHdr = WriteClassHeader(className);
                    ushort instPid = nextPid;
                    nextPid += 15; // Verified 15 PIDs for each standard BarTender barcode primitive

                    var body = BuildBarcodeBody(templateBytes, bcEl, name, normalizedData, seedName, seedValue);
                    serializedObjects.Add(Combine(clsHdr, body));
                    zOrderPids.Add(instPid);
                }
                else if (element is RectElement rectEl)
                {
                    var name = AllocateUniqueName(rectEl, "Box", objOrdinal);
                    if (rectEl.ShapeKind != ShapeKind.Rectangle)
                    {
                        warnings.Add($"图形对象「{displayId}」类型为 {rectEl.ShapeKind}，BarTender 原生导出已按外接矩形框（BoxData）降级输出。");
                    }
                    if (rectEl.IsFilled || rectEl.DashStyle != ShapeDashStyle.Solid || rectEl.CornerRadiusMm > 0.01)
                    {
                        warnings.Add($"图形对象「{displayId}」的填充/虚线/圆角样式在当前原生导出中已降级为实线矩形框。");
                    }

                    var clsHdr = WriteClassHeader("BoxData");
                    ushort instPid = nextPid;
                    nextPid += 1;

                    var body = BuildBoxBody(pack, rectEl, name);
                    serializedObjects.Add(Combine(clsHdr, body));
                    zOrderPids.Add(instPid);
                }
                else if (element is LineElement lineEl)
                {
                    var name = AllocateUniqueName(lineEl, "Line", objOrdinal);
                    var clsHdr = WriteClassHeader("LineData");
                    ushort instPid = nextPid;
                    nextPid += 1;

                    var body = BuildLineBody(pack, lineEl, name);
                    serializedObjects.Add(Combine(clsHdr, body));
                    zOrderPids.Add(instPid);
                }
                else if (element is ImageElement imgEl)
                {
                    if (loaded.Assets == null ||
                        string.IsNullOrWhiteSpace(imgEl.AssetFileName) ||
                        !loaded.Assets.TryGetValue(imgEl.AssetFileName, out var assetBytes) ||
                        assetBytes == null ||
                        !IsValidPng(assetBytes))
                    {
                        warnings.Add($"图片对象「{displayId}」缺少有效的 PNG 资产（{imgEl.AssetFileName}），已跳过该图片对象。");
                        continue;
                    }

                    var name = AllocateUniqueName(imgEl, "Picture", objOrdinal);
                    var clsHdr = WriteClassHeader("PictureData");
                    ushort instPid = nextPid;

                    byte[] body;
                    if (!imageHandleClassPid.HasValue)
                    {
                        // First PictureData defines ImageHandle (+6 from instPid) and ImageHandleRef (+8 from instPid)
                        // Verified in 10.1 clean ref: PictureData=0x67, ImageHandle class=0x6d, inst=0x6e, ImageHandleRef class=0x6f, inst=0x70, next=0x71 (cost 10)
                        imageHandleClassPid = (ushort)(instPid + 6);
                        imageHandleRefClassPid = (ushort)(instPid + 8);
                        nextPid += 10;
                        body = BuildPictureBody(pack, imgEl, name, assetBytes, null, null);
                    }
                    else
                    {
                        // Subsequent PictureData reuses ImageHandle & ImageHandleRef class PIDs (cost 8 instead of 10)
                        nextPid += 8;
                        body = BuildPictureBody(pack, imgEl, name, assetBytes, imageHandleClassPid.Value, imageHandleRefClassPid!.Value);
                    }

                    serializedObjects.Add(Combine(clsHdr, body));
                    zOrderPids.Add(instPid);
                }
                else
                {
                    warnings.Add($"对象「{displayId}」（类型 {element.GetType().Name}）暂不支持原生 .btw 导出，已跳过。");
                }
            }

            // Ensure PID fits in 16-bit CArchive table (< 0x7F00 to avoid 32-bit big-object tag overflow)
            if (nextPid > 0x7E00)
            {
                return new BarTenderBtwExportOutcome(
                    false,
                    null,
                    LabelCraftErrorCode.InvalidArgument,
                    "模板对象序列化所需 CArchive PID 超出 16 位安全范围，已拒绝导出以防生成损坏文件。");
            }

            // Assemble Head with PageSetup (LabelWidth, LabelHeight, Margins, Columns)
            var head = (byte[])pack.Head.Clone();
            PatchPageSetup(head, pack, page);

            // Assemble Tail with synchronized BackgroundData, DialogData, and NumberFormatData PIDs
            var tail = (byte[])pack.Tail.Clone();
            ushort bgInstPid = (ushort)(nextPid + 1);
            ushort dlgInstPid = (ushort)(bgInstPid + 12);
            ushort numFmtClsRef = (ushort)(0x8000 | (bgInstPid + 17));
            WriteUInt16LE(tail, pack.TailBgInstPidOffset, bgInstPid);
            WriteUInt16LE(tail, pack.TailDlgInstPidOffset, dlgInstPid);
            WriteUInt16LE(tail, pack.TailNumFmtClsPidOffset, numFmtClsRef);

            // Concatenate full CArchive uncompressed stream
            byte[] rawCArchive;
            using (var ms = new MemoryStream(head.Length + tail.Length + serializedObjects.Count * 2048))
            {
                ms.Write(head, 0, head.Length);

                // CObList count + objects
                var countBytes = BitConverter.GetBytes((ushort)serializedObjects.Count);
                ms.Write(countBytes, 0, 2);
                foreach (var obj in serializedObjects)
                {
                    ms.Write(obj, 0, obj.Length);
                }

                // Z-Order PID list count + PIDs
                ms.Write(countBytes, 0, 2);
                foreach (var pid in zOrderPids)
                {
                    var pb = BitConverter.GetBytes(pid);
                    ms.Write(pb, 0, 2);
                }

                ms.Write(tail, 0, tail.Length);
                rawCArchive = ms.ToArray();
            }

            var compressedStream = ManagedZlibCodec.Compress(rawCArchive);
            var finalBtw = Combine(pack.Prefix, compressedStream);

            // Final sanity check: verify binary header & CompatibleVersion token matches requested version
            using (var verifyStream = new MemoryStream(finalBtw, writable: false))
            {
                if (!LocalBarTender2016SdkProbe.HasBarTenderBinaryHeader(verifyStream))
                {
                    return new BarTenderBtwExportOutcome(
                        false,
                        null,
                        LabelCraftErrorCode.InternalError,
                        "生成的原生 .btw 文件头校验失败，已中止输出。");
                }
            }

            var expectedCompatibleToken = $"CompatibleVersion={requestedVersion.ToCompatibleVersionLabel()}";
            var headAscii = Encoding.ASCII.GetString(finalBtw, 0, Math.Min(512, finalBtw.Length));
            if (headAscii.IndexOf(expectedCompatibleToken, StringComparison.OrdinalIgnoreCase) < 0)
            {
                return new BarTenderBtwExportOutcome(
                    false,
                    null,
                    LabelCraftErrorCode.InternalError,
                    $"生成的原生 .btw 文件头未匹配所选版本（{requestedVersion.ToCompatibleVersionLabel()}），已中止输出。");
            }

            diagnosticLog?.Invoke($"纯托管原生 .btw 生成成功：objects={serializedObjects.Count}, raw={rawCArchive.Length}, btw={finalBtw.Length}, format={pack.CompatibleVersion}({pack.ArchiveVersion})。");
            return new BarTenderBtwExportOutcome(true, finalBtw, LabelCraftErrorCode.None, null, warnings);
        }

        private static void PatchPageSetup(byte[] head, NativeBtwPrimitivePack pack, PageSetup page)
        {
            int cols = Math.Max(1, page.Columns);
            double colGapMm = IsFiniteNonNegative(page.ColumnGapMm) ? page.ColumnGapMm : 0.0;
            double labelWMm = page.LabelWidthMm;
            double labelHMm = page.LabelHeightMm;
            double paperWMm = cols <= 1 ? labelWMm : (labelWMm * cols + colGapMm * (cols - 1));
            double paperHMm = labelHMm;

            int paperW = MmToMil(paperWMm);
            int paperH = MmToMil(paperHMm);
            int labelW = MmToMil(labelWMm);
            int labelH = MmToMil(labelHMm);

            WriteInt32LE(head, pack.HeadPaperWhOffset, paperW);
            WriteInt32LE(head, pack.HeadPaperWhOffset + 4, paperH);

            // MarginL, MarginR, MarginT, MarginB = 0, LabelWidth, LabelHeight
            WriteInt32LE(head, pack.HeadMarginsAndLabelWhOffset, 0);
            WriteInt32LE(head, pack.HeadMarginsAndLabelWhOffset + 4, 0);
            WriteInt32LE(head, pack.HeadMarginsAndLabelWhOffset + 8, 0);
            WriteInt32LE(head, pack.HeadMarginsAndLabelWhOffset + 12, 0);
            WriteInt32LE(head, pack.HeadMarginsAndLabelWhOffset + 16, labelW);
            WriteInt32LE(head, pack.HeadMarginsAndLabelWhOffset + 20, labelH);

            // Rows = 1, Columns = cols
            WriteInt32LE(head, pack.HeadRowsColsOffset, 1);
            WriteInt32LE(head, pack.HeadRowsColsOffset + 4, cols);
        }

        private static byte[] BuildTextBody(
            NativeBtwPrimitivePack pack,
            TextElement el,
            string displayId,
            string name,
            string content,
            List<string> warnings)
        {
            var body = (byte[])pack.TextData.Clone();

            // Coordinates X, Y in 1/1000 inch (mil)
            WriteInt32LE(body, 0, MmToMil(el.XMm));
            WriteInt32LE(body, 4, MmToMil(el.YMm));
            // Force Top-Left anchor (0x00) so X/Y matches LabelCraft top-left coordinates instead of seed's Top-Right (0x02)
            int anchorOff = pack.TextAnchorOffset;
            if (anchorOff > 0 && body.Length > anchorOff && body[anchorOff - 1] == 0x01)
            {
                body[anchorOff] = 0x00;
            }

            // LOGFONTW font attributes
            int fnOff = pack.TextFontNameOffset;
            double pt = el.FontSizePt;
            if (double.IsNaN(pt) || double.IsInfinity(pt) || pt <= 0.5 || pt > 500.0)
            {
                warnings.Add($"文本对象「{displayId}」字号（{el.FontSizePt} pt）超出支持范围（0.5~500 pt），已回退为 9 pt。");
                pt = 9.0;
            }
            int lfHeight = -(int)Math.Round(pt * 20.0); // twips (1pt = 20 twips)
            WriteInt32LE(body, fnOff - 32, lfHeight);
            WriteInt32LE(body, fnOff - 28, lfHeight);
            WriteInt32LE(body, fnOff - 12, el.IsBold ? 700 : 400);
            body[fnOff - 8] = el.IsItalic ? (byte)1 : (byte)0;
            body[fnOff - 7] = el.IsUnderline ? (byte)1 : (byte)0;
            body[fnOff - 6] = el.IsStrikethrough ? (byte)1 : (byte)0;
            body[fnOff - 5] = 1; // DEFAULT_CHARSET (supports ASCII + CJK)

            string fontName = string.IsNullOrWhiteSpace(el.FontFamily) ? "Arial" : el.FontFamily.Trim();
            if (fontName.Length > 31)
            {
                var truncated = fontName.Substring(0, 31);
                warnings.Add($"文本对象「{displayId}」字体名「{fontName}」超过 Windows LOGFONTW 31 字符上限，已截断为「{truncated}」。");
                fontName = truncated;
            }
            Array.Clear(body, fnOff, 64);
            var fnBytes = Encoding.Unicode.GetBytes(fontName);
            Buffer.BlockCopy(fnBytes, 0, body, fnOff, Math.Min(fnBytes.Length, 62));

            // Replace MFC Unicode CStrings for object name and embedded text value
            body = MfcCStringCodec.ReplaceAll(body, SeedTextName, MfcCStringCodec.EncodeUnicode(name));
            body = MfcCStringCodec.ReplaceAll(body, SeedTextValue, MfcCStringCodec.EncodeUnicode(content));
            return body;
        }

        private static bool TryMapBarcodePrimitive(
            NativeBtwPrimitivePack pack,
            BarcodeElement bcEl,
            string displayId,
            string rawContent,
            List<string> warnings,
            out string className,
            out byte[] templateBytes,
            out byte[] seedName,
            out byte[] seedValue,
            out string normalizedData,
            out string? fatalError)
        {
            normalizedData = rawContent;
            fatalError = null;
            switch (bcEl.Symbology)
            {
                case BarcodeSymbology.Code128:
                case BarcodeSymbology.Gs1_128:
                    className = "BcC128Data";
                    templateBytes = pack.BcC128Data;
                    seedName = SeedC128Name;
                    seedValue = SeedC128Value;
                    if (bcEl.Symbology == BarcodeSymbology.Gs1_128)
                    {
                        warnings.Add($"条码对象「{displayId}」为 GS1-128，已按原生 Code 128（BcC128Data）输出，请在 BarTender 中复核 FNC1/AI 规则。");
                    }
                    return true;

                case BarcodeSymbology.Code39:
                    className = "BcC39FullAsciiData";
                    templateBytes = pack.BcC39FullAsciiData;
                    seedName = SeedC39Name;
                    seedValue = SeedC39Value;
                    return true;

                case BarcodeSymbology.Ean13:
                    className = "BcEAN13Data";
                    templateBytes = pack.BcEAN13Data;
                    seedName = SeedEan13Name;
                    seedValue = SeedEan13Value;
                    if (rawContent.Any(c => c < '0' || c > '9') || (rawContent.Length != 12 && rawContent.Length != 13))
                    {
                        fatalError = $"EAN-13 条码对象「{displayId}」数据无效：必须为 12 位或 13 位纯数字（不含空格或非数字字符），已拒绝导出以防篡改商品条码。";
                        return false;
                    }
                    if (rawContent.Length == 13)
                    {
                        int expectedCheck = ComputeEan13CheckDigit(rawContent);
                        int actualCheck = rawContent[12] - '0';
                        if (actualCheck != expectedCheck)
                        {
                            fatalError = $"EAN-13 条码对象「{displayId}」第 13 位校验码错误（期望 {expectedCheck}，实际 {actualCheck}），已拒绝导出以防输出错误商品条码。";
                            return false;
                        }
                        normalizedData = rawContent.Substring(0, 12);
                    }
                    else
                    {
                        normalizedData = rawContent;
                    }
                    return true;

                case BarcodeSymbology.QrCode:
                case BarcodeSymbology.Gs1QrCode:
                    className = "BcQrcodeData";
                    templateBytes = pack.BcQrcodeData;
                    seedName = SeedQrName;
                    seedValue = SeedQrValue;
                    if (bcEl.Symbology == BarcodeSymbology.Gs1QrCode)
                    {
                        warnings.Add($"条码对象「{displayId}」为 GS1 QR Code，已按原生 QR Code（BcQrcodeData）输出，请在 BarTender 中复核 GS1 模式。");
                    }
                    return true;

                case BarcodeSymbology.DataMatrix:
                case BarcodeSymbology.Gs1DataMatrix:
                    className = "BcDatamatrixData";
                    templateBytes = pack.BcDatamatrixData;
                    seedName = SeedDmName;
                    seedValue = SeedDmValue;
                    if (bcEl.Symbology == BarcodeSymbology.Gs1DataMatrix)
                    {
                        warnings.Add($"条码对象「{displayId}」为 GS1 DataMatrix，已按原生 DataMatrix（BcDatamatrixData）输出，请在 BarTender 中复核 GS1 前缀。");
                    }
                    return true;

                default:
                    className = string.Empty;
                    templateBytes = Array.Empty<byte>();
                    seedName = Array.Empty<byte>();
                    seedValue = Array.Empty<byte>();
                    warnings.Add($"条码对象「{displayId}」码制（{bcEl.Symbology}）尚未纳入一期原生 .btw 映射范围，已跳过。");
                    return false;
            }
        }

        private static int ComputeEan13CheckDigit(string digits12Or13)
        {
            int sum = 0;
            for (int i = 0; i < 12; i++)
            {
                int d = digits12Or13[i] - '0';
                sum += (i % 2 == 0) ? d : d * 3;
            }
            return (10 - (sum % 10)) % 10;
        }

        private static byte[] BuildBarcodeBody(
            byte[] templateBytes,
            BarcodeElement el,
            string name,
            string dataValue,
            byte[] seedName,
            byte[] seedValue)
        {
            var body = (byte[])templateBytes.Clone();
            WriteInt32LE(body, 0, MmToMil(el.XMm));
            WriteInt32LE(body, 4, MmToMil(el.YMm));

            // Set barcode bar height / 2D symbol height at (HRI "Text 1" - 102) in 1/1000 inch
            int hriTextPos = MfcCStringCodec.IndexOf(body, BarcodeHriTextMarker, 200);
            if (hriTextPos > 110 && el.HeightMm > 0.5 && el.HeightMm <= 500.0)
            {
                int heightOff = hriTextPos - 102;
                WriteInt32LE(body, heightOff, Math.Max(40, MmToMil(el.HeightMm)));
            }

            // Patch embedded HRI LOGFONTW entries (matches seed font "Microsoft YaHei UI" or "宋体")
            PatchBarcodeHriFonts(body, el);

            // Toggle HRI (human-readable text) visibility on embedded HRI sub-object:
            // Verified against BarTender 10.1/2016: byte at (last "Box Options" - 47) is HRI hidden flag (0=visible, 1=hidden)
            if (!el.ShowHumanReadableText)
            {
                int lastBoxOpt = LastIndexOf(body, BoxOptionsMarker);
                int hriHideFlagOff = lastBoxOpt - 47;
                if (lastBoxOpt > 60 && hriHideFlagOff >= 0 && body[hriHideFlagOff] == 0x00)
                {
                    body[hriHideFlagOff] = 0x01;
                }
            }

            body = MfcCStringCodec.ReplaceAll(body, seedName, MfcCStringCodec.EncodeUnicode(name));
            body = MfcCStringCodec.ReplaceAll(body, seedValue, MfcCStringCodec.EncodeUnicode(dataValue));
            return body;
        }

        private static readonly byte[] SeedHriFontYaHei = Encoding.Unicode.GetBytes("Microsoft YaHei UI");
        private static readonly byte[] SeedHriFontSimSun = Encoding.Unicode.GetBytes("宋体");

        private static void PatchBarcodeHriFonts(byte[] body, BarcodeElement el)
        {
            double pt = el.HriFontSizePt > 1.0 && el.HriFontSizePt <= 200.0 ? el.HriFontSizePt : 8.0;
            int lfHeight = -(int)Math.Round(pt * 20.0);
            string fontName = string.IsNullOrWhiteSpace(el.HriFontFamily) ? "Arial" : el.HriFontFamily.Trim();
            if (fontName.Length > 31) fontName = fontName.Substring(0, 31);
            var fnBytes = Encoding.Unicode.GetBytes(fontName);

            foreach (var marker in new[] { SeedHriFontYaHei, SeedHriFontSimSun })
            {
                int pos = 1500;
                while (pos < body.Length - 64)
                {
                    int fnOff = MfcCStringCodec.IndexOf(body, marker, pos);
                    if (fnOff < 0) break;
                    if (fnOff >= 32 && fnOff + 64 <= body.Length)
                    {
                        WriteInt32LE(body, fnOff - 32, lfHeight);
                        WriteInt32LE(body, fnOff - 28, lfHeight);
                        WriteInt32LE(body, fnOff - 12, 400); // Normal weight for HRI
                        body[fnOff - 5] = 1; // DEFAULT_CHARSET
                        Array.Clear(body, fnOff, 64);
                        Buffer.BlockCopy(fnBytes, 0, body, fnOff, Math.Min(fnBytes.Length, 62));
                    }
                    pos = fnOff + 64;
                }
            }
        }

        private static byte[] BuildBoxBody(NativeBtwPrimitivePack pack, RectElement el, string name)
        {
            var body = (byte[])pack.BoxData.Clone();
            WriteInt32LE(body, 0, MmToMil(el.XMm));
            WriteInt32LE(body, 4, MmToMil(el.YMm));
            // Verified BoxData layout: Height (int32) followed by Width (int32) in 1/1000 inch
            WriteInt32LE(body, pack.BoxWhOffset, Math.Max(1, MmToMil(el.HeightMm)));
            WriteInt32LE(body, pack.BoxWhOffset + 4, Math.Max(1, MmToMil(el.WidthMm)));
            // Stroke thickness at BoxWhOffset + 9 (1 byte flag at +8, then int32 thickness in mil)
            int strokeMil = Math.Max(1, MmToMil(el.StrokeThicknessMm > 0 ? el.StrokeThicknessMm : 0.25));
            WriteInt32LE(body, pack.BoxWhOffset + 9, strokeMil);

            body = MfcCStringCodec.ReplaceAll(body, SeedBoxName, MfcCStringCodec.EncodeUnicode(name));
            return body;
        }

        private static byte[] BuildLineBody(NativeBtwPrimitivePack pack, LineElement el, string name)
        {
            var body = (byte[])pack.LineData.Clone();
            var (sxMm, syMm, exMm, eyMm) = el.GetVisualEndpointsMm();
            int x1 = MmToMil(sxMm);
            int y1 = MmToMil(syMm);
            int x2 = MmToMil(exMm);
            int y2 = MmToMil(eyMm);
            int cx = (x1 + x2) / 2;
            int cy = (y1 + y2) / 2;
            int dist = (int)Math.Round(Math.Sqrt((double)(x2 - x1) * (x2 - x1) + (double)(y2 - y1) * (y2 - y1)));

            WriteInt32LE(body, 0, cx);
            WriteInt32LE(body, 4, cy);
            WriteInt32LE(body, pack.LineCoordsOffset, Math.Max(1, dist));
            WriteInt32LE(body, pack.LineCoordsOffset + 4, x1);
            WriteInt32LE(body, pack.LineCoordsOffset + 8, y1);
            WriteInt32LE(body, pack.LineCoordsOffset + 12, x2);
            WriteInt32LE(body, pack.LineCoordsOffset + 16, y2);
            int strokeMil = Math.Max(1, MmToMil(el.StrokeThicknessMm > 0 ? el.StrokeThicknessMm : 0.25));
            WriteInt32LE(body, pack.LineCoordsOffset + 24, strokeMil);

            body = MfcCStringCodec.ReplaceAll(body, SeedLineName, MfcCStringCodec.EncodeUnicode(name));
            return body;
        }

        private static byte[] BuildPictureBody(
            NativeBtwPrimitivePack pack,
            ImageElement el,
            string name,
            byte[] pngBytes,
            ushort? existingImageHandleClassPid,
            ushort? existingImageHandleRefClassPid)
        {
            var body = (byte[])pack.PictureData.Clone();
            WriteInt32LE(body, 0, MmToMil(el.XMm));
            WriteInt32LE(body, 4, MmToMil(el.YMm));

            // Replace embedded 1x1 PNG placeholder with target PNG bytes + 4-byte little-endian length prefix
            int pngOff = MfcCStringCodec.IndexOf(body, PngSignature, 0);
            int iendPos = pngOff >= 4 ? MfcCStringCodec.IndexOf(body, PngIendMarker, pngOff) : -1;
            if (pngOff < 4 || iendPos < 0 || iendPos + 8 > body.Length)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InternalError, "内置 PictureData 原语图像占位区损坏。");
            }

            int oldPngEnd = iendPos + 8;
            using (var ms = new MemoryStream(body.Length - (oldPngEnd - pngOff) + pngBytes.Length))
            {
                ms.Write(body, 0, pngOff - 4);
                var lenBytes = BitConverter.GetBytes(pngBytes.Length);
                ms.Write(lenBytes, 0, 4);
                ms.Write(pngBytes, 0, pngBytes.Length);
                ms.Write(body, oldPngEnd, body.Length - oldPngEnd);
                body = ms.ToArray();
            }

            if (existingImageHandleClassPid.HasValue)
            {
                body = MfcCStringCodec.ReplaceAll(
                    body,
                    ImageHandleClassHdr,
                    BitConverter.GetBytes((ushort)(0x8000 | existingImageHandleClassPid.Value)));
            }
            if (existingImageHandleRefClassPid.HasValue)
            {
                body = MfcCStringCodec.ReplaceAll(
                    body,
                    ImageHandleRefClassHdr,
                    BitConverter.GetBytes((ushort)(0x8000 | existingImageHandleRefClassPid.Value)));
            }

            body = MfcCStringCodec.ReplaceAll(body, SeedPicName, MfcCStringCodec.EncodeUnicode(name));
            return body;
        }

        private static void WarnUnsupportedTextFeatures(TextElement el, string displayId, List<string> warnings)
        {
            if (el.Rotation != RotationDegrees.Deg0)
            {
                warnings.Add($"文本对象「{displayId}」包含旋转角度（{(int)el.Rotation}°），原生 .btw 导出暂按 0° 输出，请在 BarTender 中微调。");
            }
            if (el.InvertColors || el.BorderEnabled || el.AutoFitMode != TextAutoFitMode.None)
            {
                warnings.Add($"文本对象「{displayId}」包含高级排版特性（反白/边框/自动适应），原生 .btw 导出已按标准文本输出。");
            }
        }

        private static void WarnUnsupportedBarcodeFeatures(BarcodeElement el, string displayId, List<string> warnings)
        {
            if (el.Rotation != RotationDegrees.Deg0)
            {
                warnings.Add($"条码对象「{displayId}」包含旋转角度（{(int)el.Rotation}°），原生 .btw 导出暂按 0° 输出，请在 BarTender 中微调。");
            }
        }

        private static Dictionary<string, string> BuildReadOnlyFieldValues(
            LabelTemplate template,
            TemplateRuntimeState? runtimeState,
            IReadOnlyDictionary<string, string>? overrides)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (template.Fields != null)
            {
                foreach (var field in template.Fields)
                {
                    if (string.IsNullOrWhiteSpace(field.Id)) continue;
                    string val = field.DefaultValue ?? string.Empty;
                    if (field.SourceType == FieldSourceType.ManualInput &&
                        runtimeState?.LastManualValues != null &&
                        runtimeState.LastManualValues.TryGetValue(field.Id, out var lastManual) &&
                        !string.IsNullOrEmpty(lastManual))
                    {
                        val = lastManual;
                    }
                    else if (field.SourceType == FieldSourceType.SerialNumber &&
                        runtimeState?.SerialProgressMap != null &&
                        runtimeState.SerialProgressMap.TryGetValue(field.Id, out var serialState) &&
                        serialState != null)
                    {
                        val = serialState.LastUsedNumber.ToString();
                    }
                    result[field.Id] = val;
                }
            }

            if (overrides != null)
            {
                foreach (var kv in overrides)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                    {
                        result[kv.Key] = kv.Value ?? string.Empty;
                    }
                }
            }

            return result;
        }

        private static string ResolveTextValue(
            LabelElement element,
            IReadOnlyDictionary<string, string> resolvedElementValues,
            IReadOnlyDictionary<string, string> fieldValues)
        {
            if (!string.IsNullOrEmpty(element.Id) &&
                resolvedElementValues.TryGetValue(element.Id, out var resolved) &&
                resolved != null)
            {
                return resolved;
            }
            return SegmentValueResolver.ResolveSegmentsLenient(SegmentValueResolver.GetSegments(element), fieldValues);
        }

        private static byte[] BuildNewClassHeader(string className)
        {
            var nameBytes = Encoding.ASCII.GetBytes(className);
            var buf = new byte[6 + nameBytes.Length];
            buf[0] = 0xFF;
            buf[1] = 0xFF;
            buf[2] = 0x01;
            buf[3] = 0x00;
            buf[4] = (byte)(nameBytes.Length & 0xFF);
            buf[5] = (byte)((nameBytes.Length >> 8) & 0xFF);
            Buffer.BlockCopy(nameBytes, 0, buf, 6, nameBytes.Length);
            return buf;
        }

        private static bool IsValidPng(byte[] bytes)
        {
            if (bytes.Length < 24) return false;
            for (int i = 0; i < PngSignature.Length; i++)
            {
                if (bytes[i] != PngSignature[i]) return false;
            }
            return MfcCStringCodec.IndexOf(bytes, PngIendMarker, 8) > 0;
        }

        private static bool IsFiniteNonNegative(double v) => !double.IsNaN(v) && !double.IsInfinity(v) && v >= 0.0;

        internal static int MmToMil(double mm)
        {
            if (double.IsNaN(mm) || double.IsInfinity(mm)) return 0;
            return (int)Math.Round(mm / 0.0254);
        }

        private static void WriteInt32LE(byte[] buf, int offset, int value)
        {
            buf[offset] = (byte)(value & 0xFF);
            buf[offset + 1] = (byte)((value >> 8) & 0xFF);
            buf[offset + 2] = (byte)((value >> 16) & 0xFF);
            buf[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static void WriteUInt16LE(byte[] buf, int offset, ushort value)
        {
            buf[offset] = (byte)(value & 0xFF);
            buf[offset + 1] = (byte)((value >> 8) & 0xFF);
        }

        private static int LastIndexOf(byte[] buffer, byte[] pattern)
        {
            int last = -1;
            int pos = 0;
            while (pos <= buffer.Length - pattern.Length)
            {
                int found = MfcCStringCodec.IndexOf(buffer, pattern, pos);
                if (found < 0) break;
                last = found;
                pos = found + 1;
            }
            return last;
        }

        private static byte[] Combine(byte[] a, byte[] b)
        {
            var result = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, result, 0, a.Length);
            Buffer.BlockCopy(b, 0, result, a.Length, b.Length);
            return result;
        }
    }

    /// <summary>
    /// Default pure-managed native .btw exporter (T4.4-RC1 / ADR-0008).
    /// Produces editable native BarTender 10.1 (.btw) documents offline with zero external dependencies.
    /// </summary>
    public sealed class NativeBarTenderBtwExporter : IBarTenderBtwExporter
    {
        public static NativeBarTenderBtwExporter Instance { get; } = new NativeBarTenderBtwExporter();
        private readonly NativeBarTenderBtwWriter _writer = new NativeBarTenderBtwWriter();

        public BarTenderBtwExportOutcome ExportFromRenderedPng(
            BarTenderBtwExportCommand command,
            Action<string>? diagnosticLog = null)
        {
            if (command == null)
            {
                return new BarTenderBtwExportOutcome(false, null, LabelCraftErrorCode.InvalidArgument, "导出命令不能为空。");
            }
            if (!Enum.IsDefined(typeof(BarTenderTargetVersion), command.TargetVersion))
            {
                return new BarTenderBtwExportOutcome(false, null, LabelCraftErrorCode.InvalidArgument, "不支持的 BarTender 目标版本。");
            }
            if (command.LoadedTemplate == null)
            {
                return new BarTenderBtwExportOutcome(false, null, LabelCraftErrorCode.TemplateCorrupted, "源模板对象为空，无法生成原生 .btw 文档。");
            }

            return _writer.Build(command.LoadedTemplate, command.TargetVersion, command.FieldValues, diagnosticLog);
        }
    }
}
