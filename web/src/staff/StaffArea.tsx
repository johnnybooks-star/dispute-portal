import { useEffect } from 'react'
import { AppShell } from '../components/AppShell.tsx'
import styles from '../components/ui.module.css'
import { href, type Route } from '../router.ts'
import type { Session } from '../session.ts'
import { choosePersona, type Persona, personas, usePersona } from './persona.ts'
import { StaffCasePage } from './StaffCase.tsx'
import { StaffQueuePage } from './StaffQueue.tsx'
import staff from './staff.module.css'

/**
 * The staff workbench, loaded as its own chunk so clients never download it. It asks which fictional member of staff
 * the demo should act as, then shows the work queue or one case.
 */
export default function StaffArea({ route, session }: { route: Extract<Route, { page: 'staff' | 'staff-case' }>; session: Session }) {
  const picked = usePersona()

  // With sign-in, the identity provider says who this is and their role; the persona picker is only for the demo.
  const signedIn = session.mode === 'signIn' && session.signedIn ? session : null
  const persona: Persona | null = signedIn
    ? signedIn.kind === 'staff'
      ? { key: 'signed-in', name: signedIn.firstName ?? 'Colleague', role: signedIn.role === 'Supervisor' ? 'Supervisor' : 'Agent', about: '' }
      : null
    : picked

  useEffect(() => {
    document.title = `${route.page === 'staff' ? 'Work queue' : 'Case'} - Staff workbench (demo)`
  }, [route.page])

  return (
    <AppShell title="Dispute Portal - staff workbench" wide>
      <div className={styles.row} style={{ marginBottom: 'var(--space-6)' }}>
        {signedIn && persona ? (
          <p className={styles.muted} style={{ margin: 0 }}>
            Signed in as {persona.name} ({persona.role === 'Supervisor' ? 'supervisor' : 'consultant'}).{' '}
            <a href={signedIn.signOutUrl}>Sign out</a>
          </p>
        ) : persona ? (
          <p className={styles.muted} style={{ margin: 0 }}>
            Signed in as {persona.name} ({persona.role === 'Supervisor' ? 'supervisor' : 'consultant'}, demo).{' '}
            <button type="button" className={styles.secondary} onClick={() => choosePersona(null)}>
              Switch person
            </button>
          </p>
        ) : (
          <span />
        )}
        <a href={href.transactions()}>Back to the client view</a>
      </div>

      {signedIn && persona === null ? (
        <p>The workbench is for staff. You're signed in as a client.</p>
      ) : persona === null ? (
        <PersonaPicker />
      ) : route.page === 'staff' ? (
        <StaffQueuePage persona={persona} />
      ) : (
        <StaffCasePage id={route.id} persona={persona} />
      )}
    </AppShell>
  )
}

function PersonaPicker() {
  return (
    <section className={styles.stack} aria-labelledby="persona-title">
      <h2 id="persona-title" className={styles.pageTitle}>
        Who are you working as?
      </h2>
      <p className={styles.muted}>
        The demo has no staff sign-in yet, so pick one of three fictional people. Each one only sees and does what their
        role allows, and the rules are enforced by the API, not by this screen.
      </p>
      <div className={staff.personas}>
        {personas.map((p) => (
          <button key={p.key} type="button" className={staff.persona} onClick={() => choosePersona(p)}>
            <strong>{p.name}</strong>
            <br />
            <span className={styles.muted}>{p.about}</span>
          </button>
        ))}
      </div>
    </section>
  )
}
