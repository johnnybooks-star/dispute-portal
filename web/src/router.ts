import { useSyncExternalStore } from 'react'

// A small hash router: the app has six screens, so a routing library would add more than it saves. Hash routes also
// survive a refresh without any server configuration.

export type Route =
  | { page: 'transactions' }
  | { page: 'dispute-form'; transactionId: string }
  | { page: 'disputes'; view: 'active' | 'history' }
  | { page: 'dispute'; id: string }
  | { page: 'staff' }
  | { page: 'staff-case'; id: string }

export function parse(hash: string): Route {
  const [, page, raw, rest] = hash.replace(/^#/, '').split('/')
  const value = decode(raw)
  switch (page) {
    case 'staff': {
      const id = raw === 'case' ? decode(rest) : undefined
      return id ? { page: 'staff-case', id } : { page: 'staff' }
    }
    case 'dispute-form':
      return value ? { page: 'dispute-form', transactionId: value } : { page: 'transactions' }
    case 'disputes':
      return value === 'history' ? { page: 'disputes', view: 'history' } : { page: 'disputes', view: 'active' }
    case 'dispute':
      return value ? { page: 'dispute', id: value } : { page: 'disputes', view: 'active' }
    default:
      return { page: 'transactions' }
  }
}

/** A malformed address, such as a half-copied link, must open the default screen, not throw while rendering. */
function decode(value: string | undefined): string | undefined {
  if (value === undefined) return undefined
  try {
    return decodeURIComponent(value)
  } catch {
    return undefined
  }
}

export const href = {
  transactions: () => '#/transactions',
  disputeForm: (transactionId: string) => `#/dispute-form/${encodeURIComponent(transactionId)}`,
  disputes: (view: 'active' | 'history' = 'active') => `#/disputes/${view}`,
  dispute: (id: string) => `#/dispute/${encodeURIComponent(id)}`,
  staff: () => '#/staff',
  staffCase: (id: string) => `#/staff/case/${encodeURIComponent(id)}`,
}

export function navigate(to: string) {
  window.location.hash = to
}

// One message carried to the next screen, such as the confirmation after lodging. It lives in memory only: the
// cookie policy promises no browser storage, and a refreshed page doesn't need to repeat the confirmation.
let carried: string | null = null

/** Goes to a screen and shows a confirmation there once. */
export function navigateWithNotice(to: string, notice: string) {
  carried = notice
  navigate(to)
}

/** The confirmation carried to this screen, if any. Reading it clears it. */
export function takeNotice(): string | null {
  const notice = carried
  carried = null
  return notice
}

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange)
  return () => window.removeEventListener('hashchange', onChange)
}

export function useRoute(): Route {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash)
  return parse(hash)
}
