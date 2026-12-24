import Foundation

/// A hidden file in the tidied folder that records every move as it happens, so Undo works
/// even if Tidy is closed or the Mac restarts part-way through. One JSON object per line:
/// {"made": folder} for each folder Tidy created, {"from": old, "to": new} for each move,
/// {"dfrom": old, "dto": new} for each whole folder moved into Old folders. (Same as on Windows.)
public final class RunLog {
    public static let prefix = ".tidy-app-log-"
    public static let undonePrefix = ".tidy-app-undone-"

    public let url: URL
    private let handle: FileHandle

    public init(in folder: URL, date: Date = Date()) throws {
        let fmt = DateFormatter()
        fmt.locale = Locale(identifier: "en_US_POSIX")
        fmt.dateFormat = "yyyyMMddHHmmss"
        var target = FileOps.freeName(folder.appendingPathComponent("\(RunLog.prefix)\(fmt.string(from: date)).jsonl"))
        var fd: Int32 = -1
        for _ in 0..<100 {
            fd = open(target.path, O_WRONLY | O_CREAT | O_EXCL, 0o644) // never replaces an existing file
            if fd >= 0 || errno != EEXIST { break }
            target = FileOps.freeName(target)
        }
        guard fd >= 0 else { throw MoveError.system(errno) }
        url = target
        handle = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
    }

    /// Open a log that already exists and add to the end of it (the folder moves of a sort go in the sort's own log).
    public init(appendingTo log: URL) throws {
        let fd = open(log.path, O_WRONLY | O_APPEND)
        guard fd >= 0 else { throw MoveError.system(errno) }
        url = log
        handle = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
    }

    public func made(_ folder: URL) { try? write(["made": folder.path]) }
    public func moved(from: URL, to: URL) throws { try write(["from": from.path, "to": to.path]) }
    /// A whole folder moved (into Old folders). Undone before the files, because it was written after them.
    public func movedFolder(from: URL, to: URL) throws { try write(["dfrom": from.path, "dto": to.path]) }

    private func write(_ row: [String: String]) throws {
        var data = try JSONSerialization.data(withJSONObject: row, options: [.withoutEscapingSlashes, .sortedKeys])
        data.append(0x0A)
        try handle.write(contentsOf: data)
        fsync(handle.fileDescriptor)
    }

    public func close() { try? handle.close() }

    /// The most recent run in this folder that hasn't been undone.
    public static func latest(in folder: URL) -> URL? {
        let fm = FileManager.default
        guard let names = try? fm.contentsOfDirectory(atPath: folder.path) else { return nil }
        let logs = names.filter { $0.hasPrefix(prefix) }.map { folder.appendingPathComponent($0) }
        return logs.max { a, b in modified(a) < modified(b) }
    }

    /// How many files a log moved.
    public static func moveCount(_ log: URL) -> Int {
        rows(log).filter { $0["from"] != nil }.count
    }

    /// Drives that this log's files are on, or came from, that aren't connected right now.
    public static func missingRoots(_ log: URL) -> [String] {
        var out: [String] = []
        for row in rows(log) {
            for key in ["from", "to", "dfrom", "dto"] {
                if let p = row[key], let m = FileOps.missingRoot(URL(fileURLWithPath: p)), !out.contains(m) { out.append(m) }
            }
        }
        return out
    }

    public struct UndoResult: Sendable {
        public var back = 0       // files put back
        public var renamed = 0    // put back with " (1)" because their old spot was taken
        public var missing = 0    // no longer where Tidy put them (moved or binned since)
        public var failed = 0
        public var folders = 0      // old folders put back
        public var foldersLeft = 0  // old folders that couldn't be put back (moved or deleted since)
        public init() {}

        public mutating func add(_ r: UndoResult) {
            back += r.back; renamed += r.renamed; missing += r.missing; failed += r.failed
            folders += r.folders; foldersLeft += r.foldersLeft
        }
    }

    /// Put back every move in a log, newest first. Never replaces anything; a file whose old
    /// spot is taken comes back with " (1)" added. Afterwards, folders Tidy made are removed
    /// only if they're completely empty, and the log is renamed so it isn't undone twice.
    public static func undo(_ log: URL) -> UndoResult {
        var result = UndoResult()
        var made: [URL] = []
        for row in rows(log).reversed() {
            if let m = row["made"] { made.append(URL(fileURLWithPath: m)); continue }
            if let dfrom = row["dfrom"], let dto = row["dto"] {
                let src = URL(fileURLWithPath: dto, isDirectory: true), dst = URL(fileURLWithPath: dfrom, isDirectory: true)
                do {
                    try FileManager.default.createDirectory(at: dst.deletingLastPathComponent(), withIntermediateDirectories: true)
                    try FileOps.moveFolderNoReplace(from: src, to: dst, firstNumber: 1) // never replaces a folder that is there now
                    result.folders += 1
                } catch { result.foldersLeft += 1 }
                continue
            }
            guard let from = row["from"], let to = row["to"] else { continue }
            let src = URL(fileURLWithPath: to), dst = URL(fileURLWithPath: from)
            guard FileOps.exists(src) else { result.missing += 1; continue }
            do {
                try FileManager.default.createDirectory(at: dst.deletingLastPathComponent(), withIntermediateDirectories: true)
                let final = try FileOps.moveOrCopy(from: src, to: dst, allowCopy: true) // a file that went to another disk is copied back, checked, then removed
                result.back += 1
                if final.path != dst.path { result.renamed += 1 }
            } catch {
                result.failed += 1
            }
        }
        for folder in made { FileOps.removeIfEmpty(folder) }
        let done = log.deletingLastPathComponent()
            .appendingPathComponent(log.lastPathComponent.replacingOccurrences(of: prefix, with: undonePrefix))
        _ = try? FileOps.moveNoReplace(from: log, to: done)
        return result
    }

    static func rows(_ log: URL) -> [[String: String]] {
        guard let text = try? String(contentsOf: log, encoding: .utf8) else { return [] }
        return text.split(separator: "\n").compactMap { line in
            guard let data = line.data(using: .utf8) else { return nil }
            return (try? JSONSerialization.jsonObject(with: data)) as? [String: String]
        }
    }

    static func modified(_ url: URL) -> Date {
        (try? url.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate) ?? .distantPast
    }
}
