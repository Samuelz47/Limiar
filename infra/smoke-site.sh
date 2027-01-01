#!/usr/bin/env bash
# Confere o site público no ar (M4-T41): certificado, páginas, app-ads.txt, 404, cabeçalhos e redirecionamento de http.
#
#   ./smoke-site.sh                        # limiar.mastsoft.tech
#   ./smoke-site.sh outro.dominio
#   EXPECT_ANDROID_APP_LINKS=1 ./smoke-site.sh        # exige /.well-known/assetlinks.json 200
#   EXPECT_APPLE_UNIVERSAL_LINKS=1 ./smoke-site.sh    # exige /.well-known/apple-app-site-association 200
#
# Teste local (site/test-site.sh): CACERT=<raiz.pem> RESOLVE=<ip da borda> ./smoke-site.sh
# Nunca mostra o conteúdo das páginas: os Termos levam documento e endereço do vendedor.
set -euo pipefail

domain=${1:-limiar.mastsoft.tech}
base="https://$domain"
opts=(--silent --max-time 10)
[[ -n ${CACERT:-} ]] && opts+=(--cacert "$CACERT")
[[ -n ${RESOLVE:-} ]] && opts+=(--resolve "$domain:443:$RESOLVE" --resolve "$domain:80:$RESOLVE")
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
failures=0

ok() { printf '  ok    %s\n' "$1"; }
fail() { printf '  FALHA %s: %s\n' "$1" "$2"; failures=$((failures + 1)); }

fetch() { # url → $status, $tmp/body e $tmp/headers
  : > "$tmp/body"; : > "$tmp/headers"
  status=$(curl "${opts[@]}" -o "$tmp/body" -D "$tmp/headers" -w '%{http_code}' "$1" || true)
}
header() { tr -d '\r' < "$tmp/headers" | awk -v n="$1" '{i=index($0,":")} i && tolower(substr($0,1,i-1))==n {print substr($0,i+2)}'; }

page() { # nome, caminho, status esperado, tipo esperado, trecho que prova que é a página certa
  local sobra
  fetch "$base$2"
  if [[ $status != "$3" ]]; then fail "$1" "respondeu $status; esperado $3"; return 0; fi
  if [[ $(header content-type) != "$4"* ]]; then fail "$1" "tipo '$(header content-type)'; esperado $4"; return 0; fi
  if ! grep -qF -- "$5" "$tmp/body"; then fail "$1" "respondeu $3, mas não é a página esperada"; return 0; fi
  for sobra in '{{' '[PO]' '[REVISÃO JURÍDICA]'; do
    if grep -qF -- "$sobra" "$tmp/body"; then fail "$1" "sobrou $sobra"; return 0; fi
  done
  ok "$1: $3"
}

security_headers() { # onde (confere a última resposta buscada)
  local name want got wrong=()
  while IFS='|' read -r name want; do
    got=$(header "$name")
    [[ $got == "$want" ]] || wrong+=("$name='$got'")
  done <<'H'
strict-transport-security|max-age=31536000
x-content-type-options|nosniff
referrer-policy|no-referrer
content-security-policy|default-src 'none'; style-src 'self'; img-src 'self'; font-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'
set-cookie|
H
  if (( ${#wrong[@]} )); then fail "cabeçalhos de segurança ($1)" "${wrong[*]}"; else ok "cabeçalhos de segurança ($1)"; fi
}

echo "Smoke de $base"
rc=0
curl "${opts[@]}" -o /dev/null "$base/" || rc=$?
case $rc in
  0) ok "certificado válido" ;;
  6) echo "  FALHA o DNS não resolve $domain"; exit 1 ;;
  7|28) echo "  FALHA ninguém respondeu na porta 443 de $domain"; exit 1 ;;
  60) echo "  FALHA certificado inválido. Rota recém-instalada: espere 1 minuto e rode de novo; depois disso, infra/README.md, \"Site\""; exit 1 ;;
  *) echo "  FALHA conexão HTTPS (curl saiu com $rc)"; exit 1 ;;
esac

page "início" / 200 text/html '<title>Limiar'
security_headers início
for p in termos privacidade faq excluir-conta contato amigo sala; do
  # O endereço canônico de cada página está nela mesma: prova que veio a página certa.
  page "/$p/" "/$p/" 200 text/html "<link rel=\"canonical\" href=\"https://limiar.mastsoft.tech/$p/\">"
  page "/$p (sem barra)" "/$p" 200 text/html "<link rel=\"canonical\" href=\"https://limiar.mastsoft.tech/$p/\">"
done
page "/assets/site.css" /assets/site.css 200 text/css ''
page "/app-ads.txt" /app-ads.txt 200 text/plain 'google.com, '
if grep -qxE 'google\.com, pub-[0-9]{16}, DIRECT, f08c47fec0942fa0' "$tmp/body" && ! grep -qF pub-3940256099942544 "$tmp/body"; then
  ok "/app-ads.txt com ID de editor no formato do Google"
else
  fail "/app-ads.txt" "linha fora do formato do Google ou com o ID de teste"
fi
well_known() { # caminho, trecho esperado quando publicado, exigido (0|1)
  local sobra
  fetch "$base$1"
  if [[ $status == 404 && $3 != 1 ]]; then
    ok "$1: 404 (assinatura ainda não preenchida)"
    return 0
  fi
  if [[ $status != 200 ]]; then fail "$1" "respondeu $status; esperado 200 (sem redirecionamento)"; return 0; fi
  if [[ $(header content-type) != application/json* ]]; then fail "$1" "tipo '$(header content-type)'; esperado application/json"; return 0; fi
  if ! grep -qF -- "$2" "$tmp/body"; then fail "$1" "conteúdo inesperado"; return 0; fi
  for sobra in '{{' '[PO]' '[REVISÃO JURÍDICA]'; do
    if grep -qF -- "$sobra" "$tmp/body"; then fail "$1" "sobrou $sobra"; return 0; fi
  done
  ok "$1: 200 (application/json)"
}
well_known "/.well-known/assetlinks.json" '"tech.mastsoft.limiar"' "${EXPECT_ANDROID_APP_LINKS:-0}"
well_known "/.well-known/apple-app-site-association" '"/amigo"' "${EXPECT_APPLE_UNIVERSAL_LINKS:-0}"
page "endereço desconhecido" /nao-existe-smoke 404 text/html 'href="/"'
security_headers 404
page "a api não atende neste domínio (/health)" /health 404 text/html 'href="/"'

fetch "http://$domain/termos/"
if [[ $status == 30[18] && $(header location) == "$base/termos/" ]]; then
  ok "http redireciona para https: $status"
else
  fail "http redireciona para https" "$status para '$(header location)'"
fi

if (( failures > 0 )); then echo "$failures verificação(ões) falharam."; exit 1; fi
echo "Tudo ok."
