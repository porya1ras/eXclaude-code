using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Newtonsoft.Json.Linq;

namespace StudioBridge
{
    /// <summary>Signs in to Claude Code inside the panel: choose a method, continue in the browser, and paste a code if it asks for one.</summary>
    internal sealed class SignInView : ScrollViewer, IDisposable
    {
        private const string ProviderGuide = "https://code.claude.com/docs/en/vs-code#use-third-party-providers";
        private readonly StackPanel column = new StackPanel { MaxWidth = 400, Margin = new Thickness(24, 24, 24, 24), VerticalAlignment = VerticalAlignment.Center };
        private readonly Action signedIn;
        private readonly Action cancel;
        private ClaudeSession process;

        /// <summary>Shows the methods. Without a cancel action there is nothing to go back to, so the button is left out.</summary>
        internal SignInView(Action signedIn, Action cancel)
        {
            this.signedIn = signedIn;
            this.cancel = cancel;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            Focusable = false;
            SetResourceReference(BackgroundProperty, "Sb.Back");
            Content = column;
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape || !InProgress && cancel == null) return;
                e.Handled = true;
                if (InProgress) Back();
                else cancel();
            };
            ShowMethods(null);
        }

        internal bool InProgress => process != null;

        public void Dispose()
        {
            process?.Dispose();
            process = null;
        }

        private void Back()
        {
            Dispose();
            ShowMethods(null);
        }

        // ---- Steps ----

        private void ShowMethods(string error)
        {
            Begin();
            Text("Claude Code can be used with your Claude subscription or billed based on API usage through your Console account.", 13, "Sb.Body", 12);
            if (error != null) Problem(error);
            Text("How do you want to sign in?", 13, "Sb.Body", 16);
            Method("Claude.ai Subscription", "Use your Claude subscription (Individual, Team, or Enterprise)", () => Start(true), "Sb.Primary");
            Method("Anthropic Console", "Pay for API usage. Creates an API key in your organization’s Claude Code workspace.", () => Start(false));
            Method("Bedrock, Foundry, or Vertex ↗", "Instructions on how to use API keys or third-party providers.", () => Ui.Browse(ProviderGuide));
            if (cancel != null) Wide("Cancel", cancel, 16);
        }

        private void ShowWaiting()
        {
            Begin();
            Text("Signing in…", 13, "Sb.Body", 16);
            Wide("Back", Back, 16);
        }

        private void ShowBrowser(string address)
        {
            Begin();
            Text("Continue in browser", 15, "Sb.Text", 16).FontWeight = FontWeights.SemiBold;
            Text("If the browser didn’t open, or shows a connection error for localhost, visit this URL:", 13, "Sb.Body", 8);
            var link = new TextBox { Text = address, IsReadOnly = true, Padding = new Thickness(8, 5, 8, 6), FontFamily = PanelTheme.CodeFont, FontSize = 12 };
            AutomationProperties.SetName(link, "Sign-in URL");
            link.GotKeyboardFocus += (s, e) => link.SelectAll();
            Button copy = null;
            copy = Ui.IconButton("copy", "Copy to clipboard", () => Ui.Copy(address, done => copy.Content = Icons.Create(done ? "check" : "copy")));
            copy.Margin = new Thickness(0, 0, 3, 0);
            var row = new DockPanel();
            DockPanel.SetDock(copy, Dock.Right);
            row.Children.Add(copy);
            row.Children.Add(link);
            Add(Ui.Box(row, "Sb.Input"), 6);

            Text("Then paste the code it shows you:", 13, "Sb.Body", 14);
            var code = new TextBox { Padding = new Thickness(8, 5, 8, 6), FontFamily = PanelTheme.CodeFont, FontSize = 12 };
            AutomationProperties.SetName(code, "Authorization code");
            Add(Ui.Box(code, "Sb.Input"), 6);
            var problem = Text("", 12, "Sb.Error", 6);
            AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Assertive);
            problem.Visibility = Visibility.Collapsed;
            var submit = Wide("Continue", Submit, 8, "Sb.Primary");
            submit.IsEnabled = false;
            code.TextChanged += (s, e) =>
            {
                submit.IsEnabled = code.Text.Trim().Length > 0;
                if (code.Text.Length > 0) problem.Visibility = Visibility.Collapsed;
            };
            code.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter || !submit.IsEnabled) return;
                e.Handled = true;
                Submit();
            };
            Wide("Back", Back, 8);
            if (cancel != null) Wide("Cancel", cancel, 8);
            code.Loaded += (s, e) => code.Focus();

            void Submit()
            {
                string pasted = code.Text.Trim(), wrong = Check(pasted, address);
                if (wrong != null)
                {
                    code.Clear();
                    problem.Text = wrong;
                    problem.Visibility = Visibility.Visible;
                    code.Focus();
                    return;
                }
                var parts = Clean(pasted).Split(new[] { '#' }, 2);
                var current = process;
                ShowWaiting();
                // The request that waits for the end of the sign-in reports a code that is refused.
                _ = current?.RequestAsync("claude_oauth_callback", ("authorizationCode", parts[0]), ("state", parts.Length > 1 ? parts[1] : ""))
                    .ContinueWith(task => task.Exception, TaskScheduler.Default);
            }
        }

        // ---- The sign-in itself ----

#pragma warning disable VSTHRD100 // It catches every exception itself.
        private async void Start(bool subscription)
#pragma warning restore VSTHRD100
        {
            ClaudeSession own = null;
            try
            {
                // A process of its own: the folder need not be trusted yet, and a running chat is left alone.
                process = own = new ClaudeSession(new SessionOptions { Directory = ClaudeSession.Home, Temporary = true }, message => { }, failure => { });
                ShowWaiting();
                await ClaudeSession.WithinAsync(own.RequestAsync("initialize"), 60);
                var addresses = await ClaudeSession.WithinAsync(own.RequestAsync("claude_authenticate", ("loginWithClaudeAi", subscription)), 60);
                if (process != own) return;
                string manual = (string)addresses["manualUrl"], automatic = (string)addresses["automaticUrl"];
                if (manual == null) throw new InvalidOperationException("This Claude Code is too old to sign in here. Update it, then try again.");
                var finished = own.RequestAsync("claude_oauth_wait_for_completion");
                ShowBrowser(manual);
                // If this fails, the address is on the screen.
                Ui.Browse(automatic ?? manual);
                await finished;
                if (process != own) return;
                Dispose();
                signedIn();
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (process != own) return;
                Dispose();
                ShowMethods(Explain(error.Message));
            }
        }

        private static string Explain(string error) => Regex.IsMatch(error,
            @"^$|socket hang up|\bE(?:CONN(?:REFUSED|RESET|ABORTED)|TIMEDOUT|NOTFOUND|AI_AGAIN|HOSTUNREACH|NETUNREACH)\b|^Network Error$|^timeout of \d+ms exceeded$")
            ? "Couldn’t reach the sign-in server" + (error.Length > 0 ? " (" + error + ")" : "") + ". Check your network connection, then try again." : error;

        private static string Clean(string code) => Regex.Replace(code, "[^A-Za-z0-9_#-]", "");

        /// <summary>Says what is wrong with a pasted code, or null if it may be right.</summary>
        internal static string Check(string pasted, string address)
        {
            if (Regex.IsMatch(pasted, @"https?://(localhost|127\.0\.0\.1|\[::1\])[:/]", RegexOptions.IgnoreCase))
                return "That’s the address of a page, not the code. Open the URL above in your browser, and paste the code it shows.";
            if (Regex.IsMatch(pasted, @"https?://|/magic-link#", RegexOptions.IgnoreCase))
                return "That’s a web address, not the code. If it’s a sign-in link, open it in your browser. If a page then shows a code, paste it here.";
            string code = Clean(pasted);
            if (Regex.IsMatch(code.Replace("-", ""), "^[0-9]{4,10}$"))
                return "That looks like a verification code. Enter it in your browser, on the page that asks for it. If a page then shows a longer code, paste it here.";
            string expected = Clean(Uri.UnescapeDataString(Regex.Match(address, "[?&]state=([^&#]*)").Groups[1].Value)).Replace("#", "");
            var parts = code.Split('#');
            string state = parts.Length > 1 ? parts[1] : "";
            if (parts[0].Length == 0 || parts[0] == expected || state.Length == 0 && Regex.IsMatch(pasted, @"\S\s+\S"))
                return "That doesn’t look like the full code. Copy all of it, including the # in the middle.";
            if (!expected.StartsWith(state, StringComparison.Ordinal) && !state.StartsWith(expected, StringComparison.Ordinal))
                return "That code looks like it’s from another sign-in attempt. Open the URL above in your browser, and paste the code it shows.";
            return null;
        }

        // ---- Building blocks ----

        private void Begin()
        {
            column.Children.Clear();
            var mark = Text("✻", 30, "Sb.Accent", 0);
            var title = Text("Claude Code", 17, "Sb.Text", 0);
            title.FontWeight = FontWeights.SemiBold;
            mark.TextAlignment = title.TextAlignment = TextAlignment.Center;
        }

        private TextBlock Text(string text, double size, string color, double top)
        {
            var label = Ui.Label(text, size, color);
            Add(label, top);
            return label;
        }

        private void Problem(string text)
        {
            var box = new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap };
            box.SetResourceReference(Control.ForegroundProperty, "Sb.Error");
            AutomationProperties.SetLiveSetting(box, AutomationLiveSetting.Assertive);
            Add(box, 12);
        }

        private void Method(string name, string detail, Action run, string style = null)
        {
            Wide(name, run, 12, style);
            var note = Text(detail, 11, "Sb.Muted", 4);
            note.TextAlignment = TextAlignment.Center;
        }

        private Button Wide(string text, Action run, double top, string style = null)
        {
            var button = Ui.TextButton(text, run, style);
            button.Padding = new Thickness(10, 6, 10, 7);
            Add(button, top);
            return button;
        }

        private void Add(FrameworkElement view, double top)
        {
            view.Margin = new Thickness(0, top, 0, 0);
            column.Children.Add(view);
        }
    }
}
