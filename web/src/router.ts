import { useSyncExternalStore } from 'react'

// A small hash router: the app has four screens, so a routing library would add more than it saves. Hash routes also
// survive a refresh without any server configuration.

export type Route =
  | { page: 'transactions' }
  | { page: 'dispute-form'; transactionId: string }
  | { page: 'disputes'; view: 'active' | 'history' }
  | { page: 'dispute'; id: string }

export function parse(hash: string): Route {
  const [, page, value] = hash.replace(/^#/, '').split('/')
  switch (page) {
    case 'dispute-form':
      return value ? { page: 'dispute-form', transactionId: decodeURIComponent(value) } : { page: 'transactions' }
    case 'disputes':
      return value === 'history' ? { page: 'disputes', view: 'history' } : { page: 'disputes', view: 'active' }
    case 'dispute':
      return value ? { page: 'dispute', id: decodeURIComponent(value) } : { page: 'disputes', view: 'active' }
    default:
      return { page: 'transactions' }
  }
}

export const href = {
  transactions: () => '#/transactions',
  disputeForm: (transactionId: string) => `#/dispute-form/${encodeURIComponent(transactionId)}`,
  disputes: (view: 'active' | 'history' = 'active') => `#/disputes/${view}`,
  dispute: (id: string) => `#/dispute/${encodeURIComponent(id)}`,
}

export function navigate(to: string) {
  window.location.hash = to
}

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange)
  return () => window.removeEventListener('hashchange', onChange)
}

export function useRoute(): Route {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash)
  return parse(hash)
}
