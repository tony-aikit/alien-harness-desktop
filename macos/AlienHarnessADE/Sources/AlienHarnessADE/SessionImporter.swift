import Foundation
import Observation
import SwiftUI

public enum SessionSourceKind: String, CaseIterable, Identifiable, Codable, Sendable {
  case alienHarness = "alien-harness"
  case claudeCode = "claude-code"
  case antigravity = "antigravity"
  case dsh = "dsh"
  case codex = "codex"
  case cursor = "cursor"
  case vscode = "vscode"
  case opencode = "opencode"
  case zed = "zed"
  case pi = "pi"

  public var id: String { rawValue }

  public var displayName: String {
    switch self {
    case .alienHarness: return "Alien Harness"
    case .claudeCode: return "Claude Code"
    case .antigravity: return "Antigravity"
    case .dsh: return "DSH"
    case .codex: return "Codex"
    case .cursor: return "Cursor"
    case .vscode: return "VS Code"
    case .opencode: return "OpenCode"
    case .zed: return "Zed"
    case .pi: return "Pi"
    }
  }

  public var shortBadge: String {
    switch self {
    case .alienHarness: return "Alien"
    case .claudeCode: return "Claude"
    case .antigravity: return "AGY"
    case .dsh: return "DSH"
    case .codex: return "Codex"
    case .cursor: return "Cursor"
    case .vscode: return "VSCode"
    case .opencode: return "OpenCode"
    case .zed: return "Zed"
    case .pi: return "Pi"
    }
  }

  public var sfSymbol: String {
    switch self {
    case .alienHarness: return "cpu.fill"
    case .claudeCode: return "sparkles"
    case .antigravity: return "atom"
    case .dsh: return "waveform.path.ecg"
    case .codex: return "terminal.fill"
    case .cursor: return "cursorarrow.rays"
    case .vscode: return "chevron.left.forwardslash.chevron.right"
    case .opencode: return "cube.transparent.fill"
    case .zed: return "bolt.fill"
    case .pi: return "circle.hexagongrid.fill"
    }
  }

  public var accentColor: Color {
    switch self {
    case .alienHarness: return Color(red: 0.10, green: 0.72, blue: 0.56)
    case .claudeCode: return Color(red: 0.85, green: 0.47, blue: 0.28)
    case .antigravity: return Color(red: 0.26, green: 0.52, blue: 0.96)
    case .dsh: return Color(red: 0.36, green: 0.42, blue: 0.98)
    case .codex: return Color(red: 0.16, green: 0.70, blue: 0.48)
    case .cursor: return Color(red: 0.58, green: 0.36, blue: 0.94)
    case .vscode: return Color(red: 0.00, green: 0.48, blue: 0.80)
    case .opencode: return Color(red: 0.90, green: 0.62, blue: 0.16)
    case .zed: return Color(red: 0.18, green: 0.68, blue: 0.86)
    case .pi: return Color(red: 0.86, green: 0.32, blue: 0.56)
    }
  }

  public func defaultPath(home: String) -> String {
    switch self {
    case .alienHarness: return "\(home)/.alien-harness"
    case .claudeCode: return "\(home)/.claude/projects"
    case .antigravity: return "\(home)/.gemini/antigravity/brain"
    case .dsh: return "\(home)/.dsh"
    case .codex: return "\(home)/.codex/sessions"
    case .cursor: return "\(home)/.cursor/chats"
    case .vscode: return "\(home)/Library/Application Support/Code/User/workspaceStorage"
    case .opencode: return "\(home)/.local/share/opencode"
    case .zed: return "\(home)/Library/Application Support/Zed/threads"
    case .pi: return "\(home)/.pi/agent/sessions"
    }
  }
}

public struct ImportedSession: Identifiable, Codable, Sendable, Hashable {
  public let id: String
  public let title: String
  public let source: SessionSourceKind
  public let workspace: String
  public let model: String
  public let status: String
  public var pinned: Bool
  public let lastActive: Date
  public let messageCount: Int
  public let originPath: String
  public let preview: String

  public var uniqueKey: String { "\(source.rawValue)::\(id)" }

  public func relativeLastActive(now: Date = Date()) -> String {
    let sec = max(0, Int(now.timeIntervalSince(lastActive)))
    if sec < 60 { return "just now" }
    if sec < 3600 { return "\(sec / 60)m ago" }
    if sec < 86400 { return "\(sec / 3600)h ago" }
    return "\(sec / 86400)d ago"
  }
}

public enum SourceSyncState: String, Sendable {
  case pending
  case scanning
  case imported
  case empty
  case error
}

public struct SourceSyncProgress: Identifiable, Sendable {
  public var id: String { source.rawValue }
  public let source: SessionSourceKind
  public var state: SourceSyncState = .pending
  public var foundCount: Int = 0
  public var importedCount: Int = 0
  public var elapsedMs: Int = 0
  public var sourcePath: String = ""
  public var errorMessage: String = ""
}

public enum SessionTimeRange: String, CaseIterable, Identifiable, Sendable {
  case all = "All"
  case lastHour = "1h"
  case last24h = "24h"
  case last7d = "7d"
  case last30d = "30d"

  public var id: String { rawValue }

  public func cutoffDate(now: Date = Date()) -> Date? {
    switch self {
    case .all: return nil
    case .lastHour: return now.addingTimeInterval(-3600)
    case .last24h: return now.addingTimeInterval(-86400)
    case .last7d: return now.addingTimeInterval(-7 * 86400)
    case .last30d: return now.addingTimeInterval(-30 * 86400)
    }
  }
}

public enum SessionScanner {
  private static let maxBytes = 65_536
  private static let maxPerSource = 60

  public static func scan(source: SessionSourceKind, fixtureRoot: String? = nil) -> (sessions: [ImportedSession], path: String, elapsedMs: Int) {
    let start = Date()
    let home = FileManager.default.homeDirectoryForCurrentUser.path
    let basePath: String
    if let fx = fixtureRoot {
      basePath = URL(fileURLWithPath: fx).appendingPathComponent(source.rawValue).path
    } else {
      basePath = source.defaultPath(home: home)
    }

    let fm = FileManager.default
    guard fm.fileExists(atPath: basePath) else {
      return ([], basePath, Int(Date().timeIntervalSince(start) * 1000.0))
    }

    let sessions: [ImportedSession]
    switch source {
    case .claudeCode:
      sessions = scanClaudeCode(root: basePath)
    case .antigravity:
      sessions = scanAntigravity(root: basePath)
    case .dsh:
      sessions = scanGenericTree(source: .dsh, root: basePath, extensions: ["jsonl", "json", "yml"])
    case .vscode:
      sessions = scanWorkspaceStorage(source: .vscode, root: basePath)
    case .cursor:
      let alt = fixtureRoot == nil ? "\(home)/Library/Application Support/Cursor/User/workspaceStorage" : basePath
      var found = scanGenericTree(source: .cursor, root: basePath, extensions: ["jsonl", "json"])
      if alt != basePath && fm.fileExists(atPath: alt) {
        found.append(contentsOf: scanWorkspaceStorage(source: .cursor, root: alt))
      }
      sessions = found
    default:
      sessions = scanGenericTree(source: source, root: basePath, extensions: ["jsonl", "json"])
    }

    let sorted = sortByLastActive(sessions)
    let capped = Array(sorted.prefix(maxPerSource))
    return (capped, basePath, Int(Date().timeIntervalSince(start) * 1000.0))
  }

  public static func sortByLastActive(_ items: [ImportedSession]) -> [ImportedSession] {
    items.sorted { a, b in
      if a.lastActive != b.lastActive {
        return a.lastActive > b.lastActive
      }
      if a.pinned != b.pinned {
        return a.pinned && !b.pinned
      }
      if a.messageCount != b.messageCount {
        return a.messageCount > b.messageCount
      }
      return a.id < b.id
    }
  }

  private static func readBoundedString(url: URL, limit: Int = maxBytes) -> String {
    guard let handle = try? FileHandle(forReadingFrom: url) else { return "" }
    defer { try? handle.close() }
    let data = (try? handle.read(upToCount: limit)) ?? Data()
    return String(decoding: data, as: UTF8.self)
  }

  private static func fileMtime(_ url: URL) -> Date {
    (try? url.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate) ?? .distantPast
  }

  private static func fileSize(_ url: URL) -> Int {
    (try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0
  }

  private static func parseIsoDate(_ raw: String?) -> Date? {
    guard let raw = raw, !raw.isEmpty else { return nil }
    let f1 = ISO8601DateFormatter()
    f1.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
    if let d = f1.date(from: raw) { return d }
    let f2 = ISO8601DateFormatter()
    return f2.date(from: raw)
  }

  private static func decodeWorkspaceName(_ folderName: String) -> String {
    let parts = folderName.split(separator: "-").map(String.init)
    if parts.count >= 2 {
      return parts.suffix(2).joined(separator: "-")
    }
    return folderName
  }

  private static func inferStatus(lastActive: Date, explicit: String? = nil) -> String {
    if let e = explicit, ["active", "idle", "archived"].contains(e.lowercased()) {
      return e.lowercased()
    }
    let age = Date().timeIntervalSince(lastActive)
    if age < 6 * 3600 { return "active" }
    if age < 7 * 86400 { return "idle" }
    return "archived"
  }

  private static func extractJsonMetadata(from text: String, fallbackTitle: String, fallbackWorkspace: String) -> (title: String, workspace: String, model: String, status: String?, pinned: Bool, lastActive: Date?, msgCount: Int, preview: String) {
    let lines = text.split(separator: "\n", omittingEmptySubsequences: true)
    var title = fallbackTitle
    var workspace = fallbackWorkspace
    var model = "imported"
    var status: String? = nil
    var pinned = false
    var lastActive: Date? = nil
    var preview = ""

    for line in lines.prefix(12) {
      guard let data = line.data(using: .utf8),
            let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { continue }
      if let t = obj["title"] as? String, !t.isEmpty { title = t }
      if let t = obj["customTitle"] as? String, !t.isEmpty { title = t }
      if let ws = obj["workspace"] as? String, !ws.isEmpty { workspace = ws }
      if let m = obj["model"] as? String, !m.isEmpty { model = m }
      if let st = obj["status"] as? String, !st.isEmpty { status = st }
      if let p = obj["pinned"] as? Bool { pinned = p }
      if let ts = obj["lastActive"] as? String, let d = parseIsoDate(ts) { lastActive = d }
      else if let ts = obj["timestamp"] as? String, let d = parseIsoDate(ts) { lastActive = d }
      if let c = obj["content"] as? String, !c.isEmpty, preview.isEmpty { preview = String(c.prefix(120)) }
      if let msgs = obj["messages"] as? [[String: Any]] {
        return (
          ADESecretMasker.mask(title),
          workspace,
          model,
          status,
          pinned,
          lastActive,
          msgs.count,
          ADESecretMasker.mask(preview)
        )
      }
    }

    return (
      ADESecretMasker.mask(title),
      workspace,
      model,
      status,
      pinned,
      lastActive,
      max(1, lines.count),
      ADESecretMasker.mask(preview)
    )
  }

  private static func scanClaudeCode(root: String) -> [ImportedSession] {
    let fm = FileManager.default
    let rootUrl = URL(fileURLWithPath: root)
    guard let projDirs = try? fm.contentsOfDirectory(at: rootUrl, includingPropertiesForKeys: [.isDirectoryKey]) else {
      return []
    }
    var out: [ImportedSession] = []
    for proj in projDirs {
      guard (try? proj.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true else { continue }
      let wsLabel = decodeWorkspaceName(proj.lastPathComponent)
      guard let entries = try? fm.contentsOfDirectory(at: proj, includingPropertiesForKeys: [.contentModificationDateKey, .fileSizeKey]) else {
        continue
      }
      for entry in entries where entry.pathExtension == "jsonl" {
        let sid = entry.deletingPathExtension().lastPathComponent
        var title = "Claude session \(sid.prefix(8))"
        let siblingTitle = proj.appendingPathComponent(sid).appendingPathComponent("custom-title.json")
        if fm.fileExists(atPath: siblingTitle.path),
           let data = try? Data(contentsOf: siblingTitle),
           let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
           let ct = (obj["customTitle"] as? String) ?? (obj["title"] as? String),
           !ct.isEmpty {
          title = ct
        }
        let head = readBoundedString(url: entry, limit: 16_384)
        let meta = extractJsonMetadata(from: head, fallbackTitle: title, fallbackWorkspace: wsLabel)
        let mtime = fileMtime(entry)
        let fsize = fileSize(entry)
        let effDate = meta.lastActive ?? mtime
        let approxMsgs = fsize > 16_384 ? max(meta.msgCount, fsize / 2048) : meta.msgCount
        out.append(ImportedSession(
          id: sid,
          title: meta.title,
          source: .claudeCode,
          workspace: meta.workspace,
          model: meta.model,
          status: inferStatus(lastActive: effDate, explicit: meta.status),
          pinned: meta.pinned,
          lastActive: effDate,
          messageCount: approxMsgs,
          originPath: entry.path,
          preview: meta.preview
        ))
      }
    }
    return out
  }

  private static func scanAntigravity(root: String) -> [ImportedSession] {
    let fm = FileManager.default
    let rootUrl = URL(fileURLWithPath: root)
    guard let dirs = try? fm.contentsOfDirectory(at: rootUrl, includingPropertiesForKeys: [.isDirectoryKey, .contentModificationDateKey]) else {
      return []
    }
    let sortedDirs = dirs
      .filter { !$0.lastPathComponent.hasPrefix(".") }
      .sorted { fileMtime($0) > fileMtime($1) }
      .prefix(maxPerSource)

    var out: [ImportedSession] = []
    for dir in sortedDirs {
      let sid = dir.lastPathComponent
      let transcript = dir.appendingPathComponent(".system_generated/logs/transcript.jsonl")
      let metaFile = dir.appendingPathComponent("session.json")
      let hasTranscript = fm.fileExists(atPath: transcript.path)
      let hasMeta = fm.fileExists(atPath: metaFile.path)
      guard hasTranscript || hasMeta else { continue }

      let target = hasMeta ? metaFile : transcript
      let head = readBoundedString(url: target, limit: 8192)
      let meta = extractJsonMetadata(from: head, fallbackTitle: "Antigravity \(sid.prefix(8))", fallbackWorkspace: "antigravity")
      let mtime = max(fileMtime(dir), fileMtime(target))
      let effDate = meta.lastActive ?? mtime
      let approxMsgs = hasTranscript ? max(meta.msgCount, fileSize(transcript) / 1600) : meta.msgCount
      out.append(ImportedSession(
        id: sid,
        title: meta.title,
        source: .antigravity,
        workspace: meta.workspace,
        model: meta.model,
        status: inferStatus(lastActive: effDate, explicit: meta.status),
        pinned: meta.pinned,
        lastActive: effDate,
        messageCount: approxMsgs,
        originPath: target.path,
        preview: meta.preview
      ))
    }
    return out
  }

  private static func scanWorkspaceStorage(source: SessionSourceKind, root: String) -> [ImportedSession] {
    let fm = FileManager.default
    let rootUrl = URL(fileURLWithPath: root)
    guard let dirs = try? fm.contentsOfDirectory(at: rootUrl, includingPropertiesForKeys: [.isDirectoryKey, .contentModificationDateKey]) else {
      return []
    }
    var out: [ImportedSession] = []
    for dir in dirs.prefix(maxPerSource) {
      let wsFile = dir.appendingPathComponent("workspace.json")
      let chatDir = dir.appendingPathComponent("chatSessions")
      var wsName = dir.lastPathComponent
      if fm.fileExists(atPath: wsFile.path),
         let data = try? Data(contentsOf: wsFile),
         let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
         let folder = obj["folder"] as? String {
        wsName = URL(string: folder)?.lastPathComponent ?? folder
      }
      if fm.fileExists(atPath: chatDir.path),
         let chats = try? fm.contentsOfDirectory(at: chatDir, includingPropertiesForKeys: [.contentModificationDateKey]) {
        for c in chats where c.pathExtension == "json" || c.pathExtension == "jsonl" {
          let head = readBoundedString(url: c, limit: 8192)
          let meta = extractJsonMetadata(from: head, fallbackTitle: "\(source.displayName) \(wsName)", fallbackWorkspace: wsName)
          let effDate = meta.lastActive ?? fileMtime(c)
          out.append(ImportedSession(
            id: c.deletingPathExtension().lastPathComponent,
            title: meta.title,
            source: source,
            workspace: meta.workspace,
            model: meta.model,
            status: inferStatus(lastActive: effDate, explicit: meta.status),
            pinned: meta.pinned,
            lastActive: effDate,
            messageCount: meta.msgCount,
            originPath: c.path,
            preview: meta.preview
          ))
        }
      } else if fm.fileExists(atPath: wsFile.path) {
        let effDate = fileMtime(wsFile)
        out.append(ImportedSession(
          id: dir.lastPathComponent,
          title: "\(source.displayName): \(wsName)",
          source: source,
          workspace: wsName,
          model: "workspace",
          status: inferStatus(lastActive: effDate),
          pinned: false,
          lastActive: effDate,
          messageCount: 1,
          originPath: wsFile.path,
          preview: ""
        ))
      }
    }
    return out
  }

  private static func scanGenericTree(source: SessionSourceKind, root: String, extensions: Set<String>) -> [ImportedSession] {
    let fm = FileManager.default
    let rootUrl = URL(fileURLWithPath: root)
    guard let en = fm.enumerator(at: rootUrl, includingPropertiesForKeys: [.isRegularFileKey, .contentModificationDateKey, .fileSizeKey], options: [.skipsHiddenFiles]) else {
      return []
    }
    var files: [URL] = []
    for case let url as URL in en {
      if files.count >= 200 { break }
      if extensions.contains(url.pathExtension.lowercased()),
         (try? url.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile) == true {
        files.append(url)
      }
    }
    let sortedFiles = files.sorted { fileMtime($0) > fileMtime($1) }.prefix(maxPerSource)
    var out: [ImportedSession] = []
    for file in sortedFiles {
      let sid = file.deletingPathExtension().lastPathComponent
      let head = readBoundedString(url: file, limit: 8192)
      let meta = extractJsonMetadata(
        from: head,
        fallbackTitle: "\(source.shortBadge) \(sid)",
        fallbackWorkspace: source.rawValue
      )
      let effDate = meta.lastActive ?? fileMtime(file)
      out.append(ImportedSession(
        id: sid,
        title: meta.title,
        source: source,
        workspace: meta.workspace,
        model: meta.model,
        status: inferStatus(lastActive: effDate, explicit: meta.status),
        pinned: meta.pinned,
        lastActive: effDate,
        messageCount: meta.msgCount,
        originPath: file.path,
        preview: meta.preview
      ))
    }
    return out
  }
}

@MainActor
@Observable
public final class SessionStore {
  public var sessions: [ImportedSession] = []
  public var sourceProgress: [SourceSyncProgress] = []
  public var isSyncing: Bool = false
  public var syncProgress: Double = 0.0
  public var currentSyncSource: String = ""
  public var lastSyncedAt: Date? = nil
  public var selectedSessionId: String? = nil

  // Multi-criteria filter state (ALWAYS sorted by lastActive descending).
  public var selectedSource: SessionSourceKind? = nil
  public var searchQuery: String = ""
  public var timeRange: SessionTimeRange = .all
  public var selectedWorkspace: String = ""
  public var selectedStatus: String = "all"
  public var pinnedOnly: Bool = false

  public init() {
    let home = FileManager.default.homeDirectoryForCurrentUser.path
    self.sourceProgress = SessionSourceKind.allCases.map { src in
      SourceSyncProgress(source: src, sourcePath: src.defaultPath(home: home))
    }
  }

  public var hasActiveFilters: Bool {
    selectedSource != nil
      || !searchQuery.trimmingCharacters(in: .whitespaces).isEmpty
      || timeRange != .all
      || !selectedWorkspace.isEmpty
      || selectedStatus != "all"
      || pinnedOnly
  }

  public var availableWorkspaces: [String] {
    Array(Set(sessions.map(\.workspace))).filter { !$0.isEmpty }.sorted()
  }

  public var countBySource: [SessionSourceKind: Int] {
    var counts: [SessionSourceKind: Int] = [:]
    for s in sessions {
      counts[s.source, default: 0] += 1
    }
    return counts
  }

  public var selectedSession: ImportedSession? {
    guard let id = selectedSessionId else { return nil }
    return sessions.first { $0.uniqueKey == id }
  }

  public var filteredSessions: [ImportedSession] {
    let q = searchQuery.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
    let cutoff = timeRange.cutoffDate()
    let matches = sessions.filter { s in
      if let src = selectedSource, s.source != src { return false }
      if selectedStatus != "all", s.status != selectedStatus { return false }
      if pinnedOnly, !s.pinned { return false }
      if !selectedWorkspace.isEmpty, s.workspace != selectedWorkspace { return false }
      if let cut = cutoff, s.lastActive < cut { return false }
      if !q.isEmpty {
        let hit = s.title.lowercased().contains(q)
          || s.workspace.lowercased().contains(q)
          || s.model.lowercased().contains(q)
          || s.id.lowercased().contains(q)
          || s.source.displayName.lowercased().contains(q)
        if !hit { return false }
      }
      return true
    }
    return SessionScanner.sortByLastActive(matches)
  }

  public func clearFilters() {
    selectedSource = nil
    searchQuery = ""
    timeRange = .all
    selectedWorkspace = ""
    selectedStatus = "all"
    pinnedOnly = false
  }

  public func togglePin(uniqueKey: String) {
    guard let idx = sessions.firstIndex(where: { $0.uniqueKey == uniqueKey }) else { return }
    sessions[idx].pinned.toggle()
    sessions = SessionScanner.sortByLastActive(sessions)
  }

  public func syncAllSources(fixtureRoot: String? = nil) async {
    guard !isSyncing else { return }
    isSyncing = true
    syncProgress = 0.0
    defer {
      isSyncing = false
      currentSyncSource = ""
      lastSyncedAt = Date()
    }

    let sources = SessionSourceKind.allCases
    let home = FileManager.default.homeDirectoryForCurrentUser.path
    self.sourceProgress = sources.map {
      SourceSyncProgress(source: $0, state: .pending, sourcePath: $0.defaultPath(home: home))
    }

    var merged: [String: ImportedSession] = [:]
    for (idx, src) in sources.enumerated() {
      currentSyncSource = src.displayName
      sourceProgress[idx].state = .scanning
      await Task.yield()

      let scanResult = SessionScanner.scan(source: src, fixtureRoot: fixtureRoot)
      var imported = 0
      for item in scanResult.sessions {
        if let existing = merged[item.uniqueKey] {
          if item.lastActive >= existing.lastActive {
            merged[item.uniqueKey] = item
            imported += 1
          }
        } else {
          merged[item.uniqueKey] = item
          imported += 1
        }
      }

      sourceProgress[idx].sourcePath = scanResult.path
      sourceProgress[idx].foundCount = scanResult.sessions.count
      sourceProgress[idx].importedCount = imported
      sourceProgress[idx].elapsedMs = scanResult.elapsedMs
      sourceProgress[idx].state = scanResult.sessions.isEmpty ? .empty : .imported
      syncProgress = Double(idx + 1) / Double(sources.count)
      sessions = SessionScanner.sortByLastActive(Array(merged.values))
    }
  }
}
