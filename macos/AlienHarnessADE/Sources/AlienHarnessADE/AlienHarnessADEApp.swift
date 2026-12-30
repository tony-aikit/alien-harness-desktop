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
  private let sessionStore: SessionStore
  private let harnessPath: String?
  private let verifyWindow: Bool
  private let snapshotPath: String?

  init(
    client: HarnessRpcClient,
    vm: ADEViewModel,
    catalog: ModelCatalogStore,
    sessionStore: SessionStore,
    harnessPath: String?,
    verifyWindow: Bool,
    snapshotPath: String? = nil
  ) {
    self.client = client
    self.vm = vm
    self.catalog = catalog
    self.sessionStore = sessionStore
    self.harnessPath = harnessPath
    self.verifyWindow = verifyWindow
    self.snapshotPath = snapshotPath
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
      win.contentView?.layoutSubtreeIfNeeded()
      RunLoop.current.run(until: Date().addingTimeInterval(0.25))
      var snapshotSaved = false
      if let sp = snapshotPath, let cv = win.contentView {
        cv.layoutSubtreeIfNeeded()
        if let rep = cv.bitmapImageRepForCachingDisplay(in: cv.bounds) {
          cv.cacheDisplay(in: cv.bounds, to: rep)
          if let png = rep.representation(using: .png, properties: [:]) {
            do {
              try png.write(to: URL(fileURLWithPath: sp))
              snapshotSaved = true
            } catch {}
          }
        }
      }
      let vis = win.isVisible && win.frame.width >= 960 && win.frame.height >= 600
      let payload: [String: Any] = [
        "windowVisible": vis,
        "width": Int(win.frame.width),
        "height": Int(win.frame.height),
        "title": win.title,
        "snapshotSaved": snapshotSaved,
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

    let store = self.sessionStore
    Task { @MainActor in
      await store.syncAllSources()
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
    win.contentViewController = NSHostingController(
      rootView: ADEDesktopView(client: client, vm: vm, catalog: catalog, sessionStore: sessionStore)
    )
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

    if args.contains("--smoke-import") {
      let sem = DispatchSemaphore(value: 0)
      final class CodeBox: @unchecked Sendable { var code: Int32 = 1 }
      let box = CodeBox()
      Task { @MainActor in
        box.code = await runSmokeImport()
        sem.signal()
      }
      while sem.wait(timeout: .now() + .milliseconds(10)) == .timedOut {
        RunLoop.current.run(until: Date().addingTimeInterval(0.01))
      }
      exit(box.code)
    }

    let verifyWin = args.contains("--verify-window")
    let snapshotPath = flagValue("--snapshot", in: args)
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
      let sessionStore = SessionStore()
      let delegate = ADEAppDelegate(
        client: client,
        vm: vm,
        catalog: catalog,
        sessionStore: sessionStore,
        harnessPath: harness,
        verifyWindow: verifyWin,
        snapshotPath: snapshotPath
      )
      app.delegate = delegate
      withExtendedLifetime(delegate) {
        app.run()
      }
    }
  }

  private static func isSortedDesc(_ items: [ImportedSession]) -> Bool {
    guard items.count >= 2 else { return true }
    for i in 0..<(items.count - 1) {
      if items[i].lastActive < items[i + 1].lastActive {
        return false
      }
    }
    return true
  }

  @MainActor
  private static func runSmokeImport() async -> Int32 {
    let fm = FileManager.default
    let tmp = fm.temporaryDirectory.appendingPathComponent("ade-import-smoke-\(UUID().uuidString)")
    defer { try? fm.removeItem(at: tmp) }

    let now = Date()
    let iso = ISO8601DateFormatter()
    let sources = SessionSourceKind.allCases

    do {
      try fm.createDirectory(at: tmp, withIntermediateDirectories: true)
      for (idx, src) in sources.enumerated() {
        let dir = tmp.appendingPathComponent(src.rawValue)
        let ts = iso.string(from: now.addingTimeInterval(Double(-idx * 3600)))
        let ws = (idx % 2 == 0) ? "workspace-alpha" : "workspace-beta"
        let status = (idx < 3) ? "active" : (idx < 7 ? "idle" : "archived")
        let pinned = (idx == 2 || idx == 5)
        let secretNote = (idx == 0) ? " key=sk-test1234567890" : ""
        let jsonLine = "{\"title\":\"\(src.displayName) task \(idx)\(secretNote)\",\"workspace\":\"\(ws)\",\"model\":\"deepseek-flash\",\"status\":\"\(status)\",\"pinned\":\(pinned),\"timestamp\":\"\(ts)\"}\n"

        if src == .claudeCode {
          let pDir = dir.appendingPathComponent("proj-\(ws)")
          try fm.createDirectory(at: pDir, withIntermediateDirectories: true)
          try jsonLine.write(to: pDir.appendingPathComponent("sess-\(idx).jsonl"), atomically: true, encoding: .utf8)
        } else if src == .antigravity {
          let cDir = dir.appendingPathComponent("conv-\(idx)")
          let logDir = cDir.appendingPathComponent(".system_generated/logs")
          try fm.createDirectory(at: logDir, withIntermediateDirectories: true)
          try jsonLine.write(to: cDir.appendingPathComponent("session.json"), atomically: true, encoding: .utf8)
          try jsonLine.write(to: logDir.appendingPathComponent("transcript.jsonl"), atomically: true, encoding: .utf8)
        } else if src == .vscode {
          let wDir = dir.appendingPathComponent("ws-\(idx)/chatSessions")
          try fm.createDirectory(at: wDir, withIntermediateDirectories: true)
          try jsonLine.write(to: wDir.appendingPathComponent("chat-\(idx).json"), atomically: true, encoding: .utf8)
        } else {
          try fm.createDirectory(at: dir, withIntermediateDirectories: true)
          try jsonLine.write(to: dir.appendingPathComponent("sess-\(idx).jsonl"), atomically: true, encoding: .utf8)
        }
      }
    } catch {
      print("{\"ok\":false,\"error\":\"fixture_write_failed\"}")
      return 1
    }

    let fxStore = SessionStore()
    await fxStore.syncAllSources(fixtureRoot: tmp.path)

    let all10Ok = (fxStore.sessions.count == 10 && fxStore.sourceProgress.filter { $0.state == .imported }.count == 10)
    let uniqueIconsOk = (Set(sources.map(\.sfSymbol)).count == 10)
    let sortedOk = isSortedDesc(fxStore.filteredSessions)
    let maskOk = !fxStore.sessions.contains { $0.title.contains("sk-test1234567890") }

    // Multi-criteria filter checks
    fxStore.selectedSource = .cursor
    let srcFilterOk = (fxStore.filteredSessions.count == 1 && fxStore.filteredSessions.first?.source == .cursor)
    fxStore.clearFilters()

    fxStore.timeRange = .last24h
    let timeFilterOk = (!fxStore.filteredSessions.isEmpty && fxStore.filteredSessions.count <= 10 && isSortedDesc(fxStore.filteredSessions))
    fxStore.clearFilters()

    fxStore.selectedWorkspace = "workspace-alpha"
    let wsFilterOk = (fxStore.filteredSessions.count == 5 && isSortedDesc(fxStore.filteredSessions))
    fxStore.clearFilters()

    fxStore.pinnedOnly = true
    let pinFilterOk = (fxStore.filteredSessions.count == 2 && isSortedDesc(fxStore.filteredSessions))
    fxStore.clearFilters()

    fxStore.selectedWorkspace = "workspace-alpha"
    fxStore.selectedStatus = "active"
    fxStore.searchQuery = "flash"
    let combinedOk = (fxStore.filteredSessions.count >= 1 && isSortedDesc(fxStore.filteredSessions))
    fxStore.clearFilters()

    // Read-only live local ADE/IDE scan (aggregate counts only; zero private paths/names printed)
    let liveStart = Date()
    let liveStore = SessionStore()
    await liveStore.syncAllSources(fixtureRoot: nil)
    let liveElapsedMs = Int(Date().timeIntervalSince(liveStart) * 1000.0)
    var liveBySource: [String: Int] = [:]
    for sp in liveStore.sourceProgress where sp.importedCount > 0 {
      liveBySource[sp.source.rawValue] = sp.importedCount
    }
    let liveSortedOk = isSortedDesc(liveStore.filteredSessions)

    let ok = all10Ok && uniqueIconsOk && sortedOk && maskOk
      && srcFilterOk && timeFilterOk && wsFilterOk && pinFilterOk && combinedOk && liveSortedOk

    let summary: [String: Any] = [
      "ok": ok,
      "fixtureImported": fxStore.sessions.count,
      "all10SourcesImported": all10Ok,
      "uniqueSourceIcons": Set(sources.map(\.sfSymbol)).count,
      "strictLastActiveOrder": sortedOk,
      "secretMaskCheck": maskOk,
      "filters": [
        "source": srcFilterOk,
        "timeRange": timeFilterOk,
        "workspace": wsFilterOk,
        "pinned": pinFilterOk,
        "combined": combinedOk,
      ],
      "liveSourcesFound": liveBySource.count,
      "liveBySource": liveBySource,
      "liveTotalSessions": liveStore.sessions.count,
      "liveLastActiveSorted": liveSortedOk,
      "liveElapsedMs": liveElapsedMs,
    ]
    if let data = try? JSONSerialization.data(withJSONObject: summary, options: [.sortedKeys]),
       let s = String(data: data, encoding: .utf8) {
      print(s)
    }
    return ok ? 0 : 1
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
