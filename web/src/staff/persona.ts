import { useSyncExternalStore } from 'react'

// The member of staff the demo is acting as. Until sign-in is built, the demo lets anyone pick one of three fictional
// people; the gateway turns the choice into a staff identity for the API (see src/Gateway/DemoIdentity.cs). The
// choice lives in memory only, like everything else in this app, so a refresh asks again.

export type Persona = { key: string; name: string; role: 'Agent' | 'Supervisor'; about: string }

export const personas: Persona[] = [
  { key: 'lerato', name: 'Lerato', role: 'Agent', about: 'Consultant. Works the queue and decides cases.' },
  { key: 'sipho', name: 'Sipho', role: 'Agent', about: 'Consultant. Use him to see the four-eyes rules from a second desk.' },
  { key: 'johan', name: 'Johan', role: 'Supervisor', about: 'Supervisor. Approves large credits and can work cases.' },
]

let current: Persona | null = null
const listeners = new Set<() => void>()

export function choosePersona(persona: Persona | null) {
  current = persona
  listeners.forEach((listener) => listener())
}

export function usePersona(): Persona | null {
  return useSyncExternalStore(
    (onChange) => {
      listeners.add(onChange)
      return () => listeners.delete(onChange)
    },
    () => current,
  )
}

/** The header the gateway reads to sign the demo in as the chosen person. Empty until someone is chosen. */
export function personaHeader(): Record<string, string> {
  return current ? { 'X-Demo-Persona': current.key } : {}
}
