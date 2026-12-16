#!/bin/sh
# Passo de migração do deploy (M4-T15, P-76). Variáveis: PGHOST, PGUSER (limiar_owner), PGPASSWORD, PGDATABASE (limiar).
set -eu
: "${PGHOST:?defina PGHOST}" "${PGUSER:?defina PGUSER (limiar_owner)}" "${PGPASSWORD:?defina PGPASSWORD}"
export PGDATABASE="${PGDATABASE:-limiar}" PGCONNECT_TIMEOUT=10
[ "$PGUSER" = "limiar_owner" ] || { echo "migrate: rode como limiar_owner (recebi '$PGUSER')" >&2; exit 2; }

i=0
until pg_isready -q -h "$PGHOST" -d "$PGDATABASE" -U "$PGUSER"; do
  i=$((i + 1))
  [ "$i" -le 30 ] || { echo "migrate: o banco $PGHOST não respondeu em 60 s" >&2; exit 1; }
  sleep 2
done
exec psql -X -q -v ON_ERROR_STOP=1 -f /migrate/run.sql
