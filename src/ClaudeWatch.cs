using System;
using System.Collections;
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
    // What a Claude Code run in a tab is doing, read passively from Claude Code's own files: nothing
    // is configured, launched or injected. ~/.claude/sessions/<pid>.json ties a process in the tab's
    // job to its session (and carries the session's status). The session transcript and its
    // subagents/*.jsonl carry each API response's usage; each subagent's .meta.json says what it
    // was asked to do, its parent agent, the git worktree it was given and whether it finished.
    // Works the same on a plan, an API key, Bedrock or Vertex. Every format here is internal to
    // Claude Code, so anything unexpected reads as no data, never an error.
    sealed class ClaudeWatch
    {
        // tabs never inherit CLAUDE_CONFIG_DIR (Program strips CLAUDE*), so theirs is ~/.claude;
        // GOBLIN_CLAUDE_HOME points tests at a fake one
        static readonly string Home = Environment.GetEnvironmentVariable("GOBLIN_CLAUDE_HOME") is string d && d.Length > 0
            ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

        sealed class Agent
        {
            public string Id, Desc, Type, Model, Parent, Wt, Wb, Tool;
            public bool Done; public long Start, Last, Tok; public DateTime MetaAt;
        }

        // a background shell or monitor the session (or one of its agents) started
        sealed class BgShell
        {
            public string Id, Kind, Desc, Cmd, Parent, Out, Status, Line;
            public bool Done; public long Start, End, LineAt;
        }
        readonly Dictionary<string, BgShell> shells = new Dictionary<string, BgShell>();
        readonly Dictionary<string, string[]> pendingBg = new Dictionary<string, string[]>(); // tool_use id -> kind, desc, command, parent agent

        readonly DateTime since;   // only what happened after the tab started counts (a --resume brings old work)
        readonly object gate = new object();
        readonly Dictionary<string, long> offsets = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> seen = new HashSet<string>(); // one response is split over several lines
        readonly Dictionary<string, string> transcripts = new Dictionary<string, string>();
        readonly Dictionary<string, DateTime> lookedAt = new Dictionary<string, DateTime>();
        readonly Dictionary<string, Agent> agents = new Dictionary<string, Agent>();
        readonly HashSet<string> older = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // subagent files from before the tab
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        long inp, outp, cacheW, cacheR, ctx; int msgs; string session, status, name; long statusAt;
        int busy;

        public ClaudeWatch(DateTime startedUtc) { since = startedUtc; }

        public object Tokens()
        {
            lock (gate) return msgs == 0 ? null : new { inp, outp, cw = cacheW, cr = cacheR, ctx, msgs };
        }

        // the session's status as Claude Code reports it, and its subagents: running ones first
        // (oldest first), then finished ones (latest first)
        public object Agents()
        {
            lock (gate)
            {
                if (session == null) return null;
                var list = agents.Values.OrderBy(a => a.Done ? 1 : 0).ThenBy(a => a.Done ? -a.Last : a.Start).Take(48)
                    .Select(a => new { id = a.Id, desc = a.Desc, type = a.Type, model = a.Model, parent = a.Parent, wt = a.Wt, wb = a.Wb, tool = a.Tool, done = a.Done, start = a.Start, last = a.Last, tok = a.Tok })
                    .ToList();
                var sh = shells.Values.OrderBy(x => x.Done ? 1 : 0).ThenBy(x => x.Done ? -x.End : x.Start).Take(16)
                    .Select(x => new { id = x.Id, kind = x.Kind, desc = x.Desc, cmd = x.Cmd, parent = x.Parent, done = x.Done, status = x.Status, start = x.Start, end = x.End, line = x.Line, at = x.LineAt })
                    .ToList();
                return new { st = status, name, at = statusAt, n = agents.Count, list, sh, shn = shells.Count };
            }
        }

        // called on the stats tick with the pids in the tab's job; the reading runs off the UI thread
        public void Poll(IEnumerable<int> pids, bool withAgents)
        {
            if (Interlocked.Exchange(ref busy, 1) == 1) return;
            var list = pids.ToList();
            System.Threading.Tasks.Task.Run(() =>
            {
                try { Read(list, withAgents); } catch { }
                finally { Interlocked.Exchange(ref busy, 0); }
            });
        }

        void Read(List<int> pids, bool withAgents)
        {
            string sid = null, cwd = null, st = null, nm = null; long at = 0;
            foreach (int pid in pids)
            {
                string f = Path.Combine(Home, "sessions", pid + ".json");
                if (!File.Exists(f)) continue;
                var d = json.Deserialize<Dictionary<string, object>>(ReadShared(f));
                // a leftover file from an earlier process that had the same pid started before this tab
                if (d.TryGetValue("startedAt", out var sa) && sa != null && Epoch(Convert.ToInt64(sa)) < since.AddSeconds(-10)) continue;
                sid = Str(d, "sessionId"); cwd = Str(d, "cwd"); st = Str(d, "status"); nm = Str(d, "name");
                at = Num(d, "statusUpdatedAt");
                if (sid != null) break;
            }
            if (sid == null || !Regex.IsMatch(sid, "^[A-Za-z0-9-]+$")) return;
            lock (gate)
            {
                if (sid != session) { session = sid; ctx = 0; agents.Clear(); shells.Clear(); pendingBg.Clear(); } // /clear and /resume switch sessions; totals carry on
                status = st; name = nm; statusAt = at;
            }

            string main = Transcript(sid, cwd);
            if (main == null) return;
            Scan(main, null);
            string sub = Path.Combine(Path.GetDirectoryName(main), sid, "subagents");
            if (Directory.Exists(sub)) Subagents(sub, withAgents);
            if (withAgents) ShellOutput();
        }

        void Subagents(string sub, bool withAgents)
        {
            foreach (var f in Directory.EnumerateFiles(sub, "agent-*.jsonl"))
            {
                if (older.Contains(f)) continue;
                var fi = new FileInfo(f);
                if (fi.CreationTimeUtc < since.AddSeconds(-10)) { older.Add(f); continue; }
                string id = Path.GetFileNameWithoutExtension(f).Substring(6);
                Agent a;
                lock (gate) if (!agents.TryGetValue(id, out a)) agents[id] = a = new Agent { Id = id, Start = Ms(fi.CreationTimeUtc) };
                Scan(f, a);
                lock (gate) a.Last = Ms(fi.LastWriteTimeUtc);
                if (withAgents) Meta(Path.Combine(sub, "agent-" + id + ".meta.json"), a);
            }
        }

        // the agent's .meta.json is rewritten when it finishes; read it again whenever it changes
        void Meta(string file, Agent a)
        {
            DateTime w;
            try { w = File.GetLastWriteTimeUtc(file); } catch { return; }
            if (w == a.MetaAt || !File.Exists(file)) return;
            var d = json.Deserialize<Dictionary<string, object>>(ReadShared(file));
            lock (gate)
            {
                a.MetaAt = w;
                a.Desc = Str(d, "description"); a.Type = Str(d, "agentType"); a.Model = Str(d, "model");
                a.Parent = Str(d, "parentAgentId");
                a.Wt = Str(d, "worktreePath") ?? Str(d, "inheritedWorktreePath"); a.Wb = Str(d, "worktreeBranch");
                a.Done = d.TryGetValue("finished", out var fin) && fin is bool b && b;
            }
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
            if (lookedAt.TryGetValue(sid, out var lat) && (DateTime.UtcNow - lat).TotalSeconds < 10) return null;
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
        void Scan(string file, Agent agent)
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
                    foreach (var line in Encoding.UTF8.GetString(buf, 0, nl).Split('\n')) Line(line, agent);
                    off += nl + 1;
                }
            offsets[file] = off;
        }

        // Remote Control (/rc): Claude Code logs a system "bridge_status" line ("/remote-control is
        // active", with the session's claude.ai URL) when it connects. It is the process's state, so
        // it carries over /clear. Only an explicit disconnect seen in the transcript turns it off.
        bool rcOn; string rcUrl;
        public object Remote() { lock (gate) return session == null ? null : new { on = rcOn, url = rcUrl }; }

        bool SystemLine(Dictionary<string, object> d)
        {
            if (Str(d, "type") != "system") return false;
            string sub = Str(d, "subtype"), content = Str(d, "content") ?? "";
            if (sub == "bridge_status")
                lock (gate)
                {
                    rcOn = content.IndexOf("is active", StringComparison.OrdinalIgnoreCase) >= 0;
                    rcUrl = rcOn ? Str(d, "url") : null;
                }
            else if (sub == "local_command" && d.TryGetValue("commandRun", out var cr) && cr is Dictionary<string, object> run && Str(run, "command") == "remote-control"
                     && content.IndexOf("disconnect", StringComparison.OrdinalIgnoreCase) >= 0)
                lock (gate) { rcOn = false; rcUrl = null; }
            return true;
        }

        void Line(string line, Agent agent)
        {
            bool rc = agent == null && (line.IndexOf("\"bridge_status\"", StringComparison.Ordinal) >= 0 || line.IndexOf("\"remote-control\"", StringComparison.Ordinal) >= 0);
            bool bg = line.IndexOf("task-notification>", StringComparison.Ordinal) >= 0 || line.IndexOf("\"backgroundTaskId\"", StringComparison.Ordinal) >= 0
                || line.IndexOf("\"taskId\"", StringComparison.Ordinal) >= 0 || line.IndexOf("Successfully stopped task", StringComparison.Ordinal) >= 0;
            if (!rc && !bg && line.IndexOf("\"assistant\"", StringComparison.Ordinal) < 0) return;
            Dictionary<string, object> d;
            try { d = json.Deserialize<Dictionary<string, object>>(line); } catch { return; }
            long at = 0;
            if (d.TryGetValue("timestamp", out var ts) && ts is string tss &&
                DateTime.TryParse(tss, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when))
            {
                if (when < since) return;
                at = Ms(when);
            }
            if (rc && SystemLine(d)) return;
            string type = Str(d, "type");
            if (type == "user" || type == "queue-operation") { if (bg) BgLine(d, type, agent, at); return; }
            if (type != "assistant") return;
            if (!(d.TryGetValue("message", out var mo) && mo is Dictionary<string, object> m)) return;
            if (m.TryGetValue("content", out var co) && co is IEnumerable blocks && !(co is string))
                foreach (var bo in blocks)
                    if (bo is Dictionary<string, object> b && Str(b, "type") == "tool_use")
                    {
                        var input = b.TryGetValue("input", out var io) ? io as Dictionary<string, object> : null;
                        // a subagent's latest tool call: what it is doing right now
                        if (agent != null) { string brief = Brief(Str(b, "name"), input); lock (gate) agent.Tool = brief; }
                        // a background shell or monitor being started: its result line names the task
                        string tool = Str(b, "name"), tuid = Str(b, "id");
                        bool bash = tool == "Bash" && input != null && input.TryGetValue("run_in_background", out var rib) && rib is bool rb && rb;
                        if (tuid != null && input != null && (bash || tool == "Monitor"))
                            lock (gate)
                            {
                                if (pendingBg.Count > 256) pendingBg.Clear();
                                pendingBg[tuid] = new[] { bash ? "bash" : "monitor", Str(input, "description"), Str(input, "command"), agent?.Id };
                            }
                    }
            if (!(m.TryGetValue("usage", out var uo) && uo is Dictionary<string, object> u)) return;
            string id = Str(m, "id") ?? Str(d, "requestId");
            if (id != null && !seen.Add(id)) return;
            long i = Num(u, "input_tokens"), o = Num(u, "output_tokens"), cw = Num(u, "cache_creation_input_tokens"), cr = Num(u, "cache_read_input_tokens");
            lock (gate)
            {
                inp += i; outp += o; cacheW += cw; cacheR += cr; msgs++;
                if (agent == null) ctx = i + cw + cr; // what the model saw on the latest main-thread request
                else agent.Tok += i + o + cw + cr;
            }
        }

        // background tasks: started (a tool result carrying the task id), stopped (TaskStop's result),
        // or ended (a <task-notification> with a <status>, queued or delivered as a user message)
        void BgLine(Dictionary<string, object> d, string type, Agent agent, long at)
        {
            if (type == "user" && d.TryGetValue("toolUseResult", out var tro) && tro is Dictionary<string, object> r)
            {
                string tid = Str(r, "backgroundTaskId") ?? Str(r, "taskId"), tuid = null;
                if (d.TryGetValue("message", out var mo) && mo is Dictionary<string, object> m && m.TryGetValue("content", out var co) && co is IEnumerable blocks && !(co is string))
                    foreach (var bo in blocks) if (bo is Dictionary<string, object> b && Str(b, "tool_use_id") is string u) { tuid = u; break; }
                lock (gate)
                {
                    if (tid != null && tuid != null && pendingBg.TryGetValue(tuid, out var p))
                    {
                        pendingBg.Remove(tuid);
                        shells[tid] = new BgShell { Id = tid, Kind = p[0], Desc = p[1], Cmd = p[2], Parent = p[3], Out = Str(r, "backgroundOutputPath"), Start = at };
                    }
                    if (Str(r, "task_id") is string stopped && (Str(r, "message") ?? "").StartsWith("Successfully stopped", StringComparison.Ordinal) && shells.TryGetValue(stopped, out var s) && !s.Done)
                    { s.Done = true; s.Status = "stopped"; s.End = at; }
                }
            }
            string text = type == "queue-operation" ? (Str(d, "operation") == "enqueue" ? Str(d, "content") : null) : UserText(d);
            if (text == null || !text.TrimStart().StartsWith("<task-notification>", StringComparison.Ordinal)) return;
            var mid = Regex.Match(text, "<task-id>([A-Za-z0-9_-]+)</task-id>");
            var mst = Regex.Match(text, "<status>([A-Za-z_]+)</status>");
            if (!mid.Success || !mst.Success) return;
            lock (gate) if (shells.TryGetValue(mid.Groups[1].Value, out var s) && !s.Done) { s.Done = true; s.Status = mst.Groups[1].Value; s.End = at; }
        }

        string UserText(Dictionary<string, object> d)
        {
            if (!(d.TryGetValue("message", out var mo) && mo is Dictionary<string, object> m) || !m.TryGetValue("content", out var co)) return null;
            if (co is string str) return str;
            if (!(co is IEnumerable blocks)) return null;
            foreach (var bo in blocks) if (bo is Dictionary<string, object> b && Str(b, "type") == "text") return Str(b, "text");
            return null;
        }

        // a running shell's latest output line, from the file Claude Code writes it to (only files in
        // its own temp folder are read); monitors write beside the shells, named by their task id
        static readonly string TaskRoot = Path.Combine(Path.GetTempPath(), "claude") + Path.DirectorySeparatorChar;
        void ShellOutput()
        {
            List<BgShell> run;
            string dir = null;
            lock (gate)
            {
                run = shells.Values.Where(x => !x.Done).ToList();
                dir = shells.Values.Select(x => x.Out).Where(o => o != null).Select(Path.GetDirectoryName).FirstOrDefault();
            }
            foreach (var s in run)
            {
                string f = s.Out ?? (dir != null ? Path.Combine(dir, s.Id + ".output") : null);
                if (f == null) continue;
                try
                {
                    f = Path.GetFullPath(f);
                    if (!f.StartsWith(TaskRoot, StringComparison.OrdinalIgnoreCase) || !f.EndsWith(".output", StringComparison.OrdinalIgnoreCase) || !File.Exists(f)) continue;
                    var fi = new FileInfo(f);
                    string tail;
                    using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        long n = Math.Min(fs.Length, 4096);
                        fs.Seek(-n, SeekOrigin.End);
                        var buf = new byte[n]; int got = 0, k;
                        while (got < n && (k = fs.Read(buf, got, (int)n - got)) > 0) got += k;
                        tail = Encoding.UTF8.GetString(buf, 0, got);
                    }
                    tail = Regex.Replace(tail, @"\x1b\[[0-9;?]*[ -/]*[@-~]|\x1b\][^\x07]*\x07|\r", "");
                    string last = tail.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
                    if (last != null && last.Length > 160) last = last.Substring(0, 160) + "…";
                    lock (gate) { s.Line = last; s.LineAt = Ms(fi.LastWriteTimeUtc); }
                }
                catch { }
            }
        }

        // "Bash npm test", "Edit app.js": the tool and the one input that says the most about it
        static string Brief(string tool, Dictionary<string, object> input)
        {
            if (tool == null) return null;
            string arg = null;
            if (input != null)
                foreach (var k in new[] { "command", "file_path", "notebook_path", "pattern", "url", "query", "description", "skill", "path" })
                    if (Str(input, k) is string v && v.Trim().Length > 0)
                    {
                        arg = k.EndsWith("_path") ? Path.GetFileName(v.Trim()) : v.Trim();
                        break;
                    }
            if (arg == null) return tool;
            int nl = arg.IndexOfAny(new[] { '\r', '\n' });
            if (nl > 0) arg = arg.Substring(0, nl) + " …";
            if (arg.Length > 120) arg = arg.Substring(0, 120) + "…";
            return tool + " " + arg;
        }

        static string Str(Dictionary<string, object> d, string k) => d.TryGetValue(k, out var v) ? v as string : null;
        static long Num(Dictionary<string, object> d, string k)
        {
            if (!d.TryGetValue(k, out var v) || v == null) return 0;
            try { return Convert.ToInt64(v); } catch { return 0; }
        }
        static DateTime Epoch(long ms) => new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms);
        static long Ms(DateTime utc) => (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;

        static string ReadShared(string f)
        {
            using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs)) return r.ReadToEnd();
        }
    }
}
