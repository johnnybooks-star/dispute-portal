# ADR-0029: Sending notifications from an outbox, through a resilient client

- **Status:** Accepted
- **Date:** 2026-12-16
- **Deciders:** John-Sebastian Mphuthi

## Context

The notifications service decided what to tell the client and recorded it (ADR-0019), but sending was simulated: the
record was the end of the line. Sending means calling the bank's messaging gateway, another team's system that is
sometimes slow, sometimes down and sometimes rate-limits us. Three things must hold while it misbehaves: reading
dispute events must not slow down, no message may be lost, and no client may get the same message twice. A message
that arrives too late to be true, or a day late, is worse than none.

## Decision

1. **The notifications table is the outbox.** The handler writes each message with the event that caused it, in one
   transaction, as before. Each row now also records its delivery: `status` (Pending, Sent, Failed, Expired,
   Superseded), `attempts`, `next_attempt_at`, `sent_at`, `provider_message_id` and `last_error`. The service's role may
   update those columns only, so who a message is for and what it says can never change after it is written.
2. **A sender in the background** takes due messages oldest first with `FOR UPDATE SKIP LOCKED` and leases them by
   moving `next_attempt_at` forward, in one statement, instead of holding a transaction open across network calls. Two
   instances share the work without taking the same message; if one stops, its batch is due again when the lease ends.
   A new message wakes the sender at once; otherwise it looks every two seconds.
3. **A resilient client.** Each call has a 5-second timeout; a circuit breaker opens when half of at least ten calls
   in 30 seconds fail, and calls stop for 30 seconds. The client never retries by itself: a failed message waits in
   the outbox, from 30 seconds and doubling to 30 minutes, with a fifth either way of jitter, or longer if the gateway
   asks with `Retry-After`. Retries kept in the database survive restarts and cannot pile up in memory.
4. **What is retried.** Timeouts, unreachable, 5xx, 429 and 408 wait and try again. So do 401 and 403: a wrong or
   rotating key is our mistake, and throwing a client's message away for it would punish them. Any other 4xx fails
   the message for good. A message skipped because the circuit is open keeps its attempt count.
5. **Never twice.** The notification's id is the `Idempotency-Key`. If the gateway accepts a message but the answer is
   lost, the retry gets the first answer back and nothing new is sent.
6. **Only while still worth sending.** A message replaced by a newer one about the same dispute on the same channel is
   superseded, so after an outage the client gets the decision, not a stale "we received your dispute" first. A message
   not sent within 24 hours expires.
7. **The contract** (`MessagingApiV1` in Contracts) names the client by id, never a phone number or device token: the
   bank's messaging gateway knows where to deliver. The bank simulator serves the same contract on its own port, with
   switchable faults, and records a message before any injected delay, so "accepted but the answer was lost" really
   happens in tests.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| The notifications table as an outbox (chosen) | One transaction for event, decision and message; nothing new to run | Delivery columns in a table that was append-only; limited to them by column grants |
| Send in the Kafka consumer, then commit the offset | No extra table work | A slow gateway stalls the partition and every dispute behind it; a crash after sending resends |
| In-memory retries with Polly | Simple | Lost on restart; retries bunch up in seconds instead of spreading over minutes |
| Hold the rows locked while sending | No lease column needed | A database connection and transaction held open for every network call, up to minutes |
| A message queue for sending (another Kafka topic) | Scales separately | Another topic, consumer group and dead-letter path to run for what PostgreSQL already does at this volume |

## Consequences

- A gateway outage delays messages and loses none. The age of the oldest unsent message is a metric, and an alert pages
  after five minutes; a message that fails or expires opens a ticket.
- The objective "the client is told within 60 seconds" is now measured on messages sent, not recorded.
- A key the gateway refuses keeps every message waiting, with an error log, until it is fixed, or until messages expire
  after a day.
- Messages written before this change start as Pending and are sent, or expire if older than a day.
- Two compose instances and any number of pods can run the sender together.

## How it is proven

- `NotificationSenderTests`, against the simulator over real HTTP in memory and a real database: a message is sent once
  and recorded with the provider's id; a failure waits and is sent when due; a retry after a lost answer reaches the
  client once (broken once, with a fresh key per attempt, and it failed); a refused message fails and is never tried
  again; refused credentials keep it waiting; the circuit opens and the rest wait without calling the gateway; an old
  message expires; a replaced message is superseded (broken once, with the check switched off, and it failed); two
  senders send 30 messages exactly once; back-off doubles and caps; logs never carry a message or its recipient.
- `MessagingProviderContractTests`: the key, the idempotency key, a repeat and a reused key behave as the contract says.
- `NotificationsPermissionTests`: the service cannot change a message's recipient, channel, text or time; the database
  refuses "Sent" without the provider's id.
- CI, on the compose stack: a lodged dispute's SMS and push are sent through the simulator; with the gateway down, a new
  dispute's messages wait with the failure recorded and are sent once it is back. On kind, the chart sends through
  the simulator too. The two new alerts have promtool unit tests.
