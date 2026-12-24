import SwiftUI
import AppKit
import TidyCore

/// Passes progress text from background work to the window, at most ten times a second.
final class ProgressRelay: @unchecked Sendable {
    private let lock = NSLock()
    private var last = Date.distantPast
    private var cancelled = false
    private let post: @MainActor (String, Double?) -> Void

    init(_ post: @escaping @MainActor (String, Double?) -> Void) { self.post = post }

    /// `fraction` is 0 to 1 while files are moving, otherwise nil.
    func send(_ text: String, _ fraction: Double? = nil) {
        lock.lock()
        let now = Date()
        let due = now.timeIntervalSince(last) > 0.1
        if due { last = now }
        lock.unlock()
        if due { Task { @MainActor in self.post(text, fraction) } }
    }

    func cancel() { lock.lock(); cancelled = true; lock.unlock() }
    var isCancelled: Bool { lock.lock(); defer { lock.unlock() }; return cancelled }
}

struct StatusLine: Equatable {
    var text: String
    var isError = false
}

enum ViewMode: String { case grid, list }

/// One folder being sorted: where its files are, where its type folders go, and what happened.
struct SortJob: Identifiable, Sendable {
    let source: URL
    /// The folder the type folders (Images, Documents...) are made in: the source itself, or its own subfolder of the output folder.
    let root: URL
    let plan: SortPlan
    let moves: [PlannedMove]
    var outcome: MoveOutcome?
    var id: String { source.path }
}

/// What Check Duplicates did, and what is still to do.
struct CompareRun {
    let plan: ComparePlan
    let destination: URL?
    var moved: [DoneMove] = []
    var failed: [String] = []
    /// Moves still to do, by folder: files that were skipped, or not started because the run stopped.
    var pending: [Int: [PlannedMove]] = [:]
    var interrupted = false
    var missing: String?
    var pendingCount: Int { pending.values.reduce(0) { $0 + $1.count } }
}

/// Everything the window shows, and what each button does. Same behaviour as the Windows app.
@MainActor
final class AppModel: ObservableObject {
    static let shared = AppModel()

    enum Tab { case sort, dupes }

    enum SortState {
        case empty
        case working
        case preview([SortJob])
        case done([SortJob])
        case message(title: String, body: String)
    }

    enum CompareState {
        case empty
        case working
        case results(ComparePlan)
        case done(CompareRun)
        case message(title: String, body: String)
    }

    @Published var tab: Tab = .sort {
        didSet {
            // Coming back to Sort Folder after moving or putting back duplicates there:
            // look at the folders again so the list matches what's on disk now.
            if tab == .sort && oldValue != .sort && sortNeedsRefresh {
                sortNeedsRefresh = false
                if case .preview = sortState { preview() }
            }
        }
    }
    private var sortNeedsRefresh = false
    @Published private(set) var busy = false
    /// 0 to 1 while files are moving, otherwise nil.
    @Published private(set) var progress: Double?

    // Sort Folder
    /// The folders chosen to sort, shown as pills. Each is sorted on its own.
    @Published private(set) var sortFolders: [URL] = []
    /// Optional: each folder gets its own subfolder in here. nil: each folder is sorted inside itself.
    @Published private(set) var sortOutput: URL?
    @Published private(set) var sortState: SortState = .empty
    @Published var showAllDuplicates = false
    /// "Include Subfolder Contents" on Sort Folder: off unless the person turns it on.
    @Published private(set) var includeSubSort = false
    /// "Include Subfolder Contents" on Check Duplicates: its own setting, on to begin with.
    @Published private(set) var includeSubDupes = true
    @Published var sortStatus = StatusLine(text: "")
    @Published var viewMode: ViewMode = ViewMode(rawValue: UserDefaults.standard.string(forKey: "viewMode") ?? "") ?? .grid {
        didSet { UserDefaults.standard.set(viewMode.rawValue, forKey: "viewMode") }
    }

    // Check Duplicates
    @Published private(set) var compareFolders: [URL] = []
    @Published private(set) var compareState: CompareState = .empty
    @Published var compareStatus = StatusLine(text: "")
    /// Where "Move extras" puts duplicates. nil: a Duplicates folder inside each folder.
    @Published private(set) var compareDestination: URL? = UserDefaults.standard.string(forKey: "compareDestination").map { URL(fileURLWithPath: $0, isDirectory: true) }

    private var relay: ProgressRelay?
    private var moving = false
    private var sortNote: String?
    private let defaults = UserDefaults.standard
    /// Lets the tests answer the "Move files out of subfolders?" question.
    var confirmOverride: ((String, String) -> Bool)?

    init() {
        compareFolders = (defaults.stringArray(forKey: "compareFolders") ?? []).map { URL(fileURLWithPath: $0, isDirectory: true) }
    }

    var status: StatusLine { tab == .sort ? sortStatus : compareStatus }
    var includeSubfolders: Bool { tab == .sort ? includeSubSort : includeSubDupes }
    var sortJobs: [SortJob] {
        switch sortState {
        case .preview(let jobs), .done(let jobs): return jobs
        default: return []
        }
    }
    var sortIsDone: Bool { if case .done = sortState { return true } else { return false } }

    private func setStatus(_ text: String, error: Bool = false) {
        if tab == .sort { sortStatus = StatusLine(text: text, isError: error) } else { compareStatus = StatusLine(text: text, isError: error) }
    }

    // MARK: Picking folders

    private func pick(_ message: String, prompt: String, many: Bool, startIn: URL? = nil) -> [URL] {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = !many
        panel.allowsMultipleSelection = many
        panel.prompt = prompt
        panel.message = message
        if let startIn { panel.directoryURL = startIn }
        return panel.runModal() == .OK ? panel.urls : []
    }

    /// The "+" button: pick one or more folders to add.
    func choose() {
        guard !busy else { return }
        let dupes = tab == .dupes
        let picked = pick(dupes ? "Choose folders to check for duplicates" : "Choose folders to sort", prompt: dupes ? "Add" : "Choose", many: true)
        guard !picked.isEmpty else { return }
        if dupes { addCompareFolders(picked) } else { addSortFolders(picked) }
    }

    /// Folders dropped on the window or on the Dock icon.
    func handleDrop(_ urls: [URL]) {
        bringToFront()
        guard !busy else { return }
        let folders = urls.filter { FileOps.isFolder($0) }
        guard !folders.isEmpty else { setStatus("Drop a folder, not a file.", error: true); return }
        if tab == .sort { addSortFolders(folders) } else { addCompareFolders(folders) }
    }

    func bringToFront() {
        NSApp.activate(ignoringOtherApps: true)
        for window in NSApp.windows where window.isVisible || window.isMiniaturized {
            window.deminiaturize(nil)
            window.makeKeyAndOrderFront(nil)
        }
    }

    private func canRead(_ url: URL) -> Bool {
        (try? FileManager.default.contentsOfDirectory(atPath: url.path)) != nil
    }

    private let accessHelp = "If your Mac asked about access, click Allow. You can also switch it on in System Settings > Privacy & Security > Files and Folders."

    private func confirm(_ title: String, _ text: String, button: String) -> Bool {
        if let confirmOverride { return confirmOverride(title, text) }
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = title
        alert.informativeText = text
        alert.addButton(withTitle: button)
        alert.addButton(withTitle: "Cancel")
        return alert.runModal() == .alertFirstButtonReturn
    }

    private static func names(_ urls: [URL]) -> String { urls.map(\.lastPathComponent).joined(separator: ", ") }
    private static func leftOut(_ inner: String, _ outer: String) -> String { "\(inner) left out: it's inside \(outer), which already includes its subfolders." }

    // MARK: Background work

    private func run<T: Sendable>(_ work: @escaping @Sendable (ProgressRelay) -> T, then finish: @escaping (T) -> Void) {
        busy = true
        progress = nil
        let relay = ProgressRelay { [weak self] text, fraction in
            guard let self, self.busy else { return }
            self.progress = fraction
            self.setStatus(text)
        }
        self.relay = relay
        Task {
            let result = await Task.detached(priority: .userInitiated) { work(relay) }.value
            self.relay = nil
            self.busy = false
            self.progress = nil
            finish(result)
        }
    }

    var isScanning: Bool {
        guard busy else { return false }
        if tab == .sort, case .working = sortState { return !moving }
        if tab == .dupes, case .working = compareState { return true }
        return false
    }

    func stop() { relay?.cancel(); setStatus("Stopping…") }

    /// Turn "Include Subfolder Contents" on or off for the tab being shown. A list on screen is made again so it matches.
    func setIncludeSubfolders(_ on: Bool) {
        guard !busy, includeSubfolders != on else { return }
        if tab == .sort {
            includeSubSort = on
            if on {
                let (kept, left) = Planner.dropInner(sortFolders)
                if !left.isEmpty { sortFolders = kept; sortNote = Self.leftOut(Self.names(left), "another folder in the list") }
            }
            if case .preview = sortState, !sortFolders.isEmpty { preview(); return }
            if let note = sortNote { sortStatus = StatusLine(text: note, isError: true); sortNote = nil }
        } else {
            includeSubDupes = on
            if on {
                let (kept, left) = Planner.dropInner(compareFolders)
                if !left.isEmpty {
                    compareFolders = kept; saveCompareFolders()
                    compareStatus = StatusLine(text: Self.leftOut(Self.names(left), "another folder in the list"), isError: true)
                }
            }
            if case .results = compareState { if compareFolders.isEmpty { compareState = .empty } else { compare() } }
        }
    }

    // MARK: Sort Folder

    func addSortFolders(_ urls: [URL]) {
        guard !busy else { return }
        // a finished batch is over: new folders start a new one
        switch sortState { case .done, .message: sortFolders = []; default: break }
        var messages: [String] = []
        var added = 0
        for raw in urls {
            let url = URL(fileURLWithPath: Safety.normalized(raw), isDirectory: true)
            let name = url.lastPathComponent
            guard FileOps.isFolder(url) else { messages.append("Can't find a folder at \(Fmt.short(url)). Check the name."); continue }
            if let reason = Safety.refusalReason(for: url) { messages.append(reason); continue }
            if sortFolders.contains(where: { $0.path == url.path }) { messages.append("\(name) is already in the list."); continue }
            if includeSubSort {
                if let outer = sortFolders.first(where: { FileOps.isInside(url, $0) }) { messages.append(Self.leftOut(name, outer.lastPathComponent)); continue }
                for f in sortFolders where FileOps.isInside(f, url) { messages.append(Self.leftOut(f.lastPathComponent, name)) }
                sortFolders.removeAll { FileOps.isInside($0, url) }
            }
            if let out = sortOutput, url.path == out.path || FileOps.isInside(url, out) || FileOps.isInside(out, url) {
                messages.append("\(name) and the output folder are inside one another."); continue
            }
            sortFolders.append(url)
            added += 1
        }
        sortNote = messages.first
        if added == 0 {
            if sortFolders.isEmpty { sortState = .empty }
            sortStatus = StatusLine(text: sortNote ?? "Nothing to add.", isError: true)
            sortNote = nil
            return
        }
        preview()
    }

    func removeSortFolder(_ url: URL) {
        guard !busy else { return }
        sortFolders.removeAll { $0.path == url.path }
        sortStatus = StatusLine(text: "")
        if sortFolders.isEmpty { sortState = .empty; return }
        switch sortState { case .done, .message: return; default: preview() }
    }

    /// Look at every folder in the list and show what would move. Nothing moves yet.
    func preview() {
        guard !busy else { return }
        guard !sortFolders.isEmpty else { sortState = .empty; sortStatus = StatusLine(text: "Add a folder first.", isError: true); return }
        if let bad = sortFolders.first(where: { !canRead($0) }) {
            sortStatus = StatusLine(text: "Tidy can't open \(bad.lastPathComponent). If it's on a drive, plug it in. " + accessHelp, isError: true); return
        }
        guard outputIsThere() else { return }
        let folders = sortFolders, output = sortOutput, nested = includeSubSort
        sortState = .working
        showAllDuplicates = false
        moving = false
        sortStatus = StatusLine(text: "Looking at files…")
        run({ relay -> [SortJob]? in
            var jobs: [SortJob] = []
            var taken = Set<String>()
            for f in folders {
                // Duplicates are only counted and flagged here; they're sorted by type like
                // everything else. Check Duplicates is where copies get moved aside.
                let plan = Planner.planSort(folder: f, includeSubfolders: nested, destinationInside: output == nil,
                                            status: { relay.send(folders.count > 1 ? f.lastPathComponent + ": " + $0 : $0) }, cancelled: { relay.isCancelled })
                if relay.isCancelled { return nil }
                if let output {
                    let root = Planner.freeFolderName(in: output, name: Planner.safeFolderName(f), taken: &taken)
                    jobs.append(SortJob(source: f, root: root, plan: plan, moves: Planner.retarget(plan, into: root)))
                } else {
                    jobs.append(SortJob(source: f, root: f, plan: plan, moves: plan.moves))
                }
            }
            return jobs
        }, then: { [weak self] jobs in
            guard let self else { return }
            guard let jobs else { self.sortState = .empty; self.sortStatus = StatusLine(text: "Stopped."); return }
            self.sortState = .preview(jobs)
            self.sortStatus = StatusLine(text: self.sortNote ?? "", isError: self.sortNote != nil)
            self.sortNote = nil
        })
    }

    private func outputIsThere() -> Bool {
        guard let sortOutput, !FileOps.isFolder(sortOutput) else { return true }
        sortStatus = StatusLine(text: "Can't find the output folder \(sortOutput.lastPathComponent). If it's on a drive, plug it in, or clear it.", isError: true)
        return false
    }

    var canMove: Bool {
        if busy { return false }
        if case .preview(let jobs) = sortState { return jobs.contains { !$0.moves.isEmpty } }
        return false
    }

    func moveFiles() {
        guard canMove, case .preview(let all) = sortState else { return }
        let jobs = all.filter { !$0.moves.isEmpty }
        if includeSubSort, jobs.contains(where: { $0.plan.nestedCount > 0 || $0.plan.oldFolders > 0 }),
           !confirm("Move files out of subfolders?",
                    "Include Subfolder Contents is on, so files inside subfolders will move out into the type folders (Images, Documents…). Projects or albums kept together in a subfolder will be split up. Afterwards the original subfolders, even empty ones, are moved into a folder called Old folders. Undo puts everything back.",
                    button: "Move files") { return }
        guard outputIsThere() else { return }
        if let gone = jobs.compactMap({ FileOps.missingRoot($0.source) }).first {
            sortStatus = StatusLine(text: "\(gone) isn't connected. Plug it in, then press Preview.", isError: true); return
        }
        if let short = shortfall(jobs.flatMap(\.moves)) { sortStatus = short; return }
        runSortMoves(all, again: false)
    }

    /// Checks free space before copying to another drive. If short, nothing moves and the message says how much.
    private func shortfall(_ moves: [PlannedMove]) -> StatusLine? {
        guard let s = Planner.spaceShortfall(moves) else { return nil }
        return StatusLine(text: "Not enough room on \(s.place). The files need \(Fmt.size(s.needed)) and \(Fmt.size(s.free)) is free. Nothing was moved.", isError: true)
    }

    /// Moves the files of each job in turn. `again`: only what was skipped or not started last time.
    private func runSortMoves(_ all: [SortJob], again: Bool) {
        let output = sortOutput, queued = sortFolders
        moving = true
        sortState = .working
        sortStatus = StatusLine(text: "Moving…")
        run({ relay -> [SortJob] in
            var jobs = all
            func todo(_ j: SortJob) -> [PlannedMove] { again ? j.outcome?.pending ?? [] : j.moves }
            let total = jobs.reduce(0) { $0 + todo($1).count }
            let many = jobs.filter { !todo($0).isEmpty }.count > 1
            var before = 0
            var stop = false
            for i in jobs.indices {
                let moves = todo(jobs[i])
                if moves.isEmpty { continue }
                if stop {
                    // an earlier folder was cut short by a missing drive: leave the rest for Continue
                    if !again { var o = MoveOutcome(); o.remaining = moves; jobs[i].outcome = o }
                    continue
                }
                let j = jobs[i], offset = before
                let o = Planner.perform(moves, root: j.source, foldersRoot: output, allowCopy: true) { done, _ in
                    relay.send((many ? j.source.lastPathComponent + ": " : "") + "moving \(offset + done) of \(total)", Double(offset + done) / Double(total))
                }
                if again, var first = j.outcome { first.absorb(o); jobs[i].outcome = first } else { jobs[i].outcome = o }
                Self.moveOldFolders(&jobs[i], queued: queued, output: output)
                before += moves.count
                if o.interrupted { stop = true }
            }
            return jobs
        }, then: { [weak self] jobs in
            guard let self else { return }
            self.moving = false
            for j in jobs { for m in j.outcome?.moved ?? [] { Thumbs.shared.alias(from: m.plan.from, to: m.now) } }
            self.sortState = .done(jobs)
            self.sortStatus = StatusLine(text: "")
        })
    }

    /// With Include Subfolder Contents on: once the files are sorted, the original subfolders go into "Old folders".
    nonisolated private static func moveOldFolders(_ job: inout SortJob, queued: [URL], output: URL?) {
        guard job.plan.includeSubfolders, var o = job.outcome, !o.interrupted else { return }
        let source = job.source
        var keep = queued.filter { $0.path != source.path }
        if let output { keep.append(output) }
        let r = Planner.moveOldFolders(in: source, typeFoldersStay: job.root.path == source.path, pending: o.pending.map(\.from), keepOut: keep, log: o.logs.last)
        if let log = r.log, !o.logs.contains(where: { $0.path == log.path }) { o.logs.append(log) }
        o.oldFolders += r.moved
        o.oldFolderNotes = r.notes
        job.outcome = o
    }

    /// "Try again" for files that were skipped, and "Continue" after a run was cut short.
    func continueSort() {
        guard !busy, case .done(let jobs) = sortState else { return }
        let left = jobs.filter { $0.outcome?.hasPending ?? false }
        guard !left.isEmpty else { return }
        if let gone = left.filter({ $0.outcome?.interrupted ?? false }).compactMap({ FileOps.missingRoot($0.source) ?? FileOps.missingRoot($0.root) }).first {
            sortStatus = StatusLine(text: "Connect \(gone) first, then press Continue. Nothing was changed.", isError: true); return
        }
        if let short = shortfall(left.flatMap { $0.outcome?.pending ?? [] }) { sortStatus = short; return }
        runSortMoves(jobs, again: true)
    }

    func undoSort() {
        guard !busy else { return }
        var logs: [URL] = []
        if case .done(let jobs) = sortState { logs = jobs.flatMap { $0.outcome?.logs ?? [] }.filter { FileOps.exists($0) } }
        if logs.isEmpty { logs = sortFolders.compactMap { RunLog.latest(in: $0) } }
        guard !logs.isEmpty else { sortStatus = StatusLine(text: "There's nothing to undo here.", isError: true); return }
        if let missing = logs.flatMap({ RunLog.missingRoots($0) }).first {
            sortStatus = StatusLine(text: "Connect \(missing) to undo. Nothing was changed.", isError: true); return
        }
        sortStatus = StatusLine(text: "Putting files back…")
        let found = logs
        run({ _ in Self.undo(found) }, then: { [weak self] r in
            guard let self else { return }
            self.sortState = .message(title: "Put back \(Fmt.plural(r.back, "file"))", body: Self.undoDetail(r) + " Press Preview to look again.")
            self.sortStatus = StatusLine(text: "")
        })
    }

    /// Newest log first, so a second go (Try again) is taken back before the first.
    nonisolated private static func undo(_ logs: [URL]) -> RunLog.UndoResult {
        var total = RunLog.UndoResult()
        for log in logs.reversed() { total.add(RunLog.undo(log)) }
        return total
    }

    static func undoDetail(_ r: RunLog.UndoResult) -> String {
        var parts: [String] = []
        if r.folders > 0 { parts.append("\(Fmt.plural(r.folders, "old folder")) put back.") }
        if r.renamed > 0 { parts.append("\(Fmt.plural(r.renamed, "file")) had their old spot taken, so they got \"(1)\" added to the name.") }
        if r.missing > 0 { parts.append("\(Fmt.plural(r.missing, "file")) had been moved or deleted since, so they were skipped.") }
        if r.failed > 0 { parts.append("\(Fmt.plural(r.failed, "file")) couldn't be moved back.") }
        if r.foldersLeft > 0 { parts.append("\(Fmt.plural(r.foldersLeft, "old folder")) couldn't be put back (moved, deleted or in use).") }
        return parts.isEmpty ? "Everything is where it was before." : parts.joined(separator: " ")
    }

    /// "Sort Another": back to the start screen, ready for the next folders, no restart needed.
    func sortAnother() {
        guard !busy else { return }
        sortFolders = []
        sortOutput = nil
        sortState = .empty
        showAllDuplicates = false
        sortNote = nil
        sortStatus = StatusLine(text: "")
    }

    // MARK: Output folder

    func chooseOutput() {
        guard !busy, let url = pick("Choose the output folder. Each folder gets its own subfolder in it", prompt: "Choose", many: false, startIn: sortOutput).first else { return }
        setSortOutput(url)
    }

    func setSortOutput(_ raw: URL?) {
        guard !busy else { return }
        if let raw {
            let url = URL(fileURLWithPath: Safety.normalized(raw), isDirectory: true)
            if let reason = Safety.refusalReason(for: url) { sortStatus = StatusLine(text: reason, isError: true); return }
            if let clash = sortFolders.first(where: { $0.path == url.path || FileOps.isInside(url, $0) || FileOps.isInside($0, url) }) {
                sortStatus = StatusLine(text: "The output folder can't be inside \(clash.lastPathComponent), or contain it. Choose a different folder.", isError: true)
                return
            }
            sortOutput = url
        } else {
            sortOutput = nil
        }
        sortStatus = StatusLine(text: "")
        if case .preview = sortState, !sortFolders.isEmpty { preview() }
    }

    /// The "Compare in Check Duplicates" button: opens Check Duplicates with only this folder
    /// in the list and each duplicate Sort Folder found shown beside its original.
    func compareSortDuplicates(_ which: SortJob? = nil) {
        guard !busy, let job = which ?? sortJobs.first(where: { $0.moves.contains(where: \.isDuplicate) }) else { return }
        let folder: URL
        var pairs: [(copy: URL, original: URL)] = []
        if sortIsDone {
            folder = job.root
            let moved = job.outcome?.moved ?? []
            let now = Dictionary(moved.map { ($0.plan.from.path, $0.now) }, uniquingKeysWith: { a, _ in a })
            for m in moved { if let original = m.plan.copyOf { pairs.append((m.now, now[original.path] ?? original)) } }
        } else {
            folder = job.source
            for m in job.moves { if let original = m.copyOf { pairs.append((m.from, original)) } }
        }
        compareFolders = [folder]
        saveCompareFolders()
        tab = .dupes
        compareState = .working
        compareStatus = StatusLine(text: "Looking at the duplicates…")
        let found = pairs
        run({ _ in Planner.compareFromSort(folder: folder, pairs: found) }, then: { [weak self] plan in
            self?.compareState = .results(plan)
            self?.compareStatus = StatusLine(text: "")
        })
    }

    // MARK: Check Duplicates

    func addCompareFolders(_ urls: [URL]) {
        guard !busy else { return }
        var messages: [String] = []
        for raw in urls {
            let url = URL(fileURLWithPath: Safety.normalized(raw), isDirectory: true)
            let name = url.lastPathComponent
            guard FileOps.isFolder(url) else { messages.append("Can't find a folder at \(Fmt.short(url))."); continue }
            if let reason = Safety.refusalReason(for: url) { messages.append(reason); continue }
            if compareFolders.contains(where: { $0.path == url.path }) { messages.append("\(name) is already in the list."); continue }
            if includeSubDupes {
                if let outer = compareFolders.first(where: { FileOps.isInside(url, $0) }) { messages.append(Self.leftOut(name, outer.lastPathComponent)); continue }
                for f in compareFolders where FileOps.isInside(f, url) { messages.append(Self.leftOut(f.lastPathComponent, name)) }
                compareFolders.removeAll { FileOps.isInside($0, url) }
            }
            compareFolders.append(url)
        }
        saveCompareFolders()
        compareState = .empty
        compareStatus = StatusLine(text: messages.first ?? "", isError: !messages.isEmpty)
    }

    func chooseDestination() {
        guard !busy, let url = pick("Choose where Move extras puts the duplicate copies", prompt: "Choose", many: false, startIn: compareDestination).first else { return }
        setDestination(url)
    }

    func setDestination(_ raw: URL?) {
        guard !busy else { return }
        guard let raw else {
            compareDestination = nil
            defaults.removeObject(forKey: "compareDestination")
            compareStatus = StatusLine(text: "")
            return
        }
        let url = URL(fileURLWithPath: Safety.normalized(raw), isDirectory: true)
        if let reason = Safety.refusalReason(for: url) { compareStatus = StatusLine(text: reason, isError: true); return }
        compareDestination = url
        defaults.set(url.path, forKey: "compareDestination")
        compareStatus = StatusLine(text: "")
    }

    func removeCompareFolder(_ url: URL) {
        guard !busy else { return }
        compareFolders.removeAll { $0.path == url.path }
        saveCompareFolders()
        compareState = .empty
        compareStatus = StatusLine(text: "")
    }

    private func saveCompareFolders() { defaults.set(compareFolders.map(\.path), forKey: "compareFolders") }

    func compare() {
        guard !busy else { return }
        guard !compareFolders.isEmpty else { compareStatus = StatusLine(text: "Add a folder to check first.", isError: true); return }
        if let missing = compareFolders.first(where: { !canRead($0) }) {
            compareStatus = StatusLine(text: "Tidy can't open \(missing.lastPathComponent). If it's on a drive, plug it in. " + accessHelp, isError: true)
            return
        }
        let folders = compareFolders, nested = includeSubDupes
        compareState = .working
        compareStatus = StatusLine(text: "Looking inside folders…")
        run({ relay in
            Planner.planCompare(folders: folders, includeSubfolders: nested, status: { relay.send($0) }, cancelled: { relay.isCancelled })
        }, then: { [weak self] plan in
            self?.compareState = .results(plan)
            self?.compareStatus = plan.unreadable > 0
                ? StatusLine(text: "\(Fmt.plural(plan.unreadable, "file")) couldn't be read and were left out.", isError: true)
                : StatusLine(text: "")
        })
    }

    func keep(set: Int, copy: Int) {
        guard !busy, case .results(var plan) = compareState, plan.sets.indices.contains(set) else { return }
        plan.sets[set].keep = copy
        compareState = .results(plan)
    }

    var canMoveExtras: Bool {
        if busy { return false }
        if case .results(let plan) = compareState { return !plan.sets.isEmpty }
        return false
    }

    func moveExtras() {
        guard canMoveExtras, case .results(let plan) = compareState else { return }
        if let d = compareDestination, !FileOps.isFolder(d) {
            compareStatus = StatusLine(text: "Can't find the destination folder \(d.lastPathComponent). If it's on a drive, plug it in, or choose another.", isError: true)
            return
        }
        let byRoot = Planner.compareMoves(plan, destination: compareDestination)
        if let short = shortfall(byRoot.values.flatMap { $0 }) { compareStatus = short; return }
        runExtras(CompareRun(plan: plan, destination: compareDestination, pending: byRoot), priorLogs: [])
    }

    /// Moves the pending extras folder by folder. A different drive needs no warning: files are copied, checked, then removed.
    private func runExtras(_ start: CompareRun, priorLogs: [String]) {
        let total = start.pendingCount
        compareStatus = StatusLine(text: "Moving…")
        run({ relay -> (CompareRun, [URL]) in
            var result = start
            result.pending = [:]; result.failed = []; result.interrupted = false; result.missing = nil
            var logs: [URL] = []
            var before = 0
            for (root, moves) in start.pending.sorted(by: { $0.key < $1.key }) {
                if result.interrupted { result.pending[root] = moves; continue }
                let offset = before
                let o = Planner.perform(moves, root: start.plan.folders[root], foldersRoot: start.destination, allowCopy: true) { done, _ in
                    relay.send("Moving \(offset + done) of \(total)", Double(offset + done) / Double(total))
                }
                result.moved += o.moved; result.failed += o.failed; logs += o.logs
                if o.hasPending { result.pending[root] = o.pending }
                if o.interrupted { result.interrupted = true; result.missing = o.missing }
                before += moves.count
            }
            return (result, logs)
        }, then: { [weak self] result, logs in
            guard let self else { return }
            for m in result.moved { Thumbs.shared.alias(from: m.plan.from, to: m.now) }
            self.defaults.set(priorLogs + logs.map(\.path), forKey: "compareUndoLogs")
            if !result.moved.isEmpty { self.sortNeedsRefresh = true }
            self.compareState = .done(result)
            self.compareStatus = StatusLine(text: "")
        })
    }

    /// "Try again" for files that were skipped, and "Continue" after a run was cut short.
    func continueExtras() {
        guard !busy, case .done(let last) = compareState, last.pendingCount > 0 else { return }
        let moves = last.pending.values.flatMap { $0 }
        if last.interrupted, let gone = moves.compactMap({ FileOps.missingRoot($0.from) ?? FileOps.missingRoot($0.to) }).first {
            compareStatus = StatusLine(text: "Connect \(gone) first, then press Continue. Nothing was changed.", isError: true); return
        }
        if let short = shortfall(moves) { compareStatus = short; return }
        runExtras(last, priorLogs: defaults.stringArray(forKey: "compareUndoLogs") ?? [])
    }

    func undoCompare() {
        guard !busy else { return }
        let all = (defaults.stringArray(forKey: "compareUndoLogs") ?? []).map { URL(fileURLWithPath: $0) }
        if let missing = all.compactMap({ FileOps.missingRoot($0) }).first ?? all.flatMap({ RunLog.missingRoots($0) }).first {
            compareStatus = StatusLine(text: "Connect \(missing) to undo. Nothing was changed.", isError: true); return
        }
        let logs = all.filter { FileOps.exists($0) }
        guard !logs.isEmpty else { compareStatus = StatusLine(text: "There's nothing to undo from Check Duplicates.", isError: true); return }
        compareStatus = StatusLine(text: "Putting files back…")
        run({ _ in Self.undo(logs) }, then: { [weak self] r in
            guard let self else { return }
            self.defaults.removeObject(forKey: "compareUndoLogs")
            if r.back > 0 { self.sortNeedsRefresh = true }
            self.compareState = .message(title: "Put back \(Fmt.plural(r.back, "file"))", body: Self.undoDetail(r))
            self.compareStatus = StatusLine(text: "")
        })
    }

    // MARK: Finder

    func open(_ url: URL) { NSWorkspace.shared.open(url) }
    func reveal(_ url: URL) { NSWorkspace.shared.activateFileViewerSelecting([url]) }
    func openFolder(_ url: URL) { NSWorkspace.shared.open(url) }
}
