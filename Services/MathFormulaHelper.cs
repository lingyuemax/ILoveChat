using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WpfMath;

namespace LiteAIChat.Services
{
    /// <summary>
    /// Normalizes LLM LaTeX syntax (including DeepSeek \( \) / \[ \] delimiters)
    /// and renders valid formulas into baseline-aligned WPF vector visuals.
    /// </summary>
    public static class MathFormulaHelper
    {
        private static readonly TexFormulaParser Parser = new TexFormulaParser();
        private const string MathTextFontName = "Microsoft YaHei UI";

        private static readonly (Regex Pattern, string Replacement)[] MacroNormalizations =
        {
            // Long and variant arrows
            (new Regex(@"\\longrightarrow\b", RegexOptions.Compiled), @"\rightarrow"),
            (new Regex(@"\\longleftarrow\b", RegexOptions.Compiled), @"\leftarrow"),
            (new Regex(@"\\longleftrightarrow\b", RegexOptions.Compiled), @"\leftrightarrow"),
            (new Regex(@"\\Longrightarrow\b", RegexOptions.Compiled), @"\Rightarrow"),
            (new Regex(@"\\Longleftarrow\b", RegexOptions.Compiled), @"\Leftarrow"),
            (new Regex(@"\\Longleftrightarrow\b", RegexOptions.Compiled), @"\Leftrightarrow"),
            (new Regex(@"\\hookrightarrow\b", RegexOptions.Compiled), @"\rightarrow"),
            (new Regex(@"\\hookleftarrow\b", RegexOptions.Compiled), @"\leftarrow"),
            (new Regex(@"\\implies\b", RegexOptions.Compiled), @"\Rightarrow"),
            (new Regex(@"\\impliedby\b", RegexOptions.Compiled), @"\Leftarrow"),
            (new Regex(@"\\iff\b", RegexOptions.Compiled), @"\Leftrightarrow"),
            (new Regex(@"\\mapsto\b", RegexOptions.Compiled), @"\to"),

            // Fractions, binomials, operators
            (new Regex(@"\\[dtc]frac\b", RegexOptions.Compiled), @"\frac"),
            (new Regex(@"\\[dt]binom\b", RegexOptions.Compiled), @"\binom"),
            (new Regex(@"\\bmod\b", RegexOptions.Compiled), @"\mathrm{mod}"),

            // Spacing and delimiter sizing
            (new Regex(@"\\qquad\b", RegexOptions.Compiled), @"\;\;\;\;"),
            (new Regex(@"\\quad\b", RegexOptions.Compiled), @"\;\;"),
            (new Regex(@"(?<!\\)\\ ", RegexOptions.Compiled), @"\;"),
            (new Regex(@"\\(?:big|Big|bigg|Bigg)[lrm]?(?=[^a-zA-Z]|$)", RegexOptions.Compiled), ""),
            (new Regex(@"\\\\\s*\[[^\]]*\]", RegexOptions.Compiled), @"\\"),

            // Relations, sets, dots, and misc symbols
            (new Regex(@"\\dots\b", RegexOptions.Compiled), @"\ldots"),
            (new Regex(@"\\vdots\b", RegexOptions.Compiled), @"\cdots"),
            (new Regex(@"\\ddots\b", RegexOptions.Compiled), @"\cdots"),
            (new Regex(@"\\leqslant\b", RegexOptions.Compiled), @"\le"),
            (new Regex(@"\\geqslant\b", RegexOptions.Compiled), @"\ge"),
            (new Regex(@"\\notin\b", RegexOptions.Compiled), @"\not\in"),
            (new Regex(@"\\nexists\b", RegexOptions.Compiled), @"\not\exists"),
            (new Regex(@"\\nmid\b", RegexOptions.Compiled), @"\not\mid"),
            (new Regex(@"\\varnothing\b", RegexOptions.Compiled), @"\emptyset"),
            (new Regex(@"\\(?:var)?subsetneq\b", RegexOptions.Compiled), @"\subset"),
            (new Regex(@"\\(?:var)?supsetneq\b", RegexOptions.Compiled), @"\supset"),
            (new Regex(@"\\smallsetminus\b", RegexOptions.Compiled), @"\setminus"),
            (new Regex(@"\\lvert\b", RegexOptions.Compiled), "|"),
            (new Regex(@"\\rvert\b", RegexOptions.Compiled), "|"),
            (new Regex(@"\\lVert\b", RegexOptions.Compiled), @"\|"),
            (new Regex(@"\\rVert\b", RegexOptions.Compiled), @"\|"),
            (new Regex(@"\\therefore\b", RegexOptions.Compiled), @"\Rightarrow"),
            (new Regex(@"\\because\b", RegexOptions.Compiled), @"\text{∵}"),
            (new Regex(@"\\angle\b", RegexOptions.Compiled), @"\text{∠}"),
            (new Regex(@"\\square\b", RegexOptions.Compiled), @"\text{□}"),
            (new Regex(@"\\blacksquare\b", RegexOptions.Compiled), @"\text{■}"),
            (new Regex(@"\\varkappa\b", RegexOptions.Compiled), @"\kappa"),

            // Layout-only directives unsupported by WpfMath
            (new Regex(@"\\(?:displaystyle|textstyle|scriptstyle|limits|nolimits|nonumber|notag|allowbreak)\b", RegexOptions.Compiled), "")
        };

        private static readonly Regex EnvironmentRegex = new Regex(
            @"\\begin\{(?<env>cases|matrix|bmatrix|Bmatrix|vmatrix|Vmatrix|array|aligned|align\*?|gathered|gather\*?|split|eqnarray\*?)\}(?<opt>\[[^\]]*\])?(?<body>[\s\S]*?)\\end\{\k<env>\}",
            RegexOptions.Compiled);

        private static readonly Regex TopLevelLineBreakRegex = new Regex(@"(?<!\\)\\\\", RegexOptions.Compiled);

        /// <summary>
        /// Checks whether the trimmed line begins a block-level math formula ($$ or \[).
        /// </summary>
        public static bool IsBlockMathStart(string trimmedLine)
        {
            if (string.IsNullOrEmpty(trimmedLine)) return false;
            return trimmedLine.StartsWith("$$", StringComparison.Ordinal)
                || trimmedLine.StartsWith(@"\[", StringComparison.Ordinal);
        }

        /// <summary>
        /// Attempts to consume a complete block-level math formula starting at lines[index].
        /// Returns false if the block delimiter is unclosed (e.g., while streaming), so the
        /// caller can fall back to standard line rendering.
        /// </summary>
        public static bool TryConsumeBlockMath(string[] lines, ref int index, out string formula, out string rawBlock)
        {
            formula = null;
            rawBlock = null;

            var firstTrimmed = lines[index].TrimStart();
            string closeDelimiter;
            int contentStart;

            if (firstTrimmed.StartsWith("$$", StringComparison.Ordinal))
            {
                closeDelimiter = "$$";
                contentStart = 2;
            }
            else if (firstTrimmed.StartsWith(@"\[", StringComparison.Ordinal))
            {
                closeDelimiter = @"\]";
                contentStart = 2;
            }
            else
            {
                return false;
            }

            // Single-line block formula: $$ ... $$ or \[ ... \]
            int sameLineClose = FindClosingDelimiter(firstTrimmed, contentStart, closeDelimiter);
            if (sameLineClose >= 0)
            {
                var trailing = firstTrimmed.Substring(sameLineClose + closeDelimiter.Length);
                if (!string.IsNullOrWhiteSpace(trailing))
                    return false;

                formula = firstTrimmed.Substring(contentStart, sameLineClose - contentStart).Trim();
                rawBlock = lines[index];
                index++;
                return true;
            }

            // Multi-line block formula
            var formulaSb = new StringBuilder();
            var rawSb = new StringBuilder();
            rawSb.Append(lines[index]);

            var firstRemainder = firstTrimmed.Substring(contentStart);
            if (!string.IsNullOrWhiteSpace(firstRemainder))
                formulaSb.Append(firstRemainder);

            int scan = index + 1;
            while (scan < lines.Length)
            {
                rawSb.Append('\n').Append(lines[scan]);
                var current = lines[scan];
                int closeIdx = FindClosingDelimiter(current, 0, closeDelimiter);
                if (closeIdx >= 0)
                {
                    var trailing = current.Substring(closeIdx + closeDelimiter.Length);
                    if (!string.IsNullOrWhiteSpace(trailing))
                        return false;

                    var beforeClose = current.Substring(0, closeIdx);
                    if (!string.IsNullOrWhiteSpace(beforeClose))
                    {
                        if (formulaSb.Length > 0) formulaSb.Append('\n');
                        formulaSb.Append(beforeClose);
                    }

                    formula = formulaSb.ToString().Trim();
                    rawBlock = rawSb.ToString();
                    index = scan + 1;
                    return true;
                }

                if (formulaSb.Length > 0) formulaSb.Append('\n');
                formulaSb.Append(current);
                scan++;
            }

            // Unclosed block math (likely mid-stream)
            return false;
        }

        /// <summary>
        /// Attempts to match an inline math span at text[pos] supporting \(...\), \[...\], $$...$$, and $...$.
        /// Currency amounts like "$5 ... $10" are rejected by outer-whitespace and trailing-digit checks.
        /// </summary>
        public static bool TryMatchInlineMath(string text, int pos, out string formula, out int endPos)
        {
            formula = null;
            endPos = -1;

            if (string.IsNullOrEmpty(text) || pos < 0 || pos >= text.Length)
                return false;

            // Skip escaped delimiters like \$ or \\(
            if (IsEscaped(text, pos))
                return false;

            // 1. DeepSeek-style inline \( ... \) or inline \[ ... \]
            if (pos + 1 < text.Length && text[pos] == '\\' && (text[pos + 1] == '(' || text[pos + 1] == '['))
            {
                string close = text[pos + 1] == '(' ? @"\)" : @"\]";
                int closeIdx = FindClosingDelimiter(text, pos + 2, close);
                if (closeIdx > pos + 2)
                {
                    var inner = text.Substring(pos + 2, closeIdx - pos - 2).Trim();
                    if (!string.IsNullOrEmpty(inner))
                    {
                        formula = inner;
                        endPos = closeIdx + 2;
                        return true;
                    }
                }
                return false;
            }

            // 2. Inline $$ ... $$
            if (pos + 1 < text.Length && text[pos] == '$' && text[pos + 1] == '$')
            {
                int closeIdx = FindClosingDelimiter(text, pos + 2, "$$");
                if (closeIdx > pos + 2)
                {
                    var inner = text.Substring(pos + 2, closeIdx - pos - 2).Trim();
                    if (!string.IsNullOrEmpty(inner))
                    {
                        formula = inner;
                        endPos = closeIdx + 2;
                        return true;
                    }
                }
                return false;
            }

            // 3. Standard inline $ ... $ with Pandoc/NextChat currency guards
            if (text[pos] == '$')
            {
                if (pos + 1 >= text.Length || char.IsWhiteSpace(text[pos + 1]))
                    return false;

                int searchFrom = pos + 1;
                while (searchFrom < text.Length)
                {
                    int closeIdx = text.IndexOf('$', searchFrom);
                    if (closeIdx < 0)
                        return false;

                    if (IsEscaped(text, closeIdx))
                    {
                        searchFrom = closeIdx + 1;
                        continue;
                    }

                    // Ignore $$ when scanning for single $
                    if (closeIdx + 1 < text.Length && text[closeIdx + 1] == '$')
                    {
                        searchFrom = closeIdx + 2;
                        continue;
                    }

                    // Closing $ cannot have leading whitespace or be followed by a digit ($5 and $10)
                    if (closeIdx > pos + 1
                        && !char.IsWhiteSpace(text[closeIdx - 1])
                        && (closeIdx + 1 >= text.Length || !char.IsDigit(text[closeIdx + 1])))
                    {
                        var inner = text.Substring(pos + 1, closeIdx - pos - 1).Trim();
                        if (!string.IsNullOrEmpty(inner))
                        {
                            formula = inner;
                            endPos = closeIdx + 1;
                            return true;
                        }
                    }

                    return false;
                }
            }

            return false;
        }

        /// <summary>
        /// Renders an inline formula into an InlineUIContainer aligned to the text baseline.
        /// Returns null if the formula cannot be parsed (caller falls back to raw text).
        /// </summary>
        public static InlineUIContainer TryBuildInlineMath(string rawLatex, double fontSize, string foregroundBrushKey)
        {
            double scale = Math.Max(11.0, fontSize * 1.07);
            if (!TryRenderGeometry(rawLatex, TexStyle.Text, scale, out var geometry, out var renderSize, out var baselineOffset))
                return null;

            double width = Math.Max(1.0, Math.Ceiling(renderSize.Width));
            double height = Math.Max(1.0, Math.Ceiling(Math.Max(renderSize.Height, geometry.Bounds.Bottom)));

            var path = CreateFormulaPath(geometry, width, height, rawLatex, foregroundBrushKey);
            path.Margin = new Thickness(2, 0, 2, 0);
            TextBlock.SetBaselineOffset(path, baselineOffset);

            return new InlineUIContainer(path)
            {
                BaselineAlignment = BaselineAlignment.Baseline
            };
        }

        /// <summary>
        /// Renders a display-style block formula inside a horizontally scrollable container.
        /// Returns null if the formula cannot be parsed (caller falls back to raw paragraph).
        /// </summary>
        public static Block TryBuildBlockMath(string rawLatex, double fontSize, string foregroundBrushKey)
        {
            double scale = Math.Max(14.0, fontSize * 1.25);
            if (!TryRenderGeometry(rawLatex, TexStyle.Display, scale, out var geometry, out var renderSize, out _))
                return null;

            double width = Math.Max(1.0, Math.Ceiling(Math.Max(renderSize.Width, geometry.Bounds.Right)));
            double height = Math.Max(1.0, Math.Ceiling(Math.Max(renderSize.Height, geometry.Bounds.Bottom)));

            var path = CreateFormulaPath(geometry, width, height, rawLatex, foregroundBrushKey);
            path.HorizontalAlignment = HorizontalAlignment.Center;
            path.Margin = new Thickness(4, 2, 4, 2);

            var viewer = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = path,
                Padding = new Thickness(0)
            };
            viewer.PreviewMouseWheel += BubbleMouseWheel;

            var card = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 4, 0, 8),
                Child = viewer
            };
            card.SetResourceReference(Border.BackgroundProperty, "BgSurfaceBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderBrushTheme");

            return new BlockUIContainer(card) { Margin = new Thickness(0) };
        }

        private static Path CreateFormulaPath(Geometry geometry, double width, double height, string rawLatex, string foregroundBrushKey)
        {
            var path = new Path
            {
                Data = geometry,
                Stretch = Stretch.None,
                Width = width,
                Height = height,
                VerticalAlignment = VerticalAlignment.Top,
                SnapsToDevicePixels = false,
                ToolTip = rawLatex
            };
            path.SetResourceReference(Shape.FillProperty, string.IsNullOrEmpty(foregroundBrushKey) ? "TextPrimaryBrush" : foregroundBrushKey);
            return path;
        }

        private static bool TryRenderGeometry(
            string rawLatex,
            TexStyle style,
            double scale,
            out Geometry geometry,
            out Size renderSize,
            out double baselineOffset)
        {
            geometry = null;
            renderSize = Size.Empty;
            baselineOffset = 0;

            if (string.IsNullOrWhiteSpace(rawLatex))
                return false;

            var normalized = NormalizeLatex(rawLatex);
            try
            {
                var texFormula = Parser.Parse(normalized);
                var renderer = texFormula.GetRenderer(style, scale, MathTextFontName);
                geometry = renderer.RenderToGeometry(0, 0);
                if (geometry == null || geometry.IsEmpty())
                    return false;

                geometry.Freeze();
                renderSize = renderer.RenderSize;
                baselineOffset = renderer.Box != null ? renderer.Box.Height * scale : renderSize.Height;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string NormalizeLatex(string latex)
        {
            var result = latex.Trim();

            // Rewrite environments (loop to handle nested environments)
            result = NormalizeEnvironments(result);

            // Rewrite single-argument commands with balanced braces (handles nested braces)
            result = RewriteOneArgCommand(result, @"\boxed", arg => "{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\fbox", arg => "{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\operatorname*", arg => @"\mathrm{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\operatorname", arg => @"\mathrm{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\mathbb", arg => @"\mathrm{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\mathbf", arg => @"\mathrm{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\mathfrak", arg => @"\mathrm{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\mathscr", arg => @"\mathrm{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\mathsf", arg => @"\mathrm{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\mathtt", arg => @"\mathrm{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\boldsymbol", arg => "{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\bm", arg => "{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\textbf", arg => @"\text{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\mbox", arg => @"\text{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\textit", arg => @"\mathit{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\pmod", arg => @"\;(\mathrm{mod}\; " + arg + ")");
            result = RewriteOneArgCommand(result, @"\underbrace", arg => "{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\overbrace", arg => "{" + arg + "}");
            result = RewriteOneArgCommand(result, @"\xrightarrow", _ => @"\rightarrow", allowOptionalBracketArg: true);
            result = RewriteOneArgCommand(result, @"\xleftarrow", _ => @"\leftarrow", allowOptionalBracketArg: true);
            result = RewriteOneArgCommand(result, @"\tag*", _ => "");
            result = RewriteOneArgCommand(result, @"\tag", _ => "");
            result = RewriteOneArgCommand(result, @"\label", _ => "");

            // Rewrite two-argument commands with balanced braces
            result = RewriteTwoArgCommand(result, @"\textcolor", (c, body) => @"\color{" + c + "}{" + body + "}");
            result = RewriteTwoArgCommand(result, @"\overset", (_, body) => "{" + body + "}");
            result = RewriteTwoArgCommand(result, @"\underset", (_, body) => "{" + body + "}");
            result = RewriteTwoArgCommand(result, @"\stackrel", (_, body) => "{" + body + "}");

            foreach (var (pattern, replacement) in MacroNormalizations)
            {
                result = pattern.Replace(result, replacement);
            }

            // If top-level formula contains \\ outside \matrix/\cases/\begin{...}, wrap in \matrix{...}
            if (TopLevelLineBreakRegex.IsMatch(result)
                && !result.Contains(@"\matrix{")
                && !result.Contains(@"\cases{")
                && !result.Contains(@"\begin{"))
            {
                result = @"\matrix{" + result + "}";
            }

            return result;
        }

        private static string NormalizeEnvironments(string latex)
        {
            string current = latex;
            for (int pass = 0; pass < 4; pass++)
            {
                string next = EnvironmentRegex.Replace(current, m =>
                {
                    var env = m.Groups["env"].Value;
                    var body = m.Groups["body"].Value.Trim();

                    if (env == "array")
                    {
                        body = StripLeadingBraceGroup(body).Trim();
                    }

                    // Normalize alignment column separators like "&=" -> "& ="
                    body = body.Replace("&=", "& =").Replace("&<", "& <").Replace("&>", "& >");

                    return env switch
                    {
                        "cases" => @"\cases{" + body + "}",
                        "bmatrix" => @"\left[\matrix{" + body + @"}\right]",
                        "Bmatrix" => @"\left\{\matrix{" + body + @"}\right\}",
                        "vmatrix" => @"\left|\matrix{" + body + @"}\right|",
                        "Vmatrix" => @"\left\|\matrix{" + body + @"}\right\|",
                        _ => @"\matrix{" + body + "}"
                    };
                });

                if (next == current) break;
                current = next;
            }
            return current;
        }

        private static string StripLeadingBraceGroup(string text)
        {
            int i = 0;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i < text.Length && text[i] == '{')
            {
                int close = FindMatchingBrace(text, i);
                if (close >= 0)
                    return text.Substring(close + 1);
            }
            return text;
        }

        private static string RewriteOneArgCommand(
            string text,
            string command,
            Func<string, string> replacer,
            bool allowOptionalBracketArg = false)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf(command, StringComparison.Ordinal) < 0)
                return text;

            var sb = new StringBuilder(text.Length);
            int i = 0;
            while (i < text.Length)
            {
                int idx = text.IndexOf(command, i, StringComparison.Ordinal);
                if (idx < 0)
                {
                    sb.Append(text, i, text.Length - i);
                    break;
                }

                int afterCmd = idx + command.Length;
                bool validBoundary = afterCmd >= text.Length || !char.IsLetter(text[afterCmd]);
                if (!validBoundary)
                {
                    sb.Append(text, i, afterCmd - i);
                    i = afterCmd;
                    continue;
                }

                int cursor = afterCmd;
                while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;

                if (allowOptionalBracketArg && cursor < text.Length && text[cursor] == '[')
                {
                    int closeBracket = text.IndexOf(']', cursor + 1);
                    if (closeBracket >= 0)
                    {
                        cursor = closeBracket + 1;
                        while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;
                    }
                }

                if (cursor < text.Length && text[cursor] == '{')
                {
                    int closeBrace = FindMatchingBrace(text, cursor);
                    if (closeBrace >= 0)
                    {
                        sb.Append(text, i, idx - i);
                        var inner = text.Substring(cursor + 1, closeBrace - cursor - 1);
                        // Recursively rewrite nested occurrences inside the argument
                        inner = RewriteOneArgCommand(inner, command, replacer, allowOptionalBracketArg);
                        sb.Append(replacer(inner));
                        i = closeBrace + 1;
                        continue;
                    }
                }

                sb.Append(text, i, afterCmd - i);
                i = afterCmd;
            }

            return sb.ToString();
        }

        private static string RewriteTwoArgCommand(
            string text,
            string command,
            Func<string, string, string> replacer)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf(command, StringComparison.Ordinal) < 0)
                return text;

            var sb = new StringBuilder(text.Length);
            int i = 0;
            while (i < text.Length)
            {
                int idx = text.IndexOf(command, i, StringComparison.Ordinal);
                if (idx < 0)
                {
                    sb.Append(text, i, text.Length - i);
                    break;
                }

                int afterCmd = idx + command.Length;
                if (afterCmd < text.Length && char.IsLetter(text[afterCmd]))
                {
                    sb.Append(text, i, afterCmd - i);
                    i = afterCmd;
                    continue;
                }

                int c1 = afterCmd;
                while (c1 < text.Length && char.IsWhiteSpace(text[c1])) c1++;
                if (c1 < text.Length && text[c1] == '{')
                {
                    int end1 = FindMatchingBrace(text, c1);
                    if (end1 >= 0)
                    {
                        int c2 = end1 + 1;
                        while (c2 < text.Length && char.IsWhiteSpace(text[c2])) c2++;
                        if (c2 < text.Length && text[c2] == '{')
                        {
                            int end2 = FindMatchingBrace(text, c2);
                            if (end2 >= 0)
                            {
                                sb.Append(text, i, idx - i);
                                var arg1 = text.Substring(c1 + 1, end1 - c1 - 1);
                                var arg2 = text.Substring(c2 + 1, end2 - c2 - 1);
                                arg2 = RewriteTwoArgCommand(arg2, command, replacer);
                                sb.Append(replacer(arg1, arg2));
                                i = end2 + 1;
                                continue;
                            }
                        }
                    }
                }

                sb.Append(text, i, afterCmd - i);
                i = afterCmd;
            }

            return sb.ToString();
        }

        private static int FindMatchingBrace(string text, int openIndex)
        {
            int depth = 0;
            for (int i = openIndex; i < text.Length; i++)
            {
                if (text[i] == '{' && !IsEscaped(text, i))
                    depth++;
                else if (text[i] == '}' && !IsEscaped(text, i))
                {
                    depth--;
                    if (depth == 0)
                        return i;
                }
            }
            return -1;
        }

        private static int FindClosingDelimiter(string text, int startIndex, string delimiter)
        {
            int idx = startIndex;
            while (idx <= text.Length - delimiter.Length)
            {
                int found = text.IndexOf(delimiter, idx, StringComparison.Ordinal);
                if (found < 0)
                    return -1;

                // For \) or \], ensure the backslash itself is not escaped (like \\))
                if (delimiter[0] == '\\' && IsEscaped(text, found))
                {
                    idx = found + 1;
                    continue;
                }

                return found;
            }
            return -1;
        }

        private static bool IsEscaped(string text, int index)
        {
            int backslashes = 0;
            int i = index - 1;
            while (i >= 0 && text[i] == '\\')
            {
                backslashes++;
                i--;
            }
            return (backslashes % 2) == 1;
        }

        private static void BubbleMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled) return;
            e.Handled = true;
            var bubble = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = sender
            };
            if (sender is FrameworkElement fe && fe.Parent is UIElement parent)
                parent.RaiseEvent(bubble);
        }
    }
}
