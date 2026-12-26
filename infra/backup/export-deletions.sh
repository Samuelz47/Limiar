#!/usr/bin/env bash
# Lista das contas excluídas, para fora do banco E da VPS, de hora em hora (P-541, 03 §3.8.6). Roda no host, pelo cron
# (infra/README.md):
#   41 * * * *  /srv/limiar/infra/backup/export-deletions.sh >> /var/log/limiar-exclusoes.log 2>&1
#
# Um backup restaurado traria de volta quem excluiu a conta depois do dump. Esta lista (id aleatório da conta e data, dos últimos
# 40 dias) é reaplicada pelo reapply-deletions.sh ANTES de a api abrir. Cada envio é um arquivo novo e completo: a credencial da
# VPS só cria e lê (D-192), não sobrescreve. Perde-se, no pior caso, a última hora antes do desastre.
#
# Usa a configuração do pg_dump.sh (infra/.env): BACKUP_RCLONE_REMOTE, BACKUP_DIR, BACKUP_KEEP_DAYS, BACKUP_REMOTE_KEEP_DAYS e
# BACKUP_ALLOW_LOCAL_ONLY. Vai para <remoto>/exclusoes/ e, com os comandos do PO sobre compras (P-622), <remoto>/compras/. Monitor próprio, porque a rodada é outra:
#   BACKUP_DELETIONS_PING_URL  URL de monitor: GET no fim com sucesso, GET <url>/fail na falha
set -euo pipefail
cd "$(dirname "$0")/.."

env_get() { [[ -f .env ]] && grep -E "^$1=" .env | tail -1 | cut -d= -f2- || true; }
cfg() { local v="${!1:-}"; [[ -n $v ]] || v=$(env_get "$1"); echo "${v:-${2:-}}"; }

remote=$(cfg BACKUP_RCLONE_REMOTE)
base=$(cfg BACKUP_DIR /var/backups/limiar)
dir=$base/exclusoes
keep=$(cfg BACKUP_KEEP_DAYS 7)
rkeep=$(cfg BACKUP_REMOTE_KEEP_DAYS 30)
ping=$(cfg BACKUP_DELETIONS_PING_URL)
local_only=$(cfg BACKUP_ALLOW_LOCAL_ONLY 0)
compose=(${COMPOSE_CMD:-docker compose})

log() { printf '%s exclusoes: %s\n' "$(date -u +%FT%TZ)" "$*"; }
ping_fail() { [[ -n $ping ]] && curl -fsS -m 10 -o /dev/null "${ping%/}/fail" || true; }
# No EXIT, e não no ERR: o ERR não alcança uma falha dentro de função (publish).
on_err() { local rc=$?; trap - EXIT; [[ $rc != 0 ]] || return 0; log "FALHOU (rc=$rc)"; ping_fail; rm -f "${tmp:-}"; exit "$rc"; }
trap on_err EXIT

if [[ -z $remote && $local_only != 1 ]]; then
  log "BACKUP_RCLONE_REMOTE não definido: a lista só na VPS se perde junto com ela (use BACKUP_ALLOW_LOCAL_ONLY=1 só para teste)"
  false
fi
[[ -z $remote ]] || command -v rclone >/dev/null || { log "rclone não instalado (https://rclone.org/install/)"; false; }

# refuse e require_crypt são CÓPIA das do pg_dump.sh, que já roda e não muda por causa deste script. O test-deletions.sh falha se
# as duas require_crypt ficarem diferentes.
refuse() {
  log "destino recusado: $1. A lista só sai cifrada: crie um remoto do tipo crypt (infra/README.md, \"Criar o remoto crypt\") e use BACKUP_RCLONE_REMOTE=<nome-do-crypt>:<pasta>"
  log "FALHOU (rc=1)"; ping_fail; trap - EXIT; exit 1
}
require_crypt() {
  local name fields type="" plain="" line upper var
  # Nome só com letras, números, `_` e `-`. `nome:caminho`, sem vírgula: `nome,no_data_encryption=true:` e `:crypt,…:` trocam a configuração na linha.
  [[ $remote =~ ^([A-Za-z0-9_][A-Za-z0-9_-]*): ]] || refuse "não é <remoto>:<pasta> de um remoto configurado (caminho local ou remoto montado na linha)"
  name=${BASH_REMATCH[1]}
  # Variáveis de ambiente do rclone valem mais que o arquivo: desligam a cifra, trocam a senha ou o destino. Lidas com
  # `env`, porque o rclone mantém o hífen do nome do remoto (RCLONE_CONFIG_LIMIAR-CRYPT_…) e o bash não lista nome assim.
  upper=${name^^}
  while IFS= read -r -d '' var; do
    var=${var%%=*}
    case $var in
      RCLONE_CRYPT_* | RCLONE_CONFIG_"${upper//-/_}"_* | RCLONE_CONFIG_"$upper"_*)
        refuse "a variável de ambiente $var muda o remoto por fora do arquivo de configuração" ;;
    esac
  done < <(env -0)
  # `config show` traz as senhas: passam só pelo pipe, e o awk deixa sair apenas os dois campos usados.
  fields=$(rclone --ask-password=false config show "$name" 2>/dev/null |
    awk '$1 == "type" || $1 == "no_data_encryption" { print $1, $3 }') ||
    refuse "não deu para ler a configuração do remoto '$name' (ele existe? o rclone.conf está cifrado sem RCLONE_CONFIG_PASS?)"
  while read -r line; do
    case $line in
      "type "*) type=${line#type } ;;
      "no_data_encryption "*) plain=${line#no_data_encryption } ;;
    esac
  done <<<"$fields"
  [[ $type == crypt ]] || refuse "o remoto '$name' não é do tipo crypt (tipo: ${type:-ilegível ou remoto inexistente})"
  case $plain in
    "" | false | False | FALSE | f | F | 0) ;;
    *) refuse "o remoto crypt '$name' está com no_data_encryption ligado: os dados iriam sem cifra" ;;
  esac
}
[[ -z $remote ]] || require_crypt

mkdir -p "$dir"; chmod 700 "$dir"
exec 9>"$dir/.lock"; flock -n 9 || { log "outra exportação em andamento"; exit 0; }

# Banco que voltou no tempo (P-572) não exporta: a lista sairia velha, com a data de hoje, e passaria por "a mais nova".
hold=$("${compose[@]}" exec -T postgres psql -X -q -t -A -v ON_ERROR_STOP=1 -U postgres -d limiar -c \
  "SELECT CASE WHEN EXISTS (SELECT 1 FROM users) THEN COALESCE(limiar_restore_hold(), 'aberta') ELSE 'vazio' END")
# Banco sem nenhuma conta (produção nova, ou volume recriado antes de restaurar): uma lista vazia com a data de hoje passaria por "a mais
# nova". Sem listas anteriores aqui, é produção nova: não é falha, e o monitor recebe o sucesso. Com elas, as contas sumiram: avisa.
if [[ $hold == vazio ]]; then
  old=$(find "$dir" -maxdepth 1 -name 'exclusoes-*.csv')
  if [[ -n $old ]]; then
    log "o banco está sem nenhuma conta, mas já houve listas em $dir: ele foi recriado ou trocado? Nada exportado (infra/README.md, \"Restaurar\")"
    false
  fi
  log "ok: banco sem nenhuma conta, nada a exportar"
  [[ -z $ping ]] || curl -fsS -m 10 -o /dev/null "$ping" || log "aviso: ping falhou"
  exit 0
fi
if [[ $hold != aberta ]]; then
  log "trava de restauração fechada (${hold:-sem resposta}): a api está parada há mais de 1 h ou o banco voltou no tempo. Nada exportado (infra/README.md, \"A api não abre\")"
  false
fi

stamp=$(date -u +%Y%m%dT%H%M%SZ)

# publish <lista> <consulta> <formato da linha>: grava <lista>-<data>.csv, manda para <remoto>/<lista>/ e confere a cópia.
# O cabeçalho deixa quem restaura ver a idade da lista e se ela está inteira.
publish() {
  local list=$1 query=$2 row=$3 name file rows count=0
  mkdir -p "$base/$list"; chmod 700 "$base/$list"
  name="$list-$stamp.csv"; file="$base/$list/$name"; tmp="$file.part"
  # Como o pg_dump: superusuário pelo socket do container.
  rows=$("${compose[@]}" exec -T postgres psql -X -q -t -A -v ON_ERROR_STOP=1 -U postgres -d limiar -c "$query")
  [[ -z $rows ]] || count=$(wc -l <<<"$rows")
  { echo "# limiar-$list v1 gerada=$(date -u +%FT%TZ) linhas=$count"; [[ -z $rows ]] || printf '%s\n' "$rows"; } > "$tmp"
  if [[ $(LC_ALL=C grep -acvE "^# limiar-$list v1 |$row" "$tmp" || true) != 0 ]]; then log "$list: o banco devolveu uma linha fora do formato"; false; fi
  mv "$tmp" "$file"
  if [[ -n $remote ]]; then
    rclone copyto --immutable "$file" "$remote/$list/$name"
    rclone cat "$remote/$list/$name" | cmp -s - "$file" || { log "$list: a cópia remota não confere"; false; }
    # Uma vez por dia. No Google Cloud quem apaga é o bucket (BACKUP_REMOTE_KEEP_DAYS=3650).
    if [[ $(date -u +%H) == 05 ]] && (( rkeep < 3650 )); then
      rclone delete "$remote/$list" --min-age "${rkeep}d" --include "$list-*.csv" || log "aviso: limpeza remota falhou"
    fi
    log "ok: $list, $count linha(s), cópia remota conferida ($name)"
  else
    log "AVISO: $list, $count linha(s), só cópia local (BACKUP_ALLOW_LOCAL_ONLY=1)"
  fi
  find "$base/$list" -maxdepth 1 -name "$list-*.csv" -mtime "+$keep" -delete
}

ts='[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z'
uuid='[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}'

# A conta que ainda está saindo da mesa também entra.
publish exclusoes "
  SELECT id || ',' || to_char(deletion_requested_at AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"')
    FROM users WHERE status IN ('deleting', 'deleted') AND deletion_requested_at > now() - interval '40 days'
   ORDER BY deletion_requested_at, id" "^$uuid,$ts\$"

# Comandos do PO sobre compras (03 §5.2, P-622): data, comando, loja, número da transação, id interno e, em revisar e creditar, a conta. Sem
# operador nem motivo. Um reembolso pago por fora voltaria como "creditada" num banco restaurado, e nenhuma loja o conhece.
publish compras "
  SELECT to_char(created_at AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"') || ',' || replace(details->>'comando', ' ', '-') || ','
         || COALESCE(details->>'loja', '-') || ',' || COALESCE(details->>'transacao', '-') || ',' || COALESCE(details->>'compra', '-') || ','
         || CASE WHEN details->>'comando' IN ('revisar', 'creditar') THEN COALESCE(user_id::text, '-') ELSE '-' END
    FROM security_flags WHERE kind = 'purchase_admin' AND created_at > now() - interval '40 days'
   ORDER BY id" "^$ts,[a-z-]{1,30},(google|apple|-),[A-Za-z0-9._-]{1,64},([0-9]{1,19}|-),($uuid|-)\$"

[[ -z $ping ]] || curl -fsS -m 10 -o /dev/null "$ping" || log "aviso: ping falhou"
