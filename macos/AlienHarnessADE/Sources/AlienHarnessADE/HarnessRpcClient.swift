import Foundation
import Observation

public struct ADEChatMessage: Identifiable, Sendable {
  public let id: UUID
  public let role: String
  public var content: String
  public var reasoning: String
  public let timestamp: Date

  public init(role: String, content: String, reasoning: String = "") {
    self.id = UUID()
    self.role = role
    self.content = content
    self.reasoning = reasoning
    self.timestamp = Date()
  }
}

public struct ADEActionCard: Identifiable, Sendable {
  public let id: String
  public let title: String
  public let tool: String
  public let risk: String
  public var status: String
  public var selectedOption: Int
  public let options: [String]
}

public struct ADEPluginItem: Identifiable, Sendable {
  public let id: String
  public let title: String
  public let slot: String
  public let core: Bool
  public let tier: String
  public var enabled: Bool
  public let contract: String
}

public struct ADECommandItem: Identifiable, Sendable {
  public var id: String { name }
  public let name: String
  public let description: String
  public let source: String
}

public struct ADEGoalProgress: Sendable {
  public var goalId: String = "ade-parity"
  public var round: Int = 1
  public var maxRounds: Int = 8
  public var checksPassed: Int = 4
  public var checksRequired: Int = 6
  public var status: String = "running"
  public var spentMicroUsd: Int = 1200
  public var budgetMicroUsd: Int = 50000

  public var percent: Double {
    guard checksRequired > 0 else { return 0 }
    return min(100.0, max(0.0, Double(checksPassed) * 100.0 / Double(checksRequired)))
  }
}

public struct ADELaneStatus: Identifiable, Sendable {
  public let id: String
  public let role: String
  public let state: String
  public let model: String
}

public enum ADESecretMasker {
  private static let prefixes = ["sk-", "ghp_", "AIza", "AKIA"]

  public static func mask(_ input: String) -> String {
    var out = input
    for pfx in prefixes {
      out = maskPrefix(out, prefix: pfx, replacement: "[REDACTED]")
    }
    out = maskPrefix(out, prefix: "Bearer ", replacement: "Bearer [REDACTED]")
    return out
  }

  private static func isTokenChar(_ c: Character) -> Bool {
    guard let a = c.asciiValue else { return false }
    return (a >= 65 && a <= 90)
      || (a >= 97 && a <= 122)
      || (a >= 48 && a <= 57)
      || a == 46 || a == 95 || a == 45
  }

  private static func maskPrefix(_ text: String, prefix: String, replacement: String) -> String {
    var result = ""
    var idx = text.startIndex
    while idx < text.endIndex {
      if text[idx...].hasPrefix(prefix) {
        let tokStart = text.index(idx, offsetBy: prefix.count)
        var tokEnd = tokStart
        while tokEnd < text.endIndex && isTokenChar(text[tokEnd]) {
          tokEnd = text.index(after: tokEnd)
        }
        let tokLen = text.distance(from: tokStart, to: tokEnd)
        if tokLen >= 8 {
          result.append(replacement)
          idx = tokEnd
          continue
        }
      }
      result.append(text[idx])
      idx = text.index(after: idx)
    }
    return result
  }
}

public enum ADERpcRouteKind: String, Sendable {
  case chatStream = "chat-stream"
  case chatReasoning = "chat-reasoning"
  case chatMessageEnd = "chat-message-end"
  case approvalModal = "approval-modal"
  case toolActivity = "tool-activity"
  case statusBusy = "status-busy"
  case statusIdle = "status-idle"
  case response = "response"
  case ignore = "ignore"
  case invalid = "invalid"
}

public enum ADERpcParser {
  public static func classify(_ line: String) -> (ADERpcRouteKind, [String: Any]?) {
    let trimmed = line.trimmingCharacters(in: .whitespacesAndNewlines)
    guard !trimmed.isEmpty else { return (.ignore, nil) }
    guard let data = trimmed.data(using: .utf8),
          let raw = try? JSONSerialization.jsonObject(with: data),
          let obj = raw as? [String: Any],
          let type = obj["type"] as? String else {
      return (.invalid, nil)
    }
    switch type {
    case "response":
      return (.response, obj)
    case "agent_start", "turn_start":
      return (.statusBusy, obj)
    case "agent_settled":
      return (.statusIdle, obj)
    case "agent_end", "turn_end":
      return (.chatMessageEnd, obj)
    case "tool_execution_start", "tool_execution_end":
      return (.toolActivity, obj)
    case "approval_request":
      return (.approvalModal, obj)
    case "message_update":
      if let ame = obj["assistantMessageEvent"] as? [String: Any],
         let kind = ame["type"] as? String {
        if kind == "thinking_delta" { return (.chatReasoning, obj) }
        if kind == "text_delta" { return (.chatStream, obj) }
      }
      return (.ignore, obj)
    default:
      return (.ignore, obj)
    }
  }
}

@MainActor
@Observable
public final class HarnessRpcClient {
  public var connected: Bool = false
  public var busy: Bool = false
  public var sessionId: String = "disconnected"
  public var modelId: String = "deepseek-flash"
  public var provider: String = "deepseek"
  public var apiBase: String = "https://api.deepseek.com"
  public var apiDialect: String = "openai"
  public var apiKeyEnv: String = "DEEPSEEK_API_KEY"
  public var thinkingLevel: String = "high"
  public var activeMode: String = "plan"
  public var permissionPreset: String = "plan"
  public var agentPreset: String = "architect"
  public var invalidEventCount: Int = 0
  public var lastError: String = ""
  public var totalCostUsd: Double = 0.0
  public var cacheHitPct: Int = 0

  public var messages: [ADEChatMessage] = [
    ADEChatMessage(
      role: "assistant",
      content: "Alien Harness ADE connected over Pure-Alien JSONL RPC. Switch panes via Cmd+K, Cmd+B, Cmd+J, or Cmd+Shift+G.",
      reasoning: "Initialized clean-room ADE shell with AGUL Desktop IR (13 panes, 6 scoped keybindings)."
    )
  ]
  public var actionCards: [ADEActionCard] = [
    ADEActionCard(
      id: "card-1",
      title: "Run Pure-Alien PIT gate across 6 leaf plugins",
      tool: "bash",
      risk: "medium",
      status: "pending",
      selectedOption: -1,
      options: ["Run -O2 + PIT", "Check Only"]
    )
  ]
  public var plugins: [ADEPluginItem] = [
    ADEPluginItem(id: "files", title: "Workspace Files", slot: "left", core: true, tier: "read", enabled: true, contract: "workspace-files"),
    ADEPluginItem(id: "sessions", title: "Sessions & Worktrees", slot: "left", core: true, tier: "read", enabled: true, contract: "session-panel"),
    ADEPluginItem(id: "plugins", title: "Plugin Manager", slot: "left", core: true, tier: "read", enabled: true, contract: "plugin-manager"),
    ADEPluginItem(id: "chat", title: "Streaming Chat", slot: "center", core: true, tier: "read", enabled: true, contract: "chat-thread"),
    ADEPluginItem(id: "action-cards", title: "Action Cards", slot: "right", core: true, tier: "write", enabled: true, contract: "action-cards"),
    ADEPluginItem(id: "codegraph", title: "CodeGraph Explorer", slot: "right", core: false, tier: "read", enabled: true, contract: "codegraph-view"),
    ADEPluginItem(id: "goal", title: "Goal Round Driver", slot: "right", core: false, tier: "write", enabled: true, contract: "goal-driver"),
    ADEPluginItem(id: "team", title: "Agent Team Lanes", slot: "bottom", core: false, tier: "read", enabled: true, contract: "agent-team"),
    ADEPluginItem(id: "terminal", title: "Terminal Host", slot: "bottom", core: false, tier: "exec", enabled: true, contract: "terminal-host"),
    ADEPluginItem(id: "approval", title: "Approval Guard", slot: "modal", core: true, tier: "exec", enabled: true, contract: "approval-guard"),
  ]
  public var commands: [ADECommandItem] = []
  public var workspaceFiles: [String] = []
  public var toolLog: [String] = []
  public var terminalLines: [String] = ["$ alien-harness --mode rpc --no-session"]
  public var lanes: [ADELaneStatus] = [
    ADELaneStatus(id: "lead", role: "Coordinator", state: "ready", model: "gemini-2.5-pro"),
    ADELaneStatus(id: "graph", role: "CodeGraph", state: "idle", model: "local-db.graph"),
    ADELaneStatus(id: "guard", role: "Policy Gate", state: "armed", model: "caps-none"),
  ]
  public var goal: ADEGoalProgress = ADEGoalProgress()
  public var pendingApproval: ADEActionCard? = nil

  private var process: Process?
  private var stdinHandle: FileHandle?
  private var stdoutBuffer: String = ""
  private var reqCounter: Int = 0
  private var lastHarnessPath: String?
  private var lastApiKeyOverride: String?
  public private(set) var workspacePath: String

  public init(workspacePath: String = FileManager.default.currentDirectoryPath) {
    self.workspacePath = workspacePath
    self.reloadWorkspaceFiles()
  }

  public func reloadWorkspaceFiles() {
    let fm = FileManager.default
    guard let items = try? fm.contentsOfDirectory(atPath: workspacePath) else { return }
    self.workspaceFiles = items.filter { !$0.hasPrefix(".") }.sorted()
  }

  public func connect(
    harnessPath: String,
    provider: String? = nil,
    model: String? = nil,
    apiBase: String? = nil,
    apiDialect: String? = nil,
    apiKeyEnv: String? = nil,
    apiKeyOverride: String? = nil
  ) {
    disconnect()
    guard FileManager.default.isExecutableFile(atPath: harnessPath) else {
      lastError = "Harness binary not executable at \(harnessPath)"
      return
    }
    let effProvider = provider ?? self.provider
    let effModel = model ?? self.modelId
    let effBase = apiBase ?? self.apiBase
    let effDialect = apiDialect ?? self.apiDialect
    let effEnv = apiKeyEnv ?? self.apiKeyEnv

    self.provider = effProvider
    self.modelId = effModel
    self.apiBase = effBase
    self.apiDialect = effDialect
    self.apiKeyEnv = effEnv
    self.lastHarnessPath = harnessPath
    self.lastApiKeyOverride = apiKeyOverride

    var args = [
      "--mode", "rpc",
      "--no-session",
      "--provider", effProvider,
      "--model", effModel,
      "--api-dialect", effDialect,
      "--workspace", workspacePath,
    ]
    if !effBase.isEmpty {
      args.append(contentsOf: ["--api-base", effBase])
    }
    if !effEnv.isEmpty {
      args.append(contentsOf: ["--api-key-env", effEnv])
    }

    let proc = Process()
    proc.executableURL = URL(fileURLWithPath: harnessPath)
    proc.arguments = args
    if let ov = apiKeyOverride, !ov.isEmpty, !effEnv.isEmpty {
      var env = ProcessInfo.processInfo.environment
      env[effEnv] = ov
      proc.environment = env
    }
    let inPipe = Pipe()
    let outPipe = Pipe()
    let errPipe = Pipe()
    proc.standardInput = inPipe
    proc.standardOutput = outPipe
    proc.standardError = errPipe

    outPipe.fileHandleForReading.readabilityHandler = { [weak self] handle in
      let chunk = handle.availableData
      if chunk.isEmpty { return }
      if let text = String(data: chunk, encoding: .utf8) {
        Task { @MainActor in
          self?.ingestStdout(text)
        }
      }
    }

    do {
      try proc.run()
      self.process = proc
      self.stdinHandle = inPipe.fileHandleForWriting
      self.connected = true
      self.lastError = ""
      self.terminalLines.append("[rpc] connected pid=\(proc.processIdentifier) model=\(effProvider)/\(effModel)")
      self.sendCommand(type: "get_state")
      self.sendCommand(type: "get_commands")
    } catch {
      self.lastError = "Failed to launch harness: \(error.localizedDescription)"
      self.connected = false
    }
  }

  public func switchModel(
    provider: String,
    model: String,
    apiBase: String,
    apiDialect: String,
    apiKeyEnv: String,
    apiKeyOverride: String?
  ) {
    let needsReconnect =
      apiBase != self.apiBase
      || apiDialect != self.apiDialect
      || apiKeyEnv != self.apiKeyEnv
      || (apiKeyOverride?.isEmpty == false && apiKeyOverride != self.lastApiKeyOverride)

    if needsReconnect, let h = lastHarnessPath {
      connect(
        harnessPath: h,
        provider: provider,
        model: model,
        apiBase: apiBase,
        apiDialect: apiDialect,
        apiKeyEnv: apiKeyEnv,
        apiKeyOverride: apiKeyOverride
      )
      return
    }

    self.provider = provider
    self.modelId = model
    self.apiBase = apiBase
    self.apiDialect = apiDialect
    self.apiKeyEnv = apiKeyEnv
    if connected {
      sendCommand(type: "set_model", extra: ["provider": provider, "modelId": model])
    }
  }

  public func disconnect() {
    if let proc = process, proc.isRunning {
      proc.terminate()
    }
    process = nil
    stdinHandle = nil
    connected = false
  }

  public func sendCommand(type: String, extra: [String: Any] = [:]) {
    reqCounter += 1
    var payload: [String: Any] = ["id": String(reqCounter), "type": type]
    for (k, v) in extra { payload[k] = v }
    guard let data = try? JSONSerialization.data(withJSONObject: payload),
          var line = String(data: data, encoding: .utf8) else { return }
    line.append("\n")
    guard let out = stdinHandle, let bytes = line.data(using: .utf8) else { return }
    do {
      try out.write(contentsOf: bytes)
    } catch {
      lastError = "RPC write failed: \(error.localizedDescription)"
    }
  }

  public func sendPrompt(_ text: String) {
    let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
    guard !trimmed.isEmpty else { return }
    let masked = ADESecretMasker.mask(trimmed)
    messages.append(ADEChatMessage(role: "user", content: masked))
    if trimmed == "/compact" {
      sendCommand(type: "compact")
    } else if connected {
      sendCommand(type: "prompt", extra: ["message": trimmed])
    } else {
      messages.append(ADEChatMessage(role: "assistant", content: "[offline preview] Connect alien-harness --mode rpc to run live prompts."))
    }
  }

  public func togglePlugin(id: String) {
    guard let idx = plugins.firstIndex(where: { $0.id == id }) else { return }
    if plugins[idx].enabled && plugins[idx].core { return }
    plugins[idx].enabled.toggle()
  }

  public func decideCard(id: String, approve: Bool, optionIndex: Int = 0) {
    guard let idx = actionCards.firstIndex(where: { $0.id == id }) else { return }
    guard actionCards[idx].status == "pending" else { return }
    actionCards[idx].status = approve ? "approved" : "denied"
    actionCards[idx].selectedOption = approve ? optionIndex : -1
    if pendingApproval?.id == id { pendingApproval = nil }
    toolLog.append("[card] \(id) -> \(actionCards[idx].status)")
  }

  public func ingestStdout(_ chunk: String) {
    stdoutBuffer.append(chunk)
    while let nl = stdoutBuffer.firstIndex(of: "\n") {
      let line = String(stdoutBuffer[..<nl])
      stdoutBuffer = String(stdoutBuffer[stdoutBuffer.index(after: nl)...])
      handleLine(line)
    }
  }

  public func handleLine(_ line: String) {
    let (route, obj) = ADERpcParser.classify(line)
    switch route {
    case .invalid:
      invalidEventCount += 1
      terminalLines.append("[rpc:invalid] malformed JSONL rejected (fail-closed)")
    case .ignore:
      break
    case .statusBusy:
      busy = true
    case .statusIdle:
      busy = false
    case .chatMessageEnd:
      busy = false
    case .chatStream:
      if let ame = obj?["assistantMessageEvent"] as? [String: Any],
         let delta = ame["delta"] as? String {
        let masked = ADESecretMasker.mask(delta)
        if messages.last?.role == "assistant" {
          messages[messages.count - 1].content.append(masked)
        } else {
          messages.append(ADEChatMessage(role: "assistant", content: masked))
        }
      }
    case .chatReasoning:
      if let ame = obj?["assistantMessageEvent"] as? [String: Any],
         let delta = ame["delta"] as? String {
        let masked = ADESecretMasker.mask(delta)
        if messages.last?.role == "assistant" {
          messages[messages.count - 1].reasoning.append(masked)
        } else {
          messages.append(ADEChatMessage(role: "assistant", content: "", reasoning: masked))
        }
      }
    case .toolActivity:
      let tn = (obj?["toolName"] as? String) ?? "tool"
      let ev = (obj?["type"] as? String) ?? "tool"
      toolLog.append("[\(ev)] \(tn)")
    case .approvalModal:
      let cid = (obj?["id"] as? String) ?? UUID().uuidString
      let tool = (obj?["toolName"] as? String) ?? "exec"
      let summary = ADESecretMasker.mask((obj?["summary"] as? String) ?? "Tool execution requires approval")
      let card = ADEActionCard(id: cid, title: summary, tool: tool, risk: "high", status: "pending", selectedOption: -1, options: ["Approve", "Deny"])
      actionCards.insert(card, at: 0)
      pendingApproval = card
    case .response:
      handleResponse(obj ?? [:])
    }
  }

  private func handleResponse(_ obj: [String: Any]) {
    let cmd = (obj["command"] as? String) ?? ""
    guard let data = obj["data"] as? [String: Any] else { return }
    if cmd == "get_state" {
      if let sid = data["sessionId"] as? String { self.sessionId = sid }
      if let th = data["thinkingLevel"] as? String { self.thinkingLevel = th }
      if let m = data["model"] as? [String: Any] {
        self.modelId = (m["id"] as? String) ?? self.modelId
        self.provider = (m["provider"] as? String) ?? self.provider
      }
      terminalLines.append("[rpc:state] session=\(sessionId) model=\(provider)/\(modelId)")
    } else if cmd == "get_commands" {
      if let arr = data["commands"] as? [[String: Any]] {
        self.commands = arr.compactMap { item in
          guard let name = item["name"] as? String else { return nil }
          return ADECommandItem(
            name: "/\(name)",
            description: (item["description"] as? String) ?? "",
            source: (item["source"] as? String) ?? "extension"
          )
        }
        terminalLines.append("[rpc:commands] loaded \(commands.count) commands")
      }
    }
  }
}
