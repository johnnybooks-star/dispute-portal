# ADR-0021: AWS with Terraform, validated in CI and not applied

- **Status:** Accepted
- **Date:** 2026-12-13
- **Deciders:** John-Sebastian Mphuthi

## Context

The Helm chart ([ADR-0020](0020-kubernetes-with-helm.md)) needs a cluster, PostgreSQL, Kafka, a registry, secrets and
a front door. The bank runs on AWS, and its clients are in South Africa, so the region is Africa (Cape Town). There is
no AWS budget for this project, so nothing can be applied, and the code has to earn trust another way.

Three facts shape the design:

- The services authenticate to Kafka with SASL settings (`sasl.*` in configuration). Nothing in the code produces the
  AWS IAM tokens that MSK's IAM authentication needs.
- They log in to PostgreSQL with passwords, as one login per service, and the migrations create roles and give
  objects to them. RDS has no superuser: the most a login can have is to create databases and roles.
- A credential in Terraform state is a credential in every copy of the state file and every plan output.

## Options considered

- **Kafka authentication.** IAM (rejected: needs a token provider in every client and the code has none; adding one
  for this would be building for the box, not the system); SASL/SCRAM over TLS with one user per service (chosen: what
  the code already speaks, with ACLs per user); mutual TLS (rejected: a certificate authority to run for little gain
  over SCRAM here).
- **Database passwords.** IAM database authentication (rejected for now, for the same reason as Kafka); passwords from
  Secrets Manager (chosen).
- **Generating credentials.** `random_password` resources (rejected: the value is stored in state); created by hand
  (rejected: not repeatable); ephemeral values written through write-only arguments (chosen: Terraform 1.11 and the AWS
  provider 6 make a secret's value something Terraform writes and never stores).
- **Applying it.** A real account (rejected: cost, and a one-off apply proves less than checks on every change);
  validating in CI with `terraform validate`, `terraform test` against mocked providers, tflint with AWS's rules, and
  Checkov (chosen).

## Decision

- `infra/terraform/modules` holds one module per concern (network, keys, EKS, PostgreSQL, Kafka, secrets, registry, WAF)
  and `platform`, which wires them. `envs/prod` and `envs/dev` call it with their own sizes. State is in S3 with S3's
  own lock file; providers are pinned exactly and by hash for Linux, macOS and Windows.
- Three zones, pinned by zone ID. The data subnets (RDS, MSK) have no route out, and only the cluster's security
  group may reach them. The CIDRs are fixed per tier, so the chart's network policies name them, and the platform
  module outputs the chart's values so the two cannot drift.
- MSK on Kafka 4.1 (KRaft), SASL/SCRAM over TLS only, three brokers, replication 3, `min.insync.replicas` 2, no topic
  created on demand, and every operation denied unless an ACL allows it. The relay may only write the event topic;
  notifications may only read it and write its dead-letter topic.
- RDS for PostgreSQL 18, Multi-AZ in production, TLS required (`rds.force_ssl`), encrypted, two weeks of point-in-time
  recovery, deletion protection. RDS keeps its administrator's password. The administrator only creates the schema
  owner, with `createrole_self_grant = 'set, inherit'`, so the roles the owner creates are roles it can use; the
  owner creates its database and the logins, then runs the migrations. `scripts/migrate-without-superuser.sh` proves
  that order in CI against an empty PostgreSQL, from the real images.
- EKS with access entries instead of the aws-auth ConfigMap, Pod Identity instead of node-wide permissions, IMDSv2
  with one hop so a pod cannot borrow the node's role, secrets encrypted with our key, and the VPC CNI enforcing
  NetworkPolicy, which the chart's default-deny policies need.
- Every credential is generated as an ephemeral value and written write-only. A `rotation` number writes them all
  again in one run.
- Every resource carries `service`, `env`, `owner` and `cost-category` tags, so the bill can be read by purpose.

## Consequences

- The design is checked on every change at no cost, and its known gaps are written down instead of discovered.
- Writing the bootstrap down against RDS's limits found a real problem before any account existed: the migrations
  stopped at "must be able to SET ROLE disputes_owner" as a non-superuser owner, and the compose login script needed a
  superuser to keep passwords out of the log. The first is fixed by how the owner is set up
  (`createrole_self_grant`), not by changing a migration; the second by changing the log settings only when the
  script runs as a superuser. The CI check keeps both fixed.
- tflint found a WAF description that AWS would have refused at apply time. A `terraform test` against mocked
  providers found the registry output dropping the environment's prefix, which would have sent every image pull to the
  wrong path. Checkov passes with each skip explained next to the code it skips.
- A blind review (13 December) found four High, seven Medium and nine Low issues, all fixed or written down as known
  limits: a key policy naming a role a new account lacks (node disks now use the AWS-managed EBS key; they hold no
  data of ours); nodes able to join before the network plugin had its credentials (ordered now); no way to reach the
  private Kubernetes API (the bank's network ranges are admitted); passwords and query parameters able to reach the
  database log (the parameter group now logs neither); and the bootstrap pod given its own identity, so no password
  is ever typed or put in a pod spec. Running the bootstrap order in CI also found that the API's migration job
  wanted the audit key it is no longer given; a migration that seeds nothing now runs without it.
- **Not proven until applied:** IAM policies' exact behaviour, the add-ons' defaults, and the bootstrap commands
  against real RDS and MSK. The first apply belongs in a sandbox account, with `terraform plan` reviewed by a second
  person.
- **Not built:** what runs inside the cluster (the load balancer controller, the External Secrets Operator and Argo
  Rollouts, which the chart uses (ADR-0031), KEDA, a node autoscaler, the collector), automatic rotation functions, Valkey, an evidence bucket, CloudFront and a read replica.
  The README says what each waits for.

## What would change our mind

- If the bank standardises on IAM authentication for MSK and RDS, the clients gain a token provider and the SCRAM
  users and passwords go away.
- If drift becomes a risk, a scheduled `terraform plan -detailed-exitcode` against the real state, raising an issue on
  any difference.
