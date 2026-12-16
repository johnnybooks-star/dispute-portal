# Dispute events

Every change to a dispute is published as an event, for notifications, reporting and other teams. The design is in
[ADR-0005](../adr/0005-transactional-outbox-and-kafka.md).

## Topic and message

| | |
|---|---|
| Topic | `disputes.dispute-events.v1` |
| Key | The dispute id. All of one dispute's events are on one partition. |
| Value | JSON, as in [dispute-event-v1.json](dispute-event-v1.json). The C# type is `DisputeEventV1` in `src/Contracts`. |
| Headers | `message-type: dispute-event.v1`, `message-id` (the event id) and `traceparent` (W3C trace context) |

| Field | Meaning |
|---|---|
| `eventId` | Unique, and the same on every redelivery. Use it to ignore repeats. |
| `eventType` | What happened; one of the values below |
| `disputeId`, `reference` | The dispute, and the reference the client knows |
| `customerId` | The client, to find how to reach them. An identifier, never contact details. |
| `sequence` | The event's number in the dispute's timeline: 1, 2, 3, with no gaps in the timeline itself |
| `status`, `outcome`, `resolutionDueAt` | Where the dispute stood once the change that recorded this event was saved |
| `clientTitle` | The wording the client sees for this event on their own timeline in the app |
| `channel` | How the client was in touch: `Online`, `Chat`, `CallCentre`, `Branch`, or `Workbench` and `Automated` for staff and system steps |
| `occurredAt` | When it happened, in UTC |
| `answerDueAt` | While the bank waits for the client's answer, when it is due, in UTC; otherwise null. Optional: added after the first release, so older messages leave it out |

## Event types

| `eventType` | What happened |
|---|---|
| `DisputeSubmitted` | The dispute was lodged |
| `CaseClaimed` | A consultant started reviewing it |
| `InformationRequested` | The bank asked the client a question |
| `InformationProvided` | The client answered |
| `InformationRequestExpired` | The client did not answer in time, so the dispute was declined |
| `DisputeWithdrawn` | The client withdrew it |
| `DisputeUpheld` | Decided in the client's favour |
| `CreditApprovalRequested` | A second person was asked to approve the refund (an internal step) |
| `CreditApproved` | The second person approved the refund |
| `CreditRejected` | The second person did not approve it, so the dispute was declined |
| `DisputeDeclined` | Decided against the client |
| `DisputeAppealed` | The client appealed a decline |
| `DisputeClosed` | The dispute ended; `outcome` says how |
| `ResolutionDateChanged` | The date the client was promised moved; `resolutionDueAt` is the new date |
| `HardshipDeclared` | The client said they cannot cover essentials without this money (see below) |
| `HardshipRemoved` | The client withdrew that statement |
| `EvidenceAdded` | The client added a supporting document. No message is sent: they just did it. The event carries no file name or content; staff open the document from the case ([ADR-0030](../adr/0030-supporting-documents.md)) |
| `AutomaticChecksCompleted` | At lodging, the system checked the client's own transactions (for a duplicate charge, the matching payment; for a cancelled subscription, the earlier payments) and recorded what it found. No message is sent: the client sees it on the confirmation screen |

A test checks this table against the event types the disputes service records, in both directions.

## What a consumer must do

- **Ignore repeats.** Delivery is at least once. Keep the `eventId`s you have handled and skip them.
- **Apply state by `sequence`, not by arrival.** Events normally arrive in `sequence` order for a dispute, but not
  always. A message the relay set aside after repeated refusals is sent again only after an operator fixes the cause,
  by which time later events have gone out. When the active relay changes, a message the old one had already handed
  to Kafka can arrive just after the new relay's next one. So treat `status`, `outcome` and `resolutionDueAt` as the
  latest only if `sequence` is higher than the last one you applied for that dispute.
- **Expect gaps.** A gap in `sequence` means an event was set aside or has not arrived yet. Events from before the
  outbox existed were never published. Do not wait for a gap to fill before acting on later events.
- **Ignore properties you do not know.** Adding an optional property is the only change made to v1. Anything else is
  a new version on a new topic, published alongside v1 until every consumer has moved.

## What is never in a message

Amounts, merchant names, card digits, account numbers, descriptions, questions, answers or anything else a person
wrote. A test fails if the contract gains a property that could hold them, and another checks real messages for the
values of a dispute that has them all.

## Hardship events stay inside the bank

`HardshipDeclared` and `HardshipRemoved` say that a client cannot cover essentials. That is information about their
financial vulnerability, so it is published only for the bank's own systems: reporting on how many clients in hardship
are waiting, and their priority. It must never reach a third party. A service that sends messages through an outside
provider (SMS, push, email) does not send anything for these two events, and never uses `clientTitle` as message text:
it builds each message from a template for the event type, with the reference and dates only.

## Consumers

| Consumer | Group | What it does | Unreadable messages |
|---|---|---|---|
| Notifications ([ADR-0019](../adr/0019-notifications-service.md)) | `notifications` | Records the client's SMS and push message per event, from templates; nothing for hardship | `disputes.dispute-events.v1.notifications-dlq`, kept 7 days, like the events |

## Replaying

There is no replay from the outbox: sent messages are removed after seven days, and what was sent is the topic's to
keep (seven days in the development stack). A set-aside message is still in the outbox until an operator sends it
again (see the [operations guide](../operations.md#the-outbox-relay)).
