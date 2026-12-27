#!/usr/bin/env bash
# Deploy automático do STAGING (D-240): o roteiro "Atualizar" do README, sem ninguém digitando. Quem chama é o GitHub Actions
# (.github/workflows/deploy-staging.yml), por uma chave SSH que só consegue rodar este arquivo, ou alguém à mão, como root:
#   ./deploy.sh <commit de 40 letras da main>
#
# Ordem: backup, código, imagens, drain, monitor, api parada, migração, api nova, conferência. Falhou antes de parar a api: a antiga
# segue no ar. Falhou depois: volta a imagem anterior (o banco fica como está; as migrações só acrescentam).
# Nunca libera a trava de restauração (03 §3.8.6) nem mexe no .env, na borda ou no site. Recusa produção.
# Só recebe um commit, e só aceita o que já está na main do GitHub.
# O log do Actions é PÚBLICO: para lá vão só as linhas do `diz`. Todo o resto (backup, migração, monitor, smoke) fica em
# /var/log/limiar-deploy.log, que só o root lê.
# Saída: 0 = no ar (ou já estava); 1 = falhou, a mensagem diz o que ficou no ar; 2 = pedido recusado, nada mudou.
set -uo pipefail

main() {
  # O pedido é texto de fora (a chave do Actions o repassa num argumento só): passa apenas um hash.
  local fase=inicio sha=${1:-}
  if [[ ${1:-} == --continuar ]]; then fase=continuar; sha=${2:-}; fi
  [[ $sha =~ ^[0-9a-f]{40}$ ]] || { echo "RECUSADO: o pedido tem de ser só um commit (40 letras)" >&2; exit 2; }
  cd "$(dirname "$(readlink -f "$0")")" || exit 2
  estado=${DEPLOY_STATE_DIR:-/var/lib/limiar-deploy}; registro=${DEPLOY_LOG:-/var/log/limiar-deploy.log}
  compose=(${COMPOSE_CMD:-docker compose})
  # Só o root lê a pasta: ela guarda log da api, com dado de mesa (SEC-R282-04). Fora do `if`: no 1º deploy depois desta mudança, a
  # fase de início ainda é a do script antigo. Sem `umask 077` no script inteiro: o `git merge` criaria arquivos que os
  # containers não leem.
  install -d -m 700 "$estado" || exit 2
  find "$estado" -maxdepth 1 -type f -name 'api-*.log' -mmin +43200 -delete   # cópia de log com mais de 30 dias

  if [[ $fase == inicio ]]; then
    # A conexão pode cair no meio, com a api parada: o deploy segue até o fim, e o log fica na VPS.
    trap '' HUP PIPE
    ( umask 077; : >> "$registro" ) || exit 2
    exec 3>&1 >> "$registro" 2>&1
    exec 8>"$estado/.trava"
    flock -n 8 || recusar "outro deploy está em andamento"
    preparar "$sha"
    exec ./deploy.sh --continuar "$sha"       # daqui em diante vale o script do commit novo; a trava (fd 8) segue
  fi
  trocar "$sha"
}

diz() { local l; l="$(date -u +%FT%TZ) deploy: $*"; echo "$l"; echo "$l" >&3; }
recusar() { diz "RECUSADO: $1"; exit 2; }
falhar() { diz "FALHOU: $1. Detalhe na VPS: $registro"; exit 1; }
env_get() { grep -E "^$1=" .env 2>/dev/null | tail -1 | cut -d= -f2- | tr -d "\"'\r"; }

preparar() {
  local sha=$1
  diz "pedido: $sha"
  [[ -f .env ]] || recusar "falta infra/.env"
  local ambiente; ambiente=$(env_get ASPNETCORE_ENVIRONMENT)
  [[ -z $ambiente || $ambiente == Staging ]] || recusar "este deploy é só do staging (ASPNETCORE_ENVIRONMENT=$ambiente)"
  # Nomes por extenso (SEC-R282-02): o git prefere uma tag com o mesmo nome de `main` ou de `origin/main`.
  git fetch -q --no-tags origin +refs/heads/main:refs/remotes/origin/main || falhar "git fetch; a api não foi tocada"
  git merge-base --is-ancestor "$sha" refs/remotes/origin/main 2>/dev/null || recusar "o commit não está na main"
  if [[ $(cat "$estado/no-ar" 2>/dev/null) == "$sha" ]]; then diz "este commit já está no ar"; exit 0; fi
  git merge-base --is-ancestor HEAD "$sha" || { diz "a VPS já tem um commit mais novo que esse: nada a fazer"; exit 0; }
  [[ -z $(git status --porcelain --untracked-files=no) ]] || recusar "há arquivo do repositório alterado à mão na VPS"

  # Antes do código novo (SEC-R259-01): o pg_dump.sh da main pode recusar o banco que ainda não migrou.
  diz "backup"
  # Com outro backup rodando (o diário), espera e faz o próprio dump; sem dump terminado, para aqui (SEC-R282-03).
  BACKUP_LOCK_WAIT=${DEPLOY_BACKUP_WAIT:-600} ./backup/pg_dump.sh || falhar "o backup não saiu; nada mudou"
  git merge -q --ff-only "$sha" || falhar "git merge; a api não foi tocada"
}

saudavel() { # espera a api responder ao healthcheck
  local i id
  for (( i = 0; i < ${DEPLOY_HEALTH_TRIES:-45}; i++ )); do
    id=$("${compose[@]}" ps -q api 2>/dev/null)
    [[ -n $id && $("${docker[@]}" inspect --format '{{.State.Health.Status}}' "$id" 2>/dev/null) == healthy ]] && return 0
    sleep "${DEPLOY_SLEEP:-2}"
  done
  return 1
}

voltar() { # motivo. A api nova não serviu: põe a anterior no ar e sai 1
  diz "FALHOU: $1. Voltando à versão anterior"
  "${compose[@]}" logs --no-color api > "$estado/api-falha.log" 2>&1; chmod 600 "$estado/api-falha.log"
  # A etiqueta também volta, senão o próximo `up` traria de novo a imagem ruim.
  if "${docker[@]}" tag limiar-api:antes limiar-api:local && "${compose[@]}" up -d api && saudavel; then
    diz "a versão anterior está no ar. Log da que falhou: $estado/api-falha.log. Em até 1 hora, corrija ou veja \"Voltar para a imagem anterior\" no README"
  else
    diz "ATENÇÃO: a versão anterior também não subiu. O STAGING ESTÁ FORA DO AR"
  fi
  exit 1
}

trocar() {
  local sha=$1 mesas i rc
  docker=(${DOCKER_CMD:-docker})
  # A api que está no ar, e não a etiqueta: num deploy que falhou no meio, a etiqueta já pode ser outra.
  local id atual=""; id=$("${compose[@]}" ps -q api 2>/dev/null)
  [[ -z $id ]] || atual=$("${docker[@]}" inspect --format '{{.Image}}' "$id")
  [[ -n $atual ]] || falhar "a api não está no ar; suba à mão antes do deploy automático"
  "${docker[@]}" tag "$atual" limiar-api:antes || falhar "não guardou a imagem atual; a api antiga segue no ar"

  diz "imagens"
  # Sem `--profile`: ele desligaria o COMPOSE_PROFILES=db do .env, e o migrate depende do postgres.
  "${compose[@]}" build api migrate || falhar "a imagem não montou; a api antiga segue no ar"

  diz "drain: sem assento novo, e as mesas fecham no fim da mão (até 5 min)"
  for (( i = 0; i < ${DEPLOY_DRAIN_TRIES:-15}; i++ )); do
    mesas=$("${compose[@]}" exec -T api wget -qO- --post-data= http://127.0.0.1:8080/admin/drain 2>/dev/null </dev/null | grep -oE '"tables":[0-9]+' | grep -oE '[0-9]+$')
    [[ -n $mesas ]] || { "${compose[@]}" restart api; falhar "o drain não respondeu; a api antiga foi reiniciada e segue no ar"; }
    (( mesas > 0 )) || break
    diz "mesas abertas: $mesas"; sleep "${DEPLOY_DRAIN_SLEEP:-20}"
  done

  rc=0; ./monitor/integrity-watch.sh --wait || rc=$?
  if (( rc != 0 )); then            # a troca apaga o log do container: fica uma cópia (tem dado de mesa, só root lê)
    ( umask 077; "${compose[@]}" logs --no-color api > "$estado/api-$(date -u +%Y%m%dT%H%M%SZ).log" 2>&1 )
    echo "o monitor saiu $rc; log da api guardado em $estado"
  fi
  diz "monitor conferido"           # igual com ou sem alerta: o log é público (SEC-R282-08)
  if (( rc > 1 )); then             # sem o log lido não se troca; reiniciar o mesmo container mantém o log e desfaz o drain
    "${compose[@]}" restart api
    falhar "a conferência antes da troca não terminou; a api antiga foi reiniciada e segue no ar"
  fi

  diz "troca"
  "${compose[@]}" stop api || voltar "a api não parou"
  "${compose[@]}" run --rm -T migrate </dev/null || voltar "a migração"
  "${compose[@]}" up -d api || voltar "a api nova não subiu"
  saudavel || voltar "a api nova não ficou saudável"
  ./postgres/verify-roles.sh || voltar "os papéis do banco"
  ./smoke.sh || voltar "o smoke"
  echo "$sha" > "$estado/no-ar"
  "${docker[@]}" image prune -f --filter label=com.docker.compose.project=limiar >/dev/null   # só as imagens velhas do Limiar
  diz "no ar: $sha"
}

main "$@"; exit
