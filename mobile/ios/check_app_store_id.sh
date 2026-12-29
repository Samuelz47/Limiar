#!/bin/bash
# P-837 (D-287, D-275): recusa o build de Release do iOS sem o APP_STORE_ID. Sem ele o app sai sem
# o botão ATUALIZAR, e essa instalação nunca o ganha. Roda no Xcode (1ª fase do target Runner), que
# pega o `flutter build ios|ipa` e o Archive; não substitui tools/check_release_defines.sh.
#
# Regra, sobre o DART_DEFINES (itens em base64, separados por vírgula):
#   - Debug e Profile: não confere;
#   - FLAVOR=dev ou FLAVOR=staging, uma vez: não confere (Release de teste no aparelho);
#   - FLAVOR=prod, ausente ou qualquer outra coisa: exige APP_STORE_ID=<só dígitos>, uma vez;
#   - build sem assinatura no GitHub Actions, sem FLAVOR nem APP_STORE_ID: passa com aviso (o
#     ci-ios só compila; o resultado não é instalável).
# Nenhuma mensagem imprime o valor de um define.
#
# Teste: mobile/ios/check_app_store_id.sh --self-test
set -euo pipefail

check() {
  case "${CONFIGURATION:-}" in Debug|Profile) return 0 ;; esac

  local items=() item define flavors=0 flavor='' ids=0 id=''
  IFS=, read -r -a items <<< "${DART_DEFINES:-}"
  for item in ${items[@]+"${items[@]}"}; do
    # o `x` preserva quebra de linha no fim do valor, que o $( ) cortaria
    define="$(printf '%s' "$item" | base64 --decode 2>/dev/null; printf x)"
    define="${define%x}"
    case "$define" in
      FLAVOR=*) flavors=$((flavors + 1)); flavor="${define#*=}" ;;
      APP_STORE_ID=*) ids=$((ids + 1)); id="${define#*=}" ;;
    esac
  done

  if [[ $flavors -eq 1 && ( $flavor == dev || $flavor == staging ) ]]; then return 0; fi
  local format='^[1-9][0-9]*$'
  if [[ $ids -eq 1 && $id =~ $format ]]; then return 0; fi
  if [[ ${GITHUB_ACTIONS:-} == true && ${CODE_SIGNING_ALLOWED:-} == NO && $flavors -eq 0 && $ids -eq 0 ]]; then
    echo "warning: build sem assinatura no CI, sem APP_STORE_ID (não serve para publicar)."
    return 0
  fi

  # "error:" no começo da linha faz o Xcode e o flutter mostrarem a mensagem.
  echo "error: Release do iOS sem APP_STORE_ID válido (vieram $ids; o app sairia sem o botão ATUALIZAR, D-275)." >&2
  echo "error: passe --dart-define=APP_STORE_ID=<ID Apple, só dígitos> exatamente uma vez no flutter build (App Store Connect, Informações do app). Para Archive no Xcode, rode antes: flutter build ios --config-only --release <defines do release>. Release de teste: --dart-define=FLAVOR=dev ou staging." >&2
  return 1
}

self_test() {
  local fail=0
  defines() { # defines CHAVE=valor... -> lista como a do Flutter
    local out='' d
    for d in "$@"; do out="$out${out:+,}$(printf '%s' "$d" | base64 | tr -d '\n')"; done
    printf '%s' "$out"
  }
  expect() { # expect ok|err configuração ci assinatura defines...
    local want="$1" config="$2" ci="$3" signing="$4" got; shift 4
    if (CONFIGURATION="$config" GITHUB_ACTIONS="$ci" CODE_SIGNING_ALLOWED="$signing" \
        DART_DEFINES="$(defines "$@")" check) >/dev/null 2>&1; then got=ok; else got=err; fi
    if [[ $got != "$want" ]]; then echo "FALHA: esperado $want em $config ci=$ci assinatura=$signing com: $*" >&2; fail=1; fi
  }
  local P=APP_STORE_ID=1234567890 F=FLAVOR=prod O=FLUTTER_VERSION=3.0.0 v
  expect ok  Release '' YES "$F" "$P"
  expect ok  Release '' YES "$O" "$F" "$P" SERVER_URL=https://api.example.test
  expect ok  Release '' YES "$P"
  expect err Release '' YES
  expect err Release '' YES "$F"
  expect err Release '' NO "$F"
  expect err Release '' YES "$F" "$P" "$P"
  for v in '' 0 id123 ' 123' '123 ' 12a $'123\n'; do expect err Release '' YES "$F" "APP_STORE_ID=$v"; done
  expect ok  Release '' YES FLAVOR=dev
  expect ok  Release '' YES FLAVOR=staging
  for v in Dev production ''; do expect err Release '' YES "FLAVOR=$v"; done
  expect err Release '' YES FLAVOR=dev "$F"
  expect ok  Debug   '' YES
  expect ok  Profile '' YES "$F"
  expect err ''      '' YES "$F"
  # CI sem assinatura: só sem FLAVOR e sem APP_STORE_ID.
  expect ok  Release true NO "$O"
  expect err Release true YES
  expect err Release true NO "$F"
  expect err Release true NO APP_STORE_ID=abc
  # A recusa não imprime o valor de nenhum define.
  local out secret=segredo-000
  out="$( (CONFIGURATION=Release GITHUB_ACTIONS='' DART_DEFINES="$(defines "FLAVOR=$secret" "APP_STORE_ID=$secret" "ACCESS_TOKEN=$secret")" check) 2>&1 )" \
    && { echo "FALHA: passou com valores inválidos" >&2; fail=1; }
  [[ $out != *"$secret"* && $out != *"$(printf '%s' "$secret" | base64)"* ]] || { echo "FALHA: a recusa imprimiu o valor" >&2; fail=1; }
  [[ $fail -eq 0 ]] && echo "self-test ok"
  return $fail
}

if [[ ${1:-} == --self-test ]]; then self_test; else check; fi
