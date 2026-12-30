import Foundation
import SwiftUI
import AlienHarnessADECore

@main
struct AlienHarnessADEApp: App {
  private let _client = SwiftUI.State<HarnessRpcClient>(initialValue: HarnessRpcClient())
  private var client: HarnessRpcClient { _client.wrappedValue }

  init() {
    let args = CommandLine.arguments
    if args.contains("--smoke-rpc") {
      let harness = Self.flagValue("--harness", in: args)
        ?? "/Users/tonynguyen/.gemini/antigravity/scratch/alienlang/alien-harness/build/alien-harness"
      let workspace = Self.flagValue("--workspace", in: args)
        ?? FileManager.default.currentDirectoryPath
      let exitCode = MainActor.assumeIsolated {
        Self.runSmokeRpc(harnessPath: harness, workspace: workspace)
      }
      exit(exitCode)
    }
  }

  var body: some Scene {
    WindowGroup("Alien Harness ADE") {
      ADEDesktopView(client: client)
        .frame(minWidth: 960, minHeight: 600)
        .onAppear {
          let args = CommandLine.arguments
          if let h = Self.flagValue("--harness", in: args) {
            client.connect(harnessPath: h)
          }
        }
    }
    .defaultSize(width: 1280, height: 820)
  }

  private static func flagValue(_ flag: String, in args: [String]) -> String? {
    guard let idx = args.firstIndex(of: flag), idx + 1 < args.count else { return nil }
    return args[idx + 1]
  }

  @MainActor
  private static func runSmokeRpc(harnessPath: String, workspace: String) -> Int32 {
    let start = Date()
    let touchStore = AlienHarnessADETouchStore()
    let touchRev = touchStore.snapshot.revision

    let client = HarnessRpcClient(workspacePath: workspace)
    client.handleLine("{not-valid-json")
    let failClosedOk = (client.invalidEventCount == 1)
    let masked = ADESecretMasker.mask("key=sk-1234567890 Bearer tok_abcdef12")
    let maskOk = (masked == "key=[REDACTED] Bearer [REDACTED]")

    guard FileManager.default.isExecutableFile(atPath: harnessPath) else {
      print("{\"ok\":false,\"error\":\"harness_not_executable\"}")
      return 1
    }

    let proc = Process()
    proc.executableURL = URL(fileURLWithPath: harnessPath)
    proc.arguments = ["--mode", "rpc", "--no-session", "--workspace", workspace]
    let inPipe = Pipe()
    let outPipe = Pipe()
    proc.standardInput = inPipe
    proc.standardOutput = outPipe
    proc.standardError = Pipe()

    do {
      try proc.run()
      let req = "{\"id\":\"1\",\"type\":\"get_state\"}\n{\"id\":\"2\",\"type\":\"get_commands\"}\n"
      if let d = req.data(using: .utf8) {
        try inPipe.fileHandleForWriting.write(contentsOf: d)
        try inPipe.fileHandleForWriting.close()
      }
      let outData = outPipe.fileHandleForReading.readDataToEndOfFile()
      proc.waitUntilExit()
      if let text = String(data: outData, encoding: .utf8) {
        client.ingestStdout(text)
      }
    } catch {
      print("{\"ok\":false,\"error\":\"rpc_failed\"}")
      return 1
    }

    let elapsedMs = Int(Date().timeIntervalSince(start) * 1000.0)
    let ok = failClosedOk && maskOk && client.sessionId != "disconnected" && client.commands.count > 0
    let result: [String: Any] = [
      "ok": ok,
      "sessionId": client.sessionId,
      "provider": client.provider,
      "model": client.modelId,
      "commandsCount": client.commands.count,
      "failClosedInvalidCheck": failClosedOk,
      "secretMaskCheck": maskOk,
      "touchStoreRevision": touchRev,
      "elapsedMs": elapsedMs,
    ]
    if let jsonData = try? JSONSerialization.data(withJSONObject: result, options: [.sortedKeys]),
       let s = String(data: jsonData, encoding: .utf8) {
      print(s)
    }
    return ok ? 0 : 1
  }
}
