// Typed client for the Disputes API, called through the gateway on the same origin. The gateway decides who the
// client is, so no identity, token or cookie is handled here.

export interface Reason {
  code: string
  label: string
}

export interface Blocker {
  code: string
  message: string
}

export interface Transaction {
  id: string
  accountId: string
  occurredAt: string
  description: string
  amountMinor: number
  currency: string
  direction: 'Debit' | 'Credit'
  channel: 'Card' | 'Eft' | 'DebitOrder' | 'Atm' | 'InternalTransfer'
  status: 'Pending' | 'Posted'
  cardLast4: string | null
  canDispute: boolean
  disputeBy: string | null
  reasons: Reason[]
  blockers: Blocker[]
  openDispute: { id: string; reference: string } | null
}

export interface DisputeSummary {
  id: string
  reference: string
  transactionId: string
  merchant: string
  transactionDate: string
  amountMinor: number
  currency: string
  reason: string
  reasonLabel: string
  status: string
  statusLabel: string
  outcome: string | null
  urgent: boolean
  resolutionDueAt: string
  createdAt: string
  closedAt: string | null
  /** The whole payment; more than amountMinor when only part of it is disputed. */
  transactionAmountMinor: number
}

export interface ClientActions {
  canWithdraw: boolean
  canAnswer: boolean
  question: string | null
  answerBy: string | null
  canAppeal: boolean
  appealBy: string | null
  canDeclareHardship: boolean
  canRemoveHardship: boolean
  canAddDocument: boolean
  documentsLeft: number
}

/** A supporting document the client added. The file itself is at documentUrl. */
export interface DisputeDocument {
  id: string
  fileName: string
  contentType: string
  sizeBytes: number
  addedAt: string
}

export interface TimelineEntry {
  at: string
  type: string
  title: string
  by: string
  channel: string
  details: { label: string; text: string }[]
  nextSteps: string | null
  resolutionDate: string | null
}

export interface Dispute {
  summary: DisputeSummary
  description: string
  version: number
  actions: ClientActions
  timeline: TimelineEntry[]
  /** Why the resolution date is what it is, while the client is waiting for it. */
  whyThisDate: string | null
  documents: DisputeDocument[]
}

/** A dispute together with the ETag that must accompany any change to it. */
export interface Versioned<T> {
  data: T
  etag: string
}

/** An RFC 9457 problem returned by the API, with the extensions this API adds. */
export class ApiError extends Error {
  readonly status: number
  readonly title: string
  readonly violations: Blocker[]
  readonly existing: { id: string; reference: string } | null

  constructor(status: number, body: Record<string, unknown>) {
    const detail = typeof body.detail === 'string' ? body.detail : 'Something went wrong. Please try again.'
    super(detail)
    this.status = status
    this.title = typeof body.title === 'string' ? body.title : 'Error'
    this.violations = Array.isArray(body.violations) ? (body.violations as Blocker[]) : []
    this.existing = (body.existing as ApiError['existing']) ?? null
  }
}

export type SubmitRequest = {
  transactionId: string
  reason: string
  description: string
  amountMinor: number | null
  hardship: boolean
}

/** A reason that seems to fit the client's words better than the one they chose, with the message to show. */
export type ReasonSuggestion = { code: string; label: string; message: string }

/** What the client is told when the request never reached the service, for example on a dropped mobile connection. */
export const offline = {
  title: "We couldn't connect",
  detail: "We couldn't reach our service. Please check your connection and try again.",
}

/** Sends a request to the API and reads the JSON answer and its ETag. A refusal is thrown as an ApiError. */
export async function send<T>(path: string, init: RequestInit = {}): Promise<Versioned<T>> {
  let response: Response
  try {
    response = await fetch(path, {
      ...init,
      // X-Requested-With tells the gateway the request came from this app: a page on another site can't add it, so
      // with sign-in on, a change without it is refused (cross-site request forgery).
      headers: {
        Accept: 'application/json',
        'X-Requested-With': 'dispute-portal',
        // JSON bodies are sent as strings. A file goes as FormData, and the browser sets its own multipart type.
        ...(typeof init.body === 'string' ? { 'Content-Type': 'application/json' } : {}),
        ...init.headers,
      },
    })
  } catch {
    throw new ApiError(0, offline)
  }

  const body: unknown = response.headers.get('Content-Type')?.includes('json') ? await response.json() : {}
  if (!response.ok) {
    throw new ApiError(response.status, (body ?? {}) as Record<string, unknown>)
  }

  return { data: body as T, etag: response.headers.get('ETag') ?? '' }
}

const json = (value: unknown) => JSON.stringify(value)

export const api = {
  profile: () => send<{ firstName: string }>('/api/v1/me'),
  transactions: () => send<Transaction[]>('/api/v1/transactions'),
  disputes: (view: 'active' | 'history') => send<DisputeSummary[]>(`/api/v1/disputes?view=${view}`),
  dispute: (id: string) => send<Dispute>(`/api/v1/disputes/${encodeURIComponent(id)}`),

  // The Idempotency-Key makes a retry safe: if the first attempt reached the server but the response was lost, the
  // retry gets the dispute it created instead of an error. See DisputeForm for when a key is reused.
  submit: (request: SubmitRequest, idempotencyKey: string) =>
    send<Dispute>('/api/v1/disputes', { method: 'POST', headers: { 'Idempotency-Key': idempotencyKey }, body: json(request) }),

  // Reads the form before lodging and may suggest a reason that fits the client's words better. Nothing is stored.
  checkReason: (transactionId: string, reason: string, description: string) =>
    send<{ suggestion: ReasonSuggestion | null }>('/api/v1/disputes/reason-check', {
      method: 'POST',
      body: json({ transactionId, reason, description }),
    }),

  // Every change sends the ETag it was based on. The API refuses it if the dispute has changed since.
  withdraw: (id: string, etag: string) =>
    send<Dispute>(`/api/v1/disputes/${encodeURIComponent(id)}/withdraw`, { method: 'POST', headers: { 'If-Match': etag } }),
  answer: (id: string, etag: string, text: string) =>
    send<Dispute>(`/api/v1/disputes/${encodeURIComponent(id)}/answer`, { method: 'POST', headers: { 'If-Match': etag }, body: json({ text }) }),
  appeal: (id: string, etag: string, text: string) =>
    send<Dispute>(`/api/v1/disputes/${encodeURIComponent(id)}/appeal`, { method: 'POST', headers: { 'If-Match': etag }, body: json({ text }) }),
  hardship: (id: string, etag: string, hardship: boolean) =>
    send<Dispute>(`/api/v1/disputes/${encodeURIComponent(id)}/hardship`, { method: 'PUT', headers: { 'If-Match': etag }, body: json({ hardship }) }),
  addDocument: (id: string, etag: string, file: File) => {
    const form = new FormData()
    form.append('file', file)
    return send<Dispute>(`/api/v1/disputes/${encodeURIComponent(id)}/evidence`, { method: 'POST', headers: { 'If-Match': etag }, body: form })
  },
}

/** Where a document downloads from. A plain link: the browser sends the session cookie, and saves the file. */
export const documentUrl = (disputeId: string, documentId: string) =>
  `/api/v1/disputes/${encodeURIComponent(disputeId)}/evidence/${encodeURIComponent(documentId)}`

/** The same rules the API applies, checked first so the client hears at once, not after a 5 MB upload. */
export const documentRules = {
  maxBytes: 5 * 1024 * 1024,
  types: ['application/pdf', 'image/jpeg', 'image/png'],
  accept: '.pdf,.jpg,.jpeg,.png,application/pdf,image/jpeg,image/png',
}
