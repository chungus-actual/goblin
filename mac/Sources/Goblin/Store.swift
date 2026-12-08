import Foundation
import AppKit

/// state.json, with the same keys the Windows host writes (Store.cs), kept as the parsed dictionary so
/// unknown or hand-added keys survive a save.
final class State {
    // GOBLIN_PROFILE=x gives a separate window, state and webview profile (testing beside the daily one)
    static let suffix: String = { let p = ProcessInfo.processInfo.environment["GOBLIN_PROFILE"] ?? ""; return p.isEmpty ? "" : "-" + p }()
    static let dir: URL = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("Goblin" + suffix)
    static var file: URL { dir.appendingPathComponent("state.json") }

    private(set) var d: [String: Any] = [:]

    static func load() -> State {
        let s = State()
        if let data = try? Data(contentsOf: file), let o = try? JSONSerialization.jsonObject(with: data) as? [String: Any] { s.d = o }
        return s
    }

    func save() {
        do {
            try FileManager.default.createDirectory(at: State.dir, withIntermediateDirectories: true)
            let data = try JSONSerialization.data(withJSONObject: d, options: [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes])
            try data.write(to: State.file, options: .atomic)
        } catch { Log.write("state save failed: \(error)") }
    }

    private func num(_ k: String) -> Double? { (d[k] as? NSNumber).flatMap { CFGetTypeID($0) == CFBooleanGetTypeID() ? nil : $0.doubleValue } }
    private func bool(_ k: String, _ def: Bool) -> Bool { (d[k] as? NSNumber).map { $0.boolValue } ?? def }
    private func str(_ k: String) -> String? { d[k] as? String }

    var bounds: [Double]? { get { (d["Bounds"] as? [NSNumber])?.map { $0.doubleValue } } set { d["Bounds"] = newValue ?? NSNull() } }
    var max: Bool { get { bool("Max", false) } set { d["Max"] = newValue } }
    var fontSize: Int { get { Int(num("FontSize") ?? 14) } set { d["FontSize"] = newValue } }
    var lastShell: String { get { str("LastShell") ?? "cc" } set { d["LastShell"] = newValue } }
    var claude: String? { str("Claude") }
    var font: String? { get { str("Font") } set { d["Font"] = newValue ?? NSNull() } }
    var lineHeight: Double { get { num("LineHeight") ?? 1.12 } set { d["LineHeight"] = newValue } }
    var webGL: Bool { get { bool("WebGL", true) } set { d["WebGL"] = newValue } }
    var opacity: Double { get { num("Opacity") ?? 1 } set { d["Opacity"] = newValue } }
    var backdrop: String { get { str("Backdrop") ?? "clear" } set { d["Backdrop"] = newValue } }
    var cursor: String { get { str("Cursor") ?? "bar" } set { d["Cursor"] = newValue } }
    var cursorBlink: Bool { get { bool("CursorBlink", true) } set { d["CursorBlink"] = newValue } }
    var scrollback: Int { get { Int(num("Scrollback") ?? 10000) } set { d["Scrollback"] = newValue } }
    var scheme: String { get { str("Scheme") ?? "DECK" } set { d["Scheme"] = newValue } }
    var accent: String? { get { str("Accent") } set { d["Accent"] = newValue ?? NSNull() } }
    var ui: String { get { str("Ui") ?? "DECK" } set { d["Ui"] = newValue } }
    var uiAccent: String? { get { str("UiAccent") } set { d["UiAccent"] = newValue ?? NSNull() } }
    var usage: Bool { get { bool("Usage", true) } set { d["Usage"] = newValue } }
    var tokenCounts: Bool { get { bool("TokenCounts", true) } set { d["TokenCounts"] = newValue } }
    var agents: Bool { get { bool("Agents", true) } set { d["Agents"] = newValue } }       // per-tab Claude status and subagent tree
    var rail: Bool { get { bool("Rail", false) } set { d["Rail"] = newValue } }            // NAV as a left rail instead of a tab
    var railOpen: Bool { get { bool("RailOpen", true) } set { d["RailOpen"] = newValue } } // the rail unfolded (else a column of tiles)
    var schemes: [String: Any] { d["Schemes"] as? [String: Any] ?? [:] }
    var profiles: [String: [String: Any]] { get { d["Profiles"] as? [String: [String: Any]] ?? [:] } set { d["Profiles"] = newValue } }
    var presets: [[String: Any]] { get { d["Presets"] as? [[String: Any]] ?? [] } set { d["Presets"] = newValue } }
    var history: [[String: Any]] { get { d["History"] as? [[String: Any]] ?? [] } set { d["History"] = newValue } }
    var recent: [String] { get { d["Recent"] as? [String] ?? [] } set { d["Recent"] = newValue } }
    var used: [String: Double] { get { (d["Used"] as? [String: NSNumber])?.mapValues { $0.doubleValue } ?? [:] } set { d["Used"] = newValue } }
    var roots: [(path: String, depth: Int)] {
        (d["Roots"] as? [[String: Any]] ?? []).compactMap { r in (r["Path"] as? String).map { ($0, (r["Depth"] as? NSNumber)?.intValue ?? 1) } }
    }

    func touch(_ dir: String) {
        var r = recent.filter { $0.lowercased() != dir.lowercased() }
        r.insert(dir, at: 0)
        if r.count > 30 { r.removeLast(r.count - 30) }
        recent = r
        var u = used
        u[dir.lowercased()] = Date().timeIntervalSince1970 * 1000
        let keep = Set(r.map { $0.lowercased() })
        for k in u.keys where !keep.contains(k) { u.removeValue(forKey: k) }
        used = u
    }

    /// launched folders, newest first, with when
    func recentPlaces() -> [[String: Any]] {
        let u = used
        return recent.filter { Places.isDir($0) }.map { ["p": $0, "t": u[$0.lowercased()] ?? 0] }
    }
}

enum Log {
    static func write(_ line: String) {
        let f = State.dir.appendingPathComponent("goblin.log")
        let text = ISO8601DateFormatter().string(from: Date()) + " " + line + "\n"
        try? FileManager.default.createDirectory(at: State.dir, withIntermediateDirectories: true)
        if let h = try? FileHandle(forWritingTo: f) { h.seekToEndOfFile(); h.write(Data(text.utf8)); try? h.close() }
        else { try? Data(text.utf8).write(to: f) }
    }
}

enum Places {
    static let home = NSHomeDirectory()
    static func isDir(_ p: String) -> Bool { var d: ObjCBool = false; return FileManager.default.fileExists(atPath: p, isDirectory: &d) && d.boolValue }
    static func ms(_ date: Date) -> Double { (date.timeIntervalSince1970 * 1000).rounded() }

    /// Folders Claude Code has worked in, newest first, read from its own transcripts.
    static func claudeProjects() -> [[String: Any]] {
        let root = URL(fileURLWithPath: home).appendingPathComponent(".claude/projects")
        guard let dirs = try? FileManager.default.contentsOfDirectory(at: root, includingPropertiesForKeys: nil) else { return [] }
        var seen = Set<String>(), list: [[String: Any]] = []
        for dir in dirs {
            guard let files = try? FileManager.default.contentsOfDirectory(at: dir, includingPropertiesForKeys: [.contentModificationDateKey]) else { continue }
            let newest = files.filter { $0.pathExtension == "jsonl" }
                .map { ($0, (try? $0.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate) ?? .distantPast) }
                .max { $0.1 < $1.1 }
            guard let (file, when) = newest, let cwd = readCwd(file), isDir(cwd), seen.insert(cwd.lowercased()).inserted else { continue }
            list.append(["p": cwd, "t": ms(when), "cc": true])
        }
        return Array(list.sorted { ($0["t"] as! Double) > ($1["t"] as! Double) }.prefix(60))
    }

    private static func readCwd(_ file: URL) -> String? {
        guard let h = try? FileHandle(forReadingFrom: file) else { return nil }
        defer { try? h.close() }
        let head = h.readData(ofLength: 256 << 10)
        for (n, line) in head.split(separator: UInt8(ascii: "\n")).enumerated() where n < 80 {
            guard let s = String(data: Data(line), encoding: .utf8), s.contains("\"cwd\":") else { continue }
            if let o = try? JSONSerialization.jsonObject(with: Data(line)) as? [String: Any], let c = o["cwd"] as? String { return c }
        }
        return nil
    }

    static func rootFolders(_ roots: [(path: String, depth: Int)]) -> [String] {
        var list: [String] = []
        func walk(_ dir: String, _ depth: Int) {
            if depth <= 0 || list.count > 600 { return }
            for d in children(dir) { let p = (dir as NSString).appendingPathComponent(d); list.append(p); walk(p, depth - 1) }
        }
        for r in roots { let p = (r.path as NSString).expandingTildeInPath; if isDir(p) { walk(p, Swift.max(1, Swift.min(3, r.depth))) } }
        return list
    }

    static func children(_ dir: String) -> [String] {
        let url = URL(fileURLWithPath: dir)
        guard let items = try? FileManager.default.contentsOfDirectory(at: url, includingPropertiesForKeys: [.isDirectoryKey, .isHiddenKey, .isPackageKey], options: [.skipsHiddenFiles]) else { return [] }
        var names: [String] = []
        for u in items {
            guard let v = try? u.resourceValues(forKeys: [.isDirectoryKey, .isHiddenKey, .isPackageKey]), v.isDirectory == true, v.isHidden != true, v.isPackage != true else { continue }
            let n = u.lastPathComponent
            if n.hasPrefix(".") || n == "node_modules" || n == "bin" || n == "obj" { continue }
            names.append(n)
            if names.count >= 300 { break }
        }
        return names.sorted { $0.localizedCaseInsensitiveCompare($1) == .orderedAscending }
    }

    /// the branch (or short commit) checked out at dir, and the main checkout's folder when dir is inside
    /// a linked worktree (its .git is a file naming <main>/.git/worktrees/<n>)
    static func gitBranch(_ dir: String) -> (String?, String?) {
        var d = URL(fileURLWithPath: dir).standardizedFileURL
        var worktree: String?
        while true {
            var git = d.appendingPathComponent(".git")
            var isDir: ObjCBool = false
            if FileManager.default.fileExists(atPath: git.path, isDirectory: &isDir) {
                if !isDir.boolValue { // worktree: "gitdir: <path>"
                    guard let t = try? String(contentsOf: git, encoding: .utf8).trimmingCharacters(in: .whitespacesAndNewlines), t.hasPrefix("gitdir:") else { return (nil, nil) }
                    let p = t.dropFirst(7).trimmingCharacters(in: .whitespaces)
                    git = (p.hasPrefix("/") ? URL(fileURLWithPath: p) : d.appendingPathComponent(p)).standardizedFileURL
                    if let r = git.path.range(of: "^(.+)/\\.git/worktrees/[^/]+/?$", options: .regularExpression) {
                        let path = String(git.path[r]); worktree = path.components(separatedBy: "/.git/worktrees/").first
                    }
                }
                guard let head = try? String(contentsOf: git.appendingPathComponent("HEAD"), encoding: .utf8).trimmingCharacters(in: .whitespacesAndNewlines) else { return (nil, nil) }
                return (head.hasPrefix("ref: refs/heads/") ? String(head.dropFirst(16)) : String(head.prefix(7)), worktree)
            }
            let up = d.deletingLastPathComponent()
            if up.path == d.path { return (nil, nil) }
            d = up
        }
    }

    /// installed fixed-pitch families
    static func monoFonts() -> [String] {
        let fm = NSFontManager.shared
        var fams = Set<String>()
        for name in fm.availableFontNames(with: .fixedPitchFontMask) ?? [] {
            if let f = NSFont(name: name, size: 12), let fam = f.familyName, !fam.hasPrefix(".") { fams.insert(fam) }
        }
        return fams.sorted { $0.localizedCaseInsensitiveCompare($1) == .orderedAscending }
    }
}
