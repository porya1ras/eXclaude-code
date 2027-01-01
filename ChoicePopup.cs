using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace StudioBridge
{
    internal sealed class Choice
    {
        internal string Title { get; set; }
        internal string Detail { get; set; }
        internal string Hint { get; set; }
        internal string Section { get; set; }
        internal string Icon { get; set; }
        internal bool Checked { get; set; }
        internal Action Run { get; set; }

        /// <summary>How well the choice fits the filter: lower is better, negative is not at all.</summary>
        internal int Rank(string filter)
        {
            if (filter.Length == 0) return 0;
            int at = Title.IndexOf(filter, StringComparison.OrdinalIgnoreCase);
            if (at == 0) return Title.Length == filter.Length ? 0 : 1;
            if (at > 0) return Title[at - 1] == '/' || Title[at - 1] == ':' || Title[at - 1] == ' ' ? 2 : 3;
            return Detail != null && Detail.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ? 4 : -1;
        }
    }

    /// <summary>The one list behind every menu: commands, files, sessions, models and modes.</summary>
    internal sealed class ChoicePopup
    {
        private const int Limit = 80;
        private readonly Popup popup = new Popup { AllowsTransparency = true };
        private readonly TextBox search = new TextBox { Padding = new Thickness(8, 5, 8, 6) };
        private readonly Border searchFrame;
        private readonly ListBox list = new ListBox { MaxHeight = 320, Focusable = false };
        private readonly Border frame;
        private readonly Stopwatch closed = Stopwatch.StartNew();
        private UIElement owner;
        private List<Choice> choices = new List<Choice>();

        internal ChoicePopup(Panel host)
        {
            AutomationProperties.SetName(search, "Filter");
            AutomationProperties.SetName(list, "Choices");
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            searchFrame = Ui.Box(search, "Sb.Input");
            searchFrame.Margin = new Thickness(0, 0, 0, 4);
            var stack = new StackPanel();
            stack.Children.Add(searchFrame);
            stack.Children.Add(list);
            frame = Ui.Box(stack, "Sb.Menu");
            frame.Padding = new Thickness(4);
            frame.Focusable = true;
            frame.FocusVisualStyle = null;
            popup.Child = frame;
            search.TextChanged += (s, e) => Filter(search.Text.Trim());
            frame.PreviewKeyDown += (s, e) => e.Handled = HandleKey(e.Key);
            popup.Closed += (s, e) => closed.Restart();
            popup.Opened += (s, e) =>
            {
                if (popup.StaysOpen) return;
                if (searchFrame.Visibility == Visibility.Visible) search.Focus();
                else frame.Focus();
            };
            host.Children.Add(popup);
        }

        internal bool IsOpen => popup.IsOpen;

        /// <summary>Opens as a menu with its own keyboard focus. A second click on the same button closes it.</summary>
        internal void OpenMenu(UIElement target, PlacementMode placement, IEnumerable<Choice> items, bool searchable, double width = 300)
        {
            if (owner == target && closed.ElapsedMilliseconds < 200) return;
            Open(target, placement, items, width, false);
            searchFrame.Visibility = searchable ? Visibility.Visible : Visibility.Collapsed;
            search.Clear();
            Filter("");
            popup.IsOpen = true;
        }

        /// <summary>Opens while the person types in the target, which keeps the focus and passes its keys on.</summary>
        internal void OpenInline(FrameworkElement target, IEnumerable<Choice> items, string filter)
        {
            Open(target, PlacementMode.Top, items, Math.Max(260, target.ActualWidth), true);
            searchFrame.Visibility = Visibility.Collapsed;
            Filter(filter);
            popup.IsOpen = list.Items.Count > 0;
        }

        private void Open(UIElement target, PlacementMode placement, IEnumerable<Choice> items, double width, bool inline)
        {
            if (popup.IsOpen && popup.StaysOpen != inline) popup.IsOpen = false;
            owner = target;
            popup.StaysOpen = inline;
            popup.PlacementTarget = target;
            popup.Placement = placement;
            popup.VerticalOffset = placement == PlacementMode.Top ? -4 : 4;
            frame.Width = width;
            choices = items.ToList();
        }

        internal void Close() => popup.IsOpen = false;

        /// <summary>Closes the list that belongs to typing, but leaves an open menu alone.</summary>
        internal void CloseInline()
        {
            if (popup.StaysOpen) popup.IsOpen = false;
        }

        private void Filter(string text)
        {
            list.Items.Clear();
            string section = null;
            var fitting = choices.Select(choice => (Choice: choice, Rank: choice.Rank(text))).Where(item => item.Rank >= 0);
            // Sections only make sense in the original order.
            if (text.Length > 0) fitting = fitting.OrderBy(item => item.Rank).ThenBy(item => item.Choice.Title.Length);
            foreach (var choice in fitting.Take(Limit).Select(item => item.Choice))
            {
                if (text.Length == 0 && choice.Section != null && choice.Section != section)
                {
                    section = choice.Section;
                    var title = Ui.Label(section, 11, "Sb.Muted");
                    list.Items.Add(new ListBoxItem { Content = title, IsEnabled = false, Focusable = false, Padding = new Thickness(0), Style = null, Template = HeaderTemplate() });
                }
                list.Items.Add(Row(choice));
            }
            if (list.Items.Count == 0 && searchFrame.Visibility == Visibility.Visible)
                list.Items.Add(new ListBoxItem { Content = Ui.Label("Nothing found", 12, "Sb.Muted"), IsEnabled = false, Template = HeaderTemplate() });
            Select(list.Items.OfType<ListBoxItem>().FirstOrDefault(item => (item.Tag as Choice)?.Checked == true && text.Length == 0)
                ?? list.Items.OfType<ListBoxItem>().FirstOrDefault(item => item.Tag != null));
        }

        private static ControlTemplate HeaderTemplate()
        {
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 6, 8, 2));
            return new ControlTemplate(typeof(ListBoxItem)) { VisualTree = content };
        }

        private ListBoxItem Row(Choice choice)
        {
            var row = new DockPanel();
            if (choice.Icon != null)
            {
                var icon = Icons.Create(choice.Icon, 15);
                icon.Margin = new Thickness(0, 1, 8, 0);
                icon.VerticalAlignment = VerticalAlignment.Top;
                DockPanel.SetDock(icon, Dock.Left);
                row.Children.Add(icon);
            }
            if (choice.Checked || choice.Hint != null)
            {
                FrameworkElement side = choice.Checked ? Icons.Create("check", 14) : Ui.Label(choice.Hint, 11, "Sb.Muted");
                side.Margin = new Thickness(10, 1, 0, 0);
                side.VerticalAlignment = VerticalAlignment.Top;
                DockPanel.SetDock(side, Dock.Right);
                row.Children.Add(side);
            }
            var texts = new StackPanel();
            var title = Ui.Label(choice.Title);
            title.TextWrapping = TextWrapping.NoWrap;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            texts.Children.Add(title);
            if (!string.IsNullOrEmpty(choice.Detail))
            {
                var detail = Ui.Label(choice.Detail, 11, "Sb.Muted");
                detail.TextTrimming = TextTrimming.CharacterEllipsis;
                detail.MaxHeight = 31;
                texts.Children.Add(detail);
            }
            row.Children.Add(texts);
            var item = new ListBoxItem { Content = row, Tag = choice, ToolTip = string.IsNullOrEmpty(choice.Detail) ? null : choice.Detail };
            item.SetResourceReference(FrameworkElement.StyleProperty, "Sb.Row");
            AutomationProperties.SetName(item, choice.Title);
            item.PreviewMouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                Pick(choice);
            };
            return item;
        }

        private void Select(ListBoxItem item)
        {
            list.SelectedItem = item;
            if (item != null) list.ScrollIntoView(item);
        }

        private void Pick(Choice choice)
        {
            popup.IsOpen = false;
            choice.Run();
        }

        internal bool HandleKey(Key key)
        {
            if (!popup.IsOpen) return false;
            switch (key)
            {
                case Key.Down:
                case Key.Up:
                    var rows = list.Items.OfType<ListBoxItem>().Where(item => item.Tag != null).ToList();
                    if (rows.Count == 0) return true;
                    int index = rows.IndexOf(list.SelectedItem as ListBoxItem) + (key == Key.Down ? 1 : -1);
                    Select(rows[(index + rows.Count) % rows.Count]);
                    return true;
                case Key.Enter:
                case Key.Tab:
                    if ((list.SelectedItem as ListBoxItem)?.Tag is Choice choice) Pick(choice);
                    return true;
                case Key.Escape:
                    popup.IsOpen = false;
                    (owner as UIElement)?.Focus();
                    return true;
                default: return false;
            }
        }
    }
}
