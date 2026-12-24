import SwiftUI
import AppKit
import TidyCore

enum Theme {
    static let bg = Color(hex: "#1c1c1e")
    static let bar = Color(hex: "#242426")
    static let card = Color(hex: "#232326")
    static let ink = Color(hex: "#f2f2f4")
    static let mute = Color(hex: "#a1a1a6")
    static let line = Color(hex: "#3a3a3c")
    static let button = Color(hex: "#3a3a3e")
    static let blue = Color(hex: "#3d8bff")
    static let green = Color(hex: "#1f9d55")
    static let greenText = Color(hex: "#5fd38d")
    static let amber = Color(hex: "#ffb547")
    static let warn = Color(hex: "#ff6b5e")

    /// Colours for the folders in Check Duplicates.
    static let folderColors: [Color] = ["#4c8dff", "#2fb36b", "#f5a524", "#b07cff", "#ff6b9a", "#2bc4c4"].map { Color(hex: $0) }
    static func folderColor(_ i: Int) -> Color { folderColors[i % folderColors.count] }

    static func color(forCategory name: String) -> Color { Color(hex: Categories.named(name).colorHex) }
    static func color(forFile name: String) -> Color { Color(hex: Categories.forFile(named: name).colorHex) }
}

extension Color {
    init(hex: String) {
        let s = hex.trimmingCharacters(in: CharacterSet(charactersIn: "#"))
        let v = UInt64(s, radix: 16) ?? 0
        self.init(.sRGB,
                  red: Double((v >> 16) & 0xff) / 255,
                  green: Double((v >> 8) & 0xff) / 255,
                  blue: Double(v & 0xff) / 255,
                  opacity: 1)
    }
}

/// A value a view keeps for itself. Used in place of @State, which in newer SDKs only builds with the full Xcode.
final class Held<Value>: ObservableObject {
    @Published var value: Value
    init(_ value: Value) { self.value = value }
}

enum Fmt {
    static func size(_ bytes: Int64) -> String {
        let b = Double(bytes)
        if bytes < 1024 { return "\(bytes) B" }
        if b < 1_048_576 { return String(format: "%.1f KB", b / 1024) }
        if b < 1_073_741_824 { return String(format: "%.1f MB", b / 1_048_576) }
        return String(format: "%.2f GB", b / 1_073_741_824)
    }

    static let dateFormatter: DateFormatter = {
        let f = DateFormatter()
        f.dateStyle = .medium
        f.timeStyle = .none
        return f
    }()

    static func date(_ d: Date) -> String { dateFormatter.string(from: d) }

    /// "~/Downloads" instead of "/Users/name/Downloads".
    static func short(_ url: URL) -> String {
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        let p = url.path
        if p == home { return "~" }
        if p.hasPrefix(home + "/") { return "~" + String(p.dropFirst(home.count)) }
        return p
    }

    static func plural(_ n: Int, _ one: String, _ many: String? = nil) -> String {
        "\(n) " + (n == 1 ? one : (many ?? one + "s"))
    }

    static func ext(_ name: String) -> String {
        let e = Categories.fileExtension(name).uppercased()
        return e.isEmpty ? "FILE" : e
    }
}

/// Lays its items out left to right, wrapping onto new rows (used for the folder chips).
struct FlowLayout: Layout {
    var spacing: CGFloat = 8

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let maxWidth = proposal.width ?? .infinity
        var x: CGFloat = 0, y: CGFloat = 0, rowHeight: CGFloat = 0, widest: CGFloat = 0
        for view in subviews {
            let size = view.sizeThatFits(.unspecified)
            if x > 0 && x + size.width > maxWidth {
                x = 0; y += rowHeight + spacing; rowHeight = 0
            }
            x += size.width + spacing
            rowHeight = max(rowHeight, size.height)
            widest = max(widest, x - spacing)
        }
        return CGSize(width: min(widest, maxWidth), height: y + rowHeight)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        var x = bounds.minX, y = bounds.minY, rowHeight: CGFloat = 0
        for view in subviews {
            let size = view.sizeThatFits(.unspecified)
            if x > bounds.minX && x + size.width > bounds.maxX {
                x = bounds.minX; y += rowHeight + spacing; rowHeight = 0
            }
            view.place(at: CGPoint(x: x, y: y), proposal: ProposedViewSize(size))
            x += size.width + spacing
            rowHeight = max(rowHeight, size.height)
        }
    }
}
