using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Newtonsoft.Json.Linq;

namespace StudioBridge
{
    /// <summary>The "Account &amp; Usage" dialog: who is signed in, how much of each limit is used, and what uses it.</summary>
    internal sealed class UsageView : Grid
    {
        private const string ManagePage = "https://claude.ai/settings/usage";
        private const int ShownItems = 8;
        private readonly Func<Task<JObject>> readAccount;
        private readonly Func<Task<JObject>> readUsage;
        private readonly Action close;
        private readonly Action<string> fix;
        private readonly StackPanel account = Section();
        private readonly StackPanel usage = Section();
        private readonly StackPanel causes = Section();

        /// <summary>The fix action gets the message that asks Claude to act on the advice. Without one the advice has no button.</summary>
        internal UsageView(Func<Task<JObject>> readAccount, Func<Task<JObject>> readUsage, Action close, Action<string> fix)
        {
            this.readAccount = readAccount;
            this.readUsage = readUsage;
            this.close = close;
            this.fix = fix;
            var shade = new Border { Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)) };
            shade.MouseLeftButtonDown += (s, e) => close();
            Children.Add(shade);

            var title = Ui.Label("Account & Usage", 14);
            title.FontWeight = FontWeights.SemiBold;
            title.VerticalAlignment = VerticalAlignment.Center;
            var top = new DockPanel { Margin = new Thickness(16, 10, 8, 8) };
            var exit = Ui.IconButton("close", "Close", close);
            DockPanel.SetDock(exit, Dock.Right);
            top.Children.Add(exit);
            top.Children.Add(title);
            var body = new StackPanel { Margin = new Thickness(16, 0, 16, 16) };
            body.Children.Add(account);
            body.Children.Add(usage);
            body.Children.Add(causes);
            var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
            var content = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            content.Children.Add(top);
            content.Children.Add(scroll);
            var card = Ui.Box(content, "Sb.Menu");
            card.CornerRadius = new CornerRadius(8);
            card.MaxWidth = 400;
            card.Margin = new Thickness(16);
            card.VerticalAlignment = VerticalAlignment.Center;
            card.Focusable = true;
            card.FocusVisualStyle = null;
            AutomationProperties.SetName(card, title.Text);
            Children.Add(card);
            card.Loaded += (s, e) => card.Focus();
            KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                e.Handled = true;
                close();
            };
            Load();
        }

#pragma warning disable VSTHRD100 // It catches every exception itself.
        private async void Load()
#pragma warning restore VSTHRD100
        {
            Heading(account, "Account");
            Note(account, "Loading account…");
            Heading(usage, "Usage");
            Note(usage, "Loading usage data…");
            Heading(causes, "What’s contributing to your limits usage?");
            Note(causes, "Loading usage data…");
            var reading = readUsage();
            JObject who = null;
            try { who = await readAccount(); }
            // The account section says so, and the usage may still be there.
            catch (Exception) { }
            ShowAccount(who);
            JObject data = null;
            try { data = await reading; }
            catch (Exception) { }
            ShowUsage(who, data);
            ShowCauses(data?["behaviors"] as JObject, "day");
        }

        // ---- Account ----

        private void ShowAccount(JObject who)
        {
            Heading(account, "Account");
            if (who == null)
            {
                Note(account, "Couldn’t load the account");
                return;
            }
            Row(account, "Sign-in", Method(who));
            if ((string)who["authMethod"] == "third_party") return;
            Row(account, "Email", (string)who["email"]);
            Row(account, "Organization", (string)who["orgName"]);
            string plan = (string)who["subscriptionType"];
            if (!string.IsNullOrEmpty(plan)) Row(account, "Plan", "Claude " + CultureInfo.InvariantCulture.TextInfo.ToTitleCase(plan.Replace('_', ' ')));
        }

        private static string Method(JObject who)
        {
            if ((bool?)who["loggedIn"] != true) return "Not signed in";
            switch ((string)who["apiProvider"])
            {
                case "bedrock": return "Amazon Bedrock";
                case "vertex": return "Google Vertex AI";
                case "foundry": return "Microsoft Foundry";
                case "gateway": return "Cloud gateway";
            }
            switch ((string)who["authMethod"])
            {
                case "claude.ai": return "Claude AI";
                case "third_party": return "Third Party";
                case "oauth_token": return "Auth token";
                case "api_key": case "api_key_helper": return (string)who["apiKeySource"] == "/login managed key" ? "Anthropic Console" : "API Key";
                default: return "Anthropic Console";
            }
        }

        // ---- Limits ----

        private void ShowUsage(JObject who, JObject data)
        {
            Heading(usage, "Usage");
            bool subscribed = (string)who?["authMethod"] == "claude.ai";
            if (data == null) Failed();
            else if ((bool?)data["rate_limits_available"] == true)
            {
                var bars = data["rate_limits"] is JObject limits ? Bars(data, limits).ToList() : new List<FrameworkElement>();
                foreach (var bar in bars) usage.Children.Add(bar);
                if (bars.Count == 0) Failed();
            }
            else if (!subscribed && data["session"] is JObject session) ShowSession(session);
            else Note(usage, "Plan limits aren’t available for this sign-in method.");
            if (!subscribed) return;
            var manage = Ui.TextButton("Manage usage on claude.ai", () => Ui.Browse(ManagePage), "Sb.Small");
            manage.FontSize = 13;
            manage.Padding = new Thickness(0, 2, 4, 3);
            manage.Margin = new Thickness(0, 8, 0, 0);
            manage.HorizontalAlignment = HorizontalAlignment.Left;
            usage.Children.Add(manage);

            void Failed()
            {
                Note(usage, "Couldn’t load usage data");
                var again = Ui.TextButton("Try again", Load);
                again.HorizontalAlignment = HorizontalAlignment.Left;
                again.Margin = new Thickness(0, 6, 0, 0);
                usage.Children.Add(again);
            }
        }

        private static IEnumerable<FrameworkElement> Bars(JObject data, JObject limits)
        {
            double warning = (double?)(limits["meter"] as JObject)?["warning"] ?? 100;
            string plan = (string)data["subscription_type"];
            var rows = new List<(string Label, JToken Limit, bool ShowDay)>
            {
                ("Session (5hr)", limits["five_hour"], false),
                ("Weekly (7 day)", limits["seven_day"], true)
            };
            if (plan == null || plan == "max" || plan == "team") rows.Add(("Weekly Sonnet", limits["seven_day_sonnet"], true));
            foreach (var model in limits["model_scoped"] as JArray ?? new JArray()) rows.Add(("Weekly " + (string)model["display_name"], model, true));
            foreach (var row in rows)
            {
                if (!(row.Limit is JObject limit) || !((double?)limit["utilization"] is double used)) continue;
                yield return Bar(row.Label, used, warning, Resets((string)limit["resets_at"], row.ShowDay, DateTime.Now));
            }
        }

        private static FrameworkElement Bar(string label, double used, double warning, string resets)
        {
            double share = Math.Max(0, Math.Min(used, 100));
            string percent = Math.Floor(share) + "%";
            var view = new StackPanel { Margin = new Thickness(0, 2, 0, 10) };
            view.Children.Add(Pair(Ui.Label(label), Ui.Label(percent)));
            var fill = new Border { CornerRadius = new CornerRadius(3) };
            fill.SetResourceReference(Border.BackgroundProperty, share >= warning ? "Sb.Accent" : "Sb.Plan");
            var parts = new Grid();
            parts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
            parts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - share, GridUnitType.Star) });
            parts.Children.Add(fill);
            var track = new Border { Child = parts, Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 4, 0, 4) };
            track.SetResourceReference(Border.BackgroundProperty, "Sb.Border");
            view.Children.Add(track);
            if (resets != null) view.Children.Add(Ui.Label("Resets " + resets, 11, "Sb.Muted"));
            return view;
        }

        /// <summary>When a limit starts over, such as "at 3:45 PM" or "Jan 5 at 3:45 PM".</summary>
        internal static string Resets(string stamp, bool showDay, DateTime now)
        {
            if (!DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) return null;
            var time = at.LocalDateTime;
            if (time - now < TimeSpan.FromMinutes(1)) return "soon";
            string clock = "at " + time.ToString("t");
            return showDay || time - now >= TimeSpan.FromDays(1) ? time.ToString("MMM d") + " " + clock : clock;
        }

        // ---- Costs, for sign-ins that pay per use ----

        private void ShowSession(JObject session)
        {
            var title = Ui.Label("Session");
            title.FontWeight = FontWeights.SemiBold;
            usage.Children.Add(title);
            long added = (long?)session["total_lines_added"] ?? 0, removed = (long?)session["total_lines_removed"] ?? 0;
            Row(usage, "Estimated cost", Dollars((double?)session["total_cost_usd"] ?? 0));
            Row(usage, "Total duration (API)", Duration((double?)session["total_api_duration_ms"] ?? 0));
            Row(usage, "Total duration (wall)", Duration((double?)session["total_duration_ms"] ?? 0));
            Row(usage, "Total code changes", $"{added} {(added == 1 ? "line" : "lines")} added, {removed} {(removed == 1 ? "line" : "lines")} removed");
            if (!(session["model_usage"] is JObject models) || models.Count == 0) return;
            var heading = Ui.Label("Usage by model", 13, "Sb.Muted");
            heading.Margin = new Thickness(0, 6, 0, 2);
            usage.Children.Add(heading);
            foreach (var model in models.Properties())
            {
                var name = Ui.Label((string)model.Value["canonicalModel"] ?? model.Name);
                name.Margin = new Thickness(12, 2, 0, 0);
                usage.Children.Add(name);
                var detail = Ui.Label($"{Count("inputTokens")} input, {Count("outputTokens")} output, {Count("cacheReadInputTokens")} cache read, " +
                    $"{Count("cacheCreationInputTokens")} cache write ({Dollars((double?)model.Value["costUSD"] ?? 0)})", 12, "Sb.Muted");
                detail.Margin = new Thickness(12, 0, 0, 2);
                usage.Children.Add(detail);

                string Count(string key) => Tokens((long?)model.Value[key] ?? 0);
            }
        }

        private static string Dollars(double amount) => "$" + amount.ToString(amount > 0.5 ? "0.00" : "0.0000", CultureInfo.InvariantCulture);

        private static string Tokens(long count) => count < 1000 ? count.ToString(CultureInfo.InvariantCulture)
            : count < 1000000 ? (count / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "k"
            : (count / 1000000.0).ToString("0.0", CultureInfo.InvariantCulture) + "m";

        private static string Duration(double milliseconds)
        {
            var time = TimeSpan.FromMilliseconds(milliseconds);
            return time.TotalMinutes < 1 ? time.Seconds + "s" : time.TotalHours < 1 ? $"{time.Minutes}m {time.Seconds}s"
                : time.TotalDays < 1 ? $"{time.Hours}h {time.Minutes}m {time.Seconds}s" : $"{time.Days}d {time.Hours}h {time.Minutes}m";
        }

        // ---- What uses the limits ----

        private void ShowCauses(JObject behaviors, string period)
        {
            causes.Children.Clear();
            if (!HasCauses(behaviors?["day"]) && !HasCauses(behaviors?["week"])) return;
            Heading(causes, "What’s contributing to your limits usage?");
            var toggle = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            foreach (string item in new[] { "day", "week" })
            {
                var button = Ui.TextButton(item == "day" ? "Day" : "Week", () => ShowCauses(behaviors, item));
                button.FontSize = 12;
                button.Padding = new Thickness(10, 2, 10, 3);
                button.Margin = new Thickness(0, 0, 4, 0);
                if (item == period) button.SetResourceReference(Control.BackgroundProperty, "Sb.Hover");
                AutomationProperties.SetName(button, item + (item == period ? ", selected" : ""));
                toggle.Children.Add(button);
            }
            causes.Children.Add(toggle);
            causes.Children.Add(Ui.Label("Approximate · sessions on this machine only", 11, "Sb.Muted"));
            causes.Children.Add(Ui.Label("Last " + (period == "day" ? "24h" : "7d") + " · shares overlap", 11, "Sb.Muted"));

            var shown = behaviors[period] as JObject;
            if (!HasCauses(shown))
            {
                Note(causes, "Nothing over 10% in this period. Try the other period.");
                return;
            }
            var advice = Items(shown, "recommendations").ToList();
            foreach (var item in advice)
            {
                string detail = (string)item["detail"];
                Row(causes, (string)item["title"] + (string.IsNullOrEmpty(detail) ? "" : " · " + detail), Percent(item));
            }
            var messages = (shown["fix"] as JObject)?["messages"] as JArray;
            if (fix != null && advice.Count > 0 && messages?.Count > 0)
            {
                int count = (shown["fix"]["keys"] as JArray)?.Count ?? advice.Count;
                string text = count < advice.Count ? $"Fix {count} of {advice.Count}" : count == 1 ? "Fix this" : count == 2 ? "Fix both" : $"Fix all {count}";
                var button = Ui.TextButton(text, () =>
                {
                    close();
                    fix(string.Join("\n\n", messages.Select(message => (string)message)));
                });
                button.ToolTip = "Puts a request for Claude in the message box";
                button.HorizontalAlignment = HorizontalAlignment.Left;
                button.Margin = new Thickness(0, 4, 0, 4);
                causes.Children.Add(button);
            }
            Group("Skills", "skills", "/");
            Group("Subagents", "agents", "");
            Group("Plugins", "plugins", "");
            Group("MCP servers", "mcp_servers", "");

            void Group(string title, string key, string prefix)
            {
                var items = Items(shown, key).OrderByDescending(item => (double?)item["pct"] ?? 0).ToList();
                if (items.Count == 0) return;
                var name = Ui.Label(title);
                name.FontWeight = FontWeights.SemiBold;
                var head = Pair(name, Ui.Label("% of usage", 11, "Sb.Muted"));
                head.Margin = new Thickness(0, 8, 0, 2);
                causes.Children.Add(head);
                foreach (var item in items.Take(ShownItems)) Row(causes, prefix + (string)item["name"], Percent(item));
                if (items.Count > ShownItems) causes.Children.Add(Ui.Label($"… {items.Count - ShownItems} more", 11, "Sb.Muted"));
            }
        }

        private static IEnumerable<JToken> Items(JToken period, string key) => period?[key] as JArray ?? new JArray();

        private static bool HasCauses(JToken period) => period is JObject &&
            new[] { "recommendations", "skills", "agents", "plugins", "mcp_servers" }.Any(key => Items(period, key).Any());

        private static string Percent(JToken item) => Math.Round((double?)item["pct"] ?? 0) + "%";

        // ---- Building blocks ----

        private static StackPanel Section() => new StackPanel { Margin = new Thickness(0, 4, 0, 12) };

        /// <summary>Starts the section again with its heading.</summary>
        private static void Heading(StackPanel section, string text)
        {
            section.Children.Clear();
            var heading = Ui.Label(text.ToUpperInvariant(), 12, "Sb.Muted");
            heading.FontWeight = FontWeights.SemiBold;
            heading.Margin = new Thickness(0, 0, 0, 6);
            AutomationProperties.SetName(heading, text);
            section.Children.Add(heading);
        }

        private static void Note(StackPanel section, string text)
        {
            var note = Ui.Label(text, 13, "Sb.Muted");
            note.FontStyle = FontStyles.Italic;
            section.Children.Add(note);
        }

        private static void Row(StackPanel section, string label, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            var row = Pair(Ui.Label(label, 13, "Sb.Muted"), Ui.Label(value));
            row.Margin = new Thickness(0, 3, 0, 3);
            section.Children.Add(row);
        }

        private static DockPanel Pair(TextBlock left, TextBlock right)
        {
            var row = new DockPanel();
            left.Margin = new Thickness(0, 0, 12, 0);
            left.MaxWidth = 250;
            left.VerticalAlignment = VerticalAlignment.Top;
            right.TextAlignment = TextAlignment.Right;
            DockPanel.SetDock(left, Dock.Left);
            row.Children.Add(left);
            row.Children.Add(right);
            return row;
        }
    }
}
