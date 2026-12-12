# ADR-0019: A notifications service that consumes dispute events, commits after handling and sends each event once

- **Status:** Accepted
- **Date:** 2026-12-12
- **Deciders:** John-Sebastian Mphuthi

## Context

Clients complain most about not knowing where a dispute stands ([customer research](../customer-research.md)). The
dispute rules already produce what they need to hear: the dispute was received, the bank needs more information, the
date moved, the decision. Every change reaches Kafka in order per dispute through the outbox
([ADR-0005](0005-transactional-outbox-and-kafka.md)), with delivery at least once.

Telling the client is a side effect that must not slow down or fail a dispute. An SMS provider that is slow or down
must never be the reason a client cannot lodge a dispute. It also has rules of its own:

- **Once.** A repeated event must not send a second SMS.
- **Never backwards.** A late event must not undo what the client was told. "We need more information" arriving after
  "resolved in your favour" would be worse than saying nothing.
- **Nothing private through a third party.** SMS and push go through outside providers. Hardship (ADR-0005, and the
  [events guide](../events/README.md#hardship-events-stay-inside-the-bank)) and anything a person wrote must never
  reach them.
- **Nothing lost.** A crash or a database outage must not drop a notification.

## Options considered

1. **Send from the disputes API, after saving.** Simplest, but it puts the provider in the request path, and a crash
   between saving and sending loses the message. Rejected: this is what the outbox exists to avoid.
2. **A consumer with Kafka's automatic offset commit.** Offsets are committed on a timer, whether or not the event
   was handled. A crash after the commit and before the save loses the event. Rejected.
3. **A consumer that commits after handling, with its own record of what it handled.** The event is read again after
   any failure, and the record makes the repeat harmless. Chosen.

For messages it cannot read, we also considered retrying them like any other failure (one bad message would stop its
whole partition forever) and dropping them with a log line (the evidence is gone). We chose a dead-letter topic.

For database failures, we considered sending them to the dead-letter topic too. Rejected: during an outage every
event would be moved aside, and the service would come back with nothing to do and a topic full of good messages.

## Decision

A separate service, `src/Notifications`, in its own consumer group `notifications`, with its own schema and login.

- **Commit after handling.** Automatic commit and automatic offset storing are off. An offset is committed only once
  the event's records are saved. Any failure, including the database being unreachable, is retried for the same
  message, waiting 1 second and doubling up to a minute, so nothing behind it is skipped and nothing is committed.
- **Once per event.** The event id is the primary key of `processed_messages`. The handler checks it first, and when
  two consumers race during a rebalance, the key decides: the loser is told it is a repeat, or retried, and sees the
  record. The record, the progress and the messages are saved in one transaction.
- **Never backwards.** `dispute_progress` keeps the highest `sequence` acted on per dispute, with optimistic
  concurrency on the row. An event at or below it is recorded and nothing is sent. A gap does not hold later events
  back, as the events guide asks.
- **Templates, not event text.** Each message is built from a template per event type, with the reference and dates
  only, and fits one SMS (160 characters, also checked by the database). Hardship, internal steps (a case being
  claimed, a credit sent for approval) and the client's own actions (answering, withdrawing) send nothing. A test
  fails if an event type has no deliberate decision.
- **Unreadable messages go to a dead-letter topic,** `disputes.dispute-events.v1.notifications-dlq`, with the original
  key, value and headers, plus the reason and the source topic, partition and offset. The consumer then carries on.
- **Least privilege.** The login is in `notifications_app`, which can insert into its three tables and update only the
  two progress columns. It cannot update or delete a message, read the disputes schema or the outbox, or change the
  schema. Migrations run as a one-off job as the owner ([ADR-0013](0013-migrations-as-a-one-off-job.md)).
- **Kafka settings** from configuration are limited to `security.protocol`, `sasl.*` and `ssl.*`, as for the worker,
  so configuration cannot turn on automatic commit.

"Sending" is simulated: the service records each SMS and push message in `notifications.notifications`. Calling a real
provider is designed, not built (see consequences).

## Consequences

- A client hears about each change once, in order, and never about hardship, even if events repeat, arrive late or
  the service crashes halfway.
- A database outage pauses notifications and loses nothing; they catch up when it returns. Consumer lag is the signal
  ([operations](../operations.md#notifications)).
- One unreadable message is moved aside, not lost, and does not hold up others.
- Each dispute's events are on one partition, so instances split the work without breaking order. More instances than
  partitions (three) leave the extras idle.
- **Not built yet:** calling real SMS and push providers. That adds an outbox of its own in this service (record the
  message, then a sender with a timeout, retries for transient errors, a circuit breaker and the provider's
  idempotency key), so a slow provider delays only notifications.
- `processed_messages` grows with every event. It is small (an id, a key, a number and a time per event) and needs a
  retention job once the volume calls for it; the record must be kept at least as long as the topic keeps events.

## What would change our mind

- If clients must be told within seconds and the consumer lag says they are not, more partitions and instances.
- If another team needs the same records (for example a "messages we sent you" screen), a read API on this service,
  not a shared table.
