import SwiftUI
import TidyCore

struct SortContent: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        switch model.sortState {
        case .empty:
            EmptyMessage(title: "Drop a folder here, or press Choose…",
                         detail: "Drag any folder from Finder onto this window, including folders on external drives. Pick or drop several to sort them one after another, each into its own subfolder of an output folder. Tidy shows you every move first. Nothing happens until you press Move files, nothing is ever deleted, and Undo puts it all back.")
        case .working:
            Working(text: model.sortStatus.text)
        case .preview(let plan):
            if plan.moves.isEmpty {
                EmptyMessage(title: "Already tidy", detail: "No loose files to sort and no duplicates found in \(Fmt.short(plan.folder)).")
            } else {
                SortPreview(plan: plan)
            }
        case .done(let folder, let outcome):
            SortDone(folder: folder, outcome: outcome)
        case .message(let title, let body):
            EmptyMessage(title: title, detail: body)
        case .queue:
            SortQueueView()
        }
    }
}

struct SortQueueView: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            if model.queueFinished && !model.busy {
                let moved = model.queue.reduce(0) { $0 + ($1.outcome?.moved.count ?? 0) }
                OkBar(title: "Done. Moved \(Fmt.plural(moved, "file"))",
                      subtitle: "Each folder went into its own subfolder of the output folder. Nothing was deleted.") {
                    Button("Open output folder") { if let o = model.outputFolder { model.openFolder(o) } }
                    Button("Undo") { model.undoQueue() }.disabled(model.busy)
                    Button("Sort Another") { model.sortAnother() }
                        .buttonStyle(.borderedProminent).tint(Theme.blue).disabled(model.busy)
                }
            }
            VStack(alignment: .leading, spacing: 2) {
                Text("Sort several folders").font(.system(size: 26, weight: .bold)).foregroundColor(Theme.ink)
                Text("Each folder is sorted by type into its own subfolder of the output folder, named after it. Nothing is deleted.")
                    .font(.system(size: 12.5)).foregroundColor(Theme.mute)
            }
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("Output folder").font(.system(size: 12)).foregroundColor(Theme.mute)
                    Text(model.outputFolder.map { Fmt.short($0) } ?? "Not chosen yet. Press Choose output folder…")
                        .font(.system(size: 14, weight: .semibold))
                        .foregroundColor(model.outputFolder == nil ? Theme.amber : Theme.ink)
                }
                Spacer()
                Button(model.outputFolder == nil ? "Choose output folder…" : "Change…") { model.chooseOutput() }.disabled(model.busy)
            }
            .padding(.horizontal, 14).padding(.vertical, 10)
            .background(RoundedRectangle(cornerRadius: 10).fill(Theme.card))
            .overlay(RoundedRectangle(cornerRadius: 10).stroke(model.outputFolder == nil ? Theme.amber.opacity(0.6) : Theme.line, lineWidth: 1))
            ForEach(Array(model.queue.enumerated()), id: \.element.id) { i, item in
                QueueRow(item: item, color: Theme.folderColor(i))
            }
        }
    }
}

struct QueueRow: View {
    let item: QueueItem
    let color: Color
    @EnvironmentObject var model: AppModel

    var body: some View {
        HStack(spacing: 12) {
            Circle().fill(color).frame(width: 10, height: 10)
            VStack(alignment: .leading, spacing: 2) {
                Text(item.source.lastPathComponent).font(.system(size: 14, weight: .semibold)).foregroundColor(Theme.ink)
                Text(Fmt.short(item.source)).font(.system(size: 12)).foregroundColor(Theme.mute).lineLimit(1)
                if let dest = item.dest {
                    Text("→ " + Fmt.short(dest)).font(.system(size: 12)).foregroundColor(Theme.mute).lineLimit(1)
                }
            }
            Spacer()
            Text(item.text).font(.system(size: 12.5, weight: .medium)).foregroundColor(statusColor).lineLimit(2)
            if !model.busy && item.status != .done {
                Button { model.removeFromQueue(item.id) } label: {
                    Image(systemName: "xmark").font(.system(size: 10, weight: .bold)).foregroundColor(Theme.mute)
                        .frame(width: 24, height: 24).contentShape(Circle())
                }
                .buttonStyle(.plain)
                .help("Remove \(item.source.lastPathComponent) from the list")
            }
        }
        .padding(.leading, 14).padding(.trailing, 12).padding(.vertical, 10)
        .background(RoundedRectangle(cornerRadius: 10).fill(Theme.card))
        .overlay(RoundedRectangle(cornerRadius: 10).stroke(Theme.line, lineWidth: 1))
        .help(item.source.path)
    }

    private var statusColor: Color {
        switch item.status {
        case .done: return Theme.greenText
        case .failed: return Theme.warn
        case .working: return Theme.blue
        case .waiting: return Theme.mute
        }
    }
}

struct SortPreview: View {
    let plan: SortPlan
    @EnvironmentObject var model: AppModel

    var body: some View {
        let moves = plan.moves
        let dupes = moves.filter(\.isDuplicate)
        let dupeBytes = dupes.reduce(Int64(0)) { $0 + $1.file.size }
        let total = moves.reduce(Int64(0)) { $0 + $1.file.size }
        let dates = moves.map(\.file.modified).filter { $0 > Date.distantPast }
        let counts = Dictionary(grouping: moves, by: \.category).mapValues(\.count)

        VStack(alignment: .leading, spacing: 14) {
            HStack(alignment: .top) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(plan.folder.lastPathComponent).font(.system(size: 26, weight: .bold)).foregroundColor(Theme.ink)
                    Text(Fmt.short(plan.folder)).font(.system(size: 12.5)).foregroundColor(Theme.mute)
                }
                Spacer()
                HStack(alignment: .top, spacing: 22) {
                    Stat(value: "\(moves.count)", label: "files")
                    Stat(value: Fmt.size(total), label: "in total")
                    if let oldest = dates.min(), let newest = dates.max() {
                        Stat(value: Fmt.date(oldest), label: "oldest")
                        Stat(value: Fmt.date(newest), label: "newest")
                    }
                    Stat(value: "\(dupes.count)", label: dupes.count == 1 ? "duplicate" : "duplicates")
                }
            }

            if !dupes.isEmpty {
                DuplicatesNotice(names: dupes.map(\.file.name))
            }

            FlowLayout(spacing: 12) {
                ForEach(Categories.everything.filter { counts[$0.name] != nil }, id: \.name) { cat in
                    Drawer(count: counts[cat.name] ?? 0, label: cat.name, color: Color(hex: cat.colorHex))
                }
            }

            HStack {
                Text("This is a preview. Nothing has moved yet.")
                    .font(.system(size: 13)).foregroundColor(Theme.mute)
                Spacer()
                Picker("", selection: $model.viewMode) {
                    Text("Grid").tag(ViewMode.grid)
                    Text("List").tag(ViewMode.list)
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .frame(width: 130)
            }

            if model.viewMode == .grid {
                LazyVGrid(columns: cardColumns, alignment: .leading, spacing: 12) {
                    ForEach(moves) { move in
                        FileCard(url: move.from, title: relative(move), detail: info(move), note: note(move)) {
                            DestinationTag(category: move.category)
                        }
                    }
                }
            } else {
                LazyVStack(spacing: 0) {
                    ForEach(moves) { move in
                        ListRow(move: move, title: relative(move), detail: info(move), note: note(move))
                        Divider().background(Theme.line)
                    }
                }
                .background(RoundedRectangle(cornerRadius: 10).fill(Theme.card))
                .overlay(RoundedRectangle(cornerRadius: 10).stroke(Theme.line, lineWidth: 1))
            }
        }
    }

    func relative(_ m: PlannedMove) -> String { m.file.relativePath }
    func info(_ m: PlannedMove) -> String {
        m.file.modified > Date.distantPast ? "\(Fmt.size(m.file.size)) · \(Fmt.date(m.file.modified))" : Fmt.size(m.file.size)
    }
    func note(_ m: PlannedMove) -> String {
        var parts: [String] = []
        if let copy = m.copyOf {
            let base = plan.folder.standardizedFileURL.path + "/"
            let p = copy.standardizedFileURL.path
            parts.append("Same as \(p.hasPrefix(base) ? String(p.dropFirst(base.count)) : copy.lastPathComponent).")
        }
        if m.to.lastPathComponent != m.from.lastPathComponent {
            parts.append("Will be named \(m.to.lastPathComponent) (name taken).")
        }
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
    let folder: URL
    let outcome: MoveOutcome
    @EnvironmentObject var model: AppModel

    var body: some View {
        let moved = outcome.moved
        let groups = Categories.everything.compactMap { cat -> DoneGroup? in
            let files = moved.filter { $0.plan.category == cat.name }
            return files.isEmpty ? nil : DoneGroup(category: cat, files: files)
        }
        VStack(alignment: .leading, spacing: 16) {
            OkBar(title: "Done. Moved \(Fmt.plural(moved.count, "file"))",
                  subtitle: (outcome.failed.isEmpty ? "" : "\(outcome.failed.count) couldn't be moved and stayed put. ") + "Nothing was deleted.") {
                Button("Open in Finder") { model.openFolder(folder) }
                Button("Undo") { model.undoSort() }
                Button("Sort Another") { model.sortAnother() }
                    .buttonStyle(.borderedProminent).tint(Theme.blue).disabled(model.busy)
            }
            let dupes = moved.filter { $0.plan.isDuplicate }
            if !dupes.isEmpty {
                DuplicatesNotice(names: dupes.map(\.now.lastPathComponent))
            }
            VStack(alignment: .leading, spacing: 2) {
                Text("\(folder.lastPathComponent), tidied").font(.system(size: 24, weight: .bold)).foregroundColor(Theme.ink)
                Text("\(Fmt.plural(groups.count, "folder")) inside, \(Fmt.short(folder))").font(.system(size: 12.5)).foregroundColor(Theme.mute)
            }
            if !outcome.failed.isEmpty {
                VStack(alignment: .leading, spacing: 2) {
                    ForEach(outcome.failed.prefix(20), id: \.self) { Text($0) }
                }
                .font(.system(size: 12)).foregroundColor(Theme.warn)
            }
            ForEach(groups) { group in
                let cat = group.category
                let files = group.files
                FolderSection(title: cat.name,
                              detail: "\(files.count) new · \(Fmt.size(files.reduce(Int64(0)) { $0 + $1.plan.file.size }))",
                              color: Color(hex: cat.colorHex),
                              folder: folder.appendingPathComponent(cat.name)) {
                    LazyVGrid(columns: cardColumns, alignment: .leading, spacing: 12) {
                        ForEach(files) { m in
                            FileCard(url: m.now, title: m.now.lastPathComponent,
                                     detail: "\(Fmt.size(m.plan.file.size)) · \(Fmt.date(m.plan.file.modified))",
                                     note: m.plan.copyOf.map { "Copy of \($0.lastPathComponent)" }) { EmptyView() }
                        }
                    }
                }
            }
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
            Button("Compare in Check Duplicates") { model.compareSortDuplicates() }
                .disabled(model.busy)
        }
        .padding(.horizontal, 14).padding(.vertical, 10)
        .background(RoundedRectangle(cornerRadius: 10).fill(Theme.amber.opacity(0.10)))
        .overlay(RoundedRectangle(cornerRadius: 10).stroke(Theme.amber.opacity(0.45), lineWidth: 1))
    }
}
