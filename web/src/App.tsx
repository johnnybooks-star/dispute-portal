import { lazy, Suspense, useEffect, useRef } from 'react'
import { api } from './api.ts'
import { AppShell } from './components/AppShell.tsx'
import { LoadFailed, Loading } from './components/Common.tsx'
import { SignInPage } from './components/SignInPage.tsx'
import styles from './components/ui.module.css'
import { DisputeFormPage } from './pages/DisputeFormPage.tsx'
import { DisputePage } from './pages/DisputePage.tsx'
import { DisputesPage } from './pages/DisputesPage.tsx'
import { TransactionsPage } from './pages/TransactionsPage.tsx'
import { href, type Route, useRoute } from './router.ts'
import { type Session, useSession } from './session.ts'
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
  const { load: session, reload } = useSession()

  if (session.state === 'loading') return <Loading />
  if (session.state === 'failed') return <LoadFailed title="We couldn't start the app" message={session.message} onRetry={reload} />
  if (session.data.mode === 'signIn' && !session.data.signedIn) return <SignInPage />

  if (route.page === 'staff' || route.page === 'staff-case') {
    return (
      <Suspense fallback={<Loading />}>
        <StaffArea route={route} session={session.data} />
      </Suspense>
    )
  }

  return <ClientApp route={route} session={session.data} />
}

/** The client's side of the portal: their transactions and disputes. */
function ClientApp({ route, session }: { route: Exclude<Route, { page: 'staff' | 'staff-case' }>; session: Session }) {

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

  // A member of staff signed in for real has no transactions; send them to their workbench.
  if (session.mode === 'signIn' && session.signedIn && session.kind === 'staff') {
    return (
      <AppShell title="Dispute Portal">
        <p>
          You're signed in as staff. <a href={href.staff()}>Open the staff workbench</a>
        </p>
      </AppShell>
    )
  }

  return (
    <AppShell title="Dispute Portal">
      {profile.state === 'ready' && session.mode === 'demo' && (
        <p className={styles.muted}>
          Signed in as {profile.data.firstName} (demo client). <a href={href.staff()}>Open the staff workbench</a>
        </p>
      )}
      {profile.state === 'ready' && session.mode === 'signIn' && session.signedIn && (
        <p className={styles.muted}>
          Signed in as {profile.data.firstName}. <a href={session.signOutUrl}>Sign out</a>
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
