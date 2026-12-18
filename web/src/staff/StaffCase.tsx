import { type FormEvent, type ReactNode, useState } from 'react'
import { ApiError } from '../api.ts'
import { StatusChip, UrgentChip } from '../components/Chips.tsx'
import { LoadFailed, Loading, Notice, Problems } from '../components/Feedback.tsx'
import styles from '../components/ui.module.css'
import { day, disputedAmount, fileSize, longDay, moment, money } from '../format.ts'
import { href } from '../router.ts'
import { useLoad } from '../useLoad.ts'
import type { Persona } from './persona.ts'
import { slaLabel, staffApi, type StaffChange, staffDocumentUrl } from './staffApi.ts'
import staff from './staff.module.css'

/** Words for the step names the API records, for the history panel. */
const words = (name: string) => name.replace(/([a-z])([A-Z])/g, '$1 $2').replace(/^./, (c) => c.toUpperCase())

/**
 * A recorded step's details as a person reads them: amounts in rand, times as dates, codes as words. The currency is
 * left out, because every amount is shown in rand already.
 */
function readable(data: Record<string, string>): [string, string][] {
  return Object.entries(data)
    .filter(([key]) => key.toLowerCase() !== 'currency')
    .map(([key, value]) => {
      const label = words(key.replace(/Minor$/, '')).replace(/\bSla\b/, 'SLA')
      if (/Minor$/.test(key) && /^-?\d+$/.test(value)) return [label, money(Number(value))]
      if (/(At|Date)$/.test(key) && !Number.isNaN(Date.parse(value))) return [label, longDay(value)]
      if (/^[A-Z][a-z]+(?:[A-Z][a-z]+)+$/.test(value)) return [label, words(value).toLowerCase().replace(/^./, (c) => c.toUpperCase())]
      return [label, value]
    })
}

/**
 * One case, laid out the way a consultant works it: what the client said and the facts on the left, everything that
 * has happened in the middle, and the decision on the right. The buttons shown come from the API's view of what this
 * person may do now; the API checks every action again when it arrives.
 */
export function StaffCasePage({ id, persona }: { id: string; persona: Persona }) {
  const { load, reload, set } = useLoad(() => staffApi.case(id), `case-${id}-${persona.key}`)
  const [problem, setProblem] = useState<ApiError | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  // Text being typed is kept here, so a reload after someone else changed the case doesn't lose a long explanation.
  const [drafts, setDrafts] = useState<Record<string, string>>({})
  const draft = (name: string) => ({
    value: drafts[name] ?? '',
    onChange: (text: string) => setDrafts((d) => ({ ...d, [name]: text })),
  })

  if (load.state === 'loading') return <Loading />
  if (load.state === 'failed') return <LoadFailed title="We couldn't load this case" message={load.message} onRetry={reload} />

  const { data: c, etag } = load.data
  const { summary, actions } = c

  async function act(change: StaffChange, done: string, sent: string[] = []) {
    setBusy(true)
    setProblem(null)
    setNotice(null)
    try {
      set(await change(etag))
      setDrafts((d) => Object.fromEntries(Object.entries(d).filter(([k]) => !sent.includes(k))))
      setNotice(done)
    } catch (error) {
      const failure = error instanceof ApiError ? error : new ApiError(0, {})
      setProblem(failure)
      if (failure.status === 412 || failure.status === 409) reload()
    } finally {
      setBusy(false)
    }
  }

  const nothingToDo =
    !actions.canClaim &&
    !actions.canRequestInformation &&
    !actions.canDecide &&
    !actions.canChangeResolutionDate &&
    !actions.canCompleteResolution &&
    !actions.canApproveCredit

  return (
    <article className={styles.stack} aria-labelledby="case-title">
      <a href={href.staff()}>Back to the work queue</a>
      <header className={styles.row}>
        <h2 id="case-title" className={styles.pageTitle}>
          {summary.reference}: {summary.merchant}
        </h2>
        <span>
          <StatusChip status={summary.status} label={words(summary.status)} />{' '}
          <span className={`${styles.chip} ${staff.sla} ${staff[summary.sla] ?? ''}`}>
            {slaLabel[summary.sla]}: {day(summary.slaDueAt)}
          </span>{' '}
          {summary.urgent && <UrgentChip />}
        </span>
      </header>

      {notice && <Notice>{notice}</Notice>}
      {problem && <Problems message={problem.message} violations={problem.violations} title={problem.violations.length ? undefined : problem.message} />}

      <div className={staff.caseLayout}>
        <section className={styles.stack} aria-labelledby="facts-title">
          <h3 id="facts-title" className={styles.sectionTitle}>
            The case
          </h3>
          <div className={styles.card}>
            <p className={styles.muted}>In the client's words</p>
            <p style={{ whiteSpace: 'pre-wrap' }}>{c.description}</p>
          </div>
          <dl className={`${styles.card} ${staff.facts}`}>
            <dt>Reason</dt>
            <dd>{summary.reasonLabel}</dd>
            <dt>Disputed</dt>
            <dd>{disputedAmount(summary.amountMinor, c.transactionAmountMinor)}</dd>
            <dt>Paid on</dt>
            <dd>{longDay(c.transaction.occurredAt)}</dd>
            <dt>Paid by</dt>
            <dd>
              {words(c.transaction.channel)}
              {c.transaction.cardLast4 && `, card ending ${c.transaction.cardLast4}`}
            </dd>
            <dt>Transaction</dt>
            <dd>{c.transaction.id}</dd>
            <dt>Lodged</dt>
            <dd>{moment(summary.createdAt)}</dd>
            <dt>Working on it</dt>
            <dd>{summary.assignedTo ?? 'Nobody yet'}</dd>
          </dl>
          <div className={styles.card}>
            <p className={styles.muted}>The client's other payments to {summary.merchant}</p>
            {c.sameMerchant === null ? (
              <p>We couldn't load these just now. Refresh the case in a minute to see them.</p>
            ) : c.sameMerchant.length === 0 ? (
              <p>None in the last 180 days.</p>
            ) : (
              <ul>
                {c.sameMerchant.map((t) => (
                  <li key={t.id}>
                    {day(t.occurredAt)}: {money(t.amountMinor)} ({t.id}
                    {t.status === 'Pending' ? ', pending' : ''})
                  </li>
                ))}
              </ul>
            )}
          </div>
        </section>

        {c.documents.length > 0 && (
          <section className={styles.stack} aria-labelledby="documents-title">
            <h3 id="documents-title" className={styles.sectionTitle}>
              Client's documents
            </h3>
            <ul className={`${styles.card} ${styles.stack}`} style={{ listStyle: 'none', margin: 0 }}>
              {c.documents.map((d) => (
                <li key={d.id}>
                  <a href={staffDocumentUrl(c.summary.id, d.id)} download={d.fileName}>
                    {d.fileName}
                  </a>{' '}
                  <span className={staff.internal}>
                    {fileSize(d.sizeBytes)} · {moment(d.addedAt)}
                    {!d.scanned && ' · Not checked for malware'}
                  </span>
                </li>
              ))}
            </ul>
          </section>
        )}

        <section className={styles.stack} aria-labelledby="history-title">
          <h3 id="history-title" className={styles.sectionTitle}>
            History
          </h3>
          <ol className={styles.timeline}>
            {c.timeline.map((e) => (
              <li key={e.sequence} className={styles.event}>
                <strong>{e.clientTitle || words(e.type)}</strong>
                <div className={staff.internal}>
                  {moment(e.at)} · {e.by} · {words(e.type)}
                </div>
                {Object.keys(e.data).length > 0 && (
                  <dl className={styles.details}>
                    {readable(e.data).map(([key, value]) => (
                      <div key={key}>
                        <dt>{words(key)}</dt>
                        <dd>{value}</dd>
                      </div>
                    ))}
                  </dl>
                )}
              </li>
            ))}
          </ol>
        </section>

        <section className={`${styles.stack} ${staff.decision}`} aria-labelledby="decision-title">
          <h3 id="decision-title" className={styles.sectionTitle}>
            Decision
          </h3>
          {c.approvalNote && (actions.canDecide || summary.status === 'PendingApproval') && (
            <p className={styles.promise}>{c.approvalNote}</p>
          )}
          {actions.whyNot && <p className={`${styles.alert} ${styles.info}`}>{actions.whyNot}</p>}
          {nothingToDo && !actions.whyNot && <p className={styles.muted}>There's nothing for you to do on this case now.</p>}

          {actions.canClaim && (
            <button type="button" className={styles.button} disabled={busy} onClick={() => act(staffApi.claim(id), "It's yours. The client sees that someone is looking at it.")}>
              Work on this case
            </button>
          )}

          {actions.canApproveCredit && (
            <Panel title="Approve the credit">
              <p className={styles.muted} style={{ margin: 0 }}>
                {summary.assignedTo ?? 'A consultant'} upheld this dispute. Approving sends {money(summary.amountMinor)} back to the client.
              </p>
              <button type="button" className={styles.button} disabled={busy} onClick={() => act(staffApi.approve(id), 'Approved. The client is told the money is on its way back.')}>
                Approve the credit
              </button>
              <ExplainForm
                title="Or reject it"
                submitLabel="Reject the credit"
                busy={busy}
                reasons={draft('rejectReasons')}
                considered={draft('rejectConsidered')}
                onSubmit={(r, k) => act(staffApi.reject(id, r, k), 'Rejected. The client is told why, and how to appeal.', ['rejectReasons', 'rejectConsidered'])}
              />
            </Panel>
          )}

          {actions.canDecide && (
            <Panel title="Uphold">
              <p className={styles.muted} style={{ margin: 0 }}>
                The client gets {money(summary.amountMinor)} back.
                {actions.needsApproval ? ' A supervisor must approve it first.' : ''}
              </p>
              <button
                type="button"
                className={styles.button}
                disabled={busy}
                onClick={() =>
                  act(staffApi.uphold(id), actions.needsApproval ? 'Upheld. A supervisor will approve the credit.' : 'Upheld. The client is told the money is on its way back.')
                }
              >
                Uphold the dispute
              </button>
            </Panel>
          )}

          {actions.canRequestInformation && (
            <Panel title="Ask the client">
              <TextForm
                label="Your question, in plain words"
                submitLabel="Send question"
                busy={busy}
                {...draft('question')}
                onSubmit={(text) => act(staffApi.ask(id, text), "Sent. The client has 10 days to answer, and we'll remind them.", ['question'])}
              />
            </Panel>
          )}

          {actions.canDecide && (
            <Panel title="Decline">
              <ExplainForm
                submitLabel="Decline the dispute"
                busy={busy}
                reasons={draft('reasons')}
                considered={draft('considered')}
                onSubmit={(r, k) => act(staffApi.decline(id, r, k), 'Declined. The client is told why, and how to appeal.', ['reasons', 'considered'])}
              />
            </Panel>
          )}

          {actions.canChangeResolutionDate && (
            <Panel title="Move the resolution date">
              <DateForm busy={busy} reason={draft('dateReason')} onSubmit={(date, reason) => act(staffApi.moveDate(id, date, reason), 'The new date and your reason are on the client\'s timeline.', ['dateReason'])} />
            </Panel>
          )}

          {actions.canCompleteResolution && (
            <Panel title="Money returned">
              <p className={styles.muted} style={{ margin: 0 }}>
                Record how the money went back once it has. This closes the dispute.
              </p>
              <div className={styles.row}>
                <button type="button" className={styles.button} disabled={busy} onClick={() => act(staffApi.complete(id, 'Refunded'), 'Recorded and closed.')}>
                  Merchant refunded
                </button>
                <button type="button" className={styles.secondary} disabled={busy} onClick={() => act(staffApi.complete(id, 'Reversed'), 'Recorded and closed.')}>
                  We reversed it
                </button>
              </div>
            </Panel>
          )}
        </section>
      </div>
    </article>
  )
}

function Panel({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div className={`${styles.card} ${styles.stack}`}>
      <h4 style={{ margin: 0 }}>{title}</h4>
      {children}
    </div>
  )
}

type Draft = { value: string; onChange: (text: string) => void }

function TextForm({ label, submitLabel, busy, value, onChange, onSubmit }: { label: string; submitLabel: string; busy: boolean; onSubmit: (text: string) => void } & Draft) {
  const fieldId = `field-${submitLabel.replace(/\W+/g, '-').toLowerCase()}`
  return (
    <form
      className={styles.stack}
      onSubmit={(event: FormEvent) => {
        event.preventDefault()
        onSubmit(value)
      }}
    >
      <div className={styles.field}>
        <label htmlFor={fieldId}>{label}</label>
        <textarea id={fieldId} className={styles.input} rows={3} value={value} onChange={(e) => onChange(e.target.value)} />
      </div>
      <button type="submit" className={styles.secondary} disabled={busy}>
        {submitLabel}
      </button>
    </form>
  )
}

/** A decline or a rejected credit: the client must be told why, and what we considered, in words they can follow. */
function ExplainForm({ title, submitLabel, busy, reasons, considered, onSubmit }: {
  title?: string
  submitLabel: string
  busy: boolean
  reasons: Draft
  considered: Draft
  onSubmit: (reasons: string, considered: string) => void
}) {
  const prefix = submitLabel.replace(/\W+/g, '-').toLowerCase()
  return (
    <form
      className={styles.stack}
      onSubmit={(event: FormEvent) => {
        event.preventDefault()
        onSubmit(reasons.value, considered.value)
      }}
    >
      {title && <p style={{ margin: 0, fontWeight: 600 }}>{title}</p>}
      <div className={styles.field}>
        <label htmlFor={`${prefix}-reasons`}>Why, for the client</label>
        <textarea id={`${prefix}-reasons`} className={styles.input} rows={3} value={reasons.value} onChange={(e) => reasons.onChange(e.target.value)} />
      </div>
      <div className={styles.field}>
        <label htmlFor={`${prefix}-considered`}>What we looked at</label>
        <textarea id={`${prefix}-considered`} className={styles.input} rows={2} value={considered.value} onChange={(e) => considered.onChange(e.target.value)} />
      </div>
      <button type="submit" className={styles.secondary} disabled={busy}>
        {submitLabel}
      </button>
    </form>
  )
}

function DateForm({ busy, reason, onSubmit }: { busy: boolean; reason: Draft; onSubmit: (date: string, reason: string) => void }) {
  const [date, setDate] = useState('')
  return (
    <form
      className={styles.stack}
      onSubmit={(event: FormEvent) => {
        event.preventDefault()
        onSubmit(date, reason.value)
      }}
    >
      <div className={styles.field}>
        <label htmlFor="new-date">New date</label>
        <input id="new-date" type="date" className={styles.input} value={date} required onChange={(e) => setDate(e.target.value)} />
      </div>
      <div className={styles.field}>
        <label htmlFor="date-reason">Why, for the client</label>
        <textarea id="date-reason" className={styles.input} rows={2} value={reason.value} onChange={(e) => reason.onChange(e.target.value)} />
      </div>
      <button type="submit" className={styles.secondary} disabled={busy}>
        Move the date
      </button>
    </form>
  )
}
