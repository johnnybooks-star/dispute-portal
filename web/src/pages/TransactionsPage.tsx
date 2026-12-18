import { api, type Transaction } from '../api.ts'
import { LoadFailed, Loading } from '../components/Feedback.tsx'
import { WithPhoneLinks } from '../components/PhoneLinks.tsx'
import styles from '../components/ui.module.css'
import { day, money } from '../format.ts'
import { href } from '../router.ts'
import { useLoad } from '../useLoad.ts'

/** The client's recent transactions, each showing whether it can be disputed and, if not, why. */
export function TransactionsPage() {
  const { load, reload } = useLoad(() => api.transactions().then((r) => r.data), 'transactions')

  return (
    <section className={styles.stack} aria-labelledby="transactions-title">
      <h2 id="transactions-title" className={styles.pageTitle}>
        Transactions
      </h2>
      <p className={styles.muted}>Does something look wrong? Choose Dispute next to the transaction and we'll look into it.</p>

      {load.state === 'loading' && <Loading />}
      {load.state === 'failed' && <LoadFailed title="We couldn't load your transactions" message={load.message} onRetry={reload} />}
      {load.state === 'ready' && (
        <ul className={styles.list}>
          {load.data.map((t) => (
            <li key={t.id} className={styles.card}>
              <TransactionRow transaction={t} />
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}

const channelNames: Record<Transaction['channel'], string> = {
  Card: 'Card',
  Eft: 'EFT',
  DebitOrder: 'Debit order',
  Atm: 'ATM',
  InternalTransfer: 'Transfer',
}

function TransactionRow({ transaction: t }: { transaction: Transaction }) {
  const credit = t.direction === 'Credit'

  return (
    <div className={styles.stack}>
      <div className={styles.row}>
        <div>
          <strong>{t.description}</strong>
          <div className={styles.muted}>
            {day(t.occurredAt)} · {channelNames[t.channel]}
            {t.cardLast4 && ` ending ${t.cardLast4}`}
            {t.status === 'Pending' && ' · Pending'}
          </div>
        </div>
        <span className={`${styles.amount} ${credit ? styles.credit : ''}`}>
          {credit ? '+' : '-'}
          {money(t.amountMinor)}
        </span>
      </div>

      {t.openDispute ? (
        <a href={href.dispute(t.openDispute.id)}>Disputed: view {t.openDispute.reference}</a>
      ) : t.canDispute ? (
        <div className={styles.row}>
          {t.disputeBy && <span className={styles.muted}>Dispute by {day(t.disputeBy)}</span>}
          <a className={styles.secondary} href={href.disputeForm(t.id)} aria-label={`Dispute ${t.description}, ${money(t.amountMinor)}`}>
            Dispute
          </a>
        </div>
      ) : (
        t.direction === 'Debit' && t.blockers[0] && <p className={styles.muted}>
          <WithPhoneLinks text={t.blockers[0].message} />
        </p>
      )}
    </div>
  )
}
