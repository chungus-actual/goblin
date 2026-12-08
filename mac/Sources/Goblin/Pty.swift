import Foundation
import Darwin
import GoblinPTY

/// One PTY and the session it starts (Relay's MacPTY, with any argv, a start folder, exit codes and a
/// graceful close). Everything the child starts stays in its session, so the session plays the part of
/// the Windows job object: closing the tab ends all of it, and the NAV counts it for CPU and memory.
final class Pty {
    let pid: pid_t
    let started = Date()
    private let queue = DispatchQueue(label: "goblin.pty")
    private let queueKey = DispatchSpecificKey<Bool>()
    private var fd: Int32
    private var reader: DispatchSourceRead?
    private var writer: DispatchSourceWrite?
    private var process: DispatchSourceProcess?
    private var pending = Data()
    private var reading = false, readerSuspended = false, exitPending = false, reaped = false, done = false
    private var code: Int32 = 0
    private let output: (Data, @escaping () -> Void) -> Void
    private let exited: (Int32) -> Void

    /// `output` gets each batch on the PTY queue and calls the completion once the page can take more:
    /// until then the reader stays suspended and the child blocks on its full PTY (backpressure).
    init(path: String, argv: [String], cwd: String, env: [String: String], columns: Int, rows: Int,
         output: @escaping (Data, @escaping () -> Void) -> Void, exited: @escaping (Int32) -> Void) throws {
        self.output = output; self.exited = exited
        guard path.hasPrefix("/"), access(path, X_OK) == 0 else { throw PtyError.message("not executable: " + path) }
        let envs = env.sorted { $0.key < $1.key }.map { strdup("\($0.key)=\($0.value)") }
        let args = argv.map { strdup($0) }
        defer { envs.forEach { free($0) }; args.forEach { free($0) } }
        var envp = envs + [nil], argp = args + [nil]
        var master: Int32 = -1
        let child = argp.withUnsafeMutableBufferPointer { a in
            envp.withUnsafeMutableBufferPointer { e in
                goblin_pty_start(path, a.baseAddress, cwd, e.baseAddress, Int32(columns), Int32(rows), &master)
            }
        }
        guard child > 0 else { throw PtyError.message(String(cString: strerror(errno))) }
        fd = master; pid = child
        queue.setSpecific(key: queueKey, value: true)
        let reader = DispatchSource.makeReadSource(fileDescriptor: master, queue: queue)
        reader.setEventHandler { [weak self] in self?.readAvailable() }
        self.reader = reader
        let process = DispatchSource.makeProcessSource(identifier: child, eventMask: .exit, queue: queue)
        process.setEventHandler { [weak self] in
            guard let self, !self.reaped else { return }
            var status: Int32 = 0
            if waitpid(self.pid, &status, WNOHANG) == self.pid {
                self.reaped = true
                self.code = status & 0x7f == 0 ? (status >> 8) & 0xff : 128 + (status & 0x7f)
            }
            self.exitPending = true; self.readAvailable()
        }
        self.process = process
        reader.resume(); process.resume()
    }

    func write(_ text: String) {
        let data = Data(text.utf8)
        queue.async { [weak self] in
            guard let self, self.fd >= 0, self.pending.count + data.count <= 4 << 20 else { return }
            self.pending.append(data); self.flush()
        }
    }

    func resize(columns: Int, rows: Int) {
        queue.async { [weak self] in
            guard let self, self.fd >= 0, columns > 0, rows > 0 else { return }
            _ = goblin_pty_resize(self.fd, Int32(min(1000, columns)), Int32(min(1000, rows)))
        }
    }

    private func readAvailable() {
        guard fd >= 0, !reading else { return }
        var bytes = [UInt8](repeating: 0, count: 65_536)
        var batch = Data()
        for _ in 0..<4 {
            let count = Darwin.read(fd, &bytes, bytes.count)
            if count > 0 { batch.append(contentsOf: bytes.prefix(count)) }
            else if count < 0 && errno == EINTR { continue }
            else { break }
        }
        guard !batch.isEmpty else {
            // the shell is gone and its last output is drained: report, then end what it left behind
            if exitPending { finish() }
            else if !readerSuspended { reader?.suspend(); readerSuspended = true } // EOF/EIO: wait for the exit event
            return
        }
        reading = true
        if !readerSuspended { reader?.suspend(); readerSuspended = true }
        output(batch) { [weak self] in
            self?.queue.async { [weak self] in
                guard let self else { return }
                self.reading = false
                if self.readerSuspended, self.reader != nil { self.reader?.resume(); self.readerSuspended = false }
                if self.exitPending { self.readAvailable() }
            }
        }
    }

    private func flush() {
        guard fd >= 0 else { return }
        while !pending.isEmpty {
            let count = pending.withUnsafeBytes { Darwin.write(fd, $0.baseAddress, $0.count) }
            if count > 0 { pending.removeFirst(count) }
            else if count < 0 && errno == EINTR { continue }
            else { break }
        }
        if pending.isEmpty { writer?.cancel(); writer = nil }
        else if writer == nil {
            let source = DispatchSource.makeWriteSource(fileDescriptor: fd, queue: queue)
            source.setEventHandler { [weak self] in self?.flush() }
            writer = source; source.resume()
        }
    }

    private func finish() {
        guard !done else { return }
        teardown()
        goblin_pty_kill(pid, reaped ? 1 : 0)
        exited(code)
    }

    private func teardown() {
        done = true
        if readerSuspended { reader?.resume(); readerSuspended = false }
        reader?.cancel(); reader = nil; writer?.cancel(); writer = nil
        process?.cancel(); process = nil
        if fd >= 0 { Darwin.close(fd); fd = -1 }
        pending.removeAll()
    }

    /// Hang up the session so the shell and its jobs can exit on their own; whatever is still alive
    /// after `grace` seconds is killed. No exit is reported for a closed PTY.
    func close(grace: Double, completion: (() -> Void)? = nil) {
        let run = { [self] in
            if done { completion?(); return }
            teardown()
            goblin_pty_hangup(pid)
            let deadline = Date().addingTimeInterval(grace)
            func check() {
                var status: Int32 = 0
                if !reaped, waitpid(pid, &status, WNOHANG) == pid { reaped = true }
                if reaped || Date() >= deadline { goblin_pty_kill(pid, reaped ? 1 : 0); completion?() }
                else { queue.asyncAfter(deadline: .now() + 0.05) { check() } }
            }
            check()
        }
        if DispatchQueue.getSpecific(key: queueKey) == true { run() } else { queue.async(execute: run) }
    }

    deinit { if !done { teardown(); goblin_pty_kill(pid, reaped ? 1 : 0) } }
}

enum PtyError: Error, CustomStringConvertible {
    case message(String)
    var description: String { if case .message(let m) = self { return m }; return "" }
}
