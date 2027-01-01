## Why (D-01)

<!-- Lead with WHY this change exists and what fails without it. -->

## Score and Linked Issue (D-02 / BP-M1)

- Score: `I_ x C_ / E_ = _`
- Closes #

## First Principle (D-03)

1. Verified SSOT fact:
2. Discarded assumption:
3. Consequence:

## Options Considered (D-04)

- Option A (chosen):
- Option B (rejected, reversible path):

## Vitals and Doctrine Delta (BP-M14)

- Base SHA -> Head SHA:
- Vitals Before -> After (`vitals/current_vitals.json`):
- Verdict (`vitals/verdict.json`): `pass | warn | block` (`verdict_hash`)
- `alien-pit` leaf scores: all `>= 9000 bps`, `0` unviable mutants

## Instruction Delta (BP-M7)

<!-- Rules or instructions added, changed, or removed (or "none"). -->

## 7-Axis Check (BP-M11 / BP-M13)

- [ ] Ready for review (Zero Draft PR policy, BP-M11)
- [ ] All claims mapped to live SSOT evidence on HEAD SHA (D-00 / Redteam #2)
- [ ] Clean-room & public-scope hygiene clean (0 copied assets, 0 hardcoded local paths, 0 private IDs)
- [ ] `alien-fmt --check` and `--strict-types --caps none` passed on all pure modules
- [ ] Companion tests passed under both `-O2` and `--gc-size 65536`
- [ ] `alien-pit >= 9000 bps` with `0` unviable mutants
- [ ] Commit includes independent review trailer `Reviewed-By: <model> (0C/0H/0M)`
