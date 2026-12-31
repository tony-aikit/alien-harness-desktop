import Foundation

public struct AgulConnectPlan: Sendable {
  public let liveLlmEnabled: Bool
  public let writable: Bool
  public let args: [String]
}

public struct AgulPromptRoute: Sendable {
  public let action: String
  public let message: String
  public let objective: String
}

public struct AgulLayoutResult: Sendable {
  public let valid: Bool
  public let leftWidth: Int
  public let centerWidth: Int
  public let rightWidth: Int
}

public struct AgulProtocolPromptPlan: Sendable {
  public let action: String
  public let message: String
  public let objective: String
  public let liveLlmEnabled: Bool
  public let args: [String]
}

public struct AgulGuardVerdict: Sendable {
  public let decision: String
  public let risk: String
  public let ruleId: String
  public let reason: String
}

public struct AgulSandboxPlan: Sendable {
  public let allowed: Bool
  public let backend: String
  public let argv: [String]
  public let reason: String
}

public struct AgulSessionPlan: Sendable {
  public let mode: String
  public let parentId: String
  public let sessionId: String
  public let rpcPrelude: String
}

/// Thread-safe client for the persistent Pure-Alien AGUL Desktop JSONL kernel
/// (`alien-harness-desktop --serve-kernel`). Uses synchronous line I/O under NSLock
/// so there is no readabilityHandler EOF spin-loop.
public final class AgulDesktopKernel: @unchecked Sendable {
  private let lock = NSLock()
  private var process: Process?
  private var stdinHandle: FileHandle?
  private var stdoutHandle: FileHandle?
  private var readBuf = Data()
  private var reqCounter: Int = 0
  private var active: Bool = false
  private let binaryPath: String?

  public init(workspacePath: String, explicitPath: String? = nil) {
    self.binaryPath = Self.locateBinary(workspacePath: workspacePath, explicitPath: explicitPath)
    if self.binaryPath != nil {
      self.startLockedIfNeeded()
    }
  }

  /// Uses only the kernel shipped with the app, or the one named by the person starting it. The usual
  /// lookup also tries the workspace, which would let a checked-out repository supply its own judge.
  init(shippedOnly explicitPath: String?) {
    let options = [explicitPath, Bundle.main.resourceURL?.appendingPathComponent("alien-harness-desktop").path]
    self.binaryPath = options.compactMap { $0 }.first { FileManager.default.isExecutableFile(atPath: $0) }
    if self.binaryPath != nil {
      self.startLockedIfNeeded()
    }
  }

  deinit {
    shutdown()
  }

  public var isPureAlienActive: Bool {
    lock.lock()
    let v = active
    lock.unlock()
    return v
  }

  public static func locateBinary(workspacePath: String, explicitPath: String? = nil) -> String? {
    let fm = FileManager.default
    var candidates: [String] = []
    if let ex = explicitPath, !ex.isEmpty { candidates.append(ex) }
    if let res = Bundle.main.resourceURL?.appendingPathComponent("alien-harness-desktop").path {
      candidates.append(res)
    }
    candidates.append(URL(fileURLWithPath: workspacePath).appendingPathComponent("build/alien-harness-desktop").path)
    candidates.append(URL(fileURLWithPath: fm.currentDirectoryPath).appendingPathComponent("build/alien-harness-desktop").path)
    for c in candidates where fm.isExecutableFile(atPath: c) {
      return c
    }
    return nil
  }

  public func shutdown() {
    lock.lock()
    shutdownLocked()
    lock.unlock()
  }

  private func shutdownLocked() {
    active = false
    let oldProc = process
    let oldIn = stdinHandle
    process = nil
    stdinHandle = nil
    stdoutHandle = nil
    readBuf.removeAll(keepingCapacity: false)
    try? oldIn?.close()
    if let p = oldProc, p.isRunning {
      p.terminate()
    }
  }

  private func startLockedIfNeeded() {
    if let p = process, p.isRunning, active { return }
    guard let bin = binaryPath, FileManager.default.isExecutableFile(atPath: bin) else {
      active = false
      return
    }
    shutdownLocked()

    let proc = Process()
    proc.executableURL = URL(fileURLWithPath: bin)
    proc.arguments = ["--serve-kernel"]
    let inPipe = Pipe()
    inPipe.ignoreSigpipe()
    let outPipe = Pipe()
    let errPipe = Pipe()
    proc.standardInput = inPipe
    proc.standardOutput = outPipe
    proc.standardError = errPipe

    do {
      try proc.run()
      self.process = proc
      self.stdinHandle = inPipe.fileHandleForWriting
      self.stdoutHandle = outPipe.fileHandleForReading
      self.readBuf.removeAll(keepingCapacity: true)
      if let pong = callRawLocked(["op": "ping"]),
         (pong["ok"] as? Bool) == true,
         (pong["engine"] as? String) == "agul-desktop-pure-alien" {
        self.active = true
      } else {
        shutdownLocked()
      }
    } catch {
      shutdownLocked()
    }
  }

  private func readLineLocked() -> String? {
    guard let out = stdoutHandle else { return nil }
    while true {
      if let nl = readBuf.firstIndex(of: 10) {
        let lineData = readBuf[..<nl]
        readBuf.removeSubrange(...nl)
        return String(decoding: lineData, as: UTF8.self)
      }
      let chunk = out.availableData
      if chunk.isEmpty {
        return nil
      }
      readBuf.append(chunk)
    }
  }

  private func callRawLocked(_ payload: [String: Any]) -> [String: Any]? {
    guard let inH = stdinHandle else { return nil }
    reqCounter += 1
    var body = payload
    body["id"] = String(reqCounter)
    guard let data = try? JSONSerialization.data(withJSONObject: body, options: [.withoutEscapingSlashes]) else {
      return nil
    }
    var framed = data
    framed.append(10)
    do {
      try inH.write(contentsOf: framed)
    } catch {
      active = false
      return nil
    }
    guard let line = readLineLocked(),
          let respData = line.data(using: .utf8),
          let obj = (try? JSONSerialization.jsonObject(with: respData)) as? [String: Any] else {
      active = false
      return nil
    }
    return obj
  }

  private func call(_ payload: [String: Any]) -> [String: Any]? {
    lock.lock()
    defer { lock.unlock() }
    startLockedIfNeeded()
    guard let obj = callRawLocked(payload), (obj["ok"] as? Bool) == true else {
      return nil
    }
    return obj
  }

  public func planConnect(
    provider: String,
    model: String,
    apiBase: String,
    apiDialect: String,
    apiKeyEnv: String,
    hasKey: Bool,
    mode: String,
    workspace: String,
    allowBash: Bool = false,
    sandboxMode: String = "off",
    sandboxNetAllow: Bool = false,
    skillsDir: String = "",
    allowWebFetch: Bool = false
  ) -> AgulConnectPlan {
    if let resp = call([
      "op": "plan_connect",
      "provider": provider,
      "model": model,
      "apiBase": apiBase,
      "apiDialect": apiDialect,
      "apiKeyEnv": apiKeyEnv,
      "hasKey": hasKey,
      "mode": mode,
      "workspace": workspace,
      "allowBash": allowBash,
      "sandboxMode": sandboxMode,
      "sandboxNetAllow": sandboxNetAllow,
      "skillsDir": skillsDir,
      "allowWebFetch": allowWebFetch,
    ]),
       let live = resp["liveLlmEnabled"] as? Bool,
       let writable = resp["writable"] as? Bool,
       let args = resp["args"] as? [String] {
      return AgulConnectPlan(liveLlmEnabled: live, writable: writable, args: args)
    }
    // Fail-closed minimal fallback only if kernel binary is absent.
    let live = hasKey || provider == "ollama" || provider == "alien-candle"
    let wireProvider = (provider == "alien-candle") ? "openai" : provider
    let writable = (mode == "act" || mode == "architect")
    var args = ["--mode", "rpc", "--no-session", "--provider", wireProvider, "--model", model, "--api-dialect", apiDialect, "--workspace", workspace]
    if live {
      if !apiBase.isEmpty { args.append(contentsOf: ["--api-base", apiBase]) }
      if !apiKeyEnv.isEmpty { args.append(contentsOf: ["--api-key-env", apiKeyEnv]) }
      args.append("--live-llm")
    }
    if writable { args.append("--allow-write") }
    if writable || allowBash { args.append("--allow-bash") }
    if sandboxMode == "auto" || sandboxMode == "strict" {
      args.append(contentsOf: ["--sandbox", sandboxMode, "--sandbox-net", sandboxNetAllow ? "allow" : "deny"])
    }
    if !skillsDir.isEmpty { args.append(contentsOf: ["--skills-dir", skillsDir]) }
    if allowWebFetch { args.append("--allow-web-fetch") }
    return AgulConnectPlan(liveLlmEnabled: live, writable: writable, args: args)
  }

  /// Ask the developer gate rules (dev_gate.aln). Nil means the kernel is down; callers must treat that as a failure.
  func devGate(_ op: String, _ fields: [String: Any]) -> [String: Any]? {
    call(fields.merging(["op": op]) { _, new in new })
  }

  public func ggCheckCommand(
    command: String,
    allowTerminal: Bool,
    sandboxActive: Bool
  ) -> AgulGuardVerdict {
    if let resp = call([
      "op": "gg_check_command",
      "command": command,
      "allowTerminal": allowTerminal,
      "sandboxActive": sandboxActive,
    ]),
       let decision = resp["decision"] as? String,
       let risk = resp["risk"] as? String,
       let ruleId = resp["ruleId"] as? String,
       let reason = resp["reason"] as? String {
      return AgulGuardVerdict(decision: decision, risk: risk, ruleId: ruleId, reason: reason)
    }
    return AgulGuardVerdict(decision: "deny", risk: "critical", ruleId: "gg-kernel-offline", reason: "grailguard kernel unavailable (fail-closed)")
  }

  public func ggVetSkill(
    skillId: String,
    sourceUrl: String,
    body: String,
    autoInstall: Bool
  ) -> AgulGuardVerdict {
    if let resp = call([
      "op": "gg_vet_skill",
      "skillId": skillId,
      "sourceUrl": sourceUrl,
      "body": body,
      "autoInstall": autoInstall,
    ]),
       let decision = resp["decision"] as? String,
       let risk = resp["risk"] as? String,
       let ruleId = resp["ruleId"] as? String,
       let reason = resp["reason"] as? String {
      return AgulGuardVerdict(decision: decision, risk: risk, ruleId: ruleId, reason: reason)
    }
    return AgulGuardVerdict(decision: "deny", risk: "critical", ruleId: "gg-kernel-offline", reason: "grailguard kernel unavailable (fail-closed)")
  }

  public func ggScanText(text: String) -> AgulGuardVerdict {
    if let resp = call([
      "op": "gg_scan_text",
      "text": text,
    ]),
       let decision = resp["decision"] as? String,
       let risk = resp["risk"] as? String,
       let ruleId = resp["ruleId"] as? String,
       let reason = resp["reason"] as? String {
      return AgulGuardVerdict(decision: decision, risk: risk, ruleId: ruleId, reason: reason)
    }
    return AgulGuardVerdict(decision: "deny", risk: "critical", ruleId: "gg-kernel-offline", reason: "grailguard kernel unavailable (fail-closed)")
  }

  public func ggPlanSandbox(
    backend: String,
    systemName: String,
    workspace: String,
    profile: String,
    writable: Bool,
    netAllow: Bool
  ) -> AgulSandboxPlan {
    if let resp = call([
      "op": "gg_plan_sandbox",
      "backend": backend,
      "systemName": systemName,
      "workspace": workspace,
      "profile": profile,
      "writable": writable,
      "netAllow": netAllow,
    ]),
       let allowed = resp["allowed"] as? Bool,
       let be = resp["backend"] as? String,
       let argv = resp["argv"] as? [String],
       let reason = resp["reason"] as? String {
      return AgulSandboxPlan(allowed: allowed, backend: be, argv: argv, reason: reason)
    }
    return AgulSandboxPlan(allowed: false, backend: "denied", argv: [], reason: "grailguard kernel unavailable (fail-closed)")
  }

  public func schedValidate(
    id: String,
    title: String,
    cron: String,
    prompt: String,
    enabled: Bool,
    intervalSec: Int,
    sessionMode: String = "fork-from-thread"
  ) -> (valid: Bool, reason: String) {
    if let resp = call([
      "op": "sched_validate",
      "schedId": id,
      "title": title,
      "cron": cron,
      "prompt": prompt,
      "enabled": enabled,
      "lastRun": 0,
      "intervalSec": intervalSec,
      "sessionMode": sessionMode,
    ]),
       let valid = resp["valid"] as? Bool,
       let reason = resp["reason"] as? String {
      return (valid, reason)
    }
    return (false, "scheduler kernel unavailable (fail-closed)")
  }

  public func schedPlanSession(
    schedId: String,
    sessionMode: String,
    currentSessionId: String,
    nowSec: Int
  ) -> AgulSessionPlan {
    if let resp = call([
      "op": "sched_plan_session",
      "schedId": schedId,
      "sessionMode": sessionMode,
      "currentSessionId": currentSessionId,
      "nowSec": nowSec,
    ]),
       let mode = resp["mode"] as? String,
       let parentId = resp["parentId"] as? String,
       let sessionId = resp["sessionId"] as? String,
       let rpcPrelude = resp["rpcPrelude"] as? String {
      return AgulSessionPlan(mode: mode, parentId: parentId, sessionId: sessionId, rpcPrelude: rpcPrelude)
    }
    if sessionMode == "fork-from-thread" && !currentSessionId.isEmpty {
      let sid = "fork-\(schedId)-\(nowSec)"
      return AgulSessionPlan(mode: "fork-from-thread", parentId: currentSessionId, sessionId: sid, rpcPrelude: "/fork \(sid)")
    }
    if sessionMode == "current-thread" {
      return AgulSessionPlan(mode: "current-thread", parentId: currentSessionId, sessionId: currentSessionId, rpcPrelude: "")
    }
    return AgulSessionPlan(mode: "new-session", parentId: "", sessionId: "sess-\(schedId)-\(nowSec)", rpcPrelude: "/reset")
  }

  public func schedDue(enabled: Bool, lastRun: Int, intervalSec: Int, nowSec: Int) -> Bool {
    if let resp = call([
      "op": "sched_due",
      "enabled": enabled,
      "lastRun": lastRun,
      "intervalSec": intervalSec,
      "nowSec": nowSec,
    ]),
       let due = resp["due"] as? Bool {
      return due
    }
    return false
  }

  public func diffStats(diffText: String) -> (files: Int, added: Int, removed: Int) {
    if let resp = call(["op": "diff_stats", "diff": diffText]),
       let f = resp["files"] as? Int,
       let a = resp["added"] as? Int,
       let r = resp["removed"] as? Int {
      return (f, a, r)
    }
    var files = 0, added = 0, removed = 0
    for line in diffText.split(separator: "\n", omittingEmptySubsequences: false) {
      if line.hasPrefix("diff --git ") { files += 1 }
      else if line.hasPrefix("+") && !line.hasPrefix("+++ ") { added += 1 }
      else if line.hasPrefix("-") && !line.hasPrefix("--- ") { removed += 1 }
    }
    return (files, added, removed)
  }

  public func routePrompt(
    prompt: String,
    liveLlmEnabled: Bool,
    workspace: String,
    goalRound: Int,
    goalMaxRounds: Int
  ) -> AgulPromptRoute {
    if let resp = call([
      "op": "route_prompt",
      "prompt": prompt,
      "liveLlmEnabled": liveLlmEnabled,
      "workspace": workspace,
      "goalRound": goalRound,
      "goalMaxRounds": goalMaxRounds,
    ]),
       let action = resp["action"] as? String,
       let message = resp["message"] as? String,
       let objective = resp["objective"] as? String {
      return AgulPromptRoute(action: action, message: message, objective: objective)
    }
    return AgulPromptRoute(action: liveLlmEnabled ? "send-live-prompt" : "missing-key", message: liveLlmEnabled ? prompt : "", objective: "")
  }

  public func solveLayout(
    width: Int,
    leftWidth: Int,
    rightWidth: Int,
    showLeft: Bool = true,
    showRight: Bool = true
  ) -> AgulLayoutResult {
    if let resp = call([
      "op": "solve_layout",
      "width": width,
      "leftWidth": leftWidth,
      "rightWidth": rightWidth,
      "showLeft": showLeft,
      "showRight": showRight,
    ]),
       let valid = resp["valid"] as? Bool,
       let lw = resp["leftWidth"] as? Int,
       let cw = resp["centerWidth"] as? Int,
       let rw = resp["rightWidth"] as? Int {
      return AgulLayoutResult(valid: valid, leftWidth: lw, centerWidth: cw, rightWidth: rw)
    }
    let tw = max(960, width)
    let lw = showLeft ? min(max(leftWidth, 220), 360) : 0
    let rw = showRight ? min(max(rightWidth, 260), 440) : 0
    let divs = (showLeft ? 5 : 0) + (showRight ? 5 : 0)
    let raw = tw - lw - rw - divs
    return AgulLayoutResult(valid: raw >= 360, leftWidth: lw, centerWidth: max(360, raw), rightWidth: rw)
  }

  public func maskSecrets(_ text: String) -> String {
    if let resp = call(["op": "mask_secrets", "text": text]),
       let masked = resp["text"] as? String {
      return masked
    }
    return ADESecretMasker.mask(text)
  }

  public func computeCacheHitPct(inputTokens: Int, cacheReadTokens: Int) -> Int {
    if let resp = call([
      "op": "usage_calc",
      "inputTokens": inputTokens,
      "cacheReadTokens": cacheReadTokens,
    ]),
       let pct = resp["cacheHitPct"] as? Int {
      return pct
    }
    let denom = max(0, inputTokens) + max(0, cacheReadTokens)
    guard denom > 0 else { return 0 }
    return Int((Double(max(0, cacheReadTokens)) * 100.0 / Double(denom)).rounded())
  }

  public func planProtocolPrompt(
    prompt: String,
    provider: String,
    model: String,
    apiBase: String,
    apiDialect: String,
    apiKeyEnv: String,
    hasKey: Bool,
    workspace: String
  ) -> AgulProtocolPromptPlan {
    if let resp = call([
      "op": "protocol_plan",
      "prompt": prompt,
      "provider": provider,
      "model": model,
      "apiBase": apiBase,
      "apiDialect": apiDialect,
      "apiKeyEnv": apiKeyEnv,
      "hasKey": hasKey,
      "workspace": workspace,
    ]),
       let action = resp["action"] as? String,
       let message = resp["message"] as? String,
       let objective = resp["objective"] as? String,
       let live = resp["liveLlmEnabled"] as? Bool,
       let args = resp["args"] as? [String] {
      return AgulProtocolPromptPlan(
        action: action,
        message: message,
        objective: objective,
        liveLlmEnabled: live,
        args: args
      )
    }
    let rt = routePrompt(prompt: prompt, liveLlmEnabled: hasKey || provider == "ollama" || provider == "alien-candle", workspace: workspace, goalRound: 1, goalMaxRounds: 8)
    let useLive = (rt.action == "send-live-goal" || rt.action == "send-live-prompt")
    let pl = planConnect(provider: provider, model: model, apiBase: apiBase, apiDialect: apiDialect, apiKeyEnv: apiKeyEnv, hasKey: useLive && hasKey, mode: "plan", workspace: workspace)
    return AgulProtocolPromptPlan(action: rt.action, message: rt.message, objective: rt.objective, liveLlmEnabled: pl.liveLlmEnabled, args: pl.args)
  }

  public func maintPolicy(forkRepo: String, upstreamRepo: String, targetRepo: String, isWrite: Bool, dryRun: Bool = true) -> (allowed: Bool, upstreamReadOnly: Bool, dryRun: Bool, rateCapRpm: Int) {
    if let resp = call([
      "op": "maint_policy",
      "forkRepo": forkRepo,
      "upstreamRepo": upstreamRepo,
      "targetRepo": targetRepo,
      "isWrite": isWrite,
      "dryRun": dryRun,
    ]),
       let allowed = resp["allowed"] as? Bool,
       let ro = resp["upstreamReadOnly"] as? Bool,
       let dr = resp["dryRun"] as? Bool,
       let rpm = resp["rateCapRpm"] as? Int {
      return (allowed, ro, dr, rpm)
    }
    let allowed = !isWrite || (!dryRun && targetRepo == forkRepo && targetRepo != upstreamRepo)
    return (allowed, true, dryRun, 20)
  }

  public func maintScoreIssue(impact: Int, confidence: Int, effort: Int, security: Bool = false) -> (scoreBps: Int, tier: String) {
    if let resp = call([
      "op": "maint_score_issue",
      "impact": impact,
      "confidence": confidence,
      "effort": effort,
      "security": security,
    ]),
       let bps = resp["scoreBps"] as? Int,
       let tier = resp["tier"] as? String {
      return (bps, tier)
    }
    let im = min(max(impact, 1), 5)
    let co = min(max(confidence, 1), 5)
    let ef = min(max(effort, 1), 5)
    let bps = (im * co * 100) / ef
    let tier = security ? "s0" : (bps >= 1000 ? "s1" : (bps >= 400 ? "s2" : "s3"))
    return (bps, tier)
  }

  public func maintVerdict(prevBps: Int, currBps: Int, pitBps: Int, unviable: Int = 0, ssotOk: Bool = true, secOk: Bool = true) -> (verdict: String, code: String, deltaBps: Int, ratchetOk: Bool) {
    if let resp = call([
      "op": "maint_verdict",
      "prevBps": prevBps,
      "currBps": currBps,
      "pitBps": pitBps,
      "unviable": unviable,
      "ssotOk": ssotOk,
      "secOk": secOk,
    ]),
       let v = resp["verdict"] as? String,
       let code = resp["code"] as? String,
       let delta = resp["deltaBps"] as? Int,
       let ok = resp["ratchetOk"] as? Bool {
      return (v, code, delta, ok)
    }
    let delta = currBps - prevBps
    if !ssotOk { return ("block", "ssot-violation", delta, delta >= 0) }
    if !secOk { return ("block", "security-hygiene-failed", delta, delta >= 0) }
    if unviable > 0 { return ("block", "unviable-mutants", delta, delta >= 0) }
    if delta < 0 { return ("block", "vitals-regression", delta, false) }
    if pitBps < 9000 { return ("warn", "pit-below-9000", delta, true) }
    return ("pass", "ok", delta, true)
  }
}
