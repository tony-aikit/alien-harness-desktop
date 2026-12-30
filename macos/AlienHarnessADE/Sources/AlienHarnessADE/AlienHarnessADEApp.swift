import AppKit
import Foundation
import SwiftUI
import AlienHarnessADECore

@MainActor
final class ADEAppDelegate: NSObject, NSApplicationDelegate {
  private var window: NSWindow?
  private let client: HarnessRpcClient
  private let vm: ADEViewModel
  private let catalog: ModelCatalogStore
  private let harnessPath: String?
  private let verifyWindow: Bool

  init(
    client: HarnessRpcClient,
    vm: ADEViewModel,
    catalog: ModelCatalogStore,
    harnessPath: String?,
    verifyWindow: Bool
  ) {
    self.client = client
    self.vm = vm
    self.catalog = catalog
    self.harnessPath = harnessPath
    self.verifyWindow = verifyWindow
    super.init()
  }

  func applicationDidFinishLaunching(_ notification: Notification) {
    installMainMenu()
    let win = buildWindow()
    self.window = win
    win.center()
    win.makeKeyAndOrderFront(nil)
    NSApplication.shared.activate(ignoringOtherApps: true)

    if verifyWindow {
      let vis = win.isVisible && win.frame.width >= 960 && win.frame.height >= 600
      let payload: [String: Any] = [
        "windowVisible": vis,
        "width": Int(win.frame.width),
        "height": Int(win.frame.height),
        "title": win.title,
      ]
      if let d = try? JSONSerialization.data(withJSONObject: payload, options: [.sortedKeys]),
         let s = String(data: d, encoding: .utf8) {
        print(s)
      }
      NSApplication.shared.terminate(nil)
      return
    }

    if let h = harnessPath, FileManager.default.isExecutableFile(atPath: h) {
      let cfg = catalog.config
      let keyOv = catalog.apiKeyOverrides[cfg.apiKeyEnv]
      client.connect(
        harnessPath: h,
        provider: cfg.provider,
        model: cfg.model,
        apiBase: cfg.apiBase,
        apiDialect: cfg.apiDialect,
        apiKeyEnv: cfg.apiKeyEnv,
        apiKeyOverride: keyOv
      )
    }
  }

  func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
    true
  }

  func applicationWillTerminate(_ notification: Notification) {
    client.disconnect()
  }

  private func buildWindow() -> NSWindow {
    let rect = NSRect(x: 0, y: 0, width: 1280, height: 820)
    let win = NSWindow(
      contentRect: rect,
      styleMask: [.titled, .closable, .miniaturizable, .resizable],
      backing: .buffered,
      defer: false
    )
    win.title = "Alien Harness ADE"
    win.minSize = NSSize(width: 960, height: 600)
    win.contentViewController = NSHostingController(rootView: ADEDesktopView(client: client, vm: vm, catalog: catalog))
    win.setContentSize(NSSize(width: 1280, height: 820))
    win.isReleasedWhenClosed = false
    return win
  }

  private func installMainMenu() {
    let mainMenu = NSMenu()

    let appMenuItem = NSMenuItem()
    mainMenu.addItem(appMenuItem)
    let appMenu = NSMenu()
    appMenu.addItem(withTitle: "Quit Alien Harness ADE", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
    appMenuItem.submenu = appMenu

    let editMenuItem = NSMenuItem()
    mainMenu.addItem(editMenuItem)
    let editMenu = NSMenu(title: "Edit")
    editMenu.addItem(withTitle: "Cut", action: #selector(NSText.cut(_:)), keyEquivalent: "x")
    editMenu.addItem(withTitle: "Copy", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
    editMenu.addItem(withTitle: "Paste", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
    editMenu.addItem(withTitle: "Select All", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
    editMenuItem.submenu = editMenu

    NSApplication.shared.mainMenu = mainMenu
  }
}

@main
enum AlienHarnessADEntry {
  private static let defaultHarness = "/Users/tonynguyen/.gemini/antigravity/scratch/alienlang/alien-harness/build/alien-harness"

  static func main() {
    let args = CommandLine.arguments
    let workspace = flagValue("--workspace", in: args) ?? FileManager.default.currentDirectoryPath
    let explicitHarness = flagValue("--harness", in: args)

    if args.contains("--smoke-rpc") {
      let harness = explicitHarness ?? defaultHarness
      let exitCode = MainActor.assumeIsolated {
        runSmokeRpc(harnessPath: harness, workspace: workspace)
      }
      exit(exitCode)
    }

    let verifyWin = args.contains("--verify-window")
    let harness = explicitHarness ?? (FileManager.default.isExecutableFile(atPath: defaultHarness) ? defaultHarness : nil)
    let cliProvider = flagValue("--provider", in: args)
    let cliModel = flagValue("--model", in: args)

    MainActor.assumeIsolated {
      let app = NSApplication.shared
      app.setActivationPolicy(.regular)
      let catalog = ModelCatalogStore(workspacePath: workspace)
      if let p = cliProvider { catalog.config.provider = p }
      if let m = cliModel { catalog.config.model = m }
      let client = HarnessRpcClient(workspacePath: workspace)
      client.provider = catalog.config.provider
      client.modelId = catalog.config.model
      client.apiBase = catalog.config.apiBase
      client.apiDialect = catalog.config.apiDialect
      client.apiKeyEnv = catalog.config.apiKeyEnv
      let vm = ADEViewModel()
      let delegate = ADEAppDelegate(client: client, vm: vm, catalog: catalog, harnessPath: harness, verifyWindow: verifyWin)
      app.delegate = delegate
      withExtendedLifetime(delegate) {
        app.run()
      }
    }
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
    let catalog = ModelCatalogStore(workspacePath: workspace)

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
    proc.arguments = [
      "--mode", "rpc", "--no-session",
      "--provider", catalog.config.provider,
      "--model", catalog.config.model,
      "--workspace", workspace,
    ]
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
    let defaultOk = (client.provider == "deepseek" && client.modelId == "deepseek-flash")
    let ok = failClosedOk && maskOk && defaultOk && client.sessionId != "disconnected" && client.commands.count > 0
    let result: [String: Any] = [
      "ok": ok,
      "sessionId": client.sessionId,
      "provider": client.provider,
      "model": client.modelId,
      "catalogProvidersCount": catalog.providers.count,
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
