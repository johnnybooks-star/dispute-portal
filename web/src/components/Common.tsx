import { type ReactNode, useEffect, useRef } from 'react'
import type { Blocker } from '../api.ts'
import styles from './ui.module.css'

/** A status as the client reads it: text first, colour as a second cue (see the status classes in the tokens). */
export function StatusChip({ status, label }: { status: string; label: string }) {
  return <span className={`${styles.chip} status--${status}`}>{label}</span>
}

export function UrgentChip() {
  return <span className={`${styles.chip} ${styles.urgent}`}>Urgent</span>
}

/** A message the screen reader announces as soon as it appears. */
export function Alert({ kind, title, children }: { kind: 'error' | 'info' | 'warning'; title?: string; children?: ReactNode }) {
  return (
    <div className={`${styles.alert} ${styles[kind]}`} role={kind === 'error' ? 'alert' : 'status'}>
      {title && <strong>{title}</strong>}
      {children && <div>{children}</div>}
    </div>
  )
}

/** Every reason the API gave for refusing a request, listed together so the client can fix them all at once. */
export function Problems({ message, violations }: { message: string; violations: Blocker[] }) {
  return (
    <Alert kind="error" title={violations.length > 0 ? 'Please check the following' : message}>
      {violations.length > 0 && (
        <ul>
          {violations.map((v) => (
            <li key={v.code}>{v.message}</li>
          ))}
        </ul>
      )}
    </Alert>
  )
}

/** A screen that couldn't load, with a way to try again without reloading the whole app. */
export function LoadFailed({ title, message, onRetry }: { title: string; message: string; onRetry: () => void }) {
  return (
    <Alert kind="error" title={title}>
      <p style={{ margin: 0 }}>{message}</p>
      <button type="button" className={styles.secondary} style={{ marginTop: 'var(--space-2)' }} onClick={onRetry}>
        Try again
      </button>
    </Alert>
  )
}

/**
 * Confirms that something the client did worked. It takes focus when it appears, so a screen reader announces it
 * and keyboard users carry on from it instead of from the top of the page.
 */
export function Notice({ children }: { children: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null)
  useEffect(() => ref.current?.focus(), [children])
  return (
    <div ref={ref} tabIndex={-1} className={`${styles.alert} ${styles.info}`} role="status">
      {children}
    </div>
  )
}

export function Loading() {
  return <p role="status">Loading...</p>
}
