#!/usr/bin/env bash
# Alerta de produção da reação à INV-02 (M4-T27, P-150; 04 A7.3 e A7.4). Roda no HOST, pelo cron, a cada minuto:
#   * * * * *  /srv/limiar/infra/monitor/integrity-watch.sh >> /var/log/limiar-integrity.log 2>&1
#
# Sem Prometheus, Grafana nem agente novo (regra de ouro 11): só `docker compose`, `grep` e `curl`. Duas fontes:
#   1. LOG da api (`docker compose logs --since`): linhas com EventId 4401 (IntegrityViolation), 4402 (IntegrityTableSuspended)
#      e 4404 (IntegrityManualAdjust), todas `Critical`. O 4403 (devolução pelo escrow, `Warning`) NÃO paga ninguém.
#      O 4405 (TableStuck, `Critical`; P-362) também: mesa travada segurando o Matchmaker, sem violação da INV-02 nem ficha
#      em risco, e sem contador. O 4406 (destravou, `Warning`) não.
#      Os 48xx `Critical` são da compra de fichas (03 §3.9.12: paga e não creditada, dívida grande, reembolso parado, repasse
#      suspeito, loja sem varredura…): não são violação da INV-02.
#      Cobre o formato padrão do console (`crit: Categoria[4401]`) e o JSON (`"EventId":4401`).
#   2. CONTADORES (`GET /admin/integrity`, só por 127.0.0.1, de dentro do container da api): os "sempre 0" de
#      04 A7.4 (ledgerViolations, cashOutRefusals, suspendedTables, cashOutReplays e conservationViolations, o acumulado
#      do gatilho 1 desde o boot, P-192) comparados UM A UM com a rodada anterior: qualquer um que SOBE alerta (M4-T29,
#      SEC-R127-01). Cobre log perdido (rotação do json-file) e o log desligado por engano. O
#      conservationViolationsActiveTables fica fora da conta (cai sozinho quando a mesa suspensa fecha). Reinício da api:
#      `bootedAtMs` mudou (ou, numa api sem ele, algum contador caiu) → a base volta a 0. Recompra e buy-in incertos são
#      observação (A7.4), não página; assentos em quarentena ou retidos (quarantinedSeats, retainedSeats) > 0 por 5
#      rodadas seguidas viram uma linha de AVISO no log do cron, sem Telegram (SEC-R127-03). O MESMO assento parado por mais
#      de 5 min é outra coisa: longHeldSeats sobe e alerta como os de cima, pelo Telegram (SEC-M4L2-07, D-167).
#
# Push de convite (S1-T14, SEC-S1-46): a api só expõe as falhas no LOG, sem EventId e fora do /admin/integrity
# (`Push Ios: falha LoginRefused, 3 desde o início`, no máximo 1 linha por minuto por provedor e código). Da mesma leitura
# do log: Unauthorized, LoginRefused, Rejected e Unexpected (configuração ou defeito) viram um `AVISO PUSH` no mesmo canal,
# no máximo 1 por hora por provedor e código; os outros códigos ficam só no log da api. É aviso à parte, sem ficha em risco:
# não entra no alerta da INV-02, não muda o exit nem o heartbeat (o deploy lê o exit). O texto só leva provedor, código e
# total. Não entregue, fica em $ALERT_STATE_DIR/push.pending e vai de novo.
#
# API fora do ar (SEC-R137-03): violação achada no log é avisada mesmo sem /admin/integrity, dizendo que os contadores não
# foram lidos. A janela do log avança (a mesma linha não volta a cada minuto); a base dos contadores, não. Sem violação no
# log e sem contadores, a rodada sai 2 e a janela do log fica parada.
#
# Log ilegível (P-317, SEC-R160-01): os contadores são lidos e comparados assim mesmo, e o que subiu é avisado. A janela do
# log NÃO anda (o que ficou sem ler, inclusive o 4404, que não tem contador, é lido na rodada seguinte, e a mesma violação
# pode gerar um segundo aviso, pelo log) e a rodada sai 2, sem heartbeat, mesmo tendo avisado ou reenviado o pendente
# (P-338, SEC-R165-01: o deploy lê 1 como "pode trocar o container").
#
# Leituras com prazo (SEC-R151-01): `docker compose logs` e os contadores têm no máximo 10 s cada (`timeout`, e `wget -T` no
# container). Estourou, vale o mesmo caminho da api fora do ar: o que já foi lido é avisado.
#
# Canal fora do ar (SEC-R137-02): o alerta que o Telegram não aceitou fica em $ALERT_STATE_DIR/pending e vai de novo a cada
# rodada até o canal aceitar (só resposta 2xx com "ok":true é entrega; 3xx não é seguido nem conta; SEC-R151-02); enquanto houver pendente
# não há heartbeat e a rodada sai 1 (2 se o log não foi lido). O pendente é UM registro, que soma os alertas seguintes (contagem por EventId; valor e
# quanto subiu por contador): o canal que volta recebe uma mensagem só e o arquivo não cresce. É gravado e relido antes de o
# estado avançar (disco cheio: o estado não avança; SEC-R151-03). Entregue, vira pending.sent (só o último, para
# conferência). Sem Telegram configurado não se cria pendente, mas o que já existe é MANTIDO (e soma os alertas novos),
# registrado no log local uma vez, até o canal voltar (SEC-R151-04).
#
# Notificação (M4-T36, P-190: Telegram): sempre grava em $ALERT_LOG e no syslog (`logger`, se existir); com TELEGRAM_BOT_TOKEN
# e TELEGRAM_CHAT_ID no infra/.env, também manda pelo `sendMessage` do Bot API (form-urlencoded; só um dos dois definido
# conta como canal quebrado: o alerta fica pendente). O texto que SAI da VPS tem só EventId, contagens e contadores: mesa,
# chave e valores ficam no log local (`docker compose logs api | grep 'ALERTA INV-02'`). A URL do Telegram CONTÉM o token:
# ela, o chat id e a URL do heartbeat vão ao curl pelo stdin (`-K -`), nunca na linha de comando (visível em `ps` no host
# compartilhado; SEC-R127-02), e o token não entra em log nem em mensagem de erro.
#
# Configuração (env ou infra/.env, tudo opcional; TELEGRAM_* são lidos SÓ do infra/.env):
#   TELEGRAM_BOT_TOKEN  token do @BotFather (segredo)
#   TELEGRAM_CHAT_ID    conversa que recebe o alerta (`--chat-id` descobre; sem os dois ninguém é acordado)
#   ALERT_NAME          rótulo no texto (padrão: LIMIAR_DOMAIN do .env, senão o hostname)
#   ALERT_LOG           padrão /var/log/limiar-integrity.alerts
#   ALERT_STATE_DIR     padrão /var/lib/limiar-monitor (última rodada, contadores um a um, boot da api, rodadas com
#                       assento em quarentena/retido, alerta pendente)
#   ALERT_FIRST_WINDOW  janela da 1ª rodada, padrão 5m
#   ALERT_HEARTBEAT_URL GET no fim de cada rodada OK (healthchecks.io etc.): o silêncio do cron também vira alerta lá
# Uso: integrity-watch.sh [--wait | --test | --chat-id | --avisar <texto>]
#   --wait     espera até 2 min a rodada do cron terminar (para o deploy, infra/README.md)
#   --test     só manda uma mensagem de teste ao Telegram (sai 0 se entregou, 2 se não)
#   --avisar   manda o texto ao Telegram, para o aviso de versão do deploy-producao.sh (sai 0 se entregou, 2 se não)
#   --chat-id  lista os ids das conversas que escreveram ao bot há menos de 24 h (getUpdates)
# Saída: 0 = nada a alertar; 1 = alerta disparado ou ainda pendente, com o log lido; 2 = o log não foi lido (haja ou não
# alerta, novo ou reenviado; P-317, P-338), OU a própria rodada falhou sem alerta (compose/contador ilegível ou fora do
# prazo, trava que não abre, ou --wait sem a trava).
set +x # nem um `bash -x` de diagnóstico pode escrever o token
set -uo pipefail
wait_lock=0; [[ ${1:-} == --wait ]] && wait_lock=1
mode=${1:-}
cd "$(dirname "$0")/.."
# `|| exit`: sem `set -e`, a rodada seguiria com os padrões do staging se o arquivo faltasse (SEC-R320-04).
. ./conferir-ambiente.sh || exit 2
conferir_ambiente "" ALERT_HEARTBEAT_URL

env_file=${INTEGRITY_ENV_FILE:-.env} # outro arquivo: só nos testes
env_get() { [[ -f $env_file ]] && grep -E "^$1=" "$env_file" | tail -1 | cut -d= -f2- || true; }
cfg() { local v="${!1:-}"; [[ -n $v ]] || v=$(env_get "$1"); echo "${v:-${2:-}}"; }

compose=(${COMPOSE_CMD:-docker compose})
curl_cmd=${CURL_CMD:-curl}
# Só do arquivo, sem as aspas e o CR que um editor pode deixar.
secret() { local v; v=$(env_get "$1"); v=${v%$'\r'}; v=${v#[\"\']}; echo "${v%[\"\']}"; }
tg_token=$(secret TELEGRAM_BOT_TOKEN)
tg_chat=$(secret TELEGRAM_CHAT_ID)
tg_api=${TELEGRAM_API_URL:-https://api.telegram.org} # outro endereço: só nos testes (não é lido do .env)
channel=""; [[ -z $tg_token$tg_chat ]] || channel=1
name=$(cfg ALERT_NAME "$(cfg LIMIAR_DOMAIN "$(hostname)")")
alert_log=$(cfg ALERT_LOG /var/log/limiar-integrity.alerts)
state_dir=$(cfg ALERT_STATE_DIR /var/lib/limiar-monitor)
first=$(cfg ALERT_FIRST_WINDOW 5m)
heartbeat=$(cfg ALERT_HEARTBEAT_URL)

log() { printf '%s integrity-watch: %s\n' "$(date -u +%FT%TZ)" "$*"; }
fail() { log "FALHOU: $*"; exit 2; }
# Falha de uma fonte não encerra a rodada: o pendente ainda é reenviado e a violação já lida, avisada.
failed=0
broken() { log "FALHOU: $*"; failed=1; }

# curl com a URL pelo stdin (arquivo de config do curl, `-K -`): fora do argv (SEC-R127-02). `-q` ignora o ~/.curlrc (um
# `trace` ali gravaria a URL). Uso: curl_url URL "linhas extras de config" [opções…]
# O stderr é descartado: a mensagem de erro do curl pode citar a URL (ou o host dela), que é segredo.
curl_url() {
  local url=$1 extra=$2; shift 2
  url=${url//\\/\\\\}; url=${url//\"/\\\"}
  "$curl_cmd" -q -K - "$@" 2>/dev/null <<<"url = \"$url\"${extra:+$'\n'$extra}"
}

# Entregue é só resposta 2xx (SEC-R151-02): o `-f` sozinho deixa passar 3xx, que não chega a ninguém. Deixa o código em $code.
code=""
delivered() {
  local url=$1; shift
  code=$(curl_url "$url" "" -fsS -o /dev/null -w '%{http_code}' "$@") && [[ $code == 2?? ]]
}

# Token e chat id com formato válido (um valor torto não vai à URL nem à config do curl).
tg_check() {
  [[ $tg_token =~ ^[0-9]+:[A-Za-z0-9_-]+$ ]] || { why="TELEGRAM_BOT_TOKEN ausente ou com formato inválido"; return 1; }
  [[ $1 == token ]] || [[ $tg_chat =~ ^(-?[0-9]+|@[A-Za-z0-9_]+)$ ]] || { why="TELEGRAM_CHAT_ID ausente ou com formato inválido"; return 1; }
}
# `sendMessage` (https://core.telegram.org/bots/api). Entregue é 2xx E "ok":true. Deixa o motivo em $why, sem texto do
# servidor nem a URL.
why=""
telegram() {
  local out code body
  tg_check chat || return 1
  out=$(curl_url "$tg_api/bot$tg_token/sendMessage" "data-urlencode = \"chat_id=$tg_chat\"" -sS -m 15 -w '\n%{http_code}' \
    --data-urlencode "text=$1")
  code=${out##*$'\n'}; body=${out%$'\n'*}
  [[ $code == 2?? && $body =~ \"ok\":[[:space:]]*true ]] && return 0
  case $code in
    400) why="HTTP 400: confira TELEGRAM_CHAT_ID e se você já mandou /start ao bot" ;;
    401 | 404) why="HTTP $code: confira TELEGRAM_BOT_TOKEN" ;;
    403) why="HTTP 403: o bot foi bloqueado ou removido da conversa" ;;
    429) why="HTTP 429: o Telegram pediu para esperar" ;;
    "" | 000) why="sem resposta" ;;
    *) why="HTTP $code" ;;
  esac
  return 1
}

if [[ $mode == --test ]]; then
  telegram "Limiar [$name]: mensagem de teste do monitor. Se você leu isto, o canal de alerta funciona." &&
    { log "mensagem de teste entregue"; exit 0; }
  fail "o Telegram não aceitou a mensagem de teste ($why)"
fi
# Aviso de versão nova na produção (M4-T46): o mesmo canal, com o token fora da linha de comando. Não toca em estado nem pendente.
if [[ $mode == --avisar ]]; then
  telegram "Limiar [$name]: ${2:?falta o texto}" && { log "aviso entregue"; exit 0; }
  fail "o Telegram não aceitou o aviso ($why)"
fi
if [[ $mode == --chat-id ]]; then
  tg_check token || fail "$why"
  body=$(curl_url "$tg_api/bot$tg_token/getUpdates" "" -fsS -m 15) || fail "o Telegram recusou o getUpdates: confira o token"
  ids=$(grep -oE '"chat":\{"id":-?[0-9]+' <<<"$body" | grep -oE -- '-?[0-9]+$' | sort -u)
  [[ -n $ids ]] || fail "nenhuma conversa: abra o bot no Telegram, mande /start e rode de novo"
  printf 'TELEGRAM_CHAT_ID=%s\n' $ids
  exit 0
fi

# Leitura com prazo de até 10 s (SEC-R151-01): 8 s e, se o processo ignorar o TERM, KILL 2 s depois. O stdin vem de
# /dev/null porque o `timeout` roda o comando fora do grupo do terminal: ler do TTY (`--wait` à mão) o pararia.
bounded() { timeout -k 2 8 "$@" </dev/null; }
# Explica na mensagem de falha que foi o prazo (124: TERM; 137: KILL).
late() { [[ $1 == 124 || $1 == 137 ]] && echo "sem resposta no prazo; "; }

mkdir -p "$state_dir" || fail "sem $state_dir"
# Sem este `fail`, o bash segue sem o fd 9, o `flock` falha e a rodada sairia 0 como "outra em andamento".
exec 9>"$state_dir/.lock" || fail "não abriu a trava $state_dir/.lock"
if (( wait_lock )); then
  flock -w 120 9 || fail "outra rodada não terminou em 2 min"
else
  flock -n 9 || { log "outra rodada em andamento"; exit 0; }
fi

now=$(date -u +%Y-%m-%dT%H:%M:%SZ)
since=$first
[[ -s $state_dir/last_run ]] && since=$(<"$state_dir/last_run")

# --- 1. log -----------------------------------------------------------------------------------------------------------
logs_ok=1
logs=$(bounded "${compose[@]}" logs --no-color --since "$since" api 2>&1) || {
  rc=$?; broken "docker compose logs: $(late $rc)${logs:0:200}"; logs_ok=0; logs=""; }
ids=(4401 4402 4404 4405 4802 4804 4805 4806 4807 4808 4809 4810 4812 4815)
pattern='\[(4401|4402|4404|4405|4802|4804|4805|4806|4807|4808|4809|4810|4812|4815)\]|"EventId":[[:space:]]*\{?[^,}]*\b(4401|4402|4404|4405|4802|4804|4805|4806|4807|4808|4809|4810|4812|4815)\b'
hits=$(grep -E "$pattern" <<<"$logs" || true)
declare -A found=()
for id in "${ids[@]}"; do
  n=$(grep -cE "\[$id\]|\"EventId\":[[:space:]]*\{?[^,}]*\b$id\b" <<<"$hits" || true)
  [[ ${n:-0} -gt 0 ]] && found[$id]=$n
done

# --- push (S1-T14) ----------------------------------------------------------------------------------------------------
# Só provedor, código de lista fixa e total saem daqui. A linha inteira tem de ser a mensagem (console) ou um objeto JSON
# com ela em `Message` (SEC-S1-60): texto que só a cita no meio de outra linha não conta. Aspas dentro de um valor JSON vêm
# escapadas, então não forjam o `"Message":`.
push_codes='Unauthorized|LoginRefused|Rejected|Unexpected'
push_msg="Push (Ios|Android): falha ($push_codes), ([0-9]{1,12}) desde o "
push_console="^([^|\"]*\\|)?[[:space:]]*${push_msg}início[[:space:]]*\$"
push_json="^([^|\"{]*\\|)?[[:space:]]*\\{(.*[{,])?[[:space:]]*\"Message\":[[:space:]]*\"${push_msg}in(í|\\\\u00[eE][dD])cio\""
declare -A push_new=()
while IFS= read -r line; do
  [[ $line =~ $push_msg ]] || continue
  push_new[${BASH_REMATCH[1]}.${BASH_REMATCH[2]}]=${BASH_REMATCH[3]}
done < <(grep -E -e "$push_console" -e "$push_json" <<<"$logs" || true)

# Grava por .tmp + mv, como o pendente da INV-02: escrita que falha não trunca o que havia (SEC-S1-62).
push_write() { printf '%s' "$2" > "$1.tmp" && mv -fT "$1.tmp" "$1" || log "aviso: não gravou $1"; }

# Roda na saída, depois do alerta de fichas, sem mudar o exit.
push_notify() {
  local key at msg epoch content pend=$state_dir/push.pending sent=$state_dir/push.sent
  local -A due=() last=()
  epoch=$(date -u +%s)
  if [[ -f $sent ]]; then
    while IFS='=' read -r key at || [[ -n $key ]]; do
      [[ $key =~ ^(Ios|Android)\.($push_codes)$ && $at =~ ^[0-9]{1,12}$ ]] && last[$key]=$at
    done < "$sent"
  fi
  if [[ -f $pend ]]; then
    while IFS='=' read -r key at || [[ -n $key ]]; do
      [[ $key =~ ^(Ios|Android)\.($push_codes)$ && $at =~ ^[0-9]{1,12}$ ]] && due[$key]=$at
    done < "$pend"
  fi
  for key in "${!push_new[@]}"; do
    # Data no futuro (relógio que voltou, arquivo mexido) não cala o aviso.
    (( epoch >= 10#${last[$key]:-0} && epoch - 10#${last[$key]:-0} < 3600 )) || due[$key]=${push_new[$key]}
  done
  (( ${#due[@]} )) || return 0
  msg="AVISO PUSH [$name] falhas desde o boot da api: "
  for key in "${!due[@]}"; do msg+="${key/./\/}=${due[$key]} "; done
  msg+="(convite por notificação; sem fichas em risco; confira as chaves PUSH_*: infra/README.md, 'Social e push')"
  if [[ -n $channel ]] && ! telegram "$msg"; then
    content=""; for key in "${!due[@]}"; do content+="$key=${due[$key]}"$'\n'; done
    push_write "$pend" "$content"
    log "ERRO: o Telegram não aceitou o aviso de push ($why)"
    return 0
  fi
  log "$msg"
  printf '%s %s\n' "$now" "$msg" >> "$alert_log" 2>/dev/null || log "aviso: não gravou $alert_log"
  command -v logger >/dev/null && logger -t limiar-integrity -p user.warning -- "$msg" || true
  for key in "${!due[@]}"; do last[$key]=$epoch; done
  content=""; for key in "${!last[@]}"; do content+="$key=${last[$key]}"$'\n'; done
  push_write "$sent" "$content"
  rm -f "$pend"
}
trap push_notify EXIT

# --- 2. contadores ----------------------------------------------------------------------------------------------------
# Os "sempre 0" comparados um a um (SEC-R127-01). conservationViolations (P-192) e
# longHeldSeats (D-167) são opcionais: uma api anterior a eles não os tem.
# Lidos também com o log falho (P-317, SEC-R160-01).
watched=(ledgerViolations cashOutRefusals suspendedTables cashOutReplays conservationViolations longHeldSeats)
declare -A cur=() prev=() rose=()
num() { grep -oE "\"$1\":[0-9]+" <<<"$body" | head -1 | cut -d: -f2; }
counters_ok=0; body=""
if body=$(bounded "${compose[@]}" exec -T api wget -q -T 8 -O - http://127.0.0.1:8080/admin/integrity 2>&1); then
  counters_ok=1
  for c in "${watched[@]}"; do
    v=$(num "$c")
    if [[ -z $v ]]; then
      [[ $c == conservationViolations || $c == longHeldSeats ]] && continue
      broken "contador $c ausente na resposta: ${body:0:200}"; counters_ok=0; break
    fi
    cur[$c]=$v
  done
else
  rc=$?; broken "GET /admin/integrity: $(late $rc)${body:0:200}"
fi

if (( counters_ok )); then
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

  for c in "${watched[@]}"; do
    [[ -n ${cur[$c]:-} ]] || continue
    p=${prev[$c]:-0}; (( legacy )) && p=${cur[$c]}
    (( cur[$c] > p )) && rose[$c]=$(( cur[$c] - p ))
  done

  # Observação (SEC-R127-03): assento em quarentena ou retido por 5 rodadas seguidas → aviso só no log do cron.
  streak=0; [[ -s $state_dir/observe && $(<"$state_dir/observe") =~ ^[0-9]+$ ]] && streak=$(<"$state_dir/observe")
  quarantined=$(num quarantinedSeats); retained=$(num retainedSeats)
  if (( ${quarantined:-0} + ${retained:-0} > 0 )); then streak=$((streak + 1)); else streak=0; fi
fi

# --- 3. alerta e pendente ---------------------------------------------------------------------------------------------
# O registro do alerta (m_*): contagem por EventId, quanto subiu e valor por contador. Só números e nomes conhecidos.
declare -A m_log=() m_delta=() m_val=()
m_unread=0; m_corrupt=0; m_late=0

compose_msg() {
  local id c logs_part="" counters_part="" notes=""
  for id in "${ids[@]}"; do [[ -n ${m_log[$id]:-} ]] && logs_part+="$id×${m_log[$id]} "; done
  for c in "${watched[@]}"; do [[ -n ${m_delta[$c]:-} ]] && counters_part+="$c=${m_val[$c]} (+${m_delta[$c]}) "; done
  [[ -n ${m_log[4405]:-} ]] && notes+="(4405: mesa travada, o Matchmaker está parado: grep 'ALERTA MESA TRAVADA') "
  [[ $logs_part =~ (480[2456789]|481[02])× ]] && notes+="(48xx: compra de fichas, docs/03 §3.9.12: grep 'ALERTA COMPRA') "
  [[ -n ${m_log[4815]:-} ]] && notes+="(4815: resultado da banca privada passou do limite diário, docs/03 §3.12.8: grep 'ALERTA BANCA PRIVADA') "
  [[ -n ${m_delta[longHeldSeats]:-} ]] && notes+="(longHeldSeats: assento há mais de 5 min em quarentena ou retido, fichas do jogador esperando a carteira: grep 'SEC-M4L2-07') "
  (( m_unread )) && notes+="(contadores não lidos: /admin/integrity sem resposta) "
  (( m_corrupt )) && notes+="(havia alerta pendente ilegível: confira o log local de alertas) "
  (( m_late )) && notes+="(atrasado: envio anterior não confirmado) "
  printf '%s' "ALERTA INV-02 [$name] ${logs_part:+log: ${logs_part}}${counters_part:+contadores: ${counters_part}}${notes}(detalhe no log da api: ./conferir-ambiente.sh docker compose logs api | grep 'ALERTA INV-02')"
}

# Soma o que esta rodada achou ao registro.
add_found() {
  local id c
  for id in "${!found[@]}"; do m_log[$id]=$(( ${m_log[$id]:-0} + found[$id] )); done
  for c in "${!rose[@]}"; do m_delta[$c]=$(( ${m_delta[$c]:-0} + rose[$c] )); m_val[$c]=${cur[$c]}; done
  (( counters_ok )) || m_unread=1
}

new=0; (( ${#found[@]} + ${#rose[@]} > 0 )) && new=1
new_msg=""
if (( new )); then add_found; new_msg=$(compose_msg); m_log=(); m_delta=(); m_val=(); m_unread=0; fi

# Pendente de rodadas anteriores. Lido linha a linha contra formatos fixos (nada é executado); o que não bate marca o
# registro como ilegível, e o aviso sai assim mesmo.
pending=$state_dir/pending
had_pending=0
if [[ -e $pending ]]; then
  had_pending=1; m_late=1; parsed=0
  if [[ -f $pending && -r $pending ]]; then
    while IFS= read -r line || [[ -n $line ]]; do
      if [[ $line =~ ^(4401|4402|4404|4405|4802|4804|4805|4806|4807|4808|4809|4810|4812|4815)=([0-9]{1,12})$ ]]; then
        m_log[${BASH_REMATCH[1]}]=$(( ${m_log[${BASH_REMATCH[1]}]:-0} + 10#${BASH_REMATCH[2]} )); parsed=1
      elif [[ $line =~ ^(ledgerViolations|cashOutRefusals|suspendedTables|cashOutReplays|conservationViolations|longHeldSeats)=([0-9]{1,18}):([0-9]{1,18})$ ]]; then
        m_val[${BASH_REMATCH[1]}]=$(( 10#${BASH_REMATCH[2]} )); m_delta[${BASH_REMATCH[1]}]=$(( 10#${BASH_REMATCH[3]} )); parsed=1
      elif [[ $line == unread=1 ]]; then m_unread=1
      elif [[ $line == corrupt=1 ]]; then m_corrupt=1; parsed=1
      else m_corrupt=1
      fi
    done < "$pending"
  fi
  (( parsed )) || m_corrupt=1
fi
(( new )) && add_found

msg=""; (( new || had_pending )) && msg=$(compose_msg)

# O pendente é gravado (arquivo temporário + mv) ANTES de o estado avançar: queda no meio da rodada não perde o alerta. Se
# não deu para gravar, o estado não avança e a próxima rodada acha tudo de novo.
saved=1
if (( new )) && [[ -n $channel || $had_pending == 1 ]]; then
  content=""
  for id in "${!m_log[@]}"; do content+="$id=${m_log[$id]}"$'\n'; done
  for c in "${!m_delta[@]}"; do content+="$c=${m_val[$c]}:${m_delta[$c]}"$'\n'; done
  (( m_unread )) && content+=unread=1$'\n'
  (( m_corrupt )) && content+=corrupt=1$'\n'
  # Confere a escrita (SEC-R151-03): o erro do printf e, relendo, o conteúdo. O `-f` evita reler o que não é arquivo.
  printf '%s' "$content" > "$pending.tmp" && [[ -f $pending.tmp && $(<"$pending.tmp") == "${content%$'\n'}" ]] &&
    mv -fT "$pending.tmp" "$pending" || { broken "não gravou $pending: o estado não avança"; saved=0; }
fi

# Log local e syslog recebem o que é novo nesta rodada (o reenvio não repete). Sem canal, o pendente (de quando havia um
# canal) é registrado inteiro uma vez, com a marca $held, e fica na fila (SEC-R151-04).
held=$state_dir/pending.held
log_msg=$new_msg; first_held=0
if [[ -n $channel ]]; then rm -f "$held"
elif (( had_pending )) && [[ ! -e $held ]]; then log_msg=$msg; first_held=1
fi
if [[ -n $log_msg ]]; then
  log "$log_msg"
  printf '%s %s\n' "$now" "$log_msg" >> "$alert_log" 2>/dev/null || log "aviso: não gravou $alert_log"
  command -v logger >/dev/null && logger -t limiar-integrity -p user.crit -- "$log_msg" || true
fi

# --- 4. estado --------------------------------------------------------------------------------------------------------
# A janela do log avança quando as duas fontes foram lidas, ou quando o que o log mostrou já virou alerta (senão a mesma
# linha voltaria a cada minuto com a api fora). A base dos contadores só avança com leitura.
if (( saved && logs_ok && (counters_ok || new) )); then echo "$now" > "$state_dir/last_run"; fi
if (( saved && counters_ok )); then
  for c in "${!cur[@]}"; do printf '%s=%s\n' "$c" "${cur[$c]}"; done > "$state_dir/counters"
  # Sem a hora do boot (api antiga) o arquivo fica vazio, que vale como ausente.
  if [[ -n $boot ]]; then echo "$boot"; fi > "$state_dir/boot"
  echo "$streak" > "$state_dir/observe"
  if (( streak == 5 || (streak > 5 && streak % 60 == 0) )); then
    log "AVISO: quarantinedSeats=${quarantined:-0} retainedSeats=${retained:-0} há $streak rodadas seguidas: carteira/escrow" \
        "instável (04 A7.4); confira o log da api (Matchmaker: quarentena, recompra incerta, regravação do escrow atrasado)"
  fi
fi

# --- 5. envio ---------------------------------------------------------------------------------------------------------
if (( ! new && ! had_pending )); then
  (( failed )) && exit 2
  [[ -z $heartbeat ]] || delivered "$heartbeat" -m 10 || log "aviso: heartbeat falhou (HTTP ${code:-sem resposta})"
  exit 0
fi

# Tira da fila sem apagar: fica a cópia do último registro.
dequeue() { [[ ! -e $pending ]] || mv -fT "$pending" "$pending.sent" || log "aviso: não tirou $pending da fila: o alerta vai de novo"; }

if [[ -n $channel ]]; then
  if telegram "$msg"; then
    dequeue
    (( had_pending )) && log "alerta pendente entregue"
  else
    next="fica pendente e vai de novo na próxima rodada"
    (( saved )) || next="o pendente não foi gravado; a próxima rodada lê o alerta de novo"
    log "ERRO: o Telegram não aceitou o alerta ($why); $next"
  fi
elif (( had_pending )); then
  if (( first_held )); then
    : > "$held"
    log "AVISO: Telegram não configurado, o alerta pendente fica guardado até o canal voltar (P-190)"
  fi
else
  log "AVISO: Telegram não configurado, o alerta ficou só no log local (P-190: infra/README.md)"
fi
# Sem o log a rodada falhou, haja alerta novo (só dos contadores, P-317) ou só o pendente reenviado (P-338): sai 2.
(( logs_ok )) || exit 2
exit 1
