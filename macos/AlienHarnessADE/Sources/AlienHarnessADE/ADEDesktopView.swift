import SwiftUI
import AlienHarnessADECore

public struct ADEDesktopView: View {
  @Bindable var client: HarnessRpcClient
  private let _showSidebar = SwiftUI.State<Bool>(initialValue: true)
  private let _showBottomDrawer = SwiftUI.State<Bool>(initialValue: true)
  private let _showPalette = SwiftUI.State<Bool>(initialValue: false)
  private let _showTouchCanvas = SwiftUI.State<Bool>(initialValue: false)
  private let _sidebarTab = SwiftUI.State<String>(initialValue: "Files")
  private let _rightTab = SwiftUI.State<String>(initialValue: "CodeGraph")
  private let _bottomTab = SwiftUI.State<String>(initialValue: "Team")
  private let _draftPrompt = SwiftUI.State<String>(initialValue: "")
  private let _paletteQuery = SwiftUI.State<String>(initialValue: "")
  private let _showReasoning = SwiftUI.State<Bool>(initialValue: true)
  private let _touchStore = SwiftUI.State<AlienHarnessADETouchStore>(initialValue: AlienHarnessADETouchStore())

  private var showSidebar: Bool {
    get { _showSidebar.wrappedValue }
    nonmutating set { _showSidebar.wrappedValue = newValue }
  }
  private var showBottomDrawer: Bool {
    get { _showBottomDrawer.wrappedValue }
    nonmutating set { _showBottomDrawer.wrappedValue = newValue }
  }
  private var showPalette: Bool {
    get { _showPalette.wrappedValue }
    nonmutating set { _showPalette.wrappedValue = newValue }
  }
  private var showTouchCanvas: Bool {
    get { _showTouchCanvas.wrappedValue }
    nonmutating set { _showTouchCanvas.wrappedValue = newValue }
  }
  private var sidebarTab: String {
    get { _sidebarTab.wrappedValue }
    nonmutating set { _sidebarTab.wrappedValue = newValue }
  }
  private var rightTab: String {
    get { _rightTab.wrappedValue }
    nonmutating set { _rightTab.wrappedValue = newValue }
  }
  private var bottomTab: String {
    get { _bottomTab.wrappedValue }
    nonmutating set { _bottomTab.wrappedValue = newValue }
  }
  private var draftPrompt: String {
    get { _draftPrompt.wrappedValue }
    nonmutating set { _draftPrompt.wrappedValue = newValue }
  }
  private var paletteQuery: String {
    get { _paletteQuery.wrappedValue }
    nonmutating set { _paletteQuery.wrappedValue = newValue }
  }
  private var showReasoning: Bool {
    get { _showReasoning.wrappedValue }
    nonmutating set { _showReasoning.wrappedValue = newValue }
  }
  private var touchStore: AlienHarnessADETouchStore { _touchStore.wrappedValue }

  public init(client: HarnessRpcClient) {
    self.client = client
  }

  public var body: some View {
    VStack(spacing: 0) {
      toolbarBar
      Divider()
      HSplitView {
        if showSidebar {
          leftSidebar
            .frame(minWidth: 210, idealWidth: 250, maxWidth: 340)
        }
        VSplitView {
          HSplitView {
            centerPane
              .frame(minWidth: 400, idealWidth: 640)
            rightInspector
              .frame(minWidth: 260, idealWidth: 320, maxWidth: 440)
          }
          if showBottomDrawer {
            bottomDrawer
              .frame(minHeight: 140, idealHeight: 185, maxHeight: 320)
          }
        }
      }
      Divider()
      statusBar
    }
    .sheet(isPresented: _showPalette.projectedValue) { commandPaletteSheet }
    .sheet(item: Binding(
      get: { client.pendingApproval },
      set: { client.pendingApproval = $0 }
    )) { card in
      approvalSheet(card: card)
    }
    .background(hiddenShortcutButtons)
  }

  private var hiddenShortcutButtons: some View {
    Group {
      Button("") { showPalette.toggle() }.keyboardShortcut("k", modifiers: .command)
      Button("") { showSidebar.toggle() }.keyboardShortcut("b", modifiers: .command)
      Button("") { showBottomDrawer.toggle() }.keyboardShortcut("j", modifiers: .command)
      Button("") { rightTab = "CodeGraph" }.keyboardShortcut("g", modifiers: [.command, .shift])
    }
    .hidden()
  }

  private var toolbarBar: some View {
    HStack(spacing: 12) {
      Label("Alien Harness ADE", systemImage: "cpu.fill")
        .font(.headline)
      Picker("Mode", selection: $client.activeMode) {
        Text("Plan").tag("plan")
        Text("Act").tag("act")
        Text("Architect").tag("architect")
        Text("Review").tag("review")
      }
      .pickerStyle(.segmented)
      .frame(width: 280)
      Spacer()
      Toggle("AlienTouch View", isOn: _showTouchCanvas.projectedValue)
        .toggleStyle(.switch)
        .controlSize(.small)
      Button { showPalette = true } label: {
        Label("Cmd+K", systemImage: "magnifyingglass")
      }
      .buttonStyle(.bordered)
      Circle()
        .fill(client.connected ? Color.green : Color.orange)
        .frame(width: 8, height: 8)
      Text(client.connected ? "RPC Live" : "Standby")
        .font(.caption)
        .foregroundStyle(.secondary)
    }
    .padding(.horizontal, 12)
    .padding(.vertical, 8)
    .background(.bar)
  }

  private var leftSidebar: some View {
    VStack(spacing: 0) {
      Picker("", selection: _sidebarTab.projectedValue) {
        Text("Files").tag("Files")
        Text("Sessions").tag("Sessions")
        Text("Plugins").tag("Plugins")
      }
      .pickerStyle(.segmented)
      .padding(8)
      Divider()
      ScrollView {
        LazyVStack(alignment: .leading, spacing: 6) {
          if sidebarTab == "Files" {
            ForEach(client.workspaceFiles, id: \.self) { file in
              Label(file, systemImage: "doc.text")
                .font(.system(.caption, design: .monospaced))
                .lineLimit(1)
            }
          } else if sidebarTab == "Sessions" {
            VStack(alignment: .leading, spacing: 8) {
              Text("Active Session").font(.caption.bold()).foregroundStyle(.secondary)
              Text(client.sessionId).font(.system(.caption, design: .monospaced))
              Text("Preset: \(client.agentPreset)").font(.caption)
              Text("Permissions: \(client.permissionPreset)").font(.caption)
            }
          } else {
            ForEach(client.plugins) { plugin in
              HStack {
                VStack(alignment: .leading, spacing: 2) {
                  Text(plugin.title).font(.caption.bold())
                  Text("\(plugin.slot) | \(plugin.tier)\(plugin.core ? " | core" : "")")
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
              .padding(.vertical, 2)
            }
          }
        }
        .padding(10)
      }
    }
  }

  private var centerPane: some View {
    Group {
      if showTouchCanvas {
        VStack(spacing: 0) {
          HStack {
            Text("Single-Source AlienTouch View (AM_PROFILE_UI_V1)")
              .font(.caption.bold())
              .foregroundStyle(.secondary)
            Spacer()
          }
          .padding(8)
          Divider()
          AlienHarnessADETouchRootView(store: touchStore)
        }
      } else {
        VStack(spacing: 0) {
          ScrollView {
            LazyVStack(alignment: .leading, spacing: 10) {
              ForEach(client.messages) { msg in
                VStack(alignment: .leading, spacing: 4) {
                  Text(msg.role.uppercased())
                    .font(.caption2.bold())
                    .foregroundStyle(msg.role == "user" ? Color.accentColor : Color.secondary)
                  if !msg.reasoning.isEmpty && showReasoning {
                    Text(msg.reasoning)
                      .font(.caption)
                      .foregroundStyle(.secondary)
                      .padding(6)
                      .background(Color.secondary.opacity(0.1))
                      .clipShape(RoundedRectangle(cornerRadius: 6))
                  }
                  Text(msg.content)
                    .textSelection(.enabled)
                    .font(.body)
                }
                .padding(10)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(.quaternary.opacity(0.35))
                .clipShape(RoundedRectangle(cornerRadius: 8))
              }
              ForEach(client.actionCards) { card in
                actionCardView(card)
              }
            }
            .padding(12)
          }
          Divider()
          HStack(spacing: 8) {
            TextField("Message agent, /command, or @file...", text: _draftPrompt.projectedValue)
              .textFieldStyle(.roundedBorder)
              .onSubmit {
                client.sendPrompt(draftPrompt)
                draftPrompt = ""
              }
            Button("Send") {
              client.sendPrompt(draftPrompt)
              draftPrompt = ""
            }
            .buttonStyle(.borderedProminent)
          }
          .padding(10)
        }
      }
    }
  }

  private func actionCardView(_ card: ADEActionCard) -> some View {
    VStack(alignment: .leading, spacing: 6) {
      HStack {
        Text(card.tool.uppercased()).font(.caption2.bold())
        Text(card.risk).font(.caption2).padding(.horizontal, 6).padding(.vertical, 2)
          .background(card.risk == "high" || card.risk == "critical" ? Color.red.opacity(0.2) : Color.blue.opacity(0.15))
          .clipShape(Capsule())
        Spacer()
        Text(card.status).font(.caption.bold()).foregroundStyle(.secondary)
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
    .padding(10)
    .background(.ultraThinMaterial)
    .clipShape(RoundedRectangle(cornerRadius: 8))
    .overlay(RoundedRectangle(cornerRadius: 8).stroke(Color.secondary.opacity(0.25)))
  }

  private var rightInspector: some View {
    VStack(spacing: 0) {
      Picker("", selection: _rightTab.projectedValue) {
        Text("Diff").tag("Diff")
        Text("CodeGraph").tag("CodeGraph")
        Text("Goal").tag("Goal")
      }
      .pickerStyle(.segmented)
      .padding(8)
      Divider()
      ScrollView {
        VStack(alignment: .leading, spacing: 8) {
          if rightTab == "CodeGraph" {
            Text("CodeGraph Explorer (/graph)").font(.caption.bold())
            Text("Backed by Pure-Alien db.graph in alien-harness.").font(.caption).foregroundStyle(.secondary)
            Text("Symbols | Callers | Blast Radius | Audit").font(.system(.caption, design: .monospaced))
          } else if rightTab == "Goal" {
            Text("Goal: \(client.goal.goalId)").font(.caption.bold())
            ProgressView(value: client.goal.percent, total: 100)
            Text("Round \(client.goal.round)/\(client.goal.maxRounds) | Checks \(client.goal.checksPassed)/\(client.goal.checksRequired)")
              .font(.caption)
            Text("Status: \(client.goal.status)").font(.caption).foregroundStyle(.secondary)
          } else {
            Text("Code & Diff Viewer").font(.caption.bold())
            Text("Clean-room Pure-Alien leaf modules ready.").font(.caption).foregroundStyle(.secondary)
          }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(10)
      }
    }
  }

  private var bottomDrawer: some View {
    VStack(spacing: 0) {
      HStack {
        Picker("", selection: _bottomTab.projectedValue) {
          Text("Team").tag("Team")
          Text("Tools").tag("Tools")
          Text("Terminal").tag("Terminal")
        }
        .pickerStyle(.segmented)
        .frame(width: 240)
        Spacer()
        Toggle("Reasoning", isOn: _showReasoning.projectedValue).controlSize(.mini)
      }
      .padding(.horizontal, 10)
      .padding(.vertical, 6)
      Divider()
      ScrollView {
        LazyVStack(alignment: .leading, spacing: 4) {
          if bottomTab == "Team" {
            ForEach(client.lanes) { lane in
              HStack {
                Text(lane.role).font(.caption.bold())
                Text(lane.model).font(.system(.caption, design: .monospaced)).foregroundStyle(.secondary)
                Spacer()
                Text(lane.state).font(.caption2)
              }
            }
          } else if bottomTab == "Tools" {
            ForEach(Array(client.toolLog.enumerated()), id: \.offset) { _, entry in
              Text(entry).font(.system(.caption, design: .monospaced))
            }
          } else {
            ForEach(Array(client.terminalLines.enumerated()), id: \.offset) { _, line in
              Text(line).font(.system(.caption, design: .monospaced))
            }
          }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(8)
      }
    }
  }

  private var statusBar: some View {
    HStack(spacing: 16) {
      Text("mode=\(client.activeMode)")
      Text("agent=\(client.busy ? "busy" : "idle")")
      Text("model=\(client.provider)/\(client.modelId)")
      Spacer()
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

  private var commandPaletteSheet: some View {
    VStack(alignment: .leading, spacing: 10) {
      Text("Command Palette").font(.headline)
      TextField("Type a command...", text: _paletteQuery.projectedValue)
        .textFieldStyle(.roundedBorder)
      List(client.commands.filter {
        paletteQuery.isEmpty || $0.name.localizedCaseInsensitiveContains(paletteQuery) || $0.description.localizedCaseInsensitiveContains(paletteQuery)
      }) { cmd in
        Button {
          client.sendPrompt(cmd.name)
          showPalette = false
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
        Button("Close") { showPalette = false }
      }
    }
    .padding(16)
    .frame(width: 480, height: 360)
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
