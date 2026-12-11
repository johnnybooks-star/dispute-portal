#!/bin/sh
# Runs once, when the database volume is first created (the postgres image runs every script in
# /docker-entrypoint-initdb.d at that point, and never again).
#
# Creates disputes_api, the login the API connects with. It is a member of disputes_app, the least-privilege role
# whose rights the migrations define: it can read and write disputes, but cannot change the schema, delete disputes or
# rewrite the timeline and audit trail. Migrations run separately, as the schema owner (the migrate service).
set -eu

# The password reaches psql through its environment and is read inside the script, so it never appears on a command
# line (visible in ps) or in the server log, even if the statement fails.
psql --quiet -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<'SQL'
SET log_min_error_statement = panic;
SET log_statement = none;
\getenv app_password DISPUTES_APP_PASSWORD

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'disputes_app') THEN
        CREATE ROLE disputes_app NOLOGIN;
    END IF;
END
$$;

CREATE ROLE disputes_api LOGIN PASSWORD :'app_password' IN ROLE disputes_app;
SQL
