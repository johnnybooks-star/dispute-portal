import { api } from '../api.ts'
import { StatusChip, UrgentChip } from '../components/Chips.tsx'
import { LoadFailed, Loading } from '../components/Feedback.tsx'
import styles from '../components/ui.module.css'
import { beingWorkedOn, day, disputedAmount, longDay } from '../format.ts'
import { href } from '../router.ts'
import { useLoad } from '../useLoad.ts'

/**
 * The client's disputes. Active shows everything still open, including a declined dispute that can still be appealed,
 * with the date it will be resolved by. History shows every dispute that has ended and how.
 */
export function DisputesPage({ view }: { view: 'active' | 'history' }) {
  const { load, reload } = useLoad(() => api.disputes(view).then((r) => r.data), `disputes-${view}`)

  return (
    <section className={styles.stack} aria-labelledby="disputes-title">
      <h2 id="disputes-title" className={styles.pageTitle}>
        My disputes
      </h2>

      <nav className={styles.tabs} aria-label="Which disputes">
        <a className={styles.tab} href={href.disputes('active')} aria-current={view === 'active' ? 'page' : undefined}>
          Active
        </a>
        <a className={styles.tab} href={href.disputes('history')} aria-current={view === 'history' ? 'page' : undefined}>
          History
        </a>
      </nav>

      {load.state === 'loading' && <Loading />}
      {load.state === 'failed' && <LoadFailed title="We couldn't load your disputes" message={load.message} onRetry={reload} />}
      {load.state === 'ready' && load.data.length === 0 && (
        <p className={styles.muted}>
          {view === 'active' ? 'You have no open disputes.' : 'No disputes have ended yet.'}{' '}
          <a href={href.transactions()}>See your transactions</a>
        </p>
      )}
      {load.state === 'ready' && load.data.length > 0 && (
        <ul className={styles.list}>
          {load.data.map((d) => (
            <li key={d.id} className={styles.card}>
              <a href={href.dispute(d.id)} className={styles.stack} style={{ color: 'inherit', textDecoration: 'none' }}>
                <div className={styles.row}>
                  <strong>{d.merchant}</strong>
                  <span className={styles.amount}>{disputedAmount(d.amountMinor, d.transactionAmountMinor)}</span>
                </div>
                <div className={styles.muted}>
                  {d.reference} · {d.reasonLabel}
                </div>
                <div className={styles.row}>
                  <span>
                    <StatusChip status={d.status} label={d.statusLabel} /> {d.urgent && <UrgentChip />}
                  </span>
                  <span className={styles.muted}>
                    {d.closedAt
                      ? `Ended ${day(d.closedAt)}`
                      : beingWorkedOn(d.status)
                        ? `Resolve by ${longDay(d.resolutionDueAt)}`
                        : 'Decision made'}
                  </span>
                </div>
              </a>
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}
