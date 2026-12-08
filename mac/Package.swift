// swift-tools-version: 5.9
import PackageDescription

// The macOS host: AppKit + WKWebView around the same web/ page the Windows host runs.
let package = Package(
    name: "Goblin",
    platforms: [.macOS(.v14)],
    products: [.executable(name: "Goblin", targets: ["Goblin"])],
    targets: [
        .target(name: "GoblinPTY"),
        .executableTarget(name: "Goblin", dependencies: ["GoblinPTY"]),
    ]
)
