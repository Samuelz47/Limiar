#!/usr/bin/env bash
# Instala (ou atualiza) o site do Limiar no proxy compartilhado da VPS (D-033) e recarrega o Caddy sem derrubar
# as conexões abertas de nenhum projeto. Rode de novo sempre que o infra/limiar.caddy mudar.
#
#   ./install-site.sh                       # LIMIAR_DOMAIN do .env; proxy em /srv/proxy
#   PROXY_DIR=/outro/lugar ./install-site.sh staging.seudominio.com
#
# Se o Caddy recusar a configuração nova, o arquivo anterior volta e nada é recarregado.
set -euo pipefail
cd "$(dirname "$0")"
. ./conferir-ambiente.sh; conferir_ambiente
# O limiar.caddy tem o alias do staging por extenso: instalado daqui, levaria os jogadores da produção para ele.
[[ $(ambiente_do_env) != Production ]] || { echo "RECUSADO: a borda da produção é o Traefik (infra/traefik/gerar-rota.sh)" >&2; exit 2; }

domain=${1:-${LIMIAR_DOMAIN:-}}
if [[ -z $domain && -f .env ]]; then
  domain=$(grep -E '^LIMIAR_DOMAIN=' .env | tail -1 | cut -d= -f2-)
fi
# Só nome de host: o valor vai para dentro do Caddyfile.
[[ $domain =~ ^[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?)+$ ]] \
  || { echo "domínio inválido ou ausente: '$domain' (LIMIAR_DOMAIN no .env ou 1º argumento)" >&2; exit 2; }

proxy=${PROXY_DIR:-/srv/proxy}
[[ -f $proxy/docker-compose.yml && -d $proxy/sites ]] \
  || { echo "proxy compartilhado não encontrado em $proxy (infra/README.md, passo do proxy)" >&2; exit 2; }

target=$proxy/sites/limiar.caddy
backup=$(mktemp)
had_old=false
if [[ -f $target ]]; then cp "$target" "$backup"; had_old=true; fi

sed "s|__LIMIAR_DOMAIN__|$domain|g" limiar.caddy > "$target.tmp"
chmod 644 "$target.tmp"
mv "$target.tmp" "$target"

caddy() { docker compose -f "$proxy/docker-compose.yml" exec -T caddy caddy "$@" --config /etc/caddy/Caddyfile --adapter caddyfile; }
if ! caddy validate; then
  if $had_old; then cp "$backup" "$target"; else rm -f "$target"; fi
  rm -f "$backup"
  echo "configuração recusada pelo Caddy; o site anterior foi mantido" >&2
  exit 1
fi
rm -f "$backup"
caddy reload
echo "site $domain instalado em $target e Caddy recarregado"
