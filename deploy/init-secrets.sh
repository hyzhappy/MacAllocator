#!/bin/sh
set -eu

cd "$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)"
if [ -e .secrets ]; then
    if [ -s .secrets/postgres_password ] && [ -s .secrets/db_app_password ] &&
       [ -s .secrets/ConnectionStrings__MacAllocator ] && [ -s .secrets/Authentication__AdminApiKey ]; then
        printf '%s\n' 'Existing deployment secrets retained.'
        exit 0
    fi
    printf '%s\n' 'Incomplete .secrets directory; restore the original secret files before continuing.' >&2
    exit 1
fi
command -v openssl >/dev/null 2>&1 || { printf '%s\n' 'Install openssl first.' >&2; exit 1; }

umask 077
mkdir .secrets
postgres_password=$(openssl rand -hex 32)
app_password=$(openssl rand -hex 32)
admin_key=$(openssl rand -hex 32)
printf '%s' "$postgres_password" > .secrets/postgres_password
printf '%s' "$app_password" > .secrets/db_app_password
printf '%s' "Host=db;Port=5432;Database=macallocator;Username=macallocator;Password=$app_password;Timeout=5;Command Timeout=15;GSS Encryption Mode=Disable" > .secrets/ConnectionStrings__MacAllocator
printf '%s' "$admin_key" > .secrets/Authentication__AdminApiKey
# Individual files must be readable by the non-root API user through Compose bind mounts.
# The parent directory stays 0700, preventing other host users from traversing it on Linux.
chmod 0644 .secrets/*
unset postgres_password app_password admin_key
printf '%s\n' 'Deployment secrets initialized; no credentials were printed.'
