#!/bin/sh
# Starts the whole Dispute Portal in one container, for a reviewer to try with a single docker run:
#
#   PostgreSQL -> migrations and the demo client's history -> the API's least-privilege login -> API -> gateway
#
# The same images run separately in docker compose and Kubernetes. This container is for evaluation only: everything
# runs in one place, the data lives in the container, and the passwords are generated on first start and never leave
# it. Runs as the non-root postgres user.
set -eu

app_dir="${APP_DIR:-/app}"
export PGDATA="${PGDATA:-/var/lib/postgresql/18/demo}"
# Kept inside the data folder, which only this user can read (mode 0700).
secrets="$PGDATA/demo-secrets"
export PGHOST=127.0.0.1 PGPORT=5432 PGUSER=disputes PGDATABASE=disputes

log() { echo "dispute-portal: $*"; }

# First start: create the database cluster with a random owner password, and a random password for the API's login.
if [ ! -s "$PGDATA/PG_VERSION" ]; then
    log "creating the database"
    umask 077
    mkdir -p "$PGDATA"
    random() { head -c 18 /dev/urandom | od -An -tx1 | tr -d ' \n'; }
    owner_password=$(random)
    printf '%s' "$owner_password" > /tmp/owner-password
    initdb --username=disputes --auth=scram-sha-256 --pwfile=/tmp/owner-password --encoding=UTF8 --locale=C > /dev/null
    rm -f /tmp/owner-password
    printf 'OWNER_PASSWORD=%s\nAPP_PASSWORD=%s\n' "$owner_password" "$(random)" > "$secrets"
fi
. "$secrets"
export PGPASSWORD="$OWNER_PASSWORD"

# Only reachable from inside the container.
postgres -c listen_addresses=127.0.0.1 -c port=5432 &
postgres_pid=$!

stop() {
    log "stopping"
    kill -TERM "${gateway_pid:-}" "${api_pid:-}" 2>/dev/null || true
    pg_ctl -D "$PGDATA" -m fast -w stop > /dev/null 2>&1 || kill -TERM "$postgres_pid" 2>/dev/null || true
    exit 0
}
trap stop TERM INT

until pg_isready -q -d postgres; do sleep 0.5; done
psql -q -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = 'disputes'" | grep -q 1 \
    || psql -q -d postgres -c "CREATE DATABASE disputes"

owner="Host=127.0.0.1;Database=disputes;Username=disputes;Password=$OWNER_PASSWORD"
app="Host=127.0.0.1;Database=disputes;Username=disputes_api;Password=$APP_PASSWORD"

# Migrations and demo data run as the owner, exactly like the migrate job in compose.
log "applying migrations and adding the demo client's history"
(cd "$app_dir/api" && ConnectionStrings__Disputes="$owner" dotnet DisputePortal.Disputes.Api.dll --migrate --seed-demo)

# The API's login: a member of the least-privilege role the migrations defined.
psql -q -v ON_ERROR_STOP=1 --set app_password="$APP_PASSWORD" <<'SQL'
SELECT 'CREATE ROLE disputes_api LOGIN IN ROLE disputes_app'
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'disputes_api')
\gexec
ALTER ROLE disputes_api PASSWORD :'app_password';
SQL
unset PGPASSWORD

log "starting the API and the gateway"
(cd "$app_dir/api" && ConnectionStrings__Disputes="$app" ASPNETCORE_URLS=http://127.0.0.1:5101 exec dotnet DisputePortal.Disputes.Api.dll) &
api_pid=$!

(cd "$app_dir/gateway" && ReverseProxy__Clusters__api__Destinations__primary__Address=http://127.0.0.1:5101/ \
    exec dotnet DisputePortal.Gateway.dll) &
gateway_pid=$!

log "open http://localhost:8080"

# If any process stops, stop the container, so the platform can restart it.
while kill -0 "$postgres_pid" 2>/dev/null && kill -0 "$api_pid" 2>/dev/null && kill -0 "$gateway_pid" 2>/dev/null; do
    sleep 2
done
log "a process stopped unexpectedly"
stop
