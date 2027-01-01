using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace StudioBridge
{
    /// <summary>The files that Claude edited in a conversation, with their line counts.</summary>
    internal sealed class SessionChanges
    {
        internal sealed class FileChange
        {
            internal string Path { get; set; }
            internal int Added { get; set; }
            internal int Removed { get; set; }

            /// <summary>The content before Claude's first edit. Null if it is not known.</summary>
            internal string Original { get; set; }
        }

        private readonly Dictionary<string, FileChange> files = new Dictionary<string, FileChange>(StringComparer.OrdinalIgnoreCase);

        internal IEnumerable<FileChange> Files => files.Values.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase);
        internal int Count => files.Count;
        internal int Added => files.Values.Sum(file => file.Added);
        internal int Removed => files.Values.Sum(file => file.Removed);

        internal void Clear() => files.Clear();

        /// <summary>Adds a finished edit. The result says what really changed; without one, the request has to do.</summary>
        internal void Record(string tool, JObject input, JObject result)
        {
            string path = ToolInfo.FilePath(input);
            if (path == null) return;
            var lines = result?["structuredPatch"] is JArray patch && patch.Count > 0
                ? Diff.FromPatch(patch) : ToolInfo.Changes(tool, input) ?? new List<DiffLine>();
            if (!files.TryGetValue(path, out var file))
            {
                string original = (string)result?["type"] == "create" ? "" : (string)result?["originalFile"];
                files[path] = file = new FileChange { Path = path, Original = original };
            }
            file.Added += lines.Count(line => line.Sign == "+");
            file.Removed += lines.Count(line => line.Sign == "-");
        }
    }

    internal sealed class Bookmark
    {
        public string Id { get; set; }
        public string Text { get; set; }
    }

    /// <summary>Bookmarked replies of each conversation. They are kept on this computer only.</summary>
    internal static class Bookmarks
    {
        private static readonly string Store = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StudioBridge", "bookmarks.json");

        internal static List<Bookmark> Of(string chat) =>
            chat != null && Read().TryGetValue(chat, out var list) ? list : new List<Bookmark>();

        /// <summary>Adds the reply, or removes it if it is there already.</summary>
        internal static void Toggle(string chat, string id, string text)
        {
            var all = Read();
            if (!all.TryGetValue(chat, out var list)) all[chat] = list = new List<Bookmark>();
            if (list.RemoveAll(item => item.Id == id) == 0) list.Add(new Bookmark { Id = id, Text = Transcript.Shorten(Regex.Replace(text, "[*`#]+", "")) });
            if (list.Count == 0) all.Remove(chat);
            Directory.CreateDirectory(Path.GetDirectoryName(Store));
            File.WriteAllText(Store, JsonConvert.SerializeObject(all, Formatting.Indented));
        }

        private static Dictionary<string, List<Bookmark>> Read() => File.Exists(Store)
            ? JsonConvert.DeserializeObject<Dictionary<string, List<Bookmark>>>(File.ReadAllText(Store)) ?? new Dictionary<string, List<Bookmark>>()
            : new Dictionary<string, List<Bookmark>>();
    }
}
