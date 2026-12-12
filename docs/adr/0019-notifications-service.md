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
- **Never something that is no longer true.** A late event must not undo what the client was told. "We need more
  information" arriving after "resolved in your favour" would be worse than saying nothing. But a late message that is
  still true must still go out: a request for information set aside by the relay and sent after a hardship flag is
  something the client has to act on.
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
We also considered waiting between attempts inside the handler. Rejected after review: a consumer that stops polling
for longer than `max.poll.interval.ms` (five minutes) is removed from its group, so a long outage would add a
rebalance storm on top.

For late events, we first sent nothing older than the latest event seen. Rejected after review: silent events
(hardship, a case being claimed) move that mark too, so a late request for information would be dropped and the
dispute later declined for no answer.

## Decision

A separate service, `src/Notifications`, in its own consumer group `notifications`, with its own schema and login.

- **Commit after handling.** Automatic commit and automatic offset storing are off. An offset is committed only once
  the event's records are saved. Any failure that is not the message's fault, such as the database being unreachable,
  pauses the message's partition and rewinds it to the message, to be tried again after 1 second, doubling up to a
  minute. Nothing behind it is skipped or committed, and the consumer keeps polling, so it stays in its group however
  long the outage lasts.
- **Once per event.** The event id is the primary key of `processed_messages`. The handler checks it first, and when
  two consumers race during a rebalance, the key decides: the loser is told it is a repeat, or retried, and sees the
  record. The record, the progress and the messages are saved in one transaction.
- **Only what is still true.** `dispute_progress` keeps, per dispute, the highest `sequence` seen, the status as of
  that event, and the sequence of the last event the client was sent a message for, with optimistic concurrency on the
  row. The newest event is always acted on. A late one is sent only if the dispute is still in the status it describes
  (hardship and date changes do not move the status; a decision or a withdrawal do) and the client has not been told
  anything newer; otherwise it is recorded as stale and nothing is sent. A gap does not hold later events back, as the
  events guide asks.
- **Templates, not event text.** Each message is built from a template per event type, with the reference and dates
  only, and fits one SMS (160 characters, also checked by the database). Hardship, internal steps (a case being
  claimed, a credit sent for approval) and the client's own actions (answering, withdrawing) send nothing. A test
  fails if an event type has no deliberate decision.
- **Unreadable messages go to a dead-letter topic,** `disputes.dispute-events.v1.notifications-dlq`, with the original
  key, value and headers, plus the reason and the source topic, partition and offset. The consumer then carries on.
  "Unreadable" includes well-formed JSON with a value that would fail on every attempt or is not what it claims to be:
  a reference that is not a dispute reference, an empty customer, a status or event name that is not a plain word, or
  a promised date outside 2000 to 2100. Retrying those would stop their partition for good. The reason is stripped of
  control characters and capped before it is logged or sent as a header. The topic keeps messages for seven days, no
  longer than the events themselves, since a message there can be a hardship event.
- **Least privilege.** The login is in `notifications_app`, which can insert into its three tables and update only the
  two progress columns. It cannot update or delete a message, read the disputes schema or the outbox, or change the
  schema. Migrations run as a one-off job as the owner ([ADR-0013](0013-migrations-as-a-one-off-job.md)).
- **Kafka settings** from configuration are limited to `security.protocol`, `sasl.*` and `ssl.*`, as for the worker,
  so configuration cannot turn on automatic commit. Within those, settings that load a native library or run a program
  (`ssl.engine.location`, `ssl.providers`, `sasl.kerberos.kinit.cmd`) are refused, and the broker's certificate name is
  always checked.

"Sending" is simulated: the service records each SMS and push message in `notifications.notifications`. Calling a real
provider is designed, not built (see consequences).

## Consequences

- A client hears about each change once and never about hardship, even if events repeat or the service crashes
  halfway. A late event is sent only while it is still true, so the client is never told something that the dispute
  has moved on from. The price: a late "received" after a case was claimed sends nothing, since the dispute is no
  longer just received; the client already saw the dispute and its date in the app when they lodged it.
- A database outage pauses notifications and loses nothing; they catch up when it returns. Consumer lag is the signal
  ([operations](../operations.md#notifications)). A message that keeps failing for a reason nobody foresaw is retried
  forever, holding back only its own partition; `notifications.retries` is the alert, and an operator decides.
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
