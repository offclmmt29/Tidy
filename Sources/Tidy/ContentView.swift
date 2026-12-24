import SwiftUI
import UniformTypeIdentifiers
import TidyCore

struct ContentView: View {
    @EnvironmentObject var model: AppModel
    @State private var dropTargeted = false

    var body: some View {
        VStack(spacing: 0) {
            TabsRow()
            PillsRow()
            NoticeBar()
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
                    .overlay(Text(model.tab == .sort ? "Drop folders to sort" : "Drop folders to check")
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

let rowHeight: CGFloat = 34

/// Row 1: the two tabs, and the Settings gear at the far right.
struct TabsRow: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        HStack(spacing: 6) {
            TabButton(title: "Sort Folder", symbol: "square.stack.3d.up.fill", selected: model.tab == .sort) { model.tab = .sort }
            TabButton(title: "Check Duplicates", symbol: "rectangle.on.rectangle", selected: model.tab == .dupes) { model.tab = .dupes }
            Spacer()
            Button { SettingsWindow.open() } label: {
                Image(systemName: "gearshape").font(.system(size: 17)).foregroundColor(Theme.mute)
                    .frame(width: rowHeight, height: rowHeight).contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .help("Settings")
        }
        .padding(.horizontal, 16).padding(.top, 8).padding(.bottom, 6)
        .background(Theme.bar.ignoresSafeArea(edges: .top))
    }
}

/// Row 2: the folder pills on one line, then "+" and the output / destination button with its short name above.
struct PillsRow: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        let sort = model.tab == .sort
        let folders = sort ? model.sortFolders : model.compareFolders
        let place = sort ? model.sortOutput : model.compareDestination
        HStack(alignment: .bottom, spacing: 12) {
            if folders.isEmpty {
                Text("No folders yet. Press + or drop folders here.")
                    .font(.system(size: 13)).foregroundColor(Theme.mute)
                    .frame(maxWidth: .infinity, minHeight: rowHeight, alignment: .leading)
            } else {
                Pills(folders: folders, enabled: !model.busy) { sort ? model.removeSortFolder($0) : model.removeCompareFolder($0) }
            }
            Button { model.choose() } label: {
                Image(systemName: "plus").font(.system(size: 14, weight: .semibold))
                    .frame(width: rowHeight, height: rowHeight)
                    .background(RoundedRectangle(cornerRadius: 7).fill(Theme.button))
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .disabled(model.busy).opacity(model.busy ? 0.5 : 1)
            .help(sort ? "Add folders to sort" : "Add folders to check")
            VStack(alignment: .trailing, spacing: 3) {
                HStack(spacing: 5) {
                    Text(place.map(shortPlace) ?? (sort ? "In each folder" : "Duplicates folder in each folder"))
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundColor(place == nil ? Theme.mute : Theme.ink).lineLimit(1)
                    if place != nil {
                        Button { if sort { model.setSortOutput(nil) } else { model.setDestination(nil) } } label: {
                            Image(systemName: "xmark").font(.system(size: 9, weight: .bold)).foregroundColor(Theme.mute)
                                .frame(width: 16, height: 16).contentShape(Rectangle())
                        }
                        .buttonStyle(.plain).disabled(model.busy)
                        .help(sort ? "Stop using this output folder" : "Stop using this destination")
                    }
                }
                .frame(height: 16)
                .help(place?.path ?? "")
                Button { if sort { model.chooseOutput() } else { model.chooseDestination() } } label: {
                    Text(sort ? "Output folder…" : "Choose destination…").font(.system(size: 13, weight: .medium))
                        .padding(.horizontal, 16).frame(height: rowHeight)
                        .background(RoundedRectangle(cornerRadius: 7).fill(Theme.button))
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .disabled(model.busy).opacity(model.busy ? 0.5 : 1)
            }
            .fixedSize()
        }
        .padding(.horizontal, 16).padding(.top, 2).padding(.bottom, 12)
        .background(Theme.bar)
    }

    /// "Sorted (Archive)": a short name for a folder, with the drive it's on when that isn't the Mac's own.
    private func shortPlace(_ url: URL) -> String {
        let parts = url.path.split(separator: "/")
        guard parts.count > 2, parts[0] == "Volumes" else { return url.lastPathComponent }
        return "\(url.lastPathComponent) (\(parts[1]))"
    }
}

/// The folder pills on one line. Pills that don't fit are listed behind a "+N more" button.
struct Pills: View {
    let folders: [URL]
    let enabled: Bool
    let remove: (URL) -> Void
    private static let gap: CGFloat = 8

    var body: some View {
        GeometryReader { geo in
            let fit = Pills.fit(folders, in: geo.size.width)
            HStack(spacing: Pills.gap) {
                ForEach(Array(folders.prefix(fit).enumerated()), id: \.element.path) { i, folder in
                    FolderChip(folder: folder, color: Theme.folderColor(i), enabled: enabled) { remove(folder) }
                }
                if fit < folders.count {
                    Menu {
                        ForEach(Array(folders.dropFirst(fit)), id: \.path) { folder in
                            Button("Remove \(folder.lastPathComponent)") { remove(folder) }
                        }
                    } label: {
                        Text("+\(folders.count - fit) more").font(.system(size: 13, weight: .semibold)).foregroundColor(Theme.ink)
                    }
                    .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize()
                    .padding(.horizontal, 14).frame(height: rowHeight)
                    .overlay(Capsule().stroke(Theme.mute.opacity(0.6), lineWidth: 1))
                    .disabled(!enabled)
                    .help(folders.dropFirst(fit).map(\.path).joined(separator: "\n"))
                }
            }
            .frame(height: rowHeight, alignment: .leading)
        }
        .frame(height: rowHeight)
    }

    static func width(_ folder: URL) -> CGFloat {
        let text = (folder.lastPathComponent as NSString).size(withAttributes: [.font: NSFont.systemFont(ofSize: 13, weight: .semibold)]).width
        return FolderChip.around + min(FolderChip.maxText, ceil(text) + 1)
    }

    /// How many pills fit, leaving room for "+N more" when some don't.
    static func fit(_ folders: [URL], in available: CGFloat) -> Int {
        let widths = folders.map { width($0) + gap }
        if widths.reduce(0, +) - gap <= available { return folders.count }
        var used: CGFloat = 100 // "+N more"
        var n = 0
        for w in widths { if used + w > available { break }; used += w; n += 1 }
        return n
    }
}

struct FolderChip: View {
    static let maxText: CGFloat = 220
    static let around: CGFloat = 12 + 9 + 7 + 7 + 20 + 6
    let folder: URL
    let color: Color
    let enabled: Bool
    let remove: () -> Void

    var body: some View {
        HStack(spacing: 7) {
            Circle().fill(color).frame(width: 9, height: 9)
            Text(folder.lastPathComponent).font(.system(size: 13, weight: .semibold)).foregroundColor(Theme.ink)
                .lineLimit(1).truncationMode(.middle)
            Button(action: remove) {
                Image(systemName: "xmark").font(.system(size: 10, weight: .bold)).foregroundColor(Theme.mute)
                    .frame(width: 20, height: 20).contentShape(Circle())
            }
            .buttonStyle(.plain).disabled(!enabled)
            .help("Remove \(folder.lastPathComponent) from the list")
        }
        .padding(.leading, 12).padding(.trailing, 6)
        .frame(width: Pills.width(folder), height: rowHeight)
        .overlay(Capsule().stroke(color.opacity(0.6), lineWidth: 1))
        .help(folder.path)
    }
}

/// A line under the header for something that needs attention. Hidden otherwise.
struct NoticeBar: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        if !model.busy && model.status.isError && !model.status.text.isEmpty {
            HStack(alignment: .firstTextBaseline, spacing: 10) {
                Image(systemName: "exclamationmark.triangle.fill").foregroundColor(Theme.warn)
                Text(model.status.text).font(.system(size: 13)).foregroundColor(Theme.ink).lineLimit(4)
                    .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 0)
            }
            .padding(.horizontal, 16).padding(.vertical, 8)
            .background(Theme.warn.opacity(0.14))
            .background(Theme.bar)
        }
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

/// The "Include Subfolder Contents" checkbox at the bottom left. Each tab has its own setting.
struct SubfolderCheck: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        let on = model.includeSubfolders
        Button { model.setIncludeSubfolders(!on) } label: {
            HStack(spacing: 9) {
                ZStack {
                    RoundedRectangle(cornerRadius: 5).fill(on ? Theme.blue : Color.clear)
                    RoundedRectangle(cornerRadius: 5).strokeBorder(on ? Theme.blue : Theme.mute, lineWidth: 1.5)
                    if on { Image(systemName: "checkmark").font(.system(size: 11, weight: .heavy)).foregroundColor(.white) }
                }
                .frame(width: 20, height: 20)
                Text("Include Subfolder Contents").font(.system(size: 13.5, weight: .medium)).foregroundColor(Theme.ink).lineLimit(1)
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .fixedSize()
        .disabled(model.busy).opacity(model.busy ? 0.5 : 1)
        .accessibilityAddTraits(on ? .isSelected : [])
        .help(model.tab == .sort
              ? "On: files inside every subfolder are sorted too, straight into the type folders. Off: only files directly in each folder."
              : "On: copies are looked for inside subfolders too. Off: only files directly in each folder.")
    }
}

struct BottomBar: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        HStack(spacing: 10) {
            SubfolderCheck()
            HStack(spacing: 12) {
                if model.busy {
                    if let progress = model.progress {
                        ProgressView(value: progress).progressViewStyle(.linear).tint(Theme.blue).frame(minWidth: 60, maxWidth: 200)
                    } else {
                        ProgressView().controlSize(.small)
                    }
                    Text(model.status.text).font(.system(size: 12.5)).foregroundColor(Theme.mute).lineLimit(1)
                }
            }
            .frame(maxWidth: .infinity)
            if model.isScanning { Button("Stop") { model.stop() } }
            if model.tab == .sort {
                Button("Undo last") { model.undoSort() }.disabled(model.busy)
                Button("Preview") { model.preview() }.disabled(model.busy || model.sortFolders.isEmpty)
                if model.sortIsDone {
                    Button("Sort Another") { model.sortAnother() }
                        .buttonStyle(.borderedProminent).tint(Theme.blue).disabled(model.busy)
                } else {
                    Button("Move files") { model.moveFiles() }
                        .buttonStyle(.borderedProminent).tint(Theme.blue).disabled(!model.canMove)
                }
            } else {
                Button("Undo last") { model.undoCompare() }.disabled(model.busy)
                Button("Compare") { model.compare() }.disabled(model.busy || model.compareFolders.isEmpty)
                Button("Move extras to Duplicates") { model.moveExtras() }
                    .buttonStyle(.borderedProminent).tint(Theme.blue).disabled(!model.canMoveExtras)
            }
        }
        .controlSize(.large)
        .padding(.horizontal, 16).padding(.vertical, 10)
        .background(Theme.bar)
    }
}
