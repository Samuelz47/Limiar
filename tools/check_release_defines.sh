#!/usr/bin/env bash
# Confere os --dart-define de um build de RELEASE do app (P-27, SEC-T16-04):
#   - FLAVOR=prod, exatamente uma vez (nada de `Prod`, `production`, ausente ou repetido);
#   - nenhum ACCESS_TOKEN (nem em --dart-define, nem em --dart-define-from-file).
# Uso:  tools/check_release_defines.sh <os mesmos argumentos do flutter build> \
#         && flutter build ipa --release <os mesmos argumentos>
#       tools/check_release_defines.sh --self-test
set -euo pipefail

check() {
  local flavors=() has_token=0 prev="" arg value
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
}

# Arquivo de defines (JSON): só procura as chaves, sem imprimir valores.
FILE_TOKEN=0
FILE_FLAVORS=()
scan_file() {
  local file="$1"
  if [[ ! -f "$file" ]]; then echo "ERRO: $file não existe." >&2; return 1; fi
  if grep -Eq '"ACCESS_TOKEN"' "$file"; then FILE_TOKEN=1; fi
  local f
  while IFS= read -r f; do FILE_FLAVORS+=("$f"); done < <(
    grep -Eo '"FLAVOR"[[:space:]]*:[[:space:]]*"[^"]*"' "$file" | sed -E 's/.*:[[:space:]]*"([^"]*)"/\1/')
}

self_test() {
  local fail=0
  expect() { # expect ok|err args...
    local want="$1"; shift
    FILE_TOKEN=0; FILE_FLAVORS=()
    if (check "$@") >/dev/null 2>&1; then got=ok; else got=err; fi
    if [[ "$got" != "$want" ]]; then echo "FALHA: esperado $want com: $*" >&2; fail=1; fi
  }
  expect ok  --release --dart-define=FLAVOR=prod
  expect ok  --dart-define FLAVOR=prod --dart-define=SERVER_URL=https://x
  expect err --release
  expect err --dart-define=FLAVOR=Prod
  expect err --dart-define=FLAVOR=production
  expect err --dart-define=FLAVOR=staging
  expect err --dart-define=FLAVOR=dev
  expect err --dart-define=FLAVOR=prod --dart-define=FLAVOR=dev
  expect err --dart-define=FLAVOR=prod --dart-define=ACCESS_TOKEN=abc
  expect err --dart-define=FLAVOR=prod --dart-define ACCESS_TOKEN=abc
  expect err --dart-define=FLAVOR=prod --dart-define=ACCESS_TOKEN=
  local tmp; tmp="$(mktemp -d)"
  printf '{"FLAVOR":"prod"}' > "$tmp/ok.json"
  printf '{"FLAVOR":"prod","ACCESS_TOKEN":"abc"}' > "$tmp/token.json"
  printf '{"FLAVOR":"staging"}' > "$tmp/staging.json"
  expect ok  --dart-define-from-file="$tmp/ok.json"
  expect err --dart-define-from-file="$tmp/token.json"
  expect err --dart-define-from-file "$tmp/staging.json"
  expect err --dart-define-from-file="$tmp/inexistente.json"
  rm -rf "$tmp"
  [[ $fail -eq 0 ]] && echo "self-test ok"
  return $fail
}

if [[ "${1:-}" == "--self-test" ]]; then self_test; else check "$@"; fi
