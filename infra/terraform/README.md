# Terraform: the AWS environment

Builds what the Helm chart runs on, in Africa (Cape Town), `af-south-1`. Why it is built this way is in
[ADR-0021](../../docs/adr/0021-aws-with-terraform.md).

**Validated, not applied.** CI checks formatting, validates both environments, tests the platform module against
mocked providers, and runs tflint (with AWS's own rules) and Checkov on every pull request. Nothing has been applied to an AWS account: the assessment has no budget for one,
and an environment that exists only to be screenshotted proves less than code that is checked on every change.

## What it builds

| Module | What | Notes |
|---|---|---|
| `network` | VPC over three zones (pinned by zone ID): public, app and data subnets | Data subnets have no route out. Flow logs kept a year. S3 gateway endpoint |
| `keys` | KMS keys: one for data, one for logs | Rotated yearly. Logs readable without data |
| `eks` | EKS (Kubernetes 1.36), managed nodes, add-ons | Private API reached from the bank's network ranges, secrets encrypted, every control-plane log, IMDSv2 with one hop, Pod Identity, the VPC CNI enforcing NetworkPolicy |
| `postgres` | RDS for PostgreSQL 18 | Multi-AZ, TLS required, encrypted, 14 days of point-in-time recovery, deletion protection, the admin password managed by RDS, no statement text or parameters in the log |
| `kafka` | MSK, Kafka 4.1 in KRaft mode, a broker per zone | SASL/SCRAM over TLS only, replication 3, `min.insync.replicas` 2, no topics or access on demand |
| `secrets` | Every credential the services use | Generated ephemerally and written write-only: never in state or a plan |
| `registry` | ECR, a repository per service | Immutable tags, scan on push, encrypted, lifecycle rules |
| `edge` | WAF for the gateway's load balancer | AWS managed rules (common, known bad inputs including Log4j, SQL injection, IP reputation), a per-address rate limit, logs without cookies, authorisation headers or query strings. On a document upload alone (POST), the rules that read the body do not block (the API checks the file itself) |
| `evidence` | S3 bucket for clients' supporting documents | Object Lock in compliance mode for seven years, versioning, encrypted with the data key, public access blocked, TLS only; the API's Pod Identity role can put, set retention and read, never delete (ADR-0030) |
| `platform` | All of the above, wired together | Outputs the chart's values for the environment |

`envs/prod` and `envs/dev` call `platform` with their own sizes: production has a NAT gateway per zone and a database
standby; development has one NAT gateway, no standby and shorter backups. Every instance type is offered in Cape Town
(checked 13 December 2026). Every resource is tagged with `service`, `env`, `owner` and `cost-category`.

## Deliberately not built

- **ElastiCache for Valkey, CloudFront, a read replica.** The chart already takes Valkey's address (ADR-0028); the
  ElastiCache resource comes next. The others come with the feature that needs them.
- **ClamAV in AWS.** The bank's security team runs the scanner; the API takes its address (`malware_scanner_address`).
- **What runs inside the cluster:** the AWS Load Balancer Controller, the External Secrets Operator, Argo Rollouts,
  Kyverno, KEDA, a node autoscaler and the OpenTelemetry collector. They are the platform's, installed with their own charts. This code
  gives AWS access to two of them only: the External Secrets Operator (the two application secrets and nothing else)
  and the one-off bootstrap pod. The load balancer controller and the node autoscaler need Pod Identity roles of
  their own, with the policies their projects publish, before they can work.
- **The network path to the private Kubernetes API** (a Transit Gateway or VPN from the bank's network). It belongs
  to the bank's network account; `kubernetes_private_cidrs` admits its ranges.
- **Egress filtering.** Pods reach the internet through the NAT gateways, and the S3 endpoint has no policy. A
  firewall or DNS filter, and an endpoint policy for the buckets in use, are the next step (threat model).
- **Automatic secret rotation.** Rotation is a deliberate step (below). Rotation functions that change the database and
  Kafka passwords and the Kubernetes Secret together are the next step.

## Checks

```bash
cd infra/terraform
terraform fmt -check -recursive
for env in dev prod; do (cd envs/$env && terraform init -backend=false && terraform validate); done
(cd modules/platform && terraform init -backend=false && terraform test)
tflint --init && tflint --recursive --config "$PWD/.tflint.hcl"
checkov --directory . --framework terraform
```

`terraform test` runs the platform module against mocked AWS and random providers and checks the chart values it
outputs: the registry with the environment's prefix, the database host and certificate check, a Kafka user per
service, and the network ranges.

Checkov's skips are in the code next to what they skip, each with its reason.

## First deployment

**Before:** an AWS account with Cape Town enabled (it is an opt-in region), the state bucket
`dispute-portal-terraform-state` (versioned, encrypted, public access blocked; `envs/*/backend.tf`), and an IAM role
for administrators.

**1. Apply with Kafka ACLs not yet enforced.** The ACLs can only be written once the cluster exists.

```bash
cd envs/prod
terraform init
export TF_VAR_sign_in_client_secret='<the client secret the identity team issued>'   # goes to Secrets Manager only
export TF_VAR_messaging_provider_key='<the key the messaging team issued>'            # likewise
export TF_VAR_messaging_provider_key='<the key the messaging team issued>'            # likewise
terraform apply -var account_id=123456789012 -var 'admin_role_arns=["arn:aws:iam::123456789012:role/platform-admin"]' \
  -var sign_in_authority=https://login.bank.example/realms/disputes \
  -var core_banking_address=https://core-banking.bank.example -var messaging_address=https://messaging.bank.example \
  -var malware_scanner_address=clamav.security.svc.cluster.local:3310 \
  -var kafka_require_acls=false
```

Sign-in needs the bank's identity provider to issue a confidential client for the gateway, with the redirect address
`https://<host>/auth/callback`, and to put `customer_id`, or `staff_id` and `staff_role`, in the ID token (ADR-0025).
Until ElastiCache for Valkey is added here, the gateway pods share the keys for session cookies on a ReadWriteMany
volume claim named by `gateway_keys_claim` (EFS through the EFS CSI driver), which the cluster provides; it is not
created here. With Valkey, set the chart's `valkey.address` instead and the claim is not needed.

**2. Bootstrap the database**, once, from a pod in namespace `disputes` running as service account
`dispute-portal-bootstrap`. Its Pod Identity role may read the administrator's, the owner's and the services'
secrets, so the pod fetches each password itself with the AWS CLI: none is typed, passed on a command line or put in
a pod spec. RDS has no superuser, so the schema owner must create its own database and the roles, which makes it a
member of each (PostgreSQL 16 and later no longer do that on their own). `scripts/migrate-without-superuser.sh` runs
this order in CI from the real images, with the owner and the service logins as here (there, the first step runs as
PostgreSQL's own superuser instead of the RDS administrator). The parameter group keeps statement text out of the
log, so a statement that fails does not leave its password there.

   1. As `platform_admin` (password in the secret named by the output `database_admin_secret_arn`):

      ```sql
      CREATE ROLE disputes LOGIN CREATEDB CREATEROLE PASSWORD '<owner-password from the owner secret>';
      ALTER ROLE disputes SET createrole_self_grant = 'set, inherit';
      ```

   2. As `disputes`: `CREATE DATABASE disputes;`, then `deploy/postgres/initdb/10-application-login.sh` and
      `deploy/kind/20-maintenance-login.sh` with the passwords from the application secret
      (`DISPUTES_APP_PASSWORD`, `DISPUTES_WORKER_PASSWORD`, `NOTIFICATIONS_PASSWORD`, `MAINTENANCE_PASSWORD`).

The migrations themselves run from the chart, as `disputes`, before every release.

**3. Bootstrap Kafka**, as the `admin` SCRAM user (`AmazonMSK_<name>_admin`), with Kafka's own tools and
`security.protocol=SASL_SSL`, `sasl.mechanism=SCRAM-SHA-512`:

```bash
topics() { kafka-topics.sh --bootstrap-server "$BROKERS" --command-config admin.properties --create --if-not-exists "$@"; }
topics --topic disputes.dispute-events.v1 --partitions 3 --config retention.ms=604800000
topics --topic disputes.dispute-events.v1.notifications-dlq --partitions 1 --config retention.ms=604800000

acl() { kafka-acls.sh --bootstrap-server "$BROKERS" --command-config admin.properties --add "$@"; }
# The admin user may do anything (it is used only here); then each service only its own part.
acl --allow-principal "User:$NAME-admin" --operation All --cluster
acl --allow-principal "User:$NAME-admin" --operation All --topic '*' --group '*'
acl --allow-principal "User:$NAME-worker" --operation Write --operation Describe --topic disputes.dispute-events.v1
acl --allow-principal "User:$NAME-worker" --operation IdempotentWrite --cluster
acl --allow-principal "User:$NAME-notifications" --operation Read --operation Describe --topic disputes.dispute-events.v1 --group notifications
acl --allow-principal "User:$NAME-notifications" --operation Write --operation Describe --topic disputes.dispute-events.v1.notifications-dlq
acl --allow-principal "User:$NAME-notifications" --operation IdempotentWrite --cluster
```

The relay can then publish events but not read them, and notifications can read them but not publish a forged one.

**4. Enforce the ACLs:** apply again without `-var kafka_require_acls=false`. Then take the admin user out of use:
remove `AmazonMSK_<name>_admin` from the SCRAM association until it is needed again, so no standing identity can do
everything.

**5. The cluster's platform pieces:** the AWS Load Balancer Controller (with the web ACL from the output
`web_acl_arn`), the External Secrets Operator (the chart makes the ExternalSecrets, from `helm_values`), Argo Rollouts
and a Prometheus that loads the chart's rules (for the canaries), Kyverno with
`deploy/policies/require-signed-images.yaml`, KEDA, a node autoscaler and the OpenTelemetry collector. Also a
ConfigMap `rds-ca-bundle` with the Cape Town RDS CA bundle under `ca.pem`.

**6. The chart:**

```bash
terraform output -raw helm_values > values.prod.yaml     # registry, database, Kafka, users, network ranges
helm upgrade --install dispute-portal deploy/helm/dispute-portal --namespace disputes \
  --values values.prod.yaml --values digests.yaml --wait --timeout 10m
```

`digests.yaml` holds the image digest per service, from the release pipeline, and `route.yaml` the public side, which
Terraform cannot know: `gateway.allowedHosts`, and `gateway.httpRoute` with the host name and the Gateway it attaches
to. The chart refuses to render without the digests, and the load balancer (with the WAF) only exists once the route
does.

## Rotating credentials

Raise `credential_rotation` by one and apply: every service credential is generated again and written to Secrets
Manager in the same run, so each Kafka password matches on both sides. If that apply fails partway, raise it again
and re-apply, so every secret is written from the same run. Then set the database passwords again with
`ALTER ROLE ... PASSWORD` as the owner (from the bootstrap pod), and restart the services once the External Secrets
Operator has refreshed the Kubernetes Secrets. Until then, a restarted pod cannot log in, so rotate in a quiet hour;
rotation without that gap (two users per service, switched in turn) is the next step. The RDS administrator's
password is rotated by RDS itself.

## Known limits

- Cluster administrators have standing access through their IAM roles. The bank's single sign-on should grant those
  roles for a limited time only, so no one holds it by default.
- On a document upload (POST to the upload route only), the WAF does not act on the rules that read the body (size,
  cross-site scripting, file inclusion, SQL injection), because a binary file trips them by chance. Each managed group
  runs once with those rules counting, and one rule blocks on their labels for every other request. The headers,
  path and query of an upload are still checked, and the API checks each document's real type, refuses PDFs that can
  run code, scans it with ClamAV and limits it to 5 MB.
