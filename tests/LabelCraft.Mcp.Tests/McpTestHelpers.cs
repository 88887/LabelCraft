using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Mcp.Protocol;
using LabelCraft.Mcp.Services;
using LabelCraft.Printing.Backends;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Mcp.Tests
{
    internal sealed class TempWorkspace : IDisposable
    {
        public string Root { get; }
        public string SiblingRoot { get; }
        public string LogDir { get; }

        public TempWorkspace()
        {
            var baseDir = Path.Combine(Path.GetTempPath(), "LabelCraftMcpTests_" + Guid.NewGuid().ToString("N"));
            Root = Path.Combine(baseDir, "ws");
            SiblingRoot = Path.Combine(baseDir, "ws_sibling");
            LogDir = Path.Combine(baseDir, "logs");
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(SiblingRoot);
            Directory.CreateDirectory(LogDir);
        }

        public string PathInRoot(string relative) => Path.Combine(Root, relative);
        public string PathInSibling(string relative) => Path.Combine(SiblingRoot, relative);

        public void Dispose()
        {
            try
            {
                var parent = Path.GetDirectoryName(Root);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                {
                    // Remove any junction directories first so recursive delete doesn't fail.
                    foreach (var dir in Directory.GetDirectories(parent, "*", SearchOption.AllDirectories))
                    {
                        try
                        {
                            var attrs = File.GetAttributes(dir);
                            if ((attrs & FileAttributes.ReparsePoint) != 0)
                            {
                                Directory.Delete(dir, false);
                            }
                        }
                        catch { }
                    }
                    Directory.Delete(parent, true);
                }
            }
            catch
            {
                // Best effort cleanup.
            }
        }
    }

    internal sealed class MockPrintBackend : IPrintBackend
    {
        public string BackendName => "MockBackend";
        public string ValidPrinterName { get; set; } = "MockThermal203";
        public int Dpi { get; set; } = 203;
        public bool RejectSubmission { get; set; }
        public int SubmitCount { get; private set; }
        public PrintJobContext? LastJob { get; private set; }
        public Action<PrintJobContext>? OnSubmitting { get; set; }
        public Func<PrintJobContext, CancellationToken, Task>? OnSubmittingAsync { get; set; }

        public PrinterMediaInfo QueryPrinterMedia(string printerName)
        {
            if (string.Equals(printerName, ValidPrinterName, StringComparison.OrdinalIgnoreCase))
            {
                return new PrinterMediaInfo
                {
                    PrinterName = ValidPrinterName,
                    IsAvailable = true,
                    DpiX = Dpi,
                    DpiY = Dpi,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 80.0,
                    PaperHeightMm = 50.0
                };
            }

            return new PrinterMediaInfo
            {
                PrinterName = printerName ?? string.Empty,
                IsAvailable = false
            };
        }

        public PrinterStatusInfo QueryPrinterStatus(string printerName)
        {
            var valid = string.Equals(printerName, ValidPrinterName, StringComparison.OrdinalIgnoreCase);
            return new PrinterStatusInfo
            {
                PrinterName = printerName ?? string.Empty,
                IsOnline = valid,
                HasError = !valid,
                StatusText = valid ? "就绪" : "打印机不存在或不可用"
            };
        }

        public async Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
        {
            SubmitCount++;
            LastJob = job;
            OnSubmitting?.Invoke(job);
            if (OnSubmittingAsync != null)
            {
                await OnSubmittingAsync(job, ct).ConfigureAwait(false);
            }

            if (RejectSubmission)
            {
                return new PrintSubmitResult
                {
                    Submitted = false,
                    ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                    ErrorMessage = "模拟 Windows 打印队列拒绝接收任务。"
                };
            }

            return new PrintSubmitResult
            {
                Submitted = true,
                ErrorCode = LabelCraftErrorCode.None,
                RowsSubmitted = job.Rows.Count
            };
        }
    }

    internal sealed class MockPrinterEnumerator : IPrinterEnumerator
    {
        private readonly IReadOnlyList<PrinterSummary> _printers;

        public MockPrinterEnumerator(params PrinterSummary[] printers)
        {
            _printers = printers;
        }

        public IReadOnlyList<PrinterSummary> EnumeratePrinters() => _printers;
    }

    internal static class McpTestHelpers
    {
        public static string ComputeFileSha256(string path)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(sha.ComputeHash(fs));
        }

        public static SKBitmap AssertValidPngBase64(string? base64Data, int? expectedWidth = null, int? expectedHeight = null)
        {
            Assert.False(string.IsNullOrWhiteSpace(base64Data));
            var bytes = Convert.FromBase64String(base64Data!);
            // Verify PNG magic signature
            Assert.True(bytes.Length > 8);
            Assert.Equal(0x89, bytes[0]);
            Assert.Equal((byte)'P', bytes[1]);
            Assert.Equal((byte)'N', bytes[2]);
            Assert.Equal((byte)'G', bytes[3]);

            var bitmap = SKBitmap.Decode(bytes);
            Assert.NotNull(bitmap);
            Assert.True(bitmap!.Width > 0);
            Assert.True(bitmap.Height > 0);
            if (expectedWidth.HasValue) Assert.Equal(expectedWidth.Value, bitmap.Width);
            if (expectedHeight.HasValue) Assert.Equal(expectedHeight.Value, bitmap.Height);
            return bitmap;
        }

        public static JsonDocument ParseToolTextPayload(McpToolCallResult result)
        {
            Assert.NotEmpty(result.Content);
            Assert.Equal("text", result.Content[0].Type);
            Assert.False(string.IsNullOrWhiteSpace(result.Content[0].Text));
            return JsonDocument.Parse(result.Content[0].Text!);
        }

        public static JsonElement ToJsonElement(object obj)
        {
            var json = JsonSerializer.Serialize(obj);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }

        public static object CreateSampleTemplateDto(
            string name = "Sample Label",
            bool includeSerial = true)
        {
            var fields = new List<object>
            {
                new
                {
                    id = "f_pn",
                    displayName = "PN",
                    sourceType = "ManualInput",
                    sdkFieldName = "PN",
                    isRequired = true,
                    defaultValue = "P10001"
                }
            };

            if (includeSerial)
            {
                fields.Add(new
                {
                    id = "f_sn",
                    displayName = "SN",
                    sourceType = "SerialNumber",
                    serialRule = new
                    {
                        prefix = "S",
                        suffix = "",
                        digitLength = 4,
                        initialStart = 1L
                    }
                });
            }

            var elements = new List<object>
            {
                new
                {
                    type = "text",
                    id = "el_text_1",
                    name = "文本 1",
                    xMm = 4.0,
                    yMm = 4.0,
                    widthMm = 70.0,
                    heightMm = 10.0,
                    fontFamily = "Arial",
                    fontSizePt = 10.0,
                    segments = includeSerial
                        ? new object[]
                        {
                            new { isFieldReference = false, value = "PN:" },
                            new { isFieldReference = true, value = "f_pn" },
                            new { isFieldReference = false, value = " #" },
                            new { isFieldReference = true, value = "f_sn" }
                        }
                        : new object[]
                        {
                            new { isFieldReference = false, value = "PN:" },
                            new { isFieldReference = true, value = "f_pn" }
                        }
                },
                new
                {
                    type = "barcode",
                    id = "el_bc_1",
                    name = "条码 1",
                    xMm = 4.0,
                    yMm = 18.0,
                    widthMm = 70.0,
                    heightMm = 20.0,
                    symbology = "Code128",
                    showHumanReadableText = true,
                    segments = new object[]
                    {
                        new { isFieldReference = true, value = "f_pn" }
                    }
                }
            };

            return new
            {
                name,
                page = new
                {
                    labelWidthMm = 80.0,
                    labelHeightMm = 50.0,
                    columns = 1,
                    columnGapMm = 0.0,
                    rowGapMm = 0.0
                },
                calibrationOffset = new
                {
                    offsetXMm = 0.0,
                    offsetYMm = 0.0
                },
                fields,
                elements
            };
        }

        public static void WriteHigherVersionAlbl(string path, int schemaVersion = 99)
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
            var id = Guid.NewGuid();
            WriteEntry(zip, "manifest.json", $$"""{"schemaVersion":{{schemaVersion}},"templateId":"{{id}}","createdAtUtc":"2026-12-15T00:00:00Z","updatedAtUtc":"2026-12-15T00:00:00Z"}""");
            WriteEntry(zip, "template.json", $$"""{"schemaVersion":{{schemaVersion}},"templateId":"{{id}}","name":"Future","page":{"labelWidthMm":80,"labelHeightMm":50,"columns":1,"columnGapMm":0,"rowGapMm":0},"calibrationOffset":{"offsetXMm":0,"offsetYMm":0},"fields":[],"elements":[]}""");
            WriteEntry(zip, "runtime-state.json", """{"lastManualValues":{},"serialProgressMap":{}}""");
        }

        private static void WriteEntry(ZipArchive zip, string name, string content)
        {
            var entry = zip.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }

        public static string GetMcpExecutablePath()
        {
            var baseDir = AppContext.BaseDirectory;
            var exePath = Path.Combine(baseDir, "LabelCraft.Mcp.exe");
            if (File.Exists(exePath))
            {
                return exePath;
            }
            var dllPath = Path.Combine(baseDir, "LabelCraft.Mcp.dll");
            Assert.True(File.Exists(dllPath), $"LabelCraft.Mcp binary not found under {baseDir}");
            return dllPath;
        }

        public static async Task<(int ExitCode, byte[] RawStdoutBytes, string[] StdoutLines, string Stderr)> RunMcpProcessAsync(
            string[] requests,
            string? cliWorkspaceRoot = null,
            string? envWorkspaceRoot = null)
        {
            var bin = GetMcpExecutablePath();
            var isExe = bin.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

            var psi = new ProcessStartInfo
            {
                FileName = isExe ? bin : "dotnet",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            if (!isExe)
            {
                psi.ArgumentList.Add(bin);
            }

            if (cliWorkspaceRoot != null)
            {
                psi.ArgumentList.Add("--workspace-root");
                psi.ArgumentList.Add(cliWorkspaceRoot);
            }

            if (envWorkspaceRoot != null)
            {
                psi.Environment[Program.WorkspaceRootEnvVar] = envWorkspaceRoot;
            }
            else
            {
                psi.Environment.Remove(Program.WorkspaceRootEnvVar);
            }

            using var proc = Process.Start(psi)!;
            var utf8NoBom = new UTF8Encoding(false);

            var stdoutTask = ReadAllBytesAsync(proc.StandardOutput.BaseStream);
            var stderrTask = proc.StandardError.ReadToEndAsync();

            using (var stdinWriter = new StreamWriter(proc.StandardInput.BaseStream, utf8NoBom, leaveOpen: false) { NewLine = "\n" })
            {
                foreach (var req in requests)
                {
                    await stdinWriter.WriteLineAsync(req);
                }
                await stdinWriter.FlushAsync();
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await proc.WaitForExitAsync(cts.Token);

            var rawOut = await stdoutTask;
            var stderr = await stderrTask;
            var outText = utf8NoBom.GetString(rawOut);
            var lines = outText
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

            return (proc.ExitCode, rawOut, lines, stderr);
        }

        private static async Task<byte[]> ReadAllBytesAsync(Stream stream)
        {
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            return ms.ToArray();
        }
    }
}
