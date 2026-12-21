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
    public init() {}
}

public enum Planner {
    public static let duplicatesFolder = "Duplicates"

    /// Plan where each loose file in `folder` goes. Files go into a subfolder named after their
    /// type. A file that's an exact copy of another (a loose file, or one already sorted into
    /// its type folder) goes into Duplicates instead. With `deep`, copies anywhere in the
    /// subfolders are found too and moved into Duplicates, keeping the oldest copy.
    public static func planSort(folder: URL, deep: Bool, separateDuplicates: Bool = true, status: ((String) -> Void)? = nil,
                                cancelled: () -> Bool = { false }) -> SortPlan {
        status?("Looking at files…")
        let loose = Scanner.looseFiles(in: folder)
        var pool = loose
        var poolPaths = Set(loose.map(\.url.path))
        var alreadySorted = Set<String>()

        for cat in Set(loose.map { Categories.forFile(named: $0.name).name }) {
            let dir = folder.appendingPathComponent(cat, isDirectory: true)
            for f in Scanner.looseFiles(in: dir) where !poolPaths.contains(f.url.path) {
                pool.append(f); poolPaths.insert(f.url.path); alreadySorted.insert(f.url.path)
            }
        }
        if deep {
            let all = Scanner.allFiles(in: folder, skip: folder.appendingPathComponent(duplicatesFolder),
                                       progress: { status?("Looking in subfolders… \($0) files") }, cancelled: cancelled)
            for f in all where !poolPaths.contains(f.url.path) {
                pool.append(f); poolPaths.insert(f.url.path); alreadySorted.insert(f.url.path)
            }
        }

        let found = Duplicates.groups(of: pool, progress: { done, total in
            status?("Comparing contents… \(done) of \(total)")
        }, cancelled: cancelled)

        var copyOf: [String: URL] = [:]
        var deepExtras: [FileItem] = []
        let loosePaths = Set(loose.map(\.url.path))
        for group in found.groups {
            let keep = (deep ? nil : group.first { alreadySorted.contains($0.url.path) }) ?? Duplicates.defaultKeeper(group)
            for f in group where f.url.path != keep.url.path && (deep || !alreadySorted.contains(f.url.path)) {
                copyOf[f.url.path] = keep.url
                if separateDuplicates && !loosePaths.contains(f.url.path) { deepExtras.append(f) }
            }
        }

        var taken = Set<String>()
        var moves: [PlannedMove] = []
        for f in loose {
            let keep = copyOf[f.url.path]
            let cat = (keep != nil && separateDuplicates) ? duplicatesFolder : Categories.forFile(named: f.name).name
            let to = FileOps.freeName(folder.appendingPathComponent(cat).appendingPathComponent(f.name), taken: &taken)
            moves.append(PlannedMove(file: f, to: to, category: cat, copyOf: keep))
        }
        let base = folder.standardizedFileURL.path
        for f in deepExtras {
            let rel = String(f.url.standardizedFileURL.path.dropFirst(base.count + 1))
            let to = FileOps.freeName(folder.appendingPathComponent(duplicatesFolder).appendingPathComponent(rel), taken: &taken)
            moves.append(PlannedMove(file: f, to: to, category: duplicatesFolder, copyOf: copyOf[f.url.path]))
        }
        return SortPlan(folder: folder, moves: moves, unreadable: found.unreadable)
    }

    /// Look through several folders (and their subfolders) for files that are exactly the same.
    public static func planCompare(folders: [URL], status: ((String) -> Void)? = nil,
                                   cancelled: () -> Bool = { false }) -> ComparePlan {
        var all: [FileItem] = []
        var perFolder: [Int] = []
        for (i, folder) in folders.enumerated() {
            status?("Looking inside \(folder.lastPathComponent)…")
            let files = Scanner.allFiles(in: folder, root: i, skip: folder.appendingPathComponent(duplicatesFolder),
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
        let key: URLResourceKey = .volumeIdentifierKey
        guard let va = try? a.resourceValues(forKeys: [key]).allValues[key] as? NSObject,
              let vb = try? b.resourceValues(forKeys: [key]).allValues[key] as? NSObject else { return false }
        return va.isEqual(vb)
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

    /// Do the moves, writing each one to a log in `root` the moment it happens.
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

    public static func perform(_ moves: [PlannedMove], root: URL, allowCopy: Bool = false, progress: ((Int, Int) -> Void)? = nil) -> MoveOutcome {
        var outcome = MoveOutcome()
        guard !moves.isEmpty else { return outcome }
        let log: RunLog
        do { log = try RunLog(in: root) } catch {
            outcome.failed = moves.map { "\($0.file.name): couldn't start the undo log, so nothing was moved." }
            return outcome
        }
        defer { log.close() }
        outcome.logs = [log.url]
        for (i, move) in moves.enumerated() {
            do {
                try FileOps.makeFolders(for: move.to, under: root, made: { log.made($0) })
                let final = try FileOps.moveOrCopy(from: move.from, to: move.to, allowCopy: allowCopy)
                log.moved(from: move.from, to: final)
                outcome.moved.append(DoneMove(plan: move, now: final))
            } catch {
                outcome.failed.append("\(move.file.name): \(error.localizedDescription)")
            }
            progress?(i + 1, moves.count)
        }
        if outcome.moved.isEmpty {
            // nothing moved, so there's nothing to undo: set the empty log aside
            log.close()
            let undone = root.appendingPathComponent(log.url.lastPathComponent.replacingOccurrences(of: RunLog.prefix, with: RunLog.undonePrefix))
            _ = try? FileOps.moveNoReplace(from: log.url, to: undone)
            outcome.logs = []
        }
        return outcome
    }
}
