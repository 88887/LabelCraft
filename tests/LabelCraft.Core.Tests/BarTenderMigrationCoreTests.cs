using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class BarTenderMigrationCoreTests
    {
        private sealed class StubSdkProbe : IBarTenderSdkProbe
        {
            private readonly bool _succeed;
            private readonly Func<string, BtwMigrationDraftResult>? _factory;

            public StubSdkProbe(bool succeed, Func<string, BtwMigrationDraftResult>? factory = null)
            {
                _succeed = succeed;
                _factory = factory;
            }

            public bool TryAnalyzeBtw(
                Stream sourceBtwStream,
                string sourceFileName,
                out BtwMigrationDraftResult? draftResult,
                out string? summaryNote,
                string? workspaceRootToExclude = null,
                Action<string>? diagnosticLog = null)
            {
                if (_succeed && _factory != null)
                {
                    draftResult = _factory(sourceFileName);
                    summaryNote = "Stub BarTender SDK parsed copy.";
                    return true;
                }

                draftResult = null;
                summaryNote = null;
                return false;
            }
        }

        private static string CreateTempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraftCoreMig_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string ComputeSha256(string path)
        {
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(path)));
        }

        [Fact]
        public void AnalyzeReadOnly_Btxml_ParsesStructureDimensionsRisks_AndDoesNotModifySource()
        {
            var dir = CreateTempDir();
            try
            {
                var xmlPath = Path.Combine(dir, "sample.xml");
                var btxml = """
<?xml version="1.0" encoding="utf-8"?>
<Response>
  <Command>
    <Summary>
      <LabelWidth>3150</LabelWidth>
      <LabelHeight>1969</LabelHeight>
    </Summary>
    <FormatSetup>
      <Object Name="Text_PN" Type="Text">
        <SubString Type="Embedded" Sharename="PN"><Value>PN-100</Value></SubString>
      </Object>
      <Object Name="BC_Main" Type="Barcode" Subtype="Code 128">
        <SubString Type="Embedded" Sharename="PN"><Value>PN-100</Value></SubString>
        <SubString Type="Visual Basic Script"><Value>-X</Value></SubString>
      </Object>
    </FormatSetup>
  </Command>
</Response>
""";
                File.WriteAllText(xmlPath, btxml, Encoding.UTF8);
                var shaBefore = ComputeSha256(xmlPath);

                var analysis = BarTenderTemplateMigrationService.AnalyzeReadOnly(xmlPath, new StubSdkProbe(false));

                Assert.Equal(BarTenderParseModes.Btxml, analysis.ParseMode);
                Assert.True(analysis.IsStructuredParsed);
                Assert.True(analysis.DimensionsExtracted);
                Assert.Equal(shaBefore, analysis.SourceSha256);
                Assert.Equal(shaBefore, ComputeSha256(xmlPath));
                Assert.Single(Directory.GetFiles(dir));
                Assert.InRange(analysis.DraftResult.DraftTemplate.Template.Page.LabelWidthMm, 79.9, 80.1);
                Assert.InRange(analysis.DraftResult.DraftTemplate.Template.Page.LabelHeightMm, 49.9, 50.1);
                Assert.Contains("PN", analysis.DraftResult.ExtractedNamedDataSources);
                Assert.Equal(1, analysis.DraftResult.TextObjectCount);
                Assert.Equal(1, analysis.DraftResult.BarcodeObjectCount);
                Assert.Contains(analysis.DraftResult.Risks, r => r.RiskType == "VBScript");
                Assert.Contains(analysis.DraftResult.Risks, r => r.RiskType == "MultiSegment");
                Assert.Contains(analysis.DraftResult.Risks, r => r.RiskType == "LayoutAndSerialManualReview");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void AnalyzeReadOnly_BinaryBtwWithoutSdk_DegradesHonestlyToFallbackUnparsed()
        {
            var dir = CreateTempDir();
            try
            {
                var btwPath = Path.Combine(dir, "binary.btw");
                File.WriteAllBytes(btwPath, new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 });
                var shaBefore = ComputeSha256(btwPath);

                var analysis = BarTenderTemplateMigrationService.AnalyzeReadOnly(btwPath, new StubSdkProbe(false));

                Assert.Equal(BarTenderParseModes.FallbackUnparsed, analysis.ParseMode);
                Assert.False(analysis.IsStructuredParsed);
                Assert.False(analysis.DimensionsExtracted);
                Assert.Equal(shaBefore, analysis.SourceSha256);
                Assert.Equal(shaBefore, ComputeSha256(btwPath));
                Assert.Empty(analysis.DraftResult.ExtractedNamedDataSources);
                Assert.Equal(0, analysis.DraftResult.TextObjectCount);
                Assert.Equal(0, analysis.DraftResult.BarcodeObjectCount);
                Assert.Contains(analysis.DraftResult.Risks, r => r.RiskType == "BinaryBtwRequiresBarTender");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void AnalyzeReadOnly_CorruptedXml_ThrowsTemplateCorrupted()
        {
            var dir = CreateTempDir();
            try
            {
                var xmlPath = Path.Combine(dir, "broken.xml");
                File.WriteAllText(xmlPath, "<Response><Unclosed>", Encoding.UTF8);

                var ex = Assert.Throws<LabelCraftException>(() =>
                    BarTenderTemplateMigrationService.AnalyzeReadOnly(xmlPath, new StubSdkProbe(false)));
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex.ErrorCode);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void BuildDraft_SupportsOverridesSerialRuleAndRejectsInvalidBounds()
        {
            var dir = CreateTempDir();
            try
            {
                var btwPath = Path.Combine(dir, "stub.btw");
                File.WriteAllBytes(btwPath, new byte[] { 1, 2, 3, 4 });

                var probe = new StubSdkProbe(true, path =>
                {
                    var d = new BtwMigrationDraftResult
                    {
                        SourceFileName = Path.GetFileName(path),
                        DimensionsExtracted = true,
                        TextObjectCount = 1
                    };
                    d.ExtractedNamedDataSources.Add("LOT");
                    d.DraftTemplate.Template.Name = "StubBtw";
                    d.DraftTemplate.Template.Page.LabelWidthMm = 60;
                    d.DraftTemplate.Template.Page.LabelHeightMm = 40;
                    d.DraftTemplate.Template.Fields.Add(new TemplateField
                    {
                        Id = "f_lot",
                        DisplayName = "LOT",
                        SourceType = FieldSourceType.ManualInput,
                        SdkFieldName = "LOT"
                    });
                    return d;
                });

                var analysis = BarTenderTemplateMigrationService.AnalyzeReadOnly(btwPath, probe);
                Assert.Equal(BarTenderParseModes.BarTenderSdk, analysis.ParseMode);

                // Valid build with overrides and serial rule
                var built = BarTenderTemplateMigrationService.BuildDraft(analysis, new BarTenderDraftBuildOptions
                {
                    TemplateName = "CustomDraft",
                    LabelWidthMm = 90,
                    LabelHeightMm = 55,
                    IncludeSerialField = true,
                    SerialFieldName = "SEQ",
                    SerialPrefix = "P-",
                    SerialSuffix = "-S",
                    SerialDigitLength = 5,
                    InitialSerialStart = 123
                });

                Assert.True(built.IsValid);
                Assert.NotNull(built.Draft);
                Assert.Equal("CustomDraft", built.Draft!.Template.Name);
                Assert.Equal(90, built.Draft.Template.Page.LabelWidthMm);
                Assert.Equal(55, built.Draft.Template.Page.LabelHeightMm);
                var sn = Assert.Single(built.Draft.Template.Fields, f => f.SourceType == FieldSourceType.SerialNumber);
                Assert.Equal("SEQ", sn.DisplayName);
                Assert.Equal("P-", sn.SerialRule!.Prefix);
                Assert.Equal("-S", sn.SerialRule.Suffix);
                Assert.Equal(5, sn.SerialRule.DigitLength);
                Assert.Equal(123, sn.SerialRule.InitialStart);

                // Invalid dimensions
                var badDim = BarTenderTemplateMigrationService.BuildDraft(analysis, new BarTenderDraftBuildOptions
                {
                    LabelWidthMm = -10,
                    LabelHeightMm = 50
                });
                Assert.False(badDim.IsValid);
                Assert.Equal(LabelCraftErrorCode.InvalidArgument, badDim.ErrorCode);

                // Serial start exceeding digit limit
                var badSerial = BarTenderTemplateMigrationService.BuildDraft(analysis, new BarTenderDraftBuildOptions
                {
                    IncludeSerialField = true,
                    SerialDigitLength = 3,
                    InitialSerialStart = 1000
                });
                Assert.False(badSerial.IsValid);
                Assert.Equal(LabelCraftErrorCode.SerialLimitExceeded, badSerial.ErrorCode);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void AnalyzeReadOnly_BtxmlWithoutSummary_SetsDimensionsExtractedFalse()
        {
            var dir = CreateTempDir();
            try
            {
                var xmlPath = Path.Combine(dir, "no_summary.xml");
                File.WriteAllText(xmlPath, """
<?xml version="1.0" encoding="utf-8"?>
<Response>
  <Command>
    <FormatSetup>
      <Object Name="Text_PN" Type="Text">
        <SubString Type="Embedded" Sharename="PN"><Value>PN-100</Value></SubString>
      </Object>
    </FormatSetup>
  </Command>
</Response>
""", Encoding.UTF8);

                var analysis = BarTenderTemplateMigrationService.AnalyzeReadOnly(xmlPath, new StubSdkProbe(false));
                Assert.Equal(BarTenderParseModes.Btxml, analysis.ParseMode);
                Assert.False(analysis.DimensionsExtracted);
                Assert.Contains("PN", analysis.DraftResult.ExtractedNamedDataSources);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void LocalBarTender2016SdkProbe_TimeoutKillWaitsForExitAndCleansUpTempDir()
        {
            var dir = CreateTempDir();
            var logs = new List<string>();
            string? createdWorkDir = null;
            try
            {
                var fakeBtwBytes = Encoding.ASCII.GetBytes("Bar Tender Format File 10.1 test payload");
                using var ms = new MemoryStream(fakeBtwBytes);

                var probe = new LocalBarTender2016SdkProbe(
                    timeoutMs: 300,
                    primaryTempRootProvider: () => dir,
                    sdkAssemblyResolver: () => "fake-sdk.dll",
                    processStartInfoFactory: (_, _) => new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 30\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    },
                    onWorkDirCreated: wd => createdWorkDir = wd);

                var ok = probe.TryAnalyzeBtw(ms, "timeout_test.btw", out var draft, out _, workspaceRootToExclude: null, diagnosticLog: logs.Add);

                Assert.False(ok);
                Assert.Null(draft);
                Assert.False(string.IsNullOrWhiteSpace(createdWorkDir));
                Assert.False(Directory.Exists(createdWorkDir));
                Assert.Contains(logs, l => l.Contains("超时", StringComparison.Ordinal));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void LocalBarTender2016SdkProbe_TempInsideWorkspace_FallsBackOrFailsClosedWithZeroWorkspaceWrites()
        {
            var workspaceDir = CreateTempDir();
            var fallbackAppData = CreateTempDir();
            try
            {
                var fakeBtwBytes = Encoding.ASCII.GetBytes("Bar Tender Format File 10.1 test payload");

                // Case 1: Primary %TEMP% is inside workspace -> falls back to %LocalAppData%\LabelCraft\temp, zero writes in workspace
                var logs1 = new List<string>();
                string? createdWorkDir1 = null;
                var probe1 = new LocalBarTender2016SdkProbe(
                    timeoutMs: 5000,
                    primaryTempRootProvider: () => Path.Combine(workspaceDir, "nested_temp"),
                    fallbackAppDataProvider: () => fallbackAppData,
                    sdkAssemblyResolver: () => "fake-sdk.dll",
                    processStartInfoFactory: (_, _) => new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c exit 0",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    },
                    onWorkDirCreated: wd => createdWorkDir1 = wd);

                using (var ms = new MemoryStream(fakeBtwBytes))
                {
                    probe1.TryAnalyzeBtw(ms, "iso.btw", out _, out _, workspaceRootToExclude: workspaceDir, diagnosticLog: logs1.Add);
                }

                Assert.Empty(Directory.GetFileSystemEntries(workspaceDir));
                Assert.False(string.IsNullOrWhiteSpace(createdWorkDir1));
                Assert.False(LocalBarTender2016SdkProbe.IsPathUnderDirectory(createdWorkDir1!, workspaceDir));
                Assert.True(LocalBarTender2016SdkProbe.IsPathUnderDirectory(createdWorkDir1!, fallbackAppData));
                Assert.False(Directory.Exists(createdWorkDir1));
                Assert.Contains(logs1, l => l.Contains("回退", StringComparison.Ordinal));

                // Case 2: Both primary %TEMP% and fallback LocalAppData overlap workspace -> fail-closed, never creates temp dir
                var logs2 = new List<string>();
                string? createdWorkDir2 = null;
                var probe2 = new LocalBarTender2016SdkProbe(
                    timeoutMs: 5000,
                    primaryTempRootProvider: () => Path.Combine(workspaceDir, "nested_temp"),
                    fallbackAppDataProvider: () => Path.Combine(workspaceDir, "nested_appdata"),
                    sdkAssemblyResolver: () => "fake-sdk.dll",
                    processStartInfoFactory: (_, _) => new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c exit 0",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    },
                    onWorkDirCreated: wd => createdWorkDir2 = wd);

                using (var ms = new MemoryStream(fakeBtwBytes))
                {
                    var ok2 = probe2.TryAnalyzeBtw(ms, "iso2.btw", out _, out _, workspaceRootToExclude: workspaceDir, diagnosticLog: logs2.Add);
                    Assert.False(ok2);
                }

                Assert.Null(createdWorkDir2);
                Assert.Empty(Directory.GetFileSystemEntries(workspaceDir));
                Assert.Contains(logs2, l => l.Contains("fail-closed", StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                if (Directory.Exists(workspaceDir)) Directory.Delete(workspaceDir, true);
                if (Directory.Exists(fallbackAppData)) Directory.Delete(fallbackAppData, true);
            }
        }

        [Fact]
        public void LocalBarTender2016SdkProbe_TempJunctionPointingIntoWorkspace_RejectedWithZeroWorkspaceWrites()
        {
            var workspaceDir = CreateTempDir();
            var externalParent = CreateTempDir();
            var fallbackAppData = CreateTempDir();
            var junctionDir = Path.Combine(externalParent, "temp_junction_to_ws");
            try
            {
                var mklink = Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c mklink /J \"{junctionDir}\" \"{workspaceDir}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                });
                Assert.NotNull(mklink);
                Assert.True(mklink!.WaitForExit(5000));
                Assert.Equal(0, mklink.ExitCode);
                Assert.True(Directory.Exists(junctionDir));
                Assert.True(LocalBarTender2016SdkProbe.HasAnyReparsePointInChain(junctionDir));

                var fakeBtwBytes = Encoding.ASCII.GetBytes("Bar Tender Format File 10.1 junction bypass test");
                var logs = new List<string>();
                string? createdWorkDir = null;

                var probe1 = new LocalBarTender2016SdkProbe(
                    timeoutMs: 5000,
                    primaryTempRootProvider: () => junctionDir,
                    fallbackAppDataProvider: () => fallbackAppData,
                    sdkAssemblyResolver: () => "fake-sdk.dll",
                    processStartInfoFactory: (_, _) => new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c exit 0",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    },
                    onWorkDirCreated: wd => createdWorkDir = wd);

                using (var ms = new MemoryStream(fakeBtwBytes))
                {
                    probe1.TryAnalyzeBtw(ms, "junc.btw", out _, out _, workspaceRootToExclude: workspaceDir, diagnosticLog: logs.Add);
                }

                Assert.Empty(Directory.GetFileSystemEntries(workspaceDir));
                Assert.False(string.IsNullOrWhiteSpace(createdWorkDir));
                Assert.True(LocalBarTender2016SdkProbe.IsPathUnderDirectory(createdWorkDir!, fallbackAppData));
                Assert.Contains(logs, l => l.Contains("重解析点", StringComparison.Ordinal));

                string? createdWorkDir2 = null;
                var probe2 = new LocalBarTender2016SdkProbe(
                    timeoutMs: 5000,
                    primaryTempRootProvider: () => junctionDir,
                    fallbackAppDataProvider: () => junctionDir,
                    sdkAssemblyResolver: () => "fake-sdk.dll",
                    processStartInfoFactory: (_, _) => new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c exit 0",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    },
                    onWorkDirCreated: wd => createdWorkDir2 = wd);

                using (var ms = new MemoryStream(fakeBtwBytes))
                {
                    Assert.False(probe2.TryAnalyzeBtw(ms, "junc2.btw", out _, out _, workspaceRootToExclude: workspaceDir));
                }

                Assert.Null(createdWorkDir2);
                Assert.Empty(Directory.GetFileSystemEntries(workspaceDir));
            }
            finally
            {
                try { if (Directory.Exists(junctionDir)) Directory.Delete(junctionDir, false); } catch { }
                try { if (Directory.Exists(externalParent)) Directory.Delete(externalParent, true); } catch { }
                try { if (Directory.Exists(workspaceDir)) Directory.Delete(workspaceDir, true); } catch { }
                try { if (Directory.Exists(fallbackAppData)) Directory.Delete(fallbackAppData, true); } catch { }
            }
        }

        [Fact]
        public void LocalBarTender2016SdkProbe_WorkDirPinnedDuringExecution_AndFinalPathFailureFailsClosed()
        {
            var workspaceDir = CreateTempDir();
            var externalTemp = CreateTempDir();
            var movedTarget = Path.Combine(externalTemp, "moved_probe_dir");
            try
            {
                // 1. Physical path resolution failure must fail-closed (never accept unverified candidate)
                Assert.False(LocalBarTender2016SdkProbe.ValidateIsolatedDirectoryCandidateForTest(
                    externalTemp,
                    workspaceDir,
                    finalPathResolver: _ => null));

                // 2. While probe holds workDir without FILE_SHARE_DELETE, external delete/rename is blocked by kernel
                var fakeBtwBytes = Encoding.ASCII.GetBytes("Bar Tender Format File 10.1 pinned dir test");
                var deleteBlocked = false;
                var renameBlocked = false;
                string? observedWorkDir = null;

                var probe = new LocalBarTender2016SdkProbe(
                    timeoutMs: 5000,
                    primaryTempRootProvider: () => externalTemp,
                    fallbackAppDataProvider: () => externalTemp,
                    sdkAssemblyResolver: () => "fake-sdk.dll",
                    processStartInfoFactory: (_, _) => new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c exit 0",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    },
                    onWorkDirCreated: wd =>
                    {
                        observedWorkDir = wd;
                        try
                        {
                            Directory.Delete(wd, false);
                        }
                        catch (IOException)
                        {
                            deleteBlocked = true;
                        }
                        catch (UnauthorizedAccessException)
                        {
                            deleteBlocked = true;
                        }

                        try
                        {
                            Directory.Move(wd, movedTarget);
                        }
                        catch (IOException)
                        {
                            renameBlocked = true;
                        }
                        catch (UnauthorizedAccessException)
                        {
                            renameBlocked = true;
                        }
                    });

                using (var ms = new MemoryStream(fakeBtwBytes))
                {
                    probe.TryAnalyzeBtw(ms, "pin.btw", out _, out _, workspaceRootToExclude: workspaceDir);
                }

                Assert.False(string.IsNullOrWhiteSpace(observedWorkDir));
                Assert.True(deleteBlocked, "External delete of pinned workDir should be blocked.");
                Assert.True(renameBlocked, "External rename of pinned workDir should be blocked.");
                Assert.False(Directory.Exists(observedWorkDir));
                Assert.Empty(Directory.GetFileSystemEntries(workspaceDir));
            }
            finally
            {
                try { if (Directory.Exists(movedTarget)) Directory.Delete(movedTarget, true); } catch { }
                try { if (Directory.Exists(externalTemp)) Directory.Delete(externalTemp, true); } catch { }
                try { if (Directory.Exists(workspaceDir)) Directory.Delete(workspaceDir, true); } catch { }
            }
        }

        [Fact]
        public void HasBarTenderBinaryHeader_RecognizesAsciiUtf16AndOleHeaders()
        {
            using (var ascii = new MemoryStream(Encoding.ASCII.GetBytes("Bar Tender Format File v2016")))
            {
                Assert.True(LocalBarTender2016SdkProbe.HasBarTenderBinaryHeader(ascii));
            }

            using (var utf16 = new MemoryStream(Encoding.Unicode.GetBytes("Bar Tender Format File v2019")))
            {
                Assert.True(LocalBarTender2016SdkProbe.HasBarTenderBinaryHeader(utf16));
            }

            using (var ole = new MemoryStream(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00, 0x00 }))
            {
                Assert.True(LocalBarTender2016SdkProbe.HasBarTenderBinaryHeader(ole));
            }

            using (var plain = new MemoryStream(Encoding.ASCII.GetBytes("plain random bytes")))
            {
                Assert.False(LocalBarTender2016SdkProbe.HasBarTenderBinaryHeader(plain));
            }
        }

        [Fact]
        public void LocalBarTender2016SdkProbe_ConvertsInchesToMmAndSynthesizesElementsWhenBtxmlMissing()
        {
            var fakeBtwBytes = Encoding.ASCII.GetBytes("Bar Tender Format File 2016 fallback layout test");
            var probe = new LocalBarTender2016SdkProbe(
                timeoutMs: 5000,
                sdkAssemblyResolver: () => "fake-sdk.dll",
                processStartInfoFactory: (workDir, _) =>
                {
                    File.WriteAllLines(
                        Path.Combine(workDir, "meta.txt"),
                        new[]
                        {
                            "PAGE|3.15|1.97|Inches",
                            "FIELD|PART_NO|ABC-001",
                            "FIELD|QTY|250"
                        },
                        Encoding.UTF8);
                    File.WriteAllText(
                        Path.Combine(workDir, "btxml-error.txt"),
                        "Simulated printer unavailable",
                        Encoding.UTF8);

                    return new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c exit 0",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                });

            using var ms = new MemoryStream(fakeBtwBytes);
            var ok = probe.TryAnalyzeBtw(ms, "inch_fallback.btw", out var draft, out _);

            Assert.True(ok);
            Assert.NotNull(draft);
            Assert.True(draft!.DimensionsExtracted);
            Assert.Equal(80.01, draft.DraftTemplate.Template.Page.LabelWidthMm, 2);
            Assert.Equal(50.04, draft.DraftTemplate.Template.Page.LabelHeightMm, 2);
            Assert.Equal(2, draft.ExtractedNamedDataSources.Count);
            Assert.Equal(2, draft.DraftTemplate.Template.Elements.Count);
            Assert.Equal(2, draft.TextObjectCount);
            Assert.Contains(draft.Risks, r => r.RiskType == "SdkFallbackLayout");
            Assert.Contains(draft.Risks, r => r.RiskType == "BtxmlExportFallback");
        }

        [Fact]
        public void BtwXmlMigrationAnalyzer_SurfacesBtxmlResponseErrorMessages()
        {
            const string errorBtxml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Response Version=""2.0"">
  <Command Name=""LabelCraftReadOnlyImport"">
    <Print>
      <Message Severity=""Error""><Text>Database connection failed.</Text></Message>
    </Print>
  </Command>
</Response>";
            var analyzer = new BtwXmlMigrationAnalyzer();
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(errorBtxml));
            var result = analyzer.AnalyzeBtxmlResponseStream(ms, "err.xml");

            Assert.Empty(result.DraftTemplate.Template.Elements);
            Assert.Contains(result.Risks, r => r.RiskType == "BtxmlError" && r.Description.Contains("Database connection failed"));
        }

        [Fact]
        public void BtwEmfLayoutExtractor_AndAnalyzer_PreserveExactCoordinatesFontsAndBarcodeHriVisibility()
        {
            const double dpi = 300.0;
            const double pxPerMm = dpi / 25.4;

            using var emfStream = new MemoryStream();
            using (var bw = new BinaryWriter(emfStream, Encoding.UTF8, leaveOpen: true))
            {
                // Minimal EMR_HEADER (88 bytes)
                bw.Write(1); // EMR_HEADER
                bw.Write(88);
                bw.Write(new byte[80]);

                // Font 1: Arial 11pt Bold
                WriteEmrFont(bw, ihFont: 1, lfHeight: -46, lfWeight: 700, lfItalic: 0, faceName: "Arial");
                WriteEmrSelectObject(bw, 1);

                // Text 1 inside canvas: "RoHS" at (65.87, 30.40) mm
                WriteEmrText(bw,
                    (int)Math.Round(65.87 * pxPerMm),
                    (int)Math.Round(30.40 * pxPerMm),
                    (int)Math.Round(76.28 * pxPerMm),
                    (int)Math.Round(34.89 * pxPerMm),
                    "RoHS");

                // Off-canvas helper text (Y < 0): must be filtered out
                WriteEmrText(bw, 100, -150, 300, -100, "HIDDEN_HELPER");

                // Barcode 1 (1D without HRI): at (4.49, 7.62), 31.50 x 3.89 mm
                WriteEmrBitBlt(bw,
                    (int)Math.Round(4.49 * pxPerMm),
                    (int)Math.Round(7.62 * pxPerMm),
                    (int)Math.Round(35.99 * pxPerMm),
                    (int)Math.Round(11.51 * pxPerMm));

                // Barcode 2 (1D WITH HRI below it): at (4.49, 26.75), 14.14 x 3.89 mm
                WriteEmrBitBlt(bw,
                    (int)Math.Round(4.49 * pxPerMm),
                    (int)Math.Round(26.75 * pxPerMm),
                    (int)Math.Round(18.63 * pxPerMm),
                    (int)Math.Round(30.64 * pxPerMm));

                // Font 2: 宋体 8pt Regular for HRI
                WriteEmrFont(bw, ihFont: 2, lfHeight: -33, lfWeight: 400, lfItalic: 0, faceName: "宋体");
                WriteEmrSelectObject(bw, 2);
                WriteEmrText(bw,
                    (int)Math.Round(6.0 * pxPerMm),
                    (int)Math.Round(31.0 * pxPerMm),
                    (int)Math.Round(17.0 * pxPerMm),
                    (int)Math.Round(34.0 * pxPerMm),
                    "Q12000");

                // Barcode 3 (2D DataMatrix): at (57.83, 12.28), 13.63 x 13.63 mm
                WriteEmrBitBlt(bw,
                    (int)Math.Round(57.83 * pxPerMm),
                    (int)Math.Round(12.28 * pxPerMm),
                    (int)Math.Round(71.46 * pxPerMm),
                    (int)Math.Round(25.91 * pxPerMm));

                // EMR_EOF
                bw.Write(14);
                bw.Write(20);
                bw.Write(0);
                bw.Write(16);
                bw.Write(20);
            }

            var emfLayout = BtwEmfLayoutExtractor.ExtractFromBytes(emfStream.ToArray(), 80.01, 50.01, dpi);
            Assert.Equal(5, emfLayout.Items.Count); // RoHS, BC1, BC2, Q12000(HRI), DM (off-canvas filtered)

            const string btxml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Response Version=""2.0"">
  <PrintData>
    <Summary><LabelWidth>3150</LabelWidth><LabelHeight>1969</LabelHeight></Summary>
    <Pages><Page><Label>
      <Object Name=""文本 21"" Type=""Text"" DatasourceValue=""RoHS"">
        <SubString Position=""1"" Type=""Screen Data""><Value>RoHS</Value></SubString>
      </Object>
      <Object Name=""空文本"" Type=""Text"">
        <SubString Position=""1"" Type=""Visual Basic Script""><Value/></SubString>
      </Object>
      <Object Name=""条形码 1"" Type=""Barcode"" Subtype=""Code 128"" DatasourceValue=""1PBZT52B18BS-TP"">
        <SubString Position=""1"" Type=""Label Object String""><Value>1PBZT52B18BS-TP</Value></SubString>
      </Object>
      <Object Name=""条形码 4"" Type=""Barcode"" Subtype=""Code 128"" DatasourceValue=""Q12000"">
        <SubString Position=""1"" Type=""Label Object String""><Value>Q12000</Value></SubString>
      </Object>
      <Object Name=""条形码 10"" Type=""Barcode"" Subtype=""Data Matrix"" DatasourceValue=""DM-PAYLOAD"">
        <SubString Position=""1"" Type=""Visual Basic Script""><Value>DM-PAYLOAD</Value></SubString>
      </Object>
    </Label></Page></Pages>
  </PrintData>
</Response>";

            var analyzer = new BtwXmlMigrationAnalyzer();
            using var xmlMs = new MemoryStream(Encoding.UTF8.GetBytes(btxml));
            var result = analyzer.AnalyzeBtxmlResponseStream(xmlMs, "m00001_test.xml", 80.01, 50.01, true, emfLayout);

            Assert.True(result.LayoutExtracted);
            Assert.Equal(1, result.TextObjectCount); // Empty unnamed text skipped
            Assert.Equal(3, result.BarcodeObjectCount);
            Assert.Equal(4, result.DraftTemplate.Template.Elements.Count);

            var rohs = Assert.IsType<TextElement>(result.DraftTemplate.Template.Elements[0]);
            Assert.Equal("文本 21", rohs.Name);
            Assert.InRange(rohs.XMm, 65.7, 66.0);
            Assert.InRange(rohs.YMm, 30.3, 30.5);
            Assert.Equal("Arial", rohs.FontFamily);
            Assert.InRange(rohs.FontSizePt, 10.9, 11.2);
            Assert.True(rohs.IsBold);
            Assert.False(rohs.WordWrap);

            var bc1 = Assert.IsType<BarcodeElement>(result.DraftTemplate.Template.Elements[1]);
            Assert.Equal("条形码 1", bc1.Name);
            Assert.InRange(bc1.XMm, 4.4, 4.6);
            Assert.InRange(bc1.YMm, 7.5, 7.7);
            Assert.InRange(bc1.WidthMm, 31.3, 31.7);
            Assert.InRange(bc1.HeightMm, 3.8, 4.0);
            Assert.False(bc1.ShowHumanReadableText);

            var bc4 = Assert.IsType<BarcodeElement>(result.DraftTemplate.Template.Elements[2]);
            Assert.Equal("条形码 4", bc4.Name);
            Assert.True(bc4.ShowHumanReadableText);
            Assert.Equal(HriPosition.Bottom, bc4.HriPosition);
            Assert.Equal("宋体", bc4.HriFontFamily);
            Assert.InRange(bc4.HeightMm, 7.1, 7.4);

            var dm = Assert.IsType<BarcodeElement>(result.DraftTemplate.Template.Elements[3]);
            Assert.Equal(BarcodeSymbology.DataMatrix, dm.Symbology);
            Assert.InRange(dm.XMm, 57.7, 58.0);
            Assert.InRange(dm.YMm, 12.1, 12.4);
            Assert.InRange(dm.WidthMm, 13.5, 13.8);
            Assert.InRange(dm.HeightMm, 13.5, 13.8);
            Assert.False(dm.ShowHumanReadableText);
        }

        [Fact]
        public void BtwXmlMigrationAnalyzer_WithoutEmf_ClampsFallbackLayoutInsideCanvas()
        {
            var sb = new StringBuilder();
            sb.Append(@"<?xml version=""1.0"" encoding=""utf-8""?><Response><PrintData><Summary><LabelWidth>3150</LabelWidth><LabelHeight>1969</LabelHeight></Summary><Pages><Page><Label>");
            for (int i = 1; i <= 24; i++)
            {
                sb.Append($@"<Object Name=""T{i}"" Type=""Text"" DatasourceValue=""Val{i}""><SubString Position=""1"" Type=""Screen Data""><Value>Val{i}</Value></SubString></Object>");
            }
            sb.Append("</Label></Page></Pages></PrintData></Response>");

            var analyzer = new BtwXmlMigrationAnalyzer();
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString()));
            var result = analyzer.AnalyzeBtxmlResponseStream(ms, "many.xml");

            Assert.False(result.LayoutExtracted);
            Assert.Equal(24, result.DraftTemplate.Template.Elements.Count);
            Assert.All(result.DraftTemplate.Template.Elements, el =>
            {
                Assert.True(el.YMm + el.HeightMm <= result.DraftTemplate.Template.Page.LabelHeightMm,
                    $"Element {el.Name} overflowed bottom: Y={el.YMm}, H={el.HeightMm}");
            });
        }

        [Fact]
        public void BtwXmlMigrationAnalyzer_ReconstructsDynamicFieldAndObjectBindingsForBarcodesAndScripts()
        {
            const string btxml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Response Version=""2.0"">
  <PrintData>
    <Summary><LabelWidth>3150</LabelWidth><LabelHeight>1969</LabelHeight></Summary>
    <Pages><Page><Label>
      <Object Name=""文本 10"" Type=""Text"" DatasourceValue=""12000"">
        <SubString Position=""1"" Sharename=""QTY"" Type=""Screen Data""><Value>12000</Value></SubString>
      </Object>
      <Object Name=""条形码 4"" Type=""Barcode"" Subtype=""Code 128"" DatasourceValue=""Q12000"">
        <SubString Position=""1"" Type=""Label Object String""><Value>Q12000</Value></SubString>
      </Object>
      <Object Name=""文本 4"" Type=""Text"" DatasourceValue=""BZT52B18BS-TP"">
        <SubString Position=""1"" Type=""Visual Basic Script""><Value>BZT52B18BS-TP</Value></SubString>
      </Object>
      <Object Name=""条形码 1"" Type=""Barcode"" Subtype=""Code 128"" DatasourceValue=""1PBZT52B18BS-TP"">
        <SubString Position=""1"" Type=""Label Object String""><Value>1PBZT52B18BS-TP</Value></SubString>
      </Object>
    </Label></Page></Pages>
  </PrintData>
</Response>";

            var analyzer = new BtwXmlMigrationAnalyzer();
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(btxml));
            var result = analyzer.AnalyzeBtxmlResponseStream(ms, "vars.xml");

            var qtyField = Assert.Single(result.DraftTemplate.Template.Fields);
            Assert.Equal("12000", qtyField.DefaultValue);

            var bc4 = Assert.IsType<BarcodeElement>(result.DraftTemplate.Template.Elements[1]);
            Assert.Equal(2, bc4.Segments.Count);
            Assert.Equal("Q", bc4.Segments[0].Value);
            Assert.False(bc4.Segments[0].IsFieldReference);
            Assert.True(bc4.Segments[1].IsFieldReference);
            Assert.Equal("f_qty", bc4.Segments[1].Value);

            var text4 = Assert.IsType<TextElement>(result.DraftTemplate.Template.Elements[2]);
            var bc1 = Assert.IsType<BarcodeElement>(result.DraftTemplate.Template.Elements[3]);
            Assert.Equal(2, bc1.Segments.Count);
            Assert.Equal("1P", bc1.Segments[0].Value);
            Assert.True(bc1.Segments[1].IsObjectReference);
            Assert.Equal(text4.Id, bc1.Segments[1].Value);
        }

        private static void WriteEmrFont(BinaryWriter bw, int ihFont, int lfHeight, int lfWeight, byte lfItalic, string faceName)
        {
            bw.Write(82); // EMR_EXTCREATEFONTINDIRECTW
            bw.Write(104); // size
            bw.Write(ihFont);
            bw.Write(lfHeight); // offset 12
            bw.Write(0);        // lfWidth (16)
            bw.Write(0);        // lfEscapement (20)
            bw.Write(0);        // lfOrientation (24)
            bw.Write(lfWeight); // lfWeight (28)
            bw.Write(lfItalic); // lfItalic (32)
            bw.Write(new byte[7]); // remaining LOGFONT flags up to offset 40
            var faceBytes = new byte[64];
            var encoded = Encoding.Unicode.GetBytes(faceName);
            Buffer.BlockCopy(encoded, 0, faceBytes, 0, Math.Min(encoded.Length, faceBytes.Length));
            bw.Write(faceBytes); // offset 40..104
        }

        private static void WriteEmrSelectObject(BinaryWriter bw, int ih)
        {
            bw.Write(37); // EMR_SELECTOBJECT
            bw.Write(12);
            bw.Write(ih);
        }

        private static void WriteEmrBitBlt(BinaryWriter bw, int left, int top, int right, int bottom)
        {
            bw.Write(76); // EMR_BITBLT
            bw.Write(40);
            bw.Write(left);
            bw.Write(top);
            bw.Write(right);
            bw.Write(bottom);
            bw.Write(new byte[16]);
        }

        private static void WriteEmrText(BinaryWriter bw, int left, int top, int right, int bottom, string text)
        {
            var strBytes = Encoding.Unicode.GetBytes(text);
            int paddedLen = (strBytes.Length + 3) & ~3;
            int totalSize = 52 + paddedLen;
            bw.Write(84); // EMR_EXTTEXTOUTW
            bw.Write(totalSize);
            bw.Write(left);
            bw.Write(top);
            bw.Write(right);
            bw.Write(bottom);
            bw.Write(0); // iGraphicsMode (24)
            bw.Write(0); // exScale (28)
            bw.Write(0); // eyScale (32)
            bw.Write(left); // refX (36)
            bw.Write(top);  // refY (40)
            bw.Write(text.Length); // nChars (44)
            bw.Write(52); // offString (48)
            bw.Write(strBytes);
            if (paddedLen > strBytes.Length)
            {
                bw.Write(new byte[paddedLen - strBytes.Length]);
            }
        }
    }
}
