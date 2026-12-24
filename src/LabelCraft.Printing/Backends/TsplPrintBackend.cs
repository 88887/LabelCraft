using System;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Validation;
using LabelCraft.Rendering;

namespace LabelCraft.Printing.Backends
{
    public sealed class TsplPrintBackend : IPrintBackend
    {
        private readonly IRawPrinterTransport _transport;
        private readonly IPrintBackend _mediaBackend;
        private readonly TsplCommandGenerator _tsplGenerator;
        private readonly IDiagnosticLogger _logger;

        public TsplPrintBackend(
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
            _tsplGenerator = new TsplCommandGenerator(effectiveExpander, skiaRenderer);
            _logger = logger ?? new FileDiagnosticLogger();
        }

        public string BackendName => "TsplRaw";

        public PrinterMediaInfo QueryPrinterMedia(string printerName)
        {
            var media = _mediaBackend.QueryPrinterMedia(printerName);
            var rawInfo = _transport.QueryPrinterInfo(printerName);
            ZebraZplPrintBackend.ApplyZplMediaDpiResolution(media, rawInfo);
            media.PrintChannel = PrintChannelKind.TsplRaw;
            return media;
        }

        public PrinterStatusInfo QueryPrinterStatus(string printerName)
        {
            return _mediaBackend.QueryPrinterStatus(printerName);
        }

        public async Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
        {
            var (result, _) = await SubmitDetailedAsync(job, gapMmOverride: null, ct: ct).ConfigureAwait(false);
            return result;
        }

        internal Task<(PrintSubmitResult Result, RawWriteResult? WriteResult)> SubmitDetailedAsync(
            PrintJobContext job,
            double? gapMmOverride = null,
            CancellationToken ct = default)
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
                var effectiveDpi = job.TargetDpi > 0 ? job.TargetDpi : ZebraZplPrintBackend.InferDpiFromNames(rawInfo.DriverName, rawInfo.PrinterName);
                var payload = _tsplGenerator.GenerateFullFidelityJob(job, effectiveDpi, gapMmOverride);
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
                        "TsplPrintBackend",
                        LabelCraftErrorCode.SpoolerSubmitFailed.ToString(),
                        $"TSPL RAW 发送失败（阶段={writeResult.FailedStage}，已写入={writeResult.BytesWritten} 字节，Win32Error={writeResult.Win32ErrorCode}）。");

                    return Task.FromResult<(PrintSubmitResult, RawWriteResult?)>((
                        new PrintSubmitResult
                        {
                            Submitted = false,
                            ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                            ErrorMessage = "提交原生 TSPL 打印指令到打印队列失败，请检查打印机连接与驱动状态。"
                        },
                        writeResult));
                }

                _logger.LogInfo(
                    "TsplPrintBackend",
                    $"TSPL RAW job submitted: {job.Rows.Count} logical rows, {payload.Length} bytes at {effectiveDpi} dpi.");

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
                _logger.LogError("TsplPrintBackend", LabelCraftErrorCode.SpoolerSubmitFailed.ToString(), "生成或发送 TSPL 打印任务发生异常。", ex);
                return Task.FromResult<(PrintSubmitResult, RawWriteResult?)>((
                    new PrintSubmitResult
                    {
                        Submitted = false,
                        ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                        ErrorMessage = "提交原生 TSPL 打印指令失败，请检查打印机连接与驱动状态。"
                    },
                    null));
            }
        }
    }
}
