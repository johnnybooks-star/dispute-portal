#!/bin/sh
# Starts the whole Dispute Portal in one container, for a reviewer to try with a single docker run:
#
#   PostgreSQL -> migrations and the demo client's history -> the API's least-privilege login -> API -> gateway
#
# The same images run separately in docker compose and Kubernetes. This container is for evaluation only: everything
# runs in one place and the data lives in the container.
#
# Who runs what. This script is PID 1 and runs as root, but only to start and stop the others; it runs no
# application code. PostgreSQL runs as postgres, the API as api and the gateway as gateway. The passwords are
# generated on first start into a file only root can read, and reach each process through its environment, never
# its command line. So a bug in the API or the gateway gives at most the API's least-privilege login: neither can
# read the owner password or the database files.
set -eu

app_dir="${APP_DIR:-/app}"
run_as="${RUN_AS:-su-exec}"          # drops to the given user; overridable only to test this script outside the image
export PGDATA="${PGDATA:-/var/lib/postgresql/18/demo}"
secrets="${SECRETS_FILE:-/var/lib/postgresql/demo-secrets}"
export PGHOST=127.0.0.1 PGPORT=5432 PGUSER=disputes PGDATABASE=disputes

log() { echo "dispute-portal: $*"; }

postgres_pid="" api_pid="" gateway_pid=""

# Stops everything in reverse order and waits for each, so nothing is killed halfway through shutting down.
stop() {
    code="${1:-0}"
    trap - TERM INT
    log "stopping"
    for pid in $gateway_pid $api_pid; do kill -TERM "$pid" 2>/dev/null || true; done
    for pid in $gateway_pid $api_pid; do wait "$pid" 2>/dev/null || true; done
    if [ -n "$postgres_pid" ]; then
        $run_as postgres pg_ctl -D "$PGDATA" -m fast -w stop > /dev/null 2>&1 || kill -TERM "$postgres_pid" 2>/dev/null || true
        wait "$postgres_pid" 2>/dev/null || true
    fi
    exit "$code"
}
trap 'stop 0' TERM INT

# First start: the passwords, then the database cluster. The passwords are written first, so a container stopped
# halfway through simply runs initdb again on the next start.
random() { head -c "$1" /dev/urandom | od -An -tx1 | tr -d ' \n'; }
if [ ! -s "$secrets" ]; then
    (umask 077 && printf 'OWNER_PASSWORD=%s\nAPP_PASSWORD=%s\n' "$(random 18)" "$(random 18)" > "$secrets")
fi
# Written just above by this script, so there is nothing for ShellCheck to follow.
# shellcheck source=/dev/null
. "$secrets"
# The audit fingerprint key: 32 random bytes as hex. Added to a secrets file from an earlier version if it is missing.
if [ -z "${AUDIT_KEY:-}" ]; then
    AUDIT_KEY=$(random 32)
    printf 'AUDIT_KEY=%s\n' "$AUDIT_KEY" >> "$secrets"
fi
# The key the gateway signs identities with, shared by the gateway and the API only. Added the same way.
if [ -z "${IDENTITY_KEY:-}" ]; then
    IDENTITY_KEY=$(random 32)
    printf 'IDENTITY_KEY=%s\n' "$IDENTITY_KEY" >> "$secrets"
fi

if [ ! -s "$PGDATA/PG_VERSION" ]; then
    log "creating the database"
    rm -rf "$PGDATA" && mkdir -p "$PGDATA" && chown postgres "$PGDATA" && chmod 0700 "$PGDATA"
    pwfile=$(mktemp) && chown postgres "$pwfile" && printf '%s' "$OWNER_PASSWORD" > "$pwfile"
    $run_as postgres initdb --username=disputes --auth=scram-sha-256 --pwfile="$pwfile" --encoding=UTF8 --locale=C > /dev/null
    rm -f "$pwfile"
fi

# Only reachable from inside the container.
$run_as postgres postgres -c listen_addresses=127.0.0.1 -c port=5432 &
postgres_pid=$!

until pg_isready -q -d postgres; do
    kill -0 "$postgres_pid" 2>/dev/null || { log "PostgreSQL did not start"; exit 1; }
    sleep 0.5
done

PGPASSWORD="$OWNER_PASSWORD" psql -q -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = 'disputes'" | grep -q 1 \
    || PGPASSWORD="$OWNER_PASSWORD" psql -q -d postgres -c "CREATE DATABASE disputes"

# Migrations and demo data run once as the owner, like the migrate job in compose, in a short-lived process that has
# exited before the API starts.
log "applying migrations and adding the demo client's history"
log "(on a new database, PostgreSQL logs that ef_migrations_history does not exist: that is EF Core checking, not an error)"
(
    export ConnectionStrings__Disputes="Host=127.0.0.1;Database=disputes;Username=disputes;Password=$OWNER_PASSWORD"
    export DemoData__Enabled=true
    export Audit__FingerprintKey="$AUDIT_KEY"
    # On a new database EF Core first looks for its history table and logs the expected "does not exist" as an error,
    # so that one log category is switched off here. A real failure still stops the script with the exception. The
    # setting's name contains dots, which the shell cannot export, so env passes it.
    cd "$app_dir/api" && exec $run_as api env Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command=None \
        dotnet DisputePortal.Disputes.Api.dll --migrate --seed-demo
)

# The API's login: a member of the least-privilege role the migrations defined. The password is read from psql's
# environment, and the statement is never written to the server log, even if it fails.
PGPASSWORD="$OWNER_PASSWORD" APP_PASSWORD="$APP_PASSWORD" psql -q -v ON_ERROR_STOP=1 <<'SQL'
SET log_min_error_statement = panic;
SET log_statement = none;
SELECT 'CREATE ROLE disputes_api LOGIN IN ROLE disputes_app'
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'disputes_api')
\gexec
\getenv app_password APP_PASSWORD
ALTER ROLE disputes_api PASSWORD :'app_password';
SQL

evidence_dir="${EVIDENCE_DIR:-/var/lib/dispute-portal/evidence}"
mkdir -p "$evidence_dir" && chown api "$evidence_dir" && chmod 0700 "$evidence_dir"

log "starting the API and the gateway"
(
    export ConnectionStrings__Disputes="Host=127.0.0.1;Database=disputes;Username=disputes_api;Password=$APP_PASSWORD"
    export ASPNETCORE_URLS=http://127.0.0.1:5101
    export Audit__FingerprintKey="$AUDIT_KEY"
    export IdentitySigning__Key="$IDENTITY_KEY"
    # Documents in a folder only the API's user can write to. The demo has no malware scanner, so staff see each
    # document marked as not checked; compose and Kubernetes scan with ClamAV.
    export Evidence__Directory="$evidence_dir" Evidence__AllowUnscanned=true
    cd "$app_dir/api" && exec $run_as api dotnet DisputePortal.Disputes.Api.dll
) &
api_pid=$!

(
    export ReverseProxy__Clusters__api__Destinations__primary__Address=http://127.0.0.1:5101/
    export IdentitySigning__Key="$IDENTITY_KEY"
    cd "$app_dir/gateway" && exec $run_as gateway dotnet DisputePortal.Gateway.dll
) &
gateway_pid=$!

log "open http://localhost:8080"

# If any process stops, stop the rest and exit with an error, so a restart policy can start the container again.
while kill -0 "$postgres_pid" 2>/dev/null && kill -0 "$api_pid" 2>/dev/null && kill -0 "$gateway_pid" 2>/dev/null; do
    sleep 2
done
log "a process stopped unexpectedly"
stop 1
