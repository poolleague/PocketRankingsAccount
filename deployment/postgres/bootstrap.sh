#!/bin/sh
set -eu
# Credentials are read from protected mounts and are never command arguments or stdout.
export PGPASSWORD="$(cat /run/secrets/postgres/password)"
# A socket-only initialization server can pass pg_isready before the private TCP service exists.
attempt=0
until pg_isready -q -h "$PGHOST" -U "$PGUSER" -d "$PGDATABASE"; do
  attempt=$((attempt + 1))
  if [ "$attempt" -ge 20 ]; then printf '%s\n' 'Product database TCP readiness timed out.' >&2; exit 1; fi
  sleep 1
done
psql -X -q -v ON_ERROR_STOP=1 -f /opt/database/roles.sql
for role in pocketrankings_migrator pocketrankings_runtime; do
  case "$role" in
    pocketrankings_migrator) secret=/run/secrets/postgres/migrator-password ;;
    pocketrankings_runtime) secret=/run/secrets/postgres/runtime-password ;;
  esac
  password="$(cat "$secret")"
  test -n "$password"
  printf '%s\n%s\n' "$password" "$password" | psql -X -q -v ON_ERROR_STOP=1 -c "\\password $role"
  unset password
done
psql -X -q -v ON_ERROR_STOP=1 -c 'ALTER ROLE pocketrankings_migrator LOGIN; ALTER ROLE pocketrankings_runtime LOGIN;'
unset PGPASSWORD
printf '%s\n' 'Product database roles prepared.'
