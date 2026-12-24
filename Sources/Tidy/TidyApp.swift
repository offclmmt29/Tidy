import SwiftUI
import AppKit
import TidyCore

@main
struct TidyApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) var delegate
    @StateObject private var model = AppModel.shared

    var body: some Scene {
        Window("Tidy", id: "main") {
            ContentView()
                .environmentObject(model)
                .preferredColorScheme(.dark)
        }
        .windowStyle(.hiddenTitleBar)
        .defaultSize(width: 1000, height: 780)
        .commands {
            CommandGroup(replacing: .appSettings) {
                Button("Settings…") { SettingsWindow.open() }.keyboardShortcut(",")
            }
            CommandGroup(replacing: .newItem) {
                Button("Add Folders…") { model.choose() }.keyboardShortcut("o")
            }
            CommandGroup(after: .newItem) {
                Button("Sort Folder") { model.tab = .sort }.keyboardShortcut("1")
                Button("Check Duplicates") { model.tab = .dupes }.keyboardShortcut("2")
            }
        }
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.appearance = NSAppearance(named: .darkAqua)
        _ = Updater.running // remember which version this is before an update replaces the file
        let args = CommandLine.arguments
        func value(_ name: String) -> String? { args.firstIndex(of: name).flatMap { $0 + 1 < args.count ? args[$0 + 1] : nil } }
        if let out = value("--screenshots") {
            Task { @MainActor in await Screenshots.run(into: URL(fileURLWithPath: out, isDirectory: true), dmg: value("--dmg").map { URL(fileURLWithPath: $0) }) }
        } else if let log = value("--updatetest") {
            Task { @MainActor in await Screenshots.updateForReal(log: URL(fileURLWithPath: log), dmg: value("--dmg").map { URL(fileURLWithPath: $0) }) }
        } else {
            // After an update the previous version is left hidden next to this one: remove it.
            let me = Bundle.main.bundleURL
            Task.detached { try? await Task.sleep(nanoseconds: 2_000_000_000); Updater.cleanupOld(me) }
            if let log = value("--reopened") { Task { @MainActor in await Screenshots.reopened(log: URL(fileURLWithPath: log)) } }
        }
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }

    /// Closing Tidy half-way through replacing itself could leave no app behind, so wait for it.
    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        SettingsModel.shared.stage == .installing && !SettingsModel.shared.installFinished ? .terminateCancel : .terminateNow
    }

    /// Folders dropped on Tidy's Dock icon.
    func application(_ application: NSApplication, open urls: [URL]) {
        Task { @MainActor in AppModel.shared.handleDrop(urls) }
    }
}
