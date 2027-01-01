using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace StudioBridge
{
    internal sealed class ChatMessage
    {
        internal ChatMessage(bool fromUser, string text, string references = "")
        {
            FromUser = fromUser;
            Text = text;
            References = references;
        }

        internal bool FromUser { get; }
        internal string Text { get; }
        internal string References { get; }

        internal FrameworkElement CreateView()
        {
            if (FromUser) return new UserMessageView(this);
            var view = new AssistantMessageView();
            view.Update(Text);
            return view;
        }
    }

    internal sealed class UserMessageView : Border
    {
        internal UserMessageView(ChatMessage message)
        {
            HorizontalAlignment = HorizontalAlignment.Right;
            Margin = new Thickness(36, 8, 0, 8);
            Padding = new Thickness(10, 6, 10, 7);
            CornerRadius = new CornerRadius(8);
            BorderThickness = new Thickness(1);
            SetResourceReference(BackgroundProperty, "Sb.Input");
            SetResourceReference(BorderBrushProperty, "Sb.Border");
            var content = new StackPanel();
            if (message.References.Length > 0)
            {
                var references = new TextBlock
                {
                    Text = message.References, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 3)
                };
                references.SetResourceReference(TextBlock.ForegroundProperty, "Sb.Muted");
                content.Children.Add(references);
            }
            content.Children.Add(new TextBox { Text = message.Text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap });
            Child = content;
        }
    }

    internal sealed class AssistantMessageView : Grid
    {
        private readonly Ellipse dot = new Ellipse
        {
            Width = 7, Height = 7, Margin = new Thickness(2, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };
        private readonly StackPanel body = new StackPanel();
        private readonly List<Segment> shown = new List<Segment>();

        internal AssistantMessageView()
        {
            Margin = new Thickness(0, 6, 0, 10);
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            ColumnDefinitions.Add(new ColumnDefinition());
            SetColumn(body, 1);
            Children.Add(dot);
            Children.Add(body);
            SetBusy(false);
        }

        internal void SetBusy(bool busy)
        {
            dot.SetResourceReference(Shape.FillProperty, busy ? "Sb.Accent" : "Sb.Muted");
            dot.BeginAnimation(OpacityProperty, busy
                ? new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(600)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }
                : null);
        }

        /// <summary>Shows the text, reusing the views of blocks that have not changed since the last call.</summary>
        internal void Update(string text)
        {
            var segments = Markdown.Split(text);
            int same = 0;
            while (same < segments.Count && same < shown.Count && segments[same].Equals(shown[same])) same++;
            body.Children.RemoveRange(same, body.Children.Count - same);
            shown.RemoveRange(same, shown.Count - same);
            foreach (var segment in segments.Skip(same))
            {
                body.Children.Add(segment.IsCode ? new CodeView(segment.Language, segment.Text) : Markdown.Prose(segment.Text));
                shown.Add(segment);
            }
        }

        /// <summary>Adds a control below the text. Call it only after the final Update.</summary>
        internal void Append(UIElement element) => body.Children.Add(element);
    }

    internal sealed class CodeView : Border
    {
        internal CodeView(string language, string code)
        {
            Margin = new Thickness(0, 6, 0, 8);
            CornerRadius = new CornerRadius(5);
            SetResourceReference(BackgroundProperty, "Sb.Code");
            var copy = new Button { Content = "Copy", HorizontalAlignment = HorizontalAlignment.Right };
            copy.SetResourceReference(StyleProperty, "Sb.Small");
            copy.Click += (s, e) => Copy(copy, code);
            var label = new TextBlock { Text = language, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Sb.Muted");
            var header = new DockPanel { Margin = new Thickness(9, 3, 3, 0) };
            DockPanel.SetDock(copy, Dock.Right);
            header.Children.Add(copy);
            header.Children.Add(label);
            var text = new TextBox
            {
                Text = code, IsReadOnly = true, TextWrapping = TextWrapping.NoWrap, FontFamily = PanelTheme.CodeFont, FontSize = 12,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(7, 2, 7, 8)
            };
            AutomationProperties.SetName(text, "Code");
            var content = new StackPanel();
            content.Children.Add(header);
            content.Children.Add(text);
            Child = content;
        }

        private static void Copy(Button button, string code)
        {
            try
            {
                Clipboard.SetDataObject(code, true);
                button.Content = "Copied";
            }
            catch (ExternalException) { button.Content = "Clipboard busy"; }
            var reset = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            reset.Tick += (s, e) =>
            {
                reset.Stop();
                button.Content = "Copy";
            };
            reset.Start();
        }
    }

    internal readonly struct Segment : IEquatable<Segment>
    {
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
                    Flush(table, "");
                    table = row && !mark.Success;
                }
                if (mark.Success)
                {
                    fence = mark.Groups[1].Value;
                    language = mark.Groups[2].Value.Trim();
                }
                else block.Add(line);
            }
            Flush(fence != null || table, fence != null ? language : "");
            return result;
        }

        internal static FrameworkElement Prose(string text)
        {
            var document = new FlowDocument { PagePadding = new Thickness(0), TextAlignment = TextAlignment.Left };
            Paragraph open = null;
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
                        FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 4),
                        FontSize = heading.Groups[1].Length == 1 ? 17 : heading.Groups[1].Length == 2 ? 15 : 13
                    };
                    AddInlines(title.Inlines, heading.Groups[2].Value);
                    document.Blocks.Add(title);
                    open = null;
                    continue;
                }
                var item = Item.Match(line);
                if (item.Success)
                {
                    string marker = item.Groups[2].Value;
                    int depth = Math.Min(item.Groups[1].Value.Replace("\t", "    ").Length / 2, 6);
                    double hang = char.IsDigit(marker[0]) ? 20 : 14;
                    open = new Paragraph { Margin = new Thickness(hang + 4 + depth * 14, 0, 0, 3), TextIndent = -hang };
                    open.Inlines.Add(new Run((char.IsDigit(marker[0]) ? marker : "•") + "  "));
                    AddInlines(open.Inlines, item.Groups[3].Value);
                    document.Blocks.Add(open);
                    continue;
                }
                bool quote = line.TrimStart().StartsWith(">", StringComparison.Ordinal);
                string content = quote ? line.TrimStart().Substring(1).Trim() : line.Trim();
                if (open == null)
                {
                    open = new Paragraph { Margin = new Thickness(0, 0, 0, 7) };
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
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            AutomationProperties.SetName(view, "Reply");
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
                    var code = new Run(match.Groups["code"].Value) { FontFamily = PanelTheme.CodeFont, FontSize = 12 };
                    code.SetResourceReference(TextElement.BackgroundProperty, "Sb.Code");
                    target.Add(code);
                }
                else if (match.Groups["bold"].Success) Nest(target, new Bold(), match.Groups["bold"].Value);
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
            // Replies are untrusted: open web addresses only, never files or other protocols.
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                return new Span();
            var link = new Hyperlink { ToolTip = uri.AbsoluteUri };
            link.SetResourceReference(TextElement.ForegroundProperty, "Sb.Accent");
            link.Click += (s, e) =>
            {
                try { using (Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })) { } }
                catch (System.ComponentModel.Win32Exception) { }
            };
            return link;
        }
    }
}
