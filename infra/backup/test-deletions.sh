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
cp "$here/export-deletions.sh" "$here/restore-hold.sh" "$here"/reapply-deletions.* "$here"/release-restore-hold.* "$t/infra/backup/"
cp "$here/../conferir-ambiente.sh" "$here/../docker-compose.yml" "$t/infra/"
cat > "$t/compose" <<'FAKE'
#!/usr/bin/env bash
echo "$*" >> "$FAKE_ARGV"
case " $* " in
  *" ps "*"--status ${FAKE_API_STATE:-nenhum}"*) echo abc123 ;;
  *" ps "*) ;;
  *server_heartbeat*) [[ -z ${FAKE_DB_DOWN:-} ]] || exit 2; echo "${FAKE_STATE:-old 0 0}" ;;
  *to_regprocedure*) [[ -z ${FAKE_DB_DOWN:-} ]] || exit 2; echo "${FAKE_HAS_HOLD:-t}" ;;
  *limiar_restore_hold*) [[ -z ${FAKE_DB_DOWN:-} ]] || exit 2; echo "${FAKE_HOLD-aberta}" ;;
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
check "envia: só apaga cópia vencida, e uma vez por dia (05h UTC)" "$([[ $(date -u +%H) == 05 ]] && echo 2 || echo 0)" \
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

# Trava de restauração (P-572): um banco que voltou no tempo não manda lista velha com a data de hoje.
for hold in old future missing ""; do
  reset
  check "trava fechada (${hold:-sem resposta}): falha" 1 "$(FAKE_HOLD=$hold FAKE_ROWS=$rows BACKUP_RCLONE_REMOTE=limiar-crypt:dumps export_run)"
  check "trava fechada (${hold:-sem resposta}): nada enviado" 0 "$(find "$t/dest" -type f 2>/dev/null | wc -l)"
  check "trava fechada (${hold:-sem resposta}): ping de falha" "http://ping.invalid/ok/fail" "$(cat "$t/pings")"
done

reset; check "banco sem a trava: falha" 1 "$(FAKE_HAS_HOLD=f FAKE_ROWS=$rows BACKUP_RCLONE_REMOTE=limiar-crypt:dumps export_run)"
check "banco sem a trava: diz para migrar" 1 "$(grep -c 'run --rm --build migrate' "$t/out")"
check "banco sem a trava: nada enviado" 0 "$(find "$t/dest" -type f 2>/dev/null | wc -l)"

# Banco sem nenhuma conta: não sai lista vazia com a data de hoje, e o monitor não dá alarme falso.
reset; check "sem contas: sai 0" 0 "$(FAKE_HOLD=vazio BACKUP_RCLONE_REMOTE=limiar-crypt:dumps export_run)"
check "sem contas: nada enviado" 0 "$(find "$t/dest" "$t/local" -name '*.csv*' -o -name '*.bin' 2>/dev/null | wc -l)"
check "sem contas: ping de sucesso" "http://ping.invalid/ok" "$(cat "$t/pings")"
reset; mkdir -p "$t/local/exclusoes"; echo x > "$t/local/exclusoes/exclusoes-20261201T000000Z.csv"
check "sem contas, mas já houve listas: falha" 1 "$(FAKE_HOLD=vazio BACKUP_RCLONE_REMOTE=limiar-crypt:dumps export_run)"
check "sem contas, mas já houve listas: ping de falha" "http://ping.invalid/ok/fail" "$(cat "$t/pings")"
check "sem contas, mas já houve listas: nada enviado" 0 "$(find "$t/dest" -type f 2>/dev/null | wc -l)"

# Comandos do PO sobre compras (P-622): arquivo próprio, no mesmo destino cifrado.
compras="2026-12-20T10:00:00Z,reembolso-iniciar,google,GPA.1234-5678,7,-\n2026-12-21T10:00:00Z,revisar,-,-,-,$b\n2026-12-22T10:00:00Z,venda-desligar,-,-,-,-\n2026-12-23T10:00:00Z,creditar,apple,2000000123,9,$b"
reset
check "compras: sai 0" 0 "$(FAKE_COMPRAS=$compras BACKUP_RCLONE_REMOTE=limiar-crypt:dumps export_run)"
file=$(find "$t/local/compras" -name 'compras-*.csv')
check "compras: cabeçalho com a contagem" 1 "$(grep -cE '^# limiar-compras v1 gerada=[0-9TZ:-]+ linhas=4$' "$file")"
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
FAKE_API_STATE=running refused_list "api no ar" "$good"
FAKE_API_STATE=restarting refused_list "api reiniciando" "$good"
sed '$d' "$good" > "$t/cortada.csv"; refused_list "lista cortada" "$t/cortada.csv"
{ echo "# limiar-exclusoes v1 gerada=2026-12-03T10:00:00Z linhas=1"; echo "$a,2026-12-01T10:00:00Z'; DROP TABLE users; --"; } > "$t/hostil.csv"
refused_list "linha hostil" "$t/hostil.csv"
# SEC-R572-08: numa lista grande o `| grep -q` com pipefail deixava passar. Aqui `sql` é o que chegaria ao psql, que executaria o `\!`.
big() { # onde fica a linha hostil: começo ou fim
  { echo "# limiar-exclusoes v1 gerada=2026-12-03T10:00:00Z linhas=40000"
    [[ $1 == fim ]] || echo "\\! touch $t/executou"
    yes "$a,2026-12-01T10:00:00Z" | head -n 40000 || true
    [[ $1 == comeco ]] || echo "\\! touch $t/executou"; } > "$t/grande.csv"
}
for where in comeco fim; do
  big $where; check "lista hostil de mais de 1 MB ($where): tamanho" 1 "$(( $(stat -c %s "$t/grande.csv") > 1048576 ))"
  refused_list "lista hostil de mais de 1 MB ($where)" "$t/grande.csv"
  reset; check "lista hostil de mais de 1 MB ($where), só conferência: recusa" 2 "$(reapply "$t/grande.csv")"
  check "lista hostil de mais de 1 MB ($where), só conferência: nada chega ao banco" 0 "$(cat "$t/sql" "$t/argv" 2>/dev/null | wc -l)"
done
grep -v '^\\!' "$t/grande.csv" > "$t/grande-boa.csv"
reset; check "lista boa de mais de 1 MB: passa" 0 "$(reapply "$t/grande-boa.csv")"
check "lista boa de mais de 1 MB: vai inteira" 40000 "$(grep -cE '^[0-9a-f-]{36},' "$t/sql")"
printf '%b\n' "$rows" > "$t/sem-cabecalho.csv"; refused_list "sem cabeçalho" "$t/sem-cabecalho.csv"
printf 'RCLONE\0\0xx' > "$t/cifrada.csv"; refused_list "ainda cifrada" "$t/cifrada.csv"
refused_list "arquivo que não existe" "$t/nada.csv"
reset; check "opção desconhecida: recusa" 2 "$(reapply "$good" --confirma)"

# ------------------------------------------------------------------ liberação da trava (P-572)
release() { "$t/infra/backup/release-restore-hold.sh" "$@" >"$t/out" 2>&1; echo $?; }
who=(--operador po --motivo "manutenção de 3 h")
list_at() { # hora da lista mais nova no destino
  mkdir -p "$t/lista"; rm -f "$t"/lista/*; echo x > "$t/lista/exclusoes-20261201T000000Z.csv"
  echo x > "$t/lista/exclusoes-$(date -u -d "@$1" +%Y%m%dT%H%M%SZ).csv"
  "$real_rclone" copy "$t/lista" limiar-crypt:dumps/exclusoes
}
refused() { check "$1: recusa" "$2" "$3"; check "$1: não libera" 0 "$(cat "$t/sql" 2>/dev/null | wc -l)"; }
says() { check "$1" 1 "$(grep -c -- "$2" "$t/out")"; }
beat=1798200000; export FAKE_STATE="old $beat 0" BACKUP_RCLONE_REMOTE=limiar-crypt:dumps
for off in 3600 0 -7200; do
  reset; list_at $((beat + off)); check "parada, lista $off s da batida: libera" 0 "$(release parada "${who[@]}")"
done
check "parada: como limiar_owner, com o registro" 1 "$(grep -c -- '-U limiar_owner .*kind=parada .*checked=true .*forced=false .*operator=po .*reason=manutenção de 3 h' "$t/argv")"
check "parada: termina em COMMIT" 1 "$(grep -c '^COMMIT;$' "$t/sql")"
reset; list_at $((beat + 7200)); refused "parada, com lista mais nova que o banco" 3 "$(release parada "${who[@]}")"
says "parada, com lista mais nova: manda reaplicar" "O que fazer: reaplique essa lista"
check "parada, --sem-conferir: libera" 0 "$(release parada "${who[@]}" --sem-conferir)"
says "parada, --sem-conferir: mostra a lista mais nova" "mais nova fora da VPS: exclusoes-$(date -u -d "@$((beat + 7200))" +%Y%m%dT%H%M%SZ).csv"
check "parada, --sem-conferir: fica registrado" 1 "$(grep -c 'checked=false .*forced=true' "$t/argv")"
# SEC-R572-02: exportação parada havia dias. A falta de lista nova não prova que o banco não voltou.
reset; list_at $((beat - 7 * 86400)); refused "parada, lista bem mais velha que a batida" 3 "$(release parada "${who[@]}")"
says "parada, lista bem mais velha: diz por quê" "já estava parada e não prova nada"
reset; list_at $((beat - 7201)); refused "parada, lista 1 s além do limite" 3 "$(release parada "${who[@]}")"
reset; mkdir -p "$t/dest"; refused "parada, sem lista nenhuma" 3 "$(release parada "${who[@]}")"
reset; refused "parada, destino ilegível" 3 "$(BACKUP_RCLONE_REMOTE=nao-existe:x release parada "${who[@]}")"
reset; refused "parada, sem destino" 3 "$(BACKUP_RCLONE_REMOTE="" release parada "${who[@]}")"
reset; refused "parada, banco sem a marca" 3 "$(FAKE_STATE="missing 0 0" release parada "${who[@]}" --sem-conferir)"
says "parada, banco sem a marca: manda tratar como restaurado" "O que fazer: trate como restaurado"
reset; refused "restaurado, sem reaplicar" 3 "$(release restaurado "${who[@]}")"
says "restaurado, sem reaplicar: diz o próximo passo" "O que fazer: reapply-deletions.sh"
# SEC-R572-09: nunca houve lista. A saída existe, mas só sem lista aqui e no destino.
none=(restaurado "${who[@]}" --sem-lista-mais-nova)
reset; check "sem lista nenhuma: libera" 0 "$(release "${none[@]}")"
check "sem lista nenhuma: registra" 1 "$(grep -c 'kind=restaurado .*checked=false .*forced=true' "$t/argv")"
says "sem lista nenhuma: avisa que a venda segue ligada" "a venda de fichas NÃO foi desligada"
reset; check "sem lista nenhuma, sem destino: libera" 0 "$(BACKUP_RCLONE_REMOTE="" release "${none[@]}")"
reset; list_at $((beat - 86400)); refused "sem reaplicar, com lista no destino" 3 "$(release "${none[@]}")"
says "sem reaplicar, com lista no destino: manda reaplicar" "O que fazer: reapply-deletions.sh"
reset; mkdir -p "$t/local/exclusoes"; echo x > "$t/local/exclusoes/exclusoes-20261201T000000Z.csv"
refused "sem reaplicar, com lista só na VPS" 3 "$(release "${none[@]}")"
reset; refused "sem reaplicar, destino ilegível" 3 "$(BACKUP_RCLONE_REMOTE=nao-existe:x release "${none[@]}")"
# P-692: com a senha errada, o crypt responde "a pasta não existe". Não conseguir ler nunca é "nunca houve lista".
dump_there() { mkdir -p "$t/lista"; rm -f "$t"/lista/*; echo x > "$t/lista/limiar-20261201T041700Z.dump"; "$real_rclone" copy "$t/lista" limiar-crypt:dumps; }
wrong=$("$real_rclone" obscure outra-senha)
{ cat "$t/rclone.conf"
  printf '\n[senha-errada]\ntype = crypt\nremote = base:%s\npassword = %s\n' "$t/dest" "$wrong"
  printf '\n[sal-errado]\ntype = crypt\nremote = base:%s\npassword = %s\npassword2 = %s\n' "$t/dest" "$pw" "$wrong"
  printf '\n[embaralhado]\ntype = crypt\nremote = base:%s\npassword = %s\nfilename_encryption = obfuscate\n' "$t/dest" "$wrong"
  printf '\n[pastas-abertas]\ntype = crypt\nremote = base:%s\npassword = %s\ndirectory_name_encryption = false\n' "$t/dest" "$wrong"
  printf '\n[bucket]\ntype = s3\nprovider = Other\naccess_key_id = id\nsecret_access_key = chave-do-provedor\nendpoint = http://127.0.0.1:9\n'
  printf '\n[fora-do-ar]\ntype = crypt\nremote = bucket:b/limiar\npassword = %s\n' "$pw"
  printf '\n[na-linha]\ntype = crypt\nremote = :local,description=chave-do-provedor:%s\npassword = %s\n' "$t/dest" "$wrong"
} > "$t/rclone-errado.conf"
unreadable() { # nome remoto motivo
  refused "$1, com --sem-lista-mais-nova" 3 "$(RCLONE_LOW_LEVEL_RETRIES=1 RCLONE_RETRIES=1 RCLONE_CONFIG=$t/rclone-errado.conf BACKUP_RCLONE_REMOTE=$2 release "${none[@]}")"
  says "$1: diz o motivo" "RECUSADO: .*$3"
  check "$1: nenhum segredo no log nem na linha de comando" 0 \
    "$(cat "$t/out" "$t/rclone.argv" "$t/argv" | grep -cF -e "$pw" -e "$wrong" -e senha-do-teste -e outra-senha -e chave-do-provedor)"
}
reset; list_at $((beat - 86400)); dump_there
unreadable "senha errada" senha-errada:dumps "o destino tem 3 arquivo(s), e só 0"
unreadable "sal errado" sal-errado:dumps "o destino tem 3 arquivo(s), e só 0"
unreadable "nomes embaralhados" embaralhado:dumps "o destino tem"
unreadable "remoto de baixo no lugar do crypt" "base:$t/dest" "não deu para confirmar que 'base' é um remoto crypt"
unreadable "crypt sobre remoto montado na linha" na-linha:dumps "não deu para conferir o que há por baixo"
unreadable "remoto fora do ar" fora-do-ar:dumps "não deu para ler as listas"
check "senha errada, sem a opção: recusa" 3 "$(RCLONE_CONFIG=$t/rclone-errado.conf BACKUP_RCLONE_REMOTE=senha-errada:dumps release restaurado "${who[@]}")"
says "senha errada, sem a opção: o motivo aparece" "nenhuma lida (o destino tem 3 arquivo(s), e só 0"
unreadable "pasta de nome aberto, arquivos que não abrem" pastas-abertas:dumps "o destino tem 3 arquivo(s), e só 0"
# Senha trocada sobre o mesmo destino: o dump novo abre, as listas antigas não.
"$real_rclone" --config "$t/rclone-errado.conf" copy "$t/lista" senha-errada:dumps
unreadable "senha trocada, listas antigas ilegíveis" senha-errada:dumps "o destino tem 4 arquivo(s), e só 1"
reset; dump_there; refused "pasta errada no destino" 3 "$(BACKUP_RCLONE_REMOTE=limiar-crypt:dump release "${none[@]}")"
says "pasta errada no destino: diz o motivo" "RECUSADO: .*nenhum backup do Limiar em limiar-crypt:dump"
check "só dumps, nenhuma lista, senha certa: libera" 0 "$(release "${none[@]}")"
reset; mkdir -p "$t/dest"; check "destino vazio de verdade: libera" 0 "$(release "${none[@]}")"

# SEC-R572-01: a lista reaplicada tem de ser a mais nova. As regras contra a batida ficam no SQL (DeletionListTests).
made=$((beat + 5 * 86400)); export FAKE_STATE="old $beat $made"
reset; list_at "$made"; check "restaurado, com a lista mais nova: libera" 0 "$(release restaurado "${who[@]}")"
check "restaurado: registra que conferiu" 1 "$(grep -c 'kind=restaurado .*checked=true .*forced=false' "$t/argv")"
check "restaurado: o aviso das suspensões vem antes de liberar" 1 "$(grep -nE 'ANTES de subir a api: refaça as suspensões|^LIBERADA' "$t/out" | head -1 | grep -c ANTES)"
reset; list_at $((made + 3600)); refused "restaurado, com uma lista mais nova fora da VPS" 3 "$(release restaurado "${who[@]}")"
check "restaurado, --sem-lista-mais-nova: libera" 0 "$(release restaurado "${who[@]}" --sem-lista-mais-nova)"
check "restaurado, --sem-lista-mais-nova: fica registrado" 1 "$(grep -c 'checked=false .*forced=true' "$t/argv")"
reset; check "restaurado, destino ilegível: libera (o desastre pode ser lá)" 0 "$(BACKUP_RCLONE_REMOTE=nao-existe:x release restaurado "${who[@]}")"
says "restaurado, destino ilegível: avisa" "Confira você mesmo"
check "restaurado, destino ilegível: registra que não conferiu" 1 "$(grep -c 'checked=false .*forced=false' "$t/argv")"
for st in running restarting; do
  for k in parada restaurado; do
    reset; list_at "$beat"; refused "$k com a api $st" 3 "$(FAKE_API_STATE=$st release "$k" "${who[@]}")"
    says "$k com a api $st: manda parar" "O que fazer: ./conferir-ambiente.sh docker compose stop api"
  done
done
reset; refused "restaurado com --sem-conferir" 2 "$(release restaurado "${who[@]}" --sem-conferir)"
reset; refused "parada com --sem-lista-mais-nova" 2 "$(release parada "${who[@]}" --sem-lista-mais-nova)"
reset; refused "sem operador" 2 "$(release restaurado --motivo "manutenção de 3 h")"
reset; refused "sem motivo" 2 "$(release restaurado --operador po)"
reset; refused "motivo sem valor" 2 "$(release restaurado --operador po --motivo)"
reset; refused "sem tipo" 2 "$(release)"
reset; refused "banco fora" 2 "$(FAKE_DB_DOWN=1 release restaurado "${who[@]}")"
reset; refused "trava aberta: nada a fazer, mesmo com a api no ar" 0 "$(FAKE_API_STATE=running FAKE_STATE="aberta $beat 0" release parada "${who[@]}")"

if (( fails )); then echo "$fails falha(s) em test-deletions.sh"; exit 1; fi
echo "test-deletions.sh: todos os testes passaram."
