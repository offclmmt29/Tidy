import SwiftUI
import TidyCore

struct Pill: View {
    let text: String
    var fg: Color
    var bg: Color
    var body: some View {
        Text(text)
            .font(.system(size: 12, weight: .medium))
            .foregroundColor(fg).lineLimit(1).truncationMode(.middle)
            .padding(.horizontal, 9).padding(.vertical, 2)
            .background(Capsule().fill(bg))
    }
}

/// "→ Images" in the folder's colour.
struct DestinationTag: View {
    let category: String
    var arrow = true
    var body: some View {
        let c = Theme.color(forCategory: category)
        Text((arrow ? "→ " : "") + category)
            .font(.system(size: 12, weight: .medium))
            .foregroundColor(c.opacity(0.95))
            .padding(.horizontal, 9).padding(.vertical, 2)
            .background(Capsule().fill(c.opacity(0.16)))
            .overlay(Capsule().stroke(c.opacity(0.45), lineWidth: 1))
    }
}

struct Stat: View {
    let value: String
    let label: String
    var body: some View {
        VStack(alignment: .leading, spacing: 1) {
            Text(value).font(.system(size: 17, weight: .bold)).foregroundColor(Theme.ink)
            Text(label).font(.system(size: 12)).foregroundColor(Theme.mute)
        }
    }
}

/// A count card that looks like a little folder ("drawer").
struct Drawer: View {
    let count: Int
    let label: String
    let color: Color
    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            Text("\(count)").font(.system(size: 22, weight: .bold)).foregroundColor(Theme.ink)
            Text(label).font(.system(size: 12.5)).foregroundColor(Theme.mute).lineLimit(2)
        }
        .padding(.horizontal, 12).padding(.top, 10).padding(.bottom, 10)
        .frame(width: 128, alignment: .leading)
        .frame(minHeight: 72, alignment: .topLeading)
        .background(RoundedRectangle(cornerRadius: 10).fill(color.opacity(0.14)))
        .overlay(RoundedRectangle(cornerRadius: 10).stroke(color.opacity(0.4), lineWidth: 1))
        .overlay(alignment: .topLeading) {
            UnevenTab().fill(color.opacity(0.6)).frame(width: 38, height: 6).offset(x: 12, y: -5)
        }
        .padding(.top, 5)
    }
}

struct UnevenTab: Shape {
    func path(in rect: CGRect) -> Path {
        Path(roundedRect: rect, cornerSize: CGSize(width: 3, height: 3))
    }
}

/// A small folder shape in a colour.
struct FolderGlyph: View {
    let color: Color
    var body: some View {
        Image(systemName: "folder.fill")
            .font(.system(size: 18))
            .foregroundColor(color)
    }
}

/// The small green "Done" bar shown at the top after moving files.
struct OkBar<Actions: View>: View {
    let title: String
    let subtitle: String
    @ViewBuilder var actions: Actions
    var body: some View {
        HStack(spacing: 12) {
            ZStack {
                Circle().fill(Theme.green).frame(width: 24, height: 24)
                Image(systemName: "checkmark").font(.system(size: 12, weight: .heavy)).foregroundColor(.white)
            }
            VStack(alignment: .leading, spacing: 1) {
                Text(title).font(.system(size: 14.5, weight: .semibold)).foregroundColor(Theme.ink)
                Text(subtitle).font(.system(size: 12.5)).foregroundColor(Theme.mute)
            }
            Spacer(minLength: 8)
            actions
        }
        .padding(.horizontal, 14).padding(.vertical, 10)
        .background(RoundedRectangle(cornerRadius: 10).fill(Theme.green.opacity(0.13)))
        .overlay(RoundedRectangle(cornerRadius: 10).stroke(Theme.green.opacity(0.45), lineWidth: 1))
    }
}

struct EmptyMessage: View {
    let title: String
    let detail: String
    var body: some View {
        VStack(spacing: 8) {
            Text(title).font(.system(size: 19, weight: .bold)).foregroundColor(Theme.ink)
            Text(detail).font(.system(size: 14)).foregroundColor(Theme.mute).multilineTextAlignment(.center)
                .frame(maxWidth: 620)
        }
        .padding(.top, 70)
        .frame(maxWidth: .infinity)
    }
}

struct Working: View {
    let text: String
    var body: some View {
        VStack(spacing: 14) {
            ProgressView().controlSize(.large)
            Text(text).foregroundColor(Theme.mute)
        }
        .padding(.top, 90)
        .frame(maxWidth: .infinity)
    }
}

/// A file in a grid: preview, name, size and date, and where it goes.
struct FileCard<Footer: View>: View {
    let url: URL
    let title: String
    let detail: String
    var note: String? = nil
    @ViewBuilder var footer: Footer
    @EnvironmentObject var model: AppModel

    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            FileTile(url: url)
                .padding(.bottom, 3)
            Text(title).font(.system(size: 13, weight: .medium)).foregroundColor(Theme.ink).lineLimit(2)
            Text(detail).font(.system(size: 12)).foregroundColor(Theme.mute).lineLimit(1)
            if let note, !note.isEmpty {
                Text(note).font(.system(size: 12)).foregroundColor(Theme.amber).lineLimit(3)
            }
            footer.padding(.top, 2)
            Spacer(minLength: 0)
        }
        .padding(8)
        .frame(maxWidth: .infinity, alignment: .topLeading)
        .background(RoundedRectangle(cornerRadius: 10).fill(Theme.card))
        .overlay(RoundedRectangle(cornerRadius: 10).stroke(Theme.line, lineWidth: 1))
        .contentShape(Rectangle())
        .onTapGesture(count: 2) { model.open(url) }
        .help("Double-click to open")
        .contextMenu {
            Button("Open") { model.open(url) }
            Button("Show in Finder") { model.reveal(url) }
        }
    }
}

let cardColumns = [GridItem(.adaptive(minimum: 150, maximum: 210), spacing: 12, alignment: .top)]

/// A section of the finished folder, like "Images  2 new · 5.5 KB    Show in Finder".
struct FolderSection<Content: View>: View {
    let title: String
    let detail: String
    let color: Color
    let folder: URL
    @ViewBuilder var content: Content
    @EnvironmentObject var model: AppModel

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 10) {
                FolderGlyph(color: color)
                Text(title).font(.system(size: 16, weight: .semibold)).foregroundColor(Theme.ink)
                Text(detail).font(.system(size: 12.5)).foregroundColor(Theme.mute)
                Spacer()
                Button("Show in Finder") { model.openFolder(folder) }
                    .buttonStyle(.link)
            }
            .padding(.bottom, 6)
            .overlay(alignment: .bottom) { Rectangle().fill(color.opacity(0.55)).frame(height: 2) }
            content
        }
        .padding(.bottom, 18)
    }
}
