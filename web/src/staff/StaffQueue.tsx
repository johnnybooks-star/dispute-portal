import { useState } from 'react'
import { ApiError } from '../api.ts'
import { StatusChip, UrgentChip } from '../components/Chips.tsx'
import { LoadFailed, Loading, Problems } from '../components/Feedback.tsx'
import styles from '../components/ui.module.css'
import { day, money } from '../format.ts'
import { href, navigate } from '../router.ts'
import { useLoad } from '../useLoad.ts'
import type { Persona } from './persona.ts'
import { slaLabel, staffApi, type StaffCaseSummary } from './staffApi.ts'
import staff from './staff.module.css'

/**
 * The work queue. A consultant takes the next case with one button, so the most urgent case is always worked first
 * and two people can never take the same one; they can also open any case to look at it.
 */
export function StaffQueuePage({ persona }: { persona: Persona }) {
  const { load, reload } = useLoad(() => staffApi.work().then((r) => r.data), `work-${persona.key}`)
  const [problem, setProblem] = useState<ApiError | null>(null)
  const [busy, setBusy] = useState(false)

  if (load.state === 'loading') return <Loading />
  if (load.state === 'failed') return <LoadFailed title="We couldn't load the work queue" message={load.message} onRetry={reload} />

  const work = load.data

  async function claimNext() {
    setBusy(true)
    setProblem(null)
    try {
      const claimed = await staffApi.claimNext()
      navigate(href.staffCase(claimed.data.summary.id))
    } catch (error) {
      setProblem(error instanceof ApiError ? error : new ApiError(0, {}))
      reload()
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className={styles.stack}>
      <div className={styles.row}>
        <h2 className={styles.pageTitle}>Work queue</h2>
        <button type="button" className={styles.button} disabled={busy || work.unassigned.length === 0} onClick={claimNext}>
          Take the next case
        </button>
      </div>
      {problem && <Problems message={problem.message} violations={problem.violations} title={problem.message} />}

      <div className={staff.queues}>
        {persona.role === 'Supervisor' && (
          <Queue title="Credits to approve" empty="No credits are waiting for approval." cases={work.approvals} />
        )}
        <Queue title="My cases" empty="You have no open cases. Take the next one when you're ready." cases={work.mine} />
        <Queue title="Waiting to be picked up" empty="There are no cases waiting. Well done." cases={work.unassigned} />
        <Queue title="Waiting on clients" empty="No questions are waiting for an answer." cases={work.waitingOnClients} />
      </div>
    </div>
  )
}

/** The most cases the API returns per list (StaffDisputes.QueueLimit). */
const listLimit = 50

function Queue({ title, empty, cases }: { title: string; empty: string; cases: StaffCaseSummary[] }) {
  const id = `queue-${title.replace(/\W+/g, '-').toLowerCase()}`
  return (
    <section className={styles.stack} aria-labelledby={id}>
      <h3 id={id} className={styles.sectionTitle}>
        {title} ({cases.length >= listLimit ? `${listLimit}+` : cases.length})
      </h3>
      {cases.length >= listLimit && <p className={styles.muted}>Showing the {listLimit} most urgent.</p>}
      {cases.length === 0 ? (
        <p className={styles.muted}>{empty}</p>
      ) : (
        <ul className={styles.list}>
          {cases.map((c) => (
            <li key={c.id}>
              <CaseLine summary={c} />
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}

function CaseLine({ summary: c }: { summary: StaffCaseSummary }) {
  return (
    <a className={staff.line} href={href.staffCase(c.id)}>
      <span className={styles.row}>
        <strong>{c.merchant}</strong>
        <span className={styles.amount}>{money(c.amountMinor)}</span>
      </span>
      <span className={styles.muted}>
        {c.reference} · {c.reasonLabel} · lodged {day(c.createdAt)}
        {c.assignedTo && ` · with ${c.assignedTo}`}
      </span>
      <span className={styles.row} style={{ justifyContent: 'flex-start', gap: 'var(--space-2)' }}>
        <StatusChip status={c.status} label={c.status.replace(/([a-z])([A-Z])/g, '$1 $2')} />
        <span className={`${styles.chip} ${staff.sla} ${staff[c.sla] ?? ''}`}>
          {slaLabel[c.sla]}: {day(c.slaDueAt)}
        </span>
        {c.urgent && <UrgentChip />}
      </span>
    </a>
  )
}
