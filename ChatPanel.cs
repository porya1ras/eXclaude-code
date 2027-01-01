using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json.Linq;
using Task = System.Threading.Tasks.Task;

// Everything in this control runs on the UI thread, including session callbacks, which are posted to its context.
#pragma warning disable VSTHRD010, VSTHRD001

namespace StudioBridge
{
    /// <summary>The chat: a header, the conversation, and a composer that gives way to a card when Claude needs a decision.</summary>
    internal sealed class ChatPanel : UserControl
    {
        private static readonly (string Id, string Name, string Short, string Icon, string Detail)[] Modes =
        {
            ("default", "Ask before edits", "Ask", "ask", "Claude asks before each edit and command."),
            ("acceptEdits", "Edit automatically", "Edit", "edit", "Claude edits files in this folder without asking."),
            ("plan", "Plan mode", "Plan", "plan", "Claude explores the code and presents a plan before editing."),
            ("auto", "Auto mode", "Auto", "auto", "Claude decides which actions are safe to do without asking.")
        };

        // The scroll bar keeps its place, so that text and the message on top of it share their right edge.
        private const double ScrollBarWidth = 10;
        private readonly TextBlock title = Ui.Label("");
        private readonly DockPanel titleRow = new DockPanel { Margin = new Thickness(16, 2, 11, 0), MinHeight = 28 };
        private readonly Button historyButton = Ui.IconButton("history", "Past conversations");
        private readonly Button changesButton = new Button();
        private readonly TextBlock changeCounts = new TextBlock { FontSize = 12 };
        private readonly Button bookmarksButton = Ui.IconButton("bookmark", "Bookmarks");
        private readonly StackPanel messages = new StackPanel();
        private readonly WorkingView working = new WorkingView();
        private readonly ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Visible, Focusable = false };
        private readonly PinnedMessage pinned;
        private readonly ContentControl empty = new ContentControl { VerticalAlignment = VerticalAlignment.Center, Focusable = false };
        private readonly TextBlock status = Ui.Label("", 12, "Sb.Muted");
        private readonly ContentControl cardHost = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Focusable = false, Visibility = Visibility.Collapsed
        };
        private readonly ScrollViewer cardScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        private readonly Border composer = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) };
        private readonly WrapPanel context = new WrapPanel { Margin = new Thickness(9, 9, 9, 0) };
        private readonly WrapPanel chips = new WrapPanel();
        private readonly TextBox prompt = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MinHeight = 38, MaxHeight = 200, Padding = new Thickness(10, 12, 10, 6), AllowDrop = true
        };
        private readonly TextBlock placeholder = Ui.Label("", 13, "Sb.Muted");
        private readonly Button attachButton = Ui.IconButton("plus", "Attach file or image");
        private readonly Button commandButton = Ui.IconButton("slash", "Commands (/)");
        private readonly Button editorChip = new Button();
        private readonly Button ringButton = new Button();
        private readonly ContextRing ring = new ContextRing();
        private readonly Button agentsButton = new Button();
        private readonly Button modelButton = new Button();
        private readonly Button clock = Ui.IconButton("clock", "");
        private readonly Button voiceButton = Ui.IconButton("mic", "Voice typing (Windows)");
        private readonly Button modeButton = new Button();
        private readonly Button send = Ui.IconButton("send", "Send (Enter)");
        // Lies over the conversation and the composer: the sign-in, or the account dialog.
        private readonly ContentControl cover = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            Focusable = false, Visibility = Visibility.Collapsed
        };
        private readonly ChoicePopup popup;
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };

        private readonly List<(string Label, string Icon, JObject Block)> attached = new List<(string, string, JObject)>();
        private readonly Dictionary<string, ToolView> tools = new Dictionary<string, ToolView>();
        private readonly List<(string Id, RequestCard Card, string Agent)> cards = new List<(string, RequestCard, string)>();
        private readonly AgentTasks agents = new AgentTasks();
        private readonly Dictionary<string, ToolView> agentViews = new Dictionary<string, ToolView>();
        private readonly DispatcherTimer agentClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly StringBuilder liveText = new StringBuilder();
        private readonly StringBuilder liveThinking = new StringBuilder();
        private readonly Stopwatch drawn = Stopwatch.StartNew();
        private readonly SessionChanges changes = new SessionChanges();
        private readonly Dictionary<string, FrameworkElement> replies = new Dictionary<string, FrameworkElement>();
        private (AssistantTextView View, string Id, string Text, DateTime Time) lastReply;
        private ReplyFooter newestFooter;
        private string suggestion;
        private (string Model, string Effort, bool Ultracode, bool UltracodeAvailable) applied;
        private int effortChanges;
        private TimeSpan cacheLife;
        private DateTime cacheUntil;
        private AssistantTextView liveView;
        private ThinkingView liveThought;
        private string lastText = "";
        private List<Choice> commands = new List<Choice>();
        private JArray models = new JArray();
        private List<string> files;
        private DateTime filesRead;
        private ClaudeSession session;
        private string workspace;
        private string chatId;
        private string mode = "default";
        private string model;
        private string effort;
        private long contextTokens;
        private bool busy;
        private bool trusted;
        private bool includeEditor = true;
        private EditorState editor;
        private Action closeDiff;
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
            popup = new ChoicePopup(root);
            pinned = new PinnedMessage(view => scroll.ScrollToVerticalOffset(scroll.VerticalOffset + Top(view)));
            Dock(root, BuildHeader(), System.Windows.Controls.Dock.Top);
            var chat = new DockPanel();
            Dock(chat, BuildBottom(), System.Windows.Controls.Dock.Bottom);
            chat.Children.Add(BuildMessages());
            var body = new Grid();
            body.Children.Add(chat);
            body.Children.Add(cover);
            root.Children.Add(body);
            Markdown.OpenFile = (path, line) => Guard(() => OpenFile(path, line));

            timer.Tick += (s, e) => Guard(Poll);
            Loaded += (s, e) =>
            {
                Guard(Poll);
                timer.Start();
            };
            Unloaded += (s, e) => timer.Stop();
            agentClock.Tick += (s, e) => Guard(ShowAgents);
            UpdateControls();
        }

        // ---- Layout ----

        /// <summary>Moves the window between its docked place and the document area. The window sets it.</summary>
        internal Action ToggleExpanded { get; set; } = () => { };

        private FrameworkElement BuildHeader()
        {
            var name = Ui.Label("eXclaude code", 13, "Sb.Body");
            name.VerticalAlignment = VerticalAlignment.Center;
            var line = new Border { Width = 1, Height = 16, Margin = new Thickness(5, 0, 5, 0) };
            line.SetResourceReference(Border.BackgroundProperty, "Sb.Border");
            historyButton.Click += (s, e) => Guard(ShowHistory);
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            tools.Children.Add(historyButton);
            tools.Children.Add(Ui.IconButton("plus", "New conversation", () => Guard(NewConversation)));
            tools.Children.Add(line);
            tools.Children.Add(Ui.IconButton("expand", "Move between the side and the editor area", () => Guard(() => ToggleExpanded())));
            var top = new DockPanel { Margin = new Thickness(11, 4, 6, 0) };
            Dock(top, tools, System.Windows.Controls.Dock.Right);
            top.Children.Add(name);

            title.FontWeight = FontWeights.SemiBold;
            title.TextWrapping = TextWrapping.NoWrap;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.HorizontalAlignment = HorizontalAlignment.Left;
            title.VerticalAlignment = VerticalAlignment.Center;
            changesButton.Content = changeCounts;
            changesButton.Padding = new Thickness(7, 3, 7, 4);
            changesButton.Margin = new Thickness(10, 0, 5, 0);
            changesButton.VerticalAlignment = VerticalAlignment.Center;
            changesButton.ToolTip = "Files that Claude changed in this conversation";
            AutomationProperties.SetName(changesButton, "Changed files");
            changesButton.Click += (s, e) => Guard(ShowChanges);
            bookmarksButton.Click += (s, e) => Guard(ShowBookmarks);
            Dock(titleRow, bookmarksButton, System.Windows.Controls.Dock.Right);
            Dock(titleRow, changesButton, System.Windows.Controls.Dock.Right);
            titleRow.Children.Add(title);

            var header = new StackPanel();
            header.Children.Add(top);
            header.Children.Add(titleRow);
            return header;
        }

        private void SetTitle(string text)
        {
            title.Text = text;
            title.ToolTip = text;
            title.FlowDirection = Markdown.Direction(text);
        }

        private FrameworkElement BuildMessages()
        {
            var column = new StackPanel { Margin = new Thickness(16, 0, 16 - ScrollBarWidth, 6), MaxWidth = 860 };
            column.Children.Add(messages);
            column.Children.Add(working);
            scroll.Content = column;
            var area = new Grid();
            // The text boxes inside messages would otherwise swallow the wheel.
            area.PreviewMouseWheel += (s, e) =>
            {
                if (ScrollsInside(e.OriginalSource as DependencyObject, e.Delta)) return;
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta);
                e.Handled = true;
            };
            scroll.ScrollChanged += (s, e) => PinMessage();
            pinned.MaxWidth = 860;
            pinned.Margin = new Thickness(16, 0, 16, 0);
            empty.Margin = new Thickness(28, 0, 28, 0);
            area.Children.Add(scroll);
            // Above the scroll viewer, which takes every click in its area, even where it is transparent.
            area.Children.Add(empty);
            area.Children.Add(pinned);
            area.ClipToBounds = true;
            return area;
        }

        private double Top(UIElement view) => view.TranslatePoint(new Point(), scroll).Y;

        /// <summary>Keeps the message above the visible reply in place once it scrolls out.</summary>
        private void PinMessage()
        {
            UserMessageView current = null;
            double next = double.PositiveInfinity;
            foreach (var view in messages.Children.OfType<UserMessageView>())
            {
                double top = Top(view) - UserMessageView.Gap;
                if (top >= 0)
                {
                    next = top;
                    break;
                }
                current = view;
            }
            pinned.Show(current, next);
        }

        private bool ScrollsInside(DependencyObject element, int delta)
        {
            while (element != null && element != scroll)
            {
                if (element is ScrollViewer inner && inner != scroll && inner.ScrollableHeight > 0 &&
                    (delta > 0 ? inner.VerticalOffset > 0 : inner.VerticalOffset < inner.ScrollableHeight)) return true;
                element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
            }
            return false;
        }

        private FrameworkElement BuildBottom()
        {
            composer.SetResourceReference(Border.BackgroundProperty, "Sb.Input");
            composer.SetResourceReference(Border.BorderBrushProperty, "Sb.Border");
            AutomationProperties.SetName(prompt, "Message");
            placeholder.IsHitTestVisible = false;
            placeholder.Margin = new Thickness(12, 12, 12, 6);
            var input = new Grid();
            input.Children.Add(prompt);
            input.Children.Add(placeholder);
            prompt.PreviewKeyDown += OnPromptKey;
            prompt.TextChanged += (s, e) =>
            {
                prompt.FlowDirection = Markdown.Direction(prompt.Text);
                UpdateControls();
                Guard(Suggest);
            };
            prompt.GotKeyboardFocus += (s, e) => UpdateBorder();
            prompt.LostKeyboardFocus += (s, e) =>
            {
                UpdateBorder();
                popup.CloseInline();
            };
            CommandManager.AddPreviewCanExecuteHandler(prompt, OnCanPaste);
            CommandManager.AddPreviewExecutedHandler(prompt, OnPaste);
            prompt.PreviewDragOver += (s, e) =>
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            };
            prompt.PreviewDrop += (s, e) =>
            {
                if (!(e.Data.GetData(DataFormats.FileDrop) is string[] dropped)) return;
                e.Handled = true;
                Guard(() => { foreach (var file in dropped) AttachFile(file); });
            };

            foreach (var button in new[] { editorChip, modelButton, modeButton, ringButton, agentsButton }) button.SetResourceReference(StyleProperty, "Sb.Chip");
            editorChip.SetResourceReference(BackgroundProperty, "Sb.Code");
            editorChip.Height = 22;
            editorChip.Margin = new Thickness(0, 0, 5, 3);
            editorChip.MaxWidth = 220;
            editorChip.Click += (s, e) =>
            {
                includeEditor = !includeEditor;
                UpdateControls();
            };
            ringButton.Content = ring;
            ringButton.Width = 28;
            ringButton.Padding = new Thickness(0);
            ringButton.Click += (s, e) => Guard(ShowContextMenu);
            ShowContext(null);
            agentsButton.Padding = new Thickness(5, 1, 6, 2);
            agentsButton.Click += (s, e) => Guard(() => ShowAgentMap());
            modelButton.ToolTip = "Switch model or effort";
            modelButton.Padding = new Thickness(6, 1, 6, 2);
            modelButton.Click += (s, e) => ShowModels();
            clock.Visibility = Visibility.Collapsed;
            clock.Focusable = false;
            clock.Cursor = Cursors.Arrow;
            voiceButton.Click += (s, e) =>
            {
                prompt.Focus();
                VoiceTyping.Toggle();
            };
            modeButton.Click += (s, e) => ShowModes();
            modeButton.Padding = new Thickness(5, 1, 7, 2);
            attachButton.Click += (s, e) => Guard(ShowAttachMenu);
            commandButton.Click += (s, e) => ShowCommandMenu();
            send.SetResourceReference(StyleProperty, "Sb.Send");
            send.Margin = new Thickness(3, 0, 0, 0);
            send.Click += (s, e) => Guard(SendOrStop);

            var right = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var button in new[] { clock, voiceButton, modeButton, send }) right.Children.Add(button);
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var button in new[] { attachButton, commandButton, ringButton, modelButton, agentsButton }) left.Children.Add(button);
            var bar = new DockPanel { Margin = new Thickness(6, 2, 5, 5), LastChildFill = false };
            Dock(bar, right, System.Windows.Controls.Dock.Right);
            Dock(bar, left, System.Windows.Controls.Dock.Left);
            bar.SizeChanged += (s, e) => UpdateControls();
            footer = bar;

            context.Children.Add(editorChip);
            context.Children.Add(chips);
            var content = new StackPanel();
            content.Children.Add(context);
            content.Children.Add(input);
            content.Children.Add(bar);
            composer.Child = content;

            status.Margin = new Thickness(4, 0, 4, 6);
            status.MaxHeight = 96;
            // A long request must not push its own answers out of a short window.
            cardScroll.Content = cardHost;
            SizeChanged += (s, e) => cardScroll.MaxHeight = Math.Max(160, e.NewSize.Height - 110);
            var bottom = new StackPanel { Margin = new Thickness(16, 4, 16, 15), MaxWidth = 860 };
            bottom.Children.Add(status);
            bottom.Children.Add(cardScroll);
            bottom.Children.Add(composer);
            return bottom;
        }

        private static void Dock(DockPanel panel, UIElement child, Dock side)
        {
            DockPanel.SetDock(child, side);
            panel.Children.Add(child);
        }

        private void OnThemeChanged(ThemeChangedEventArgs e) => PanelTheme.ApplyColors(Resources);

        private void Guard(Action action)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try { action(); }
            catch (Exception error) { Status(error.Message, true); }
        }

        /// <summary>Runs an async action from an event handler and shows its error, if any.</summary>
#pragma warning disable VSTHRD100 // It catches every exception itself.
        private async void Start(Func<Task> action)
#pragma warning restore VSTHRD100
        {
            try { await action(); }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!disposed) Status(error.Message, true); }
        }

        private void Status(string text, bool error = false)
        {
            status.Text = text;
            status.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            status.SetResourceReference(TextBlock.ForegroundProperty, error ? "Sb.Error" : "Sb.Muted");
        }

        private void UpdateBorder() => composer.SetResourceReference(Border.BorderBrushProperty,
            mode == "plan" ? "Sb.Plan" : prompt.IsKeyboardFocused ? "Sb.Accent" : "Sb.Border");

        private void UpdateControls()
        {
            bool open = workspace != null && trusted;
            bool hasInput = !string.IsNullOrWhiteSpace(prompt.Text) || attached.Count > 0;
            bool stops = busy && !hasInput;
            composer.IsEnabled = open;
            composer.Opacity = open ? 1 : 0.5;
            send.Content = Icons.Create(stops ? "stop" : "send");
            send.ToolTip = stops ? "Stop (Esc)" : busy ? "Send next (Enter)" : "Send (Enter)";
            AutomationProperties.SetName(send, stops ? "Stop" : "Send");
            send.IsEnabled = open && (busy || hasInput);
            ShowPlaceholder();

            var current = Modes.FirstOrDefault(item => item.Id == mode);
            // In a narrow window the labels go first, so that every button stays in reach.
            double room = footer.ActualWidth == 0 ? double.PositiveInfinity : footer.ActualWidth;
            modeButton.Content = room < 300 ? Icons.Create(current.Icon ?? "ask") : IconText(current.Icon ?? "ask", current.Short ?? mode, 16);
            modeButton.ToolTip = (current.Name ?? mode) + " (Shift+Tab to change)";
            AutomationProperties.SetName(modeButton, "Mode: " + (current.Name ?? mode));
            modeButton.SetResourceReference(ForegroundProperty, mode == "plan" ? "Sb.Plan" : "Sb.Muted");
            modelButton.Content = ModelText(room >= 340);
            modelButton.Visibility = models.Count == 0 || room < (agents.Agents.Count + agents.Tasks.Count == 0 ? 260 : 310) ? Visibility.Collapsed : Visibility.Visible;
            ShowAgentsButton(roomForAgents = room >= 385 && !applied.Ultracode);
            popup.Refresh();

            editorChip.Visibility = editor == null ? Visibility.Collapsed : Visibility.Visible;
            context.Visibility = editor == null && attached.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (editor != null)
            {
                string about = Path.GetFileName(editor.Path) + (editor.HasSelection ? $" L{editor.StartLine}–{editor.EndLine}" : "");
                editorChip.Content = IconText(includeEditor ? editor.HasSelection ? "code" : "file" : "hidden", about);
                editorChip.Opacity = includeEditor ? 1 : 0.55;
                editorChip.ToolTip = (includeEditor ? "Claude sees this with your message. Click to hide it.\n" : "Hidden from Claude. Click to include it.\n") + editor.Path;
            }
            UpdateBorder();
            bool nothing = messages.Children.Count == 0;
            empty.Visibility = nothing ? Visibility.Visible : Visibility.Collapsed;
            titleRow.Visibility = nothing ? Visibility.Collapsed : Visibility.Visible;
            changesButton.Visibility = changes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>The hint in the empty message box: Claude's guess of the next message, or what the box is for.</summary>
        private void ShowPlaceholder()
        {
            placeholder.Visibility = prompt.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            string offer = busy ? null : suggestion;
            string text = offer ?? (busy ? "Add a follow-up…" : "Ask Claude to edit…");
            if (shownHint == text) return;
            shownHint = text;
            placeholder.Inlines.Clear();
            placeholder.FontStyle = offer == null ? FontStyles.Normal : FontStyles.Italic;
            placeholder.FlowDirection = offer == null ? FlowDirection.LeftToRight : Markdown.Direction(offer);
            placeholder.Inlines.Add(new Run(text));
            if (offer == null) return;
            var label = Ui.Label("Tab", 11, "Sb.Muted");
            label.FontStyle = FontStyles.Normal;
            var key = new Border { Child = label, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Padding = new Thickness(5, 0, 5, 1) };
            key.SetResourceReference(Border.BorderBrushProperty, "Sb.Muted");
            placeholder.Inlines.Add(new Run("  "));
            placeholder.Inlines.Add(new InlineUIContainer(key) { BaselineAlignment = BaselineAlignment.Center });
        }

        private string shownHint;
        private FrameworkElement footer;

        private static FrameworkElement IconText(string icon, string text, double size = 14)
        {
            var row = new DockPanel();
            var image = Icons.Create(icon, size);
            image.Margin = new Thickness(0, 0, 5, 0);
            Dock(row, image, System.Windows.Controls.Dock.Left);
            row.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            return row;
        }

        // ---- Workspace and sessions ----

        /// <summary>Follows the open solution and the active editor.</summary>
        private void Poll()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (disposed) return;
            ShowCacheTime();
            var active = EditorContext.Active();
            if (active?.Path != editor?.Path || active?.Selection != editor?.Selection || active?.StartLine != editor?.StartLine)
            {
                editor = active;
                UpdateControls();
            }
            string folder = EditorContext.Folder();
            // Without a solution, use the folder of the first file that was active, until a solution opens.
            if (folder == null) folder = standalone = standalone ?? (active == null ? null : Path.GetDirectoryName(active.Path));
            else standalone = null;
            if (initialized && string.Equals(folder, workspace, StringComparison.OrdinalIgnoreCase)) return;
            initialized = true;
            workspace = folder;
            files = null;
            trusted = folder != null && Workspace.IsTrusted(folder);
            historyButton.ToolTip = folder == null ? null : "Past conversations in " + folder;
            NewConversation();
        }

        private bool initialized;
        private string standalone;

        private void NewConversation()
        {
            ResetChat();
            SetTitle("");
            ShowWelcome();
            if (trusted) EnsureSession();
            prompt.Focus();
        }

        private void ResetChat()
        {
            if ((cover.Content as SignInView)?.InProgress != true) ShowCover(null);
            session?.Dispose();
            session = null;
            chatId = null;
            messages.Children.Clear();
            tools.Clear();
            agents.Clear();
            agentViews.Clear();
            ClearCards();
            EndLive();
            lastText = "";
            lastReply = default;
            newestFooter = null;
            replies.Clear();
            changes.Clear();
            suggestion = null;
            cacheUntil = default;
            ShowContext(null);
            ShowCacheTime();
            ShowBookmarkState();
            pinned.Show(null, 0);
            Status("");
            SetBusy(false);
        }

        private void ShowWelcome()
        {
            var column = new StackPanel { MaxWidth = 420 };
            void Line(string text, double size, string color, double top, bool strong = false)
            {
                var line = Ui.Label(text, size, color);
                line.TextAlignment = TextAlignment.Center;
                line.Margin = new Thickness(0, top, 0, 0);
                if (strong) line.FontWeight = FontWeights.SemiBold;
                column.Children.Add(line);
            }
            if (workspace == null)
            {
                Line("Open a solution or folder to start", 15, "Sb.Text", 0, true);
            }
            else if (!trusted)
            {
                Line("Do you trust the files in this folder?", 15, "Sb.Text", 0, true);
                Line(workspace, 12, "Sb.Text", 8);
                Line("Claude Code can read, edit and run files here. Settings in the folder can also start programs, such as hooks and MCP servers. " +
                    "Continue only if you know where the code comes from.", 12, "Sb.Muted", 8);
                var accept = Ui.TextButton("Yes, I trust this folder", () => Guard(TrustWorkspace), "Sb.Primary");
                accept.HorizontalAlignment = HorizontalAlignment.Center;
                accept.Margin = new Thickness(0, 14, 0, 0);
                column.Children.Add(accept);
            }
            else
            {
                Line("✻", 30, "Sb.Accent", 0);
                Line("What would you like to work on?", 15, "Sb.Text", 2, true);
                Line("Claude can read and edit " + Path.GetFileName(workspace) + ", run commands, and plan larger changes first.", 12, "Sb.Muted", 6);
            }
            empty.Content = column;
            UpdateControls();
        }

        private void TrustWorkspace()
        {
            Workspace.Trust(workspace);
            trusted = true;
            NewConversation();
        }

        private ClaudeSession EnsureSession()
        {
            if (session != null) return session;
            ClaudeSession started = null;
            started = new ClaudeSession(
                new SessionOptions { Directory = workspace, Resume = chatId, Mode = mode, Model = model, Effort = effort },
                message => { if (session == started) Guard(() => Handle(message)); },
                failure => { if (session == started) OnExited(failure); });
            session = started;
            Start(() => InitializeAsync(started));
            return started;
        }

        private async Task InitializeAsync(ClaudeSession started)
        {
            JObject info;
            // OnExited reports it if the process ends before it answers.
            try { info = await started.RequestAsync("initialize", ("promptSuggestions", true), ("perTaskStopAffordance", true), ("forwardNestedSubagentToolCalls", true)); }
            catch (InvalidOperationException) { return; }
            if (session != started) return;
            models = info["models"] as JArray ?? models;
            commands = (info["commands"] as JArray ?? new JArray())
                .Where(item => !((string)item["name"]).StartsWith("__", StringComparison.Ordinal))
                .Select(item => new Choice
                {
                    Title = "/" + (string)item["name"], Detail = (string)item["description"], Hint = NullIfLong((string)item["argumentHint"]), Section = "Slash commands"
                }).ToList();
            await ReadAppliedAsync();
            // No sign-in of its own can still mean an API key or a cloud provider, which the status tells apart.
            if (session != started || (string)info.SelectToken("account.tokenSource") != "none") return;
            var status = await ClaudeSession.AuthStatusAsync(workspace);
            if (session == started && (bool?)status["loggedIn"] == false && !busy && !(cover.Content is SignInView)) ShowSignIn(false);
        }

        /// <summary>Asks which model and effort are really in use, since settings files can choose them too.</summary>
        private async Task ReadAppliedAsync()
        {
            var current = session;
            if (current == null) return;
            int change = effortChanges;
            JObject settings;
            // Only for the labels: an older CLI cannot tell.
            try { settings = await current.RequestAsync("get_settings"); }
            catch (InvalidOperationException) { settings = null; }
            // A pick made in the meantime is newer than this answer, and asks again itself.
            if (current != session || change != effortChanges) return;
            var now = settings?["applied"];
            applied = ((string)now?["model"], (string)now?["effort"], (bool?)now?["ultracodeRequested"] == true, (bool?)now?["ultracodeAvailable"] == true);
            UpdateControls();
        }

        private static string NullIfLong(string hint) => string.IsNullOrEmpty(hint) || hint.Length > 24 ? null : hint;

        private void OnExited(string failure)
        {
            session = null;
            ClearCards();
            EndLive();
            agents.EndAll(DateTime.UtcNow);
            ShowAgents();
            SetBusy(false);
            if (failure == null) return;
            bool signedOut = Regex.IsMatch(failure, @"/login|auth login|not logged in|authenticat", RegexOptions.IgnoreCase);
            Add(signedOut ? new NoticeView(failure, true, "Sign in to Claude Code", SignIn) : new NoticeView(failure, true));
        }

        // ---- Account ----

        private void ShowCover(UIElement view)
        {
            if (cover.Content == view) return;
            (cover.Content as IDisposable)?.Dispose();
            cover.Content = view;
            cover.Visibility = view == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void CloseCover()
        {
            ShowCover(null);
            prompt.Focus();
        }

        /// <summary>Changing the account or the conversation stops Claude Code, which would lose the work of a running turn.</summary>
        private bool IsIdle()
        {
            bool background = agents.Working > 0 || agents.Tasks.Count > 0;
            if (busy) Status("Wait until Claude is done, or stop it first.");
            else if (background) Status("Wait until the agents and background tasks are done, or stop them in the agent map first.");
            return !busy && !background;
        }

        private void SignIn()
        {
            if (IsIdle() && !(cover.Content is SignInView)) ShowSignIn(true);
        }

        private void ShowSignIn(bool canCancel)
        {
            popup.Close();
            ShowCover(new SignInView(() => Guard(() =>
            {
                RestartSession();
                Status("Signed in.");
            }), canCancel ? CloseCover : (Action)null));
        }

        private async Task SignOutAsync()
        {
            if (!IsIdle()) return;
            Status("Signing out…");
            await ClaudeSession.SignOutAsync();
            if (disposed) return;
            Status("Signed out.");
            RestartSession();
        }

        /// <summary>A running process keeps its old credentials. The new one continues the same conversation.</summary>
        private void RestartSession()
        {
            session?.Dispose();
            session = null;
            agents.EndAll(DateTime.UtcNow);
            ShowAgents();
            SetBusy(false);
            CloseCover();
            if (workspace != null && trusted) EnsureSession();
        }

        private void ShowUsage()
        {
            if (workspace == null || !trusted) return;
            string folder = workspace;
            popup.Close();
            ShowCover(new UsageView(
                () => ClaudeSession.AuthStatusAsync(folder),
                () => ClaudeSession.WithinAsync(EnsureSession().RequestAsync("get_usage"), 45),
                CloseCover,
                request => Guard(() => Insert(request))));
        }

        // ---- Past conversations ----

        private void ShowHistory()
        {
            if (workspace == null || !trusted) return;
            popup.OpenTabs(historyButton, PlacementMode.Left, 340,
                new ChoiceTab { Title = "Local", Icon = "computer", Load = LocalSessionsAsync },
                new ChoiceTab { Title = "Cloud", Icon = "cloud", Load = CloudSessionsAsync });
        }

        private async System.Threading.Tasks.Task<ChoicePage> LocalSessionsAsync()
        {
            string folder = workspace;
            var saved = await Task.Run(() => Transcript.List(folder));
            if (saved.Count == 0) return new ChoicePage { Message = "No past conversations in this folder." };
            return new ChoicePage
            {
                Choices = saved.Select(item => new Choice
                {
                    Title = item.Title, Hint = Ago(item.Modified), Checked = item.Id == chatId, Section = Day(item.Modified),
                    Run = () => Start(() => ResumeAsync(item))
                }).ToList()
            };
        }

        private async System.Threading.Tasks.Task<ChoicePage> CloudSessionsAsync()
        {
            string folder = workspace;
            List<CloudSession> found;
            try { found = await CloudSessions.ListAsync(EnsureSession(), folder); }
            catch (CloudSessionsException error)
            {
                return new ChoicePage
                {
                    Message = error.Message, Action = error.NeedsSignIn ? "Sign in" : error.CanRetry ? "Reconnect" : "Open claude.ai/code",
                    Run = error.NeedsSignIn ? SignIn : error.CanRetry ? (Action)null : () => Ui.Browse(CloudSessions.Home)
                };
            }
            if (found.Count == 0)
                return new ChoicePage { Message = "No cloud sessions yet", Action = "Start one at claude.ai/code", Run = () => Ui.Browse(CloudSessions.Home) };
            return new ChoicePage
            {
                Choices = found.OrderBy(item => item.Archived).Select(item => new Choice
                {
                    Title = item.Title, Icon = "cloud", Hint = item.Modified == default ? null : Ago(item.Modified),
                    Detail = string.Join(" · ", new[]
                    {
                        item.Status == "running" ? "Running" : item.Status == "requires_action" ? "Needs input" : null, item.Repository, item.Branch
                    }.Where(part => !string.IsNullOrEmpty(part))),
                    Section = item.Archived ? "Archived sessions" : Day(item.Modified),
                    Run = () => Start(() => OpenCloudAsync(item))
                }).ToList()
            };
        }

        /// <summary>Copies a cloud session to this computer and continues it here.</summary>
        private async Task OpenCloudAsync(CloudSession cloud)
        {
            if (!IsIdle()) return;
            string folder = workspace;
            var reader = EnsureSession();
            Status($"Opening “{cloud.Title}” from the cloud…");
            SavedSession copy;
            try { copy = await CloudSessions.CopyAsync(reader, folder, cloud); }
            catch (CloudSessionsException error)
            {
                if (folder == workspace && session == reader) Status(error.Message, true);
                return;
            }
            // The person went on with something else in the meantime. The copy is in the local list.
            if (folder != workspace || session != reader || busy || disposed) return;
            await ResumeAsync(copy);
            if (chatId != copy.Id) return;
            Add(new NoticeView("This is a copy of a cloud session. What you do here stays on this computer." +
                (string.IsNullOrEmpty(cloud.Branch) ? "" : $" Its changes are on the branch {cloud.Branch}."), false, "Open on claude.ai", () => Ui.Browse(cloud.WebAddress)));
            UpdateControls();
        }

        private static string Day(DateTime time) => time.Date == DateTime.Today ? "Today"
            : time.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : time > DateTime.Today.AddDays(-7) ? "Past week" : "Older";

        private static string Ago(DateTime time)
        {
            var span = DateTime.Now - time;
            return span.TotalMinutes < 1 ? "now" : span.TotalHours < 1 ? (int)span.TotalMinutes + "m"
                : span.TotalDays < 1 ? (int)span.TotalHours + "h" : span.TotalDays < 7 ? (int)span.TotalDays + "d" : time.ToString("d");
        }

        private async Task ResumeAsync(SavedSession saved)
        {
            const int shown = 300;
            if (saved.Id == chatId) return;
            string folder = workspace;
            ResetChat();
            SetTitle(saved.Title);
            var entries = await Task.Run(() => Transcript.Load(folder, saved.Id));
            if (folder != workspace || chatId != null || session != null) return;
            chatId = saved.Id;
            if (entries.Count > shown) Add(new NoticeView("Earlier messages are not shown here. Claude still has them."));
            foreach (var entry in entries.Skip(Math.Max(0, entries.Count - shown))) Render(entry, true);
            foreach (var tool in tools.Values) tool.Abandon();
            tools.Clear();
            // What ran when this conversation was left ended with its process.
            agents.EndAll(DateTime.UtcNow);
            foreach (var agent in agents.Agents) agent.FailureSeen = true;
            ShowAgents();
            EndReply();
            ShowBookmarkState();
            UpdateControls();
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(scroll.ScrollToEnd));
            EnsureSession();
            prompt.Focus();
        }

        internal void ActivateChat(bool mentionSelection)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Poll();
            if (mentionSelection && editor != null)
                Insert(Workspace.Mention(workspace, editor.Path, editor.StartLine, editor.EndLine) + " ");
            prompt.Focus();
        }

        /// <summary>Asks a question that comes from a button elsewhere in Visual Studio. A message that is being written stays.</summary>
        internal void Ask(Question question)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Poll();
            Guard(() =>
            {
                var items = new List<(string Label, string Icon, JObject Block)>();
                if (question.Details != null) items.Add((question.Label, question.Icon, TextBlockOf("<ide_context>" + question.Details + "</ide_context>")));
                bool signingIn = cover.Content is SignInView;
                if (question.Sends && workspace != null && trusted && !signingIn)
                {
                    popup.Close();
                    ShowCover(null);
                    // The question says itself which code it is about.
                    Post(question.Text, items, false);
                    return;
                }
                // Also when the folder is not trusted yet or nobody is signed in: then it waits in the message box.
                attached.AddRange(items);
                ShowChips();
                Insert(question.Text + " ");
            });
        }

        internal void Shutdown()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            disposed = true;
            VSColorTheme.ThemeChanged -= OnThemeChanged;
            timer.Stop();
            agentClock.Stop();
            ShowCover(null);
            ClearCards();
            session?.Dispose();
            session = null;
        }

        // ---- Composer ----

        private void OnPromptKey(object sender, KeyEventArgs e)
        {
            if (popup.IsOpen && Keyboard.Modifiers == ModifierKeys.None && popup.HandleKey(e.Key)) e.Handled = true;
            else if (e.Key == Key.Enter && (Keyboard.Modifiers == ModifierKeys.None || Keyboard.Modifiers == ModifierKeys.Control))
            {
                e.Handled = true;
                if (!string.IsNullOrWhiteSpace(prompt.Text) || attached.Count > 0) Guard(Send);
            }
            else if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None && prompt.Text.Length == 0 && suggestion != null && !busy)
            {
                e.Handled = true;
                Replace(0, 0, suggestion);
            }
            else if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.Shift)
            {
                e.Handled = true;
                var available = AvailableModes().ToList();
                int index = available.FindIndex(item => item.Id == mode);
                Start(() => SetModeAsync(available[(index + 1) % available.Count].Id));
            }
            else if (e.Key == Key.Escape && busy)
            {
                e.Handled = true;
                Stop();
            }
        }

        /// <summary>Allows pasting files and images. By itself, a text box disables Paste unless the clipboard holds text.</summary>
        private void OnCanPaste(object sender, CanExecuteRoutedEventArgs e)
        {
            if (e.Command != ApplicationCommands.Paste || !ClipboardHasAttachment()) return;
            e.CanExecute = true;
            e.Handled = true;
        }

        private void OnPaste(object sender, ExecutedRoutedEventArgs e)
        {
            if (e.Command != ApplicationCommands.Paste || !ClipboardHasAttachment()) return;
            e.Handled = true;
            Guard(() =>
            {
                if (Clipboard.ContainsFileDropList())
                    foreach (var file in Clipboard.GetFileDropList().Cast<string>().ToList()) AttachFile(file);
                else AttachImage("Pasted image", "image/png", ClipboardPng());
            });
        }

        /// <summary>Whether to attach what is on the clipboard. Text that comes with a picture of itself, as from Office, is pasted as text.</summary>
        private static bool ClipboardHasAttachment()
        {
            try { return Clipboard.ContainsFileDropList() || (Clipboard.ContainsImage() || Clipboard.ContainsData("PNG")) && !Clipboard.ContainsText(); }
            // Another program is holding the clipboard.
            catch (System.Runtime.InteropServices.ExternalException) { return false; }
        }

        private static byte[] ClipboardPng()
        {
            if (Clipboard.GetData("PNG") is MemoryStream png) return png.ToArray();
            var image = Clipboard.GetImage() ?? throw new InvalidOperationException("Couldn’t read the image on the clipboard.");
            var encoder = new PngBitmapEncoder();
            // Some programs leave the alpha channel empty, which would make the whole image transparent.
            encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0)));
            using var bytes = new MemoryStream();
            encoder.Save(bytes);
            return bytes.ToArray();
        }

        /// <summary>Opens the command or file list when the text before the caret asks for one.</summary>
        private void Suggest()
        {
            string before = prompt.Text.Substring(0, Math.Min(prompt.CaretIndex, prompt.Text.Length));
            if (prompt.IsKeyboardFocused && Regex.IsMatch(before, @"^/\S*$"))
            {
                popup.OpenInline(composer, commands.Concat(LocalCommands()).Select(item => new Choice
                {
                    Title = item.Title, Detail = item.Detail, Hint = item.Hint,
                    Run = item.Run != null
                        ? (Action)(() => { prompt.Clear(); item.Run(); })
                        : () =>
                        {
                            Replace(0, prompt.CaretIndex, item.Title + " ");
                            if (item.Hint == null) Guard(Send);
                        }
                }), before);
                return;
            }
            var mention = Regex.Match(before, @"(?:^|\s)@([^\s""]*)$");
            if (prompt.IsKeyboardFocused && mention.Success && workspace != null)
            {
                if (files == null || DateTime.UtcNow - filesRead > TimeSpan.FromSeconds(30)) Start(ReadFilesAsync);
                if (files != null) SuggestFiles(mention.Groups[1].Value);
                return;
            }
            popup.CloseInline();
        }

        private void SuggestFiles(string filter)
        {
            int start = prompt.CaretIndex - filter.Length - 1;
            popup.OpenInline(composer, files.Select(file => new Choice
            {
                Title = file, Icon = "file",
                Run = () => Replace(start, prompt.CaretIndex - start, Workspace.Mention(null, file) + " ")
            }), filter);
        }

        private async Task ReadFilesAsync()
        {
            string folder = workspace;
            filesRead = DateTime.UtcNow;
            bool first = files == null;
            var found = await Task.Run(() => Workspace.Files(folder));
            if (folder != workspace) return;
            files = found;
            if (first) Suggest();
        }

        private void Replace(int start, int length, string text)
        {
            prompt.Text = prompt.Text.Remove(start, length).Insert(start, text);
            prompt.CaretIndex = start + text.Length;
            prompt.Focus();
        }

        private void Insert(string text)
        {
            int at = prompt.CaretIndex;
            if (at > 0 && !char.IsWhiteSpace(prompt.Text[at - 1])) text = " " + text;
            Replace(at, 0, text);
        }

        private IEnumerable<Choice> LocalCommands()
        {
            if (commands.All(item => item.Title != "/model"))
                yield return new Choice { Title = "/model", Detail = "Switch the model", Run = ShowModels };
            if (commands.All(item => item.Title != "/effort"))
                yield return new Choice { Title = "/effort", Detail = "Set how hard the model tries", Run = ShowModels };
            yield return new Choice { Title = "/resume", Detail = "Open a past conversation", Run = () => Guard(ShowHistory) };
            if (commands.All(item => item.Title != "/usage"))
                yield return new Choice { Title = "/usage", Detail = "View account info and usage", Run = ShowUsage };
            if (commands.All(item => item.Title != "/tasks"))
                yield return new Choice { Title = "/tasks", Detail = "Open the agent map", Run = () => Guard(() => ShowAgentMap()) };
            yield return new Choice { Title = "/login", Detail = "Sign in to Claude with another account", Run = SignIn };
            yield return new Choice { Title = "/logout", Detail = "Sign out of Claude on this computer", Run = () => Start(SignOutAsync) };
        }

        /// <summary>Commands that concern the panel itself. The CLI would only change its own side.</summary>
        private bool RunLocal(string text)
        {
            switch (text)
            {
                case "/clear": case "/new": NewConversation(); return true;
                case "/model": case "/effort": ShowModels(); return true;
                case "/resume": Guard(ShowHistory); return true;
                case "/usage": ShowUsage(); return true;
                case "/tasks": ShowAgentMap(); return true;
                case "/login": SignIn(); return true;
                case "/logout": Start(SignOutAsync); return true;
                default: return false;
            }
        }

        private void ShowAttachMenu()
        {
            popup.OpenMenu(attachButton, PlacementMode.Top, new[]
            {
                new Choice { Title = "Upload file or image…", Icon = "file", Run = () => Guard(BrowseFile) },
                new Choice { Title = "Mention a file from this project", Icon = "search", Hint = "@", Run = () => Insert("@") },
                new Choice { Title = "Add errors from the Error List", Icon = "warning", Run = () => Guard(AddErrors) }
            }, false);
        }

        private void ShowCommandMenu()
        {
            var items = new List<Choice>
            {
                new Choice { Title = "New conversation", Icon = "plus", Section = "Context", Run = () => Guard(NewConversation) },
                new Choice { Title = "Past conversations…", Icon = "history", Section = "Context", Run = () => Guard(ShowHistory) },
                new Choice { Title = "Mention a file…", Icon = "search", Section = "Context", Run = () => Insert("@") },
                new Choice { Title = "Switch model…", Icon = "model", Hint = ModelLabel(), Section = "Model", Run = ShowModels }
            };
            items.AddRange(EffortChoices(false));
            items.AddRange(new[]
            {
                new Choice { Title = "Account & usage…", Icon = "usage", Section = "Account", Run = ShowUsage },
                new Choice { Title = "Switch account…", Icon = "person", Section = "Account", Run = SignIn },
                new Choice { Title = "Sign out", Icon = "leave", Section = "Account", Run = () => Start(SignOutAsync) }
            });
            items.AddRange(commands.Select(item => new Choice
            {
                Title = item.Title, Detail = item.Detail, Hint = item.Hint, Section = item.Section,
                Run = () => { prompt.Text = item.Title + " "; prompt.CaretIndex = prompt.Text.Length; prompt.Focus(); popup.CloseInline(); }
            }));
            popup.OpenMenu(commandButton, PlacementMode.Top, items, true, 340);
        }

        private JToken CurrentModel() => models.FirstOrDefault(item => (string)item["value"] == (model ?? "default"))
            ?? models.FirstOrDefault(item => (string)item["resolvedModel"] == model);

        private string ModelName() => Regex.Replace((string)CurrentModel()?["displayName"] ?? model ?? "Default", @"\s*\(.*\)$", "");

        /// <summary>The short name of the model in use, such as "Opus 5.6", even when the choice is "default".</summary>
        private string ModelLabel()
        {
            string id = applied.Model ?? (string)CurrentModel()?["resolvedModel"];
            return (string)models.FirstOrDefault(item => (string)item["value"] != "default" && (string)item["resolvedModel"] == id)?["displayName"] ?? ModelName();
        }

        private void ShowModels()
        {
            var current = CurrentModel();
            if (models.Count == 0) Status("Claude Code is still starting. Try again in a moment.");
            else popup.OpenMenu(modelButton, PlacementMode.Top, models.Select(item => new Choice
            {
                Title = (string)item["displayName"], Detail = (string)item["description"], Checked = item == current,
                Section = (bool?)item["overflow"] == true ? "More models" : "Model",
                Run = () => Start(() => SetModelAsync((string)item["value"]))
            }).Concat(EffortChoices(true)), false, 320);
        }

        private async Task SetModelAsync(string value)
        {
            if (session != null) await session.RequestAsync("set_model", ("model", value));
            model = value == "default" ? null : value;
            applied = default;
            UpdateControls();
            await ReadAppliedAsync();
            prompt.Focus();
        }

        /// <summary>The levels that the model in use offers, from the lowest. None if it has no effort setting.</summary>
        private List<string> EffortLevels()
        {
            var current = CurrentModel();
            if (current?["supportedEffortLevels"] is JArray levels) return levels.Select(level => (string)level).ToList();
            return (bool?)current?["supportsEffort"] == true ? new List<string> { "low", "medium", "high" } : new List<string>();
        }

        private string CurrentEffort() => EffortLevels().Count == 0 ? null : applied.Effort ?? effort;

        private static string EffortName(string level)
        {
            if (string.IsNullOrEmpty(level)) return "Auto";
            return level == "xhigh" ? "Extra high" : char.ToUpperInvariant(level[0]) + level.Substring(1);
        }

        /// <summary>The model in use, with its effort and Ultracode behind it if there is room.</summary>
        private TextBlock ModelText(bool full)
        {
            var text = new TextBlock();
            Append(ModelLabel(), "Sb.Text");
            if (full && CurrentEffort() is string level) Append(" " + EffortName(level), "Sb.Muted");
            if (full && applied.Ultracode && applied.UltracodeAvailable) Append(" · Ultracode", "Sb.Ultracode");
            AutomationProperties.SetName(modelButton, "Model: " + string.Concat(text.Inlines.OfType<Run>().Select(run => run.Text)));
            return text;

            void Append(string part, string color)
            {
                var run = new Run(part);
                run.SetResourceReference(TextElement.ForegroundProperty, color);
                text.Inlines.Add(run);
            }
        }

        /// <summary>The effort slider and the Ultracode switch, for the models menu or, with icons, for the commands.</summary>
        private IEnumerable<Choice> EffortChoices(bool pinned)
        {
            var levels = EffortLevels();
            if (levels.Count == 0) yield break;
            yield return new Choice
            {
                Title = "Effort", Suffix = () => "(" + EffortName(CurrentEffort()) + ")", Tip = "Set how hard the model tries",
                Icon = pinned ? null : "effort", Section = "Model", Pinned = pinned, KeepsOpen = true,
                Control = () => new LevelSlider(levels, CurrentEffort, level => Start(() => SetEffortAsync(level))),
                // A click beside the slider goes one level up, and from the top back to the lowest.
                Run = () => Start(() => SetEffortAsync(levels[(levels.IndexOf(CurrentEffort()) + 1) % levels.Count]))
            };
            if (session == null || !applied.UltracodeAvailable) yield break;
            yield return new Choice
            {
                Title = "Ultracode", Tip = "Run dynamic workflows on every task (this session only)",
                Icon = pinned ? null : "ultracode", Section = "Model", Pinned = pinned, KeepsOpen = true,
                Control = () => new SwitchView(() => applied.Ultracode), Run = () => Start(() => SetUltracodeAsync(!applied.Ultracode))
            };
        }

        private async Task SetEffortAsync(string level)
        {
            if (level == CurrentEffort()) return;
            var settings = new JObject { ["effortLevel"] = level };
            if (applied.Ultracode) settings["ultracode"] = true;
            string previous = effort;
            effort = level;
            var next = applied;
            next.Effort = level;
            var current = session;
            if (!await ApplyAsync(next, settings, () => effort = previous) || current == null) return;
            // Saved for this model, so that later conversations start with it. The CLI leaves "max" out by itself.
            try { await current.RequestAsync("update_settings", ("source", "userSettings"), ("settings", new JObject { ["effortLevel"] = level })); }
            catch (InvalidOperationException error) { Status("The effort level applies to this conversation only. It could not be saved: " + error.Message, true); }
            await ReadAppliedAsync();
        }

        private async Task SetUltracodeAsync(bool on)
        {
            var next = applied;
            next.Ultracode = on;
            if (await ApplyAsync(next, new JObject { ["ultracode"] = on ? true : (bool?)null }, null)) await ReadAppliedAsync();
        }

        /// <summary>Shows new values at once, and then applies them to the session. Returns false if a later pick has replaced them.</summary>
        private async System.Threading.Tasks.Task<bool> ApplyAsync((string, string, bool, bool) next, JObject settings, Action undo)
        {
            var previous = applied;
            int change = ++effortChanges;
            applied = next;
            UpdateControls();
            try { if (session != null) await session.RequestAsync("apply_flag_settings", ("settings", settings)); }
            catch
            {
                if (change == effortChanges)
                {
                    applied = previous;
                    undo?.Invoke();
                    UpdateControls();
                }
                throw;
            }
            return change == effortChanges;
        }

        private IEnumerable<(string Id, string Name, string Short, string Icon, string Detail)> AvailableModes() =>
            Modes.Where(item => item.Id != "auto" || mode == "auto" || (bool?)CurrentModel()?["supportsAutoMode"] == true);

        private void ShowModes() => popup.OpenMenu(modeButton, PlacementMode.Top, AvailableModes().Select(item => new Choice
        {
            Title = item.Name, Detail = item.Detail, Icon = item.Icon, Checked = item.Id == mode, Run = () => Start(() => SetModeAsync(item.Id))
        }), false, 310);

        private async Task SetModeAsync(string next)
        {
            string previous = mode;
            mode = next;
            UpdateControls();
            prompt.Focus();
            if (session == null) return;
            try { await session.RequestAsync("set_permission_mode", ("mode", next)); }
            catch
            {
                if (mode == next) mode = previous;
                UpdateControls();
                throw;
            }
        }

        private void BrowseFile()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, InitialDirectory = workspace };
            if (dialog.ShowDialog() != true) return;
            foreach (var file in dialog.FileNames) AttachFile(file);
        }

        private void AttachFile(string path)
        {
            string type = Path.GetExtension(path).ToLowerInvariant();
            string media = type == ".png" ? "image/png" : type == ".jpg" || type == ".jpeg" ? "image/jpeg"
                : type == ".gif" ? "image/gif" : type == ".webp" ? "image/webp" : null;
            if (media == null) Insert(Workspace.Mention(workspace, path) + " ");
            else AttachImage(Path.GetFileName(path), media, File.ReadAllBytes(path));
        }

        private void AttachImage(string label, string media, byte[] bytes)
        {
            if (bytes.Length > 5 * 1024 * 1024) throw new InvalidOperationException("Images can be up to 5 MB.");
            Attach(label, "image", new JObject
            {
                ["type"] = "image",
                ["source"] = new JObject { ["type"] = "base64", ["media_type"] = media, ["data"] = Convert.ToBase64String(bytes) }
            });
        }

        private void AddErrors()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string errors = EditorContext.Diagnostics();
            attached.RemoveAll(item => item.Icon == "warning");
            Attach(Diff.Lines(errors).Length == 1 ? "1 error" : Diff.Lines(errors).Length + " errors", "warning",
                TextBlockOf("<ide_diagnostics>From the Visual Studio Error List:\n" + errors + "</ide_diagnostics>"));
        }

        private static JObject TextBlockOf(string text) => new JObject { ["type"] = "text", ["text"] = text };

        private void Attach(string label, string icon, JObject block)
        {
            attached.Add((label, icon, block));
            ShowChips();
            prompt.Focus();
        }

        private void ShowChips()
        {
            chips.Children.Clear();
            foreach (var item in attached.ToList())
            {
                var remove = Ui.IconButton("close", "Remove " + item.Label, () =>
                {
                    attached.Remove(item);
                    ShowChips();
                });
                remove.Width = remove.Height = 18;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(IconText(item.Icon, item.Label));
                row.Children.Add(remove);
                var chip = Ui.Box(row, "Sb.Hover");
                chip.Padding = new Thickness(7, 2, 2, 2);
                chip.Margin = new Thickness(0, 0, 5, 3);
                chips.Children.Add(chip);
            }
            UpdateControls();
        }

        private void SendOrStop()
        {
            if (busy && string.IsNullOrWhiteSpace(prompt.Text) && attached.Count == 0) Stop();
            else Send();
        }

        private void Send()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (workspace == null || !trusted) return;
            popup.Close();
            string text = prompt.Text.Trim();
            if (text.Length == 0 && attached.Count == 0) return;
            if (RunLocal(text))
            {
                prompt.Clear();
                return;
            }
            Post(text, attached, includeEditor);
            attached.Clear();
            ShowChips();
            prompt.Clear();
        }

        private void Post(string text, List<(string Label, string Icon, JObject Block)> items, bool withEditor)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Status("");
            EditorContext.SaveDocuments(workspace);
            var content = new JArray();
            var labels = items.Select(item => item.Label).ToList();
            // A slash command must be the first thing in the message, so it goes without the editor context.
            bool command = text.StartsWith("/", StringComparison.Ordinal);
            if (!command && withEditor && editor != null)
            {
                content.Add(TextBlockOf(EditorText(editor)));
                labels.Insert(0, Path.GetFileName(editor.Path) + (editor.HasSelection ? $" L{editor.StartLine}–{editor.EndLine}" : ""));
            }
            if (!command) foreach (var item in items) content.Add(item.Block);
            if (text.Length > 0) content.Add(TextBlockOf(text));
            if (command) foreach (var item in items) content.Add(item.Block);
            EnsureSession().SendUser(content);

            if (chatId == null && messages.Children.Count == 0 && text.Length > 0) SetTitle(Transcript.Shorten(text));
            Add(new UserMessageView(text, labels));
            suggestion = null;
            working.Text = "Thinking…";
            SetBusy(true);
            scroll.ScrollToEnd();
        }

        private static string EditorText(EditorState state) => !state.HasSelection
            ? $"<ide_opened_file>The user opened the file {state.Path} in the IDE. This may or may not be related to the current task.</ide_opened_file>"
            : state.Selection.Length > 60000
                ? $"<ide_selection>The user selected the lines {state.StartLine} to {state.EndLine} from {state.Path}. This may or may not be related to the current task.</ide_selection>"
                : $"<ide_selection>The user selected the lines {state.StartLine} to {state.EndLine} from {state.Path}:\n{state.Selection}\n\nThis may or may not be related to the current task.</ide_selection>";

        private void Stop()
        {
            var current = session;
            if (current == null) return;
            working.Text = "Stopping…";
            Start(() => current.RequestAsync("interrupt"));
        }

        private void SetBusy(bool value)
        {
            busy = value;
            working.Show(value);
            UpdateControls();
        }

        // ---- Conversation ----

        private void Add(UIElement view)
        {
            bool atEnd = scroll.VerticalOffset >= scroll.ScrollableHeight - 40;
            if (view is TimelineItem item && messages.Children.Count > 0 && messages.Children[messages.Children.Count - 1] is TimelineItem previous)
                item.ConnectTo(previous);
            messages.Children.Add(view);
            empty.Visibility = Visibility.Collapsed;
            if (atEnd) scroll.ScrollToEnd();
        }

        private void KeepAtEnd()
        {
            if (scroll.VerticalOffset >= scroll.ScrollableHeight - 40) scroll.ScrollToEnd();
        }

        internal void Handle(JObject message)
        {
            switch ((string)message["type"])
            {
                case "system": OnSystem(message); break;
                case "stream_event": OnStream(message); break;
                case "assistant":
                case "user": Render(message, false); break;
                case "result": OnResult(message); break;
                case "control_request": OnRequest((string)message["request_id"], message["request"] as JObject); break;
                case "prompt_suggestion":
                    suggestion = ((string)message["suggestion"])?.Trim();
                    if (suggestion?.Length == 0) suggestion = null;
                    ShowPlaceholder();
                    break;
                case "control_cancel_request": RemoveCard((string)message["request_id"]); break;
            }
        }

        private void OnSystem(JObject message)
        {
            if (agents.OnSystem(message, DateTime.UtcNow))
            {
                ShowAgents();
                return;
            }
            switch ((string)message["subtype"])
            {
                case "init":
                    chatId = (string)message["session_id"] ?? chatId;
                    SyncMode(message);
                    break;
                case "status":
                    SyncMode(message);
                    string state = (string)message["status"];
                    if (state == null) break;
                    working.Text = state == "compacting" ? "Compacting the conversation…" : "Thinking…";
                    SetBusy(true);
                    break;
                case "compact_boundary": Render(message, false); break;
            }
        }

        private void SyncMode(JObject message)
        {
            if (!(message["permissionMode"] is JToken current) || (string)current == null || (string)current == mode) return;
            mode = (string)current;
            UpdateControls();
        }

        private void OnStream(JObject message)
        {
            // Text of subagents does not belong in the main conversation.
            if ((string)message["parent_tool_use_id"] != null) return;
            var part = message["event"];
            if ((string)part?["type"] == "content_block_start")
            {
                var block = part["content_block"];
                string type = (string)block?["type"];
                working.Text = type == "tool_use" ? ToolInfo.Name((string)block["name"]) + "…" : type == "text" ? "Writing…" : "Thinking…";
                return;
            }
            if ((string)part?["type"] != "content_block_delta") return;
            string text = (string)part["delta"]?["text"], thinking = (string)part["delta"]?["thinking"];
            if (!string.IsNullOrEmpty(text))
            {
                liveText.Append(text);
                // Redraw less often as the reply grows, so long replies stay smooth.
                if (liveView != null && drawn.ElapsedMilliseconds < Math.Min(60 + liveText.Length / 50, 500)) return;
                if (liveView == null) Add(liveView = new AssistantTextView());
                liveView.Update(liveText.ToString());
            }
            else if (!string.IsNullOrEmpty(thinking))
            {
                liveThinking.Append(thinking);
                if (liveThought != null && drawn.ElapsedMilliseconds < 200) return;
                if (liveThought == null) Add(liveThought = new ThinkingView());
                liveThought.Update(liveThinking.ToString());
            }
            else return;
            drawn.Restart();
            KeepAtEnd();
        }

        private void EndLive()
        {
            if (liveView != null && liveText.Length > 0) liveView.Update(liveText.ToString());
            liveThought?.Finish(0);
            liveView = null;
            liveThought = null;
            liveText.Clear();
            liveThinking.Clear();
        }

        /// <summary>Shows a user or assistant message, either as it arrives or from a saved transcript.</summary>
        private void Render(JObject message, bool saved)
        {
            string type = (string)message["type"];
            if (type == "system")
            {
                Add(new NoticeView("Conversation compacted"));
                return;
            }
            var content = message["message"]?["content"];
            if ((string)message["parent_tool_use_id"] is string parent)
            {
                if (agents.OnMessage(message))
                {
                    ShowAgents();
                    return;
                }
                // An older Claude Code does not report its agents, only what they do.
                if (type != "assistant" || !tools.TryGetValue(parent, out var agent) || !(content is JArray steps)) return;
                foreach (var step in steps.Where(block => (string)block["type"] == "tool_use")) agent.AddStep(ToolInfo.Name((string)step["name"]));
                return;
            }
            if (type == "assistant")
            {
                NoteCache(message);
                RenderAssistant(message, content as JArray ?? new JArray());
            }
            else RenderUser(message, content, saved);
            KeepAtEnd();
        }

        private void RenderAssistant(JObject message, JArray content)
        {
            foreach (var block in content)
            {
                switch ((string)block["type"])
                {
                    case "text":
                        string text = (string)block["text"] ?? "";
                        if (text.Trim().Length == 0) break;
                        lastText = text;
                        if ((string)message["error"] == "authentication_failed")
                        {
                            Add(new NoticeView(text, true, "Sign in to Claude Code", SignIn));
                            break;
                        }
                        var view = liveView;
                        liveView = null;
                        liveText.Clear();
                        if (view == null) Add(view = new AssistantTextView());
                        view.Update(text);
                        lastReply = (view, (string)message["uuid"], text, Time(message));
                        if (lastReply.Id != null) replies[lastReply.Id] = view;
                        break;
                    case "thinking":
                        string thinking = (string)block["thinking"] ?? "";
                        var thought = liveThought;
                        liveThought = null;
                        liveThinking.Clear();
                        if (thinking.Length == 0) break;
                        if (thought == null) Add(thought = new ThinkingView());
                        thought.Update(thinking);
                        thought.Finish((int?)message["thinking_duration_ms"] ?? (int?)message["thinkingDurationMs"] ?? 0);
                        break;
                    case "tool_use":
                        string id = (string)block["id"];
                        if (tools.ContainsKey(id)) break;
                        var input = block["input"] as JObject ?? new JObject();
                        var tool = new ToolView((string)block["name"], input, workspace);
                        if ((string)block["name"] == "ExitPlanMode") tool.ShowPlan((string)input["plan"]);
                        tools[id] = tool;
                        if (ToolInfo.IsAgent(tool.Tool)) agentViews[id] = tool;
                        Add(tool);
                        tool.Tag = Time(message);
                        break;
                }
            }
        }

        private void RenderUser(JObject message, JToken content, bool saved)
        {
            var results = (content as JArray ?? new JArray()).Where(block => (string)block["type"] == "tool_result").ToList();
            foreach (var result in results)
            {
                string id = (string)result["tool_use_id"] ?? "";
                if (!tools.TryGetValue(id, out var tool)) continue;
                bool failed = (bool?)result["is_error"] == true;
                var data = message["tool_use_result"] ?? message["toolUseResult"];
                if (ToolInfo.IsAgent(tool.Tool) && agents.OnResult(id, tool.Input, data as JObject, failed, ToolView.Plain(result["content"]),
                    ((DateTime)tool.Tag).ToUniversalTime(), Time(message).ToUniversalTime()) != null)
                {
                    tools.Remove(id);
                    ShowAgents();
                    continue;
                }
                tool.Finish(result["content"], failed, data);
                if (!failed && ToolInfo.IsEdit(tool.Tool)) NoteChange(tool, data as JObject);
                tools.Remove(id);
            }
            if (results.Count > 0) return;
            string text = Transcript.UserText(content);
            if (agents.OnNotice(text, Time(message).ToUniversalTime())) ShowAgents();
            else if (text.StartsWith("[Request interrupted", StringComparison.Ordinal)) Add(new NoticeView("Interrupted"));
            else if (text.StartsWith("<", StringComparison.Ordinal))
            {
                // Output of a command that the CLI ran itself. Model changes are already visible in the panel.
                var output = Regex.Match(text, @"^<local-command-std(?:out|err)>(.*)</local-command-std(?:out|err)>$", RegexOptions.Singleline);
                string value = Regex.Replace(output.Groups[1].Value, @"\x1B\[[0-9;]*m", "").Trim();
                if (value.Length > 0 && !value.StartsWith("Set model to", StringComparison.Ordinal)) Add(new NoticeView(value));
            }
            else if (saved && !text.StartsWith("/model", StringComparison.Ordinal))
            {
                int images = (content as JArray)?.Count(block => (string)block["type"] == "image") ?? 0;
                if (text.Length == 0 && images == 0) return;
                EndReply();
                Add(new UserMessageView(text, images == 0 ? new string[0] : new[] { images == 1 ? "1 image" : images + " images" }));
            }
        }

        private void OnResult(JObject message)
        {
            EndLive();
            foreach (var tool in tools)
            {
                tool.Value.Abandon();
                agents.Abandon(tool.Key, DateTime.UtcNow);
            }
            tools.Clear();
            // Agents in the background go on, and still need their answers.
            cards.RemoveAll(item => agents.Find(item.Agent)?.IsWorking != true);
            ShowCard();
            ShowAgents();
            chatId = (string)message["session_id"] ?? chatId;
            EndReply();
            SetBusy(false);
            bool stopped = ((string)message["terminal_reason"] ?? "").StartsWith("aborted", StringComparison.Ordinal);
            if ((bool?)message["is_error"] == true && !stopped)
            {
                string reason = (string)message["result"];
                if (string.IsNullOrWhiteSpace(reason) && message["errors"] is JArray errors) reason = string.Join("\n", errors.Select(item => item.ToString()));
                if (string.IsNullOrWhiteSpace(reason)) reason = "Claude Code stopped: " + (string)message["subtype"];
                if (reason != lastText) Add(new NoticeView(reason, true));
            }
            files = null;
            KeepAtEnd();
            Start(AfterTurnAsync);
        }

        // ---- Agents ----

        /// <summary>Brings everything that shows agents up to date: their lines in the conversation, the button and the map.</summary>
        private void ShowAgents()
        {
            if (cards.RemoveAll(item => agents.Find(item.Agent)?.IsWorking == false) > 0) ShowCard();
            foreach (var agent in agents.Agents)
                if (agent.CallId != null && agentViews.TryGetValue(agent.CallId, out var view))
                    view.ShowAgent(agent, StatusDot.Of(agent, IsWaiting(agent)), AgentText(agent),
                        () => Guard(() => ShowAgentMap(agent)), () => Start(() => MoveToBackgroundAsync(agent)));
            agentClock.IsEnabled = !disposed && (agents.Working > 0 || agents.Tasks.Count > 0);
            (cover.Content as AgentMap)?.Refresh();
            ShowAgentsButton(roomForAgents);
            KeepAtEnd();
        }

        private bool IsWaiting(AgentTask agent) => cards.Any(item => item.Agent == agent.Id);

        private string AgentText(AgentTask agent)
        {
            string asks = cards.Count > 0 && cards[0].Agent == agent.Id ? "see the request below" : "its request is queued";
            string text = IsWaiting(agent) ? "Waiting for your permission: " + asks
                : agent.IsWorking ? (agent.Background == true ? "Working in the background" : "Working") + (agent.Activity == null ? "" : ": " + agent.Activity)
                : agent.State == AgentState.Failed && agent.Error != null ? "Failed: " + Transcript.Shorten(agent.Error) : agent.Word(false);
            var started = agents.Agents.Where(other => IsBelow(other, agent)).ToList();
            return text + (started.Any(IsWaiting) ? " · an agent it started is waiting for your permission"
                : !agent.IsWorking && started.Any(other => other.IsWorking) ? " · an agent it started is still working" : "");
        }

        private static bool IsBelow(AgentTask agent, AgentTask other)
        {
            for (var parent = agent.Parent; parent != null && parent != agent; parent = parent.Parent)
                if (parent == other) return true;
            return false;
        }

        /// <summary>The button that counts the working agents, or else the background tasks. Hidden until there are any.</summary>
        private void ShowAgentsButton(bool full)
        {
            int working = agents.Working, tasks = agents.Tasks.Count;
            int failed = agents.Agents.Count(agent => agent.State == AgentState.Failed && !agent.FailureSeen);
            string state = agents.Agents.Any(IsWaiting) ? "waiting" : working > 0 ? "running" : failed > 0 ? "failed" : tasks > 0 ? "running" : "idle";
            string label = working > 0 ? AgentTasks.Count(working, "agent") : failed > 0 ? AgentTasks.Count(failed, "agent") + " failed"
                : tasks > 0 ? AgentTasks.Count(tasks, "task") : "Agents";
            string tip = (state == "waiting" ? "An agent is waiting for your permission" : working > 0 ? "Agents are working"
                : failed > 0 ? "An agent failed" : tasks > 0 ? "Background tasks are running" : "No agents are working") + " · Click to open the agent map";
            agentsButton.Visibility = agents.Agents.Count + tasks == 0 ? Visibility.Collapsed : Visibility.Visible;
            string shown = state + label + full;
            if (shownAgents == shown) return;
            shownAgents = shown;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var dot = new StatusDot(6) { Margin = new Thickness(full ? 0 : 3, 1, full ? 5 : 0, 0) };
            dot.Show(state);
            if (!full) row.Children.Add(Icons.Create("agents"));
            row.Children.Add(dot);
            if (full) row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            agentsButton.Content = row;
            agentsButton.ToolTip = tip;
            AutomationProperties.SetName(agentsButton, label + " · " + tip);
        }

        private bool roomForAgents;
        private string shownAgents;

        private void ShowAgentMap(AgentTask agent = null)
        {
            if (workspace == null || !trusted) return;
            string folder = workspace;
            popup.Close();
            ShowCover(new AgentMap(new AgentMapSource
            {
                Tasks = agents, Folder = folder, Close = CloseCover,
                Main = () => (title.Text.Length > 0 ? title.Text : "This session", "Main agent · " + ModelLabel() +
                    (contextTokens > 0 ? $" · {AgentTasks.Short(contextTokens)} tokens in context" : ""), busy),
                Waiting = () => cards.Select(item => item.Agent).ToList(),
                Stop = id => AskAsync("stop_task", ("task_id", id)),
                ReadOutput = async id => (string)(await AskAsync("get_task_output", ("task_id", id)))["output"],
                ReadTranscript = item =>
                {
                    string chat = chatId;
                    return Task.Run(() => Transcript.LoadAgent(folder, chat, item.Id));
                }
            }, agent));
            // Opening the map counts as having seen a failure.
            ShowAgentsButton(roomForAgents);

            System.Threading.Tasks.Task<JObject> AskAsync(string request, params (string, JToken)[] values) =>
                ClaudeSession.WithinAsync((session ?? throw new InvalidOperationException("Claude Code has stopped.")).RequestAsync(request, values), 15);
        }

        private async Task MoveToBackgroundAsync(AgentTask agent)
        {
            if (session == null) return;
            JObject answer = null;
            try { answer = await session.RequestAsync("background_tasks", ("tool_use_id", agent.CallId)); }
            catch (InvalidOperationException) { }
            if (answer == null || (bool?)answer["backgrounded"] == false)
                Status("Couldn’t move this to the background. It may have just finished or already be running in the background.", true);
        }

        private async Task AfterTurnAsync()
        {
            var current = session;
            string folder = workspace, id = chatId;
            if (current == null || id == null) return;
            string name = await Task.Run(() => Transcript.Title(folder, id));
            if (name != null && id == chatId) SetTitle(name);
            JObject context;
            // Only an indicator: leave it out if this CLI cannot tell.
            try { context = await current.RequestAsync("get_context_usage"); }
            catch (InvalidOperationException) { return; }
            if (current != session || !((double?)context["percentage"] is double percent)) return;
            contextTokens = (long?)context["totalTokens"] ?? 0;
            ShowContext(percent, $"{Math.Round(percent)}% of the context window used ({(long?)context["totalTokens"]:N0} of {(long?)context["maxTokens"]:N0} tokens)");
        }

        // ---- Around the conversation ----

        private static DateTime Time(JObject message) =>
            message["timestamp"] is JToken stamp && DateTime.TryParse(stamp.Type == JTokenType.Date ? ((DateTime)stamp).ToString("o") : (string)stamp,
                CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var time)
                ? time.ToLocalTime() : DateTime.Now;

        /// <summary>Puts the footer under the last text of the turn that just ended.</summary>
        private void EndReply()
        {
            var (view, id, text, time) = lastReply;
            lastReply = default;
            int at = view == null ? -1 : messages.Children.IndexOf(view);
            if (at < 0) return;
            newestFooter?.Retire();
            ReplyFooter footer = null;
            footer = new ReplyFooter(text, time, () => Guard(() =>
            {
                if (chatId == null || id == null) return;
                Bookmarks.Toggle(chatId, id, text);
                footer.ShowBookmarked(Bookmarks.Of(chatId).Any(item => item.Id == id));
                ShowBookmarkState();
            }));
            footer.ShowBookmarked(id != null && Bookmarks.Of(chatId).Any(item => item.Id == id));
            newestFooter = footer;
            messages.Children.Insert(at + 1, footer);
        }

        private void ShowBookmarkState() => bookmarksButton.Content = Icons.Create(Bookmarks.Of(chatId).Count > 0 ? "bookmarked" : "bookmark");

        private void ShowBookmarks()
        {
            var saved = Bookmarks.Of(chatId);
            if (saved.Count == 0)
            {
                Status("No bookmarks yet. Use the bookmark button under a reply to keep it here.");
                return;
            }
            popup.OpenMenu(bookmarksButton, PlacementMode.Left, saved.Select(item => new Choice
            {
                Title = item.Text, Icon = "bookmark", Section = "Bookmarks", Run = () =>
                {
                    if (replies.TryGetValue(item.Id, out var view)) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + Top(view) - pinned.ActualHeight);
                    else Status("That reply is too far back to be shown here.");
                }
            }), false, 320);
        }

        private void NoteChange(ToolView tool, JObject result)
        {
            changes.Record(tool.Tool, tool.Input, result);
            Diff.ShowCounts(changeCounts, changes.Added, changes.Removed);
            changesButton.Visibility = Visibility.Visible;
        }

        private void ShowChanges() => popup.OpenMenu(changesButton, PlacementMode.Bottom, changes.Files.Select(file => new Choice
        {
            Title = Workspace.Relative(workspace, file.Path), Icon = "diff", Hint = Diff.CountsText(file.Added, file.Removed),
            Section = "Changed in this conversation", Run = () => Guard(() => Review(file))
        }), false, 340);

        private void Review(SessionChanges.FileChange file)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (file.Original != null && File.Exists(file.Path))
                EditorContext.Compare(file.Path, file.Original, File.ReadAllText(file.Path), "Before this conversation", "Now");
            else OpenFile(file.Path, 0);
        }

        private void ShowContext(double? percent, string tip = "How full the context window is. Known after the first reply.")
        {
            ring.Show(percent ?? 0);
            if (percent == null) contextTokens = 0;
            ringButton.ToolTip = tip;
            AutomationProperties.SetName(ringButton, tip);
        }

        private void ShowContextMenu() => popup.OpenMenu(ringButton, PlacementMode.Top, new[]
        {
            new Choice { Title = "Compact the conversation", Detail = "Frees space by summarizing it so far", Section = (string)ringButton.ToolTip, Run = () => Guard(() => SendCommand("/compact")) },
            new Choice { Title = "Show what uses the space", Section = (string)ringButton.ToolTip, Run = () => Guard(() => SendCommand("/context")) }
        }, false, 320);

        private void SendCommand(string command)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (busy || messages.Children.Count == 0)
            {
                Status(busy ? "Wait until Claude is done." : "There is no conversation yet.");
                return;
            }
            string draft = prompt.Text;
            prompt.Text = command;
            Send();
            prompt.Text = draft;
        }

        /// <summary>Notes until when the prompt cache makes the next message faster and cheaper.</summary>
        private void NoteCache(JObject message)
        {
            var usage = message["message"]?["usage"];
            if (usage == null) return;
            var written = usage["cache_creation"];
            if ((long?)written?["ephemeral_1h_input_tokens"] > 0) cacheLife = TimeSpan.FromHours(1);
            else if ((long?)written?["ephemeral_5m_input_tokens"] > 0) cacheLife = TimeSpan.FromMinutes(5);
            else if (!((long?)usage["cache_read_input_tokens"] > 0)) return;
            if (cacheLife == TimeSpan.Zero) return;
            cacheUntil = Time(message) + cacheLife;
            ShowCacheTime();
        }

        private void ShowCacheTime()
        {
            clock.Visibility = cacheUntil == default ? Visibility.Collapsed : Visibility.Visible;
            if (cacheUntil == default) return;
            int minutes = (int)Math.Ceiling((cacheUntil - DateTime.Now).TotalMinutes);
            string tip = minutes > 0
                ? $"The prompt cache expires in about {minutes} min. After that, your next message can be slower and cost more."
                : "The prompt cache has likely expired. Your next message can be slower and cost more.";
            if ((string)clock.ToolTip == tip) return;
            clock.ToolTip = tip;
            clock.Opacity = minutes > 0 ? 1 : 0.45;
            AutomationProperties.SetName(clock, tip);
        }

        // ---- Decisions ----

        private void OnRequest(string id, JObject request)
        {
            var current = session;
            if (id == null) return;
            if ((string)request?["subtype"] != "can_use_tool" || !(request["input"] is JObject input))
            {
                current?.Refuse(id, "eXclaude code does not support this request.");
                return;
            }
            void Respond(JObject response)
            {
                current?.Respond(id, response);
                RemoveCard(id);
                prompt.Focus();
            }
            string name = (string)request["tool_name"];
            RequestCard card;
            if (name == "AskUserQuestion") card = new QuestionCard(input, Respond);
            else if (name == "ExitPlanMode")
            {
                if (tools.TryGetValue((string)request["tool_use_id"] ?? "", out var view)) view.ShowPlan((string)input["plan"]);
                card = new PlanCard(input, Respond);
            }
            else card = new PermissionCard(request, workspace, Respond, (tool, proposed) => Guard(() => Compare(tool, proposed)));
            string agent = (string)request["agent_id"];
            if (agent != null) card.ShowAgent(agents.Find(agent)?.Description);
            cards.Add((id, card, agent));
            ShowCard();
            ShowAgents();
        }

        /// <summary>Shows the oldest open request. The rest wait their turn.</summary>
        private void ShowCard()
        {
            var card = cards.Count > 0 ? cards[0].Card : null;
            if (cardHost.Content == card) return;
            CloseDiff();
            bool focused = IsKeyboardFocusWithin;
            popup.Close();
            cardHost.Content = card;
            cardHost.Visibility = card == null ? Visibility.Collapsed : Visibility.Visible;
            composer.Visibility = card == null ? Visibility.Visible : Visibility.Collapsed;
            working.Text = card == null ? "Thinking…" : "Waiting for your answer";
            if (card != null && focused) _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => card.Focus()));
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(scroll.ScrollToEnd));
        }

        private void RemoveCard(string id)
        {
            cards.RemoveAll(item => item.Id == id);
            ShowCard();
            ShowAgents();
        }

        private void ClearCards()
        {
            cards.Clear();
            ShowCard();
        }

        private void Compare(string tool, JObject input)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            CloseDiff();
            if (!ToolInfo.Propose(tool, input, out string before, out string after))
                throw new InvalidOperationException("The file has changed, so this edit cannot be shown.");
            closeDiff = EditorContext.Compare(ToolInfo.FilePath(input), before, after);
        }

        private void CloseDiff()
        {
            var close = closeDiff;
            closeDiff = null;
            close?.Invoke();
        }

        private void OpenFile(string path, int line)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (workspace == null) return;
            string full = Path.GetFullPath(Path.Combine(workspace, path));
            if (!File.Exists(full)) throw new FileNotFoundException("File not found: " + path);
            EditorContext.Open(full, line);
        }
    }
}
