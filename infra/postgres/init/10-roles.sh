#!/bin/sh
# Executado pelo entrypoint oficial do postgres no PRIMEIRO boot de um volume vazio (docker-entrypoint-initdb.d).
# Cria limiar_owner, limiar_app e o banco `limiar` (roles.sql). As senhas vêm do ambiente do container, nunca do git.
set -eu
: "${LIMIAR_OWNER_PASSWORD:?defina LIMIAR_OWNER_PASSWORD no .env}"
: "${LIMIAR_APP_PASSWORD:?defina LIMIAR_APP_PASSWORD no .env}"
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname postgres \
  -v owner_pw="$LIMIAR_OWNER_PASSWORD" -v app_pw="$LIMIAR_APP_PASSWORD" \
  -f /etc/limiar/roles.sql
