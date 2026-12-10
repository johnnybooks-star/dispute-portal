# Architecture Decision Records

Each significant decision is recorded with its context, the options considered, the choice made and what would make us
revisit it. Records are never deleted; a decision that changes is marked as superseded by a new record.

New records start from [template.md](template.md).

| ADR | Decision | Status |
|---|---|---|
| [0001](0001-choose-the-dispute-portal-brief.md) | Build the Transactions Dispute Portal brief | Accepted |
| [0002](0002-dotnet-10-and-react-19.md) | .NET 10 LTS and React 19 with TypeScript | Accepted |
| [0003](0003-service-boundaries.md) | Five deployable services plus an all-in-one host | Accepted |
| [0015](0015-licence-hygiene.md) | Exclude commercially licensed and untrusted packages | Accepted |
| [0016](0016-health-probes.md) | Health probes check only what decides each probe's outcome | Accepted |

Numbers 0004 to 0014 are reserved for the decisions that follow (persistence, messaging, sagas, authentication,
service-to-service calls, realtime, concurrency, caching, ingress, migrations and design tokens).
