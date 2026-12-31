#!/usr/bin/env bash
# Teste do moderacao-aviso.sh (S1-T10, MOD-12) sem Docker nem VPS: banco e curl falsos. Uso: ./test-moderacao-aviso.sh (sai 0 se passar).
set -uo pipefail
here=$(cd "$(dirname "$0")" && pwd)
t=$(mktemp -d); trap 'rm -rf "$t"' EXIT
fails=0
cat > "$t/compose" <<'FAKE'
#!/usr/bin/env bash
echo "$*" >> "$FAKE_DIR/args"
[[ -f $FAKE_DIR/db.fail ]] && { echo "boom"; exit 1; }
cat "$FAKE_DIR/row"
FAKE
cat > "$t/curl" <<'FAKE'
#!/usr/bin/env bash
cat >/dev/null
[[ -f $FAKE_DIR/curl.fail ]] && { printf '{"ok":false}\n500'; exit 0; }
while [[ $# -gt 0 ]]; do [[ $1 == --data-urlencode ]] && printf '%s\n' "${2#text=}" >> "$FAKE_DIR/sent"; shift; done
printf '{"ok":true}\n200'
FAKE
chmod +x "$t/compose" "$t/curl"
printf 'TELEGRAM_BOT_TOKEN=123:falso\nTELEGRAM_CHAT_ID=-42\n' > "$t/env"
export FAKE_DIR="$t" COMPOSE_CMD="$t/compose" CURL_CMD="$t/curl" INTEGRITY_ENV_FILE="$t/env" TELEGRAM_API_URL=http://tg.invalid \
  ALERT_NAME=teste ALERT_STATE_DIR="$t/state"
run() { "$here/moderacao-aviso.sh" >"$t/out" 2>&1; echo $?; }
sent() { [[ -f $t/sent ]] && grep -c . "$t/sent" || echo 0; }
check() { if [[ $2 == "$3" ]]; then echo "ok   $1"; else echo "FAIL $1: esperado '$2', obtido '$3'"; sed 's/^/     /' "$t/out"; fails=$((fails + 1)); fi; }

echo '0|0|0|0|0' > "$t/row"
check "sem denúncia: calado" "0 0" "$(run) $(sent)"
echo '1|0|0|1000|0' > "$t/row"
touch "$t/curl.fail"; check "canal fora: sai 2 e não esquece" "2 0" "$(run) $(sent)"
rm "$t/curl.fail"; check "denúncia nova avisa quando o canal volta" "0 1" "$(run) $(sent)"
check "a mesma não se repete" "0 1" "$(run) $(sent)"
echo '2|0|0|2000|0' > "$t/row"; check "outra nova avisa" "0 2" "$(run) $(sent)"
echo '2|1|0|2000|1000' > "$t/row"; check "uma passou de 36 h: avisa" "0 3" "$(run) $(sent)"
check "não repete na hora seguinte" "0 3" "$(run) $(sent)"
echo '1|1|1|2000|2000' > "$t/row"; check "uma decidida e outra perto do prazo: avisa" "0 4" "$(run) $(sent)"
echo "2000 2000 $(( $(date +%s) - 86401 ))" > "$t/state/moderacao"; check "um dia depois, com prazo vencido, repete" "0 5" "$(run) $(sent)"
echo '1|0|0|2000|0' > "$t/row"; echo "2000 2000 0" > "$t/state/moderacao"; check "aberta e longe do prazo não repete" "0 5" "$(run) $(sent)"
echo "lixo" > "$t/state/moderacao"; check "estado ilegível: avisa de novo" "0 6" "$(run) $(sent)"
for v in "08 0 0" "0 09 0" "0 0 08" "2000 2000" "-1 0 0" "9999999999999999999 0 0"; do
  before=$(sent); echo "$v" > "$t/state/moderacao"; check "SEC-S1-55 estado '$v' vale zero: avisa" "0 $((before + 1))" "$(run) $(sent)"
done
total=$(sent)
touch "$t/db.fail"; check "banco fora: sai 2, sem aviso" "2 $total" "$(run) $(sent)"
rm "$t/db.fail"; echo 'ERRO Corvo_Azul' > "$t/row"; check "resposta estranha: sai 2, sem aviso nem cópia no log" "2 $total 0" "$(run) $(sent) $(grep -c Corvo "$t/out")"
check "o texto só tem contagem" "Limiar [teste]: há 1 denúncia(s) sem decisão; 1 perto do prazo de 2 dias ou além dele, 1 já vencida(s). Roteiro: docs/release/moderacao.md" "$(sed -n 4p "$t/sent")"
(( fails == 0 )) && echo "tudo certo" || { echo "$fails falha(s)"; exit 1; }
