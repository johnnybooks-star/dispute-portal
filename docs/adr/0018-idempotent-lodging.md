# ADR-0018: An Idempotency-Key on lodging, kept on the dispute itself

- **Status:** Accepted
- **Date:** 2026-12-11
- **Deciders:** John-Sebastian Mphuthi

## Context

Lodging a dispute is the one client request that creates something. On a phone, the request can reach the server and
the response can still be lost: the train goes into a tunnel, the app is closed, the network times out. The client
presses the button again.

Without anything more, the one-open-dispute rule (ADR-0004) already stops a second dispute: the retry gets 409 with the
open dispute's reference. That is safe but confusing. The client was told something went wrong, then that they have
already done it. Not knowing where a dispute stands is one of the complaints this design answers
([customer research](../customer-research.md)), and this would add to it.

The pattern for this is an `Idempotency-Key` header, as described by the IETF HTTPAPI working group's draft and used by
payment APIs: the client sends a unique key with the request, and a retry with the same key gets the original result.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| Rely on the one-open-dispute rule only | Nothing to build | A retry looks like an error; does not cover a retry after the dispute was withdrawn, which would lodge again |
| A separate table of keys and stored responses | The usual design; works for any endpoint | A second write to keep consistent with the first, a retention job of its own, and a stored copy of a response full of personal data |
| The key and a fingerprint of the request as columns on the dispute | Saved in the same row insert, so they cannot disagree; a unique index settles races; kept and deleted with the dispute; no copy of personal data | Covers lodging only; a retry gets the dispute as it is now, not the original response |

## Decision

We chose **the key and request fingerprint as columns on the dispute**.

- The header is optional. When sent, it must be one value of 16 to 64 letters, digits, hyphens or underscores (a UUID
  fits), or the request is refused with 400 before any work.
- The request's SHA-256 is stored next to the key. A retry with the same key and the same request gets 201 with the
  dispute, as it is now, and `Idempotent-Replayed: true`. The same key with a different request is refused with 422:
  it is a mistake in the client, not a retry.
- A unique index on `(customer_id, idempotency_key)` lets only one of two racing requests create the dispute. The
  loser, whether it fails on that index or on the one-open-dispute index, looks the key up and returns the winner's
  dispute. A lookup before any work handles the usual retry without using up a reference number.
- Keys belong to the client: two clients may use the same key. The application's database role cannot update either
  column, and the domain sets them only when the dispute is lodged, so a key can never move to another dispute.
- The web app makes one key per request and reuses it while the form is unchanged, so pressing the button again after
  a failure is safe.

Returning the dispute as it is now, rather than the original response, is deliberate: a client who retries after a
change (for example, marking it urgent in another tab) should see the truth, with the ETag they need to act on it.

## Consequences

- Positive: a lost response is invisible to the client. A browser test drops the first response on purpose and checks
  the second press lands on the same dispute, with the same key.
- Positive: no new table, job or retention rule. The key lives and is deleted with the dispute.
- Negative: only lodging is covered. The other changes need `If-Match`, so a retry of them gets 412 and the app reloads
  the dispute, which is safe.
- Follow-up: when agents' actions arrive (claim, decide, approve), each one that creates something gets a key the same
  way, or the separate table if a response must be replayed exactly.

## What would change our mind

An endpoint that creates something without a natural row to keep the key on, or a client that needs the original
response byte for byte, would justify the separate table.
