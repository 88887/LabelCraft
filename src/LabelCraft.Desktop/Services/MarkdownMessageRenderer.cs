using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace LabelCraft.Desktop.Services
{
    /// <summary>
    /// Lightweight zero-dependency native WPF Markdown renderer inspired by T3 Code styling:
    /// headings, bold/italic/strikethrough, inline code highlights, bullet/ordered lists,
    /// blockquotes, syntax-highlighted code cards with copy button, and Markdown tables.
    /// </summary>
    internal static class MarkdownMessageRenderer
    {
        private static readonly Brush PrimaryTextBrush = CreateFrozenBrush("#0F172A");
        private static readonly Brush SecondaryTextBrush = CreateFrozenBrush("#334155");
        private static readonly Brush MutedTextBrush = CreateFrozenBrush("#64748B");
        private static readonly Brush InlineCodeBgBrush = CreateFrozenBrush("#EFF3F8");
        private static readonly Brush InlineCodeFgBrush = CreateFrozenBrush("#0055AA");
        private static readonly Brush QuoteBorderBrush = CreateFrozenBrush("#0066CC");
        private static readonly Brush QuoteBgBrush = CreateFrozenBrush("#F1F5F9");
        private static readonly Brush CodeBlockBgBrush = CreateFrozenBrush("#F8FAFC");
        private static readonly Brush CodeBlockHeaderBgBrush = CreateFrozenBrush("#EEF2F6");
        private static readonly Brush BorderSubtleBrush = CreateFrozenBrush("#DCE3EC");
        private static readonly Brush TableHeaderBgBrush = CreateFrozenBrush("#F1F5F9");
        private static readonly Brush TableAltRowBgBrush = CreateFrozenBrush("#FAFBFD");

        private static readonly Brush JsonKeyBrush = CreateFrozenBrush("#0550AE");
        private static readonly Brush JsonStringBrush = CreateFrozenBrush("#116329");
        private static readonly Brush JsonNumberBrush = CreateFrozenBrush("#8250DF");
        private static readonly Brush JsonKeywordBrush = CreateFrozenBrush("#CF222E");

        private static readonly FontFamily MonoFont = new FontFamily("Consolas, Cascadia Mono, Courier New");

        private static readonly Regex OrderedListRegex = new Regex(@"^\s*(\d+)\.\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex BulletListRegex = new Regex(@"^\s*[-*•]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex HeadingRegex = new Regex(@"^(#{1,4})\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex InlineTokenRegex = new Regex(
            @"`([^`]+)`|\*\*([^*]+)\*\*|__([^_]+)__|~~([^~]+)~~|\*([^*]+)\*",
            RegexOptions.Compiled);
        private static readonly Regex JsonTokenRegex = new Regex(
            @"""(?:\\.|[^""\\])*""(?=\s*:)|""(?:\\.|[^""\\])*""|\b(?:true|false|null)\b|-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?",
            RegexOptions.Compiled);

        public static UIElement CreateMessageView(string markdown, Brush? baseForeground = null)
        {
            var fg = baseForeground ?? PrimaryTextBrush;
            var root = new StackPanel { Orientation = Orientation.Vertical };
            var normalized = (markdown ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
            var lines = normalized.Split('\n');

            var i = 0;
            while (i < lines.Length)
            {
                var line = lines[i];

                if (string.IsNullOrWhiteSpace(line))
                {
                    i++;
                    continue;
                }

                // 1. Fenced code block (```lang ... ```)
                var trimmedStart = line.TrimStart();
                if (trimmedStart.StartsWith("```", StringComparison.Ordinal))
                {
                    var lang = trimmedStart.Substring(3).Trim();
                    var codeLines = new List<string>();
                    i++;
                    while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                    {
                        codeLines.Add(lines[i]);
                        i++;
                    }
                    if (i < lines.Length) i++; // skip closing ```

                    root.Children.Add(BuildCodeBlockCard(lang, string.Join("\n", codeLines)));
                    continue;
                }

                // 2. Horizontal rule (--- / ***)
                if (IsHorizontalRule(trimmedStart))
                {
                    root.Children.Add(new Border
                    {
                        Height = 1,
                        Background = BorderSubtleBrush,
                        Margin = new Thickness(0, 6, 0, 6)
                    });
                    i++;
                    continue;
                }

                // 3. Heading (# .. ####)
                var headingMatch = HeadingRegex.Match(line);
                if (headingMatch.Success)
                {
                    var level = headingMatch.Groups[1].Value.Length;
                    var text = headingMatch.Groups[2].Value.Trim();
                    var fontSize = level switch
                    {
                        1 => 14.5,
                        2 => 13.5,
                        3 => 12.5,
                        _ => 12.0
                    };
                    var para = BuildSelectableRichText(
                        text,
                        fg,
                        fontSize,
                        FontWeights.SemiBold,
                        new Thickness(0, root.Children.Count == 0 ? 0 : 6, 0, 3));
                    root.Children.Add(para);
                    i++;
                    continue;
                }

                // 4. Blockquote (> ...)
                if (trimmedStart.StartsWith(">", StringComparison.Ordinal))
                {
                    var quoteLines = new List<string>();
                    while (i < lines.Length && lines[i].TrimStart().StartsWith(">", StringComparison.Ordinal))
                    {
                        var q = lines[i].TrimStart();
                        q = q.Length > 1 ? q.Substring(1).TrimStart() : string.Empty;
                        quoteLines.Add(q);
                        i++;
                    }
                    root.Children.Add(BuildBlockquoteCard(string.Join("\n", quoteLines)));
                    continue;
                }

                // 5. Markdown Table (header | ... + separator | --- |)
                if (line.Contains('|') && i + 1 < lines.Length && IsTableSeparatorLine(lines[i + 1]))
                {
                    var tableLines = new List<string> { line };
                    i += 2; // skip header & separator
                    while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && lines[i].Contains('|'))
                    {
                        tableLines.Add(lines[i]);
                        i++;
                    }
                    root.Children.Add(BuildTableElement(tableLines, fg));
                    continue;
                }

                // 6. Bullet or Ordered List block
                if (BulletListRegex.IsMatch(line) || OrderedListRegex.IsMatch(line))
                {
                    var listPanel = new StackPanel { Margin = new Thickness(0, 2, 0, 4) };
                    while (i < lines.Length)
                    {
                        var bMatch = BulletListRegex.Match(lines[i]);
                        var oMatch = OrderedListRegex.Match(lines[i]);
                        if (!bMatch.Success && !oMatch.Success)
                        {
                            break;
                        }

                        var marker = bMatch.Success ? "•" : oMatch.Groups[1].Value + ".";
                        var itemText = bMatch.Success ? bMatch.Groups[1].Value : oMatch.Groups[2].Value;
                        listPanel.Children.Add(BuildListItemRow(marker, itemText, fg));
                        i++;
                    }
                    root.Children.Add(listPanel);
                    continue;
                }

                // 7. Regular paragraph (merge consecutive non-special lines)
                var paraLines = new List<string>();
                while (i < lines.Length && !IsBlockBoundary(lines, i))
                {
                    paraLines.Add(lines[i]);
                    i++;
                }

                if (paraLines.Count > 0)
                {
                    root.Children.Add(BuildSelectableRichText(
                        string.Join("\n", paraLines),
                        fg,
                        12.0,
                        FontWeights.Normal,
                        new Thickness(0, 0, 0, 5)));
                }
                else
                {
                    i++;
                }
            }

            if (root.Children.Count == 0)
            {
                root.Children.Add(BuildSelectableRichText(string.Empty, fg, 12.0, FontWeights.Normal, new Thickness(0)));
            }

            return root;
        }

        private static bool IsBlockBoundary(string[] lines, int idx)
        {
            var line = lines[idx];
            if (string.IsNullOrWhiteSpace(line)) return true;
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal)) return true;
            if (trimmed.StartsWith(">", StringComparison.Ordinal)) return true;
            if (IsHorizontalRule(trimmed)) return true;
            if (HeadingRegex.IsMatch(line)) return true;
            if (BulletListRegex.IsMatch(line) || OrderedListRegex.IsMatch(line)) return true;
            if (line.Contains('|') && idx + 1 < lines.Length && IsTableSeparatorLine(lines[idx + 1])) return true;
            return false;
        }

        private static bool IsHorizontalRule(string trimmed)
        {
            if (trimmed.Length < 3) return false;
            var ch = trimmed[0];
            if (ch != '-' && ch != '*' && ch != '_') return false;
            var count = 0;
            foreach (var c in trimmed)
            {
                if (c == ch) count++;
                else if (c != ' ') return false;
            }
            return count >= 3;
        }

        private static bool IsTableSeparatorLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line) || !line.Contains('-')) return false;
            var cells = SplitTableRow(line);
            if (cells.Count == 0) return false;
            return cells.All(c => Regex.IsMatch(c.Trim(), @"^:?-{2,}:?$"));
        }

        private static List<string> SplitTableRow(string line)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("|", StringComparison.Ordinal)) trimmed = trimmed.Substring(1);
            if (trimmed.EndsWith("|", StringComparison.Ordinal)) trimmed = trimmed.Substring(0, trimmed.Length - 1);
            return trimmed.Split('|').Select(c => c.Trim()).ToList();
        }

        private static UIElement BuildListItemRow(string marker, string itemText, Brush fg)
        {
            var grid = new Grid { Margin = new Thickness(4, 1, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var bullet = new TextBlock
            {
                Text = marker,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = MutedTextBrush,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 0, 0)
            };
            Grid.SetColumn(bullet, 0);
            grid.Children.Add(bullet);

            var content = BuildSelectableRichText(itemText, fg, 12.0, FontWeights.Normal, new Thickness(0));
            Grid.SetColumn(content, 1);
            grid.Children.Add(content);
            return grid;
        }

        private static UIElement BuildBlockquoteCard(string text)
        {
            var border = new Border
            {
                Background = QuoteBgBrush,
                BorderBrush = QuoteBorderBrush,
                BorderThickness = new Thickness(3, 0, 0, 0),
                CornerRadius = new CornerRadius(0, 5, 5, 0),
                Padding = new Thickness(9, 6, 9, 6),
                Margin = new Thickness(0, 3, 0, 6)
            };
            border.Child = BuildSelectableRichText(text, SecondaryTextBrush, 11.5, FontWeights.Normal, new Thickness(0));
            return border;
        }

        private static UIElement BuildCodeBlockCard(string lang, string code)
        {
            var card = new Border
            {
                Background = CodeBlockBgBrush,
                BorderBrush = BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, 3, 0, 6)
            };

            var stack = new StackPanel();

            // Header bar with language tag and Copy button
            var header = new Border
            {
                Background = CodeBlockHeaderBgBrush,
                BorderBrush = BorderSubtleBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(5, 5, 0, 0),
                Padding = new Thickness(8, 3, 6, 3)
            };
            var headerDock = new DockPanel();

            var copyBtn = new Button
            {
                Content = "复制",
                FontSize = 10.5,
                Padding = new Thickness(7, 1, 7, 1),
                Height = 20,
                Background = Brushes.White,
                BorderBrush = BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                Foreground = SecondaryTextBrush,
                Cursor = Cursors.Hand
            };
            copyBtn.Click += (_, _) =>
            {
                try
                {
                    Clipboard.SetText(code ?? string.Empty);
                    copyBtn.Content = "已复制";
                }
                catch
                {
                }
            };
            DockPanel.SetDock(copyBtn, Dock.Right);
            headerDock.Children.Add(copyBtn);

            headerDock.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(lang) ? "code" : lang.ToLowerInvariant(),
                FontSize = 10.5,
                FontFamily = MonoFont,
                FontWeight = FontWeights.SemiBold,
                Foreground = MutedTextBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            header.Child = headerDock;
            stack.Children.Add(header);

            // Code body (selectable + basic JSON syntax highlighting)
            var doc = new FlowDocument
            {
                PagePadding = new Thickness(8, 6, 8, 6),
                FontFamily = MonoFont,
                FontSize = 11.0,
                LineHeight = 16.0
            };
            var para = new Paragraph { Margin = new Thickness(0) };
            var isJson = string.Equals(lang, "json", StringComparison.OrdinalIgnoreCase)
                         || (!string.IsNullOrWhiteSpace(code) && (code.TrimStart().StartsWith("{") || code.TrimStart().StartsWith("[")));
            if (isJson)
            {
                AppendJsonHighlightedInlines(para.Inlines, code);
            }
            else
            {
                para.Inlines.Add(new Run(code) { Foreground = PrimaryTextBrush });
            }
            doc.Blocks.Add(para);

            var rtb = CreateReadOnlyRichTextBox(doc);
            rtb.MaxHeight = 240;
            rtb.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            rtb.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            stack.Children.Add(rtb);

            card.Child = stack;
            return card;
        }

        private static UIElement BuildTableElement(List<string> tableLines, Brush fg)
        {
            var rows = tableLines.Select(SplitTableRow).ToList();
            var colCount = Math.Max(1, rows.Max(r => r.Count));

            var outer = new Border
            {
                BorderBrush = BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Margin = new Thickness(0, 3, 0, 6),
                Background = Brushes.White
            };

            var grid = new Grid();
            for (var c = 0; c < colCount; c++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            for (var r = 0; r < rows.Count; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var isHeader = r == 0;
                var rowCells = rows[r];

                for (var c = 0; c < colCount; c++)
                {
                    var cellText = c < rowCells.Count ? rowCells[c] : string.Empty;
                    var cellBorder = new Border
                    {
                        Background = isHeader ? TableHeaderBgBrush : (r % 2 == 0 ? TableAltRowBgBrush : Brushes.White),
                        BorderBrush = BorderSubtleBrush,
                        BorderThickness = new Thickness(c == 0 ? 0 : 1, r == 0 ? 0 : 1, 0, 0),
                        Padding = new Thickness(6, 4, 6, 4)
                    };
                    cellBorder.Child = BuildSelectableRichText(
                        cellText,
                        fg,
                        11.0,
                        isHeader ? FontWeights.SemiBold : FontWeights.Normal,
                        new Thickness(0));
                    Grid.SetRow(cellBorder, r);
                    Grid.SetColumn(cellBorder, c);
                    grid.Children.Add(cellBorder);
                }
            }

            outer.Child = grid;
            return outer;
        }

        private static RichTextBox BuildSelectableRichText(
            string inlineMarkdown,
            Brush foreground,
            double fontSize,
            FontWeight defaultWeight,
            Thickness margin)
        {
            var doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"),
                FontSize = fontSize,
                LineHeight = fontSize + 6.5
            };

            var para = new Paragraph
            {
                Margin = new Thickness(0),
                Foreground = foreground,
                FontWeight = defaultWeight
            };
            AppendFormattedInlines(para.Inlines, inlineMarkdown ?? string.Empty, foreground, defaultWeight);
            doc.Blocks.Add(para);

            var rtb = CreateReadOnlyRichTextBox(doc);
            rtb.Margin = margin;
            rtb.PreviewMouseWheel += ForwardMouseWheelToParent;
            return rtb;
        }

        private static RichTextBox CreateReadOnlyRichTextBox(FlowDocument doc)
        {
            return new RichTextBox
            {
                Document = doc,
                IsReadOnly = true,
                IsDocumentEnabled = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                Focusable = true,
                Cursor = Cursors.IBeam,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
        }

        private static void ForwardMouseWheelToParent(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || sender is not DependencyObject dep)
            {
                return;
            }

            e.Handled = true;
            var parent = VisualTreeHelper.GetParent(dep) as UIElement;
            if (parent != null)
            {
                var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                {
                    RoutedEvent = UIElement.MouseWheelEvent,
                    Source = sender
                };
                parent.RaiseEvent(forwarded);
            }
        }

        private static void AppendFormattedInlines(InlineCollection inlines, string text, Brush foreground, FontWeight defaultWeight)
        {
            var lastIndex = 0;
            foreach (Match match in InlineTokenRegex.Matches(text))
            {
                if (match.Index > lastIndex)
                {
                    inlines.Add(new Run(text.Substring(lastIndex, match.Index - lastIndex))
                    {
                        Foreground = foreground,
                        FontWeight = defaultWeight
                    });
                }

                if (match.Groups[1].Success)
                {
                    // `inline code`
                    inlines.Add(new Run(" " + match.Groups[1].Value + " ")
                    {
                        FontFamily = MonoFont,
                        FontSize = 11.2,
                        Background = InlineCodeBgBrush,
                        Foreground = InlineCodeFgBrush,
                        FontWeight = FontWeights.Medium
                    });
                }
                else if (match.Groups[2].Success || match.Groups[3].Success)
                {
                    // **bold** or __bold__
                    var boldText = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
                    inlines.Add(new Run(boldText)
                    {
                        Foreground = foreground,
                        FontWeight = FontWeights.Bold
                    });
                }
                else if (match.Groups[4].Success)
                {
                    // ~~strikethrough~~
                    inlines.Add(new Run(match.Groups[4].Value)
                    {
                        Foreground = MutedTextBrush,
                        TextDecorations = TextDecorations.Strikethrough
                    });
                }
                else if (match.Groups[5].Success)
                {
                    // *italic*
                    inlines.Add(new Run(match.Groups[5].Value)
                    {
                        Foreground = foreground,
                        FontStyle = FontStyles.Italic
                    });
                }

                lastIndex = match.Index + match.Length;
            }

            if (lastIndex < text.Length)
            {
                inlines.Add(new Run(text.Substring(lastIndex))
                {
                    Foreground = foreground,
                    FontWeight = defaultWeight
                });
            }
        }

        private static void AppendJsonHighlightedInlines(InlineCollection inlines, string code)
        {
            var lastIndex = 0;
            foreach (Match match in JsonTokenRegex.Matches(code ?? string.Empty))
            {
                if (match.Index > lastIndex)
                {
                    inlines.Add(new Run(code!.Substring(lastIndex, match.Index - lastIndex))
                    {
                        Foreground = SecondaryTextBrush
                    });
                }

                var val = match.Value;
                Brush brush;
                if (val.StartsWith("\"", StringComparison.Ordinal))
                {
                    var nextPos = match.Index + match.Length;
                    var isKey = nextPos < code!.Length && code.Substring(nextPos).TrimStart().StartsWith(":", StringComparison.Ordinal);
                    brush = isKey ? JsonKeyBrush : JsonStringBrush;
                }
                else if (val == "true" || val == "false" || val == "null")
                {
                    brush = JsonKeywordBrush;
                }
                else
                {
                    brush = JsonNumberBrush;
                }

                inlines.Add(new Run(val) { Foreground = brush });
                lastIndex = match.Index + match.Length;
            }

            if (lastIndex < (code?.Length ?? 0))
            {
                inlines.Add(new Run(code!.Substring(lastIndex))
                {
                    Foreground = SecondaryTextBrush
                });
            }
        }

        private static SolidColorBrush CreateFrozenBrush(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
    }
}
