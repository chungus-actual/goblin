using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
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
        public string Id, Cwd, Extra; public Shell Shell; public Pty Pty;
        public long LastCpu; public DateTime LastCpuAt; public string Branch; public DateTime BranchAt;
    }

    sealed class MainForm : Form
    {
        public static readonly string PipeName = "goblin.open" + State.Suffix;
        static readonly Color Bg = Color.FromArgb(0x04, 0x07, 0x0a);
        const int Edge = 5;

        readonly WebView2 web = new WebView2();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        readonly State state = State.Load();
        readonly Dictionary<string, Tab> tabs = new Dictionary<string, Tab>();
        readonly Dictionary<string, StringBuilder> pending = new Dictionary<string, StringBuilder>();
        readonly object outLock = new object();
        readonly System.Windows.Forms.Timer statsTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        List<Shell> shells = new List<Shell>();
        bool flushQueued, pageReady, quitting;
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
            web.DefaultBackgroundColor = Bg;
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
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0027); // FRAMECHANGED|NOMOVE|NOSIZE|NOZORDER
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
        protected override async void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            try
            {
                string flags = "--disable-features=msSmartScreenProtection,msWebOOUI,msPdfOOUI --disable-background-networking --in-process-gpu --renderer-process-limit=1 --disable-extensions --disable-component-update";
                string port = Environment.GetEnvironmentVariable("GOBLIN_CDP_PORT");
                if (int.TryParse(port, out int p) && p > 1024) flags += " --remote-debugging-port=" + p + " --remote-allow-origins=*";
                var opts = new CoreWebView2EnvironmentOptions(flags);
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(State.Dir, "webview"), opts);
                await web.EnsureCoreWebView2Async(env);
            }
            catch (Exception ex)
            {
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
            core.Navigate("https://goblin.example/index.html");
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
                case "spawn": Spawn(id, S(m, "shell"), S(m, "cwd"), S(m, "extra"), N(m, "cols"), N(m, "rows")); break;
                case "restart": if (tab != null) { Kill(tab); Spawn(id, tab.Shell.Id, tab.Cwd, tab.Extra, N(m, "cols"), N(m, "rows")); } break;
                case "input": tab?.Pty?.Write(S(m, "data") ?? ""); break;
                case "resize": tab?.Pty?.Resize(N(m, "cols"), N(m, "rows")); break;
                case "close": if (tab != null) { Kill(tab); tabs.Remove(id); } break;
                case "explorer": var path = S(m, "path"); if (Directory.Exists(path)) Process.Start("explorer.exe", "\"" + path + "\""); break;
                case "open": OpenUrl(S(m, "url")); break;
                case "drag": Native.ReleaseCapture(); Native.SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); break;
                case "max": WindowState = IsMaximized() ? FormWindowState.Normal : FormWindowState.Maximized; break;
                case "min": WindowState = FormWindowState.Minimized; break;
                case "quit": quitting = true; Close(); break;
                case "dictate": Activate(); Native.WinH(); break;
                case "attention": if (ActiveForm != this) Native.Flash(Handle); break;
                case "progress": Native.Progress(Handle, (int)N(m, "state")); break;
                case "font": state.FontSize = Math.Max(8, Math.Min(32, (int)N(m, "size"))); break;
            }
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
                webgl = state.WebGL && Environment.GetEnvironmentVariable("GOBLIN_NOGL") != "1",
                lastShell = state.LastShell,
                home,
                recent = state.RecentPlaces(),
                max = IsMaximized(),
            });
            HandleArgs(launchArgs); launchArgs = null;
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
        void Spawn(string id, string shellId, string cwd, string extra, short cols, short rows)
        {
            var shell = shells.FirstOrDefault(s => s.Id == shellId);
            if (string.IsNullOrEmpty(id) || shell == null) { Send(new { type = "error", id, msg = "unknown shell" }); return; }
            if (string.IsNullOrEmpty(cwd)) cwd = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            try { cwd = Path.GetFullPath(Environment.ExpandEnvironmentVariables(cwd)); } catch { }
            if (!Directory.Exists(cwd)) { Send(new { type = "error", id, msg = "no such folder: " + cwd }); return; }
            if (!tabs.TryGetValue(id, out var tab)) tabs[id] = tab = new Tab { Id = id };
            tab.Shell = shell; tab.Cwd = cwd; tab.Extra = extra;
            try
            {
                Pty pty = null;
                pty = new Pty(Shells.CommandLine(shell, cwd, extra), cwd, Math.Max((short)20, cols), Math.Max((short)5, rows),
                    data => Queue(id, data),
                    code => BeginInvoke((Action)(() => { if (tab.Pty == pty) { Flush(); Send(new { type = "exit", id, code }); tab.Pty.Dispose(); tab.Pty = null; } })));
                tab.Pty = pty; tab.LastCpu = 0; tab.LastCpuAt = DateTime.UtcNow;
                tab.Branch = Places.GitBranch(cwd); tab.BranchAt = DateTime.UtcNow;
                state.LastShell = shell.Id; state.Touch(cwd); state.Save();
                Send(new { type = "started", id, pid = pty.Pid, cwd, branch = tab.Branch, cmd = Shells.CommandLine(shell, cwd, extra) });
            }
            catch (Exception ex) { Send(new { type = "error", id, msg = ex.Message }); }
        }

        Task Kill(Tab tab) { var p = tab.Pty; tab.Pty = null; return p?.Close(2000) ?? Task.FromResult(0); }

        void Queue(string id, string data)
        {
            lock (outLock)
            {
                if (!pending.TryGetValue(id, out var sb)) pending[id] = sb = new StringBuilder();
                sb.Append(data);
                if (flushQueued) return;
                flushQueued = true;
            }
            try { BeginInvoke((Action)Flush); } catch (InvalidOperationException) { }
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
            if (core == null) return;
            foreach (var p in batch) core.PostWebMessageAsString("\u0001" + p.Key + "\u0001" + p.Value.Replace('\0', ' '));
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
                long mem = Native.JobPids(t.Pty.Job).Sum(pid => Native.PrivateBytes(pid));
                if ((now - t.BranchAt).TotalSeconds > 10) { t.Branch = Places.GitBranch(t.Cwd); t.BranchAt = now; }
                per[t.Id] = new { cpu, mem, procs, branch = t.Branch, up = (long)(now - t.Pty.Started).TotalMilliseconds };
            }
            long app = Native.PrivateBytes(SelfPid);
            try { foreach (var p in core.Environment.GetProcessInfos()) app += Native.PrivateBytes(p.ProcessId); } catch { }
            Native.SystemMem(out ulong total, out ulong avail);
            Send(new { type = "stats", cpu = Native.SystemCpu(), memUsed = (long)(total - avail), memTotal = (long)total, app, tabs = per });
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
                        using (var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1))
                        {
                            server.WaitForConnection();
                            string msg = new StreamReader(server, Encoding.UTF8).ReadToEnd();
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
            if (!pageReady || args == null || args.Length == 0) return;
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
