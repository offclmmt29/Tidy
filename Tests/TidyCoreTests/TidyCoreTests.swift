import XCTest
@testable import TidyCore

final class TidyCoreTests: XCTestCase {
    var dir: URL!

    override func setUpWithError() throws {
        dir = FileManager.default.temporaryDirectory
            .appendingPathComponent("tidy-tests-\(UUID().uuidString)", isDirectory: true)
            .resolvingSymlinksInPath()
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        dir = URL(fileURLWithPath: Safety.normalized(dir), isDirectory: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: dir)
    }

    @discardableResult
    func write(_ rel: String, _ text: String, in base: URL? = nil) throws -> URL {
        let url = (base ?? dir).appendingPathComponent(rel)
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try text.data(using: .utf8)!.write(to: url)
        return url
    }

    func read(_ url: URL) -> String? { try? String(contentsOf: url, encoding: .utf8) }

    func testCategories() {
        XCTAssertEqual(Categories.forFile(named: "a.PSD").name, "Adobe Files")
        XCTAssertEqual(Categories.forFile(named: "a.prproj").name, "Adobe Files")
        XCTAssertEqual(Categories.forFile(named: "clip.MOV").name, "Videos")
        XCTAssertEqual(Categories.forFile(named: "weird.xyz").name, "Others")
        XCTAssertEqual(Categories.forFile(named: "noext").name, "Others")
        XCTAssertEqual(Categories.forFile(named: ".hidden").name, "Others")
    }

    func testRefusesUnsafeFolders() {
        let home = URL(fileURLWithPath: "/Users/someone")
        XCTAssertNotNil(Safety.refusalReason(for: home, home: home))
        XCTAssertNotNil(Safety.refusalReason(for: URL(fileURLWithPath: "/"), home: home))
        XCTAssertNotNil(Safety.refusalReason(for: URL(fileURLWithPath: "/Applications"), home: home))
        XCTAssertNotNil(Safety.refusalReason(for: URL(fileURLWithPath: "/System/Library"), home: home))
        XCTAssertNotNil(Safety.refusalReason(for: URL(fileURLWithPath: "/Users/someone/Library/Caches"), home: home))
        XCTAssertNotNil(Safety.refusalReason(for: URL(fileURLWithPath: "/Volumes"), home: home))
        XCTAssertNil(Safety.refusalReason(for: URL(fileURLWithPath: "/Users/someone/Downloads"), home: home))
        XCTAssertNil(Safety.refusalReason(for: URL(fileURLWithPath: "/Volumes/My Drive"), home: home))
        XCTAssertNil(Safety.refusalReason(for: URL(fileURLWithPath: "/Users/someone/Library/Mobile Documents/com~apple~CloudDocs/Work"), home: home))
    }

    func testMoveNeverReplaces() throws {
        let a = try write("a.txt", "new")
        let existing = try write("out/a.txt", "old")
        let final = try FileOps.moveNoReplace(from: a, to: existing)
        XCTAssertEqual(final.lastPathComponent, "a (1).txt")
        XCTAssertEqual(read(existing), "old")
        XCTAssertEqual(read(final), "new")
        XCTAssertFalse(FileOps.exists(a))
    }

    func testFreeNameIgnoresCase() throws {
        try write("Photo.JPG", "x")
        var taken = Set<String>()
        let name = FileOps.freeName(dir.appendingPathComponent("photo.jpg"), taken: &taken)
        // On a case-insensitive disk the file exists already; either way it must not clash with "taken" twice.
        let again = FileOps.freeName(dir.appendingPathComponent("photo.jpg"), taken: &taken)
        XCTAssertNotEqual(name.path.lowercased(), again.path.lowercased())
    }

    /// Every file under a folder (path to contents), leaving out Tidy's own logs.
    func snapshot(_ folder: URL) -> [String: Data] {
        var out: [String: Data] = [:]
        for case let rel as String in FileManager.default.enumerator(atPath: folder.path)! where !(rel as NSString).lastPathComponent.hasPrefix(".tidy-app-") {
            let url = folder.appendingPathComponent(rel)
            if !FileOps.isFolder(url) { out[rel] = try? Data(contentsOf: url) }
        }
        return out
    }
    func contents(_ s: [String: Data]) -> [String] { s.values.map { $0.base64EncodedString() }.sorted() }
    func folder(_ rel: String) throws -> URL {
        let u = dir.appendingPathComponent(rel, isDirectory: true)
        try FileManager.default.createDirectory(at: u, withIntermediateDirectories: true)
        return u
    }
    func there(_ rel: String, in base: URL? = nil) -> Bool { FileOps.exists((base ?? dir).appendingPathComponent(rel)) }
    func age(_ url: URL, days: Double) throws {
        try FileManager.default.setAttributes([.modificationDate: Date().addingTimeInterval(-days * 86400)], ofItemAtPath: url.path)
    }

    func testSortPlanAndUndo() throws {
        try write("Poster.psd", "psd")
        try write("Logo.ai", "ai")
        try write("song.mp3", "music")
        try write("song copy.mp3", "music")      // exact copy
        try write("notes.txt", "hello")
        try write("weird.xyz", "?")
        try write(".hidden", "secret")
        try write("Images/old.png", "img")
        try write("new.png", "img")              // copy of a file already sorted
        try write("Keep/inner.txt", "inner")

        let before = snapshot(dir)
        let plan = Planner.planSort(folder: dir)
        let byName = Dictionary(uniqueKeysWithValues: plan.moves.map { ($0.file.name, $0) })
        XCTAssertEqual(byName["Poster.psd"]?.category, "Adobe Files")
        XCTAssertEqual(byName["Logo.ai"]?.category, "Adobe Files")
        XCTAssertEqual(byName["weird.xyz"]?.category, "Others")
        XCTAssertEqual(byName["new.png"]?.category, "Images") // a copy is flagged, but sorted by type
        XCTAssertEqual(byName["new.png"]?.isDuplicate, true)
        XCTAssertNil(byName[".hidden"])
        XCTAssertNil(byName["inner.txt"])
        XCTAssertEqual([byName["song.mp3"]!, byName["song copy.mp3"]!].filter(\.isDuplicate).count, 1)
        XCTAssertFalse(plan.includeSubfolders)

        let outcome = Planner.perform(plan.moves, root: dir)
        XCTAssertEqual(outcome.failed, [])
        XCTAssertEqual(outcome.moved.count, plan.moves.count)
        XCTAssertEqual(read(dir.appendingPathComponent("Adobe Files/Poster.psd")), "psd")
        XCTAssertEqual(read(dir.appendingPathComponent("Others/weird.xyz")), "?")
        XCTAssertEqual(read(dir.appendingPathComponent(".hidden")), "secret")

        let log = try XCTUnwrap(RunLog.latest(in: dir))
        let result = RunLog.undo(log)
        XCTAssertEqual(result.back, plan.moves.count)
        XCTAssertEqual(snapshot(dir), before)
        XCTAssertEqual(read(dir.appendingPathComponent("Poster.psd")), "psd")
        XCTAssertEqual(read(dir.appendingPathComponent("song copy.mp3")), "music")
        XCTAssertFalse(FileOps.exists(dir.appendingPathComponent("Adobe Files")))   // empty folder Tidy made: gone
        XCTAssertTrue(FileOps.exists(dir.appendingPathComponent("Images/old.png"))) // folder that was there: stays
        XCTAssertNil(RunLog.latest(in: dir))
    }

    func testSortCanFlagDuplicatesWithoutMovingThemAside() throws {
        try write("song.mp3", "music")
        try write("song copy.mp3", "music")
        try write("Images/old.png", "img")
        try write("new.png", "img")
        let plan = Planner.planSort(folder: dir)
        XCTAssertTrue(plan.moves.allSatisfy { $0.category != "Duplicates" })
        XCTAssertEqual(plan.moves.filter(\.isDuplicate).count, 2)
        XCTAssertEqual(Set(plan.moves.map(\.category)), ["Audio", "Images"])
        let outcome = Planner.perform(plan.moves, root: dir)
        XCTAssertEqual(outcome.moved.count, 3)
        XCTAssertEqual(read(dir.appendingPathComponent("Images/old.png")), "img")
        XCTAssertEqual(read(dir.appendingPathComponent("Images/new.png")), "img")
    }

    func testCompareFromSortPairsEachCopyWithItsOriginal() throws {
        try write("song.mp3", "music")
        try write("song copy.mp3", "music")
        try write("Images/old.png", "img")
        try write("new.png", "img")
        let plan = Planner.planSort(folder: dir)
        let pairs = plan.moves.compactMap { m in m.copyOf.map { (copy: m.from, original: $0) } }
        let compare = Planner.compareFromSort(folder: dir, pairs: pairs)
        XCTAssertEqual(compare.sets.count, 2)
        XCTAssertTrue(compare.sets.allSatisfy { $0.copies.count == 2 && $0.keep == 0 })
        let moves = Planner.compareMoves(compare)
        let outcome = Planner.perform(moves[0]!, root: dir)
        XCTAssertEqual(outcome.moved.count, 2)
        XCTAssertEqual(read(dir.appendingPathComponent("Images/old.png")), "img")
        XCTAssertTrue(FileOps.exists(dir.appendingPathComponent("Duplicates")))
    }

    func testUndoNeverReplaces() throws {
        try write("a.txt", "first")
        let plan = Planner.planSort(folder: dir)
        _ = Planner.perform(plan.moves, root: dir)
        try write("a.txt", "someone else") // a new file now sits where the old one was
        _ = RunLog.undo(try XCTUnwrap(RunLog.latest(in: dir)))
        XCTAssertEqual(read(dir.appendingPathComponent("a.txt")), "someone else")
        XCTAssertEqual(read(dir.appendingPathComponent("a (1).txt")), "first")
    }

    func testCompareAcrossFolders() throws {
        let a = dir.appendingPathComponent("A"), b = dir.appendingPathComponent("B")
        try write("x.mov", "video", in: a)
        try write("sub/x copy.mov", "video", in: b)
        try write("y.txt", "one", in: a)
        try write("y.txt", "two", in: b) // same name, different contents: not a duplicate
        var plan = Planner.planCompare(folders: [a, b])
        XCTAssertEqual(plan.sets.count, 1)
        XCTAssertEqual(plan.filesPerFolder, [2, 2])
        plan.sets[0].keep = 1 // keep the copy in B
        let moves = Planner.compareMoves(plan)
        XCTAssertEqual(moves[0]?.count, 1)
        let outcome = Planner.perform(moves[0]!, root: a)
        XCTAssertEqual(outcome.moved.count, 1)
        XCTAssertEqual(read(a.appendingPathComponent("Duplicates/x.mov")), "video")
        XCTAssertEqual(read(b.appendingPathComponent("sub/x copy.mov")), "video")
    }

    func testCompareOneFolderWithSubfolders() throws {
        let a = dir.appendingPathComponent("A")
        try write("x.jpg", "photo", in: a)
        try write("Trip/x copy.jpg", "photo", in: a)
        try write("Trip/Day 2/x again.jpg", "photo", in: a)
        try write("y.txt", "unique", in: a)
        let plan = Planner.planCompare(folders: [a])
        XCTAssertEqual(plan.sets.count, 1)
        XCTAssertEqual(plan.sets[0].copies.count, 3)
        let moves = Planner.compareMoves(plan)
        let outcome = Planner.perform(moves[0]!, root: a)
        XCTAssertEqual(outcome.moved.count, 2)
        XCTAssertEqual(outcome.failed, [])
        XCTAssertTrue(outcome.moved.allSatisfy { $0.now.path.contains("/A/Duplicates/") })
        XCTAssertEqual(Set(Scanner.allFiles(in: a, skip: a.appendingPathComponent("Duplicates")).map(\.name)).count, 2)
    }

    func testCompareCanMoveExtrasToOneDestination() throws {
        let a = dir.appendingPathComponent("A"), b = dir.appendingPathComponent("B")
        let dest = dir.appendingPathComponent("Found")
        try FileManager.default.createDirectory(at: dest, withIntermediateDirectories: true)
        try write("x.mov", "video", in: a)
        try write("sub/x.mov", "video", in: b)
        try write("x.mov", "already here", in: dest)
        let plan = Planner.planCompare(folders: [a, b])
        XCTAssertTrue(Planner.sameDisk(a, dest))
        let moves = Planner.compareMoves(plan, destination: dest)
        let outcome = Planner.perform(moves[1]!, root: b)
        XCTAssertEqual(outcome.moved.count, 1)
        XCTAssertEqual(read(dest.appendingPathComponent("x.mov")), "already here")
        XCTAssertEqual(read(dest.appendingPathComponent("x (1).mov")), "video")
        XCTAssertEqual(read(a.appendingPathComponent("x.mov")), "video")
        _ = RunLog.undo(try XCTUnwrap(RunLog.latest(in: b)))
        XCTAssertEqual(read(b.appendingPathComponent("sub/x.mov")), "video")
        XCTAssertEqual(read(dest.appendingPathComponent("x.mov")), "already here")
    }

    func testLargeFileHashing() throws {
        // two 20 MB files that differ only in the middle must not be called copies
        var big = Data(count: 20 * 1024 * 1024)
        let one = dir.appendingPathComponent("one.bin"); try big.write(to: one)
        big[10 * 1024 * 1024] = 1
        let two = dir.appendingPathComponent("two.bin"); try big.write(to: two)
        let three = dir.appendingPathComponent("three.bin"); try big.write(to: three)
        let files = Scanner.looseFiles(in: dir)
        let found = Duplicates.groups(of: files)
        XCTAssertEqual(found.groups.count, 1)
        XCTAssertEqual(Set(found.groups[0].map(\.name)), ["two.bin", "three.bin"])
    }

    func testCopyVerifyRemoveCopiesChecksThenRemovesOriginal() throws {
        let src = try write("big.mov", "video")
        let target = dir.appendingPathComponent("elsewhere/big.mov")
        try FileManager.default.createDirectory(at: target.deletingLastPathComponent(), withIntermediateDirectories: true)
        try write("elsewhere/big.mov", "already here")
        let final = try FileOps.copyVerifyRemove(from: src, to: target)
        XCTAssertEqual(final.lastPathComponent, "big (1).mov")
        XCTAssertEqual(read(final), "video")
        XCTAssertEqual(read(target), "already here")
        XCTAssertFalse(FileOps.exists(src))
    }

    func testQueueGivesEachFolderItsOwnSubfolder() throws {
        let a = dir.appendingPathComponent("qa/Photos", isDirectory: true)
        let b = dir.appendingPathComponent("qb/Photos", isDirectory: true)
        let out = dir.appendingPathComponent("out", isDirectory: true)
        try FileManager.default.createDirectory(at: out, withIntermediateDirectories: true)
        try write("one.jpg", "1", in: a)
        try write("two.jpg", "2", in: b)
        var taken = Set<String>()
        let da = Planner.freeFolderName(in: out, name: Planner.safeFolderName(a), taken: &taken)
        let db = Planner.freeFolderName(in: out, name: Planner.safeFolderName(b), taken: &taken)
        XCTAssertEqual(da.lastPathComponent, "Photos")
        XCTAssertEqual(db.lastPathComponent, "Photos (2)")
        let oa = Planner.perform(Planner.retarget(Planner.planSort(folder: a), into: da), root: a, allowCopy: true)
        let ob = Planner.perform(Planner.retarget(Planner.planSort(folder: b), into: db), root: b, allowCopy: true)
        XCTAssertTrue(oa.failed.isEmpty && ob.failed.isEmpty)
        XCTAssertEqual(read(da.appendingPathComponent("Images/one.jpg")), "1")
        XCTAssertEqual(read(db.appendingPathComponent("Images/two.jpg")), "2")
        XCTAssertEqual(RunLog.undo(try XCTUnwrap(RunLog.latest(in: a))).back, 1)
        XCTAssertEqual(RunLog.undo(try XCTUnwrap(RunLog.latest(in: b))).back, 1)
        XCTAssertEqual(read(a.appendingPathComponent("one.jpg")), "1")
        XCTAssertEqual(read(b.appendingPathComponent("two.jpg")), "2")
    }

    // MARK: Include Subfolder Contents

    func testSubfoldersOnSortsEveryNestedFileFlatOnce() throws {
        try write("top.jpg", "t")
        try write("a/b/c/d/e/deep.jpg", "deep")
        try write("a/note.txt", "note")
        try write("a/b/song.mp3", "song")
        try write("z/sheet.xlsx", "sheet")
        try write("Images/existing.jpg", "already sorted")
        try write(".hidden/x.txt", "hidden folder")
        try write("a/.dot.txt", "dot")
        let secret = try write("a/secret.txt", "secret")
        XCTAssertEqual(chflags(secret.path, UInt32(UF_HIDDEN)), 0)
        try write("a/My.app/Contents/readme.txt", "inside an app")
        let before = snapshot(dir)
        XCTAssertEqual(Planner.planSort(folder: dir).moves.map(\.file.name), ["top.jpg"]) // off: loose files only
        let plan = Planner.planSort(folder: dir, includeSubfolders: true)
        XCTAssertEqual(Set(plan.moves.map(\.file.relativePath)), ["top.jpg", "a/b/c/d/e/deep.jpg", "a/note.txt", "a/b/song.mp3", "z/sheet.xlsx"])
        XCTAssertEqual(plan.moves.count, 5)
        XCTAssertEqual(plan.nestedCount, 4)
        XCTAssertEqual(Set(plan.moves.map(\.to.path)).count, 5)
        XCTAssertTrue(plan.moves.allSatisfy { $0.to.deletingLastPathComponent().path == dir.appendingPathComponent($0.category).path })
        let outcome = Planner.perform(plan.moves, root: dir)
        XCTAssertEqual(outcome.failed, [])
        XCTAssertTrue(there("Images/deep.jpg") && there("Images/existing.jpg"))
        XCTAssertTrue(there(".hidden/x.txt") && there("a/.dot.txt") && there("a/secret.txt") && there("a/My.app/Contents/readme.txt"))
        XCTAssertEqual(contents(before), contents(snapshot(dir)))
        XCTAssertEqual(Planner.planSort(folder: dir, includeSubfolders: true).moves.count, 0) // type folders aren't looked into
        XCTAssertEqual(RunLog.undo(try XCTUnwrap(RunLog.latest(in: dir))).back, 5)
        XCTAssertEqual(before, snapshot(dir))
    }

    func testNestedClashesAreNumberedAndCopiesFlagged() throws {
        try write("a/pic.png", "first picture")
        try write("z/pic.png", "another picture")
        try age(write("a/doc.pdf", "same document"), days: 9)
        try write("z/doc.pdf", "same document")
        try write("readme.txt", "loose")
        try write("q/readme.txt", "nested, different")
        let before = snapshot(dir)
        let plan = Planner.planSort(folder: dir, includeSubfolders: true)
        let to = Dictionary(uniqueKeysWithValues: plan.moves.map { ($0.file.relativePath, $0) })
        XCTAssertEqual(to["a/pic.png"]?.to.lastPathComponent, "pic.png")
        XCTAssertEqual(to["z/pic.png"]?.to.lastPathComponent, "pic (1).png")
        XCTAssertEqual(to["z/pic.png"]?.isDuplicate, false)
        XCTAssertEqual(to["z/doc.pdf"]?.to.lastPathComponent, "doc (1).pdf")
        XCTAssertEqual(to["z/doc.pdf"]?.copyOf?.path, dir.appendingPathComponent("a/doc.pdf").path)
        XCTAssertEqual(to["readme.txt"]?.to.lastPathComponent, "readme.txt") // the loose file keeps the plain name
        XCTAssertEqual(to["q/readme.txt"]?.to.lastPathComponent, "readme (1).txt")
        XCTAssertEqual(Planner.perform(plan.moves, root: dir).failed, [])
        XCTAssertEqual(contents(before), contents(snapshot(dir)))
        _ = RunLog.undo(try XCTUnwrap(RunLog.latest(in: dir)))
        XCTAssertEqual(before, snapshot(dir))
    }

    func testSourcesStaySeparateWithAnOutputFolder() throws {
        let a = try folder("sepA/Trips"), b = try folder("sepB/Trips"), out = try folder("out")
        try write("2023/beach.jpg", "beach", in: a)
        try write("Images/old.jpg", "a's own Images folder", in: a)
        try write("2024/beach.jpg", "beach", in: b) // same file in the other source: not a duplicate of it
        try write("x/y/b.txt", "b", in: b)
        var taken = Set<String>()
        let da = Planner.freeFolderName(in: out, name: "Trips", taken: &taken), db = Planner.freeFolderName(in: out, name: "Trips", taken: &taken)
        let pa = Planner.planSort(folder: a, includeSubfolders: true, destinationInside: false)
        let pb = Planner.planSort(folder: b, includeSubfolders: true, destinationInside: false)
        XCTAssertEqual([pa.moves.count, pb.moves.count], [2, 2])
        XCTAssertFalse((pa.moves + pb.moves).contains(where: \.isDuplicate))
        XCTAssertEqual(Planner.perform(Planner.retarget(pa, into: da), root: a, foldersRoot: out, allowCopy: true).failed, [])
        XCTAssertEqual(Planner.perform(Planner.retarget(pb, into: db), root: b, foldersRoot: out, allowCopy: true).failed, [])
        XCTAssertEqual(Set(snapshot(da).keys), ["Images/beach.jpg", "Images/old.jpg"])
        XCTAssertEqual(Set(snapshot(db).keys), ["Images/beach.jpg", "Documents/b.txt"])
        for s in [a, b] { _ = RunLog.undo(try XCTUnwrap(RunLog.latest(in: s))) }
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: out.path), []) // undo removes the folders Tidy made there
        XCTAssertTrue(there("2023/beach.jpg", in: a) && there("x/y/b.txt", in: b))
    }

    func testCompareWithSubfoldersOff() throws {
        try write("x.txt", "same"); try write("y.txt", "same"); try write("sub/x.txt", "same")
        XCTAssertEqual(Planner.planCompare(folders: [dir], includeSubfolders: false).sets.first?.copies.count, 2)
        XCTAssertEqual(Planner.planCompare(folders: [dir]).sets.first?.copies.count, 3)
    }

    func testDropInner() {
        let r = Planner.dropInner(["/a", "/a/b", "/c", "/ab"].map { URL(fileURLWithPath: $0) })
        XCTAssertEqual(r.kept.map(\.path), ["/a", "/c", "/ab"])
        XCTAssertEqual(r.left.map(\.path), ["/a/b"])
    }

    // MARK: Old folders

    func testOldFoldersRoundTrip() throws {
        try write("a.jpg", "a"); try write("Trip/b.jpg", "b"); try write("Trip/Sub/c.txt", "c")
        _ = try folder("Empty/Deeper")
        try write("Images/mine.jpg", "mine")
        try write("Old folders/Trip/old.txt", "from an earlier sort")
        try write(".hidden/x.txt", "hidden")
        try write("Some.app/Contents/x.txt", "an app")
        let before = snapshot(dir)
        let plan = Planner.planSort(folder: dir, includeSubfolders: true)
        XCTAssertEqual(plan.moves.count, 3)
        XCTAssertEqual(plan.oldFolders, 2)
        let outcome = Planner.perform(plan.moves, root: dir)
        XCTAssertEqual(outcome.failed, [])
        let r = Planner.moveOldFolders(in: dir, typeFoldersStay: true, log: outcome.logs.last)
        XCTAssertEqual(r.moved, 2); XCTAssertEqual(r.notes, [])
        XCTAssertTrue(there("Old folders/Trip (2)/Sub") && there("Old folders/Trip/old.txt") && there("Old folders/Empty/Deeper"))
        XCTAssertFalse(there("Trip") || there("Empty"))
        XCTAssertTrue(there("Images/mine.jpg") && there("Images/a.jpg") && there(".hidden/x.txt") && there("Some.app/Contents/x.txt"))
        XCTAssertEqual(contents(before), contents(snapshot(dir)))
        XCTAssertEqual(Planner.planSort(folder: dir, includeSubfolders: true).moves.count, 0) // the next sort skips Old folders
        let u = RunLog.undo(try XCTUnwrap(RunLog.latest(in: dir)))
        XCTAssertEqual([u.folders, u.foldersLeft, u.back, u.failed], [2, 0, 3, 0])
        XCTAssertEqual(before, snapshot(dir))
        XCTAssertTrue(there("Empty/Deeper"))
        XCTAssertFalse(there("Old folders/Trip (2)"))
    }

    func testOldFoldersWithOutputStayInTheOriginalFolder() throws {
        let s = try folder("src"), o = try folder("out")
        try write("Trip/b.jpg", "b", in: s); try write("Images/mine.jpg", "mine", in: s); try write("Keep/Inner/q.txt", "q", in: s)
        _ = try folder("src/Empty")
        let before = snapshot(s)
        let plan = Planner.planSort(folder: s, includeSubfolders: true, destinationInside: false)
        XCTAssertEqual(plan.oldFolders, 4)
        var taken = Set<String>()
        let dest = Planner.freeFolderName(in: o, name: "src", taken: &taken)
        let outcome = Planner.perform(Planner.retarget(plan, into: dest), root: s, foldersRoot: o, allowCopy: true)
        let r = Planner.moveOldFolders(in: s, typeFoldersStay: false, keepOut: [s.appendingPathComponent("Keep/Inner"), o], log: outcome.logs.last)
        XCTAssertEqual(r.moved, 3)
        XCTAssertTrue(there("Keep/Inner", in: s) && there("Old folders/Images", in: s) && there("Old folders/Empty", in: s))
        XCTAssertFalse(there("Old folders", in: dest))
        XCTAssertEqual(RunLog.undo(try XCTUnwrap(RunLog.latest(in: s))).folders, 3)
        XCTAssertEqual(before, snapshot(s))
        XCTAssertFalse(there("Old folders", in: s) || there("src", in: o))
    }

    func testOldFoldersLeavesWaitingAndLockedFoldersAlone() throws {
        let waiting = try write("Trip/b.jpg", "b")
        try write("Other/c.jpg", "c"); try write("Locked/x.txt", "x")
        let locked = dir.appendingPathComponent("Locked")
        XCTAssertEqual(chflags(locked.path, UInt32(UF_IMMUTABLE)), 0)
        defer { chflags(locked.path, 0) }
        let r = Planner.moveOldFolders(in: dir, typeFoldersStay: true, pending: [waiting])
        XCTAssertEqual(r.moved, 1)
        XCTAssertEqual(r.notes.count, 1)
        XCTAssertTrue(r.notes.first?.hasPrefix("Locked stayed where it was") ?? false, "\(r.notes)")
        XCTAssertTrue(there("Trip/b.jpg") && there("Locked/x.txt") && there("Old folders/Other/c.jpg"))
        XCTAssertEqual(RunLog.undo(try XCTUnwrap(r.log)).folders, 1)
        XCTAssertTrue(there("Other/c.jpg")); XCTAssertFalse(there("Old folders"))
    }

    func testOldFoldersNothingToDo() throws {
        try write("a.jpg", "a"); _ = try folder("Images")
        let r = Planner.moveOldFolders(in: dir, typeFoldersStay: true)
        XCTAssertEqual(r.moved, 0); XCTAssertNil(r.log)
        XCTAssertFalse(there("Old folders")); XCTAssertNil(RunLog.latest(in: dir))
    }

    // MARK: Skipped files, other drives, unplugging (with real disk images as the second drive)

    func testLockedFileIsSkippedThenMovesOnTryAgain() throws {
        let a = try write("a.txt", "a"); try write("b.txt", "b")
        XCTAssertEqual(chflags(a.path, UInt32(UF_IMMUTABLE)), 0)
        let plan = Planner.planSort(folder: dir)
        var o = Planner.perform(plan.moves, root: dir, allowCopy: true)
        chflags(a.path, 0)
        XCTAssertEqual([o.moved.count, o.failed.count, o.retry.count], [1, 1, 1])
        XCTAssertTrue(o.failed[0].hasPrefix("a.txt: It's locked"), o.failed[0])
        XCTAssertTrue(there("a.txt"))
        o.absorb(Planner.perform(o.retry, root: dir, allowCopy: true))
        XCTAssertEqual(o.moved.count, 2); XCTAssertFalse(o.hasPending); XCTAssertEqual(o.logs.count, 2)
        for log in o.logs { _ = RunLog.undo(log) }
        XCTAssertTrue(there("a.txt") && there("b.txt"))
    }

    @discardableResult func run(_ tool: String, _ args: [String]) -> Int32 { Updater.tool(tool, args) }

    /// A small real drive made from a disk image. Returns where it's mounted.
    func makeDrive(_ name: String, megabytes: Int = 40, fs: String = "APFS") throws -> URL {
        let image = dir.appendingPathComponent("\(name).dmg"), mount = URL(fileURLWithPath: "/Volumes/\(name)", isDirectory: true)
        XCTAssertEqual(run("/usr/bin/hdiutil", ["create", "-size", "\(megabytes)m", "-fs", fs, "-volname", name, image.path]), 0)
        XCTAssertEqual(run("/usr/bin/hdiutil", ["attach", image.path, "-nobrowse"]), 0)
        addTeardownBlock { Updater.tool("/usr/bin/hdiutil", ["detach", mount.path, "-force"]) }
        try XCTSkipUnless(FileOps.isFolder(mount), "couldn't make a second drive")
        return mount
    }

    func testMoveToAnotherDrive() throws {
        let drive = try makeDrive("TidyTestA\(getpid())")
        let src = dir.appendingPathComponent("src"), target = drive.appendingPathComponent("Videos/big.mov")
        let file = try write("big.mov", "video", in: src)
        try age(file, days: 100)
        let tag = "red".data(using: .utf8)!
        XCTAssertEqual(tag.withUnsafeBytes { setxattr(file.path, "com.example.tidytest", $0.baseAddress, tag.count, 0, 0) }, 0)
        let date = RunLog.modified(file)
        XCTAssertFalse(Planner.sameDisk(src, drive))
        XCTAssertThrowsError(try FileOps.moveNoReplace(from: file, to: drive.appendingPathComponent("big.mov")))
        XCTAssertThrowsError(try FileOps.moveOrCopy(from: file, to: drive.appendingPathComponent("big.mov"), allowCopy: false))
        XCTAssertTrue(there("big.mov", in: src)); XCTAssertFalse(there("big.mov", in: drive))
        let item = try XCTUnwrap(Scanner.item(for: file, root: 0, relative: "big.mov"))
        let o = Planner.perform([PlannedMove(file: item, to: target, category: "Videos", copyOf: nil)], root: src, foldersRoot: drive, allowCopy: true)
        XCTAssertEqual(o.failed, []); XCTAssertEqual(o.moved.count, 1)
        XCTAssertEqual(read(target), "video"); XCTAssertFalse(FileOps.exists(file))
        XCTAssertEqual(getxattr(target.path, "com.example.tidytest", nil, 0, 0, 0), tag.count) // tags come along
        XCTAssertEqual(RunLog.modified(target).timeIntervalSince(date), 0, accuracy: 1)
        XCTAssertEqual(RunLog.undo(try XCTUnwrap(RunLog.latest(in: src))).back, 1)
        XCTAssertEqual(read(file), "video"); XCTAssertFalse(there("Videos", in: drive))
        XCTAssertFalse(snapshot(drive).keys.contains { $0.hasSuffix(".tidypart") })
    }

    func testMoveToAnExFATDrive() throws {
        let drive = try makeDrive("TIDYX\(getpid() % 100000)", fs: "ExFAT")
        let file = try write("photo.jpg", "photo"); try write("two.jpg", "2")
        try write("photo.jpg", "already there", in: drive)
        let final = try FileOps.moveOrCopy(from: file, to: drive.appendingPathComponent("photo.jpg"), allowCopy: true)
        XCTAssertEqual(final.lastPathComponent, "photo (1).jpg")
        XCTAssertEqual(read(final), "photo"); XCTAssertEqual(read(drive.appendingPathComponent("photo.jpg")), "already there")
        XCTAssertFalse(FileOps.exists(file))
        // sorting inside an exFAT drive, and undoing it
        try write("n.txt", "n", in: drive); try write("Trip/m.txt", "m", in: drive)
        let before = Set(snapshot(drive).keys.filter { !$0.contains("._") && !$0.hasPrefix(".") })
        let o = Planner.perform(Planner.planSort(folder: drive, includeSubfolders: true).moves, root: drive)
        XCTAssertEqual(o.failed, [])
        XCTAssertEqual(Planner.moveOldFolders(in: drive, typeFoldersStay: true, log: o.logs.last).moved, 1)
        XCTAssertTrue(there("Documents/n.txt", in: drive) && there("Documents/m.txt", in: drive) && there("Old folders/Trip", in: drive))
        let u = RunLog.undo(try XCTUnwrap(RunLog.latest(in: drive)))
        XCTAssertEqual([u.failed, u.foldersLeft, u.missing], [0, 0, 0])
        XCTAssertEqual(before, Set(snapshot(drive).keys.filter { !$0.contains("._") && !$0.hasPrefix(".") }))
    }

    func testUnpluggingPartWayKeepsEveryOriginal() throws {
        let name = "TidyTestB\(getpid())"
        let drive = try makeDrive(name)
        let src = dir.appendingPathComponent("src")
        for i in 1...6 { try write("f\(i).txt", "file \(i)", in: src) }
        let before = snapshot(src)
        var moves = Planner.retarget(Planner.planSort(folder: src), into: drive.appendingPathComponent("Out"))
        // pulled out after the third file
        var o = Planner.perform(moves, root: src, foldersRoot: drive, allowCopy: true) { done, _ in
            if done == 3 { XCTAssertEqual(self.run("/usr/bin/hdiutil", ["detach", drive.path, "-force"]), 0) }
        }
        XCTAssertTrue(o.interrupted); XCTAssertEqual(o.missing, name)
        XCTAssertEqual([o.moved.count, o.remaining.count, o.failed.count], [3, 3, 0])
        XCTAssertEqual(snapshot(src).count, 3) // every file that didn't make it is still here
        XCTAssertEqual(FileOps.missingRoot(drive.appendingPathComponent("Out")), name)
        XCTAssertEqual(RunLog.missingRoots(o.logs[0]), [name])
        // still unplugged: nothing starts, nothing is lost
        XCTAssertEqual(Planner.perform(o.remaining, root: src, foldersRoot: drive, allowCopy: true).remaining.count, 3)
        // plugged back in: Continue finishes, Undo brings everything home
        XCTAssertEqual(run("/usr/bin/hdiutil", ["attach", dir.appendingPathComponent("\(name).dmg").path, "-nobrowse"]), 0)
        moves = o.remaining
        o.absorb(Planner.perform(moves, root: src, foldersRoot: drive, allowCopy: true))
        XCTAssertEqual(o.moved.count, 6); XCTAssertFalse(o.interrupted || o.hasPending)
        XCTAssertEqual(snapshot(drive.appendingPathComponent("Out")).count, 6)
        for log in o.logs { XCTAssertEqual(RunLog.missingRoots(log), []); XCTAssertEqual(RunLog.undo(log).failed, 0) }
        XCTAssertEqual(before, snapshot(src))
    }

    func testFileBeingWrittenIsNotCopiedAway() throws {
        let drive = try makeDrive("TidyTestC\(getpid())")
        let file = try write("rec.mov", "recording")
        XCTAssertFalse(FileOps.isBeingChanged(file))
        let writer = try FileHandle(forWritingTo: file)
        XCTAssertTrue(FileOps.isBeingChanged(file))
        XCTAssertThrowsError(try FileOps.moveOrCopy(from: file, to: drive.appendingPathComponent("rec.mov"), allowCopy: true)) {
            guard case MoveError.inUse = $0 else { return XCTFail("\($0)") }
        }
        XCTAssertTrue(FileOps.exists(file)); XCTAssertFalse(there("rec.mov", in: drive))
        try writer.close()
        XCTAssertNoThrow(try FileOps.moveOrCopy(from: file, to: drive.appendingPathComponent("rec.mov"), allowCopy: true))
    }

    func testSpaceCheck() throws {
        let drive = try makeDrive("TidyTestD\(getpid())")
        let file = try write("a.txt", "a")
        func plan(_ size: Int64, _ to: URL) -> [PlannedMove] { [PlannedMove(file: FileItem(url: file, size: size, modified: Date()), to: to, category: "Others", copyOf: nil)] }
        XCTAssertNil(Planner.spaceShortfall(plan(.max / 4, dir.appendingPathComponent("Others/a.txt")))) // same drive needs no room
        XCTAssertNil(Planner.spaceShortfall(plan(10, drive.appendingPathComponent("New/a.txt"))))
        let short = try XCTUnwrap(Planner.spaceShortfall(plan(500_000_000, drive.appendingPathComponent("New/a.txt"))))
        XCTAssertGreaterThan(short.needed, short.free); XCTAssertEqual(short.place, drive.lastPathComponent)
    }

    func testMissingRootLeavesOrdinaryPathsAlone() {
        XCTAssertNil(FileOps.missingRoot(dir)); XCTAssertNil(FileOps.missingRoot(URL(fileURLWithPath: "/Users/x/gone")))
        XCTAssertEqual(FileOps.missingRoot(URL(fileURLWithPath: "/Volumes/Not Here/x")), "Not Here")
    }

    // MARK: Updates

    func testVersions() {
        XCTAssertEqual(Version("v1.5.0"), Version(1, 5, 0)); XCTAssertEqual(Version("v2.0"), Version(2, 0, 0))
        XCTAssertTrue(Version("1.10.2")! > Version("1.9.9")!)
        for junk in ["latest", "", "1.2.3.4", "v1.x", "1..2", "1.-2"] { XCTAssertNil(Version(junk), junk) }
    }

    func testFindLatestOnlyLooksAtMacReleases() throws {
        let sha = String(repeating: "0", count: 64)
        let json = "[" + [FakeGitHub.releaseJSON(tag: "v1.3.0", url: "u/1.3", size: 10),
                          FakeGitHub.releaseJSON(tag: "v1.6.0", url: "u/1.6", size: 20, sha: sha),
                          FakeGitHub.releaseJSON(tag: "v1.9.0", url: "u/win", size: 30, asset: "Tidy.exe"),
                          FakeGitHub.releaseJSON(tag: "v2.0.0", url: "u/draft", size: 40, draft: true),
                          FakeGitHub.releaseJSON(tag: "v2.1.0", url: "u/pre", size: 50, pre: true),
                          FakeGitHub.releaseJSON(tag: "v1.5.0", url: "u/1.5", size: 60)].joined(separator: ",") + "]"
        let r = try XCTUnwrap(Updater.findLatest(Data(json.utf8)))
        XCTAssertEqual(r.version, Version(1, 6, 0)); XCTAssertEqual(r.downloadURL, "u/1.6"); XCTAssertEqual(r.size, 20); XCTAssertEqual(r.sha256, sha)
        XCTAssertNil(try Updater.findLatest(Data("[]".utf8)))
        XCTAssertThrowsError(try Updater.findLatest(Data("not json".utf8)))
    }

    func message(_ body: () throws -> Void) -> String { do { try body(); return "no error" } catch { return error.localizedDescription } }

    func testCheckOnlineAndNotes() throws {
        Updater.testProtocol = FakeGitHub.self
        defer { Updater.testProtocol = nil; FakeGitHub.online = true }
        FakeGitHub.handler = { _ in (200, Data(("[" + FakeGitHub.releaseJSON(tag: "v9.9.9", url: "x", size: 5) + "]").utf8)) }
        XCTAssertEqual(try Updater.checkOnline()?.version, Version(9, 9, 9))
        FakeGitHub.handler = { _ in (500, Data()) }
        XCTAssertTrue(message { _ = try Updater.checkOnline() }.contains("500"))
        FakeGitHub.handler = { _ in (403, Data()) }
        XCTAssertTrue(message { _ = try Updater.checkOnline() }.contains("limiting"))
        FakeGitHub.online = false
        XCTAssertTrue(message { _ = try Updater.checkOnline() }.contains("Couldn't reach"))
        FakeGitHub.online = true
        var asked = ""
        FakeGitHub.handler = { asked = $0.path; return (200, Data("## 1.8.0\n- Eight\n".utf8)) }
        let notes = try Updater.fetchNotes(ReleaseInfo(version: Version(1, 8, 0), tag: "v1.8.0", downloadURL: "", size: 0))
        XCTAssertEqual(asked, "/offclmmt29/Tidy/v1.8.0/Resources/CHANGELOG.txt")
        XCTAssertEqual(Updater.parseChangelog(notes).first?.lines, ["Eight"])
    }

    func testChangelog() throws {
        let all = Updater.parseChangelog("## 1.7.0\n- Seven\n- Seven b\n## 1.6.0\r\n- Six\nnot a change\n## 1.5.0\n- Five\n## junk\n- ignored\n## 1.4.0\n- Four\n")
        XCTAssertEqual(all.map(\.lines), [["Seven", "Seven b"], ["Six"], ["Five"], ["Four"]])
        XCTAssertEqual(Updater.changes(all, after: Version(1, 4, 0), upTo: Version(1, 7, 0)).map(\.version.description), ["1.7.0", "1.6.0", "1.5.0"])
        XCTAssertEqual(Updater.changes(all, after: Version(1, 7, 0), upTo: Version(1, 7, 0)).count, 0)
        XCTAssertEqual(Updater.parseChangelog("").count, 0)
        let repo = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        let shipped = Updater.parseChangelog(try String(contentsOf: repo.appendingPathComponent("Resources/CHANGELOG.txt"), encoding: .utf8))
        let version = try XCTUnwrap(Version(String(contentsOf: repo.appendingPathComponent("VERSION"), encoding: .utf8)))
        XCTAssertTrue(shipped.contains { $0.version == version && !$0.lines.isEmpty }, "Resources/CHANGELOG.txt has nothing about \(version)")
    }

    /// A pretend Tidy.app (a tiny signed program), and a .dmg with it inside.
    func makeApp(_ rel: String, version: String, id: String = "app.tidy.mac") throws -> URL {
        let app = dir.appendingPathComponent(rel, isDirectory: true)
        let macOS = app.appendingPathComponent("Contents/MacOS")
        try FileManager.default.createDirectory(at: macOS, withIntermediateDirectories: true)
        try FileManager.default.copyItem(at: URL(fileURLWithPath: "/usr/bin/true"), to: macOS.appendingPathComponent("Tidy"))
        let plist: [String: Any] = ["CFBundleIdentifier": id, "CFBundleShortVersionString": version, "CFBundleExecutable": "Tidy", "CFBundlePackageType": "APPL"]
        try PropertyListSerialization.data(fromPropertyList: plist, format: .xml, options: 0).write(to: app.appendingPathComponent("Contents/Info.plist"))
        XCTAssertEqual(run("/usr/bin/codesign", ["--force", "--sign", "-", app.path]), 0)
        return app
    }
    func makeDMG(_ folder: String) throws -> Data {
        let dmg = dir.appendingPathComponent(folder + "-made.dmg")
        XCTAssertEqual(run("/usr/bin/hdiutil", ["create", "-volname", "Tidy", "-srcfolder", dir.appendingPathComponent(folder).path, "-ov", "-format", "UDZO", dmg.path]), 0)
        return try Data(contentsOf: dmg)
    }

    func testDownloadIsCheckedBeforeItIsAccepted() throws {
        _ = try makeApp("good/Tidy.app", version: "2.0.0"); _ = try makeApp("other/Tidy.app", version: "2.0.0", id: "com.example.other")
        let broken = try makeApp("broken/Tidy.app", version: "2.0.0")
        try Data("tampered".utf8).write(to: broken.appendingPathComponent("Contents/MacOS/Tidy"))
        _ = try write("empty/readme.txt", "no app here")
        let files = try ["good": makeDMG("good"), "other": makeDMG("other"), "broken": makeDMG("broken"), "empty": makeDMG("empty"), "text": Data("not a disk image".utf8)]
        let oldPrefix = Updater.trustedPrefix
        Updater.testProtocol = FakeGitHub.self
        Updater.trustedPrefix = "https://github.test/dl/"
        defer { Updater.testProtocol = nil; Updater.trustedPrefix = oldPrefix }
        FakeGitHub.handler = { url in files[url.lastPathComponent].map { (200, $0) } ?? (404, Data()) }
        let into = dir.appendingPathComponent("downloads")
        func release(_ name: String, _ v: Version = Version(2, 0, 0), size: Int? = nil, sha: String? = nil) -> ReleaseInfo {
            ReleaseInfo(version: v, tag: "v\(v)", downloadURL: "https://github.test/dl/\(name)", size: Int64(size ?? files[name]?.count ?? 0), sha256: sha)
        }
        let whole = dir.appendingPathComponent("good-made.dmg")
        var last = 0.0
        let app = try Updater.download(release("good", sha: Duplicates.fullHash(whole)), into: into) { last = $0 }
        XCTAssertEqual(Updater.version(of: app), Version(2, 0, 0)); XCTAssertEqual(last, 1, accuracy: 0.01)
        try FileManager.default.removeItem(at: app)

        func refused(_ r: ReleaseInfo, _ expected: String, line: UInt = #line) {
            let m = message { _ = try Updater.download(r, into: into) }
            XCTAssertTrue(m.contains(expected), "expected '\(expected)', got: \(m)", line: line)
            XCTAssertEqual((try? FileManager.default.contentsOfDirectory(atPath: into.path)) ?? [], [], "a refused download must be deleted", line: line)
        }
        refused(release("good", size: 5), "wrong size")
        refused(release("good", sha: String(repeating: "0", count: 64)), "checksum")
        refused(release("good", Version(3, 0, 0)), "not 3.0.0")
        refused(release("other"), "isn't Tidy")
        refused(release("broken"), "damaged")
        refused(release("empty"), "no Tidy app")
        refused(release("text"), "isn't a disk image")
        refused(release("gone"), "404")
        var evil = release("good"); evil.downloadURL = "https://evil.example/good"
        refused(evil, "isn't from the Tidy releases")
        XCTAssertTrue(message { _ = try Updater.download(release("good"), into: into, cancelled: { true }) }.contains("Cancelled"))
    }

    func testSwapReplacesTheAppOrChangesNothing() throws {
        let installed = try makeApp("Apps/Tidy.app", version: "1.0.0"), newer = try makeApp("dl/unpacked", version: "2.0.0")
        try Updater.swap(newer, into: installed)
        XCTAssertEqual(Updater.version(of: installed), Version(2, 0, 0))
        XCTAssertEqual(Updater.version(of: Updater.previous(installed)), Version(1, 0, 0))
        XCTAssertEqual(run("/usr/bin/codesign", ["--verify", "--deep", "--strict", installed.path]), 0)
        Updater.cleanupOld(installed)
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: installed.deletingLastPathComponent().path), ["Tidy.app"])
        // nothing to install: the app stays exactly as it was
        XCTAssertTrue(message { try Updater.swap(dir.appendingPathComponent("nothing"), into: installed) }.contains("missing"))
        XCTAssertEqual(Updater.version(of: installed), Version(2, 0, 0))
        // a folder this account can't change
        let apps = installed.deletingLastPathComponent()
        chmod(apps.path, 0o555); defer { chmod(apps.path, 0o755) }
        XCTAssertTrue(message { try Updater.swap(newer, into: installed) }.contains("can't change"))
        XCTAssertEqual(Updater.version(of: installed), Version(2, 0, 0))
        XCTAssertNotNil(Updater.placeProblem(URL(fileURLWithPath: "/private/var/folders/x/AppTranslocation/1/d/Tidy.app")))
    }
}
