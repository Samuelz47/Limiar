#!/usr/bin/env bash
# Confere os defines de um build de RELEASE do app (P-27, SEC-T16-04):
#   - FLAVOR=prod, exatamente uma vez (nada de `Prod`, `production`, ausente ou repetido);
#   - SERVER_URL=https://…, exatamente uma vez (sem ele o `prod` abre sem servidor);
#   - nenhum ACCESS_TOKEN;
#   - nenhum SELLER_DOCUMENT nem SELLER_ADDRESS: o CPF e o endereço ficam só na página dos Termos
#     e não entram no binário (D-265). SELLER_NAME é opcional (o app tem um padrão); se vier, é um
#     só, com pelo menos uma letra ou número e sem marcador por preencher (`{{…}}`, `<…>`);
#   - ADMOB_REWARDED_ANDROID e ADMOB_REWARDED_IOS, cada um exatamente uma vez, no formato de bloco
#     `ca-app-pub-<16 dígitos>/<10 dígitos>` e **fora** do publisher de teste do Google
#     (3940256099942544): sem eles o prod fica sem vídeo; com um de teste, o anúncio credita sem
#     receita e é tráfego inválido (SEC-R121-02, P-196, P-209 b; M4-T30);
#   - APP_STORE_ID, exatamente uma vez, igual ao "ID Apple" do nosso app (`APPLE_ID`, abaixo;
#     é público). Sem ele o iOS sai sem o botão ATUALIZAR e essa instalação nunca o ganha (D-275);
#     com o de outro app, o botão abre a página errada (D-327). Vale também no build Android, como
#     os IDs do AdMob: o guarda não sabe a plataforma;
#   - os ids do Google Play Games (`-PplayGamesAppId` e `-PplayGamesServerClientId`), **se** vierem
#     na linha: no formato e sem o projeto só de zeros, que é o fictício do CI (M4-T34, D-209). Quem
#     exige que existam no release Android é o `build.gradle.kts`; o guarda não sabe se o build é de
#     iOS, que não usa nenhum dos dois. **No release, os dois vão na linha de comando**: o que vier de
#     `gradle.properties` este guarda não vê;
#   - nenhum `-PlimiarReleaseComChaveDeDebug`, a saída do CI que assina com a chave de debug (P-905).
#
# `--teste-fechado` (primeiro argumento; D-289, P-906) é o AAB de **staging** do teste fechado do
# Google Play (só Android), e troca as regras acima por uma lista fechada:
#   - FLAVOR=staging, exatamente uma vez;
#   - APP_VERSION, exatamente uma vez, no formato de `docs/03` §3.7;
#   - SERVER_URL pode faltar (o app usa o do staging); se vier, só o https do staging;
#   - `-PadmobAppId` (ID real do app, nunca o de teste nem o fictício do CI), `-PplayGamesAppId` e
#     `-PplayGamesServerClientId`, cada um exatamente uma vez, na linha de comando, sem vírgula;
#   - SELLER_NAME e APP_STORE_ID são opcionais, com as mesmas regras de formato (só no release de
#     produção o APP_STORE_ID é comparado com o nosso);
#   - **qualquer outro define ou `-P` é recusado**: ACCESS_TOKEN, AGE_SIGNAL_FAKE, ADMOB_STAGING_*,
#     ADMOB_TEST_DEVICE, ADMOB_UMP_*, SYNC_PROBE, SELLER_DOCUMENT, SELLER_ADDRESS, a chave de debug
#     e também ADMOB_REWARDED_* (o staging usa os blocos de teste do Google).
# Sem a opção nada disso vale: `staging` continua recusado.
#
# Formas aceitas (SEC-R135-01, P-258): `--dart-define=CHAVE=valor`, `--dart-define CHAVE=valor` e
# `--dart-define-from-file` com um objeto JSON em UTF-8 (precisa de `python3`). As outras formas
# que o `flutter build` aceita são recusadas, porque o que o guarda não lê ele não confere:
# `-D`, `--dart-defines`, `--DartDefines`, `.env`, UTF-16, `--extra-front-end-options` (leva `-D`)
# e `-P`/`--android-project-arg` com `dart-defines=` ou `extra-front-end-options=` (passam por
# cima dos defines no Android). Nenhuma recusa imprime o valor do argumento.
# O guarda só vê a linha de comando: não lê `gradle.properties` nem variáveis de ambiente.
#
# Uso (da pasta `mobile/`, para os caminhos relativos baterem):
#       ../tools/check_release_defines.sh <os mesmos argumentos do flutter build> \
#         && flutter build ipa --release <os mesmos argumentos>
#       ../tools/check_release_defines.sh --teste-fechado <argumentos> \
#         && flutter build appbundle <os mesmos argumentos>
#       tools/check_release_defines.sh --self-test
set -euo pipefail

# Lê um arquivo de defines como o Flutter o leria, mas só aceita objeto JSON em UTF-8. Escreve
# `CHAVE=valor\0` das chaves conferidas (todas as ocorrências, inclusive repetidas), `CHAVE=\0`
# (sem o valor) das outras, que o `--teste-fechado` precisa ver, e `ok\0` no fim: sem o `ok`, a leitura falhou. Nunca escreve o conteúdo do arquivo em mensagem de erro.
READ_DEFINES='
import json, sys

KEYS = ("FLAVOR", "SERVER_URL", "ACCESS_TOKEN", "ADMOB_REWARDED_ANDROID", "ADMOB_REWARDED_IOS",
        "APP_STORE_ID", "SELLER_NAME", "SELLER_DOCUMENT", "SELLER_ADDRESS", "APP_VERSION")

class Obj(list):
    pass

try:
    with open(sys.argv[1], "rb") as f:
        data = json.loads(f.read().decode("utf-8"), object_pairs_hook=Obj)
    if not isinstance(data, Obj):
        raise ValueError
    out = []
    for key, value in data:
        # o Flutter monta CHAVE=valor: um "=" na chave mudaria qual define ela é
        if "=" in key or "\0" in key:
            raise ValueError
        if key in KEYS:
            if not isinstance(value, str) or "\0" in value:
                raise ValueError
            out.append(key + "=" + value + "\0")
        else:
            out.append(key + "=\0")
    out.append("ok\0")
    sys.stdout.buffer.write("".join(out).encode("utf-8"))
except Exception:
    sys.exit(1)
'

# O mesmo padrão do app em `mobile/lib/app/flavor.dart`.
STAGING_URL='https://staging.limiar.mastsoft.tech'
# "ID Apple" do app no App Store Connect (público; `docs/05` §4.3, D-327).
APPLE_ID='6854238569'

refuse() { echo "ERRO: $1" >&2; return 1; }

# Os arrays são os locais de `check` (escopo dinâmico do bash).
add_define() {
  local key="${1%%=*}" value=""
  [[ "$1" == *=* ]] && value="${1#*=}"
  case "$key" in
    FLAVOR) flavors+=("$value") ;;
    SERVER_URL) servers+=("$value") ;;
    ACCESS_TOKEN) has_token=1 ;;
    ADMOB_REWARDED_ANDROID) ad_android+=("$value") ;;
    ADMOB_REWARDED_IOS) ad_ios+=("$value") ;;
    APP_STORE_ID) store_id+=("$value") ;;
    SELLER_NAME) seller_name+=("$value") ;;
    SELLER_DOCUMENT|SELLER_ADDRESS) has_seller_data=1 ;;
    APP_VERSION) app_version+=("$value") ;;
    AGE_SIGNAL_FAKE|ADMOB_STAGING_REWARDED_ANDROID|ADMOB_STAGING_REWARDED_IOS|ADMOB_TEST_DEVICE|ADMOB_UMP_DEBUG_GEOGRAPHY|ADMOB_UMP_TEST_DEVICE|SYNC_PROBE)
      test_define="$key" ;;
    *) has_unknown_define=1 ;;
  esac
}

scan_file() {
  local file="$1" entry read_ok=0
  # O Flutter separa este argumento por vírgula: o que o guarda abriria não é o que o build lê.
  [[ "$file" != *,* ]] || { refuse "--dart-define-from-file com vírgula no caminho; repita o argumento, um arquivo por vez."; return 1; }
  [[ -f "$file" ]] || { refuse "o arquivo de --dart-define-from-file não existe."; return 1; }
  command -v python3 >/dev/null 2>&1 || { refuse "python3 não encontrado; sem ele o guarda não lê o arquivo de defines."; return 1; }
  while IFS= read -r -d '' entry; do
    if [[ "$entry" == ok ]]; then read_ok=1; else add_define "$entry"; fi
  done < <(python3 -I -c "$READ_DEFINES" "$file")
  [[ $read_ok -eq 1 ]] || { refuse "o arquivo de --dart-define-from-file não é um objeto JSON em UTF-8 (com as chaves conferidas em texto); .env e UTF-16 não são aceitos."; return 1; }
}

# `-P`/`--android-project-arg` vai para o Gradle **depois** dos defines, separado por vírgula.
check_project_args() {
  local item rest="$1,"
  [[ "$1" != *,* ]] || has_comma_prop=1
  while [[ -n "$rest" ]]; do
    item="${rest%%,*}"; rest="${rest#*,}"
    case "${item%%=*}" in
      dart-defines|extra-front-end-options)
        refuse "-P/--android-project-arg com ${item%%=*} passa por cima dos defines; use --dart-define."; return 1 ;;
      playGamesAppId) check_play_app_id "${item#*=}" || return 1; play_apps+=("${item#*=}") ;;
      playGamesServerClientId) check_play_client_id "${item#*=}" || return 1; play_clients+=("${item#*=}") ;;
      admobAppId) admob_apps+=("${item#*=}") ;;
      limiarReleaseComChaveDeDebug)
        refuse "-PlimiarReleaseComChaveDeDebug é só do CI; o release oficial assina com a chave de upload (P-905)."; return 1 ;;
      *) has_unknown_prop=1 ;;
    esac
  done
}

# Ids do Play Games (não são segredo; a mensagem de erro não os imprime). Projeto só de zeros é o
# fictício do CI.
check_play_app_id() {
  local format='^[0-9]{8,20}$' zeros='^0+$'
  [[ "$1" =~ $format ]] || { refuse "playGamesAppId fora do formato (id numérico do projeto do Play Games)."; return 1; }
  [[ ! "$1" =~ $zeros ]] || { refuse "playGamesAppId é o fictício do CI; o release usa o id do Play Console."; return 1; }
}

check_play_client_id() {
  local format='^([0-9]+)-[A-Za-z0-9_]+\.apps\.googleusercontent\.com$' zeros='^0+$'
  [[ "$1" =~ $format ]] || { refuse "playGamesServerClientId fora do formato (client id OAuth Web)."; return 1; }
  [[ ! "${BASH_REMATCH[1]}" =~ $zeros ]] || { refuse "playGamesServerClientId é o fictício do CI; o release usa o client id do Play Console."; return 1; }
}

check() {
  local flavors=() servers=() ad_android=() ad_ios=() has_token=0 arg
  local seller_name=() has_seller_data=0 store_id=()
  local app_version=() test_define="" has_unknown_define=0 closed=0
  local admob_apps=() play_apps=() play_clients=() has_unknown_prop=0 has_comma_prop=0
  # Só como **primeiro** argumento: em outra posição não muda nada.
  if [[ "${1:-}" == "--teste-fechado" ]]; then closed=1; shift; fi
  while [[ $# -gt 0 ]]; do
    arg="$1"; shift
    case "$arg" in
      --dart-define|--dart-define-from-file|--android-project-arg|--android-project-args|-P)
        [[ $# -gt 0 ]] || { refuse "$arg sem valor."; return 1; }
        case "$arg" in
          --dart-define) add_define "$1" ;;
          --dart-define-from-file) scan_file "$1" || return 1 ;;
          *) check_project_args "$1" || return 1 ;;
        esac
        shift ;;
      --dart-define=*) add_define "${arg#*=}" ;;
      --dart-define-from-file=*) scan_file "${arg#*=}" || return 1 ;;
      --android-project-arg=*|--android-project-args=*) check_project_args "${arg#*=}" || return 1 ;;
      -P*) check_project_args "${arg#-P}" || return 1 ;;
      -D*) refuse "-D não é aceito; use --dart-define."; return 1 ;;
      --dart-defines|--dart-defines=*|--DartDefines|--DartDefines=*)
        refuse "${arg%%=*} não é aceito; use --dart-define."; return 1 ;;
      --extra-front-end-options|--extra-front-end-options=*)
        refuse "--extra-front-end-options não é aceito (leva -D para o compilador)."; return 1 ;;
      --) refuse "'--' não é aceito: o flutter deixaria de ler o que vem depois."; return 1 ;;
    esac
  done
  if [[ $has_token -eq 1 ]]; then
    refuse "build de release com ACCESS_TOKEN (o token de tester não vai para o binário)."; return 1
  fi
  if [[ $has_seller_data -eq 1 ]]; then
    refuse "build de release com SELLER_DOCUMENT ou SELLER_ADDRESS: o CPF e o endereço ficam só na página dos Termos (D-265). Tire os dois."; return 1
  fi
  if [[ $closed -eq 1 ]]; then check_closed_test; return; fi
  if [[ ${#flavors[@]} -ne 1 || "${flavors[0]:-}" != "prod" ]]; then
    refuse "o release exige --dart-define=FLAVOR=prod exatamente uma vez (vieram ${#flavors[@]}, ou o valor não é prod)."; return 1
  fi
  local url='^https://[^/?#[:space:]]+[^[:space:]]*$'
  if [[ ${#servers[@]} -ne 1 ]] || ! [[ "${servers[0]}" =~ $url ]]; then
    refuse "o release exige --dart-define=SERVER_URL=https://<servidor> exatamente uma vez (vieram ${#servers[@]}, ou o valor não é https)."; return 1
  fi
  check_ad_unit ANDROID ${ad_android[@]+"${ad_android[@]}"} || return 1
  check_ad_unit IOS ${ad_ios[@]+"${ad_ios[@]}"} || return 1
  if [[ ${#store_id[@]} -ne 1 || "${store_id[0]:-}" != "$APPLE_ID" ]]; then
    refuse "o release exige --dart-define=APP_STORE_ID=$APPLE_ID exatamente uma vez (vieram ${#store_id[@]}, ou o valor não é o ID Apple do app)."; return 1
  fi
  [[ ${#seller_name[@]} -eq 0 ]] || check_seller_name "${seller_name[@]}" || return 1
}

# Regras do `--teste-fechado`, sobre os locais de `check`. Lista fechada: o que não está nela é
# recusado, para um define de teste novo não entrar calado no AAB que vai aos testadores.
check_closed_test() {
  local LC_ALL=C
  if [[ -n "$test_define" ]]; then
    refuse "$test_define é define de teste e não vai no AAB dos testadores. Tire."; return 1
  fi
  if [[ ${#ad_android[@]} -ne 0 || ${#ad_ios[@]} -ne 0 ]]; then
    refuse "ADMOB_REWARDED_* não vai no teste fechado: o staging usa os blocos de teste do Google. Tire."; return 1
  fi
  if [[ $has_unknown_define -eq 1 ]]; then
    refuse "define fora da lista do teste fechado (só FLAVOR, APP_VERSION, SERVER_URL, SELLER_NAME e APP_STORE_ID)."; return 1
  fi
  if [[ ${#flavors[@]} -ne 1 || "${flavors[0]:-}" != "staging" ]]; then
    refuse "o teste fechado exige --dart-define=FLAVOR=staging exatamente uma vez (vieram ${#flavors[@]}, ou o valor não é staging)."; return 1
  fi
  if [[ ${#servers[@]} -gt 1 ]] ||
    { [[ ${#servers[@]} -eq 1 ]] && [[ "${servers[0]}" != "$STAGING_URL" && "${servers[0]}" != "$STAGING_URL/" ]]; }; then
    refuse "no teste fechado, SERVER_URL ou não vem ou é $STAGING_URL, uma vez só."; return 1
  fi
  local version='^[0-9A-Za-z.+-]{1,32}$'
  if [[ ${#app_version[@]} -ne 1 ]] || ! [[ "${app_version[0]}" =~ $version ]]; then
    refuse "o teste fechado exige --dart-define=APP_VERSION=<nome>+<número> exatamente uma vez (vieram ${#app_version[@]}, ou o valor não serve)."; return 1
  fi
  local store='^[1-9][0-9]*$'
  if [[ ${#store_id[@]} -gt 1 ]] || { [[ ${#store_id[@]} -eq 1 ]] && ! [[ "${store_id[0]}" =~ $store ]]; }; then
    refuse "APP_STORE_ID é opcional no teste fechado; se vier, um só e só dígitos."; return 1
  fi
  [[ ${#seller_name[@]} -eq 0 ]] || check_seller_name "${seller_name[@]}" || return 1
  if [[ $has_comma_prop -eq 1 ]]; then
    refuse "-P/--android-project-arg com vírgula; passe uma propriedade por argumento."; return 1
  fi
  if [[ $has_unknown_prop -eq 1 ]]; then
    refuse "-P fora da lista do teste fechado (só admobAppId, playGamesAppId e playGamesServerClientId)."; return 1
  fi
  if [[ ${#play_apps[@]} -ne 1 || ${#play_clients[@]} -ne 1 ]]; then
    refuse "o teste fechado exige -PplayGamesAppId e -PplayGamesServerClientId, cada um uma vez (vieram ${#play_apps[@]} e ${#play_clients[@]})."; return 1
  fi
  if [[ ${#admob_apps[@]} -ne 1 ]]; then
    refuse "o teste fechado exige -PadmobAppId=<ID do app no AdMob> exatamente uma vez (vieram ${#admob_apps[@]})."; return 1
  fi
  local app='^ca-app-pub-[0-9]{16}~[0-9]{10}$'
  if ! [[ "${admob_apps[0]}" =~ $app ]]; then
    refuse "admobAppId fora do formato ca-app-pub-<16 dígitos>~<10 dígitos> (o ID do app usa ~, o do bloco usa /)."; return 1
  fi
  if [[ "${admob_apps[0]}" == *3940256099942544* || "${admob_apps[0]}" == ca-app-pub-0000000000000000~* ]]; then
    refuse "admobAppId é o de teste do Google ou o fictício do CI; use o ID real do app no AdMob (o Gradle recusa o de teste)."; return 1
  fi
}

# Nome do vendedor, se vier: exatamente um, com letra ou número ASCII (o que cobre, em qualquer
# locale, o nome só de espaços fora do ASCII) e sem marcador. A mensagem nunca imprime o valor.
check_seller_name() {
  local LC_ALL=C
  if [[ $# -ne 1 ]]; then
    refuse "--dart-define=SELLER_NAME=<nome> no máximo uma vez (vieram $#)."; return 1
  fi
  if [[ ! "$1" =~ [A-Za-z0-9] ]]; then
    refuse "SELLER_NAME vazio ou sem letra nem número."; return 1
  fi
  if [[ "$1" == *'{{'* || "$1" == '<'* ]]; then
    refuse "SELLER_NAME ainda é o marcador; preencha com o nome ou tire o argumento."; return 1
  fi
}

# Um ID de bloco Rewarded por plataforma: exatamente um, real (nunca o publisher de teste).
# Os IDs de bloco não são segredo (vão no binário); mesmo assim a mensagem de erro não os imprime.
check_ad_unit() {
  local platform="$1"; shift
  if [[ $# -ne 1 || -z "${1:-}" ]]; then
    refuse "o release exige --dart-define=ADMOB_REWARDED_$platform=<ID do bloco> exatamente uma vez (vieram $#)."; return 1
  fi
  local id="$1" format='^ca-app-pub-[0-9]{16}/[0-9]{10}$'
  if [[ "$id" == *3940256099942544* ]]; then
    refuse "ADMOB_REWARDED_$platform é um ID de TESTE do Google (3940256099942544); o release usa o ID real da conta AdMob."; return 1
  fi
  if ! [[ "$id" =~ $format ]]; then
    refuse "ADMOB_REWARDED_$platform fora do formato ca-app-pub-<16 dígitos>/<10 dígitos>."; return 1
  fi
}

self_test() {
  local fail=0
  # IDs sintéticos (publisher fictício) e os de teste públicos do Google.
  local A='--dart-define=ADMOB_REWARDED_ANDROID=ca-app-pub-1111111111111111/2222222222'
  local I='--dart-define=ADMOB_REWARDED_IOS=ca-app-pub-1111111111111111/3333333333'
  local TA='--dart-define=ADMOB_REWARDED_ANDROID=ca-app-pub-3940256099942544/5224354917'
  local TI='--dart-define=ADMOB_REWARDED_IOS=ca-app-pub-3940256099942544/1712485313'
  local F='--dart-define=FLAVOR=prod'
  local S='--dart-define=SERVER_URL=https://api.example.test'
  local P="--dart-define=APP_STORE_ID=$APPLE_ID"
  expect() { # expect ok|err args...
    local want="$1" got; shift
    if (check "$@") >/dev/null 2>&1; then got=ok; else got=err; fi
    if [[ "$got" != "$want" ]]; then echo "FALHA: esperado $want com: $*" >&2; fail=1; fi
  }
  # Vendedor fictício; nunca dado real aqui. Os dois são recusados (D-265).
  local D='--dart-define=SELLER_DOCUMENT=111.111.111-11'
  local E='--dart-define=SELLER_ADDRESS=Rua Ficticia, 0, Cidade Exemplo'
  # `ok3` leva tudo o que o release exige; cada `err` abaixo muda uma coisa só.
  local ok3=("$F" "$S" "$A" "$I" "$P")
  expect ok  --release "${ok3[@]}"
  expect ok  --dart-define FLAVOR=prod --dart-define SERVER_URL=https://x "$A" "$I" "$P"
  # APP_STORE_ID (D-275): falta, repetido, vazio e fora do formato.
  expect err "$F" "$S" "$A" "$I"
  expect err "${ok3[@]}" "$P"
  local p
  for p in '' 0 id123 ' 123' '123 ' 12a 1234567890 "id$APPLE_ID" " $APPLE_ID" "$APPLE_ID " "${APPLE_ID}0"; do
    expect err "$F" "$S" "$A" "$I" "--dart-define=APP_STORE_ID=$p"
  done
  expect err --release "$S" "$A" "$I"
  local v
  for v in Prod production staging dev; do expect err "--dart-define=FLAVOR=$v" "$S" "$A" "$I"; done
  expect err "${ok3[@]}" --dart-define=FLAVOR=dev
  expect err "${ok3[@]}" --dart-define=FLAVOR
  expect err "${ok3[@]}" --dart-define=ACCESS_TOKEN=abc
  expect err "${ok3[@]}" --dart-define ACCESS_TOKEN=abc
  expect err "${ok3[@]}" --dart-define=ACCESS_TOKEN=
  # SERVER_URL: ausente, repetido, sem TLS, vazio e sem host.
  expect err "$F" "$A" "$I"
  expect err "${ok3[@]}" "$S"
  for v in http://api.example.test '' https:// https:///x api.example.test 'https://a b'; do
    expect err "$F" "--dart-define=SERVER_URL=$v" "$A" "$I"
  done
  # Outras formas que o flutter aceita (SEC-R135-01).
  expect err "${ok3[@]}" -DFLAVOR=dev
  expect err "${ok3[@]}" -D FLAVOR=dev
  expect err "${ok3[@]}" -D ACCESS_TOKEN=abc
  expect err "${ok3[@]}" --dart-defines=FLAVOR=dev
  expect err "${ok3[@]}" --dart-defines FLAVOR=dev
  expect err "${ok3[@]}" --DartDefines=FLAVOR=dev
  expect err "${ok3[@]}" --DartDefines FLAVOR=dev
  expect err "${ok3[@]}" --extra-front-end-options=-DFLAVOR=dev
  expect err "${ok3[@]}" --extra-front-end-options -DFLAVOR=dev
  expect err "${ok3[@]}" -Pdart-defines=RkxBVk9SPWRldg==
  expect err "${ok3[@]}" -P dart-defines=RkxBVk9SPWRldg==
  expect err "${ok3[@]}" --android-project-arg=dart-defines=x
  expect err "${ok3[@]}" --android-project-args dart-defines=x
  expect err "${ok3[@]}" -PadmobAppId=x,dart-defines=x
  expect err "${ok3[@]}" -Pextra-front-end-options=-DFLAVOR=dev
  expect err "$S" "$A" "$I" -- "$F"
  expect ok  "${ok3[@]}" -PadmobAppId=ca-app-pub-1111111111111111~2222222222
  expect ok  "${ok3[@]}" --android-project-arg admobAppId=ca-app-pub-1111111111111111~2222222222
  # Ids do Play Games (M4-T34): só conferidos se vierem; fictício do CI e formato errado são recusados.
  local PA='-PplayGamesAppId=123456789012'
  local PC='-PplayGamesServerClientId=123456789012-abcdef0123.apps.googleusercontent.com'
  expect ok  "${ok3[@]}" "$PA" "$PC"
  expect ok  "${ok3[@]}" -P playGamesAppId=123456789012
  expect ok  "${ok3[@]}" --android-project-arg=playGamesAppId=123456789012
  expect err "${ok3[@]}" -PplayGamesAppId=000000000000 "$PC"
  expect err "${ok3[@]}" "$PA" -PplayGamesServerClientId=000000000000-ficticio.apps.googleusercontent.com
  expect err "${ok3[@]}" -PplayGamesAppId= "$PC"
  expect err "${ok3[@]}" -PplayGamesAppId=abc "$PC"
  expect err "${ok3[@]}" "$PA" -PplayGamesServerClientId=123.example.com
  expect err "${ok3[@]}" -P playGamesAppId=000000000000
  expect err "${ok3[@]}" --android-project-args playGamesAppId=000000000000
  expect err "${ok3[@]}" -PadmobAppId=x,playGamesAppId=000000000000
  # Chave de debug (P-905): a saída do CI nunca vai num release oficial, com qualquer valor.
  expect err "${ok3[@]}" -PlimiarReleaseComChaveDeDebug=true
  expect err "${ok3[@]}" -P limiarReleaseComChaveDeDebug=false
  expect err "${ok3[@]}" --android-project-arg=limiarReleaseComChaveDeDebug=true
  expect err "${ok3[@]}" -PadmobAppId=x,limiarReleaseComChaveDeDebug=true
  # IDs do AdMob (P-196, P-209 b): falta, teste, formato, repetição.
  expect err "$F" "$S"
  expect err "$F" "$S" "$A"
  expect err "$F" "$S" "$I"
  expect err "$F" "$S" --dart-define=ADMOB_REWARDED_ANDROID= "$I"
  expect err "$F" "$S" "$TA" "$TI"
  expect err "$F" "$S" "$TA" "$I"
  expect err "$F" "$S" "$A" "$TI"
  expect err "$F" "$S" --dart-define ADMOB_REWARDED_ANDROID=ca-app-pub-3940256099942544/9999999999 "$I"
  expect err "$F" "$S" --dart-define=ADMOB_REWARDED_ANDROID=ca-app-pub-1111111111111111~2222222222 "$I"
  expect err "$F" "$S" --dart-define=ADMOB_REWARDED_ANDROID=qualquer-coisa "$I"
  expect err "$F" "$S" "$A" "$A" "$I"
  # Vendedor (D-265): CPF e endereço são recusados em qualquer forma, até vazios; o nome é opcional.
  local v2
  for v2 in "$D" "$E" --dart-define=SELLER_DOCUMENT= --dart-define=SELLER_ADDRESS= \
    --dart-define=SELLER_DOCUMENT --dart-define=SELLER_ADDRESS; do
    expect err "${ok3[@]}" "$v2"
  done
  expect err "${ok3[@]}" "$D" "$E"
  expect err "${ok3[@]}" --dart-define SELLER_DOCUMENT=111.111.111-11
  expect err "${ok3[@]}" --dart-define 'SELLER_ADDRESS=Rua Ficticia, 0'
  expect ok  "${ok3[@]}" '--dart-define=SELLER_NAME=Pessoa Ficticia'
  expect err "${ok3[@]}" '--dart-define=SELLER_NAME=Pessoa A' '--dart-define=SELLER_NAME=Pessoa B'
  for v in '' '   ' $'\t\n' $'\xc2\xa0' $'\xe3\x80\x80' '-' '{{NOME_DO_VENDEDOR}}' '<nome>'; do
    expect err "${ok3[@]}" "--dart-define=SELLER_NAME=$v"
  done
  # Nenhuma recusa imprime o valor, nem quando ele cai no argumento errado.
  local secret=segredo-000 out
  for v in "--dart-define=SELLER_DOCUMENT=$secret" "--dart-define=SELLER_ADDRESS=<$secret" "--dart-define=SELLER_NAME=<$secret" "--dart-define-from-file=SELLER_ADDRESS=$secret" "-DSELLER_DOCUMENT=$secret"; do
    out="$( (check "${ok3[@]}" "$v") 2>&1 )" && { echo "FALHA: passou com dado do vendedor ou argumento mal posto" >&2; fail=1; }
    [[ "$out" != *"$secret"* ]] || { echo "FALHA: a recusa imprimiu o valor" >&2; fail=1; }
  done
  # Arquivo de defines: só objeto JSON em UTF-8.
  local tmp; tmp="$(mktemp -d)"
  local ua='"ADMOB_REWARDED_ANDROID":"ca-app-pub-1111111111111111/2222222222"'
  local ui='"ADMOB_REWARDED_IOS":"ca-app-pub-1111111111111111/3333333333"'
  local ud='"SELLER_DOCUMENT":"111.111.111-11"'
  local ue='"SELLER_ADDRESS":"Rua Ficticia, 0"'
  local base="\"FLAVOR\":\"prod\",\"SERVER_URL\":\"https://x\",$ua,$ui,\"APP_STORE_ID\":\"$APPLE_ID\""
  write() { printf '%s' "$2" > "$tmp/$1"; }
  write ok.json "{$base}"
  write outro_id.json "{${base/$APPLE_ID/1234567890}}"
  write extra.json '{"APP_VERSION":"1.0.0+1","N":1,"B":true,"O":{"FLAVOR":"dev"}}'
  write token.json "{$base,\"ACCESS_TOKEN\":\"abc\"}"
  write token_esc.json "{$base,\"ACCESS\\u005fTOKEN\":\"abc\"}"
  write flavor_esc.json "{$base,\"FL\\u0041VOR\":\"dev\"}"
  write repetida.json "{\"FLAVOR\":\"dev\",$base}"
  write chave_igual.json "{$base,\"FLAVOR=dev\":\"x\"}"
  write staging.json "{\"FLAVOR\":\"staging\",\"SERVER_URL\":\"https://x\",$ua,$ui}"
  write sem_url.json "{\"FLAVOR\":\"prod\",$ua,$ui}"
  write http.json "{\"FLAVOR\":\"prod\",\"SERVER_URL\":\"http://x\",$ua,$ui}"
  write sem_ids.json "{\"FLAVOR\":\"prod\",\"SERVER_URL\":\"https://x\"}"
  write vendedor_nome.json '{"SELLER_NAME":"Pessoa Ficticia"}'
  write nome_numero.json "{$base,\"SELLER_NAME\":1}"
  write com_documento.json "{$base,$ud}"
  write com_endereco.json "{$base,$ue}"
  write documento_vazio.json "{$base,\"SELLER_DOCUMENT\":\"\"}"
  write documento_numero.json "{$base,\"SELLER_DOCUMENT\":1}"
  write so_documento.json "{$ud}"
  write documento_esc.json "{$base,\"SELLER\\u005fDOCUMENT\":\"111.111.111-11\"}"
  write teste.json "{\"FLAVOR\":\"prod\",\"SERVER_URL\":\"https://x\",\"ADMOB_REWARDED_ANDROID\":\"ca-app-pub-3940256099942544/5224354917\",\"ADMOB_REWARDED_IOS\":\"ca-app-pub-3940256099942544/1712485313\"}"
  write nao_texto.json "{$base,\"SERVER_URL\":1}"
  write lista.json "[{$base}]"
  write quebrado.json "{$base"
  write release.env 'ACCESS_TOKEN=abc'
  write vazio.json ''
  python3 -I -c 'import sys; d=open(sys.argv[1],"rb").read().decode()
for n,e in (("utf16.json","utf-16"),("utf16le.json","utf-16-le"),("bom.json","utf-8-sig")): open(sys.argv[2]+"/"+n,"wb").write(d.encode(e))' "$tmp/ok.json" "$tmp"
  expect ok  --dart-define-from-file="$tmp/ok.json"
  expect ok  --dart-define-from-file "$tmp/ok.json" --dart-define-from-file="$tmp/extra.json"
  for v in token token_esc flavor_esc repetida chave_igual staging sem_url http sem_ids teste nao_texto lista quebrado vazio utf16 utf16le bom inexistente \
    nome_numero outro_id com_documento com_endereco documento_vazio documento_numero documento_esc so_documento vendedor_nome; do
    expect err --dart-define-from-file="$tmp/$v.json"
  done
  expect ok  --dart-define-from-file="$tmp/ok.json" --dart-define-from-file="$tmp/vendedor_nome.json"
  expect err --dart-define-from-file="$tmp/ok.json" --dart-define-from-file="$tmp/so_documento.json"
  expect err --dart-define-from-file="$tmp/ok.json" "$D"
  expect err "${ok3[@]}" --dart-define-from-file "$tmp/release.env"
  expect err "${ok3[@]}" --dart-define-from-file="$tmp/extra.json,$tmp/token.json"
  # Sem python3 o guarda não lê o arquivo: falha, com a mensagem certa.
  local msg
  # `PATH=…;` e não `PATH=… check`: o bash 3.2 do macOS não limpa o hash na segunda forma (P-836).
  msg="$( (PATH="$tmp/sem-nada"; check --dart-define-from-file="$tmp/ok.json") 2>&1 )" && { echo "FALHA: passou sem python3" >&2; fail=1; }
  [[ "$msg" == *"python3 não encontrado"* ]] || { echo "FALHA: sem python3, mensagem inesperada: $msg" >&2; fail=1; }
  # Teste fechado (D-289, P-906): `--teste-fechado` com o AAB de staging.
  local M='--teste-fechado'
  local FS='--dart-define=FLAVOR=staging'
  local V='--dart-define=APP_VERSION=0.1.0+1'
  local AA='-PadmobAppId=ca-app-pub-1111111111111111~2222222222'
  local tf=("$M" --release "$FS" "$V" "$AA" "$PA" "$PC")
  local SU='--dart-define=SERVER_URL=https://staging.limiar.mastsoft.tech'
  expect ok  "${tf[@]}"
  expect ok  "${tf[@]}" "$SU"
  expect ok  "${tf[@]}" "$SU/"
  expect ok  "${tf[@]}" "$P" '--dart-define=SELLER_NAME=Pessoa Ficticia'
  expect ok  "$M" --build-name=0.1.0 --build-number 1 --dart-define FLAVOR=staging --dart-define APP_VERSION=0.1.0+1 \
    -P admobAppId=ca-app-pub-1111111111111111~2222222222 --android-project-arg=playGamesAppId=123456789012 "$PC"
  # Sem a opção (ou com ela fora do 1º lugar) o staging segue recusado, e o prod não passa nela.
  expect err --release "$FS" "$V" "$AA" "$PA" "$PC"
  expect err "$FS" "$SU" "$A" "$I" "$P" "$PA" "$PC"
  expect err --release "$M" "$FS" "$V" "$AA" "$PA" "$PC"
  expect err "$M" "${ok3[@]}" "$V" "$AA" "$PA" "$PC"
  expect err "$M"
  # FLAVOR: falta, outro valor, repetido.
  expect err "$M" "$V" "$AA" "$PA" "$PC"
  for v in prod dev Staging ''; do expect err "$M" "--dart-define=FLAVOR=$v" "$V" "$AA" "$PA" "$PC"; done
  expect err "${tf[@]}" "$FS"
  expect err "${tf[@]}" "$F"
  # SERVER_URL: só o https do staging, uma vez.
  for v in '' http://staging.limiar.mastsoft.tech https://api.limiar.mastsoft.tech https://staging.limiar.mastsoft.tech.example.test https://staging.limiar.mastsoft.tech/x; do
    expect err "${tf[@]}" "--dart-define=SERVER_URL=$v"
  done
  expect err "${tf[@]}" "$SU" "$SU"
  # APP_VERSION.
  expect err "$M" "$FS" "$AA" "$PA" "$PC"
  expect err "${tf[@]}" "$V"
  for v in '' 'a b' 0.1.0_1 123456789012345678901234567890123; do
    expect err "$M" "$FS" "--dart-define=APP_VERSION=$v" "$AA" "$PA" "$PC"
  done
  # Defines de teste, blocos de anúncio, dados do vendedor e nomes desconhecidos.
  for v in ACCESS_TOKEN=abc ACCESS_TOKEN= AGE_SIGNAL_FAKE=adult AGE_SIGNAL_FAKE= \
    ADMOB_STAGING_REWARDED_ANDROID=ca-app-pub-1111111111111111/2222222222 ADMOB_STAGING_REWARDED_IOS= \
    ADMOB_TEST_DEVICE=00000000000000000000000000000000 ADMOB_UMP_DEBUG_GEOGRAPHY=eea ADMOB_UMP_TEST_DEVICE=x \
    SYNC_PROBE=true SYNC_PROBE SELLER_DOCUMENT=111.111.111-11 'SELLER_ADDRESS=Rua Ficticia, 0' \
    OUTRO=1 flavor=staging ''; do
    expect err "${tf[@]}" "--dart-define=$v"
    expect err "${tf[@]}" --dart-define "$v"
  done
  expect err "${tf[@]}" "$A"
  expect err "${tf[@]}" "$I"
  expect err "${tf[@]}" "$TA"
  expect err "${tf[@]}" --dart-define=APP_STORE_ID=abc
  expect err "${tf[@]}" "$P" "$P"
  expect err "${tf[@]}" '--dart-define=SELLER_NAME=<nome>'
  # Formas recusadas também no modo normal.
  for v in -DFLAVOR=dev --dart-defines=FLAVOR=dev --DartDefines=FLAVOR=dev --extra-front-end-options=-DFLAVOR=dev \
    -Pdart-defines=x -Pextra-front-end-options=x --android-project-arg=dart-defines=x -- \
    -PlimiarReleaseComChaveDeDebug=true --android-project-args=limiarReleaseComChaveDeDebug=false \
    -PoutraCoisa=1 -P; do
    expect err "${tf[@]}" "$v"
  done
  # IDs na linha de comando: falta, repetido, de teste, fictício do CI e formato.
  expect err "$M" "$FS" "$V" "$PA" "$PC"
  expect err "$M" "$FS" "$V" "$AA" "$PC"
  expect err "$M" "$FS" "$V" "$AA" "$PA"
  expect err "${tf[@]}" "$AA"
  expect err "${tf[@]}" "$PA"
  expect err "${tf[@]}" "$PC"
  for v in '' ca-app-pub-3940256099942544~3347511713 ca-app-pub-0000000000000000~0000000000 \
    ca-app-pub-1111111111111111/2222222222 qualquer; do
    expect err "$M" "$FS" "$V" "-PadmobAppId=$v" "$PA" "$PC"
  done
  expect err "$M" "$FS" "$V" "$AA" -PplayGamesAppId=000000000000 "$PC"
  expect err "$M" "$FS" "$V" "$AA" "$PA" -PplayGamesServerClientId=000000000000-ficticio.apps.googleusercontent.com
  expect err "$M" "$FS" "$V" "$AA,playGamesAppId=123456789012" "$PC"
  # Arquivo de defines: as mesmas regras, inclusive para chaves que só este modo olha.
  local proj=("$AA" "$PA" "$PC")
  local tb='"FLAVOR":"staging","APP_VERSION":"0.1.0+1"'
  write tf.json "{$tb}"
  write tf_url.json "{$tb,\"SERVER_URL\":\"https://staging.limiar.mastsoft.tech\"}"
  write tf_probe.json "{$tb,\"SYNC_PROBE\":true}"
  write tf_idade.json "{$tb,\"AGE_SIGNAL_FAKE\":\"adult\"}"
  write tf_token.json "{$tb,\"ACCESS_TOKEN\":\"abc\"}"
  write tf_doc.json "{$tb,$ud}"
  write tf_outro.json "{$tb,\"OUTRO\":\"1\"}"
  write tf_ok.json "{$tb,\"ok\":\"1\"}"
  write tf_versao.json '{"FLAVOR":"staging","APP_VERSION":1}'
  expect ok  "$M" --dart-define-from-file="$tmp/tf.json" "${proj[@]}"
  expect ok  "$M" --dart-define-from-file "$tmp/tf_url.json" "${proj[@]}"
  for v in tf_probe tf_idade tf_token tf_doc tf_outro tf_ok tf_versao ok utf16 release inexistente; do
    expect err "$M" --dart-define-from-file="$tmp/$v.json" "${proj[@]}"
  done
  expect err --dart-define-from-file="$tmp/tf.json"
  # Nenhuma recusa do teste fechado imprime o valor.
  for v in "--dart-define=$secret=1" "--dart-define=OUTRO=$secret" "--dart-define=SYNC_PROBE=$secret" \
    "--dart-define=APP_VERSION=$secret $secret" "--dart-define=SERVER_URL=$secret" "-PadmobAppId=$secret" "-P$secret=1"; do
    out="$( (check "${tf[@]}" "$v") 2>&1 )" && { echo "FALHA: o teste fechado aceitou o que devia recusar" >&2; fail=1; }
    [[ "$out" != *"$secret"* ]] || { echo "FALHA: a recusa do teste fechado imprimiu o valor" >&2; fail=1; }
  done
  rm -rf "$tmp"
  [[ $fail -eq 0 ]] && echo "self-test ok"
  return $fail
}

if [[ "${1:-}" == "--self-test" ]]; then
  [[ $# -eq 1 ]] || { echo "uso: $0 --self-test" >&2; exit 2; }
  self_test
else
  check "$@"
fi
