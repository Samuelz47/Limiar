#!/usr/bin/env bash
# Aviso ao PO de denúncia do social sem decisão (S1-T10; docs/03 §3.10.10). Roda no HOST, pelo cron, uma vez por hora:
#   23 * * * *  /srv/limiar/infra/monitor/moderacao-aviso.sh >> /var/log/limiar-moderacao.log 2>&1
#
# Lê só contagens no banco (docker compose exec postgres, como limiar_owner: a api não tem esse acesso) e avisa pelo canal que já
# existe, o `integrity-watch.sh --avisar`. O texto leva só números: nunca nick, conta ou código de denúncia.
# Avisa quando chega denúncia nova, quando uma passa de 36 h (o prazo é de 48 h) e, enquanto houver alguma assim, uma vez por dia.
# Aviso não entregue: o estado não avança, e a hora seguinte tenta de novo. É à parte do integrity-watch.sh de propósito: denúncia
# não pode mudar o código de saída que o deploy lê.
# Estado: $ALERT_STATE_DIR/moderacao (padrão /var/lib/limiar-monitor), com três datas. Saída: 0 = nada a avisar ou aviso entregue; 2 = falhou.
set -uo pipefail
cd "$(dirname "$0")/.."
. ./conferir-ambiente.sh || exit 2
conferir_ambiente

compose=(${COMPOSE_CMD:-docker compose})
env_file=${INTEGRITY_ENV_FILE:-.env} # outro arquivo: só nos testes
state_dir=${ALERT_STATE_DIR:-$([[ -f $env_file ]] && grep -E '^ALERT_STATE_DIR=' "$env_file" | tail -1 | cut -d= -f2-)}
state=${state_dir:-/var/lib/limiar-monitor}/moderacao
log() { printf '%s moderacao-aviso: %s\n' "$(date -u +%FT%TZ)" "$*"; }
fail() { log "FALHOU: $*"; exit 2; }

# abertas|perto do prazo|vencidas|data da mais nova|data da mais nova perto do prazo (epoch em ms)
sql="SELECT count(*), count(*) FILTER (WHERE created_at < now() - interval '36 hours'), count(*) FILTER (WHERE created_at < now() - interval '48 hours'),
  coalesce(floor(extract(epoch FROM max(created_at)) * 1000), 0)::bigint,
  coalesce(floor(extract(epoch FROM max(created_at) FILTER (WHERE created_at < now() - interval '36 hours')) * 1000), 0)::bigint FROM social_reports_open"
row=$(timeout -k 2 20 "${compose[@]}" exec -T postgres psql -X -q -A -t -v ON_ERROR_STOP=1 -U limiar_owner -d limiar -c "$sql" </dev/null 2>/dev/null) ||
  fail "não leu as denúncias no banco"
[[ $row =~ ^([0-9]+)\|([0-9]+)\|([0-9]+)\|([0-9]+)\|([0-9]+)$ ]] || fail "resposta inesperada do banco"
open=${BASH_REMATCH[1]} near=${BASH_REMATCH[2]} late=${BASH_REMATCH[3]} newest=${BASH_REMATCH[4]} newest_near=${BASH_REMATCH[5]}

seen=0 seen_near=0 told=0
if [[ -s $state ]]; then
  read -r seen seen_near told < "$state"
  # Campo a campo: zero à esquerda seria octal, e um "08" quebraria a conta e calaria o aviso (SEC-S1-55).
  for v in "$seen" "$seen_near" "$told"; do
    [[ $v =~ ^(0|[1-9][0-9]{0,17})$ ]] || { seen=0; seen_near=0; told=0; break; }
  done
fi
now=$(date +%s)
(( open > 0 )) || exit 0
(( newest > seen || newest_near > seen_near || (near > 0 && now - told >= 86400) )) || exit 0

text="há $open denúncia(s) sem decisão; $near perto do prazo de 2 dias ou além dele, $late já vencida(s). Roteiro: docs/release/moderacao.md"
./monitor/integrity-watch.sh --avisar "$text" || fail "o aviso não saiu; tenta de novo na próxima hora"
mkdir -p "$(dirname "$state")" && printf '%s %s %s\n' "$(( newest > seen ? newest : seen ))" "$(( newest_near > seen_near ? newest_near : seen_near ))" "$now" > "$state.tmp" &&
  mv -f "$state.tmp" "$state" || fail "não gravou $state: o mesmo aviso pode se repetir"
