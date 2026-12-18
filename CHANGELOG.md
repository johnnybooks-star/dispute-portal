# Changelog

What changed, by release. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions
follow [Semantic Versioning](https://semver.org/).

## [1.0.0] - assessment submission, December 2026

The first release: a client can view their transactions, dispute one, follow it and see a history of every dispute.

### Added

- Canary releases for the gateway and the API with Argo Rollouts: a share of pods first, aborted by itself if new
  pods are not ready in time or the service's 5xx share passes 2%, judged by a new recording rule with promtool
  tests. The services' Secrets filled from AWS Secrets Manager by the External Secrets Operator, wired by Terraform's
  chart values. Both controllers run on kind in CI, which aborts a broken release while the client is served.
- CodeQL for C#, TypeScript and the workflows, failing on high findings. Images published from main, scanned,
  signed keyless with cosign, with a signed bill of materials and SLSA provenance, and verified; a Kyverno policy
  that admits only those images (ADR-0031).
- Clients add supporting documents to a dispute (PDF, JPEG or PNG, up to five of 5 MB each) and download them; staff
  open them on the case. Each document's type is read from its bytes, a PDF that can run code (compressed parts included) and a picture with a file after it are refused, ClamAV scans
  it before it is kept, and it is stored write-once in S3 with Object Lock in compliance mode (SeaweedFS in compose
  and kind) and served only if its SHA-256 still matches. Only the upload route takes a large body. Terraform adds the
  locked bucket and a role that cannot delete, and scopes the WAF's body rules on the upload route.
- The client's SMS and push messages are sent through the bank's messaging gateway, from an outbox in the
  notifications service: instances share the work with `SKIP LOCKED` and a lease, each call has a timeout and a
  circuit breaker, retries wait in the database with capped back-off, and the message's id is the idempotency key, so a
  lost answer never sends twice. A message replaced by a newer one is not sent, and one a day old expires. The bank
  simulator serves the gateway with switchable faults; CI proves a gateway outage loses nothing. Two new alerts, and
  `make up` now adds any generated secret an older `.env` lacks.
- Valkey for state the instances share: one rate-limit budget per client across gateways, falling back to each
  gateway's own count if Valkey is down; session keys every gateway can read, so the chart no longer needs a shared
  volume; and a short cache of core banking reads shared by API instances, never for the transaction a dispute is
  lodged on. Each service has a Valkey user that reaches only its own keys and no dangerous commands; CI proves it on
  the compose stack. The chart requires TLS to Valkey outside demo mode.
- Customer flow: transactions with whether each can be disputed and why not, lodging a dispute with a committed
  resolution date, active and history views, the timeline, and withdraw, answer, appeal and an urgent flag for
  clients who cannot cover essentials.
- Core banking over gRPC: a versioned contract, an adapter with timeouts, jittered retries for reads and a circuit
  breaker, a 503 with Retry-After on the transaction list during an outage while disputes keep working, and the bank
  simulator in the compose stack with switchable faults. CI proves an outage and the recovery on the real stack.
  Polly's logs are redacted, because they would otherwise include a client's transactions.
- The gateway signs the identity it sends the API, and the API refuses anything else, so nothing that reaches the API
  directly can act as a client or a supervisor. Generated for compose, CI, the demo image, kind and Terraform; the
  API accepts the previous key during a rotation.
- Sign-in through the gateway as a backend for frontend: OpenID Connect with PKCE, a `__Host-` session cookie and no
  token in the browser, identity from the ID token's claims, a CSRF header on every change, and sign-out that ends the
  identity provider's session. `make up-signin` adds Keycloak with fictional people; CI signs in against it end to
  end. The Helm chart requires sign-in outside demo mode, and Terraform passes the identity provider's settings and
  client secret through. A cryptography package pulled in by the OpenID Connect handler is pinned to its patched
  release.
- Alerts and a dashboard for the service level objectives: multi-window burn-rate alerts on every objective and
  alerts on the event pipeline, unit-tested with promtool, loaded into the compose stack's Grafana and rendered by
  the Helm chart for the Prometheus Operator. Request-duration buckets now have an edge at every objective's
  threshold, so "within 300 ms" is counted rather than estimated.
- "Why this date?" under every resolution promise: how long this kind of dispute takes and why, whether an appeal
  or a consultant set the date again, and that an urgent case is dealt with first.
- Staff workbench: a work queue where "take the next case" hands out the most urgent case and never the same one
  twice, the case with the client's words, their other payments to the merchant and the full history, and asking
  the client, upholding, declining, moving the date, recording the money returned and supervisor approval with four
  eyes. Staff are signed in by the gateway only, with three fictional demo personas until sign-in. A sweep declines
  unanswered questions and closes declines whose appeal window has passed.
- Dispute rules: a state machine with a guard on every action, dispute windows per channel (60 days for debit
  orders), four eyes above R5,000, one appeal then the ombud, outcome messages with next steps, a channel on every
  event, and a route for scams.
- PostgreSQL schema with constraints, monthly timeline partitions, append-only timeline and audit trail, a hash chain
  per dispute, keyed fingerprints for free text, and least-privilege roles.
- Gateway: routing, security headers, the client's identity set by the gateway only, per-client rate limits and the
  web app.
- One-command demo container, a Docker Compose stack, and CI with unit, database, API and browser tests, an
  accessibility scan, image and dependency scans and secret scanning.
- A transactional outbox: every change queues its event, `DisputeEventV1`, in the same transaction, with a published
  example and a contract test. The API can queue events but not read, mark or delete them; a separate relay role can
  only read them and record delivery.
- Fixes from a blind review of the messaging code: a Kafka outage no longer counts against messages, a fatal producer
  error restarts the worker, database keepalives release a dead relay's lock in about half a minute, every instance
  reports the backlog, only the dispute topic can be queued, sent messages are removed through a guarded function, and
  the consumer guide documents the real event names and applying state by sequence.
- A notifications service: it reads dispute events and records the client's SMS and push message from templates with
  the reference and a date only. It commits after handling, sends each event once, sends a late event only while it is
  still true, sends nothing for hardship, moves unreadable or untrustworthy events to a dead-letter topic and retries
  a database outage without skipping or leaving its consumer group. It has its own schema and login, which cannot
  read disputes.
- Kafka settings from configuration, for the worker and notifications alike, can no longer load a native library,
  run a program or turn off the broker certificate name check.
- The migrations refuse a system role that already owns or holds anything outside its own schema, including default
  privileges and the right to create schemas, so a role left behind on a shared server cannot keep old rights.
- Service level objectives (docs/slo.md) and a k6 load test of the client's journey against them (`make load`, run in
  CI). Its first run found that a retried lodging returned the same dispute with its times written differently (the
  first answer at +02:00 and a tenth of a microsecond finer); every time in a response is now UTC to the microsecond,
  so a retry and a later read return exactly what the first answer did.
- A CycloneDX bill of materials for every image, kept with each CI run, and checked to list what its service uses.
- Semgrep in CI: the project's own rules (time from TimeProvider, UUIDv7 IDs, money in cents, no SQL from strings,
  no weak hashes or predictable randomness), each tested against examples, and the public packs for every language
  and format here, including the Helm chart as rendered. Tried on planted examples, the public C# packs alone missed
  SQL built from strings and MD5, which is why the project's rules exist. The kind test's PostgreSQL, Kafka and topic
  job now run without root, as the chart's pods do.
- Terraform for AWS in Cape Town (VPC, EKS, RDS for PostgreSQL 18, MSK, ECR, WAF, KMS, Secrets Manager), validated,
  linted and scanned in CI and not applied. Credentials never enter Terraform state. Writing the RDS bootstrap found
  that the migrations failed without a superuser, which RDS does not have: the bootstrap now sets the owner up so
  they work, the compose login script no longer needs a superuser, and CI proves both from the built images.
- A Helm chart for Kubernetes: the four services, the migrations as pre-install and pre-upgrade jobs, a daily
  partition job, autoscaling, disruption budgets, default-deny network policies and non-root, read-only pods. CI
  installs it on a throwaway kind cluster and proves the dispute flow, the policies, that the management port serves
  health only, and an upgrade that rolls every service (`make kind`). After a blind review it is safe by default (no
  demo mode, images by digest, verified database connections, refused unless combined safely), passes passwords as
  `PGPASSWORD` only, and gives the relay and notifications separate Kafka users. ShellCheck runs on every script.
- Migration runs hold a PostgreSQL advisory lock, so two jobs at once (a retried deployment) cannot both apply the
  same migration. Found by a test that runs four migrators at once.
- The worker: an outbox relay that publishes dispute events to Kafka in order per dispute, with an idempotent producer
  that waits for all in-sync replicas, retries with backoff, sets aside a message it cannot send, and keeps one active
  instance with standbys. Kafka 4 in KRaft mode in the compose stack.
- An `Idempotency-Key` on lodging: a retry after a lost response gets the dispute the first attempt created, even when
  the two arrive at the same moment, and the web app reuses its key when the client presses the button again.
- Privacy notice, terms and conditions and cookie policy for the product, tested against the rules they state.
- Threat model and operations guide.
- Every timeline event carries a sequence number within its dispute, so events written in the same instant keep
  their order.

### Changed

- Final audit fixes: CI installs Semgrep and Checkov from hash-locked requirements and pins Terraform's hash; a
  Semgrep rule keeps client text out of log templates; every "please call us" message gives a number, tappable in the
  app, and the terms quote the same one (tested); the amount field accepts "299,50", "299.50", "R 1 299,50" and
  "1,299.50" and shows amounts in one style; a partial dispute says "Disputing R 360,00 of R 842,50"; emoji and
  scripts that join characters are accepted; timeline dates show the year when it is not this year; the urgent option
  explains itself; rows wrap on narrow phones.

- Second round of audit fixes: a dropped connection shows a plain message with Try again instead of
  "Failed to fetch"; each screen change moves focus to the content and sets the page title; every action confirms
  what happened, and lodging confirms the reference; a missing reason or description is explained next to the field;
  one open dispute per client and transaction (migration `OpenDisputePerClientTransaction`); a sliding-window rate
  limit with its own budget for lodging, and X-Forwarded-For believed only from configured proxies; the public status
  endpoint no longer shows the build.

- Audit fixes: every service refuses a request body over 64 KiB; a test proves every API endpoint requires the
  client or is marked public on purpose; the reason suggestion matches whole words, ignores negation and never
  suggests a reason that returns less money; the resolution promise shows only while a dispute is being worked on
  (a declined one shows its appeal date); an answer or appeal being typed survives a reload; the question SMS says
  when to reply by (`answerDueAt`, a new optional event property); the Windows script stops only its own container.
  The demo history adds a dispute waiting for an answer and a declined one that can still be appealed.

- A Windows start script, `scripts/run-demo.cmd`, runs the one-container demo with a double-click.

- Before a consultant picks a dispute up, the system now helps: the form suggests, kindly, a reason that fits the
  client's words better (the client decides), and lodging checks the client's own transactions, recording the
  matching payment for a duplicate charge or the earlier payments for a cancelled subscription on the timeline
  ([ADR-0022](docs/adr/0022-helping-before-a-consultant.md)).

- The runtime images move to the rebuilt .NET 10.0.16 chiseled image, which fixes CVE-2026-136270 (glibc). Its
  acceptance is removed, so the image scan in CI now has no exceptions.
- Client wording is kinder throughout: timeline headings, status labels, decisions and their next steps, rule and
  error messages, the demo case texts and the SMS and push templates. Bad news opens with an apology and ends with the
  client's options, answers are thanked, and no SMS says "declined". Field names in length errors are now plain words
  ("your answer") instead of names from the code. Closing a dispute after a final decision no longer repeats the decision's
  apology word for word; it says the case is closed and keeps the ombud's details. The README screenshots show the
  new wording.

### Security

- Two independent reviews; every Critical, High and Medium finding fixed with a test before release. Open Low items
  are listed in the README.
- A third, blind review of the documents, canaries and signed images found no Critical or High issue. Fixed with
  tests: racing uploads leaving locked files nothing refers to, scripts hidden in compressed PDF parts, files appended
  to pictures, memory used before the checks, and staff downloads that left no trace. In the platform: a canary with
  no error data now stops instead of passing, the web firewall keeps its SQL injection checks on for uploads, the
  secret store is limited to its own namespace, and the image policy refuses unknown images in it. What remains is
  in the threat model's residual risks.
- The gateway removes forwarding and override headers a caller could fake, answers health only on an unpublished
  management port, sends the security headers even when it rejects a host name, and never lets an API response be
  stored.
- Every image and CI action is pinned by digest, and a test fails if one loses its pin. A check proves `.npmrc` stops
  dependency install scripts, and CI reruns its audits and image scans weekly.
