#!/usr/bin/env bash
# Teste do deploy.sh sem VPS: git de verdade em pasta temporária; docker, backup, monitor, papéis e smoke falsos.
# Uso: ./test-deploy.sh  (sai 0 se passar). Precisa de git e flock (Linux): roda no CI.
set -uo pipefail
here=$(cd "$(dirname "$0")" && pwd)
t=$(mktemp -d); trap 'rm -rf "$t"' EXIT
fails=0
export GIT_CONFIG_GLOBAL="$t/gitconfig" GIT_CONFIG_NOSYSTEM=1
git config --global user.name teste; git config --global user.email teste@teste.invalid
git config --global init.defaultBranch main; git config --global advice.detachedHead false

mkdir -p "$t/bin"
cat > "$t/bin/docker" <<'FAKE'
#!/usr/bin/env bash
echo "docker $*" >> "$CHAMADAS"
sub="$*"
[[ -z ${QUEBRA:-} || $sub != *"$QUEBRA"* ]] || { echo "segredo-da-saida-do-docker"; exit 1; }
# Como no compose de verdade: `--profile` na linha de comando desliga o COMPOSE_PROFILES=db do .env, e o migrate depende do postgres.
[[ $sub != *--profile* || $sub == *"--profile db"* ]] || { echo "service \"migrate\" depends on undefined service \"postgres\""; exit 1; }
case $sub in
  *"ps -q api") echo c1 ;;
  *".Image}}"*) echo sha256:antiga ;;
  *Health*) if [[ -n ${DOENTE:-} && $(grep -c "docker compose up -d api" "$CHAMADAS") == 1 ]]; then echo starting; else echo healthy; fi ;;
  *admin/drain*) n=$(grep -c admin/drain "$CHAMADAS"); echo "{\"draining\":true,\"tables\":$(( n < 3 ? 3 - n : 0 )),\"notified\":1}" ;;
  *logs*) echo "log com dado de mesa" ;;
esac
FAKE
cat > "$t/passo" <<'FAKE'
#!/usr/bin/env bash
echo "$(basename "$0")" >> "$CHAMADAS"; echo "detalhe-interno de $(basename "$0")"
v="SAI_$(basename "$0" .sh | tr - _)"; exit "${!v:-0}"
FAKE
chmod +x "$t/bin/docker" "$t/passo"
export PATH="$t/bin:$PATH" DEPLOY_SLEEP=0 DEPLOY_DRAIN_SLEEP=0 DEPLOY_HEALTH_TRIES=3

# Origem com 2 commits; a "VPS" parada no 1º.
novo() {
  rm -rf "$t/origem" "$t/vps" "$t/estado"; : > "$t/chamadas"; export CHAMADAS="$t/chamadas" DEPLOY_STATE_DIR="$t/estado" DEPLOY_LOG="$t/deploy.log"
  rm -f "$DEPLOY_LOG"
  git init -q "$t/origem"; mkdir -p "$t/origem/infra"/{backup,monitor,postgres}
  cp "$here/deploy.sh" "$t/origem/infra/"
  for f in backup/pg_dump.sh monitor/integrity-watch.sh postgres/verify-roles.sh smoke.sh; do cp "$t/passo" "$t/origem/infra/$f"; done
  echo .env > "$t/origem/.gitignore"
  git -C "$t/origem" add -A; git -C "$t/origem" commit -qm um; um=$(git -C "$t/origem" rev-parse HEAD)
  git clone -q "$t/origem" "$t/vps"; echo "ASPNETCORE_ENVIRONMENT=${1:-Staging}" > "$t/vps/infra/.env"
  echo dois > "$t/origem/dois"; git -C "$t/origem" add -A; git -C "$t/origem" commit -qm dois; dois=$(git -C "$t/origem" rev-parse HEAD)
}
roda() { out=$("$t/vps/infra/deploy.sh" "$@" 2>&1); rc=$?; }
ok() { if eval "$2"; then echo "ok   $1"; else echo "FAIL $1 (rc=$rc)"; echo "$out" | sed 's/^/     /'; fails=$((fails + 1)); fi; }
chamou() { grep -qF -- "$1" "$CHAMADAS"; }
linha() { grep -nF -- "$1" "$CHAMADAS" | "${2:-head}" -1 | cut -d: -f1; }
no_ar() { cat "$t/estado/no-ar" 2>/dev/null; }

novo; roda "$dois"
ok "deploy inteiro sai 0 e grava o commit" '[[ $rc == 0 && $(no_ar) == "$dois" && $(git -C "$t/vps" rev-parse HEAD) == "$dois" ]]'
ok "ordem: backup, imagens, drain, monitor, para, migra, sobe, confere" '
  a=($(linha pg_dump.sh) $(linha " build ") $(linha admin/drain) $(linha integrity-watch.sh) $(linha "stop api") $(linha "run --rm -T migrate") $(linha "up -d api") $(linha verify-roles.sh) $(linha smoke.sh))
  [[ ${#a[@]} == 9 && "${a[*]}" == "$(printf "%s\n" "${a[@]}" | sort -n | xargs)" ]]'
ok "esperou as mesas fecharem" '[[ $(grep -c admin/drain "$CHAMADAS") == 3 ]]'
ok "nada interno sai para o log público" '[[ $out != *detalhe-interno* ]] && grep -q detalhe-interno "$DEPLOY_LOG"'
ok "o log da VPS é só do dono" '[[ $(stat -c %a "$DEPLOY_LOG") == 600 ]]'
: > "$CHAMADAS"; roda "$dois"
ok "o mesmo commit de novo não faz nada" '[[ $rc == 0 && ! -s "$CHAMADAS" ]]'
roda "$um"; ok "commit mais velho não faz nada" '[[ $rc == 0 && ! -s "$CHAMADAS" ]]'

novo
for pedido in "" "main" "$dois; id" "--continuar" "--continuar $dois" "${dois:0:39}" "$dois
id" '$(id)'; do roda "$pedido"; ok "recusa o pedido $(printf %q "$pedido")" '[[ $rc == 2 && ! -s "$CHAMADAS" ]]'; done
git -C "$t/origem" checkout -q -b outra; echo x > "$t/origem/x"; git -C "$t/origem" add -A; git -C "$t/origem" commit -qm fora
fora=$(git -C "$t/origem" rev-parse HEAD); git -C "$t/vps" fetch -q origin outra
roda "$fora"; ok "recusa commit fora da main" '[[ $rc == 2 && ! -s "$CHAMADAS" ]]'
echo mexido >> "$t/vps/infra/smoke.sh"; roda "$dois"; ok "recusa arquivo alterado à mão" '[[ $rc == 2 && ! -s "$CHAMADAS" ]]'
novo Production; roda "$dois"; ok "recusa produção" '[[ $rc == 2 && ! -s "$CHAMADAS" ]]'
novo; mkdir -p "$t/estado"; ( flock 9; sleep 3 ) 9>"$t/estado/.trava" & sleep .5; roda "$dois"
ok "recusa dois deploys ao mesmo tempo" '[[ $rc == 2 && ! -s "$CHAMADAS" ]]'; wait

novo; SAI_pg_dump=1 roda "$dois"
ok "sem backup, nada muda" '[[ $rc == 1 && $(git -C "$t/vps" rev-parse HEAD) == "$um" ]] && ! chamou docker'
novo; QUEBRA=" build " roda "$dois"
ok "imagem que não monta: a api antiga nem para" '[[ $rc == 1 && -z $(no_ar) ]] && ! chamou "stop api" && ! chamou admin/drain'
novo; QUEBRA=admin/drain roda "$dois"
ok "drain sem resposta: não troca" '[[ $rc == 1 ]] && chamou "restart api" && ! chamou "stop api"'
novo; SAI_integrity_watch=2 roda "$dois"
ok "monitor sem ler o log: guarda o log, desfaz o drain e não troca" '[[ $rc == 1 ]] && chamou "restart api" && ! chamou "stop api" && ls "$t"/estado/api-2*.log >/dev/null'
novo; SAI_integrity_watch=1 roda "$dois"
ok "monitor com alerta: guarda o log e segue" '[[ $rc == 0 && $(stat -c %a "$t"/estado/api-2*.log) == 600 ]]'

volta='[[ $rc == 1 && -z $(no_ar) ]] && chamou "tag sha256:antiga limiar-api:antes" && chamou "tag limiar-api:antes limiar-api:local" && [[ $out == *"a versão anterior está no ar"* && $out != *segredo* ]]'
novo; QUEBRA="run --rm -T migrate" roda "$dois"; ok "migração falhou: volta a anterior" "$volta"
novo; DOENTE=1 roda "$dois"; ok "api nova doente: volta a anterior" "$volta"
novo; SAI_verify_roles=1 roda "$dois"; ok "papéis errados: volta a anterior" "$volta"
novo; SAI_smoke=1 roda "$dois"; ok "smoke falhou: volta a anterior" "$volta"
: > "$CHAMADAS"; roda "$dois"; ok "e o mesmo commit pode ser tentado de novo" '[[ $rc == 0 && $(no_ar) == "$dois" ]]'

(( fails == 0 )) && echo "Tudo ok." || { echo "$fails falha(s)"; exit 1; }
