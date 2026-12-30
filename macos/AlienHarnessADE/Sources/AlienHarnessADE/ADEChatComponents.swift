import SwiftUI
import AppKit

// MARK: - Clean-Room DSH Markdown Block Renderer

private enum MDBlock: Identifiable {
  case heading(level: Int, text: String, id: Int)
  case codeBlock(lang: String, code: String, id: Int)
  case table(headers: [String], rows: [[String]], id: Int)
  case blockquote(text: String, id: Int)
  case bulletItem(marker: String, text: String, id: Int)
  case paragraph(text: String, id: Int)
  case divider(id: Int)

  var id: Int {
    switch self {
    case .heading(_, _, let i),
         .codeBlock(_, _, let i),
         .table(_, _, let i),
         .blockquote(_, let i),
         .bulletItem(_, _, let i),
         .paragraph(_, let i),
         .divider(let i):
      return i
    }
  }
}

private enum MDParser {
  static func parse(_ source: String) -> [MDBlock] {
    let lines = source.components(separatedBy: "\n")
    var blocks: [MDBlock] = []
    var i = 0
    var nextId = 0

    func takeId() -> Int {
      let cur = nextId
      nextId += 1
      return cur
    }

    while i < lines.count {
      let line = lines[i]
      let trimmed = line.trimmingCharacters(in: .whitespaces)

      if trimmed.isEmpty {
        i += 1
        continue
      }

      // Fenced code block
      if trimmed.hasPrefix("```") {
        let lang = String(trimmed.dropFirst(3)).trimmingCharacters(in: .whitespaces)
        var codeLines: [String] = []
        i += 1
        while i < lines.count && !lines[i].trimmingCharacters(in: .whitespaces).hasPrefix("```") {
          codeLines.append(lines[i])
          i += 1
        }
        if i < lines.count { i += 1 }
        blocks.append(.codeBlock(lang: lang, code: codeLines.joined(separator: "\n"), id: takeId()))
        continue
      }

      // Horizontal rule
      if trimmed == "---" || trimmed == "***" || trimmed == "___" {
        blocks.append(.divider(id: takeId()))
        i += 1
        continue
      }

      // Markdown table
      if trimmed.hasPrefix("|"), i + 1 < lines.count, isTableSeparator(lines[i + 1]) {
        let headers = splitTableRow(line)
        i += 2
        var rows: [[String]] = []
        while i < lines.count && lines[i].trimmingCharacters(in: .whitespaces).hasPrefix("|") {
          rows.append(splitTableRow(lines[i]))
          i += 1
        }
        blocks.append(.table(headers: headers, rows: rows, id: takeId()))
        continue
      }

      // Headings (# / ## / ###)
      if let h = parseHeading(trimmed) {
        blocks.append(.heading(level: h.level, text: h.text, id: takeId()))
        i += 1
        continue
      }

      // Blockquote
      if trimmed.hasPrefix("> ") || trimmed == ">" {
        var qLines: [String] = []
        while i < lines.count {
          let qt = lines[i].trimmingCharacters(in: .whitespaces)
          if qt.hasPrefix("> ") {
            qLines.append(String(qt.dropFirst(2)))
          } else if qt == ">" {
            qLines.append("")
          } else {
            break
          }
          i += 1
        }
        blocks.append(.blockquote(text: qLines.joined(separator: "\n"), id: takeId()))
        continue
      }

      // Bullet list item
      if trimmed.hasPrefix("- ") || trimmed.hasPrefix("* ") {
        blocks.append(.bulletItem(marker: "•", text: String(trimmed.dropFirst(2)), id: takeId()))
        i += 1
        continue
      }

      // Numbered list item
      if let nl = parseNumberedItem(trimmed) {
        blocks.append(.bulletItem(marker: nl.marker, text: nl.text, id: takeId()))
        i += 1
        continue
      }

      // Paragraph accumulation
      var pLines: [String] = []
      while i < lines.count {
        let pt = lines[i].trimmingCharacters(in: .whitespaces)
        if pt.isEmpty
          || pt.hasPrefix("```")
          || pt.hasPrefix("#")
          || pt.hasPrefix("> ")
          || pt.hasPrefix("- ")
          || pt.hasPrefix("* ")
          || pt == "---"
          || (pt.hasPrefix("|") && i + 1 < lines.count && isTableSeparator(lines[i + 1]))
          || parseNumberedItem(pt) != nil {
          break
        }
        pLines.append(lines[i])
        i += 1
      }
      if !pLines.isEmpty {
        blocks.append(.paragraph(text: pLines.joined(separator: "\n"), id: takeId()))
      } else {
        i += 1
      }
    }
    return blocks
  }

  private static func parseHeading(_ s: String) -> (level: Int, text: String)? {
    var level = 0
    for ch in s {
      if ch == "#" { level += 1 } else { break }
    }
    guard level >= 1 && level <= 6 else { return nil }
    let rest = s.dropFirst(level)
    guard rest.first == " " else { return nil }
    return (level, rest.trimmingCharacters(in: .whitespaces))
  }

  private static func parseNumberedItem(_ s: String) -> (marker: String, text: String)? {
    var digits = ""
    var idx = s.startIndex
    while idx < s.endIndex && s[idx].isNumber {
      digits.append(s[idx])
      idx = s.index(after: idx)
    }
    guard !digits.isEmpty, idx < s.endIndex, s[idx] == "." else { return nil }
    let afterDot = s.index(after: idx)
    guard afterDot < s.endIndex, s[afterDot] == " " else { return nil }
    return ("\(digits).", String(s[s.index(after: afterDot)...]))
  }

  private static func isTableSeparator(_ line: String) -> Bool {
    let t = line.trimmingCharacters(in: .whitespaces)
    guard t.contains("|") && t.contains("-") else { return false }
    for ch in t where ch != "|" && ch != "-" && ch != ":" && ch != " " && ch != "\t" {
      return false
    }
    return true
  }

  private static func splitTableRow(_ line: String) -> [String] {
    var t = line.trimmingCharacters(in: .whitespaces)
    if t.hasPrefix("|") { t.removeFirst() }
    if t.hasSuffix("|") { t.removeLast() }
    return t.components(separatedBy: "|").map { $0.trimmingCharacters(in: .whitespaces) }
  }
}

public struct ADEMarkdownView: View {
  let text: String

  public init(text: String) {
    self.text = text
  }

  public var body: some View {
    let blocks = MDParser.parse(text)
    VStack(alignment: .leading, spacing: 10) {
      ForEach(blocks) { block in
        switch block {
        case .heading(let level, let title, _):
          inlineText(title)
            .font(level == 1 ? .title2.bold() : (level == 2 ? .title3.bold() : .headline))
            .padding(.top, level <= 2 ? 6 : 3)
            .textSelection(.enabled)

        case .codeBlock(let lang, let code, _):
          ADECodeBlockCard(lang: lang, code: code)

        case .table(let headers, let rows, _):
          ADETableView(headers: headers, rows: rows)

        case .blockquote(let q, _):
          HStack(alignment: .top, spacing: 10) {
            RoundedRectangle(cornerRadius: 2)
              .fill(Color.accentColor.opacity(0.6))
              .frame(width: 3)
            inlineText(q)
              .font(.callout)
              .foregroundStyle(.secondary)
              .textSelection(.enabled)
          }
          .padding(.vertical, 2)

        case .bulletItem(let marker, let body, _):
          HStack(alignment: .firstTextBaseline, spacing: 8) {
            Text(marker)
              .font(.system(.callout, design: marker == "•" ? .default : .monospaced).bold())
              .foregroundStyle(.secondary)
              .frame(minWidth: 14, alignment: .trailing)
            inlineText(body)
              .font(.body)
              .lineSpacing(3)
              .textSelection(.enabled)
          }

        case .paragraph(let p, _):
          inlineText(p)
            .font(.body)
            .lineSpacing(4)
            .textSelection(.enabled)

        case .divider:
          Divider().padding(.vertical, 4)
        }
      }
    }
    .frame(maxWidth: .infinity, alignment: .leading)
  }

  private func inlineText(_ raw: String) -> Text {
    let opts = AttributedString.MarkdownParsingOptions(
      interpretedSyntax: .inlineOnlyPreservingWhitespace,
      failurePolicy: .returnPartiallyParsedIfPossible
    )
    if let attr = try? AttributedString(markdown: raw, options: opts) {
      return Text(attr)
    }
    return Text(raw)
  }
}

private struct ADECodeBlockCard: View {
  let lang: String
  let code: String
  @Bindable private var copyState = CopyFlagBox.shared

  var body: some View {
    let key = "\(lang):\(code.hashValue)"
    let isCopied = (copyState.lastCopiedKey == key)
    VStack(spacing: 0) {
      HStack {
        Text(lang.isEmpty ? "code" : lang)
          .font(.system(.caption2, design: .monospaced).bold())
          .foregroundStyle(.secondary)
        Spacer()
        Button {
          NSPasteboard.general.clearContents()
          NSPasteboard.general.setString(code, forType: .string)
          copyState.markCopied(key)
        } label: {
          HStack(spacing: 4) {
            Image(systemName: isCopied ? "checkmark" : "doc.on.doc")
            Text(isCopied ? "Copied" : "Copy")
          }
          .font(.caption2)
          .foregroundStyle(isCopied ? Color.green : Color.secondary)
        }
        .buttonStyle(.plain)
      }
      .padding(.horizontal, 12)
      .padding(.vertical, 6)
      .background(Color.primary.opacity(0.06))

      Divider().opacity(0.6)

      ScrollView(.horizontal, showsIndicators: true) {
        Text(code)
          .font(.system(size: 12.5, design: .monospaced))
          .lineSpacing(3)
          .textSelection(.enabled)
          .padding(12)
          .frame(maxWidth: .infinity, alignment: .leading)
      }
    }
    .background(Color(nsColor: .underPageBackgroundColor).opacity(0.85))
    .clipShape(RoundedRectangle(cornerRadius: 10))
    .overlay(
      RoundedRectangle(cornerRadius: 10)
        .stroke(Color.secondary.opacity(0.22), lineWidth: 1)
    )
  }
}

@MainActor
@Observable
final class CopyFlagBox {
  static let shared = CopyFlagBox()
  var lastCopiedKey: String = ""

  func markCopied(_ key: String) {
    lastCopiedKey = key
    Task { @MainActor in
      try? await Task.sleep(nanoseconds: 1_500_000_000)
      if self.lastCopiedKey == key {
        self.lastCopiedKey = ""
      }
    }
  }
}

private struct ADETableView: View {
  let headers: [String]
  let rows: [[String]]

  var body: some View {
    ScrollView(.horizontal, showsIndicators: false) {
      VStack(alignment: .leading, spacing: 0) {
        HStack(spacing: 0) {
          ForEach(Array(headers.enumerated()), id: \.offset) { _, h in
            Text(h)
              .font(.caption.bold())
              .padding(.horizontal, 10)
              .padding(.vertical, 7)
              .frame(minWidth: 110, alignment: .leading)
          }
        }
        .background(Color.primary.opacity(0.07))

        ForEach(Array(rows.enumerated()), id: \.offset) { rIdx, row in
          Divider().opacity(0.5)
          HStack(spacing: 0) {
            ForEach(Array(headers.indices), id: \.self) { cIdx in
              let cell = cIdx < row.count ? row[cIdx] : ""
              let opts = AttributedString.MarkdownParsingOptions(
                interpretedSyntax: .inlineOnlyPreservingWhitespace,
                failurePolicy: .returnPartiallyParsedIfPossible
              )
              Group {
                if let attr = try? AttributedString(markdown: cell, options: opts) {
                  Text(attr)
                } else {
                  Text(cell)
                }
              }
              .font(.caption)
              .textSelection(.enabled)
              .padding(.horizontal, 10)
              .padding(.vertical, 6)
              .frame(minWidth: 110, alignment: .leading)
            }
          }
          .background(rIdx % 2 == 1 ? Color.primary.opacity(0.025) : Color.clear)
        }
      }
      .clipShape(RoundedRectangle(cornerRadius: 8))
      .overlay(
        RoundedRectangle(cornerRadius: 8)
          .stroke(Color.secondary.opacity(0.22), lineWidth: 1)
      )
    }
  }
}

// MARK: - DSH Collapsible Thinking Disclosure

public struct ADEThinkingDisclosure: View {
  let reasoning: String
  let isStreaming: Bool
  let isExpanded: Bool
  let onToggle: () -> Void

  public init(reasoning: String, isStreaming: Bool, isExpanded: Bool, onToggle: @escaping () -> Void) {
    self.reasoning = reasoning
    self.isStreaming = isStreaming
    self.isExpanded = isExpanded
    self.onToggle = onToggle
  }

  public var body: some View {
    VStack(alignment: .leading, spacing: 6) {
      Button(action: onToggle) {
        HStack(spacing: 6) {
          Image(systemName: isExpanded ? "chevron.down" : "chevron.right")
            .font(.system(size: 10, weight: .semibold))
            .foregroundStyle(.secondary)
          if isStreaming {
            ProgressView().controlSize(.mini)
            Text("Thinking...")
              .font(.caption.bold())
              .foregroundStyle(.secondary)
          } else {
            Image(systemName: "brain.head.profile")
              .font(.caption2)
              .foregroundStyle(.secondary)
            Text("Thought · \(reasoning.count) chars")
              .font(.caption.bold())
              .foregroundStyle(.secondary)
          }
          Spacer()
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 5)
        .background(Color.secondary.opacity(0.08))
        .clipShape(RoundedRectangle(cornerRadius: 8))
      }
      .buttonStyle(.plain)

      if isExpanded {
        HStack(alignment: .top, spacing: 10) {
          RoundedRectangle(cornerRadius: 1.5)
            .fill(Color.secondary.opacity(0.35))
            .frame(width: 2)
          Text(reasoning)
            .font(.caption)
            .foregroundStyle(.secondary)
            .lineSpacing(3)
            .textSelection(.enabled)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .padding(.leading, 10)
        .padding(.vertical, 2)
      }
    }
  }
}

// MARK: - DSH Inline Tool Call Tree

public struct ADEToolCallListView: View {
  let toolCalls: [ADEToolCallStep]
  let expandedIds: Set<String>
  let onToggle: (String) -> Void

  public init(toolCalls: [ADEToolCallStep], expandedIds: Set<String>, onToggle: @escaping (String) -> Void) {
    self.toolCalls = toolCalls
    self.expandedIds = expandedIds
    self.onToggle = onToggle
  }

  public var body: some View {
    VStack(alignment: .leading, spacing: 4) {
      ForEach(toolCalls) { step in
        let expanded = expandedIds.contains(step.id)
        VStack(alignment: .leading, spacing: 0) {
          Button {
            onToggle(step.id)
          } label: {
            HStack(spacing: 8) {
              Group {
                if step.status == "running" {
                  ProgressView().controlSize(.mini)
                } else if step.status == "error" {
                  Image(systemName: "xmark.circle.fill").foregroundStyle(.red)
                } else {
                  Image(systemName: "checkmark.circle.fill").foregroundStyle(.green)
                }
              }
              .font(.caption)

              Text(step.name)
                .font(.system(.caption, design: .monospaced).bold())
                .foregroundStyle(.primary)

              if !step.argsSummary.isEmpty {
                Text(step.argsSummary)
                  .font(.system(.caption2, design: .monospaced))
                  .foregroundStyle(.secondary)
                  .lineLimit(1)
              }

              Spacer()

              if !step.output.isEmpty {
                Image(systemName: expanded ? "chevron.down" : "chevron.right")
                  .font(.system(size: 9, weight: .semibold))
                  .foregroundStyle(.tertiary)
              }
            }
            .padding(.horizontal, 10)
            .padding(.vertical, 6)
            .contentShape(Rectangle())
          }
          .buttonStyle(.plain)

          if expanded && !step.output.isEmpty {
            Divider().opacity(0.4)
            ScrollView(.horizontal, showsIndicators: false) {
              Text(step.output)
                .font(.system(size: 11.5, design: .monospaced))
                .foregroundStyle(.secondary)
                .textSelection(.enabled)
                .padding(10)
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .frame(maxHeight: 200)
          }
        }
        .background(Color.secondary.opacity(0.06))
        .clipShape(RoundedRectangle(cornerRadius: 8))
        .overlay(
          RoundedRectangle(cornerRadius: 8)
            .stroke(Color.secondary.opacity(0.16), lineWidth: 1)
        )
      }
    }
  }
}

// MARK: - DSH Assistant Action Strip

public struct ADEAssistantActionStrip: View {
  let msg: ADEChatMessage
  let isCopied: Bool
  let onCopy: () -> Void
  let onQuote: () -> Void
  let onRetry: (() -> Void)?

  public init(
    msg: ADEChatMessage,
    isCopied: Bool,
    onCopy: @escaping () -> Void,
    onQuote: @escaping () -> Void,
    onRetry: (() -> Void)?
  ) {
    self.msg = msg
    self.isCopied = isCopied
    self.onCopy = onCopy
    self.onQuote = onQuote
    self.onRetry = onRetry
  }

  public var body: some View {
    HStack(spacing: 12) {
      Button(action: onCopy) {
        HStack(spacing: 4) {
          Image(systemName: isCopied ? "checkmark" : "doc.on.doc")
          Text(isCopied ? "Copied" : "Copy")
        }
        .font(.caption2)
        .foregroundStyle(isCopied ? Color.green : Color.secondary)
      }
      .buttonStyle(.plain)

      Button(action: onQuote) {
        HStack(spacing: 4) {
          Image(systemName: "text.quote")
          Text("Quote")
        }
        .font(.caption2)
        .foregroundStyle(.secondary)
      }
      .buttonStyle(.plain)

      if let onRetry = onRetry {
        Button(action: onRetry) {
          HStack(spacing: 4) {
            Image(systemName: "arrow.clockwise")
            Text("Retry")
          }
          .font(.caption2)
          .foregroundStyle(.secondary)
        }
        .buttonStyle(.plain)
      }

      Spacer()

      HStack(spacing: 8) {
        if !msg.modelLabel.isEmpty {
          Text(msg.modelLabel)
            .font(.system(.caption2, design: .monospaced))
            .foregroundStyle(.tertiary)
        }
        if msg.turnCachePct > 0 {
          Text("cache \(msg.turnCachePct)%")
            .font(.system(.caption2, design: .monospaced))
            .foregroundStyle(Color.green.opacity(0.85))
        }
        if msg.turnCostUsd > 0 {
          Text(String(format: "$%.4f", msg.turnCostUsd))
            .font(.system(.caption2, design: .monospaced))
            .foregroundStyle(.tertiary)
        }
      }
    }
    .padding(.top, 2)
  }
}

// MARK: - DSH Welcome Empty State Hero

public struct ADEEmptyChatHero: View {
  let workspaceName: String
  let modelLabel: String
  let agulPureAlien: Bool
  let liveLlmReady: Bool
  let onSelectStarter: (String) -> Void

  public init(
    workspaceName: String,
    modelLabel: String,
    agulPureAlien: Bool,
    liveLlmReady: Bool,
    onSelectStarter: @escaping (String) -> Void
  ) {
    self.workspaceName = workspaceName
    self.modelLabel = modelLabel
    self.agulPureAlien = agulPureAlien
    self.liveLlmReady = liveLlmReady
    self.onSelectStarter = onSelectStarter
  }

  public var body: some View {
    VStack(spacing: 18) {
      ZStack {
        Circle()
          .fill(
            LinearGradient(
              colors: [Color.accentColor.opacity(0.28), Color.teal.opacity(0.20)],
              startPoint: .topLeading,
              endPoint: .bottomTrailing
            )
          )
          .frame(width: 56, height: 56)
        Image(systemName: "cpu.fill")
          .font(.system(size: 24, weight: .semibold))
          .foregroundStyle(Color.accentColor)
      }

      VStack(spacing: 6) {
        Text("Alien Harness ADE")
          .font(.title2.bold())
        HStack(spacing: 8) {
          Label(workspaceName, systemImage: "folder")
          Text("·")
          Text(modelLabel)
            .font(.system(.caption, design: .monospaced))
          if agulPureAlien {
            Text("agul=pure-alien")
              .font(.system(.caption2, design: .monospaced).bold())
              .foregroundStyle(.green)
              .padding(.horizontal, 6)
              .padding(.vertical, 2)
              .background(Color.green.opacity(0.14))
              .clipShape(Capsule())
          }
          if liveLlmReady {
            Text("Live")
              .font(.caption2.bold())
              .foregroundStyle(.blue)
              .padding(.horizontal, 6)
              .padding(.vertical, 2)
              .background(Color.blue.opacity(0.14))
              .clipShape(Capsule())
          }
        }
        .font(.caption)
        .foregroundStyle(.secondary)
      }

      LazyVGrid(columns: [GridItem(.flexible(), spacing: 10), GridItem(.flexible(), spacing: 10)], spacing: 10) {
        heroCard(
          icon: "point.3.connected.trianglepath.dotted",
          title: "Explore CodeGraph",
          subtitle: "Run /graph audit on \(workspaceName)",
          prompt: "/graph audit"
        )
        heroCard(
          icon: "flag.checkered",
          title: "Start Goal Loop",
          subtitle: "Run a bounded /goal inspection round",
          prompt: "/goal Audit workspace structure and key tests"
        )
        heroCard(
          icon: "doc.text.magnifyingglass",
          title: "Summarize Repository",
          subtitle: "Map architecture, hubs, and test gates",
          prompt: "Summarize the architecture, key modules, and test commands in this workspace."
        )
        heroCard(
          icon: "chart.bar",
          title: "Token & Cache Ledger",
          subtitle: "Inspect /cost, cache hit rate, and budget",
          prompt: "/cost"
        )
      }
      .frame(maxWidth: 620)
      .padding(.top, 4)
    }
    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .center)
    .padding(24)
  }

  private func heroCard(icon: String, title: String, subtitle: String, prompt: String) -> some View {
    Button {
      onSelectStarter(prompt)
    } label: {
      HStack(alignment: .top, spacing: 10) {
        Image(systemName: icon)
          .font(.callout)
          .foregroundStyle(Color.accentColor)
          .frame(width: 20)
        VStack(alignment: .leading, spacing: 2) {
          Text(title).font(.callout.bold()).foregroundStyle(.primary)
          Text(subtitle).font(.caption2).foregroundStyle(.secondary).lineLimit(2)
        }
        Spacer()
      }
      .padding(12)
      .frame(maxWidth: .infinity, alignment: .leading)
      .background(Color.secondary.opacity(0.06))
      .clipShape(RoundedRectangle(cornerRadius: 12))
      .overlay(
        RoundedRectangle(cornerRadius: 12)
          .stroke(Color.secondary.opacity(0.16), lineWidth: 1)
      )
    }
    .buttonStyle(.plain)
  }
}
