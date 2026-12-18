import { type FormEvent, useEffect, useRef, useState } from 'react'
import { ApiError, api, type ReasonSuggestion, type SubmitRequest, type Transaction } from '../api.ts'
import { Alert, LoadFailed, Loading, Problems } from '../components/Feedback.tsx'
import styles from '../components/ui.module.css'
import { amountText, centsFrom, day, longDay, money } from '../format.ts'
import { href, navigateWithNotice } from '../router.ts'
import { useLoad } from '../useLoad.ts'

const maxDescription = 2000

/** Lodging a dispute: the reason, what happened, how much, and whether the client can't cover essentials. */
export function DisputeFormPage({ transactionId }: { transactionId: string }) {
  const { load, reload } = useLoad(
    () => api.transactions().then((r) => r.data.find((t) => t.id === transactionId) ?? null),
    `form-${transactionId}`,
  )

  if (load.state === 'loading') return <Loading />
  if (load.state === 'failed') return <LoadFailed title="We couldn't load this transaction" message={load.message} onRetry={reload} />
  if (!load.data) return <Alert kind="error" title="That transaction wasn't found on your accounts." />

  const t = load.data
  if (t.openDispute) {
    return (
      <Alert kind="info" title="This transaction is already disputed">
        <a href={href.dispute(t.openDispute.id)}>View {t.openDispute.reference}</a>
      </Alert>
    )
  }

  if (!t.canDispute) {
    return <Problems title="Why you can't dispute this online" message="This transaction can't be disputed online." violations={t.blockers} />
  }

  return <DisputeForm transaction={t} />
}

function DisputeForm({ transaction: t }: { transaction: Transaction }) {
  const [reason, setReason] = useState('')
  const [description, setDescription] = useState('')
  const [amount, setAmount] = useState(amountText(t.amountMinor))
  const [hardship, setHardship] = useState(false)
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<ApiError | null>(null)

  // One Idempotency-Key per request. Sending the same form again, for example after a dropped connection, reuses the
  // key, so the server returns the dispute the first attempt created instead of refusing a duplicate. Any change to
  // the form makes it a different request, which gets a new key.
  const attempt = useRef<{ request: string; key: string } | null>(null)

  // Before lodging, the API reads what the client wrote and may suggest a reason that fits it better. The client sees
  // the suggestion once for each reason and description; whatever they decide, pressing Lodge again lodges.
  const [suggestion, setSuggestion] = useState<ReasonSuggestion | null>(null)
  const checked = useRef<string | null>(null)
  const suggestionRef = useRef<HTMLDivElement>(null)
  useEffect(() => suggestionRef.current?.focus(), [suggestion])

  const cents = centsFrom(amount)
  const amountInvalid = cents === null || cents <= 0 || cents > t.amountMinor

  // What still needs doing, shown next to each field once the client presses Lodge, instead of a button that is
  // greyed out without saying why.
  const [tried, setTried] = useState(false)
  const missing = {
    reason: reason ? null : 'Please choose what went wrong.',
    description: description.trim() ? null : 'Please tell us a little about what happened.',
  }

  async function submit(event: FormEvent) {
    event.preventDefault()
    setTried(true)
    if (missing.reason || missing.description || amountInvalid) {
      const first = missing.reason ? 'input[name="reason"]' : missing.description ? '#description' : '#amount'
      document.querySelector<HTMLElement>(first)?.focus()
      return
    }
    setBusy(true)
    setProblem(null)

    const words = `${reason}\n${description}`
    if (checked.current !== words) {
      checked.current = words
      // The check only helps. If it fails, the dispute is lodged as the client chose.
      const found = await api.checkReason(t.id, reason, description).then((r) => r.data.suggestion, () => null)
      if (found && found.code !== reason) {
        setSuggestion(found)
        setBusy(false)
        return
      }
    }

    await lodge()
  }

  function chooseSuggestedReason() {
    if (suggestion) setReason(suggestion.code)
    setSuggestion(null)
  }

  async function keepMyChoice() {
    setSuggestion(null)
    setBusy(true)
    await lodge()
  }

  async function lodge() {
    const request: SubmitRequest = {
      transactionId: t.id,
      reason,
      description,
      amountMinor: cents === t.amountMinor ? null : cents,
      hardship,
    }
    const serialised = JSON.stringify(request)
    if (attempt.current?.request !== serialised) {
      attempt.current = { request: serialised, key: crypto.randomUUID() }
    }

    try {
      const { data } = await api.submit(request, attempt.current.key)
      navigateWithNotice(
        href.dispute(data.summary.id),
        `Thank you, we've received your dispute. Your reference is ${data.summary.reference}. We'll keep you updated here and by SMS.`,
      )
    } catch (error) {
      setProblem(error instanceof ApiError ? error : new ApiError(0, {}))
      setBusy(false)
    }
  }

  return (
    <form className={styles.stack} onSubmit={submit} noValidate aria-labelledby="form-title">
      <h2 id="form-title" className={styles.pageTitle}>
        Dispute a transaction
      </h2>

      <div className={styles.card}>
        <div className={styles.row}>
          <strong>{t.description}</strong>
          <span className={styles.amount}>{money(t.amountMinor)}</span>
        </div>
        <div className={styles.muted}>
          {day(t.occurredAt)}
          {t.disputeBy && ` · You can dispute this until ${longDay(t.disputeBy)}`}
        </div>
      </div>

      {problem && (
        <Problems message={problem.message} violations={problem.violations} />
      )}
      {problem?.existing && (
        <a href={href.dispute(problem.existing.id)}>View the open dispute {problem.existing.reference}</a>
      )}

      <fieldset className={styles.fieldset} aria-describedby={tried && missing.reason ? 'reason-error' : undefined}>
        <legend className={styles.sectionTitle}>What went wrong?</legend>
        {tried && missing.reason && (
          <span id="reason-error" className={styles.fieldError}>
            {missing.reason}
          </span>
        )}
        {t.reasons.map((r) => (
          <label key={r.code} className={styles.choice}>
            <input type="radio" name="reason" value={r.code} checked={reason === r.code} onChange={() => { setReason(r.code); setSuggestion(null) }} required />
            <span>{r.label}</span>
          </label>
        ))}
      </fieldset>

      {reason === 'AuthorisedPaymentScam' && (
        <Alert kind="warning" title="If you were tricked into paying, act quickly">
          <p>
            We'll ask the bank that received the money to send it back. The sooner we ask, the better the chance, but we
            can't promise to recover it. Don't pay anyone who offers to get your money back for a fee, and change your
            banking PIN and passwords if you shared them.
          </p>
        </Alert>
      )}

      {t.channel === 'DebitOrder' && (
        <Alert kind="info" title="How debit order disputes work">
          <p>
            We check the debit order against the mandate you signed. If the company had no valid mandate, or collected
            more than it should, the payment system can reverse it. A reversal isn't automatic, and we'll tell you the
            result by the date we give you.
          </p>
        </Alert>
      )}

      <div className={styles.field}>
        <label htmlFor="description">Tell us what happened</label>
        <textarea
          id="description"
          className={styles.input}
          value={description}
          maxLength={maxDescription}
          onChange={(e) => setDescription(e.target.value)}
          aria-describedby={tried && missing.description ? 'description-error description-hint' : 'description-hint'}
          aria-invalid={tried && missing.description ? true : undefined}
          required
        />
        {tried && missing.description && (
          <span id="description-error" className={styles.fieldError}>
            {missing.description}
          </span>
        )}
        <span id="description-hint" className={styles.muted}>
          {description.length} of {maxDescription} characters. For your safety, please don't include card numbers, PINs or passwords.
        </span>
      </div>

      <div className={styles.field}>
        <label htmlFor="amount">Amount you're disputing (R)</label>
        <input
          id="amount"
          className={styles.input}
          inputMode="decimal"
          value={amount}
          onChange={(e) => setAmount(e.target.value)}
          aria-invalid={amountInvalid}
          aria-describedby="amount-hint"
        />
        <span id="amount-hint" className={styles.muted}>
          {amountInvalid
            ? `Please enter an amount from ${money(1)} to ${money(t.amountMinor)}, for example 299,50.`
            : 'Change this if only part of the payment is wrong. You can type it as 299,50 or 299.50.'}
        </span>
      </div>

      <label className={styles.choice}>
        <input type="checkbox" checked={hardship} onChange={(e) => setHardship(e.target.checked)} />
        <span>
          I can't cover essentials, like food, rent or transport, without this money.
          <span className={styles.muted}> We'll deal with your dispute first. We only record that you told us, not your circumstances.</span>
        </span>
      </label>

      {suggestion && (
        <div ref={suggestionRef} tabIndex={-1} className={`${styles.alert} ${styles.info} ${styles.stack}`} role="status">
          <strong>Does this reason fit?</strong>
          <p style={{ margin: 0 }}>{suggestion.message}</p>
          <div className={styles.row}>
            <button type="button" className={styles.button} onClick={chooseSuggestedReason}>
              Use "{suggestion.label}"
            </button>
            <button type="button" className={styles.secondary} disabled={busy} onClick={keepMyChoice}>
              Keep my choice and lodge
            </button>
          </div>
        </div>
      )}

      <button type="submit" className={styles.button} disabled={busy}>
        {busy ? 'Sending...' : 'Lodge dispute'}
      </button>
      <a href={href.transactions()}>Cancel</a>
    </form>
  )
}
