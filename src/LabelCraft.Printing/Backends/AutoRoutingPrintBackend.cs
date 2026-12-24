using System;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;
using LabelCraft.Rendering;

namespace LabelCraft.Printing.Backends
{
    internal enum PrintRouteTarget
    {
        WindowsDriver = 0,
        ZplRaw = 1,
        TsplRaw = 2
    }

    /// <summary>
    /// Automatically routes Zebra/ZPL and TSC/Gprinter/HPRT/Xprinter (TSPL/TSPL2) thermal printers
    /// to high-speed full-fidelity RAW spooling, while honoring per-printer local profiles (channel, DPI,
    /// device offset, TSPL gap) and safely routing all other printers / zero-byte pre-write failures to GDI.
    /// </summary>
    public sealed class AutoRoutingPrintBackend : IPrintBackend
    {
        private readonly IPrintBackend _gdiBackend;
        private readonly ZebraZplPrintBackend _zplBackend;
        private readonly TsplPrintBackend _tsplBackend;
        private readonly IRawPrinterTransport _transport;
        private readonly IDiagnosticLogger _logger;
        private readonly Func<string, PrinterProfile?> _profileProvider;

        public AutoRoutingPrintBackend(
            ILabelRenderer? renderer = null,
            IDiagnosticLogger? logger = null,
            IBatchDataExpander? expander = null,
            IRawPrinterTransport? transport = null,
            IPrintBackend? gdiBackend = null,
            ZebraZplPrintBackend? zplBackend = null,
            TsplPrintBackend? tsplBackend = null,
            Func<string, PrinterProfile?>? profileProvider = null)
        {
            var effectiveExpander = expander ?? new BatchDataExpander();
            var effectiveRenderer = renderer ?? new SkiaLabelRenderer(effectiveExpander);
            _logger = logger ?? new FileDiagnosticLogger();
            _transport = transport ?? new WinspoolRawPrinterTransport();
            _gdiBackend = gdiBackend ?? new WindowsDriverPrintBackend(effectiveRenderer, effectiveExpander);
            _zplBackend = zplBackend ?? new ZebraZplPrintBackend(effectiveRenderer, effectiveExpander, _transport, _gdiBackend, _logger);
            _tsplBackend = tsplBackend ?? new TsplPrintBackend(effectiveRenderer, effectiveExpander, _transport, _gdiBackend, _logger);
            _profileProvider = profileProvider ?? (name => new LocalAppConfigService().TryGetPrinterProfile(name));
        }

        public string BackendName => "AutoRouting";

        public PrinterMediaInfo QueryPrinterMedia(string printerName)
        {
            var media = _gdiBackend.QueryPrinterMedia(printerName);
            var rawInfo = _transport.QueryPrinterInfo(printerName);
            var profile = SafeGetProfile(printerName);
            var route = ResolveRoute(rawInfo, profile);

            media.PrintChannel = route switch
            {
                PrintRouteTarget.ZplRaw => PrintChannelKind.ZplRaw,
                PrintRouteTarget.TsplRaw => PrintChannelKind.TsplRaw,
                _ => PrintChannelKind.WindowsDriver
            };

            if (route == PrintRouteTarget.ZplRaw || route == PrintRouteTarget.TsplRaw)
            {
                ZebraZplPrintBackend.ApplyZplMediaDpiResolution(media, rawInfo);
            }

            // Explicit per-printer DPI override always takes precedence before PrintPipeline validation & targetDpi resolution
            if (profile?.DpiOverride != null && profile.DpiOverride.Value > 0 && media.IsAvailable)
            {
                media.DpiX = profile.DpiOverride.Value;
                media.DpiY = profile.DpiOverride.Value;
                media.IsHardwareDpiMeasured = true;
            }

            return media;
        }

        public PrinterStatusInfo QueryPrinterStatus(string printerName)
        {
            return _gdiBackend.QueryPrinterStatus(printerName);
        }

        public async Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (job == null) throw new ArgumentNullException(nameof(job));

            var rawInfo = _transport.QueryPrinterInfo(job.PrinterName);
            var profile = SafeGetProfile(job.PrinterName);
            var effectiveJob = ApplyProfileToJob(job, profile);
            var route = ResolveRoute(rawInfo, profile);

            if (route == PrintRouteTarget.WindowsDriver)
            {
                return await _gdiBackend.SubmitAsync(effectiveJob, ct).ConfigureAwait(false);
            }

            PrintSubmitResult rawResult;
            RawWriteResult? writeResult;
            string channelName;

            if (route == PrintRouteTarget.TsplRaw)
            {
                channelName = "TSPL";
                (rawResult, writeResult) = await _tsplBackend.SubmitDetailedAsync(effectiveJob, profile?.GapMmOverride, ct).ConfigureAwait(false);
            }
            else
            {
                channelName = "ZPL";
                (rawResult, writeResult) = await _zplBackend.SubmitDetailedAsync(effectiveJob, ct).ConfigureAwait(false);
            }

            if (rawResult.Submitted || rawResult.ErrorCode == LabelCraftErrorCode.PrinterInvalid)
            {
                return rawResult;
            }

            // Safe fallback ONLY when RAW spooling failed before WritePrinter was ever invoked
            // (OpenPrinter / StartDoc / StartPage with 0 bytes written; StartPage already called AbortPrinter).
            // Once WritePrinter / EndPage / EndDoc is entered (even if BytesWritten == 0), NEVER fall back to GDI to prevent duplicate physical labels!
            var canFallbackSafely = writeResult != null &&
                                    writeResult.BytesWritten == 0 &&
                                    (writeResult.FailedStage == RawWriteStage.OpenPrinter ||
                                     writeResult.FailedStage == RawWriteStage.StartDoc ||
                                     writeResult.FailedStage == RawWriteStage.StartPage);

            if (canFallbackSafely)
            {
                _logger.LogInfo(
                    "AutoRoutingPrintBackend",
                    $"{channelName} RAW 通道在写入前不可用（阶段={writeResult!.FailedStage}），已自动安全回退到 Windows 驱动通道。");
                return await _gdiBackend.SubmitAsync(effectiveJob, ct).ConfigureAwait(false);
            }

            return rawResult;
        }

        private PrinterProfile? SafeGetProfile(string? printerName)
        {
            if (string.IsNullOrWhiteSpace(printerName))
            {
                return null;
            }

            try
            {
                var p = _profileProvider(printerName!);
                return p != null ? PrinterProfile.Sanitize(p) : null;
            }
            catch
            {
                return null;
            }
        }

        internal static PrintJobContext ApplyProfileToJob(PrintJobContext job, PrinterProfile? profile)
        {
            if (profile == null)
            {
                return job;
            }

            var hasOffset = Math.Abs(profile.DeviceOffsetXMm) > 1e-9 || Math.Abs(profile.DeviceOffsetYMm) > 1e-9;
            var effectiveDpi = profile.DpiOverride.HasValue && profile.DpiOverride.Value > 0
                ? profile.DpiOverride.Value
                : job.TargetDpi;

            if (!hasOffset && effectiveDpi == job.TargetDpi)
            {
                return job;
            }

            // Shallow-clone template and allocate a brand-new PrintOffset so in-memory template & .albl are NEVER mutated
            var source = job.Template;
            var combinedOffset = new PrintOffset
            {
                OffsetXMm = (source.CalibrationOffset?.OffsetXMm ?? 0.0) + profile.DeviceOffsetXMm,
                OffsetYMm = (source.CalibrationOffset?.OffsetYMm ?? 0.0) + profile.DeviceOffsetYMm
            };

            var jobTemplate = new LabelTemplate
            {
                SchemaVersion = source.SchemaVersion,
                TemplateId = source.TemplateId,
                Name = source.Name,
                Page = source.Page,
                CalibrationOffset = combinedOffset,
                Fields = source.Fields,
                Elements = source.Elements
            };

            return new PrintJobContext
            {
                PrinterName = job.PrinterName,
                DocumentName = job.DocumentName,
                Template = jobTemplate,
                Assets = job.Assets,
                Rows = job.Rows,
                TargetDpi = effectiveDpi
            };
        }

        internal static bool ShouldUseZplRaw(RawPrinterInfo? info)
        {
            return ResolveRoute(info, null) == PrintRouteTarget.ZplRaw;
        }

        internal static bool ShouldUseTsplRaw(RawPrinterInfo? info)
        {
            return ResolveRoute(info, null) == PrintRouteTarget.TsplRaw;
        }

        internal static PrintRouteTarget ResolveRoute(RawPrinterInfo? info, PrinterProfile? profile)
        {
            if (info == null || !info.IsAvailable)
            {
                return PrintRouteTarget.WindowsDriver;
            }

            var driver = info.DriverName ?? string.Empty;
            var name = info.PrinterName ?? string.Empty;
            var port = info.PortName ?? string.Empty;
            var combined = $"{driver} {name}";

            // Priority 0: Safety exclusion (virtual document printers and interactive file ports NEVER receive RAW commands, even with override)
            if (ContainsOrdinalIgnoreCase(port, "FILE:") ||
                ContainsOrdinalIgnoreCase(port, "PORTPROMPT:"))
            {
                return PrintRouteTarget.WindowsDriver;
            }

            if (ContainsOrdinalIgnoreCase(combined, "PDF") ||
                ContainsOrdinalIgnoreCase(combined, "XPS") ||
                ContainsOrdinalIgnoreCase(combined, "OneNote") ||
                ContainsOrdinalIgnoreCase(combined, "Fax"))
            {
                return PrintRouteTarget.WindowsDriver;
            }

            // Priority 1: Explicit per-printer profile override
            if (profile != null && profile.ChannelOverride != PrinterChannelOverride.Auto)
            {
                switch (profile.ChannelOverride)
                {
                    case PrinterChannelOverride.ZplRaw:
                        return PrintRouteTarget.ZplRaw;
                    case PrinterChannelOverride.TsplRaw:
                        return PrintRouteTarget.TsplRaw;
                    case PrinterChannelOverride.WindowsDriver:
                        return PrintRouteTarget.WindowsDriver;
                }
            }

            // Priority 2: Explicit protocol keywords (conflicting ZPL + TSPL -> fall back to WindowsDriver without guessing)
            var hasZpl = ContainsOrdinalIgnoreCase(combined, "ZPL");
            var hasTspl = ContainsOrdinalIgnoreCase(combined, "TSPL");
            var hasEplOrCpcl = ContainsOrdinalIgnoreCase(combined, "EPL") || ContainsOrdinalIgnoreCase(combined, "CPCL");

            if (hasZpl && hasTspl)
            {
                return PrintRouteTarget.WindowsDriver;
            }

            if (hasZpl)
            {
                return PrintRouteTarget.ZplRaw;
            }

            if (hasTspl)
            {
                return PrintRouteTarget.TsplRaw;
            }

            if (hasEplOrCpcl)
            {
                return PrintRouteTarget.WindowsDriver;
            }

            // Priority 3: Brand heuristics (excluding conflicting brands)
            var isZebraBrand = ContainsOrdinalIgnoreCase(combined, "ZDesigner") ||
                               ContainsOrdinalIgnoreCase(combined, "Zebra");

            var isTsplBrand = ContainsOrdinalIgnoreCase(combined, "TSC") ||
                              ContainsOrdinalIgnoreCase(combined, "Gprinter") ||
                              ContainsOrdinalIgnoreCase(combined, "佳博") ||
                              ContainsOrdinalIgnoreCase(combined, "HPRT") ||
                              ContainsOrdinalIgnoreCase(combined, "汉印") ||
                              ContainsOrdinalIgnoreCase(combined, "Xprinter") ||
                              ContainsOrdinalIgnoreCase(combined, "芯烨");

            var isOtherThermalBrand = ContainsOrdinalIgnoreCase(combined, "Godex") ||
                                      ContainsOrdinalIgnoreCase(combined, "Postek") ||
                                      ContainsOrdinalIgnoreCase(combined, "Argox") ||
                                      ContainsOrdinalIgnoreCase(combined, "SATO");

            if (isZebraBrand && !isTsplBrand && !isOtherThermalBrand)
            {
                return PrintRouteTarget.ZplRaw;
            }

            if (isTsplBrand && !isZebraBrand && !isOtherThermalBrand)
            {
                return PrintRouteTarget.TsplRaw;
            }

            return PrintRouteTarget.WindowsDriver;
        }

        private static bool ContainsOrdinalIgnoreCase(string source, string token)
        {
            return source.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
