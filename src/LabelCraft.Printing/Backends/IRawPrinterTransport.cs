using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace LabelCraft.Printing.Backends
{
    public sealed class RawPrinterInfo
    {
        public bool IsAvailable { get; set; }
        public string PrinterName { get; set; } = string.Empty;
        public string DriverName { get; set; } = string.Empty;
        public string PortName { get; set; } = string.Empty;
    }

    public enum RawWriteStage
    {
        None = 0,
        OpenPrinter = 1,
        StartDoc = 2,
        StartPage = 3,
        WritePrinter = 4,
        EndPage = 5,
        EndDoc = 6
    }

    public sealed class RawWriteResult
    {
        public bool Succeeded { get; set; }
        public long BytesWritten { get; set; }
        public int Win32ErrorCode { get; set; }
        public RawWriteStage FailedStage { get; set; } = RawWriteStage.None;
    }

    /// <summary>
    /// Abstraction over Windows winspool.drv RAW byte spooling for thermal printer command languages (ZPL/TSPL).
    /// </summary>
    public interface IRawPrinterTransport
    {
        RawPrinterInfo QueryPrinterInfo(string printerName);
        RawWriteResult SendRawBytes(string printerName, string documentName, byte[] payload, CancellationToken ct = default);
    }

    public sealed class WinspoolRawPrinterTransport : IRawPrinterTransport
    {
        private const int WriteChunkSize = 65536;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DOC_INFO_1
        {
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pDocName;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string? pOutputFile;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pDataType;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PRINTER_INFO_2
        {
            public IntPtr pServerName;
            public IntPtr pPrinterName;
            public IntPtr pShareName;
            public IntPtr pPortName;
            public IntPtr pDriverName;
            public IntPtr pComment;
            public IntPtr pLocation;
            public IntPtr pDevMode;
            public IntPtr pSepFile;
            public IntPtr pPrintProcessor;
            public IntPtr pDatatype;
            public IntPtr pParameters;
            public IntPtr pSecurityDescriptor;
            public uint Attributes;
            public uint Priority;
            public uint DefaultPriority;
            public uint StartTime;
            public uint UntilTime;
            public uint Status;
            public uint cJobs;
            public uint AveragePPM;
        }

        [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool OpenPrinter(
            [MarshalAs(UnmanagedType.LPWStr)] string pPrinterName,
            out IntPtr phPrinter,
            IntPtr pDefault);

        [DllImport("winspool.drv", SetLastError = true, ExactSpelling = true)]
        private static extern bool ClosePrinter(IntPtr hPrinter);

        [DllImport("winspool.drv", EntryPoint = "GetPrinterW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool GetPrinter(
            IntPtr hPrinter,
            uint level,
            IntPtr pPrinter,
            uint cbBuf,
            out uint pcbNeeded);

        [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint StartDocPrinter(
            IntPtr hPrinter,
            uint level,
            [In] ref DOC_INFO_1 pDocInfo);

        [DllImport("winspool.drv", SetLastError = true, ExactSpelling = true)]
        private static extern bool EndDocPrinter(IntPtr hPrinter);

        [DllImport("winspool.drv", SetLastError = true, ExactSpelling = true)]
        private static extern bool StartPagePrinter(IntPtr hPrinter);

        [DllImport("winspool.drv", SetLastError = true, ExactSpelling = true)]
        private static extern bool EndPagePrinter(IntPtr hPrinter);

        [DllImport("winspool.drv", SetLastError = true, ExactSpelling = true)]
        private static extern bool WritePrinter(
            IntPtr hPrinter,
            IntPtr pBytes,
            int dwCount,
            out int dwWritten);

        [DllImport("winspool.drv", SetLastError = true, ExactSpelling = true)]
        private static extern bool AbortPrinter(IntPtr hPrinter);

        public RawPrinterInfo QueryPrinterInfo(string printerName)
        {
            var info = new RawPrinterInfo { PrinterName = printerName ?? string.Empty };
            if (string.IsNullOrWhiteSpace(printerName))
            {
                return info;
            }

            var hPrinter = IntPtr.Zero;
            var buffer = IntPtr.Zero;
            try
            {
                if (!OpenPrinter(printerName!, out hPrinter, IntPtr.Zero) || hPrinter == IntPtr.Zero)
                {
                    return info;
                }

                info.IsAvailable = true;

                GetPrinter(hPrinter, 2, IntPtr.Zero, 0, out var bytesNeeded);
                if (bytesNeeded == 0)
                {
                    return info;
                }

                buffer = Marshal.AllocHGlobal((int)bytesNeeded);
                if (GetPrinter(hPrinter, 2, buffer, bytesNeeded, out _))
                {
                    var native = (PRINTER_INFO_2)Marshal.PtrToStructure(buffer, typeof(PRINTER_INFO_2))!;
                    var nativeName = Marshal.PtrToStringUni(native.pPrinterName);
                    if (!string.IsNullOrWhiteSpace(nativeName))
                    {
                        info.PrinterName = nativeName!;
                    }

                    info.DriverName = Marshal.PtrToStringUni(native.pDriverName) ?? string.Empty;
                    info.PortName = Marshal.PtrToStringUni(native.pPortName) ?? string.Empty;
                }
            }
            catch
            {
                // Return best-effort info; never throw raw Win32 exceptions during capability probing.
            }
            finally
            {
                if (buffer != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(buffer);
                }

                if (hPrinter != IntPtr.Zero)
                {
                    ClosePrinter(hPrinter);
                }
            }

            return info;
        }

        public RawWriteResult SendRawBytes(string printerName, string documentName, byte[] payload, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(printerName))
            {
                return new RawWriteResult
                {
                    Succeeded = false,
                    FailedStage = RawWriteStage.OpenPrinter
                };
            }

            if (payload == null) throw new ArgumentNullException(nameof(payload));

            var hPrinter = IntPtr.Zero;
            var docStarted = false;
            var pageStarted = false;
            long totalWritten = 0;

            try
            {
                if (!OpenPrinter(printerName!, out hPrinter, IntPtr.Zero) || hPrinter == IntPtr.Zero)
                {
                    return new RawWriteResult
                    {
                        Succeeded = false,
                        Win32ErrorCode = Marshal.GetLastWin32Error(),
                        FailedStage = RawWriteStage.OpenPrinter
                    };
                }

                var docInfo = new DOC_INFO_1
                {
                    pDocName = string.IsNullOrWhiteSpace(documentName) ? "LabelCraft" : documentName,
                    pOutputFile = null,
                    pDataType = "RAW"
                };

                if (StartDocPrinter(hPrinter, 1, ref docInfo) == 0)
                {
                    return new RawWriteResult
                    {
                        Succeeded = false,
                        Win32ErrorCode = Marshal.GetLastWin32Error(),
                        FailedStage = RawWriteStage.StartDoc
                    };
                }

                docStarted = true;

                if (!StartPagePrinter(hPrinter))
                {
                    var err = Marshal.GetLastWin32Error();
                    AbortPrinter(hPrinter);
                    docStarted = false;
                    return new RawWriteResult
                    {
                        Succeeded = false,
                        Win32ErrorCode = err,
                        FailedStage = RawWriteStage.StartPage
                    };
                }

                pageStarted = true;

                var chunkPtr = Marshal.AllocHGlobal(Math.Min(WriteChunkSize, Math.Max(1, payload.Length)));
                try
                {
                    var offset = 0;
                    while (offset < payload.Length)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            AbortPrinter(hPrinter);
                            pageStarted = false;
                            docStarted = false;
                            ct.ThrowIfCancellationRequested();
                        }

                        var chunkLen = Math.Min(WriteChunkSize, payload.Length - offset);
                        Marshal.Copy(payload, offset, chunkPtr, chunkLen);

                        if (!WritePrinter(hPrinter, chunkPtr, chunkLen, out var written) || written <= 0)
                        {
                            var err = Marshal.GetLastWin32Error();
                            if (written > 0)
                            {
                                totalWritten += written;
                            }
                            AbortPrinter(hPrinter);
                            pageStarted = false;
                            docStarted = false;
                            return new RawWriteResult
                            {
                                Succeeded = false,
                                BytesWritten = totalWritten,
                                Win32ErrorCode = err,
                                FailedStage = RawWriteStage.WritePrinter
                            };
                        }

                        totalWritten += written;
                        offset += written;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(chunkPtr);
                }

                if (!EndPagePrinter(hPrinter))
                {
                    var err = Marshal.GetLastWin32Error();
                    AbortPrinter(hPrinter);
                    pageStarted = false;
                    docStarted = false;
                    return new RawWriteResult
                    {
                        Succeeded = false,
                        BytesWritten = totalWritten,
                        Win32ErrorCode = err,
                        FailedStage = RawWriteStage.EndPage
                    };
                }

                pageStarted = false;

                if (!EndDocPrinter(hPrinter))
                {
                    var err = Marshal.GetLastWin32Error();
                    AbortPrinter(hPrinter);
                    docStarted = false;
                    return new RawWriteResult
                    {
                        Succeeded = false,
                        BytesWritten = totalWritten,
                        Win32ErrorCode = err,
                        FailedStage = RawWriteStage.EndDoc
                    };
                }

                docStarted = false;

                return new RawWriteResult
                {
                    Succeeded = true,
                    BytesWritten = totalWritten,
                    FailedStage = RawWriteStage.None
                };
            }
            catch (OperationCanceledException)
            {
                if (hPrinter != IntPtr.Zero && (pageStarted || docStarted))
                {
                    try { AbortPrinter(hPrinter); } catch { /* ignore */ }
                    pageStarted = false;
                    docStarted = false;
                }
                throw;
            }
            finally
            {
                if (hPrinter != IntPtr.Zero)
                {
                    if (pageStarted || docStarted)
                    {
                        // Never call EndPagePrinter/EndDocPrinter on an abnormal exit path; abort to avoid committing partial spool data.
                        try { AbortPrinter(hPrinter); } catch { /* ignore */ }
                    }
                    ClosePrinter(hPrinter);
                }
            }
        }
    }
}
