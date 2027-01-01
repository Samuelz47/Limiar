#!/usr/bin/env bash
# Teste do integrity-watch.sh (M4-T27, M4-T29) sem Docker nem VPS: um `compose` falso devolve o log e os contadores que o
# teste escreve em arquivos, e um `curl` falso grava o que iria para o Telegram (o texto, a URL lida do stdin pelo `-K -` e
# a linha de comando). O T23 usa o `curl` de verdade contra um Telegram falso local (python3). Uso: ./test-integrity-watch.sh
# (sai 0 se passar). Roda no CI (P-194).
set -uo pipefail
here=$(cd "$(dirname "$0")" && pwd)
t=$(mktemp -d); trap 'rm -rf "$t"' EXIT
fails=0

cat > "$t/compose" <<'FAKE'
#!/usr/bin/env bash
case "$1" in
  logs) [[ -f $FAKE_LOGS_HANG ]] && exec sleep 60
        [[ -f $FAKE_LOGS_FAIL ]] && { echo "boom"; exit 1; }
        # Como o `--since` de verdade: linha que começa com a data e é anterior à janela não volta (sem data, volta sempre).
        awk -v s="$4" 's !~ /^[0-9]{4}-/ || $0 !~ /^[0-9]{4}-/ || $1 >= s' "$FAKE_LOGS" ;;
  exec) [[ -f $FAKE_COUNTERS_HANG ]] && exec sleep 60
        [[ -f $FAKE_COUNTERS_FAIL ]] && { echo "wget: can't connect"; exit 1; }; cat "$FAKE_COUNTERS" ;;
esac
FAKE
cat > "$t/curl" <<'FAKE'
#!/usr/bin/env bash
echo "$*" >> "$FAKE_ARGV"
[[ " $* " == *" -K - "* ]] && sed -nE 's/^url = "(.*)"$/\1/p' >> "$FAKE_URLS"
code=200; [[ -f $FAKE_CURL_CODE ]] && code=$(<"$FAKE_CURL_CODE")
if [[ " $* " == *" --data-urlencode "* ]]; then
  while [[ $# -gt 0 ]]; do [[ $1 == --data-urlencode ]] && { printf '%s\n' "${2#text=}" >> "$FAKE_SENT"; }; shift; done
  [[ -f $FAKE_CURL_KILL ]] && { kill -9 "$PPID"; exit 1; }
  [[ -f $FAKE_CURL_FAIL ]] && { printf '{"ok":false}\n400'; exit 0; }
  printf '{"ok":true}\n%s' "$code" # como o `-w '\n%{http_code}'`
  exit 0
fi
echo "$*" >> "$FAKE_PINGS"
# `-w '%{http_code}'`: 200, ou o que o teste puser em $FAKE_CURL_CODE (um 3xx sai 0 no curl de verdade).
printf '%s' "$code"
exit 0
FAKE
chmod +x "$t/compose" "$t/curl"

token="123456789:AAfalso_token-de_teste_$RANDOM$RANDOM$RANDOM" # sorteado: não está em nenhuma linha de comando alheia
printf 'TELEGRAM_BOT_TOKEN=%s\nTELEGRAM_CHAT_ID=-4242\n' "$token" > "$t/env"
export COMPOSE_CMD="$t/compose" CURL_CMD="$t/curl" INTEGRITY_ENV_FILE="$t/env" TELEGRAM_API_URL="http://tg.invalid" \
  ALERT_NAME=teste ALERT_HEARTBEAT_URL="http://ping.invalid/ok"
# Arquivos de uma rodada (o que os falsos leem e escrevem, e o estado do monitor), todos dentro de $t.
point() {
  export FAKE_LOGS="$t/logs" FAKE_COUNTERS="$t/counters" FAKE_SENT="$t/sent" FAKE_ARGV="$t/argv" FAKE_URLS="$t/urls" \
    FAKE_PINGS="$t/pings" FAKE_LOGS_FAIL="$t/logs.fail" FAKE_COUNTERS_FAIL="$t/counters.fail" FAKE_CURL_FAIL="$t/curl.fail" \
    FAKE_CURL_KILL="$t/curl.kill" FAKE_CURL_CODE="$t/curl.code" FAKE_LOGS_HANG="$t/logs.hang" \
    FAKE_COUNTERS_HANG="$t/counters.hang" ALERT_STATE_DIR="$t/state" ALERT_LOG="$t/alerts"
}
point

zeros='{"conservationViolationsActiveTables":0,"ledgerViolations":0,"cashOutRefusals":0,"suspendedTables":0,"cashOutReplays":0,"uncertainRebuys":3,"uncertainBuyIns":2,"quarantinedSeats":1,"retainedSeats":1,"draining":false,"conservationViolations":0,"bootedAtMs":1000,"longHeldSeats":0}'
reset() { rm -rf "$t/state" "$t/sent" "$t/pings" "$t/alerts" "$t/argv" "$t/urls" "$t"/*.fail "$t"/*.kill "$t"/*.hang "$t/curl.code"; : > "$t/logs"; echo "$zeros" > "$t/counters"; }
# set k v [k v…]: troca contadores no JSON de base (zeros).
counters() { local j=$zeros; while [[ $# -gt 1 ]]; do j=$(sed -E "s/\"$1\":[0-9]+/\"$1\":$2/" <<<"$j"); shift 2; done; echo "$j" > "$t/counters"; }
run() { "$here/integrity-watch.sh" "$@" >"$t/out" 2>&1; echo $?; }
check() { # nome esperado obtido
  if [[ $2 == "$3" ]]; then echo "ok   $1"; else echo "FAIL $1: esperado '$2', obtido '$3'"; fails=$((fails + 1)); fi
}

# T1: log limpo e contadores em 0 (incertos/quarentena > 0 são observação): não alerta, pinga o heartbeat.
reset; check "T1 limpo sai 0" 0 "$(run)"; check "T1 sem Telegram" 0 "$(grep -c . "$t/sent" 2>/dev/null || echo 0)"
check "T1 heartbeat" 1 "$(grep -c . "$t/pings")"

# T2: 4403 (Warning) não paga ninguém.
reset; echo 'warn: Limiar.Server.Tables.IntegrityLog[4403]
      ALERTA INV-02 mesa t1 assento 2: devolução pelo escrow' > "$t/logs"; check "T2 4403 não alerta" 0 "$(run)"

# T3: 4401 + 4402 no formato do console simples; 4404 no JSON.
reset; printf '%s\n' 'crit: Limiar.Tables[4401]' '      ALERTA INV-02 [INV-02] mesa t1: 10 fichas' 'crit: Limiar.Tables[4402]' \
  '{"EventId":4404,"LogLevel":"Critical","Message":"ALERTA INV-02 mesa t1"}' > "$t/logs"
check "T3 alerta sai 1" 1 "$(run)"
check "T3 resumo" 1 "$(grep -c '4401×1 4402×1 4404×1' "$t/sent")"
check "T3 Telegram sem mesa nem chave" 0 "$(grep -cE 't1|cashout' "$t/sent")"
check "T3 log local" 1 "$(grep -c 'ALERTA INV-02 \[teste\]' "$t/alerts")"
check "T3 sem heartbeat no alerta" 0 "$(grep -c . "$t/pings" 2>/dev/null || echo 0)"

# T3c (M4-T39): alerta da compra de fichas; o Warning (4803) e o crédito comum (4801) não.
reset; printf '%s\n' 'crit: Limiar.Purchases[4802]' '      ALERTA COMPRA: a compra 7 foi paga' 'crit: Limiar.Purchases[4812]' 'warn: Limiar.Purchases[4803]' 'info: Limiar.Purchases[4801]' > "$t/logs"
check "T3c sai 1" 1 "$(run)"; check "T3c texto, sem o id da compra" 1 "$(grep -c '4802×1 4812×1 (48xx: compra de fichas' "$t/sent")"
check "T3c nada do 4803 nem do 4801" 0 "$(grep -cE '4803|4801|compra 7' "$t/sent")"
# T3d (S1-T7b, SEC-S1-178): alerta 4815 (resultado da banca privada) no console e no JSON, com pendente.
reset; printf '%s\n' 'crit: Limiar.Server.Security.Jobs.SecurityJobsService[4815]' \
  '      ALERTA BANCA PRIVADA: resultado em 2027-01-01 chegou a -5000 fichas' \
  '{"EventId":4815,"LogLevel":"Critical","Message":"ALERTA BANCA PRIVADA"}' > "$t/logs"
touch "$t/curl.fail"
check "T3d 4815 sai 1" 1 "$(run)"; check "T3d 4815 fica pendente" 1 "$(grep -c '^4815=2$' "$t/state/pending")"
rm "$t/curl.fail"; : > "$t/logs"; : > "$t/sent"
check "T3d 4815 pendente reenviado" 1 "$(run)"
check "T3d 4815 texto" 1 "$(grep -c '4815×2 (4815: resultado da banca privada' "$t/sent")"
check "T3d 4815 não confunde com compra" 0 "$(grep -c 'compra de fichas' "$t/sent")"
check "T3d 4815 sem valor de perda" 0 "$(grep -c -- '-5000' "$t/sent")"
# T3b (P-362): 4405 (mesa travada) página, sem mesa no texto, e o pendente o guarda; 4406 (destravou) não.
reset; printf '%s\n' 'crit: Limiar.Tables[4405]' '      ALERTA MESA TRAVADA mesa t1: aplicando' > "$t/logs"; touch "$t/curl.fail"
check "T3b mesa travada: sai 1" 1 "$(run)"; rm "$t/curl.fail"; : > "$t/logs"; : > "$t/sent"
check "T3b pendente reenviado" 1 "$(run)"; check "T3b texto" 1 "$(grep -c '4405×1 (4405: mesa travada' "$t/sent")"
check "T3b sem mesa" 0 "$(grep -c 't1' "$t/sent")"
reset; printf '%s\n' 'warn: Limiar.Tables[4406]' '{"EventId":4406}' > "$t/logs"; check "T3b 4406 não alerta" 0 "$(run)"

# T4: contador sobe sem log (rotação perdeu o log) → alerta uma vez; na rodada seguinte, sem novidade, silêncio.
reset; echo "${zeros/\"suspendedTables\":0/\"suspendedTables\":1}" > "$t/counters"
check "T4 contador sobe: alerta" 1 "$(run)"; check "T4 cita o contador" 1 "$(grep -c 'suspendedTables=1' "$t/sent")"
check "T4 mesmo valor: silêncio" 0 "$(run)"
echo "${zeros/\"suspendedTables\":0/\"suspendedTables\":2}" > "$t/counters"; check "T4 sobe de novo: alerta" 1 "$(run)"
echo "$zeros" > "$t/counters"; check "T4 reinício (volta a 0): silêncio" 0 "$(run)"
echo "${zeros/\"cashOutRefusals\":0/\"cashOutRefusals\":1}" > "$t/counters"; check "T4 depois do reinício, sobe: alerta" 1 "$(run)"

# T5: o Telegram recusa → o alerta continua no log local e o script avisa.
reset; echo 'crit: Limiar.Tables[4401]' > "$t/logs"; touch "$t/curl.fail"
check "T5 sai 1" 1 "$(run)"; check "T5 grava o log local" 1 "$(grep -c 'ALERTA INV-02' "$t/alerts")"
check "T5 avisa do Telegram" 1 "$(grep -c 'Telegram não aceitou o alerta' "$t/out")"

# T6: sem Telegram: log local e aviso do P-190.
reset; echo 'crit: Limiar.Tables[4402]' > "$t/logs"
check "T6 sem Telegram sai 1" 1 "$(INTEGRITY_ENV_FILE=/dev/null run)"; check "T6 avisa P-190" 1 "$(grep -c 'P-190' "$t/out")"

# T7: falhas da própria rodada (log ou contador ilegível) saem 2 e NÃO avançam o estado.
reset; touch "$t/logs.fail"; check "T7 log falha sai 2" 2 "$(run)"; check "T7 estado intacto" 0 "$([[ -e $t/state/last_run ]] && echo 1 || echo 0)"
reset; touch "$t/counters.fail"; check "T7 contador falha sai 2" 2 "$(run)"
reset; echo '{}' > "$t/counters"; check "T7 resposta sem contadores sai 2" 2 "$(run)"

# T8 (SEC-R127-02): as URLs do Telegram (com o token) e do heartbeat vão pelo stdin (`-K -`), nunca na linha de comando.
reset; echo 'crit: Limiar.Tables[4401]' > "$t/logs"; run >/dev/null
check "T8 Telegram pelo stdin" 1 "$(grep -cx "http://tg.invalid/bot$token/sendMessage" "$t/urls")"
check "T8 token fora do argv" 0 "$(grep -cF "$token" "$t/argv")"
check "T8 chat id fora do argv" 0 "$(grep -c -- '-4242' "$t/argv")"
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

# T10 (SEC-R127-03): quarentena/retido > 0 por 5 rodadas seguidas → aviso no log do cron, sem Telegram.
reset; for i in 1 2 3 4; do run >/dev/null; done
check "T10 4 rodadas: sem aviso" 0 "$(grep -c 'AVISO: quarantinedSeats' "$t/out")"
check "T10 5ª rodada sai 0" 0 "$(run)"; check "T10 5ª rodada avisa" 1 "$(grep -c 'AVISO: quarantinedSeats=1 retainedSeats=1 há 5 rodadas' "$t/out")"
check "T10 aviso sem Telegram" 0 "$(grep -c . "$t/sent" 2>/dev/null || echo 0)"
counters quarantinedSeats 0 retainedSeats 0; run >/dev/null; check "T10 zera a sequência" 0 "$(<"$t/state/observe")"

# T10b (SEC-M4L2-07): o mesmo assento parado por mais de 5 min (longHeldSeats sobe) alerta pelo Telegram, uma vez, e o
# pendente o guarda. Uma api sem o contador não quebra a rodada.
reset; run >/dev/null; counters longHeldSeats 1; touch "$t/curl.fail"
check "T10b assento parado: sai 1" 1 "$(run)"; check "T10b fica pendente" 1 "$(grep -c '^longHeldSeats=1:1$' "$t/state/pending")"
rm "$t/curl.fail"; : > "$t/sent"; check "T10b pendente reenviado" 1 "$(run)"
check "T10b texto" 1 "$(grep -c 'longHeldSeats=1 (+1) (longHeldSeats: assento há mais de 5 min' "$t/sent")"
check "T10b mesmo valor: silêncio" 0 "$(run)"
reset; sed -i.bak 's/,"longHeldSeats":0//' "$t/counters"; check "T10b api sem o contador: sai 0" 0 "$(run)"

# T11: estado antigo (soma dos contadores) não vira alerta falso na 1ª rodada depois da atualização.
reset; mkdir -p "$t/state"; echo 1 > "$t/state/counters"; counters suspendedTables 1
check "T11 estado antigo: silêncio" 0 "$(run)"; check "T11 convertido" 1 "$(grep -c '^suspendedTables=1$' "$t/state/counters")"

# Contagem de linhas que casam (0 se o arquivo não existe).
lines() { [[ -f $2 ]] && grep -cE -- "$1" "$2" || true; [[ -f $2 ]] || echo 0; }
last_sent() { tail -1 "$t/sent" 2>/dev/null; }
# Linha de log com a data de agora menos 10 s: a rodada que a lê a deixa para trás quando a janela avança.
stamped() { echo "$(date -u -d '10 seconds ago' +%FT%TZ) $*"; }

# Uma rodada limpa, com a janela recuada 1 min para a linha datada da próxima caber nela.
prime() { run >/dev/null; date -u -d '60 seconds ago' +%FT%TZ > "$t/state/last_run"; }

# T12 (SEC-R137-02): Telegram que falha e volta. Pendente reenviado até o canal aceitar; heartbeat só depois da entrega.
reset; prime; : > "$t/pings"; touch "$t/curl.fail"
stamped 'crit: Limiar.Tables[4402]' > "$t/logs"; counters suspendedTables 1
check "T12 canal fora: sai 1" 1 "$(run)"; check "T12 fica pendente" 1 "$(lines '^4402=1$' "$t/state/pending")"
check "T12 pendente sem URL" 0 "$(lines 'invalid' "$t/state/pending")"
check "T12 2ª rodada sem novidade sai 1" 1 "$(run)"; check "T12 sem heartbeat com pendente" 0 "$(lines . "$t/pings")"
check "T12 reenvio não repete o log local" 1 "$(lines 'ALERTA INV-02' "$t/alerts")"
rm "$t/curl.fail"; : > "$t/sent"
check "T12 canal volta: entrega, sai 1" 1 "$(run)"
check "T12 entrega o EventId e o contador" 1 "$(lines '4402×1 contadores: suspendedTables=1 \(\+1\) \(atrasado' "$t/sent")"
check "T12 saiu da fila" 0 "$([[ -e $t/state/pending ]] && echo 1 || echo 0)"
check "T12 rodada da entrega sem heartbeat" 0 "$(lines . "$t/pings")"
: > "$t/sent"; check "T12 depois da entrega: silêncio" 0 "$(run)"; check "T12 nada reenviado" 0 "$(lines . "$t/sent")"
check "T12 heartbeat volta" 1 "$(lines . "$t/pings")"

# T13: canal fora e violações novas: uma mensagem só quando volta, contagens somadas, arquivo sem crescer.
reset; prime; touch "$t/curl.fail"
stamped 'crit: Limiar.Tables[4401]' > "$t/logs"; counters suspendedTables 1; run >/dev/null
printf '%s\n' 'crit: Limiar.Tables[4401]' 'crit: Limiar.Tables[4404]' > "$t/logs"; counters suspendedTables 3 ledgerViolations 1
check "T13 falha seguida de violação nova: sai 1" 1 "$(run)"
for _ in 1 2 3 4 5; do run >/dev/null; done # linhas sem data: voltam a cada rodada, como uma violação que continua
check "T13 o pendente não cresce" 4 "$(lines . "$t/state/pending")"
: > "$t/logs"; rm "$t/curl.fail"; : > "$t/sent"; run >/dev/null
check "T13 uma mensagem só" 1 "$(lines . "$t/sent")"
check "T13 contagens somadas" 1 "$(lines '4401×7 4404×6 ' "$t/sent")"
check "T13 contadores somados" 1 "$(lines 'ledgerViolations=1 \(\+1\) suspendedTables=3 \(\+3\)' "$t/sent")"

# T14: a rodada morre no envio (queda no meio): o pendente já está gravado e a próxima o entrega.
reset; prime; stamped 'crit: Limiar.Tables[4402]' > "$t/logs"; touch "$t/curl.kill"
run >/dev/null 2>&1; rm "$t/curl.kill"; : > "$t/logs"; : > "$t/sent"
check "T14 pendente gravado antes do envio" 1 "$(lines '^4402=1$' "$t/state/pending")"
check "T14 a próxima entrega" 1 "$(run)"; check "T14 com o EventId" 1 "$(lines '4402×1' "$t/sent")"
# …e se o pendente não pode ser gravado, o estado não avança.
reset; prime; echo '2026-01-01T00:00:00Z' > "$t/state/last_run"; mkdir "$t/state/pending.tmp"; touch "$t/curl.fail"
echo 'crit: Limiar.Tables[4402]' > "$t/logs"; counters suspendedTables 1
check "T14 sem gravar: sai 1" 1 "$(run)"; check "T14 janela parada" '2026-01-01T00:00:00Z' "$(<"$t/state/last_run")"
check "T14 base parada" 1 "$(lines '^suspendedTables=0$' "$t/state/counters")"; rmdir "$t/state/pending.tmp"

# T15 (SEC-R137-03): api fora do ar com violação no log, por várias rodadas: avisa uma vez.
reset; prime; : > "$t/pings"; touch "$t/counters.fail"; stamped 'crit: Limiar.Tables[4401]' > "$t/logs"
check "T15 api fora com violação: sai 1" 1 "$(run)"
check "T15 diz que não leu os contadores" 1 "$(lines '4401×1 \(contadores não lidos' "$t/sent")"
check "T15 2ª rodada: falha da rodada" 2 "$(run)"; check "T15 3ª rodada: falha da rodada" 2 "$(run)"
check "T15 avisou uma vez" 1 "$(lines . "$t/sent")"; check "T15 sem heartbeat" 0 "$(lines . "$t/pings")"
check "T15 base dos contadores parada" 1 "$(lines '^suspendedTables=0$' "$t/state/counters")"
# A api volta (mesmo boot) com o contador que subiu: alerta pelos contadores.
rm "$t/counters.fail"; counters suspendedTables 1
check "T15 api volta com contador que subiu" 1 "$(run)"; check "T15 cita o contador" 1 "$(last_sent | grep -c 'suspendedTables=1 (+1)')"
# Canal e api fora ao mesmo tempo: pendente; a rodada sai 1 mesmo sem as fontes.
reset; prime; touch "$t/counters.fail" "$t/curl.fail"; stamped 'crit: Limiar.Tables[4401]' > "$t/logs"
check "T15 api e canal fora: sai 1" 1 "$(run)"; check "T15 pendente com a api fora: sai 1" 1 "$(run)"
touch "$t/logs.fail"; rm "$t/curl.fail"; : > "$t/sent"
check "T15 reenvia mesmo sem o log" 2 "$(run)"; check "T15 entregue" 1 "$(lines '4401×1' "$t/sent")"
check "T15 sem pendente, a falha volta a sair 2" 2 "$(run)"

# T16: sem Telegram nada fica pendente.
reset; prime; stamped 'crit: Limiar.Tables[4402]' > "$t/logs"
check "T16 sem Telegram: sai 1" 1 "$(INTEGRITY_ENV_FILE=/dev/null run)"; check "T16 nada pendente" 0 "$([[ -e $t/state/pending ]] && echo 1 || echo 0)"
check "T16 rodada seguinte em silêncio" 0 "$(INTEGRITY_ENV_FILE=/dev/null run)"
# Webhook retirado com um pendente (SEC-R151-04): registra uma vez, mantém, soma o que chega e entrega na volta.
reset; prime; touch "$t/curl.fail"; stamped 'crit: Limiar.Tables[4402]' > "$t/logs"; run >/dev/null; : > "$t/alerts"; : > "$t/logs"
check "T16 Telegram retirado: sai 1" 1 "$(INTEGRITY_ENV_FILE=/dev/null run)"; check "T16 registra o pendente" 1 "$(lines '4402×1' "$t/alerts")"
check "T16 pendente mantido" 1 "$(lines '^4402=1$' "$t/state/pending")"
check "T16 2ª rodada sem canal: sai 1" 1 "$(INTEGRITY_ENV_FILE=/dev/null run)"; check "T16 registrou uma vez só" 1 "$(lines . "$t/alerts")"
check "T16 aviso uma vez só" 0 "$(lines 'AVISO: Telegram não configurado' "$t/out")"
echo 'crit: Limiar.Tables[4401]' > "$t/logs"; INTEGRITY_ENV_FILE=/dev/null run >/dev/null; : > "$t/logs"
check "T16 sem canal, o novo soma" 1 "$(lines '^4401=1$' "$t/state/pending")"
rm "$t/curl.fail"; : > "$t/sent"; check "T16 canal volta: sai 1" 1 "$(run)"
check "T16 entrega os dois" 1 "$(lines '4401×1 4402×1' "$t/sent")"; check "T16 depois: silêncio" 0 "$(run)"

# T17: pendente corrompido ou hostil: nada é executado, o aviso sai e o que é legível é preservado.
reset; mkdir -p "$t/state"; printf '%s\n' "x[\$(touch $t/pwned)]=1" "4401=\$(touch $t/pwned)" "4402=08" \
  'suspendedTables=2:2' '`touch '"$t"'/pwned`' > "$t/state/pending"
check "T17 sai 1" 1 "$(run)"; check "T17 nada executado" 0 "$([[ -e $t/pwned ]] && echo 1 || echo 0)"
check "T17 preserva o legível e avisa" 1 "$(lines '4402×8 contadores: suspendedTables=2 \(\+2\) \(havia alerta pendente ilegível' "$t/sent")"
check "T17 nada do lixo sai da VPS" 0 "$(lines 'touch|pwned' "$t/sent")"
check "T17 depois: silêncio" 0 "$(run)"
reset; mkdir -p "$t/state"; : > "$t/state/pending"
check "T17 pendente vazio: avisa" 1 "$(run)"; check "T17 diz que é ilegível" 1 "$(lines 'pendente ilegível' "$t/sent")"

# T18: --wait (deploy) não dá "tudo certo" enquanto outra rodada segura a trava.
reset; mkdir -p "$t/state"
exec 8>"$t/state/.lock"; flock 8
check "T18 sem --wait sai 0" 0 "$(run)"
( sleep 1; flock -u 8 ) & check "T18 --wait espera a trava e roda" 0 "$(run --wait)"; wait
check "T18 --wait rodou" 1 "$([[ -s $t/state/last_run ]] && echo 1 || echo 0)"
exec 8>&-

# T20 (SEC-R151-02): só 2xx é entrega.
reset; prime; stamped 'crit: Limiar.Tables[4402]' > "$t/logs"; printf 302 > "$t/curl.code"
check "T20 302: sai 1" 1 "$(run)"; check "T20 302 fica pendente" 1 "$(lines '^4402=1$' "$t/state/pending")"
check "T20 diz o código" 1 "$(lines 'não aceitou o alerta \(HTTP 302' "$t/out")"
: > "$t/logs"; printf 204 > "$t/curl.code"; check "T20 204 entrega" 1 "$(run)"
check "T20 saiu da fila" 0 "$([[ -e $t/state/pending ]] && echo 1 || echo 0)"
reset; : > "$t/pings"; printf 301 > "$t/curl.code"; run >/dev/null
check "T20 heartbeat redirecionado avisa" 1 "$(lines 'heartbeat falhou \(HTTP 301' "$t/out")"

# T21 (SEC-R151-03): pendente que não se grava (disco cheio) não avança o estado; trava que não abre sai 2.
if [[ -e /dev/full ]]; then
  reset; prime; echo '2026-01-01T00:00:00Z' > "$t/state/last_run"; ln -s /dev/full "$t/state/pending.tmp"; touch "$t/curl.fail"
  echo 'crit: Limiar.Tables[4402]' > "$t/logs"
  check "T21 disco cheio: sai 1" 1 "$(run)"; check "T21 avisa que não gravou" 1 "$(lines 'não gravou' "$t/out")"
  check "T21 janela parada" '2026-01-01T00:00:00Z' "$(<"$t/state/last_run")"
  check "T21 sem pendente vazio" 0 "$([[ -e $t/state/pending ]] && echo 1 || echo 0)"
fi
reset; mkdir -p "$t/state/.lock"
check "T21 trava que não abre: sai 2" 2 "$(run)"; check "T21 diz que é a trava" 1 "$(lines 'não abriu a trava' "$t/out")"

# T22 (P-317, SEC-R160-01): log ilegível não esconde o que os contadores mostram.
reset; prime; : > "$t/pings"; window=$(<"$t/state/last_run")
stamped 'crit: Limiar.Tables[4402]' > "$t/logs"; counters suspendedTables 1; touch "$t/logs.fail"
check "T22 log falho e contador subiu: sai 2" 2 "$(run)"
check "T22 avisa pelo contador" 1 "$(lines 'contadores: suspendedTables=1 \(\+1\)' "$t/sent")"
check "T22 sem heartbeat" 0 "$(lines . "$t/pings")"; check "T22 janela do log parada" "$window" "$(<"$t/state/last_run")"
check "T22 log ainda falho, contador parado: sai 2" 2 "$(run)"; check "T22 não repete o aviso" 1 "$(lines . "$t/sent")"
check "T22 segue sem heartbeat" 0 "$(lines . "$t/pings")"
rm "$t/logs.fail"; check "T22 o log volta: avisa o que estava nele" 1 "$(run)"
check "T22 entrega o EventId" 1 "$(last_sent | grep -c '4402×1')"
check "T22 sem repetir o contador" 0 "$(last_sent | grep -c 'suspendedTables')"
# Contadores parados: nada a avisar, mas a rodada falhou.
reset; prime; : > "$t/pings"; touch "$t/logs.fail"
check "T22 log falho, contadores parados: sai 2" 2 "$(run)"; check "T22 sem alerta" 0 "$(lines . "$t/sent")"
check "T22 parados: sem heartbeat" 0 "$(lines . "$t/pings")"
# O 4404 não tem contador: espera o log.
reset; prime; stamped 'crit: Limiar.Tables[4404]' > "$t/logs"; touch "$t/logs.fail"; run >/dev/null; rm "$t/logs.fail"
check "T22 4404 sai quando o log volta" 1 "$(run)"; check "T22 cita o 4404" 1 "$(lines '4404×1' "$t/sent")"
# Log e api falhos juntos: sem falso alerta.
reset; prime; : > "$t/pings"; window=$(<"$t/state/last_run"); touch "$t/logs.fail" "$t/counters.fail"
check "T22 log e api falhos: sai 2" 2 "$(run)"; check "T22 juntos: sem alerta" 0 "$(lines . "$t/sent")"
check "T22 juntos: sem heartbeat" 0 "$(lines . "$t/pings")"; check "T22 juntos: janela parada" "$window" "$(<"$t/state/last_run")"
check "T22 juntos: base parada" 1 "$(lines '^suspendedTables=0$' "$t/state/counters")"
# Canal fora junto com o log: o alerta dos contadores fica pendente e é entregue.
reset; prime; counters suspendedTables 1; touch "$t/logs.fail" "$t/curl.fail"
check "T22 log e canal fora: sai 2" 2 "$(run)"; check "T22 fica pendente" 1 "$(lines '^suspendedTables=1:1$' "$t/state/pending")"
# P-338 (SEC-R165-01): rodada só de reenvio, sem o log, não pode sair 1.
check "T22 reenvio recusado sem o log: sai 2" 2 "$(run)"
rm "$t/curl.fail"; : > "$t/sent"; check "T22 canal volta: entrega" 2 "$(run)"
check "T22 entregue o contador" 1 "$(lines 'suspendedTables=1 \(\+1\)' "$t/sent")"
# T23 (M4-T36): curl DE VERDADE contra um Telegram falso local: formato do sendMessage, recusa, fila pendente e o token
# fora do argv (lido com o ps enquanto o curl roda), da saída e dos arquivos que o monitor grava.
cat > "$t/telegram.py" <<'FAKE'
import http.server, pathlib, subprocess, sys, urllib.parse
d = pathlib.Path(sys.argv[1])
class H(http.server.BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def answer(self):
        body = self.rfile.read(int(self.headers.get('Content-Length', 0))).decode()
        ps = subprocess.run(['ps', '-ww', '-A', '-o', 'args='], capture_output=True).stdout
        (d / 'tg.ps').write_bytes(ps)
        f = urllib.parse.parse_qs(body)
        with open(d / 'tg.req', 'a') as r:
            r.write(f"{self.command} {self.path} {self.headers.get('Content-Type')} chat={f.get('chat_id')} text={f.get('text')}\n")
        mode = (d / 'tg.mode').read_text().strip() if (d / 'tg.mode').exists() else '200'
        code = 200 if mode == 'notok' else int(mode)
        if self.path.endswith('/getUpdates'):
            out = '{"ok":true,"result":[{"message":{"chat":{"id":987654,"type":"private"}}}]}'
        else:
            # o servidor hostil devolve o token no erro: o monitor não pode repassar
            out = '{"ok":true,"result":{}}' if mode == '200' else '{"ok":false,"description":"%s"}' % self.path
        self.send_response(code)
        self.end_headers()
        self.wfile.write(out.encode())
    do_GET = do_POST = answer
s = http.server.ThreadingHTTPServer(('127.0.0.1', 0), H)
(d / 'tg.port').write_text(str(s.server_port))
s.serve_forever()
FAKE
python3 -I "$t/telegram.py" "$t" & server=$!
for _ in $(seq 50); do [[ -s $t/tg.port ]] && break; sleep 0.1; done
real() { env -u CURL_CMD -u ALERT_HEARTBEAT_URL NO_PROXY=127.0.0.1 no_proxy=127.0.0.1 \
  TELEGRAM_API_URL="http://127.0.0.1:$(<"$t/tg.port")" "$here/integrity-watch.sh" "$@" >>"$t/real.out" 2>&1; echo $?; }
reset; : > "$t/real.out"; prime; echo 'crit: Limiar.Tables[4402]' > "$t/logs"
check "T23 envio: sai 1" 1 "$(real)"
check "T23 sendMessage form-urlencoded" 1 "$(grep -cF "POST /bot$token/sendMessage application/x-www-form-urlencoded chat=['-4242']" "$t/tg.req")"
check "T23 texto inteiro" 1 "$(grep -cF 'ALERTA INV-02 [teste] log: 4402×1' "$t/tg.req")"
check "T23 entregue: nada pendente" 0 "$([[ -e $t/state/pending ]] && echo 1 || echo 0)"
check "T23 curl visto no /proc" 1 "$(( $(grep -c -- 'curl -q -K -' "$t/tg.ps") >= 1 ))"
check "T23 token fora do argv de qualquer processo" 0 "$(grep -cF "$token" "$t/tg.ps")"
for mode in 400 401 403 429 500 302 notok; do
  rm -rf "$t/state"; prime; echo "$mode" > "$t/tg.mode"
  check "T23 recusa $mode: sai 1" 1 "$(real)"; check "T23 recusa $mode: fica pendente" 1 "$(lines '^4402=1$' "$t/state/pending")"
done
: > "$t/logs"; rm "$t/tg.mode"; : > "$t/tg.req"
check "T23 canal volta: entrega o pendente" 1 "$(real)"; check "T23 pendente entregue" 1 "$(lines '4402×1 .*atrasado' "$t/tg.req")"
check "T23 saiu da fila" 0 "$([[ -e $t/state/pending ]] && echo 1 || echo 0)"
check "T23 --test entrega" 0 "$(real --test)"
echo 401 > "$t/tg.mode"; check "T23 --test recusado sai 2" 2 "$(real --test)"; rm "$t/tg.mode"
check "T23 --chat-id" 0 "$(real --chat-id)"; check "T23 mostra o id" 1 "$(lines '^TELEGRAM_CHAT_ID=987654$' "$t/real.out")"
bash -x "$here/integrity-watch.sh" --test >>"$t/real.out" 2>&1 # o `set +x` vale mesmo num diagnóstico
kill "$server"; wait "$server" 2>/dev/null
# Servidor fora do ar: o erro do curl (que citaria a URL) não aparece.
rm -rf "$t/state"; prime; echo 'crit: Limiar.Tables[4401]' > "$t/logs"
check "T23 sem servidor: sai 1" 1 "$(real)"; check "T23 sem servidor: pendente" 1 "$(lines '^4401=1$' "$t/state/pending")"
printf 'TELEGRAM_BOT_TOKEN=%s"; x\nTELEGRAM_CHAT_ID=1\n' "$token" > "$t/env.torto"
check "T23 token torto" 2 "$(INTEGRITY_ENV_FILE="$t/env.torto" real --test)"
check "T23 token fora da saída e dos arquivos" 0 "$(cat "$t/real.out" "$t/alerts" "$t/out" "$t"/state/* | grep -cF "${token#*:}")"
# Só um dos dois no .env é canal quebrado (pendente), não "sem canal". Aspas e CR do editor saem.
rm -rf "$t/state"; prime; echo "TELEGRAM_BOT_TOKEN=$token" > "$t/env.meio"; echo 'crit: Limiar.Tables[4401]' > "$t/logs"
check "T23 falta o chat id: sai 1" 1 "$(INTEGRITY_ENV_FILE="$t/env.meio" run)"
check "T23 falta o chat id: pendente" 1 "$(lines '^4401=1$' "$t/state/pending")"
printf 'TELEGRAM_BOT_TOKEN="%s"\r\nTELEGRAM_CHAT_ID=-4242\r\n' "$token" > "$t/env.crlf"
check "T23 aspas e CR: entrega" 0 "$(INTEGRITY_ENV_FILE="$t/env.crlf" run --test)"

# T19 (SEC-R151-01): leitura pendurada tem prazo; o que já foi lido no log sai na mesma rodada. Os três casos só esperam o
# prazo, então rodam em paralelo, cada um no seu diretório; o código de saída de cada um é o número de falhas dele.
t19_counters_hang() {
  reset; prime; stamped 'crit: Limiar.Tables[4402]' > "$t/logs"; touch "$t/counters.hang"; start=$SECONDS
  check "T19 contadores pendurados: sai 1" 1 "$(run)"; check "T19 em até 10 s (+ folga)" 1 "$(( SECONDS - start <= 15 ))"
  check "T19 alerta entregue" 1 "$(lines '4402×1 \(contadores não lidos' "$t/sent")"
}
t19_logs_hang() {
  reset; touch "$t/logs.hang"; start=$SECONDS
  check "T19 log pendurado: sai 2" 2 "$(run)"; check "T19 log em até 10 s (+ folga)" 1 "$(( SECONDS - start <= 15 ))"
  check "T19 diz que foi o prazo" 1 "$(lines 'logs: sem resposta no prazo' "$t/out")"
}
# Log pendurado (P-317): os contadores ainda são lidos.
t22_logs_hang() {
  reset; prime; counters suspendedTables 1; touch "$t/logs.hang"; start=$SECONDS
  check "T22 log pendurado e contador subiu: sai 2" 2 "$(run)"; check "T22 dentro do prazo" 1 "$(( SECONDS - start <= 15 ))"
  check "T22 avisa mesmo assim" 1 "$(lines 'suspendedTables=1 \(\+1\)' "$t/sent")"
}
# T24 (S1-T14, SEC-S1-46): falhas de push lidas do log. Aviso à parte: não muda o exit nem o alerta de fichas.
push_log() { printf 'api-1  | warn: Limiar.Server.Push.PushTransport[0]\napi-1  |       Push %s: falha %s, %s desde o início\n' "$@"; }
reset; prime; push_log Ios LoginRefused 3 > "$t/logs"
check "T24 push: sai 0" 0 "$(run)"
check "T24 aviso entregue" 1 "$(lines '^AVISO PUSH \[.*Ios/LoginRefused=3 ' "$t/sent")"
check "T24 não é alerta de fichas" 0 "$(lines 'INV-02' "$t/sent")"
check "T24 no alerts" 1 "$(lines 'AVISO PUSH' "$t/alerts")"
check "T24 mesma falha em menos de 1 h: não repete" "0 1" "$(run) $(lines 'AVISO PUSH' "$t/sent")"
push_log Android Unauthorized 1 > "$t/logs"; run >/dev/null
check "T24 outro provedor avisa" 1 "$(lines 'Android/Unauthorized=1 ' "$t/sent")"
sed -i.bak 's/=.*/=1/' "$t/state/push.sent"; push_log Ios LoginRefused 9 > "$t/logs"; run >/dev/null
check "T24 passada 1 h avisa de novo" 1 "$(lines 'Ios/LoginRefused=9 ' "$t/sent")"
# Códigos passageiros, rotina e texto que só cita a falha não avisam.
reset; prime
{ for c in Network Timeout RateLimited ProviderError Expired QueueFull Malformed InvalidToken; do push_log Ios "$c" 1; done
  echo 'api-1  |       nick "Push Ios: falha LoginRefused, 3 desde o início"'
  push_log Ios 'Segredo-abc' 1; } > "$t/logs"
check "T24 passageiros: sai 0" 0 "$(run)"; check "T24 passageiros: nada sai" 0 "$(lines '.' "$t/sent")"
# Log em JSON.
reset; prime; echo 'api-1  | {"EventId":0,"Message":"Push Android: falha Rejected, 2 desde o in\u00EDcio"}' > "$t/logs"; run >/dev/null
check "T24 JSON" 1 "$(lines 'Android/Rejected=2 ' "$t/sent")"
# Linha forjada (SEC-S1-60): a mensagem citada no meio de outra linha não avisa, no console e no JSON.
reset; prime
{ echo 'api-1  | info: y "Message":"Push Ios: falha LoginRefused, 99 desde o x"'
  echo 'api-1  | info: y "Message":"Push Ios: falha LoginRefused, 99 desde o início"'
  echo 'api-1  | info: y {"Message":"Push Ios: falha LoginRefused, 99 desde o início"}'
  echo 'api-1  |       Push Ios: falha LoginRefused, 99 desde o x'
  echo 'api-1  |       Push Ios: falha LoginRefused, 99 desde o início e mais'
  echo 'api-1  | {"Message":"nick \"Message\":\"Push Ios: falha LoginRefused, 99 desde o início\""}'
  echo 'api-1  | {"Message":"Push Ios: falha LoginRefused, 99 desde o x"}'; } > "$t/logs"
run >/dev/null; check "T24 linha forjada: nada sai" 0 "$(lines '.' "$t/sent")"
reset; prime; echo 'api-1  | {"EventId":0,"Message":"Push Ios: falha Rejected, 6 desde o início","State":{}}' > "$t/logs"; run >/dev/null
check "T24 JSON com í" 1 "$(lines 'Ios/Rejected=6 ' "$t/sent")"
# A mensagem de verdade (SEC-S1-61): o modelo sai do PushFailures.cs, só leitura. Mudou lá e não aqui: este teste falha.
src=$here/../../backend/src/Limiar.Server/Push/PushFailures.cs
model=$(sed -nE 's/.*LogWarning\("([^"]*\{Platform\}[^"]*)".*/\1/p' "$src")
check "T24 modelo da mensagem no PushFailures.cs" 1 "$(grep -c '{Code}.*{Total}' <<<"$model")"
codes=$(tr '\n' ' ' < "$src" | sed -nE 's/.*enum PushFailure[[:space:]]*\{([^}]*)\}.*/\1/p' | tr -d ' \r' | tr ',' '\n')
for c in Unauthorized LoginRefused Rejected Unexpected; do
  check "T24 $c existe no enum PushFailure" 1 "$(grep -cx "$c" <<<"$codes")"
  reset; prime; msg=${model//\{Platform\}/Android}; msg=${msg//\{Code\}/$c}; msg=${msg//\{Total\}/7}
  printf 'api-1  | warn: Limiar.Server.Push.PushTransport[0]\napi-1  |       %s\n' "$msg" > "$t/logs"; run >/dev/null
  check "T24 mensagem real com $c avisa" 1 "$(lines "Android/$c=7 " "$t/sent")"
done
# Arquivos de estado (SEC-S1-62). Escrita que falha (o .tmp é uma pasta) não trunca o que havia.
reset; prime; echo 'Ios.Unexpected=4' > "$t/state/push.pending"; mkdir "$t/state/push.pending.tmp"; touch "$t/curl.fail"
push_log Android Rejected 9 > "$t/logs"; run >/dev/null
check "T24 push.pending: gravação atômica" 'Ios.Unexpected=4' "$(cat "$t/state/push.pending")"
reset; prime; echo 'Android.Rejected=1' > "$t/state/push.sent"; mkdir "$t/state/push.sent.tmp"
push_log Ios Rejected 2 > "$t/logs"; run >/dev/null
check "T24 push.sent: gravação atômica" 'Android.Rejected=1' "$(cat "$t/state/push.sent")"
# Última linha sem \n.
reset; prime; printf 'Ios.Rejected=%s' "$(date -u +%s)" > "$t/state/push.sent"; push_log Ios Rejected 2 > "$t/logs"; run >/dev/null
check "T24 push.sent sem \\n no fim vale" 0 "$(lines 'AVISO PUSH' "$t/sent")"
reset; prime; printf 'Ios.Rejected=5' > "$t/state/push.pending"; run >/dev/null
check "T24 push.pending sem \\n no fim vale" 1 "$(lines 'Ios/Rejected=5 ' "$t/sent")"
# Data no futuro não cala.
reset; prime; echo "Ios.Rejected=$(( $(date -u +%s) + 86400 ))" > "$t/state/push.sent"; push_log Ios Rejected 8 > "$t/logs"; run >/dev/null
check "T24 data futura em push.sent não cala" 1 "$(lines 'Ios/Rejected=8 ' "$t/sent")"
# Telegram fora: fica pendente, sai 0 mesmo assim, e vai quando o canal volta.
reset; prime; touch "$t/curl.fail"; push_log Ios Unexpected 4 > "$t/logs"
check "T24 canal fora: sai 0" 0 "$(run)"; check "T24 canal fora: pendente" 1 "$(lines '^Ios\.Unexpected=4$' "$t/state/push.pending")"
check "T24 canal fora: sem pendente de fichas" 0 "$([[ -e $t/state/pending ]] && echo 1 || echo 0)"
rm -f "$t/curl.fail" "$t/sent"; : > "$t/logs"; run >/dev/null
check "T24 reenvia" 1 "$(lines 'Ios/Unexpected=4 ' "$t/sent")"
check "T24 pendente sai da fila" 0 "$([[ -e $t/state/push.pending ]] && echo 1 || echo 0)"
# Junto com violação: os dois saem, separados, e o exit é o da violação.
reset; prime; { stamped 'crit: Limiar.Tables[4401]'; push_log Ios Rejected 1; } > "$t/logs"
check "T24 com violação: sai 1" 1 "$(run)"
check "T24 com violação: alerta de fichas" 1 "$(lines '^ALERTA INV-02 .*4401×1' "$t/sent")"
check "T24 com violação: aviso de push à parte" 1 "$(lines '^AVISO PUSH ' "$t/sent")"
check "T24 alerta de fichas sem push" 0 "$(lines '^ALERTA INV-02 .*Push' "$t/sent")"

pids=()
for c in t19_counters_hang t19_logs_hang t22_logs_hang; do
  ( t="$t/$c"; mkdir "$t"; point; fails=0; "$c"; exit "$fails" ) > "$t/$c.out" 2>&1 & pids+=("$!:$c")
done
for p in "${pids[@]}"; do
  wait "${p%%:*}"; rc=$?; cat "$t/${p#*:}.out"; fails=$((fails + rc))
done

[[ $fails -eq 0 ]] && echo "integrity-watch: todos os testes passaram" || { echo "integrity-watch: $fails falha(s)"; exit 1; }
