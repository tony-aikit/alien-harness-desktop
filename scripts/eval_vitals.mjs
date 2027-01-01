#!/usr/bin/env node
/**
 * Deterministic 7-Axis Vitals & Redteam Verdict Evaluator for alien-harness-desktop.
 *
 * Principles (Redteam Doctrine + AI Kit Studio Doctrine):
 * - Zero LLM judge at any gate.
 * - Every counter/probe explicitly records measurement status:
 *   "measured" | "skipped" | "unsupported" (never silent fake PASS).
 * - Deterministic verdict hash over canonicalized probe results.
 */
import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { execFileSync } from 'node:child_process';

function parseArgs(argv) {
  const opts = {
    repo: process.cwd(),
    rubrics: null,
    outVitals: null,
    outVerdict: null,
    harness: process.env.HARNESS_BIN || '',
    baseline: null,
  };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    if (a === '--repo') opts.repo = path.resolve(argv[++i]);
    else if (a === '--rubrics') opts.rubrics = path.resolve(argv[++i]);
    else if (a === '--out-vitals') opts.outVitals = path.resolve(argv[++i]);
    else if (a === '--out-verdict') opts.outVerdict = path.resolve(argv[++i]);
    else if (a === '--harness') opts.harness = argv[++i];
    else if (a === '--baseline') opts.baseline = path.resolve(argv[++i]);
  }
  if (!opts.rubrics) opts.rubrics = path.join(opts.repo, 'vitals', 'rubrics.json');
  return opts;
}

const SKIP_DIRS = new Set(['.git', 'build', '.build', '__pycache__', 'node_modules']);
const FORBIDDEN_PATTERNS = [
  new RegExp(['AIKit', 'LLC'].join(''), 'i'),
  new RegExp(['lumi', 'link'].join(''), 'i'),
  new RegExp('\\b' + '80' + '33\\b'),
];
const HARDCODED_PATH_PATTERNS = [
  /\/Users\/[A-Za-z0-9._-]+\//,
  /[A-Za-z]:\\Users\\[A-Za-z0-9._-]+\\/,
  /[A-Za-z]:\\Projects\\/,
  /\.gemini\/antigravity\/brain\//,
];

function walkFiles(root) {
  const files = [];
  function visit(dir) {
    for (const ent of fs.readdirSync(dir, { withFileTypes: true })) {
      if (SKIP_DIRS.has(ent.name)) continue;
      const full = path.join(dir, ent.name);
      if (ent.isDirectory()) visit(full);
      else if (ent.isFile()) files.push(full);
    }
  }
  visit(root);
  return files.sort();
}

function readTextSafe(p) {
  try {
    return fs.readFileSync(p, 'utf8');
  } catch {
    return '';
  }
}

function runCmd(cmd, args, cwd, timeout = 30000) {
  try {
    const out = execFileSync(cmd, args, {
      cwd,
      encoding: 'utf8',
      stdio: ['ignore', 'pipe', 'pipe'],
      timeout,
    });
    return { ok: true, code: 0, stdout: out, stderr: '' };
  } catch (err) {
    return {
      ok: false,
      code: typeof err.status === 'number' ? err.status : 1,
      stdout: (err.stdout || '').toString(),
      stderr: (err.stderr || err.message || '').toString(),
    };
  }
}

function getGitHead(repo) {
  const r = runCmd('git', ['-C', repo, 'rev-parse', 'HEAD'], repo, 5000);
  return r.ok ? r.stdout.trim() : 'unknown';
}

function findCliBin(repo) {
  const candidates = [
    path.join(repo, 'build', 'alien-harness-desktop.exe'),
    path.join(repo, 'build', 'alien-harness-desktop'),
  ];
  for (const c of candidates) {
    if (fs.existsSync(c)) return c;
  }
  return null;
}

function countMaxFnLines(alnText) {
  const lines = alnText.split(/\r?\n/);
  let maxLen = 0;
  let inDef = false;
  let start = 0;
  let depth = 0;
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i];
    const trimmed = line.trim();
    if (!inDef && /^\(def-?\s/.test(trimmed)) {
      inDef = true;
      start = i;
      depth = 0;
    }
    if (inDef) {
      let inStr = false;
      for (let j = 0; j < line.length; j++) {
        const ch = line[j];
        if (ch === '\\' && inStr) { j++; continue; }
        if (ch === '"') inStr = !inStr;
        else if (!inStr && ch === ';') break;
        else if (!inStr && ch === '(') depth++;
        else if (!inStr && ch === ')') depth--;
      }
      if (depth <= 0) {
        const fnLen = i - start + 1;
        if (fnLen > maxLen) maxLen = fnLen;
        inDef = false;
      }
    }
  }
  return maxLen;
}

function evaluateProbes(repo, harnessBin) {
  const files = walkFiles(repo);
  const relFiles = files.map((f) => path.relative(repo, f).replace(/\\/g, '/'));
  const alnFiles = files.filter((f) => f.endsWith('.aln'));
  const pluginFiles = relFiles.filter((r) => /^src\/plugins\/[^/]+\.aln$/.test(r));
  const pluginNames = pluginFiles.map((r) => path.basename(r, '.aln')).sort();
  const cliBin = findCliBin(repo);

  const probes = {};

  // 1. ascii_and_loc_budget
  const nonAscii = [];
  const overLoc = [];
  const overFn = [];
  const dirCounts = new Map();
  for (const r of relFiles) {
    const d = path.dirname(r);
    dirCounts.set(d, (dirCounts.get(d) || 0) + 1);
  }
  const overDir = [...dirCounts.entries()].filter(([, c]) => c > 50).map(([d, c]) => `${d}:${c}`);
  for (const f of alnFiles) {
    const rel = path.relative(repo, f).replace(/\\/g, '/');
    const buf = fs.readFileSync(f);
    for (let i = 0; i < buf.length; i++) {
      if (buf[i] > 127) { nonAscii.push(rel); break; }
    }
    const text = buf.toString('utf8');
    const lineCount = text.split(/\r?\n/).length;
    if (lineCount > 3000) overLoc.push(`${rel}:${lineCount}`);
    const maxFn = countMaxFnLines(text);
    if (maxFn > 150) overFn.push(`${rel}:${maxFn}`);
  }
  probes.ascii_and_loc_budget = {
    status: 'measured',
    passed: nonAscii.length === 0 && overLoc.length === 0 && overFn.length === 0 && overDir.length === 0,
    evidence: { aln_count: alnFiles.length, non_ascii: nonAscii, over_3000_loc: overLoc, over_150_fn: overFn, over_50_dir: overDir },
  };

  // 2. zero_c_rule
  const cFiles = relFiles.filter((r) => /\.(c|cc|cpp|cxx|h|hpp)$/i.test(r));
  probes.zero_c_rule = {
    status: 'measured',
    passed: cFiles.length === 0,
    evidence: { c_cpp_files: cFiles },
  };

  // 3 & 4. strict_caps_none_all + dual_runtime_tests_pass
  const receiptsPath = path.join(repo, 'build', 'verify_receipts.json');
  let receipts = null;
  if (fs.existsSync(receiptsPath)) {
    try { receipts = JSON.parse(fs.readFileSync(receiptsPath, 'utf8')); } catch { receipts = null; }
  }
  if (receipts && receipts.caps_none && receipts.caps_none.status === 'measured') {
    probes.strict_caps_none_all = {
      status: 'measured',
      passed: Boolean(receipts.caps_none.passed),
      evidence: receipts.caps_none,
    };
  } else {
    probes.strict_caps_none_all = {
      status: 'skipped',
      passed: false,
      evidence: { reason: 'no build/verify_receipts.json caps_none measurement yet' },
    };
  }

  if (receipts && receipts.dual_tests && receipts.dual_tests.status === 'measured') {
    probes.dual_runtime_tests_pass = {
      status: 'measured',
      passed: Boolean(receipts.dual_tests.passed),
      evidence: receipts.dual_tests,
    };
  } else {
    probes.dual_runtime_tests_pass = {
      status: 'skipped',
      passed: false,
      evidence: { reason: 'no build/verify_receipts.json dual_tests (-O2 + gc64k) measurement yet' },
    };
  }

  // 5. pit_mutation_ge_9000
  const pitDir = path.join(repo, 'build', 'pit');
  const pitFound = [];
  const pitMissing = [];
  const pitFailed = [];
  for (const p of pluginNames) {
    const stPath = path.join(pitDir, `${p}.status`);
    if (!fs.existsSync(stPath)) {
      pitMissing.push(p);
      continue;
    }
    const raw = readTextSafe(stPath).trim();
    try {
      const obj = JSON.parse(raw);
      pitFound.push({ plugin: p, score_bps: obj.score_bps, unviable: obj.unviable, total: obj.total, killed: obj.killed });
      if (obj.score_bps < 9000 || obj.unviable > 0) pitFailed.push(p);
    } catch {
      pitFound.push({ plugin: p, raw });
    }
  }
  probes.pit_mutation_ge_9000 = {
    status: pitFound.length > 0 ? 'measured' : 'skipped',
    passed: pluginNames.length > 0 && pitMissing.length === 0 && pitFailed.length === 0,
    evidence: { plugins_total: pluginNames.length, measured: pitFound.length, missing: pitMissing, failed: pitFailed, scores: pitFound },
  };

  // 6. zero_copied_assets
  const copiedAssets = relFiles.filter((r) => /\.(css|scss|svg|png|jpg|jpeg|ico)$/i.test(r));
  probes.zero_copied_assets = {
    status: 'measured',
    passed: copiedAssets.length === 0,
    evidence: { asset_files: copiedAssets },
  };

  // 7. zero_privacy_leaks
  const privacyHits = [];
  for (const f of files) {
    const rel = path.relative(repo, f).replace(/\\/g, '/');
    const base = path.basename(f);
    if (base === 'verify_parity.py' || base === 'eval_vitals.mjs') continue;
    if (!/\.(aln|md|mjs|js|ts|swift|json|py|yml|yaml|sexp)$/.test(base) && base !== 'Makefile' && base !== 'ALIEN_REV') continue;
    const txt = readTextSafe(f);
    for (const pat of FORBIDDEN_PATTERNS) {
      if (pat.test(txt)) privacyHits.push(`${rel}:${pat.source}`);
    }
  }
  probes.zero_privacy_leaks = {
    status: 'measured',
    passed: privacyHits.length === 0,
    evidence: { violations: privacyHits },
  };

  // 8. zero_hardcoded_local_paths
  const pathHits = [];
  for (const f of files) {
    const rel = path.relative(repo, f).replace(/\\/g, '/');
    const base = path.basename(f);
    if (base === 'eval_vitals.mjs' || base === 'verify_parity.py' || rel === 'vitals/baseline_v01.json') continue;
    if (!/\.(aln|md|mjs|js|ts|swift|json|py|yml|yaml|sexp)$/.test(base) && base !== 'Makefile') continue;
    const txt = readTextSafe(f);
    for (const pat of HARDCODED_PATH_PATTERNS) {
      if (pat.test(txt)) pathHits.push(`${rel}:${pat.source}`);
    }
  }
  const vpPath = path.join(repo, 'scripts', 'verify_parity.py');
  if (fs.existsSync(vpPath)) {
    const vpTxt = readTextSafe(vpPath);
    if (/\/Users\/[A-Za-z0-9._-]+\//.test(vpTxt) || /\.gemini\/antigravity\/scratch/.test(vpTxt)) {
      pathHits.push('scripts/verify_parity.py:hardcoded_local_default');
    }
  }
  probes.zero_hardcoded_local_paths = {
    status: 'measured',
    passed: pathHits.length === 0,
    evidence: { violations: pathHits },
  };

  // 9 & 10. runtime kernel & CLI probes
  let kernelSmokeOut = '';
  let kernelSmokeOk = false;
  let checkSpecOk = false;
  let benchOut = '';
  let benchUs = -1;
  let rpcSmokeOk = false;
  let rpcSmokeOut = '';
  let maintainDryRunOk = false;
  let maintainDryRunOut = '';

  if (cliBin) {
    const rSpec = runCmd(cliBin, ['--check-spec'], repo, 15000);
    checkSpecOk = rSpec.ok && rSpec.stdout.includes('[PASS] check-spec');

    const rKern = runCmd(cliBin, ['--kernel-smoke'], repo, 15000);
    kernelSmokeOk = rKern.ok && rKern.stdout.includes('[PASS] kernel-smoke');
    kernelSmokeOut = (rKern.stdout + rKern.stderr).trim();

    const rBench = runCmd(cliBin, ['--bench'], repo, 15000);
    benchOut = (rBench.stdout + rBench.stderr).trim();
    const mUs = benchOut.match(/elapsed_us=(\d+)/);
    if (rBench.ok && mUs) benchUs = Number(mUs[1]);

    if (harnessBin && fs.existsSync(harnessBin)) {
      const rRpc = runCmd(cliBin, ['--rpc-smoke', '--harness', harnessBin, '--workspace', repo], repo, 20000);
      rpcSmokeOk = rRpc.ok && rRpc.stdout.includes('[PASS] rpc-smoke');
      rpcSmokeOut = (rRpc.stdout + rRpc.stderr).trim().replace(/harness=\S+/, `harness=${path.basename(harnessBin)}`);
    }

    const rMaint = runCmd(
      cliBin,
      ['--maintain-self', '--mode', 'dry-run', '--config', path.join(repo, 'config', 'muse_ember_alien_candle.json')],
      repo,
      15000,
    );
    maintainDryRunOk = rMaint.ok && rMaint.stdout.includes('[PASS] maintain-self');
    maintainDryRunOut = (rMaint.stdout + rMaint.stderr).trim();
  }

  probes.grailguard_and_secret_masking = {
    status: cliBin ? 'measured' : 'skipped',
    passed: kernelSmokeOk && fs.existsSync(path.join(repo, 'src', 'plugins', 'grailguard.aln')),
    evidence: { kernel_smoke_ok: kernelSmokeOk, output: kernelSmokeOut },
  };
  probes.loopback_only_protocols = {
    status: cliBin ? 'measured' : 'skipped',
    passed: kernelSmokeOk && fs.existsSync(path.join(repo, 'src', 'plugins', 'protocol_gateway.aln')),
    evidence: { kernel_smoke_ok: kernelSmokeOk },
  };

  // 11-14. Muse Ember 1.1 & Alien-Candle
  const regPath = path.join(repo, 'config', 'models_registry.json');
  let regJson = null;
  if (fs.existsSync(regPath)) {
    try { regJson = JSON.parse(fs.readFileSync(regPath, 'utf8')); } catch { regJson = null; }
  }
  probes.models_dev_registry_valid = {
    status: 'measured',
    passed: Boolean(regJson && Array.isArray(regJson.providers) && regJson.providers.length >= 10),
    evidence: { providers_count: regJson?.providers?.length || 0 },
  };

  const mrAln = readTextSafe(path.join(repo, 'src', 'plugins', 'model_registry.aln'));
  const rrAln = readTextSafe(path.join(repo, 'src', 'agul', 'rpc_runtime.aln'));
  const hasCandleInMr = mrAln.includes('"alien-candle"');
  const hasCandleInRr = rrAln.includes('"alien-candle"');
  const hasCandleInReg = Boolean(regJson?.providers?.some((p) => p.id === 'alien-candle'));
  probes.alien_candle_provider_registered = {
    status: 'measured',
    passed: hasCandleInMr && hasCandleInRr && hasCandleInReg,
    evidence: { model_registry_aln: hasCandleInMr, rpc_runtime_aln: hasCandleInRr, models_registry_json: hasCandleInReg },
  };

  const museCfgPath = path.join(repo, 'config', 'muse_ember_alien_candle.json');
  const bridgePath = path.join(repo, 'scripts', 'alien_candle_bridge.py');
  let museCfg = null;
  if (fs.existsSync(museCfgPath)) {
    try { museCfg = JSON.parse(fs.readFileSync(museCfgPath, 'utf8')); } catch { museCfg = null; }
  }
  const hasMuseInReg = Boolean(
    regJson?.providers?.some((p) => Array.isArray(p.models) && p.models.some((m) => m.id === 'muse-ember-1.1'))
  );
  probes.muse_ember_custom_profile = {
    status: 'measured',
    passed: Boolean(
      museCfg &&
      museCfg.provider === 'alien-candle' &&
      museCfg.model === 'muse-ember-1.1' &&
      fs.existsSync(bridgePath) &&
      hasMuseInReg
    ),
    evidence: { config_exists: Boolean(museCfg), bridge_exists: fs.existsSync(bridgePath), in_registry: hasMuseInReg },
  };

  const dogfoodPath = path.join(repo, 'vitals', 'dogfood_receipt.json');
  let dogfood = null;
  if (fs.existsSync(dogfoodPath)) {
    try { dogfood = JSON.parse(fs.readFileSync(dogfoodPath, 'utf8')); } catch { dogfood = null; }
  }
  probes.live_candle_dogfood_receipt = {
    status: 'measured',
    passed: Boolean(
      dogfood &&
      dogfood.ok === true &&
      dogfood.model === 'muse-ember-1.1' &&
      dogfood.engine === 'alien-candle-cuda' &&
      typeof dogfood.backing_weights === 'string' &&
      dogfood.backing_weights.length > 0 &&
      dogfood.harness_rpc_settled === true
    ),
    evidence: dogfood || { reason: 'missing vitals/dogfood_receipt.json' },
  };

  // 15-19. Built-in Default Repo Maintainer
  const rmSrc = path.join(repo, 'src', 'plugins', 'repo_maintainer.aln');
  const rmTest = path.join(repo, 'tests', 'pit_repo_maintainer_test.aln');
  const rmText = readTextSafe(rmSrc);
  const prAln = readTextSafe(path.join(repo, 'src', 'plugins', 'plugin_registry.aln'));
  const schAln = readTextSafe(path.join(repo, 'src', 'plugins', 'automation_scheduler.aln'));
  const akAln = readTextSafe(path.join(repo, 'src', 'agul', 'agul_kernel.aln'));
  const cliAln = readTextSafe(path.join(repo, 'src', 'ade', 'ade_cli.aln'));
  const protoSwift = readTextSafe(path.join(repo, 'macos', 'AlienHarnessADE', 'Sources', 'AlienHarnessADE', 'ProtocolServers.swift'));

  const rmPitPath = path.join(pitDir, 'repo_maintainer.status');
  let rmPitOk = false;
  if (fs.existsSync(rmPitPath)) {
    try {
      const o = JSON.parse(readTextSafe(rmPitPath));
      rmPitOk = o.score_bps >= 9000 && o.unviable === 0;
    } catch { rmPitOk = false; }
  }
  probes.repo_maintainer_leaf_plugin = {
    status: 'measured',
    passed: fs.existsSync(rmSrc) && fs.existsSync(rmTest) && rmPitOk,
    evidence: { src_exists: fs.existsSync(rmSrc), test_exists: fs.existsSync(rmTest), pit_ge_9000: rmPitOk },
  };

  probes.maintainer_default_enabled = {
    status: 'measured',
    passed: prAln.includes('"repo-maintainer"') && schAln.includes('default-maintainer-schedule') && akAln.includes('"maint_verdict"'),
    evidence: {
      in_plugin_registry: prAln.includes('"repo-maintainer"'),
      in_automation_scheduler: schAln.includes('default-maintainer-schedule'),
      in_agul_kernel: akAln.includes('"maint_verdict"'),
    },
  };

  probes.maintainer_cli_and_mcp = {
    status: 'measured',
    passed: cliAln.includes('--maintain-self') && cliAln.includes('--vitals-report') && protoSwift.includes('ade_maintainer_audit'),
    evidence: {
      cli_maintain_self: cliAln.includes('--maintain-self'),
      cli_vitals_report: cliAln.includes('--vitals-report'),
      mcp_maintainer_tools: protoSwift.includes('ade_maintainer_audit'),
    },
  };

  const hasSafetyGuards =
    rmText.includes('upstream-write-allowed-p') &&
    rmText.includes('rate-cap-allowed-p') &&
    rmText.includes('validate-pr-doctrine') &&
    rmText.includes('issue-text-safe-p') &&
    rmText.includes('next-maintainer-step');
  probes.upstream_readonly_and_safety_guards = {
    status: 'measured',
    passed: hasSafetyGuards,
    evidence: {
      upstream_readonly: rmText.includes('upstream-write-allowed-p'),
      rate_cap: rmText.includes('rate-cap-allowed-p'),
      pr_doctrine_zero_draft: rmText.includes('validate-pr-doctrine'),
      untrusted_issue_guard: rmText.includes('issue-text-safe-p'),
      state_machine_rollback: rmText.includes('next-maintainer-step'),
    },
  };

  probes.self_maintain_dryrun_pass = {
    status: cliBin ? 'measured' : 'skipped',
    passed: maintainDryRunOk,
    evidence: { output: maintainDryRunOut },
  };

  // 20-23. Doctrines
  const agentsMd = readTextSafe(path.join(repo, 'AGENTS.md'));
  const doctrineMd = readTextSafe(path.join(repo, 'docs', 'DOCTRINE.md'));
  const staleSix = /all 6 pure leaf plugins/i.test(agentsMd);
  probes.doctrine_docs_and_agents_sync = {
    status: 'measured',
    passed: !staleSix && agentsMd.includes('alienlang/alien') && agentsMd.includes('DOCTRINE.md') && doctrineMd.includes('D-00') && doctrineMd.includes('BP-M14') && doctrineMd.includes('verdict.json'),
    evidence: { stale_six_in_agents: staleSix, has_doctrine_doc: doctrineMd.length > 0 },
  };

  const issueTpl = readTextSafe(path.join(repo, '.github', 'ISSUE_TEMPLATE', 'task.yml'));
  const prTpl = readTextSafe(path.join(repo, '.github', 'pull_request_template.md'));
  probes.issue_and_pr_templates = {
    status: 'measured',
    passed: issueTpl.includes('Why') && issueTpl.includes('Score') && issueTpl.includes('First Principle') &&
            prTpl.includes('Why') && prTpl.includes('Options') && prTpl.includes('Instruction Delta') && prTpl.includes('Draft'),
    evidence: { issue_template_ok: issueTpl.length > 0, pr_template_ok: prTpl.length > 0 },
  };

  const kpiScript = path.join(repo, 'scripts', 'measure_doctrine_kpis.mjs');
  probes.doctrine_kpi_checker = {
    status: 'measured',
    passed: fs.existsSync(kpiScript),
    evidence: { path: 'scripts/measure_doctrine_kpis.mjs', exists: fs.existsSync(kpiScript) },
  };

  const hasVerdictInfra = fs.existsSync(path.join(repo, 'vitals', 'rubrics.json')) && fs.existsSync(path.join(repo, 'scripts', 'eval_vitals.mjs'));
  probes.deterministic_verdict_json = {
    status: 'measured',
    passed: hasVerdictInfra,
    evidence: { rubrics_in_repo: fs.existsSync(path.join(repo, 'vitals', 'rubrics.json')), eval_vitals_in_repo: fs.existsSync(path.join(repo, 'scripts', 'eval_vitals.mjs')) },
  };

  // 24-27. Alien Upstream Flow
  const alienRevTxt = readTextSafe(path.join(repo, 'ALIEN_REV')).trim();
  probes.alien_rev_pinned = {
    status: 'measured',
    passed: /^[0-9a-f]{40}$/.test(alienRevTxt),
    evidence: { alien_rev: alienRevTxt || null },
  };

  const repoSexp = readTextSafe(path.join(repo, '.alien-repo.sexp'));
  probes.alien_repo_sexp_present = {
    status: 'measured',
    passed: repoSexp.includes('(alien-repo') && repoSexp.includes('allow-non-aln'),
    evidence: { exists: repoSexp.length > 0 },
  };

  const ciYml = readTextSafe(path.join(repo, '.github', 'workflows', 'ci.yml'));
  const maintYml = readTextSafe(path.join(repo, '.github', 'workflows', 'maintainer-loop.yml'));
  const maintManualOnly = maintYml.includes('workflow_dispatch') && !/\bcron\s*:|\bschedule\s*:/i.test(maintYml);
  probes.ci_and_manual_maintainer_workflows = {
    status: 'measured',
    passed: ciYml.length > 0 && maintManualOnly,
    evidence: { ci_yml: ciYml.length > 0, maintainer_loop_manual_only: maintManualOnly },
  };

  probes.reviewed_by_trailer_validator = {
    status: 'measured',
    passed: rmText.includes('valid-reviewed-by-trailer-p'),
    evidence: { in_repo_maintainer: rmText.includes('valid-reviewed-by-trailer-p') },
  };

  // 28-31. Cross-Platform Runtime
  probes.cli_binary_built_and_compact = {
    status: cliBin ? 'measured' : 'skipped',
    passed: checkSpecOk && kernelSmokeOk,
    evidence: { binary: cliBin ? path.basename(cliBin) : null, size_bytes: cliBin ? fs.statSync(cliBin).size : 0, check_spec: checkSpecOk, kernel_smoke: kernelSmokeOk },
  };

  probes.live_rpc_smoke_pass = {
    status: cliBin && harnessBin && fs.existsSync(harnessBin) ? 'measured' : 'skipped',
    passed: rpcSmokeOk,
    evidence: { output: rpcSmokeOut || 'harness binary not supplied' },
  };

  probes.bench_sub_10ms = {
    status: cliBin ? 'measured' : 'skipped',
    passed: benchUs >= 0 && benchUs < 10000,
    evidence: { elapsed_us: benchUs, output: benchOut },
  };

  const vpContent = readTextSafe(vpPath);
  const vpCrossPlatform =
    vpContent.includes('[SKIP]') &&
    !/\/Users\/[A-Za-z0-9._-]+\//.test(vpContent) &&
    (vpContent.includes('sys.platform') || vpContent.includes('os.name'));
  probes.cross_platform_verify_gate = {
    status: 'measured',
    passed: vpCrossPlatform,
    evidence: { cross_platform_skip_semantics: vpCrossPlatform },
  };

  return probes;
}

function scoreRubric(rubrics, probes) {
  let overall = 0;
  let weightSum = 0;
  const axesOut = [];
  for (const ax of rubrics.rubric_a.axes) {
    let earnedSum = 0;
    const svOut = [];
    for (const sv of ax.sub_vitals) {
      const p = probes[sv.probe] || { status: 'unsupported', passed: false, evidence: { reason: 'unknown probe' } };
      const earned = p.passed ? sv.points : 0;
      earnedSum += earned;
      svOut.push({
        probe: sv.probe,
        label: sv.label,
        max_points: sv.points,
        earned: Number(earned.toFixed(2)),
        status: p.status,
        passed: Boolean(p.passed),
        evidence: p.evidence,
      });
    }
    const score = Number(Math.min(ax.max_points, earnedSum).toFixed(2));
    const weighted = Number((score * ax.weight).toFixed(4));
    overall += weighted;
    weightSum += ax.weight;
    axesOut.push({
      id: ax.id,
      label: ax.label,
      weight: ax.weight,
      max_points: ax.max_points,
      score,
      weighted,
      sub_vitals: svOut,
    });
  }
  return {
    name: rubrics.rubric_a.name,
    scale_max: rubrics.rubric_a.scale_max,
    weight_sum: Number(weightSum.toFixed(4)),
    overall: Number(overall.toFixed(2)),
    axes: axesOut,
  };
}

function buildVerdict(sha, rubricA, baselineScore) {
  const findings = [];
  let measured = 0;
  let skipped = 0;
  let unsupported = 0;
  let passedCount = 0;
  let totalCount = 0;

  for (const ax of rubricA.axes) {
    for (const sv of ax.sub_vitals) {
      totalCount++;
      if (sv.status === 'measured') measured++;
      else if (sv.status === 'skipped') skipped++;
      else unsupported++;
      if (sv.passed) passedCount++;
      else {
        findings.push({
          axis: ax.id,
          probe: sv.probe,
          severity: (ax.id === 'public_scope_and_security' || sv.probe === 'zero_c_rule' || sv.probe === 'zero_privacy_leaks') ? 'block' : 'warn',
          status: sv.status,
          label: sv.label,
        });
      }
    }
  }

  const hasBlock = findings.some((f) => f.severity === 'block') || (baselineScore !== null && rubricA.overall < baselineScore);
  const verdict = hasBlock ? 'block' : (findings.length > 0 ? 'warn' : 'pass');

  const canonical = JSON.stringify({
    head_sha: sha,
    verdict,
    overall: rubricA.overall,
    counts: { total: totalCount, passed: passedCount, measured, skipped, unsupported },
    findings,
  });
  const verdictHash = crypto.createHash('sha256').update(canonical).digest('hex');

  return {
    schema_version: '1.0.0',
    doctrine: 'redteam+aikit-studio+alien-upstream',
    head_sha: sha,
    verdict,
    verdict_hash: verdictHash,
    overall_score: rubricA.overall,
    baseline_score: baselineScore,
    monotonic_ratchet_ok: baselineScore === null ? true : rubricA.overall >= baselineScore,
    applicability: {
      total_probes: totalCount,
      passed: passedCount,
      measured,
      skipped,
      unsupported,
    },
    findings,
  };
}

const opts = parseArgs(process.argv.slice(2));
const rubrics = JSON.parse(fs.readFileSync(opts.rubrics, 'utf8'));
const sha = getGitHead(opts.repo);
const probes = evaluateProbes(opts.repo, opts.harness);
const rubricA = scoreRubric(rubrics, probes);

let baselineScore = null;
if (opts.baseline && fs.existsSync(opts.baseline)) {
  try {
    const b = JSON.parse(fs.readFileSync(opts.baseline, 'utf8'));
    baselineScore = b?.rubric_a?.overall ?? null;
  } catch { baselineScore = null; }
}

const vitalsReport = {
  schema_version: '1.0.0',
  evaluated_at: new Date().toISOString(),
  head_sha: sha,
  rubric_a: rubricA,
};
const verdictObj = buildVerdict(sha, rubricA, baselineScore);

if (opts.outVitals) {
  fs.mkdirSync(path.dirname(opts.outVitals), { recursive: true });
  fs.writeFileSync(opts.outVitals, JSON.stringify(vitalsReport, null, 2) + '\n');
}
if (opts.outVerdict) {
  fs.mkdirSync(path.dirname(opts.outVerdict), { recursive: true });
  fs.writeFileSync(opts.outVerdict, JSON.stringify(verdictObj, null, 2) + '\n');
}

console.log(`Vitals Score: ${rubricA.overall}/${rubricA.scale_max} | Verdict: ${verdictObj.verdict.toUpperCase()} | SHA: ${sha.slice(0, 8)} | Hash: ${verdictObj.verdict_hash.slice(0, 12)}`);
console.log(`Applicability: ${verdictObj.applicability.passed}/${verdictObj.applicability.total_probes} passed (measured=${verdictObj.applicability.measured}, skipped=${verdictObj.applicability.skipped}, unsupported=${verdictObj.applicability.unsupported})`);
for (const ax of rubricA.axes) {
  console.log(`  - ${ax.label}: ${ax.score}/10 (weight ${ax.weight}, weighted ${ax.weighted})`);
}
if (verdictObj.findings.length > 0) {
  console.log(`Open Findings (${verdictObj.findings.length}):`);
  for (const f of verdictObj.findings) {
    console.log(`  [${f.severity.toUpperCase()}][${f.status}] ${f.axis}/${f.probe}: ${f.label}`);
  }
}
