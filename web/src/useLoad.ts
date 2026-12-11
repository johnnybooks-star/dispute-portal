import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'

export type Load<T> =
  | { state: 'loading' }
  | { state: 'failed'; message: string }
  | { state: 'ready'; data: T }

/**
 * Runs a request when the screen opens (and again when `key` changes), and exposes `reload` and `set` so a screen can
 * show the result of an action without fetching again.
 *
 * Each result is stored with the key and attempt it belongs to, and anything else counts as still loading. So the
 * state is derived rather than reset inside the effect, and a response that arrives after the screen moved on is
 * never shown.
 */
export function useLoad<T>(request: () => Promise<T>, key: string) {
  const [attempt, setAttempt] = useState(0)
  const [result, setResult] = useState<{ token: string; load: Load<T> } | null>(null)
  const token = `${key}#${attempt}`

  // The latest request function, so a new function on every render does not fetch again.
  const latestRequest = useRef(request)
  useLayoutEffect(() => {
    latestRequest.current = request
  })

  useEffect(() => {
    let current = true
    latestRequest.current().then(
      (data) => current && setResult({ token, load: { state: 'ready', data } }),
      (error: unknown) =>
        current && setResult({ token, load: { state: 'failed', message: error instanceof Error ? error.message : String(error) } }),
    )
    return () => {
      current = false
    }
  }, [token])

  const reload = useCallback(() => setAttempt((n) => n + 1), [])
  const set = useCallback((data: T) => setResult({ token, load: { state: 'ready', data } }), [token])
  const load: Load<T> = result?.token === token ? result.load : { state: 'loading' }
  return { load, reload, set }
}
