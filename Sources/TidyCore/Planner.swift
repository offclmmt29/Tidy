import Foundation

/// One move Tidy plans to make.
public struct PlannedMove: Identifiable, Hashable, Sendable {
    public let file: FileItem
    public let to: URL
    /// The folder it goes to, such as "Images" or "Duplicates".
    public let category: String
    /// For a duplicate: the file it's an exact copy of.
    public let copyOf: URL?

    public var id: String { file.url.path }
    public var from: URL { file.url }
    /// True when this file is an exact copy of another one.
    public var isDuplicate: Bool { copyOf != nil }
}

public struct SortPlan: Sendable {
    public let folder: URL
    public let moves: [PlannedMove]
    public let unreadable: Int
    /// True when files inside subfolders were included too.
    public var includeSubfolders = false
    /// With subfolders included: how many folders will move into Old folders once the files are sorted.
    public var oldFolders = 0
    public var nestedCount: Int { moves.filter { $0.file.relativePath.contains("/") }.count }
}

/// A set of files with identical contents found by Check Duplicates.
public struct DupeSet: Identifiable, Sendable {
    public let id: Int
    public let copies: [FileItem]
    /// Which copy stays where it is.
    public var keep: Int
}

public struct ComparePlan: Sendable {
    public let folders: [URL]
    public var sets: [DupeSet]
    public let filesPerFolder: [Int]
    public let scanned: Int
    public let unreadable: Int
}

/// A finished move: where the file was and where it is now.
public struct DoneMove: Identifiable, Sendable {
    public let plan: PlannedMove
    public let now: URL
    public var id: String { now.path }
}

public struct MoveOutcome: Sendable {
    public var moved: [DoneMove] = []
    public var failed: [String] = []
    public var logs: [URL] = []
    /// Files that couldn't be moved this time (locked, only in the cloud...). Try again can retry them.
    public var retry: [PlannedMove] = []
    /// Files not started because the run was cut short. Continue moves them.
    public var remaining: [PlannedMove] = []
    /// True when a drive went away part-way: the run stopped, nothing half-done was kept.
    public var interrupted = false
    /// The drive that was missing, like "Archive".
    public var missing: String?
    /// Original subfolders moved into "Old folders" (Include Subfolder Contents).
    public var oldFolders = 0
    /// Folders that stayed where they were, and why.
    public var oldFolderNotes: [String] = []
    public var pending: [PlannedMove] { retry + remaining }
    public var hasPending: Bool { !retry.isEmpty || !remaining.isEmpty }
    public init() {}

    /// Add the result of a second go (Try again / Continue) to this one.
    public mutating func absorb(_ next: MoveOutcome) {
        moved += next.moved
        logs += next.logs
        failed = next.failed
        retry = next.retry
        remaining = next.remaining
        interrupted = next.interrupted
        missing = next.missing
    }
}

/// The files don't fit: how much they need, how much is free, and on which disk.
public struct Shortfall: Sendable {
    public let needed: Int64
    public let free: Int64
    public let place: String
}

public enum Planner {
    public static let duplicatesFolder = "Duplicates"

    public static let oldFoldersName = "Old folders"

    /// Plan where each loose file in `folder` goes: into a subfolder named after its type. With
    /// `includeSubfolders`, files at every depth are planned, straight into the type folders. A file
    /// that's an exact copy of another (one being sorted, or one already in its type folder) is marked
    /// as a duplicate, but sorted by type like everything else. `destinationInside` is false when the
    /// files go to an output folder instead of staying inside `folder`.
    public static func planSort(folder: URL, includeSubfolders: Bool = false, destinationInside: Bool = true,
                                status: ((String) -> Void)? = nil, cancelled: () -> Bool = { false }) -> SortPlan {
        status?(includeSubfolders ? "Looking at files, including subfolders…" : "Looking at files…")
        let loose = includeSubfolders
            ? nestedFiles(in: folder, destinationInside: destinationInside, status: status, cancelled: cancelled)
            : Scanner.looseFiles(in: folder)
        var pool = loose
        var poolPaths = Set(loose.map(\.url.path))
        var alreadySorted = Set<String>()
        for cat in Set(loose.map { Categories.forFile(named: $0.name).name }) {
            for f in Scanner.looseFiles(in: folder.appendingPathComponent(cat, isDirectory: true)) where !poolPaths.contains(f.url.path) {
                pool.append(f); poolPaths.insert(f.url.path); alreadySorted.insert(f.url.path)
            }
        }

        let found = Duplicates.groups(of: pool, progress: { done, total in
            status?("Comparing contents… \(done) of \(total)")
        }, cancelled: cancelled)

        var copyOf: [String: URL] = [:]
        for group in found.groups {
            let keep = group.first { alreadySorted.contains($0.url.path) } ?? Duplicates.defaultKeeper(group)
            for f in group where f.url.path != keep.url.path && !alreadySorted.contains(f.url.path) {
                copyOf[f.url.path] = keep.url
            }
        }

        var taken = Set<String>()
        var moves: [PlannedMove] = []
        for f in loose {
            let cat = Categories.forFile(named: f.name).name
            let to = FileOps.freeName(folder.appendingPathComponent(cat).appendingPathComponent(f.name), taken: &taken)
            moves.append(PlannedMove(file: f, to: to, category: cat, copyOf: copyOf[f.url.path]))
        }
        let old = includeSubfolders ? oldFolderCandidates(in: folder, typeFoldersStay: destinationInside).count : 0
        return SortPlan(folder: folder, moves: moves, unreadable: found.unreadable, includeSubfolders: includeSubfolders, oldFolders: old)
    }

    static func isOldFoldersName(_ name: String) -> Bool { name.caseInsensitiveCompare(oldFoldersName) == .orderedSame }

    /// True for the names of the folders Tidy sorts into (Images, Documents, Duplicates...).
    static func isTypeFolderName(_ name: String) -> Bool {
        Categories.everything.contains { $0.name.caseInsensitiveCompare(name) == .orderedSame }
    }

    /// Every plain file in `folder` and all its subfolders, each once. Loose files come first, so they
    /// get the plain name when two files share one. When files are sorted inside `folder` itself, its
    /// type folders are not looked into: they're where files are going. Old folders never is.
    static func nestedFiles(in folder: URL, destinationInside: Bool, status: ((String) -> Void)?, cancelled: () -> Bool) -> [FileItem] {
        let files = Scanner.allFiles(in: folder,
                                     skipTopFolder: { isOldFoldersName($0) || (destinationInside && isTypeFolderName($0)) },
                                     progress: { status?("Looking at files, including subfolders… \($0) files") }, cancelled: cancelled)
        return files.sorted { a, b in
            let na = a.relativePath.contains("/"), nb = b.relativePath.contains("/")
            return na != nb ? nb : a.relativePath.localizedStandardCompare(b.relativePath) == .orderedAscending
        }
    }

    // MARK: Old folders

    /// The folders directly inside `source` that go into "Old folders" after a sort with subfolders
    /// included. Left alone: Old folders itself, hidden folders, links, apps and libraries, and (when
    /// files are sorted inside the folder, `typeFoldersStay`) Tidy's own type folders. Also left alone:
    /// a folder holding a file that hasn't been moved yet (`pending`), or holding or being one of
    /// `keepOut` (another queued folder, the output folder).
    static func oldFolderCandidates(in source: URL, typeFoldersStay: Bool, pending: [URL] = [], keepOut: [URL] = []) -> [URL] {
        let names = (try? FileManager.default.contentsOfDirectory(atPath: source.path)) ?? []
        var out: [URL] = []
        for name in names where !Safety.isSkippedName(name) && !isOldFoldersName(name) {
            if typeFoldersStay && isTypeFolderName(name) { continue }
            let url = source.appendingPathComponent(name, isDirectory: true)
            guard let v = try? url.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey, .isPackageKey, .isHiddenKey]),
                  v.isDirectory == true, v.isSymbolicLink != true, v.isHidden != true, v.isPackage != true,
                  !Safety.packageExtensions.contains(Categories.fileExtension(name)) else { continue }
            if pending.contains(where: { FileOps.isInside($0, url) }) { continue }
            if keepOut.contains(where: { $0.path == url.path || FileOps.isInside($0, url) }) { continue }
            out.append(url)
        }
        return out.sorted { $0.lastPathComponent.localizedStandardCompare($1.lastPathComponent) == .orderedAscending }
    }

    public struct OldFoldersResult: Sendable {
        public var moved = 0
        public var notes: [String] = []
        /// The undo log the folder moves were written to (nil if nothing was moved).
        public var log: URL?
    }

    /// After the files are sorted: move every original subfolder of `source`, empty or not, with its own
    /// contents and nesting, into "Old folders" inside `source`. A name already in there becomes
    /// "name (2)". Each move is written to the undo log (`log`, or a new one) so Undo puts the folders
    /// back first. A folder that can't be moved stays where it was and is listed in `notes`.
    public static func moveOldFolders(in source: URL, typeFoldersStay: Bool, pending: [URL] = [], keepOut: [URL] = [], log logURL: URL? = nil) -> OldFoldersResult {
        var result = OldFoldersResult(log: logURL)
        let candidates = oldFolderCandidates(in: source, typeFoldersStay: typeFoldersStay, pending: pending, keepOut: keepOut)
        if candidates.isEmpty { return result }
        let oldRoot = source.appendingPathComponent(oldFoldersName, isDirectory: true)
        if FileOps.exists(oldRoot) && !FileOps.isFolder(oldRoot) {
            result.notes.append("There's a file called Old folders here, so the old folders were left where they were.")
            return result
        }
        guard let log = logURL != nil ? try? RunLog(appendingTo: logURL!) : try? RunLog(in: source) else {
            result.notes.append("Couldn't start the undo log, so the old folders were left where they were.")
            return result
        }
        result.log = log.url
        var madeRoot = false
        if !FileOps.isFolder(oldRoot) {
            do {
                try FileManager.default.createDirectory(at: oldRoot, withIntermediateDirectories: false)
                log.made(oldRoot)
                madeRoot = true
            } catch { result.notes.append("Couldn't make the Old folders folder: \(error.localizedDescription)") }
        }
        if FileOps.isFolder(oldRoot) {
            for folder in candidates {
                do {
                    let final = try FileOps.moveFolderNoReplace(from: folder, to: oldRoot.appendingPathComponent(folder.lastPathComponent, isDirectory: true), firstNumber: 2)
                    result.moved += 1
                    try log.movedFolder(from: folder, to: final)
                } catch {
                    let missing = FileOps.missingRoot(source)
                    result.notes.append("\(folder.lastPathComponent) stayed where it was: " + (missing.map { "\($0) isn't connected." } ?? error.localizedDescription))
                    if missing != nil { break }
                }
            }
        }
        log.close()
        if result.moved == 0 {
            if madeRoot { FileOps.removeIfEmpty(oldRoot) }
            if logURL == nil { setAside(log.url); result.log = nil }
        }
        return result
    }

    /// Nothing was moved, so there's nothing to undo: rename the empty log out of the way.
    private static func setAside(_ log: URL) {
        let undone = log.deletingLastPathComponent()
            .appendingPathComponent(log.lastPathComponent.replacingOccurrences(of: RunLog.prefix, with: RunLog.undonePrefix))
        _ = try? FileOps.moveNoReplace(from: log, to: undone)
    }

    /// Look through one or more folders (and their subfolders) for files that are exactly the same.
    public static func planCompare(folders: [URL], includeSubfolders: Bool = true, status: ((String) -> Void)? = nil,
                                   cancelled: () -> Bool = { false }) -> ComparePlan {
        var all: [FileItem] = []
        var perFolder: [Int] = []
        for (i, folder) in folders.enumerated() {
            status?("Looking inside \(folder.lastPathComponent)…")
            let files = !includeSubfolders ? Scanner.looseFiles(in: folder, root: i)
                : Scanner.allFiles(in: folder, root: i, skip: folder.appendingPathComponent(duplicatesFolder),
                                         progress: { status?("Looking inside \(folder.lastPathComponent)… \($0) files") },
                                         cancelled: cancelled)
            perFolder.append(files.count)
            all.append(contentsOf: files)
        }
        let found = Duplicates.groups(of: all, progress: { done, total in
            status?("Comparing contents… \(done) of \(total)")
        }, cancelled: cancelled)
        let ordered: [[FileItem]] = found.groups.map { (g: [FileItem]) -> [FileItem] in g.sorted(by: copyOrder) }
        let sorted: [[FileItem]] = ordered.sorted { (a: [FileItem], b: [FileItem]) -> Bool in wasted(a) > wasted(b) }
        var sets: [DupeSet] = []
        for (i, copies) in sorted.enumerated() { sets.append(DupeSet(id: i, copies: copies, keep: 0)) }
        return ComparePlan(folders: folders, sets: sets, filesPerFolder: perFolder, scanned: all.count, unreadable: found.unreadable)
    }

    /// A Check Duplicates result built from the duplicates Sort Folder found: each original
    /// with its copies side by side, the original first and chosen to keep. Files are looked
    /// up fresh on disk, so anything moved or deleted since is left out.
    public static func compareFromSort(folder: URL, pairs: [(copy: URL, original: URL)]) -> ComparePlan {
        let base = folder.standardizedFileURL.path
        func item(_ url: URL) -> FileItem? {
            let p = url.standardizedFileURL.path
            let rel = p.hasPrefix(base + "/") ? String(p.dropFirst(base.count + 1)) : url.lastPathComponent
            return Scanner.item(for: url, root: 0, relative: rel)
        }
        var order: [String] = []
        var groups: [String: [FileItem]] = [:]
        for pair in pairs {
            guard let copy = item(pair.copy) else { continue }
            let key = pair.original.standardizedFileURL.path
            if groups[key] == nil {
                guard let original = item(pair.original) else { continue }
                groups[key] = [original]
                order.append(key)
            }
            if !groups[key]!.contains(where: { $0.url.path == copy.url.path }) { groups[key]!.append(copy) }
        }
        var sets: [DupeSet] = []
        for key in order where (groups[key]?.count ?? 0) > 1 {
            sets.append(DupeSet(id: sets.count, copies: groups[key]!, keep: 0))
        }
        let count = Set(sets.flatMap { $0.copies.map(\.url.path) }).count
        return ComparePlan(folders: [folder], sets: sets, filesPerFolder: [count], scanned: count, unreadable: 0)
    }

    /// True when both are on the same disk, so a file can be moved between them by renaming.
    public static func sameDisk(_ a: URL, _ b: URL) -> Bool {
        guard let da = FileOps.disk(of: a), let db = FileOps.disk(of: b) else { return false }
        return da == db
    }

    /// Before moving: if files have to be copied to another disk and it doesn't have room for them all,
    /// says how much is needed and how much is free. nil when everything fits.
    public static func spaceShortfall(_ moves: [PlannedMove]) -> Shortfall? {
        var need: [Int32: (bytes: Int64, at: URL)] = [:]
        for m in moves {
            let place = FileOps.existingAncestor(m.to.deletingLastPathComponent())
            guard let there = FileOps.disk(of: place), let here = FileOps.disk(of: m.from), here != there else { continue }
            need[there] = ((need[there]?.bytes ?? 0) + m.file.size, place)
        }
        for (_, n) in need {
            if let free = FileOps.freeSpace(n.at), free < n.bytes {
                return Shortfall(needed: n.bytes, free: free, place: FileOps.diskName(n.at))
            }
        }
        return nil
    }

    /// With "Include Subfolder Contents" on, a folder inside another chosen folder is already covered
    /// by it: returns the folders without those, and which were left out.
    public static func dropInner(_ folders: [URL]) -> (kept: [URL], left: [URL]) {
        let left = folders.filter { f in folders.contains { FileOps.isInside(f, $0) } }
        return (folders.filter { !left.contains($0) }, left)
    }

    /// Copies in the first folder first, then oldest first.
    static func copyOrder(_ a: FileItem, _ b: FileItem) -> Bool {
        if a.root != b.root { return a.root < b.root }
        if a.modified != b.modified { return a.modified < b.modified }
        return a.url.path < b.url.path
    }

    /// Space the extra copies in a set take up.
    static func wasted(_ group: [FileItem]) -> Int64 {
        guard let first = group.first else { return 0 }
        return first.size * Int64(group.count - 1)
    }

    /// The moves for "Move extras to Duplicates": every copy except the one to keep goes into a
    /// Duplicates folder inside the folder it was found in, keeping its subfolder path. With a
    /// `destination`, they all go straight into that one folder instead (a name that's taken
    /// gets " (1)").
    public static func compareMoves(_ plan: ComparePlan, destination: URL? = nil) -> [Int: [PlannedMove]] {
        var byRoot: [Int: [PlannedMove]] = [:]
        var taken = Set<String>()
        for set in plan.sets {
            let keeper = set.copies[set.keep]
            for (i, copy) in set.copies.enumerated() where i != set.keep {
                let root = plan.folders[copy.root]
                let target = destination.map { $0.appendingPathComponent(copy.name) }
                    ?? root.appendingPathComponent(duplicatesFolder).appendingPathComponent(copy.relativePath)
                let to = FileOps.freeName(target, taken: &taken)
                byRoot[copy.root, default: []].append(PlannedMove(file: copy, to: to, category: duplicatesFolder, copyOf: keeper.url))
            }
        }
        return byRoot
    }

    /// For the Sort queue: the same moves as `plan`, but into `dest` (each source gets its own
    /// output subfolder) instead of inside the source folder.
    public static func retarget(_ plan: SortPlan, into dest: URL) -> [PlannedMove] {
        var taken = Set<String>()
        return plan.moves.map { m in
            let to = FileOps.freeName(dest.appendingPathComponent(m.category, isDirectory: true).appendingPathComponent(m.file.name), taken: &taken)
            return PlannedMove(file: m.file, to: to, category: m.category, copyOf: m.copyOf)
        }
    }

    /// A folder name for a source folder, safe to create.
    public static func safeFolderName(_ source: URL) -> String {
        let name = source.lastPathComponent.replacingOccurrences(of: "/", with: "_").trimmingCharacters(in: .whitespaces)
        return name.isEmpty ? "Folder" : name
    }

    /// parent/name, or parent/name (2), name (3)... if that's taken on disk or already handed out.
    public static func freeFolderName(in parent: URL, name: String, taken: inout Set<String>) -> URL {
        var candidate = parent.appendingPathComponent(name, isDirectory: true)
        var n = 2
        while taken.contains(candidate.path.lowercased()) || FileOps.exists(candidate) {
            candidate = parent.appendingPathComponent("\(name) (\(n))", isDirectory: true)
            n += 1
        }
        taken.insert(candidate.path.lowercased())
        return candidate
    }

    /// Do the moves, writing each one to a log in `root` the moment it happens. `foldersRoot` is where
    /// new folders may be made and tracked for Undo (`root` itself when nil). A file that can't be moved
    /// is left alone and listed in `retry`. If a drive disappears the run stops and the rest are listed
    /// in `remaining`.
    public static func perform(_ moves: [PlannedMove], root: URL, foldersRoot: URL? = nil, allowCopy: Bool = false, progress: ((Int, Int) -> Void)? = nil) -> MoveOutcome {
        var outcome = MoveOutcome()
        guard let first = moves.first else { return outcome }
        if let gone = FileOps.missingRoot(root) ?? FileOps.missingRoot(first.to) {
            outcome.interrupted = true; outcome.missing = gone; outcome.remaining = moves
            return outcome
        }
        let log: RunLog
        do { log = try RunLog(in: root) } catch {
            outcome.failed = moves.map { "\($0.file.name): couldn't start the undo log, so nothing was moved." }
            outcome.retry = moves
            return outcome
        }
        outcome.logs = [log.url]
        for (i, move) in moves.enumerated() {
            var done = false
            do {
                try FileOps.makeFolders(for: move.to, under: foldersRoot ?? root, made: { log.made($0) })
                let final = try FileOps.moveOrCopy(from: move.from, to: move.to, allowCopy: allowCopy)
                outcome.moved.append(DoneMove(plan: move, now: final))
                done = true
                try log.moved(from: move.from, to: final)
            } catch {
                if let gone = goneDrive(move) {
                    // a drive went away: stop here. The original of a file that didn't make it was never removed.
                    outcome.interrupted = true; outcome.missing = gone
                    outcome.remaining = Array(moves[(done ? i + 1 : i)...])
                    break
                }
                if done {
                    outcome.failed.append("\(move.file.name): moved, but it couldn't be written to the undo log, so Undo won't bring it back.")
                } else {
                    outcome.failed.append("\(move.file.name): \(error.localizedDescription)")
                    outcome.retry.append(move)
                }
            }
            progress?(i + 1, moves.count)
        }
        log.close()
        if outcome.moved.isEmpty {
            setAside(log.url)
            outcome.logs = []
        }
        return outcome
    }

    /// After a move failed: the drive that is no longer connected, if that's why. A drive that was just
    /// unplugged can take a moment to disappear, so when its folders have stopped answering, wait briefly.
    private static func goneDrive(_ move: PlannedMove) -> String? {
        for _ in 0..<15 {
            if let gone = FileOps.missingRoot(move.from) ?? FileOps.missingRoot(move.to) { return gone }
            let answering = [move.from, move.to].allSatisfy { FileOps.disk(of: $0.deletingLastPathComponent()) != nil }
            if answering { return nil }
            usleep(100_000)
        }
        return nil
    }
}
