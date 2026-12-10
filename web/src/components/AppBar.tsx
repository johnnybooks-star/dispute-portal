import styles from './AppBar.module.css'

interface AppBarProps {
  /** Page or product title shown in the bar. */
  title: string
}

/** Navy application bar with the thin red brand accent underneath. */
export function AppBar({ title }: AppBarProps) {
  return (
    <>
      <header className={styles.bar}>
        <h1 className={styles.title}>{title}</h1>
      </header>
      {/* Decorative only, so hidden from screen readers. */}
      <div className={styles.accent} aria-hidden="true" />
    </>
  )
}
