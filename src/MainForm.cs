using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Goblin
{
    sealed class Tab
    {
        public string Id, Cwd, Extra, Here; public Shell Shell; public Pty Pty;
        public long LastCpu; public DateTime LastCpuAt; public string Branch, Worktree; public DateTime BranchAt;
        public object Gen;     // identity of the live PTY: output/exit from an older one is dropped
        public long Inflight;  // chars posted to the page and not yet written by xterm
        public readonly StringBuilder Ring = new StringBuilder(); // recent output, replayed if the page is rebuilt
        public int? ExitCode;
        public ClaudeWatch Claude; // Claude Code tokens, status and subagents for this run, if one runs in the tab
        public string Prof;    // the NAV profile it was launched from, if any
        public int Order => int.TryParse(Id.Substring(1), out var n) ? n : 0;
    }

    sealed class MainForm : Form
    {
        public static readonly string PipeName = "goblin.open" + State.Suffix;
        static readonly Color Bg = Color.FromArgb(0x04, 0x07, 0x0a);
        const int Edge = 5;

        WebView2 web = new WebView2();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        readonly State state = State.Load();
        readonly Dictionary<string, Tab> tabs = new Dictionary<string, Tab>();
        readonly Dictionary<string, StringBuilder> pending = new Dictionary<string, StringBuilder>();
        readonly object outLock = new object();
        readonly System.Windows.Forms.Timer statsTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        List<Shell> shells = new List<Shell>();
        bool flushQueued, pageReady, quitting;
        string activeId; // the page's selected tab, so a rebuilt page reopens on it
        string[] launchArgs;
        CoreWebView2 core;

        public MainForm(string[] args)
        {
            launchArgs = args;
            Text = "Goblin";
            BackColor = Bg;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(720, 420);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            var wa = Screen.PrimaryScreen.WorkingArea;
            var b = state.Bounds;
            var want = b != null && b.Length == 4 ? new Rectangle(b[0], b[1], b[2], b[3]) : Rectangle.Empty;
            Bounds = want.Width > 300 && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(want))
                ? want : new Rectangle(wa.X + wa.Width / 2 - 800, wa.Y + wa.Height / 2 - 500, 1600, 1000);
            if (state.Max) WindowState = FormWindowState.Maximized;
            Padding = new Padding(WindowState == FormWindowState.Maximized ? 0 : Edge);
            web.DefaultBackgroundColor = Glassy ? Color.Transparent : Bg;
            web.Dock = DockStyle.Fill;
            Controls.Add(web);
            statsTimer.Tick += (s, e) => PushStats();
            StartPipe();
        }

        // ---------------------------------------------------------------- chrome
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.Dwm(Handle, 0x002F3324); // stroke #24332f as BGR
            ApplyGlass();
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0027); // FRAMECHANGED|NOMOVE|NOSIZE|NOZORDER
        }

        // Opacity below 1: the page paints its surfaces with alpha over a transparent WebView2, and
        // the window shows the desktop (clear) or a system backdrop (blur / mica) through them.
        bool Glassy => state.Opacity < 0.995;
        string glassMode = "";
        void ApplyGlass()
        {
            string mode = Glassy ? state.Backdrop : null;
            if (mode == glassMode || !IsHandleCreated) return;
            glassMode = mode;
            BackColor = mode != null ? Color.Black : Bg; // GDI black = alpha 0 on the glass
            web.DefaultBackgroundColor = mode != null ? Color.Transparent : Bg;
            Native.Glass(Handle, mode);
            UpdateStyles();
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0027); // FRAMECHANGED|NOMOVE|NOSIZE|NOZORDER
            Invalidate();
        }
        bool Backdrop => glassMode == "blur" || glassMode == "mica";

        // blur / mica extend the frame over the whole window, and DWM then draws its own caption
        // buttons there, behind the page's. Those need WS_SYSMENU, so those modes go without it
        // (minimize, maximize, snap and the taskbar hang off the other styles and still work).
        // Set here, not with SetWindowLong: WinForms re-applies CreateParams and would undo it.
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                if (Backdrop) cp.Style &= ~0x80000; // WS_SYSMENU
                return cp;
            }
        }

        // the resize border around the page, tinted like the page instead of a fully clear ring
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (string.IsNullOrEmpty(glassMode)) { base.OnPaintBackground(e); return; }
            e.Graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            using (var b = new SolidBrush(Color.FromArgb((int)Math.Round(state.Opacity * 255), Bg))) e.Graphics.FillRectangle(b, ClientRectangle);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCCALCSIZE = 0x83, WM_NCHITTEST = 0x84, WM_NCACTIVATE = 0x86;
            if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
            {
                if (IsMaximized())
                {   // a maximized window hangs its frame off-screen: pull the client back in
                    var p = Marshal.PtrToStructure<NcCalc>(m.LParam);
                    int f = Native.GetSystemMetrics(32) + Native.GetSystemMetrics(92), g = Native.GetSystemMetrics(33) + Native.GetSystemMetrics(92);
                    p.r0.L += f; p.r0.R -= f; p.r0.T += g; p.r0.B -= g;
                    Marshal.StructureToPtr(p, m.LParam, false);
                }
                m.Result = IntPtr.Zero; return;
            }
            if (m.Msg == 0x0231 || m.Msg == 0x0232) { if (pageReady) Send(new { type = "sizing", on = m.Msg == 0x0231 }); } // WM_ENTERSIZEMOVE / WM_EXITSIZEMOVE
            if (m.Msg == WM_NCACTIVATE) { m.LParam = new IntPtr(-1); base.WndProc(ref m); return; }
            if (m.Msg == WM_NCHITTEST && !IsMaximized())
            {
                base.WndProc(ref m);
                var pt = PointToClient(new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16))));
                int w = ClientSize.Width, h = ClientSize.Height, c = Edge * 3;
                bool l = pt.X < Edge, r = pt.X >= w - Edge, t = pt.Y < Edge, btm = pt.Y >= h - Edge;
                bool lc = pt.X < c, rc = pt.X >= w - c, tc = pt.Y < c, bc = pt.Y >= h - c;
                int hit = (t && lc) || (l && tc) ? 13 : (t && rc) || (r && tc) ? 14 : (btm && lc) || (l && bc) ? 16 : (btm && rc) || (r && bc) ? 17
                        : l ? 10 : r ? 11 : t ? 12 : btm ? 15 : 0;
                if (hit != 0) m.Result = (IntPtr)hit;
                return;
            }
            base.WndProc(ref m);
        }

        bool IsMaximized() => IsHandleCreated && IsZoomed(Handle);

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            var pad = IsMaximized() ? 0 : Edge;
            if (Padding.All != pad) Padding = new Padding(pad);
            if (pageReady) Send(new { type = "win", max = IsMaximized() });
        }

        // ---------------------------------------------------------------- webview
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            StartWeb();
        }

        // No --in-process-gpu: with the GPU inside the browser process, live resizing lost the WebGL
        // context within a few drags (and a GPU fault could take the page down). A separate GPU
        // process costs no measurable memory.
        async void StartWeb()
        {
            try
            {
                string flags = "--disable-features=msSmartScreenProtection,msWebOOUI,msPdfOOUI --disable-background-networking --renderer-process-limit=1 --disable-extensions --disable-component-update";
                flags = Environment.GetEnvironmentVariable("GOBLIN_WV_FLAGS") ?? flags; // testing
                string port = Environment.GetEnvironmentVariable("GOBLIN_CDP_PORT");
                if (int.TryParse(port, out int p) && p > 1024) flags += " --remote-debugging-port=" + p + " --remote-allow-origins=*";
                var opts = new CoreWebView2EnvironmentOptions(flags);
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(State.Dir, "webview"), opts);
                await web.EnsureCoreWebView2Async(env);
            }
            catch (Exception ex)
            {
                if (tabs.Count > 0) { Log("webview restart failed: " + ex.Message); return; }
                MessageBox.Show("WebView2 failed to start.\n\n" + ex.Message, "Goblin", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close(); return;
            }
            core = web.CoreWebView2;
            var s = core.Settings;
            s.AreDefaultContextMenusEnabled = false;
            s.AreDevToolsEnabled = Environment.GetEnvironmentVariable("GOBLIN_DEVTOOLS") == "1";
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsPasswordAutosaveEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            s.IsPinchZoomEnabled = false;
            string webDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "web");
            core.SetVirtualHostNameToFolderMapping("goblin.example", webDir, CoreWebView2HostResourceAccessKind.DenyCors);
            core.PermissionRequested += (o, a) => { if (a.PermissionKind == CoreWebView2PermissionKind.ClipboardRead) a.State = CoreWebView2PermissionState.Allow; };
            core.NewWindowRequested += (o, a) => { a.Handled = true; OpenUrl(a.Uri); };
            core.NavigationStarting += (o, a) => { if (!a.Uri.StartsWith("https://goblin.example/")) { a.Cancel = true; OpenUrl(a.Uri); } };
            core.WebMessageReceived += OnMessage;
            core.ProcessFailed += OnProcessFailed;
            core.Navigate("https://goblin.example/index.html");
        }

        // The shells live here, not in the page: if the page or the whole WebView2 dies, bring up a
        // fresh one and the page rebuilds every tab from SendInit + the output replay.
        void OnProcessFailed(object sender, CoreWebView2ProcessFailedEventArgs a)
        {
            Log(string.Format("process failed: kind={0} reason={1} exit={2} proc={3}", a.ProcessFailedKind, a.Reason, a.ExitCode, a.ProcessDescription));
            if (quitting) return;
            if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
            {
                pageReady = false;
                BeginInvoke((Action)(() => { try { core?.Reload(); } catch (Exception ex) { Log("reload failed: " + ex.Message); } }));
            }
            else if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                pageReady = false;
                BeginInvoke((Action)(() =>
                {
                    core = null;
                    var old = web;
                    web = new WebView2 { DefaultBackgroundColor = glassMode != null ? Color.Transparent : Bg, Dock = DockStyle.Fill };
                    Controls.Add(web); Controls.Remove(old);
                    try { old.Dispose(); } catch { }
                    StartWeb();
                }));
            }
        }

        static void Log(string line)
        {
            try { File.AppendAllText(Path.Combine(State.Dir, "goblin.log"), DateTime.Now.ToString("u") + " " + line + "\r\n"); } catch { }
        }

        void Send(object o) { if (core != null) core.PostWebMessageAsJson(json.Serialize(o)); }

        void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            Dictionary<string, object> m;
            try { m = json.Deserialize<Dictionary<string, object>>(e.WebMessageAsJson); } catch { return; }
            if (m == null) return;
            string type = S(m, "type"), id = S(m, "id");
            tabs.TryGetValue(id ?? "", out var tab);
            switch (type)
            {
                case "ready": pageReady = true; SendInit(); statsTimer.Start(); break;
                case "places": SendPlaces(); break;
                case "dirs": SendDirs(S(m, "path")); break;
                case "spawn": Spawn(id, S(m, "shell"), S(m, "cwd"), S(m, "extra"), N(m, "cols"), N(m, "rows"), S(m, "prof")); break;
                case "restart": if (tab != null) { Kill(tab); Spawn(id, tab.Shell.Id, tab.Cwd, tab.Extra, N(m, "cols"), N(m, "rows"), tab.Prof); } break;
                case "input": tab?.Pty?.Write(S(m, "data") ?? ""); break;
                case "resize": tab?.Pty?.Resize(N(m, "cols"), N(m, "rows")); break;
                case "ack": if (tab != null && m.TryGetValue("n", out var n)) { long v = Convert.ToInt64(n); if (Interlocked.Add(ref tab.Inflight, -v) < 0) Interlocked.Exchange(ref tab.Inflight, 0); } break;
                case "cwd": var here = S(m, "cwd"); if (tab != null && !string.IsNullOrEmpty(here) && Directory.Exists(here)) { tab.Here = here; tab.BranchAt = DateTime.MinValue; } break;
                case "close":
                    if (tab != null)
                    {
                        Remember(tab); Kill(tab); tabs.Remove(id); state.Save();
                        lock (outLock) pending.Remove(id);
                    }
                    break;
                case "reopen": SendHistory(); break;
                case "explorer": var path = S(m, "path"); if (Directory.Exists(path)) Process.Start("explorer.exe", "\"" + path + "\""); break;
                case "open": OpenUrl(S(m, "url")); break;
                // the move loop is modal: run it after this handler returns, not inside it
                case "drag": BeginInvoke((Action)(() => { Native.ReleaseCapture(); Native.SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); })); break;
                case "max": WindowState = IsMaximized() ? FormWindowState.Normal : FormWindowState.Maximized; break;
                case "min": WindowState = FormWindowState.Minimized; break;
                case "quit": quitting = true; Close(); break;
                case "dictate": Activate(); Native.WinH(); break;
                case "attention": if (ActiveForm != this) Native.Flash(Handle); break;
                case "progress": Native.Progress(Handle, (int)N(m, "state")); break;
                case "active": activeId = id; break;
                case "font": state.FontSize = Math.Max(8, Math.Min(32, (int)N(m, "size"))); break;
                case "settings": Settings(m); break;
                case "fonts": Task.Run(() => { var list = Places.MonoFonts(); BeginInvoke((Action)(() => Send(new { type = "fonts", list }))); }); break;
            }
        }

        // the settings page sends its whole set on each change; anything out of range is ignored
        void Settings(Dictionary<string, object> m)
        {
            double D(string k, double lo, double hi, double cur)
            {
                if (!m.TryGetValue(k, out var v) || v == null) return cur;
                try { double d = Convert.ToDouble(v); return d >= lo && d <= hi ? d : cur; } catch { return cur; }
            }
            string Pick(string k, string cur, params string[] ok) => m.TryGetValue(k, out var v) && v is string s && ok.Contains(s) ? s : cur;
            string Name(object v) => v is string s && s.Trim().Length > 0 && s.Length <= 64 ? s.Trim() : null;
            string Hex(object v) => v is string s && System.Text.RegularExpressions.Regex.IsMatch(s, "^#[0-9a-fA-F]{6}$") ? s : null;

            state.Opacity = Math.Round(D("opacity", 0.2, 1, state.Opacity), 2);
            state.Backdrop = Pick("backdrop", state.Backdrop, "clear", "blur", "mica");
            if (m.ContainsKey("font")) state.Font = Name(m["font"]);
            state.FontSize = (int)D("fontSize", 8, 32, state.FontSize);
            state.LineHeight = Math.Round(D("lineHeight", 0.8, 2, state.LineHeight), 2);
            state.Cursor = Pick("cursor", state.Cursor, "bar", "block", "underline");
            if (m.TryGetValue("blink", out var bl) && bl is bool b1) state.CursorBlink = b1;
            if (m.TryGetValue("webgl", out var gl) && gl is bool b2) state.WebGL = b2;
            if (m.TryGetValue("usage", out var us) && us is bool b3) state.Usage = b3;
            if (m.TryGetValue("tokens", out var tk) && tk is bool b4) state.TokenCounts = b4;
            if (m.TryGetValue("agents", out var ag) && ag is bool b5) state.Agents = b5;
            if (m.TryGetValue("rail", out var rl) && rl is bool b6) state.Rail = b6;
            if (m.TryGetValue("railOpen", out var ro) && ro is bool b7) state.RailOpen = b7;
            state.Scrollback = (int)D("scrollback", 0, 200000, state.Scrollback);
            if (m.TryGetValue("scheme", out var sc)) state.Scheme = Name(sc) ?? "DECK";
            if (m.ContainsKey("accent")) state.Accent = Hex(m["accent"]);
            if (m.TryGetValue("ui", out var ui)) state.Ui = Name(ui) ?? "DECK";
            if (m.ContainsKey("uiAccent")) state.UiAccent = Hex(m["uiAccent"]);
            if (m.TryGetValue("profiles", out var pv) && pv is Dictionary<string, object> pd)
            {
                var next = new Dictionary<string, Profile>();
                foreach (var kv in pd)
                    if (kv.Value is Dictionary<string, object> p)
                    {
                        var pr = new Profile { Scheme = p.TryGetValue("scheme", out var s) ? Name(s) : null, Accent = p.TryGetValue("accent", out var a) ? Hex(a) : null };
                        if (pr.Scheme != null || pr.Accent != null) next[kv.Key] = pr;
                    }
                state.Profiles = next;
            }
            if (m.TryGetValue("presets", out var ps) && ps is System.Collections.IEnumerable pl && !(ps is string))
            {
                string Str(Dictionary<string, object> p, string k, int max) => p.TryGetValue(k, out var v) && v is string s && s.Trim().Length > 0 ? (s.Trim().Length <= max ? s.Trim() : s.Trim().Substring(0, max)) : null;
                var next = new List<Preset>();
                foreach (var o in pl)
                    if (o is Dictionary<string, object> p && Str(p, "id", 24) is string pid && System.Text.RegularExpressions.Regex.IsMatch(pid, "^[a-z0-9]+$") && Str(p, "shell", 64) is string sh && next.Count < 40)
                        next.Add(new Preset { Id = pid, Shell = sh, Name = Str(p, "name", 40), Emoji = Str(p, "emoji", 16), Dir = Str(p, "dir", 1024), Args = Str(p, "args", 1024),
                            Scheme = p.TryGetValue("scheme", out var s2) ? Name(s2) : null, Accent = p.TryGetValue("accent", out var a2) ? Hex(a2) : null });
                state.Presets = next;
            }
            state.Save();
            ApplyGlass();
        }

        void SendInit()
        {
            shells = Shells.Detect(state.Claude);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Send(new
            {
                type = "init",
                shells,
                fontSize = state.FontSize,
                font = state.Font,
                lineHeight = state.LineHeight,
                webgl = state.WebGL && Environment.GetEnvironmentVariable("GOBLIN_NOGL") != "1",
                look = new
                {
                    opacity = state.Opacity, backdrop = state.Backdrop, cursor = state.Cursor, blink = state.CursorBlink, scrollback = state.Scrollback,
                    scheme = state.Scheme, accent = state.Accent, ui = state.Ui ?? "DECK", uiAccent = state.UiAccent, usage = state.Usage, tokens = state.TokenCounts, agents = state.Agents, rail = state.Rail, railOpen = state.RailOpen, schemes = state.Schemes ?? new Dictionary<string, Dictionary<string, string>>(),
                    profiles = (state.Profiles ?? new Dictionary<string, Profile>()).ToDictionary(kv => kv.Key, kv => new { scheme = kv.Value?.Scheme, accent = kv.Value?.Accent }),
                    presets = (state.Presets ?? new List<Preset>()).Select(p => new { id = p.Id, name = p.Name, emoji = p.Emoji, shell = p.Shell, dir = p.Dir, args = p.Args, scheme = p.Scheme, accent = p.Accent }).ToList(),
                },
                lastShell = state.LastShell,
                home,
                recent = state.RecentPlaces(),
                history = state.History,
                max = IsMaximized(),
                active = activeId,
                tabs = tabs.Values.OrderBy(t => t.Order).Select(t => new
                {
                    id = t.Id, shell = t.Shell?.Id, cwd = t.Cwd, extra = t.Extra ?? "", prof = t.Prof, here = t.Here, branch = t.Branch,
                    pid = t.Pty?.Pid ?? 0, code = t.ExitCode, running = t.Pty != null,
                }).ToList(),
            });
            Replay();
            var args = launchArgs; launchArgs = null;
            HandleArgs(args);
            lastUsage = DateTime.MinValue; PushUsage();
        }

        void SendHistory() => Send(new { type = "history", history = state.History });

        // a light list of tabs to reopen in one click: shell, folder, args (nothing reopens by itself)
        void Remember(Tab t)
        {
            if (t?.Shell == null) return;
            state.History.RemoveAll(h => h.Shell == t.Shell.Id && string.Equals(h.Cwd, t.Cwd, StringComparison.OrdinalIgnoreCase) && (h.Extra ?? "") == (t.Extra ?? "") && h.Prof == t.Prof);
            state.History.Insert(0, new HistItem { Shell = t.Shell.Id, Cwd = t.Cwd, Extra = t.Extra ?? "", Prof = t.Prof, T = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds });
            if (state.History.Count > 12) state.History.RemoveRange(12, state.History.Count - 12);
        }

        // ---------------------------------------------------------------- claude usage
        // Claude Code caches its own plan utilization in ~/.claude.json; read it, never fetch it.
        DateTime lastUsage = DateTime.MinValue;
        void PushUsage()
        {
            if (!state.Usage) { lastUsage = DateTime.MinValue; return; }
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json");
            DateTime mt;
            try { mt = File.GetLastWriteTimeUtc(file); } catch { return; }
            if (mt == lastUsage) return;
            lastUsage = mt;
            Task.Run(() =>
            {
                try
                {
                    string text;
                    using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(fs)) text = r.ReadToEnd();
                    var root = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(text);
                    if (!(root.TryGetValue("cachedUsageUtilization", out var cu) && cu is Dictionary<string, object> cache)) return;
                    if (!(cache.TryGetValue("utilization", out var ut) && ut is Dictionary<string, object> u)) return;
                    var windows = new List<object>();
                    foreach (var key in new[] { "five_hour", "seven_day", "seven_day_opus", "seven_day_sonnet" })
                        if (u.TryGetValue(key, out var w) && w is Dictionary<string, object> win && win.TryGetValue("utilization", out var pct) && pct != null)
                            windows.Add(new { key, pct = Convert.ToDouble(win.TryGetValue("utilization_precise", out var p2) && p2 != null ? p2 : pct), resets = win.TryGetValue("resets_at", out var ra) ? ra as string : null });
                    long fetched = cache.TryGetValue("fetchedAtMs", out var f) && f != null ? Convert.ToInt64(f) : 0;
                    BeginInvoke((Action)(() => Send(new { type = "usage", fetched, windows })));
                }
                catch { lastUsage = DateTime.MinValue; } // mid-write: try again next tick
            });
        }

        void SendPlaces()
        {
            var roots = state.Roots; var recent = state.RecentPlaces();
            Task.Run(() =>
            {
                var cc = Places.ClaudeProjects();
                var rf = Places.RootFolders(roots);
                BeginInvoke((Action)(() => Send(new { type = "places", recent, cc, roots = rf })));
            });
        }

        void SendDirs(string path)
        {
            Task.Run(() =>
            {
                bool ok = false; List<string> items = new List<string>();
                try { if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) { ok = true; items = Places.Children(path); } } catch { }
                BeginInvoke((Action)(() => Send(new { type = "dirs", path, ok, items })));
            });
        }

        // ---------------------------------------------------------------- tabs
        void Spawn(string id, string shellId, string cwd, string extra, short cols, short rows, string prof)
        {
            var shell = shells.FirstOrDefault(s => s.Id == shellId);
            if (string.IsNullOrEmpty(id) || shell == null) { Send(new { type = "error", id, msg = "unknown shell" }); return; }
            if (string.IsNullOrEmpty(cwd)) cwd = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            try { cwd = Path.GetFullPath(Environment.ExpandEnvironmentVariables(cwd)); } catch { }
            if (!Directory.Exists(cwd)) { Send(new { type = "error", id, msg = "no such folder: " + cwd }); return; }
            if (!tabs.TryGetValue(id, out var tab)) tabs[id] = tab = new Tab { Id = id };
            tab.Shell = shell; tab.Cwd = cwd; tab.Extra = extra; tab.Prof = prof; tab.Here = null; tab.ExitCode = null; tab.Ring.Clear();
            var gen = new object();
            tab.Gen = gen; Interlocked.Exchange(ref tab.Inflight, 0);
            lock (outLock) pending.Remove(id);
            try
            {
                var pty = new Pty(Shells.CommandLine(shell, cwd, extra), cwd, Math.Max((short)20, cols), Math.Max((short)5, rows),
                    data => { if (tab.Gen == gen) Queue(tab, gen, data); },
                    code => BeginInvoke((Action)(() =>
                    {
                        if (tab.Gen != gen) return;
                        Flush(); tab.ExitCode = code; Send(new { type = "exit", id, code });
                        tab.Gen = null; var p = tab.Pty; tab.Pty = null; p?.Dispose();
                    })));
                tab.Pty = pty; tab.Claude = new ClaudeWatch(pty.Started); tab.LastCpu = 0; tab.LastCpuAt = DateTime.UtcNow;
                tab.Branch = Places.GitBranch(cwd, out tab.Worktree); tab.BranchAt = DateTime.UtcNow;
                state.LastShell = shell.Id; state.Touch(cwd); state.Save();
                Send(new { type = "started", id, pid = pty.Pid, cwd, branch = tab.Branch, cmd = Shells.CommandLine(shell, cwd, extra) });
            }
            catch (Exception ex) { Send(new { type = "error", id, msg = ex.Message }); }
        }

        Task Kill(Tab tab) { tab.Gen = null; var p = tab.Pty; tab.Pty = null; return p?.Close(2000) ?? Task.FromResult(0); }

        const long InflightCap = 4 << 20; // chars

        // Runs on the tab's reader thread. Blocking here is the backpressure: once the page is
        // 4M chars behind, the reader stops pulling from ConPTY and the producer stalls on its pipe.
        void Queue(Tab tab, object gen, string data)
        {
            bool post = false;
            lock (outLock)
            {
                if (!pending.TryGetValue(tab.Id, out var sb)) pending[tab.Id] = sb = new StringBuilder();
                sb.Append(data);
                if (!flushQueued) { flushQueued = true; post = true; }
            }
            if (post) try { BeginInvoke((Action)Flush); } catch (InvalidOperationException) { return; }
            for (int waited = 0; Interlocked.Read(ref tab.Inflight) > InflightCap && tab.Gen == gen && waited < 30000; waited += 5)
                Thread.Sleep(5);
        }

        void Flush()
        {
            List<KeyValuePair<string, string>> batch;
            lock (outLock)
            {
                flushQueued = false;
                batch = pending.Where(p => p.Value.Length > 0).Select(p => new KeyValuePair<string, string>(p.Key, p.Value.ToString())).ToList();
                foreach (var p in pending.Values) p.Clear();
            }
            foreach (var p in batch)
            {
                if (!tabs.TryGetValue(p.Key, out var t)) continue;
                var data = p.Value.Replace('\0', ' ');
                Keep(t, data);
                if (!pageReady || core == null) continue; // the ring replays it once the page is back
                Interlocked.Add(ref t.Inflight, data.Length);
                core.PostWebMessageAsString("\u0001" + p.Key + "\u0001" + data);
            }
        }

        const int RingCap = 1 << 20, RingKeep = 768 << 10; // chars
        static void Keep(Tab t, string data)
        {
            var r = t.Ring; r.Append(data);
            if (r.Length <= RingCap) return;
            int cut = r.Length - RingKeep, nl = cut;
            while (nl < r.Length && r[nl] != '\n') nl++; // start the kept tail on a line boundary
            r.Remove(0, nl < r.Length ? nl + 1 : cut);
        }

        // after a page rebuild: every tab's recent output (the page then nudges the size so
        // full-screen apps like Claude Code repaint)
        void Replay()
        {
            foreach (var t in tabs.Values.OrderBy(x => x.Order))
            {
                Interlocked.Exchange(ref t.Inflight, 0);
                if (t.Ring.Length == 0) continue;
                var data = t.Ring.ToString();
                Interlocked.Add(ref t.Inflight, data.Length);
                core.PostWebMessageAsString("\u0001" + t.Id + "\u0001" + data);
            }
        }

        // ---------------------------------------------------------------- stats
        void PushStats()
        {
            var now = DateTime.UtcNow;
            var per = new Dictionary<string, object>();
            foreach (var t in tabs.Values)
            {
                if (t.Pty == null) continue;
                double cpu = 0; int procs = 0;
                if (Native.JobCpu(t.Pty.Job, out long c, out procs))
                {
                    double dt = (now - t.LastCpuAt).TotalMilliseconds * 10000.0 * Environment.ProcessorCount;
                    if (t.LastCpu > 0 && dt > 0) cpu = Math.Min(1, (c - t.LastCpu) / dt);
                    t.LastCpu = c; t.LastCpuAt = now;
                }
                var pids = Native.JobPids(t.Pty.Job);
                long mem = pids.Sum(pid => Native.PrivateBytes(pid));
                bool tk = state.TokenCounts, ag = state.Agents;
                if (tk || ag) t.Claude?.Poll(pids, ag);
                if ((now - t.BranchAt).TotalSeconds > 10) { t.Branch = Places.GitBranch(t.Here ?? t.Cwd, out t.Worktree); t.BranchAt = now; }
                per[t.Id] = new { cpu, mem, procs, branch = t.Branch, wt = t.Worktree, up = (long)(now - t.Pty.Started).TotalMilliseconds, tok = tk ? t.Claude?.Tokens() : null, cc = ag ? t.Claude?.Agents() : null, rc = tk || ag ? t.Claude?.Remote() : null };
            }
            long app = Native.PrivateBytes(SelfPid);
            try { foreach (var p in core.Environment.GetProcessInfos()) app += Native.PrivateBytes(p.ProcessId); } catch { }
            Native.SystemMem(out ulong total, out ulong avail);
            Send(new { type = "stats", cpu = Native.SystemCpu(), memUsed = (long)(total - avail), memTotal = (long)total, app, tabs = per });
            PushUsage();
        }

        // ---------------------------------------------------------------- lifecycle
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!quitting && pageReady && tabs.Values.Any(t => t.Pty != null) && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true; Send(new { type = "quit-request" }); return;
            }
            statsTimer.Stop();
            state.Max = IsMaximized();
            var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            state.Bounds = new[] { r.X, r.Y, r.Width, r.Height };
            foreach (var t in tabs.Values.Reverse()) Remember(t); // open tabs land in history, nothing auto-reopens
            state.Save();
            Hide();
            Task.WaitAll(tabs.Values.Select(Kill).ToArray(), 2500);
            base.OnFormClosing(e);
        }

        static void OpenUrl(string url)
        {
            if (url != null && (url.StartsWith("https://") || url.StartsWith("http://")))
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        // second launches hand their args to this window
        void StartPipe()
        {
            var t = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        // this user only, never over the network; bounded read so a stalled client
                        // can't wedge the handoff
                        var sec = new PipeSecurity();
                        sec.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
                        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
                        using (var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, sec))
                        {
                            server.WaitForConnection();
                            var buf = new byte[8192]; int total = 0;
                            while (total < buf.Length)
                            {
                                var read = server.ReadAsync(buf, total, buf.Length - total);
                                if (!read.Wait(2000) || read.Result == 0) break;
                                total += read.Result;
                            }
                            string msg = Encoding.UTF8.GetString(buf, 0, total);
                            BeginInvoke((Action)(() =>
                            {
                                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                                Activate(); Native.SetForegroundWindow(Handle);
                                HandleArgs(msg.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries));
                            }));
                        }
                    }
                    catch { Thread.Sleep(500); }
                }
            }) { IsBackground = true, Name = "pipe" };
            t.Start();
        }

        void HandleArgs(string[] args)
        {
            if (args == null || args.Length == 0) return;
            if (!pageReady) { launchArgs = args; return; } // replayed by SendInit
            string shell = null, dir = null;
            for (int i = 0; i < args.Length; i++)
            {
                if ((args[i] == "-s" || args[i] == "--shell") && i + 1 < args.Length) shell = args[++i];
                else if (Directory.Exists(args[i])) dir = Path.GetFullPath(args[i]);
            }
            if (shell != null || dir != null) Send(new { type = "launch", shell, dir });
        }

        static readonly int SelfPid = Process.GetCurrentProcess().Id;
        static string S(Dictionary<string, object> m, string k) => m.TryGetValue(k, out var v) ? v as string : null;
        static short N(Dictionary<string, object> m, string k)
        {
            if (!m.TryGetValue(k, out var v) || v == null) return 0;
            try { return (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, Convert.ToDouble(v))); } catch { return 0; }
        }

        [StructLayout(LayoutKind.Sequential)] struct Rect { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct NcCalc { public Rect r0, r1, r2; public IntPtr pos; }
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    }
}
