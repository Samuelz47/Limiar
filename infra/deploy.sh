#!/usr/bin/env bash
# Deploy do STAGING (D-240). Dois modos (03 §7.1):
#   - pelo GitHub Actions (.github/workflows/deploy-staging.yml), por uma chave SSH que só consegue rodar este arquivo;
#   - à mão, num terminal, como root: confere o ci-backend pela consulta pública do GitHub (sem token), mostra o que muda e
#     pede confirmação.
#   ./deploy.sh <commit de 40 letras da staging>
#
# Ordem: backup, código, imagens, drain, monitor, api parada, migração, api nova, conferência. Falhou antes de parar a api: a antiga
# segue no ar. Falhou depois: volta a imagem anterior (o banco fica como está; as migrações só acrescentam).
# Nunca libera a trava de restauração (03 §3.8.6) nem mexe no .env, na borda ou no site. Só roda com `Staging` ESCRITO no .env: vazio,
# produção ou o clone da produção são recusados (SEC-R308-03). Projeto e imagem saem do .env, então a limpeza não alcança outro Limiar.
# Só recebe um commit, e só aceita o que já está na staging do GitHub.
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
  # Antes de tocar em qualquer pasta: na produção, as de estado e de log padrão são as do staging.
  . ./conferir-ambiente.sh || exit 2
  local motivo; motivo=$(nao_e_staging)
  if [[ -n $motivo && $fase == inicio ]]; then echo "RECUSADO: $motivo" >&2; exit 2; fi
  # Aqui só se chega com o script antigo tendo aceitado o .env: o código já é o novo, os containers ainda não.
  [[ -z $motivo ]] || falhar "$motivo; a api antiga segue no ar"
  conferir_ambiente                    # descarta do terminal o que o compose lê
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

nao_e_staging() { # escreve o motivo da recusa; nada = é staging
  local ambiente; ambiente=$(ambiente_do_env)
  if pasta_de_producao; then echo "este deploy é só do staging, e esta é a pasta da produção"
  elif [[ ! -f .env ]]; then echo "falta infra/.env"
  elif [[ -z $ambiente ]]; then echo "falta a linha ASPNETCORE_ENVIRONMENT=Staging no infra/.env"
  elif [[ $ambiente != Staging ]]; then echo "este deploy é só do staging (ASPNETCORE_ENVIRONMENT não é Staging)"
  fi
}

preparar() {
  local sha=$1
  diz "pedido: $sha"
  # Nomes por extenso (SEC-R282-02): o git prefere uma tag com o mesmo nome de `staging` ou de `origin/staging`.
  git fetch -q --no-tags origin +refs/heads/staging:refs/remotes/origin/staging || falhar "git fetch; a api não foi tocada"
  git merge-base --is-ancestor "$sha" refs/remotes/origin/staging 2>/dev/null || recusar "o commit não está na staging"
  if [[ $(cat "$estado/no-ar" 2>/dev/null) == "$sha" ]]; then diz "este commit já está no ar"; exit 0; fi
  git merge-base --is-ancestor HEAD "$sha" || { diz "a VPS já tem um commit mais novo que esse: nada a fazer"; exit 0; }
  [[ -z $(git status --porcelain --untracked-files=no) ]] || recusar "há arquivo do repositório alterado à mão na VPS"
  # Com alguém no terminal não há Actions para conferir o CI nem registro do que sobe: o script faz os dois.
  [[ ! -t 0 ]] || { conferir_ci "$sha"; confirmar "$sha"; }

  # Antes do código novo (SEC-R259-01): o pg_dump.sh novo pode recusar o banco que ainda não migrou.
  diz "backup"
  # Com outro backup rodando (o diário), espera e faz o próprio dump; sem dump terminado, para aqui (SEC-R282-03).
  BACKUP_LOCK_WAIT=${DEPLOY_BACKUP_WAIT:-600} ./backup/pg_dump.sh || falhar "o backup não saiu; nada mudou"
  git merge -q --ff-only "$sha" || falhar "git merge; a api não foi tocada"
}

# Mesma pergunta do botão (conferir-ci.sh): os arquivos que o ci-backend olha estão, neste commit, iguais aos do último em
# que ele ficou verde na staging? Consulta pública, sem token na VPS. Sem resposta, recusa.
conferir_ci() {
  local sha=$1 lista c resposta testado rc=0
  # `top`: o script roda dentro de infra/, e sem ele os caminhos valeriam a partir daqui.
  local -a caminhos=(':(top,glob).github/workflows/ci-backend.yml')   # conta sempre (SEC-R295-02)
  lista=$(git show "$sha:.github/workflows/ci-backend.yml" | sed -n 's/^ *paths: \[\(.*\)\] *$/\1/p' | head -1 |
    grep -oE '"[^"]+"' | tr -d '"')
  [[ -n $lista ]] || recusar "não li a lista de caminhos do ci-backend.yml"
  while IFS= read -r c; do caminhos+=(":(top,glob)$c"); done <<<"$lista"
  resposta=$(curl -q -fsS --max-time 30 -H 'Accept: application/vnd.github+json' \
    'https://api.github.com/repos/Samuelz47/Limiar/actions/workflows/ci-backend.yml/runs?branch=staging&event=push&status=success&per_page=1') ||
    recusar "o GitHub não respondeu sobre o ci-backend; nada mudou"
  testado=$(grep -oE '"head_sha": *"[0-9a-f]{40}"' <<<"$resposta" | head -1 | grep -oE '[0-9a-f]{40}')
  [[ -n $testado ]] || recusar "não há execução verde do ci-backend na staging"
  git diff --quiet "$testado" "$sha" -- "${caminhos[@]}" || rc=$?
  case $rc in
    0) diz "ci-backend verde em $testado" ;;
    1) recusar "o commit muda arquivos que o ci-backend ainda não aprovou (último verde: $testado)" ;;
    *) recusar "não consegui comparar com o último commit verde (git diff saiu $rc)" ;;
  esac
}

confirmar() { # mostra o que muda (só no terminal) e pede o começo do commit
  local sha=$1 base resposta=""
  base=$(cat "$estado/no-ar" 2>/dev/null)
  git merge-base --is-ancestor "$base" "$sha" 2>/dev/null || base=$(git rev-parse HEAD)
  # Sem caracteres de controle: texto de commit não pode redesenhar o terminal de quem está aprovando.
  {
    printf '\nNo ar: %s\nNovo:  %s\n\nCommits:\n' "$base" "$sha"
    git log --oneline --no-decorate "$base..$sha"
    printf '\nArquivos:\n'
    git diff --stat "$base" "$sha"
    printf '\nMigrações novas:\n'
    git diff --name-only --diff-filter=A "$base" "$sha" -- ':(top,glob)backend/**/Migrations/*.cs' | grep -v '\.Designer\.cs$' || echo "(nenhuma)"
  } | LC_ALL=C tr -d '\000-\010\013-\037\177' >&3
  printf '\nO código deste commit vai rodar como root. Para continuar, digite os 7 primeiros caracteres dele: ' >&3
  IFS= read -r resposta
  [[ $resposta == "${sha:0:7}" ]] || recusar "a confirmação não confere; nada mudou"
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
  if "${docker[@]}" tag "$antes" "$imagem" && "${compose[@]}" up -d api && saudavel; then
    diz "a versão anterior está no ar. Log da que falhou: $estado/api-falha.log. Em até 1 hora, corrija ou veja \"Voltar para a imagem anterior\" no README"
  else
    diz "ATENÇÃO: a versão anterior também não subiu. O STAGING ESTÁ FORA DO AR"
  fi
  exit 1
}

trocar() {
  local sha=$1 mesas i rc
  docker=(${DOCKER_CMD:-docker})
  # A mesma etiqueta que o compose usa; a guardada fica ao lado dela (limiar-api:antes).
  imagem=$(env_get LIMIAR_API_IMAGE); imagem=${imagem:-limiar-api:local}
  [[ ${imagem##*/} == *:* ]] || imagem+=:latest
  antes=${imagem%:*}:antes
  projeto=$(env_get COMPOSE_PROJECT_NAME); projeto=${projeto:-limiar}
  # A api que está no ar, e não a etiqueta: num deploy que falhou no meio, a etiqueta já pode ser outra.
  local id atual=""; id=$("${compose[@]}" ps -q api 2>/dev/null)
  [[ -z $id ]] || atual=$("${docker[@]}" inspect --format '{{.Image}}' "$id")
  [[ -n $atual ]] || falhar "a api não está no ar; suba à mão antes do deploy automático"
  "${docker[@]}" tag "$atual" "$antes" || falhar "não guardou a imagem atual; a api antiga segue no ar"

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
  "${docker[@]}" image prune -f --filter "label=com.docker.compose.project=$projeto" >/dev/null   # só as imagens velhas deste projeto
  diz "no ar: $sha"
}

main "$@"; exit
