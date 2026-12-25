#!/usr/bin/env bash
# Libera a api presa pela trava de restauração (P-572, 03 §3.8.6; roteiro em infra/README.md, "A api não abre"). Roda no host, em
# infra/, com o postgres no ar. Vale por 1 hora e uma vez: suba a api logo depois. Fica registrado em restore_releases.
#
#   ./backup/release-restore-hold.sh restaurado --operador po --motivo 'cópia da hospedagem de 20/12'   # depois do reapply-deletions.sh
#   ./backup/release-restore-hold.sh parada     --operador po --motivo 'manutenção de 3 h'              # nada foi restaurado
#
# `parada` lê, no destino do backup, a data da lista de exclusões mais nova. Lista posterior à última batida prova que o banco voltou
# no tempo, e a liberação é recusada. --sem-conferir pula essa leitura (destino fora do ar, ou lista nunca ligada) e fica registrado.
set -euo pipefail
cd "$(dirname "$0")/.."

usage() { echo "uso: $0 restaurado|parada --operador <quem> --motivo '<por quê, sem dado pessoal>' [--sem-conferir]" >&2; exit 2; }
kind=${1:-}; [[ $kind == restaurado || $kind == parada ]] || usage; shift
operator="" reason="" checked=true
while (( $# )); do
  case $1 in
    --operador) operator=${2:-}; shift 2 || usage ;;
    --motivo) reason=${2:-}; shift 2 || usage ;;
    --sem-conferir) [[ $kind == parada ]] || usage; checked=false; shift ;;
    *) usage ;;
  esac
done
(( ${#operator} >= 2 && ${#operator} <= 40 )) || { echo "--operador: de 2 a 40 caracteres" >&2; exit 2; }
(( ${#reason} >= 10 && ${#reason} <= 500 )) || { echo "--motivo: de 10 a 500 caracteres" >&2; exit 2; }

env_get() { [[ -f .env ]] && grep -E "^$1=" .env | tail -1 | cut -d= -f2- || true; }
remote=${BACKUP_RCLONE_REMOTE:-$(env_get BACKUP_RCLONE_REMOTE)}
compose=(${COMPOSE_CMD:-docker compose})
sql() { "${compose[@]}" exec -T postgres psql -X -q -t -A -v ON_ERROR_STOP=1 -U limiar_owner -d limiar "$@"; }

state=$(sql -c "SELECT COALESCE(limiar_restore_hold(), 'aberta') || ' ' || COALESCE((SELECT floor(extract(epoch FROM beat_at))::bigint FROM server_heartbeat), 0)")
[[ $state =~ ^([a-z]+)\ ([0-9]+)$ ]] || { echo "não deu para ler a trava no banco (a migração já rodou?)" >&2; exit 1; }
hold=${BASH_REMATCH[1]}; beat=${BASH_REMATCH[2]}
[[ $hold != aberta ]] || { echo "A trava está aberta: nada a liberar."; exit 0; }
echo "Última batida da api neste banco: $(date -u -d "@$beat" +%FT%TZ). Agora: $(date -u +%FT%TZ)."

if [[ $kind == parada && $checked == true ]]; then
  cannot() { echo "RECUSADO: $1. Se tiver certeza de que nada foi restaurado, repita com --sem-conferir" >&2; exit 3; }
  [[ -n $remote ]] || cannot "sem BACKUP_RCLONE_REMOTE não há como conferir se o banco voltou no tempo"
  files=$(timeout 60 rclone lsf "$remote/exclusoes") || cannot "não deu para ler as listas em $remote/exclusoes"
  newest=$(grep -E '^exclusoes-[0-9]{8}T[0-9]{6}Z\.csv$' <<<"$files" | sort | tail -1 || true)
  [[ -n $newest ]] || cannot "nenhuma lista de exclusões em $remote/exclusoes"
  s=${newest#exclusoes-}
  made=$(date -u -d "${s:0:4}-${s:4:2}-${s:6:2}T${s:9:2}:${s:11:2}:${s:13:2}Z" +%s) || cannot "nome de lista ilegível: $newest"
  # A lista para de sair 1 h depois da última batida (export-deletions.sh). 5 min de folga.
  if (( made > beat + 3900 )); then
    echo "RECUSADO: há uma lista de exclusões ($newest) mais nova do que este banco poderia ter gerado. Ele voltou no tempo:" >&2
    echo "reaplique as exclusões (reapply-deletions.sh) e libere como 'restaurado'. Só no primeiro deploy da trava isto é normal: infra/README.md" >&2
    exit 3
  fi
fi

sql -v kind="$kind" -v checked="$checked" -v operator="$operator" -v reason="$reason" -f - < backup/release-restore-hold.sql
echo "LIBERADA ($kind). Suba a api em até 1 hora: docker compose up -d api"
[[ $kind != restaurado ]] || echo "Antes, refaça as suspensões; depois, os comandos de compra (infra/README.md, \"Restaurar\")."
