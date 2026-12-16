import type { ReactNode } from 'react'
import { AppBar } from './AppBar.tsx'
import { DemoBanner } from './DemoBanner.tsx'
import styles from './AppShell.module.css'

interface AppShellProps {
  /** Title shown in the application bar. */
  title: string
  /** Use the full width of a desktop screen, for the staff workbench. Client screens stay mobile first. */
  wide?: boolean
  children: ReactNode
}

/**
 * Layout used by every screen: demo banner, application bar, a mobile-first content column and the footer.
 * Screens render inside it, so the banner and brand elements cannot be left out by accident.
 */
export function AppShell({ title, wide = false, children }: AppShellProps) {
  return (
    <div className={styles.shell}>
      {/* The app routes with the address hash, so the link moves focus itself instead of changing the hash. */}
      <a
        className={styles.skipLink}
        href="#main"
        onClick={(event) => {
          event.preventDefault()
          document.getElementById('main')?.focus()
        }}
      >
        Skip to content
      </a>
      <DemoBanner />
      <AppBar title={title} />

      <main id="main" className={wide ? `${styles.content} ${styles.wide}` : styles.content} tabIndex={-1}>
        {children}
      </main>

      <footer className={styles.footer}>
        Built by John-Sebastian Mphuthi for the Capitec Senior Full Stack Engineer assessment.
      </footer>
    </div>
  )
}
