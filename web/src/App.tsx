import styles from './App.module.css'

/**
 * Application shell: demo banner, app bar, page content and footer.
 *
 * The demo banner must stay visible on every screen so the app can never be mistaken for a real Capitec product.
 */
export default function App() {
  return (
    <div className={styles.shell}>
      <p className={styles.demoBanner}>Demo environment - fictional data - not a Capitec product</p>

      <header className={styles.appBar}>
        <h1 className={styles.title}>Dispute Portal</h1>
      </header>
      {/* Thin red brand accent under the app bar; decorative, so hidden from screen readers. */}
      <div className={styles.accentStripe} aria-hidden="true" />

      <main className={styles.content}>
        <h2>Coming soon</h2>
        <p>View your transactions, dispute the ones that look wrong, and follow each dispute until it is resolved.</p>
      </main>

      <footer className={styles.footer}>
        Built by John-Sebastian Mphuthi for the Capitec Senior Full Stack Engineer assessment.
      </footer>
    </div>
  )
}
