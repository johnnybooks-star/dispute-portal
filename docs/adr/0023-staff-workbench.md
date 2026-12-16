# ADR-0023: A staff workbench on the same API, with a queue that hands out cases

- **Status:** Accepted
- **Date:** 2026-12-16
- **Deciders:** John-Sebastian Mphuthi

## Context

The domain already had every staff rule: claim, ask the client, uphold, decline, move the date, approve above
R5,000 with four eyes, and an appeal never going back to the person who decided. Nothing could use them, so a lodged
dispute stayed "Submitted" for ever, and a demo could not show a case being worked from both sides.

What the workbench must do:

- Give consultants the most urgent case first (hardship, then the earliest SLA), and never give two people the same
  case, even when they press the button at the same moment.
- Let a supervisor approve a large credit, and stop anyone from approving their own.
- Keep staff and client identities apart: a client must never reach a staff endpoint, and staff must not be able to
  act as a client.
- Close the loop on time limits nobody acts on: an unanswered question, and a declined dispute whose appeal window
  has passed.
- Stay honest about sign-in, which is not built yet.

## Decision

1. **Staff endpoints live in the Disputes API**, under `/api/v1/staff`, as their own route group with a
   `StaffIdentity` filter. The rules stay in the domain and `StaffDisputes` (application layer), not in the
   endpoints, so a screen can never allow what the domain refuses. Every change needs `If-Match`, as for clients.
2. **The gateway signs staff in**, exactly as it signs the client in. It removes any `X-Staff-*` header the browser
   sends, on every route; on the staff area only, it adds `X-Staff-Id`, `X-Staff-Role` and `X-Staff-Name`, and it
   never sends the client's identity there. Until sign-in is built, the demo offers three fictional personas
   (Lerato and Sipho, consultants; Johan, a supervisor), picked in the browser and sent as `X-Demo-Persona`. The
   gateway accepts only personas configured in `DemoIdentity:Staff`, and refuses to start if one is half configured.
3. **"Take the next case" claims in the database**: `SELECT ... ORDER BY priority DESC, sla_due_at LIMIT 1 FOR UPDATE
   SKIP LOCKED` inside a transaction, then the domain's `Claim`. A row another consultant is claiming is skipped, not
   waited for, so concurrent claims each get a different case. An appeal is skipped for the person who declined it or
   decided its credit.
4. **An SLA sweep runs in the API process** as a hosted service, once a minute, under a PostgreSQL advisory lock so
   only one instance sweeps at a time. It declines disputes whose question went unanswered past the deadline (with
   the reasons and the appeal route, as any decline) and closes declines whose appeal window has passed.
5. **The workbench screens are a separate chunk** of the same web app (`#/staff`), loaded only when opened, so
   clients never download them. The case screen shows the client's words, the facts and their other payments to the
   merchant, the full history including internal steps, and only the actions the API says this person may take now.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| Staff endpoints in the Disputes API (chosen) | One owner of the dispute aggregate and its rules; same version checks, audit trail and outbox; nothing new to deploy | Staff and client traffic share instances (separate route groups and identities keep them apart) |
| A separate staff service | Independent scaling and deployment | Two services writing one aggregate, or a second copy of the rules; more to run for a team of this size |
| Claim by listing cases and updating with the version check | Simpler SQL | Under load, everyone sees the same top case and all but one get 412 and retry: a thundering herd at the busiest moment |
| Sweep in the Worker (as ADR-0003 first placed it) | Background work in the background service | The Worker's login can read and mark the outbox only, by design; giving it the right to change disputes would undo that least privilege |
| Sweep as a Kubernetes CronJob | No timer in the API | Needs its own entry point and schedule in compose, the demo image and Helm; the advisory lock already makes an in-process sweep safe with many instances |
| Hide staff actions in the screen only | Less API work | A control in the browser is not a control; the API checks every action |

## Consequences

- A case can be worked end to end in the demo: lodge as the client, claim and ask as Lerato, answer as the client,
  uphold as Lerato, approve as Johan, record the money returned, and see it resolved in the client's history.
- ADR-0003's "SLA sweeper in the Worker" is superseded by this decision; the Worker keeps the outbox relay.
- The demo persona picker means anyone with the demo can act as a supervisor. That is acceptable only because the
  demo carries fictional data and publishes its port on the local machine only; Helm renders the personas only in
  demo mode, which it refuses together with a public route. Sign-in (OIDC with a backend-for-frontend) replaces the
  picker, with roles from the identity provider, and nothing behind the gateway changes.
- The sweep runs on every API instance's timer, but the advisory lock means one sweep at a time; a sweep that fails
  is logged and retried on the next tick.

## How it is proven

- `StaffWorkTests`: six consultants claiming at the same moment each get a different case; an appeal never goes back
  to the consultant who declined it; the sweep declines an unanswered question and closes a decline only once its
  appeal window has passed.
- `StaffFlowTests`: clients and unknown roles get 401 on the staff area; an agent gets 403 approving a credit, a
  supervisor can; changes need the current version (428, 412); a decline without reasons is refused.
- `StaffIdentityTests` (gateway): forged staff headers are removed on every route; a persona signs in on the staff
  area only and never with the client's identity; an unknown persona signs nobody in; a badly configured persona
  stops the gateway starting.
- `EndpointProtectionTests`: every endpoint requires a client, a member of staff, or is public on purpose.
- `staff-flow.spec.ts`: the whole journey in a real browser, with an accessibility scan on each workbench screen.
- Each control was broken once to see its test fail (the role check, the supervisor check, the gateway's header
  removal and its client identity on staff routes).
