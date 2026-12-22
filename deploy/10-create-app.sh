#!/bin/sh
set -eu

# Runs only when PostgreSQL initializes an empty volume. The API role is not a superuser.
app_password=$(cat /run/secrets/db_app_password)
psql --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
    --set=ON_ERROR_STOP=1 --set=app_password="$app_password" <<'SQL'
CREATE ROLE macallocator LOGIN PASSWORD :'app_password';
ALTER DATABASE macallocator OWNER TO macallocator;
SQL
unset app_password
