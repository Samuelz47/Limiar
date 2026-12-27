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
  # Só para o pg_dump.sh de verdade (backup ocupado).
  *"pg_restore --list"*) cat >/dev/null
    for tb in chip_ledger house_ledger wallets table_escrow wallet_operations; do echo "1; 0 0 TABLE public $tb limiar_owner"; done ;;
  *to_regprocedure*) echo t ;;
  *limiar_restore_hold*) echo aberta ;;
  *" pg_dump "*) echo PGDMP-de-teste ;;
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

# As variáveis são lidas dentro das condições em aspas simples (o `eval` do `ok`).
# shellcheck disable=SC2016,SC2034
{
# SEC-R282-02: tags com o nome da branch não enganam nem travam o deploy.
novo; git -C "$t/origem" tag main "$um"; roda "$dois"
ok "uma tag main no repositório não trava o deploy" '[[ $rc == 0 && $(no_ar) == "$dois" ]]'
novo; git -C "$t/origem" checkout -q -b outra; echo x > "$t/origem/x"; git -C "$t/origem" add -A; git -C "$t/origem" commit -qm fora
fora=$(git -C "$t/origem" rev-parse HEAD); git -C "$t/vps" fetch -q origin outra; git -C "$t/vps" tag origin/main "$fora"
roda "$fora"; ok "uma tag origin/main na VPS não aprova commit de fora" '[[ $rc == 2 && ! -s "$CHAMADAS" && $(git -C "$t/vps" rev-parse HEAD) == "$um" ]]'

# SEC-R282-03: com o pg_dump.sh de verdade e outro backup segurando a trava.
com_backup() { # prazo da espera do deploy, segundos que o outro backup dura
  novo
  cp "$here/backup/pg_dump.sh" "$here/backup/restore-hold.sh" "$t/origem/infra/backup/"
  git -C "$t/origem" add -A; git -C "$t/origem" commit -qm backup; tres=$(git -C "$t/origem" rev-parse HEAD)
  git -C "$t/vps" pull -q --ff-only     # a VPS já tem o pg_dump.sh de verdade
  echo quatro > "$t/origem/quatro"; git -C "$t/origem" add -A; git -C "$t/origem" commit -qm quatro; quatro=$(git -C "$t/origem" rev-parse HEAD)
  rm -rf "$t/backups" "$t/trava-pega"; mkdir -p "$t/backups"
  ( flock 9; : > "$t/trava-pega"; exec sleep "$2" ) 9>"$t/backups/.lock" &
  until [[ -e $t/trava-pega ]]; do sleep .05; done
  BACKUP_DIR="$t/backups" BACKUP_ALLOW_LOCAL_ONLY=1 DEPLOY_BACKUP_WAIT=$1 roda "$quatro"
  wait
}
dumps() { find "$t/backups" -name 'limiar-*.dump' | wc -l; }
com_backup 30 2
ok "backup ocupado: espera e faz o dump antes de migrar" '[[ $rc == 0 && $(dumps) == 1 && $(no_ar) == "$quatro" && $(linha " pg_dump ") -lt $(linha "run --rm -T migrate") ]]'
com_backup 1 4
ok "backup que não termina no prazo: nada muda" '
  [[ $rc == 1 && $(dumps) == 0 && -z $(no_ar) && $(git -C "$t/vps" rev-parse HEAD) == "$tres" ]] && ! chamou " build " && ! chamou "run --rm -T migrate" && ! chamou "stop api"'

# SEC-R282-04: pasta só do root (também a que já existia com 755) e cópias de log com prazo.
novo; roda "$dois"; ok "pasta de estado nova é 700" '[[ $(stat -c %a "$t/estado") == 700 ]]'
novo; mkdir -p "$t/estado"; chmod 755 "$t/estado"
for f in api-20200101T000000Z.log api-falha.log; do echo velho > "$t/estado/$f"; touch -d '31 days ago' "$t/estado/$f"; done
echo novo > "$t/estado/api-20990101T000000Z.log"; touch -d '29 days ago' "$t/estado/api-20990101T000000Z.log"
echo "$um" > "$t/estado/outro"; touch -d '90 days ago' "$t/estado/outro"
roda "$dois"
ok "pasta de estado que era 755 vira 700" '[[ $(stat -c %a "$t/estado") == 700 ]]'
ok "cópias de log com mais de 30 dias saem; o resto fica" '
  [[ ! -e $t/estado/api-20200101T000000Z.log && ! -e $t/estado/api-falha.log && -e $t/estado/api-20990101T000000Z.log && -e $t/estado/outro ]]'

# SEC-R282-08: o log público é o mesmo com e sem alerta do monitor.
publico() { sed -E 's/^[0-9TZ:-]+ //; s/[0-9a-f]{40}/C/g' <<<"$out"; }
novo; roda "$dois"; sem=$(publico)
novo; SAI_integrity_watch=1 roda "$dois"
ok "o log público não diz se o monitor alertou" '[[ $(publico) == "$sem" ]] && grep -q "o monitor saiu 1" "$DEPLOY_LOG"'
novo; SAI_integrity_watch=2 roda "$dois"
ok "nem quando o monitor não lê o log" '[[ $out != *monitor\ não* && $out != *"o monitor saiu"* ]]'

# SEC-R282-05: o botão (conferir-ci.sh) só passa o que o ci-backend aprovou. `gh` falso: devolve o commit do último verde.
cat > "$t/bin/gh" <<'FAKE'
#!/usr/bin/env bash
[[ ${VERDE-} != erro ]] || exit 1
[[ $* == *"workflows/ci-backend.yml/runs?branch=main&event=push&status=success"* ]] || exit 1
if [[ -n ${VERDE-} ]]; then echo "{\"workflow_runs\":[{\"head_sha\":\"$VERDE\"}]}"; else echo '{"workflow_runs":[]}'; fi
FAKE
chmod +x "$t/bin/gh"
r="$t/ci"; rm -rf "$r"; git init -q "$r"; mkdir -p "$r/.github/workflows" "$r/backend" "$r/infra" "$r/docs"
printf 'on:\n  push:\n    paths: ["backend/**", "infra/smoke.sh", ".github/workflows/ci-backend.yml"]\n' > "$r/.github/workflows/ci-backend.yml"
salva() { git -C "$r" add -A; git -C "$r" commit -qm "$1"; git -C "$r" rev-parse HEAD; }
echo 1 > "$r/backend/a"; verde=$(salva um)
echo 2 > "$r/docs/b"; docs=$(salva docs)
echo 3 > "$r/backend/a"; codigo=$(salva codigo)
echo 1 > "$r/backend/a"; revertido=$(salva revertido)
echo 4 > "$r/infra/smoke.sh"; smoke=$(salva smoke)
botao() { out=$(cd "$r" && GITHUB_REPOSITORY=dono/repo DEPLOY_STAGING=${PAUSA-ligado} VERDE=${2-$verde} bash "$here/conferir-ci.sh" "$1" 2>&1); rc=$?; }
botao "$verde";     ok "botão: o commit verde passa" '[[ $rc == 0 ]]'
botao "$docs";      ok "botão: topo sem execução própria, só com docs, passa" '[[ $rc == 0 ]]'
botao "$codigo";    ok "botão: código sem CI verde (rodando, vermelho ou [skip ci]) é recusado" '[[ $rc == 1 && $out == *"ainda não aprovou"* ]]'
botao "$revertido"; ok "botão: código revertido para o que foi testado passa" '[[ $rc == 0 ]]'
botao "$smoke";     ok "botão: arquivo novo da lista também conta" '[[ $rc == 1 ]]'
PAUSA=desligado botao "$verde"; ok "botão: obedece à pausa" '[[ $rc == 1 && $out == *pausado* ]]'
botao "$verde" "";  ok "botão: sem execução verde, recusa" '[[ $rc == 1 ]]'
botao "$verde" erro; ok "botão: sem resposta do GitHub, recusa" '[[ $rc == 1 ]]'
botao "$verde" 0000000000000000000000000000000000000000; ok "botão: commit verde que não está no clone, recusa" '[[ $rc == 1 ]]'
botao main;         ok "botão: pedido que não é um commit é recusado" '[[ $rc == 1 ]]'
# SEC-R295-02: encolher a lista não libera o que saiu dela; lista que não dá para ler recusa.
printf 'on:\n  push:\n    paths: ["backend/**"]\n' > "$r/.github/workflows/ci-backend.yml"
echo 5 > "$r/infra/smoke.sh"; encolhida=$(salva encolhida)
botao "$encolhida"; ok "botão: lista que deixou de citar o ci-backend.yml não libera" '[[ $rc == 1 && $out == *"ainda não aprovou"* ]]'
printf 'on:\n  push:\n    paths:\n      - backend/**\n' > "$r/.github/workflows/ci-backend.yml"; ilegivel=$(salva ilegivel)
echo 9 > "$r/backend/a"; depois=$(salva depois)
botao "$depois" "$ilegivel"; ok "botão: lista ilegível recusa" '[[ $rc == 1 && $out == *"não li a lista"* ]]'
# A lista que o botão lê é a mesma do push e do `mudou` de verdade.
w="$here/../.github/workflows/ci-backend.yml"
ok "ci-backend: a lista do push e a do mudou são iguais" '
  diff <(sed -n "s/^ *paths: \(\[.*\]\) *$/\1/p" "$w" | jq -r ".[]") <(sed -n "s/^ *\x27:(glob)\(.*\)\x27$/\1/p" "$w")'
}

# SEC-R295-01: as proteções dos workflows. (a) O script do passo `ver` (job `mudou`) dos três, rodado de verdade.
wf="$here/../.github/workflows"
m="$t/mudou"; rm -rf "$m"; git init -q "$m"; git -C "$m" commit -q --allow-empty -m base
mkdir "$m/docs"; echo x > "$m/docs/x"; git -C "$m" add -A; git -C "$m" commit -qm docs
mudou() { # script evento destino
  out=$(cd "$m" && EVENTO=$2 DESTINO=$3 GITHUB_OUTPUT=/dev/null bash -e "$1" 2>&1); rc=$?
}
# shellcheck disable=SC2016
for n in backend mobile site; do
  awk '/- id: ver$/ { passo = 1 }
       passo && /^ +run: \|$/ { match($0, /^ +/); base = RLENGTH; corpo = 1; next }
       corpo { if ($0 != "" && (match($0, /^ +/) ? RLENGTH : 0) <= base) exit; print substr($0, base + 3) }' \
    "$wf/ci-$n.yml" > "$t/ver.sh"
  mudou "$t/ver.sh" pull_request main;  ok "ci-$n: PR para a main só com docs não roda" '[[ $rc == 0 && $out == "roda=nao" ]]'
  mudou "$t/ver.sh" pull_request outra; ok "ci-$n: PR para outra branch roda tudo" '[[ $rc == 0 && $out == "roda=sim" ]]'
  mudou "$t/ver.sh" push "";            ok "ci-$n: push roda" '[[ $rc == 0 && $out == "roda=sim" ]]'
done

# (b) O que não pode sumir do deploy-staging.yml, com o texto exato. Mudou de propósito? Mude aqui junto.
d="$wf/deploy-staging.yml"
# bloco <job> <chave>: a chave do job e as linhas mais fundas que ela, sem os comentários.
bloco() {
  awk -v job="  $1:" -v chave="    $2:" '
    $0 == job { dentro = 1; next }
    dentro && /^  [^ ]/ { exit }
    dentro && index($0, chave) == 1 { b = 1; print; next }
    b { if ($0 !~ /^      /) exit; if ($0 !~ /^ +#/) print }' "$d"
}
# shellcheck disable=SC2034
esperado_if=$(cat <<'FIM'
    if: >-
      !cancelled() &&
      github.ref == 'refs/heads/main' &&
      vars.DEPLOY_STAGING == 'ligado' &&
      ((github.event_name == 'workflow_dispatch' && needs.botao.result == 'success') ||
       (github.event_name == 'workflow_run' && needs.botao.result == 'skipped' &&
        github.event.workflow_run.conclusion == 'success' &&
        github.event.workflow_run.event == 'push' &&
        github.event.workflow_run.head_repository.full_name == github.repository))
FIM
)
# shellcheck disable=SC2034
esperado_fila=$(cat <<'FIM'
    concurrency:
      group: deploy-staging
      cancel-in-progress: false
      queue: max
FIM
)
# shellcheck disable=SC2016
{
out=$(bloco deploy if); ok "deploy-staging: o if do deploy é o esperado" '[[ $out == "$esperado_if" ]]'
out=$(bloco deploy concurrency); ok "deploy-staging: fila sem cancelamento" '[[ $out == "$esperado_fila" ]]'
out=$(bloco deploy needs); ok "deploy-staging: o deploy depende do botao" '[[ $out == "    needs: botao" ]]'
ok "deploy-staging: sem permissão no topo" 'grep -qx "permissions: {}" "$d"'
out=$(bloco deploy environment | sed "s/ *#.*//"); ok "deploy-staging: segredos só no ambiente staging" '[[ $out == "    environment: staging" ]]'
# shellcheck disable=SC2034
esperado_botao="    if: github.event_name == 'workflow_dispatch' && github.ref == 'refs/heads/main'"
out=$(bloco botao if); ok "deploy-staging: o botao só na main" '[[ $out == "$esperado_botao" ]]'
ok "deploy-staging: o botao confere o CI" 'grep -qx "        run: bash infra/conferir-ci.sh \"\$GITHUB_SHA\"" "$d"'
}

(( fails == 0 )) && echo "Tudo ok." || { echo "$fails falha(s)"; exit 1; }
