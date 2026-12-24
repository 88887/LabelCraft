using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Validation;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public sealed class PrintChannelMediaRoutingTests
    {
        private sealed class FakeMediaBackend : IPrintBackend
        {
            public Dictionary<string, PrinterMediaInfo> MediaByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);

            public string BackendName => "FakeGdi";

            public PrinterMediaInfo QueryPrinterMedia(string printerName)
            {
                if (MediaByPrinter.TryGetValue(printerName, out var media))
                {
                    return new PrinterMediaInfo
                    {
                        PrinterName = media.PrinterName,
                        IsAvailable = media.IsAvailable,
                        PrintChannel = media.PrintChannel,
                        DpiX = media.DpiX,
                        DpiY = media.DpiY,
                        IsHardwareDpiMeasured = media.IsHardwareDpiMeasured,
                        PaperSizeAvailable = media.PaperSizeAvailable,
                        PaperWidthMm = media.PaperWidthMm,
                        PaperHeightMm = media.PaperHeightMm,
                        PhysicalOffsetXDots = media.PhysicalOffsetXDots,
                        PhysicalOffsetYDots = media.PhysicalOffsetYDots
                    };
                }

                return new PrinterMediaInfo
                {
                    PrinterName = printerName,
                    IsAvailable = false
                };
            }

            public PrinterStatusInfo QueryPrinterStatus(string printerName)
                => new PrinterStatusInfo { PrinterName = printerName, IsOnline = true, StatusText = "就绪" };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
                => Task.FromResult(new PrintSubmitResult { Submitted = true });
        }

        private sealed class FakeRawTransport : IRawPrinterTransport
        {
            public Dictionary<string, RawPrinterInfo> InfoByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);

            public RawPrinterInfo QueryPrinterInfo(string printerName)
            {
                return InfoByPrinter.TryGetValue(printerName, out var info)
                    ? info
                    : new RawPrinterInfo { PrinterName = printerName, IsAvailable = false };
            }

            public RawWriteResult SendRawBytes(string printerName, string documentName, byte[] payload, CancellationToken ct = default)
                => new RawWriteResult { Succeeded = true, BytesWritten = payload?.Length ?? 0 };
        }

        [Fact]
        public void PrinterMediaInfo_DefaultChannel_IsWindowsDriverForLegacyCallers()
        {
            var media = new PrinterMediaInfo { PrinterName = "LegacyPrinter", IsAvailable = true };
            Assert.Equal(PrintChannelKind.WindowsDriver, media.PrintChannel);
        }

        [Fact]
        public void AutoRoutingPrintBackend_QueryPrinterMedia_ReportsResolvedChannelConsistently()
        {
            var gdi = new FakeMediaBackend();
            var transport = new FakeRawTransport();
            var profiles = new Dictionary<string, PrinterProfile>(StringComparer.OrdinalIgnoreCase);

            void Register(string name, string driver, string port, int dpi = 300)
            {
                gdi.MediaByPrinter[name] = new PrinterMediaInfo
                {
                    PrinterName = name,
                    IsAvailable = true,
                    DpiX = dpi,
                    DpiY = dpi,
                    IsHardwareDpiMeasured = true,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 104.1,
                    PaperHeightMm = 152.4
                };
                transport.InfoByPrinter[name] = new RawPrinterInfo
                {
                    PrinterName = name,
                    DriverName = driver,
                    PortName = port,
                    IsAvailable = true
                };
            }

            Register("TSC MF3400", "TSC MF3400", "USB001", 300);
            Register("ZDesigner ZT410-300dpi ZPL", "ZDesigner ZT410-300dpi ZPL", "USB002", 300);
            Register("HP LaserJet", "HP Universal Printing PCL 6", "IP_192.168.1.10", 600);
            Register("Microsoft Print to PDF", "Microsoft Print To PDF", "PORTPROMPT:", 600);
            Register("TSC Override GDI", "TSC TTP-244 Pro", "USB003", 203);
            Register("Generic Label", "Generic Driver", "USB004", 203);

            profiles["TSC Override GDI"] = new PrinterProfile { ChannelOverride = PrinterChannelOverride.WindowsDriver };
            profiles["Generic Label"] = new PrinterProfile { ChannelOverride = PrinterChannelOverride.ZplRaw };
            // Safety exclusion: even if profile tries to force TSPL on PDF/PORTPROMPT, must stay WindowsDriver
            profiles["Microsoft Print to PDF"] = new PrinterProfile { ChannelOverride = PrinterChannelOverride.TsplRaw };

            var backend = new AutoRoutingPrintBackend(
                transport: transport,
                gdiBackend: gdi,
                profileProvider: name => profiles.TryGetValue(name, out var p) ? p : null);

            var tscMedia = backend.QueryPrinterMedia("TSC MF3400");
            Assert.True(tscMedia.IsAvailable);
            Assert.Equal(PrintChannelKind.TsplRaw, tscMedia.PrintChannel);
            Assert.Equal(300, tscMedia.DpiX);

            var zebraMedia = backend.QueryPrinterMedia("ZDesigner ZT410-300dpi ZPL");
            Assert.True(zebraMedia.IsAvailable);
            Assert.Equal(PrintChannelKind.ZplRaw, zebraMedia.PrintChannel);

            var hpMedia = backend.QueryPrinterMedia("HP LaserJet");
            Assert.Equal(PrintChannelKind.WindowsDriver, hpMedia.PrintChannel);

            var pdfMedia = backend.QueryPrinterMedia("Microsoft Print to PDF");
            Assert.Equal(PrintChannelKind.WindowsDriver, pdfMedia.PrintChannel);

            var overrideGdi = backend.QueryPrinterMedia("TSC Override GDI");
            Assert.Equal(PrintChannelKind.WindowsDriver, overrideGdi.PrintChannel);

            var overrideZpl = backend.QueryPrinterMedia("Generic Label");
            Assert.Equal(PrintChannelKind.ZplRaw, overrideZpl.PrintChannel);
        }

        [Fact]
        public void DirectRawBackends_QueryPrinterMedia_ReportMatchingRawChannel()
        {
            var gdi = new FakeMediaBackend();
            gdi.MediaByPrinter["DirectTSC"] = new PrinterMediaInfo
            {
                PrinterName = "DirectTSC",
                IsAvailable = true,
                DpiX = 300,
                DpiY = 300,
                IsHardwareDpiMeasured = true,
                PaperSizeAvailable = true,
                PaperWidthMm = 104.1,
                PaperHeightMm = 152.4
            };
            gdi.MediaByPrinter["DirectZebra"] = new PrinterMediaInfo
            {
                PrinterName = "DirectZebra",
                IsAvailable = true,
                DpiX = 300,
                DpiY = 300,
                IsHardwareDpiMeasured = true,
                PaperSizeAvailable = true,
                PaperWidthMm = 104.0,
                PaperHeightMm = 152.0
            };

            var transport = new FakeRawTransport();
            transport.InfoByPrinter["DirectTSC"] = new RawPrinterInfo { PrinterName = "DirectTSC", DriverName = "TSC MF3400", IsAvailable = true };
            transport.InfoByPrinter["DirectZebra"] = new RawPrinterInfo { PrinterName = "DirectZebra", DriverName = "ZDesigner ZT410-300dpi ZPL", IsAvailable = true };

            var tsplBackend = new TsplPrintBackend(transport: transport, mediaBackend: gdi);
            var zplBackend = new ZebraZplPrintBackend(transport: transport, mediaBackend: gdi);

            var tsplMedia = tsplBackend.QueryPrinterMedia("DirectTSC");
            Assert.True(tsplMedia.IsAvailable);
            Assert.Equal(PrintChannelKind.TsplRaw, tsplMedia.PrintChannel);

            var zplMedia = zplBackend.QueryPrinterMedia("DirectZebra");
            Assert.True(zplMedia.IsAvailable);
            Assert.Equal(PrintChannelKind.ZplRaw, zplMedia.PrintChannel);
        }
    }
}
