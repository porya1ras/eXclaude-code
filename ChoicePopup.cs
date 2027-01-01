using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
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
        internal string Tip { get; set; }

        /// <summary>A muted addition to the title, which can change while the menu is open.</summary>
        internal Func<string> Suffix { get; set; }

        /// <summary>Creates the control at the end of the row.</summary>
        internal Func<RowControl> Control { get; set; }

        /// <summary>Stays in view below the list, however long that is.</summary>
        internal bool Pinned { get; set; }

        /// <summary>Leaves the menu open when it is picked.</summary>
        internal bool KeepsOpen { get; set; }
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

    /// <summary>What a tab shows: its choices, or a message with something to do about it.</summary>
    internal sealed class ChoicePage
    {
        internal List<Choice> Choices { get; set; } = new List<Choice>();
        internal string Message { get; set; }
        internal string Action { get; set; }

        /// <summary>What the action does. Null loads the tab again.</summary>
        internal Action Run { get; set; }
    }

    internal sealed class ChoiceTab
    {
        internal string Title { get; set; }
        internal string Icon { get; set; }
        internal Func<Task<ChoicePage>> Load { get; set; }
    }

    /// <summary>The one list behind every menu: commands, files, sessions, models and modes.</summary>
    internal sealed class ChoicePopup
    {
        private const int Limit = 80;
        private readonly Popup popup = new Popup { AllowsTransparency = true };
        private readonly TextBox search = new TextBox { Padding = new Thickness(8, 5, 8, 6) };
        private readonly Border searchFrame;
        private readonly ListBox list = new ListBox { MaxHeight = 320, Focusable = false };
        private readonly ListBox pinned = new ListBox { Focusable = false };
        private readonly Border pinnedFrame;
        private readonly List<Action> updates = new List<Action>();
        private readonly Border frame;
        private readonly UniformGrid tabRow = new UniformGrid { Rows = 1 };
        private readonly Border tabFrame;
        private readonly StackPanel note = new StackPanel { Margin = new Thickness(12, 14, 12, 16), Visibility = Visibility.Collapsed };
        private readonly Stopwatch closed = Stopwatch.StartNew();
        private UIElement owner;
        private List<Choice> choices = new List<Choice>();
        private ChoiceTab[] tabs = new ChoiceTab[0];
        private ChoiceTab shownTab;

        internal ChoicePopup(Panel host)
        {
            AutomationProperties.SetName(search, "Filter");
            AutomationProperties.SetName(list, "Choices");
            AutomationProperties.SetName(pinned, "Settings");
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            ScrollViewer.SetHorizontalScrollBarVisibility(pinned, ScrollBarVisibility.Disabled);
            pinnedFrame = new Border
            {
                Child = pinned, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(0, 4, 0, 0)
            };
            pinnedFrame.SetResourceReference(Border.BorderBrushProperty, "Sb.Border");
            searchFrame = Ui.Box(search, "Sb.Input");
            searchFrame.Margin = new Thickness(0, 0, 0, 4);
            tabFrame = Ui.Box(tabRow);
            tabFrame.Padding = new Thickness(2);
            tabFrame.Margin = new Thickness(0, 0, 0, 4);
            var stack = new StackPanel();
            stack.Children.Add(tabFrame);
            stack.Children.Add(searchFrame);
            stack.Children.Add(list);
            stack.Children.Add(pinnedFrame);
            stack.Children.Add(note);
            frame = Ui.Box(stack, "Sb.Menu");
            frame.Padding = new Thickness(4);
            frame.Focusable = true;
            frame.FocusVisualStyle = null;
            popup.Child = frame;
            search.TextChanged += (s, e) => Filter(search.Text.Trim());
            frame.PreviewKeyDown += (s, e) => e.Handled = HandleKey(e.Key);
            popup.Closed += (s, e) =>
            {
                closed.Restart();
                shownTab = null;
            };
            popup.Opened += (s, e) =>
            {
                if (popup.StaysOpen) return;
                if (searchFrame.Visibility == Visibility.Visible) search.Focus();
                else frame.Focus();
            };
            host.Children.Add(popup);
        }

        internal bool IsOpen => popup.IsOpen;

        private ListBoxItem Selected => (list.SelectedItem ?? pinned.SelectedItem) as ListBoxItem;

        private IEnumerable<ListBoxItem> Rows => list.Items.OfType<ListBoxItem>().Concat(pinned.Items.OfType<ListBoxItem>()).Where(item => item.Tag != null);

        /// <summary>Shows the present values in the rows that have one.</summary>
        internal void Refresh()
        {
            foreach (var update in updates) update();
        }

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

        /// <summary>Opens as a searchable menu with tabs. Each tab loads its choices when it is shown.</summary>
        internal void OpenTabs(UIElement target, PlacementMode placement, double width, params ChoiceTab[] pages)
        {
            if (owner == target && closed.ElapsedMilliseconds < 200) return;
            Open(target, placement, new Choice[0], width, false);
            searchFrame.Visibility = Visibility.Visible;
            search.Clear();
            popup.IsOpen = true;
            tabs = pages;
            ShowTab(tabs[0]);
        }

#pragma warning disable VSTHRD100 // It catches every exception itself.
        private async void ShowTab(ChoiceTab tab)
#pragma warning restore VSTHRD100
        {
            shownTab = tab;
            tabFrame.Visibility = Visibility.Visible;
            tabRow.Children.Clear();
            foreach (var item in tabs)
            {
                var label = new StackPanel { Orientation = Orientation.Horizontal };
                var icon = Icons.Create(item.Icon, 14);
                icon.Margin = new Thickness(0, 0, 5, 0);
                label.Children.Add(icon);
                label.Children.Add(new TextBlock { Text = item.Title, VerticalAlignment = VerticalAlignment.Center });
                var button = new Button { Content = label };
                button.SetResourceReference(FrameworkElement.StyleProperty, "Sb.Small");
                button.Focusable = false;
                button.FontSize = 12;
                button.Padding = new Thickness(6, 3, 6, 4);
                if (item == tab)
                {
                    button.SetResourceReference(Control.BackgroundProperty, "Sb.Hover");
                    button.SetResourceReference(Control.ForegroundProperty, "Sb.Text");
                }
                AutomationProperties.SetName(button, item.Title + (item == tab ? ", selected" : ""));
                button.Click += (s, e) => ShowTab(item);
                tabRow.Children.Add(button);
            }
            ShowPage(new ChoicePage { Message = "Loading sessions…" });
            ChoicePage page;
            try { page = await tab.Load(); }
            catch (OperationCanceledException) { page = new ChoicePage { Message = "Stopped.", Action = "Try again" }; }
            catch (Exception error) { page = new ChoicePage { Message = error.Message, Action = "Try again" }; }
            if (shownTab == tab) ShowPage(page);
        }

        private void ShowPage(ChoicePage page)
        {
            choices = page.Choices;
            note.Children.Clear();
            note.Visibility = page.Message == null ? Visibility.Collapsed : Visibility.Visible;
            if (page.Message != null)
            {
                var text = Ui.Label(page.Message, 12, "Sb.Muted");
                text.TextAlignment = TextAlignment.Center;
                note.Children.Add(text);
                if (page.Action != null)
                {
                    var tab = shownTab;
                    var button = Ui.TextButton(page.Action, () =>
                    {
                        if (page.Run == null)
                        {
                            ShowTab(tab);
                            return;
                        }
                        popup.IsOpen = false;
                        page.Run();
                    });
                    button.HorizontalAlignment = HorizontalAlignment.Center;
                    button.Margin = new Thickness(0, 10, 0, 0);
                    note.Children.Add(button);
                }
            }
            Filter(search.Text.Trim());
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
            tabs = new ChoiceTab[0];
            shownTab = null;
            tabFrame.Visibility = note.Visibility = Visibility.Collapsed;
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
            pinned.Items.Clear();
            updates.Clear();
            string section = null;
            var fitting = choices.Select(choice => (Choice: choice, Rank: choice.Rank(text))).Where(item => item.Rank >= 0);
            // Sections only make sense in the original order.
            if (text.Length > 0) fitting = fitting.OrderBy(item => item.Rank).ThenBy(item => item.Choice.Title.Length);
            foreach (var choice in fitting.Take(Limit).Select(item => item.Choice))
            {
                if (choice.Pinned)
                {
                    pinned.Items.Add(Row(choice));
                    continue;
                }
                if (text.Length == 0 && choice.Section != null && choice.Section != section)
                {
                    section = choice.Section;
                    var title = Ui.Label(section, 11, "Sb.Muted");
                    list.Items.Add(new ListBoxItem { Content = title, IsEnabled = false, Focusable = false, Padding = new Thickness(0), Style = null, Template = HeaderTemplate() });
                }
                list.Items.Add(Row(choice));
            }
            pinnedFrame.Visibility = pinned.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!Rows.Any() && searchFrame.Visibility == Visibility.Visible && note.Visibility != Visibility.Visible)
                list.Items.Add(new ListBoxItem { Content = Ui.Label("Nothing found", 12, "Sb.Muted"), IsEnabled = false, Template = HeaderTemplate() });
            Select(Rows.FirstOrDefault(item => ((Choice)item.Tag).Checked && text.Length == 0) ?? Rows.FirstOrDefault());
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
            var control = choice.Control?.Invoke();
            if (control != null)
            {
                control.Margin = new Thickness(12, 0, 0, 0);
                DockPanel.SetDock(control, Dock.Right);
                row.Children.Add(control);
            }
            else if (choice.Checked || choice.Hint != null)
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
            string tip = choice.Tip ?? choice.Detail;
            var item = new ListBoxItem { Content = row, Tag = choice, ToolTip = string.IsNullOrEmpty(tip) ? null : tip };
            item.SetResourceReference(FrameworkElement.StyleProperty, "Sb.Row");
            AutomationProperties.SetName(item, choice.Title);
            if (control != null)
            {
                // The row is as high as its control, so the rest sits in the middle of it.
                foreach (FrameworkElement part in row.Children) part.VerticalAlignment = VerticalAlignment.Center;
                updates.Add(control.Refresh);
            }
            if (choice.Suffix != null)
            {
                var suffix = new Run();
                suffix.SetResourceReference(TextElement.ForegroundProperty, "Sb.Muted");
                title.Inlines.Add(suffix);
                Action update = () =>
                {
                    suffix.Text = " " + choice.Suffix();
                    AutomationProperties.SetName(item, choice.Title + suffix.Text);
                };
                update();
                updates.Add(update);
            }
            item.PreviewMouseLeftButtonUp += (s, e) =>
            {
                // The end of a drag on the control itself, which has done its work already.
                if (control?.IsMouseCaptured == true) return;
                e.Handled = true;
                Pick(choice);
            };
            return item;
        }

        private void Select(ListBoxItem item)
        {
            bool below = item != null && pinned.Items.Contains(item);
            list.SelectedItem = below ? null : item;
            pinned.SelectedItem = below ? item : null;
            if (item != null && !below) list.ScrollIntoView(item);
        }

        private void Pick(Choice choice)
        {
            if (!choice.KeepsOpen) popup.IsOpen = false;
            choice.Run();
        }

        internal bool HandleKey(Key key)
        {
            if (!popup.IsOpen) return false;
            switch (key)
            {
                case Key.Down:
                case Key.Up:
                    var rows = Rows.ToList();
                    if (rows.Count == 0) return true;
                    int index = rows.IndexOf(Selected) + (key == Key.Down ? 1 : -1);
                    Select(rows[(index + rows.Count) % rows.Count]);
                    return true;
                case Key.Enter:
                case Key.Tab:
                    // A focused button in the message takes the key itself.
                    if (key == Key.Enter && Keyboard.FocusedElement is Button) return false;
                    if (Selected?.Tag is Choice choice) Pick(choice);
                    else if (note.Children.OfType<Button>().FirstOrDefault() is Button action) action.Focus();
                    return true;
                case Key.Left:
                case Key.Right:
                    var control = (Selected?.Content as Panel)?.Children.OfType<RowControl>().FirstOrDefault();
                    if (search.Text.Length == 0 && control?.Step(key == Key.Right ? 1 : -1) == true) return true;
                    if (tabs.Length < 2 || search.Text.Length > 0) return false;
                    int at = Array.IndexOf(tabs, shownTab) + (key == Key.Right ? 1 : -1);
                    if (at >= 0 && at < tabs.Length) ShowTab(tabs[at]);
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
