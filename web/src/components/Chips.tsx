import styles from './ui.module.css'

/** A status as the client reads it: text first, colour as a second cue (see the status classes in the tokens). */
export function StatusChip({ status, label }: { status: string; label: string }) {
  return <span className={`${styles.chip} status--${status}`}>{label}</span>
}

/** Marks a dispute the client or a consultant has flagged to be dealt with first. */
export function UrgentChip() {
  return <span className={`${styles.chip} ${styles.urgent}`}>Urgent</span>
}
