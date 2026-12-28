#!/usr/bin/env bash
# Conferência do ambiente (M4-T45, SEC-R308-03; 03 §7.1, "Linha esquecida"). Staging e produção moram na mesma VPS: uma linha
# esquecida no .env da produção faria o compose usar o projeto, a imagem ou o BANCO do staging, sem erro nenhum.
#
# Dentro dos scripts, logo depois do `cd` para infra/ e antes de ler qualquer variável:
#   . ./conferir-ambiente.sh; conferir_ambiente            # nos de backup e de exclusões: conferir_ambiente backup
# À mão, na produção, todo comando do compose passa por aqui, porque um script separado não limpa o terminal de quem o chamou:
#   ./conferir-ambiente.sh                                 # só confere
#   ./conferir-ambiente.sh docker compose up -d api        # confere e roda o comando com o ambiente limpo
#
# É produção quando o .env diz Production ou quando o clone se chama limiar-prod: assim a falta da própria linha do ambiente também é vista.
# Na produção: descarta as variáveis do terminal (só passam as da lista `limpar_terminal`), exige cada linha do .env com valor
# diferente do staging e confere o resultado do `docker compose config`, que tem segredos e NUNCA é mostrado.
# No staging: só descarta do terminal o que o docker-compose.yml lê. .env sem ambiente, ou com nome desconhecido, é recusado.
# Saída: 2 = recusado, com uma linha para cada problema (nome da variável, nunca o valor).

_ca_pasta=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)
_ca_erros=0

_ca_erro() { printf '%s conferir-ambiente: RECUSADO: %s\n' "$(date -u +%FT%TZ)" "$1" >&2; _ca_erros=$((_ca_erros + 1)); }
# Valor cru: aspas, espaço e CR aparecem, e quem valida os recusa. A última linha vence, como no compose.
_ca_cru() { [[ -f $1 ]] && grep -E "^$2=" "$1" | tail -1 | cut -d= -f2- || true; }
_ca_limpo() { _ca_cru "$1" "$2" | tr -d "\"'\r"; }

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
  _ca_limpo "$_ca_pasta/../../limiar/infra/.env" "$1"
}

_ca_exige() { # nome, formato, valor do staging, tipo (igual | imagem | caminho | remoto)
  local nome=$1 v s tipo=${4:-igual}
  v=$(_ca_cru "$_ca_pasta/.env" "$nome")
  [[ -n $v ]] || { _ca_erro "falta $nome no infra/.env"; return 0; }
  [[ $v =~ $2 ]] || { _ca_erro "$nome fora do formato esperado (sem aspas, espaço nem comentário na linha)"; return 0; }
  while IFS= read -r s; do
    [[ -n $s ]] || continue
    case $tipo in
      imagem) [[ ${v%:*} != "${s%:*}" ]] ;;
      remoto) [[ ${v%%:*} != "${s%%:*}" ]] ;;
      # Uma pasta dentro da outra também não: a limpeza de um ambiente alcançaria o outro.
      caminho) s=${s%/}; [[ $v/ != "$s"/* && $s/ != "$v"/* && ! $v -ef $s ]] ;;
      *) [[ $v != "$s" ]] ;;
    esac || { _ca_erro "$nome é o do staging"; return 0; }
  done <<<"$(_ca_do_staging "$nome" "$3")"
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

conferir_ambiente() { # [backup]
  if ! pasta_de_producao; then
    # Sem .env (máquina de desenvolvimento, testes) não há ambiente a confundir: o próprio compose recusa subir.
    [[ -f $_ca_pasta/.env ]] || return 0
    case $(ambiente_do_env) in
      Staging | Development) _ca_limpar_compose; return 0 ;;
      Production) ;;
      "") _ca_erro "falta ASPNETCORE_ENVIRONMENT no infra/.env (Staging ou Production)"; exit 2 ;;
      *) _ca_erro "ASPNETCORE_ENVIRONMENT desconhecido no infra/.env: os nomes são Staging e Production"; exit 2 ;;
    esac
  fi
  limpar_terminal
  _ca_erros=0
  _ca_conferir_env "${1:-}"
  (( _ca_erros )) || _ca_conferir_config
  (( _ca_erros == 0 )) || exit 2
}

if [[ ${BASH_SOURCE[0]} == "$0" ]]; then
  set -euo pipefail
  cd "$_ca_pasta"
  conferir_ambiente
  (( $# == 0 )) || exec "$@"
  amb=$(ambiente_do_env)
  [[ $amb == Production ]] && echo "ok: ambiente de produção conferido" || echo "ok: ${amb:-sem .env}. A conferência da produção não se aplica aqui"
fi
