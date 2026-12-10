import styles from './DemoBanner.module.css'

/**
 * Persistent notice that this is a demonstration with fictional data. It is rendered by AppShell on every screen and
 * must never be removed: the app uses Capitec's colours and must not be mistaken for a real Capitec product.
 */
export function DemoBanner() {
  return (
    <p className={styles.banner} role="note">
      Demo environment - fictional data - not a Capitec product
    </p>
  )
}
