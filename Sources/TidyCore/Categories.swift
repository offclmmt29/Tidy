import Foundation

/// A folder that files get sorted into, with the colour Tidy shows it in.
public struct FileCategory: Hashable, Sendable {
    public let name: String
    public let colorHex: String
    public let extensions: Set<String>
}

public enum Categories {
    public static let all: [FileCategory] = [
        make("Images", "#2e9e5b", "jpg jpeg png gif heic heif webp tiff tif bmp svg raw cr2 cr3 nef arw dng ico"),
        make("Adobe Files", "#da1f26", "psd psb ai indd idml indt aep aet prproj prel mogrt xd abr ase aco sesx fla"),
        make("Videos", "#d9480f", "mov mp4 m4v avi mkv wmv flv webm 3gp mts"),
        make("Audio", "#7048e8", "mp3 m4a wav aac flac aiff aif ogg wma opus"),
        make("Documents", "#1c7ed6", "pdf doc docx txt rtf pages odt md tex epub vcf"),
        make("Spreadsheets", "#0ca678", "xls xlsx csv numbers ods tsv"),
        make("Presentations", "#e8590c", "ppt pptx key odp"),
        make("Archives", "#868e96", "zip rar 7z tar gz tgz bz2 xz"),
        make("Installers", "#c2255c", "dmg pkg mpkg iso"),
        make("Code", "#3b5bdb", "py js ts html css json xml yml yaml sh swift java c cpp h rb go php sql ipynb"),
        make("Fonts", "#5f3dc4", "ttf otf woff woff2"),
    ]
    public static let others = FileCategory(name: "Others", colorHex: "#adb5bd", extensions: [])
    public static let duplicates = FileCategory(name: "Duplicates", colorHex: "#f59f00", extensions: [])

    /// Every folder Tidy may create, in the order it shows them.
    public static let everything: [FileCategory] = all + [others, duplicates]

    public static func forFile(named name: String) -> FileCategory {
        let ext = fileExtension(name)
        return all.first { $0.extensions.contains(ext) } ?? others
    }

    public static func named(_ name: String) -> FileCategory {
        everything.first { $0.name == name } ?? others
    }

    /// Lower-case extension without the dot ("" when there is none).
    public static func fileExtension(_ name: String) -> String {
        guard let dot = name.lastIndex(of: "."), dot != name.startIndex else { return "" }
        return String(name[name.index(after: dot)...]).lowercased()
    }

    private static func make(_ name: String, _ color: String, _ exts: String) -> FileCategory {
        FileCategory(name: name, colorHex: color, extensions: Set(exts.split(separator: " ").map(String.init)))
    }
}
