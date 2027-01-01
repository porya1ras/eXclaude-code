using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace StudioBridge
{
    internal static class Workspace
    {
        private static readonly string TrustFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StudioBridge", "trusted-folders.txt");
        private static readonly HashSet<string> Skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".vs", ".idea", "bin", "obj", "node_modules", "packages", "TestResults"
        };

        // Project settings can define hooks and MCP servers, which run programs. Print mode does not ask about that, so the panel does.
        internal static bool IsTrusted(string folder) =>
            File.Exists(TrustFile) && File.ReadAllLines(TrustFile).Contains(folder, StringComparer.OrdinalIgnoreCase);

        internal static void Trust(string folder)
        {
            if (IsTrusted(folder)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(TrustFile));
            File.AppendAllLines(TrustFile, new[] { folder });
        }

        /// <summary>Workspace files as relative paths with forward slashes. Respects .gitignore when Git is available.</summary>
        internal static List<string> Files(string folder, int limit = 20000)
        {
            return FromGit(folder, limit) ?? Walk(folder, limit);
        }

        private static List<string> FromGit(string folder, int limit)
        {
            try
            {
                using var git = Process.Start(new ProcessStartInfo("git", "-c core.fsmonitor=false -c core.quotepath=false ls-files -co --exclude-standard")
                {
                    WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
                });
                git.BeginErrorReadLine();
                var files = new List<string>();
                string line;
                while (files.Count < limit && (line = git.StandardOutput.ReadLine()) != null) files.Add(line);
                if (files.Count == limit)
                {
                    try { git.Kill(); }
                    catch (InvalidOperationException) { }
                    return files;
                }
                git.WaitForExit();
                return git.ExitCode == 0 ? files : null;
            }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }

        private static List<string> Walk(string folder, int limit)
        {
            var files = new List<string>();
            var open = new Queue<string>();
            open.Enqueue(folder);
            while (open.Count > 0 && files.Count < limit)
            {
                string current = open.Dequeue();
                try
                {
                    foreach (var file in Directory.EnumerateFiles(current)) files.Add(Relative(folder, file));
                    foreach (var child in new DirectoryInfo(current).EnumerateDirectories())
                    {
                        if (!Skipped.Contains(child.Name) && (child.Attributes & FileAttributes.ReparsePoint) == 0) open.Enqueue(child.FullName);
                    }
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
            }
            return files;
        }

        /// <summary>The path relative to the folder, or the full path if the file is elsewhere.</summary>
        internal static string Relative(string folder, string file)
        {
            if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(file)) return file;
            string root = folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (string.Equals(file.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, root, StringComparison.OrdinalIgnoreCase)) return ".";
            return file.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? file.Substring(root.Length).Replace('\\', '/') : file;
        }

        internal static string Mention(string folder, string file, int startLine = 0, int endLine = 0)
        {
            string path = Relative(folder, file);
            string lines = startLine > 0 ? "#L" + startLine + (endLine > startLine ? "-" + endLine : "") : "";
            return path.Contains(" ") ? "@\"" + path + lines + "\"" : "@" + path + lines;
        }
    }
}
