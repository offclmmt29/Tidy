import SwiftUI
import UniformTypeIdentifiers
import TidyCore

struct ContentView: View {
    @EnvironmentObject var model: AppModel
    @State private var dropTargeted = false

    var body: some View {
        VStack(spacing: 0) {
            HeaderBar()
            TabsRow()
            Rectangle().fill(Theme.line).frame(height: 1)
            ScrollView {
                Group {
                    if model.tab == .sort { SortContent() } else { CompareContent() }
                }
                .padding(16)
                .frame(maxWidth: .infinity, alignment: .topLeading)
            }
            .background(Theme.bg)
            Rectangle().fill(Theme.line).frame(height: 1)
            BottomBar()
        }
        .background(Theme.bg)
        .foregroundColor(Theme.ink)
        .frame(minWidth: 820, minHeight: 560)
        .overlay {
            if dropTargeted {
                RoundedRectangle(cornerRadius: 14)
                    .stroke(Theme.blue, style: StrokeStyle(lineWidth: 3, dash: [10, 6]))
                    .background(RoundedRectangle(cornerRadius: 14).fill(Theme.blue.opacity(0.10)))
                    .overlay(Text(model.tab == .sort ? "Drop a folder (or several)" : "Drop folders to check")
                        .font(.system(size: 22, weight: .bold)))
                    .padding(10)
                    .allowsHitTesting(false)
            }
        }
        .onDrop(of: [UTType.fileURL], isTargeted: $dropTargeted) { providers in
            loadURLs(providers) { model.handleDrop($0) }
            return true
        }
    }

    private func loadURLs(_ providers: [NSItemProvider], done: @escaping ([URL]) -> Void) {
        let group = DispatchGroup()
        let lock = NSLock()
        var urls: [(Int, URL)] = []
        for (i, provider) in providers.enumerated() {
            group.enter()
            _ = provider.loadObject(ofClass: URL.self) { url, _ in
                if let url { lock.lock(); urls.append((i, url)); lock.unlock() }
                group.leave()
            }
        }
        group.notify(queue: .main) {
            done(urls.sorted { $0.0 < $1.0 }.map(\.1))
        }
    }
}

struct HeaderBar: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        HStack(spacing: 10) {
            Text("Tidy").font(.system(size: 16, weight: .bold))
            if model.tab == .sort {
                TextField("Choose a folder, or drop one here", text: $model.pathText)
                    .textFieldStyle(.plain)
                    .font(.system(size: 13.5))
                    .padding(.horizontal, 10).padding(.vertical, 7)
                    .background(RoundedRectangle(cornerRadius: 7).fill(Theme.bg))
                    .overlay(RoundedRectangle(cornerRadius: 7).stroke(Theme.line, lineWidth: 1))
                    .onSubmit { model.usePathText() }
                    .disabled(model.busy)
                Button("Choose…") { model.choose() }.disabled(model.busy)
            } else {
                if model.compareFolders.isEmpty {
                    Text("No folders yet. Drop folders here or press Add folder…")
                        .font(.system(size: 13)).foregroundColor(Theme.mute)
                    Spacer()
                } else {
                    FlowLayout(spacing: 8) {
                        ForEach(Array(model.compareFolders.enumerated()), id: \.element.path) { i, folder in
                            FolderChip(folder: folder, color: Theme.folderColor(i))
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                VStack(alignment: .trailing, spacing: 6) {
                    Button("Add folder…") { model.choose() }.disabled(model.busy)
                        .frame(minWidth: 170, alignment: .trailing)
                    Button("Choose destination…") { model.chooseDestination() }.disabled(model.busy)
                        .frame(minWidth: 170, alignment: .trailing)
                    DestinationLabel()
                }
            }
        }
        .controlSize(.large)
        .padding(.horizontal, 16).padding(.vertical, 10)
        .frame(minHeight: 56)
        .background(Theme.bar.ignoresSafeArea(edges: .top))
    }
}

struct FolderChip: View {
    let folder: URL
    let color: Color
    @EnvironmentObject var model: AppModel

    var body: some View {
        HStack(spacing: 7) {
            Circle().fill(color).frame(width: 9, height: 9)
            Text(folder.lastPathComponent).font(.system(size: 13, weight: .semibold))
            Text(Fmt.short(folder.deletingLastPathComponent())).font(.system(size: 12)).foregroundColor(Theme.mute).lineLimit(1)
            Button {
                model.removeCompareFolder(folder)
            } label: {
                Image(systemName: "xmark").font(.system(size: 10, weight: .bold)).foregroundColor(Theme.mute)
                    .frame(width: 20, height: 20).contentShape(Circle())
            }
            .buttonStyle(.plain)
            .help("Remove \(folder.lastPathComponent) from the list")
        }
        .padding(.leading, 12).padding(.trailing, 5).padding(.vertical, 4)
        .background(Capsule().fill(color.opacity(0.12)))
        .overlay(Capsule().stroke(color.opacity(0.5), lineWidth: 1))
        .help(folder.path)
    }
}

struct TabsRow: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        HStack(spacing: 6) {
            TabButton(title: "Sort Folder", symbol: "square.stack.3d.up.fill", selected: model.tab == .sort) { model.tab = .sort }
            TabButton(title: "Check Duplicates", symbol: "rectangle.on.rectangle", selected: model.tab == .dupes) { model.tab = .dupes }
            Spacer()
        }
        .padding(.horizontal, 16).padding(.vertical, 8)
        .background(Theme.bar)
    }
}

struct TabButton: View {
    let title: String
    let symbol: String
    let selected: Bool
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack(spacing: 8) {
                Image(systemName: symbol).foregroundColor(selected ? Theme.blue : Theme.mute)
                Text(title).font(.system(size: 13.5, weight: .medium)).foregroundColor(selected ? Theme.ink : Theme.mute)
            }
            .padding(.horizontal, 12).padding(.vertical, 7)
            .background(RoundedRectangle(cornerRadius: 8).fill(selected ? Color(hex: "#2f2f33") : Color.clear))
            .overlay(RoundedRectangle(cornerRadius: 8).stroke(selected ? Theme.line : Color.clear, lineWidth: 1))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }
}

struct BottomBar: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        HStack(spacing: 10) {
            if model.busy { ProgressView().controlSize(.small) }
            Text(model.status.text)
                .font(.system(size: 12.5))
                .foregroundColor(model.status.isError ? Theme.warn : Theme.mute)
                .lineLimit(3)
                .frame(maxWidth: .infinity, alignment: .leading)
            if model.tab == .sort {
                if model.isScanning {
                    Button("Stop") { model.stop() }
                }
                Button("Add folders…") { model.addFolders() }.disabled(model.busy)
                Button("Undo last") { model.undoSort() }.disabled(model.busy)
                if model.inQueue {
                    if model.queueFinished {
                        Button("Sort Another") { model.sortAnother() }
                            .buttonStyle(.borderedProminent).tint(Theme.blue).disabled(model.busy)
                    } else {
                        Button("Start sorting") { model.startQueue() }
                            .buttonStyle(.borderedProminent).tint(Theme.blue).disabled(!model.canStartQueue)
                    }
                } else {
                    Button("Preview") { model.preview() }.disabled(model.busy || model.folder == nil)
                    Button("Move files") { model.moveFiles() }
                        .buttonStyle(.borderedProminent)
                        .tint(Theme.blue)
                        .disabled(!model.canMove)
                }
            } else {
                if model.isScanning {
                    Button("Stop") { model.stop() }
                }
                Button("Undo last") { model.undoCompare() }.disabled(model.busy)
                Button("Compare") { model.compare() }.disabled(model.busy || model.compareFolders.isEmpty)
                Button("Move extras to Duplicates") { model.moveExtras() }
                    .buttonStyle(.borderedProminent)
                    .tint(Theme.blue)
                    .disabled(!model.canMoveExtras)
            }
        }
        .controlSize(.large)
        .padding(.horizontal, 16).padding(.vertical, 10)
        .background(Theme.bar)
    }
}

/// Shows where duplicates will go, with an × to go back to the usual Duplicates folders.
struct DestinationLabel: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        if let dest = model.compareDestination {
            HStack(spacing: 5) {
                Image(systemName: "arrow.right").font(.system(size: 10, weight: .bold)).foregroundColor(Theme.amber)
                Text(dest.lastPathComponent).font(.system(size: 12, weight: .semibold)).foregroundColor(Theme.amber).lineLimit(1)
                Button {
                    model.setDestination(nil)
                } label: {
                    Image(systemName: "xmark").font(.system(size: 9, weight: .bold)).foregroundColor(Theme.mute)
                        .frame(width: 16, height: 16).contentShape(Circle())
                }
                .buttonStyle(.plain)
                .help("Stop using this destination")
            }
            .help(dest.path)
        } else {
            Text("Destination: Duplicates folder in each").font(.system(size: 11.5)).foregroundColor(Theme.mute).lineLimit(1)
        }
    }
}
