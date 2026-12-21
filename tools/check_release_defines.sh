#!/usr/bin/env bash
# Confere os --dart-define de um build de RELEASE do app (P-27, SEC-T16-04):
#   - FLAVOR=prod, exatamente uma vez (nada de `Prod`, `production`, ausente ou repetido);
#   - nenhum ACCESS_TOKEN (nem em --dart-define, nem em --dart-define-from-file);
#   - ADMOB_REWARDED_ANDROID e ADMOB_REWARDED_IOS, cada um exatamente uma vez, no formato de bloco
#     `ca-app-pub-<16 dígitos>/<10 dígitos>` e **fora** do publisher de teste do Google
#     (3940256099942544): sem eles o prod fica sem vídeo; com um de teste, o anúncio credita sem
#     receita e é tráfego inválido (SEC-R121-02, P-196, P-209 b; M4-T30).
# Uso:  tools/check_release_defines.sh <os mesmos argumentos do flutter build> \
#         && flutter build ipa --release <os mesmos argumentos>
#       tools/check_release_defines.sh --self-test
set -euo pipefail

check() {
  local flavors=() has_token=0 prev="" arg value ad_android=() ad_ios=()
  for arg in "$@"; do
    value=""
    if [[ "$prev" == "--dart-define" ]]; then value="$arg"
    elif [[ "$arg" == --dart-define=* ]]; then value="${arg#--dart-define=}"
    elif [[ "$prev" == "--dart-define-from-file" ]]; then
      scan_file "$arg" || return 1
    elif [[ "$arg" == --dart-define-from-file=* ]]; then
      scan_file "${arg#--dart-define-from-file=}" || return 1
    fi
    case "$value" in
      FLAVOR=*) flavors+=("${value#FLAVOR=}") ;;
      ACCESS_TOKEN|ACCESS_TOKEN=*) has_token=1 ;;
      ADMOB_REWARDED_ANDROID=*) ad_android+=("${value#*=}") ;;
      ADMOB_REWARDED_IOS=*) ad_ios+=("${value#*=}") ;;
    esac
    prev="$arg"
  done
  if [[ $has_token -eq 1 || ${FILE_TOKEN:-0} -eq 1 ]]; then
    echo "ERRO: build de release com ACCESS_TOKEN (o token de tester não vai para o binário)." >&2
    return 1
  fi
  local all=("${flavors[@]}" ${FILE_FLAVORS:+"${FILE_FLAVORS[@]}"})
  if [[ ${#all[@]} -ne 1 || "${all[0]}" != "prod" ]]; then
    echo "ERRO: o release exige --dart-define=FLAVOR=prod exatamente uma vez (veio: ${all[*]:-nada})." >&2
    return 1
  fi
  ad_android+=(${FILE_AD_ANDROID:+"${FILE_AD_ANDROID[@]}"})
  ad_ios+=(${FILE_AD_IOS:+"${FILE_AD_IOS[@]}"})
  check_ad_unit ANDROID "${ad_android[@]:-}" || return 1
  check_ad_unit IOS "${ad_ios[@]:-}" || return 1
}

# Um ID de bloco Rewarded por plataforma: exatamente um, real (nunca o publisher de teste).
check_ad_unit() {
  local platform="$1"; shift
  local ids=("$@")
  [[ ${#ids[@]} -eq 1 && -z "${ids[0]}" ]] && ids=()
  if [[ ${#ids[@]} -ne 1 ]]; then
    echo "ERRO: o release exige --dart-define=ADMOB_REWARDED_$platform=<ID do bloco> exatamente uma vez (vieram ${#ids[@]})." >&2
    return 1
  fi
  local id="${ids[0]}"
  if [[ "$id" == *3940256099942544* ]]; then
    echo "ERRO: ADMOB_REWARDED_$platform é um ID de TESTE do Google (3940256099942544); o release usa o ID real da conta AdMob." >&2
    return 1
  fi
  if ! [[ "$id" =~ ^ca-app-pub-[0-9]{16}/[0-9]{10}$ ]]; then
    echo "ERRO: ADMOB_REWARDED_$platform fora do formato ca-app-pub-<16 dígitos>/<10 dígitos>." >&2
    return 1
  fi
}

# Arquivo de defines (JSON): só procura as chaves, sem imprimir valores.
FILE_TOKEN=0
FILE_FLAVORS=()
FILE_AD_ANDROID=()
FILE_AD_IOS=()
scan_file() {
  local file="$1"
  if [[ ! -f "$file" ]]; then echo "ERRO: $file não existe." >&2; return 1; fi
  if grep -Eq '"ACCESS_TOKEN"' "$file"; then FILE_TOKEN=1; fi
  local f
  while IFS= read -r f; do FILE_FLAVORS+=("$f"); done < <(
    grep -Eo '"FLAVOR"[[:space:]]*:[[:space:]]*"[^"]*"' "$file" | sed -E 's/.*:[[:space:]]*"([^"]*)"/\1/')
  # Os IDs de bloco não são segredo (vão no binário); a mensagem de erro não os imprime.
  while IFS= read -r f; do FILE_AD_ANDROID+=("$f"); done < <(
    grep -Eo '"ADMOB_REWARDED_ANDROID"[[:space:]]*:[[:space:]]*"[^"]*"' "$file" | sed -E 's/.*:[[:space:]]*"([^"]*)"/\1/')
  while IFS= read -r f; do FILE_AD_IOS+=("$f"); done < <(
    grep -Eo '"ADMOB_REWARDED_IOS"[[:space:]]*:[[:space:]]*"[^"]*"' "$file" | sed -E 's/.*:[[:space:]]*"([^"]*)"/\1/')
}

self_test() {
  local fail=0
  # IDs sintéticos (publisher fictício) e os de teste públicos do Google.
  local A='--dart-define=ADMOB_REWARDED_ANDROID=ca-app-pub-1111111111111111/2222222222'
  local I='--dart-define=ADMOB_REWARDED_IOS=ca-app-pub-1111111111111111/3333333333'
  local TA='--dart-define=ADMOB_REWARDED_ANDROID=ca-app-pub-3940256099942544/5224354917'
  local TI='--dart-define=ADMOB_REWARDED_IOS=ca-app-pub-3940256099942544/1712485313'
  expect() { # expect ok|err args...
    local want="$1"; shift
    FILE_TOKEN=0; FILE_FLAVORS=(); FILE_AD_ANDROID=(); FILE_AD_IOS=()
    if (check "$@") >/dev/null 2>&1; then got=ok; else got=err; fi
    if [[ "$got" != "$want" ]]; then echo "FALHA: esperado $want com: $*" >&2; fail=1; fi
  }
  expect ok  --release --dart-define=FLAVOR=prod "$A" "$I"
  expect ok  --dart-define FLAVOR=prod --dart-define=SERVER_URL=https://x "$A" "$I"
  expect err --release "$A" "$I"
  expect err --dart-define=FLAVOR=Prod "$A" "$I"
  expect err --dart-define=FLAVOR=production "$A" "$I"
  expect err --dart-define=FLAVOR=staging "$A" "$I"
  expect err --dart-define=FLAVOR=dev "$A" "$I"
  expect err --dart-define=FLAVOR=prod --dart-define=FLAVOR=dev "$A" "$I"
  expect err --dart-define=FLAVOR=prod --dart-define=ACCESS_TOKEN=abc "$A" "$I"
  expect err --dart-define=FLAVOR=prod --dart-define ACCESS_TOKEN=abc "$A" "$I"
  expect err --dart-define=FLAVOR=prod --dart-define=ACCESS_TOKEN= "$A" "$I"
  # IDs do AdMob (P-196, P-209 b): falta, teste, formato, repetição.
  expect err --dart-define=FLAVOR=prod
  expect err --dart-define=FLAVOR=prod "$A"
  expect err --dart-define=FLAVOR=prod "$I"
  expect err --dart-define=FLAVOR=prod --dart-define=ADMOB_REWARDED_ANDROID= "$I"
  expect err --dart-define=FLAVOR=prod "$TA" "$TI"
  expect err --dart-define=FLAVOR=prod "$TA" "$I"
  expect err --dart-define=FLAVOR=prod "$A" "$TI"
  expect err --dart-define=FLAVOR=prod --dart-define ADMOB_REWARDED_ANDROID=ca-app-pub-3940256099942544/9999999999 "$I"
  expect err --dart-define=FLAVOR=prod --dart-define=ADMOB_REWARDED_ANDROID=ca-app-pub-1111111111111111~2222222222 "$I"
  expect err --dart-define=FLAVOR=prod --dart-define=ADMOB_REWARDED_ANDROID=qualquer-coisa "$I"
  expect err --dart-define=FLAVOR=prod "$A" "$A" "$I"
  local tmp; tmp="$(mktemp -d)"
  printf '{"FLAVOR":"prod","ADMOB_REWARDED_ANDROID":"ca-app-pub-1111111111111111/2222222222","ADMOB_REWARDED_IOS":"ca-app-pub-1111111111111111/3333333333"}' > "$tmp/ok.json"
  printf '{"FLAVOR":"prod","ACCESS_TOKEN":"abc","ADMOB_REWARDED_ANDROID":"ca-app-pub-1111111111111111/2222222222","ADMOB_REWARDED_IOS":"ca-app-pub-1111111111111111/3333333333"}' > "$tmp/token.json"
  printf '{"FLAVOR":"staging","ADMOB_REWARDED_ANDROID":"ca-app-pub-1111111111111111/2222222222","ADMOB_REWARDED_IOS":"ca-app-pub-1111111111111111/3333333333"}' > "$tmp/staging.json"
  printf '{"FLAVOR":"prod"}' > "$tmp/sem_ids.json"
  printf '{"FLAVOR":"prod","ADMOB_REWARDED_ANDROID":"ca-app-pub-3940256099942544/5224354917","ADMOB_REWARDED_IOS":"ca-app-pub-3940256099942544/1712485313"}' > "$tmp/teste.json"
  expect ok  --dart-define-from-file="$tmp/ok.json"
  expect err --dart-define-from-file="$tmp/token.json"
  expect err --dart-define-from-file "$tmp/staging.json"
  expect err --dart-define-from-file="$tmp/inexistente.json"
  expect err --dart-define-from-file="$tmp/sem_ids.json"
  expect err --dart-define-from-file="$tmp/teste.json"
  rm -rf "$tmp"
  [[ $fail -eq 0 ]] && echo "self-test ok"
  return $fail
}

if [[ "${1:-}" == "--self-test" ]]; then self_test; else check "$@"; fi
