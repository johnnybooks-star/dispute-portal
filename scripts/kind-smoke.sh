#!/usr/bin/env bash
# Installs the Helm chart on a throwaway kind cluster and proves it works end to end:
#   - the services' secrets arrive through the External Secrets Operator, as they do from AWS Secrets Manager;
#   - the migration hooks run and every service becomes ready, as non-root with a read-only file system;
#   - a dispute lodged through the gateway reaches Kafka and becomes the client's SMS and push message, sent through
#     the messaging gateway (the bank simulator);
#   - the partition maintenance job runs as its own login;
#   - the API's management port answers health and nothing else;
#   - the network policies are enforced: a pod outside the release cannot reach the API, only the gateway;
#   - an upgrade that changes the pods runs the migrations again, releases the gateway and the API as canaries with
#     Argo Rollouts, rolls the other services and keeps everything ready;
#   - a release whose new pods never become ready is aborted by itself, and the version already running keeps serving.
#
# Usage: scripts/kind-smoke.sh [--keep]     (--keep leaves the cluster running afterwards)
# Needs docker, kind, kubectl, helm, curl, jq, openssl and sha256sum. Images are built from this checkout; the two
# controllers' charts are downloaded and checked against pinned hashes.
set -euo pipefail

cluster="${KIND_CLUSTER:-dispute-portal}"
namespace=disputes
release=dispute-portal
keep=false
[ "${1:-}" = "--keep" ] && keep=true

root="$(cd "$(dirname "$0")/.." && pwd)"
cd "$root"

forward_pid=""
created=false
# Scratch files (the evidence store's identities, test documents), removed whatever happens.
work=$(mktemp -d)
cleanup() {
  status=$?
  rm -rf "$work"
  [ -n "$forward_pid" ] && kill "$forward_pid" 2>/dev/null || true
  if [ "$status" -ne 0 ]; then
    echo "--- failed; cluster state follows ---" >&2
    kubectl --namespace "$namespace" get pods,jobs >&2 || true
    kubectl --namespace "$namespace" get events --sort-by=.metadata.creationTimestamp >&2 || true
    for pod in $(kubectl --namespace "$namespace" get pods --output name 2>/dev/null); do
      echo "--- $pod ---" >&2
      kubectl --namespace "$namespace" logs "$pod" --all-containers --tail=80 >&2 || true
    done
  fi
  # Only a cluster this run created is deleted.
  if [ "$keep" = false ] && [ "$created" = true ]; then
    kind delete cluster --name "$cluster" >/dev/null 2>&1 || true
  fi
  exit "$status"
}
trap cleanup EXIT

step() { echo; echo "==> $*"; }

# The platform's controllers, as the cluster would run them. Each chart is checked against its pinned hash.
operator_chart=https://github.com/external-secrets/external-secrets/releases/download/helm-chart-2.15.0/external-secrets-2.15.0.tgz
operator_chart_hash=ed94d41cc67e392ea45e370345eb491b0fdc21387f1aaaefcf8e2e6c85089e1d
rollouts_chart=https://github.com/argoproj/argo-helm/releases/download/argo-rollouts-2.44.1/argo-rollouts-2.44.1.tgz
rollouts_chart_hash=2bb1ec95c88266adf1ca9b532fcfbd5eddacf029cdf78c5c504f38a6741920ae
fetch_chart() {
  curl --fail --silent --show-error --location --output "$work/$1.tgz" "$2"
  echo "$3  $work/$1.tgz" | sha256sum --check --quiet
}

# A Rollout is done when the controller has seen its latest spec and every pod runs it. (Its observed generation is
# a string, so both sides are compared as strings.)
wait_rollout() {
  for _ in $(seq 1 120); do
    if kubectl --namespace "$namespace" get rollout "$release-$1" --output json | jq -e '
        (.status.observedGeneration | tostring) == (.metadata.generation | tostring)
        and .status.phase == "Healthy" and (.status.abort | not)' > /dev/null 2>&1; then
      return 0
    fi
    sleep 2
  done
  echo "Rollout $1 did not become healthy" >&2
  kubectl --namespace "$namespace" get rollout "$release-$1" --output yaml >&2
  return 1
}
wait_services() {
  for rollout in gateway api; do wait_rollout "$rollout"; done
  for deployment in worker notifications; do
    kubectl --namespace "$namespace" rollout status "deployment/$release-$deployment" --timeout=180s
  done
}

step "Building the images"
for component in api gateway worker notifications bank-simulator; do
  docker build --quiet --target "$component" --tag "ci.local/dispute-portal-$component:ci" . > /dev/null
done

step "Creating the cluster"
# Never reuse a cluster: it may be someone's own, with data and passwords this run would not know.
if kind get clusters 2>/dev/null | grep --quiet --line-regexp "$cluster"; then
  echo "A kind cluster named $cluster already exists. Delete it, or set KIND_CLUSTER to another name." >&2
  exit 1
fi
created=true
kind create cluster --name "$cluster" --wait 120s
for component in api gateway worker notifications bank-simulator; do
  kind load docker-image --name "$cluster" "ci.local/dispute-portal-$component:ci"
done

step "The External Secrets Operator and Argo Rollouts"
fetch_chart external-secrets "$operator_chart" "$operator_chart_hash"
fetch_chart argo-rollouts "$rollouts_chart" "$rollouts_chart_hash"
# No admission webhook here: it needs certificates of its own, and the CRDs' schemas still check every object.
helm upgrade --install external-secrets "$work/external-secrets.tgz" --namespace external-secrets --create-namespace \
  --set installCRDs=true --set webhook.create=false --set certController.create=false --wait --timeout 5m
helm upgrade --install argo-rollouts "$work/argo-rollouts.tgz" --namespace argo-rollouts --create-namespace \
  --set controller.replicas=1 --wait --timeout 5m

step "Secrets, PostgreSQL and Kafka"
kubectl create namespace "$namespace" --dry-run=client --output yaml | kubectl apply --filename -
# The evidence store's identities: an admin, and the API's, which may only read and write the evidence bucket.
evidence_secret=$(openssl rand -hex 24)
printf '{"identities":[{"name":"admin","credentials":[{"accessKey":"dispute-portal-admin","secretKey":"%s"}],"actions":["Admin"]},{"name":"api","credentials":[{"accessKey":"dispute-portal-api","secretKey":"%s"}],"actions":["Read:dispute-portal-evidence","Write:dispute-portal-evidence","PutObjectRetention:dispute-portal-evidence","GetBucketObjectLockConfiguration:dispute-portal-evidence"]}]}' \
  "$(openssl rand -hex 24)" "$evidence_secret" > "$work/s3.json"
kubectl --namespace "$namespace" create secret generic seaweedfs-identities --from-file=s3.json="$work/s3.json" \
  --dry-run=client --output yaml | kubectl apply --filename -
# The services' secrets as one JSON map, the shape Terraform writes to Secrets Manager, for the fake provider that
# deploy/kind/values.yaml sets up. It goes in a values file, never on the command line.
api_password=$(openssl rand -hex 16)
jq -n --arg api "$api_password" --arg evidence "$evidence_secret" \
  --arg owner "$(openssl rand -hex 16)" --arg worker "$(openssl rand -hex 16)" \
  --arg notifications "$(openssl rand -hex 16)" --arg maintenance "$(openssl rand -hex 16)" \
  --arg audit "$(openssl rand -hex 32)" --arg identity "$(openssl rand -hex 32)" --arg messaging "$(openssl rand -hex 24)" \
  '{"owner-password": $owner, "api-password": $api, "worker-password": $worker,
    "notifications-password": $notifications, "maintenance-password": $maintenance,
    "audit-fingerprint-key": $audit, "identity-signing-key": $identity,
    "messaging-provider-key": $messaging, "evidence-secret-key": $evidence}' > "$work/application.json"
# The stand-ins for RDS and the messaging gateway hold their side of the same credentials, in a Secret of their own:
# they start before the chart, whose ExternalSecret makes dispute-portal-secrets.
jq -r 'to_entries[] | "\(.key)=\(.value)"' "$work/application.json" > "$work/fixtures.env"
kubectl --namespace "$namespace" create secret generic kind-fixtures --from-env-file="$work/fixtures.env" \
  --dry-run=client --output yaml | kubectl apply --filename -
jq -n --rawfile application "$work/application.json" \
  '{externalSecrets: {provider: {fake: {data: [{key: "dispute-portal/application", value: $application}]}}}}' \
  > "$work/secrets-values.json"
kubectl --namespace "$namespace" create configmap postgres-initdb \
  --from-file=deploy/postgres/initdb/10-application-login.sh \
  --from-file=deploy/kind/20-maintenance-login.sh \
  --dry-run=client --output yaml | kubectl apply --filename -
kubectl --namespace "$namespace" apply --filename deploy/kind/dependencies.yaml
kubectl --namespace "$namespace" rollout status deployment/postgres --timeout=180s
kubectl --namespace "$namespace" rollout status deployment/kafka --timeout=300s
kubectl --namespace "$namespace" wait --for=condition=complete job/kafka-topics --timeout=300s
kubectl --namespace "$namespace" rollout status deployment/bank-simulator --timeout=120s
kubectl --namespace "$namespace" rollout status deployment/seaweedfs --timeout=180s
kubectl --namespace "$namespace" wait --for=condition=complete job/evidence-bucket --timeout=180s

# Helm always waits for the migration hooks; the timeout is longer than their deadline, so it never gives up on a job
# that is still running. It does not wait for the services: Helm 4's --wait can't read a Rollout's status and would
# time out on a healthy one, so wait_services checks each Rollout and Deployment itself.
install() {
  helm upgrade --install "$release" deploy/helm/dispute-portal --namespace "$namespace" \
    --values deploy/kind/values.yaml --values "$work/secrets-values.json" --timeout 10m "$@"
}

step "Installing the chart"
install
wait_services

step "The services' secrets arrived through the External Secrets Operator"
kubectl --namespace "$namespace" get externalsecret dispute-portal-secrets --output json \
  | jq -e '.status.conditions[] | select(.type == "Ready") | .status == "True"'
# The Secret is the operator's copy of the map, and not owned by the ExternalSecret, so Helm recreating that hook on
# an upgrade never deletes the Secret the pods read.
kubectl --namespace "$namespace" get secret dispute-portal-secrets --output json | jq -e --arg api "$api_password" '
  (.data["api-password"] | @base64d) == $api and ((.metadata.ownerReferences // []) | length == 0)' > /dev/null
echo "dispute-portal-secrets filled from the secret store"

step "Every application container runs as non-root with a read-only root file system"
selector="app.kubernetes.io/instance=$release"
kubectl --namespace "$namespace" get pods --selector "$selector" --field-selector status.phase=Running --output json \
  | jq -e '[.items[] | .spec.securityContext.runAsNonRoot == true and
      all(.spec.containers[]; .securityContext.readOnlyRootFilesystem == true and .securityContext.allowPrivilegeEscalation == false)]
      | length > 0 and all'

step "A dispute lodged through the gateway becomes the client's SMS and push message"
# A port forward stays on the one pod it picked, so it is started again whenever the gateway's pods are replaced.
forward_gateway() {
  [ -n "$forward_pid" ] && kill "$forward_pid" 2>/dev/null || true
  kubectl --namespace "$namespace" port-forward "service/$release-gateway" 18080:80 > /dev/null &
  forward_pid=$!
  for _ in $(seq 1 30); do
    curl --silent --fail --output /dev/null http://localhost:18080/api/v1/status && return 0
    sleep 1
  done
  echo "The gateway did not answer through the port forward" >&2
  return 1
}
forward_gateway
curl --fail --silent --show-error http://localhost:18080/api/v1/me | jq -e '.firstName == "Thandiwe"'
reference=$(curl --fail --silent --show-error -X POST http://localhost:18080/api/v1/disputes \
  -H 'Content-Type: application/json' \
  -d '{"transactionId":"TXN-D001-0103","reason":"DuplicateCharge","description":"Charged twice.","hardship":false}' \
  | jq -r '.summary.reference')
echo "Lodged $reference"
query() {
  kubectl --namespace "$namespace" exec deployment/postgres -- \
    psql --username disputes --dbname disputes --tuples-only --no-align --command "$1"
}
sent=""
for _ in $(seq 1 30); do
  sent=$(query "SELECT string_agg(channel, ',' ORDER BY channel) FROM notifications.notifications WHERE body LIKE '%$reference%' AND status = 'Sent'")
  [ "$sent" = "Push,Sms" ] && break
  sleep 2
done
[ "$sent" = "Push,Sms" ] || { echo "$reference was never sent as a client message" >&2; exit 1; }
echo "$reference sent as an SMS and a push message through the messaging gateway"

step "A client's document is kept in the locked bucket and downloads unchanged"
id=$(curl --fail --silent --show-error 'http://localhost:18080/api/v1/disputes?view=active' \
  | jq -r --arg ref "$reference" '.[] | select(.reference == $ref) | .id')
etag=$(curl --fail --silent --show-error --dump-header - --output /dev/null "http://localhost:18080/api/v1/disputes/$id" \
  | tr -d '\r' | awk -F': ' 'tolower($1) == "etag" {print $2}')
printf '%%PDF-1.7\n1 0 obj << /Type /Catalog >> endobj\n%%%%EOF\n' > "$work/statement.pdf"
document=$(curl --fail --silent --show-error -X POST "http://localhost:18080/api/v1/disputes/$id/evidence" \
  -H "If-Match: $etag" -F "file=@$work/statement.pdf;type=application/pdf" | jq -r '.documents[0].id')
curl --fail --silent --show-error --output "$work/downloaded.pdf" "http://localhost:18080/api/v1/disputes/$id/evidence/$document"
cmp "$work/statement.pdf" "$work/downloaded.pdf"
echo "Document $document kept in SeaweedFS and downloaded unchanged"

step "The partition job runs as its own login"
kubectl --namespace "$namespace" delete job partitions-now --ignore-not-found
kubectl --namespace "$namespace" create job partitions-now --from="cronjob/$release-partitions"
kubectl --namespace "$namespace" wait --for=condition=complete job/partitions-now --timeout=120s

step "The API's management port answers health and nothing else"
# Port forwarding goes around the network policies, so this checks the application itself.
api_pod=$(kubectl --namespace "$namespace" get pods --selector "$selector,app.kubernetes.io/component=api" \
  --field-selector status.phase=Running --output name | head -1)
kubectl --namespace "$namespace" port-forward "$api_pod" 18081:8081 > /dev/null &
management_pid=$!
for _ in $(seq 1 30); do
  curl --silent --fail --output /dev/null -H 'Host: localhost' http://localhost:18081/health/ready && break
  sleep 1
done
curl --silent --fail --output /dev/null -H 'Host: localhost' http://localhost:18081/health/ready
status=$(curl --silent --output /dev/null --write-out '%{http_code}' -H 'Host: localhost' http://localhost:18081/api/v1/me)
kill "$management_pid" 2>/dev/null || true
[ "$status" = "404" ] || { echo "The management port answered /api/v1/me with $status" >&2; exit 1; }
echo "Health on 8081, the API refused there (404)"

step "The network policies are enforced"
# A pod outside the release, with nothing allowing it in, must not reach the API, while the gateway's public port is
# open to it. Checking both shows the refusal is the policy, not a broken network. The probe answers with its exit
# code (0 connected, 2 refused, 3 name not found), which kubectl passes on; anything else is a probe that never ran,
# and fails the script rather than passing as "refused". Names are given in full: BusyBox's nslookup ignores the
# cluster's search domains.
# The probe's script is single-quoted on purpose: it runs in the pod, with the host and port as $0 and $1.
# shellcheck disable=SC2016
reach() {
  set +e
  kubectl --namespace "$namespace" run "reach-$1-$RANDOM" --rm --attach --quiet --restart=Never \
    --image=postgres:18.7-alpine@sha256:4239b4eefbca93fc6c8acc998198c6fdccfdf74d1c05f4aebf882998bdc01411 \
    --command -- sh -c 'nslookup "$0" > /dev/null 2>&1 || exit 3; nc -z -w 5 "$0" "$1" || exit 2' \
    "$2.$namespace.svc.cluster.local" "$3" > /dev/null 2>&1
  result=$?
  set -e
  case "$result" in
    0) echo connected ;;
    2) echo refused ;;
    3) echo name-not-found ;;
    *) echo "probe-failed-$result" ;;
  esac
}
gateway_result=$(reach gateway "$release-gateway" 80)
api_result=$(reach api "$release-api" 8080)
echo "gateway: $gateway_result, api: $api_result"
[ "$gateway_result" = "connected" ] || { echo "A pod outside the release could not reach the gateway" >&2; exit 1; }
[ "$api_result" = "refused" ] || { echo "Expected the API to be refused, got: $api_result" >&2; exit 1; }

step "An upgrade that changes the pods runs the migrations again and releases every service"
generations() {
  kubectl --namespace "$namespace" get deployments,rollouts --selector "$selector" \
    --output jsonpath='{range .items[*]}{.metadata.name}={.metadata.generation} {end}'
}
before=$(generations)
started=$(date -u +%Y-%m-%dT%H:%M:%SZ)
install --set-string "podAnnotations.dispute-portal/rollout=$(date +%s)"
wait_services
after=$(generations)
echo "before: $before"
echo "after:  $after"
for entry in $before; do
  name=${entry%%=*}
  old=${entry#*=}
  new=$(echo "$after" | tr ' ' '\n' | grep "^$name=" | cut -d= -f2)
  [ "$new" -gt "$old" ] || { echo "$name did not roll" >&2; exit 1; }
done
# Both migration jobs were created by this upgrade (after $started) and succeeded once.
kubectl --namespace "$namespace" get jobs --selector "$selector,app.kubernetes.io/component=migrate" --output json \
  | jq -e --arg started "$started" '[.items[] | .metadata.creationTimestamp >= $started and .status.succeeded == 1]
      | length == 2 and all'

forward_gateway

# Both canaries went through their steps to the new version.
for rollout in gateway api; do
  kubectl --namespace "$namespace" get rollout "$release-$rollout" --output json \
    | jq -e '.status.stableRS == .status.currentPodHash and .status.currentStepIndex == (.spec.strategy.canary.steps | length)' > /dev/null \
    || { echo "$rollout did not finish its canary steps" >&2; exit 1; }
done

step "A release whose new pods never become ready is aborted, and the running version keeps serving"
# An image that isn't there stands in for any new version that never becomes ready. It is set on the Rollout itself,
# because the migration jobs run the same image and a Helm release would stop at them first.
stable=$(kubectl --namespace "$namespace" get rollout "$release-api" --output jsonpath='{.status.stableRS}')
image=$(kubectl --namespace "$namespace" get rollout "$release-api" --output jsonpath='{.spec.template.spec.containers[0].image}')
kubectl --namespace "$namespace" patch rollout "$release-api" --type json \
  --patch '[{"op": "replace", "path": "/spec/template/spec/containers/0/image", "value": "ci.local/dispute-portal-api:never-built"}]'
aborted=false
for _ in $(seq 1 90); do
  if kubectl --namespace "$namespace" get rollout "$release-api" --output json \
      | jq -e '.status.abort == true and .status.phase == "Degraded"' > /dev/null; then
    aborted=true
    break
  fi
  # The client is served throughout, by the version that was already running.
  curl --fail --silent --show-error http://localhost:18080/api/v1/me | jq -e '.firstName == "Thandiwe"' > /dev/null
  sleep 2
done
[ "$aborted" = true ] || { echo "The broken release was not aborted" >&2; exit 1; }
kubectl --namespace "$namespace" get rollout "$release-api" --output json | jq -e --arg stable "$stable" '
  .status.stableRS == $stable and .status.availableReplicas >= 1' > /dev/null
curl --fail --silent --show-error http://localhost:18080/api/v1/me | jq -e '.firstName == "Thandiwe"' > /dev/null
echo "Aborted after the progress deadline; every ready pod still runs the previous version"
# Putting the previous image back is a rollback to the stable version, which Argo Rollouts does at once.
kubectl --namespace "$namespace" patch rollout "$release-api" --type json \
  --patch "[{\"op\": \"replace\", \"path\": \"/spec/template/spec/containers/0/image\", \"value\": \"$image\"}]"
wait_rollout api

step "Passed"
