using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

// Waits for the layout of a window that belongs to Visual Studio.
#pragma warning disable VSTHRD001

namespace StudioBridge
{
    /// <summary>
    /// The button in the Git Changes window that writes the commit message. That window has no interface for other extensions,
    /// so this looks for its message box by name. If a version of Visual Studio names it differently, only this button is missing.
    /// </summary>
    internal sealed class CommitButton : Border
    {
        private const string BoxName = "commentTextBox";

        /// <summary>The buttons of Visual Studio next to the box. One of them is the one of Copilot.</summary>
        private static readonly string[] NeighborNames = { "InsertItem", "describeChangesButton" };

        // How far above the box the page that it shares with these buttons can be.
        private const int PageLevels = 8;
        private static readonly ConditionalWeakTable<TextBox, CommitButton> Buttons = new ConditionalWeakTable<TextBox, CommitButton>();

        private readonly FrameworkElement box;
        private readonly TextBox input;
        private readonly Button button;
        private Panel strip;
        private CancellationTokenSource writing;
        private string written;

        /// <summary>Adds the button to each Git Changes window, those that are open and those that open later.</summary>
        internal static void Attach()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            // Unlike Loaded, this event always reaches class handlers. The box raises it when it is first shown.
            EventManager.RegisterClassHandler(typeof(Control), SizeChangedEvent, new SizeChangedEventHandler((sender, e) =>
            {
                if (sender is Control control && control.Name == BoxName)
                    _ = control.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => Add(control)));
            }));
            foreach (Window window in Application.Current.Windows)
            {
                foreach (var open in Below(window).OfType<Control>().Where(control => control.Name == BoxName).ToList()) Add(open);
            }
        }

        private static void Add(Control box)
        {
            // Nothing that is unexpected in a window of Visual Studio may disturb it.
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                var input = box as TextBox ?? Below(box).OfType<TextBox>().FirstOrDefault();
                if (input == null || !box.IsLoaded) return;
                if (!Buttons.TryGetValue(input, out var button)) Buttons.Add(input, button = new CommitButton(box, input));
                button.Place();
            }
            catch (Exception error) { ActivityLog.TryLogWarning("eXclaude code", "No button for commit messages: " + error); }
        }

        private CommitButton(FrameworkElement box, TextBox input)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            this.box = box;
            this.input = input;
            PanelTheme.ApplyColors(Resources);
            PanelTheme.AddStyles(Resources);
            button = Ui.IconButton("write", "", Toggle);
            button.Width = button.Height = 22;
            button.SetResourceReference(Control.ForegroundProperty, "Sb.Accent");
            Child = button;
            ShowState();
            Loaded += (s, e) =>
            {
                VSColorTheme.ThemeChanged -= OnThemeChanged;
                VSColorTheme.ThemeChanged += OnThemeChanged;
                PanelTheme.ApplyColors(Resources);
            };
            Unloaded += (s, e) => VSColorTheme.ThemeChanged -= OnThemeChanged;
        }

        private void OnThemeChanged(ThemeChangedEventArgs e) => PanelTheme.ApplyColors(Resources);

        // ---- Place ----

        /// <summary>Puts the button next to those of Visual Studio or, while they are hidden, in the corner of the box where they would be.</summary>
        private void Place()
        {
            var found = FindStrip();
            if (found != strip)
            {
                if (strip != null) strip.IsVisibleChanged -= OnStripChanged;
                strip = found;
                if (strip != null) strip.IsVisibleChanged += OnStripChanged;
            }
            var host = strip?.IsVisible == true ? strip : VisualTreeHelper.GetParent(box) as Grid;
            if (host == null || host == Parent) return;
            (Parent as Panel)?.Children.Remove(this);
            if (host == strip)
            {
                HorizontalAlignment = HorizontalAlignment.Left;
                VerticalAlignment = VerticalAlignment.Center;
                Margin = new Thickness(0, 0, 2, 0);
                host.Children.Insert(0, this);
                return;
            }
            HorizontalAlignment = HorizontalAlignment.Right;
            VerticalAlignment = VerticalAlignment.Bottom;
            Margin = new Thickness(0, 0, 4, 3);
            Grid.SetRow(this, Grid.GetRow(box));
            Grid.SetRowSpan(this, Grid.GetRowSpan(box));
            Grid.SetColumn(this, Grid.GetColumn(box));
            Grid.SetColumnSpan(this, Grid.GetColumnSpan(box));
            host.Children.Add(this);
        }

        private void OnStripChanged(object sender, DependencyPropertyChangedEventArgs e) =>
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (box.IsVisible) Add((Control)box);
            }));

        private Panel FindStrip()
        {
            DependencyObject page = box;
            for (int i = 0; i < PageLevels && VisualTreeHelper.GetParent(page) is DependencyObject parent; i++) page = parent;
            var neighbor = Below(page).OfType<FrameworkElement>().FirstOrDefault(element => NeighborNames.Contains(element.Name));
            return neighbor != null && VisualTreeHelper.GetParent(neighbor) is StackPanel panel && !panel.IsItemsHost ? panel : null;
        }

        private static IEnumerable<DependencyObject> Below(DependencyObject root)
        {
            var open = new Stack<DependencyObject>();
            open.Push(root);
            while (open.Count > 0)
            {
                var at = open.Pop();
                yield return at;
                for (int i = VisualTreeHelper.GetChildrenCount(at) - 1; i >= 0; i--) open.Push(VisualTreeHelper.GetChild(at, i));
            }
        }

        // ---- Message ----

        private void ShowState()
        {
            string tip = writing == null ? "Write commit message with eXclaude code" : "Stop writing the commit message";
            button.Content = Icons.Create(writing == null ? "write" : "stop");
            button.ToolTip = tip;
            AutomationProperties.SetName(button, tip);
        }

#pragma warning disable VSTHRD100 // It catches every exception itself.
        private async void Toggle()
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (writing != null)
            {
                writing.Cancel();
                return;
            }
            using var stop = writing = new CancellationTokenSource();
            ShowState();
            string failure = null;
            try
            {
                string folder = EditorContext.Folder() ?? throw new InvalidOperationException("Open a solution or folder first.");
                // What the last click wrote is not a draft: another click asks for a new message.
                string draft = input.Text == written ? "" : input.Text.Trim();
                string message = await CommitMessages.WriteAsync(folder, draft, stop.Token);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                stop.Token.ThrowIfCancellationRequested();
                // Replacing the selection, unlike setting the text, can be undone with Ctrl+Z.
                input.SelectAll();
                input.SelectedText = message;
                input.Select(input.Text.Length, 0);
                input.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                written = input.Text;
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { failure = error.Message; }
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            writing = null;
            ShowState();
            if (failure == null) return;
            VsShellUtilities.ShowMessageBox(ServiceProvider.GlobalProvider, failure, "eXclaude code",
                OLEMSGICON.OLEMSGICON_WARNING, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
        }
    }
}
