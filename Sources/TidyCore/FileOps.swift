import Foundation

public enum MoveError: Error, LocalizedError {
    case sourceMissing
    case otherDisk
    case system(Int32)

    public var errorDescription: String? {
        switch self {
        case .sourceMissing: return "The file isn't there any more."
        case .otherDisk: return "It would have to go to a different disk, so it was left where it was."
        case .system(let code): return String(cString: strerror(code))
        }
    }
}

/// The only ways Tidy changes anything on disk. There is no delete here, and a move can
/// never replace a file that's already there.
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
