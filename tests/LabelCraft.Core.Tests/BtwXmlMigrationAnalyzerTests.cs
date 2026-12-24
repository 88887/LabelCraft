using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using LabelCraft.Core.Migration;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class BtwXmlMigrationAnalyzerTests
    {
        private const string SyntheticSampleYXml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Response Version=""2.0"">
  <Command Name=""ExportFormat"">
    <Print>
      <Format>
        <Object Name=""HeaderText"" Type=""Text"" DatasourceValue=""Example Electronics Co.,Ltd."">
          <SubString Position=""1"" Sharename=""COMPANY"" Type=""Screen Data"">
            <Value>Example Electronics Co.,Ltd.</Value>
          </SubString>
        </Object>
        <Object Name=""SerialBarcode"" Type=""Barcode"" Subtype=""Code 128"" DatasourceValue=""SN-2026-0001"">
          <SubString Position=""1"" Sharename=""SERIAL_PREFIX"" Type=""Screen Data"">
            <Value>SN-2026-</Value>
          </SubString>
          <SubString Position=""2"" Sharename=""SERIAL_SEQ"" Type=""Screen Data"">
            <Value>0001</Value>
          </SubString>
        </Object>
        <Object Name=""SummaryQr"" Type=""Barcode"" Subtype=""Data Matrix"" DatasourceValue=""PART-001|SN-2026-0001"">
          <SubString Position=""1"" Type=""Label Object String"">
            <Value>PART-001|SN-2026-0001</Value>
          </SubString>
        </Object>
      </Format>
    </Print>
  </Command>
</Response>";

        private const string SyntheticSampleMXml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Response Version=""2.0"">
  <Command Name=""ExportFormat"">
    <Print>
      <Format>
        <Object Name=""PartNoText"" Type=""Text"" DatasourceValue=""DEMO-PN-100"">
          <SubString Position=""1"" Sharename=""PART_NO"" Type=""Screen Data"">
            <Value>DEMO-PN-100</Value>
          </SubString>
        </Object>
        <Object Name=""DynamicScriptText"" Type=""Text"" DatasourceValue=""LOT-202601"">
          <SubString Position=""1"" Type=""Visual Basic Script"">
            <Value>LOT-202601</Value>
          </SubString>
        </Object>
        <Object Name=""PartBarcode"" Type=""Barcode"" Subtype=""Code 128"" DatasourceValue=""DEMO-PN-100"">
          <SubString Position=""1"" Sharename=""PART_NO"" Type=""Screen Data"">
            <Value>DEMO-PN-100</Value>
          </SubString>
        </Object>
      </Format>
    </Print>
  </Command>
</Response>";

        [Fact]
        public void TC_HW_05_ReadOnlyParse_SampleYAndM_FlagsVbScriptAndMultiSegmentWithoutModifyingOriginals()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "labelcraft-btxml-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var sampleY = Path.Combine(tempDir, "sample-y-btxml-response.xml");
                var sampleM = Path.Combine(tempDir, "sample-m-btxml-response.xml");
                File.WriteAllText(sampleY, SyntheticSampleYXml, Encoding.UTF8);
                File.WriteAllText(sampleM, SyntheticSampleMXml, Encoding.UTF8);

                var hashYBefore = Sha256(sampleY);
                var hashMBefore = Sha256(sampleM);

                var analyzer = new BtwXmlMigrationAnalyzer();
                var resY = analyzer.AnalyzeBtxmlResponseFile(sampleY, 80.01, 50.013);
                var resM = analyzer.AnalyzeBtxmlResponseFile(sampleM, 80.01, 50.013);

                // Original files strictly untouched
                Assert.Equal(hashYBefore, Sha256(sampleY));
                Assert.Equal(hashMBefore, Sha256(sampleM));

                Assert.True(resY.TextObjectCount > 0 && resY.BarcodeObjectCount > 0);
                Assert.True(resM.TextObjectCount > 0 && resM.BarcodeObjectCount > 0);
                Assert.NotEmpty(resY.Risks);
                Assert.Contains(resM.Risks, r => r.RiskType == "VBScript");
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        private static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(fs));
            }
        }
    }
}
