using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace StudioBridge
{
    internal sealed class SavedSession
    {
        internal string Id { get; set; }
        internal string Title { get; set; }
        internal DateTime Modified { get; set; }
    }

    /// <summary>Reads the sessions that Claude Code itself keeps, so a terminal session can continue here and the reverse.</summary>
    internal static class Transcript
    {
        private const int Edge = 96 * 1024;
        // Blocks that editors and the CLI add around what the person typed.
        private static readonly Regex Injected = new Regex(
            @"<(ide_selection|ide_opened_file|ide_diagnostics|ide_context|system-reminder|command-message|local-command-caveat)>.*?</\1>", RegexOptions.Singleline);

        internal static string Folder(string workspace)
        {
            var root = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrEmpty(root)) root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            return Path.Combine(root, "projects", Regex.Replace(workspace, "[^a-zA-Z0-9]", "-"));
        }

        internal static List<SavedSession> List(string workspace, int limit = 60)
        {
            var result = new List<SavedSession>();
            var folder = new DirectoryInfo(Folder(workspace));
            if (!folder.Exists) return result;
            foreach (var file in folder.EnumerateFiles("*.jsonl").OrderByDescending(f => f.LastWriteTimeUtc))
            {
                string id = Path.GetFileNameWithoutExtension(file.Name);
                if (!Guid.TryParse(id, out _)) continue;
                string title = Title(file.FullName);
                if (title == null) continue;
                result.Add(new SavedSession { Id = id, Title = title, Modified = file.LastWriteTime });
                if (result.Count == limit) break;
            }
            return result;
        }

        internal static string Title(string workspace, string id) => Title(Path.Combine(Folder(workspace), id + ".jsonl"));

        private static string Title(string path)
        {
            try
            {
                string custom = null, generated = null, last = null, first = null;
                foreach (var line in Edges(path))
                {
                    if (line.IndexOf("-title\"", StringComparison.Ordinal) < 0 && line.IndexOf("\"last-prompt\"", StringComparison.Ordinal) < 0 &&
                        (first != null || line.IndexOf("\"type\":\"user\"", StringComparison.Ordinal) < 0)) continue;
                    var entry = ClaudeSession.Parse(line);
                    switch ((string)entry?["type"])
                    {
                        case "custom-title": custom = (string)entry["customTitle"] ?? custom; break;
                        case "ai-title": generated = (string)entry["aiTitle"] ?? generated; break;
                        case "last-prompt": last = (string)entry["lastPrompt"] ?? last; break;
                        case "user": if (IsShown(entry)) first = first ?? NullIfEmpty(UserText(entry["message"]?["content"])); break;
                    }
                }
                string title = NullIfEmpty(custom) ?? NullIfEmpty(generated) ?? first ?? NullIfEmpty(last);
                return title == null ? null : Shorten(title);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { return null; }
        }

        internal static string Shorten(string text)
        {
            string line = Regex.Replace(text, @"\s+", " ").Trim();
            return line.Length > 70 ? line.Substring(0, 70) + "…" : line;
        }

        private static string NullIfEmpty(string text) => string.IsNullOrWhiteSpace(text) ? null : text;

        /// <summary>Transcripts can be very large. The titles are near the start or the end.</summary>
        private static IEnumerable<string> Edges(string path)
        {
            using var stream = Open(path);
            if (stream.Length <= 2 * Edge)
            {
                foreach (var line in Chunk((int)stream.Length)) yield return line;
                yield break;
            }
            foreach (var line in Chunk(Edge)) yield return line;
            stream.Seek(-Edge, SeekOrigin.End);
            foreach (var line in Chunk(Edge)) yield return line;

            string[] Chunk(int size)
            {
                var bytes = new byte[size];
                int count = 0, read;
                while (count < size && (read = stream.Read(bytes, count, size - count)) > 0) count += read;
                return Encoding.UTF8.GetString(bytes, 0, count).Split('\n');
            }
        }

        private static FileStream Open(string path) =>
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        /// <summary>Returns the messages of the session's latest branch, oldest first.</summary>
        internal static List<JObject> Load(string workspace, string id)
        {
            var entries = new Dictionary<string, JObject>();
            JObject leaf = null;
            using (var reader = new StreamReader(Open(Path.Combine(Folder(workspace), id + ".jsonl")), Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.IndexOf("\"parentUuid\"", StringComparison.Ordinal) < 0) continue;
                    var entry = ClaudeSession.Parse(line);
                    string key = (string)entry?["uuid"];
                    if (key == null || (bool?)entry["isSidechain"] == true) continue;
                    string type = (string)entry["type"];
                    if (type != "user" && type != "assistant" && type != "system")
                        entry = new JObject { ["type"] = type, ["parentUuid"] = entry["parentUuid"] };
                    entries[key] = entry;
                    if (type == "user" || type == "assistant") leaf = entry;
                }
            }
            var result = new List<JObject>();
            var seen = new HashSet<string>();
            while (leaf != null)
            {
                if (IsShown(leaf)) result.Add(leaf);
                string parent = (string)leaf["parentUuid"] ?? (string)leaf["logicalParentUuid"];
                if (parent == null || !seen.Add(parent) || !entries.TryGetValue(parent, out leaf)) break;
            }
            result.Reverse();
            return result;
        }

        /// <summary>Returns the messages inside an agent of the session, oldest first.</summary>
        internal static List<JObject> LoadAgent(string workspace, string id, string agentId)
        {
            if (!Regex.IsMatch(agentId, "^[A-Za-z0-9_-]{1,128}$")) throw new ArgumentException("Invalid agent id.", nameof(agentId));
            var result = new List<JObject>();
            using var reader = new StreamReader(Open(Path.Combine(Folder(workspace), id, "subagents", "agent-" + agentId + ".jsonl")), Encoding.UTF8);
            string line;
            while ((line = reader.ReadLine()) != null)
                if (ClaudeSession.Parse(line) is JObject entry && IsShown(entry)) result.Add(entry);
            return result;
        }

        private static bool IsShown(JObject entry)
        {
            string type = (string)entry["type"];
            if (type == "system") return (string)entry["subtype"] == "compact_boundary";
            return (type == "user" || type == "assistant") && (bool?)entry["isMeta"] != true && (bool?)entry["isCompactSummary"] != true;
        }

        /// <summary>The text that the person typed, without what was added around it.</summary>
        internal static string UserText(JToken content)
        {
            string text = content is JArray blocks
                ? string.Join("\n", blocks.Where(block => (string)block["type"] == "text").Select(block => (string)block["text"]))
                : (string)content ?? "";
            text = Injected.Replace(text, "");
            var command = Regex.Match(text, @"<command-name>(.*?)</command-name>", RegexOptions.Singleline);
            if (command.Success)
            {
                var args = Regex.Match(text, @"<command-args>(.*?)</command-args>", RegexOptions.Singleline);
                text = command.Groups[1].Value.Trim() + " " + args.Groups[1].Value.Trim();
            }
            return text.Trim();
        }
    }
}
