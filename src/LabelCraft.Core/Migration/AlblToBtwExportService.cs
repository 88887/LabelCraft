using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;

namespace LabelCraft.Core.Migration
{
    /// <summary>
    /// Supported BarTender target document compatibility versions for .albl -> .btw export (ADR-0008 / REQ-MIG-02).
    /// Values match verified BarTender 2016 R3 ActiveX COM IBtFormat.SaveAsVersion integers:
    /// 1100 -> CompatibleVersion=2016 R1 (ArchiveVersion=88734);
    /// 1010 -> CompatibleVersion=10.1 (ArchiveVersion=88634).
    /// </summary>
    public enum BarTenderTargetVersion
    {
        Version2016R1 = 1100,
        Version10_1 = 1010
    }

    public static class BarTenderTargetVersionExtensions
    {
        public static string ToProtocolToken(this BarTenderTargetVersion version) => version switch
        {
            BarTenderTargetVersion.Version2016R1 => "2016R1",
            BarTenderTargetVersion.Version10_1 => "10.1",
            _ => throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "不支持的 BarTender 目标版本。")
        };

        public static string ToCompatibleVersionLabel(this BarTenderTargetVersion version) => version switch
        {
            BarTenderTargetVersion.Version2016R1 => "2016 R1",
            BarTenderTargetVersion.Version10_1 => "10.1",
            _ => throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "不支持的 BarTender 目标版本。")
        };

        public static bool TryParse(string? value, out BarTenderTargetVersion version)
        {
            version = BarTenderTargetVersion.Version2016R1;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            var normalized = value!.Trim();
            if (string.Equals(normalized, "2016R1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalized, "2016 R1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalized, "1100", StringComparison.OrdinalIgnoreCase))
            {
                version = BarTenderTargetVersion.Version2016R1;
                return true;
            }

            if (string.Equals(normalized, "10.1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalized, "1010", StringComparison.OrdinalIgnoreCase))
            {
                version = BarTenderTargetVersion.Version10_1;
                return true;
            }

            return false;
        }
    }

    public sealed class AlblToBtwExportOptions
    {
        public const int DefaultRenderDpi = 300;
        public const int MinRenderDpi = 72;
        public const int MaxRenderDpi = 1200;

        public BarTenderTargetVersion TargetVersion { get; set; } = BarTenderTargetVersion.Version2016R1;
        public int RenderDpi { get; set; } = DefaultRenderDpi;
        public bool Overwrite { get; set; }
        public bool ExportSpecJson { get; set; }
        public string? SeedBtwPath { get; set; }
        public string? WorkspaceRootToExclude { get; set; }
        public IReadOnlyDictionary<string, string>? FieldValues { get; set; }
    }

    public sealed class AlblToBtwExportResult
    {
        public string OutputBtwPath { get; set; } = string.Empty;
        public string OutputSha256 { get; set; } = string.Empty;
        public BarTenderTargetVersion TargetVersion { get; set; } = BarTenderTargetVersion.Version2016R1;
        public BarTenderTargetVersion RequestedTargetVersion { get; set; } = BarTenderTargetVersion.Version2016R1;
        public string ActualFormatVersionLabel { get; set; } = "10.1";
        public string CompatibleVersionLabel { get; set; } = "10.1";
        public int RenderDpi { get; set; } = AlblToBtwExportOptions.DefaultRenderDpi;
        public double LabelWidthMm { get; set; }
        public double LabelHeightMm { get; set; }
        public int Columns { get; set; } = 1;
        public double ColumnGapMm { get; set; }
        public double RowGapMm { get; set; }
        public string? SpecJsonPath { get; set; }
        public bool IsStaticRasterImageOnly { get; set; }
        public List<string> Warnings { get; } = new List<string>();
    }

    public sealed class BarTenderBtwExportCommand
    {
        public LoadedTemplate? LoadedTemplate { get; set; }
        public IReadOnlyDictionary<string, string>? FieldValues { get; set; }
        public byte[] RenderedPngBytes { get; set; } = Array.Empty<byte>();
        public double LabelWidthMm { get; set; }
        public double LabelHeightMm { get; set; }
        public int Columns { get; set; } = 1;
        public double ColumnGapMm { get; set; }
        public double RowGapMm { get; set; }
        public BarTenderTargetVersion TargetVersion { get; set; } = BarTenderTargetVersion.Version2016R1;
        public string? SeedBtwPath { get; set; }
        public string? WorkspaceRootToExclude { get; set; }
    }

    public sealed class BarTenderBtwExportOutcome
    {
        public BarTenderBtwExportOutcome(
            bool succeeded,
            byte[]? btwBytes,
            LabelCraftErrorCode errorCode,
            string? errorMessage,
            IReadOnlyList<string>? warnings = null)
        {
            Succeeded = succeeded;
            BtwBytes = btwBytes;
            ErrorCode = errorCode;
            ErrorMessage = errorMessage;
            Warnings = warnings ?? Array.Empty<string>();
        }

        public bool Succeeded { get; }
        public byte[]? BtwBytes { get; }
        public LabelCraftErrorCode ErrorCode { get; }
        public string? ErrorMessage { get; }
        public IReadOnlyList<string> Warnings { get; }
    }

    public interface IBarTenderBtwExporter
    {
        BarTenderBtwExportOutcome ExportFromRenderedPng(
            BarTenderBtwExportCommand command,
            Action<string>? diagnosticLog = null);
    }

    /// <summary>
    /// Pure managed PNG pHYs DPI metadata injector (netstandard2.0).
    /// Ensures BarTender COM imports rendered PNG at exact physical dimensions (e.g., 300 DPI = 11811 px/m).
    /// </summary>
    public static class PngDpiMetadataInjector
    {
        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        private static readonly uint[] CrcTable = BuildCrcTable();

        public static byte[] InjectDpi(byte[] pngBytes, int dpi)
        {
            if (pngBytes == null || pngBytes.Length < 33)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InternalError, "渲染得到的 PNG 图像无效，无法写入分辨率元数据。");
            }
            if (dpi <= 0)
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "导出分辨率必须大于 0。");
            }

            for (int i = 0; i < PngSignature.Length; i++)
            {
                if (pngBytes[i] != PngSignature[i])
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InternalError, "渲染输出不是合法的 PNG 格式。");
                }
            }

            var ppm = (uint)Math.Max(1, Math.Round(dpi / 0.0254, MidpointRounding.AwayFromZero));
            var physChunk = BuildPhysChunk(ppm, ppm);

            using (var ms = new MemoryStream(pngBytes.Length + physChunk.Length))
            {
                ms.Write(PngSignature, 0, PngSignature.Length);
                var offset = PngSignature.Length;
                var physWritten = false;

                while (offset + 12 <= pngBytes.Length)
                {
                    var length = ReadBigEndianUInt32(pngBytes, offset);
                    var totalChunkLen = 12L + length;
                    if (offset + totalChunkLen > pngBytes.Length)
                    {
                        throw new LabelCraftException(LabelCraftErrorCode.InternalError, "PNG 数据块结构损坏，无法导出。");
                    }

                    var chunkType = Encoding.ASCII.GetString(pngBytes, offset + 4, 4);
                    if (string.Equals(chunkType, "pHYs", StringComparison.Ordinal))
                    {
                        // Replace existing pHYs chunk
                        if (!physWritten)
                        {
                            ms.Write(physChunk, 0, physChunk.Length);
                            physWritten = true;
                        }
                    }
                    else
                    {
                        ms.Write(pngBytes, offset, (int)totalChunkLen);
                        if (!physWritten && string.Equals(chunkType, "IHDR", StringComparison.Ordinal))
                        {
                            ms.Write(physChunk, 0, physChunk.Length);
                            physWritten = true;
                        }
                    }

                    offset += (int)totalChunkLen;
                }

                return ms.ToArray();
            }
        }

        public static bool TryReadDpi(byte[] pngBytes, out int dpiX, out int dpiY)
        {
            dpiX = 0;
            dpiY = 0;
            if (pngBytes == null || pngBytes.Length < 33) return false;
            for (int i = 0; i < PngSignature.Length; i++)
            {
                if (pngBytes[i] != PngSignature[i]) return false;
            }

            var offset = PngSignature.Length;
            while (offset + 12 <= pngBytes.Length)
            {
                var length = ReadBigEndianUInt32(pngBytes, offset);
                if (offset + 12L + length > pngBytes.Length) return false;
                var chunkType = Encoding.ASCII.GetString(pngBytes, offset + 4, 4);
                if (string.Equals(chunkType, "pHYs", StringComparison.Ordinal) && length == 9)
                {
                    var ppmX = ReadBigEndianUInt32(pngBytes, offset + 8);
                    var ppmY = ReadBigEndianUInt32(pngBytes, offset + 12);
                    var unit = pngBytes[offset + 16];
                    if (unit == 1)
                    {
                        dpiX = (int)Math.Round(ppmX * 0.0254, MidpointRounding.AwayFromZero);
                        dpiY = (int)Math.Round(ppmY * 0.0254, MidpointRounding.AwayFromZero);
                        return true;
                    }
                }
                offset += (int)(12L + length);
            }

            return false;
        }

        private static byte[] BuildPhysChunk(uint ppmX, uint ppmY)
        {
            // Length (4) + Type "pHYs" (4) + Data (9: ppmX, ppmY, unit=1 meter) + CRC (4) = 21 bytes
            var chunk = new byte[21];
            WriteBigEndianUInt32(chunk, 0, 9);
            chunk[4] = (byte)'p';
            chunk[5] = (byte)'H';
            chunk[6] = (byte)'Y';
            chunk[7] = (byte)'s';
            WriteBigEndianUInt32(chunk, 8, ppmX);
            WriteBigEndianUInt32(chunk, 12, ppmY);
            chunk[16] = 1; // meters
            var crc = ComputeCrc32(chunk, 4, 13);
            WriteBigEndianUInt32(chunk, 17, crc);
            return chunk;
        }

        private static uint ReadBigEndianUInt32(byte[] buf, int offset) =>
            ((uint)buf[offset] << 24) |
            ((uint)buf[offset + 1] << 16) |
            ((uint)buf[offset + 2] << 8) |
            buf[offset + 3];

        private static void WriteBigEndianUInt32(byte[] buf, int offset, uint value)
        {
            buf[offset] = (byte)((value >> 24) & 0xFF);
            buf[offset + 1] = (byte)((value >> 16) & 0xFF);
            buf[offset + 2] = (byte)((value >> 8) & 0xFF);
            buf[offset + 3] = (byte)(value & 0xFF);
        }

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                var c = n;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                }
                table[n] = c;
            }
            return table;
        }

        private static uint ComputeCrc32(byte[] buf, int offset, int length)
        {
            var c = 0xFFFFFFFFu;
            for (int i = 0; i < length; i++)
            {
                c = CrcTable[(c ^ buf[offset + i]) & 0xFF] ^ (c >> 8);
            }
            return c ^ 0xFFFFFFFFu;
        }
    }

    /// <summary>
    /// Local BarTender 2016 Automation COM exporter (ADR-0008 / REQ-MIG-02).
    /// Runs in an isolated out-of-workspace temporary directory, copies a verified read-only single-picture seed .btw,
    /// invokes BarTender ActiveX COM via headless cscript.exe to apply PageSetup, PicturePath (embedded on save),
    /// SaveAsVersion (1100 = 2016 R1 / 1010 = 10.1), and SaveAs, then reads back the verified .btw bytes and cleans up.
    /// </summary>
    public sealed class LocalBarTender2016ComExporter : IBarTenderBtwExporter
    {
        public const string DefaultSeedFileName = "BarTenderPictureSeed.btw";
        private const int DefaultTimeoutMs = 45000;
        private const int KillWaitTimeoutMs = 3000;
        private const int CleanupMaxAttempts = 5;
        private const int CleanupRetryDelayMs = 100;

        private readonly int _timeoutMs;
        private readonly Func<string?> _barTenderExeResolver;
        private readonly Func<string?, string?> _seedPathResolver;
        private readonly Func<string?, Action<string>?, string?> _isolatedTempRootResolver;
        private readonly Func<string, string, ProcessStartInfo>? _processStartInfoFactory;
        private readonly Action<string>? _onWorkDirCreated;

        public static LocalBarTender2016ComExporter Instance { get; } = new LocalBarTender2016ComExporter();

        public LocalBarTender2016ComExporter(
            int timeoutMs = DefaultTimeoutMs,
            Func<string?>? barTenderExeResolver = null,
            Func<string?, string?>? seedPathResolver = null,
            Func<string?, Action<string>?, string?>? isolatedTempRootResolver = null,
            Func<string, string, ProcessStartInfo>? processStartInfoFactory = null,
            Action<string>? onWorkDirCreated = null)
        {
            _timeoutMs = timeoutMs > 0 ? timeoutMs : DefaultTimeoutMs;
            _barTenderExeResolver = barTenderExeResolver ?? FindLocalBarTenderExecutable;
            _seedPathResolver = seedPathResolver ?? ResolveSeedBtwPath;
            _isolatedTempRootResolver = isolatedTempRootResolver ?? ((exclude, log) => LocalBarTender2016SdkProbe.Instance.ResolveIsolatedTempRoot(exclude, log));
            _processStartInfoFactory = processStartInfoFactory;
            _onWorkDirCreated = onWorkDirCreated;
        }

        public static string? FindLocalBarTenderExecutable()
        {
            var candidates = new[]
            {
                @"C:\Program Files\Seagull\BarTender Suite\bartend.exe",
                @"C:\Program Files (x86)\Seagull\BarTender Suite\bartend.exe"
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        public static string? ResolveSeedBtwPath(string? explicitSeedPath = null)
        {
            if (!string.IsNullOrWhiteSpace(explicitSeedPath))
            {
                var full = Path.GetFullPath(explicitSeedPath!.Trim());
                return File.Exists(full) ? full : null;
            }

            var envPath = Environment.GetEnvironmentVariable("LABELCRAFT_BARTENDER_SEED_BTW");
            if (!string.IsNullOrWhiteSpace(envPath))
            {
                var fullEnv = Path.GetFullPath(envPath.Trim());
                if (File.Exists(fullEnv)) return fullEnv;
            }

            var candidates = new List<string>();
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!string.IsNullOrWhiteSpace(baseDir))
            {
                candidates.Add(Path.Combine(baseDir, "Assets", DefaultSeedFileName));
                candidates.Add(Path.Combine(baseDir, DefaultSeedFileName));
            }

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                candidates.Add(Path.Combine(localAppData, "LabelCraft", DefaultSeedFileName));
            }

            return candidates.FirstOrDefault(File.Exists);
        }

        public BarTenderBtwExportOutcome ExportFromRenderedPng(
            BarTenderBtwExportCommand command,
            Action<string>? diagnosticLog = null)
        {
            if (command == null)
            {
                return new BarTenderBtwExportOutcome(false, null, LabelCraftErrorCode.InvalidArgument, "导出命令不能为空。");
            }

            if (command.RenderedPngBytes == null || command.RenderedPngBytes.Length < 33)
            {
                return new BarTenderBtwExportOutcome(false, null, LabelCraftErrorCode.InternalError, "待导出的渲染底图无效。");
            }

            if (!Enum.IsDefined(typeof(BarTenderTargetVersion), command.TargetVersion))
            {
                return new BarTenderBtwExportOutcome(false, null, LabelCraftErrorCode.InvalidArgument, "不支持的 BarTender 目标版本。");
            }

            var btExe = _barTenderExeResolver();
            if (string.IsNullOrWhiteSpace(btExe))
            {
                diagnosticLog?.Invoke("本机未检测到 BarTender 2016，已 fail-closed 拒绝导出 .btw。");
                return new BarTenderBtwExportOutcome(
                    false,
                    null,
                    LabelCraftErrorCode.InternalError,
                    "未检测到本机 BarTender 2016 环境，无法生成 .btw 文件。请安装并授权 BarTender 2016 后重试。");
            }

            var seedPath = _seedPathResolver(command.SeedBtwPath);
            if (string.IsNullOrWhiteSpace(seedPath) || !File.Exists(seedPath))
            {
                diagnosticLog?.Invoke("未找到合法的单图种子模板 BarTenderPictureSeed.btw，已 fail-closed 拒绝导出。");
                return new BarTenderBtwExportOutcome(
                    false,
                    null,
                    LabelCraftErrorCode.TemplateNotFound,
                    $"未找到 BarTender 单图种子模板（{DefaultSeedFileName}）。请在 BarTender 2016 中新建空白标签、添加 1 个图片对象并保存为 {DefaultSeedFileName} 放入程序 Assets 目录或用户配置目录。");
            }

            if (LocalBarTender2016SdkProbe.HasAnyReparsePointInChain(seedPath!))
            {
                diagnosticLog?.Invoke("单图种子模板路径包含重解析点或符号链接，已 fail-closed 拒绝。");
                return new BarTenderBtwExportOutcome(
                    false,
                    null,
                    LabelCraftErrorCode.TemplateCorrupted,
                    "BarTender 单图种子模板路径未通过安全校验，已拒绝导出。");
            }

            if (!LocalBarTender2016SdkProbe.HasBarTenderBinaryHeader(seedPath!))
            {
                diagnosticLog?.Invoke("单图种子模板文件头不符合 BarTender 二进制特征，已 fail-closed 拒绝。");
                return new BarTenderBtwExportOutcome(
                    false,
                    null,
                    LabelCraftErrorCode.TemplateCorrupted,
                    "BarTender 单图种子模板格式无效或已损坏，无法导出 .btw。");
            }

            var tempRoot = _isolatedTempRootResolver(command.WorkspaceRootToExclude, diagnosticLog);
            if (string.IsNullOrWhiteSpace(tempRoot))
            {
                return new BarTenderBtwExportOutcome(
                    false,
                    null,
                    LabelCraftErrorCode.InternalError,
                    "无法创建安全的隔离临时目录，已拒绝启动 BarTender 导出。");
            }

            var workDir = Path.Combine(tempRoot!, "albl_btw_export_" + Guid.NewGuid().ToString("N"));
            if (!string.IsNullOrWhiteSpace(command.WorkspaceRootToExclude) &&
                LocalBarTender2016SdkProbe.IsPathUnderDirectory(workDir, command.WorkspaceRootToExclude!))
            {
                diagnosticLog?.Invoke("导出隔离临时目录落入工作区根目录内，已 fail-closed 拒绝。");
                return new BarTenderBtwExportOutcome(
                    false,
                    null,
                    LabelCraftErrorCode.InternalError,
                    "导出隔离临时目录未通过安全校验，已拒绝启动 BarTender 导出。");
            }

            try
            {
                Directory.CreateDirectory(workDir);
                _onWorkDirCreated?.Invoke(workDir);

                var tempSeed = Path.Combine(workDir, "seed.btw");
                var tempPng = Path.Combine(workDir, "canvas.png");
                var tempOutBtw = Path.Combine(workDir, "output.btw");
                var statusTxt = Path.Combine(workDir, "status.txt");
                var vbsPath = Path.Combine(workDir, "export.vbs");

                // Read-only copy of seed .btw into isolated temp dir; never touch original seed.
                using (var src = new FileStream(seedPath!, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var dst = new FileStream(tempSeed, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    src.CopyTo(dst);
                }

                File.WriteAllBytes(tempPng, command.RenderedPngBytes);

                ProcessStartInfo psi;
                if (_processStartInfoFactory != null)
                {
                    psi = _processStartInfoFactory(workDir, tempOutBtw);
                }
                else
                {
                    var vbs = BuildComExportVbScript(
                        tempSeed,
                        tempPng,
                        tempOutBtw,
                        statusTxt,
                        command);
                    File.WriteAllText(vbsPath, vbs, Encoding.Default);

                    psi = new ProcessStartInfo
                    {
                        FileName = "cscript.exe",
                        Arguments = $"//Nologo //B \"{vbsPath}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                }

                using (var proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        return new BarTenderBtwExportOutcome(false, null, LabelCraftErrorCode.InternalError, "无法启动 BarTender 导出子进程。");
                    }

                    if (psi.RedirectStandardOutput)
                    {
                        proc.OutputDataReceived += (_, _) => { };
                        proc.BeginOutputReadLine();
                    }
                    if (psi.RedirectStandardError)
                    {
                        proc.ErrorDataReceived += (_, _) => { };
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
                            diagnosticLog?.Invoke($"BarTender 导出脚本超时终止失败: {killEx.GetType().Name}");
                        }

                        try
                        {
                            if (!proc.WaitForExit(KillWaitTimeoutMs))
                            {
                                diagnosticLog?.Invoke($"BarTender 导出脚本强杀后在 {KillWaitTimeoutMs}ms 内未完全退出。");
                            }
                        }
                        catch (Exception waitEx)
                        {
                            diagnosticLog?.Invoke($"BarTender 导出脚本等待退出失败: {waitEx.GetType().Name}");
                        }

                        // Strictly terminate only the child script process we launched (aligned with LocalBarTender2016SdkProbe
                        // and project boundary "do not interfere with bartend.exe"). Never kill bartend.exe by PID.
                        diagnosticLog?.Invoke($"BarTender COM 导出子进程超时（{_timeoutMs}ms），已中止脚本进程并尝试清理隔离目录（不干预外部 bartend.exe 进程）。");
                        return new BarTenderBtwExportOutcome(
                            false,
                            null,
                            LabelCraftErrorCode.InternalError,
                            "BarTender 导出超时，请检查本机 BarTender 授权状态或是否被系统弹窗阻塞。");
                    }

                    proc.WaitForExit();
                    if (proc.ExitCode != 0)
                    {
                        var detailCode = ReadSanitizedStatusCode(statusTxt);
                        diagnosticLog?.Invoke($"BarTender COM 导出子进程退出失败（code={proc.ExitCode}, status={detailCode}）。");
                        return new BarTenderBtwExportOutcome(
                            false,
                            null,
                            LabelCraftErrorCode.InternalError,
                            MapSubprocessErrorMessage(detailCode));
                    }
                }

                if (!File.Exists(tempOutBtw))
                {
                    return new BarTenderBtwExportOutcome(false, null, LabelCraftErrorCode.InternalError, "BarTender 未生成目标 .btw 文件。");
                }

                var outBytes = File.ReadAllBytes(tempOutBtw);
                using (var ms = new MemoryStream(outBytes, writable: false))
                {
                    if (!LocalBarTender2016SdkProbe.HasBarTenderBinaryHeader(ms))
                    {
                        return new BarTenderBtwExportOutcome(false, null, LabelCraftErrorCode.InternalError, "生成的 .btw 文件头校验失败，已中止输出。");
                    }
                }

                var expectedCompatibleToken = $"CompatibleVersion={command.TargetVersion.ToCompatibleVersionLabel()}";
                var headAscii = Encoding.ASCII.GetString(outBytes, 0, Math.Min(512, outBytes.Length));
                if (headAscii.IndexOf(expectedCompatibleToken, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    diagnosticLog?.Invoke($"生成的 .btw 文件头未包含期望的兼容版本标记（{expectedCompatibleToken}），已 fail-closed 拒绝。");
                    return new BarTenderBtwExportOutcome(
                        false,
                        null,
                        LabelCraftErrorCode.InternalError,
                        $"生成的 .btw 文件未匹配所选兼容版本（{command.TargetVersion.ToCompatibleVersionLabel()}），已中止输出。");
                }

                var warnings = new List<string>
                {
                    "已按方案 A 以 300 DPI 静态嵌入式底图生成 BarTender 文档，可在 BarTender 中直接打开与打印，但无法单独双击编辑原始文字、条码或动态数据源。"
                };

                return new BarTenderBtwExportOutcome(true, outBytes, LabelCraftErrorCode.None, null, warnings);
            }
            catch (LabelCraftException ex)
            {
                return new BarTenderBtwExportOutcome(false, null, ex.ErrorCode, ex.Message);
            }
            catch (Exception ex)
            {
                diagnosticLog?.Invoke($"BarTender COM 导出发生异常：{ex.GetType().Name}");
                return new BarTenderBtwExportOutcome(
                    false,
                    null,
                    LabelCraftErrorCode.InternalError,
                    "调用本机 BarTender 导出 .btw 失败，请检查 BarTender 2016 安装与授权状态。");
            }
            finally
            {
                TryDeleteDirectoryWithRetry(workDir, diagnosticLog);
            }
        }

        internal static string BuildComExportVbScript(
            string seedBtwPath,
            string canvasPngPath,
            string outputBtwPath,
            string statusTxtPath,
            BarTenderBtwExportCommand cmd)
        {
            var cols = Math.Max(1, cmd.Columns);
            var colGap = Math.Max(0.0, cmd.ColumnGapMm);
            var rowGap = Math.Max(0.0, cmd.RowGapMm);
            var totalWidth = cols <= 1 ? cmd.LabelWidthMm : (cmd.LabelWidthMm * cols) + (colGap * (cols - 1));
            var totalHeight = cmd.LabelHeightMm;
            var saveAsVersion = (int)cmd.TargetVersion;

            string Fmt(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
            string Esc(string s) => s.Replace("\"", "\"\"");

            return $@"On Error Resume Next
Dim fso, btApp, fmt, obj, i, pic
Set fso = CreateObject(""Scripting.FileSystemObject"")

Sub WriteStatus(code)
    On Error Resume Next
    Dim ts
    Set ts = fso.CreateTextFile(""{Esc(statusTxtPath)}"", True)
    ts.WriteLine code
    ts.Close
End Sub

Set btApp = CreateObject(""BarTender.Application"")
If Err.Number <> 0 Or btApp Is Nothing Then
    WriteStatus ""COM_UNAVAILABLE""
    WScript.Quit 10
End If

btApp.Visible = False
Set fmt = btApp.Formats.Open(""{Esc(seedBtwPath)}"", False, """")
If Err.Number <> 0 Or fmt Is Nothing Then
    WriteStatus ""SEED_OPEN_FAILED""
    btApp.Quit 1
    WScript.Quit 11
End If

fmt.MeasurementUnits = 3 ' btUnitsMillimeters
fmt.PageSetup.PaperWidth(3) = {Fmt(totalWidth)}
fmt.PageSetup.PaperHeight(3) = {Fmt(totalHeight)}
fmt.PageSetup.MarginLeft(3) = 0
fmt.PageSetup.MarginRight(3) = 0
fmt.PageSetup.MarginTop(3) = 0
fmt.PageSetup.MarginBottom(3) = 0
fmt.PageSetup.LabelColumns = {cols}
fmt.PageSetup.LabelRows = 1
If {cols} > 1 Then
    fmt.PageSetup.LabelGapManual = True
    fmt.PageSetup.LabelGapHorizontal(3) = {Fmt(colGap)}
End If
If {Fmt(rowGap)} > 0 Then
    fmt.PageSetup.LabelGapManual = True
    fmt.PageSetup.LabelGapVertical(3) = {Fmt(rowGap)}
End If
fmt.PageSetup.LabelSizeManual = True
fmt.PageSetup.LabelWidth(3) = {Fmt(cmd.LabelWidthMm)}
fmt.PageSetup.LabelHeight(3) = {Fmt(cmd.LabelHeightMm)}
If Err.Number <> 0 Then
    WriteStatus ""PAGESETUP_FAILED""
    fmt.Close 1
    btApp.Quit 1
    WScript.Quit 12
End If

Set pic = Nothing
For i = 1 To fmt.Objects.Count
    Set obj = fmt.Objects.Item(i)
    If obj.Type = 6 And pic Is Nothing Then
        Set pic = obj
        pic.PicturePath = ""{Esc(canvasPngPath)}""
        pic.PreserveAspectRatio = False
        pic.PercentWidth = 100
        pic.PercentHeight = 100
        pic.X = 0
        pic.Y = 0
    Else
        obj.DoNotPrint = True
    End If
Next

If pic Is Nothing Then
    WriteStatus ""SEED_NO_PICTURE""
    fmt.Close 1
    btApp.Quit 1
    WScript.Quit 13
End If

If Err.Number <> 0 Then
    WriteStatus ""PICTURE_UPDATE_FAILED""
    fmt.Close 1
    btApp.Quit 1
    WScript.Quit 14
End If

fmt.SaveAsVersion = {saveAsVersion}
If Err.Number <> 0 Or fmt.SaveAsVersion <> {saveAsVersion} Then
    WriteStatus ""VERSION_UNSUPPORTED""
    fmt.Close 1
    btApp.Quit 1
    WScript.Quit 15
End If

fmt.SaveAs ""{Esc(outputBtwPath)}"", True
If Err.Number <> 0 Then
    WriteStatus ""SAVEAS_FAILED""
    fmt.Close 1
    btApp.Quit 1
    WScript.Quit 16
End If

WriteStatus ""OK""
fmt.Close 1
btApp.Quit 1
WScript.Quit 0
";
        }

        private static string ReadSanitizedStatusCode(string statusTxtPath)
        {
            try
            {
                if (File.Exists(statusTxtPath))
                {
                    var line = File.ReadAllLines(statusTxtPath).FirstOrDefault()?.Trim();
                    if (!string.IsNullOrWhiteSpace(line) && line!.Length <= 40)
                    {
                        return line;
                    }
                }
            }
            catch
            {
            }
            return "UNKNOWN";
        }

        private static string MapSubprocessErrorMessage(string code) => code switch
        {
            "COM_UNAVAILABLE" => "无法连接本机 BarTender 2016 Automation COM 服务，请确认 BarTender 2016 已正确安装并授权。",
            "SEED_OPEN_FAILED" => "BarTender 无法打开单图种子模板，请检查种子文件是否损坏。",
            "SEED_NO_PICTURE" => "单图种子模板中未找到图片对象，请在 BarTender 中确保种子模板包含 1 个图片对象。",
            "PAGESETUP_FAILED" => "应用标签页面尺寸到 BarTender 文档失败，请检查标签尺寸与列数设置。",
            "PICTURE_UPDATE_FAILED" => "向 BarTender 模板写入渲染底图失败。",
            "VERSION_UNSUPPORTED" => "当前 BarTender 环境不支持所选目标兼容版本。",
            "SAVEAS_FAILED" => "BarTender 保存目标 .btw 文件失败。",
            _ => "本机 BarTender COM 导出 .btw 失败，请检查 BarTender 2016 安装与授权状态。"
        };

        private static void TryDeleteDirectoryWithRetry(string path, Action<string>? diagnosticLog)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
            for (int attempt = 1; attempt <= CleanupMaxAttempts; attempt++)
            {
                try
                {
                    Directory.Delete(path, recursive: true);
                    return;
                }
                catch
                {
                    if (attempt < CleanupMaxAttempts)
                    {
                        Thread.Sleep(CleanupRetryDelayMs);
                    }
                }
            }

            diagnosticLog?.Invoke("清理 BarTender 导出隔离临时目录失败（可能仍被外部句柄占用）。");
        }
    }

    /// <summary>
    /// UI-free .albl -> .btw export coordinator (T4.4-a / REQ-MIG-02 / ADR-0008).
    /// Read-only on source .albl (never modifies source file or advances serial state),
    /// renders 300 DPI static raster canvas via injected renderer delegate, injects PNG pHYs DPI metadata,
    /// invokes IBarTenderBtwExporter, and atomically writes target .btw (plus optional companion design spec JSON).
    /// </summary>
    public static class AlblToBtwExportService
    {
        internal static Action<string, byte[], bool>? WriteFileHookForTest { get; set; }
        internal static Action<string>? DeleteFileHookForTest { get; set; }

        public static async Task<AlblToBtwExportResult> ExportFromFileAsync(
            ILabelTemplateRepository repository,
            string sourceAlblPath,
            string outputBtwPath,
            Func<LabelTemplate, IReadOnlyDictionary<string, byte[]>?, int, IReadOnlyDictionary<string, string>?, byte[]>? renderPngProvider = null,
            AlblToBtwExportOptions? options = null,
            IBarTenderBtwExporter? exporter = null,
            Action<string>? diagnosticLog = null,
            CancellationToken ct = default)
        {
            if (repository == null) throw new ArgumentNullException(nameof(repository));
            if (string.IsNullOrWhiteSpace(sourceAlblPath))
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "源 .albl 模板路径不能为空。");
            }

            var loaded = await repository.LoadAsync(sourceAlblPath, ct).ConfigureAwait(false);
            return await ExportFromLoadedTemplateAsync(
                loaded,
                sourceAlblPath,
                outputBtwPath,
                renderPngProvider,
                options,
                exporter,
                diagnosticLog,
                ct).ConfigureAwait(false);
        }

        public static Task<AlblToBtwExportResult> ExportFromLoadedTemplateAsync(
            LoadedTemplate loaded,
            string? sourceAlblPath,
            string outputBtwPath,
            Func<LabelTemplate, IReadOnlyDictionary<string, byte[]>?, int, IReadOnlyDictionary<string, string>?, byte[]>? renderPngProvider = null,
            AlblToBtwExportOptions? options = null,
            IBarTenderBtwExporter? exporter = null,
            Action<string>? diagnosticLog = null,
            CancellationToken ct = default)
        {
            if (loaded == null || loaded.Template == null)
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "源模板内容为空，无法导出 .btw。");
            }
            if (string.IsNullOrWhiteSpace(outputBtwPath))
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "目标 .btw 输出路径不能为空。");
            }

            var opt = options ?? new AlblToBtwExportOptions();
            if (!Enum.IsDefined(typeof(BarTenderTargetVersion), opt.TargetVersion))
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "不支持的 BarTender 目标版本，仅支持 2016 R1 或 10.1。");
            }
            if (opt.RenderDpi < AlblToBtwExportOptions.MinRenderDpi || opt.RenderDpi > AlblToBtwExportOptions.MaxRenderDpi)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    $"导出分辨率必须在 {AlblToBtwExportOptions.MinRenderDpi}～{AlblToBtwExportOptions.MaxRenderDpi} DPI 之间。");
            }

            var fullOutput = Path.GetFullPath(outputBtwPath.Trim());
            if (!string.Equals(Path.GetExtension(fullOutput), ".btw", StringComparison.OrdinalIgnoreCase))
            {
                throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "目标输出文件扩展名必须为 .btw。");
            }

            if (!string.IsNullOrWhiteSpace(sourceAlblPath))
            {
                var fullSource = Path.GetFullPath(sourceAlblPath!.Trim());
                if (string.Equals(fullSource, fullOutput, StringComparison.OrdinalIgnoreCase))
                {
                    throw new LabelCraftException(LabelCraftErrorCode.InvalidArgument, "禁止将目标输出路径设为源文件本身。");
                }
            }

            if (File.Exists(fullOutput) && !opt.Overwrite)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "目标 .btw 文件已存在，默认拒绝覆盖；如需覆盖请显式允许。");
            }

            string? plannedSpecJsonPath = opt.ExportSpecJson ? BuildCompanionSpecJsonPath(fullOutput) : null;
            if (plannedSpecJsonPath != null && File.Exists(plannedSpecJsonPath) && !opt.Overwrite)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "伴随设计规格 JSON 文件已存在，默认拒绝覆盖；如需覆盖请显式允许。");
            }

            var page = loaded.Template.Page;
            if (page == null ||
                !BarTenderTemplateMigrationService.IsFinitePositive(page.LabelWidthMm) ||
                !BarTenderTemplateMigrationService.IsFinitePositive(page.LabelHeightMm))
            {
                throw new LabelCraftException(LabelCraftErrorCode.TemplateCorrupted, "源模板页面尺寸无效，无法导出 .btw。");
            }

            var columns = Math.Max(1, page.Columns);
            var colGap = double.IsNaN(page.ColumnGapMm) || double.IsInfinity(page.ColumnGapMm) || page.ColumnGapMm < 0 ? 0.0 : page.ColumnGapMm;
            var rowGap = double.IsNaN(page.RowGapMm) || double.IsInfinity(page.RowGapMm) || page.RowGapMm < 0 ? 0.0 : page.RowGapMm;

            ct.ThrowIfCancellationRequested();

            var activeExporter = exporter ?? NativeBarTenderBtwExporter.Instance;
            bool isNativeEditableExporter = activeExporter is NativeBarTenderBtwExporter;

            byte[] pngWithDpi = Array.Empty<byte>();
            if (!isNativeEditableExporter && renderPngProvider != null)
            {
                var rawPng = renderPngProvider(loaded.Template, loaded.Assets, opt.RenderDpi, opt.FieldValues);
                pngWithDpi = PngDpiMetadataInjector.InjectDpi(rawPng, opt.RenderDpi);
            }

            ct.ThrowIfCancellationRequested();

            var outcome = activeExporter.ExportFromRenderedPng(
                new BarTenderBtwExportCommand
                {
                    LoadedTemplate = loaded,
                    FieldValues = opt.FieldValues,
                    RenderedPngBytes = pngWithDpi,
                    LabelWidthMm = page.LabelWidthMm,
                    LabelHeightMm = page.LabelHeightMm,
                    Columns = columns,
                    ColumnGapMm = colGap,
                    RowGapMm = rowGap,
                    TargetVersion = opt.TargetVersion,
                    SeedBtwPath = opt.SeedBtwPath,
                    WorkspaceRootToExclude = opt.WorkspaceRootToExclude
                },
                diagnosticLog);

            if (!outcome.Succeeded || outcome.BtwBytes == null || outcome.BtwBytes.Length == 0)
            {
                throw new LabelCraftException(
                    outcome.ErrorCode != LabelCraftErrorCode.None ? outcome.ErrorCode : LabelCraftErrorCode.InternalError,
                    outcome.ErrorMessage ?? "导出 BarTender .btw 失败。");
            }

            ct.ThrowIfCancellationRequested();

            // Prepare companion spec JSON before committing either file (R1-03 / R2-01: honor Overwrite for both,
            // snapshot existing JSON so .btw write failure restores exact pre-existing JSON and leaves no mismatched pair).
            string? specJsonPath = plannedSpecJsonPath;
            byte[]? specBytes = specJsonPath != null ? BuildCompanionSpecJsonBytes(loaded.Template, opt, fullOutput) : null;
            var specExistedBefore = specJsonPath != null && File.Exists(specJsonPath);
            byte[]? originalSpecBytes = (specJsonPath != null && specExistedBefore) ? File.ReadAllBytes(specJsonPath) : null;

            if (specJsonPath != null && specBytes != null)
            {
                WriteBytesAtomically(specJsonPath, specBytes, opt.Overwrite);
            }

            try
            {
                WriteBytesAtomically(fullOutput, outcome.BtwBytes, opt.Overwrite);
            }
            catch (Exception)
            {
                if (specJsonPath != null)
                {
                    if (specExistedBefore && originalSpecBytes != null)
                    {
                        try
                        {
                            WriteBytesAtomically(specJsonPath, originalSpecBytes, overwrite: true);
                        }
                        catch (Exception)
                        {
                            diagnosticLog?.Invoke("目标 .btw 写入失败，且恢复既有伴随设计规格 JSON 失败，请人工核对伴随 JSON 文件。");
                            throw new LabelCraftException(
                                LabelCraftErrorCode.SerialStateWriteFailed,
                                "目标 .btw 写入失败，且回滚既有伴随设计规格 JSON 失败，请检查并人工恢复伴随 JSON 文件。");
                        }
                    }
                    else if (!specExistedBefore)
                    {
                        try
                        {
                            if (DeleteFileHookForTest != null)
                            {
                                DeleteFileHookForTest(specJsonPath);
                            }
                            else if (File.Exists(specJsonPath))
                            {
                                File.Delete(specJsonPath);
                            }
                        }
                        catch (Exception)
                        {
                            diagnosticLog?.Invoke("目标 .btw 写入失败，且清理新建伴随设计规格 JSON 失败，请人工清理伴随 JSON 文件。");
                            throw new LabelCraftException(
                                LabelCraftErrorCode.SerialStateWriteFailed,
                                "目标 .btw 写入失败，且清理新建伴随设计规格 JSON 失败，请人工清理残留的伴随 JSON 文件。");
                        }
                    }
                }
                throw;
            }

            var actualFormatLabel = opt.TargetVersion.ToCompatibleVersionLabel();

            var result = new AlblToBtwExportResult
            {
                OutputBtwPath = fullOutput,
                OutputSha256 = ComputeSha256Hex(outcome.BtwBytes),
                TargetVersion = opt.TargetVersion,
                RequestedTargetVersion = opt.TargetVersion,
                ActualFormatVersionLabel = actualFormatLabel,
                CompatibleVersionLabel = actualFormatLabel,
                RenderDpi = opt.RenderDpi,
                LabelWidthMm = page.LabelWidthMm,
                LabelHeightMm = page.LabelHeightMm,
                Columns = columns,
                ColumnGapMm = colGap,
                RowGapMm = rowGap,
                SpecJsonPath = specJsonPath,
                IsStaticRasterImageOnly = !isNativeEditableExporter
            };

            foreach (var w in outcome.Warnings)
            {
                if (!string.IsNullOrWhiteSpace(w))
                {
                    result.Warnings.Add(w);
                }
            }
            if (!isNativeEditableExporter && result.Warnings.Count == 0)
            {
                result.Warnings.Add("导出产物为 300 DPI 静态嵌入式底图 .btw，可在 BarTender 中打开与打印，但不可单独编辑原始对象或动态数据源。");
            }

            return Task.FromResult(result);
        }

        public static string BuildCompanionSpecJsonPath(string outputBtwPath)
        {
            var full = Path.GetFullPath(outputBtwPath);
            var dir = Path.GetDirectoryName(full) ?? string.Empty;
            var baseName = Path.GetFileNameWithoutExtension(full);
            return Path.Combine(dir, baseName + ".albl-spec.json");
        }

        private static byte[] BuildCompanionSpecJsonBytes(
            LabelTemplate template,
            AlblToBtwExportOptions opt,
            string outputBtwPath)
        {
            var payload = new
            {
                format = "labelcraft-btw-export-spec",
                schemaVersion = 1,
                exportedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                targetBtwFileName = Path.GetFileName(outputBtwPath),
                requestedTargetVersion = opt.TargetVersion.ToCompatibleVersionLabel(),
                actualFormatVersion = opt.TargetVersion.ToCompatibleVersionLabel(),
                targetBarTenderVersion = opt.TargetVersion.ToCompatibleVersionLabel(),
                renderDpi = opt.RenderDpi,
                isStaticRasterImageOnly = false,
                note = $"BarTender .btw 为纯托管原生可编辑 {opt.TargetVersion.ToCompatibleVersionLabel()} 格式；本文件记录源 .albl 模板结构以供核对参考。",
                template = new
                {
                    templateId = template.TemplateId,
                    name = template.Name,
                    sourceSchemaVersion = template.SchemaVersion,
                    page = template.Page,
                    calibrationOffset = template.CalibrationOffset,
                    fields = template.Fields,
                    elementCount = template.Elements?.Count ?? 0,
                    elements = template.Elements?.Select(e => new
                    {
                        id = e.Id,
                        type = e.GetType().Name,
                        xMm = e.XMm,
                        yMm = e.YMm,
                        widthMm = e.WidthMm,
                        heightMm = e.HeightMm,
                        rotation = e.Rotation.ToString()
                    })
                }
            };

            var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            });
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);
        }

        private static void WriteBytesAtomically(string targetPath, byte[] bytes, bool overwrite)
        {
            if (WriteFileHookForTest != null)
            {
                WriteFileHookForTest(targetPath, bytes, overwrite);
                return;
            }

            var dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir!);
            }

            if (File.Exists(targetPath) && !overwrite)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "目标文件已存在，默认拒绝覆盖。");
            }

            var tempPath = Path.Combine(
                string.IsNullOrWhiteSpace(dir) ? "." : dir!,
                $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");

            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(flushToDisk: true);
                }

                if (File.Exists(targetPath))
                {
                    if (!overwrite)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialStateWriteFailed,
                            "目标文件已存在，默认拒绝覆盖。");
                    }

                    File.Replace(tempPath, targetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempPath, targetPath);
                }
            }
            catch (LabelCraftException)
            {
                TryDeleteFileQuietly(tempPath);
                throw;
            }
            catch (Exception)
            {
                TryDeleteFileQuietly(tempPath);
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "原子写入目标文件失败。");
            }
        }

        private static void TryDeleteFileQuietly(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }

        private static string ComputeSha256Hex(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(bytes);
                var sb = new StringBuilder(hash.Length * 2);
                foreach (var b in hash)
                {
                    sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                }
                return sb.ToString();
            }
        }
    }
}
