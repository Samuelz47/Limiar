#!/usr/bin/env bash
# Confere os papéis do banco (M4-T15, P-86, SEC-M4L-05; item do A6). Roda no host, em infra/, com o postgres no ar:
#   ./postgres/verify-roles.sh
# Conecta como limiar_app (senha do .env) e tenta o que ele NÃO pode fazer: cada tentativa tem de ser recusada. Termina com
# código 1 se alguma passar. Não altera nada (as tentativas que passariam ficam numa transação com ROLLBACK).
set -euo pipefail
cd "$(dirname "$0")/.."
. ./conferir-ambiente.sh; conferir_ambiente

env_get() { grep -E "^$1=" .env | tail -1 | cut -d= -f2-; }
[[ -f .env ]] || { echo "falta infra/.env" >&2; exit 2; }
app_pw=$(env_get LIMIAR_APP_PASSWORD); owner_pw=$(env_get LIMIAR_OWNER_PASSWORD)
[[ -n $app_pw && -n $owner_pw ]] || { echo "LIMIAR_APP_PASSWORD e LIMIAR_OWNER_PASSWORD devem estar no .env" >&2; exit 2; }

compose=(docker compose)
run_sql() { # papel, senha, sql -> stdout+stderr do psql; o código de saída é o do psql
  "${compose[@]}" exec -T -e "PGPASSWORD=$2" postgres psql -X -q -t -A -h 127.0.0.1 -U "$1" -d limiar -v ON_ERROR_STOP=1 -c "$3" 2>&1
}

fail=0
expect_denied() { # descrição, sql
  local out
  if out=$(run_sql limiar_app "$app_pw" "BEGIN; $2; ROLLBACK;"); then
    printf '  FALHA %-58s passou (devia ser recusado)\n' "$1"; fail=$((fail + 1))
  elif grep -qiE 'must be owner|permission denied|insufficient_privilege' <<<"$out"; then
    printf '  ok    %-58s recusado\n' "$1"
  else
    printf '  FALHA %-58s falhou por outro motivo: %s\n' "$1" "$(head -1 <<<"$out")"; fail=$((fail + 1))
  fi
}

echo "Papéis do banco (limiar_app não pode mexer no ledger nem no esquema)"
if out=$(run_sql limiar_app "$app_pw" "SELECT count(*) FROM chip_ledger"); then echo "  ok    limiar_app conecta e lê chip_ledger"; else echo "  FALHA limiar_app não conectou: $out"; exit 1; fi
expect_denied "ALTER TABLE chip_ledger DISABLE TRIGGER ALL"        "ALTER TABLE chip_ledger DISABLE TRIGGER ALL"
expect_denied "ALTER TABLE house_ledger DISABLE TRIGGER ALL"       "ALTER TABLE house_ledger DISABLE TRIGGER ALL"
expect_denied "ALTER TABLE wallet_operations DISABLE TRIGGER ALL"  "ALTER TABLE wallet_operations DISABLE TRIGGER ALL"
expect_denied "TRUNCATE chip_ledger"                               "TRUNCATE chip_ledger"
expect_denied "TRUNCATE wallets CASCADE"                           "TRUNCATE wallets CASCADE"
expect_denied "DELETE FROM chip_ledger"                            "DELETE FROM chip_ledger"
expect_denied "UPDATE chip_ledger"                                 "UPDATE chip_ledger SET delta = delta"
expect_denied "UPDATE users SET display_name (coluna sem grant)"   "UPDATE users SET display_name = display_name"
expect_denied "UPDATE users SET status (suspender/reativar/excluir)" "UPDATE users SET status = status"
expect_denied "DELETE FROM wallets"                                "DELETE FROM wallets"
expect_denied "marcar exclusão por fora da função concedida"       "SELECT limiar_mark_deleting('00000000-0000-0000-0000-000000000000', 'app')"
expect_denied "DROP TABLE chip_ledger"                             "DROP TABLE chip_ledger"
expect_denied "CREATE TABLE no schema public"                      "CREATE TABLE public.limiar_intruso (i int)"
expect_denied "SET session_replication_role = replica"             "SET session_replication_role = replica"
expect_denied "ler __EFMigrationsHistory"                          'SELECT 1 FROM "__EFMigrationsHistory"'

# O limiar_app não é dono de nenhuma tabela, e o dono é o limiar_owner.
out=$(run_sql limiar_owner "$owner_pw" "SELECT count(*) FILTER (WHERE tableowner <> 'limiar_owner') FROM pg_tables WHERE schemaname = 'public'" | tr -d '[:space:]')
if [[ $out == 0 ]]; then echo "  ok    todas as tabelas do schema public são do limiar_owner"; else echo "  FALHA $out tabela(s) com outro dono"; fail=$((fail + 1)); fi

# A api tem de estar conectando como limiar_app (e nunca como limiar_owner/postgres).
conns=$("${compose[@]}" exec -T postgres psql -X -q -t -A -U postgres -d limiar -c "SELECT usename || '=' || count(*) FROM pg_stat_activity WHERE datname = 'limiar' AND pid <> pg_backend_pid() GROUP BY usename ORDER BY 1" 2>&1 | tr '\n' ' ')
echo "  info  conexões ao banco limiar agora: ${conns:-nenhuma}"
if grep -qE 'limiar_owner=|postgres=' <<<"$conns"; then echo "  FALHA há conexão aberta de limiar_owner/postgres (a api deve usar só limiar_app)"; fail=$((fail + 1)); fi

(( fail == 0 )) && echo "Tudo ok." || { echo "$fail verificação(ões) falharam."; exit 1; }
