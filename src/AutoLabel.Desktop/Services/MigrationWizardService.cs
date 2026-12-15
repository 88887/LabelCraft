using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AutoLabel.Core.Batch;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Migration;
using AutoLabel.Core.Models;
using AutoLabel.Core.Storage;

namespace AutoLabel.Desktop.Services
{
    public sealed class MigrationAnalysisReport
    {
        public string SourcePath { get; set; } = string.Empty;
        public string SourceFileName { get; set; } = string.Empty;
        public string SourceSha256 { get; set; } = string.Empty;
        public bool IsBtxmlFormat { get; set; }
        public BtwMigrationDraftResult DraftResult { get; set; } = new BtwMigrationDraftResult();
    }

    public sealed class MigrationDraftConfirmation
    {
        public string TemplateName { get; set; } = string.Empty;
        public double LabelWidthMm { get; set; } = 80.0;
        public double LabelHeightMm { get; set; } = 50.0;
        public bool IncludeSerialField { get; set; } = true;
        public string SerialFieldName { get; set; } = "SN";
        public string SerialPrefix { get; set; } = "SN";
        public string SerialSuffix { get; set; } = string.Empty;
        public int SerialDigitLength { get; set; } = 4;
        public long ConfirmedFirstSerialStart { get; set; } = 1;
        public bool RisksAndSerialConfirmedByOperator { get; set; }
    }

    public sealed record MigrationDraftBuildResult(
        bool IsValid,
        LoadedTemplate? Draft,
        string? ErrorMessage);

    /// <summary>
    /// Read-only BarTender 2016 migration wizard service (T4.3-RC1 / UI-07 / REQ-MIG-01).
    /// Strictly opens source files read-only, never modifies original .btw/.xml files,
    /// flags unreliable items explicitly, and requires explicit operator confirmation before generating .albl drafts.
    /// </summary>
    public static class MigrationWizardService
    {
        public static MigrationAnalysisReport AnalyzeSourceReadOnly(string sourceFilePath)
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            {
                throw new AutoLabelException(
                    AutoLabelErrorCode.TemplateNotFound,
                    "指定的 BarTender 迁移源文件不存在或无法访问。");
            }

            var sha256 = ComputeFileSha256ReadOnly(sourceFilePath);
            var ext = Path.GetExtension(sourceFilePath);
            var fileName = Path.GetFileName(sourceFilePath);

            if (string.Equals(ext, ".xml", StringComparison.OrdinalIgnoreCase))
            {
                var analyzer = new BtwXmlMigrationAnalyzer();
                var draftResult = analyzer.AnalyzeBtxmlResponseFile(sourceFilePath);
                draftResult.Risks.Add(new MigrationRiskItem
                {
                    ObjectName = fileName,
                    RiskType = "LayoutAndSerialManualReview",
                    Description = "BTXML 仅辅助提取命名数据源与对象结构，尺寸/坐标与旧流水号含义须由人工对照实样核实并确认首批起始号。"
                });

                return new MigrationAnalysisReport
                {
                    SourcePath = sourceFilePath,
                    SourceFileName = fileName,
                    SourceSha256 = sha256,
                    IsBtxmlFormat = true,
                    DraftResult = draftResult
                };
            }

            if (string.Equals(ext, ".btw", StringComparison.OrdinalIgnoreCase) &&
                TryAnalyzeBtwWithLocalBarTenderSdk(sourceFilePath, out var btDraft, out var btNote))
            {
                btDraft!.Risks.Add(new MigrationRiskItem
                {
                    ObjectName = fileName,
                    RiskType = "LayoutAndSerialManualReview",
                    Description = string.IsNullOrWhiteSpace(btNote)
                        ? "已通过本机 BarTender 2016 SDK 只读副本提取命名数据源、文本/条码对象与页面尺寸；对象精确坐标、字体与旧流水号规则须在设计器中人工核对并确认首批起始号。"
                        : btNote!
                });

                return new MigrationAnalysisReport
                {
                    SourcePath = sourceFilePath,
                    SourceFileName = fileName,
                    SourceSha256 = sha256,
                    IsBtxmlFormat = true,
                    DraftResult = btDraft
                };
            }

            // Raw .btw binary without BarTender 2016 COM/BTXML engine: fail-honest, never fabricate extraction
            var fallbackDraft = new BtwMigrationDraftResult
            {
                SourceFileName = fileName,
                DraftTemplate = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = Path.GetFileNameWithoutExtension(sourceFilePath),
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 }
                    }
                }
            };
            fallbackDraft.Risks.Add(new MigrationRiskItem
            {
                ObjectName = fileName,
                RiskType = "BinaryBtwRequiresBarTender",
                Description = "原始 .btw 为二进制格式，当前环境未调用 BarTender 2016 导出 BTXML，无法可靠自动提取版式与字段；请在已安装 BarTender 2016 的机器导出 BTXML 副本，或先在向导补全尺寸与首批起始号、生成草稿后再到设计器补全其余字段与版式。"
            });

            return new MigrationAnalysisReport
            {
                SourcePath = sourceFilePath,
                SourceFileName = fileName,
                SourceSha256 = sha256,
                IsBtxmlFormat = false,
                DraftResult = fallbackDraft
            };
        }

        public static MigrationDraftBuildResult BuildConfirmedDraft(
            MigrationAnalysisReport? report,
            MigrationDraftConfirmation? confirmation)
        {
            if (report == null)
            {
                return new MigrationDraftBuildResult(false, null, "请先选择并分析 BarTender 样本副本（.xml 或 .btw）。");
            }

            if (confirmation == null || !confirmation.RisksAndSerialConfirmedByOperator)
            {
                return new MigrationDraftBuildResult(
                    false,
                    null,
                    "生成 .albl 草稿前，必须勾选确认已核实风险项、旧流水号含义及首批起始号。");
            }

            if (!double.IsFinite(confirmation.LabelWidthMm) || confirmation.LabelWidthMm <= 0 ||
                !double.IsFinite(confirmation.LabelHeightMm) || confirmation.LabelHeightMm <= 0)
            {
                return new MigrationDraftBuildResult(false, null, "标签宽度与高度必须为大于 0 的有效数值（mm）。");
            }

            if (confirmation.IncludeSerialField)
            {
                if (confirmation.SerialDigitLength < 1 || confirmation.SerialDigitLength > 18)
                {
                    return new MigrationDraftBuildResult(false, null, "流水号数字位数必须在 1 到 18 之间。");
                }

                var maxVal = BatchDataExpander.ComputeMaxSerialValue(confirmation.SerialDigitLength);
                if (confirmation.ConfirmedFirstSerialStart < 0 || confirmation.ConfirmedFirstSerialStart > maxVal)
                {
                    return new MigrationDraftBuildResult(
                        false,
                        null,
                        $"已确认的首批起始号超出 {confirmation.SerialDigitLength} 位数字范围（0 ~ {maxVal}）。");
                }
            }

            // Build fresh draft template (does not mutate report.DraftResult in place)
            var sourceTpl = report.DraftResult.DraftTemplate.Template;
            var tpl = new LabelTemplate
            {
                Name = string.IsNullOrWhiteSpace(confirmation.TemplateName)
                    ? (string.IsNullOrWhiteSpace(sourceTpl.Name) ? "MigratedDraft" : sourceTpl.Name)
                    : confirmation.TemplateName.Trim(),
                Page = new PageSetup
                {
                    LabelWidthMm = confirmation.LabelWidthMm,
                    LabelHeightMm = confirmation.LabelHeightMm,
                    Columns = 1,
                    ColumnGapMm = 0,
                    RowGapMm = 0
                },
                CalibrationOffset = new PrintOffset { OffsetXMm = 0, OffsetYMm = 0 },
                Fields = sourceTpl.Fields
                    .Where(f => f != null)
                    .Select(f => new TemplateField
                    {
                        Id = f.Id,
                        DisplayName = f.DisplayName,
                        SourceType = f.SourceType,
                        SdkFieldName = f.SdkFieldName,
                        IsRequired = f.IsRequired,
                        FixedLength = f.FixedLength,
                        DateTimeFormat = f.DateTimeFormat
                    })
                    .ToList(),
                Elements = sourceTpl.Elements.Where(e => e != null).ToList()
            };

            if (confirmation.IncludeSerialField)
            {
                var serialName = string.IsNullOrWhiteSpace(confirmation.SerialFieldName)
                    ? "SN"
                    : confirmation.SerialFieldName.Trim();
                var existingSerial = tpl.Fields.FirstOrDefault(f =>
                    string.Equals(f.DisplayName, serialName, StringComparison.OrdinalIgnoreCase) ||
                    f.SourceType == FieldSourceType.SerialNumber);

                var rule = new SerialRule
                {
                    Prefix = confirmation.SerialPrefix ?? string.Empty,
                    Suffix = confirmation.SerialSuffix ?? string.Empty,
                    DigitLength = confirmation.SerialDigitLength,
                    InitialStart = confirmation.ConfirmedFirstSerialStart
                };

                if (existingSerial != null)
                {
                    existingSerial.SourceType = FieldSourceType.SerialNumber;
                    existingSerial.SerialRule = rule;
                }
                else
                {
                    tpl.Fields.Add(new TemplateField
                    {
                        Id = "f_sn_migrated",
                        DisplayName = serialName,
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = rule
                    });
                }
            }

            var loaded = new LoadedTemplate
            {
                Manifest = new TemplateManifest { TemplateId = tpl.TemplateId },
                Template = tpl,
                RuntimeState = new TemplateRuntimeState
                {
                    LastManualValues = new Dictionary<string, string>(
                        report.DraftResult.DraftTemplate.RuntimeState.LastManualValues,
                        StringComparer.Ordinal)
                }
            };

            return new MigrationDraftBuildResult(true, loaded, null);
        }

        private static string? FindLocalBarTenderSdkAssembly()
        {
            var candidates = new[]
            {
                @"C:\Program Files\Seagull\BarTender Suite\SDK\Assemblies\Seagull.BarTender.Print.dll",
                @"C:\Program Files (x86)\Seagull\BarTender Suite\SDK\Assemblies\Seagull.BarTender.Print.dll"
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        private static bool HasBarTenderBinaryHeader(string filePath)
        {
            try
            {
                var header = new byte[64];
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var read = fs.Read(header, 0, header.Length);
                if (read < 16) return false;
                var ascii = Encoding.ASCII.GetString(header, 0, read);
                return ascii.IndexOf("Bar Tender Format File", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryAnalyzeBtwWithLocalBarTenderSdk(
            string sourceBtwPath,
            out BtwMigrationDraftResult? draftResult,
            out string? summaryNote)
        {
            draftResult = null;
            summaryNote = null;

            var sdkDll = FindLocalBarTenderSdkAssembly();
            if (string.IsNullOrWhiteSpace(sdkDll) || !HasBarTenderBinaryHeader(sourceBtwPath))
            {
                return false;
            }

            var workDir = Path.Combine(Path.GetTempPath(), "albl_btw_import_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(workDir);
                // Strictly copy to an isolated temp file; NEVER open or touch the original .btw file in BarTender
                var tempBtw = Path.Combine(workDir, "copy.btw");
                var respXml = Path.Combine(workDir, "btxml-response.xml");
                var metaTxt = Path.Combine(workDir, "meta.txt");
                var outPdf = Path.Combine(workDir, "virtual-out.pdf");
                var scriptPs1 = Path.Combine(workDir, "probe.ps1");

                File.Copy(sourceBtwPath, tempBtw, overwrite: true);

                var psScript = $@"
$ErrorActionPreference = 'Stop'
Add-Type -Path '{sdkDll.Replace("'", "''")}'
$engine = New-Object Seagull.BarTender.Print.Engine($true)
try {{
    $doc = $engine.Documents.Open('{tempBtw.Replace("'", "''")}')
    $metaLines = New-Object System.Collections.Generic.List[string]
    $metaLines.Add('PAGE|' + $doc.PageSetup.LabelWidth + '|' + $doc.PageSetup.LabelHeight)
    foreach ($s in $doc.SubStrings) {{
        $n = [string]$s.Name
        $v = ([string]$s.Value) -replace ""`r|`n"", ' '
        if (-not [string]::IsNullOrWhiteSpace($n)) {{
            $metaLines.Add('FIELD|' + $n + '|' + $v)
        }}
    }}
    [System.IO.File]::WriteAllLines('{metaTxt.Replace("'", "''")}', $metaLines, [System.Text.Encoding]::UTF8)

    $xmlScript = @""
<?xml version=""1.0"" encoding=""utf-8""?>
<XMLScript Version=""2.0"">
  <Command Name=""AutoLabelReadOnlyImport"">
    <Print ReturnPrintData=""true"" ReturnSummary=""true"" ReturnLabelData=""true"">
      <Format>{tempBtw}</Format>
      <PrintSetup>
        <Printer>Microsoft Print to PDF</Printer>
        <PrintToFile>true</PrintToFile>
        <PrintToFileName>{outPdf}</PrintToFileName>
        <EnablePrompting>false</EnablePrompting>
      </PrintSetup>
    </Print>
  </Command>
</XMLScript>
""@
    $resp = $engine.XMLScript($xmlScript, [Seagull.BarTender.Print.XMLSourceType]::ScriptString)
    if (-not [string]::IsNullOrWhiteSpace($resp)) {{
        $respUtf8 = $resp -replace 'encoding=""utf-16""', 'encoding=""utf-8""'
        [System.IO.File]::WriteAllText('{respXml.Replace("'", "''")}', $respUtf8, [System.Text.Encoding]::UTF8)
    }}
    $doc.Close([Seagull.BarTender.Print.SaveOptions]::DoNotSaveChanges)
}} finally {{
    $engine.Stop([Seagull.BarTender.Print.SaveOptions]::DoNotSaveChanges)
    $engine.Dispose()
}}
";
                File.WriteAllText(scriptPs1, psScript, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPs1}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var proc = Process.Start(psi);
                if (proc == null) return false;
                if (!proc.WaitForExit(30000))
                {
                    try { proc.Kill(); } catch { }
                    return false;
                }

                double pageW = 80.0;
                double pageH = 50.0;
                var sdkFields = new List<(string Name, string Value)>();

                if (File.Exists(metaTxt))
                {
                    foreach (var line in File.ReadAllLines(metaTxt, Encoding.UTF8))
                    {
                        var parts = line.Split(new[] { '|' }, 3);
                        if (parts.Length >= 3 && parts[0] == "PAGE")
                        {
                            if (double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var w) && w > 0)
                            {
                                pageW = Math.Round(w, 2, MidpointRounding.AwayFromZero);
                            }
                            if (double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var h) && h > 0)
                            {
                                pageH = Math.Round(h, 2, MidpointRounding.AwayFromZero);
                            }
                        }
                        else if (parts.Length >= 2 && parts[0] == "FIELD")
                        {
                            var name = parts[1].Trim();
                            var val = parts.Length >= 3 ? parts[2] : string.Empty;
                            if (!string.IsNullOrWhiteSpace(name))
                            {
                                sdkFields.Add((name, val));
                            }
                        }
                    }
                }

                BtwMigrationDraftResult result;
                if (File.Exists(respXml))
                {
                    var analyzer = new BtwXmlMigrationAnalyzer();
                    result = analyzer.AnalyzeBtxmlResponseFile(respXml, pageW, pageH);
                    result.SourceFileName = Path.GetFileName(sourceBtwPath);
                    result.DraftTemplate.Template.Name = Path.GetFileNameWithoutExtension(sourceBtwPath);
                    if (pageW > 0 && pageH > 0)
                    {
                        result.DraftTemplate.Template.Page.LabelWidthMm = pageW;
                        result.DraftTemplate.Template.Page.LabelHeightMm = pageH;
                    }
                }
                else if (sdkFields.Count > 0)
                {
                    result = new BtwMigrationDraftResult
                    {
                        SourceFileName = Path.GetFileName(sourceBtwPath),
                        DraftTemplate = new LoadedTemplate
                        {
                            Template = new LabelTemplate
                            {
                                Name = Path.GetFileNameWithoutExtension(sourceBtwPath),
                                Page = new PageSetup { LabelWidthMm = pageW, LabelHeightMm = pageH, Columns = 1 }
                            }
                        }
                    };
                }
                else
                {
                    return false;
                }

                // Merge any SDK named substrings not already added from BTXML objects, and seed sample values for instant preview
                var existingFieldNames = new HashSet<string>(
                    result.ExtractedNamedDataSources,
                    StringComparer.OrdinalIgnoreCase);
                foreach (var (name, val) in sdkFields)
                {
                    var fieldId = "f_" + name.ToLowerInvariant();
                    if (existingFieldNames.Add(name))
                    {
                        result.ExtractedNamedDataSources.Add(name);
                        result.DraftTemplate.Template.Fields.Add(new TemplateField
                        {
                            Id = fieldId,
                            DisplayName = name,
                            SourceType = FieldSourceType.ManualInput,
                            SdkFieldName = name
                        });
                    }
                    if (!string.IsNullOrEmpty(val) &&
                        !result.DraftTemplate.RuntimeState.LastManualValues.ContainsKey(fieldId))
                    {
                        result.DraftTemplate.RuntimeState.LastManualValues[fieldId] = val;
                    }
                }

                draftResult = result;
                summaryNote = $"已通过本机 BarTender 2016 SDK 只读副本提取：尺寸 {pageW:0.##}×{pageH:0.##} mm、{result.ExtractedNamedDataSources.Count} 个命名数据源、{result.TextObjectCount} 个文字对象、{result.BarcodeObjectCount} 个条码对象；请在设计器中微调位置/字体并确认首批起始号。";
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(workDir))
                    {
                        Directory.Delete(workDir, recursive: true);
                    }
                }
                catch
                {
                    // Best-effort temp cleanup
                }
            }
        }

        public static async Task<bool> SaveDraftAsync(
            ILabelTemplateRepository repository,
            ITemplateLockProvider lockProvider,
            string outputAlblPath,
            LoadedTemplate draft,
            string sourcePath,
            CancellationToken ct = default)
        {
            if (repository == null) throw new ArgumentNullException(nameof(repository));
            if (lockProvider == null) throw new ArgumentNullException(nameof(lockProvider));
            if (draft == null) throw new ArgumentNullException(nameof(draft));
            if (string.IsNullOrWhiteSpace(outputAlblPath))
            {
                throw new AutoLabelException(AutoLabelErrorCode.TemplateCorrupted, "输出 .albl 草稿路径不能为空。");
            }

            if (!string.IsNullOrWhiteSpace(sourcePath) &&
                string.Equals(Path.GetFullPath(outputAlblPath), Path.GetFullPath(sourcePath), StringComparison.OrdinalIgnoreCase))
            {
                throw new AutoLabelException(AutoLabelErrorCode.TemplateCorrupted, "禁止覆盖原始迁移样本文件，请选择新的 .albl 输出路径。");
            }

            using var targetLock = await lockProvider.AcquireAsync(outputAlblPath, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            await repository.SaveTemplateAsync(outputAlblPath, draft, ct: ct).ConfigureAwait(false);
            return true;
        }

        public static string ComputeFileSha256ReadOnly(string filePath)
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(fs));
        }

        public static bool TryParsePositiveDouble(string? text, out double value)
        {
            value = 0;
            return !string.IsNullOrWhiteSpace(text) &&
                   double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                   double.IsFinite(value) &&
                   value > 0;
        }
    }
}
