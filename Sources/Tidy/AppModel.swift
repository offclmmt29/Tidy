import SwiftUI
import AppKit
import TidyCore

/// Passes progress text from background work to the window, at most ten times a second.
final class ProgressRelay: @unchecked Sendable {
    private let lock = NSLock()
    private var last = Date.distantPast
    private var cancelled = false
    private let post: @MainActor (String) -> Void

    init(_ post: @escaping @MainActor (String) -> Void) { self.post = post }

    func send(_ text: String) {
        lock.lock()
        let now = Date()
        let due = now.timeIntervalSince(last) > 0.1
        if due { last = now }
        lock.unlock()
        if due { Task { @MainActor in self.post(text) } }
    }

    func cancel() { lock.lock(); cancelled = true; lock.unlock() }
    var isCancelled: Bool { lock.lock(); defer { lock.unlock() }; return cancelled }
}

struct StatusLine: Equatable {
    var text: String
    var isError = false
}

enum ViewMode: String { case grid, list }

/// One folder waiting in the Sort queue, with its own output subfolder.
struct QueueItem: Identifiable {
    enum Status { case waiting, working, done, failed }
    let id = UUID()
    let source: URL
    var dest: URL?
    var status: Status = .waiting
    var text = "Waiting"
    var outcome: MoveOutcome?
    var log: URL?
}

@MainActor
final class AppModel: ObservableObject {
    static let shared = AppModel()

    enum Tab { case sort, dupes }

    enum SortState {
        case empty
        case working
        case preview(SortPlan)
        case done(folder: URL, outcome: MoveOutcome)
        case message(title: String, body: String)
        case queue
    }

    enum CompareState {
        case empty
        case working
        case results(ComparePlan)
        case done(folders: [URL], moved: [DoneMove], failed: Int, destination: URL?)
        case message(title: String, body: String)
    }

    @Published var tab: Tab = .sort {
        didSet {
            // Coming back to Sort Folder after moving or putting back duplicates there:
            // look at the folder again so the list matches what's on disk now.
            if tab == .sort && oldValue != .sort && sortNeedsRefresh {
                sortNeedsRefresh = false
                if case .preview = sortState { preview() }
            }
        }
    }
    private var sortNeedsRefresh = false
    @Published var busy = false

    // Sort Folder
    @Published var folder: URL?
    @Published var pathText = ""
    @Published var sortState: SortState = .empty
    @Published var showAllDuplicates = false
    @Published var sortStatus = StatusLine(text: "Choose a folder above, or drop one on this window. Then press Preview.")
    @Published var viewMode: ViewMode = ViewMode(rawValue: UserDefaults.standard.string(forKey: "viewMode") ?? "") ?? .grid {
        didSet { UserDefaults.standard.set(viewMode.rawValue, forKey: "viewMode") }
    }

    // Sort queue: several folders, one output folder, each source in its own subfolder of it
    @Published var queue: [QueueItem] = []
    @Published var outputFolder: URL?
    var queueFinished: Bool { !queue.isEmpty && queue.allSatisfy { $0.status == .done || $0.status == .failed } }
    var canStartQueue: Bool {
        if busy { return false }
        if case .queue = sortState { return outputFolder != nil && queue.contains { $0.status != .done } }
        return false
    }
    var inQueue: Bool { if case .queue = sortState { return true } else { return false } }

    // Check Duplicates
    @Published var compareFolders: [URL] = []
    @Published var compareState: CompareState = .empty
    @Published var compareStatus = StatusLine(text: "Add one or more folders, then press Compare.")
    /// Where "Move extras" puts duplicates. nil: a Duplicates folder inside each folder.
    @Published var compareDestination: URL? = UserDefaults.standard.string(forKey: "compareDestination").map { URL(fileURLWithPath: $0, isDirectory: true) }

    private var relay: ProgressRelay?
    private let defaults = UserDefaults.standard

    init() {
        if let saved = defaults.string(forKey: "folder") {
            folder = URL(fileURLWithPath: saved, isDirectory: true)
            pathText = Fmt.short(folder!)
        }
        compareFolders = (defaults.stringArray(forKey: "compareFolders") ?? []).map { URL(fileURLWithPath: $0, isDirectory: true) }
        if !compareFolders.isEmpty { compareStatus = StatusLine(text: Self.readyText(compareFolders.count)) }
    }

    var status: StatusLine { tab == .sort ? sortStatus : compareStatus }

    private func setStatus(_ text: String, error: Bool = false) {
        if tab == .sort { sortStatus = StatusLine(text: text, isError: error) } else { compareStatus = StatusLine(text: text, isError: error) }
    }

    // MARK: Picking folders

    func choose() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = true
        panel.prompt = tab == .dupes ? "Add" : "Choose"
        panel.message = tab == .dupes ? "Choose folders to check for duplicates" : "Choose a folder to sort (or several to queue)"
        if let folder, tab == .sort { panel.directoryURL = folder }
        guard panel.runModal() == .OK, !panel.urls.isEmpty else { return }
        if tab == .dupes { addCompareFolders(panel.urls) }
        else if panel.urls.count == 1 && !inQueue { useFolder(panel.urls[0]) }
        else { addToQueue(panel.urls) }
    }

    /// "Add folders…": adds to the Sort queue (the folder being previewed joins it).
    func addFolders() {
        guard !busy else { return }
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = true
        panel.prompt = "Add"
        panel.message = "Choose folders to add to the queue"
        guard panel.runModal() == .OK, !panel.urls.isEmpty else { return }
        addToQueue(panel.urls)
    }

    /// Folders dropped on the window or on the Dock icon.
    func handleDrop(_ urls: [URL]) {
        bringToFront()
        let folders = urls.filter { isFolder($0) }
        guard !folders.isEmpty else {
            setStatus("Drop a folder, not a file.", error: true)
            return
        }
        if tab != .sort { addCompareFolders(folders) }
        else if folders.count == 1 && !inQueue { useFolder(folders[0]) }
        else { addToQueue(folders) }
    }

    func bringToFront() {
        NSApp.activate(ignoringOtherApps: true)
        for window in NSApp.windows where window.isVisible || window.isMiniaturized {
            window.deminiaturize(nil)
            window.makeKeyAndOrderFront(nil)
        }
    }

    func usePathText() {
        var p = pathText.trimmingCharacters(in: .whitespacesAndNewlines)
        p = p.trimmingCharacters(in: CharacterSet(charactersIn: "'\"")).replacingOccurrences(of: "\\ ", with: " ")
        guard !p.isEmpty else { setStatus("Type or choose a folder first.", error: true); return }
        useFolder(URL(fileURLWithPath: (p as NSString).expandingTildeInPath, isDirectory: true))
    }

    func useFolder(_ url: URL) {
        guard !busy else { return }
        if inQueue { addToQueue([url]); return }
        let url = URL(fileURLWithPath: Safety.normalized(url), isDirectory: true)
        pathText = Fmt.short(url)
        guard isFolder(url) else { setStatus("Can't find a folder at \(Fmt.short(url)). Check the name.", error: true); return }
        if let reason = Safety.refusalReason(for: url) { sortState = .empty; setStatus(reason, error: true); return }
        folder = url
        defaults.set(url.path, forKey: "folder")
        preview()
    }

    private func isFolder(_ url: URL) -> Bool {
        var isDir: ObjCBool = false
        return FileManager.default.fileExists(atPath: url.path, isDirectory: &isDir) && isDir.boolValue
    }

    private func canRead(_ url: URL) -> Bool {
        (try? FileManager.default.contentsOfDirectory(atPath: url.path)) != nil
    }

    private let accessHelp = "If your Mac asked about access, click Allow. You can also switch it on in System Settings > Privacy & Security > Files and Folders."

    // MARK: Background work

    private func run<T>(_ work: @escaping @Sendable (ProgressRelay) -> T, then finish: @escaping (T) -> Void) {
        busy = true
        let relay = ProgressRelay { [weak self] text in self?.setStatus(text) }
        self.relay = relay
        Task {
            let result = await Task.detached(priority: .userInitiated) { work(relay) }.value
            self.relay = nil
            self.busy = false
            finish(result)
        }
    }

    var isScanning: Bool {
        guard busy else { return false }
        if tab == .sort, case .working = sortState { return true }
        if tab == .dupes, case .working = compareState { return true }
        return false
    }

    func stop() { relay?.cancel(); setStatus("Stopping…") }

    // MARK: Sort Folder

    func preview() {
        guard !busy else { return }
        guard let folder else { setStatus("Choose a folder first.", error: true); return }
        if let reason = Safety.refusalReason(for: folder) { setStatus(reason, error: true); return }
        guard canRead(folder) else { setStatus("Tidy can't open \(folder.lastPathComponent). " + accessHelp, error: true); return }
        sortState = .working
        showAllDuplicates = false
        sortStatus = StatusLine(text: "Looking at files…")
        run({ relay in
            // Duplicates are only counted and flagged here; they're sorted by type like
            // everything else. Check Duplicates is where copies get moved aside.
            Planner.planSort(folder: folder, deep: false, separateDuplicates: false, status: { relay.send($0) }, cancelled: { relay.isCancelled })
        }, then: { [weak self] (plan: SortPlan) in
            guard let self else { return }
            self.sortState = .preview(plan)
            var text = plan.moves.isEmpty ? "Nothing to do here." : "Check the list, then press Move files. Nothing moves until you do."
            if plan.unreadable > 0 { text += " \(Fmt.plural(plan.unreadable, "file")) couldn't be read for the duplicate check, so they'll just be sorted by type." }
            self.sortStatus = StatusLine(text: text)
        })
    }

    var canMove: Bool {
        if busy { return false }
        if case .preview(let plan) = sortState { return !plan.moves.isEmpty }
        return false
    }

    func moveFiles() {
        guard canMove, case .preview(let plan) = sortState else { return }
        let total = plan.moves.count
        sortStatus = StatusLine(text: "Moving…")
        run({ relay in
            Planner.perform(plan.moves, root: plan.folder, progress: { done, _ in relay.send("Moving… \(done) of \(total)") })
        }, then: { [weak self] (outcome: MoveOutcome) in
            guard let self else { return }
            for m in outcome.moved { Thumbs.shared.alias(from: m.plan.from, to: m.now) }
            self.sortState = .done(folder: plan.folder, outcome: outcome)
            var text = "Done. \(outcome.moved.count) moved."
            if !outcome.failed.isEmpty { text += " \(outcome.failed.count) couldn't be moved and stayed where they were." }
            self.sortStatus = StatusLine(text: text + " Nothing was deleted.", isError: false)
        })
    }

    func undoSort() {
        guard !busy else { return }
        if inQueue { undoQueue(); return }
        guard let folder else { setStatus("Choose the folder you tidied first.", error: true); return }
        guard let log = RunLog.latest(in: folder) else { setStatus("There's nothing to undo in \(folder.lastPathComponent)."); return }
        sortStatus = StatusLine(text: "Putting files back…")
        run({ _ in RunLog.undo(log) }, then: { [weak self] (r: RunLog.UndoResult) in
            guard let self else { return }
            self.sortState = .message(title: "Put back \(Fmt.plural(r.back, "file"))", body: Self.undoDetail(r))
            self.sortStatus = StatusLine(text: "Undo finished.")
        })
    }

    static func undoDetail(_ r: RunLog.UndoResult) -> String {
        var parts: [String] = []
        if r.renamed > 0 { parts.append("\(Fmt.plural(r.renamed, "file")) had their old spot taken, so they got \"(1)\" added to the name.") }
        if r.missing > 0 { parts.append("\(Fmt.plural(r.missing, "file")) had been moved or binned since, so they were skipped.") }
        if r.failed > 0 { parts.append("\(Fmt.plural(r.failed, "file")) couldn't be moved back.") }
        return parts.isEmpty ? "Everything is where it was before." : parts.joined(separator: " ")
    }

    /// "Sort Another": back to the start screen, ready for the next folder, no restart needed.
    func sortAnother() {
        guard !busy else { return }
        queue = []
        sortState = .empty
        folder = nil
        pathText = ""
        showAllDuplicates = false
        sortStatus = StatusLine(text: "Choose a folder above, or drop one on this window. Then press Preview.")
    }

    // MARK: Sort queue

    private func queueReadyText() -> String {
        outputFolder == nil
            ? "Choose an output folder. Each folder in the list gets its own subfolder there. Then press Start sorting."
            : "\(Fmt.plural(queue.filter { $0.status != .done }.count, "folder")) ready. Press Start sorting. You can add more folders first."
    }

    func addToQueue(_ urls: [URL]) {
        guard !busy else { return }
        var list = urls
        let fresh = !inQueue || queueFinished
        var existing: [QueueItem] = fresh ? [] : queue
        if fresh, case .preview = sortState, let folder { list.insert(folder, at: 0) }
        var messages: [String] = []
        for raw in list {
            let url = URL(fileURLWithPath: Safety.normalized(raw), isDirectory: true)
            guard isFolder(url) else { messages.append("Can't find a folder at \(Fmt.short(url))."); continue }
            if let reason = Safety.refusalReason(for: url) { messages.append(reason); continue }
            if existing.contains(where: { $0.source.path == url.path }) { messages.append("\(url.lastPathComponent) is already in the list."); continue }
            if let other = existing.first(where: { url.path.hasPrefix($0.source.path + "/") || $0.source.path.hasPrefix(url.path + "/") }) {
                messages.append("\(url.lastPathComponent) and \(other.source.lastPathComponent) are inside one another. Add just the outer one.")
                continue
            }
            if let out = outputFolder, url.path == out.path || url.path.hasPrefix(out.path + "/") || out.path.hasPrefix(url.path + "/") {
                messages.append("\(url.lastPathComponent) and the output folder are inside one another.")
                continue
            }
            existing.append(QueueItem(source: url))
        }
        guard !existing.isEmpty else { setStatus(messages.first ?? "Nothing to add.", error: true); return }
        queue = existing
        sortState = .queue
        if let first = messages.first { sortStatus = StatusLine(text: first, isError: true) } else { sortStatus = StatusLine(text: queueReadyText()) }
    }

    func removeFromQueue(_ id: UUID) {
        guard !busy else { return }
        queue.removeAll { $0.id == id }
        if queue.isEmpty {
            sortState = .empty
            sortStatus = StatusLine(text: "Choose a folder above, or drop one on this window. Then press Preview.")
        } else {
            sortStatus = StatusLine(text: queueReadyText())
        }
    }

    func chooseOutput() {
        guard !busy else { return }
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        panel.allowsMultipleSelection = false
        panel.prompt = "Choose"
        panel.message = "Choose the output folder. Each folder gets its own subfolder in it"
        if let outputFolder { panel.directoryURL = outputFolder }
        guard panel.runModal() == .OK, let picked = panel.urls.first else { return }
        let url = URL(fileURLWithPath: Safety.normalized(picked), isDirectory: true)
        if let reason = Safety.refusalReason(for: url) { setStatus(reason, error: true); return }
        if let clash = queue.first(where: { url.path == $0.source.path || url.path.hasPrefix($0.source.path + "/") || $0.source.path.hasPrefix(url.path + "/") }) {
            setStatus("The output folder can't be inside \(clash.source.lastPathComponent), or contain it. Choose a different folder.", error: true)
            return
        }
        outputFolder = url
        sortStatus = StatusLine(text: queueReadyText())
    }

    /// The heads-up before files cross to another drive. True if the person pressed Continue.
    private func confirmCopy(from: URL, to: URL) -> Bool {
        let alert = NSAlert()
        alert.messageText = "\(to.lastPathComponent) is on a different drive from \(from.lastPathComponent)"
        alert.informativeText = "A Mac can't move files between drives, so Tidy will copy each file there, check that the copy is identical, and only then remove the original. If a copy doesn't match, the original is kept and the copy is removed. Undo copies files back the same way. Big files can take a while."
        alert.addButton(withTitle: "Continue")
        alert.addButton(withTitle: "Cancel")
        return alert.runModal() == .alertFirstButtonReturn
    }

    private func setQueueText(_ id: UUID, _ text: String) {
        if let i = queue.firstIndex(where: { $0.id == id }) { queue[i].text = text }
    }

    func startQueue() {
        guard canStartQueue, let output = outputFolder else { return }
        guard isFolder(output) else { setStatus("Can't find the output folder \(output.lastPathComponent). If it's on a drive, plug it in, or choose another.", error: true); return }
        let todo = queue.filter { $0.status != .done }
        if let bad = todo.first(where: { !canRead($0.source) }) {
            setStatus("Tidy can't open \(bad.source.lastPathComponent). If it's on a drive, plug it in. " + accessHelp, error: true)
            return
        }
        let crossing = todo.first(where: { !Planner.sameDisk($0.source, output) })
        if let crossing, !confirmCopy(from: crossing.source, to: output) { return }
        var taken = Set<String>()
        for item in todo {
            guard let i = queue.firstIndex(where: { $0.id == item.id }) else { continue }
            queue[i].dest = Planner.freeFolderName(in: output, name: Planner.safeFolderName(item.source), taken: &taken)
            queue[i].status = .waiting
            queue[i].text = "Waiting"
            queue[i].outcome = nil
            queue[i].log = nil
        }
        let ids = todo.map(\.id)
        busy = true
        sortStatus = StatusLine(text: "Sorting…")
        let relay = ProgressRelay { [weak self] text in self?.setStatus(text) }
        self.relay = relay
        Task {
            for id in ids {
                guard let i = queue.firstIndex(where: { $0.id == id }), let dest = queue[i].dest else { continue }
                let source = queue[i].source
                queue[i].status = .working
                queue[i].text = "Looking at files…"
                relay.send("\(source.lastPathComponent): looking at files…")
                let outcome: MoveOutcome = await Task.detached(priority: .userInitiated) {
                    let plan = Planner.planSort(folder: source, deep: false, separateDuplicates: false)
                    let moves = Planner.retarget(plan, into: dest)
                    let total = moves.count
                    return Planner.perform(moves, root: source, allowCopy: true, progress: { done, _ in
                        relay.send("\(source.lastPathComponent): moving \(done) of \(total)")
                        if done == total || done % 5 == 0 {
                            Task { @MainActor in AppModel.shared.setQueueText(id, "Moving \(done) of \(total)") }
                        }
                    })
                }.value
                if let j = queue.firstIndex(where: { $0.id == id }) {
                    queue[j].outcome = outcome
                    queue[j].log = outcome.logs.first
                    let nothing = outcome.moved.isEmpty && outcome.failed.isEmpty
                    queue[j].text = nothing ? "Already tidy" : "Done, \(outcome.moved.count) moved" + (outcome.failed.isEmpty ? "" : ", \(outcome.failed.count) stayed put")
                    queue[j].status = .done
                }
                for m in outcome.moved { Thumbs.shared.alias(from: m.plan.from, to: m.now) }
            }
            self.relay = nil
            busy = false
            let moved = queue.filter { ids.contains($0.id) }.reduce(0) { $0 + ($1.outcome?.moved.count ?? 0) }
            sortStatus = StatusLine(text: "Done. \(moved) moved from \(Fmt.plural(ids.count, "folder")). "
                + (crossing != nil ? "Files on another drive were copied, checked, then removed from the original spot." : "Nothing was deleted."))
        }
    }

    func undoQueue() {
        guard !busy else { return }
        let items = queue.filter { $0.log.map { FileOps.exists($0) } ?? false }
        guard !items.isEmpty else { setStatus("There's nothing to undo here."); return }
        sortStatus = StatusLine(text: "Putting files back…")
        let jobs: [(log: URL, folders: [URL], dest: URL?)] = items.map { item in
            (item.log!, Array(Set((item.outcome?.moved ?? []).map { $0.now.deletingLastPathComponent() })), item.dest)
        }
        let ids = items.map(\.id)
        run({ _ -> RunLog.UndoResult in
            var total = RunLog.UndoResult()
            for job in jobs {
                let r = RunLog.undo(job.log)
                total.back += r.back; total.renamed += r.renamed; total.missing += r.missing; total.failed += r.failed
                for f in job.folders { FileOps.removeIfEmpty(f) } // only removes folders that are empty
                if let d = job.dest { FileOps.removeIfEmpty(d) }
            }
            return total
        }, then: { [weak self] (r: RunLog.UndoResult) in
            guard let self else { return }
            for i in self.queue.indices where ids.contains(self.queue[i].id) {
                self.queue[i].log = nil; self.queue[i].outcome = nil; self.queue[i].status = .waiting; self.queue[i].text = "Put back"
            }
            self.sortStatus = StatusLine(text: "Put back \(Fmt.plural(r.back, "file")). " + Self.undoDetail(r))
        })
    }

    /// The "Compare in Check Duplicates" button: opens Check Duplicates with only this folder
    /// in the list and each duplicate Sort Folder found shown beside its original.
    func compareSortDuplicates() {
        guard !busy else { return }
        let folder: URL
        var pairs: [(copy: URL, original: URL)] = []
        switch sortState {
        case .preview(let plan):
            folder = plan.folder
            for m in plan.moves { if let original = m.copyOf { pairs.append((m.from, original)) } }
        case .done(let f, let outcome):
            folder = f
            var now: [String: URL] = [:]
            for m in outcome.moved { now[m.plan.from.path] = m.now }
            for m in outcome.moved {
                if let original = m.plan.copyOf { pairs.append((m.now, now[original.path] ?? original)) }
            }
        default:
            return
        }
        compareFolders = [folder]
        saveCompareFolders()
        tab = .dupes
        compareState = .working
        compareStatus = StatusLine(text: "Looking at the duplicates…")
        run({ _ in Planner.compareFromSort(folder: folder, pairs: pairs) }, then: { [weak self] (plan: ComparePlan) in
            guard let self else { return }
            self.compareState = .results(plan)
            self.compareStatus = StatusLine(text: plan.sets.isEmpty
                ? "Those duplicates aren't there any more."
                : "Each duplicate is next to its original. Choose which copy to keep, then press Move extras to Duplicates.")
        })
    }

    // MARK: Check Duplicates

    func addCompareFolders(_ urls: [URL]) {
        guard !busy else { return }
        var messages: [String] = []
        for raw in urls {
            let url = URL(fileURLWithPath: Safety.normalized(raw), isDirectory: true)
            if let reason = Safety.refusalReason(for: url) { messages.append(reason); continue }
            if compareFolders.contains(where: { $0.path == url.path }) { messages.append("\(url.lastPathComponent) is already in the list."); continue }
            if let other = compareFolders.first(where: { url.path.hasPrefix($0.path + "/") || $0.path.hasPrefix(url.path + "/") }) {
                messages.append("\(url.lastPathComponent) and \(other.lastPathComponent) are inside one another. Tidy already looks inside subfolders, so add just the outer one.")
                continue
            }
            compareFolders.append(url)
        }
        saveCompareFolders()
        compareState = .empty
        if let first = messages.first {
            compareStatus = StatusLine(text: first, isError: true)
        } else {
            compareStatus = StatusLine(text: Self.readyText(compareFolders.count))
        }
    }

    static func readyText(_ n: Int) -> String {
        if n == 0 { return "Add one or more folders, then press Compare." }
        if n == 1 { return "Press Compare to find copies inside this folder and its subfolders, or add more folders." }
        return "\(n) folders ready. Press Compare."
    }

    func chooseDestination() {
        guard !busy else { return }
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        panel.allowsMultipleSelection = false
        panel.prompt = "Choose"
        panel.message = "Choose where Move extras puts the duplicate copies"
        if let compareDestination { panel.directoryURL = compareDestination }
        guard panel.runModal() == .OK, let url = panel.urls.first else { return }
        setDestination(url)
    }

    func setDestination(_ raw: URL?) {
        guard let raw else {
            compareDestination = nil
            defaults.removeObject(forKey: "compareDestination")
            compareStatus = StatusLine(text: "Duplicates will go into a Duplicates folder inside each folder.")
            return
        }
        let url = URL(fileURLWithPath: Safety.normalized(raw), isDirectory: true)
        if let reason = Safety.refusalReason(for: url) { compareStatus = StatusLine(text: reason, isError: true); return }
        compareDestination = url
        defaults.set(url.path, forKey: "compareDestination")
        compareStatus = StatusLine(text: "Duplicates will go into \(url.lastPathComponent).")
    }

    func removeCompareFolder(_ url: URL) {
        guard !busy else { return }
        compareFolders.removeAll { $0.path == url.path }
        saveCompareFolders()
        compareState = .empty
        compareStatus = StatusLine(text: "Folder removed from the list.")
    }

    private func saveCompareFolders() { defaults.set(compareFolders.map(\.path), forKey: "compareFolders") }

    func compare() {
        guard !busy else { return }
        guard !compareFolders.isEmpty else { compareStatus = StatusLine(text: "Add a folder to check first.", isError: true); return }
        if let missing = compareFolders.first(where: { !canRead($0) }) {
            compareStatus = StatusLine(text: "Tidy can't open \(missing.lastPathComponent). If it's on a drive, plug it in. " + accessHelp, isError: true)
            return
        }
        let folders = compareFolders
        compareState = .working
        compareStatus = StatusLine(text: "Looking inside folders…")
        run({ relay in
            Planner.planCompare(folders: folders, status: { relay.send($0) }, cancelled: { relay.isCancelled })
        }, then: { [weak self] (plan: ComparePlan) in
            guard let self else { return }
            self.compareState = .results(plan)
            var text = plan.sets.isEmpty ? "No duplicates found." : "Choose which copy to keep in each set, then press Move extras to Duplicates."
            if plan.unreadable > 0 { text += " \(Fmt.plural(plan.unreadable, "file")) couldn't be read and were left out." }
            self.compareStatus = StatusLine(text: text)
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
        let destination = compareDestination
        var crossDrive = false
        if let destination {
            guard FileManager.default.fileExists(atPath: destination.path) else {
                compareStatus = StatusLine(text: "Can't find the destination folder \(destination.lastPathComponent). If it's on a drive, plug it in, or choose another.", isError: true)
                return
            }
            if let other = plan.folders.first(where: { !Planner.sameDisk($0, destination) }) {
                if !confirmCopy(from: other, to: destination) { return }
                crossDrive = true
            }
        }
        let allowCopy = crossDrive
        let byRoot = Planner.compareMoves(plan, destination: destination)
        compareStatus = StatusLine(text: "Moving…")
        run({ relay -> MoveOutcome in
            var all = MoveOutcome()
            for (root, moves) in byRoot.sorted(by: { $0.key < $1.key }) {
                relay.send("Moving extras in \(plan.folders[root].lastPathComponent)…")
                let o = Planner.perform(moves, root: plan.folders[root], allowCopy: allowCopy)
                all.moved += o.moved; all.failed += o.failed; all.logs += o.logs
            }
            return all
        }, then: { [weak self] (outcome: MoveOutcome) in
            guard let self else { return }
            for m in outcome.moved { Thumbs.shared.alias(from: m.plan.from, to: m.now) }
            self.defaults.set(outcome.logs.map(\.path), forKey: "compareUndoLogs")
            if !outcome.moved.isEmpty { self.sortNeedsRefresh = true }
            self.compareState = .done(folders: plan.folders, moved: outcome.moved, failed: outcome.failed.count, destination: destination)
            var text = "Done. \(outcome.moved.count) moved."
            if !outcome.failed.isEmpty { text += " \(outcome.failed.count) couldn't be moved and stayed where they were." }
            self.compareStatus = StatusLine(text: text + (allowCopy ? " Files on another drive were copied, checked, then removed from the original spot." : " Nothing was deleted."))
        })
    }

    func undoCompare() {
        guard !busy else { return }
        let logs = (defaults.stringArray(forKey: "compareUndoLogs") ?? []).map { URL(fileURLWithPath: $0) }.filter { FileOps.exists($0) }
        guard !logs.isEmpty else { compareStatus = StatusLine(text: "There's nothing to undo from Check Duplicates."); return }
        compareStatus = StatusLine(text: "Putting files back…")
        run({ _ -> RunLog.UndoResult in
            var total = RunLog.UndoResult()
            for log in logs {
                let r = RunLog.undo(log)
                total.back += r.back; total.renamed += r.renamed; total.missing += r.missing; total.failed += r.failed
            }
            return total
        }, then: { [weak self] (r: RunLog.UndoResult) in
            guard let self else { return }
            self.defaults.removeObject(forKey: "compareUndoLogs")
            if r.back > 0 { self.sortNeedsRefresh = true }
            self.compareState = .message(title: "Put back \(Fmt.plural(r.back, "file"))", body: Self.undoDetail(r))
            self.compareStatus = StatusLine(text: "Undo finished.")
        })
    }

    // MARK: Finder

    func open(_ url: URL) { NSWorkspace.shared.open(url) }
    func reveal(_ url: URL) { NSWorkspace.shared.activateFileViewerSelecting([url]) }
    func openFolder(_ url: URL) { NSWorkspace.shared.open(url) }
}
