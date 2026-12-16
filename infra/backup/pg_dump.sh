#!/usr/bin/env bash
# Backup diário do PostgreSQL do Limiar, com cópia FORA da VPS (M4-T15, 03 §7). Roda no host, pelo cron (infra/README.md):
#   17 4 * * *  /srv/limiar/infra/backup/pg_dump.sh >> /var/log/limiar-backup.log 2>&1
#
# 1. pg_dump -Fc (snapshot consistente, comprimido) do banco `limiar`, sem dono nem ACL (a restauração recria os papéis
#    com roles.sql e reaplica grants.sql; ver restore-test.sh).
# 2. Confere o arquivo (pg_restore --list cita as tabelas do ledger) e grava o SHA-256.
# 3. Envia para fora da VPS com o rclone (BACKUP_RCLONE_REMOTE; um remoto `crypt` do rclone cifra no destino) e confere.
# 4. Apaga cópias locais com mais de BACKUP_KEEP_DAYS e as remotas com mais de BACKUP_REMOTE_KEEP_DAYS.
#
# Configuração (infra/.env, todas opcionais exceto o destino):
#   BACKUP_RCLONE_REMOTE       destino do rclone, ex.: limiar-b2:bucket/limiar (sem isto o script FALHA, a menos que
#                              BACKUP_ALLOW_LOCAL_ONLY=1: backup só na própria VPS não é backup)
#   BACKUP_DIR                 padrão /var/backups/limiar
#   BACKUP_KEEP_DAYS           padrão 7  (local)
#   BACKUP_REMOTE_KEEP_DAYS    padrão 30 (remoto)
#   BACKUP_PING_URL            URL de monitor (healthchecks.io etc.): GET no fim com sucesso, GET <url>/fail na falha
set -euo pipefail
cd "$(dirname "$0")/.."

env_get() { [[ -f .env ]] && grep -E "^$1=" .env | tail -1 | cut -d= -f2- || true; }
cfg() { local v="${!1:-}"; [[ -n $v ]] || v=$(env_get "$1"); echo "${v:-${2:-}}"; }

remote=$(cfg BACKUP_RCLONE_REMOTE)
dir=$(cfg BACKUP_DIR /var/backups/limiar)
keep=$(cfg BACKUP_KEEP_DAYS 7)
rkeep=$(cfg BACKUP_REMOTE_KEEP_DAYS 30)
ping=$(cfg BACKUP_PING_URL)
local_only=$(cfg BACKUP_ALLOW_LOCAL_ONLY 0)
compose=(${COMPOSE_CMD:-docker compose})

log() { printf '%s backup: %s\n' "$(date -u +%FT%TZ)" "$*"; }
ping_fail() { [[ -n $ping ]] && curl -fsS -m 10 -o /dev/null "${ping%/}/fail" || true; }
on_err() { local rc=$?; log "FALHOU (rc=$rc)"; ping_fail; rm -f "${tmp:-}"; exit "$rc"; }
trap on_err ERR

if [[ -z $remote && $local_only != 1 ]]; then
  log "BACKUP_RCLONE_REMOTE não definido: sem cópia fora da VPS não há backup (use BACKUP_ALLOW_LOCAL_ONLY=1 só para teste)"
  false
fi
[[ -z $remote ]] || command -v rclone >/dev/null || { log "rclone não instalado (https://rclone.org/install/)"; false; }

mkdir -p "$dir"; chmod 700 "$dir"
exec 9>"$dir/.lock"; flock -n 9 || { log "outro backup em andamento"; exit 0; }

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
mv "$tmp" "$file"
(cd "$dir" && sha256sum "$(basename "$file")" > "$(basename "$file").sha256")
log "ok $(du -h "$file" | cut -f1), sha256 $(cut -c1-16 "$file.sha256")…"

if [[ -n $remote ]]; then
  log "rclone → $remote"
  rclone copyto --immutable "$file" "$remote/$(basename "$file")"
  rclone copyto --immutable "$file.sha256" "$remote/$(basename "$file").sha256"
  rclone check --one-way "$dir" "$remote" --include "$(basename "$file")" --include "$(basename "$file").sha256" >/dev/null
  rclone delete "$remote" --min-age "${rkeep}d" --include 'limiar-*.dump*' || log "aviso: limpeza remota falhou"
  log "cópia remota conferida"
else
  log "AVISO: só cópia local (BACKUP_ALLOW_LOCAL_ONLY=1)"
fi

find "$dir" -maxdepth 1 -name 'limiar-*.dump*' -mtime "+$keep" -delete
[[ -z $ping ]] || curl -fsS -m 10 -o /dev/null "$ping" || log "aviso: ping falhou"
log "fim"
