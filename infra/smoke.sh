#!/usr/bin/env bash
# Smoke do staging (M2-T13): TLS válido na borda (proxy compartilhado, D-033) e hub só por WebSocket (03 §3.1).
#
#   ./smoke.sh                       # usa LIMIAR_DOMAIN do .env
#   ./smoke.sh staging.seudominio.com
#   ACCESS_TOKEN=<jwt> ./smoke.sh    # exige 101 Switching Protocols no wss://…/hubs/table (hub do M2-T5)
#
# O `deploy.sh` roda este script no fim de cada atualização do staging, que sai da branch `staging` (D-271).
#
# Teste local com a CA interna do Caddy (domínio *.localhost):
#   CACERT=./root.crt RESOLVE=127.0.0.1 ./smoke.sh staging.localhost
set -euo pipefail
cd "$(dirname "$0")"
. ./conferir-ambiente.sh; conferir_ambiente

domain=${1:-${LIMIAR_DOMAIN:-}}
if [[ -z $domain && -f .env ]]; then
  domain=$(grep -E '^LIMIAR_DOMAIN=' .env | tail -1 | cut -d= -f2-)
fi
[[ -n $domain ]] || { echo "uso: $0 <dominio>  (ou LIMIAR_DOMAIN no .env)" >&2; exit 2; }

opts=(--silent --show-error --max-time 10)
[[ -n ${CACERT:-} ]] && opts+=(--cacert "$CACERT")
[[ -n ${RESOLVE:-} ]] && opts+=(--resolve "$domain:443:$RESOLVE" --resolve "$domain:80:$RESOLVE")
base="https://$domain"
failures=0

# status + marcador X-Limiar-Edge ("-" = a borda deixou passar); argumentos extras vão para o curl.
# Com URL_VIA_STDIN=1 o ÚLTIMO argumento (a URL, que carrega o token) vai pelo stdin via `curl -K -`,
# fora do argv (SEC-T16-03).
probe() {
  local headers url
  if [[ -n ${URL_VIA_STDIN:-} ]]; then
    url=${!#}; set -- "${@:1:$#-1}"
    url=${url//\\/\\\\}; url=${url//\"/\\\"}   # escapa \ e " no formato de config do curl
    headers=$(printf 'url = "%s"\n' "$url" | curl "${opts[@]}" -o /dev/null -D - -K - "$@" 2>/dev/null || true)
  else
    headers=$(curl "${opts[@]}" -o /dev/null -D - "$@" 2>/dev/null || true)
  fi
  local status edge
  status=$(printf '%s\n' "$headers" | awk 'toupper($1) ~ /^HTTP\// {code=$2} END {print code}')
  edge=$(printf '%s\n' "$headers" | tr -d '\r' | awk -F': ' 'tolower($1)=="x-limiar-edge" {print $2}')
  echo "${status:-000} ${edge:--}"
}

check() { # nome, obtido, condição (expressão bash sobre $s e $e)
  local name=$1 s=${2% *} e=${2#* } cond=$3
  if eval "$cond"; then
    printf '  ok    %-52s %s (borda: %s)\n' "$name" "$s" "$e"
  else
    printf '  FALHA %-52s %s (borda: %s); esperado: %s\n' "$name" "$s" "$e" "$cond"
    failures=$((failures + 1))
  fi
}

echo "Smoke de $base"
check "TLS válido + GET /health"                    "$(probe "$base/health")"                     '[[ $s == 200 ]]'
check "HTTP redireciona para HTTPS"                 "$(probe "http://$domain/health")"            '[[ $s == 30[178] ]]'
check "long polling GET bloqueado na borda"         "$(probe "$base/hubs/table?id=abc")"          '[[ $s == 403 && $e == transport-blocked ]]'
check "long polling POST bloqueado na borda"        "$(probe -X POST --data x "$base/hubs/table?id=abc")" '[[ $s == 403 && $e == transport-blocked ]]'
check "Server-Sent Events bloqueado na borda"       "$(probe -H 'Accept: text/event-stream' "$base/hubs/table?id=abc")" '[[ $s == 403 && $e == transport-blocked ]]'
check "negotiate chega na api"                      "$(probe -X POST "$base/hubs/table/negotiate?negotiateVersion=1")" '[[ $e == - && $s != 000 ]]'
check "rotas /admin fechadas na borda"              "$(probe -X POST "$base/admin/drain")"        '[[ $s == 404 && $e == admin-blocked ]]'
check "contadores /admin/integrity fechados na borda" "$(probe "$base/admin/integrity")"           '[[ $s == 404 && $e == admin-blocked ]]'

ws=(--http1.1 -H 'Connection: Upgrade' -H 'Upgrade: websocket' -H 'Sec-WebSocket-Version: 13'
    -H 'Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==' --max-time 5)
if [[ -n ${ACCESS_TOKEN:-} ]]; then
  check "wss /hubs/table com token: 101"            "$(URL_VIA_STDIN=1 probe "${ws[@]}" "$base/hubs/table?access_token=$ACCESS_TOKEN&pv=1")" '[[ $s == 101 ]]'
else
  check "Upgrade WebSocket chega na api"            "$(probe "${ws[@]}" "$base/hubs/table?pv=1")" '[[ $e == - && $s != 000 && $s != 403 ]]'
fi

if (( failures > 0 )); then echo "$failures verificação(ões) falharam."; exit 1; fi
echo "Tudo ok."
