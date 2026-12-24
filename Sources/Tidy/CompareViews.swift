import SwiftUI
import TidyCore

struct CompareContent: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        switch model.compareState {
        case .empty:
            EmptyMessage(title: "Drop one or more folders here",
                         detail: "Press + or drop folders here. Add one to find copies inside it, or several to also find copies shared between them. Include Subfolder Contents (bottom left) decides whether subfolders are searched. Tidy finds files that are exactly the same, even with different names. You choose which copy to keep. Pick a destination on any drive, or the extras go into a Duplicates folder. Nothing is deleted.")
        case .working:
            Working(text: model.compareStatus.text)
        case .results(let plan):
            CompareResults(plan: plan)
        case .done(let run):
            CompareDone(run: run)
        case .message(let title, let body):
            EmptyMessage(title: title, detail: body)
        }
    }
}

struct CompareResults: View {
    let plan: ComparePlan
    @EnvironmentObject var model: AppModel

    func name(_ i: Int) -> String { plan.folders[i].lastPathComponent }

    var body: some View {
        let sets = plan.sets
        let shared = sets.filter { Set($0.copies.map(\.root)).count > 1 }.count
        let extra = sets.reduce(0) { $0 + $1.copies.count - 1 }
        let free = sets.reduce(Int64(0)) { $0 + $1.copies[0].size * Int64($1.copies.count - 1) }

        VStack(alignment: .leading, spacing: 14) {
            HStack(alignment: .top) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(sets.isEmpty ? "No duplicates" : Fmt.plural(sets.count, "set") + " of duplicates")
                        .font(.system(size: 26, weight: .bold)).foregroundColor(Theme.ink)
                    Text("\(Fmt.plural(plan.scanned, "file")) checked in \(Fmt.plural(plan.folders.count, "folder"))")
                        .font(.system(size: 12.5)).foregroundColor(Theme.mute)
                }
                Spacer()
                HStack(alignment: .top, spacing: 22) {
                    if plan.folders.count > 1 { Stat(value: "\(shared)", label: "in 2+ folders") }
                    Stat(value: "\(sets.count - shared)", label: "within one folder")
                    Stat(value: "\(extra)", label: "extra copies")
                    Stat(value: Fmt.size(free), label: "could be freed")
                }
            }
            FlowLayout(spacing: 12) {
                ForEach(Array(plan.folders.enumerated()), id: \.offset) { i, _ in
                    Drawer(count: plan.filesPerFolder[i], label: "files in \(name(i))", color: Theme.folderColor(i))
                }
            }
            if sets.isEmpty {
                EmptyMessage(title: "Every file is one of a kind", detail: plan.folders.count == 1 ? "No file appears twice in this folder or its subfolders." : "None of these folders share a file, and none has a file twice.")
            } else {
                Text(model.compareDestination.map { "Click a copy to keep it. The other copies move into \($0.lastPathComponent). Nothing is deleted." }
                     ?? "Click a copy to keep it. The other copies move into a Duplicates folder inside the folder they're in. Nothing is deleted.")
                    .font(.system(size: 13)).foregroundColor(Theme.mute)
                LazyVStack(alignment: .leading, spacing: 14) {
                    ForEach(sets) { set in
                        SetBox(set: set, plan: plan)
                    }
                }
            }
        }
    }
}

struct SetBox: View {
    let set: DupeSet
    let plan: ComparePlan
    @EnvironmentObject var model: AppModel

    var body: some View {
        let first = set.copies[0]
        let roots = Array(Set(set.copies.map(\.root))).sorted()
        let names = roots.map { plan.folders[$0].lastPathComponent }
        VStack(alignment: .leading, spacing: 10) {
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Text(first.name + (set.copies.count > 2 ? " and \(set.copies.count - 1) copies" : ""))
                    .font(.system(size: 14, weight: .semibold)).foregroundColor(Theme.ink)
                Text("\(Fmt.size(first.size)) each · " + (roots.count > 1 ? "in " + names.joined(separator: " and ") : (set.copies.count == 2 ? "twice in \(names[0])" : "all in \(names[0])")))
                    .font(.system(size: 12.5)).foregroundColor(Theme.mute)
            }
            LazyVGrid(columns: [GridItem(.adaptive(minimum: 160, maximum: 200), spacing: 12, alignment: .top)], alignment: .leading, spacing: 12) {
                ForEach(Array(set.copies.enumerated()), id: \.element.id) { i, copy in
                    CopyCard(copy: copy, folderName: plan.folders[copy.root].lastPathComponent, keep: i == set.keep) {
                        model.keep(set: set.id, copy: i)
                    }
                }
            }
        }
        .padding(12)
        .background(RoundedRectangle(cornerRadius: 10).fill(Theme.bg))
        .overlay(RoundedRectangle(cornerRadius: 10).stroke(Theme.line, lineWidth: 1))
    }
}

struct CopyCard: View {
    let copy: FileItem
    let folderName: String
    let keep: Bool
    let choose: () -> Void
    @EnvironmentObject var model: AppModel

    var body: some View {
        let sub = (copy.relativePath as NSString).deletingLastPathComponent
        VStack(alignment: .leading, spacing: 3) {
            FileTile(url: copy.url).padding(.bottom, 3)
            Text(copy.name).font(.system(size: 13, weight: .medium)).foregroundColor(Theme.ink).lineLimit(2)
            HStack(spacing: 6) {
                Circle().fill(Theme.folderColor(copy.root)).frame(width: 8, height: 8)
                Text(folderName + (sub.isEmpty ? "" : " / " + sub.replacingOccurrences(of: "/", with: " / "))).lineLimit(1)
            }
            .font(.system(size: 12)).foregroundColor(Theme.mute)
            Text(Fmt.date(copy.modified)).font(.system(size: 12)).foregroundColor(Theme.mute)
            if keep {
                Pill(text: "Keep here", fg: Theme.greenText, bg: Color(hex: "#123d26")).padding(.top, 2)
            } else {
                Pill(text: "Move to \(model.compareDestination?.lastPathComponent ?? "Duplicates")", fg: Theme.amber, bg: Color(hex: "#3a2a10")).padding(.top, 2)
            }
        }
        .padding(8)
        .frame(maxWidth: .infinity, alignment: .topLeading)
        .background(RoundedRectangle(cornerRadius: 10).fill(Theme.card))
        .overlay(RoundedRectangle(cornerRadius: 10).stroke(keep ? Theme.green : Theme.line, lineWidth: keep ? 2 : 1))
        .contentShape(Rectangle())
        .gesture(TapGesture(count: 2).onEnded { model.open(copy.url) }.exclusively(before: TapGesture().onEnded { choose() }))
        .help("Click to keep this copy. Double-click to open it.")
        .contextMenu {
            Button("Keep this copy") { choose() }
            Button("Open") { model.open(copy.url) }
            Button("Show in Finder") { model.reveal(copy.url) }
        }
    }
}

struct CompareDone: View {
    let run: CompareRun
    @EnvironmentObject var model: AppModel
    private var folders: [URL] { run.plan.folders }

    var body: some View {
        let moved = run.moved, destination = run.destination
        VStack(alignment: .leading, spacing: 16) {
            OkBar(title: "Done. Moved \(moved.count) extra \(moved.count == 1 ? "copy" : "copies") to \(destination?.lastPathComponent ?? "Duplicates")",
                  subtitle: (run.pendingCount > 0 ? "\(run.pendingCount) couldn't be moved and stayed put. " : "") + "Nothing was deleted. One copy of every file stayed where it was.") {
                Button("Undo") { model.undoCompare() }.disabled(model.busy)
            }
            if run.pendingCount > 0 {
                PendingBox(missing: run.interrupted ? run.missing : nil, moved: moved.count, left: run.pendingCount, failed: run.failed) { model.continueExtras() }
            }
            if let destination, !moved.isEmpty {
                FolderSection(title: destination.lastPathComponent,
                              detail: "\(Fmt.plural(moved.count, "file")) · \(Fmt.size(moved.reduce(Int64(0)) { $0 + $1.plan.file.size })) · \(Fmt.short(destination))",
                              color: Theme.amber,
                              folder: destination) {
                    LazyVGrid(columns: cardColumns, alignment: .leading, spacing: 12) {
                        ForEach(moved) { m in
                            FileCard(url: m.now, title: m.now.lastPathComponent, detail: Fmt.size(m.plan.file.size),
                                     note: m.plan.copyOf.map { "Kept copy: \(keptLabel($0))" }) { EmptyView() }
                        }
                    }
                }
            }
            ForEach(Array(folders.enumerated()), id: \.offset) { i, folder in
                let here = destination == nil ? moved.filter { $0.plan.file.root == i } : []
                if !here.isEmpty {
                    FolderSection(title: "\(folder.lastPathComponent) / Duplicates",
                                  detail: "\(Fmt.plural(here.count, "file")) · \(Fmt.size(here.reduce(Int64(0)) { $0 + $1.plan.file.size }))",
                                  color: Theme.folderColor(i),
                                  folder: folder.appendingPathComponent(Planner.duplicatesFolder)) {
                        LazyVGrid(columns: cardColumns, alignment: .leading, spacing: 12) {
                            ForEach(here) { m in
                                FileCard(url: m.now, title: m.now.lastPathComponent, detail: Fmt.size(m.plan.file.size),
                                         note: m.plan.copyOf.map { "Kept copy: \(keptLabel($0))" }) { EmptyView() }
                            }
                        }
                    }
                }
            }
        }
    }

    func keptLabel(_ url: URL) -> String {
        let p = url.standardizedFileURL.path
        for f in folders where p.hasPrefix(f.path + "/") {
            return f.lastPathComponent + " / " + String(p.dropFirst(f.path.count + 1))
        }
        return url.lastPathComponent
    }
}
