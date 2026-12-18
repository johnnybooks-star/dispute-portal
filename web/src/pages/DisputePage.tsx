import { type FormEvent, useState } from 'react'
import { ApiError, api, type Dispute, documentRules, documentUrl, type Versioned } from '../api.ts'
import { StatusChip, UrgentChip } from '../components/Chips.tsx'
import { LoadFailed, Loading, Notice, Problems } from '../components/Feedback.tsx'
import styles from '../components/ui.module.css'
import { beingWorkedOn, day, disputedAmount, fileSize, longDay, moment } from '../format.ts'
import { href, takeNotice } from '../router.ts'
import { useLoad } from '../useLoad.ts'

/** One dispute: where it stands, what the client can do now, and everything that has happened, in order. */
export function DisputePage({ id }: { id: string }) {
  const { load, reload, set } = useLoad(() => api.dispute(id), `dispute-${id}`)
  const [problem, setProblem] = useState<ApiError | null>(null)
  const [busy, setBusy] = useState(false)

  // What just worked, said back to the client: the lodging that brought them here, then each action they take. They
  // stack instead of replacing each other, so adding a document never hides the confirmation that the dispute was lodged.
  const [notices, setNotices] = useState<string[]>(() => {
    const carried = takeNotice()
    return carried ? [carried] : []
  })

  // What the client is typing for an answer or an appeal. Kept here, not in the form, because the form disappears
  // while the page reloads after a stale-version refusal, and a long appeal must not be lost with it.
  const [drafts, setDrafts] = useState<Record<string, string>>({})
  const draft = (name: string) => ({ value: drafts[name] ?? '', onChange: (text: string) => setDrafts((d) => ({ ...d, [name]: text })) })

  if (load.state === 'loading') return <Loading />
  if (load.state === 'failed') return <LoadFailed title="We couldn't load this dispute" message={load.message} onRetry={reload} />

  const { data: dispute, etag } = load.data
  const { summary, actions } = dispute
  const open = summary.status !== 'Withdrawn' && summary.status !== 'Closed'

  /**
   * Runs a change against the version on screen. If the dispute changed meanwhile (412), or the step no longer fits
   * where it is (409), shows the latest version instead; any text being typed is kept.
   */
  async function act(change: (etag: string) => Promise<Versioned<Dispute>>, done: string, sent?: string) {
    setBusy(true)
    setProblem(null)
    try {
      set(await change(etag))
      if (sent) setDrafts((d) => ({ ...d, [sent]: '' }))
      setNotices((all) => [...all.slice(-3), done])
    } catch (error) {
      const failure = error instanceof ApiError ? error : new ApiError(0, {})
      setProblem(failure)
      if (failure.status === 412 || failure.status === 409) reload()
    } finally {
      setBusy(false)
    }
  }

  return (
    <article className={styles.stack} aria-labelledby="dispute-title">
      <a href={href.disputes(open ? 'active' : 'history')}>Back to my disputes</a>

      <header className={styles.card}>
        <div className={styles.row}>
          <h2 id="dispute-title" className={styles.sectionTitle}>
            {summary.merchant}
          </h2>
          <span className={styles.amount}>{disputedAmount(summary.amountMinor, summary.transactionAmountMinor)}</span>
        </div>
        <p className={styles.muted}>
          {summary.reference} · {summary.reasonLabel} · Transaction on {day(summary.transactionDate)}
        </p>
        <p>
          <StatusChip status={summary.status} label={summary.statusLabel} /> {summary.urgent && <UrgentChip />}
        </p>
      </header>

      {notices.map((text, index) => (
        <Notice key={`${index}-${text}`}>{text}</Notice>
      ))}
      {problem && <Problems message={problem.message} violations={problem.violations} />}

      {beingWorkedOn(summary.status) && <WhatWeHave dispute={dispute} />}

      {beingWorkedOn(summary.status) && (
        <div className={styles.promise}>
          We'll resolve this by <strong>{longDay(summary.resolutionDueAt)}</strong>. If that changes, we'll tell you why.
          {dispute.whyThisDate && (
            <details className={styles.why}>
              <summary>Why this date?</summary>
              <p>{dispute.whyThisDate}</p>
            </details>
          )}
        </div>
      )}
      {summary.status === 'Declined' && actions.appealBy && (
        <p className={styles.promise}>
          If you'd like us to look again, you can appeal until <strong>{longDay(actions.appealBy)}</strong>.
        </p>
      )}
      {summary.status === 'Upheld' && (
        <p className={styles.promise}>This was resolved in your favour. We'll let you know when the money is back in your account.</p>
      )}

      {actions.canAnswer && (
        <TextAction
          title="We have a question for you"
          intro={actions.question ?? ''}
          note={actions.answerBy ? `Please reply by ${longDay(actions.answerBy)}, so we can keep your dispute moving.` : undefined}
          label="Your answer"
          submitLabel="Send answer"
          busy={busy}
          {...draft('answer')}
          onSubmit={(text) => act((tag) => api.answer(id, tag, text), "Thank you, we've sent your answer. We'll carry on with your dispute.", 'answer')}
        />
      )}

      {actions.canAppeal && (
        <TextAction
          title="Ask us to look again"
          intro="If you disagree with our decision, you can appeal. Someone who wasn't involved in the decision will review everything again. You can appeal once."
          note={actions.appealBy ? `You can appeal until ${longDay(actions.appealBy)}.` : undefined}
          label="Tell us why you'd like us to look again"
          submitLabel="Send appeal"
          busy={busy}
          {...draft('appeal')}
          onSubmit={(text) => act((tag) => api.appeal(id, tag, text), "Thank you, we've received your appeal. Someone who wasn't involved before will review it.", 'appeal')}
        />
      )}

      {(dispute.documents.length > 0 || actions.canAddDocument) && (
        <Documents
          disputeId={id}
          dispute={dispute}
          busy={busy}
          onAdd={(file) => act((tag) => api.addDocument(id, tag, file), `We've added ${file.name} to your dispute.`)}
        />
      )}

      {(actions.canWithdraw || actions.canDeclareHardship || actions.canRemoveHardship) && (
        <section className={`${styles.card} ${styles.stack}`} aria-label="Other options">
          {actions.canDeclareHardship && (
            <p className={styles.muted} style={{ margin: 0 }}>
              If you can't cover essentials, like food, rent or transport, without this money, tell us and we'll deal with
              your dispute first. We only record that you told us, not your circumstances.
            </p>
          )}
          {actions.canDeclareHardship && (
            <button type="button" className={styles.secondary} disabled={busy} onClick={() => act((tag) => api.hardship(id, tag, true), "We've marked your dispute as urgent, so we'll deal with it first.")}>
              I can't cover essentials without this money
            </button>
          )}
          {actions.canRemoveHardship && (
            <button type="button" className={styles.secondary} disabled={busy} onClick={() => act((tag) => api.hardship(id, tag, false), 'Your dispute is no longer marked as urgent.')}>
              I no longer need this marked urgent
            </button>
          )}
          {actions.canWithdraw && <Withdraw busy={busy} onConfirm={() => act((tag) => api.withdraw(id, tag), 'Your dispute was withdrawn.')} />}
        </section>
      )}

      <section className={styles.stack} aria-labelledby="timeline-title">
        <h3 id="timeline-title" className={styles.sectionTitle}>
          Your dispute so far
        </h3>
        <div className={styles.card}>
          <p className={styles.muted}>What you told us</p>
          <p style={{ whiteSpace: 'pre-wrap' }}>{dispute.description}</p>
        </div>
        <ol className={styles.timeline}>
          {dispute.timeline.map((entry) => (
            <li key={`${entry.at}-${entry.type}`} className={styles.event}>
              <strong>{entry.title}</strong>
              <div className={styles.muted}>
                {moment(entry.at)} · {entry.by}
                {entry.channel !== 'Online' && entry.channel !== 'Workbench' && entry.channel !== 'Automated' && ` · ${channelName(entry.channel)}`}
              </div>
              {(entry.details.length > 0 || entry.resolutionDate) && (
                <dl className={styles.details}>
                  {entry.details.map((d) => (
                    <div key={d.label}>
                      <dt>{d.label}</dt>
                      <dd>{d.text}</dd>
                    </div>
                  ))}
                  {entry.resolutionDate && (
                    <div>
                      <dt>Resolution date</dt>
                      <dd>{longDay(entry.resolutionDate)}</dd>
                    </div>
                  )}
                </dl>
              )}
              {entry.nextSteps && (
                <div className={`${styles.alert} ${styles.info}`} style={{ marginTop: 'var(--space-2)' }}>
                  <strong>What happens next</strong>
                  <p style={{ margin: 0 }}>{entry.nextSteps}</p>
                </div>
              )}
            </li>
          ))}
        </ol>
      </section>
    </article>
  )
}

/**
 * A plain list of what the bank holds from the client so far, with a tick for each thing that has reached us, and
 * what happens next. It stays on the page for as long as the dispute is being worked on, so the client can always see
 * that their dispute and everything they sent is with us, long after the confirmation message has gone.
 */
function WhatWeHave({ dispute }: { dispute: Dispute }) {
  const { summary, documents } = dispute
  const sent = documents.length
  return (
    <section className={`${styles.card} ${styles.stack}`} aria-labelledby="what-we-have-title">
      <h3 id="what-we-have-title" className={styles.sectionTitle}>
        What we have from you
      </h3>
      <ul style={{ listStyle: 'none', padding: 0, margin: 0, display: 'grid', gap: 'var(--space-2)' }}>
        <li>
          <span aria-hidden="true">✓ </span>Your dispute, lodged on {longDay(summary.createdAt)} (reference {summary.reference})
        </li>
        <li>
          {sent > 0 ? (
            <>
              <span aria-hidden="true">✓ </span>
              {sent === 1 ? '1 supporting document' : `${sent} supporting documents`} sent with it
            </>
          ) : (
            <>No supporting documents yet. You can add some below.</>
          )}
        </li>
        {summary.urgent && (
          <li>
            <span aria-hidden="true">✓ </span>Marked as urgent, so a consultant deals with it first
          </li>
        )}
      </ul>
      <p className={styles.muted} style={{ margin: 0 }}>
        Next: a consultant checks your case. We'll update you here and by SMS, and tell you if anything is needed from you.
      </p>
    </section>
  )
}

/**
 * The client's supporting documents: what they've added, each a download, and a way to add another while they can.
 * The type and size are checked here first, so a wrong file is explained at once; the API checks again, and only the
 * API's checks count.
 */
function Documents(props: { disputeId: string; dispute: Dispute; busy: boolean; onAdd: (file: File) => Promise<void> }) {
  const { disputeId, dispute, busy, onAdd } = props
  const [file, setFile] = useState<File | null>(null)
  const [mistake, setMistake] = useState<string | null>(null)
  const [inputKey, setInputKey] = useState(0)

  function choose(chosen: File | null) {
    setMistake(null)
    setFile(null)
    if (!chosen) return
    if (!documentRules.types.includes(chosen.type)) {
      setMistake('Please choose a PDF, or a photo or screenshot as a JPEG or PNG.')
    } else if (chosen.size > documentRules.maxBytes) {
      setMistake(`That file is ${fileSize(chosen.size)}. Please choose one of up to 5 MB, or take a photo of the page.`)
    } else {
      setFile(chosen)
    }
  }

  async function add(event: FormEvent) {
    event.preventDefault()
    if (!file) return
    await onAdd(file)
    setFile(null)
    setInputKey((k) => k + 1)
  }

  return (
    <section className={`${styles.card} ${styles.stack}`} aria-labelledby="documents-title">
      <h3 id="documents-title" className={styles.sectionTitle}>
        Your documents
      </h3>
      {dispute.documents.length > 0 ? (
        <ul className={styles.stack} style={{ listStyle: 'none', padding: 0, margin: 0 }}>
          {dispute.documents.map((d) => (
            <li key={d.id}>
              <a href={documentUrl(disputeId, d.id)} download={d.fileName}>
                {d.fileName}
              </a>{' '}
              <span className={styles.muted}>
                {fileSize(d.sizeBytes)} · received {day(d.addedAt)}
              </span>
            </li>
          ))}
        </ul>
      ) : (
        <p className={styles.muted} style={{ margin: 0 }}>
          A receipt, a statement or a screenshot can help us decide sooner.
        </p>
      )}
      {dispute.actions.canAddDocument && (
        <form className={styles.stack} onSubmit={add}>
          <div className={styles.field}>
            <label htmlFor="document">Add a document (PDF, JPEG or PNG, up to 5 MB)</label>
            <input
              key={inputKey}
              id="document"
              type="file"
              accept={documentRules.accept}
              aria-describedby="document-hint"
              onChange={(e) => choose(e.target.files?.[0] ?? null)}
            />
            <p id="document-hint" className={styles.muted} style={{ margin: 0 }}>
              You can add {dispute.actions.documentsLeft} more. We keep documents securely for as long as the law requires.
            </p>
          </div>
          {mistake && (
            <p className={`${styles.alert} ${styles.error}`} role="alert">
              {mistake}
            </p>
          )}
          <button type="submit" className={styles.secondary} disabled={busy || !file}>
            Add document
          </button>
        </form>
      )}
    </section>
  )
}

function channelName(channel: string) {
  return channel === 'CallCentre' ? 'by phone' : channel === 'Branch' ? 'in a branch' : channel === 'Chat' ? 'in chat' : channel
}

/** A short form for an answer or an appeal. */
function TextAction(props: {
  title: string
  intro: string
  note?: string
  label: string
  submitLabel: string
  busy: boolean
  value: string
  onChange: (text: string) => void
  onSubmit: (text: string) => Promise<void>
}) {
  const text = props.value
  const setText = props.onChange
  const fieldId = props.submitLabel.replace(/\s/g, '-').toLowerCase()

  async function submit(event: FormEvent) {
    event.preventDefault()
    await props.onSubmit(text)
  }

  return (
    <form className={`${styles.card} ${styles.stack}`} onSubmit={submit}>
      <h3 className={styles.sectionTitle}>{props.title}</h3>
      <p>{props.intro}</p>
      {props.note && <p className={styles.muted}>{props.note}</p>}
      <div className={styles.field}>
        <label htmlFor={fieldId}>{props.label}</label>
        <textarea id={fieldId} className={styles.input} value={text} maxLength={2000} onChange={(e) => setText(e.target.value)} required />
      </div>
      <button type="submit" className={styles.button} disabled={props.busy || text.trim() === ''}>
        {props.submitLabel}
      </button>
    </form>
  )
}

/** Withdrawing needs a second, deliberate step, shown in the page rather than in a browser dialog. */
function Withdraw({ busy, onConfirm }: { busy: boolean; onConfirm: () => Promise<void> }) {
  const [confirming, setConfirming] = useState(false)

  if (!confirming) {
    return (
      <button type="button" className={styles.secondary} onClick={() => setConfirming(true)}>
        Withdraw this dispute
      </button>
    )
  }

  return (
    <div className={styles.stack} role="group" aria-label="Confirm withdrawal">
      <p>Are you sure you'd like to withdraw this dispute? If you change your mind, you can lodge it again while the transaction is still within the time limit.</p>
      <div className={styles.row}>
        <button type="button" className={styles.button} disabled={busy} onClick={onConfirm}>
          Yes, withdraw
        </button>
        <button type="button" className={styles.secondary} onClick={() => setConfirming(false)}>
          Keep my dispute
        </button>
      </div>
    </div>
  )
}
