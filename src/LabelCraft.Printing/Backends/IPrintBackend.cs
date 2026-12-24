using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;

namespace LabelCraft.Printing.Backends
{
    public sealed class PrintJobContext
    {
        public string PrinterName { get; set; } = string.Empty;
        public string DocumentName { get; set; } = "LabelCraft Job";
        public LabelTemplate Template { get; set; } = null!;
        public IReadOnlyDictionary<string, byte[]> Assets { get; set; } = new Dictionary<string, byte[]>();
        public IReadOnlyList<PrintRow> Rows { get; set; } = new List<PrintRow>();
        public int TargetDpi { get; set; } = 203;
        public int DriverPhysicalOffsetXDots { get; set; }
        public int DriverPhysicalOffsetYDots { get; set; }
        public double DriverPaperWidthMm { get; set; }
    }

    public sealed class PrintSubmitResult
    {
        public bool Submitted { get; set; }
        public LabelCraftErrorCode ErrorCode { get; set; } = LabelCraftErrorCode.None;
        public string? ErrorMessage { get; set; }
        public int RowsSubmitted { get; set; }
    }

    public interface IPrintBackend
    {
        string BackendName { get; }
        PrinterMediaInfo QueryPrinterMedia(string printerName);
        PrinterStatusInfo QueryPrinterStatus(string printerName);
        Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default);
    }

    public sealed class PrinterCapability
    {
        public string Brand { get; set; } = string.Empty;
        public string ModelPattern { get; set; } = string.Empty;
        public int Dpi { get; set; } = 203;
        public double MaxWidthMm { get; set; }
        public HashSet<BarcodeSymbology> NativeBarcodes { get; set; } = new HashSet<BarcodeSymbology>();
        public bool SupportsGraphicCache { get; set; }
    }

    /// <summary>Reserved for M4 native ZPL/TSPL command generation per architecture.md §1.</summary>
    public interface IPrinterCommandGenerator
    {
        string Language { get; }
        byte[] GenerateJob(PrintJobContext job, PrinterCapability capability);
    }
}
