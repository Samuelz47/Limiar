#!/usr/bin/env bash
# Alerta de produção da reação à INV-02 (M4-T27, P-150; 04 A7.3 e A7.4). Roda no HOST, pelo cron, a cada minuto:
#   * * * * *  /srv/limiar/infra/monitor/integrity-watch.sh >> /var/log/limiar-integrity.log 2>&1
#
# Sem Prometheus, Grafana nem agente novo (regra de ouro 11): só `docker compose`, `grep` e `curl`. Duas fontes:
#   1. LOG da api (`docker compose logs --since`): linhas com EventId 4401 (IntegrityViolation), 4402 (IntegrityTableSuspended)
#      e 4404 (IntegrityManualAdjust), todas `Critical`. O 4403 (devolução pelo escrow, `Warning`) NÃO paga ninguém.
#      Cobre o formato padrão do console (`crit: Categoria[4401]`) e o JSON (`"EventId":4401`).
#   2. CONTADORES (`GET /admin/integrity`, só da rede interna, chamado de dentro do container da api): os "sempre 0" de
#      04 A7.4 (ledgerViolations, cashOutRefusals, suspendedTables, cashOutReplays e conservationViolations, o acumulado
#      do gatilho 1 desde o boot, P-192) comparados UM A UM com a rodada anterior: qualquer um que SOBE alerta (M4-T29,
#      SEC-R127-01). Cobre log perdido (rotação do json-file) e o log desligado por engano. O
#      conservationViolationsActiveTables fica fora da conta (cai sozinho quando a mesa suspensa fecha). Reinício da api:
#      `bootedAtMs` mudou (ou, numa api sem ele, algum contador caiu) → a base volta a 0. Recompra e buy-in incertos são
#      observação (A7.4), não página; assentos em quarentena ou retidos (quarantinedSeats, retainedSeats) > 0 por 5
#      rodadas seguidas viram uma linha de AVISO no log do cron, sem webhook (SEC-R127-03).
#
# Notificação (o CANAL é decisão do PO, P-190): sempre grava em $ALERT_LOG e no syslog (`logger`, se existir); se
# ALERT_WEBHOOK_URL estiver no infra/.env, também faz um POST de texto puro nela (serve ntfy, Telegram sendMessage via
# proxy próprio, Slack/Discord via adaptador…). O texto que SAI da VPS tem só EventId, contagens e contadores: mesa, chave
# e valores ficam no log local (`docker compose logs api | grep 'ALERTA INV-02'`). As URLs (webhook e heartbeat) são
# segredo e vão ao curl pelo stdin (`-K -`), nunca na linha de comando (visível em `ps` no host compartilhado; SEC-R127-02).
#
# Configuração (env ou infra/.env, tudo opcional):
#   ALERT_WEBHOOK_URL   POST do texto do alerta (sem isto só log local + syslog: ninguém é acordado)
#   ALERT_NAME          rótulo no texto (padrão: LIMIAR_DOMAIN do .env, senão o hostname)
#   ALERT_LOG           padrão /var/log/limiar-integrity.alerts
#   ALERT_STATE_DIR     padrão /var/lib/limiar-monitor (última rodada, contadores um a um, boot da api, rodadas com
#                       assento em quarentena/retido)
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

# curl com a URL pelo stdin (arquivo de config do curl, `-K -`): fora do argv (SEC-R127-02). Uso: curl_url URL [opções…]
curl_url() {
  local url=$1; shift
  url=${url//\\/\\\\}; url=${url//\"/\\\"}
  "$curl_cmd" -K - "$@" <<<"url = \"$url\""
}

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
# Os "sempre 0" comparados um a um (SEC-R127-01). conservationViolations (P-192) é opcional: api anterior à M4-T29 não o tem.
watched=(ledgerViolations cashOutRefusals suspendedTables cashOutReplays conservationViolations)
declare -A cur=() prev=()
for c in "${watched[@]}"; do
  v=$(num "$c")
  if [[ -z $v ]]; then
    [[ $c == conservationViolations ]] && continue
    fail "contador $c ausente na resposta: ${body:0:200}"
  fi
  cur[$c]=$v
done
boot=$(num bootedAtMs)

# Estado da rodada anterior: uma linha `contador=valor` por contador. O formato antigo (um número só, a soma) vira base
# igual à leitura atual, sem alertar pelos contadores nesta rodada (o log continua valendo).
legacy=0
if [[ -s $state_dir/counters ]]; then
  if grep -qE '^[0-9]+$' "$state_dir/counters"; then
    legacy=1; log "estado antigo (soma dos contadores) convertido para um contador por linha"
  else
    while IFS='=' read -r k v; do [[ $k =~ ^[A-Za-z]+$ && $v =~ ^[0-9]+$ ]] && prev[$k]=$v; done < "$state_dir/counters"
  fi
fi
prev_boot=""; [[ -s $state_dir/boot ]] && prev_boot=$(<"$state_dir/boot")

# Reinício: a hora do boot mudou; sem ela (api antiga ou 1ª rodada com ela), algum contador que caiu (só sobem no processo).
restart=0
if [[ -n $boot && -n $prev_boot ]]; then
  [[ $boot != "$prev_boot" ]] && restart=1
else
  for c in "${!cur[@]}"; do (( cur[$c] < ${prev[$c]:-0} )) && restart=1; done
fi
if (( restart )); then
  log "a api reiniciou desde a última rodada${boot:+ (bootedAtMs $prev_boot → $boot)}: base dos contadores volta a 0"
  prev=()
fi

detail=""; counters_up=0
for c in "${watched[@]}"; do
  [[ -n ${cur[$c]:-} ]] || continue
  p=${prev[$c]:-0}; (( legacy )) && p=${cur[$c]}
  if (( cur[$c] > p )); then counters_up=1; detail+="$c=${cur[$c]} (+$(( cur[$c] - p ))) "; fi
done

# Observação (SEC-R127-03): assento em quarentena ou retido por 5 rodadas seguidas → aviso só no log do cron.
streak=0; [[ -s $state_dir/observe && $(<"$state_dir/observe") =~ ^[0-9]+$ ]] && streak=$(<"$state_dir/observe")
quarantined=$(num quarantinedSeats); retained=$(num retainedSeats)
if (( ${quarantined:-0} + ${retained:-0} > 0 )); then streak=$((streak + 1)); else streak=0; fi

# Só avança o estado depois de ler as duas fontes (se uma falhou, a janela e a base antigas valem na próxima rodada).
echo "$now" > "$state_dir/last_run"
for c in "${!cur[@]}"; do printf '%s=%s\n' "$c" "${cur[$c]}"; done > "$state_dir/counters"
if [[ -n $boot ]]; then echo "$boot" > "$state_dir/boot"; else rm -f "$state_dir/boot"; fi
echo "$streak" > "$state_dir/observe"
if (( streak == 5 || (streak > 5 && streak % 60 == 0) )); then
  log "AVISO: quarantinedSeats=${quarantined:-0} retainedSeats=${retained:-0} há $streak rodadas seguidas: carteira/escrow" \
      "instável (04 A7.4); confira o log da api (Matchmaker: quarentena, recompra incerta, regravação do escrow atrasado)"
fi

if [[ -z $summary && $counters_up -eq 0 ]]; then
  [[ -z $heartbeat ]] || curl_url "$heartbeat" -fsS -m 10 -o /dev/null || log "aviso: heartbeat falhou"
  exit 0
fi

msg="ALERTA INV-02 [$name] ${summary:+log: ${summary}}${detail:+contadores: ${detail}}(detalhe no log da api: docker compose logs api | grep 'ALERTA INV-02')"
log "$msg"
printf '%s %s\n' "$now" "$msg" >> "$alert_log" 2>/dev/null || log "aviso: não gravou $alert_log"
command -v logger >/dev/null && logger -t limiar-integrity -p user.crit -- "$msg" || true
if [[ -n $webhook ]]; then
  curl_url "$webhook" -fsS -m 15 -o /dev/null --data-binary "$msg" -H 'Content-Type: text/plain; charset=utf-8' -H 'Title: Limiar INV-02' \
    || log "ERRO: o webhook recusou o alerta (confira ALERT_WEBHOOK_URL); o alerta ficou só no log local"
else
  log "AVISO: ALERT_WEBHOOK_URL não definido, o alerta ficou só no log local (P-190: canal a escolher pelo PO)"
fi
exit 1
