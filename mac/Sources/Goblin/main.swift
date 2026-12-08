import AppKit
import Darwin

// ---------------------------------------------------------------- second launches
/// One window per user (per GOBLIN_PROFILE): a second launch hands its args to the running one over a
/// Unix socket that only this user can reach (the Windows host's named pipe).
enum Handoff {
    static var path: String { State.dir.appendingPathComponent("open.sock").path }

    static func address(_ p: String) -> sockaddr_un? {
        var a = sockaddr_un(); a.sun_family = sa_family_t(AF_UNIX)
        let bytes = Array(p.utf8)
        guard bytes.count < MemoryLayout.size(ofValue: a.sun_path) else { return nil }
        withUnsafeMutableBytes(of: &a.sun_path) { buf in for (i, b) in bytes.enumerated() { buf[i] = b } }
        return a
    }

    static func connect() -> Int32? {
        guard var a = address(path) else { return nil }
        let fd = socket(AF_UNIX, SOCK_STREAM, 0)
        guard fd >= 0 else { return nil }
        let ok = withUnsafePointer(to: &a) { $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { Darwin.connect(fd, $0, socklen_t(MemoryLayout<sockaddr_un>.size)) } }
        if ok != 0 { close(fd); return nil }
        return fd
    }

    /// relative folders resolve here, not against the running window's cwd
    static func forward(_ args: [String]) -> Bool {
        guard let fd = connect() else { return false }
        defer { close(fd) }
        let cwd = FileManager.default.currentDirectoryPath
        let full = args.map { a -> String in
            let p = a.hasPrefix("/") || a.hasPrefix("~") ? (a as NSString).expandingTildeInPath : (cwd as NSString).appendingPathComponent(a)
            return Places.isDir(p) ? (p as NSString).standardizingPath : a
        }
        let b = Array((full.joined(separator: "\n") + "\n").utf8)
        return b.withUnsafeBytes { write(fd, $0.baseAddress, $0.count) } == b.count
    }

    static func listen(_ handle: @escaping (String, Int32) -> Void) {
        try? FileManager.default.createDirectory(at: State.dir, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        unlink(path)
        guard var a = address(path) else { return }
        let fd = socket(AF_UNIX, SOCK_STREAM, 0)
        guard fd >= 0 else { return }
        let old = umask(0o077)
        let ok = withUnsafePointer(to: &a) { $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { bind(fd, $0, socklen_t(MemoryLayout<sockaddr_un>.size)) } }
        umask(old)
        guard ok == 0, Darwin.listen(fd, 8) == 0 else { close(fd); return }
        Thread {
            while true {
                let c = accept(fd, nil, nil)
                if c < 0 { if errno == EINTR { continue }; usleep(200_000); continue }
                // bounded read so a stalled client can't wedge the handoff
                var tv = timeval(tv_sec: 2, tv_usec: 0)
                setsockopt(c, SOL_SOCKET, SO_RCVTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))
                var data = Data(), buf = [UInt8](repeating: 0, count: 8192)
                while data.count < 1 << 20 {
                    let n = read(c, &buf, buf.count)
                    if n <= 0 { break }
                    data.append(contentsOf: buf[0..<n])
                    if !data.starts(with: [1]) && data.count >= 8192 { break }
                    if data.starts(with: [1]), data.last == 0 { break }
                }
                handle(String(decoding: data, as: UTF8.self), c)
            }
        }.start()
    }
}

// ---------------------------------------------------------------- app
final class AppDelegate: NSObject, NSApplicationDelegate {
    var host: Host!
    let args: [String]
    init(args: [String]) { self.args = args }

    func applicationDidFinishLaunching(_ n: Notification) {
        buildMenu()
        NSApp.servicesProvider = self
        NSUpdateDynamicServices()
        host = Host(args: args)
        Handoff.listen { [weak self] msg, fd in
            // "\u{1}eval\n<js>\0": the test hook, only with GOBLIN_EVAL=1
            if msg.hasPrefix("\u{1}eval\n") {
                guard ProcessInfo.processInfo.environment["GOBLIN_EVAL"] == "1" else { close(fd); return }
                let code = String(msg.dropFirst(6).dropLast())
                DispatchQueue.main.async {
                    self?.host.evaluate(code) { out in
                        let b = Array((out + "\n").utf8); _ = b.withUnsafeBytes { write(fd, $0.baseAddress, $0.count) }; close(fd)
                    }
                }
                return
            }
            close(fd)
            let lines = msg.split(separator: "\n").map(String.init).filter { !$0.isEmpty }
            DispatchQueue.main.async { self?.host.handleArgs(lines) }
        }
        host.window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply { host.shouldClose() ? .terminateNow : .terminateCancel }
    func applicationWillTerminate(_ n: Notification) { host.shutdown(); unlink(Handoff.path) }
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool { host.window.makeKeyAndOrderFront(nil); return true }

    // folders dropped on the Dock icon, `open -a Goblin <folder>`, Open With
    func application(_ application: NSApplication, open urls: [URL]) {
        host?.handleArgs(urls.filter { $0.isFileURL }.map { $0.path })
    }

    // Finder > Services > New Goblin Tab Here (the Windows host's "Goblin here")
    @objc func openFolder(_ pboard: NSPasteboard, userData: String?, error: AutoreleasingUnsafeMutablePointer<NSString?>) {
        let urls = pboard.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL] ?? []
        let dirs = urls.map { url -> String in Places.isDir(url.path) ? url.path : url.deletingLastPathComponent().path }
        if let d = dirs.first { host.handleArgs([d]) }
    }

    @objc func newTab(_ s: Any?) { host.command("launch") }
    @objc func showNav(_ s: Any?) { host.command("nav") }
    @objc func showSettings(_ s: Any?) { host.command("settings") }

    private func buildMenu() {
        let main = NSMenu()
        func sub(_ title: String, _ items: [NSMenuItem]) { let m = NSMenu(title: title); items.forEach(m.addItem); let i = NSMenuItem(); i.submenu = m; main.addItem(i) }
        func item(_ t: String, _ a: Selector?, _ k: String = "", _ mods: NSEvent.ModifierFlags = .command) -> NSMenuItem {
            let i = NSMenuItem(title: t, action: a, keyEquivalent: k); i.keyEquivalentModifierMask = mods; return i
        }
        sub("Goblin", [
            item("About Goblin", #selector(NSApplication.orderFrontStandardAboutPanel(_:))), .separator(),
            item("Settings…", #selector(showSettings(_:)), ","), .separator(),
            { let i = item("Services", nil); i.submenu = NSMenu(); NSApp.servicesMenu = i.submenu; return i }(), .separator(),
            item("Hide Goblin", #selector(NSApplication.hide(_:)), "h"),
            item("Hide Others", #selector(NSApplication.hideOtherApplications(_:)), "h", [.command, .option]),
            item("Show All", #selector(NSApplication.unhideAllApplications(_:))), .separator(),
            item("Quit Goblin", #selector(NSApplication.terminate(_:)), "q"),
        ])
        // the page takes ⌘T / ⌘W / ⌘C / ⌘V itself when a terminal has focus; these cover the launcher's
        // text fields and discoverability
        sub("Shell", [item("New Tab", #selector(newTab(_:)), "t"), item("NAV", #selector(showNav(_:)), "`", .control)])
        sub("Edit", [
            item("Undo", Selector(("undo:")), "z"), item("Redo", Selector(("redo:")), "z", [.command, .shift]), .separator(),
            item("Cut", #selector(NSText.cut(_:)), "x"), item("Copy", #selector(NSText.copy(_:)), "c"),
            item("Paste", #selector(NSText.paste(_:)), "v"), item("Select All", #selector(NSText.selectAll(_:)), "a"),
        ])
        sub("Window", [
            item("Minimize", #selector(NSWindow.performMiniaturize(_:)), "m"), item("Zoom", #selector(NSWindow.performZoom(_:))),
            item("Enter Full Screen", #selector(NSWindow.toggleFullScreen(_:)), "f", [.command, .control]),
        ])
        NSApp.mainMenu = main
        NSApp.windowsMenu = main.items.last?.submenu
    }
}

// ---------------------------------------------------------------- start
let args = Array(CommandLine.arguments.dropFirst()).filter { !$0.hasPrefix("-psn_") && !$0.hasPrefix("-NS") && !$0.hasPrefix("-Apple") }
if Handoff.forward(args) { exit(0) }

// Run from a terminal (the `goblin` command), the binary hands itself to LaunchServices so the app
// starts detached, with a clean environment, like a Dock launch.
if getppid() != 1, isatty(STDIN_FILENO) != 0, ProcessInfo.processInfo.environment["GOBLIN_NO_DETACH"] != "1",
   Bundle.main.bundleURL.pathExtension == "app" {
    let cwd = FileManager.default.currentDirectoryPath
    let full = args.map { a -> String in
        let p = a.hasPrefix("/") || a.hasPrefix("~") ? (a as NSString).expandingTildeInPath : (cwd as NSString).appendingPathComponent(a)
        return Places.isDir(p) ? (p as NSString).standardizingPath : a
    }
    let p = Process()
    p.executableURL = URL(fileURLWithPath: "/usr/bin/open")
    p.arguments = ["-a", Bundle.main.bundlePath] + (full.isEmpty ? [] : ["--args"] + full)
    try? p.run(); p.waitUntilExit()
    exit(p.terminationStatus)
}

DispatchQueue.global(qos: .userInitiated).async { Shells.findClaude(override: State.load().claude) }
let app = NSApplication.shared
let delegate = AppDelegate(args: args)
app.delegate = delegate
app.setActivationPolicy(.regular)
app.run()
