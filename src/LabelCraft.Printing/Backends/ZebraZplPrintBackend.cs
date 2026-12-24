using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Validation;
using LabelCraft.Rendering;

namespace LabelCraft.Printing.Backends
{
    public sealed class ZebraZplPrintBackend : IPrintBackend
    {
        private static readonly Regex DpiNamePattern = new Regex(@"(?<!\d)(203|300|600)\s*dpi\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly IRawPrinterTransport _transport;
        private readonly IPrintBackend _mediaBackend;
        private readonly ZplCommandGenerator _zplGenerator;
        private readonly IDiagnosticLogger _logger;

        public ZebraZplPrintBackend(
            ILabelRenderer? renderer = null,
            IBatchDataExpander? expander = null,
            IRawPrinterTransport? transport = null,
            IPrintBackend? mediaBackend = null,
            IDiagnosticLogger? logger = null)
        {
            var effectiveExpander = expander ?? new BatchDataExpander();
            var skiaRenderer = renderer as SkiaLabelRenderer ?? new SkiaLabelRenderer(effectiveExpander);
            _transport = transport ?? new WinspoolRawPrinterTransport();
            _mediaBackend = mediaBackend ?? new WindowsDriverPrintBackend(renderer ?? skiaRenderer, effectiveExpander);
            _zplGenerator = new ZplCommandGenerator(effectiveExpander, skiaRenderer);
            _logger = logger ?? new FileDiagnosticLogger();
        }

        public string BackendName => "ZebraZplRaw";

        public PrinterMediaInfo QueryPrinterMedia(string printerName)
        {
            var media = _mediaBackend.QueryPrinterMedia(printerName);
            var rawInfo = _transport.QueryPrinterInfo(printerName);
            ApplyZplMediaDpiResolution(media, rawInfo);
            media.PrintChannel = PrintChannelKind.ZplRaw;
            return media;
        }

        internal static void ApplyZplMediaDpiResolution(PrinterMediaInfo media, RawPrinterInfo rawInfo)
        {
            if (!media.IsAvailable && rawInfo.IsAvailable)
            {
                media.IsAvailable = true;
            }

            if (!media.IsAvailable)
            {
                media.PhysicalOffsetXDots = 0;
                media.PhysicalOffsetYDots = 0;
                return;
            }

            var isGenericTextDriver = IsGenericTextOnlyDriver(rawInfo.DriverName);
            var hasExplicitNameDpi = TryInferDpiFromNames(rawInfo.DriverName, rawInfo.PrinterName, out var namedDpi);
            var needsInferredDpi =
                isGenericTextDriver ||
                media.DpiX <= 0 ||
                media.DpiY <= 0 ||
                (!media.IsHardwareDpiMeasured && hasExplicitNameDpi) ||
                (media.DpiX != media.DpiY && hasExplicitNameDpi);

            if (needsInferredDpi)
            {
                var inferred = hasExplicitNameDpi ? namedDpi : 203;
                media.DpiX = inferred;
                media.DpiY = inferred;
                media.PhysicalOffsetXDots = 0;
                media.PhysicalOffsetYDots = 0;
            }
            else if (!media.IsHardwareDpiMeasured)
            {
                media.PhysicalOffsetXDots = 0;
                media.PhysicalOffsetYDots = 0;
            }
        }

        internal static bool IsGenericTextOnlyDriver(string? driverName)
        {
            if (string.IsNullOrWhiteSpace(driverName))
            {
                return false;
            }

            return driverName!.IndexOf("Generic", StringComparison.OrdinalIgnoreCase) >= 0 &&
                   driverName.IndexOf("Text Only", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public PrinterStatusInfo QueryPrinterStatus(string printerName)
        {
            return _mediaBackend.QueryPrinterStatus(printerName);
        }

        public async Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
        {
            var (result, _) = await SubmitDetailedAsync(job, ct).ConfigureAwait(false);
            return result;
        }

        internal Task<(PrintSubmitResult Result, RawWriteResult? WriteResult)> SubmitDetailedAsync(PrintJobContext job, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (job == null) throw new ArgumentNullException(nameof(job));

            var rawInfo = _transport.QueryPrinterInfo(job.PrinterName);
            if (!rawInfo.IsAvailable)
            {
                return Task.FromResult<(PrintSubmitResult, RawWriteResult?)>((
                    new PrintSubmitResult
                    {
                        Submitted = false,
                        ErrorCode = LabelCraftErrorCode.PrinterInvalid,
                        ErrorMessage = "指定的打印机不存在或当前不可用。"
                    },
                    null));
            }

            try
            {
                var effectiveDpi = job.TargetDpi > 0 ? job.TargetDpi : InferDpiFromNames(rawInfo.DriverName, rawInfo.PrinterName);
                var payload = _zplGenerator.GenerateFullFidelityJob(job, effectiveDpi, useRleCompression: true);
                if (payload.Length == 0)
                {
                    return Task.FromResult<(PrintSubmitResult, RawWriteResult?)>((
                        new PrintSubmitResult
                        {
                            Submitted = true,
                            ErrorCode = LabelCraftErrorCode.None,
                            RowsSubmitted = 0
                        },
                        new RawWriteResult { Succeeded = true, BytesWritten = 0 }));
                }

                var writeResult = _transport.SendRawBytes(job.PrinterName, job.DocumentName, payload, ct);
                if (!writeResult.Succeeded)
                {
                    _logger.LogError(
                        "ZebraZplPrintBackend",
                        LabelCraftErrorCode.SpoolerSubmitFailed.ToString(),
                        $"ZPL RAW 发送失败（阶段={writeResult.FailedStage}，已写入={writeResult.BytesWritten} 字节，Win32Error={writeResult.Win32ErrorCode}）。");

                    return Task.FromResult<(PrintSubmitResult, RawWriteResult?)>((
                        new PrintSubmitResult
                        {
                            Submitted = false,
                            ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                            ErrorMessage = "提交原生 ZPL 打印指令到打印队列失败，请检查打印机连接与驱动状态。"
                        },
                        writeResult));
                }

                _logger.LogInfo(
                    "ZebraZplPrintBackend",
                    $"ZPL RAW job submitted: {job.Rows.Count} logical rows, {payload.Length} bytes at {effectiveDpi} dpi.");

                return Task.FromResult<(PrintSubmitResult, RawWriteResult?)>((
                    new PrintSubmitResult
                    {
                        Submitted = true,
                        ErrorCode = LabelCraftErrorCode.None,
                        RowsSubmitted = job.Rows.Count
                    },
                    writeResult));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("ZebraZplPrintBackend", LabelCraftErrorCode.SpoolerSubmitFailed.ToString(), "生成或发送 ZPL 打印任务发生异常。", ex);
                return Task.FromResult<(PrintSubmitResult, RawWriteResult?)>((
                    new PrintSubmitResult
                    {
                        Submitted = false,
                        ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                        ErrorMessage = "提交原生 ZPL 打印指令失败，请检查打印机连接与驱动状态。"
                    },
                    null));
            }
        }

        internal static bool TryInferDpiFromNames(string? driverName, string? printerName, out int dpi)
        {
            var combined = $"{driverName} {printerName}";
            var match = DpiNamePattern.Match(combined);
            if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out dpi))
            {
                return true;
            }

            dpi = 203;
            return false;
        }

        internal static int InferDpiFromNames(string? driverName, string? printerName)
        {
            return TryInferDpiFromNames(driverName, printerName, out var dpi) ? dpi : 203;
        }
    }
}
