using System;
using System.Collections.Generic;
using System.Drawing.Printing;
using LabelCraft.Printing.Backends;

namespace LabelCraft.Mcp.Services
{
    public sealed class PrinterSummary
    {
        public string Name { get; set; } = string.Empty;
        public bool IsDefault { get; set; }
        public bool IsAvailable { get; set; }
        public int DpiX { get; set; }
        public int DpiY { get; set; }
        public bool PaperSizeAvailable { get; set; }
        public double PaperWidthMm { get; set; }
        public double PaperHeightMm { get; set; }
        public bool IsOnline { get; set; }
        public bool IsOutOfPaper { get; set; }
        public bool HasError { get; set; }
        public string StatusText { get; set; } = string.Empty;
    }

    public interface IPrinterEnumerator
    {
        IReadOnlyList<PrinterSummary> EnumeratePrinters();
    }

    public sealed class WindowsPrinterEnumerator : IPrinterEnumerator
    {
        private readonly IPrintBackend _backend;

        public WindowsPrinterEnumerator(IPrintBackend? backend = null)
        {
            _backend = backend ?? new WindowsDriverPrintBackend();
        }

        public IReadOnlyList<PrinterSummary> EnumeratePrinters()
        {
            var result = new List<PrinterSummary>();
            string? defaultPrinterName = null;
            try
            {
                var defaultSettings = new PrinterSettings();
                if (defaultSettings.IsValid)
                {
                    defaultPrinterName = defaultSettings.PrinterName;
                }
            }
            catch
            {
                // Best effort reading default printer name.
            }

            foreach (string printerName in PrinterSettings.InstalledPrinters)
            {
                if (string.IsNullOrWhiteSpace(printerName))
                {
                    continue;
                }

                var media = _backend.QueryPrinterMedia(printerName);
                var status = _backend.QueryPrinterStatus(printerName);
                result.Add(new PrinterSummary
                {
                    Name = printerName,
                    IsDefault = !string.IsNullOrEmpty(defaultPrinterName) &&
                                string.Equals(printerName, defaultPrinterName, StringComparison.OrdinalIgnoreCase),
                    IsAvailable = media.IsAvailable,
                    DpiX = media.DpiX,
                    DpiY = media.DpiY,
                    PaperSizeAvailable = media.PaperSizeAvailable,
                    PaperWidthMm = Math.Round(media.PaperWidthMm, 2),
                    PaperHeightMm = Math.Round(media.PaperHeightMm, 2),
                    IsOnline = status.IsOnline,
                    IsOutOfPaper = status.IsOutOfPaper,
                    HasError = status.HasError,
                    StatusText = status.StatusText ?? string.Empty
                });
            }

            return result;
        }
    }
}
