// Proves the security lint rules in .oxlintrc.json actually fire.
//
// Lints lint-fixtures/banned-patterns.tsx, which contains one example of each banned pattern, and fails unless every
// expected rule reports it. Without this check, a misconfigured or renamed rule would pass silently because the real
// code contains none of these patterns.

import { spawnSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'

const expectedRules = [
  'eslint(no-eval)',
  'eslint(no-implied-eval)',
  'eslint(no-new-func)',
  'eslint(no-script-url)',
  'react(no-danger)',
  'react(jsx-no-script-url)',
  'react(jsx-no-target-blank)',
]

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

const reported = new Set(diagnostics.map((diagnostic) => diagnostic.code))
const missing = expectedRules.filter((rule) => !reported.has(rule))

if (missing.length > 0) {
  console.error(`These security lint rules did not fire on the fixture: ${missing.join(', ')}`)
  process.exit(1)
}

console.log(`All ${expectedRules.length} security lint rules fired on the fixture.`)
