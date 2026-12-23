#!/usr/bin/env bash
# Teste de carga e caos do Limiar (M4-T14, docs/04 B4; roteiro e resultados em docs/qa/load-report.md).
#
#   ./loadtest.sh up                 sobe postgres + migrate + api (projeto isolado limiar-load, limites do compose)
#   ./loadtest.sh seed N             cria N usuários com carteira (admin_adjust) e grava $LOAD_WORK/users.txt
#   ./loadtest.sh check [rótulo]     conservação no banco (sql/conservation.sql); sai 1 se ok=false
#   ./loadtest.sh load [args…]       Limiar.LoadTest contra a api (args extras vão para o console; ex.: --clients 1000)
#   ./loadtest.sh chaos [args…]      carga + docker kill da api no meio + LED-05 + conservação antes/depois
#   ./loadtest.sh down               derruba o projeto e apaga o volume do banco
#
# Variáveis: LOAD_WORK (padrão /tmp/limiar-load: .env, users.txt, relatórios), LOAD_API_PORT (18080),
# LOAD_IMAGE (limiar-api:load) e LOAD_MIGRATE_IMAGE (limiar-migrate:load) — tags próprias, para não trocar a imagem que o
# staging usa; as duas e a porta são gravadas no $LOAD_WORK/.env na 1ª execução —, LOAD_CONNECTS_PER_IP (100000; 600 =
# o valor de produção), CHAOS_KILL_AFTER_SEC (600: depois da rampa de 1.000), CHAOS_AFTER_SEC (180: carga depois do boot).
# Pré-requisitos: docker compose, dotnet 10, openssl, curl e as duas imagens construídas (docs/qa/load-report.md §2).
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO="$(cd "$HERE/../../.." && pwd)"
WORK="${LOAD_WORK:-/tmp/limiar-load}"
PORT="${LOAD_API_PORT:-18080}"
PROJECT=limiar-load
mkdir -p "$WORK"

if [ ! -f "$WORK/.env" ]; then
  umask 077
  cat > "$WORK/.env" <<EOF
COMPOSE_PROFILES=db
ASPNETCORE_ENVIRONMENT=Staging
JWT_KEY=$(openssl rand -hex 32)
PLAYER_DIRECTORY_SECRET=$(openssl rand -base64 32)
DEVICE_PEPPER=$(openssl rand -hex 32)
POSTGRES_PASSWORD=$(openssl rand -hex 24)
LIMIAR_OWNER_PASSWORD=$(openssl rand -hex 24)
LIMIAR_APP_PASSWORD=$(openssl rand -hex 24)
LIMIAR_API_IMAGE=${LOAD_IMAGE:-limiar-api:load}
LIMIAR_MIGRATE_IMAGE=${LOAD_MIGRATE_IMAGE:-limiar-migrate:load}
LOAD_API_PORT=$PORT
EOF
fi

dc() { docker compose -p "$PROJECT" --env-file "$WORK/.env" -f "$REPO/infra/docker-compose.yml" -f "$HERE/compose.loadtest.yml" "$@"; }
psql_su() { dc exec -T postgres psql -U postgres -d limiar -q "$@"; }
jwt_key() { sed -n 's/^JWT_KEY=//p' "$WORK/.env"; }
api_id() { dc ps -a -q api; }
log() { echo "[loadtest] $*" >&2; }

wait_healthy() {
  local deadline=$((SECONDS + ${1:-120}))
  until curl -fsS "http://127.0.0.1:$PORT/health" >/dev/null 2>&1; do
    [ $SECONDS -lt $deadline ] || { log "api não respondeu /health"; dc logs --tail 50 api >&2; return 1; }
    sleep 1
  done
}

# `up -d` de novo antes de medir: se LOAD_CONNECTS_PER_IP mudou, a api é recriada AGORA, e não no boot depois do kill
# (o que trocaria o container no meio da medida).
start_api() {
  dc up -d api
  wait_healthy
}

check() {
  local label="${1:-check}" out
  out="$(psql_su -f - < "$HERE/sql/conservation.sql")"
  printf '%s\n' "$out" > "$WORK/conservation-$label.txt"
  log "conservação ($label): $(echo "$out" | tr '\n' ' ')"
  grep -q '^ok=true$' <<<"$out"
}

kv() { sed -n "s/^$2=//p" "$WORK/conservation-$1.txt"; }

# A conservação no banco só fecha em repouso: durante a mão, o pote de quem saiu no meio dela está só na memória da
# mesa até o fim da mão (o escrow é gravado por mão). Depois da carga, espera as mesas fecharem (escrow vazio).
quiesce() {
  local deadline=$((SECONDS + ${1:-120})) rows
  while rows=$(psql_su -tA -c 'SELECT count(*) FROM table_escrow'); [ "$rows" != 0 ]; do
    [ $SECONDS -lt $deadline ] || { log "ainda há $rows escrow(s) depois da carga"; return 0; }
    sleep 2
  done
}

loadtest() {
  (cd "$REPO/backend" && dotnet run -c Release --project tests/Limiar.LoadTest -- \
    --url "http://127.0.0.1:$PORT" --jwt-key "$(jwt_key)" --users-file "$WORK/users.txt" \
    --rss-docker "$(api_id)" "$@")
}

case "${1:-}" in
  up)
    dc up -d postgres
    dc run --rm migrate
    dc up -d api
    wait_healthy
    log "api em http://127.0.0.1:$PORT (container $(api_id))"
    ;;
  seed)
    n="${2:-1000}"
    psql_su -v n="$n" -v balance="${SEED_BALANCE:-100000}" -f - < "$HERE/sql/seed-users.sql" | grep -E '^[0-9a-f-]{36}$' > "$WORK/users.txt"
    log "$(wc -l < "$WORK/users.txt") usuários em $WORK/users.txt"
    ;;
  check) check "${2:-check}" ;;
  load)
    shift
    start_api
    loadtest --out "$WORK/load-report.json" "$@" && load_ok=true || load_ok=false
    quiesce
    check after-load && [ "$load_ok" = true ]
    ;;
  chaos)
    shift
    kill_after="${CHAOS_KILL_AFTER_SEC:-600}"
    after="${CHAOS_AFTER_SEC:-180}"
    start_api
    check before-load
    loadtest --chaos-window --duration-min "$(awk "BEGIN{print ($kill_after + 30 + $after) / 60}")" \
      --out "$WORK/chaos-report.json" "$@" > "$WORK/chaos-load.log" 2>&1 &
    load_pid=$!
    sleep "$kill_after"
    id="$(api_id)"
    # Sem reinício automático no instante do kill: a leitura do banco abaixo tem de ver o estado da queda, antes do
    # crash recovery. O restart: unless-stopped volta no `up -d` do boot.
    docker update --restart=no "$id" >/dev/null
    log "docker kill $id (mesas ativas: $(psql_su -tA -c 'SELECT count(DISTINCT table_id) FROM table_escrow'))"
    docker kill "$id" >/dev/null
    sleep 2
    check at-kill || true   # com escrow pendente, ok depende só do total; o que importa é system e escrow_rows
    psql_su -tA -c "SELECT table_id || ':' || seat || ':' || hand_number || ':' || COALESCE(user_id::text, 'bot') || ':' || stack FROM table_escrow ORDER BY 1" > "$WORK/escrow-at-kill.txt"
    sleep 5
    boot_start=$SECONDS
    dc up -d api
    wait_healthy
    log "boot em $((SECONDS - boot_start)) s; $(dc logs api 2>&1 | grep -E 'Crash recovery' | tail -1)"
    check after-boot || true
    # LED-05: todo escrow da hora do kill foi devolvido (nenhuma das linhas sobrou), uma operação crash por linha, o
    # que foi devolvido = o que estava em escrow, e o total do sistema não mudou.
    psql_su -tA -c "SELECT table_id || ':' || seat || ':' || hand_number || ':' || COALESCE(user_id::text, 'bot') || ':' || stack FROM table_escrow ORDER BY 1" > "$WORK/escrow-after-boot.txt"
    leftover=$(comm -12 "$WORK/escrow-at-kill.txt" "$WORK/escrow-after-boot.txt" | wc -l)
    rows=$(kv at-kill escrow_rows); escrow=$(kv at-kill escrow)
    ops=$(( $(kv after-boot crash_ops) - $(kv before-load crash_ops) ))
    refunded=$(( $(kv after-boot crash_refund_users) + $(kv after-boot crash_refund_house) - $(kv before-load crash_refund_users) - $(kv before-load crash_refund_house) ))
    led05=true
    [ "$leftover" -eq 0 ] || { log "LED-05: $leftover escrow(s) da queda continuam no banco"; led05=false; }
    [ "$ops" -eq "$rows" ] || { log "LED-05: $ops operações crash para $rows escrows"; led05=false; }
    [ "$refunded" -eq "$escrow" ] || { log "LED-05: devolvido $refunded ≠ escrow $escrow"; led05=false; }
    [ "$(kv at-kill system)" = "$(kv after-boot system)" ] || { log "LED-05: system $(kv at-kill system) → $(kv after-boot system)"; led05=false; }
    [ "$(kv after-boot ok)" = true ] || { log "LED-05: conservação reprovada depois do boot"; led05=false; }
    log "LED-05: escrows na queda=$rows (fichas $escrow), operações crash=$ops, devolvido=$refunded, sobraram=$leftover → $led05"
    wait "$load_pid" && load_ok=true || load_ok=false
    quiesce
    check after-load && final_ok=true || final_ok=false
    printf '{"led05": %s, "escrowRowsAtKill": %s, "escrowAtKill": %s, "crashOps": %s, "refunded": %s, "leftover": %s, "systemAtKill": %s, "systemAfterBoot": %s, "conservationAfterLoad": %s, "loadOk": %s}\n' \
      "$led05" "$rows" "$escrow" "$ops" "$refunded" "$leftover" "$(kv at-kill system)" "$(kv after-boot system)" "$final_ok" "$load_ok" | tee "$WORK/chaos-summary.json"
    [ "$led05" = true ] && [ "$final_ok" = true ]
    ;;
  down) dc down -v ;;
  *) sed -n '2,18p' "$0"; exit 2 ;;
esac
