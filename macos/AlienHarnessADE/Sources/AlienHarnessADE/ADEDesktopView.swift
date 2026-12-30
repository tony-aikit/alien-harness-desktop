import SwiftUI
import AppKit
import Observation
import AlienHarnessADECore

@MainActor
@Observable
public final class ADEViewModel {
  public var showSidebar = true
  public var showRightDock = true
  public var showPalette = false
  public var showModelsSheet = false
  public var showImportSheet = false
  public var showProtocolsSheet = false
  public var showTouchCanvas = false
  public var protocolSnippetTab = "Zed ACP"
  public var copiedNotice = ""
  public var leftSidebarWidth: CGFloat = 276
  public var rightDockWidth: CGFloat = 316
  public var rightTab = "Files"
  public var draftPrompt = ""
  public var paletteQuery = ""
  public var providerSearch = ""
  public var modelSearch = ""
  public var draftApiBase = ""
  public var draftDialect = "openai"
  public var draftApiKey = ""
  public var showReasoning = true
  public var expandedThinkingIds: Set<UUID> = []
  public var expandedToolIds: Set<String> = []
  public var copiedMessageId: UUID? = nil
  public var showSessionPopover = false
  public var touchStore = AlienHarnessADETouchStore()

  public init() {}
}

public struct ADEDesktopView: View {
  @Bindable var client: HarnessRpcClient
  @Bindable var vm: ADEViewModel
  @Bindable var catalog: ModelCatalogStore
  @Bindable var sessionStore: SessionStore
  @Bindable var protocols: ProtocolServerManager

  public init(
    client: HarnessRpcClient,
    vm: ADEViewModel,
    catalog: ModelCatalogStore,
    sessionStore: SessionStore,
    protocols: ProtocolServerManager
  ) {
    self.client = client
    self.vm = vm
    self.catalog = catalog
    self.sessionStore = sessionStore
    self.protocols = protocols
  }

  public var body: some View {
    VStack(spacing: 0) {
      toolbarBar
      Divider()
      GeometryReader { geo in
        let totalW = geo.size.width
        let leftW: CGFloat = vm.showSidebar ? min(max(vm.leftSidebarWidth, 220), 360) : 0
        let rightW: CGFloat = vm.showRightDock ? min(max(vm.rightDockWidth, 260), 440) : 0
        let divCount: CGFloat = (vm.showSidebar ? 1 : 0) + (vm.showRightDock ? 1 : 0)
        let centerW = max(360, totalW - leftW - rightW - divCount * 5)

        HStack(spacing: 0) {
          if vm.showSidebar {
            leftSessionsSidebar
              .frame(width: leftW)
              .frame(maxHeight: .infinity)
              .background(Color(nsColor: .windowBackgroundColor))

            dragHandle(isLeft: true)
          }

          centerChatStage
            .frame(width: centerW)
            .frame(maxHeight: .infinity)
            .background(Color(nsColor: .textBackgroundColor))

          if vm.showRightDock {
            dragHandle(isLeft: false)

            rightDockSidebar
              .frame(width: rightW)
              .frame(maxHeight: .infinity)
              .background(Color(nsColor: .windowBackgroundColor))
          }
        }
        .frame(width: totalW, height: geo.size.height, alignment: .leading)
      }
      .frame(maxWidth: .infinity, maxHeight: .infinity)
      Divider()
      statusBar
    }
    .frame(maxWidth: .infinity, maxHeight: .infinity)
    .sheet(isPresented: $vm.showPalette) { commandPaletteSheet }
    .sheet(isPresented: $vm.showModelsSheet) { modelsSettingsSheet }
    .sheet(isPresented: $vm.showImportSheet) { sessionImportSheet }
    .sheet(isPresented: $vm.showProtocolsSheet) { protocolsSheet }
    .sheet(item: Binding(
      get: { client.pendingApproval },
      set: { client.pendingApproval = $0 }
    )) { card in
      approvalSheet(card: card)
    }
    .background(hiddenShortcutButtons)
  }

  private func dragHandle(isLeft: Bool) -> some View {
    ZStack {
      Color(nsColor: .windowBackgroundColor)
      Rectangle()
        .fill(Color(nsColor: .separatorColor))
        .frame(width: 1)
    }
    .frame(width: 5)
    .contentShape(Rectangle())
    .gesture(
      DragGesture(minimumDistance: 1)
        .onChanged { value in
          if isLeft {
            vm.leftSidebarWidth = min(max(vm.leftSidebarWidth + value.translation.width, 220), 360)
          } else {
            vm.rightDockWidth = min(max(vm.rightDockWidth - value.translation.width, 260), 440)
          }
        }
    )
  }

  private var hiddenShortcutButtons: some View {
    Group {
      Button("") { vm.showPalette.toggle() }.keyboardShortcut("k", modifiers: .command)
      Button("") { vm.showSidebar.toggle() }.keyboardShortcut("b", modifiers: .command)
      Button("") { vm.showRightDock.toggle() }.keyboardShortcut("j", modifiers: .command)
      Button("") {
        vm.showRightDock = true
        vm.rightTab = "CodeGraph"
      }.keyboardShortcut("g", modifiers: [.command, .shift])
    }
    .hidden()
  }

  // MARK: - Top Window Bar

  private var toolbarBar: some View {
    HStack(spacing: 10) {
      Button {
        vm.showSidebar.toggle()
      } label: {
        Image(systemName: "sidebar.left")
      }
      .buttonStyle(.borderless)
      .help("Toggle Sessions Sidebar (Cmd+B)")

      Button {
        chooseWorkspaceFolder()
      } label: {
        Label(URL(fileURLWithPath: client.workspacePath).lastPathComponent, systemImage: "folder")
          .font(.caption.bold())
          .padding(.horizontal, 8)
          .padding(.vertical, 3)
          .background(Color.secondary.opacity(0.12))
          .clipShape(Capsule())
      }
      .buttonStyle(.plain)
      .help("Switch workspace folder (\(client.workspacePath))")

      Button {
        startNewChat()
      } label: {
        Label("New Chat", systemImage: "square.and.pencil")
      }
      .buttonStyle(.bordered)
      .controlSize(.small)

      Spacer()

      if let active = sessionStore.selectedSession {
        HStack(spacing: 5) {
          Image(systemName: active.source.sfSymbol)
            .font(.caption)
            .foregroundStyle(active.source.accentColor)
          Text(active.title)
            .font(.callout.bold())
            .lineLimit(1)
        }
        .frame(maxWidth: 320)
      } else {
        Text("Alien Harness ADE")
          .font(.callout.bold())
      }

      Spacer()

      Button {
        vm.copiedNotice = ""
        vm.showProtocolsSheet = true
      } label: {
        HStack(spacing: 4) {
          Circle().fill(protocols.acpRunning ? Color.green : Color.gray).frame(width: 6, height: 6)
          Text("ACP")
          Circle().fill(protocols.mcpRunning ? Color.green : Color.gray).frame(width: 6, height: 6)
          Text("MCP")
        }
        .font(.caption2.bold())
      }
      .buttonStyle(.bordered)
      .controlSize(.small)
      .help("Open ACP v1 & MCP 2025-03-26 Server Control Panel")

      Button {
        vm.showImportSheet = true
      } label: {
        if sessionStore.isSyncing {
          HStack(spacing: 4) {
            ProgressView().controlSize(.mini)
            Text("Sync \(Int(sessionStore.syncProgress * 100))%")
          }
        } else {
          Label("Import (\(sessionStore.sessions.count))", systemImage: "arrow.triangle.2.circlepath.circle")
        }
      }
      .buttonStyle(.bordered)
      .controlSize(.small)

      Button {
        openModelsSheet()
      } label: {
        Label("\(catalog.currentProvider?.name ?? catalog.config.provider) / \(catalog.config.model)", systemImage: "slider.horizontal.3")
          .lineLimit(1)
      }
      .buttonStyle(.bordered)
      .controlSize(.small)

      Button { vm.showPalette = true } label: {
        Label("Cmd+K", systemImage: "magnifyingglass")
      }
      .buttonStyle(.bordered)
      .controlSize(.small)

      Button {
        vm.showRightDock.toggle()
      } label: {
        Image(systemName: "sidebar.right")
      }
      .buttonStyle(.borderless)
      .help("Toggle Right Dock (Cmd+J)")

      HStack(spacing: 4) {
        Circle()
          .fill(
            !client.connected
              ? Color.gray
              : (client.liveLlmEnabled ? Color.green : Color.orange)
          )
          .frame(width: 7, height: 7)
        Text(
          !client.connected
            ? "Offline"
            : (client.liveLlmEnabled ? "Live LLM" : "Local Only")
        )
        .font(.caption2)
        .foregroundStyle(.secondary)
      }
    }
    .padding(.horizontal, 12)
    .padding(.vertical, 8)
    .background(.bar)
  }

  private func chooseWorkspaceFolder() {
    let panel = NSOpenPanel()
    panel.canChooseDirectories = true
    panel.canChooseFiles = false
    panel.allowsMultipleSelection = false
    panel.directoryURL = URL(fileURLWithPath: client.workspacePath)
    panel.prompt = "Open Workspace"
    if panel.runModal() == .OK, let url = panel.url {
      _ = client.switchWorkspace(url.path, apiKeyOverride: catalog.resolveApiKey(for: catalog.config.provider))
    }
  }

  private func openModelsSheet() {
    let pid = catalog.config.provider
    catalog.selectedProviderId = pid
    catalog.selectedModelId = catalog.config.model
    vm.draftApiBase = catalog.effectiveApiBase(for: pid)
    vm.draftDialect = catalog.config.apiDialect
    vm.draftApiKey = ""
    vm.showModelsSheet = true
  }

  private func startNewChat() {
    sessionStore.selectedSessionId = nil
    client.messages = []
    vm.expandedThinkingIds.removeAll()
    vm.expandedToolIds.removeAll()
  }

  private func copySessionMarkdown() {
    var parts: [String] = ["# Alien Harness ADE Session", ""]
    for m in client.messages {
      parts.append("## \(m.role.capitalized)")
      if !m.reasoning.isEmpty {
        parts.append("> Thinking: \(m.reasoning)")
      }
      parts.append(m.content)
      parts.append("")
    }
    NSPasteboard.general.clearContents()
    NSPasteboard.general.setString(parts.joined(separator: "\n"), forType: .string)
  }

  private func submitDraftPrompt() {
    let trimmed = vm.draftPrompt.trimmingCharacters(in: .whitespacesAndNewlines)
    guard !trimmed.isEmpty else { return }
    if trimmed.hasPrefix("/goal ") || trimmed == "/goal" {
      vm.showRightDock = true
      vm.rightTab = "Goal"
    }
    client.sendPrompt(trimmed)
    vm.draftPrompt = ""
  }

  // MARK: - Left Column: DSH-Style Multi-Source Sessions Sidebar

  private var leftSessionsSidebar: some View {
    let counts = sessionStore.countBySource
    let items = sessionStore.filteredSessions
    return VStack(spacing: 6) {
      HStack(spacing: 6) {
        if sessionStore.isSyncing {
          ProgressView(value: sessionStore.syncProgress)
            .controlSize(.small)
          Text("\(Int(sessionStore.syncProgress * 100))%")
            .font(.caption2.monospacedDigit())
            .foregroundStyle(.secondary)
        } else {
          Label("Sessions · Last Active ↓", systemImage: "clock.arrow.circlepath")
            .font(.caption.bold())
          Spacer()
          Text("\(items.count)/\(sessionStore.sessions.count)")
            .font(.caption2.monospacedDigit())
            .foregroundStyle(.secondary)
        }
        Button {
          Task { await sessionStore.syncAllSources() }
        } label: {
          Image(systemName: "arrow.clockwise")
        }
        .buttonStyle(.borderless)
        .disabled(sessionStore.isSyncing)
        .help("Sync sessions from all ADE/IDE sources")
      }
      .padding(.horizontal, 10)
      .padding(.top, 10)

      TextField("Filter title, workspace, model...", text: $sessionStore.searchQuery)
        .textFieldStyle(.roundedBorder)
        .controlSize(.small)
        .padding(.horizontal, 10)

      ScrollView(.horizontal, showsIndicators: false) {
        HStack(spacing: 4) {
          Button {
            sessionStore.selectedSource = nil
          } label: {
            Text("All \(sessionStore.sessions.count)")
              .font(.caption2.bold())
              .padding(.horizontal, 7)
              .padding(.vertical, 3)
              .background(sessionStore.selectedSource == nil ? Color.accentColor.opacity(0.22) : Color.secondary.opacity(0.12))
              .clipShape(Capsule())
          }
          .buttonStyle(.plain)

          ForEach(SessionSourceKind.allCases) { src in
            let cnt = counts[src] ?? 0
            if cnt > 0 || sessionStore.selectedSource == src {
              Button {
                sessionStore.selectedSource = (sessionStore.selectedSource == src) ? nil : src
              } label: {
                HStack(spacing: 3) {
                  Image(systemName: src.sfSymbol)
                    .font(.caption2)
                    .foregroundStyle(src.accentColor)
                  Text("\(src.shortBadge) \(cnt)")
                    .font(.caption2)
                }
                .padding(.horizontal, 6)
                .padding(.vertical, 3)
                .background(sessionStore.selectedSource == src ? src.accentColor.opacity(0.25) : Color.secondary.opacity(0.10))
                .clipShape(Capsule())
              }
              .buttonStyle(.plain)
              .help(src.displayName)
            }
          }
        }
        .padding(.horizontal, 10)
      }

      VStack(spacing: 4) {
        HStack(spacing: 4) {
          Picker("Time", selection: $sessionStore.timeRange) {
            ForEach(SessionTimeRange.allCases) { tr in
              Text(tr.rawValue).tag(tr)
            }
          }
          .labelsHidden()
          .controlSize(.mini)

          Picker("Status", selection: $sessionStore.selectedStatus) {
            Text("All").tag("all")
            Text("Active").tag("active")
            Text("Idle").tag("idle")
            Text("Archived").tag("archived")
          }
          .labelsHidden()
          .controlSize(.mini)

          Toggle("Pin", isOn: $sessionStore.pinnedOnly)
            .toggleStyle(.button)
            .controlSize(.mini)

          if sessionStore.hasActiveFilters {
            Button("Reset") { sessionStore.clearFilters() }
              .buttonStyle(.borderless)
              .font(.caption2)
          }
        }
        if !sessionStore.availableWorkspaces.isEmpty {
          Picker("Workspace", selection: $sessionStore.selectedWorkspace) {
            Text("All workspaces").tag("")
            ForEach(sessionStore.availableWorkspaces, id: \.self) { ws in
              Text(ws).tag(ws)
            }
          }
          .labelsHidden()
          .controlSize(.mini)
        }
      }
      .padding(.horizontal, 10)

      Divider()

      ScrollView {
        LazyVStack(alignment: .leading, spacing: 4) {
          if items.isEmpty {
            Text(sessionStore.isSyncing ? "Scanning local ADE/IDE stores..." : "No matching sessions")
              .font(.caption)
              .foregroundStyle(.secondary)
              .padding(12)
          } else {
            ForEach(items, id: \.uniqueKey) { sess in
              sessionRowView(sess)
            }
          }
        }
        .padding(8)
      }
    }
  }

  private func sessionRowView(_ sess: ImportedSession) -> some View {
    let selected = (sessionStore.selectedSessionId == sess.uniqueKey)
    return HStack(alignment: .top, spacing: 8) {
      ZStack {
        RoundedRectangle(cornerRadius: 6)
          .fill(sess.source.accentColor.opacity(0.18))
          .frame(width: 24, height: 24)
        Image(systemName: sess.source.sfSymbol)
          .font(.system(size: 11, weight: .semibold))
          .foregroundStyle(sess.source.accentColor)
      }
      .help(sess.source.displayName)

      VStack(alignment: .leading, spacing: 2) {
        HStack(spacing: 4) {
          Text(sess.title)
            .font(.caption.bold())
            .lineLimit(1)
          Spacer()
          Text(sess.relativeLastActive())
            .font(.caption2.monospacedDigit())
            .foregroundStyle(.secondary)
        }
        HStack(spacing: 4) {
          Text(sess.source.shortBadge)
            .font(.system(size: 9, weight: .semibold))
            .foregroundStyle(sess.source.accentColor)
          Text("· \(sess.workspace)")
            .font(.caption2)
            .foregroundStyle(.secondary)
            .lineLimit(1)
          Spacer()
          Text("\(sess.messageCount)m")
            .font(.caption2.monospacedDigit())
            .foregroundStyle(.tertiary)
          Button {
            sessionStore.togglePin(uniqueKey: sess.uniqueKey)
          } label: {
            Image(systemName: sess.pinned ? "star.fill" : "star")
              .font(.system(size: 9))
              .foregroundStyle(sess.pinned ? .yellow : .secondary)
          }
          .buttonStyle(.plain)
        }
      }
    }
    .padding(6)
    .background(selected ? sess.source.accentColor.opacity(0.14) : Color.secondary.opacity(0.05))
    .clipShape(RoundedRectangle(cornerRadius: 7))
    .overlay(
      RoundedRectangle(cornerRadius: 7)
        .stroke(selected ? sess.source.accentColor.opacity(0.45) : Color.clear, lineWidth: 1)
    )
    .contentShape(Rectangle())
    .onTapGesture {
      sessionStore.selectedSessionId = sess.uniqueKey
      let loaded = sessionStore.loadMessages(for: sess, maxMessages: 80)
      var nextMessages: [ADEChatMessage] = [
        ADEChatMessage(
          role: "system",
          content: "[\(sess.source.shortBadge)] \(sess.title) · workspace: \(sess.workspace) · \(loaded.count) messages loaded · last active: \(sess.relativeLastActive())"
        )
      ]
      if loaded.isEmpty {
        let fname = URL(fileURLWithPath: sess.originPath).lastPathComponent
        nextMessages.append(
          ADEChatMessage(
            role: "system",
            content: "No textual chat turns found in \(fname)."
          )
        )
      } else {
        for m in loaded {
          nextMessages.append(ADEChatMessage(role: m.role, content: m.content, reasoning: m.reasoning))
        }
      }
      client.messages = nextMessages
    }
  }

  // MARK: - Center Column: DSH-Style Main Chat Stage & Floating Composer

  private var centerChatStage: some View {
    let wsName = URL(fileURLWithPath: client.workspacePath).lastPathComponent
    return VStack(spacing: 0) {
      // Minimal DSH Conversation Header
      HStack(spacing: 10) {
        if let active = sessionStore.selectedSession {
          Image(systemName: active.source.sfSymbol)
            .font(.caption)
            .foregroundStyle(active.source.accentColor)
          Text(active.title)
            .font(.caption.bold())
            .lineLimit(1)
          Text(active.workspace)
            .font(.caption2)
            .padding(.horizontal, 6)
            .padding(.vertical, 2)
            .background(Color.secondary.opacity(0.10))
            .clipShape(Capsule())
        } else {
          Label("New Conversation", systemImage: "bubble.left.and.text.bubble.right")
            .font(.caption.bold())
          if client.sessionId != "disconnected" {
            Text(String(client.sessionId.prefix(16)))
              .font(.system(.caption2, design: .monospaced))
              .foregroundStyle(.tertiary)
          }
        }
        Spacer()
        Button {
          vm.showSessionPopover.toggle()
        } label: {
          Image(systemName: "info.circle")
            .font(.callout)
            .foregroundStyle(.secondary)
        }
        .buttonStyle(.plain)
        .help("Session Details & Actions")
        .popover(isPresented: $vm.showSessionPopover, arrowEdge: .bottom) {
          sessionInfoPopover
        }
        Picker("", selection: $vm.showTouchCanvas) {
          Text("Chat").tag(false)
          Text("AlienTouch").tag(true)
        }
        .pickerStyle(.segmented)
        .frame(width: 148)
        .controlSize(.mini)
      }
      .padding(.horizontal, 16)
      .padding(.vertical, 8)
      .background(Color.secondary.opacity(0.04))

      Divider()

      if !client.liveLlmEnabled && client.provider != "ollama" {
        HStack(spacing: 10) {
          Image(systemName: "key.fill")
            .foregroundStyle(.orange)
          VStack(alignment: .leading, spacing: 1) {
            Text("\(client.apiKeyEnv) not configured — Live LLM is paused")
              .font(.caption.bold())
            Text("Local commands (/graph, /map, /fleet, /cost) work offline. Add your key to enable \(catalog.currentProvider?.name ?? client.provider) / \(client.modelId).")
              .font(.caption2)
              .foregroundStyle(.secondary)
              .lineLimit(2)
          }
          Spacer()
          Button("Configure \(client.apiKeyEnv)") {
            openModelsSheet()
          }
          .buttonStyle(.borderedProminent)
          .tint(.orange)
          .controlSize(.small)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 8)
        .background(Color.orange.opacity(0.12))
        Divider()
      }

      if !client.lastError.isEmpty {
        HStack(spacing: 8) {
          Image(systemName: "exclamationmark.triangle.fill")
            .foregroundStyle(.red)
            .font(.caption)
          Text(ADESecretMasker.mask(client.lastError))
            .font(.caption2)
            .lineLimit(2)
            .textSelection(.enabled)
          Spacer()
          Button {
            client.lastError = ""
          } label: {
            Image(systemName: "xmark")
              .font(.caption2)
          }
          .buttonStyle(.borderless)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 6)
        .background(Color.red.opacity(0.10))
        Divider()
      }

      if vm.showTouchCanvas {
        AlienHarnessADETouchRootView(store: vm.touchStore)
          .frame(maxWidth: .infinity, maxHeight: .infinity)
      } else {
        // Auto-scrolling DSH editorial thread or Welcome Hero
        if client.messages.isEmpty && client.actionCards.isEmpty {
          ADEEmptyChatHero(
            workspaceName: wsName,
            modelLabel: "\(catalog.currentProvider?.name ?? client.provider) · \(client.modelId)",
            agulPureAlien: client.agulKernel.isPureAlienActive,
            liveLlmReady: client.liveLlmEnabled,
            onSelectStarter: { prompt in
              vm.draftPrompt = prompt
              submitDraftPrompt()
            }
          )
          .frame(maxWidth: .infinity, maxHeight: .infinity)
        } else {
          ScrollViewReader { proxy in
            ScrollView {
              VStack(alignment: .leading, spacing: 20) {
                ForEach(Array(client.messages.enumerated()), id: \.element.id) { idx, msg in
                  chatMessageBubble(msg, index: idx)
                }

                ForEach(client.actionCards) { card in
                  actionCardView(card)
                }

                Color.clear
                  .frame(height: 4)
                  .id("chat-bottom")
              }
              .frame(maxWidth: 800, alignment: .leading)
              .padding(.horizontal, 28)
              .padding(.vertical, 22)
              .frame(maxWidth: .infinity, alignment: .center)
            }
            .onChange(of: client.messages.count) { _, _ in
              withAnimation(.easeOut(duration: 0.18)) {
                proxy.scrollTo("chat-bottom", anchor: .bottom)
              }
            }
            .onChange(of: client.messages.last?.content.count ?? 0) { _, _ in
              proxy.scrollTo("chat-bottom", anchor: .bottom)
            }
          }
          .frame(maxWidth: .infinity, maxHeight: .infinity)
        }

        // DSH-style Floating Composer Card
        floatingComposer
          .frame(maxWidth: 820)
          .padding(.horizontal, 22)
          .padding(.bottom, 16)
          .frame(maxWidth: .infinity, alignment: .center)
      }
    }
  }

  private var sessionInfoPopover: some View {
    VStack(alignment: .leading, spacing: 10) {
      Label("Session Details", systemImage: "doc.text.magnifyingglass")
        .font(.callout.bold())
      Divider()
      Group {
        detailRow("Session", client.sessionId)
        detailRow("Workspace", URL(fileURLWithPath: client.workspacePath).lastPathComponent)
        detailRow("Mode", client.activeMode)
        detailRow("Model", "\(client.provider)/\(client.modelId)")
        detailRow("Messages", "\(client.messages.count)")
        detailRow("Tokens", "in \(client.totalInputTokens) · out \(client.totalOutputTokens) · cache \(client.totalCacheReadTokens)")
        detailRow("Cache Hit", "\(client.cacheHitPct)%")
        detailRow("Cost", String(format: "$%.5f", client.totalCostUsd))
      }
      Divider()
      HStack {
        Button {
          copySessionMarkdown()
          vm.showSessionPopover = false
        } label: {
          Label("Copy Markdown", systemImage: "doc.on.doc")
        }
        .buttonStyle(.bordered)
        .controlSize(.small)
        Spacer()
        Button("Clear Chat") {
          startNewChat()
          vm.showSessionPopover = false
        }
        .buttonStyle(.bordered)
        .controlSize(.small)
      }
    }
    .padding(14)
    .frame(width: 300)
  }

  private func detailRow(_ label: String, _ value: String) -> some View {
    HStack {
      Text(label)
        .font(.caption2)
        .foregroundStyle(.secondary)
      Spacer()
      Text(value)
        .font(.system(.caption2, design: .monospaced))
        .lineLimit(1)
        .truncationMode(.middle)
    }
  }

  private func chatMessageBubble(_ msg: ADEChatMessage, index: Int) -> some View {
    let isUser = (msg.role == "user")
    let isSystem = (msg.role == "system")

    if isSystem {
      return AnyView(
        HStack(spacing: 6) {
          Image(systemName: "info.circle")
            .font(.caption2)
            .foregroundStyle(.secondary)
          Text(msg.content)
            .font(.caption)
            .foregroundStyle(.secondary)
            .lineLimit(2)
            .textSelection(.enabled)
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 6)
        .background(Color.secondary.opacity(0.08))
        .clipShape(Capsule())
        .frame(maxWidth: .infinity, alignment: .center)
      )
    }

    if isUser {
      return AnyView(
        HStack {
          Spacer(minLength: 80)
          Text(msg.content)
            .font(.body)
            .lineSpacing(3)
            .textSelection(.enabled)
            .padding(.horizontal, 14)
            .padding(.vertical, 10)
            .background(Color.accentColor.opacity(0.16))
            .clipShape(RoundedRectangle(cornerRadius: 16))
            .overlay(
              RoundedRectangle(cornerRadius: 16)
                .stroke(Color.accentColor.opacity(0.24), lineWidth: 1)
            )
            .frame(maxWidth: 580, alignment: .trailing)
        }
      )
    }

    // DSH Editorial Assistant Turn (full-width clean prose, NO outer border box)
    let displayModel = msg.modelLabel.isEmpty
      ? "\(catalog.currentProvider?.name ?? client.provider) · \(client.modelId)"
      : msg.modelLabel
    let thinkExpanded = vm.expandedThinkingIds.contains(msg.id) || (msg.isStreaming && vm.showReasoning)
    let prevUserPrompt: String? = {
      for j in stride(from: index - 1, through: 0, by: -1) {
        if client.messages[j].role == "user" { return client.messages[j].content }
      }
      return nil
    }()

    return AnyView(
      VStack(alignment: .leading, spacing: 10) {
        HStack(spacing: 6) {
          Image(systemName: "cpu.fill")
            .font(.caption2)
            .foregroundStyle(Color.accentColor)
          Text(displayModel)
            .font(.caption.bold())
            .foregroundStyle(.secondary)
          if msg.isStreaming {
            Circle()
              .fill(Color.green)
              .frame(width: 6, height: 6)
            Text("streaming")
              .font(.caption2)
              .foregroundStyle(.secondary)
          }
          Spacer()
        }

        if !msg.reasoning.isEmpty && vm.showReasoning {
          ADEThinkingDisclosure(
            reasoning: msg.reasoning,
            isStreaming: msg.isStreaming,
            isExpanded: thinkExpanded,
            onToggle: {
              if vm.expandedThinkingIds.contains(msg.id) {
                vm.expandedThinkingIds.remove(msg.id)
              } else {
                vm.expandedThinkingIds.insert(msg.id)
              }
            }
          )
        }

        if !msg.toolCalls.isEmpty {
          ADEToolCallListView(
            toolCalls: msg.toolCalls,
            expandedIds: vm.expandedToolIds,
            onToggle: { tid in
              if vm.expandedToolIds.contains(tid) {
                vm.expandedToolIds.remove(tid)
              } else {
                vm.expandedToolIds.insert(tid)
              }
            }
          )
        }

        if !msg.content.isEmpty {
          ADEMarkdownView(text: msg.content)
        }

        if !msg.isStreaming && (!msg.content.isEmpty || !msg.toolCalls.isEmpty) {
          ADEAssistantActionStrip(
            msg: msg,
            isCopied: vm.copiedMessageId == msg.id,
            onCopy: {
              NSPasteboard.general.clearContents()
              NSPasteboard.general.setString(msg.content, forType: .string)
              vm.copiedMessageId = msg.id
              Task { @MainActor in
                try? await Task.sleep(nanoseconds: 1_500_000_000)
                if vm.copiedMessageId == msg.id { vm.copiedMessageId = nil }
              }
            },
            onQuote: {
              let firstLine = msg.content.split(whereSeparator: \.isNewline).first.map(String.init) ?? ""
              let snippet = firstLine.count > 120 ? String(firstLine.prefix(120)) + "..." : firstLine
              vm.draftPrompt = "> \(snippet)\n\n"
            },
            onRetry: prevUserPrompt.map { p in
              {
                client.sendPrompt(p)
              }
            }
          )
        }
      }
      .frame(maxWidth: .infinity, alignment: .leading)
    )
  }

  private var triggerCandidates: [(label: String, detail: String, icon: String, insert: String)] {
    let trimmed = vm.draftPrompt
    if trimmed.hasPrefix("/") {
      let q = String(trimmed.dropFirst()).lowercased()
      let source = client.commands.isEmpty
        ? [
            ADECommandItem(name: "/graph", description: "Explore CodeGraph", source: "builtin"),
            ADECommandItem(name: "/goal", description: "Start bounded goal loop", source: "builtin"),
            ADECommandItem(name: "/map", description: "Repository structure map", source: "builtin"),
            ADECommandItem(name: "/compact", description: "Compact session context", source: "builtin"),
            ADECommandItem(name: "/cost", description: "Token & cache ledger", source: "builtin"),
          ]
        : client.commands
      return source
        .filter { q.isEmpty || $0.name.lowercased().contains(q) }
        .prefix(6)
        .map { ($0.name, $0.description, "command", $0.name + " ") }
    }
    if let atIdx = trimmed.lastIndex(of: "@") {
      let q = String(trimmed[trimmed.index(after: atIdx)...]).lowercased()
      return client.workspaceFiles
        .filter { q.isEmpty || $0.lowercased().contains(q) }
        .prefix(6)
        .map { ("@\($0)", "workspace file", "doc.text", String(trimmed[..<atIdx]) + "@\($0) ") }
    }
    return []
  }

  private var floatingComposer: some View {
    let canSend = !vm.draftPrompt.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    return VStack(spacing: 6) {
      let cands = triggerCandidates
      if !cands.isEmpty {
        VStack(alignment: .leading, spacing: 2) {
          ForEach(Array(cands.enumerated()), id: \.offset) { _, cand in
            Button {
              vm.draftPrompt = cand.insert
            } label: {
              HStack(spacing: 8) {
                Image(systemName: cand.icon)
                  .font(.caption2)
                  .foregroundStyle(Color.accentColor)
                  .frame(width: 14)
                Text(cand.label)
                  .font(.system(.caption, design: .monospaced).bold())
                Text(cand.detail)
                  .font(.caption2)
                  .foregroundStyle(.secondary)
                  .lineLimit(1)
                Spacer()
              }
              .padding(.horizontal, 10)
              .padding(.vertical, 5)
              .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
          }
        }
        .padding(6)
        .background(.regularMaterial)
        .clipShape(RoundedRectangle(cornerRadius: 12))
        .overlay(RoundedRectangle(cornerRadius: 12).stroke(Color.secondary.opacity(0.22)))
        .shadow(color: Color.black.opacity(0.08), radius: 6, y: 2)
      }

      VStack(spacing: 10) {
        TextField("Message \(catalog.currentProvider?.name ?? client.provider) / \(client.modelId), type / for commands, or @ for files...", text: $vm.draftPrompt, axis: .vertical)
          .textFieldStyle(.plain)
          .lineLimit(1...6)
          .font(.body)
          .onSubmit {
            submitDraftPrompt()
          }

        HStack(spacing: 8) {
          Picker("Mode", selection: $client.activeMode) {
            Text("Plan").tag("plan")
            Text("Act").tag("act")
            Text("Arch").tag("architect")
            Text("Rev").tag("review")
          }
          .labelsHidden()
          .pickerStyle(.segmented)
          .frame(width: 186)
          .controlSize(.small)
          .onChange(of: client.activeMode) { _, newMode in
            client.applyModeChange(newMode, apiKeyOverride: catalog.resolveApiKey(for: catalog.config.provider))
          }

          Button {
            openModelsSheet()
          } label: {
            HStack(spacing: 4) {
              Circle()
                .fill(client.liveLlmEnabled ? Color.green : Color.orange)
                .frame(width: 6, height: 6)
              Text(catalog.config.model)
                .font(.caption2.monospaced())
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 4)
            .background(Color.secondary.opacity(0.12))
            .clipShape(Capsule())
          }
          .buttonStyle(.plain)

          Button {
            vm.showReasoning.toggle()
          } label: {
            HStack(spacing: 4) {
              Image(systemName: "brain.head.profile")
              Text("Think")
            }
            .font(.caption2.bold())
            .foregroundStyle(vm.showReasoning ? Color.accentColor : Color.secondary)
            .padding(.horizontal, 8)
            .padding(.vertical, 4)
            .background(vm.showReasoning ? Color.accentColor.opacity(0.16) : Color.secondary.opacity(0.10))
            .clipShape(Capsule())
          }
          .buttonStyle(.plain)
          .help("Toggle reasoning/thinking blocks")

          Spacer()

          if client.cacheHitPct > 0 || client.totalCostUsd > 0 {
            Text(String(format: "cache %d%% · $%.4f", client.cacheHitPct, client.totalCostUsd))
              .font(.system(.caption2, design: .monospaced))
              .foregroundStyle(.secondary)
          }

          if client.busy {
            Button {
              client.sendCommand(type: "abort")
            } label: {
              Image(systemName: "stop.circle.fill")
                .font(.system(size: 24))
                .foregroundStyle(.red)
            }
            .buttonStyle(.plain)
            .help("Stop generating")
          } else {
            Button {
              submitDraftPrompt()
            } label: {
              Image(systemName: "arrow.up.circle.fill")
                .font(.system(size: 24))
                .foregroundStyle(canSend ? Color.accentColor : Color.secondary.opacity(0.45))
            }
            .buttonStyle(.plain)
            .disabled(!canSend)
            .help("Send message")
          }
        }
      }
      .padding(14)
      .background(.regularMaterial)
      .clipShape(RoundedRectangle(cornerRadius: 16))
      .overlay(
        RoundedRectangle(cornerRadius: 16)
          .stroke(Color.secondary.opacity(0.28), lineWidth: 1)
      )
      .shadow(color: Color.black.opacity(0.10), radius: 10, y: 3)
    }
  }

  private func actionCardView(_ card: ADEActionCard) -> some View {
    VStack(alignment: .leading, spacing: 6) {
      HStack {
        Label(card.tool.uppercased(), systemImage: "bolt.shield.fill")
          .font(.caption2.bold())
        Text(card.risk)
          .font(.caption2)
          .padding(.horizontal, 6)
          .padding(.vertical, 2)
          .background(card.risk == "high" || card.risk == "critical" ? Color.red.opacity(0.2) : Color.blue.opacity(0.15))
          .clipShape(Capsule())
        Spacer()
        Text(card.status.uppercased())
          .font(.caption2.bold())
          .foregroundStyle(.secondary)
      }
      Text(card.title).font(.callout)
      if card.status == "pending" {
        HStack {
          Button("Approve") { client.decideCard(id: card.id, approve: true) }
            .buttonStyle(.borderedProminent).controlSize(.small)
          Button("Deny") { client.decideCard(id: card.id, approve: false) }
            .buttonStyle(.bordered).controlSize(.small)
        }
      }
    }
    .padding(12)
    .background(.ultraThinMaterial)
    .clipShape(RoundedRectangle(cornerRadius: 10))
    .overlay(RoundedRectangle(cornerRadius: 10).stroke(Color.secondary.opacity(0.25)))
  }

  // MARK: - Right Column: DSH-Style Right Dock Sidebar

  private var rightDockSidebar: some View {
    let tabs = [
      ("Files", "Files", "folder"),
      ("Terminal", "Term", "terminal"),
      ("CodeGraph", "Graph", "point.3.connected.trianglepath.dotted"),
      ("Goal", "Goal", "flag.checkered"),
      ("Team", "Team", "person.3"),
      ("Plugins", "Exts", "puzzlepiece.extension"),
    ]
    return VStack(spacing: 0) {
      HStack(spacing: 2) {
        ForEach(tabs, id: \.0) { id, label, icon in
          Button {
            vm.rightTab = id
          } label: {
            VStack(spacing: 2) {
              Image(systemName: icon).font(.system(size: 11))
              Text(label).font(.system(size: 9, weight: .semibold))
            }
            .frame(maxWidth: .infinity)
            .padding(.vertical, 5)
            .background(vm.rightTab == id ? Color.accentColor.opacity(0.20) : Color.clear)
            .foregroundStyle(vm.rightTab == id ? Color.accentColor : Color.secondary)
            .clipShape(RoundedRectangle(cornerRadius: 6))
          }
          .buttonStyle(.plain)
          .help(id)
        }
      }
      .padding(.horizontal, 6)
      .padding(.vertical, 5)
      Divider()
      ScrollView {
        VStack(alignment: .leading, spacing: 8) {
          switch vm.rightTab {
          case "Files":
            ForEach(client.workspaceFiles, id: \.self) { file in
              HStack(spacing: 6) {
                Image(systemName: "doc.text").font(.caption2).foregroundStyle(.secondary)
                Text(file).font(.system(.caption, design: .monospaced)).lineLimit(1)
                Spacer()
              }
            }
          case "Terminal":
            ForEach(Array(client.terminalLines.enumerated()), id: \.offset) { _, line in
              Text(line)
                .font(.system(.caption2, design: .monospaced))
                .textSelection(.enabled)
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            if !client.toolLog.isEmpty {
              Divider()
              Text("Tool Activity").font(.caption.bold())
              ForEach(Array(client.toolLog.enumerated()), id: \.offset) { _, entry in
                Text(entry).font(.system(.caption2, design: .monospaced))
              }
            }
          case "CodeGraph":
            Text("CodeGraph Explorer (/graph)").font(.caption.bold())
            Text("Backed by Pure-Alien db.graph in alien-harness.").font(.caption2).foregroundStyle(.secondary)
            Text("Symbols | Callers | Blast Radius | Audit").font(.system(.caption2, design: .monospaced))
            Button("Run /graph audit") {
              client.sendPrompt("/graph audit")
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
          case "Goal":
            Text("Goal: \(client.goal.goalId)").font(.caption.bold())
            if !client.goal.objective.isEmpty {
              Text(client.goal.objective)
                .font(.caption2)
                .foregroundStyle(.primary)
                .textSelection(.enabled)
            }
            ProgressView(value: client.goal.percent, total: 100)
            Text("Round \(client.goal.round)/\(client.goal.maxRounds) · Checks \(client.goal.checksPassed)/\(client.goal.checksRequired)")
              .font(.caption2)
            Text("Status: \(client.goal.status) · Spent: \(String(format: "$%.4f", Double(client.goal.spentMicroUsd) / 1_000_000.0))")
              .font(.caption2)
              .foregroundStyle(.secondary)
          case "Team":
            ForEach(client.lanes) { lane in
              HStack {
                VStack(alignment: .leading, spacing: 2) {
                  Text(lane.role).font(.caption.bold())
                  Text(lane.model).font(.system(.caption2, design: .monospaced)).foregroundStyle(.secondary)
                }
                Spacer()
                Text(lane.state)
                  .font(.caption2)
                  .padding(.horizontal, 6)
                  .padding(.vertical, 2)
                  .background(Color.secondary.opacity(0.14))
                  .clipShape(Capsule())
              }
            }
          case "Plugins":
            ForEach(client.plugins) { plugin in
              HStack {
                VStack(alignment: .leading, spacing: 2) {
                  Text(plugin.title).font(.caption.bold())
                  Text("\(plugin.slot) · \(plugin.tier)\(plugin.core ? " · core" : "")")
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                }
                Spacer()
                Toggle("", isOn: Binding(
                  get: { plugin.enabled },
                  set: { _ in client.togglePlugin(id: plugin.id) }
                ))
                .labelsHidden()
                .disabled(plugin.core && plugin.enabled)
                .controlSize(.mini)
              }
            }
          default:
            EmptyView()
          }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(10)
      }
    }
  }

  // MARK: - Bottom Status Bar

  private var statusBar: some View {
    HStack(spacing: 16) {
      Text("mode=\(client.activeMode)")
      Text("agent=\(client.busy ? "busy" : "idle")")
      Text("agul=\(client.agulKernel.isPureAlienActive ? "pure-alien" : "fallback")")
        .foregroundStyle(client.agulKernel.isPureAlienActive ? Color.green : Color.orange)
      Text("model=\(client.provider)/\(client.modelId)")
      Spacer()
      Text("sessions=\(sessionStore.sessions.count)")
      Text("commands=\(client.commands.count)")
      Text("invalid=\(client.invalidEventCount)")
      Text(String(format: "cost=$%.4f", client.totalCostUsd))
      Text("cache=\(client.cacheHitPct)%")
    }
    .font(.system(.caption2, design: .monospaced))
    .foregroundStyle(.secondary)
    .padding(.horizontal, 12)
    .padding(.vertical, 4)
    .background(.bar)
  }

  // MARK: - Modal Sheets

  private var commandPaletteSheet: some View {
    VStack(alignment: .leading, spacing: 10) {
      Text("Command Palette").font(.headline)
      TextField("Type a command...", text: $vm.paletteQuery)
        .textFieldStyle(.roundedBorder)
      List(client.commands.filter {
        vm.paletteQuery.isEmpty
          || $0.name.localizedCaseInsensitiveContains(vm.paletteQuery)
          || $0.description.localizedCaseInsensitiveContains(vm.paletteQuery)
      }) { cmd in
        Button {
          client.sendPrompt(cmd.name)
          vm.showPalette = false
        } label: {
          VStack(alignment: .leading) {
            Text(cmd.name).font(.system(.body, design: .monospaced))
            Text(cmd.description).font(.caption).foregroundStyle(.secondary)
          }
        }
        .buttonStyle(.plain)
      }
      HStack {
        Spacer()
        Button("Close") { vm.showPalette = false }
      }
    }
    .padding(16)
    .frame(width: 480, height: 360)
  }

  private var modelsSettingsSheet: some View {
    let filteredProviders = catalog.providers.filter {
      vm.providerSearch.isEmpty
        || $0.name.localizedCaseInsensitiveContains(vm.providerSearch)
        || $0.id.localizedCaseInsensitiveContains(vm.providerSearch)
    }
    let activeProv = catalog.provider(for: catalog.selectedProviderId) ?? catalog.providers.first
    let filteredModels = (activeProv?.models ?? []).filter {
      vm.modelSearch.isEmpty
        || $0.id.localizedCaseInsensitiveContains(vm.modelSearch)
        || $0.name.localizedCaseInsensitiveContains(vm.modelSearch)
    }
    let envKey = activeProv?.envKey ?? "OPENAI_API_KEY"
    let envSet = catalog.isEnvKeyConfigured(envKey)

    return VStack(spacing: 0) {
      HStack {
        Label("Providers & Models (models.dev)", systemImage: "server.rack")
          .font(.headline)
        Spacer()
        Text(catalog.syncStatus)
          .font(.caption)
          .foregroundStyle(.secondary)
          .lineLimit(1)
        Button {
          Task { await catalog.syncFromModelsDev() }
        } label: {
          Label(catalog.isSyncing ? "Syncing..." : "Sync models.dev", systemImage: "arrow.triangle.2.circlepath")
        }
        .disabled(catalog.isSyncing)
        .buttonStyle(.bordered)
      }
      .padding(14)
      Divider()

      HStack(spacing: 0) {
        VStack(spacing: 8) {
          TextField("Filter providers...", text: $vm.providerSearch)
            .textFieldStyle(.roundedBorder)
            .padding([.horizontal, .top], 10)
          List(filteredProviders, selection: Binding(
            get: { catalog.selectedProviderId },
            set: { newId in
              guard let pid = newId, let p = catalog.provider(for: pid) else { return }
              catalog.selectedProviderId = pid
              catalog.selectedModelId = p.models.first?.id ?? ""
              vm.draftApiBase = catalog.effectiveApiBase(for: pid)
              vm.draftDialect = p.dialect
              vm.draftApiKey = ""
            }
          )) { prov in
            HStack {
              VStack(alignment: .leading, spacing: 2) {
                Text(prov.name).font(.callout.bold())
                Text("\(prov.models.count) models · \(prov.dialect)")
                  .font(.caption2)
                  .foregroundStyle(.secondary)
              }
              Spacer()
              if prov.id == catalog.config.provider {
                Image(systemName: "checkmark.circle.fill")
                  .foregroundStyle(.green)
                  .font(.caption)
              }
            }
            .tag(prov.id)
          }
        }
        .frame(width: 220)

        Divider()

        VStack(alignment: .leading, spacing: 12) {
          if let prov = activeProv {
            HStack {
              Text(prov.name).font(.title3.bold())
              Spacer()
              Text(envSet ? "\(envKey): configured" : "\(envKey): missing")
                .font(.caption)
                .padding(.horizontal, 8)
                .padding(.vertical, 3)
                .background(envSet ? Color.green.opacity(0.18) : Color.orange.opacity(0.18))
                .clipShape(Capsule())
            }

            HStack(spacing: 12) {
              VStack(alignment: .leading, spacing: 4) {
                Text("API Base URL").font(.caption).foregroundStyle(.secondary)
                TextField(prov.apiBase, text: $vm.draftApiBase)
                  .textFieldStyle(.roundedBorder)
              }
              VStack(alignment: .leading, spacing: 4) {
                Text("Dialect").font(.caption).foregroundStyle(.secondary)
                Picker("", selection: $vm.draftDialect) {
                  Text("openai").tag("openai")
                  Text("anthropic").tag("anthropic")
                  Text("google").tag("google")
                  Text("openai-responses").tag("openai-responses")
                }
                .labelsHidden()
                .frame(width: 150)
              }
            }

            VStack(alignment: .leading, spacing: 4) {
              HStack {
                Text("API Key (\(envKey), saved locally at ~/.config/alien-harness-desktop/secrets.json, chmod 0600)")
                  .font(.caption)
                  .foregroundStyle(.secondary)
                Spacer()
                if catalog.hasSavedOverride(for: envKey) {
                  Button("Clear Saved Key") {
                    catalog.clearSavedApiKey(envVar: envKey)
                    let eff = catalog.resolveApiKey(for: catalog.config.provider)
                    if catalog.config.provider == prov.id {
                      client.switchModel(
                        provider: catalog.config.provider,
                        model: catalog.config.model,
                        apiBase: catalog.config.apiBase,
                        apiDialect: catalog.config.apiDialect,
                        apiKeyEnv: catalog.config.apiKeyEnv,
                        apiKeyOverride: eff.isEmpty ? nil : eff
                      )
                    }
                  }
                  .buttonStyle(.borderless)
                  .font(.caption2)
                  .foregroundStyle(.red)
                }
              }
              SecureField(envSet ? "Configured (enter new key to replace)..." : "Enter \(envKey)...", text: $vm.draftApiKey)
                .textFieldStyle(.roundedBorder)
              let pendingKeyLen = vm.draftApiKey.trimmingCharacters(in: .whitespacesAndNewlines).count
              if pendingKeyLen > 0 {
                Text("Ready to save (\(pendingKeyLen) chars) to ~/.config/alien-harness-desktop/secrets.json (0600)")
                  .font(.caption2)
                  .foregroundStyle(.green)
              }
            }

            TextField("Filter models...", text: $vm.modelSearch)
              .textFieldStyle(.roundedBorder)

            List(filteredModels) { m in
              Button {
                catalog.selectedModelId = m.id
              } label: {
                HStack(spacing: 8) {
                  Image(systemName: catalog.selectedModelId == m.id ? "largecircle.fill.circle" : "circle")
                    .foregroundStyle(catalog.selectedModelId == m.id ? Color.accentColor : Color.secondary)
                  VStack(alignment: .leading, spacing: 2) {
                    Text(m.id).font(.system(.callout, design: .monospaced).bold())
                    HStack(spacing: 6) {
                      Text(m.contextBadge).font(.caption2).foregroundStyle(.secondary)
                      Text(m.priceBadge).font(.caption2).foregroundStyle(.secondary)
                      if m.reasoning { Text("Reasoning").font(.caption2).padding(.horizontal, 4).background(Color.blue.opacity(0.14)).clipShape(Capsule()) }
                      if m.toolCall { Text("Tools").font(.caption2).padding(.horizontal, 4).background(Color.purple.opacity(0.14)).clipShape(Capsule()) }
                      if m.vision { Text("Vision").font(.caption2).padding(.horizontal, 4).background(Color.green.opacity(0.14)).clipShape(Capsule()) }
                    }
                  }
                  Spacer()
                }
              }
              .buttonStyle(.plain)
            }
          }
        }
        .padding(14)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
      }

      Divider()
      HStack {
        Text("Default config: ~/.config/alien-harness-desktop/config.json")
          .font(.caption2)
          .foregroundStyle(.secondary)
        Spacer()
        Button("Cancel") { vm.showModelsSheet = false }
        Button("Save & Apply") {
          let pid = catalog.selectedProviderId
          let mid = catalog.selectedModelId.isEmpty ? (activeProv?.models.first?.id ?? "deepseek-flash") : catalog.selectedModelId
          let base = vm.draftApiBase
          let dialect = vm.draftDialect
          let keyOv = vm.draftApiKey
          catalog.applySelection(providerId: pid, modelId: mid, customBase: base, dialect: dialect, apiKeyOverride: keyOv)
          let effectiveKey = catalog.resolveApiKey(for: catalog.config.provider)
          client.switchModel(
            provider: catalog.config.provider,
            model: catalog.config.model,
            apiBase: catalog.config.apiBase,
            apiDialect: catalog.config.apiDialect,
            apiKeyEnv: catalog.config.apiKeyEnv,
            apiKeyOverride: effectiveKey.isEmpty ? nil : effectiveKey
          )
          if client.liveLlmEnabled {
            client.terminalLines.append("[config] saved provider=\(catalog.config.provider)/\(catalog.config.model) live-llm=enabled")
          }
          vm.draftApiKey = ""
          vm.showModelsSheet = false
        }
        .buttonStyle(.borderedProminent)
      }
      .padding(12)
    }
    .frame(width: 780, height: 540)
  }

  private var sessionImportSheet: some View {
    VStack(spacing: 0) {
      HStack {
        Label("ADE & IDE Session Import / Sync", systemImage: "arrow.triangle.2.circlepath.circle.fill")
          .font(.headline)
        Spacer()
        Text("\(sessionStore.sessions.count) sessions synced")
          .font(.caption)
          .foregroundStyle(.secondary)
      }
      .padding(14)
      Divider()

      VStack(alignment: .leading, spacing: 6) {
        HStack {
          Text(sessionStore.isSyncing ? "Syncing \(sessionStore.currentSyncSource)..." : "Ready · sorted by Last Active ↓")
            .font(.caption.bold())
          Spacer()
          Text("\(Int(sessionStore.syncProgress * 100))%")
            .font(.caption.monospacedDigit())
            .foregroundStyle(.secondary)
        }
        ProgressView(value: sessionStore.syncProgress)
      }
      .padding(14)

      Divider()

      List(sessionStore.sourceProgress) { sp in
        HStack(spacing: 10) {
          ZStack {
            RoundedRectangle(cornerRadius: 6)
              .fill(sp.source.accentColor.opacity(0.18))
              .frame(width: 28, height: 28)
            Image(systemName: sp.source.sfSymbol)
              .font(.system(size: 13, weight: .semibold))
              .foregroundStyle(sp.source.accentColor)
          }
          VStack(alignment: .leading, spacing: 2) {
            Text(sp.source.displayName).font(.callout.bold())
            Text(sp.sourcePath)
              .font(.system(.caption2, design: .monospaced))
              .foregroundStyle(.secondary)
              .lineLimit(1)
          }
          Spacer()
          switch sp.state {
          case .pending:
            Text("Pending").font(.caption2).foregroundStyle(.secondary)
          case .scanning:
            HStack(spacing: 4) {
              ProgressView().controlSize(.mini)
              Text("Scanning").font(.caption2)
            }
          case .imported:
            Text("Imported \(sp.importedCount) · \(sp.elapsedMs)ms")
              .font(.caption2.bold())
              .padding(.horizontal, 8)
              .padding(.vertical, 3)
              .background(Color.green.opacity(0.18))
              .clipShape(Capsule())
          case .empty:
            Text("0 found").font(.caption2).foregroundStyle(.secondary)
          case .error:
            Text("Error").font(.caption2).foregroundStyle(.red)
          }
        }
        .padding(.vertical, 2)
      }

      Divider()
      HStack {
        Text("Read-only scan · secrets automatically masked")
          .font(.caption2)
          .foregroundStyle(.secondary)
        Spacer()
        Button("Done") { vm.showImportSheet = false }
        Button("Sync All Sources") {
          Task { await sessionStore.syncAllSources() }
        }
        .buttonStyle(.borderedProminent)
        .disabled(sessionStore.isSyncing)
      }
      .padding(12)
    }
    .frame(width: 680, height: 500)
  }

  private var protocolsSheet: some View {
    let exePath = Bundle.main.executablePath ?? CommandLine.arguments.first ?? "AlienHarnessADE"
    let ws = client.workspacePath
    let snippet: String = {
      switch vm.protocolSnippetTab {
      case "MCP Stdio":
        return protocols.mcpStdioConfigSnippet(binPath: exePath, workspace: ws)
      case "MCP HTTP":
        return protocols.mcpHttpConfigSnippet()
      default:
        return protocols.zedAcpConfigSnippet(binPath: exePath, workspace: ws)
      }
    }()

    return VStack(spacing: 0) {
      HStack {
        Label("ACP v1 & MCP 2025-03-26 Servers", systemImage: "network")
          .font(.headline)
        Spacer()
        Text("Loopback-only (127.0.0.1)")
          .font(.caption)
          .padding(.horizontal, 8)
          .padding(.vertical, 3)
          .background(Color.green.opacity(0.16))
          .clipShape(Capsule())
      }
      .padding(14)
      Divider()

      HStack(spacing: 12) {
        VStack(alignment: .leading, spacing: 8) {
          HStack {
            Circle().fill(protocols.acpRunning ? Color.green : Color.gray).frame(width: 8, height: 8)
            Text("ACP v1 Server").font(.callout.bold())
            Spacer()
            Button(protocols.acpRunning ? "Stop" : "Start") {
              if protocols.acpRunning { protocols.stopAcp() } else { protocols.startAcp() }
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
          }
          Text("TCP: 127.0.0.1:\(protocols.acpPort)").font(.system(.caption, design: .monospaced))
          Text("Stdio: --acp --workspace <dir>").font(.system(.caption2, design: .monospaced)).foregroundStyle(.secondary)
          Text("Spec: agentclientprotocol.com (v1) · \(protocols.acpRequestCount) reqs")
            .font(.caption2)
            .foregroundStyle(.secondary)
        }
        .padding(12)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color.secondary.opacity(0.08))
        .clipShape(RoundedRectangle(cornerRadius: 10))

        VStack(alignment: .leading, spacing: 8) {
          HStack {
            Circle().fill(protocols.mcpRunning ? Color.green : Color.gray).frame(width: 8, height: 8)
            Text("MCP 2025-03-26 Server").font(.callout.bold())
            Spacer()
            Button(protocols.mcpRunning ? "Stop" : "Start") {
              if protocols.mcpRunning { protocols.stopMcp() } else { protocols.startMcp() }
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
          }
          Text("HTTP: http://127.0.0.1:\(protocols.mcpPort)/mcp").font(.system(.caption, design: .monospaced))
          Text("Stdio: --mcp --workspace <dir>").font(.system(.caption2, design: .monospaced)).foregroundStyle(.secondary)
          Text("6 tools · 3 resources · \(protocols.mcpRequestCount) reqs")
            .font(.caption2)
            .foregroundStyle(.secondary)
        }
        .padding(12)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color.secondary.opacity(0.08))
        .clipShape(RoundedRectangle(cornerRadius: 10))
      }
      .padding(14)

      VStack(alignment: .leading, spacing: 8) {
        HStack {
          Picker("Client Config", selection: $vm.protocolSnippetTab) {
            Text("Zed ACP").tag("Zed ACP")
            Text("MCP Stdio").tag("MCP Stdio")
            Text("MCP HTTP").tag("MCP HTTP")
          }
          .labelsHidden()
          .pickerStyle(.segmented)
          .frame(width: 280)
          Spacer()
          if !vm.copiedNotice.isEmpty {
            Text(vm.copiedNotice).font(.caption2).foregroundStyle(.green)
          }
          Button {
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(snippet, forType: .string)
            vm.copiedNotice = "Copied!"
          } label: {
            Label("Copy Config", systemImage: "doc.on.doc")
          }
          .buttonStyle(.bordered)
          .controlSize(.small)
        }

        ScrollView {
          Text(snippet)
            .font(.system(.caption, design: .monospaced))
            .textSelection(.enabled)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(10)
        }
        .frame(height: 150)
        .background(Color(nsColor: .textBackgroundColor))
        .clipShape(RoundedRectangle(cornerRadius: 8))
        .overlay(RoundedRectangle(cornerRadius: 8).stroke(Color.secondary.opacity(0.2)))

        Text("Live Activity (secrets redacted)").font(.caption.bold())
        ScrollView {
          LazyVStack(alignment: .leading, spacing: 3) {
            if protocols.eventLog.isEmpty {
              Text("Waiting for ACP or MCP client connections...").font(.caption2).foregroundStyle(.secondary)
            } else {
              ForEach(Array(protocols.eventLog.enumerated()), id: \.offset) { _, entry in
                Text(entry).font(.system(.caption2, design: .monospaced)).frame(maxWidth: .infinity, alignment: .leading)
              }
            }
          }
          .padding(8)
        }
        .frame(height: 110)
        .background(Color.secondary.opacity(0.06))
        .clipShape(RoundedRectangle(cornerRadius: 8))
      }
      .padding(.horizontal, 14)

      Divider()
      HStack {
        Text("Default model: \(catalog.config.provider)/\(catalog.config.model)")
          .font(.caption2)
          .foregroundStyle(.secondary)
        Spacer()
        Button("Done") { vm.showProtocolsSheet = false }
          .buttonStyle(.borderedProminent)
      }
      .padding(12)
    }
    .frame(width: 720, height: 520)
  }

  private func approvalSheet(card: ADEActionCard) -> some View {
    VStack(alignment: .leading, spacing: 12) {
      Label("Approval Required (\(card.risk.uppercased()))", systemImage: "exclamationmark.shield.fill")
        .font(.headline)
        .foregroundStyle(.red)
      Text("Tool: \(card.tool)").font(.system(.body, design: .monospaced))
      Text(card.title)
      HStack {
        Spacer()
        Button("Deny") { client.decideCard(id: card.id, approve: false) }
        Button("Approve") { client.decideCard(id: card.id, approve: true) }
          .buttonStyle(.borderedProminent)
      }
    }
    .padding(20)
    .frame(width: 420)
  }
}
