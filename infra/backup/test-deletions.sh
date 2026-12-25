#!/usr/bin/env bash
# Teste do export-deletions.sh e da casca do reapply-deletions.sh (P-541) sem Docker, VPS nem provedor: rclone de verdade sobre um
# diretório local, `compose` e `curl` falsos. O SQL da reaplicação é testado contra o PostgreSQL em DeletionListSqlTests (.NET).
# Uso: ./test-deletions.sh  (sai 0 se passar). O test-pg-dump.sh também o chama.
set -uo pipefail
here=$(cd "$(dirname "$0")" && pwd)
command -v rclone >/dev/null || { echo "FAIL rclone não instalado (apt-get install -y rclone)" >&2; exit 2; }
real_rclone=$(command -v rclone)
t=$(mktemp -d); trap 'rm -rf "$t"' EXIT
fails=0
for v in $(compgen -e); do [[ $v == RCLONE_* || $v == BACKUP_* || $v == FAKE_* || $v == COMPOSE_CMD ]] && unset "$v"; done

mkdir -p "$t/infra/backup" "$t/bin"
cp "$here/export-deletions.sh" "$here/reapply-deletions.sh" "$here/reapply-deletions.sql" "$t/infra/backup/"
cat > "$t/compose" <<'FAKE'
#!/usr/bin/env bash
echo "$*" >> "$FAKE_ARGV"
case " $* " in
  *" ps "*) echo "${FAKE_API_RUNNING:-}" ;;
  *" -f - "*) cat > "$FAKE_SQL" ;;
  *purchase_admin*) [[ -z ${FAKE_COMPRAS:-} ]] || printf '%b\n' "$FAKE_COMPRAS" ;;
  *" psql "*) [[ -z ${FAKE_DB_DOWN:-} ]] || exit 2; [[ -z ${FAKE_ROWS:-} ]] || printf '%b\n' "$FAKE_ROWS" ;;
esac
FAKE
cat > "$t/bin/curl" <<'FAKE'
#!/usr/bin/env bash
echo "${@: -1}" >> "$FAKE_PINGS"
FAKE
cat > "$t/bin/rclone" <<FAKE
#!/usr/bin/env bash
echo "\$*" >> "$t/rclone.argv"
[[ \$1 == cat && -n "\${FAKE_CORROMPE:-}" ]] && { echo outra coisa; exit 0; }
exec "$real_rclone" "\$@"
FAKE
chmod +x "$t/compose" "$t/bin/curl" "$t/bin/rclone"
export PATH="$t/bin:$PATH" COMPOSE_CMD="$t/compose" RCLONE_CONFIG="$t/rclone.conf" BACKUP_DIR="$t/local" \
  BACKUP_DELETIONS_PING_URL="http://ping.invalid/ok" FAKE_ARGV="$t/argv" FAKE_PINGS="$t/pings" FAKE_SQL="$t/sql"
pw=$("$real_rclone" obscure senha-do-teste)
printf '[base]\ntype = local\n\n[limiar-crypt]\ntype = crypt\nremote = base:%s\npassword = %s\n\n[aberto]\ntype = crypt\nremote = base:%s\npassword = %s\nno_data_encryption = true\n' \
  "$t/dest" "$pw" "$t/dest" "$pw" > "$t/rclone.conf"

reset() { rm -rf "$t/local" "$t/dest" "$t/pings" "$t/argv" "$t/sql" "$t/rclone.argv" "$t/out"; }
export_run() { "$t/infra/backup/export-deletions.sh" >"$t/out" 2>&1; echo $?; }
check() { # nome esperado obtido
  if [[ $2 == "$3" ]]; then echo "ok   $1"; else echo "FAIL $1: esperado '$2', obtido '$3'"; sed 's/^/     | /' "$t/out" 2>/dev/null; fails=$((fails + 1)); fi
}
a=11111111-1111-4111-8111-111111111111; b=22222222-2222-4222-8222-222222222222
rows="$a,2026-12-01T10:00:00Z\n$b,2026-12-02T10:00:00Z"

# As duas cópias da checagem de destino não podem divergir.
crypt_of() { sed -n '/^require_crypt() {/,/^}/p' "$1"; }
check "require_crypt igual à do pg_dump.sh" "$(crypt_of "$here/pg_dump.sh")" "$(crypt_of "$here/export-deletions.sh")"
check "require_crypt existe" 1 "$([[ $(crypt_of "$here/export-deletions.sh" | wc -l) -gt 20 ]] && echo 1 || echo 0)"

reset
check "envia: sai 0" 0 "$(FAKE_ROWS=$rows BACKUP_RCLONE_REMOTE=limiar-crypt:dumps export_run)"
file=$(find "$t/local/exclusoes" -name 'exclusoes-*.csv')
check "envia: cabeçalho com a contagem" 1 "$(grep -cE '^# limiar-exclusoes v1 gerada=[0-9TZ:-]+ linhas=2$' "$file")"
check "envia: a cópia remota decifra igual" 0 "$("$real_rclone" cat "limiar-crypt:dumps/exclusoes/$(basename "$file")" | cmp -s - "$file"; echo $?)"
check "envia: o id não aparece no destino" 0 "$(grep -rla "$a" "$t/dest" | wc -l)"
check "envia: ping de sucesso" "http://ping.invalid/ok" "$(cat "$t/pings")"
check "envia: só apaga cópia vencida, e uma vez por dia (05h UTC)" "$([[ $(date -u +%H) == 05 ]] && echo 1 || echo 0)" \
  "$(grep -cE '^(delete|deletefile|sync|move|purge) ' "$t/rclone.argv")"
sleep 1
check "segunda rodada: sai 0" 0 "$(FAKE_ROWS=$rows BACKUP_RCLONE_REMOTE=limiar-crypt:dumps export_run)"
check "segunda rodada: arquivo com nome novo" 2 "$("$real_rclone" lsf limiar-crypt:dumps/exclusoes | wc -l)"

reset
check "ninguém excluiu: sai 0" 0 "$(BACKUP_RCLONE_REMOTE=limiar-crypt:dumps export_run)"
check "ninguém excluiu: a lista vazia também vai" 1 "$(grep -c 'linhas=0$' "$t"/local/exclusoes/exclusoes-*.csv)"

for bad in "aberto:dumps" "base:$t/dest" "$t/dest" "nao-existe:x" "limiar-crypt,no_data_encryption=true:dumps"; do
  reset
  check "destino sem cifra ($bad): recusa" 1 "$(FAKE_ROWS=$rows BACKUP_RCLONE_REMOTE=$bad export_run)"
  check "destino sem cifra ($bad): nem lê o banco" 0 "$(cat "$t/argv" 2>/dev/null | wc -l)"
  check "destino sem cifra ($bad): ping de falha" "http://ping.invalid/ok/fail" "$(cat "$t/pings")"
done
reset; check "sem destino: falha" 1 "$(FAKE_ROWS=$rows export_run)"
reset; check "banco fora: falha" 1 "$([[ $(FAKE_DB_DOWN=1 BACKUP_RCLONE_REMOTE=limiar-crypt:dumps export_run) != 0 ]] && echo 1 || echo 0)"
check "banco fora: nada enviado" 0 "$(find "$t/dest" -type f 2>/dev/null | wc -l)"
check "banco fora: ping de falha" "http://ping.invalid/ok/fail" "$(cat "$t/pings")"
reset; check "cópia corrompida: falha" 1 "$(FAKE_CORROMPE=1 FAKE_ROWS=$rows BACKUP_RCLONE_REMOTE=limiar-crypt:dumps export_run)"
reset; check "linha estranha do banco: falha" 1 "$(FAKE_ROWS="$a,ontem" BACKUP_RCLONE_REMOTE=limiar-crypt:dumps export_run)"

# Comandos do PO sobre compras (P-622): arquivo próprio, no mesmo destino cifrado.
compras="2026-12-20T10:00:00Z,reembolso-iniciar,google,GPA.1234-5678,7,-\n2026-12-21T10:00:00Z,revisar,-,-,-,$b\n2026-12-22T10:00:00Z,venda-desligar,-,-,-,-"
reset
check "compras: sai 0" 0 "$(FAKE_COMPRAS=$compras BACKUP_RCLONE_REMOTE=limiar-crypt:dumps export_run)"
file=$(find "$t/local/compras" -name 'compras-*.csv')
check "compras: cabeçalho com a contagem" 1 "$(grep -cE '^# limiar-compras v1 gerada=[0-9TZ:-]+ linhas=3$' "$file")"
check "compras: a cópia remota decifra igual" 0 "$("$real_rclone" cat "limiar-crypt:dumps/compras/$(basename "$file")" | cmp -s - "$file"; echo $?)"
check "compras: o número não aparece no destino" 0 "$(grep -rla "GPA.1234" "$t/dest" | wc -l)"
reset; check "compras: linha estranha falha" 1 "$(FAKE_COMPRAS="2026-12-20T10:00:00Z,revisar,-,-,-,motivo livre" BACKUP_RCLONE_REMOTE=limiar-crypt:dumps export_run)"

# ------------------------------------------------------------------ casca da reaplicação
reapply() { "$t/infra/backup/reapply-deletions.sh" "$@" >"$t/out" 2>&1; echo $?; }
good="$t/boa.csv"; { echo "# limiar-exclusoes v1 gerada=2026-12-03T10:00:00Z linhas=2"; printf '%b\n' "$rows"; } > "$good"
reset
check "conferência: sai 0" 0 "$(reapply "$good")"
check "conferência: termina em ROLLBACK, sem COMMIT" "ROLLBACK;" "$(grep -E '^(COMMIT|ROLLBACK);$' "$t/sql")"
check "conferência: a lista vai inteira" 2 "$(grep -cE '^[0-9a-f-]{36},' "$t/sql")"
check "conferência: papel limiar_owner" 1 "$(grep -c -- '-U limiar_owner' "$t/argv")"
reset; check "confirmar: sai 0" 0 "$(reapply "$good" --confirmar)"
check "confirmar: termina em COMMIT" "COMMIT;" "$(grep -E '^(COMMIT|ROLLBACK);$' "$t/sql")"
refused_list() { # nome arquivo [variável de ambiente]
  reset; check "$1: recusa" 2 "$(reapply "$2" --confirmar)"; check "$1: nada chega ao banco" 0 "$(cat "$t/sql" 2>/dev/null | wc -l)"
}
FAKE_API_RUNNING=abc123 refused_list "api no ar" "$good"
sed '$d' "$good" > "$t/cortada.csv"; refused_list "lista cortada" "$t/cortada.csv"
{ echo "# limiar-exclusoes v1 gerada=2026-12-03T10:00:00Z linhas=1"; echo "$a,2026-12-01T10:00:00Z'; DROP TABLE users; --"; } > "$t/hostil.csv"
refused_list "linha hostil" "$t/hostil.csv"
printf '%b\n' "$rows" > "$t/sem-cabecalho.csv"; refused_list "sem cabeçalho" "$t/sem-cabecalho.csv"
printf 'RCLONE\0\0xx' > "$t/cifrada.csv"; refused_list "ainda cifrada" "$t/cifrada.csv"
refused_list "arquivo que não existe" "$t/nada.csv"
reset; check "opção desconhecida: recusa" 2 "$(reapply "$good" --confirma)"

if (( fails )); then echo "$fails falha(s) em test-deletions.sh"; exit 1; fi
echo "test-deletions.sh: todos os testes passaram."
