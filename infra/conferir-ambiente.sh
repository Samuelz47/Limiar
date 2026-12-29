#!/usr/bin/env bash
# Conferência do ambiente (M4-T45, SEC-R308-03; 03 §7.1, "Linha esquecida"). Staging e produção moram na mesma VPS: uma linha
# esquecida no .env da produção faria o compose usar o projeto, a imagem ou o BANCO do staging, sem erro nenhum.
#
# Dentro dos scripts, logo depois do `cd` para infra/ e antes de ler qualquer variável:
#   . ./conferir-ambiente.sh; conferir_ambiente            # nos de backup e de exclusões: conferir_ambiente backup <MONITOR>
#   <MONITOR> = nome da variável do .env com o monitor do cron: a recusa avisa o /fail dele (SEC-R320-03)
# À mão, na produção, todo comando do compose passa por aqui, porque um script separado não limpa o terminal de quem o chamou:
#   ./conferir-ambiente.sh                                 # só confere
#   ./conferir-ambiente.sh docker compose up -d api        # confere e roda o comando com o ambiente limpo
#
# É produção quando o .env diz Production ou quando o clone se chama limiar-prod: assim a falta da própria linha do ambiente também é vista.
# Na produção: descarta as variáveis do terminal (só passam as da lista `limpar_terminal`), exige cada linha do .env com valor
# diferente do staging e confere o resultado do `docker compose config`, que tem segredos e NUNCA é mostrado. Com o .env do staging
# ao lado, segredos, monitores e bot também não podem se repetir (SEC-R320-02).
# No staging: descarta do terminal o que o docker-compose.yml lê e as variáveis de backup, alerta e deploy, e recusa no .env nome,
# pasta, endereço ou remoto da produção (SEC-R320-01). .env sem ambiente, ou com nome desconhecido, é recusado.
# Saída: 2 = recusado, com uma linha para cada problema (nome da variável, nunca o valor).

_ca_pasta=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)
_ca_erros=0

_ca_erro() { printf '%s conferir-ambiente: RECUSADO: %s\n' "$(date -u +%FT%TZ)" "$1" >&2; _ca_erros=$((_ca_erros + 1)); }
# Valor cru: aspas, espaço e CR aparecem, e quem valida os recusa. A última linha vence, como no compose.
_ca_cru() { [[ -f $1 ]] && grep -E "^$2=" "$1" | tail -1 | cut -d= -f2- || true; }
_ca_limpo() { _ca_cru "$1" "$2" | tr -d "\"'\r"; }
# Valor solto, para ACHAR repetição entre os ambientes: lê também o que o compose aceita (`export`, espaço, aspas, comentário).
_ca_solto() { # arquivo, nome
  [[ -f $1 ]] || return 0
  grep -E "^[[:space:]]*(export[[:space:]]+)?$2[[:space:]]*[=:]" "$1" 2>/dev/null | tail -1 | tr -d '\r' |
    sed -E 's/^[^=:]*[=:][[:space:]]*//' |   # à parte: o `t` de baixo pula quando qualquer troca anterior valeu
    sed -E -e 's/^"([^"]*)".*$/\1/' -e t -e "s/^'([^']*)'.*\$/\1/" -e t -e 's/[[:space:]]+#.*$//' -e 's/[[:space:]]+$//' || true
}
# Imagem sem etiqueta, sem digest (`@sha256:…`, SEC-R327-04) e sem o que o Docker Hub acrescenta: docker.io/library/x é a x (SEC-R320-07).
_ca_repo() {
  local r=${1%%@*}
  [[ ${r##*/} != *:* ]] || r=${r%:*}
  r=${r#docker.io/}; r=${r#index.docker.io/}; r=${r#registry-1.docker.io/}
  echo "${r#library/}"
}
_ca_real() { readlink -m -- "$1" 2>/dev/null || printf '%s\n' "$1"; }   # o caminho de verdade, com os links seguidos
# 0 = os dois valores apontam para o mesmo lugar. Vazio não aponta para nada.
_ca_mesmo() { # tipo, um, outro
  local a=$2 b=$3
  [[ -n $a && -n $b ]] || return 1
  case $1 in
    imagem) [[ $(_ca_repo "$a") == "$(_ca_repo "$b")" ]] ;;
    remoto | bot) [[ ${a%%:*} == "${b%%:*}" ]] ;;
    url) [[ ${a%/} == "${b%/}" ]] ;;
    # Uma pasta dentro da outra também não: a limpeza de um ambiente alcançaria o outro.
    caminho) a=$(_ca_real "$a"); b=$(_ca_real "$b"); [[ $a/ == "${b%/}"/* || $b/ == "${a%/}"/* ]] ;;
    *) [[ $a == "$b" ]] ;;
  esac
}

ambiente_do_env() { _ca_limpo "$_ca_pasta/.env" ASPNETCORE_ENVIRONMENT; }
pasta_de_producao() { [[ $(basename "$(dirname "$_ca_pasta")") == limiar-prod ]]; }

# Produção: some do terminal tudo o que não está nesta lista. É lista do que passa, e não do que sai, para uma variável nova do
# compose já nascer descartada.
limpar_terminal() {
  local v
  for v in $(compgen -e); do
    case $v in
      PATH | HOME | USER | LOGNAME | SHELL | SHLVL | PWD | OLDPWD | TERM | LANG | LANGUAGE | LC_* | TZ | TMPDIR | SSH_* | _) ;;
      RCLONE_*) ;;                         # os scripts de backup recusam as que mudam o destino
      ACCESS_TOKEN | CACERT | RESOLVE) ;;  # smoke.sh
      BACKUP_LOCK_WAIT) ;;                 # quem atualiza a versão manda esperar o backup em andamento
      *) unset "$v" 2>/dev/null || true ;;
    esac
  done
}

# Staging: um COMPOSE_PROJECT_NAME esquecido no terminal o levaria para o projeto da produção.
_ca_limpar_compose() {
  local v
  for v in COMPOSE_PROJECT_NAME COMPOSE_FILE COMPOSE_PROFILES COMPOSE_ENV_FILES COMPOSE_DISABLE_ENV_FILE COMPOSE_PATH_SEPARATOR \
    $(sed -n -e 's/^ *\([A-Za-z_][A-Za-z0-9_]*\): *$/\1/p' "$_ca_pasta/docker-compose.yml" | grep __ || true) \
    $(grep -oE '\$\{[A-Za-z_][A-Za-z0-9_]*' "$_ca_pasta/docker-compose.yml" | cut -c3- | sort -u); do
    unset "$v" 2>/dev/null || true
  done
}

# Os valores do staging: o padrão daqui e, se o clone dele está ao lado (/srv/limiar), o que o .env dele diz. Lido só como texto.
_ca_do_staging() { # nome, padrão
  echo "$2"
  _ca_solto "$_ca_pasta/../../limiar/infra/.env" "$1"
}

_ca_exige() { # nome, formato, valor do staging, tipo (igual | imagem | caminho | remoto)
  local nome=$1 v s tipo=${4:-igual}
  v=$(_ca_cru "$_ca_pasta/.env" "$nome")
  [[ -n $v ]] || { _ca_erro "falta $nome no infra/.env"; return 0; }
  [[ $v =~ $2 ]] || { _ca_erro "$nome fora do formato esperado (sem aspas, espaço nem comentário na linha)"; return 0; }
  while IFS= read -r s; do
    ! _ca_mesmo "$tipo" "$v" "$s" || { _ca_erro "$nome é o do staging"; return 0; }
  done <<<"$(_ca_do_staging "$nome" "$3")"
}

# Segredos, monitores e bot: com o .env do staging ao lado, nenhum pode se repetir (SEC-R320-02; 03 §7.1). Só o nome é mostrado.
_ca_conferir_segredos() {
  local f=$_ca_pasta/../../limiar/infra/.env nome outro v
  [[ -f $f ]] || return 0
  for nome in JWT_KEY PLAYER_DIRECTORY_SECRET DEVICE_PEPPER POSTGRES_PASSWORD LIMIAR_OWNER_PASSWORD LIMIAR_APP_PASSWORD \
    GOOGLE_WEB_CLIENT_SECRET GOOGLE_PURCHASES_SERVICE_ACCOUNT APPLE_PURCHASES_PRIVATE_KEY; do
    ! _ca_mesmo igual "$(_ca_solto "$_ca_pasta/.env" $nome)" "$(_ca_solto "$f" $nome)" || _ca_erro "$nome é o do staging"
  done
  for nome in BACKUP_PING_URL BACKUP_DELETIONS_PING_URL ALERT_HEARTBEAT_URL; do
    v=$(_ca_solto "$_ca_pasta/.env" $nome)
    for outro in BACKUP_PING_URL BACKUP_DELETIONS_PING_URL ALERT_HEARTBEAT_URL; do
      ! _ca_mesmo url "$v" "$(_ca_solto "$f" $outro)" || { _ca_erro "$nome é um monitor do staging"; break; }
    done
  done
  # Token novo do mesmo bot também não serve: o que vem antes do `:` é o bot.
  ! _ca_mesmo bot "$(_ca_solto "$_ca_pasta/.env" TELEGRAM_BOT_TOKEN)" "$(_ca_solto "$f" TELEGRAM_BOT_TOKEN)" ||
    _ca_erro "TELEGRAM_BOT_TOKEN é do bot do staging"
}

# Staging: nada daqui pode ser o da produção (SEC-R320-01, SEC-R324-05). Os dela: os do modelo (.env.producao.example, que o
# test-conferir-ambiente.sh compara com esta lista) e, se o clone dela está ao lado, os do .env dele. Linha que falta vale o
# padrão do staging, e não é conferida.
# Se o valor no .env da produção é o do staging por padrão (a última coluna), o erro é dela, e quem recusa é a conferência dela
# (_ca_conferir_env, com a mesma comparação): recusar aqui pararia o staging por um engano no outro arquivo (SEC-R327-02).
_ca_conferir_staging() {
  local f=$_ca_pasta/../../limiar-prod/infra/.env nome tipo padrao daqui v s
  while read -r nome tipo padrao daqui; do
    v=$(_ca_solto "$_ca_pasta/.env" "$nome")
    [[ -n $v ]] || continue
    # O compose trocaria `${P}` pelo valor de outra linha, que esta comparação não vê (SEC-R327-04).
    [[ $v != *'$'* ]] || { _ca_erro "$nome usa \$: escreva o valor por extenso"; continue; }
    s=$(_ca_solto "$f" "$nome")
    if _ca_mesmo "$tipo" "$v" "$padrao"; then _ca_erro "$nome é o da produção"
    elif _ca_mesmo "$tipo" "$v" "$s" && ! _ca_mesmo "$tipo" "$s" "$daqui"; then _ca_erro "$nome é o da produção"; fi
    [[ $nome != *_IP* || $v != 10.89.20.* ]] || _ca_erro "$nome está na sub-rede da produção (10.89.20.0/24)"
  done <<'DA_PRODUCAO'
LIMIAR_DOMAIN igual api.limiar.mastsoft.tech staging.limiar.mastsoft.tech
COMPOSE_PROJECT_NAME igual limiar-prod limiar
LIMIAR_API_IMAGE imagem limiar-prod-api:local limiar-api:local
LIMIAR_MIGRATE_IMAGE imagem limiar-prod-migrate:local limiar-migrate:local
LIMIAR_EDGE_NETWORK igual edge-limiar-prod edge-limiar
LIMIAR_API_ALIAS igual limiar-prod-api limiar-api
PROXY_IP igual 10.89.20.2 10.89.10.2
API_EDGE_IP igual 10.89.20.10 10.89.10.10
BACKUP_DIR caminho /var/backups/limiar-prod /var/backups/limiar
ALERT_STATE_DIR caminho /var/lib/limiar-prod-monitor /var/lib/limiar-monitor
ALERT_LOG caminho /var/log/limiar-prod-integrity.alerts /var/log/limiar-integrity.alerts
DEPLOY_STATE_DIR caminho /var/lib/limiar-prod-deploy /var/lib/limiar-deploy
DEPLOY_LOG caminho /var/log/limiar-prod-deploy.log /var/log/limiar-deploy.log
BACKUP_RCLONE_REMOTE remoto limiar-prod-crypt:dumps limiar-crypt:dumps
DA_PRODUCAO
}

# Staging: a variável de outro ambiente que ficou no terminal mandaria o dump, o alerta ou o registro para o lugar errado. Vale o
# .env. Passa só o BACKUP_LOCK_WAIT, com que o deploy manda esperar o backup em andamento.
_ca_limpar_scripts() {
  local v
  for v in $(compgen -e); do
    case $v in
      BACKUP_LOCK_WAIT) ;;
      BACKUP_* | ALERT_* | DEPLOY_STATE_DIR | DEPLOY_LOG) unset "$v" 2>/dev/null || true ;;
    esac
  done
}

_ca_conferir_env() { # [backup]
  local ip='^([0-9]{1,3}\.){3}[0-9]{1,3}$' imagem='^[a-z0-9][a-z0-9._/-]*:[A-Za-z0-9_][A-Za-z0-9._-]*$' nome='^[a-z0-9][a-z0-9_-]*$'
  local caminho='^(/[A-Za-z0-9_-][A-Za-z0-9._-]*)+$' v
  [[ -f $_ca_pasta/.env ]] || { _ca_erro "falta o infra/.env"; return 0; }
  _ca_exige ASPNETCORE_ENVIRONMENT '^Production$' Staging
  _ca_exige LIMIAR_DOMAIN '^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$' staging.limiar.mastsoft.tech
  _ca_exige COMPOSE_PROJECT_NAME "$nome" limiar
  [[ $(_ca_cru "$_ca_pasta/.env" COMPOSE_PROJECT_NAME) != limiar-site ]] || _ca_erro "COMPOSE_PROJECT_NAME é o do site"
  _ca_exige LIMIAR_API_IMAGE "$imagem" limiar-api:local imagem
  _ca_exige LIMIAR_MIGRATE_IMAGE "$imagem" limiar-migrate:local imagem
  _ca_exige LIMIAR_EDGE_NETWORK "$nome" edge-limiar
  _ca_exige LIMIAR_API_ALIAS "$nome" limiar-api
  _ca_exige PROXY_IP "$ip" 10.89.10.2
  _ca_exige API_EDGE_IP "$ip" 10.89.10.10
  for v in PROXY_IP API_EDGE_IP; do
    [[ $(_ca_cru "$_ca_pasta/.env" $v) != 10.89.10.* ]] || _ca_erro "$v está na sub-rede do staging (10.89.10.0/24)"
  done
  v=$(_ca_cru "$_ca_pasta/.env" PROXY_IP)
  [[ -z $v || $v != "$(_ca_cru "$_ca_pasta/.env" API_EDGE_IP)" ]] || _ca_erro "PROXY_IP e API_EDGE_IP são o mesmo endereço"
  _ca_exige BACKUP_DIR "$caminho" /var/backups/limiar caminho
  _ca_exige ALERT_STATE_DIR "$caminho" /var/lib/limiar-monitor caminho
  _ca_exige ALERT_LOG "$caminho" /var/log/limiar-integrity.alerts caminho
  _ca_exige DEPLOY_STATE_DIR "$caminho" /var/lib/limiar-deploy caminho
  _ca_exige DEPLOY_LOG "$caminho" /var/log/limiar-deploy.log caminho
  # Nasce na M4-T48: só os scripts que mandam cópia para fora o exigem. Se já existe, nunca pode ser o do staging.
  if [[ ${1:-} == backup || -n $(_ca_cru "$_ca_pasta/.env" BACKUP_RCLONE_REMOTE) ]]; then
    _ca_exige BACKUP_RCLONE_REMOTE '^[A-Za-z0-9_][A-Za-z0-9_-]*:' limiar-crypt:dumps remoto
  fi
  _ca_conferir_segredos
}

# YAML do `docker compose config` → uma linha `caminho=valor` por chave, `caminho[]=valor` por item de lista.
_ca_achatar() {
  awk '{
    match($0, /^ */); r = RLENGTH; l = substr($0, r + 1)
    item = (l ~ /^- /)
    while (n > 0 && (item ? rec[n] > r : rec[n] >= r)) n--
    pai = n ? cam[n] : ""
    if (item) { v = substr(l, 3); k = pai "[]" }
    else if (match(l, /^[A-Za-z0-9_.\/-]+:( |$)/)) {
      k = substr(l, 1, RLENGTH); sub(/: ?$/, "", k); v = substr(l, RLENGTH + 1)
      k = (pai == "" ? "" : pai ".") k; n++; rec[n] = r; cam[n] = k
    } else next
    if (v ~ /^".*"$/ || v ~ /^\047.*\047$/) v = substr(v, 2, length(v) - 2)
    print k "=" v
  }'
}

_ca_conferir_config() {
  local tudo projeto
  # Todos os perfis: sem isto o postgres e o migrate não aparecem. O erro do compose pode citar um pedaço de segredo: não é mostrado.
  tudo=$(cd "$_ca_pasta" && timeout -k 2 30 docker compose --profile '*' config 2>/dev/null </dev/null) ||
    { _ca_erro "o docker compose não aceitou o infra/.env. Veja o motivo com: docker compose config -q"; return 0; }
  tudo=$(_ca_achatar <<<"$tudo")
  projeto=$(_ca_cru "$_ca_pasta/.env" COMPOSE_PROJECT_NAME)
  _ca_igual() { # o que é, caminho, valor esperado. Compara todas as linhas do caminho: um alias a mais também recusa.
    [[ $(awk -v k="$2=" 'index($0, k) == 1 { print substr($0, length(k) + 1) }' <<<"$tudo") == "$3" ]] ||
      _ca_erro "no resultado do docker compose config, $1 não é o que o infra/.env diz (ou o que a produção exige)"
  }
  _ca_igual "o projeto" name "$projeto"
  _ca_igual "o volume do banco" volumes.pgdata.name "${projeto}_pgdata"
  _ca_igual "a rede interna" networks.internal.name "${projeto}_internal"
  _ca_igual "o ambiente" services.api.environment.ASPNETCORE_ENVIRONMENT Production
  _ca_igual "TESTER_TOKENS_ENABLED (tem de ser false)" services.api.environment.Auth__TesterTokens__Enabled false
  _ca_igual "a imagem da api" services.api.image "$(_ca_cru "$_ca_pasta/.env" LIMIAR_API_IMAGE)"
  _ca_igual "a imagem do migrate" services.migrate.image "$(_ca_cru "$_ca_pasta/.env" LIMIAR_MIGRATE_IMAGE)"
  _ca_igual "a rede da borda" networks.edge.name "$(_ca_cru "$_ca_pasta/.env" LIMIAR_EDGE_NETWORK)"
  _ca_igual "o alias da api" "services.api.networks.edge.aliases[]" "$(_ca_cru "$_ca_pasta/.env" LIMIAR_API_ALIAS)"
  _ca_igual "o IP da api" services.api.networks.edge.ipv4_address "$(_ca_cru "$_ca_pasta/.env" API_EDGE_IP)"
  _ca_igual "o IP da borda" services.api.environment.ForwardedHeaders__KnownProxies__0 "$(_ca_cru "$_ca_pasta/.env" PROXY_IP)"
}

# A recusa não pode ser calada para um cron (SEC-R320-03): avisa o /fail do monitor dele, lido só do .env. O endereço vai ao curl
# pelo stdin, fora da linha de comando.
_ca_recusar() { # [nome da variável do monitor]
  local url=""
  [[ -z ${1:-} ]] || url=$(_ca_solto "$_ca_pasta/.env" "$1")
  [[ -z $url ]] || curl -q -fsS -m 10 -o /dev/null -K - <<<"url = \"${url%/}/fail\"" >/dev/null 2>&1 || true
  exit 2
}

conferir_ambiente() { # [backup] [monitor]
  set +x # o `bash -x` de um diagnóstico escreveria o resultado do compose, com os segredos (SEC-R320-06)
  _ca_erros=0
  if ! pasta_de_producao; then
    # Sem .env (máquina de desenvolvimento, testes) não há ambiente a confundir: o próprio compose recusa subir.
    [[ -f $_ca_pasta/.env ]] || return 0
    case $(ambiente_do_env) in
      Staging | Development)
        _ca_limpar_compose
        [[ $(ambiente_do_env) != Staging ]] || _ca_limpar_scripts
        _ca_conferir_staging
        (( _ca_erros == 0 )) || _ca_recusar "${2:-}"
        return 0 ;;
      Production) ;;
      "") _ca_erro "falta ASPNETCORE_ENVIRONMENT no infra/.env (Staging ou Production)"; _ca_recusar "${2:-}" ;;
      *) _ca_erro "ASPNETCORE_ENVIRONMENT desconhecido no infra/.env: os nomes são Staging e Production"; _ca_recusar "${2:-}" ;;
    esac
  fi
  limpar_terminal
  _ca_conferir_env "${1:-}"
  (( _ca_erros )) || _ca_conferir_config
  (( _ca_erros == 0 )) || _ca_recusar "${2:-}"
}

if [[ ${BASH_SOURCE[0]} == "$0" ]]; then
  set -euo pipefail
  cd "$_ca_pasta"
  conferir_ambiente
  (( $# == 0 )) || exec "$@"
  amb=$(ambiente_do_env)
  [[ $amb == Production ]] && echo "ok: ambiente de produção conferido" || echo "ok: ${amb:-sem .env}. A conferência da produção não se aplica aqui"
fi
