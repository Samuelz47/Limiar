#!/usr/bin/env bash
# Alerta de produção da reação à INV-02 (M4-T27, P-150; 04 A7.3 e A7.4). Roda no HOST, pelo cron, a cada minuto:
#   * * * * *  /srv/limiar/infra/monitor/integrity-watch.sh >> /var/log/limiar-integrity.log 2>&1
#
# Sem Prometheus, Grafana nem agente novo (regra de ouro 11): só `docker compose`, `grep` e `curl`. Duas fontes:
#   1. LOG da api (`docker compose logs --since`): linhas com EventId 4401 (IntegrityViolation), 4402 (IntegrityTableSuspended)
#      e 4404 (IntegrityManualAdjust), todas `Critical`. O 4403 (devolução pelo escrow, `Warning`) NÃO paga ninguém.
#      Cobre o formato padrão do console (`crit: Categoria[4401]`) e o JSON (`"EventId":4401`).
#   2. CONTADORES (`GET /admin/integrity`, só da rede interna, chamado de dentro do container da api): os "sempre 0" de
#      04 A7.4 (ledgerViolations, cashOutRefusals, suspendedTables, cashOutReplays, conservationViolationsActiveTables)
#      que SOBEM desde a última rodada. Cobre log perdido (rotação do json-file) e o log desligado por engano. Recompra
#      e buy-in incertos são observação (A7.4), não página.
#
# Notificação (o CANAL é decisão do PO, P-190): sempre grava em $ALERT_LOG e no syslog (`logger`, se existir); se
# ALERT_WEBHOOK_URL estiver no infra/.env, também faz um POST de texto puro nela (serve ntfy, Telegram sendMessage via
# proxy próprio, Slack/Discord via adaptador…). O texto que SAI da VPS tem só EventId, contagens e contadores: mesa, chave
# e valores ficam no log local (`docker compose logs api | grep 'ALERTA INV-02'`).
#
# Configuração (env ou infra/.env, tudo opcional):
#   ALERT_WEBHOOK_URL   POST do texto do alerta (sem isto só log local + syslog: ninguém é acordado)
#   ALERT_NAME          rótulo no texto (padrão: LIMIAR_DOMAIN do .env, senão o hostname)
#   ALERT_LOG           padrão /var/log/limiar-integrity.alerts
#   ALERT_STATE_DIR     padrão /var/lib/limiar-monitor (última rodada e último total dos contadores)
#   ALERT_FIRST_WINDOW  janela da 1ª rodada, padrão 5m
#   ALERT_HEARTBEAT_URL GET no fim de cada rodada OK (healthchecks.io etc.): o silêncio do cron também vira alerta lá
# Saída: 0 = nada a alertar; 1 = alerta disparado; 2 = a própria rodada falhou (compose/log/contador ilegível).
set -uo pipefail
cd "$(dirname "$0")/.."

env_get() { [[ -f .env ]] && grep -E "^$1=" .env | tail -1 | cut -d= -f2- || true; }
cfg() { local v="${!1:-}"; [[ -n $v ]] || v=$(env_get "$1"); echo "${v:-${2:-}}"; }

compose=(${COMPOSE_CMD:-docker compose})
curl_cmd=${CURL_CMD:-curl}
webhook=$(cfg ALERT_WEBHOOK_URL)
name=$(cfg ALERT_NAME "$(cfg LIMIAR_DOMAIN "$(hostname)")")
alert_log=$(cfg ALERT_LOG /var/log/limiar-integrity.alerts)
state_dir=$(cfg ALERT_STATE_DIR /var/lib/limiar-monitor)
first=$(cfg ALERT_FIRST_WINDOW 5m)
heartbeat=$(cfg ALERT_HEARTBEAT_URL)

log() { printf '%s integrity-watch: %s\n' "$(date -u +%FT%TZ)" "$*"; }
fail() { log "FALHOU: $*"; exit 2; }

mkdir -p "$state_dir" || fail "sem $state_dir"
exec 9>"$state_dir/.lock"; flock -n 9 || { log "outra rodada em andamento"; exit 0; }

now=$(date -u +%Y-%m-%dT%H:%M:%SZ)
since=$first
[[ -s $state_dir/last_run ]] && since=$(<"$state_dir/last_run")

# --- 1. log -----------------------------------------------------------------------------------------------------------
logs=$("${compose[@]}" logs --no-color --since "$since" api 2>&1) || fail "docker compose logs: ${logs:0:200}"
pattern='\[(4401|4402|4404)\]|"EventId":[[:space:]]*\{?[^,}]*\b(4401|4402|4404)\b'
hits=$(grep -E "$pattern" <<<"$logs" || true)
summary=""
for id in 4401 4402 4404; do
  n=$(grep -cE "\[$id\]|\"EventId\":[[:space:]]*\{?[^,}]*\b$id\b" <<<"$hits" || true)
  [[ ${n:-0} -gt 0 ]] && summary+="$id×$n "
done

# --- 2. contadores ----------------------------------------------------------------------------------------------------
body=$("${compose[@]}" exec -T api wget -q -O - http://127.0.0.1:8080/admin/integrity 2>&1) || fail "GET /admin/integrity: ${body:0:200}"
num() { grep -oE "\"$1\":[0-9]+" <<<"$body" | head -1 | cut -d: -f2; }
total=0; detail=""
for c in ledgerViolations cashOutRefusals suspendedTables cashOutReplays conservationViolationsActiveTables; do
  v=$(num "$c"); [[ -n $v ]] || fail "contador $c ausente na resposta: ${body:0:200}"
  total=$((total + v)); [[ $v -gt 0 ]] && detail+="$c=$v "
done
prev=0; [[ -s $state_dir/counters ]] && prev=$(<"$state_dir/counters")
(( total < prev )) && prev=0     # o processo reiniciou: contadores voltam a 0
counters_up=$(( total > prev ))

# Só avança o estado depois de ler as duas fontes (se uma falhou, a janela e o total antigos valem na próxima rodada).
echo "$now" > "$state_dir/last_run"; echo "$total" > "$state_dir/counters"

if [[ -z $summary && $counters_up -eq 0 ]]; then
  [[ -z $heartbeat ]] || "$curl_cmd" -fsS -m 10 -o /dev/null "$heartbeat" || log "aviso: heartbeat falhou"
  exit 0
fi

msg="ALERTA INV-02 [$name] ${summary:+log: ${summary}}${detail:+contadores: ${detail}}(detalhe no log da api: docker compose logs api | grep 'ALERTA INV-02')"
log "$msg"
printf '%s %s\n' "$now" "$msg" >> "$alert_log" 2>/dev/null || log "aviso: não gravou $alert_log"
command -v logger >/dev/null && logger -t limiar-integrity -p user.crit -- "$msg" || true
if [[ -n $webhook ]]; then
  "$curl_cmd" -fsS -m 15 -o /dev/null --data-binary "$msg" -H 'Content-Type: text/plain; charset=utf-8' -H 'Title: Limiar INV-02' "$webhook" \
    || log "ERRO: o webhook recusou o alerta (confira ALERT_WEBHOOK_URL); o alerta ficou só no log local"
else
  log "AVISO: ALERT_WEBHOOK_URL não definido, o alerta ficou só no log local (P-190: canal a escolher pelo PO)"
fi
exit 1
