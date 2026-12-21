import Foundation

public enum MoveError: Error, LocalizedError {
    case sourceMissing
    case otherDisk
    case system(Int32)
    case copyMismatch
    case cantRemoveOriginal

    public var errorDescription: String? {
        switch self {
        case .sourceMissing: return "The file isn't there any more."
        case .otherDisk: return "It would have to go to a different disk, so it was left where it was."
        case .system(let code): return String(cString: strerror(code))
        case .copyMismatch: return "The copy didn't match the original, so the original was kept."
        case .cantRemoveOriginal: return "The file was copied but the original couldn't be removed, so nothing was changed."
        }
    }
}

/// The only ways Tidy changes anything on disk. A move can never replace a file that's already
/// there. The one delete is the original of a file that was copied to another disk and checked
/// byte for byte first (see moveOrCopy); it is never used any other way.
public enum FileOps {
    /// True if anything at all (file, folder, link) has this path.
    public static func exists(_ url: URL) -> Bool {
        var st = stat()
        return lstat(url.path, &st) == 0
    }

    /// `dest`, or "name (1).ext", "name (2).ext"... if that name is used on disk or already
    /// planned in `taken`. Names are compared ignoring case, as Mac disks do.
    public static func freeName(_ dest: URL, taken: inout Set<String>) -> URL {
        let dir = dest.deletingLastPathComponent()
        let name = dest.lastPathComponent
        let dot = name.lastIndex(of: ".").flatMap { $0 == name.startIndex ? nil : $0 }
        let stem = dot.map { String(name[..<$0]) } ?? name
        let ext = dot.map { String(name[$0...]) } ?? ""
        var candidate = dest
        var n = 1
        while taken.contains(candidate.path.lowercased()) || exists(candidate) {
            candidate = dir.appendingPathComponent("\(stem) (\(n))\(ext)")
            n += 1
        }
        taken.insert(candidate.path.lowercased())
        return candidate
    }

    public static func freeName(_ dest: URL) -> URL {
        var taken = Set<String>()
        return freeName(dest, taken: &taken)
    }

    /// Move one file by renaming it. Never replaces anything: if the name is taken the file
    /// gets " (1)" and so on. Never copies-then-deletes: a move to another disk fails and the
    /// file stays where it was. Returns where the file ended up.
    @discardableResult
    public static func moveNoReplace(from src: URL, to dest: URL) throws -> URL {
        guard exists(src) else { throw MoveError.sourceMissing }
        for _ in 0..<1000 {
            let target = freeName(dest)
            // RENAME_EXCL makes the system itself refuse if something appeared at `target`.
            var result = renamex_np(src.path, target.path, UInt32(RENAME_EXCL))
            var err = result == 0 ? 0 : errno
            if result != 0 && (err == ENOTSUP || err == EINVAL) {
                // Some drives (older USB stick formats, network shares) don't support that
                // flag. Check once more, then do a plain rename.
                if exists(target) { continue }
                result = rename(src.path, target.path)
                err = result == 0 ? 0 : errno
            }
            if result == 0 { return target }
            if err == EEXIST { continue } // someone took the name just now: pick the next one
            if err == EXDEV { throw MoveError.otherDisk }
            if err == ENOENT && !exists(src) { throw MoveError.sourceMissing }
            throw MoveError.system(err)
        }
        throw MoveError.system(EEXIST)
    }

    /// Like moveNoReplace, but when the target is on another disk and `allowCopy` is true, copies
    /// the file there, checks the copy is identical byte for byte, and only then removes the
    /// original. If anything goes wrong the original stays and the half-made copy is removed.
    @discardableResult
    public static func moveOrCopy(from src: URL, to dest: URL, allowCopy: Bool) throws -> URL {
        do { return try moveNoReplace(from: src, to: dest) }
        catch MoveError.otherDisk where allowCopy { }
        return try copyVerifyRemove(from: src, to: dest)
    }

    static func copyVerifyRemove(from src: URL, to dest: URL) throws -> URL {
        guard exists(src) else { throw MoveError.sourceMissing }
        let fm = FileManager.default
        for _ in 0..<1000 {
            let target = freeName(dest)
            let fd = open(target.path, O_WRONLY | O_CREAT | O_EXCL, 0o644)
            if fd < 0 {
                if errno == EEXIST { continue } // someone took the name just now
                throw MoveError.system(errno)
            }
            close(fd)
            var good = false
            defer { if !good { try? fm.removeItem(at: target) } } // only ever the copy Tidy just made
            do { try copyContents(from: src, to: target) } catch { throw MoveError.system(EIO) }
            guard sameBytes(src, target) else { throw MoveError.copyMismatch }
            if let date = (try? src.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate {
                try? fm.setAttributes([.modificationDate: date], ofItemAtPath: target.path)
            }
            do { try fm.removeItem(at: src) } catch { throw MoveError.cantRemoveOriginal }
            good = true
            return target
        }
        throw MoveError.system(EEXIST)
    }

    private static func chunk(_ h: FileHandle) throws -> Data {
        try h.read(upToCount: 1 << 20) ?? Data()
    }

    private static func copyContents(from src: URL, to dst: URL) throws {
        let input = try FileHandle(forReadingFrom: src)
        let output = try FileHandle(forWritingTo: dst)
        defer { try? input.close(); try? output.close() }
        while true {
            let data = try chunk(input)
            if data.isEmpty { break }
            try output.write(contentsOf: data)
        }
    }

    private static func sameBytes(_ a: URL, _ b: URL) -> Bool {
        guard let x = try? FileHandle(forReadingFrom: a), let y = try? FileHandle(forReadingFrom: b) else { return false }
        defer { try? x.close(); try? y.close() }
        while true {
            guard let dx = try? chunk(x), let dy = try? chunk(y) else { return false }
            if dx != dy { return false }
            if dx.isEmpty { return true }
        }
    }

    /// Create the folders needed for `target` under `root`, one at a time, telling `made`
    /// about each folder Tidy creates so undo can tidy them away again if they end up empty.
    public static func makeFolders(for target: URL, under root: URL, made: (URL) -> Void) throws {
        var rootPath = root.standardizedFileURL.path
        while rootPath.count > 1 && rootPath.hasSuffix("/") { rootPath.removeLast() }
        let dirPath = target.deletingLastPathComponent().standardizedFileURL.path
        guard dirPath == rootPath || dirPath.hasPrefix(rootPath + "/") else {
            try FileManager.default.createDirectory(atPath: dirPath, withIntermediateDirectories: true)
            return
        }
        var current = URL(fileURLWithPath: rootPath, isDirectory: true)
        let rest = dirPath.dropFirst(rootPath.count).split(separator: "/")
        for part in rest {
            current = current.appendingPathComponent(String(part), isDirectory: true)
            var isDir: ObjCBool = false
            if FileManager.default.fileExists(atPath: current.path, isDirectory: &isDir) {
                if !isDir.boolValue { throw MoveError.system(ENOTDIR) }
                continue
            }
            try FileManager.default.createDirectory(at: current, withIntermediateDirectories: false)
            made(current)
        }
    }

    /// Remove a folder only if it is completely empty. The system itself refuses to remove a
    /// folder with anything in it, so this can never remove a file.
    public static func removeIfEmpty(_ folder: URL) {
        _ = rmdir(folder.path)
    }
}
