#!/usr/bin/env bash
# Backup diário do PostgreSQL do Limiar, com cópia FORA da VPS (M4-T15, 03 §7). Roda no host, pelo cron (infra/README.md):
#   17 4 * * *  /srv/limiar/infra/backup/pg_dump.sh >> /var/log/limiar-backup.log 2>&1
#
# 1. pg_dump -Fc (snapshot consistente, comprimido) do banco `limiar`, sem dono nem ACL (a restauração recria os papéis
#    com roles.sql e reaplica grants.sql; ver restore-test.sh).
# 2. Confere o arquivo (pg_restore --list cita as tabelas do ledger) e grava o SHA-256.
# 3. Envia para fora da VPS com o rclone (BACKUP_RCLONE_REMOTE) e confere a cópia baixando e decifrando. O destino TEM de
#    ser um remoto `crypt` do rclone: o dump leva dados pessoais, e o script recusa, antes do dump, o que não conseguir
#    confirmar que cifra os dados (SEC-M4L2-04, P-118). Não há variável para pular a checagem.
# 4. Apaga cópias locais com mais de BACKUP_KEEP_DAYS e as remotas com mais de BACKUP_REMOTE_KEEP_DAYS.
#
# Banco preso pela trava de restauração não tem backup (P-654, 03 §5.3): o dump teria a data de hoje e o conteúdo velho. O script lê a
# trava antes do dump, depois dele e antes da limpeza; fechada, ausente ou ilegível, falha, avisa o monitor e não apaga nada. Quem
# apaga as cópias no Google Cloud é o bucket, que não conhece a trava: resolva em dias, não em semanas.
#
# Banco sem nenhuma conta: produção nova faz o dump e avisa sucesso, sem apagar cópia antiga. Se já houve backup com contas (a
# marca $BACKUP_DIR/.com-contas, que a limpeza não apaga, ou uma lista do export-deletions.sh), elas sumiram: falha, avisa o monitor
# e não faz dump (P-685).
#
# Outro backup em andamento: sai 0 sem fazer nada. Com BACKUP_LOCK_WAIT=<segundos> no ambiente (o deploy.sh), espera e faz o
# próprio dump; se o prazo acabar, sai 1.
#
# Configuração (infra/.env, todas opcionais exceto o destino):
#   BACKUP_RCLONE_REMOTE       remoto `crypt` do rclone, ex.: limiar-crypt:dumps (sem isto o script FALHA, a menos que
#                              BACKUP_ALLOW_LOCAL_ONLY=1: backup só na própria VPS não é backup)
#   BACKUP_DIR                 padrão /var/backups/limiar
#   BACKUP_KEEP_DAYS           padrão 7  (local)
#   BACKUP_REMOTE_KEEP_DAYS    padrão 30 (remoto)
#   BACKUP_PING_URL            URL de monitor (healthchecks.io etc.): GET no fim com sucesso, GET <url>/fail na falha
set -euo pipefail
cd "$(dirname "$0")/.."
. ./conferir-ambiente.sh; conferir_ambiente backup BACKUP_PING_URL

env_get() { [[ -f .env ]] && grep -E "^$1=" .env | tail -1 | cut -d= -f2- || true; }
cfg() { local v="${!1:-}"; [[ -n $v ]] || v=$(env_get "$1"); echo "${v:-${2:-}}"; }

remote=$(cfg BACKUP_RCLONE_REMOTE)
dir=$(cfg BACKUP_DIR /var/backups/limiar)
keep=$(cfg BACKUP_KEEP_DAYS 7)
rkeep=$(cfg BACKUP_REMOTE_KEEP_DAYS 30)
ping=$(cfg BACKUP_PING_URL)
local_only=$(cfg BACKUP_ALLOW_LOCAL_ONLY 0)
compose=(${COMPOSE_CMD:-docker compose})
. backup/restore-hold.sh

log() { printf '%s backup: %s\n' "$(date -u +%FT%TZ)" "$*"; }
ping_fail() { [[ -n $ping ]] && curl -fsS -m 10 -o /dev/null "${ping%/}/fail" || true; }
on_err() { local rc=$?; log "FALHOU (rc=$rc)"; ping_fail; rm -f "${tmp:-}"; exit "$rc"; }
trap on_err ERR

if [[ -z $remote && $local_only != 1 ]]; then
  log "BACKUP_RCLONE_REMOTE não definido: sem cópia fora da VPS não há backup (use BACKUP_ALLOW_LOCAL_ONLY=1 só para teste)"
  false
fi
[[ -z $remote ]] || command -v rclone >/dev/null || { log "rclone não instalado (https://rclone.org/install/)"; false; }

# Só envia para um `crypt` que cifra os dados. Na dúvida, recusa. O valor de BACKUP_RCLONE_REMOTE não vai para o log: um
# remoto montado na linha pode ter a senha dentro dele.
# Sai aqui mesmo: o `trap ERR` não vale dentro de função, e sem isto a recusa não avisaria o monitor.
refuse() {
  log "destino recusado: $1. O backup leva dados pessoais e só sai cifrado: crie um remoto do tipo crypt (infra/README.md, \"Criar o remoto crypt\") e use BACKUP_RCLONE_REMOTE=<nome-do-crypt>:<pasta>"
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
exec 9>"$dir/.lock"
if ! flock -n 9; then
  # O cron sai 0: o backup que está rodando cobre o dia. O deploy manda BACKUP_LOCK_WAIT (segundos) e precisa de um dump
  # terminado ANTES da migração (SEC-R282-03): espera e faz o dele, ou falha. Só do ambiente, nunca do .env.
  wait_s=${BACKUP_LOCK_WAIT:-}
  [[ -n $wait_s ]] || { log "outro backup em andamento"; exit 0; }
  log "outro backup em andamento; esperando até ${wait_s}s"
  flock -w "$wait_s" 9 || { log "FALHOU (rc=1). O outro backup não terminou em ${wait_s}s: nenhum dump feito"; exit 1; }
fi

# require_open <o que não foi feito>: sai aqui mesmo, como o refuse. Deixa o estado em `hold`.
require_open() {
  local was=${hold:-}
  hold=$(restore_hold)
  if [[ $was == aberta && $hold == vazio ]]; then
    log "$1: as contas sumiram durante o backup. O banco foi recriado ou trocado? (infra/README.md, \"Restaurar\")"
  elif [[ $hold == aberta || $hold == vazio ]]; then return 0
  else log "$1: $(restore_hold_why "$hold")"; fi
  log "FALHOU (rc=1). Nenhuma cópia antiga foi apagada"; ping_fail; rm -f "${tmp:-}"; exit 1
}
require_open "nenhum dump feito"
# Mesma regra do export-deletions.sh. As listas dele também valem como prova: cobrem quem atualizou antes de a marca existir.
had_accounts=$dir/.com-contas
if [[ $hold == vazio ]] && { [[ -e $had_accounts ]] || compgen -G "$dir/exclusoes/exclusoes-*.csv" >/dev/null; }; then
  log "o banco está sem nenhuma conta, mas já houve backup com contas em $dir: ele foi recriado ou trocado? Nenhum dump feito (infra/README.md, \"Restaurar\")"
  log "FALHOU (rc=1). Nenhuma cópia antiga foi apagada"; ping_fail; exit 1
fi
started=$hold

stamp=$(date -u +%Y%m%dT%H%M%SZ)
file="$dir/limiar-$stamp.dump"; tmp="$file.part"

log "pg_dump → $file"
"${compose[@]}" exec -T postgres pg_dump -U postgres -d limiar -Fc --no-owner --no-acl > "$tmp"
[[ -s $tmp ]] || { log "dump vazio"; false; }

# O arquivo tem de ser legível pelo pg_restore e conter o ledger.
toc=$("${compose[@]}" exec -T postgres pg_restore --list < "$tmp")
for t in chip_ledger house_ledger wallets table_escrow wallet_operations; do
  grep -qE "TABLE public $t " <<<"$toc" || { log "dump sem a tabela $t"; false; }
done
# O banco pode ter sido trocado, ou a trava ter fechado, durante o dump. Só depois disto o arquivo ganha nome de backup.
require_open "dump descartado"
mv "$tmp" "$file"
[[ $started != aberta ]] || : > "$had_accounts"
(cd "$dir" && sha256sum "$(basename "$file")" > "$(basename "$file").sha256")
log "ok $(du -h "$file" | cut -f1), sha256 $(cut -c1-16 "$file.sha256")…"

if [[ -n $remote ]]; then
  log "rclone → $remote"
  rclone copyto --immutable "$file" "$remote/$(basename "$file")"
  rclone copyto --immutable "$file.sha256" "$remote/$(basename "$file").sha256"
  # --download: o crypt não guarda hash, e sem isto o check compara só o tamanho; assim baixa, decifra e compara os bytes.
  rclone check --download --one-way "$dir" "$remote" --include "$(basename "$file")" --include "$(basename "$file").sha256" >/dev/null
  log "cópia remota conferida"
else
  log "AVISO: só cópia local (BACKUP_ALLOW_LOCAL_ONLY=1)"
fi

require_open "o dump de hoje está bom e guardado, mas a limpeza não rodou"
if [[ $hold == vazio ]]; then
  # Produção nova, ou volume recriado: um dump sem contas não substitui as cópias anteriores.
  log "aviso: o banco está sem nenhuma conta. As cópias antigas ficam (infra/README.md, \"Restaurar\")"
else
  [[ -z $remote ]] || rclone delete "$remote" --min-age "${rkeep}d" --include 'limiar-*.dump*' || log "aviso: limpeza remota falhou"
  find "$dir" -maxdepth 1 -name 'limiar-*.dump*' -mtime "+$keep" -delete
fi
[[ -z $ping ]] || curl -fsS -m 10 -o /dev/null "$ping" || log "aviso: ping falhou"
log "fim"
