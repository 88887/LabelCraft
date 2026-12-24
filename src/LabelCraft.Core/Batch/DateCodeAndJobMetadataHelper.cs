using System;
using System.Collections.Generic;
using System.Globalization;

namespace LabelCraft.Core.Batch
{
    /// <summary>
    /// Wave 3 (T2.30): Manufacturing date code encoding (ISO 8601 week number, Julian day,
    /// custom year/month letter mapping tables) and print job metadata tokens.
    /// </summary>
    public static class DateCodeAndJobMetadataHelper
    {
        public static readonly string[] DefaultHexMonthCodes =
            { "1", "2", "3", "4", "5", "6", "7", "8", "9", "A", "B", "C" };

        public static readonly string[] DefaultAlphaMonthCodes =
            { "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L" };

        /// <summary>Returns ISO 8601 week of year (1..53).</summary>
        public static int GetIso8601WeekOfYear(DateTime date)
        {
            var cal = CultureInfo.InvariantCulture.Calendar;
            var day = cal.GetDayOfWeek(date);
            if (day >= DayOfWeek.Monday && day <= DayOfWeek.Wednesday)
            {
                date = date.AddDays(3);
            }
            return cal.GetWeekOfYear(date, CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
        }

        /// <summary>Returns 3-digit Julian day of year ("001".."366").</summary>
        public static string GetJulianDay3(DateTime date)
        {
            return date.DayOfYear.ToString("D3", CultureInfo.InvariantCulture);
        }

        /// <summary>Maps year to a custom letter code (e.g., baseYear=2020 -> 'A', 2026 -> 'G').</summary>
        public static string MapYearCode(DateTime date, int baseYear = 2020, string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ")
        {
            if (string.IsNullOrEmpty(alphabet)) throw new ArgumentException("Alphabet cannot be empty.", nameof(alphabet));
            var offset = date.Year - baseYear;
            var idx = ((offset % alphabet.Length) + alphabet.Length) % alphabet.Length;
            return alphabet[idx].ToString();
        }

        /// <summary>Maps month (1..12) using a 12-entry custom code table (default 1-9, A, B, C).</summary>
        public static string MapMonthCode(DateTime date, IReadOnlyList<string>? monthCodes = null)
        {
            var table = monthCodes ?? DefaultHexMonthCodes;
            if (table.Count < 12) throw new ArgumentException("Month code table must contain 12 entries.", nameof(monthCodes));
            return table[date.Month - 1];
        }

        /// <summary>Builds standard print job metadata dictionary for template/SDK binding.</summary>
        public static Dictionary<string, string> BuildJobMetadata(
            int pageIndexOneBased,
            int totalPages,
            string? templateName,
            string? printerName)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["JOB_PAGE_INDEX"] = Math.Max(1, pageIndexOneBased).ToString(CultureInfo.InvariantCulture),
                ["JOB_TOTAL_PAGES"] = Math.Max(1, totalPages).ToString(CultureInfo.InvariantCulture),
                ["JOB_TEMPLATE_NAME"] = templateName ?? string.Empty,
                ["JOB_PRINTER_NAME"] = printerName ?? string.Empty,
                ["JOB_MACHINE_NAME"] = Environment.MachineName ?? string.Empty,
                ["JOB_USER_NAME"] = Environment.UserName ?? string.Empty
            };
        }
    }
}
