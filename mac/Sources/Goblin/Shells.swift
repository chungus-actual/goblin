import Foundation

/// A shell the launcher offers. The page reads these by the same (PascalCase) keys as on Windows.
struct Shell {
    let id: String, label: String, short: String, kind: String, exe: String
    var json: [String: Any] { ["Id": id, "Label": label, "Short": short, "Kind": kind, "Exe": exe, "Args": ""] }
}

enum Shells {
    static let loginShell: String = {
        let s = getpwuid(getuid()).flatMap { $0.pointee.pw_shell }.map { String(cString: $0) } ?? "/bin/zsh"
        return s.hasPrefix("/") && access(s, X_OK) == 0 ? s : "/bin/zsh"
    }()

    /// `claude` isn't on a GUI app's PATH: look where its installers put it, then ask the login shell
    /// (once, in the background at launch).
    private static var claudeFound: String?
    private static let claudeLock = NSLock()
    static func findClaude(override: String?) {
        let home = NSHomeDirectory()
        let known = [override, home + "/.local/bin/claude", home + "/.claude/local/claude", "/opt/homebrew/bin/claude",
                     "/usr/local/bin/claude", home + "/.npm-global/bin/claude", home + "/.bun/bin/claude"]
        var found = known.compactMap { $0 }.first { access($0, X_OK) == 0 }
        if found == nil, let out = run(loginShell, ["-l", "-c", "command -v claude"], timeout: 4) {
            found = out.split(separator: "\n").map(String.init).last { $0.hasPrefix("/") && access($0, X_OK) == 0 }
        }
        claudeLock.lock(); claudeFound = found; claudeLock.unlock()
        claudeDone.signal()
    }
    private static let claudeDone = DispatchSemaphore(value: 0)
    private static var claudeWaited = false

    static func detect() -> [Shell] {
        // the first init waits (briefly) for the launch-time lookup
        if !claudeWaited { claudeWaited = true; if claudeDone.wait(timeout: .now() + 3) == .success { claudeDone.signal() } }
        var list: [Shell] = []
        claudeLock.lock(); let claude = claudeFound; claudeLock.unlock()
        if let claude { list.append(Shell(id: "cc", label: "CLAUDE CODE", short: "CC", kind: "cc", exe: claude)) }
        var seen = Set<String>()
        func add(_ id: String, _ label: String, _ kind: String, _ paths: [String]) {
            guard !seen.contains(id), let p = paths.first(where: { access($0, X_OK) == 0 }) else { return }
            seen.insert(id)
            list.append(Shell(id: id, label: label, short: id.uppercased(), kind: kind, exe: p))
        }
        let known: [(String, String, String, [String])] = [
            ("zsh", "ZSH", "zsh", ["/bin/zsh"]),
            ("bash", "BASH", "bash", ["/opt/homebrew/bin/bash", "/usr/local/bin/bash", "/bin/bash"]),
            ("fish", "FISH", "fish", ["/opt/homebrew/bin/fish", "/usr/local/bin/fish"]),
            ("nu", "NUSHELL", "nu", ["/opt/homebrew/bin/nu", "/usr/local/bin/nu", NSHomeDirectory() + "/.cargo/bin/nu"]),
            ("pwsh", "POWERSHELL 7", "pwsh", ["/opt/homebrew/bin/pwsh", "/usr/local/bin/pwsh", "/usr/local/microsoft/powershell/7/pwsh"]),
        ]
        // the user's login shell first (at its own path), then the rest
        let mine = (loginShell as NSString).lastPathComponent
        if let k = known.first(where: { $0.0 == mine }) { add(k.0, k.1, k.2, [loginShell] + k.3) }
        else { add(mine, mine.uppercased(), "sh", [loginShell]) }
        for k in known { add(k.0, k.1, k.2, k.3) }
        return list
    }

    /// path + argv for a tab. Shells start as login shells (argv[0] "-zsh"), so PATH and the rest come
    /// from the user's profile as in any Mac terminal. Claude Code starts through the login shell for
    /// the same reason, and its args are parsed by that shell, the way cmd parses them on Windows.
    static func command(_ s: Shell, extra: String) -> (path: String, argv: [String], display: String) {
        let extra = extra.trimmingCharacters(in: .whitespaces)
        if s.id == "cc" {
            let posix = ["zsh", "bash", "sh", "ksh", "dash", "fish"].contains((loginShell as NSString).lastPathComponent)
            let sh = posix ? loginShell : "/bin/zsh"
            let line = "exec " + quote(s.exe) + (extra.isEmpty ? "" : " " + extra)
            return (sh, [(sh as NSString).lastPathComponent, "-l", "-c", line], s.exe + (extra.isEmpty ? "" : " " + extra))
        }
        let name = (s.exe as NSString).lastPathComponent
        let args = split(extra)
        let argv: [String] = s.kind == "pwsh" ? [name, "-Login", "-NoLogo"] + args : s.kind == "nu" ? [name, "-l"] + args : ["-" + name] + args
        return (s.exe, argv, ([s.exe] + argv.dropFirst()).joined(separator: " "))
    }

    /// A fresh terminal's environment: nothing inherited from whatever launched Goblin that would make a
    /// tab think it's inside another terminal or another Claude Code session.
    static func environment(cwd: String) -> [String: String] {
        var env = ProcessInfo.processInfo.environment.filter { k, _ in
            !(k.hasPrefix("CLAUDE") || k.hasPrefix("TERM") || k.hasPrefix("ITERM") || k.hasPrefix("WT_") || k.hasPrefix("VSCODE") ||
              k.hasPrefix("GOBLIN_") || k == "COLORTERM" || k == "__CFBundleIdentifier" || k == "XPC_SERVICE_NAME" || k == "OLDPWD")
        }
        env["TERM"] = "xterm-256color"; env["COLORTERM"] = "truecolor"
        env["TERM_PROGRAM"] = "Goblin"; env["TERM_PROGRAM_VERSION"] = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0"
        env["PWD"] = cwd; env["SHELL"] = loginShell
        if env["HOME"] == nil { env["HOME"] = NSHomeDirectory() }
        if env["USER"] == nil { env["USER"] = NSUserName() }
        if env["LANG"] == nil && env["LC_ALL"] == nil && env["LC_CTYPE"] == nil { env["LANG"] = "en_US.UTF-8" }
        if env["PATH"] == nil { env["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin" }
        return env
    }

    static func quote(_ s: String) -> String { "'" + s.replacingOccurrences(of: "'", with: "'\\''") + "'" }

    /// shell-style words: spaces separate, quotes group, backslash escapes
    static func split(_ s: String) -> [String] {
        var out: [String] = [], cur = "", inWord = false, q: Character? = nil, esc = false
        for c in s {
            if esc { cur.append(c); esc = false; inWord = true; continue }
            if c == "\\" && q != "'" { esc = true; continue }
            if let qq = q { if c == qq { q = nil } else { cur.append(c) }; continue }
            if c == "'" || c == "\"" { q = c; inWord = true; continue }
            if c == " " || c == "\t" { if inWord { out.append(cur); cur = ""; inWord = false }; continue }
            cur.append(c); inWord = true
        }
        if inWord { out.append(cur) }
        return out
    }

    static func run(_ path: String, _ args: [String], timeout: Double) -> String? {
        let p = Process(), pipe = Pipe()
        p.executableURL = URL(fileURLWithPath: path); p.arguments = args
        p.standardOutput = pipe; p.standardError = FileHandle.nullDevice; p.standardInput = FileHandle.nullDevice
        p.environment = environment(cwd: NSHomeDirectory())
        do { try p.run() } catch { return nil }
        let deadline = Date().addingTimeInterval(timeout)
        while p.isRunning && Date() < deadline { usleep(20_000) }
        if p.isRunning { p.terminate(); return nil }
        return String(data: pipe.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8)
    }
}
