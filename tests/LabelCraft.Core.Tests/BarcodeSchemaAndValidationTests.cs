using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class BarcodeSchemaAndValidationTests
    {
        private static PrinterMediaInfo ReadyMedia() => new PrinterMediaInfo
        {
            PrinterName = "Zebra-Test",
            IsAvailable = true,
            DpiX = 203,
            DpiY = 203,
            PaperSizeAvailable = true,
            PaperWidthMm = 80,
            PaperHeightMm = 50
        };

        private static LabelTemplate CreateTemplateWithBarcode(BarcodeElement bc)
        {
            return new LabelTemplate
            {
                Name = "BarcodeTest",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                Elements = new List<LabelElement> { bc }
            };
        }

        [Fact]
        public async Task DefaultBarcode_PreservesSchemaV1_AndExtendedBarcode_BumpsToSchemaV3_RoundTripsAllProperties()
        {
            var repo = new AlblTemplateRepository();
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_BC_Schema_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                // 1. Default BarcodeElement -> schemaVersion == 1
                var v1Path = Path.Combine(dir, "v1.albl");
                var defaultBc = new BarcodeElement
                {
                    Id = "bc1",
                    XMm = 5,
                    YMm = 5,
                    WidthMm = 40,
                    HeightMm = 12,
                    Symbology = BarcodeSymbology.Code128,
                    Segments = new List<DataSegment> { DataSegment.Fixed("12345678") }
                };
                Assert.False(defaultBc.UsesBtBarcodeFeatures);
                var v1Tpl = CreateTemplateWithBarcode(defaultBc);
                Assert.Equal(TemplateManifest.CurrentSchemaVersion, TemplateManifest.ComputeRequiredSchemaVersion(v1Tpl));
                await repo.SaveTemplateAsync(v1Path, new LoadedTemplate { Template = v1Tpl }, ct: TestContext.Current.CancellationToken);
                var reloadedV1 = await repo.LoadAsync(v1Path, TestContext.Current.CancellationToken);
                Assert.Equal(1, reloadedV1.Manifest.SchemaVersion);
                Assert.Equal(1, reloadedV1.Template.SchemaVersion);

                // 2. BarcodeElement with T2.8 features -> schemaVersion == 3 and round-trips cleanly
                var v3Path = Path.Combine(dir, "v3.albl");
                var extBc = new BarcodeElement
                {
                    Id = "bc2",
                    XMm = 10,
                    YMm = 10,
                    WidthMm = 20,
                    HeightMm = 20,
                    Symbology = BarcodeSymbology.QrCode,
                    ShowHumanReadableText = false,
                    XDimensionMm = 0.40,
                    WideToNarrowRatio = 2.5,
                    QrVersion = 5,
                    QrModel = 2,
                    QrMaskPattern = 3,
                    QrStartMode = QrStartMode.Binary,
                    QrErrorCorrection = QrErrorCorrectionLevel.H,
                    TextEncoding = BarcodeTextEncoding.ShiftJis,
                    DataMatrixShape = DataMatrixShapeMode.FixedSize,
                    DataMatrixFixedWidth = 26,
                    DataMatrixFixedHeight = 12,
                    DataMatrixPrefix = DataMatrixPrefixMode.Macro06,
                    Pdf417ErrorCorrectionLevel = 4,
                    Pdf417Columns = 3,
                    Pdf417Rows = 12,
                    Pdf417RowHeightMultiplier = 4,
                    Pdf417Compact = true,
                    Code128CodeSet = Code128CodeSetMode.CodeSetC,
                    Code39FullAscii = true,
                    Code39IncludeCheckDigit = true,
                    Itf14BearerBar = Itf14BearerBarMode.Rectangle,
                    EanUpcExtendGuardBars = true,
                    HriAlignment = BarcodeHriAlignment.Right,
                    HriOffsetXMm = 1.25,
                    HriOffsetYMm = -0.5,
                    HriIsBold = true,
                    HriIsItalic = true,
                    HriHideCheckDigit = true,
                    HriShowStartStop = true,
                    HriGs1Parentheses = true,
                    Segments = new List<DataSegment> { DataSegment.Fixed("TEST") }
                };
                Assert.True(extBc.UsesBtBarcodeFeatures);
                var v3Tpl = CreateTemplateWithBarcode(extBc);
                Assert.Equal(TemplateManifest.Rc3SchemaVersion, TemplateManifest.ComputeRequiredSchemaVersion(v3Tpl));
                await repo.SaveTemplateAsync(v3Path, new LoadedTemplate { Template = v3Tpl }, ct: TestContext.Current.CancellationToken);

                var reloadedV3 = await repo.LoadAsync(v3Path, TestContext.Current.CancellationToken);
                Assert.Equal(3, reloadedV3.Manifest.SchemaVersion);
                Assert.Equal(3, reloadedV3.Template.SchemaVersion);
                var loadedBc = Assert.IsType<BarcodeElement>(reloadedV3.Template.Elements.Single());
                Assert.Equal(0.40, loadedBc.XDimensionMm);
                Assert.Equal(2.5, loadedBc.WideToNarrowRatio);
                Assert.Equal(5, loadedBc.QrVersion);
                Assert.Equal(2, loadedBc.QrModel);
                Assert.Equal(3, loadedBc.QrMaskPattern);
                Assert.Equal(QrStartMode.Binary, loadedBc.QrStartMode);
                Assert.Equal(QrErrorCorrectionLevel.H, loadedBc.QrErrorCorrection);
                Assert.Equal(BarcodeTextEncoding.ShiftJis, loadedBc.TextEncoding);
                Assert.Equal(DataMatrixShapeMode.FixedSize, loadedBc.DataMatrixShape);
                Assert.Equal(26, loadedBc.DataMatrixFixedWidth);
                Assert.Equal(12, loadedBc.DataMatrixFixedHeight);
                Assert.Equal(DataMatrixPrefixMode.Macro06, loadedBc.DataMatrixPrefix);
                Assert.Equal(4, loadedBc.Pdf417ErrorCorrectionLevel);
                Assert.Equal(3, loadedBc.Pdf417Columns);
                Assert.Equal(12, loadedBc.Pdf417Rows);
                Assert.Equal(4, loadedBc.Pdf417RowHeightMultiplier);
                Assert.True(loadedBc.Pdf417Compact);
                Assert.Equal(Code128CodeSetMode.CodeSetC, loadedBc.Code128CodeSet);
                Assert.True(loadedBc.Code39FullAscii);
                Assert.True(loadedBc.Code39IncludeCheckDigit);
                Assert.Equal(Itf14BearerBarMode.Rectangle, loadedBc.Itf14BearerBar);
                Assert.True(loadedBc.EanUpcExtendGuardBars);
                Assert.Equal(BarcodeHriAlignment.Right, loadedBc.HriAlignment);
                Assert.Equal(1.25, loadedBc.HriOffsetXMm);
                Assert.Equal(-0.5, loadedBc.HriOffsetYMm);
                Assert.True(loadedBc.HriIsBold);
                Assert.True(loadedBc.HriIsItalic);
                Assert.True(loadedBc.HriHideCheckDigit);
                Assert.True(loadedBc.HriShowStartStop);
                Assert.True(loadedBc.HriGs1Parentheses);

                // 3. NB3: Default QrModel (2) & Pdf417RowHeightMultiplier (3) omitted from JSON,
                // while explicit invalid values round-trip and are rejected by LabelValidator.
                var jsonOpts = new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                    PropertyNameCaseInsensitive = true
                };
                var defaultJson = System.Text.Json.JsonSerializer.Serialize(defaultBc, jsonOpts);
                Assert.DoesNotContain("\"qrModel\"", defaultJson, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("\"pdf417RowHeightMultiplier\"", defaultJson, StringComparison.OrdinalIgnoreCase);
                var fromDefaultJson = System.Text.Json.JsonSerializer.Deserialize<BarcodeElement>(defaultJson, jsonOpts);
                Assert.NotNull(fromDefaultJson);
                Assert.Equal(2, fromDefaultJson!.QrModel);
                Assert.Equal(3, fromDefaultJson.Pdf417RowHeightMultiplier);

                var badDefaultsBc = new BarcodeElement
                {
                    Id = "bc_bad_def",
                    XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 12,
                    QrModel = 1,
                    Pdf417RowHeightMultiplier = 0,
                    Segments = new List<DataSegment> { DataSegment.Fixed("123456") }
                };
                var badJson = System.Text.Json.JsonSerializer.Serialize(badDefaultsBc, jsonOpts);
                Assert.Contains("\"qrModel\":1", badJson);
                Assert.Contains("\"pdf417RowHeightMultiplier\":0", badJson);
                var fromBadJson = System.Text.Json.JsonSerializer.Deserialize<BarcodeElement>(badJson, jsonOpts);
                Assert.NotNull(fromBadJson);
                Assert.Equal(1, fromBadJson!.QrModel);
                Assert.Equal(0, fromBadJson.Pdf417RowHeightMultiplier);
                var badRes = new LabelValidator().ValidateBeforeExpand(
                    CreateTemplateWithBarcode(fromBadJson), ReadyMedia(), new Dictionary<string, string>());
                Assert.False(badRes.IsValid);
                Assert.Contains(badRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "bc_bad_def");
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Theory]
        [InlineData("XDimZero")]
        [InlineData("XDimNeg")]
        [InlineData("XDimTooLarge")]
        [InlineData("RatioLow")]
        [InlineData("RatioHigh")]
        [InlineData("QrVersionLow")]
        [InlineData("QrVersionHigh")]
        [InlineData("QrModelInvalid")]
        [InlineData("QrMaskInvalid")]
        [InlineData("PdfEcInvalid")]
        [InlineData("PdfColsInvalid")]
        [InlineData("PdfRowsInvalid")]
        [InlineData("PdfRowMultInvalid")]
        [InlineData("DmFixedMissing")]
        [InlineData("HriOffsetNaN")]
        [InlineData("InvalidSymbologyEnum")]
        [InlineData("InvalidRotationEnum")]
        [InlineData("InvalidQrStartModeEnum")]
        [InlineData("InvalidTextEncodingEnum")]
        [InlineData("InvalidItf14BearerEnum")]
        public void LabelValidator_RejectsInvalidBarcodeParameters_WithTemplateCorrupted(string caseName)
        {
            var bc = new BarcodeElement
            {
                Id = "bc_bad",
                XMm = 5,
                YMm = 5,
                WidthMm = 30,
                HeightMm = 12,
                Segments = new List<DataSegment> { DataSegment.Fixed("123456") }
            };

            switch (caseName)
            {
                case "XDimZero": bc.XDimensionMm = 0; break;
                case "XDimNeg": bc.XDimensionMm = -0.3; break;
                case "XDimTooLarge": bc.XDimensionMm = 55; break;
                case "RatioLow": bc.WideToNarrowRatio = 1.9; break;
                case "RatioHigh": bc.WideToNarrowRatio = 3.1; break;
                case "QrVersionLow": bc.QrVersion = 0; break;
                case "QrVersionHigh": bc.QrVersion = 41; break;
                case "QrModelInvalid": bc.QrModel = 1; break;
                case "QrMaskInvalid": bc.QrMaskPattern = 8; break;
                case "PdfEcInvalid": bc.Pdf417ErrorCorrectionLevel = 9; break;
                case "PdfColsInvalid": bc.Pdf417Columns = 31; break;
                case "PdfRowsInvalid": bc.Pdf417Rows = 2; break;
                case "PdfRowMultInvalid": bc.Pdf417RowHeightMultiplier = 11; break;
                case "DmFixedMissing": bc.DataMatrixShape = DataMatrixShapeMode.FixedSize; bc.DataMatrixFixedWidth = 16; bc.DataMatrixFixedHeight = null; break;
                case "HriOffsetNaN": bc.HriOffsetXMm = double.NaN; break;
                case "InvalidSymbologyEnum": bc.Symbology = (BarcodeSymbology)999; break;
                case "InvalidRotationEnum": bc.Rotation = (RotationDegrees)45; break;
                case "InvalidQrStartModeEnum": bc.QrStartMode = (QrStartMode)99; break;
                case "InvalidTextEncodingEnum": bc.TextEncoding = (BarcodeTextEncoding)99; break;
                case "InvalidItf14BearerEnum": bc.Itf14BearerBar = (Itf14BearerBarMode)99; break;
            }

            var validator = new LabelValidator();
            var res = validator.ValidateBeforeExpand(
                CreateTemplateWithBarcode(bc),
                ReadyMedia(),
                new Dictionary<string, string>());

            Assert.False(res.IsValid);
            Assert.Contains(res.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted && i.ElementId == "bc_bad");
        }
    }
}
