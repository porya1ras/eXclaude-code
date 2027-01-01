using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// The callbacks go through the caller's synchronization context, and the write chain awaits only tasks of this class.
#pragma warning disable VSTHRD001, VSTHRD003

namespace StudioBridge
{
    internal sealed class SessionOptions
    {
        internal string Directory { get; set; }
        internal string Resume { get; set; }
        internal string Mode { get; set; }
        internal string Model { get; set; }
        internal string Effort { get; set; }

        /// <summary>For a process that only answers requests, such as signing in. It leaves no transcript.</summary>
        internal bool Temporary { get; set; }
    }

    /// <summary>
    /// One running Claude Code process. It stays open for the whole conversation: messages, permission requests
    /// and control requests travel as JSON lines over its standard input and output.
    /// </summary>
    internal sealed class ClaudeSession : IDisposable
    {
        private readonly Process process;
        private readonly SynchronizationContext context;
        private readonly Action<JObject> received;
        private readonly Action<string> exited;
        private readonly ConcurrentQueue<JObject> inbox = new ConcurrentQueue<JObject>();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JObject>> requests =
            new ConcurrentDictionary<string, TaskCompletionSource<JObject>>();
        private readonly object gate = new object();
        private Task writes = Task.CompletedTask;
        private int draining;
        private int nextRequest;
        private volatile bool disposed;
        private volatile bool ended;

        /// <summary>Starts Claude Code. Both callbacks run on the synchronization context of the caller.</summary>
        internal ClaudeSession(SessionOptions options, Action<JObject> received, Action<string> exited)
        {
            this.received = received;
            this.exited = exited;
            context = SynchronizationContext.Current ?? new SynchronizationContext();
            var args = new StringBuilder("-p --verbose --input-format stream-json --output-format stream-json" +
                " --include-partial-messages --permission-prompt-tool stdio");
            Add("--permission-mode", options.Mode);
            Add("--model", options.Model);
            Add("--effort", options.Effort);
            Add("--resume", options.Resume);
            if (options.Temporary) args.Append(" --no-session-persistence");
            process = Process.Start(new ProcessStartInfo(FindExecutable(), args.ToString())
            {
                WorkingDirectory = options.Directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }) ?? throw new InvalidOperationException("Could not launch Claude Code.");
            _ = Task.Run(ReadAsync);

            void Add(string name, string value)
            {
                if (string.IsNullOrEmpty(value)) return;
                if (value.IndexOfAny(new[] { '"', '\\', '\r', '\n' }) >= 0) throw new ArgumentException("Invalid value for " + name);
                args.Append(' ').Append(name).Append(" \"").Append(value).Append('"');
            }
        }

        internal static string FindExecutable()
        {
            var bundled = Path.Combine(Path.GetDirectoryName(typeof(ClaudeSession).Assembly.Location), "claude.exe");
            if (File.Exists(bundled)) return bundled;
            var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin",
                Path.DirectorySeparatorChar == '\\' ? "claude.exe" : "claude");
            if (File.Exists(installed)) return installed;
            throw new FileNotFoundException("claude.exe is missing. Reinstall eXclaude code or install Claude Code.", bundled);
        }

        /// <summary>Who is signed in on this computer, and how: loggedIn, authMethod, email, orgName and subscriptionType.</summary>
        internal static async Task<JObject> AuthStatusAsync(string directory)
        {
            var (_, output, error) = await RunAsync("auth status --json", directory).ConfigureAwait(false);
            return Parse(output) ?? throw new InvalidOperationException(error.Length > 0 ? error : "Claude Code did not say who is signed in.");
        }

        internal static async Task SignOutAsync()
        {
            var (code, output, error) = await RunAsync("auth logout", Home).ConfigureAwait(false);
            if (code != 0) throw new InvalidOperationException(error.Length > 0 ? error : output.Length > 0 ? output : "Could not sign out.");
        }

        internal static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        /// <summary>True if the message of Claude Code says that nobody is signed in.</summary>
        internal static bool IsSignedOut(string failure) =>
            Regex.IsMatch(failure, @"/login|auth login|not logged in|authenticat", RegexOptions.IgnoreCase);

        /// <summary>Runs one command of Claude Code to its end. Canceling stops it; what it wrote until then is still returned.</summary>
        internal static Task<(int Code, string Output, string Error)> RunAsync(string arguments, string directory,
            string input = null, int seconds = 30, CancellationToken token = default) => Task.Run(async () =>
        {
            using var command = Process.Start(new ProcessStartInfo(FindExecutable(), arguments)
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = input != null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }) ?? throw new InvalidOperationException("Could not launch Claude Code.");
            var output = command.StandardOutput.ReadToEndAsync();
            var error = command.StandardError.ReadToEndAsync();
            using var stop = token.Register(Kill);
            if (input != null) _ = SendAsync();
            try { await WithinAsync(Task.WhenAll(output, error), seconds).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                Kill();
                throw;
            }
            command.WaitForExit();
            return (command.ExitCode, (await output.ConfigureAwait(false)).Trim(), (await error.ConfigureAwait(false)).Trim());

            void Kill()
            {
                try { command.Kill(); }
                catch (Exception failure) when (failure is InvalidOperationException || failure is System.ComponentModel.Win32Exception) { }
            }
            async Task SendAsync()
            {
                try
                {
                    var bytes = Encoding.UTF8.GetBytes(input);
                    using var stream = command.StandardInput.BaseStream;
                    await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                }
                // The process has ended. Its output says why.
                catch (Exception failure) when (failure is IOException || failure is ObjectDisposedException || failure is InvalidOperationException) { }
            }
        });

        /// <summary>Waits for an answer, but not forever.</summary>
        internal static async Task<T> WithinAsync<T>(Task<T> answer, int seconds)
        {
            if (await Task.WhenAny(answer, Task.Delay(TimeSpan.FromSeconds(seconds))).ConfigureAwait(false) != answer)
                throw new TimeoutException("Claude Code did not answer in time.");
            return await answer.ConfigureAwait(false);
        }

        internal void SendUser(JArray content) => Write(new JObject
        {
            ["type"] = "user",
            ["message"] = new JObject { ["role"] = "user", ["content"] = content }
        });

        /// <summary>Sends a control request, such as interrupt or set_model, and returns the response body.</summary>
        internal async Task<JObject> RequestAsync(string subtype, params (string Name, JToken Value)[] values)
        {
            string id = "sb-" + Interlocked.Increment(ref nextRequest);
            var request = new JObject { ["subtype"] = subtype };
            foreach (var value in values) request[value.Name] = value.Value;
            var pending = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            requests[id] = pending;
            if (disposed) pending.TrySetCanceled();
            else if (ended) pending.TrySetException(new InvalidOperationException("Claude Code has stopped."));
            else Write(new JObject { ["type"] = "control_request", ["request_id"] = id, ["request"] = request });
            return await pending.Task;
        }

        internal void Respond(string requestId, JObject response) => Write(new JObject
        {
            ["type"] = "control_response",
            ["response"] = new JObject { ["subtype"] = "success", ["request_id"] = requestId, ["response"] = response }
        });

        internal void Refuse(string requestId, string error) => Write(new JObject
        {
            ["type"] = "control_response",
            ["response"] = new JObject { ["subtype"] = "error", ["request_id"] = requestId, ["error"] = error }
        });

        private void Write(JObject message)
        {
            var bytes = Encoding.UTF8.GetBytes(message.ToString(Formatting.None) + "\n");
            lock (gate) writes = WriteAfterAsync(writes, bytes);
        }

        private async Task WriteAfterAsync(Task previous, byte[] bytes)
        {
            await previous.ConfigureAwait(false);
            try
            {
                var stream = process.StandardInput.BaseStream;
                await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            // The process has ended. ReadAsync reports that.
            catch (Exception error) when (error is IOException || error is ObjectDisposedException || error is InvalidOperationException) { }
        }

        private async Task ReadAsync()
        {
            string failure = null;
            var errors = process.StandardError.ReadToEndAsync();
            try
            {
                string line;
                while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    var message = Parse(line);
                    if (message == null) continue;
                    if ((string)message["type"] == "control_response") Complete(message["response"] as JObject);
                    else
                    {
                        inbox.Enqueue(message);
                        if (Interlocked.Exchange(ref draining, 1) == 0) context.Post(_ => Drain(), null);
                    }
                }
                string detail = (await errors.ConfigureAwait(false)).Trim();
                process.WaitForExit();
                if (process.ExitCode != 0)
                    failure = detail.Length > 0 ? detail : $"Claude Code stopped unexpectedly (exit {process.ExitCode}).";
            }
            catch (Exception error) when (error is IOException || error is ObjectDisposedException || error is InvalidOperationException)
            {
                failure = error.Message;
            }
            ended = true;
            foreach (var pending in requests.Values)
                pending.TrySetException(new InvalidOperationException(failure ?? "Claude Code has stopped."));
            context.Post(_ =>
            {
                Drain();
                if (!disposed) exited(failure);
            }, null);
        }

        private void Drain()
        {
            Interlocked.Exchange(ref draining, 0);
            while (!disposed && inbox.TryDequeue(out var message)) received(message);
        }

        private void Complete(JObject response)
        {
            if (response == null || !requests.TryRemove((string)response["request_id"] ?? "", out var pending)) return;
            if ((string)response["subtype"] == "success") pending.TrySetResult(response["response"] as JObject ?? new JObject());
            else pending.TrySetException(new InvalidOperationException((string)response["error"] ?? "Claude Code refused the request."));
        }

        /// <summary>Parses one JSON line, keeping dates as the text they were. Returns null for anything else.</summary>
        internal static JObject Parse(string line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart()[0] != '{') return null;
            try
            {
                using var reader = new JsonTextReader(new StringReader(line)) { DateParseHandling = DateParseHandling.None, MaxDepth = 256 };
                return JObject.Load(reader);
            }
            catch (JsonException) { return null; }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (var pending in requests.Values) pending.TrySetCanceled();
            // Closing the input lets the CLI finish its transcript. Stop it only if it does not leave by itself.
            _ = Task.Run(async () =>
            {
                try
                {
                    Task last;
                    lock (gate) last = writes;
                    await Task.WhenAny(last, Task.Delay(1000)).ConfigureAwait(false);
                    process.StandardInput.Close();
                }
                catch (Exception error) when (error is IOException || error is InvalidOperationException) { }
                try
                {
                    if (!process.WaitForExit(4000)) process.Kill();
                }
                catch (Exception error) when (error is InvalidOperationException || error is System.ComponentModel.Win32Exception) { }
                process.Dispose();
            });
        }
    }
}
