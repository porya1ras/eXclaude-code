using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace StudioBridge
{
    /// <summary>A decision that Claude waits for. It takes the place of the composer until the person answers.</summary>
    internal abstract class RequestCard : Border
    {
        // Someone who is typing when the card appears must not answer it by accident.
        private static readonly TimeSpan KeyDelay = TimeSpan.FromMilliseconds(700);
        private readonly Stopwatch age = Stopwatch.StartNew();
        private readonly List<Action> options = new List<Action>();
        private readonly Action<JObject> respond;
        private bool answered;

        protected StackPanel Body { get; } = new StackPanel();

        protected RequestCard(string title, Action<JObject> respond)
        {
            this.respond = respond;
            Focusable = true;
            FocusVisualStyle = null;
            CornerRadius = new CornerRadius(8);
            BorderThickness = new Thickness(1);
            Padding = new Thickness(12, 10, 12, 8);
            SetResourceReference(BackgroundProperty, "Sb.Input");
            SetResourceReference(BorderBrushProperty, "Sb.Accent");
            AutomationProperties.SetName(this, title);
            var heading = Ui.Label(title);
            heading.FontWeight = FontWeights.SemiBold;
            heading.Margin = new Thickness(0, 0, 0, 6);
            Body.Children.Add(heading);
            Child = Body;
            PreviewKeyDown += OnKey;
        }

        /// <summary>Says which agent asks, since several can work at the same time.</summary>
        internal void ShowAgent(string name)
        {
            var line = Ui.Label(name == null ? "From an agent" : $"From agent “{name}”", 12, "Sb.Muted");
            line.Margin = new Thickness(0, 0, 0, 3);
            Body.Children.Insert(0, line);
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Deny(null);
                return;
            }
            if (e.OriginalSource is TextBox box && !box.IsReadOnly) return;
            int number = e.Key >= Key.D1 && e.Key <= Key.D9 ? e.Key - Key.D1 : e.Key >= Key.NumPad1 && e.Key <= Key.NumPad9 ? e.Key - Key.NumPad1 : -1;
            if (number < 0 || number >= options.Count) return;
            e.Handled = true;
            if (age.Elapsed > KeyDelay) options[number]();
        }

        protected void Answer(JObject response)
        {
            if (answered) return;
            answered = true;
            respond(response);
        }

        protected void Allow(JObject input, JArray permissions = null)
        {
            var response = new JObject { ["behavior"] = "allow", ["updatedInput"] = input };
            if (permissions != null) response["updatedPermissions"] = permissions;
            Answer(response);
        }

        /// <summary>Refuses. With a message Claude continues and takes it into account. Without one it stops.</summary>
        protected void Deny(string message) => Answer(new JObject
        {
            ["behavior"] = "deny",
            ["message"] = message == null
                ? "The user rejected this and it was not carried out. Stop and wait for the user to say what to do next."
                : "The user rejected this and it was not carried out. The user said: " + message,
            ["interrupt"] = message == null
        });

        protected Button AddOption(Panel host, string text, string detail, Action run)
        {
            options.Add(run);
            var row = new DockPanel();
            var number = Ui.Label(options.Count.ToString(), 12, "Sb.Muted");
            number.Width = 18;
            number.Margin = new Thickness(0, 1, 0, 0);
            DockPanel.SetDock(number, Dock.Left);
            row.Children.Add(number);
            var texts = new StackPanel();
            texts.Children.Add(Ui.Label(text));
            if (!string.IsNullOrEmpty(detail)) texts.Children.Add(Ui.Label(detail, 11, "Sb.Muted"));
            texts.FlowDirection = Markdown.Direction(text);
            row.Children.Add(texts);
            var button = new Button { Content = row };
            button.SetResourceReference(StyleProperty, "Sb.Option");
            AutomationProperties.SetName(button, text);
            button.Click += (s, e) => run();
            host.Children.Add(button);
            return button;
        }

        protected TextBox AddInput(Panel host, string hint, Action<string> submit)
        {
            var box = new TextBox { TextWrapping = TextWrapping.Wrap, MaxHeight = 90, Padding = new Thickness(8, 5, 8, 6) };
            AutomationProperties.SetName(box, hint);
            var placeholder = Ui.Label(hint, 13, "Sb.Muted");
            placeholder.Margin = new Thickness(10, 5, 8, 0);
            placeholder.IsHitTestVisible = false;
            box.TextChanged += (s, e) =>
            {
                placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                box.FlowDirection = Markdown.Direction(box.Text);
            };
            box.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter || submit == null || box.Text.Trim().Length == 0) return;
                e.Handled = true;
                submit(box.Text.Trim());
            };
            var layers = new Grid();
            layers.Children.Add(box);
            layers.Children.Add(placeholder);
            var frame = Ui.Box(layers, "Sb.Back");
            frame.Margin = new Thickness(0, 0, 0, 5);
            host.Children.Add(frame);
            return box;
        }
    }

    internal sealed class PermissionCard : RequestCard
    {
        internal PermissionCard(JObject request, string folder, Action<JObject> respond, Action<string, JObject> compare)
            : base(Title(request), respond)
        {
            string tool = (string)request["tool_name"];
            var input = (JObject)request["input"];
            string path = ToolInfo.FilePath(input);
            var changes = ToolInfo.Changes(tool, input);

            // Show the whole request. Nothing that gets approved may be cut off.
            if (path != null) AddLine(path);
            else if ((string)request["description"] is string description && description.Length > 0) AddLine(description);
            if (changes != null)
            {
                // Real line numbers and context when the file can be read.
                if (TryPropose(tool, input, out var before, out var after)) changes = Diff.Compute(before, after);
                var view = Diff.View(changes, 240);
                view.Margin = new Thickness(0, 0, 0, 8);
                Body.Children.Add(view);
                if (after != null)
                {
                    var open = Ui.TextButton("Open diff in editor", () => compare(tool, input), "Sb.Small");
                    open.HorizontalAlignment = HorizontalAlignment.Left;
                    open.Margin = new Thickness(0, -4, 0, 6);
                    open.SetResourceReference(Control.ForegroundProperty, "Sb.Accent");
                    Body.Children.Add(open);
                }
            }
            else
            {
                string text = ToolInfo.IsShell(tool) ? (string)input["command"] : input.Count == 0 ? "" : input.ToString(Formatting.Indented);
                if (!string.IsNullOrEmpty(text))
                {
                    var box = Ui.Box(Ui.Code(text, 200));
                    box.Padding = new Thickness(8, 6, 8, 7);
                    box.Margin = new Thickness(0, 0, 0, 8);
                    Body.Children.Add(box);
                }
            }
            if ((string)request["decision_reason"] is string reason && reason.Length > 0) AddLine(reason);

            AddOption(Body, "Yes", null, () => Allow(input));
            if (request["permission_suggestions"] is JArray suggestions && Describe(suggestions, folder) is string always)
                AddOption(Body, "Yes, and " + always, null, () => Allow(input, suggestions));
            AddOption(Body, "No", null, () => Deny(null));
            AddInput(Body, "Tell Claude what to do instead", Deny);
        }

        private void AddLine(string text)
        {
            var line = Ui.Label(text, 12, "Sb.Muted");
            line.Margin = new Thickness(0, 0, 0, 6);
            Body.Children.Add(line);
        }

        private static bool TryPropose(string tool, JObject input, out string before, out string after)
        {
            try { return ToolInfo.Propose(tool, input, out before, out after); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException || error is NotSupportedException)
            {
                before = after = null;
                return false;
            }
        }

        private static string Title(JObject request)
        {
            string tool = (string)request["tool_name"], path = ToolInfo.FilePath((JObject)request["input"]);
            if (ToolInfo.IsEdit(tool) && path != null)
                return tool == "Write" && !File.Exists(path) ? $"Create {Path.GetFileName(path)}?" : $"Make this edit to {Path.GetFileName(path)}?";
            if (ToolInfo.IsShell(tool)) return $"Allow this {tool} command?";
            if (tool == "Read") return "Allow reading this file?";
            return $"Allow {ToolInfo.Name(tool)}?";
        }

        /// <summary>Says exactly what a standing approval covers. Null if part of it cannot be put into words.</summary>
        internal static string Describe(JArray suggestions, string folder)
        {
            var parts = new List<string>();
            foreach (var item in suggestions)
            {
                string destination = (string)item["destination"];
                string scope = destination == "session" ? " this session" : destination == "userSettings" ? " in any project" :
                    destination == "localSettings" || destination == "projectSettings" ? " in this project" : null;
                if (scope == null) return null;
                switch ((string)item["type"])
                {
                    case "setMode" when (string)item["mode"] == "acceptEdits":
                        parts.Add("allow all edits" + scope);
                        break;
                    case "addRules" when (string)item["behavior"] == "allow" && item["rules"] is JArray rules:
                        parts.Add("don't ask again for " + string.Join(", ", rules.Select(rule => (string)rule["ruleContent"] is string content
                            ? $"{ToolInfo.Name((string)rule["toolName"])}({content})" : ToolInfo.Name((string)rule["toolName"]))) + scope);
                        break;
                    case "addDirectories" when item["directories"] is JArray folders:
                        parts.Add("allow access to " + string.Join(", ", folders.Select(value =>
                            string.Equals((string)value, folder, StringComparison.OrdinalIgnoreCase) ? "this folder" : (string)value)) + scope);
                        break;
                    default: return null;
                }
            }
            return parts.Count == 0 ? null : string.Join(", and ", parts);
        }
    }

    internal sealed class PlanCard : RequestCard
    {
        internal PlanCard(JObject input, Action<JObject> respond) : base("Ready to code with this plan?", respond)
        {
            AddOption(Body, "Yes, and edit automatically", null, () => Allow(input, Mode("acceptEdits")));
            AddOption(Body, "Yes, and ask before edits", null, () => Allow(input, Mode("default")));
            AddOption(Body, "No, keep planning", null, () => Deny(null));
            AddInput(Body, "Tell Claude what to change in the plan", Deny);
        }

        private static JArray Mode(string mode) =>
            new JArray(new JObject { ["type"] = "setMode", ["mode"] = mode, ["destination"] = "session" });
    }

    internal sealed class QuestionCard : RequestCard
    {
        private readonly List<Question> questions = new List<Question>();
        private readonly Button submit;

        private sealed class Question
        {
            internal string Text;
            internal bool Many;
            internal readonly List<(string Label, Button View)> Options = new List<(string, Button)>();
            internal readonly HashSet<string> Chosen = new HashSet<string>();
            internal TextBox Other;

            internal string Answer
            {
                get
                {
                    var all = Options.Select(option => option.Label).Where(Chosen.Contains).ToList();
                    if (Other.Text.Trim().Length > 0) all.Add(Other.Text.Trim());
                    return string.Join(", ", all);
                }
            }
        }

        internal QuestionCard(JObject input, Action<JObject> respond) : base("Claude has a question", respond)
        {
            var items = input["questions"] as JArray ?? new JArray();
            bool direct = items.Count == 1 && (bool?)items[0]["multiSelect"] != true;
            var list = new StackPanel();
            foreach (var item in items)
            {
                var question = new Question { Text = (string)item["question"] ?? "", Many = (bool?)item["multiSelect"] == true };
                questions.Add(question);
                var text = Ui.Label(question.Text);
                text.FlowDirection = Markdown.Direction(question.Text);
                text.Margin = new Thickness(0, 2, 0, 7);
                list.Children.Add(text);
                foreach (var option in item["options"] as JArray ?? new JArray())
                {
                    string label = (string)option["label"] ?? "";
                    var view = AddOption(list, label, (string)option["description"], () =>
                    {
                        Choose(question, label);
                        if (direct) Submit(input);
                    });
                    question.Options.Add((label, view));
                }
                question.Other = AddInput(list, question.Many ? "Something else" : "Other answer", value => { if (direct) Submit(input); });
                question.Other.TextChanged += (s, e) =>
                {
                    if (!question.Many && question.Other.Text.Length > 0) question.Chosen.Clear();
                    Refresh();
                };
            }
            Body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 2) };
            submit = Ui.TextButton("Submit", () => Submit(input), "Sb.Primary");
            actions.Children.Add(submit);
            actions.Children.Add(Ui.TextButton("Skip", () => Deny(null)));
            Body.Children.Add(actions);
            Refresh();
        }

        private void Choose(Question question, string label)
        {
            if (question.Chosen.Remove(label)) { }
            else
            {
                if (!question.Many)
                {
                    question.Chosen.Clear();
                    question.Other.Clear();
                }
                question.Chosen.Add(label);
            }
            Refresh();
        }

        private void Refresh()
        {
            foreach (var question in questions)
                foreach (var option in question.Options)
                    option.View.SetResourceReference(BackgroundProperty, question.Chosen.Contains(option.Label) ? "Sb.AccentTint" : "Sb.Input");
            if (submit != null) submit.IsEnabled = questions.All(question => question.Answer.Length > 0);
        }

        private void Submit(JObject input)
        {
            if (questions.Any(question => question.Answer.Length == 0)) return;
            var answers = new JObject();
            foreach (var question in questions) answers[question.Text] = question.Answer;
            var updated = (JObject)input.DeepClone();
            updated["answers"] = answers;
            Allow(updated);
        }
    }
}
