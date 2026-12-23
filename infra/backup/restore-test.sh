#!/usr/bin/env bash
# Restauração de um backup em MÁQUINA LIMPA (M4-T15): sobe um postgres:17-alpine descartável (sem relação com o do
# Limiar), recria os papéis (roles.sql), restaura o dump, reaplica os grants e confere o resultado. Não toca no banco real.
#
#   ./backup/restore-test.sh /var/backups/limiar/limiar-<data>.dump
#   # ou baixe o dump e o .sha256 PELO REMOTO CRYPT (rclone copy limiar-crypt:dumps/limiar-<data>.dump ...), que decifra,
#   # para qualquer máquina com Docker e rode o mesmo comando. Baixado direto do bucket, o arquivo vem cifrado.
#
# Confere: tabelas e triggers append-only presentes, carteiras = Σ lançamentos do ledger (por conta e por banca),
# e que o limiar_app restaurado continua sem poder desligar trigger nem TRUNCATE.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
pgdir="$here/../postgres"
dump=${1:?uso: $0 <arquivo.dump>}
[[ -s $dump ]] || { echo "dump não encontrado ou vazio: $dump" >&2; exit 2; }
# Os arquivos de um remoto crypt começam por "RCLONE\0\0": quem chega assim não passou pelo remoto que decifra.
if [[ $(head -c 6 "$dump") == RCLONE ]]; then
  echo "arquivo ainda cifrado: baixe o dump e o .sha256 pelo remoto crypt (rclone copy <remoto-crypt>:<pasta>/…), com o rclone.conf que tem a senha e o sal" >&2
  exit 2
fi
if [[ -f $dump.sha256 ]]; then
  (cd "$(dirname "$dump")" && sha256sum -c "$(basename "$dump").sha256" >/dev/null) || { echo "sha256 NÃO confere: dump corrompido" >&2; exit 1; }
  echo "sha256 ok"
else
  echo "aviso: sem $(basename "$dump").sha256; integridade do arquivo não conferida" >&2
fi

name=limiar-restore-test-$$
img=${RESTORE_PG_IMAGE:-postgres:17-alpine}
cleanup() { docker rm -f "$name" >/dev/null 2>&1 || true; }
trap cleanup EXIT
fail=0
step() { printf '== %s\n' "$*"; }

step "postgres limpo ($img)"
docker run -d --name "$name" -e POSTGRES_PASSWORD=restore-test "$img" >/dev/null
for _ in $(seq 1 60); do
  docker exec "$name" pg_isready -q -U postgres 2>/dev/null && docker exec "$name" psql -U postgres -tAc 'select 1' >/dev/null 2>&1 && break
  sleep 1
done
sup() { docker exec -i "$name" psql -X -q -t -A -v ON_ERROR_STOP=1 -U postgres "$@"; }

step "papéis e banco (roles.sql)"
docker cp "$pgdir/roles.sql" "$name:/tmp/roles.sql"
docker cp "$pgdir/grants.sql" "$name:/tmp/grants.sql"
docker exec "$name" psql -X -q -v ON_ERROR_STOP=1 -U postgres -d postgres -v owner_pw=restore-owner -v app_pw=restore-app -f /tmp/roles.sql

step "pg_restore ($(du -h "$dump" | cut -f1))"
docker exec -i "$name" pg_restore -U postgres -d limiar --no-owner --no-acl --role=limiar_owner --exit-on-error < "$dump"

step "grants.sql como limiar_owner"
docker exec -e PGPASSWORD=restore-owner "$name" psql -X -q -v ON_ERROR_STOP=1 -h 127.0.0.1 -U limiar_owner -d limiar -f /tmp/grants.sql

check() { # descrição, SQL que devolve 't' quando ok
  local r; r=$(sup -d limiar -c "$2" | tr -d '[:space:]')
  if [[ $r == t ]]; then printf '  ok    %s\n' "$1"; else printf '  FALHA %s (obtido: %s)\n' "$1" "$r"; fail=$((fail + 1)); fi
}
step "conferência"
check "tabelas do ledger presentes" "SELECT count(*) = 5 FROM pg_tables WHERE schemaname='public' AND tablename IN ('chip_ledger','house_ledger','wallets','table_escrow','wallet_operations')"
check "triggers append-only presentes (6)" "SELECT count(*) = 6 FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid WHERE NOT t.tgisinternal AND c.relname IN ('chip_ledger','house_ledger','wallet_operations')"
check "histórico de migrações presente" "SELECT count(*) >= 3 FROM \"__EFMigrationsHistory\""
check "todas as tabelas são do limiar_owner" "SELECT bool_and(tableowner = 'limiar_owner') FROM pg_tables WHERE schemaname='public'"
check "carteira = Σ chip_ledger, por conta" "SELECT NOT EXISTS (SELECT 1 FROM wallets w WHERE w.balance <> COALESCE((SELECT SUM(delta) FROM chip_ledger l WHERE l.user_id = w.user_id), 0))"
check "banca = Σ house_ledger, por faixa" "SELECT NOT EXISTS (SELECT 1 FROM house_accounts h WHERE h.balance <> COALESCE((SELECT SUM(delta) FROM house_ledger l WHERE l.tier = h.tier), 0))"
check "nenhum saldo negativo" "SELECT NOT EXISTS (SELECT 1 FROM wallets WHERE balance < 0) AND NOT EXISTS (SELECT 1 FROM house_accounts WHERE balance < 0)"
for stmt in "ALTER TABLE chip_ledger DISABLE TRIGGER ALL" "TRUNCATE chip_ledger"; do
  if docker exec -e PGPASSWORD=restore-app "$name" psql -X -q -h 127.0.0.1 -U limiar_app -d limiar -c "$stmt" >/dev/null 2>&1; then
    echo "  FALHA limiar_app conseguiu: $stmt"; fail=$((fail + 1)); else echo "  ok    limiar_app recusado: $stmt"; fi
done
summary=$(sup -d limiar -c "SELECT (SELECT count(*) FROM users) || ' contas, ' || (SELECT count(*) FROM chip_ledger) || ' lançamentos, ' || (SELECT count(*) FROM hand_history) || ' mãos'")
echo "  info  restaurado: $summary"
(( fail == 0 )) && echo "Restauração ok." || { echo "$fail conferência(s) falharam."; exit 1; }
