import { send, type Versioned } from '../api.ts'
import { personaHeader } from './persona.ts'

// Typed client for the staff workbench API. Staff never see this through the client app: the gateway only signs in a
// member of staff on /api/v1/staff, and the API refuses those endpoints to anyone else.

export interface StaffCaseSummary {
  id: string
  reference: string
  merchant: string
  amountMinor: number
  reason: string
  reasonLabel: string
  status: string
  urgent: boolean
  slaDueAt: string
  sla: 'OnTrack' | 'AtRisk' | 'Breached'
  createdAt: string
  assignedTo: string | null
}

/** How the SLA badge reads. */
export const slaLabel = { OnTrack: 'On track', AtRisk: 'Due soon', Breached: 'Overdue' } as const

export interface StaffWork {
  unassigned: StaffCaseSummary[]
  mine: StaffCaseSummary[]
  approvals: StaffCaseSummary[]
  waitingOnClients: StaffCaseSummary[]
}

export interface StaffTransaction {
  id: string
  occurredAt: string
  amountMinor: number
  channel: string
  status: string
  cardLast4: string | null
}

export interface StaffActions {
  canClaim: boolean
  canRequestInformation: boolean
  canDecide: boolean
  canChangeResolutionDate: boolean
  canCompleteResolution: boolean
  canApproveCredit: boolean
  needsApproval: boolean
  whyNot: string | null
}

export interface StaffTimelineEntry {
  sequence: number
  at: string
  type: string
  clientTitle: string
  by: string
  channel: string
  data: Record<string, string>
}

export interface StaffCase {
  summary: StaffCaseSummary
  description: string
  transactionAmountMinor: number
  transaction: StaffTransaction
  /** Null when core banking couldn't answer; the case still opens. */
  sameMerchant: StaffTransaction[] | null
  version: number
  actions: StaffActions
  approvalNote: string | null
  timeline: StaffTimelineEntry[]
  documents: StaffDocument[]
}

/** A document the client added. scanned is false only where no malware scanner runs (the local demo). */
export interface StaffDocument {
  id: string
  fileName: string
  contentType: string
  sizeBytes: number
  addedAt: string
  scanned: boolean
}

export const staffDocumentUrl = (disputeId: string, documentId: string) =>
  `/api/v1/staff/disputes/${encodeURIComponent(disputeId)}/evidence/${encodeURIComponent(documentId)}`

const base = '/api/v1/staff'
const json = (value: unknown) => JSON.stringify(value)
const get = <T>(path: string) => send<T>(`${base}${path}`, { headers: personaHeader() })

/** Every change sends the ETag it was based on, so two people never overwrite each other's work. */
const change = (id: string, action: string, etag: string, body?: unknown) =>
  send<StaffCase>(`${base}/disputes/${encodeURIComponent(id)}/${action}`, {
    method: 'POST',
    headers: { ...personaHeader(), 'If-Match': etag },
    body: body === undefined ? undefined : json(body),
  })

export type StaffChange = (etag: string) => Promise<Versioned<StaffCase>>

export const staffApi = {
  work: () => get<StaffWork>('/work'),
  case: (id: string) => get<StaffCase>(`/disputes/${encodeURIComponent(id)}`),
  claimNext: () => send<StaffCase>(`${base}/work/claim-next`, { method: 'POST', headers: personaHeader() }),

  claim: (id: string): StaffChange => (etag) => change(id, 'claim', etag),
  ask: (id: string, text: string): StaffChange => (etag) => change(id, 'request-info', etag, { text }),
  uphold: (id: string): StaffChange => (etag) => change(id, 'uphold', etag),
  decline: (id: string, reasons: string, considered: string): StaffChange => (etag) =>
    change(id, 'decline', etag, { reasons, considered }),
  moveDate: (id: string, date: string, reason: string): StaffChange => (etag) =>
    change(id, 'resolution-date', etag, { date, reason }),
  complete: (id: string, outcome: 'Refunded' | 'Reversed'): StaffChange => (etag) => change(id, 'complete', etag, { outcome }),
  approve: (id: string): StaffChange => (etag) => change(id, 'approve', etag),
  reject: (id: string, reasons: string, considered: string): StaffChange => (etag) =>
    change(id, 'reject', etag, { reasons, considered }),
}
