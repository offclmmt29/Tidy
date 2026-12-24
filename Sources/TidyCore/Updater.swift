import Foundation
import CryptoKit

/// A version number like 1.7.0.
public struct Version: Comparable, Hashable, Sendable, CustomStringConvertible {
    public let major: Int, minor: Int, patch: Int
    public init(_ major: Int, _ minor: Int, _ patch: Int) { self.major = major; self.minor = minor; self.patch = patch }

    /// "v1.5.0", "1.5.0" or "1.5" to a version; nil for anything else.
    public init?(_ text: String) {
        var t = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if t.first == "v" || t.first == "V" { t.removeFirst() }
        let parts = t.split(separator: ".", omittingEmptySubsequences: false)
        guard (2...3).contains(parts.count) else { return nil }
        let nums = parts.compactMap { p in p.allSatisfy { $0.isASCII && $0.isNumber } ? Int(p) : nil }
        guard nums.count == parts.count else { return nil }
        self.init(nums[0], nums[1], nums.count > 2 ? nums[2] : 0)
    }

    public static func < (a: Version, b: Version) -> Bool { (a.major, a.minor, a.patch) < (b.major, b.minor, b.patch) }
    public var description: String { "\(major).\(minor).\(patch)" }
}

/// One Mac release that can be installed.
public struct ReleaseInfo: Sendable {
    public var version: Version
    public var tag: String
    public var downloadURL: String
    public var size: Int64
    public var sha256: String? // lower-case hex, or nil when GitHub didn't list one
    public init(version: Version, tag: String, downloadURL: String, size: Int64, sha256: String? = nil) {
        self.version = version; self.tag = tag; self.downloadURL = downloadURL; self.size = size; self.sha256 = sha256
    }
}

/// What changed in one version, in plain words (one line each).
public struct ChangeEntry: Sendable, Equatable {
    public let version: Version
    public var lines: [String] = []
}

/// A problem with the update whose text can be shown to the person as it is.
public struct UpdateError: Error, LocalizedError, Equatable {
    public let message: String
    public init(_ message: String) { self.message = message }
    public var errorDescription: String? { message }
}

/// Finds a newer Tidy.dmg on GitHub, downloads it, checks it, and swaps the Tidy.app inside it in for
/// the running one. Nothing here runs by itself: Settings calls it only when a button is clicked.
/// It never touches the Windows Tidy.exe: releases without a Tidy.dmg are skipped.
public enum Updater {
    public nonisolated(unsafe) static var apiURL = "https://api.github.com/repos/offclmmt29/Tidy/releases?per_page=30"
    /// The only place a download may come from. Tests point it somewhere else.
    public nonisolated(unsafe) static var trustedPrefix = "https://github.com/offclmmt29/Tidy/releases/download/"
    /// Where the list of changes for a release is read from. {tag} is the release's tag.
    public nonisolated(unsafe) static var notesURL = "https://raw.githubusercontent.com/offclmmt29/Tidy/{tag}/Resources/CHANGELOG.txt"
    /// Tests answer the web requests themselves through this.
    public nonisolated(unsafe) static var testProtocol: AnyClass?
    /// Only the tests set this, to pretend an older version is running.
    public nonisolated(unsafe) static var currentOverride: Version?
    public static let assetName = "Tidy.dmg"
    public static let bundleID = "app.tidy.mac"

    /// The version that is running, read once, before an update can replace the file.
    public static let running = version(of: Bundle.main.bundleURL) ?? Version(0, 0, 0)
    public static var current: Version { currentOverride ?? running }

    /// The version and identifier written inside an app. Read from the file, never cached.
    static func info(of app: URL) -> (id: String?, version: String?) {
        guard let data = try? Data(contentsOf: app.appendingPathComponent("Contents/Info.plist")),
              let plist = (try? PropertyListSerialization.propertyList(from: data, format: nil)) as? [String: Any] else { return (nil, nil) }
        return (plist["CFBundleIdentifier"] as? String, plist["CFBundleShortVersionString"] as? String)
    }
    public static func version(of app: URL) -> Version? { info(of: app).version.flatMap { Version($0) } }

    // MARK: Looking for a newer release

    private struct Release: Decodable {
        struct Asset: Decodable { let name: String; let size: Int64?; let browser_download_url: String?; let digest: String? }
        let tag_name: String?
        let draft: Bool?
        let prerelease: Bool?
        let assets: [Asset]?
    }

    /// Reads GitHub's list of releases and returns the newest one that has a Tidy.dmg (Windows-only releases are skipped).
    public static func findLatest(_ json: Data) throws -> ReleaseInfo? {
        guard let list = try? JSONDecoder().decode([Release].self, from: json) else { throw UpdateError("GitHub's answer wasn't readable.") }
        var best: ReleaseInfo?
        for r in list where r.draft != true && r.prerelease != true {
            guard let tag = r.tag_name, let v = Version(tag),
                  let asset = r.assets?.first(where: { $0.name == assetName }), let url = asset.browser_download_url else { continue }
            let sha = asset.digest.flatMap { $0.lowercased().hasPrefix("sha256:") ? String($0.dropFirst(7)).lowercased() : nil }
            if best == nil || v > best!.version { best = ReleaseInfo(version: v, tag: tag, downloadURL: url, size: asset.size ?? 0, sha256: sha) }
        }
        return best
    }

    /// Asks GitHub. Returns the newest release with a Tidy.dmg, or nil if there is none.
    public static func checkOnline() throws -> ReleaseInfo? {
        try findLatest(get(apiURL, accept: "application/vnd.github+json"))
    }

    // MARK: What changed

    /// Reads the changes file: "## 1.7.0" starts a version, each "- " line under it is one change.
    public static func parseChangelog(_ text: String) -> [ChangeEntry] {
        var all: [ChangeEntry] = []
        var open = false
        for raw in text.split(whereSeparator: \.isNewline) {
            let line = raw.trimmingCharacters(in: .whitespaces)
            if line.hasPrefix("##") {
                let v = Version(String(line.dropFirst(2)))
                open = v != nil
                if let v { all.append(ChangeEntry(version: v)) }
            } else if open, line.hasPrefix("- "), line.count > 2 {
                all[all.count - 1].lines.append(line.dropFirst(2).trimmingCharacters(in: .whitespaces))
            }
        }
        return all
    }

    /// The changes in every version after `after`, up to and including `upTo`, newest first (so skipped versions are all listed).
    public static func changes(_ all: [ChangeEntry], after: Version, upTo: Version) -> [ChangeEntry] {
        all.filter { $0.version > after && $0.version <= upTo }.sorted { $0.version > $1.version }
    }

    /// The changes file that came inside this Tidy (works without internet).
    public static func embeddedNotes() -> String {
        Bundle.main.url(forResource: "CHANGELOG", withExtension: "txt").flatMap { try? String(contentsOf: $0, encoding: .utf8) } ?? ""
    }

    /// Downloads the list of changes as it was at this release. Only read as text, never run.
    public static func fetchNotes(_ release: ReleaseInfo) throws -> String {
        let data = try get(notesURL.replacingOccurrences(of: "{tag}", with: release.tag))
        return String(decoding: data.prefix(200_000), as: UTF8.self)
    }

    // MARK: The web

    private static func session(_ delegate: URLSessionDelegate? = nil) -> URLSession {
        let c = URLSessionConfiguration.ephemeral // no cookies, nothing kept
        c.timeoutIntervalForRequest = 30
        c.httpAdditionalHeaders = ["User-Agent": "Tidy-Updater"]
        if let testProtocol { c.protocolClasses = [testProtocol] }
        return URLSession(configuration: c, delegate: delegate, delegateQueue: nil)
    }

    static func problem(status: Int) -> UpdateError {
        if status == 403 || status == 429 { return UpdateError("GitHub is limiting requests right now. Try again in a little while.") }
        return UpdateError("GitHub answered with an error (\(status)). Try again in a little while.")
    }
    static let offline = UpdateError("Couldn't reach GitHub. Check your internet connection and try again.")

    private static func get(_ address: String, accept: String? = nil) throws -> Data {
        guard let url = URL(string: address) else { throw offline }
        var request = URLRequest(url: url)
        if let accept { request.setValue(accept, forHTTPHeaderField: "Accept") }
        let box = Box<Result<Data, UpdateError>>(.failure(offline))
        let wait = DispatchSemaphore(value: 0)
        let s = session()
        s.dataTask(with: request) { data, response, _ in
            if let data, let http = response as? HTTPURLResponse {
                box.value = http.statusCode == 200 ? .success(data) : .failure(problem(status: http.statusCode))
            }
            wait.signal()
        }.resume()
        wait.wait()
        s.finishTasksAndInvalidate()
        return try box.value.get()
    }

    final class Box<T>: @unchecked Sendable { var value: T; init(_ v: T) { value = v } }

    /// Streams a download into a file, reporting progress and stopping when asked.
    private final class Downloader: NSObject, URLSessionDataDelegate, @unchecked Sendable {
        let file: FileHandle
        let expected: Int64
        let progress: ((Double) -> Void)?
        let cancelled: () -> Bool
        let wait = DispatchSemaphore(value: 0)
        var got: Int64 = 0
        var error: UpdateError?

        init(file: FileHandle, expected: Int64, progress: ((Double) -> Void)?, cancelled: @escaping () -> Bool) {
            self.file = file; self.expected = expected; self.progress = progress; self.cancelled = cancelled
        }
        func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive response: URLResponse, completionHandler: @escaping (URLSession.ResponseDisposition) -> Void) {
            let code = (response as? HTTPURLResponse)?.statusCode ?? 0
            if code != 200 { error = Updater.problem(status: code) }
            completionHandler(code == 200 ? .allow : .cancel)
        }
        func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
            if error != nil { return }
            if cancelled() { error = UpdateError("Cancelled."); dataTask.cancel(); return }
            do { try file.write(contentsOf: data) } catch let e {
                error = UpdateError("Couldn't save the download: \(e.localizedDescription)"); dataTask.cancel(); return
            }
            got += Int64(data.count)
            if expected > 0 { progress?(min(1, Double(got) / Double(expected))) }
        }
        func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError e: Error?) {
            if e != nil && error == nil { error = Updater.offline }
            wait.signal()
        }
    }

    // MARK: Downloading and checking

    /// Downloads the release's Tidy.dmg into `folder` and checks it: it must come from the Tidy releases,
    /// have the size GitHub lists, and match GitHub's checksum when one is listed. Then the Tidy.app inside
    /// is taken out and checked: it must be Tidy, be the release's version, and have an unbroken signature.
    /// Anything that fails is deleted. Returns the unpacked app.
    public static func download(_ release: ReleaseInfo, into folder: URL, progress: ((Double) -> Void)? = nil,
                                cancelled: @escaping () -> Bool = { false }) throws -> URL {
        guard release.downloadURL.hasPrefix(trustedPrefix), let url = URL(string: release.downloadURL) else {
            throw UpdateError("That download isn't from the Tidy releases, so Tidy won't use it.")
        }
        let fm = FileManager.default
        try? fm.createDirectory(at: folder, withIntermediateDirectories: true)
        let dmg = folder.appendingPathComponent("Tidy-\(release.version).dmg")
        defer { try? fm.removeItem(at: dmg) }
        guard fm.createFile(atPath: dmg.path, contents: nil), let handle = try? FileHandle(forWritingTo: dmg) else {
            throw UpdateError("Couldn't save the download in \(folder.path).")
        }
        let d = Downloader(file: handle, expected: release.size, progress: progress, cancelled: cancelled)
        let s = session(d)
        s.dataTask(with: url).resume()
        d.wait.wait()
        s.finishTasksAndInvalidate()
        try? handle.close()
        if let e = d.error { throw e }
        try verify(dmg, release)
        return try unpack(dmg, release, into: folder)
    }

    /// Throws if the file isn't exactly the one GitHub described.
    static func verify(_ dmg: URL, _ release: ReleaseInfo) throws {
        let size = ((try? FileManager.default.attributesOfItem(atPath: dmg.path))?[.size] as? NSNumber)?.int64Value ?? 0
        if size == 0 { throw UpdateError("The download is empty.") }
        if release.size > 0 && size != release.size {
            throw UpdateError("The download is the wrong size (\(size) instead of \(release.size) bytes), so it was thrown away.")
        }
        if let sha = release.sha256, Duplicates.fullHash(dmg) != sha {
            throw UpdateError("The download doesn't match GitHub's checksum, so it was thrown away.")
        }
    }

    /// Opens the .dmg out of sight, copies the Tidy.app out of it, closes it again, and checks the copy.
    static func unpack(_ dmg: URL, _ release: ReleaseInfo, into folder: URL) throws -> URL {
        let fm = FileManager.default
        let mount = folder.appendingPathComponent("mount-\(UUID().uuidString.prefix(8))", isDirectory: true)
        // No ".app" on the end yet, so macOS doesn't take the half-copied folder for a program.
        let app = folder.appendingPathComponent("unpacked-\(UUID().uuidString.prefix(8))", isDirectory: true)
        try? fm.createDirectory(at: mount, withIntermediateDirectories: true)
        defer { FileOps.removeIfEmpty(mount) }
        guard tool("/usr/bin/hdiutil", ["attach", dmg.path, "-nobrowse", "-readonly", "-noautoopen", "-mountpoint", mount.path]) == 0 else {
            throw UpdateError("The download isn't a disk image Tidy can open, so it was thrown away.")
        }
        let copied = tool("/usr/bin/ditto", [mount.appendingPathComponent("Tidy.app").path, app.path]) == 0
        for i in 0..<5 {
            if tool("/usr/bin/hdiutil", ["detach", mount.path] + (i > 2 ? ["-force"] : [])) == 0 { break }
            usleep(400_000)
        }
        do {
            if !copied { throw UpdateError("There is no Tidy app in the download, so it was thrown away.") }
            try verifyApp(app, release)
            return app
        } catch { try? fm.removeItem(at: app); throw error }
    }

    static func verifyApp(_ app: URL, _ release: ReleaseInfo) throws {
        let i = info(of: app)
        guard i.id == bundleID else { throw UpdateError("The download isn't Tidy, so it was thrown away.") }
        guard version(of: app) == release.version else {
            throw UpdateError("The download says it is version \(i.version ?? "unknown"), not \(release.version), so it was thrown away.")
        }
        guard tool("/usr/bin/codesign", ["--verify", "--deep", "--strict", app.path]) == 0 else {
            throw UpdateError("The app in the download is damaged, so it was thrown away.")
        }
    }

    @discardableResult
    public static func tool(_ path: String, _ args: [String]) -> Int32 {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: path)
        p.arguments = args
        p.standardInput = FileHandle.nullDevice; p.standardOutput = FileHandle.nullDevice; p.standardError = FileHandle.nullDevice
        do { try p.run() } catch { return -1 }
        p.waitUntilExit()
        return p.terminationStatus
    }

    // MARK: Replacing the running app

    static func staged(_ app: URL) -> URL { app.deletingLastPathComponent().appendingPathComponent(".Tidy-update-new", isDirectory: true) }
    static func previous(_ app: URL) -> URL { app.deletingLastPathComponent().appendingPathComponent(".Tidy-update-old", isDirectory: true) }

    /// Why Tidy can't replace itself where it is now, or nil when it can.
    public static func placeProblem(_ app: URL) -> String? {
        if app.path.contains("/AppTranslocation/") || app.path.hasPrefix("/Volumes/Tidy/") {
            return "Tidy is running from the download, so it can't update itself. Drag Tidy into Applications, open it from there and try again."
        }
        if app.pathExtension != "app" { return "Tidy isn't running as an app, so it can't update itself." }
        if access(app.deletingLastPathComponent().path, W_OK) != 0 {
            return "Your Mac account can't change \(app.deletingLastPathComponent().path), so Tidy can't update itself there. Download the new Tidy.dmg from the GitHub page instead."
        }
        return nil
    }

    /// Puts `newApp` where `currentApp` is: copy the new one next to it, rename the old one aside, rename the
    /// new one into place. If anything fails the old one is put back and the app is exactly as it was.
    public static func swap(_ newApp: URL, into currentApp: URL) throws {
        if let problem = placeProblem(currentApp) { throw UpdateError(problem) }
        let fm = FileManager.default
        let new = staged(currentApp), old = previous(currentApp)
        guard FileOps.isFolder(newApp) else { throw UpdateError("The downloaded app is missing.") }
        try? fm.removeItem(at: new)
        try? fm.removeItem(at: old)
        guard tool("/usr/bin/ditto", [newApp.path, new.path]) == 0 else {
            try? fm.removeItem(at: new)
            throw UpdateError("Tidy can't write to \(currentApp.deletingLastPathComponent().path), so it can't install the update there.")
        }
        if rename(currentApp.path, old.path) != 0 {
            let err = errno
            try? fm.removeItem(at: new)
            throw UpdateError(err == EPERM || err == EACCES
                ? "macOS didn't let Tidy replace itself, so nothing was changed. Open System Settings > Privacy & Security > App Management, switch Tidy on, and try again."
                : "Tidy couldn't make room for the new version, so nothing was changed. \(String(cString: strerror(err)))")
        }
        if rename(new.path, currentApp.path) != 0 {
            let why = String(cString: strerror(errno))
            _ = rename(old.path, currentApp.path)
            try? fm.removeItem(at: new)
            throw UpdateError("Tidy couldn't put the new version in place, so the old one was kept. \(why)")
        }
    }

    /// Removes the previous version left behind by the last update.
    public static func cleanupOld(_ app: URL) {
        for leftover in [staged(app), previous(app)] where info(of: leftover).id == bundleID {
            try? FileManager.default.removeItem(at: leftover)
        }
    }

    /// Starts a small helper that waits for this Tidy to close and then opens the app again.
    public static func reopenAfterQuit(_ app: URL, arguments: [String] = []) throws {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/bin/sh")
        p.arguments = ["-c", "i=0; while kill -0 \"$1\" 2>/dev/null && [ $i -lt 300 ]; do sleep 0.2; i=$((i+1)); done; app=\"$2\"; shift 2; if [ $# -gt 0 ]; then exec /usr/bin/open -n \"$app\" --args \"$@\"; else exec /usr/bin/open -n \"$app\"; fi",
                       "tidy-reopen", String(ProcessInfo.processInfo.processIdentifier), app.path] + arguments
        p.standardInput = FileHandle.nullDevice; p.standardOutput = FileHandle.nullDevice; p.standardError = FileHandle.nullDevice
        try p.run()
    }
}

/// Stands in for GitHub in the tests: answers Tidy's web requests on this Mac, without a network.
public final class FakeGitHub: URLProtocol {
    public nonisolated(unsafe) static var handler: (URL) -> (Int, Data) = { _ in (404, Data()) }
    /// false: act as if there is no internet connection.
    public nonisolated(unsafe) static var online = true

    public override class func canInit(with request: URLRequest) -> Bool { true }
    public override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    public override func startLoading() {
        guard FakeGitHub.online, let url = request.url else { client?.urlProtocol(self, didFailWithError: URLError(.notConnectedToInternet)); return }
        let (code, data) = FakeGitHub.handler(url)
        client?.urlProtocol(self, didReceive: HTTPURLResponse(url: url, statusCode: code, httpVersion: "HTTP/1.1", headerFields: ["Content-Length": "\(data.count)"])!, cacheStoragePolicy: .notAllowed)
        var i = 0
        while i < data.count { let n = min(262_144, data.count - i); client?.urlProtocol(self, didLoad: data.subdata(in: i..<(i + n))); i += n }
        client?.urlProtocolDidFinishLoading(self)
    }
    public override func stopLoading() {}

    public static func releaseJSON(tag: String, url: String, size: Int, sha: String? = nil, draft: Bool = false, pre: Bool = false, asset: String = "Tidy.dmg") -> String {
        "{\"tag_name\":\"\(tag)\",\"draft\":\(draft),\"prerelease\":\(pre),\"assets\":[{\"name\":\"\(asset)\",\"size\":\(size),\"browser_download_url\":\"\(url)\"" + (sha.map { ",\"digest\":\"sha256:\($0)\"" } ?? "") + "}]}"
    }
}
