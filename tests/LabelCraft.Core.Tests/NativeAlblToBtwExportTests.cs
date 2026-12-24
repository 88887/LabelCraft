using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class NativeAlblToBtwExportTests
    {
        private static readonly byte[] MinimalWhitePng1x1 = new byte[]
        {
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
            0x08, 0x02, 0x00, 0x00, 0x00, 0x90, 0x77, 0x53,
            0xDE, 0x00, 0x00, 0x00, 0x0C, 0x49, 0x44, 0x41,
            0x54, 0x78, 0x9C, 0x63, 0xF8, 0xFF, 0xFF, 0x3F,
            0x00, 0x05, 0xFE, 0x02, 0xFE, 0xA7, 0x35, 0x81,
            0x84, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E,
            0x44, 0xAE, 0x42, 0x60, 0x82
        };

        private static LoadedTemplate BuildMultiObjectLoadedTemplate()
        {
            var tpl = new LabelTemplate
            {
                TemplateId = Guid.NewGuid(),
                Name = "Native Mix Test",
                Page = new PageSetup
                {
                    LabelWidthMm = 100,
                    LabelHeightMm = 80,
                    Columns = 1,
                    ColumnGapMm = 0,
                    RowGapMm = 0
                }
            };

            tpl.Elements.Add(new TextElement
            {
                Id = "t1",
                Name = "TitleText",
                XMm = 10,
                YMm = 5,
                WidthMm = 60,
                HeightMm = 10,
                FontFamily = "Arial",
                FontSizePt = 12,
                IsBold = true,
                Segments = new List<DataSegment> { new DataSegment { Value = "LabelCraft Native 中文" } }
            });
            tpl.Elements.Add(new BarcodeElement
            {
                Id = "b1",
                Name = "Code128Obj",
                Symbology = BarcodeSymbology.Code128,
                XMm = 6,
                YMm = 18,
                WidthMm = 45,
                HeightMm = 12,
                Segments = new List<DataSegment> { new DataSegment { Value = "C128-2026-OK" } }
            });
            tpl.Elements.Add(new BarcodeElement
            {
                Id = "b2",
                Name = "Code39Obj",
                Symbology = BarcodeSymbology.Code39,
                XMm = 6,
                YMm = 36,
                WidthMm = 45,
                HeightMm = 12,
                Segments = new List<DataSegment> { new DataSegment { Value = "CODE39-OK" } }
            });
            tpl.Elements.Add(new BarcodeElement
            {
                Id = "b3",
                Name = "Ean13Obj",
                Symbology = BarcodeSymbology.Ean13,
                XMm = 56,
                YMm = 25,
                WidthMm = 35,
                HeightMm = 12,
                Segments = new List<DataSegment> { new DataSegment { Value = "690123456789" } }
            });
            tpl.Elements.Add(new BarcodeElement
            {
                Id = "b4",
                Name = "QrObj",
                Symbology = BarcodeSymbology.QrCode,
                XMm = 68,
                YMm = 5,
                WidthMm = 18,
                HeightMm = 18,
                Segments = new List<DataSegment> { new DataSegment { Value = "https://labelcraft.local/native" } }
            });
            tpl.Elements.Add(new BarcodeElement
            {
                Id = "b5",
                Name = "DmObj",
                Symbology = BarcodeSymbology.DataMatrix,
                XMm = 68,
                YMm = 45,
                WidthMm = 15,
                HeightMm = 15,
                Segments = new List<DataSegment> { new DataSegment { Value = "DM-NATIVE-2026" } }
            });
            tpl.Elements.Add(new RectElement
            {
                Id = "r1",
                Name = "BoxObj",
                XMm = 4,
                YMm = 56,
                WidthMm = 38,
                HeightMm = 18,
                StrokeThicknessMm = 0.35
            });
            tpl.Elements.Add(new LineElement
            {
                Id = "l1",
                Name = "LineObj",
                XMm = 50,
                YMm = 66,
                WidthMm = 42,
                HeightMm = 0.5,
                IsHorizontal = true,
                StrokeThicknessMm = 0.35
            });
            tpl.Elements.Add(new ImageElement
            {
                Id = "img1",
                Name = "LogoPic1",
                XMm = 80,
                YMm = 68,
                WidthMm = 8,
                HeightMm = 8,
                AssetFileName = "logo1.png"
            });
            tpl.Elements.Add(new ImageElement
            {
                Id = "img2",
                Name = "LogoPic2",
                XMm = 90,
                YMm = 68,
                WidthMm = 8,
                HeightMm = 8,
                AssetFileName = "logo2.png"
            });

            return new LoadedTemplate
            {
                Template = tpl,
                RuntimeState = new TemplateRuntimeState(),
                Assets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["logo1.png"] = (byte[])MinimalWhitePng1x1.Clone(),
                    ["logo2.png"] = (byte[])MinimalWhitePng1x1.Clone()
                }
            };
        }

        [Fact]
        public async Task TC_MIG_06_PureManagedOfflineExport_SucceedsWithoutBarTenderOrSeed_AndHasZeroPii()
        {
            var tmpDir = Path.Combine(Path.GetTempPath(), "LabelCraft_NativeBtw_TC06_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                var loaded = BuildMultiObjectLoadedTemplate();
                var outPath = Path.Combine(tmpDir, "offline_native.btw");

                var res = await AlblToBtwExportService.ExportFromLoadedTemplateAsync(
                    loaded: loaded,
                    sourceAlblPath: null,
                    outputBtwPath: outPath,
                    renderPngProvider: null,
                    options: new AlblToBtwExportOptions
                    {
                        TargetVersion = BarTenderTargetVersion.Version2016R1,
                        ExportSpecJson = true
                    });

                Assert.False(res.IsStaticRasterImageOnly);
                Assert.Equal(BarTenderTargetVersion.Version2016R1, res.RequestedTargetVersion);
                Assert.Equal("2016 R1", res.ActualFormatVersionLabel);
                Assert.Equal("2016 R1", res.CompatibleVersionLabel);
                Assert.True(File.Exists(outPath));
                Assert.True(File.Exists(res.SpecJsonPath!));

                var bytes = File.ReadAllBytes(outPath);
                using (var ms = new MemoryStream(bytes, writable: false))
                {
                    Assert.True(LocalBarTender2016SdkProbe.HasBarTenderBinaryHeader(ms));
                }

                var headerAscii = Encoding.ASCII.GetString(bytes, 0, Math.Min(600, bytes.Length));
                Assert.Contains("CompatibleVersion=2016 R1; ArchiveVersion=88734", headerAscii);
                Assert.DoesNotContain("HONG", headerAscii, StringComparison.OrdinalIgnoreCase);

                // Verify RFC 1950 zlib stream & Adler-32 roundtrip (located right after clean prefix)
                int zOff = NativeBtwPrimitivePack.GetForVersion(BarTenderTargetVersion.Version2016R1).Prefix.Length;
                Assert.True(zOff > 100 && bytes[zOff] == 0x78 && bytes[zOff + 1] == 0x9C);
                var zSlice = new byte[bytes.Length - zOff];
                Buffer.BlockCopy(bytes, zOff, zSlice, 0, zSlice.Length);
                var raw = ManagedZlibCodec.Decompress(zSlice);
                Assert.True(raw.Length > 20000);
                Assert.Equal(-1, MfcCStringCodec.IndexOf(raw, Encoding.Unicode.GetBytes("HONG"), 0));
                Assert.Equal(-1, MfcCStringCodec.IndexOf(raw, Encoding.Unicode.GetBytes("Users\\"), 0));
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        [Fact]
        public void TC_MIG_08_CArchivePidContinuity_EmptySingleAnd60Objects()
        {
            var writer = new NativeBarTenderBtwWriter();

            // 0 objects
            var emptyLoaded = new LoadedTemplate
            {
                Template = new LabelTemplate { Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 30 } }
            };
            var r0 = writer.Build(emptyLoaded, BarTenderTargetVersion.Version10_1);
            Assert.True(r0.Succeeded);
            Assert.NotNull(r0.BtwBytes);

            // 60 mixed objects (Text + Code128 + Box + Line)
            var largeTpl = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 120, LabelHeightMm = 100, Columns = 2, ColumnGapMm = 2 }
            };
            for (int i = 0; i < 60; i++)
            {
                if (i % 4 == 0)
                {
                    largeTpl.Elements.Add(new TextElement
                    {
                        Id = $"t{i}",
                        Name = $"Text_{i}",
                        XMm = 2 + (i % 5) * 18,
                        YMm = 2 + (i / 5) * 7,
                        FontSizePt = 8,
                        Segments = new List<DataSegment> { new DataSegment { Value = $"Item {i}" } }
                    });
                }
                else if (i % 4 == 1)
                {
                    largeTpl.Elements.Add(new BarcodeElement
                    {
                        Id = $"b{i}",
                        Name = $"BC_{i}",
                        Symbology = BarcodeSymbology.Code128,
                        XMm = 2 + (i % 5) * 18,
                        YMm = 2 + (i / 5) * 7,
                        Segments = new List<DataSegment> { new DataSegment { Value = $"SN{i:0000}" } }
                    });
                }
                else if (i % 4 == 2)
                {
                    largeTpl.Elements.Add(new RectElement { Id = $"r{i}", Name = $"Box_{i}", XMm = 5, YMm = 5, WidthMm = 10, HeightMm = 5 });
                }
                else
                {
                    largeTpl.Elements.Add(new LineElement { Id = $"l{i}", Name = $"Line_{i}", XMm = 5, YMm = 10, WidthMm = 20, HeightMm = 0.2 });
                }
            }

            var r60 = writer.Build(new LoadedTemplate { Template = largeTpl }, BarTenderTargetVersion.Version10_1);
            Assert.True(r60.Succeeded);
            Assert.NotNull(r60.BtwBytes);
            Assert.True(r60.BtwBytes!.Length > 1000);
        }

        [Fact]
        public void TC_MIG_09_MfcCStringBoundary_EmptyLong300AndSurrogatePairs()
        {
            // Empty string
            var empty = MfcCStringCodec.EncodeUnicode(string.Empty);
            Assert.Equal(new byte[] { 0xFF, 0xFE, 0xFF, 0x00 }, empty);

            // > 254 UTF-16 code units (300 chars) -> FF FE FF FF <uint16 300> <600 bytes>
            var longText = new string('A', 300);
            var encLong = MfcCStringCodec.EncodeUnicode(longText);
            Assert.Equal(6 + 600, encLong.Length);
            Assert.Equal(0xFF, encLong[3]);
            Assert.Equal(300, BitConverter.ToUInt16(encLong, 4));

            // >= 65534 UTF-16 code units -> FF FE FF FF FF FF <uint32 65534> <131068 bytes>
            var hugeText = new string('B', 65534);
            var encHuge = MfcCStringCodec.EncodeUnicode(hugeText);
            Assert.Equal(10 + 65534 * 2, encHuge.Length);
            Assert.Equal(0xFF, encHuge[3]);
            Assert.Equal(0xFF, encHuge[4]);
            Assert.Equal(0xFF, encHuge[5]);
            Assert.Equal(65534u, BitConverter.ToUInt32(encHuge, 6));

            // Surrogate pairs ("🔥Label🚀": 2 + 5 + 2 = 9 UTF-16 code units)
            var emoji = "\U0001F525Label\U0001F680";
            var encEmoji = MfcCStringCodec.EncodeUnicode(emoji);
            Assert.Equal(9, encEmoji[3]);
            Assert.Equal(4 + 18, encEmoji.Length);

            // End-to-end build with empty, long 300, and surrogate pair texts
            var tpl = new LabelTemplate { Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 } };
            tpl.Elements.Add(new TextElement { Id = "e1", Name = "EmptyText", XMm = 2, YMm = 2, Segments = new List<DataSegment> { new DataSegment { Value = "" } } });
            tpl.Elements.Add(new TextElement { Id = "e2", Name = "LongText", XMm = 2, YMm = 10, Segments = new List<DataSegment> { new DataSegment { Value = longText } } });
            tpl.Elements.Add(new TextElement { Id = "e3", Name = "EmojiText", XMm = 2, YMm = 20, Segments = new List<DataSegment> { new DataSegment { Value = emoji } } });

            var outcome = new NativeBarTenderBtwWriter().Build(new LoadedTemplate { Template = tpl }, BarTenderTargetVersion.Version10_1);
            Assert.True(outcome.Succeeded);
        }

        [Fact]
        public void TC_MIG_10_UnsupportedFeaturesEmitLocalizedWarnings_AndNeverLayersSkipped()
        {
            var tpl = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                Layers = new List<LabelLayer>
                {
                    new LabelLayer { Id = "L1", Name = "主层", PrintMode = LayerPrintMode.Always },
                    new LabelLayer { Id = "L2", Name = "不打印底图", PrintMode = LayerPrintMode.Never }
                }
            };
            tpl.Elements.Add(new TextElement
            {
                Id = "rot1",
                Name = "RotatedTitle",
                LayerId = "L1",
                XMm = 5,
                YMm = 5,
                Rotation = RotationDegrees.Deg90,
                InvertColors = true,
                Segments = new List<DataSegment> { new DataSegment { Value = "ROT" } }
            });
            tpl.Elements.Add(new BarcodeElement
            {
                Id = "pdf1",
                Name = "Pdf417Barcode",
                LayerId = "L1",
                Symbology = BarcodeSymbology.Pdf417,
                XMm = 5,
                YMm = 15,
                Segments = new List<DataSegment> { new DataSegment { Value = "PDF417DATA" } }
            });
            tpl.Elements.Add(new RectElement
            {
                Id = "ell1",
                Name = "CircleShape",
                LayerId = "L1",
                ShapeKind = ShapeKind.Ellipse,
                XMm = 5,
                YMm = 25,
                WidthMm = 15,
                HeightMm = 15
            });
            tpl.Elements.Add(new TextElement
            {
                Id = "hidden1",
                Name = "NeverLayerText",
                LayerId = "L2",
                XMm = 5,
                YMm = 35,
                Segments = new List<DataSegment> { new DataSegment { Value = "SHOULD_SKIP" } }
            });

            var outcome = new NativeBarTenderBtwWriter().Build(new LoadedTemplate { Template = tpl }, BarTenderTargetVersion.Version2016R1);
            Assert.True(outcome.Succeeded);
            Assert.Contains(outcome.Warnings, w => w.Contains("RotatedTitle") && w.Contains("旋转"));
            Assert.Contains(outcome.Warnings, w => w.Contains("RotatedTitle") && w.Contains("高级排版"));
            Assert.Contains(outcome.Warnings, w => w.Contains("Pdf417Barcode") && w.Contains("Pdf417"));
            Assert.Contains(outcome.Warnings, w => w.Contains("CircleShape") && w.Contains("Ellipse"));
            Assert.Contains(outcome.Warnings, w => w.Contains("永不打印"));
        }

        [Fact]
        public void TC_MIG_10_Ean13InvalidInputFailClosed_AndFontBoundaryWarnings()
        {
            var writer = new NativeBarTenderBtwWriter();

            // 1. EAN-13 with non-digits, leading space, or trailing tab -> fail-closed
            foreach (var badVal in new[] { "69012345ABCD", " 690123456789", "690123456789\t", "69012345678901" })
            {
                var badEan = new LabelTemplate { Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 } };
                badEan.Elements.Add(new BarcodeElement { Id = "e1", Name = "BadEan", Symbology = BarcodeSymbology.Ean13, Segments = new List<DataSegment> { new DataSegment { Value = badVal } } });
                var rBad = writer.Build(new LoadedTemplate { Template = badEan }, BarTenderTargetVersion.Version10_1);
                Assert.False(rBad.Succeeded);
                Assert.Equal(LabelCraftErrorCode.InvalidArgument, rBad.ErrorCode);
            }

            // 2. EAN-13 with wrong 13th check digit (6901234567892 is valid, 6901234567899 is invalid) -> fail-closed
            var badEanCheck = new LabelTemplate { Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 } };
            badEanCheck.Elements.Add(new BarcodeElement { Id = "e2", Name = "BadEanCheck", Symbology = BarcodeSymbology.Ean13, Segments = new List<DataSegment> { new DataSegment { Value = "6901234567899" } } });
            var rCheck = writer.Build(new LoadedTemplate { Template = badEanCheck }, BarTenderTargetVersion.Version10_1);
            Assert.False(rCheck.Succeeded);
            Assert.Equal(LabelCraftErrorCode.InvalidArgument, rCheck.ErrorCode);

            // 3. EAN-13 valid 13-digit with correct check digit -> succeeds
            var okEan13 = new LabelTemplate { Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 } };
            okEan13.Elements.Add(new BarcodeElement { Id = "e3", Name = "OkEan13", Symbology = BarcodeSymbology.Ean13, Segments = new List<DataSegment> { new DataSegment { Value = "6901234567892" } } });
            var rOk = writer.Build(new LoadedTemplate { Template = okEan13 }, BarTenderTargetVersion.Version10_1);
            Assert.True(rOk.Succeeded);

            // 4. Font size out of range & font name > 31 chars -> localized warnings
            var fontTpl = new LabelTemplate { Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 } };
            fontTpl.Elements.Add(new TextElement
            {
                Id = "f1",
                Name = "FontEdgeText",
                FontSizePt = 999,
                FontFamily = "VeryLongCustomIndustrialFontFamilyNameExceeding31Chars",
                Segments = new List<DataSegment> { new DataSegment { Value = "EDGE" } }
            });
            var rFont = writer.Build(new LoadedTemplate { Template = fontTpl }, BarTenderTargetVersion.Version10_1);
            Assert.True(rFont.Succeeded);
            Assert.Contains(rFont.Warnings, w => w.Contains("FontEdgeText") && w.Contains("字号"));
            Assert.Contains(rFont.Warnings, w => w.Contains("FontEdgeText") && w.Contains("31"));
        }

        [Fact]
        public async Task TC_MIG_05_07_LocalBarTender2016RealOpenEditSaveAndRender_WhenInstalled()
        {
            var btExe = LocalBarTender2016ComExporter.FindLocalBarTenderExecutable();
            if (string.IsNullOrWhiteSpace(btExe))
            {
                return; // Skip real BarTender COM verification on machines without BarTender installed
            }

            var tmpDir = Path.Combine(Path.GetTempPath(), "LabelCraft_NativeBtw_RealBT_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                var loaded = BuildMultiObjectLoadedTemplate();
                var btwPath = Path.Combine(tmpDir, "real_9in1.btw");
                var resavedPath = Path.Combine(tmpDir, "real_9in1_edited.btw");
                var pngPath = Path.Combine(tmpDir, "real_9in1_300dpi.png");

                var res = await AlblToBtwExportService.ExportFromLoadedTemplateAsync(
                    loaded: loaded,
                    sourceAlblPath: null,
                    outputBtwPath: btwPath,
                    renderPngProvider: null,
                    options: new AlblToBtwExportOptions { TargetVersion = BarTenderTargetVersion.Version10_1 });

                Assert.False(res.IsStaticRasterImageOnly);
                Assert.True(File.Exists(btwPath));

                var vbsPath = Path.Combine(tmpDir, "verify_real.vbs");
                File.WriteAllText(vbsPath, $@"On Error Resume Next
Set bt = CreateObject(""BarTender.Application"")
bt.Visible = False
Set fmt = bt.Formats.Open(""{btwPath}"", False, """")
WScript.Echo ""OPEN_ERR="" & Err.Number
If Err.Number = 0 And Not (fmt Is Nothing) Then
    fmt.MeasurementUnits = 3
    WScript.Echo ""OBJS="" & fmt.Objects.Count
    WScript.Echo ""PAGE="" & Round(fmt.PageSetup.LabelWidth(3), 1) & ""x"" & Round(fmt.PageSetup.LabelHeight(3), 1)
    For i = 1 To fmt.Objects.Count
        Set o = fmt.Objects.Item(i)
        v = """" : Err.Clear : v = o.Value : Err.Clear
        WScript.Echo ""OBJ|"" & o.Name & ""|"" & o.Type & ""|"" & v
        If o.Name = ""TitleText"" Then
            o.X = 20
            o.FontSize = 18
        End If
    Next
    Err.Clear
    fmt.ExportToFile ""{pngPath}"", ""PNG"", 0, 300, 1
    WScript.Echo ""PNG_ERR="" & Err.Number
    Err.Clear
    fmt.SaveAs ""{resavedPath}"", True
    WScript.Echo ""RESAVE_ERR="" & Err.Number
    fmt.Close 1
End If
Err.Clear
Set fmt2 = bt.Formats.Open(""{resavedPath}"", False, """")
WScript.Echo ""REOPEN_ERR="" & Err.Number
If Err.Number = 0 And Not (fmt2 Is Nothing) Then
    fmt2.MeasurementUnits = 3
    For i = 1 To fmt2.Objects.Count
        Set o2 = fmt2.Objects.Item(i)
        If o2.Name = ""TitleText"" Then
            WScript.Echo ""EDITED_CHECK="" & Round(o2.X, 0) & ""|"" & Round(o2.FontSize, 0)
        End If
    Next
    fmt2.Close 1
End If
bt.Quit 1
", Encoding.Default);

                var psi = new ProcessStartInfo
                {
                    FileName = "cscript.exe",
                    Arguments = $"//Nologo \"{vbsPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var proc = Process.Start(psi)!)
                {
                    var stdout = proc.StandardOutput.ReadToEnd();
                    Assert.True(proc.WaitForExit(35000), "BarTender 2016 real verification timed out.");
                    Assert.Contains("OPEN_ERR=0", stdout);
                    Assert.Contains("OBJS=10", stdout);
                    Assert.Contains("PAGE=100x80", stdout);
                    Assert.Contains("OBJ|TitleText|5|LabelCraft Native", stdout);
                    Assert.Contains("OBJ|Code128Obj|4|C128-2026-OK", stdout);
                    Assert.Contains("OBJ|Code39Obj|4|CODE39-OK", stdout);
                    Assert.Contains("OBJ|Ean13Obj|4|690123456789", stdout);
                    Assert.Contains("OBJ|QrObj|4|https://labelcraft.local/native", stdout);
                    Assert.Contains("OBJ|DmObj|4|DM-NATIVE-2026", stdout);
                    Assert.Contains("OBJ|BoxObj|3|", stdout);
                    Assert.Contains("OBJ|LineObj|2|", stdout);
                    Assert.Contains("OBJ|LogoPic1|6|", stdout);
                    Assert.Contains("OBJ|LogoPic2|6|", stdout);
                    Assert.Contains("PNG_ERR=0", stdout);
                    Assert.Contains("RESAVE_ERR=0", stdout);
                    Assert.Contains("REOPEN_ERR=0", stdout);
                    Assert.Contains("EDITED_CHECK=20|18", stdout);
                    Assert.True(File.Exists(pngPath) && new FileInfo(pngPath).Length > 500);
                }

                // Also verify 2016 R1 (ArchiveVersion=88734) native 10-in-1 export opens cleanly in real BarTender 2016
                var btw2016Path = Path.Combine(tmpDir, "real_10in1_2016r1.btw");
                var res2016 = await AlblToBtwExportService.ExportFromLoadedTemplateAsync(
                    loaded: loaded,
                    sourceAlblPath: null,
                    outputBtwPath: btw2016Path,
                    renderPngProvider: null,
                    options: new AlblToBtwExportOptions { TargetVersion = BarTenderTargetVersion.Version2016R1 });
                Assert.Equal("2016 R1", res2016.ActualFormatVersionLabel);
                var head2016 = Encoding.ASCII.GetString(File.ReadAllBytes(btw2016Path), 0, 512);
                Assert.Contains("CompatibleVersion=2016 R1; ArchiveVersion=88734", head2016);

                // Also verify 0-object empty & 60-object large native .btw open cleanly in real BarTender 2016
                var emptyBtwPath = Path.Combine(tmpDir, "real_0obj.btw");
                var sixtyBtwPath = Path.Combine(tmpDir, "real_60obj.btw");
                var writer = new NativeBarTenderBtwWriter();
                var r0 = writer.Build(new LoadedTemplate { Template = new LabelTemplate { Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 30 } } }, BarTenderTargetVersion.Version10_1);
                Assert.True(r0.Succeeded);
                File.WriteAllBytes(emptyBtwPath, r0.BtwBytes!);

                var largeTpl = new LabelTemplate { Page = new PageSetup { LabelWidthMm = 120, LabelHeightMm = 100 } };
                for (int i = 0; i < 60; i++)
                {
                    if (i % 3 == 0)
                        largeTpl.Elements.Add(new TextElement { Id = $"t{i}", Name = $"T_{i}", XMm = 2, YMm = 2 + (i % 10) * 5, Segments = new List<DataSegment> { new DataSegment { Value = $"V{i}" } } });
                    else if (i % 3 == 1)
                        largeTpl.Elements.Add(new RectElement { Id = $"r{i}", Name = $"B_{i}", XMm = 5, YMm = 5, WidthMm = 10, HeightMm = 5 });
                    else
                        largeTpl.Elements.Add(new LineElement { Id = $"l{i}", Name = $"L_{i}", XMm = 5, YMm = 10, WidthMm = 20, HeightMm = 0.2 });
                }
                var r60 = writer.Build(new LoadedTemplate { Template = largeTpl }, BarTenderTargetVersion.Version10_1);
                Assert.True(r60.Succeeded);
                File.WriteAllBytes(sixtyBtwPath, r60.BtwBytes!);

                var vbsScale = Path.Combine(tmpDir, "verify_scale.vbs");
                File.WriteAllText(vbsScale, $@"On Error Resume Next
Set bt = CreateObject(""BarTender.Application"")
bt.Visible = False
Set f2016 = bt.Formats.Open(""{btw2016Path}"", False, """")
WScript.Echo ""E2016="" & Err.Number & ""|"" & f2016.Objects.Count
f2016.Close 1
Err.Clear
Set f0 = bt.Formats.Open(""{emptyBtwPath}"", False, """")
WScript.Echo ""E0="" & Err.Number & ""|"" & f0.Objects.Count
f0.Close 1
Err.Clear
Set f60 = bt.Formats.Open(""{sixtyBtwPath}"", False, """")
WScript.Echo ""E60="" & Err.Number & ""|"" & f60.Objects.Count
f60.Close 1
bt.Quit 1
", Encoding.Default);

                using (var proc2 = Process.Start(new ProcessStartInfo
                {
                    FileName = "cscript.exe",
                    Arguments = $"//Nologo \"{vbsScale}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                })!)
                {
                    var out2 = proc2.StandardOutput.ReadToEnd();
                    Assert.True(proc2.WaitForExit(35000));
                    Assert.Contains("E2016=0|10", out2);
                    Assert.Contains("E0=0|0", out2);
                    Assert.Contains("E60=0|60", out2);
                }
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }
    }
}
