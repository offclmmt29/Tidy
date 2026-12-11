import Foundation

/// Rules that keep Tidy away from places it must never touch.
public enum Safety {
    /// Mac "package" folders that look like folders but must never be picked apart.
    public static let packageExtensions: Set<String> = [
        "app", "photoslibrary", "imovielibrary", "bundle", "framework", "plugin", "kext", "pkg", "mpkg",
        "logicx", "band", "fcpbundle", "tvlibrary", "musiclibrary", "aplibrary", "lrdata", "lrlibrary",
        "xcodeproj", "pages", "numbers", "key", "rtfd", "scriptd", "sparsebundle", "photolibrary",
    ]

    /// Finder's own files and anything Tidy writes.
    public static func isSkippedName(_ name: String) -> Bool {
        name.hasPrefix(".") || name == "Icon\r" || name.hasPrefix(RunLog.prefix)
    }

    /// Why Tidy refuses this folder, or nil when it's fine to work in.
    public static func refusalReason(for folder: URL, home: URL = FileManager.default.homeDirectoryForCurrentUser) -> String? {
        let path = normalized(folder)
        let homePath = normalized(home)
        let iCloud = homePath + "/Library/Mobile Documents/com~apple~CloudDocs"

        let blockedTops = ["/System", "/Library", "/Applications", "/usr", "/bin", "/sbin", "/private",
                           "/etc", "/var", "/tmp", "/opt", "/cores", "/dev"]
        if path == "/" || path == "/Users" || path == "/Volumes" || path == homePath {
            return "For safety Tidy won't work on your whole home folder or the whole disk. Pick a folder inside it, such as Downloads or Desktop."
        }
        if blockedTops.contains(where: { path == $0 || path.hasPrefix($0 + "/") }) {
            return "For safety Tidy won't touch system folders or Applications."
        }
        if path == homePath + "/Applications" || path.hasPrefix(homePath + "/Applications/") {
            return "For safety Tidy won't touch Applications."
        }
        if path == homePath + "/Library" || (path.hasPrefix(homePath + "/Library/") && path != iCloud && !path.hasPrefix(iCloud + "/")) {
            return "For safety Tidy won't touch the Library folder, where your apps keep their data."
        }
        if path == iCloud {
            return "For safety Tidy won't sort the whole of iCloud Drive. Pick a folder inside it."
        }
        if path.split(separator: "/").contains(where: { packageExtensions.contains(Categories.fileExtension(String($0))) }) {
            return "That's inside an app or library package, which Tidy never opens up."
        }
        return nil
    }

    /// Full path with symlinks (like /tmp → /private/tmp) resolved and no trailing slash.
    public static func normalized(_ url: URL) -> String {
        var p = url.standardizedFileURL.resolvingSymlinksInPath().path
        while p.count > 1 && p.hasSuffix("/") { p.removeLast() }
        return p
    }
}
