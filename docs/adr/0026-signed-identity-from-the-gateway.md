# ADR-0026: The gateway signs the identity it sends the API

- **Status:** Accepted
- **Date:** 2026-12-16
- **Deciders:** John-Sebastian Mphuthi

## Context

The API trusts `X-Customer-Id` and `X-Staff-*` headers to know who is asking. Only the gateway sets them, and network
policies stop anything else reaching the API. That is one line of defence: a misconfigured policy, a port-forward left
open, or a compromised pod in the namespace could send the headers itself and act as any client, or as a supervisor
approving a credit.

## Decision

The gateway signs the identity it sends with HMAC-SHA256 and a key it shares with the API only. The signature covers
the identity, the request's method and path, and the time; the API refuses identity headers without a valid one.

- **Format:** `X-Identity-Signature: v1.{unix seconds}.{base64url}`. A signature for one client, role or request
  cannot be moved to another, and it expires after a minute (either way, to allow for clock differences).
- **Required outside development** by both services, which refuse to start without the key; in development the API
  accepts unsigned headers so it can be called directly while working on it.
- **Rotation:** the API also accepts `IdentitySigning:PreviousKey` while the gateways restart with the new key.
- **Everywhere:** compose and CI generate the key in `.env`, the demo image generates its own, Helm reads it from the
  secret, and Terraform generates it into Secrets Manager.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| HMAC over the identity and request (chosen) | Small, fast, no extra service; binds each signature to one request | A shared key to rotate; a captured signature can be replayed for the same request within a minute |
| Mutual TLS between gateway and API | Proves the caller is the gateway | Certificates to issue and rotate in every environment; a service mesh in practice; still needs the headers |
| Pass the ID token through and validate it in the API | Standard JWT validation | Puts tokens back on the wire behind the gateway; staff and client sessions need different handling; the demo has no tokens |
| Network policies only | Nothing to build | One misconfiguration away from anyone being anyone |

## Consequences

- Something that reaches the API without the gateway can no longer act as anyone. Replaying a captured request for
  the same client and path within a minute remains possible; TLS inside the cluster closes that, and is the
  platform's to provide.
- Rotating the key is: set the new key and the old one as the previous key, restart the API, then the gateways, then
  remove the previous key (docs/operations.md).

## How it is proven

- `IdentitySignatureTests`: a signature verifies only for the same identity, method, path and minute, and with the
  same key; malformed and expired ones are refused; a short key stops startup.
- `SignedIdentityTests` (API): unsigned or wrongly signed identities are refused, a staff member cannot raise their own
  role, and during a rotation the previous key is accepted and no other. Turning the check off made them fail.
- `SignedIdentityTests` (gateway): the API receives a signature that verifies, a browser's own signature never gets
  through, and the gateway will not start without the key outside development.
- Every CI run of the compose stack, the demo image, kind and the load test now runs with signing on.
