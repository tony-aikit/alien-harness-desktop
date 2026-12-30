// swift-tools-version: 6.0
import PackageDescription

let package = Package(
  name: "AlienHarnessADE",
  platforms: [.macOS(.v14)],
  products: [
    .executable(name: "AlienHarnessADE", targets: ["AlienHarnessADE"])
  ],
  targets: [
    .target(
      name: "AlienHarnessADECore",
      path: "Sources/AlienHarnessADECore",
      swiftSettings: [.swiftLanguageMode(.v6)]
    ),
    .executableTarget(
      name: "AlienHarnessADE",
      dependencies: ["AlienHarnessADECore"],
      path: "Sources/AlienHarnessADE",
      swiftSettings: [.swiftLanguageMode(.v6)]
    )
  ]
)
