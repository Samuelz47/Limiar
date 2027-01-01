#!/usr/bin/env bash
# Teste do site sem a VPS (M4-T41): Traefik com os arquivos de infra/traefik, uma api de mentira, o serviço do site e um
# emissor ACME local (Pebble, do Let's Encrypt) no lugar do verdadeiro. Precisa de Docker, openssl, python3 e curl.
#
# Prova: certificado emitido por HTTP-01, smoke-site.sh e smoke.sh verdes ao mesmo tempo, publicar, voltar, publicação ruim que
# não derruba a versão no ar e o smoke-site.sh acusando defeito. Usa nomes e rede próprios e apaga tudo ao sair.
set -euo pipefail
cd "$(dirname "$0")"

TRAEFIK=traefik:v3.6
PEBBLE=ghcr.io/letsencrypt/pebble@sha256:0c81f05db371f436c97fb894bd6d2ab8fc9c8e2ce40f8bef8a8e15941bcd75ef
CADDY=$(sed -n 's/^ *image: //p' docker-compose.yml)
id=limiar-site-teste-$$
net=${TEST_SUBNET:-10.89.77}
tmp=$(cd "$(mktemp -d)" && pwd -P)
export COMPOSE_PROJECT_NAME=$id SITE_EDGE_NETWORK=$id SITE_EDGE_IP=$net.11 SITE_DIR=$tmp/site SITE_VALORES=$tmp/valores.env
export RESOLVE=$net.2
# Tudo aqui é container local: não passar por proxy da máquina, se houver.
export no_proxy=pebble,limiar.mastsoft.tech,staging.limiar.mastsoft.tech
export NO_PROXY=$no_proxy

limpar() {
  local rc=$?
  if (( rc != 0 )); then docker logs --tail 15 "$id-traefik" 2>&1 || true; docker compose logs --tail 15 2>&1 || true; fi
  docker rm -f "$id-traefik" "$id-api" "$id-pebble" "$id-curl" > /dev/null 2>&1 || true
  docker compose down > /dev/null 2>&1 || true
  docker network rm "$id" > /dev/null 2>&1 || true
  rm -rf "$tmp"
}
trap limpar EXIT
passo() { printf '\n== %s\n' "$*"; }
falha() { echo "TESTE FALHOU: $*" >&2; exit 1; }
recusa() { local nome=$1; shift; if "$@" > "$tmp/saida" 2>&1; then cat "$tmp/saida"; falha "$nome devia falhar"; fi; echo "ok: $nome recusado"; }
editar() { # expressão sed, arquivo — funciona em GNU e BSD/macOS sem `sed -i`
  local modo
  modo=$(python3 -c 'import os, sys; print(oct(os.stat(sys.argv[1]).st_mode & 0o777)[2:])' "$2")
  sed "$1" "$2" > "$2.tmp" && mv "$2.tmp" "$2" && chmod "$modo" "$2"
}

passo "Borda, api de mentira e emissor ACME"
docker network create --subnet "$net.0/24" --ip-range "$net.128/25" "$id" > /dev/null
mkdir -p "$tmp/dynamic" "$tmp/pebble"
cp ../traefik/edge-common.yaml ../traefik/limiar-site.yaml "$tmp/dynamic/"
sed -e 's|__LIMIAR_DOMAIN__|staging.limiar.mastsoft.tech|g' -e 's|__LIMIAR_ROTA__|limiar|g' -e 's|__LIMIAR_API_ALIAS__|limiar-api|g' ../traefik/limiar.yaml > "$tmp/dynamic/limiar.yaml"
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj /CN=pebble -addext subjectAltName=DNS:pebble,IP:127.0.0.1 \
  -keyout "$tmp/pebble/key.pem" -out "$tmp/pebble/cert.pem" 2> /dev/null
cat > "$tmp/pebble/config.json" <<'J'
{"pebble": {"listenAddress": "0.0.0.0:14000", "managementListenAddress": "0.0.0.0:15000",
  "certificate": "/pebble/cert.pem", "privateKey": "/pebble/key.pem", "httpPort": 80, "tlsPort": 443}}
J
chmod -R a+rX "$tmp"
docker run -d --name "$id-pebble" --network "$id" --network-alias pebble --memory 64m -v "$tmp/pebble:/pebble:ro" \
  -e PEBBLE_VA_NOSLEEP=1 -e PEBBLE_WFE_NONCEREJECT=0 "$PEBBLE" -config /pebble/config.json > /dev/null
docker run -d --name "$id-api" --network "$id" --network-alias limiar-api --memory 64m "$CADDY" \
  caddy respond --listen :8080 --body 'api de mentira' > /dev/null
docker run -d --name "$id-traefik" --network "$id" --ip "$RESOLVE" --memory 128m \
  --network-alias limiar.mastsoft.tech --network-alias staging.limiar.mastsoft.tech \
  -v "$tmp/dynamic:/dynamic:ro" -v "$tmp/pebble/cert.pem:/ca.pem:ro" -e LEGO_CA_CERTIFICATES=/ca.pem "$TRAEFIK" \
  --entrypoints.http.address=:80 --entrypoints.https.address=:443 \
  --providers.file.directory=/dynamic --providers.file.watch=true \
  --certificatesresolvers.letsencrypt.acme.httpchallenge.entrypoint=http \
  --certificatesresolvers.letsencrypt.acme.caserver=https://pebble:14000/dir \
  --certificatesresolvers.letsencrypt.acme.storage=/tmp/acme.json > /dev/null
# No macOS (Docker Desktop), o host não alcança o IP da rede bridge: o curl roda dentro da rede, com o mesmo Caddy já usado acima.
if [[ $(uname -s) == Darwin ]]; then
  mkdir -p "$tmp/bin"
  darwintmp=${TMPDIR:-/tmp}; darwintmp=${darwintmp%/}
  docker run -d --name "$id-curl" --network "$id" --memory 64m -v "$tmp:$tmp" -v "$darwintmp:$darwintmp" --entrypoint sh "$CADDY" -c 'trap exit TERM INT; while :; do sleep 1; done' > /dev/null
  cat > "$tmp/bin/curl" <<'SH'
#!/bin/sh
exec docker exec -i "$CURL_CONTAINER" curl "$@"
SH
  chmod +x "$tmp/bin/curl"
  export CURL_CONTAINER="$id-curl"
  export PATH="$tmp/bin:$PATH"
fi

passo "Publicar recusa valores faltando, abertos a outros e fora do formato"
recusa "sem arquivo de valores" ./publicar.sh
printf 'DOCUMENTO_DO_VENDEDOR=000.000.000-00\nENDERECO_DO_VENDEDOR=Rua de Teste, 0, Bairro Teste, Cidade/UF, 00000-000\nID_DO_EDITOR_ADMOB=pub-0000000000000000\n' > "$SITE_VALORES"
chmod 644 "$SITE_VALORES"; recusa "arquivo de valores aberto" ./publicar.sh
chmod 600 "$SITE_VALORES"
cp -p "$SITE_VALORES" "$tmp/ruim.env"; editar 's/pub-0*/pub-1/' "$tmp/ruim.env"
SITE_VALORES=$tmp/ruim.env recusa "ID do editor fora do formato" ./publicar.sh
recusa "voltar sem versão anterior" ./publicar.sh voltar

passo "Primeira versão"
./publicar.sh
v1=$(readlink "$SITE_DIR/atual")
inicio=$(docker inspect "$(docker compose ps -q site)" --format '{{.State.StartedAt}}')

passo "Certificado emitido e os dois smokes"
for _ in $(seq 30); do
  curl -sf --max-time 5 --cacert "$tmp/pebble/cert.pem" --resolve "pebble:15000:$(docker inspect "$id-pebble" --format '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}')" \
    https://pebble:15000/roots/0 -o "$tmp/raiz.pem" \
    && curl -s --max-time 5 -o /dev/null --cacert "$tmp/raiz.pem" --resolve "limiar.mastsoft.tech:443:$RESOLVE" https://limiar.mastsoft.tech/ \
    && curl -s --max-time 5 -o /dev/null --cacert "$tmp/raiz.pem" --resolve "staging.limiar.mastsoft.tech:443:$RESOLVE" https://staging.limiar.mastsoft.tech/ \
    && break
  sleep 1
done
export CACERT=$tmp/raiz.pem
../smoke-site.sh
../smoke.sh staging.limiar.mastsoft.tech

docker stats --no-stream --format "memória do site: {{.MemUsage}}" "$(docker compose ps -q site)"

passo "Segunda versão (só Android App Links) e terceira (Android + Apple), sem reiniciar o container"
sleep 1   # o nome da versão leva a hora em segundos
editar 's/Rua de Teste/Avenida de Teste/' "$SITE_VALORES"
printf 'ANDROID_APP_LINKS_SHA256=%s\n' "$(python3 -c 'print(":".join(["AA"]*32))')" >> "$SITE_VALORES"
./publicar.sh
v2_android=$(readlink "$SITE_DIR/atual"); [[ $v2_android != "$v1" ]] || falha "a versão não mudou"
EXPECT_ANDROID_APP_LINKS=1 ../smoke-site.sh
EXPECT_APPLE_UNIVERSAL_LINKS=1 recusa "Apple exigido sem APPLE_TEAM_ID" ../smoke-site.sh

sleep 1
printf 'APPLE_TEAM_ID=ABCDE12345\n' >> "$SITE_VALORES"
./publicar.sh
v2=$(readlink "$SITE_DIR/atual"); [[ $v2 != "$v2_android" ]] || falha "a versão não mudou"
EXPECT_ANDROID_APP_LINKS=1 EXPECT_APPLE_UNIVERSAL_LINKS=1 ../smoke-site.sh
no_ar() { # trecho que tem de estar nos Termos
  curl -s --cacert "$CACERT" --resolve "limiar.mastsoft.tech:443:$RESOLVE" https://limiar.mastsoft.tech/termos/ > "$tmp/termos"
  grep -qF "$1" "$tmp/termos" || falha "os Termos no ar não têm '$1'"
}
no_ar 'Avenida de Teste'
./publicar.sh voltar "$v1"
[[ $(readlink "$SITE_DIR/atual") == "$v1" ]] || falha "o link não voltou"
no_ar 'Rua de Teste'
../smoke-site.sh > /dev/null
[[ $(docker inspect "$(docker compose ps -q site)" --format '{{.State.StartedAt}}') == "$inicio" ]] || falha "o container reiniciou"
./publicar.sh listar
recusa "voltar para fora da pasta" ./publicar.sh voltar ../x

passo "Versão que o serviço não consegue servir não fica no ar"
chmod 000 "$SITE_DIR/$v2/index.html"
recusa "versão ilegível" ./publicar.sh voltar "$v2"
[[ $(readlink "$SITE_DIR/atual") == "$v1" ]] || falha "ficou no ar a versão quebrada"
chmod 644 "$SITE_DIR/$v2/index.html"
mv "$SITE_DIR/$v2/app-ads.txt" "$tmp/app-ads-v2.txt"
recusa "versão sem app-ads.txt (SEC-S1-138)" ./publicar.sh voltar "$v2"
[[ $(readlink "$SITE_DIR/atual") == "$v1" ]] || falha "ficou no ar versão sem app-ads.txt"
mv "$tmp/app-ads-v2.txt" "$SITE_DIR/$v2/app-ads.txt"
mv "$SITE_DIR/$v2/termos/index.html" "$tmp/termos-v2.html"
recusa "versão sem termos/index.html (SEC-S1-138)" ./publicar.sh voltar "$v2"
[[ $(readlink "$SITE_DIR/atual") == "$v1" ]] || falha "ficou no ar versão sem termos"
mv "$tmp/termos-v2.html" "$SITE_DIR/$v2/termos/index.html"

passo "O smoke acusa defeito"
echo '{{SOBROU}}' >> "$SITE_DIR/$v1/faq/index.html"; recusa "marcador sobrando" ../smoke-site.sh
grep -qF 'sobrou {{' "$tmp/saida" || falha "motivo errado"
editar '$d' "$SITE_DIR/$v1/faq/index.html"
mv "$SITE_DIR/$v1/app-ads.txt" "$tmp/"; recusa "sem app-ads.txt" ../smoke-site.sh; mv "$tmp/app-ads.txt" "$SITE_DIR/$v1/"
editar '/contentSecurityPolicy/d' "$tmp/dynamic/limiar-site.yaml"; sleep 3
recusa "sem Content-Security-Policy" ../smoke-site.sh

passo "Tirar a rota do site não afeta a api"
rm "$tmp/dynamic/limiar-site.yaml"; sleep 3
recusa "site sem rota" ../smoke-site.sh
../smoke.sh staging.limiar.mastsoft.tech > /dev/null

echo; echo "Teste do site ok."
