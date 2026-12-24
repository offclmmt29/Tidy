import SwiftUI
import TidyCore

struct SortContent: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        switch model.sortState {
        case .empty:
            EmptyMessage(title: "Add a folder to sort",
                         detail: "Press + or drop folders here, including folders on external drives. Add as many as you like: each one is sorted on its own, into Images, Documents and so on, inside that same folder. Pick an output folder if you'd rather each one went into its own subfolder somewhere else. Tidy shows you every move first. Nothing happens until you press Move files, nothing is ever deleted, and Undo puts it all back.")
        case .working:
            Working(text: model.sortStatus.text)
        case .preview(let jobs):
            if jobs.allSatisfy({ $0.moves.isEmpty }) {
                let place = jobs.count == 1 ? Fmt.short(jobs[0].source) : "these folders"
                EmptyMessage(title: "Already tidy", detail: model.includeSubSort
                             ? "No files to sort in \(place) or \(jobs.count == 1 ? "its" : "their") subfolders."
                             : "No loose files to sort and no duplicates found in \(place).")
            } else {
                SortPreview(jobs: jobs)
            }
        case .done(let jobs):
            SortDone(jobs: jobs)
        case .message(let title, let body):
            EmptyMessage(title: title, detail: body)
        }
    }
}

/// A folder's heading when several are shown together: colour dot, name, path, and a short status.
struct JobHeader: View {
    let job: SortJob
    let index: Int
    let detail: String

    var body: some View {
        let color = Theme.folderColor(index)
        VStack(alignment: .leading, spacing: 3) {
            HStack(spacing: 10) {
                Circle().fill(color).frame(width: 10, height: 10)
                Text(job.source.lastPathComponent).font(.system(size: 16, weight: .semibold)).foregroundColor(Theme.ink)
                Text(detail).font(.system(size: 12.5)).foregroundColor(Theme.mute)
            }
            Text(Fmt.short(job.source) + (job.root.path == job.source.path ? "" : "  →  " + Fmt.short(job.root)))
                .font(.system(size: 12)).foregroundColor(Theme.mute).lineLimit(1).truncationMode(.middle)
        }
        .padding(.bottom, 6)
        .frame(maxWidth: .infinity, alignment: .leading)
        .overlay(alignment: .bottom) { Rectangle().fill(color.opacity(0.6)).frame(height: 2) }
        .padding(.top, 8)
    }
}

struct SortPreview: View {
    let jobs: [SortJob]
    @EnvironmentObject var model: AppModel

    var body: some View {
        let all = jobs.flatMap(\.moves)
        let dupes = all.filter(\.isDuplicate).count
        let total = all.reduce(Int64(0)) { $0 + $1.file.size }
        let dates = all.map(\.file.modified).filter { $0 > Date.distantPast }
        let multi = jobs.count > 1

        VStack(alignment: .leading, spacing: 14) {
            HStack(alignment: .top) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(multi ? "\(jobs.count) folders" : jobs[0].source.lastPathComponent).font(.system(size: 26, weight: .bold)).foregroundColor(Theme.ink)
                    Text(multi ? "Each folder is sorted on its own. Nothing is mixed between folders." : Fmt.short(jobs[0].source))
                        .font(.system(size: 12.5)).foregroundColor(Theme.mute)
                }
                Spacer()
                HStack(alignment: .top, spacing: 22) {
                    Stat(value: "\(all.count)", label: "files")
                    Stat(value: Fmt.size(total), label: "in total")
                    if let oldest = dates.min(), let newest = dates.max() {
                        Stat(value: Fmt.date(oldest), label: "oldest")
                        Stat(value: Fmt.date(newest), label: "newest")
                    }
                    Stat(value: "\(dupes)", label: dupes == 1 ? "duplicate" : "duplicates")
                }
            }
            Text(model.sortOutput.map { "Each folder goes into its own subfolder of \(Fmt.short($0)). Nothing moves until you press Move files." }
                 ?? "Each folder is sorted inside itself. Nothing moves until you press Move files.")
                .font(.system(size: 12.5)).foregroundColor(Theme.mute)
            HStack {
                Text("This is a preview. Nothing has moved yet.").font(.system(size: 13)).foregroundColor(Theme.mute)
                Spacer()
                Picker("", selection: $model.viewMode) {
                    Text("Grid").tag(ViewMode.grid)
                    Text("List").tag(ViewMode.list)
                }
                .pickerStyle(.segmented).labelsHidden().frame(width: 130)
            }
            ForEach(Array(jobs.enumerated()), id: \.element.id) { i, job in
                if multi {
                    JobHeader(job: job, index: i, detail: "\(Fmt.plural(job.moves.count, "file")) · \(Fmt.size(job.moves.reduce(Int64(0)) { $0 + $1.file.size }))")
                }
                JobPreview(job: job)
            }
        }
    }
}

struct JobPreview: View {
    let job: SortJob
    @EnvironmentObject var model: AppModel

    var body: some View {
        let plan = job.plan, moves = job.moves
        let dupes = moves.filter(\.isDuplicate)
        let counts = Dictionary(grouping: moves, by: \.category).mapValues(\.count)
        if moves.isEmpty {
            Text(plan.includeSubfolders ? "Nothing to sort in this folder or its subfolders." : "Nothing to sort in this folder.")
                .font(.system(size: 13)).foregroundColor(Theme.mute)
        } else {
            if plan.oldFolders > 0 {
                Text("After the files are sorted, \(Fmt.plural(plan.oldFolders, "subfolder")) will move into a folder called Old folders. Undo puts them back.")
                    .font(.system(size: 13)).foregroundColor(Theme.mute)
            }
            if !dupes.isEmpty {
                DuplicatesNotice(names: dupes.map { d in
                    plan.includeSubfolders ? "\(d.file.relativePath)  ·  Copy of \(FileOps.relative(d.copyOf!, to: plan.folder))" : d.file.name
                }, job: job)
            }
            FlowLayout(spacing: 12) {
                ForEach(Categories.everything.filter { counts[$0.name] != nil }, id: \.name) { cat in
                    Drawer(count: counts[cat.name] ?? 0, label: cat.name, color: Color(hex: cat.colorHex))
                }
            }
            if model.viewMode == .grid {
                LazyVGrid(columns: cardColumns, alignment: .leading, spacing: 12) {
                    ForEach(moves) { move in
                        FileCard(url: move.from, title: move.file.relativePath, detail: info(move), note: note(move)) {
                            DestinationTag(category: move.category)
                        }
                    }
                }
            } else {
                LazyVStack(spacing: 0) {
                    ForEach(moves) { move in
                        ListRow(move: move, title: move.file.relativePath, detail: info(move), note: note(move))
                        Divider().background(Theme.line)
                    }
                }
                .background(RoundedRectangle(cornerRadius: 10).fill(Theme.card))
                .overlay(RoundedRectangle(cornerRadius: 10).stroke(Theme.line, lineWidth: 1))
            }
        }
    }

    func info(_ m: PlannedMove) -> String {
        m.file.modified > Date.distantPast ? "\(Fmt.size(m.file.size)) · \(Fmt.date(m.file.modified))" : Fmt.size(m.file.size)
    }
    func note(_ m: PlannedMove) -> String {
        var parts: [String] = []
        if let copy = m.copyOf { parts.append("Same as \(FileOps.relative(copy, to: job.plan.folder)).") }
        if m.to.lastPathComponent != m.from.lastPathComponent { parts.append("Will be named \(m.to.lastPathComponent) (name taken).") }
        return parts.joined(separator: " ")
    }
}

struct ListRow: View {
    let move: PlannedMove
    let title: String
    let detail: String
    let note: String
    @EnvironmentObject var model: AppModel

    var body: some View {
        HStack(spacing: 12) {
            FileTile(url: move.from, height: 40).frame(width: 52)
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(.system(size: 13, weight: .medium)).foregroundColor(Theme.ink).lineLimit(1)
                Text(note.isEmpty ? detail : detail + " · " + note)
                    .font(.system(size: 12)).foregroundColor(note.isEmpty ? Theme.mute : Theme.amber).lineLimit(1)
            }
            Spacer()
            Button("Show in Finder") { model.reveal(move.from) }.buttonStyle(.link).font(.system(size: 12))
            DestinationTag(category: move.category, arrow: false).frame(minWidth: 110, alignment: .trailing)
        }
        .padding(.horizontal, 12).padding(.vertical, 7)
        .contentShape(Rectangle())
        .onTapGesture(count: 2) { model.open(move.from) }
    }
}

struct SortDone: View {
    let jobs: [SortJob]
    @EnvironmentObject var model: AppModel

    var body: some View {
        let ran = Array(jobs.enumerated()).filter { $0.element.outcome != nil }
        let outcomes = ran.compactMap(\.element.outcome)
        let moved = outcomes.reduce(0) { $0 + $1.moved.count }
        let old = outcomes.reduce(0) { $0 + $1.oldFolders }
        let notes = outcomes.flatMap(\.oldFolderNotes)
        let multi = ran.count > 1

        VStack(alignment: .leading, spacing: 16) {
            OkBar(title: "Done. Moved \(Fmt.plural(moved, "file"))" + (multi ? " from \(ran.count) folders" : ""),
                  subtitle: (model.sortOutput == nil ? "Each folder was sorted inside itself. " : "Each folder went into its own subfolder of the output folder. ")
                      + (old > 0 ? "\(Fmt.plural(old, "old folder")) moved into Old folders. " : "") + "Nothing was deleted.") {
                Button(model.sortOutput != nil ? "Open output folder" : "Open in Finder") {
                    if let target = model.sortOutput ?? ran.first?.element.root { model.openFolder(target) }
                }
                Button("Undo") { model.undoSort() }.disabled(model.busy)
                Button("Sort Another") { model.sortAnother() }
                    .buttonStyle(.borderedProminent).tint(Theme.blue).disabled(model.busy)
            }
            if !notes.isEmpty { WarningBox(title: "Some folders stayed where they were", lines: Array(notes.prefix(20))) { EmptyView() } }
            let failed = outcomes.flatMap(\.failed)
            if outcomes.contains(where: \.hasPending) {
                let left = outcomes.reduce(0) { $0 + $1.pending.count }
                PendingBox(missing: outcomes.first(where: \.interrupted)?.missing, moved: moved, left: left, failed: failed) { model.continueSort() }
            } else if !failed.isEmpty {
                WarningBox(title: "Please check these", lines: Array(failed.prefix(20))) { EmptyView() }
            }
            ForEach(ran, id: \.element.id) { i, job in
                if let outcome = job.outcome { DoneJob(job: job, index: i, outcome: outcome, multi: multi) }
            }
        }
    }
}

struct DoneJob: View {
    let job: SortJob
    let index: Int
    let outcome: MoveOutcome
    let multi: Bool

    var body: some View {
        let moved = outcome.moved
        let nested = moved.contains { $0.plan.file.relativePath.contains("/") }
        let dupes = moved.filter { $0.plan.isDuplicate }
        let groups = Categories.everything.compactMap { cat -> DoneGroup? in
            let files = moved.filter { $0.plan.category == cat.name }
            return files.isEmpty ? nil : DoneGroup(category: cat, files: files)
        }
        if multi {
            JobHeader(job: job, index: index, detail: "\(Fmt.plural(moved.count, "file")) moved" + (outcome.hasPending ? ", \(outcome.pending.count) not moved" : ""))
        } else {
            VStack(alignment: .leading, spacing: 2) {
                Text("\(job.source.lastPathComponent), tidied").font(.system(size: 24, weight: .bold)).foregroundColor(Theme.ink)
                Text("\(Fmt.plural(groups.count, "folder")) inside, \(Fmt.short(job.root))").font(.system(size: 12.5)).foregroundColor(Theme.mute)
            }
        }
        if !dupes.isEmpty {
            DuplicatesNotice(names: dupes.map { d in
                nested ? "\(d.now.lastPathComponent)  ·  Copy of \(d.plan.copyOf!.lastPathComponent)" : d.now.lastPathComponent
            }, job: job)
        }
        ForEach(groups) { group in
            FolderSection(title: group.category.name,
                          detail: "\(group.files.count) new · \(Fmt.size(group.files.reduce(Int64(0)) { $0 + $1.plan.file.size }))",
                          color: Color(hex: group.category.colorHex),
                          folder: job.root.appendingPathComponent(group.category.name)) {
                LazyVGrid(columns: cardColumns, alignment: .leading, spacing: 12) {
                    ForEach(group.files) { m in
                        FileCard(url: m.now, title: m.now.lastPathComponent,
                                 detail: "\(Fmt.size(m.plan.file.size)) · \(Fmt.date(m.plan.file.modified))",
                                 note: m.plan.copyOf.map { "Copy of \($0.lastPathComponent)" }) { EmptyView() }
                    }
                }
            }
        }
    }
}

/// An amber box for something that needs attention: a title, lines of detail, and buttons.
struct WarningBox<Actions: View>: View {
    let title: String
    let lines: [String]
    @ViewBuilder var actions: Actions

    var body: some View {
        HStack(alignment: .top, spacing: 12) {
            Image(systemName: "exclamationmark.triangle.fill").font(.system(size: 17)).foregroundColor(Theme.amber)
            VStack(alignment: .leading, spacing: 3) {
                Text(title).font(.system(size: 14.5, weight: .semibold)).foregroundColor(Theme.ink)
                ForEach(Array(lines.enumerated()), id: \.offset) { _, line in
                    Text(line).font(.system(size: 12.5)).foregroundColor(Theme.mute).fixedSize(horizontal: false, vertical: true)
                }
            }
            Spacer(minLength: 8)
            actions
        }
        .padding(.horizontal, 14).padding(.vertical, 10)
        .background(RoundedRectangle(cornerRadius: 10).fill(Theme.amber.opacity(0.10)))
        .overlay(RoundedRectangle(cornerRadius: 10).stroke(Theme.amber.opacity(0.45), lineWidth: 1))
    }
}

/// What wasn't moved and why, with Continue (a drive went away) or Try again (files were skipped).
struct PendingBox: View {
    let missing: String?
    let moved: Int
    let left: Int
    let failed: [String]
    let again: () -> Void
    @EnvironmentObject var model: AppModel

    var body: some View {
        let text = missing.map {
            "Stopped because \($0) isn't connected. \(Fmt.plural(moved, "file")) moved, \(Fmt.plural(left, "file")) not moved. Files that weren't fully copied and checked are still in their original place. Connect \($0), then press Continue, or press Undo to put the moved files back."
        } ?? "\(Fmt.plural(left, "file")) skipped and left where they were. Fix the problem, then press Try again."
        WarningBox(title: missing != nil ? "Not everything was moved" : "Some files were skipped", lines: [text] + failed.prefix(20)) {
            Button(missing != nil ? "Continue" : "Try again", action: again)
                .buttonStyle(.borderedProminent).tint(Theme.blue).disabled(model.busy)
        }
    }
}

struct DoneGroup: Identifiable {
    let category: FileCategory
    let files: [DoneMove]
    var id: String { category.name }
}

/// An orange bar that says how many duplicates Tidy found in the folder.
struct DuplicatesNotice: View {
    let names: [String]
    let job: SortJob
    @EnvironmentObject var model: AppModel

    var body: some View {
        HStack(alignment: .top, spacing: 12) {
            Image(systemName: "doc.on.doc.fill").font(.system(size: 17)).foregroundColor(Theme.amber)
            VStack(alignment: .leading, spacing: 1) {
                Text("\(Fmt.plural(names.count, "duplicate")) found in this folder")
                    .font(.system(size: 14.5, weight: .semibold)).foregroundColor(Theme.ink)
                let shown = model.showAllDuplicates ? names : Array(names.prefix(3))
                ForEach(Array(shown.enumerated()), id: \.offset) { _, name in
                    Text(name).font(.system(size: 12.5)).foregroundColor(Theme.mute).textSelection(.enabled)
                }
                if names.count > 3 {
                    Button {
                        model.showAllDuplicates.toggle()
                    } label: {
                        HStack(spacing: 4) {
                            Image(systemName: model.showAllDuplicates ? "chevron.up" : "chevron.down")
                                .font(.system(size: 10, weight: .bold))
                            Text(model.showAllDuplicates ? "Show less" : "Show more (\(names.count - 3))")
                        }
                        .font(.system(size: 12.5, weight: .semibold))
                        .foregroundColor(Theme.amber)
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .padding(.top, 3)
                }
            }
            Spacer(minLength: 8)
            Button("Compare in Check Duplicates") { model.compareSortDuplicates(job) }
                .disabled(model.busy)
        }
        .padding(.horizontal, 14).padding(.vertical, 10)
        .background(RoundedRectangle(cornerRadius: 10).fill(Theme.amber.opacity(0.10)))
        .overlay(RoundedRectangle(cornerRadius: 10).stroke(Theme.amber.opacity(0.45), lineWidth: 1))
    }
}
