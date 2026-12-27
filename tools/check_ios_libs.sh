#!/usr/bin/env bash
# Confere o inventário das bibliotecas iOS (P-549): o que o build resolveu pelo Swift Package Manager
# tem de ser igual ao `Package.resolved` versionado. Compara só os pins (pacote, origem, versão e
# revisão). Uso, da raiz do repositório, depois do build:
#   tools/check_ios_libs.sh              confere
#   tools/check_ios_libs.sh --self-test  prova que a conferência pega mudança
# Ao mudar de propósito (plugin ou SDK novo): conferir a licença, atualizar `mobile/assets/LICENSES.md`,
# `mobile/tool/gen_native_licenses.py` e versionar o `Package.resolved` novo.
set -euo pipefail

LISTA=mobile/ios/Runner.xcworkspace/xcshareddata/swiftpm/Package.resolved

pins() {
  jq -e -S '[.pins[] | {identity, location, version: .state.version, revision: .state.revision}]
            | if length == 0 then false else sort_by(.identity) end' "$1"
}

# compara <versionado> <resolvido>
compara() {
  local esperado achado
  esperado=$(pins "$1") || { echo "ERRO: sem pins legíveis em $1" >&2; return 2; }
  achado=$(pins "$2") || { echo "ERRO: sem pins legíveis em $2" >&2; return 2; }
  diff <(echo "$esperado") <(echo "$achado") || { echo "ERRO: as versões resolvidas mudaram ($2)" >&2; return 1; }
}

confere() {
  local tmp rc=0 arquivo
  tmp=$(mktemp)
  # Fora do Swift Package Manager o inventário não enxerga: nada de CocoaPods.
  if [[ -e mobile/ios/Podfile.lock ]]; then
    echo "ERRO: o build usou CocoaPods (mobile/ios/Podfile.lock); o inventário só cobre o SPM" >&2
    rc=1
  fi
  if [[ ! -f $LISTA ]]; then
    echo "ERRO: o build não deixou $LISTA" >&2
    return 2
  fi
  # O workspace e o projeto têm cada um o seu arquivo: todo o que existir tem de bater com o versionado.
  while IFS= read -r arquivo; do
    if ! git show "HEAD:$LISTA" >"$tmp" 2>/dev/null; then
      echo "ERRO: $LISTA não está versionado. Conteúdo resolvido neste build ($arquivo):" >&2
      cat "$arquivo"
      rc=1
    elif ! compara "$tmp" "$arquivo"; then
      cat "$arquivo"
      rc=1
    fi
  done < <(find mobile/ios -name Package.resolved -path '*/xcshareddata/swiftpm/*' -not -path '*/ephemeral/*')
  rm -f "$tmp"
  [[ $rc -ne 0 ]] || { echo "ok: bibliotecas iOS iguais ao inventário"; pins "$LISTA"; }
  return $rc
}

self_test() {
  local tmp falhas=0
  tmp=$(mktemp -d)
  cat >"$tmp/base" <<'JSON'
{"originHash":"a","version":3,"pins":[
  {"identity":"x","location":"https://example.invalid/x","state":{"revision":"r1","version":"1.0.0"}},
  {"identity":"y","location":"https://example.invalid/y","state":{"revision":"r2","version":"2.0.0"}}]}
JSON
  espera() { # espera <código> <descrição> <arquivo>
    local rc=0
    compara "$tmp/base" "$3" >/dev/null 2>&1 || rc=$?
    [[ $rc -eq $1 ]] || { echo "FALHA: $2 (saiu $rc, esperado $1)" >&2; falhas=1; }
  }
  caso() { jq "$1" "$tmp/base" >"$tmp/novo"; espera "$2" "$3" "$tmp/novo"; }
  caso '.' 0 "iguais passam"
  caso '.originHash = "b" | .pins |= reverse' 0 "originHash e ordem não contam"
  caso '.pins[0].state.version = "1.0.1"' 1 "versão nova reprova"
  caso '.pins[0].state.revision = "r9"' 1 "revisão nova reprova"
  caso '.pins[1].location += "-outra"' 1 "origem nova reprova"
  caso '.pins += [{"identity":"z","location":"l","state":{"revision":"r","version":"1"}}]' 1 "pacote novo reprova"
  caso 'del(.pins[1])' 1 "pacote que saiu reprova"
  caso '.pins = []' 2 "sem pins reprova"
  espera 2 "arquivo que não existe reprova" "$tmp/nao-existe"
  rm -rf "$tmp"
  [[ $falhas -ne 0 ]] || echo "self-test ok"
  return $falhas
}

case "${1:-}" in
  --self-test) self_test ;;
  "") cd "$(dirname "$0")/.." && confere ;;
  *) echo "uso: $0 [--self-test]" >&2; exit 2 ;;
esac
