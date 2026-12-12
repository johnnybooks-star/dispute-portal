#!/bin/sh
# Test-cluster only: the login the partition maintenance job uses, with the role the migrations grant the partition
# function to. In a real environment the platform creates it, like the other logins (deploy/helm/dispute-portal/README.md).
set -eu

psql --set=ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<'SQL'
\getenv maintenance_password MAINTENANCE_PASSWORD
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'disputes_maintenance') THEN
        CREATE ROLE disputes_maintenance NOLOGIN;
    END IF;
END
$$;
CREATE ROLE disputes_maintainer LOGIN PASSWORD :'maintenance_password' IN ROLE disputes_maintenance;
SQL
