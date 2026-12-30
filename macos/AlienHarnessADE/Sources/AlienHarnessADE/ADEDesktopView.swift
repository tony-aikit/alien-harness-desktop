import SwiftUI
import Observation
import AlienHarnessADECore

@MainActor
@Observable
public final class ADEViewModel {
  public var showSidebar = true
  public var showBottomDrawer = true
  public var showPalette = false
  public var showModelsSheet = false
  public var showTouchCanvas = false
  public var sidebarTab = "Files"
  public var rightTab = "CodeGraph"
  public var bottomTab = "Team"
  public var draftPrompt = ""
  public var paletteQuery = ""
  public var providerSearch = ""
  public var modelSearch = ""
  public var draftApiBase = ""
  public var draftDialect = "openai"
  public var draftApiKey = ""
  public var showReasoning = true
  public var touchStore = AlienHarnessADETouchStore()

  public init() {}
}

public struct ADEDesktopView: View {
  @Bindable var client: HarnessRpcClient
  @Bindable var vm: ADEViewModel
  @Bindable var catalog: ModelCatalogStore

  public init(client: HarnessRpcClient, vm: ADEViewModel, catalog: ModelCatalogStore) {
    self.client = client
    self.vm = vm
    self.catalog = catalog
  }

  public var body: some View {
    VStack(spacing: 0) {
      toolbarBar
      Divider()
      HSplitView {
        if vm.showSidebar {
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
          if vm.showBottomDrawer {
            bottomDrawer
              .frame(minHeight: 140, idealHeight: 185, maxHeight: 320)
          }
        }
      }
      Divider()
      statusBar
    }
    .sheet(isPresented: $vm.showPalette) { commandPaletteSheet }
    .sheet(isPresented: $vm.showModelsSheet) { modelsSettingsSheet }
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
      Button("") { vm.showPalette.toggle() }.keyboardShortcut("k", modifiers: .command)
      Button("") { vm.showSidebar.toggle() }.keyboardShortcut("b", modifiers: .command)
      Button("") { vm.showBottomDrawer.toggle() }.keyboardShortcut("j", modifiers: .command)
      Button("") { vm.rightTab = "CodeGraph" }.keyboardShortcut("g", modifiers: [.command, .shift])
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
      Button {
        let pid = catalog.config.provider
        catalog.selectedProviderId = pid
        catalog.selectedModelId = catalog.config.model
        vm.draftApiBase = catalog.effectiveApiBase(for: pid)
        vm.draftDialect = catalog.config.apiDialect
        vm.draftApiKey = ""
        vm.showModelsSheet = true
      } label: {
        Label("\(catalog.currentProvider?.name ?? catalog.config.provider) / \(catalog.config.model)", systemImage: "slider.horizontal.3")
          .lineLimit(1)
      }
      .buttonStyle(.bordered)
      Toggle("AlienTouch View", isOn: $vm.showTouchCanvas)
        .toggleStyle(.switch)
        .controlSize(.small)
      Button { vm.showPalette = true } label: {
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
      Picker("", selection: $vm.sidebarTab) {
        Text("Files").tag("Files")
        Text("Sessions").tag("Sessions")
        Text("Plugins").tag("Plugins")
      }
      .pickerStyle(.segmented)
      .padding(8)
      Divider()
      ScrollView {
        LazyVStack(alignment: .leading, spacing: 6) {
          if vm.sidebarTab == "Files" {
            ForEach(client.workspaceFiles, id: \.self) { file in
              Label(file, systemImage: "doc.text")
                .font(.system(.caption, design: .monospaced))
                .lineLimit(1)
            }
          } else if vm.sidebarTab == "Sessions" {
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
      if vm.showTouchCanvas {
        VStack(spacing: 0) {
          HStack {
            Text("Single-Source AlienTouch View (AM_PROFILE_UI_V1)")
              .font(.caption.bold())
              .foregroundStyle(.secondary)
            Spacer()
          }
          .padding(8)
          Divider()
          AlienHarnessADETouchRootView(store: vm.touchStore)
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
                  if !msg.reasoning.isEmpty && vm.showReasoning {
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
            TextField("Message agent, /command, or @file...", text: $vm.draftPrompt)
              .textFieldStyle(.roundedBorder)
              .onSubmit {
                client.sendPrompt(vm.draftPrompt)
                vm.draftPrompt = ""
              }
            Button("Send") {
              client.sendPrompt(vm.draftPrompt)
              vm.draftPrompt = ""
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
      Picker("", selection: $vm.rightTab) {
        Text("Diff").tag("Diff")
        Text("CodeGraph").tag("CodeGraph")
        Text("Goal").tag("Goal")
      }
      .pickerStyle(.segmented)
      .padding(8)
      Divider()
      ScrollView {
        VStack(alignment: .leading, spacing: 8) {
          if vm.rightTab == "CodeGraph" {
            Text("CodeGraph Explorer (/graph)").font(.caption.bold())
            Text("Backed by Pure-Alien db.graph in alien-harness.").font(.caption).foregroundStyle(.secondary)
            Text("Symbols | Callers | Blast Radius | Audit").font(.system(.caption, design: .monospaced))
          } else if vm.rightTab == "Goal" {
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
        Picker("", selection: $vm.bottomTab) {
          Text("Team").tag("Team")
          Text("Tools").tag("Tools")
          Text("Terminal").tag("Terminal")
        }
        .pickerStyle(.segmented)
        .frame(width: 240)
        Spacer()
        Toggle("Reasoning", isOn: $vm.showReasoning).controlSize(.mini)
      }
      .padding(.horizontal, 10)
      .padding(.vertical, 6)
      Divider()
      ScrollView {
        LazyVStack(alignment: .leading, spacing: 4) {
          if vm.bottomTab == "Team" {
            ForEach(client.lanes) { lane in
              HStack {
                Text(lane.role).font(.caption.bold())
                Text(lane.model).font(.system(.caption, design: .monospaced)).foregroundStyle(.secondary)
                Spacer()
                Text(lane.state).font(.caption2)
              }
            }
          } else if vm.bottomTab == "Tools" {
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
      TextField("Type a command...", text: $vm.paletteQuery)
        .textFieldStyle(.roundedBorder)
      List(client.commands.filter {
        vm.paletteQuery.isEmpty || $0.name.localizedCaseInsensitiveContains(vm.paletteQuery) || $0.description.localizedCaseInsensitiveContains(vm.paletteQuery)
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
              Text("API Key Override (\(envKey), session-only; leave blank to use env)").font(.caption).foregroundStyle(.secondary)
              SecureField("Optional API key override...", text: $vm.draftApiKey)
                .textFieldStyle(.roundedBorder)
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
          client.switchModel(
            provider: catalog.config.provider,
            model: catalog.config.model,
            apiBase: catalog.config.apiBase,
            apiDialect: catalog.config.apiDialect,
            apiKeyEnv: catalog.config.apiKeyEnv,
            apiKeyOverride: keyOv.isEmpty ? nil : keyOv
          )
          vm.draftApiKey = ""
          vm.showModelsSheet = false
        }
        .buttonStyle(.borderedProminent)
      }
      .padding(12)
    }
    .frame(width: 780, height: 540)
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
