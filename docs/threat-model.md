# Threat model

What can go wrong in the Dispute Portal as it is built today, what stops it, and the test that proves each control.
Threats that only apply to parts not built yet (sign-in, evidence uploads, agent screens, real SMS and push providers) are listed at the end
with the control planned for them, so nothing is claimed that the code does not do.

Reviewed: 12 December 2026, after the notifications service; first reviewed after the customer flow, with two
independent reviews of the code. Review this document
whenever a new flow or trust boundary is added.

## What is being protected

| Asset | Why it matters |
|---|---|
| A client's transactions and disputes | Personal information under POPIA; another client must never see or change them |
| The outcome of a dispute | Money moves on it; a wrong decision is a financial loss or an unfair outcome |
| The timeline and audit trail | Evidence for the client, the ombud and regulators that the bank kept its promises |
| What the client was told | Dates, reasons and next steps are promises the bank can be held to |
| Secrets: database passwords, the audit fingerprint key | Each one unlocks the assets above |

## Data flow and trust boundaries

```mermaid
flowchart LR
  browser([Browser]) -- "1. internet: HTTPS in production" --> gateway[Gateway]
  gateway -- "2. internal network, identity header" --> api[Disputes API]
  api -- "3. least-privilege login" --> db[(PostgreSQL)]
  api --> core[Core banking, simulated]
  migrate[Migrate job] -- "schema owner, once per release" --> db
```

1. **Browser to gateway.** Everything from the browser is untrusted: paths, headers, bodies, the identity it claims.
2. **Gateway to API.** The API trusts one thing from the gateway, the client's identity, and is reachable only through
   the gateway.
3. **API to database.** The API connects with a login that cannot change the schema, delete disputes or rewrite
   history. Only the one-off migrate job uses the owner.

## Threats and controls (STRIDE)

| Threat | Example | Control | Proof |
|---|---|---|---|
| Spoofing | The browser sends `X-Customer-Id` of another client | The gateway removes any identity header from the browser on every route and sets the signed-in client's; the API refuses requests without one | `IdentityTests.The_gateway_replaces_a_customer_id_sent_by_the_browser_with_the_signed_in_client`, `CustomerFlowTests.Requests_without_a_signed_in_client_are_refused` |
| Spoofing | A request with a forged `Host` header | Allowed host names only | `SecurityHeadersTests.Requests_for_unknown_host_names_are_rejected` |
| Spoofing | The caller claims another address, host or scheme, or asks for another method or path (`X-Original-For`, `True-Client-IP`, `X-HTTP-Method-Override`, `X-Original-URL` and others) | The gateway removes headers only a trusted proxy may write and overwrites the standard forwarding headers | `ForwardedHeaderTests` |
| Information disclosure | Health and readiness probed from the internet | Health answers only on a management port that is never published, judged by the port the connection arrived on, not the `Host` header | `ManagementPortTests`; the demo job in CI checks the published port returns 404 |
| Tampering | A client disputes or changes someone else's dispute by id | Every query filters by client and id; not yours is 404, so existence is not confirmed | `CustomerFlowTests.Another_client_never_sees_or_changes_someone_else_s_dispute` |
| Tampering | A client disputes a transaction that is not theirs | The transaction is fetched from core banking for that client only | `ClientDisputes.SubmitAsync`; same test as above |
| Tampering | Two tabs, or a client and a consultant, change a dispute at once | `If-Match` with the dispute's version is required (428) and checked (412), backed by the database's version check | `CustomerFlowTests.Changes_need_the_current_version_so_nothing_is_overwritten`, `CustomerFlowTests.A_version_that_is_not_a_specific_version_is_refused_as_missing` |
| Tampering | Someone with database access edits or deletes history | Append-only triggers on the timeline and audit trail, including TRUNCATE on every partition; the application role holds no UPDATE or DELETE privilege on them | `DatabasePermissionTests.Nobody_can_change_or_remove_the_audit_trail_not_even_the_owner`, `DatabasePermissionTests.The_application_role_holds_no_privilege_to_rewrite_history` |
| Tampering | An owner disables a trigger and edits an audit record | A hash chain per dispute, in a canonical format an auditor can check with their own tools | `AuditTrailTests.A_record_changed_behind_the_database_s_back_is_detected_and_pinpointed`, `verify-audit-vectors.py` in CI |
| Tampering | Code writes to the database around the audit trail | Set-based updates and raw SQL are banned in the source | `AuditBypassTests.No_source_file_uses_set_based_updates_or_raw_sql` |
| Tampering | A compromised API hides an event, so a client is never told about a decision | The API's role can add an outbox message but cannot read, mark or delete one; the change and its event are one transaction | `DatabasePermissionTests.The_application_can_queue_events_but_cannot_read_mark_or_remove_them`, `OutboxTests.A_change_that_fails_to_save_queues_nothing` |
| Tampering | A compromised relay changes, invents or deletes events | The relay's role can read the outbox and record delivery only: it cannot change, add or delete a message, or read disputes; sent messages are removed by a function that keeps waiting and set-aside ones | `DatabasePermissionTests.The_relay_can_only_read_the_outbox_and_record_delivery`, `DatabasePermissionTests.The_retention_function_never_removes_a_waiting_or_set_aside_message` |
| Elevation of privilege | A compromised API uses the relay's Kafka rights to write to another team's topic | The outbox accepts the dispute event topic and message type only | `DatabasePermissionTests.The_application_can_only_queue_dispute_events` |
| Tampering | The application backdates an audit record | `recorded_at` is the database's clock; the application role cannot insert it | `DatabasePermissionTests.The_application_cannot_choose_when_an_audit_record_was_recorded` |
| Repudiation | An agent denies approving their own credit | Four eyes in the domain and the database; every action is recorded with actor, channel, time and trace id | `DisputeTests.The_agent_who_requested_a_credit_cannot_approve_it`, `DatabasePermissionTests.The_database_refuses_a_credit_decided_by_the_agent_who_asked_for_it`, `AuditTrailTests.Audit_records_carry_the_trace_id_of_the_request_that_made_the_change` |
| Repudiation | The bank cannot prove what it told the client | The next steps, reasons and dates are recorded on the timeline from one source of wording | `ClientCommitmentTests.Every_decision_and_closure_tells_the_client_what_happens_next` |
| Information disclosure | Staff identities reach the client | The client's timeline shows "Our team", never a staff id | `CustomerFlowTests.The_history_shows_ended_disputes_with_what_the_client_was_told_and_no_staff_identities` |
| Information disclosure | Personal text kept forever in the audit trail | Only a keyed fingerprint (HMAC-SHA256) is kept; without the key a guess cannot be checked, and destroying the key unlinks it for good | `AuditFingerprintTests`, `AuditTrailTests.Every_kind_of_free_text_is_fingerprinted_in_the_audit_trail`, `StartupTests.Outside_development_the_api_will_not_start_without_an_audit_fingerprint_key` |
| Information disclosure | Personal details leave the bank in event messages | The event contract has no field for amounts, merchants, card digits or free text, and real messages are checked for them | `DisputeEventV1Tests.The_contract_has_no_property_that_could_hold_personal_details_or_money`, `OutboxTests.Messages_carry_no_amounts_merchants_card_digits_or_anything_a_person_wrote` |
| Information disclosure | Errors reveal internals | Problem details without exception details | `ErrorHandlingTests.Unhandled_exceptions_return_problem_details_without_exception_details` |
| Information disclosure | Full card numbers stored | Only the last four digits are accepted | `DisputeTests.Only_the_last_four_card_digits_may_be_stored` |
| Information disclosure | Cross-site scripting reads a client's data | React escaping, a strict Content-Security-Policy, and lint rules that ban `dangerouslySetInnerHTML`, `eval` and browser storage | `SecurityHeadersTests.Security_headers_are_on_every_response`, `npm run lint:rules` |
| Information disclosure | Tracking without consent | No cookies are set at all today | `CookieTests.No_response_sets_a_cookie` (gateway and API) |
| Denial of service | Kafka is down, or one message is refused forever | Events wait in PostgreSQL and the API carries on; an outage pauses the relay without touching the messages; a refused message is retried with backoff, then set aside so only its own dispute waits, with an alert | `OutboxRelayTests.Kafka_down_for_hours_sets_nothing_aside_and_every_dispute_keeps_its_order`, `OutboxRelayTests.A_message_kafka_keeps_refusing_is_set_aside_after_the_last_attempt_and_the_rest_carry_on` |
| Tampering | A crafted message type forges a log line or a dead-letter header | The reason is built with control characters replaced and capped at 200 characters | `DisputeEventHandlerTests.The_reason_given_for_an_unreadable_message_cannot_forge_a_log_line` |
| Denial of service | One malformed event stops every notification behind it | It goes to a dead-letter topic with the reason and its source, and the consumer carries on; well-formed events with values that would fail on every attempt (a date past year 9999 in local time, a null character) are refused the same way; a database outage pauses the partition and keeps polling, so nothing is skipped and the consumer is not pushed out of its group | `DisputeEventConsumerTests.An_unreadable_message_is_kept_on_the_dead_letter_topic_and_the_rest_carry_on`, `DisputeEventHandlerTests.An_event_with_a_value_the_service_cannot_trust_is_refused_before_anything_is_saved`, `DisputeEventConsumerTests.Nothing_is_committed_or_skipped_while_the_database_is_unavailable`, `DisputeEventConsumerTests.A_long_database_outage_does_not_push_the_consumer_out_of_its_group` |
| Information disclosure | A client's financial hardship reaches an outside provider | Hardship events are documented for the bank's own systems only; the notifications service builds messages from templates per event type and sends nothing for them | `NotificationTemplateTests.Hardship_internal_steps_and_the_client_s_own_actions_send_nothing`, `DisputeEventHandlerTests.Hardship_sends_nothing_and_does_not_hold_back_a_late_message_that_is_still_true` |
| Information disclosure | Personal data in SMS and push messages | Messages are built from a template per event type with the reference and a date only, never an amount, merchant or anything a person wrote, and fit one SMS; the database refuses longer text | `NotificationTemplateTests.Each_message_names_the_dispute_fits_one_sms_and_says_nothing_else`, `NotificationsPermissionTests.A_message_longer_than_one_sms_is_refused_by_the_database` |
| Spoofing | A repeated or late event tells the client something false ("we need more information" after the decision) | Each event id is recorded once; a late event is sent only while the dispute is still in the status it describes and the client has not been told anything newer | `DisputeEventHandlerTests.A_redelivered_event_changes_nothing`, `DisputeEventHandlerTests.An_event_older_than_one_already_acted_on_is_recorded_but_not_sent`, `DisputeEventHandlerTests.A_late_request_for_information_is_not_sent_once_the_client_has_withdrawn`, `DisputeEventHandlerTests.An_older_date_is_never_sent_after_a_newer_one`, `DisputeEventHandlerTests.Two_consumers_racing_on_one_event_send_it_once` |
| Denial of service | A late message the client must act on is dropped, and the dispute is declined for no answer | A late event that is still true is sent, even after silent events such as hardship | `DisputeEventHandlerTests.A_late_request_for_information_is_still_sent_while_the_dispute_waits_for_it` |
| Denial of service | One client floods changes, filling the permanent history | Per-client budgets on the gateway: 30 changes and 300 reads a minute, 429 with Retry-After | `RateLimitTests.Changes_beyond_the_budget_are_refused_with_429_and_a_time_to_wait` |
| Denial of service | Input that crashes the API | Numbers for reasons, malformed versions and hidden characters are refused with 400, 422 or 428, never 500 | `CustomerFlowTests.A_reason_sent_as_a_number_is_a_bad_request_not_a_server_error`, `DisputeTests.Text_with_hidden_control_characters_is_rejected` |
| Elevation of privilege | A flaw in the API used to take over the database | The API's login cannot change the schema; in the demo container each process runs as its own user and the API's user cannot read the owner password or the data files | `DatabasePermissionTests.The_application_login_is_not_a_superuser`, demo job in CI |
| Elevation of privilege | A flaw in partition maintenance used for superuser power | The function belongs to `disputes_owner`, a role with no login that can only add partitions | `DatabasePermissionTests.The_partition_function_runs_with_a_dedicated_owner_not_a_superuser` |
| Elevation of privilege | A pre-existing role with too much power is reused | The migrations refuse a system role with login or administrative rights, membership of another role, or anything it owns or holds outside its own schema (other schemas, default privileges, the right to create schemas) | `DatabasePermissionTests.A_role_that_already_exists_with_more_power_than_it_should_stops_the_migration`, `DatabasePermissionTests.A_system_role_that_inherits_rights_through_membership_stops_the_migration`, `DatabasePermissionTests.A_system_role_holding_anything_outside_the_disputes_schema_stops_the_migration`, `NotificationsPermissionTests.A_role_that_was_already_granted_something_elsewhere_stops_the_migration` |
| Elevation of privilege | A flaw in the notifications service used to read or change disputes | Its own login in `notifications_app`: insert into its own three tables and update four progress columns, nothing else; the migration refuses a pre-existing role that holds anything elsewhere; configuration cannot turn on automatic commit, load a native library, run a program or skip the broker certificate check | `NotificationsPermissionTests.The_service_cannot_rewrite_what_it_recorded_or_change_the_schema`, `NotificationsPermissionTests.A_role_that_was_already_granted_something_elsewhere_stops_the_migration`, `KafkaConnectionSettingsTests.Settings_that_change_delivery_run_code_or_skip_checks_are_refused`, and the CI stack check that it cannot see the disputes schema |
| Lateral movement | A compromised pod in the cluster reaches the API directly, past the gateway's identity and rate limits | Default-deny network policies: only the gateway may reach the API, and each service may reach only the database, Kafka, DNS and the collector it needs | `scripts/kind-smoke.sh` on a real cluster in CI: a pod outside the release reaches the gateway but not the API; with the policies switched off the same check fails |
| Information disclosure | Credentials in Terraform state or plan output, which many people and tools can read | Every credential is an ephemeral value written through a write-only argument; RDS keeps its own administrator's password | CI "No credential can reach Terraform state" fails on a stored password, a stored random value or a plain `secret_string` |
| Elevation of privilege | A pod uses the node's IAM role through the instance metadata service | IMDSv2 only with a hop limit of one; AWS access per service through Pod Identity, the External Secrets Operator reading two secrets and nothing else | Checkov in CI (launch template and IAM checks) |
| Information disclosure | The database or Kafka reachable from outside the cluster, or in clear text | Data subnets with no route out; security groups that admit only the cluster's; TLS required on both (`rds.force_ssl`, SCRAM over TLS); everything encrypted with customer-managed keys | Checkov in CI; the chart's network policies name the same ranges, which the Terraform outputs |
| Elevation of privilege | The cloud database run with a superuser because the migrations need one | The owner may only create databases and roles; the migrations work within that | `scripts/migrate-without-superuser.sh` in CI, from the built images, against an empty PostgreSQL |
| Spoofing | One Kafka user publishes events as another service | A SCRAM user per service, with ACLs: the relay writes, notifications reads; no access without an ACL | Configured in Terraform and the bootstrap (infra/terraform/README.md); not run, as no account exists |
| Elevation of privilege | A compromised container escalates on its node | Pods run non-root with a read-only root file system, no capabilities, no privilege escalation, the default seccomp profile and no service account token | `scripts/kind-smoke.sh` checks every running container's security context; `values.schema.json` and kubeconform check the rendered objects |
| Information disclosure | Database passwords in the deployment's manifests or pod specs | The chart refuses to render without an existing Secret; each container gets its one password as `PGPASSWORD`, never in a connection string (where a `;` could change the host); the owner's password can sit in its own Secret, read only by the migration jobs; the audit key reaches the migration job only in demo mode | The CI refusal cases in the Kubernetes job; the rendered objects are schema-checked |
| Spoofing | The demo identity (every request is the demo client) deployed where the public can reach it | Demo mode is off by default, and the chart refuses demo mode together with a public route | CI refusal case "cannot be combined with gateway.httpRoute.enabled" |
| Tampering | An image changed under a tag, or a database connection to an impostor server | Outside demo mode the chart requires a digest for every image and VerifyFull or VerifyCA to the database | CI refusal cases for a missing digest and a weaker SSL mode |
| Spoofing | A compromised notifications pod publishes forged dispute events | With SASL, the relay and notifications are separate Kafka users, each with only its own ACLs | Rendered and schema-checked; the ACLs are the platform's (chart README) |
| Elevation of privilege | Calling the API's routes on its management port, around the gateway | The management port answers `/health` only, judged by the connection's local port, not the Host header | `ManagementPortTests`; `scripts/kind-smoke.sh` asks the API for `/api/v1/me` on 8081 in the cluster and needs 404 |
| Denial of service | Two migration jobs at once, after a Helm timeout or a retried deployment | No retries; Helm's timeout is longer than the job's deadline; each migration run holds a PostgreSQL advisory lock for its whole length, so another waits and then finds nothing to do (the provider's own history-table lock was not enough) | `MigrationTests.Several_migrators_started_together_on_a_new_database_all_finish_and_apply_everything_once`, `NotificationsPermissionTests.Several_migrators_started_together_on_a_new_database_all_finish_and_apply_everything_once` |
| Business logic | Unlimited appeals by withdrawing and lodging again | A dispute with a decision cannot be withdrawn; a decided transaction cannot be disputed again | `ClientCommitmentTests.A_dispute_under_appeal_cannot_be_withdrawn_to_start_again`, `CustomerFlowTests.A_transaction_that_was_refunded_or_finally_declined_cannot_be_disputed_again` |
| Business logic | A lodging retried after a network drop, or a key reused for a different request | An `Idempotency-Key` kept on the dispute with a fingerprint of the request; a retry gets the same dispute, a different request is 422, and a unique index per client settles races | `IdempotencyTests.Identical_requests_at_the_same_moment_create_one_dispute_and_all_get_it`, `IdempotencyTests.The_same_key_with_a_different_request_is_refused_and_changes_nothing` |
| Business logic | The same transaction disputed twice by racing requests | A unique index allows one open dispute per transaction; the loser gets 409 with the open reference | `CustomerFlowTests.Lodging_a_dispute_gives_a_reference_a_committed_date_and_a_timeline_and_blocks_a_second_one` |
| Business logic | An agent quietly moves a promised date | A reason the client sees, future dates only, at most 30 days past the date first promised | `ClientCommitmentTests.A_resolution_date_cannot_move_further_than_the_rules_allow` |
| Supply chain | A compromised dependency or image | Lock files, central package versions, actions and images pinned by digest, Dependabot, dependency audits, Trivy image scans, secret scanning | `ImagePinTests` fails if an image or action loses its pin; CI jobs; [SECURITY.md](../SECURITY.md) |

## Residual risks

Accepted for now, each with its owner and what would close it.

| Risk | Why it remains | What closes it |
|---|---|---|
| Removing the newest audit records is not visible from the chain alone | A chain proves order and content, not that nothing was cut off the end | A signed copy of each chain's head, stored where the database owner cannot write (WORM storage) |
| A database superuser can disable triggers | Superusers can do anything in PostgreSQL | The hash chain shows edits; production access through break-glass accounts with alerts |
| One rate-limit counter per gateway instance | No shared store yet | A shared counter in Valkey |
| CVE-2026-136270 in the .NET runtime image | No patched image published yet | A patched image; the acceptance expires on 25 December 2026 ([SECURITY.md](../SECURITY.md#accepted-risks)) |
| The demo container has no sign-in | It is for local evaluation | It publishes its port on loopback only; production uses sign-in (below) |
| The audit table has no retention path | Partitioning it would weaken the unique position per chain | Archive whole chains of closed disputes after retention; destroy the fingerprint key |
| The notifications service's record of handled events has no retention path | It is small per event and must outlive the topic's retention | A scheduled delete of records older than the topic keeps events, run through a guarded function as for the outbox |
| A compromised pod can send data anywhere on the internet (AWS design) | Pods reach the internet through NAT, and the S3 endpoint has no policy; egress filtering is network-account work | AWS Network Firewall or Route 53 DNS Firewall with an allow-list, and an S3 endpoint policy for the buckets in use |
| Cluster administrators have standing access (AWS design) | Access entries name IAM roles, which may be held all the time | The bank's single sign-on granting those roles for a limited time, with approval |
| No data-flow analysis in CI | Semgrep checks every change against the project's rules and the public packs, but matches patterns within a file; it does not follow a value from an HTTP request to a query across methods | CodeQL for C# and TypeScript on every pull request and weekly, once the repository is public (free there), failing on high-severity results |

## Threats for parts not built yet

| Part | Threat | Planned control |
|---|---|---|
| Sign-in | Stolen tokens replayed from another device | OIDC with PKCE through a backend-for-frontend in the gateway: tokens never reach the browser; a `__Host-` session cookie that is `HttpOnly`, `Secure` and `SameSite=Strict` |
| Sign-in | Cross-site request forgery once a cookie exists | A required custom header on every change, checked by the gateway |
| Agent screens | A client calls agent endpoints | Separate route groups with role policies; deny by default |
| Evidence uploads | Malicious files | Type sniffing, size limits, a malware scan before anyone opens it, a private bucket and short-lived links |
| Notifications | A slow or failing SMS or push provider holds up every message, or a resend doubles one | An outbox in the notifications service, sent with a timeout, retries for transient errors only, a circuit breaker and the provider's idempotency key |
