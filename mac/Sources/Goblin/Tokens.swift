import Foundation

/// A tab's Claude Code token counts, read passively from Claude Code's own files (Tokens.cs):
/// ~/.claude/sessions/<pid>.json ties a process in the tab's session to its Claude session; that
/// session's transcript (and its subagents/*.jsonl) carries each API response's usage. Anything
/// unexpected reads as no data, never an error.
final class Tokens {
    // tabs never inherit CLAUDE_CONFIG_DIR, so theirs is ~/.claude; GOBLIN_CLAUDE_HOME points tests at a fake one
    static let home: String = ProcessInfo.processInfo.environment["GOBLIN_CLAUDE_HOME"].flatMap { $0.isEmpty ? nil : $0 } ?? NSHomeDirectory() + "/.claude"
    private static let io = DispatchQueue(label: "goblin.tokens", qos: .utility)

    private let since: Date
    private let gate = NSLock()
    private var offsets: [String: UInt64] = [:]
    private var seen = Set<String>()
    private var transcripts: [String: String] = [:]
    private var lookedAt: [String: Date] = [:]
    private var inp = 0, outp = 0, cacheW = 0, cacheR = 0, ctx = 0, msgs = 0
    private var session: String?
    private var busy = false

    init(started: Date) { since = started }

    func snapshot() -> [String: Any]? {
        gate.lock(); defer { gate.unlock() }
        return msgs == 0 ? nil : ["inp": inp, "outp": outp, "cw": cacheW, "cr": cacheR, "ctx": ctx, "msgs": msgs]
    }

    func poll(_ pids: [Int32]) {
        gate.lock(); if busy { gate.unlock(); return }; busy = true; gate.unlock()
        Tokens.io.async { [self] in
            read(pids)
            gate.lock(); busy = false; gate.unlock()
        }
    }

    private func read(_ pids: [Int32]) {
        var sid: String?, cwd: String?
        for pid in pids {
            let f = Tokens.home + "/sessions/\(pid).json"
            guard let data = FileManager.default.contents(atPath: f), let d = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { continue }
            // a leftover file from an earlier process that had the same pid started before this tab
            if let st = d["startedAt"] as? NSNumber, Date(timeIntervalSince1970: st.doubleValue / 1000) < since.addingTimeInterval(-10) { continue }
            sid = d["sessionId"] as? String; cwd = d["cwd"] as? String
            if sid != nil { break }
        }
        guard let sid, sid.range(of: "^[A-Za-z0-9-]+$", options: .regularExpression) != nil else { return }
        if sid != session { gate.lock(); session = sid; ctx = 0; gate.unlock() } // /clear and /resume switch sessions; totals carry on
        guard let main = transcript(sid, cwd) else { return }
        scan(main, isMain: true)
        let sub = ((main as NSString).deletingLastPathComponent as NSString).appendingPathComponent(sid + "/subagents")
        for f in (try? FileManager.default.contentsOfDirectory(atPath: sub)) ?? [] where f.hasSuffix(".jsonl") {
            scan((sub as NSString).appendingPathComponent(f), isMain: false)
        }
    }

    // projects/<cwd with every non-alphanumeric as '-'>/<sid>.jsonl; long paths are hashed, so fall back
    // to looking in every project folder (at most every 10 s until it appears)
    private func transcript(_ sid: String, _ cwd: String?) -> String? {
        if let known = transcripts[sid] { return known }
        let root = Tokens.home + "/projects"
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
    private func scan(_ file: String, isMain: Bool) {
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
            let chunk = buf[buf.startIndex..<nl]
            for line in chunk.split(separator: UInt8(ascii: "\n")) { self.line(Data(line), isMain: isMain) }
            off += UInt64(nl - buf.startIndex + 1)
        }
        offsets[file] = off
    }

    private func line(_ data: Data, isMain: Bool) {
        guard data.range(of: Data("\"usage\"".utf8)) != nil, data.range(of: Data("\"assistant\"".utf8)) != nil,
              let d = try? JSONSerialization.jsonObject(with: data) as? [String: Any], d["type"] as? String == "assistant",
              let m = d["message"] as? [String: Any], let u = m["usage"] as? [String: Any] else { return }
        if let ts = d["timestamp"] as? String, let when = Tokens.parse(ts), when < since { return }
        if let id = (m["id"] as? String) ?? (d["requestId"] as? String), !seen.insert(id).inserted { return }
        func n(_ k: String) -> Int { (u[k] as? NSNumber)?.intValue ?? 0 }
        let i = n("input_tokens"), o = n("output_tokens"), cw = n("cache_creation_input_tokens"), cr = n("cache_read_input_tokens")
        gate.lock()
        inp += i; outp += o; cacheW += cw; cacheR += cr; msgs += 1
        if isMain { ctx = i + cw + cr } // what the model saw on the latest main-thread request
        gate.unlock()
    }

    private static let iso: ISO8601DateFormatter = { let f = ISO8601DateFormatter(); f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]; return f }()
    private static let isoPlain = ISO8601DateFormatter()
    static func parse(_ s: String) -> Date? { iso.date(from: s) ?? isoPlain.date(from: s) }
}
