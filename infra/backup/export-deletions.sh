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
# BACKUP_ALLOW_LOCAL_ONLY. Vai para <remoto>/exclusoes/. Monitor próprio, porque a rodada é outra:
#   BACKUP_DELETIONS_PING_URL  URL de monitor: GET no fim com sucesso, GET <url>/fail na falha
set -euo pipefail
cd "$(dirname "$0")/.."

env_get() { [[ -f .env ]] && grep -E "^$1=" .env | tail -1 | cut -d= -f2- || true; }
cfg() { local v="${!1:-}"; [[ -n $v ]] || v=$(env_get "$1"); echo "${v:-${2:-}}"; }

remote=$(cfg BACKUP_RCLONE_REMOTE)
dir=$(cfg BACKUP_DIR /var/backups/limiar)/exclusoes
keep=$(cfg BACKUP_KEEP_DAYS 7)
rkeep=$(cfg BACKUP_REMOTE_KEEP_DAYS 30)
ping=$(cfg BACKUP_DELETIONS_PING_URL)
local_only=$(cfg BACKUP_ALLOW_LOCAL_ONLY 0)
compose=(${COMPOSE_CMD:-docker compose})

log() { printf '%s exclusoes: %s\n' "$(date -u +%FT%TZ)" "$*"; }
ping_fail() { [[ -n $ping ]] && curl -fsS -m 10 -o /dev/null "${ping%/}/fail" || true; }
on_err() { local rc=$?; log "FALHOU (rc=$rc)"; ping_fail; rm -f "${tmp:-}"; exit "$rc"; }
trap on_err ERR

if [[ -z $remote && $local_only != 1 ]]; then
  log "BACKUP_RCLONE_REMOTE não definido: a lista só na VPS se perde junto com ela (use BACKUP_ALLOW_LOCAL_ONLY=1 só para teste)"
  false
fi
[[ -z $remote ]] || command -v rclone >/dev/null || { log "rclone não instalado (https://rclone.org/install/)"; false; }

# refuse e require_crypt são CÓPIA das do pg_dump.sh, que já roda e não muda por causa deste script. O test-deletions.sh falha se
# as duas require_crypt ficarem diferentes.
refuse() {
  log "destino recusado: $1. A lista só sai cifrada: crie um remoto do tipo crypt (infra/README.md, \"Criar o remoto crypt\") e use BACKUP_RCLONE_REMOTE=<nome-do-crypt>:<pasta>"
  log "FALHOU (rc=1)"; ping_fail; exit 1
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

stamp=$(date -u +%Y%m%dT%H%M%SZ)
name="exclusoes-$stamp.csv"; file="$dir/$name"; tmp="$file.part"

# Como o pg_dump: superusuário pelo socket do container. A conta que ainda está saindo da mesa também entra.
rows=$("${compose[@]}" exec -T postgres psql -X -q -t -A -v ON_ERROR_STOP=1 -U postgres -d limiar -c "
  SELECT id || ',' || to_char(deletion_requested_at AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"')
    FROM users WHERE status IN ('deleting', 'deleted') AND deletion_requested_at > now() - interval '40 days'
   ORDER BY deletion_requested_at, id")
count=0; [[ -z $rows ]] || count=$(wc -l <<<"$rows")
# O cabeçalho deixa quem restaura ver a idade da lista e se ela está inteira.
{ echo "# limiar-exclusoes v1 gerada=$(date -u +%FT%TZ) linhas=$count"; [[ -z $rows ]] || printf '%s\n' "$rows"; } > "$tmp"
if grep -vE '^# limiar-exclusoes v1 |^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12},[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$' "$tmp" >/dev/null; then
  log "o banco devolveu uma linha fora do formato"; false
fi
mv "$tmp" "$file"

if [[ -n $remote ]]; then
  rclone copyto --immutable "$file" "$remote/exclusoes/$name"
  rclone cat "$remote/exclusoes/$name" | cmp -s - "$file" || { log "a cópia remota não confere"; false; }
  # Uma vez por dia. No Google Cloud quem apaga é o bucket (BACKUP_REMOTE_KEEP_DAYS=3650).
  if [[ $(date -u +%H) == 05 ]] && (( rkeep < 3650 )); then
    rclone delete "$remote/exclusoes" --min-age "${rkeep}d" --include 'exclusoes-*.csv' || log "aviso: limpeza remota falhou"
  fi
  log "ok: $count conta(s), cópia remota conferida ($name)"
else
  log "AVISO: $count conta(s), só cópia local (BACKUP_ALLOW_LOCAL_ONLY=1)"
fi

find "$dir" -maxdepth 1 -name 'exclusoes-*.csv' -mtime "+$keep" -delete
[[ -z $ping ]] || curl -fsS -m 10 -o /dev/null "$ping" || log "aviso: ping falhou"
