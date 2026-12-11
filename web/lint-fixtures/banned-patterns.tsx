// Deliberately unsafe code. Each line must trigger the lint rule named in its comment.
// This file is excluded from normal linting and builds; scripts/verify-lint-rules.mjs checks it.

export function BannedPatterns({ html, code }: { html: string; code: string }) {
  eval(code) // eslint(no-eval)
  setTimeout('document.title = "x"', 10) // eslint(no-implied-eval)
  const run = new Function(code) // eslint(no-new-func)
  const href = 'javascript:void(0)' // eslint(no-script-url)
  localStorage.setItem('seen', 'yes') // eslint(no-restricted-globals)
  sessionStorage.clear() // eslint(no-restricted-globals)
  void indexedDB.open('cache') // eslint(no-restricted-globals)
  document.cookie = 'seen=yes' // eslint(no-restricted-properties)
  window.localStorage.clear() // eslint(no-restricted-properties)
  window.sessionStorage.clear() // eslint(no-restricted-properties)
  void window.indexedDB // eslint(no-restricted-properties)

  return (
    <div>
      <div dangerouslySetInnerHTML={{ __html: html }} />
      {/* react(no-danger) */}
      <a href="javascript:void(0)">Run</a>
      {/* react(jsx-no-script-url) */}
      <a href="https://example.com" target="_blank" rel="opener">External</a>
      {/* react(jsx-no-target-blank) */}
      <button type="button" onClick={() => run()} data-href={href} />
    </div>
  )
}
