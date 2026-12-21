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

        let plan = Planner.planSort(folder: dir, deep: false)
        let byName = Dictionary(uniqueKeysWithValues: plan.moves.map { ($0.file.name, $0) })
        XCTAssertEqual(byName["Poster.psd"]?.category, "Adobe Files")
        XCTAssertEqual(byName["Logo.ai"]?.category, "Adobe Files")
        XCTAssertEqual(byName["weird.xyz"]?.category, "Others")
        XCTAssertEqual(byName["new.png"]?.category, "Duplicates")
        XCTAssertNil(byName[".hidden"])
        XCTAssertNil(byName["inner.txt"])
        let songs = [byName["song.mp3"]!, byName["song copy.mp3"]!]
        XCTAssertEqual(songs.filter { $0.category == "Duplicates" }.count, 1)
        XCTAssertEqual(songs.filter { $0.category == "Audio" }.count, 1)

        let outcome = Planner.perform(plan.moves, root: dir)
        XCTAssertEqual(outcome.failed, [])
        XCTAssertEqual(outcome.moved.count, plan.moves.count)
        XCTAssertEqual(read(dir.appendingPathComponent("Adobe Files/Poster.psd")), "psd")
        XCTAssertEqual(read(dir.appendingPathComponent("Others/weird.xyz")), "?")
        XCTAssertEqual(read(dir.appendingPathComponent(".hidden")), "secret")

        let log = try XCTUnwrap(RunLog.latest(in: dir))
        let result = RunLog.undo(log)
        XCTAssertEqual(result.back, plan.moves.count)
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
        let plan = Planner.planSort(folder: dir, deep: false, separateDuplicates: false)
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
        let plan = Planner.planSort(folder: dir, deep: false, separateDuplicates: false)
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
        let plan = Planner.planSort(folder: dir, deep: false)
        _ = Planner.perform(plan.moves, root: dir)
        try write("a.txt", "someone else") // a new file now sits where the old one was
        _ = RunLog.undo(try XCTUnwrap(RunLog.latest(in: dir)))
        XCTAssertEqual(read(dir.appendingPathComponent("a.txt")), "someone else")
        XCTAssertEqual(read(dir.appendingPathComponent("a (1).txt")), "first")
    }

    func testDeepFindsCopiesInSubfolders() throws {
        try write("Trip/IMG_1.jpg", "photo")
        try write("Backup/IMG_1.jpg", "photo")
        try write("Backup/other.jpg", "different")
        let plan = Planner.planSort(folder: dir, deep: true)
        XCTAssertEqual(plan.moves.count, 1)
        XCTAssertEqual(plan.moves[0].category, "Duplicates")
        XCTAssertTrue(plan.moves[0].to.path.hasSuffix("/Duplicates/" + plan.moves[0].file.relativePath))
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
        let oa = Planner.perform(Planner.retarget(Planner.planSort(folder: a, deep: false, separateDuplicates: false), into: da), root: a, allowCopy: true)
        let ob = Planner.perform(Planner.retarget(Planner.planSort(folder: b, deep: false, separateDuplicates: false), into: db), root: b, allowCopy: true)
        XCTAssertTrue(oa.failed.isEmpty && ob.failed.isEmpty)
        XCTAssertEqual(read(da.appendingPathComponent("Images/one.jpg")), "1")
        XCTAssertEqual(read(db.appendingPathComponent("Images/two.jpg")), "2")
        XCTAssertEqual(RunLog.undo(try XCTUnwrap(RunLog.latest(in: a))).back, 1)
        XCTAssertEqual(RunLog.undo(try XCTUnwrap(RunLog.latest(in: b))).back, 1)
        XCTAssertEqual(read(a.appendingPathComponent("one.jpg")), "1")
        XCTAssertEqual(read(b.appendingPathComponent("two.jpg")), "2")
    }
}
