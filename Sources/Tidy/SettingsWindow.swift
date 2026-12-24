import SwiftUI
import AppKit
import TidyCore

/// Settings: shows the version and updates Tidy from the GitHub releases. Nothing is checked or
/// installed until the buttons are clicked, and installing waits while Tidy is moving files.
@MainActor
final class SettingsModel: ObservableObject {
    static let shared = SettingsModel()

    enum Stage { case idle, checking, upToDate, available, downloading, installing, failed }
    /// Which list is open under the buttons: what an update brings, or what the installed version brought.
    enum Details { case none, update, installed }

    @Published private(set) var stage: Stage = .idle
    @Published private(set) var release: ReleaseInfo?
    @Published private(set) var message = ""
    @Published private(set) var progress = 0.0
    @Published private(set) var details: Details = .none
    @Published private(set) var entries: [ChangeEntry]? // nil: still loading
    @Published private(set) var detailsMessage = ""
    private(set) var installFinished = false
    private var cancelFlag = Flag()

    /// Tests: install into this copy instead, and don't close Tidy afterwards.
    var testTarget: URL?
    /// Tests: what the reopened Tidy is started with.
    var reopenArguments: [String] = []
    var downloads = FileManager.default.temporaryDirectory.appendingPathComponent("TidyUpdate", isDirectory: true)

    final class Flag: @unchecked Sendable {
        private let lock = NSLock()
        private var on = false
        func set() { lock.lock(); on = true; lock.unlock() }
        var isSet: Bool { lock.lock(); defer { lock.unlock() }; return on }
    }

    var actionLabel: String {
        switch stage {
        case .available: return "Install update"
        case .downloading, .installing: return "Installing…"
        case .failed: return "Try again"
        default: return "Check for updates"
        }
    }
    func actionEnabled(busy: Bool) -> Bool {
        switch stage {
        case .available: return !busy
        case .checking, .downloading, .installing: return false
        default: return true
        }
    }
    var detailsLabel: String? {
        switch stage {
        case .available: return details == .update ? "Hide details" : "See details"
        case .idle, .upToDate: return details == .installed ? "Hide what's new" : "What's new"
        default: return nil
        }
    }

    private func set(_ s: Stage, _ text: String = "") {
        stage = s
        message = text
        if ![.idle, .upToDate, .available].contains(s) { details = .none }
    }

    func action() async { if stage == .available { await install() } else { await check() } }

    func check() async {
        guard ![.checking, .downloading, .installing].contains(stage) else { return }
        details = .none; entries = nil
        set(.checking)
        let result = await Task.detached { Result { try Updater.checkOnline() } }.value
        switch result {
        case .success(let latest?):
            release = latest
            set(latest.version > Updater.current ? .available : .upToDate)
        case .success(nil):
            release = nil
            set(.upToDate, "No Mac release was found on GitHub yet.")
        case .failure(let e): set(.failed, e.localizedDescription)
        }
    }

    /// Downloads, checks and installs the release, then reopens Tidy. Only runs from the Install update button.
    func install() async {
        guard stage == .available, let release, !AppModel.shared.busy else { return }
        let target = testTarget ?? Bundle.main.bundleURL
        if let problem = Updater.placeProblem(target) { set(.failed, problem); return }
        let flag = Flag()
        cancelFlag = flag
        progress = 0
        set(.downloading)
        let folder = downloads
        let report: @Sendable (Double) -> Void = { p in Task { @MainActor in SettingsModel.shared.progress = p } }
        let result = await Task.detached { Result { try Updater.download(release, into: folder, progress: report, cancelled: { flag.isSet }) } }.value
        let app: URL
        switch result {
        case .success(let a): app = a
        case .failure(let e): if flag.isSet { set(.available) } else { set(.failed, e.localizedDescription) }; return
        }
        defer { try? FileManager.default.removeItem(at: app) }
        // Settings was closed just as the download finished: don't install behind the person's back.
        if flag.isSet { set(.available); return }
        // The person may have started a move while the download ran: don't cut it off.
        if AppModel.shared.busy {
            set(.available, "Tidy started working on your files while the update downloaded, so nothing was installed. Click Install update again when it's finished.")
            return
        }
        set(.installing)
        let swapped = await Task.detached { Result { try Updater.swap(app, into: target) } }.value
        if case .failure(let e) = swapped { set(.failed, e.localizedDescription); return }
        installFinished = true
        if testTarget != nil { set(.idle); return }
        do {
            try Updater.reopenAfterQuit(target, arguments: reopenArguments)
            try? FileManager.default.removeItem(at: app)
            NSApp.terminate(nil)
        } catch {
            set(.failed, "The update is installed, but Tidy couldn't reopen itself. Close Tidy and open it again.")
        }
    }

    /// "See details": what is new in this version and in every one skipped, read from GitHub when clicked.
    /// "What's new": what the installed version brought, read from inside Tidy, so it works offline.
    func toggleDetails() async {
        if details != .none { details = .none; return }
        detailsMessage = ""; entries = nil
        if stage == .available, let release {
            details = .update
            let result = await Task.detached { Result { try Updater.fetchNotes(release) } }.value
            switch result {
            case .success(let text):
                let found = Updater.changes(Updater.parseChangelog(text), after: Updater.current, upTo: release.version)
                if found.isEmpty { detailsMessage = "No list of changes was published for this version. You can read about it on the GitHub release page." }
                entries = found
            case .failure(let e):
                detailsMessage = "Couldn't load the list of changes. " + e.localizedDescription
                entries = []
            }
        } else if stage == .idle || stage == .upToDate {
            details = .installed
            let found = Updater.parseChangelog(Updater.embeddedNotes()).filter { $0.version == Updater.running }
            if found.isEmpty { detailsMessage = "No list of changes came with this version." }
            entries = found
        }
    }

    func windowClosed() { cancelFlag.set() }
}

struct SettingsView: View {
    @ObservedObject var settings = SettingsModel.shared
    @ObservedObject var model = AppModel.shared

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Settings").font(.system(size: 20, weight: .bold)).foregroundColor(Theme.ink)
            VStack(alignment: .leading, spacing: 10) {
                Text("Updates").font(.system(size: 15, weight: .semibold)).foregroundColor(Theme.ink)
                Text("You have Tidy \(Updater.current.description)").font(.system(size: 13.5)).foregroundColor(Theme.mute)
                state
                HStack(spacing: 8) {
                    let main = Button(settings.actionLabel) { Task { await settings.action() } }.disabled(!settings.actionEnabled(busy: model.busy))
                    if [.available, .downloading, .installing].contains(settings.stage) {
                        main.buttonStyle(.borderedProminent).tint(Theme.blue)
                    } else { main }
                    if let label = settings.detailsLabel { Button(label) { Task { await settings.toggleDetails() } } }
                }
                .controlSize(.large)
                if settings.details != .none { list }
            }
            .padding(16)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(RoundedRectangle(cornerRadius: 12).fill(Theme.card))
            .overlay(RoundedRectangle(cornerRadius: 12).stroke(Theme.line, lineWidth: 1))
            HStack {
                Spacer()
                Button("Close") { SettingsWindow.close() }.controlSize(.large).keyboardShortcut(.cancelAction).disabled(settings.stage == .installing)
            }
        }
        .padding(.horizontal, 24).padding(.vertical, 20)
        .frame(width: 480)
        .fixedSize(horizontal: false, vertical: true)
        .background(Theme.bg)
        .preferredColorScheme(.dark)
    }

    private func small(_ text: String, _ color: Color = Theme.mute) -> some View {
        Text(text).font(.system(size: 12.5)).foregroundColor(color).fixedSize(horizontal: false, vertical: true)
    }
    private func line(_ symbol: String, _ color: Color, _ text: String) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            Image(systemName: symbol).foregroundColor(color)
            Text(text).font(.system(size: 13.5)).foregroundColor(Theme.ink).fixedSize(horizontal: false, vertical: true)
        }
    }
    private func waiting(_ text: String) -> some View {
        HStack(spacing: 10) { ProgressView().controlSize(.small); Text(text).font(.system(size: 13.5)).foregroundColor(Theme.mute) }
    }

    @ViewBuilder private var state: some View {
        let version = settings.release?.version.description ?? ""
        switch settings.stage {
        case .idle: small("Updates are only checked when you click the button.")
        case .checking: waiting("Looking for a newer version…")
        case .upToDate: line("checkmark", Theme.greenText, settings.message.isEmpty ? "Tidy is up to date." : settings.message)
        case .available:
            Text("Tidy \(version) is available.").font(.system(size: 13.5, weight: .medium)).foregroundColor(Theme.ink)
            if !settings.message.isEmpty { small(settings.message) }
            if model.busy { small("Tidy is working on your files right now. You can install once it has finished.", Theme.warn) }
            else { small("Tidy will download it, check it, replace this version and reopen.") }
        case .downloading:
            Text("Downloading Tidy \(version)…").font(.system(size: 13.5)).foregroundColor(Theme.ink)
            ProgressView(value: settings.progress).progressViewStyle(.linear).tint(Theme.blue)
        case .installing: waiting("Installing. Tidy will reopen in a moment…")
        case .failed: line("exclamationmark.circle", Theme.warn, settings.message)
        }
    }

    /// The list of changes, one block per version.
    private var list: some View {
        VStack(alignment: .leading, spacing: 10) {
            Rectangle().fill(Theme.line).frame(height: 1)
            if let entries = settings.entries {
                ScrollView {
                    VStack(alignment: .leading, spacing: 6) {
                        ForEach(entries, id: \.version) { e in
                            Text("Tidy \(e.version.description)").font(.system(size: 13.5, weight: .semibold)).foregroundColor(Theme.ink)
                            ForEach(Array(e.lines.enumerated()), id: \.offset) { _, text in small("•  " + text, Theme.ink) }
                        }
                        if !settings.detailsMessage.isEmpty { small(settings.detailsMessage) }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.trailing, 12)
                }
                .frame(height: entries.isEmpty ? 40 : 280)
            } else { waiting("Loading the list of changes…") }
        }
    }
}

/// The one Settings window, opened by the gear or Tidy > Settings….
@MainActor
final class SettingsWindow: NSObject, NSWindowDelegate {
    static let shared = SettingsWindow()
    private(set) var window: NSWindow?

    static func open() {
        if let w = shared.window { w.makeKeyAndOrderFront(nil); return }
        let host = NSHostingController(rootView: SettingsView())
        host.sizingOptions = .preferredContentSize // the window grows and shrinks with what it shows
        let w = NSWindow(contentViewController: host)
        w.title = "Settings"
        w.styleMask = [.titled, .closable]
        w.appearance = NSAppearance(named: .darkAqua)
        w.backgroundColor = NSColor(Theme.bg)
        w.titlebarAppearsTransparent = true
        w.isReleasedWhenClosed = false
        w.delegate = shared
        w.center()
        w.makeKeyAndOrderFront(nil)
        shared.window = w
    }
    static func close() { shared.window?.performClose(nil) }

    func windowShouldClose(_ sender: NSWindow) -> Bool { SettingsModel.shared.stage != .installing }
    func windowWillClose(_ notification: Notification) { SettingsModel.shared.windowClosed(); window = nil }
}
