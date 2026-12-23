// swift-tools-version:5.9
import PackageDescription

let package = Package(
    name: "Snaphint",
    platforms: [.macOS(.v13)],
    targets: [
        .executableTarget(name: "Snaphint", path: "Sources/Snaphint"),
        .testTarget(name: "SnaphintTests", dependencies: ["Snaphint"], path: "Tests/SnaphintTests"),
    ]
)
