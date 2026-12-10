import type { ReactNode } from 'react'
import { AppBar } from './AppBar.tsx'
import { DemoBanner } from './DemoBanner.tsx'
import styles from './AppShell.module.css'

interface AppShellProps {
  /** Title shown in the application bar. */
  title: string
  children: ReactNode
}

/**
 * Layout used by every customer screen: demo banner, application bar, a mobile-first content column and the footer.
 * Screens render inside it, so the banner and brand elements cannot be left out by accident.
 */
export function AppShell({ title, children }: AppShellProps) {
  return (
    <div className={styles.shell}>
      <a className={styles.skipLink} href="#main">
        Skip to content
      </a>
      <DemoBanner />
      <AppBar title={title} />

      <main id="main" className={styles.content}>
        {children}
      </main>

      <footer className={styles.footer}>
        Built by John-Sebastian Mphuthi for the Capitec Senior Full Stack Engineer assessment.
      </footer>
    </div>
  )
}
