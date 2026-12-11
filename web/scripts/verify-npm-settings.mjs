// Proves .npmrc stops dependency install scripts, the route most npm malware uses to run on a developer's machine or
// a build server.
//
// CI and the Dockerfile both install with this .npmrc, so its setting is what protects them. Reading the setting back
// would only show the file is parsed. Instead, a throwaway project installs a fixture package whose install script
// leaves a marker file: with this .npmrc there must be no marker. The same install without .npmrc must leave one, so
// the check cannot pass just because the fixture or npm stopped running scripts.

import { spawnSync } from 'node:child_process'
import { copyFileSync, existsSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'

const webRoot = fileURLToPath(new URL('..', import.meta.url))
const fixture = join(webRoot, 'npm-fixtures', 'runs-install-script')

// `npm run` hands this project's settings to child processes as npm_config_* variables. Left in place, the install
// below would inherit ignore-scripts from them, whatever .npmrc the throwaway project has.
const cleanEnv = Object.fromEntries(
  Object.entries(process.env).filter(([name]) => !name.toLowerCase().startsWith('npm_config_')),
)

/** Installs the fixture into a new, empty project and reports whether its install script ran. */
function installScriptRuns(withNpmrc) {
  const project = mkdtempSync(join(tmpdir(), 'npm-settings-'))
  try {
    writeFileSync(join(project, 'package.json'), JSON.stringify({ name: 'npm-settings-check', private: true }))
    if (withNpmrc) {
      copyFileSync(join(webRoot, '.npmrc'), join(project, '.npmrc'))
    }

    // --install-links copies the fixture like a published package, so its scripts are treated as a dependency's.
    const result = spawnSync(
      'npm',
      ['install', '--no-save', '--no-audit', '--no-fund', '--install-links', fixture],
      { cwd: project, env: cleanEnv, encoding: 'utf8', shell: process.platform === 'win32' },
    )
    if (result.status !== 0) {
      console.error('npm install failed:\n', result.stdout, result.stderr)
      process.exit(1)
    }

    return existsSync(join(project, 'install-script-ran'))
  } finally {
    rmSync(project, { recursive: true, force: true })
  }
}

if (!installScriptRuns(false)) {
  console.error('The fixture did not run its install script even without .npmrc, so this check proves nothing.')
  process.exit(1)
}

if (installScriptRuns(true)) {
  console.error('.npmrc did not stop the install script. Dependency install scripts would run in CI and the image.')
  process.exit(1)
}

console.log('.npmrc stops dependency install scripts; without it the same install runs them.')
