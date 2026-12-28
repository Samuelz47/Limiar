#!/usr/bin/env bash
# Libera a api presa pela trava de restauração (P-572, 03 §3.8.6; roteiro em infra/README.md, "A api não abre"). Roda no host, em
# infra/, com o postgres no ar e a api PARADA. Vale por 1 hora e uma vez: suba a api logo depois. Fica em restore_releases.
#
#   ./backup/release-restore-hold.sh restaurado --operador po --motivo 'cópia da hospedagem de 20/12'   # depois do reapply-deletions.sh
#   ./backup/release-restore-hold.sh parada     --operador po --motivo 'manutenção de 3 h'              # nada foi restaurado
#
# Os dois comparam com a lista de exclusões mais nova do destino do backup. Saídas explícitas, que ficam no registro (forced); a lista
# mais nova é lida e mostrada assim mesmo:
#   restaurado --sem-lista-mais-nova   não existe lista mais nova que sirva: quem excluiu depois da reaplicada volta à vida. Sem lista
#                                      nenhuma, aqui e no destino, dispensa também a reaplicação
#   parada     --sem-conferir          pula toda a comparação com as listas: vale a sua palavra
set -euo pipefail
cd "$(dirname "$0")/.."
. ./conferir-ambiente.sh; conferir_ambiente

usage() {
  echo "uso: $0 restaurado --operador <quem> --motivo '<por quê, sem dado pessoal>' [--sem-lista-mais-nova]" >&2
  echo "     $0 parada     --operador <quem> --motivo '<por quê, sem dado pessoal>' [--sem-conferir]" >&2
  exit 2
}
refuse() { echo "RECUSADO: $1" >&2; echo "O que fazer: $2" >&2; exit 3; }
kind=${1:-}; [[ $kind == restaurado || $kind == parada ]] || usage; shift
operator="" reason="" forced=false checked=false
while (( $# )); do
  case $1 in
    --operador) operator=${2:-}; shift 2 || usage ;;
    --motivo) reason=${2:-}; shift 2 || usage ;;
    --sem-conferir) [[ $kind == parada ]] || usage; forced=true; shift ;;
    --sem-lista-mais-nova) [[ $kind == restaurado ]] || usage; forced=true; shift ;;
    *) usage ;;
  esac
done
(( ${#operator} >= 2 && ${#operator} <= 40 )) || { echo "--operador: de 2 a 40 caracteres" >&2; exit 2; }
(( ${#reason} >= 10 && ${#reason} <= 500 )) || { echo "--motivo: de 10 a 500 caracteres" >&2; exit 2; }

env_get() { [[ -f .env ]] && grep -E "^$1=" .env | tail -1 | cut -d= -f2- || true; }
remote=${BACKUP_RCLONE_REMOTE:-$(env_get BACKUP_RCLONE_REMOTE)}
dir=${BACKUP_DIR:-$(env_get BACKUP_DIR)}; dir=${dir:-/var/backups/limiar}/exclusoes
compose=(${COMPOSE_CMD:-docker compose})
sql() { "${compose[@]}" exec -T postgres psql -X -q -t -A -v ON_ERROR_STOP=1 -v VERBOSITY=terse -U limiar_owner -d limiar "$@"; }
utc() { date -u -d "@$1" +%FT%TZ; }

# Estado, última batida e data da lista reaplicada (0 = nenhuma).
state=$(sql -c "SELECT COALESCE(limiar_restore_hold(), 'aberta') || ' ' || COALESCE((SELECT floor(extract(epoch FROM beat_at))::bigint || ' '
  || COALESCE(floor(extract(epoch FROM reapplied_list_at))::bigint, 0) FROM server_heartbeat), '0 0')")
[[ $state =~ ^([a-z]+)\ ([0-9]+)\ ([0-9]+)$ ]] || { echo "não deu para ler a trava no banco (a migração já rodou?)" >&2; exit 1; }
hold=${BASH_REMATCH[1]}; beat=${BASH_REMATCH[2]}; applied=${BASH_REMATCH[3]}
[[ $hold != aberta ]] || { echo "A trava está aberta: nada a liberar."; exit 0; }

# Em loop de reinício ela quase sempre aparece como restarting. Liberada assim, abriria antes de as suspensões serem refeitas.
if [[ -n $("${compose[@]}" ps --status running --status restarting -q api) ]]; then
  refuse "a api está no ar ou reiniciando, e abriria assim que a trava fosse liberada" "./conferir-ambiente.sh docker compose stop api, e repita este comando"
fi
[[ $hold != missing ]] || [[ $kind == restaurado ]] ||
  refuse "este banco tem contas e está sem a marca da última batida: não dá para saber se ele voltou no tempo" \
    "trate como restaurado: reapply-deletions.sh com --confirmar e depois '$0 restaurado …'"
if [[ $hold == missing ]]; then echo "Este banco está sem a marca da última batida."
else echo "Última batida da api neste banco: $(utc "$beat"). Agora: $(date -u +%FT%TZ)."; fi

# Sem lista no destino, só é "nunca houve lista" se der para ler tudo o que está lá (P-692). Com a senha errada, o crypt esconde o que não
# decifra: responde "a pasta não existe", ou uma pasta vazia, como se nada tivesse sido enviado. Aqui o que o crypt mostra é comparado
# com o que está guardado no remoto de baixo. Devolve o motivo; vazio = lido inteiro, e não há lista.
count_files() { # <remoto>: quantos arquivos há; falha se não deu para listar
  local rc=0 out
  out=$(timeout 60 rclone --ask-password=false lsf -R --files-only "$1" 2>/dev/null) || rc=$?
  (( rc == 0 || rc == 3 )) || return 1   # 3: a pasta não existe
  grep -c . <<<"$out" || true
}
unreadable_remote() {
  local name=${remote%%:*} fields base stored shown known
  # Como no require_crypt do pg_dump.sh: as senhas passam só pelo pipe.
  fields=$(rclone --ask-password=false config show "$name" 2>/dev/null | awk '$1 == "type" || $1 == "remote" { print }') || fields=""
  grep -qx 'type = crypt' <<<"$fields" || { echo "não deu para confirmar que '$name' é um remoto crypt"; return; }
  base=$(sed -n 's/^remote = //p' <<<"$fields")
  # Remoto montado na linha pode ter senha dentro, e iria para a linha de comando.
  [[ $base =~ ^(/|[A-Za-z0-9_][A-Za-z0-9_.\ -]*:) ]] || { echo "não deu para conferir o que há por baixo do crypt '$name'"; return; }
  stored=$(count_files "$base") && shown=$(count_files "$name:") || { echo "não deu para listar o destino do backup"; return; }
  [[ $stored == "$shown" ]] || { echo "o destino tem $stored arquivo(s), e só $shown abre(m) com a senha e o sal deste rclone.conf"; return; }
  (( stored > 0 )) || return 0
  # Pasta errada no BACKUP_RCLONE_REMOTE, ou nomes que "abrem" embaralhados.
  known=$(timeout 60 rclone --ask-password=false lsf -R --files-only "$remote" 2>/dev/null) || known=""
  grep -qE '(^|/)limiar-[0-9]{8}T[0-9]{6}Z\.dump$' <<<"$known" || echo "o destino tem arquivos, mas nenhum backup do Limiar em $remote"
}

# Data (epoch) e nome da lista mais nova fora da VPS; sem leitura, `made` fica vazio e `why` diz por quê.
made="" newest="" why="" unread=false
if [[ -z $remote ]]; then why="BACKUP_RCLONE_REMOTE não está definido"
else
  rc=0; files=$(timeout 60 rclone lsf "$remote/exclusoes") || rc=$?
  if (( rc != 0 && rc != 3 )); then unread=true; why="não deu para ler as listas em $remote/exclusoes"   # 3: a pasta não existe
  else
    newest=$(grep -E '^exclusoes-[0-9]{8}T[0-9]{6}Z\.csv$' <<<"$files" | sort | tail -1 || true)
    s=${newest#exclusoes-}
    if [[ -z $newest ]]; then
      why=$(unreadable_remote)
      if [[ -n $why ]]; then unread=true; else why="nenhuma lista de exclusões em $remote/exclusoes"; fi
    elif ! made=$(date -u -d "${s:0:4}-${s:4:2}-${s:6:2}T${s:9:2}:${s:11:2}:${s:13:2}Z" +%s); then made=""; why="nome de lista ilegível: $newest"; fi
  fi
fi
echo "Lista de exclusões mais nova fora da VPS: ${newest:-nenhuma lida ($why)}."

if [[ $kind == parada && $forced == false ]]; then
  sure="se tiver certeza de que nada foi restaurado, repita com --sem-conferir; na dúvida, trate como restaurado"
  [[ -n $made ]] || refuse "$why, então não há como conferir se o banco voltou no tempo" "$sure"
  # A exportação para 1 h depois da última batida. 5 min de folga.
  (( made <= beat + 3900 )) ||
    refuse "o banco voltou no tempo: há uma lista de exclusões ($newest) mais nova do que ele poderia ter gerado" \
      "reaplique essa lista (reapply-deletions.sh com --confirmar) e repita com 'restaurado'. Exceções no infra/README.md, \"A api não abre\""
  # Lista bem mais velha que a batida: a exportação já estava parada, e a falta de lista nova não prova nada.
  (( made >= beat - 7200 )) ||
    refuse "a lista mais nova ($newest) é bem anterior à última batida: a exportação já estava parada e não prova nada" "$sure"
  checked=true
fi
if [[ $kind == restaurado ]]; then
  if (( applied == 0 )); then
    here=$(find "$dir" -maxdepth 1 -name 'exclusoes-*.csv' 2>/dev/null | sort | tail -1 || true)
    again="reapply-deletions.sh com a lista mais nova e --confirmar (infra/README.md, \"Restaurar\"), e repita este comando"
    [[ $forced == true ]] || refuse "a lista de exclusões ainda não foi reaplicada neste banco" \
      "$again. Se nunca existiu lista nenhuma, repita com --sem-lista-mais-nova"
    [[ -z $newest && -z $here ]] || refuse "a lista de exclusões ainda não foi reaplicada neste banco, e existe lista (${newest:-$here})" "$again"
    [[ $unread == false ]] || refuse "$why, então pode haver lista lá" \
      "confira o BACKUP_RCLONE_REMOTE e a senha e o sal do crypt com os do cofre; fora do ar, espere voltar. Só se o destino se perdeu de vez, tire BACKUP_RCLONE_REMOTE do .env e repita"
    echo "AVISO: sem lista nenhuma, toda conta excluída depois da cópia VOLTA à vida: procure os pedidos nos e-mails e refaça-os."
    echo "AVISO: a venda de fichas NÃO foi desligada (quem a desliga é a reaplicação). Desligue antes de subir a api:"
    echo "  ./conferir-ambiente.sh docker compose exec -T postgres psql -U limiar_owner -d limiar -c \"UPDATE purchase_settings SET sales_enabled = false, sandbox_until = NULL, updated_at = now()\""
  elif [[ $forced == true ]]; then :
  elif [[ -n $made ]]; then
    (( made <= applied )) ||
      refuse "existe uma lista mais nova ($newest) que a reaplicada ($(utc "$applied"))" \
        "reaplique $newest com --confirmar e repita. Se ela não serve (infra/README.md), repita com --sem-lista-mais-nova"
    checked=true
  else echo "AVISO: $why. Confira você mesmo se reaplicou a lista mais nova."; fi
  echo "ANTES de subir a api: refaça as suspensões feitas depois da cópia (infra/README.md, \"Refazer as suspensões\")."
fi

sql -v kind="$kind" -v checked="$checked" -v forced="$forced" -v operator="$operator" -v reason="$reason" -f - < backup/release-restore-hold.sql
echo "LIBERADA ($kind). Suba a api em até 1 hora: ./conferir-ambiente.sh docker compose up -d api"
