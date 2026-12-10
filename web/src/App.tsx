import { AppShell } from './components/AppShell.tsx'
import styles from './App.module.css'

export default function App() {
  return (
    <AppShell title="Dispute Portal">
      <h2>Coming soon</h2>
      <p className={styles.intro}>
        View your transactions, dispute the ones that look wrong, and follow each dispute until it is resolved.
      </p>
    </AppShell>
  )
}
