# ADR-0001: Build the Transactions Dispute Portal brief

- **Status:** Accepted
- **Date:** 2026-12-10
- **Deciders:** John-Sebastian Mphuthi

## Context

The assessment offers three full-stack briefs: an appointment booking system, a transactions dispute portal and a
business invoice tracker. The role is Senior Full Stack Engineer III in Capitec Insurance, working with C# and .NET,
React and TypeScript, PostgreSQL, Kafka, AWS and Kubernetes in an event-driven, microservice architecture. The
submission is the main evidence of seniority, so the chosen brief should force real design decisions, not just CRUD.

## Options considered

Each brief was scored from 1 to 5 against weighted criteria.

| Criterion (weight) | Appointment booking | Dispute portal | Invoice tracker |
|---|---|---|---|
| Fit to the job specification (25%) | 3 | 5 | 3 |
| Fit to my experience: transactional, CRM and risk platforms at FNB (20%) | 2 | 5 | 3 |
| Domain depth: state machine, money movement, compliance, concurrency (20%) | 2 | 5 | 3 |
| Natural need for idempotency, sagas, dead letter queues, audit and locking (15%) | 2 | 5 | 3 |
| Business value to Capitec (10%) | 2 | 5 | 3 |
| Delivery risk, where 5 is lowest risk (10%) | 5 | 3 | 4 |
| **Weighted score** | 2.55 | **4.80** | 3.10 |

## Decision

We chose the **Transactions Dispute Portal**.

A dispute follows the same lifecycle as an insurance claim: the client lodges it with evidence, an agent assesses it,
a decision is made, money may move, the client is kept informed, the outcome can be appealed and every step must be
auditable. Building it shows the skills a claims platform needs, on a domain that matches my background in
transactional processing, CRM and risk systems.

The brief also creates genuine engineering problems: preventing duplicate disputes and double credits, coordinating
work between clients and agents, moving money safely across systems and keeping a tamper-evident history.

## Consequences

- Positive: the design discussion maps directly onto the role, and the case-management core could be reused for
  funeral, life and credit claims.
- Negative: this is the largest of the three briefs and carries the most delivery risk. We manage that by building in
  small, tested increments, keeping a cut list of lower-value features, and shipping a single-container demo early.
- Follow-up: record the architecture decisions in ADR-0003 onwards.

## What would change our mind

A deadline too short to deliver the money-moving flow with proper tests. In that case the invoice tracker would be the
safer choice.
