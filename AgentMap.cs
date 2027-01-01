using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Newtonsoft.Json.Linq;

namespace StudioBridge
{
    /// <summary>A small dot that tells by its color how an agent is doing.</summary>
    internal sealed class StatusDot : Grid
    {
        private readonly Ellipse dot = new Ellipse();

        internal StatusDot(double size = 8)
        {
            Width = Height = size;
            VerticalAlignment = VerticalAlignment.Center;
            Children.Add(dot);
            Show("idle");
        }

        internal void Show(string state)
        {
            dot.SetResourceReference(Shape.FillProperty, Color(state));
            dot.Opacity = state == "idle" ? 0.4 : 1;
        }

        internal static string Color(string state) => state == "running" ? "Sb.Good" : state == "waiting" ? "Sb.Plan" : state == "failed" ? "Sb.Error" : "Sb.Muted";

        internal static string Of(AgentTask agent, bool waiting) => agent.IsWorking ? waiting ? "waiting" : "running"
            : agent.State != AgentState.Finished ? "failed" : agent.Parked ? "running" : "idle";
    }

    /// <summary>The line below an agent's tool call: how it is doing, now or in the end. A click opens its details.</summary>
    internal sealed class AgentLine : DockPanel
    {
        private readonly StatusDot dot = new StatusDot(6);
        private readonly TextBlock text = Ui.Label("", 12, "Sb.Muted");
        private readonly TextBlock numbers = Ui.Label("", 12, "Sb.Muted");
        private readonly Button details;
        private readonly Button move;

        internal AgentLine(Action open, Action moveToBackground)
        {
            Margin = new Thickness(-5, 1, 0, 0);
            text.TextWrapping = numbers.TextWrapping = TextWrapping.NoWrap;
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            dot.Margin = new Thickness(0, 1, 6, 0);
            numbers.Margin = new Thickness(10, 0, 0, 0);
            var row = new DockPanel();
            SetDock(dot, Dock.Left);
            SetDock(numbers, Dock.Right);
            row.Children.Add(dot);
            row.Children.Add(numbers);
            row.Children.Add(text);
            details = Ui.TextButton("", open, "Sb.Small");
            details.Content = row;
            details.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            details.Padding = new Thickness(5, 1, 5, 2);
            move = Ui.TextButton("Run in background", moveToBackground, "Sb.Small");
            SetDock(move, Dock.Right);
            Children.Add(move);
            Children.Add(details);
        }

        internal void Show(AgentTask agent, string state, string about)
        {
            dot.Show(state);
            text.Text = about;
            text.SetResourceReference(TextBlock.ForegroundProperty, state == "failed" ? "Sb.Error" : "Sb.Muted");
            numbers.Text = agent.Numbers(DateTime.UtcNow);
            details.ToolTip = about + "\nClick for details";
            AutomationProperties.SetName(details, agent.Description + ": " + about);
            move.Visibility = agent.IsWorking && agent.Background == false && agent.Parent == null ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>What the agent map shows and can do. The panel provides it.</summary>
    internal sealed class AgentMapSource
    {
        internal AgentTasks Tasks { get; set; }
        internal Func<(string Title, string About, bool Busy)> Main { get; set; }
        /// <summary>The agents whose permission requests are open. The panel shows the first one.</summary>
        internal Func<IReadOnlyList<string>> Waiting { get; set; }
        internal Func<string, Task> Stop { get; set; }
        internal Func<string, Task<string>> ReadOutput { get; set; }
        internal Func<AgentTask, Task<List<JObject>>> ReadTranscript { get; set; }
        internal string Folder { get; set; }
        internal Action Close { get; set; }
    }

    /// <summary>The "Agent map" dialog: every agent of the conversation below the one that started it, and the details of each.</summary>
    internal sealed class AgentMap : Grid
    {
        private readonly AgentMapSource source;
        private readonly Button back;
        private readonly StatusDot dot = new StatusDot();
        private readonly TextBlock title = Ui.Label("", 14);
        private readonly ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        private readonly Border card;
        // Agents keep their places while the map is open.
        private readonly List<string> order;
        private Action goBack;
        private Action update;
        private string shape;

        internal AgentMap(AgentMapSource source, AgentTask open)
        {
            this.source = source;
            order = source.Tasks.Agents.OrderBy(agent => agent.IsWorking ? 0 : agent.State == AgentState.Failed ? 1 : 2).Select(agent => agent.Id).ToList();
            var shade = new Border { Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)) };
            shade.MouseLeftButtonDown += (s, e) => source.Close();
            Children.Add(shade);

            title.FontWeight = FontWeights.SemiBold;
            title.VerticalAlignment = VerticalAlignment.Center;
            title.TextWrapping = TextWrapping.NoWrap;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            dot.Margin = new Thickness(0, 1, 8, 0);
            back = Ui.IconButton("back", "Back");
            back.Margin = new Thickness(-8, 0, 4, 0);
            var top = new DockPanel { Margin = new Thickness(16, 10, 8, 8) };
            var exit = Ui.IconButton("close", "Close", source.Close);
            DockPanel.SetDock(exit, Dock.Right);
            DockPanel.SetDock(back, Dock.Left);
            DockPanel.SetDock(dot, Dock.Left);
            top.Children.Add(exit);
            top.Children.Add(back);
            top.Children.Add(dot);
            top.Children.Add(title);
            var content = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            content.Children.Add(top);
            content.Children.Add(scroll);
            card = Ui.Box(content, "Sb.Menu");
            card.CornerRadius = new CornerRadius(8);
            card.Margin = new Thickness(16);
            card.VerticalAlignment = VerticalAlignment.Center;
            card.Focusable = true;
            card.FocusVisualStyle = null;
            AutomationProperties.SetName(card, "Agent map");
            Children.Add(card);
            card.Loaded += (s, e) => card.Focus();
            KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
            back.Click += (s, e) => goBack?.Invoke();
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                e.Handled = true;
                if (goBack == null) source.Close();
                else goBack();
            };
            if (open == null) ShowMap();
            else ShowAgent(open);
        }

        /// <summary>Brings what is shown up to date, in place, so that nothing loses the focus or jumps.</summary>
        internal void Refresh()
        {
            foreach (var agent in source.Tasks.Agents) agent.FailureSeen = true;
            update?.Invoke();
        }

        private bool IsWaiting(AgentTask agent) => source.Waiting().Contains(agent.Id);

        private StackPanel Page(string heading, double width, Action goBack)
        {
            this.goBack = goBack;
            back.Visibility = goBack == null ? Visibility.Collapsed : Visibility.Visible;
            title.Text = heading;
            title.ToolTip = goBack == null ? null : heading;
            dot.Visibility = goBack == null ? Visibility.Collapsed : Visibility.Visible;
            card.MaxWidth = width;
            var page = new StackPanel { Margin = new Thickness(16, 0, 16, 16) };
            scroll.Content = page;
            scroll.ScrollToTop();
            if (card.IsLoaded) card.Focus();
            return page;
        }

        // ---- The map ----

        private void ShowMap()
        {
            var page = Page("Agent map", 480, null);
            shape = null;
            var rows = new List<Action>();
            update = () =>
            {
                var tasks = source.Tasks;
                foreach (var agent in tasks.Agents) if (!order.Contains(agent.Id)) order.Add(agent.Id);
                string now = string.Join("|", tasks.Agents.Select(agent => agent.Id + "<" + agent.Parent?.Id)) + "#" + string.Join("|", tasks.Tasks.Select(task => task.Id));
                if (now != shape)
                {
                    shape = now;
                    page.Children.Clear();
                    rows.Clear();
                    BuildMap(page, rows);
                }
                foreach (var row in rows) row();
            };
            Refresh();
        }

        private void BuildMap(StackPanel page, List<Action> rows)
        {
            var tasks = source.Tasks;
            string about = tasks.Agents.Count > 0 ? AgentTasks.Count(tasks.Agents.Count, "agent") + " · click an agent for details"
                : tasks.Tasks.Count == 0 ? "Agents and tasks show here while they run." : null;
            if (about != null)
            {
                var line = Ui.Label(about, 12, "Sb.Muted");
                line.Margin = new Thickness(0, 0, 0, 10);
                page.Children.Add(line);
            }
            page.Children.Add(Row(null, rows, row =>
            {
                var (name, detail, busy) = source.Main();
                row.Show(name, detail, busy ? "running" : "idle");
            }, true));
            AddChildren(page, null, rows);

            if (tasks.Tasks.Count == 0) return;
            var heading = Ui.Label(AgentTasks.Count(tasks.Tasks.Count, "background task"), 12, "Sb.Muted");
            heading.Margin = new Thickness(0, 14, 0, 6);
            page.Children.Add(heading);
            foreach (var task in tasks.Tasks)
                page.Children.Add(Row(() => ShowTask(task), rows,
                    row => row.Show(task.Description ?? task.TypeName, task.TypeName + " · " + Elapsed(task), "running"), false));
        }

        private static string Elapsed(BackgroundTask task) => AgentTasks.Clock((long)(DateTime.UtcNow - task.Started).TotalMilliseconds);

        /// <summary>Adds the agents that this one started, each joined to it by a line.</summary>
        private void AddChildren(StackPanel panel, AgentTask parent, List<Action> rows)
        {
            var children = source.Tasks.Agents.Where(agent => agent.Parent == parent).OrderBy(agent => order.IndexOf(agent.Id)).ToList();
            for (int i = 0; i < children.Count; i++)
            {
                var agent = children[i];
                var branch = new Grid();
                branch.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
                branch.ColumnDefinitions.Add(new ColumnDefinition());
                var down = Line(1, double.NaN);
                down.Margin = new Thickness(12, 0, 0, 0);
                if (i == children.Count - 1)
                {
                    down.VerticalAlignment = VerticalAlignment.Top;
                    down.Height = RowMiddle;
                }
                var across = Line(14, 1);
                across.Margin = new Thickness(12, RowMiddle, 0, 0);
                across.VerticalAlignment = VerticalAlignment.Top;
                branch.Children.Add(down);
                branch.Children.Add(across);
                var content = new StackPanel { Margin = new Thickness(0, RowGap, 0, 0) };
                SetColumn(content, 1);
                content.Children.Add(Row(() => ShowAgent(agent), rows, row =>
                {
                    bool waiting = IsWaiting(agent);
                    string numbers = agent.Numbers(DateTime.UtcNow);
                    row.Show(agent.Description, agent.Word(waiting) + (numbers.Length > 0 ? " · " + numbers : ""), StatusDot.Of(agent, waiting));
                }, false));
                AddChildren(content, agent, rows);
                branch.Children.Add(content);
                panel.Children.Add(branch);
            }
        }

        private const double RowHeight = 46, RowGap = 8, RowMiddle = RowGap + RowHeight / 2;

        private static Rectangle Line(double width, double height)
        {
            var line = new Rectangle { Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Left };
            line.SetResourceReference(Shape.FillProperty, "Sb.Track");
            return line;
        }

        private static Button Row(Action open, List<Action> rows, Action<MapRow> show, bool strong)
        {
            var content = new MapRow(strong);
            var button = new Button
            {
                Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch, Height = RowHeight,
                Margin = new Thickness(0, 0, 0, 0), Padding = new Thickness(10, 0, 10, 0)
            };
            if (open == null) button.IsHitTestVisible = button.Focusable = false;
            else button.Click += (s, e) => open();
            rows.Add(() =>
            {
                show(content);
                button.ToolTip = content.Title;
                AutomationProperties.SetName(button, content.Title + ", " + content.About);
            });
            return button;
        }

        private sealed class MapRow : StackPanel
        {
            private readonly StatusDot dot = new StatusDot();
            private readonly TextBlock name = Ui.Label("");
            private readonly TextBlock about = Ui.Label("", 11, "Sb.Muted");

            internal MapRow(bool strong)
            {
                if (strong) name.FontWeight = FontWeights.SemiBold;
                name.TextWrapping = about.TextWrapping = TextWrapping.NoWrap;
                name.TextTrimming = about.TextTrimming = TextTrimming.CharacterEllipsis;
                dot.Margin = new Thickness(0, 1, 6, 0);
                about.Margin = new Thickness(14, 1, 0, 0);
                var line = new DockPanel();
                DockPanel.SetDock(dot, Dock.Left);
                line.Children.Add(dot);
                line.Children.Add(name);
                Children.Add(line);
                Children.Add(about);
            }

            internal string Title => name.Text;
            internal string About => about.Text;

            internal void Show(string text, string detail, string state)
            {
                name.Text = text;
                about.Text = detail;
                dot.Show(state);
            }
        }

        // ---- One agent ----

        private void ShowAgent(AgentTask agent)
        {
            var page = Page(agent.Description, 520, ShowMap);
            var facts = Add(page, Ui.Label("", 12, "Sb.Muted"), 0);
            Add(page, Ui.Label("Spawned by " + (agent.Parent == null ? "the main agent" : agent.Parent.Description), 12, "Sb.Muted"), 2);
            var numbers = Add(page, Ui.Label("", 12, "Sb.Muted"), 2);
            var activity = Add(page, Ui.Label(""), 10);
            var end = Add(page, new ContentControl { Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch }, 0);
            if (agent.Prompt != null)
            {
                var prompt = Ui.Box(Ui.Code(agent.Prompt, 200));
                prompt.Padding = new Thickness(8, 6, 8, 7);
                Section(page, "Prompt", prompt, false);
            }
            var calls = new StackPanel();
            var callsTitle = Section(page, "", calls, true);
            var open = Ui.TextButton("Open transcript", () => ShowTranscript(agent));
            var stop = Ui.TextButton("Stop agent", () => { });
            var problem = Ui.Label("The agent could not be stopped. It may have finished already.", 12, "Sb.Error");
            AddActions(page, open, stop, problem, () => source.Stop(agent.Id), () => agent.IsWorking);

            string shownEnd = null;
            update = () =>
            {
                stop.Visibility = agent.IsWorking ? Visibility.Visible : Visibility.Collapsed;
                bool waiting = IsWaiting(agent);
                dot.Show(StatusDot.Of(agent, waiting));
                facts.Text = string.Join(" · ", new[]
                {
                    agent.Word(waiting), agent.Kind, agent.Background == null ? null : agent.Background == true ? "background" : "foreground"
                }.Where(part => part != null));
                numbers.Text = agent.Numbers(DateTime.UtcNow);
                numbers.Visibility = numbers.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                var running = agent.Steps.LastOrDefault(step => !step.Done) ?? agent.Steps.LastOrDefault();
                activity.Visibility = agent.IsWorking && (waiting || running != null || agent.Activity != null) ? Visibility.Visible : Visibility.Collapsed;
                if (waiting)
                    activity.Text = "Waiting for your permission. " + (source.Waiting()[0] == agent.Id ? "Close the agent map to answer." : "Its request is queued.");
                else activity.Text = running == null ? agent.Activity ?? "" : (running.Done ? "Last  " : "Now  ") + Describe(running);

                while (calls.Children.Count < agent.Steps.Count) calls.Children.Add(new StepRow(agent.Steps[calls.Children.Count], Describe(agent.Steps[calls.Children.Count])));
                foreach (StepRow row in calls.Children) row.Update(agent.IsWorking);
                callsTitle($"Tool calls ({Math.Max(agent.ToolUses, agent.Steps.Count)})");

                string text = agent.IsWorking ? null : agent.State == AgentState.Failed ? agent.Error ?? "The agent failed." : agent.Report;
                if (text == shownEnd) return;
                shownEnd = text;
                end.Margin = new Thickness(0, text == null ? 0 : 10, 0, 0);
                end.Content = text == null ? null : agent.State == AgentState.Failed ? (object)Ui.Label(text, 13, "Sb.Error") : ReportView(text);
            };
            Refresh();
        }

        /// <summary>A report as formatted text in a box.</summary>
        internal static Border ReportView(string report)
        {
            var text = new StackPanel();
            foreach (var segment in Markdown.Split(report)) text.Children.Add(Markdown.View(segment));
            var box = Ui.Box(text, "Sb.Input");
            box.Padding = new Thickness(12, 9, 12, 4);
            return box;
        }

        private string Describe(AgentStep step)
        {
            string detail = ToolInfo.Detail(step.Tool, step.Input, source.Folder);
            return ToolInfo.Name(step.Tool) + (detail.Length > 0 ? " " + detail : "");
        }

        private sealed class StepRow : DockPanel
        {
            private readonly AgentStep step;
            private readonly StatusDot dot = new StatusDot(6);

            internal StepRow(AgentStep step, string text)
            {
                this.step = step;
                Margin = new Thickness(0, 2, 0, 2);
                dot.Margin = new Thickness(1, 1, 7, 0);
                SetDock(dot, Dock.Left);
                var label = Ui.Label(text, 12);
                label.TextWrapping = TextWrapping.NoWrap;
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                label.ToolTip = text;
                Children.Add(dot);
                Children.Add(label);
            }

            internal void Update(bool working) => dot.Show(step.Failed ? "failed" : step.Done || !working ? "idle" : "running");
        }

        /// <summary>The conversation inside an agent. It grows as long as the agent works.</summary>
        private void ShowTranscript(AgentTask agent)
        {
            var page = Page(agent.Description, 860, () => ShowAgent(agent));
            var messages = new StackPanel();
            var note = Ui.Label("Loading the transcript…", 12, "Sb.Muted");
            page.Children.Add(note);
            page.Children.Add(messages);
            var tools = new Dictionary<string, ToolView>();
            int shown = 0;
            bool reading = false, final = false;
            var age = System.Diagnostics.Stopwatch.StartNew();
            Load();
            update = () =>
            {
                dot.Show(StatusDot.Of(agent, IsWaiting(agent)));
                // Once more after the end, for the last messages.
                if (!reading && !final && (age.ElapsedMilliseconds > 1500 || !agent.IsWorking)) Load();
            };
            Refresh();

#pragma warning disable VSTHRD100 // It catches every exception itself.
            async void Load()
#pragma warning restore VSTHRD100
            {
                reading = true;
                final = !agent.IsWorking;
                try
                {
                    var entries = await source.ReadTranscript(agent);
                    bool atEnd = shown > 0 && scroll.VerticalOffset >= scroll.ScrollableHeight - 40;
                    foreach (var entry in entries.Skip(shown)) AddMessage(entry);
                    shown = Math.Max(shown, entries.Count);
                    if (final) foreach (var tool in tools.Values) tool.Abandon();
                    if (atEnd && scroll.Content == page) scroll.ScrollToEnd();
                }
                // The file appears a moment after the agent starts, and is missing for a conversation that was not saved here.
                catch (Exception) { }
                note.Text = agent.IsWorking ? "Nothing here yet." : "This agent’s transcript isn’t available.";
                note.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
                age.Restart();
                reading = false;
            }

            void AddMessage(JObject entry)
            {
                var content = entry["message"]?["content"];
                bool fromAgent = (string)entry["type"] == "assistant", hasResults = false;
                foreach (var block in (content as JArray ?? new JArray()).OfType<JObject>())
                {
                    switch ((string)block["type"])
                    {
                        case "text" when fromAgent:
                            string text = (string)block["text"] ?? "";
                            if (text.Trim().Length == 0) break;
                            var view = new AssistantTextView();
                            view.Update(text);
                            messages.Children.Add(view);
                            break;
                        case "tool_use":
                            var tool = new ToolView((string)block["name"] ?? "", block["input"] as JObject ?? new JObject(), source.Folder);
                            if (messages.Children.Count > 0 && messages.Children[messages.Children.Count - 1] is TimelineItem previous) tool.ConnectTo(previous);
                            tools[(string)block["id"] ?? ""] = tool;
                            messages.Children.Add(tool);
                            break;
                        case "tool_result":
                            hasResults = true;
                            string id = (string)block["tool_use_id"] ?? "";
                            if (!tools.TryGetValue(id, out var done)) break;
                            done.Finish(block["content"], (bool?)block["is_error"] == true, entry["toolUseResult"]);
                            tools.Remove(id);
                            break;
                    }
                }
                if (fromAgent || hasResults) return;
                string prompt = Transcript.UserText(content);
                if (prompt.Length > 0 && !prompt.StartsWith("<", StringComparison.Ordinal)) messages.Children.Add(new UserMessageView(prompt, new string[0]));
            }
        }

        // ---- One background task ----

        private void ShowTask(BackgroundTask task)
        {
            var page = Page(task.Description ?? task.TypeName, 520, ShowMap);
            var facts = Add(page, Ui.Label("", 12, "Sb.Muted"), 0);
            var output = Ui.Code("", 260);
            var box = Add(page, Ui.Box(output), 10);
            box.Padding = new Thickness(8, 6, 8, 7);
            box.Visibility = Visibility.Collapsed;
            bool IsRunning() => source.Tasks.Tasks.Any(item => item.Id == task.Id);
            var stop = Ui.TextButton("Stop task", () => { });
            var problem = Ui.Label("The task could not be stopped. It may have finished already.", 12, "Sb.Error");
            AddActions(page, null, stop, problem, () => source.Stop(task.Id), IsRunning);
            string elapsed = Elapsed(task);
            bool reading = false;
            var age = System.Diagnostics.Stopwatch.StartNew();
            Read();
            update = () =>
            {
                bool running = IsRunning();
                stop.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
                if (running) elapsed = Elapsed(task);
                dot.Show(running ? "running" : "idle");
                facts.Text = (running ? "Running" : "Ended") + " · " + task.TypeName + " · " + elapsed;
                if (running && !reading && age.ElapsedMilliseconds > 1500) Read();
            };
            Refresh();

#pragma warning disable VSTHRD100 // It catches every exception itself.
            async void Read()
#pragma warning restore VSTHRD100
            {
                reading = true;
                try
                {
                    string text = await source.ReadOutput(task.Id);
                    if (!string.IsNullOrWhiteSpace(text) && text != output.Text)
                    {
                        output.Text = text;
                        output.ScrollToEnd();
                        box.Visibility = Visibility.Visible;
                    }
                }
                // Not every kind of task has output.
                catch (Exception) { }
                age.Restart();
                reading = false;
            }
        }

        // ---- Parts ----

        private static T Add<T>(StackPanel page, T view, double top) where T : FrameworkElement
        {
            view.Margin = new Thickness(0, top, 0, 0);
            page.Children.Add(view);
            return view;
        }

        /// <summary>Adds a part that opens and closes. Returns what sets its title.</summary>
        private static Action<string> Section(StackPanel page, string heading, FrameworkElement content, bool open)
        {
            var arrow = new ContentControl { Focusable = false };
            var text = new TextBlock { Text = heading, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(arrow);
            row.Children.Add(text);
            var toggle = new Button
            {
                Content = row, BorderThickness = new Thickness(0), Padding = new Thickness(0, 2, 6, 2), HorizontalAlignment = HorizontalAlignment.Left
            };
            content.Margin = new Thickness(2, 4, 0, 0);
            toggle.Click += (s, e) => Show(content.Visibility != Visibility.Visible);
            Show(open);
            Add(page, toggle, 10);
            page.Children.Add(content);
            AutomationProperties.SetName(toggle, heading);
            return value =>
            {
                text.Text = value;
                AutomationProperties.SetName(toggle, value);
            };

            void Show(bool visible)
            {
                content.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                arrow.Content = Icons.Create(visible ? "down" : "right");
            }
        }

        private static void AddActions(StackPanel page, Button open, Button stop, TextBlock problem, Func<Task> stopIt, Func<bool> isRunning)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            if (open != null) row.Children.Add(open);
            stop.SetResourceReference(Control.ForegroundProperty, "Sb.Error");
            row.Children.Add(stop);
            Add(page, row, 16);
            Add(page, problem, 8).Visibility = Visibility.Collapsed;
            string name = (string)stop.Content;
#pragma warning disable VSTHRD101 // It catches every exception itself.
            stop.Click += async (s, e) =>
#pragma warning restore VSTHRD101
            {
                stop.IsEnabled = false;
                stop.Content = "Stopping…";
                problem.Visibility = Visibility.Collapsed;
                try { await stopIt(); }
                catch (Exception) { problem.Visibility = isRunning() ? Visibility.Visible : Visibility.Collapsed; }
                stop.Content = name;
                stop.IsEnabled = true;
            };
        }
    }
}
