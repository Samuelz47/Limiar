#!/usr/bin/env bash
# Escreve na saída a rota deste ambiente para a borda Traefik: o modelo limiar.yaml com os valores do infra/.env (M4-T45).
# Só mostra: comparar e gravar em /data/coolify/proxy/dynamic/ é à mão (infra/README.md, "Staging: borda do Coolify" e "Montar a produção").
# Os nomes de rota, serviço e middleware levam o nome do projeto, porque no Traefik valem para todos os arquivos da pasta.
set -euo pipefail
cd "$(dirname "$0")/.."
. ./conferir-ambiente.sh; conferir_ambiente

env_get() { grep -E "^$1=" .env | tail -1 | cut -d= -f2- | tr -d "\"'\r" || true; }
[[ -f .env ]] || { echo "falta infra/.env" >&2; exit 2; }
dominio=$(env_get LIMIAR_DOMAIN)
rota=$(env_get COMPOSE_PROJECT_NAME); rota=${rota:-limiar}
alias_api=$(env_get LIMIAR_API_ALIAS); alias_api=${alias_api:-limiar-api}
rede=$(env_get LIMIAR_EDGE_NETWORK); rede=${rede:-edge-limiar}
ip=$(env_get PROXY_IP); ip=${ip:-10.89.10.2}
[[ $(ambiente_do_env) == Production ]] && ambiente=produção || ambiente=staging
for v in "$dominio" "$rota" "$alias_api" "$rede" "$ip"; do   # vão para dentro de um YAML e de um sed
  [[ $v =~ ^[A-Za-z0-9][A-Za-z0-9._-]*$ ]] || { echo "LIMIAR_DOMAIN, projeto, alias, rede ou IP ausente ou fora do formato no infra/.env" >&2; exit 2; }
done
sed -e "s|__LIMIAR_DOMAIN__|$dominio|g" -e "s|__LIMIAR_ROTA__|$rota|g" -e "s|__LIMIAR_API_ALIAS__|$alias_api|g" \
  -e "s|__LIMIAR_EDGE_NETWORK__|$rede|g" -e "s|__PROXY_IP__|$ip|g" -e "s|__LIMIAR_AMBIENTE__|$ambiente|g" traefik/limiar.yaml
