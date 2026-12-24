using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;

namespace LabelCraft.Core.Migration
{
    public static class BarTenderParseModes
    {
        public const string Btxml = "btxml";
        public const string BarTenderSdk = "bartender_sdk";
        public const string FallbackUnparsed = "fallback_unparsed";
    }

    public sealed class BarTenderAnalysisResult
    {
        public string SourcePath { get; set; } = string.Empty;
        public string SourceFileName { get; set; } = string.Empty;
        public string SourceSha256 { get; set; } = string.Empty;
        public string ParseMode { get; set; } = BarTenderParseModes.FallbackUnparsed;
        public bool IsStructuredParsed =>
            string.Equals(ParseMode, BarTenderParseModes.Btxml, StringComparison.Ordinal) ||
            string.Equals(ParseMode, BarTenderParseModes.BarTenderSdk, StringComparison.Ordinal);
        public bool DimensionsExtracted => DraftResult != null && DraftResult.DimensionsExtracted;
        public BtwMigrationDraftResult DraftResult { get; set; } = new BtwMigrationDraftResult();
    }

    public sealed class BarTenderDraftBuildOptions
    {
        public string? TemplateName { get; set; }
        public double? LabelWidthMm { get; set; }
        public double? LabelHeightMm { get; set; }
        public bool IncludeSerialField { get; set; }
        public string? SerialFieldName { get; set; }
        public string? SerialPrefix { get; set; }
        public string? SerialSuffix { get; set; }
        public int SerialDigitLength { get; set; } = 4;
        public long InitialSerialStart { get; set; } = 1;
    }

    public sealed class BarTenderDraftBuildOutcome
    {
        public BarTenderDraftBuildOutcome(
            bool isValid,
            LoadedTemplate? draft,
            LabelCraftErrorCode errorCode,
            string? errorMessage)
        {
            IsValid = isValid;
            Draft = draft;
            ErrorCode = errorCode;
            ErrorMessage = errorMessage;
        }

        public bool IsValid { get; }
        public LoadedTemplate? Draft { get; }
        public LabelCraftErrorCode ErrorCode { get; }
        public string? ErrorMessage { get; }
    }

    public interface IBarTenderSdkProbe
    {
        bool TryAnalyzeBtw(
            Stream sourceBtwStream,
            string sourceFileName,
            out BtwMigrationDraftResult? draftResult,
            out string? summaryNote,
            string? workspaceRootToExclude = null,
            Action<string>? diagnosticLog = null);
    }

    /// <summary>
    /// Local BarTender 2016 Automation SDK read-only temporary-copy probe.
    /// Streams the verified read-only source .btw into an isolated temporary directory strictly outside the workspace,
    /// never touches the workspace or modifies the original .btw file, waits for process exit on timeout kill,
    /// and cleans up the temporary directory with retry and diagnostic logging.
    /// </summary>
    public sealed class LocalBarTender2016SdkProbe : IBarTenderSdkProbe
    {
        private const int DefaultTimeoutMs = 45000;
        private const int KillWaitTimeoutMs = 3000;
        private const int CleanupMaxAttempts = 5;
        private const int CleanupRetryDelayMs = 100;

        private readonly int _timeoutMs;
        private readonly Func<string> _primaryTempRootProvider;
        private readonly Func<string> _fallbackAppDataProvider;
        private readonly Func<string?> _sdkAssemblyResolver;
        private readonly Func<string, string, ProcessStartInfo>? _processStartInfoFactory;
        private readonly Action<string>? _onWorkDirCreated;

        public static LocalBarTender2016SdkProbe Instance { get; } = new LocalBarTender2016SdkProbe();

        public LocalBarTender2016SdkProbe(
            int timeoutMs = DefaultTimeoutMs,
            Func<string>? primaryTempRootProvider = null,
            Func<string>? fallbackAppDataProvider = null,
            Func<string?>? sdkAssemblyResolver = null,
            Func<string, string, ProcessStartInfo>? processStartInfoFactory = null,
            Action<string>? onWorkDirCreated = null)
        {
            _timeoutMs = timeoutMs > 0 ? timeoutMs : DefaultTimeoutMs;
            _primaryTempRootProvider = primaryTempRootProvider ?? Path.GetTempPath;
            _fallbackAppDataProvider = fallbackAppDataProvider ?? (() => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            _sdkAssemblyResolver = sdkAssemblyResolver ?? FindLocalBarTenderSdkAssembly;
            _processStartInfoFactory = processStartInfoFactory;
            _onWorkDirCreated = onWorkDirCreated;
        }

        public static string? FindLocalBarTenderSdkAssembly()
        {
            var candidates = new[]
            {
                @"C:\Program Files\Seagull\BarTender Suite\SDK\Assemblies\Seagull.BarTender.Print.dll",
                @"C:\Program Files (x86)\Seagull\BarTender Suite\SDK\Assemblies\Seagull.BarTender.Print.dll"
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        public static bool HasBarTenderBinaryHeader(string filePath)
        {
            try
            {
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    return HasBarTenderBinaryHeader(fs);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool HasBarTenderBinaryHeader(Stream stream)
        {
            if (stream == null || !stream.CanRead) return false;
            try
            {
                var origin = stream.CanSeek ? stream.Position : 0;
                if (stream.CanSeek) stream.Position = 0;
                var header = new byte[256];
                var read = stream.Read(header, 0, header.Length);
                if (stream.CanSeek) stream.Position = origin;
                if (read < 8) return false;

                var ascii = Encoding.ASCII.GetString(header, 0, read);
                if (ascii.IndexOf("Bar Tender Format File", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }

                // UTF-16LE BarTender signature
                if (read >= 44)
                {
                    var utf16 = Encoding.Unicode.GetString(header, 0, read - (read % 2));
                    if (utf16.IndexOf("Bar Tender Format File", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }

                // OLE Compound Document header (D0 CF 11 E0 A1 B1 1A E1) used by certain BarTender versions
                if (header[0] == 0xD0 && header[1] == 0xCF && header[2] == 0x11 && header[3] == 0xE0 &&
                    header[4] == 0xA1 && header[5] == 0xB1 && header[6] == 0x1A && header[7] == 0xE1)
                {
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsPathUnderDirectory(string candidatePath, string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(directoryPath))
            {
                return false;
            }

            try
            {
                var normCandidate = NormalizeDirectoryComparisonPath(candidatePath);
                var normDir = NormalizeDirectoryComparisonPath(directoryPath);
                if (string.Equals(normCandidate, normDir, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                var dirWithSep = normDir.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                    ? normDir
                    : normDir + Path.DirectorySeparatorChar;
                return normCandidate.StartsWith(dirWithSep, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                // Fail-closed: if path normalization fails, treat as overlapping.
                return true;
            }
        }

        private static string NormalizeDirectoryComparisonPath(string path)
        {
            var full = Path.GetFullPath(path.Trim());
            var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length == 2 && trimmed[1] == ':')
            {
                return trimmed + Path.DirectorySeparatorChar;
            }

            return trimmed;
        }

        public string? ResolveIsolatedTempRoot(string? workspaceRootToExclude, Action<string>? diagnosticLog = null)
        {
            string? excludedCanonical = null;
            if (!string.IsNullOrWhiteSpace(workspaceRootToExclude))
            {
                excludedCanonical = TryResolveFinalDirectoryPath(workspaceRootToExclude!) ?? NormalizeDirectoryComparisonPath(workspaceRootToExclude!);
            }

            try
            {
                var primary = _primaryTempRootProvider();
                if (!string.IsNullOrWhiteSpace(primary))
                {
                    var primaryFull = Path.GetFullPath(primary.Trim());
                    if (IsSafeIsolatedDirectoryCandidate(primaryFull, workspaceRootToExclude, excludedCanonical, out var primaryReason))
                    {
                        return primaryFull;
                    }

                    diagnosticLog?.Invoke($"主临时目录未通过隔离校验（{primaryReason}），已自动回退至 %LocalAppData%\\LabelCraft\\temp。");
                }
            }
            catch (Exception ex)
            {
                diagnosticLog?.Invoke($"解析主临时目录失败，将尝试回退目录: {ex.GetType().Name}");
            }

            try
            {
                var localAppData = _fallbackAppDataProvider();
                if (!string.IsNullOrWhiteSpace(localAppData))
                {
                    var fallbackFull = Path.GetFullPath(Path.Combine(localAppData.Trim(), "LabelCraft", "temp"));
                    if (IsSafeIsolatedDirectoryCandidate(fallbackFull, workspaceRootToExclude, excludedCanonical, out _))
                    {
                        return fallbackFull;
                    }
                }
            }
            catch (Exception ex)
            {
                diagnosticLog?.Invoke($"解析回退临时目录失败: {ex.GetType().Name}");
            }

            diagnosticLog?.Invoke("隔离临时根目录存在重解析点或与工作区根目录重叠，已 fail-closed 拒绝启动 BarTender 探针。");
            return null;
        }

        private static bool IsSafeIsolatedDirectoryCandidate(
            string candidateFull,
            string? workspaceRootToExclude,
            string? excludedCanonical,
            out string reason,
            Func<string, string?>? finalPathResolver = null)
        {
            reason = string.Empty;
            if (HasAnyReparsePointInChain(candidateFull))
            {
                reason = "包含重解析点/目录联接";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(workspaceRootToExclude) &&
                IsPathUnderDirectory(candidateFull, workspaceRootToExclude!))
            {
                reason = "位于工作区根目录内";
                return false;
            }

            var resolver = finalPathResolver ?? TryResolveFinalDirectoryPath;
            var finalCandidate = resolver(candidateFull);
            if (string.IsNullOrWhiteSpace(finalCandidate))
            {
                reason = "无法解析物理路径";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(workspaceRootToExclude) &&
                IsPathUnderDirectory(finalCandidate!, workspaceRootToExclude!))
            {
                reason = "解析后的物理路径位于工作区根目录内";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(excludedCanonical) &&
                IsPathUnderDirectory(finalCandidate!, excludedCanonical!))
            {
                reason = "解析后的物理路径与工作区真实路径重叠";
                return false;
            }

            return true;
        }

        public static bool ValidateIsolatedDirectoryCandidateForTest(
            string candidateFull,
            string? workspaceRootToExclude,
            Func<string, string?>? finalPathResolver = null)
        {
            var excludedCanonical = string.IsNullOrWhiteSpace(workspaceRootToExclude)
                ? null
                : (TryResolveFinalDirectoryPath(workspaceRootToExclude!) ?? NormalizeDirectoryComparisonPath(workspaceRootToExclude!));
            return IsSafeIsolatedDirectoryCandidate(candidateFull, workspaceRootToExclude, excludedCanonical, out _, finalPathResolver);
        }

        private static IntPtr OpenPinnedVerifiedDirectoryHandle(
            string dirPath,
            string? workspaceRootToExclude,
            string? excludedCanonical,
            out string reason)
        {
            reason = string.Empty;
            if (HasAnyReparsePointInChain(dirPath))
            {
                reason = "包含重解析点/目录联接";
                return InvalidHandleValue;
            }

            // Open directory with FILE_LIST_DIRECTORY (0x1) and WITHOUT FILE_SHARE_DELETE so Windows kernel enforces share mode
            // and blocks external processes from deleting or renaming workDir to swap in a junction.
            var handle = CreateFileW(
                dirPath,
                0x00000001,
                FileShareRead | FileShareWrite,
                IntPtr.Zero,
                OpenExisting,
                FileFlagBackupSemantics | FileFlagOpenReparsePoint,
                IntPtr.Zero);
            if (handle == InvalidHandleValue)
            {
                reason = "无法获取目录防替换句柄";
                return InvalidHandleValue;
            }

            try
            {
                if (!GetFileInformationByHandle(handle, out var info) ||
                    (info.FileAttributes & FileAttributeDirectory) == 0 ||
                    (info.FileAttributes & FileAttributeReparsePoint) != 0)
                {
                    reason = "句柄校验为非目录或重解析点";
                    CloseHandle(handle);
                    return InvalidHandleValue;
                }

                var finalDir = TryGetFinalPathFromHandle(handle);
                if (string.IsNullOrWhiteSpace(finalDir))
                {
                    reason = "无法从目录句柄解析物理路径";
                    CloseHandle(handle);
                    return InvalidHandleValue;
                }

                if (!string.IsNullOrWhiteSpace(workspaceRootToExclude) &&
                    IsPathUnderDirectory(finalDir!, workspaceRootToExclude!))
                {
                    reason = "目录句柄物理路径位于工作区根目录内";
                    CloseHandle(handle);
                    return InvalidHandleValue;
                }

                if (!string.IsNullOrWhiteSpace(excludedCanonical) &&
                    IsPathUnderDirectory(finalDir!, excludedCanonical!))
                {
                    reason = "目录句柄物理路径与工作区真实路径重叠";
                    CloseHandle(handle);
                    return InvalidHandleValue;
                }

                return handle;
            }
            catch
            {
                CloseHandle(handle);
                reason = "目录句柄安全复验异常";
                return InvalidHandleValue;
            }
        }

        private static string? TryGetFinalPathFromHandle(IntPtr handle)
        {
            var sb = new StringBuilder(1024);
            var len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
            if (len == 0)
            {
                return null;
            }

            if (len >= sb.Capacity)
            {
                sb = new StringBuilder((int)len + 2);
                len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
                if (len == 0)
                {
                    return null;
                }
            }

            var resolved = sb.ToString();
            if (resolved.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                resolved = @"\\" + resolved.Substring(8);
            }
            else if (resolved.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                resolved = resolved.Substring(4);
            }

            return NormalizeDirectoryComparisonPath(resolved);
        }

        public static bool HasAnyReparsePointInChain(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return true;
            var current = Path.GetFullPath(fullPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            while (!string.IsNullOrEmpty(current))
            {
                var attrs = GetFileAttributesW(current);
                if (attrs != InvalidFileAttributes)
                {
                    if ((attrs & FileAttributeReparsePoint) != 0)
                    {
                        return true;
                    }
                }
                else
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err != ErrorFileNotFound && err != ErrorPathNotFound)
                    {
                        // Fail-closed on unexpected Win32 attribute error
                        return true;
                    }
                }

                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                current = parent;
            }

            return false;
        }

        private static string? TryResolveFinalDirectoryPath(string path)
        {
            try
            {
                var current = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                while (!string.IsNullOrEmpty(current) && !Directory.Exists(current))
                {
                    var parent = Path.GetDirectoryName(current);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }

                    current = parent;
                }

                if (string.IsNullOrEmpty(current) || !Directory.Exists(current))
                {
                    return null;
                }

                var handle = CreateFileW(
                    current,
                    0,
                    FileShareRead | FileShareWrite | FileShareDelete,
                    IntPtr.Zero,
                    OpenExisting,
                    FileFlagBackupSemantics,
                    IntPtr.Zero);
                if (handle == InvalidHandleValue)
                {
                    return null;
                }

                try
                {
                    var sb = new StringBuilder(1024);
                    var len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
                    if (len == 0)
                    {
                        return null;
                    }

                    if (len >= sb.Capacity)
                    {
                        sb = new StringBuilder((int)len + 2);
                        len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
                        if (len == 0)
                        {
                            return null;
                        }
                    }

                    var resolved = sb.ToString();
                    if (resolved.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                    {
                        resolved = @"\\" + resolved.Substring(8);
                    }
                    else if (resolved.StartsWith(@"\\?\", StringComparison.Ordinal))
                    {
                        resolved = resolved.Substring(4);
                    }

                    return NormalizeDirectoryComparisonPath(resolved);
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
            catch
            {
                return null;
            }
        }

        private const uint InvalidFileAttributes = 0xFFFFFFFF;
        private const uint FileAttributeDirectory = 0x00000010;
        private const uint FileAttributeReparsePoint = 0x00000400;
        private const int ErrorFileNotFound = 2;
        private const int ErrorPathNotFound = 3;
        private const uint FileShareRead = 0x00000001;
        private const uint FileShareWrite = 0x00000002;
        private const uint FileShareDelete = 0x00000004;
        private const uint OpenExisting = 3;
        private const uint FileFlagBackupSemantics = 0x02000000;
        private const uint FileFlagOpenReparsePoint = 0x00200000;
        private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleFileInformation
        {
            public uint FileAttributes;
            public uint CreationTimeLow;
            public uint CreationTimeHigh;
            public uint LastAccessTimeLow;
            public uint LastAccessTimeHigh;
            public uint LastWriteTimeLow;
            public uint LastWriteTimeHigh;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(
            IntPtr hFile,
            out ByHandleFileInformation lpFileInformation);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFileAttributesW(string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(
            IntPtr hFile,
            StringBuilder lpszFilePath,
            uint cchFilePath,
            uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        public bool TryAnalyzeBtw(
            Stream sourceBtwStream,
            string sourceFileName,
            out BtwMigrationDraftResult? draftResult,
            out string? summaryNote,
            string? workspaceRootToExclude = null,
            Action<string>? diagnosticLog = null)
        {
            draftResult = null;
            summaryNote = null;

            if (sourceBtwStream == null || !sourceBtwStream.CanRead)
            {
                return false;
            }

            var sdkDll = _sdkAssemblyResolver();
            if (string.IsNullOrWhiteSpace(sdkDll))
            {
                diagnosticLog?.Invoke("本机未检测到 BarTender 2016 Automation SDK（Seagull.BarTender.Print.dll）。");
                return false;
            }

            if (!HasBarTenderBinaryHeader(sourceBtwStream))
            {
                diagnosticLog?.Invoke("文件头不符合 BarTender 二进制格式特征，已跳过本机 BarTender SDK 探针。");
                return false;
            }

            var tempRoot = ResolveIsolatedTempRoot(workspaceRootToExclude, diagnosticLog);
            if (string.IsNullOrWhiteSpace(tempRoot))
            {
                return false;
            }

            var workDir = Path.Combine(tempRoot!, "albl_btw_import_" + Guid.NewGuid().ToString("N"));
            if (!string.IsNullOrWhiteSpace(workspaceRootToExclude) &&
                IsPathUnderDirectory(workDir, workspaceRootToExclude!))
            {
                diagnosticLog?.Invoke("隔离临时工作目录位于工作区根目录内，已 fail-closed 拒绝启动 BarTender 探针。");
                return false;
            }

            var safeFileName = string.IsNullOrWhiteSpace(sourceFileName) ? "copy.btw" : Path.GetFileName(sourceFileName);
            var workDirPinHandle = InvalidHandleValue;

            try
            {
                Directory.CreateDirectory(workDir);
                var excludedCanonical = string.IsNullOrWhiteSpace(workspaceRootToExclude)
                    ? null
                    : (TryResolveFinalDirectoryPath(workspaceRootToExclude!) ?? NormalizeDirectoryComparisonPath(workspaceRootToExclude!));
                workDirPinHandle = OpenPinnedVerifiedDirectoryHandle(workDir, workspaceRootToExclude, excludedCanonical, out var workDirReason);
                if (workDirPinHandle == InvalidHandleValue)
                {
                    diagnosticLog?.Invoke($"创建的探针临时目录未通过句柄隔离复验（{workDirReason}），已中止写入。");
                    return false;
                }

                _onWorkDirCreated?.Invoke(workDir);

                // Strictly stream-copy from the already-verified read-only handle into an isolated temp directory outside the workspace.
                var tempBtw = Path.Combine(workDir, "copy.btw");
                var respXml = Path.Combine(workDir, "btxml-response.xml");
                var btxmlErrTxt = Path.Combine(workDir, "btxml-error.txt");
                var metaTxt = Path.Combine(workDir, "meta.txt");
                var layoutEmf = Path.Combine(workDir, "layout.emf");
                var outPdf = Path.Combine(workDir, "virtual-out.pdf");
                var scriptPs1 = Path.Combine(workDir, "probe.ps1");

                if (sourceBtwStream.CanSeek)
                {
                    sourceBtwStream.Position = 0;
                }
                using (var dst = new FileStream(tempBtw, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    sourceBtwStream.CopyTo(dst);
                }

                ProcessStartInfo psi;
                if (_processStartInfoFactory != null)
                {
                    psi = _processStartInfoFactory(workDir, tempBtw);
                }
                else
                {
                    var escapedTempBtwXml = SecurityElement.Escape(tempBtw) ?? tempBtw;
                    var escapedOutPdfXml = SecurityElement.Escape(outPdf) ?? outPdf;

                    var psScript = $@"
$ErrorActionPreference = 'Stop'
Add-Type -Path '{sdkDll!.Replace("'", "''")}'
$engine = New-Object Seagull.BarTender.Print.Engine($true)
$doc = $null
try {{
    $doc = $engine.Documents.Open('{tempBtw.Replace("'", "''")}')
    $metaLines = New-Object System.Collections.Generic.List[string]
    $unitsStr = ''
    try {{ $unitsStr = [string]$doc.PageSetup.Units }} catch {{ $unitsStr = '' }}
    $metaLines.Add('PAGE|' + $doc.PageSetup.LabelWidth + '|' + $doc.PageSetup.LabelHeight + '|' + $unitsStr)
    foreach ($s in $doc.SubStrings) {{
        $n = [string]$s.Name
        $v = ([string]$s.Value) -replace ""`r|`n"", ' '
        if (-not [string]::IsNullOrWhiteSpace($n)) {{
            $metaLines.Add('FIELD|' + $n + '|' + $v)
        }}
    }}
    [System.IO.File]::WriteAllLines('{metaTxt.Replace("'", "''")}', $metaLines, [System.Text.Encoding]::UTF8)

    # Export 300 DPI EMF vector snapshot for exact object coordinates, fonts, styles and barcode HRI visibility.
    try {{
        $doc.ExportImageToFile('{layoutEmf.Replace("'", "''")}', [Seagull.BarTender.Print.ImageType]::EMF, [Seagull.BarTender.Print.ColorDepth]::ColorDepth24bit, (New-Object Seagull.BarTender.Print.Resolution(300)), [Seagull.BarTender.Print.OverwriteOptions]::Overwrite) | Out-Null
    }} catch {{ }}

    # Close opened document before XMLScript opens the same file to avoid handle/lock conflicts.
    $doc.Close([Seagull.BarTender.Print.SaveOptions]::DoNotSaveChanges)
    $doc = $null

    $printerName = 'Microsoft Print to PDF'
    try {{
        $printers = New-Object Seagull.BarTender.Print.Printers
        $hasPdf = $false
        $fallbackPrinter = $null
        foreach ($p in $printers) {{
            if ($p.PrinterName -eq 'Microsoft Print to PDF') {{ $hasPdf = $true; break }}
            if (-not $fallbackPrinter -and $p.IsDefault) {{ $fallbackPrinter = $p.PrinterName }}
        }}
        if (-not $hasPdf) {{
            if ($fallbackPrinter) {{ $printerName = $fallbackPrinter }}
            elseif ($printers.Count -gt 0) {{ $printerName = $printers[0].PrinterName }}
        }}
    }} catch {{ }}

    $escapedPrinterXml = [System.Security.SecurityElement]::Escape($printerName)
    $xmlScript = @""
<?xml version=""1.0"" encoding=""utf-8""?>
<XMLScript Version=""2.0"">
  <Command Name=""LabelCraftReadOnlyImport"">
    <Print ReturnPrintData=""true"" ReturnSummary=""true"" ReturnLabelData=""true"">
      <Format>{escapedTempBtwXml}</Format>
      <PrintSetup>
        <Printer>$escapedPrinterXml</Printer>
        <PrintToFile>true</PrintToFile>
        <PrintToFileName>{escapedOutPdfXml}</PrintToFileName>
        <EnablePrompting>false</EnablePrompting>
      </PrintSetup>
    </Print>
  </Command>
</XMLScript>
""@
    try {{
        $resp = $engine.XMLScript($xmlScript, [Seagull.BarTender.Print.XMLSourceType]::ScriptString)
        if (-not [string]::IsNullOrWhiteSpace($resp)) {{
            $respUtf8 = $resp -replace 'encoding=""utf-16""', 'encoding=""utf-8""'
            [System.IO.File]::WriteAllText('{respXml.Replace("'", "''")}', $respUtf8, [System.Text.Encoding]::UTF8)
        }}
    }} catch {{
        [System.IO.File]::WriteAllText('{btxmlErrTxt.Replace("'", "''")}', ($_.Exception.Message), [System.Text.Encoding]::UTF8)
    }}
}} finally {{
    if ($doc -ne $null) {{
        try {{ $doc.Close([Seagull.BarTender.Print.SaveOptions]::DoNotSaveChanges) }} catch {{ }}
    }}
    try {{ $engine.Stop([Seagull.BarTender.Print.SaveOptions]::DoNotSaveChanges) }} catch {{ }}
    try {{ $engine.Dispose() }} catch {{ }}
}}
";
                    File.WriteAllText(scriptPs1, psScript, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

                    psi = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPs1}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                }

                var stderrBuffer = new StringBuilder();
                using (var proc = Process.Start(psi))
                {
                    if (proc == null) return false;
                    if (psi.RedirectStandardOutput)
                    {
                        proc.OutputDataReceived += (_, _) => { };
                        proc.BeginOutputReadLine();
                    }
                    if (psi.RedirectStandardError)
                    {
                        proc.ErrorDataReceived += (_, e) =>
                        {
                            if (!string.IsNullOrWhiteSpace(e.Data) && stderrBuffer.Length < 512)
                            {
                                if (stderrBuffer.Length > 0) stderrBuffer.Append(' ');
                                stderrBuffer.Append(e.Data.Trim());
                            }
                        };
                        proc.BeginErrorReadLine();
                    }

                    if (!proc.WaitForExit(_timeoutMs))
                    {
                        try
                        {
                            proc.Kill();
                        }
                        catch (Exception killEx)
                        {
                            diagnosticLog?.Invoke($"BarTender 探针超时终止失败: {killEx.GetType().Name}");
                        }

                        try
                        {
                            if (!proc.WaitForExit(KillWaitTimeoutMs))
                            {
                                diagnosticLog?.Invoke($"BarTender 探针强杀后在 {KillWaitTimeoutMs}ms 内未完全退出。");
                            }
                        }
                        catch (Exception waitEx)
                        {
                            diagnosticLog?.Invoke($"BarTender 探针等待退出失败: {waitEx.GetType().Name}");
                        }

                        diagnosticLog?.Invoke($"BarTender 探针执行超时（{_timeoutMs}ms），已中止并降级。");
                        return false;
                    }

                    // Ensure async output/error handlers flush
                    proc.WaitForExit();
                    if (proc.ExitCode != 0)
                    {
                        var errSummary = stderrBuffer.Length > 0
                            ? $"（退出码 {proc.ExitCode}）"
                            : $"（退出码 {proc.ExitCode}）";
                        diagnosticLog?.Invoke($"BarTender 探针进程异常退出{errSummary}，将尝试读取已提取结果或降级。");
                    }
                }

                double pageW = BarTenderTemplateMigrationService.DefaultDraftLabelWidthMm;
                double pageH = BarTenderTemplateMigrationService.DefaultDraftLabelHeightMm;
                bool sdkWidthExtracted = false;
                bool sdkHeightExtracted = false;
                var sdkFields = new List<(string Name, string Value)>();

                if (File.Exists(metaTxt))
                {
                    foreach (var line in File.ReadAllLines(metaTxt, Encoding.UTF8))
                    {
                        if (line.StartsWith("PAGE|", StringComparison.Ordinal))
                        {
                            var parts = line.Split(new[] { '|' }, 4);
                            var unitFactor = 1.0;
                            if (parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[3]))
                            {
                                var u = parts[3].Trim();
                                if (u.IndexOf("Inch", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    unitFactor = 25.4;
                                }
                                else if (u.IndexOf("Centimeter", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    unitFactor = 10.0;
                                }
                            }

                            if (parts.Length >= 3)
                            {
                                if (double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var w) &&
                                    BarTenderTemplateMigrationService.IsFinitePositive(w))
                                {
                                    pageW = Math.Round(w * unitFactor, 2, MidpointRounding.AwayFromZero);
                                    sdkWidthExtracted = true;
                                }
                                if (double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var h) &&
                                    BarTenderTemplateMigrationService.IsFinitePositive(h))
                                {
                                    pageH = Math.Round(h * unitFactor, 2, MidpointRounding.AwayFromZero);
                                    sdkHeightExtracted = true;
                                }
                            }
                        }
                        else if (line.StartsWith("FIELD|", StringComparison.Ordinal))
                        {
                            var parts = line.Split(new[] { '|' }, 3);
                            if (parts.Length >= 2)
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
                }

                string? btxmlErrorNote = null;
                if (File.Exists(btxmlErrTxt))
                {
                    try
                    {
                        var rawErr = File.ReadAllText(btxmlErrTxt, Encoding.UTF8).Trim();
                        if (!string.IsNullOrWhiteSpace(rawErr))
                        {
                            btxmlErrorNote = rawErr.Length > 200 ? rawErr.Substring(0, 200) + "..." : rawErr;
                        }
                    }
                    catch
                    {
                        // Ignore diagnostic read failure
                    }
                }

                var sdkDimsExtracted = sdkWidthExtracted && sdkHeightExtracted;
                EmfLayoutExtractionResult? emfLayout = null;
                if (File.Exists(layoutEmf))
                {
                    try
                    {
                        emfLayout = BtwEmfLayoutExtractor.ExtractFromFile(layoutEmf, pageW, pageH, 300.0);
                    }
                    catch (Exception emfEx)
                    {
                        diagnosticLog?.Invoke($"BarTender EMF 布局解析失败，已回退默认排版: {emfEx.GetType().Name}");
                    }
                }

                BtwMigrationDraftResult result;
                if (File.Exists(respXml))
                {
                    var analyzer = new BtwXmlMigrationAnalyzer();
                    result = analyzer.AnalyzeBtxmlResponseFile(
                        respXml,
                        pageW,
                        pageH,
                        presetDimensionsExtracted: sdkDimsExtracted,
                        emfLayout: emfLayout,
                        reconstructDynamicBindings: false);
                    result.SourceFileName = safeFileName;
                    result.DraftTemplate.Template.Name = Path.GetFileNameWithoutExtension(safeFileName);
                    if (sdkDimsExtracted)
                    {
                        result.DraftTemplate.Template.Page.LabelWidthMm = pageW;
                        result.DraftTemplate.Template.Page.LabelHeightMm = pageH;
                        result.DimensionsExtracted = true;
                    }
                }
                else if (sdkFields.Count > 0 || sdkDimsExtracted)
                {
                    result = new BtwMigrationDraftResult
                    {
                        SourceFileName = safeFileName,
                        DimensionsExtracted = sdkDimsExtracted,
                        DraftTemplate = new LoadedTemplate
                        {
                            Template = new LabelTemplate
                            {
                                Name = Path.GetFileNameWithoutExtension(safeFileName),
                                Page = new PageSetup { LabelWidthMm = pageW, LabelHeightMm = pageH, Columns = 1 }
                            }
                        }
                    };
                }
                else
                {
                    diagnosticLog?.Invoke("BarTender 探针未产出 BTXML 响应或页面/字段元数据，已降级。");
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(btxmlErrorNote))
                {
                    result.Risks.Add(new MigrationRiskItem
                    {
                        ObjectName = safeFileName,
                        RiskType = "BtxmlExportFallback",
                        Description = $"BTXML 对象结构导出未成功（已自动回退至 SDK 字段与页面尺寸提取）：{btxmlErrorNote}"
                    });
                }

                // Merge any SDK named substrings not already added from BTXML objects, and seed sample values for preview
                var existingFieldNames = new HashSet<string>(
                    result.ExtractedNamedDataSources,
                    StringComparer.OrdinalIgnoreCase);
                foreach (var item in sdkFields)
                {
                    var fieldId = "f_" + item.Name.ToLowerInvariant();
                    if (existingFieldNames.Add(item.Name))
                    {
                        result.ExtractedNamedDataSources.Add(item.Name);
                        result.DraftTemplate.Template.Fields.Add(new TemplateField
                        {
                            Id = fieldId,
                            DisplayName = item.Name,
                            SourceType = FieldSourceType.ManualInput,
                            SdkFieldName = item.Name,
                            DefaultValue = string.IsNullOrEmpty(item.Value) ? null : item.Value
                        });
                    }
                    else if (!string.IsNullOrEmpty(item.Value))
                    {
                        var existing = result.DraftTemplate.Template.Fields.FirstOrDefault(
                            f => string.Equals(f.Id, fieldId, StringComparison.OrdinalIgnoreCase));
                        if (existing != null && string.IsNullOrEmpty(existing.DefaultValue))
                        {
                            existing.DefaultValue = item.Value;
                        }
                    }

                    if (!string.IsNullOrEmpty(item.Value) &&
                        !result.DraftTemplate.RuntimeState.LastManualValues.ContainsKey(fieldId))
                    {
                        result.DraftTemplate.RuntimeState.LastManualValues[fieldId] = item.Value;
                    }
                }

                // Re-run dynamic variable binding reconstruction after SDK-only named fields (e.g. PN) are merged
                BtwXmlMigrationAnalyzer.ReconstructDynamicVariableBindings(result);

                // If BTXML yielded zero canvas elements (e.g., printer/database error) but SDK extracted named fields,
                // synthesize starter TextElements so the generated draft is never silently blank.
                if (result.DraftTemplate.Template.Elements.Count == 0 &&
                    result.DraftTemplate.Template.Fields.Count > 0)
                {
                    var effW = result.DraftTemplate.Template.Page.LabelWidthMm;
                    var effH = result.DraftTemplate.Template.Page.LabelHeightMm;
                    var maxColWidth = Math.Max(20.0, (effW / 2.0) - 4.0);
                    var elW = Math.Min(36.0, maxColWidth);
                    const double elH = 4.5;
                    double xCursor = 3.0;
                    double yCursor = 3.0;

                    foreach (var field in result.DraftTemplate.Template.Fields)
                    {
                        if (yCursor + elH > effH - 2.0 && xCursor < effW / 2.0)
                        {
                            xCursor = Math.Round((effW / 2.0) + 2.0, 2);
                            yCursor = 3.0;
                        }

                        result.DraftTemplate.Template.Elements.Add(new TextElement
                        {
                            XMm = xCursor,
                            YMm = yCursor,
                            WidthMm = elW,
                            HeightMm = elH,
                            FontFamily = "Arial",
                            FontSizePt = 8,
                            Segments = new List<DataSegment>
                            {
                                DataSegment.Fixed($"{field.DisplayName}: "),
                                DataSegment.Field(field.Id)
                            }
                        });
                        result.TextObjectCount++;
                        yCursor = Math.Round(yCursor + elH + 1.2, 2);
                    }

                    result.Risks.Add(new MigrationRiskItem
                    {
                        ObjectName = safeFileName,
                        RiskType = "SdkFallbackLayout",
                        Description = $"未能从 BTXML 提取到画布对象，已按 SDK 识别的 {result.DraftTemplate.Template.Fields.Count} 个命名数据源自动生成基础文本占位元素，请在设计器中调整版式并补全条码/图形。"
                    });
                }

                draftResult = result;
                var sizeNote = result.DimensionsExtracted
                    ? $"尺寸 {result.DraftTemplate.Template.Page.LabelWidthMm:0.##}×{result.DraftTemplate.Template.Page.LabelHeightMm:0.##} mm"
                    : "尺寸未提取（草稿默认 80×50 mm）";
                var layoutNote = result.LayoutExtracted
                    ? "并已还原对象坐标、字体/字号与条码可读文字格式"
                    : "（未提取到矢量布局，已按默认流式排版放置）";
                summaryNote = $"已通过本机 BarTender 2016 SDK 只读副本提取：{sizeNote}、{result.ExtractedNamedDataSources.Count} 个命名数据源、{result.TextObjectCount} 个文字对象、{result.BarcodeObjectCount} 个条码对象，{layoutNote}；请在设计器中复核并确认首批起始号。";
                return true;
            }
            catch (Exception ex)
            {
                diagnosticLog?.Invoke($"BarTender 探针执行异常，已降级: {ex.GetType().Name}");
                return false;
            }
            finally
            {
                if (workDirPinHandle != InvalidHandleValue)
                {
                    CloseHandle(workDirPinHandle);
                    workDirPinHandle = InvalidHandleValue;
                }

                CleanupWorkDirectoryWithRetry(workDir, diagnosticLog);
            }
        }

        private static void CleanupWorkDirectoryWithRetry(string workDir, Action<string>? diagnosticLog)
        {
            if (string.IsNullOrWhiteSpace(workDir) || !Directory.Exists(workDir))
            {
                return;
            }

            Exception? lastException = null;
            for (var attempt = 1; attempt <= CleanupMaxAttempts; attempt++)
            {
                try
                {
                    if (!Directory.Exists(workDir))
                    {
                        return;
                    }

                    Directory.Delete(workDir, recursive: true);
                    if (!Directory.Exists(workDir))
                    {
                        return;
                    }
                }
                catch (DirectoryNotFoundException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    lastException = ex;
                }

                if (attempt < CleanupMaxAttempts)
                {
                    Thread.Sleep(CleanupRetryDelayMs);
                }
            }

            if (Directory.Exists(workDir))
            {
                diagnosticLog?.Invoke(
                    $"BarTender 探针隔离临时目录清理失败（已重试 {CleanupMaxAttempts} 次）: {lastException?.GetType().Name ?? "DirectoryStillExists"}");
            }
        }
    }

    /// <summary>
    /// Shared UI-free BarTender template read-only analysis and .albl draft builder (netstandard2.0).
    /// Used by both Desktop MigrationWizardService (UI-07) and LabelCraft.Mcp (T3.8 / REQ-MCP-06).
    /// </summary>
    public static class BarTenderTemplateMigrationService
    {
        public const double DefaultDraftLabelWidthMm = 80.0;
        public const double DefaultDraftLabelHeightMm = 50.0;

        public static BarTenderAnalysisResult AnalyzeReadOnly(
            string sourceFilePath,
            IBarTenderSdkProbe? sdkProbe = null,
            string? workspaceRootToExclude = null,
            Action<string>? diagnosticLog = null)
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateNotFound,
                    "指定的 BarTender 迁移源文件不存在或无法访问。");
            }

            using (var fs = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                return AnalyzeReadOnly(fs, sourceFilePath, sdkProbe, workspaceRootToExclude, diagnosticLog);
            }
        }

        public static BarTenderAnalysisResult AnalyzeReadOnly(
            Stream sourceStream,
            string sourcePathOrFileName,
            IBarTenderSdkProbe? sdkProbe = null,
            string? workspaceRootToExclude = null,
            Action<string>? diagnosticLog = null)
        {
            if (sourceStream == null || !sourceStream.CanRead)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateNotFound,
                    "指定的 BarTender 迁移源文件流不可读。");
            }

            Stream workingStream = sourceStream;
            MemoryStream? bufferedStream = null;
            if (!sourceStream.CanSeek)
            {
                bufferedStream = new MemoryStream();
                sourceStream.CopyTo(bufferedStream);
                bufferedStream.Position = 0;
                workingStream = bufferedStream;
            }

            try
            {
                var sha256 = ComputeStreamSha256(workingStream);
                workingStream.Position = 0;

                var safeSourcePath = sourcePathOrFileName ?? string.Empty;
                var ext = Path.GetExtension(safeSourcePath);
                var fileName = Path.GetFileName(safeSourcePath);
                if (string.IsNullOrWhiteSpace(fileName))
                {
                    fileName = "source" + ext;
                }

                if (string.Equals(ext, ".xml", StringComparison.OrdinalIgnoreCase))
                {
                    BtwMigrationDraftResult draftResult;
                    try
                    {
                        var analyzer = new BtwXmlMigrationAnalyzer();
                        draftResult = analyzer.AnalyzeBtxmlResponseStream(
                            workingStream,
                            fileName,
                            DefaultDraftLabelWidthMm,
                            DefaultDraftLabelHeightMm,
                            presetDimensionsExtracted: false);
                    }
                    catch (XmlException)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TemplateCorrupted,
                            "BTXML 文件内容损坏或不是有效的 XML 格式。");
                    }

                    draftResult.Risks.Add(new MigrationRiskItem
                    {
                        ObjectName = fileName,
                        RiskType = "LayoutAndSerialManualReview",
                        Description = "BTXML 仅辅助提取命名数据源与对象结构，尺寸/坐标与旧流水号含义须由人工对照实样核实并确认首批起始号。"
                    });

                    return new BarTenderAnalysisResult
                    {
                        SourcePath = safeSourcePath,
                        SourceFileName = fileName,
                        SourceSha256 = sha256,
                        ParseMode = BarTenderParseModes.Btxml,
                        DraftResult = draftResult
                    };
                }

                var probeDiagnostics = new List<string>();
                Action<string> combinedDiag = msg =>
                {
                    if (!string.IsNullOrWhiteSpace(msg))
                    {
                        probeDiagnostics.Add(msg);
                    }
                    diagnosticLog?.Invoke(msg);
                };

                var probe = sdkProbe ?? LocalBarTender2016SdkProbe.Instance;
                if (string.Equals(ext, ".btw", StringComparison.OrdinalIgnoreCase) &&
                    probe.TryAnalyzeBtw(workingStream, fileName, out var btDraft, out var btNote, workspaceRootToExclude, combinedDiag) &&
                    btDraft != null)
                {
                    btDraft.Risks.Add(new MigrationRiskItem
                    {
                        ObjectName = fileName,
                        RiskType = "LayoutAndSerialManualReview",
                        Description = string.IsNullOrWhiteSpace(btNote)
                            ? "已通过本机 BarTender 2016 SDK 只读副本提取命名数据源、文本/条码对象与页面尺寸；对象精确坐标、字体与旧流水号规则须在设计器中人工核对并确认首批起始号。"
                            : btNote!
                    });

                    return new BarTenderAnalysisResult
                    {
                        SourcePath = safeSourcePath,
                        SourceFileName = fileName,
                        SourceSha256 = sha256,
                        ParseMode = BarTenderParseModes.BarTenderSdk,
                        DraftResult = btDraft
                    };
                }

                // Raw .btw binary without BarTender 2016 SDK/BTXML engine: fail-honest, never fabricate extraction or source dimensions.
                var fallbackDraft = new BtwMigrationDraftResult
                {
                    SourceFileName = fileName,
                    DimensionsExtracted = false,
                    DraftTemplate = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = Path.GetFileNameWithoutExtension(fileName),
                            Page = new PageSetup
                            {
                                LabelWidthMm = DefaultDraftLabelWidthMm,
                                LabelHeightMm = DefaultDraftLabelHeightMm,
                                Columns = 1
                            }
                        }
                    }
                };
                var diagSuffix = probeDiagnostics.Count > 0
                    ? $"（诊断：{string.Join("；", probeDiagnostics.Distinct())}）"
                    : string.Empty;
                fallbackDraft.Risks.Add(new MigrationRiskItem
                {
                    ObjectName = fileName,
                    RiskType = "BinaryBtwRequiresBarTender",
                    Description = $"原始 .btw 为二进制格式，当前环境未能通过 BarTender 2016 导出 BTXML，无法可靠自动提取版式、尺寸与字段{diagSuffix}；请在已安装 BarTender 2016 的机器导出 BTXML 副本，或先在向导/参数中显式指定尺寸与首批起始号、生成草稿后再到设计器补全其余字段与版式。"
                });

                return new BarTenderAnalysisResult
                {
                    SourcePath = safeSourcePath,
                    SourceFileName = fileName,
                    SourceSha256 = sha256,
                    ParseMode = BarTenderParseModes.FallbackUnparsed,
                    DraftResult = fallbackDraft
                };
            }
            finally
            {
                bufferedStream?.Dispose();
            }
        }

        public static BarTenderDraftBuildOutcome BuildDraft(
            BarTenderAnalysisResult? analysis,
            BarTenderDraftBuildOptions? options = null)
        {
            if (analysis == null)
            {
                return new BarTenderDraftBuildOutcome(
                    false,
                    null,
                    LabelCraftErrorCode.InvalidArgument,
                    "请先选择并分析 BarTender 样本副本（.xml 或 .btw）。");
            }

            var opt = options ?? new BarTenderDraftBuildOptions();
            var sourceTpl = analysis.DraftResult.DraftTemplate.Template;

            var labelWidthMm = opt.LabelWidthMm ?? sourceTpl.Page.LabelWidthMm;
            var labelHeightMm = opt.LabelHeightMm ?? sourceTpl.Page.LabelHeightMm;

            if (!IsFinitePositive(labelWidthMm) || !IsFinitePositive(labelHeightMm))
            {
                return new BarTenderDraftBuildOutcome(
                    false,
                    null,
                    LabelCraftErrorCode.InvalidArgument,
                    "标签宽度与高度必须为大于 0 的有效数值（mm）。");
            }

            if (opt.IncludeSerialField)
            {
                if (opt.SerialDigitLength < 1 || opt.SerialDigitLength > 18)
                {
                    return new BarTenderDraftBuildOutcome(
                        false,
                        null,
                        LabelCraftErrorCode.InvalidArgument,
                        "流水号数字位数必须在 1 到 18 之间。");
                }

                var maxVal = BatchDataExpander.ComputeMaxSerialValue(opt.SerialDigitLength);
                if (opt.InitialSerialStart < 0 || opt.InitialSerialStart > maxVal)
                {
                    return new BarTenderDraftBuildOutcome(
                        false,
                        null,
                        LabelCraftErrorCode.SerialLimitExceeded,
                        $"已确认的首批起始号超出 {opt.SerialDigitLength} 位数字范围（0 ~ {maxVal}）。");
                }
            }

            // Build fresh draft template (does not mutate analysis.DraftResult in place)
            var tpl = new LabelTemplate
            {
                Name = string.IsNullOrWhiteSpace(opt.TemplateName)
                    ? (string.IsNullOrWhiteSpace(sourceTpl.Name) ? "MigratedDraft" : sourceTpl.Name)
                    : opt.TemplateName!.Trim(),
                Page = new PageSetup
                {
                    LabelWidthMm = labelWidthMm,
                    LabelHeightMm = labelHeightMm,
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
                        DefaultValue = f.DefaultValue,
                        DateTimeFormat = f.DateTimeFormat,
                        SerialRule = f.SerialRule == null
                            ? null
                            : new SerialRule
                            {
                                Prefix = f.SerialRule.Prefix,
                                Suffix = f.SerialRule.Suffix,
                                DigitLength = f.SerialRule.DigitLength,
                                InitialStart = f.SerialRule.InitialStart,
                                Step = f.SerialRule.Step,
                                DisableZeroPadding = f.SerialRule.DisableZeroPadding,
                                ResetPolicy = f.SerialRule.ResetPolicy
                            }
                    })
                    .ToList(),
                Elements = sourceTpl.Elements.Where(e => e != null).ToList()
            };

            if (opt.IncludeSerialField)
            {
                var serialName = string.IsNullOrWhiteSpace(opt.SerialFieldName)
                    ? "SN"
                    : opt.SerialFieldName!.Trim();
                var existingSerial = tpl.Fields.FirstOrDefault(f =>
                    string.Equals(f.DisplayName, serialName, StringComparison.OrdinalIgnoreCase) ||
                    f.SourceType == FieldSourceType.SerialNumber);

                var rule = new SerialRule
                {
                    Prefix = opt.SerialPrefix ?? string.Empty,
                    Suffix = opt.SerialSuffix ?? string.Empty,
                    DigitLength = opt.SerialDigitLength,
                    InitialStart = opt.InitialSerialStart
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
                        analysis.DraftResult.DraftTemplate.RuntimeState.LastManualValues,
                        StringComparer.Ordinal)
                }
            };

            return new BarTenderDraftBuildOutcome(true, loaded, LabelCraftErrorCode.None, null);
        }

        public static string ComputeFileSha256ReadOnly(string filePath)
        {
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                return ComputeStreamSha256(fs);
            }
        }

        public static string ComputeStreamSha256(Stream stream)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            if (stream.CanSeek)
            {
                stream.Position = 0;
            }
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(stream);
                return BitConverter.ToString(hash).Replace("-", string.Empty);
            }
        }

        public static bool IsFinitePositive(double value) =>
            !double.IsNaN(value) && !double.IsInfinity(value) && value > 0;
    }
}
