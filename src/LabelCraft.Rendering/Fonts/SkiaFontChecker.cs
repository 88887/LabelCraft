using System;
using System.Collections.Generic;
using LabelCraft.Core.Models;
using SkiaSharp;

namespace LabelCraft.Rendering.Fonts
{
    public interface IFontChecker
    {
        bool IsFontInstalled(string fontFamily);
        IReadOnlyList<string> FindMissingFonts(LabelTemplate template);
    }

    public static class FontCheckerExtensions
    {
        public static IReadOnlyList<string> FindMissingFonts(
            this IFontChecker checker,
            LabelTemplate template,
            IEnumerable<LabelElement>? elements)
        {
            if (checker == null) throw new ArgumentNullException(nameof(checker));
            if (template == null) throw new ArgumentNullException(nameof(template));

            var missing = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var targetElements = elements ?? template.Elements;
            if (targetElements == null)
            {
                return missing;
            }

            foreach (var element in targetElements)
            {
                string? fontFamily = null;
                if (element is TextElement text)
                {
                    fontFamily = text.FontFamily;
                }
                else if (element is BarcodeElement barcode && barcode.ShowHumanReadableText)
                {
                    fontFamily = barcode.HriFontFamily;
                }

                if (!string.IsNullOrWhiteSpace(fontFamily) &&
                    seen.Add(fontFamily!) &&
                    !checker.IsFontInstalled(fontFamily!))
                {
                    missing.Add(fontFamily!);
                }
            }

            return missing;
        }
    }

    public sealed class SkiaFontChecker : IFontChecker
    {
        private readonly HashSet<string> _installedFamilies;

        public SkiaFontChecker()
        {
            _installedFamilies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var family in SKFontManager.Default.FontFamilies)
            {
                if (!string.IsNullOrWhiteSpace(family))
                {
                    _installedFamilies.Add(family);
                }
            }
        }

        public bool IsFontInstalled(string fontFamily)
        {
            if (string.IsNullOrWhiteSpace(fontFamily))
            {
                return false;
            }

            return _installedFamilies.Contains(fontFamily.Trim());
        }

        public IReadOnlyList<string> FindMissingFonts(LabelTemplate template)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));

            var missing = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var element in template.Elements)
            {
                string? fontFamily = null;
                if (element is TextElement text)
                {
                    fontFamily = text.FontFamily;
                }
                else if (element is BarcodeElement barcode && barcode.ShowHumanReadableText)
                {
                    fontFamily = barcode.HriFontFamily;
                }

                if (!string.IsNullOrWhiteSpace(fontFamily) &&
                    seen.Add(fontFamily!) &&
                    !IsFontInstalled(fontFamily!))
                {
                    missing.Add(fontFamily!);
                }
            }

            return missing;
        }
    }
}
