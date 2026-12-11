// swift-tools-version:5.9
import PackageDescription

let package = Package(
    name: "Tidy",
    platforms: [.macOS(.v13)],
    targets: [
        // All the file logic: scanning, duplicate checks, safe moves, undo.
        .target(name: "TidyCore", path: "Sources/TidyCore"),
        // The Mac app window (SwiftUI).
        .executableTarget(name: "Tidy", dependencies: ["TidyCore"], path: "Sources/Tidy"),
        .testTarget(name: "TidyCoreTests", dependencies: ["TidyCore"], path: "Tests/TidyCoreTests"),
    ]
)
