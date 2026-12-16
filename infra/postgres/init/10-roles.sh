#!/bin/sh
# Executado pelo entrypoint oficial do postgres no PRIMEIRO boot de um volume vazio (docker-entrypoint-initdb.d).
# Cria limiar_owner, limiar_app e o banco `limiar` (roles.sql). As senhas vêm do ambiente do container, nunca do git.
set -eu
for name in LIMIAR_OWNER_PASSWORD LIMIAR_APP_PASSWORD; do
  eval "value=\${$name:-}"
  [ -n "$value" ] || { echo "init: defina $name no .env (openssl rand -hex 24)" >&2; exit 1; }
done
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname postgres \
  -v owner_pw="$LIMIAR_OWNER_PASSWORD" -v app_pw="$LIMIAR_APP_PASSWORD" \
  -f /etc/limiar/roles.sql
