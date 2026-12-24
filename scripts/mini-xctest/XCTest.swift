@_exported import Foundation

// The few parts of Apple's XCTest that Tidy's safety tests use, for Macs that have only the free
// Command Line Tools (XCTest itself comes with the full Xcode). See scripts/test-without-xcode.sh.

public nonisolated(unsafe) var failures = 0
public struct XCTSkip: Error { public let why: String }
struct Unwrapped: Error {}

private func fail(_ what: String, _ note: String, _ file: StaticString, _ line: UInt) {
    failures += 1
    print("\(("\(file)" as NSString).lastPathComponent):\(line): error: \(what) \(note)")
}
private func check(_ name: String, _ note: () -> String, _ file: StaticString, _ line: UInt, _ body: () throws -> String?) {
    do { if let bad = try body() { fail("\(name): \(bad)", note(), file, line) } } catch { fail("\(name) threw \(error)", note(), file, line) }
}

public func XCTFail(_ note: String = "", file: StaticString = #filePath, line: UInt = #line) { fail("XCTFail", note, file, line) }
public func XCTAssertTrue(_ e: @autoclosure () throws -> Bool, _ note: @autoclosure () -> String = "", file: StaticString = #filePath, line: UInt = #line) {
    check("XCTAssertTrue", note, file, line) { try e() ? nil : "was false" }
}
public func XCTAssertFalse(_ e: @autoclosure () throws -> Bool, _ note: @autoclosure () -> String = "", file: StaticString = #filePath, line: UInt = #line) {
    check("XCTAssertFalse", note, file, line) { try e() ? "was true" : nil }
}
public func XCTAssertEqual<T: Equatable>(_ a: @autoclosure () throws -> T, _ b: @autoclosure () throws -> T, _ note: @autoclosure () -> String = "", file: StaticString = #filePath, line: UInt = #line) {
    check("XCTAssertEqual", note, file, line) { let x = try a(), y = try b(); return x == y ? nil : "\(x) is not \(y)" }
}
public func XCTAssertEqual<T: FloatingPoint>(_ a: @autoclosure () throws -> T, _ b: @autoclosure () throws -> T, accuracy: T, _ note: @autoclosure () -> String = "", file: StaticString = #filePath, line: UInt = #line) {
    check("XCTAssertEqual", note, file, line) { let x = try a(), y = try b(); return abs(x - y) <= accuracy ? nil : "\(x) is not \(y)" }
}
public func XCTAssertNotEqual<T: Equatable>(_ a: @autoclosure () throws -> T, _ b: @autoclosure () throws -> T, _ note: @autoclosure () -> String = "", file: StaticString = #filePath, line: UInt = #line) {
    check("XCTAssertNotEqual", note, file, line) { let x = try a(), y = try b(); return x != y ? nil : "both are \(x)" }
}
public func XCTAssertGreaterThan<T: Comparable>(_ a: @autoclosure () throws -> T, _ b: @autoclosure () throws -> T, _ note: @autoclosure () -> String = "", file: StaticString = #filePath, line: UInt = #line) {
    check("XCTAssertGreaterThan", note, file, line) { let x = try a(), y = try b(); return x > y ? nil : "\(x) is not more than \(y)" }
}
public func XCTAssertNil(_ e: @autoclosure () throws -> Any?, _ note: @autoclosure () -> String = "", file: StaticString = #filePath, line: UInt = #line) {
    check("XCTAssertNil", note, file, line) { try e().map { "was \($0)" } }
}
public func XCTAssertNotNil(_ e: @autoclosure () throws -> Any?, _ note: @autoclosure () -> String = "", file: StaticString = #filePath, line: UInt = #line) {
    check("XCTAssertNotNil", note, file, line) { try e() == nil ? "was nil" : nil }
}
public func XCTAssertThrowsError<T>(_ e: @autoclosure () throws -> T, _ note: @autoclosure () -> String = "", file: StaticString = #filePath, line: UInt = #line, _ handler: (Error) -> Void = { _ in }) {
    do { _ = try e() } catch { handler(error); return }
    fail("XCTAssertThrowsError: nothing was thrown", note(), file, line)
}
public func XCTAssertNoThrow<T>(_ e: @autoclosure () throws -> T, _ note: @autoclosure () -> String = "", file: StaticString = #filePath, line: UInt = #line) {
    check("XCTAssertNoThrow", note, file, line) { _ = try e(); return nil }
}
public func XCTUnwrap<T>(_ e: @autoclosure () throws -> T?, _ note: @autoclosure () -> String = "", file: StaticString = #filePath, line: UInt = #line) throws -> T {
    if let v = try e() { return v }
    fail("XCTUnwrap: was nil", note(), file, line)
    throw Unwrapped()
}
public func XCTSkipUnless(_ e: @autoclosure () throws -> Bool, _ note: @autoclosure () -> String = "", file: StaticString = #filePath, line: UInt = #line) throws {
    if try !e() { throw XCTSkip(why: note()) }
}

open class XCTestCase {
    private var blocks: [() -> Void] = []
    public required init() {}
    open func setUpWithError() throws {}
    open func tearDownWithError() throws {}
    public func addTeardownBlock(_ block: @escaping () -> Void) { blocks.append(block) }

    /// Runs each test on a fresh copy of the class, like XCTest does. Returns the exit code.
    public static func runAll<T: XCTestCase>(_ tests: [(String, (T) -> () throws -> Void)]) -> Int32 {
        var bad: [String] = [], skipped: [String] = []
        for (name, test) in tests {
            let before = failures, start = Date(), t = T()
            do {
                try t.setUpWithError()
                try test(t)()
            } catch let s as XCTSkip { skipped.append(name); print("\(name) skipped: \(s.why)") }
            catch is Unwrapped {} catch { failures += 1; print("\(name): error: threw \(error)") }
            for b in t.blocks.reversed() { b() }
            try? t.tearDownWithError()
            if failures > before { bad.append(name) }
            print("\(failures > before ? "FAILED" : "ok    ") \(name) (\(String(format: "%.2f", Date().timeIntervalSince(start))) s)")
        }
        print("TESTS: \(tests.count - bad.count - skipped.count) passed, \(bad.count) failed, \(skipped.count) skipped \(bad.joined(separator: " "))")
        return bad.isEmpty ? 0 : 1
    }
}
