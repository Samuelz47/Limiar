# A parte comum do deploy.sh (staging) e do deploy-producao.sh (M4-T46; 03 §7.1). Só define funções: nada roda aqui.
# Incluída por eles, já com o `cd` em infra/ feito. Quem inclui define:
#   rotulo      o nome que abre cada linha do andamento
#   fora_do_ar  o nome do ambiente na mensagem de queda ("O STAGING", "A PRODUÇÃO")
#   estado, registro   a pasta de estado e o log
# e usa o fd 3 como o terminal e o fd 1/2 como o log da VPS.
# Pode redefinir, depois de incluir: alerta_do_monitor (antes da troca) e depois_de_subir (versão no ar).

PRAZO_CONFIRMACAO=600 # segundos: sem resposta, recusa e solta a trava (P-809, SEC-R314-03)

diz() { local l; l="$(date -u +%FT%TZ) $rotulo: $*"; echo "$l"; echo "$l" >&3; }
recusar() { diz "RECUSADO: $1"; exit 2; }
falhar() { diz "FALHOU: $1. Detalhe na VPS: $registro"; exit 1; }
env_get() { grep -E "^$1=" .env 2>/dev/null | tail -1 | cut -d= -f2- | tr -d "\"'\r"; }

# Só o que se vê: texto de commit (e o motivo do --urgente) não pode redesenhar o terminal de quem aprova, nem esconder nada
# com caractere de controle, de direção do texto ou de largura zero (P-809, SEC-R314-04).
visiveis() { perl -CSD -pe 's/[^\n\t \p{L}\p{M}\p{N}\p{P}\p{S}]|\p{Default_Ignorable_Code_Point}//g'; }

# Enche CAMINHOS com o que o ci-backend olha naquele commit. A lista vem do próprio ci-backend.yml dele.
caminhos_do_ci() {
  local lista c
  # `top`: os scripts rodam dentro de infra/, e sem ele os caminhos valeriam a partir daqui.
  CAMINHOS=(':(top,glob).github/workflows/ci-backend.yml')   # conta sempre (SEC-R295-02)
  lista=$(git show "$1:.github/workflows/ci-backend.yml" | sed -n 's/^ *paths: \[\(.*\)\] *$/\1/p' | head -1 |
    grep -oE '"[^"]+"' | tr -d '"')
  [[ -n $lista ]] || recusar "não li a lista de caminhos do ci-backend.yml"
  while IFS= read -r c; do CAMINHOS+=(":(top,glob)$c"); done <<<"$lista"
}

# Os arquivos que o ci-backend olha estão, neste commit, iguais aos de um em que ele ficou verde na branch? Consulta pública,
# sem token na VPS. Sem resposta, recusa. `quantos`: o staging olha só o último verde; a produção, os 100 últimos, porque a
# versão aprovada costuma ser mais velha que o topo da branch.
conferir_ci() { # commit, branch, quantos
  local sha=$1 ramo=$2 quantos=$3 resposta testados testado rc ilegivel=0
  caminhos_do_ci "$sha"
  resposta=$(curl -q -fsS --max-time 30 -H 'Accept: application/vnd.github+json' \
    "https://api.github.com/repos/Samuelz47/Limiar/actions/workflows/ci-backend.yml/runs?branch=$ramo&event=push&status=success&per_page=$quantos") ||
    recusar "o GitHub não respondeu sobre o ci-backend; nada mudou"
  testados=$(grep -oE '"head_sha": *"[0-9a-f]{40}"' <<<"$resposta" | grep -oE '[0-9a-f]{40}')
  [[ -n $testados ]] || recusar "não há execução verde do ci-backend na $ramo"
  for testado in $testados; do
    rc=0
    git diff --quiet "$testado" "$sha" -- "${CAMINHOS[@]}" || rc=$?
    case $rc in
      0) diz "ci-backend verde em $testado"; return 0 ;;
      1) ;;
      *) ilegivel=$rc ;;
    esac
  done
  (( ilegivel == 0 )) || recusar "não consegui comparar com o último commit verde (git diff saiu $ilegivel)"
  recusar "o commit muda arquivos que o ci-backend ainda não aprovou (último verde: ${testados%%$'\n'*})"
}

# Da confirmação aceita em diante o deploy vai até o fim (SEC-R324-01): um Ctrl+C no drain deixava a api recusando assentos, e na
# conferência, a versão nova sem volta. Os scripts e os comandos deles ignoram INT, QUIT e TSTP, e o terminal deixa de gerá-los,
# porque o docker compose liga de volta o INT que herdou ignorado. Sem o `-ixon`, um Ctrl+S congelaria a tela e, com ela, o deploy
# (SEC-R327-01). Chamada de novo depois do `exec`, que perde o `trap EXIT`.
ate_o_fim() {
  trap '' INT QUIT TSTP
  [[ -t 0 ]] || return 0                       # a janela fechou: não há terminal para ajustar
  trap 'stty isig ixon 2>/dev/null' EXIT
  stty -isig -ixon 2>/dev/null
}

# Uma linha digitada no terminal, com prazo. Fora do prazo ou com o terminal fechado, devolve 1.
perguntar() { RESPOSTA=""; IFS= read -r -t "$PRAZO_CONFIRMACAO" RESPOSTA; }

confirmar() { # commit, texto antes do pedido. Mostra o que muda (só no terminal) e pede o começo do commit.
  local sha=$1 aviso=${2:-} base
  base=$(cat "$estado/no-ar" 2>/dev/null)
  git merge-base --is-ancestor "$base" "$sha" 2>/dev/null || base=$(git rev-parse HEAD)
  {
    printf '\nNo ar: %s\nNovo:  %s\n\nCommits:\n' "$base" "$sha"
    git log --oneline --no-decorate "$base..$sha"
    printf '\nArquivos:\n'
    git diff --stat "$base" "$sha"
    printf '\nMigrações novas:\n'
    git diff --name-only --diff-filter=A "$base" "$sha" -- ':(top,glob)backend/**/Migrations/*.cs' | grep -v '\.Designer\.cs$' || echo "(nenhuma)"
  } | visiveis >&3 || recusar "não consegui mostrar o que muda; nada mudou"
  printf '\n%sO código deste commit vai rodar como root. Para continuar, digite os 7 primeiros caracteres dele: ' "$aviso" >&3
  perguntar || recusar "sem resposta em $((PRAZO_CONFIRMACAO / 60)) min; nada mudou"
  [[ $RESPOSTA == "${sha:0:7}" ]] || recusar "a confirmação não confere; nada mudou"
  ate_o_fim
  printf 'Daqui em diante o deploy vai até o fim: Ctrl+C não cancela mais, e Ctrl+S não para a tela. Não feche a janela.\n' >&3
}

# Backup terminado e só então o código novo.
backup_e_codigo() { # commit
  # Antes do código novo (SEC-R259-01): o pg_dump.sh novo pode recusar o banco que ainda não migrou.
  diz "backup"
  # Com outro backup rodando (o diário), espera e faz o próprio dump; sem dump terminado, para aqui (SEC-R282-03).
  BACKUP_LOCK_WAIT=${DEPLOY_BACKUP_WAIT:-600} ./backup/pg_dump.sh || falhar "o backup não saiu; nada mudou"
  git merge -q --ff-only "$1" || falhar "git merge; a api não foi tocada"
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
    diz "ATENÇÃO: a versão anterior também não subiu. $fora_do_ar ESTÁ FORA DO AR"
  fi
  exit 1
}

# Só se quem inclui não definiu: a inclusão acontece depois das funções dele.
declare -F alerta_do_monitor >/dev/null || alerta_do_monitor() { :; }
declare -F depois_de_subir >/dev/null || depois_de_subir() { :; }

trocar() { # commit, já no código novo
  local sha=$1 mesas i rc
  compose=(${COMPOSE_CMD:-docker compose})
  docker=(${DOCKER_CMD:-docker})
  # A mesma etiqueta que o compose usa; a guardada fica ao lado dela (limiar-api:antes).
  imagem=$(env_get LIMIAR_API_IMAGE); imagem=${imagem:-limiar-api:local}
  [[ ${imagem##*/} == *:* ]] || imagem+=:latest
  antes=${imagem%:*}:antes
  projeto=$(env_get COMPOSE_PROJECT_NAME); projeto=${projeto:-limiar}
  # A api que está no ar, e não a etiqueta: num deploy que falhou no meio, a etiqueta já pode ser outra.
  local id atual=""; id=$("${compose[@]}" ps -q api 2>/dev/null)
  [[ -z $id ]] || atual=$("${docker[@]}" inspect --format '{{.Image}}' "$id")
  [[ -n $atual ]] || falhar "a api não está no ar; suba à mão antes"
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
  diz "monitor conferido"           # igual com ou sem alerta (SEC-R282-08): o alerta vai ao canal dele e ao log da VPS
  if (( rc > 1 )); then             # sem o log lido não se troca; reiniciar o mesmo container mantém o log e desfaz o drain
    "${compose[@]}" restart api
    falhar "a conferência antes da troca não terminou; a api antiga foi reiniciada e segue no ar"
  fi
  (( rc == 0 )) || alerta_do_monitor "$sha"

  diz "troca"
  "${compose[@]}" stop api || voltar "a api não parou"
  "${compose[@]}" run --rm -T migrate </dev/null || voltar "a migração"
  "${compose[@]}" up -d api || voltar "a api nova não subiu"
  saudavel || voltar "a api nova não ficou saudável"
  ./postgres/verify-roles.sh || voltar "os papéis do banco"
  ./smoke.sh || voltar "o smoke"
  echo "$sha" > "$estado/no-ar"
  # Todo commit que ficou no ar: é o que o deploy-producao.sh lê, no staging, para saber o que rodou lá.
  echo "$sha" >> "$estado/no-ar-historico"
  "${docker[@]}" image prune -f --filter "label=com.docker.compose.project=$projeto" >/dev/null   # só as imagens velhas deste projeto
  diz "no ar: $sha"
  depois_de_subir "$sha"
}
