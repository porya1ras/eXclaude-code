using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace StudioBridge
{
    /// <summary>A session that runs, or ran, on claude.ai/code.</summary>
    internal sealed class CloudSession
    {
        internal string Id { get; set; }
        internal string Title { get; set; }
        internal DateTime Modified { get; set; }
        internal string Status { get; set; }
        internal bool Archived { get; set; }

        /// <summary>The repository as owner/name, or null.</summary>
        internal string Repository { get; set; }
        internal string Branch { get; set; }
        internal string WebAddress => CloudSessions.Home + "/" + Uri.EscapeDataString(Id);
    }

    /// <summary>Why cloud sessions could not be read, in words for the person.</summary>
    internal sealed class CloudSessionsException : Exception
    {
        internal bool CanRetry { get; }
        internal bool NeedsSignIn { get; }

        internal CloudSessionsException(string message, bool canRetry = true, bool needsSignIn = false) : base(message)
        {
            CanRetry = canRetry;
            NeedsSignIn = needsSignIn;
        }
    }

    /// <summary>
    /// Lists cloud sessions and copies them to this computer. Claude Code does the reading with its own sign-in, so no
    /// token passes through here. A copy is an ordinary transcript, which the CLI can resume.
    /// </summary>
    internal static class CloudSessions
    {
        internal const string Home = "https://claude.ai/code";
        private const int MaxPages = 500, MaxEntries = 100000;

        /// <summary>The sessions of the repository in the folder, newest first. Without a repository, all of them.</summary>
        internal static async Task<List<CloudSession>> ListAsync(ClaudeSession reader, string folder)
        {
            var repository = Task.Run(() => Repository(folder));
            var copied = Task.Run(() => Copies(folder));
            var answer = await ReadAsync(reader, "list_cloud_sessions", ("user_initiated", true));
            string here = await repository;
            var known = await copied;
            return (answer["sessions"] as JArray ?? throw Unreadable()).OfType<JObject>()
                .Select(item => Session(item, here))
                .Where(item => item != null && !known.ContainsKey(item.Id) && (here == null || Same(item.Repository, here)))
                .OrderByDescending(item => item.Modified).ToList();
        }

        private static CloudSession Session(JObject item, string here)
        {
            string id = (string)item["id"];
            if (string.IsNullOrEmpty(id)) return null;
            string main = Name(item["repository"]);
            string match = new[] { main }.Concat((item["other_repositories"] as JArray ?? new JArray()).Select(Name))
                .FirstOrDefault(name => name != null && Same(name, here)) ?? main;
            string title = (string)item["title"];
            DateTime.TryParse((string)item["last_event_at"] ?? (string)item["updated_at"], CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var modified);
            return new CloudSession
            {
                Id = id,
                Title = string.IsNullOrWhiteSpace(title) ? "Untitled" : Transcript.Shorten(title),
                Modified = modified,
                Status = (string)item["status"],
                Archived = (string)item["status"] == "archived",
                Repository = match,
                Branch = match == main ? (string)item["branch"] : null
            };

            string Name(JToken value) => value is JObject found && (string)found["owner"] != null ? (string)found["owner"] + "/" + (string)found["name"] : null;
        }

        /// <summary>Saves the session as a transcript of the folder, unless that was done before, and returns its local id.</summary>
        internal static async Task<SavedSession> CopyAsync(ClaudeSession reader, string folder, CloudSession cloud)
        {
            var known = await Task.Run(() => Copies(folder));
            if (!known.TryGetValue(cloud.Id, out string local))
            {
                var details = await ReadAsync(reader, "get_cloud_session", ("session_id", cloud.Id));
                string title = (string)details["title"];
                if (!string.IsNullOrWhiteSpace(title)) cloud.Title = Transcript.Shorten(title);
                cloud.Branch = (string)details["branch"] ?? cloud.Branch;
                var entries = await ReadTranscriptAsync(reader, cloud.Id);
                local = Guid.NewGuid().ToString();
                await Task.Run(() => Save(folder, local, cloud, entries));
            }
            return new SavedSession { Id = local, Title = cloud.Title, Modified = DateTime.Now };
        }

        private static async Task<List<JObject>> ReadTranscriptAsync(ClaudeSession reader, string id)
        {
            var entries = new List<JObject>();
            string cursor = null;
            for (int page = 0; page < MaxPages && entries.Count < MaxEntries; page++)
            {
                var values = new List<(string, JToken)> { ("session_id", id), ("limit", 1000) };
                if (cursor != null) values.Add(("cursor", cursor));
                var answer = await ReadAsync(reader, "get_cloud_session_transcript", values.ToArray());
                entries.AddRange((answer["entries"] as JArray ?? throw Unreadable()).OfType<JObject>());
                cursor = (string)answer["next_cursor"];
                if (string.IsNullOrEmpty(cursor)) return entries;
            }
            throw new CloudSessionsException("That session is too long to open here. Continue it on claude.ai.", false);
        }

        // ---- Requests ----

        private static async Task<JObject> ReadAsync(ClaudeSession reader, string subtype, params (string Name, JToken Value)[] values)
        {
            foreach (int pause in new[] { 2000, 4000, 0 })
            {
                JObject answer;
                try { answer = await ClaudeSession.WithinAsync(reader.RequestAsync(subtype, values), 60); }
                catch (TimeoutException) { throw new CloudSessionsException("Cloud sessions could not be read right now. Try again in a moment."); }
                catch (InvalidOperationException error)
                {
                    throw error.Message.IndexOf("subtype", StringComparison.OrdinalIgnoreCase) >= 0
                        ? new CloudSessionsException("Cloud sessions need a newer Claude Code. Update it, then try again.")
                        : new CloudSessionsException(error.Message);
                }
                if ((string)answer["status"] == "ok") return answer;
                string reason = (string)answer["reason"];
                if (reason != "temporarily_unavailable" || pause == 0) throw Refusal(subtype, reason);
                await Task.Delay(pause);
            }
            throw Unreadable();
        }

        private static CloudSessionsException Unreadable() => new CloudSessionsException("Cloud sessions could not be read.");

        private static CloudSessionsException Refusal(string subtype, string reason)
        {
            switch (reason)
            {
                case "temporarily_unavailable": return new CloudSessionsException("Cloud sessions could not be read right now. Try again in a moment.");
                case "not_signed_in": return new CloudSessionsException("Cloud sessions need a sign-in with a Claude account.", true, true);
                case "sign_in_expired": return new CloudSessionsException("Your sign-in was not accepted. Sign in again.", true, true);
                case "provider": return new CloudSessionsException("Cloud sessions aren’t available with this API provider. They need Claude Code to use a Claude account.", false);
                case "nonessential_traffic":
                    return new CloudSessionsException("Cloud sessions are unavailable while CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC is set. Open them on claude.ai/code.", false);
                case "policy": return new CloudSessionsException("Cloud sessions aren’t available under your organization’s policy.", false);
                case "policy_unverified":
                    return new CloudSessionsException("Your organization’s policy could not be checked, so cloud sessions are unavailable. Try again. " +
                        "If it keeps happening, a proxy or gateway on your network may be blocking the check.");
                case "forbidden":
                    return new CloudSessionsException(subtype == "get_cloud_session_transcript"
                        ? "That session isn’t allowed to open here. Continue it on claude.ai, or where it was started."
                        : "The service did not allow this sign-in to read cloud sessions from this computer. Open them on claude.ai/code.", false);
                case "not_found": return new CloudSessionsException("That cloud session was not found for this sign-in.");
                case "started_by_session":
                    return new CloudSessionsException("Cloud sessions cannot be read from Visual Studio when a Claude Code session started it. Start Visual Studio yourself and try again.", false);
                default: return Unreadable();
            }
        }

        // ---- Repository ----

        private static bool Same(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

        private static string Repository(string folder)
        {
            try
            {
                using var git = Process.Start(new ProcessStartInfo("git", "-c core.fsmonitor=false remote get-url origin")
                {
                    WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                });
                git.BeginErrorReadLine();
                string address = git.StandardOutput.ReadToEnd();
                git.WaitForExit();
                return git.ExitCode == 0 ? ParseRepository(address) : null;
            }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }

        /// <summary>The owner/name of a GitHub address, or null for other hosts, which cloud sessions do not use.</summary>
        internal static string ParseRepository(string address)
        {
            var match = Regex.Match(address.Trim(), @"^(?:[a-z+]+://)?(?:[^@/]+@)?([^/:]+)(?::\d+)?[/:]([^/]+)/([^/]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase);
            return match.Success && Regex.IsMatch(match.Groups[1].Value, @"(^|[.-])(github|ghe)\b", RegexOptions.IgnoreCase)
                ? match.Groups[2].Value + "/" + match.Groups[3].Value : null;
        }

        // ---- Copies ----

        /// <summary>The cloud sessions that the folder already has a copy of, each with the id of the copy.</summary>
        private static Dictionary<string, string> Copies(string folder)
        {
            var result = new Dictionary<string, string>();
            var directory = new DirectoryInfo(Transcript.Folder(folder));
            if (!directory.Exists) return result;
            foreach (var file in directory.EnumerateFiles("*.jsonl").OrderBy(item => item.LastWriteTimeUtc))
            {
                try
                {
                    // The mark is the first line, here and in the extension for VS Code.
                    using var text = new StreamReader(new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                    var start = new char[2048];
                    string line = new string(start, 0, text.ReadBlock(start, 0, start.Length)).Split('\n')[0];
                    if (line.IndexOf("\"teleported-from\"", StringComparison.Ordinal) < 0) continue;
                    if ((string)ClaudeSession.Parse(line)?["remoteSessionId"] is string id) result[id] = Path.GetFileNameWithoutExtension(file.Name);
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
            }
            return result;
        }

        private static void Save(string folder, string id, CloudSession cloud, List<JObject> entries)
        {
            var rows = Convert(entries, id, folder);
            if (!rows.Any(row => (string)row["type"] == "user" || (string)row["type"] == "assistant"))
                throw new CloudSessionsException("That cloud session has no messages to open here yet. Open it on claude.ai, or try again later.");
            var mark = new JObject
            {
                ["type"] = "teleported-from", ["remoteSessionId"] = cloud.Id, ["branch"] = cloud.Branch, ["messageCount"] = rows.Count,
                ["savedAt"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
            };
            var title = new JObject { ["type"] = "ai-title", ["sessionId"] = id, ["aiTitle"] = cloud.Title };
            string target = Path.Combine(Transcript.Folder(folder), id + ".jsonl"), draft = target + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.WriteAllText(draft, string.Concat(new[] { mark, title }.Concat(rows).Concat(new[] { mark }).Select(row => row.ToString(Formatting.None) + "\n")), new UTF8Encoding(false));
            File.Move(draft, target);
        }

        /// <summary>Turns the entries of a cloud transcript into one line of messages that belongs to the local session.</summary>
        internal static List<JObject> Convert(List<JObject> entries, string id, string folder)
        {
            var result = new List<JObject>();
            string parent = null;
            foreach (var entry in Current(entries))
            {
                string type = (string)entry["type"];
                bool queued = type == "attachment" && (string)entry.SelectToken("attachment.type") == "queued_command" && (bool?)entry.SelectToken("attachment.isMeta") != true;
                if (!queued && (type != "user" && type != "assistant" || !(entry["message"] is JObject))) continue;
                var row = new JObject
                {
                    ["type"] = type, ["uuid"] = entry["uuid"], ["parentUuid"] = parent, ["sessionId"] = id,
                    ["timestamp"] = entry["timestamp"] ?? DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                    ["cwd"] = folder, ["userType"] = "unknown", ["version"] = "1.0", ["isSidechain"] = false, ["remoteSourced"] = true
                };
                foreach (string key in new[] { "message", "attachment", "isMeta", "isCompactSummary", "origin", "requestId", "isApiErrorMessage", "error" })
                    if (entry[key] != null) row[key] = entry[key];
                result.Add(row);
                parent = (string)entry["uuid"];
            }
            return result;
        }

        /// <summary>The entries that still count, in order: those that lead to the last message, without what a rewind left behind.</summary>
        private static IEnumerable<JObject> Current(List<JObject> entries)
        {
            var rows = new List<JObject>();
            var places = new Dictionary<string, int>();
            foreach (var entry in entries)
            {
                string key = (string)entry["uuid"];
                if (key == null || (bool?)entry["isSidechain"] == true || places.ContainsKey(key)) continue;
                places[key] = rows.Count;
                rows.Add(entry);
            }
            int at = rows.FindLastIndex(row => (string)row["type"] == "user" || (string)row["type"] == "assistant");
            var kept = new HashSet<int>();
            // After a compaction the link to the earlier entries can be missing. They stay then. Before a real first message they are left over from a rewind.
            int linked = 0;
            while (at >= 0 && kept.Add(at))
            {
                string parent = Parent(rows[at]);
                linked = parent != null || (string)rows[at]["type"] == "system" ? at : 0;
                at = parent != null && places.TryGetValue(parent, out int next) ? next : -1;
            }
            for (int index = 0; index < rows.Count; index++)
            {
                // Tools that ran side by side each answer their own request, so only one of the answers leads on to the next message.
                bool answers = (string)rows[index]["type"] == "user" && Parent(rows[index]) is string asked && places.TryGetValue(asked, out int place) &&
                    kept.Contains(place) && (rows[index].SelectToken("message.content") as JArray)?.Any(block => (string)block["type"] == "tool_result") == true;
                if (index < linked || kept.Contains(index) || answers) yield return rows[index];
            }
        }

        private static string Parent(JObject row) => (string)row["parentUuid"] ?? (string)row["logicalParentUuid"];
    }
}
