using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Goblin
{
    // A tab's Claude Code token counts, read passively from Claude Code's own files: nothing is
    // configured, launched or injected. ~/.claude/sessions/<pid>.json ties a process in the tab's
    // job to its session; the session transcript (and its subagents/*.jsonl) carries each API
    // response's usage. Works the same on a plan, an API key, Bedrock or Vertex. Both formats are
    // internal to Claude Code, so anything unexpected reads as no data, never an error.
    sealed class Tokens
    {
        // tabs never inherit CLAUDE_CONFIG_DIR (Program strips CLAUDE*), so theirs is ~/.claude;
        // GOBLIN_CLAUDE_HOME points tests at a fake one
        static readonly string Home = Environment.GetEnvironmentVariable("GOBLIN_CLAUDE_HOME") is string d && d.Length > 0
            ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

        readonly DateTime since;   // only responses after the tab started count (a --resume brings old ones)
        readonly object gate = new object();
        readonly Dictionary<string, long> offsets = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> seen = new HashSet<string>(); // one response is split over several lines
        readonly Dictionary<string, string> transcripts = new Dictionary<string, string>();
        readonly Dictionary<string, DateTime> lookedAt = new Dictionary<string, DateTime>();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        long inp, outp, cacheW, cacheR, ctx; int msgs; string session;
        int busy;

        public Tokens(DateTime startedUtc) { since = startedUtc; }

        public object Snapshot()
        {
            lock (gate) return msgs == 0 ? null : new { inp, outp, cw = cacheW, cr = cacheR, ctx, msgs };
        }

        // called on the stats tick with the pids in the tab's job; the reading runs off the UI thread
        public void Poll(IEnumerable<int> pids)
        {
            if (Interlocked.Exchange(ref busy, 1) == 1) return;
            var list = pids.ToList();
            System.Threading.Tasks.Task.Run(() =>
            {
                try { Read(list); } catch { }
                finally { Interlocked.Exchange(ref busy, 0); }
            });
        }

        void Read(List<int> pids)
        {
            string sid = null, cwd = null;
            foreach (int pid in pids)
            {
                string f = Path.Combine(Home, "sessions", pid + ".json");
                if (!File.Exists(f)) continue;
                var d = json.Deserialize<Dictionary<string, object>>(ReadShared(f));
                // a leftover file from an earlier process that had the same pid started before this tab
                if (d.TryGetValue("startedAt", out var st) && st != null && Epoch(Convert.ToInt64(st)) < since.AddSeconds(-10)) continue;
                sid = d.TryGetValue("sessionId", out var s) ? s as string : null;
                cwd = d.TryGetValue("cwd", out var c) ? c as string : null;
                if (sid != null) break;
            }
            if (sid == null || !Regex.IsMatch(sid, "^[A-Za-z0-9-]+$")) return;
            if (sid != session) lock (gate) { session = sid; ctx = 0; } // /clear and /resume switch sessions; totals carry on

            string main = Transcript(sid, cwd);
            if (main == null) return;
            Scan(main, true);
            string sub = Path.Combine(Path.GetDirectoryName(main), sid, "subagents");
            if (Directory.Exists(sub))
                foreach (var f in Directory.EnumerateFiles(sub, "*.jsonl")) Scan(f, false);
        }

        // projects/<cwd with every non-alphanumeric as '-'>/<sid>.jsonl; long paths are hashed, so
        // fall back to looking in every project folder (at most every 10 s until it appears)
        string Transcript(string sid, string cwd)
        {
            if (transcripts.TryGetValue(sid, out var known)) return known;
            string root = Path.Combine(Home, "projects");
            if (cwd != null)
            {
                string guess = Path.Combine(root, Regex.Replace(cwd, "[^A-Za-z0-9]", "-"), sid + ".jsonl");
                if (File.Exists(guess)) return transcripts[sid] = guess;
            }
            if (lookedAt.TryGetValue(sid, out var at) && (DateTime.UtcNow - at).TotalSeconds < 10) return null;
            lookedAt[sid] = DateTime.UtcNow;
            if (!Directory.Exists(root)) return null;
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                string f = Path.Combine(dir, sid + ".jsonl");
                if (File.Exists(f)) return transcripts[sid] = f;
            }
            return null;
        }

        // reads what was appended since last time, whole lines only
        void Scan(string file, bool isMain)
        {
            long len;
            try { len = new FileInfo(file).Length; } catch { return; }
            offsets.TryGetValue(file, out long off);
            if (len < off) off = 0; // rewritten: the seen ids keep it from counting twice
            int cap = 4 << 20;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                while (off < len)
                {
                    int want = (int)Math.Min(len - off, cap);
                    var buf = new byte[want];
                    fs.Seek(off, SeekOrigin.Begin);
                    int got = 0, n;
                    while (got < want && (n = fs.Read(buf, got, want - got)) > 0) got += n;
                    int nl = Array.LastIndexOf(buf, (byte)'\n', got - 1);
                    if (nl < 0)
                    {
                        if (got == cap && cap < 64 << 20) { cap *= 2; continue; } // one very long line
                        break; // a line still being written
                    }
                    foreach (var line in Encoding.UTF8.GetString(buf, 0, nl).Split('\n')) Line(line, isMain);
                    off += nl + 1;
                }
            offsets[file] = off;
        }

        void Line(string line, bool isMain)
        {
            if (line.IndexOf("\"usage\"", StringComparison.Ordinal) < 0 || line.IndexOf("\"assistant\"", StringComparison.Ordinal) < 0) return;
            Dictionary<string, object> d;
            try { d = json.Deserialize<Dictionary<string, object>>(line); } catch { return; }
            if (!(d.TryGetValue("type", out var ty) && ty as string == "assistant")) return;
            if (!(d.TryGetValue("message", out var mo) && mo is Dictionary<string, object> m)) return;
            if (!(m.TryGetValue("usage", out var uo) && uo is Dictionary<string, object> u)) return;
            if (d.TryGetValue("timestamp", out var ts) && ts is string tss &&
                DateTime.TryParse(tss, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when) && when < since) return;
            string id = (m.TryGetValue("id", out var mid) ? mid as string : null) ?? (d.TryGetValue("requestId", out var rid) ? rid as string : null);
            if (id != null && !seen.Add(id)) return;
            long i = Num(u, "input_tokens"), o = Num(u, "output_tokens"), cw = Num(u, "cache_creation_input_tokens"), cr = Num(u, "cache_read_input_tokens");
            lock (gate)
            {
                inp += i; outp += o; cacheW += cw; cacheR += cr; msgs++;
                if (isMain) ctx = i + cw + cr; // what the model saw on the latest main-thread request
            }
        }

        static long Num(Dictionary<string, object> d, string k) => d.TryGetValue(k, out var v) && v != null ? Convert.ToInt64(v) : 0;
        static DateTime Epoch(long ms) => new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms);

        static string ReadShared(string f)
        {
            using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs)) return r.ReadToEnd();
        }
    }
}
