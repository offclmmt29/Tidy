import Foundation
import CryptoKit

/// One file Tidy looked at.
public struct FileItem: Hashable, Identifiable, Sendable {
    public let url: URL
    public let size: Int64
    public let modified: Date
    /// Which of the chosen folders it was found in (Check Duplicates), 0 otherwise.
    public var root: Int = 0
    /// Path inside that folder, such as "Trip/IMG_1.jpg".
    public var relativePath: String = ""

    public var id: String { url.path }
    public var name: String { url.lastPathComponent }

    public init(url: URL, size: Int64, modified: Date, root: Int = 0, relativePath: String = "") {
        self.url = url
        self.size = size
        self.modified = modified
        self.root = root
        self.relativePath = relativePath.isEmpty ? url.lastPathComponent : relativePath
    }
}

public enum Scanner {
    static let keys: [URLResourceKey] = [.isRegularFileKey, .isDirectoryKey, .isSymbolicLinkKey,
                                          .isPackageKey, .isHiddenKey, .fileSizeKey, .contentModificationDateKey]

    /// Plain files sitting at the top of `folder` (not hidden, not links, not apps or folders).
    public static func looseFiles(in folder: URL, root: Int = 0) -> [FileItem] {
        let fm = FileManager.default
        guard let names = try? fm.contentsOfDirectory(atPath: folder.path) else { return [] }
        var out: [FileItem] = []
        for name in names where !Safety.isSkippedName(name) {
            let url = folder.appendingPathComponent(name)
            if let item = item(for: url, root: root, relative: name) { out.append(item) }
        }
        return out.sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }

    /// Every plain file in `folder` and its subfolders, leaving out hidden things, app and
    /// library packages, the folder `skip` (Tidy's own Duplicates folder), and folders directly
    /// inside `folder` whose name `skipTopFolder` picks (such as Tidy's own type folders).
    public static func allFiles(in folder: URL, root: Int = 0, skip: URL? = nil, skipTopFolder: ((String) -> Bool)? = nil,
                                progress: ((Int) -> Void)? = nil, cancelled: () -> Bool = { false }) -> [FileItem] {
        let base = folder.standardizedFileURL.path
        let skipPath = skip?.standardizedFileURL.path
        var out: [FileItem] = []
        var stack: [URL] = [folder]
        let fm = FileManager.default
        var top = true
        while let dir = stack.popLast() {
            if cancelled() { break }
            let isTop = top
            top = false
            guard let names = try? fm.contentsOfDirectory(atPath: dir.path) else { continue }
            for name in names.sorted() where !Safety.isSkippedName(name) {
                let url = dir.appendingPathComponent(name)
                guard let values = try? url.resourceValues(forKeys: Set(keys)) else { continue }
                if values.isSymbolicLink == true || values.isHidden == true { continue }
                if values.isDirectory == true {
                    if values.isPackage == true || Safety.packageExtensions.contains(Categories.fileExtension(name)) { continue }
                    if let skipPath, url.standardizedFileURL.path == skipPath { continue }
                    if isTop, let skipTopFolder, skipTopFolder(name) { continue }
                    stack.append(url)
                    continue
                }
                let rel = String(url.standardizedFileURL.path.dropFirst(base.count + 1))
                if let item = item(for: url, values: values, root: root, relative: rel) {
                    out.append(item)
                    if out.count % 250 == 0 { progress?(out.count) }
                }
            }
        }
        return out
    }

    static func item(for url: URL, root: Int, relative: String) -> FileItem? {
        guard let values = try? url.resourceValues(forKeys: Set(keys)) else { return nil }
        return item(for: url, values: values, root: root, relative: relative)
    }

    static func item(for url: URL, values: URLResourceValues, root: Int, relative: String) -> FileItem? {
        guard values.isSymbolicLink != true, values.isHidden != true, values.isRegularFile == true, values.isPackage != true else { return nil }
        return FileItem(url: url, size: Int64(values.fileSize ?? 0),
                        modified: values.contentModificationDate ?? Date.distantPast,
                        root: root, relativePath: relative)
    }
}

/// Finding files with exactly the same contents.
public enum Duplicates {
    /// Groups of files whose contents are identical. Only files of the same size are read:
    /// first a quick look at the start and end, then the whole file, in pieces, so even very
    /// large video files never have to fit in memory. Files that can't be read are left out.
    public static func groups(of files: [FileItem], progress: ((Int, Int) -> Void)? = nil,
                              cancelled: () -> Bool = { false }) -> (groups: [[FileItem]], unreadable: Int) {
        var bySize: [Int64: [FileItem]] = [:]
        for f in files where f.size > 0 { bySize[f.size, default: []].append(f) }
        let candidates = bySize.values.filter { $0.count > 1 }
        let total = candidates.reduce(0) { $0 + $1.count }
        var done = 0
        var unreadable = 0
        var result: [[FileItem]] = []
        for same in candidates {
            if cancelled() { break }
            var byQuick: [String: [FileItem]] = [:]
            for f in same {
                if let q = quickHash(f.url, size: f.size) { byQuick[q, default: []].append(f) } else { unreadable += 1 }
                done += 1
                progress?(done, total)
            }
            for quick in byQuick.values where quick.count > 1 {
                var byFull: [String: [FileItem]] = [:]
                for f in quick {
                    if cancelled() { break }
                    if let h = fullHash(f.url) { byFull[h, default: []].append(f) } else { unreadable += 1 }
                }
                result.append(contentsOf: byFull.values.filter { $0.count > 1 })
            }
        }
        return (result, unreadable)
    }

    static let chunk = 4 * 1024 * 1024

    /// SHA-256 of the first and last 64 KB.
    static func quickHash(_ url: URL, size: Int64) -> String? {
        if FileOps.isCloudOnly(url) { return nil } // reading it would make the Mac download it
        guard let fh = try? FileHandle(forReadingFrom: url) else { return nil }
        defer { try? fh.close() }
        var hasher = SHA256()
        do {
            if let head = try fh.read(upToCount: 65536) { hasher.update(data: head) }
            if size > 131072 {
                try fh.seek(toOffset: UInt64(size - 65536))
                if let tail = try fh.read(upToCount: 65536) { hasher.update(data: tail) }
            }
        } catch { return nil }
        return hex(hasher.finalize())
    }

    /// SHA-256 of the whole file, read a few MB at a time.
    static func fullHash(_ url: URL) -> String? {
        guard let fh = try? FileHandle(forReadingFrom: url) else { return nil }
        defer { try? fh.close() }
        var hasher = SHA256()
        var failed = false
        while true {
            let more: Bool = autoreleasepool {
                do {
                    guard let data = try fh.read(upToCount: chunk), !data.isEmpty else { return false }
                    hasher.update(data: data)
                    return true
                } catch {
                    failed = true // a file that can't be read in full is never called a duplicate
                    return false
                }
            }
            if !more { break }
        }
        return failed ? nil : hex(hasher.finalize())
    }

    static func hex(_ digest: SHA256.Digest) -> String {
        digest.map { String(format: "%02x", $0) }.joined()
    }

    /// The copy to keep by default: the oldest, then the shortest path.
    public static func defaultKeeper(_ group: [FileItem]) -> FileItem {
        group.min { a, b in
            if a.modified != b.modified { return a.modified < b.modified }
            if a.url.path.count != b.url.path.count { return a.url.path.count < b.url.path.count }
            return a.url.path < b.url.path
        }!
    }
}
