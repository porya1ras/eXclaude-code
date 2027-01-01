using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace StudioBridge
{
    public sealed class DiffLine
    {
        internal DiffLine(char sign, string text, int number)
        {
            Sign = sign.ToString();
            Text = text;
            Number = number > 0 ? number.ToString() : "";
        }

        // Public because the diff row template binds to them.
        public string Sign { get; }
        public string Text { get; }
        public string Number { get; }
    }

    internal static class Diff
    {
        internal static string[] Lines(string text)
        {
            text = text.Replace("\r\n", "\n");
            if (text.Length == 0) return new string[0];
            return (text.EndsWith("\n", StringComparison.Ordinal) ? text.Substring(0, text.Length - 1) : text).Split('\n');
        }

        /// <summary>A line diff with some unchanged lines around each change. Fragments of a file have no line numbers.</summary>
        internal static List<DiffLine> Compute(string before, string after, bool numbered = true, int context = 3)
        {
            string[] a = Lines(before), b = Lines(after);
            int start = 0, endA = a.Length, endB = b.Length;
            while (start < endA && start < endB && a[start] == b[start]) start++;
            while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }

            var all = new List<(char Sign, string Text, int Number)>();
            for (int k = 0; k < start; k++) all.Add((' ', a[k], k + 1));
            int n = endA - start, m = endB - start;
            int i = 0, j = 0;
            if ((long)n * m <= 4000000)
            {
                var common = new int[n + 1, m + 1];
                for (int x = n - 1; x >= 0; x--)
                    for (int y = m - 1; y >= 0; y--)
                        common[x, y] = a[start + x] == b[start + y] ? common[x + 1, y + 1] + 1 : Math.Max(common[x + 1, y], common[x, y + 1]);
                while (i < n && j < m)
                {
                    if (a[start + i] == b[start + j]) { all.Add((' ', a[start + i], start + j + 1)); i++; j++; }
                    else if (common[i + 1, j] >= common[i, j + 1]) { all.Add(('-', a[start + i], start + i + 1)); i++; }
                    else { all.Add(('+', b[start + j], start + j + 1)); j++; }
                }
            }
            for (; i < n; i++) all.Add(('-', a[start + i], start + i + 1));
            for (; j < m; j++) all.Add(('+', b[start + j], start + j + 1));
            for (int k = endB; k < b.Length; k++) all.Add((' ', b[k], k + 1));

            var result = new List<DiffLine>();
            int last = -1;
            for (int k = 0; k < all.Count; k++)
            {
                bool near = false;
                for (int d = Math.Max(0, k - context); d <= Math.Min(all.Count - 1, k + context) && !near; d++) near = all[d].Sign != ' ';
                if (!near) continue;
                if (last >= 0 && k > last + 1) result.Add(new DiffLine('⋯', "", 0));
                result.Add(new DiffLine(all[k].Sign, all[k].Text, numbered ? all[k].Number : 0));
                last = k;
            }
            return result;
        }

        internal static List<DiffLine> FromPatch(JArray hunks)
        {
            var result = new List<DiffLine>();
            foreach (var hunk in hunks)
            {
                if (result.Count > 0) result.Add(new DiffLine('⋯', "", 0));
                int before = (int?)hunk["oldStart"] ?? 1, after = (int?)hunk["newStart"] ?? 1;
                foreach (string line in hunk["lines"].Select(value => (string)value))
                {
                    char sign = line.Length == 0 ? ' ' : line[0];
                    if (sign == '\\') continue;
                    string text = line.Length == 0 ? "" : line.Substring(1);
                    result.Add(new DiffLine(sign, text, sign == '-' ? before : after));
                    if (sign != '+') before++;
                    if (sign != '-') after++;
                }
            }
            return result;
        }

        /// <summary>Writes "+12 −3" in the colors of added and removed lines.</summary>
        internal static void ShowCounts(TextBlock target, int added, int removed)
        {
            target.Inlines.Clear();
            void Part(string text, string color)
            {
                var run = new Run(text);
                run.SetResourceReference(TextElement.ForegroundProperty, color);
                target.Inlines.Add(run);
            }
            if (added > 0 || removed == 0) Part("+" + Short(added), "Sb.AddedText");
            if (added > 0 && removed > 0) target.Inlines.Add(new Run(" "));
            if (removed > 0) Part("−" + Short(removed), "Sb.RemovedText");
        }

        internal static string CountsText(int added, int removed)
        {
            var text = new TextBlock();
            ShowCounts(text, added, removed);
            return string.Concat(text.Inlines.OfType<Run>().Select(run => run.Text));
        }

        internal static string Short(int count) =>
            count < 1000 ? count.ToString() : (count / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "k";

        internal static string Count(int lines) => lines == 1 ? "1 line" : lines + " lines";

        internal static Border View(List<DiffLine> lines, double maxHeight)
        {
            var list = new ListBox
            {
                ItemsSource = lines, MaxHeight = maxHeight, FontFamily = PanelTheme.CodeFont, FontSize = 12, FlowDirection = FlowDirection.LeftToRight,
                Padding = new Thickness(0)
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
            list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "Sb.DiffRow");
            AutomationProperties.SetName(list, "Changes");
            var box = Ui.Box(list);
            box.Padding = new Thickness(0, 4, 0, 4);
            return box;
        }
    }

    /// <summary>What the panel needs to know about a tool call to describe it.</summary>
    internal static class ToolInfo
    {
        internal static bool IsEdit(string tool) => tool == "Edit" || tool == "MultiEdit" || tool == "Write" || tool == "NotebookEdit";
        internal static bool IsAgent(string tool) => tool == "Agent" || tool == "Task";
        internal static bool IsShell(string tool) => tool == "Bash" || tool == "PowerShell";
        internal static string FilePath(JObject input) => (string)input["file_path"] ?? (string)input["notebook_path"];

        internal static string Name(string tool)
        {
            if (tool == "TodoWrite") return "Update Todos";
            if (tool == "AskUserQuestion") return "Question";
            if (tool == "ExitPlanMode") return "Plan";
            if (tool == "Task") return "Agent";
            var mcp = Regex.Match(tool, "^mcp__(.+?)__(.+)$");
            return mcp.Success ? mcp.Groups[1].Value + ": " + mcp.Groups[2].Value : tool;
        }

        internal static string Detail(string tool, JObject input, string folder)
        {
            string path = FilePath(input);
            if (path != null)
            {
                string range = tool == "Read" && input["offset"] != null
                    ? $" (from line {input["offset"]})" : "";
                return Workspace.Relative(folder, path) + range;
            }
            foreach (var key in new[] { "description", "pattern", "query", "url", "skill", "command", "path" })
            {
                if (input[key]?.Type != JTokenType.String) continue;
                string value = (string)input[key];
                return key == "pattern" && input["path"] != null
                    ? $"\"{value}\" in {Workspace.Relative(folder, (string)input["path"])}" : Transcript.Shorten(value);
            }
            return "";
        }

        /// <summary>The changed lines that a pending edit asks for. Null if the tool is not a text edit.</summary>
        internal static List<DiffLine> Changes(string tool, JObject input)
        {
            if (tool == "Edit") return Diff.Compute((string)input["old_string"] ?? "", (string)input["new_string"] ?? "", false);
            if (tool == "MultiEdit" && input["edits"] is JArray edits)
                return edits.SelectMany(edit => Diff.Compute((string)edit["old_string"] ?? "", (string)edit["new_string"] ?? "", false)).ToList();
            if (tool == "Write") return Diff.Compute("", (string)input["content"] ?? "");
            return null;
        }

        /// <summary>The whole file before and after a pending edit. False if that cannot be worked out.</summary>
        internal static bool Propose(string tool, JObject input, out string before, out string after)
        {
            string path = FilePath(input);
            before = path != null && File.Exists(path) ? File.ReadAllText(path) : "";
            after = null;
            if (tool == "Write")
            {
                after = (string)input["content"] ?? "";
                return true;
            }
            var edits = tool == "Edit" ? new JArray(input) : tool == "MultiEdit" ? input["edits"] as JArray : null;
            if (edits == null) return false;
            bool windows = before.Contains("\r\n");
            string text = before.Replace("\r\n", "\n");
            foreach (var edit in edits)
            {
                string old = ((string)edit["old_string"] ?? "").Replace("\r\n", "\n"), value = ((string)edit["new_string"] ?? "").Replace("\r\n", "\n");
                if (old.Length == 0) { text = value; continue; }
                int at = text.IndexOf(old, StringComparison.Ordinal);
                if (at < 0) return false;
                text = (bool?)edit["replace_all"] == true ? text.Replace(old, value) : text.Remove(at, old.Length).Insert(at, value);
            }
            after = windows ? text.Replace("\n", "\r\n") : text;
            return true;
        }
    }

    internal sealed class ToolView : TimelineItem
    {
        private const int OutputLimit = 30000;
        private readonly string tool;
        private readonly JObject input;
        private readonly TextBlock beside = Ui.Label("", 12, "Sb.Muted");
        private readonly TextBlock summary = Ui.Label("", 12, "Sb.Muted");
        private readonly ContentControl detail = new ContentControl { Focusable = false };
        private readonly Grid shell = new Grid();
        private AgentLine agentLine;
        private string agentState;
        private string agentReport;
        private int steps;

        internal ToolView(string tool, JObject input, string folder) : base("Sb.Muted")
        {
            this.tool = tool;
            this.input = input;
            SetDot("Sb.Muted", true);
            var title = Ui.Label("");
            var name = new Run(ToolInfo.Name(tool));
            name.SetResourceReference(TextElement.ForegroundProperty, "Sb.Muted");
            title.Inlines.Add(name);
            string path = ToolInfo.FilePath(input);
            string about = tool == "TodoWrite" ? "" : path != null ? Path.GetFileName(path) : ToolInfo.Detail(tool, input, folder);
            if (about.Length > 0)
            {
                title.Inlines.Add(new Run(" "));
                Span text = new Span();
                if (path != null)
                {
                    var link = new Hyperlink { TextDecorations = null, ToolTip = path };
                    link.Click += (s, e) => Markdown.OpenFile(path, (int?)input["offset"] ?? 0);
                    text = link;
                }
                text.SetResourceReference(TextElement.ForegroundProperty, "Sb.Text");
                if (tool != "Grep" && tool != "Glob") text.FontWeight = FontWeights.Medium;
                text.Inlines.Add(new Run(about));
                title.Inlines.Add(text);
                string parent = path == null ? null : Path.GetDirectoryName(Workspace.Relative(folder, path));
                if (!string.IsNullOrEmpty(parent))
                {
                    var place = new Run("  " + parent) { FontSize = 12 };
                    place.SetResourceReference(TextElement.ForegroundProperty, "Sb.Muted");
                    title.Inlines.Add(place);
                }
            }
            beside.Margin = new Thickness(10, 1, 0, 0);
            beside.TextWrapping = TextWrapping.NoWrap;
            DockPanel.SetDock(beside, Dock.Right);
            var head = new DockPanel();
            head.Children.Add(beside);
            head.Children.Add(title);
            summary.Visibility = Visibility.Collapsed;
            summary.Margin = new Thickness(0, 1, 0, 0);
            detail.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            Body.Children.Add(head);
            Body.Children.Add(summary);
            Body.Children.Add(detail);

            if (ToolInfo.IsShell(tool)) ShowShell((string)input["command"] ?? "");
            else if (tool == "TodoWrite") ShowTodos(input["todos"] as JArray ?? new JArray());
            else if (ToolInfo.Changes(tool, input) is List<DiffLine> changes) ShowDiff(changes);
        }

        internal void ShowPlan(string plan)
        {
            if (string.IsNullOrWhiteSpace(plan)) return;
            var text = new StackPanel();
            foreach (var segment in Markdown.Split(plan)) text.Children.Add(Markdown.View(segment));
            var box = Ui.Box(text, "Sb.Input");
            box.Padding = new Thickness(12, 9, 12, 4);
            box.Margin = new Thickness(0, 5, 0, 2);
            detail.Content = box;
        }

        /// <summary>Counts a step of a subagent that this tool call started.</summary>
        internal void AddStep(string name)
        {
            steps++;
            Summarize($"{steps} tool {(steps == 1 ? "use" : "uses")} · {name}");
        }

        /// <summary>Shows how the agent that this call started is doing, and its report once it is done.</summary>
        internal void ShowAgent(AgentTask agent, string state, string text, Action open, Action moveToBackground)
        {
            if (agentLine == null)
            {
                Summarize("");
                agentLine = new AgentLine(open, moveToBackground);
                Body.Children.Insert(1, agentLine);
            }
            agentLine.Show(agent, state, text);
            if (agentState != state)
            {
                agentState = state;
                SetDot(state == "idle" ? "Sb.Good" : state == "running" ? "Sb.Muted" : StatusDot.Color(state), state == "running" || state == "waiting");
            }
            string report = agent.State == AgentState.Finished ? agent.Report : null;
            if (report == agentReport) return;
            agentReport = report;
            detail.Content = report == null ? null : Collapsed("report", AgentMap.ReportView(report));
        }

        internal void Finish(JToken content, bool error, JToken data)
        {
            SetDot(error ? "Sb.Error" : "Sb.Good", false);
            string output = Regex.Replace(Plain(content), @"</?tool_use_error>|\x1B\[[0-9;]*m", "").Trim('\r', '\n');
            if (ToolInfo.IsShell(tool))
            {
                AddShellRow("OUT", output.Length == 0 ? "(no output)" : output, error);
                return;
            }
            if (error)
            {
                Summarize(output.Length == 0 ? "Failed" : output, true);
                return;
            }
            if (ToolInfo.IsEdit(tool))
            {
                if (data is JObject result && result["structuredPatch"] is JArray patch && patch.Count > 0) ShowDiff(Diff.FromPatch(patch));
                return;
            }
            if (tool == "TodoWrite" || tool == "AskUserQuestion" && output.Length == 0) return;
            if (tool == "AskUserQuestion" && (data as JObject)?["answers"] is JObject answers)
            {
                Summarize(string.Join("\n", answers.Properties().Select(answer => answer.Name + "  →  " + answer.Value)));
                return;
            }
            if (tool == "ExitPlanMode")
            {
                if (detail.Content == null && (data as JObject)?["plan"] is JToken plan) ShowPlan((string)plan);
                Summarize("Plan approved");
                return;
            }
            if (output.Length == 0) return;
            int lines = Diff.Lines(output).Length;
            if (tool == "Read") Summarize(Diff.Count((int?)(data as JObject)?.SelectToken("file.numLines") ?? lines));
            else if (ToolInfo.IsAgent(tool)) ShowCollapsed(steps > 0 ? $"Done · {steps} tool {(steps == 1 ? "use" : "uses")}" : "Done", output);
            else ShowCollapsed(lines == 1 && output.Length < 120 ? output : Diff.Count(lines) + " of output", lines == 1 && output.Length < 120 ? null : output);
        }

        /// <summary>Marks a call that never got a result, because the request ended first.</summary>
        internal void Abandon() => SetDot("Sb.Muted", false);

        internal static string Plain(JToken content)
        {
            if (!(content is JArray blocks)) return (string)content ?? "";
            return string.Join("\n", blocks.Select(block => (string)block["type"] == "text" ? (string)block["text"] : "[" + (string)block["type"] + "]"));
        }

        private static string Limit(string text) =>
            text.Length <= OutputLimit ? text : text.Substring(0, OutputLimit) + $"\n… {text.Length - OutputLimit:N0} more characters";

        internal string Tool => tool;
        internal JObject Input => input;

        /// <summary>Puts a short result at the end of the title line and a longer one below it.</summary>
        private void Summarize(string text, bool error = false)
        {
            bool brief = text.Length <= 30 && text.IndexOf('\n') < 0;
            beside.Text = brief ? text : "";
            beside.SetResourceReference(TextBlock.ForegroundProperty, error ? "Sb.Error" : "Sb.Muted");
            summary.Visibility = brief ? Visibility.Collapsed : Visibility.Visible;
            if (brief) return;
            summary.Text = text.Length > 600 ? text.Substring(0, 600) + "…" : text;
            summary.SetResourceReference(TextBlock.ForegroundProperty, error ? "Sb.Error" : "Sb.Muted");
        }

        private void ShowDiff(List<DiffLine> lines)
        {
            Summarize("");
            Diff.ShowCounts(beside, lines.Count(line => line.Sign == "+"), lines.Count(line => line.Sign == "-"));
            var view = Diff.View(lines, 260);
            view.Margin = new Thickness(0, 5, 0, 2);
            detail.Content = lines.Count > 0 ? view : null;
        }

        private void ShowCollapsed(string title, string output)
        {
            Summarize(title);
            if (output == null) return;
            var box = Ui.Box(Ui.Code(Limit(output), 260));
            box.Padding = new Thickness(8, 5, 8, 6);
            detail.Content = Collapsed("output", box);
        }

        /// <summary>A box that stays closed until the person asks for it.</summary>
        private static StackPanel Collapsed(string name, Border box)
        {
            box.Margin = new Thickness(0, 5, 0, 2);
            box.Visibility = Visibility.Collapsed;
            var toggle = Ui.TextButton("Show " + name, () => { }, "Sb.Small");
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.Padding = new Thickness(0, 1, 6, 2);
            toggle.Click += (s, e) =>
            {
                bool open = box.Visibility != Visibility.Visible;
                box.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                toggle.Content = (open ? "Hide " : "Show ") + name;
            };
            var stack = new StackPanel();
            stack.Children.Add(toggle);
            stack.Children.Add(box);
            return stack;
        }

        private void ShowShell(string command)
        {
            shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            shell.ColumnDefinitions.Add(new ColumnDefinition());
            AddShellRow("IN", command, false);
            var box = Ui.Box(shell);
            box.Margin = new Thickness(0, 5, 0, 2);
            detail.Content = box;
        }

        private void AddShellRow(string name, string text, bool error)
        {
            int row = shell.RowDefinitions.Count;
            shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (row > 0)
            {
                var line = new Border { BorderThickness = new Thickness(0, 1, 0, 0) };
                line.SetResourceReference(Border.BorderBrushProperty, "Sb.Border");
                Grid.SetRow(line, row);
                Grid.SetColumnSpan(line, 2);
                shell.Children.Add(line);
            }
            var label = Ui.Label(name, 10, "Sb.Muted");
            label.FontFamily = PanelTheme.CodeFont;
            label.Margin = new Thickness(9, 7, 0, 0);
            var value = Ui.Code(Limit(text), 150);
            value.Margin = new Thickness(0, 5, 8, 6);
            if (error) value.SetResourceReference(Control.ForegroundProperty, "Sb.Error");
            Grid.SetRow(label, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            shell.Children.Add(label);
            shell.Children.Add(value);
        }

        private void ShowTodos(JArray todos)
        {
            var list = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var todo in todos)
            {
                string state = (string)todo["status"];
                var row = new DockPanel { Margin = new Thickness(0, 1, 0, 2) };
                var mark = Ui.Label(state == "completed" ? "☑" : state == "in_progress" ? "◐" : "☐", 13,
                    state == "in_progress" ? "Sb.Accent" : "Sb.Muted");
                mark.Width = 20;
                DockPanel.SetDock(mark, Dock.Left);
                var text = Ui.Label((string)(state == "in_progress" ? todo["activeForm"] ?? todo["content"] : todo["content"]) ?? "", 13,
                    state == "completed" ? "Sb.Muted" : "Sb.Text");
                if (state == "completed") text.TextDecorations = TextDecorations.Strikethrough;
                if (state == "in_progress") text.FontWeight = FontWeights.SemiBold;
                row.Children.Add(mark);
                row.Children.Add(text);
                list.Children.Add(row);
            }
            detail.Content = list;
        }
    }
}
