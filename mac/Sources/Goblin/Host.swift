import AppKit
import WebKit
import GoblinPTY

final class Tab {
    let id: String
    var cwd = "", extra = "", here: String?, shell: Shell!, pty: Pty?
    var lastCpu: UInt64 = 0, lastCpuAt = Date()
    var branch: String?, worktree: String?, branchAt = Date.distantPast
    var gen = 0             // identity of the live PTY: output/exit from an older one is dropped
    var inflight = 0        // chars posted to the page and not yet written by xterm
    var waiting: [() -> Void] = [] // reader resumptions held until the page catches up
    var carry = Data()      // the start of a UTF-8 sequence split across reads
    var ring = Data()       // recent output, replayed if the page is rebuilt
    var exitCode: Int32?
    var claude: ClaudeWatch? // Claude Code tokens, status and subagents for this run, if one runs in the tab
    var prof: String?       // the NAV profile it was launched from, if any
    var order: Int { Int(id.dropFirst()) ?? 0 }
    init(id: String) { self.id = id }
}

/// The window and its page: the macOS counterpart of MainForm.cs. The page (web/) is shared with
/// Windows; it reaches this host through the same window.chrome.webview bridge, which the shim below
/// provides on WebKit.
final class Host: NSObject, NSWindowDelegate, WKScriptMessageHandler, WKNavigationDelegate, WKUIDelegate, WKURLSchemeHandler {
    static let bg = NSColor(srgbRed: 0x04 / 255.0, green: 0x07 / 255.0, blue: 0x0a / 255.0, alpha: 1)
    static let origin = URL(string: "goblin://app/index.html")!

    let window: NSWindow
    private var web: WKWebView!
    private let effect = NSVisualEffectView()
    private let state = State.load()
    private var tabs: [String: Tab] = [:]
    private var pending: [String: String] = [:]
    private var flushQueued = false, pageReady = false, quitting = false, closedOut = false
    private var shells: [Shell] = []
    private var activeId: String?
    private var launchArgs: [String]?
    private var statsTimer: Timer?
    private var lastDown: NSEvent?
    private var lastWin: (Bool, Bool)?
    private let webDir: URL

    init(args: [String]) {
        launchArgs = args.isEmpty ? nil : args
        webDir = Bundle.main.resourceURL.map { $0.appendingPathComponent("web") }.flatMap { FileManager.default.fileExists(atPath: $0.path) ? $0 : nil }
            ?? URL(fileURLWithPath: ProcessInfo.processInfo.environment["GOBLIN_WEB"] ?? "web")
        let vf = NSScreen.main?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        var frame = NSRect(x: vf.midX - 700, y: vf.midY - 440, width: min(1400, vf.width), height: min(880, vf.height))
        if let b = state.bounds, b.count == 4, b[2] > 300, b[3] > 200 {
            let want = NSRect(x: b[0], y: b[1], width: b[2], height: b[3])
            if NSScreen.screens.contains(where: { $0.visibleFrame.intersects(want) }) { frame = want }
        }
        window = NSWindow(contentRect: frame, styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView], backing: .buffered, defer: false)
        super.init()
        window.title = "Goblin"
        window.titlebarAppearsTransparent = true
        window.titleVisibility = .hidden
        window.isMovableByWindowBackground = false
        window.minSize = NSSize(width: 720, height: 420)
        window.backgroundColor = Host.bg
        window.collectionBehavior = [.fullScreenPrimary]
        window.tabbingMode = .disallowed
        window.delegate = self
        window.isReleasedWhenClosed = false
        window.setFrame(frame, display: false)

        let content = NSView(frame: window.contentLayoutRect)
        content.autoresizingMask = [.width, .height]
        effect.frame = content.bounds; effect.autoresizingMask = [.width, .height]
        effect.blendingMode = .behindWindow; effect.state = .active; effect.isHidden = true
        content.addSubview(effect)
        window.contentView = content
        makeWeb()
        applyGlass()
        if state.max, let s = window.screen ?? NSScreen.main { window.setFrame(s.visibleFrame, display: false) }
        placeLights()

        // the title bar is part of the page: a press on its empty space starts a window drag, which
        // the page asks for after the fact ('drag'), so remember the press it refers to
        NSEvent.addLocalMonitorForEvents(matching: .leftMouseDown) { [weak self] e in
            if e.window === self?.window { self?.lastDown = e }
            return e
        }
    }

    // ---------------------------------------------------------------- webview
    private static let shim = """
    (() => {
      window.goblinPlatform = 'mac';
      const ls = [];
      window.chrome = window.chrome || {};
      window.chrome.webview = {
        postMessage: m => window.webkit.messageHandlers.goblin.postMessage(m),
        addEventListener: (t, f) => { if (t === 'message') ls.push(f); },
      };
      window.__goblin = d => { for (const f of ls) f({ data: d }); };
      window.__goblinMany = a => { for (const d of a) for (const f of ls) f({ data: d }); };
    })();
    """

    private func makeWeb() {
        let cfg = WKWebViewConfiguration()
        cfg.websiteDataStore = .nonPersistent()
        cfg.preferences.inactiveSchedulingPolicy = .none // background output keeps flowing (NAV previews)
        cfg.preferences.javaScriptCanOpenWindowsAutomatically = false
        cfg.setURLSchemeHandler(self, forURLScheme: "goblin")
        cfg.userContentController.addUserScript(WKUserScript(source: Host.shim, injectionTime: .atDocumentStart, forMainFrameOnly: true))
        cfg.userContentController.add(WeakHandler(self), name: "goblin")
        let w = WKWebView(frame: window.contentView!.bounds, configuration: cfg)
        w.autoresizingMask = [.width, .height]
        w.setValue(false, forKey: "drawsBackground") // the page paints its own surfaces (with alpha when see-through)
        w.allowsMagnification = false
        w.allowsBackForwardNavigationGestures = false
        w.navigationDelegate = self; w.uiDelegate = self
        if ProcessInfo.processInfo.environment["GOBLIN_DEVTOOLS"] == "1" { w.isInspectable = true }
        window.contentView!.addSubview(w)
        web = w
        w.load(URLRequest(url: Host.origin))
    }

    func webView(_ webView: WKWebView, start task: WKURLSchemeTask) {
        let types = ["html": "text/html", "js": "text/javascript", "css": "text/css", "woff2": "font/woff2", "ttf": "font/ttf", "png": "image/png", "svg": "image/svg+xml", "txt": "text/plain"]
        guard let url = task.request.url, url.host == "app" else { task.didFailWithError(URLError(.badURL)); return }
        let rel = url.path.split(separator: "/").map(String.init)
        let file = rel.reduce(webDir) { $0.appendingPathComponent($1) }.standardizedFileURL
        guard !rel.contains(".."), file.path.hasPrefix(webDir.standardizedFileURL.path + "/"),
              let mime = types[file.pathExtension.lowercased()], let data = try? Data(contentsOf: file) else {
            task.didFailWithError(URLError(.fileDoesNotExist)); return
        }
        task.didReceive(URLResponse(url: url, mimeType: mime, expectedContentLength: data.count, textEncodingName: mime.hasPrefix("text") ? "utf-8" : nil))
        task.didReceive(data); task.didFinish()
    }
    func webView(_ webView: WKWebView, stop task: WKURLSchemeTask) {}

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction, decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        guard let url = action.request.url else { decisionHandler(.cancel); return }
        if url.scheme == "goblin" { decisionHandler(.allow); return }
        decisionHandler(.cancel); Host.openUrl(url.absoluteString)
    }
    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration, for action: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
        if let u = action.request.url { Host.openUrl(u.absoluteString) }
        return nil
    }

    // The shells live here, not in the page: if the web content process dies, reload and the page
    // rebuilds every tab from sendInit + the output replay.
    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        Log.write("web content process ended")
        pageReady = false
        if !quitting { webView.load(URLRequest(url: Host.origin)) }
    }

    private func js(_ code: String) { web?.evaluateJavaScript(code, completionHandler: nil) }
    private static func json(_ o: Any) -> String? {
        guard let d = try? JSONSerialization.data(withJSONObject: o, options: [.fragmentsAllowed, .withoutEscapingSlashes]) else { return nil }
        return String(data: d, encoding: .utf8)
    }
    private func send(_ o: [String: Any]) { if let j = Host.json(o) { js("window.__goblin(\(j));0") } }

    // ---------------------------------------------------------------- messages
    func userContentController(_ controller: WKUserContentController, didReceive message: WKScriptMessage) {
        guard message.frameInfo.isMainFrame, message.frameInfo.request.url?.scheme == "goblin", let m = message.body as? [String: Any] else { return }
        onMessage(m)
    }

    private func onMessage(_ m: [String: Any]) {
        func S(_ k: String) -> String? { m[k] as? String }
        func N(_ k: String) -> Int {
            guard let n = m[k] as? NSNumber, n.doubleValue.isFinite else { return 0 }
            return Int(max(-32768, min(32767, n.doubleValue)))
        }
        let id = S("id") ?? ""
        let tab = tabs[id]
        switch S("type") ?? "" {
        case "ready":
            pageReady = true; sendInit()
            if statsTimer == nil { statsTimer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] _ in self?.pushStats() } }
        case "places": sendPlaces()
        case "dirs": sendDirs(S("path"))
        case "spawn": spawn(id, S("shell"), S("cwd"), S("extra"), N("cols"), N("rows"), S("prof"))
        case "restart":
            if let t = tab { kill(t); spawn(id, t.shell.id, t.cwd, t.extra, N("cols"), N("rows"), t.prof) }
        case "input": tab?.pty?.write(S("data") ?? "")
        case "resize": tab?.pty?.resize(columns: N("cols"), rows: N("rows"))
        case "ack":
            if let t = tab, let n = m["n"] as? NSNumber {
                t.inflight = max(0, t.inflight - n.intValue)
                release(t)
            }
        case "cwd":
            if let t = tab, let here = S("cwd"), Places.isDir(here) { t.here = here; t.branchAt = .distantPast }
        case "close":
            if let t = tab { remember(t); kill(t); tabs.removeValue(forKey: id); pending.removeValue(forKey: id); state.save() }
        case "reopen": send(["type": "history", "history": state.history])
        case "explorer":
            if let p = S("path"), Places.isDir(p) { NSWorkspace.shared.selectFile(nil, inFileViewerRootedAtPath: p) }
        case "open": Host.openUrl(S("url"))
        case "drag":
            // the page reports the press after the fact: drag only while the button is still down
            if NSEvent.pressedMouseButtons & 1 != 0, let e = lastDown { window.performDrag(with: e) }
        case "max": titleDoubleClick()
        case "min": window.miniaturize(nil)
        case "quit": quitting = true; NSApp.terminate(nil)
        case "dictate":
            window.makeKeyAndOrderFront(nil)
            NSApp.sendAction(Selector(("startDictation:")), to: nil, from: nil)
        case "attention": if !NSApp.isActive { NSApp.requestUserAttention(.informationalRequest) }
        case "progress": NSApp.dockTile.badgeLabel = [1: "…", 2: "●"][N("state")]
        case "active": activeId = id
        case "font": state.fontSize = max(8, min(32, N("size")))
        case "settings": settings(m)
        case "fonts":
            DispatchQueue.global(qos: .userInitiated).async { let list = Places.monoFonts(); DispatchQueue.main.async { self.send(["type": "fonts", "list": list]) } }
        case "clip":
            if let s = S("text") { NSPasteboard.general.clearContents(); NSPasteboard.general.setString(s, forType: .string) }
        case "paste":
            if let s = NSPasteboard.general.string(forType: .string) { send(["type": "paste", "id": id, "text": s]) }
        default: break
        }
    }

    /// double-click on the title bar does what the system setting says (zoom by default)
    private func titleDoubleClick() {
        switch UserDefaults.standard.string(forKey: "AppleActionOnDoubleClick") {
        case "Minimize": window.miniaturize(nil)
        case "None": break
        default: window.zoom(nil)
        }
    }

    // the settings page sends its whole set on each change; anything out of range is ignored
    private func settings(_ m: [String: Any]) {
        func D(_ k: String, _ lo: Double, _ hi: Double, _ cur: Double) -> Double {
            guard let n = m[k] as? NSNumber, CFGetTypeID(n) != CFBooleanGetTypeID() else { return cur }
            let v = n.doubleValue; return v >= lo && v <= hi ? v : cur
        }
        func pick(_ k: String, _ cur: String, _ ok: [String]) -> String { (m[k] as? String).flatMap { ok.contains($0) ? $0 : nil } ?? cur }
        func name(_ v: Any?) -> String? { (v as? String).map { $0.trimmingCharacters(in: .whitespaces) }.flatMap { !$0.isEmpty && $0.count <= 64 ? $0 : nil } }
        func hex(_ v: Any?) -> String? { (v as? String).flatMap { $0.range(of: "^#[0-9a-fA-F]{6}$", options: .regularExpression) != nil ? $0 : nil } }
        func flag(_ k: String) -> Bool? { (m[k] as? NSNumber).flatMap { CFGetTypeID($0) == CFBooleanGetTypeID() ? $0.boolValue : nil } }
        func r2(_ v: Double) -> Double { (v * 100).rounded() / 100 }

        state.opacity = r2(D("opacity", 0.2, 1, state.opacity))
        state.backdrop = pick("backdrop", state.backdrop, ["clear", "blur", "mica"])
        if m.keys.contains("font") { state.font = name(m["font"]) }
        state.fontSize = Int(D("fontSize", 8, 32, Double(state.fontSize)))
        state.lineHeight = r2(D("lineHeight", 0.8, 2, state.lineHeight))
        state.cursor = pick("cursor", state.cursor, ["bar", "block", "underline"])
        if let b = flag("blink") { state.cursorBlink = b }
        if let b = flag("webgl") { state.webGL = b }
        if let b = flag("usage") { state.usage = b }
        if let b = flag("tokens") { state.tokenCounts = b }
        if let b = flag("agents") { state.agents = b }
        if let b = flag("rail") { state.rail = b }
        if let b = flag("railOpen") { state.railOpen = b }
        state.scrollback = Int(D("scrollback", 0, 200000, Double(state.scrollback)))
        if m.keys.contains("scheme") { state.scheme = name(m["scheme"]) ?? "DECK" }
        if m.keys.contains("accent") { state.accent = hex(m["accent"]) }
        if m.keys.contains("ui") { state.ui = name(m["ui"]) ?? "DECK" }
        if m.keys.contains("uiAccent") { state.uiAccent = hex(m["uiAccent"]) }
        if let pd = m["profiles"] as? [String: Any] {
            var next: [String: [String: Any]] = [:]
            for (k, v) in pd {
                guard let p = v as? [String: Any] else { continue }
                let s = name(p["scheme"]), a = hex(p["accent"])
                if s != nil || a != nil { next[k] = ["Scheme": s ?? NSNull(), "Accent": a ?? NSNull()] }
            }
            state.profiles = next
        }
        if let pl = m["presets"] as? [Any] {
            func str(_ p: [String: Any], _ k: String, _ max: Int) -> String? {
                (p[k] as? String).map { $0.trimmingCharacters(in: .whitespaces) }.flatMap { $0.isEmpty ? nil : String($0.prefix(max)) }
            }
            var next: [[String: Any]] = []
            for o in pl {
                guard next.count < 40, let p = o as? [String: Any], let pid = str(p, "id", 24), pid.range(of: "^[a-z0-9]+$", options: .regularExpression) != nil,
                      let sh = str(p, "shell", 64) else { continue }
                next.append(["Id": pid, "Shell": sh, "Name": str(p, "name", 40) ?? NSNull(), "Emoji": str(p, "emoji", 16) ?? NSNull(),
                             "Dir": str(p, "dir", 1024) ?? NSNull(), "Args": str(p, "args", 1024) ?? NSNull(),
                             "Scheme": name(p["scheme"]) ?? NSNull(), "Accent": hex(p["accent"]) ?? NSNull()])
            }
            state.presets = next
        }
        state.save()
        applyGlass()
    }

    // Opacity below 1: the page paints its surfaces with alpha over a transparent window, which shows
    // the desktop (clear) or a system blur behind it (blur, or the lighter "mica" material).
    private func applyGlass() {
        let glassy = state.opacity < 0.995
        window.isOpaque = !glassy
        window.backgroundColor = glassy ? .clear : Host.bg
        effect.isHidden = !glassy || state.backdrop == "clear"
        effect.material = state.backdrop == "mica" ? .underWindowBackground : .hudWindow
        window.invalidateShadow()
    }

    private func sendInit() {
        shells = Shells.detect()
        let profiles = state.profiles.mapValues { ["scheme": $0["Scheme"] ?? NSNull(), "accent": $0["Accent"] ?? NSNull()] }
        let presets = state.presets.map { p -> [String: Any] in
            ["id": p["Id"] ?? NSNull(), "name": p["Name"] ?? NSNull(), "emoji": p["Emoji"] ?? NSNull(), "shell": p["Shell"] ?? NSNull(),
             "dir": p["Dir"] ?? NSNull(), "args": p["Args"] ?? NSNull(), "scheme": p["Scheme"] ?? NSNull(), "accent": p["Accent"] ?? NSNull()]
        }
        let look: [String: Any] = [
            "opacity": state.opacity, "backdrop": state.backdrop, "cursor": state.cursor, "blink": state.cursorBlink, "scrollback": state.scrollback,
            "scheme": state.scheme, "accent": state.accent ?? NSNull(), "ui": state.ui, "uiAccent": state.uiAccent ?? NSNull(),
            "usage": state.usage, "tokens": state.tokenCounts, "agents": state.agents, "rail": state.rail, "railOpen": state.railOpen, "schemes": state.schemes, "profiles": profiles, "presets": presets,
        ]
        let list = tabs.values.sorted { $0.order < $1.order }.map { t -> [String: Any] in
            ["id": t.id, "shell": t.shell.id, "cwd": t.cwd, "extra": t.extra, "prof": t.prof ?? NSNull(), "here": t.here ?? NSNull(),
             "branch": t.branch ?? NSNull(), "pid": t.pty?.pid ?? 0, "code": t.exitCode.map { Int($0) as Any } ?? NSNull(), "running": t.pty != nil]
        }
        send(["type": "init", "platform": "mac", "shells": shells.map { $0.json }, "fontSize": state.fontSize, "font": state.font ?? NSNull(),
              "lineHeight": state.lineHeight, "webgl": state.webGL && ProcessInfo.processInfo.environment["GOBLIN_NOGL"] != "1",
              "look": look, "lastShell": state.lastShell, "home": Places.home, "recent": state.recentPlaces(), "history": state.history,
              "max": window.isZoomed, "active": activeId ?? NSNull(), "tabs": list])
        winState(force: true)
        replay()
        let args = launchArgs; launchArgs = nil
        handleArgs(args)
        lastUsage = nil; pushUsage()
    }

    /// a light list of tabs to reopen in one click: shell, folder, args (nothing reopens by itself)
    private func remember(_ t: Tab) {
        guard let s = t.shell else { return }
        var h = state.history.filter { !($0["Shell"] as? String == s.id && ($0["Cwd"] as? String)?.lowercased() == t.cwd.lowercased() &&
                                         ($0["Extra"] as? String ?? "") == t.extra && $0["Prof"] as? String == t.prof) }
        h.insert(["Shell": s.id, "Cwd": t.cwd, "Extra": t.extra, "Prof": t.prof ?? NSNull(), "T": Places.ms(Date())], at: 0)
        state.history = Array(h.prefix(12))
    }

    // ---------------------------------------------------------------- claude usage
    // Claude Code caches its own plan utilization in ~/.claude.json; read it, never fetch it.
    private var lastUsage: Date?
    private func pushUsage() {
        guard state.usage else { lastUsage = nil; return }
        let file = Places.home + "/.claude.json"
        guard let mt = (try? FileManager.default.attributesOfItem(atPath: file))?[.modificationDate] as? Date, mt != lastUsage else { return }
        lastUsage = mt
        DispatchQueue.global(qos: .utility).async {
            guard let data = FileManager.default.contents(atPath: file), let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
                DispatchQueue.main.async { self.lastUsage = nil }; return // mid-write: try again next tick
            }
            guard let cache = root["cachedUsageUtilization"] as? [String: Any], let u = cache["utilization"] as? [String: Any] else { return }
            var windows: [[String: Any]] = []
            for key in ["five_hour", "seven_day", "seven_day_opus", "seven_day_sonnet"] {
                guard let w = u[key] as? [String: Any], let pct = (w["utilization_precise"] as? NSNumber) ?? (w["utilization"] as? NSNumber) else { continue }
                windows.append(["key": key, "pct": pct.doubleValue, "resets": w["resets_at"] as? String ?? NSNull()])
            }
            let fetched = (cache["fetchedAtMs"] as? NSNumber)?.int64Value ?? 0
            DispatchQueue.main.async { self.send(["type": "usage", "fetched": fetched, "windows": windows]) }
        }
    }

    private func sendPlaces() {
        let roots = state.roots, recent = state.recentPlaces()
        DispatchQueue.global(qos: .userInitiated).async {
            let cc = Places.claudeProjects(), rf = Places.rootFolders(roots)
            DispatchQueue.main.async { self.send(["type": "places", "recent": recent, "cc": cc, "roots": rf]) }
        }
    }

    private func sendDirs(_ path: String?) {
        DispatchQueue.global(qos: .userInitiated).async {
            let ok = path.map { Places.isDir($0) } ?? false
            let items = ok ? Places.children(path!) : []
            DispatchQueue.main.async { self.send(["type": "dirs", "path": path ?? NSNull(), "ok": ok, "items": items]) }
        }
    }

    // ---------------------------------------------------------------- tabs
    private func spawn(_ id: String, _ shellId: String?, _ cwdIn: String?, _ extra: String?, _ cols: Int, _ rows: Int, _ prof: String?) {
        guard !id.isEmpty, let shell = shells.first(where: { $0.id == shellId }) else { send(["type": "error", "id": id, "msg": "unknown shell"]); return }
        var cwd = (cwdIn?.isEmpty == false ? cwdIn! : Places.home)
        cwd = ((cwd as NSString).expandingTildeInPath as NSString).standardizingPath
        guard Places.isDir(cwd) else { send(["type": "error", "id": id, "msg": "no such folder: " + cwd]); return }
        let t = tabs[id] ?? Tab(id: id); tabs[id] = t
        t.shell = shell; t.cwd = cwd; t.extra = extra ?? ""; t.prof = prof; t.here = nil; t.exitCode = nil
        t.ring = Data(); t.carry = Data(); t.inflight = 0; release(t, all: true)
        t.gen += 1; let gen = t.gen
        pending.removeValue(forKey: id)
        let cmd = Shells.command(shell, extra: t.extra)
        do {
            let pty = try Pty(path: cmd.path, argv: cmd.argv, cwd: cwd, env: Shells.environment(cwd: cwd), columns: max(20, cols), rows: max(5, rows),
                output: { [weak self, weak t] data, resume in
                    DispatchQueue.main.async {
                        guard let self, let t, t.gen == gen else { resume(); return }
                        self.queue(t, data, resume)
                    }
                },
                exited: { [weak self, weak t] code in
                    DispatchQueue.main.async {
                        guard let self, let t, t.gen == gen else { return }
                        self.flush(); t.exitCode = code; self.send(["type": "exit", "id": id, "code": Int(code)])
                        t.gen += 1; t.pty = nil; self.release(t, all: true)
                    }
                })
            t.pty = pty; t.claude = ClaudeWatch(started: pty.started); t.lastCpu = 0; t.lastCpuAt = Date()
            (t.branch, t.worktree) = Places.gitBranch(cwd); t.branchAt = Date()
            state.lastShell = shell.id; state.touch(cwd); state.save()
            send(["type": "started", "id": id, "pid": Int(pty.pid), "cwd": cwd, "branch": t.branch ?? NSNull(), "cmd": cmd.display])
        } catch {
            send(["type": "error", "id": id, "msg": "\(error)"])
        }
    }

    private func kill(_ t: Tab, grace: Double = 2) { t.gen += 1; let p = t.pty; t.pty = nil; release(t, all: true); p?.close(grace: grace) }

    private let inflightCap = 4 << 20 // chars

    // Output arrives on the main thread a batch at a time. While the page is more than inflightCap
    // chars behind, the batch's resume is held, so the PTY reader stays suspended and the child stalls
    // on its full PTY until xterm catches up (the page acks what it has written).
    private func queue(_ t: Tab, _ data: Data, _ resume: @escaping () -> Void) {
        t.ring.append(data)
        if t.ring.count > ringCap { trim(t) }
        var bytes = t.carry; bytes.append(data)
        let cut = Host.completeUTF8(bytes)
        t.carry = cut < bytes.count ? bytes.subdata(in: cut..<bytes.count) : Data()
        let text = String(decoding: bytes.prefix(cut), as: UTF8.self)
        if !text.isEmpty { pending[t.id, default: ""] += text }
        if !flushQueued { flushQueued = true; DispatchQueue.main.async { self.flush() } }
        if pageReady && t.inflight > inflightCap { t.waiting.append(resume) } else { resume() }
    }

    private func release(_ t: Tab, all: Bool = false) {
        guard all || t.inflight <= inflightCap, !t.waiting.isEmpty else { return }
        let w = t.waiting; t.waiting = []; w.forEach { $0() }
    }

    /// bytes of `d` that end on a whole UTF-8 sequence
    static func completeUTF8(_ d: Data) -> Int {
        let n = d.count
        var i = n - 1, back = 0
        while i >= 0 && back < 4 {
            let b = d[d.startIndex + i]
            if b & 0xC0 != 0x80 { // a lead byte (or ASCII)
                let need = b & 0x80 == 0 ? 1 : b & 0xE0 == 0xC0 ? 2 : b & 0xF0 == 0xE0 ? 3 : b & 0xF8 == 0xF0 ? 4 : 1
                return back + 1 >= need ? n : i
            }
            i -= 1; back += 1
        }
        return n
    }

    private func flush() {
        flushQueued = false
        guard pageReady else { pending.removeAll(); return } // the ring replays it once the page is back
        var batch: [String] = []
        for (id, text) in pending where !text.isEmpty {
            guard let t = tabs[id] else { continue }
            let data = text.replacingOccurrences(of: "\0", with: " ")
            t.inflight += data.utf16.count
            batch.append("\u{1}" + id + "\u{1}" + data)
        }
        pending.removeAll()
        if !batch.isEmpty, let j = Host.json(batch) { js("window.__goblinMany(\(j));0") }
    }

    private let ringCap = 1 << 20, ringKeep = 768 << 10
    private func trim(_ t: Tab) {
        var cut = t.ring.count - ringKeep
        if let nl = t.ring[(t.ring.startIndex + cut)...].firstIndex(of: UInt8(ascii: "\n")) { cut = nl - t.ring.startIndex + 1 } // start the kept tail on a line boundary
        t.ring = t.ring.subdata(in: (t.ring.startIndex + cut)..<t.ring.endIndex)
    }

    // after a page rebuild: every tab's recent output (the page then nudges the size so full-screen
    // apps like Claude Code repaint)
    private func replay() {
        var batch: [String] = []
        for t in tabs.values.sorted(by: { $0.order < $1.order }) {
            t.inflight = 0
            guard !t.ring.isEmpty else { continue }
            let data = String(decoding: t.ring, as: UTF8.self).replacingOccurrences(of: "\0", with: " ")
            t.inflight = data.utf16.count
            batch.append("\u{1}" + t.id + "\u{1}" + data)
        }
        if !batch.isEmpty, let j = Host.json(batch) { js("window.__goblinMany(\(j));0") }
    }

    // ---------------------------------------------------------------- stats
    private var lastSys: (UInt64, UInt64)?
    private func pushStats() {
        guard pageReady else { return }
        let now = Date()
        // every live tab's session, from one pass over the process table
        var sids = Set<pid_t>()
        for t in tabs.values { if let p = t.pty { sids.insert(p.pid) } }
        var members: [pid_t: [pid_t]] = [:]
        if !sids.isEmpty {
            var all = [pid_t](repeating: 0, count: 8192)
            let n = goblin_all_pids(&all, Int32(all.count))
            for i in 0..<Int(n) where all[i] > 0 {
                let s = getsid(all[i])
                if sids.contains(s) { members[s, default: []].append(all[i]) }
            }
        }
        let ncpu = Double(ProcessInfo.processInfo.activeProcessorCount)
        var per: [String: Any] = [:]
        for t in tabs.values {
            guard let p = t.pty else { continue }
            let pids = members[p.pid] ?? [p.pid]
            var cpuNs: UInt64 = 0, mem: UInt64 = 0
            for pid in pids { var c: UInt64 = 0, f: UInt64 = 0; if goblin_proc_usage(pid, &c, &f) == 0 { cpuNs += c; mem += f } }
            var cpu = 0.0
            let dt = now.timeIntervalSince(t.lastCpuAt) * 1e9 * ncpu
            if t.lastCpu > 0, dt > 0, cpuNs >= t.lastCpu { cpu = min(1, Double(cpuNs - t.lastCpu) / dt) }
            t.lastCpu = cpuNs; t.lastCpuAt = now
            // the prompt's folder, read from the shell itself: zsh and bash don't report it (OSC 7) on macOS
            var buf = [CChar](repeating: 0, count: 1024)
            if goblin_proc_cwd(p.pid, &buf, Int32(buf.count)) == 0 {
                let here = String(cString: buf)
                if here != (t.here ?? t.cwd) { t.here = here; t.branchAt = .distantPast }
            }
            let tk = state.tokenCounts, ag = state.agents
            if tk || ag { t.claude?.poll(pids, agents: ag) }
            if now.timeIntervalSince(t.branchAt) > 10 { (t.branch, t.worktree) = Places.gitBranch(t.here ?? t.cwd); t.branchAt = now }
            var row: [String: Any] = ["cpu": cpu, "mem": mem, "procs": pids.count, "up": Int(now.timeIntervalSince(p.started) * 1000)]
            row["branch"] = t.branch ?? NSNull(); row["wt"] = t.worktree ?? NSNull(); row["here"] = t.here ?? NSNull()
            let tok: Any? = tk ? t.claude?.tokens() : nil, cc: Any? = ag ? t.claude?.agentTree() : nil, rc: Any? = tk || ag ? t.claude?.remote() : nil
            row["tok"] = tok ?? NSNull(); row["cc"] = cc ?? NSNull(); row["rc"] = rc ?? NSNull()
            per[t.id] = row
        }
        var app: UInt64 = 0, c: UInt64 = 0, f: UInt64 = 0
        if goblin_proc_usage(getpid(), &c, &f) == 0 { app += f }
        if let wp = (web?.value(forKey: "_webProcessIdentifier") as? NSNumber)?.int32Value, wp > 0, goblin_proc_usage(wp, &c, &f) == 0 { app += f }
        var busy: UInt64 = 0, total: UInt64 = 0, sys = 0.0
        if goblin_cpu_ticks(&busy, &total) == 0 {
            if let l = lastSys, total > l.1 { sys = Double(busy - l.0) / Double(total - l.1) }
            lastSys = (busy, total)
        }
        var used: UInt64 = 0, memTotal: UInt64 = 1
        _ = goblin_memory(&used, &memTotal)
        send(["type": "stats", "cpu": sys, "memUsed": used, "memTotal": memTotal, "app": app, "tabs": per])
        pushUsage()
    }

    // ---------------------------------------------------------------- window
    private func winState(force: Bool = false) {
        guard pageReady else { return }
        let fs = window.styleMask.contains(.fullScreen), max = window.isZoomed
        if !force, let l = lastWin, l == (max, fs) { return }
        lastWin = (max, fs)
        send(["type": "win", "max": max, "fs": fs])
    }
    func windowDidResize(_ notification: Notification) { winState(); placeLights() }
    func windowDidBecomeKey(_ notification: Notification) { placeLights() }
    func windowDidResignKey(_ notification: Notification) { placeLights() }

    /// the window buttons share the page's 34 px title bar: centre them on the tabs (which sit at
    /// its bottom, 20 px down) rather than on AppKit's own 28 px bar
    func placeLights() {
        for kind in [NSWindow.ButtonType.closeButton, .miniaturizeButton, .zoomButton] {
            guard let b = window.standardWindowButton(kind), let sv = b.superview else { continue }
            let y = (sv.isFlipped ? 20 - b.frame.height / 2 : sv.bounds.height - 20 - b.frame.height / 2).rounded()
            if b.frame.origin.y != y { b.setFrameOrigin(NSPoint(x: b.frame.origin.x, y: y)) }
        }
    }
    func windowDidEnterFullScreen(_ notification: Notification) { winState() }
    func windowDidExitFullScreen(_ notification: Notification) { winState(); placeLights() }
    func windowWillStartLiveResize(_ notification: Notification) { if pageReady { send(["type": "sizing", "on": true]) } }
    func windowDidEndLiveResize(_ notification: Notification) { if pageReady { send(["type": "sizing", "on": false]) } }

    /// a running tab makes the page confirm first (KILL n); the page answers with 'quit'
    func shouldClose() -> Bool {
        if !quitting && pageReady && tabs.values.contains(where: { $0.pty != nil }) {
            window.makeKeyAndOrderFront(nil)
            send(["type": "quit-request"]); return false
        }
        return true
    }
    func windowShouldClose(_ sender: NSWindow) -> Bool {
        if shouldClose() { quitting = true; NSApp.terminate(nil) }
        return false
    }

    /// on quit: save, remember open tabs (nothing auto-reopens), hang up every session and give them
    /// a moment to exit before the rest is killed
    func shutdown() {
        guard !closedOut else { return }
        closedOut = true
        statsTimer?.invalidate()
        state.max = window.isZoomed
        let f = window.styleMask.contains(.fullScreen) ? (state.bounds.map { NSRect(x: $0[0], y: $0[1], width: $0[2], height: $0[3]) } ?? window.frame) : window.frame
        state.bounds = [f.origin.x, f.origin.y, f.width, f.height].map { $0.rounded() }
        for t in tabs.values.sorted(by: { $0.order > $1.order }) { remember(t) }
        state.save()
        window.orderOut(nil)
        let group = DispatchGroup()
        for t in tabs.values { if let p = t.pty { group.enter(); t.pty = nil; p.close(grace: 1.5) { group.leave() } } }
        _ = group.wait(timeout: .now() + 2.5)
    }

    static func openUrl(_ s: String?) {
        guard let s, s.hasPrefix("https://") || s.hasPrefix("http://"), let u = URL(string: s) else { return }
        NSWorkspace.shared.open(u)
    }

    // second launches (and folders opened on the app) hand their args to this window
    func handleArgs(_ args: [String]?) {
        guard let args, !args.isEmpty else { return }
        if !pageReady { launchArgs = (launchArgs ?? []) + args; return } // replayed by sendInit
        var shell: String?, dir: String?
        var i = 0
        while i < args.count {
            if (args[i] == "-s" || args[i] == "--shell"), i + 1 < args.count { shell = args[i + 1]; i += 2; continue }
            let p = ((args[i] as NSString).expandingTildeInPath as NSString).standardizingPath
            if Places.isDir(p) { dir = p }
            i += 1
        }
        if window.isMiniaturized { window.deminiaturize(nil) }
        window.makeKeyAndOrderFront(nil); NSApp.activate(ignoringOtherApps: true)
        if shell != nil || dir != nil { send(["type": "launch", "shell": shell ?? NSNull(), "dir": dir ?? NSNull()]) }
    }

    /// menu commands the page handles (Settings…, New Tab, NAV)
    func command(_ name: String) { if pageReady { send(["type": "cmd", "name": name]) } }

    /// test hook (GOBLIN_EVAL=1): run JS in the page and return its JSON result
    func evaluate(_ code: String, _ done: @escaping (String) -> Void) {
        web.callAsyncJavaScript(code, arguments: [:], in: nil, in: .page) { r in
            switch r {
            case .success(let v): done(Host.json(v) ?? String(describing: v))
            case .failure(let e): done("error: \(e)")
            }
        }
    }
}

/// WKUserContentController keeps its handlers strongly
private final class WeakHandler: NSObject, WKScriptMessageHandler {
    weak var target: WKScriptMessageHandler?
    init(_ t: WKScriptMessageHandler) { target = t }
    func userContentController(_ c: WKUserContentController, didReceive m: WKScriptMessage) { target?.userContentController(c, didReceive: m) }
}
