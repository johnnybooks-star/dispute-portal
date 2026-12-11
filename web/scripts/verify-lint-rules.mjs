// Proves the security and privacy lint rules in .oxlintrc.json actually fire.
//
// Lints lint-fixtures/banned-patterns.tsx, which contains examples of each banned pattern, and fails unless every
// expected rule reports at least as many problems as the fixture has examples for it. Counting matters where one rule
// bans several things: otherwise one entry firing would hide another that is misconfigured. Without this check, a
// misconfigured or renamed rule would pass silently because the real code contains none of these patterns.

import { spawnSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'

// Rule, and how many examples of it the fixture contains.
const expectedRules = new Map([
  ['eslint(no-eval)', 1],
  ['eslint(no-implied-eval)', 1],
  ['eslint(no-new-func)', 1],
  ['eslint(no-script-url)', 1],
  ['eslint(no-restricted-globals)', 3],
  ['eslint(no-restricted-properties)', 4],
  ['react(no-danger)', 1],
  ['react(jsx-no-script-url)', 1],
  ['react(jsx-no-target-blank)', 1],
])

const webRoot = fileURLToPath(new URL('..', import.meta.url))

// The normal `npm run lint` only covers src, scripts and vite.config.ts, so the fixture is linted here on its own.
const result = spawnSync(
  'npx',
  ['oxlint', '--config', '.oxlintrc.json', '--format', 'json', 'lint-fixtures/banned-patterns.tsx'],
  { cwd: webRoot, encoding: 'utf8', shell: process.platform === 'win32' },
)

let diagnostics
try {
  diagnostics = JSON.parse(result.stdout).diagnostics
} catch {
  console.error('Could not parse oxlint output:\n', result.stdout, result.stderr)
  process.exit(1)
}

const counts = new Map()
for (const diagnostic of diagnostics) {
  counts.set(diagnostic.code, (counts.get(diagnostic.code) ?? 0) + 1)
}

const missing = [...expectedRules]
  .filter(([rule, expected]) => (counts.get(rule) ?? 0) < expected)
  .map(([rule, expected]) => `${rule} (expected ${expected}, got ${counts.get(rule) ?? 0})`)

if (missing.length > 0) {
  console.error(`These lint rules did not fire on every example in the fixture: ${missing.join(', ')}`)
  process.exit(1)
}

console.log(`All ${expectedRules.size} security and privacy lint rules fired on every example in the fixture.`)
