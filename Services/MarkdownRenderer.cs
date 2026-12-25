using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace LiteAIChat.Services
{
    public static class MarkdownRenderer
    {
        private static readonly Regex OrderedListRegex = new Regex(@"^\s*(\d+)\.\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex UnorderedListRegex = new Regex(@"^\s*[-*+]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex HeadingRegex = new Regex(@"^(#{1,6})\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex TableSeparatorRegex = new Regex(@"^\s*\|?(\s*:?-{2,}:?\s*\|)+\s*:?-{2,}:?\s*\|?\s*$", RegexOptions.Compiled);

        public static FlowDocument Render(string markdown, bool renderAsMarkdown)
        {
            var doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI, sans-serif"),
                FontSize = 15.5,
                LineHeight = 27
            };

            if (string.IsNullOrEmpty(markdown))
                return doc;

            if (!renderAsMarkdown)
            {
                var p = new Paragraph(new Run(markdown)) { Margin = new Thickness(0) };
                doc.Blocks.Add(p);
                return doc;
            }

            var lines = markdown.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            int i = 0;

            while (i < lines.Length)
            {
                var line = lines[i];

                if (string.IsNullOrWhiteSpace(line))
                {
                    i++;
                    continue;
                }

                // Fenced code block: ```lang ... ```
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("```"))
                {
                    var lang = trimmed.Substring(3).Trim();
                    var codeSb = new StringBuilder();
                    i++;
                    while (i < lines.Length && !lines[i].TrimStart().StartsWith("```"))
                    {
                        if (codeSb.Length > 0) codeSb.Append('\n');
                        codeSb.Append(lines[i]);
                        i++;
                    }
                    if (i < lines.Length && lines[i].TrimStart().StartsWith("```"))
                        i++;

                    doc.Blocks.Add(BuildCodeBlock(lang, codeSb.ToString()));
                    continue;
                }

                // Block math: $$ ... $$ or \[ ... \]
                if (MathFormulaHelper.IsBlockMathStart(trimmed)
                    && MathFormulaHelper.TryConsumeBlockMath(lines, ref i, out var blockFormula, out var rawMathBlock))
                {
                    var mathBlock = MathFormulaHelper.TryBuildBlockMath(blockFormula, 15.0, "TextPrimaryBrush");
                    doc.Blocks.Add(mathBlock ?? new Paragraph(new Run(rawMathBlock)) { Margin = new Thickness(0, 0, 0, 6) });
                    continue;
                }

                // Horizontal rule
                if (IsHorizontalRule(trimmed))
                {
                    var rule = new Border
                    {
                        Height = 1,
                        Margin = new Thickness(0, 8, 0, 8),
                        SnapsToDevicePixels = true
                    };
                    rule.SetResourceReference(Border.BackgroundProperty, "BorderBrushTheme");
                    doc.Blocks.Add(new BlockUIContainer(rule) { Margin = new Thickness(0) });
                    i++;
                    continue;
                }

                // Heading
                var headingMatch = HeadingRegex.Match(trimmed);
                if (headingMatch.Success)
                {
                    int level = headingMatch.Groups[1].Value.Length;
                    var headingText = headingMatch.Groups[2].Value.Trim();
                    var p = new Paragraph
                    {
                        FontWeight = FontWeights.Bold,
                        FontSize = level switch
                        {
                            1 => 23.0,
                            2 => 20.0,
                            3 => 17.5,
                            _ => 15.5
                        },
                        Margin = new Thickness(0, doc.Blocks.Count == 0 ? 0 : 10, 0, 5)
                    };
                    AppendInlines(p.Inlines, headingText, p.FontSize, "TextPrimaryBrush");
                    doc.Blocks.Add(p);
                    i++;
                    continue;
                }

                // Table (header + separator row)
                if (i + 1 < lines.Length && line.Contains("|") && TableSeparatorRegex.IsMatch(lines[i + 1]))
                {
                    var tableRows = new List<string[]> { SplitTableRow(line) };
                    i += 2; // skip header and separator
                    while (i < lines.Length && lines[i].Contains("|") && !string.IsNullOrWhiteSpace(lines[i]))
                    {
                        tableRows.Add(SplitTableRow(lines[i]));
                        i++;
                    }
                    doc.Blocks.Add(BuildTable(tableRows));
                    continue;
                }

                // Blockquote
                if (trimmed.StartsWith(">"))
                {
                    var quoteSb = new StringBuilder();
                    while (i < lines.Length && lines[i].TrimStart().StartsWith(">"))
                    {
                        var qLine = lines[i].TrimStart().Substring(1);
                        if (qLine.StartsWith(" ")) qLine = qLine.Substring(1);
                        if (quoteSb.Length > 0) quoteSb.Append('\n');
                        quoteSb.Append(qLine);
                        i++;
                    }

                    var quotePanel = new StackPanel();
                    var quoteLines = quoteSb.ToString().Split('\n');
                    foreach (var ql in quoteLines)
                    {
                        var tb = new TextBlock
                        {
                            TextWrapping = TextWrapping.Wrap,
                            FontSize = 15,
                            LineHeight = 25
                        };
                        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                        AppendInlines(tb.Inlines, ql, tb.FontSize, "TextSecondaryBrush");
                        quotePanel.Children.Add(tb);
                    }

                    var quoteBorder = new Border
                    {
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        CornerRadius = new CornerRadius(0, 10, 10, 0),
                        Padding = new Thickness(14, 8, 12, 8),
                        Margin = new Thickness(0, 4, 0, 8),
                        Child = quotePanel
                    };
                    quoteBorder.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
                    quoteBorder.SetResourceReference(Border.BackgroundProperty, "BgSurfaceBrush");
                    doc.Blocks.Add(new BlockUIContainer(quoteBorder) { Margin = new Thickness(0) });
                    continue;
                }

                // Unordered list
                if (UnorderedListRegex.IsMatch(line))
                {
                    var list = new List
                    {
                        MarkerStyle = TextMarkerStyle.Disc,
                        MarkerOffset = 6,
                        Padding = new Thickness(18, 0, 0, 0),
                        Margin = new Thickness(0, 2, 0, 6)
                    };
                    while (i < lines.Length)
                    {
                        var m = UnorderedListRegex.Match(lines[i]);
                        if (!m.Success) break;
                        var itemPara = new Paragraph { Margin = new Thickness(0, 2, 0, 2) };
                        AppendInlines(itemPara.Inlines, m.Groups[1].Value, 15.5, "TextPrimaryBrush");
                        list.ListItems.Add(new ListItem(itemPara));
                        i++;
                    }
                    doc.Blocks.Add(list);
                    continue;
                }

                // Ordered list
                if (OrderedListRegex.IsMatch(line))
                {
                    var list = new List
                    {
                        MarkerStyle = TextMarkerStyle.Decimal,
                        MarkerOffset = 6,
                        Padding = new Thickness(20, 0, 0, 0),
                        Margin = new Thickness(0, 2, 0, 6)
                    };
                    while (i < lines.Length)
                    {
                        var m = OrderedListRegex.Match(lines[i]);
                        if (!m.Success) break;
                        var itemPara = new Paragraph { Margin = new Thickness(0, 2, 0, 2) };
                        AppendInlines(itemPara.Inlines, m.Groups[2].Value, 15.5, "TextPrimaryBrush");
                        list.ListItems.Add(new ListItem(itemPara));
                        i++;
                    }
                    doc.Blocks.Add(list);
                    continue;
                }

                // Normal paragraph
                var para = new Paragraph { Margin = new Thickness(0, 0, 0, 6) };
                bool firstLine = true;
                while (i < lines.Length && !IsBlockStart(lines, i))
                {
                    if (!firstLine) para.Inlines.Add(new LineBreak());
                    AppendInlines(para.Inlines, lines[i], 15.5, "TextPrimaryBrush");
                    firstLine = false;
                    i++;
                }
                doc.Blocks.Add(para);
            }

            if (doc.Blocks.LastBlock != null)
            {
                doc.Blocks.LastBlock.Margin = new Thickness(
                    doc.Blocks.LastBlock.Margin.Left,
                    doc.Blocks.LastBlock.Margin.Top,
                    doc.Blocks.LastBlock.Margin.Right,
                    0);
            }

            return doc;
        }

        private static bool IsHorizontalRule(string trimmed)
        {
            if (trimmed.Length < 3) return false;
            var compact = trimmed.Replace(" ", "");
            if (compact.Length < 3) return false;
            char ch = compact[0];
            if (ch != '-' && ch != '*' && ch != '_') return false;
            for (int k = 1; k < compact.Length; k++)
            {
                if (compact[k] != ch) return false;
            }
            return true;
        }

        private static bool IsBlockStart(string[] lines, int idx)
        {
            var line = lines[idx];
            if (string.IsNullOrWhiteSpace(line)) return true;
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```")) return true;
            if (MathFormulaHelper.IsBlockMathStart(trimmed))
            {
                int probe = idx;
                if (MathFormulaHelper.TryConsumeBlockMath(lines, ref probe, out _, out _))
                    return true;
            }
            if (trimmed.StartsWith(">")) return true;
            if (IsHorizontalRule(trimmed)) return true;
            if (HeadingRegex.IsMatch(trimmed)) return true;
            if (UnorderedListRegex.IsMatch(line)) return true;
            if (OrderedListRegex.IsMatch(line)) return true;
            if (idx + 1 < lines.Length && line.Contains("|") && TableSeparatorRegex.IsMatch(lines[idx + 1])) return true;
            return false;
        }

        private static Block BuildCodeBlock(string lang, string code)
        {
            var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var langText = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(lang) ? "code" : lang,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 0, 0)
            };
            langText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Grid.SetColumn(langText, 0);
            headerGrid.Children.Add(langText);

            var copyIcon = new TextBlock
            {
                Text = "\uE8C8",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            };
            var copyLabel = new TextBlock
            {
                Text = Loc.Copy,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            var copyContent = new StackPanel { Orientation = Orientation.Horizontal };
            copyContent.Children.Add(copyIcon);
            copyContent.Children.Add(copyLabel);

            var copyBtn = new Button
            {
                Content = copyContent,
                Padding = new Thickness(8, 4, 8, 4),
                Cursor = Cursors.Hand,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                ToolTip = Loc.CopyCodeTooltip
            };
            var actionStyle = Application.Current?.TryFindResource("MsgActionButtonStyle") as Style;
            if (actionStyle != null)
                copyBtn.Style = actionStyle;
            else
                copyBtn.SetResourceReference(Button.ForegroundProperty, "AccentBrush");
            copyBtn.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(code);
                    copyLabel.Text = Loc.Copied;
                    copyIcon.Text = "\uE73E";
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                    timer.Tick += (ts, te) =>
                    {
                        timer.Stop();
                        copyLabel.Text = Loc.Copy;
                        copyIcon.Text = "\uE8C8";
                    };
                    timer.Start();
                }
                catch { }
            };
            Grid.SetColumn(copyBtn, 1);
            headerGrid.Children.Add(copyBtn);

            var codeBox = new TextBox
            {
                Text = code,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"),
                FontSize = 13,
                TextWrapping = TextWrapping.NoWrap,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0)
            };
            codeBox.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
            codeBox.SetResourceReference(TextBox.CaretBrushProperty, "AccentBrush");
            codeBox.PreviewMouseWheel += (s, e) =>
            {
                if (!e.Handled)
                {
                    e.Handled = true;
                    var bubble = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                    {
                        RoutedEvent = UIElement.MouseWheelEvent,
                        Source = s
                    };
                    if (codeBox.Parent is UIElement parent)
                        parent.RaiseEvent(bubble);
                }
            };

            var stack = new StackPanel();
            stack.Children.Add(headerGrid);
            stack.Children.Add(codeBox);

            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 9, 12, 10),
                Margin = new Thickness(0, 4, 0, 10),
                Child = stack
            };
            card.SetResourceReference(Border.BackgroundProperty, "BgCodeBlockBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

            return new BlockUIContainer(card) { Margin = new Thickness(0) };
        }

        private static string[] SplitTableRow(string line)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("|")) trimmed = trimmed.Substring(1);
            if (trimmed.EndsWith("|")) trimmed = trimmed.Substring(0, trimmed.Length - 1);
            var parts = trimmed.Split('|');
            for (int k = 0; k < parts.Length; k++)
                parts[k] = parts[k].Trim();
            return parts;
        }

        private static Table BuildTable(List<string[]> rows)
        {
            int colCount = 0;
            foreach (var r in rows)
                if (r.Length > colCount) colCount = r.Length;

            var table = new Table
            {
                CellSpacing = 0,
                Margin = new Thickness(0, 4, 0, 8),
                BorderThickness = new Thickness(1)
            };
            table.SetResourceReference(Table.BorderBrushProperty, "BorderBrushTheme");

            for (int c = 0; c < colCount; c++)
                table.Columns.Add(new TableColumn());

            var group = new TableRowGroup();
            for (int r = 0; r < rows.Count; r++)
            {
                var tr = new TableRow();
                bool isHeader = r == 0;
                if (isHeader)
                    tr.SetResourceReference(TableRow.BackgroundProperty, "BgSurfaceBrush");

                for (int c = 0; c < colCount; c++)
                {
                    var cellText = c < rows[r].Length ? rows[r][c] : "";
                    var p = new Paragraph
                    {
                        Margin = new Thickness(0),
                        FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal,
                        FontSize = 12.5
                    };
                    AppendInlines(p.Inlines, cellText, p.FontSize, "TextPrimaryBrush");

                    var cell = new TableCell(p)
                    {
                        Padding = new Thickness(8, 5, 8, 5),
                        BorderThickness = new Thickness(0, 0, c < colCount - 1 ? 1 : 0, r < rows.Count - 1 ? 1 : 0)
                    };
                    cell.SetResourceReference(TableCell.BorderBrushProperty, "BorderBrushTheme");
                    tr.Cells.Add(cell);
                }
                group.Rows.Add(tr);
            }
            table.RowGroups.Add(group);
            return table;
        }

        private static void AppendInlines(
            InlineCollection inlines,
            string text,
            double fontSize = 15.5,
            string foregroundBrushKey = "TextPrimaryBrush")
        {
            if (string.IsNullOrEmpty(text)) return;

            int pos = 0;
            var plain = new StringBuilder();

            void FlushPlain()
            {
                if (plain.Length > 0)
                {
                    inlines.Add(new Run(plain.ToString()));
                    plain.Clear();
                }
            }

            while (pos < text.Length)
            {
                // Inline code `...`
                if (text[pos] == '`')
                {
                    int end = text.IndexOf('`', pos + 1);
                    if (end > pos)
                    {
                        FlushPlain();
                        var codeText = text.Substring(pos + 1, end - pos - 1);
                        var run = new Run(" " + codeText + " ")
                        {
                            FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"),
                            FontSize = 13
                        };
                        run.SetResourceReference(Run.BackgroundProperty, "BgInlineCodeBrush");
                        run.SetResourceReference(Run.ForegroundProperty, "TextPrimaryBrush");
                        inlines.Add(run);
                        pos = end + 1;
                        continue;
                    }
                }

                // Inline math \(...\), \[...\], $$...$$, or $...$ (before emphasis to protect _ and *)
                if (MathFormulaHelper.TryMatchInlineMath(text, pos, out var inlineFormula, out int mathEnd))
                {
                    var mathInline = MathFormulaHelper.TryBuildInlineMath(inlineFormula, fontSize, foregroundBrushKey);
                    if (mathInline != null)
                    {
                        FlushPlain();
                        inlines.Add(mathInline);
                    }
                    else
                    {
                        plain.Append(text, pos, mathEnd - pos);
                    }
                    pos = mathEnd;
                    continue;
                }

                // Link [label](url)
                if (text[pos] == '[')
                {
                    int closeBracket = text.IndexOf(']', pos + 1);
                    if (closeBracket > pos && closeBracket + 1 < text.Length && text[closeBracket + 1] == '(')
                    {
                        int closeParen = text.IndexOf(')', closeBracket + 2);
                        if (closeParen > closeBracket + 1)
                        {
                            var label = text.Substring(pos + 1, closeBracket - pos - 1);
                            var url = text.Substring(closeBracket + 2, closeParen - closeBracket - 2).Trim();
                            if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
                                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                            {
                                FlushPlain();
                                var link = new Hyperlink(new Run(label)) { NavigateUri = uri };
                                link.SetResourceReference(Hyperlink.ForegroundProperty, "AccentBrush");
                                link.RequestNavigate += (s, e) =>
                                {
                                    try
                                    {
                                        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
                                    }
                                    catch { }
                                    e.Handled = true;
                                };
                                inlines.Add(link);
                                pos = closeParen + 1;
                                continue;
                            }
                        }
                    }
                }

                // Bold+Italic ***...***
                if (pos + 2 < text.Length && text[pos] == '*' && text[pos + 1] == '*' && text[pos + 2] == '*')
                {
                    int end = text.IndexOf("***", pos + 3, StringComparison.Ordinal);
                    if (end > pos + 3)
                    {
                        FlushPlain();
                        var span = new Span { FontWeight = FontWeights.Bold, FontStyle = FontStyles.Italic };
                        AppendInlines(span.Inlines, text.Substring(pos + 3, end - pos - 3), fontSize, foregroundBrushKey);
                        inlines.Add(span);
                        pos = end + 3;
                        continue;
                    }
                }

                // Bold **...** or __...__
                if (pos + 1 < text.Length && ((text[pos] == '*' && text[pos + 1] == '*') || (text[pos] == '_' && text[pos + 1] == '_')))
                {
                    string marker = text.Substring(pos, 2);
                    int end = text.IndexOf(marker, pos + 2, StringComparison.Ordinal);
                    if (end > pos + 2)
                    {
                        FlushPlain();
                        var bold = new Bold();
                        AppendInlines(bold.Inlines, text.Substring(pos + 2, end - pos - 2), fontSize, foregroundBrushKey);
                        inlines.Add(bold);
                        pos = end + 2;
                        continue;
                    }
                }

                // Strikethrough ~~...~~
                if (pos + 1 < text.Length && text[pos] == '~' && text[pos + 1] == '~')
                {
                    int end = text.IndexOf("~~", pos + 2, StringComparison.Ordinal);
                    if (end > pos + 2)
                    {
                        FlushPlain();
                        var strike = new Span { TextDecorations = TextDecorations.Strikethrough };
                        AppendInlines(strike.Inlines, text.Substring(pos + 2, end - pos - 2), fontSize, foregroundBrushKey);
                        inlines.Add(strike);
                        pos = end + 2;
                        continue;
                    }
                }

                // Italic *...*
                if (text[pos] == '*' && (pos + 1 < text.Length && text[pos + 1] != ' '))
                {
                    int end = text.IndexOf('*', pos + 1);
                    if (end > pos + 1)
                    {
                        FlushPlain();
                        var italic = new Italic();
                        AppendInlines(italic.Inlines, text.Substring(pos + 1, end - pos - 1), fontSize, foregroundBrushKey);
                        inlines.Add(italic);
                        pos = end + 1;
                        continue;
                    }
                }

                plain.Append(text[pos]);
                pos++;
            }

            FlushPlain();
        }
    }
}
