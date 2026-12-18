# ADR-0022: Help the client and gather evidence before a consultant picks a dispute up

- **Status:** Accepted
- **Date:** 2026-12-15
- **Deciders:** John-Sebastian Mphuthi

## Context

Testing the demo, a client wrote "I cancelled this subscription" and chose "I didn't make or authorise this payment".
The dispute was accepted as lodged, so a consultant would have had to spot the mismatch, reclassify it and gather
the evidence by hand. A wrong reason sends the case down the wrong path (a fraud investigation instead of a
cancellation check) and costs the client time. Much of the first look at a dispute is mechanical: does a second,
identical payment exist; were there earlier payments to the same merchant.

Constraints: the client's words are personal information (POPIA), every client-facing text is recorded so the bank
can prove what it said, the synchronous path stays lean, and nothing may block a client from lodging.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| A language model classifies the description | Understands free text well | Sends the client's words to a third party; answers vary between runs; hard to test or explain to a regulator |
| Refuse a lodging whose words do not fit the reason | Forces the right reason | Blocks a client who may be right; a rule that refuses people on a guess |
| Plain phrases per reason, suggesting only; checks on the client's own transactions at lodging | Explainable, deterministic, tested; words never leave the bank; never blocks | Misses unusual wording; cannot read negation ("I didn't cancel") |
| Run the transaction checks later in the worker | Keeps lodging to one write | The client would not see the result on the confirmation screen; needs a new consumer for one read |

## Decision

We chose **plain phrases that only suggest, and checks on the client's own transactions at lodging**.

- **Reason check** (`ReasonCheck`): before lodging, the form asks `POST /api/v1/disputes/reason-check`. When the
  words clearly point to another reason that applies to the transaction, and do not fit the chosen one at all, the
  client sees a kind suggestion and decides: use it, or keep their choice and lodge. Phrases are matched as whole
  words and ignored straight after a negation ("I didn't cancel"). Nothing is suggested that would return less money
  than the client's choice: a fraud victim who writes "this is a scam" must not be nudged to "tricked into paying",
  which has no provisional credit. Ties, weak signals and oversized text give no suggestion. Nothing is stored.
- **Automatic checks** (`AutomaticChecks`): at lodging, for a duplicate charge the system looks for a payment of the
  same amount to the same merchant within three days; for a cancelled subscription, for earlier payments to the
  merchant. What it found is recorded on the timeline as `AutomaticChecksCompleted`, written for the client, with
  what happens next. Reasons where a finding could read as an accusation (a payment the client says they did not
  make) have no check; the consultant sees the transactions anyway.

## Consequences

- Positive: fewer misfiled disputes; the consultant starts with the evidence; the client sees work done straight
  away; every suggestion and finding is explainable and tested.
- Negative, or costs we accept: lodging makes one more read of the client's transactions; phrase lists need care
  as wording changes; negation is not understood, which is acceptable because a suggestion never binds.
- Follow-ups: measure how often suggestions are accepted, by reason, and tune the phrases; add checks when real
  evidence sources exist (the ATM's cash count for "cash not dispensed", the merchant's delivery record).

## What would change our mind

If accepted suggestions are rare, or clients often keep a reason a consultant later changes, the phrases are not
doing their job and a classifier run inside the bank's own boundary is worth its cost. If core banking reads become
slow, the transaction checks move to the worker.
