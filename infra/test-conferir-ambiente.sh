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

# SEC-R320-01 e R324-05: o outro sentido. Um .env do STAGING com um nome, pasta, endereço ou remoto da produção é recusado.
rm -f "${prod:?}/.env"
base_stag() { printf 'ASPNETCORE_ENVIRONMENT=Staging\nLIMIAR_DOMAIN=staging.limiar.mastsoft.tech\nJWT_KEY=%s-stag\n' "$S" > "$stag/.env"; }
confere_stag() { out=$("$stag/conferir-ambiente.sh" "$@" 2>&1); rc=$?; }
da_prod='[[ $rc == 2 && $out == *" é o da produção"* ]] && eval "$sem_segredo"'
nomes_prod='LIMIAR_DOMAIN COMPOSE_PROJECT_NAME LIMIAR_API_IMAGE LIMIAR_MIGRATE_IMAGE LIMIAR_EDGE_NETWORK LIMIAR_API_ALIAS PROXY_IP API_EDGE_IP
  BACKUP_DIR ALERT_STATE_DIR ALERT_LOG DEPLOY_STATE_DIR DEPLOY_LOG BACKUP_RCLONE_REMOTE'
for nome in $nomes_prod; do   # os valores saem do modelo versionado, e não de uma cópia no teste
  valor=$(sed -n "s/^#\{0,1\} \{0,1\}$nome=//p" "$here/.env.producao.example" | head -1)
  base_stag; echo "$nome=$valor" >> "$stag/.env"; confere_stag
  ok "staging com $nome da produção (o do modelo)" '[[ -n $valor && $out == *"$nome é o da produção"* ]] && eval "$da_prod"'
done
ln -s /var/backups/limiar-prod "$t/link-prod"
while IFS= read -r linha; do
  base_stag; echo "$linha" >> "$stag/.env"; confere_stag
  ok "staging recusa $linha" '[[ $rc == 2 && $out == *"produção"* ]]'
done <<LINHAS
export COMPOSE_PROJECT_NAME=limiar-prod
COMPOSE_PROJECT_NAME="limiar-prod"   # comentário
  LIMIAR_API_IMAGE = 'docker.io/library/limiar-prod-api:local'
LIMIAR_API_IMAGE=limiar-prod-api:outra
BACKUP_DIR=$t/link-prod
BACKUP_DIR=/var/backups/limiar-prod/dumps
DEPLOY_LOG=/var/log//limiar-prod-deploy.log
PROXY_IP=10.89.20.77
BACKUP_RCLONE_REMOTE=limiar-prod-crypt:outra
LINHAS
# Com o clone da produção ao lado, vale também o que está no .env dele.
printf 'ASPNETCORE_ENVIRONMENT=Production\nBACKUP_DIR=/dados/prod\n' > "$prod/.env"
base_stag; echo BACKUP_DIR=/dados/prod >> "$stag/.env"; confere_stag
ok "staging com um valor mudado no .env da produção" '[[ $rc == 2 && $out == *"BACKUP_DIR é o da produção"* ]]'
# P-881 (SEC-R327-02): o valor do staging posto por engano no .env da produção é erro dela: quem recusa é a conferência dela.
base_stag; while read -r nome valor; do
  base_stag; sed -i "/^$nome=/d" "$stag/.env"; echo "$nome=$valor" >> "$stag/.env"
  novo_stag=$(cat "$stag/.env"); novo; printf '%s\n' "$novo_stag" > "$stag/.env"; sed -i "/^#* *$nome=/d" "$prod/.env"; echo "$nome=$valor" >> "$prod/.env"
  confere_stag; ok "$nome do staging no .env da produção não para o staging" '[[ $rc == 0 ]]'
  confere; ok "e quem recusa é a produção ($nome)" '[[ $rc == 2 && $out == *"$nome é o do staging"* ]] && eval "$sem_segredo"'
done <<'LINHAS'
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
BACKUP_RCLONE_REMOTE limiar-crypt:dumps
LINHAS
# Valor próprio da produção, diferente do modelo, continua recusado: em cada linha, e não só no BACKUP_DIR de cima.
while read -r nome valor; do
  base_stag; sed -i "/^$nome=/d" "$stag/.env"; echo "$nome=$valor" >> "$stag/.env"
  printf 'ASPNETCORE_ENVIRONMENT=Production\n%s=%s\n' "$nome" "$valor" > "$prod/.env"; confere_stag
  ok "staging com $nome mudado só na produção continua recusado" '[[ $rc == 2 && $out == *"$nome é o da produção"* ]]'
done <<'LINHAS'
LIMIAR_DOMAIN outra.limiar.mastsoft.tech
COMPOSE_PROJECT_NAME limiar-p2
LIMIAR_API_IMAGE limiar-p2-api:local
LIMIAR_EDGE_NETWORK edge-p2
PROXY_IP 10.89.30.2
DEPLOY_STATE_DIR /dados/estado
BACKUP_RCLONE_REMOTE p2-crypt:dumps
LINHAS
rm -f "${prod:?}/.env"
# P-882 (SEC-R327-04): valor montado com outra variável, e imagem presa por digest.
digest=sha256:0000000000000000000000000000000000000000000000000000000000000000
while IFS= read -r linha; do
  base_stag; printf 'P=limiar-prod\n%s\n' "$linha" >> "$stag/.env"; confere_stag
  ok "staging recusa ${linha:0:60}" '[[ $rc == 2 && $out == *"${linha%%=*} "* ]] && eval "$sem_segredo"'
done <<LINHAS
COMPOSE_PROJECT_NAME=\${P}
COMPOSE_PROJECT_NAME=\$P
BACKUP_DIR="/var/backups/\${P:-limiar-prod}"
LIMIAR_API_IMAGE=limiar-prod-api@$digest
LIMIAR_MIGRATE_IMAGE=docker.io/library/limiar-prod-migrate:local@$digest
LINHAS
base_stag; printf 'LIMIAR_API_IMAGE=limiar-api@%s\nOUTRA=${P}\n' "$digest" >> "$stag/.env"; confere_stag
ok "imagem do próprio staging com digest, e \$ em linha que não é conferida, passam" '[[ $rc == 0 ]]'
# O .env que o staging tem hoje (o do .env.example, com o que o README manda acrescentar) continua passando.
base_stag; cat >> "$stag/.env" <<'ENV'
PROXY_IP=10.89.10.2
API_EDGE_IP=10.89.10.10
COMPOSE_PROFILES=db
TESTER_TOKENS_ENABLED=true
BACKUP_DIR=/var/backups/limiar
BACKUP_RCLONE_REMOTE=limiar-crypt:dumps
BACKUP_REMOTE_KEEP_DAYS=3650
BACKUP_PING_URL=https://hc-ping.invalid/a
ALERT_HEARTBEAT_URL=https://hc-ping.invalid/c
ALERT_LOG=/var/log/limiar-integrity.alerts
ENV
confere_stag; ok "o .env de um staging completo passa" '[[ $rc == 0 ]]'
# As variáveis de backup, alerta e deploy do terminal não valem no staging. O BACKUP_LOCK_WAIT, do deploy, vale.
ver='cd "$1" && . ./conferir-ambiente.sh && conferir_ambiente && echo "[${BACKUP_DIR:-}${BACKUP_RCLONE_REMOTE:-}${BACKUP_PING_URL:-}${ALERT_STATE_DIR:-}${ALERT_LOG:-}${DEPLOY_STATE_DIR:-}${DEPLOY_LOG:-}] ${BACKUP_LOCK_WAIT:-}"'
terminal=(BACKUP_DIR=/x BACKUP_RCLONE_REMOTE=x: BACKUP_PING_URL=x ALERT_STATE_DIR=/x ALERT_LOG=/x DEPLOY_STATE_DIR=/x DEPLOY_LOG=/x BACKUP_LOCK_WAIT=7)
out=$(env "${terminal[@]}" bash -c "$ver" _ "$stag" 2>&1); rc=$?
ok "staging: o terminal não manda no backup, no alerta nem no deploy" '[[ $rc == 0 && $out == "[] 7" ]]'
printf 'ASPNETCORE_ENVIRONMENT=Development\n' > "$stag/.env"
out=$(BACKUP_DIR=/x bash -c "$ver" _ "$stag" 2>&1); rc=$?
ok "em desenvolvimento, o terminal continua valendo" '[[ $rc == 0 && $out == "[/x] " ]]'
# SEC-R320-07: a imagem escrita de outro jeito, e o link para dentro da pasta do staging.
for imagem in docker.io/library/limiar-api:local index.docker.io/library/limiar-api:v2 library/limiar-api:local; do
  novo; troca LIMIAR_API_IMAGE "$imagem"; confere; ok "a produção recusa $imagem" '[[ $rc == 2 && $out == *"LIMIAR_API_IMAGE é o do staging"* ]]'
done
ln -s /var/backups/limiar/dentro "$t/link-stag"; novo; troca BACKUP_DIR "$t/link-stag"; confere
ok "a produção recusa um link para dentro da pasta do staging" '[[ $rc == 2 && $out == *"BACKUP_DIR é o do staging"* ]]'

# SEC-R320-02: segredos, monitores e bot iguais aos do staging.
segredos='JWT_KEY PLAYER_DIRECTORY_SECRET DEVICE_PEPPER POSTGRES_PASSWORD LIMIAR_OWNER_PASSWORD LIMIAR_APP_PASSWORD
  GOOGLE_WEB_CLIENT_SECRET GOOGLE_PURCHASES_SERVICE_ACCOUNT APPLE_PURCHASES_PRIVATE_KEY'
stag_com_segredos() {
  printf 'ASPNETCORE_ENVIRONMENT=Staging\n' > "$stag/.env"
  local s; for s in $segredos; do echo "$s=$S-igual-$s" >> "$stag/.env"; done
  printf 'BACKUP_PING_URL=https://hc.invalid/VALOR-b\nBACKUP_DELETIONS_PING_URL="https://hc.invalid/VALOR-d"\nALERT_HEARTBEAT_URL=https://hc.invalid/VALOR-a\nTELEGRAM_BOT_TOKEN=111:VALOR-token\nTELEGRAM_CHAT_ID=42\n' >> "$stag/.env"
}
poe() { sed -i "/^$1=/d" "$prod/.env"; echo "$1=$2" >> "$prod/.env"; }
sem_valor='eval "$sem_segredo" && [[ $out != *VALOR-* ]]'
for v in $segredos; do
  novo; stag_com_segredos; poe "$v" "$S-igual-$v"; confere
  ok "a produção recusa o mesmo $v do staging, sem mostrá-lo" '[[ $rc == 2 && $out == *"$v é o do staging"* ]] && eval "$sem_valor"'
done
while read -r nome valor; do
  novo; stag_com_segredos; poe "$nome" "$valor"; confere
  ok "a produção recusa $nome que é do staging" '[[ $rc == 2 && $out == *"$nome "*"do staging"* ]] && eval "$sem_valor"'
done <<'LINHAS'
BACKUP_PING_URL https://hc.invalid/VALOR-b
BACKUP_PING_URL https://hc.invalid/VALOR-b/
BACKUP_DELETIONS_PING_URL https://hc.invalid/VALOR-d
ALERT_HEARTBEAT_URL https://hc.invalid/VALOR-b
TELEGRAM_BOT_TOKEN 111:VALOR-token
TELEGRAM_BOT_TOKEN 111:VALOR-outro-token-do-mesmo-bot
LINHAS
novo; stag_com_segredos; poe BACKUP_PING_URL https://hc.invalid/p1; poe BACKUP_DELETIONS_PING_URL https://hc.invalid/p2
poe ALERT_HEARTBEAT_URL https://hc.invalid/p3; poe TELEGRAM_BOT_TOKEN 222:outro; poe TELEGRAM_CHAT_ID 42; confere
ok "com segredos, monitores e bot próprios passa (a conversa pode ser a mesma)" '[[ $rc == 0 ]]'

# SEC-R320-06: o rastreio do bash não leva segredo à saída.
rm -f "${stag:?}/.env"; novo
out=$(bash -x "$prod/conferir-ambiente.sh" 2>&1); rc=$?
ok "bash -x na conferência não mostra segredo" '[[ $rc == 0 ]] && eval "$sem_segredo"'
out=$(bash -xc 'cd "$1" && . ./conferir-ambiente.sh && conferir_ambiente && echo passou' _ "$prod" 2>&1); rc=$?
ok "nem num script chamado com o rastreio ligado" '[[ $rc == 0 && $out == *passou* ]] && eval "$sem_segredo"'

# SEC-R320-03: a recusa de um cron avisa o /fail do monitor dele, com o endereço fora da linha de comando.
printf '#!/bin/sh\necho "curl $*" >> "%s"\ncat >> "%s"\n' "$t/chamadas" "$t/curl.stdin" > "$t/bin/curl"
printf 'ASPNETCORE_ENVIRONMENT=Staging\nBACKUP_PING_URL=https://hc.invalid/b\nBACKUP_DELETIONS_PING_URL=https://hc.invalid/d\nALERT_HEARTBEAT_URL=https://hc.invalid/a\n' > "$t/monitores"
while read -r script url; do
  for caso in produção staging; do
    : > "$t/chamadas"; : > "$t/curl.stdin"
    if [[ $caso == produção ]]; then novo; tira COMPOSE_PROJECT_NAME; grep _URL "$t/monitores" >> "$prod/.env"; alvo=$prod
    else cp "$t/monitores" "$stag/.env"; echo COMPOSE_PROJECT_NAME=limiar-prod >> "$stag/.env"; alvo=$stag; fi
    out=$(cd "$t" && PATH="$t/bin:$PATH" "$alvo/$script" 2>&1 </dev/null); rc=$?
    ok "$script recusado ($caso): avisa $url/fail, fora da linha de comando" '
      [[ $rc == 2 && $(cat "$t/curl.stdin") == "url = \"$url/fail\"" ]] && ! grep -q hc.invalid "$t/chamadas" && ! grep -q "^docker" "$t/chamadas"'
  done
done <<'SCRIPTS'
backup/pg_dump.sh https://hc.invalid/b
backup/export-deletions.sh https://hc.invalid/d
monitor/integrity-watch.sh https://hc.invalid/a
SCRIPTS
: > "$t/chamadas"; : > "$t/curl.stdin"; out=$(cd "$t" && PATH="$t/bin:$PATH" "$stag/postgres/verify-roles.sh" 2>&1); rc=$?
ok "o que não é cron não avisa monitor nenhum" '[[ $rc == 2 && ! -s $t/curl.stdin ]]'

# SEC-R320-04: sem o arquivo da conferência, o monitor para (ele não usa `set -e`).
rm -f "${stag:?}/.env"; cp -R "$stag" "$t/sem-arquivo"; rm "$t/sem-arquivo/conferir-ambiente.sh"; : > "$t/chamadas"
out=$(cd "$t" && PATH="$t/bin:$PATH" ALERT_STATE_DIR="$t/estado-m" ALERT_LOG="$t/alertas-m" "$t/sem-arquivo/monitor/integrity-watch.sh" 2>&1 </dev/null); rc=$?
ok "monitor sem o conferir-ambiente.sh: sai 2 sem chamar docker nem curl" '[[ $rc == 2 && ! -s $t/chamadas && ! -e $t/estado-m ]]'

# SEC-R320-05: as mensagens de emergência passam pela conferência, e o roteiro da rota não grava arquivo vazio.
out=$(grep -rh "docker compose" "$here"/backup/*.sh "$here"/monitor/integrity-watch.sh --exclude='test-*' | grep -v '^ *#' |
  grep -v 'COMPOSE_CMD' | grep -v 'broken "' | sed 's|\./conferir-ambiente\.sh docker compose||g' | grep 'docker compose' || true); rc=0
ok "nenhuma mensagem manda rodar docker compose sem a conferência" '[[ -z $out ]]'
out=$(grep -E 'gerar-rota\.sh *> ' "$here/README.md"); rc=0
ok "todo gerar-rota.sh do README confere o arquivo antes de qualquer cp" '[[ -n $out && -z $(grep -v "test -s" <<<"$out") ]]'

(( fails == 0 )) && echo "Tudo ok." || { echo "$fails falha(s)"; exit 1; }
