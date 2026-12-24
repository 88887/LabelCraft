using System;
using System.IO;
using System.Text;

namespace LabelCraft.Core.Diagnostics
{
    public interface IDiagnosticLogger
    {
        void LogInfo(string category, string message);
        void LogError(string category, string errorCode, string safeMessage, Exception? exception = null);
    }

    public sealed class FileDiagnosticLogger : IDiagnosticLogger
    {
        private readonly string _logDirectory;
        private readonly long _maxFileBytes;
        private readonly int _retentionDays;
        private readonly object _sync = new object();

        public FileDiagnosticLogger(string? logDirectory = null, long maxFileBytes = 20L * 1024 * 1024, int retentionDays = 14)
        {
            _logDirectory = string.IsNullOrWhiteSpace(logDirectory)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LabelCraft", "logs")
                : logDirectory!;
            _maxFileBytes = maxFileBytes;
            _retentionDays = retentionDays;
        }

        public string LogDirectory => _logDirectory;

        public void LogInfo(string category, string message)
        {
            WriteLine("INFO", category, "NONE", message, null);
        }

        public void LogError(string category, string errorCode, string safeMessage, Exception? exception = null)
        {
            WriteLine("ERROR", category, errorCode, safeMessage, exception);
        }

        private void WriteLine(string level, string category, string errorCode, string message, Exception? ex)
        {
            try
            {
                lock (_sync)
                {
                    if (!Directory.Exists(_logDirectory))
                    {
                        Directory.CreateDirectory(_logDirectory);
                    }

                    var today = DateTime.Now;
                    var path = Path.Combine(_logDirectory, $"labelcraft-{today:yyyyMMdd}.log");

                    if (File.Exists(path) && new FileInfo(path).Length >= _maxFileBytes)
                    {
                        var rolled = Path.Combine(_logDirectory, $"labelcraft-{today:yyyyMMdd-HHmmss}.log");
                        File.Move(path, rolled);
                    }

                    var sb = new StringBuilder();
                    sb.Append(today.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                      .Append(" [").Append(level).Append("] ")
                      .Append('[').Append(category).Append("] ")
                      .Append('[').Append(errorCode).Append("] ")
                      .Append(message);

                    if (ex != null)
                    {
                        sb.Append(" | Exception: ").Append(ex.GetType().FullName).Append(": ").Append(ex.Message);
                    }
                    sb.AppendLine();

                    File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
                    CleanupOldLogs(today);
                }
            }
            catch
            {
                // Diagnostic logging must never crash printing or UI flows.
            }
        }

        private void CleanupOldLogs(DateTime now)
        {
            try
            {
                var cutoff = now.AddDays(-_retentionDays);
                foreach (var file in Directory.GetFiles(_logDirectory, "labelcraft-*.log"))
                {
                    if (File.GetLastWriteTime(file) < cutoff)
                    {
                        File.Delete(file);
                    }
                }
            }
            catch
            {
                // Best-effort retention cleanup.
            }
        }
    }
}
