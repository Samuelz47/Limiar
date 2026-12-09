#!/usr/bin/env bash
# Gera os DTOs Dart dos JSON Schemas do servidor (M3-T3).
#   tools/gen_contracts.sh          regenera mobile/lib/contracts/contracts.g.dart
#   tools/gen_contracts.sh --check  só confere: falha se o arquivo versionado difere do gerado (CI)
# Requer python3 e o `dart` do Flutter no PATH (o arquivo sai formatado por `dart format`).
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
target="$root/mobile/lib/contracts/contracts.g.dart"

generate() { # $1 = arquivo de saída
  python3 -I "$root/tools/gen_contracts.py" --out "$1" >/dev/null
  # `dart format` lê o language version do pubspec mais próximo: formata dentro do pacote
  (cd "$root/mobile" && dart format "$1" >/dev/null)
}

if [[ "${1:-}" == "--check" ]]; then
  # o arquivo temporário precisa ficar dentro do pacote para o `dart format` usar a mesma config
  tmp="$root/mobile/lib/contracts/.contracts.check.g.dart"
  trap 'rm -f "$tmp"' EXIT
  generate "$tmp"
  if ! diff -u "$target" "$tmp" >&2; then
    echo "contracts.g.dart está desatualizado: rode tools/gen_contracts.sh e commite." >&2
    exit 1
  fi
  echo "contracts.g.dart em dia."
else
  python3 -I "$root/tools/gen_contracts.py" --out "$target"
  (cd "$root/mobile" && dart format "$target")
fi
