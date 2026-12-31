import Foundation
import Observation

public struct CatalogModel: Codable, Identifiable, Sendable, Hashable {
  public let id: String
  public let name: String
  public let contextWindow: Int
  public let maxOutput: Int
  public let inputCostPerM: Double
  public let outputCostPerM: Double
  public let cacheReadCostPerM: Double
  public let reasoning: Bool
  public let toolCall: Bool
  public let vision: Bool

  public init(
    id: String,
    name: String,
    contextWindow: Int = 128000,
    maxOutput: Int = 8192,
    inputCostPerM: Double = 0,
    outputCostPerM: Double = 0,
    cacheReadCostPerM: Double = 0,
    reasoning: Bool = false,
    toolCall: Bool = true,
    vision: Bool = false
  ) {
    self.id = id
    self.name = name
    self.contextWindow = contextWindow
    self.maxOutput = maxOutput
    self.inputCostPerM = inputCostPerM
    self.outputCostPerM = outputCostPerM
    self.cacheReadCostPerM = cacheReadCostPerM
    self.reasoning = reasoning
    self.toolCall = toolCall
    self.vision = vision
  }

  public var contextBadge: String {
    if contextWindow >= 1_000_000 {
      return "\(contextWindow / 1_000_000)M ctx"
    }
    return "\(contextWindow / 1024)K ctx"
  }

  public var priceBadge: String {
    if inputCostPerM == 0 && outputCostPerM == 0 {
      return "free/local"
    }
    return String(format: "$%.2f/$%.2f /M", inputCostPerM, outputCostPerM)
  }
}

public struct CatalogProvider: Codable, Identifiable, Sendable, Hashable {
  public let id: String
  public let name: String
  public let dialect: String
  public let apiBase: String
  public let envKey: String
  public let doc: String
  public let models: [CatalogModel]
}

public struct ModelsRegistryFile: Codable, Sendable {
  public let schemaVersion: Int
  public let source: String
  public let syncedAt: String?
  public let totalUpstreamProviders: Int
  public let defaultProvider: String
  public let defaultModel: String
  public let providers: [CatalogProvider]
}

public struct ADEProviderConfig: Codable, Sendable {
  public var provider: String
  public var model: String
  public var apiBase: String
  public var apiDialect: String
  public var apiKeyEnv: String
  public var thinkingLevel: String
  public var customApiBases: [String: String]

  public static let defaultConfig = ADEProviderConfig(
    provider: "deepseek",
    model: "deepseek-flash",
    apiBase: "https://api.deepseek.com",
    apiDialect: "openai",
    apiKeyEnv: "DEEPSEEK_API_KEY",
    thinkingLevel: "high",
    customApiBases: [:]
  )
}

@MainActor
@Observable
public final class ModelCatalogStore {
  public static let upstreamUrl = URL(string: "https://models.dev/api.json")!

  public var providers: [CatalogProvider] = []
  public var config: ADEProviderConfig = .defaultConfig
  public var syncStatus: String = "Built-in models.dev snapshot"
  public var isSyncing: Bool = false
  public var totalUpstreamProviders: Int = 0
  public var apiKeyOverrides: [String: String] = [:]
  private var shellEnvCache: [String: String] = [:]
  public var onConfigChanged: (() -> Void)?

  public var selectedProviderId: String = "deepseek"
  public var selectedModelId: String = "deepseek-flash"

  private let configFileUrl: URL
  private let secretsFileUrl: URL

  public init(workspacePath: String) {
    let dir = FileManager.default.homeDirectoryForCurrentUser
      .appendingPathComponent(".config", isDirectory: true)
      .appendingPathComponent("alien-harness-desktop", isDirectory: true)
    self.configFileUrl = dir.appendingPathComponent("config.json")
    self.secretsFileUrl = dir.appendingPathComponent("secrets.json")

    self.providers = Self.loadBundledOrFallback(workspacePath: workspacePath) { total in
      self.totalUpstreamProviders = total
    }
    if let saved = Self.loadConfig(from: configFileUrl) {
      self.config = saved
    } else {
      self.config = .defaultConfig
    }
    if let savedSecrets = Self.loadSecrets(from: secretsFileUrl) {
      self.apiKeyOverrides = savedSecrets
    }
    self.shellEnvCache = Self.loadShellProfileKeys(knownVars: Self.knownEnvVars(for: self.providers))
    self.selectedProviderId = self.config.provider
    self.selectedModelId = self.config.model
  }

  public func provider(for id: String) -> CatalogProvider? {
    providers.first { $0.id == id }
  }

  public var currentProvider: CatalogProvider? {
    provider(for: config.provider) ?? providers.first
  }

  public func resolveApiKey(envVar: String) -> String {
    guard !envVar.isEmpty else { return "" }
    if let ov = apiKeyOverrides[envVar]?.trimmingCharacters(in: .whitespacesAndNewlines), !ov.isEmpty {
      return ov
    }
    if let val = ProcessInfo.processInfo.environment[envVar]?.trimmingCharacters(in: .whitespacesAndNewlines), !val.isEmpty {
      return val
    }
    if envVar == "GEMINI_API_KEY",
       let g = ProcessInfo.processInfo.environment["GOOGLE_API_KEY"]?.trimmingCharacters(in: .whitespacesAndNewlines),
       !g.isEmpty {
      return g
    }
    if let sh = shellEnvCache[envVar]?.trimmingCharacters(in: .whitespacesAndNewlines), !sh.isEmpty {
      return sh
    }
    if envVar == "GEMINI_API_KEY",
       let gsh = shellEnvCache["GOOGLE_API_KEY"]?.trimmingCharacters(in: .whitespacesAndNewlines),
       !gsh.isEmpty {
      return gsh
    }
    return ""
  }

  public func resolveApiKey(for providerId: String) -> String {
    let envVar = provider(for: providerId)?.envKey ?? config.apiKeyEnv
    return resolveApiKey(envVar: envVar)
  }

  public func isEnvKeyConfigured(_ envVar: String) -> Bool {
    !resolveApiKey(envVar: envVar).isEmpty
  }

  public func hasSavedOverride(for envVar: String) -> Bool {
    guard let ov = apiKeyOverrides[envVar] else { return false }
    return !ov.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
  }

  public func clearSavedApiKey(envVar: String) {
    apiKeyOverrides.removeValue(forKey: envVar)
    saveSecrets()
    onConfigChanged?()
  }

  public func saveSecrets() {
    let dir = secretsFileUrl.deletingLastPathComponent()
    let fm = FileManager.default
    do {
      try fm.createDirectory(at: dir, withIntermediateDirectories: true)
      try? fm.setAttributes([.posixPermissions: 0o700], ofItemAtPath: dir.path)
      let enc = JSONEncoder()
      enc.outputFormatting = [.prettyPrinted, .sortedKeys]
      let data = try enc.encode(apiKeyOverrides)
      try data.write(to: secretsFileUrl, options: .atomic)
      try? fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: secretsFileUrl.path)
    } catch {
      syncStatus = "Secrets save failed: \(error.localizedDescription)"
    }
  }

  public func effectiveApiBase(for providerId: String) -> String {
    if let custom = config.customApiBases[providerId], !custom.trimmingCharacters(in: .whitespaces).isEmpty {
      return custom.trimmingCharacters(in: .whitespaces)
    }
    return provider(for: providerId)?.apiBase ?? ""
  }

  public func saveConfig() {
    let dir = configFileUrl.deletingLastPathComponent()
    let fm = FileManager.default
    do {
      try fm.createDirectory(at: dir, withIntermediateDirectories: true)
      let enc = JSONEncoder()
      enc.outputFormatting = [.prettyPrinted, .sortedKeys]
      let data = try enc.encode(config)
      try data.write(to: configFileUrl, options: .atomic)
      try? fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: configFileUrl.path)
    } catch {
      syncStatus = "Config save failed: \(error.localizedDescription)"
    }
  }

  public func applySelection(
    providerId: String,
    modelId: String,
    customBase: String,
    dialect: String,
    apiKeyOverride: String
  ) {
    let prov = provider(for: providerId)
    let envKey = prov?.envKey ?? "OPENAI_API_KEY"
    let baseTrim = customBase.trimmingCharacters(in: .whitespacesAndNewlines)

    config.provider = providerId
    config.model = modelId
    config.apiDialect = dialect
    config.apiKeyEnv = envKey
    if baseTrim.isEmpty {
      config.customApiBases.removeValue(forKey: providerId)
      config.apiBase = prov?.apiBase ?? ""
    } else {
      config.customApiBases[providerId] = baseTrim
      config.apiBase = baseTrim
    }
    let trimmedKey = apiKeyOverride.trimmingCharacters(in: .whitespacesAndNewlines)
    if !trimmedKey.isEmpty {
      apiKeyOverrides[envKey] = trimmedKey
      saveSecrets()
    }
    selectedProviderId = providerId
    selectedModelId = modelId
    saveConfig()
    onConfigChanged?()
  }

  public func syncFromModelsDev() async {
    guard !isSyncing else { return }
    isSyncing = true
    syncStatus = "Fetching models.dev/api.json..."
    defer { isSyncing = false }

    do {
      var req = URLRequest(url: Self.upstreamUrl, timeoutInterval: 15)
      req.setValue("application/json", forHTTPHeaderField: "Accept")
      let (data, resp) = try await URLSession.shared.data(for: req)
      guard let http = resp as? HTTPURLResponse, http.statusCode == 200 else {
        syncStatus = "models.dev HTTP error"
        return
      }
      let parsed = try Self.parseModelsDev(data: data)
      self.providers = parsed.providers
      self.totalUpstreamProviders = parsed.totalCount
      self.syncStatus = "Synced \(parsed.providers.count) providers (\(parsed.totalCount) upstream) from models.dev"
    } catch {
      syncStatus = "Sync failed: \(error.localizedDescription)"
    }
  }

  private static func loadConfig(from url: URL) -> ADEProviderConfig? {
    guard let data = try? Data(contentsOf: url) else { return nil }
    return try? JSONDecoder().decode(ADEProviderConfig.self, from: data)
  }

  private static func loadSecrets(from url: URL) -> [String: String]? {
    guard let data = try? Data(contentsOf: url),
          let decoded = try? JSONDecoder().decode([String: String].self, from: data) else {
      return nil
    }
    return decoded.filter { !$0.value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
  }

  private static func knownEnvVars(for providers: [CatalogProvider]) -> Set<String> {
    var vars = Set(providers.map(\.envKey))
    vars.insert("GOOGLE_API_KEY")
    vars.insert("DEEPSEEK_API_KEY")
    vars.insert("OPENAI_API_KEY")
    vars.insert("ANTHROPIC_API_KEY")
    vars.insert("GEMINI_API_KEY")
    vars.insert("META_API_KEY")
    vars.insert("ALIEN_CANDLE_API_KEY")
    return vars.filter { !$0.isEmpty }
  }

  // Read-only plain-text scan of shell rc / .env files for known provider API key variable names.
  // Never executes shell code and never logs values.
  private static func loadShellProfileKeys(knownVars: Set<String>) -> [String: String] {
    let home = FileManager.default.homeDirectoryForCurrentUser
    let candidates = [
      home.appendingPathComponent(".zshrc"),
      home.appendingPathComponent(".zprofile"),
      home.appendingPathComponent(".bashrc"),
      home.appendingPathComponent(".env"),
    ]
    var found: [String: String] = [:]
    for url in candidates {
      guard let content = try? String(contentsOf: url, encoding: .utf8) else { continue }
      for rawLine in content.split(whereSeparator: \.isNewline) {
        var line = rawLine.trimmingCharacters(in: .whitespaces)
        if line.isEmpty || line.hasPrefix("#") { continue }
        if line.hasPrefix("export ") {
          line = line.dropFirst("export ".count).trimmingCharacters(in: .whitespaces)
        }
        guard let eq = line.firstIndex(of: "=") else { continue }
        let key = line[..<eq].trimmingCharacters(in: .whitespaces)
        guard knownVars.contains(key), found[key] == nil else { continue }
        var val = line[line.index(after: eq)...].trimmingCharacters(in: .whitespaces)
        if let hash = val.firstIndex(of: "#"), !val.hasPrefix("\""), !val.hasPrefix("'") {
          val = val[..<hash].trimmingCharacters(in: .whitespaces)
        }
        if (val.hasPrefix("\"") && val.hasSuffix("\"")) || (val.hasPrefix("'") && val.hasSuffix("'")) {
          if val.count >= 2 {
            val = String(val.dropFirst().dropLast())
          }
        }
        // Skip shell substitutions/variable expansions like $FOO or $(...)
        if val.isEmpty || val.contains("$") || val.contains("`") { continue }
        found[key] = val
      }
    }
    return found
  }

  private static func loadBundledOrFallback(
    workspacePath: String,
    onTotal: (Int) -> Void
  ) -> [CatalogProvider] {
    let candidates = [
      URL(fileURLWithPath: workspacePath).appendingPathComponent("config/models_registry.json"),
      URL(fileURLWithPath: FileManager.default.currentDirectoryPath).appendingPathComponent("config/models_registry.json"),
    ]
    for url in candidates {
      if let data = try? Data(contentsOf: url),
         let file = try? JSONDecoder().decode(ModelsRegistryFile.self, from: data),
         !file.providers.isEmpty {
        onTotal(file.totalUpstreamProviders)
        return file.providers
      }
    }
    onTotal(10)
    return Self.builtinDefaults
  }

  private static func defaultMeta(for id: String) -> (dialect: String, base: String, env: String) {
    switch id {
    case "deepseek": return ("openai", "https://api.deepseek.com", "DEEPSEEK_API_KEY")
    case "anthropic": return ("anthropic", "https://api.anthropic.com", "ANTHROPIC_API_KEY")
    case "openai": return ("openai", "https://api.openai.com/v1", "OPENAI_API_KEY")
    case "google": return ("google", "https://generativelanguage.googleapis.com", "GEMINI_API_KEY")
    case "openrouter": return ("openai", "https://openrouter.ai/api/v1", "OPENROUTER_API_KEY")
    case "groq": return ("openai", "https://api.groq.com/openai/v1", "GROQ_API_KEY")
    case "mistral": return ("openai", "https://api.mistral.ai/v1", "MISTRAL_API_KEY")
    case "together", "togetherai": return ("openai", "https://api.together.xyz/v1", "TOGETHER_API_KEY")
    case "xai": return ("openai", "https://api.x.ai/v1", "XAI_API_KEY")
    case "ollama", "ollama-cloud": return ("openai", "http://127.0.0.1:11434/v1", "OLLAMA_API_KEY")
    case "meta": return ("openai", "https://api.meta.ai/v1", "META_API_KEY")
    case "alien-candle": return ("openai", "http://127.0.0.1:18461/v1", "ALIEN_CANDLE_API_KEY")
    default: return ("openai", "", "\(id.uppercased().replacingOccurrences(of: "-", with: "_"))_API_KEY")
    }
  }

  private static func parseModelsDev(data: Data) throws -> (providers: [CatalogProvider], totalCount: Int) {
    guard let root = try JSONSerialization.jsonObject(with: data) as? [String: [String: Any]] else {
      throw NSError(domain: "ModelCatalog", code: 1, userInfo: [NSLocalizedDescriptionKey: "Invalid JSON root"])
    }
    let preferredOrder = ["deepseek", "anthropic", "openai", "google", "openrouter", "groq", "mistral", "togetherai", "xai", "ollama-cloud", "meta"]
    var result: [CatalogProvider] = []

    for upId in preferredOrder {
      guard let raw = root[upId] else { continue }
      let localId = upId == "togetherai" ? "together" : (upId == "ollama-cloud" ? "ollama" : upId)
      let meta = defaultMeta(for: localId)
      let name = localId == "ollama" ? "Ollama (Local / Cloud)" : ((raw["name"] as? String) ?? localId)
      let apiRaw = raw["api"] as? String
      let apiBase = (localId == "ollama") ? meta.base : ((apiRaw?.isEmpty == false) ? apiRaw! : meta.base)
      let envArr = (raw["env"] as? [String]) ?? []
      let envKey = envArr.contains(meta.env) ? meta.env : (envArr.first ?? meta.env)
      let doc = (raw["doc"] as? String) ?? ""

      var models: [CatalogModel] = []
      if let rawModels = raw["models"] as? [String: [String: Any]] {
        for (_, m) in rawModels {
          if (m["status"] as? String) == "deprecated" { continue }
          guard let mid = m["id"] as? String, !mid.isEmpty else { continue }
          let limit = m["limit"] as? [String: Any]
          let cost = m["cost"] as? [String: Any]
          let mods = m["modalities"] as? [String: Any]
          let inputs = (mods?["input"] as? [String]) ?? ["text"]
          models.append(CatalogModel(
            id: mid,
            name: (m["name"] as? String) ?? mid,
            contextWindow: (limit?["context"] as? Int) ?? 128000,
            maxOutput: (limit?["output"] as? Int) ?? 8192,
            inputCostPerM: (cost?["input"] as? Double) ?? 0,
            outputCostPerM: (cost?["output"] as? Double) ?? 0,
            cacheReadCostPerM: (cost?["cache_read"] as? Double) ?? 0,
            reasoning: (m["reasoning"] as? Bool) ?? false,
            toolCall: (m["tool_call"] as? Bool) ?? false,
            vision: inputs.contains("image")
          ))
        }
      }
      models.sort { a, b in
        if localId == "deepseek" {
          if a.id == "deepseek-flash" { return true }
          if b.id == "deepseek-flash" { return false }
        }
        return a.id < b.id
      }
      result.append(CatalogProvider(
        id: localId,
        name: name,
        dialect: meta.dialect,
        apiBase: apiBase,
        envKey: envKey,
        doc: doc,
        models: localId == "openrouter" ? Array(models.prefix(60)) : models
      ))
    }

    result.append(Self.alienCandleProvider)
    return (result, root.count)
  }

  public static let alienCandleProvider = CatalogProvider(
    id: "alien-candle",
    name: "Alien Candle (Local GPU/WASM)",
    dialect: "openai",
    apiBase: "http://127.0.0.1:18461/v1",
    envKey: "ALIEN_CANDLE_API_KEY",
    doc: "https://github.com/alienlang/alien",
    models: [
      CatalogModel(
        id: "muse-ember-1.1",
        name: "Muse Ember 1.1 (Alien-Candle Local Profile)",
        contextWindow: 1_048_576,
        maxOutput: 524_288,
        reasoning: true,
        toolCall: true,
        vision: false
      ),
      CatalogModel(
        id: "qwen3-4b",
        name: "Qwen3-4B (Alien-Candle CUDA)",
        contextWindow: 32_768,
        maxOutput: 8_192,
        reasoning: true,
        toolCall: true,
        vision: false
      ),
    ]
  )

  public static let builtinDefaults: [CatalogProvider] = [
    CatalogProvider(
      id: "deepseek",
      name: "DeepSeek",
      dialect: "openai",
      apiBase: "https://api.deepseek.com",
      envKey: "DEEPSEEK_API_KEY",
      doc: "https://api-docs.deepseek.com",
      models: [
        CatalogModel(
          id: "deepseek-flash",
          name: "DeepSeek V4.1 Flash",
          contextWindow: 1_048_576,
          maxOutput: 393_216,
          inputCostPerM: 0.15,
          outputCostPerM: 0.60,
          cacheReadCostPerM: 0.003,
          reasoning: true,
          toolCall: true,
          vision: true
        ),
        CatalogModel(
          id: "deepseek-v4-pro",
          name: "DeepSeek V4 Pro",
          contextWindow: 1_048_576,
          maxOutput: 393_216,
          inputCostPerM: 0.66,
          outputCostPerM: 1.98,
          cacheReadCostPerM: 0.022,
          reasoning: true,
          toolCall: true,
          vision: false
        ),
      ]
    ),
    CatalogProvider(
      id: "anthropic",
      name: "Anthropic",
      dialect: "anthropic",
      apiBase: "https://api.anthropic.com",
      envKey: "ANTHROPIC_API_KEY",
      doc: "https://docs.anthropic.com",
      models: [
        CatalogModel(id: "claude-sonnet-5", name: "Claude Sonnet 5", contextWindow: 200_000, maxOutput: 64_000, inputCostPerM: 3.0, outputCostPerM: 15.0, reasoning: true, toolCall: true, vision: true),
      ]
    ),
    CatalogProvider(
      id: "openai",
      name: "OpenAI",
      dialect: "openai",
      apiBase: "https://api.openai.com/v1",
      envKey: "OPENAI_API_KEY",
      doc: "https://platform.openai.com/docs",
      models: [
        CatalogModel(id: "gpt-5.4", name: "GPT-5.4", contextWindow: 400_000, maxOutput: 128_000, inputCostPerM: 2.5, outputCostPerM: 10.0, reasoning: true, toolCall: true, vision: true),
      ]
    ),
    CatalogProvider(
      id: "google",
      name: "Google",
      dialect: "google",
      apiBase: "https://generativelanguage.googleapis.com",
      envKey: "GEMINI_API_KEY",
      doc: "https://ai.google.dev/gemini-api/docs",
      models: [
        CatalogModel(id: "gemini-3.8-flash", name: "Gemini 3.8 Flash", contextWindow: 1_048_576, maxOutput: 65_536, inputCostPerM: 0.3, outputCostPerM: 2.5, reasoning: true, toolCall: true, vision: true),
      ]
    ),
    CatalogProvider(
      id: "ollama",
      name: "Ollama (Local / Cloud)",
      dialect: "openai",
      apiBase: "http://127.0.0.1:11434/v1",
      envKey: "OLLAMA_API_KEY",
      doc: "https://ollama.com/docs",
      models: [
        CatalogModel(id: "gpt-oss:120b", name: "GPT-OSS 120B", contextWindow: 128_000, maxOutput: 32_768, reasoning: true, toolCall: true, vision: false),
      ]
    ),
    alienCandleProvider,
  ]
}
