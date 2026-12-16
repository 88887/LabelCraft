using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Migration;
using AutoLabel.Core.Models;
using Xunit;

namespace AutoLabel.Core.Tests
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
            var dir = Path.Combine(Path.GetTempPath(), "AutoLabelCoreMig_" + Guid.NewGuid().ToString("N"));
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

                var ex = Assert.Throws<AutoLabelException>(() =>
                    BarTenderTemplateMigrationService.AnalyzeReadOnly(xmlPath, new StubSdkProbe(false)));
                Assert.Equal(AutoLabelErrorCode.TemplateCorrupted, ex.ErrorCode);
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
                Assert.Equal(AutoLabelErrorCode.InvalidArgument, badDim.ErrorCode);

                // Serial start exceeding digit limit
                var badSerial = BarTenderTemplateMigrationService.BuildDraft(analysis, new BarTenderDraftBuildOptions
                {
                    IncludeSerialField = true,
                    SerialDigitLength = 3,
                    InitialSerialStart = 1000
                });
                Assert.False(badSerial.IsValid);
                Assert.Equal(AutoLabelErrorCode.SerialLimitExceeded, badSerial.ErrorCode);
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

                // Case 1: Primary %TEMP% is inside workspace -> falls back to %LocalAppData%\AutoLabel\temp, zero writes in workspace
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
    }
}
