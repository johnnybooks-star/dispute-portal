import { lazy, Suspense, useEffect, useRef } from 'react'
import { api } from './api.ts'
import { AppShell } from './components/AppShell.tsx'
import { Loading } from './components/Common.tsx'
import styles from './components/ui.module.css'
import { DisputeFormPage } from './pages/DisputeFormPage.tsx'
import { DisputePage } from './pages/DisputePage.tsx'
import { DisputesPage } from './pages/DisputesPage.tsx'
import { TransactionsPage } from './pages/TransactionsPage.tsx'
import { href, type Route, useRoute } from './router.ts'
import { useLoad } from './useLoad.ts'

// The staff workbench is its own chunk, so clients never download it.
const StaffArea = lazy(() => import('./staff/StaffArea.tsx'))

const titles = {
  transactions: 'Transactions',
  'dispute-form': 'Dispute a transaction',
  disputes: 'My disputes',
  dispute: 'Your dispute',
} as const

export default function App() {
  const route = useRoute()
  if (route.page === 'staff' || route.page === 'staff-case') {
    return (
      <Suspense fallback={<Loading />}>
        <StaffArea route={route} />
      </Suspense>
    )
  }

  return <ClientApp route={route} />
}

/** The client's side of the portal: their transactions and disputes. */
function ClientApp({ route }: { route: Exclude<Route, { page: 'staff' | 'staff-case' }> }) {

  // Each screen change updates the browser title and moves focus to the main content, so screen reader users hear
  // that the screen changed and keyboard users start from the top of it. The first screen keeps the browser's focus.
  const screen = JSON.stringify(route)
  const first = useRef(true)
  useEffect(() => {
    document.title = `${titles[route.page]} - Dispute Portal (demo)`
    if (first.current) {
      first.current = false
      return
    }
    document.getElementById('main')?.focus()
  }, [screen, route.page])

  const { load: profile } = useLoad(() => api.profile().then((r) => r.data), 'profile')
  const inDisputes = route.page === 'disputes' || route.page === 'dispute'

  return (
    <AppShell title="Dispute Portal">
      {profile.state === 'ready' && (
        <p className={styles.muted}>
          Signed in as {profile.data.firstName} (demo client). <a href={href.staff()}>Open the staff workbench</a>
        </p>
      )}
      <nav className={styles.tabs} aria-label="Main" style={{ marginBottom: 'var(--space-6)' }}>
        <a className={styles.tab} href={href.transactions()} aria-current={inDisputes ? undefined : 'page'}>
          Transactions
        </a>
        <a className={styles.tab} href={href.disputes()} aria-current={inDisputes ? 'page' : undefined}>
          My disputes
        </a>
      </nav>

      {route.page === 'transactions' && <TransactionsPage />}
      {route.page === 'dispute-form' && <DisputeFormPage transactionId={route.transactionId} />}
      {route.page === 'disputes' && <DisputesPage view={route.view} />}
      {route.page === 'dispute' && <DisputePage id={route.id} />}
    </AppShell>
  )
}
