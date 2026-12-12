# Dispute events

Every change to a dispute is published as an event, for notifications, reporting and other teams. The design is in
[ADR-0005](../adr/0005-transactional-outbox-and-kafka.md).

## Topic and message

| | |
|---|---|
| Topic | `disputes.dispute-events.v1` |
| Key | The dispute id. All of one dispute's events are on one partition, in the order they happened. |
| Value | JSON, as in [dispute-event-v1.json](dispute-event-v1.json). The C# type is `DisputeEventV1` in `src/Contracts`. |
| Headers | `message-type: dispute-event.v1`, `message-id` (the event id) and `traceparent` (W3C trace context) |

| Field | Meaning |
|---|---|
| `eventId` | Unique, and the same on every redelivery. Use it to ignore repeats. |
| `eventType` | What happened, for example `Submitted`, `InformationRequested`, `ResolutionDateChanged`, `Declined`, `Closed` |
| `disputeId`, `reference` | The dispute, and the reference the client knows |
| `customerId` | The client, to find how to reach them. An identifier, never contact details. |
| `sequence` | The event's number in the dispute's timeline: 1, 2, 3, with no gaps |
| `status`, `outcome`, `resolutionDueAt` | Where the dispute stands once the change was saved |
| `clientTitle` | The wording the client sees for this event on their timeline. Use it, so every channel says the same thing. |
| `channel` | How the client was in touch: `Online`, `Chat`, `CallCentre`, `Branch`, or `Workbench` and `Automated` for staff and system steps |
| `occurredAt` | When it happened, in UTC |

## What a consumer must do

- **Ignore repeats.** Delivery is at least once. Keep the `eventId`s you have handled and skip them.
- **Expect order per dispute, not across disputes.** Within one dispute, `sequence` only goes up. A gap means an
  event was set aside by the relay after repeated failures; an operator will republish it.
- **Ignore properties you do not know.** Adding an optional property is the only change made to v1. Anything else is
  a new version on a new topic, published alongside v1 until every consumer has moved.

## What is never in a message

Amounts, merchant names, card digits, account numbers, descriptions, questions, answers or anything else a person
wrote. A test fails if the contract gains a property that could hold them, and another checks real messages for the
values of a dispute that has them all.
