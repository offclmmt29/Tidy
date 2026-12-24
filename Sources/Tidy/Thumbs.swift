import SwiftUI
import AppKit
import QuickLookThumbnailing

/// Real previews of files (photos, videos, PDFs, Photoshop files...) made by macOS itself.
final class Thumbs: @unchecked Sendable {
    static let shared = Thumbs()
    private let cache = NSCache<NSString, NSImage>()
    private let lock = NSLock()
    private var aliases: [String: String] = [:]

    init() { cache.countLimit = 1500 }

    /// After a move, the preview made for the old place is reused for the new one.
    func alias(from: URL, to: URL) {
        if let image = cache.object(forKey: from.path as NSString) {
            cache.setObject(image, forKey: to.path as NSString)
        }
        lock.lock(); aliases[to.path] = from.path; lock.unlock()
    }

    func cached(_ url: URL) -> NSImage? { cache.object(forKey: url.path as NSString) }

    func image(for url: URL, side: CGFloat) async -> NSImage? {
        if let hit = cached(url) { return hit }
        let scale = await MainActor.run { NSScreen.main?.backingScaleFactor ?? 2 }
        let request = QLThumbnailGenerator.Request(fileAt: url, size: CGSize(width: side, height: side),
                                                   scale: scale, representationTypes: .thumbnail)
        let image: NSImage? = await withCheckedContinuation { cont in
            QLThumbnailGenerator.shared.generateBestRepresentation(for: request) { rep, _ in
                cont.resume(returning: rep?.nsImage)
            }
        }
        if let image { cache.setObject(image, forKey: url.path as NSString) }
        return image
    }
}

/// The picture at the top of a file card: a real preview when macOS can make one, otherwise
/// a coloured tile with the file type, like "PSD".
struct FileTile: View {
    let url: URL
    var height: CGFloat = 112
    @StateObject private var picture = Held<NSImage?>(nil)

    var body: some View {
        let color = Theme.color(forFile: url.lastPathComponent)
        ZStack {
            RoundedRectangle(cornerRadius: 7).fill(color.opacity(0.18))
            if let image = picture.value {
                // Laid over an empty area so a wide picture can't push the card wider than its column.
                Color.clear
                    .overlay(Image(nsImage: image).resizable().aspectRatio(contentMode: .fill))
                    .clipped()
            } else {
                Text(Fmt.ext(url.lastPathComponent))
                    .font(.system(size: height > 60 ? 18 : 10, weight: .bold))
                    .foregroundColor(color.opacity(0.95))
                    .lineLimit(1)
                    .minimumScaleFactor(0.5)
                    .padding(4)
            }
        }
        .frame(height: height)
        .frame(maxWidth: .infinity)
        .clipShape(RoundedRectangle(cornerRadius: 7))
        .task(id: url.path) {
            picture.value = Thumbs.shared.cached(url)
            if picture.value == nil { picture.value = await Thumbs.shared.image(for: url, side: max(height, 120) * 1.6) }
        }
    }
}
