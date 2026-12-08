import Foundation

/// What a Claude Code run in a tab is doing, read passively from Claude Code's own files (ClaudeWatch.cs):
/// nothing is configured, launched or injected. ~/.claude/sessions/<pid>.json ties a process in the
/// tab's session to its Claude session (and carries the session's status). The session transcript and
/// its subagents/*.jsonl carry each API response's usage; each subagent's .meta.json says what it was
/// asked to do, its parent agent, the git worktree it was given and whether it finished. Every format
/// here is internal to Claude Code, so anything unexpected reads as no data, never an error.
final class ClaudeWatch {
    // tabs never inherit CLAUDE_CONFIG_DIR, so theirs is ~/.claude; GOBLIN_CLAUDE_HOME points tests at a fake one
    static let home: String = ProcessInfo.processInfo.environment["GOBLIN_CLAUDE_HOME"].flatMap { $0.isEmpty ? nil : $0 } ?? NSHomeDirectory() + "/.claude"
    private static let io = DispatchQueue(label: "goblin.claude", qos: .utility)

    private final class Agent {
        let id: String
        var desc, type, model, parent, wt, wb, tool: String?
        var done = false, start: Int64 = 0, last: Int64 = 0, tok = 0
        var metaAt: Date?
        init(id: String) { self.id = id }
    }

    /// a background shell or monitor the session (or one of its agents) started
    private final class BgShell {
        let id: String
        var kind, desc, cmd, parent, out, status, line: String?
        var done = false, start: Int64 = 0, end: Int64 = 0, lineAt: Int64 = 0
        init(id: String) { self.id = id }
    }

    private let since: Date // only what happened after the tab started counts (a --resume brings old work)
    private let gate = NSLock()
    private var offsets: [String: UInt64] = [:]
    private var seen = Set<String>() // one response is split over several lines
    private var transcripts: [String: String] = [:]
    private var lookedAt: [String: Date] = [:]
    private var agents: [String: Agent] = [:]
    private var older = Set<String>() // subagent files from before the tab
    private var shells: [String: BgShell] = [:]
    private var pendingBg: [String: [String?]] = [:] // tool_use id -> kind, desc, command, parent agent
    private var inp = 0, outp = 0, cacheW = 0, cacheR = 0, ctx = 0, msgs = 0
    private var session, status, name: String?
    private var statusAt: Int64 = 0
    private var rcOn = false, rcUrl: String?
    private var busy = false

    init(started: Date) { since = started }

    func tokens() -> [String: Any]? {
        gate.lock(); defer { gate.unlock() }
        return msgs == 0 ? nil : ["inp": inp, "outp": outp, "cw": cacheW, "cr": cacheR, "ctx": ctx, "msgs": msgs]
    }

    /// the session's status as Claude Code reports it, and its subagents: running ones first (oldest
    /// first), then finished ones (latest first)
    func agentTree() -> [String: Any]? {
        gate.lock(); defer { gate.unlock() }
        guard session != nil else { return nil }
        func N(_ s: String?) -> Any { s ?? NSNull() }
        let list = agents.values.sorted { a, b in
            if a.done != b.done { return !a.done }
            return a.done ? a.last > b.last : a.start < b.start
        }.prefix(48).map { a -> [String: Any] in
            ["id": a.id, "desc": N(a.desc), "type": N(a.type), "model": N(a.model), "parent": N(a.parent), "wt": N(a.wt), "wb": N(a.wb),
             "tool": N(a.tool), "done": a.done, "start": a.start, "last": a.last, "tok": a.tok]
        }
        let sh = shells.values.sorted { a, b in
            if a.done != b.done { return !a.done }
            return a.done ? a.end > b.end : a.start < b.start
        }.prefix(16).map { x -> [String: Any] in
            ["id": x.id, "kind": N(x.kind), "desc": N(x.desc), "cmd": N(x.cmd), "parent": N(x.parent), "done": x.done, "status": N(x.status),
             "start": x.start, "end": x.end, "line": N(x.line), "at": x.lineAt]
        }
        return ["st": N(status), "name": N(name), "at": statusAt, "n": agents.count, "list": Array(list), "sh": Array(sh), "shn": shells.count]
    }

    /// Remote Control (/rc): Claude Code logs a system "bridge_status" line when it connects. It is the
    /// process's state, so it carries over /clear; only an explicit disconnect turns it off.
    func remote() -> [String: Any]? {
        gate.lock(); defer { gate.unlock() }
        return session == nil ? nil : ["on": rcOn, "url": rcUrl ?? NSNull()]
    }

    /// called on the stats tick with the pids in the tab's session; the reading runs off the main thread
    func poll(_ pids: [Int32], agents withAgents: Bool) {
        gate.lock(); if busy { gate.unlock(); return }; busy = true; gate.unlock()
        ClaudeWatch.io.async { [self] in
            read(pids, withAgents)
            gate.lock(); busy = false; gate.unlock()
        }
    }

    private func read(_ pids: [Int32], _ withAgents: Bool) {
        var sid: String?, cwd: String?, st: String?, nm: String?, at: Int64 = 0
        for pid in pids {
            let f = ClaudeWatch.home + "/sessions/\(pid).json"
            guard let data = FileManager.default.contents(atPath: f), let d = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { continue }
            // a leftover file from an earlier process that had the same pid started before this tab
            if let sa = d["startedAt"] as? NSNumber, Date(timeIntervalSince1970: sa.doubleValue / 1000) < since.addingTimeInterval(-10) { continue }
            sid = d["sessionId"] as? String; cwd = d["cwd"] as? String; st = d["status"] as? String; nm = d["name"] as? String
            at = (d["statusUpdatedAt"] as? NSNumber)?.int64Value ?? 0
            if sid != nil { break }
        }
        guard let sid, sid.range(of: "^[A-Za-z0-9-]+$", options: .regularExpression) != nil else { return }
        gate.lock()
        if sid != session { session = sid; ctx = 0; agents.removeAll(); shells.removeAll(); pendingBg.removeAll() } // /clear and /resume switch sessions; totals carry on
        status = st; name = nm; statusAt = at
        gate.unlock()

        guard let main = transcript(sid, cwd) else { return }
        scan(main, nil)
        let sub = ((main as NSString).deletingLastPathComponent as NSString).appendingPathComponent(sid + "/subagents")
        if Places.isDir(sub) { subagents(sub, withAgents) }
        if withAgents { shellOutput() }
    }

    private func subagents(_ sub: String, _ withAgents: Bool) {
        for n in (try? FileManager.default.contentsOfDirectory(atPath: sub)) ?? [] where n.hasPrefix("agent-") && n.hasSuffix(".jsonl") {
            let f = (sub as NSString).appendingPathComponent(n)
            if older.contains(f) { continue }
            guard let attr = try? FileManager.default.attributesOfItem(atPath: f) else { continue }
            let created = attr[.creationDate] as? Date ?? Date(), modified = attr[.modificationDate] as? Date ?? Date()
            if created < since.addingTimeInterval(-10) { older.insert(f); continue }
            let id = String(n.dropFirst(6).dropLast(6))
            gate.lock()
            let a = agents[id] ?? { let a = Agent(id: id); a.start = ClaudeWatch.ms(created); agents[id] = a; return a }()
            gate.unlock()
            scan(f, a)
            gate.lock(); a.last = ClaudeWatch.ms(modified); gate.unlock()
            if withAgents { meta((sub as NSString).appendingPathComponent("agent-" + id + ".meta.json"), a) }
        }
    }

    /// the agent's .meta.json is rewritten when it finishes; read it again whenever it changes
    private func meta(_ file: String, _ a: Agent) {
        guard let w = (try? FileManager.default.attributesOfItem(atPath: file))?[.modificationDate] as? Date, w != a.metaAt,
              let data = FileManager.default.contents(atPath: file), let d = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return }
        gate.lock(); defer { gate.unlock() }
        a.metaAt = w
        a.desc = d["description"] as? String; a.type = d["agentType"] as? String; a.model = d["model"] as? String
        a.parent = d["parentAgentId"] as? String
        a.wt = (d["worktreePath"] as? String) ?? (d["inheritedWorktreePath"] as? String); a.wb = d["worktreeBranch"] as? String
        a.done = ClaudeWatch.flag(d["finished"]) ?? false
    }

    // projects/<cwd with every non-alphanumeric as '-'>/<sid>.jsonl; long paths are hashed, so fall back
    // to looking in every project folder (at most every 10 s until it appears)
    private func transcript(_ sid: String, _ cwd: String?) -> String? {
        if let known = transcripts[sid] { return known }
        let root = ClaudeWatch.home + "/projects"
        if let cwd {
            let guess = root + "/" + cwd.replacingOccurrences(of: "[^A-Za-z0-9]", with: "-", options: .regularExpression) + "/" + sid + ".jsonl"
            if FileManager.default.fileExists(atPath: guess) { transcripts[sid] = guess; return guess }
        }
        if let at = lookedAt[sid], Date().timeIntervalSince(at) < 10 { return nil }
        lookedAt[sid] = Date()
        for dir in (try? FileManager.default.contentsOfDirectory(atPath: root)) ?? [] {
            let f = root + "/" + dir + "/" + sid + ".jsonl"
            if FileManager.default.fileExists(atPath: f) { transcripts[sid] = f; return f }
        }
        return nil
    }

    // reads what was appended since last time, whole lines only
    private func scan(_ file: String, _ agent: Agent?) {
        guard let len = (try? FileManager.default.attributesOfItem(atPath: file))?[.size] as? UInt64,
              let h = FileHandle(forReadingAtPath: file) else { return }
        defer { try? h.close() }
        var off = offsets[file] ?? 0
        if len < off { off = 0 } // rewritten: the seen ids keep it from counting twice
        var cap = 4 << 20
        while off < len {
            let want = Int(min(len - off, UInt64(cap)))
            try? h.seek(toOffset: off)
            guard let buf = try? h.read(upToCount: want), !buf.isEmpty else { break }
            guard let nl = buf.lastIndex(of: UInt8(ascii: "\n")) else {
                if buf.count == cap && cap < 64 << 20 { cap *= 2; continue } // one very long line
                break // a line still being written
            }
            for line in buf[buf.startIndex..<nl].split(separator: UInt8(ascii: "\n")) { self.line(Data(line), agent) }
            off += UInt64(nl - buf.startIndex + 1)
        }
        offsets[file] = off
    }

    private static func has(_ d: Data, _ s: String) -> Bool { d.range(of: Data(s.utf8)) != nil }

    private func line(_ data: Data, _ agent: Agent?) {
        let H = ClaudeWatch.has
        let rc = agent == nil && (H(data, "\"bridge_status\"") || H(data, "\"remote-control\""))
        let bg = H(data, "task-notification>") || H(data, "\"backgroundTaskId\"") || H(data, "\"taskId\"") || H(data, "Successfully stopped task")
        guard rc || bg || H(data, "\"assistant\""), let d = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return }
        var at: Int64 = 0
        if let ts = d["timestamp"] as? String, let when = ClaudeWatch.parse(ts) {
            if when < since { return }
            at = ClaudeWatch.ms(when)
        }
        if rc && systemLine(d) { return }
        let type = d["type"] as? String
        if type == "user" || type == "queue-operation" { if bg { bgLine(d, type!, at) }; return }
        guard type == "assistant", let m = d["message"] as? [String: Any] else { return }
        for case let b as [String: Any] in m["content"] as? [Any] ?? [] where b["type"] as? String == "tool_use" {
            let input = b["input"] as? [String: Any], tool = b["name"] as? String
            // a subagent's latest tool call: what it is doing right now
            if let agent { let brief = ClaudeWatch.brief(tool, input); gate.lock(); agent.tool = brief; gate.unlock() }
            // a background shell or monitor being started: its result line names the task
            let bash = tool == "Bash" && ClaudeWatch.flag(input?["run_in_background"]) == true
            if let tuid = b["id"] as? String, let input, bash || tool == "Monitor" {
                gate.lock()
                if pendingBg.count > 256 { pendingBg.removeAll() }
                pendingBg[tuid] = [bash ? "bash" : "monitor", input["description"] as? String, input["command"] as? String, agent?.id]
                gate.unlock()
            }
        }
        guard let u = m["usage"] as? [String: Any] else { return }
        if let id = (m["id"] as? String) ?? (d["requestId"] as? String), !seen.insert(id).inserted { return }
        func n(_ k: String) -> Int { (u[k] as? NSNumber)?.intValue ?? 0 }
        let i = n("input_tokens"), o = n("output_tokens"), cw = n("cache_creation_input_tokens"), cr = n("cache_read_input_tokens")
        gate.lock()
        inp += i; outp += o; cacheW += cw; cacheR += cr; msgs += 1
        if let agent { agent.tok += i + o + cw + cr } else { ctx = i + cw + cr } // what the model saw on the latest main-thread request
        gate.unlock()
    }

    private func systemLine(_ d: [String: Any]) -> Bool {
        guard d["type"] as? String == "system" else { return false }
        let sub = d["subtype"] as? String, content = d["content"] as? String ?? ""
        if sub == "bridge_status" {
            gate.lock()
            rcOn = content.range(of: "is active", options: .caseInsensitive) != nil
            rcUrl = rcOn ? d["url"] as? String : nil
            gate.unlock()
        } else if sub == "local_command", let run = d["commandRun"] as? [String: Any], run["command"] as? String == "remote-control",
                  content.range(of: "disconnect", options: .caseInsensitive) != nil {
            gate.lock(); rcOn = false; rcUrl = nil; gate.unlock()
        }
        return true
    }

    // background tasks: started (a tool result carrying the task id), stopped (TaskStop's result), or
    // ended (a <task-notification> with a <status>, queued or delivered as a user message)
    private func bgLine(_ d: [String: Any], _ type: String, _ at: Int64) {
        if type == "user", let r = d["toolUseResult"] as? [String: Any] {
            let tid = (r["backgroundTaskId"] as? String) ?? (r["taskId"] as? String)
            var tuid: String?
            if let m = d["message"] as? [String: Any] {
                for case let b as [String: Any] in m["content"] as? [Any] ?? [] { if let u = b["tool_use_id"] as? String { tuid = u; break } }
            }
            gate.lock()
            if let tid, let tuid, let p = pendingBg.removeValue(forKey: tuid) {
                let s = BgShell(id: tid)
                s.kind = p[0]; s.desc = p[1]; s.cmd = p[2]; s.parent = p[3]; s.out = r["backgroundOutputPath"] as? String; s.start = at
                shells[tid] = s
            }
            if let stopped = r["task_id"] as? String, (r["message"] as? String ?? "").hasPrefix("Successfully stopped"), let s = shells[stopped], !s.done {
                s.done = true; s.status = "stopped"; s.end = at
            }
            gate.unlock()
        }
        let text = type == "queue-operation" ? (d["operation"] as? String == "enqueue" ? d["content"] as? String : nil) : ClaudeWatch.userText(d)
        guard let text, text.trimmingCharacters(in: .whitespacesAndNewlines).hasPrefix("<task-notification>"),
              let tid = ClaudeWatch.capture(text, "<task-id>([A-Za-z0-9_-]+)</task-id>"),
              let st = ClaudeWatch.capture(text, "<status>([A-Za-z_]+)</status>") else { return }
        gate.lock()
        if let s = shells[tid], !s.done { s.done = true; s.status = st; s.end = at }
        gate.unlock()
    }

    private static func userText(_ d: [String: Any]) -> String? {
        guard let m = d["message"] as? [String: Any], let co = m["content"] else { return nil }
        if let s = co as? String { return s }
        for case let b as [String: Any] in co as? [Any] ?? [] where b["type"] as? String == "text" { return b["text"] as? String }
        return nil
    }

    // a running shell's latest output line, from the file Claude Code writes it to (only files in its
    // own temp folder are read); monitors write beside the shells, named by their task id
    private static let taskRoots: [String] = {
        // Claude Code's temp folder: $TMPDIR/claude on macOS (and /tmp/claude, its fallback), symlinks resolved
        let tmp = (NSTemporaryDirectory() as NSString).appendingPathComponent("claude")
        return Array(Set([tmp, "/tmp/claude", "/private/tmp/claude"].map { ($0 as NSString).resolvingSymlinksInPath + "/" }))
    }()
    private func shellOutput() {
        gate.lock()
        let run = shells.values.filter { !$0.done }
        let dir = shells.values.compactMap { $0.out }.first.map { ($0 as NSString).deletingLastPathComponent }
        gate.unlock()
        for s in run {
            guard var f = s.out ?? dir.map({ ($0 as NSString).appendingPathComponent(s.id + ".output") }) else { continue }
            f = ((f as NSString).standardizingPath as NSString).resolvingSymlinksInPath
            guard ClaudeWatch.taskRoots.contains(where: { f.hasPrefix($0) }), f.lowercased().hasSuffix(".output"),
                  let attr = try? FileManager.default.attributesOfItem(atPath: f), let size = attr[.size] as? UInt64,
                  let h = FileHandle(forReadingAtPath: f) else { continue }
            let n = min(size, 4096)
            try? h.seek(toOffset: size - n)
            let buf = (try? h.read(upToCount: Int(n))) ?? Data()
            try? h.close()
            var tail = String(decoding: buf, as: UTF8.self)
            tail = tail.replacingOccurrences(of: "\u{1b}\\[[0-9;?]*[ -/]*[@-~]|\u{1b}\\][^\u{07}]*\u{07}|\r", with: "", options: .regularExpression)
            var last = tail.split(separator: "\n").map { $0.trimmingCharacters(in: .whitespaces) }.last { !$0.isEmpty }
            if let l = last, l.count > 160 { last = String(l.prefix(160)) + "…" }
            let w = attr[.modificationDate] as? Date ?? Date()
            gate.lock(); s.line = last; s.lineAt = ClaudeWatch.ms(w); gate.unlock()
        }
    }

    /// "Bash npm test", "Edit app.js": the tool and the one input that says the most about it
    private static func brief(_ tool: String?, _ input: [String: Any]?) -> String? {
        guard let tool else { return nil }
        var arg: String?
        for k in ["command", "file_path", "notebook_path", "pattern", "url", "query", "description", "skill", "path"] {
            if let v = (input?[k] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines), !v.isEmpty {
                arg = k.hasSuffix("_path") ? (v as NSString).lastPathComponent : v
                break
            }
        }
        guard var a = arg else { return tool }
        if let nl = a.firstIndex(where: { $0 == "\r" || $0 == "\n" }), nl > a.startIndex { a = String(a[..<nl]) + " …" }
        if a.count > 120 { a = String(a.prefix(120)) + "…" }
        return tool + " " + a
    }

    private static func capture(_ s: String, _ pattern: String) -> String? {
        guard let re = try? NSRegularExpression(pattern: pattern), let m = re.firstMatch(in: s, range: NSRange(s.startIndex..., in: s)),
              let r = Range(m.range(at: 1), in: s) else { return nil }
        return String(s[r])
    }
    private static func flag(_ v: Any?) -> Bool? { (v as? NSNumber).flatMap { CFGetTypeID($0) == CFBooleanGetTypeID() ? $0.boolValue : nil } }
    static func ms(_ d: Date) -> Int64 { Int64((d.timeIntervalSince1970 * 1000).rounded()) }
    private static let iso: ISO8601DateFormatter = { let f = ISO8601DateFormatter(); f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]; return f }()
    private static let isoPlain = ISO8601DateFormatter()
    static func parse(_ s: String) -> Date? { iso.date(from: s) ?? isoPlain.date(from: s) }
}
