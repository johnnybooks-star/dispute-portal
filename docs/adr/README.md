# Architecture Decision Records

Each significant decision is recorded with its context, the options considered, the choice made and what would make us
revisit it. Records are never deleted; a decision that changes is marked as superseded by a new record.

New records start from [template.md](template.md).

| ADR | Decision | Status |
|---|---|---|
| [0001](0001-choose-the-dispute-portal-brief.md) | Build the Transactions Dispute Portal brief | Accepted |
| [0002](0002-dotnet-10-and-react-19.md) | .NET 10 LTS and React 19 with TypeScript | Accepted |
| [0003](0003-service-boundaries.md) | Five deployable services plus an all-in-one host | Accepted |
| [0004](0004-dispute-rules-and-persistence.md) | Dispute rules, storage and the audit trail | Accepted |
| [0005](0005-transactional-outbox-and-kafka.md) | A transactional outbox, relayed to Kafka by one worker in order | Accepted |
| [0013](0013-migrations-as-a-one-off-job.md) | Database migrations run as a one-off job, never at start-up | Accepted |
| [0015](0015-licence-hygiene.md) | Exclude commercially licensed and untrusted packages | Accepted |
| [0016](0016-health-probes.md) | Health probes check only what decides each probe's outcome | Accepted |
| [0017](0017-demo-identity-simulated-core-banking-and-demo-image.md) | A demo identity, simulated core banking and a single-container demo | Accepted |
| [0018](0018-idempotent-lodging.md) | An Idempotency-Key on lodging, kept on the dispute itself | Accepted |
| [0019](0019-notifications-service.md) | A notifications service that consumes dispute events, commits after handling and sends each event once | Accepted |
| [0020](0020-kubernetes-with-helm.md) | Kubernetes with a Helm chart, proven on a throwaway kind cluster in CI | Accepted |
| [0021](0021-aws-with-terraform.md) | AWS with Terraform, validated in CI and not applied | Accepted |
| [0022](0022-helping-before-a-consultant.md) | Suggest a better-fitting reason, and check the client's transactions at lodging | Accepted |
| [0023](0023-staff-workbench.md) | A staff workbench on the same API, with a queue that hands out cases | Accepted |
| [0024](0024-slo-alerts-as-tested-code.md) | Burn-rate alerts as tested code, one set of files for every environment | Accepted |
| [0025](0025-sign-in-through-the-gateway.md) | Sign-in through the gateway as a backend for frontend | Accepted |
| [0026](0026-signed-identity-from-the-gateway.md) | The gateway signs the identity it sends the API | Accepted |
| [0027](0027-core-banking-over-grpc.md) | Core banking over gRPC, behind a resilient adapter | Accepted |
| [0028](0028-valkey-for-shared-state.md) | Valkey for state the instances share | Accepted |
| [0029](0029-sending-notifications-from-an-outbox.md) | Sending notifications from an outbox, through a resilient client | Accepted |
| [0030](0030-supporting-documents.md) | Supporting documents, scanned and kept write-once | Accepted |
| [0031](0031-canaries-platform-secrets-and-signed-images.md) | Canary releases, secrets from the platform, and signed images | Accepted |

Numbers 0006 to 0012 and 0014 are reserved for the decisions that follow (sagas, authentication, service-to-service
calls, realtime, concurrency, caching, ingress and design tokens).
