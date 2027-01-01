using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;

namespace StudioBridge
{
    internal readonly struct Segment : IEquatable<Segment>
    {
        internal const string Table = "|table";

        internal Segment(bool code, string language, string text)
        {
            IsCode = code;
            Language = language;
            Text = text;
        }

        internal bool IsCode { get; }
        internal string Language { get; }
        internal string Text { get; }
        public bool Equals(Segment other) => IsCode == other.IsCode && Language == other.Language && Text == other.Text;
    }

    /// <summary>Renders the parts of Markdown that replies commonly use. Anything else stays as plain text.</summary>
    internal static class Markdown
    {
        private static readonly Regex Fence = new Regex(@"^\s*(`{3,}|~{3,})\s*([^`]*)$");
        private static readonly Regex Heading = new Regex(@"^\s{0,3}(#{1,6})\s+(.+?)\s*#*$");
        private static readonly Regex Item = new Regex(@"^(\s*)([-*+]|\d{1,3}[.)])\s+(.*)$");
        private static readonly Regex Rule = new Regex(@"^\s{0,3}([-*_])(\s*\1){2,}\s*$");
        private static readonly Regex Inline = new Regex(
            @"(?<tick>`+)(?<code>.+?)\k<tick>" +
            @"|\*\*(?<bold>.+?)\*\*" +
            @"|(?<![\w*])\*(?<italic>[^*\s](?:[^*]*[^*\s])?)\*(?![\w*])" +
            @"|\[(?<label>[^\]]+)\]\((?<url>[^)\s]+)\)");

        internal static List<Segment> Split(string text)
        {
            var result = new List<Segment>();
            var block = new List<string>();
            string fence = null, language = "";
            bool table = false;

            void Flush(bool code, string name)
            {
                string value = string.Join("\n", block);
                block.Clear();
                if (!code) value = value.Trim('\n');
                if (code || value.Trim().Length > 0) result.Add(new Segment(code, name, value));
            }

            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                var mark = Fence.Match(line);
                if (fence != null)
                {
                    if (mark.Success && mark.Groups[2].Length == 0 && mark.Groups[1].Value.StartsWith(fence, StringComparison.Ordinal))
                    {
                        Flush(true, language);
                        fence = null;
                    }
                    else block.Add(line);
                    continue;
                }
                bool row = line.TrimStart().StartsWith("|", StringComparison.Ordinal);
                if (mark.Success || row != table)
                {
                    Flush(table, table ? Segment.Table : "");
                    table = row && !mark.Success;
                }
                if (mark.Success)
                {
                    fence = mark.Groups[1].Value;
                    language = mark.Groups[2].Value.Trim();
                }
                else block.Add(line);
            }
            Flush(fence != null || table, fence != null ? language : table ? Segment.Table : "");
            return result;
        }

        /// <summary>Opens a file that a reply links to. The panel sets it; it takes a path and a line number.</summary>
        internal static Action<string, int> OpenFile { get; set; } = (path, line) => { };

        internal static UIElement View(Segment segment)
        {
            if (!segment.IsCode) return Prose(segment.Text);
            return segment.Language == Segment.Table ? TableView(segment.Text) : new CodeView(segment.Language, segment.Text);
        }

        /// <summary>Right to left if the first letter belongs to such a script, as in Persian, Arabic or Hebrew.</summary>
        internal static FlowDirection Direction(string text)
        {
            foreach (char c in text)
            {
                if (c >= '\u0590' && c <= '\u08FF' && char.IsLetter(c) || c >= '\uFB1D' && c <= '\uFEFC') return FlowDirection.RightToLeft;
                if (char.IsLetter(c)) return FlowDirection.LeftToRight;
            }
            return FlowDirection.LeftToRight;
        }

        /// <summary>
        /// The direction of a line in a reply. A Persian sentence often starts with an English name, so this goes by the share of
        /// letters and not by the first one. A line without any such letters takes the direction of the text around it.
        /// </summary>
        private static FlowDirection LineDirection(string text, FlowDirection around)
        {
            int right = 0, left = 0;
            foreach (char c in Regex.Replace(text, "`[^`]*`", ""))
            {
                if (!char.IsLetter(c)) continue;
                if (Direction(c.ToString()) == FlowDirection.RightToLeft) right++;
                else left++;
            }
            return right == 0 ? around : right * 2 >= left ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        }

        private static UIElement TableView(string text)
        {
            var rows = text.Split('\n').Select(line => Regex.Split(line.Trim().Trim('|'), @"(?<!\\)\|").Select(cell => cell.Trim().Replace("\\|", "|")).ToArray())
                .Where(row => !row.All(cell => Regex.IsMatch(cell, "^:?-+:?$"))).ToList();
            if (rows.Count == 0) return new CodeView("", text);
            var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left, FlowDirection = LineDirection(text, FlowDirection.LeftToRight) };
            int columns = rows.Max(row => row.Length);
            for (int i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int r = 0; r < rows.Count; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int c = 0; c < columns; c++)
                {
                    var value = new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap, MaxWidth = 320, FontWeight = r == 0 ? FontWeights.SemiBold : FontWeights.Normal
                    };
                    AddInlines(value.Inlines, c < rows[r].Length ? rows[r][c] : "");
                    var cell = new Border
                    {
                        Child = value, Padding = new Thickness(9, 4, 9, 5), BorderThickness = new Thickness(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1)
                    };
                    cell.SetResourceReference(Border.BorderBrushProperty, "Sb.Border");
                    if (r == 0) cell.SetResourceReference(Border.BackgroundProperty, "Sb.Code");
                    Grid.SetRow(cell, r);
                    Grid.SetColumn(cell, c);
                    grid.Children.Add(cell);
                }
            }
            return new ScrollViewer
            {
                Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, 4, 0, 9), Focusable = false
            };
        }

        internal static FrameworkElement Prose(string text)
        {
            var document = new FlowDocument { PagePadding = new Thickness(0), TextAlignment = TextAlignment.Left, LineHeight = 20 };
            Paragraph open = null;
            var direction = LineDirection(text, FlowDirection.LeftToRight);
            foreach (var line in text.Split('\n'))
            {
                if (line.Trim().Length == 0) { open = null; continue; }
                if (Rule.IsMatch(line))
                {
                    var rule = new Paragraph { FontSize = 1, Margin = new Thickness(0, 6, 0, 8), BorderThickness = new Thickness(0, 0, 0, 1) };
                    rule.SetResourceReference(Block.BorderBrushProperty, "Sb.Border");
                    document.Blocks.Add(rule);
                    open = null;
                    continue;
                }
                var heading = Heading.Match(line);
                if (heading.Success)
                {
                    var title = new Paragraph
                    {
                        FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, document.Blocks.Count == 0 ? 0 : 10, 0, 7),
                        FontSize = heading.Groups[1].Length == 1 ? 18 : heading.Groups[1].Length == 2 ? 15.5 : 14, LineHeight = 24
                    };
                    title.SetResourceReference(TextElement.ForegroundProperty, "Sb.Text");
                    title.FlowDirection = LineDirection(heading.Groups[2].Value, direction);
                    AddInlines(title.Inlines, heading.Groups[2].Value);
                    document.Blocks.Add(title);
                    open = null;
                    continue;
                }
                var item = Item.Match(line);
                if (item.Success)
                {
                    string marker = item.Groups[2].Value, body = item.Groups[3].Value;
                    int depth = Math.Min(item.Groups[1].Value.Replace("\t", "    ").Length / 2, 6);
                    open = new Paragraph { Margin = new Thickness(0) };
                    bool numbered = char.IsDigit(marker[0]);
                    var style = numbered ? TextMarkerStyle.Decimal : depth % 2 == 0 ? TextMarkerStyle.Disc : TextMarkerStyle.Circle;
                    if (body.StartsWith("[ ] ", StringComparison.Ordinal) || body.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase))
                    {
                        open.Inlines.Add(new Run(body[1] == ' ' ? "☐  " : "☑  "));
                        body = body.Substring(4);
                        style = TextMarkerStyle.None;
                    }
                    // One list for each item keeps the numbers that the reply gave.
                    var list = new List(new ListItem(open))
                    {
                        MarkerStyle = style, MarkerOffset = 7, Margin = new Thickness(depth * 18, 0, 0, 3), Padding = new Thickness(23, 0, 0, 0),
                        FlowDirection = LineDirection(body, direction)
                    };
                    if (numbered) list.StartIndex = Math.Max(1, int.Parse(marker.TrimEnd('.', ')')));
                    AddInlines(open.Inlines, body);
                    document.Blocks.Add(list);
                    continue;
                }
                bool quote = line.TrimStart().StartsWith(">", StringComparison.Ordinal);
                string content = quote ? line.TrimStart().Substring(1).Trim() : line.Trim();
                if (open == null)
                {
                    open = new Paragraph { Margin = new Thickness(0, document.Blocks.LastBlock is List ? 8 : 0, 0, 8), FlowDirection = LineDirection(content, FlowDirection.LeftToRight) };
                    if (quote)
                    {
                        open.Padding = new Thickness(9, 0, 0, 0);
                        open.BorderThickness = new Thickness(2, 0, 0, 0);
                        open.SetResourceReference(Block.BorderBrushProperty, "Sb.Border");
                        open.SetResourceReference(TextElement.ForegroundProperty, "Sb.Muted");
                    }
                    document.Blocks.Add(open);
                }
                else open.Inlines.Add(new Run(" "));
                AddInlines(open.Inlines, content);
            }

            var view = new RichTextBox
            {
                IsReadOnly = true, IsDocumentEnabled = true, IsUndoEnabled = false,
                // The control insets its text by this much on both sides.
                Margin = new Thickness(-5, 0, -5, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            AutomationProperties.SetName(view, "Reply");
            view.SetResourceReference(Control.ForegroundProperty, "Sb.Body");
            foreach (var property in new[] { TextElement.FontFamilyProperty, TextElement.FontSizeProperty, TextElement.ForegroundProperty })
                document.SetBinding(property, new Binding(property.Name) { Source = view });
            view.Document = document;
            return view;
        }

        private static void AddInlines(InlineCollection target, string text)
        {
            int position = 0;
            foreach (Match match in Inline.Matches(text))
            {
                if (match.Index > position) target.Add(new Run(text.Substring(position, match.Index - position)));
                position = match.Index + match.Length;
                if (match.Groups["code"].Success)
                {
                    var code = new Run(match.Groups["code"].Value) { FontFamily = PanelTheme.CodeFont, FontSize = 12, FlowDirection = FlowDirection.LeftToRight };
                    code.SetResourceReference(TextElement.BackgroundProperty, "Sb.Code");
                    target.Add(code);
                }
                else if (match.Groups["bold"].Success)
                {
                    var bold = new Span { FontWeight = FontWeights.SemiBold };
                    bold.SetResourceReference(TextElement.ForegroundProperty, "Sb.Text");
                    Nest(target, bold, match.Groups["bold"].Value);
                }
                else if (match.Groups["italic"].Success) Nest(target, new Italic(), match.Groups["italic"].Value);
                else Nest(target, Link(match.Groups["url"].Value), match.Groups["label"].Value);
            }
            if (position < text.Length) target.Add(new Run(text.Substring(position)));
        }

        private static void Nest(InlineCollection target, Span span, string text)
        {
            AddInlines(span.Inlines, text);
            target.Add(span);
        }

        private static Span Link(string url)
        {
            // Replies are untrusted: open web addresses in the browser and everything else only as a file in the editor.
            bool absolute = Uri.TryCreate(url, UriKind.Absolute, out var uri);
            bool web = absolute && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
            if (absolute && !web && !uri.IsFile) return new Span();
            var link = new Hyperlink { ToolTip = web ? uri.AbsoluteUri : url, TextDecorations = null };
            link.SetResourceReference(TextElement.ForegroundProperty, "Sb.Plan");
            link.Click += (s, e) =>
            {
                if (!web)
                {
                    var target = Regex.Match(url, @"^(.*?)(?:#L(\d+).*|:(\d+)(?:[-:]\d+)?)?$");
                    int.TryParse(target.Groups[2].Value + target.Groups[3].Value, out int line);
                    OpenFile(Uri.UnescapeDataString(target.Groups[1].Value), line);
                    return;
                }
                try { using (Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })) { } }
                catch (System.ComponentModel.Win32Exception) { }
            };
            return link;
        }
    }
}
