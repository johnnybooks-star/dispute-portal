#!/bin/sh
# Runs once, when the database volume is first created (the postgres image runs every script in
# /docker-entrypoint-initdb.d at that point, and never again).
#
# Creates the logins the services connect with, each a member of a least-privilege role whose rights the migrations
# define. Migrations run separately, as the schema owner (the migrate service).
# - disputes_api (role disputes_app): reads and writes disputes, but cannot change the schema, delete disputes or
#   rewrite the timeline and audit trail.
# - disputes_worker (role disputes_relay): reads the outbox and records delivery, and cannot read disputes at all.
# - notifications_service (role notifications_app): records the events it handled and the messages it sent, in the
#   notifications schema only.
set -eu

# The passwords reach psql through its environment and are read inside the script, so they never appear on a command
# line (visible in ps) or in the server log, even if a statement fails.
psql --quiet -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<'SQL'
-- Keep the passwords below out of the server log. Only a superuser may change these settings (the compose and kind
-- set-ups run this as one). On RDS the script runs as the schema owner, and the parameter group does the same job:
-- no statement is logged, not even one that fails (infra/terraform, postgres module).
SELECT rolsuper AS is_superuser FROM pg_roles WHERE rolname = current_user \gset
\if :is_superuser
SET log_min_error_statement = panic;
SET log_statement = none;
\endif
\getenv app_password DISPUTES_APP_PASSWORD
\getenv worker_password DISPUTES_WORKER_PASSWORD
\getenv notifications_password NOTIFICATIONS_PASSWORD

-- The roles get their rights from the migrations, which run later. Created here without any, so the logins can join
-- them now; the migrations accept a role that exists as long as it has no more power than they give it.
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'disputes_app') THEN
        CREATE ROLE disputes_app NOLOGIN;
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'disputes_relay') THEN
        CREATE ROLE disputes_relay NOLOGIN;
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'notifications_app') THEN
        CREATE ROLE notifications_app NOLOGIN;
    END IF;
END
$$;

CREATE ROLE disputes_api LOGIN PASSWORD :'app_password' IN ROLE disputes_app;
CREATE ROLE disputes_worker LOGIN PASSWORD :'worker_password' IN ROLE disputes_relay;
CREATE ROLE notifications_service LOGIN PASSWORD :'notifications_password' IN ROLE notifications_app;
SQL
