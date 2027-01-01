using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Task = System.Threading.Tasks.Task;

namespace StudioBridge
{
    internal sealed class ChatPanel : UserControl
    {
        private readonly ComboBox history = new ComboBox { HorizontalAlignment = HorizontalAlignment.Left };
        private readonly Button newChat = IconButton("\uE710", "New conversation");
        private readonly Button more = IconButton("\uE712", "More");
        private readonly StackPanel messages = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };
        private readonly ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        private readonly StackPanel empty = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 24, 0) };
        private readonly TextBlock emptyHint = Label("", 12, "Sb.Muted");
        private readonly Border composer = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(12, 4, 12, 0) };
        private readonly WrapPanel attachments = new WrapPanel { Margin = new Thickness(8, 8, 8, 0) };
        private readonly TextBox prompt = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MinHeight = 48, MaxHeight = 200, Padding = new Thickness(6, 8, 6, 4)
        };
        private readonly TextBlock placeholder = Label("Ask Claude about your code…", 13, "Sb.Muted");
        private readonly Button attach = IconButton("\uE710", "Add context");
        private readonly ToggleButton suggest = new ToggleButton { Content = "Suggest edits" };
        private readonly ToggleButton reads = new ToggleButton
        {
            Content = "Allow file reads", ToolTip = "Let Claude use its Read, Glob and Grep tools for this request."
        };
        private readonly Button send = IconButton("\uE74A", "Send (Ctrl+Enter)", "Send");
        private readonly Button stop = IconButton("\uE71A", "Stop");
        private readonly TextBlock status = Label("", 11, "Sb.Muted");
        private readonly TextBlock workspaceLabel = Label("", 11, "Sb.Muted");
        private readonly List<EditorSnapshot> attached = new List<EditorSnapshot>();
        private readonly Dictionary<EditorSnapshot, EditCard> proposals = new Dictionary<EditorSnapshot, EditCard>();
        private string workspace;
        private CancellationTokenSource running;
        private IVsWindowFrame preview;
        private EditorSnapshot previewItem;
        private readonly DispatcherTimer workspaceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        private string activeSolution;
        private bool disposed;

        internal ChatPanel()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            PanelTheme.ApplyColors(Resources);
            PanelTheme.AddStyles(Resources);
            VSColorTheme.ThemeChanged += OnThemeChanged;
            FontSize = 13;
            SetResourceReference(FontFamilyProperty, VsFonts.EnvironmentFontFamilyKey);
            SetResourceReference(ForegroundProperty, "Sb.Text");
            var root = new DockPanel();
            root.SetResourceReference(Panel.BackgroundProperty, "Sb.Back");
            Content = root;
            Place(root, BuildHeader(), Dock.Top);
            Place(root, BuildFooter(), Dock.Bottom);
            Place(root, BuildComposer(), Dock.Bottom);
            root.Children.Add(BuildMessages());

            prompt.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && send.IsEnabled)
                {
                    e.Handled = true;
                    send.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                }
            };
            prompt.TextChanged += (s, e) => UpdateControls();
            prompt.GotKeyboardFocus += (s, e) => composer.SetResourceReference(Border.BorderBrushProperty, "Sb.Accent");
            prompt.LostKeyboardFocus += (s, e) => composer.SetResourceReference(Border.BorderBrushProperty, "Sb.Border");
            send.Click += OnSend;
            stop.Click += (s, e) => running?.Cancel();
            newChat.Click += (s, e) => Guard(NewConversation);
            history.SelectionChanged += (s, e) => Show(history.SelectedItem as Conversation);
            workspaceTimer.Tick += (s, e) => Guard(CheckWorkspace);
            Loaded += (s, e) =>
            {
                Guard(CheckWorkspace);
                workspaceTimer.Start();
            };
            Unloaded += (s, e) => workspaceTimer.Stop();
            UpdateControls();
        }

        private FrameworkElement BuildHeader()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var bar = new DockPanel { Margin = new Thickness(6, 5, 8, 5) };
            Place(bar, more, Dock.Right);
            Place(bar, newChat, Dock.Right);
            AddMenu(bar, more, PlacementMode.Bottom, ("Sign in to Claude Code", ClaudeClient.SignIn));
            AutomationProperties.SetName(history, "Conversation history");
            bar.Children.Add(history);
            var header = new Border { Child = bar, BorderThickness = new Thickness(0, 0, 0, 1) };
            header.SetResourceReference(Border.BorderBrushProperty, "Sb.Border");
            return header;
        }

        private FrameworkElement BuildMessages()
        {
            var title = Label("What would you like to work on?", 16, "Sb.Text");
            title.FontWeight = FontWeights.SemiBold;
            title.TextAlignment = emptyHint.TextAlignment = TextAlignment.Center;
            emptyHint.Margin = new Thickness(0, 6, 0, 0);
            empty.Children.Add(title);
            empty.Children.Add(emptyHint);
            scroll.Content = messages;
            // The text boxes inside messages would otherwise swallow the wheel.
            scroll.PreviewMouseWheel += (s, e) =>
            {
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta);
                e.Handled = true;
            };
            var area = new Grid();
            area.Children.Add(empty);
            area.Children.Add(scroll);
            return area;
        }

        private FrameworkElement BuildComposer()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            composer.SetResourceReference(Border.BackgroundProperty, "Sb.Input");
            composer.SetResourceReference(Border.BorderBrushProperty, "Sb.Border");
            AutomationProperties.SetName(prompt, "Message");
            prompt.ToolTip = "Ctrl+Enter sends.";
            placeholder.IsHitTestVisible = false;
            placeholder.Margin = new Thickness(8, 8, 8, 0);
            var input = new Grid();
            input.Children.Add(placeholder);
            input.Children.Add(prompt);

            send.SetResourceReference(StyleProperty, "Sb.Send");
            stop.SetResourceReference(StyleProperty, "Sb.Send");
            var actions = new DockPanel { Margin = new Thickness(6, 0, 6, 6) };
            var submit = new Grid { VerticalAlignment = VerticalAlignment.Bottom };
            submit.Children.Add(send);
            submit.Children.Add(stop);
            Place(actions, submit, Dock.Right);
            var options = new WrapPanel();
            AddMenu(options, attach, PlacementMode.Top,
                ("Attach selection", () => Attach(EditorContext.Capture(false))),
                ("Attach file", () => Attach(EditorContext.Capture(true))),
                ("Add errors", AddErrors));
            options.Children.Add(attach);
            options.Children.Add(suggest);
            options.Children.Add(reads);
            actions.Children.Add(options);

            var content = new StackPanel();
            content.Children.Add(attachments);
            content.Children.Add(input);
            content.Children.Add(actions);
            composer.Child = content;
            return composer;
        }

        private FrameworkElement BuildFooter()
        {
            var footer = new DockPanel { Margin = new Thickness(14, 5, 14, 8), MinHeight = 16 };
            workspaceLabel.TextWrapping = TextWrapping.NoWrap;
            workspaceLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            workspaceLabel.MaxWidth = 170;
            workspaceLabel.Margin = new Thickness(10, 0, 0, 0);
            Place(footer, workspaceLabel, Dock.Right);
            status.MaxHeight = 96;
            footer.Children.Add(status);
            return footer;
        }

        private static void Place(DockPanel panel, UIElement child, Dock side)
        {
            DockPanel.SetDock(child, side);
            panel.Children.Add(child);
        }

        private static TextBlock Label(string text, double size, string color)
        {
            var label = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
            label.SetResourceReference(TextBlock.ForegroundProperty, color);
            return label;
        }

        private static Button IconButton(string glyph, string tip, string name = null)
        {
            var button = new Button { Content = glyph, ToolTip = tip };
            button.SetResourceReference(StyleProperty, "Sb.Icon");
            AutomationProperties.SetName(button, name ?? tip);
            return button;
        }

        private void AddMenu(Panel host, Button owner, PlacementMode placement, params (string Text, Action Run)[] items)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var list = new StackPanel();
            var frame = new Border { Child = list, Padding = new Thickness(4), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
            frame.SetResourceReference(Border.BackgroundProperty, "Sb.Menu");
            frame.SetResourceReference(Border.BorderBrushProperty, "Sb.Border");
            var popup = new Popup { Child = frame, PlacementTarget = owner, Placement = placement, StaysOpen = false, AllowsTransparency = true };
            foreach (var item in items)
            {
                var entry = new Button { Content = item.Text };
                entry.SetResourceReference(StyleProperty, "Sb.MenuItem");
                entry.Click += (s, e) =>
                {
                    popup.IsOpen = false;
                    Guard(item.Run);
                };
                list.Children.Add(entry);
            }
            // A click on the owner first closes an open menu; do not let the same click open it again.
            var closed = Stopwatch.StartNew();
            popup.Closed += (s, e) => closed.Restart();
            popup.Opened += (s, e) => ((UIElement)list.Children[0]).Focus();
            frame.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                e.Handled = true;
                popup.IsOpen = false;
                owner.Focus();
            };
            owner.Click += (s, e) => popup.IsOpen = closed.ElapsedMilliseconds > 200;
            host.Children.Add(popup);
        }

        private void OnThemeChanged(ThemeChangedEventArgs e) => PanelTheme.ApplyColors(Resources);

        private void Guard(Action action)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try { action(); }
            catch (Exception error) { Status(error.Message, true); }
        }

        private void Status(string text, bool error = false)
        {
            status.Text = text;
            status.ToolTip = text.Length == 0 ? null : text;
            status.SetResourceReference(TextBlock.ForegroundProperty, error ? "Sb.Error" : "Sb.Muted");
        }

        private void Show(Conversation chat)
        {
            messages.Children.Clear();
            if (chat != null)
            {
                foreach (var message in chat.Messages) messages.Children.Add(message.CreateView());
            }
            emptyHint.Text = chat?.Id != null
                ? "Your next message will resume this session."
                : "Select code and choose “Ask Claude Code about Selection”, or use + to attach a file.";
            UpdateEmptyState();
            scroll.ScrollToEnd();
            Status("");
        }

        private void UpdateEmptyState() =>
            empty.Visibility = messages.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        private void ScrollIfAtEnd()
        {
            if (scroll.VerticalOffset >= scroll.ScrollableHeight - 40) scroll.ScrollToEnd();
        }

        private void AddErrors()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            CheckWorkspace();
            string diagnostics = EditorContext.Diagnostics();
            prompt.AppendText(string.IsNullOrWhiteSpace(prompt.Text)
                ? "Help me fix these diagnostics:\n" : "\n\nDiagnostics:\n");
            prompt.AppendText(diagnostics);
            prompt.Focus();
            prompt.ScrollToEnd();
        }

        private void CheckWorkspace()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (disposed) return;
            if (history.Items.Count != 0 &&
                string.Equals(activeSolution, EditorContext.SolutionPath(), StringComparison.OrdinalIgnoreCase)) return;
            running?.Cancel();
            RefreshWorkspace(null);
        }

        internal void ActivateChat(EditorSnapshot selection)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (running != null || proposals.Count > 0)
            {
                if (selection != null) Status("Finish the current request or review before attaching code.");
                return;
            }
            RefreshWorkspace(selection);
            if (selection != null) Attach(selection);
            prompt.Focus();
        }

        private void RefreshWorkspace(EditorSnapshot attachment)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var solution = EditorContext.SolutionPath();
            activeSolution = solution;
            var context = attachment ?? attached.FirstOrDefault();
            string folder = context != null && context.Solution == null ? Path.GetDirectoryName(context.FileName) : null;
            var next = solution ?? folder ?? (Directory.Exists(workspace) ? workspace : null);
            if (history.Items.Count > 0 && string.Equals(next, workspace, StringComparison.OrdinalIgnoreCase)) return;
            if (workspace != null) prompt.Clear();
            workspace = next;
            ClosePreview();
            proposals.Clear();
            attached.Clear();
            history.Items.Clear();
            reads.IsChecked = false;
            suggest.IsChecked = false;
            workspaceLabel.Text = next == null ? "No solution open" : Path.GetFileName(next);
            workspaceLabel.ToolTip = next;
            NewConversation();
            if (workspace != null)
            {
                foreach (var item in Conversation.History(workspace).Take(50)) history.Items.Add(item);
            }
            ShowAttachments();
        }

        private void NewConversation()
        {
            if (history.Items.Count == 0 || ((Conversation)history.Items[0]).Id != null)
                history.Items.Insert(0, new Conversation());
            history.SelectedIndex = 0;
        }

        private void Attach(EditorSnapshot item)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            RefreshWorkspace(item);
            attached.RemoveAll(file => string.Equals(file.FileName, item.FileName, StringComparison.OrdinalIgnoreCase));
            attached.Add(item);
            Status("Attached " + item.Label);
            ShowAttachments();
        }

        private void ShowAttachments()
        {
            attachments.Children.Clear();
            foreach (var item in attached)
            {
                var remove = IconButton("\uE711", "Remove " + item.Label);
                remove.Width = remove.Height = 18;
                remove.FontSize = 9;
                remove.Click += (s, e) =>
                {
                    attached.Remove(item);
                    ShowAttachments();
                };
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var label = Label(item.Label, 11, "Sb.Text");
                label.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(label);
                row.Children.Add(remove);
                var chip = new Border
                {
                    Child = row, ToolTip = item.FileName, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
                    Padding = new Thickness(7, 1, 2, 1), Margin = new Thickness(0, 0, 5, 3)
                };
                chip.SetResourceReference(Border.BackgroundProperty, "Sb.Hover");
                chip.SetResourceReference(Border.BorderBrushProperty, "Sb.Border");
                attachments.Children.Add(chip);
            }
            UpdateControls();
        }

        private void UpdateControls()
        {
            bool busy = running != null;
            bool reviewing = proposals.Count > 0;
            bool ready = !busy && !reviewing;
            history.IsEnabled = newChat.IsEnabled = prompt.IsEnabled = ready;
            attachments.IsEnabled = attach.IsEnabled = reads.IsEnabled = ready;
            send.IsEnabled = ready && !string.IsNullOrWhiteSpace(prompt.Text);
            stop.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            send.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            attachments.Visibility = attached.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            suggest.IsEnabled = ready && attached.Count > 0;
            if (attached.Count == 0) suggest.IsChecked = false;
            suggest.ToolTip = attached.Count == 0
                ? "Attach code first." : "Ask for replacements that you can review and apply.";
            placeholder.Visibility = prompt.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            placeholder.Text = reviewing ? "Apply or reject the proposed edits to continue." : "Ask Claude about your code…";
        }

        private void OnSend(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (running != null || proposals.Count != 0) return;
            _ = SendSafelyAsync();
        }

        private async Task SendSafelyAsync()
        {
            try { await SendAsync(); }
            catch (Exception error) { Status(error.Message, true); }
        }

        private async Task SendAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            string question = prompt.Text.Trim();
            if (question.Length == 0) return;
            string previous = workspace;
            RefreshWorkspace(null);
            if (workspace == null) throw new InvalidOperationException("Open a solution or attach a file first.");
            if (previous != workspace) throw new InvalidOperationException("Workspace changed. Check the active solution before sending.");
            var items = attached.ToList();
            foreach (var item in items) item.CheckCurrent();
            var solution = EditorContext.SolutionPath();
            string directory = solution == null ? workspace : Path.GetDirectoryName(solution);
            if (solution == null && MessageBox.Show("Run Claude Code in " + directory + "?", "Studio Bridge",
                MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;

            var chat = (Conversation)history.SelectedItem;
            string requestWorkspace = workspace;
            bool editing = suggest.IsChecked == true;
            bool allowReads = reads.IsChecked == true;
            string message = ClaudeClient.Prompt(question, items, editing);
            var asked = new ChatMessage(true, question, string.Join(", ", items.Select(item => item.Label)));
            var answer = new AssistantMessageView();
            messages.Children.Add(asked.CreateView());
            messages.Children.Add(answer);
            answer.SetBusy(true);
            UpdateEmptyState();
            scroll.ScrollToEnd();
            using var request = new CancellationTokenSource();
            running = request;
            prompt.Clear();
            UpdateControls();
            Status(editing ? "Preparing edits…" : "Waiting for Claude…");
            var received = new StringBuilder();
            var drawn = Stopwatch.StartNew();
            var progress = new Progress<string>(chunk =>
            {
                if (running != request || disposed || request.IsCancellationRequested || workspace != requestWorkspace) return;
                received.Append(chunk);
                // Redraw less often as the reply grows, so long replies stay smooth.
                if (drawn.ElapsedMilliseconds < Math.Min(60 + received.Length / 50, 500)) return;
                answer.Update(received.ToString());
                ScrollIfAtEnd();
                Status("Receiving…");
                drawn.Restart();
            });
            try
            {
                var reply = await Task.Run(() => ClaudeClient.RunAsync(directory, chat.Id, message,
                    editing ? items.Count : 0, allowReads, progress, request.Token));
                request.Token.ThrowIfCancellationRequested();
                if (!string.Equals(solution, EditorContext.SolutionPath(), StringComparison.OrdinalIgnoreCase))
                {
                    RefreshWorkspace(null);
                    Status("Solution changed. The previous response was discarded.");
                    return;
                }
                var changes = new Dictionary<EditorSnapshot, string>();
                foreach (var pair in reply.Replacements)
                {
                    var target = items[pair.Key];
                    string text = target.Normalize(pair.Value);
                    if (text != target.Selected) changes.Add(target, text);
                }
                chat.Messages.Add(asked);
                chat.Messages.Add(new ChatMessage(false, reply.Text));
                answer.Update(reply.Text);
                foreach (var change in changes)
                {
                    var item = change.Key;
                    var card = new EditCard(item.Label, change.Value,
                        () => Guard(() => Preview(item)), () => Guard(() => Apply(item)), () => Guard(() => Reject(item)));
                    proposals.Add(item, card);
                    answer.Append(card);
                }
                attached.Clear();
                ShowAttachments();
                ScrollIfAtEnd();
                Status(changes.Count > 0 ? "Review each proposed edit before applying it." : "");
                try
                {
                    chat.Remember(workspace, reply.SessionId, question);
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    Status("Received the reply, but could not save the session shortcut. " + error.Message, true);
                }
            }
            catch (Exception error)
            {
                if (disposed || workspace != requestWorkspace || history.SelectedItem != chat) return;
                prompt.Text = question;
                Show(chat);
                Status(request.IsCancellationRequested ? "Stopped" : error.Message, !request.IsCancellationRequested);
            }
            finally
            {
                running = null;
                answer.SetBusy(false);
                if (!disposed) UpdateControls();
            }
        }

        private void Preview(EditorSnapshot item)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!proposals.TryGetValue(item, out var card)) return;
            ClosePreview();
            preview = item.Preview(card.Replacement);
            previewItem = item;
            card.CanApply = true;
        }

        private void ClosePreview()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            foreach (var card in proposals.Values) card.CanApply = false;
            var frame = preview;
            preview = null;
            previewItem = null;
            if (frame == null) return;
            try { frame.CloseFrame((uint)__FRAMECLOSE.FRAMECLOSE_NoSave); }
            catch (System.Runtime.InteropServices.COMException) { }
        }

        private void Apply(EditorSnapshot item)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (preview == null || previewItem != item || !proposals.TryGetValue(item, out var card)) return;
            item.Apply(card.Replacement);
            Resolve(item, "Applied");
            Status("Applied to " + item.Label + ". Review and save in the editor.");
        }

        private void Reject(EditorSnapshot item)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!proposals.ContainsKey(item)) return;
            Resolve(item, "Rejected");
            Status(proposals.Count > 0 ? "Review the remaining edits." : "");
        }

        private void Resolve(EditorSnapshot item, string outcome)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (previewItem == item) ClosePreview();
            proposals[item].Finish(outcome);
            proposals.Remove(item);
            UpdateControls();
        }

        internal void Shutdown()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            disposed = true;
            VSColorTheme.ThemeChanged -= OnThemeChanged;
            workspaceTimer.Stop();
            running?.Cancel();
            ClosePreview();
        }

        /// <summary>One proposed replacement, shown under the reply that suggested it.</summary>
        private sealed class EditCard : Border
        {
            private const int VisibleLines = 14;
            private readonly Button apply = new Button { Content = "Apply", ToolTip = "Review the diff first." };
            private readonly WrapPanel actions = new WrapPanel { Margin = new Thickness(8, 0, 8, 8) };

            internal string Replacement { get; }

            internal EditCard(string label, string replacement, Action review, Action applyEdit, Action reject)
            {
                Replacement = replacement;
                Margin = new Thickness(0, 8, 0, 4);
                CornerRadius = new CornerRadius(6);
                BorderThickness = new Thickness(1);
                SetResourceReference(BorderBrushProperty, "Sb.Border");
                var title = Label(label, 12, "Sb.Text");
                title.FontWeight = FontWeights.SemiBold;
                title.Margin = new Thickness(9, 7, 9, 0);
                var lines = replacement.Replace("\r\n", "\n").Split('\n');
                string code = replacement.Length == 0 ? "(deletes the selection)" : string.Join("\n", lines.Take(VisibleLines));
                if (lines.Length > VisibleLines) code += $"\n… {lines.Length - VisibleLines} more lines in the diff";
                var sample = new TextBox
                {
                    Text = code, IsReadOnly = true, TextWrapping = TextWrapping.NoWrap, FontFamily = PanelTheme.CodeFont, FontSize = 12,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(7, 6, 7, 6), Margin = new Thickness(8, 6, 8, 8)
                };
                sample.SetResourceReference(Control.BackgroundProperty, "Sb.Code");
                AutomationProperties.SetName(sample, "Proposed code");
                var open = new Button { Content = "Review diff" };
                var refuse = new Button { Content = "Reject" };
                open.Click += (s, e) => review();
                apply.Click += (s, e) => applyEdit();
                refuse.Click += (s, e) => reject();
                apply.SetResourceReference(StyleProperty, "Sb.Primary");
                ToolTipService.SetShowOnDisabled(apply, true);
                actions.Children.Add(open);
                actions.Children.Add(apply);
                actions.Children.Add(refuse);
                CanApply = false;
                var content = new StackPanel();
                content.Children.Add(title);
                content.Children.Add(sample);
                content.Children.Add(actions);
                Child = content;
            }

            internal bool CanApply { set => apply.IsEnabled = value; }

            internal void Finish(string outcome)
            {
                actions.Children.Clear();
                actions.Children.Add(Label(outcome, 12, "Sb.Muted"));
            }
        }
    }
}
