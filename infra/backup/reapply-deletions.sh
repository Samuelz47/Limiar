#!/usr/bin/env bash
# Reaplica a lista de contas excluídas num banco RESTAURADO, antes de a api abrir (P-541, 03 §3.8.6; roteiro em infra/README.md,
# "Restaurar"). Roda no host, em infra/, com o postgres no ar, a migração aplicada e a api PARADA.
#
#   ./backup/reapply-deletions.sh exclusoes-<data>.csv               # confere: mostra o que mudaria, não grava nada
#   ./backup/reapply-deletions.sh exclusoes-<data>.csv --confirmar   # grava
#
# Leia a lista antes de confirmar: uma api comprometida poderia ter posto nela contas que ninguém pediu para excluir.
# Conta que estava em mesa no backup fica "deleting", e a api termina depois de devolver as fichas dela. Rodar de novo não muda nada.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
list=${1:?uso: $0 <lista.csv> [--confirmar]}
save=${2:-}
[[ -z $save || $save == --confirmar ]] || { echo "opção desconhecida: $save" >&2; exit 2; }
[[ -s $list ]] || { echo "lista não encontrada ou vazia: $list" >&2; exit 2; }
if [[ $(head -c 6 "$list") == RCLONE ]]; then
  echo "lista ainda cifrada: baixe pelo remoto crypt (rclone copy <remoto-crypt>:<pasta>/exclusoes/…)" >&2; exit 2
fi
list=$(cd "$(dirname "$list")" && pwd)/$(basename "$list")
cd "$here/.."
. ./conferir-ambiente.sh; conferir_ambiente
compose=(${COMPOSE_CMD:-docker compose})

header=$(head -1 "$list")
[[ $header =~ ^#\ limiar-exclusoes\ v1\ gerada=([0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z)\ linhas=([0-9]+)$ ]] || { echo "não é uma lista do export-deletions.sh" >&2; exit 2; }
made=${BASH_REMATCH[1]}; expected=${BASH_REMATCH[2]}
row='^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12},[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$'
# Só linhas no formato exato chegam ao psql: uma linha com `\!` executaria um comando no container. O arquivo é lido uma vez, e o que
# foi conferido é o que vai. Sem `| grep -q`: com pipefail, ele sai na 1ª linha ruim, o tail morre e a recusa é pulada (SEC-R572-08).
body=$(tail -n +2 "$list" | tr -d '\0') || { echo "não deu para ler a lista inteira" >&2; exit 2; }
got=0 bad=0
if [[ -n $body ]]; then
  bad=$(LC_ALL=C grep -acvE "$row" <<<"$body" || true); got=$(LC_ALL=C grep -acE "$row" <<<"$body" || true)
fi
[[ $bad == 0 ]] || { echo "lista com linha fora do formato (${bad:-leitura falhou}): não use este arquivo" >&2; exit 2; }
[[ $got == "$expected" ]] || { echo "lista incompleta: $got linha(s), o cabeçalho diz $expected" >&2; exit 2; }

# restarting: a api presa pela trava de restauração fica reiniciando.
if [[ -n $("${compose[@]}" ps --status running --status restarting -q api) ]]; then
  echo "a api está no ar ou reiniciando: pare-a antes (./conferir-ambiente.sh docker compose stop api). A lista é reaplicada antes de ela abrir" >&2; exit 2
fi

echo "Lista gerada em $made, com $got conta(s). Exclusões feitas depois disso não estão nela."
{
  echo '\set ON_ERROR_STOP on'
  echo "\\set gerada '$made'"
  echo 'BEGIN;'
  echo 'CREATE TEMP TABLE lista (id uuid PRIMARY KEY, pedida timestamptz NOT NULL) ON COMMIT DROP;'
  echo 'COPY lista FROM STDIN WITH (FORMAT csv);'
  [[ -z $body ]] || printf '%s\n' "$body"
  echo '\.'
  cat "$here/reapply-deletions.sql"
  if [[ -n $save ]]; then echo 'COMMIT;'; echo "\\echo 'GRAVADO.'"
  else echo 'ROLLBACK;'; echo "\\echo 'CONFERENCIA: nada foi gravado. Leia o quadro; se estiver certo, repita com --confirmar.'"; fi
} | "${compose[@]}" exec -T postgres psql -X -q -U limiar_owner -d limiar -f -
