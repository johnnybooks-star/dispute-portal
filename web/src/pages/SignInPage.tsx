import { signInUrl } from '../session.ts'
import { AppShell } from '../components/AppShell.tsx'
import styles from '../components/ui.module.css'

/** Shown when sign-in is on and nobody is signed in. Signing in happens at the bank's identity provider. */
export function SignInPage() {
  return (
    <AppShell title="Dispute Portal">
      <section className={styles.stack} aria-labelledby="sign-in-title">
        <h2 id="sign-in-title" className={styles.pageTitle}>
          Please sign in
        </h2>
        <p>Sign in to see your transactions and disputes. You'll come back here afterwards.</p>
        <a className={styles.button} href={signInUrl()}>
          Sign in
        </a>
      </section>
    </AppShell>
  )
}
