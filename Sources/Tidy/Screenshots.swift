import SwiftUI
import AppKit
import AVFoundation
import TidyCore

/// Only used when Tidy is started with `--screenshots <folder>` (by the build on GitHub):
/// makes a pretend folder of sample files, walks through the app, and saves pictures of
/// each screen so changes can be previewed before they're released. Never runs otherwise.
@MainActor
enum Screenshots {
    static func run(into out: URL) async {
        let fm = FileManager.default
        try? fm.createDirectory(at: out, withIntermediateDirectories: true)
        let model = AppModel.shared
        let demo = fm.homeDirectoryForCurrentUser.appendingPathComponent("TidyDemo-\(Int(Date().timeIntervalSince1970))")
        makeDemoFiles(in: demo)

        await pause(1.5)
        guard let window = NSApp.windows.first(where: { $0.isVisible }) else { NSApp.terminate(nil); return }
        window.setContentSize(NSSize(width: 1000, height: 780))
        window.center()
        model.bringToFront()

        model.tab = .sort
        model.sortState = .empty
        await pause(1)
        snap(window, out, "1-empty")

        model.useFolder(demo.appendingPathComponent("Downloads"))
        await idle(model)
        await pause(3)
        snap(window, out, "2-sort-preview")

        model.showAllDuplicates = true
        await pause(1)
        snap(window, out, "2b-sort-preview-show-more")
        model.showAllDuplicates = false

        model.compareSortDuplicates()
        await idle(model)
        await pause(3)
        snap(window, out, "2c-compare-from-sort")

        model.moveExtras()
        await idle(model)
        await pause(2)
        snap(window, out, "2d-compare-from-sort-moved")

        model.tab = .sort
        await idle(model)
        await pause(3)
        snap(window, out, "2e-sort-refreshed")

        model.tab = .dupes
        model.undoCompare()
        await idle(model)
        model.tab = .sort
        await idle(model)
        await pause(2)

        model.viewMode = .list
        await pause(2)
        snap(window, out, "3-sort-list")
        model.viewMode = .grid

        model.moveFiles()
        await idle(model)
        await pause(3)
        snap(window, out, "4-sort-done")

        model.compareSortDuplicates()
        await idle(model)
        await pause(3)
        snap(window, out, "4b-compare-from-done")

        model.tab = .dupes
        model.compareFolders = []
        model.addCompareFolders(["Photos", "Backup 2024", "Old phone"].map { demo.appendingPathComponent($0) })
        model.compare()
        await idle(model)
        await pause(3)
        snap(window, out, "5-compare-results")

        let found = demo.appendingPathComponent("Duplicates Found")
        try? FileManager.default.createDirectory(at: found, withIntermediateDirectories: true)
        model.setDestination(found)
        await pause(1.5)
        snap(window, out, "5b-compare-destination")

        model.moveExtras()
        await idle(model)
        await pause(3)
        snap(window, out, "6-compare-done")

        model.undoCompare()
        await idle(model)
        await pause(1)
        snap(window, out, "7-compare-undone")
        model.setDestination(nil)

        for f in model.compareFolders where f.lastPathComponent != "Old phone" { model.removeCompareFolder(f) }
        model.compare()
        await idle(model)
        await pause(3)
        snap(window, out, "8-compare-one-folder")

        NSApp.terminate(nil)
    }

    static func pause(_ seconds: Double) async {
        try? await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000))
    }

    static func idle(_ model: AppModel) async {
        await pause(0.3)
        var waited = 0.0
        while model.busy && waited < 120 { await pause(0.2); waited += 0.2 }
    }

    static func snap(_ window: NSWindow, _ out: URL, _ name: String) {
        guard let view = window.contentView else { return }
        view.layoutSubtreeIfNeeded()
        if let rep = view.bitmapImageRepForCachingDisplay(in: view.bounds) {
            view.cacheDisplay(in: view.bounds, to: rep)
            try? rep.representation(using: .png, properties: [:])?.write(to: out.appendingPathComponent("\(name).png"))
        }
        // A second picture taken the way the screen shows it, in case the first misses anything.
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
        p.arguments = ["-x", "-o", "-l\(window.windowNumber)", out.appendingPathComponent("\(name)-screen.png").path]
        try? p.run()
        p.waitUntilExit()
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
        write(pdf(), d, "Invoice.pdf", daysAgo: 30)
        write(noise(800, seed: 5), d, "weird.xyz")
        makeVideo(d.appendingPathComponent("clip.mov"), hue: 0.05)
        // more exact copies, so the duplicates list has enough names to need "Show more"
        write(png(sunset), d, "Sunset beach copy.png")
        write(jpeg(scan), d, "scan 2 (1).jpg")
        write(pdf(), d, "Invoice (1).pdf")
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
