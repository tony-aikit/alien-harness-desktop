import fs from 'node:fs';
import path from 'node:path';

const ROOT = process.cwd();
const OUT_DIR = path.join(ROOT, 'config');
const REGISTRY_PATH = path.join(OUT_DIR, 'models_registry.json');
const DEFAULT_CFG_PATH = path.join(OUT_DIR, 'default_config.json');
const UPSTREAM_URL = 'https://models.dev/api.json';

const CORE_PROVIDERS = [
  {
    id: 'deepseek',
    upstreamId: 'deepseek',
    name: 'DeepSeek',
    dialect: 'openai',
    defaultApiBase: 'https://api.deepseek.com',
    defaultEnvKey: 'DEEPSEEK_API_KEY',
    doc: 'https://api-docs.deepseek.com',
  },
  {
    id: 'anthropic',
    upstreamId: 'anthropic',
    name: 'Anthropic',
    dialect: 'anthropic',
    defaultApiBase: 'https://api.anthropic.com',
    defaultEnvKey: 'ANTHROPIC_API_KEY',
    doc: 'https://docs.anthropic.com',
  },
  {
    id: 'openai',
    upstreamId: 'openai',
    name: 'OpenAI',
    dialect: 'openai',
    defaultApiBase: 'https://api.openai.com/v1',
    defaultEnvKey: 'OPENAI_API_KEY',
    doc: 'https://platform.openai.com/docs',
  },
  {
    id: 'google',
    upstreamId: 'google',
    name: 'Google',
    dialect: 'google',
    defaultApiBase: 'https://generativelanguage.googleapis.com',
    defaultEnvKey: 'GEMINI_API_KEY',
    doc: 'https://ai.google.dev/gemini-api/docs',
  },
  {
    id: 'openrouter',
    upstreamId: 'openrouter',
    name: 'OpenRouter',
    dialect: 'openai',
    defaultApiBase: 'https://openrouter.ai/api/v1',
    defaultEnvKey: 'OPENROUTER_API_KEY',
    doc: 'https://openrouter.ai/docs',
  },
  {
    id: 'groq',
    upstreamId: 'groq',
    name: 'Groq',
    dialect: 'openai',
    defaultApiBase: 'https://api.groq.com/openai/v1',
    defaultEnvKey: 'GROQ_API_KEY',
    doc: 'https://console.groq.com/docs',
  },
  {
    id: 'mistral',
    upstreamId: 'mistral',
    name: 'Mistral',
    dialect: 'openai',
    defaultApiBase: 'https://api.mistral.ai/v1',
    defaultEnvKey: 'MISTRAL_API_KEY',
    doc: 'https://docs.mistral.ai',
  },
  {
    id: 'together',
    upstreamId: 'togetherai',
    name: 'Together AI',
    dialect: 'openai',
    defaultApiBase: 'https://api.together.xyz/v1',
    defaultEnvKey: 'TOGETHER_API_KEY',
    doc: 'https://docs.together.ai',
  },
  {
    id: 'xai',
    upstreamId: 'xai',
    name: 'xAI',
    dialect: 'openai',
    defaultApiBase: 'https://api.x.ai/v1',
    defaultEnvKey: 'XAI_API_KEY',
    doc: 'https://docs.x.ai',
  },
  {
    id: 'ollama',
    upstreamId: 'ollama-cloud',
    name: 'Ollama (Local / Cloud)',
    dialect: 'openai',
    defaultApiBase: 'http://127.0.0.1:11434/v1',
    defaultEnvKey: 'OLLAMA_API_KEY',
    doc: 'https://ollama.com/docs',
  },
  {
    id: 'meta',
    upstreamId: 'meta',
    name: 'Meta',
    dialect: 'openai',
    defaultApiBase: 'https://api.meta.ai/v1',
    defaultEnvKey: 'META_API_KEY',
    doc: 'https://api.meta.ai',
  },
  {
    id: 'alien-candle',
    upstreamId: null,
    name: 'Alien Candle (Local GPU/WASM)',
    dialect: 'openai',
    defaultApiBase: 'http://127.0.0.1:18461/v1',
    defaultEnvKey: 'ALIEN_CANDLE_API_KEY',
    doc: 'https://github.com/alienlang/alien',
    localModels: [
      {
        id: 'muse-ember-1.1',
        name: 'Muse Ember 1.1 (Alien-Candle Local Profile)',
        contextWindow: 1048576,
        maxOutput: 524288,
        inputCostPerM: 0,
        outputCostPerM: 0,
        cacheReadCostPerM: 0,
        reasoning: true,
        toolCall: true,
        vision: false,
      },
      {
        id: 'qwen3-4b',
        name: 'Qwen3-4B (Alien-Candle CUDA)',
        contextWindow: 32768,
        maxOutput: 8192,
        inputCostPerM: 0,
        outputCostPerM: 0,
        cacheReadCostPerM: 0,
        reasoning: true,
        toolCall: true,
        vision: false,
      },
      {
        id: 'qwen3-8b',
        name: 'Qwen3-8B (Alien-Candle CUDA)',
        contextWindow: 32768,
        maxOutput: 8192,
        inputCostPerM: 0,
        outputCostPerM: 0,
        cacheReadCostPerM: 0,
        reasoning: true,
        toolCall: true,
        vision: false,
      },
    ],
  },
];

function normalizeModel(m) {
  const inputMods = Array.isArray(m?.modalities?.input) ? m.modalities.input : ['text'];
  return {
    id: String(m.id || ''),
    name: String(m.name || m.id || ''),
    contextWindow: Number(m?.limit?.context || 128000),
    maxOutput: Number(m?.limit?.output || 8192),
    inputCostPerM: Number(m?.cost?.input ?? 0),
    outputCostPerM: Number(m?.cost?.output ?? 0),
    cacheReadCostPerM: Number(m?.cost?.cache_read ?? 0),
    reasoning: Boolean(m.reasoning),
    toolCall: Boolean(m.tool_call),
    vision: inputMods.includes('image'),
  };
}

function chooseEnvKey(spec, upstream) {
  const envList = Array.isArray(upstream?.env) ? upstream.env : [];
  if (envList.includes(spec.defaultEnvKey)) return spec.defaultEnvKey;
  return envList[0] || spec.defaultEnvKey;
}

async function fetchUpstream() {
  const resp = await fetch(UPSTREAM_URL, {
    headers: { Accept: 'application/json' },
    signal: AbortSignal.timeout(15000),
  });
  if (!resp.ok) {
    throw new Error(`HTTP ${resp.status} fetching ${UPSTREAM_URL}`);
  }
  return await resp.json();
}

const offline = process.argv.includes('--offline');
fs.mkdirSync(OUT_DIR, { recursive: true });

if (offline && fs.existsSync(REGISTRY_PATH)) {
  const existing = JSON.parse(fs.readFileSync(REGISTRY_PATH, 'utf8'));
  console.log(`[PASS] sync-models (offline): ${existing.providers?.length || 0} providers`);
  process.exit(0);
}

const upstream = await fetchUpstream();
const totalUpstreamProviders = Object.keys(upstream).length;

const providers = CORE_PROVIDERS.map((spec) => {
  if (Array.isArray(spec.localModels)) {
    return {
      id: spec.id,
      name: spec.name,
      dialect: spec.dialect,
      apiBase: spec.defaultApiBase,
      envKey: spec.defaultEnvKey,
      doc: spec.doc,
      models: spec.localModels,
    };
  }
  const raw = upstream[spec.upstreamId] || upstream[spec.id] || {};
  const rawModels = raw.models && typeof raw.models === 'object' ? Object.values(raw.models) : [];
  const activeModels = rawModels
    .filter((m) => m && m.id && m.status !== 'deprecated')
    .map(normalizeModel)
    .sort((a, b) => {
      if (spec.id === 'deepseek') {
        if (a.id === 'deepseek-flash') return -1;
        if (b.id === 'deepseek-flash') return 1;
      }
      return a.id.localeCompare(b.id);
    });

  // Cap huge aggregator lists (e.g. OpenRouter 384 models) to keep snapshot compact; live sync fetches all.
  const models = spec.id === 'openrouter' ? activeModels.slice(0, 60) : activeModels;

  const apiBase =
    spec.id === 'ollama'
      ? spec.defaultApiBase
      : typeof raw.api === 'string' && raw.api.length > 0
        ? raw.api
        : spec.defaultApiBase;

  return {
    id: spec.id,
    name: spec.name,
    dialect: spec.dialect,
    apiBase,
    envKey: chooseEnvKey(spec, raw),
    doc: typeof raw.doc === 'string' && raw.doc.length > 0 ? raw.doc : spec.doc,
    models,
  };
});

const registry = {
  schemaVersion: 1,
  source: UPSTREAM_URL,
  syncedAt: new Date().toISOString(),
  totalUpstreamProviders,
  defaultProvider: 'deepseek',
  defaultModel: 'deepseek-flash',
  providers,
};

const defaultConfig = {
  registrySource: UPSTREAM_URL,
  provider: 'deepseek',
  model: 'deepseek-flash',
  apiBase: 'https://api.deepseek.com',
  apiDialect: 'openai',
  apiKeyEnv: 'DEEPSEEK_API_KEY',
  thinkingLevel: 'high',
};

fs.writeFileSync(REGISTRY_PATH, JSON.stringify(registry, null, 2) + '\n');
fs.writeFileSync(DEFAULT_CFG_PATH, JSON.stringify(defaultConfig, null, 2) + '\n');

const ds = providers.find((p) => p.id === 'deepseek');
const totalModels = providers.reduce((sum, p) => sum + p.models.length, 0);
console.log(
  `[PASS] sync-models: upstream=${totalUpstreamProviders} curated=${providers.length} models=${totalModels} deepseek_models=${ds?.models.map((m) => m.id).join(',')}`
);
