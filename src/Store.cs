using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Goblin
{
    sealed class RootDir { public string Path { get; set; } public int Depth { get; set; } = 1; }
    sealed class Profile { public string Scheme { get; set; } public string Accent { get; set; } }
    sealed class HistItem { public string Shell { get; set; } public string Cwd { get; set; } public string Extra { get; set; } public string Prof { get; set; } public long T { get; set; } }
    // a saved launch: shell + folder + args, shown on NAV as a chip with its emoji and name; its own scheme/accent override the shell's
    sealed class Preset { public string Id { get; set; } public string Name { get; set; } public string Emoji { get; set; } public string Shell { get; set; } public string Dir { get; set; } public string Args { get; set; } public string Scheme { get; set; } public string Accent { get; set; } }

    sealed class State
    {
        public int[] Bounds { get; set; }
        public bool Max { get; set; }
        public int FontSize { get; set; } = 14;
        public string LastShell { get; set; } = "cc";
        public List<string> Recent { get; set; } = new List<string>();
        public Dictionary<string, long> Used { get; set; } = new Dictionary<string, long>();
        public List<HistItem> History { get; set; } = new List<HistItem>();
        public List<RootDir> Roots { get; set; } = new List<RootDir>();
        public string Claude { get; set; }
        public string Font { get; set; }
        public double LineHeight { get; set; } = 1.12;
        public bool WebGL { get; set; } = true;
        public double Opacity { get; set; } = 1;
        public string Backdrop { get; set; } = "clear";
        public string Cursor { get; set; } = "bar";
        public bool CursorBlink { get; set; } = true;
        public int Scrollback { get; set; } = 10000;
        public string Scheme { get; set; } = "DECK";
        public string Accent { get; set; }
        public string Ui { get; set; } = "DECK";
        public string UiAccent { get; set; }
        public bool Usage { get; set; } = true;        // plan usage readout (~/.claude.json)
        public bool TokenCounts { get; set; } = true;  // per-tab Claude token counts (transcripts)
        public bool Agents { get; set; } = true;       // per-tab Claude status and subagent tree (session files)
        public bool Rail { get; set; }                 // NAV as a left rail instead of a tab
        public bool RailOpen { get; set; } = true;     // the rail unfolded (else a column of icons)
        public Dictionary<string, Profile> Profiles { get; set; } = new Dictionary<string, Profile>();
        public List<Preset> Presets { get; set; } = new List<Preset>();
        public Dictionary<string, Dictionary<string, string>> Schemes { get; set; } = new Dictionary<string, Dictionary<string, string>>();

        // GOBLIN_PROFILE=x gives a separate window, state and webview profile (testing beside the daily one)
        public static readonly string Suffix = Environment.GetEnvironmentVariable("GOBLIN_PROFILE") is string pr && pr.Length > 0 ? "-" + pr : "";
        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Goblin" + Suffix);
        static string FilePath => Path.Combine(Dir, "state.json");
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static State Load()
        {
            try { if (File.Exists(FilePath)) return Json.Deserialize<State>(File.ReadAllText(FilePath)) ?? new State(); }
            catch { }
            return new State();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, Pretty(Json.Serialize(this)));
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
            }
            catch { }
        }

        public void Touch(string dir)
        {
            Recent.RemoveAll(d => string.Equals(d, dir, StringComparison.OrdinalIgnoreCase));
            Recent.Insert(0, dir);
            if (Recent.Count > 30) Recent.RemoveRange(30, Recent.Count - 30);
            Used[dir.ToLowerInvariant()] = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds;
            foreach (var k in Used.Keys.Where(k => !Recent.Any(r => r.ToLowerInvariant() == k)).ToList()) Used.Remove(k);
        }

        // launched folders, newest first, with when
        public List<object> RecentPlaces() => Recent.Where(Directory.Exists)
            .Select(p => (object)new Dictionary<string, object> { ["p"] = p, ["t"] = Used.TryGetValue(p.ToLowerInvariant(), out var t) ? t : 0L }).ToList();

        // hand-editable file: one key per line is enough
        static string Pretty(string json)
        {
            var sb = new StringBuilder(); int depth = 0; bool str = false, esc = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (str)
                {   // "E:\\" ends in an escaped backslash, not an escaped quote: track escapes, don't peek back
                    sb.Append(c);
                    if (esc) esc = false; else if (c == '\\') esc = true; else if (c == '"') str = false;
                    continue;
                }
                if (c == '"') { str = true; sb.Append(c); continue; }
                if (c == '{' || c == '[') { sb.Append(c).Append('\n').Append(' ', ++depth * 2); }
                else if (c == '}' || c == ']') { sb.Append('\n').Append(' ', --depth * 2).Append(c); }
                else if (c == ',') { sb.Append(",\n").Append(' ', depth * 2); }
                else if (c == ':') sb.Append(": ");
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }

    static class Places
    {
        // Folders Claude Code has worked in, newest first, read from its own transcripts.
        public static List<object> ClaudeProjects()
        {
            var list = new List<object>();
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");
            if (!Directory.Exists(root)) return list;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in new DirectoryInfo(root).EnumerateDirectories())
            {
                try
                {
                    var newest = dir.EnumerateFiles("*.jsonl").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                    if (newest == null) continue;
                    string cwd = ReadCwd(newest.FullName);
                    if (cwd == null || !Directory.Exists(cwd) || !seen.Add(cwd)) continue;
                    list.Add(new Dictionary<string, object> { ["p"] = cwd, ["t"] = Ms(newest.LastWriteTimeUtc), ["cc"] = true });
                }
                catch { }
            }
            return list.OrderByDescending(o => (long)((Dictionary<string, object>)o)["t"]).Take(60).ToList();
        }

        static string ReadCwd(string file)
        {
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs))
            {
                string line; int n = 0;
                while ((line = r.ReadLine()) != null && n++ < 80)
                {
                    int i = line.IndexOf("\"cwd\":\"", StringComparison.Ordinal);
                    if (i < 0) continue;
                    int start = i + 7, end = start;
                    var sb = new StringBuilder();
                    while (end < line.Length && line[end] != '"') { if (line[end] == '\\' && end + 1 < line.Length) end++; sb.Append(line[end]); end++; }
                    return sb.ToString();
                }
            }
            return null;
        }

        public static List<string> RootFolders(IEnumerable<RootDir> roots)
        {
            var list = new List<string>();
            foreach (var r in roots ?? Enumerable.Empty<RootDir>())
                if (!string.IsNullOrEmpty(r.Path) && Directory.Exists(r.Path)) Walk(r.Path, Math.Max(1, Math.Min(3, r.Depth)), list);
            return list;
        }

        static void Walk(string dir, int depth, List<string> into)
        {
            if (depth <= 0 || into.Count > 600) return;
            foreach (var d in Children(dir)) { into.Add(Path.Combine(dir, d)); Walk(Path.Combine(dir, d), depth - 1, into); }
        }

        public static List<string> Children(string dir)
        {
            var names = new List<string>();
            try
            {
                foreach (var d in new DirectoryInfo(dir).EnumerateDirectories())
                {
                    if ((d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    if (d.Name.StartsWith(".") || d.Name == "node_modules" || d.Name == "bin" || d.Name == "obj") continue;
                    names.Add(d.Name);
                    if (names.Count >= 300) break;
                }
            }
            catch { }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        // the branch (or short commit) checked out at dir; worktree is the main checkout's folder
        // when dir is inside a linked worktree (its .git is a file naming <main>/.git/worktrees/<n>)
        public static string GitBranch(string dir, out string worktree)
        {
            worktree = null;
            try
            {
                for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
                {
                    string git = Path.Combine(d.FullName, ".git");
                    if (File.Exists(git)) // worktree: "gitdir: <path>"
                    {
                        string t = File.ReadAllText(git).Trim();
                        if (t.StartsWith("gitdir:")) git = t.Substring(7).Trim(); else return null;
                        if (!Path.IsPathRooted(git)) git = Path.GetFullPath(Path.Combine(d.FullName, git));
                        var mt = System.Text.RegularExpressions.Regex.Match(git, @"^(.+)[\\/]\.git[\\/]worktrees[\\/][^\\/]+[\\/]?$");
                        if (mt.Success) worktree = mt.Groups[1].Value.Replace('/', '\\');
                    }
                    else if (!Directory.Exists(git)) continue;
                    string head = File.ReadAllText(Path.Combine(git, "HEAD")).Trim();
                    return head.StartsWith("ref: refs/heads/") ? head.Substring(16) : head.Substring(0, Math.Min(7, head.Length));
                }
            }
            catch { }
            return null;
        }

        static long Ms(DateTime utc) => (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;

        // installed fixed-pitch families: 'i' and 'W' runs measure the same
        public static List<string> MonoFonts()
        {
            var list = new List<string>();
            using (var col = new System.Drawing.Text.InstalledFontCollection())
                foreach (var fam in col.Families)
                {
                    try
                    {
                        if (fam.Name.StartsWith("@") || !fam.IsStyleAvailable(System.Drawing.FontStyle.Regular)) continue;
                        using (var f = new System.Drawing.Font(fam, 12))
                        {
                            var fl = System.Windows.Forms.TextFormatFlags.NoPadding;
                            int a = System.Windows.Forms.TextRenderer.MeasureText("iiiiiiiiii", f, System.Drawing.Size.Empty, fl).Width;
                            int b = System.Windows.Forms.TextRenderer.MeasureText("WWWWWWWWWW", f, System.Drawing.Size.Empty, fl).Width;
                            int c = System.Windows.Forms.TextRenderer.MeasureText("0000000000", f, System.Drawing.Size.Empty, fl).Width;
                            if (a > 20 && Math.Abs(a - b) <= 1 && Math.Abs(a - c) <= 1) list.Add(fam.Name);
                        }
                    }
                    catch { }
                }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }
    }
}
