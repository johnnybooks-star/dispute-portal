import { useLoad } from './useLoad.ts'

// Who is using the app. In the demo the gateway signs everyone in as fictional people and there is nothing to ask;
// with sign-in, the gateway holds the session and tells the app who is signed in. The app never sees a token.

export type Session =
  | { mode: 'demo' }
  | { mode: 'signIn'; signedIn: false }
  | { mode: 'signIn'; signedIn: true; firstName: string | null; kind: 'client' | 'staff'; role: string | null; signOutUrl: string }

async function loadSession(): Promise<Session> {
  const response = await fetch('/auth/me', { headers: { Accept: 'application/json' } })
  if (!response.ok) throw new Error("We couldn't check whether you're signed in. Please try again.")
  return (await response.json()) as Session
}

export function useSession() {
  return useLoad(loadSession, 'session')
}

/** Where to start signing in, coming back to the screen the person was on. */
export function signInUrl(): string {
  return `/auth/login?returnUrl=${encodeURIComponent(`/${window.location.hash}`)}`
}
