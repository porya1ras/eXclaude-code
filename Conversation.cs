using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;

namespace StudioBridge
{
    internal sealed class Conversation : INotifyPropertyChanged
    {
        private static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StudioBridge", "Sessions");

        internal Guid? Id { get; private set; }
        internal List<ChatMessage> Messages { get; } = new List<ChatMessage>();
        private string title = "New conversation";
        public string Title => title;
        public event PropertyChangedEventHandler PropertyChanged;
        public override string ToString() => title;

        internal static IEnumerable<Conversation> History(string workspace)
        {
            if (!Directory.Exists(Folder)) yield break;
            var files = new DirectoryInfo(Folder).EnumerateFiles("*.session").OrderByDescending(f => f.LastWriteTimeUtc);
            foreach (var file in files)
            {
                if (!Guid.TryParse(Path.GetFileNameWithoutExtension(file.Name), out var id)) continue;
                if (!string.Equals(File.ReadAllText(file.FullName), workspace, StringComparison.OrdinalIgnoreCase)) continue;
                yield return new Conversation
                {
                    Id = id,
                    title = $"{file.LastWriteTime:g} · {id.ToString("N").Substring(0, 6)}"
                };
            }
        }

        internal void Remember(string workspace, Guid session, string question)
        {
            Id = session;
            if (title == "New conversation")
            {
                var line = question.Split('\n')[0].Trim();
                title = line.Length > 45 ? line.Substring(0, 45) + "…" : line;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
            }
            // The CLI owns the transcript. Only persist the association with the solution.
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, session.ToString("D") + ".session"), workspace, Encoding.UTF8);
        }
    }
}
