#!/usr/bin/env bash
# Teste do deploy-producao.sh sem VPS (M4-T46): git de verdade, com o clone do staging (que roda o deploy.sh de verdade) e o da
# produção lado a lado, como em /srv. docker, curl, backup, monitor, papéis e smoke são falsos; só o `docker compose config` da
# conferência do ambiente vai ao docker de verdade. Uso: ./test-deploy-producao.sh (sai 0 se passar). Precisa de git, flock, perl,
# `script` e docker compose, em Linux: roda no CI.
# As variáveis são lidas dentro das condições em aspas simples (o `eval` do `ok`).
# shellcheck disable=SC2016,SC2034
set -uo pipefail
here=$(cd "$(dirname "$0")" && pwd)
t=$(mktemp -d) || exit 1; t=$(cd "$t" && pwd -P); trap 'rm -rf "${t:?}"' EXIT
fails=0; out=""; rc=0
export GIT_CONFIG_GLOBAL="$t/gitconfig" GIT_CONFIG_NOSYSTEM=1
git config --global user.name teste; git config --global user.email teste@teste.invalid
git config --global init.defaultBranch staging; git config --global advice.detachedHead false
docker_real=$(command -v docker) || { echo "falta o docker (só para o compose config)" >&2; exit 2; }
bash_real=$(command -v bash); sleep_real=$(command -v sleep)

# A produção descarta as variáveis do terminal: os falsos leem o que o teste quer de um arquivo, e não do ambiente.
mkdir -p "$t/bin"
falso() { printf '#!%s\nt=%q\n. "$t/falso.env"\n' "$bash_real" "$t"; cat; }
falso > "$t/bin/docker" <<FAKE
[[ \$* != "compose --profile * config" ]] || exec "$docker_real" "\$@"
FAKE
cat >> "$t/bin/docker" <<'FAKE'
echo "docker $*" >> "$t/chamadas"
sub="$*"
# Ponto em que o teste aperta Ctrl+C: como o docker compose (Go), volta a tratar o INT mesmo que o tenha herdado ignorado.
ponto() { perl -e '$SIG{INT} = $SIG{QUIT} = "DEFAULT"; open my $f, ">", $ARGV[0]; close $f; sleep 2' "$t/no-ponto" || exit 1; }
[[ -z ${QUEBRA:-} || $sub != *"$QUEBRA"* ]] || { echo "saida-do-docker"; exit 1; }
if [[ $sub == *admin/drain* && ${PONTO:-} == drain ]]; then ponto; fi
if [[ $sub == *"stop api"* ]]; then stty -a < /dev/tty > "$t/modos-durante" 2>/dev/null; perl -e 'print join(" ", map { $SIG{$_} // "-" } qw(INT QUIT TSTP)), "\n"' > "$t/sinais"; fi
case $sub in
  *"ps -q api") echo c1 ;;
  *".Image}}"*) echo sha256:antiga ;;
  *Health*) if [[ -n ${DOENTE:-} && $(grep -c "docker compose up -d api" "$t/chamadas") == 1 ]]; then echo starting; else echo healthy; fi ;;
  *admin/drain*) n=$(grep -c admin/drain "$t/chamadas"); echo "{\"draining\":true,\"tables\":$(( n < 3 ? 3 - n : 0 ))}" ;;
  *logs*) echo "log com dado de mesa" ;;
esac
FAKE
falso > "$t/bin/curl" <<'FAKE'
if [[ $* == *"-K -"* ]]; then   # o Telegram: a URL vem pelo stdin
  echo "telegram $* $(cat)" >> "$t/chamadas"
  if [[ -n ${TG_FALHA:-} ]]; then printf '{"ok":false}\n500'; else printf '{"ok":true}\n200'; fi
  exit 0
fi
echo "curl $*" >> "$t/chamadas"
[[ $* == *"https://api.github.com/repos/Samuelz47/Limiar/actions/workflows/ci-backend.yml/runs?branch="* && $* != *Authorization* ]] || exit 22
lista=${VERDE_STAGING-}
[[ $* != *"branch=main&event=push&status=success&per_page=100"* ]] || lista=${VERDE_MAIN-}
[[ $lista != erro ]] || exit 22
printf '{"workflow_runs": ['
for s in $lista; do printf '{"head_sha": "%s"},' "$s"; done
printf '{}]}\n'
FAKE
printf '#!%s\ncase ${1:-} in 2|20) exit 0 ;; esac\nexec %q "$@"\n' "$bash_real" "$sleep_real" > "$t/bin/sleep"
falso > "$t/passo" <<'FAKE'
n=$(basename "$0"); echo "$n" >> "$t/chamadas"; echo "detalhe-interno de $n"
if [[ $n == smoke.sh && ${PONTO:-} == smoke ]]; then
  perl -e '$SIG{INT} = $SIG{QUIT} = "DEFAULT"; open my $f, ">", $ARGV[0]; close $f; sleep 2' "$t/no-ponto" || exit 1
fi
v="SAI_$(basename "$0" .sh | tr - _)"; exit "${!v:-0}"
FAKE
{ printf '#!%s\n[[ ${1:-} != --avisar ]] || exec "$(dirname "$0")/real.sh" "$@"\n' "$bash_real"; sed 1d "$t/passo"; } > "$t/monitor"
chmod +x "$t"/bin/* "$t/passo" "$t/monitor"
export PATH="$t/bin:$PATH"

stag=$t/srv/limiar; prod=$t/srv/limiar-prod; o=$t/origem
grava_falso() {
  local v
  for v in VERDE_STAGING VERDE_MAIN QUEBRA DOENTE TG_FALHA PONTO SAI_pg_dump SAI_integrity_watch SAI_verify_roles SAI_smoke; do
    [[ -z ${!v+x} ]] || printf '%s=%q\n' "$v" "${!v}"
  done > "$t/falso.env"
}
salva() { git -C "$o" add -A; git -C "$o" commit -qm "$1"; git -C "$o" rev-parse HEAD; }
# Na origem: o que o PR da staging para a main faz (só por merge commit).
promove() { git -C "$o" checkout -q main; git -C "$o" merge -q --no-ff -m "staging na main" staging; git -C "$o" rev-parse HEAD; git -C "$o" checkout -q staging; }
# O deploy.sh do staging, num terminal, com o ci-backend verde no commit pedido e a confirmação certa.
no_staging() { local VERDE_STAGING=$1; grava_falso; no_pty "${1:0:7}" "$stag/infra/deploy.sh" "$1"; }
no_pty() { # respostas, comando…
  local r=$1 cmd; shift
  # O código de saída é gravado pelo próprio terminal: o do `script` não é o do comando em todo Linux.
  cmd="$(printf '%q ' "$@"); echo \$? > $(printf %q "$t/saiu"); stty -a > $(printf %q "$t/modos")"
  rm -f "$t/saiu" "$t/modos"
  # Substituição de processo, e não pipe: o teste não espera o `sleep` que segura a entrada aberta.
  SHELL=$bash_real script -qec "$cmd" /dev/null > "$t/tela" 2>&1 < <(exec 2>/dev/null; [[ -n ${SEM_DIGITAR:-} ]] || printf '%s\n' "$r"; exec sleep 20)
  rc=$(cat "$t/saiu" 2>/dev/null || echo sem-saida); out=$(cat "$t/tela"); out=${out//$'\r'/}
}

env_producao() {
  sed -E -e "s/^(JWT_KEY|PLAYER_DIRECTORY_SECRET|DEVICE_PEPPER|POSTGRES_PASSWORD|LIMIAR_OWNER_PASSWORD|LIMIAR_APP_PASSWORD)=\$/\1=SEGREDO-\1/" \
    -e "s|^BACKUP_DIR=.*|BACKUP_DIR=$t/backups|" -e "s|^ALERT_STATE_DIR=.*|ALERT_STATE_DIR=$t/monitor-estado|" \
    -e "s|^ALERT_LOG=.*|ALERT_LOG=$t/alertas|" -e "s|^DEPLOY_STATE_DIR=.*|DEPLOY_STATE_DIR=$t/estado|" \
    -e "s|^DEPLOY_LOG=.*|DEPLOY_LOG=$t/deploy.log|" "$here/.env.producao.example"
  printf 'TELEGRAM_BOT_TOKEN=1:abc\nTELEGRAM_CHAT_ID=42\n'
}

# Origem em `um` (staging = main); os dois clones nela; `dois` sobe no staging pelo deploy.sh e vai à main por merge commit ($m).
novo() {
  rm -rf "${t:?}/origem" "${t:?}/srv" "${t:?}/estado" "${t:?}/estado-staging" "$t/deploy.log" "$t/pwn"; : > "$t/chamadas"; : > "$t/falso.env"
  git init -q "$o"; mkdir -p "$o/infra"/{backup,monitor,postgres} "$o/backend" "$o/docs" "$o/.github/workflows"
  cp "$here/deploy.sh" "$here/deploy-producao.sh" "$here/deploy-comum.sh" "$here/conferir-ambiente.sh" "$here/docker-compose.yml" "$o/infra/"
  cp "$here/monitor/integrity-watch.sh" "$o/infra/monitor/real.sh"
  cp "$t/monitor" "$o/infra/monitor/integrity-watch.sh"
  for f in backup/pg_dump.sh postgres/verify-roles.sh smoke.sh; do cp "$t/passo" "$o/infra/$f"; done
  echo .env > "$o/.gitignore"; echo 1 > "$o/backend/a"; echo 1 > "$o/docs/a"
  printf 'on:\n  push:\n    paths: ["infra/**", "backend/**", ".github/workflows/ci-backend.yml"]\n' > "$o/.github/workflows/ci-backend.yml"
  um=$(salva um); git -C "$o" branch main
  mkdir -p "$t/srv"; git clone -q "$o" "$stag"; git clone -q -b main "$o" "$prod"
  printf 'ASPNETCORE_ENVIRONMENT=Staging\nDEPLOY_STATE_DIR=%s\nDEPLOY_LOG=%s\n' "$t/estado-staging" "$t/deploy-staging.log" > "$stag/infra/.env"
  env_producao > "$prod/infra/.env"
  echo 2 > "$o/backend/a"; dois=$(salva dois)
  no_staging "$dois"; (( rc == 0 )) || { echo "o staging não subiu no preparo (rc=$rc): $out"; exit 1; }
  m=$(promove); : > "$t/chamadas"
  VERDE_STAGING=$dois; unset VERDE_MAIN
}

# Sem terminal. A num terminal de verdade (`script` abre um pty), com as respostas já digitadas, uma por linha.
roda() { grava_falso; out=$("$prod/infra/deploy-producao.sh" "$@" 2>&1 </dev/null); rc=$?; }
a_mao() { # respostas, argumentos…
  local r=$1; shift; grava_falso; no_pty "$r" "$prod/infra/deploy-producao.sh" "$@"
}
# Como a_mao, e depois aperta Ctrl+C e Ctrl+\ (ou as teclas $4) quando o arquivo $2 tiver o texto $3 (ou, sem texto, existir).
# O `timeout` é para o deploy que congela com o Ctrl+S: sem ele, o teste esperaria para sempre.
ctrl_c() { # resposta, arquivo, texto, teclas
  local r=$1 onde=$2 texto=$3 teclas=${4:-'\003\034'}; grava_falso; rm -f "$t/saiu" "$t/no-ponto" "$t/sinais" "$t/modos"; : > "$t/tela"
  SHELL=$bash_real timeout 40 script -qec "trap : INT QUIT; $(printf '%q ' "$prod/infra/deploy-producao.sh" "$m"); echo \$? > $(printf %q "$t/saiu"); stty -a > $(printf %q "$t/modos")" /dev/null > "$t/tela" 2>&1 < <(
    exec 2>/dev/null; printf '%s\n' "$r"
    for _ in $(seq 150); do grep -q "$texto" "$onde" 2>/dev/null || [[ -z $texto && -e $onde ]] && break; "$sleep_real" .1; done
    printf "$teclas"; exec "$sleep_real" 6)
  rc=$(cat "$t/saiu" 2>/dev/null || echo sem-saida); out=$(cat "$t/tela"); out=${out//$'\r'/}
}
terminal_voltou() { grep -qE '(^| )isig' "$t/modos" && grep -qE '(^| )ixon' "$t/modos"; }
ok() { if eval "$2"; then echo "ok   $1"; else echo "FAIL $1 (rc=$rc)"; sed 's/^/     /' <<<"$out"; fails=$((fails + 1)); fi; }
chamou() { grep -qF -- "$1" "$t/chamadas"; }
linha() { grep -nF -- "$1" "$t/chamadas" | head -1 | cut -d: -f1; }
no_ar() { cat "$t/estado/no-ar" 2>/dev/null; }
cabeca() { git -C "$prod" rev-parse HEAD; }
# Nada mudou na produção: nem versão, nem código, nem backup, nem container, nem aviso.
intacto='[[ -z $(no_ar) && $(cabeca) == "$um" ]] && ! chamou pg_dump.sh && ! chamou "docker compose stop" && ! chamou " build " && ! chamou telegram'
recusa() { ok "$1" '[[ $rc == 2 && $out == *"'"$2"'"* ]] && eval "$intacto"'; }

novo; a_mao "${m:0:7}" "$m"
ok "merge commit da staging: sobe e grava o commit" '[[ $rc == 0 && $(no_ar) == "$m" && $(cabeca) == "$m" ]] && grep -qx "$m" "$t/estado/no-ar-historico"'
ok "mostra a versão no ar, a nova, os commits e as migrações, e pede para comparar com o GitHub" '
  [[ $out == *"No ar: $um"* && $out == *"Novo:  $m"* && $out == *" dois"* && $out == *"Migrações novas"* && $out == *"tela do GitHub"* && $out != *detalhe-interno* ]]'
ok "a mesma ordem do staging" '
  a=($(linha pg_dump.sh) $(linha " build ") $(linha admin/drain) $(linha integrity-watch.sh) $(linha "stop api") $(linha "run --rm -T migrate") $(linha "up -d api") $(linha verify-roles.sh) $(linha smoke.sh) $(linha telegram))
  [[ ${#a[@]} == 10 && "${a[*]}" == "$(printf "%s\n" "${a[@]}" | sort -n | xargs)" ]]'
ok "o CI é o da staging" 'chamou "branch=staging&event=push&status=success&per_page=100"'
ok "o aviso do Telegram sai com o commit e sem urgência, e o token fora da linha de comando" '
  grep -q "^telegram .*versão no ar: $m (urgente: não)" "$t/chamadas" && ! grep "^telegram" "$t/chamadas" | sed "s/url = .*//" | grep -q "1:abc"'
ok "nenhum segredo na tela nem no log" '[[ $out != *SEGREDO-* ]] && ! grep -q SEGREDO- "$t/deploy.log"'
: > "$t/chamadas"; a_mao x "$m"; ok "o mesmo commit de novo não faz nada" '[[ $rc == 0 && $out == *"já está no ar"* && ! -s $t/chamadas ]]'
a_mao x "$um"; ok "recusa commit mais velho que o que está no ar" '[[ $rc == 2 && $out == *"mais velho que o que está no ar"* && ! -s $t/chamadas ]]'
: > "$t/chamadas"; a_mao x --urgente motivo "$um"; ok "nem com --urgente" '[[ $rc == 2 && $out == *"mais velho"* && ! -s $t/chamadas ]]'
novo; git -C "$prod" fetch -q origin main; git -C "$prod" merge -q --ff-only "$m"; a_mao x "$um"
ok "recusa commit mais velho que o código da pasta, mesmo sem registro do que está no ar" '[[ $rc == 2 && $out == *"mais velho que o código"* && ! -s $t/chamadas ]]'

# Cada recusa do 03 §7.1.
novo; roda "$m"; recusa "recusa sem terminal" "só num terminal"
ok "sem terminal não cria pasta de estado nem log" '[[ ! -e $t/estado && ! -e $t/deploy.log ]]'
novo; grava_falso; rm -f "$t/saiu"
SHELL=$bash_real script -qec "$(printf '%q ' "$prod/infra/deploy-producao.sh" "$m") > $t/saida 2>&1; echo \$? > $(printf %q "$t/saiu")" /dev/null >/dev/null 2>&1 < <(exec 2>/dev/null; exec sleep 2)
rc=$(cat "$t/saiu" 2>/dev/null || echo sem-saida); out=$(cat "$t/saida")
recusa "recusa com a saída fora do terminal" "só num terminal"
for amb in Staging "" Development; do
  novo; sed "s/^ASPNETCORE_ENVIRONMENT=.*/ASPNETCORE_ENVIRONMENT=$amb/" "$prod/infra/.env" > "$t/e"; cp "$t/e" "$prod/infra/.env"
  a_mao "${m:0:7}" "$m"; recusa "recusa ambiente '$amb'" "este é o deploy da produção"
done
novo; grep -v '^COMPOSE_PROJECT_NAME=' "$prod/infra/.env" > "$t/e"; cp "$t/e" "$prod/infra/.env"; a_mao "${m:0:7}" "$m"
recusa "recusa .env com linha faltando" "falta COMPOSE_PROJECT_NAME"
novo; a_mao "${dois:0:7}" "$um$um"; recusa "recusa pedido que não é um commit" "uso:"
for args in "main" "--continuar" "--urgente motivo"; do novo; a_mao x $args; recusa "recusa os argumentos: $args" "uso:"; done
novo; echo 3 > "$o/backend/a"; so_staging=$(salva so-staging); a_mao x "$so_staging"
recusa "recusa commit que não está na main" "não está na main"
novo; echo 3 > "$o/backend/a"; fora=$(salva fora); git -C "$o" tag main "$fora"; a_mao x "$fora"
recusa "uma tag chamada main não engana" "não está na main"
novo; echo 3 > "$o/backend/a"; fora=$(salva fora); git -C "$prod" fetch -q origin staging; git -C "$prod" tag origin/main "$fora"; a_mao x "$fora"
recusa "uma tag origin/main no clone não engana" "não está na main"
novo; echo mexido >> "$prod/infra/smoke.sh"; a_mao "${m:0:7}" "$m"; recusa "recusa arquivo alterado à mão" "alterado à mão"
novo; VERDE_STAGING=$um; a_mao "${m:0:7}" "$m"; recusa "recusa com o ci-backend vermelho (o verde é de outro conteúdo)" "ainda não aprovou"
novo; VERDE_STAGING=""; a_mao "${m:0:7}" "$m"; recusa "recusa sem execução verde" "não há execução verde"
novo; VERDE_STAGING=erro; a_mao "${m:0:7}" "$m"; recusa "recusa sem resposta do GitHub" "não respondeu"
# A versão aprovada costuma ser mais velha que o topo da staging: vale qualquer execução verde com os mesmos arquivos.
novo; echo 3 > "$o/backend/a"; tres=$(salva tres); VERDE_STAGING="$tres $dois"; a_mao "${m:0:7}" "$m"
ok "o verde mais novo de outro conteúdo não recusa a versão já aprovada" '[[ $rc == 0 && $(no_ar) == "$m" ]]'
for resposta in "" sim "${um:0:7}" "${m:0:6}" "$m"; do
  novo; a_mao "$resposta" "$m"; recusa "confirmação errada ($(printf %q "$resposta")) não muda nada" "não confere"
done
ok "o prazo da confirmação é de 10 min" 'grep -qx "PRAZO_CONFIRMACAO=600 .*" "$here/deploy-comum.sh"'
prazo_curto() { sed 's/^PRAZO_CONFIRMACAO=600/PRAZO_CONFIRMACAO=2/' "$o/infra/deploy-comum.sh" > "$t/e"; cp "$t/e" "$o/infra/deploy-comum.sh"; }
# A 1ª fase usa o script que já está na pasta: o clone avança até a versão com o prazo curto e recebe a seguinte.
novo; prazo_curto; tres=$(salva prazo); no_staging "$tres"; m3=$(promove)
git -C "$prod" fetch -q origin main; git -C "$prod" merge -q --ff-only "$m3"; um=$m3
echo x > "$o/backend/b"; quatro=$(salva quatro); no_staging "$quatro"; m4=$(promove); VERDE_STAGING=$quatro; : > "$t/chamadas"; grava_falso
SEM_DIGITAR=1 a_mao x "$m4"
recusa "sem resposta no prazo: recusa" "sem resposta em"
grava_falso; ok "e a trava é solta" 'flock -n "$t/estado/.trava" true'

# Texto de commit na tela: só caracteres visíveis (P-809).
novo; git -C "$o" commit -q --allow-empty -m "$(printf 'limpa\033[2Jtela \xe2\x80\xaeinvertido\xe2\x80\x8b\xc2\x9bfim ação — ok')"
sujo=$(git -C "$o" rev-parse HEAD); no_staging "$sujo"; m=$(promove); VERDE_STAGING=$sujo; : > "$t/chamadas"; a_mao nao "$m"
ok "título de commit: sem controle, sem direção de texto, sem largura zero, com acento" '
  [[ $out == *"limpa[2Jtela invertidofim ação — ok"* && $out != *$'"'"'\033'"'"'* && $out != *$'"'"'\xe2\x80\xae'"'"'* && $out != *$'"'"'\xe2\x80\x8b'"'"'* && $out != *$'"'"'\xc2\x9b'"'"'* ]]'

# Origem do commit.
direto() { git -C "$o" checkout -q main; echo corrigido > "$o/backend/a"; git -C "$o" add -A; git -C "$o" commit -qm urgente; git -C "$o" rev-parse HEAD; git -C "$o" checkout -q staging; }
novo; a_mao "${m:0:7}" "$m"; f=$(direto); VERDE_MAIN=$f; : > "$t/chamadas"; a_mao "${f:0:7}" "$f"
ok "correção direta na main: recusa" '[[ $rc == 2 && $out == *"não é o de nenhum commit da staging"* && $(no_ar) == "$m" ]] && ! chamou "stop api"'
a_mao "${f:0:7}" --urgente "login fora do ar" "$f"
ok "com --urgente passa, com o CI da main, e avisa" '
  [[ $rc == 0 && $(no_ar) == "$f" && $out == *"login fora do ar"* && $out == *"LEMBRE"* ]] && chamou "branch=main&event=push" && ! chamou "branch=staging&event=push" &&
  grep -q "versão no ar: $f (urgente: SIM)" "$t/chamadas" && grep -q "URGENTE. Motivo: login fora do ar" "$t/deploy.log"'
# A versão seguinte: recusada enquanto a correção não volta para a staging.
echo x > "$o/backend/b"; quatro=$(salva quatro); no_staging "$quatro"; seguinte=$(promove); VERDE_STAGING=$quatro; : > "$t/chamadas"
a_mao "${seguinte:0:7}" "$seguinte"
ok "a versão seguinte recusa enquanto a correção não volta para a staging" '[[ $rc == 2 && $out == *"não é o de nenhum commit da staging"* && $(no_ar) == "$f" ]]'
git -C "$o" merge -q --no-ff -m "correção de volta" main; volta=$(git -C "$o" rev-parse HEAD); no_staging "$volta"; seguinte=$(promove); VERDE_STAGING=$volta; : > "$t/chamadas"
a_mao "${seguinte:0:7}" "$seguinte"
ok "depois de voltar para a staging, passa" '[[ $rc == 0 && $(no_ar) == "$seguinte" ]]'

novo; git -C "$o" checkout -q -b pr; echo meio > "$o/backend/a"; meio=$(salva meio); echo fim > "$o/backend/a"; salva fim >/dev/null
git -C "$o" checkout -q staging; git -C "$o" merge -q --no-ff -m "PR" pr; tres=$(git -C "$o" rev-parse HEAD); no_staging "$tres"; promove >/dev/null
VERDE_STAGING="$tres $meio"; : > "$t/chamadas"; a_mao "${meio:0:7}" "$meio"; recusa "commit do meio de um PR recusa" "não é o de nenhum commit da staging"
novo; echo 3 > "$o/backend/a"; tres=$(salva tres); m3=$(promove); VERDE_STAGING=$tres; a_mao "${m3:0:7}" "$m3"
recusa "conteúdo da staging que nunca rodou lá recusa" "nunca ficou no ar"
novo; echo doc > "$o/docs/a"; docs=$(salva docs); m3=$(promove); a_mao "${m3:0:7}" "$m3"
ok "commit só de docs passa pelo que rodou antes" '[[ $rc == 0 && $(no_ar) == "$m3" ]]'
novo; echo 3 > "$o/backend/a"; tres=$(salva tres); VERDE_STAGING=$tres
grava_falso; rm -f "$t/saiu"
SHELL=$bash_real script -qec "$(printf '%q ' "$stag/infra/deploy.sh" "$tres"); echo \$? > $(printf %q "$t/saiu")" /dev/null > "$t/tela" 2>&1 < <(exec 2>/dev/null; printf '%s\n' "${tres:0:7}"; exec sleep 6)
rc=$(cat "$t/saiu" 2>/dev/null || echo sem-saida); out=$(cat "$t/tela")
ok "o staging sobe à mão, num terminal, e registra" '[[ $rc == 0 ]] && grep -qx "$tres" "$t/estado-staging/no-ar-historico"'
m3=$(promove); : > "$t/chamadas"; a_mao "${m3:0:7}" "$m3"
ok "e a produção aceita esse registro" '[[ $rc == 0 && $(no_ar) == "$m3" ]]'

# O registro do staging é só dado.
h() { printf '%s' "$t/estado-staging/no-ar-historico"; }
novo; rm "$(h)"; a_mao "${m:0:7}" "$m"; recusa "registro ausente recusa" "não há registro"
novo; : > "$(h)"; a_mao "${m:0:7}" "$m"; recusa "registro vazio recusa" "nunca ficou no ar"
novo; mv "$(h)" "$t/real"; ln -s "$t/real" "$(h)"; a_mao "${m:0:7}" "$m"; recusa "registro que é um link recusa" "não é um arquivo comum"
novo; rm "$(h)"; mkdir "$(h)"; a_mao "${m:0:7}" "$m"; recusa "registro que é uma pasta recusa" "não é um arquivo comum"
for ruim in main "${dois:0:7}" "$dois " '$(touch "'"$t"'/pwn")' "$dois; touch $t/pwn" "--output=$t/pwn" ""; do
  novo; printf '%s\n' "$ruim" >> "$(h)"; a_mao "${m:0:7}" "$m"
  recusa "registro com a linha '${ruim:0:20}' recusa" "linha que não é um commit"
  ok "e nada dele é executado" '[[ ! -e $t/pwn ]]'
done
novo; echo 0000000000000000000000000000000000000000 > "$(h)"; printf '%s' "$dois" >> "$(h)"; a_mao "${m:0:7}" "$m"
ok "commit desconhecido no registro é ignorado; a última linha sem quebra vale" '[[ $rc == 0 && $(no_ar) == "$m" ]]'

# Falha antes e depois de parar a api.
novo; SAI_pg_dump=1; a_mao "${m:0:7}" "$m"; unset SAI_pg_dump
ok "sem backup, nada muda" '[[ $rc == 1 && -z $(no_ar) && $(cabeca) == "$um" ]] && ! chamou "stop api"'
novo; QUEBRA=" build "; a_mao "${m:0:7}" "$m"; unset QUEBRA
ok "falha antes de parar a api: a antiga continua" '[[ $rc == 1 && -z $(no_ar) ]] && ! chamou "stop api" && ! chamou telegram'
volta='[[ $rc == 1 && -z $(no_ar) && $out == *"a versão anterior está no ar"* ]] && chamou "tag sha256:antiga limiar-prod-api:antes" && chamou "tag limiar-prod-api:antes limiar-prod-api:local" && ! chamou telegram'
novo; QUEBRA="run --rm -T migrate"; a_mao "${m:0:7}" "$m"; unset QUEBRA; ok "falha depois de parar a api (migração): volta a anterior" "$volta"
novo; SAI_smoke=1; a_mao "${m:0:7}" "$m"; unset SAI_smoke; ok "falha depois de parar a api (smoke): volta a anterior" "$volta"
: > "$t/chamadas"; a_mao "${m:0:7}" "$m"; ok "e o mesmo commit pode ser tentado de novo" '[[ $rc == 0 && $(no_ar) == "$m" ]]'
novo; DOENTE=1; a_mao "${m:0:7}" "$m"; unset DOENTE; ok "api nova doente: volta a anterior" "$volta"

# O monitor alerta.
novo; SAI_integrity_watch=1; a_mao "${m:0:7}"$'\nTROCAR' "$m"; unset SAI_integrity_watch
ok "alerta do monitor, com a segunda confirmação: guarda o log e troca" '[[ $rc == 0 && $(no_ar) == "$m" && $out == *"O monitor ALERTOU"* ]] && ls "$t"/estado/api-2*.log >/dev/null'
for resposta in "" "${m:0:7}" trocar; do
  novo; SAI_integrity_watch=1; a_mao "${m:0:7}"$'\n'"$resposta" "$m"; unset SAI_integrity_watch
  ok "alerta sem a segunda confirmação ($(printf %q "$resposta")): reinicia a antiga e para" '
    [[ $rc == 1 && -z $(no_ar) ]] && chamou "restart api" && ! chamou "stop api" && ls "$t"/estado/api-2*.log >/dev/null'
done
novo; SAI_integrity_watch=2; a_mao "${m:0:7}"$'\nTROCAR' "$m"; unset SAI_integrity_watch
ok "monitor sem ler o log: não pergunta e não troca" '[[ $rc == 1 && $out != *"digite TROCAR"* ]] && chamou "restart api" && ! chamou "stop api"'

# --urgente e o motivo.
for motivo in "" "   " "duas"$'\n'"linhas" "tab"$'\t'"aqui" "esc"$'\033'"[2J" "dir"$'\xe2\x80\xae'"x" "c1"$'\xc2\x9b'"x"; do
  novo; a_mao "${m:0:7}" --urgente "$motivo" "$m"
  recusa "--urgente com o motivo $(printf %q "$motivo") recusa" "motivo"
done
novo; a_mao "${m:0:7}" --urgente "$m"; recusa "--urgente sem motivo recusa" "uso:"

novo; TG_FALHA=1; a_mao "${m:0:7}" "$m"; unset TG_FALHA
ok "o Telegram recusar não derruba a versão, e o script diz" '[[ $rc == 0 && $(no_ar) == "$m" && $out == *"aviso do Telegram NÃO saiu"* ]] && chamou telegram'
novo; a_mao x --continuar "$m"; recusa "--continuar chamado à mão não pula as conferências" "é do próprio script"

# P-856 (SEC-R324-02): a aprovação que sobra não serve. Ela leva o número do processo, e some antes de qualquer recusa.
sobra() { mkdir -p "$t/estado"; echo "$1" > "$t/estado/.aprovado"; git -C "$prod" fetch -q origin main; git -C "$prod" merge -q --ff-only "$m"; }
so_pasta='[[ $rc == 2 && -z $(no_ar) && ! -e $t/estado/.aprovado ]] && ! chamou "stop api" && ! chamou telegram'
for antes in "" "999999 "; do   # o formato sem o número do processo (o de antes) e o de outro processo; o `$m` é o de cada `novo`
  novo; sobra "$antes$m 0"; a_mao x --continuar "$m"
  ok "aprovação que sobrou ('$antes<commit> 0') não sobe a versão no --continuar à mão" '[[ $out == *"é do próprio script"* ]] && eval "$so_pasta"'
done
novo; sobra "999999 $m 0"; roda --continuar "$m"; ok "recusa sem terminal também apaga a aprovação" '[[ $out == *"só num terminal"* ]] && eval "$so_pasta"'
novo; sobra "999999 $m 0"; grep -v '^COMPOSE_PROJECT_NAME=' "$prod/infra/.env" > "$t/e"; cp "$t/e" "$prod/infra/.env"; a_mao x --continuar "$m"
ok "recusa do ambiente na 2ª fase também apaga a aprovação" '[[ $rc == 1 && ! -e $t/estado/.aprovado && -z $(no_ar) ]] && ! chamou "stop api"'
# A recusa que acontece na 1ª fase deixa a aprovação velha: ela continua sem servir, pelo número do processo.
novo; sobra "999999 $m 0"; a_mao x --continuar "$m"; a_mao x --continuar "$m"
ok "e a segunda tentativa à mão também recusa" '[[ $out == *"é do próprio script"* && -z $(no_ar) ]]'

# P-855 (SEC-R324-01): antes da confirmação o Ctrl+C cancela; depois, o deploy vai até o fim.
novo; ctrl_c "" "$t/tela" "primeiros caracteres"
ok "Ctrl+C antes da confirmação cancela, sem mexer em nada" '[[ $rc != 0 ]] && eval "$intacto"'
ok "e solta a trava" 'flock -n "$t/estado/.trava" true'
for ponto in drain smoke; do
  novo; PONTO=$ponto ctrl_c "${m:0:7}" "$t/no-ponto" ""; unset PONTO
  ok "Ctrl+C no $ponto, depois da confirmação, não interrompe o deploy" '
    [[ $rc == 0 && $(no_ar) == "$m" && $out == *"até o fim"* && -e $t/no-ponto ]] && ! chamou "restart api" && chamou telegram'
  ok "e o terminal volta a aceitar Ctrl+C depois ($ponto)" terminal_voltou
done
ok "os comandos depois da confirmação ignoram INT, QUIT e TSTP" '[[ $(cat "$t/sinais") == "IGNORE IGNORE IGNORE" ]]'
ok "e o terminal não gera sinal nem congela a tela durante a troca" 'grep -q -- "-isig" "$t/modos-durante" && grep -q -- "-ixon" "$t/modos-durante"'
# P-880 (SEC-R327-01): o Ctrl+S congelava a tela, e o deploy parava na linha seguinte do andamento.
for ponto in drain smoke; do
  novo; PONTO=$ponto ctrl_c "${m:0:7}" "$t/no-ponto" "" '\023'; unset PONTO
  ok "Ctrl+S no $ponto, depois da confirmação, não para o deploy" '[[ $rc == 0 && $(no_ar) == "$m" && -e $t/no-ponto ]] && chamou telegram'
  ok "e o terminal volta a aceitar Ctrl+C e Ctrl+S depois ($ponto)" terminal_voltou
done
# P-882 (SEC-R327-03): o commit novo sem este script, ou com ele sem permissão. A aprovação também não pode sobrar.
for caso in ausente "sem permissão"; do
  novo; if [[ $caso == ausente ]]; then git -C "$o" rm -q infra/deploy-producao.sh; else git -C "$o" update-index --chmod=-x infra/deploy-producao.sh; fi
  git -C "$o" commit -qm quebrado; git -C "$o" checkout -q -f staging; ruim=$(git -C "$o" rev-parse HEAD); no_staging "$ruim"; m=$(promove); VERDE_STAGING=$ruim
  : > "$t/chamadas"; a_mao "${m:0:7}" "$m"
  ok "script do commit novo $caso: diz o que ficou no ar e não toca nos containers" '
    [[ $rc == 1 && $out == *"não rodou; a api antiga segue no ar"* && -z $(no_ar) && ! -e $t/estado/.aprovado ]] && ! chamou "stop api" && ! chamou " build "'
  ok "e o terminal volta ao normal" terminal_voltou
done
novo; mkdir -p "$t/estado"; grava_falso; ( flock 9; "$sleep_real" 8 ) 9>"$t/estado/.trava" & "$sleep_real" .5; a_mao "${m:0:7}" "$m"
recusa "recusa dois deploys ao mesmo tempo" "outro deploy"; wait

# O que não pode aparecer no GitHub (MV-3): workflow ou segredo que chegue à VPS. O resto está no test-deploy.sh.
w=$(cd "$here/../.github/workflows" && ls)
ok "nenhum workflow novo" '[[ $(echo $w) == "ci-backend.yml ci-ios.yml ci-mobile.yml ci-site.yml" ]]'
ok "nenhum segredo" '[[ $(grep -ho "secrets\.[A-Z_]*" "$here/../.github/workflows/"*.yml | sort -u | xargs) == "" ]]'
ok "o README diz como desfazer uma versão ruim e que o terminal barra engano, não ataque" '
  grep -q "Versão ruim em produção" "$here/README.md" && grep -q "barram engano, não ataque" "$here/README.md"'

(( fails == 0 )) && echo "Tudo ok." || { echo "$fails falha(s)"; exit 1; }
