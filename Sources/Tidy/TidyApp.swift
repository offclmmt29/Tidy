import SwiftUI
import AppKit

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
            CommandGroup(replacing: .newItem) {
                Button("Choose Folder…") { model.choose() }.keyboardShortcut("o")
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
        let args = CommandLine.arguments
        if let i = args.firstIndex(of: "--screenshots"), i + 1 < args.count {
            let out = URL(fileURLWithPath: args[i + 1], isDirectory: true)
            Task { @MainActor in await Screenshots.run(into: out) }
        }
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }

    /// Folders dropped on Tidy's Dock icon.
    func application(_ application: NSApplication, open urls: [URL]) {
        Task { @MainActor in AppModel.shared.handleDrop(urls) }
    }
}
