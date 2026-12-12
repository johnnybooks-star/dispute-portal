#!/usr/bin/env bash
# Installs the Helm chart on a throwaway kind cluster and proves it works end to end:
#   - the migration hooks run and every service becomes ready, as non-root with a read-only file system;
#   - a dispute lodged through the gateway reaches Kafka and becomes the client's SMS and push message;
#   - the partition maintenance job runs as its own login;
#   - the network policies are enforced: a pod outside the release cannot reach the API, only the gateway;
#   - an upgrade runs the migrations again and keeps everything ready.
#
# Usage: scripts/kind-smoke.sh [--keep]     (--keep leaves the cluster running afterwards)
# Needs docker, kind, kubectl, helm, curl, jq and openssl. Images are built from this checkout.
set -euo pipefail

cluster="${KIND_CLUSTER:-dispute-portal}"
namespace=disputes
release=dispute-portal
keep=false
[ "${1:-}" = "--keep" ] && keep=true

root="$(cd "$(dirname "$0")/.." && pwd)"
cd "$root"

forward_pid=""
cleanup() {
  status=$?
  [ -n "$forward_pid" ] && kill "$forward_pid" 2>/dev/null || true
  if [ "$status" -ne 0 ]; then
    echo "--- failed; cluster state follows ---" >&2
    kubectl --namespace "$namespace" get pods,jobs,events --sort-by=.metadata.creationTimestamp >&2 || true
    for pod in $(kubectl --namespace "$namespace" get pods --output name 2>/dev/null); do
      echo "--- $pod ---" >&2
      kubectl --namespace "$namespace" logs "$pod" --all-containers --tail=80 >&2 || true
    done
  fi
  if [ "$keep" = false ]; then
    kind delete cluster --name "$cluster" >/dev/null 2>&1 || true
  fi
  exit "$status"
}
trap cleanup EXIT

step() { echo; echo "==> $*"; }

step "Building the images"
for component in api gateway worker notifications; do
  docker build --quiet --target "$component" --tag "ci.local/dispute-portal-$component:ci" . > /dev/null
done

step "Creating the cluster"
kind get clusters | grep --quiet --line-regexp "$cluster" || kind create cluster --name "$cluster" --wait 120s
for component in api gateway worker notifications; do
  kind load docker-image --name "$cluster" "ci.local/dispute-portal-$component:ci"
done

step "Secrets, PostgreSQL and Kafka"
kubectl create namespace "$namespace" --dry-run=client --output yaml | kubectl apply --filename -
kubectl --namespace "$namespace" create secret generic dispute-portal-secrets \
  --from-literal=owner-password="$(openssl rand -hex 16)" \
  --from-literal=api-password="$(openssl rand -hex 16)" \
  --from-literal=worker-password="$(openssl rand -hex 16)" \
  --from-literal=notifications-password="$(openssl rand -hex 16)" \
  --from-literal=maintenance-password="$(openssl rand -hex 16)" \
  --from-literal=audit-fingerprint-key="$(openssl rand -hex 32)" \
  --dry-run=client --output yaml | kubectl apply --filename -
kubectl --namespace "$namespace" create configmap postgres-initdb \
  --from-file=deploy/postgres/initdb/10-application-login.sh \
  --from-file=deploy/kind/20-maintenance-login.sh \
  --dry-run=client --output yaml | kubectl apply --filename -
kubectl --namespace "$namespace" apply --filename deploy/kind/dependencies.yaml
kubectl --namespace "$namespace" rollout status deployment/postgres --timeout=180s
kubectl --namespace "$namespace" rollout status deployment/kafka --timeout=300s
kubectl --namespace "$namespace" wait --for=condition=complete job/kafka-topics --timeout=300s

install() {
  helm upgrade --install "$release" deploy/helm/dispute-portal --namespace "$namespace" \
    --values deploy/kind/values.yaml --wait --timeout 10m
}

step "Installing the chart"
install
for deployment in gateway api worker notifications; do
  kubectl --namespace "$namespace" rollout status "deployment/$release-$deployment" --timeout=120s
done

step "Every application container runs as non-root with a read-only root file system"
selector="app.kubernetes.io/instance=$release"
kubectl --namespace "$namespace" get pods --selector "$selector" --field-selector status.phase=Running --output json \
  | jq -e '[.items[] | .spec.securityContext.runAsNonRoot == true and
      all(.spec.containers[]; .securityContext.readOnlyRootFilesystem == true and .securityContext.allowPrivilegeEscalation == false)]
      | length > 0 and all'

step "A dispute lodged through the gateway becomes the client's SMS and push message"
kubectl --namespace "$namespace" port-forward "service/$release-gateway" 18080:80 > /dev/null &
forward_pid=$!
for attempt in $(seq 1 30); do
  curl --silent --fail --output /dev/null http://localhost:18080/api/v1/status && break
  sleep 1
done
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
for attempt in $(seq 1 30); do
  sent=$(query "SELECT string_agg(channel, ',' ORDER BY channel) FROM notifications.notifications WHERE body LIKE '%$reference%'")
  [ "$sent" = "Push,Sms" ] && break
  sleep 2
done
[ "$sent" = "Push,Sms" ] || { echo "$reference never became a client message" >&2; exit 1; }
echo "$reference recorded as an SMS and a push message"

step "The partition job runs as its own login"
kubectl --namespace "$namespace" delete job partitions-now --ignore-not-found
kubectl --namespace "$namespace" create job partitions-now --from="cronjob/$release-partitions"
kubectl --namespace "$namespace" wait --for=condition=complete job/partitions-now --timeout=120s

step "The network policies are enforced"
# A pod outside the release, with nothing allowing it in, must not reach the API, while the gateway's public port is
# open to it. Checking both shows the refusal is the policy, not a broken network.
reach() {
  kubectl --namespace "$namespace" run "reach-$1-$RANDOM" --rm --attach --quiet --restart=Never \
    --image=postgres:18.7-alpine@sha256:4239b4eefbca93fc6c8acc998198c6fdccfdf74d1c05f4aebf882998bdc01411 \
    --command -- nc -z -w 5 "$2" "$3"
}
reach gateway "$release-gateway" 80
if reach api "$release-api" 8080; then
  echo "A pod outside the release reached the API: the network policy is not enforced" >&2
  exit 1
fi
echo "Gateway reachable, API refused"

step "An upgrade runs the migrations again and stays ready"
install
kubectl --namespace "$namespace" get jobs --selector "$selector,app.kubernetes.io/component=migrate" \
  --output jsonpath='{range .items[*]}{.metadata.name} {.status.succeeded}{"\n"}{end}'
for deployment in gateway api worker notifications; do
  kubectl --namespace "$namespace" rollout status "deployment/$release-$deployment" --timeout=120s
done

step "Passed"
