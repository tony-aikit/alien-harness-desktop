import Foundation
import Observation

public struct ADEScheduleTask: Codable, Identifiable, Sendable, Hashable {
  public let id: String
  public var title: String
  public var cron: String
  public var prompt: String
  public var enabled: Bool
  public var lastRunEpoch: Int
  public var intervalSec: Int
  public var sessionMode: String

  public init(
    id: String = UUID().uuidString.prefix(8).lowercased(),
    title: String,
    cron: String,
    prompt: String,
    enabled: Bool = false,
    lastRunEpoch: Int = 0,
    intervalSec: Int = 604800,
    sessionMode: String = "fork-from-thread"
  ) {
    self.id = id
    self.title = title
    self.cron = cron
    self.prompt = prompt
    self.enabled = enabled
    self.lastRunEpoch = lastRunEpoch
    self.intervalSec = intervalSec
    self.sessionMode = sessionMode
  }

  private enum CodingKeys: String, CodingKey {
    case id, title, cron, prompt, enabled, lastRunEpoch, intervalSec, sessionMode
  }

  public init(from decoder: Decoder) throws {
    let c = try decoder.container(keyedBy: CodingKeys.self)
    self.id = try c.decode(String.self, forKey: .id)
    self.title = try c.decode(String.self, forKey: .title)
    self.cron = try c.decode(String.self, forKey: .cron)
    self.prompt = try c.decode(String.self, forKey: .prompt)
    self.enabled = try c.decode(Bool.self, forKey: .enabled)
    self.lastRunEpoch = try c.decode(Int.self, forKey: .lastRunEpoch)
    self.intervalSec = try c.decode(Int.self, forKey: .intervalSec)
    self.sessionMode = (try? c.decode(String.self, forKey: .sessionMode)) ?? "fork-from-thread"
  }

  public var intervalBadge: String {
    if intervalSec >= 86400 { return "\(intervalSec / 86400)d" }
    if intervalSec >= 3600 { return "\(intervalSec / 3600)h" }
    if intervalSec >= 60 { return "\(intervalSec / 60)m" }
    return "\(intervalSec)s"
  }
}

public struct ADEScheduleBridge: Sendable {
  public let manage: @Sendable (String, String, String, String, String, Int) -> String

  public init(manage: @escaping @Sendable (String, String, String, String, String, Int) -> String) {
    self.manage = manage
  }
}

@MainActor
@Observable
public final class AutomationStore {
  public var tasks: [ADEScheduleTask] = []
  public var notice: String = ""
  public var draftTitle: String = ""
  public var draftCron: String = "0 17 * * 5"
  public var draftPrompt: String = ""
  public var draftIntervalSec: Int = 604800
  public var draftSessionMode: String = "fork-from-thread"
  public var onTriggerPrompt: ((String) -> Void)?
  public var onTriggerScheduled: ((ADEScheduleTask, AgulSessionPlan) -> Void)?
  public var getCurrentSessionId: (() -> String)?

  private let fileUrl: URL
  private let agulKernel: AgulDesktopKernel
  private var tickerTask: Task<Void, Never>?

  public init(agulKernel: AgulDesktopKernel, configRootOverride: String? = nil) {
    self.agulKernel = agulKernel
    let root: URL
    if let ov = configRootOverride, !ov.isEmpty {
      root = URL(fileURLWithPath: ov, isDirectory: true)
    } else {
      root = FileManager.default.homeDirectoryForCurrentUser
        .appendingPathComponent(".config", isDirectory: true)
        .appendingPathComponent("alien-harness-desktop", isDirectory: true)
    }
    self.fileUrl = root.appendingPathComponent("schedules.json")
    try? FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    if let loaded = Self.load(from: fileUrl) {
      self.tasks = loaded
    } else {
      self.tasks = [
        ADEScheduleTask(
          id: "repo-maintainer-self-audit",
          title: "Repo Maintainer self-dogfood dry-run audit",
          cron: "0 9 * * 1",
          prompt: "Run /verify and dry-run Repo Maintainer vitals audit on this fork.",
          enabled: true,
          lastRunEpoch: 0,
          intervalSec: 86400
        ),
        ADEScheduleTask(
          id: "weekly-audit",
          title: "Weekly repository audit",
          cron: "0 17 * * 5",
          prompt: "Summarize workspace status, open changes, and token cache hit rate.",
          enabled: false,
          lastRunEpoch: 0,
          intervalSec: 604800
        )
      ]
      save()
    }
  }

  public func startTicker() {
    tickerTask?.cancel()
    tickerTask = Task { @MainActor [weak self] in
      while !Task.isCancelled {
        try? await Task.sleep(nanoseconds: 30_000_000_000)
        guard let self = self, !Task.isCancelled else { break }
        self.checkDueAndRun(nowEpoch: Int(Date().timeIntervalSince1970))
      }
    }
  }

  public func stopTicker() {
    tickerTask?.cancel()
    tickerTask = nil
  }

  public func save() {
    let enc = JSONEncoder()
    enc.outputFormatting = [.prettyPrinted, .sortedKeys]
    if let data = try? enc.encode(tasks) {
      try? data.write(to: fileUrl, options: .atomic)
      try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: fileUrl.path)
    }
  }

  private static func load(from url: URL) -> [ADEScheduleTask]? {
    guard let data = try? Data(contentsOf: url) else { return nil }
    return try? JSONDecoder().decode([ADEScheduleTask].self, from: data)
  }

  @discardableResult
  public func createTask(title: String, cron: String, prompt: String, intervalSec: Int, enabled: Bool = false, sessionMode: String = "fork-from-thread") -> (ok: Bool, reason: String) {
    let id = "sch-\(UUID().uuidString.prefix(6).lowercased())"
    let t = title.trimmingCharacters(in: .whitespacesAndNewlines)
    let c = cron.trimmingCharacters(in: .whitespacesAndNewlines)
    let p = prompt.trimmingCharacters(in: .whitespacesAndNewlines)
    let m = sessionMode.trimmingCharacters(in: .whitespacesAndNewlines)
    let check = agulKernel.schedValidate(id: id, title: t, cron: c, prompt: p, enabled: enabled, intervalSec: intervalSec, sessionMode: m)
    guard check.valid else {
      notice = "Rejected: \(check.reason)"
      return (false, check.reason)
    }
    let item = ADEScheduleTask(id: id, title: t, cron: c, prompt: p, enabled: enabled, lastRunEpoch: 0, intervalSec: intervalSec, sessionMode: m)
    tasks.insert(item, at: 0)
    save()
    notice = "Created '\(t)' (\(m))"
    return (true, check.reason)
  }

  public func toggleTask(id: String) -> Bool {
    guard let idx = tasks.firstIndex(where: { $0.id == id }) else { return false }
    tasks[idx].enabled.toggle()
    save()
    notice = "\(tasks[idx].title): \(tasks[idx].enabled ? "enabled" : "paused")"
    return true
  }

  public func deleteTask(id: String) -> Bool {
    let before = tasks.count
    tasks.removeAll { $0.id == id }
    guard tasks.count != before else { return false }
    save()
    notice = "Deleted schedule '\(id)'"
    return true
  }

  private func dispatchScheduledTask(_ task: ADEScheduleTask, nowEpoch: Int) {
    let curSid = getCurrentSessionId?() ?? ""
    let plan = agulKernel.schedPlanSession(schedId: task.id, sessionMode: task.sessionMode, currentSessionId: curSid, nowSec: nowEpoch)
    if let handler = onTriggerScheduled {
      handler(task, plan)
    } else {
      if !plan.rpcPrelude.isEmpty {
        onTriggerPrompt?(plan.rpcPrelude)
      }
      onTriggerPrompt?(task.prompt)
    }
  }

  public func runNow(id: String) {
    guard let idx = tasks.firstIndex(where: { $0.id == id }) else { return }
    let now = Int(Date().timeIntervalSince1970)
    tasks[idx].lastRunEpoch = now
    let task = tasks[idx]
    save()
    notice = "Triggered '\(task.title)' (\(task.sessionMode))"
    dispatchScheduledTask(task, nowEpoch: now)
  }

  public func checkDueAndRun(nowEpoch: Int) {
    var changed = false
    for idx in tasks.indices {
      let t = tasks[idx]
      guard t.enabled else { continue }
      if agulKernel.schedDue(enabled: t.enabled, lastRun: t.lastRunEpoch, intervalSec: t.intervalSec, nowSec: nowEpoch) {
        tasks[idx].lastRunEpoch = nowEpoch
        changed = true
        dispatchScheduledTask(tasks[idx], nowEpoch: nowEpoch)
      }
    }
    if changed { save() }
  }
}
