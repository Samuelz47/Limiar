#!/usr/bin/env bash
# Teste do integrity-watch.sh (M4-T27, M4-T29) sem Docker nem VPS: um `compose` falso devolve o log e os contadores que o
# teste escreve em arquivos, e um `curl` falso grava o que iria para o webhook (o texto, a URL lida do stdin pelo `-K -` e
# a linha de comando). Uso: ./test-integrity-watch.sh  (sai 0 se passar). Só bash e coreutils: roda no CI (P-194).
set -uo pipefail
here=$(cd "$(dirname "$0")" && pwd)
t=$(mktemp -d); trap 'rm -rf "$t"' EXIT
fails=0

cat > "$t/compose" <<'FAKE'
#!/usr/bin/env bash
case "$1" in
  logs) [[ -f $FAKE_LOGS_FAIL ]] && { echo "boom"; exit 1; }; cat "$FAKE_LOGS" ;;
  exec) [[ -f $FAKE_COUNTERS_FAIL ]] && { echo "wget: can't connect"; exit 1; }; cat "$FAKE_COUNTERS" ;;
esac
FAKE
cat > "$t/curl" <<'FAKE'
#!/usr/bin/env bash
echo "$*" >> "$FAKE_ARGV"
[[ " $* " == *" -K - "* ]] && sed -nE 's/^url = "(.*)"$/\1/p' >> "$FAKE_URLS"
if [[ " $* " == *" --data-binary "* ]]; then
  while [[ $# -gt 0 ]]; do [[ $1 == --data-binary ]] && { printf '%s\n' "$2" >> "$FAKE_SENT"; }; shift; done
  [[ -f $FAKE_CURL_FAIL ]] && exit 22
else echo "$*" >> "$FAKE_PINGS"; fi
exit 0
FAKE
chmod +x "$t/compose" "$t/curl"

export COMPOSE_CMD="$t/compose" CURL_CMD="$t/curl" FAKE_LOGS="$t/logs" FAKE_COUNTERS="$t/counters" FAKE_SENT="$t/sent" \
  FAKE_ARGV="$t/argv" FAKE_URLS="$t/urls" \
  FAKE_PINGS="$t/pings" FAKE_LOGS_FAIL="$t/logs.fail" FAKE_COUNTERS_FAIL="$t/counters.fail" FAKE_CURL_FAIL="$t/curl.fail" \
  ALERT_STATE_DIR="$t/state" ALERT_LOG="$t/alerts" ALERT_WEBHOOK_URL="http://hook.invalid/x" ALERT_NAME=teste \
  ALERT_HEARTBEAT_URL="http://ping.invalid/ok"

zeros='{"conservationViolationsActiveTables":0,"ledgerViolations":0,"cashOutRefusals":0,"suspendedTables":0,"cashOutReplays":0,"uncertainRebuys":3,"uncertainBuyIns":2,"quarantinedSeats":1,"retainedSeats":1,"draining":false,"conservationViolations":0,"bootedAtMs":1000}'
reset() { rm -rf "$t/state" "$t/sent" "$t/pings" "$t/alerts" "$t/argv" "$t/urls" "$t"/*.fail; : > "$t/logs"; echo "$zeros" > "$t/counters"; }
# set k v [k v…]: troca contadores no JSON de base (zeros).
counters() { local j=$zeros; while [[ $# -gt 1 ]]; do j=$(sed -E "s/\"$1\":[0-9]+/\"$1\":$2/" <<<"$j"); shift 2; done; echo "$j" > "$t/counters"; }
run() { "$here/integrity-watch.sh" >"$t/out" 2>&1; echo $?; }
check() { # nome esperado obtido
  if [[ $2 == "$3" ]]; then echo "ok   $1"; else echo "FAIL $1: esperado '$2', obtido '$3'"; fails=$((fails + 1)); fi
}

# T1: log limpo e contadores em 0 (incertos/quarentena > 0 são observação): não alerta, pinga o heartbeat.
reset; check "T1 limpo sai 0" 0 "$(run)"; check "T1 sem webhook" 0 "$(grep -c . "$t/sent" 2>/dev/null || echo 0)"
check "T1 heartbeat" 1 "$(grep -c . "$t/pings")"

# T2: 4403 (Warning) não paga ninguém.
reset; echo 'warn: Limiar.Server.Tables.IntegrityLog[4403]
      ALERTA INV-02 mesa t1 assento 2: devolução pelo escrow' > "$t/logs"; check "T2 4403 não alerta" 0 "$(run)"

# T3: 4401 + 4402 no formato do console simples; 4404 no JSON.
reset; printf '%s\n' 'crit: Limiar.Tables[4401]' '      ALERTA INV-02 [INV-02] mesa t1: 10 fichas' 'crit: Limiar.Tables[4402]' \
  '{"EventId":4404,"LogLevel":"Critical","Message":"ALERTA INV-02 mesa t1"}' > "$t/logs"
check "T3 alerta sai 1" 1 "$(run)"
check "T3 resumo" 1 "$(grep -c '4401×1 4402×1 4404×1' "$t/sent")"
check "T3 webhook sem mesa nem chave" 0 "$(grep -cE 't1|cashout' "$t/sent")"
check "T3 log local" 1 "$(grep -c 'ALERTA INV-02 \[teste\]' "$t/alerts")"
check "T3 sem heartbeat no alerta" 0 "$(grep -c . "$t/pings" 2>/dev/null || echo 0)"

# T4: contador sobe sem log (rotação perdeu o log) → alerta uma vez; na rodada seguinte, sem novidade, silêncio.
reset; echo "${zeros/\"suspendedTables\":0/\"suspendedTables\":1}" > "$t/counters"
check "T4 contador sobe: alerta" 1 "$(run)"; check "T4 cita o contador" 1 "$(grep -c 'suspendedTables=1' "$t/sent")"
check "T4 mesmo valor: silêncio" 0 "$(run)"
echo "${zeros/\"suspendedTables\":0/\"suspendedTables\":2}" > "$t/counters"; check "T4 sobe de novo: alerta" 1 "$(run)"
echo "$zeros" > "$t/counters"; check "T4 reinício (volta a 0): silêncio" 0 "$(run)"
echo "${zeros/\"cashOutRefusals\":0/\"cashOutRefusals\":1}" > "$t/counters"; check "T4 depois do reinício, sobe: alerta" 1 "$(run)"

# T5: webhook recusa → o alerta continua no log local e o script avisa.
reset; echo 'crit: Limiar.Tables[4401]' > "$t/logs"; touch "$t/curl.fail"
check "T5 sai 1" 1 "$(run)"; check "T5 grava o log local" 1 "$(grep -c 'ALERTA INV-02' "$t/alerts")"
check "T5 avisa do webhook" 1 "$(grep -c 'webhook recusou' "$t/out")"

# T6: sem ALERT_WEBHOOK_URL: log local e aviso do P-190.
reset; echo 'crit: Limiar.Tables[4402]' > "$t/logs"
check "T6 sem webhook sai 1" 1 "$(ALERT_WEBHOOK_URL= run)"; check "T6 avisa P-190" 1 "$(grep -c 'P-190' "$t/out")"

# T7: falhas da própria rodada (log ou contador ilegível) saem 2 e NÃO avançam o estado.
reset; touch "$t/logs.fail"; check "T7 log falha sai 2" 2 "$(run)"; check "T7 estado intacto" 0 "$([[ -e $t/state/last_run ]] && echo 1 || echo 0)"
reset; touch "$t/counters.fail"; check "T7 contador falha sai 2" 2 "$(run)"
reset; echo '{}' > "$t/counters"; check "T7 resposta sem contadores sai 2" 2 "$(run)"

# T8 (SEC-R127-02): as URLs do webhook e do heartbeat vão pelo stdin (`-K -`), nunca na linha de comando.
reset; echo 'crit: Limiar.Tables[4401]' > "$t/logs"; run >/dev/null
check "T8 webhook pelo stdin" 1 "$(grep -cx 'http://hook.invalid/x' "$t/urls")"
check "T8 webhook fora do argv" 0 "$(grep -c 'hook.invalid' "$t/argv")"
reset; run >/dev/null
check "T8 heartbeat pelo stdin" 1 "$(grep -cx 'http://ping.invalid/ok' "$t/urls")"
check "T8 heartbeat fora do argv" 0 "$(grep -c 'ping.invalid' "$t/argv")"

# T9 (SEC-R127-01): contador a contador, com a hora do boot.
reset; counters conservationViolationsActiveTables 1 conservationViolations 1 suspendedTables 1
check "T9 gatilho 1: alerta" 1 "$(run)"; check "T9 cita o acumulado" 1 "$(grep -c 'conservationViolations=1' "$t/sent")"
counters conservationViolationsActiveTables 0 conservationViolations 1 suspendedTables 1
check "T9 a mesa do gatilho 1 fecha: silêncio" 0 "$(run)"
counters conservationViolationsActiveTables 0 conservationViolations 1 suspendedTables 1 cashOutReplays 1
check "T9 um sobe, nada cai: alerta" 1 "$(run)"; check "T9 cita o que subiu" 1 "$(grep -c 'cashOutReplays=1 (+1)' "$t/sent")"
counters conservationViolations 1 suspendedTables 2 ledgerViolations 1 cashOutReplays 0
check "T9 um sobe e outro cai (sem boot novo): alerta" 1 "$(run)"
counters conservationViolations 1 suspendedTables 2 ledgerViolations 1 bootedAtMs 2000
check "T9 reinício com os mesmos números (boot novo): alerta" 1 "$(run)"; check "T9 log do reinício" 1 "$(grep -c 'api reiniciou' "$t/out")"
check "T9 mesmo boot, mesmos números: silêncio" 0 "$(run)"

# T10 (SEC-R127-03): quarentena/retido > 0 por 5 rodadas seguidas → aviso no log do cron, sem webhook.
reset; for i in 1 2 3 4; do run >/dev/null; done
check "T10 4 rodadas: sem aviso" 0 "$(grep -c 'AVISO: quarantinedSeats' "$t/out")"
check "T10 5ª rodada sai 0" 0 "$(run)"; check "T10 5ª rodada avisa" 1 "$(grep -c 'AVISO: quarantinedSeats=1 retainedSeats=1 há 5 rodadas' "$t/out")"
check "T10 aviso sem webhook" 0 "$(grep -c . "$t/sent" 2>/dev/null || echo 0)"
counters quarantinedSeats 0 retainedSeats 0; run >/dev/null; check "T10 zera a sequência" 0 "$(<"$t/state/observe")"

# T11: estado antigo (soma dos contadores) não vira alerta falso na 1ª rodada depois da atualização.
reset; mkdir -p "$t/state"; echo 1 > "$t/state/counters"; counters suspendedTables 1
check "T11 estado antigo: silêncio" 0 "$(run)"; check "T11 convertido" 1 "$(grep -c '^suspendedTables=1$' "$t/state/counters")"

[[ $fails -eq 0 ]] && echo "integrity-watch: todos os testes passaram" || { echo "integrity-watch: $fails falha(s)"; exit 1; }
