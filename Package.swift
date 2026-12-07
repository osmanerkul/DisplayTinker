// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "DisplayTinker",
    platforms: [
        .macOS(.v14)
    ],
    products: [
        .executable(
            name: "DisplayTinker",
            targets: ["DisplayTinker"]
        )
    ],
    targets: [
        .target(
            name: "CDDC",
            path: "Sources/CDDC",
            publicHeadersPath: "include",
            linkerSettings: [
                .linkedFramework("IOKit"),
                .linkedFramework("CoreFoundation"),
                .linkedFramework("CoreGraphics")
            ]
        ),
        .executableTarget(
            name: "DisplayTinker",
            dependencies: ["CDDC"],
            path: "Sources/DisplayTinker",
            linkerSettings: [
                .linkedFramework("AppKit"),
                .linkedFramework("SwiftUI"),
                .linkedFramework("CoreGraphics"),
                .linkedFramework("IOKit")
            ]
        )
    ]
)
