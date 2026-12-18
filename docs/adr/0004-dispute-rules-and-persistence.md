# ADR-0004: Dispute rules, storage and the audit trail

- **Status:** Accepted
- **Date:** 2026-12-11
- **Deciders:** John-Sebastian Mphuthi

## Context

A dispute is a claim for money. The rules that decide it (eligibility, deadlines, who may approve a credit) must be
exact, testable and the same everywhere, and every step must be provable later, to the client, to the ombud and to an
auditor. The brief asks for a historic view of disputed transactions; in a bank that history is evidence, not a list.

South African payment rules also set hard limits. Since 13 April 2026 the payment system allows debit orders to be
disputed for at most 60 calendar days, counted from the day after the debit (PASA). Card schemes allow about 120 days
for most chargebacks. A portal that accepts a dispute the rules no longer allow makes a promise it cannot keep.

## Decisions

### The rules live in the domain, with no dependencies

- `Dispute` is the aggregate: every change goes through its methods. Methods take the current time as a parameter, so
  time-based rules are tested at exact moments.
- The life cycle is a transition table (`DisputeTransitions`), and every action also states the statuses it applies
  to. The table alone is not enough: "upheld" may follow "in review", but only through the agent's decision, never
  through a supervisor approving a credit nobody asked for. A test grid tries every action from every status.
- **Four eyes:** a credit above the threshold (R5,000 by default) waits for a supervisor, who must not be the agent who
  asked. The dispute records both (`ApprovalRequestedBy`, `ApprovalDecidedBy`), and the database refuses a row where
  they are the same.
- **One appeal:** a declined dispute can be appealed once, to someone not involved in the decision, until the end of
  the 30th South African day after the decline. The window is a date, not 30 times 24 hours, so the date the client is
  told is the date the rule applies. The second decision is final and points the client to the National Financial
  Ombud. A declined dispute stays active until it closes, so a second dispute on the same transaction cannot block the
  appeal.
- **Nothing closes in silence:** every decline carries the reasons and what was considered, written by the person who
  decided (or standard wording when the client did not answer in time). Every event that declines, withdraws or closes
  a dispute carries "next steps" from one source of wording (`ClientWording`): the appeal date, or on a final decision
  the ombud's details, which a test checks against the terms. The text is recorded on the timeline, so the app, the
  workbench and notifications show the same words, and the bank can prove what the client was told. The tone is
  warm and plain, because someone disputing a payment is often worried about money: bad news opens with an apology
  and ends with what the client can still do, an answer is thanked, and no step is worded as the client's fault. A
  text message never carries a bare "declined"; it says a decision was made and the app explains it (tests check
  both).
- **A committed date:** the resolution date is set when the dispute is lodged. The assigned agent can move it, with a
  reason the client sees, at most 30 days (configurable) past the date first promised for that round. An earlier date
  is allowed. Each move is a timeline event, which is what a notification will be sent from.
- **One case across every channel:** every event records how it reached the bank (online, chat, call centre, branch,
  workbench or automated). Requests a client makes (lodge, answer, withdraw, appeal, hardship) can be captured by a
  consultant, who is recorded as the actor, so a client locked out of the app is served on the same case.
- **Hardship first:** a client who cannot cover essentials can say so at any time while the dispute is open; the case
  moves up the agent queue (priority, then resolution date). Only a flag and a time are stored, never circumstances,
  and the client can withdraw consent, which is recorded too.
- **Scams are their own route:** "I was tricked into paying someone" applies to EFT payments, has no chargeback and no
  provisional credit, and a 10-day target, because a recall from the receiving bank only works if it is fast. The
  recall itself belongs to the resolution saga.
- **Dispute windows per channel**, counted in South African calendar dates: 120 days for card, EFT and ATM, 60 days for
  debit orders. A channel with no configured window cannot be disputed online (fail safe). Only rand is handled online.
- **Money** is a `long` number of cents in a `Money` value type with a currency.
- Settings (windows, thresholds, holidays, reason rules, the date-move limit and the ombud's details) are
  configuration in `DisputePolicyOptions`, not constants.

### Current state plus an append-only timeline, not event sourcing

The `disputes` table holds where each dispute is now. `dispute_events` holds every change, written in the same
transaction. This gives the full history without the replay, snapshot and event-versioning costs of event sourcing,
which this system does not need.

### PostgreSQL enforces what must always be true

- A partial unique index allows one open dispute per transaction. The application checks first for a friendly
  message; the index stops two simultaneous submissions.
  It is keyed on the transaction id alone, which assumes core banking gives every transaction an id that is unique
  across the bank (true of the simulator, and of a card or payment switch reference). If an adapter ever returned ids
  unique only per account, the index would become (account id, transaction id).
- Check constraints allow only known statuses, reasons and outcomes, a valid currency, and four eyes.
- `version` is an optimistic concurrency token: a stale update fails instead of overwriting someone else's change.
- `dispute_events` is partitioned by month, so indexes stay small and old months can be archived by detaching them.
  A default partition catches anything outside the prepared months. The partition function creates 12 months ahead,
  skips (with a warning) any month whose rows already sit in the default partition, and only the
  `disputes_maintenance` role may run it.
- The timeline and audit trail refuse UPDATE, DELETE and TRUNCATE from every role, including the owner, on the
  tables and on every partition. An owner or superuser can still detach a partition, drop a table or disable a
  trigger: the hash chain shows any record edited that way, and the signed copy of chain heads (below) is what would
  catch a removed month or chain. In the local stack the owner is the database's bootstrap superuser; production
  would use a dedicated owner role without superuser rights (ADR-0013).
- The application connects with a login in `disputes_app`, which may update only the columns a dispute's life changes
  and cannot delete, rewrite history or change the schema. Migrations run separately as the owner (ADR-0013).

### The audit trail is a hash chain per dispute

Every timeline event gets an audit record in the same transaction. Each record holds its position in the dispute's
chain, the trace id of the request, and a SHA-256 hash of the previous record's hash followed by its own canonical JSON.

- **Per dispute, not global:** a single global chain would make every write in the system wait for the previous hash.
- **Canonical form:** sorted keys, no whitespace, RFC 8785 string escaping, UTF-8. It does not depend on any JSON
  library's defaults, and test vectors are checked in CI by both the .NET code and a Python script that uses only the
  standard library, so an auditor can verify a chain with their own tools.
- **Personal text is fingerprinted with a secret key:** questions, answers, explanations, what was considered, appeal
  grounds and the reasons a date moved are stored in the audit trail as HMAC-SHA256 of the event id and the text,
  under a key from configuration (`Audit:FingerprintKey`). The text stays in the timeline, which can be archived when
  retention ends, while the audit trail still proves exactly what was said. Without the key, a reader of the audit
  table cannot test a guess such as a phone number; destroying the key at the end of retention makes every
  fingerprint permanently unlinkable to any text (crypto-shredding), without touching the append-only table. The API
  refuses to start without a key outside development. An earlier version used an unkeyed SHA-256, which was only
  pseudonymisation; review finding M5 led to the change before release.
- The database allows each position in a chain once, so two writers cannot fork it. A save that fails leaves no audit
  record behind, so a retry audits each event once.

## What the chain does and does not prove

It detects any record changed, inserted, deleted or reordered inside a chain, and pinpoints the first broken record.
It cannot, on its own, detect the newest records being removed, or a whole chain rewritten by someone able to bypass
the database's rules, because SHA-256 has no secret: anyone with that access can recompute the hashes.

**Designed, not built:** a scheduled job copies each chain's latest position and hash, signed, to write-once storage
(S3 Object Lock in AWS). Verification then compares the database with that copy, which closes both gaps. An HMAC with a
key held outside the database was considered; it protects against a database administrator but not against someone
with the application's secrets, and it makes independent verification need the key.

## Options rejected

| Option | Why not |
|---|---|
| Rules in the application or UI only | A race or a direct SQL change could break them; the database must hold the hard limits |
| Full event sourcing | Same audit value, much more complexity |
| One global audit chain | Serialises every write in the system |
| Hashing with the JSON library's default output | Escaping can change between versions and other tools cannot reproduce it |
| Free text copied into the audit trail | Personal information in a table that can never be changed |
| One dispute window for every channel | Contradicts the debit order rules in force since April 2026 |

## Consequences

- Positive: the rules are proven by about 300 fast unit tests; the database controls by about 50 tests against real
  PostgreSQL that also prove each refusal; the audit format is independently verifiable.
- Negative: the database tests need Docker (or a local PostgreSQL via `TEST_POSTGRES_CONNECTION`). Changing the
  canonical form is impossible once hashes are stored, so it was fixed before the first release.
- Revisit if: dispute volume needs sharding (the key would be the customer id), or the signed copy of chain heads is
  built, which changes what the README may claim.
