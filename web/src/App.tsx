import { api } from './api.ts'
import { AppShell } from './components/AppShell.tsx'
import styles from './components/ui.module.css'
import { DisputeFormPage } from './pages/DisputeFormPage.tsx'
import { DisputePage } from './pages/DisputePage.tsx'
import { DisputesPage } from './pages/DisputesPage.tsx'
import { TransactionsPage } from './pages/TransactionsPage.tsx'
import { href, useRoute } from './router.ts'
import { useLoad } from './useLoad.ts'

export default function App() {
  const route = useRoute()
  const { load: profile } = useLoad(() => api.profile().then((r) => r.data), 'profile')
  const inDisputes = route.page === 'disputes' || route.page === 'dispute'

  return (
    <AppShell title="Dispute Portal">
      {profile.state === 'ready' && <p className={styles.muted}>Signed in as {profile.data.firstName} (demo client)</p>}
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
