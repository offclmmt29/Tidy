import SwiftUI
import AppKit
import AVFoundation
import TidyCore

/// Only used when Tidy is started with `--screenshots <folder>` (by the build on GitHub):
/// makes a pretend folder of sample files, walks through the app, checks that each button did
/// what it should, and saves pictures of each screen. Never runs otherwise.
@MainActor
enum Screenshots {
    private static var log: URL?
    private static var passed = 0, failed = 0

    private static func note(_ text: String) {
        print(text)
        guard let log else { return }
        let old = (try? String(contentsOf: log, encoding: .utf8)) ?? ""
        try? (old + text + "\n").write(to: log, atomically: true, encoding: .utf8)
    }
    private static func expect(_ ok: Bool, _ what: String) {
        if ok { passed += 1 } else { failed += 1 }
        note((ok ? "CHECK ok: " : "CHECK FAIL: ") + what)
    }
    private static func there(_ url: URL, _ rel: String) -> Bool { FileOps.exists(url.appendingPathComponent(rel)) }
    /// Every file under a folder, leaving out Tidy's own logs and Finder's files.
    private static func files(_ folder: URL) -> [String] {
        let all = FileManager.default.enumerator(atPath: folder.path)?.compactMap { $0 as? String } ?? []
        return all.filter { !($0 as NSString).lastPathComponent.hasPrefix(".") && !FileOps.isFolder(folder.appendingPathComponent($0)) }.sorted()
    }
    private static func names(_ folder: URL) -> [String] {
        ((try? FileManager.default.contentsOfDirectory(atPath: folder.path)) ?? []).filter { !$0.hasPrefix(".") }.sorted()
    }

    static func run(into out: URL, dmg: URL?) async {
        let fm = FileManager.default
        try? fm.createDirectory(at: out, withIntermediateDirectories: true)
        log = out.appendingPathComponent("log.txt")
        let model = AppModel.shared
        let demo = fm.homeDirectoryForCurrentUser.appendingPathComponent("TidyDemo-\(Int(Date().timeIntervalSince1970))")
        makeDemoFiles(in: demo)

        await pause(1.5)
        guard let window = NSApp.windows.first(where: { $0.isVisible }) else { note("CHECK FAIL: no window opened"); NSApp.terminate(nil); return }
        window.setContentSize(NSSize(width: 1000, height: 780))
        window.center()
        model.bringToFront()

        model.tab = .sort
        await pause(1)
        snap(window, out, "1-empty")

        let downloads = demo.appendingPathComponent("Downloads")
        model.addSortFolders([downloads])
        await idle(model, 3)
        snap(window, out, "2-sort-preview")
        model.compareSortDuplicates()
        await idle(model, 2)
        expect(model.tab == .dupes && results(model)?.sets.count == 7, "Compare in Check Duplicates shows the 7 originals with their copies (\(results(model)?.sets.count ?? -1))")
        snap(window, out, "3-compare-from-sort")
        let beforeExtras = files(downloads)
        model.moveExtras()
        await idle(model, 1)
        expect(names(downloads.appendingPathComponent("Duplicates")).count == 7, "Move extras put the 7 copies into Duplicates")
        model.tab = .sort
        await idle(model, 1)
        expect(model.sortJobs.first?.moves.contains { $0.isDuplicate } == false, "coming back to Sort Folder looks at the folder again")
        model.tab = .dupes
        model.undoCompare()
        await idle(model)
        expect(files(downloads) == beforeExtras, "Undo in Check Duplicates put the copies back")
        model.tab = .sort
        await idle(model, 1)
        model.viewMode = .list
        await pause(2)
        snap(window, out, "4-sort-list")
        model.viewMode = .grid
        model.moveFiles()
        await idle(model, 3)
        snap(window, out, "5-sort-done")

        model.tab = .dupes
        for f in model.compareFolders { model.removeCompareFolder(f) }
        model.addCompareFolders(["Photos", "Backup 2024", "Old phone"].map { demo.appendingPathComponent($0) })
        model.compare()
        await idle(model, 3)
        let found = demo.appendingPathComponent("Duplicates Found")
        try? fm.createDirectory(at: found, withIntermediateDirectories: true)
        model.setDestination(found)
        await pause(1)
        snap(window, out, "6-compare-results")
        model.moveExtras()
        await idle(model, 2)
        expect(names(found).count == 5, "extras went to the chosen destination")
        snap(window, out, "7-compare-done")
        model.undoCompare()
        await idle(model)
        expect(names(found).isEmpty, "Undo emptied the destination again")
        model.setDestination(nil)

        model.tab = .sort
        model.addSortFolders([URL(fileURLWithPath: "/Applications")])
        await pause(1)
        expect(model.sortStatus.isError, "Applications is refused, with a message")
        snap(window, out, "8-refuses-applications")

        await sortChecks(model, window, out, demo)
        await driveChecks(model, window, out, demo)
        await duplicateChecks(model, window, out, demo)
        if let dmg { await settingsChecks(out, demo, dmg) } else { note("no dmg given: Settings checks skipped") }
        note("CHECKS: \(passed) passed, \(failed) failed")
        try? fm.removeItem(at: demo)
        NSApp.terminate(nil)
    }

    private static func results(_ model: AppModel) -> ComparePlan? { if case .results(let p) = model.compareState { return p } else { return nil } }
    private static func isPreview(_ model: AppModel) -> Bool { if case .preview = model.sortState { return true } else { return false } }
    private static func isEmpty(_ model: AppModel) -> Bool { if case .empty = model.sortState { return true } else { return false } }

    private static func sortChecks(_ model: AppModel, _ window: NSWindow, _ out: URL, _ demo: URL) async {
        let fm = FileManager.default
        model.sortAnother()
        expect(isEmpty(model) && model.sortFolders.isEmpty && model.sortOutput == nil, "Sort Another returns to the start screen")

        let m1 = demo.appendingPathComponent("Multi1"), m2 = demo.appendingPathComponent("Multi2"), output = demo.appendingPathComponent("Sorted output")
        try? fm.createDirectory(at: output, withIntermediateDirectories: true)
        write(noise(300, seed: 21), m1, "pic.jpg"); write(noise(400, seed: 22), m1, "doc.pdf"); write(noise(500, seed: 23), m1, "Trip/deep.jpg")
        write(noise(300, seed: 31), m2, "pic.jpg"); write(noise(600, seed: 32), m2, "song.mp3"); write(noise(700, seed: 33), m2, "x/y/sheet.xlsx")
        let before1 = files(m1), before2 = files(m2)

        model.addSortFolders([m1, m2])
        await idle(model, 1)
        expect(model.sortFolders.count == 2 && isPreview(model) && model.sortJobs.map(\.moves.count) == [2, 2], "two folders, two pills, only loose files planned")
        expect(model.sortJobs.allSatisfy { $0.root.path == $0.source.path }, "default: each folder is sorted inside itself")
        model.setIncludeSubfolders(true)
        await idle(model, 1)
        expect(model.includeSubSort && isPreview(model) && model.sortJobs.map(\.moves.count) == [3, 3], "subfolders on: the preview refreshes and includes nested files")
        expect(model.sortJobs.allSatisfy { j in j.moves.allSatisfy { FileOps.isInside($0.to, j.source) } }, "folders stay separate")
        snap(window, out, "10-two-folders-subfolders-on")
        model.setIncludeSubfolders(false)
        await idle(model)
        expect(model.includeSubDupes && !model.includeSubSort && model.sortJobs.map(\.moves.count) == [2, 2], "the box is separate on each tab, and off goes back to loose files")

        model.setSortOutput(output)
        await idle(model, 1)
        expect(model.sortJobs.map(\.root.lastPathComponent) == ["Multi1", "Multi2"] && model.sortJobs.allSatisfy { FileOps.isInside($0.root, output) }, "output folder: each folder gets its own subfolder")
        model.setSortOutput(m1.appendingPathComponent("Trip"))
        expect(model.sortOutput?.path == output.path && model.sortStatus.isError, "an output folder inside a chosen folder is refused")
        model.moveFiles()
        await idle(model, 1)
        expect(model.sortIsDone && model.sortJobs.reduce(0) { $0 + ($1.outcome?.moved.count ?? 0) } == 4, "move finished: 4 files moved")
        expect(there(output, "Multi1/Images/pic.jpg") && there(output, "Multi2/Images/pic.jpg") && there(m1, "Trip/deep.jpg") && there(m2, "x/y/sheet.xlsx"), "each folder's files are in its own subfolder, and subfolders were left alone")
        snap(window, out, "11-output-done")
        model.undoSort()
        await idle(model)
        expect(files(m1) == before1 && files(m2) == before2 && names(output).isEmpty, "Undo put every file back and removed the folders it made")

        model.sortAnother()
        model.addSortFolders([m1, m2])
        await idle(model)
        model.removeSortFolder(m1)
        await idle(model)
        expect(model.sortFolders.map(\.path) == [m2.path] && model.sortJobs.count == 1, "removing a pill takes the folder out")
        model.moveFiles()
        await idle(model)
        expect(there(m2, "Images/pic.jpg") && there(m1, "pic.jpg"), "in place: type folders are inside their own folder only")
        model.sortAnother()

        let o1 = demo.appendingPathComponent("OldFolders1")
        write(noise(300, seed: 41), o1, "a.jpg"); write(noise(400, seed: 42), o1, "Trip/b.jpg")
        try? fm.createDirectory(at: o1.appendingPathComponent("Empty/Deeper"), withIntermediateDirectories: true)
        let beforeOld = files(o1)
        var asked = ""
        model.confirmOverride = { _, text in asked = text; return false }
        model.setIncludeSubfolders(true)
        model.addSortFolders([o1])
        await idle(model, 1)
        expect(model.sortJobs.first?.plan.oldFolders == 2, "preview counts the two subfolders that will go into Old folders")
        snap(window, out, "12-old-folders-preview")
        model.moveFiles()
        await idle(model)
        expect(asked.contains("Old folders") && isPreview(model) && files(o1) == beforeOld, "it asks first, and Cancel moves nothing")
        model.confirmOverride = { _, _ in true }
        model.moveFiles()
        await idle(model, 1)
        expect(model.sortJobs.first?.outcome?.oldFolders == 2 && there(o1, "Images/a.jpg") && there(o1, "Images/b.jpg"), "files sorted, two old folders moved")
        expect(there(o1, "Old folders/Trip") && there(o1, "Old folders/Empty/Deeper") && !there(o1, "Trip") && !there(o1, "Empty"), "the old folders, even the empty one, are inside Old folders")
        snap(window, out, "13-old-folders-done")
        model.undoSort()
        await idle(model)
        expect(files(o1) == beforeOld && there(o1, "Trip") && there(o1, "Empty/Deeper") && !there(o1, "Old folders"), "Undo put the old folders and the files back")
        model.setIncludeSubfolders(false)
        model.sortAnother()

        // a locked file is skipped, and moves on Try again
        let l = demo.appendingPathComponent("LockedOne")
        write(noise(300, seed: 51), l, "locked.jpg"); write(noise(300, seed: 52), l, "free.jpg")
        chflags(l.appendingPathComponent("locked.jpg").path, UInt32(UF_IMMUTABLE))
        model.addSortFolders([l])
        await idle(model)
        model.moveFiles()
        await idle(model, 1)
        expect(there(l, "Images/free.jpg") && there(l, "locked.jpg") && model.sortJobs.first?.outcome?.retry.count == 1, "a locked file stays and is listed")
        snap(window, out, "14-locked-file")
        chflags(l.appendingPathComponent("locked.jpg").path, 0)
        model.continueSort()
        await idle(model)
        expect(there(l, "Images/locked.jpg") && model.sortJobs.first?.outcome?.hasPending == false, "Try again moved it once unlocked")
        model.undoSort()
        await idle(model)
        expect(names(l) == ["free.jpg", "locked.jpg"], "Undo took back both goes")
        model.sortAnother()
    }

    /// A real second drive (a disk image), pulled out and plugged back in.
    private static func driveChecks(_ model: AppModel, _ window: NSWindow, _ out: URL, _ demo: URL) async {
        func hdiutil(_ args: [String]) async -> Bool { await Task.detached { Updater.tool("/usr/bin/hdiutil", args) == 0 }.value }
        let name = "TidyArchive", image = demo.appendingPathComponent("drive.dmg"), drive = URL(fileURLWithPath: "/Volumes/\(name)")
        guard await hdiutil(["create", "-size", "30m", "-fs", "APFS", "-volname", name, image.path]), await hdiutil(["attach", image.path, "-nobrowse"]) else {
            expect(false, "couldn't make a second drive to test with"); return
        }
        let src = demo.appendingPathComponent("ToArchive"), target = drive.appendingPathComponent("Sorted")
        try? FileManager.default.createDirectory(at: target, withIntermediateDirectories: true)
        for i in 1...4 { write(noise(3000, seed: UInt64(60 + i)), src, "photo \(i).jpg") }
        let before = files(src)
        model.addSortFolders([src])
        await idle(model)
        model.setSortOutput(target)
        await idle(model, 1)
        var asked = false
        model.confirmOverride = { _, _ in asked = true; return true }
        model.moveFiles()
        await idle(model, 1)
        expect(!asked && files(target).count == 4 && files(src).isEmpty, "sorting to another drive starts right away and moves everything")
        snap(window, out, "15-other-drive-done")
        _ = await hdiutil(["detach", drive.path, "-force"])
        model.undoSort()
        await pause(1)
        expect(model.sortStatus.text.contains("Connect \(name)") && files(src).isEmpty, "Undo with the drive unplugged asks to connect it")
        snap(window, out, "16-undo-needs-drive")
        _ = await hdiutil(["attach", image.path, "-nobrowse"])
        model.undoSort()
        await idle(model)
        expect(files(src) == before && names(target).isEmpty, "plugged back in, Undo copies everything home")

        // a drive that is too small
        model.sortAnother()
        write(Data(count: 60_000_000), demo.appendingPathComponent("TooBig"), "huge.mov")
        model.addSortFolders([demo.appendingPathComponent("TooBig")])
        await idle(model)
        model.setSortOutput(target)
        await idle(model)
        model.moveFiles()
        await idle(model)
        expect(model.sortStatus.text.contains("Not enough room on \(name)") && there(demo, "TooBig/huge.mov"), "not enough room: nothing moves, and it says so")
        snap(window, out, "17-not-enough-room")
        model.sortAnother()
        model.confirmOverride = nil
        _ = await hdiutil(["detach", drive.path, "-force"])
    }

    private static func duplicateChecks(_ model: AppModel, _ window: NSWindow, _ out: URL, _ demo: URL) async {
        model.tab = .dupes
        for f in model.compareFolders { model.removeCompareFolder(f) }
        let d1 = demo.appendingPathComponent("Dup1")
        for n in ["a.bin", "b.bin", "sub/c.bin"] { write(noise(900, seed: 71), d1, n) }
        model.addCompareFolders([d1])
        model.compare()
        await idle(model)
        expect(model.includeSubDupes && results(model)?.sets.first?.copies.count == 3, "Check Duplicates starts with subfolders on: three copies")
        model.setIncludeSubfolders(false)
        await idle(model)
        expect(!model.includeSubDupes && !model.includeSubSort && results(model)?.sets.first?.copies.count == 2, "subfolders off: the results refresh to two")
        model.setIncludeSubfolders(true)
        await idle(model)
        let many = (1...9).map { demo.appendingPathComponent("Holiday photos from the long trip \($0)") }
        for f in many { try? FileManager.default.createDirectory(at: f, withIntermediateDirectories: true) }
        model.addCompareFolders(many)
        await pause(1)
        let fit = Pills.fit(model.compareFolders, in: 700)
        expect(model.compareFolders.count == 10 && fit > 0 && fit < 10, "ten folders: \(fit) pills fit, the rest go behind +N more")
        snap(window, out, "18-many-pills")
        for f in many + [d1] { model.removeCompareFolder(f) }
        expect(model.compareFolders.isEmpty, "pills can be removed again")
        model.tab = .sort
        await pause(0.5)
    }

    /// The Settings window and the whole update, against a pretend GitHub and a copy of this app.
    private static func settingsChecks(_ out: URL, _ demo: URL, _ dmg: URL) async {
        guard let data = try? Data(contentsOf: dmg) else { expect(false, "couldn't read \(dmg.path)"); return }
        let real = Updater.running
        let copy = demo.appendingPathComponent("Apps/Tidy.app")
        try? FileManager.default.createDirectory(at: copy.deletingLastPathComponent(), withIntermediateDirectories: true)
        try? FileManager.default.copyItem(at: Bundle.main.bundleURL, to: copy)
        pretendGitHub(data, real)
        let s = SettingsModel.shared
        s.testTarget = copy
        s.downloads = demo.appendingPathComponent("UpdateDownloads")
        SettingsWindow.open()
        await pause(1)
        guard let window = SettingsWindow.shared.window else { expect(false, "the gear didn't open Settings"); return }
        expect(window.isVisible && s.stage == .idle && s.actionLabel == "Check for updates", "Settings opens, and nothing was checked yet")
        SettingsWindow.open()
        expect(SettingsWindow.shared.window === window, "opening Settings again doesn't make a second window")
        await s.action()
        expect(s.stage == .upToDate, "the same version on GitHub says up to date")
        await s.toggleDetails()
        await pause(0.7)
        expect(s.detailsLabel == "Hide what's new" && s.entries?.map(\.version) == [real] && (s.entries?.first?.lines.count ?? 0) > 0, "What's new lists the changes of this version, \(real)")
        snap(window, out, "20-settings-whats-new")
        await s.toggleDetails()

        let good = FakeGitHub.handler
        FakeGitHub.handler = { _ in (500, Data()) }
        await s.action()
        await pause(0.5)
        expect(s.stage == .failed && s.message.contains("500") && s.actionLabel == "Try again", "a GitHub error gives a plain message and Try again")
        snap(window, out, "21-settings-error")
        FakeGitHub.handler = good

        Updater.currentOverride = Version(1, 0, 0) // pretend an older Tidy is running
        await s.action()
        expect(s.stage == .available && s.actionLabel == "Install update" && s.actionEnabled(busy: false), "a newer version shows Install update")
        expect(!s.actionEnabled(busy: true), "Install update is off while Tidy is moving files")
        await s.toggleDetails()
        await pause(0.7)
        let versions = s.entries?.map(\.version) ?? []
        expect(versions.first == real && versions.contains(Version(1, 3, 0)), "See details lists every version since the one you have: \(versions)")
        snap(window, out, "22-settings-details")
        await s.toggleDetails()
        let untouched = !FileOps.exists(copy.deletingLastPathComponent().appendingPathComponent(".Tidy-update-old"))
        expect(untouched, "nothing was installed just by finding the update")
        await s.action()
        expect(s.installFinished && s.stage == .idle, "download, check and install finished \(s.message)")
        expect(Updater.version(of: copy) == real && there(copy.deletingLastPathComponent(), ".Tidy-update-old/Contents/Info.plist"), "the new app is in place and the old one was set aside")
        Updater.cleanupOld(copy)
        let left = (try? FileManager.default.contentsOfDirectory(atPath: copy.deletingLastPathComponent().path)) ?? []
        expect(left == ["Tidy.app"], "the old one is removed afterwards")
        expect(((try? FileManager.default.contentsOfDirectory(atPath: s.downloads.path)) ?? []).isEmpty, "the downloaded copy is cleaned up")
        SettingsWindow.close()
        await pause(0.5)
        expect(SettingsWindow.shared.window == nil, "Settings closes")
    }

    private static func pretendGitHub(_ dmg: Data, _ version: Version) {
        Updater.testProtocol = FakeGitHub.self
        let notes = Updater.embeddedNotes()
        let json = "[" + FakeGitHub.releaseJSON(tag: "v\(version)", url: Updater.trustedPrefix + "v\(version)/Tidy.dmg", size: dmg.count) + "]"
        FakeGitHub.handler = { url in
            if url.path.hasSuffix("/releases") { return (200, Data(json.utf8)) }
            if url.path.hasSuffix(".txt") { return (200, Data(notes.utf8)) }
            return (200, dmg)
        }
    }

    /// Used by the build with `--updatetest <log>`: a throwaway older copy of Tidy updates itself for real,
    /// closes and reopens. With `--dmg` GitHub is pretend; without it, this is the real one.
    static func updateForReal(log file: URL, dmg: URL?) async {
        log = file
        note("started as \(Updater.running) at \(Bundle.main.bundleURL.path)")
        if let dmg, let data = try? Data(contentsOf: dmg), let v = CommandLine.arguments.last.flatMap({ Version($0) }) { pretendGitHub(data, v) }
        let s = SettingsModel.shared
        s.reopenArguments = ["--reopened", file.path]
        SettingsWindow.open()
        await pause(1)
        for _ in 0..<4 {
            await s.action()
            if s.stage != .failed { break }
            note("check: \(s.message)")
            await pause(15)
        }
        note("check: \(s.stage) \(s.release?.version.description ?? "-")")
        if s.stage == .available { await s.action() }
        note("still open: \(s.stage) \(s.message)") // only reached when it didn't install
        await pause(1)
        exit(s.installFinished ? 0 : 1)
    }

    static func reopened(log file: URL) async {
        log = file
        await pause(4)
        let windows = NSApp.windows.filter { $0.isVisible && $0.title == "Tidy" }.count
        let left = (try? FileManager.default.contentsOfDirectory(atPath: Bundle.main.bundleURL.deletingLastPathComponent().path)) ?? []
        note("REOPENED version=\(Updater.running) windows=\(windows) folder=\(left.sorted().joined(separator: ","))")
    }

    static func pause(_ seconds: Double) async {
        try? await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000))
    }

    /// Wait for Tidy to finish, then `after` more seconds for previews to load.
    static func idle(_ model: AppModel, _ after: Double = 0.2) async {
        await pause(0.3)
        var waited = 0.0
        while model.busy && waited < 120 { await pause(0.2); waited += 0.2 }
        await pause(after)
    }

    static func snap(_ window: NSWindow, _ out: URL, _ name: String) {
        guard let view = window.contentView else { return }
        view.layoutSubtreeIfNeeded()
        if let rep = view.bitmapImageRepForCachingDisplay(in: view.bounds) {
            view.cacheDisplay(in: view.bounds, to: rep)
            try? rep.representation(using: .png, properties: [:])?.write(to: out.appendingPathComponent("\(name).png"))
        }
    }

    // MARK: Sample files

    static func makeDemoFiles(in demo: URL) {
        let d = demo.appendingPathComponent("Downloads")
        let sunset = image(w: 640, h: 420) { r in
            NSColor(calibratedRed: 0.27, green: 0.53, blue: 0.85, alpha: 1).setFill(); r.fill()
            NSColor(calibratedRed: 0.98, green: 0.78, blue: 0.2, alpha: 1).setFill()
            NSBezierPath(ovalIn: NSRect(x: 250, y: 150, width: 140, height: 140)).fill()
            NSColor(calibratedRed: 0.1, green: 0.3, blue: 0.55, alpha: 1).setFill()
            NSRect(x: 0, y: 0, width: 640, height: 120).fill()
        }
        let scan = image(w: 420, h: 560) { r in
            NSColor(calibratedRed: 0.16, green: 0.62, blue: 0.36, alpha: 1).setFill(); r.fill()
            NSColor(white: 0.95, alpha: 1).setFill()
            NSRect(x: 60, y: 80, width: 300, height: 400).fill()
            NSColor(white: 0.6, alpha: 1).setFill()
            for i in 0..<8 { NSRect(x: 90, y: 420 - i * 40, width: 240, height: 10).fill() }
        }
        let portrait = image(w: 500, h: 500) { r in
            NSGradient(starting: NSColor.systemPink, ending: NSColor.systemPurple)?.draw(in: r, angle: 45)
            NSColor.white.withAlphaComponent(0.85).setFill()
            NSBezierPath(ovalIn: NSRect(x: 175, y: 230, width: 150, height: 150)).fill()
            NSBezierPath(ovalIn: NSRect(x: 110, y: 20, width: 280, height: 220)).fill()
        }
        let beach = image(w: 600, h: 400) { r in
            NSGradient(starting: NSColor.systemTeal, ending: NSColor.systemBlue)?.draw(in: r, angle: 90)
            NSColor(calibratedRed: 0.93, green: 0.84, blue: 0.62, alpha: 1).setFill()
            NSRect(x: 0, y: 0, width: 600, height: 130).fill()
        }
        write(png(sunset), d, "Sunset beach.png")
        write(jpeg(scan), d, "scan 2.jpg")
        write(jpeg(portrait), d, "IMG_1.jpg", daysAgo: 400)
        write(jpeg(portrait), d, "IMG_1 copy.jpg")
        write(noise(9000, seed: 1), d, "Poster final.psd")
        write(noise(3000, seed: 2), d, "Logo.ai")
        write(noise(5200, seed: 3), d, "Song demo.mp3")
        write(noise(2100, seed: 4), d, "Budget 2026.xlsx")
        write(Data("Shopping list\n- milk\n- eggs\n".utf8), d, "notes.txt")
        let invoice = pdf() // made once: each PDF macOS makes has its own ID inside
        write(invoice, d, "Invoice.pdf", daysAgo: 30)
        write(noise(800, seed: 5), d, "weird.xyz")
        makeVideo(d.appendingPathComponent("clip.mov"), hue: 0.05)
        // more exact copies, so the duplicates list has enough names to need "Show more"
        write(png(sunset), d, "Sunset beach copy.png")
        write(jpeg(scan), d, "scan 2 (1).jpg")
        write(invoice, d, "Invoice (1).pdf")
        write(Data("Shopping list\n- milk\n- eggs\n".utf8), d, "notes copy.txt")
        write(noise(3000, seed: 2), d, "Logo copy.ai")
        write(noise(5200, seed: 3), d, "Song demo (1).mp3")

        let photos = demo.appendingPathComponent("Photos")
        let backup = demo.appendingPathComponent("Backup 2024")
        let phone = demo.appendingPathComponent("Old phone")
        write(jpeg(beach), photos, "beach.jpg", daysAgo: 300)
        write(jpeg(scan), photos, "scan 2.jpg", daysAgo: 200)
        write(png(sunset), photos, "sunset.png")
        write(jpeg(beach), phone, "beach copy.jpg")
        write(jpeg(scan), phone, "DCIM/scan 2.jpg")
        write(noise(5200, seed: 9), backup, "song.mp3", daysAgo: 100)
        write(noise(5200, seed: 9), phone, "song (1).mp3")
        write(noise(5200, seed: 9), phone, "song (2).mp3")
        write(noise(4000, seed: 10), backup, "notes.txt")
        makeVideo(backup.appendingPathComponent("clip.mov"), hue: 0.55)
        try? FileManager.default.copyItem(at: backup.appendingPathComponent("clip.mov"), to: phone.appendingPathComponent("clip copy.mov"))
    }

    static func write(_ data: Data?, _ folder: URL, _ name: String, daysAgo: Double = 0) {
        guard let data else { return }
        let url = folder.appendingPathComponent(name)
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try? data.write(to: url)
        if daysAgo > 0 {
            try? FileManager.default.setAttributes([.modificationDate: Date().addingTimeInterval(-daysAgo * 86400)], ofItemAtPath: url.path)
        }
    }

    static func image(w: Int, h: Int, draw: (NSRect) -> Void) -> NSBitmapImageRep? {
        guard let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: w, pixelsHigh: h, bitsPerSample: 8,
                                         samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                                         colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0) else { return nil }
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
        draw(NSRect(x: 0, y: 0, width: w, height: h))
        NSGraphicsContext.restoreGraphicsState()
        return rep
    }

    static func png(_ rep: NSBitmapImageRep?) -> Data? { rep?.representation(using: .png, properties: [:]) }
    static func jpeg(_ rep: NSBitmapImageRep?) -> Data? { rep?.representation(using: .jpeg, properties: [.compressionFactor: 0.8]) }

    static func noise(_ count: Int, seed: UInt64) -> Data {
        var x = seed &* 6364136223846793005 &+ 1442695040888963407
        var d = Data(count: count)
        for i in 0..<count {
            x = x &* 6364136223846793005 &+ 1442695040888963407
            d[i] = UInt8(truncatingIfNeeded: x >> 33)
        }
        return d
    }

    static func pdf() -> Data? {
        let data = NSMutableData()
        var box = CGRect(x: 0, y: 0, width: 420, height: 595)
        guard let consumer = CGDataConsumer(data: data as CFMutableData),
              let ctx = CGContext(consumer: consumer, mediaBox: &box, nil) else { return nil }
        ctx.beginPDFPage(nil)
        ctx.setFillColor(NSColor.white.cgColor); ctx.fill(box)
        ctx.setFillColor(NSColor.systemBlue.cgColor); ctx.fill(CGRect(x: 30, y: 500, width: 360, height: 60))
        ctx.setFillColor(NSColor(white: 0.75, alpha: 1).cgColor)
        for i in 0..<10 { ctx.fill(CGRect(x: 30, y: 440 - i * 34, width: i % 3 == 0 ? 220 : 360, height: 12)) }
        ctx.endPDFPage()
        ctx.closePDF()
        return data as Data
    }

    /// A one-second sample video, so video previews show up in the screenshots.
    static func makeVideo(_ url: URL, hue: CGFloat) {
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        guard let writer = try? AVAssetWriter(outputURL: url, fileType: .mov) else { return }
        let w = 320, h = 240
        let input = AVAssetWriterInput(mediaType: .video, outputSettings: [
            AVVideoCodecKey: AVVideoCodecType.h264, AVVideoWidthKey: w, AVVideoHeightKey: h,
        ])
        let adaptor = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: input, sourcePixelBufferAttributes: [
            kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32ARGB,
            kCVPixelBufferWidthKey as String: w, kCVPixelBufferHeightKey as String: h,
        ])
        guard writer.canAdd(input) else { return }
        writer.add(input)
        guard writer.startWriting() else { return }
        writer.startSession(atSourceTime: .zero)
        for frame in 0..<24 {
            var waited = 0
            while !input.isReadyForMoreMediaData && waited < 200 { usleep(5000); waited += 1 }
            var buffer: CVPixelBuffer?
            CVPixelBufferCreate(nil, w, h, kCVPixelFormatType_32ARGB, nil, &buffer)
            guard let buffer else { continue }
            CVPixelBufferLockBaseAddress(buffer, [])
            if let base = CVPixelBufferGetBaseAddress(buffer),
               let ctx = CGContext(data: base, width: w, height: h, bitsPerComponent: 8,
                                   bytesPerRow: CVPixelBufferGetBytesPerRow(buffer), space: CGColorSpaceCreateDeviceRGB(),
                                   bitmapInfo: CGImageAlphaInfo.noneSkipFirst.rawValue) {
                ctx.setFillColor(NSColor(hue: hue, saturation: 0.7, brightness: 0.75, alpha: 1).cgColor)
                ctx.fill(CGRect(x: 0, y: 0, width: w, height: h))
                ctx.setFillColor(NSColor.white.cgColor)
                ctx.fillEllipse(in: CGRect(x: 40 + frame * 8, y: 80, width: 80, height: 80))
                ctx.setFillColor(NSColor(white: 0, alpha: 0.35).cgColor)
                ctx.fill(CGRect(x: 0, y: 0, width: w, height: 50))
            }
            CVPixelBufferUnlockBaseAddress(buffer, [])
            adaptor.append(buffer, withPresentationTime: CMTime(value: CMTimeValue(frame), timescale: 24))
        }
        input.markAsFinished()
        let done = DispatchSemaphore(value: 0)
        writer.finishWriting { done.signal() }
        done.wait()
    }
}
