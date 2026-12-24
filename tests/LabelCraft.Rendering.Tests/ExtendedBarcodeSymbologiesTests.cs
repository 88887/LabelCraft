using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Editing;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Barcodes;
using SkiaSharp;
using Xunit;
using ZXing;
using ZXing.Common;

namespace LabelCraft.Rendering.Tests
{
    public sealed class ExtendedBarcodeSymbologiesTests
    {
        private static string Decode1BppBitmap(SKBitmap bitmap, BarcodeFormat? expectedFormat = null)
        {
            using var rgba = new SKBitmap(bitmap.Width, bitmap.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(rgba))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(bitmap, 0, 0);
            }

            var lum = new RGBLuminanceSource(rgba.Bytes, rgba.Width, rgba.Height, RGBLuminanceSource.BitmapFormat.RGBA32);
            var binary = new BinaryBitmap(new HybridBinarizer(lum));
            var hints = new Dictionary<DecodeHintType, object>
            {
                [DecodeHintType.TRY_HARDER] = true,
                [DecodeHintType.ASSUME_MSI_CHECK_DIGIT] = false
            };
            if (expectedFormat.HasValue)
            {
                hints[DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat> { expectedFormat.Value };
            }

            var result = new MultiFormatReader().decode(binary, hints);
            Assert.NotNull(result);
            return result!.Text;
        }

        [Theory]
        [InlineData(BarcodeSymbology.Gs1QrCode, "(01)09501101530003", BarcodeFormat.QR_CODE, "0109501101530003")]
        [InlineData(BarcodeSymbology.Aztec, "AZTEC-LABELCRAFT-2026", BarcodeFormat.AZTEC, "AZTEC-LABELCRAFT-2026")]
        [InlineData(BarcodeSymbology.Interleaved2Of5, "12345678", BarcodeFormat.ITF, "12345678")]
        [InlineData(BarcodeSymbology.Code93, "CODE93-TEST", BarcodeFormat.CODE_93, "CODE93-TEST")]
        [InlineData(BarcodeSymbology.Codabar, "123456", BarcodeFormat.CODABAR, "123456")]
        [InlineData(BarcodeSymbology.Msi, "12345678", BarcodeFormat.MSI, "12345678")]
        public void TC_BC_21_SixDecodableExtendedSymbologies_EncodeRender1BppAndDecodeRoundTrip(
            BarcodeSymbology symbology,
            string rawData,
            BarcodeFormat zxingFormat,
            string expectedDecodedSubstring)
        {
            var encoder = new ZXingBarcodeEncoder();
            var is2D = BarcodeElement.Is2DSymbology(symbology);
            var bc = BarcodeElement.CreateNew(symbology);
            bc.Id = "bc_test";
            bc.XMm = is2D ? 10 : 5;
            bc.YMm = is2D ? 6 : 5;
            bc.WidthMm = is2D ? 28 : 70;
            bc.HeightMm = is2D ? 28 : 16;
            bc.XDimensionMm = is2D ? 0.50 : 0.35;
            bc.ShowHumanReadableText = false;
            bc.Segments = new List<DataSegment> { DataSegment.Fixed(rawData) };

            var encoded = encoder.Encode(bc, rawData);
            Assert.Equal(symbology, encoded.Symbology);
            Assert.Equal(is2D, encoded.Is2D);
            Assert.True(encoded.ModulesWidth > 0);
            Assert.True(encoded.ModulesHeight > 0);

            var tpl = new LabelTemplate
            {
                Name = $"T227_{symbology}",
                Page = new PageSetup { LabelWidthMm = is2D ? 48 : 90, LabelHeightMm = 40, Columns = 1 },
                Elements = new List<LabelElement> { bc }
            };

            var renderer = new SkiaLabelRenderer();
            var labelData = new ExpandedLabelData
            {
                ElementValues = new Dictionary<string, string> { [bc.Id] = rawData },
                ElementSegmentValues = new Dictionary<string, IReadOnlyList<string>> { [bc.Id] = new[] { rawData } }
            };

            using var bmp = renderer.RenderLabel(tpl, labelData, null, new RenderOptions { Dpi = 300 });
            Assert.NotNull(bmp);

            var decoded = Decode1BppBitmap(bmp, zxingFormat);
            Assert.Contains(expectedDecodedSubstring, decoded, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void TC_BC_21_Plessey_EncodeRender1BppAndDecodeRoundTrip()
        {
            // ZXing.Net 0.16.9 provides PlesseyWriter without a PlesseyReader.
            // Decode the rendered 1bpp scanline directly per UK Plessey specification (start 1101,
            // LSB-first 4-bit hex nibbles, 8-bit CRC polynomial 0x1E9, termination bar).
            var encoder = new ZXingBarcodeEncoder();
            var bc = BarcodeElement.CreateNew(BarcodeSymbology.Plessey);
            bc.Id = "bc_plessey";
            bc.XMm = 4;
            bc.YMm = 5;
            bc.WidthMm = 80;
            bc.HeightMm = 14;
            bc.XDimensionMm = 0.25;
            bc.ShowHumanReadableText = false;
            bc.Segments = new List<DataSegment> { DataSegment.Fixed("1234ab") };

            var encoded = encoder.Encode(bc, "1234ab");
            Assert.Equal(BarcodeSymbology.Plessey, encoded.Symbology);
            Assert.False(encoded.Is2D);
            Assert.Equal("1234AB", encoded.EncodedPayload);
            Assert.Equal("1234AB", encoded.DisplayHriText);
            Assert.InRange(encoded.ModulesWidth, 150, 260); // normalized 1X width (~205 modules, not raw 1225)

            var tpl = new LabelTemplate
            {
                Name = "T227_Plessey",
                Page = new PageSetup { LabelWidthMm = 90, LabelHeightMm = 30, Columns = 1 },
                Elements = new List<LabelElement> { bc }
            };
            var labelData = new ExpandedLabelData
            {
                ElementValues = new Dictionary<string, string> { [bc.Id] = "1234ab" },
                ElementSegmentValues = new Dictionary<string, IReadOnlyList<string>> { [bc.Id] = new[] { "1234ab" } }
            };

            using var bmp = new SkiaLabelRenderer().RenderLabel(tpl, labelData, null, new RenderOptions { Dpi = 300 });
            Assert.NotNull(bmp);

            var decoded = DecodePlesseyFrom1BppBitmap(bmp);
            Assert.Equal("1234AB", decoded);
        }

        private static string DecodePlesseyFrom1BppBitmap(SKBitmap bmp)
        {
            var midY = bmp.Height / 2;
            var runs = new List<(bool isBar, int width)>();
            bool? current = null;
            var runLen = 0;

            for (var x = 0; x < bmp.Width; x++)
            {
                var c = bmp.GetPixel(x, midY);
                Assert.True((c.Red == 0 && c.Green == 0 && c.Blue == 0) || (c.Red == 255 && c.Green == 255 && c.Blue == 255),
                    "Expected strict 1bpp monochrome pixels with zero antialiasing.");
                var isBar = c.Red == 0;
                if (current == null)
                {
                    current = isBar;
                    runLen = 1;
                }
                else if (current.Value == isBar)
                {
                    runLen++;
                }
                else
                {
                    runs.Add((current.Value, runLen));
                    current = isBar;
                    runLen = 1;
                }
            }
            if (current != null && runLen > 0)
            {
                runs.Add((current.Value, runLen));
            }

            // Trim leading/trailing quiet zones
            if (runs.Count > 0 && !runs[0].isBar) runs.RemoveAt(0);
            if (runs.Count > 0 && !runs[runs.Count - 1].isBar) runs.RemoveAt(runs.Count - 1);

            // Parse alternating (bar, space) pairs until the termination bar (wide bar >= 4X).
            // In UK Plessey: bit '0' = narrow bar < space; bit '1' = wide bar > space.
            var bits = new List<int>();
            var minBar = runs.Where(r => r.isBar).Min(r => r.width);
            for (var i = 0; i + 1 < runs.Count; i += 2)
            {
                var barW = runs[i].width;
                var spcW = runs[i + 1].width;
                if (barW >= minBar * 4)
                {
                    // Termination bar reached
                    break;
                }
                bits.Add(barW > spcW ? 1 : 0);
            }

            // Start pattern must be 1,1,0,1
            Assert.True(bits.Count >= 4 + 4 + 8, $"Unexpectedly short Plessey bitstream ({bits.Count} bits).");
            Assert.Equal(new[] { 1, 1, 0, 1 }, bits.Take(4).ToArray());

            var payloadAndCrc = bits.Skip(4).ToArray();
            Assert.True(payloadAndCrc.Length % 4 == 0, "Plessey payload+CRC bit count must be multiple of 4.");

            // Verify 8-bit CRC with standard Plessey generator polynomial (1,1,1,1,0,1,0,0,1)
            int[] poly = { 1, 1, 1, 1, 0, 1, 0, 0, 1 };
            var crcBuf = (int[])payloadAndCrc.Clone();
            for (var i = 0; i <= crcBuf.Length - poly.Length; i++)
            {
                if (crcBuf[i] == 1)
                {
                    for (var j = 0; j < poly.Length; j++)
                    {
                        crcBuf[i + j] ^= poly[j];
                    }
                }
            }
            Assert.All(crcBuf.Skip(crcBuf.Length - 8), b => Assert.Equal(0, b));

            // Decode 4-bit LSB-first hex digits (excluding trailing 8-bit CRC)
            const string hex = "0123456789ABCDEF";
            var dataBitCount = payloadAndCrc.Length - 8;
            var chars = new char[dataBitCount / 4];
            for (var i = 0; i < chars.Length; i++)
            {
                var nibble = payloadAndCrc[i * 4]
                           | (payloadAndCrc[i * 4 + 1] << 1)
                           | (payloadAndCrc[i * 4 + 2] << 2)
                           | (payloadAndCrc[i * 4 + 3] << 3);
                chars[i] = hex[nibble];
            }

            return new string(chars);
        }

        [Theory]
        [InlineData(BarcodeSymbology.Interleaved2Of5, "12345")] // odd length without check digit
        [InlineData(BarcodeSymbology.Interleaved2Of5, "12AB")] // non-digit
        [InlineData(BarcodeSymbology.Code93, "lower-case")] // lowercase invalid in standard Code93
        [InlineData(BarcodeSymbology.Codabar, "123XYZ")] // invalid chars
        [InlineData(BarcodeSymbology.Msi, "123A5")] // non-digit
        [InlineData(BarcodeSymbology.Plessey, "123G")] // non-hex
        public void TC_BC_21_InvalidData_ThrowsBarcodeDataInvalid(BarcodeSymbology symbology, string invalidData)
        {
            var encoder = new ZXingBarcodeEncoder();
            var bc = BarcodeElement.CreateNew(symbology);
            var ex = Assert.Throws<LabelCraftException>(() => encoder.Encode(bc, invalidData));
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid, ex.ErrorCode);
        }

        [Fact]
        public void TC_BC_22_SpecificOptionsAndHri_WorkAndValidateBoundaries()
        {
            var encoder = new ZXingBarcodeEncoder();

            // 1. GS1 QR Code: GS1_FORMAT differs from plain QR, HRI formats parentheses,
            //    and rendered 1bpp bitmap decodes with GS1 symbology identifier (]Q3) + variable-length AI separator (GS \u001D)
            var gs1Qr = BarcodeElement.CreateNew(BarcodeSymbology.Gs1QrCode);
            gs1Qr.Id = "bc_gs1qr_sem";
            gs1Qr.XMm = 8;
            gs1Qr.YMm = 6;
            gs1Qr.WidthMm = 28;
            gs1Qr.HeightMm = 28;
            gs1Qr.XDimensionMm = 0.50;
            gs1Qr.ShowHumanReadableText = false;
            gs1Qr.HriGs1Parentheses = true;
            var gs1MultiAi = "(01)09501101530003(10)LOT123\u001D(21)SN99";
            gs1Qr.Segments = new List<DataSegment> { DataSegment.Fixed(gs1MultiAi) };
            var encGs1Qr = encoder.Encode(gs1Qr, gs1MultiAi);
            var plainQr = BarcodeElement.CreateNew(BarcodeSymbology.QrCode);
            var encPlainQr = encoder.Encode(plainQr, encGs1Qr.EncodedPayload);
            Assert.NotEqual(encPlainQr.Matrix.ToString(), encGs1Qr.Matrix.ToString());
            Assert.Equal("(01)09501101530003(10)LOT123(21)SN99", encGs1Qr.DisplayHriText);
            Assert.Contains("\u001D", encGs1Qr.EncodedPayload);

            var gs1Tpl = new LabelTemplate
            {
                Name = "T227_GS1QR_Semantic",
                Page = new PageSetup { LabelWidthMm = 48, LabelHeightMm = 40, Columns = 1 },
                Elements = new List<LabelElement> { gs1Qr }
            };
            var gs1LabelData = new ExpandedLabelData
            {
                ElementValues = new Dictionary<string, string> { [gs1Qr.Id] = gs1MultiAi },
                ElementSegmentValues = new Dictionary<string, IReadOnlyList<string>> { [gs1Qr.Id] = new[] { gs1MultiAi } }
            };
            using (var gs1Bmp = new SkiaLabelRenderer().RenderLabel(gs1Tpl, gs1LabelData, null, new RenderOptions { Dpi = 300 }))
            using (var rgba = new SKBitmap(gs1Bmp.Width, gs1Bmp.Height, SKColorType.Rgba8888, SKAlphaType.Premul))
            {
                using (var canvas = new SKCanvas(rgba))
                {
                    canvas.Clear(SKColors.White);
                    canvas.DrawBitmap(gs1Bmp, 0, 0);
                }
                var lum = new RGBLuminanceSource(rgba.Bytes, rgba.Width, rgba.Height, RGBLuminanceSource.BitmapFormat.RGBA32);
                var decRes = new MultiFormatReader().decode(
                    new BinaryBitmap(new HybridBinarizer(lum)),
                    new Dictionary<DecodeHintType, object>
                    {
                        [DecodeHintType.TRY_HARDER] = true,
                        [DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat> { BarcodeFormat.QR_CODE }
                    });
                Assert.NotNull(decRes);
                Assert.Contains("010950110153000310LOT123\u001D21SN99", decRes!.Text);
                Assert.True(
                    decRes.ResultMetadata != null &&
                    decRes.ResultMetadata.TryGetValue(ResultMetadataType.SYMBOLOGY_IDENTIFIER, out var symId) &&
                    string.Equals(symId?.ToString(), "]Q3", StringComparison.Ordinal),
                    "Expected decoded GS1 QR Code to carry ISO/IEC 18004 FNC1 First Position identifier ']Q3'.");
            }

            // 2. Aztec: compact layers (-2) & custom EC (40%), invalid layers=0 rejected
            var az = BarcodeElement.CreateNew(BarcodeSymbology.Aztec);
            az.AztecErrorCorrectionPercent = 40;
            az.AztecLayers = -2;
            var encAz = encoder.Encode(az, "HI-AZTEC");
            Assert.True(encAz.Is2D);
            Assert.True(encAz.ModulesWidth > 0);

            az.AztecLayers = 0;
            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => encoder.Encode(az, "HI")).ErrorCode);

            // 3. Interleaved 2-of-5 with Mod 10 check digit & hide check digit
            var itf = BarcodeElement.CreateNew(BarcodeSymbology.Interleaved2Of5);
            itf.ItfIncludeCheckDigit = true;
            itf.WideToNarrowRatio = 2.5;
            var encItf = encoder.Encode(itf, "12345"); // odd -> +1 check digit = 6 digits
            Assert.Equal(6, encItf.EncodedPayload.Length);
            Assert.NotNull(encItf.DualWidthIsWideRuns);
            Assert.Equal(encItf.EncodedPayload, encItf.DisplayHriText);

            itf.HriHideCheckDigit = true;
            var encItfHide = encoder.Encode(itf, "12345");
            Assert.Equal("12345", encItfHide.DisplayHriText);

            Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid,
                Assert.Throws<LabelCraftException>(() => encoder.Encode(itf, "1234")).ErrorCode);

            // 4. Codabar start/stop chars & HriShowStartStop
            var cb = BarcodeElement.CreateNew(BarcodeSymbology.Codabar);
            cb.CodabarStartChar = 'B';
            cb.CodabarStopChar = 'D';
            cb.HriShowStartStop = false;
            var encCb = encoder.Encode(cb, "98765");
            Assert.Equal("B98765D", encCb.EncodedPayload);
            Assert.Equal("98765", encCb.DisplayHriText);

            cb.HriShowStartStop = true;
            var encCbShow = encoder.Encode(cb, "98765");
            Assert.Equal("B98765D", encCbShow.DisplayHriText);
        }

        [Fact]
        public async Task TC_BC_23_SchemaV12OnDemandBump_V1ToV11ZeroDrift_AndV13FailClosed()
        {
            Assert.Equal(12, TemplateManifest.ExtendedBarcodesSchemaVersion);
            Assert.True(TemplateManifest.MaxSupportedSchemaVersion >= 12);

            // Legacy Code 128 template without extended features stays v1
            var legacyTpl = new LabelTemplate
            {
                Name = "Legacy_V1",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30, Columns = 1 },
                Elements = new List<LabelElement>
                {
                    new BarcodeElement
                    {
                        Id = "bc1", XMm = 4, YMm = 4, WidthMm = 40, HeightMm = 12,
                        Symbology = BarcodeSymbology.Code128,
                        Segments = new List<DataSegment> { DataSegment.Fixed("123456") }
                    }
                }
            };
            Assert.Equal(1, TemplateManifest.ComputeRequiredSchemaVersion(legacyTpl));

            // Extended symbology bumps on-demand to v12 and round-trips through .albl
            var v12Tpl = new LabelTemplate
            {
                Name = "Extended_V12",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30, Columns = 1 },
                Elements = new List<LabelElement>
                {
                    new BarcodeElement
                    {
                        Id = "bc_az", XMm = 4, YMm = 4, WidthMm = 18, HeightMm = 18,
                        Symbology = BarcodeSymbology.Aztec,
                        AztecErrorCorrectionPercent = 35,
                        AztecLayers = -2,
                        ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Fixed("AZ-V12") }
                    },
                    new BarcodeElement
                    {
                        Id = "bc_cb", XMm = 26, YMm = 4, WidthMm = 30, HeightMm = 12,
                        Symbology = BarcodeSymbology.Codabar,
                        CodabarStartChar = 'C',
                        CodabarStopChar = 'D',
                        Segments = new List<DataSegment> { DataSegment.Fixed("1234") }
                    }
                }
            };
            Assert.Equal(12, TemplateManifest.ComputeRequiredSchemaVersion(v12Tpl));

            var tmpDir = Path.Combine(Path.GetTempPath(), "LabelCraft_T227_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                var repo = new AlblTemplateRepository();
                var v12Path = Path.Combine(tmpDir, "v12.albl");
                await repo.SaveTemplateAsync(v12Path, new LoadedTemplate { Template = v12Tpl });

                var loaded = await repo.LoadAsync(v12Path);
                Assert.Equal(12, loaded.Manifest.SchemaVersion);
                Assert.Equal(12, loaded.Template.SchemaVersion);
                var reloadedAz = Assert.IsType<BarcodeElement>(loaded.Template.Elements[0]);
                Assert.Equal(BarcodeSymbology.Aztec, reloadedAz.Symbology);
                Assert.Equal(35, reloadedAz.AztecErrorCorrectionPercent);
                Assert.Equal(-2, reloadedAz.AztecLayers);
                var reloadedCb = Assert.IsType<BarcodeElement>(loaded.Template.Elements[1]);
                Assert.Equal('C', reloadedCb.CodabarStartChar);
                Assert.Equal('D', reloadedCb.CodabarStopChar);

                // Future version (> MaxSupportedSchemaVersion) must fail-closed with TemplateVersionUnsupported
                var futureVer = TemplateManifest.MaxSupportedSchemaVersion + 1;
                var futurePath = Path.Combine(tmpDir, $"v{futureVer}.albl");
                File.Copy(v12Path, futurePath, overwrite: true);
                using (var archive = System.IO.Compression.ZipFile.Open(futurePath, System.IO.Compression.ZipArchiveMode.Update))
                {
                    var manifestEntry = archive.GetEntry("manifest.json")!;
                    string content;
                    using (var sr = new StreamReader(manifestEntry.Open()))
                    {
                        content = sr.ReadToEnd().Replace("\"schemaVersion\": 12", $"\"schemaVersion\": {futureVer}");
                    }
                    manifestEntry.Delete();
                    var newEntry = archive.CreateEntry("manifest.json");
                    using var sw = new StreamWriter(newEntry.Open());
                    sw.Write(content);
                }

                var ex = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(futurePath));
                Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, ex.ErrorCode);
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        [Fact]
        public void TC_BC_24_ZplNativeFallbackAnd2DBwrRejected()
        {
            var extended = new[]
            {
                BarcodeSymbology.Gs1QrCode,
                BarcodeSymbology.Aztec,
                BarcodeSymbology.Interleaved2Of5,
                BarcodeSymbology.Code93,
                BarcodeSymbology.Codabar,
                BarcodeSymbology.Msi,
                BarcodeSymbology.Plessey
            };

            foreach (var sym in extended)
            {
                var bc = BarcodeElement.CreateNew(sym);
                bc.PrintMethod = BarcodePrintMethod.Native;
                var canNative = ZplCommandGenerator.CanUseNativeBarcodeCommand(bc, out var reason);
                Assert.False(canNative);
                Assert.False(string.IsNullOrWhiteSpace(reason));
            }

            // 2D extended symbologies (Gs1QrCode / Aztec) must reject non-zero BWR in LabelValidator
            var validator = new LabelValidator();
            foreach (var sym2D in new[] { BarcodeSymbology.Gs1QrCode, BarcodeSymbology.Aztec })
            {
                var tpl = new LabelTemplate
                {
                    Name = "BWR_2D_Reject",
                    Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40, Columns = 1 },
                    Elements = new List<LabelElement>
                    {
                        new BarcodeElement
                        {
                            Id = "bc2d", XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 20,
                            Symbology = sym2D,
                            BarWidthReductionDots = 1,
                            Segments = new List<DataSegment> { DataSegment.Fixed("123456") }
                        }
                    }
                };
                var vr = validator.ValidateBeforeExpand(
                    tpl,
                    new PrinterMediaInfo { PrinterName = "Test", PaperWidthMm = 60, PaperHeightMm = 40 },
                    new Dictionary<string, string>());
                Assert.False(vr.IsValid);
                Assert.Contains(vr.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "bc2d");
            }
        }

        [Fact]
        public void TC_BC_26_SchemaBuilderPatchHelperAndBtwExportCompatibility()
        {
            var schemaJson = LabelSchemaBuilder.BuildCompactAiSchemaJson();
            foreach (var name in new[] { "Gs1QrCode", "Aztec", "Interleaved2Of5", "Code93", "Codabar", "Msi", "Plessey" })
            {
                Assert.Contains(name, schemaJson);
            }

            var tpl = new LabelTemplate
            {
                Name = "Patch_T227",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 40, Columns = 1 },
                Elements = new List<LabelElement>
                {
                    new BarcodeElement
                    {
                        Id = "bc_gs1qr", XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 20,
                        Symbology = BarcodeSymbology.Gs1QrCode,
                        Segments = new List<DataSegment> { DataSegment.Fixed("(01)09501101530003") }
                    },
                    new BarcodeElement
                    {
                        Id = "bc_aztec", XMm = 30, YMm = 4, WidthMm = 20, HeightMm = 20,
                        Symbology = BarcodeSymbology.Aztec,
                        Segments = new List<DataSegment> { DataSegment.Fixed("AZ-01") }
                    }
                }
            };

            var exportRes = new NativeBarTenderBtwWriter().Build(new LoadedTemplate { Template = tpl }, BarTenderTargetVersion.Version2016R1);
            Assert.True(exportRes.Succeeded);
            Assert.NotNull(exportRes.BtwBytes);
            Assert.True(exportRes.BtwBytes!.Length > 0);
            Assert.Contains(exportRes.Warnings, w => w.Contains("GS1 QR Code", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(exportRes.Warnings, w => w.Contains("Aztec", StringComparison.OrdinalIgnoreCase));
        }
    }
}
