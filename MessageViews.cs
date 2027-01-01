using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;

namespace StudioBridge
{
    internal static class Ui
    {
        internal static TextBlock Label(string text, double size = 13, string color = "Sb.Text")
        {
            var label = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
            label.SetResourceReference(TextBlock.ForegroundProperty, color);
            return label;
        }

        internal static Button IconButton(string icon, string tip, Action click = null)
        {
            var button = new Button { Content = Icons.Create(icon), ToolTip = tip };
            button.SetResourceReference(FrameworkElement.StyleProperty, "Sb.Icon");
            AutomationProperties.SetName(button, tip);
            if (click != null) button.Click += (s, e) => click();
            return button;
        }

        internal static Button TextButton(string text, Action click, string style = null)
        {
            var button = new Button { Content = text };
            if (style != null) button.SetResourceReference(FrameworkElement.StyleProperty, style);
            button.Click += (s, e) => click();
            return button;
        }

        internal static Border Box(UIElement child, string background = "Sb.Code")
        {
            var box = new Border { Child = child, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
            box.SetResourceReference(Border.BackgroundProperty, background);
            box.SetResourceReference(Border.BorderBrushProperty, "Sb.Border");
            return box;
        }

        /// <summary>Opens a web address in the browser. Returns false if that is not possible.</summary>
        internal static bool Browse(string address)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
            try { using (Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })) { } }
            catch (System.ComponentModel.Win32Exception) { return false; }
            return true;
        }

        /// <summary>Copies the text. The callback gets true now, if that worked, and false when it is time to reset the button.</summary>
        internal static void Copy(string text, Action<bool> show)
        {
            try { Clipboard.SetDataObject(text, true); }
            // Another program is holding the clipboard.
            catch (ExternalException) { return; }
            show(true);
            var reset = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            reset.Tick += (s, e) =>
            {
                reset.Stop();
                show(false);
            };
            reset.Start();
        }

        internal static TextBox Code(string text, double maxHeight = double.PositiveInfinity) => new TextBox
        {
            Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = PanelTheme.CodeFont, FontSize = 12,
            MaxHeight = maxHeight, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FlowDirection = FlowDirection.LeftToRight
        };
    }

    internal sealed class UserMessageView : Border
    {
        internal const double Gap = 10;

        internal string Text { get; }

        internal UserMessageView(string text, IEnumerable<string> references)
        {
            Text = text;
            HorizontalAlignment = HorizontalAlignment.Right;
            Margin = new Thickness(40, Gap, 0, Gap);
            Padding = new Thickness(12, 8, 12, 8);
            CornerRadius = new CornerRadius(12);
            SetResourceReference(BackgroundProperty, "Sb.Bubble");
            var content = new StackPanel();
            if (text.Length > 0)
            {
                var message = new TextBox
                {
                    Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FlowDirection = Markdown.Direction(text), MaxHeight = 320,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                };
                message.SetResourceReference(Control.ForegroundProperty, "Sb.Body");
                content.Children.Add(message);
            }
            string labels = string.Join("  ·  ", references);
            if (labels.Length > 0)
            {
                var line = Ui.Label(labels, 11, "Sb.Muted");
                line.Margin = new Thickness(0, text.Length > 0 ? 4 : 0, 0, 0);
                content.Children.Add(line);
            }
            Child = content;
        }
    }

    /// <summary>The message that the visible reply answers. It stays at the top while the reply scrolls below it.</summary>
    internal sealed class PinnedMessage : StackPanel
    {
        private readonly TextBlock text = Ui.Label("", 13, "Sb.Body");
        private UserMessageView shown;

        internal PinnedMessage(Action<UserMessageView> open)
        {
            VerticalAlignment = VerticalAlignment.Top;
            Visibility = Visibility.Collapsed;
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            text.MaxHeight = 56;
            var bubble = new Border
            {
                Child = text, HorizontalAlignment = HorizontalAlignment.Right, CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(40, 0, 0, 0), Cursor = Cursors.Hand, ToolTip = "Go to this message"
            };
            bubble.SetResourceReference(Border.BackgroundProperty, "Sb.Bubble");
            bubble.MouseLeftButtonUp += (s, e) => open(shown);
            var back = new Border { Child = bubble, Padding = new Thickness(0, UserMessageView.Gap, 0, 4) };
            back.SetResourceReference(Border.BackgroundProperty, "Sb.Back");
            var fade = new Border { Height = 10, IsHitTestVisible = false };
            fade.SetResourceReference(Border.BackgroundProperty, "Sb.Fade");
            Children.Add(back);
            Children.Add(fade);
        }

        /// <summary>Shows the message, moved up as far as the next message needs the room. Null hides it.</summary>
        internal void Show(UserMessageView message, double next)
        {
            Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
            if (message == null) return;
            if (message != shown)
            {
                shown = message;
                text.Text = message.Text.Length > 600 ? message.Text.Substring(0, 600) : message.Text;
                text.FlowDirection = Markdown.Direction(message.Text);
                UpdateLayout();
            }
            RenderTransform = new TranslateTransform(0, Math.Min(0, next - ActualHeight));
        }
    }

    /// <summary>The line below a finished reply: copy, bookmark and the time.</summary>
    internal sealed class ReplyFooter : DockPanel
    {
        private readonly TextBlock time;
        private readonly Button bookmark;

        internal ReplyFooter(string reply, DateTime finished, Action toggleBookmark)
        {
            Margin = new Thickness(-6, 2, 0, 12);
            Background = Brushes.Transparent;
            time = Ui.Label(finished.ToString("t"), 11, "Sb.Muted");
            time.ToolTip = finished.ToString("f");
            time.VerticalAlignment = VerticalAlignment.Center;
            SetDock(time, Dock.Right);
            Children.Add(time);
            Button copy = null;
            copy = Ui.IconButton("copy", "Copy reply", () => Ui.Copy(reply, done =>
            {
                copy.Content = Icons.Create(done ? "check" : "copy");
                copy.ToolTip = done ? "Copied" : "Copy reply";
            }));
            bookmark = Ui.IconButton("bookmark", "Bookmark reply", toggleBookmark);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(copy);
            buttons.Children.Add(bookmark);
            Children.Add(buttons);
            MouseEnter += (s, e) => time.Opacity = 1;
            MouseLeave += (s, e) => time.Opacity = IsNewest ? 1 : 0;
        }

        internal bool IsNewest { get; private set; } = true;

        /// <summary>Only the newest reply shows its time without being pointed at.</summary>
        internal void Retire()
        {
            IsNewest = false;
            time.Opacity = 0;
        }

        internal void ShowBookmarked(bool on)
        {
            bookmark.Content = Icons.Create(on ? "bookmarked" : "bookmark");
            bookmark.ToolTip = on ? "Remove bookmark" : "Bookmark reply";
            AutomationProperties.SetName(bookmark, (string)bookmark.ToolTip);
        }
    }

    /// <summary>A small ring that fills up as the context window does.</summary>
    internal sealed class ContextRing : Grid
    {
        private const double Size = 15, Stroke = 2.2;
        private readonly Path arc = new Path { StrokeThickness = Stroke };

        internal ContextRing()
        {
            Width = Height = Size;
            var track = new Ellipse { StrokeThickness = Stroke };
            track.SetResourceReference(Shape.StrokeProperty, "Sb.Border");
            arc.SetResourceReference(Shape.StrokeProperty, "Sb.Accent");
            Children.Add(track);
            Children.Add(arc);
        }

        internal void Show(double percent)
        {
            double share = Math.Max(0, Math.Min(percent / 100, 0.999)), radius = (Size - Stroke) / 2, middle = Size / 2;
            double angle = share * 2 * Math.PI;
            var figure = new PathFigure { StartPoint = new Point(middle, middle - radius) };
            figure.Segments.Add(new ArcSegment(
                new Point(middle + radius * Math.Sin(angle), middle - radius * Math.Cos(angle)),
                new Size(radius, radius), 0, share > 0.5, SweepDirection.Clockwise, true));
            arc.Data = share == 0 ? null : new PathGeometry(new[] { figure });
        }
    }

    /// <summary>One step of Claude's work: a dot on the timeline and its content. Neighbouring steps are joined by a line.</summary>
    internal abstract class TimelineItem : Grid
    {
        private const double DotTop = 11;
        private readonly Ellipse dot = new Ellipse
        {
            Width = 7, Height = 7, Margin = new Thickness(3, DotTop, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };
        private readonly Rectangle above = Line(new Thickness(6, 0, 0, 0));
        private readonly Rectangle below = Line(new Thickness(6, DotTop + 10, 0, 0));

        protected StackPanel Body { get; } = new StackPanel { Margin = new Thickness(0, 5, 0, 5) };

        protected TimelineItem(string color)
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            ColumnDefinitions.Add(new ColumnDefinition());
            SetColumn(Body, 1);
            above.Height = DotTop - 3;
            above.VerticalAlignment = VerticalAlignment.Top;
            Children.Add(above);
            Children.Add(below);
            Children.Add(dot);
            Children.Add(Body);
            SetDot(color, false);
        }

        private static Rectangle Line(Thickness margin)
        {
            var line = new Rectangle
            {
                Width = 1, Margin = margin, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed
            };
            line.SetResourceReference(Shape.FillProperty, "Sb.Border");
            return line;
        }

        internal void ConnectTo(TimelineItem previous)
        {
            above.Visibility = Visibility.Visible;
            previous.below.Visibility = Visibility.Visible;
        }

        protected void SetDot(string color, bool blinking)
        {
            dot.SetResourceReference(Shape.FillProperty, color);
            dot.BeginAnimation(OpacityProperty, blinking
                ? new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(600)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }
                : null);
        }
    }

    internal sealed class AssistantTextView : StackPanel
    {
        private readonly List<Segment> shown = new List<Segment>();

        internal AssistantTextView() => Margin = new Thickness(0, 6, 0, 2);

        /// <summary>Shows the text, reusing the views of blocks that have not changed since the last call.</summary>
        internal void Update(string text)
        {
            var segments = Markdown.Split(text);
            int same = 0;
            while (same < segments.Count && same < shown.Count && segments[same].Equals(shown[same])) same++;
            Children.RemoveRange(same, Children.Count - same);
            shown.RemoveRange(same, shown.Count - same);
            foreach (var segment in segments.Skip(same))
            {
                Children.Add(Markdown.View(segment));
                shown.Add(segment);
            }
        }
    }

    internal sealed class ThinkingView : TimelineItem
    {
        private readonly TextBox text = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontStyle = FontStyles.Italic, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0)
        };
        private readonly TextBlock title = Ui.Label("Thinking…", 13, "Sb.Muted");
        private readonly Button toggle = new Button { HorizontalAlignment = HorizontalAlignment.Left };

        internal ThinkingView() : base("Sb.Muted")
        {
            title.FontStyle = FontStyles.Italic;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(title);
            var arrow = new ContentControl { Content = Icons.Create("right", 13), Margin = new Thickness(3, 1, 0, 0), Focusable = false };
            arrow.SetResourceReference(Control.ForegroundProperty, "Sb.Muted");
            row.Children.Add(arrow);
            toggle.Content = row;
            toggle.SetResourceReference(StyleProperty, "Sb.Small");
            toggle.Padding = new Thickness(0, 0, 4, 1);
            toggle.Click += (s, e) =>
            {
                bool open = text.Visibility != Visibility.Visible;
                text.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                arrow.Content = Icons.Create(open ? "down" : "right", 13);
            };
            text.SetResourceReference(Control.ForegroundProperty, "Sb.Muted");
            Body.Children.Add(toggle);
            Body.Children.Add(text);
        }

        internal void Update(string thinking)
        {
            text.Text = thinking;
            text.FlowDirection = Markdown.Direction(thinking);
        }

        internal void Finish(int milliseconds) =>
            title.Text = milliseconds >= 1000 ? $"Thought for {Math.Round(milliseconds / 1000.0)}s" : "Thought";
    }

    /// <summary>A short remark from the panel itself, such as an interruption or an error.</summary>
    internal sealed class NoticeView : TimelineItem
    {
        internal NoticeView(string text, bool error = false, string action = null, Action run = null) : base(error ? "Sb.Error" : "Sb.Muted")
        {
            var label = new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap };
            label.SetResourceReference(Control.ForegroundProperty, error ? "Sb.Error" : "Sb.Muted");
            Body.Children.Add(label);
            if (action == null) return;
            var button = Ui.TextButton(action, run);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.Margin = new Thickness(0, 6, 0, 0);
            Body.Children.Add(button);
        }
    }

    /// <summary>The line below the conversation that shows that Claude is working.</summary>
    internal sealed class WorkingView : StackPanel
    {
        private static readonly string[] Frames = { "·", "✢", "✳", "✶", "✻", "✽", "✻", "✶", "✳", "✢" };
        private readonly TextBlock mark = Ui.Label(Frames[3], 15, "Sb.Accent");
        private readonly TextBlock label = Ui.Label("", 13, "Sb.Accent");
        private readonly TextBlock time = Ui.Label("", 11, "Sb.Muted");
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(130) };
        private DateTime started;
        private int frame;

        internal WorkingView()
        {
            Orientation = Orientation.Horizontal;
            Margin = new Thickness(0, 6, 0, 10);
            Visibility = Visibility.Collapsed;
            mark.Width = 20;
            time.Margin = new Thickness(8, 0, 0, 0);
            mark.VerticalAlignment = label.VerticalAlignment = time.VerticalAlignment = VerticalAlignment.Center;
            Children.Add(mark);
            Children.Add(label);
            Children.Add(time);
            timer.Tick += (s, e) =>
            {
                mark.Text = Frames[++frame % Frames.Length];
                int seconds = (int)(DateTime.UtcNow - started).TotalSeconds;
                time.Text = seconds < 3 ? "" : seconds < 60 ? $"{seconds}s" : $"{seconds / 60}m {seconds % 60}s";
            };
            Unloaded += (s, e) => timer.Stop();
            Loaded += (s, e) => { if (Visibility == Visibility.Visible) timer.Start(); };
        }

        internal string Text { set => label.Text = value; }

        internal void Show(bool working)
        {
            if (working == (Visibility == Visibility.Visible)) return;
            Visibility = working ? Visibility.Visible : Visibility.Collapsed;
            started = DateTime.UtcNow;
            time.Text = "";
            if (working) timer.Start();
            else timer.Stop();
        }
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
            copy.Click += (s, e) => Ui.Copy(code, done => copy.Content = done ? "Copied" : "Copy");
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
    }
}
