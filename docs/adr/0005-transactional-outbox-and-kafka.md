# ADR-0005: A transactional outbox, relayed to Kafka by one worker in order

- **Status:** Accepted
- **Date:** 2026-12-11
- **Deciders:** John-Sebastian Mphuthi

## Context

When a dispute changes, other parts of the bank need to know: the client gets an SMS or push message when a date moves
or a decision is made, and reporting, fraud and complaints teams want the same facts. Kafka is the bank's event
backbone, so dispute events go there.

The change and the event must not disagree. Writing to PostgreSQL and then publishing to Kafka has two failure modes:
the database commits and the publish fails (the client is never told), or the publish succeeds and the database rolls
back (the client is told about something that did not happen). A distributed transaction across both is not available
and would tie the API's availability to Kafka's.

The client must be told things in the order they happened: "we need more information" must not arrive after "your
dispute was upheld".

Messages leave the bank's core systems and reach notification providers. The threat model requires that they carry a
reference, never amounts, merchant names or anything a person typed.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| Publish to Kafka in the request, after the commit | Simple | An event is lost whenever the publish fails after the commit; the API slows down or fails when Kafka does |
| Change data capture (Debezium reading the write-ahead log) | No application code for publishing; nothing missed | Another platform to run, logical replication rights on the database, and the event shape is the table's shape unless transformed |
| Transactional outbox: the event is a row written in the same transaction, a relay publishes it | The change and the event commit or fail together; the API does not depend on Kafka; the event shape is a contract we own | A relay to run; delivery is at least once, so consumers must ignore repeats |

## Decision

We chose **a transactional outbox with one relay publishing to Kafka**.

**Writing.** Every new timeline event becomes one outbox row, added by `DisputesDbContext` in the same transaction as
the change and its audit record. Nothing in the request path talks to Kafka.

**The contract.** `DisputeEventV1` in `src/Contracts`, published to the topic `disputes.dispute-events.v1` with the
dispute id as the message key, so all of one dispute's events go to the same partition, in order. It carries the
event id, type, sequence, the dispute's id, reference, client id, status and resolution date after the change, the
outcome if there is one, the channel, the time, and the title the client sees on their timeline (one source of
wording, ADR-0004). It never carries descriptions, amounts, merchant names, card digits, questions or answers. A
change that breaks consumers is a new version and a new topic. A test compares the serialised contract with a
checked-in example, so a change cannot slip through.

**Least privilege.** The API's role may only insert the message fields. It cannot read the outbox, mark a message
published or delete one. A separate role, `disputes_relay`, may read the outbox and record delivery, and cannot read
disputes at all.

**Relaying, in order.** Each row stores its place among the messages with the same key (`key_sequence`, the
dispute's timeline sequence), unique per key. The relay sends a message only when every earlier message for the same
key has been sent or set aside, and otherwise works in the order rows were written. It does not rely on the write
order within one save: a test showed EF Core inserts the rows of one save in key order, not in the order they were
added, so two events from one request could be written "urgent" first and "lodged" second.

Messages go out with an idempotent Kafka producer (`acks=all`, and the same partitioner as Kafka's Java clients) and a
row is marked published only after Kafka confirms it. Configuration may add only security settings; anything that
could change delivery, order or partitioning stops the worker at start-up.

Two kinds of failure are told apart. **Kafka unavailable or misconfigured** (unreachable, no leader, a missing topic, a
fatal producer error) is not a message's fault: nothing is recorded against the messages, and the relay pauses with a
growing wait until Kafka is back, so an outage of any length keeps every dispute's order and sets nothing aside. A fatal
producer error also stops the worker, so the orchestrator starts a fresh one. **Kafka refusing a message itself**
(too large, invalid) is retried with that message's own backoff, holding back only its dispute. Only one relay works at a time: each instance tries to take a PostgreSQL advisory lock, and the others wait as
standbys. Throughput is not a concern at this volume, and one active relay keeps the order simple to reason about.

**Two writers, one conflict.** Two people saving the same version of a dispute both add its next event. The version
check, the audit chain position and the outbox order can each be the first to refuse the second save, depending on
the order EF Core sends the statements in. All three are reported the same way, as a concurrency conflict, so the
client always gets 412 and reloads.

**Delivery is at least once.** A relay can publish a message and stop before recording it, so the next one publishes
it again. Every message has a stable id, the event id, and consumers ignore ids they have processed.

**A message Kafka keeps refusing** would block everything behind it in its dispute. After a configured number of
refusals it is set aside, an alert fires, and the dispute's later events go on. An operator fixes the cause and sends
it again, after newer events; consumers apply state by `sequence` (docs/events), which also covers the rare late
arrival when the active relay changes while a message is in flight.

**Trace context** from the request is stored with the row and sent as Kafka headers, so a trace follows a change from
the browser, through the API and the relay, to the consumers.

## What building it taught us

- **Order within one save.** EF Core inserted the rows of one save in key order, not the order they were added. Hence
  `key_sequence` and the per-key rule above; a test writes rows in the wrong order on purpose.
- **The bytes on the wire.** The payload was first stored as `jsonb`, which gives back its own rendering: keys
  reordered, spaces added. A test now checks the message sent is exactly what the contract serialiser wrote, and the
  column is `json`, which keeps the text (second outbox migration).
- **Times in UTC.** The domain works in South African time; the first messages carried `+02:00`. Messages now carry
  UTC, as the contract says, and a test checks it.
- **Releasing the leader lock.** The lock belongs to a database session. Npgsql resets a pooled connection's session
  only when it is next used, so a "closed" lease would have kept the lock in the pool. The relay's connections are not
  pooled, and a test proves a standby takes over the moment the active relay lets go. Killing the active relay's
  process (tried by hand) has the same effect: PostgreSQL ends the session and the standby takes over.

## What the blind review changed

An independent review of the first version found no critical problems and one high one. The relay counted every
failure against the message, so an outage of about 25 minutes would have set aside the first events of every
dispute, and their later events would have overtaken them. Outages and message faults are now handled apart, as above,
with a test that keeps Kafka down for three hours. Medium findings fixed with it: a fatal producer error now restarts
the worker; the database uses TCP keepalives, so a dead relay's lock is released in about half a minute, not two
hours; every instance reports the backlog on the database's clock, with an `outbox.active` gauge to alert on when no
relay is active; and the consumer guide no longer promises arrival order. Smaller ones: only the dispute topic can be
queued, the relay removes sent messages only through a function that keeps everything else, no system role may inherit
rights through membership, the documented event names match the wire, and hardship events are marked for the bank's
own systems only.

## Consequences

- Positive: the API keeps working when Kafka is down; events wait in PostgreSQL and go out in order when it returns.
- Positive: a change and its event can never disagree, and a compromised API cannot read the queue or hide an event.
- Negative: events arrive seconds later than the change, not instantly. The relay's lag (age of the oldest unpublished
  row) is a metric with an alert.
- Negative: consumers must deduplicate. The notifications service keeps the ids it has handled.
- Negative: published rows must be removed. The relay deletes them after a retention period.

## What would change our mind

A volume where one relay cannot keep up (thousands of changes a second), or a platform team already running change
data capture, would move us to Debezium or to several relays each owning a share of disputes.
