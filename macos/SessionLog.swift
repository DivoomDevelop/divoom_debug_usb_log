import Foundation
import Darwin

// One reader per connection. The display queue can be paused or cleared independently.
final class SessionLog {
    static let limit = 10 * 1024 * 1024
    private let lock = NSLock()
    private var ring = Data(count: limit)
    private var next = 0, used = 0
    private var model: String?
    private var file: FileHandle?
    private var directory: URL?
    private var path: URL?
    private var errorText: String?
    private var truncated = false

    init(_ folder: URL?) { directory = folder }

    var status: (folder: URL?, path: URL?, error: String?, truncated: Bool) {
        lock.lock(); defer { lock.unlock() }
        return (directory, path, errorText, truncated)
    }

    static func name(_ model: String, _ date: Date) -> String {
        let f = DateFormatter()
        f.locale = Locale(identifier:"en_US_POSIX")
        f.dateFormat = "yyyy-MM-dd_H_mm_ss"
        let valid = model.range(of:#"\A[A-Za-z0-9_]{1,64}\z"#,options:.regularExpression) != nil
        return (valid ? model.lowercased() : "divoom") + "_" + f.string(from:date) + ".log"
    }

    private func contents() -> Data {
        var start = (next + Self.limit - used) % Self.limit
        var n = used
        while n > 0 && (ring[start] & 0xc0) == 0x80 {
            start = (start + 1) % Self.limit
            n -= 1
        }
        let first = min(n, Self.limit - start)
        var data = ring.subdata(in:start..<(start+first))
        data.append(ring.prefix(n-first))
        return data
    }

    func snapshot() -> Data {
        lock.lock(); defer { lock.unlock() }
        return contents()
    }

    private func closeFile() {
        do { try file?.close() }
        catch { directory = nil; errorText = error.localizedDescription }
        path = nil
        file = nil
    }

    private func failed(_ error: Error) {
        closeFile()
        directory = nil
        errorText = error.localizedDescription
    }

    private func openFile(_ date: Date, backfill: Bool) {
        errorText = nil
        guard let dir = directory, let model = model else { return }
        let stem = String(Self.name(model,date).dropLast(4))
        for i in 0...9999 {
            let url = dir.appendingPathComponent(stem + (i == 0 ? "" : "_\(i)") + ".log")
            let fd = Darwin.open(url.path, O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC, 0o600)
            if fd == -1 {
                let code = errno
                if code == EEXIST && i < 9999 { continue }
                failed(NSError(domain:NSPOSIXErrorDomain,code:Int(code)))
                return
            }
            path = url
            file = FileHandle(fileDescriptor:fd,closeOnDealloc:true)
            if backfill {
                do { try file?.write(contentsOf:contents()) }
                catch { failed(error) }
            }
            return
        }
    }

    func begin(_ name: String, _ date: Date = Date()) {
        lock.lock(); defer { lock.unlock() }
        model = name
        if directory != nil { openFile(date,backfill:false) }
    }

    func end() {
        lock.lock(); defer { lock.unlock() }
        closeFile()
        model = nil
    }

    func setFolder(_ folder: URL?) {
        lock.lock(); defer { lock.unlock() }
        closeFile()
        directory = folder
        openFile(Date(),backfill:true)
    }

    func write(_ bytes: Data) {
        lock.lock(); defer { lock.unlock() }
        if bytes.count > Self.limit - used { truncated = true }
        let part = bytes.suffix(Self.limit)
        let first = min(part.count,Self.limit-next)
        ring.replaceSubrange(next..<(next+first),with:part.prefix(first))
        if first < part.count { ring.replaceSubrange(0..<(part.count-first),with:part.dropFirst(first)) }
        next = (next + part.count) % Self.limit
        used = min(used + part.count, Self.limit)
        do { try file?.write(contentsOf:bytes) }
        catch { failed(error) }
    }
}
