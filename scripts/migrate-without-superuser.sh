#!/usr/bin/env bash
# Proves the migrations need no superuser, as on Amazon RDS, where the schema owner can at most create roles. Docker
# compose and kind run them as a superuser, so without this a migration that needs more would only fail in the cloud.
#
# On an empty PostgreSQL it does what infra/terraform/README.md says the bootstrap does on RDS, in the same order:
#   1. as the administrator: an owner login that may create databases and roles, and that becomes a member of each role
#      it creates (PostgreSQL 16 and later no longer make the creator a member on its own);
#   2. as the owner: the database, then the service logins (the same scripts as compose and kind);
#   3. as the owner: both migration jobs, from the built images; then both again, which must change nothing;
#   4. each login can do its own job and no more.
#
# Usage: scripts/migrate-without-superuser.sh <api image> <notifications image>
# Needs docker. Leaves nothing behind.
set -euo pipefail

api_image="$1"
notifications_image="$2"
postgres_image=postgres:18.7-alpine@sha256:4239b4eefbca93fc6c8acc998198c6fdccfdf74d1c05f4aebf882998bdc01411
root="$(cd "$(dirname "$0")/.." && pwd)"
run="migrate-without-superuser-$$"
owner_password="$(openssl rand -hex 16)"

cleanup() {
  docker rm --force "$run-postgres" > /dev/null 2>&1 || true
  docker network rm "$run" > /dev/null 2>&1 || true
}
trap cleanup EXIT

docker network create "$run" > /dev/null
docker run --detach --name "$run-postgres" --network "$run" \
  --env POSTGRES_PASSWORD="$(openssl rand -hex 16)" "$postgres_image" > /dev/null
for _ in $(seq 1 60); do
  docker exec "$run-postgres" pg_isready --username postgres --quiet && break
  sleep 1
done
# pg_isready answers during the image's own first start too; wait until the server is up for good.
sleep 3
docker exec "$run-postgres" pg_isready --username postgres --quiet

as_admin() { docker exec --interactive "$run-postgres" psql --quiet --set=ON_ERROR_STOP=1 --username postgres "$@"; }
as_owner() {
  docker exec --interactive --env PGPASSWORD="$owner_password" "$run-postgres" \
    psql --quiet --set=ON_ERROR_STOP=1 --host localhost --username disputes "$@"
}

echo "==> 1. The owner, as the administrator"
as_admin --dbname postgres <<SQL
CREATE ROLE disputes LOGIN CREATEDB CREATEROLE PASSWORD '$owner_password';
ALTER ROLE disputes SET createrole_self_grant = 'set, inherit';
SQL
[ "$(as_admin --dbname postgres --tuples-only --no-align --command "SELECT rolsuper FROM pg_roles WHERE rolname = 'disputes'")" = "f" ]

echo "==> 2. The database and the logins, as the owner"
as_owner --dbname postgres --command "CREATE DATABASE disputes"
for script in deploy/postgres/initdb/10-application-login.sh deploy/kind/20-maintenance-login.sh; do
  docker exec --interactive \
    --env PGHOST=localhost --env PGPASSWORD="$owner_password" --env POSTGRES_USER=disputes --env POSTGRES_DB=disputes \
    --env DISPUTES_APP_PASSWORD=api-test --env DISPUTES_WORKER_PASSWORD=worker-test \
    --env NOTIFICATIONS_PASSWORD=notifications-test --env MAINTENANCE_PASSWORD=maintenance-test \
    "$run-postgres" sh < "$root/$script" > /dev/null
done

echo "==> 3. Both migration jobs as the owner, twice"
connection="Host=$run-postgres;Database=disputes;Username=disputes;Password=$owner_password;GSS Encryption Mode=Disable"
migrate() {
  docker run --rm --network "$run" --env "$2=$connection" \
    --env Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command=None "$1" --migrate
}
for attempt in first second; do
  echo "--- $attempt run"
  migrate "$api_image" ConnectionStrings__Disputes
  migrate "$notifications_image" ConnectionStrings__Notifications
done

echo "==> 4. Each login does its own job and no more"
as_login() {
  docker exec --env PGPASSWORD="$2" "$run-postgres" \
    psql --quiet --set=ON_ERROR_STOP=1 --host localhost --username "$1" --dbname disputes --tuples-only --no-align --command "$3"
}
as_login disputes_api api-test "SELECT count(*) FROM disputes.disputes" > /dev/null
as_login disputes_maintainer maintenance-test "SELECT disputes.create_dispute_event_partitions(12)" > /dev/null
if as_login notifications_service notifications-test "SELECT count(*) FROM disputes.disputes" > /dev/null 2>&1; then
  echo "The notifications login could read disputes" >&2
  exit 1
fi
echo "Passed: the migrations ran without a superuser, twice, and each login is limited to its own work"
