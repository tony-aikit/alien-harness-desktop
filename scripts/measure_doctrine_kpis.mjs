#!/usr/bin/env node
/**
 * Automated AI Kit Studio + Redteam + Alien Upstream Doctrine KPI Checker.
 * Measures compliance directly from live repository SSOT (never stale prose).
 */
import fs from 'node:fs';
import path from 'node:path';
import { execFileSync } from 'node:child_process';

let repo = process.cwd();
let jsonOut = false;
for (let i = 2; i < process.argv.length; i++) {
  if (process.argv[i] === '--repo') repo = path.resolve(process.argv[++i]);
  else if (process.argv[i] === '--json') jsonOut = true;
}

function exists(rel) {
  return fs.existsSync(path.join(repo, rel));
}

function read(rel) {
  try { return fs.readFileSync(path.join(repo, rel), 'utf8'); } catch { return ''; }
}

function run(cmd, args) {
  try {
    return { ok: true, out: execFileSync(cmd, args, { cwd: repo, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], timeout: 8000 }).trim() };
  } catch (e) {
    return { ok: false, out: (e.stdout || e.stderr || '').toString().trim() };
  }
}

const alienRev = read('ALIEN_REV').trim();
const issueTpl = read('.github/ISSUE_TEMPLATE/task.yml');
const prTpl = read('.github/pull_request_template.md');
const maintWf = read('.github/workflows/maintainer-loop.yml');
const doctrineDoc = read('docs/DOCTRINE.md');
const agentsDoc = read('AGENTS.md');
const museCfg = read('config/muse_ember_alien_candle.json');
const gitRemotes = run('git', ['remote', '-v']);
const upstreamPush = run('git', ['remote', 'get-url', '--push', 'upstream']);

const kpis = {
  schema_version: '1.0.0',
  measured_at: new Date().toISOString(),
  head_sha: run('git', ['rev-parse', 'HEAD']).out || 'unknown',
  checks: {
    'D-00_ssot_first_documented': doctrineDoc.includes('D-00'),
    'D-01_why_first_in_templates': issueTpl.includes('Why') && prTpl.includes('## Why'),
    'D-02_score_formula_in_templates': issueTpl.includes('Impact x Confidence / Effort') && prTpl.includes('Score'),
    'D-03_first_principle_in_templates': issueTpl.includes('First Principle') && prTpl.includes('First Principle'),
    'D-04_options_in_pr_template': prTpl.includes('Options'),
    'BP-M1_instruction_delta_and_closes': prTpl.includes('Instruction Delta') && prTpl.includes('Closes #'),
    'BP-M11_zero_draft_pr_policy': prTpl.includes('Zero Draft') && doctrineDoc.includes('BP-M11'),
    'BP-M14_vitals_ratchet_infra': exists('vitals/rubrics.json') && exists('scripts/eval_vitals.mjs'),
    'REDTEAM_verdict_contract': doctrineDoc.includes('verdict.json') && exists('scripts/eval_vitals.mjs'),
    'ALIEN_rev_pinned_40hex': /^[0-9a-f]{40}$/.test(alienRev),
    'ALIEN_repo_sexp_present': exists('.alien-repo.sexp'),
    'ALIEN_agents_links_upstream': agentsDoc.includes('https://github.com/alienlang/alien/blob/main/AGENTS.md'),
    'MAINTAINER_default_plugin': exists('src/plugins/repo_maintainer.aln') && exists('tests/pit_repo_maintainer_test.aln'),
    'MAINTAINER_manual_dispatch_only': maintWf.includes('workflow_dispatch') && !/\bcron\s*:|\bschedule\s*:/i.test(maintWf),
    'MAINTAINER_upstream_push_locked': !upstreamPush.ok || upstreamPush.out === 'no_push',
    'MUSE_CANDLE_custom_profile': museCfg.includes('"alien-candle"') && museCfg.includes('"muse-ember-1.1"'),
  },
  upstream_remote_push_url: upstreamPush.ok ? upstreamPush.out : 'not_configured',
  remotes_configured: gitRemotes.ok,
};

const entries = Object.entries(kpis.checks);
const passed = entries.filter(([, v]) => v).length;
kpis.summary = { passed, total: entries.length, compliance_pct: Number(((passed * 100) / entries.length).toFixed(1)) };

if (jsonOut) {
  console.log(JSON.stringify(kpis, null, 2));
} else {
  console.log(`[DOCTRINE KPIs] ${passed}/${entries.length} (${kpis.summary.compliance_pct}%) @ ${kpis.head_sha.slice(0, 8)}`);
  for (const [k, v] of entries) {
    console.log(`  [${v ? 'PASS' : 'FAIL'}] ${k}`);
  }
}

process.exit(passed === entries.length ? 0 : 1);
