#!/usr/bin/env bash
# Teste do conferir-ambiente.sh, do modelo de .env e da rota da produção (M4-T45). `docker compose config` de verdade, sem subir nada:
# precisa do docker compose e de Linux (bash 5, coreutils). Uso: ./test-conferir-ambiente.sh  (sai 0 se passar)
# As variáveis são lidas dentro das condições em aspas simples (o `eval` do `ok`).
# shellcheck disable=SC2016,SC2034
set -uo pipefail
here=$(cd "$(dirname "$0")" && pwd)
t=$(mktemp -d) || exit 1; trap 'rm -rf "${t:?}"' EXIT
fails=0; out=""; rc=0
ok() { if eval "$2"; then echo "ok   $1"; else echo "FAIL $1 (rc=$rc)"; sed 's/^/     /' <<<"$out"; fails=$((fails + 1)); fi; }

# Os dois clones lado a lado, como em /srv, só com o infra/ (sem o .env de quem roda o teste).
prod=$t/limiar-prod/infra; stag=$t/limiar/infra
for c in limiar limiar-prod; do mkdir -p "$t/$c/backend" "$t/$c/infra"; tar -C "$here" --exclude=./.env -cf - . | tar -C "$t/$c/infra" -xf -; done
S=SEGREDO-QUE-NAO-PODE-SAIR
modelo() { # o modelo versionado, com os segredos preenchidos
  sed -E "s/^(JWT_KEY|PLAYER_DIRECTORY_SECRET|DEVICE_PEPPER|POSTGRES_PASSWORD|LIMIAR_OWNER_PASSWORD|LIMIAR_APP_PASSWORD)=\$/\1=$S-\1/" \
    "$here/.env.producao.example"
}
novo() { modelo > "$prod/.env"; rm -f "${stag:?}/.env" "${prod:?}/docker-compose.override.yml"; }
troca() { sed -i "s|^$1=.*|$1=$2|" "$prod/.env"; }
tira() { sed -i "/^$1=/d" "$prod/.env"; }
confere() { out=$("$prod/conferir-ambiente.sh" "$@" 2>&1); rc=$?; }
usa() { ( cd "$prod" && . ./conferir-ambiente.sh && conferir_ambiente "$@" && echo passou ) 2>&1; }   # como um script a inclui
sem_segredo='[[ $out != *SEGREDO-QUE* ]]'

novo; confere; ok "o modelo da produção, com os segredos preenchidos, passa" '[[ $rc == 0 ]] && eval "$sem_segredo"'
ok "o modelo não tem segredo: as linhas estão vazias" '
  ! grep -E "^#? ?[A-Z_]*(KEY|SECRET|PASSWORD|PEPPER|TOKEN|ACCOUNT)=." "$here/.env.producao.example"'
novo; tira JWT_KEY; confere; ok "segredo que falta é recusado, sem mostrar os outros" '[[ $rc == 2 && $out == *"docker compose não aceitou"* ]] && eval "$sem_segredo"'

# Um caso de falta e um de valor do staging para CADA linha exigida.
while read -r nome valor; do
  novo; tira "$nome"; confere; ok "falta $nome" '[[ $rc == 2 && $out == *"falta $nome "* ]] && eval "$sem_segredo"'
  novo; troca "$nome" "$valor"; confere; ok "$nome igual ao do staging" '[[ $rc == 2 && $out == *"$nome "* ]] && eval "$sem_segredo"'
done <<'LINHAS'
ASPNETCORE_ENVIRONMENT Staging
LIMIAR_DOMAIN staging.limiar.mastsoft.tech
COMPOSE_PROJECT_NAME limiar
LIMIAR_API_IMAGE limiar-api:local
LIMIAR_MIGRATE_IMAGE limiar-migrate:local
LIMIAR_EDGE_NETWORK edge-limiar
LIMIAR_API_ALIAS limiar-api
PROXY_IP 10.89.10.2
API_EDGE_IP 10.89.10.10
BACKUP_DIR /var/backups/limiar
ALERT_STATE_DIR /var/lib/limiar-monitor
ALERT_LOG /var/log/limiar-integrity.alerts
DEPLOY_STATE_DIR /var/lib/limiar-deploy
DEPLOY_LOG /var/log/limiar-deploy.log
LINHAS

# O mesmo valor escrito de outro jeito, ou o que escaparia de uma comparação simples.
while read -r nome valor; do
  novo; troca "$nome" "$valor"; confere; ok "recusa $nome=$valor" '[[ $rc == 2 && $out == *"$nome"* ]]'
done <<'LINHAS'
ASPNETCORE_ENVIRONMENT Prod
ASPNETCORE_ENVIRONMENT "Production"
COMPOSE_PROJECT_NAME "limiar"
COMPOSE_PROJECT_NAME limiar-site
LIMIAR_API_IMAGE limiar-api:prod
LIMIAR_MIGRATE_IMAGE limiar-migrate:prod
API_EDGE_IP 10.89.10.77
API_EDGE_IP 10.89.20.2
BACKUP_DIR /var/backups/limiar/
BACKUP_DIR /var/backups/limiar/prod
BACKUP_DIR /var/backups/x/../limiar
BACKUP_DIR /var/backups
ALERT_LOG relativo.log
LINHAS
novo; troca TESTER_TOKENS_ENABLED true; confere; ok "tokens de tester ligados" '[[ $rc == 2 && $out == *TESTER_TOKENS_ENABLED* ]]'
novo; tira TESTER_TOKENS_ENABLED; confere; ok "tokens de tester sem a linha (o padrão é ligado)" '[[ $rc == 2 && $out == *TESTER_TOKENS_ENABLED* ]]'
rm -f "${prod:?}/.env"; confere; ok "pasta da produção sem .env" '[[ $rc == 2 && $out == *"falta o infra/.env"* ]]'
# A última linha repetida vence no compose, e aqui também.
novo; echo COMPOSE_PROJECT_NAME=limiar >> "$prod/.env"; confere; ok "linha repetida: vale a última" '[[ $rc == 2 && $out == *"COMPOSE_PROJECT_NAME é o do staging"* ]]'
# `export` o compose aceita e o grep não vê: quem pega é a conferência do resultado.
novo; echo "export COMPOSE_PROJECT_NAME=limiar" >> "$prod/.env"; confere; ok "resultado do compose diferente do .env" '[[ $rc == 2 && $out == *"o projeto não é"* ]]'
novo; printf 'services:\n  api:\n    networks:\n      edge:\n        aliases: [limiar-api]\n' > "$prod/docker-compose.override.yml"
confere; ok "alias a mais num arquivo de override" '[[ $rc == 2 && $out == *"o alias da api"* ]] && eval "$sem_segredo"'
novo; printf 'volumes:\n  pgdata:\n    name: limiar_pgdata\n' > "$prod/docker-compose.override.yml"
confere; ok "volume do staging num arquivo de override" '[[ $rc == 2 && $out == *"o volume do banco"* ]]'
# Com o clone do staging ao lado, vale o que está no .env dele.
novo; printf 'ASPNETCORE_ENVIRONMENT=Staging\nBACKUP_DIR=/dados/copia\n' > "$stag/.env"; troca BACKUP_DIR /dados/copia
confere; ok "valor mudado no .env do staging também não se repete" '[[ $rc == 2 && $out == *"BACKUP_DIR é o do staging"* ]]'

# BACKUP_RCLONE_REMOTE: só nos scripts que mandam cópia para fora.
novo; out=$(usa); rc=$?; ok "sem BACKUP_RCLONE_REMOTE, os outros scripts passam" '[[ $rc == 0 && $out == passou ]]'
out=$(usa backup); rc=$?; ok "sem BACKUP_RCLONE_REMOTE, os de backup recusam" '[[ $rc == 2 && $out == *"falta BACKUP_RCLONE_REMOTE"* ]]'
echo BACKUP_RCLONE_REMOTE=limiar-crypt:outra >> "$prod/.env"
out=$(usa); rc=$?; ok "o remoto do staging nunca serve, nem com outra pasta" '[[ $rc == 2 && $out == *"BACKUP_RCLONE_REMOTE é o do staging"* ]]'
troca BACKUP_RCLONE_REMOTE limiar-prod-crypt:dumps; out=$(usa backup); rc=$?; ok "com o remoto próprio, passam" '[[ $rc == 0 && $out == passou ]]'

# O terminal não muda o resultado.
novo
confere docker compose --profile '*' config; limpo=$out
ok "o comando roda depois da conferência" '[[ $rc == 0 && $(head -1 <<<"$out") == "name: limiar-prod" ]]'
for v in COMPOSE_PROJECT_NAME=limiar ASPNETCORE_ENVIRONMENT=Staging LIMIAR_API_IMAGE=limiar-api:local; do
  out=$(env "$v" "$prod/conferir-ambiente.sh" docker compose --profile '*' config 2>&1); rc=$?
  ok "$v no terminal não muda o resultado" '[[ $rc == 0 && $out == "$limpo" ]]'
done
# Todas as que o compose lê, de uma vez, tiradas do próprio arquivo: uma variável nova entra no teste sozinha.
lidas=$(grep -oE '\$\{[A-Za-z_][A-Za-z0-9_]*' "$here/docker-compose.yml" | cut -c3- | sort -u; grep -oE '^ +Ads__[A-Za-z0-9_]+' "$here/docker-compose.yml")
sujas=(COMPOSE_FILE=/nao/existe COMPOSE_PROFILES= COMPOSE_ENV_FILES=/nao/existe COMPOSE_CMD=false BACKUP_DIR=/var/backups/limiar
  ALERT_STATE_DIR=/x INTEGRITY_ENV_FILE=/x DOCKER_HOST=tcp://127.0.0.1:1)
for v in $lidas; do sujas+=("$v=do-terminal"); done
out=$(env "${sujas[@]}" "$prod/conferir-ambiente.sh" docker compose --profile '*' config 2>&1); rc=$?
ok "nenhuma variável lida pelo compose ($(wc -w <<<"$lidas" | xargs)) passa do terminal" '[[ $rc == 0 && $out == "$limpo" && $(wc -w <<<"$lidas") -gt 20 ]]'
# Dentro de quem inclui: as variáveis do script ficam limpas também.
out=$(BACKUP_DIR=/x COMPOSE_CMD=y bash -c 'cd "$1" && . ./conferir-ambiente.sh && conferir_ambiente && echo "[${BACKUP_DIR:-}${COMPOSE_CMD:-}]"' _ "$prod" 2>&1); rc=$?
ok "o script que inclui a conferência fica sem as variáveis do terminal" '[[ $rc == 0 && $out == "[]" ]]'

# Fora da pasta da produção.
novo; mkdir "$t/outra"; cp -R "$prod" "$t/outra/infra"; prod=$t/outra/infra
tira ASPNETCORE_ENVIRONMENT; confere; ok "pasta com outro nome e sem ambiente: recusa" '[[ $rc == 2 && $out == *"falta ASPNETCORE_ENVIRONMENT"* ]]'
modelo > "$prod/.env"; tira COMPOSE_PROJECT_NAME; confere; ok "pasta com outro nome e Production: confere igual" '[[ $rc == 2 && $out == *"falta COMPOSE_PROJECT_NAME"* ]]'
prod=$t/limiar-prod/infra

# Staging: nada é exigido além do ambiente, e o terminal não o leva para o projeto da produção.
printf 'ASPNETCORE_ENVIRONMENT=Staging\nLIMIAR_DOMAIN=staging.limiar.mastsoft.tech\nJWT_KEY=%s\nPLAYER_DIRECTORY_SECRET=%s\n' "$S" "$S" > "$stag/.env"
out=$("$stag/conferir-ambiente.sh" 2>&1); rc=$?; ok "staging passa" '[[ $rc == 0 && $out == *Staging* ]]'
out=$(COMPOSE_PROJECT_NAME=limiar-prod LIMIAR_API_IMAGE=limiar-prod-api:local "$stag/conferir-ambiente.sh" docker compose config 2>&1); rc=$?
ok "staging: o terminal não o leva para a produção" '[[ $rc == 0 && $(head -1 <<<"$out") == "name: limiar" && $out != *limiar-prod-api* ]]'

# Rotas: a da produção não repete nenhum nome da do staging.
novo_stag=$(cat "$stag/.env"); novo; printf '%s\n' "$novo_stag" > "$stag/.env"
"$stag/traefik/gerar-rota.sh" > "$t/rota-s.yaml"; "$prod/traefik/gerar-rota.sh" > "$t/rota-p.yaml"
nomes() { grep -oE '^    [A-Za-z][A-Za-z0-9-]*:' "$1" | sort -u; }
ok "rotas sem marcador sobrando" '! grep -n "__" "$t/rota-s.yaml" "$t/rota-p.yaml"'
ok "rotas, serviços e middlewares sem nome repetido entre os dois" '[[ $(nomes "$t/rota-s.yaml" | wc -l) == 9 && -z $(comm -12 <(nomes "$t/rota-s.yaml") <(nomes "$t/rota-p.yaml")) ]]'
ok "cada rota aponta para a sua api" 'grep -q "http://limiar-api:8080" "$t/rota-s.yaml" && grep -q "http://limiar-prod-api:8080" "$t/rota-p.yaml"'

# Todo script que roda na produção passa pela conferência, e recusa ANTES de agir. docker, curl e rclone falsos no PATH.
mkdir "$t/bin"; for c in docker curl rclone; do printf '#!/bin/sh\necho "%s $*" >> "%s"\nexit 1\n' "$c" "$t/chamadas" > "$t/bin/$c"; done; chmod +x "$t"/bin/*
printf '# limiar-exclusoes v1 gerada=2026-12-01T00:00:00Z linhas=0\n' > "$t/lista.csv"
novo; tira COMPOSE_PROJECT_NAME
while read -r script args; do
  # shellcheck disable=SC2086  # vários argumentos, de propósito
  : > "$t/chamadas"; out=$(cd "$t" && PATH="$t/bin:$PATH" "$prod/$script" $args 2>&1 </dev/null); rc=$?
  ok "$script $args: recusa a linha que falta sem chamar docker, curl nem rclone" '[[ $rc == 2 && $out == *"falta COMPOSE_PROJECT_NAME"* && ! -s $t/chamadas ]]'
done <<'SCRIPTS'
backup/pg_dump.sh
backup/export-deletions.sh
backup/reapply-deletions.sh lista.csv
backup/release-restore-hold.sh parada --operador po --motivo motivo-de-teste
monitor/integrity-watch.sh
monitor/integrity-watch.sh --wait
postgres/verify-roles.sh
smoke.sh
install-site.sh
traefik/gerar-rota.sh
SCRIPTS
novo; out=$("$prod/install-site.sh" 2>&1); rc=$?; ok "install-site.sh não serve na produção" '[[ $rc == 2 && $out == *RECUSADO* ]]'
ok "os três crons da produção chamam scripts que conferem o ambiente" '
  n=0; for s in $(grep -oE "/srv/limiar-prod/infra/[^ ]+" "$here/cron/limiar-prod"); do n=$((n + 1)); grep -q "conferir_ambiente" "$here/${s#/srv/limiar-prod/infra/}" || n=99; done; [[ $n == 3 ]]'

(( fails == 0 )) && echo "Tudo ok." || { echo "$fails falha(s)"; exit 1; }
