// swift-tools-version:5.9
import PackageDescription

let package = Package(
    name: "rvp-apple-agent",
    platforms: [.macOS(.v14)],
    targets: [
        .executableTarget(name: "rvp-apple-agent", path: "Sources/AppleAgent"),
    ]
)
