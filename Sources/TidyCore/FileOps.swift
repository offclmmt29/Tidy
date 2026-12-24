import Foundation

public enum MoveError: Error, LocalizedError {
    case sourceMissing
    case otherDisk
    case system(Int32)
    case copyMismatch
    case cantRemoveOriginal
    case cloudOnly
    case locked
    case inUse
    case other(String)

    public var errorDescription: String? {
        switch self {
        case .sourceMissing: return "The file isn't there any more."
        case .otherDisk: return "It would have to go to a different drive, so it was left where it was."
        case .system(let code) where code == EPERM || code == EACCES:
            return "macOS didn't allow it. The file may be locked, or your account isn't allowed to change it."
        case .system(let code): return String(cString: strerror(code))
        case .copyMismatch: return "The copy didn't match the original, so the original was kept."
        case .cantRemoveOriginal: return "The file was copied but the original couldn't be removed, so nothing was changed."
        case .cloudOnly: return "It's only in the cloud (not downloaded to this Mac yet), so it was skipped."
        case .locked: return "It's locked. In Finder, select it, press Command-I and untick Locked."
        case .inUse: return "It's open in another app that is changing it, so it was skipped."
        case .other(let text): return text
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
            if err == EPERM && isLocked(src) { throw MoveError.locked }
            throw MoveError.system(err)
        }
        throw MoveError.system(EEXIST)
    }

    /// Move a whole folder (with everything in it) by renaming it. Never replaces anything: if the
    /// name is taken the folder becomes "name (n)", counting from `firstNumber`. Never copies: it
    /// only works within one disk.
    @discardableResult
    public static func moveFolderNoReplace(from src: URL, to dest: URL, firstNumber: Int) throws -> URL {
        guard isFolder(src) else { throw MoveError.other("The folder isn't there any more.") }
        var candidate = dest
        var n = firstNumber
        for _ in 0..<1000 {
            if !exists(candidate) {
                var result = renamex_np(src.path, candidate.path, UInt32(RENAME_EXCL))
                var err = result == 0 ? 0 : errno
                if result != 0 && (err == ENOTSUP || err == EINVAL) && !exists(candidate) {
                    result = rename(src.path, candidate.path)
                    err = result == 0 ? 0 : errno
                }
                if result == 0 { return candidate }
                if err != EEXIST && err != ENOTEMPTY {
                    if err == EXDEV { throw MoveError.otherDisk }
                    if err == EPERM || err == EACCES { throw MoveError.other("macOS didn't allow it. The folder may be locked, or your account isn't allowed to change it.") }
                    throw MoveError.system(err)
                }
            }
            candidate = dest.deletingLastPathComponent().appendingPathComponent("\(dest.lastPathComponent) (\(n))", isDirectory: true)
            n += 1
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
        if isCloudOnly(src) { throw MoveError.cloudOnly }
        if isLocked(src) { throw MoveError.locked }
        if isBeingChanged(src) { throw MoveError.inUse }
        let fm = FileManager.default
        for _ in 0..<1000 {
            let target = freeName(dest)
            // The copy is written under a temporary name and only given its real name once it has been
            // checked, so a copy cut short (drive unplugged, Tidy closed) never looks like a real file.
            let temp = target.deletingLastPathComponent()
                .appendingPathComponent("\(target.lastPathComponent).\(UUID().uuidString.prefix(8)).tidypart")
            let fd = open(temp.path, O_WRONLY | O_CREAT | O_EXCL, 0o644)
            if fd < 0 {
                if errno == EEXIST { continue }
                throw MoveError.system(errno)
            }
            close(fd)
            var made = temp
            var good = false
            defer { if !good { try? fm.removeItem(at: made) } } // only ever the copy Tidy just made
            let before = stamp(src)
            do { try copyContents(from: src, to: temp) } catch {
                throw MoveError.other("Couldn't copy it to the other drive: " + error.localizedDescription)
            }
            guard sameBytes(src, temp) else { throw MoveError.copyMismatch }
            copyDetails(from: src, to: temp)
            if renamex_np(temp.path, target.path, UInt32(RENAME_EXCL)) != 0 {
                var err = errno
                if (err == ENOTSUP || err == EINVAL) && !exists(target) {
                    err = rename(temp.path, target.path) == 0 ? 0 : errno
                }
                if err == EEXIST || ((err == ENOTSUP || err == EINVAL) && exists(target)) { continue } // taken just now
                if err != 0 { throw MoveError.system(err) }
            }
            made = target
            // Last look before the original goes: it must be exactly the file that was copied.
            guard before != nil, stamp(src) == before, !isBeingChanged(src) else { throw MoveError.inUse }
            if unlink(src.path) != 0 { throw MoveError.cantRemoveOriginal }
            good = true
            return target
        }
        throw MoveError.system(EEXIST)
    }

    /// Dates, Finder tags, permissions and other details macOS keeps beside a file's contents.
    /// Best effort: some drives (FAT, exFAT) can't store all of them.
    private static func copyDetails(from src: URL, to dst: URL) {
        _ = copyfile(src.path, dst.path, nil, copyfile_flags_t(COPYFILE_XATTR | COPYFILE_STAT))
        let fm = FileManager.default
        guard let attrs = try? fm.attributesOfItem(atPath: src.path) else { return }
        var dates: [FileAttributeKey: Any] = [:]
        if let d = attrs[.creationDate] { dates[.creationDate] = d }
        if let d = attrs[.modificationDate] { dates[.modificationDate] = d }
        try? fm.setAttributes(dates, ofItemAtPath: dst.path)
    }

    /// Size and time of last change, to notice a file that changed while it was being copied.
    private static func stamp(_ url: URL) -> [Int64]? {
        var st = stat()
        guard lstat(url.path, &st) == 0 else { return nil }
        return [Int64(st.st_size), Int64(st.st_mtimespec.tv_sec), Int64(st.st_mtimespec.tv_nsec), Int64(st.st_ino)]
    }

    // MARK: Looking at files and drives

    public static func isFolder(_ url: URL) -> Bool {
        var isDir: ObjCBool = false
        return FileManager.default.fileExists(atPath: url.path, isDirectory: &isDir) && isDir.boolValue
    }

    /// True for a file that is only in the cloud (iCloud Drive, Dropbox and similar), not on this Mac.
    public static func isCloudOnly(_ url: URL) -> Bool {
        var st = stat()
        guard lstat(url.path, &st) == 0 else { return false }
        return st.st_flags & 0x4000_0000 != 0 // SF_DATALESS
    }

    /// True when Finder's "Locked" box is ticked (or the system locked it).
    public static func isLocked(_ url: URL) -> Bool {
        var st = stat()
        guard lstat(url.path, &st) == 0 else { return false }
        return st.st_flags & UInt32(UF_IMMUTABLE | SF_IMMUTABLE) != 0
    }

    /// True when a program has this file open for writing, or holds a lock on it. Only looked at before
    /// a copy to another drive, where the original is removed afterwards. (Within one drive a move is
    /// just a rename, which Mac apps with the file open follow without losing anything.)
    public static func isBeingChanged(_ url: URL) -> Bool {
        let fd = open(url.path, O_RDONLY | O_NONBLOCK)
        if fd >= 0 {
            let locked = flock(fd, LOCK_SH | LOCK_NB) != 0 && errno == EWOULDBLOCK
            if !locked { flock(fd, LOCK_UN) }
            close(fd)
            if locked { return true }
        }
        var st = stat()
        guard lstat(url.path, &st) == 0 else { return false }
        var pids = [pid_t](repeating: 0, count: 256)
        let bytes = proc_listpidspath(UInt32(PROC_ALL_PIDS), 0, url.path, 0, &pids, Int32(pids.count * MemoryLayout<pid_t>.size))
        guard bytes > 0 else { return false }
        for pid in pids.prefix(Int(bytes) / MemoryLayout<pid_t>.size) where pid > 0 {
            let size = proc_pidinfo(pid, PROC_PIDLISTFDS, 0, nil, 0)
            guard size > 0 else { continue }
            var fds = [proc_fdinfo](repeating: proc_fdinfo(), count: Int(size) / MemoryLayout<proc_fdinfo>.stride + 16)
            let got = proc_pidinfo(pid, PROC_PIDLISTFDS, 0, &fds, Int32(fds.count * MemoryLayout<proc_fdinfo>.stride))
            guard got > 0 else { continue }
            for f in fds.prefix(Int(got) / MemoryLayout<proc_fdinfo>.stride) where f.proc_fdtype == UInt32(PROX_FDTYPE_VNODE) {
                var info = vnode_fdinfowithpath()
                let n = proc_pidfdinfo(pid, f.proc_fd, PROC_PIDFDVNODEPATHINFO, &info, Int32(MemoryLayout<vnode_fdinfowithpath>.size))
                guard n > 0 else { continue }
                let v = info.pvip.vip_vi.vi_stat
                if v.vst_ino == st.st_ino && v.vst_dev == UInt32(bitPattern: st.st_dev) && info.pfi.fi_openflags & 2 != 0 { return true } // FWRITE
            }
        }
        return false
    }

    /// The name of the drive a path is on when that drive isn't connected right now, otherwise nil.
    /// Drives other than the Mac's own show up as folders in /Volumes, which are gone (or are left as
    /// a plain folder on the Mac's own disk) once the drive is unplugged.
    public static func missingRoot(_ url: URL) -> String? {
        let parts = url.path.split(separator: "/", omittingEmptySubsequences: true)
        guard parts.count >= 2, parts[0] == "Volumes" else { return nil }
        var top = stat(), drive = stat()
        guard lstat("/Volumes", &top) == 0 else { return nil }
        guard lstat("/Volumes/" + parts[1], &drive) == 0 else { return String(parts[1]) }
        if drive.st_mode & S_IFMT == S_IFLNK { return nil } // the Mac's own disk
        return drive.st_dev == top.st_dev ? String(parts[1]) : nil
    }

    /// The nearest folder at or above `url` that exists (a destination folder may not be made yet).
    public static func existingAncestor(_ url: URL) -> URL {
        var u = url
        while !isFolder(u) && u.path != "/" && !u.path.isEmpty { u = u.deletingLastPathComponent() }
        return u
    }

    /// Which disk a path is on (nil when it isn't there).
    public static func disk(of url: URL) -> Int32? {
        var st = stat()
        return stat(url.path, &st) == 0 ? st.st_dev : nil
    }

    /// Free bytes on the disk that holds `url` (or its nearest existing folder). nil if unknown.
    public static func freeSpace(_ url: URL) -> Int64? {
        let dir = existingAncestor(url)
        var fs = statfs()
        let plain: Int64? = statfs(dir.path, &fs) == 0 ? Int64(clamping: fs.f_bavail) * Int64(fs.f_bsize) : nil
        // macOS can also clear out caches and old snapshots to make room; it says how much here.
        let roomy = (try? dir.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey]))?.volumeAvailableCapacityForImportantUsage
        return [plain, roomy].compactMap { $0 }.max()
    }

    /// The name of the disk a path is on, such as "Archive" or "Macintosh HD".
    public static func diskName(_ url: URL) -> String {
        (try? existingAncestor(url).resourceValues(forKeys: [.volumeNameKey]))?.volumeName ?? "the drive"
    }

    /// True when `child` is inside `parent` (not equal to it).
    public static func isInside(_ child: URL, _ parent: URL) -> Bool {
        let p = parent.path.hasSuffix("/") ? parent.path : parent.path + "/"
        return child.path.hasPrefix(p) && child.path.count > p.count
    }

    /// Path of `child` relative to `parent`, or just the file name if it isn't inside.
    public static func relative(_ child: URL, to parent: URL) -> String {
        let p = parent.path.hasSuffix("/") ? parent.path : parent.path + "/"
        return child.path.hasPrefix(p) ? String(child.path.dropFirst(p.count)) : child.lastPathComponent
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
                if !isDir.boolValue { throw MoveError.other("There's a file called \(part) where Tidy needs a folder.") }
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
